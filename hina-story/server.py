#!/usr/bin/env python3
"""
空崎日奈剧情工坊 —— 本地静态服务器 + AI 代理

  python3 server.py [--port 8765] [--host 127.0.0.1]

- 提供本目录下的静态文件。
- GET  /api/status  返回本地 AI 配置是否可用（不返回密钥）。
- POST /api/chat    读取 ~/.config/hina-story/ai.json（或环境变量 HINA_AI_CONFIG 指定的文件），
                    转发到 {baseUrl}/chat/completions，并原样透传流式（SSE）响应。

ai.json 格式：{"baseUrl": "https://api.openai.com/v1", "apiKey": "sk-...", "model": "gpt-4o-mini"}
密钥只在服务器端读取，绝不会发送给浏览器，也不会写入日志。
"""
import argparse
import http.client
import json
import os
import ssl
import sys
import urllib.parse
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer

ROOT = os.path.dirname(os.path.abspath(__file__))
CONFIG_PATH = os.environ.get(
    "HINA_AI_CONFIG", os.path.expanduser("~/.config/hina-story/ai.json")
)
MAX_BODY = 4 * 1024 * 1024
PASS_KEYS = ("messages", "stream", "temperature", "top_p", "max_tokens",
             "presence_penalty", "frequency_penalty", "stop")


def load_config():
    with open(CONFIG_PATH, "r", encoding="utf-8") as f:
        cfg = json.load(f)
    base = (cfg.get("baseUrl") or cfg.get("base_url") or "").strip()
    key = (cfg.get("apiKey") or cfg.get("api_key") or "").strip()
    model = (cfg.get("model") or "").strip()
    if not base or not key:
        raise ValueError("ai.json 缺少 baseUrl 或 apiKey")
    return base, key, model


class Handler(SimpleHTTPRequestHandler):
    server_version = "HinaStory/1.0"

    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=ROOT, **kwargs)

    def end_headers(self):
        self.send_header("Cache-Control", "no-store")
        super().end_headers()

    def log_message(self, fmt, *args):
        # 只记录请求行和状态码，不记录请求体/头（不含密钥）
        sys.stderr.write("%s - %s\n" % (self.log_date_time_string(), fmt % args))

    # ---------- helpers ----------
    def _json(self, status, obj):
        data = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _err(self, status, msg):
        self._json(status, {"error": {"message": msg, "type": "proxy_error"}})

    # ---------- routes ----------
    def do_GET(self):
        path = urllib.parse.urlparse(self.path).path
        if path == "/api/status":
            try:
                base, _key, model = load_config()
                host = urllib.parse.urlparse(base).hostname or ""
                return self._json(200, {"configured": True, "model": model, "host": host})
            except FileNotFoundError:
                return self._json(200, {"configured": False, "reason": "未找到本地配置文件"})
            except Exception as e:  # noqa
                return self._json(200, {"configured": False, "reason": str(e)})
        return super().do_GET()

    def do_POST(self):
        path = urllib.parse.urlparse(self.path).path
        if path != "/api/chat":
            return self._err(404, "Not found")
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            length = 0
        if length <= 0 or length > MAX_BODY:
            return self._err(400, "请求体为空或过大")
        try:
            req = json.loads(self.rfile.read(length).decode("utf-8"))
        except Exception:
            return self._err(400, "请求体不是有效的 JSON")
        if not isinstance(req, dict) or not isinstance(req.get("messages"), list):
            return self._err(400, "缺少 messages 数组")

        try:
            base, key, model = load_config()
        except FileNotFoundError:
            return self._err(500, "服务器上未找到 AI 配置文件（~/.config/hina-story/ai.json）")
        except Exception as e:
            return self._err(500, "AI 配置读取失败：%s" % e)

        payload = {k: req[k] for k in PASS_KEYS if k in req}
        payload["model"] = model or req.get("model") or ""
        if not payload["model"]:
            return self._err(500, "AI 配置中没有 model 字段")
        stream = bool(payload.get("stream"))

        u = urllib.parse.urlparse(base.rstrip("/") + "/chat/completions")
        try:
            if u.scheme == "https":
                conn = http.client.HTTPSConnection(
                    u.hostname, u.port or 443, timeout=180,
                    context=ssl.create_default_context())
            else:
                conn = http.client.HTTPConnection(u.hostname, u.port or 80, timeout=180)
            target = u.path + (("?" + u.query) if u.query else "")
            conn.request("POST", target, body=json.dumps(payload).encode("utf-8"), headers={
                "Content-Type": "application/json",
                "Accept": "text/event-stream" if stream else "application/json",
                "Authorization": "Bearer " + key,
                "User-Agent": "HinaStory-Proxy/1.0",
            })
            resp = conn.getresponse()
        except Exception as e:
            return self._err(502, "无法连接上游 AI 服务：%s" % type(e).__name__)

        try:
            self.send_response(resp.status)
            ctype = resp.getheader("Content-Type") or (
                "text/event-stream" if stream else "application/json")
            self.send_header("Content-Type", ctype)
            self.send_header("X-Accel-Buffering", "no")
            self.send_header("Connection", "close")
            self.end_headers()
            self.close_connection = True
            while True:
                chunk = resp.read1(8192) if hasattr(resp, "read1") else resp.read(8192)
                if not chunk:
                    break
                self.wfile.write(chunk)
                self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError):
            pass  # 浏览器中途停止
        except Exception as e:
            sys.stderr.write("proxy stream error: %s\n" % type(e).__name__)
        finally:
            try:
                conn.close()
            except Exception:
                pass


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", 8765)))
    ap.add_argument("--host", default=os.environ.get("HOST", "127.0.0.1"))
    a = ap.parse_args()
    httpd = ThreadingHTTPServer((a.host, a.port), Handler)
    httpd.daemon_threads = True
    print("Hina story server on http://%s:%d/  (config: %s)" % (a.host, a.port, CONFIG_PATH), flush=True)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
