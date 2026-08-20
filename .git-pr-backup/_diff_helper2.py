#!/usr/bin/env python3
# -*- coding: utf-8 -*-
import hashlib
import subprocess
import os

WORKSPACE = r"E:\code\code"
os.chdir(WORKSPACE)

# 5 modified 文件可能有真实差异
files = [
    "csharp_cad/cad_loader/CadCommandBridge.cs",
    "csharp_cad/cad_loader/CadLoaderCommands.cs",
    "csharp_cad/cad_plugin/PluginCore.cs",
    "csharp_cad/cad_plugin/readme",
    "csharp_sw/share/src/asm/asm2bom.cs",
]

for f in files:
    local_path = f
    with open(local_path, "rb") as fh:
        local_bytes = fh.read()
    local_text = local_bytes.decode("utf-8", errors="replace")
    local_lines = local_text.splitlines()

    res = subprocess.run(
        ["git", "show", f"origin/master:{f}"],
        capture_output=True,
    )
    if res.returncode != 0:
        print(f"{f}: REMOTE MISSING")
        continue
    remote_bytes = res.stdout
    remote_text = remote_bytes.decode("utf-8", errors="replace")
    remote_lines = remote_text.splitlines()

    local_set = set(local_lines)
    remote_set = set(remote_lines)
    local_only_unique = len(local_set - remote_set)
    remote_only_unique = len(remote_set - local_set)

    order_diffs = 0
    maxlen = max(len(local_lines), len(remote_lines))
    diff_positions = []
    for i in range(maxlen):
        ll = local_lines[i] if i < len(local_lines) else None
        rl = remote_lines[i] if i < len(remote_lines) else None
        if ll != rl:
            order_diffs += 1
            if len(diff_positions) < 5:
                diff_positions.append(i + 1)

    local_hash = hashlib.sha256(local_bytes).hexdigest()
    remote_hash = hashlib.sha256(remote_bytes).hexdigest()

    print(f"\n=== {f} ===")
    print(f"  本地: {len(local_lines)} 行 ({len(local_bytes)} byte), sha256={local_hash[:12]}…")
    print(f"  远端: {len(remote_lines)} 行 ({len(remote_bytes)} byte), sha256={remote_hash[:12]}…")
    print(f"  唯一行(去重): 本地独有={local_only_unique}  远端独有={remote_only_unique}")
    print(f"  顺序不同位置: {order_diffs} 个" + (f" (前 5 个: {diff_positions})" if diff_positions else ""))
    if local_hash == remote_hash:
        print(f"  >>> 完全一致（仅字节级差异：BOM/CRLF）")
    else:
        print(f"  >>> 内容有实质差异")
