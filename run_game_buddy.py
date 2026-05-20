"""从仓库根目录 E:\\code 启动：python run_game_buddy.py loop"""
from __future__ import annotations

import sys
from pathlib import Path

_ROOT = Path(__file__).resolve().parent / "my_python"
if str(_ROOT) not in sys.path:
    sys.path.insert(0, str(_ROOT))

from game_buddy.main import app

if __name__ == "__main__":
    app()
