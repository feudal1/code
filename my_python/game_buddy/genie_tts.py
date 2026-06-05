from __future__ import annotations

import threading
from typing import Any

_loaded: str | None = None
_lock = threading.Lock()


def speak_text(
    text: str,
    *,
    character: str = "mika",
    use_bert: bool = True,
) -> None:
    """Genie-TTS 预置蔚蓝档案等角色（ONNX，首次自动下载模型）。"""
    if not text or text.isspace():
        return

    global _loaded
    try:
        import genie_tts as genie
    except ImportError as e:
        raise RuntimeError(
            "未安装 genie-tts。请执行：pip install genie-tts==2.0.2"
        ) from e

    with _lock:
        if _loaded != character:
            genie.load_predefined_character(character)
            _loaded = character

    genie.tts(character_name=character, text=text, play=True)
    genie.wait_for_playback_done()
