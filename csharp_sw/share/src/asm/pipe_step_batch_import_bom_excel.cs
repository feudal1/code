using System;
using System.Collections.Generic;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace tools;

/// <summary>
/// 方管 STEP 批量导出后，生成套料「#BatchImportNestPart」导入 BOM：每行一个 STEP 文件，数量在 C 列（无需 STEP 内复制多实例）。
/// </summary>
public static class pipe_step_batch_import_bom_excel
{
    public sealed class Row
    {
        public string StepFileName { get; set; } = string.Empty;
        public string PartName { get; set; } = string.Empty;
        public int Quantity { get; set; } = 1;
    }

    /// <summary>
    /// 写入 <paramref name="squareTubeOutputDirectory"/> 下「{assemblyBaseName}_导入BOM.xlsx」。
    /// </summary>
    public static bool TryWrite(
        string squareTubeOutputDirectory,
        string assemblyBaseName,
        IReadOnlyList<Row> rows,
        out string? excelPath,
        out string? failureReason)
    {
        excelPath = null;
        failureReason = null;

        if (string.IsNullOrWhiteSpace(squareTubeOutputDirectory))
        {
            failureReason = "方管输出目录无效。";
            return false;
        }

        if (rows == null || rows.Count == 0)
        {
            failureReason = "没有可写入导入 BOM 的管件 STEP 行。";
            return false;
        }

        string safeAsmName = SanitizeFileName(string.IsNullOrWhiteSpace(assemblyBaseName) ? "装配体" : assemblyBaseName.Trim());
        excelPath = Path.Combine(squareTubeOutputDirectory.Trim(), $"{safeAsmName}_导入BOM.xlsx");

        try
        {
            asm2bom.EnsureNpoiRuntimeDependenciesForSolidWorksHost();
            Directory.CreateDirectory(squareTubeOutputDirectory.Trim());

            var wb = new XSSFWorkbook();
            ISheet sheet = wb.CreateSheet("导入BOM");
            sheet.SetColumnWidth(0, 40 * 256);
            sheet.SetColumnWidth(1, 24 * 256);
            sheet.SetColumnWidth(2, 10 * 256);

            ICellStyle bordered = wb.CreateCellStyle();
            bordered.Alignment = HorizontalAlignment.Center;
            bordered.VerticalAlignment = VerticalAlignment.Center;
            asm2bom.ApplyBomExcelAllBorders(bordered);

            IRow row0 = sheet.CreateRow(0);
            row0.CreateCell(0).SetCellValue("#BatchImportNestPart");
            row0.CreateCell(1).CellStyle = bordered;
            row0.CreateCell(2).CellStyle = bordered;
            row0.GetCell(0)!.CellStyle = bordered;

            IRow row1 = sheet.CreateRow(1);
            row1.CreateCell(0).SetCellValue("文件名称");
            row1.CreateCell(1).SetCellValue("零件名称");
            row1.CreateCell(2).SetCellValue("数量");
            row1.GetCell(0)!.CellStyle = bordered;
            row1.GetCell(1)!.CellStyle = bordered;
            row1.GetCell(2)!.CellStyle = bordered;

            int excelRow = 2;
            foreach (Row item in rows)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.StepFileName))
                {
                    continue;
                }

                IRow dataRow = sheet.CreateRow(excelRow++);
                dataRow.CreateCell(0).SetCellValue(item.StepFileName.Trim());
                string partName = item.PartName?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(partName))
                {
                    dataRow.CreateCell(1).SetCellValue(partName);
                }
                else
                {
                    dataRow.CreateCell(1);
                }

                int qty = item.Quantity > 0 ? item.Quantity : 1;
                dataRow.CreateCell(2).SetCellValue(qty);
                dataRow.GetCell(0)!.CellStyle = bordered;
                dataRow.GetCell(1)!.CellStyle = bordered;
                dataRow.GetCell(2)!.CellStyle = bordered;
            }

            if (excelRow <= 2)
            {
                failureReason = "导入 BOM 无有效数据行。";
                return false;
            }

            using (var fs = new FileStream(excelPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                wb.Write(fs);
            }

            Console.WriteLine($"管件导入 BOM 已写入：{excelPath}（{excelRow - 2} 行）");
            return true;
        }
        catch (Exception ex)
        {
            failureReason = ex.Message;
            Console.WriteLine($"写入管件导入 BOM 失败：{ex.Message}");
            return false;
        }
    }

    private static string SanitizeFileName(string name)
    {
        string result = name;
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            result = result.Replace(c, '_');
        }

        return string.IsNullOrWhiteSpace(result) ? "装配体" : result;
    }
}
