"""常驻 gsv-tts-lite HTTP 服务：模型只加载一次，say.bat 走 /speak。

  python -m game_buddy.gsv_lite_server
  或仓库根目录 gsv_lite.bat
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import threading
import time
import traceback
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import urlparse

if hasattr(sys.stdout, "reconfigure"):
    try:
        sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass

os.environ["GSV_LITE_SERVER"] = "1"

DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 8791  # 8790 被 ptools 命令桥占用，别改回去

_state: dict[str, Any] = {
    "ready": False,
    "error": None,
    "device": None,
    "preset": None,
    "bert": False,
    "loaded_s": None,
    "last_play": None,  # {"ok": bool, "error": str, "ts": epoch}：界面显示「上次播放」用
}
_cfg: dict[str, Any] = {}
_infer_lock = threading.Lock()

# ---- 训练子系统（/train）----
_train_lock = threading.Lock()
_train_proc: subprocess.Popen | None = None  # noqa: F821
_train_log = ""
_train_state: dict[str, Any] = {"running": False, "stage": None, "rc": None}
_TRAIN_SCRIPT = str(Path(__file__).resolve().parents[1] / "ptools" / "tts" / "train_amatsukaze.py")
_TRAIN_OUT = str(Path(__file__).resolve().parents[1] / "ptools" / "tts" / "amatsukaze_train")
TRAIN_STAGES = ("prep", "get_text", "get_hubert", "get_semantic", "s1", "s2", "all")


def _train_start(stage: str) -> dict[str, Any]:
    global _train_proc, _train_log, _train_state
    with _train_lock:
        if _train_state["running"]:
            return {"ok": False, "error": "train already running"}
        if not os.path.exists(_TRAIN_SCRIPT):
            return {"ok": False, "error": f"train script missing: {_TRAIN_SCRIPT}"}
        os.makedirs(_TRAIN_OUT, exist_ok=True)
        log_path = os.path.join(_TRAIN_OUT, f"train_{stage}.log")
        _train_log = log_path
        _train_state = {"running": True, "stage": stage, "rc": None, "log": log_path}
        fh = open(log_path, "w", encoding="utf-8")
        _train_proc = subprocess.Popen(  # noqa: F821
            [sys.executable, _TRAIN_SCRIPT, stage],
            cwd=str(Path(__file__).resolve().parents[1]),
            stdout=fh, stderr=subprocess.STDOUT, text=True,
        )
        return {"ok": True, **_train_state}


def _train_status() -> dict[str, Any]:
    global _train_proc, _train_state
    if _train_proc is not None and _train_proc.poll() is not None:
        _train_state["rc"] = _train_proc.returncode
        _train_state["running"] = False
    st = dict(_train_state)
    if _train_log:
        st["log"] = _train_log
    if os.path.exists(_train_log):
        try:
            with open(_train_log, "rb") as f:
                f.seek(0, os.SEEK_END)
                size = f.tell()
                f.seek(max(0, size - 3000))
                st["tail"] = f.read().decode("utf-8", errors="ignore")[-3000:]
                st["log_bytes"] = size
        except OSError:
            pass
    return st


def _train_stop() -> dict[str, Any]:
    global _train_proc, _train_state
    with _train_lock:
        if _train_proc is not None and _train_proc.poll() is None:
            _train_proc.terminate()
            try:
                _train_proc.wait(timeout=30)
            except Exception:
                _train_proc.kill()
        _train_state["running"] = False
        _train_state["rc"] = _train_proc.returncode if _train_proc else None
        return {"ok": True, **_train_state}


def _load_cfg() -> dict[str, Any]:
    cfg_path = Path(__file__).resolve().parent / "config.yaml"
    try:
        import yaml

        with open(cfg_path, encoding="utf-8") as f:
            return yaml.safe_load(f) or {}
    except OSError:
        return {}


def _warmup() -> None:
    from ptools.tts.gsv import warmup_engine

    t0 = time.time()
    try:
        # 配置的自定义权重文件不存在时（如新电脑还没拷 amatsukaze_ckpt）回落底模：
        # 底模 + 参考音频预设（bu_hez/laffey_anan 等）照样能出二次元音色
        gpt_model = _cfg.get("gsv_gpt_model") or None
        sovits_model = _cfg.get("gsv_sovits_model") or None
        if gpt_model and not os.path.exists(str(gpt_model)):
            print(f"[gsv-lite] 自定义 GPT 权重不存在，用底模：{gpt_model}", flush=True)
            gpt_model = None
        if sovits_model and not os.path.exists(str(sovits_model)):
            print(f"[gsv-lite] 自定义 SoVITS 权重不存在，用底模：{sovits_model}", flush=True)
            sovits_model = None
        device = warmup_engine(
            use_bert=bool(_cfg.get("gsv_use_bert", False)),
            use_flash_attn=bool(_cfg.get("gsv_use_flash_attn", False)),
            auto_bert=bool(_cfg.get("gsv_auto_bert", False)),
            gpt_model=gpt_model,
            sovits_model=sovits_model,
        )
        _state["device"] = device
        _state["ready"] = True
        _state["loaded_s"] = round(time.time() - t0, 1)
        print(
            f"[gsv-lite] 就绪 {_state['loaded_s']}s  device={device}  preset={_state['preset']}",
            flush=True,
        )
    except Exception as e:
        _state["error"] = f"{type(e).__name__}: {e}"
        print(f"[gsv-lite] 加载失败: {_state['error']}", flush=True)
        traceback.print_exc()


def _notify_play_start(url: str, token: str = "") -> None:
    """开播即回调 notify_url（桌面字幕靠它对齐开口时机）；火后不管，失败忽略。"""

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


def _speak(body: dict[str, Any]) -> dict[str, Any]:
    from ptools.tts.gsv import speak_inprocess

    text = str(body.get("text") or "").strip()
    if not text:
        return {"ok": False, "error": "empty text"}
    notify_url = str(body.get("notify_url") or "").strip() or None
    notify_token = str(body.get("notify_token") or "").strip()
    t0 = time.time()
    with _infer_lock:
        speak_inprocess(
            text,
            preset=str(body.get("preset") or _cfg.get("gsv_character") or "laffey_anan"),
            spk_audio_path=body.get("spk_audio_path") or _cfg.get("gsv_spk_audio") or None,
            prompt_audio_path=body.get("prompt_audio_path") or _cfg.get("gsv_prompt_audio") or None,
            prompt_audio_text=body.get("prompt_audio_text") or _cfg.get("gsv_prompt_text") or None,
            use_bert=bool(_cfg.get("gsv_use_bert", False)),
            use_flash_attn=bool(_cfg.get("gsv_use_flash_attn", False)),
            auto_bert=bool(_cfg.get("gsv_auto_bert", False)),
            stream=bool(body.get("stream", _cfg.get("gsv_stream", True))),
            gpt_model=_cfg.get("gsv_gpt_model") or None,
            sovits_model=_cfg.get("gsv_sovits_model") or None,
            on_play_start=(
                lambda: _notify_play_start(notify_url, notify_token)
            ) if notify_url else None,
        )
    return {"ok": True, "elapsed_s": round(time.time() - t0, 2)}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt: str, *args: Any) -> None:
        sys.stderr.write("[gsv-lite] " + (fmt % args) + "\n")

    def _send_json(self, code: int, obj: dict[str, Any]) -> None:
        raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(raw)

    def do_GET(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
        if path in ("/", "/health", "/ping"):
            # 加载中也返回 200，避免客户端把 503 当成「没在跑」又拉起第二份进程
            code = 500 if _state["error"] else 200
            self._send_json(
                code,
                {
                    "ok": bool(_state["ready"]),
                    "ready": bool(_state["ready"]),
                    "error": _state["error"],
                    "device": _state["device"],
                    "preset": _state["preset"],
                    "bert": _state["bert"],
                    "loaded_s": _state["loaded_s"],
                    "last_play": _state["last_play"],
                    "train": _train_status(),
                },
            )
            return
        if path == "/train/status":
            self._send_json(200, {"ok": True, **_train_status()})
            return
        self._send_json(404, {"ok": False, "error": "not found"})

    def do_POST(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
        if path == "/train/start":
            n = int(self.headers.get("Content-Length") or 0)
            raw = self.rfile.read(n) if n else b"{}"
            try:
                body = json.loads(raw.decode("utf-8") or "{}")
                stage = str(body.get("stage") or "all").strip()
            except Exception as e:
                self._send_json(400, {"ok": False, "error": f"bad json: {e}"})
                return
            if stage not in TRAIN_STAGES:
                self._send_json(
                    400,
                    {"ok": False, "error": f"stage must be one of: {', '.join(TRAIN_STAGES)}"},
                )
                return
            try:
                result = _train_start(stage)
            except Exception as e:
                self._send_json(500, {"ok": False, "error": f"{type(e).__name__}: {e}"})
                return
            self._send_json(200, result)
            return
        if path == "/train/stop":
            self._send_json(200, _train_stop())
            return
        if path not in ("/speak", "/tts"):
            self._send_json(404, {"ok": False, "error": "not found"})
            return
        if not _state["ready"]:
            self._send_json(
                503,
                {"ok": False, "error": _state["error"] or "model loading"},
            )
            return
        n = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(n) if n else b"{}"
        try:
            body = json.loads(raw.decode("utf-8") or "{}")
            if not isinstance(body, dict):
                raise ValueError("json object required")
        except Exception as e:
            self._send_json(400, {"ok": False, "error": f"bad json: {e}"})
            return
        try:
            result = _speak(body)
        except Exception as e:
            traceback.print_exc()
            _state["last_play"] = {
                "ok": False,
                "error": f"{type(e).__name__}: {e}",
                "ts": time.time(),
            }
            self._send_json(500, {"ok": False, "error": f"{type(e).__name__}: {e}"})
            return
        _state["last_play"] = {"ok": True, "error": "", "ts": time.time()}
        self._send_json(200 if result.get("ok") else 500, result)


def main(argv: list[str] | None = None) -> int:
    global _cfg
    args = argv if argv is not None else sys.argv[1:]
    host = os.environ.get("GSV_LITE_HOST", DEFAULT_HOST)
    port = DEFAULT_PORT
    for a in args:
        if ":" in a:
            host, _, p = a.rpartition(":")
            port = int(p)
        else:
            port = int(a)

    _cfg = _load_cfg()
    if _cfg.get("gsv_audio_out"):
        os.environ["GSV_AUDIO_OUT"] = str(_cfg["gsv_audio_out"])
    _state["preset"] = str(_cfg.get("gsv_character", "laffey_anan"))
    _state["bert"] = bool(_cfg.get("gsv_use_bert", False))

    # 先侦听，客户端才能等到 ready
    try:
        httpd = ThreadingHTTPServer((host, port), Handler)
    except OSError as e:
        print(f"[gsv-lite] 无法绑定 {host}:{port}: {e}", flush=True)
        return 1

    print(f"[gsv-lite] 监听 http://{host}:{port}  正在加载模型…", flush=True)
    threading.Thread(target=_warmup, name="gsv-warmup", daemon=True).start()
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        print("[gsv-lite] 停止", flush=True)
    finally:
        httpd.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
