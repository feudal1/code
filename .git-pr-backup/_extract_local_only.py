#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
从 all-modified.patch (本地 vs HEAD) 还原本地文件，
再与 origin/master 对比，输出本地独有的内容。
patch 文件是 PowerShell 生成的，UTF-16 LE BOM。
"""
import os
import re
import subprocess
from pathlib import Path

WORKSPACE = Path(r"E:\code\code")
os.chdir(WORKSPACE)

TARGETS = [
    "csharp_cad/cad_loader/CadCommandBridge.cs",
    "csharp_cad/cad_loader/CadLoaderCommands.cs",
    "csharp_cad/cad_plugin/PluginCore.cs",
    "csharp_cad/cad_plugin/readme",
    "csharp_sw/share/src/asm/asm2bom.cs",
]

# 智能检测编码：读前 2 字节
raw = Path(".git-pr-backup/all-modified.patch").read_bytes()
if raw[:2] == b"\xff\xfe":
    enc = "utf-16-le"
elif raw[:3] == b"\xef\xbb\xbf":
    enc = "utf-8-sig"
else:
    enc = "utf-8"
patch_text = raw.decode(enc, errors="replace")
print(f"[patch 编码] {enc}, {len(patch_text)} 字符\n")

# 解析每个文件的 patch
file_patches = {}
current_file = None
current_lines = []

for line in patch_text.splitlines(keepends=True):
    if line.startswith("diff --git a/"):
        if current_file:
            file_patches[current_file] = "".join(current_lines)
        m = re.match(r'diff --git a/(.+?) b/(.+?)(?:\s|$)', line)
        if m:
            current_file = m.group(1).strip('"')
        else:
            current_file = None
        current_lines = [line]
    elif current_file is not None:
        current_lines.append(line)

if current_file:
    file_patches[current_file] = "".join(current_lines)

print(f"[patch 解析] 共 {len(file_patches)} 个文件\n")
print("包含的文件列表（前 10 个）：")
for k in list(file_patches.keys())[:10]:
    print(f"  - {k}")


def reconstruct_local(head_text: str, patch: str) -> str:
    head_lines = head_text.splitlines(keepends=True)
    result = []
    hunk_re = re.compile(r"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")
    pos = 0
    i = 0
    patch_lines = patch.splitlines(keepends=True)
    while i < len(patch_lines):
        line = patch_lines[i]
        m = hunk_re.match(line)
        if not m:
            i += 1
            continue
        old_start = int(m.group(1))
        target_idx = old_start - 1
        while pos < target_idx and pos < len(head_lines):
            result.append(head_lines[pos])
            pos += 1
        i += 1
        while i < len(patch_lines):
            hline = patch_lines[i]
            if hline.startswith("@@") or hline.startswith("diff --git"):
                break
            if hline.startswith("---") or hline.startswith("+++"):
                i += 1
                continue
            if hline.startswith("-"):
                pos += 1
            elif hline.startswith("+"):
                result.append(hline[1:])
            else:
                if pos < len(head_lines):
                    result.append(head_lines[pos])
                    pos += 1
            i += 1
    while pos < len(head_lines):
        result.append(head_lines[pos])
        pos += 1
    return "".join(result)


def get_origin_master(path: str) -> str:
    res = subprocess.run(["git", "show", f"origin/master:{path}"], capture_output=True)
    return res.stdout.decode("utf-8", errors="replace") if res.returncode == 0 else ""


def get_head(path: str) -> str:
    res = subprocess.run(["git", "show", f"HEAD:{path}"], capture_output=True)
    return res.stdout.decode("utf-8", errors="replace") if res.returncode == 0 else ""


for f in TARGETS:
    print(f"\n{'='*70}")
    print(f"=== {f} ===")
    print('='*70)

    head_text = get_head(f)
    remote_text = get_origin_master(f)
    patch = file_patches.get(f, "")

    if not patch:
        print("  (all-modified.patch 里没这个文件)")
        continue

    local_text = reconstruct_local(head_text, patch)
    local_lines = local_text.splitlines()
    remote_lines = remote_text.splitlines()

    local_set = set(local_lines)
    remote_set = set(remote_lines)
    only_in_local = local_set - remote_set
    only_in_remote = remote_set - local_set

    print(f"  本地: {len(local_lines)} 行, 远端: {len(remote_lines)} 行")
    print(f"  本地独有(去重): {len(only_in_local)} 行")
    print(f"  远端独有(去重): {len(only_in_remote)} 行")
    print()
    if only_in_local:
        print(f"  --- 本地独有的具体行（最多 60 行）---")
        shown = 0
        for i, line in enumerate(local_lines, 1):
            if line in only_in_local and line.strip():
                snippet = line.strip()[:140]
                print(f"    L{i:>5}: {snippet}")
                shown += 1
                if shown >= 60:
                    print(f"    ... 还有 {len(only_in_local) - shown} 行省略")
                    break
