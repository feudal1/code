from __future__ import annotations

import threading
from pathlib import Path
from typing import Any

_TTS_DIR = Path(__file__).resolve().parent

# 参考音频均在 ptools/tts/，音色(spk)与风格(prompt)可解耦组合
PRESETS: dict[str, dict[str, str]] = {
    "bu_hez": {
        "spk_audio": "bu.mp3",
        "prompt_audio": "hez.ogg",
        "prompt_text": "貴方さまの手を、取ってしまうと思うのです。",
        "label": "蔚蓝档案（bu + hez）",
    },
    "laffey_anan": {
        "spk_audio": "laffey.mp3",
        "prompt_audio": "AnAn.ogg",
        "prompt_text": "ちが……ちがう。レイア、貴様は間違っている。",
        "label": "蔚蓝档案（laffey + AnAn）",
    },
}

_tts: Any = None
_lock = threading.Lock()


def _resolve(path: str) -> str:
    p = Path(path)
    if p.is_absolute() and p.exists():
        return str(p)
    candidate = _TTS_DIR / path
    if candidate.exists():
        return str(candidate)
    raise FileNotFoundError(f"参考音频不存在: {path}（查找目录 {_TTS_DIR}）")


def _get_tts(*, use_bert: bool, use_flash_attn: bool) -> Any:
    global _tts
    with _lock:
        if _tts is None:
            try:
                from gsv_tts import TTS
            except ImportError as e:
                raise RuntimeError(
                    "未安装 gsv-tts-lite。请执行：pip install gsv-tts-lite==0.4.3"
                ) from e
            _tts = TTS(use_bert=use_bert, use_flash_attn=use_flash_attn)
            _tts.load_gpt_model()
            _tts.load_sovits_model()
        return _tts


def speak_text(
    text: str,
    *,
    preset: str = "bu_hez",
    spk_audio_path: str | None = None,
    prompt_audio_path: str | None = None,
    prompt_audio_text: str | None = None,
    use_bert: bool = True,
    use_flash_attn: bool = False,
    stream: bool = True,
    debug: bool = False,
) -> None:
    """GPT-SoVITS 少样本克隆，用参考音频合成蔚蓝档案等角色语音。"""
    if not text or text.isspace():
        return

    p = PRESETS.get(preset) or PRESETS["bu_hez"]
    spk = _resolve(spk_audio_path or p["spk_audio"])
    prompt = _resolve(prompt_audio_path or p["prompt_audio"])
    prompt_text = prompt_audio_text or p["prompt_text"]

    tts = _get_tts(use_bert=use_bert, use_flash_attn=use_flash_attn)

    if stream:
        generator = tts.infer_stream(
            spk_audio_path=spk,
            prompt_audio_path=prompt,
            prompt_audio_text=prompt_text,
            text=text,
            debug=debug,
        )
        for audio in generator:
            audio.play()
    else:
        audio = tts.infer(
            spk_audio_path=spk,
            prompt_audio_path=prompt,
            prompt_audio_text=prompt_text,
            text=text,
        )
        audio.play()
    tts.audio_queue.wait()


if __name__ == "__main__":
    speak_text("那个……和你一起玩游戏，好开心呀。")
