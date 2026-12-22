# 学园偶像大师 专属加速（只代理游戏进程）

`GakumasAccel.bat`：把你的本地代理端口只注入到游戏进程树里，PC 上其他软件走直连 —— 不全局代理、不改系统设置。

## 用法

1. 开着 Clash / FlClash / mihomo / v2ray（默认自动探测 7890，也认 7897 / 10809 / 10808 / 1080 等）。
2. 双击 `GakumasAccel.bat`，或点工作助手主页（localhost:5173）常用里的 **「学园偶像大师加速」** 按钮。
3. 默认入口 = `C:\Program Files\DMMGamePlayer\DMMGamePlayer.exe`（DMM 客户端），游戏由它拉起，代理环境变量会传给游戏子进程；第一次运行会把入口写进 `game-path.txt` 记下来。
4. 想换目标：删掉/改 `game-path.txt`，或把 exe 拖到 bat 上，或 `GakumasAccel.bat "H:\idolmaster\gakumas\gakumas.exe"`。

## 配置（bat 顶部 / 源码 `src/GakumasAccel.utf8.txt`）

| 变量 | 说明 |
|------|------|
| `PROXY_HOST` | 默认 `127.0.0.1` |
| `PROXY_PORT` | 留空自动探测 |
| `PROXY_TYPE` | `http`（Clash 混合端口选这个）或 `socks5` |
| `MODE` | `0` 只给进程设 `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY`，不动系统（默认）<br>`1` 兼容模式：额外 `netsh winhttp set proxy`，游戏退出后按提示还原 |
| `GAME_EXE` | 默认 DMM 客户端；`game-path.txt` / 命令行参数优先 |
| `RESTART_LAUNCHER` | `1`（默认）：DMM 客户端已经在跑时问一句「要不要先关掉再带代理重开」——不关的话游戏继承的是旧进程环境，拿不到代理 |
| `EDGE_PROXY` | `0`（默认）：不改系统代理，需要登录 Edge 时手动跑 `EdgeProxy.bat`；`1` = 每次启动自动开浏览器代理 |
| `EDGE_PROXY_MINUTES` | 浏览器代理自动还原的分钟数，默认 `2` |

## 注意

- **Edge 登录页代理（默认关）**：DMM 的「ブラウザでログイン」会打开 Edge，Edge 只认系统代理（不认 `HTTP_PROXY`）。默认 `EDGE_PROXY=0` 不动系统代理；**需要登录时跑一次 `EdgeProxy.bat`**（默认开 2 分钟，到点自动还原，实测 Edge 立刻生效），`EdgeProxy.bat off` / `GakumasAccel.bat --restore` 立刻关。想让每次启动都自动开，把 bat 里 `EDGE_PROXY` 改成 `1`。
- 系统代理开着期间，所有读 WinINET 的程序（浏览器等）都会走 Clash；Clash 的规则会把 `dmm.com` 送到「舰C」组（日本），其他域名照旧按规则分流。所以默认只开 2 分钟。
- **DMM 客户端是 Electron**：Windows 上它**不认** `HTTP_PROXY` 环境变量（实测只设环境变量 → 弹出「ネットワークに問題があるため、起動に失敗しました」）。所以入口是 `DMMGamePlayer.exe` 时 bat 会自动加 `--proxy-server=http://<代理>`（Chromium 开关，实测能正常到登录页）。环境变量照样设上，给游戏子进程用。
- **出口要日本**：bat 会走代理查一次 `api.ip.sb/geoip`，非 JP 会提示去 Clash 切日本节点。本机 Clash 规则里 `dmm.com` / `dmm.co.jp` / `dmmgames.com` 已直接指到「舰C」组（当前 = 日本-优化2），走代理就是日本出口。2026-12-22 起 `game-gakuen-idolmaster.jp`（游戏 API/资源）、`bandainamcoid.com`、`googleapis.com`（Firebase/Google 登录与相册）、`firebase*.com`、`gstatic.com`、`ip.sb` 也已加规则走「舰C」；若进游戏仍超时，先确认 mihomo `/rules` 里有这些规则且「舰C」当前节点为 `日本-优化2`（`日本-优化` 可能 503）。
- **游戏本体 `gakumas.exe` 是独立 Unity 进程**，只继承环境变量、拿不到 `--proxy-server`；本机 mihomo 已加 `PROCESS-NAME,gakumas.exe,舰C` 兜底，环境变量代理即可覆盖游戏 API/Firebase；只有既不认环境变量又没 TUN 时才需要额外加 TUN 或 Proxifier。
- **DMM 客户端单实例**：它已经在跑时，再启动只会激活老进程，游戏也就拿不到这次的代理环境变量。所以默认会先关掉客户端再带代理重开（`RESTART_LAUNCHER=0` 可关掉这个行为）。
- 游戏本体也可以直接指 `H:\idolmaster\gakumas\gakumas.exe`（DMM 的 GCL 游戏没客户端令牌可能登不上，优先用客户端入口）。
- 兼容模式忘了还原：`GakumasAccel.bat --restore`（`netsh winhttp reset proxy` + 还原浏览器代理）。
- 游戏已经在跑时脚本直接退出，不会重复启动。
- 兼容模式忘了还原：`GakumasAccel.bat --restore`（`netsh winhttp reset proxy`）。
- 游戏已经在跑时脚本直接退出，不会重复启动。

## 维护

`GakumasAccel.bat` 是 GBK + CRLF 生成的（cmd 对 UTF-8 中文 bat 解析会错位，别直接改成 UTF-8）。
改源码请改 `src/GakumasAccel.utf8.txt`，然后：

```powershell
powershell -NoProfile -File build.ps1
```
