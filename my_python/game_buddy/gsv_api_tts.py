from __future__ import annotations

import os
import tempfile
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any

from .http_retry import post_json

_TTS_DIR = Path(__file__).resolve().parents[1] / "ptools" / "tts"


def _resolve_ref(path: str | None, default: str) -> str:
    if path:
        p = Path(path)
        if p.is_absolute() and p.exists():
            return str(p)
        candidate = _TTS_DIR / path
        if candidate.exists():
            return str(candidate)
        if p.exists():
            return str(p.resolve())
        raise FileNotFoundError(f"参考音频不存在: {path}")
    candidate = _TTS_DIR / default
    if candidate.exists():
        return str(candidate)
    raise FileNotFoundError(f"默认参考音频不存在: {_TTS_DIR / default}")


def synthesize_via_role(
    text: str,
    *,
    base_url: str,
    role: str,
    text_lang: str = "zh",
    emotion: str | None = None,
    timeout: int = 120,
) -> bytes:
    """调用 GPT-SoVITS api_role 的 /ttsrole（roles/ 里预置好角色模型）。"""
    url = f"{base_url.rstrip('/')}/ttsrole"
    payload: dict[str, Any] = {"text": text, "role": role, "text_lang": text_lang}
    if emotion:
        payload["emotion"] = emotion

    body = urllib.parse.urlencode(payload).encode("utf-8")
    req = urllib.request.Request(url, data=body, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            raw = resp.read()
            ct = resp.headers.get("Content-Type", "")
            if "json" in ct:
                import json

                obj = json.loads(raw.decode("utf-8"))
                if obj.get("audio"):
                    import base64

                    return base64.b64decode(obj["audio"])
                raise RuntimeError(f"GPT-SoVITS 未返回音频: {obj}")
            return raw
    except urllib.error.HTTPError:
        data = post_json(url, payload, {}, timeout=timeout, service_name="GPT-SoVITS ttsrole")
        if isinstance(data, dict) and data.get("audio"):
            import base64

            return base64.b64decode(data["audio"])
        raise


def synthesize_via_ref(
    text: str,
    *,
    base_url: str,
    ref_audio_path: str,
    prompt_text: str,
    prompt_lang: str = "ja",
    text_lang: str = "zh",
    timeout: int = 120,
) -> bytes:
    """调用 GPT-SoVITS api_v2 的 /tts（用参考音频，无需 roles 目录）。"""
    params = {
        "text": text,
        "text_lang": text_lang,
        "ref_audio_path": ref_audio_path,
        "prompt_text": prompt_text,
        "prompt_lang": prompt_lang,
    }
    url = f"{base_url.rstrip('/')}/tts?{urllib.parse.urlencode(params)}"
    with urllib.request.urlopen(url, timeout=timeout) as resp:
        return resp.read()


def speak_text(
    text: str,
    *,
    base_url: str = "http://127.0.0.1:9880",
    role: str | None = None,
    text_lang: str = "zh",
    emotion: str | None = None,
    ref_audio_path: str | None = None,
    prompt_text: str | None = None,
    prompt_lang: str = "ja",
    spk_audio: str = "bu.mp3",
    default_prompt_text: str = "貴方さまの手を、取ってしまうと思うのです。",
) -> None:
    """
    调用本机 GPT-SoVITS API 合成蔚蓝档案等角色语音。

    优先 role（roles/ 预置角色包，社区大量现成资源）；
    失败或无 role 时用 ptools/tts/ 参考音频走 /tts。
    """
    if not text or text.isspace():
        return

    from ptools.tts.tts import play_audio_file

    base = (base_url or os.environ.get("GSV_API_URL") or "http://127.0.0.1:9880").strip()
    audio: bytes | None = None
    last_err: Exception | None = None

    if role:
        try:
            audio = synthesize_via_role(
                text,
                base_url=base,
                role=role,
                text_lang=text_lang,
                emotion=emotion,
            )
        except Exception as e:
            last_err = e

    if audio is None:
        ref = _resolve_ref(ref_audio_path or spk_audio, spk_audio)
        prompt = prompt_text or default_prompt_text
        try:
            audio = synthesize_via_ref(
                text,
                base_url=base,
                ref_audio_path=ref,
                prompt_text=prompt,
                prompt_lang=prompt_lang,
                text_lang=text_lang,
            )
        except Exception as e:
            if last_err:
                raise RuntimeError(
                    f"GPT-SoVITS 不可用（role={role!r}: {last_err}; ref: {e}）"
                ) from e
            raise

    suffix = ".wav" if audio[:4] == b"RIFF" else ".mp3"
    with tempfile.NamedTemporaryFile(suffix=suffix, delete=False) as temp_file:
        temp_path = temp_file.name
        temp_file.write(audio)
    try:
        play_audio_file(temp_path)
    finally:
        try:
            os.unlink(temp_path)
        except OSError:
            pass
