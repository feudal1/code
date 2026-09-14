"""
游戏陪玩助手：通义 VLM 全屏看图 + Uncensored Chat 文本记忆/对话 + TTS 语音。

环境变量：
  DASHSCOPE_API_KEY  — 通义看图
  LLM_API_KEY        — 文本推理（Uncensored Chat）
  LLM_BASE_URL       — 可选，默认 https://uncensored.chat/api/v1

在 my_python 目录下运行（或先 pip install -e my_python）：
  python -m game_buddy loop
  python -m game_buddy chat "现在该往哪走"
  python -m game_buddy once

在仓库根目录 E:\\code 下也可：
  python run_game_buddy.py loop
  python game_buddy.py loop   # 兼容，转发到 run_game_buddy.py
"""
from __future__ import annotations

import argparse
import sys
import time
from datetime import datetime
from pathlib import Path

# 保证可 import ptools
_MY_PYTHON = Path(__file__).resolve().parents[1]
if str(_MY_PYTHON) not in sys.path:
    sys.path.insert(0, str(_MY_PYTHON))

from game_buddy.agent import GameBuddy
from game_buddy.env_load import load_env

load_env()

# Windows：UTF-8 输出 + 行缓冲，避免中文/特殊字符乱码
if hasattr(sys.stdout, "reconfigure"):
    try:
        sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass


def cmd_once(_args):
    """截屏 → 观察 → LLM 决定是否说话（单次 tick）"""
    buddy = GameBuddy()
    reply = buddy.tick(verbose=True)
    if reply:
        print(f"助手: {reply}")
    else:
        print("(沉默)")


def cmd_loop(args):
    """按间隔自动 tick"""
    buddy = GameBuddy()
    sec = args.interval or float(buddy.cfg.get("sample_interval_sec", 25))
    print(f"开始循环，间隔 {sec}s，Ctrl+C 退出")
    vlm_iv = max(1, int(buddy.cfg.get("vlm_interval_ticks", 1)))
    if vlm_iv > 1:
        print(
            f"每 {vlm_iv} 轮通义看图一次，其余轮复用观察；"
            "每轮仍走 LLM（约 5~20 秒），请稍候…"
        )
    else:
        print("每轮：截图 → 通义 → LLM（约 10~30 秒），请稍候…")
    n = 0
    try:
        while True:
            n += 1
            print(f"\n=== 第 {n} 轮 {datetime.now():%H:%M:%S} ===", flush=True)
            try:
                reply = buddy.tick(verbose=True)
            except Exception as e:
                print(f"[本轮失败] {e}", flush=True)
                print("10 秒后继续下一轮…", flush=True)
                time.sleep(10)
                continue
            if reply:
                print(f"助手: {reply}")
            print(f"等待 {sec}s…", flush=True)
            time.sleep(sec)
    except KeyboardInterrupt:
        print(f"\n已停止，共完成 {n} 轮。")
        if n == 0:
            print("（首轮 API 约需 10~30 秒，下次请等出现「第 1 轮」日志后再 Ctrl+C）")
        else:
            summary = buddy.end_session()
            print(f"局末摘要:\n{summary}")


def cmd_chat(args):
    """玩家主动提问"""
    buddy = GameBuddy()
    reply = buddy.chat(
        args.text,
        refresh_screen=not args.no_screen,
        verbose=True,
        force_search=args.search,
    )
    print(reply or "(无回复)")


def cmd_search(args):
    """单独测试联网搜索"""
    from game_buddy.web_search import format_results_for_llm, resolve_provider, search_web

    buddy = GameBuddy()
    cfg_prov = str(buddy.cfg.get("web_search_provider", "auto"))
    prov = resolve_provider(cfg_prov)
    print(f"搜索: {args.query} (config={cfg_prov}, 实际={prov})")
    results = search_web(args.query, provider=cfg_prov)
    print(format_results_for_llm(results))


def cmd_observe(_args):
    """仅通义看图，打印 JSON"""
    import json

    buddy = GameBuddy()
    obs = buddy.observe()
    print(json.dumps(obs, ensure_ascii=False, indent=2))


def build_parser():
    parser = argparse.ArgumentParser(
        prog="game_buddy", description="游戏陪玩助手（通义看图 + Uncensored Chat 文本）"
    )
    subs = parser.add_subparsers(dest="command", required=True)

    p_once = subs.add_parser("once", help=cmd_once.__doc__)
    p_once.set_defaults(func=cmd_once)

    p_loop = subs.add_parser("loop", help=cmd_loop.__doc__)
    p_loop.add_argument("--interval", "-i", type=float, default=0,
                        help="采样间隔秒，0 表示用 config.yaml 的 sample_interval_sec")
    p_loop.set_defaults(func=cmd_loop)

    p_chat = subs.add_parser("chat", help=cmd_chat.__doc__)
    p_chat.add_argument("text", help="你对助手说的话")
    p_chat.add_argument("--no-screen", action="store_true",
                        help="不重新截屏，用上次的观察")
    p_chat.add_argument("--search", "-s", action="store_true",
                        help="强制联网搜索后再回答")
    p_chat.set_defaults(func=cmd_chat)

    p_search = subs.add_parser("search", help=cmd_search.__doc__)
    p_search.add_argument("query", help="搜索关键词")
    p_search.set_defaults(func=cmd_search)

    p_observe = subs.add_parser("observe", help=cmd_observe.__doc__)
    p_observe.set_defaults(func=cmd_observe)

    return parser


def main(argv=None):
    args = build_parser().parse_args(argv)
    args.func(args)


# run_game_buddy.py / g.bat 的入口名
app = main


if __name__ == "__main__":
    main()
