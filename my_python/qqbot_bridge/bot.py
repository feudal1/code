from __future__ import annotations

import asyncio
import logging
from pathlib import Path

from .config import Settings
from .harnesses import dispatch, format_reply
from .screenshot import capture_screen, new_screenshot_path


LOG = logging.getLogger("qqbot_bridge")


def _chunks(text: str, size: int) -> list[str]:
    return [text[i : i + size] for i in range(0, len(text), size)] or ["（空回复）"]


def _author_openid(message) -> str:
    author = getattr(message, "author", None)
    return str(
        getattr(author, "user_openid", None)
        or getattr(author, "id", None)
        or ""
    )


async def _reply_message(listener, message, text: str, chunk_size: int) -> None:
    parts = _chunks(text, chunk_size)
    await message.reply(content=parts[0])
    if len(parts) == 1:
        return
    openid = _author_openid(message)
    for part in parts[1:]:
        await listener.send(openid, part)


def run(settings: Settings) -> None:
    try:
        import botpy
        from botpy.message import C2CMessage
    except ImportError as exc:
        raise RuntimeError(
            "缺少 QQ Bot SDK，请在 my_python/.venv 中安装 qq-botpy==1.2.1"
        ) from exc

    if not settings.qq_appid or not settings.qq_secret:
        raise RuntimeError(
            "未配置 QQBot 凭据。请在本机环境设置 QQBOT_APPID 和 QQBOT_SECRET，"
            "不要把 secret 粘贴到聊天里。"
        )

    class Listener(botpy.Client):
        def __init__(self):
            super().__init__(intents=botpy.Intents(public_messages=True))
            self.busy = asyncio.Lock()

        async def on_ready(self):
            LOG.info("QQ C2C 监听已启动；等待用户 %s 发消息", settings.qq_allowed_openid or "（未限制）")

        async def on_c2c_message_create(self, message: C2CMessage):
            author = _author_openid(message)
            if settings.qq_allowed_openid and author != settings.qq_allowed_openid:
                LOG.warning("忽略未授权 C2C 用户（openid 已隐藏）")
                return
            user_text = (getattr(message, "content", "") or "").strip()
            if not user_text:
                return

            async with self.busy:
                screenshot = new_screenshot_path(settings.screenshot_dir)
                try:
                    await asyncio.to_thread(
                        capture_screen,
                        screenshot,
                        max_width=settings.screenshot_max_width,
                        jpeg_quality=settings.screenshot_jpeg_quality,
                    )
                    LOG.info("已为本轮消息截取一次屏幕：%s", screenshot)
                    results = await asyncio.wait_for(
                        dispatch(settings, user_text, screenshot),
                        timeout=settings.qq_reply_timeout,
                    )
                    reply = format_reply(results)
                except asyncio.TimeoutError:
                    reply = "这轮处理超时了，我先停在这里；可以稍后重试。"
                except Exception as exc:
                    LOG.exception("处理 QQ 消息失败")
                    reply = f"处理失败：{exc}"
                await _reply_message(self, message, reply, settings.qq_chunk_size)

    Listener().run(appid=settings.qq_appid, secret=settings.qq_secret)
