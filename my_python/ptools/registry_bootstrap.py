#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""加载 ptools 命令注册表（供 CLI 与 HTTP 命令桥共用）。"""

from __future__ import annotations

import importlib
import os
import sys

# 含 @register_command 的模块；每次刷新前从 sys.modules 卸载，确保装饰器重新执行
_REGISTRY_MODULES = (
    "ptools.pdf_server.merge_pdf",
    "ptools.my_llm.llm_use",
    "ptools.my_llm.reset_memory",
    "ptools.my_llm.file_memory",
    "ptools.cmd_wrappers.blender_commands",
    "ptools.cmd_wrappers.cad_commands",
    "ptools.cmd_wrappers.ue_commands",
    "ptools.cmd_wrappers.llm_commands",
    "ptools.cmd_wrappers.pdf_commands",
    "ptools.cmd_wrappers.memory_commands",
)


def _project_root() -> str:
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def reload_registry() -> None:
    """清空并重新加载命令注册表（命令桥 list_commands / execute_command 校验用）。"""
    from ptools import COMMAND_REGISTRY, MAIN_COMMAND_REGISTRY

    COMMAND_REGISTRY.clear()
    MAIN_COMMAND_REGISTRY.clear()

    root = _project_root()
    if root not in sys.path:
        sys.path.insert(0, root)

    for name in _REGISTRY_MODULES:
        sys.modules.pop(name, None)

    for name in _REGISTRY_MODULES:
        try:
            importlib.import_module(name)
        except (ImportError, ModuleNotFoundError):
            pass


def ensure_registry_loaded() -> None:
    """每次调用都刷新，避免命令桥长驻进程持有旧命令列表。"""
    reload_registry()
