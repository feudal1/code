// CaxaCommandBridge.cpp — HTTP 命令桥（协议对齐 SW / ptools：POST JSON action）

#include "stdafx.h"
#include "CaxaCommandBridge.h"
#include "MyCaxaCommands.h"
#include "crxutcds.h"
#include <winsock2.h>
#include <ws2tcpip.h>
#include <vector>
#include <string>
#include <cstdlib>

#pragma comment(lib, "ws2_32.lib")

struct BridgeCommandDef
{
	int id;
	const TCHAR* globalName;
	const TCHAR* localizedName;
	const TCHAR* tooltip;
	void (*handler)();
};

const BridgeCommandDef kCommands[] = {
	{ 1001, _T("GCrossCenter"), _T("CrossCenter"), _T("为选中圆绘制中心线"), &CmdCrossCenter },
	{ 1002, _T("GClusterObb"), _T("ClusterObb"), _T("线段聚类并绘制 OBB 包围框"), &CmdClusterObb },
	{ 1003, _T("GBridgeStatus"), _T("BridgeStatus"), _T("检查 HTTP 命令桥是否在监听"), &CmdBridgeStatus },
};

static const int kDefaultPort = 8791;
static const int kMaxPortAttempts = 10;
static SOCKET g_listenSocket = INVALID_SOCKET;
static volatile bool g_running = false;
static volatile int g_listenPort = 0;
static HANDLE g_acceptThread = NULL;
static HANDLE g_scheduleThread = NULL;
static bool g_wsaStarted = false;

static void LogBridgeError(const TCHAR* step, int wsaErr)
{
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

static std::string BuildListCommandsJson()
{
	std::string body = "{\"success\":true,\"message\":\"ok\",\"commands\":[";
	for (size_t i = 0; i < sizeof(kCommands) / sizeof(kCommands[0]); ++i)
	{
		if (i > 0)
			body += ",";
		const BridgeCommandDef& c = kCommands[i];
		std::string g = WideToUtf8(std::wstring(c.globalName));
		std::string l = WideToUtf8(std::wstring(c.localizedName));
		std::string t = WideToUtf8(std::wstring(c.tooltip));
		body += "{\"id\":";
		body += std::to_string(c.id);
		body += ",\"name\":\"";
		JsonEscapeAppend(g, body);
		body += "\",\"localizedName\":\"";
		JsonEscapeAppend(l, body);
		body += "\",\"tooltip\":\"";
		JsonEscapeAppend(t, body);
		body += "\"}";
	}
	body += "]}";
	return body;
}

static const BridgeCommandDef* FindCommand(const std::wstring& name)
{
	if (name.empty())
		return NULL;
	for (size_t i = 0; i < sizeof(kCommands) / sizeof(kCommands[0]); ++i)
	{
		const BridgeCommandDef& c = kCommands[i];
		if (_wcsicmp(name.c_str(), c.globalName) == 0
			|| _wcsicmp(name.c_str(), c.localizedName) == 0)
		{
			return &c;
		}
	}
	return NULL;
}

static std::string HandleBridgeJson(const std::string& json)
{
	const std::string action = ExtractJsonAction(json);
	if (action == "ping")
		return "{\"success\":true,\"message\":\"pong\"}";
	if (action == "list_commands")
		return BuildListCommandsJson();
	if (action == "execute_command")
	{
		const std::string cmd = ExtractJsonString(json, "commandName");
		if (cmd.empty())
			return "{\"success\":false,\"message\":\"commandName 不能为空\"}";
		const BridgeCommandDef* def = FindCommand(Utf8ToWide(cmd));
		if (!def || !def->handler)
			return "{\"success\":false,\"message\":\"未找到命令\"}";
		def->handler();
		std::string msg = "{\"success\":true,\"message\":\"已执行命令: ";
		JsonEscapeAppend(cmd, msg);
		msg += "\"}";
		return msg;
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

	const std::string headers(buf.begin(), buf.end());
	const size_t lineEnd = headers.find("\r\n");
	if (lineEnd == std::string::npos)
		return false;
	const std::string requestLine = headers.substr(0, lineEnd);
	const size_t sp1 = requestLine.find(' ');
	const size_t sp2 = requestLine.find(' ', sp1 + 1);
	if (sp1 == std::string::npos || sp2 == std::string::npos)
		return false;
	method = requestLine.substr(0, sp1);
	path = requestLine.substr(sp1 + 1, sp2 - sp1 - 1);

	size_t contentLength = 0;
	{
		const std::string clKey = "Content-Length:";
		const size_t clPos = headers.find(clKey);
		if (clPos != std::string::npos)
		{
			size_t j = clPos + clKey.size();
			while (j < headers.size() && (headers[j] == ' ' || headers[j] == '\t'))
				++j;
			contentLength = (size_t)atoi(headers.c_str() + j);
		}
	}

	const size_t hdrEnd = headers.find("\r\n\r\n");
	if (hdrEnd == std::string::npos)
		return false;
	const size_t bodyStart = hdrEnd + 4;
	body.assign(headers.begin() + (ptrdiff_t)bodyStart, headers.end());
	while (body.size() < contentLength)
	{
		const int n = recv(client, chunk, sizeof(chunk), 0);
		if (n <= 0)
			break;
		body.append(chunk, chunk + n);
	}
	if (body.size() > contentLength)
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

static int ResolveBridgeBasePort()
{
	const TCHAR* env = _tgetenv(_T("MY_CAXA_BRIDGE_HTTP_PORT"));
	if (!env || !*env)
		return kDefaultPort;
	const int p = _ttoi(env);
	return p > 0 && p <= 65535 ? p : kDefaultPort;
}

static void StartCaxaCommandBridge();

static DWORD WINAPI DelayedBridgeStartThread(LPVOID)
{
	Sleep(800);
	StartCaxaCommandBridge();
	if (!g_running)
	{
		Sleep(2000);
		StartCaxaCommandBridge();
	}
	return 0;
}

void ScheduleCaxaCommandBridgeStart()
{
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

void CmdBridgeStatus()
{
	if (g_running && g_listenPort > 0)
	{
		const bool probe = TcpProbeLocalhost(g_listenPort);
		crxutPrintf(
			_T("\n[MyCaxa] 命令桥: 运行中, 端口 %d, 本机探测 %s, URL http://127.0.0.1:%d/"),
			g_listenPort,
			probe ? _T("成功") : _T("失败"),
			g_listenPort);
		return;
	}
	crxutPrintf(
		_T("\n[MyCaxa] 命令桥: 未运行。请确认已 CRXLOAD 最新 mycaxa.crx；")
		_T("端口 %d 是否被占用；可在 CAXA 命令行再执行 BridgeStatus。"),
		ResolveBridgeBasePort());
	StartCaxaCommandBridge();
}

static void StartCaxaCommandBridge()
{
	if (g_running)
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
		crxutPrintf(
			_T("\n[MyCaxa] 命令桥启动失败：端口 %d-%d 均不可用。请关闭占用进程或设置 MY_CAXA_BRIDGE_HTTP_PORT。"),
			basePort,
			basePort + kMaxPortAttempts - 1);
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

	crxutPrintf(
		_T("\n[MyCaxa] 命令桥 HTTP 已启动: http://127.0.0.1:%d/ （TS/Electron 请连此端口）"),
		boundPort);
}

void StopCaxaCommandBridge()
{
	g_running = false;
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
	if (g_scheduleThread)
	{
		WaitForSingleObject(g_scheduleThread, 1000);
		CloseHandle(g_scheduleThread);
		g_scheduleThread = NULL;
	}
	g_listenPort = 0;
	if (g_wsaStarted)
	{
		WSACleanup();
		g_wsaStarted = false;
	}
}
