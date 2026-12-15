# AGENTS.md（tv-player 电视播放器）

海尔老电视（HRA920L，Android 5.1 / API 22）用的极简遥控器播放器，包名 `com.devin.tvplayer`，无依赖纯 Java 单文件。

## 构建与安装

- 构建：`powershell -ExecutionPolicy Bypass -File build.ps1`（javac → d8 → aapt2 link → jar 塞 dex → zipalign → apksigner；工具链 = `E:\tools\jdk-21` + `%LOCALAPPDATA%\Android\Sdk\build-tools\36.0.0` + `platforms\android-36`）。产物 `tvplay.apk`。
- 签名 `tvplay.keystore`（CN=TVPlay）由构建脚本自动生成，**gitignored**，备份在 `E:\my_data\tvplayer-sign\`。2026-11-24 v1.1 起换用本 keystore；初代（外部会话建的，源码和签名都没留下）签名不同，升级要先 `adb uninstall com.devin.tvplayer`（观看进度 SharedPreferences 会丢）。
- 装到电视：`adb connect <电视IP>:5555` → `adb install -r tvplay.apk`（同签名可直接 -r）。电视 5555 端口常开。**IP 会变，别背老地址**（2026-12-14 从 192.168.1.3 变成 .9）：扫 `192.168.1.1-254:5555` 找到开着的几台，逐台 `getprop ro.product.model`，电视 = **HRA920L**，其它开 5555 的常见是 vivo 平板 PA2473（192.168.1.129/235 等），装错就麻烦了。adb 用 `%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe`，不在 PATH。

## 功能

- 列表分十三页，**列表态 ←→ 方向键切页**，顶部标签条显示当前页：
  - **片库** = conf `list=`/`url=` 在线源置顶 + **本地** `/sdcard/*.mp4|ts|mkv|m4v` 随后（教学视频不混这页，用户明确要求分开）
  - **央视直播**（2026-12-15 加，挂在片库最上面）：电视 `/sdcard/tvplayer.conf` 加一行 `list=http://192.168.1.230:8787/api/cctv.m3u`，片库页顶就是 `【央视】CCTV-1 综合` … 16 个台（CCTV-1~15、17，CCTV-16/5+ 没找到稳定源）。播放列表由 chat-proxy `server/cctvLive.mjs` 生成：`shangyan-livod-cdn.cmsrict.com/gitv_live/G_CCTV-<n>-HQ/<n>.m3u8`（H.264 Main 1080p25 + AAC，分段 4~5MB/10s，直播无 ENDLIST），请求时并行探活+缓存 10 分钟、全挂退回全量列表。App 里这些 m3u8 照常被 `proxify` 包成 `/api/hls.m3u8?u=` 预取代理，**实测电视能连续播 2 分钟以上（dur=-1 属正常直播，pos 一直涨），拖动进度条对直播没意义**。CDN 是公共跨网地址，哪天失效改 `cctvLive.mjs` 的 `CDN`/`CCTV_CHANNELS` 即可。
  - **直播换台（2026-12-15）**：`parseM3U` 遇到 `group-title="央视"`（或 list 地址含 `/api/cctv`）会把 src/名字按顺序记进 `liveSrcs/liveNames`；播放中 `curSrc` 命中这个表就是「直播态」——**上下键换台（+1/−1，到头绕回，OSD 显示「3/16 CCTV-3 综艺」）**，左右键改成音量（直播没有 ±10s 快进）。非直播播放/其它列表完全不变（上下=音量、左右=±10s）。加别的直播列表时同样给 `group-title` 打上「央视」以外的标签不会进换台表，要换台就用 `list=` 指到 `/api/cctv.m3u` 这类地址。
  - **教学** = chat-proxy `remote=` 教学视频接口（`source=url` 直链直接用、本地条目拼 `/api/teaching-videos/file?id=`、`bilibili` 跳过）
  - **推荐** = B站热门（`popular` 随机前 5 页）；条目存 `bili://bvid/cid` 伪协议。播放链（2026-12-05 v1.9 起）：**优先走 `<remote>/api/bili-hd.ts?bvid=&cid=` 服务端混流**（chat-proxy `server/biliHdMux.mjs`：用 `.local/bili-cookie.txt` 登录态解析 dash，ffmpeg `-c copy` 实时混流成 **MPEG-TS** 管道输出，有 1080p 就给 1080p；最佳 ≤720p 时 302 回普通 mp4 直链保住进度/seek），播放失败 onError 自动回落 `resolveBiliDirect` 老链（`x/player/playurl?fnval=1&platform=html5&high_quality=1&qn=116` 解析 mp4 直链，cid=0 走 `view` 接口补）；播放带 UA + `Referer: bilibili.com`，进度 key 用 bili:// 串因为 cdn 地址会过期。**关键教训**：① mp4 durl 免登录封顶 360p（不加 qn）/720p（qn=64+），**登录也封顶 720p**，1080p 只有 dash 音视频分离流；② 老电视 MediaPlayer **吃不了分片 fmp4**（pipe 输出的 empty_moov，秒报 completed），但能播 MPEG-TS 流（代价：dur=-1 没时长、不能 seek）；③ 登录 cookie 必须带 buvid3（`x/frontend/finger/spi` 现取）否则 nav/playurl 当未登录；④ ffmpeg 在 `E:\tools\ffmpeg\ffmpeg.exe`（imageio-ffmpeg v7.1 复制件）；⑤ cookie 存 chat-proxy `.local/bili-cookie.txt`（gitignored），2026-12-05 扫码登录，SESSDATA 约一年有效
  - **知识** = B站知识区（`newlist?rid=36` 分区新投稿，免登录，cid 直出）
  - **AI** = B站搜索 `search/type?keyword=人工智能&order=click`（搜索接口匿名风控很凶常回 HTML/412，拉空兜底 `newlist?rid=188` 科技区）；**B站 api 接口一律不能带 Referer**（带了必回 aba 错误页 HTML，buvid3 随机 cookie 有助过风控），所有 JSON 接口走 `fetchJson`（直连返回非 JSON 自动改走 chat-proxy `/api/proxy` 代取）；chat-proxy 侧 Referer 也只给 upos/bilivideo/hdslb 媒体 CDN
  - **生活 / 美食 / 萌宠** = 三个独立页（用户要求分开不混合）：生活=`newlist?rid=160`、美食=`newlist?rid=211`、萌宠=搜索「萌宠」order=click（**动物圈 rid=217 及子区 newlist 恒空，dynamic/region 接口已 -404，B站这区对老接口废了**，风控兜底生活区）
  - **美剧** = MacCMS vod 多源：`VOD_DRAMA` 表每行 {api 基址, 想要的分类名}，每页随机挑一源 → `ac=list` 探测 type_id（先精确再包含匹配，跳过综艺/动漫/电影/体育；`vodTypeCache` 按「基址|分类」缓存）→ `ac=videolist&t=<id>` 每剧一行，src=`vod://<基址hash>:<vod_id>` 存 vodMap，**点进去才展开分集**（首行「返回片单」back://，返回键同效）；`vod_play_url` 取 `$$$` 前第一个源。当前源 = conf `vod=` 基址（默认 wujinapi，分类**美国剧**/欧美剧——早期代码按「欧美」模糊匹配命中了欧美综艺，全是电视节目不是剧，教训：分类名要精确优先）+ `jszyapi.com`（欧美剧）
  - **电影** = 同上机制 `VOD_MOVIE` 表：wujinapi **Netflix电影** + jszyapi 科幻片/动作片（美片为主）；电影条目点进去就「正片」一行
  - **清剧** = MacCMS 快源（金鹰/虎牙/最大/牛牛 **内地剧·国产剧**）+ `QING_SEARCH` 名剧关键词 `wd=` 首屏；片名过滤宫斗关键词（甄嬛/如懿/延禧等），内地剧续页再筛清朝相关字；播放入口同美剧 vodMap。**网速**依赖 2026-12-05 实测快源 + `remote=` chat-proxy `hls.m3u8` 并行预取
  - **宝莱坞** = 金鹰/虎牙/最大 `wd=` 搜 `BOLLYWOOD_SEARCH`（三傻/摔跤吧/巴霍巴利等）+ 片名过滤（去掉印尼短剧等垃圾关键词）；续页轮询下一关键词
  - **动漫** = **bmddm.com**（黑猫动漫，无 MacCMS `provide` 接口）：电视经 `remote=` → chat-proxy `/api/bmddm-videos` 片单、`/api/bmddm-episodes` 分集、`/api/bmddm-play` Playwright 解析 m3u8 再走 `hls.m3u8` 预取
- **收藏页（第 13 页）** = 写死片单（号角与白鸽 33 期 bvid+cid、钢铁 20 集 cid 表、楚汉/明日之丈/EVA 的 m3u8 表）+ **B站 UP 主页**：路祸社 2850224、**猎人战情室 2109906209**、**一摩尔炸鸡翅 34842921**（2026-12-15 加，xQc 切片翻译）、上校派大星 1433916603、法外狂徒张三 199787639。UP 行**只用 prefs 缓存上屏、打开收藏页零网络**（没缓存显示「（点开加载）」），点进去才在后台线程拉列表并自动展开分集。
  - UP 列表**必须走 chat-proxy `GET /api/bili-up-videos?mid=<mid>`**（`server/biliUp.mjs`，ps=50 翻页 + 30 分钟内存缓存，猎人战情室 832 条约 30 秒一次性给全量，之后命中缓存 0 秒）。**电视自己调 `x/space/wbi/arc/search` 现在必失败**：只带 wbi 签名回 `-352 风控校验失败`，带 Referer 直接回 HTML 412 拦截页——必须同时带 ① `buvid3/buvid4`（`x/frontend/finger/spi` 现取）② `dm_img_list/dm_img_str/dm_cover_img_str/dm_img_inter` 假指纹 ③ `platform=web&web_location=1550101` ④ 本机 B站登录态 `ts-assistant/.local/bili-cookie.txt` 的 SESSDATA（不登录约一半请求 412/-352，靠换 buvid 重试兜）。老版本 App 里那套「App 自己 wbi 签名翻页」的代码已删，别再加回来。
  - **服务端最多翻 40 页 = 最新 2000 期**（`MAX_PAGES`）：一摩尔炸鸡翅投稿 8273 条，全翻要 166 页、3 分钟以上，电视读超时会炸；接口里 `total` 给真实总数、`truncated=true` 表示后面还有没翻（不是失败，缓存照 30 分钟），App 标签显示「最新 2000 / 共 8273 期」，拉全量的 UP 仍显示「N 期·新→旧」。
  - 收藏页的 UP 条目播 `bili://bvid/0` 走**直连 mp4**（`resolveBiliDirect`，720p 可拖进度、进度角标正常）；写死片单/美剧那套仍按原规则（混流 TS 1080p）。
- **滚到底自动续页**（推荐/知识/AI/生活/美食/萌宠/美剧/电影/清剧/宝莱坞/动漫十一页）：推荐页每次随机换分区（`ZONE_POOL` 15 个区 + 随机页号，popular 榜单十几页就见底永远重复是历史教训）、知识/生活/美食页各自 rid 顺序翻（拉空归零绕回）、萌宠页搜索顺序翻、vod 页顺序翻到头绕回第 1 页；所有续拉条目按 src 在 `tabSeen` 去重，滚下去永远新内容；每次打开该页都随机起点。
- **m3u8 一律走 `<remote>/api/hls.m3u8?u=` 预取加速代理**（proxify 函数，2026-12-05 v2.0 起；之前是 `/api/proxy.m3u8` 纯管道）：采集站 CDN 单连接限速 30-130KB/s，串行播放必卡，但**并行能线性扩展**——chat-proxy `server/hlsPrefetch.mjs` 在 playlist 下发时就 8 路并行预取后续分片进内存（窗口=已播 n+10 片），电视按序取片直接命中缓存，实测串行等效 200+KB/s 能撑起 1080p。key/map 等小文件仍走 `/api/proxy` 直管。改服务端后要重启「工作项目助手-chat-proxy」计划任务。jszyapi 的 `vod_play_url` 常给 `/play/<id>` 播放器网页而不是媒体流，App 用 `normalizeVodSrc` 补成 `/play/<id>/index.m3u8`。B站 mp4 实测 https 直连能播，不走中转。
- **vod 源实测结论（2026-12-05，移动宽带）**：① `vod_play_url` 多源 `$$$` 并行时**要按 `vod_play_from` 对齐选名字含 m3u8 的源**（另一个常是播放器网页）；② 真 1080p 且 playlist 快的源：**虎牙 huyaapi.com**（1080p.huyall.com 直出 1920x1080）、**金鹰 jinyingzy.com**（hd.kuktxu.com，playlist 0.2s 最快）、**牛牛 niuniuzy.me** 与 **最大 zuidapi.com**（同模板站，1080p 变体 + Netflix电影/自制剧/4K电影分类，但 playlist 偶发 10s+ 会触发老电视 MediaPlayer 超时）；③ wujin 只有 720p 变体，jszy 播放页经常整条超时；④ 死掉/打不开的：lziapi、hongniu、suoni、ikun、tiankong、bfzy、wolong、bajie、360、ruyi、kuaiyun、xinlang、subok、shouqian、p1100、lezhu、haiwaikan、ukzy、heimuer、1080zyku、okzyw9、dbzy、dytt(caiji)、hhzy、uku、zpsps、kudian、ykapi、tantan、xiaohuangren、modu、qiqidys、wwzy、kczyapi。环境会变，测源脚本思路：先 `ac=list` 筛活 + 找分类，再解析 `vod_play_url` 首集拉 m3u8 看变体 + 分段计速 + ffmpeg 验分辨率。
- 进度角标 `[N%]`/`[已看完]` 存 prefs（key=src 串，pos 与 `<src>.d` 时长）。
- 在线配置 `/sdcard/tvplayer.conf`（每行一条，`#` 注释，改完 GET `/refresh` 或重启生效）：
  - **chat-proxy 基址写死在 APK**（`BUILTIN_REMOTE`，当前 `http://192.168.1.230:8787`）；`/sdcard/tvplayer.conf` 里的 `remote=http://…` **不再覆盖**（避免 SD 卡旧 `.7` 把全家源搞挂）。仅需 `remote=auto` 时可强制只走 Gist/latest 发现。后台发现成功会写入 prefs `discovered_remote` 并 OSD 提示
  - `list=<url>` 通用播放列表可多条：m3u（`#EXTINF` 名 / `group-title` 分组）或 JSON（数组或 `{items|list|data|videos:[{title|name,url|src|link|file,group|tag}]}`；相对地址按列表 URL 解析）；直接指 `/api/teaching-videos` 地址也认（id+repo 条目按 teaching-videos 规则拼）
  - `url=<地址>[|<标题>]` 单条在线片源（mp4/m3u8/随便什么直链）
  - `bili_sessdata=<SESSDATA>` B站登录态（可选）：bili api 请求带 SESSDATA cookie。对清晰度影响不大（mp4 横竖封顶 720p），真正的 1080p 靠服务端混流
- 遥控/触屏：方向键（列表导航 / 播放中左右 ±10s、上下音量；**播央视直播时上下换台、左右改音量**，见上面「直播换台」）、OK 暂停/继续、返回回列表、MENU 切列表；手机触屏点条目播放，顶部 ◀▶ 切页，播放中点按暂停/继续、左右滑 ±10s、上下滑音量、长按回列表。列表行必须显式设白字——系统 `simple_list_item_1` 在部分手机上是黑字，黑背景里会像没内容。
- 播放引擎 = MediaPlayer（实测这台电视播 http mp4 流正常，也吃 HLS；screencap 截不到视频层显示纯黑属正常，别再当黑屏 bug 修）。SurfaceView holder 必须 `setType(SURFACE_TYPE_PUSH_BUFFERS)`。
- HTTP 控制口 `:7755`：`GET /play?url=&dec=&nosurface=`（url 也认 `bili://`）、`/pause` `/resume` `/toggle` `/stop` `/seek?ms=` `/vol?pct=` `/codecs` `/status` `/list` `/refresh`（会重读 conf + 清全部页缓存）、`/tab?n=0..13`（远程切列表页，10=清剧，11=宝莱坞，12=动漫/bmddm，13=收藏/《钢铁是怎样炼成的》）、`/update`（手动触发更新检查）；`POST /upload?name=` 传文件到 /sdcard（带 OSD 进度）。
- 自动更新：启动时 + 每 6 小时拉 `https://gitee.com/feudal_1/code/releases/download/apks/apks.json` 的 `tvplayer.versionCode`，高于本机就下载 `url`/固定 `tvplay.apk` 到 `/sdcard/tvplay_update.apk`（先 `.tmp`，校验大小、包名、versionCode）。下载后先试 `pm install -r`/已存在的 `su` 静默安装；普通未 root 设备没有这个权限，会自动退回系统安装界面，仍需电视上确认一次。签名不匹配会被系统拒绝。
- 深链 `tvplay://x?url=<编码地址>` 直接开播（singleTask 也走 onNewIntent）。
- 事件日志 `/sdcard/tvplay_crash.log`（沿用初代的文件，不是只有崩溃）。
