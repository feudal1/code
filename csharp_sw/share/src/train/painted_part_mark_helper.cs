using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>标注喷漆件：弹窗设置颜色并写入文档自定义属性「喷漆颜色」。</summary>
    public static class PaintedPartMarkHelper
    {
        /// <summary>常用喷漆颜色：RAL 代号 + 中文色名，如 RAL7001灰色。</summary>
        private static readonly string[] CommonPaintColors =
        {
            "RAL7001灰色",
            "RAL7035浅灰",
            "RAL9005黑色",
            "RAL9003白色",
            "RAL5015天蓝",
        };

        /// <summary>将口语/简写喷漆颜色规范为 RAL 代号+色名（如 7001、喷漆7001 → RAL7001灰色）。</summary>
        public static string NormalizePaintColorInput(string? raw)
        {
            string s = raw?.Trim() ?? string.Empty;
            if (s.Length == 0)
            {
                return string.Empty;
            }

            foreach (string known in CommonPaintColors)
            {
                if (string.Equals(known, s, StringComparison.OrdinalIgnoreCase))
                {
                    return known;
                }
            }

            if (s.StartsWith("喷漆", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(2).Trim();
            }

            if (s.StartsWith("RAL", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(3).Trim();
            }

            string digits = string.Empty;
            foreach (char ch in s)
            {
                if (char.IsDigit(ch))
                {
                    digits += ch;
                }
                else if (digits.Length > 0)
                {
                    break;
                }
            }

            if (digits.Length > 0)
            {
                foreach (string known in CommonPaintColors)
                {
                    if (known.IndexOf(digits, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return known;
                    }
                }
            }

            return raw!.Trim();
        }

        /// <summary>AI / HTTP 桥：写入喷漆件向量库并设置文档「喷漆颜色」，不弹窗。</summary>
        public static bool TryMarkWithPaintColor(SldWorks swApp, string filePath, string paintColor, out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                message = "文件路径为空";
                return false;
            }

            string normalizedColor = NormalizePaintColorInput(paintColor);
            if (normalizedColor.Length == 0)
            {
                message = "喷漆颜色不能为空";
                return false;
            }

            PaintedPartVectorStore.Initialize();
            if (!PaintedPartVectorStore.TryMarkByFilePath(normalizedPath, out message))
            {
                return false;
            }

            if (!TryWritePaintColorToDocument(swApp, normalizedPath, normalizedColor, out string? writeErr))
            {
                message += System.Environment.NewLine + $"喷漆颜色未写入文档：{writeErr ?? "未知错误"}";
                return true;
            }

            message += System.Environment.NewLine + $"喷漆颜色：{normalizedColor}";
            return true;
        }

        public static bool TryMarkWithPaintColorPrompt(SldWorks swApp, string filePath, out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                message = "文件路径为空";
                return false;
            }

            string documentName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (string.IsNullOrEmpty(documentName))
            {
                message = "无法解析文档名";
                return false;
            }

            string existingColor = TryReadExistingPaintColor(swApp, normalizedPath);
            if (!TryPromptPaintColor(documentName, existingColor, out string paintColor))
            {
                message = "已取消";
                return false;
            }

            paintColor = paintColor.Trim();
            if (paintColor.Length == 0)
            {
                message = "请输入喷漆颜色";
                return false;
            }

            return TryMarkWithPaintColor(swApp, normalizedPath, paintColor, out message);
        }

        public static bool TryMarkDocumentWithPaintColorPrompt(SldWorks swApp, ModelDoc2? model, out string message)
        {
            message = string.Empty;
            if (model == null)
            {
                message = "没有打开的文档";
                return false;
            }

            string? path = model.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                message = "文档尚未保存，请先保存后再操作";
                return false;
            }

            return TryMarkWithPaintColorPrompt(swApp, path, out message);
        }

        private static string TryReadExistingPaintColor(SldWorks swApp, string filePath)
        {
            if (TryGetOpenModel(swApp, filePath, out ModelDoc2? openDoc, out _))
            {
                return drawing_process_flow.ReadPaintColorFromModel(openDoc);
            }

            if (!TryOpenDocumentSilent(swApp, filePath, out ModelDoc2? doc, out int docType))
            {
                return string.Empty;
            }

            try
            {
                return drawing_process_flow.ReadPaintColorFromModel(doc);
            }
            finally
            {
                fast_document_close.CloseWithoutSave(swApp, doc!, filePath);
            }
        }

        /// <summary>读取喷漆件向量库状态与文档「喷漆颜色」（供 HTTP 桥结构化返回）。</summary>
        public static bool TryReadPaintInfo(
            SldWorks swApp,
            string filePath,
            out bool inVectorStore,
            out string paintColor)
        {
            inVectorStore = false;
            paintColor = string.Empty;
            if (swApp == null)
            {
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                return false;
            }

            PaintedPartVectorStore.Initialize();
            inVectorStore = PaintedPartVectorStore.TryIsPaintedPart(normalizedPath, out bool isPainted)
                && isPainted;
            paintColor = TryReadExistingPaintColor(swApp, normalizedPath)?.Trim() ?? string.Empty;
            return true;
        }

        /// <summary>查询喷漆信息：喷漆件向量库标注状态 + 文档自定义属性「喷漆颜色」。</summary>
        public static bool TryQueryPaintInfo(SldWorks swApp, string filePath, out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                message = "文件路径为空";
                return false;
            }

            string documentName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (string.IsNullOrEmpty(documentName))
            {
                message = "无法解析文档名";
                return false;
            }

            if (!TryReadPaintInfo(swApp, normalizedPath, out bool inVectorStore, out string paintColor))
            {
                message = "读取喷漆信息失败";
                return false;
            }

            string vectorStatus = inVectorStore ? "已标注" : "未标注";
            string colorDisplay = string.IsNullOrWhiteSpace(paintColor) ? "(空)" : paintColor.Trim();
            message =
                $"{documentName}{System.Environment.NewLine}喷漆件库: {vectorStatus}{System.Environment.NewLine}喷漆颜色: {colorDisplay}";
            return true;
        }

        private static bool TryWritePaintColorToDocument(
            SldWorks swApp,
            string filePath,
            string paintColor,
            out string? errorMessage)
        {
            errorMessage = null;
            bool openedHere = false;
            ModelDoc2? model = null;

            if (TryGetOpenModel(swApp, filePath, out model, out _))
            {
                // 已打开
            }
            else if (TryOpenDocumentSilent(swApp, filePath, out model, out _))
            {
                openedHere = true;
            }

            if (model == null)
            {
                errorMessage = "无法打开目标文档";
                return false;
            }

            if (!PartCustomProperties.TryWriteCustomInfoText(
                    model,
                    drawing_process_flow.PaintColorPropertyName,
                    paintColor,
                    out errorMessage))
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, filePath);
                }

                return false;
            }

            if (!TrySaveDocumentSilent(model, out string? saveErr))
            {
                errorMessage = saveErr;
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, filePath);
                }

                return false;
            }

            if (openedHere)
            {
                try
                {
                    swApp.CloseDoc(model.GetTitle());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"关闭临时打开的文档失败：{ex.Message}");
                }
            }

            return true;
        }

        private static bool TryGetOpenModel(SldWorks swApp, string filePath, out ModelDoc2? model, out int docType)
        {
            model = null;
            docType = 0;
            string path = filePath.Trim();
            model = swApp.GetOpenDocumentByName(path) as ModelDoc2;
            if (model == null)
            {
                string fileName = Path.GetFileName(path);
                if (!string.IsNullOrEmpty(fileName))
                {
                    model = swApp.GetOpenDocumentByName(fileName) as ModelDoc2;
                }
            }

            if (model == null)
            {
                return false;
            }

            try
            {
                docType = model.GetType();
            }
            catch
            {
                docType = 0;
            }

            string? openPath = model.GetPathName()?.Trim();
            return !string.IsNullOrEmpty(openPath)
                && string.Equals(openPath, path, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryOpenDocumentSilent(
            SldWorks swApp,
            string filePath,
            out ModelDoc2? model,
            out int docType)
        {
            model = null;
            docType = 0;
            string path = filePath.Trim();
            string ext = Path.GetExtension(path);
            if (ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                docType = (int)swDocumentTypes_e.swDocPART;
            }
            else if (ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                docType = (int)swDocumentTypes_e.swDocASSEMBLY;
            }
            else
            {
                return false;
            }

            try
            {
                int errors = 0;
                int warnings = 0;
                model = swApp.OpenDoc6(
                    path,
                    docType,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings) as ModelDoc2;
                return model != null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"打开文档失败 {path}: {ex.Message}");
                return false;
            }
        }

        private static bool TrySaveDocumentSilent(ModelDoc2 model, out string? errorMessage)
        {
            errorMessage = null;
            try
            {
                int errors = 0;
                int warnings = 0;
                bool ok = model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
                if (!ok)
                {
                    errorMessage = $"保存失败 errors={errors} warnings={warnings}";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        private static bool TryPromptPaintColor(string documentName, string existingColor, out string paintColor)
        {
            paintColor = string.Empty;
            using var form = new Form
            {
                Text = "设置喷漆颜色",
                Size = new Size(460, 210),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
            };

            var docLabel = new Label
            {
                Text = $"文档：{documentName}",
                Left = 12,
                Top = 12,
                Width = 420,
            };

            var colorLabel = new Label
            {
                Text = "喷漆颜色：",
                Left = 12,
                Top = 44,
                Width = 80,
            };

            var colorBox = new ComboBox
            {
                Left = 92,
                Top = 40,
                Width = 340,
                DropDownStyle = ComboBoxStyle.DropDown,
            };
            colorBox.Items.AddRange(CommonPaintColors);
            colorBox.Text = existingColor?.Trim() ?? string.Empty;
            if (colorBox.Text.Length == 0 && colorBox.Items.Count > 0)
            {
                colorBox.SelectedIndex = 0;
            }
            else
            {
                colorBox.SelectAll();
            }

            var okButton = new Button
            {
                Text = "确定",
                Left = 276,
                Top = 120,
                Width = 75,
                DialogResult = DialogResult.OK,
            };

            var cancelButton = new Button
            {
                Text = "取消",
                Left = 357,
                Top = 120,
                Width = 75,
                DialogResult = DialogResult.Cancel,
            };

            form.Controls.Add(docLabel);
            form.Controls.Add(colorLabel);
            form.Controls.Add(colorBox);
            form.Controls.Add(okButton);
            form.Controls.Add(cancelButton);
            form.AcceptButton = okButton;
            form.CancelButton = cancelButton;
            form.Shown += (_, _) => colorBox.Focus();

            if (form.ShowDialog() != DialogResult.OK)
            {
                return false;
            }

            paintColor = colorBox.Text.Trim();
            return true;
        }
    }
}
