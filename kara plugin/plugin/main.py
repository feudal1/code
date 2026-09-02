import time

from core.chat import KiraMessageEvent
from core.plugin import BasePlugin, PageMenu, PluginPage, Priority, logger, on, register


class KaraPlugin(BasePlugin):
    """Kara plugin skeleton.

    Demonstrates the three main extension points of KiraAI's plugin system:
      - @register.tool  : LLM-invocable tools
      - @on.<event>     : message pipeline hooks
      - @register.page  : a dedicated page inside the WebUI sidebar
    """

    def __init__(self, ctx, cfg: dict):
        super().__init__(ctx, cfg)
        self._start_time = time.time()

    async def initialize(self):
        logger.info("[Kara] initialized")

    async def terminate(self):
        logger.info("[Kara] terminated")

    # ── 1. LLM tool: the model can call this during chat ─────────────────

    @register.tool(
        name="kara_plugin_info",
        description="查询 Kara 插件的运行状态（版本号、已运行时长）",
        params={
            "type": "object",
            "properties": {},
            "required": [],
        },
    )
    async def kara_plugin_info(self) -> dict:
        uptime = int(time.time() - self._start_time)
        hours, remainder = divmod(uptime, 3600)
        minutes, seconds = divmod(remainder, 60)
        return {
            "plugin": "kara_plugin",
            "version": "0.1.0",
            "uptime": f"{hours}小时{minutes}分{seconds}秒",
            "greeting": self.plugin_cfg.get("greeting", "你好"),
        }

    # ── 2. Message hook: observe every incoming IM message ───────────────

    @on.im_message(priority=Priority.LOW)
    async def log_incoming(self, event: KiraMessageEvent):
        logger.info(f"[Kara] message from {getattr(event.sender, 'nickname', event.sender)}")

    # ── 3. WebUI page: sidebar entry → own admin page ────────────────────

    @register.page(
        "/console",
        menu=PageMenu(label={"zh": "Kara 控制台", "en": "Kara Console"}, icon="Monitor", order=50),
    )
    def console_page(self) -> PluginPage:
        return PluginPage.from_folder("./web")
