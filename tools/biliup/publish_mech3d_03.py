# -*- coding: utf-8 -*-
"""bilitool 上传 + web add/v3 投稿（机械原理 3D 课第三讲：行星轮系与转化轮系法）"""
import io, json, logging, re, sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"E:\code\mech_course_3d\lessons\03_planetary_gears\3D看懂行星轮系_机械原理3D课03_伊落玛丽日语版.mp4"
COVER = r"E:\code\tools\biliup\_mech3d03_cover_hero.jpg"
TITLE = "机械原理 3D 课：3D 看懂行星轮系，周转轮系与转化轮系法"
DESC = (
    "机械原理 3D 课第三讲。机构模型全部用 Feudal3D 参数化建模（Feudal3D 原生铰链+速比配合电机驱动），"
    "画面由真实 Feudal3D 页面逐帧渲染，配伊落玛丽日语旁白 + 中文字幕；模型文件可在 Feudal3D 里直接打开跑电机仿真。\n"
    "内容：定轴轮系复习、行星轮系结构（太阳轮/行星轮/内齿圈/行星架，F=2）、"
    "转化轮系法 (ωS−ωH)/(ωR−ωH) = −zR/zS 分步推导、减速器用法与同心/均布条件、差动轮系。"
)
TID = 232  # 科技-科工机械
TAG = "机械原理,行星轮系,周转轮系,转化轮系法,齿轮传动,3D建模,AI,Feudal3D"
COPYRIGHT = 1  # 自制

logger = logging.getLogger("pub")
up = BiliUploader(logger)
cfg = Model().get_config()
ck = cfg["cookies"]

s = requests.Session()
s.headers.update({
    "User-Agent": cfg["headers"]["User-Agent"],
    "Referer": "https://member.bilibili.com/",
    "Origin": "https://member.bilibili.com",
})
for k, v in ck.items():
    if v:
        s.cookies.set(k, v)

cover_url = ""
if Path(COVER).exists():
    cover_url = up.cover_up(COVER)
    logger.info("cover url: %s", cover_url)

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
