# -*- coding: utf-8 -*-
"""bilitool 上传 + web add/v3 投稿（玛丽线代 RVC 换声演示，第4讲）"""
import io, json, logging, re, sys
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"E:\media\linear_algebra_mari\out\p04_mari.mp4"
COVER = r"E:\code\tools\biliup\_mari_linear_cover.jpg"
TITLE = "【RVC变声演示】线性代数 第4讲，但老师是伊落玛丽"
DESC = (
    "【技术演示】把线性代数课老师的声音换成了伊落玛丽（Blue Archive）的音色，内容仍是原课程英语原声。\n"
    "\n"
    "■ 原理\n"
    "不是重新配音，而是 RVC（Retrieval-based Voice Conversion）音色转换：保留老师原来的语速、停顿、发音和时间轴，只替换音色。\n"
    "流程：下载原视频 → ffmpeg 提取 16kHz 单声道音频 → 切成约 2 分钟的小段 → RVC 模型（IochiMari，音高 +12，rmvpe 提取基频）逐段批量转换 → 按采样数精确对齐无缝拼回 → 轻降噪后混回原视频（画面流直接拷贝不重编码，音画完全同步）。\n"
    "\n"
    "■ 耗时\n"
    "RTX 4060 Ti 本地跑：一节约 52 分钟的课全程约 6~10 分钟（RVC 转换本身约 4 分钟，其余是下载与混流）。42 讲全系列正两路并行批量转换。\n"
    "\n"
    "原视频：BV1zkcsz9E7t【利伯缇大学】线性代数（全42讲，双语字幕）https://www.bilibili.com/video/BV1zkcsz9E7t\n"
    "本视频仅为语音转换技术演示，侵删。"
)
TID = 231  # 与原片同分区
TAG = "RVC,语音转换,伊落玛丽,蔚蓝档案,线性代数,AI变声,技术演示"
COPYRIGHT = 2  # 转载（原片二创演示）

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
    # 转载（copyright=2）必须带来源，否则 21021「稿件转载来源不能为空」
    "source": "https://www.bilibili.com/video/BV1zkcsz9E7t",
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
