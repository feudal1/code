# -*- coding: utf-8 -*-
"""bilitool 上传 + web add/v3 投稿（机械原理 3D 课第二讲：局部自由度与虚约束）"""
import io, json, logging, re, sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"E:\code\mech_course_3d\lessons\02_freedom_constraints\3D看懂局部自由度与虚约束_机械原理3D课02_天津风日语版.mp4"
COVER = r"E:\code\tools\biliup\_mech3d02_cover.jpg"
TITLE = "机械原理 3D 课：3D 看懂局部自由度与虚约束（凸轮滚子×平行四边形）"
DESC = (
    "机械原理 3D 课第二讲。机构模型全部用 Feudal3D 参数化建模，画面由真实 Feudal3D 页面逐帧渲染，"
    "配天津风日语旁白 + 中文字幕；模型文件可在 Feudal3D 里直接打开跑电机仿真。\n"
    "内容：局部自由度（凸轮滚子从动件里滚子的自转）、虚约束（平行四边形附加杆 EF 的重复约束）、"
    "完整修正公式 F = 3(n-1) − 2PL − PH − f + v。"
)
TID = 232  # 科技-科工机械
TAG = "机械原理,局部自由度,虚约束,凸轮机构,平行四边形机构,3D建模,AI,Feudal3D"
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
