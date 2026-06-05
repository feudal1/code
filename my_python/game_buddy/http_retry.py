from __future__ import annotations

import json
import time
import urllib.error
import urllib.request
from http.client import RemoteDisconnected
from typing import Any

# 可重试的网络/服务端瞬时错误
_RETRYABLE_EXC = (
    urllib.error.URLError,
    RemoteDisconnected,
    ConnectionResetError,
    TimeoutError,
    BrokenPipeError,
)


def post_json(
    url: str,
    body: dict[str, Any],
    headers: dict[str, str],
    *,
    timeout: float = 120,
    retries: int = 3,
    service_name: str = "API",
) -> dict[str, Any]:
    payload = json.dumps(body, ensure_ascii=False).encode("utf-8")
    hdrs = {
        "Content-Type": "application/json",
        "User-Agent": "game-buddy/0.1",
        **headers,
    }
    last_err: BaseException | None = None

    for attempt in range(max(1, retries)):
        try:
            req = urllib.request.Request(url, data=payload, headers=hdrs, method="POST")
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                return json.loads(resp.read().decode("utf-8"))
        except urllib.error.HTTPError as e:
            detail = e.read().decode("utf-8", errors="replace")
            if e.code in (429, 500, 502, 503, 504) and attempt < retries - 1:
                time.sleep(min(2**attempt, 8))
                last_err = e
                continue
            raise RuntimeError(
                f"{service_name} 请求失败 {e.code}: {detail}"
            ) from e
        except _RETRYABLE_EXC as e:
            last_err = e
            if attempt < retries - 1:
                wait = min(2**attempt, 8)
                time.sleep(wait)
                continue
            raise RuntimeError(
                f"{service_name} 网络不稳定（已重试 {retries} 次）: {e}"
            ) from e

    raise RuntimeError(f"{service_name} 请求失败: {last_err}")
