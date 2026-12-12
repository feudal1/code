# -*- coding: utf-8 -*-
"""Upload the 2026-12-03 RE4R Aha mod demo video to Bilibili."""
import io, json, logging, re, sys, time
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"H:\video\2026-12-03 17-39-01.mp4"
COVER = r"E:\mod_make\RE4_Aha\run\video_thumb_300.jpg"
TITLE = "RE4重制版 阿哈Mod实机演示：物理修复完成"
DESC = (
    "RE4重制版 阿哈（崩坏：星穹铁道）角色 Mod 实机演示。头发、裙摆、胸部物理都已修复，附带手杖替换小刀。\n\n"
    "Mod 下载：https://feudalmodmake.ifree.page/dl.php?m=re4r-aha\n"
    "制作仓库：https://gitee.com/feudal_1/mod-making\n"
    "乳摇物理调试复盘（CSDN）：https://blog.csdn.net/njsgcs/article/details/171818906\n\n"
    "安装：需要 REFramework，开启 LooseFileLoader，把压缩包内 natives 解压到游戏根目录。"
)
TID = 17  # 单机游戏
TAG = "生化危机4重制版,RE4R,阿哈,崩坏星穹铁道,mod,角色mod"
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

def probe_best_cdn():
    """bilitool probe(), but skip CDN lines that fail TLS/network instead of aborting."""
    ret = requests.get(
        "https://member.bilibili.com/preupload?r=probe",
        headers=up.headers,
        timeout=10,
    ).json()
    data, auto_os, min_cost = None, None, 0
    if ret["probe"].get("get"):
        method = "get"
    else:
        method = "post"
        data = bytes(int(1024 * 0.1 * 1024))
    for line in ret["lines"]:
        try:
            start = time.perf_counter()
            test = requests.request(method, f"https:{line['probe_url']}", data=data, timeout=20)
            cost = time.perf_counter() - start
            logger.info("probe %s cost %.2fs status %s", line["query"], cost, test.status_code)
            if test.status_code != 200:
                continue
            if not min_cost or min_cost > cost:
                auto_os, min_cost = line, cost
        except Exception as e:
            logger.warning("probe %s failed: %s", line.get("query"), type(e).__name__)
    if not auto_os:
        raise RuntimeError("no usable Bilibili upload CDN line")
    auto_os["cost"] = min_cost
    upos_url = auto_os["probe_url"].rstrip("OK")
    query_params = dict(param.split("=") for param in auto_os["query"].split("&"))
    logger.info("best cdn line: %s", auto_os)
    return upos_url, query_params.get("upcdn"), query_params.get("probe_version")

upos_url, cdn, pv = probe_best_cdn()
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
