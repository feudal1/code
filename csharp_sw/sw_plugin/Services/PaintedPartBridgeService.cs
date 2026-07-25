using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using tools;

namespace SolidWorksAddinStudy.Services
{
    public sealed class PaintedPartBridgeMarkResult
    {
        public string PartName { get; set; } = string.Empty;

        public string DocumentPath { get; set; } = string.Empty;

        public string PartType { get; set; } = string.Empty;

        public bool Success { get; set; }

        public string Message { get; set; } = string.Empty;

        public bool IsPainted { get; set; }

        public string PaintColor { get; set; } = string.Empty;

        public double SimilarityScore { get; set; }
    }

    /// <summary>HTTP / AI 桥：批量或单件标注喷漆件（向量库 + 文档「喷漆颜色」）。</summary>
    public static class PaintedPartBridgeService
    {
        public static bool TryMarkDocument(
            SldWorks swApp,
            string documentPath,
            string paintColor,
            out PaintedPartBridgeMarkResult result,
            out string? errorMessage)
        {
            result = new PaintedPartBridgeMarkResult();
            errorMessage = null;

            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            string path = documentPath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path))
            {
                errorMessage = "documentPath 不能为空";
                return false;
            }

            string normalizedColor = PaintedPartMarkHelper.NormalizePaintColorInput(paintColor);
            if (normalizedColor.Length == 0)
            {
                errorMessage = "paintColor 不能为空（如 RAL7001灰色、7001、喷漆7001）";
                return false;
            }

            result.PartName = Path.GetFileNameWithoutExtension(path);
            result.DocumentPath = path;
            result.PartType = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) ? "组合件" : "零件";
            result.PaintColor = normalizedColor;

            if (!PaintedPartMarkHelper.TryMarkWithPaintColor(swApp, path, normalizedColor, out string markMsg))
            {
                result.Success = false;
                result.Message = markMsg;
                errorMessage = markMsg;
                return false;
            }

            PaintedPartVectorStore.Initialize();
            result.IsPainted = PaintedPartVectorStore.TryIsPaintedPart(path, out bool painted) && painted;
            result.Success = true;
            result.Message = markMsg;
            return true;
        }

        public static bool TryMarkAssemblyTargets(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string? nameKeyword,
            string paintColor,
            bool onlySubAssemblies,
            IReadOnlyList<string>? explicitDocumentPaths,
            out string assemblyPath,
            out List<PaintedPartBridgeMarkResult> results,
            out string? errorMessage)
        {
            assemblyPath = string.Empty;
            results = new List<PaintedPartBridgeMarkResult>();
            errorMessage = null;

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

            string normalizedColor = PaintedPartMarkHelper.NormalizePaintColorInput(paintColor);
            if (normalizedColor.Length == 0)
            {
                errorMessage = "paintColor 不能为空（如 RAL7001灰色、7001、喷漆7001）";
                return false;
            }

            assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(assemblyPath))
            {
                errorMessage = "请先保存装配体文件";
                return false;
            }

            List<string> targetPaths = BuildTargetPaths(
                swApp,
                assemblyModel,
                nameKeyword,
                onlySubAssemblies,
                explicitDocumentPaths,
                out string? buildErr);
            if (buildErr != null)
            {
                errorMessage = buildErr;
                return false;
            }

            if (targetPaths.Count == 0)
            {
                string kw = (nameKeyword ?? string.Empty).Trim();
                errorMessage = onlySubAssemblies && kw.Length > 0
                    ? $"装配体中未找到名称含「{kw}」的子装配体"
                    : "未找到可标注的目标文档";
                return false;
            }

            foreach (string path in targetPaths)
            {
                var row = new PaintedPartBridgeMarkResult
                {
                    PartName = Path.GetFileNameWithoutExtension(path),
                    DocumentPath = path,
                    PartType = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) ? "组合件" : "零件",
                    PaintColor = normalizedColor,
                };

                if (PaintedPartMarkHelper.TryMarkWithPaintColor(swApp, path, normalizedColor, out string markMsg))
                {
                    PaintedPartVectorStore.Initialize();
                    row.Success = true;
                    row.Message = markMsg;
                    row.IsPainted = PaintedPartVectorStore.TryIsPaintedPart(path, out bool painted) && painted;
                }
                else
                {
                    row.Success = false;
                    row.Message = markMsg;
                }

                results.Add(row);
            }

            return true;
        }

        private static List<string> BuildTargetPaths(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string? nameKeyword,
            bool onlySubAssemblies,
            IReadOnlyList<string>? explicitDocumentPaths,
            out string? errorMessage)
        {
            errorMessage = null;
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (explicitDocumentPaths != null && explicitDocumentPaths.Count > 0)
            {
                foreach (string raw in explicitDocumentPaths)
                {
                    string path = raw?.Trim() ?? string.Empty;
                    if (path.Length == 0 || seen.Contains(path))
                    {
                        continue;
                    }

                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(path);
                    if (!ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (onlySubAssemblies && !path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    seen.Add(path);
                    paths.Add(path);
                }

                return paths;
            }

            string keyword = (nameKeyword ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                errorMessage = "请提供 keyword（名称过滤）或 documentPaths（显式路径列表）";
                return paths;
            }

            if (onlySubAssemblies)
            {
                foreach (string path in AssemblyComponentKeywordScope.CollectMatchingSubassemblyPaths(
                             assemblyModel,
                             keyword))
                {
                    if (seen.Add(path))
                    {
                        paths.Add(path);
                    }
                }

                return paths;
            }

            if (!AssemblyPartPathService.TryCollectFromAssembly(
                    swApp,
                    assemblyModel,
                    keyword,
                    out _,
                    out List<AssemblyPartFileInfo> rows,
                    out string collectErr))
            {
                errorMessage = collectErr;
                return paths;
            }

            foreach (AssemblyPartFileInfo row in rows)
            {
                string path = row.PartPath?.Trim() ?? string.Empty;
                if (path.Length == 0 || seen.Contains(path))
                {
                    continue;
                }

                seen.Add(path);
                paths.Add(path);
            }

            return paths;
        }

        /// <summary>按装配体 BOM 零件名称查询路径与喷漆标注（不修改文档）。</summary>
        public static bool TryQueryByPartName(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string partNameKeyword,
            bool onlySubAssemblies,
            out string assemblyPath,
            out List<PaintedPartBridgeMarkResult> results,
            out string? errorMessage)
        {
            assemblyPath = string.Empty;
            results = new List<PaintedPartBridgeMarkResult>();
            errorMessage = null;

            if (!TryResolveTargetsByPartName(
                    swApp,
                    assemblyModel,
                    partNameKeyword,
                    onlySubAssemblies,
                    out assemblyPath,
                    out List<AssemblyPartFileInfo> targets,
                    out errorMessage))
            {
                return false;
            }

            PaintedPartVectorStore.Initialize();
            foreach (AssemblyPartFileInfo target in targets)
            {
                string path = target.PartPath?.Trim() ?? string.Empty;
                var row = new PaintedPartBridgeMarkResult
                {
                    PartName = target.PartName ?? Path.GetFileNameWithoutExtension(path),
                    DocumentPath = path,
                    PartType = target.PartType ?? string.Empty,
                    Success = true,
                };

                if (PaintedPartMarkHelper.TryReadPaintInfo(swApp, path, out bool inVectorStore, out string paintColor, out double similarityScore, out string? bestMatchName))
                {
                    row.IsPainted = inVectorStore;
                    row.PaintColor = paintColor;
                    row.SimilarityScore = similarityScore;
                    string best = string.IsNullOrWhiteSpace(bestMatchName) ? "(无)" : bestMatchName.Trim();
                    row.Message = inVectorStore
                        ? $"喷漆件库已标注（与 {best} 相似度 {similarityScore:F2}）；喷漆颜色：{(string.IsNullOrWhiteSpace(paintColor) ? "(空)" : paintColor)}"
                        : $"喷漆件库未标注（与 {best} 最相似得分 {similarityScore:F2}）；喷漆颜色：{(string.IsNullOrWhiteSpace(paintColor) ? "(空)" : paintColor)}";
                }
                else
                {
                    row.Message = "读取喷漆信息失败";
                }

                results.Add(row);
            }

            return true;
        }

        /// <summary>按装配体 BOM 零件名称解析路径并标注喷漆（向量库 + 文档「喷漆颜色」）。</summary>
        public static bool TryMarkByPartName(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string partNameKeyword,
            string paintColor,
            bool onlySubAssemblies,
            out string assemblyPath,
            out List<PaintedPartBridgeMarkResult> results,
            out string? errorMessage)
        {
            assemblyPath = string.Empty;
            results = new List<PaintedPartBridgeMarkResult>();
            errorMessage = null;

            if (!TryResolveTargetsByPartName(
                    swApp,
                    assemblyModel,
                    partNameKeyword,
                    onlySubAssemblies,
                    out assemblyPath,
                    out List<AssemblyPartFileInfo> targets,
                    out errorMessage))
            {
                return false;
            }

            string normalizedColor = PaintedPartMarkHelper.NormalizePaintColorInput(paintColor);
            if (normalizedColor.Length == 0)
            {
                errorMessage = "paintColor 不能为空（如 RAL7001灰色、7001、喷漆7001）";
                return false;
            }

            foreach (AssemblyPartFileInfo target in targets)
            {
                string path = target.PartPath?.Trim() ?? string.Empty;
                if (!TryMarkDocument(swApp, path, normalizedColor, out PaintedPartBridgeMarkResult row, out _))
                {
                    row.PartName = target.PartName ?? Path.GetFileNameWithoutExtension(path);
                    row.DocumentPath = path;
                    row.PartType = target.PartType ?? string.Empty;
                    row.PaintColor = normalizedColor;
                }

                results.Add(row);
            }

            return true;
        }

        private static bool TryResolveTargetsByPartName(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string partNameKeyword,
            bool onlySubAssemblies,
            out string assemblyPath,
            out List<AssemblyPartFileInfo> targets,
            out string? errorMessage)
        {
            assemblyPath = string.Empty;
            targets = new List<AssemblyPartFileInfo>();
            errorMessage = null;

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

            string keyword = (partNameKeyword ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                errorMessage = "partName / keyword 不能为空";
                return false;
            }

            assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(assemblyPath))
            {
                errorMessage = "请先保存装配体文件";
                return false;
            }

            if (onlySubAssemblies)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in AssemblyComponentKeywordScope.CollectMatchingSubassemblyPaths(
                             assemblyModel,
                             keyword))
                {
                    if (!seen.Add(path))
                    {
                        continue;
                    }

                    string partName = Path.GetFileNameWithoutExtension(path);
                    targets.Add(
                        new AssemblyPartFileInfo
                        {
                            PartName = partName,
                            PartType = "组合件",
                            PartPath = path,
                        });
                }
            }
            else if (!AssemblyPartPathService.TryCollectFromAssembly(
                         swApp,
                         assemblyModel,
                         keyword,
                         out _,
                         out targets,
                         out string collectErr))
            {
                errorMessage = collectErr;
                return false;
            }

            if (targets.Count == 0)
            {
                errorMessage = onlySubAssemblies
                    ? $"装配体中未找到名称含「{keyword}」的子装配体"
                    : $"装配体中未找到名称含「{keyword}」的零件/子装配体";
                return false;
            }

            return true;
        }
    }
}
