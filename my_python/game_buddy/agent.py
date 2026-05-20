from __future__ import annotations

import json
from datetime import datetime
from pathlib import Path
from typing import Any

import yaml

from .capture import capture_screen_jpeg_base64
from .dashscope_vlm import observe_screen
from .deepseek_llm import chat_json, chat_text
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
        data_dir = root / self.cfg.get("data_dir", "data")
        session_id = datetime.now().strftime("%Y%m%d_%H%M%S")
        self.memory = GameMemory(data_dir / "buddy.db", session_id)
        self.last_observation: dict[str, Any] | None = None
        self._tick_count = 0

    def _log(self, msg: str, *, verbose: bool) -> None:
        if verbose:
            print(msg, flush=True)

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
        system = brain_system_prompt(
            game,
            self.cfg.get("spoiler_policy", "avoid"),
            self.cfg.get("proactivity", "medium"),
            web_search_enabled=web_on,
        )
        tick_mode = str(self.cfg.get("web_search_tick", "off")).lower()
        ctx = self.memory.build_context_block()
        messages = [
            {"role": "system", "content": system},
            {
                "role": "user",
                "content": build_brain_user_message(
                    ctx,
                    observation,
                    user_text,
                    tick,
                    web_search_tick_mode=tick_mode if tick else "off",
                ),
            },
        ]
        draft = chat_json(
            messages,
            model=self.cfg.get("llm_model", "deepseek-chat"),
        )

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

        messages.append(
            {"role": "assistant", "content": json.dumps(draft, ensure_ascii=False)}
        )
        messages.append(
            {
                "role": "user",
                "content": build_brain_user_message(
                    ctx,
                    observation,
                    user_text,
                    tick,
                    search_results=block,
                )
                + "\n\n请结合搜索结果更新 reply，并输出完整 JSON（web_search.needed 应为 false）。",
            }
        )
        return chat_json(
            messages,
            model=self.cfg.get("llm_model", "deepseek-chat"),
        )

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
            from ptools.tts.tts import speak_text

            speak_text(reply, voice=self.cfg.get("voice", "zh-CN-XiaoxiaoNeural"))
        except Exception as e:
            print(f"[语音] 播放失败: {e}")
        return reply

    def tick(self, *, verbose: bool = False) -> str:
        self._tick_count += 1
        obs = self.observe(verbose=verbose)
        scene = obs.get("scene", "?")
        loc = obs.get("location_guess", "?")
        self._log(f"[观察] scene={scene} 地点={loc}", verbose=verbose)
        self._log("[思考] DeepSeek 推理中…", verbose=verbose)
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
        summary = chat_text(
            [
                {
                    "role": "system",
                    "content": "你是游戏陪玩助手。根据记忆写本局复盘摘要（200字内），纯文本。",
                },
                {
                    "role": "user",
                    "content": self.memory.build_context_block()
                    + "\n\n【最后观察】\n"
                    + json.dumps(obs, ensure_ascii=False),
                },
            ],
            model=self.cfg.get("llm_model", "deepseek-chat"),
        )
        self.memory.update_session_summary(f"\n[局末复盘]\n{summary}")
        return summary
