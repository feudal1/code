"""兼容入口：python game_buddy.py 会转发到 run_game_buddy.py（避免与本文件名冲突的包导入）。"""
from __future__ import annotations

import runpy
from pathlib import Path

if __name__ == "__main__":
    runpy.run_path(
        str(Path(__file__).resolve().with_name("run_game_buddy.py")),
        run_name="__main__",
    )
