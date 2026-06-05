from __future__ import annotations

import os
import sys
from pathlib import Path


def load_env() -> None:
    """从 api_key.py / .env 补全密钥（不覆盖已有环境变量）。"""
    root = Path(__file__).resolve().parents[1]
    if str(root) not in sys.path:
        sys.path.insert(0, str(root))

    try:
        import api_key  # type: ignore

        _set_if_empty("DASHSCOPE_API_KEY", getattr(api_key, "DASHSCOPE_API_KEY", None))
        _set_if_empty("LLM_API_KEY", getattr(api_key, "LLM_API_KEY", None))
        _set_if_empty(
            "LLM_API_KEY",
            getattr(api_key, "OPENROUTER_API_KEY", None),
        )
        _set_if_empty("LLM_BASE_URL", getattr(api_key, "LLM_BASE_URL", None))
        _set_if_empty("LLM_MODEL", getattr(api_key, "LLM_MODEL", None))
        _set_if_empty("LLM_PROVIDER", getattr(api_key, "LLM_PROVIDER", None))
        for env_name in (
            "SPICYCHAT_CHARACTER_ID",
            "SPICYCHAT_USER_PERSONA_ID",
            "SPICYCHAT_GUEST_USER_ID",
            "SPICYCHAT_CONVERSATION_ID",
            "SPICYCHAT_APP_ID",
            "SPICYCHAT_LANGUAGE",
            "SPICYCHAT_MAX_NEW_TOKENS",
            "SPICYCHAT_TOP_P",
            "SPICYCHAT_TOP_K",
        ):
            _set_if_empty(env_name, getattr(api_key, env_name, None))
        _set_if_empty("DEEPSEEK_API_KEY", getattr(api_key, "DEEPSEEK_API_KEY", None))
        _set_if_empty(
            "DEEPSEEK_API_KEY",
            getattr(api_key, "deepseek_OPENAI_API_KEY", None),
        )
        _set_if_empty(
            "DEEPSEEK_BASE_URL",
            getattr(api_key, "deepseek_OPENAI_API_URL", None),
        )
        _set_if_empty(
            "DEEPSEEK_MODEL",
            getattr(api_key, "deepseek_MODEL_NAME", None),
        )
        _set_if_empty("BOCHA_API_KEY", getattr(api_key, "BOCHA_API_KEY", None))
        _set_if_empty("SERPER_API_KEY", getattr(api_key, "SERPER_API_KEY", None))
        _set_if_empty("TAVILY_API_KEY", getattr(api_key, "TAVILY_API_KEY", None))
    except ImportError:
        pass

    env_file = Path(__file__).resolve().parent / ".env"
    if env_file.is_file():
        for line in env_file.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            k, _, v = line.partition("=")
            _set_if_empty(k.strip(), v.strip().strip('"').strip("'"))


def _set_if_empty(key: str, value: str | None) -> None:
    if value and not os.environ.get(key):
        os.environ[key] = value.strip()
