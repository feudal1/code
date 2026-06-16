using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorksAddinStudy;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件「展开」列：按与 <c>exportdwg</c> 相同的「钣金\{下料}」子目录检测是否已有展开 DWG（兼容旧「展开\{下料}」），
    /// 并额外扫描 <see cref="AssemblyOutputContext.CollectAssemblySideCandidateBaseDirectories"/> 所给出的装配体侧目录（作用域绑定 / 工作项目 / 当前装配体提示）。
    /// </summary>
    public static class PartDrawingExpandStatus
    {
        /// <summary>
        /// 根据零件路径扫描磁盘，将 <see cref="PartStatusInfo.Expanded"/> 设为「已展开」或「未展开」。
        /// </summary>
        /// <param name="assemblyParentDirectory">当前 BOM 所属装配体所在目录；与导出落在装配体侧时一致，用于检测「{文件夹}钣金\下料」。</param>
        /// <param name="assemblyHintForOutputCandidates">用于解析作用域装配体 / 工作项目绑定等候选根目录；通常与当前 BOM 装配体相同。</param>
        public static void ApplyFromFlattenDwgDisk(
            IReadOnlyList<PartStatusInfo> parts,
            string? assemblyParentDirectory = null,
            ModelDoc2? assemblyHintForOutputCandidates = null)
        {
            if (parts == null || parts.Count == 0)
            {
                return;
            }

            string? asmDir = assemblyParentDirectory?.Trim();
            if (string.IsNullOrEmpty(asmDir))
            {
                asmDir = null;
            }

            foreach (PartStatusInfo? p in parts)
            {
                if (p == null)
                {
                    continue;
                }

                p.Expanded = DetectExpanded(p.PartPath, asmDir, assemblyHintForOutputCandidates) ? "已展开" : "未展开";
            }
        }

        private static bool DetectExpanded(string partFullPath, string? assemblyParentDirectory, ModelDoc2? assemblyHintForOutputCandidates)
        {
            string path = (partFullPath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return false;
            }

            string? partDir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(partDir))
            {
                return false;
            }

            string partBase = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(partBase))
            {
                return false;
            }

            var baseDirs = new List<string>();
            TryAddDistinctBaseDir(baseDirs, partDir);
            TryAddDistinctBaseDir(baseDirs, assemblyParentDirectory);
            AssemblyOutputContext.CollectAssemblySideCandidateBaseDirectories(assemblyHintForOutputCandidates, baseDirs);

            foreach (string d in baseDirs)
            {
                if (ExpandedDwgExistsUnderBaseDirectory(d, partBase))
                {
                    return true;
                }
            }

            return false;
        }

        private static void TryAddDistinctBaseDir(List<string> list, string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            string t = dir.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string existing in list)
            {
                if (existing.Equals(t, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            list.Add(t);
        }

        private static bool ExpandedDwgExistsUnderBaseDirectory(string baseDirectory, string partBase)
        {
            string dir = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string folderName = Path.GetFileName(dir);
            string sheetRel = DwgOutputPaths.Get().SheetMetalFolder ?? "下料";
            string[] rootCandidates;
            if (string.IsNullOrWhiteSpace(folderName))
            {
                rootCandidates = new[] { Path.Combine(dir, "钣金"), Path.Combine(dir, "展开") };
            }
            else
            {
                rootCandidates = new[]
                {
                    Path.Combine(dir, "钣金"),
                    Path.Combine(dir, "展开"),
                    Path.Combine(dir, folderName + "钣金"),
                    Path.Combine(dir, folderName + "展开"),
                };
            }

            foreach (string root in rootCandidates)
            {
                string sheetRoot = Path.Combine(root, sheetRel);
                if (!Directory.Exists(sheetRoot))
                {
                    continue;
                }

                if (AnyDwgForPartBase(sheetRoot, partBase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AnyDwgForPartBase(string sheetRoot, string partBase)
        {
            string prefix = partBase + "_";
            try
            {
                foreach (string f in Directory.EnumerateFiles(sheetRoot, "*.dwg", SearchOption.AllDirectories))
                {
                    string fn = Path.GetFileNameWithoutExtension(f);
                    if (fn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 忽略无权访问等
            }

            return false;
        }
    }
}
