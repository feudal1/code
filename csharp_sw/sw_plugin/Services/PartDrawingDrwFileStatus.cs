using System;
using System.Collections.Generic;
using System.IO;
using SolidWorksAddinStudy;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件「SLDDRW」列：检测与零件同目录、同主文件名的 <c>.slddrw</c> 是否存在于磁盘。
    /// </summary>
    public static class PartDrawingDrwFileStatus
    {
        public static void ApplyFromDisk(IReadOnlyList<PartStatusInfo> parts)
        {
            if (parts == null || parts.Count == 0)
            {
                return;
            }

            foreach (PartStatusInfo? p in parts)
            {
                if (p == null)
                {
                    continue;
                }

                p.HasSlddrw = DetectSiblingSlddrw(p.PartPath) ? "有SLDDRW" : "无SLDDRW";
            }
        }

        internal static bool DetectSiblingSlddrw(string? partFullPath)
        {
            string path = (partFullPath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return false;
            }

            try
            {
                string? dir = Path.GetDirectoryName(path);
                string baseName = Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
                {
                    return false;
                }

                string drwPath = Path.Combine(dir, baseName + ".slddrw");
                return File.Exists(drwPath);
            }
            catch
            {
                return false;
            }
        }
    }
}
