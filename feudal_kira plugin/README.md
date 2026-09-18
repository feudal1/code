# feudal_kira plugin

KiraAI 插件：**功能开关台 + 说话完插入语音播放**。

- WebUI 侧边栏多出「feudal_kira」页面：随手开关各功能，改动即时生效（存插件数据目录，重启保留）。
- 开关「说话完插入语音播放」后，KiraAI 每发出一段回复（说话完），自动调用你的 `g.ps.bat` 插一段语音；页面里还有「测试发声」按钮。

## 结构

```
feudal_kira plugin/
├── plugin/
│   ├── main.py           ← 开关状态持久化 + message_sent 钩子调发声脚本 + 页面 API
│   ├── manifest.json     ← 插件身份（plugin_id: feudal_kira）
│   ├── schema.json       ← 插件配置：脚本路径/参数模板/延迟/最小间隔等
│   └── web/              ← 控制台页面（开关 + 测试发声）
├── scripts/
│   ├── deploy.bat        ← 一键部署到 KiraAI（目录联接，改代码即时生效）
│   └── undeploy.bat      ← 移除部署
└── README.md
```

## 使用

```bat
:: 1. 部署（只需一次，之后改代码不用重新部署）
scripts\deploy.bat

:: 2. 重启 KiraAI 加载插件（或用 WebUI 里的「重启 Kira」页面）
kira
```

启动后在 WebUI（http://127.0.0.1:5267）：

- 侧边栏出现「feudal_kira」页面（排在插件区靠前，order=51）
- 页面里开关「说话完插入语音播放」，点「测试发声」验证 `g.ps.bat`

## 说话完插入语音的细节

- 触发点：`ON_MESSAGE_SENT`（每段回复发出后；发送失败的段不触发）。
- 发声脚本在**独立进程**里跑（`cmd /c <脚本> <参数>`），不阻塞 KiraAI 消息流水线。
- 多段连发时 gsv_lite 常驻服务的推理锁会排队逐段播，不会叠音；被 `min_interval` 限流的段不发声、字幕也不显示。
- 默认调 `C:\code\code\say.bat`——直接朗读 KiraAI 的回复文本（先走 `my_python/game_buddy/config.yaml` 配置的 TTS，如本机 GPT-SoVITS；服务没开或失败时自动回落 edge-tts，免 API key）。实现在 `my_python/game_buddy/say.py`。

想换回「游戏陪玩助手改写后发声」：在「插件管理 → feudal_kira」里把发声脚本改回 `C:\code\code\g.bat`、参数 `chat "{text}"`——但那条链需要 `my_python/api_key.py` 或 `game_buddy/.env` 里的 `LLM_API_KEY`（仓库搬迁后密钥文件已丢，需自行补回），且 GPT-SoVITS 服务要在跑。

页面顶部会显示脚本是否找到。

## 字幕与语音对齐（play-start 回调）

字幕不再「消息一发出就上屏」，而是**真正开口才显示、念完即隐藏**，且**按顿号（、）逐句分行**显示：

- say 链路开播那一刻，回调插件 `POST /api/plugin/feudal_kira/play-start`（回调 URL 经环境变量 `SAY_PLAY_NOTIFY_URL` 传给 say 子进程），插件此时才把该段文本推上屏。
- 精确时机来源：gsv_lite 常驻服务在第一段音频 `play()` 前回调（`/speak` 新增 `notify_url` 参数）；多段连发按播放顺序逐段切换字幕，不会没念完就被切走。
- 非 gsv 链路（edge-tts 回落、其他发声脚本）拿不到精确开播时机：say.py 开念前近似回调；20 秒仍无回调且脚本还在跑，插件兜底上屏——宁可晚显也别不显。
- **生效前提**：`gsv_lite.bat` 常驻服务与 KiraAI（插件）各重启一次；旧版 gsv_lite 会忽略 `notify_url`，此时字幕走 20 秒兜底。

## ZCode 注册（控制台按钮）

控制台页下方有「注册 ZCode 桥（适配器 + /kira 命令）」按钮，把 [webchat plugin](../webchat%20plugin/README.md) 的 ZCode 接入一键备齐，**幂等**——已注册且内容一致的部分自动跳过：

- **适配器**：先探测 webchat 插件是否加载（环回 HTTP）。已加载即适配器在线，跳过；未加载则自动把 webchat 插件目录联接部署到 KiraAI（`data/plugins/webchat_plugin`），重启 KiraAI 后适配器随插件自动注册。
- **/kira 命令**：webchat 插件在线时走它的 `/zcode-cmd/install`；不在线则直接把仓库里 `webchat plugin/plugin/zcode/kira.md` 复制到 `~/.zcode/commands/kira.md`。内容一致不覆盖。

页面常显两边状态（插件/适配器、/kira 注册情况与位置）。对应 API：`GET /zcode-status`、`POST /zcode-register`。

## 加新开关

`plugin/main.py` 的 `FEATURES` 列表里加一条（key/name/desc/default），页面自动出现新开关；
在对应的钩子里用 `self._is_enabled("key")` 判断即可。

## 许可说明

KiraAI 采用 AGPL-3.0：本项目（衍生作品）分发或对外提供服务时需同样以 AGPL-3.0 开源——本仓库公开即满足。
