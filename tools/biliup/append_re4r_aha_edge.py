# -*- coding: utf-8 -*-
"""Upload the 2026-12-04 skirt/hair-edge improvement recording and put it first in the RE4R Aha multipart video."""
import json, sys, time
from pathlib import Path

import append_re4r_aha_p2 as base

VIDEO = r"H:\video\2026-12-04 18-11-56.mp4"
STATE_FILE = Path(__file__).with_name("_re4r_aha_edge_upload.json")
NEW_PART = {
    "title": "12-04 阿哈Mod裙子和头发边缘改善",
    "desc": "",
}
EXISTING_PARTS = [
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


def edit_archive(uploaded):
    a = base.get_archive()
    videos = [
        {
            "filename": uploaded["filename"],
            "cid": uploaded["cid"],
            "title": NEW_PART["title"],
            "desc": NEW_PART["desc"],
        },
        *EXISTING_PARTS,
    ]
    payload = {
        "aid": base.AID,
        "copyright": a.get("copyright", 1),
        "tid": a.get("tid", 17),
        "title": a["title"],
        "desc_format_id": a.get("desc_format_id") or 9999,
        "desc": a.get("desc", ""),
        "tag": a.get("tag", ""),
        "dynamic": a.get("dynamic", ""),
        "cover": base.normalize_cover(a.get("cover") or ""),
        "videos": videos,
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
        "csrf": base.ck["bili_jct"],
    }
    r = base.s.post(
        "https://member.bilibili.com/x/vu/web/edit",
        params={"csrf": base.ck["bili_jct"], "t": int(time.time() * 1000)},
        json=payload,
        timeout=60,
    )
    print("HTTP", r.status_code)
    print(r.text)
    r.raise_for_status()
    res = r.json()
    if res.get("code") != 0:
        raise RuntimeError(f"edit failed: {res}")
    print("SUCCESS edge-improvement part submitted")


if __name__ == "__main__":
    if "--edit-only" in sys.argv:
        uploaded = json.loads(STATE_FILE.read_text(encoding="utf-8"))
    else:
        base.STATE_FILE = STATE_FILE
        uploaded = base.upload_video(VIDEO)
    edit_archive(uploaded)
