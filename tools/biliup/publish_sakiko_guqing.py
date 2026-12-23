# -*- coding: utf-8 -*-
"""Upload the 丰川祥子《故乡黑龙江》车载DJ版 cover video to Bilibili.

Run from tools/biliup with the system Python (bilitool + requests installed there):
    python publish_sakiko_guqing.py
The script uploads the video as a new submission (music/翻唱 tid 31), then creates
the 丰川祥子 cover collection (if it does not exist) and adds this episode to it.
"""
import io
import json
import logging
import os
import re
import shutil
import sys
import time
from math import ceil
from pathlib import Path

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
logging.basicConfig(level=logging.INFO, format="%(message)s")

import requests
from bilitool.model.model import Model
from bilitool.upload.bili_upload import BiliUploader

SOURCE_VIDEO = r"H:\video\sakiko_guqing_cheza\祥子 - 故乡黑龙江 (车载DJ版)【AI翻唱】_歌词版_娃娃版.mp4"
SOURCE_COVER = r"H:\video\sakiko_guqing_cheza\cover_guqing_heilongjiang_cheza.jpg"
# ASCII aliases (hardlinks when possible) so the upload endpoint never sees CJK in the local filename.
VIDEO = r"H:\video\sakiko_guqing_cheza\video\_upload_sakiko_guqing.mp4"
COVER = r"H:\video\sakiko_guqing_cheza\video\_upload_sakiko_guqing_cover.jpg"
RECEIPT = r"H:\video\sakiko_guqing_cheza\video\_bilibili_publish.json"

TITLE = "丰川祥子 - 故乡黑龙江（车载DJ版）【AI翻唱】"
DESC = (
    "用丰川祥子音色 AI 翻唱 汤潮《故乡黑龙江》车载DJ版。\n"
    "右下角大肥鱼跟着演唱音高挤压拉长、不唱时上下左右游动；左侧娃娃跟着背景音乐律动。\n"
    "原曲：汤潮《故乡黑龙江》。AI 生成内容，仅供娱乐；原曲版权归原版权方所有。\n"
    "QQ群：767062338"
)
TAG = "丰川祥子,祥子,故乡黑龙江,汤潮,车载DJ,DJ,AI翻唱,Ave Mujica,BanG Dream,MyGO"
TID = 31  # 音乐-翻唱
COPYRIGHT = 1  # 自制

SEASON_TITLE = "AI翻唱【丰川祥子】合集"
SEASON_DESC = (
    "丰川祥子（Ave Mujica）音色 AI 翻唱合集，持续更新。\n"
    "DDSP-SVC 换声，AI 生成内容，仅供娱乐；原曲版权归原版权方所有。"
)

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


def post_get(r):
    try:
        return r.json()
    except Exception:
        print("HTTP", r.status_code, r.text[:500])
        raise


def main():
    alias_file(SOURCE_VIDEO, VIDEO)
    alias_file(SOURCE_COVER, COVER)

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
    res = post_get(r)
    if res.get("code") != 0:
        raise SystemExit(f"add/v3 failed: {res}")
    bvid = res["data"].get("bvid")
    aid = res["data"].get("aid")
    print("VIDEO SUCCESS bvid =", bvid, "aid =", aid)

    # Resolve the real cid (biz_id is normally the cid, but the archive view is authoritative).
    cid = biz_id
    for _ in range(5):
        try:
            av = s.get(
                "https://member.bilibili.com/x/client/archive/view",
                params={"aid": aid},
                timeout=20,
            ).json()
            videos = (av.get("data") or {}).get("videos") or []
            if videos and videos[0].get("cid"):
                cid = videos[0]["cid"]
                break
        except Exception as e:
            logger.info("cid lookup retry: %s", e)
        time.sleep(2)
    logger.info("aid=%s cid=%s", aid, cid)

    csrf = ck["bili_jct"]
    season_id = None
    section_id = None

    def find_season():
        nonlocal season_id, section_id
        r = s.get(
            "https://member.bilibili.com/x2/creative/web/seasons",
            params={"pn": 1, "ps": 50, "order": "desc", "sort": "mtime", "filter": 1},
            timeout=30,
        )
        j = r.json()
        seasons = (j.get("data") or {}).get("seasons") or []
        for row in seasons:
            se = row.get("season") or {}
            if se.get("title") != SEASON_TITLE:
                continue
            season_id = se.get("id")
            secs = (row.get("sections") or {}).get("sections") or []
            # Prefer the default section ("正片"), otherwise the first one.
            sec = next((x for x in secs if x.get("title") == "正片"), secs[0] if secs else None)
            if sec:
                section_id = sec.get("id")
            return row
        return None

    row = find_season()
    if not row:
        body = {
            "title": SEASON_TITLE,
            "cover": cover_url,
            "desc": SEASON_DESC,
            "captcha_token": "",
        }
        r = s.post(
            "https://member.bilibili.com/x2/creative/web/season/add",
            params={"csrf": csrf},
            json=body,
            timeout=30,
        )
        print("SEASON ADD", r.status_code, r.text[:800])
        js = post_get(r)
        if js.get("code") != 0:
            raise SystemExit(f"season/add failed: {js}")
        season_id = js.get("data")
        for _ in range(5):
            time.sleep(2)
            row = find_season()
            if row and section_id:
                break
    if not season_id:
        raise SystemExit("season id not found after creation")

    logger.info("season_id=%s section_id=%s", season_id, section_id)

    # Add the episode; the endpoint wants charging_pay as an integer 0/1.
    added = False
    for attempt in range(1, 6):
        r = s.post(
            "https://member.bilibili.com/x2/creative/web/season/section/episodes/add",
            params={"csrf": csrf},
            json={
                "sectionId": section_id,
                "episodes": [{"title": TITLE, "cid": cid, "aid": aid, "charging_pay": 0}],
                "csrf": csrf,
            },
            timeout=30,
        )
        print("EPISODE ADD", attempt, r.status_code, r.text[:800])
        js = post_get(r)
        if js.get("code") == 0:
            added = True
            break
        time.sleep(3)

    # Verify collection membership.
    time.sleep(2)
    row = find_season()
    found = False
    if row:
        for ep in row.get("part_episodes") or []:
            if ep.get("aid") == aid or ep.get("bvid") == bvid:
                found = True
                break
    print("COLLECTION", {"season_id": season_id, "section_id": section_id, "episode_added": added, "verified": found})

    receipt = {
        "bvid": bvid,
        "aid": aid,
        "cid": cid,
        "title": TITLE,
        "tid": TID,
        "cover_url": cover_url,
        "season_id": season_id,
        "season_title": SEASON_TITLE,
        "section_id": section_id,
        "episode_added": added,
        "collection_verified": found,
        "source_video": SOURCE_VIDEO,
        "published_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }
    Path(RECEIPT).write_text(json.dumps(receipt, ensure_ascii=False, indent=2), encoding="utf-8")
    print("RECEIPT", RECEIPT)
    print("URL", f"https://www.bilibili.com/video/{bvid}")
    if not added or not found:
        print("WARN: video is uploaded, but collection add/verify was not confirmed")


if __name__ == "__main__":
    try:
        main()
    finally:
        # Remove the ASCII aliases after a successful or failed attempt; source files remain.
        for p in (Path(VIDEO), Path(COVER)):
            try:
                if p.exists():
                    p.unlink()
            except OSError as e:
                print("cleanup skipped", p, e)
