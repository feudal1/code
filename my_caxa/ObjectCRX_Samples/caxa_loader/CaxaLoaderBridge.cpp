// CaxaLoaderBridge.cpp — caxa_loader 常驻壳：HTTP 桥(8798) + reload.request 监视 + CRX 装卸载。
// 设计（对齐 SW 插件热重载）：
//   - caxa_loader.crx 始终加载，绝不卸载自己；
//   - 业务插件 mycaxa.crx 由本壳通过 CRxDynamicLinker loadModule/unloadModule 切换；
//   - 脚本把新构建拷贝到 x64\<Config>\core\<slotId>\mycaxa.crx，写 active.txt + reload.request；
//   - 本壳监视 reload.request → 先请 mycaxa 命令桥 shutdown（HTTP 8791）→ unload 旧 → load 新。

#include "stdafx.h"
#include "CaxaLoaderBridge.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "crxdocman.h"
#include "cdscodes.h"
#include "crxcmd.h"
#include <winsock2.h>
#include <ws2tcpip.h>
#include <string>
#include <vector>
#include <cstdlib>
#include <cstdio>

#pragma comment(lib, "ws2_32.lib")

static const int kDefaultLoaderPort = 8798;
static const int kMycaxaDefaultPort = 8791;
static const int kMaxPortAttempts = 10;

// ---------- 路径（core 根在 caxa_loader.crx 同目录 \core） ----------
static std::wstring g_coreRoot;
static std::wstring g_activeFilePath;
static std::wstring g_reloadRequestPath;

static std::wstring GetModuleDirectory()
{
	HMODULE h = NULL;
	GetModuleHandleExW(
		GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
		(LPCWSTR)&GetModuleDirectory,
		&h);
	if (!h)
		h = GetModuleHandleW(NULL);
	wchar_t buf[MAX_PATH * 2] = {};
	GetModuleFileNameW(h, buf, _countof(buf));
	std::wstring path(buf);
	const size_t slash = path.find_last_of(L"\\/");
	return slash == std::wstring::npos ? L"." : path.substr(0, slash);
}

static void EnsureCoreRootPaths()
{
	if (!g_coreRoot.empty())
		return;
	g_coreRoot = GetModuleDirectory() + L"\\core";
	CreateDirectoryW(g_coreRoot.c_str(), NULL);
	g_activeFilePath = g_coreRoot + L"\\active.txt";
	g_reloadRequestPath = g_coreRoot + L"\\reload.request";
}

static bool FileExists(const std::wstring& path)
{
	return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES;
}

static std::wstring Utf8ToWide(const std::string& s)
{
	if (s.empty())
		return std::wstring();
	const int len = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), NULL, 0);
	if (len <= 0)
		return std::wstring();
	std::wstring out((size_t)len, L'\0');
	MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), &out[0], len);
	return out;
}

static std::string WideToUtf8(const std::wstring& w)
{
	if (w.empty())
		return std::string();
	const int len = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), NULL, 0, NULL, NULL);
	if (len <= 0)
		return std::string();
	std::string out((size_t)len, '\0');
	WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), &out[0], len, NULL, NULL);
	return out;
}

/** 读取 core\active.txt（slotId）→ core\<slotId>\mycaxa.crx */
static std::wstring ReadActiveCrxPath()
{
	EnsureCoreRootPaths();
	HANDLE f = CreateFileW(
		g_activeFilePath.c_str(),
		GENERIC_READ,
		FILE_SHARE_READ | FILE_SHARE_WRITE,
		NULL,
		OPEN_EXISTING,
		FILE_ATTRIBUTE_NORMAL,
		NULL);
	if (f == INVALID_HANDLE_VALUE)
		return std::wstring();
	char buf[512] = {};
	DWORD read = 0;
	ReadFile(f, buf, sizeof(buf) - 1, &read, NULL);
	CloseHandle(f);
	if (read == 0)
		return std::wstring();
	std::string slot(buf, read);
	while (!slot.empty() && (slot.back() == '\r' || slot.back() == '\n' || slot.back() == ' ' || slot.back() == '\t'))
		slot.pop_back();
	if (slot.empty())
		return std::wstring();
	return g_coreRoot + L"\\" + Utf8ToWide(slot) + L"\\mycaxa.crx";
}

// ---------- 主线程调度（HWND 钩子 + SendMessage，与 mycaxa 桥同款） ----------
static const UINT WM_CAXA_LOADER_EXEC = WM_APP + 0x4D59;
static HWND g_mainHwnd = NULL;
static WNDPROC g_prevMainWndProc = NULL;

static bool IsOnCaxaMainThread()
{
	const DWORD mainId = crxMainThreadId();
	return mainId != 0 && GetCurrentThreadId() == mainId;
}

struct LoaderExecCtx
{
	void (*fn)();
};

static LRESULT CALLBACK LoaderMainWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
	if (msg == WM_CAXA_LOADER_EXEC)
	{
		LoaderExecCtx* ctx = (LoaderExecCtx*)lParam;
		if (ctx && ctx->fn)
			ctx->fn();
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
	WNDPROC prev = (WNDPROC)SetWindowLongPtr(hwnd, GWLP_WNDPROC, (LONG_PTR)LoaderMainWndProc);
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

static void LoaderAppContextThunk(void* pData)
{
	LoaderExecCtx* ctx = (LoaderExecCtx*)pData;
	if (ctx && ctx->fn)
		ctx->fn();
}

/** 在主线程执行 fn；从主线程调用时直接执行，否则经主窗口消息 / DocManager 上下文调度。 */
static bool DispatchOnMainThread(void (*fn)())
{
	if (!fn)
		return false;
	if (IsOnCaxaMainThread())
	{
		fn();
		return true;
	}

	if (EnsureMainWindowHook() && g_mainHwnd)
	{
		LoaderExecCtx ctx = {};
		ctx.fn = fn;
		SendMessage(g_mainHwnd, WM_CAXA_LOADER_EXEC, 0, (LPARAM)&ctx);
		return true;
	}

	CRxApDocManager* dm = crxDocManagerPtr();
	if (!dm)
		return false;
	LoaderExecCtx ctx = {};
	ctx.fn = fn;
	dm->executeInApplicationContext(LoaderAppContextThunk, &ctx);
	return true;
}

// ---------- 端口 ----------
static int ResolveEnvPort(const TCHAR* envName, int defaultPort)
{
	const TCHAR* env = _tgetenv(envName);
	if (!env || !*env)
		return defaultPort;
	const int p = _ttoi(env);
	return p > 0 && p <= 65535 ? p : defaultPort;
}

static int ResolveLoaderPort()
{
	return ResolveEnvPort(_T("MY_CAXA_LOADER_HTTP_PORT"), kDefaultLoaderPort);
}

static int ResolveMycaxaBridgePort()
{
	return ResolveEnvPort(_T("MY_CAXA_BRIDGE_HTTP_PORT"), kMycaxaDefaultPort);
}

// ---------- HTTP 客户端（用于请 mycaxa 桥 shutdown） ----------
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

static bool HttpPostLocalhost(int port, const std::string& path, const std::string& body, std::string& response, int timeoutMs)
{
	response.clear();
	SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
	if (s == INVALID_SOCKET)
		return false;

	u_long nonBlocking = 1;
	ioctlsocket(s, FIONBIO, &nonBlocking);

	sockaddr_in addr = {};
	addr.sin_family = AF_INET;
	addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
	addr.sin_port = htons((u_short)port);
	const int cr = connect(s, (sockaddr*)&addr, sizeof(addr));
	if (cr != 0 && WSAGetLastError() != WSAEWOULDBLOCK && WSAGetLastError() != WSAEINPROGRESS)
	{
		closesocket(s);
		return false;
	}

	fd_set wf;
	FD_ZERO(&wf);
	FD_SET(s, &wf);
	timeval tv = { timeoutMs / 1000, (timeoutMs % 1000) * 1000 };
	if (select(0, NULL, &wf, NULL, &tv) <= 0)
	{
		closesocket(s);
		return false;
	}

	std::string req = "POST " + path + " HTTP/1.1\r\n"
		"Host: 127.0.0.1\r\n"
		"Content-Type: application/json; charset=utf-8\r\n"
		"Content-Length: " + std::to_string(body.size()) + "\r\n"
		"Connection: close\r\n\r\n" + body;
	send(s, req.data(), (int)req.size(), 0);

	u_long blocking = 0;
	ioctlsocket(s, FIONBIO, &blocking);

	char buf[4096];
	for (;;)
	{
		fd_set rf;
		FD_ZERO(&rf);
		FD_SET(s, &rf);
		timeval rtv = { timeoutMs / 1000, (timeoutMs % 1000) * 1000 };
		const int r = select(0, &rf, NULL, NULL, &rtv);
		if (r <= 0)
			break;
		const int n = recv(s, buf, sizeof(buf), 0);
		if (n <= 0)
			break;
		response.append(buf, (size_t)n);
		if (response.find("\r\n\r\n") != std::string::npos && response.size() > 256)
			break; // 拿到响应头 + 部分 body 即可
	}
	closesocket(s);
	return !response.empty();
}

// ---------- JSON 提取 ----------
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

// ---------- 装卸载（必须在主线程执行；CRXLOAD/CRXUNLOAD 与 mycaxa 的 _.OPEN 用法一致） ----------
static std::wstring g_pendingCrxPath;
static std::wstring g_activeCrxPath;
static std::wstring g_lastLoadedCrxPath;

static void UnloadMycaxa()
{
	// CRXUNLOAD 参数为模块名/路径；依次尝试常用形式
	if (crxedCommand(RTSTR, _T("CRXUNLOAD"), RTSTR, _T("mycaxa"), RTNONE) == RTNORM)
		return;
	if (crxedCommand(RTSTR, _T("CRXUNLOAD"), RTSTR, _T("mycaxa.crx"), RTNONE) == RTNORM)
		return;
	if (!g_activeCrxPath.empty() && g_activeCrxPath.size() < 2048)
	{
		TCHAR buf[2048] = {};
		_tcscpy_s(buf, _countof(buf), g_activeCrxPath.c_str());
		crxedCommand(RTSTR, _T("CRXUNLOAD"), RTSTR, buf, RTNONE);
	}
}

static void LoaderUnloadOnMainThreadFn()
{
	UnloadMycaxa();
	crxutPrintf(_T("\n[CaxaLoader] 已发送卸载请求（若未加载过 mycaxa 则无操作）。"));
}

static void LoaderLoadOnMainThreadFn()
{
	if (g_pendingCrxPath.empty())
		return;
	if (g_pendingCrxPath.size() >= 2048)
	{
		crxutPrintf(_T("\n[CaxaLoader] CRX 路径过长，无法加载。"));
		return;
	}
	TCHAR buf[2048] = {};
	_tcscpy_s(buf, _countof(buf), g_pendingCrxPath.c_str());
	const int ret = crxedCommand(RTSTR, _T("CRXLOAD"), RTSTR, buf, RTNONE);
	if (ret == RTNORM)
		g_lastLoadedCrxPath = g_pendingCrxPath;
	crxutPrintf(_T("\n[CaxaLoader] CRXLOAD %s -> %s"), buf, ret == RTNORM ? _T("成功") : _T("失败"));
}

static void LoaderReloadOnMainThreadFn()
{
	// 双触发保护：目标与上次成功加载相同且 mycaxa 桥存活 → 已是最新版本，跳过
	if (!g_lastLoadedCrxPath.empty()
		&& g_lastLoadedCrxPath == g_pendingCrxPath
		&& TcpProbeLocalhost(ResolveMycaxaBridgePort()))
	{
		crxutPrintf(_T("\n[CaxaLoader] 已是最新（%s），跳过热重载。"), g_pendingCrxPath.c_str());
		return;
	}

	// 1) 若 mycaxa 命令桥存活，先请它彻底关闭（shutdown action），避免卸载时线程驻留在被释放的模块
	const int mycaxaPort = ResolveMycaxaBridgePort();
	if (TcpProbeLocalhost(mycaxaPort))
	{
		std::string resp;
		HttpPostLocalhost(mycaxaPort, "/", "{\"action\":\"shutdown\"}", resp, 5000);
		for (int i = 0; i < 30 && TcpProbeLocalhost(mycaxaPort); ++i)
			Sleep(200);
	}

	// 2) 卸载旧 mycaxa
	UnloadMycaxa();

	// 3) 加载新 crx（重试等待 unload 完全生效）
	if (g_pendingCrxPath.empty() || g_pendingCrxPath.size() >= 2048)
	{
		crxutPrintf(_T("\n[CaxaLoader] 热重载失败：无有效 crx 路径。"));
		return;
	}
	TCHAR buf[2048] = {};
	_tcscpy_s(buf, _countof(buf), g_pendingCrxPath.c_str());
	bool ok = false;
	for (int attempt = 0; attempt < 6; ++attempt)
	{
		Sleep(300);
		if (crxedCommand(RTSTR, _T("CRXLOAD"), RTSTR, buf, RTNONE) == RTNORM)
		{
			ok = true;
			break;
		}
	}
	crxutPrintf(_T("\n[CaxaLoader] 热重载%s: %s"), ok ? _T("完成") : _T("失败"), buf);
}

// ---------- HTTP 服务器 ----------
static SOCKET g_listenSocket = INVALID_SOCKET;
static volatile bool g_running = false;
static volatile int g_listenPort = 0;
static HANDLE g_acceptThread = NULL;
static bool g_wsaStarted = false;
static HANDLE g_watchThread = NULL;
static volatile bool g_watchRunning = false;

static void StartCaxaLoaderServer();
static void StopCaxaLoaderServer();

static void JsonEscapeInto(const std::string& in, std::string& out)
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

static std::string BuildStatusJson()
{
	EnsureCoreRootPaths();
	std::string active = WideToUtf8(ReadActiveCrxPath());
	const bool mycaxaAlive = TcpProbeLocalhost(ResolveMycaxaBridgePort());
	std::string json = "{\"success\":true,\"message\":\"caxa_loader 状态\","
		"\"loaderPort\":" + std::to_string(g_listenPort) + ","
		"\"coreRoot\":\"";
	JsonEscapeInto(WideToUtf8(g_coreRoot), json);
	json += "\",\"activeCrx\":\"";
	JsonEscapeInto(active, json);
	json += "\",\"mycaxaBridgeAlive\":" + std::string(mycaxaAlive ? "true" : "false") + "}";
	return json;
}

static std::string HandleBridgeJson(const std::string& json)
{
	const std::string action = ExtractJsonAction(json);
	if (action == "ping")
		return "{\"success\":true,\"message\":\"pong\"}";
	if (action == "status")
		return BuildStatusJson();
	if (action == "plugin_info")
		return "{\"success\":true,\"message\":\"caxa_loader 1.0.0.1 (hot-reload host)\"}";

	if (action == "unload")
	{
		DispatchOnMainThread(LoaderUnloadOnMainThreadFn);
		return "{\"success\":true,\"message\":\"已触发 mycaxa 卸载\"}";
	}

	if (action == "load")
	{
		std::string crxPath = ExtractJsonString(json, "crxPath");
		if (crxPath.empty())
			crxPath = ExtractJsonString(json, "path");
		if (crxPath.empty())
			return "{\"success\":false,\"message\":\"load 需要 crxPath\"}";
		g_pendingCrxPath = Utf8ToWide(crxPath);
		g_activeCrxPath = g_pendingCrxPath;
		DispatchOnMainThread(LoaderLoadOnMainThreadFn);
		return "{\"success\":true,\"message\":\"已触发加载\"}";
	}

	if (action == "reload")
	{
		std::string crxPath = ExtractJsonString(json, "crxPath");
		std::wstring target = crxPath.empty() ? std::wstring() : Utf8ToWide(crxPath);
		if (target.empty())
			target = ReadActiveCrxPath();
		if (target.empty())
			return "{\"success\":false,\"message\":\"未找到 active 槽（先跑 reload-caxa.ps1 部署）\"}";
		g_pendingCrxPath = target;
		g_activeCrxPath = target;
		DispatchOnMainThread(LoaderReloadOnMainThreadFn);
		return "{\"success\":true,\"message\":\"已触发热重载\"}";
	}

	if (action == "execute_command")
	{
		const std::string cmd = ExtractJsonString(json, "commandName");
		if (cmd == "reload" || cmd == "caxa_reload")
			return HandleBridgeJson("{\"action\":\"reload\"}");
		if (cmd == "load")
			return HandleBridgeJson("{\"action\":\"load\",\"crxPath\":\"" + ExtractJsonString(json, "crxPath") + "\"}");
		if (cmd == "unload")
			return HandleBridgeJson("{\"action\":\"unload\"}");
		return "{\"success\":false,\"message\":\"未知命令或 API\"}";
	}

	return "{\"success\":false,\"message\":\"未知 action\"}";
}

// ---------- HTTP 服务器（简化版，对齐 mycaxa 桥实现） ----------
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
		WriteHttpJson(client, 200, "{\"success\":true,\"message\":\"caxa_loader command bridge\"}");
		closesocket(client);
		return;
	}

	if (_stricmp(method.c_str(), "POST") != 0)
	{
		WriteHttpJson(client, 405, "{\"success\":false,\"message\":\"仅支持 POST\"}");
		closesocket(client);
		return;
	}

	if (path != "/" && _stricmp(path.c_str(), "/api/caxa-loader") != 0)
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

	const std::string resp = HandleBridgeJson(body);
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

static void StartCaxaLoaderServer()
{
	if (g_running)
		return;

	if (!g_wsaStarted)
	{
		WSADATA wsa = {};
		if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0)
			return;
		g_wsaStarted = true;
	}

	const int basePort = ResolveLoaderPort();
	int boundPort = 0;
	for (int attempt = 0; attempt < kMaxPortAttempts; ++attempt)
	{
		const int port = basePort + attempt;
		g_listenSocket = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
		if (g_listenSocket == INVALID_SOCKET)
			return;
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
		closesocket(g_listenSocket);
		g_listenSocket = INVALID_SOCKET;
	}

	if (boundPort <= 0 || g_listenSocket == INVALID_SOCKET)
	{
		crxutPrintf(_T("\n[CaxaLoader] 桥启动失败：端口 %d-%d 均不可用（MY_CAXA_LOADER_HTTP_PORT 可改）。"),
			basePort, basePort + kMaxPortAttempts - 1);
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
		return;
	}
}

static void StopCaxaLoaderServer()
{
	g_running = false;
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

// ---------- reload.request 监视线程 ----------
static DWORD WINAPI ReloadWatchThread(LPVOID)
{
	while (g_watchRunning)
	{
		Sleep(400);
		EnsureCoreRootPaths();
		if (!FileExists(g_reloadRequestPath))
			continue;
		DeleteFileW(g_reloadRequestPath.c_str());
		g_pendingCrxPath = ReadActiveCrxPath();
		if (g_pendingCrxPath.empty())
		{
			crxutPrintf(_T("\n[CaxaLoader] 检测到 reload.request 但未找到 active 槽，跳过。"));
			continue;
		}
		g_activeCrxPath = g_pendingCrxPath;
		DispatchOnMainThread(LoaderReloadOnMainThreadFn);
	}
	return 0;
}

// ---------- 对外 ----------
void StartCaxaLoader()
{
	EnsureCoreRootPaths();
	StartCaxaLoaderServer();
	if (g_watchThread)
		return;
	g_watchRunning = true;
	g_watchThread = CreateThread(NULL, 0, ReloadWatchThread, NULL, 0, NULL);
}

void StopCaxaLoader()
{
	g_watchRunning = false;
	if (g_watchThread)
	{
		WaitForSingleObject(g_watchThread, 3000);
		CloseHandle(g_watchThread);
		g_watchThread = NULL;
	}
	StopCaxaLoaderServer();
}

int GetCaxaLoaderPort()
{
	return g_listenPort;
}

void CaxaLoaderStatus()
{
	EnsureCoreRootPaths();
	std::wstring active = ReadActiveCrxPath();
	crxutPrintf(
		_T("\n[CaxaLoader] 桥端口=%d, core 根=%s, active=%s, mycaxa桥=%s"),
		g_listenPort,
		g_coreRoot.c_str(),
		active.empty() ? _T("(无)") : active.c_str(),
		TcpProbeLocalhost(ResolveMycaxaBridgePort()) ? _T("存活") : _T("未运行"));
}
