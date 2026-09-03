# restart plugin（重启插件）

WebUI 侧边栏多一个「重启 Kira」页面：点一下按钮，KiraAI 结束当前进程并用原启动 bat（默认 `C:\Users\chen\bin\kira.bat`）重新拉起，页面自动等待新进程上线后刷新。

## 原理

1. `POST /api/plugin/restart_plugin/restart` 先返回响应；
2. 0.8 秒后派生一个无窗口的 helper：等待 1 秒 → `taskkill /F /PID <自己> /T` 结束本进程树 → `start "KiraAI" kira.bat` 开新控制台拉起新进程；
3. 页面轮询 `/ping`：观察到"掉线→恢复"后自动刷新。

注意：重启后弹出的新控制台窗口是新进程；原来手动开着的那个终端窗口会退回提示符（或直接关闭）。机器人跑在后台、不在终端里跑的话则无感。

## 配置项（schema.json）

| 配置 | 默认 | 说明 |
|---|---|---|
| `launch_bat` | C:\Users\chen\bin\kira.bat | 重新拉起用的启动脚本 |
| `work_dir` | E:\code\KiraAI | 新进程工作目录 |
| `delay` | 1 | 结束旧进程前的等待秒数 |

## 使用

```bat
scripts\deploy.bat
:: 重启 KiraAI 加载本插件（这是最后一次需要手动重启）
```

之后：WebUI 左侧「重启 Kira」→ 点按钮。

## 卸载

```bat
scripts\undeploy.bat
```
