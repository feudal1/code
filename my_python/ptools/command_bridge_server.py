#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
ptools HTTP 命令桥（默认 127.0.0.1:8790），协议与 SolidWorks 插件桥 POST JSON 一致。

启动:
  cd my_python
  python -m ptools.command_bridge_server

环境变量:
  PTOOLS_BRIDGE_HOST  默认 127.0.0.1
  PTOOLS_BRIDGE_PORT  默认 8790
"""

from __future__ import annotations

import json
import os
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Tuple

from ptools.command_bridge import handle_bridge_json


def _listen_addr() -> Tuple[str, int]:
    host = (os.environ.get("PTOOLS_BRIDGE_HOST") or "127.0.0.1").strip()
    port_raw = (os.environ.get("PTOOLS_BRIDGE_PORT") or "8790").strip()
    try:
        port = int(port_raw)
    except ValueError:
        port = 8790
    return host, port


class _BridgeHandler(BaseHTTPRequestHandler):
    server_version = "PtoolsCommandBridge/1.0"

    def log_message(self, fmt: str, *args) -> None:
        sys.stderr.write("%s - %s\n" % (self.address_string(), fmt % args))

    def _send_json(self, code: int, payload: dict) -> None:
        raw = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        self.end_headers()
        self.wfile.write(raw)

    def do_OPTIONS(self) -> None:
        self.send_response(204)
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        self.end_headers()

    def do_GET(self) -> None:
        if self.path in ("/", "/health"):
            self._send_json(200, {"success": True, "message": "ptools command bridge"})
            return
        self._send_json(404, {"success": False, "message": "not found"})

    def do_POST(self) -> None:
        if self.path not in ("/", "/api/ptools-command-bridge"):
            self._send_json(404, {"success": False, "message": "not found"})
            return
        length = int(self.headers.get("Content-Length") or 0)
        raw_bytes = self.rfile.read(length) if length > 0 else b""
        raw = raw_bytes.decode("utf-8", errors="replace")
        out = handle_bridge_json(raw)
        self.send_response(200)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(out.encode("utf-8"))))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.end_headers()
        self.wfile.write(out.encode("utf-8"))


def main() -> None:
    project_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    if project_root not in sys.path:
        sys.path.insert(0, project_root)

    host, port = _listen_addr()
    server = ThreadingHTTPServer((host, port), _BridgeHandler)
    print(f"ptools 命令桥监听 http://{host}:{port}/ （POST JSON，与 SW 插件桥相同字段）")
    print("示例: {\"action\":\"ping\"}  |  {\"action\":\"list_commands\"}")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n已停止")
        server.server_close()


if __name__ == "__main__":
    main()
