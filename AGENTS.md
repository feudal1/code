# AGENTS.md

## Feudal3D F3D 工程（会话识别）

- 本仓库里用户说的 **F3D** 通常指 Feudal3D 装配工程，磁盘格式是 `C:\my_data\feudal3d_projects\*.f3d.json`，不是 SolidWorks 原生 `.f3d` 文件，也不要因为工程引用了 `.SLDPRT` 零件路径就把任务切到 SolidWorks。
- 当前最近打开的总装工程可从 `C:\my_data\feudal3d_recent.json` 确认；`feudal3d_last.json` 记录的是最后编辑的工作区/零件状态，不能单独据此判断当前总装工程。
- 本机最近打开的总装工程为 `C:\my_data\feudal3d_projects\斜动力滚筒600x1000x750.f3d.json`（以 `feudal3d_recent.json` 的最新 `openedAt` 项为准）。
- Feudal3D 装配、组件与配合数据在 `.f3d.json` 的 `components`、`parts`、`mates` 中；处理配合时先确认当前/最近工程、目标组件实例与接触面，再保存到原工程。不要把面向 SolidWorks 命令桥的 AI 工作流程套用到 Feudal3D。

## 通用「AI 工作流程」编号手册（ZCode 会话必读）

- 「AI 工作流程」列表 = `my_typescript/scripts/sw-ai/` 下以编号命名的手册（`NN-*.md`，如 `06-mate-clone.md` = 滚筒-链条配合复制）。Electron「AI 工作流程」页的「同步流程到 ZCode」按钮会把页面流程定义导出为这里的 `NN-*.md`；文件内带 `<!-- hand-maintained` 标记的是人工维护手册，导出时跳过，以文件内容为准。
- 用户说「**执行 AI 工作流程 N**」→ 读取对应编号文件，按手册逐步执行。每个 tool 节点按其「执行方式」分发：SolidWorks 用命令桥 action；Blender 用节点指定的 HTTP 服务；Python / Unreal Engine / 系统命令按指定工作目录和参数执行；Agent 工具用当前会话对应工具。未标注执行方式的旧节点按 SolidWorks 处理。「AI 核对」节点由你自己看图裁决，不需要外部确认。页面只定义、展示和导出流程，执行仍在会话中进行。
- Sifu 流程的操作细则见 `my_python/ptools/blender_skill/SIFU_WORKFLOW.md`。用户说「做这个 mod」并给 PMX 目录时，按该手册跑完 Blender 迁移、看预览、再 `ue finish-sifu-mod` 导入 Cook 打包，不要停在 FBX。执行编号以页面或同步后的手册为准（新增种子遇到本地编号冲突会分配空闲号），不要固定假设是 7。Python 入口传 `--workflow-num N`，自动将阶段结果和预览图路径记入共享调用日志。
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
