# AGENTS.md（code 杂项仓库）

本仓库已拆分（2026-10-10），现在是杂项仓库。多仓库布局：

| 仓库 | 路径 | 内容 |
|------|------|------|
| **ts-assistant** | `E:\code\ts-assistant` | TS 工作助手（原 `my_typescript`）：chat-proxy 8787 + Vite 5173 web 应用、AI 工作流程、AI 记忆库、日程表、监督代理、Feudal3D 页面等，含自己的 AGENTS.md |
| **cad-sw-plugin** | `E:\code\cad-sw-plugin` | SolidWorks 命令桥插件（原 `csharp_sw`） |
| **mod-making** | `E:\code\mod-making` | 游戏角色 mod 制作（原 `my_python/ptools` 下 re4r/mhw/endfield/blender/ue + 两份指南），保留 `ptools/` 包结构 |
| **code**（本仓库） | `E:\code\code` | 其余：my_python 命令桥（CAD/LLM/PDF）、Engine、hina-story、csharp_taskbar（任务栏宿主，已不随工作助手自动启动）、reference 等 |

处理工作助手、SW 插件、mod 制作任务时，先切到对应仓库工作并读它的 AGENTS.md；
不要再用 `E:\code\code\my_typescript` 等旧路径引用这些内容。各新仓库历史经 git-filter-repo 保留，
均含拆库说明 README。

桌面「工作项目助手」快捷方式已指向 `E:\code\ts-assistant\start-dev.bat`（启动 API + Vite 后自动开默认浏览器，
不再启动 TaskbarHost）。SW 命令页面、PA Agent / KiraAI 页面模块已随拆分下线。

## PA_Agent 行情 AI 分析（E:\别人的code\PA_Agent）

- 用户说的 **PA_Agent** = 部署在 `E:\别人的code\PA_Agent` 的第三方价格行为 AI K 线分析工具（PyQt6 窗口），完整踩坑结论与补丁清单见仓库根 **`PA_AGENT_DEPLOY.md`**，处理 PA_Agent 的问题先读它。
- 工作助手里的 PA Agent 启停页面已随拆分下线（chat-proxy 的 `/api/pa-agent/*` 路由一并移除）；启停参考部署笔记在部署目录执行。进程正常形态是 2 个 python.exe；应用日志只有 WARNING+，「没报错=正常」。
- 本机**没有装 MetaTrader 5**（官方/券商下载站国内全被墙），数据源用国内源：当前 `eastmoney`+`000157`+`1h`（AkShare 源走 Baostock 兜底也验证可用）。别建议装 MT5，除非用户主动要外盘。
- 部署目录含中文 + 上游代码三个坑，已由 `.venv` 的 `sitecustomize.py` 本地补丁统一修（CA 路径、requests UA、socket 30s 超时、Baostock 兜底开关），另改了 `pa_agent/data/factory.py` 露出下拉框的 AkShare/东方财富——更新 PA_Agent 前先看笔记里的改动清单。
- AI 走 `rabbitapi.online` 网关 grok-4.7：该网关不流式推思考内容，分析「思考 0 字」数分钟属正常，别当故障修。

## 改完验收 → 自动 git push（ZCode 会话必读）

- **AI 可以自行验收**：按需求自测/核对改动是否达标（读 diff、走关键路径推理、跑能跑的检查）。不必死等用户口头「OK」才推。
- **推送多多益善**：功能做完且自验通过，**或**用户说 OK / 可用 / 验收通过 → **立刻主动 git push**。宁可多推，不要攒着等用户想起来喊「push」。不要等用户再喊「git push」。
- 推送方式（远程 Gitee）：
  1. `git add` 相关改动（不要带无关垃圾：`__pycache__`、`*.pyc`、日志、本地密钥等，除非用户要求全量推）
  2. `git commit`（有意义的中文或简短英文 message）
  3. 若远端超前：`git pull --rebase`（或 `pull --rebase --autostash`）
  4. `git push origin master`（或当前分支）
- 若 chat-proxy（ts-assistant）在跑也可 POST `http://127.0.0.1:8787/api/git-push`；未起则用本地 git。
- **不要 force-push**。
- 推完后把 commit hash / 分支告诉用户一句即可。
