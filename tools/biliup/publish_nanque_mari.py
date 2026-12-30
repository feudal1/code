# -*- coding: utf-8 -*-
"""Upload 难却 伊落玛丽 AI cover (round1C, mari_v4_e100) to Bilibili.

Run from tools/biliup with the system Python (bilitool + requests installed there):
    python publish_nanque_mari.py
"""
import io
import logging
import os
import re
import shutil
import sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

import requests
from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader

SOURCE_VIDEO = r"H:\video\tts\nanque_synth\v3_bite_analysis\round1_video\难却_伊落玛丽_mari_v4_e100_round1C.mp4"
VIDEO = r"H:\video\tts\nanque_synth\v3_bite_analysis\round1_video\work\_upload_nanque_mari_v4.mp4"
COVER = r"E:\code\tools\biliup\_nanque_mari_cover.jpg"

TITLE = "伊落玛丽 - 难却【AI翻唱】"
DESC = (
    "用洛天依调校的《难却》人声，经 RVC 换声为伊落玛丽（Blue Archive）音色，"
    "并与原版和声、伴奏混音而成的完整 AI 翻唱；画面沿用带歌词的歌词视频。\n"
    "原曲：《难却》（洛天依）。\n"
    "AI 生成内容，仅供娱乐；原曲版权归原版权方所有。\n"
    "QQ群：767062338"
)
TAG = "伊落玛丽,蔚蓝档案,难却,洛天依,AI翻唱,RVC,虚拟歌姬,二次元"
TID = 31  # 音乐-翻唱
COPYRIGHT = 1  # 自制

logger = logging.getLogger("pub")
up = BiliUploader(logger)
cfg = Model().get_config()
ck = cfg["cookies"]
if not ck.get("bili_jct") or not ck.get("SESSDATA"):
    raise SystemExit("Bilibili login cookies missing; run bili_login.py first")

s = requests.Session()
s.headers.update({
    "User-Agent": cfg["headers"]["User-Agent"],
    "Referer": "https://member.bilibili.com/",
    "Origin": "https://member.bilibili.com",
})
for k, v in ck.items():
    if v:
        s.cookies.set(k, v)


def alias_file(src, dst):
    src_p, dst_p = Path(src), Path(dst)
    if not src_p.is_file():
        raise SystemExit(f"source file missing: {src_p}")
    if dst_p.exists():
        return
    try:
        os.link(src_p, dst_p)
    except OSError:
        shutil.copy2(src_p, dst_p)


alias_file(SOURCE_VIDEO, VIDEO)
file = Path(VIDEO)
filesize = file.stat().st_size
logger.info("video: %s (%d bytes)", SOURCE_VIDEO, filesize)

cover_url = up.cover_up(COVER)
logger.info("cover url: %s", cover_url)

upos_url, cdn, pv = up.probe()
pre = up.preupload(filename=file.name, filesize=filesize, cdn=cdn, probe_version=pv)
upos_uri = pre["upos_uri"].split("//")[-1]
auth, biz_id, chunk_size = pre["auth"], pre["biz_id"], pre["chunk_size"]
chunks = ceil(filesize / chunk_size)
uid_resp = up.get_upload_video_id(upos_uri=upos_uri, auth=auth, upos_url=upos_url)
upload_id, key = uid_resp["upload_id"], uid_resp["key"]
bili_filename = re.search(r"/(.*)\.", key).group(1)
logger.info("bili_filename=%s biz_id=%s chunks=%d", bili_filename, biz_id, chunks)

with file.open("rb") as fio:
    up.upload_video_in_chunks(
        upos_uri=upos_uri, auth=auth, upload_id=upload_id, fileio=fio,
        filesize=filesize, chunk_size=chunk_size, chunks=chunks, upos_url=upos_url,
    )
up.finish_upload(
    upos_uri=upos_uri, auth=auth, filename=file.name, upload_id=upload_id,
    biz_id=biz_id, chunks=chunks, upos_url=upos_url,
)
logger.info("video uploaded, submitting via web add/v3 ...")

payload = {
    "copyright": COPYRIGHT,
    "tid": TID,
    "title": TITLE,
    "desc_format_id": 9999,
    "desc": DESC,
    "tag": TAG,
    "dynamic": "",
    "cover": cover_url,
    "videos": [{"filename": bili_filename, "title": TITLE, "desc": "", "cid": biz_id}],
    "subtitle": {"open": 0, "lan": ""},
    "no_reprint": 0,
    "open_elec": 0,
    "web_os": 3,
}
r = s.post(
    "https://member.bilibili.com/x/vu/web/add/v3",
    params={"csrf": ck["bili_jct"]},
    json=payload,
    timeout=60,
)
print("ADD HTTP", r.status_code)
print(r.text[:1000])
res = r.json()
if res.get("code") != 0:
    raise SystemExit(f"add/v3 failed: {res}")
print("SUCCESS bvid =", res["data"].get("bvid"), "aid =", res["data"].get("aid"))
