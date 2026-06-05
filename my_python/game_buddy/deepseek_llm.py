from __future__ import annotations

import os
import uuid
from typing import Any

from .http_retry import post_json
from .utils import extract_json_object

# 默认 Uncensored Chat（少审查，OpenAI 兼容）
DEFAULT_BASE = "https://uncensored.chat/api/v1"
DEFAULT_MODEL = "uncensored-v2"

SPICYCHAT_DEFAULT_BASE = "https://prod.nd-api.com"

_spicychat_session_conversation: str | None = None


def _is_spicychat(base_url: str, *, provider: str | None = None) -> bool:
    if (provider or os.environ.get("LLM_PROVIDER", "")).strip().lower() == "spicychat":
        return True
    low = base_url.lower()
    return "nd-api.com" in low or "spicychat" in low


def _resolve_base_url(base_url: str | None) -> str:
    return (
        base_url
        or os.environ.get("LLM_BASE_URL")
        or os.environ.get("OPENROUTER_BASE_URL")
        or os.environ.get("DEEPSEEK_BASE_URL")
        or DEFAULT_BASE
    ).rstrip("/")


def _resolve_model(model: str | None, base_url: str) -> str:
    if model:
        return model
    if _is_spicychat(base_url):
        return os.environ.get("LLM_MODEL") or "default"
    if "openrouter" in base_url.lower():
        return (
            os.environ.get("LLM_MODEL")
            or os.environ.get("OPENROUTER_MODEL")
            or "cognitivecomputations/dolphin-mistral-24b-venice-edition:free"
        )
    if "uncensored.chat" in base_url.lower():
        return os.environ.get("LLM_MODEL") or DEFAULT_MODEL
    return (
        os.environ.get("LLM_MODEL")
        or os.environ.get("DEEPSEEK_MODEL")
        or "deepseek-chat"
    )


def _resolve_api_key(api_key: str | None, base_url: str) -> str:
    if api_key:
        return api_key.strip()
    if "openrouter" in base_url.lower():
        key = (
            os.environ.get("LLM_API_KEY")
            or os.environ.get("OPENROUTER_API_KEY")
            or ""
        ).strip()
        if not key:
            if os.environ.get("DEEPSEEK_API_KEY", "").strip():
                raise RuntimeError(
                    "已切到 OpenRouter，但 .env 里只有 DEEPSEEK_API_KEY，不能混用。"
                    "请到 https://openrouter.ai/keys 申请密钥，"
                    "写入 my_python/game_buddy/.env：LLM_API_KEY=sk-or-v1-..."
                )
            raise RuntimeError(
                "未配置 LLM_API_KEY（OpenRouter 申请：https://openrouter.ai/keys）"
            )
        if not key.startswith("sk-or-"):
            raise RuntimeError(
                "OpenRouter 密钥需以 sk-or-v1- 开头。"
                "请把 LLM_API_KEY 设为 OpenRouter 的 key，不要用 DeepSeek 的 sk- key。"
            )
        return key
    if "deepseek" not in base_url.lower():
        key = (os.environ.get("LLM_API_KEY") or "").strip()
        if not key:
            raise RuntimeError(
                f"未配置 LLM_API_KEY（当前 llm_base_url={base_url}）"
            )
        return key
    return (
        os.environ.get("LLM_API_KEY")
        or os.environ.get("DEEPSEEK_API_KEY")
        or ""
    ).strip()


def _spicychat_field(name: str, explicit: str | None = None) -> str:
    if explicit and str(explicit).strip():
        return str(explicit).strip()
    env_key = f"SPICYCHAT_{name.upper()}"
    val = os.environ.get(env_key, "").strip()
    if val:
        return val
    raise RuntimeError(
        f"SpicyChat 需配置 {env_key} 或 config.yaml 的 spicychat_{name}"
    )


def _resolve_spicychat_conversation_id(explicit: str | None) -> str:
    global _spicychat_session_conversation
    if explicit and str(explicit).strip():
        return str(explicit).strip()
    env = os.environ.get("SPICYCHAT_CONVERSATION_ID", "").strip()
    if env:
        return env
    if _spicychat_session_conversation is None:
        _spicychat_session_conversation = str(uuid.uuid4())
    return _spicychat_session_conversation


def _spicychat_chat_url(base_url: str) -> str:
    root = base_url.rstrip("/")
    if root.endswith("/chat"):
        return root
    return f"{root}/chat"


def _messages_to_spicychat_message(
    messages: list[dict[str, Any]], *, json_mode: bool = False
) -> str:
    role_labels = {"system": "系统", "user": "用户", "assistant": "助手"}
    parts: list[str] = []
    for m in messages:
        role = str(m.get("role", "user"))
        content = m.get("content", "")
        if isinstance(content, list):
            content = "\n".join(
                str(x.get("text", x)) if isinstance(x, dict) else str(x)
                for x in content
            )
        label = role_labels.get(role, role)
        parts.append(f"[{label}]\n{content}")
    text = "\n\n".join(parts)
    if json_mode:
        text += "\n\n请严格只输出一个 JSON 对象，不要 markdown 代码块或其它说明。"
    return text


def _extract_spicychat_text(data: dict[str, Any]) -> str:
    if isinstance(data.get("message"), str):
        return data["message"].strip()
    if isinstance(data.get("message"), dict):
        inner = data["message"]
        for key in ("content", "text", "message"):
            if isinstance(inner.get(key), str) and inner[key].strip():
                return inner[key].strip()
    for key in ("content", "text", "reply", "response", "bot_message", "assistant_message"):
        val = data.get(key)
        if isinstance(val, str) and val.strip():
            return val.strip()
    nested = data.get("data")
    if isinstance(nested, dict):
        return _extract_spicychat_text(nested)
    messages = data.get("messages")
    if isinstance(messages, list) and messages:
        last = messages[-1]
        if isinstance(last, dict):
            for key in ("content", "message", "text"):
                if isinstance(last.get(key), str) and last[key].strip():
                    return last[key].strip()
    keys = ", ".join(sorted(data.keys())[:12])
    raise RuntimeError(f"SpicyChat 响应无法解析（字段: {keys}）")


def _spicychat_chat(
    messages: list[dict[str, Any]],
    *,
    api_key: str | None,
    base_url: str | None,
    model: str | None,
    temperature: float,
    json_mode: bool = False,
    spicychat_character_id: str | None = None,
    spicychat_user_persona_id: str | None = None,
    spicychat_guest_user_id: str | None = None,
    spicychat_conversation_id: str | None = None,
    spicychat_app_id: str | None = None,
    spicychat_country: str | None = None,
    spicychat_language: str | None = None,
    spicychat_max_new_tokens: int | None = None,
    spicychat_top_p: float | None = None,
    spicychat_top_k: int | None = None,
) -> str:
    root = _resolve_base_url(base_url)
    if not _is_spicychat(root):
        root = SPICYCHAT_DEFAULT_BASE
    key = _resolve_api_key(api_key, root)
    url = _spicychat_chat_url(root)
    inference_model = _resolve_model(model, root)
    character_id = _spicychat_field("character_id", spicychat_character_id)
    user_persona_id = _spicychat_field("user_persona_id", spicychat_user_persona_id)
    guest_user_id = _spicychat_field("guest_user_id", spicychat_guest_user_id)
    conversation_id = _resolve_spicychat_conversation_id(spicychat_conversation_id)
    app_id = (
        spicychat_app_id
        or os.environ.get("SPICYCHAT_APP_ID", "spicychat")
    ).strip()
    country = spicychat_country if spicychat_country is not None else os.environ.get(
        "SPICYCHAT_COUNTRY", ""
    )
    language = (
        spicychat_language
        or os.environ.get("SPICYCHAT_LANGUAGE", "zh")
    ).strip()
    max_tokens = spicychat_max_new_tokens or int(
        os.environ.get("SPICYCHAT_MAX_NEW_TOKENS", "512")
    )
    top_p = spicychat_top_p if spicychat_top_p is not None else float(
        os.environ.get("SPICYCHAT_TOP_P", "0.7")
    )
    top_k = spicychat_top_k if spicychat_top_k is not None else int(
        os.environ.get("SPICYCHAT_TOP_K", "90")
    )

    body: dict[str, Any] = {
        "conversation_id": conversation_id,
        "autopilot": False,
        "character_id": character_id,
        "continue_chat": False,
        "inference_model": inference_model,
        "inference_settings": {
            "max_new_tokens": max_tokens,
            "temperature": temperature,
            "top_p": top_p,
            "top_k": top_k,
        },
        "language": language,
        "message": _messages_to_spicychat_message(messages, json_mode=json_mode),
        "user_persona_id": user_persona_id,
    }
    headers = {
        "Authorization": f"Bearer {key}",
        "x-app-id": app_id,
        "x-country": country or "",
        "x-guest-userid": guest_user_id,
        "Origin": "https://spicychat.ai",
    }
    data = post_json(url, body, headers, service_name="SpicyChat")
    new_cid = data.get("conversation_id")
    if isinstance(new_cid, str) and new_cid.strip():
        global _spicychat_session_conversation
        _spicychat_session_conversation = new_cid.strip()
    return _extract_spicychat_text(data)


def validate_llm_config(cfg: dict[str, Any] | None = None) -> None:
    """启动前检查 LLM 配置，避免 OpenRouter 401 误导。"""
    cfg = cfg or {}
    provider = str(cfg.get("llm_provider", ""))
    base = _resolve_base_url(cfg.get("llm_base_url"))
    _resolve_api_key(cfg.get("llm_api_key"), base)
    if _is_spicychat(base, provider=provider):
        _spicychat_field("character_id", cfg.get("spicychat_character_id"))
        _spicychat_field("user_persona_id", cfg.get("spicychat_user_persona_id"))
        _spicychat_field("guest_user_id", cfg.get("spicychat_guest_user_id"))


def _api_config(
    api_key: str | None, base_url: str | None, model: str | None
) -> tuple[str, str, str]:
    root = _resolve_base_url(base_url)
    key = _resolve_api_key(api_key, root)
    if not key:
        raise RuntimeError(
            "未配置 LLM_API_KEY（Uncensored: https://uncensored.chat；"
            "OpenRouter: https://openrouter.ai/keys；DeepSeek: DEEPSEEK_API_KEY；"
            "SpicyChat: 浏览器 Bearer JWT）"
        )
    m = _resolve_model(model, root)
    return key, f"{root}/chat/completions", m


def _service_label(base_url: str) -> str:
    if _is_spicychat(base_url):
        return "SpicyChat"
    if "uncensored.chat" in base_url:
        return "Uncensored Chat"
    if "openrouter" in base_url:
        return "OpenRouter"
    if "deepseek" in base_url:
        return "DeepSeek"
    return "LLM"


def _spicychat_kwargs(locals_dict: dict[str, Any]) -> dict[str, Any]:
    keys = (
        "spicychat_character_id",
        "spicychat_user_persona_id",
        "spicychat_guest_user_id",
        "spicychat_conversation_id",
        "spicychat_app_id",
        "spicychat_country",
        "spicychat_language",
        "spicychat_max_new_tokens",
        "spicychat_top_p",
        "spicychat_top_k",
    )
    return {k: locals_dict[k] for k in keys if locals_dict.get(k) is not None}


def chat_json(
    messages: list[dict[str, Any]],
    *,
    model: str,
    api_key: str | None = None,
    base_url: str | None = None,
    temperature: float = 0.7,
    json_output: bool = True,
    spicychat_character_id: str | None = None,
    spicychat_user_persona_id: str | None = None,
    spicychat_guest_user_id: str | None = None,
    spicychat_conversation_id: str | None = None,
    spicychat_app_id: str | None = None,
    spicychat_country: str | None = None,
    spicychat_language: str | None = None,
    spicychat_max_new_tokens: int | None = None,
    spicychat_top_p: float | None = None,
    spicychat_top_k: int | None = None,
) -> dict[str, Any]:
    root = _resolve_base_url(base_url)
    sc_kw = _spicychat_kwargs(locals())
    if _is_spicychat(root):
        text = _spicychat_chat(
            messages,
            api_key=api_key,
            base_url=base_url,
            model=model,
            temperature=temperature,
            json_mode=json_output,
            **sc_kw,
        )
        if json_output:
            parsed = extract_json_object(text)
            if parsed:
                return parsed
        return {"reply": text, "should_speak": True, "events_to_append": []}

    key, url, m = _api_config(api_key, base_url, model)
    body: dict[str, Any] = {
        "model": m,
        "messages": messages,
        "temperature": temperature,
    }
    if json_output:
        body["response_format"] = {"type": "json_object"}
    data = post_json(
        url,
        body,
        {"Authorization": f"Bearer {key}"},
        service_name=_service_label(url),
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
    temperature: float = 0.6,
    spicychat_character_id: str | None = None,
    spicychat_user_persona_id: str | None = None,
    spicychat_guest_user_id: str | None = None,
    spicychat_conversation_id: str | None = None,
    spicychat_app_id: str | None = None,
    spicychat_country: str | None = None,
    spicychat_language: str | None = None,
    spicychat_max_new_tokens: int | None = None,
    spicychat_top_p: float | None = None,
    spicychat_top_k: int | None = None,
) -> str:
    root = _resolve_base_url(base_url)
    sc_kw = _spicychat_kwargs(locals())
    if _is_spicychat(root):
        return _spicychat_chat(
            messages,
            api_key=api_key,
            base_url=base_url,
            model=model,
            temperature=temperature,
            **sc_kw,
        ).strip()

    key, url, m = _api_config(api_key, base_url, model)
    data = post_json(
        url,
        {"model": m, "messages": messages, "temperature": temperature},
        {"Authorization": f"Bearer {key}"},
        service_name=_service_label(url),
    )
    return (data["choices"][0]["message"]["content"] or "").strip()
