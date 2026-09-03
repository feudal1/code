# shy plugin（高冷插件）

KiraAI 插件：**收到消息按概率（默认 80%）已读不回**。与 [kara plugin](../kara%20plugin) 同一套部署模式——代码全部在本仓库，通过目录联接（junction）挂进 KiraAI，不改 KiraAI 源码。

## 原理

KiraAI 的消息流水线里，内置聊天插件（`DefaultChatPlugin`，优先级 `HIGH=50`）决定一条消息是"回复"还是"仅记为上下文"。本插件注册在更高优先级（60），抢在它前面掷骰子：

- 命中（默认 80%）→ `event.discard(force=True)`：消息不进缓冲区、不触发 LLM，彻底静默；
- 未命中（20%）→ 不干预，走正常回复流程。

## 配置项（WebUI 插件配置页，见 schema.json）

| 配置 | 默认 | 说明 |
|---|---|---|
| `ignore_rate` | 0.8 | 忽略概率，0~1 |
| `apply_to_mentioned` | true | 被 @ 时也按概率不回；关掉则被 @ 必回 |
| `apply_to_private` | false | 私聊也按概率不回；默认私聊必回 |

注意：唤醒词检测发生在内置聊天插件（优先级更低）里，所以唤醒词消息也会先被本插件按概率拦截。

## 使用

```bat
:: 1. 部署（只需一次，之后改代码不用重新部署）
scripts\deploy.bat

:: 2. 重启 KiraAI 加载插件
kira
```

日志里 `[Shy]` 开头的是本插件输出；每条被静默的消息都会记一行 `[Shy] 已读不回: ...`，方便核对比例。

## 卸载

```bat
scripts\undeploy.bat
```

只删除 junction 链接，不动本仓库代码。
