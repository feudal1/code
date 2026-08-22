namespace cad_loader;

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
using Autodesk.AutoCAD.EditorInput;
using CadContracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// AutoCAD 插件 HTTP 命令桥（默认 127.0.0.1:8792，环境变量 MY_C_CAD_BRIDGE_HTTP_PORT 可改端口）。
/// 协议对齐 SW / CAXA：POST JSON，action 为 ping / list_commands / execute_command / open_dwg /
/// read_selected_geometry / reload_plugin / get_plugin_host_info。
/// 桥常驻在 cad_loader 壳中，热重载核心不会中断桥（业务动作转发到 ICadPluginCore）。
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
        new() { Id = 1010, Name = "convert_dwg_version", LocalizedName = "convert_dwg_version", Tooltip = "将 DWG 另存为指定低版本；参数 documentPath、targetVersion、outputPath" },
        new() { Id = 1006, Name = "read_selected_geometry", LocalizedName = "read_selected_geometry", Tooltip = "读取当前选中的直线/圆弧和尺寸标注" },
        new() { Id = 1007, Name = "reload_plugin", LocalizedName = "CAD_HOTRELOAD", Tooltip = "热重载业务核心到当前 active 槽" },
        new() { Id = 1008, Name = "get_plugin_host_info", LocalizedName = "CAD_CORE_INFO", Tooltip = "查看 loader 与业务核心信息" },
        new() { Id = 1009, Name = "obb_annotate", LocalizedName = "OBB_ANNOTATE", Tooltip = "为选中对象绘制最小面积 OBB 包围框并标注长宽（绿色，obb 图层；尺寸复制到剪贴板）" },
    };

    private sealed class GeometryReadRequest
    {
        public ManualResetEventSlim Done { get; } = new(false);
        public JObject? Result { get; set; }
        public bool Abandoned { get; set; }
    }

    private static readonly object GeometryReadLock = new();
    private static GeometryReadRequest? _geometryReadRequest;
    private static CadCommandBridgeHttpServer? _server;
    private static int _listenPort;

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
            _listenPort = port;
            CadLog.Trace($"CAD 命令桥 HTTP 已启动: http://127.0.0.1:{port}/");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"CAD 命令桥 HTTP 启动失败: {ex.Message}");
            Debug.WriteLine($"CAD 命令桥 HTTP 启动失败: {ex.Message}");
        }
    }

    internal static void Stop()
    {
        try
        {
            _server?.Dispose();
            _server = null;
            _listenPort = 0;
            CadLog.Trace("CAD 命令桥 HTTP 已停止");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"CAD 命令桥停止失败: {ex.Message}");
            Debug.WriteLine($"CAD 命令桥停止失败: {ex.Message}");
        }
    }

    public static string GetStatusText()
    {
        return _server != null
            ? $"命令桥运行中: http://127.0.0.1:{_listenPort}/"
            : "命令桥未运行";
    }

    /// <summary>不写日志的桥动作（轮询类，避免刷屏）。</summary>
    private static readonly HashSet<string> SkipLogActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ping",
        "get_plugin_host_info",
    };

    private static JObject HandleRequest(JObject request)
    {
        string action = (request["action"]?.ToString() ?? string.Empty).Trim();
        bool logAction = !string.IsNullOrEmpty(action) && !SkipLogActions.Contains(action);
        var sw = Stopwatch.StartNew();
        if (logAction)
        {
            CadLog.Trace($"[HTTP] action={action}");
        }

        JObject response;
        try
        {
            response = HandleRequestInner(request);
        }
        catch (Exception ex)
        {
            response = Fail($"处理异常: {ex.Message}");
        }

        if (logAction)
        {
            string message = response["message"]?.ToString() ?? "";
            if (message.Length > 200)
            {
                message = message.Substring(0, 200) + "…";
            }

            bool success = response["success"]?.Type == JTokenType.Boolean
                && (bool)response["success"]!;
            CadLog.Trace(
                $"[HTTP] action={action} 完成 (+{sw.ElapsedMilliseconds}ms) success={success}{(message.Length > 0 ? $" msg={message}" : "")}");
        }

        return response;
    }

    private static JObject HandleRequestInner(JObject request)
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
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (BridgeCommandDef c in Commands)
            {
                if (seen.Add(c.Name))
                {
                    list.Add(new JObject
                    {
                        ["id"] = c.Id,
                        ["name"] = c.Name,
                        ["localizedName"] = c.LocalizedName,
                        ["tooltip"] = c.Tooltip,
                    });
                }
            }

            // 合并核心动态扩展的桥命令（核心热重载新增命令无需重启 AutoCAD）。
            // 核心的 list_commands 分支只构造静态 JSON、不访问 CAD 对象，可安全在桥线程调用。
            ICadPluginCore? core = CadCoreHostController.Instance.Core;
            if (core != null)
            {
                try
                {
                    string coreJson = core.ExecuteBridgeAction("list_commands", "{}");
                    if (!string.IsNullOrWhiteSpace(coreJson))
                    {
                        JObject coreResult = JObject.Parse(coreJson);
                        if (coreResult["commands"] is JArray coreCommands)
                        {
                            foreach (JToken item in coreCommands)
                            {
                                string name = item["name"]?.ToString() ?? "";
                                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                                {
                                    continue;
                                }

                                list.Add(new JObject
                                {
                                    ["id"] = item["id"]?.Value<int>() ?? (list.Count + 1000),
                                    ["name"] = name,
                                    ["localizedName"] = item["localizedName"]?.ToString() ?? name,
                                    ["tooltip"] = item["tooltip"]?.ToString() ?? "",
                                });
                            }
                        }
                    }
                }
                catch
                {
                    // 核心查询失败时仅返回壳内置列表
                }
            }

            return new JObject
            {
                ["success"] = true,
                ["message"] = "ok",
                ["commands"] = list,
            };
        }

        if (string.Equals(action, "get_plugin_host_info", StringComparison.OrdinalIgnoreCase))
        {
            return Ok(CadCoreHostController.Instance.GetPluginHostInfo());
        }

        if (string.Equals(action, "reload_plugin", StringComparison.OrdinalIgnoreCase))
        {
            return RunOnCadMainThread(() =>
            {
                bool ok = CadCoreHostController.TryHotReloadStatic(out string message);
                return ok ? Ok(message) : Fail(message);
            });
        }

        if (string.Equals(action, "read_selected_geometry", StringComparison.OrdinalIgnoreCase))
        {
            return ExecuteReadSelectedGeometryBridge();
        }

        if (string.Equals(action, "open_dwg", StringComparison.OrdinalIgnoreCase))
        {
            string path = ResolveDocumentPath(request);
            if (string.IsNullOrEmpty(path))
            {
                return Fail("documentPath 不能为空");
            }

            return RunOnCadMainThread(() => ForwardToCore("open_dwg", new JObject { ["documentPath"] = path }));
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
            if (commandName.Equals("read_selected_geometry", StringComparison.OrdinalIgnoreCase))
            {
                return ExecuteReadSelectedGeometryBridge();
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
            bool keepOpen = request["keepOpen"]?.Type == JTokenType.Boolean
                && (bool)request["keepOpen"]!;

            // 优先查壳内置映射；未映射的命令名原样转发核心，由核心热重载扩展
            // （如 obb_annotate），新增桥命令无需重启 AutoCAD。
            string coreAction = MapCommandToCoreAction(commandName)
                ?? commandName.Trim().ToLowerInvariant();

            var args = new JObject
            {
                ["folderPath"] = folderPath,
                ["documentPath"] = documentPath,
                ["outputPath"] = outputPath,
                ["keepOpen"] = keepOpen,
            };
            return RunOnCadMainThread(() => ForwardToCore(coreAction, args));
        }

        // 未识别的 action 原样转发核心：核心热重载新增的桥动作（如 obb_annotate /
        // apply_pattern_annotations）无需在壳里登记即可直接调用，且携带请求参数（除 action 外）。
        var forwardedArgs = new JObject(request);
        forwardedArgs.Remove("action");
        return RunOnCadMainThread(() => ForwardToCore(action, forwardedArgs));
    }

    private static string? MapCommandToCoreAction(string commandName)
    {
        string key = commandName.Trim().ToLowerInvariant();
        switch (key)
        {
            case "hello":
                return "hello";
            case "mergedwg":
                return "mergedwg";
            case "copyfile":
                return "copyfile";
            case "open_dwg":
                return "open_dwg";
            case "close_dwg":
                return "close_dwg";
            case "convert_dwg_version":
                return "convert_dwg_version";
            default:
                return null;
        }
    }

    private static JObject ForwardToCore(string coreAction, JObject args)
    {
        ICadPluginCore? core = CadCoreHostController.Instance.Core;
        if (core == null)
        {
            return Fail("业务核心未加载（先构建 cad_plugin 并部署 core 槽，或重启 AutoCAD）");
        }

        try
        {
            string resultJson = core.ExecuteBridgeAction(coreAction, args.ToString(Formatting.None));
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return Fail("业务核心返回空结果");
            }

            try
            {
                return JObject.Parse(resultJson);
            }
            catch
            {
                return new JObject
                {
                    ["success"] = true,
                    ["message"] = resultJson,
                };
            }
        }
        catch (Exception ex)
        {
            return Fail($"业务核心执行异常: {ex.Message}");
        }
    }

    private static void SetGeometryReadResult(GeometryReadRequest request, JObject result)
    {
        lock (GeometryReadLock)
        {
            if (!ReferenceEquals(_geometryReadRequest, request) || request.Abandoned)
            {
                return;
            }

            request.Result = result;
            request.Done.Set();
        }
    }

    private static JObject ExecuteReadSelectedGeometryBridge()
    {
        Document? doc = Application.DocumentManager?.MdiActiveDocument;
        if (doc == null)
        {
            return Fail("AutoCAD 没有活动图纸");
        }

        CadLog.Trace("[HTTP] read_selected_geometry 已排队：等待 CAD 命令线程完成选取读取");
        var request = new GeometryReadRequest();
        lock (GeometryReadLock)
        {
            if (_geometryReadRequest != null)
            {
                return Fail("已有 CAD 几何读取请求正在执行");
            }

            _geometryReadRequest = request;
        }

        EventHandler? idleHandler = null;
        idleHandler = (_, _) =>
        {
            if (idleHandler != null)
            {
                Application.Idle -= idleHandler;
            }

            try
            {
                Document? active = Application.DocumentManager?.MdiActiveDocument;
                if (active == null)
                {
                    SetGeometryReadResult(request, Fail("AutoCAD 没有活动图纸"));
                    return;
                }

                active.SendStringToExecute("READ_SELECTED_GEOMETRY\n", true, false, false);
            }
            catch (Exception ex)
            {
                SetGeometryReadResult(request, Fail($"无法发送 CAD 几何读取命令：{ex.Message}"));
            }
        };

        Application.Idle += idleHandler;
        try
        {
            if (!request.Done.Wait(TimeSpan.FromMinutes(10)))
            {
                if (idleHandler != null)
                {
                    Application.Idle -= idleHandler;
                }

                return Fail("CAD 几何读取超时；请确认 AutoCAD 没有弹窗或仍在等待选取");
            }

            return request.Result ?? Fail("CAD 几何读取无响应");
        }
        finally
        {
            lock (GeometryReadLock)
            {
                if (ReferenceEquals(_geometryReadRequest, request))
                {
                    request.Abandoned = true;
                    _geometryReadRequest = null;
                }
            }

            request.Done.Dispose();
        }
    }

    /// <summary>由壳的 [CommandMethod] READ_SELECTED_GEOMETRY 调用（命令线程）：核心构造结果后完成挂起请求。</summary>
    internal static void CompleteReadSelectedGeometryCommand()
    {
        JObject result;
        try
        {
            ICadPluginCore? core = CadCoreHostController.Instance.Core;
            if (core == null)
            {
                result = Fail("业务核心未加载");
            }
            else
            {
                string resultJson = core.ExecuteBridgeAction("read_selected_geometry_complete", "{}");
                result = JObject.Parse(resultJson);
            }
        }
        catch (Exception ex)
        {
            result = Fail($"CAD 几何读取异常：{ex.Message}");
        }

        GeometryReadRequest? request;
        lock (GeometryReadLock)
        {
            request = _geometryReadRequest;
        }
        if (request != null)
        {
            SetGeometryReadResult(request, result);
        }

        string message = result["message"]?.ToString() ?? "CAD 几何读取完成";
        Application.DocumentManager?.MdiActiveDocument?.Editor.WriteMessage($"\n{message}\n");
        CadLog.Trace($"[HTTP] read_selected_geometry 完成: {message}");
    }

    private static string ResolveDocumentPath(JObject request)
    {
        return (
            request["documentPath"]?.ToString()
            ?? request["filePath"]?.ToString()
            ?? request["path"]?.ToString()
            ?? string.Empty).Trim();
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
                CadLog.Trace($"CAD HTTP 桥处理异常: {ex.Message}");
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
