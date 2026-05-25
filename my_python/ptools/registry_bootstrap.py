#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""加载 ptools 命令注册表（供 CLI 与 HTTP 命令桥共用，避免重复 main 侧效应）。"""

from __future__ import annotations

import os
import sys

_BOOTSTRAPPED = False


def ensure_registry_loaded() -> None:
    global _BOOTSTRAPPED
    if _BOOTSTRAPPED:
        return

    project_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    if project_root not in sys.path:
        sys.path.insert(0, project_root)

    try:
        from ptools.cmd_wrappers import blender_commands  # noqa: F401
        from ptools.cmd_wrappers import cad_commands  # noqa: F401
        from ptools.cmd_wrappers import llm_commands  # noqa: F401
        from ptools.cmd_wrappers import pdf_commands  # noqa: F401
        from ptools.cmd_wrappers import ue_commands  # noqa: F401
        from ptools.cmd_wrappers import memory_commands  # noqa: F401
    except (ImportError, ModuleNotFoundError):
        pass

    _BOOTSTRAPPED = True
