# AGENTS.md

## SolidWorks「AI 工作流程」编号手册（ZCode 会话必读）

- 「AI 工作流程」列表 = `my_typescript/scripts/sw-ai/` 下以编号命名的手册（`NN-*.md`，如 `06-mate-clone.md` = 滚筒-链条配合复制）。Electron「AI 工作流程」页的「同步流程到 ZCode」按钮会把页面流程定义导出为这里的 `NN-*.md`；文件内带 `<!-- hand-maintained` 标记的是人工维护手册，导出时跳过，以文件内容为准。
- 用户说「**执行 AI 工作流程 N**」→ 读取对应编号文件，按手册逐步执行：tool 步骤通过 SolidWorks 命令桥 action 调用，「AI 核对」节点由你自己看图裁决，不需要外部确认。
- **tool 步骤执行入口**（前提：Windows，SolidWorks 已打开且 `csharp_sw/sw_plugin` 插件已加载，命名管道 `my_c_sw_command_bridge_v1` 可用）：

  ```bash
  cd my_typescript && npx tsx --input-type=module -e "import {pipeRequest} from './scripts/sw-ai/pipeBridge.js'; console.log(JSON.stringify(await pipeRequest({action:'list_assembly_mates', latestInserted:true}), null, 2))"
  ```

  把 `{action:...}` 换成手册里的 action 与参数即可。桥接协议、全部可用 action 与参数详见 `my_typescript/scripts/sw-ai/swBridgeSkill.md`。
- **执行必须打调用日志**（Electron「AI 工作流程」页·调用日志面板会回显，含图片）：`pipeRequest` 每次调用自动落盘 `E:\my_data\ai_workflow_runs\calls.jsonl`（`scripts/sw-ai/runLog.ts`；响应截图/预览图自动存到同目录 `images/`，日志只记路径）。执行编号工作流程时，pipeRequest 参数里带 `_wf` 标注归属流程与步骤：`{_wf: {num:6, step:"st-visualize", note:"用户指令摘录", images:["可选·额外入档图片路径，如四宫格对照 PNG"]}}`（`_wf` 只进日志，插件收不到）。流程开始 / AI 核对结论 / 结束摘要用事件打点：

  ```bash
  cd my_typescript && npx tsx --input-type=module -e "import {logWorkflowEvent} from './scripts/sw-ai/runLog.js'; logWorkflowEvent({event:'ai', num:6, step:'st-judge', pass:true, note:'核对结论理由'})"
  ```
- 配合面/拟用面预览历史存在 `E:\my_data\mate_face_visuals\`，GLB 可用 `npx electron scripts/render-mate-face-visual.mjs` 离屏渲染成 PNG 对照图（用法见 `06-mate-clone.md` 第三步）。
