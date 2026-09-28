# PA_Agent 部署笔记（E:\别人的code\PA_Agent）

> PA_Agent = 第三方价格行为 AI K 线分析工具（PyQt6 GUI），2026-09-26 部署调通。
> 上游：https://github.com/rosemarycox5334-debug/PA_Agent （本地与 main 一致，pyproject 0.1.0）。
> 部署目录含中文（`E:\别人的code\`），是多个坑的根源，别挪——挪了要重验所有补丁。

## 启动 / 管理

- 部署目录：`E:\别人的code\PA_Agent`，venv：`.venv\Scripts\python.exe`，入口 `run.py`（PyQt6 窗口程序）。
- 推荐用页面管理（Electron「AI 工作台」的 PA_Agent 卡片，或浏览器页）：走 `/api/pa-agent/start|stop|status|log`。
  - 接口实现在本仓库 `my_typescript/server/paAgentControl.mjs`（chat-proxy 中间件）与 `electron/main.ts`，两个入口共用一份部署与日志。
  - **chat-proxy 常驻端口 8787 一定有这套接口**：`curl -X POST http://127.0.0.1:8787/api/pa-agent/stop` 再 `/start`；Vite dev（5173）/ preview（4173）的中间件里也有（服务没开就没有）。
- 正常进程形态：2 个 python.exe（主进程 + 子进程），主进程内存 ~250MB。
- 日志：
  - `E:\别人的code\PA_Agent\data\pa_agent_launcher.log` —— 启动器追加的 stdout/stderr，每次启动有 `===== 启动 PA_Agent =====` 分隔。
  - `E:\别人的code\PA_Agent\logs\pa_agent.log` —— 应用日志，**只有 WARNING+ 落盘**。订阅成功、AI 正常等 INFO 全部静默，「没报错 = 正常」，别等成功日志。

## 配置

- 配置文件：`E:\别人的code\PA_Agent\config\settings.json`（改前备份；GUI 里改设置会实时写回）。
- 数据源三键在 `general`：`last_data_source` / `last_symbol` / `last_timeframe`。
  - 合法源名：`mt5` / `tradingview` / `akshare` / `eastmoney` / `eastmoney_futures` / `tushare` / `yfinance`。
  - 本机现用：`eastmoney` + `000157` + `1h`（AkShare + `000001` + `1h` 也验证可用）。
- AI 在 `provider`：`base_url=https://rabbitapi.online/v1`，`model=grok-4.7`，`thinking=true`，`reasoning_effort=high`，key 51 位 sk-。
- AkShare 源支持的周期：`1h` / `4h` / `1d`（选 15m 会被 GUI 自动纠正回 1h）。

## 数据源（踩坑核心）

| 源 | 状态 | 说明 |
|---|---|---|
| MT5 | ❌ 弃用 | 本机没装 MT5 终端；MetaQuotes 官网+主流券商下载站国内全被墙、无代理。报 `-10003 MetaTrader 5 x64 not found` 即此因 |
| 东方财富 | ✅ 首选 | PA_Agent 自带实现：curl_cffi chrome 指纹 + 浏览器 UA，实测能过东财反爬（普通 curl/requests 被封时它照样拉到数据） |
| AkShare | ✅ 备用 | 库用裸 requests（UA=`python-requests/x`）会被东财直接 RST；主源失败自动落 Baostock 兜底 |
| TradingView | ⚠️ | tvDatafeed 匿名（有 nologin 警告，数据受限）；A 股选交易所 SZSE/SSE |

- **东财被临时封禁**：连续请求（含应用自己的失败重试循环）会触发 IP 级 RST，全系 host（push2his / push2delay / push2 / 82.push2 / 91.push2）一起挂，一般几十分钟~数小时自愈。期间：东方财富源可能不可用，AkShare 源走 Baostock 兜底仍能用。
- **Baostock**：独立进程完全正常（登录服务器 `114.94.20.42:10030`，任意 A 股代码 60 分钟线可拉）；但同进程里先 import akshare 再查询可能返回 0 行甚至挂起 → AkShare 源的兜底路径不完全可靠，好在有 30s socket 超时兜底（见下）。
- 隐藏开关：AkShare 源的 Baostock 兜底是 opt-in，需要环境变量 `PA_AGENT_BAOSTOCK_FALLBACK=1`（代码 `pa_agent/data/akshare_source.py` connect()，文档零提及）。
- **UI 下拉框补丁**：上游把 `DATA_SOURCE_CHOICES` 只留了 MT5/TradingView，akshare/eastmoney 是「隐藏 kind」。已改 `pa_agent/data/factory.py` 露出 `AkShare`、`东方财富` 两项（带日期注释的本地补丁；`_HIDDEN_KINDS` 不用动，仅 factory 内部并集用）。

## sitecustomize 本地补丁（重要）

位置：`E:\别人的code\PA_Agent\.venv\Lib\site-packages\sitecustomize.py`（解释器自动加载，仅作用此 venv；PA_Agent 更新后若一切正常可删）。四件事：

1. `PA_AGENT_BAOSTOCK_FALLBACK=1` —— 开启 AkShare 源的 Baostock 兜底。
2. `CURL_CA_BUNDLE=C:\ProgramData\curl_ca\cacert.pem` —— **中文部署路径**导致 curl_cffi(libcurl) 读不了 certifi 的 CA（curl 77 error adding trust anchors）；证书副本放纯 ASCII 路径指过去。
3. requests 全局补浏览器 UA（patch `requests.utils` 与 `requests.sessions` 的 `default_user_agent`）—— 修 akshare 裸 UA 被东财掐断。
4. `socket.setdefaulttimeout(30)` —— Baostock 是裸 socket 无超时，服务端抽风时查询无限挂起，曾拖死「提交分析前的图表刷新」（症状：界面停在「等待分析…」，AI 请求根本没发出）。30s 后报错走既有重试逻辑；requests/httpx 自带超时不受影响。

## AI 分析

- 网关 `rabbitapi.online`（150.109.11.39）国内直连可用；验 key：`GET /v1/models`，实测：`POST /v1/chat/completions`。
- **grok-4.7 + 思考=开 + high 很慢**：玩具级请求首字 14~51s，真实两阶段分析「思考过程」0 字会持续数分钟 —— 且该网关**不流式推送 reasoning_content**，思考期间界面就是「等待分析…/思考 0 字」，不是卡死。等 2~5 分钟；嫌慢把 reasoning_effort 调 medium/low 或关思考。
- 换 key：GUI「模型设置」或 settings.json `provider.api_key`，改完重启 PA_Agent 保险。
- 客户端代码 `pa_agent/ai/deepseek_client.py`（OpenAI 兼容，对 sensenova/b.ai/deepseek 等网关有专门 thinking 适配）。

## GUI 行为须知

- 「提交分析」按钮禁用时**悬停可见原因**：`未配置 API Key` / `演示模式` / `分析进行中` / `等待最新K线收盘` / `正在切换品种/周期`。
- 切数据源/品种/周期后要等新数据到位才能提交；若界面上品种与数据源内部不一致，点提交只会触发切换然后静默 return（代码注释明说让用户再点一次），看起来就是「点了没反应」。
- 状态栏会显示数据源连接状态（「等待连接」= 还没数据）。

## 排查工具速查

```bash
# 线程栈（判断卡在哪）：分析卡住时若无 _AnalysisWorker/QThread 线程 = 提交没触发（按钮禁用）
E:/别人的code/PA_Agent/.venv/Scripts/py-spy.exe dump --pid <PID>   # py-spy 已装在 venv（aliyun 源）

# 进程网络连接：AI 网关=150.109.11.39:443，Baostock=114.94.20.42:10030
powershell "Get-NetTCPConnection -State Established | ? {<pids> -contains $_.OwningProcess}"

# 东财连通性（000=被封/RST）
curl -s --max-time 8 -o /dev/null -w "%{http_code}" "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=0.000001&fields1=f1&fields2=f51&klt=60&fqt=1&beg=0&end=20500101&lmt=3"

# AI 网关验 key（key 取 settings.json）
curl -s -H "Authorization: Bearer $KEY" https://rabbitapi.online/v1/chat/completions \
  -H "Content-Type: application/json" \
  -d '{"model":"grok-4.7","messages":[{"role":"user","content":"回复OK"}],"max_tokens":32}'
```

## 备份与改动清单（2026-09-26）

- `config/settings.json.bak_mt5` —— 改数据源前的原始配置。
- `pa_agent/data/factory.py` —— DATA_SOURCE_CHOICES 露出 AkShare/东方财富（本地补丁注释）。
- `.venv/Lib/site-packages/sitecustomize.py` —— 四合一补丁（见上）。
- `C:\ProgramData\curl_ca\cacert.pem` —— certifi 证书 ASCII 路径副本。
- 本仓库 `my_typescript/server/paAgentControl.mjs`、`src/PaAgentPage.tsx` 等 —— 页面管理入口（本来就有，未改逻辑）。
