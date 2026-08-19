// CaxaCommandBridge.cpp — HTTP 命令桥（协议对齐 SW / ptools：POST JSON action）

#include "stdafx.h"
#include "CaxaCommandBridge.h"
#include "MyCaxaCommands.h"
#include "MyCaxaSelection.h"
#include "CaxaGeometryAnnotation.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "crxdocman.h"
#include "cdscodes.h"
#include <winsock2.h>
#include <ws2tcpip.h>
#include <vector>
#include <string>
#include <cstdlib>
#include <cstdarg>
#include <cstdio>

#pragma comment(lib, "ws2_32.lib")

/** HTTP 桥 API 表：action 即请求 JSON 的 action，直接调 C++ 实现，不再映射 CRX 命令名。 */
struct BridgeApiDef
{
	int id;
	const char* action;
	const TCHAR* label;
	const TCHAR* tooltip;
	void (*handler)();
	bool needsSelection;
};

static const BridgeApiDef kApis[] = {
	{ 1001, "cross_center", _T("圆心十字"), _T("为选中圆绘制中心线（同命令 CrossCenter）"), &CmdCrossCenter, true },
	{ 1002, "cluster_obb", _T("线段聚类 OBB"), _T("线段聚类 OBB（同命令 ClusterObb）"), &CmdClusterObb, true },
	{ 1003, "bridge_status", _T("桥状态"), _T("检查 HTTP 命令桥是否在监听"), &CmdBridgeStatus, false },
	{ 1007, "plugin_info", _T("插件信息"), _T("返回 CAXA 插件版本和构建信息"), &CmdPluginInfo, false },
	{ 1004, "open_dwg", _T("打开 DWG"), _T("在已运行的 CAXA 中打开指定图纸文件"), &CmdOpenDwg, false },
	{ 1005, "auto_dim", _T("自动标注"), _T("对选中的直线标长度、对圆标直径及到图形左下角的距离（同命令 AutoDim）"), &CmdAutoDimension, true },
	{ 1006, "read_selected_geometry", _T("读取线段圆弧"), _T("读取当前选中的直线/圆弧及长度，返回可用于标注匹配的几何记录"), &CmdReadSelectedGeometry, true },
};

static const int kDefaultPort = 8791;
static const int kMaxPortAttempts = 10;
static SOCKET g_listenSocket = INVALID_SOCKET;
static volatile bool g_running = false;
static volatile bool g_stopping = false;
static volatile int g_listenPort = 0;
static HANDLE g_acceptThread = NULL;
static HANDLE g_scheduleThread = NULL;
static bool g_wsaStarted = false;
static volatile bool g_servingHttpRequest = false;

static std::wstring g_commandOutput;
static volatile bool g_commandEntered = false;

static std::string WideToUtf8(const std::wstring& w);

static std::wstring CaxaSharedRuntimeLogPath()
{
	DWORD length = GetEnvironmentVariable(_T("APPDATA"), NULL, 0);
	if (length == 0)
		return std::wstring();

	std::vector<TCHAR> appData((size_t)length);
	if (GetEnvironmentVariable(_T("APPDATA"), &appData[0], length) == 0)
		return std::wstring();

	std::wstring directory = &appData[0];
	if (directory.empty())
		return std::wstring();
	directory += _T("\\SolidWorksAddinStudy");
	CreateDirectory(directory.c_str(), NULL);
	return directory + _T("\\plugin_runtime_log.txt");
}

static void AppendCaxaSharedRuntimeLog(const std::wstring& line)
{
	if (line.empty())
		return;

	const std::wstring path = CaxaSharedRuntimeLogPath();
	const std::string utf8 = WideToUtf8(line + L"\r\n");
	if (path.empty() || utf8.empty())
		return;

	HANDLE file = CreateFile(
		path.c_str(),
		FILE_APPEND_DATA,
		FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
		NULL,
		OPEN_ALWAYS,
		FILE_ATTRIBUTE_NORMAL,
		NULL);
	if (file == INVALID_HANDLE_VALUE)
		return;

	DWORD written = 0;
	WriteFile(file, utf8.data(), (DWORD)utf8.size(), &written, NULL);
	CloseHandle(file);
}

void MyCaxaClearCommandOutput()
{
	g_commandOutput.clear();
	g_commandEntered = false;
}

void MyCaxaMarkCommandEntered()
{
	g_commandEntered = true;
}

void MyCaxaBridgeTrace(const TCHAR* fmt, ...)
{
	if (!fmt)
		return;
	TCHAR buf[2048];
	va_list args;
	va_start(args, fmt);
	_vstprintf_s(buf, _countof(buf), fmt, args);
	va_end(args);
	OutputDebugString(_T("[MyCaxa] "));
	OutputDebugString(buf);
	OutputDebugString(_T("\n"));

	SYSTEMTIME st = {};
	GetLocalTime(&st);
	TCHAR sharedBuf[2300] = {};
	_stprintf_s(sharedBuf, _countof(sharedBuf), _T("[%04u-%02u-%02u %02u:%02u:%02u] [CAXA] %s"),
		st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, buf);
	AppendCaxaSharedRuntimeLog(sharedBuf);

	TCHAR logPath[MAX_PATH] = {};
	if (GetTempPath(MAX_PATH, logPath) == 0)
		return;
	_tcscat_s(logPath, _T("mycaxa-bridge.log"));
	FILE* fp = NULL;
	if (_tfopen_s(&fp, logPath, _T("a")) != 0 || !fp)
		return;
	_ftprintf(fp, _T("[%04u-%02u-%02u %02u:%02u:%02u] %s\n"),
		st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, buf);
	fclose(fp);
}

static void MyCaxaAppendCommandOutputLine(const std::wstring& line)
{
	if (line.empty())
		return;
	if (!g_commandOutput.empty())
		g_commandOutput += L"\n";
	g_commandOutput += line;
}

void MyCaxaCmdMsg(const TCHAR* fmt, ...)
{
	if (!fmt)
		return;
	TCHAR buf[4096];
	va_list args;
	va_start(args, fmt);
	_vstprintf_s(buf, _countof(buf), fmt, args);
	va_end(args);
	crxutPrintf(_T("%s"), buf);
	const TCHAR* p = buf;
	while (*p == _T('\n') || *p == _T('\r'))
		++p;
	if (*p)
		MyCaxaAppendCommandOutputLine(p);
}

static void StartCaxaCommandBridge();
static void ShutdownCaxaCommandBridge();
static void PrintBridgeStatus(bool tryProbe);
static void AppCtxEnsureBridgeAndStatus(void* pData);

static const UINT WM_MYCAXA_BRIDGE_EXEC = WM_APP + 0x4D58;
static HWND g_mainHwnd = NULL;
static WNDPROC g_prevMainWndProc = NULL;

static bool IsOnCaxaMainThread()
{
	const DWORD mainId = crxMainThreadId();
	return mainId != 0 && GetCurrentThreadId() == mainId;
}

struct AppContextProcCtx
{
	void (*fn)();
	HANDLE done;
};

static void AppContextProcThunk(void* pData)
{
	AppContextProcCtx* ctx = (AppContextProcCtx*)pData;
	if (ctx && ctx->fn)
		ctx->fn();
	if (ctx && ctx->done)
		SetEvent(ctx->done);
}

static LRESULT CALLBACK BridgeMainWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
	if (msg == WM_MYCAXA_BRIDGE_EXEC)
	{
		AppContextProcCtx* ctx = (AppContextProcCtx*)lParam;
		if (ctx && ctx->fn)
			ctx->fn();
		if (ctx && ctx->done)
			SetEvent(ctx->done);
		return 0;
	}
	if (g_prevMainWndProc)
		return CallWindowProc(g_prevMainWndProc, hwnd, msg, wParam, lParam);
	return DefWindowProc(hwnd, msg, wParam, lParam);
}

static bool EnsureMainWindowHook()
{
	if (g_prevMainWndProc)
		return g_mainHwnd != NULL;
	HWND hwnd = crxMainWnd();
	if (!hwnd)
		return false;
	WNDPROC prev = (WNDPROC)SetWindowLongPtr(hwnd, GWLP_WNDPROC, (LONG_PTR)BridgeMainWndProc);
	if (!prev)
		return false;
	g_mainHwnd = hwnd;
	g_prevMainWndProc = prev;
	return true;
}

static void UninstallMainWindowHook()
{
	if (g_mainHwnd && g_prevMainWndProc)
	{
		SetWindowLongPtr(g_mainHwnd, GWLP_WNDPROC, (LONG_PTR)g_prevMainWndProc);
		g_prevMainWndProc = NULL;
		g_mainHwnd = NULL;
	}
}

static bool DispatchProcOnMainThread(void (*handler)(), DWORD waitMs)
{
	UNREFERENCED_PARAMETER(waitMs);
	if (!handler)
		return false;
	if (IsOnCaxaMainThread())
	{
		handler();
		return true;
	}

	if (EnsureMainWindowHook() && g_mainHwnd)
	{
		AppContextProcCtx ctx = {};
		ctx.fn = handler;
		ctx.done = NULL;
		MyCaxaBridgeTrace(_T("DispatchProcOnMainThread: SendMessage hwnd=%p"), g_mainHwnd);
		SendMessage(g_mainHwnd, WM_MYCAXA_BRIDGE_EXEC, 0, (LPARAM)&ctx);
		return true;
	}

	CRxApDocManager* dm = crxDocManagerPtr();
	if (!dm)
	{
		MyCaxaBridgeTrace(_T("DispatchProcOnMainThread: 无 DocManager 且无主窗口"));
		return false;
	}

	AppContextProcCtx ctx = {};
	ctx.fn = handler;
	ctx.done = NULL;
	dm->executeInApplicationContext(AppContextProcThunk, &ctx);
	return true;
}

static bool RunHandlerOnMainThread(void (*handler)())
{
	return DispatchProcOnMainThread(handler, 0);
}

static void AppCtxEnsureBridgeAndStatusFn()
{
	AppCtxEnsureBridgeAndStatus(NULL);
}

static void AppCtxEnsureBridgeAndStatus(void* pData)
{
	UNREFERENCED_PARAMETER(pData);
	if (!g_running)
		StartCaxaCommandBridge();
	PrintBridgeStatus(true);
}

static void ScheduleBridgeStatusOnMainThread()
{
	DispatchProcOnMainThread(AppCtxEnsureBridgeAndStatusFn, 0);
}

static void LogBridgeError(const TCHAR* step, int wsaErr)
{
	if (!IsOnCaxaMainThread())
		return;
	crxutPrintf(_T("\n[MyCaxa] %s 失败 (WSAGetLastError=%d)。"), step, wsaErr);
}

static bool TcpProbeLocalhost(int port)
{
	SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
	if (s == INVALID_SOCKET)
		return false;
	sockaddr_in addr = {};
	addr.sin_family = AF_INET;
	addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
	addr.sin_port = htons((u_short)port);
	const bool ok = (connect(s, (sockaddr*)&addr, sizeof(addr)) == 0);
	closesocket(s);
	return ok;
}

static std::string WideToUtf8(const std::wstring& w)
{
	if (w.empty())
		return std::string();
	const int len = WideCharToMultiByte(
		CP_UTF8, 0, w.c_str(), (int)w.size(), NULL, 0, NULL, NULL);
	if (len <= 0)
		return std::string();
	std::string out((size_t)len, '\0');
	WideCharToMultiByte(
		CP_UTF8, 0, w.c_str(), (int)w.size(), &out[0], len, NULL, NULL);
	return out;
}

static std::wstring Utf8ToWide(const std::string& s)
{
	if (s.empty())
		return std::wstring();
	const int len = MultiByteToWideChar(
		CP_UTF8, 0, s.c_str(), (int)s.size(), NULL, 0);
	if (len <= 0)
		return std::wstring();
	std::wstring out((size_t)len, L'\0');
	MultiByteToWideChar(
		CP_UTF8, 0, s.c_str(), (int)s.size(), &out[0], len);
	return out;
}

static void JsonEscapeAppend(const std::string& in, std::string& out)
{
	for (size_t i = 0; i < in.size(); ++i)
	{
		const char c = in[i];
		switch (c)
		{
		case '\\': out += "\\\\"; break;
		case '"': out += "\\\""; break;
		case '\n': out += "\\n"; break;
		case '\r': out += "\\r"; break;
		case '\t': out += "\\t"; break;
		default: out += c; break;
		}
	}
}

static std::string ExtractJsonString(const std::string& json, const char* key)
{
	const std::string pat = std::string("\"") + key + "\"";
	const size_t pos = json.find(pat);
	if (pos == std::string::npos)
		return std::string();
	size_t i = pos + pat.size();
	while (i < json.size() && (json[i] == ' ' || json[i] == ':' || json[i] == '\t'))
		++i;
	if (i >= json.size() || json[i] != '"')
		return std::string();
	++i;
	std::string val;
	while (i < json.size())
	{
		const char c = json[i++];
		if (c == '\\' && i < json.size())
		{
			val += json[i++];
			continue;
		}
		if (c == '"')
			break;
		val += c;
	}
	return val;
}

static std::string ExtractJsonAction(const std::string& json)
{
	std::string a = ExtractJsonString(json, "action");
	for (size_t i = 0; i < a.size(); ++i)
	{
		if (a[i] >= 'A' && a[i] <= 'Z')
			a[i] = (char)(a[i] - 'A' + 'a');
	}
	return a;
}

static bool ExtractJsonStringArray(const std::string& json, const char* key, std::vector<std::wstring>& out)
{
	out.clear();
	const std::string pat = std::string("\"") + key + "\"";
	const size_t pos = json.find(pat);
	if (pos == std::string::npos)
		return false;
	size_t i = pos + pat.size();
	while (i < json.size() && (json[i] == ' ' || json[i] == ':' || json[i] == '\t'))
		++i;
	if (i >= json.size() || json[i] != '[')
		return false;
	++i;
	while (i < json.size())
	{
		while (i < json.size() && (json[i] == ' ' || json[i] == '\t' || json[i] == ','))
			++i;
		if (i >= json.size() || json[i] == ']')
			break;
		if (json[i] != '"')
		{
			++i;
			continue;
		}
		++i;
		std::string val;
		while (i < json.size())
		{
			const char c = json[i++];
			if (c == '\\' && i < json.size())
			{
				val += json[i++];
				continue;
			}
			if (c == '"')
				break;
			val += c;
		}
		if (!val.empty())
			out.push_back(Utf8ToWide(val));
	}
	return !out.empty();
}

struct BridgeExecuteCtx
{
	const BridgeApiDef* api;
	std::vector<std::wstring> objectIds;
};

static BridgeExecuteCtx g_executeCtx = {};
static std::wstring g_pendingOpenFilePath;
static CDraft::ErrorStatus g_pendingOpenDocResult = CDraft::eInvalidInput;

// 同步打开回调：仅应在应用上下文中执行（executeInApplicationContext 包装用）
static void BridgeAppCtxOpenDwgFn(void* /*pData*/)
{
	CRxApDocManager* dm = crxDocManagerPtr();
	g_pendingOpenDocResult = (dm && !g_pendingOpenFilePath.empty())
		? dm->appContextOpenDocument(g_pendingOpenFilePath.c_str())
		: CDraft::eInvalidInput;
}

static const TCHAR* BridgeApiCrxCommandName(const BridgeApiDef* api)
{
	if (!api)
		return NULL;
	if (_stricmp(api->action, "cross_center") == 0)
		return _T("CrossCenter");
	if (_stricmp(api->action, "cluster_obb") == 0)
		return _T("ClusterObb");
	if (_stricmp(api->action, "auto_dim") == 0)
		return _T("AutoDim");
	if (_stricmp(api->action, "read_selected_geometry") == 0)
		return _T("ReadSelectedGeometry");
	return NULL;
}

/** 与命令行输入 CrossCenter 相同：sendStringToExecute + CRX_CMD_USEPICKSET。 */
static bool SendBridgeCrxCommand(const BridgeApiDef* api)
{
	const TCHAR* cmd = BridgeApiCrxCommandName(api);
	if (!cmd)
		return false;

	CRxApDocManager* dm = crxDocManagerPtr();
	if (!dm)
	{
		MyCaxaCmdMsg(_T("\n无法访问 CAXA 文档管理器。"));
		return false;
	}

	CRxApDocument* doc = dm->mdiActiveDocument();
	if (!doc)
	{
		MyCaxaCmdMsg(_T("\n无活动文档，请先打开图纸。"));
		return false;
	}

	dm->activateDocument(doc, true);
	AllowSetForegroundWindow(ASFW_ANY);
	HWND hwnd = crxMainWnd();
	if (hwnd)
	{
		ShowWindow(hwnd, SW_RESTORE);
		SetForegroundWindow(hwnd);
	}

	TCHAR line[64] = {};
	_stprintf_s(line, _T("%s\n"), cmd);
	MyCaxaClearCommandOutput();
	MyCaxaSetBridgeHttpInvocation(false);
	MyCaxaClearBridgeSelectionHandles();
	MyCaxaBridgeTrace(_T("sendStringToExecute: %s"), line);

	if (dm->sendStringToExecute(doc, line, true, false, false) != CDraft::eOk)
	{
		MyCaxaCmdMsg(_T("\n无法向 CAXA 发送命令 %s。"), cmd);
		return false;
	}
	return true;
}

/** 须在 CAXA 主线程调用：泵送消息直至 CRX 命令写入 g_commandOutput。 */
static bool WaitForBridgeCommandOutputWithPump(DWORD timeoutMs)
{
	const DWORD deadline = GetTickCount() + timeoutMs;
	while (GetTickCount() < deadline)
	{
		if (!g_commandOutput.empty())
			return true;
		MSG msg = {};
		while (PeekMessage(&msg, NULL, 0, 0, PM_REMOVE))
		{
			TranslateMessage(&msg);
			DispatchMessage(&msg);
		}
		Sleep(10);
	}
	MyCaxaBridgeTrace(_T("WaitForBridgeCommandOutput: 超时"));
	MyCaxaCmdMsg(_T("\n命令执行超时。若已弹出选集提示，请在 CAXA 窗口中点选图元。"));
	return false;
}

static void BridgeExecuteOnMainThreadFn()
{
	if (!g_executeCtx.api || !g_executeCtx.api->handler)
		return;

	if (!g_executeCtx.objectIds.empty())
	{
		MyCaxaSetBridgeHttpInvocation(true);
		MyCaxaClearBridgeSelectionHandles();
		MyCaxaSetBridgeSelectionHandles(g_executeCtx.objectIds);
		g_executeCtx.api->handler();
		MyCaxaClearBridgeSelectionHandles();
		MyCaxaSetBridgeHttpInvocation(false);
		return;
	}

	if (g_executeCtx.api->needsSelection && BridgeApiCrxCommandName(g_executeCtx.api))
	{
		MyCaxaBridgeTrace(
			_T("BridgeExecute: 无 objectIds，sendStringToExecute %S"),
			g_executeCtx.api->action);
		if (SendBridgeCrxCommand(g_executeCtx.api))
			WaitForBridgeCommandOutputWithPump(120000);
		return;
	}

	MyCaxaSetBridgeHttpInvocation(false);
	g_executeCtx.api->handler();
}

static std::string BuildListCommandsJson()
{
	std::string body = "{\"success\":true,\"message\":\"ok\",\"commands\":[";
	for (size_t i = 0; i < sizeof(kApis) / sizeof(kApis[0]); ++i)
	{
		if (i > 0)
			body += ",";
		const BridgeApiDef& a = kApis[i];
		std::string action = a.action;
		std::string label = WideToUtf8(std::wstring(a.label));
		std::string tip = WideToUtf8(std::wstring(a.tooltip));
		body += "{\"id\":";
		body += std::to_string(a.id);
		body += ",\"name\":\"";
		JsonEscapeAppend(action, body);
		body += "\",\"localizedName\":\"";
		JsonEscapeAppend(label, body);
		body += "\",\"tooltip\":\"";
		JsonEscapeAppend(tip, body);
		body += "\"}";
	}
	body += "]}";
	return body;
}

static const BridgeApiDef* FindApiByAction(const std::string& action)
{
	if (action.empty())
		return NULL;
	for (size_t i = 0; i < sizeof(kApis) / sizeof(kApis[0]); ++i)
	{
		if (_stricmp(action.c_str(), kApis[i].action) == 0)
			return &kApis[i];
	}
	return NULL;
}

/** 兼容旧版 execute_command + CrossCenter / GCrossCenter 等 CRX 命令名。 */
static const BridgeApiDef* FindApiByLegacyName(const std::wstring& name)
{
	if (name.empty())
		return NULL;
	if (_wcsicmp(name.c_str(), _T("cross_center")) == 0
		|| _wcsicmp(name.c_str(), _T("CrossCenter")) == 0
		|| _wcsicmp(name.c_str(), _T("GCrossCenter")) == 0)
		return &kApis[0];
	if (_wcsicmp(name.c_str(), _T("cluster_obb")) == 0
		|| _wcsicmp(name.c_str(), _T("ClusterObb")) == 0
		|| _wcsicmp(name.c_str(), _T("GClusterObb")) == 0)
		return &kApis[1];
	if (_wcsicmp(name.c_str(), _T("auto_dim")) == 0
		|| _wcsicmp(name.c_str(), _T("AutoDim")) == 0
		|| _wcsicmp(name.c_str(), _T("GAutoDim")) == 0)
		return &kApis[4];
	if (_wcsicmp(name.c_str(), _T("bridge_status")) == 0
		|| _wcsicmp(name.c_str(), _T("BridgeStatus")) == 0
		|| _wcsicmp(name.c_str(), _T("GBridgeStatus")) == 0)
		return &kApis[2];
	return NULL;
}

static std::string ExecuteBridgeApi(const BridgeApiDef* api, const std::string& json, const char* logLabel)
{
	if (!api || !api->handler)
		return "{\"success\":false,\"message\":\"未找到 API\"}";

	std::vector<std::wstring> objectIds;
	ExtractJsonStringArray(json, "objectIds", objectIds);

	std::string filePathUtf8 = ExtractJsonString(json, "filePath");
	if (filePathUtf8.empty())
		filePathUtf8 = ExtractJsonString(json, "path");
	if (_stricmp(api->action, "open_dwg") == 0)
	{
		if (filePathUtf8.empty())
			return "{\"success\":false,\"message\":\"filePath 不能为空\"}";
		g_pendingOpenFilePath = Utf8ToWide(filePathUtf8);
	}
	else
	{
		g_pendingOpenFilePath.clear();
	}

	MyCaxaClearCommandOutput();
	MyCaxaClearBridgeSelectionHandles();

	MyCaxaBridgeTrace(
		_T("bridge api %S: needsSelection=%d objectIds=%u"),
		logLabel ? logLabel : api->action,
		api->needsSelection ? 1 : 0,
		(unsigned)objectIds.size());

	bool executed = false;
	if (api->needsSelection)
	{
		g_executeCtx.api = api;
		g_executeCtx.objectIds = objectIds;
		executed = RunHandlerOnMainThread(BridgeExecuteOnMainThreadFn);
		g_executeCtx.api = NULL;
		g_executeCtx.objectIds.clear();
	}
	else
	{
		executed = RunHandlerOnMainThread(api->handler);
	}

	MyCaxaClearBridgeSelectionHandles();

	if (!executed)
	{
		std::string fail = "{\"success\":false,\"message\":\"无法执行（";
		JsonEscapeAppend(logLabel ? logLabel : api->action, fail);
		fail += "）。请确认 CAXA 已打开图纸，并查看 TEMP 目录下 mycaxa-bridge.log\"}";
		return fail;
	}
	const std::string output = WideToUtf8(g_commandOutput);
	MyCaxaBridgeTrace(
		_T("bridge api %S completed outputChars=%u"),
		logLabel ? logLabel : api->action,
		(unsigned)output.size());
	const bool selectionFailed =
		output.find("未选择对象") != std::string::npos
		|| output.find("无法根据 objectIds") != std::string::npos;
	if (selectionFailed)
	{
		std::string fail = "{\"success\":false,\"message\":\"";
		JsonEscapeAppend(output.empty() ? "未选择对象。" : output, fail);
		fail += "\"";
		if (!output.empty())
		{
			fail += ",\"output\":\"";
			JsonEscapeAppend(output, fail);
			fail += "\"";
		}
		fail += "}";
		return fail;
	}
	if (_stricmp(api->action, "open_dwg") == 0)
	{
		const bool openFailed =
			output.find("打开失败") != std::string::npos
			|| output.find("文件不存在") != std::string::npos
			|| output.find("未指定文件路径") != std::string::npos
			|| output.find("无法访问 CAXA 文档管理器") != std::string::npos;
		if (openFailed)
		{
			std::string fail = "{\"success\":false,\"message\":\"";
			JsonEscapeAppend(output.empty() ? "打开 DWG 失败。" : output, fail);
			fail += "\"";
			if (!output.empty())
			{
				fail += ",\"output\":\"";
				JsonEscapeAppend(output, fail);
				fail += "\"";
			}
			fail += "}";
			return fail;
		}
	}
	if (api->needsSelection && output.empty())
	{
		return "{\"success\":false,\"message\":\"命令未产生输出，可能未选择对象或选集无效。请在 CAXA 中预选图元、交互点选，或在 JSON 中传入 objectIds。\"}";
	}

	std::string msg = "{\"success\":true,\"message\":\"";
	if (!output.empty())
		JsonEscapeAppend(output, msg);
	else
	{
		msg += "已执行: ";
		JsonEscapeAppend(api->action, msg);
	}
	msg += "\"";
	if (!output.empty())
	{
		msg += ",\"output\":\"";
		JsonEscapeAppend(output, msg);
		msg += "\"";
	}
	msg += "}";
	return msg;
}

static std::string HandleBridgeJson(const std::string& json)
{
	const std::string action = ExtractJsonAction(json);
	if (action == "ping")
		return "{\"success\":true,\"message\":\"pong\"}";
	if (action == "list_commands")
		return BuildListCommandsJson();
	if (action == "shutdown")
	{
		// caxa_loader 热重载前调用：彻底关闭本桥（含延迟启动线程），返回后即可安全 CRXUNLOAD。
		ShutdownCaxaCommandBridge();
		return "{\"success\":true,\"message\":\"命令桥已关闭，可安全卸载插件\"}";
	}

	const BridgeApiDef* api = FindApiByAction(action);
	if (api)
		return ExecuteBridgeApi(api, json, api->action);

	if (action == "execute_command")
	{
		const std::string cmd = ExtractJsonString(json, "commandName");
		if (cmd.empty())
			return "{\"success\":false,\"message\":\"commandName 不能为空\"}";
		api = FindApiByLegacyName(Utf8ToWide(cmd));
		if (!api)
			return "{\"success\":false,\"message\":\"未找到命令或 API\"}";
		return ExecuteBridgeApi(api, json, cmd.c_str());
	}
	return "{\"success\":false,\"message\":\"未知 action\"}";
}

static bool SendAll(SOCKET s, const char* data, int len)
{
	int sent = 0;
	while (sent < len)
	{
		const int n = send(s, data + sent, len - sent, 0);
		if (n <= 0)
			return false;
		sent += n;
	}
	return true;
}

static void WriteHttpJson(SOCKET client, int code, const std::string& jsonBody)
{
	const std::string status = (code == 200) ? "200 OK" : "400 Bad Request";
	std::string hdr = "HTTP/1.1 " + status + "\r\n";
	hdr += "Content-Type: application/json; charset=utf-8\r\n";
	hdr += "Access-Control-Allow-Origin: *\r\n";
	hdr += "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n";
	hdr += "Access-Control-Allow-Headers: Content-Type\r\n";
	hdr += "Content-Length: " + std::to_string(jsonBody.size()) + "\r\n";
	hdr += "Connection: close\r\n\r\n";
	SendAll(client, hdr.c_str(), (int)hdr.size());
	SendAll(client, jsonBody.c_str(), (int)jsonBody.size());
}

static void WriteCorsPreflight(SOCKET client)
{
	const char* resp =
		"HTTP/1.1 204 No Content\r\n"
		"Access-Control-Allow-Origin: *\r\n"
		"Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n"
		"Access-Control-Allow-Headers: Content-Type\r\n"
		"Content-Length: 0\r\n"
		"Connection: close\r\n\r\n";
	SendAll(client, resp, (int)strlen(resp));
}

static size_t ParseContentLengthHeader(const std::string& headerBlock)
{
	size_t pos = 0;
	while (pos < headerBlock.size())
	{
		const size_t lineEnd = headerBlock.find("\r\n", pos);
		if (lineEnd == std::string::npos)
			break;
		const std::string line = headerBlock.substr(pos, lineEnd - pos);
		pos = lineEnd + 2;
		if (line.empty())
			break;

		const size_t colon = line.find(':');
		if (colon == std::string::npos)
			continue;

		std::string name = line.substr(0, colon);
		for (size_t i = 0; i < name.size(); ++i)
		{
			if (name[i] >= 'A' && name[i] <= 'Z')
				name[i] = (char)(name[i] - 'A' + 'a');
		}
		if (name != "content-length")
			continue;

		size_t j = colon + 1;
		while (j < line.size() && (line[j] == ' ' || line[j] == '\t'))
			++j;
		return (size_t)atoi(line.c_str() + j);
	}
	return 0;
}

static bool ReadHttpRequest(SOCKET client, std::string& method, std::string& path, std::string& body)
{
	std::vector<char> buf;
	buf.reserve(64 * 1024);
	char chunk[4096];
	for (;;)
	{
		const int n = recv(client, chunk, sizeof(chunk), 0);
		if (n <= 0)
			return false;
		buf.insert(buf.end(), chunk, chunk + n);
		if (buf.size() > 32 * 1024 * 1024)
			return false;
		if (buf.size() >= 4)
		{
			for (size_t i = 3; i < buf.size(); ++i)
			{
				if (buf[i - 3] == '\r' && buf[i - 2] == '\n'
					&& buf[i - 1] == '\r' && buf[i] == '\n')
				{
					goto headers_done;
				}
			}
		}
	}
headers_done:;

	size_t hdrEndPos = 0;
	for (size_t i = 3; i < buf.size(); ++i)
	{
		if (buf[i - 3] == '\r' && buf[i - 2] == '\n'
			&& buf[i - 1] == '\r' && buf[i] == '\n')
		{
			hdrEndPos = i + 1;
			break;
		}
	}
	if (hdrEndPos < 4)
		return false;

	const std::string headerBlock(buf.begin(), buf.begin() + (ptrdiff_t)(hdrEndPos - 4));
	const size_t lineEnd = headerBlock.find("\r\n");
	if (lineEnd == std::string::npos)
		return false;
	const std::string requestLine = headerBlock.substr(0, lineEnd);
	const size_t sp1 = requestLine.find(' ');
	const size_t sp2 = requestLine.find(' ', sp1 + 1);
	if (sp1 == std::string::npos || sp2 == std::string::npos)
		return false;
	method = requestLine.substr(0, sp1);
	path = requestLine.substr(sp1 + 1, sp2 - sp1 - 1);

	const size_t contentLength = ParseContentLengthHeader(headerBlock);
	const size_t bodyStart = hdrEndPos;
	if (bodyStart <= buf.size())
		body.assign(buf.begin() + (ptrdiff_t)bodyStart, buf.end());
	else
		body.clear();

	while (body.size() < contentLength)
	{
		const int n = recv(client, chunk, sizeof(chunk), 0);
		if (n <= 0)
			break;
		body.append(chunk, chunk + n);
	}
	if (body.size() > contentLength && contentLength > 0)
		body.resize(contentLength);
	return true;
}

static void HandleClient(SOCKET client)
{
	std::string method, path, body;
	if (!ReadHttpRequest(client, method, path, body))
	{
		WriteHttpJson(client, 400, "{\"success\":false,\"message\":\"Bad Request\"}");
		closesocket(client);
		return;
	}

	if (_stricmp(method.c_str(), "OPTIONS") == 0)
	{
		WriteCorsPreflight(client);
		closesocket(client);
		return;
	}

	if (_stricmp(method.c_str(), "GET") == 0
		&& (path == "/" || path == "/health"))
	{
		WriteHttpJson(client, 200, "{\"success\":true,\"message\":\"mycaxa command bridge\"}");
		closesocket(client);
		return;
	}

	if (_stricmp(method.c_str(), "POST") != 0)
	{
		WriteHttpJson(client, 405, "{\"success\":false,\"message\":\"仅支持 POST\"}");
		closesocket(client);
		return;
	}

	if (path != "/" && _stricmp(path.c_str(), "/api/caxa-command-bridge") != 0)
	{
		WriteHttpJson(client, 404, "{\"success\":false,\"message\":\"未知路径\"}");
		closesocket(client);
		return;
	}

	if (body.empty())
	{
		WriteHttpJson(client, 400, "{\"success\":false,\"message\":\"请求体为空\"}");
		closesocket(client);
		return;
	}

	const std::string resp = [&]() {
		g_servingHttpRequest = true;
		const std::string r = HandleBridgeJson(body);
		g_servingHttpRequest = false;
		return r;
	}();
	WriteHttpJson(client, 200, resp);
	closesocket(client);
}

static DWORD WINAPI AcceptLoop(LPVOID)
{
	while (g_running)
	{
		sockaddr_in addr = {};
		int addrLen = sizeof(addr);
		const SOCKET client = accept(g_listenSocket, (sockaddr*)&addr, &addrLen);
		if (client == INVALID_SOCKET)
		{
			if (!g_running)
				break;
			Sleep(50);
			continue;
		}
		HandleClient(client);
	}
	return 0;
}

static int ResolveBridgeBasePort()
{
	const TCHAR* env = _tgetenv(_T("MY_CAXA_BRIDGE_HTTP_PORT"));
	if (!env || !*env)
		return kDefaultPort;
	const int p = _ttoi(env);
	return p > 0 && p <= 65535 ? p : kDefaultPort;
}

static void PrintBridgeStatus(bool tryProbe)
{
	if (!IsOnCaxaMainThread())
		return;
	if (g_running && g_listenPort > 0)
	{
		if (tryProbe)
		{
			const bool probe = TcpProbeLocalhost(g_listenPort);
			crxutPrintf(
				_T("\n[MyCaxa] 命令桥: 运行中, 端口 %d, 本机探测 %s, URL http://127.0.0.1:%d/"),
				g_listenPort,
				probe ? _T("成功") : _T("失败"),
				g_listenPort);
		}
		else
		{
			crxutPrintf(
				_T("\n[MyCaxa] 命令桥: 运行中, 端口 %d, URL http://127.0.0.1:%d/"),
				g_listenPort,
				g_listenPort);
		}
		return;
	}
	crxutPrintf(
		_T("\n[MyCaxa] 命令桥: 未运行。请确认已 CRXLOAD 最新 mycaxa.crx；")
		_T("端口 %d 是否被占用；可在 CAXA 命令行再执行 BridgeStatus。"),
		ResolveBridgeBasePort());
	StartCaxaCommandBridge();
}

void CmdBridgeStatus()
{
	PrintBridgeStatus(!g_servingHttpRequest);
}

void CmdPluginInfo()
{
	MyCaxaMarkCommandEntered();
	MyCaxaCmdMsg(_T("\nCAXA_PLUGIN_INFO:{\"name\":\"mycaxa\",\"version\":\"1.0.0.1\",\"build\":\"%hs %hs\"}"), __DATE__, __TIME__);
}

// ---------- open_dwg：同步打开 + 文档验证 ----------

static std::wstring BridgeBasenameLower(const CxCHAR* name)
{
	std::wstring n(name ? name : L"");
	size_t pos = n.find_last_of(L"\\/");
	std::wstring base = (pos == std::wstring::npos) ? n : n.substr(pos + 1);
	for (size_t i = 0; i < base.size(); ++i)
	{
		if (base[i] >= L'A' && base[i] <= L'Z')
			base[i] = base[i] - L'A' + L'a';
	}
	return base;
}

static CRxApDocument* BridgeFindDocByBaseName(CRxApDocManager* dm, const std::wstring& baseLower)
{
	if (!dm)
		return NULL;
	CRxApDocumentIterator* it = dm->newAcApDocumentIterator();
	if (!it)
		return NULL;
	CRxApDocument* found = NULL;
	for (; !it->done(); it->step())
	{
		CRxApDocument* d = it->document();
		if (d && BridgeBasenameLower(d->fileName()) == baseLower)
		{
			found = d;
			break;
		}
	}
	delete it;
	return found;
}

void CmdOpenDwg()
{
	if (g_pendingOpenFilePath.empty())
	{
		MyCaxaCmdMsg(_T("\n未指定文件路径。"));
		return;
	}

	const std::wstring target = g_pendingOpenFilePath;
	if (GetFileAttributesW(target.c_str()) == INVALID_FILE_ATTRIBUTES)
	{
		MyCaxaCmdMsg(_T("\n文件不存在：%s"), target.c_str());
		return;
	}

	CRxApDocManager* dm = crxDocManagerPtr();
	if (!dm)
	{
		MyCaxaCmdMsg(_T("\n无法访问 CAXA 文档管理器。"));
		return;
	}

	const std::wstring targetBase = BridgeBasenameLower(target.c_str());

	// 目标文档已在打开列表 → 直接激活并算成功（幂等）
	if (BridgeFindDocByBaseName(dm, targetBase) != NULL)
	{
		HWND hwnd = crxMainWnd();
		if (hwnd)
		{
			ShowWindow(hwnd, SW_RESTORE);
			SetForegroundWindow(hwnd);
		}
		MyCaxaCmdMsg(_T("\n已打开：%s"), target.c_str());
		return;
	}

	// 同步打开：appContextOpenDocument 阻塞到打开流程完成，返回后文档应已存在，
	// 避免 sendStringToExecute 异步入队导致"桥返回成功但文件并未打开"。
	CDraft::ErrorStatus es = CDraft::eInvalidInput;
	if (dm->isApplicationContext())
	{
		es = dm->appContextOpenDocument(target.c_str());
	}
	else
	{
		g_pendingOpenFilePath = target;
		g_pendingOpenDocResult = CDraft::eInvalidInput;
		dm->executeInApplicationContext(BridgeAppCtxOpenDwgFn, NULL);
		es = g_pendingOpenDocResult;
	}

	if (es != CDraft::eOk)
	{
		MyCaxaCmdMsg(_T("\n打开失败：%s (错误码 %d)"), target.c_str(), (int)es);
		return;
	}

	// 验证：轮询最多 5 秒，确认文档真的出现在打开列表里
	CRxApDocument* opened = NULL;
	for (int i = 0; i < 20; ++i)
	{
		opened = BridgeFindDocByBaseName(dm, targetBase);
		if (opened)
			break;
		Sleep(250);
	}

	if (!opened)
	{
		MyCaxaCmdMsg(_T("\n打开失败（超时未检测到文档）：%s"), target.c_str());
		return;
	}

	HWND hwnd = crxMainWnd();
	if (hwnd)
	{
		ShowWindow(hwnd, SW_RESTORE);
		SetForegroundWindow(hwnd);
	}

	MyCaxaCmdMsg(_T("\n已打开：%s"), target.c_str());
}

static DWORD WINAPI DelayedBridgeStartThread(LPVOID)
{
	if (g_stopping)
		return 0;
	Sleep(800);
	if (g_stopping)
		return 0;
	ScheduleBridgeStatusOnMainThread();
	Sleep(2500);
	if (!g_running && !g_stopping)
		ScheduleBridgeStatusOnMainThread();
	return 0;
}

void ScheduleCaxaCommandBridgeStart()
{
	g_stopping = false;
	EnsureMainWindowHook();
	StartCaxaCommandBridge();
	if (g_scheduleThread)
		return;
	g_scheduleThread = CreateThread(NULL, 0, DelayedBridgeStartThread, NULL, 0, NULL);
}

bool IsCaxaCommandBridgeRunning()
{
	return g_running != false;
}

int GetCaxaCommandBridgePort()
{
	return g_listenPort;
}

static void StartCaxaCommandBridge()
{
	if (g_running || g_stopping)
		return;

	if (!g_wsaStarted)
	{
		WSADATA wsa = {};
		if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0)
		{
			LogBridgeError(_T("WSAStartup"), WSAGetLastError());
			return;
		}
		g_wsaStarted = true;
	}

	const int basePort = ResolveBridgeBasePort();
	int boundPort = 0;

	for (int attempt = 0; attempt < kMaxPortAttempts; ++attempt)
	{
		const int port = basePort + attempt;
		g_listenSocket = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
		if (g_listenSocket == INVALID_SOCKET)
		{
			LogBridgeError(_T("socket"), WSAGetLastError());
			return;
		}

		BOOL reuse = TRUE;
		setsockopt(g_listenSocket, SOL_SOCKET, SO_REUSEADDR, (char*)&reuse, sizeof(reuse));

		sockaddr_in bindAddr = {};
		bindAddr.sin_family = AF_INET;
		bindAddr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
		bindAddr.sin_port = htons((u_short)port);

		if (bind(g_listenSocket, (sockaddr*)&bindAddr, sizeof(bindAddr)) == 0
			&& listen(g_listenSocket, SOMAXCONN) == 0)
		{
			boundPort = port;
			break;
		}

		const int err = WSAGetLastError();
		closesocket(g_listenSocket);
		g_listenSocket = INVALID_SOCKET;
		if (attempt == 0)
			LogBridgeError(_T("bind/listen"), err);
	}

	if (boundPort <= 0 || g_listenSocket == INVALID_SOCKET)
	{
		if (IsOnCaxaMainThread())
		{
			crxutPrintf(
				_T("\n[MyCaxa] 命令桥启动失败：端口 %d-%d 均不可用。请关闭占用进程或设置 MY_CAXA_BRIDGE_HTTP_PORT。"),
				basePort,
				basePort + kMaxPortAttempts - 1);
		}
		return;
	}

	g_running = true;
	g_listenPort = boundPort;
	g_acceptThread = CreateThread(NULL, 0, AcceptLoop, NULL, 0, NULL);
	if (!g_acceptThread)
	{
		g_running = false;
		g_listenPort = 0;
		closesocket(g_listenSocket);
		g_listenSocket = INVALID_SOCKET;
		LogBridgeError(_T("CreateThread"), GetLastError());
		return;
	}

	if (IsOnCaxaMainThread())
	{
		crxutPrintf(
			_T("\n[MyCaxa] 命令桥 HTTP 已启动: http://127.0.0.1:%d/ （TS/Electron 请连此端口）"),
			boundPort);
	}
}

void StopCaxaCommandBridge()
{
	// 与 ShutdownCaxaCommandBridge 同序：先置 g_stopping 并等延迟线程完全退出，
	// 再卸主窗口 hook / 关 socket。否则 CRXUNLOAD 后延迟线程仍会在已卸载模块里执行
	// （含 EnsureMainWindowHook 把 WNDPROC 重新挂回本模块），造成 0xc0000005 闪退
	// （事件日志表现为“出错模块 mycaxa.crx_unloaded”）。
	if (g_stopping)
		return;
	g_stopping = true;
	g_running = false;

	if (g_scheduleThread)
	{
		WaitForSingleObject(g_scheduleThread, 4000);
		CloseHandle(g_scheduleThread);
		g_scheduleThread = NULL;
	}

	UninstallMainWindowHook();
	if (g_listenSocket != INVALID_SOCKET)
	{
		closesocket(g_listenSocket);
		g_listenSocket = INVALID_SOCKET;
	}
	if (g_acceptThread)
	{
		WaitForSingleObject(g_acceptThread, 3000);
		CloseHandle(g_acceptThread);
		g_acceptThread = NULL;
	}
	g_listenPort = 0;
	if (g_wsaStarted)
	{
		WSACleanup();
		g_wsaStarted = false;
	}
}

/**
 * 热重载专用关停（HTTP action "shutdown" 调用，供 caxa_loader 在 CRXUNLOAD 前使用）：
 * 与 StopCaxaCommandBridge 的区别 ——
 *  1. 先置 g_stopping，防止延迟启动线程（DelayedBridgeStartThread）在关停期间把桥重新拉起；
 *  2. 给 g_scheduleThread 更长的等待（6s），确保它完全退出后再卸载 DLL，避免线程驻留在被卸载的模块里。
 * 注意：由桥自身的 accept 线程调用时，对自身句柄的等待会超时（3s）后继续，属预期行为。
 */
static void ShutdownCaxaCommandBridge()
{
	if (g_stopping)
		return;
	g_stopping = true;
	g_running = false;

	if (g_scheduleThread)
	{
		WaitForSingleObject(g_scheduleThread, 6000);
		CloseHandle(g_scheduleThread);
		g_scheduleThread = NULL;
	}

	if (g_listenSocket != INVALID_SOCKET)
	{
		closesocket(g_listenSocket);
		g_listenSocket = INVALID_SOCKET;
	}
	if (g_acceptThread)
	{
		WaitForSingleObject(g_acceptThread, 3000);
		CloseHandle(g_acceptThread);
		g_acceptThread = NULL;
	}
	UninstallMainWindowHook();
	g_listenPort = 0;
	if (g_wsaStarted)
	{
		WSACleanup();
		g_wsaStarted = false;
	}
}
