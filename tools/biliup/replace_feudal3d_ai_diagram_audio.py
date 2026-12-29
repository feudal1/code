# -*- coding: utf-8 -*-
"""Replace the source video of BV1NU2MzvEL1 with the narrated MP4.

Uploads the new MP4 to UPOS to get a new filename/cid, then edits the existing
archive in place so the BVID and metadata (title/desc/tag/cover) stay the same.
"""
import io
import re
import sys
import time
from math import ceil
from pathlib import Path

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"H:\video\feudal3d-ai-space-diagram\feudal3d-ai-space-diagram-narrated.mp4"
AID = 117869455083293
BVID = "BV1NU2MzvEL1"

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

up = BiliUploader(__import__("logging").getLogger("pub"))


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


def upload_video():
    upos_url, cdn, pv = up.probe()
    file = Path(VIDEO)
    filesize = file.stat().st_size
    pre = up.preupload(filename=file.name, filesize=filesize, cdn=cdn, probe_version=pv)
    upos_uri = pre["upos_uri"].split("//")[-1]
    auth, biz_id, chunk_size = pre["auth"], pre["biz_id"], pre["chunk_size"]
    chunks = ceil(filesize / chunk_size)
    uid_resp = up.get_upload_video_id(upos_uri=upos_uri, auth=auth, upos_url=upos_url)
    upload_id, key = uid_resp["upload_id"], uid_resp["key"]
    bili_filename = re.search(r"/(.*)\.", key).group(1)
    print("uploading", filesize, "bytes, chunks", chunks, "bili_filename", bili_filename, "biz_id", biz_id)
    with file.open("rb") as fio:
        up.upload_video_in_chunks(
            upos_uri=upos_uri, auth=auth, upload_id=upload_id, fileio=fio,
            filesize=filesize, chunk_size=chunk_size, chunks=chunks, upos_url=upos_url,
        )
    up.finish_upload(
        upos_uri=upos_uri, auth=auth, filename=file.name, upload_id=upload_id,
        biz_id=biz_id, chunks=chunks, upos_url=upos_url,
    )
    return bili_filename, biz_id


def main():
    if not Path(VIDEO).is_file():
        raise SystemExit(f"missing video: {VIDEO}")
    a = get_archive()
    title = a.get("title") or "把四足机器人画成 AI 能读的空间分布图｜Feudal3D 参数化建模"
    print("archive", a.get("bvid"), "old cid from archive not stored in list; uploading new source")
    bili_filename, biz_id = upload_video()
    payload = {
        "aid": AID,
        "copyright": a.get("copyright", 1),
        "tid": a.get("tid", 232),
        "title": title,
        "desc_format_id": a.get("desc_format_id") or 9999,
        "desc": a.get("desc", ""),
        "tag": a.get("tag", ""),
        "dynamic": a.get("dynamic", ""),
        "cover": normalize_cover(a.get("cover") or ""),
        "videos": [{"filename": bili_filename, "cid": biz_id, "title": title, "desc": ""}],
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
    print("edit HTTP", r.status_code)
    print(r.text)
    res = r.json()
    if res.get("code") != 0:
        raise SystemExit(f"edit failed: {res}")
    print("SUCCESS edit submitted; new filename", bili_filename, "new cid", biz_id)
    # Show the member-side part list; the page may enter review/transcode.
    r2 = s.get("https://member.bilibili.com/x/web/archive/videos", params={"aid": AID}, timeout=20)
    print("member videos", r2.text[:1200])


if __name__ == "__main__":
    main()
