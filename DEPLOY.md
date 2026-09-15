# 部署指南（DEPLOY.md）

本仓库是多个子项目的集合，按需部署对应部分。各子项目说明见根目录 `INSTALL_README.md`（CAD/SW 插件安装）与 `AGENTS.md`（SolidWorks AI 工作流程）。

## 仓库结构总览

| 目录 | 内容 | 部署方式 |
|---|---|---|
| `my_typescript` | 主 Web/Electron 应用（Vite + React + chat-proxy API） | npm 脚本，见下文 |
| `csharp_cad` | AutoCAD 插件 | `install_and_register.ps1`（管理员） |
| `csharp_sw` | SolidWorks 插件 + 加载器 | `install_and_register.ps1`（管理员） |
| `my_python` | Python 工具（ptools 桥、db_sync 等） | `my_python/setup_venv.bat` |
| `Engine`、`*-plugin` 等 | UE 打包工具、聊天插件等 | 按需单独处理 |

## 一、Web 应用部署（my_typescript）

### 前置要求

- Node.js ≥ 18（本机已装 v24 LTS，winget 安装：`winget install OpenJS.NodeJS.LTS`）
- 如需局域网访问，放行防火墙端口 4173 / 8787

### 步骤

```bash
cd C:\code\my_typescript

# 1. 安装依赖
npm install

# 2. 配置密钥（AI 聊天功能需要）
copy .env.example .env.local
# 编辑 .env.local，至少填写 DEEPSEEK_API_KEY=sk-xxx

# 3. 构建并启动（API 8787 + 静态站点 4173）
npm run publish:bom
```

启动后访问：http://127.0.0.1:4173 （局域网内其他设备用 `http://<本机IP>:4173`）。

### 常用命令

| 命令 | 作用 |
|---|---|
| `npm run publish:bom` | 构建 web 版 + 启动 API(8787) + 静态站点(4173)（生产式部署） |
| `npm run dev:all` | 开发模式（Vite 热更新 + API） |
| `npm run build:web` | 仅构建到 `dist-web/` |
| `npm run electron:start` | 桌面版（Electron） |

### 关键配置（.env.local）

- `DEEPSEEK_API_KEY` — 必填（AI 聊天后端）；不填则 `/api/chat` 返回 500
- `ALI_VISION_API_KEY` — 可选，多模态（带图）请求走阿里云 DashScope
- `PORT=8787` / `HOST=0.0.0.0` — API 监听地址，0.0.0.0 表示局域网可访问
- `VITE_CHAT_API_URL` 等前端变量指向 API 地址，局域网部署时改为服务器实际 IP

### 数据目录

服务器本地 SQLite 默认数据目录为 `E:\my_data`，无需 MySQL。AI 工作流程调用日志落在 `E:\my_data\ai_workflow_runs\calls.jsonl`。

## 二、桌面快捷方式（推荐日常入口）

双击桌面「**工作项目助手**」快捷方式（指向 `my_typescript\t.ps1`）即可一键启动：自动 git 更新 → 依赖自举 → 清理残留进程 → 启动 chat-proxy(8787) + Vite + **Electron 桌面窗**。本机未注册内网穿透隧道时自动跳过隧道环节。

快捷方式若丢失，可用以下 PowerShell 重建：

```powershell
$desktop = [Environment]::GetFolderPath('Desktop')
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut((Join-Path $desktop '工作项目助手.lnk'))
$sc.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$sc.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "C:\code\my_typescript\t.ps1"'
$sc.WorkingDirectory = 'C:\code\my_typescript'
$sc.IconLocation = "C:\code\my_typescript\node_modules\electron\dist\electron.exe,0"
$sc.Save()
```

关闭全部后台服务：`Get-Process -Name node | Stop-Process -Force`。

## 三、CAD / SW 插件部署

以管理员身份运行 PowerShell：

```powershell
cd C:\code
Set-ExecutionPolicy -ExecutionPolicy Bypass -Scope Process
.\install_and_register.ps1
```

自动完成：编译 AutoCAD/SolidWorks 插件 → 注册注册表 → 创建桌面快捷方式。详细说明见 `INSTALL_README.md`。

## 四、Python 工具（my_python）

```bat
cd C:\code\my_python
setup_venv.bat
```

详见 `my_python/README.md`。

## 常见问题

- **`/api/chat` 返回 500**：`.env.local` 未配置 `DEEPSEEK_API_KEY`。
- **局域网访问不了**：检查 `HOST=0.0.0.0`、Windows 防火墙入站规则（4173/8787）。
- **git push 断连**：本机 SSH 到 gitee 不稳定，可改用 HTTPS 远程地址。
