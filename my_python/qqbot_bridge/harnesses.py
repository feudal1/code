from __future__ import annotations

import asyncio
import os
import shutil
from dataclasses import dataclass
from pathlib import Path

from .config import Settings


@dataclass(frozen=True)
class HarnessResult:
    name: str
    ok: bool
    text: str


def _clean_output(value: bytes | None, limit: int = 7000) -> str:
    text = (value or b"").decode("utf-8", "replace").strip()
    if len(text) > limit:
        return text[-limit:]
    return text


def _prompt(user_text: str, screenshot: Path) -> str:
    return (
        "你是 QQ 远程助手。用户通过 QQ 发来下面这句话；附件是当前桌面截图。\n"
        "请结合截图和当前工作区回答，先给结论，再给最少必要的操作建议。\n"
        "默认只分析和规划，不要修改文件、删除数据或启动外部服务；只有用户明确要求执行时才说明需要执行的步骤。\n\n"
        f"【用户消息】\n{user_text}\n\n"
        f"【截图文件】\n{screenshot}"
    )


async def _run(argv: list[str], *, cwd: Path, timeout: float) -> HarnessResult:
    label = argv[0]
    try:
        proc = await asyncio.create_subprocess_exec(
            *argv,
            cwd=str(cwd),
            stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.PIPE,
            env=os.environ.copy(),
        )
    except Exception as exc:
        return HarnessResult(label, False, f"启动失败：{exc}")
    try:
        out, err = await asyncio.wait_for(proc.communicate(), timeout=timeout)
    except asyncio.TimeoutError:
        proc.kill()
        await proc.communicate()
        return HarnessResult(label, False, f"超时（>{timeout:.0f}s）")
    text = _clean_output(out)
    if proc.returncode:
        detail = _clean_output(err) or text or f"退出码 {proc.returncode}"
        return HarnessResult(label, False, detail)
    return HarnessResult(label, True, text or "（没有文本输出）")


async def run_glm(settings: Settings, user_text: str, screenshot: Path) -> HarnessResult:
    if not settings.glm_cli.is_file():
        return HarnessResult("glm", False, f"找不到 ZCode/GLM CLI：{settings.glm_cli}")
    mode = settings.glm_mode if settings.allow_edit else "plan"
    argv = [
        "node",
        str(settings.glm_cli),
        "--prompt",
        _prompt(user_text, screenshot),
        "--attach",
        str(screenshot),
        "--cwd",
        str(settings.glm_cwd),
        "--mode",
        mode,
        "--no-color",
    ]
    result = await _run(argv, cwd=settings.glm_cwd, timeout=settings.glm_timeout)
    return HarnessResult("glm", result.ok, result.text)


async def run_codex(settings: Settings, user_text: str, screenshot: Path) -> HarnessResult:
    argv = [
        settings.codex_cli,
        "exec",
        "--image",
        str(screenshot),
        "--cd",
        str(settings.codex_cwd),
        "--ephemeral",
        "--sandbox",
        settings.codex_sandbox,
        _prompt(user_text, screenshot),
    ]
    result = await _run(argv, cwd=settings.codex_cwd, timeout=settings.codex_timeout)
    return HarnessResult("codex", result.ok, result.text)


async def run_cursor(settings: Settings, user_text: str, screenshot: Path) -> HarnessResult:
    cli = settings.cursor_cli
    executable = cli if Path(cli).is_file() else shutil.which(cli)
    if not executable:
        return HarnessResult("cursor", False, f"找不到 Cursor Agent CLI：{cli}")
    argv = [
        executable,
        "--print",
        "--output-format",
        "text",
        "--mode",
        settings.cursor_mode,
        "--workspace",
        str(settings.cursor_cwd),
        "--trust",
        _prompt(user_text, screenshot),
    ]
    result = await _run(argv, cwd=settings.cursor_cwd, timeout=settings.cursor_timeout)
    return HarnessResult("cursor", result.ok, result.text)


async def dispatch(settings: Settings, user_text: str, screenshot: Path) -> list[HarnessResult]:
    runners = {
        "glm": run_glm,
        "codex": run_codex,
        "cursor": run_cursor,
    }
    selected = [name for name in settings.harnesses if name in runners]
    if not selected:
        return [HarnessResult("dispatcher", False, "QQBOT_HARNESSES 没有可用后端")]
    results = await asyncio.gather(
        *(runners[name](settings, user_text, screenshot) for name in selected)
    )
    return list(results)


def format_reply(results: list[HarnessResult], *, max_chars: int = 6000) -> str:
    chunks: list[str] = []
    for result in results:
        title = "GLM/ZCode" if result.name == "glm" else result.name.upper()
        state = "完成" if result.ok else "失败"
        chunks.append(f"【{title}｜{state}】\n{result.text}")
    text = "\n\n".join(chunks)
    if len(text) > max_chars:
        text = text[: max_chars - 40].rstrip() + "\n…（回复已截短）"
    return text
