# 学园偶像大师 专属加速（只代理游戏进程）

`GakumasAccel.bat`：把你的本地代理端口只注入到游戏进程里，PC 上其他软件老老实实走直连，不全局代理、不改系统设置。

## 用法

1. 先开着 Clash / FlClash / mihomo / v2ray（默认端口 7890 会自动探测到）。
2. 双击 `GakumasAccel.bat`。
3. 第一次运行会弹窗让你选游戏主程序（放在 Android 模拟器里的那种就把模拟器主程序选上），选完问你要不要记住，选 Y 下次直接启动。

也可以直接把 exe 拖到 bat 上，或者命令行：`GakumasAccel.bat "D:\Games\xxx\game.exe"`。

## 配置（bat 顶部）

| 变量 | 说明 |
|------|------|
| `PROXY_HOST` | 默认 `127.0.0.1` |
| `PROXY_PORT` | 留空自动探测 7890 / 7897 / 10809 / 10808 / 1080 等 |
| `PROXY_TYPE` | `http`（Clash 混合端口选这个）或 `socks5` |
| `MODE` | `0` 只给进程设 `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY` 环境变量，不动系统（默认）<br>`1` 兼容模式：额外 `netsh winhttp set proxy`，游戏退出后按提示还原 |
| `GAME_EXE` | 写死游戏路径，留空就走参数 / 上次记住的路径 / 弹窗选择 |

## 注意

- 环境变量只对「认 env」的程序生效（Electron、.NET、Java、curl、Git 等多数认 `ALL_PROXY`）。如果游戏是 Google Play Games 这类完全走自己网络栈、不读环境变量的客户端，把 `MODE` 改成 `1`；还不行就只能上 Proxifier 或 Clash TUN + 进程规则，Windows 本身没有「按进程代理」的原生能力。
- 兼容模式忘了还原：跑一次 `GakumasAccel.bat --restore` 就恢复（`netsh winhttp reset proxy`）。
- 兼容模式只影响 WinHTTP（系统服务 / 部分 .NET 程序），Chrome/Edge 等走 WinINET 的浏览器不受影响。

## 维护

`GakumasAccel.bat` 是 GBK + CRLF 生成的（cmd 对 UTF-8 中文 bat 解析会错位，别直接改成 UTF-8）。
改源码请改 `src/GakumasAccel.utf8.txt`，然后运行：

```powershell
powershell -NoProfile -File build.ps1
```
