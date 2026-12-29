# -*- coding: utf-8 -*-
"""Upload the Feudal3D AI spatial-diagram video to Bilibili."""
import io
import logging
import re
import sys
from math import ceil
from pathlib import Path

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"H:\video\feudal3d-ai-space-diagram\feudal3d-ai-space-diagram.mp4"
COVER = r"E:\code\feudal3d\examples\quadruped\quadruped-status-cover.jpg"
TITLE = "把四足机器人画成 AI 能读的空间分布图｜Feudal3D 参数化建模"
DESC = (
    "四足机器人检修顶盖电控层改造：电池进舱、树莓派/幻尔舵机板上移到顶盖新层、"
    "桅杆经转接桥抬高 76.1 mm。视频用一张由模型数据生成的空间分布图，"
    "说明 AI 怎么读 3D 模型：装配树、高度剖面、顶视孔位、间隙/状态；"
    "再配合 7 KB 阅读蓝图和 query/MCP 工具做确定性验证。\n"
    "文章：https://blog.csdn.net/njsgcs/article/details/173250174\n"
    "仓库：https://gitee.com/feudal_1/feudal3d"
)
DESC = DESC.rstrip() + "\nQQ群：767062338"
TID = 232  # 科技-科工机械
TAG = "AI,3D建模,四足机器人,Feudal3D,空间分布图,参数化建模,机器人"
COPYRIGHT = 1

assert Path(VIDEO).is_file(), f"video missing: {VIDEO}"
assert Path(COVER).is_file(), f"cover missing: {COVER}"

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
        upos_uri=upos_uri,
        auth=auth,
        upload_id=upload_id,
        fileio=fio,
        filesize=filesize,
        chunk_size=chunk_size,
        chunks=chunks,
        upos_url=upos_url,
    )
up.finish_upload(
    upos_uri=upos_uri,
    auth=auth,
    filename=file.name,
    upload_id=upload_id,
    biz_id=biz_id,
    chunks=chunks,
    upos_url=upos_url,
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
try:
    res = r.json()
    if res.get("code") == 0:
        print("SUCCESS bvid =", res["data"].get("bvid"), "aid =", res["data"].get("aid"))
    else:
        print("FAILED", res)
except Exception as e:
    print("JSON error", e)
