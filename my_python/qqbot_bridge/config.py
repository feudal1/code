from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[2]
MY_PYTHON_ROOT = REPO_ROOT / "my_python"
DEFAULT_SCREENSHOT_DIR = Path(r"E:\my_data\qqbot_screenshots")
DEFAULT_ZCODE_CLI = Path(r"D:\zcode\resources\glm\zcode.cjs")
DEFAULT_CURSOR_CLI = Path(os.environ.get("LOCALAPPDATA", "")) / "cursor-agent" / "agent.cmd"


def _env(name: str, default: str = "") -> str:
    return os.environ.get(name, default).strip()


def _env_bool(name: str, default: bool) -> bool:
    raw = _env(name)
    if not raw:
        return default
    return raw.lower() in {"1", "true", "yes", "on", "y"}


def _env_int(name: str, default: int) -> int:
    raw = _env(name)
    try:
        return int(raw) if raw else default
    except ValueError:
        return default


def _env_float(name: str, default: float) -> float:
    raw = _env(name)
    try:
        return float(raw) if raw else default
    except ValueError:
        return default


@dataclass(frozen=True)
class Settings:
    qq_appid: str
    qq_secret: str
    qq_allowed_openid: str
    screenshot_dir: Path
    screenshot_max_width: int
    screenshot_jpeg_quality: int
    harnesses: tuple[str, ...]
    glm_cli: Path
    glm_cwd: Path
    glm_mode: str
    cursor_cli: str
    cursor_cwd: Path
    cursor_mode: str
    codex_cli: str
    codex_cwd: Path
    codex_sandbox: str
    codex_timeout: float
    glm_timeout: float
    cursor_timeout: float
    qq_reply_timeout: float
    qq_chunk_size: int
    allow_edit: bool

    @classmethod
    def from_env(cls) -> "Settings":
        harnesses = tuple(
            x.strip().lower()
            for x in _env("QQBOT_HARNESSES", "glm,codex,cursor").split(",")
            if x.strip()
        )
        glm_mode = _env("QQBOT_GLM_MODE", "plan").lower()
        if glm_mode not in {"plan", "build", "edit", "yolo"}:
            glm_mode = "plan"
        cursor_mode = _env("QQBOT_CURSOR_MODE", "plan").lower()
        if cursor_mode not in {"plan", "ask"}:
            cursor_mode = "plan"
        codex_sandbox = _env("QQBOT_CODEX_SANDBOX", "read-only").lower()
        if codex_sandbox not in {"read-only", "workspace-write", "danger-full-access"}:
            codex_sandbox = "read-only"

        return cls(
            qq_appid=_env("QQBOT_APPID", _env("QQ_APPID")),
            qq_secret=_env("QQBOT_SECRET", _env("QQ_SECRET")),
            qq_allowed_openid=_env("QQBOT_ALLOWED_OPENID"),
            screenshot_dir=Path(_env("QQBOT_SCREENSHOT_DIR", str(DEFAULT_SCREENSHOT_DIR))),
            screenshot_max_width=max(640, _env_int("QQBOT_SCREENSHOT_MAX_WIDTH", 1600)),
            screenshot_jpeg_quality=min(95, max(50, _env_int("QQBOT_SCREENSHOT_JPEG_QUALITY", 82))),
            harnesses=harnesses,
            glm_cli=Path(_env("QQBOT_GLM_CLI", str(DEFAULT_ZCODE_CLI))),
            glm_cwd=Path(_env("QQBOT_GLM_CWD", str(REPO_ROOT))),
            glm_mode=glm_mode,
            cursor_cli=_env(
                "QQBOT_CURSOR_CLI",
                str(DEFAULT_CURSOR_CLI) if DEFAULT_CURSOR_CLI.is_file() else "agent",
            ),
            cursor_cwd=Path(_env("QQBOT_CURSOR_CWD", str(REPO_ROOT))),
            cursor_mode=cursor_mode,
            codex_cli=_env("QQBOT_CODEX_CLI", "codex"),
            codex_cwd=Path(_env("QQBOT_CODEX_CWD", str(REPO_ROOT))),
            codex_sandbox=codex_sandbox,
            codex_timeout=max(10.0, _env_float("QQBOT_CODEX_TIMEOUT", 180.0)),
            glm_timeout=max(10.0, _env_float("QQBOT_GLM_TIMEOUT", 240.0)),
            cursor_timeout=max(10.0, _env_float("QQBOT_CURSOR_TIMEOUT", 240.0)),
            qq_reply_timeout=max(30.0, _env_float("QQBOT_REPLY_TIMEOUT", 300.0)),
            qq_chunk_size=min(1800, max(200, _env_int("QQBOT_CHUNK_SIZE", 1500))),
            allow_edit=_env_bool("QQBOT_ALLOW_EDIT", False),
        )


def load_local_env() -> None:
    """Load local env files without overwriting a process-level secret."""
    candidates = [MY_PYTHON_ROOT / ".env", MY_PYTHON_ROOT / "game_buddy" / ".env"]
    for env_file in candidates:
        if not env_file.is_file():
            continue
        for raw in env_file.read_text(encoding="utf-8").splitlines():
            line = raw.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, value = line.split("=", 1)
            key = key.strip()
            value = value.strip().strip('"').strip("'")
            if key and value and not os.environ.get(key):
                os.environ[key] = value
