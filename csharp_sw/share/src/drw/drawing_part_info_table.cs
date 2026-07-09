using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// newdrw 工程图右下角零件信息表（所属、材质、名称、数量），链接工程图自定义属性。
    /// </summary>
    public static class drawing_part_info_table
    {
        /// <summary>与 drw_view_layout.json titleBlock 保留区右下对齐（mm→m），底边距图框 5mm。</summary>
        private const double AnchorXM = 0.292;
        private const double AnchorYM = 0.005;
        private const string ManagedLabelCell = "所属";

        private static readonly (string Label, string PropertyName)[] Rows =
        {
            ("所属", PartCustomProperties.BelongingAssemblyPropertyName),
            ("材质", PartCustomProperties.MaterialPropertyName),
            ("名称", PartCustomProperties.PartNamePropertyName),
            ("数量", PartCustomProperties.QuantityPropertyName),
        };

        /// <summary>
        /// 在工程图 sheet 右下角插入/替换零件信息表（须在属性同步到工程图之后调用）。
        /// <paramref name="partNameOverride"/> 非空时「名称」列写固定文本（多实体各 sheet 用「零件名-实体名」）。
        /// <paramref name="materialPropertyNameOverride"/> 非空时「材质」列链接到该属性名（多实体各 sheet 用「{实体名}材料」）。
        /// </summary>
        public static void ApplyToDrawing(
            ModelDoc2 drawingDoc,
            string? partNameOverride = null,
            string? materialPropertyNameOverride = null)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            if (drawingDoc is not DrawingDoc drawing)
            {
                return;
            }

            ActivateDrawingSheetSpace(drawing, drawingDoc);
            RemoveManagedPartInfoTables(drawingDoc, drawing);

            TableAnnotation? table = InsertPartInfoTable(drawing);
            if (table == null)
            {
                Console.WriteLine("[part_info_table] InsertTableAnnotation2 失败。");
                return;
            }

            PopulatePartInfoTable(table, partNameOverride, materialPropertyNameOverride);
            drawingDoc.EditRebuild3();
            string nameNote = string.IsNullOrWhiteSpace(partNameOverride)
                ? "链接 $PRP"
                : $"名称={partNameOverride.Trim()}";
            string matNote = string.IsNullOrWhiteSpace(materialPropertyNameOverride)
                ? ""
                : $"，材质链接=$PRP:\"{materialPropertyNameOverride.Trim()}\"";
            Console.WriteLine($"[part_info_table] 已生成右下角零件信息表（所属/材质/名称/数量，{nameNote}{matNote}）。");
        }

        static TableAnnotation? InsertPartInfoTable(DrawingDoc drawing)
        {
            try
            {
                object? tableObj = drawing.InsertTableAnnotation2(
                    false,
                    AnchorXM,
                    AnchorYM,
                    (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight,
                    string.Empty,
                    Rows.Length,
                    2);
                return tableObj as TableAnnotation;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[part_info_table] 插入表格异常：{ex.Message}");
                return null;
            }
        }

        static void PopulatePartInfoTable(
            TableAnnotation table,
            string? partNameOverride = null,
            string? materialPropertyNameOverride = null)
        {
            for (int row = 0; row < Rows.Length; row++)
            {
                (string label, string propertyName) = Rows[row];
                table.set_Text(row, 0, label);
                if (string.Equals(propertyName, PartCustomProperties.PartNamePropertyName, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(partNameOverride))
                {
                    table.set_Text(row, 1, partNameOverride.Trim());
                }
                else if (string.Equals(propertyName, PartCustomProperties.MaterialPropertyName, StringComparison.Ordinal)
                         && !string.IsNullOrWhiteSpace(materialPropertyNameOverride))
                {
                    table.set_Text(row, 1, $"$PRP:\"{materialPropertyNameOverride.Trim()}\"");
                }
                else
                {
                    table.set_Text(row, 1, $"$PRP:\"{propertyName}\"");
                }
            }

            try
            {
                // 标签列略窄，数值列占满 titleBlock 宽约 132mm
                table.SetColumnWidth(0, 0.028, (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
                table.SetColumnWidth(1, 0.104, (int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
            }
            catch
            {
                // 列宽非关键，忽略
            }
        }

        static void RemoveManagedPartInfoTables(ModelDoc2 drawingDoc, DrawingDoc drawing)
        {
            Sheet? sheet = drawing.GetCurrentSheet() as Sheet;
            if (sheet == null)
            {
                return;
            }

            object[]? views = sheet.GetViews() as object[];
            if (views == null)
            {
                return;
            }

            foreach (object viewObj in views)
            {
                if (viewObj is not View view)
                {
                    continue;
                }

                object[]? annotations = view.GetAnnotations() as object[];
                if (annotations == null)
                {
                    continue;
                }

                foreach (object annObj in annotations)
                {
                    if (annObj is not Annotation annotation)
                    {
                        continue;
                    }

                    if (annotation.GetType() != (int)swAnnotationType_e.swTableAnnotation)
                    {
                        continue;
                    }

                    if (annotation.GetSpecificAnnotation() is not TableAnnotation table)
                    {
                        continue;
                    }

                    if (!IsManagedPartInfoTable(table))
                    {
                        continue;
                    }

                    try
                    {
                        annotation.Select2(false, 0);
                        drawingDoc.Extension.DeleteSelection2(
                            (int)swDeleteSelectionOptions_e.swDelete_Absorbed);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[part_info_table] 删除旧表失败：{ex.Message}");
                    }
                }
            }

            drawingDoc.ClearSelection2(true);
        }

        static bool IsManagedPartInfoTable(TableAnnotation table)
        {
            try
            {
                string label = table.get_Text(0, 0)?.Trim() ?? string.Empty;
                return string.Equals(label, ManagedLabelCell, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        static void ActivateDrawingSheetSpace(DrawingDoc drawing, ModelDoc2 drawingDoc)
        {
            drawing.ActivateSheet(string.Empty);
            try
            {
                drawing.ActivateView(string.Empty);
            }
            catch
            {
                // ignored
            }

            drawingDoc.ClearSelection2(true);
        }
    }
}
