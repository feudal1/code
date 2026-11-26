# -*- coding: utf-8 -*-
"""bilitool 上传 + web add/v3 投稿（client/add 已被 B 站停用）"""
import io, json, logging, re, sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"E:\code\tools\biliup\re4r_mod_5min.mp4"
COVER = r"E:\code\tools\biliup\frame1.png"
TITLE = "生化危机4重制版 自制角色Mod 实机演示"
DESC = (
    "RE4R 自制角色替换 mod 实机演示。\n"
    "mod 制作仓库：https://gitee.com/feudal_1/mod-making\n"
    "mod 下载站：https://feudalmodmake.ifree.page"
)
TID = 17  # 单机游戏
TAG = "生化危机4重制版,RE4R,mod,角色mod"
COPYRIGHT = 1  # 自制

logger = logging.getLogger("pub")
up = BiliUploader(logger)
cfg = Model().get_config()
ck = cfg["cookies"]

# --- web session (SESSDATA + bili_jct) ---
s = requests.Session()
s.headers.update({
    "User-Agent": cfg["headers"]["User-Agent"],
    "Referer": "https://member.bilibili.com/",
    "Origin": "https://member.bilibili.com",
})
for k, v in ck.items():
    if v:
        s.cookies.set(k, v)

# --- cover ---
cover_url = ""
if Path(COVER).exists():
    cover_url = up.cover_up(COVER)
    logger.info("cover url: %s", cover_url)

# --- upload video (same flow as bilitool, capture filename+biz_id) ---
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

# --- web submit ---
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
print("HTTP", r.status_code)
print(r.text)
res = r.json()
if res.get("code") == 0:
    print("SUCCESS bvid =", res["data"].get("bvid"), "aid =", res["data"].get("aid"))
