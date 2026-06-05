from __future__ import annotations

import base64
import os
import tempfile
import urllib.request
from typing import Any

from .http_retry import post_json

DASHSCOPE_TTS_URL = (
    "https://dashscope.aliyuncs.com/api/v1/services/audio/tts/SpeechSynthesizer"
)


def synthesize_speech(
    text: str,
    *,
    model: str,
    voice: str,
    api_key: str | None = None,
    rate: float = 1.0,
    pitch: float = 1.0,
    instruction: str | None = None,
) -> bytes:
    key = (api_key or os.environ.get("DASHSCOPE_API_KEY") or "").strip()
    if not key:
        raise RuntimeError("未配置 DASHSCOPE_API_KEY")

    inp: dict[str, Any] = {
        "text": text,
        "voice": voice,
        "format": "mp3",
        "sample_rate": 22050,
        "rate": rate,
        "pitch": pitch,
    }
    if instruction:
        inp["instruction"] = instruction

    data = post_json(
        DASHSCOPE_TTS_URL,
        {"model": model, "input": inp},
        {"Authorization": f"Bearer {key}"},
        timeout=90,
        service_name="CosyVoice TTS",
    )
    audio = (data.get("output") or {}).get("audio") or {}
    raw = audio.get("data")
    if raw:
        return base64.b64decode(raw)
    url = audio.get("url")
    if url:
        with urllib.request.urlopen(url, timeout=60) as resp:
            return resp.read()
    raise RuntimeError(f"CosyVoice 未返回音频: {data}")


def speak_text(
    text: str,
    *,
    model: str = "cosyvoice-v3-flash",
    voice: str = "longxian_v3",
    rate: float = 1.02,
    pitch: float = 1.06,
    instruction: str | None = None,
) -> None:
    if not text or text.isspace():
        return

    from ptools.tts.tts import play_mp3_bytes

    audio = synthesize_speech(
        text,
        model=model,
        voice=voice,
        rate=rate,
        pitch=pitch,
        instruction=instruction,
    )
    with tempfile.NamedTemporaryFile(suffix=".mp3", delete=False) as temp_file:
        temp_path = temp_file.name
        temp_file.write(audio)
    try:
        play_mp3_bytes(temp_path)
    finally:
        try:
            os.unlink(temp_path)
        except OSError:
            pass
