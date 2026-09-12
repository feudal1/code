using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// newdrw：平板型式视图折弯标注（上/下 + 角度）数量少于零件折弯数时弹窗提示，可能展开视图未完全展开。
    /// </summary>
    public static class flat_pattern_bend_count_check
    {
        /// <summary>对单个平板型式视图检查；不足时弹窗并返回 true。</summary>
        public static bool WarnIfFlatPatternViewBendAnnotationsShort(
            SldWorks swApp,
            ModelDoc2 partModel,
            View flatPatternView,
            string? scopeBodyName = null)
        {
            if (TryGetFlatPatternBendAnnotationShortageError(partModel, flatPatternView, out string message, scopeBodyName))
            {
                ReportWarning(swApp, message);
                return true;
            }

            return false;
        }

        /// <summary>对工程图内全部平板型式视图检查；任一不足时弹窗。</summary>
        public static void WarnIfDrawingFlatPatternBendAnnotationsShort(
            SldWorks swApp,
            ModelDoc2 partModel,
            ModelDoc2 drawingModel)
        {
            if (swApp == null || partModel == null || drawingModel == null)
            {
                return;
            }

            if (drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            int partBendCount = checkk_factor.CountSheetMetalBends(partModel);
            if (partBendCount == 0)
            {
                return;
            }

            foreach (View view in CollectFlatPatternDrawingViews(drawingModel))
            {
                int expectedBendCount = ResolveExpectedBendCount(partModel, view);
                if (expectedBendCount <= 0)
                {
                    continue;
                }

                if (TryGetFlatPatternBendAnnotationShortageError(
                        partModel, view, expectedBendCount, null, out string message))
                {
                    ReportWarning(swApp, message);
                }
            }
        }

        public static bool TryGetFlatPatternBendAnnotationShortageError(
            ModelDoc2 partModel,
            View flatPatternView,
            out string warningMessage,
            string? scopeBodyName = null)
        {
            warningMessage = string.Empty;
            int partBendCount = ResolveExpectedBendCount(partModel, flatPatternView, scopeBodyName);
            return TryGetFlatPatternBendAnnotationShortageError(
                partModel, flatPatternView, partBendCount, scopeBodyName, out warningMessage);
        }

        static int ResolveExpectedBendCount(
            ModelDoc2 partModel,
            View flatPatternView,
            string? scopeBodyName = null)
        {
            if (!string.IsNullOrWhiteSpace(scopeBodyName))
            {
                string bodyName = scopeBodyName.Trim();
                int bodyBendCount = checkk_factor.CountSheetMetalBendsForBody(partModel, bodyName);
                Console.WriteLine(
                    $"[flat_pattern_bend_count] 视图「{flatPatternView?.Name}」实体「{bodyName}」，"
                    + $"期望折弯数 {bodyBendCount}（非整件 {checkk_factor.CountSheetMetalBends(partModel)}）");
                return bodyBendCount;
            }

            if (TryGetSingleScopedBodyName(flatPatternView, out string bodyNameFromView))
            {
                int bodyBendCount = checkk_factor.CountSheetMetalBendsForBody(partModel, bodyNameFromView);
                Console.WriteLine(
                    $"[flat_pattern_bend_count] 视图「{flatPatternView.Name}」限定实体「{bodyNameFromView}」，"
                    + $"期望折弯数 {bodyBendCount}（非整件 {checkk_factor.CountSheetMetalBends(partModel)}）");
                return bodyBendCount;
            }

            if (flatPatternView != null
                && TryIsFlatPatternDrawingView(flatPatternView)
                && multi_body_sheet_metal_state.TryGetBodyNameForFlatPatternConfiguration(
                    partModel, flatPatternView.ReferencedConfiguration, out string bodyFromConfig))
            {
                int bodyBendCount = checkk_factor.CountSheetMetalBendsForBody(partModel, bodyFromConfig);
                Console.WriteLine(
                    $"[flat_pattern_bend_count] 视图「{flatPatternView.Name}」配置「{flatPatternView.ReferencedConfiguration}」"
                    + $"→ 实体「{bodyFromConfig}」，期望折弯数 {bodyBendCount}"
                    + $"（非整件 {checkk_factor.CountSheetMetalBends(partModel)}）");
                return bodyBendCount;
            }

            int solidBodyCount = multi_body_drawing_views.EnumSolidBodies(partModel).Count;
            if (solidBodyCount > 1)
            {
                Console.WriteLine(
                    $"[flat_pattern_bend_count] 视图「{flatPatternView?.Name}」多实体零件（{solidBodyCount} 个）"
                    + "且无法解析限定实体，跳过整件折弯数比较");
                return 0;
            }

            return checkk_factor.CountSheetMetalBends(partModel);
        }

        static bool TryGetSingleScopedBodyName(View view, out string bodyName)
        {
            bodyName = string.Empty;
            try
            {
                if (view.GetBodiesCount() != 1)
                {
                    return false;
                }

                if (view.Bodies is object[] arr && arr.Length == 1 && arr[0] is Body2 body)
                {
                    bodyName = body.Name?.Trim() ?? string.Empty;
                    return !string.IsNullOrWhiteSpace(bodyName);
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryGetFlatPatternBendAnnotationShortageError(
            ModelDoc2 partModel,
            View flatPatternView,
            int partBendCount,
            string? scopeBodyName,
            out string warningMessage)
        {
            warningMessage = string.Empty;
            if (partModel == null || flatPatternView == null || partBendCount <= 0)
            {
                return false;
            }

            if (!TryIsFlatPatternDrawingView(flatPatternView))
            {
                return false;
            }

            int viewBendCount = CountBendCalloutAnnotations(flatPatternView);
            string scopedBodyLabel = string.Empty;
            if (!string.IsNullOrWhiteSpace(scopeBodyName))
            {
                scopedBodyLabel = scopeBodyName.Trim();
            }
            else if (TryGetSingleScopedBodyName(flatPatternView, out string fromView))
            {
                scopedBodyLabel = fromView;
            }
            else if (multi_body_sheet_metal_state.TryGetBodyNameForFlatPatternConfiguration(
                         partModel, flatPatternView.ReferencedConfiguration, out string fromConfig))
            {
                scopedBodyLabel = fromConfig;
            }

            bool hasScopedBody = !string.IsNullOrWhiteSpace(scopedBodyLabel);
            if (viewBendCount >= partBendCount)
            {
                string scopeNote = hasScopedBody
                    ? $"实体「{scopedBodyLabel}」"
                    : "零件";
                Console.WriteLine(
                    $"[flat_pattern_bend_count] 视图「{flatPatternView.Name}」折弯标注 {viewBendCount} ≥ {scopeNote}折弯 {partBendCount}（通过）");
                return false;
            }

            string partDisplayName = GetPartDisplayName(partModel);
            string bendCountLabel = hasScopedBody
                ? $"实体「{scopedBodyLabel}」折弯数 {partBendCount}"
                : $"零件折弯数 {partBendCount}";
            warningMessage =
                $"零件「{partDisplayName}」平板型式视图「{flatPatternView.Name}」折弯标注 {viewBendCount} 条"
                + $"（上/下 + 角度），少于{bendCountLabel} 个。\n"
                + "可能展开视图未完全展开，请检查零件平板型式后再继续出图。";
            Console.WriteLine($"[flat_pattern_bend_count] {warningMessage.Replace("\n", " | ")}");
            return true;
        }

        static int CountBendCalloutAnnotations(View view)
        {
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null || annotations.Length == 0)
            {
                return 0;
            }

            int count = 0;
            foreach (object annObj in annotations)
            {
                if (annObj is Annotation annotation && IsBendCalloutAnnotation(annotation))
                {
                    count++;
                }
            }

            return count;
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
                return calloutAbove.IndexOf("上", StringComparison.Ordinal) >= 0
                       || calloutAbove.IndexOf("下", StringComparison.Ordinal) >= 0
                       || calloutBelow.IndexOf("上", StringComparison.Ordinal) >= 0
                       || calloutBelow.IndexOf("下", StringComparison.Ordinal) >= 0;
            }

            return false;
        }

        static List<View> CollectFlatPatternDrawingViews(ModelDoc2 drawingModel)
        {
            var views = new List<View>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var drawingDoc = (DrawingDoc)drawingModel;
            object[]? sheets = drawingDoc.GetSheetNames() as object[];
            if (sheets == null)
            {
                return views;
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

                object[]? sheetViews = sheet.GetViews() as object[];
                if (sheetViews == null)
                {
                    continue;
                }

                for (int viewIndex = 0; viewIndex < sheetViews.Length; viewIndex++)
                {
                    if (sheetViews[viewIndex] is not View view || viewIndex == 0)
                    {
                        continue;
                    }

                    if (!TryIsFlatPatternDrawingView(view))
                    {
                        continue;
                    }

                    if (drw_view_layout.IsViewOutsideSheetRight(view))
                    {
                        Console.WriteLine(
                            $"[flat_pattern_bend_count] 跳过图纸外下料展开视图「{view.Name}」（无折弯标注属预期）");
                        continue;
                    }

                    string viewKey = view.Name?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(viewKey) || !seenNames.Add(viewKey))
                    {
                        continue;
                    }

                    views.Add(view);
                }
            }

            return views;
        }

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
            return orientation.Equals("平板型式", StringComparison.Ordinal)
                   || orientation.Equals("Flat pattern", StringComparison.OrdinalIgnoreCase);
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

        static void ReportWarning(SldWorks swApp, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            try
            {
                BridgeAutomationContext.NotifyUser(swApp, message);
            }
            catch
            {
                // ignored
            }
        }
    }
}
