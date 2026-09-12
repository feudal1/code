using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// newdrw / asmnewdrw 工程图右下角信息表。
    /// 全部列链接工程图文档自定义属性 $PRP（出图属性一律写在工程图，不写零件）；
    /// 多实体「材质」列由调用方传入实体专属「板厚_实体名」工程图属性，确保每个 sheet 读取自己的板厚。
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
        /// 在工程图 sheet 右下角插入/替换零件信息表（须在材质等属性写入工程图自定义属性之后调用）。
        /// <paramref name="partNameOverride"/> 非空时「名称」列写固定文本（多实体各 sheet 用「零件名-实体名」）。
        /// <paramref name="materialPropertyNameOverride"/> 非空时「材质」列链接 $PRP 到该实体专属工程图属性名（默认「材料」）。
        /// <paramref name="mirrorNote"/> 非空时在表上方插入独立大字文本注释（不进表）。
        /// </summary>
        public static void ApplyToDrawing(
            ModelDoc2 drawingDoc,
            string? partNameOverride = null,
            string? materialPropertyNameOverride = null,
            string? mirrorNote = null)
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

            // 多实体 sheet 可写死「零件-实体」名；否则名称列 $PRP:"名称"（文档属性）
            PopulateInfoTable(table, PartRows, partNameOverride, materialPropertyNameOverride);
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
            string matPropName = string.IsNullOrWhiteSpace(materialPropertyNameOverride)
                ? PartCustomProperties.MaterialPropertyName
                : materialPropertyNameOverride.Trim();
            Console.WriteLine($"[part_info_table] 已生成右下角零件信息表（所属/材质/名称/数量，{nameNote}，材质链接=$PRP:\"{matPropName}\"{mirrorLog}）。");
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
                materialPropertyNameOverride: null);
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
            string? materialPropertyNameOverride)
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
                else if (string.Equals(propertyName, PartCustomProperties.MaterialPropertyName, StringComparison.Ordinal))
                {
                    // 材质列：链接工程图文档自定义属性（$PRP），属性由 newdrw 写入工程图，不再依赖零件
                    string matPropName = string.IsNullOrWhiteSpace(materialPropertyNameOverride)
                        ? propertyName
                        : materialPropertyNameOverride.Trim();
                    table.set_Text(i, 1, $"$PRP:\"{matPropName}\"");
                }
                else
                {
                    // 其余列：文档自定义属性链接（$PRP）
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
            foreach (View view in GetSheetAnnotationViews(drawingDoc, drawing))
            {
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

        /// <summary>
        /// 当前 sheet 保留第一张受管信息表，删除其余历史重跑遗留的重复表；返回删除数量。
        /// 供 newdrw 已有工程图分支在「表已存在、跳过重建」时顺手去重。
        /// </summary>
        public static int PruneDuplicateManagedTables(ModelDoc2 drawingDoc)
        {
            if (drawingDoc is not DrawingDoc drawing)
            {
                return 0;
            }

            int removed = 0;
            bool kept = false;
            foreach (View view in GetSheetAnnotationViews(drawingDoc, drawing))
            {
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

                    if (!kept)
                    {
                        kept = true;
                        continue;
                    }

                    try
                    {
                        annotation.Select2(false, 0);
                        drawingDoc.Extension.DeleteSelection2(
                            (int)swDeleteSelectionOptions_e.swDelete_Absorbed);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[part_info_table] 删除重复旧表失败：{ex.Message}");
                    }
                }
            }

            if (removed > 0)
            {
                drawingDoc.ClearSelection2(true);
            }

            return removed;
        }

        /// <summary>当前活动 sheet 是否已有受管零件信息表（newdrw 重跑已有工程图时据此跳过重建，避免重复插表）。</summary>
        public static bool CurrentSheetHasManagedTable(ModelDoc2 drawingDoc)
        {
            if (drawingDoc is not DrawingDoc drawing)
            {
                return false;
            }

            foreach (View view in GetSheetAnnotationViews(drawingDoc, drawing))
            {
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

                    if (IsManagedPartInfoTable(table))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 就地把当前 sheet 上受管信息表「材质」列的旧 $PRPSHEET 链接（读零件属性）改写为 $PRP（读工程图文档属性）。
        /// newdrw 已不再向零件写材质属性，重跑已有工程图跳过重建时必须改写，否则旧表停留在零件旧值。
        /// </summary>
        public static void RewriteManagedTableMaterialLinkToDrawing(
            ModelDoc2 drawingDoc,
            string? materialPropertyNameOverride = null)
        {
            if (drawingDoc is not DrawingDoc drawing)
            {
                return;
            }

            string matPropName = string.IsNullOrWhiteSpace(materialPropertyNameOverride)
                ? PartCustomProperties.MaterialPropertyName
                : materialPropertyNameOverride.Trim();
            string linkText = $"$PRP:\"{matPropName}\"";
            bool changed = false;
            foreach (View view in GetSheetAnnotationViews(drawingDoc, drawing))
            {
                object[]? annotations = view.GetAnnotations() as object[];
                if (annotations == null)
                {
                    continue;
                }

                foreach (object annObj in annotations)
                {
                    if (annObj is not Annotation annotation
                        || annotation.GetType() != (int)swAnnotationType_e.swTableAnnotation
                        || annotation.GetSpecificAnnotation() is not TableAnnotation table
                        || !IsManagedPartInfoTable(table))
                    {
                        continue;
                    }

                    for (int r = 0; r < table.RowCount; r++)
                    {
                        string label = table.get_Text(r, 0)?.Trim() ?? string.Empty;
                        if (!string.Equals(label, "材质", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        string cell = table.get_Text(r, 1)?.Trim() ?? string.Empty;
                        if (string.Equals(cell, linkText, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        table.set_Text(r, 1, linkText);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                Console.WriteLine($"[part_info_table] 旧表材质列已改写为 $PRP:\"{matPropName}\"（属性迁至工程图文档）。");
            }
        }

        /// <summary>
        /// 当前 sheet 上可枚举到注释的视图：sheet 空间伪视图（GetFirstView）+ sheet.GetViews() 的普通绘图视图。
        /// 通用表格/注释挂在伪视图下，只扫 sheet.GetViews() 会漏掉，删除与探测必须两处都扫，否则重跑会重复插表。
        /// </summary>
        static List<View> GetSheetAnnotationViews(ModelDoc2 drawingDoc, DrawingDoc drawing)
        {
            var views = new List<View>();
            if (drawing.GetFirstView() as View is View sheetView)
            {
                views.Add(sheetView);
            }

            Sheet? sheet = drawing.GetCurrentSheet() as Sheet;
            if (sheet?.GetViews() as object[] is { Length: > 0 } sheetViewObjs)
            {
                foreach (object viewObj in sheetViewObjs)
                {
                    if (viewObj is View view)
                    {
                        views.Add(view);
                    }
                }
            }

            return views;
        }

        static void RemoveManagedPartInfoTables(ModelDoc2 drawingDoc, DrawingDoc drawing)
        {
            foreach (View view in GetSheetAnnotationViews(drawingDoc, drawing))
            {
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
