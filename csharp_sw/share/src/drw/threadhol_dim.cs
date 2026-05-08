using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 选中工程图视图后，在关联零件中查找螺纹/孔类特征，将模型圆边对应到视图可见边并尝试标注直径（螺纹规格尺寸）。
    /// 首次使用请在输出中查看「特征 TypeName2」列表，将目标类型填入 <see cref="TargetFeatureTypeNames"/> 或打开 <see cref="MatchTypeNameContainsThread"/>。
    /// </summary>
    public static class threadhol_dim
    {
        /// <summary>为 true 时仅打印特征 TypeName2 统计与明细，不创建尺寸。</summary>
        public static bool OnlyPrintFeatureTypeNames = true;

        /// <summary>为 true 时，TypeName2 包含子串 "thread"（忽略大小写）的特征也视为目标（便于覆盖本地化名称）。</summary>
        public static bool MatchTypeNameContainsThread = true;

        /// <summary>
        /// 视为「螺纹孔相关」的特征 TypeName2（SolidWorks 英文环境常见值，请按控制台打印结果增删）。
        /// 常见：CosmeticThread、HoleWzd（孔向导）、AdvancedHole 等。
        /// </summary>
        public static readonly HashSet<string> TargetFeatureTypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CosmeticThread",
            "HoleWzd",
            "AdvHole",
            "AdvancedHole",
            "Thread",
        };

        const double DimensionTextPerpBaseOffsetM = 0.003;
        const double DimensionTextPerpStaggerStepM = 0.0025;
        const double CircleRadiusAbsTolM = 0.00015;
        const double CircleRadiusRelTol = 0.004;
        const double CircleCenterTolM = 0.00035;
        const int MaxSubFeatureWalkSteps = 50_000;

        /// <summary>圆弧视为「整圆孔边」的最小参数跨度（弧度），略小于 2π 以包容拓扑缝隙。</summary>
        const double MinCircleEdgeParamSpan = 5.5;

        public static void DimensionSelectedViewThreadHoles(ISldWorks swApp)
        {
            bool restoreInputDimValOnCreate = false;
            bool prevInputDimValOnCreate = false;
            try
            {
                var swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel == null)
                {
                    Console.WriteLine("[threadhol_dim] 没有活动文档");
                    return;
                }

                var swSelMgr = (SelectionMgr)swModel.SelectionManager;
                if (swSelMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
                {
                    Console.WriteLine("[threadhol_dim] 请先选择一个视图");
                    return;
                }

                var view = (View)swSelMgr.GetSelectedObject(1);
                var refDoc = view.ReferencedDocument;
                if (refDoc == null)
                {
                    Console.WriteLine("[threadhol_dim] 无法获取视图关联文档");
                    return;
                }

                prevInputDimValOnCreate = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
                swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                restoreInputDimValOnCreate = true;
                swApp.CommandInProgress = true;

                ExitDrawingSketchIfActive(swModel);

                var typeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                var lines = new List<string>();

                if (refDoc is PartDoc partDoc)
                {
                    WalkPartFeatureTree((Feature?)partDoc.FirstFeature(), typeCounts, lines, 0);
                }
                else
                {
                    Console.WriteLine("[threadhol_dim] 当前视图关联文档不是零件（Part），请先使用零件工程图视图，或后续再扩展装配体支持。");
                    return;
                }

                Console.WriteLine("========== [threadhol_dim] 关联零件中特征 TypeName2（去重统计）==========");
                var sortedTypes = new List<string>(typeCounts.Keys);
                sortedTypes.Sort(StringComparer.Ordinal);
                foreach (var t in sortedTypes)
                    Console.WriteLine($"  {t}  ×{typeCounts[t]}");
                Console.WriteLine("========== [threadhol_dim] 明细（深度 前缀 TypeName2 · 名称）==========");
                foreach (var line in lines)
                    Console.WriteLine(line);

                if (OnlyPrintFeatureTypeNames)
                {
                    Console.WriteLine("[threadhol_dim] OnlyPrintFeatureTypeNames=true，已跳过标注。确认类型后设为 false 并调整 TargetFeatureTypeNames。");
                    return;
                }

                var candidates = new List<Feature>();
                CollectTargetFeaturesFromPart(partDoc, candidates);

                if (candidates.Count == 0)
                {
                    Console.WriteLine("[threadhol_dim] 未找到匹配 TargetFeatureTypeNames / Thread 子串的特征，请根据上方 TypeName 列表调整筛选条件。");
                    return;
                }

                Console.WriteLine($"[threadhol_dim] 匹配到 {candidates.Count} 个候选特征，开始收集圆边…");

                var modelCircleEdges = new List<Edge>();
                foreach (var feat in candidates)
                    CollectNearFullCircleEdgesFromFeature(feat, modelCircleEdges);

                Console.WriteLine($"[threadhol_dim] 去重后模型圆边 {modelCircleEdges.Count} 条");

                double textStagger = 0;
                int ok = 0;
                int fail = 0;
                foreach (var modelEdge in modelCircleEdges)
                {
                    var vis = FindVisibleCircleEdge(view, modelEdge);
                    if (vis == null)
                    {
                        fail++;
                        LogCircleSkip(modelEdge, "可见边中未匹配到同圆");
                        continue;
                    }

                    if (!TryAddDiameterDimension(swApp, swModel, view, modelEdge, vis, ref textStagger))
                    {
                        fail++;
                        continue;
                    }

                    ok++;
                }

                Console.WriteLine($"[threadhol_dim] 完成：成功 {ok}，失败 {fail}。");
            }
            finally
            {
                try
                {
                    swApp.CommandInProgress = false;
                }
                catch
                {
                    // ignored
                }

                if (restoreInputDimValOnCreate)
                {
                    try
                    {
                        swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, prevInputDimValOnCreate);
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
        }

        static bool IsTargetFeature(Feature feat)
        {
            string tn = feat.GetTypeName2() ?? "";
            if (TargetFeatureTypeNames.Contains(tn))
                return true;
            if (MatchTypeNameContainsThread && tn.IndexOf("thread", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        static void CollectTargetFeaturesFromPart(PartDoc partDoc, List<Feature> sink)
        {
            int steps = 0;
            Feature? f = (Feature?)partDoc.FirstFeature();
            while (f != null && steps < MaxSubFeatureWalkSteps)
            {
                CollectTargetFeaturesFromNode(f, sink, ref steps);
                f = (Feature?)f.GetNextFeature();
            }
        }

        static void CollectTargetFeaturesFromNode(Feature feat, List<Feature> sink, ref int steps)
        {
            if (steps >= MaxSubFeatureWalkSteps)
                return;
            steps++;
            if (IsTargetFeature(feat))
                sink.Add(feat);
            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                CollectTargetFeaturesFromNode(sub, sink, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        static void WalkPartFeatureTree(Feature? top, Dictionary<string, int> typeCounts, List<string> lines, int depth)
        {
            int steps = 0;
            Feature? f = top;
            while (f != null && steps < MaxSubFeatureWalkSteps)
            {
                WalkFeatureNode(f, typeCounts, lines, depth, ref steps);
                f = (Feature?)f.GetNextFeature();
            }
        }

        static void WalkFeatureNode(Feature feat, Dictionary<string, int> typeCounts, List<string> lines, int depth, ref int steps)
        {
            if (steps >= MaxSubFeatureWalkSteps)
                return;
            steps++;
            string tn = feat.GetTypeName2() ?? "";
            if (!typeCounts.ContainsKey(tn))
                typeCounts[tn] = 0;
            typeCounts[tn]++;
            string pad = new string(' ', depth * 2);
            lines.Add($"{pad}[{depth}] {tn} · {feat.Name}");

            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                WalkFeatureNode(sub, typeCounts, lines, depth + 1, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        static void CollectNearFullCircleEdgesFromFeature(Feature feat, List<Edge> sink)
        {
            object? facesObj = null;
            try
            {
                facesObj = feat.GetFaces();
            }
            catch
            {
                return;
            }

            if (facesObj is not object[] faceArr)
                return;

            foreach (object? fo in faceArr)
            {
                if (fo is not Face face)
                    continue;
                object? edgesObj = null;
                try
                {
                    edgesObj = face.GetEdges();
                }
                catch
                {
                    continue;
                }

                if (edgesObj is not object[] edgeArr)
                    continue;

                foreach (object? eo in edgeArr)
                {
                    if (eo is not Edge edge)
                        continue;
                    if (!IsNearFullCircleEdge(edge, out _))
                        continue;
                    if (!ContainsEdgeByReference(sink, edge))
                        sink.Add(edge);
                }
            }
        }

        static bool ContainsEdgeByReference(List<Edge> list, Edge e)
        {
            foreach (var x in list)
            {
                if (ReferenceEquals(x, e))
                    return true;
            }

            return false;
        }

        static bool IsNearFullCircleEdge(Edge edge, out Curve? curveOut)
        {
            curveOut = null;
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;
                curve.GetEndParams(out var t0, out var t1, out _, out _);
                double span = Math.Abs(t1 - t0);
                if (span < MinCircleEdgeParamSpan)
                    return false;
                curveOut = curve;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static Edge? FindVisibleCircleEdge(View view, Edge modelEdge)
        {
            var mCurve = (Curve)modelEdge.GetCurve();
            if (mCurve == null || !mCurve.IsCircle())
                return null;
            var mCp = (double[])mCurve.CircleParams;
            if (mCp == null || mCp.Length < 7)
                return null;
            double rM = mCp[6];
            double cxM = mCp[0], cyM = mCp[1], czM = mCp[2];
            double radTol = Math.Max(CircleRadiusAbsTolM, rM * CircleRadiusRelTol);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null)
                return null;

            Edge? best = null;
            double bestScore = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null)
                    continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null)
                    continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj is not Edge visEdge)
                        continue;
                    if (ReferenceEquals(visEdge, modelEdge))
                        return visEdge;

                    try
                    {
                        var vCurve = (Curve)visEdge.GetCurve();
                        if (vCurve == null || !vCurve.IsCircle())
                            continue;
                        var vCp = (double[])vCurve.CircleParams;
                        if (vCp == null || vCp.Length < 7)
                            continue;
                        double rV = vCp[6];
                        if (Math.Abs(rV - rM) > radTol)
                            continue;
                        double dx = vCp[0] - cxM;
                        double dy = vCp[1] - cyM;
                        double dz = vCp[2] - czM;
                        double dCtr = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (dCtr > CircleCenterTolM)
                            continue;
                        double score = dCtr + Math.Abs(rV - rM);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // continue
                    }
                }
            }

            return best;
        }

        static void LogCircleSkip(Edge modelEdge, string reason)
        {
            try
            {
                var c = (Curve)modelEdge.GetCurve();
                var cp = c != null ? (double[])c.CircleParams : null;
                if (cp != null && cp.Length >= 7)
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 跳过：{reason} · R={cp[6] * 1000:F3} mm 中心(mm)({cp[0] * 1000:F2},{cp[1] * 1000:F2},{cp[2] * 1000:F2})");
                }
                else
                {
                    Console.WriteLine($"[threadhol_dim] 跳过：{reason}");
                }
            }
            catch
            {
                Console.WriteLine($"[threadhol_dim] 跳过：{reason}");
            }
        }

        static bool TryAddDiameterDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Edge modelCircleEdge,
            Edge visibleCircleEdge,
            ref double textStaggerM)
        {
            ExitDrawingSketchIfActive(swModel);

            if (!TryCircleDiameterOppositePoints(modelCircleEdge, out var pA, out var pB))
            {
                Console.WriteLine("[threadhol_dim] 无法取圆直径端点，跳过。");
                return false;
            }

            if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(swApp, view, pA, pB, ref textStaggerM, out var x, out var y))
            {
                swModel.ClearSelection2(true);
                Console.WriteLine("[threadhol_dim] 尺寸文字位置计算失败。");
                return false;
            }

            var selMgr = (SelectionMgr)swModel.SelectionManager;
            var selData = selMgr.CreateSelectData();
            selData.View = view;
            ((Entity)visibleCircleEdge).Select4(true, selData);

            var dim = swModel.AddDimension2(x, y, 0);
            swModel.ClearSelection2(true);

            if (dim == null)
            {
                Console.WriteLine("[threadhol_dim] AddDimension2 返回空（可检查视图是否显示该圆边）。");
                return false;
            }

            return true;
        }

        static bool TryCircleDiameterOppositePoints(Edge edge, out double[] a, out double[] b)
        {
            a = b = Array.Empty<double>();
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;
                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;
                double cx = cp[0], cy = cp[1], cz = cp[2];
                double ax = cp[3], ay = cp[4], az = cp[5];
                double r = cp[6];
                double alen = Math.Sqrt(ax * ax + ay * ay + az * az);
                if (alen < 1e-12)
                    return false;
                ax /= alen;
                ay /= alen;
                az /= alen;

                double ux = 1, uy = 0, uz = 0;
                double cxu = Math.Abs(ax * ux + ay * uy + az * uz);
                if (cxu > 0.95)
                {
                    ux = 0;
                    uy = 1;
                    uz = 0;
                }

                double px = ay * uz - az * uy;
                double py = az * ux - ax * uz;
                double pz = ax * uy - ay * ux;
                double plen = Math.Sqrt(px * px + py * py + pz * pz);
                if (plen < 1e-12)
                    return false;
                px /= plen;
                py /= plen;
                pz /= plen;

                a = new[] { cx + px * r, cy + py * r, cz + pz * r };
                b = new[] { cx - px * r, cy - py * r, cz - pz * r };
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryModelPointToSheetXY(ISldWorks swApp, View view, double[] model3, out double sheetX, out double sheetY)
        {
            sheetX = sheetY = 0;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                    return false;
                var mp = (MathPoint)math.CreatePoint(model3);
                if (mp == null)
                    return false;
                var modelToSheet = (MathTransform)view.ModelToViewTransform;
                if (modelToSheet == null)
                    return false;
                mp = (MathPoint)mp.MultiplyTransform(modelToSheet);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 2)
                    return false;
                sheetX = arr[0];
                sheetY = arr[1];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetDimensionLeaderSheetXYFromTwoModelPoints(
            ISldWorks swApp,
            View view,
            double[] modelA,
            double[] modelB,
            ref double perpStaggerM,
            out double sheetX,
            out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay))
                return false;
            if (!TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by))
                return false;
            double mx = (ax + bx) * 0.5;
            double my = (ay + by) * 0.5;
            double vx = bx - ax;
            double vy = by - ay;
            double len = Math.Sqrt(vx * vx + vy * vy);
            double nx, ny;
            if (len > 1e-12)
            {
                nx = -vy / len;
                ny = vx / len;
            }
            else
            {
                nx = 0;
                ny = 1;
            }

            double off = DimensionTextPerpBaseOffsetM + perpStaggerM;
            perpStaggerM += DimensionTextPerpStaggerStepM;
            sheetX = mx + nx * off;
            sheetY = my + ny * off;
            return true;
        }

        static void ExitDrawingSketchIfActive(ModelDoc2 swModel)
        {
            try
            {
                try
                {
                    swModel.SketchManager.AddToDB = false;
                }
                catch
                {
                    // ignored
                }

                for (int i = 0; i < 6; i++)
                {
                    try
                    {
                        if (swModel.SketchManager.ActiveSketch == null)
                            break;
                        swModel.SketchManager.InsertSketch(false);
                    }
                    catch
                    {
                        break;
                    }
                }

                try
                {
                    swModel.ClearSelection2(true);
                }
                catch
                {
                    // ignored
                }
            }
            catch
            {
                // ignored
            }
        }
    }
}
