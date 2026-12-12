# -*- coding: utf-8 -*-
"""bilitool 上传 + web add/v3 投稿（Feudal3D 九机构演示片）"""
import io, logging, re, sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"E:\code\mech_course_3d\_probe\showcase\Feudal3D机构演示_9个新机构.mp4"
COVER = r"E:\code\tools\biliup\_showcase9_cover.jpg"
TITLE = "Feudal3D 机械机构演示：9 个新机构，全部带应用内原生电机"
DESC = (
    "苏格兰轭（正弦机构）、牛头刨床急回机构、四槽 / 六槽槽轮、单 / 双万向节、十字滑块联轴器、"
    "切比雪夫近似直线、珀西里尔精确直线——9 个机构连贯演示。\n"
    "模型全部用 Feudal3D 参数化建模，配合与电机写入 .f3d.json；画面由真实 Feudal3D 页面逐帧渲染，"
    "应用里「运行仿真」可直接复现（非外部摆位动画）。\n"
    "配套机械原理 3D 课系列见投稿列表。"
)
TID = 232  # 科技-科工机械
TAG = "机械原理,机构学,3D建模,CAD,仿真,Feudal3D,槽轮,万向节,四杆机构"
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