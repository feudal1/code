import asyncio
import json
import time
import uuid

from fastapi import HTTPException
from pydantic import BaseModel

from core.chat import KiraIMMessage, KiraMessageEvent, MessageChain, User
from core.chat.message_elements import Text
from core.plugin import BasePlugin, logger, register


class SendBody(BaseModel):
    text: str


class WebChatPlugin(BasePlugin):
    """WebChat 插件：把 KiraAI 的大脑暴露成本地 HTTP API。

    消息走完整流水线（同一人设/记忆/工具），机器人的回复经由同名的
    WebChat 适配器送回来，供 ZCode 等本地客户端读取。
    """

    async def initialize(self):
        self.user_id = str(self.plugin_cfg.get("user_id", "chen"))
        self.user_name = str(self.plugin_cfg.get("user_name", self.user_id))
        self.reply_timeout = float(self.plugin_cfg.get("reply_timeout", 120))
        self.collect_window = float(self.plugin_cfg.get("collect_window", 3.0))

        data_dir = self.ctx.get_plugin_data_dir()
        data_dir.mkdir(parents=True, exist_ok=True)
        self.history_path = data_dir / "history.jsonl"

        self._waiter: asyncio.Queue | None = None
        self._unread: list[dict] = []
        self.adapter_name: str | None = None

        await self._ensure_adapter()

    async def terminate(self):
        self._waiter = None

    # ── 适配器实例管理 ───────────────────────────────────────────────

    async def _ensure_adapter(self):
        am = self.ctx.adapter_mgr
        await self.ctx.register_adapter("./adapter")

        info = next((ai for ai in am.get_adapters_info() if ai.platform == "WebChat"), None)
        if info is None:
            info = await am.create_adapter(
                name="webchat",
                platform="WebChat",
                status="active",
                description="ZCode 本地聊天（webchat 插件自动创建）",
            )
            if info is None:
                logger.error("[WebChat] 创建适配器实例失败")
                return

        inst = am.get_adapter(info.name)
        if inst is not None:
            inst.owner = self
            self.adapter_name = info.name
            logger.info(f"[WebChat] adapter ready: {info.name} ({info.adapter_id})")

    # ── 回复接收（由 WebChatAdapter 调用）────────────────────────────

    def on_reply(self, text: str):
        self._log("bot", text)
        if self._waiter is not None:
            self._waiter.put_nowait(text)
        else:
            self._unread.append({"role": "bot", "text": text, "ts": int(time.time())})

    # ── 发送 ────────────────────────────────────────────────────────

    async def _send_to_bot(self, text: str) -> str:
        am = self.ctx.adapter_mgr
        inst = am.get_adapter(self.adapter_name)

        now = int(time.time())
        message = KiraIMMessage(
            message_id=uuid.uuid4().hex,
            self_id="webchat",
            chain=MessageChain([Text(text)]),
            timestamp=now,
            sender=User(user_id=self.user_id, nickname=self.user_name),
            is_mentioned=True,
            raw_message={"platform": "webchat"},
        )
        event = KiraMessageEvent(
            adapter=inst.info,
            message_types=inst.message_types or ["text"],
            timestamp=now,
            message=message,
        )

        self._log("user", text)
        self._waiter = asyncio.Queue()
        await self.ctx.event_bus.publish(event)
        try:
            return await self._collect_replies()
        finally:
            self._waiter = None

    async def _collect_replies(self) -> str:
        try:
            first = await asyncio.wait_for(self._waiter.get(), timeout=self.reply_timeout)
        except asyncio.TimeoutError:
            return "(超时：机器人没有在时限内回复，请查看 KiraAI 日志)"
        parts = [first]
        deadline = time.monotonic() + self.collect_window
        while len(parts) < 10:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                break
            try:
                parts.append(await asyncio.wait_for(self._waiter.get(), timeout=remaining))
            except asyncio.TimeoutError:
                break
        return "\n".join(p for p in parts if p)

    # ── 历史 ────────────────────────────────────────────────────────

    def _log(self, role: str, text: str):
        record = {"ts": int(time.time()), "role": role, "text": text}
        try:
            with self.history_path.open("a", encoding="utf-8") as f:
                f.write(json.dumps(record, ensure_ascii=False) + "\n")
        except Exception as e:
            logger.warning(f"[WebChat] 写历史失败: {e}")

    # ── HTTP API ────────────────────────────────────────────────────

    @register.api("POST", "/send", auth=False)
    async def api_send(self, body: SendBody):
        text = (body.text or "").strip()
        if not text:
            raise HTTPException(status_code=400, detail="text is empty")
        if self.adapter_name is None:
            raise HTTPException(status_code=503, detail="webchat adapter not ready")
        if self._waiter is not None:
            raise HTTPException(status_code=409, detail="previous message still processing")
        reply = await self._send_to_bot(text)
        return {"reply": reply}

    @register.api("GET", "/history", auth=False)
    async def api_history(self, limit: int = 50):
        limit = max(1, min(int(limit), 500))
        records = []
        try:
            with self.history_path.open("r", encoding="utf-8") as f:
                for line in f:
                    line = line.strip()
                    if line:
                        try:
                            records.append(json.loads(line))
                        except json.JSONDecodeError:
                            continue
        except FileNotFoundError:
            pass
        return {"messages": records[-limit:]}

    @register.api("GET", "/drain", auth=False)
    async def api_drain(self):
        """取走 AI 主动发来、尚无请求等待的未读消息（轮询用）。"""
        messages, self._unread = self._unread, []
        return {"messages": messages}
