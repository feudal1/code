namespace cad_plugin;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using cad_tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// AutoCAD 插件 HTTP 命令桥（默认 127.0.0.1:8792，环境变量 MY_C_CAD_BRIDGE_HTTP_PORT 可改端口）。
/// 协议对齐 SW / CAXA：POST JSON，action 为 ping / list_commands / execute_command / open_dwg。
/// </summary>
internal static class CadCommandBridge
{
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    private sealed class BridgeCommandDef
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string LocalizedName { get; init; } = "";
        public string Tooltip { get; init; } = "";
    }

    private static readonly BridgeCommandDef[] Commands =
    {
        new() { Id = 1001, Name = "hello", LocalizedName = "HELLO", Tooltip = "测试插件是否加载" },
        new() { Id = 1002, Name = "mergedwg", LocalizedName = "mergedwg", Tooltip = "合并文件夹内全部 DWG（含子文件夹；可选 folderPath；可选 outputPath 另存合并结果）" },
        new() { Id = 1003, Name = "copyfile", LocalizedName = "COPYFILE", Tooltip = "保存当前图并复制文件到剪贴板" },
        new() { Id = 1004, Name = "open_dwg", LocalizedName = "open_dwg", Tooltip = "打开指定 DWG 图纸" },
        new() { Id = 1005, Name = "close_dwg", LocalizedName = "close_dwg", Tooltip = "关闭指定路径的 DWG（若已打开）；无 documentPath 则关闭活动文档" },
    };

    private static CadCommandBridgeHttpServer? _server;

    internal static void Start()
    {
        try
        {
            if (_server != null)
            {
                return;
            }

            int port = 8792;
            string? portEnv = Environment.GetEnvironmentVariable("MY_C_CAD_BRIDGE_HTTP_PORT");
            if (!string.IsNullOrWhiteSpace(portEnv)
                && int.TryParse(portEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)
                && p > 0
                && p <= 65535)
            {
                port = p;
            }

            _server = new CadCommandBridgeHttpServer(port, HandleRequest);
            _server.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CAD 命令桥 HTTP 启动失败: {ex.Message}");
        }
    }

    internal static void Stop()
    {
        try
        {
            _server?.Dispose();
            _server = null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CAD 命令桥停止失败: {ex.Message}");
        }
    }

    private static JObject HandleRequest(JObject request)
    {
        string action = (request["action"]?.ToString() ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(action))
        {
            return Fail("缺少 action");
        }

        if (string.Equals(action, "ping", StringComparison.OrdinalIgnoreCase))
        {
            return Ok("pong");
        }

        if (string.Equals(action, "list_commands", StringComparison.OrdinalIgnoreCase))
        {
            var list = new JArray();
            foreach (BridgeCommandDef c in Commands)
            {
                list.Add(new JObject
                {
                    ["id"] = c.Id,
                    ["name"] = c.Name,
                    ["localizedName"] = c.LocalizedName,
                    ["tooltip"] = c.Tooltip,
                });
            }

            return new JObject
            {
                ["success"] = true,
                ["message"] = "ok",
                ["commands"] = list,
            };
        }

        if (string.Equals(action, "open_dwg", StringComparison.OrdinalIgnoreCase))
        {
            string path = ResolveDocumentPath(request);
            if (string.IsNullOrEmpty(path))
            {
                return Fail("documentPath 不能为空");
            }

            return RunOnCadMainThread(() => ExecuteOpenDwg(path));
        }

        if (string.Equals(action, "execute_command", StringComparison.OrdinalIgnoreCase))
        {
            string commandName = (
                request["commandName"]?.ToString()
                ?? request["name"]?.ToString()
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(commandName))
            {
                return Fail("commandName 不能为空");
            }

            string folderPath = (
                request["folderPath"]?.ToString()
                ?? request["argument"]?.ToString()
                ?? string.Empty).Trim();
            string documentPath = ResolveDocumentPath(request);
            string outputPath = (
                request["outputPath"]?.ToString()
                ?? request["savePath"]?.ToString()
                ?? string.Empty).Trim();

            return RunOnCadMainThread(() => ExecuteCommand(commandName, folderPath, documentPath, outputPath));
        }

        return Fail($"未知 action: {action}");
    }

    private static string ResolveDocumentPath(JObject request)
    {
        return (
            request["documentPath"]?.ToString()
            ?? request["filePath"]?.ToString()
            ?? request["path"]?.ToString()
            ?? string.Empty).Trim();
    }

    private static JObject ExecuteCommand(string commandName, string folderPath, string documentPath, string outputPath)
    {
        string key = commandName.Trim();
        if (key.Equals("HELLO", StringComparison.OrdinalIgnoreCase)
            || key.Equals("hello", StringComparison.OrdinalIgnoreCase))
        {
            Document? doc = Application.DocumentManager.MdiActiveDocument;
            doc?.Editor.WriteMessage("\nHello from CAD Plugin (HTTP bridge)!\n");
            return Ok("HELLO 已执行");
        }

        if (key.Equals("mergedwg", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string? savedPath = draw_divider.process_subfolders_with_divider(
                    string.IsNullOrEmpty(folderPath) ? null : folderPath,
                    string.IsNullOrEmpty(outputPath) ? null : outputPath);
                if (!string.IsNullOrEmpty(savedPath))
                {
                    return new JObject
                    {
                        ["success"] = true,
                        ["message"] = $"mergedwg 已保存: {savedPath}",
                        ["outputPath"] = savedPath,
                    };
                }

                return Ok(string.IsNullOrEmpty(folderPath)
                    ? "mergedwg 已执行（用户选择目录）"
                    : $"mergedwg 已处理: {folderPath}");
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        if (key.Equals("COPYFILE", StringComparison.OrdinalIgnoreCase)
            || key.Equals("copyfile", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Document? doc = Application.DocumentManager.MdiActiveDocument;
                if (doc == null)
                {
                    return Fail("没有活动文档");
                }

                doc.Database.SaveAs(doc.Name, DwgVersion.Current);
                string filePath = doc.Name;
                if (!File.Exists(filePath))
                {
                    return Fail($"文件不存在: {filePath}");
                }

                var fileList = new System.Collections.Specialized.StringCollection();
                fileList.Add(filePath);
                System.Windows.Forms.Clipboard.SetFileDropList(fileList);
                return Ok($"已复制到剪贴板: {Path.GetFileName(filePath)}");
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        if (key.Equals("open_dwg", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(documentPath))
            {
                return Fail("open_dwg 需要 documentPath");
            }

            return ExecuteOpenDwg(documentPath);
        }

        if (key.Equals("close_dwg", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                bool ok = close_cad_doc.run(string.IsNullOrEmpty(documentPath) ? null : documentPath);
                return ok
                    ? Ok(string.IsNullOrEmpty(documentPath)
                        ? "已关闭活动 CAD 文档"
                        : $"close_dwg 已处理: {Path.GetFileName(documentPath)}")
                    : Fail("close_dwg 失败");
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        return Fail($"未找到命令: {commandName}");
    }

    private static JObject ExecuteOpenDwg(string rawPath)
    {
        string path;
        try
        {
            path = Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception ex)
        {
            return Fail($"路径无效: {ex.Message}");
        }

        if (!File.Exists(path))
        {
            return Fail($"文件不存在: {path}");
        }

        if (!path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("open_dwg 仅支持 .dwg");
        }

        bool ok = open_cad_doc_by_name.run(path);
        return ok
            ? new JObject
            {
                ["success"] = true,
                ["message"] = $"已打开: {Path.GetFileName(path)}",
                ["activeDocumentPath"] = path,
            }
            : Fail($"打开失败: {path}");
    }

    private static JObject RunOnCadMainThread(Func<JObject> action)
    {
        if (Application.DocumentManager == null)
        {
            return Fail("AutoCAD 未就绪");
        }

        JObject? result = null;
        Exception? caught = null;
        var done = new ManualResetEventSlim(false);

        void Handler(object? sender, EventArgs e)
        {
            Application.Idle -= Handler;
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
            finally
            {
                done.Set();
            }
        }

        Application.Idle += Handler;
        if (!done.Wait(TimeSpan.FromMinutes(3)))
        {
            Application.Idle -= Handler;
            return Fail("CAD 命令执行超时");
        }

        if (caught != null)
        {
            return Fail(caught.Message);
        }

        return result ?? Fail("无响应");
    }

    private static JObject Ok(string message)
    {
        return new JObject
        {
            ["success"] = true,
            ["message"] = message ?? "ok",
        };
    }

    private static JObject Fail(string message)
    {
        return new JObject
        {
            ["success"] = false,
            ["message"] = message ?? "失败",
        };
    }

    private sealed class CadCommandBridgeHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<JObject, JObject> _handler;
        private Thread? _acceptThread;
        private volatile bool _running;

        public CadCommandBridgeHttpServer(int port, Func<JObject, JObject> handler)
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
                Name = "CAD-CommandBridgeHttp",
            };
            _acceptThread.Start();
            int p = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Debug.WriteLine($"CAD 命令桥 HTTP 已启动: http://127.0.0.1:{p}/");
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
                Debug.WriteLine($"CAD HTTP 桥处理异常: {ex.Message}");
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                stream.ReadTimeout = 180_000;
                stream.WriteTimeout = 180_000;

                if (!TryReadHttpRequest(stream, out string? method, out string? path, out byte[]? body))
                {
                    WriteText(stream, 400, "Bad Request");
                    return;
                }

                if (string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    WriteCorsPreflight(stream);
                    return;
                }

                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(stream, 405, Fail("仅支持 POST"));
                    return;
                }

                string p = path ?? "/";
                int qm = p.IndexOf('?');
                if (qm >= 0)
                {
                    p = p.Substring(0, qm);
                }

                if (p != "/" && !string.Equals(p, "/api/cad-command-bridge", StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(stream, 404, Fail("未知路径"));
                    return;
                }

                if (body == null || body.Length == 0)
                {
                    WriteJson(stream, 400, Fail("请求体为空"));
                    return;
                }

                JObject request;
                try
                {
                    request = JObject.Parse(Encoding.UTF8.GetString(body));
                }
                catch (Exception ex)
                {
                    WriteJson(stream, 400, Fail($"JSON 无效: {ex.Message}"));
                    return;
                }

                JObject response;
                try
                {
                    response = _handler(request);
                }
                catch (Exception ex)
                {
                    response = Fail($"处理异常: {ex.Message}");
                }

                WriteJson(stream, 200, response);
            }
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
            while (total < 512 * 1024)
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
                if (contentLength > MaxBodyBytes)
                {
                    return false;
                }

                int needTotal = headerByteLen + contentLength;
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

            string[] parts = headers.Substring(0, lineEnd).Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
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

                if (!string.Equals(line.Substring(0, colon).Trim(), "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (int.TryParse(line.Substring(colon + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int len))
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
                + "Access-Control-Allow-Methods: POST, OPTIONS\r\n"
                + "Connection: close\r\n\r\n";
            byte[] buf = Encoding.UTF8.GetBytes(text);
            stream.Write(buf, 0, buf.Length);
        }

        private static void WriteText(NetworkStream stream, int status, string message)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(message ?? "");
            string head =
                $"HTTP/1.1 {status} \r\nAccess-Control-Allow-Origin: *\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.UTF8.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
        }

        private static void WriteJson(NetworkStream stream, int status, JObject response)
        {
            string json = response.ToString(Formatting.None);
            byte[] bodyBytes = Encoding.UTF8.GetBytes(json);
            string reason = status == 200 ? "OK" : "Error";
            string head =
                $"HTTP/1.1 {status} {reason}\r\nAccess-Control-Allow-Origin: *\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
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
