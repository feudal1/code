using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static partial class threadhol_dim
    {
        /// <summary>
        /// 在指定工程图视图中隐藏装饰螺纹线（newdrw 图纸外「下料展开」视图专用）：
        /// 逐个按 CTHREAD 全名选中后调用 <c>IModelDoc2::HideCosmeticThread</c>，仅影响该视图显示，
        /// 零件特征与其它工程图视图不受影响；需要恢复时用 <c>ShowCosmeticThread</c>。
        /// </summary>
        /// <returns>成功隐藏的装饰螺纹数量。</returns>
        public static int HideCosmeticThreadsInDrawingView(
            ModelDoc2 drwModel,
            DrawingDoc drawingDoc,
            View view,
            PartDoc partDoc,
            Component2? restrictComp)
        {
            int hidden = 0;
            if (drwModel == null || drawingDoc == null || view == null || partDoc == null)
            {
                return 0;
            }

            var cosmeticFeats = new List<Feature>();
            CollectCosmeticThreadFeatures(partDoc, cosmeticFeats);
            if (cosmeticFeats.Count == 0)
            {
                Console.WriteLine("[threadhol_hide] 零件无装饰螺纹特征，跳过隐藏螺纹线");
                return 0;
            }

            ExitDrawingSketchIfActive(drwModel);
            TryActivateDrawingSheetAndView(drawingDoc, view);

            foreach (Feature feat in cosmeticFeats)
            {
                if (TryHideOneCosmeticThreadInView(drwModel, view, partDoc, restrictComp, feat))
                {
                    hidden++;
                }
            }

            try
            {
                drwModel.ClearSelection2(true);
            }
            catch
            {
                // ignored
            }

            Console.WriteLine(
                $"[threadhol_hide] 视图「{view.Name}」隐藏装饰螺纹 {hidden}/{cosmeticFeats.Count} 个");
            return hidden;
        }

        static bool TryHideOneCosmeticThreadInView(
            ModelDoc2 drwModel,
            View view,
            PartDoc partDoc,
            Component2? restrictComp,
            Feature cosmeticFeat)
        {
            List<string> names = BuildCthreadSelectByIdNameCandidates(cosmeticFeat, view, partDoc, restrictComp);
            if (names.Count == 0)
            {
                return false;
            }

            double[] outline = Array.Empty<double>();
            try
            {
                if (view.GetOutline() is double[] o && o.Length >= 4)
                {
                    outline = o;
                }
            }
            catch
            {
                outline = Array.Empty<double>();
            }

            double cx = 0, cy = 0;
            bool haveCenter = outline.Length >= 4;
            if (haveCenter)
            {
                cx = (outline[0] + outline[2]) * 0.5;
                cy = (outline[1] + outline[3]) * 0.5;
            }

            double[] pickZs = { 0, 500, -500 };
            foreach (string id in names)
            {
                foreach (double pz in pickZs)
                {
                    foreach (var pick in EnumerateCthreadPickPoints(haveCenter, cx, cy, pz))
                    {
                        try
                        {
                            drwModel.ClearSelection2(true);
                        }
                        catch
                        {
                            // ignored
                        }

                        bool selected;
                        try
                        {
                            selected = drwModel.Extension.SelectByID2(
                                id,
                                DrawingCosmeticThreadSelectType,
                                pick.x,
                                pick.y,
                                pick.z,
                                false,
                                0,
                                null,
                                0);
                        }
                        catch
                        {
                            selected = false;
                        }

                        if (!selected)
                        {
                            continue;
                        }

                        try
                        {
                            drwModel.HideCosmeticThread();
                            Console.WriteLine($"[threadhol_hide] 已隐藏装饰螺纹：{id}");
                            try
                            {
                                drwModel.ClearSelection2(true);
                            }
                            catch
                            {
                                // ignored
                            }

                            return true;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[threadhol_hide] HideCosmeticThread 失败：{ex.Message}");
                        }
                    }
                }
            }

            return false;
        }

        static void CollectCosmeticThreadFeatures(PartDoc partDoc, List<Feature> sink)
        {
            int steps = 0;
            Feature? f = (Feature?)partDoc.FirstFeature();
            while (f != null && steps < MaxSubFeatureWalkSteps)
            {
                CollectCosmeticThreadFeaturesFromNode(f, sink, ref steps);
                f = (Feature?)f.GetNextFeature();
            }
        }

        static void CollectCosmeticThreadFeaturesFromNode(Feature feat, List<Feature> sink, ref int steps)
        {
            if (steps >= MaxSubFeatureWalkSteps)
            {
                return;
            }

            steps++;
            if (IsCosmeticThreadType(feat) && !SafeIsFeatureSuppressed(feat))
            {
                sink.Add(feat);
            }

            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                CollectCosmeticThreadFeaturesFromNode(sub, sink, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }
    }
}
