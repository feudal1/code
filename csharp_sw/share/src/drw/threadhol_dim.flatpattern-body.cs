using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static partial class threadhol_dim
    {
        /// <summary>平板型式标注流程中打印各配置实体 GetBodyBox，便于确认是否为展开几何。</summary>
        public static bool LogConfigurationBodyBoxesForThreadHoleDim = false;

        [ThreadStatic]
        static string? s_flatPatternScopeBodyName;

        internal static void SetFlatPatternScopeBodyName(string? bodyName)
            => s_flatPatternScopeBodyName = string.IsNullOrWhiteSpace(bodyName) ? null : bodyName.Trim();

        internal static string? GetFlatPatternScopeBodyName() => s_flatPatternScopeBodyName;

        static string ResolveHoleSheetMarkerConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent)
        {
            string viewCfg = ResolveViewReferencedConfiguration(partModel, view, scopeComponent);
            if (!string.IsNullOrWhiteSpace(viewCfg))
                return viewCfg.Trim();
            return GetActiveConfigurationName(partModel);
        }

        static void LogConfigurationSolidBodyBoxes(
            ModelDoc2 partModel,
            IEnumerable<string> configNames,
            string? tag = null)
        {
            if (!LogConfigurationBodyBoxesForThreadHoleDim)
                return;

            string suffix = string.IsNullOrWhiteSpace(tag) ? "" : $" ({tag})";
            foreach (string cfg in configNames)
            {
                if (string.IsNullOrWhiteSpace(cfg))
                    continue;

                using (ActivatePartConfiguration(partModel, cfg))
                {
                    var bodies = GetSolidBodies(partModel);
                    Console.WriteLine(
                        $"[threadhol_dim] 配置「{cfg}」GetBodyBox{suffix}：实体 {bodies.Count} 个");
                    for (int i = 0; i < bodies.Count; i++)
                    {
                        LogSingleBodyBoxLine(i, bodies[i]);
                    }
                }
            }
        }

        static void LogSingleBodyBoxLine(int index, Body2 body)
        {
            string bodyName = "";
            try
            {
                bodyName = body.Name ?? "";
            }
            catch
            {
                bodyName = "";
            }

            if (string.IsNullOrWhiteSpace(bodyName))
                bodyName = $"#{index}";

            string lastFeat = DescribeBodyLastFeatureTypeName(body);
            bool flatPatternBody = IsSheetMetalFlatPatternBody(body);

            if (!TryGetBodyBoxMm(body, out var xmin, out var ymin, out var zmin, out var xmax, out var ymax, out var zmax))
            {
                Console.WriteLine(
                    $"  [{index}] 「{bodyName}」GetBodyBox 失败 末特征={lastFeat}"
                    + (flatPatternBody ? " [SheetMetal+FlatPattern]" : ""));
                return;
            }

            Console.WriteLine(
                $"  [{index}] 「{bodyName}」末特征={lastFeat}"
                + (flatPatternBody ? " [SheetMetal+FlatPattern 展开实体]" : "")
                + $" X[{xmin:F1},{xmax:F1}] Y[{ymin:F1},{ymax:F1}] Z[{zmin:F1},{zmax:F1}] mm");
        }

        static bool TryGetBodyBoxMm(
            Body2 body,
            out double xmin,
            out double ymin,
            out double zmin,
            out double xmax,
            out double ymax,
            out double zmax)
        {
            xmin = ymin = zmin = xmax = ymax = zmax = 0;
            try
            {
                var bb = (double[])body.GetBodyBox();
                if (bb == null || bb.Length < 6)
                    return false;
                xmin = bb[0] * 1000;
                ymin = bb[1] * 1000;
                zmin = bb[2] * 1000;
                xmax = bb[3] * 1000;
                ymax = bb[4] * 1000;
                zmax = bb[5] * 1000;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static string DescribeBodyLastFeatureTypeName(Body2 body)
        {
            try
            {
                if (body.GetFeatures() is not object[] features || features.Length == 0)
                    return "(无特征)";
                if (features[features.Length - 1] is not Feature last)
                    return "(?)";
                string tn = last.GetTypeName2() ?? "?";
                string nm = last.Name ?? "";
                return string.IsNullOrWhiteSpace(nm) ? tn : $"{tn}·{nm}";
            }
            catch
            {
                return "(?)";
            }
        }

        static bool IsSheetMetalFlatPatternBody(Body2 body)
        {
            try
            {
                if (body.GetFeatures() is not object[] features || features.Length == 0)
                    return false;

                if (features[features.Length - 1] is not Feature last
                    || !string.Equals(last.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                foreach (object fo in features)
                {
                    if (fo is Feature f
                        && string.Equals(f.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static List<Body2> GetSolidBodies(ModelDoc2 partModel)
        {
            var list = new List<Body2>();
            if (partModel is not PartDoc partDoc)
                return list;

            object[]? bodies;
            try
            {
                bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            }
            catch
            {
                return list;
            }

            if (bodies == null)
                return list;

            foreach (object obj in bodies)
            {
                if (obj is Body2 body)
                    list.Add(body);
            }

            return list;
        }

        /// <summary>与 exportdwg2_body / panel_bend_dim_check 一致：SheetMetal 且末特征 FlatPattern 的实体。</summary>
        static List<Body2> GetSheetMetalFlatPatternBodies(ModelDoc2 partModel)
        {
            var list = new List<Body2>();
            foreach (Body2 body in GetSolidBodies(partModel))
            {
                if (IsSheetMetalFlatPatternBody(body))
                    list.Add(body);
            }

            return list;
        }

        /// <summary>
        /// 多实体零件：仅返回当前工程图视图中可见的 FlatPattern 展开实体（用户可能只显示其中一个实体）。
        /// </summary>
        static List<Body2> GetFlatPatternBodiesForView(
            View view,
            ModelDoc2 partModel,
            Component2? restrictComp,
            ISldWorks? swApp = null)
        {
            var allFlat = GetSheetMetalFlatPatternBodies(partModel);
            if (allFlat.Count <= 1)
                return allFlat;

            string? scopeName = GetFlatPatternScopeBodyName();
            if (!string.IsNullOrWhiteSpace(scopeName))
            {
                var scoped = FilterFlatPatternBodiesByName(allFlat, scopeName);
                if (scoped.Count > 0)
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 多实体 scope「{scopeName}」FlatPattern 实体 {scoped.Count} 个");
                    return scoped;
                }

                Console.WriteLine(
                    $"[threadhol_dim] scope「{scopeName}」未匹配 FlatPattern 实体，回退视图过滤");
            }

            var visibleBodies = CollectVisibleSolidBodiesInView(view, restrictComp);
            if (visibleBodies.Count == 0)
            {
                if (swApp != null)
                {
                    var byOutline = FilterFlatPatternBodiesByViewOutline(swApp, view, allFlat);
                    if (byOutline.Count > 0 && byOutline.Count < allFlat.Count)
                    {
                        Console.WriteLine(
                            "[threadhol_dim] 视图未解析到可见实体（GetVisibleEntities Face），"
                            + $"按图纸范围匹配 FlatPattern 实体 {byOutline.Count}/{allFlat.Count} 个：");
                        foreach (Body2 body in byOutline)
                            Console.WriteLine($"  · {DescribeBodyForViewFilterLog(body)}");
                        return byOutline;
                    }
                }

                Console.WriteLine(
                    "[threadhol_dim] 视图未解析到可见实体（GetVisibleEntities Face），"
                    + $"使用全部 FlatPattern 实体 {allFlat.Count} 个");
                return allFlat;
            }

            var filtered = FilterFlatPatternBodiesByVisible(allFlat, visibleBodies);
            if (filtered.Count == 0)
            {
                Console.WriteLine(
                    "[threadhol_dim] 可见实体与 FlatPattern 实体无交集，使用全部 FlatPattern 实体");
                return allFlat;
            }

            if (filtered.Count < allFlat.Count)
            {
                Console.WriteLine(
                    $"[threadhol_dim] 视图可见 FlatPattern 实体 {filtered.Count}/{allFlat.Count} 个：");
                foreach (Body2 body in filtered)
                    Console.WriteLine($"  · {DescribeBodyForViewFilterLog(body)}");
            }

            return filtered;
        }

        static List<Body2> FilterFlatPatternBodiesByName(IReadOnlyList<Body2> flatBodies, string bodyName)
        {
            var matched = new List<Body2>();
            string target = bodyName.Trim();
            foreach (Body2 body in flatBodies)
            {
                string name = GetBodyDisplayName(body);
                if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(body);
                }
            }

            if (matched.Count > 0)
            {
                return matched;
            }

            string? fpFeatName = multi_body_sheet_metal_state.GetFlatPatternFeatureNameForBody(target);
            if (string.IsNullOrWhiteSpace(fpFeatName))
            {
                return matched;
            }

            foreach (Body2 body in flatBodies)
            {
                if (BodyLastFeatureNameMatches(body, fpFeatName))
                {
                    matched.Add(body);
                }
            }

            return matched;
        }

        static bool BodyLastFeatureNameMatches(Body2 body, string flatPatternFeatureName)
        {
            try
            {
                if (body.GetFeatures() is not object[] features || features.Length == 0)
                {
                    return false;
                }

                if (features[features.Length - 1] is not Feature last)
                {
                    return false;
                }

                return string.Equals(last.Name, flatPatternFeatureName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetViewSheetOutline(
            View view,
            out double xMin,
            out double yMin,
            out double xMax,
            out double yMax)
        {
            xMin = yMin = xMax = yMax = 0;
            try
            {
                var o = (double[])view.GetOutline();
                if (o == null || o.Length < 4)
                    return false;
                xMin = Math.Min(o[0], o[2]);
                xMax = Math.Max(o[0], o[2]);
                yMin = Math.Min(o[1], o[3]);
                yMax = Math.Max(o[1], o[3]);
                return xMax > xMin && yMax > yMin;
            }
            catch
            {
                return false;
            }
        }

        static bool IsSheetPointInsideViewOutline(
            double sheetX,
            double sheetY,
            double xMin,
            double yMin,
            double xMax,
            double yMax,
            double marginM)
        {
            return sheetX >= xMin - marginM
                && sheetX <= xMax + marginM
                && sheetY >= yMin - marginM
                && sheetY <= yMax + marginM;
        }

        static IEnumerable<double[]> BodyBoxSamplePointsM(
            double xminMm,
            double yminMm,
            double zminMm,
            double xmaxMm,
            double ymaxMm,
            double zmaxMm)
        {
            double cx = (xminMm + xmaxMm) * 0.0005;
            double cy = (yminMm + ymaxMm) * 0.0005;
            double cz = (zminMm + zmaxMm) * 0.0005;
            yield return new[] { cx, cy, cz };

            foreach (double x in new[] { xminMm * 0.001, xmaxMm * 0.001 })
            {
                foreach (double y in new[] { yminMm * 0.001, ymaxMm * 0.001 })
                {
                    foreach (double z in new[] { zminMm * 0.001, zmaxMm * 0.001 })
                        yield return new[] { x, y, z };
                }
            }
        }

        static bool BodyProjectsIntoViewOutline(
            ISldWorks swApp,
            View view,
            Body2 body,
            double xMin,
            double yMin,
            double xMax,
            double yMax,
            double marginM)
        {
            if (!TryGetBodyBoxMm(body, out var bx0, out var by0, out var bz0, out var bx1, out var by1, out var bz1))
                return false;

            foreach (double[] model3 in BodyBoxSamplePointsM(bx0, by0, bz0, bx1, by1, bz1))
            {
                if (!TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
                    continue;
                if (IsSheetPointInsideViewOutline(sx, sy, xMin, yMin, xMax, yMax, marginM))
                    return true;
            }

            return false;
        }

        static List<Body2> FilterFlatPatternBodiesByViewOutline(
            ISldWorks swApp,
            View view,
            IReadOnlyList<Body2> flatBodies)
        {
            var matched = new List<Body2>();
            if (flatBodies == null || flatBodies.Count == 0)
                return matched;

            if (!TryGetViewSheetOutline(view, out var xMin, out var yMin, out var xMax, out var yMax))
                return matched;

            const double marginM = 0.002;
            foreach (Body2 body in flatBodies)
            {
                if (BodyProjectsIntoViewOutline(swApp, view, body, xMin, yMin, xMax, yMax, marginM))
                    matched.Add(body);
            }

            return matched;
        }

        static string GetBodyDisplayName(Body2 body)
        {
            try
            {
                string name = body.Name ?? "";
                if (!string.IsNullOrWhiteSpace(name))
                    return name.Trim();
            }
            catch
            {
                // ignored
            }

            return string.Empty;
        }

        static string DescribeBodyForViewFilterLog(Body2 body)
        {
            string name = GetBodyDisplayName(body);
            if (string.IsNullOrWhiteSpace(name))
                name = "(未命名)";
            return $"{name} · {DescribeBodyLastFeatureTypeName(body)}";
        }

        static List<Body2> FilterFlatPatternBodiesByVisible(
            IReadOnlyList<Body2> flatBodies,
            IReadOnlyList<Body2> visibleBodies)
        {
            var filtered = new List<Body2>();
            var visibleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visibleFlatFeatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Body2 visible in visibleBodies)
            {
                string name = GetBodyDisplayName(visible);
                if (!string.IsNullOrWhiteSpace(name))
                    visibleNames.Add(name);

                if (TryGetBodyFlatPatternFeatureName(visible, out string? flatFeatName)
                    && !string.IsNullOrWhiteSpace(flatFeatName))
                {
                    visibleFlatFeatNames.Add(flatFeatName);
                }
            }

            foreach (Body2 flat in flatBodies)
            {
                if (BodyMatchesVisibleSet(flat, visibleBodies, visibleNames, visibleFlatFeatNames))
                    filtered.Add(flat);
            }

            return filtered;
        }

        static bool BodyMatchesVisibleSet(
            Body2 flat,
            IReadOnlyList<Body2> visibleBodies,
            HashSet<string> visibleNames,
            HashSet<string> visibleFlatFeatNames)
        {
            foreach (Body2 visible in visibleBodies)
            {
                if (ReferenceEquals(flat, visible))
                    return true;
            }

            string flatName = GetBodyDisplayName(flat);
            if (!string.IsNullOrWhiteSpace(flatName) && visibleNames.Contains(flatName))
                return true;

            if (TryGetBodyFlatPatternFeatureName(flat, out string? flatFeatName)
                && !string.IsNullOrWhiteSpace(flatFeatName)
                && visibleFlatFeatNames.Contains(flatFeatName))
            {
                return true;
            }

            foreach (Body2 visible in visibleBodies)
            {
                if (!TryGetBodyBoxMm(flat, out var fx0, out var fy0, out var fz0, out var fx1, out var fy1, out var fz1)
                    || !TryGetBodyBoxMm(visible, out var vx0, out var vy0, out var vz0, out var vx1, out var vy1, out var vz1))
                {
                    continue;
                }

                if (BodyBoxesOverlapMm(fx0, fy0, fz0, fx1, fy1, fz1, vx0, vy0, vz0, vx1, vy1, vz1))
                    return true;
            }

            return false;
        }

        static bool BodyBoxesOverlapMm(
            double ax0, double ay0, double az0, double ax1, double ay1, double az1,
            double bx0, double by0, double bz0, double bx1, double by1, double bz1)
        {
            const double tol = 0.5;
            return ax1 >= bx0 - tol && bx1 >= ax0 - tol
                && ay1 >= by0 - tol && by1 >= ay0 - tol
                && az1 >= bz0 - tol && bz1 >= az0 - tol;
        }

        static bool TryGetBodyFlatPatternFeatureName(Body2 body, out string? flatPatternFeatureName)
        {
            flatPatternFeatureName = null;
            try
            {
                if (body.GetFeatures() is not object[] features || features.Length == 0)
                    return false;
                if (features[features.Length - 1] is not Feature last)
                    return false;
                if (!string.Equals(last.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                    return false;
                flatPatternFeatureName = last.Name?.Trim();
                return !string.IsNullOrWhiteSpace(flatPatternFeatureName);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>从视图可见面反查实体；零件图 comp 可能为 null，须对 null 调 GetVisibleEntities。</summary>
        static List<Body2> CollectVisibleSolidBodiesInView(View view, Component2? restrictComp)
        {
            var bodies = new List<Body2>();
            var seen = new List<Body2>();

            void TryCollectFromComponent(Component2? comp)
            {
                if (restrictComp != null && comp != null && !ComponentSubtreeContains(comp, restrictComp))
                    return;

                object[]? visibleFaces;
                try
                {
                    visibleFaces = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Face);
                }
                catch
                {
                    return;
                }

                if (visibleFaces == null)
                    return;

                foreach (object obj in visibleFaces)
                {
                    if (obj is not Face2 face)
                        continue;

                    Body2? body = null;
                    try
                    {
                        body = face.GetBody() as Body2;
                    }
                    catch
                    {
                        body = null;
                    }

                    if (body == null || ContainsBodyReference(seen, body))
                        continue;

                    seen.Add(body);
                    bodies.Add(body);
                }
            }

            object[]? comps = null;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                comps = null;
            }

            if (comps == null || comps.Length == 0)
            {
                TryCollectFromComponent(null);
                return bodies;
            }

            foreach (Component2 comp in comps)
            {
                if (comp == null)
                    TryCollectFromComponent(null);
                else
                    TryCollectFromComponent(comp);
            }

            return bodies;
        }

        static bool ContainsBodyReference(List<Body2> seen, Body2 body)
        {
            foreach (Body2 existing in seen)
            {
                if (ReferenceEquals(existing, body))
                    return true;

                string a = GetBodyDisplayName(existing);
                string b = GetBodyDisplayName(body);
                if (!string.IsNullOrWhiteSpace(a)
                    && !string.IsNullOrWhiteSpace(b)
                    && string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        static int TryEnsureFlatPatternFeaturesUnsuppressed(ModelDoc2 partModel, string? scopeBodyName = null)
        {
            scopeBodyName ??= GetFlatPatternScopeBodyName();
            if (!string.IsNullOrWhiteSpace(scopeBodyName))
            {
                bool ok = multi_body_sheet_metal_state.TryActivateBodyFlatPatternConfiguration(
                    null, partModel, scopeBodyName, out _);
                if (ok)
                {
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }

                return ok ? 1 : 0;
            }

            int n = 0;
            Feature? feat = (Feature?)partModel.FirstFeature();
            while (feat != null)
            {
                n += TryUnsuppressFlatPatternFeatureIfNeeded(feat);
                feat = (Feature?)feat.GetNextFeature();
            }

            foreach (Body2 body in GetSolidBodies(partModel))
            {
                if (body.GetFeatures() is not object[] features)
                    continue;
                foreach (object fo in features)
                {
                    if (fo is Feature f)
                        n += TryUnsuppressFlatPatternFeatureIfNeeded(f);
                }
            }

            if (n > 0)
                Console.WriteLine($"[threadhol_dim] 已解除 {n} 个 FlatPattern 特征抑制（展开几何）");

            return n;
        }

        static int TryUnsuppressFlatPatternFeatureIfNeeded(Feature feat)
        {
            try
            {
                if (!string.Equals(feat.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                    return 0;

                bool suppressed = false;
                try
                {
                    suppressed = feat.IsSuppressed();
                }
                catch
                {
                    suppressed = false;
                }

                if (!suppressed)
                    return 0;

                feat.SetSuppression((int)swFeatureSuppressionAction_e.swUnSuppressFeature);
                Console.WriteLine($"[threadhol_dim] 解除 FlatPattern 抑制: {feat.Name}");
                return 1;
            }
            catch
            {
                return 0;
            }
        }

        static bool EdgeBelongsToBody(Edge edge, Body2 body)
        {
            if (edge == null || body == null)
                return false;

            foreach (Face adj in EnumerateEdgeAdjacentFaces(edge))
            {
                Body2? owner = null;
                try
                {
                    owner = adj.GetBody() as Body2;
                }
                catch
                {
                    owner = null;
                }

                if (owner != null && ReferenceEquals(owner, body))
                    return true;
            }

            return false;
        }

        static bool EdgeBelongsToAnyBody(Edge edge, IReadOnlyList<Body2> bodies)
        {
            if (edge == null || bodies == null || bodies.Count == 0)
                return false;

            foreach (Body2 body in bodies)
            {
                if (EdgeBelongsToBody(edge, body))
                    return true;
            }

            return false;
        }

        static IEnumerable<Edge> EnumerateBodyNearFullCircleEdges(Body2 body)
        {
            object? facesObj = null;
            try
            {
                facesObj = body.GetFaces();
            }
            catch
            {
                yield break;
            }

            if (facesObj is not object[] faces)
                yield break;

            foreach (object fo in faces)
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
                    if (eo is Edge edge && IsNearFullCircleEdge(edge, out _))
                        yield return edge;
                }
            }
        }

        static Feature? TryFaceGetFeature(Face face)
        {
            if (face == null)
                return null;
            try
            {
                return face.GetFeature() as Feature;
            }
            catch
            {
                return null;
            }
        }

        static bool IsPlainCutLikeFeatureType(string? typeName2)
        {
            if (string.IsNullOrWhiteSpace(typeName2))
                return false;
            return string.Equals(typeName2, "Cut", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName2, "ICE", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>邻面 GetFeature 明确为普通切除时返回 true（用于排除非攻牙孔）。</summary>
        static bool EdgeOwnedByPlainCutLikeFeature(Edge edge)
        {
            foreach (Face adj in EnumerateEdgeAdjacentFaces(edge))
            {
                Feature? faceFeat = TryFaceGetFeature(adj);
                if (faceFeat == null)
                    continue;

                string tn;
                try
                {
                    tn = faceFeat.GetTypeName2() ?? "";
                }
                catch
                {
                    continue;
                }

                if (IsPlainCutLikeFeatureType(tn))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 展开 body 圆边与 expectedFeat 的关联：GetFeature / body 特征链 / 特征子树含边或共享邻面。
        /// FlatPattern 展开后 GetFeature 常回到 FlatPattern 而非 HoleWzd，故需子树回退。
        /// </summary>
        static bool EdgeAssociatedWithExpectedHoleFeature(
            ModelDoc2 partModel,
            Edge edge,
            Feature expectedFeat,
            List<Feature> candidates)
        {
            if (TryResolveHoleLikeOwnerForExpectedFeature(
                    partModel, edge, expectedFeat, candidates, out _))
            {
                return true;
            }

            if (FeatureSubtreeContainsEdge(partModel, expectedFeat, edge))
                return true;

            if (FeatureSubtreeSharesAdjacentFace(partModel, expectedFeat, edge))
                return true;

            return false;
        }

        static bool FeatureMatchesExpectedHoleFeature(Feature expected, Feature resolved)
        {
            if (expected == null || resolved == null)
                return false;
            if (ReferenceEquals(expected, resolved))
                return true;
            if (FeatureSubtreeContainsFeature(expected, resolved))
                return true;
            if (FeatureSubtreeContainsFeature(resolved, expected))
                return true;
            return false;
        }

        /// <summary>
        /// 展开 body 圆边 → 邻面 <see cref="Face.GetFeature"/>（或 body 特征链回退）→ 仅接受孔向导类且在 candidates 内、且匹配 expectedFeat。
        /// </summary>
        static bool TryResolveHoleLikeOwnerForExpectedFeature(
            ModelDoc2 partModel,
            Edge edge,
            Feature expectedFeat,
            List<Feature> candidates,
            out Feature? owner)
        {
            owner = null;
            if (edge == null || expectedFeat == null || candidates == null || candidates.Count == 0)
                return false;

            foreach (Face adj in EnumerateEdgeAdjacentFaces(edge))
            {
                Feature? faceFeat = TryFaceGetFeature(adj);
                if (faceFeat == null)
                    continue;

                if (!TryAcceptHoleLikeOwnerFromBodyFeature(faceFeat, expectedFeat, candidates, out owner))
                    continue;

                return true;
            }

            foreach (Face adj in EnumerateEdgeAdjacentFaces(edge))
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

                    if (!TryAcceptHoleLikeOwnerFromBodyFeature(bf, expectedFeat, candidates, out owner))
                        continue;

                    return true;
                }
            }

            return false;
        }

        static bool TryAcceptHoleLikeOwnerFromBodyFeature(
            Feature bodyFeat,
            Feature expectedFeat,
            List<Feature> candidates,
            out Feature? owner)
        {
            owner = null;
            var mapped = MapBodyFeatureToThreadCandidate(bodyFeat, candidates);
            if (mapped == null)
                return false;

            var resolved = ResolveHoleLikeOwnerForThreadMatch(mapped, candidates) ?? mapped;
            if (!IsHoleLikeThreadSourceFeature(resolved))
                return false;
            if (!FeatureMatchesExpectedHoleFeature(expectedFeat, resolved))
                return false;

            owner = resolved;
            return true;
        }

        static Edge? TryFindHoleCircleOnFlatPatternBodies(
            ModelDoc2 partModel,
            IReadOnlyList<Body2> flatBodies,
            Feature expectedFeat,
            List<Feature> candidates,
            string? callout,
            IEnumerable<Edge> featureEdgesHint)
        {
            if (flatBodies == null || flatBodies.Count == 0)
                return null;

            // 来自 expectedFeat 收集的 hint：在展开 body 上即采纳（展开后 GetFeature 不可靠）
            foreach (Edge hint in featureEdgesHint)
            {
                if (!IsNearFullCircleEdge(hint, out _))
                    continue;
                if (EdgeBelongsToAnyBody(hint, flatBodies))
                    return hint;
            }

            if (!IsHoleLikeThreadSourceFeature(expectedFeat))
                return null;

            double? expectedR = null;
            if (!string.IsNullOrWhiteSpace(callout)
                && TryGetTapDrillRadiusMFromCallout(callout, out var rM))
            {
                expectedR = rM;
            }

            Edge? best = null;
            double bestScore = double.MaxValue;

            foreach (Body2 body in flatBodies)
            {
                foreach (Edge edge in EnumerateBodyNearFullCircleEdges(body))
                {
                    if (!EdgeBelongsToBody(edge, body))
                        continue;
                    if (!EdgeAssociatedWithExpectedHoleFeature(
                            partModel, edge, expectedFeat, candidates))
                    {
                        continue;
                    }

                    double score = 0;
                    if (expectedR.HasValue)
                    {
                        if (!TryGetCircleCenterRadiusM(edge, out _, out _, out _, out var er))
                            continue;

                        double radTol = Math.Max(CircleRadiusAbsTolM, expectedR.Value * CircleRadiusRelTol);
                        if (Math.Abs(er - expectedR.Value) > radTol)
                            continue;

                        score = Math.Abs(er - expectedR.Value);
                    }

                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = edge;
                    }
                }
            }

            if (best != null || !expectedR.HasValue)
                return best;

            // 特征关联均失败时：半径匹配 + 排除 GetFeature 为 Cut/ICE 的圆（避免误选普通孔）
            bestScore = double.MaxValue;
            foreach (Body2 body in flatBodies)
            {
                foreach (Edge edge in EnumerateBodyNearFullCircleEdges(body))
                {
                    if (!EdgeBelongsToBody(edge, body))
                        continue;
                    if (EdgeOwnedByPlainCutLikeFeature(edge))
                        continue;
                    if (!TryGetCircleCenterRadiusM(edge, out _, out _, out _, out var er))
                        continue;

                    double radTol = Math.Max(CircleRadiusAbsTolM, expectedR.Value * CircleRadiusRelTol);
                    if (Math.Abs(er - expectedR.Value) > radTol)
                        continue;

                    double score = Math.Abs(er - expectedR.Value);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = edge;
                    }
                }
            }

            return best;
        }

        static List<(Edge ModelEdge, string? ThreadCalloutDisplay)> BuildThreadHoleCircleDimTargetsForFlatPattern(
            ModelDoc2 partModel,
            List<Feature> candidates,
            IReadOnlyList<Body2> flatBodies)
        {
            if (flatBodies == null || flatBodies.Count == 0)
            {
                Console.WriteLine("[threadhol_dim] 未找到 SheetMetal+FlatPattern 展开实体，回退特征面圆边");
                return BuildThreadHoleCircleDimTargets(partModel, candidates);
            }

            bool anyHoleLike = false;
            foreach (var f in candidates)
            {
                if (IsHoleLikeThreadSourceFeature(f))
                {
                    anyHoleLike = true;
                    break;
                }
            }

            var seenHoleCallout = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pairs = new List<(Edge e, string? c)>();

            foreach (var feat in candidates)
            {
                if (anyHoleLike && IsCosmeticThreadType(feat))
                    continue;

                var edges = new List<Edge>();
                CollectThreadHoleCircleEdgesFromFeature(partModel, feat, edges);

                string? callout = ReplaceHoleWizardDiameterTextWithThreadLabel
                    ? TryParseThreadCalloutFromHoleLikeFeature(feat)
                    : null;

                if (IsHoleLikeThreadSourceFeature(feat) && !string.IsNullOrWhiteSpace(callout))
                {
                    if (seenHoleCallout.Contains(callout))
                        continue;
                    seenHoleCallout.Add(callout);
                }

                Edge? pick = null;
                foreach (var e in edges)
                {
                    if (!IsNearFullCircleEdge(e, out _))
                        continue;
                    if (EdgeBelongsToAnyBody(e, flatBodies))
                    {
                        pick = e;
                        break;
                    }
                }

                pick ??= TryFindHoleCircleOnFlatPatternBodies(
                    partModel, flatBodies, feat, candidates, callout, edges);
                if (pick == null)
                {
                    ThdLogVerbose(
                        $"[threadhol_dim] 展开实体上未找到孔圆边: {feat.GetTypeName2()}·{feat.Name}"
                        + (string.IsNullOrWhiteSpace(callout) ? "" : $" ({callout})"));
                    continue;
                }

                if (!EdgeBelongsToAnyBody(pick, flatBodies))
                {
                    Console.WriteLine(
                        $"[threadhol_dim] 警告：孔圆边不在 FlatPattern 实体上: {feat.Name}");
                }

                string? threadDisplay = callout;
                if (IsHoleLikeThreadSourceFeature(feat) && !string.IsNullOrWhiteSpace(callout))
                {
                    int qty = CountHoleQuantityFromDecorativeCosmeticThreadLine(feat, candidates);
                    if (qty > 1)
                        threadDisplay = $"{qty}-{callout}";
                }

                pairs.Add((pick, threadDisplay));
            }

            var merged = new List<(Edge ModelEdge, string? ThreadCalloutDisplay)>();
            foreach (var (e, c) in pairs)
            {
                int idx = -1;
                for (int i = 0; i < merged.Count; i++)
                {
                    if (ReferenceEquals(merged[i].ModelEdge, e))
                    {
                        idx = i;
                        break;
                    }
                }

                if (idx < 0)
                {
                    merged.Add((e, c));
                    continue;
                }

                if (c != null && merged[idx].ThreadCalloutDisplay == null)
                    merged[idx] = (e, c);
            }

            return merged;
        }
    }
}
