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
            lock (AttachLock)
            {
                if (attached && activeDuplex != null && ReferenceEquals(Console.Out, activeDuplex))
                {
                    return;
                }

                try
                {
                    DetachConsoleMirroringUnsafe();

                    string dir = Path.GetDirectoryName(LogFilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    TextWriter prev = Console.Out;
                    activeDuplex = new DuplexConsoleWriter(prev ?? TextWriter.Null, LogFilePath);
                    Console.SetOut(activeDuplex);
                    attached = true;
                    activeDuplex.WriteLine(
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] 插件 Console 镜像已就绪 → {LogFilePath}");
                    Debug.WriteLine("Console 已镜像到 AppData SolidWorksAddinStudy\\plugin_runtime_log.txt（无实时窗口）");
                }
                catch (Exception ex)
                {
                    attached = false;
                    activeDuplex = null;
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
                    DetachConsoleMirroringUnsafe();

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

                EnsureConsoleMirroring();
            }

            return "";
        }

        private static void DetachConsoleMirroringUnsafe()
        {
            if (activeDuplex == null)
            {
                attached = false;
                return;
            }

            TextWriter orig = activeDuplex.OriginalWriter;
            if (ReferenceEquals(Console.Out, activeDuplex))
            {
                Console.SetOut(orig);
            }

            activeDuplex.Dispose();
            activeDuplex = null;
            attached = false;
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
                    WriteFileFirst(() => file.Write(value));
                    WriteOriginalSafe(() => original.Write(value));
                }
            }

            public override void Write(string? value)
            {
                lock (gate)
                {
                    WriteFileFirst(() => file.Write(value));
                    WriteOriginalSafe(() => original.Write(value));
                }
            }

            public override void WriteLine(string? value)
            {
                lock (gate)
                {
                    WriteFileFirst(() => file.WriteLine(value));
                    WriteOriginalSafe(() => original.WriteLine(value));
                }
            }

            public override void Flush()
            {
                lock (gate)
                {
                    try
                    {
                        file.Flush();
                    }
                    catch
                    {
                        // ignore
                    }

                    try
                    {
                        original.Flush();
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            private static void WriteFileFirst(Action writeFile)
            {
                try
                {
                    writeFile();
                }
                catch
                {
                    // ignore
                }
            }

            private static void WriteOriginalSafe(Action writeOriginal)
            {
                try
                {
                    writeOriginal();
                }
                catch
                {
                    // SW 宿主常无控制台；原 Console.Out 抛错时仍须写文件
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
