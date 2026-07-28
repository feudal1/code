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
    /// 在刷新合并后按磁盘事实收紧「已出图」，避免删了装配体侧 DWG 仍显示已出图。
    /// </summary>
    public static class PartDrawingStatusSanitizer
    {
        /// <summary>
        /// DWG 列：仅认装配体文件夹下的工程图 DWG；装配体侧不存在时将「已出图」降为「未出图」。
        /// 不因零件旁仍有 <c>.slddrw</c> 或零件目录下的 DWG 而保留「已出图」。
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

            string? asmDir = string.IsNullOrWhiteSpace(assemblyDirectoryForDrawingDwg)
                ? null
                : assemblyDirectoryForDrawingDwg.Trim();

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
                    if (!string.IsNullOrEmpty(asmDir)
                        && DwgOutputPaths.AssemblySideDrawingDwgExists(partPath, asmDir))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(asmDir) && swApp != null)
                    {
                        ModelDoc2? opened = TryGetAlreadyOpenModelByPath(swApp, partPath);
                        if (opened != null
                            && DwgOutputPaths.ExportedDrawingDwgExists(partPath, opened, asmDir))
                        {
                            continue;
                        }
                    }

                    // 无装配体目录时无法按装配体侧校验，不擅自降级
                    if (string.IsNullOrEmpty(asmDir))
                    {
                        continue;
                    }

                    p.IsDrawn = "未出图";
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusSanitizer clamp({p.PartName}): {ex.Message}");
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
