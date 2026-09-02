# kara plugin

基于 [KiraAI](https://github.com/xxynet/KiraAI) 插件系统的二次开发项目骨架（覆盖式：不改 KiraAI 源码，全部代码在自己的仓库里）。

## 结构

```
kara plugin/
├── plugin/               ← 插件本体（会被 junction 进 KiraAI）
│   ├── main.py           ← 演示三大扩展点：LLM 工具 / 消息钩子 / WebUI 页面
│   ├── manifest.json     ← 插件身份（plugin_id: kara_plugin）
│   ├── schema.json       ← WebUI 可视化配置项定义
│   └── web/              ← 插件自己的 WebUI 页面（可换成完整 SPA）
├── scripts/
│   ├── deploy.bat        ← 一键部署到 KiraAI（目录联接，改代码即时生效）
│   └── undeploy.bat      ← 移除部署
└── README.md
```

## 使用

```bat
:: 1. 部署（只需一次，之后改代码不用重新部署）
scripts\deploy.bat

:: 2. 启动 KiraAI（已加全局命令；也可用 KiraAI\scripts\run.bat）
kira
```

启动后在 WebUI（http://127.0.0.1:5267）可以看到：
- 侧边栏多出「Kara 控制台」页面
- 插件管理里出现「Kara 插件」，可配置 schema.json 定义的参数
- 聊天中模型可调用 `kara_plugin_info` 工具

## 开发循环

1. 改 `plugin/` 下的代码（junction 直连，无需拷贝）
2. 重启 KiraAI（Ctrl+C 后再 `kira`）
3. 看效果；日志里 `[Kara]` 开头的是本插件输出

## 换成自己的前端 SPA

`plugin/web/` 里可以放任意静态页面。复杂界面用 Vue/React 构建后把产物拷进来即可（`PluginPage.from_folder("./web")` 会原样托管），也可以开发时用 `npm run dev` + `from_url()` 指向 Vite 开发服务器。

## 更新 KiraAI 本体

KiraAI 本体永远保持官方原版（在 `E:\code\KiraAI`）：

```bat
cd E:\code\KiraAI
git pull
:: 若 requirements.txt 有变动：
scripts\run.bat
```

## 许可说明

KiraAI 采用 AGPL-3.0：本项目（衍生作品）分发或对外提供服务时需同样以 AGPL-3.0 开源——本仓库公开即满足。
