#!/usr/bin/env python3
# -*- coding: utf-8 -*-
import hashlib
import subprocess
import sys
import os

WORKSPACE = r"E:\code\code"
os.chdir(WORKSPACE)

files = [
    ".vscode/scripts/register-cad-plugin.ps1",
    ".vscode/scripts/register-caxa-plugin.ps1",
    ".vscode/scripts/register-sw-plugin.ps1",
    "csharp_cad/cad_plugin/src/cad/obb_annotation.cs",
]

for f in files:
    local_path = f
    local_exists = os.path.exists(local_path)
    local_lines = []
    if local_exists:
        with open(local_path, "r", encoding="utf-8") as fh:
            local_lines = fh.read().splitlines()

    res = subprocess.run(
        ["git", "show", f"origin/master:{f}"],
        capture_output=True,
    )
    if res.returncode != 0:
        print(f"{f}\n  远端不存在此文件")
        continue
    remote_text = res.stdout.decode("utf-8", errors="replace")
    remote_lines = remote_text.splitlines()

    # 集合比较（去重后）
    local_set = set(local_lines)
    remote_set = set(remote_lines)
    local_only_unique = len(local_set - remote_set)
    remote_only_unique = len(remote_set - local_set)

    # 顺序比较（按行号）
    order_diffs = 0
    maxlen = max(len(local_lines), len(remote_lines))
    for i in range(maxlen):
        ll = local_lines[i] if i < len(local_lines) else None
        rl = remote_lines[i] if i < len(remote_lines) else None
        if ll != rl:
            order_diffs += 1

    # 哈希
    local_hash = hashlib.sha256(open(local_path, "rb").read()).hexdigest() if local_exists else "N/A"
    remote_hash = hashlib.sha256(res.stdout).hexdigest()

    print(f"\n=== {f} ===")
    print(f"  本地: {len(local_lines)} 行, sha256={local_hash[:12]}…")
    print(f"  远端: {len(remote_lines)} 行, sha256={remote_hash[:12]}…")
    print(f"  唯一行(去重) 本地独有={local_only_unique}  远端独有={remote_only_unique}")
    print(f"  顺序不同的行: {order_diffs}")
    if local_hash == remote_hash:
        print(f"  → 完全一致")
    else:
        print(f"  → 不一致")
