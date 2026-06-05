using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace tools
{
    /// <summary>
    /// 批量导出/刷新等操作的耗时专写日志（TSV，便于 Excel 透视），与 Console 输出窗口分离。
    /// 默认路径：%AppData%\SolidWorksAddinStudy\perf_timing.log
    /// </summary>
    public static class PerfTimingLog
    {
        private static readonly object Gate = new object();
        private static string? _activeSession;

        public static string LogFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "perf_timing.log");

        /// <summary>新会话：写分隔行与 TSV 表头（若文件为空或距上次写入较久则重复写表头）。</summary>
        public static void BeginSession(string operation, string? context = null)
        {
            lock (Gate)
            {
                try
                {
                    EnsureDirectory();
                    _activeSession = operation ?? string.Empty;
                    string ts = FormatTimestamp(DateTime.Now);
                    using var writer = OpenAppendWriter();
                    writer.WriteLine();
                    writer.WriteLine($"# SESSION_BEGIN\t{ts}\toperation={_activeSession}\t{SanitizeContext(context)}");
                    writer.WriteLine(
                        "timestamp\toperation\tcategory\tpart_name\topen_ms\tcategory_ms\taction_ms\tclose_ms\treload_ms\tactivate_ms\tclose_doc_ms\ttotal_ms\tkcheck_ms\tfix_bends_ms\texport_ms\texported\tqueue_count\tsheet_metal_count\tskipped_count\tnote");
                    writer.Flush();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"PerfTimingLog.BeginSession: {ex.Message}");
                }
            }

            Console.WriteLine($"[性能日志] 耗时记录: {LogFilePath} （会话: {operation}）");
        }

        public static void EndSession(string operation, long totalMs, string? note = null)
        {
            lock (Gate)
            {
                try
                {
                    EnsureDirectory();
                    string ts = FormatTimestamp(DateTime.Now);
                    using var writer = OpenAppendWriter();
                    writer.WriteLine(
                        $"{ts}\t{operation}\tsession_end\t\t\t\t\t\t{totalMs}\t\t\t\t\t\t\t{Escape(note ?? string.Empty)}");
                    writer.WriteLine($"# SESSION_END\t{ts}\toperation={operation}\ttotal_ms={totalMs}");
                    writer.Flush();
                    _activeSession = null;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"PerfTimingLog.EndSession: {ex.Message}");
                }
            }

            Console.WriteLine($"[性能日志] 会话结束 ({operation}) {totalMs}ms → {LogFilePath}");
        }

        public static void WriteRow(
            string category,
            string? partName = null,
            long? openMs = null,
            long? categoryMs = null,
            long? actionMs = null,
            long? closeMs = null,
            long? reloadMs = null,
            long? activateMs = null,
            long? closeDocMs = null,
            long? totalMs = null,
            long? kcheckMs = null,
            long? fixBendsMs = null,
            long? exportMs = null,
            int? exported = null,
            int? queueCount = null,
            int? sheetMetalCount = null,
            int? skippedCount = null,
            string? note = null)
        {
            lock (Gate)
            {
                try
                {
                    EnsureDirectory();
                    string ts = FormatTimestamp(DateTime.Now);
                    string op = _activeSession ?? string.Empty;
                    using var writer = OpenAppendWriter();
                    writer.WriteLine(string.Join(
                        "\t",
                        ts,
                        op,
                        category,
                        Escape(partName ?? string.Empty),
                        FormatMs(openMs),
                        FormatMs(categoryMs),
                        FormatMs(actionMs),
                        FormatMs(closeMs),
                        FormatMs(reloadMs),
                        FormatMs(activateMs),
                        FormatMs(closeDocMs),
                        FormatMs(totalMs),
                        FormatMs(kcheckMs),
                        FormatMs(fixBendsMs),
                        FormatMs(exportMs),
                        exported?.ToString() ?? string.Empty,
                        queueCount?.ToString() ?? string.Empty,
                        sheetMetalCount?.ToString() ?? string.Empty,
                        skippedCount?.ToString() ?? string.Empty,
                        Escape(note ?? string.Empty)));
                    writer.Flush();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"PerfTimingLog.WriteRow: {ex.Message}");
                }
            }
        }

        private static StreamWriter OpenAppendWriter() =>
            new StreamWriter(
                new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            { AutoFlush = false };

        private static void EnsureDirectory()
        {
            string? dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static string FormatTimestamp(DateTime dt) =>
            dt.ToString("yyyy-MM-dd HH:mm:ss.fff");

        private static string FormatMs(long? ms) => ms.HasValue ? ms.Value.ToString() : string.Empty;

        private static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private static string SanitizeContext(string? context) =>
            string.IsNullOrWhiteSpace(context) ? string.Empty : $"context={Escape(context.Trim())}";
    }
}
