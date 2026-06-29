using System.Globalization;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace tools
{
    /// <summary>
    /// 将 <see cref="PartDrawingDimensionDatabase"/> 记录导出为带缩略图列的 BOM 风格 Excel。
    /// </summary>
    public static class PartDrawingDimensionExcelExporter
    {
        private const int ThumbMaxWidthPx = 120;
        private const int ThumbMaxHeightPx = 90;
        private const double RowMinHeightPoints = 18;
        private const double RowMaxHeightPoints = 72;

        public static bool TryExportBomExcel(
            string excelPath,
            out string? failureReason,
            string? dbPath = null,
            string? search = null,
            int limit = 5000)
        {
            failureReason = null;
            if (string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = "Excel 路径无效。";
                return false;
            }

            if (!string.Equals(Path.GetExtension(excelPath), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                excelPath = Path.ChangeExtension(excelPath, ".xlsx");
            }

            try
            {
                asm2bom.EnsureNpoiRuntimeDependenciesForSolidWorksHost();
                var db = new PartDrawingDimensionDatabase(dbPath);
                List<PartDrawingDimensionRecord> rows = db.QueryRecentWithThumbnails(limit, search);
                if (rows.Count == 0)
                {
                    failureReason = "没有可导出的出图尺寸记录。";
                    return false;
                }

                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string[] headers =
                {
                    "缩略图",
                    "零件号",
                    "数量",
                    "质量(kg)",
                    "材质",
                    "喷漆颜色",
                    "展开尺寸",
                    "表面积",
                    "类别",
                    "出图时间",
                    "来源",
                    "装配体",
                };

                var wb = new XSSFWorkbook();
                ISheet sheet = wb.CreateSheet("出图尺寸BOM");
                sheet.SetColumnWidth(0, 16 * 256);
                sheet.SetColumnWidth(1, 36 * 256);
                sheet.SetColumnWidth(2, 8 * 256);
                sheet.SetColumnWidth(3, 16 * 256);
                sheet.SetColumnWidth(4, 14 * 256);
                sheet.SetColumnWidth(5, 12 * 256);
                sheet.SetColumnWidth(6, 16 * 256);
                sheet.SetColumnWidth(7, 10 * 256);
                sheet.SetColumnWidth(8, 12 * 256);
                sheet.SetColumnWidth(9, 20 * 256);
                sheet.SetColumnWidth(10, 12 * 256);
                sheet.SetColumnWidth(11, 48 * 256);

                ICellStyle centered = wb.CreateCellStyle();
                centered.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center;
                centered.VerticalAlignment = VerticalAlignment.Center;
                asm2bom.ApplyBomExcelAllBorders(centered);

                ICellStyle headerStyle = wb.CreateCellStyle();
                headerStyle.CloneStyleFrom(centered);
                IFont headerFont = wb.CreateFont();
                headerFont.IsBold = true;
                headerStyle.SetFont(headerFont);

                IRow headerRow = sheet.CreateRow(0);
                for (int c = 0; c < headers.Length; c++)
                {
                    ICell cell = headerRow.CreateCell(c);
                    cell.SetCellValue(headers[c]);
                    cell.CellStyle = headerStyle;
                }

                IDrawing drawing = sheet.CreateDrawingPatriarch();
                int excelRow0 = 1;
                int embedded = 0;

                foreach (PartDrawingDimensionRecord row in rows)
                {
                    IRow dataRow = sheet.CreateRow(excelRow0);
                    SetCell(dataRow, 1, row.PartName, centered);
                    SetCell(dataRow, 2, row.Quantity.ToString(CultureInfo.InvariantCulture), centered);
                    SetCell(dataRow, 3, PartDrawingDimensionDatabase.FormatMassDisplay(row), centered);
                    SetCell(dataRow, 4, row.MaterialDisplay, centered);
                    SetCell(dataRow, 5, FormatPaintDisplay(row), centered);
                    SetCell(dataRow, 6, row.UnfoldedDimension, centered);
                    SetCell(dataRow, 7, row.SurfaceArea?.ToString() ?? "", centered);
                    SetCell(dataRow, 8, row.Category, centered);
                    SetCell(dataRow, 9, row.CreatedAt, centered);
                    SetCell(dataRow, 10, row.Source, centered);
                    SetCell(dataRow, 11, row.AssemblyPath, centered);

                    if (row.ThumbnailPng != null && row.ThumbnailPng.Length > 0
                        && TryEmbedPngBytes(wb, drawing, dataRow, thumbCol0: 0, excelRow0, row.ThumbnailPng))
                    {
                        embedded++;
                    }

                    dataRow.CreateCell(0).CellStyle = centered;

                    excelRow0++;
                }

                using (var fs = new FileStream(excelPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    wb.Write(fs);
                }

                Console.WriteLine(
                    $"[part_drawing_dimensions] 已导出 BOM Excel：{excelPath}（{rows.Count} 行，{embedded} 张缩略图）");
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                Debug.WriteLine($"PartDrawingDimensionExcelExporter: {ex.Message}");
                return false;
            }
        }

        private static void SetCell(IRow row, int col, string? text, ICellStyle style)
        {
            ICell cell = row.CreateCell(col);
            cell.SetCellValue(text ?? "");
            cell.CellStyle = style;
        }

        private static string FormatPaintDisplay(PartDrawingDimensionRecord row)
        {
            if (!string.IsNullOrWhiteSpace(row.PaintColor))
            {
                return row.PaintColor.Trim();
            }

            return row.IsPainted ? "喷漆" : "";
        }

        private static bool TryEmbedPngBytes(
            XSSFWorkbook wb,
            IDrawing drawing,
            IRow row,
            int thumbCol0,
            int excelRow0,
            byte[] pngBytes)
        {
            try
            {
                GetScaledPngPixelSize(pngBytes, ThumbMaxWidthPx, ThumbMaxHeightPx, out _, out int ph);
                int picIdx = wb.AddPicture(pngBytes, PictureType.PNG);
                var anchor = new XSSFClientAnchor(0, 0, 0, 0, thumbCol0, excelRow0, thumbCol0 + 1, excelRow0 + 1);
                anchor.AnchorType = AnchorType.MoveAndResize;
                if (drawing.CreatePicture(anchor, picIdx) is XSSFPicture picture)
                {
                    picture.Resize(1.0);
                }

                row.HeightInPoints = (float)Math.Min(
                    RowMaxHeightPoints,
                    Math.Max(RowMinHeightPoints, ph * 72.0 / 96.0));
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"嵌入缩略图失败 row={excelRow0}: {ex.Message}");
                return false;
            }
        }

        private static void GetScaledPngPixelSize(byte[] pngBytes, int maxW, int maxH, out int w, out int h)
        {
            w = maxW;
            h = maxH;
            try
            {
                using var ms = new MemoryStream(pngBytes);
                using var img = System.Drawing.Image.FromStream(ms);
                double scale = Math.Min(Math.Min(maxW / (double)img.Width, maxH / (double)img.Height), 1.0);
                w = Math.Max(1, (int)Math.Round(img.Width * scale));
                h = Math.Max(1, (int)Math.Round(img.Height * scale));
            }
            catch
            {
                // ignore
            }
        }
    }
}
