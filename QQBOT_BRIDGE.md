# QQBot 截图与 Harness 桥

`qqbot_bridge` 是一个本机 QQ C2C 入口：每条消息只截一次桌面图，然后把同一张图交给配置的 harness。

默认后端是 `glm,codex,cursor`：GLM/ZCode、Codex 和 Cursor Agent 并行分析同一张截图。三者默认只读/规划，不会因为 QQ 里一句闲聊就改文件。Cursor CLI 首次使用前，在终端执行 `agent login` 完成登录；也可以用 `QQBOT_HARNESSES=glm,codex` 暂时关闭 Cursor。

## 首次配置

在 `my_python/.env` 写入本机 QQ 官方 Bot 凭据（不要提交）：

```text
QQBOT_APPID=你的AppID
QQBOT_SECRET=你的Secret
```

也可以直接设置同名环境变量。QQ 官方 botpy 的 C2C 回调使用 `message.author.user_openid`，不是 QQ 数字号码；`102653349` 可以作为你要测试的 QQ 账号，但不能直接写入 `QQBOT_ALLOWED_OPENID`。让这个账号先给 Bot 发一条消息，确认回调后再按 openid 做白名单。

安装依赖并检查：

```powershell
cd E:\code\code\my_python
.venv\Scripts\python.exe -m pip install -r requirements.txt
.venv\Scripts\python.exe -m qqbot_bridge doctor
```

启动：

```bat
E:\code\code\qqbot_start.bat
```

不连接 QQ 的本地测试：

```powershell
cd E:\code\code\my_python
.venv\Scripts\python.exe -m qqbot_bridge dry-run "看看当前桌面，并告诉我下一步该做什么"
```

如果确实要让 GLM/ZCode 执行用户明确要求的代码任务，再设置：

```text
QQBOT_ALLOW_EDIT=true
QQBOT_GLM_MODE=build
```

Codex 的 `QQBOT_CODEX_SANDBOX` 也可以改成 `workspace-write`，但建议只在明确需要时打开。
