from __future__ import annotations

import json
import os
import re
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


def _notify_play_start(url: str | None, token: str = "") -> None:
    """火后不管地 POST {"event":"play_start"}：桌面字幕靠它对齐开口时机。失败忽略。"""
    if not url:
        return

    def _post():
        try:
            payload = {"event": "play_start"}
            if token:
                payload["token"] = token
            req = urllib.request.Request(
                url,
                data=json.dumps(payload, ensure_ascii=False).encode("utf-8"),
                headers={"Content-Type": "application/json; charset=utf-8"},
                method="POST",
            )
            with urllib.request.urlopen(req, timeout=3):
                pass
        except Exception:
            pass

    threading.Thread(target=_post, daemon=True).start()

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


def _refresh_audio_output(tts: Any) -> None:
    """重扫音频设备并重建 gsv_tts 的播放流。

    gsv_tts 的 AudioQueue 在引擎初始化时开一次 OutputStream 并沿用整个进程：
    服务启动后才连接的耳机/音箱（或默认输出切换）它看不见，旧流绑着已消失的
    设备，播放就报「no driver installed」或直接无声。这里每次发声前关掉旧流、
    重扫 PortAudio 设备列表、按当前默认输出重开。
    """
    try:
        import sounddevice as sd
    except Exception:
        return

    old = getattr(tts, "audio_queue", None)
    old_stream = getattr(old, "stream", None) if old is not None else None
    if old_stream is not None:
        try:
            old_stream.close()
        except Exception:
            pass
    # 私有 API，但是 sounddevice 重扫设备列表的标准做法（新连的设备要重初始化才可见）
    try:
        sd._terminate()
        sd._initialize()
    except Exception:
        pass
    try:
        from gsv_tts.Player import AudioQueue

        tts.audio_queue = AudioQueue(tts.samplerate)
    except Exception:
        return
    if getattr(getattr(tts, "audio_queue", None), "stream", None) is None:
        raise RuntimeError(
            "没有可用的音频输出设备（耳机/音箱未连接或被禁用）"
        )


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
            # 配置的自定义权重文件不存在时（新电脑还没拷 ckpt/pth）回落底模，
            # 底模 + 参考音频预设照样能出声，不让整条 gsv 链路挂死
            if gpt_model and not os.path.exists(str(gpt_model)):
                print(f"[gsv] 自定义 GPT 权重不存在，用底模：{gpt_model}", file=sys.stderr)
                gpt_model = None
            if sovits_model and not os.path.exists(str(sovits_model)):
                print(f"[gsv] 自定义 SoVITS 权重不存在，用底模：{sovits_model}", file=sys.stderr)
                sovits_model = None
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
    on_play_start: Any = None,
) -> None:
    """进程内推理（模型常驻时才快；say.bat 每次新进程会重新加载，很慢）。

    on_play_start：第一段音频真正 play 之前回调一次（合成完≠开播，桌面字幕要的是后者）。
    """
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
    _refresh_audio_output(tts)
    infer_kw: dict[str, Any] = {}
    if gpt_model and os.path.exists(str(gpt_model)):
        infer_kw["gpt_model"] = _resolve_model(gpt_model)
    if sovits_model and os.path.exists(str(sovits_model)):
        infer_kw["sovits_model"] = _resolve_model(sovits_model)

    clips: list[Any] = []
    played = False

    def _before_play():
        nonlocal played
        if played:
            return
        played = True
        if on_play_start:
            try:
                on_play_start()
            except Exception:
                pass

    for sentence in _split_sentences(text):
        if stream:
            generator = tts.infer_stream(
                spk_audio_path=spk,
                prompt_audio_path=prompt,
                prompt_audio_text=prompt_text,
                text=sentence,
                debug=debug,
                **infer_kw,
            )
            for audio in generator:
                clips.append(audio)
                _before_play()
                audio.play()
        else:
            audio = tts.infer(
                spk_audio_path=spk,
                prompt_audio_path=prompt,
                prompt_audio_text=prompt_text,
                text=sentence,
                **infer_kw,
            )
            clips.append(audio)
            _before_play()
            audio.play()
    tts.audio_queue.wait()
    _save_generation(clips, preset=preset, text=text, gpt_model=gpt_model, sovits_model=sovits_model)


def _split_sentences(text: str) -> list[str]:
    """按句切分（。！？.!?），GPT-SoVITS 长文本单次推理会吞尾字，逐句合成再拼接是官方社区惯例。"""
    parts = re.findall(r"[^。！？.!?]*[。！？.!?]|[^。！？.!?]+$", text)
    out = [p.strip() for p in parts if p and p.strip()]
    return out or [text]


def _audio_out_dir() -> Path:
    """合成音频落盘目录（工作助手「语音试听」页的数据源；目录在仓库外，天然不入 git）。
    默认 C:\\code\\my_data\\tts_audio，可用环境变量 GSV_AUDIO_OUT / config gsv_audio_out 覆盖。"""
    d = Path(os.environ.get("GSV_AUDIO_OUT") or r"C:\code\my_data\tts_audio")
    d.mkdir(parents=True, exist_ok=True)
    return d


def _save_generation(
    clips: list[Any],
    *,
    preset: str,
    text: str,
    gpt_model: str | None,
    sovits_model: str | None,
) -> None:
    """把一次合成的音频存为 wav + 同名 json 元数据，供工作助手试听页列出。失败只打日志，不影响播放。"""
    if not clips:
        return
    try:
        import numpy as np
        import soundfile as sf

        data_parts = [c.audio_data for c in clips if getattr(c, "audio_data", None) is not None]
        if not data_parts:
            return
        samplerate = int(getattr(clips[0], "samplerate", 32000))
        merged = data_parts[0] if len(data_parts) == 1 else np.concatenate(data_parts, axis=0)
        duration_s = round(float(len(merged) / samplerate), 2)

        out_dir = _audio_out_dir()
        stamp = time.strftime("%Y%m%d-%H%M%S")
        base = f"{stamp}_{preset}"
        wav_path = out_dir / f"{base}.wav"
        n = 1
        while wav_path.exists():
            n += 1
            wav_path = out_dir / f"{base}_{n}.wav"

        sf.write(str(wav_path), merged, samplerate)
        meta = {
            "file": wav_path.name,
            "text": text,
            "preset": preset,
            "duration_s": duration_s,
            "gpt_model": Path(gpt_model).name if gpt_model else "pretrained",
            "sovits_model": Path(sovits_model).name if sovits_model else "pretrained",
            "ts": time.strftime("%Y-%m-%d %H:%M:%S"),
        }
        (out_dir / f"{wav_path.stem}.json").write_text(
            json.dumps(meta, ensure_ascii=False, indent=2), encoding="utf-8"
        )
        print(f"[gsv] 已存档 {wav_path.name} {duration_s}s -> {out_dir}", flush=True)
    except Exception as e:
        print(f"[gsv] 音频存档失败（不影响播放）: {type(e).__name__}: {e}", flush=True)


def _daemon_log_path() -> Path:
    """常驻服务日志（按需拉起时无窗口，stdout 落这里才查得到故障）。"""
    return _MY_PYTHON / "game_buddy" / "data" / "gsv_lite_server.log"


def _start_daemon() -> None:
    env = os.environ.copy()
    pp = env.get("PYTHONPATH", "")
    env["PYTHONPATH"] = str(_MY_PYTHON) + ((os.pathsep + pp) if pp else "")
    # 无窗口常驻（不随 say 进程退出，也没有可被误关的控制台）；
    # 抢端口失败的实例在日志里留一行「无法绑定」后自行退出，无害
    creationflags = 0
    if sys.platform == "win32":
        creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0x08000000)
    log_fh = open(_daemon_log_path(), "ab")
    subprocess.Popen(
        [sys.executable, "-m", "game_buddy.gsv_lite_server"],
        cwd=str(_MY_PYTHON),
        env=env,
        creationflags=creationflags,
        stdin=subprocess.DEVNULL,
        stdout=log_fh,
        stderr=log_fh,
    )


def _ensure_daemon(url: str | None = None, *, wait_s: float | None = None) -> dict[str, Any]:
    # 默认等 180s（首次拉起常驻服务要加载模型）；环境变量 GSV_LITE_WAIT_S 可缩短——
    # 明知 gsv 没部署的场景（如监督代理播报）快速失败，让上层走 edge 兜底
    if wait_s is None:
        try:
            wait_s = float(os.environ.get("GSV_LITE_WAIT_S") or "") or 180.0
        except ValueError:
            wait_s = 180.0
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
    notify_url: str | None = None,
    notify_token: str = "",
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
            # 常驻服务在真正开播那一刻回调（旧版服务端不认识该字段，忽略即可）
            "notify_url": notify_url,
            "notify_token": notify_token,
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
    notify_url: str | None = None,
    notify_token: str = "",
    timeout: float = 300.0,
) -> None:
    """GPT-SoVITS 少样本克隆。优先走常驻 gsv-tts-lite，避免每次 say.bat 重新加载模型。

    notify_url/notify_token：真正开播（第一段音频 play）那一刻收一次 play_start
    通知（token 原样带回）；常驻服务由服务端回调，进程内推理由本进程回调。
    timeout：/speak 的 HTTP 超时，CPU 推理长句建议放宽（否则服务端明明在合成，
    客户端却超时回落本地重推，念两遍）。
    """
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
                notify_url=notify_url,
                notify_token=notify_token,
                timeout=timeout,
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
        on_play_start=(
            lambda: _notify_play_start(notify_url, notify_token)
        ) if notify_url else None,
    )


if __name__ == "__main__":
    speak_text("那个……和你一起玩游戏，好开心呀。")
