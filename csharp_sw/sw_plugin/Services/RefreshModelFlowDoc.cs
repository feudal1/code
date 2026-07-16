using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 将最近一次「刷新模型」各阶段耗时写回 <c>share/docs/refresh_model_flow.md</c>，
    /// 方便在流程图文档中直接查看每步耗时。
    /// </summary>
    public static class RefreshModelFlowDoc
    {
        private const string RuntimeSectionHeader = "## 最近运行耗时";

        public static void WriteRuntimeTiming(
            string assemblyPath,
            IReadOnlyList<RefreshTimingRow> rows,
            long totalMs,
            string? mdFilePath = null)
        {
            string? path = mdFilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = TryFindFlowDocPath();
            }

            if (string.IsNullOrWhiteSpace(path) || rows == null || rows.Count == 0)
            {
                return;
            }

            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string originalContent = File.Exists(path)
                    ? File.ReadAllText(path, Encoding.UTF8)
                    : string.Empty;

                string runtimeSection = BuildRuntimeSection(assemblyPath, rows, totalMs);
                string newContent = MergeRuntimeSection(originalContent, runtimeSection);
                File.WriteAllText(path, newContent, Encoding.UTF8);
                System.Diagnostics.Debug.WriteLine($"RefreshModelFlowDoc: 已更新运行时耗时到 {path}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RefreshModelFlowDoc.WriteRuntimeTiming: {ex.Message}");
            }
        }

        private static string? TryFindFlowDocPath()
        {
            string? current;
            try
            {
                current = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            }
            catch
            {
                current = AppDomain.CurrentDomain.BaseDirectory;
            }

            for (int i = 0; i < 10; i++)
            {
                if (string.IsNullOrWhiteSpace(current))
                {
                    break;
                }

                string candidate = Path.Combine(current, "share", "docs", "refresh_model_flow.md");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                string? parent = Directory.GetParent(current)?.FullName;
                current = parent;
            }

            return null;
        }

        private static string BuildRuntimeSection(
            string assemblyPath,
            IReadOnlyList<RefreshTimingRow> rows,
            long totalMs)
        {
            var sb = new StringBuilder();
            sb.AppendLine(RuntimeSectionHeader);
            sb.AppendLine();
            sb.AppendLine($"- 装配体：`{assemblyPath}`");
            sb.AppendLine($"- 记录时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"- 总耗时：**{totalMs} ms**");
            sb.AppendLine();
            sb.AppendLine("| 阶段 | 耗时 (ms) | 队列/零件数 | 备注 |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (RefreshTimingRow row in rows)
            {
                string countText = row.QueueCount.HasValue ? row.QueueCount.Value.ToString() : "-";
                string noteText = string.IsNullOrWhiteSpace(row.Note) ? "-" : row.Note;
                sb.AppendLine($"| {row.Stage} | {row.Ms} | {countText} | {noteText} |");
            }

            sb.AppendLine();
            return sb.ToString();
        }

        private static string MergeRuntimeSection(string originalContent, string runtimeSection)
        {
            if (string.IsNullOrWhiteSpace(originalContent))
            {
                return runtimeSection;
            }

            int index = originalContent.IndexOf(RuntimeSectionHeader, StringComparison.Ordinal);
            if (index < 0)
            {
                return originalContent.TrimEnd() + "\n\n" + runtimeSection;
            }

            string before = originalContent.Substring(0, index);
            return before.TrimEnd() + "\n\n" + runtimeSection;
        }
    }

    public sealed class RefreshTimingRow
    {
        public string Stage { get; set; } = string.Empty;
        public long Ms { get; set; }
        public int? QueueCount { get; set; }
        public string? Note { get; set; }
    }
}
