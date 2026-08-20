#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把分析结果写到 UTF-8 markdown 文件。"""
import os
import re
import subprocess
import sys
from pathlib import Path

# 强制 stdout 用 utf-8
sys.stdout.reconfigure(encoding='utf-8')

WORKSPACE = Path(r"E:\code\code")
os.chdir(WORKSPACE)

TARGETS = [
    "csharp_cad/cad_loader/CadCommandBridge.cs",
    "csharp_cad/cad_loader/CadLoaderCommands.cs",
    "csharp_cad/cad_plugin/PluginCore.cs",
    "csharp_cad/cad_plugin/readme",
    "csharp_sw/share/src/asm/asm2bom.cs",
]

raw = Path(".git-pr-backup/all-modified.patch").read_bytes()
if raw[:2] == b"\xff\xfe":
    enc = "utf-16-le"
elif raw[:3] == b"\xef\xbb\xbf":
    enc = "utf-8-sig"
else:
    enc = "utf-8"
patch_text = raw.decode(enc, errors="replace")

# 用更稳的解析：把 patch 切成段
sections = re.split(r'(?=^diff --git )', patch_text, flags=re.MULTILINE)
file_patches = {}
for sec in sections:
    if not sec.startswith("diff --git "):
        continue
    m = re.match(r'diff --git a/(.+?) b/(.+?)\n', sec)
    if not m:
        # 处理带空格/特殊字符的 quoted 路径
        m = re.match(r'diff --git "a/(.+?)" "b/(.+?)"\n', sec)
    if m:
        file_patches[m.group(1)] = sec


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


# 输出到文件
out = Path(".git-pr-backup/local-only-vs-origin-master.md")
with out.open("w", encoding="utf-8") as fh:
    fh.write("# 本地独有的内容（vs origin/master b2ec303）\n\n")
    fh.write("远端 AI 想知道你本地这 5 个文件里有哪些代码是**远端没有的**。\n\n")
    fh.write(f"分析时间：{Path('.git-pr-backup/all-modified.patch').stat().st_mtime}\n")
    fh.write(f"origin/master 当时版本：b2ec303\n\n")
    fh.write("---\n\n")

    for f in TARGETS:
        fh.write(f"## `{f}`\n\n")
        head_text = get_head(f)
        remote_text = get_origin_master(f)
        patch = file_patches.get(f, "")

        if not patch:
            fh.write("_(all-modified.patch 里没这个文件，可能本地=HEAD)_ \n\n")
            continue

        local_text = reconstruct_local(head_text, patch)
        local_lines = local_text.splitlines()
        remote_lines = remote_text.splitlines()
        local_set = set(local_lines)
        remote_set = set(remote_lines)
        only_in_local = sorted(local_set - remote_set)
        only_in_remote = sorted(remote_set - local_set)

        fh.write(f"- 本地：{len(local_lines)} 行\n")
        fh.write(f"- 远端：{len(remote_lines)} 行\n")
        fh.write(f"- **本地独有(去重)：{len(only_in_local)} 行**\n")
        fh.write(f"- 远端独有(去重)：{len(only_in_remote)} 行\n\n")

        if only_in_local:
            fh.write(f"### 本地独有的具体内容（{len(only_in_local)} 行）\n\n")
            fh.write("```csharp\n")
            # 保留顺序（按本地文件中出现的位置）
            seen = set()
            for i, line in enumerate(local_lines, 1):
                if line in only_in_local and line not in seen and line.strip():
                    fh.write(f"L{i:>5}: {line}\n")
                    seen.add(line)
            fh.write("```\n\n")
        else:
            fh.write("_本地独有内容为空，远端是真正的超集_\n\n")

        fh.write("---\n\n")

    # 总结
    fh.write("## 总结\n\n")
    fh.write("**5 个文件里，本地独有内容（去重）总览：**\n\n")
    for f in TARGETS:
        head_text = get_head(f)
        remote_text = get_origin_master(f)
        patch = file_patches.get(f, "")
        if not patch:
            fh.write(f"- `{f}`：0 行（本地=HEAD，无 patch）\n")
            continue
        local_text = reconstruct_local(head_text, patch)
        local_lines = local_text.splitlines()
        remote_lines = remote_text.splitlines()
        only_in_local = set(local_lines) - set(remote_lines)
        fh.write(f"- `{f}`：{len(only_in_local)} 行独有\n")

print(f"[OK] 写入: {out}")
print(f"[OK] 文件大小: {out.stat().st_size} 字节")
