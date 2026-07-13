"""Pure-stdlib PowerShell MCP server (Windows).

Talks JSON-RPC 2.0 over stdin/stdout; the same wire protocol Cursor's MCP
client uses. Zero deps beyond Python itself.

Drop into ~/.cursor/mcp.json:

    {
      "mcpServers": {
        "powershell": {
          "command": "C:\\Users\\18054\\AppData\\Local\\Programs\\Python\\Python312\\python.exe",
          "args": ["-u", "C:\\cursor-mcp\\powershell-mcp.py"],
          "env": {"PYTHONIOENCODING": "utf-8"}
        }
      }
    }
"""
import json
import subprocess
import sys
import threading
import time
import os
from queue import Queue, Empty
from typing import Any

SERVER_NAME = "powershell-mcp"
SERVER_VERSION = "0.1.0"
PROTOCOL_VERSION = "2024-11-05"  # MCP protocol version Cursor expects


def run_powershell(command: str, timeout: float = 300.0) -> dict[str, Any]:
    """Run `command` in a fresh powershell.exe and stream output."""
    try:
        proc = subprocess.Popen(
            ["powershell.exe", "-NoLogo", "-NoProfile", "-Command", command],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="replace",
            bufsize=0,
        )
    except FileNotFoundError:
        return {"stdout": "", "stderr": "powershell.exe not on PATH", "exit_code": -1}
    except Exception as exc:
        return {"stdout": "", "stderr": f"spawn failed: {exc}", "exit_code": -1}

    out_q: Queue[str] = Queue()
    err_q: Queue[str] = Queue()

    def drain(stream, q):
        try:
            for line in iter(stream.readline, ""):
                q.put(line)
        except Exception:
            pass
        finally:
            try:
                stream.close()
            except Exception:
                pass

    assert proc.stdout and proc.stderr
    t_out = threading.Thread(target=drain, args=(proc.stdout, out_q), daemon=True)
    t_err = threading.Thread(target=drain, args=(proc.stderr, err_q), daemon=True)
    t_out.start()
    t_err.start()

    out_chunks: list[str] = []
    err_chunks: list[str] = []
    deadline = time.time() + timeout
    while True:
        if proc.poll() is not None:
            break
        if time.time() > deadline:
            try:
                proc.kill()
            except Exception:
                pass
            err_chunks.append(f"[mcp] timeout after {timeout}s; killed process")
            break
        try:
            out_chunks.append(out_q.get_nowait())
        except Empty:
            pass
        try:
            err_chunks.append(err_q.get_nowait())
        except Empty:
            pass
        time.sleep(0.05)

    for _ in range(100):
        try:
            out_chunks.append(out_q.get_nowait())
        except Empty:
            break
    for _ in range(100):
        try:
            err_chunks.append(err_q.get_nowait())
        except Empty:
            break

    t_out.join(timeout=1.0)
    t_err.join(timeout=1.0)
    return {
        "stdout": "".join(out_chunks).rstrip("\n"),
        "stderr": "".join(err_chunks).rstrip("\n"),
        "exit_code": proc.returncode,
    }


TOOLS = [
    {
        "name": "run_powershell",
        "description": (
            "Run an arbitrary PowerShell snippet in a fresh powershell.exe "
            "process and return stdout / stderr / exit code."
        ),
        "inputSchema": {
            "type": "object",
            "properties": {
                "command": {"type": "string", "description": "PowerShell script body."},
                "timeout": {
                    "type": "number",
                    "description": "Timeout in seconds (default 300).",
                    "default": 300,
                },
            },
            "required": ["command"],
        },
    }
]


def dispatch(method: str, params: dict[str, Any]) -> dict[str, Any]:
    if method == "initialize":
        return {
            "protocolVersion": PROTOCOL_VERSION,
            "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
            "capabilities": {"tools": {}},
        }
    if method == "notifications/initialized":
        return {}
    if method == "tools/list":
        return {"tools": TOOLS}
    if method == "tools/call":
        name = (params or {}).get("name")
        args = (params or {}).get("arguments") or {}
        if name != "run_powershell":
            return {"content": [{"type": "text", "text": f"unknown tool: {name}"}], "isError": True}
        command = args.get("command", "")
        timeout = float(args.get("timeout", 300))
        result = run_powershell(command, timeout=timeout)
        text = json.dumps(result, ensure_ascii=False, indent=2)
        return {"content": [{"type": "text", "text": text}], "isError": False}
    if method == "ping":
        return {}
    return {"_error": f"unknown method: {method}"}


def write_message(obj: dict[str, Any]) -> None:
    body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
    header = f"Content-Length: {len(body)}\r\n\r\n".encode("ascii")
    try:
        sys.stdout.buffer.write(header)
        sys.stdout.buffer.write(body)
        sys.stdout.buffer.flush()
    except Exception:
        pass


def read_message() -> dict[str, Any] | None:
    """Read a single LSP-style framed message: Content-Length headers + body."""
    raw_in = sys.stdin.buffer
    headers: dict[str, str] = {}
    while True:
        line = raw_in.readline()
        if not line:
            return None
        if line in (b"\r\n", b"\n", b""):
            break
        try:
            k, _, v = line.decode("ascii").partition(":")
        except Exception:
            return None
        headers[k.strip().lower()] = v.strip()
        if len(headers) >= 10:
            break
    length_str = headers.get("content-length")
    if not length_str:
        return None
    try:
        length = int(length_str)
    except ValueError:
        return None
    body = b""
    while len(body) < length:
        chunk = raw_in.read(length - len(body))
        if not chunk:
            return None
        body += chunk
    try:
        return json.loads(body.decode("utf-8"))
    except Exception:
        return None


def main() -> None:
    # Windows stdio buffering fix
    try:
        import msvcrt
        msvcrt.setmode(sys.stdout.fileno(), os.O_BINARY)  # type: ignore
        msvcrt.setmode(sys.stdin.fileno(), os.O_BINARY)   # type: ignore
    except Exception:
        pass
    while True:
        msg = read_message()
        if msg is None:
            return  # stdin closed -> shut down
        method = msg.get("method")
        req_id = msg.get("id")
        params = msg.get("params") or {}
        if method is None:
            continue  # malformed
        try:
            result = dispatch(method, params)
        except Exception as exc:
            if req_id is not None:
                write_message(
                    {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32603, "message": str(exc)}}
                )
            continue
        if "_error" in (result if isinstance(result, dict) else {}):
            if req_id is not None:
                write_message(
                    {
                        "jsonrpc": "2.0",
                        "id": req_id,
                        "error": {"code": -32601, "message": result["_error"]},
                    }
                )
            continue
        if req_id is not None:
            write_message({"jsonrpc": "2.0", "id": req_id, "result": result})


if __name__ == "__main__":
    main()
