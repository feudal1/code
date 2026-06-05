from __future__ import annotations

import json
from datetime import datetime
from pathlib import Path
from typing import Any

import yaml

from .capture import capture_screen_jpeg_base64
from .dashscope_vlm import observe_screen
from .deepseek_llm import chat_json, chat_text, validate_llm_config
from .memory import GameMemory
from .prompts import (
    brain_system_prompt,
    build_brain_user_message,
    user_wants_search,
)
from .web_search import format_results_for_llm, search_web


def _load_config(path: Path) -> dict[str, Any]:
    with open(path, encoding="utf-8") as f:
        return yaml.safe_load(f) or {}


class GameBuddy:
    def __init__(self, config_path: Path | None = None):
        root = Path(__file__).resolve().parent
        self.config_path = config_path or root / "config.yaml"
        self.cfg = _load_config(self.config_path)
        validate_llm_config(self.cfg)
        data_dir = root / self.cfg.get("data_dir", "data")
        session_id = datetime.now().strftime("%Y%m%d_%H%M%S")
        self.memory = GameMemory(data_dir / "buddy.db", session_id)
        self.last_observation: dict[str, Any] | None = None
        self._tick_count = 0
        self._ticks_since_vlm = 0

    def _log(self, msg: str, *, verbose: bool) -> None:
        if verbose:
            print(msg, flush=True)

    def _use_brain_prompt(self) -> bool:
        return bool(self.cfg.get("llm_brain_prompt", True))

    def _use_json_output(self) -> bool:
        if "llm_json_output" in self.cfg:
            return bool(self.cfg.get("llm_json_output"))
        return self._use_brain_prompt()

    def _llm_kwargs(self) -> dict[str, Any]:
        kw: dict[str, Any] = {
            "model": self.cfg.get("llm_model", "uncensored-v2"),
            "base_url": self.cfg.get("llm_base_url"),
            "temperature": float(self.cfg.get("llm_temperature", 0.75)),
            "json_output": self._use_json_output(),
        }
        if self.cfg.get("llm_api_key"):
            kw["api_key"] = self.cfg.get("llm_api_key")
        for key in (
            "spicychat_character_id",
            "spicychat_user_persona_id",
            "spicychat_guest_user_id",
            "spicychat_conversation_id",
            "spicychat_app_id",
            "spicychat_country",
            "spicychat_language",
            "spicychat_max_new_tokens",
            "spicychat_top_p",
            "spicychat_top_k",
        ):
            if self.cfg.get(key) is not None:
                kw[key] = self.cfg.get(key)
        return kw

    def _vlm_interval(self) -> int:
        return max(1, int(self.cfg.get("vlm_interval_ticks", 1)))

    def _should_refresh_vlm(self) -> bool:
        if self.last_observation is None:
            return True
        return (self._tick_count - 1) % self._vlm_interval() == 0

    def observe(self, *, verbose: bool = False) -> dict[str, Any]:
        self._log("[截图] 全屏截取中…", verbose=verbose)
        b64, w, h = capture_screen_jpeg_base64(
            max_width=int(self.cfg.get("screenshot_max_width", 1280)),
            jpeg_quality=int(self.cfg.get("screenshot_jpeg_quality", 85)),
        )
        self._log(f"[截图] 完成 {w}x{h}，调用通义看图…", verbose=verbose)
        obs = observe_screen(
            b64,
            model=self.cfg.get("vlm_model", "qwen-vl-plus"),
            game_name=self.cfg.get("game_name", "当前游戏"),
        )
        obs["_capture"] = {"width": w, "height": h}
        self.last_observation = obs
        self._ticks_since_vlm = 0
        notable = obs.get("notable") or []
        if isinstance(notable, list) and notable:
            self.memory.append_events(
                [f"[观察] {x}" for x in notable if isinstance(x, str)]
            )
        return obs

    def _web_enabled(self) -> bool:
        return bool(self.cfg.get("web_search_enabled", True))

    def _resolve_search_query(
        self,
        draft: dict[str, Any],
        *,
        user_text: str | None,
        force: bool,
    ) -> str | None:
        game = self.cfg.get("game_name", "当前游戏")
        ws = draft.get("web_search")
        if isinstance(ws, dict):
            if ws.get("needed") and (ws.get("query") or "").strip():
                return str(ws["query"]).strip()
        if force and user_text:
            return f"{game} {user_text}".strip()
        if user_wants_search(user_text):
            return f"{game} {user_text}".strip()
        return None

    def _auto_search_query(self, observation: dict[str, Any]) -> str | None:
        game = self.cfg.get("game_name", "当前游戏")
        scene = str(observation.get("scene") or "")
        if scene in ("menu", "loading"):
            return None
        parts: list[str] = []
        if game and game != "当前游戏":
            parts.append(str(game))
        loc = observation.get("location_guess")
        if loc and str(loc) not in ("unknown", "?", ""):
            parts.append(str(loc))
        for key in ("on_screen_text", "notable", "visible_objectives"):
            val = observation.get(key)
            if isinstance(val, list):
                for t in val[:2]:
                    s = str(t).strip()
                    if len(s) > 2:
                        parts.append(s[:40])
        if not parts:
            return None
        if len(parts) == 1 and parts[0] == str(game):
            parts.append("剧情 攻略")
        return " ".join(parts)[:120]

    def _resolve_tick_search(
        self,
        draft: dict[str, Any],
        observation: dict[str, Any],
        tick_index: int,
    ) -> str | None:
        mode = str(self.cfg.get("web_search_tick", "off")).lower()
        if mode == "off":
            return None
        ws = draft.get("web_search")
        if isinstance(ws, dict) and ws.get("needed") and (ws.get("query") or "").strip():
            return str(ws["query"]).strip()
        if mode == "aggressive":
            return self._auto_search_query(observation)
        # smart：每 N 轮、且为游戏内画面时自动搜
        interval = max(1, int(self.cfg.get("web_search_interval_ticks", 4)))
        if tick_index <= 0 or tick_index % interval != 0:
            return None
        scene = str(observation.get("scene") or "")
        if scene in ("dialog", "explore", "combat", "unknown"):
            return self._auto_search_query(observation)
        return None

    def _think(
        self,
        observation: dict[str, Any],
        *,
        user_text: str | None = None,
        tick: bool = False,
        tick_index: int = 0,
        verbose: bool = False,
        force_search: bool = False,
    ) -> dict[str, Any]:
        game = self.cfg.get("game_name", "当前游戏")
        web_on = self._web_enabled()
        tick_mode = str(self.cfg.get("web_search_tick", "off")).lower()
        ctx_scope = str(self.cfg.get("llm_context", "recent")).lower()
        minimal_ctx = ctx_scope == "recent"
        ctx = self.memory.build_context_block(scope=ctx_scope)
        user_content = build_brain_user_message(
            ctx,
            observation,
            user_text,
            tick,
            web_search_tick_mode=tick_mode if tick else "off",
            minimal=minimal_ctx,
            observation_stale=bool(observation.get("_stale")),
            ticks_since_capture=int(observation.get("_ticks_since_capture") or 0),
        )
        messages: list[dict[str, Any]] = []
        if self._use_brain_prompt():
            messages.append(
                {
                    "role": "system",
                    "content": brain_system_prompt(
                        game,
                        self.cfg.get("spoiler_policy", "avoid"),
                        self.cfg.get("proactivity", "medium"),
                        web_search_enabled=web_on,
                    ),
                }
            )
        messages.append({"role": "user", "content": user_content})
        draft = chat_json(messages, **self._llm_kwargs())

        query = self._resolve_search_query(
            draft, user_text=user_text, force=force_search
        )
        if not query and tick:
            query = self._resolve_tick_search(draft, observation, tick_index)
            if query:
                self._log("[搜索] loop 自动联网（smart/aggressive）", verbose=verbose)
        if not web_on or not query:
            return draft

        self._log(f"[搜索] {query}", verbose=verbose)
        try:
            results = search_web(
                query,
                max_results=int(self.cfg.get("web_search_max_results", 5)),
                provider=str(self.cfg.get("web_search_provider", "auto")),
            )
            self.memory.append_events([f"[搜索] {query}"])
            block = format_results_for_llm(results)
            self._log(f"[搜索] 得到 {len(results)} 条结果，二次推理…", verbose=verbose)
        except Exception as e:
            self._log(f"[搜索] 失败: {e}", verbose=verbose)
            block = f"（搜索失败: {e}）"

        asst = (draft.get("reply") or "").strip() if not self._use_json_output() else ""
        messages.append(
            {
                "role": "assistant",
                "content": asst
                if asst
                else json.dumps(draft, ensure_ascii=False),
            }
        )
        follow = build_brain_user_message(
            ctx,
            observation,
            user_text,
            tick,
            search_results=block,
            minimal=minimal_ctx,
            observation_stale=bool(observation.get("_stale")),
            ticks_since_capture=int(observation.get("_ticks_since_capture") or 0),
        )
        if self._use_json_output():
            follow += (
                "\n\n请结合搜索结果更新 reply，"
                "并输出完整 JSON（web_search.needed 应为 false）。"
            )
        messages.append({"role": "user", "content": follow})
        return chat_json(messages, **self._llm_kwargs())

    def _apply_memory_update(self, result: dict[str, Any]) -> None:
        mu = result.get("memory_update") or {}
        if isinstance(mu, dict):
            delta = mu.get("session_summary_delta") or ""
            if isinstance(delta, str):
                self.memory.update_session_summary(delta)
            facts = mu.get("long_term_facts") or []
            if isinstance(facts, list):
                self.memory.merge_facts([str(x) for x in facts])
        events = result.get("events_to_append") or []
        if isinstance(events, list):
            self.memory.append_events([str(x) for x in events])

    def _maybe_speak(self, result: dict[str, Any]) -> str:
        reply = (result.get("reply") or "").strip()
        should = bool(result.get("should_speak")) and bool(reply)
        if not should or not self.cfg.get("voice_enabled", True):
            return reply
        try:
            from .speech import speak

            speak(self.cfg, reply)
        except Exception as e:
            print(f"[语音] 播放失败: {e}")
        return reply

    def tick(self, *, verbose: bool = False) -> str:
        self._tick_count += 1
        interval = self._vlm_interval()
        if self._should_refresh_vlm():
            obs = self.observe(verbose=verbose)
        else:
            self._ticks_since_vlm += 1
            obs = dict(self.last_observation or {})
            obs["_stale"] = True
            obs["_ticks_since_capture"] = self._ticks_since_vlm
            self._log(
                f"[观察] 跳过通义看图（每 {interval} 轮一次），复用上轮观察"
                f"（已 {self._ticks_since_vlm} 轮未刷新）",
                verbose=verbose,
            )
        scene = obs.get("scene", "?")
        loc = obs.get("location_guess", "?")
        self._log(f"[观察] scene={scene} 地点={loc}", verbose=verbose)
        self._log("[思考] LLM 推理中…", verbose=verbose)
        result = self._think(
            obs, tick=True, tick_index=self._tick_count, verbose=verbose
        )
        self._apply_memory_update(result)
        reply = self._maybe_speak(result)
        if verbose:
            if reply:
                print(f"[开口] {reply}", flush=True)
            else:
                print("[本轮] 保持沉默（proactivity=low 时多数轮次会如此）", flush=True)
        return reply

    def chat(
        self,
        user_text: str,
        *,
        refresh_screen: bool = True,
        verbose: bool = False,
        force_search: bool = False,
    ) -> str:
        if refresh_screen or self.last_observation is None:
            obs = self.observe(verbose=verbose)
        else:
            obs = self.last_observation
        self.memory.append_events([f"[玩家] {user_text}"])
        if verbose and (force_search or user_wants_search(user_text)):
            self._log("[搜索] 玩家请求查攻略/联网", verbose=True)
        result = self._think(
            obs,
            user_text=user_text,
            verbose=verbose,
            force_search=force_search,
        )
        self._apply_memory_update(result)
        reply = self._maybe_speak(result)
        if reply:
            self.memory.append_events([f"[助手] {reply}"])
        return reply

    def end_session(self) -> str:
        obs = self.last_observation or {"note": "无最近观察"}
        obs_clean = {k: v for k, v in obs.items() if k != "_capture"}
        ctx_scope = str(self.cfg.get("llm_context", "recent")).lower()
        ctx = self.memory.build_context_block(scope=ctx_scope)
        recap_user = (
            (ctx + "\n\n" if ctx else "")
            + "【最后观察】\n"
            + json.dumps(obs_clean, ensure_ascii=False)
        )
        if self._use_brain_prompt():
            recap_messages: list[dict[str, Any]] = [
                {
                    "role": "system",
                    "content": (
                        "你是15岁弱气女友小悠。根据记忆用第一人称写本局陪玩复盘"
                        "（200字内），语气温柔天真，可偶尔含蓄双关，纯文本。"
                    ),
                },
                {"role": "user", "content": recap_user},
            ]
        else:
            recap_messages = [
                {
                    "role": "user",
                    "content": recap_user + "\n\n用第一人称写本局陪玩复盘（200字内），纯文本。",
                }
            ]
        summary = chat_text(recap_messages, **self._llm_kwargs())
        self.memory.update_session_summary(f"\n[局末复盘]\n{summary}")
        return summary
