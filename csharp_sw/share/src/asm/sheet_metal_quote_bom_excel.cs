using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace tools
{
    /// <summary>
    /// 钣金报价 BOM：列结构对齐桌面「生产记录最新.xls」前 11 列
    /// （日期 / 零件名称 / 展开长宽厚 / 材质 / 原材重量 / 材料单价 / 原材费用 / 数量 / 总价）。
    /// </summary>
    public static class SheetMetalQuoteBomExcel
    {
        public sealed class QuoteRow
        {
            public string PartName { get; set; } = "";
            public double LengthMm { get; set; }
            public double WidthMm { get; set; }
            public double ThicknessMm { get; set; }
            public string MaterialName { get; set; } = "";
            public bool IsStainless { get; set; }
            public int Quantity { get; set; } = 1;
        }

        public static bool TryWrite(
            string excelPath,
            string? assemblyDisplayName,
            IReadOnlyList<QuoteRow> rows,
            out string? failureReason)
        {
            failureReason = null;
            if (string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = "Excel 路径无效。";
                return false;
            }

            if (rows == null || rows.Count == 0)
            {
                failureReason = "没有可导出的钣金报价行。";
                return false;
            }

            if (!string.Equals(Path.GetExtension(excelPath), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                excelPath = Path.ChangeExtension(excelPath, ".xlsx");
            }

            try
            {
                asm2bom.EnsureNpoiRuntimeDependenciesForSolidWorksHost();

                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var wb = new XSSFWorkbook();
                ISheet sheet = wb.CreateSheet("钣金报价");

                ICellStyle headerStyle = wb.CreateCellStyle();
                headerStyle.Alignment = HorizontalAlignment.Center;
                headerStyle.VerticalAlignment = VerticalAlignment.Center;
                headerStyle.WrapText = true;
                IFont headerFont = wb.CreateFont();
                headerFont.IsBold = true;
                headerStyle.SetFont(headerFont);

                ICellStyle centered = wb.CreateCellStyle();
                centered.Alignment = HorizontalAlignment.Center;
                centered.VerticalAlignment = VerticalAlignment.Center;

                ICellStyle numberStyle = wb.CreateCellStyle();
                numberStyle.Alignment = HorizontalAlignment.Center;
                numberStyle.VerticalAlignment = VerticalAlignment.Center;
                numberStyle.DataFormat = wb.CreateDataFormat().GetFormat("0.00");

                ICellStyle dateStyle = wb.CreateCellStyle();
                dateStyle.CloneStyleFrom(centered);
                dateStyle.DataFormat = wb.CreateDataFormat().GetFormat("yyyy/m/d");

                // 行0 占位；行1 材料品牌；行2/3 表头（对齐生产记录 11 列）
                IRow brandRow = sheet.CreateRow(1);
                ICell brandCell = brandRow.CreateCell(5);
                string brand = string.IsNullOrWhiteSpace(assemblyDisplayName)
                    ? "材料品牌："
                    : "材料品牌：" + assemblyDisplayName.Trim();
                brandCell.SetCellValue(brand);

                IRow h1 = sheet.CreateRow(2);
                SetHeader(h1, 0, "日期", headerStyle);
                SetHeader(h1, 1, "零件\n名称", headerStyle);
                SetHeader(h1, 2, "展开尺寸", headerStyle);
                SetHeader(h1, 5, "材质", headerStyle);
                SetHeader(h1, 6, "原材重量  KG", headerStyle);
                SetHeader(h1, 7, "材料单价", headerStyle);
                SetHeader(h1, 8, "原材费用", headerStyle);

                IRow h2 = sheet.CreateRow(3);
                SetHeader(h2, 2, "长", headerStyle);
                SetHeader(h2, 3, "宽", headerStyle);
                SetHeader(h2, 4, "厚", headerStyle);
                SetHeader(h2, 9, "数量", headerStyle);
                SetHeader(h2, 10, "总价", headerStyle);

                TryMerge(sheet, 2, 3, 0, 0);
                TryMerge(sheet, 2, 3, 1, 1);
                TryMerge(sheet, 2, 2, 2, 4);
                TryMerge(sheet, 2, 3, 5, 5);
                TryMerge(sheet, 2, 3, 6, 6);
                TryMerge(sheet, 2, 3, 7, 7);
                TryMerge(sheet, 2, 2, 8, 10);

                int[] widths = { 12, 28, 10, 10, 8, 14, 12, 10, 10, 8, 10 };
                for (int c = 0; c < widths.Length; c++)
                {
                    sheet.SetColumnWidth(c, widths[c] * 256);
                }

                sheet.GetRow(2).HeightInPoints = 32;
                sheet.GetRow(3).HeightInPoints = 20;

                for (int i = 0; i < rows.Count; i++)
                {
                    QuoteRow src = rows[i];
                    int excelRow = 4 + i;
                    IRow row = sheet.CreateRow(excelRow);

                    if (i == 0)
                    {
                        ICell dateCell = row.CreateCell(0);
                        dateCell.SetCellValue(DateTime.Today);
                        dateCell.CellStyle = dateStyle;
                    }

                    SetText(row, 1, src.PartName?.Trim() ?? "", centered);

                    double L = Math.Max(0, src.LengthMm);
                    double W = Math.Max(0, src.WidthMm);
                    double T = Math.Max(0, src.ThicknessMm);
                    if (L > 0) SetNumber(row, 2, L, numberStyle);
                    if (W > 0) SetNumber(row, 3, W, numberStyle);
                    if (T > 0) SetNumber(row, 4, T, numberStyle);

                    ResolveMaterial(src, out string materialName, out double unitPrice, out double density);
                    SetText(row, 5, materialName, centered);

                    double weightKg = L > 0 && W > 0 && T > 0 ? L * W * T * density / 1_000_000.0 : 0;
                    double materialCost = weightKg * unitPrice;
                    int qty = src.Quantity > 0 ? src.Quantity : 1;
                    double materialTotal = materialCost * qty;

                    if (weightKg > 0) SetNumber(row, 6, weightKg, numberStyle);
                    if (unitPrice > 0) SetNumber(row, 7, unitPrice, numberStyle);
                    if (materialCost > 0) SetNumber(row, 8, materialCost, numberStyle);
                    SetNumber(row, 9, qty, numberStyle);
                    if (materialTotal > 0) SetNumber(row, 10, materialTotal, numberStyle);
                }

                using (var fs = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fs);
                }

                wb.Close();
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 从「升序 t×w×l」或任意三段尺寸串解析长/宽/厚；厚度优先用 <paramref name="thicknessHintMm"/>。
        /// </summary>
        public static bool TryParseLengthWidthThickness(
            string? dimensionDisplay,
            double thicknessHintMm,
            out double lengthMm,
            out double widthMm,
            out double thicknessMm)
        {
            lengthMm = 0;
            widthMm = 0;
            thicknessMm = 0;

            var nums = new List<double>(3);
            if (!string.IsNullOrWhiteSpace(dimensionDisplay))
            {
                string[] parts = dimensionDisplay.Trim()
                    .Split(new[] { 'x', 'X', '×', '*' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string p in parts)
                {
                    if (TryParseDouble(p, out double v) && v > 0)
                    {
                        nums.Add(v);
                    }
                }
            }

            if (nums.Count == 0 && thicknessHintMm <= 0.1)
            {
                return false;
            }

            if (thicknessHintMm > 0.1)
            {
                thicknessMm = thicknessHintMm;
            }
            else if (nums.Count >= 3)
            {
                nums.Sort();
                thicknessMm = nums[0];
            }

            var plane = new List<double>(nums.Count);
            bool skippedThickness = false;
            foreach (double n in nums)
            {
                if (!skippedThickness && thicknessMm > 0.1 && Math.Abs(n - thicknessMm) < 0.05)
                {
                    skippedThickness = true;
                    continue;
                }

                plane.Add(n);
            }

            if (plane.Count < 2 && nums.Count >= 2)
            {
                // 板厚与边长碰巧接近时，退回取最大两边
                plane.Clear();
                nums.Sort();
                for (int i = nums.Count - 1; i >= 0 && plane.Count < 2; i--)
                {
                    plane.Add(nums[i]);
                }
            }

            if (plane.Count >= 2)
            {
                lengthMm = Math.Max(plane[0], plane[1]);
                widthMm = Math.Min(plane[0], plane[1]);
                return lengthMm > 0 && widthMm > 0 && thicknessMm > 0;
            }

            if (plane.Count == 1)
            {
                lengthMm = plane[0];
                return lengthMm > 0 && thicknessMm > 0;
            }

            return thicknessMm > 0;
        }

        public static void ResolveMaterial(
            QuoteRow src,
            out string materialName,
            out double unitPriceYuanPerKg,
            out double densityGPerCm3)
        {
            string hint = (src.MaterialName ?? "") + " " + (src.PartName ?? "");
            string compact = hint.Replace(" ", "").ToUpperInvariant();

            if (compact.Contains("304"))
            {
                materialName = "304不锈钢";
                unitPriceYuanPerKg = 28;
                densityGPerCm3 = 7.93;
                return;
            }

            if (compact.Contains("430"))
            {
                materialName = "430不锈铁";
                unitPriceYuanPerKg = 18;
                densityGPerCm3 = 7.93;
                return;
            }

            if (src.IsStainless
                || compact.Contains("201")
                || compact.Contains("SUS")
                || compact.Contains("不锈钢")
                || compact.Contains("不銹鋼"))
            {
                materialName = "201不锈钢";
                unitPriceYuanPerKg = 18;
                densityGPerCm3 = 7.93;
                return;
            }

            if (!string.IsNullOrWhiteSpace(src.MaterialName)
                && !src.MaterialName.TrimStart().StartsWith("铁", StringComparison.Ordinal))
            {
                materialName = src.MaterialName.Trim();
            }
            else
            {
                materialName = "冷轧";
            }

            unitPriceYuanPerKg = 10;
            densityGPerCm3 = 7.85;
        }

        private static void SetHeader(IRow row, int col, string text, ICellStyle style)
        {
            ICell cell = row.CreateCell(col);
            cell.SetCellValue(text);
            cell.CellStyle = style;
        }

        private static void SetText(IRow row, int col, string text, ICellStyle style)
        {
            ICell cell = row.CreateCell(col);
            cell.SetCellValue(text ?? "");
            cell.CellStyle = style;
        }

        private static void SetNumber(IRow row, int col, double value, ICellStyle style)
        {
            ICell cell = row.CreateCell(col);
            cell.SetCellValue(value);
            cell.CellStyle = style;
        }

        private static void TryMerge(ISheet sheet, int r1, int r2, int c1, int c2)
        {
            if (r1 == r2 && c1 == c2)
            {
                return;
            }

            try
            {
                sheet.AddMergedRegion(new CellRangeAddress(r1, r2, c1, c2));
            }
            catch
            {
                // 忽略合并冲突
            }
        }

        private static bool TryParseDouble(string? text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
    }
}
