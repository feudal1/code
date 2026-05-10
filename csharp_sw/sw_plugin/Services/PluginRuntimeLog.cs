using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 将 <see cref="Console.Out"/> 镜像到助手可读日志文件（不弹 WinForms「实时输出」窗，避免 SOLIDWORKS 主线程卡顿）。
    /// </summary>
    internal static class PluginRuntimeLog
    {
        private static readonly object AttachLock = new object();
        private static bool attached;
        private static DuplexConsoleWriter? activeDuplex;

        public static string LogFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "plugin_runtime_log.txt");

        /// <summary>幂等：<c>ShowOutputWindow</c> 仅挂载镜像，不再创建宿主窗体。</summary>
        public static void EnsureConsoleMirroring()
        {
            if (attached)
            {
                return;
            }

            lock (AttachLock)
            {
                if (attached)
                {
                    return;
                }

                try
                {
                    string dir = Path.GetDirectoryName(LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    TextWriter prev = Console.Out;
                    activeDuplex = new DuplexConsoleWriter(prev ?? TextWriter.Null, LogFilePath);
                    Console.SetOut(activeDuplex);
                    attached = true;
                    Debug.WriteLine("Console 已镜像到 AppData SolidWorksAddinStudy\\plugin_runtime_log.txt（无实时窗口）");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PluginRuntimeLog.EnsureConsoleMirroring: {ex.Message}");
                }
            }
        }

        /// <summary>清空日志文件并重建 Console 镜像（HTTP <c>DELETE /api/sw-plugin-log</c>）。成功返回空串。</summary>
        public static string ClearUtf8Log()
        {
            lock (AttachLock)
            {
                try
                {
                    if (activeDuplex != null)
                    {
                        TextWriter orig = activeDuplex.OriginalWriter;
                        Console.SetOut(orig);
                        activeDuplex.Dispose();
                        activeDuplex = null;
                        attached = false;
                    }

                    string dir = Path.GetDirectoryName(LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    File.WriteAllText(LogFilePath, "", new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            }

            EnsureConsoleMirroring();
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

        private sealed class DuplexConsoleWriter : TextWriter
        {
            private readonly TextWriter original;
            private readonly StreamWriter file;
            private readonly object gate = new object();

            internal TextWriter OriginalWriter => original;

            public DuplexConsoleWriter(TextWriter original, string logPath)
            {
                this.original = original;
                file = new StreamWriter(
                    new FileStream(
                        logPath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite),
                    new UTF8Encoding(false))
                { AutoFlush = true };
            }

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                lock (gate)
                {
                    original.Write(value);
                    try
                    {
                        file.Write(value);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            public override void Write(string? value)
            {
                lock (gate)
                {
                    original.Write(value);
                    try
                    {
                        file.Write(value);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            public override void WriteLine(string? value)
            {
                lock (gate)
                {
                    original.WriteLine(value);
                    try
                    {
                        file.WriteLine(value);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try
                    {
                        file.Dispose();
                    }
                    catch
                    {
                        // ignore
                    }
                }

                base.Dispose(disposing);
            }
        }
    }
}
