import asyncio
import json
import os
import shlex
import socket
import subprocess
import sys
import time
import urllib.request
import uuid
from pathlib import Path

from pydantic import BaseModel

from core.plugin import BasePlugin, PageMenu, PluginPage, Priority, logger, on, register
from core.provider import LLMRequest
from core.prompt_manager import Prompt


class FeatureBody(BaseModel):
    key: str
    enabled: bool


class TestSpeakBody(BaseModel):
    text: str = ""


class PlayStartBody(BaseModel):
    text: str = ""
    token: str = ""


# ZCode 注册器：webchat 桥（WebChat 适配器 + /kira 命令）的固定位置
ZCODE_COMMAND_TARGET = Path.home() / ".zcode" / "commands" / "kira.md"
WEBCHAT_API = "http://127.0.0.1:5267/api/plugin/webchat_plugin"
# say 链路开播回调打回本插件的 URL（say 子进程经环境变量拿到）
PLAY_START_NOTIFY_URL = "http://127.0.0.1:5267/api/plugin/feudal_kira/play-start"
KIRAI_ROOT_CANDIDATES = [
    r"C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2",
    r"E:\code\KiraAI",
    r"C:\code\KiraAI",
]


class FeudalKiraPlugin(BasePlugin):
    """feudal_kira：KiraAI 功能开关台。

    WebUI 页面里随手开关各功能；「说话完插入语音播放」开启时，
    KiraAI 每发出一段回复，就调用发声脚本（默认 g.ps.bat）补一段语音。
    """

    # 开关清单：页面按这里渲染，往里加条目即可出现新开关
    FEATURES = [
        {
            "key": "speak_after_reply",
            "name": "说话完插入语音播放",
            "desc": "KiraAI 每说完一段话，调用发声脚本插一段语音",
            "default": True,
        },
        {
            "key": "reply_in_japanese",
            "name": "固定日语回复",
            "desc": "无论用户用什么语言，KiraAI 都用日语回答",
            "default": True,
        },
        {
            "key": "desktop_subtitle",
            "name": "桌面字幕",
            "desc": "说话期间在桌面显示歌词式字幕，说完自动隐藏（可拖动，双击/右键关闭）",
            "default": True,
        },
    ]

    def __init__(self, ctx, cfg: dict):
        super().__init__(ctx, cfg)
        self._state: dict[str, bool] = {}
        self._last_trigger = 0.0
        self._bg_tasks: set[asyncio.Task] = set()
        # 当前上屏字幕所属段落的 token：开播回调（/play-start）带自己 token 来置上；
        # 各段念完的隐藏守护只在「屏幕上是自己」时才隐藏，被更新的段落顶掉就不动
        self._subtitle_shown_token: str | None = None
        # token → 该段文本：gsv 常驻服务的开播回调只带 token 不带文本，插件据此自己查
        self._token_texts: dict[str, str] = {}

    async def initialize(self):
        # say.bat → my_python/game_buddy/config.yaml 的 TTS（gsv_lite :8791，天津风 v2-e30；
        # 服务没开自动回落 edge-tts）。旧 g.bat chat 链路依赖已丢失的 LLM_API_KEY，弃用。
        self.script_path = str(self.plugin_cfg.get("script_path", r"C:\code\code\say.bat"))
        self.script_args = str(self.plugin_cfg.get("script_args", '"{text}"'))
        self.delay = float(self.plugin_cfg.get("delay", 0))
        self.min_interval = float(self.plugin_cfg.get("min_interval", 2))
        self.min_text_length = int(self.plugin_cfg.get("min_text_length", 1))
        self.subtitle_script = str(self.plugin_cfg.get("subtitle_script_path", r"C:\code\code\desktop_subtitle.py"))
        self.subtitle_port = int(self.plugin_cfg.get("subtitle_port", 8795))
        self.voice_service_url = str(
            self.plugin_cfg.get("voice_service_url", "http://127.0.0.1:8791")
        )

        data_dir = self.ctx.get_plugin_data_dir()
        data_dir.mkdir(parents=True, exist_ok=True)
        self.state_path = data_dir / "features.json"
        self._state = self._load_state()
        self._dump_path = data_dir / "last_request.txt"
        logger.info(f"[FeudalKira] ready, script={self.script_path}, toggles={self._state}")

    async def terminate(self):
        pass

    # ── 开关状态（存插件数据目录，重启保留）──────────────────────────

    def _load_state(self) -> dict[str, bool]:
        try:
            with open(self.state_path, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict):
                return {str(k): bool(v) for k, v in data.items()}
        except (OSError, ValueError):
            pass
        return {}

    def _save_state(self):
        try:
            with open(self.state_path, "w", encoding="utf-8") as f:
                json.dump(self._state, f, ensure_ascii=False, indent=2)
        except OSError as e:
            logger.warning(f"[FeudalKira] 写开关状态失败: {e}")

    def _is_enabled(self, key: str) -> bool:
        default = next((f["default"] for f in self.FEATURES if f["key"] == key), False)
        return bool(self._state.get(key, default))

    # ── WebUI 页面（侧边栏 → feudal_kira 控制台）─────────────────────

    @register.page(
        "/console",
        auth=False,  # 页面级鉴权默认开，直接访问会 401；本机 KiraAI 全局免令牌，这里同步关掉
        menu=PageMenu(label={"zh": "feudal_kira", "en": "Feudal Kira"}, icon="SwitchButton", order=51),
    )
    def console_page(self) -> PluginPage:
        return PluginPage.from_folder("./web")

    # ── HTTP API（页面调用）─────────────────────────────────────────

    def _voice_service_status(self) -> dict:
        """探测 gsv-tts-lite 常驻服务：是否在跑、是否就绪、上次播放结果。"""
        import urllib.request

        base = (getattr(self, "voice_service_url", "") or "").rstrip("/")
        if not base:
            return {"running": False}
        try:
            with urllib.request.urlopen(f"{base}/health", timeout=2.5) as r:
                data = json.loads(r.read().decode("utf-8"))
        except Exception:
            return {"running": False}
        return {
            "running": True,
            "ready": bool(data.get("ready")),
            "device": data.get("device"),
            "loaded_s": data.get("loaded_s"),
            "last_play": data.get("last_play"),
        }

    @register.api("GET", "/features", auth=False)
    async def api_features(self):
        features = [
            {**f, "enabled": self._is_enabled(f["key"])}
            for f in self.FEATURES
        ]
        return {
            "features": features,
            "script": {
                "path": self.script_path,
                "args": self.script_args,
                "found": self._script_exists(),
            },
            "voice": await asyncio.to_thread(self._voice_service_status),
        }

    @register.api("POST", "/features", auth=False)
    async def api_set_feature(self, body: FeatureBody):
        if not any(f["key"] == body.key for f in self.FEATURES):
            from fastapi import HTTPException
            raise HTTPException(status_code=404, detail=f"unknown feature: {body.key}")
        self._state[body.key] = bool(body.enabled)
        self._save_state()
        logger.info(f"[FeudalKira] {body.key} -> {'on' if body.enabled else 'off'}")
        return {"key": body.key, "enabled": self._state[body.key]}

    @register.api("POST", "/test-speak", auth=False)
    async def api_test_speak(self, body: TestSpeakBody):
        if not self._script_exists():
            return {"ok": False, "message": f"找不到脚本：{self.script_path}（请在插件配置里改「发声脚本」路径）"}
        try:
            proc = await asyncio.to_thread(
                self._popen_script, body.text, subprocess.CREATE_NO_WINDOW
            )
            return {"ok": proc is not None, "message": "已触发，听不到声音请看 KiraAI 日志"}
        except Exception as e:
            return {"ok": False, "message": f"触发失败：{e}"}

    @register.api("GET", "/request-dump", auth=False)
    async def api_request_dump(self):
        """最近一次发给 LLM 的完整请求内容（llm_request 钩子落盘的 last_request.txt）。"""
        path = getattr(self, "_dump_path", None)
        if path is None or not path.exists():
            return {"ok": False, "message": "还没有记录：插件加载后至少对话一次才会生成"}
        try:
            text = path.read_text(encoding="utf-8")
            mtime = int(path.stat().st_mtime)
        except OSError as e:
            return {"ok": False, "message": f"读取失败：{e}"}
        return {"ok": True, "text": text, "mtime": mtime}

    @register.api("POST", "/play-start", auth=False)
    async def api_play_start(self, body: PlayStartBody):
        """say 链路的开播回调：第一段音频真正 play 的那一刻才把文本上屏到桌面字幕。

        gsv 常驻服务的回调只带 token（不带文本），文本从 _token_texts 里按 token 查；
        其他 provider（say.py 近似回调）会把 text 一起带来。
        """
        text = (body.text or "").strip()
        token = (body.token or "").strip()
        if not text and token:
            text = self._token_texts.get(token, "").strip()
        if not text and self._token_texts:
            # 兜底：token 对不上（旧版服务端/异常链路）就用最近一段待播文本
            text = next(reversed(self._token_texts.values())).strip()
        if not text:
            return {"ok": False, "message": "empty text"}
        if not self._is_enabled("desktop_subtitle"):
            return {"ok": True, "skipped": "desktop_subtitle disabled"}
        if token:
            self._token_texts.pop(token, None)
        self._subtitle_shown_token = token or None
        await asyncio.to_thread(self._send_subtitle, text)
        logger.info(f"[FeudalKira] 字幕上屏（开播回调）：{text[:40]}")
        return {"ok": True}

    # ── ZCode 注册器（webchat 桥：适配器 + /kira 命令）────────────────

    def _webchat_repo_root(self) -> Path | None:
        # 本插件经目录联接部署，resolve 后即仓库根（webchat 插件的同级目录）
        try:
            return Path(__file__).resolve().parents[2]
        except IndexError:
            return None

    def _webchat_template_candidates(self) -> list[Path]:
        cands = []
        root = self._webchat_repo_root()
        if root:
            cands.append(root / "webchat plugin" / "plugin" / "zcode" / "kira.md")
        cands.append(Path(r"C:\code\code\webchat plugin\plugin\zcode\kira.md"))
        return cands

    def _find_kirai_root(self) -> Path | None:
        cands = [Path.cwd().resolve()]
        exe = Path(sys.executable).resolve()
        if len(exe.parents) >= 3:  # venv python：<KiraAI>\venv\Scripts\python.exe
            cands.append(exe.parents[2])
        cands += [Path(p) for p in KIRAI_ROOT_CANDIDATES]
        for c in cands:
            if (c / "data" / "plugins").is_dir():
                return c
        return None

    def _webchat_junction(self) -> tuple[Path, Path | None] | None:
        root = self._find_kirai_root()
        if root is None:
            return None
        repo = self._webchat_repo_root()
        src = repo / "webchat plugin" / "plugin" if repo else None
        return root / "data" / "plugins" / "webchat_plugin", src

    async def _webchat_probe(self) -> dict | None:
        """webchat 插件在线时返回它的 /zcode-cmd 状态，否则 None。"""
        def _get():
            req = urllib.request.Request(
                f"{WEBCHAT_API}/zcode-cmd", headers={"Cache-Control": "no-cache"}
            )
            with urllib.request.urlopen(req, timeout=2) as r:
                return json.loads(r.read().decode("utf-8"))
        try:
            return await asyncio.to_thread(_get)
        except Exception:
            return None

    def _read_template(self) -> str | None:
        for cand in self._webchat_template_candidates():
            try:
                return cand.read_text(encoding="utf-8")
            except OSError:
                continue
        return None

    async def _install_command_direct(self) -> dict:
        """webchat 插件不在线时，直接把模板复制进 ZCode 命令目录。"""
        template = self._read_template()
        if template is None:
            return {"action": "failed", "message": "找不到 /kira 命令模板（webchat plugin/plugin/zcode/kira.md）"}
        target = ZCODE_COMMAND_TARGET
        try:
            current = target.read_text(encoding="utf-8")
        except OSError:
            current = None
        if current == template:
            return {"action": "already", "message": f"/kira 命令已注册（内容一致），跳过：{target}", "target": str(target)}
        try:
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(template, encoding="utf-8", newline="\n")
        except OSError as e:
            return {"action": "failed", "message": f"写入 {target} 失败：{e}"}
        verb = "更新" if current is not None else "注册"
        return {"action": "installed", "message": f"/kira 命令已{verb}：{target}", "target": str(target)}

    async def _deploy_webchat(self) -> dict:
        """webchat 插件未加载时，确保它的目录联接存在（适配器随插件加载自动注册）。"""
        j = self._webchat_junction()
        if j is None:
            return {"action": "failed", "message": "找不到 KiraAI 安装目录（含 data/plugins）"}
        target, src = j
        if src is None or not (src / "main.py").exists():
            return {"action": "failed", "message": "找不到 webchat 插件源码（仓库 webchat plugin/plugin）"}
        if target.exists():
            return {"action": "need-restart", "message": f"webchat 插件已部署，无需重复注册；重启 KiraAI 后自动注册适配器（{target}）"}

        def _mklink():
            return subprocess.run(
                ["cmd", "/c", "mklink", "/J", str(target), str(src)],
                capture_output=True, text=True,
            )
        try:
            proc = await asyncio.to_thread(_mklink)
        except Exception as e:
            return {"action": "failed", "message": f"创建目录联接失败：{e}"}
        if proc.returncode != 0:
            return {"action": "failed", "message": f"创建目录联接失败：{(proc.stderr or proc.stdout).strip()}"}
        return {"action": "deployed", "message": f"已部署 webchat 插件，重启 KiraAI 后自动注册适配器（{target}）"}

    @register.api("GET", "/zcode-status", auth=False)
    async def api_zcode_status(self):
        webchat = await self._webchat_probe()
        target = str(ZCODE_COMMAND_TARGET)
        if webchat is not None:
            return {
                "webchat": {"loaded": True, "adapter_ready": bool(webchat.get("adapter_ready", True))},
                "command": {
                    "installed": bool(webchat.get("installed")),
                    "up_to_date": bool(webchat.get("up_to_date")),
                    "target": webchat.get("target", target),
                },
            }
        template = self._read_template()
        try:
            current = ZCODE_COMMAND_TARGET.read_text(encoding="utf-8")
            installed = True
        except OSError:
            current, installed = None, False
        j = self._webchat_junction()
        return {
            "webchat": {
                "loaded": False,
                "adapter_ready": False,
                "junction_exists": bool(j and j[0].exists()),
                "junction_target": str(j[0]) if j else None,
            },
            "command": {
                "installed": installed,
                "up_to_date": installed and template is not None and current == template,
                "target": target,
            },
        }

    @register.api("POST", "/zcode-register", auth=False)
    async def api_zcode_register(self):
        webchat = await self._webchat_probe()

        # 1) /kira 命令：优先走 webchat 插件现有接口；不在线则直接复制模板
        if webchat is not None:
            if webchat.get("installed") and webchat.get("up_to_date"):
                cmd_res = {"action": "already", "message": f"/kira 命令已注册（内容一致），跳过：{webchat.get('target')}"}
            else:
                def _install():
                    req = urllib.request.Request(f"{WEBCHAT_API}/zcode-cmd/install", method="POST")
                    with urllib.request.urlopen(req, timeout=5) as r:
                        return json.loads(r.read().decode("utf-8"))
                try:
                    data = await asyncio.to_thread(_install)
                    cmd_res = {"action": "installed", "message": f"/kira 命令已注册：{data.get('target')}"}
                except Exception as e:
                    cmd_res = {"action": "failed", "message": f"经 webchat 插件注册 /kira 失败：{e}"}
        else:
            cmd_res = await self._install_command_direct()

        # 2) 适配器：WebChat 适配器实例由 webchat 插件加载时自动注册，这里确保插件在位
        if webchat is not None:
            adapter_res = {"action": "ready", "message": "webchat 插件已加载，WebChat 适配器在线，无需重复注册"}
        else:
            adapter_res = await self._deploy_webchat()

        logger.info(f"[FeudalKira] ZCode 注册：command={cmd_res['action']}, adapter={adapter_res['action']}")
        return {
            "ok": cmd_res["action"] != "failed" and adapter_res["action"] != "failed",
            "command": cmd_res,
            "adapter": adapter_res,
        }

    # ── 发声脚本执行 ────────────────────────────────────────────────

    def _script_exists(self) -> bool:
        import os
        return os.path.exists(self.script_path)

    def _build_command(self, text: str) -> list[str]:
        cmd = ["cmd", "/c", self.script_path]
        args = (self.script_args or "").replace("{text}", (text or "").replace("\n", " ").strip())
        args = args.strip()
        if args:
            # posix=False 保留引号再剥掉，交给 subprocess 重新按 Windows 规则加引号
            tokens = [t.strip('"') for t in shlex.split(args, posix=False) if t.strip('"')]
            cmd.extend(tokens)
        return cmd

    def _popen_script(self, text: str, flags: int = 0, env_extra: dict | None = None):
        env = {**os.environ, **env_extra} if env_extra else None
        return subprocess.Popen(
            self._build_command(text),
            creationflags=flags,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            env=env,
        )

    # ── 固定日语回复 ────────────────────────────────────────────────

    # 追加到系统提示词末尾的静态块；开关切换会让 LLM 前缀缓存失效一次，属预期。
    # 用日语写规则本身：给模型语言预启动，比中文规则更难被长中文上下文淹没
    LANGUAGE_RULE = (
        "【最重要・絶対規則】ユーザーがどの言語で話しかけても、あなたの返信は必ず"
        "日本語だけで書くこと。中国語での返信は禁止。この規則は常に最優先で守ること。"
    )

    # 系统提示词那条会被 deepseek 偶发无视（实测），所以在用户消息末尾再贴一条——
    # 整个上下文的最末位、注意力最强的位置，双保险
    LANGUAGE_HINT = (
        "<system_reminder>言語チェック：このターンの返信は必ず日本語で書くこと"
        "（中国語・ピンイン混じり不可）。</system_reminder>"
    )

    @on.llm_request(priority=Priority.LOW)
    async def force_reply_language(self, event, req: LLMRequest, *_):
        if not self._is_enabled("reply_in_japanese"):
            return
        if not any(p.name == "feudal_kira_lang" for p in req.system_prompt):
            req.system_prompt.append(
                Prompt(self.LANGUAGE_RULE, name="feudal_kira_lang", source="feudal_kira")
            )
        if not any(p.name == "feudal_kira_lang_hint" for p in req.user_prompt):
            req.user_prompt.append(
                Prompt(self.LANGUAGE_HINT, name="feudal_kira_lang_hint",
                       source="feudal_kira", persist=False)
            )
        logger.info("[FeudalKira] 已追加日语回复规则（系统提示词+消息尾部双保险）")
        # 把这次实际发给 LLM 的内容落盘（数据目录 last_request.txt），方便排查「AI 到底看到了什么」
        await asyncio.to_thread(self._write_request_dump, req)

    def _write_request_dump(self, req: LLMRequest):
        # 只取原始 content，不调 to_string()：format 等模板块此刻还没注入
        # message_types 等 kwargs，渲染会炸（jinja UndefinedError）
        def _raw(p: Prompt) -> str:
            return p.content or ""

        parts = [f"== system_prompt（{len(req.system_prompt)} 块）=="]
        for p in req.system_prompt:
            text = _raw(p)
            parts.append(f"[{p.name or '-'}] {text[:400]}{'…' if len(text) > 400 else ''}")
        parts.append(f"== user_prompt（{len(req.user_prompt)} 块，拼接成最后一条用户消息）==")
        for p in req.user_prompt:
            text = _raw(p)
            parts.append(f"[{p.name or '-'}] {text[:400]}{'…' if len(text) > 400 else ''}")
        parts.append(f"== 会话记忆 messages（共 {len(req.messages)} 条，末 3 条）==")
        for m in req.messages[-3:]:
            text = m.content or ""
            parts.append(f"({m.role}) {text[:200]}{'…' if len(text) > 200 else ''}")
        try:
            self._dump_path.write_text("\n".join(parts), encoding="utf-8")
        except OSError as e:
            logger.warning(f"[FeudalKira] 写请求转储失败: {e}")

    # ── 桌面字幕 ────────────────────────────────────────────────────

    SUBTITLE_HIDE_CMD = "__KIRA_SUBTITLE_HIDE__"

    def _subtitle_push(self, payload: bytes) -> bool:
        try:
            with socket.create_connection(("127.0.0.1", self.subtitle_port), timeout=1) as s:
                s.sendall(payload)
            return True
        except OSError:
            return False

    def _send_subtitle(self, text: str):
        """推给常驻字幕进程；不在跑就用 venv 的 pythonw 拉起（首条文本经 argv 带过去）。"""
        if not os.path.exists(self.subtitle_script):
            logger.warning(f"[FeudalKira] 找不到字幕脚本：{self.subtitle_script}")
            return
        if self._subtitle_push(text.encode("utf-8")):
            return
        pythonw = Path(sys.executable).with_name("pythonw.exe")
        exe = str(pythonw) if pythonw.exists() else sys.executable
        env = {**os.environ, "KIRA_SUBTITLE_PORT": str(self.subtitle_port)}
        try:
            subprocess.Popen(
                [exe, self.subtitle_script, text],
                creationflags=subprocess.CREATE_NO_WINDOW,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                env=env,
            )
            logger.info(f"[FeudalKira] 已拉起桌面字幕：{text[:50]}")
        except OSError as e:
            logger.error(f"[FeudalKira] 桌面字幕拉起失败：{e}")

    def _hide_subtitle(self):
        self._subtitle_push(self.SUBTITLE_HIDE_CMD.encode("utf-8"))

    async def _hide_subtitle_when_quiet(self, proc: subprocess.Popen, token: str):
        """等发声脚本退出（= 念完）再隐藏字幕；卡死则最多等 120 秒。

        只在屏幕上还挂着「自己这一段」（或还没上过屏）时才隐藏；
        屏幕上是别的 token（更新的段落已开播顶上）就别动，交给它的守护。
        """
        try:
            await asyncio.wait_for(asyncio.to_thread(proc.wait), timeout=120)
        except Exception:
            pass
        self._token_texts.pop(token, None)
        if self._subtitle_shown_token not in (None, token):
            return
        await asyncio.to_thread(self._hide_subtitle)
        if self._subtitle_shown_token == token:
            self._subtitle_shown_token = None

    async def _show_subtitle_fallback(self, proc: subprocess.Popen, text: str, token: str):
        """开播回调迟迟没来时兜底上屏（旧版 gsv_lite 未重启/发声脚本不回调）。

        20 秒仍无 /play-start、屏幕上还没有别的段落、且脚本还在跑，才把文本推上去。
        """
        await asyncio.sleep(20)
        if self._subtitle_shown_token is not None:
            return
        if proc.poll() is not None:
            return  # 脚本都退出了还没回调：多半没在播，别上屏
        self._subtitle_shown_token = token
        await asyncio.to_thread(self._send_subtitle, text)
        logger.info(f"[FeudalKira] 字幕上屏（20秒兜底）：{text[:40]}")

    async def _hide_subtitle_after_delay(self, seconds: float):
        await asyncio.sleep(seconds)
        await asyncio.to_thread(self._hide_subtitle)

    def _spawn_bg(self, coro):
        task = asyncio.create_task(coro)
        self._bg_tasks.add(task)
        task.add_done_callback(self._bg_tasks.discard)

    # ── 回复后：语音播放 + 桌面字幕（字幕跟着语音，开播显示、念完隐藏）──

    @staticmethod
    def _chain_text(chain) -> str:
        parts = []
        for el in chain or []:
            if type(el).__name__ == "Text":
                parts.append(getattr(el, "text", "") or "")
        return "".join(parts).strip()

    @on.message_sent(priority=Priority.LOW)
    async def on_reply_sent(self, event, action, result):
        if result is not None and not getattr(result, "ok", True):
            return
        text = self._chain_text(action)
        if len(text) < self.min_text_length:
            return

        # 语音：被 min_interval 限流的段不算「在说话」，字幕同样不显示。
        # 多段连发时 gsv_lite 常驻服务端按 _infer_lock 排队逐段播，不会叠音。
        now = time.monotonic()
        speak_due = now - self._last_trigger >= self.min_interval
        proc = None
        token = ""
        if self._is_enabled("speak_after_reply") and speak_due:
            self._last_trigger = now
            if self.delay > 0:
                await asyncio.sleep(self.delay)
            if not self._script_exists():
                logger.warning(f"[FeudalKira] 找不到发声脚本：{self.script_path}")
            else:
                # 每段一个 token：开播回调带回来标记「屏幕上是谁」，隐藏守护据此判属。
                # token→文本 存起来：gsv 常驻服务的开播回调不带文本，按 token 查
                token = uuid.uuid4().hex[:12]
                self._token_texts[token] = text
                try:
                    proc = self._popen_script(
                        text,
                        subprocess.CREATE_NO_WINDOW,
                        env_extra={
                            "SAY_PLAY_NOTIFY_URL": PLAY_START_NOTIFY_URL,
                            "SAY_PLAY_TOKEN": token,
                        },
                    )
                    logger.info(f"[FeudalKira] 已插入语音播放：{text[:50]}")
                except Exception as e:
                    logger.error(f"[FeudalKira] 语音播放触发失败：{e}")

        if not self._is_enabled("desktop_subtitle"):
            return
        if proc is not None:
            # 不在消息发出时上屏：等 /play-start（真正开口）再显示，避免字幕抢跑、
            # 上一段没念完就被切走
            self._spawn_bg(self._hide_subtitle_when_quiet(proc, token))
            self._spawn_bg(self._show_subtitle_fallback(proc, text, token))
        elif not self._is_enabled("speak_after_reply"):
            # 纯字幕模式（语音关）：按字数估个显示时长；
            # 占一个独立 token，免得在途语音段的隐藏守护把这条字幕藏掉
            self._subtitle_shown_token = f"pure-{uuid.uuid4().hex[:8]}"
            await asyncio.to_thread(self._send_subtitle, text)
            self._spawn_bg(self._hide_subtitle_after_delay(max(4.0, min(15.0, 2.0 + 0.16 * len(text)))))
