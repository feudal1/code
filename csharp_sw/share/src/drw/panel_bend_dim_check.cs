using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 钣金面板件工程图：折弯尺寸标注线上不得出现「上」字（应使用「下」等）。
    /// </summary>
    public static class panel_bend_dim_check
    {
        /// <summary>英文 SW 视图方向/调色板名称（见 Flat pattern 视图）。</summary>
        const string FlatPatternOrientationEnglish = "Flat pattern";

        /// <summary>中文 SW 视图方向名称。</summary>
        const string FlatPatternOrientationChinese = "平板型式";

        const string PanelNameMarker = "面板";
        const string ForbiddenCalloutChar = "上";

        /// <summary>
        /// 若引用零件为钣金且名称含「面板」，仅扫描平板/Flat pattern 视图中的尺寸文字；无平板视图则不检查。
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
                $"零件「{partDisplayName}」为钣金面板件：平板/Flat pattern 视图中折弯标注不得含「{ForbiddenCalloutChar}」字（共 {offenders.Count} 处）。\n"
                + "请检查平板视图中的折弯注解（Note）或尺寸文字，将「上」改为「下」或删除后再继续。\n"
                + preview;
            return true;
        }

        /// <summary>
        /// 展开 DWG 导出成功后：若零件名称含「面板」，返回亮面提醒文案；否则为空。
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
            return $"零件「{partDisplayName}」名称含「{PanelNameMarker}」，请注意亮面。";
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
                swApp?.SendMsgToUser(errorMessage);
            }
            catch
            {
                // ignored
            }
        }

        static bool PartNameContainsPanel(ModelDoc2 partModel)
        {
            string name = GetPartDisplayName(partModel);
            return name.IndexOf(PanelNameMarker, StringComparison.Ordinal) >= 0;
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

        static List<string> CollectDimensionsWithShangText(ModelDoc2 drawingModel)
        {
            var offenders = new List<string>();
            var drawingDoc = (DrawingDoc)drawingModel;
            object[]? sheets = drawingDoc.GetSheetNames() as object[];
            if (sheets == null)
            {
                return offenders;
            }

            var flatPatternViews = new List<(string SheetName, View View)>();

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
                    if (views[viewIndex] is not View view)
                    {
                        continue;
                    }

                    // views[0] 为图纸格式
                    if (viewIndex == 0)
                    {
                        continue;
                    }

                    if (IsFlatPatternDrawingView(view))
                    {
                        flatPatternViews.Add((sheetName, view));
                    }
                }
            }

            if (flatPatternViews.Count == 0)
            {
                Console.WriteLine("[panel_bend_dim_check] 未找到平板/Flat pattern 视图，跳过面板折弯文字检查");
                return offenders;
            }

            Console.WriteLine($"[panel_bend_dim_check] 找到 {flatPatternViews.Count} 个平板/Flat pattern 视图，开始检查尺寸文字");
            foreach ((string sheetName, View view) in flatPatternViews)
            {
                LogFlatPatternViewAllTexts(sheetName, view);
                CollectOffendersInView(sheetName, view, offenders);
            }

            return offenders;
        }

        /// <summary>
        /// 识别工程图平板型式视图：中文「平板型式」/ 英文「Flat pattern」（调色板与 GetOrientationName 一致）。
        /// </summary>
        static bool IsFlatPatternDrawingView(View view)
        {
            try
            {
                if (IsFlatPatternOrientationRaw(view.GetOrientationName()))
                {
                    return true;
                }

                string orientationKey = NormalizeFlatViewToken(view.GetOrientationName());
                if (IsFlatPatternOrientationKey(orientationKey))
                {
                    return true;
                }

                if (IsFlatPatternOrientationRaw(view.Name) || IsFlatPatternViewNameKey(NormalizeFlatViewToken(view.Name)))
                {
                    return true;
                }

                if (IsFlatPatternOrientationRaw(view.GetName2()) || IsFlatPatternViewNameKey(NormalizeFlatViewToken(view.GetName2())))
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        static bool IsFlatPatternOrientationRaw(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (trimmed.Equals(FlatPatternOrientationChinese, StringComparison.Ordinal))
            {
                return true;
            }

            return trimmed.Equals(FlatPatternOrientationEnglish, StringComparison.OrdinalIgnoreCase);
        }

        static string NormalizeFlatViewToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            return raw.Trim()
                .Replace(" ", string.Empty)
                .Replace("-", string.Empty)
                .Replace("_", string.Empty)
                .ToLowerInvariant();
        }

        static bool IsFlatPatternOrientationKey(string orientationKey)
        {
            if (string.IsNullOrEmpty(orientationKey))
            {
                return false;
            }

            // 中文 SW：平板型式
            if (orientationKey.IndexOf(FlatPatternOrientationChinese, StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            // 英文 SW：Flat pattern（Normalize 后 flatpattern）
            return orientationKey.IndexOf("flatpattern", StringComparison.Ordinal) >= 0;
        }

        static bool IsFlatPatternViewNameKey(string viewNameKey)
        {
            if (string.IsNullOrEmpty(viewNameKey))
            {
                return false;
            }

            if (viewNameKey.IndexOf("平板", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            return viewNameKey.IndexOf("flatpattern", StringComparison.Ordinal) >= 0
                   || viewNameKey.IndexOf("flatview", StringComparison.Ordinal) >= 0
                   || viewNameKey.IndexOf("flatpat", StringComparison.Ordinal) >= 0;
        }

        static void LogFlatPatternViewAllTexts(string sheetName, View view)
        {
            string viewName = view.Name?.Trim() ?? "?";
            string orientation = view.GetOrientationName()?.Trim() ?? "?";
            string viewTag = $"{sheetName}/{viewName}";
            Console.WriteLine($"[panel_bend_dim_check] ── 平板视图「{viewTag}」方向={orientation} ──");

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
