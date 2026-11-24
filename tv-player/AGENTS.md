# AGENTS.md（tv-player 电视播放器）

海尔老电视（HRA920L，Android 5.1 / API 22）用的极简遥控器播放器，包名 `com.devin.tvplayer`，无依赖纯 Java 单文件。

## 构建与安装

- 构建：`powershell -ExecutionPolicy Bypass -File build.ps1`（javac → d8 → aapt2 link → jar 塞 dex → zipalign → apksigner；工具链 = `E:\tools\jdk-21` + `%LOCALAPPDATA%\Android\Sdk\build-tools\36.0.0` + `platforms\android-36`）。产物 `tvplay.apk`。
- 签名 `tvplay.keystore`（CN=TVPlay）由构建脚本自动生成，**gitignored**，备份在 `E:\my_data\tvplayer-sign\`。2026-11-24 v1.1 起换用本 keystore；初代（外部会话建的，源码和签名都没留下）签名不同，升级要先 `adb uninstall com.devin.tvplayer`（观看进度 SharedPreferences 会丢）。
- 装到电视：`adb connect 192.168.1.11:5555` → `adb install -r tvplay.apk`（同签名可直接 -r）。电视 5555 端口常开。

## 功能

- 列表 = **在线视频**（fetch `<remote>/api/math-videos`，chat-proxy 数学视频页同源接口，`source=url` 直链直接用、本地条目拼 `/api/math-videos/file?id=`；`bilibili` 条目跳过）置顶，**本地** `/sdcard/*.mp4|ts|mkv|m4v` 随后；进度角标 `[N%]`/`[已看完]` 存 prefs（key=src 串，pos 与 `<src>.d` 时长）。
- 在线源地址：`/sdcard/tvplayer.conf` 写 `remote=http://<电脑>:8787`，缺省 `http://192.168.1.7:8787`。改完 GET `/refresh` 或重启生效。
- 遥控：方向键（列表导航 / 播放中左右 ±10s、上下音量）、OK 暂停/继续、返回回列表、MENU 切列表。
- 播放引擎 = MediaPlayer（实测这台电视播 http mp4 流正常，也吃 HLS；screencap 截不到视频层显示纯黑属正常，别再当黑屏 bug 修）。SurfaceView holder 必须 `setType(SURFACE_TYPE_PUSH_BUFFERS)`。
- HTTP 控制口 `:7755`：`GET /play?url=&dec=&nosurface=`、`/pause` `/resume` `/toggle` `/stop` `/seek?ms=` `/vol?pct=` `/codecs` `/status` `/list` `/refresh`；`POST /upload?name=` 传文件到 /sdcard（带 OSD 进度）。
- 深链 `tvplay://x?url=<编码地址>` 直接开播（singleTask 也走 onNewIntent）。
- 事件日志 `/sdcard/tvplay_crash.log`（沿用初代的文件，不是只有崩溃）。
