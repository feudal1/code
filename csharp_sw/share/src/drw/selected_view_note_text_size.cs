using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public class selected_view_note_text_size
    {
        private const string BendNoteFontName = "宋体";
        /// <summary>基准字高 3.5 mm（米）。</summary>
        private const double BaseCharHeightM = 0.0035;
        /// <summary>字高额外系数（3.5mm × 图纸比例 × 此系数）。</summary>
        private const double HeightScaleCoeff = 3.0;

        public static void run(SldWorks swApp, ModelDoc2 swModel)
        {
            try
            {
                if (swModel == null)
                {
                    Console.WriteLine("错误：没有活动文档。");
                    return;
                }

                if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    Console.WriteLine("错误：当前文档不是工程图。");
                    return;
                }

                var selMgr = (SelectionMgr)swModel.SelectionManager;
                if (selMgr == null || selMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
                {
                    Console.WriteLine("请先选中一个视图。");
                    return;
                }

                var view = selMgr.GetSelectedObject6(1, -1) as View;
                if (view == null)
                {
                    Console.WriteLine("错误：无法获取选中视图。");
                    return;
                }

                runForView(swApp, swModel, view);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"处理选中视图折弯注释字号失败：{ex.Message}");
            }
        }

        /// <summary>对指定视图执行折弯注释字号设置（newdrw 等自动化出图调用）。</summary>
        public static void runForView(SldWorks swApp, ModelDoc2 swModel, View view)
        {
            try
            {
                if (swModel == null)
                {
                    Console.WriteLine("错误：没有活动文档。");
                    return;
                }

                if (view == null)
                {
                    Console.WriteLine("错误：视图为空。");
                    return;
                }

                object[]? annotations = view.GetAnnotations() as object[];
                if (annotations == null || annotations.Length == 0)
                {
                    Console.WriteLine($"视图[{view.Name}]没有注解。");
                    return;
                }

                double scaleRatio = TryGetViewScaleRatio(view);
                double charHeightMeters = ComputeBendNoteCharHeightMeters(scaleRatio);
                int charHeightPts = Math.Max(1, (int)Math.Round(charHeightMeters * 1000.0 / 25.4 * 72.0));

                ApplyBendLineDocumentTextFormat(swModel, BendNoteFontName, charHeightMeters, charHeightPts);

                Console.WriteLine(
                    $"开始处理视图[{view.Name}]折弯注释，注解总数：{annotations.Length}，"
                    + $"图纸比例倍数={scaleRatio:G4}，系数={HeightScaleCoeff:G4}，"
                    + $"目标字高：{charHeightMeters:F6}m ({charHeightMeters * 1000:F2}mm, {charHeightPts}pt，上限 {BaseCharHeightM * 1000:F1}mm)");
                int successCount = 0;
                int skipCount = 0;
                int failCount = 0;

                foreach (object item in annotations)
                {
                    Annotation? annotation = item as Annotation;
                    if (annotation == null)
                    {
                        skipCount++;
                        continue;
                    }

                    if (!IsBendCalloutAnnotation(annotation))
                    {
                        skipCount++;
                        continue;
                    }

                    try
                    {
                        TextFormat? textFormat = annotation.GetTextFormat(0) as TextFormat;
                        if (textFormat == null)
                        {
                            skipCount++;
                            continue;
                        }

                        string annotationName = annotation.GetName();
                        int annotationType = annotation.GetType();
                        string annotationTypeName = Enum.GetName(typeof(swAnnotationType_e), annotationType) ?? annotationType.ToString();
                        string annotationText = GetAnnotationText(annotation);

                        int oldPts = textFormat.CharHeightInPts;
                        double oldMeters = textFormat.CharHeight;
                        string oldFontName = textFormat.TypeFaceName;
                        textFormat.CharHeightInPts = charHeightPts;
                        textFormat.CharHeight = charHeightMeters;
                        textFormat.TypeFaceName = BendNoteFontName;

                        bool setOk = ApplyAnnotationTextFormat(
                            swModel, annotation, annotationType, textFormat, charHeightMeters, charHeightPts, out bool rewriteNoteOk);
                        bool useDocAfter = GetAnnotationUsesDocTextFormat(annotation, annotationType);
                        string actualHeight = TryFormatNoteActualHeight(annotation, annotationType);
                        bool isBendLineNote = annotationType == (int)swAnnotationType_e.swNote
                            && annotation.GetSpecificAnnotation() is Note n && n.IsBendLineNote;
                        string modeHint = useDocAfter && isBendLineNote
                            ? "（折弯线 Note 跟随钣金折弯注释文档格式）"
                            : string.Empty;
                        Console.WriteLine(
                            $"SetTextFormat结果[{annotationTypeName}]：useDoc->{useDocAfter} rewriteNote[{rewriteNoteOk}]{modeHint}，"
                            + $"字体：{oldFontName}->{BendNoteFontName}{actualHeight}");

                        Console.WriteLine(
                            $"折弯注释[{annotationName}] 类型[{annotationTypeName}] 文本[{annotationText}] 设置结果[{setOk}] "
                            + $"CharHeightInPts:{oldPts}->{charHeightPts} CharHeight:{oldMeters:F6}->{charHeightMeters:F6}");
                        if (setOk) successCount++;
                    }
                    catch (Exception ex)
                    {
                        failCount++;
                        Console.WriteLine($"设置折弯注释字高失败：{ex.Message}");
                    }
                }

                swModel.GraphicsRedraw2();
                swModel.EditRebuild3();
                Console.WriteLine($"视图折弯注释处理完成：成功 {successCount}，跳过 {skipCount}，失败 {failCount}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"处理视图折弯注释字号失败：{ex.Message}");
            }
        }

        /// <summary>3.5 mm × 图纸比例倍数 × 系数，上限 3.5 mm。</summary>
        static double ComputeBendNoteCharHeightMeters(double scaleRatio)
        {
            double scaled = BaseCharHeightM * scaleRatio * HeightScaleCoeff;
            return Math.Min(scaled, BaseCharHeightM);
        }

        /// <summary>
        /// 视图 ScaleDecimal：≤1 为小数比例（1:5→0.2），&gt;1 为比例分母（1:5→5）。
        /// </summary>
        static double TryGetViewScaleRatio(View view)
        {
            double scaleDecimal = view.ScaleDecimal;
            if (scaleDecimal > 1.0)
            {
                return 1.0 / scaleDecimal;
            }

            if (scaleDecimal > 0)
            {
                return scaleDecimal;
            }

            return 0.2; // 默认 1:5
        }

        static bool ApplyAnnotationTextFormat(
            ModelDoc2 swModel,
            Annotation annotation,
            int annotationType,
            TextFormat textFormat,
            double charHeightMeters,
            int charHeightPts,
            out bool rewriteNoteOk)
        {
            rewriteNoteOk = false;

            Note? note = null;
            bool isBendLineNote = false;
            if (annotationType == (int)swAnnotationType_e.swNote)
            {
                note = annotation.GetSpecificAnnotation() as Note;
                isBendLineNote = note != null && note.IsBendLineNote;
            }

            if (isBendLineNote && note != null)
            {
                return ApplyBendLineNoteTextFormat(swModel, note, annotation, textFormat, charHeightMeters, charHeightPts, out rewriteNoteOk);
            }

            annotation.ISetTextFormat(0, true, null);
            annotation.SetTextFormat(-1, true, null);

            if (note != null)
            {
                string noteText = note.GetText() ?? string.Empty;
                rewriteNoteOk = note.SetText(noteText);
            }

            bool setOk = annotation.ISetTextFormat(0, false, textFormat)
                         || annotation.SetTextFormat(-1, false, textFormat)
                         || annotation.SetTextFormat(0, false, textFormat);

            if (annotationType == (int)swAnnotationType_e.swDisplayDimension)
            {
                DisplayDimension? displayDimension = annotation.GetSpecificAnnotation() as DisplayDimension;
                displayDimension?.SetLineFontExtensionStyle(false, 0);
            }

            return setOk;
        }

        static bool ApplyBendLineNoteTextFormat(
            ModelDoc2 swModel,
            Note note,
            Annotation annotation,
            TextFormat textFormat,
            double charHeightMeters,
            int charHeightPts,
            out bool rewriteNoteOk)
        {
            rewriteNoteOk = false;
            bool heightOk = false;

            TryWakeBendLineNote(swModel, annotation, note);

            try
            {
                string noteText = note.GetText() ?? string.Empty;
                rewriteNoteOk = note.SetText(noteText);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"折弯线 Note SetText 失败：{ex.Message}");
            }

            try
            {
                note.SetHeightInPoints(charHeightPts);
                note.SetHeight(charHeightMeters);
                heightOk = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"折弯线 Note SetHeight 失败：{ex.Message}");
            }

            annotation.ISetTextFormat(0, true, null);
            annotation.SetTextFormat(-1, true, null);
            bool formatOk = false;
            try
            {
                formatOk = note.ISetTextFormat(-1, textFormat);
            }
            catch
            {
                try
                {
                    formatOk = note.SetTextFormat(-1, textFormat);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"折弯线 Note SetTextFormat 失败：{ex.Message}");
                }
            }

            formatOk = annotation.ISetTextFormat(-1, false, textFormat)
                       || annotation.SetTextFormat(-1, false, textFormat)
                       || annotation.SetTextFormat(0, false, textFormat)
                       || formatOk;

            return heightOk || formatOk || !GetAnnotationUsesDocTextFormat(annotation, (int)swAnnotationType_e.swNote);
        }

        static void TryWakeBendLineNote(ModelDoc2 swModel, Annotation annotation, Note note)
        {
            try
            {
                if (note.GetTextPoint() is double[] pt && pt.Length >= 3)
                {
                    const double eps = 0.000001;
                    note.SetTextPoint(pt[0] + eps, pt[1], pt[2]);
                    note.SetTextPoint(pt[0], pt[1], pt[2]);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"折弯线 Note 位置激活失败：{ex.Message}");
            }

            try
            {
                annotation.Select2(false, 0);
                swModel.ClearSelection2(true);
            }
            catch
            {
                // ignored
            }
        }

        static string TryFormatNoteActualHeight(Annotation annotation, int annotationType)
        {
            if (annotationType != (int)swAnnotationType_e.swNote)
            {
                return string.Empty;
            }

            if (annotation.GetSpecificAnnotation() is not Note note)
            {
                return string.Empty;
            }

            try
            {
                int pts = note.GetHeightInPoints();
                double m = note.GetHeight();
                return $"，实际字高={m * 1000:F2}mm({pts}pt)";
            }
            catch
            {
                return string.Empty;
            }
        }

        static bool GetAnnotationUsesDocTextFormat(Annotation annotation, int annotationType)
        {
            if (annotationType == (int)swAnnotationType_e.swNote)
            {
                Note? note = annotation.GetSpecificAnnotation() as Note;
                if (note != null)
                {
                    try
                    {
                        if (note.GetUseDocTextFormat())
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }

            return annotation.GetUseDocTextFormat(0) || annotation.GetUseDocTextFormat(-1);
        }

        static bool IsBendCalloutAnnotation(Annotation annotation)
        {
            int annType = annotation.GetType();
            if (annType == (int)swAnnotationType_e.swNote)
            {
                if (annotation.GetSpecificAnnotation() is not Note note)
                {
                    return false;
                }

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
                return text.IndexOf("上", StringComparison.Ordinal) >= 0
                       || text.IndexOf("下", StringComparison.Ordinal) >= 0;
            }

            if (annType == (int)swAnnotationType_e.swDisplayDimension)
            {
                if (annotation.GetSpecificAnnotation() is not DisplayDimension displayDim)
                {
                    return false;
                }

                string calloutAbove = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove) ?? string.Empty;
                string calloutBelow = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow) ?? string.Empty;
                return !string.IsNullOrWhiteSpace(calloutAbove) || !string.IsNullOrWhiteSpace(calloutBelow);
            }

            return false;
        }

        private static string GetAnnotationText(Annotation annotation)
        {
            try
            {
                if (annotation.GetType() == (int)swAnnotationType_e.swDisplayDimension)
                {
                    DisplayDimension? dd = annotation.GetSpecificAnnotation() as DisplayDimension;
                    if (dd == null) return "<displayDimension:null>";
                    string prefix = dd.GetText((int)swDimensionTextParts_e.swDimensionTextPrefix) ?? "";
                    string calloutAbove = dd.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove) ?? "";
                    string calloutBelow = dd.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow) ?? "";
                    string suffix = dd.GetText((int)swDimensionTextParts_e.swDimensionTextSuffix) ?? "";
                    return $"{prefix} {calloutAbove} {calloutBelow} {suffix}".Trim();
                }

                Note? note = annotation.GetSpecificAnnotation() as Note;
                if (note != null)
                {
                    return note.GetText() ?? "<note:empty>";
                }

                return "<暂不支持读取文本>";
            }
            catch (Exception ex)
            {
                return $"<读取失败:{ex.Message}>";
            }
        }

        private static void ApplyBendLineDocumentTextFormat(
            ModelDoc2 swModel,
            string fontName,
            double charHeightMeters,
            int charHeightPts)
        {
            int option = (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified;
            ApplyOneDocumentTextFormat(
                swModel,
                (int)swUserPreferenceTextFormat_e.swSheetMetalBendNotesTextFormat,
                option,
                fontName,
                charHeightMeters,
                charHeightPts,
                "钣金折弯注释");

            ApplyOneDocumentTextFormat(
                swModel,
                (int)swUserPreferenceTextFormat_e.swDetailingBendTextFormat,
                option,
                fontName,
                charHeightMeters,
                charHeightPts,
                "工程图折弯文字");
        }

        static void ApplyOneDocumentTextFormat(
            ModelDoc2 swModel,
            int userPref,
            int userPrefOption,
            string fontName,
            double charHeightMeters,
            int charHeightPts,
            string label)
        {
            try
            {
                TextFormat? fmt = swModel.Extension.GetUserPreferenceTextFormat(userPref, userPrefOption) as TextFormat;
                if (fmt == null)
                {
                    Console.WriteLine($"文档{label}格式：无法读取 TextFormat（pref={userPref}）");
                    return;
                }

                string oldFont = fmt.TypeFaceName ?? "?";
                double oldH = fmt.CharHeight;
                fmt.TypeFaceName = fontName;
                fmt.CharHeight = charHeightMeters;
                fmt.CharHeightInPts = charHeightPts;
                bool ok = swModel.Extension.SetUserPreferenceTextFormat(userPref, userPrefOption, fmt);
                Console.WriteLine(
                    $"文档{label}格式：{oldFont}/{oldH * 1000:F2}mm -> {fontName}/{charHeightMeters * 1000:F2}mm({charHeightPts}pt)，结果={ok}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"文档{label}格式设置失败（pref={userPref}）：{ex.Message}");
            }
        }
    }
}
