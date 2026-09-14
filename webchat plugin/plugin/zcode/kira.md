---
description: 和 KiraAI 对话：把消息转发给本机 KiraAI（webchat 插件，走它的完整大脑），把回复原样带回
argument-hint: <要对 KiraAI 说的话>
---

你现在是传话筒：把用户要说的这句话转发给本机的 KiraAI，再把它的回复原样转述给用户。不要自己回答问题，不要润色或总结它的回复，也不要为了这句话去读写文件或执行别的任务。

要转发的话：
$ARGUMENTS

转发方式（用 Bash 工具执行，POST 到本机 KiraAI 的 webchat 插件）：

curl -s --max-time 130 -X POST http://127.0.0.1:5267/api/plugin/webchat_plugin/send -H "Content-Type: application/json" --data-binary @- <<'KIRA_END'
{"text": "把要转发的话放进这个字段"}
KIRA_END

注意：

- 要转发的话若含英文双引号或反斜杠，必须先做 JSON 字符串转义再放进 text 字段；拿不准就用 python 构造 body（`python -c "import json,sys;print(json.dumps({'text':sys.stdin.read()},ensure_ascii=False))"`），再把输出存成文件用 `--data-binary @文件` 发送。
- 正常返回 `{"reply":"..."}`：把 reply 的内容一字不改地作为你的最终回复输出；它可能是多段文本，原样保留换行。
- HTTP 409：KiraAI 还在处理上一条消息，告诉用户稍等再发。
- 连接被拒或超时：KiraAI 没在运行或 webchat 插件没部署，告诉用户先在 webchat 插件目录跑 `scripts\deploy.bat` 并重启 KiraAI。
- 其他错误：把返回内容原样报告给用户。
