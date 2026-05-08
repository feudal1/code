using System;
using System.Collections.Generic;
using System.IO;
using SolidWorksAddinStudy;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 在刷新合并后按磁盘事实收紧「已出图」，避免删了工程图仍显示已出图。
    /// </summary>
    public static class PartDrawingStatusSanitizer
    {
        /// <summary>
        /// 与零件同目录、同主文件名的 <c>.slddrw</c> 不存在时，将「已出图」降为「未出图」（常见本地工程图约定）。
        /// </summary>
        public static void ClampDrawnWhenSiblingEngineeringDrawingMissing(List<PartStatusInfo> parts)
        {
            if (parts == null || parts.Count == 0)
            {
                return;
            }

            foreach (PartStatusInfo p in parts)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                {
                    continue;
                }

                if (!IsDrawnYes(p.IsDrawn))
                {
                    continue;
                }

                string partPath = (p.PartPath ?? string.Empty).Trim();
                if (partPath.Length == 0)
                {
                    continue;
                }

                try
                {
                    string? dir = Path.GetDirectoryName(partPath);
                    string baseName = Path.GetFileNameWithoutExtension(partPath);
                    if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
                    {
                        continue;
                    }

                    string drwPath = Path.Combine(dir, baseName + ".slddrw");
                    if (!File.Exists(drwPath))
                    {
                        p.IsDrawn = "未出图";
                    }
                }
                catch
                {
                    // 路径非法时跳过
                }
            }
        }

        private static bool IsDrawnYes(string? isDrawn)
        {
            return string.Equals((isDrawn ?? string.Empty).Trim(), "已出图", StringComparison.Ordinal);
        }
    }
}
