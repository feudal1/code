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
                    {
                        if (!TryResolveThreadHoleOwnerByCalloutRadius(visEdge, candidates, out owner))
                            continue;

                        Console.WriteLine(
                            $"[threadhol_dim] 可见圆半径匹配→{owner.GetTypeName2()}·{owner.Name}");
                    }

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
                $"[threadhol_dim] 可见圆边扫描 {scanned} 条，匹配螺纹/孔特征 {matched} 条，去重后 {merged.Count} 条");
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
        {
            radiusM = 0;
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;
                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;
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

        static bool TryResolveThreadHoleOwnerByCalloutRadius(
            Edge visEdge,
            List<Feature> candidates,
            out Feature owner)
        {
            owner = null!;
            if (!TryGetCircleRadiusM(visEdge, out double rM))
                return false;

            double radTol = Math.Max(CircleRadiusAbsTolM, rM * CircleRadiusRelTol);
            foreach (var feat in candidates)
            {
                if (!IsHoleLikeThreadSourceFeature(feat))
                    continue;

                string? callout = TryParseThreadCalloutFromHoleLikeFeature(feat);
                if (string.IsNullOrWhiteSpace(callout))
                    continue;
                if (!TryGetTapDrillRadiusMFromCallout(callout, out double expectedR))
                    continue;
                if (Math.Abs(rM - expectedR) > radTol)
                    continue;

                owner = feat;
                return true;
            }

            return false;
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
            View view,
            string threadCallout,
            Component2? restrictComp)
        {
            if (string.IsNullOrWhiteSpace(threadCallout))
                return null;
            if (!TryGetTapDrillRadiusMFromCallout(threadCallout.Trim(), out double expectedR))
                return null;

            double radTol = Math.Max(CircleRadiusAbsTolM, expectedR * CircleRadiusRelTol);
            foreach (Edge visEdge in EnumerateVisibleCircleEdges(view, restrictComp))
            {
                if (!TryGetCircleRadiusM(visEdge, out double rM))
                    continue;
                if (Math.Abs(rM - expectedR) <= radTol)
                    return visEdge;
            }

            return null;
        }
    }
}
