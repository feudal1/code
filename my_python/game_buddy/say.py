"""直接朗读一段文本（供 KiraAI feudal_kira 等外部钩子调用）。

与 `python -m game_buddy chat` 不同：不走 LLM、不截屏、不判 should_speak，
拿到什么念什么，任何 API key 都不需要。

朗读顺序：先按 config.yaml 的 tts_provider（gsv = 常驻 gsv-tts-lite，
首次会拉起 gsv_lite.bat 加载模型；之后复用内存）。失败回落 edge-tts。

用法：
  python -m game_buddy.say "要念的话"
或在仓库根目录： say.bat "要念的话"
"""
from __future__ import annotations

import sys
from pathlib import Path

# Windows：UTF-8 输出，避免中文报错信息乱码
if hasattr(sys.stdout, "reconfigure"):
    try:
        sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass

import yaml


def _load_cfg() -> dict:
    cfg_path = Path(__file__).resolve().parent / "config.yaml"
    try:
        with open(cfg_path, encoding="utf-8") as f:
            return yaml.safe_load(f) or {}
    except OSError:
        return {}


def _speak_with_config(cfg: dict, text: str) -> None:
    from .speech import speak

    speak(cfg, text)


def _speak_with_edge(cfg: dict, text: str) -> None:
    from ptools.tts.tts import speak_text

    speak_text(
        text,
        voice=str(cfg.get("tts_edge_voice", "zh-CN-XiaoxiaoNeural")),
        rate=str(cfg.get("tts_edge_rate", "+10%")),
        pitch=str(cfg.get("tts_edge_pitch", "+40Hz")),
    )


def main(argv: list[str] | None = None) -> int:
    text = " ".join(sys.argv[1:] if argv is None else argv).strip()
    if not text:
        print('用法: python -m game_buddy.say "要念的话"')
        return 1

    cfg = _load_cfg()
    try:
        _speak_with_config(cfg, text)
        return 0
    except Exception as e:
        provider = str(cfg.get("tts_provider", "dashscope"))
        print(f"[say] 配置的 TTS（{provider}）失败：{e}，回落 edge-tts", file=sys.stderr)

    try:
        _speak_with_edge(cfg, text)
        return 0
    except Exception as e:
        print(f"[say] edge-tts 也失败：{e}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
