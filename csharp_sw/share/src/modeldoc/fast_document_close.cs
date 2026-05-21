using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>批处理/BOM 临时打开文档后快速关闭：不保存，避免 CloseDoc 触发写盘对话框或慢关。</summary>
    public static class fast_document_close
    {
        /// <summary>隐藏 → 清除脏标记 → CloseDoc；仍打开则 ReloadOrReplace 丢弃修改后再关。</summary>
        public static void CloseWithoutSave(SldWorks swApp, ModelDoc2 doc, string filePath)
        {
            if (swApp == null || doc == null)
            {
                return;
            }

            try
            {
                doc.Visible = false;
            }
            catch
            {
                // 忽略
            }

            string closeKey = doc.GetTitle()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(closeKey))
            {
                closeKey = filePath?.Trim() ?? string.Empty;
            }

            TryClearSaveFlag(doc);
            PumpStaMessagesIfHosted();
            InvokeCloseDocument(swApp, closeKey, filePath);

            if (IsDocumentStillOpen(swApp, doc, closeKey, filePath))
            {
                TryDiscardChangesFromDisk(doc, filePath);
                PumpStaMessagesIfHosted();
                InvokeCloseDocument(swApp, closeKey, filePath);
            }
        }

        private static void InvokeCloseDocument(SldWorks swApp, string closeKey, string filePath)
        {
            if (string.IsNullOrEmpty(closeKey))
            {
                return;
            }

            try
            {
                swApp.CloseDoc(closeKey);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"fast_document_close CloseDoc({closeKey}): {ex.Message}");
                if (!string.IsNullOrEmpty(filePath)
                    && !string.Equals(closeKey, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        swApp.CloseDoc(filePath);
                    }
                    catch
                    {
                        // 忽略
                    }
                }
            }
        }

        private static bool IsDocumentStillOpen(
            SldWorks swApp,
            ModelDoc2 doc,
            string closeKey,
            string filePath)
        {
            if (IsSameOpenDocument(TryGetOpenDocument(swApp, closeKey), doc))
            {
                return true;
            }

            return !string.IsNullOrEmpty(filePath)
                && !string.Equals(closeKey, filePath, StringComparison.OrdinalIgnoreCase)
                && IsSameOpenDocument(TryGetOpenDocument(swApp, filePath), doc);
        }

        private static bool IsSameOpenDocument(ModelDoc2? candidate, ModelDoc2 doc)
        {
            if (candidate == null)
            {
                return false;
            }

            try
            {
                return ReferenceEquals(candidate, doc);
            }
            catch
            {
                string a = candidate.GetTitle()?.Trim() ?? string.Empty;
                string b = doc.GetTitle()?.Trim() ?? string.Empty;
                return !string.IsNullOrEmpty(a)
                    && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static ModelDoc2? TryGetOpenDocument(SldWorks swApp, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            try
            {
                return swApp.GetOpenDocumentByName(name.Trim()) as ModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        private static void TryClearSaveFlag(ModelDoc2 doc)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.InvokeMethod;
            try
            {
                MethodInfo? setSaveFlag = ((object)doc).GetType().GetMethod(
                    "SetSaveFlag",
                    flags,
                    null,
                    new[] { typeof(bool) },
                    null);
                setSaveFlag?.Invoke(doc, new object[] { false });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"fast_document_close TryClearSaveFlag: {ex.Message}");
            }
        }

        private static void TryDiscardChangesFromDisk(ModelDoc2 doc, string filePath)
        {
            string path = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                path = doc.GetPathName()?.Trim() ?? string.Empty;
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            string cfg = string.Empty;
            try
            {
                ConfigurationManager? cm = doc.ConfigurationManager;
                Configuration? active = cm?.ActiveConfiguration;
                cfg = active?.Name ?? string.Empty;
            }
            catch
            {
                // 忽略
            }

            if (TryInvokeReloadOrReplace(doc, path, cfg))
            {
                return;
            }

            try
            {
                object? ext = doc.Extension;
                if (ext != null)
                {
                    TryInvokeReloadOrReplace(ext, path, cfg);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"fast_document_close TryDiscardChangesFromDisk: {ex.Message}");
            }
        }

        private static bool TryInvokeReloadOrReplace(object target, string path, string configurationName)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.InvokeMethod;
            foreach (MethodInfo method in target.GetType().GetMethods(flags))
            {
                if (!string.Equals(method.Name, "ReloadOrReplace", StringComparison.Ordinal))
                {
                    continue;
                }

                object?[]? args = BuildReloadOrReplaceArguments(method.GetParameters(), path, configurationName);
                if (args == null)
                {
                    continue;
                }

                try
                {
                    method.Invoke(target, args);
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"fast_document_close ReloadOrReplace: {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            return false;
        }

        private static object?[]? BuildReloadOrReplaceArguments(
            ParameterInfo[] parameters,
            string path,
            string configurationName)
        {
            return parameters.Length switch
            {
                0 => Array.Empty<object?>(),
                1 => new object?[] { path },
                2 => new object?[] { path, configurationName },
                3 => new object?[] { path, configurationName, true },
                4 => new object?[] { path, configurationName, true, 0 },
                5 => new object?[] { path, configurationName, true, 0, false },
                _ => null
            };
        }

        private static void PumpStaMessagesIfHosted()
        {
            try
            {
                if (Application.MessageLoop)
                {
                    Application.DoEvents();
                }
            }
            catch
            {
                // 忽略
            }
        }
    }
}
