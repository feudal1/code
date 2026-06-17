using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 从装配体 BOM 采集零件 <c>.sldprt</c> / <c>.sldasm</c> 与同级 <c>.slddrw</c> 磁盘路径（供 Cursor / HTTP 桥接）。
    /// </summary>
    public sealed class AssemblyPartFileInfo
    {
        public string PartName { get; set; } = string.Empty;

        public string PartType { get; set; } = string.Empty;

        public string Quantity { get; set; } = string.Empty;

        public string PartPath { get; set; } = string.Empty;

        public string DrawingPath { get; set; } = string.Empty;

        public bool HasDrawing { get; set; }
    }

    public static class AssemblyPartPathService
    {
        /// <summary>
        /// 须在 SolidWorks 主线程调用：从装配体 BOM 列出各零件文件路径及同级工程图路径（按零件路径去重）。
        /// </summary>
        /// <param name="nameKeyword">非空时仅保留零件名包含该子串的行（忽略大小写）。</param>
        public static bool TryCollectFromAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string? nameKeyword,
            out string assemblyPath,
            out List<AssemblyPartFileInfo> rows,
            out string errorMessage)
        {
            assemblyPath = string.Empty;
            rows = new List<AssemblyPartFileInfo>();
            errorMessage = string.Empty;

            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "当前文档不是装配体";
                return false;
            }

            assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(assemblyPath))
            {
                errorMessage = "请先保存装配体文件";
                return false;
            }

            try
            {
                List<TaskPaneBomPartRow>? bomRows =
                    asm2bom.CollectPartRowsForTaskPaneAsync(swApp, assemblyModel).GetAwaiter().GetResult();
                if (bomRows == null)
                {
                    errorMessage = "采集 BOM 失败（返回为空）";
                    return false;
                }

                string keyword = (nameKeyword ?? string.Empty).Trim();
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (TaskPaneBomPartRow r in bomRows)
                {
                    if (r == null)
                    {
                        continue;
                    }

                    string partName = (r.PartName ?? string.Empty).Trim();
                    if (partName.Length == 0)
                    {
                        continue;
                    }

                    if (keyword.Length > 0
                        && partName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    string partPath = (r.PartPath ?? string.Empty).Trim();
                    if (partPath.Length == 0)
                    {
                        continue;
                    }

                    if (!seenPaths.Add(partPath))
                    {
                        continue;
                    }

                    string drawingPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(partPath);
                    rows.Add(
                        new AssemblyPartFileInfo
                        {
                            PartName = partName,
                            PartType = r.PartType ?? string.Empty,
                            Quantity = r.Quantity ?? string.Empty,
                            PartPath = partPath,
                            DrawingPath = drawingPath,
                            HasDrawing = drawingPath.Length > 0
                        });
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPartPathService.TryCollectFromAssembly: {ex}");
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
