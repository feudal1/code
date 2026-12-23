# B站投稿链路（tools/biliup）

往 B 站 `feudal_` 账号（mid 7327538）投稿视频的本机链路。**普通视频传 B 站，不要放进 ts-assistant 的「数学视频」库**（`phil_video_build`/`mech_video_build` 是给电视端 `/api/math-videos` 的讲题课）。

## 环境

- Python 依赖：`bilitool`（上传器）+ `requests`，装在**系统 python**（非 venv），`tools\biliup` 目录下直接 `python xxx.py` 可跑。
- 登录态：`bilitool.model.Model().get_config()["cookies"]`（SESSDATA/bili_jct/DedeUserID/access_key），存 bilitool 自己的配置文件，不在这个目录。
- 验证登录：
  ```bash
  python -c "import requests;from bilitool.model.model import Model;ck=Model().get_config()['cookies'];print(requests.get('https://api.bilibili.com/x/web-interface/nav',cookies=ck,timeout=15).json()['data']['isLogin'])"
  ```
- cookie 过期重登：`python bili_login.py`（生成 `bili_login_qr.png`，手机 B 站 App 扫码）。

## 投稿

模板脚本：`publish_fw.py`（2026-11-24 FeudalWorld 稿件）、`publish_web.py`（2026-11-15 RE4R mod 稿件）、`publish_mech3d.py`（2026-11-26 机械原理 3D 课第一讲，`BV1hGySzWEmN`）。复制改开头 6 个常量：

| 常量 | 说明 |
|------|------|
| `VIDEO` | 本地 mp4 路径（分块直传，文件不挪） |
| `COVER` | 封面 jpg；没有现成图就用 ffmpeg 抽帧：`ffmpeg -y -ss <秒> -i <视频> -frames:v 1 -update 1 cover.jpg` |
| `TITLE` / `DESC` / `TAG` | 标题 / 简介 / 逗号分隔标签 |
| `TID` | 分区号：17=单机游戏（其它见 <https://github.com/FortuneDayssss/BilibiliUploader/wiki> 分区表） |
| `COPYRIGHT` | 1=自制，2=转载 |

> **简介末尾加群号（当前阶段，2026-12-23 用户确认）**：B站「关注自动回复」需要 **1000 粉丝**才能开启，当前账号粉丝未达标（约 161 粉），所以**现阶段每个新投稿视频的 `DESC` 末尾仍必须加 `QQ群：767062338`**（`DESC = DESC.rstrip() + "\nQQ群：767062338"`）。等粉丝破千、关注自动回复能开了，再改为：视频简介不带群号，群号只放 B 站账号「关注自动回复 → 被关注回复」文案 `QQ群：767062338`（该设置需在 B 站端手动维护，本机 PC 接口 `api.vc.bilibili.com/x/im/auto_reply/set_reply_text` 和 `/link_setting/v1/link_setting/set` 对本账号返回 `700009 权限不足`）。2026-12-23 已给最新已发布视频《丰川祥子 - 故乡黑龙江》`BV1oKUdzxE7Z` 的简介末尾补上 `QQ群：767062338`，对应投稿脚本 `publish_sakiko_guqing.py` 的 `DESC` 也已同步。发布前确认 `DESC` 末尾含 `QQ群：767062338`。

流程（脚本内置）：`cover_up` 传封面 → `probe`+`preupload` → upos 分块上传 → `finish_upload` → `POST /x/vu/web/add/v3`（client/add 已停用，只能走 web 端点）→ 成功打印 `bvid`。

跑法：`python publish_fw.py`（145MB 约 50s @3MB/s）。投完 `SUCCESS bvid = BVxxxx`。

## 新建合集并把稿件加进去（2026-12-12 实测）

合集（新版 `合集·XXX`，不是旧版「列表」）可以直接走创作中心接口，不必开浏览器点：

1. **建合集**：`POST https://member.bilibili.com/x2/creative/web/season/add?csrf=<bili_jct>`
   body JSON `{"title": "...", "cover": "<cover_up 返回的 URL>", "desc": "...", "captcha_token": ""}`
   → `data` 就是新的 `season_id`。封面 URL 用 `BiliUploader.cover_up()` 传图后拿到的 `https://archive.biliimg.com/...jpg`。
2. **查默认分组 sectionId**：`GET /x2/creative/web/seasons?pn=1&ps=30&order=desc&sort=mtime&filter=1`
   → `data.seasons[].season.id` = season_id；`data.seasons[].sections.sections[].id` = 默认分组 `sectionId`（「正片」）。
3. **把稿件加进合集**：`POST /x2/creative/web/season/section/episodes/add?csrf=<bili_jct>`
   body JSON `{"sectionId": <sectionId>, "episodes": [{"title": "...", "cid": <cid>, "aid": <aid>, "charging_pay": 0}], "csrf": "<bili_jct>"}`
   - `cid` 用 `/x/client/archive/view?aid=<aid>` 查；
   - **`charging_pay` 必须是 0/1 整数，传 `false` 会返回 `-400 请求错误`**（踩过）。

脚本示例：`C:\Users\Administrator\AppData\Local\Temp\opencode\publish_tomori.py`（2026-12-12 高松灯两首翻唱）。投完稿件 state=-1 审核中属正常，公开页要等审核。

## 歌曲/翻唱稿

- **成片必须有歌词（烧录进画面）**，不要只放壁纸；歌词排版、ASS 生成、B站合集、Pixiv 投稿全套经验见 `python-tools/ptools/tts/COVER.md`。
- 已发布稿件换视频源：`POST https://member.bilibili.com/x/vu/web/edit?csrf=<bili_jct>`，把同一 aid 的 `videos[].filename` / `cid` 换成新上传的，`web_os=1`；BVID 不变，重新进审核（2026-12-12 两条实测成功）。

## 给已有稿件追加分 P

模板脚本：`append_re4r_aha_p2.py`（2026-12-04 给 `BV1uskrzxEbF` 追加 P2）。流程：先按普通上传链路把新 mp4 传到 upos，拿到新分 P 的 `filename`/`cid`（即 `biz_id`），再把**原分 P + 新分 P** 全量放进 `videos` 数组，`POST https://member.bilibili.com/x/vu/web/edit`（query 带 `csrf` 和毫秒 `t`），body 带 `aid`；编辑稿 `web_os` 用 1（新投稿 add/v3 用 3），`is_360` 用 -1。提交后整稿会重新进入审核， member 端 `x/web/archive/videos?aid=<aid>` 能立刻看到新分 P，公开播放页要等审核/转码完成。

## 录屏源

本机 OBS 录制主要落 `H:\video\YYYY-MM-DD HH-MM-SS.mp4`（旧路径 `C:\Users\Administrator\Videos\YYYY-MM-DD HH-MM-SS.mp4`），按时间找「今天的视频」。
