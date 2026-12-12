# 平板声音 → 电脑播放

局域网网页：平板点「声音上传」，电脑点「开始收听」即可从扬声器播放。

## 使用

**开机自启（推荐，与 ts-assistant 其它服务同样方式）：**

```powershell
cd E:\code\tools\tablet-audio-relay
npm install
powershell -ExecutionPolicy Bypass -File register-task.ps1 -Test
```

计划任务名 `tablet-audio-relay`，登录即起 `node server.mjs`（无窗口）；没人连只占端口待命。巡检脚本 `keep-chat-proxy.ps1` 会在 8876 掉了时 `schtasks /Run` 补起。

**手动调试：**

```bash
npm start
```

1. 电脑只需后台服务（不用先开浏览器）
2. 手机打开 `https://<电脑局域网IP>:8876/send.html` → **开始上传声音**：会自动弹出电脑播放页并开始播
3. 若需要视频/应用系统声，在平板上选「屏幕共享」并打开共享音频

## 说明

- 纯网页方案无法在所有平板上捕获「完整系统内录」，Android Chrome 的屏幕共享有时可带应用声；不行时请用麦克风或蓝牙方案。
- 默认端口 **8876**（8787/8765 等已被工作助手占用），可用环境变量 `PORT` 修改。
- 首次启动会自动生成 `certs/`；日志：`%TEMP%\tablet-audio-relay-out.log`。