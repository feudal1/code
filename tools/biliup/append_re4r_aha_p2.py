# -*- coding: utf-8 -*-
"""Append the 2026-12-04 RE4R Aha physics-fix recording as P2 of yesterday's video."""
import io, json, logging, re, sys, time
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader
import requests

VIDEO = r"H:\video\2026-12-04 11-56-37.mp4"
AID = 117721815583391
BVID = "BV1uskrzxEbF"
P1_FILENAME = "n261203sa3mwpgscyd3p6y1s24kqs26f"
P1_CID = 44134433914
P2_TITLE = "阿哈Mod物理进一步修复"
STATE_FILE = Path(__file__).with_name("_re4r_aha_p2_upload.json")

logger = logging.getLogger("append-p2")
up = BiliUploader(logger)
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


def probe_best_cdn():
    ret = requests.get(
        "https://member.bilibili.com/preupload?r=probe",
        headers=up.headers,
        timeout=10,
    ).json()
    data, auto_os, min_cost = None, None, 0
    method = "get" if ret["probe"].get("get") else "post"
    if method == "post":
        data = bytes(int(1024 * 0.1 * 1024))
    for line in ret["lines"]:
        try:
            start = time.perf_counter()
            test = requests.request(method, f"https:{line['probe_url']}", data=data, timeout=20)
            cost = time.perf_counter() - start
            logger.info("probe %s cost %.2fs status %s", line["query"], cost, test.status_code)
            if test.status_code == 200 and (not min_cost or cost < min_cost):
                auto_os, min_cost = line, cost
        except Exception as e:
            logger.warning("probe %s failed: %s", line.get("query"), type(e).__name__)
    if not auto_os:
        raise RuntimeError("no usable Bilibili upload CDN line")
    upos_url = auto_os["probe_url"].rstrip("OK")
    query_params = dict(param.split("=") for param in auto_os["query"].split("&"))
    logger.info("best cdn line: %s cost %.2fs", auto_os["query"], min_cost)
    return upos_url, query_params.get("upcdn"), query_params.get("probe_version")


def upload_video(path):
    upos_url, cdn, pv = probe_best_cdn()
    file = Path(path)
    filesize = file.stat().st_size
    pre = up.preupload(filename=file.name, filesize=filesize, cdn=cdn, probe_version=pv)
    upos_uri = pre["upos_uri"].split("//")[-1]
    auth, biz_id, chunk_size = pre["auth"], pre["biz_id"], pre["chunk_size"]
    chunks = ceil(filesize / chunk_size)
    uid_resp = up.get_upload_video_id(upos_uri=upos_uri, auth=auth, upos_url=upos_url)
    upload_id, key = uid_resp["upload_id"], uid_resp["key"]
    bili_filename = re.search(r"/(.*)\.", key).group(1)
    logger.info("bili_filename=%s biz_id=%s chunks=%d size=%d", bili_filename, biz_id, chunks, filesize)

    url = f"https:{upos_url}{upos_uri}"
    with file.open("rb") as fio:
        for chunknum in range(chunks):
            batch = fio.read(chunk_size)
            params = {
                "partNumber": chunknum + 1,
                "uploadId": upload_id,
                "chunk": chunknum,
                "chunks": chunks,
                "size": len(batch),
                "start": chunknum * chunk_size,
                "end": chunknum * chunk_size + len(batch),
                "total": filesize,
            }
            for attempt in range(1, 5):
                try:
                    res = up.session.put(url, params=params, data=batch, headers={"X-Upos-Auth": auth}, timeout=120)
                    if res.status_code == 200:
                        break
                    raise RuntimeError(f"HTTP {res.status_code}: {res.text[:200]}")
                except Exception as e:
                    if attempt == 4:
                        raise
                    logger.warning("chunk %d/%d attempt %d failed: %s", chunknum + 1, chunks, attempt, e)
                    time.sleep(2 * attempt)
            if chunknum % 5 == 0 or chunknum == chunks - 1:
                logger.info("uploaded chunk %d/%d", chunknum + 1, chunks)

    up.finish_upload(
        upos_uri=upos_uri, auth=auth, filename=file.name, upload_id=upload_id,
        biz_id=biz_id, chunks=chunks, upos_url=upos_url,
    )
    info = {"filename": bili_filename, "cid": biz_id, "video": str(file), "uploaded_at": int(time.time())}
    STATE_FILE.write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
    logger.info("upload finished; state saved to %s", STATE_FILE)
    return info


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
    raise RuntimeError(f"target archive {BVID} not found on first archive page")


def normalize_cover(cover):
    if cover.startswith("http://") or cover.startswith("https://"):
        return "//" + cover.split("://", 1)[1]
    return cover


def edit_archive(uploaded):
    a = get_archive()
    cover = normalize_cover(a.get("cover") or "")
    videos = [
        {"filename": P1_FILENAME, "title": a["title"], "desc": "", "cid": P1_CID},
        {"filename": uploaded["filename"], "title": P2_TITLE, "desc": "", "cid": uploaded["cid"]},
    ]
    payload = {
        "aid": AID,
        "copyright": a.get("copyright", 1),
        "tid": a.get("tid", 17),
        "title": a["title"],
        "desc_format_id": a.get("desc_format_id") or 9999,
        "desc": a.get("desc", ""),
        "tag": a.get("tag", ""),
        "dynamic": a.get("dynamic", ""),
        "cover": cover,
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
        "csrf": ck["bili_jct"],
    }
    r = s.post(
        "https://member.bilibili.com/x/vu/web/edit",
        params={"csrf": ck["bili_jct"], "t": int(time.time() * 1000)},
        json=payload,
        timeout=60,
    )
    print("HTTP", r.status_code)
    print(r.text)
    r.raise_for_status()
    res = r.json()
    if res.get("code") != 0:
        raise RuntimeError(f"edit failed: {res}")
    print("SUCCESS edit submitted")


if __name__ == "__main__":
    if "--edit-only" in sys.argv:
        uploaded = json.loads(STATE_FILE.read_text(encoding="utf-8"))
    else:
        uploaded = upload_video(VIDEO)
    edit_archive(uploaded)
