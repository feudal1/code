using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static partial class threadhol_dim
    {
        /// <summary>
        /// 为 true 时优先从视图 <see cref="View.GetVisibleEntities"/> 的可见整圆边反查螺纹/孔特征并标注
        /// （边对象即视图几何，无需折叠/展开坐标匹配）。
        /// </summary>
        public static bool UseVisibleEdgeThreadHoleSource = true;

        /// <summary>从视图可见圆边反查螺纹孔特征，返回用于标注的边（即可见边自身）及显示文字。</summary>
        static List<(Edge ModelEdge, string? ThreadCalloutDisplay)> BuildThreadHoleDimTargetsFromVisibleEdges(
            ISldWorks swApp,
            View view,
            ModelDoc2 partModel,
            List<Feature> candidates,
            Component2? restrictComp)
        {
            var merged = BuildThreadHoleDimTargetsByFlatPatternSheetMatch(
                swApp, view, partModel, candidates, restrictComp);
            if (merged.Count > 0)
                return merged;

            return BuildThreadHoleDimTargetsFromVisibleEdgesLegacyScan(
                view, partModel, candidates, restrictComp);
        }

        /// <summary>
        /// 展开配置下读取 FlatPattern 钣金实体孔圆，投影到图纸后与可见圆边匹配。
        /// </summary>
        static List<(Edge ModelEdge, string? ThreadCalloutDisplay)> BuildThreadHoleDimTargetsByFlatPatternSheetMatch(
            ISldWorks swApp,
            View view,
            ModelDoc2 partModel,
            List<Feature> candidates,
            Component2? restrictComp)
        {
            var merged = new List<(Edge ModelEdge, string? ThreadCalloutDisplay)>();
            var seenVisEdges = new List<Edge>();
            var expectedOnSheet = new List<(string? Callout, HoleSheetMarker Sheet)>();

            string holeCfg = ResolveHoleSheetMarkerConfiguration(partModel, view, restrictComp);
            bool flatPatternView = ViewNeedsFlatPatternConfiguration(view);
            string? foldedCfg = flatPatternView
                ? TryFindFoldedConfigurationName(partModel, holeCfg)
                : null;

            if (flatPatternView)
            {
                Console.WriteLine(
                    $"[threadhol_dim] 平板型式视图：配置「{holeCfg}」读取 FlatPattern 钣金实体孔圆"
                    + (string.IsNullOrWhiteSpace(foldedCfg) ? "" : $"（对照折叠「{foldedCfg}」GetBodyBox）"));
            }
            else
            {
                Console.WriteLine($"[threadhol_dim] 在配置「{holeCfg}」读取孔圆并投影到图纸…");
            }

            using (ActivatePartConfiguration(partModel, holeCfg))
            {
                if (flatPatternView)
                {
                    var cfgsToLog = new List<string> { holeCfg };
                    if (!string.IsNullOrWhiteSpace(foldedCfg))
                        cfgsToLog.Add(foldedCfg!);
                    LogConfigurationSolidBodyBoxes(partModel, cfgsToLog);

                    TryEnsureFlatPatternFeaturesUnsuppressed(partModel);
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }

                    LogConfigurationSolidBodyBoxes(partModel, new[] { holeCfg }, "解除FlatPattern抑制后");
                }

                var flatBodies = GetSheetMetalFlatPatternBodies(partModel);
                Console.WriteLine(
                    $"[threadhol_dim] 配置「{holeCfg}」SheetMetal+FlatPattern 实体 {flatBodies.Count} 个");

                var holeTargets = flatPatternView && flatBodies.Count > 0
                    ? BuildThreadHoleCircleDimTargetsForFlatPattern(partModel, candidates, flatBodies)
                    : BuildThreadHoleCircleDimTargets(partModel, candidates);

                foreach (var t in holeTargets)
                {
                    if (!TryBuildHoleSheetMarker(swApp, view, t.ModelEdge, out var sheet))
                    {
                        Console.WriteLine(
                            $"[threadhol_dim] 配置「{holeCfg}」无法投影孔圆: {t.ThreadCalloutDisplay ?? "?"}");
                        continue;
                    }

                    if (TryGetCircleCenterRadiusM(t.ModelEdge, out var cx, out var cy, out var cz, out var rM))
                    {
                        Console.WriteLine(
                            $"[threadhol_dim] 孔圆({holeCfg}): {t.ThreadCalloutDisplay ?? "?"} "
                            + $"3D({cx * 1000:F2},{cy * 1000:F2},{cz * 1000:F2})mm "
                            + $"图纸({sheet.Sx * 1000:F2},{sheet.Sy * 1000:F2})mm R={sheet.Sr * 1000:F2}mm "
                            + $"(模型R={rM * 1000:F2}mm)");
                    }
                    else
                    {
                        Console.WriteLine(
                            $"[threadhol_dim] 孔圆({holeCfg}): {t.ThreadCalloutDisplay ?? "?"} "
                            + $"图纸({sheet.Sx * 1000:F2},{sheet.Sy * 1000:F2})mm R={sheet.Sr * 1000:F2}mm");
                    }

                    expectedOnSheet.Add((t.ThreadCalloutDisplay, sheet));
                }
            }

            int matched = 0;
            foreach (var (callout, sheet) in expectedOnSheet)
            {
                Edge? visEdge = FindVisibleCircleEdgeNearSheetMarker(
                    swApp, view, sheet, restrictComp, seenVisEdges);
                if (visEdge == null)
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 未匹配可见边: {callout ?? "?"} "
                        + $"期望图纸({sheet.Sx * 1000:F2},{sheet.Sy * 1000:F2})mm R={sheet.Sr * 1000:F2}mm");
                    LogNearestVisibleCirclesOnSheet(swApp, view, sheet, restrictComp, maxShow: 4);
                    continue;
                }

                matched++;
                seenVisEdges.Add(visEdge);
                LogVisibleEdgeSheetMatch(swApp, view, visEdge, callout, sheet);
                merged.Add((visEdge, callout));
            }

            Console.WriteLine(
                $"[threadhol_dim] 孔圆图纸基准 {expectedOnSheet.Count} 条，匹配可见边 {matched} 条");
            return merged;
        }

        readonly struct HoleSheetMarker
        {
            public readonly double Sx;
            public readonly double Sy;
            public readonly double Sr;

            public HoleSheetMarker(double sx, double sy, double sr)
            {
                Sx = sx;
                Sy = sy;
                Sr = sr;
            }
        }

        static bool TryBuildHoleSheetMarker(
            ISldWorks swApp,
            View view,
            Edge edge,
            out HoleSheetMarker marker)
        {
            marker = default;
            if (TryEdgeToSheetPolyline(swApp, view, edge, out _, out var cm))
            {
                marker = new HoleSheetMarker(cm.CenterX, cm.CenterY, cm.RadiusSheetM);
                return cm.RadiusSheetM > 1e-9;
            }

            if (TryGetCircleSheetMarker(swApp, view, edge, out var sx, out var sy, out var sr))
            {
                marker = new HoleSheetMarker(sx, sy, sr);
                return sr > 1e-9;
            }

            return false;
        }

        static Edge? FindVisibleCircleEdgeNearSheetMarker(
            ISldWorks swApp,
            View view,
            HoleSheetMarker target,
            Component2? restrictComp,
            List<Edge>? exclude = null)
        {
            Edge? best = null;
            double bestScore = double.MaxValue;

            foreach (Edge visEdge in EnumerateVisibleCircleEdges(view, restrictComp))
            {
                if (exclude != null && ContainsEdgeByReference(exclude, visEdge))
                    continue;
                if (!TryBuildHoleSheetMarker(swApp, view, visEdge, out var vis))
                    continue;
                if (!TryMatchCirclesOnSheetRelaxed(target, vis, out var score))
                    continue;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = visEdge;
                }
            }

            return best;
        }

        static bool TryMatchCirclesOnSheetRelaxed(
            HoleSheetMarker target,
            HoleSheetMarker candidate,
            out double score)
        {
            double dx = candidate.Sx - target.Sx;
            double dy = candidate.Sy - target.Sy;
            double dCtr = Math.Sqrt(dx * dx + dy * dy);
            if (dCtr > CircleCenterSheetTolM)
            {
                score = double.MaxValue;
                return false;
            }

            double radTol = Math.Max(CircleRadiusAbsTolM * 2.5, Math.Max(target.Sr, candidate.Sr) * 0.12);
            if (Math.Abs(candidate.Sr - target.Sr) > radTol)
            {
                score = double.MaxValue;
                return false;
            }

            score = dCtr + Math.Abs(candidate.Sr - target.Sr);
            return true;
        }

        static void LogVisibleEdgeSheetMatch(
            ISldWorks swApp,
            View view,
            Edge visEdge,
            string? callout,
            HoleSheetMarker expected)
        {
            try
            {
                if (!TryBuildHoleSheetMarker(swApp, view, visEdge, out var vis))
                {
                    Console.WriteLine($"[threadhol_dim] 展开图纸→可见边: {callout ?? "?"}");
                    return;
                }

                double dMm = Math.Sqrt(
                    Math.Pow((vis.Sx - expected.Sx) * 1000, 2)
                    + Math.Pow((vis.Sy - expected.Sy) * 1000, 2));
                Console.WriteLine(
                    $"[threadhol_dim] 展开图纸→可见边: {callout ?? "?"} "
                    + $"期望图纸({expected.Sx * 1000:F2},{expected.Sy * 1000:F2})mm "
                    + $"可见图纸({vis.Sx * 1000:F2},{vis.Sy * 1000:F2})mm "
                    + $"Δ={dMm:F2}mm R={vis.Sr * 1000:F2}mm");
            }
            catch
            {
                // ignored
            }
        }

        static void LogNearestVisibleCirclesOnSheet(
            ISldWorks swApp,
            View view,
            HoleSheetMarker target,
            Component2? restrictComp,
            int maxShow = 4)
        {
            var ranked = new List<(double DistMm, HoleSheetMarker Sheet)>();
            foreach (Edge visEdge in EnumerateVisibleCircleEdges(view, restrictComp))
            {
                if (!TryBuildHoleSheetMarker(swApp, view, visEdge, out var vis))
                    continue;
                double dMm = Math.Sqrt(
                    Math.Pow((vis.Sx - target.Sx) * 1000, 2)
                    + Math.Pow((vis.Sy - target.Sy) * 1000, 2));
                ranked.Add((dMm, vis));
            }

            if (ranked.Count == 0)
            {
                Console.WriteLine("[threadhol_dim] 附近无可见整圆边可对照");
                return;
            }

            ranked.Sort((a, b) => a.DistMm.CompareTo(b.DistMm));
            Console.WriteLine("[threadhol_dim] 距期望图纸位置最近的可见圆：");
            for (int i = 0; i < ranked.Count && i < maxShow; i++)
            {
                var (dMm, vis) = ranked[i];
                Console.WriteLine(
                    $"  #{i + 1} 图纸({vis.Sx * 1000:F2},{vis.Sy * 1000:F2})mm "
                    + $"R={vis.Sr * 1000:F2}mm Δ={dMm:F2}mm");
            }
        }

        static Edge? FindBestVisibleCircleEdgeForExpectedHole(
            ISldWorks swApp,
            View view,
            Edge expectedModelEdge,
            Component2? restrictComp,
            List<Edge> exclude)
        {
            if (!TryBuildHoleSheetMarker(swApp, view, expectedModelEdge, out var sheet))
                return null;

            return FindVisibleCircleEdgeNearSheetMarker(swApp, view, sheet, restrictComp, exclude);
        }

        static bool CirclesMatch3D(
            double ax,
            double ay,
            double az,
            double aR,
            double bx,
            double by,
            double bz,
            double bR,
            out double score)
        {
            double radTol = Math.Max(CircleRadiusAbsTolM, Math.Max(aR, bR) * CircleRadiusRelTol);
            if (Math.Abs(aR - bR) > radTol)
            {
                score = double.MaxValue;
                return false;
            }

            double dx = ax - bx;
            double dy = ay - by;
            double dz = az - bz;
            double dCtr = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dCtr > CircleCenterTolM)
            {
                score = double.MaxValue;
                return false;
            }

            score = dCtr + Math.Abs(aR - bR);
            return true;
        }

        static void LogVisibleEdgeExpectedMatch(
            ISldWorks swApp,
            View view,
            Edge visEdge,
            (Edge ModelEdge, string? ThreadCalloutDisplay) expected)
        {
            if (!TryBuildHoleSheetMarker(swApp, view, expected.ModelEdge, out var expSheet))
            {
                LogVisibleEdgeSheetMatch(swApp, view, visEdge, expected.ThreadCalloutDisplay, default);
                return;
            }

            LogVisibleEdgeSheetMatch(swApp, view, visEdge, expected.ThreadCalloutDisplay, expSheet);
        }

        /// <summary>无期望模型圆边时的旧路径：扫描可见圆并按特征归属匹配（仍要求中心可核对）。</summary>
        static List<(Edge ModelEdge, string? ThreadCalloutDisplay)> BuildThreadHoleDimTargetsFromVisibleEdgesLegacyScan(
            View view,
            ModelDoc2 partModel,
            List<Feature> candidates,
            Component2? restrictComp)
        {
            var merged = new List<(Edge ModelEdge, string? ThreadCalloutDisplay)>();
            var seenEdges = new List<Edge>();
            var seenHoleCallout = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            object[]? comps;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                comps = null;
            }

            if (comps == null)
                return merged;

            int scanned = 0;
            int matched = 0;

            foreach (Component2 comp in comps)
            {
                if (comp == null)
                    continue;
                if (restrictComp != null && !ComponentSubtreeContains(comp, restrictComp))
                    continue;

                object[]? visibleEdges;
                try
                {
                    visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                }
                catch
                {
                    continue;
                }

                if (visibleEdges == null)
                    continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj is not Edge visEdge)
                        continue;
                    if (!IsNearFullCircleEdge(visEdge, out _))
                        continue;

                    scanned++;
                    if (ContainsEdgeByReference(seenEdges, visEdge))
                        continue;

                    if (!TryResolveThreadHoleOwnerFromVisibleEdge(partModel, visEdge, candidates, out var owner))
                        continue;

                    matched++;
                    seenEdges.Add(visEdge);

                    string? callout = ReplaceHoleWizardDiameterTextWithThreadLabel
                        ? TryParseThreadCalloutFromHoleLikeFeature(owner)
                        : null;

                    if (IsHoleLikeThreadSourceFeature(owner) && !string.IsNullOrWhiteSpace(callout))
                    {
                        if (seenHoleCallout.Contains(callout))
                            continue;
                        seenHoleCallout.Add(callout);
                    }

                    string? threadDisplay = callout;
                    if (IsHoleLikeThreadSourceFeature(owner) && !string.IsNullOrWhiteSpace(callout))
                    {
                        int qty = CountHoleQuantityFromDecorativeCosmeticThreadLine(owner, candidates);
                        if (qty > 1)
                            threadDisplay = $"{qty}-{callout}";
                    }

                    LogVisibleEdgeThreadMatch(visEdge, owner, threadDisplay);
                    merged.Add((visEdge, threadDisplay));
                }
            }

            Console.WriteLine(
                $"[threadhol_dim] 可见圆边扫描 {scanned} 条，特征归属匹配 {matched} 条，去重后 {merged.Count} 条");
            return merged;
        }

        static void LogVisibleEdgeThreadMatch(Edge visEdge, Feature owner, string? callout)
        {
            try
            {
                string ownerName = owner.Name ?? "?";
                string ownerType = owner.GetTypeName2() ?? "?";
                var curve = (Curve)visEdge.GetCurve();
                var cp = curve != null ? (double[])curve.CircleParams : null;
                if (cp != null && cp.Length >= 7)
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 可见圆→{ownerType}·{ownerName}"
                        + (string.IsNullOrWhiteSpace(callout) ? "" : $" → {callout}")
                        + $" · R={cp[6] * 1000:F2}mm 中心3D({cp[0] * 1000:F2},{cp[1] * 1000:F2},{cp[2] * 1000:F2})mm");
                }
                else
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 可见圆→{ownerType}·{ownerName}"
                        + (string.IsNullOrWhiteSpace(callout) ? "" : $" → {callout}"));
                }
            }
            catch
            {
                // ignored
            }
        }

        static bool TryResolveThreadHoleOwnerFromVisibleEdge(
            ModelDoc2 partModel,
            Edge visEdge,
            List<Feature> candidates,
            out Feature owner)
        {
            owner = null!;
            foreach (var feat in candidates)
            {
                if (FeatureSubtreeContainsEdge(partModel, feat, visEdge))
                {
                    owner = ResolveHoleLikeOwnerForThreadMatch(feat, candidates) ?? feat;
                    return true;
                }
            }

            foreach (var feat in candidates)
            {
                if (FeatureSubtreeSharesAdjacentFace(partModel, feat, visEdge))
                {
                    owner = ResolveHoleLikeOwnerForThreadMatch(feat, candidates) ?? feat;
                    return true;
                }
            }

            if (TryResolveThreadOwnerViaEdgeBodyFaces(partModel, visEdge, candidates, out var bodyOwner))
            {
                owner = bodyOwner;
                return true;
            }

            return false;
        }

        static Feature? ResolveHoleLikeOwnerForThreadMatch(Feature matched, List<Feature> candidates)
        {
            if (IsHoleLikeThreadSourceFeature(matched))
                return matched;

            if (IsCosmeticThreadType(matched))
            {
                foreach (var c in candidates)
                {
                    if (!IsHoleLikeThreadSourceFeature(c))
                        continue;
                    if (FeatureSubtreeContainsFeature(c, matched))
                        return c;
                }
            }

            return matched;
        }

        static bool FeatureSubtreeContainsFeature(Feature root, Feature target)
        {
            if (root == null || target == null)
                return false;
            if (ReferenceEquals(root, target))
                return true;

            int steps = 0;
            Feature? sub = (Feature?)root.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                steps++;
                if (FeatureSubtreeContainsFeature(sub, target))
                    return true;
                sub = (Feature?)sub.GetNextSubFeature();
            }

            return false;
        }

        static bool FeatureSubtreeContainsEdge(ModelDoc2 partModel, Feature feat, Edge edge)
        {
            int steps = 0;
            return FeatureSubtreeContainsEdgeRecursive(partModel, feat, edge, ref steps);
        }

        static bool FeatureSubtreeContainsEdgeRecursive(
            ModelDoc2 partModel,
            Feature feat,
            Edge edge,
            ref int steps)
        {
            if (feat == null || edge == null || steps >= MaxSubFeatureWalkSteps)
                return false;
            steps++;

            foreach (Face face in EnumerateFeatureFaces(feat))
            {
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
                    if (eo is Edge e && ReferenceEquals(e, edge))
                        return true;
                }
            }

            if (IsCosmeticThreadType(feat))
            {
                object? defObj = null;
                try
                {
                    defObj = feat.GetDefinition();
                }
                catch
                {
                    defObj = null;
                }

                if (defObj is CosmeticThreadFeatureData ctData)
                {
                    Edge? defEdge = TryGetCosmeticThreadAttachmentEdge(partModel, ctData);
                    if (defEdge != null && ReferenceEquals(defEdge, edge))
                        return true;
                }
            }

            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                if (FeatureSubtreeContainsEdgeRecursive(partModel, sub, edge, ref steps))
                    return true;
                sub = (Feature?)sub.GetNextSubFeature();
            }

            return false;
        }

        static bool FeatureSubtreeSharesAdjacentFace(ModelDoc2 partModel, Feature feat, Edge edge)
        {
            int steps = 0;
            return FeatureSubtreeSharesAdjacentFaceRecursive(partModel, feat, edge, ref steps);
        }

        static bool FeatureSubtreeSharesAdjacentFaceRecursive(
            ModelDoc2 partModel,
            Feature feat,
            Edge edge,
            ref int steps)
        {
            if (feat == null || edge == null || steps >= MaxSubFeatureWalkSteps)
                return false;
            steps++;

            foreach (Face adj in EnumerateEdgeAdjacentFaces(edge))
            {
                foreach (Face ff in EnumerateFeatureFaces(feat))
                {
                    if (ReferenceEquals(ff, adj))
                        return true;
                }
            }

            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                if (FeatureSubtreeSharesAdjacentFaceRecursive(partModel, sub, edge, ref steps))
                    return true;
                sub = (Feature?)sub.GetNextSubFeature();
            }

            return false;
        }

        static IEnumerable<Face> EnumerateEdgeAdjacentFaces(Edge edge)
        {
            object? raw = null;
            try
            {
                raw = edge.GetTwoAdjacentFaces();
            }
            catch
            {
                yield break;
            }

            if (raw is not object[] arr)
                yield break;

            foreach (object? o in arr)
            {
                if (o is Face f)
                    yield return f;
            }
        }

        static bool TryResolveThreadOwnerViaEdgeBodyFaces(
            ModelDoc2 partModel,
            Edge visEdge,
            List<Feature> candidates,
            out Feature owner)
        {
            owner = null!;
            foreach (Face adj in EnumerateEdgeAdjacentFaces(visEdge))
            {
                Body2? body = null;
                try
                {
                    body = adj.GetBody() as Body2;
                }
                catch
                {
                    body = null;
                }

                if (body == null)
                    continue;

                object? featObj = null;
                try
                {
                    featObj = body.GetFeatures();
                }
                catch
                {
                    continue;
                }

                if (featObj is not object[] bodyFeats)
                    continue;

                foreach (Feature bf in bodyFeats)
                {
                    if (bf == null)
                        continue;

                    bool faceOnFeature = false;
                    foreach (Face ff in EnumerateFeatureFaces(bf))
                    {
                        if (ReferenceEquals(ff, adj))
                        {
                            faceOnFeature = true;
                            break;
                        }
                    }

                    if (!faceOnFeature)
                        continue;

                    var mapped = MapBodyFeatureToThreadCandidate(bf, candidates);
                    if (mapped == null)
                        continue;

                    owner = ResolveHoleLikeOwnerForThreadMatch(mapped, candidates) ?? mapped;
                    return true;
                }
            }

            return false;
        }

        static Feature? MapBodyFeatureToThreadCandidate(Feature bodyFeat, List<Feature> candidates)
        {
            foreach (var c in candidates)
            {
                if (ReferenceEquals(c, bodyFeat))
                    return c;
                if (FeatureSubtreeContainsFeature(c, bodyFeat))
                    return c;
            }

            if (IsTargetFeature(bodyFeat))
                return bodyFeat;

            return null;
        }

        static bool TryGetCircleRadiusM(Edge edge, out double radiusM)
            => TryGetCircleCenterRadiusM(edge, out _, out _, out _, out radiusM);

        static bool TryGetCircleCenterRadiusM(
            Edge edge,
            out double cxM,
            out double cyM,
            out double czM,
            out double radiusM)
        {
            cxM = cyM = czM = radiusM = 0;
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;
                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;
                cxM = cp[0];
                cyM = cp[1];
                czM = cp[2];
                radiusM = cp[6];
                return radiusM > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>粗牙 metric 孔向导底孔半径（米），与常见 SW 孔向导一致。</summary>
        static bool TryGetTapDrillRadiusMFromCallout(string callout, out double radiusM)
        {
            radiusM = 0;
            if (string.IsNullOrWhiteSpace(callout))
                return false;

            var m = HoleFeatureThreadCalloutFromName.Match(callout);
            if (!m.Success)
                return false;

            string raw = m.Groups[1].Value.Replace(" ", "");
            if (!double.TryParse(raw.Split('x', 'X', '×')[0].TrimStart('M', 'm'), out double nominalMm))
                return false;

            double tapDrillDiaMm = nominalMm switch
            {
                <= 3.5 => 2.5,
                <= 4.5 => 3.3,
                <= 5.5 => 4.2,
                <= 6.5 => 5.0,
                <= 8.5 => 6.8,
                <= 10.5 => 8.5,
                <= 12.5 => 10.2,
                <= 16.5 => 14.0,
                <= 20.5 => 17.5,
                _ => nominalMm * 0.84,
            };

            radiusM = tapDrillDiaMm * 0.0005;
            return true;
        }

        static IEnumerable<Edge> EnumerateVisibleCircleEdges(View view, Component2? restrictComp)
        {
            object[]? comps;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                yield break;
            }

            if (comps == null)
                yield break;

            foreach (Component2 comp in comps)
            {
                if (comp == null)
                    continue;
                if (restrictComp != null && !ComponentSubtreeContains(comp, restrictComp))
                    continue;

                object[]? visibleEdges;
                try
                {
                    visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                }
                catch
                {
                    continue;
                }

                if (visibleEdges == null)
                    continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj is Edge e && IsNearFullCircleEdge(e, out _))
                        yield return e;
                }
            }
        }

        static Edge? FindVisibleCircleEdgeByThreadCallout(
            ISldWorks swApp,
            View view,
            string threadCallout,
            Component2? restrictComp,
            Edge? expectedModelEdge = null,
            HoleSheetMarker? expectedSheet = null)
        {
            if (string.IsNullOrWhiteSpace(threadCallout))
                return null;

            if (expectedSheet.HasValue)
            {
                Edge? vis = FindVisibleCircleEdgeNearSheetMarker(
                    swApp, view, expectedSheet.Value, restrictComp);
                if (vis != null)
                    return vis;
            }

            if (expectedModelEdge != null && TryBuildHoleSheetMarker(swApp, view, expectedModelEdge, out var sheet))
            {
                Edge? vis = FindVisibleCircleEdgeNearSheetMarker(swApp, view, sheet, restrictComp);
                if (vis != null)
                    return vis;
            }

            Console.WriteLine(
                $"[threadhol_dim] 规格 {threadCallout} 未能在图纸坐标匹配到可见圆边（已禁用纯半径回退）");
            return null;
        }
    }
}
