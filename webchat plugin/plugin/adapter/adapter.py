import asyncio

from core.adapter import IMAdapter
from core.chat.message_utils import KiraIMSentResult, MessageChain


class WebChatAdapter(IMAdapter):
    """本地聊天适配器：不外发任何消息。

    机器人的回复被序列化后交给宿主插件（owner.on_reply），
    由 WebChat 插件的 HTTP API 返回给本地客户端（如 ZCode）。
    """

    def __init__(self, info, event_queue: asyncio.Queue):
        super().__init__(info, event_queue)
        # 本适配器只支持纯文本（message_types 是元素能力类型，非 dm/gm 聊聊类型）
        self.message_types = ["text"]
        self.owner = None

    async def start(self):
        pass

    async def stop(self):
        pass

    def get_client(self):
        return None

    async def send_group_message(self, group_id, send_message_obj: MessageChain):
        return await self._deliver(send_message_obj)

    async def send_direct_message(self, user_id, send_message_obj: MessageChain):
        return await self._deliver(send_message_obj)

    async def _deliver(self, chain: MessageChain) -> KiraIMSentResult:
        text = self._serialize(chain)
        owner = self.owner
        if owner is not None and text:
            owner.on_reply(text)
        return KiraIMSentResult(message_id=None, ok=True)

    @staticmethod
    def _serialize(chain: MessageChain) -> str:
        parts = []
        for ele in chain:
            if ele.__class__.__name__ == "Text":
                parts.append(getattr(ele, "text", "") or "")
            else:
                try:
                    parts.append(ele.repr)
                except Exception:
                    continue
        return "\n".join(p for p in parts if p)
