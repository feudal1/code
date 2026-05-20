from __future__ import annotations

import os
from typing import Any

from .http_retry import post_json
from .utils import extract_json_object

DEFAULT_BASE = "https://api.deepseek.com"


def _api_config(
    api_key: str | None, base_url: str | None, model: str | None
) -> tuple[str, str, str]:
    key = (api_key or os.environ.get("DEEPSEEK_API_KEY") or "").strip()
    if not key:
        raise RuntimeError("未配置 DEEPSEEK_API_KEY")
    root = (base_url or os.environ.get("DEEPSEEK_BASE_URL") or DEFAULT_BASE).rstrip(
        "/"
    )
    m = model or os.environ.get("DEEPSEEK_MODEL", "deepseek-chat")
    return key, f"{root}/chat/completions", m


def chat_json(
    messages: list[dict[str, Any]],
    *,
    model: str,
    api_key: str | None = None,
    base_url: str | None = None,
    temperature: float = 0.6,
) -> dict[str, Any]:
    key, url, m = _api_config(api_key, base_url, model)
    data = post_json(
        url,
        {
            "model": m,
            "messages": messages,
            "temperature": temperature,
            "response_format": {"type": "json_object"},
        },
        {"Authorization": f"Bearer {key}"},
        service_name="DeepSeek",
    )
    text = data["choices"][0]["message"]["content"]
    parsed = extract_json_object(text)
    if parsed:
        return parsed
    return {"reply": text, "should_speak": True, "events_to_append": []}


def chat_text(
    messages: list[dict[str, Any]],
    *,
    model: str,
    api_key: str | None = None,
    base_url: str | None = None,
    temperature: float = 0.5,
) -> str:
    key, url, m = _api_config(api_key, base_url, model)
    data = post_json(
        url,
        {"model": m, "messages": messages, "temperature": temperature},
        {"Authorization": f"Bearer {key}"},
        service_name="DeepSeek",
    )
    return (data["choices"][0]["message"]["content"] or "").strip()
