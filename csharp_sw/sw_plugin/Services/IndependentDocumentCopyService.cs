using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 「实体修改零件尺寸」前置独立：把目标零件/装配体 SaveAs 为同目录 <c>*_副本</c> 新文件。
    /// SaveAs 后内存文档即指向新文件，后续尺寸修改只写入新文件，原磁盘文件保持不变；
    /// 目标是零件则独立出新零件，是装配体（含子装配体）则独立出新装配体。
    /// </summary>
    internal static class IndependentDocumentCopyService
    {
        /// <summary>
        /// 对每个目标文档做独立副本。成功时 <paramref name="copies"/> 与源一一对应
        /// （SaveAs 复用同一文档对象，只是路径指向新文件），<paramref name="createdPaths"/> 为新文件路径；
        /// 任一失败则返回 false 并在 <paramref name="errors"/> 给出逐项原因（此时不应继续修改任何文档）。
        /// </summary>
        public static bool TryMakeIndependentCopies(
            SldWorks swApp,
            IReadOnlyList<ModelDoc2> sources,
            out List<ModelDoc2> copies,
            out List<string> createdPaths,
            out List<string> errors)
        {
            copies = new List<ModelDoc2>();
            createdPaths = new List<string>();
            errors = new List<string>();

            if (swApp == null)
            {
                errors.Add("SolidWorks 未初始化");
                return false;
            }

            foreach (ModelDoc2 source in sources)
            {
                string label = DescribeDocument(source);
                if (source == null)
                {
                    errors.Add("目标文档为空");
                    copies.Add(null!);
                    continue;
                }

                string sourcePath = source.GetPathName()?.Trim() ?? string.Empty;
                if (!IsSavedPartOrAssemblyPath(sourcePath))
                {
                    errors.Add($"{label}: 文档尚未保存为 .sldprt/.sldasm，请先保存后再独立");
                    // copies 与 createdPaths 始终按下标对应，失败项用 null/空串占位
                    copies.Add(null!);
                    createdPaths.Add(string.Empty);
                    continue;
                }

                string targetPath = BuildUniqueCopyPath(sourcePath);
                try
                {
                    int activateErrors = 0;
                    swApp.ActivateDoc3(
                        source.GetTitle() ?? "",
                        true,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                        ref activateErrors);

                    int saveErrors = 0;
                    int saveWarnings = 0;
                    bool saveOk = ((ModelDocExtension)source.Extension).SaveAs(
                        targetPath,
                        (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        null,
                        ref saveErrors,
                        ref saveWarnings);

                    // SaveAs 后内存文档必须已指向新文件，否则后续修改仍会落到原文档
                    string pathAfter = source.GetPathName()?.Trim() ?? string.Empty;
                    if (!saveOk
                        || saveErrors != 0
                        || !File.Exists(targetPath)
                        || !string.Equals(pathAfter, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(
                            $"{label}: 另存 {Path.GetFileName(targetPath)} 失败"
                            + $"（saveOk={saveOk}, errors={saveErrors}, warnings={saveWarnings}）");
                        PluginRuntimeLog.WriteLine(
                            $"[独立副本] 失败: {sourcePath} -> {targetPath}"
                            + $" saveOk={saveOk} errors={saveErrors} warnings={saveWarnings} 另存后路径={pathAfter}");
                        copies.Add(null!);
                        createdPaths.Add(string.Empty);
                        continue;
                    }

                    // 走到这里说明 saveOk/errors/存在性/路径重定向全部通过
                    copies.Add(source);
                    createdPaths.Add(targetPath);
                    PluginRuntimeLog.WriteLine($"[独立副本] {sourcePath} -> {targetPath}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{label}: 另存异常 {ex.Message}");
                    PluginRuntimeLog.WriteLine($"[独立副本] 异常: {sourcePath} -> {targetPath}: {ex}");
                    copies.Add(null!);
                    createdPaths.Add(string.Empty);
                }
            }

            if (errors.Count > 0)
            {
                // 部分文档已另存成新文件：全部清掉再报失败，避免残留半成品副本
                TryRemoveCopies(swApp, copies, createdPaths, out List<string> removeWarnings);
                foreach (string warning in removeWarnings)
                {
                    errors.Add("清理已建副本失败: " + warning);
                }
            }

            return errors.Count == 0 && copies.Count > 0 && copies.All(c => c != null);
        }

        /// <summary>尺寸修改已应用到新文档后，把各新文件落盘。</summary>
        public static bool TrySaveCopies(IReadOnlyList<ModelDoc2> copies, out List<string> errors)
        {
            errors = new List<string>();
            if (copies == null)
            {
                errors.Add("新文档列表为空");
                return false;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModelDoc2 copy in copies)
            {
                if (copy == null)
                {
                    continue;
                }

                string path = copy.GetPathName()?.Trim() ?? string.Empty;
                if (path.Length == 0 || !seen.Add(path))
                {
                    continue;
                }

                try
                {
                    int saveErrors = 0;
                    int saveWarnings = 0;
                    bool ok = copy.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref saveErrors,
                        ref saveWarnings);
                    if (!ok || saveErrors != 0)
                    {
                        errors.Add($"{Path.GetFileName(path)}: errors={saveErrors}, warnings={saveWarnings}");
                        PluginRuntimeLog.WriteLine($"[独立副本] 保存失败: {path} errors={saveErrors} warnings={saveWarnings}");
                    }
                    else
                    {
                        PluginRuntimeLog.WriteLine($"[独立副本] 已保存: {path}");
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                    PluginRuntimeLog.WriteLine($"[独立副本] 保存异常: {path}: {ex}");
                }
            }

            return errors.Count == 0;
        }

        /// <summary>
        /// 用户取消或未应用任何修改时清理独立副本：关闭新文档窗口后删除新文件；
        /// 单个清理失败记入 <paramref name="warnings"/>，不中断其余清理。
        /// </summary>
        public static void TryRemoveCopies(
            SldWorks swApp,
            IReadOnlyList<ModelDoc2> copies,
            IReadOnlyList<string> createdPaths,
            out List<string> warnings)
        {
            warnings = new List<string>();
            if (createdPaths == null)
            {
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < createdPaths.Count; i++)
            {
                string path = createdPaths[i]?.Trim() ?? string.Empty;
                if (path.Length == 0 || !seen.Add(path))
                {
                    continue;
                }

                try
                {
                    if (swApp != null && copies != null && i < copies.Count && copies[i] != null)
                    {
                        string title = copies[i].GetTitle() ?? string.Empty;
                        if (title.Length > 0)
                        {
                            swApp.CloseDoc(title);
                        }
                    }

                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    PluginRuntimeLog.WriteLine($"[独立副本] 未应用修改，已删除: {path}");
                }
                catch (Exception ex)
                {
                    warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                    PluginRuntimeLog.WriteLine($"[独立副本] 删除失败: {path}: {ex.Message}");
                }
            }
        }

        /// <summary>修改完成后把第一个新文档带到前台，方便用户直接查看结果。</summary>
        public static void TryActivateFirstCopy(SldWorks swApp, IReadOnlyList<ModelDoc2> copies)
        {
            ModelDoc2 first = copies?.FirstOrDefault(c => c != null);
            if (swApp == null || first == null)
            {
                return;
            }

            try
            {
                string title = first.GetTitle() ?? string.Empty;
                if (title.Length == 0)
                {
                    return;
                }

                int errors = 0;
                swApp.ActivateDoc3(
                    title,
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref errors);
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine($"[独立副本] 激活新文档失败: {ex.Message}");
            }
        }

        /// <summary>同目录 <c>{名}_副本[2、3…].扩展名</c>，避开已存在文件。</summary>
        private static string BuildUniqueCopyPath(string sourcePath)
        {
            string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(sourcePath);
            string extension = Path.GetExtension(sourcePath);

            string candidate = Path.Combine(directory, $"{stem}_副本{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            int index = 2;
            while (true)
            {
                candidate = Path.Combine(directory, $"{stem}_副本{index}{extension}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }

                index++;
            }
        }

        private static bool IsSavedPartOrAssemblyPath(string path)
        {
            return path.Length > 0
                && (path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                && File.Exists(path);
        }

        private static string DescribeDocument(ModelDoc2 doc)
        {
            if (doc == null)
            {
                return "空文档";
            }

            string path = doc.GetPathName()?.Trim() ?? string.Empty;
            return path.Length > 0 ? Path.GetFileName(path) : doc.GetTitle() ?? "未命名文档";
        }
    }
}
