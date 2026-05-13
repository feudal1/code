using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorksAddinStudy;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 在刷新合并后按磁盘事实收紧「已出图」，避免删了工程图仍显示已出图。
    /// </summary>
    public static class PartDrawingStatusSanitizer
    {
        /// <summary>
        /// 与零件同目录、同主文件名的 <c>.slddrw</c> 不存在时，将「已出图」降为「未出图」；
        /// 若已提供主装配体目录且 SW 中已打开该零件，则再按 <see cref="DwgOutputPaths.ExportedDrawingDwgExists"/> 判断装配体侧 DWG，避免工程图转 DWG 落在装配体目录时被误降。
        /// </summary>
        public static void ClampDrawnWhenSiblingEngineeringDrawingMissing(
            List<PartStatusInfo> parts,
            string? assemblyDirectoryForDrawingDwg = null,
            SldWorks? swApp = null)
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
                    if (File.Exists(drwPath))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(assemblyDirectoryForDrawingDwg) && swApp != null)
                    {
                        ModelDoc2? opened = TryGetAlreadyOpenModelByPath(swApp, partPath);
                        if (opened != null
                            && DwgOutputPaths.ExportedDrawingDwgExists(
                                partPath,
                                opened,
                                assemblyDirectoryForDrawingDwg.Trim()))
                        {
                            continue;
                        }
                    }

                    p.IsDrawn = "未出图";
                }
                catch
                {
                    // 路径非法时跳过
                }
            }
        }

        private static ModelDoc2? TryGetAlreadyOpenModelByPath(SldWorks swApp, string fullPath)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            try
            {
                string target = Path.GetFullPath(fullPath);
                object? docsObj = swApp.GetDocuments();
                if (docsObj is not object[] docs)
                {
                    return null;
                }

                foreach (object o in docs)
                {
                    if (o is not ModelDoc2 md)
                    {
                        continue;
                    }

                    string? docPath = md.GetPathName();
                    if (string.IsNullOrEmpty(docPath))
                    {
                        continue;
                    }

                    try
                    {
                        if (string.Equals(Path.GetFullPath(docPath), target, StringComparison.OrdinalIgnoreCase))
                        {
                            return md;
                        }
                    }
                    catch
                    {
                        // 忽略无效路径
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusSanitizer.TryGetAlreadyOpenModelByPath: {ex.Message}");
            }

            return null;
        }

        private static bool IsDrawnYes(string? isDrawn)
        {
            return string.Equals((isDrawn ?? string.Empty).Trim(), "已出图", StringComparison.Ordinal);
        }
    }
}
