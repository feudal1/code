# -*- coding: utf-8 -*-
"""Reorder and retitle the RE4R Aha multipart video."""
import io, sys, time
import requests
from bilitool.model.model import Model

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")

AID = 117721815583391
BVID = "BV1uskrzxEbF"
MAIN_TITLE = "RE4重制版 阿哈Mod实机演示：物理修复记录"
PARTS = [
    {
        "filename": "n261204txu4cezdh6vfws35kf63aaj3v",
        "cid": 44153964568,
        "title": "12-04 阿哈Mod物理进一步修复",
        "desc": "",
    },
    {
        "filename": "n261203sa3mwpgscyd3p6y1s24kqs26f",
        "cid": 44134433914,
        "title": "12-03 阿哈Mod物理修复初版",
        "desc": "",
    },
]

cfg = Model().get_config()
ck = cfg["cookies"]
s = requests.Session()
s.headers.update({
    "User-Agent": cfg["headers"]["User-Agent"],
    "Referer": "https://member.bilibili.com/",
    "Origin": "https://member.bilibili.com",
    "Accept": "application/json, text/plain, */*",
})
for k, v in ck.items():
    if v:
        s.cookies.set(k, v)


def get_archive():
    r = s.get(
        "https://member.bilibili.com/x/web/archives",
        params={"status": "is_pubing,pubed,not_pubed", "pn": 1, "ps": 10, "coop": 0, "interactive": 0},
        timeout=20,
    )
    r.raise_for_status()
    data = r.json()
    if data.get("code") != 0:
        raise RuntimeError(f"archive list error: {data}")
    for item in data["data"].get("arc_audits") or []:
        a = item.get("Archive") or {}
        if a.get("aid") == AID or a.get("bvid") == BVID:
            return a
    raise RuntimeError(f"target archive {BVID} not found")


def normalize_cover(cover):
    if cover.startswith("http://") or cover.startswith("https://"):
        return "//" + cover.split("://", 1)[1]
    return cover


def main():
    a = get_archive()
    payload = {
        "aid": AID,
        "copyright": a.get("copyright", 1),
        "tid": a.get("tid", 17),
        "title": MAIN_TITLE,
        "desc_format_id": a.get("desc_format_id") or 9999,
        "desc": a.get("desc", ""),
        "tag": a.get("tag", ""),
        "dynamic": a.get("dynamic", ""),
        "cover": normalize_cover(a.get("cover") or ""),
        "videos": PARTS,
        "subtitle": {"open": 0, "lan": ""},
        "no_reprint": a.get("no_reprint", 0),
        "open_elec": 0,
        "interactive": a.get("interactive", 0),
        "recreate": -1,
        "act_reserve_create": 0,
        "no_disturbance": 0,
        "dolby": 0,
        "lossless_music": 0,
        "up_selection_reply": False,
        "up_close_reply": False,
        "up_close_danmu": False,
        "web_os": 1,
        "is_360": -1,
        "handle_staff": False,
        "origin_state": 0,
        "topic_grey": 1,
        "csrf": ck["bili_jct"],
    }
    r = s.post(
        "https://member.bilibili.com/x/vu/web/edit",
        params={"csrf": ck["bili_jct"], "t": int(time.time() * 1000)},
        json=payload,
        timeout=60,
    )
    print("HTTP", r.status_code)
    print(r.text)
    r.raise_for_status()
    res = r.json()
    if res.get("code") != 0:
        raise RuntimeError(f"edit failed: {res}")
    print("SUCCESS reorder/retitle submitted")


if __name__ == "__main__":
    main()
