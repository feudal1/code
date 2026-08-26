using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 将 <see cref="Console.Out"/> 镜像到助手可读日志文件（不弹 WinForms「实时输出」窗，避免 SOLIDWORKS 主线程卡顿）。
    /// </summary>
    internal static class PluginRuntimeLog
    {
        private static readonly object AttachLock = new object();
        private static StableConsoleMirror? mirror;
        private static bool readyAnnounced;
        private static readonly AsyncLocal<EntryCapture?> ActiveEntry = new AsyncLocal<EntryCapture?>();
        [ThreadStatic]
        private static EntryCapture? threadEntry;
        [ThreadStatic]
        private static bool suppressMirrorCapture;

        public static void BeginEntry(string plugin, string title, string? documentPath = null)
        {
            EnsureConsoleMirroring();
            string folder = PluginLogDatabase.FolderFromDocumentPath(documentPath);
            if (string.IsNullOrEmpty(folder))
            {
                folder = ResolveActiveDocumentFolder();
            }

            var capture = new EntryCapture(plugin, title, folder);
            ActiveEntry.Value = capture;
            threadEntry = capture;
        }

        public static void EndEntry(bool success)
        {
            EntryCapture? entry = ActiveEntry.Value ?? threadEntry;
            ActiveEntry.Value = null;
            threadEntry = null;
            if (entry == null) return;
            string content = entry.Content.ToString().TrimEnd();
            if (content.Length == 0)
            {
                content = success ? "(无过程输出)" : "(失败且无过程输出)";
            }

            string folder = ResolveActiveDocumentFolder();
            if (string.IsNullOrEmpty(folder))
            {
                folder = entry.CallerFolder;
            }

            PluginLogDatabase.Append(
                entry.Plugin,
                entry.Title,
                content,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                folder);
        }

        /// <summary>当前活动零件/装配体/工程图的所在文件夹；未保存或无活动文档则为空。</summary>
        private static string ResolveActiveDocumentFolder()
        {
            try
            {
                SolidWorks.Interop.sldworks.ModelDoc2? doc = AddinStudy.GetSwApp()?.IActiveDoc2;
                return PluginLogDatabase.FolderFromDocumentPath(doc?.GetPathName());
            }
            catch
            {
                return "";
            }
        }

        private static void CaptureLine(string? value)
        {
            if (suppressMirrorCapture || value == null) return;
            (ActiveEntry.Value ?? threadEntry)?.Content.AppendLine(value);
        }

        public static string LogFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "plugin_runtime_log.txt");

        /// <summary>幂等：<c>ShowOutputWindow</c> 仅挂载镜像，不再创建宿主窗体。</summary>
        public static void EnsureConsoleMirroring()
        {
            lock (AttachLock)
            {
                try
                {
                    if (mirror != null && ReferenceEquals(Console.Out, mirror))
                    {
                        return;
                    }

                    string dir = Path.GetDirectoryName(LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    bool created = false;
                    if (mirror == null)
                    {
                        mirror = new StableConsoleMirror(AttachLock, LogFilePath);
                        created = true;
                    }

                    Console.SetOut(mirror);

                    // 仅首次创建时公告一次，避免 Console.Out 被抢占后反复重挂导致刷屏
                    if (created && !readyAnnounced)
                    {
                        readyAnnounced = true;
                        mirror.WriteLine(
                            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 插件 Console 镜像已就绪 → {LogFilePath}");
                        Debug.WriteLine("Console 已镜像到 AppData SolidWorksAddinStudy\\plugin_runtime_log.txt（无实时窗口）");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PluginRuntimeLog.EnsureConsoleMirroring: {ex.Message}");
                }
            }
        }

        /// <summary>从任意线程写入插件日志（HTTP 工作线程在排队主线程前可调用）。</summary>
        public static void WriteLine(string message)
        {
            EnsureConsoleMirroring();
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            CaptureLine(line);
            suppressMirrorCapture = true;
            try
            {
                Console.WriteLine(line);
            }
            finally
            {
                suppressMirrorCapture = false;
            }

            Debug.WriteLine(message);
        }

        /// <summary>清空日志文件（HTTP <c>DELETE /api/sw-plugin-log</c>）。成功返回空串；不拆除 <see cref="Console.Out"/>。</summary>
        public static string ClearUtf8Log()
        {
            lock (AttachLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    if (mirror == null)
                    {
                        File.WriteAllText(LogFilePath, "", new UTF8Encoding(false));
                        EnsureConsoleMirroring();
                    }
                    else
                    {
                        mirror.ClearLogFile();
                        if (!ReferenceEquals(Console.Out, mirror))
                        {
                            Console.SetOut(mirror);
                        }
                    }
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            }

            return "";
        }

        /// <summary>供 HTTP <c>/api/sw-plugin-log</c> 读取 UTF-8 尾部文本。</summary>
        public static string ReadUtf8Tail(int maxBytes = 96 * 1024)
        {
            if (maxBytes < 4096)
            {
                maxBytes = 4096;
            }

            try
            {
                if (!File.Exists(LogFilePath))
                {
                    return "";
                }

                byte[] tail = ReadTailBytes(LogFilePath, maxBytes);
                return Encoding.UTF8.GetString(tail);
            }
            catch (Exception ex)
            {
                return $"读取日志失败: {ex.Message}";
            }
        }

        private static byte[] ReadTailBytes(string path, int maxBytes)
        {
            using FileStream fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            long len = fs.Length;
            if (len <= maxBytes)
            {
                byte[] buf = new byte[len];
                _ = fs.Read(buf, 0, (int)len);
                return buf;
            }

            fs.Seek(-maxBytes, SeekOrigin.End);
            byte[] t = new byte[maxBytes];
            _ = fs.Read(t, 0, maxBytes);
            return t;
        }

        /// <summary>插件存活期内常驻的 Console 镜像；避免 Detach/Dispose 后 <see cref="Console.Out"/> 仍指向已释放的 <see cref="StreamWriter"/>。</summary>
        private sealed class StableConsoleMirror : TextWriter
        {
            private readonly object attachLock;
            private readonly string logPath;
            private StreamWriter file;
            private bool fileReady;

            public StableConsoleMirror(object attachLock, string logPath)
            {
                this.attachLock = attachLock;
                this.logPath = logPath;
                file = CreateFileWriter();
                fileReady = true;
            }

            public override Encoding Encoding => Encoding.UTF8;

            public void ClearLogFile()
            {
                lock (attachLock)
                {
                    CloseFileWriterNoThrow();
                    // 须截断文件；CreateFileWriter 使用 Append，仅重开会保留旧内容导致 DELETE 后 GET 仍读到历史日志。
                    file = new StreamWriter(
                        new FileStream(
                            logPath,
                            FileMode.Create,
                            FileAccess.Write,
                            FileShare.ReadWrite),
                        new UTF8Encoding(false))
                    { AutoFlush = true };
                    fileReady = true;
                }
            }

            public override void Write(char value)
            {
                if (!fileReady)
                {
                    return;
                }

                lock (attachLock)
                {
                    WriteToFile(() => file.Write(value));
                }
            }

            public override void Write(string? value)
            {
                if (!fileReady || value == null)
                {
                    return;
                }

                lock (attachLock)
                {
                    WriteToFile(() => file.Write(value));
                }
            }

            public override void WriteLine(string? value)
            {
                if (!fileReady)
                {
                    return;
                }

                lock (attachLock)
                {
                    CaptureLine(value);
                    WriteToFile(() => file.WriteLine(value));
                }
            }

            public override void Flush()
            {
                if (!fileReady)
                {
                    return;
                }

                lock (attachLock)
                {
                    WriteToFile(() => file.Flush());
                }
            }

            private StreamWriter CreateFileWriter() =>
                new StreamWriter(
                    new FileStream(
                        logPath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite),
                    new UTF8Encoding(false))
                { AutoFlush = true };

            private void WriteToFile(Action write)
            {
                if (!fileReady)
                {
                    return;
                }

                try
                {
                    write();
                }
                catch (ObjectDisposedException)
                {
                    fileReady = false;
                }
            }

            private void CloseFileWriterNoThrow()
            {
                fileReady = false;
                try
                {
                    file.Dispose();
                }
                catch
                {
                    // ignore
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    lock (attachLock)
                    {
                        CloseFileWriterNoThrow();
                    }
                }

                // 不调用 base.Dispose：避免 TextWriter 标记为已释放后 Console.Out 仍指向本实例时每次写入都抛异常
            }
        }

        private sealed class EntryCapture
        {
            public EntryCapture(string plugin, string title, string callerFolder)
            {
                Plugin = plugin;
                Title = title;
                CallerFolder = callerFolder ?? "";
            }

            public string Plugin { get; }
            public string Title { get; }
            public string CallerFolder { get; set; }
            public StringBuilder Content { get; } = new StringBuilder();
        }
    }
}
