from __future__ import annotations

import argparse
import asyncio
import logging
import sys
from pathlib import Path

from .config import Settings, load_local_env
from .harnesses import dispatch, format_reply
from .screenshot import capture_screen, new_screenshot_path


def doctor(settings: Settings) -> int:
    print("QQBot bridge 检查")
    print(f"  QQ AppID: {'已配置' if settings.qq_appid else '未配置'}")
    print(f"  QQ Secret: {'已配置' if settings.qq_secret else '未配置'}")
    print(f"  后端: {', '.join(settings.harnesses) or '未配置'}")
    print(f"  GLM/ZCode: {'可用' if settings.glm_cli.is_file() else '找不到 CLI'}")
    print(f"  Codex: {settings.codex_cli}")
    print(f"  截图目录: {settings.screenshot_dir}")
    try:
        import botpy  # noqa: F401
        print("  QQ Bot SDK: 已安装")
    except ImportError:
        print("  QQ Bot SDK: 未安装")
    return 0 if settings.qq_appid and settings.qq_secret else 2


async def dry_run(settings: Settings, text: str) -> int:
    screenshot = new_screenshot_path(settings.screenshot_dir)
    capture_screen(
        screenshot,
        max_width=settings.screenshot_max_width,
        jpeg_quality=settings.screenshot_jpeg_quality,
    )
    print(f"截图：{screenshot}")
    results = await dispatch(settings, text, screenshot)
    print(format_reply(results))
    return 0 if any(item.ok for item in results) else 1


def main(argv: list[str] | None = None) -> int:
    load_local_env()
    parser = argparse.ArgumentParser(description="QQ C2C → 截图 → GLM/Codex harness bridge")
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("doctor", help="检查本地配置和依赖")
    dry = sub.add_parser("dry-run", help="不连接 QQ，截屏并测试 harness")
    dry.add_argument("text")
    sub.add_parser("start", help="启动 QQ C2C 监听")
    args = parser.parse_args(argv)
    settings = Settings.from_env()
    if args.command == "doctor":
        return doctor(settings)
    if args.command == "dry-run":
        return asyncio.run(dry_run(settings, args.text))

    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    from .bot import run

    try:
        run(settings)
    except KeyboardInterrupt:
        return 130
    except Exception as exc:
        print(str(exc), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

