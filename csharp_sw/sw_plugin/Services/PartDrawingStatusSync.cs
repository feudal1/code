using System;
using System.Diagnostics;
using System.IO;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图状态页增量同步：标注类别 / newdrw 等局部操作后更新 assistant JSON，无需整表 refresh。
    /// </summary>
    public static class PartDrawingStatusSync
    {
        public static void AfterHasSlddrwCreated(string partFullPath, string? assemblyPathHint = null)
        {
            string path = (partFullPath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return;
            }

            try
            {
                string asm = ResolveAssemblyPath(assemblyPathHint);
                // newdrw 每次都刷新一次；没有工程图时也要把状态明确写成「无SLDDRW」。
                PartDrawingStatusPublisher.TryApplyHasSlddrwFromPart(path, asm, out _, out _);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusSync.AfterHasSlddrwCreated: {ex.Message}");
            }
        }

        public static void AfterPartTypeMarked(
            string partFullPath,
            string partName,
            string partType,
            string? assemblyPathHint = null)
        {
            string path = (partFullPath ?? string.Empty).Trim();
            string type = (partType ?? string.Empty).Trim();
            if (path.Length == 0 || type.Length == 0)
            {
                return;
            }

            string name = (partName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                name = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            }

            if (name.Length == 0)
            {
                return;
            }

            try
            {
                string asm = ResolveAssemblyPath(assemblyPathHint);
                PartDrawingStatusPublisher.TryApplyPartType(path, name, type, asm, out _, out _);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusSync.AfterPartTypeMarked: {ex.Message}");
            }
        }

        /// <summary>newdrw 完成后写入质检摘要；<paramref name="checkError"/> 为空则清空 CheckError。</summary>
        public static void AfterDrawingCheckIssue(
            string partFullPath,
            string? checkError,
            string? assemblyPathHint = null)
        {
            string path = (partFullPath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return;
            }

            try
            {
                string asm = ResolveAssemblyPath(assemblyPathHint);
                PartDrawingStatusPublisher.TryApplyCheckError(path, checkError, asm, out _, out _);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusSync.AfterDrawingCheckIssue: {ex.Message}");
            }
        }

        private static string ResolveAssemblyPath(string? assemblyPathHint)
        {
            string hint = (assemblyPathHint ?? string.Empty).Trim();
            if (hint.Length > 0)
            {
                return hint;
            }

            return WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? string.Empty;
        }
    }
}
