using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// new_drw 新建工程图专用：平板型式视图显示面应与「打标」草图基准面一致；
    /// 若打标草图基准面与 FlatPattern 固定面不同，则 <see cref="View.FlipView"/> 翻转视图。
    /// 打开已有工程图时不调用。
    /// </summary>
    public static class flat_pattern_marking_view_flip
    {
        /// <summary>
        /// 对工程图内全部平板型式视图：打标基准面 ≠ 固定面时设置 FlipView。
        /// </summary>
        /// <returns>成功翻转（或已处于正确 FlipView 状态）的视图数量。</returns>
        public static int TryFixFlatPatternViewsForMarkingSketch(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            ModelDoc2? partModel = null)
        {
            _ = swApp;
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return 0;
            }

            ModelDoc2? refPart = partModel;
            if (refPart == null)
            {
                if (!drw2dwg.TryGetReferencedDocument(drawingModel, out refPart)
                    || refPart.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    Console.WriteLine(
                        "[flat_pattern_marking_view_flip] 无法从工程图读取引用零件，跳过 FlipView");
                    return 0;
                }
            }

            if (!flat_pattern_export_sketch_filter.HasMarkingSketch(refPart))
            {
                return 0;
            }

            if (!flat_pattern_export_sketch_filter.TryGetMarkingSketchReferenceFace(
                    refPart, out Face2? markFace, out string markDetail)
                || markFace == null)
            {
                Console.WriteLine(
                    $"[flat_pattern_marking_view_flip] {markDetail}，跳过 FlipView");
                return 0;
            }

            if (!flat_pattern_export_sketch_filter.TryGetFlatPatternFixedFace(
                    refPart, out Face2? fixedFace, out string fixedDetail)
                || fixedFace == null)
            {
                Console.WriteLine(
                    $"[flat_pattern_marking_view_flip] {fixedDetail}，跳过 FlipView");
                return 0;
            }

            bool facesMatch = flat_pattern_export_sketch_filter
                .MarkingSketchReferenceFaceMatchesFlatPatternFixedFace(markFace, fixedFace);
            if (facesMatch)
            {
                Console.WriteLine(
                    "[flat_pattern_marking_view_flip] 打标草图基准面与 FlatPattern 固定面一致，无需 FlipView");
                return 0;
            }

            Console.WriteLine(
                "[flat_pattern_marking_view_flip] 打标草图基准面与 FlatPattern 固定面不一致，准备 FlipView");

            var drawingDoc = (DrawingDoc)drawingModel;
            var flatPatternViews = CollectFlatPatternDrawingViews(drawingModel);
            if (flatPatternViews.Count == 0)
            {
                Console.WriteLine(
                    "[flat_pattern_marking_view_flip] 工程图无平板型式视图，跳过 FlipView");
                return 0;
            }

            int flipped = 0;
            foreach ((string sheetName, View view) in flatPatternViews)
            {
                drawingDoc.ActivateSheet(sheetName);
                if (TryEnsureFlatPatternViewFlipped(drawingDoc, drawingModel, view))
                {
                    flipped++;
                    Console.WriteLine(
                        $"[flat_pattern_marking_view_flip] 已 FlipView 平板型式视图「{sheetName}/{view.Name}」");
                }
            }

            if (flipped > 0)
            {
                drawingModel.EditRebuild3();
            }

            return flipped;
        }

        static bool TryEnsureFlatPatternViewFlipped(DrawingDoc drawingDoc, ModelDoc2 drawingModel, View view)
        {
            if (!TryIsFlatPatternDrawingView(view))
            {
                Console.WriteLine(
                    $"[flat_pattern_marking_view_flip] 跳过非平板型式视图「{view.Name}」");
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
                    Console.WriteLine(
                        $"[flat_pattern_marking_view_flip] 读取 FlipView 失败：{ex.Message}");
                    return false;
                }

                if (wasFlipped)
                {
                    Console.WriteLine(
                        $"[flat_pattern_marking_view_flip] 平板型式「{view.Name}」FlipView 已为 True");
                    return true;
                }

                view.FlipView = true;

                bool nowFlipped;
                try
                {
                    nowFlipped = view.FlipView;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"[flat_pattern_marking_view_flip] 写入后读取 FlipView 失败：{ex.Message}");
                    return false;
                }

                if (!nowFlipped)
                {
                    Console.WriteLine(
                        $"[flat_pattern_marking_view_flip] FlipView 未生效（期望 True，实际 {nowFlipped}，已选视图={selected}）");
                    return false;
                }

                Console.WriteLine(
                    $"[flat_pattern_marking_view_flip] 平板型式 FlipView：{wasFlipped} -> {nowFlipped}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[flat_pattern_marking_view_flip] 翻转视图「{view.Name}」失败：{ex.Message}");
                return false;
            }
        }

        static List<(string SheetName, View View)> CollectFlatPatternDrawingViews(ModelDoc2 drawingModel)
        {
            var views = new List<(string SheetName, View View)>();
            var drawingDoc = (DrawingDoc)drawingModel;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            if (sheetNames == null)
            {
                return views;
            }

            foreach (object sheetNameObj in sheetNames)
            {
                string sheetName = sheetNameObj?.ToString()?.Trim() ?? string.Empty;
                if (sheetName.Length == 0)
                {
                    continue;
                }

                drawingDoc.ActivateSheet(sheetName);
                Sheet? sheet = drawingDoc.GetCurrentSheet() as Sheet;
                if (sheet?.GetViews() is not object[] sheetViews)
                {
                    continue;
                }

                foreach (object viewObj in sheetViews)
                {
                    if (viewObj is View view && TryIsFlatPatternDrawingView(view))
                    {
                        views.Add((sheetName, view));
                    }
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
            if (orientation.Equals("平板型式", StringComparison.Ordinal))
            {
                return true;
            }

            return orientation.Equals("Flat pattern", StringComparison.OrdinalIgnoreCase);
        }
    }
}
