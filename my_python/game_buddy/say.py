"""直接朗读一段文本（供 KiraAI feudal_kira 等外部钩子调用）。

与 `python -m game_buddy chat` 不同：不走 LLM、不截屏、不判 should_speak，
拿到什么念什么，任何 API key 都不需要。

朗读顺序：先按 config.yaml 的 tts_provider（gsv = 常驻 gsv-tts-lite，
首次会拉起 gsv_lite.bat 加载模型；之后复用内存）。失败回落 edge-tts。

桌面字幕对齐：设置环境变量 SAY_PLAY_NOTIFY_URL 后，真正开播（第一段音频
play）那一刻会 POST {"event":"play_start","text":...} 到该 URL——gsv 链路由
常驻服务在开播瞬间精确回调；其他 provider 拿不到开播时机，开念前近似发一次。

用法：
  python -m game_buddy.say "要念的话"
或在仓库根目录： say.bat "要念的话"
"""
from __future__ import annotations

import json
import os
import sys
import threading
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


def _notify_url() -> str:
    return str(os.environ.get("SAY_PLAY_NOTIFY_URL", "")).strip()


def _notify_token() -> str:
    return str(os.environ.get("SAY_PLAY_TOKEN", "")).strip()


def _notify_play_start(text: str) -> None:
    """近似开播通知（非 gsv 链路用）：念之前发一次，火后不管，失败忽略。"""
    url = _notify_url()
    if not url:
        return

    def _post():
        try:
            import urllib.request

            req = urllib.request.Request(
                url,
                data=json.dumps(
                    {"event": "play_start", "text": text, "token": _notify_token()},
                    ensure_ascii=False,
                ).encode("utf-8"),
                headers={"Content-Type": "application/json; charset=utf-8"},
                method="POST",
            )
            with urllib.request.urlopen(req, timeout=3):
                pass
        except Exception:
            pass

    threading.Thread(target=_post, daemon=True).start()


def _speak_with_config(cfg: dict, text: str, notify_url: str | None, notify_token: str) -> None:
    from .speech import speak

    speak(cfg, text, notify_url=notify_url, notify_token=notify_token)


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
    # 环境变量临时换 gsv 音色（GSV_CHARACTER=preset 名）：本机缺某预设参考音频时，
    # 调用方（如监督代理）可指定另一套，不用改共享的 config.yaml
    char = os.environ.get("GSV_CHARACTER", "").strip()
    if char:
        cfg["gsv_character"] = char
    provider = str(cfg.get("tts_provider", "dashscope")).lower()
    # gsv 链路开播时机会由常驻服务精确回调；其他 provider 只能开念前近似通知
    if provider != "gsv" and _notify_url():
        _notify_play_start(text)
    try:
        _speak_with_config(cfg, text, _notify_url() or None, _notify_token())
        return 0
    except Exception as e:
        print(f"[say] 配置的 TTS（{provider}）失败：{e}，回落 edge-tts", file=sys.stderr)

    _notify_play_start(text)
    try:
        _speak_with_edge(cfg, text)
        return 0
    except Exception as e:
        print(f"[say] edge-tts 也失败：{e}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
