import asyncio
import json
import shlex
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

from pydantic import BaseModel

from core.plugin import BasePlugin, PageMenu, PluginPage, Priority, logger, on, register


class FeatureBody(BaseModel):
    key: str
    enabled: bool


class TestSpeakBody(BaseModel):
    text: str = ""


# ZCode 注册器：webchat 桥（WebChat 适配器 + /kira 命令）的固定位置
ZCODE_COMMAND_TARGET = Path.home() / ".zcode" / "commands" / "kira.md"
WEBCHAT_API = "http://127.0.0.1:5267/api/plugin/webchat_plugin"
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
    ]

    def __init__(self, ctx, cfg: dict):
        super().__init__(ctx, cfg)
        self._state: dict[str, bool] = {}
        self._last_trigger = 0.0

    async def initialize(self):
        # say.bat → my_python/game_buddy/config.yaml 的 TTS（gsv_lite :8791，天津风 v2-e30；
        # 服务没开自动回落 edge-tts）。旧 g.bat chat 链路依赖已丢失的 LLM_API_KEY，弃用。
        self.script_path = str(self.plugin_cfg.get("script_path", r"C:\code\code\say.bat"))
        self.script_args = str(self.plugin_cfg.get("script_args", '"{text}"'))
        self.delay = float(self.plugin_cfg.get("delay", 0))
        self.min_interval = float(self.plugin_cfg.get("min_interval", 2))
        self.min_text_length = int(self.plugin_cfg.get("min_text_length", 1))

        data_dir = self.ctx.get_plugin_data_dir()
        data_dir.mkdir(parents=True, exist_ok=True)
        self.state_path = data_dir / "features.json"
        self._state = self._load_state()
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

    def _popen_script(self, text: str, flags: int = 0):
        return subprocess.Popen(
            self._build_command(text),
            creationflags=flags,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )

    # ── 说话完插入语音播放 ──────────────────────────────────────────

    @staticmethod
    def _chain_text(chain) -> str:
        parts = []
        for el in chain or []:
            if type(el).__name__ == "Text":
                parts.append(getattr(el, "text", "") or "")
        return "".join(parts).strip()

    @on.message_sent(priority=Priority.LOW)
    async def speak_after_reply(self, event, action, result):
        if not self._is_enabled("speak_after_reply"):
            return
        if result is not None and not getattr(result, "ok", True):
            return

        text = self._chain_text(action)
        if len(text) < self.min_text_length:
            return

        now = time.monotonic()
        if now - self._last_trigger < self.min_interval:
            logger.debug("[FeudalKira] 触发过密，跳过本次语音插入")
            return
        self._last_trigger = now

        if self.delay > 0:
            await asyncio.sleep(self.delay)

        if not self._script_exists():
            logger.warning(f"[FeudalKira] 找不到发声脚本：{self.script_path}")
            return
        try:
            self._popen_script(text, subprocess.CREATE_NO_WINDOW)
            logger.info(f"[FeudalKira] 已插入语音播放：{text[:50]}")
        except Exception as e:
            logger.error(f"[FeudalKira] 语音播放触发失败：{e}")
