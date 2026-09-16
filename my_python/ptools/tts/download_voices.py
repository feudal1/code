"""从 kcwiki 下载天津风(181-)语音 mp3 到 ptools/tts/。

文件名清单来自 filelist_amatsukaze.txt（每行 `名字|台词`），已存在的跳过。
用法: python download_voices.py
"""
import json
import os
import sys
import time
import urllib.parse
import urllib.request

TTS = os.path.dirname(os.path.abspath(__file__))
API = "https://zh.kcwiki.cn/api.php"
UA = {"User-Agent": "Mozilla/5.0 (voice-downloader)"}


def api(params: dict):
    params = dict(params, format="json")
    url = API + "?" + urllib.parse.urlencode(params)
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=30) as r:
        return json.load(r)


def main() -> int:
    filelist = os.path.join(TTS, "filelist_amatsukaze.txt")
    if not os.path.exists(filelist):
        print("缺少", filelist)
        return 1
    names = set()
    with open(filelist, encoding="utf-8") as fh:
        for line in fh:
            line = line.strip()
            if line and not line.endswith(".txt") and "\\" not in line:
                names.add(line.split("|", 1)[0])
    names = sorted(names)
    print(f"{len(names)} 个文件待下载")

    # 批量查 imageinfo 拿直链
    titles = "|".join(f"File:{n}.mp3" for n in names)
    data = api({"action": "query", "titles": titles, "prop": "imageinfo", "iiprop": "url"})
    url_by_title = {}
    for page in data.get("query", {}).get("pages", {}).values():
        ii = page.get("imageinfo") or []
        if ii and ii[0].get("url"):
            url_by_title[page.get("title", "")] = ii[0]["url"]

    ok = fail = 0
    for n in names:
        dst = os.path.join(TTS, f"{n}.mp3")
        if os.path.exists(dst) and os.path.getsize(dst) > 0:
            print("SKIP", n)
            ok += 1
            continue
        url = url_by_title.get(f"File:{n}.mp3")
        if not url:
            print("NO-URL", n)
            fail += 1
            continue
        try:
            req = urllib.request.Request(url, headers=UA)
            with urllib.request.urlopen(req, timeout=60) as r, open(dst, "wb") as f:
                f.write(r.read())
            print("OK", n, os.path.getsize(dst))
            ok += 1
            time.sleep(0.3)
        except Exception as e:
            print("FAIL", n, type(e).__name__, str(e)[:100])
            fail += 1
    print(f"done: {ok} ok, {fail} failed")
    return 1 if fail else 0


if __name__ == "__main__":
    sys.exit(main())
