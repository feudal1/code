# AGENTS.md

## Feudal3D F3D 工程（会话识别）

- 本仓库里用户说的 **F3D** 通常指 Feudal3D 装配工程，磁盘格式是 `C:\my_data\feudal3d_projects\*.f3d.json`，不是 SolidWorks 原生 `.f3d` 文件，也不要因为工程引用了 `.SLDPRT` 零件路径就把任务切到 SolidWorks。
- 当前最近打开的总装工程可从 `C:\my_data\feudal3d_recent.json` 确认；`feudal3d_last.json` 记录的是最后编辑的工作区/零件状态，不能单独据此判断当前总装工程。
- 本机最近打开的总装工程为 `C:\my_data\feudal3d_projects\斜动力滚筒600x1000x750.f3d.json`（以 `feudal3d_recent.json` 的最新 `openedAt` 项为准）。
- Feudal3D 装配、组件与配合数据在 `.f3d.json` 的 `components`、`parts`、`mates` 中；处理配合时先确认当前/最近工程、目标组件实例与接触面，再保存到原工程。不要把面向 SolidWorks 命令桥的 AI 工作流程套用到 Feudal3D。

## 通用「AI 工作流程」编号手册（ZCode 会话必读）

- 「AI 工作流程」列表 = `my_typescript/scripts/sw-ai/` 下以编号命名的手册（`NN-*.md`，如 `06-mate-clone.md` = 滚筒-链条配合复制）。Electron「AI 工作流程」页的「同步流程到 ZCode」按钮会把页面流程定义导出为这里的 `NN-*.md`；文件内带 `<!-- hand-maintained` 标记的是人工维护手册，导出时跳过，以文件内容为准。
- 用户说「**执行 AI 工作流程 N**」→ 读取对应编号文件，按手册逐步执行。每个 tool 节点按其「执行方式」分发：SolidWorks 用命令桥 action；Blender 用节点指定的 HTTP 服务；Python / Unreal Engine / 系统命令按指定工作目录和参数执行；Agent 工具用当前会话对应工具。未标注执行方式的旧节点按 SolidWorks 处理。「AI 核对」节点由你自己看图裁决，不需要外部确认。页面只定义、展示和导出流程，执行仍在会话中进行。
- Sifu 流程的操作细则见 `my_python/ptools/blender_skill/SIFU_WORKFLOW.md`。用户说「做这个 mod」并给 PMX 目录或 **PSKX**（游戏抽取网格，顶替 PMX 生态位，走 `pskx_migrate.py`）时，按该手册跑完 Blender 迁移、看预览、再 `ue finish-sifu-mod` 导入 Cook 打包，不要停在 FBX。执行编号以页面或同步后的手册为准（新增种子遇到本地编号冲突会分配空闲号），不要固定假设是 7。Python 入口传 `--workflow-num N`，自动将阶段结果和预览图路径记入共享调用日志。
- **SolidWorks tool 步骤执行入口**（仅用于 SolidWorks 节点；前提：Windows，SolidWorks 已打开且 `csharp_sw/sw_plugin` 插件已加载，命名管道 `my_c_sw_command_bridge_v1` 可用）：

  ```bash
  cd my_typescript && npx tsx --input-type=module -e "import {pipeRequest} from './scripts/sw-ai/pipeBridge.js'; console.log(JSON.stringify(await pipeRequest({action:'list_assembly_mates', latestInserted:true}), null, 2))"
  ```

  把 `{action:...}` 换成手册里的 action 与参数即可。桥接协议、全部可用 action 与参数详见 `my_typescript/scripts/sw-ai/swBridgeSkill.md`。
- **执行必须打调用日志**（Electron「AI 工作流程」页·调用日志面板会回显，含图片）：`pipeRequest` 每次调用自动落盘 `E:\my_data\ai_workflow_runs\calls.jsonl`（`scripts/sw-ai/runLog.ts`；响应截图/预览图自动存到同目录 `images/`，日志只记路径）。执行编号工作流程时，pipeRequest 参数里带 `_wf` 标注归属流程与步骤：`{_wf: {num:6, step:"st-visualize", note:"用户指令摘录", images:["可选·额外入档图片路径，如四宫格对照 PNG"]}}`（`_wf` 只进日志，插件收不到）。流程开始 / AI 核对结论 / 结束摘要用事件打点：

  ```bash
  cd my_typescript && npx tsx --input-type=module -e "import {logWorkflowEvent} from './scripts/sw-ai/runLog.js'; logWorkflowEvent({event:'ai', num:6, step:'st-judge', pass:true, note:'核对结论理由'})"
  ```
- 配合面/拟用面预览历史存在 `E:\my_data\mate_face_visuals\`，GLB 可用 `npx electron scripts/render-mate-face-visual.mjs` 离屏渲染成 PNG 对照图（用法见 `06-mate-clone.md` 第三步）。

## AI 记忆库（ZCode 会话必读）

- AI 记忆库 = `<my_data>/ai_memory/memories.jsonl`（本机 `C:\my_data\ai_memory\memories.jsonl`），一行一条 JSON：`{"id","ts","source":"ai"|"user","title","content","tags":[]}`。Electron「AI 记忆库」页负责查看、搜索、增删改，定时自动刷新。
- 用户说「记住…」或会话里出现值得跨会话长期记住的事实（用户偏好、环境约定、踩坑结论等）时，主动加一条：

  ```bash
  cd my_typescript && npx tsx scripts/ai-memory.ts add "一句话标题" "详细内容" --tags 关键词1,关键词2
  ```

- 回忆/检索：`npx tsx scripts/ai-memory.ts find 关键词`（`list` 全量，`delete <id>` 删除），也可以直接读 `memories.jsonl`。
- 应用内「AI 对话」已接入：聊天 system 会自动带上与当前话题相关的记忆节选，助手有 `memory_add`（用户说「记住…」时调用）和 `memory_find`（查历史记忆）两个工具，与上面是同一份记忆文件。「AI 聊天」（GLM/Cursor 后端）经 AGENTS.md 知晓本库。

## 生化危机 4 重制版角色 mod（ZCode 会话必读）

- 用户说的 **生化危机 4 / RE4R / 奥黛塔 mod** = 用 MMD PMX 替换里昂。操作细则、路径、材质合同和已经踩过的坑见仓库根 **`RE4R_MOD_GUIDE.md`**。制作脚本在 **`my_python/ptools/re4r_mod/`**（入口 `build_retarget.py`）。动手前先读指南，改脚本改仓库这份，不要改 `C:\modemake` 运行目录里的旧副本。不要重写 mdf，不要把网格骨架再缩一次。

## 怪猎世界角色 mod（ZCode 会话必读）

- 用户说的 **怪猎世界 / MHW / 代理人 mod** = 用 MMD PMX 做怪猎世界角色外观。操作细则、路径、绑法和已经踩过的坑见仓库根 **`MHW_MOD_GUIDE.md`**。动手前先读指南。制作脚本在 **`my_python/ptools/mhw_mod/`**（入口 `write_back.py`）。改脚本改仓库这份，不要改 `C:\modemake` 里的旧副本。当前做少女前线代理人原皮，风堇先停。工作目录 `C:\modemake\mhw_agent\run_20261007`。不要解包整个 `chunk`。不要拉长腿骨，不要逆蒙皮手臂，不要把铠甲空壳只缩到原点。
- 现成可用换装包：`C:\baidunetdiskdownload\[MHWI] 洛茜（四合一）`。游戏读 `nativePC` 松散文件。它替换希里 `pl119_0000`、克莱尔部 `pl131_0000`、樱 `pl070_0000`、狱狼龙贝塔 `pl107_0110`，另有必装贴图 `nativePC/pl/Dimcirui`。不替换开局皮甲。

## PA_Agent 行情 AI 分析（E:\别人的code\PA_Agent，ZCode 会话必读）

- 用户说的 **PA_Agent** = 部署在 `E:\别人的code\PA_Agent` 的第三方价格行为 AI K 线分析工具（PyQt6 窗口），完整踩坑结论与补丁清单见仓库根 **`PA_AGENT_DEPLOY.md`**，处理 PA_Agent 的问题先读它。
- 启停走页面或 `curl -X POST http://127.0.0.1:8787/api/pa-agent/start|stop`（chat-proxy 常驻 8787）；进程正常形态是 2 个 python.exe；应用日志只有 WARNING+，「没报错=正常」。
- 本机**没有装 MetaTrader 5**（官方/券商下载站国内全被墙），数据源用国内源：当前 `eastmoney`+`000157`+`1h`（AkShare 源走 Baostock 兜底也验证可用）。别建议装 MT5，除非用户主动要外盘。
- 部署目录含中文 + 上游代码三个坑，已由 `.venv` 的 `sitecustomize.py` 本地补丁统一修（CA 路径、requests UA、socket 30s 超时、Baostock 兜底开关），另改了 `pa_agent/data/factory.py` 露出下拉框的 AkShare/东方财富——更新 PA_Agent 前先看笔记里的改动清单。
- AI 走 `rabbitapi.online` 网关 grok-4.7：该网关不流式推思考内容，分析「思考 0 字」数分钟属正常，别当故障修。

## 监督代理（ZCode 会话必读）

- 工作助手的「监督代理」页（菜单 → 监控）：按钮启动、**默认不启动**，启动后本机每 10 分钟全屏截图交给 AI 分析「用户在干嘛」；重启 chat-proxy 后自动回到未启动。实现细节看 `my_typescript/server/supervisorAgentControl.mjs`。
- 模型**强制 grok-4.7 @ rab**（2026-09-30 用户拍板，不要再换回 4.6 或其他网关）。

## 日程表（ZCode 会话必读）

- Electron「日程表」页读取 `<my_data>/daily_schedule/YYYY-MM-DD.json`（本机 `C:\my_data\daily_schedule\`），一天一个文件，页面 15 秒自动重读。用户说「**生成今天日程表**」→ 按当天日期整体写入该 JSON，`generatedBy` 写 `"zcode"`，页面会自动刷出来。
- 文件格式：`{"date","summary","generatedBy","generatedAt","items":[{"start":"HH:MM","end":"HH:MM","title","category":"study|exercise|life|fun|other","note","done":false}]}`，可参考 `my_typescript/src/dailyScheduleModel.ts` 的 `defaultSchedule()` 与 `C:\my_data\daily_schedule\` 里已有文件。不要动 `done`（用户勾选的完成状态）；改动已有日程时保留用户勾选。
- 页面双通道读写同一份文件：Electron 端直读磁盘；**浏览器 web 版走 chat-proxy(8787) 的 `/api/daily-schedule`**（GET `?date=YYYY-MM-DD` / PUT `{schedule}`，存储在 `server/dailyScheduleStore.mjs`，目录候选 C 盘→E 盘）。应用现在以 web 版为主，别只按 Electron 路径考虑页面数据。
- 默认作息模板：上午线性代数 + 概率论、下午机器学习 + 散步一小时、晚上看动漫 + 约会大作战 galgame。用户日常偏好：喜欢日漫（尤其后宫/恋爱喜剧/galgame 改编）和约会大作战 galgame，推荐动漫时按这个口味来；日程表页内置了推荐清单可直接引用。

## 应用启动（ZCode 会话必读）

- **架构现状：页面主体是 web 版（浏览器 `http://localhost:5173`）；桌面任务栏 = `csharp_taskbar/TaskbarHost.exe`（C# WinForms + WebView2 宿主，已完全替代 Electron，Electron 不再参与运行）。**
- 用户说「启动一下 / 打开应用」→ 桌面「工作项目助手」快捷方式（`my_typescript\start-dev.bat`）：启动 TaskbarHost.exe + `npm run dev:web+sw`（API 8787 + Vite 5173，无 Electron）。TaskbarHost 加载 5173 失败会每 3 秒重试，先后顺序无所谓。
- **外网访问 / 内网穿透**：用户要公网能打开页面时，用 `cd my_typescript && npm run dev:tunnel`（API + Vite + Cloudflare quick tunnel 三合一），或 `start-dev.bat tunnel`。不要只起本地 `dev:web+sw` 却不给公网地址。穿透对准 Vite **5173**（Vite 已把 `/api` 代理到 8787）。公网 URL 会出现在终端醒目一行，并写入 `my_typescript/.tunnel-url`（已 gitignore）；把该 trycloudflare 地址发给用户即可。单独开穿透：`npm run tunnel`（端口默认 5173，可用 `TUNNEL_PORT` 或参数覆写）。需要本机已装 `cloudflared`（Windows 可把 `cloudflared.exe` 放在 `my_typescript/`）。
- **手机安装页面为独立 App（PWA）**：每个页面一个稳定入口，scope 互不重叠、各自独立安装：Feudal3D = `https://feudal.ifree.page/app/`，E-Hentai = `https://feudal.ifree.page/eh/`（Edge「添加到手机」/ Chrome「安装应用」）。外壳全屏 iframe 嵌当前穿透的 `/?initialTab=<tab>`，穿透换地址不用重装。加新页面：在 `my_typescript/infinityfree_pwa/pages.json` 加一条（dir/name/tabPath/颜色）→ `python3 scripts/gen-pwa-icons.py infinityfree_pwa/<dir> <文字> "#色" cube|book` 生成图标 → `node scripts/build-ifree-pwa.mjs` → `node scripts/deploy-ifree-pwa.mjs <dir>`（需 `IFREE_FTP_USER/PASS`）。已发布的 dir 不要改名（= manifest id，改了等于另一个 App）。共享外壳在 `infinityfree_pwa/_pwa/shell.inc.php`。穿透源本身也带 `public/manifest.webmanifest` + `public/sw.js`（SW 只在公网 HTTPS、非 iframe 时注册，不拦截 /api 和 HMR）。
- **TaskbarHost 构建/结构**：`cd csharp_taskbar && node build.mjs`（Roslyn csc + WebView2 net462 DLL，自动下载到 tools/，无需 dotnet SDK/管理员）；源码 `src/*.cs`；原生能力（隐藏原生任务栏/工作区、窗口切换、音量、电量、托盘图标）复用 `helpers/*.ps1`（从 `electron/main.ts` 内嵌脚本提取，`node extract-helpers.mjs` 重新生成）；页面 side 通过注入的 `window.electronAPI` shim 兼容，Electron 任务栏页代码零改动。
- **迁移缺口**：虚拟触摸板（sendVirtualTouchpad 等）未迁移，按钮会提示「还没迁移」；开机自启仍走原 boot-start 机制未改。
- **推送/关机约定**：任务栏没有推送按钮（2026-09-30 应用户要求移除），关机不做任何 git 操作——旧「ShutdownGitPrompt」关机推送弹窗及其开机自启也已删除，别再往关机链路加 push。**ZCode 会话完成工作后自己 git add/commit/push**（fetch + rebase --autostash 再 push，别 force）。`/api/git-push` 端点保留（web 应用头部的推送按钮还在用），实现在 `server/chat-proxy.mjs` 的 `runGitCommitAndPushNow`。任务栏快捷方式图标支持右键移除（删 `Quick Launch\User Pinned\TaskBar` 里的 .lnk，Bridge 侧限制目录）。
- `my_typescript/run-electron.bat` 打包版已弃用，不要运行（它会覆盖桌面快捷方式），改渲染端代码也不必 `build:web`。

## 改完验收 → 自动 git push（ZCode 会话必读）

- **AI 可以自行验收**：按需求自测/核对改动是否达标（读 diff、走关键路径推理、跑能跑的检查）。不必死等用户口头「OK」才推。
- **推送多多益善**：功能做完且自验通过，**或**用户说 OK / 可用 / 验收通过 → **立刻主动 git push**。宁可多推，不要攒着等用户想起来喊「push」。不要等用户再喊「git push」。
- 推送方式优先（仓库根 `/` 即 git 根，远程 Gitee）：
  1. `git add` 相关改动（不要带无关垃圾：`__pycache__`、`*.pyc`、日志、本地密钥等，除非用户要求全量推）
  2. `git commit`（有意义的中文或简短英文 message）
  3. 若远端超前：`git pull --rebase`（或 `pull --rebase --autostash`）
  4. `git push origin master`（或当前分支）
- 也可 POST `http://127.0.0.1:8787/api/git-push`（与任务栏「推送」同一实现）；若 chat-proxy 未起则用本地 git。
- **不要 force-push**。
- 推完后把 commit hash / 分支告诉用户一句即可。
