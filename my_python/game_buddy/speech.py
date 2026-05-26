from __future__ import annotations

from typing import Any


def speak(cfg: dict[str, Any], text: str) -> None:
    if not text or text.isspace():
        return

    provider = str(cfg.get("tts_provider", "dashscope")).lower()
    if provider == "dashscope":
        from .dashscope_tts import speak_text

        speak_text(
            text,
            model=str(cfg.get("tts_model", "cosyvoice-v3-flash")),
            voice=str(cfg.get("voice", "longxian_v3")),
            rate=float(cfg.get("tts_rate", 1.02)),
            pitch=float(cfg.get("tts_pitch", 1.06)),
            instruction=cfg.get("tts_instruction") or None,
        )
        return

    if provider == "edge":
        from ptools.tts.tts import speak_text

        speak_text(
            text,
            voice=str(cfg.get("voice", "zh-CN-shaanxi-XiaoniNeural")),
            rate=str(cfg.get("tts_edge_rate", "+10%")),
            pitch=str(cfg.get("tts_edge_pitch", "+40Hz")),
        )
        return

    raise RuntimeError(f"未知 tts_provider: {provider}")
