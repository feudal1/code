using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace tools
{
    /// <summary>标注喷漆件：弹窗设置颜色并写入喷漆件向量库（不修改零件/装配体自定义属性）。</summary>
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

        /// <summary>AI / HTTP 桥：写入喷漆件向量库（含喷漆颜色），不弹窗、不改 SW 文档属性。</summary>
        public static bool TryMarkWithPaintColor(SldWorks swApp, string filePath, string paintColor, out string message)
        {
            message = string.Empty;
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
            return PaintedPartVectorStore.TryMarkByFilePath(normalizedPath, out message, normalizedColor);
        }

        public static bool TryMarkWithPaintColorPrompt(SldWorks swApp, string filePath, out string message)
        {
            message = string.Empty;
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

            string existingColor = TryReadExistingPaintColor(normalizedPath);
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

        private static string TryReadExistingPaintColor(string filePath)
        {
            PaintedPartVectorStore.Initialize();
            return PaintedPartVectorStore.GetPaintColorByFilePath(filePath);
        }

        /// <summary>读取喷漆件向量库状态、库内喷漆颜色、相似度得分及最相似记录名（供 HTTP 桥结构化返回）。</summary>
        public static bool TryReadPaintInfo(
            SldWorks swApp,
            string filePath,
            out bool inVectorStore,
            out string paintColor,
            out double similarityScore,
            out string? bestMatchName)
        {
            inVectorStore = false;
            paintColor = string.Empty;
            similarityScore = 0.0;
            bestMatchName = null;
            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                return false;
            }

            PaintedPartVectorStore.Initialize();
            string documentName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (PaintedPartVectorStore.TryIsPaintedPart(normalizedPath, out bool isPainted) && isPainted)
            {
                inVectorStore = true;
                paintColor = PaintedPartVectorStore.GetPaintColorByFilePath(normalizedPath);
                similarityScore = 1.0;
                bestMatchName = documentName;
                return true;
            }

            string ext = Path.GetExtension(normalizedPath);
            if (!ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var matches = PaintedPartVectorStore.SearchSimilar(documentName, topK: 5);
            if (matches.Count == 0)
            {
                return true;
            }

            var best = matches
                .Where(m => string.Equals(m.DocType, "assembly", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.Score)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(best.DocumentName))
            {
                bestMatchName = best.DocumentName;
                similarityScore = best.Score;
                if (best.Score >= 0.8)
                {
                    inVectorStore = true;
                    paintColor = PaintedPartVectorStore.GetPaintColorByFilePath(best.FilePath);
                }
            }

            return true;
        }

        /// <summary>查询喷漆信息：喷漆件向量库标注状态 + 库内喷漆颜色。</summary>
        public static bool TryQueryPaintInfo(SldWorks swApp, string filePath, out string message)
        {
            message = string.Empty;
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

            if (!TryReadPaintInfo(swApp, normalizedPath, out bool inVectorStore, out string paintColor, out double similarityScore, out string? bestMatchName))
            {
                message = "读取喷漆信息失败";
                return false;
            }

            string vectorStatus = inVectorStore ? "已标注" : "未标注";
            string colorDisplay = string.IsNullOrWhiteSpace(paintColor) ? "(空)" : paintColor.Trim();
            string bestMatchDisplay = string.IsNullOrWhiteSpace(bestMatchName) ? "(无)" : bestMatchName.Trim();
            message =
                $"{documentName}{System.Environment.NewLine}喷漆件库: {vectorStatus}{System.Environment.NewLine}喷漆颜色: {colorDisplay}{System.Environment.NewLine}最相似记录: {bestMatchDisplay}{System.Environment.NewLine}相似度得分: {similarityScore:F2}";
            return true;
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
