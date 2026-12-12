# -*- coding: utf-8 -*-
"""Submit the already-uploaded RE4R Aha video through Bilibili web add/v3."""
import io, sys, time
import requests
from bilitool.model.model import Model

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")

TITLE = "RE4重制版 阿哈Mod实机演示：物理修复完成"
DESC = (
    "RE4重制版 阿哈（崩坏：星穹铁道）角色 Mod 实机演示。头发、裙摆、胸部物理都已修复，附带手杖替换小刀。\n\n"
    "Mod 下载：https://feudalmodmake.ifree.page/dl.php?m=re4r-aha\n"
    "制作仓库：https://gitee.com/feudal_1/mod-making\n"
    "乳摇物理调试复盘（CSDN）：https://blog.csdn.net/njsgcs/article/details/171818906\n\n"
    "安装：需要 REFramework，开启 LooseFileLoader，把压缩包内 natives 解压到游戏根目录。"
)
TAG = "生化危机4重制版,RE4R,阿哈,崩坏星穹铁道,mod,角色mod"
COVER_URL = "https://archive.biliimg.com/bfs/archive/3fdfb2a85f4187d71aba76562a66200d513e77fb.jpg"
BILI_FILENAME = "n261203sa3mwpgscyd3p6y1s24kqs26f"
BIZ_ID = 44134433914

cfg = Model().get_config()
ck = cfg["cookies"]
payload = {
    "copyright": 1,
    "tid": 17,
    "title": TITLE,
    "desc_format_id": 9999,
    "desc": DESC,
    "tag": TAG,
    "dynamic": "",
    "cover": COVER_URL,
    "videos": [{"filename": BILI_FILENAME, "title": TITLE, "desc": "", "cid": BIZ_ID}],
    "subtitle": {"open": 0, "lan": ""},
    "no_reprint": 0,
    "open_elec": 0,
    "web_os": 3,
}

for attempt in range(1, 8):
    s = requests.Session()
    s.headers.update({
        "User-Agent": cfg["headers"]["User-Agent"],
        "Referer": "https://member.bilibili.com/",
        "Origin": "https://member.bilibili.com",
        "Accept": "application/json, text/plain, */*",
        "Connection": "close",
    })
    for k, v in ck.items():
        if v:
            s.cookies.set(k, v)
    try:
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
            break
    except Exception as e:
        print(f"submit attempt {attempt} failed: {type(e).__name__}: {e}")
    time.sleep(4 * attempt)
else:
    raise SystemExit("submit failed after retries")
