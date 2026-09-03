import random

from core.plugin import BasePlugin, Priority, logger, on
from core.chat.message_utils import KiraMessageEvent


class ShyPlugin(BasePlugin):
    """高冷插件：收到消息按概率已读不回。

    在内置聊天插件（Priority.HIGH = 50）决定"回不回"之前掷骰子，
    命中就 discard(force=True)——消息不进缓冲区、不触发 LLM，直接静默。
    """

    async def initialize(self):
        self.ignore_rate = float(self.plugin_cfg.get("ignore_rate", 0.8))
        self.apply_to_mentioned = bool(self.plugin_cfg.get("apply_to_mentioned", True))
        self.apply_to_private = bool(self.plugin_cfg.get("apply_to_private", False))
        logger.info(f"[Shy] initialized, ignore_rate={self.ignore_rate}")

    async def terminate(self):
        logger.info("[Shy] terminated")

    @on.im_message(priority=Priority.HIGH + 10)
    async def maybe_ignore(self, event: KiraMessageEvent):
        if event.is_group_message():
            if event.is_mentioned and not self.apply_to_mentioned:
                return
        elif not self.apply_to_private:
            return

        if random.random() >= self.ignore_rate:
            return

        event.discard(force=True)
        logger.info(f"[Shy] 已读不回: {event.get_log_info()}")
