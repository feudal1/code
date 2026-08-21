using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace tools
{
    /// <summary>装配体工程图左下角的自定义零件表，不使用 SolidWorks BOM 表。</summary>
    public static class assembly_drawing_parts_table
    {
        // 与右下角明细栏相同，距图框边缘约 5 mm。
        private const double AnchorX = 0.005;
        private const double AnchorY = 0.005;
        private const double CharHeightM = 0.003;
        private const string FontName = "宋体";

        private sealed class PartRow
        {
            public string PartNumber = string.Empty;
            public string Dimension = string.Empty;
            public int Quantity;
        }

        /// <summary>在工程图左下角创建“项目号/零件号/规格尺寸/数量”表。</summary>
        public static void Apply(ModelDoc2 drawingDoc, AssemblyDoc assembly)
        {
            if (drawingDoc == null || assembly == null
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            if (!(drawingDoc is DrawingDoc drawing))
            {
                return;
            }

            List<PartRow> rows = CollectRows(assembly);
            try
            {
                drawing.ActivateSheet("图纸 1");
                object tableObject = drawing.InsertTableAnnotation2(
                    false,
                    AnchorX,
                    AnchorY,
                    (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomLeft,
                    string.Empty,
                    rows.Count + 1,
                    4);
                TableAnnotation? table = tableObject as TableAnnotation;
                if (table == null)
                {
                    Console.WriteLine("警告：自定义装配体零件表插入失败");
                    return;
                }

                string[] headers = { "项目号", "零件号", "规格尺寸", "数量" };
                for (int c = 0; c < headers.Length; c++)
                {
                    table.set_Text(0, c, headers[c]);
                }

                for (int i = 0; i < rows.Count; i++)
                {
                    PartRow row = rows[i];
                    int tableRow = i + 1;
                    table.set_Text(tableRow, 0, (i + 1).ToString(CultureInfo.InvariantCulture));
                    table.set_Text(tableRow, 1, row.PartNumber);
                    table.set_Text(tableRow, 2, row.Dimension);
                    table.set_Text(tableRow, 3, row.Quantity.ToString(CultureInfo.InvariantCulture));
                }

                SetColumnWidths(table);
                ApplyTextFormat(drawingDoc, table);
                drawingDoc.EditRebuild3();
                Console.WriteLine($"已生成自定义装配体零件表（{rows.Count} 行：项目号/零件号/规格尺寸/数量）");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：生成自定义装配体零件表失败：{ex.Message}");
            }
        }

        private static List<PartRow> CollectRows(AssemblyDoc assembly)
        {
            var byPath = new Dictionary<string, PartRow>(StringComparer.OrdinalIgnoreCase);
            object componentsObject = assembly.GetComponents(true);
            object[] components = componentsObject as object[] ?? Array.Empty<object>();
            foreach (object componentObject in components)
            {
                if (!(componentObject is Component2 component))
                {
                    continue;
                }

                try
                {
                    ModelDoc2 model = component.GetModelDoc2() as ModelDoc2;
                    if (model == null || model.GetType() != (int)swDocumentTypes_e.swDocPART)
                    {
                        continue;
                    }

                    string path = component.GetPathName() ?? string.Empty;
                    string key = string.IsNullOrWhiteSpace(path) ? component.Name2 : path;
                    if (byPath.TryGetValue(key, out PartRow? existing))
                    {
                        existing.Quantity++;
                        continue;
                    }

                    byPath[key] = new PartRow
                    {
                        PartNumber = GetPartNumber(component, path),
                        Dimension = FormatGetBox(component),
                        Quantity = 1,
                    };
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"CollectRows: {ex.Message}");
                }
            }

            var result = new List<PartRow>(byPath.Values);
            result.Sort((a, b) => string.Compare(a.PartNumber, b.PartNumber, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static string GetPartNumber(Component2 component, string path)
        {
            string name = Path.GetFileNameWithoutExtension(path ?? string.Empty);
            return string.IsNullOrWhiteSpace(name) ? (component.Name2 ?? string.Empty) : name;
        }

        private static string FormatGetBox(Component2 component)
        {
            object boxObject = component.GetBox(false, false);
            double[]? box = boxObject as double[];
            if (box == null || box.Length < 6)
            {
                return string.Empty;
            }

            double[] dimensions =
            {
                Math.Abs(box[3] - box[0]) * 1000.0,
                Math.Abs(box[4] - box[1]) * 1000.0,
                Math.Abs(box[5] - box[2]) * 1000.0,
            };
            Array.Sort(dimensions);
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}x{1}x{2}",
                FormatDimension(dimensions[0]),
                FormatDimension(dimensions[1]),
                FormatDimension(dimensions[2]));
        }

        private static string FormatDimension(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static void SetColumnWidths(TableAnnotation table)
        {
            try
            {
                var behavior = (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange;
                table.SetColumnWidth(0, 0.018, behavior);
                table.SetColumnWidth(1, 0.050, behavior);
                table.SetColumnWidth(2, 0.055, behavior);
                table.SetColumnWidth(3, 0.022, behavior);
            }
            catch { }
        }

        private static void ApplyTextFormat(ModelDoc2 drawingDoc, TableAnnotation table)
        {
            try
            {
                TextFormat? format = drawingDoc.GetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat) as TextFormat;
                format ??= table.GetTextFormat() as TextFormat;
                if (format == null)
                {
                    return;
                }

                format.CharHeight = CharHeightM;
                format.CharHeightInPts = (int)Math.Round(CharHeightM * 1000.0 / 25.4 * 72.0);
                format.TypeFaceName = FontName;
                table.SetTextFormat(false, format);
            }
            catch { }
        }
    }
}
