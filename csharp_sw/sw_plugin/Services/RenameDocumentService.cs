using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 右键「重命名文件」：对已保存零件/装配体改名（ModelDocExtension.RenameDocument），
    /// 再对引用它的已打开装配体 SaveReferenced 落盘；无引用文档时保存文档本身完成改名。
    /// </summary>
    public static class RenameDocumentService
    {
        /// <summary>
        /// 重命名目标文档文件并同步引用。要求目标文档已保存为 .sldprt / .sldasm。
        /// 成功后 <paramref name="newPath"/> 为磁盘上实际存在的新文件路径。
        /// </summary>
        public static bool TryRename(
            SldWorks swApp,
            ModelDoc2 targetDoc,
            string newNameRaw,
            out string oldPath,
            out string newPath,
            out string errorMessage)
        {
            oldPath = targetDoc?.GetPathName()?.Trim() ?? string.Empty;
            newPath = string.Empty;
            errorMessage = null;

            if (swApp == null || targetDoc == null)
            {
                errorMessage = "SolidWorks 未初始化";
                return false;
            }

            int docType = targetDoc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "只能重命名零件或装配体文档";
                return false;
            }

            if (string.IsNullOrEmpty(oldPath)
                || (!oldPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                    && !oldPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)))
            {
                errorMessage = "目标文档尚未保存为 .sldprt / .sldasm，请先保存";
                return false;
            }

            if (!File.Exists(oldPath))
            {
                errorMessage = $"源文件不存在: {oldPath}";
                return false;
            }

            if ((File.GetAttributes(oldPath) & FileAttributes.ReadOnly) != 0)
            {
                errorMessage = "源文件为只读，无法重命名";
                return false;
            }

            if (!TryNormalizeNewName(oldPath, newNameRaw, out string newName, out string normalizeError))
            {
                errorMessage = normalizeError;
                return false;
            }

            string directory = Path.GetDirectoryName(oldPath) ?? string.Empty;
            string newCandidatePath = Path.Combine(directory, newName + Path.GetExtension(oldPath));
            if (File.Exists(newCandidatePath))
            {
                errorMessage = $"目标文件已存在: {newCandidatePath}";
                return false;
            }

            var references = CollectOpenAssemblyReferences(swApp, oldPath);

            bool? previousCommandInProgress = TrySetCommandInProgress(swApp, false);
            ModelDoc2 activeBefore = swApp.ActiveDoc as ModelDoc2;
            try
            {
                bool renamed = false;
                if (references.Count > 0)
                {
                    // 同一文件可有多个引用实例（阵列种子/普通件/分布在不同装配体）；
                    // 阵列实例会报 swRenameDocumentError_PatternedComponent，逐一尝试直到某实例改名成功
                    //（阵列的种子实例是普通组件，一定可以选中改名）。
                    int lastErrorCode = -1;
                    foreach (var reference in references)
                    {
                        if (TryRenameComponentInAssembly(swApp, reference.AssemblyDoc, reference.Component, newName, out errorMessage, out lastErrorCode))
                        {
                            renamed = true;
                            break;
                        }

                        if (lastErrorCode != (int)swRenameDocumentError_e.swRenameDocumentError_PatternedComponent)
                        {
                            break;
                        }

                        PluginRuntimeLog.WriteLine($"[重命名文件] 实例为阵列件({reference.Component.Name2})，换下一个引用实例尝试");
                    }

                    if (!renamed && lastErrorCode == (int)swRenameDocumentError_e.swRenameDocumentError_PatternedComponent)
                    {
                        // 所有引用实例都是阵列件（罕见）时最后回落；对已打开引用文档的场景可能仍报错
                        PluginRuntimeLog.WriteLine("[重命名文件] 全部实例均为阵列件，回落为对文档本身直接改名");
                        renamed = TryRenameDocumentDirectly(swApp, targetDoc, newName, out errorMessage);
                    }
                }
                else
                {
                    renamed = TryRenameDocumentDirectly(swApp, targetDoc, newName, out errorMessage);
                }

                if (!renamed)
                {
                    return false;
                }

                var saveFailures = new List<string>();
                if (references.Count > 0)
                {
                    // 同名引用去重后逐一保存，才能把新文件名写进引用它的装配体文件
                    foreach (var group in references.GroupBy(r => r.AssemblyDoc.GetPathName()?.Trim() ?? r.AssemblyDoc.GetTitle(), StringComparer.OrdinalIgnoreCase))
                    {
                        ModelDoc2 asmDoc = group.First().AssemblyDoc;
                        if (!TrySaveWithReferences(asmDoc, out int saveErrors, out int saveWarnings))
                        {
                            saveFailures.Add($"{Path.GetFileName(group.Key)}: errors={saveErrors}, warnings={saveWarnings}");
                        }
                    }
                }
                else if (!TrySaveWithReferences(targetDoc, out int selfErrors, out int selfWarnings))
                {
                    saveFailures.Add($"{targetDoc.GetTitle()}: errors={selfErrors}, warnings={selfWarnings}");
                }

                newPath = targetDoc.GetPathName()?.Trim() ?? newCandidatePath;
                if (!File.Exists(newPath))
                {
                    errorMessage = $"改名已在 SolidWorks 内执行，但磁盘上未生成新文件: {newPath}"
                        + (saveFailures.Count > 0 ? $"；保存失败: {string.Join("; ", saveFailures)}" : "");
                    PluginRuntimeLog.WriteLine($"[重命名文件] 落盘校验失败: old={oldPath}, new={newPath}, saveFailures={string.Join("; ", saveFailures)}");
                    return false;
                }

                if (saveFailures.Count > 0)
                {
                    errorMessage = $"文件已改名为 {Path.GetFileName(newPath)}，但部分引用它的文档保存失败: {string.Join("; ", saveFailures)}";
                    PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}");
                    return false;
                }

                if (!string.Equals(newPath, newCandidatePath, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = $"文件已改名，但磁盘路径与预期不一致: 期望 {newCandidatePath}，实际 {newPath}";
                    PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}");
                    return false;
                }

                if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldPath))
                {
                    PluginRuntimeLog.WriteLine($"[重命名文件] 注意：旧文件仍存在: {oldPath}");
                }

                errorMessage = string.Empty;
                PluginRuntimeLog.WriteLine($"[重命名文件] 完成: {oldPath} -> {newPath}");
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                PluginRuntimeLog.WriteLine($"[重命名文件] 异常: {ex}");
                return false;
            }
            finally
            {
                RestoreActiveDocument(swApp, activeBefore);
                TrySetCommandInProgress(swApp, previousCommandInProgress);
            }
        }

        /// <summary>规整新名称：去首尾空格与已有扩展名，校验非法字符与空名。</summary>
        private static bool TryNormalizeNewName(string oldPath, string newNameRaw, out string newName, out string errorMessage)
        {
            newName = string.Empty;
            errorMessage = null;

            string ext = Path.GetExtension(oldPath);
            newName = (newNameRaw ?? string.Empty).Trim();
            if (newName.Length > ext.Length && newName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                newName = newName.Substring(0, newName.Length - ext.Length).Trim();
            }

            if (string.IsNullOrEmpty(newName))
            {
                errorMessage = "新名称为空";
                return false;
            }

            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                errorMessage = "新名称包含文件名非法字符（如 \\ / : * ? \" < > |）";
                return false;
            }

            string oldStem = Path.GetFileNameWithoutExtension(oldPath);
            if (string.Equals(newName, oldStem, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"新名称与当前名称相同: {oldStem}";
                return false;
            }

            return true;
        }

        private sealed class AssemblyReference
        {
            public ModelDoc2 AssemblyDoc = null!;
            public Component2 Component = null!;
        }

        /// <summary>
        /// 在所有已打开装配体文档中递归查找引用目标路径的组件（含子装配体内部引用）；
        /// 返回其直接所属装配体文档（comp.GetParent，顶层回落到搜索的装配体）。
        /// </summary>
        private static List<AssemblyReference> CollectOpenAssemblyReferences(SldWorks swApp, string targetPath)
        {
            var results = new List<AssemblyReference>();
            var seenAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (swApp.GetDocuments() is not object[] docs)
                {
                    return results;
                }

                foreach (object o in docs)
                {
                    if (o is not ModelDoc2 doc || doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        continue;
                    }

                    string docPath = doc.GetPathName()?.Trim() ?? string.Empty;
                    string seenKey = string.IsNullOrEmpty(docPath) ? doc.GetTitle() ?? string.Empty : docPath;
                    if (!seenAssemblies.Add(seenKey))
                    {
                        continue;
                    }

                    if (string.Equals(docPath, targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // false = 递归取全部组件；true 只取顶层，会漏掉子装配体内部的引用
                    if (((AssemblyDoc)doc).GetComponents(false) is not object[] comps)
                    {
                        continue;
                    }

                    foreach (object c in comps)
                    {
                        if (c is not Component2 comp)
                        {
                            continue;
                        }

                        string compPath = comp.GetPathName()?.Trim() ?? string.Empty;
                        if (!string.Equals(compPath, targetPath, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        ModelDoc2 owningDoc = doc;
                        try
                        {
                            Component2? parent = comp.GetParent();
                            if (parent?.GetModelDoc2() is ModelDoc2 parentDoc)
                            {
                                owningDoc = parentDoc;
                            }
                        }
                        catch
                        {
                            // 无 GetParent 权限/旧版本时回落到搜索的装配体
                        }

                        results.Add(new AssemblyReference { AssemblyDoc = owningDoc, Component = comp });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[重命名文件] 查找引用装配体失败: {ex.Message}");
            }

            return results;
        }

        /// <summary>
        /// 在所属装配体中选中组件并 RenameDocument（Name 不含扩展名）。
        /// 按官方示例用 ModelDocExtension.SelectByID2("组件名@装配体名","COMPONENT") 选中：
        /// Component2.Select4 虽返回 true，其选中（Data=null 时 mark=-1）会被 RenameDocument
        /// 判为 swRenameDocumentError_InvalidSelection。
        /// </summary>
        public static bool TryRenameComponentInAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            Component2 comp,
            string newName,
            out string errorMessage,
            out int renameErrorCode)
        {
            errorMessage = null;
            renameErrorCode = -1;
            ModelDoc2 activeBefore = swApp.ActiveDoc as ModelDoc2;
            try
            {
                int activateErrors = 0;
                swApp.ActivateDoc3(
                    assemblyDoc.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref activateErrors);

                var activeNow = swApp.ActiveDoc as ModelDoc2;
                if (activeNow == null || !string.Equals(activeNow.GetTitle(), assemblyDoc.GetTitle(), StringComparison.Ordinal))
                {
                    PluginRuntimeLog.WriteLine($"[重命名文件] 激活所属装配体后 ActiveDoc 不一致: active={activeNow?.GetTitle()}, expect={assemblyDoc.GetTitle()}");
                }

                assemblyDoc.ClearSelection2(true);

                ModelDocExtension modelExt = assemblyDoc.Extension;
                if (modelExt == null)
                {
                    errorMessage = "装配体 Extension 为空，无法改名";
                    return false;
                }

                // 选中名 = "<实例名>@<所属装配体文档名（不含扩展名）>"；comp.Name2 是 "父实例/实例名"
                // 的嵌套实例路径（无 @），直接传给 SelectByID2 会失败；且该对象属于顶层装配体组件树，
                // Select4 的选中会落进顶层装配体上下文，本装配体选择集仍为空，RenameDocument 即报
                // swRenameDocumentError_InvalidSelection —— 因此兜底时必须从本装配体组件树重取组件对象。
                string selectName = BuildComponentSelectName(comp, assemblyDoc);
                bool selected = false;
                string selectInfo;
                if (selectName.Length > 0)
                {
                    selected = modelExt.SelectByID2(selectName, "COMPONENT", 0, 0, 0, false, 0, null, 0);
                    selectInfo = $"SelectByID2({selectName})={selected}";
                }
                else
                {
                    selectInfo = "组件选中名解析失败";
                }

                if (!selected)
                {
                    selected = SelectRefetchedComponent(assemblyDoc, comp);
                    selectInfo += $", 所属装配体重取组件Select4={selected}";
                }

                if (!selected)
                {
                    selected = comp.Select4(false, null, false);
                    selectInfo += $", 原对象Select4兜底={selected}";
                }

                PluginRuntimeLog.WriteLine($"[重命名文件] 选中组件: {selectInfo}");
                string verifyInfo = string.Empty;
                if (!selected || !TryVerifyComponentSelected(assemblyDoc, comp, out verifyInfo))
                {
                    errorMessage = $"在所属装配体中选中组件失败，无法改名（{selectInfo}{(verifyInfo.Length > 0 ? "; " + verifyInfo : "")}）";
                    PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}");
                    return false;
                }

                int renameError = modelExt.RenameDocument(newName);
                if (renameError == (int)swRenameDocumentError_e.swRenameDocumentError_None)
                {
                    renameErrorCode = renameError;
                    return true;
                }

                renameErrorCode = renameError;
                errorMessage = $"RenameDocument 失败: error={renameError}({Enum.GetName(typeof(swRenameDocumentError_e), renameError)}), 目标名={newName}";
                PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}, 装配体={assemblyDoc.GetTitle()}, 选中={DescribeSelectedComponent(assemblyDoc)}");
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"在装配体中改名异常: {ex.Message}";
                return false;
            }
            finally
            {
                RestoreActiveDocument(swApp, activeBefore);
            }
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
                // 无路径（未保存装配体）时退回文档标题
                docName = assemblyDoc.GetTitle()?.Trim() ?? string.Empty;
            }

            return $"{instanceName}@{docName}";
        }

        /// <summary>
        /// 从所属装配体自己的组件树按路径重取组件对象后 Select4：
        /// 外部传入的 Component2 可能属于顶层装配体组件树，其选中不会落进本装配体选择集。
        /// </summary>
        private static bool SelectRefetchedComponent(ModelDoc2 assemblyDoc, Component2 comp)
        {
            string targetPath = comp.GetPathName()?.Trim() ?? string.Empty;
            if (targetPath.Length == 0 || assemblyDoc is not AssemblyDoc asmDoc)
            {
                return false;
            }

            try
            {
                if (asmDoc.GetComponents(false) is not object[] comps)
                {
                    return false;
                }

                foreach (object o in comps)
                {
                    if (o is not Component2 candidate)
                    {
                        continue;
                    }

                    if (!string.Equals(candidate.GetPathName()?.Trim(), targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (candidate.Select4(false, null, false))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine($"[重命名文件] 重取组件失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>确认装配体选择集中确有该组件（同一路径即视为同一文件），RenameDocument 前置校验。</summary>
        private static bool TryVerifyComponentSelected(ModelDoc2 assemblyDoc, Component2 comp, out string info)
        {
            info = string.Empty;
            try
            {
                string targetPath = comp.GetPathName()?.Trim() ?? string.Empty;
                var selMgr = (SelectionMgr)assemblyDoc.SelectionManager;
                int n = selMgr.GetSelectedObjectCount2(-1);
                for (int i = 1; i <= n; i++)
                {
                    var selectedComp = selMgr.GetSelectedObjectsComponent3(i, -1);
                    if (selectedComp == null)
                    {
                        continue;
                    }

                    if (string.Equals(selectedComp.GetPathName()?.Trim(), targetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                info = $"选择集中无该组件(count={n})";
                return false;
            }
            catch (Exception ex)
            {
                info = $"校验选择集异常: {ex.Message}";
                return false;
            }
        }

        /// <summary>诊断用：描述装配体当前选择集里的组件路径。</summary>
        private static string DescribeSelectedComponent(ModelDoc2 assemblyDoc)
        {
            try
            {
                var selMgr = (SelectionMgr)assemblyDoc.SelectionManager;
                int n = selMgr.GetSelectedObjectCount2(-1);
                for (int i = 1; i <= n; i++)
                {
                    var selectedComp = selMgr.GetSelectedObjectsComponent3(i, -1);
                    string path = selectedComp?.GetPathName()?.Trim() ?? string.Empty;
                    if (path.Length > 0)
                    {
                        return path;
                    }
                }

                return $"无组件选中(count={n})";
            }
            catch (Exception ex)
            {
                return $"读取选择集异常: {ex.Message}";
            }
        }

        /// <summary>目标文档未被打开的装配体引用时：激活文档自身后 RenameDocument。</summary>
        private static bool TryRenameDocumentDirectly(
            SldWorks swApp,
            ModelDoc2 targetDoc,
            string newName,
            out string errorMessage)
        {
            errorMessage = null;
            ModelDoc2 activeBefore = swApp.ActiveDoc as ModelDoc2;
            try
            {
                int activateErrors = 0;
                swApp.ActivateDoc3(
                    targetDoc.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref activateErrors);

                targetDoc.ClearSelection2(true);
                ModelDocExtension modelExt = targetDoc.Extension;
                int renameError = modelExt?.RenameDocument(newName) ?? -1;
                if (renameError == (int)swRenameDocumentError_e.swRenameDocumentError_None)
                {
                    return true;
                }

                errorMessage = $"RenameDocument 失败: error={renameError}({Enum.GetName(typeof(swRenameDocumentError_e), renameError)}), 目标名={newName}";
                PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}, 文档={targetDoc.GetTitle()}");
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"改名异常: {ex.Message}";
                return false;
            }
            finally
            {
                RestoreActiveDocument(swApp, activeBefore);
            }
        }

        /// <summary>Silent|SaveReferenced|AvoidRebuildOnSave 保存；仍报「需要保存引用」时去掉 AvoidRebuild 重试一次。</summary>
        private static bool TrySaveWithReferences(ModelDoc2 doc, out int errors, out int warnings)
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
                PluginRuntimeLog.WriteLine($"[重命名文件] 保存 {doc.GetTitle()} 异常: {ex.Message}");
                return false;
            }
        }

        private static bool? TrySetCommandInProgress(SldWorks swApp, bool? value)
        {
            try
            {
                bool previous = swApp.CommandInProgress;
                if (value.HasValue)
                {
                    swApp.CommandInProgress = value.Value;
                }

                return previous;
            }
            catch
            {
                return null;
            }
        }

        private static void RestoreActiveDocument(SldWorks swApp, ModelDoc2? activeBefore)
        {
            if (activeBefore == null)
            {
                return;
            }

            try
            {
                int restoreErr = 0;
                swApp.ActivateDoc3(
                    activeBefore.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref restoreErr);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[重命名文件] 恢复活动文档失败: {ex.Message}");
            }
        }

        /// <summary>输入新文件名的小对话框（预填当前名称，不含扩展名）。</summary>
        public static bool TryPromptNewName(
            string oldPath,
            string targetLabel,
            out string newName,
            out bool cancelled)
        {
            newName = string.Empty;
            cancelled = false;

            string oldStem = Path.GetFileNameWithoutExtension(oldPath);
            using var form = new Form
            {
                Text = "重命名文件",
                Size = new System.Drawing.Size(560, 220),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
            };

            var docLabel = new Label
            {
                Text = $"{targetLabel}",
                Left = 12,
                Top = 12,
                Width = 520,
                Font = new System.Drawing.Font(System.Drawing.SystemFonts.MessageBoxFont ?? System.Drawing.SystemFonts.DefaultFont, System.Drawing.FontStyle.Bold),
            };
            form.Controls.Add(docLabel);

            var pathLabel = new Label
            {
                Text = $"路径：{oldPath}",
                Left = 12,
                Top = 36,
                Width = 520,
                AutoEllipsis = true,
            };
            form.Controls.Add(pathLabel);

            var nameLabel = new Label
            {
                Text = "新名称：",
                Left = 12,
                Top = 72,
                Width = 66,
            };
            form.Controls.Add(nameLabel);

            var nameBox = new TextBox
            {
                Left = 84,
                Top = 68,
                Width = 456,
                Text = oldStem,
            };
            form.Controls.Add(nameBox);

            var hintLabel = new Label
            {
                Text = $"扩展名 {Path.GetExtension(oldPath)} 自动保留；已打开装配体中的引用会同步更新",
                Left = 12,
                Top = 100,
                Width = 520,
                ForeColor = System.Drawing.Color.Gray,
            };
            form.Controls.Add(hintLabel);

            var okButton = new Button
            {
                Text = "确定",
                Left = 360,
                Top = 140,
                Width = 80,
                Height = 32,
                DialogResult = DialogResult.OK,
            };

            var cancelButton = new Button
            {
                Text = "取消",
                Left = 450,
                Top = 140,
                Width = 80,
                Height = 32,
                DialogResult = DialogResult.Cancel,
            };

            form.Controls.Add(okButton);
            form.Controls.Add(cancelButton);
            form.AcceptButton = okButton;
            form.CancelButton = cancelButton;
            form.ActiveControl = nameBox;
            nameBox.SelectAll();

            if (form.ShowDialog() != DialogResult.OK)
            {
                cancelled = true;
                return false;
            }

            newName = nameBox.Text ?? string.Empty;
            return true;
        }
    }
}
