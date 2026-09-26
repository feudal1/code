# my_python 使用文档

`my_python` 是仓库 `E:\code` 下的 Python 工作区，包含两大核心：

- **ptools**：统一 CLI + HTTP 命令桥，集成 Blender、UE、CAD、LLM、PDF 等自动化工具
- **game_buddy**：游戏陪玩助手（通义看图 + 文本 LLM + TTS 语音）

---

## 目录结构

```
my_python/
├── setup_venv.ps1          # 创建 .venv 并安装依赖（推荐）
├── setup_venv.bat          # 同上，CMD 入口
├── requirements.txt        # 日常依赖（命令桥 + 常用命令）
├── requirements-full.txt   # 全量可选依赖（SolidWorks、YOLO 等）
├── pyproject.toml          # game_buddy 包定义
├── game_buddy/             # 游戏陪玩助手
├── ptools/                 # 工具集主目录
│   ├── main.py             # CLI 统一入口
│   ├── command_bridge_server.py  # HTTP 命令桥
│   ├── cmd_wrappers/       # 各命令组包装
│   ├── blender_skill/      # Blender 远程执行
│   ├── ue_skill/           # Unreal Engine
│   ├── cad_server/         # AutoCAD COM
│   ├── my_llm/             # LLM 对话与记忆
│   └── pdf_server/         # PDF 工具
└── infinityfree_website/   # 猫娘 Web 站点相关（PHP）
```

---

## 环境准备

### 要求

- **Python 3.10+**
- **Windows**（CAD、Blender、UE 等命令主要面向 Windows；部分脚本在 WSL 下也可调用 Windows 进程）

### 首次安装

在 PowerShell 中：

```powershell
cd E:\code\my_python
.\setup_venv.ps1
```

或在 CMD 中：

```bat
cd E:\code\my_python
setup_venv.bat
```

脚本会：

1. 在 `my_python\.venv` 创建虚拟环境
2. 升级 pip
3. 安装 `requirements.txt`

需要 SolidWorks COM、YOLO、FastAPI 等额外包时：

```powershell
.\setup_venv.ps1 -Full
```

安装完成后，Python 路径为：

```
E:\code\my_python\.venv\Scripts\python.exe
```

下文用 `$PY` 代指该路径。

---

## ptools 命令行（CLI）

统一入口为 `ptools.main`，文档中简写为 `p`。

### 基本用法

```powershell
cd E:\code\my_python

# 列出所有命令组
$PY -m ptools.main list

# 模糊搜索命令
$PY -m ptools.main search 合并
$PY -m ptools.main search psk

# 查看某命令组帮助
$PY -m ptools.main blender --help
$PY -m ptools.main llm --help

# 执行命令（格式：组 子命令 [参数]）
$PY -m ptools.main blender delete-all
$PY -m ptools.main llm chat "你好"
$PY -m ptools.main pdf merge file1.pdf file2.pdf -o out.pdf
```

### 当前已注册命令组

| 命令组 | 命令 | 说明 |
|--------|------|------|
| **blender** | `start` | 启动 Blender（默认 `D:/blender2.9/blender.exe`） |
| | `delete-all` | 删除场景中所有对象和集合 |
| | `import-pmx` | 导入 PMX 模型（弹出文件选择框） |
| | `import-psk` | 导入 PSK / PSKX 模型（弹出文件选择框） |
| **cad** | `obb` | CAD 图形 OBB 包围盒计算与旋转 |
| | `box` | CAD 图形 AABB/OBB 包围盒计算 |
| **llm** | `chat <文本>` | 单轮 LLM 对话 |
| | `repl` | 交互式 LLM 对话（输入 exit/quit 退出） |
| | `reset` | 清空对话历史 |
| | `read-work` | 读取 `memory_data/work_memory.txt` |
| **ue** | `start` | 启动 UE4 编辑器 |
| | `import-fbx` | 导入 FBX 到 Meshes（会先清空目标文件夹） |
| | `delete-materials` | 删除 Meshes 中的材质资产 |
| | `move-textures` | 将 Meshes 中的纹理移到 Textures |
| | `move-skeleton` | 移动并重命名 Skeleton |
| | `create-mat-instances` | 从 Textures 创建材质实例 |
| | `import-pipeline` | 完整导入流水线（FBX → 材质 → 骨骼 → 纹理 → 实例） |
| | `build-sifu-mod` | 打包 Sifu MOD（UnrealPak） |
| | `start-sifu` | 启动 Sifu 游戏 |
| **pdf** | `merge` | 合并 PDF（需安装 PyPDF2） |

> 完整列表以 `$PY -m ptools.main list` 输出为准；各子目录下还有独立脚本（如 `cad_server/`、`ezdxf_server/`），未全部挂到 CLI。

---

## HTTP 命令桥

桌面应用（`my_typescript` Electron）的「Python 命令」页通过 HTTP 桥接执行 ptools 命令。

### 启动

```powershell
cd E:\code\my_python
$PY -m ptools.command_bridge_server
```

或双击：

```
my_python\ptools\start_command_bridge.bat
```

默认监听 **`http://127.0.0.1:8790/`**。

环境变量（可选）：

| 变量 | 默认值 | 说明 |
|------|--------|------|
| `PTOOLS_BRIDGE_HOST` | `127.0.0.1` | 监听地址 |
| `PTOOLS_BRIDGE_PORT` | `8790` | 监听端口 |

### 支持的 action

| action | 说明 |
|--------|------|
| `ping` | 健康检查 |
| `list_commands` | 返回已注册命令列表 |
| `search_commands` | 按关键词搜索（body 含 `keyword`） |
| `execute_command` | 执行命令（body 含 `commandName`、`argument`） |

### 执行命令示例

命令名格式为 **`组:命令`** 或 **`组 命令`**：

```
blender:delete-all
blender:import-psk
llm:chat
ue:import-fbx
```

`argument` 字段会追加为 CLI 额外参数，例如：

```json
{
  "action": "execute_command",
  "commandName": "llm:chat",
  "argument": "今天天气怎么样"
}
```

### 与桌面应用一体化启动

在 `my_typescript` 目录运行 `t.ps1`，会自动后台启动命令桥，再启动 Vite + Electron：

```powershell
cd E:\code\my_typescript
.\t.ps1
```

---

## 各模块使用说明

### Blender

**前提：**

1. Blender 已启动
2. Blender 内 HTTP API 插件在 **`http://127.0.0.1:3000`** 可用（`/exec` 接口）。插件没有安装 FastAPI/Uvicorn 时会自动使用 Python 标准库服务，无需额外安装第三方包。
3. 导入 PSK / PSKX 需安装 Blender 插件 **`io_scene_psk_psa`**

**插件 ZIP：**

源码更新后重新生成 Blender 可安装插件包：

```powershell
$PY -m ptools.main blender package-addon
# 输出：my_python\ptools\blender_server.zip
```

然后在 Blender 中打开 Edit → Preferences → Add-ons → Install，选择这个 ZIP，启用 `Blender HTTP Server`。ZIP 内保留 `blender_server/` 顶层目录，适用于直接安装；重新生成后需要在 Blender 中重新安装或覆盖旧插件。

**首次配置（可选）：**

如果希望使用 FastAPI/Uvicorn 模式，可由项目命令自动寻找 Blender 2.93 自带 Python 并安装依赖（不会安装到项目虚拟环境）：

```powershell
$PY -m ptools.main blender install-deps
# 也可设置实际路径：$env:BLENDER_PYTHON = 'D:\blender\2.93\2.93\python\bin\python.exe'
```

未安装这些依赖不影响 `/exec`，重启 Blender 后插件会切换到标准库 HTTP fallback。

**常用流程：**

```powershell
$PY -m ptools.main blender start          # 启动 Blender
$PY -m ptools.main blender delete-all      # 清空场景
$PY -m ptools.main blender import-psk     # 弹出文件框选择 .psk / .pskx
$PY -m ptools.main blender import-pmx     # 弹出文件框选择 .pmx，导入后转换为厘米，不自动执行 CATS 修复
$PY -m ptools.main blender model-fix        # 对当前场景中的 CATS 模型手动执行修复
```

PMX 导入依赖已启用的 **CATS Blender Plugin**。导入后通过公共方法 `convert_mmd_to_centimeters()` 将顶层对象放大 100 倍，子对象跟随，场景单位设为 0.01；不会自动执行 CATS 修复。`model-fix` 是单独操作，会修改骨架和权重。

也可以绕过文件框，直接传入绝对路径：

```powershell
$PY -m ptools.main blender import-pmx 'D:\models\角色.pmx'
```

指定 PSK / PSKX 文件路径（绕过文件框，直接调 Python）：

```powershell
$PY -c "from ptools.blender_skill.import_psk import import_psk; print(import_psk(r'D:\models\角色.psk'))"
$PY -c "from ptools.blender_skill.import_psk import import_psk; print(import_psk(r'D:\models\角色.pskx'))"
```

`import-psk` 导入后会按场景中已有参考物体的 Z 轴高度，对 `ObjectName` 及其骨架做等比缩放。

Sifu 模型迁移统一入口为 `python -m ptools.blender_skill.sifu_migrate`；单位转换、PSK 身高/头颈适配、权重迁移、导出与后续 UE 打包的职责和顺序见 [Sifu MOD 制作流程](ptools/blender_skill/SIFU_WORKFLOW.md)。

### AutoCAD（cad 命令组）

依赖 **pyautocad**（Windows COM），需本机已安装并运行 AutoCAD。

```powershell
$PY -m ptools.main cad obb
$PY -m ptools.main cad box
```

`cad_server/` 下还有大量独立脚本（DXF 转 PDF、改文字大小等），可按需直接运行。

### Unreal Engine（ue 命令组）

默认 UE4 路径：`D:/UE_4.26/Engine/Binaries/Win64/UE4Editor.exe`（可在源码中修改）。

**前提：** UE 编辑器已启动，且 `ue_server` 在 **`127.0.0.1:8070`** 监听（远程执行 Python）。

```powershell
$PY -m ptools.main ue start
$PY -m ptools.main ue import-fbx              # 选 FBX，导入到 Meshes
$PY -m ptools.main ue delete-materials         # 删 Meshes 材质
$PY -m ptools.main ue move-textures            # 纹理 Meshes → Textures
$PY -m ptools.main ue move-skeleton            # 整理 Skeleton
$PY -m ptools.main ue create-mat-instances     # 从纹理建材质实例
$PY -m ptools.main ue import-pipeline          # 一键完整流水线
$PY -m ptools.main ue build-sifu-mod           # 打包 Sifu MOD
$PY -m ptools.main ue start-sifu               # 启动 Sifu
```

### LLM 对话（llm 命令组）

```powershell
$PY -m ptools.main llm chat "写一段 Python 快速排序"
$PY -m ptools.main llm repl
$PY -m ptools.main llm reset
```

猫娘 Web 服务（独立 Flask 界面）：

```powershell
$PY ptools\my_llm\start_llm_web.py
# 浏览器访问 http://localhost:5000
```

详见 `ptools/my_llm/猫娘快速上手.md`。

异步消息处理器（配合 infinityfree 站点）：

```powershell
cd E:\code\my_python\ptools
$PY my_llm\async_processor.py
```

### PDF（pdf 命令组）

需安装 `PyPDF2`（已在 `requirements.txt` 中声明，若缺失可 `pip install PyPDF2`）：

```powershell
$PY -m ptools.main pdf merge a.pdf b.pdf -o merged.pdf
$PY -m ptools.main pdf merge --dialog    # 强制弹出文件选择框
```

---

## game_buddy 游戏陪玩助手

基于通义 VLM 全屏截图 + 文本 LLM + TTS 语音，按间隔自动观察游戏画面并发言。

### 配置

1. 复制 `game_buddy/.env.example` 为 `game_buddy/.env`，填入 API Key
2. 按需修改 `game_buddy/config.yaml`（游戏名、采样间隔、TTS 等）

主要环境变量：

| 变量 | 说明 |
|------|------|
| `DASHSCOPE_API_KEY` | 通义 DashScope（看图 + CosyVoice TTS） |
| `LLM_API_KEY` | 文本 LLM（SpicyChat / OpenAI 兼容） |
| `BOCHA_API_KEY` | 联网搜索（可选） |

### 启动方式

**方式一：仓库根目录批处理**

```bat
E:\code\g.bat              # 默认 loop 循环模式
E:\code\g.bat once         # 单次 tick
E:\code\g.bat chat "现在该往哪走"
```

**方式二：直接 Python**

```powershell
cd E:\code
$PY run_game_buddy.py loop

# 或在 my_python 目录
cd E:\code\my_python
$PY -m game_buddy loop
$PY -m game_buddy once
$PY -m game_buddy chat "帮我看看小地图"
```

---

## 扩展：注册新命令

在 `ptools/cmd_wrappers/` 或各 skill 模块中使用装饰器：

```python
from ptools import register_command

@register_command('mygroup', 'hello')
def hello_cmd(name: str = "world"):
    """示例命令"""
    print(f"Hello, {name}!")
```

然后在 `ptools/cmd_wrappers/__init__.py` 或 `registry_bootstrap.py` 中确保模块被 import。重启 CLI 或命令桥后即可通过：

```powershell
$PY -m ptools.main mygroup hello Alice
```

或 HTTP：`mygroup:hello`，argument 传 `Alice`。

---

## 常见问题

### 找不到 Python / 依赖缺失

```powershell
cd E:\code\my_python
.\setup_venv.ps1
```

### 桌面应用「Python 命令」页连不上

确认命令桥已启动，且 `8790` 端口可访问：

```powershell
$PY -m ptools.command_bridge_server
```

或运行 `my_typescript\t.ps1` 一体化启动。

### Blender 命令报错 / 无响应

1. 确认 Blender 进程在运行
2. 确认 `http://127.0.0.1:3000/exec` 可 POST（插件已加载）
3. PSK 导入需 `io_scene_psk_psa` 插件

### PDF 命令组未加载

若启动时提示 `No module named 'PyPDF2'`：

```powershell
$PY -m pip install PyPDF2
```

### CAD 命令失败

需 Windows + 已安装 AutoCAD，且 COM 接口可用。

### 控制台中文乱码

PowerShell 建议先执行：

```powershell
chcp 65001
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
```

或在 `my_typescript\t.ps1` 一体化启动（已内置 UTF-8 处理）。

---

## 快速参考

```powershell
# 变量（PowerShell）
$PY = "E:\code\my_python\.venv\Scripts\python.exe"
cd E:\code\my_python

# 环境
.\setup_venv.ps1

# CLI
$PY -m ptools.main list
$PY -m ptools.main search <关键词>
$PY -m ptools.main <组> <子命令> [参数]

# 命令桥
$PY -m ptools.command_bridge_server

# Blender 示例
$PY -m ptools.main blender start
$PY -m ptools.main blender delete-all
$PY -m ptools.main blender import-psk

# 游戏陪玩
E:\code\g.bat loop
```
