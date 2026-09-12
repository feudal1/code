using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 钣金面板/翻板件工程图：折弯尺寸标注线上不得出现「上」字（应使用「下」等）。
    /// </summary>
    public static class panel_bend_dim_check
    {
        /// <summary>英文 SW 默认工程图视图名前缀。</summary>
        const string DrawingViewNameEnglish = "Drawing View";

        /// <summary>中文 SW 默认工程图视图名。</summary>
        const string DrawingViewNameChinese = "工程图视图";

        const string PanelNameMarker = "面板";
        const string FlipPlateNameMarker = "翻板";
        const string ForbiddenCalloutChar = "上";

        /// <summary>
        /// 若引用零件为钣金且名称含「面板」或「翻板」，仅扫描名称含 Drawing View / 工程图视图的视图中的尺寸文字。
        /// </summary>
        public static bool TryGetPanelBendDimShangError(ModelDoc2 drawingModel, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return false;
            }

            if (!drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refPart)
                || refPart.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            if (!PartIsSheetMetal(refPart) || !PartNameContainsPanel(refPart))
            {
                return false;
            }

            string partDisplayName = GetPartDisplayName(refPart);
            var offenders = CollectDimensionsWithShangText(drawingModel);
            if (offenders.Count == 0)
            {
                return false;
            }

            string preview = string.Join("\n", offenders.Count <= 5
                ? offenders
                : offenders.GetRange(0, 5));
            if (offenders.Count > 5)
            {
                preview += $"\n… 另有 {offenders.Count - 5} 处";
            }

            errorMessage =
                $"零件「{partDisplayName}」为钣金面板/翻板件：Drawing View/工程图视图中折弯标注不得含「{ForbiddenCalloutChar}」字（共 {offenders.Count} 处）。\n"
                + "请检查工程图视图中的折弯注解（Note）或尺寸文字，将「上」改为「下」或删除后再继续。\n"
                + preview;
            return true;
        }

        /// <summary>
        /// 展开 DWG 导出成功后：若零件名称含「面板」或「翻板」，返回亮面提醒文案；否则为空。
        /// </summary>
        public static string TryGetPanelBrightFaceExportReminder(ModelDoc2 partModel)
        {
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return string.Empty;
            }

            if (!PartNameContainsPanel(partModel))
            {
                return string.Empty;
            }

            string partDisplayName = GetPartDisplayName(partModel);
            string marker = GetPanelLikeNameMarker(partModel);
            return $"零件「{partDisplayName}」名称含「{marker}」，请注意亮面。";
        }

        public static void ReportError(SldWorks swApp, string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(errorMessage))
            {
                return;
            }

            Console.WriteLine(errorMessage);
            try
            {
                BridgeAutomationContext.NotifyUser(swApp, errorMessage);
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// 面板/翻板钣金件：平板型式视图中折弯注释全部为「上」时，用 <see cref="View.FlipView"/> 翻转视图（仅 flat-pattern 有效）。
        /// </summary>
        /// <returns>成功翻转的视图数量。</returns>
        public static int TryFixPanelBendShangByFlippingViews(SldWorks swApp, ModelDoc2 drawingModel)
        {
            _ = swApp;
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return 0;
            }

            if (!drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refPart)
                || refPart.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                Console.WriteLine(
                    "[panel_bend_dim_check] 无法从工程图读取引用零件（未保存工程图也可，请检查视图是否已插入），跳过 FlipView");
                return 0;
            }

            if (!PartIsSheetMetal(refPart) || !PartNameContainsPanel(refPart))
            {
                return 0;
            }

            var drawingDoc = (DrawingDoc)drawingModel;
            var flatPatternViews = CollectFlatPatternDrawingViews(drawingModel);
            var viewsToFlip = CollectFlatPatternViewsToFlip(drawingModel);
            if (viewsToFlip.Count == 0)
            {
                Console.WriteLine(
                    $"[panel_bend_dim_check] 零件「{GetPartDisplayName(refPart)}」：平板型式视图 {flatPatternViews.Count} 个，"
                    + "无「折弯注释全为上」需翻转的视图，跳过 FlipView");
                return 0;
            }

            Console.WriteLine(
                $"[panel_bend_dim_check] 面板/翻板件平板型式折弯注释全为「{ForbiddenCalloutChar}」：准备 FlipView 翻转 {viewsToFlip.Count} 个视图");
            int flipped = 0;
            foreach ((string sheetName, View view) in viewsToFlip)
            {
                drawingDoc.ActivateSheet(sheetName);
                if (TryFlipFlatPatternDrawingView(drawingDoc, drawingModel, view))
                {
                    flipped++;
                    Console.WriteLine(
                        $"[panel_bend_dim_check] 已处理 FlipView {FormatViewTag(sheetName, view)}");
                }
            }

            if (flipped > 0)
            {
                drawingModel.EditRebuild3();
                foreach ((string sheetName, View view) in viewsToFlip)
                {
                    drawingDoc.ActivateSheet(sheetName);
                    int synced = TrySyncBendCalloutShangToXiaInView(view);
                    if (synced > 0)
                    {
                        Console.WriteLine(
                            $"[panel_bend_dim_check] 翻转后同步折弯注释「上」→「下」：{FormatViewTag(sheetName, view)} {synced} 处");
                    }
                }

                drawingModel.EditRebuild3();
            }

            return flipped;
        }

        /// <summary>FlipView 后 SW 未必刷新已存在的折弯 Note 文字，将折弯注释中的「上」改为「下」。</summary>
        static int TrySyncBendCalloutShangToXiaInView(View view)
        {
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null)
            {
                return 0;
            }

            int synced = 0;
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

                if (!TryIsBendCalloutNote(note))
                {
                    continue;
                }

                string noteText = note.GetText() ?? string.Empty;
                if (!TextContainsForbiddenChar(noteText))
                {
                    continue;
                }

                string updated = ReplaceBendDirectionShangWithXia(noteText);
                if (updated.Equals(noteText, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    if (note.SetText(updated))
                    {
                        synced++;
                        Console.WriteLine(
                            $"[panel_bend_dim_check]   折弯注释：「{FormatLogText(noteText)}」→「{FormatLogText(updated)}」");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[panel_bend_dim_check] 折弯注释 SetText 失败：{ex.Message}");
                }
            }

            return synced;
        }

        static string ReplaceBendDirectionShangWithXia(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }

            int idx = text.IndexOf(ForbiddenCalloutChar, StringComparison.Ordinal);
            if (idx < 0)
            {
                return text;
            }

            return text.Substring(0, idx) + "下" + text.Substring(idx + ForbiddenCalloutChar.Length);
        }

        /// <summary>
        /// 钣金零件工程图：名称含 Drawing View / 工程图视图，且为平板型式视图（<see cref="View.IsFlatPatternView"/> 为 true）。
        /// </summary>
        public static bool TryGetSheetMetalViewCountMismatchError(ModelDoc2 drawingModel, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return false;
            }

            if (!drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refPart)
                || refPart.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            if (!PartIsSheetMetal(refPart))
            {
                return false;
            }

            LogSheetMetalViewCountInventory(drawingModel, refPart);

            int flatPatternViewCount = CountFlatPatternDrawingViews(drawingModel);
            int expectedFlatPatternCount = CountSheetMetalFlatPatternBodies(refPart);
            if (flatPatternViewCount == expectedFlatPatternCount)
            {
                Console.WriteLine(
                    $"[drw_sheet_metal_view_count] 平板型式 Drawing View {flatPatternViewCount} = 实体 {expectedFlatPatternCount}（通过）");
                return false;
            }

            string partDisplayName = GetPartDisplayName(refPart);
            errorMessage =
                $"零件「{partDisplayName}」为钣金件：工程图平板型式视图（Drawing View/工程图视图，IsFlatPatternView）{flatPatternViewCount} 个，"
                + $"与零件可展开钣金实体 {expectedFlatPatternCount} 个不一致。\n"
                + "请为每个钣金实体创建对应的平板型式工程图视图后再导出 DWG。";
            Console.WriteLine(
                $"[drw_sheet_metal_view_count] 平板型式 Drawing View {flatPatternViewCount} ≠ 实体 {expectedFlatPatternCount}");
            return true;
        }

        static int CountFlatPatternDrawingViews(ModelDoc2 drawingModel)
        {
            return CollectFlatPatternDrawingViews(drawingModel).Count;
        }

        static List<(string SheetName, View View)> CollectFlatPatternDrawingViews(ModelDoc2 drawingModel)
        {
            var sheetMetalViews = new List<(string SheetName, View View)>();
            foreach ((string sheetName, View view) in EnumerateDrawingSheetViews(drawingModel))
            {
                if (!HasDrawingViewName(view) || !IsCountedFlatPatternDrawingView(view))
                {
                    continue;
                }

                if (drw_view_layout.IsViewOutsideSheetRight(view))
                {
                    Console.WriteLine(
                        $"[panel_bend_dim_check] 跳过图纸外下料展开视图「{sheetName}/{view.Name}」（不计入平板型式统计/翻转）");
                    continue;
                }

                sheetMetalViews.Add((sheetName, view));
            }

            return sheetMetalViews;
        }

        static void LogSheetMetalViewCountInventory(ModelDoc2 drawingModel, ModelDoc2 refPart)
        {
            Console.WriteLine("[drw_sheet_metal_view_count] ── 工程图视图清单（Drawing View / 工程图视图）──");
            int drawingViewIndex = 0;
            foreach ((string sheetName, View view) in EnumerateDrawingSheetViews(drawingModel))
            {
                if (!HasDrawingViewName(view))
                {
                    continue;
                }

                drawingViewIndex++;
                bool isFlatPattern = TryIsFlatPatternDrawingView(view);
                bool counted = IsCountedFlatPatternDrawingView(view);
                Console.WriteLine(
                    $"[drw_sheet_metal_view_count]   #{drawingViewIndex} {FormatViewTag(sheetName, view)}"
                    + $"  方向={FormatViewOrientation(view)}"
                    + $"  IsFlatPatternView={isFlatPattern}"
                    + $"  纳入平板型式统计={(counted ? "是" : "否")}");
            }

            if (drawingViewIndex == 0)
            {
                Console.WriteLine("[drw_sheet_metal_view_count]   （未找到名称含 Drawing View / 工程图视图的视图）");
            }

            var countedViews = CollectFlatPatternDrawingViews(drawingModel);
            if (countedViews.Count == 0)
            {
                Console.WriteLine("[drw_sheet_metal_view_count] 纳入平板型式统计的视图：（无）");
            }
            else
            {
                Console.WriteLine(
                    $"[drw_sheet_metal_view_count] 纳入平板型式统计的视图共 {countedViews.Count} 个："
                    + string.Join("、", countedViews.ConvertAll(v => FormatViewTag(v.SheetName, v.View))));
            }

            LogSheetMetalBodyInventory(refPart);
        }

        static void LogSheetMetalBodyInventory(ModelDoc2 partModel)
        {
            Console.WriteLine("[drw_sheet_metal_view_count] ── 零件可展开钣金实体 ──");
            if (partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                Console.WriteLine("[drw_sheet_metal_view_count]   （引用模型非零件）");
                return;
            }

            var partDoc = (PartDoc)partModel;
            object[]? bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null || bodies.Length == 0)
            {
                Console.WriteLine("[drw_sheet_metal_view_count]   （无 solid body）");
                return;
            }

            int qualifiedIndex = 0;
            for (int bi = 0; bi < bodies.Length; bi++)
            {
                if (bodies[bi] is not Body2 body)
                {
                    continue;
                }

                string bodyName = body.Name?.Trim() ?? $"Body{bi}";
                object[]? features = body.GetFeatures() as object[];
                Feature? lastFeature = features != null && features.Length > 0
                    ? features[features.Length - 1] as Feature
                    : null;
                string lastType = lastFeature?.GetTypeName2() ?? "?";
                bool hasSheetMetal = BodyFeatureTreeHasSheetMetal(features);
                bool qualified = hasSheetMetal
                                 && string.Equals(lastType, "FlatPattern", StringComparison.OrdinalIgnoreCase);
                if (qualified)
                {
                    qualifiedIndex++;
                }

                Console.WriteLine(
                    $"[drw_sheet_metal_view_count]   body[{bi}] 「{bodyName}」末特征={lastType}"
                    + $"  含SheetMetal={hasSheetMetal}"
                    + $"  纳入实体统计={(qualified ? "是" : "否")}");
            }

            Console.WriteLine(
                $"[drw_sheet_metal_view_count] 纳入实体统计共 {CountSheetMetalFlatPatternBodies(partModel)} 个");
        }

        static bool BodyFeatureTreeHasSheetMetal(object[]? features)
        {
            if (features == null)
            {
                return false;
            }

            foreach (object featureObj in features)
            {
                if (featureObj is Feature feature
                    && string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        static string FormatViewTag(string sheetName, View view)
        {
            string viewName = view.Name?.Trim() ?? "?";
            string name2 = view.GetName2()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(name2) || name2.Equals(viewName, StringComparison.Ordinal))
            {
                return $"「{sheetName}/{viewName}」";
            }

            return $"「{sheetName}/{viewName}」GetName2=「{name2}」";
        }

        static string FormatViewOrientation(View view)
        {
            try
            {
                return view.GetOrientationName()?.Trim() ?? "?";
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>与 <c>exportdwg2_body</c> 一致：含 SheetMetal 且末特征为 FlatPattern 的实体数。</summary>
        static int CountSheetMetalFlatPatternBodies(ModelDoc2 partModel)
        {
            if (partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return 0;
            }

            var partDoc = (PartDoc)partModel;
            object[]? bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            int count = 0;
            if (bodies != null)
            {
                foreach (object bodyObj in bodies)
                {
                    if (bodyObj is not Body2 body)
                    {
                        continue;
                    }

                    object[]? features = body.GetFeatures() as object[];
                    if (features == null || features.Length == 0)
                    {
                        continue;
                    }

                    if (features[features.Length - 1] is not Feature lastFeature
                        || !string.Equals(lastFeature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bool hasSheetMetal = false;
                    foreach (object featureObj in features)
                    {
                        if (featureObj is Feature feature
                            && string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                        {
                            hasSheetMetal = true;
                            break;
                        }
                    }

                    if (hasSheetMetal)
                    {
                        count++;
                    }
                }
            }

            if (count > 0)
            {
                return count;
            }

            if (!PartIsSheetMetal(partModel))
            {
                return 0;
            }

            for (Feature? feature = (Feature?)partModel.FirstFeature();
                 feature != null;
                 feature = (Feature?)feature.GetNextFeature())
            {
                if (string.Equals(feature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }

            return count;
        }

        static bool PartNameContainsPanel(ModelDoc2 partModel)
        {
            return TryGetPanelLikeNameMarker(partModel, out _);
        }

        static bool TryGetPanelLikeNameMarker(ModelDoc2 partModel, out string marker)
        {
            marker = string.Empty;
            string name = GetPartDisplayName(partModel);
            if (name.IndexOf(PanelNameMarker, StringComparison.Ordinal) >= 0)
            {
                marker = PanelNameMarker;
                return true;
            }

            if (name.IndexOf(FlipPlateNameMarker, StringComparison.Ordinal) >= 0)
            {
                marker = FlipPlateNameMarker;
                return true;
            }

            return false;
        }

        static string GetPanelLikeNameMarker(ModelDoc2 partModel)
        {
            return TryGetPanelLikeNameMarker(partModel, out string marker) ? marker : PanelNameMarker;
        }

        static string GetPartDisplayName(ModelDoc2 partModel)
        {
            string path = partModel.GetPathName()?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(path))
            {
                return Path.GetFileNameWithoutExtension(path);
            }

            return partModel.GetTitle()?.Trim() ?? string.Empty;
        }

        static bool PartIsSheetMetal(ModelDoc2 partModel)
        {
            if (partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            for (Feature? feature = (Feature?)partModel.FirstFeature();
                 feature != null;
                 feature = (Feature?)feature.GetNextFeature())
            {
                if (string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            var partDoc = (PartDoc)partModel;
            object[]? bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null)
            {
                return false;
            }

            foreach (object bodyObj in bodies)
            {
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                object[]? features = body.GetFeatures() as object[];
                if (features == null)
                {
                    continue;
                }

                foreach (object featureObj in features)
                {
                    if (featureObj is Feature bodyFeature
                        && string.Equals(bodyFeature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static List<(string SheetName, View View)> CollectFlatPatternViewsToFlip(ModelDoc2 drawingModel)
        {
            var viewsToFlip = new List<(string SheetName, View View)>();
            foreach ((string sheetName, View view) in CollectFlatPatternDrawingViews(drawingModel))
            {
                if (FlatPatternViewShouldFlipForAllShangBendNotes(view))
                {
                    viewsToFlip.Add((sheetName, view));
                }
            }

            return viewsToFlip;
        }

        /// <summary>折弯注释（<see cref="Note.IsBendLineNote"/>）全部含「上」且不含「下」时返回 true。</summary>
        static bool FlatPatternViewShouldFlipForAllShangBendNotes(View view)
        {
            List<string> bendNoteTexts = CollectBendLineNoteTexts(view);
            if (bendNoteTexts.Count > 0)
            {
                foreach (string text in bendNoteTexts)
                {
                    if (!TextContainsForbiddenChar(text))
                    {
                        return false;
                    }

                    if (text.IndexOf("下", StringComparison.Ordinal) >= 0)
                    {
                        return false;
                    }
                }

                Console.WriteLine(
                    $"[panel_bend_dim_check] 平板型式「{view.Name}」折弯注释 {bendNoteTexts.Count} 条均为「{ForbiddenCalloutChar}」");
                return true;
            }

            if (!ViewHasShangText(view))
            {
                return false;
            }

            Console.WriteLine(
                $"[panel_bend_dim_check] 平板型式「{view.Name}」无 IsBendLineNote，回退为标注含「{ForbiddenCalloutChar}」");
            return true;
        }

        static List<string> CollectBendLineNoteTexts(View view)
        {
            var texts = new List<string>();
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null)
            {
                return texts;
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

                if (!TryIsBendCalloutNote(note))
                {
                    continue;
                }

                texts.Add(note.GetText() ?? string.Empty);
            }

            return texts;
        }

        /// <summary>与 <see cref="selected_view_note_text_size"/> 一致：IsBendLineNote 或文本含上/下。</summary>
        static bool TryIsBendCalloutNote(Note note)
        {
            try
            {
                if (note.IsBendLineNote)
                {
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            string text = note.GetText() ?? string.Empty;
            return text.IndexOf(ForbiddenCalloutChar, StringComparison.Ordinal) >= 0
                   || text.IndexOf("下", StringComparison.Ordinal) >= 0;
        }

        static bool ViewHasShangText(View view)
        {
            var offenders = new List<string>();
            CollectOffendersInView(string.Empty, view, offenders);
            return offenders.Count > 0;
        }

        static bool TryFlipFlatPatternDrawingView(DrawingDoc drawingDoc, ModelDoc2 drawingModel, View view)
        {
            if (!TryIsFlatPatternDrawingView(view))
            {
                Console.WriteLine($"[panel_bend_dim_check] 跳过非平板型式视图「{view.Name}」，FlipView 仅对 flat-pattern 有效");
                return false;
            }

            try
            {
                drawingDoc.ActivateView(view.Name);
                drawingModel.ClearSelection2(true);
                bool selected = drawingModel.Extension.SelectByID2(
                    view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);

                bool wasFlipped;
                try
                {
                    wasFlipped = view.FlipView;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[panel_bend_dim_check] 读取 FlipView 失败：{ex.Message}");
                    return false;
                }

                if (!wasFlipped)
                {
                    view.FlipView = true;

                    bool nowFlipped;
                    try
                    {
                        nowFlipped = view.FlipView;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[panel_bend_dim_check] 写入后读取 FlipView 失败：{ex.Message}");
                        return false;
                    }

                    if (!nowFlipped)
                    {
                        Console.WriteLine(
                            $"[panel_bend_dim_check] FlipView 未生效（期望 True，实际 {nowFlipped}，已选视图={selected}）");
                        return false;
                    }

                    Console.WriteLine($"[panel_bend_dim_check] 平板型式 FlipView：{wasFlipped} -> {nowFlipped}");
                }
                else
                {
                    Console.WriteLine($"[panel_bend_dim_check] 平板型式 FlipView 已为 True，跳过再次翻转");
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[panel_bend_dim_check] 翻转视图「{view.Name}」失败：{ex.Message}");
                return false;
            }
        }

        static List<string> CollectDimensionsWithShangText(ModelDoc2 drawingModel)
        {
            var offenders = new List<string>();
            var flatPatternViews = CollectPanelBendTextCheckViews(drawingModel);

            if (flatPatternViews.Count == 0)
            {
                Console.WriteLine("[panel_bend_dim_check] 未找到含折弯注释的 Drawing View/工程图视图，跳过面板折弯文字检查");
                return offenders;
            }

            Console.WriteLine(
                $"[panel_bend_dim_check] 找到 {flatPatternViews.Count} 个含折弯注释的 Drawing View/工程图视图，开始检查文字");
            foreach ((string sheetName, View view) in flatPatternViews)
            {
                LogFlatPatternViewAllTexts(sheetName, view);
                CollectOffendersInView(sheetName, view, offenders);
            }

            return offenders;
        }

        static List<(string SheetName, View View)> CollectPanelBendTextCheckViews(ModelDoc2 drawingModel)
        {
            var views = new List<(string SheetName, View View)>();
            foreach ((string sheetName, View view) in EnumerateDrawingSheetViews(drawingModel))
            {
                if (!HasDrawingViewName(view) || !HasCheckableAnnotations(view))
                {
                    continue;
                }

                views.Add((sheetName, view));
            }

            return views;
        }

        static IEnumerable<(string SheetName, View View)> EnumerateDrawingSheetViews(ModelDoc2 drawingModel)
        {
            var drawingDoc = (DrawingDoc)drawingModel;
            object[]? sheets = drawingDoc.GetSheetNames() as object[];
            if (sheets == null)
            {
                yield break;
            }

            foreach (object sheetObj in sheets)
            {
                string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(sheetName))
                {
                    continue;
                }

                drawingDoc.ActivateSheet(sheetName);
                Sheet? sheet = drawingDoc.IGetCurrentSheet() as Sheet;
                if (sheet == null)
                {
                    continue;
                }

                object[]? views = sheet.GetViews() as object[];
                if (views == null)
                {
                    continue;
                }

                for (int viewIndex = 0; viewIndex < views.Length; viewIndex++)
                {
                    if (views[viewIndex] is View view && viewIndex != 0)
                    {
                        yield return (sheetName, view);
                    }
                }
            }
        }

        /// <summary>
        /// 纳入与可展开实体比对的平板型式视图：SW 默认 Drawing View 名，且 <see cref="View.IsFlatPatternView"/> 为 true。
        /// </summary>
        static bool IsCountedFlatPatternDrawingView(View view)
        {
            return TryIsFlatPatternDrawingView(view);
        }

        /// <summary>平板型式 / Flat pattern 视图（<see cref="View.IsFlatPatternView"/> 或方向名）。</summary>
        static bool TryIsFlatPatternDrawingView(View view)
        {
            try
            {
                return view.IsFlatPatternView();
            }
            catch
            {
                // 旧版 Interop 无 IsFlatPatternView 时回退方向名
            }

            string orientation = view.GetOrientationName()?.Trim() ?? string.Empty;
            if (orientation.Equals("平板型式", StringComparison.Ordinal))
            {
                return true;
            }

            return orientation.Equals("Flat pattern", StringComparison.OrdinalIgnoreCase);
        }

        static bool HasCheckableAnnotations(View view)
        {
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null || annotations.Length == 0)
            {
                return false;
            }

            foreach (object annObj in annotations)
            {
                if (annObj is not Annotation annotation)
                {
                    continue;
                }

                int annType = annotation.GetType();
                if (annType == (int)swAnnotationType_e.swDisplayDimension
                    || annType == (int)swAnnotationType_e.swNote)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 名称含 <c>Drawing View</c> / <c>工程图视图</c>（SW 默认工程图视图命名）。
        /// </summary>
        static bool HasDrawingViewName(View view)
        {
            try
            {
                return NameMatchesDrawingViewToken(view.Name)
                       || NameMatchesDrawingViewToken(view.GetName2());
            }
            catch
            {
                return false;
            }
        }

        static bool NameMatchesDrawingViewToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (trimmed.IndexOf(DrawingViewNameChinese, StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            return trimmed.IndexOf(DrawingViewNameEnglish, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static void LogFlatPatternViewAllTexts(string sheetName, View view)
        {
            string viewName = view.Name?.Trim() ?? "?";
            string orientation = view.GetOrientationName()?.Trim() ?? "?";
            string viewTag = $"{sheetName}/{viewName}";
            Console.WriteLine($"[panel_bend_dim_check] ── 工程图视图「{viewTag}」方向={orientation} ──");

            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null || annotations.Length == 0)
            {
                Console.WriteLine("[panel_bend_dim_check]   （该视图 GetAnnotations 为空）");
                return;
            }

            int dimIndex = 0;
            int noteIndex = 0;
            foreach (object annObj in annotations)
            {
                if (annObj is not Annotation annotation)
                {
                    continue;
                }

                int annType = annotation.GetType();
                if (annType == (int)swAnnotationType_e.swDisplayDimension)
                {
                    if (annotation.GetSpecificAnnotation() is not DisplayDimension displayDim)
                    {
                        continue;
                    }

                    dimIndex++;
                    string measure = TryFormatDimensionValue(displayDim);
                    string dimName = TryFormatDimensionName(displayDim);
                    Console.WriteLine($"[panel_bend_dim_check]   尺寸 #{dimIndex} {dimName} {measure}");
                    LogDisplayDimensionAllTextParts(displayDim, "    ");
                    continue;
                }

                if (annType == (int)swAnnotationType_e.swNote)
                {
                    if (annotation.GetSpecificAnnotation() is not Note note)
                    {
                        continue;
                    }

                    noteIndex++;
                    string noteText = note.GetText() ?? string.Empty;
                    string shangMark = TextContainsForbiddenChar(noteText) ? " ★含「上」" : "";
                    Console.WriteLine(
                        $"[panel_bend_dim_check]   注解 Note #{noteIndex} 类型=swNote 文本=「{FormatLogText(noteText)}」{shangMark}");
                }
            }

            if (dimIndex == 0 && noteIndex == 0)
            {
                Console.WriteLine(
                    $"[panel_bend_dim_check]   （共 {annotations.Length} 个注解，无 DisplayDimension / Note）");
            }
            else
            {
                Console.WriteLine(
                    $"[panel_bend_dim_check]   小结：DisplayDimension {dimIndex} 个，Note {noteIndex} 个");
            }
        }

        static void LogDisplayDimensionAllTextParts(DisplayDimension displayDim, string indent)
        {
            foreach (swDimensionTextParts_e part in Enum.GetValues(typeof(swDimensionTextParts_e)))
            {
                string partName = part.ToString();
                string text;
                try
                {
                    text = displayDim.GetText((int)part) ?? string.Empty;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{indent}{partName} = <读取失败: {ex.Message}>");
                    continue;
                }

                string shangMark = text.IndexOf(ForbiddenCalloutChar, StringComparison.Ordinal) >= 0 ? " ★含「上」" : "";
                Console.WriteLine($"{indent}{partName} = 「{FormatLogText(text)}」{shangMark}");
            }
        }

        static string FormatLogText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "(空)";
            }

            return text.Replace("\r", "\\r").Replace("\n", "\\n").Trim();
        }

        static string TryFormatDimensionName(DisplayDimension displayDim)
        {
            try
            {
                if (displayDim.GetDimension() is Dimension dim)
                {
                    string name = dim.FullName?.Trim() ?? dim.Name?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(name))
                    {
                        return name;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return "(无名尺寸)";
        }

        static void CollectOffendersInView(string sheetName, View view, List<string> offenders)
        {
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null)
            {
                return;
            }

            string viewName = view.Name?.Trim() ?? "?";
            string viewTag = $"{sheetName}/{viewName}";
            foreach (object annObj in annotations)
            {
                if (annObj is not Annotation annotation)
                {
                    continue;
                }

                int annType = annotation.GetType();
                if (annType == (int)swAnnotationType_e.swDisplayDimension)
                {
                    if (annotation.GetSpecificAnnotation() is not DisplayDimension displayDim)
                    {
                        continue;
                    }

                    if (!TryFindShangInDisplayDimensionText(displayDim, out string matchedParts, out string matchedText))
                    {
                        continue;
                    }

                    string measure = TryFormatDimensionValue(displayDim);
                    offenders.Add($"  · 图纸「{viewTag}」尺寸 {measure}，命中 {matchedParts}：「{matchedText}」");
                    continue;
                }

                if (annType == (int)swAnnotationType_e.swNote)
                {
                    if (annotation.GetSpecificAnnotation() is not Note note)
                    {
                        continue;
                    }

                    string noteText = note.GetText() ?? string.Empty;
                    if (!TextContainsForbiddenChar(noteText))
                    {
                        continue;
                    }

                    offenders.Add($"  · 图纸「{viewTag}」折弯注解 Note（swNote）：「{noteText.Trim()}」");
                }
            }
        }

        static bool TextContainsForbiddenChar(string text)
        {
            return !string.IsNullOrWhiteSpace(text)
                   && text.IndexOf(ForbiddenCalloutChar, StringComparison.Ordinal) >= 0;
        }

        /// <summary>遍历 <see cref="swDimensionTextParts_e"/> 全部段（含 Definition / All）。</summary>
        static bool TryFindShangInDisplayDimensionText(
            DisplayDimension displayDim,
            out string matchedParts,
            out string matchedText)
        {
            matchedParts = string.Empty;
            matchedText = string.Empty;
            var hitLabels = new List<string>();
            var hitTexts = new List<string>();

            foreach (swDimensionTextParts_e part in Enum.GetValues(typeof(swDimensionTextParts_e)))
            {
                string text;
                try
                {
                    text = displayDim.GetText((int)part) ?? string.Empty;
                }
                catch
                {
                    continue;
                }

                TryRecordShangTextHit(part.ToString(), text, hitLabels, hitTexts);
            }

            if (hitLabels.Count == 0)
            {
                return false;
            }

            matchedParts = string.Join(", ", hitLabels);
            matchedText = string.Join(" | ", hitTexts);
            return true;
        }

        static void TryRecordShangTextHit(
            string label,
            string text,
            List<string> hitLabels,
            List<string> hitTexts)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (!TextContainsForbiddenChar(text))
            {
                return;
            }

            hitLabels.Add(label);
            hitTexts.Add(text.Trim());
        }

        static string TryFormatDimensionValue(DisplayDimension displayDim)
        {
            try
            {
                if (displayDim.GetDimension() is Dimension dim)
                {
                    return $"{dim.SystemValue * 1000:F2} mm";
                }
            }
            catch
            {
                // ignored
            }

            return "(未知尺寸)";
        }
    }
}
