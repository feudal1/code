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
        /// <param name="nameKeyword">非空时仅保留零件名或子装配体名包含该子串的行（忽略大小写）；子装配体关键字会展开其下全部零件并包含 .sldasm 本身。</param>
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

                if (keyword.Length == 0)
                {
                    AddBomRows(bomRows, seenPaths, rows, partNameFilter: null);
                    return true;
                }

                var asmDoc = (AssemblyDoc)assemblyModel;
                object[] rawComponents = (asmDoc.GetComponents(false) as object[]) ?? Array.Empty<object>();

                AssemblyComponentKeywordScope.ResolveKeywordFilter(
                    rawComponents,
                    keyword,
                    "",
                    out string scopeKeyword,
                    out string partKeyword,
                    out string filterMode,
                    out List<string> scopePrefixes);

                if (filterMode == "part" || (scopePrefixes.Count == 0 && string.IsNullOrEmpty(scopeKeyword)))
                {
                    AddBomRows(bomRows, seenPaths, rows, partNameFilter: keyword);
                    AddBomRowsByPathKeyword(bomRows, seenPaths, rows, keyword);
                    TryAddSubassemblyFromMatchedPathFolders(rows, seenPaths, keyword);
                    AddSubassemblyRowsFromComponentTree(assemblyModel, seenPaths, rows, keyword);
                    return true;
                }

                var bomByPath = bomRows
                    .Where(r => r != null && !string.IsNullOrWhiteSpace(r.PartPath))
                    .GroupBy(r => r.PartPath.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (object obj in rawComponents)
                {
                    if (obj is not Component2 comp || comp.IsSuppressed())
                    {
                        continue;
                    }

                    string instancePath = AssemblyComponentKeywordScope.BuildComponentInstancePath(comp);
                    string path = AssemblyComponentKeywordScope.SafeComponentPath(comp);
                    if (string.IsNullOrEmpty(path))
                    {
                        continue;
                    }

                    bool inScope = scopePrefixes.Count > 0
                        ? AssemblyComponentKeywordScope.InstancePathInScope(instancePath, scopePrefixes)
                        : !string.IsNullOrEmpty(scopeKeyword)
                            && instancePath.IndexOf(scopeKeyword, StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!inScope)
                    {
                        continue;
                    }

                    if (AssemblyComponentKeywordScope.IsSubassemblyPath(path))
                    {
                        TryAddFileRow(rows, seenPaths, path, comp, bomByPath, partTypeFallback: "组合件");
                        continue;
                    }

                    if (filterMode == "subassembly")
                    {
                        continue;
                    }

                    if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(partKeyword)
                        && !AssemblyComponentKeywordScope.PartOwnNameMatches(comp, path, partKeyword))
                    {
                        continue;
                    }

                    TryAddFileRow(rows, seenPaths, path, comp, bomByPath, partTypeFallback: "");
                }

                if (filterMode == "both")
                {
                    AddBomRows(bomRows, seenPaths, rows, partNameFilter: keyword);
                }

                AddBomRowsByPathKeyword(bomRows, seenPaths, rows, keyword);
                TryAddSubassemblyFromMatchedPathFolders(rows, seenPaths, keyword);
                AddSubassemblyRowsFromComponentTree(assemblyModel, seenPaths, rows, keyword);

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPartPathService.TryCollectFromAssembly: {ex}");
                errorMessage = ex.Message;
                return false;
            }
        }

        private static void AddBomRows(
            IEnumerable<TaskPaneBomPartRow> bomRows,
            HashSet<string> seenPaths,
            List<AssemblyPartFileInfo> rows,
            string? partNameFilter)
        {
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

                if (!string.IsNullOrEmpty(partNameFilter)
                    && partName.IndexOf(partNameFilter, StringComparison.OrdinalIgnoreCase) < 0)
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
        }

        private static void AddBomRowsByPathKeyword(
            IEnumerable<TaskPaneBomPartRow> bomRows,
            HashSet<string> seenPaths,
            List<AssemblyPartFileInfo> rows,
            string keyword)
        {
            foreach (TaskPaneBomPartRow r in bomRows)
            {
                if (r == null)
                {
                    continue;
                }

                string partPath = (r.PartPath ?? string.Empty).Trim();
                if (partPath.Length == 0 || !PartPathContainsKeyword(partPath, keyword))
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
                        PartName = (r.PartName ?? string.Empty).Trim(),
                        PartType = r.PartType ?? string.Empty,
                        Quantity = r.Quantity ?? string.Empty,
                        PartPath = partPath,
                        DrawingPath = drawingPath,
                        HasDrawing = drawingPath.Length > 0
                    });
            }
        }

        /// <summary>路径段命中关键字时，尝试补全同级 <c>子装配体名.SLDASM</c>（BOM 扁平模式常不含子装配体行）。</summary>
        private static void TryAddSubassemblyFromMatchedPathFolders(
            List<AssemblyPartFileInfo> rows,
            HashSet<string> seenPaths,
            string keyword)
        {
            var folderHits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyPartFileInfo row in rows)
            {
                string? folder = FindMatchingPathFolder(row.PartPath, keyword);
                if (!string.IsNullOrEmpty(folder))
                {
                    folderHits.Add(folder);
                }
            }

            foreach (string folder in folderHits)
            {
                string folderName = Path.GetFileName(folder.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(folderName))
                {
                    continue;
                }

                string asmPath = Path.Combine(folder, folderName + ".SLDASM");
                if (!File.Exists(asmPath) || !seenPaths.Add(asmPath))
                {
                    continue;
                }

                string drwPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(asmPath);
                rows.Add(
                    new AssemblyPartFileInfo
                    {
                        PartName = folderName,
                        PartType = "组合件",
                        Quantity = string.Empty,
                        PartPath = asmPath,
                        DrawingPath = drwPath,
                        HasDrawing = drwPath.Length > 0
                    });
            }
        }

        private static void AddSubassemblyRowsFromComponentTree(
            ModelDoc2 assemblyModel,
            HashSet<string> seenPaths,
            List<AssemblyPartFileInfo> rows,
            string keyword)
        {
            foreach (string path in AssemblyComponentKeywordScope.CollectMatchingSubassemblyPaths(assemblyModel, keyword))
            {
                if (!seenPaths.Add(path))
                {
                    continue;
                }

                string partName = Path.GetFileNameWithoutExtension(path);
                string drwPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(path);
                rows.Add(
                    new AssemblyPartFileInfo
                    {
                        PartName = partName,
                        PartType = "组合件",
                        Quantity = string.Empty,
                        PartPath = path,
                        DrawingPath = drwPath,
                        HasDrawing = drwPath.Length > 0
                    });
            }
        }

        private static bool PartPathContainsKeyword(string partPath, string keyword)
        {
            if (string.IsNullOrEmpty(partPath) || string.IsNullOrEmpty(keyword))
            {
                return false;
            }

            foreach (string segment in partPath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (AssemblyComponentKeywordScope.NameContainsKeyword(segment, keyword))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? FindMatchingPathFolder(string partPath, string keyword)
        {
            string? dir = Path.GetDirectoryName(partPath);
            while (!string.IsNullOrEmpty(dir))
            {
                string folderName = Path.GetFileName(dir);
                if (AssemblyComponentKeywordScope.NameContainsKeyword(folderName, keyword))
                {
                    return dir;
                }

                dir = Path.GetDirectoryName(dir);
            }

            return null;
        }

        private static void TryAddFileRow(
            List<AssemblyPartFileInfo> rows,
            HashSet<string> seenPaths,
            string path,
            Component2 comp,
            IReadOnlyDictionary<string, TaskPaneBomPartRow> bomByPath,
            string partTypeFallback)
        {
            if (!seenPaths.Add(path))
            {
                return;
            }

            if (bomByPath.TryGetValue(path, out TaskPaneBomPartRow? bomRow) && bomRow != null)
            {
                string drawingPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(path);
                rows.Add(
                    new AssemblyPartFileInfo
                    {
                        PartName = (bomRow.PartName ?? string.Empty).Trim(),
                        PartType = bomRow.PartType ?? partTypeFallback,
                        Quantity = bomRow.Quantity ?? string.Empty,
                        PartPath = path,
                        DrawingPath = drawingPath,
                        HasDrawing = drawingPath.Length > 0
                    });
                return;
            }

            string fileName = Path.GetFileNameWithoutExtension(path);
            string leafName = AssemblyComponentKeywordScope.GetComponentLeafName(comp);
            string partName = !string.IsNullOrEmpty(fileName) ? fileName : leafName;
            string partType = partTypeFallback;
            if (string.IsNullOrEmpty(partType))
            {
                partType = AssemblyComponentKeywordScope.IsSubassemblyPath(path) ? "组合件" : "机加件";
            }

            string drwPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(path);
            rows.Add(
                new AssemblyPartFileInfo
                {
                    PartName = partName,
                    PartType = partType,
                    Quantity = string.Empty,
                    PartPath = path,
                    DrawingPath = drwPath,
                    HasDrawing = drwPath.Length > 0
                });
        }
    }
}
