# 日奈剧情工坊（非官方同人工具）

围绕《蔚蓝档案》空崎日奈的剧情时间线 + 分支改写 + AI 角色扮演。纯 HTML/JS，无需构建。

## 启动
```bash
cd /workspace/hina-story
nohup python3 server.py --port 8765 > /tmp/hina-server.log 2>&1 &
# 浏览器打开 http://127.0.0.1:8765/
```
`server.py` 同时提供静态文件和 `POST /api/chat` 代理：它在每次请求时读取
`~/.config/hina-story/ai.json`（`baseUrl` / `apiKey` / `model`），转发到 `{baseUrl}/chat/completions`，并透传流式 SSE。
密钥只在服务器端使用，不会发给浏览器。`GET /api/status` 只返回是否已配置、模型名和主机名。
默认只监听 127.0.0.1。

页面也可以用任意静态服务器打开，此时请在“设置”中切换到“自定义 OpenAI 兼容接口”（需要对方允许 CORS）。

## 文件
- `index.html` / `style.css` / `app.js` — 界面与逻辑
- `data/segments.js` — 剧情段落数据（原创梗概，可直接编辑；`link` 为 blue-archive.io 的“查看原文”链接）
- `server.py` — 本地静态服务器 + AI 代理

## 导入 md 文件
工具栏和“羁绊”分类标题处的「导入 md 文件」按钮可以多选（或选择整个文件夹）你自己下载的 .md / .txt 文件。
文件只在浏览器里用 FileReader 读取，按文件名里的标题关键词和编号（规则见 `data/segments.js` 中的 `fileMatch`）自动匹配到日奈 / 泳装 / 礼服的羁绊剧情，
在预览表里可以逐个修正，确认后写入对应段落的“参考文本”（与粘贴区相同的存储，AI 演绎时作为上下文）。可选清理 Markdown 标记，并会显示本地存储用量提醒。
「去 GitHub 下载」只是一个在新标签页打开的外部链接，页面本身不会请求它。

## 版权说明
所有梗概均为原创简述，不包含游戏原文剧本或台词，也不包含任何角色立绘/形象。
“查看原文”只是指向外部网站的链接；“参考文本”粘贴区里的内容由用户自行粘贴，仅保存在用户自己的浏览器 localStorage 中。
