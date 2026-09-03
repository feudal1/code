# zcode plugin（ZCode 桥接插件）

让 KiraAI 的机器人在聊天中把"操作这台电脑"的任务**委托给 ZCode 编程助手**执行——读写文件、跑命令、写代码、查网页——拿到结果后用它自己的口吻汇报。这就是"融合"的落地方案：**KiraAI 是大脑，ZCode 是手**。

```
你：帮我把 E:\code 里的临时文件清一清
        │
KiraAI 大脑（人设/记忆） ──决定调用工具──> zcode_task(task="清理E:\code的临时文件")
        │                                      │
        │                            zcode CLI 无头模式（-p）
        │                            读写文件/跑命令/多轮执行
        │                                      │
        ▼                                      ▼
它用自己的口吻告诉你结果  <────────  返回 output JSON
```

- 工具长在大脑上：**QQ、webchat（ZCode /kira）等所有入口都能用**；
- 无头运行参数全在 WebUI 插件配置里可调（工作目录、轮数、超时、权限模式、工具白名单）。

## 安全

- 默认 `--mode build`（较保守的权限模式）；想让它能改文件就调成 `edit`，完全放权用 `yolo`（**风险自担**——它按人设即兴发挥，没有确认环节）；
- 可用 `allowed_tools` 收紧成白名单，例如 `Read,Grep,WebSearch`；
- 每个任务有 `max_turns` 和 `timeout` 双重上限，超时强杀。

## 配置项（schema.json）

| 配置 | 默认 | 说明 |
|---|---|---|
| `node_path` | node | 运行 zcode CLI 的 node |
| `cli_path` | D:\zcode\resources\glm\zcode.cjs | zcode CLI 位置 |
| `work_dir` | E:/code | 委托任务的工作目录 |
| `max_turns` | 25 | 单任务最大模型轮数 |
| `timeout` | 240 | 单任务超时（秒） |
| `mode` | build | 权限模式 build / edit / yolo |
| `allowed_tools` | (空) | 工具白名单，逗号分隔 |

## 注意：KiraAI 侧的工具超时

KiraAI 对每次工具调用有自己的超时（`bot_config.agent.tool_call_timeout`，默认 **60 秒**）。委托任务经常超过 60 秒的话，去 WebUI「配置项」把它调到 **300** 以上，否则任务会被 KiraAI 先掐断。

## 使用

```bat
scripts\deploy.bat
:: 重启 KiraAI 后，在任意入口对机器人说需要操作电脑的事，例如：
:: "帮我看看 E:\code 下都有什么项目，整理个清单发我"
```

验证：KiraAI 日志出现 `[ZCodeBridge] ready`；聊天中它调用 `zcode_task` 时会有 `[ZCodeBridge] task done in Ns`。

## 卸载

```bat
scripts\undeploy.bat
```
