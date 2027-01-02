# AGENTS.md（code 主仓库 → 子模块聚合）

本仓库是主仓库，项目仓库以 **git submodule** 挂在根目录下。内容已全量拆分（2026-10-11），新东西放对应子仓库。

**一次性拉全部**（其他电脑）：

```bash
git clone --recurse-submodules https://gitee.com/feudal_1/code.git
# 已克隆的补拉子模块：git submodule update --init --recursive
# 子模块统一拉到各仓库 master 最新：git submodule update --remote
```

| 仓库 | 路径 | 内容 |
|------|------|------|
| **ts-assistant** | `E:\code\code\ts-assistant` | TS 工作助手：chat-proxy 8787 + Vite 5173 web 应用、AI 工作流程、AI 记忆库、日程表、监督代理。`ai-tools/` = 记忆代码库（/duihua 对话原文 `memory/*.ts` + 命令正本）。Feudal3D / FeudalWorld 页签再导出同级 feudal3d / feudalworld |
| **devin-dashboard** | `E:\code\devin-dashboard` | Devin 会话总览页（独立仓库）：零依赖 Node `server.mjs` + vanilla web，8817 端口只读 `%APPDATA%\devin\cli\sessions.db`、session_locks 和云端 ACP 会话列表，显示本地+云端全部 Devin 会话、工作中/等待/中断/结束状态与本地主链消息（云端可跳网页）；`npm run check` 自验 |
| **opencode-dashboard** | `E:\code\opencode-dashboard` | OpenCode 会话总览页（独立仓库）：`@opencode/sdk` 2.5.1 进程内托管 OpenCode（8819），新建/续聊/回看会话，按已完成回复显示 tok/s、首字延迟、tokens 与成本；旧 1.x 会话只读回看。ts-assistant 常用「OpenCode」经 `/opencode-dashboard-proxy/` 反代并自动拉起；`npm run check` 自验 |
| **cursor-dashboard** | `E:\code\cursor-dashboard` | Cursor Agent 会话总览页（独立仓库）：`@cursor/sdk` 读取 `.cursor/projects` 的 agent-transcripts（8818），列本地会话与配额，新建/续聊/恢复会话并回看聊天记录；vanilla web + KaTeX 渲染，`npm run check` 自验 |
| **workbuddy-dashboard** | `E:\code\workbuddy-dashboard` | WorkBuddy 控制台（独立仓库，**私有**）：参考 dsh 页面风格（8820），零依赖 Node 服务自动拉起 WorkBuddy 自带 codebuddy CLI 网关（`--serve`，默认 18890 起，ACP over HTTP/SSE）新建/续聊/流式输出/停止/切模型与权限模式，并实时只读回看 `~/.workbuddy/projects` 的桌面端会话；需 codebuddy CLI 登录后才能控制（未登录显示引导横幅，桌面端回看始终可用）；`npm run check` 自验 |
| **feudal3d** | `E:\code\feudal3d` | Feudal3D 建模。单独 `npm run dev`：页面 5183 + 接口 8794，不依赖 ts-assistant。装配页带外部摆位钩子（`window.__feudal3dAssembly.setTransforms` 等，mech_course_3d 渲染器靠它逐帧驱动）和电机仿真实时碰撞提示（撞上退回并暂停） |
| **se-feudal3d** | `E:\code\se-feudal3d` | Feudal3D → Space Engineers 模组桥（当前**私有**）：读 feudal3d 最近 `.f3d.json` 装配快照，无头 Chromium 取场景几何 → Blender FBX → SE 自带 MwmBuilder 出 MWM，生成 SE 本地模组静态方块（SubtypeId/SBC/材质）。`npm test` / `npm run selftest`；已验证 carousel、quadruped-wheels（含 `--max-tris` 减面） |
| **feudalworld** | `E:\code\feudalworld` | FeudalWorld 河湾小镇 + Endfield 页角色/载具/世界代码（`src/endfield`、`src/feudalworld`、`src/EndfieldPage.tsx`）。ts-assistant 里同名文件只是再导出；服务端 `/api/endfield/*`、`/api/feudalworld-*` 接口仍在 ts-assistant `server/`。独立试玩 `npm run dev`（5193，不依赖工作助手）/ `npm run build` 出静态包；自验 `npm test` |
| **quadruped-stairs** | `E:\code\quadruped-stairs` | 四足蜘蛛机器人爬楼梯专用研究仓库：MuJoCo 楼梯环境、地形步态、步态+形态 CEM 搜索、实物四足/理想化四足续训脚本与种子；CAD 正本仍在 feudal3d，`sim/runs` 与视频不进库；自验 `python -m unittest discover -s sim -p test_stair_models.py -v` |
| **cad-sw-plugin** | `E:\code\cad-sw-plugin` | SolidWorks 命令桥插件 + SW API 参考脚本 |
| **cad-acad-plugin** | `E:\code\cad-acad-plugin` | AutoCAD C# 插件（原 csharp_cad）+ Interop 依赖库 |
| **python-tools** | `E:\code\python-tools` | Python 命令桥（ptools）、game_buddy 陪玩、TTS/字幕、GPT-SoVITS（vendor）、PA_Agent 部署笔记 |
| **mod-making** | `E:\code\mod-making` | 游戏角色 mod 制作（re4r/mhw/endfield/blender/ue + 指南 + UE 打包配套） |
| **skyrim-ai** | `E:\code\skyrim-ai` | 老滚5 AI 随从：Mantella + 自家 LLM 网关 + GPT-SoVITS 津风语音桥（8792）+ 完整指南，引擎依赖 python-tools |
| **game-buddy** | `E:\code\game-buddy` | 游戏陪玩字幕应用（L4D2/MHW），热键直连 ZCode 会话或走 chat-proxy 朗读；开机启动由本仓库独立计划任务可选注册，不随 ts-assistant 强制启动。另挂 FiveM AI 陪玩人物口 `app/aiped.py`（8809） |
| **game-dev** | `E:\code\game-dev` | 游戏二次开发正本：GTA5 传承版剧情模式 ScriptHookV AI 同伴（gta5-story）、Sifu UE4SS Lua mod AI 同伴（sifu）、FiveM 资源（fivem）及排错经验（docs）；复用 game-buddy 8809 大脑 |
| **fivem-ai-ped** | `E:\code\fivem-ai-ped` | FiveM AI 陪玩人物「身体」：纯客户端 Lua 资源（自动生成/跟随/头顶说话/F9 说话框），对话字幕语音全走 game-buddy 8809 口 |
| **taskbar-host** | `E:\code\taskbar-host` | 桌面任务栏宿主（csharp_taskbar）。2026-11-02 起随工作助手开机拉起（ts-assistant `start-on-boot.ps1`），条上显示 game-buddy「AI看摄像头」倒计时；exe 要先 `node build.mjs` |
| **kira-plugins** | `E:\code\kira-plugins` | KiraAI 插件集（webchat/kara/zcode/shy/restart/feudal_kira）+ QQBOT 桥 |
| **hina-story** | `E:\code\hina-story` | 日奈剧情工坊 web 应用 |
| **rl-aircraft** | `E:\code\rl-aircraft` | 强化学习飞行器：四旋翼定点悬停环境（集体推力 + 机体角速度） |
| **feudalworld-assets** | `E:\code\feudalworld-assets` | FeudalWorld 私有资源库：角色/动作/武器/场景原文件压缩分包（≤40MiB/包，SHA-256 见 manifest.json），配 feudalworld 仓库的 `scripts/feudalworld-assets.py` 使用 |
| **video-editing** | `E:\code\video-editing` | 视频素材分析与精华剪辑工具（OCR 字幕/转写/渲染），原片、缓存、导出视频存仓库外，媒体不进库 |
| **phil_video_build** | `E:\code\phil_video_build` | 天津风讲题：数学精讲视频管线（`script.json` 日语旁白 + 中文字幕 + 印刷体板书 → `tts_batch.py` GPT-SoVITS 逐句 wav → `make_clear.py` 出片），媒体不进库。样板课 `green/` 格林公式，新课复制样板目录改稿；入口指南 `MATH_VIDEO.md` |
| **mech_video_build** | `E:\code\mech_video_build` | 机械原理讲解视频：phil_video_build fork + 逐帧机构动画扩展（板书 `anim` 字段 → 12fps 参数化运动学帧序列与静帧混排编码），样板课 `fourbar/`（四杆机构与曲柄滑块，成片约 6 分半）；入口 `MECH_VIDEO.md`，选题路线图 `research/MECH_TOPICS.md`，媒体不进库 |
| **mech_course_3d** | `E:\code\mech_course_3d` | 机械原理 3D 演示课（当前**私有**）：机构全部用 Feudal3D 参数化建模（`models/*.f3d.json`，应用里能直接打开），无头 Chromium 驱动真实 Feudal3D 页面逐帧渲染，日语旁白 + 中文字幕。`kit/` = 建模 + 运动学 + 渲染器 + 全程干涉扫描（`npm run check`），`course/` = 讲稿时间轴 / 标注 / 验收；第一讲 `lessons/01_linkage_3d/`（四杆与曲柄滑块，约 8 分半）；入口 `AGENTS.md`，媒体不进库 |
| **feudalkancolle** | \E:\code\feudalkancolle\ | 舰C配队知识库+手机捕获端：全舰船/装备数据（kcdata）、海域带路（舰娘百科 wikitext）、掉落统计（kanlog.info），Devin 直接答配队/制空/桶耗题；配对捕获服务器 8812 + 安卓 APK（内置 HTTP 代理抓 kcsapi） |
| **stock-sim-qqbot** | `E:\code\stock-sim-qqbot` | A 股 30 分钟纸面模拟 + 官方 QQ C2C 每日买卖播报（**私有，不开源**）；策略 S12 + 近两个月超大单+大单净流入筛选；回测脚本与扩样报告在 `research/` |
| **qqbot-android** | `E:\code\qqbot-android` | 手机常驻 QQ 单聊机器人（**私有，不开源**）：零依赖 Java APK 直连 QQ 官方网关 + 模型供应商回退（opencode-go → wawazz → 找财猫），电脑不在线也能聊；聊天记录同步 InfinityFree `https://feudal.ifree.page/qqbot/`，电脑端网页或 `python -m qqbot_bridge history` 同看；APK 发私有仓 `apks` 发行版 |
| **private-data** | `E:\code\private-data` | 私人数据仓库（**私有，不开源**） |
| **ai-memory** | `E:\code\ai-memory` | AI 记忆库（**私有，不开源**）：`memories.jsonl` + 图片目录；`E:\my_data\ai_memory` 是指向它的 junction，工作助手记忆库/chat-proxy/QQ 群桥共用；`sync.ps1` 定时提交推送 |
| **tv-player** | `E:\code\tv-player` | 海尔老电视（Android 5.1）极简遥控器播放器 `com.devin.tvplayer`：本地 /sdcard 视频 + 在线视频（拉 chat-proxy `/api/math-videos`，电脑出新片电视上直接能看）；HTTP 控制口 7755；无依赖单 Java 文件，`build.ps1` 一键出包 |
| **tools/biliup** | `E:\code\tools\biliup` | B站投稿链路（bilitool 分块上传 + web add/v3 投稿，登录态 `feudal_`）。**普通视频传 B 站走这里**，不要放进 math-videos 库；用法见该目录 `README.md`。**现阶段（粉丝未到 1000，关注自动回复尚不可用）每个新投稿视频的简介/文案末尾仍必须加 `QQ群：767062338`**（2026-12-21 规则，2026-12-23 用户确认继续执行：B站关注自动回复要 1000 粉丝才能开，当前账号约 161 粉未达标）；等粉丝破千并启用关注自动回复后，再把群号只放 B 站「关注自动回复」（自动回复里的「被关注回复」文案 `QQ群：767062338`）、视频简介不再带群号 |

- 各仓库历史经 git-filter-repo 保留，均含拆库 README 与各自 AGENTS.md（会话先读对应仓库的）。
- 远程均在 Gitee `feudal_1` 名下同名仓库；另有 GitHub `feudal1` 同名镜像（2026-12-17 起），用 `E:\code\tools\github-mirror\sync-github.ps1` 同步、`verify-github.ps1` 校验，可见性与 Gitee 一致，下面这些私有例外保持私有。
- **公开性例外：`as`、`solidgai`（2026-11-04 用户明确指定）、`stock-sim-qqbot`（2026-11-06，用户明确指定不开源）、`qqbot-android`（2026-12-13，APK 内含 QQ/模型凭据）、`private-data`（2026-11-10 用户明确指定为私人数据闭源仓库）以及 `ai-memory`（2026-12-19 用户指定为 AI 记忆私有仓库）必须保持私有，不得开源或公开。以后即使用户笼统说“仓库都开源”，也要保留这些例外，除非用户明确点名撤销限制。**
- 处理任务前先切到对应仓库；不要再引用 `E:\code\code\...` 旧路径。
- **别人的/第三方项目**下载到 `E:\别人的code\<项目名>`（如 `E:\别人的code\PA_Agent`），不进本仓库、不挂 submodule。需要用外部项目时统一放那里。
- Gitee API 令牌（建库/改仓库设置用）存本机 `E:\code\gitee_token.txt`（已 gitignore，**别提交、别外传**；文件第二行是 32 位 token）；用法：`POST https://gitee.com/api/v5/user/repos`，body 带 `access_token`。
- **安卓 APK 发布**：`node scripts/publish-apks-gitee.mjs`（可加 `feudal3d`/`kaoyan`/`story`/`tvplayer`/`gamebuddy`/`pet`/`kancolle` 参数只发一个）。feudal3d + 考研 + 剧情对话 + 电视播放器 + 陪玩桌宠 release 包挂本仓库 `apks` 发行版（同名附件自动覆盖），直链 `https://gitee.com/feudal_1/code/releases/download/apks/feudal3d.apk` / `kaoyan.apk` / `story.apk` / `tvplay.apk` / `pet.apk` / **`kancolle.apk`（仅公开发布版，须先 `feudalkancolle/android/build.ps1 -Public`**），下载页 `releases/latest`。每次发版同步更新 `apks.json` 版本清单附件（App 启动自检拿它比 versionCode）。InfinityFree `htdocs/apk/` 上传已弃用；各仓库另有 `npm run apk:publish` 快捷命令。**含凭据/内置 VPN 订阅的 APK 不发 code 公开发行版**：qqbot-android → 私有仓 `qqbot-android`；feudalkancolle VPN 包 → `node E:\code\feudalkancolle\scripts\publish-apk-vpn.mjs`（`private-data` 私有发行版 + 本机 `private-data/apks/`）。

## QQ 群消息链路（常设规则与自检，2026-12-23）

- 群消息收发在 `python-tools/qqbot_bridge`（`group.py`/`bot.py`/`health.py`）；规则正本和排错说明见 `kira-plugins/QQBOT_BRIDGE.md`，AI 侧行为见 `game-buddy/AGENTS.md` 顶部「QQ 群消息链路常设自检」条。
- **触发与上下文规则**：群里任何人说话都收；群主本人、@机器人、@群主这类点名消息立即回（不等安静窗口）；普通群友闲聊安静 **60 秒**攒批后合并回一条（`QQBOT_BATCH_QUIET` 可调，`QQBOT_BATCH_DIRECT_NOW=0` 可关点名直达）；群聊 prompt 带群成员画像 + 最近群聊 + 本批消息，群聊不读写共享滚动历史（`use_history=False`）；陪玩派后台任务时中途不回，完成后经 `game-buddy` → `http://127.0.0.1:8795/push` 回传；回复走 QQ 被动回复，同 msg_id 最多 5 段。
- **常设自检/监控**：qqbot_bridge 进程每 60 秒自检并落盘 `E:\my_data\qqbot_group\health.json`，本地回传口提供 `GET http://127.0.0.1:8795/health`（同 `/status`，含 `rules`/最近收发/连续失败/等待回传/攒批积压/warnings）；点名超过 3 分钟未回、普通群消息超过安静窗口+3 分钟未回、连续发送失败、回传口未起、后台任务 45 分钟未回传、攒批超时都会写 WARNING 日志。CLI `cd E:\code\python-tools; .venv\Scripts\python.exe -m qqbot_bridge selfcheck`（ok/warn/error 退出码 0/2/1），`doctor` 也会打印规则与健康口。`ts-assistant/keep-chat-proxy.ps1` 的 8 秒巡检会补起 QQ 机器人任务并读 `/health` 把异常写 `%TEMP%\chat-proxy-watchdog.log`；工作助手「服务监控」页（devin-dashboard）新增 `qqbot-bridge` 服务项显示任务/进程/8795/链路自检。改完 `qqbot_bridge` 重启计划任务「QQ机器人-开机启动」生效。

## 设计用到外购件：先上淘宝找实物（2026-12-23，用户要求）

- **规则**：做任何设计任务（机械/结构/机器人/模型/装置等）时，只要用到外购件（电机、舵机、轴承、传感器、丝杠、联轴器、铝型材、电池、控制板、支架、轮子、打印件以外的成品/标准件等），**设计定稿前必须先去淘宝搜索实物**，按候选逐项核对实际能买到的型号后再设计，不能只凭旧尺寸包络或印象画图。
- **必须先确认并记录的信息**：商品链接/店铺、品牌 + 准确型号、外形尺寸（长×宽×高、外径、轴径、孔距、安装孔位）、关键规格参数（电压/电流/扭矩/转速/行程/导程/精度/重量/材质/接口等）、实物尺寸图或照片来源、可选款/档位及含税运价格（按需记数量）、下单前仍需复核的事项。结果写进对应项目/设计文档或 BOM/采购记录（如 `feudal3d` 的 `scripts/*-procurement.md/json`、`examples/*/README.md`、`SOLAR.md`、`feudal3d-quadruped-build-notes.md` 等），并注明核对日期和来源链接。
- **设计依据**：模型/装配中的外购件包络、安装孔位、避让空间和配合尺寸必须以淘宝实物页/卖家尺寸图核对后的数据为准；尚未核对的只能标为占位假设，并在设计记录或模型 `warnings` 中写明「未按实物核对，下单前须复核」，不能当成已确认尺寸。
- **适用范围**：所有仓库、所有后续会话和子代理的设计任务（包括改型、加装配件、选型、BOM、采购清单）；历史模型若外购件尺寸未经实物核对，在下次修改或采购前先补查并更正。改动后同步更新对应模型生成脚本、BOM 和说明文档。

## PA_Agent 行情 AI 分析（E:\别人的code\PA_Agent）

- 用户说的 **PA_Agent** = 部署在 `E:\别人的code\PA_Agent` 的第三方价格行为 AI K 线分析工具（PyQt6 窗口）。踩坑结论与补丁清单已迁至 **python-tools** 仓库 `PA_AGENT_DEPLOY.md`，处理 PA_Agent 的问题先读它。
- 进程正常形态是 2 个 python.exe；应用日志只有 WARNING+，「没报错=正常」。
- 本机**没有装 MetaTrader 5**，数据源用国内源（当前 `eastmoney`+`000157`+`1h`，AkShare 走 Baostock 兜底）。别建议装 MT5。
- AI 走 `rabbitapi.online` 网关 grok-4.7：不流式推思考内容，「思考 0 字」数分钟属正常，别当故障修。

## 磁盘：录像和安装包不要放 E 盘

E 盘是代码盘，空闲要留给仓库。2026-12-07 清过一次：六足仿真 `runs` 里约 50 GB 的 mp4、`E:\tools\uup_pkg`（Windows 安装包）、`E:\part2.bin`、`E:\CAD2010(64bit).exe`。

- 仿真过程录像、搜索试拍、临时成片写到 `H:\video\<项目>\`。H 盘不在就写 `G:\video\<项目>\`。不要写到 `E:\`，也不要堆在仓库的 `runs\` 里。
- 策略 JSON、种子、日志可以留在仓库 `runs\`（体积小，续训要用）。mp4 不要留。
- 出片时同一目录的 mp4 合计超过 **8 GB**，按修改时间删最旧的，删到低于 8 GB。正在写的那条和 JSON 不动。`feudal3d-summit\simulation\hexapod\video_sink.py` 和 `quadruped-stairs\sim\video_sink.py` 的 `place_video()` 已经这么做；新的出片入口要走它，不要自己把 mp4 写到 E 盘。
- 讲课正片（`phil_video_build`、`mech_video_build`、`mech_course_3d` 的成片）是成品，不进这 8 GB 自动清理。媒体本来就不进 git，成品同样放 `H:\video\`，不要留在 E 盘课目录里。
- Windows 安装包、UUP、ISO、`part*.bin` 这类一次性大文件下到 `H:\Downloads-archive` 或用完即删，不要留在 `E:\` 根目录或 `E:\tools`。

## 改完验收 → 自动 git push

- 功能做完且自验通过，或用户说 OK / 可用 / 验收通过 → **立刻主动 git push**，不要攒着。
- `git add` 相关改动（不带 `__pycache__`、`*.pyc`、日志、密钥）→ `git commit` → 远端超前先 `git pull --rebase --autostash` → `git push`。**不要 force-push**。推完把 commit hash 告诉用户一句。
