#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
ptools 命令桥核心逻辑（与 SolidWorks CommandBridgeServer 的 JSON 协议对齐的子集）。

支持 action:
  - ping
  - list_commands
  - search_commands（keyword）
  - execute_command（commandName = "组:命令" 或 "组 命令"；可选 argument 为额外 CLI 参数字符串）
"""

from __future__ import annotations

import json
import os
import shlex
import subprocess
import sys
from typing import Any, Dict, List, Optional, Tuple

from ptools import get_all_commands, get_main_command_registry
from ptools.command_search import search_registered_commands
from ptools.registry_bootstrap import ensure_registry_loaded


def _project_root() -> str:
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _parse_command_name(raw: str) -> Tuple[Optional[str], Optional[str], str]:
    """
    解析 commandName：
    - blender:start
    - blender start
    - search（主应用命令，无组）
    """
    s = (raw or "").strip()
    if not s:
        return None, None, "commandName 不能为空"
    if ":" in s:
        parts = s.split(":", 1)
        group = parts[0].strip()
        cmd = parts[1].strip()
        if group and cmd:
            return group, cmd, ""
        return None, None, f"无法解析 commandName: {raw}"
    if " " in s:
        parts = s.split(None, 1)
        return parts[0].strip(), parts[1].strip(), ""
    # 主应用单层命令或仅组名（无效执行）
    return "", s, ""


def list_commands_snapshot() -> List[Dict[str, Any]]:
    ensure_registry_loaded()
    rows: List[Dict[str, Any]] = []
    next_id = 1
    all_commands = get_all_commands()

    for group_name, group_data in sorted(all_commands.items()):
        if group_name == "[主应用]":
            for cmd in group_data.get("commands", []):
                name = (cmd.get("name") or "").strip()
                if not name:
                    continue
                rows.append(
                    {
                        "id": next_id,
                        "group": "",
                        "name": name,
                        "localizedName": name,
                        "tooltip": (cmd.get("help") or "").strip(),
                        "usage": f"p {name}",
                    }
                )
                next_id += 1
            continue

        g = str(group_name).strip()
        for cmd in group_data.get("commands", []):
            name = (cmd.get("name") or "").strip()
            if not name:
                continue
            localized = f"{g}:{name}"
            rows.append(
                {
                    "id": next_id,
                    "group": g,
                    "name": name,
                    "localizedName": localized,
                    "tooltip": (cmd.get("help") or "").strip(),
                    "usage": f"p {g} {name}",
                }
            )
            next_id += 1

    return rows


def _bridge_subprocess_env() -> Dict[str, str]:
    env = os.environ.copy()
    root = _project_root()
    env["PYTHONPATH"] = root + (os.pathsep + env["PYTHONPATH"] if env.get("PYTHONPATH") else "")
    env.setdefault("PYTHONUTF8", "1")
    env.setdefault("PYTHONIOENCODING", "utf-8")
    return env


def _decode_subprocess_bytes(raw: Optional[bytes]) -> str:
    if not raw:
        return ""
    for encoding in ("utf-8", "gbk", "gb2312", "cp936"):
        try:
            return raw.decode(encoding)
        except UnicodeDecodeError:
            continue
    return raw.decode("utf-8", errors="replace")


def _build_argv(group: str, command: str, argument: str) -> List[str]:
    argv = [sys.executable, "-m", "ptools.main"]
    if group:
        argv.append(group)
    argv.append(command)
    extra = (argument or "").strip()
    if extra:
        argv.extend(shlex.split(extra, posix=os.name != "nt"))
    return argv


def execute_command(
    command_name: str,
    argument: str = "",
    *,
    timeout_sec: int = 600,
) -> Dict[str, Any]:
    ensure_registry_loaded()
    group, cmd, err = _parse_command_name(command_name)
    if err:
        return {"success": False, "message": err}

    # 主应用命令：group 为空字符串
    if group is None:
        return {"success": False, "message": f"无法解析 commandName: {command_name}"}

    if group == "":
        main_names = {c["name"] for c in get_main_command_registry()}
        if cmd not in main_names:
            return {"success": False, "message": f"未找到主应用命令: {cmd}"}
        argv = [sys.executable, "-m", "ptools.main", cmd]
        extra = (argument or "").strip()
        if extra:
            argv.extend(shlex.split(extra, posix=os.name != "nt"))
    else:
        all_commands = get_all_commands()
        if group not in all_commands and group != "[主应用]":
            return {"success": False, "message": f"未找到命令组: {group}"}
        names = {
            (c.get("name") or "").strip()
            for c in all_commands.get(group, {}).get("commands", [])
        }
        if cmd not in names:
            return {"success": False, "message": f"未找到命令: {group}:{cmd}"}
        argv = _build_argv(group, cmd, argument)

    root = _project_root()
    env = _bridge_subprocess_env()

    try:
        proc = subprocess.run(
            argv,
            cwd=root,
            env=env,
            capture_output=True,
            timeout=timeout_sec,
        )
    except subprocess.TimeoutExpired:
        return {"success": False, "message": f"命令执行超时（>{timeout_sec}s）: {command_name}"}
    except Exception as ex:
        return {"success": False, "message": f"启动子进程失败: {ex}"}

    stdout = _decode_subprocess_bytes(proc.stdout).strip()
    stderr = _decode_subprocess_bytes(proc.stderr).strip()
    output = stdout
    if stderr:
        output = (output + "\n" if output else "") + stderr

    if proc.returncode == 0:
        msg = output or f"已执行命令: {command_name}"
        return {
            "success": True,
            "message": msg[:8000],
            "exitCode": 0,
            "output": output[:16000] if output else "",
        }

    msg = output or f"命令退出码 {proc.returncode}"
    return {
        "success": False,
        "message": msg[:8000],
        "exitCode": proc.returncode,
        "output": output[:16000] if output else "",
    }


def handle_bridge_request(body: Dict[str, Any]) -> Dict[str, Any]:
    action = str(body.get("action") or "").strip().lower()
    if not action:
        return {"success": False, "message": "请求缺少 action"}

    if action == "ping":
        return {"success": True, "message": "pong"}

    if action == "list_commands":
        commands = list_commands_snapshot()
        return {"success": True, "message": "ok", "commands": commands}

    if action == "search_commands":
        keyword = str(body.get("keyword") or body.get("commandName") or "").strip()
        if not keyword:
            return {"success": False, "message": "keyword 不能为空"}
        results = search_registered_commands(keyword, threshold=0.25, top_k=50)
        return {"success": True, "message": "ok", "searchResults": results}

    if action == "execute_command":
        command_name = str(body.get("commandName") or "").strip()
        argument = str(body.get("argument") or "").strip()
        return execute_command(command_name, argument)

    return {"success": False, "message": f"未知 action: {action}"}


def handle_bridge_json(raw: str) -> str:
    try:
        body = json.loads(raw) if raw.strip() else {}
    except json.JSONDecodeError as ex:
        return json.dumps(
            {"success": False, "message": f"JSON 解析失败: {ex}"},
            ensure_ascii=False,
        )
    if not isinstance(body, dict):
        body = {}
    result = handle_bridge_request(body)
    return json.dumps(result, ensure_ascii=False)
