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
                bool renamed = references.Count > 0
                    ? TryRenameComponentInAssembly(swApp, references[0].AssemblyDoc, references[0].Component, newName, out errorMessage)
                    : TryRenameDocumentDirectly(swApp, targetDoc, newName, out errorMessage);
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
        /// 在所有已打开装配体文档中递归查找引用目标路径的组件；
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

                    if (((AssemblyDoc)doc).GetComponents(true) is not object[] comps)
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

        /// <summary>激活所属装配体并选中组件后 RenameDocument（Name 不含扩展名）。</summary>
        private static bool TryRenameComponentInAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            Component2 comp,
            string newName,
            out string errorMessage)
        {
            errorMessage = null;
            ModelDoc2 activeBefore = swApp.ActiveDoc as ModelDoc2;
            try
            {
                int activateErrors = 0;
                swApp.ActivateDoc3(
                    assemblyDoc.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref activateErrors);

                assemblyDoc.ClearSelection2(true);
                if (!comp.Select4(false, null, false))
                {
                    errorMessage = "在所属装配体中选中组件失败，无法改名";
                    return false;
                }

                ModelDocExtension modelExt = assemblyDoc.Extension;
                int renameError = modelExt?.RenameDocument(newName) ?? -1;
                if (renameError == (int)swRenameDocumentError_e.swRenameDocumentError_None)
                {
                    return true;
                }

                errorMessage = $"RenameDocument 失败: error={renameError}, 目标名={newName}";
                PluginRuntimeLog.WriteLine($"[重命名文件] {errorMessage}, 装配体={assemblyDoc.GetTitle()}");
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

                errorMessage = $"RenameDocument 失败: error={renameError}, 目标名={newName}";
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
