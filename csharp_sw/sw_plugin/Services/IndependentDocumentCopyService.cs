using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 「实体修改零件尺寸」前置独立：把目标零件/装配体 SaveAs 为同目录 <c>*_临时</c> 新文件，
    /// 改完尺寸后按新包围盒给副本起正式名（沿用 asm2bom「名称最大数」规则；无法自动命名时弹窗，取消则中止并清理），
    /// 再把已打开装配体中对原文件的组件引用切换到新文件（使独立）。
    /// SaveAs 后内存文档即指向新文件，后续尺寸修改只写入新文件，原磁盘文件保持不变；
    /// 引用切换后父装配体立即显示新文件，否则装配体里仍是旧零件、副本只是个孤立文件。
    /// 交付结果永不带 <c>_副本</c> / <c>_临时</c> 后缀。目标是零件则独立出新零件，是装配体（含子装配体）则独立出新装配体。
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
        /// 按改动后的包围盒给副本起正式名字，交付结果不带 <c>_临时</c> 后缀。
        /// 沿用 asm2bom「名称最大数」规则：把名称中最大的数值替换为新包围盒最大边（毫米，整数不带小数、否则留 1 位）。
        /// 新尺寸与名称最大数一致、名称没有数字、取不到包围盒时都弹窗让用户输入新名字；
        /// 取消/留空则返回 false（调用方应中止本次独立并清理临时文件）。
        /// 成功时原地更新 <paramref name="createdPaths"/> 为最终文件路径（引用切换须用最终路径）。
        /// </summary>
        public static bool TryRenameCopiesToSizeMatchedNames(
            SldWorks swApp,
            IReadOnlyList<ModelDoc2> copies,
            IReadOnlyList<string> sourcePaths,
            List<string> createdPaths,
            out List<string> notices,
            out List<string> warnings,
            out string cancelMessage)
        {
            notices = new List<string>();
            warnings = new List<string>();
            cancelMessage = string.Empty;
            if (swApp == null || copies == null || createdPaths == null)
            {
                return true;
            }

            for (int i = 0; i < createdPaths.Count; i++)
            {
                ModelDoc2 doc = i < copies.Count ? copies[i] : null;
                string copyPath = createdPaths[i]?.Trim() ?? string.Empty;
                string sourcePath = i < sourcePaths.Count ? sourcePaths[i]?.Trim() ?? string.Empty : string.Empty;
                if (doc == null || copyPath.Length == 0 || sourcePath.Length == 0 || !File.Exists(copyPath))
                {
                    continue;
                }

                string tempStem = Path.GetFileNameWithoutExtension(copyPath);       // 原名_临时
                string originalStem = Path.GetFileNameWithoutExtension(sourcePath); // 原名

                // 改尺寸后先重建再取包围盒，否则拿到的是旧尺寸的框
                try { doc.EditRebuild3(); } catch { /* 重建失败按旧框处理 */ }

                if (!TryResolveNewStem(doc, originalStem, tempStem, out string finalStem, out cancelMessage))
                {
                    return false;
                }

                if (string.Equals(finalStem, tempStem, StringComparison.OrdinalIgnoreCase))
                {
                    cancelMessage = $"新名与临时名相同（{originalStem}），本次独立已中止";
                    return false;
                }

                if (string.Equals(finalStem, originalStem, StringComparison.OrdinalIgnoreCase))
                {
                    cancelMessage = $"新名与原文件同名（{originalStem}），本次独立已中止";
                    return false;
                }

                string directory = Path.GetDirectoryName(copyPath) ?? string.Empty;
                string extension = Path.GetExtension(copyPath);
                string candidate = Path.Combine(directory, finalStem + extension);
                int index = 2;
                while (File.Exists(candidate) || string.Equals(candidate, sourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = Path.Combine(directory, $"{finalStem}-{index}{extension}");
                    index++;
                }

                if (!RenameDocumentService.TryRename(swApp, doc, Path.GetFileNameWithoutExtension(candidate), out string oldPath, out string newPath, out string renameError))
                {
                    warnings.Add($"{originalStem}: 改名失败（{renameError}），保留 {tempStem}");
                    continue;
                }

                createdPaths[i] = newPath;
                notices.Add($"{Path.GetFileName(oldPath)} → {Path.GetFileName(newPath)}");
                PluginRuntimeLog.WriteLine($"[独立副本] 按新尺寸改名: {oldPath} -> {newPath}");

                try
                {
                    if (File.Exists(oldPath))
                    {
                        File.Delete(oldPath);
                        PluginRuntimeLog.WriteLine($"[独立副本] 已清理临时文件: {oldPath}");
                    }
                }
                catch (Exception ex)
                {
                    PluginRuntimeLog.WriteLine($"[独立副本] 临时文件清理失败（不影响结果）: {oldPath}: {ex.Message}");
                }
            }

            return true;
        }

        /// <summary>
        /// 定新名：名称最大数能换成不同新值时自动得出；否则（名称没有数字 / 新尺寸与名称最大数一致 / 取不到包围盒）弹窗必填新名。
        /// 用户取消或留空返回 false 并给出中止原因。
        /// </summary>
        private static bool TryResolveNewStem(ModelDoc2 doc, string originalStem, string tempStem, out string finalStem, out string cancelMessage)
        {
            finalStem = string.Empty;
            cancelMessage = string.Empty;

            if (TryGetSortedBoxMm(doc, out double[] dims)
                && TryGetLargestNumberInText(originalStem, out double nameMax)
                && TryReplaceNumberInText(originalStem, nameMax, dims[dims.Length - 1], out string replaced)
                && !string.Equals(replaced, originalStem, StringComparison.OrdinalIgnoreCase))
            {
                finalStem = replaced;
                return true;
            }

            string reason;
            if (!TryGetSortedBoxMm(doc, out dims))
            {
                reason = "无法获取改动后的包围盒尺寸";
            }
            else if (!TryGetLargestNumberInText(originalStem, out _))
            {
                reason = "名称中没有数字";
            }
            else
            {
                reason = $"新尺寸与名称最大数一致（{FormatDimension(dims[dims.Length - 1])}）";
            }

            if (!PromptForRequiredName(originalStem, reason, out string typed))
            {
                cancelMessage = $"已取消命名（{originalStem}：{reason}），本次独立已中止";
                return false;
            }

            finalStem = typed;
            return true;
        }

        /// <summary>无法自动生成新名字时的弹窗：必须输入新名字；留空或取消返回 false（调用方中止本次独立）。</summary>
        private static bool PromptForRequiredName(string originalStem, string reason, out string newStem)
        {
            newStem = string.Empty;
            while (true)
            {
                string? typed = PromptForNewName(originalStem, reason);
                if (string.IsNullOrWhiteSpace(typed))
                {
                    return false;
                }

                string trimmed = typed.Trim();
                if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    MessageBox.Show(
                        $"输入的名字含非法字符（如 \\ / : * ? \" < > |），请重新输入。",
                        "名字非法",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    continue;
                }

                newStem = trimmed;
                return true;
            }
        }

        /// <summary>无法自动命名时的弹窗：提示原因并让用户输入新名字；取消/留空返回 null。</summary>
        private static string? PromptForNewName(string originalStem, string reason)
        {
            using var form = new Form
            {
                Text = "请输入新零件名",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(500, 150),
            };

            var label = new Label
            {
                Text = $"「{originalStem}」{reason}，无法按尺寸自动生成新名字。\n请输入新名字（取消或留空将中止本次独立，不生成新文件）：",
                Location = new Point(12, 12),
                Size = new Size(472, 44),
            };
            var input = new TextBox { Location = new Point(12, 64), Size = new Size(472, 23) };
            var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(320, 106), Size = new Size(78, 26) };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(406, 106), Size = new Size(78, 26) };
            form.Controls.AddRange(new Control[] { label, input, ok, cancel });
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            return form.ShowDialog() == DialogResult.OK ? input.Text?.Trim() : null;
        }

        /// <summary>从文本提取所有数值取最大者（同 asm2bom「名称/规格最大数」规则）。</summary>
        private static bool TryGetLargestNumberInText(string? text, out double maxValue)
        {
            maxValue = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            bool found = false;
            foreach (Match match in Regex.Matches(text, @"\d+(?:\.\d+)?"))
            {
                if (!TryParseNumber(match?.Value, out double value))
                {
                    continue;
                }

                if (!found || value > maxValue)
                {
                    maxValue = value;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>把文本中等于 oldNumber 的第一处数值替换为 newNumber（同 asm2bom 改名规则）。</summary>
        private static bool TryReplaceNumberInText(string text, double oldNumber, double newNumber, out string newText)
        {
            newText = text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string newToken = FormatDimension(newNumber);
            foreach (Match match in Regex.Matches(text, @"\d+(?:\.\d+)?"))
            {
                if (!TryParseNumber(match.Value, out double value) || Math.Abs(value - oldNumber) > 1e-6)
                {
                    continue;
                }

                newText = text.Substring(0, match.Index) + newToken + text.Substring(match.Index + match.Length);
                return true;
            }

            return false;
        }

        private static bool TryParseNumber(string? raw, out double value) =>
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

        /// <summary>整数不带小数，否则留 1 位（同 asm2bom FormatDimension）。</summary>
        private static string FormatDimension(double value) =>
            Math.Abs(value - Math.Round(value)) < 1e-9
                ? ((int)Math.Round(value)).ToString()
                : value.ToString("F1");

        /// <summary>文档包围盒三向尺寸（毫米、升序）；零件取 GetPartBox，装配体取整体 GetBox（模型空间米 → ×1000）。</summary>
        private static bool TryGetSortedBoxMm(ModelDoc2 doc, out double[] dims)
        {
            dims = Array.Empty<double>();
            try
            {
                object? boxObj = doc.GetType() == (int)swDocumentTypes_e.swDocPART
                    ? ((PartDoc)doc).GetPartBox(true)
                    : ((AssemblyDoc)doc).GetBox(0);
                if (boxObj is not double[] box || box.Length < 6)
                {
                    return false;
                }

                dims = new[]
                {
                    Math.Abs(box[3] - box[0]) * 1000.0,
                    Math.Abs(box[4] - box[1]) * 1000.0,
                    Math.Abs(box[5] - box[2]) * 1000.0,
                };
                Array.Sort(dims);
                return dims.All(v => v > 0.0001);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 使独立收尾：把已打开装配体中对原文件的组件引用切换到独立新文件。
        /// 选中两个来源（零件+其子装配体）同组独立时，副本内部的同源引用也会被切换，
        /// 使副本链路完整指向新文件；来源原件自身不参与切换，保持原文件不改动。
        /// 单项失败记入 <paramref name="warnings"/> 继续，不回滚已应用的尺寸修改。
        /// </summary>
        public static void TrySwitchReferencesToCopies(
            SldWorks swApp,
            IReadOnlyList<string> sourcePaths,
            IReadOnlyList<string> createdPaths,
            out List<string> switchedAssemblies,
            out List<string> warnings)
        {
            switchedAssemblies = new List<string>();
            warnings = new List<string>();

            var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var copyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < createdPaths.Count; i++)
            {
                string source = (i < sourcePaths.Count ? sourcePaths[i] : string.Empty)?.Trim() ?? string.Empty;
                string copy = createdPaths[i]?.Trim() ?? string.Empty;
                if (source.Length == 0 || copy.Length == 0 || !File.Exists(copy))
                {
                    continue;
                }

                remap[source] = copy;
                sources.Add(source);
                copyPaths.Add(copy);
            }

            if (remap.Count == 0 || swApp == null)
            {
                return;
            }

            if (swApp.GetDocuments() is not object[] docs)
            {
                warnings.Add("无法枚举已打开文档，装配体引用未切换");
                return;
            }

            // 先处理独立新装配体自身（其内部同源引用切到新零件后，父装配体切过来即看到完整结果）
            var assemblyDocs = new List<ModelDoc2>();
            foreach (object o in docs)
            {
                if (o is ModelDoc2 doc && doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    assemblyDocs.Add(doc);
                }
            }
            // false < true：比较子反转让副本（true）排在前
            assemblyDocs.Sort((a, b) => IsCopyPath(b).CompareTo(IsCopyPath(a)));
            bool IsCopyPath(ModelDoc2 d) =>
                copyPaths.Contains(d.GetPathName()?.Trim() ?? string.Empty);

            var changedDocs = new HashSet<ModelDoc2>();
            foreach (ModelDoc2 asmDoc in assemblyDocs)
            {
                foreach (KeyValuePair<string, string> pair in remap)
                {
                    // 逐个（所属装配体, 组件）尝试：ReplaceComponents2 带 ReplaceAllInstance=true，
                    // 选中任意一个实例即可换掉本装配体内该文件的全部实例（含阵列实例）
                    if (TryReplaceSourceReferences(swApp, asmDoc, pair.Key, pair.Value, sources, changedDocs, out string replaceError))
                    {
                        string entry = $"{Path.GetFileName(asmDoc.GetPathName()?.Trim() ?? asmDoc.GetTitle() ?? string.Empty)}：{Path.GetFileName(pair.Key)}→{Path.GetFileName(pair.Value)}";
                        if (!switchedAssemblies.Contains(entry))
                        {
                            switchedAssemblies.Add(entry);
                        }
                    }
                    else if (replaceError.Length > 0)
                    {
                        warnings.Add(replaceError);
                    }
                }
            }

            foreach (ModelDoc2 changed in changedDocs)
            {
                if (!TrySaveDocumentReferenced(changed, out int saveErrors, out int saveWarnings))
                {
                    warnings.Add($"{Path.GetFileName(changed.GetPathName()?.Trim() ?? changed.GetTitle() ?? string.Empty)}: 引用已切换但保存失败（errors={saveErrors}, warnings={saveWarnings}），请手动保存");
                }
                else
                {
                    PluginRuntimeLog.WriteLine($"[独立副本] 引用切换后已保存: {changed.GetPathName()}");
                }
            }
        }

        /// <summary>
        /// 在单个装配体内把指向 <paramref name="sourcePath"/> 的组件引用换到 <paramref name="copyPath"/>。
        /// 来源原件（<paramref name="sourcePaths"/> 集合内的文档）自身不参与切换，避免改动原文件；
        /// 本装配体不含该来源组件时静默跳过（error 为空）。切换成功把装配体记入 <paramref name="changedDocs"/>。
        /// </summary>
        private static bool TryReplaceSourceReferences(
            SldWorks swApp,
            ModelDoc2 asmDoc,
            string sourcePath,
            string copyPath,
            HashSet<string> sourcePaths,
            HashSet<ModelDoc2> changedDocs,
            out string error)
        {
            error = string.Empty;
            string asmDocPath = asmDoc.GetPathName()?.Trim() ?? string.Empty;
            if (asmDocPath.Length > 0 && sourcePaths.Contains(asmDocPath))
            {
                return false; // 来源原件自身不切，保持原文件不改动
            }

            if (((AssemblyDoc)asmDoc).GetComponents(false) is not object[] comps)
            {
                return false;
            }

            Component2 target = comps.OfType<Component2>()
                .FirstOrDefault(c => string.Equals(c.GetPathName()?.Trim(), sourcePath, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                return false; // 不引用该文件，静默跳过
            }

            try
            {
                int activateErrors = 0;
                swApp.ActivateDoc3(
                    asmDoc.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref activateErrors);

                asmDoc.ClearSelection2(true);
                if (!TrySelectComponent(asmDoc, target))
                {
                    error = $"{Path.GetFileName(asmDocPath)}: 选中组件失败，{Path.GetFileName(sourcePath)} 引用未切换";
                    PluginRuntimeLog.WriteLine($"[独立副本] {error}");
                    asmDoc.ClearSelection2(true);
                    return false;
                }

                bool replaced = ((AssemblyDoc)asmDoc).ReplaceComponents2(
                    copyPath,
                    null,
                    true,
                    (int)swReplaceComponentsConfiguration_e.swReplaceComponentsConfiguration_MatchName,
                    true);
                asmDoc.ClearSelection2(true);
                if (!replaced)
                {
                    error = $"{Path.GetFileName(asmDocPath)}: ReplaceComponents2 失败，{Path.GetFileName(sourcePath)} 引用未切换";
                    PluginRuntimeLog.WriteLine($"[独立副本] {error}");
                    return false;
                }

                if (((AssemblyDoc)asmDoc).GetComponents(false) is object[] after
                    && after.OfType<Component2>().Any(c => string.Equals(c.GetPathName()?.Trim(), sourcePath, StringComparison.OrdinalIgnoreCase)))
                {
                    error = $"{Path.GetFileName(asmDocPath)}: 切换后仍有组件指向 {Path.GetFileName(sourcePath)}，请检查";
                    PluginRuntimeLog.WriteLine($"[独立副本] {error}");
                    return false;
                }

                changedDocs.Add(asmDoc);
                PluginRuntimeLog.WriteLine($"[独立副本] 引用切换: {asmDocPath}: {sourcePath} -> {copyPath}");
                return true;
            }
            catch (Exception ex)
            {
                error = $"{Path.GetFileName(asmDocPath)}: 引用切换异常 {ex.Message}";
                PluginRuntimeLog.WriteLine($"[独立副本] {error}");
                return false;
            }
        }

        /// <summary>选中组件：SelectByID2（"实例名@所属装配体名"）优先，本装配体组件树重取后 Select4 兜底。</summary>
        private static bool TrySelectComponent(ModelDoc2 asmDoc, Component2 comp)
        {
            string selectName = BuildComponentSelectName(comp, asmDoc);
            if (selectName.Length > 0
                && ((ModelDocExtension)asmDoc.Extension).SelectByID2(selectName, "COMPONENT", 0, 0, 0, false, 0, null, 0))
            {
                return true;
            }

            string targetPath = comp.GetPathName()?.Trim() ?? string.Empty;
            if (((AssemblyDoc)asmDoc).GetComponents(false) is object[] comps)
            {
                foreach (object o in comps)
                {
                    if (o is Component2 candidate
                        && string.Equals(candidate.GetPathName()?.Trim(), targetPath, StringComparison.OrdinalIgnoreCase)
                        && candidate.Select4(false, null, false))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>选中名 = "&lt;实例名&gt;@&lt;所属装配体文档名（不含扩展名）&gt;"；Name2 的嵌套实例路径取最后一段。</summary>
        private static string BuildComponentSelectName(Component2 comp, ModelDoc2 assemblyDoc)
        {
            string name2 = comp?.Name2?.Trim() ?? string.Empty;
            if (name2.Length == 0)
            {
                return string.Empty;
            }

            string instanceName = name2.Split('/').Last().Trim();
            int at = instanceName.IndexOf('@');
            if (at >= 0)
            {
                instanceName = instanceName.Substring(0, at).Trim();
            }

            if (instanceName.Length == 0)
            {
                return string.Empty;
            }

            string docName = Path.GetFileNameWithoutExtension(assemblyDoc.GetPathName()?.Trim() ?? string.Empty);
            if (docName.Length == 0)
            {
                docName = assemblyDoc.GetTitle()?.Trim() ?? string.Empty;
            }

            return $"{instanceName}@{docName}";
        }

        /// <summary>Silent|SaveReferenced|AvoidRebuildOnSave 保存；仍报「需要保存引用」时去掉 AvoidRebuild 重试一次。</summary>
        private static bool TrySaveDocumentReferenced(ModelDoc2 doc, out int errors, out int warnings)
        {
            errors = 0;
            warnings = 0;
            if (doc == null)
            {
                return false;
            }

            try
            {
                int opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                    | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced
                    | (int)swSaveAsOptions_e.swSaveAsOptions_AvoidRebuildOnSave;
                bool ok = doc.Save3(opts, ref errors, ref warnings);
                if (!ok || (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) != 0)
                {
                    errors = 0;
                    warnings = 0;
                    opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                        | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced;
                    ok = doc.Save3(opts, ref errors, ref warnings);
                }

                return ok && (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) == 0;
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine($"[独立副本] 保存 {doc.GetTitle()} 异常: {ex.Message}");
                return false;
            }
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

        /// <summary>同目录临时名 <c>{名}_临时[n].扩展名</c>：改完尺寸会立即改成正名或删除，交付结果永不带临时后缀。</summary>
        private static string BuildUniqueCopyPath(string sourcePath)
        {
            string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(sourcePath);
            string extension = Path.GetExtension(sourcePath);

            string candidate = Path.Combine(directory, $"{stem}_临时{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            int index = 2;
            while (true)
            {
                candidate = Path.Combine(directory, $"{stem}_临时{index}{extension}");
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
