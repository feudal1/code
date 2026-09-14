# webchat plugin（本地聊天插件）

把 KiraAI 的大脑（人设、记忆、工具、完整流水线）暴露成本地 HTTP API，让 **ZCode、终端等本地客户端成为聊天窗口**。QQ 等平台只是并行的输入源之一。

## 架构

```
ZCode /kira 命令 ──curl──> POST /api/plugin/webchat_plugin/send
                                │ 构造 KiraMessageEvent 发布到事件总线
                                ▼
                    KiraAI 大脑（聊天插件 → Agent → LLM）
                                │ 回复
                                ▼
                    WebChat 适配器（本插件自带，不外发）
                                │ on_reply()
                                ▼
                        HTTP 响应返回回复文本
```

- 消息走完整流水线：和 QQ 上的它是**同一个大脑**（共享人设与记忆）；
- 回复经自带的 WebChat 适配器环回，机器人连发多条也会收齐后再返回；
- 无请求等待期间的回复视为"主动消息"，`GET /drain` 可供定时轮询取走。

## WebUI 页面：注入 /kira 命令到 ZCode

侧边栏「webchat」页面（order=52）提供一键注入按钮：

- 「注入 /kira 命令到 ZCode」把插件自带的 `plugin/zcode/kira.md` 复制到 ZCode **用户级命令目录** `~/.zcode/commands/kira.md`，所有工作区的新会话都能用 `/kira 想说的话` 和 KiraAI 对话；
- 页面会显示注入状态（未注入 / 已注入且与模板一致 / 已注入但模板有更新），重复点「注入」即更新；
- 「从 ZCode 移除」删掉该命令文件；
- 对应 API：`GET /zcode-cmd`（状态）、`POST /zcode-cmd/install`（注入）、`POST /zcode-cmd/remove`（移除）。

## API（监听 127.0.0.1，均免鉴权）

| 方法 | 路径 | 说明 |
|---|---|---|
| POST | `/api/plugin/webchat_plugin/send` | body `{"text": "..."}`，返回 `{"reply": "..."}` |
| GET | `/api/plugin/webchat_plugin/history?limit=50` | 最近聊天记录（jsonl 持久化） |
| GET | `/api/plugin/webchat_plugin/drain` | 取走并清空 AI 主动发来的未读消息 |

首次启动会自动注册 WebChat 适配器平台，并创建名为 `webchat` 的启用实例（可在 WebUI 适配器页看到）。

## 配置项（schema.json）

| 配置 | 默认 | 说明 |
|---|---|---|
| `user_id` | chen | 本地会话用户 ID（会话为 `webchat:dm:<user_id>`） |
| `user_name` | chen | 机器人看到的昵称 |
| `reply_timeout` | 120 | 等回复超时（秒） |
| `collect_window` | 3 | 第一条回复后收集连发的窗口（秒） |

## 使用

```bat
scripts\deploy.bat
:: 重启 KiraAI 后：
curl -s http://127.0.0.1:5267/api/plugin/webchat_plugin/send -H "Content-Type: application/json" -d "{\"text\": \"在吗\"}"
```

ZCode 侧配套的 `/kira` 自定义命令负责拼装这条请求。

## 卸载

```bat
scripts\undeploy.bat
```
