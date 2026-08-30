1. 修改 `my_typescript/electron/main.ts`：将 code-sync 本机触发接口的默认端口从 `8790` 改为专用端口 `8793`，继续保留 `CODE_SYNC_LOCAL_TRIGGER_PORT` 环境变量覆盖能力。这样 Electron 启动时不会再和 ptools 默认 `8790` 冲突；ptools 对外端口保持不变，避免影响已有 Python 客户端。
2. 修改 `.vscode/scripts/start-ptools-bridge.ps1`：移除“只要 TCP 端口有人监听就认为 ptools 已启动”的判断，改为向 `http://127.0.0.1:8790/` 发送 POST `{"action":"ping"}`，仅在 HTTP 成功且 JSON `success === true` 时提前退出。若端口被其他服务占用，不再误报成功。
3. 同一脚本移除 `npx kill-port 8790` 的盲杀行为。启动按钮不应为了启动 ptools 杀掉 code-sync 或其他合法服务；真实端口冲突交给启动后的健康轮询报告。
4. 保持现有调用链不变：`PythonCommandsPage` 只有按钮点击才调用 `startPtoolsCommandBridge`，页面挂载时的自动同步逻辑继续保持注释；`ensurePluginBridge.mjs` 的启动后轮询继续以 POST ping 返回 `success:true` 作为唯一成功条件，确保按钮成功意味着服务确实可用。
5. 更新相关说明中的 code-sync 端口（如仓库内有对该本机接口的说明），明确 `8790` 是 ptools、`8793` 是 Electron code-sync，防止以后再次配置冲突。
6. 验证：先执行 TypeScript `typecheck`/构建；再用健康请求验证 ptools 协议；检查启动脚本在已有非-ptools 监听者存在时不会将其判为成功，并确认未点击按钮时没有新增自动启动路径。现有工作树的其他修改不触碰。