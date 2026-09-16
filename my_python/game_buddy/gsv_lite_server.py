"""常驻 gsv-tts-lite HTTP 服务：模型只加载一次，say.bat 走 /speak。

  python -m game_buddy.gsv_lite_server
  或仓库根目录 gsv_lite.bat
"""
from __future__ import annotations

import json
import os
import sys
import threading
import time
import traceback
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
DEFAULT_PORT = 8790

_state: dict[str, Any] = {
    "ready": False,
    "error": None,
    "device": None,
    "preset": None,
    "bert": False,
    "loaded_s": None,
}
_cfg: dict[str, Any] = {}
_infer_lock = threading.Lock()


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
        device = warmup_engine(
            use_bert=bool(_cfg.get("gsv_use_bert", False)),
            use_flash_attn=bool(_cfg.get("gsv_use_flash_attn", False)),
            auto_bert=bool(_cfg.get("gsv_auto_bert", False)),
            gpt_model=_cfg.get("gsv_gpt_model") or None,
            sovits_model=_cfg.get("gsv_sovits_model") or None,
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


def _speak(body: dict[str, Any]) -> dict[str, Any]:
    from ptools.tts.gsv import speak_inprocess

    text = str(body.get("text") or "").strip()
    if not text:
        return {"ok": False, "error": "empty text"}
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
                },
            )
            return
        self._send_json(404, {"ok": False, "error": "not found"})

    def do_POST(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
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
            self._send_json(500, {"ok": False, "error": f"{type(e).__name__}: {e}"})
            return
        self._send_json(200 if result.get("ok") else 500, result)


def main(argv: list[str] | None = None) -> int:
    global _cfg
    args = argv if argv is not None else sys.argv[1:]
    host = DEFAULT_HOST
    port = DEFAULT_PORT
    if args:
        port = int(args[0])

    _cfg = _load_cfg()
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
