from __future__ import annotations

import json
import os
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

_TTS_DIR = Path(__file__).resolve().parent
_MY_PYTHON = Path(__file__).resolve().parents[2]
_DEFAULT_LITE_URL = "http://127.0.0.1:8790"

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
    "amatsukaze": {
        "spk_audio": "181-Intro.mp3",
        "prompt_audio": "181-LibIntro.mp3",
        "prompt_text": "陽炎型駆逐艦九番艦の天津風です。次世代の艦隊型駆逐艦のための新型高温高圧缶のテストベッドを務めたのよ。データはしっかりとって、島風に渡したわ。幾多のピンチも頑張って乗り越えたのよ。大変だったんだから。",
        "label": "舰队收藏 天津风",
    },
}

_tts: Any = None
_lock = threading.Lock()
_start_lock = threading.Lock()


def _resolve(path: str) -> str:
    p = Path(path)
    if p.is_absolute() and p.exists():
        return str(p)
    candidate = _TTS_DIR / path
    if candidate.exists():
        return str(candidate)
    raise FileNotFoundError(f"参考音频不存在: {path}（查找目录 {_TTS_DIR}）")


def _lite_url(url: str | None = None) -> str:
    raw = (url or os.environ.get("GSV_LITE_URL") or _DEFAULT_LITE_URL).strip()
    return raw.rstrip("/")


def _daemon_status(url: str | None = None, *, timeout: float = 0.6) -> dict[str, Any] | None:
    try:
        with urllib.request.urlopen(f"{_lite_url(url)}/health", timeout=timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        try:
            return json.loads(e.read().decode("utf-8"))
        except Exception:
            return None
    except Exception:
        return None


def warmup_engine(
    *,
    use_bert: bool = False,
    use_flash_attn: bool = False,
    auto_bert: bool = False,
    gpt_model: str | None = None,
    sovits_model: str | None = None,
) -> str:
    """只加载模型，不合成、不播放。"""
    tts = _get_tts(
        use_bert=use_bert,
        use_flash_attn=use_flash_attn,
        auto_bert=auto_bert,
        gpt_model=gpt_model,
        sovits_model=sovits_model,
    )
    return str(getattr(getattr(tts, "tts_config", None), "device", ""))


def _get_tts(
    *,
    use_bert: bool,
    use_flash_attn: bool,
    auto_bert: bool = False,
    gpt_model: str | None = None,
    sovits_model: str | None = None,
) -> Any:
    global _tts
    with _lock:
        if _tts is None:
            try:
                from gsv_tts import TTS
            except ImportError as e:
                raise RuntimeError(
                    "未安装 gsv-tts-lite。请执行：pip install gsv-tts-lite==0.4.3"
                ) from e
            _tts = TTS(
                use_bert=use_bert,
                use_flash_attn=use_flash_attn,
                auto_bert=auto_bert,
            )
            if gpt_model:
                _tts.load_gpt_model(_resolve_model(gpt_model))
            else:
                _tts.load_gpt_model()
            if sovits_model:
                _tts.load_sovits_model(_resolve_model(sovits_model))
            else:
                _tts.load_sovits_model()
        return _tts


def _resolve_model(path: str) -> str:
    p = Path(path)
    if p.is_absolute() and p.exists():
        return str(p)
    candidate = Path(path).expanduser()
    if candidate.exists():
        return str(candidate.resolve())
    raise FileNotFoundError(f"GSV 模型不存在: {path}")


def speak_inprocess(
    text: str,
    *,
    preset: str = "bu_hez",
    spk_audio_path: str | None = None,
    prompt_audio_path: str | None = None,
    prompt_audio_text: str | None = None,
    use_bert: bool = False,
    use_flash_attn: bool = False,
    auto_bert: bool = False,
    stream: bool = True,
    debug: bool = False,
    gpt_model: str | None = None,
    sovits_model: str | None = None,
) -> None:
    """进程内推理（模型常驻时才快；say.bat 每次新进程会重新加载，很慢）。"""
    if not text or text.isspace():
        return

    p = PRESETS.get(preset) or PRESETS["bu_hez"]
    spk = _resolve(spk_audio_path or p["spk_audio"])
    prompt = _resolve(prompt_audio_path or p["prompt_audio"])
    prompt_text = prompt_audio_text or p["prompt_text"]

    tts = _get_tts(
        use_bert=use_bert,
        use_flash_attn=use_flash_attn,
        auto_bert=auto_bert,
        gpt_model=gpt_model,
        sovits_model=sovits_model,
    )
    infer_kw: dict[str, Any] = {}
    if gpt_model:
        infer_kw["gpt_model"] = _resolve_model(gpt_model)
    if sovits_model:
        infer_kw["sovits_model"] = _resolve_model(sovits_model)

    if stream:
        generator = tts.infer_stream(
            spk_audio_path=spk,
            prompt_audio_path=prompt,
            prompt_audio_text=prompt_text,
            text=text,
            debug=debug,
            **infer_kw,
        )
        for audio in generator:
            audio.play()
    else:
        audio = tts.infer(
            spk_audio_path=spk,
            prompt_audio_path=prompt,
            prompt_audio_text=prompt_text,
            text=text,
            **infer_kw,
        )
        audio.play()
    tts.audio_queue.wait()


def _start_daemon() -> None:
    env = os.environ.copy()
    pp = env.get("PYTHONPATH", "")
    env["PYTHONPATH"] = str(_MY_PYTHON) + ((os.pathsep + pp) if pp else "")
    creationflags = 0
    if sys.platform == "win32":
        creationflags = getattr(subprocess, "CREATE_NEW_CONSOLE", 0x00000010)
    subprocess.Popen(
        [sys.executable, "-m", "game_buddy.gsv_lite_server"],
        cwd=str(_MY_PYTHON),
        env=env,
        creationflags=creationflags,
        stdin=subprocess.DEVNULL,
    )


def _ensure_daemon(url: str | None = None, *, wait_s: float = 180.0) -> dict[str, Any]:
    status = _daemon_status(url)
    if status and status.get("ready"):
        return status
    with _start_lock:
        status = _daemon_status(url)
        if not (status and status.get("ready")):
            if status is None:
                print("[gsv] 正在启动常驻 gsv-tts-lite（首次加载模型较慢，之后复用）…", file=sys.stderr)
                _start_daemon()
            else:
                print("[gsv] 等待 gsv-tts-lite 模型加载完成…", file=sys.stderr)
            deadline = time.time() + wait_s
            last_err = None
            while time.time() < deadline:
                status = _daemon_status(url, timeout=1.0)
                if status and status.get("ready"):
                    return status
                if status and status.get("error"):
                    raise RuntimeError(f"gsv-tts-lite 启动失败: {status['error']}")
                last_err = status
                time.sleep(1.0)
            raise RuntimeError(f"gsv-tts-lite 常驻服务未就绪: {last_err}")
    status = _daemon_status(url)
    if status and status.get("ready"):
        return status
    raise RuntimeError("gsv-tts-lite 常驻服务未就绪")


def _speak_via_daemon(
    text: str,
    *,
    url: str | None,
    preset: str,
    spk_audio_path: str | None,
    prompt_audio_path: str | None,
    prompt_audio_text: str | None,
    stream: bool,
    timeout: float = 300.0,
) -> None:
    payload = json.dumps(
        {
            "text": text,
            "preset": preset,
            "spk_audio_path": spk_audio_path,
            "prompt_audio_path": prompt_audio_path,
            "prompt_audio_text": prompt_audio_text,
            "stream": stream,
            "play": True,
        },
        ensure_ascii=False,
    ).encode("utf-8")
    req = urllib.request.Request(
        f"{_lite_url(url)}/speak",
        data=payload,
        headers={"Content-Type": "application/json; charset=utf-8"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            body = json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        detail = e.read().decode("utf-8", errors="replace")
        raise RuntimeError(f"gsv-tts-lite /speak 失败 {e.code}: {detail}") from e
    if not body.get("ok"):
        raise RuntimeError(f"gsv-tts-lite 合成失败: {body.get('error') or body}")


def speak_text(
    text: str,
    *,
    preset: str = "bu_hez",
    spk_audio_path: str | None = None,
    prompt_audio_path: str | None = None,
    prompt_audio_text: str | None = None,
    use_bert: bool = False,
    use_flash_attn: bool = False,
    auto_bert: bool = False,
    stream: bool = True,
    debug: bool = False,
    gpt_model: str | None = None,
    sovits_model: str | None = None,
    lite_url: str | None = None,
    use_daemon: bool = True,
) -> None:
    """GPT-SoVITS 少样本克隆。优先走常驻 gsv-tts-lite，避免每次 say.bat 重新加载模型。"""
    if not text or text.isspace():
        return

    in_server = os.environ.get("GSV_LITE_SERVER") == "1"
    if use_daemon and not in_server:
        try:
            _ensure_daemon(lite_url)
            _speak_via_daemon(
                text,
                url=lite_url,
                preset=preset,
                spk_audio_path=spk_audio_path,
                prompt_audio_path=prompt_audio_path,
                prompt_audio_text=prompt_audio_text,
                stream=stream,
            )
            return
        except Exception as e:
            print(f"[gsv] 常驻服务不可用（{e}），回落进程内推理", file=sys.stderr)

    speak_inprocess(
        text,
        preset=preset,
        spk_audio_path=spk_audio_path,
        prompt_audio_path=prompt_audio_path,
        prompt_audio_text=prompt_audio_text,
        use_bert=use_bert,
        use_flash_attn=use_flash_attn,
        auto_bert=auto_bert,
        stream=stream,
        debug=debug,
        gpt_model=gpt_model,
        sovits_model=sovits_model,
    )


if __name__ == "__main__":
    speak_text("那个……和你一起玩游戏，好开心呀。")
