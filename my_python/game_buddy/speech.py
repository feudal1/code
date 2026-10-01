from __future__ import annotations

from typing import Any


def speak(
    cfg: dict[str, Any],
    text: str,
    notify_url: str | None = None,
    notify_token: str = "",
) -> None:
    """念一段文本。notify_url/notify_token 仅 gsv 链路支持：真正开播那一刻回调一次
    play_start（token 原样带回）；其他 provider 忽略这两个参数。"""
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

    if provider == "gsv":
        from ptools.tts.gsv import speak_text

        speak_text(
            text,
            preset=str(cfg.get("gsv_character", "laffey_anan")),
            spk_audio_path=cfg.get("gsv_spk_audio") or None,
            prompt_audio_path=cfg.get("gsv_prompt_audio") or None,
            prompt_audio_text=cfg.get("gsv_prompt_text") or None,
            use_bert=bool(cfg.get("gsv_use_bert", False)),
            use_flash_attn=bool(cfg.get("gsv_use_flash_attn", False)),
            auto_bert=bool(cfg.get("gsv_auto_bert", False)),
            stream=bool(cfg.get("gsv_stream", True)),
            gpt_model=cfg.get("gsv_gpt_model") or None,
            sovits_model=cfg.get("gsv_sovits_model") or None,
            lite_url=cfg.get("gsv_lite_url") or None,
            notify_url=notify_url,
            notify_token=notify_token,
            # /speak HTTP 超时：CPU 推理慢，默认给足 15 分钟，防止服务端还在合成
            # 客户端却超时回落本地重推（会念两遍）
            timeout=float(cfg.get("gsv_speak_timeout_s", 900)),
        )
        return

    if provider in ("gsv_api", "gptsovits"):
        from .gsv_api_tts import speak_text

        speak_text(
            text,
            base_url=str(cfg.get("gsv_api_url", "http://127.0.0.1:9880")),
            role=(cfg.get("gsv_role") or None),
            text_lang=str(cfg.get("gsv_text_lang", "zh")),
            emotion=cfg.get("gsv_emotion") or None,
            ref_audio_path=cfg.get("gsv_spk_audio") or None,
            prompt_text=cfg.get("gsv_prompt_text") or None,
            prompt_lang=str(cfg.get("gsv_prompt_lang", "ja")),
            spk_audio=str(cfg.get("gsv_spk_audio_default", "bu.mp3")),
            default_prompt_text=str(
                cfg.get(
                    "gsv_prompt_text_default",
                    "貴方さまの手を、取ってしまうと思うのです。",
                )
            ),
        )
        return

    if provider == "genie":
        from .genie_tts import speak_text

        speak_text(
            text,
            character=str(cfg.get("genie_character", "mika")),
            use_bert=bool(cfg.get("genie_use_bert", True)),
        )
        return

    raise RuntimeError(f"未知 tts_provider: {provider}")
