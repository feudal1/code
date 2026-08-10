using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// newdrw / asmnewdrw 工程图右下角信息表，链接工程图文档自定义属性（$PRP，非 $PRPSHEET）。
    /// 零件表：所属、材质、名称、数量；装配体表：所属、名称、数量。
    /// 镜像备注以独立文本注释放在表上方，不写入表格。
    /// </summary>
    public static class drawing_part_info_table
    {
        /// <summary>与 drw_view_layout.json titleBlock 保留区右下对齐（mm→m），底边距图框 5mm。</summary>
        private const double AnchorXM = 0.292;
        private const double AnchorYM = 0.005;
        private const string ManagedLabelCell = "所属";
        private const string MirrorNotePrefix = "镜像各";
        private const string MirrorNoteSuffix = "件";
        /// <summary>表上方独立注释锚点（米）：贴近 titleBlock 右缘。</summary>
        private const double MirrorNoteXM = 0.230;
        private const double MirrorNoteYM = 0.038;
        /// <summary>镜像备注字高 7mm（信息表/工艺注释约 3.5mm，刻意放大）。</summary>
        private const double MirrorNoteCharHeightM = 0.007;
        private const string MirrorNoteFontName = "宋体";
        /// <summary>零件信息表字高 3mm。</summary>
        private const double PartTableCharHeightM = 0.003;
        /// <summary>装配体信息表字高 3mm。</summary>
        private const double AssemblyTableCharHeightM = 0.003;
        private const string TableFontName = "宋体";

        private static readonly (string Label, string PropertyName)[] PartRows =
        {
            ("所属", PartCustomProperties.BelongingAssemblyPropertyName),
            ("材质", PartCustomProperties.MaterialPropertyName),
            ("名称", PartCustomProperties.PartNamePropertyName),
            ("数量", PartCustomProperties.QuantityPropertyName),
        };

        /// <summary>装配体工程图信息表：仅所属 / 名称 / 数量。</summary>
        private static readonly (string Label, string PropertyName)[] AssemblyRows =
        {
            ("所属", PartCustomProperties.BelongingAssemblyPropertyName),
            ("名称", PartCustomProperties.PartNamePropertyName),
            ("数量", PartCustomProperties.QuantityPropertyName),
        };

        /// <summary>
        /// 在工程图 sheet 右下角插入/替换零件信息表（须在属性同步到工程图之后调用）。
        /// <paramref name="partNameOverride"/> 非空时「名称」列写固定文本（多实体各 sheet 用「零件名-实体名」）。
        /// <paramref name="materialPropertyNameOverride"/> 非空时「材质」列链接到该属性名（多实体各 sheet 用「{实体名}材料」）。
        /// <paramref name="mirrorNote"/> 非空时在表上方插入独立大字文本注释（不进表）。
        /// </summary>
        public static void ApplyToDrawing(
            ModelDoc2 drawingDoc,
            string? partNameOverride = null,
            string? materialPropertyNameOverride = null,
            string? mirrorNote = null,
            string? materialValueOverride = null)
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
            RemoveManagedMirrorNotes(drawingDoc, drawing);

            TableAnnotation? table = InsertInfoTable(drawing, PartRows.Length);
            if (table == null)
            {
                Console.WriteLine("[part_info_table] InsertTableAnnotation2 失败。");
                return;
            }

            // 多实体 sheet 可写死「零件-实体」名；否则名称列 $PRP:"名称"（文档属性，非 $PRPSHEET）
            PopulateInfoTable(table, PartRows, partNameOverride, materialPropertyNameOverride, materialValueOverride);
            ApplyTableTextFormat(drawingDoc, table, PartTableCharHeightM);

            string mirrorLog = string.Empty;
            if (!string.IsNullOrWhiteSpace(mirrorNote))
            {
                InsertMirrorNote(drawingDoc, drawing, mirrorNote.Trim());
                mirrorLog = $"，镜像注释={mirrorNote.Trim()}";
            }

            drawingDoc.EditRebuild3();
            string nameNote = string.IsNullOrWhiteSpace(partNameOverride)
                ? "名称=$PRP"
                : $"名称={partNameOverride.Trim()}";
            string matNote = string.IsNullOrWhiteSpace(materialPropertyNameOverride)
                ? ""
                : $"，材质链接=$PRP:\"{materialPropertyNameOverride.Trim()}\"";
            Console.WriteLine($"[part_info_table] 已生成右下角零件信息表（所属/材质/名称/数量，{nameNote}{matNote}{mirrorLog}）。");
        }

        /// <summary>
        /// 装配体工程图右下角信息表：所属 / 名称 / 数量，全部 <c>$PRP</c> 链接工程图文档属性（不用 $PRPSHEET）。
        /// 须在所属、名称、数量已写入工程图自定义属性之后调用。
        /// </summary>
        public static void ApplyAssemblyInfoToDrawing(ModelDoc2 drawingDoc)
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

            TableAnnotation? table = InsertInfoTable(drawing, AssemblyRows.Length);
            if (table == null)
            {
                Console.WriteLine("[part_info_table] 装配体信息表 InsertTableAnnotation2 失败。");
                return;
            }

            PopulateInfoTable(
                table,
                AssemblyRows,
                partNameOverride: null,
                materialPropertyNameOverride: null,
                materialValueOverride: null);
            ApplyTableTextFormat(drawingDoc, table, AssemblyTableCharHeightM);
            drawingDoc.EditRebuild3();
            Console.WriteLine("[part_info_table] 已生成装配体信息表（所属/名称/数量，$PRP，字高 3mm）。");
        }

        static TableAnnotation? InsertInfoTable(DrawingDoc drawing, int rowCount)
        {
            try
            {
                object? tableObj = drawing.InsertTableAnnotation2(
                    false,
                    AnchorXM,
                    AnchorYM,
                    (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight,
                    string.Empty,
                    rowCount,
                    2);
                return tableObj as TableAnnotation;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[part_info_table] 插入表格异常：{ex.Message}");
                return null;
            }
        }

        static void PopulateInfoTable(
            TableAnnotation table,
            (string Label, string PropertyName)[] rows,
            string? partNameOverride,
            string? materialPropertyNameOverride,
            string? materialValueOverride)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                (string label, string propertyName) = rows[i];
                table.set_Text(i, 0, label);
                if (string.Equals(propertyName, PartCustomProperties.PartNamePropertyName, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(partNameOverride))
                {
                    table.set_Text(i, 1, partNameOverride.Trim());
                }
                else if (string.Equals(propertyName, PartCustomProperties.MaterialPropertyName, StringComparison.Ordinal)
                         && !string.IsNullOrWhiteSpace(materialValueOverride))
                {
                    table.set_Text(i, 1, materialValueOverride.Trim());
                }
                else if (string.Equals(propertyName, PartCustomProperties.MaterialPropertyName, StringComparison.Ordinal)
                         && !string.IsNullOrWhiteSpace(materialPropertyNameOverride))
                {
                    table.set_Text(i, 1, $"$PRP:\"{materialPropertyNameOverride.Trim()}\"");
                }
                else
                {
                    // 文档自定义属性链接（$PRP），不用图纸属性 $PRPSHEET
                    table.set_Text(i, 1, $"$PRP:\"{propertyName}\"");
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

        static void ApplyTableTextFormat(ModelDoc2 drawingDoc, TableAnnotation table, double charHeightM)
        {
            try
            {
                TextFormat? textFormat = drawingDoc.GetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat) as TextFormat;
                textFormat ??= table.GetTextFormat() as TextFormat;
                if (textFormat == null)
                {
                    return;
                }

                int targetPts = (int)Math.Round(charHeightM * 1000.0 / 25.4 * 72.0);
                textFormat.CharHeight = charHeightM;
                textFormat.CharHeightInPts = targetPts;
                textFormat.TypeFaceName = TableFontName;

                try
                {
                    table.SetTextFormat(false, textFormat);
                }
                catch
                {
                    // ignored
                }

                int rowCount = table.RowCount;
                int colCount = table.ColumnCount;
                for (int r = 0; r < rowCount; r++)
                {
                    for (int c = 0; c < colCount; c++)
                    {
                        try
                        {
                            table.SetCellTextFormat(r, c, false, textFormat);
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[part_info_table] 设置表格字高失败：{ex.Message}");
            }
        }

        static void InsertMirrorNote(ModelDoc2 drawingDoc, DrawingDoc drawing, string text)
        {
            ActivateDrawingSheetSpace(drawing, drawingDoc);

            object? noteObj = drawingDoc.InsertNote(text);
            if (noteObj is not Note note)
            {
                Console.WriteLine($"[part_info_table] InsertNote 失败：{text}");
                return;
            }

            if (note.GetAnnotation() is not Annotation annotation)
            {
                return;
            }

            try
            {
                annotation.SetLeader3(
                    (int)swLeaderStyle_e.swNO_LEADER,
                    0,
                    true,
                    false,
                    false,
                    false);
            }
            catch
            {
                // ignored
            }

            try
            {
                annotation.SetPosition(MirrorNoteXM, MirrorNoteYM, 0.0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[part_info_table] 镜像注释定位失败：{ex.Message}");
            }

            try
            {
                note.LockPosition = true;
            }
            catch
            {
                // ignored
            }

            ApplyMirrorNoteTextFormat(drawingDoc, note, annotation);
        }

        static void ApplyMirrorNoteTextFormat(ModelDoc2 drawingDoc, Note note, Annotation annotation)
        {
            try
            {
                TextFormat? textFormat = drawingDoc.GetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat) as TextFormat;
                textFormat ??= annotation.GetTextFormat(0) as TextFormat;
                if (textFormat == null)
                {
                    return;
                }

                int targetPts = (int)Math.Round(MirrorNoteCharHeightM * 1000.0 / 25.4 * 72.0);
                textFormat.CharHeight = MirrorNoteCharHeightM;
                textFormat.CharHeightInPts = targetPts;
                textFormat.TypeFaceName = MirrorNoteFontName;
                textFormat.Bold = true;

                try
                {
                    note.SetHeight(MirrorNoteCharHeightM);
                    note.SetHeightInPoints(targetPts);
                }
                catch
                {
                    // ignored
                }

                annotation.ISetTextFormat(0, true, null);
                annotation.SetTextFormat(-1, false, textFormat);
                annotation.SetTextFormat(0, false, textFormat);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[part_info_table] 镜像注释字体失败：{ex.Message}");
            }
        }

        static void RemoveManagedMirrorNotes(ModelDoc2 drawingDoc, DrawingDoc drawing)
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

                    if (annotation.GetType() != (int)swAnnotationType_e.swNote)
                    {
                        continue;
                    }

                    if (annotation.GetSpecificAnnotation() is not Note note)
                    {
                        continue;
                    }

                    string text = note.GetText()?.Trim() ?? string.Empty;
                    if (!IsManagedMirrorNote(text))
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
                        Console.WriteLine($"[part_info_table] 删除旧镜像注释失败：{ex.Message}");
                    }
                }
            }

            drawingDoc.ClearSelection2(true);
        }

        static bool IsManagedMirrorNote(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string t = text.Trim();
            // 「镜像各一件」「镜像各二件」等，以及误插多行时以前缀匹配清理
            return (t.StartsWith(MirrorNotePrefix, StringComparison.Ordinal)
                    && t.EndsWith(MirrorNoteSuffix, StringComparison.Ordinal))
                || t.StartsWith(MirrorNotePrefix, StringComparison.Ordinal);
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
                // 兼容旧表：镜像备注曾在首行，"所属"可能位于第 0 或第 1 行
                for (int r = 0; r < 2; r++)
                {
                    string label = table.get_Text(r, 0)?.Trim() ?? string.Empty;
                    if (string.Equals(label, ManagedLabelCell, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                return false;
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
