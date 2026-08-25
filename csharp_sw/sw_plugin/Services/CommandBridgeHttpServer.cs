using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 本机 HTTP 上的命令桥（与工具栏 <see cref="SwToolbarEnqueueClient"/> 同为 HTTP，便于浏览器经 chat-proxy 转发）。
    /// 使用 <see cref="TcpListener"/> 绑定回环地址，避免 <see cref="HttpListener"/> 的 URL ACL 配置问题。
    /// </summary>
    internal sealed class CommandBridgeHttpServer : IDisposable
    {
        private const int MaxBodyBytes = 32 * 1024 * 1024;

        private static readonly object ToolbarQueueLock = new object();
        private static readonly List<string> ToolbarQueue = new List<string>();

        /// <summary>
        /// 直接写入与 HTTP <c>POST /api/sw-command-drain</c> 相同的内存队列（供插件进程内调用，避免回环 HTTP 异步丢失）。
        /// </summary>
        internal static void EnqueueToolbarName(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return;
            }

            string name = displayName.Trim();

            // 纯本地 UI / 详细过程日志不写入 AI 对话窗口（避免污染对话上下文）
            if (ShouldSuppressAiChatWindowLog(name))
            {
                return;
            }

            lock (ToolbarQueueLock)
            {
                ToolbarQueue.Add(name);
            }
        }

        private static readonly HashSet<string> AiChatWindowSuppressedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "open_part_folder_menu",
            "opendwg",
            "sw_cmd_1006",
            "new_drw_menu",
            "register_mate_annotation",
            "register_mate_annotations",
            "register_all_mate_annotations",
            "标注配合",
            "sw_cmd_1059",
            "query_plugin_logs",
            "list_plugin_logs",
        };

        /// <summary>
        /// 不显示到 AI 对话窗口的命令（[SolidWorks 插件] … 行）：纯本地 UI 动作，或过程日志已写入 plugin_logs.db。
        /// </summary>
        private static bool ShouldSuppressAiChatWindowLog(string commandName)
        {
            string baseName = commandName.Split('|')[0].Trim();
            return AiChatWindowSuppressedCommands.Contains(baseName);
        }

        private readonly TcpListener _listener;
        private readonly Func<BridgeRequest, BridgeResponse> _handler;
        private Thread? _acceptThread;
        private volatile bool _running;

        public CommandBridgeHttpServer(int port, Func<BridgeRequest, BridgeResponse> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _handler = handler;
        }

        public void Start()
        {
            if (_running)
            {
                return;
            }

            _running = true;
            _listener.Start();
            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = "SW-CommandBridgeHttp"
            };
            _acceptThread.Start();
            int p = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Debug.WriteLine($"命令桥接 HTTP 已启动: http://127.0.0.1:{p}/");
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            try
            {
                _listener.Stop();
            }
            catch
            {
                // ignore
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleClientSafe(client));
                }
                catch (SocketException)
                {
                    if (!_running)
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"HTTP 桥接 Accept 异常: {ex.Message}");
                }
            }
        }

        private void HandleClientSafe(TcpClient client)
        {
            try
            {
                HandleClient(client);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"HTTP 桥接处理连接异常: {ex.Message}");
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                stream.ReadTimeout = 120_000;
                stream.WriteTimeout = 120_000;

                if (!TryReadHttpRequest(stream, out string? method, out string? path, out byte[]? body))
                {
                    WriteText(stream, 400, "Bad Request", "text/plain");
                    return;
                }

                if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    WriteCorsPreflight(stream);
                    return;
                }

                string pTrim = path ?? "/";
                int qmEarly = pTrim.IndexOf('?');
                if (qmEarly >= 0)
                {
                    pTrim = pTrim.Substring(0, qmEarly);
                }

                if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(pTrim, "/api/sw-plugin-log", StringComparison.OrdinalIgnoreCase))
                {
                    WritePlainTextUtf8(stream, PluginRuntimeLog.ReadUtf8Tail());
                    return;
                }

                if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(pTrim, "/api/sw-plugin-logs", StringComparison.OrdinalIgnoreCase))
                {
                    WriteRawJson(stream, 200, PluginLogDatabase.ReadJson());
                    return;
                }

                if (string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(pTrim, "/api/sw-plugin-log", StringComparison.OrdinalIgnoreCase))
                {
                    string err = PluginRuntimeLog.ClearUtf8Log();
                    if (!string.IsNullOrEmpty(err))
                    {
                        WriteText(stream, 500, err, "text/plain");
                    }
                    else
                    {
                        WritePlainTextUtf8(stream, "ok");
                    }

                    return;
                }

                if (string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(pTrim, "/api/sw-plugin-logs", StringComparison.OrdinalIgnoreCase))
                {
                    string err = PluginLogDatabase.Clear();
                    if (!string.IsNullOrEmpty(err)) WriteText(stream, 500, err, "text/plain");
                    else WritePlainTextUtf8(stream, "ok");
                    return;
                }

                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(stream, 405, BridgeResponse.Fail("仅支持 POST（插件日志除外：GET/DELETE /api/sw-plugin-log）"));
                    return;
                }

                string p = path ?? "/";
                int qm = p.IndexOf('?');
                if (qm >= 0)
                {
                    p = p.Substring(0, qm);
                }

                if (string.Equals(p, "/api/sw-command-enqueue", StringComparison.OrdinalIgnoreCase))
                {
                    if (body == null || body.Length == 0)
                    {
                        WriteRawJson(stream, 400, "{\"error\":\"请求体为空\"}");
                        return;
                    }

                    string name;
                    try
                    {
                        string text = Encoding.UTF8.GetString(body);
                        JObject o = JObject.Parse(text);
                        name =
                            (o["name"]?.ToString() ?? o["methodName"]?.ToString() ?? string.Empty).Trim();
                    }
                    catch (Exception ex)
                    {
                        WriteRawJson(stream, 400, "{\"error\":\"" + EscapeJsonString(ex.Message) + "\"}");
                        return;
                    }

                    if (string.IsNullOrEmpty(name))
                    {
                        WriteRawJson(stream, 400, "{\"error\":\"需要 name 或 methodName\"}");
                        return;
                    }

                    if (ShouldSuppressAiChatWindowLog(name))
                    {
                        WriteRawJson(stream, 200, "{\"ok\":true,\"queued\":0,\"suppressed\":true}");
                        return;
                    }

                    int queued;
                    lock (ToolbarQueueLock)
                    {
                        ToolbarQueue.Add(name);
                        queued = ToolbarQueue.Count;
                    }

                    WriteRawJson(
                        stream,
                        200,
                        "{\"ok\":true,\"queued\":" + queued.ToString(CultureInfo.InvariantCulture) + "}");
                    return;
                }

                if (string.Equals(p, "/api/sw-command-drain", StringComparison.OrdinalIgnoreCase))
                {
                    string[] names;
                    lock (ToolbarQueueLock)
                    {
                        names = ToolbarQueue.ToArray();
                        ToolbarQueue.Clear();
                    }

                    string arr = JsonConvert.SerializeObject(names);
                    WriteRawJson(stream, 200, "{\"ok\":true,\"names\":" + arr + "}");
                    return;
                }

                if (p != "/" && !string.Equals(p, "/api/sw-command-bridge", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(stream, 404, BridgeResponse.Fail("未知路径"));
                    return;
                }

                if (body == null || body.Length == 0)
                {
                    WriteJson(stream, 400, BridgeResponse.Fail("请求体为空"));
                    return;
                }

                BridgeRequest request;
                try
                {
                    string text = Encoding.UTF8.GetString(body);
                    request = JsonConvert.DeserializeObject<BridgeRequest>(text) ?? new BridgeRequest();
                }
                catch (Exception ex)
                {
                    WriteJson(stream, 400, BridgeResponse.Fail($"JSON 无效: {ex.Message}"));
                    return;
                }

                BridgeResponse response;
                try
                {
                    string action = request.Action?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(action)
                        && !ShouldSkipHttpActionLog(action))
                    {
                        string kw = (
                            request.Keyword
                            ?? request.Search
                            ?? request.Query
                            ?? string.Empty).Trim();
                        PluginRuntimeLog.WriteLine(
                            $"[HTTP] action={action}"
                            + (string.IsNullOrEmpty(kw) ? "" : $" keyword=\"{kw}\"")
                            + " → 处理中");
                    }

                    var handlerSw = Stopwatch.StartNew();
                    response = _handler(request);
                    handlerSw.Stop();

                    string actionDone = request.Action?.Trim() ?? "";
                    if (string.Equals(actionDone, "list_assembly_face_semantics", StringComparison.OrdinalIgnoreCase)
                        || handlerSw.ElapsedMilliseconds >= 3000)
                    {
                        PluginRuntimeLog.WriteLine(
                            $"[HTTP] action={actionDone} handler 完成 (+{handlerSw.ElapsedMilliseconds}ms) success={response.Success}");
                    }
                }
                catch (Exception ex)
                {
                    response = BridgeResponse.Fail($"处理请求异常: {ex.Message}");
                }

                var jsonSw = Stopwatch.StartNew();
                WriteJson(stream, 200, response);
                jsonSw.Stop();
                string actionJson = request.Action?.Trim() ?? "";
                if (string.Equals(actionJson, "list_assembly_face_semantics", StringComparison.OrdinalIgnoreCase)
                    || jsonSw.ElapsedMilliseconds >= 3000)
                {
                    PluginRuntimeLog.WriteLine(
                        $"[HTTP] action={actionJson} JSON 写出 (+{jsonSw.ElapsedMilliseconds}ms)");
                }
            }
        }

        private static bool ShouldSkipHttpActionLog(string action)
        {
            return string.Equals(action, "ping", StringComparison.OrdinalIgnoreCase)
                || string.Equals(action, "select_part_drawing_row", StringComparison.OrdinalIgnoreCase)
                || string.Equals(action, "get_plugin_host_info", StringComparison.OrdinalIgnoreCase);
        }

        private static void WritePlainTextUtf8(NetworkStream stream, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? "");
            const string reason = "OK";
            string head =
                $"HTTP/1.1 200 {reason}\r\n"
                + "Access-Control-Allow-Origin: *\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: "
                + bodyBytes.Length.ToString(CultureInfo.InvariantCulture)
                + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.UTF8.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
        }

        private static string EscapeJsonString(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return "";
            }

            return s
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n");
        }

        private static bool TryReadHttpRequest(
            NetworkStream stream,
            out string? method,
            out string? path,
            out byte[]? body)
        {
            method = null;
            path = null;
            body = null;

            var headerBuf = new MemoryStream();
            var scratch = new byte[4096];
            int total = 0;
            while (total < 1024 * 1024)
            {
                int n = stream.Read(scratch, 0, scratch.Length);
                if (n <= 0)
                {
                    return false;
                }

                headerBuf.Write(scratch, 0, n);
                total += n;
                byte[] arr = headerBuf.ToArray();
                int sep = IndexOfHeaderEnd(arr);
                if (sep < 0)
                {
                    continue;
                }

                string headerText = Encoding.UTF8.GetString(arr, 0, sep);
                if (!TryParseRequestLine(headerText, out method, out path))
                {
                    return false;
                }

                int contentLength = ParseContentLength(headerText);
                int headerByteLen = sep + 4;
                int needTotal = headerByteLen + contentLength;
                if (contentLength > MaxBodyBytes)
                {
                    return false;
                }

                while (arr.Length < needTotal)
                {
                    int m = stream.Read(scratch, 0, scratch.Length);
                    if (m <= 0)
                    {
                        return false;
                    }

                    var next = new byte[arr.Length + m];
                    Buffer.BlockCopy(arr, 0, next, 0, arr.Length);
                    Buffer.BlockCopy(scratch, 0, next, arr.Length, m);
                    arr = next;
                }

                body = new byte[contentLength];
                if (contentLength > 0)
                {
                    Buffer.BlockCopy(arr, headerByteLen, body, 0, contentLength);
                }

                return true;
            }

            return false;
        }

        private static int IndexOfHeaderEnd(byte[] data)
        {
            for (int i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool TryParseRequestLine(string headers, out string? method, out string? path)
        {
            method = null;
            path = null;
            int lineEnd = headers.IndexOf("\r\n", StringComparison.Ordinal);
            if (lineEnd <= 0)
            {
                return false;
            }

            string first = headers.Substring(0, lineEnd);
            string[] parts = first.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return false;
            }

            method = parts[0];
            path = parts[1];
            return true;
        }

        private static int ParseContentLength(string headers)
        {
            using var reader = new StringReader(headers);
            _ = reader.ReadLine();
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0)
                {
                    break;
                }

                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                string name = line.Substring(0, colon).Trim();
                if (!string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string val = line.Substring(colon + 1).Trim();
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int len))
                {
                    return len < 0 ? 0 : len;
                }
            }

            return 0;
        }

        private static void WriteCorsPreflight(NetworkStream stream)
        {
            const string text =
                "HTTP/1.1 204 No Content\r\n"
                + "Access-Control-Allow-Origin: *\r\n"
                + "Access-Control-Allow-Headers: Content-Type\r\n"
                + "Access-Control-Allow-Methods: GET, POST, DELETE, OPTIONS\r\n"
                + "Connection: close\r\n"
                + "\r\n";
            byte[] buf = Encoding.UTF8.GetBytes(text);
            stream.Write(buf, 0, buf.Length);
        }

        private static void WriteText(NetworkStream stream, int status, string message, string contentType)
        {
            string body = message ?? "";
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
            string head =
                $"HTTP/1.1 {status} \r\n"
                + "Access-Control-Allow-Origin: *\r\n"
                + $"Content-Type: {contentType}; charset=utf-8\r\n"
                + "Content-Length: "
                + bodyBytes.Length.ToString(CultureInfo.InvariantCulture)
                + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.UTF8.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
        }

        private static void WriteJson(NetworkStream stream, int status, BridgeResponse response)
        {
            string json = JsonConvert.SerializeObject(response);
            WriteRawJson(stream, status, json);
        }

        private static void WriteRawJson(NetworkStream stream, int status, string json)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(json ?? "{}");
            string reason = status == 200 ? "OK" : status == 400 ? "Bad Request" : "Error";
            string head =
                $"HTTP/1.1 {status} {reason}\r\n"
                + "Access-Control-Allow-Origin: *\r\n"
                + "Content-Type: application/json; charset=utf-8\r\n"
                + "Content-Length: "
                + bodyBytes.Length.ToString(CultureInfo.InvariantCulture)
                + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.UTF8.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
