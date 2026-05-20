from __future__ import annotations

import json
import os
import urllib.error
import urllib.parse
import urllib.request
from typing import Any

# 免费公共 SearX 实例（DuckDuckGo 不可用时回退）
SEARX_INSTANCES = (
    "https://searx.be",
    "https://search.inetol.net",
    "https://opensearch.sethforprivacy.com",
)


def resolve_provider(provider: str = "auto") -> str:
    prov = (provider or "auto").strip().lower()
    if prov != "auto":
        return prov
    if _bocha_key():
        return "bocha"
    if os.environ.get("SERPER_API_KEY", "").strip():
        return "serper"
    if os.environ.get("TAVILY_API_KEY", "").strip():
        return "tavily"
    return "searx"


def search_web(
    query: str,
    *,
    max_results: int = 5,
    provider: str = "auto",
) -> list[dict[str, str]]:
    """联网搜索，返回 [{title, snippet, url}, ...]。"""
    q = (query or "").strip()
    if not q:
        return []

    prov = resolve_provider(provider)

    if prov == "bocha":
        return _search_bocha(q, max_results=max_results)
    if prov == "serper":
        return _search_serper(q, max_results=max_results)
    if prov == "tavily":
        return _search_tavily(q, max_results=max_results)
    if prov == "duckduckgo":
        return _search_duckduckgo(q, max_results=max_results)
    if prov == "searx":
        return _search_searx(q, max_results=max_results)
    # auto 无 key 时：searx → duckduckgo
    try:
        return _search_searx(q, max_results=max_results)
    except Exception:
        return _search_duckduckgo(q, max_results=max_results)


def _bocha_key() -> str:
    return (
        os.environ.get("BOCHA_API_KEY", "").strip()
        or os.environ.get("BOCHAAI_API_KEY", "").strip()
    )


def _parse_bocha_payload(data: dict[str, Any]) -> list[dict[str, str]]:
    """解析博查响应（结果在 data.webPages.value，兼容顶层 webPages）。"""
    if data.get("type") == "error":
        raise RuntimeError(
            f"博查: {data.get('message') or data} (code={data.get('code')})"
        )
    code = data.get("code")
    if code is not None and code != 200:
        raise RuntimeError(
            f"博查: code={code} "
            f"{data.get('msg') or data.get('message') or data}"
        )

    root = data.get("data")
    if not isinstance(root, dict):
        root = data
    web_pages = root.get("webPages") if isinstance(root, dict) else None
    if not isinstance(web_pages, dict):
        return []

    pages = web_pages.get("value") or []
    out: list[dict[str, str]] = []
    for item in pages:
        if not isinstance(item, dict):
            continue
        snippet = str(item.get("summary") or item.get("snippet") or "")
        out.append(
            {
                "title": str(item.get("name") or item.get("title") or ""),
                "snippet": snippet,
                "url": str(item.get("url") or ""),
            }
        )
    return out


def _search_bocha(query: str, *, max_results: int) -> list[dict[str, str]]:
    """博查 Web Search API — https://open.bochaai.com"""
    key = _bocha_key()
    if not key:
        raise RuntimeError("未配置 BOCHA_API_KEY（https://open.bochaai.com）")

    from .http_retry import post_json

    data = post_json(
        "https://api.bochaai.com/v1/web-search",
        {
            "query": query,
            "count": min(max(max_results, 1), 50),
            "summary": True,
            "freshness": "noLimit",
        },
        {"Authorization": f"Bearer {key}"},
        timeout=45,
        service_name="博查",
    )

    if not isinstance(data, dict):
        raise RuntimeError(f"博查返回非 JSON 对象: {data!r}")

    out = _parse_bocha_payload(data)[:max_results]
    if not out:
        raise RuntimeError(
            "博查返回 0 条结果（请检查 API Key、余额或 query；"
            "文档: https://bocha-ai.feishu.cn/wiki/RXEOw02rFiwzGSkd9mUcqoeAnNK）"
        )
    return out


def format_results_for_llm(results: list[dict[str, str]]) -> str:
    if not results:
        return "（未找到相关网页结果）"
    lines: list[str] = []
    for i, r in enumerate(results, 1):
        title = r.get("title") or "(无标题)"
        snippet = r.get("snippet") or ""
        url = r.get("url") or ""
        lines.append(f"{i}. {title}\n   {snippet}\n   {url}")
    return "\n".join(lines)


def _search_serper(query: str, *, max_results: int) -> list[dict[str, str]]:
    key = os.environ.get("SERPER_API_KEY", "").strip()
    if not key:
        raise RuntimeError("未配置 SERPER_API_KEY（https://serper.dev）")

    body = json.dumps({"q": query, "num": max_results}).encode("utf-8")
    req = urllib.request.Request(
        "https://google.serper.dev/search",
        data=body,
        headers={"X-API-KEY": key, "Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        data = json.loads(resp.read().decode("utf-8"))

    out: list[dict[str, str]] = []
    for item in (data.get("organic") or [])[:max_results]:
        out.append(
            {
                "title": str(item.get("title") or ""),
                "snippet": str(item.get("snippet") or ""),
                "url": str(item.get("link") or ""),
            }
        )
    return out


def _search_tavily(query: str, *, max_results: int) -> list[dict[str, str]]:
    key = os.environ.get("TAVILY_API_KEY", "").strip()
    if not key:
        raise RuntimeError("未配置 TAVILY_API_KEY")

    body = json.dumps(
        {"api_key": key, "query": query, "max_results": max_results}
    ).encode("utf-8")
    req = urllib.request.Request(
        "https://api.tavily.com/search",
        data=body,
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        data = json.loads(resp.read().decode("utf-8"))

    out: list[dict[str, str]] = []
    for item in (data.get("results") or [])[:max_results]:
        out.append(
            {
                "title": str(item.get("title") or ""),
                "snippet": str(item.get("content") or ""),
                "url": str(item.get("url") or ""),
            }
        )
    return out


def _search_searx(query: str, *, max_results: int) -> list[dict[str, str]]:
    last_err: Exception | None = None
    for base in SEARX_INSTANCES:
        try:
            qs = urllib.parse.urlencode({"q": query, "format": "json"})
            url = f"{base.rstrip('/')}/search?{qs}"
            req = urllib.request.Request(
                url,
                headers={"User-Agent": "game-buddy/0.1"},
                method="GET",
            )
            with urllib.request.urlopen(req, timeout=25) as resp:
                data = json.loads(resp.read().decode("utf-8"))
            out: list[dict[str, str]] = []
            for item in (data.get("results") or [])[:max_results]:
                out.append(
                    {
                        "title": str(item.get("title") or ""),
                        "snippet": str(item.get("content") or ""),
                        "url": str(item.get("url") or ""),
                    }
                )
            if out:
                return out
        except Exception as e:
            last_err = e
            continue
    raise RuntimeError(
        f"SearX 搜索失败（可配置 BOCHA_API_KEY）: {last_err}"
    )


def _search_duckduckgo(query: str, *, max_results: int) -> list[dict[str, str]]:
    try:
        from duckduckgo_search import DDGS
    except ImportError as e:
        raise RuntimeError(
            "请安装 duckduckgo-search：pip install duckduckgo-search，"
            "或配置 BOCHA_API_KEY / SERPER_API_KEY"
        ) from e

    out: list[dict[str, str]] = []
    try:
        with DDGS() as ddgs:
            for r in ddgs.text(query, max_results=max_results):
                out.append(
                    {
                        "title": str(r.get("title") or ""),
                        "snippet": str(r.get("body") or ""),
                        "url": str(r.get("href") or ""),
                    }
                )
    except Exception as e:
        raise RuntimeError(f"DuckDuckGo 搜索失败: {e}") from e
    return out
