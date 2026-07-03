using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 选中工程图视图：在模型 3D 坐标中检查圆孔/圆弧圆心到折弯中心线距离。
    /// 攻牙圆孔要求 &gt; 2×板厚 + 圆半径；非攻牙圆孔要求 &gt; 2×板厚 + ½圆半径；圆弧仍用 2×板厚 + 圆半径。
    /// 折弯中心线取折弯前（折叠配置）OneBend 圆柱轴线，不用平板型式草图坐标。
    /// <see cref="View.GetBendLines"/> 仅作对照日志。
    /// </summary>
    public static class selected_view_arc_bend_clearance
    {
        const double MinClearanceThicknessFactor = 2.0;
        const double MinClearanceRadiusFactorTap = 1.0;
        const double MinClearanceRadiusFactorPlainHole = 0.5;
        static readonly Regex ThreadCalloutInFeatureName = new(
            @"\b(M\s*[\d.]+(?:\s*[x×]\s*[\d.]+)?)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        const double MinCircleEdgeParamSpanRad = 0.08;
        const double BendLineCoincidentTolM = 0.00005;
        const double CircleDedupeCenterTolM = 0.00035;
        const double CircleDedupeRadiusRelTol = 0.004;
        const double NearFullCircleParamSpanRad = 5.5;
        const int MaxSubFeatureWalkSteps = 100_000;
        const bool ArcBendClearanceVerboseLog = false;

        static readonly Dictionary<string, int> SkipArcCounts = new(StringComparer.Ordinal);

        static void ArcLogVerbose(string message)
        {
            if (ArcBendClearanceVerboseLog)
            {
                Console.WriteLine(message);
            }
        }

        static void ResetSkipArcCounts() => SkipArcCounts.Clear();

        static void RecordSkippedArc(string skipReason, double radiusM, double spanRad)
        {
            if (!SkipArcCounts.TryGetValue(skipReason, out int count))
            {
                SkipArcCounts[skipReason] = 1;
            }
            else
            {
                SkipArcCounts[skipReason] = count + 1;
            }

            ArcLogVerbose(
                $"[arc_bend_clearance] 跳过{skipReason} R={radiusM * 1000:F2} mm span={spanRad:F2} rad");
        }

        static void LogSkippedArcSummary()
        {
            if (SkipArcCounts.Count == 0)
            {
                return;
            }

            foreach (var entry in SkipArcCounts)
            {
                Console.WriteLine($"[arc_bend_clearance] 跳过{entry.Key} {entry.Value} 处");
            }
        }

        sealed class ModelSegment3D
        {
            public double[] P0 = Array.Empty<double>();
            public double[] P1 = Array.Empty<double>();
        }

        sealed class BendRefInfo
        {
            public string FullName = string.Empty;
            public double[] AxisCenter = Array.Empty<double>();
            public double[] AxisDir = Array.Empty<double>();
            public double[] CenterLineP0 = Array.Empty<double>();
            public double[] CenterLineP1 = Array.Empty<double>();
            public double RadiusM;
            public bool HasAxis;
            public bool HasCenterLineSegment;
        }

        sealed class CircleArcItem
        {
            public double RadiusM;
            public double ParamSpanRad;
            public string Kind = string.Empty;
            public bool IsTapHole;
            /// <summary>孔向导/装饰螺纹等特征名称（如「M5 螺纹孔1」），便于弹窗与 AI 区分规格与特征名。</summary>
            public string FeatureName = string.Empty;
            public double[] CenterModel = Array.Empty<double>();
            public double[] AxisModel = Array.Empty<double>();
        }

        public static void run(SldWorks swApp, ModelDoc2 swModel)
        {
            try
            {
                if (swModel == null)
                {
                    Console.WriteLine("[arc_bend_clearance] 错误：没有活动文档。");
                    return;
                }

                if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    BridgeAutomationContext.NotifyUser(swApp,"当前文档不是工程图。");
                    return;
                }

                var selMgr = (SelectionMgr)swModel.SelectionManager;
                if (selMgr == null || selMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
                {
                    BridgeAutomationContext.NotifyUser(swApp,"请先选中一个工程图视图（建议平板型式/展开视图）。");
                    return;
                }

                var view = selMgr.GetSelectedObject6(1, -1) as View;
                if (view == null)
                {
                    BridgeAutomationContext.NotifyUser(swApp,"无法获取选中视图。");
                    return;
                }

                runForView(swApp, swModel, view);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] 失败：{ex.Message}");
                BridgeAutomationContext.NotifyUser(swApp, $"圆弧折弯距检查失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 在零件模型 3D 坐标中检查圆孔/圆弧到折弯距离（new_drw 出图前自动执行；仅违规弹窗）。
        /// 返回 true 表示存在间距不足（可能拉孔）。
        /// </summary>
        public static bool runForPart(SldWorks swApp, ModelDoc2 partModel)
        {
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            double thicknessMm = get_thickness.run(partModel);
            if (thicknessMm <= 1e-6)
            {
                Console.WriteLine("[arc_bend_clearance] 跳过：无法读取板厚");
                return false;
            }

            Console.WriteLine(
                $"[arc_bend_clearance] 零件「{partModel.GetTitle()}」板厚={thicknessMm:F2} mm，"
                + "圆心距折弯：攻牙圆孔>2×板厚+圆R，非攻牙圆孔>2×板厚+½圆R，圆弧>2×板厚+圆R");

            var partDoc = (PartDoc)partModel;
            string foldedCfg = TryResolveFoldedConfigurationName(partModel);
            List<BendRefInfo> bendRefs;
            using (new PartConfigurationScope(partModel, foldedCfg))
            {
                bendRefs = CollectNamedBendRefsFromPart(partModel, partDoc);
            }

            if (bendRefs.Count == 0)
            {
                Console.WriteLine("[arc_bend_clearance] 跳过：零件未读到 OneBend 折弯");
                return false;
            }

            ResetSkipArcCounts();
            LogNamedBendRefs(bendRefs);

            var distanceRefs = BuildDistanceRefs(bendRefs, new List<ModelSegment3D>());
            var filletFaces = BuildFilletFeatureFaces(partModel, partDoc);
            var tapHoleCenterKeys = BuildTapHoleCenterKeyToFeatureName(partModel, partDoc);
            var arcs = CollectCircleArcItemsFromPart(partDoc, distanceRefs, filletFaces, tapHoleCenterKeys);
            LogSkippedArcSummary();
            if (arcs.Count == 0)
            {
                Console.WriteLine("[arc_bend_clearance] 跳过：零件未找到圆弧或圆孔边");
                return false;
            }

            return CheckArcClearanceAndNotify(swApp, thicknessMm, arcs, distanceRefs, reportPass: false);
        }

        /// <summary>工程图 sheet 左上角插入「可能拉孔」注释。</summary>
        public static void InsertPullHoleDrawingNote(SldWorks swApp, ModelDoc2 drawingDoc)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            drawing_process_flow.InsertArcPullHoleWarningNote(drawingDoc);
            Console.WriteLine("[arc_bend_clearance] 已在工程图左上角插入「可能拉孔」注释");
        }

        public static void runForView(SldWorks swApp, ModelDoc2 swModel, View view)
        {
            if (view == null)
            {
                return;
            }

            var partModel = view.ReferencedDocument as ModelDoc2;
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                BridgeAutomationContext.NotifyUser(swApp,"视图未关联零件，无法读取板厚。");
                return;
            }

            double thicknessMm = get_thickness.run(partModel);
            if (thicknessMm <= 1e-6)
            {
                BridgeAutomationContext.NotifyUser(swApp,"无法读取板厚，请先确认零件钣金厚度或自定义属性。");
                return;
            }

            Console.WriteLine(
                $"[arc_bend_clearance] 视图「{view.Name}」板厚={thicknessMm:F2} mm，"
                + "圆心距折弯：攻牙圆孔>2×板厚+圆R，非攻牙圆孔>2×板厚+½圆R，圆弧>2×板厚+圆R");

            using (ActivateViewReferencedPartConfiguration(partModel, view))
            {
                var partDoc = (PartDoc)partModel;
                string foldedCfg = TryResolveFoldedConfigurationName(partModel);
                List<BendRefInfo> bendRefs;
                using (new PartConfigurationScope(partModel, foldedCfg))
                {
                    bendRefs = CollectNamedBendRefsFromPart(partModel, partDoc);
                }

                var viewBendLines = CollectBendLineSegmentsModel3D(swApp, view);

                if (bendRefs.Count == 0 && viewBendLines.Count == 0)
                {
                    BridgeAutomationContext.NotifyUser(swApp,
                        "未读取到折弯：请确认视图引用钣金零件，且零件特征树含 OneBend，或工程图已显示折弯线。");
                    return;
                }

                ResetSkipArcCounts();
                LogNamedBendRefs(bendRefs);
                LogViewBendLineRefs(viewBendLines);

                var distanceRefs = BuildDistanceRefs(bendRefs, viewBendLines);
                var filletFaces = BuildFilletFeatureFaces(partModel, partDoc);
                var tapHoleCenterKeys = BuildTapHoleCenterKeyToFeatureName(partModel, partDoc);

                var arcs = CollectCircleArcItems(swApp, view, distanceRefs, filletFaces, tapHoleCenterKeys);
                LogSkippedArcSummary();
                if (arcs.Count == 0)
                {
                    BridgeAutomationContext.NotifyUser(swApp,"视图中未找到圆弧或圆线段。");
                    return;
                }

                bool hasViolations = CheckArcClearanceAndNotify(swApp, thicknessMm, arcs, distanceRefs, reportPass: true);
                if (hasViolations)
                {
                    InsertPullHoleDrawingNote(swApp, swModel);
                }
            }
        }

        static bool CheckArcClearanceAndNotify(
            SldWorks swApp,
            double thicknessMm,
            List<CircleArcItem> arcs,
            List<BendRefInfo> distanceRefs,
            bool reportPass)
        {
            Console.WriteLine($"[arc_bend_clearance] 圆弧/圆线段 {arcs.Count} 处");

            var violations = new List<string>();
            var violationByCenter = new Dictionary<string, (double DistMm, string Msg)>(StringComparer.Ordinal);
            foreach (var arc in arcs)
            {
                double centerDistM = MinDistancePointToBendRefs(
                    arc.CenterModel, distanceRefs, out string nearestBendName);
                double holeRadiusMm = arc.RadiusM * 1000.0;
                ResolveClearanceRule(
                    arc,
                    thicknessMm,
                    holeRadiusMm,
                    out double requiredCenterDistMm,
                    out string ruleDesc,
                    out string ruleFormula);
                double requiredCenterDistM = requiredCenterDistMm / 1000.0;
                double centerDistMm = centerDistM * 1000.0;
                string bendHint = string.IsNullOrEmpty(nearestBendName)
                    ? ""
                    : $"（最近折弯「{nearestBendName}」）";
                string tapTag = arc.Kind == "圆孔"
                    ? (arc.IsTapHole ? "攻牙" : "非攻牙")
                    : string.Empty;
                string featureTag = string.IsNullOrWhiteSpace(arc.FeatureName)
                    ? string.Empty
                    : $"特征「{arc.FeatureName}」· ";
                string kindLabel = string.IsNullOrEmpty(tapTag)
                    ? $"{featureTag}{arc.Kind}"
                    : $"{featureTag}{arc.Kind}（{tapTag}）";

                if (ArcBendClearanceVerboseLog)
                {
                    Console.WriteLine($"[arc_bend_clearance] {kindLabel} R={holeRadiusMm:F2} mm");
                    Console.WriteLine(
                        $"[arc_bend_clearance]   圆心 3D C={FormatPointMm(arc.CenterModel)}");
                    Console.WriteLine(
                        $"[arc_bend_clearance]   圆轴线 {FormatAxisParametricMm(arc.CenterModel, arc.AxisModel)}");
                    Console.WriteLine(
                        $"[arc_bend_clearance]   圆心距折弯 {centerDistMm:F2} mm{bendHint}，"
                        + $"要求 > {requiredCenterDistMm:F2} mm"
                        + $"（{ruleFormula}）");
                }
                else if (centerDistM <= requiredCenterDistM + 1e-9)
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance] 违规 {kindLabel} R={holeRadiusMm:F2} mm · "
                        + $"圆心距折弯 {centerDistMm:F2} mm{bendHint} · "
                        + $"要求 > {requiredCenterDistMm:F2} mm（{ruleFormula}）");
                }

                if (centerDistM <= requiredCenterDistM + 1e-9)
                {
                    string centerKey = BuildCircleCenterDedupeKey(
                        arc.CenterModel[0], arc.CenterModel[1], arc.CenterModel[2],
                        arc.RadiusM, arc.AxisModel);
                    string msg =
                        $"  · {kindLabel} R={holeRadiusMm:F2} mm，距「{nearestBendName}」{centerDistMm:F2} mm"
                        + $" ≤ {requiredCenterDistMm:F2} mm（{ruleDesc}），会拉孔";
                    if (!violationByCenter.TryGetValue(centerKey, out var prev)
                        || centerDistMm < prev.DistMm - 1e-6)
                    {
                        violationByCenter[centerKey] = (centerDistMm, msg);
                    }
                }
            }

            foreach (var entry in violationByCenter.Values)
            {
                violations.Add(entry.Msg);
            }

            if (!ArcBendClearanceVerboseLog)
            {
                if (violations.Count > 0)
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance] 间距不足 {violations.Count} 处（共检查 {arcs.Count} 处）");
                }
                else
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance] 检查通过：{arcs.Count} 处圆孔/圆弧均满足间距要求");
                }
            }

            if (violations.Count > 0)
            {
                string preview = string.Join(
                    "\n",
                    violations.Count <= 8 ? violations : violations.GetRange(0, 8));
                if (violations.Count > 8)
                {
                    preview += $"\n… 另有 {violations.Count - 8} 处";
                }

                string msg =
                    $"板厚 {thicknessMm:F2} mm：以下圆心到折弯距离不足，会拉孔：\n"
                    + "（攻牙圆孔>2×板厚+圆R，非攻牙圆孔>2×板厚+½圆R，圆弧>2×板厚+圆R）\n"
                    + preview;
                BridgeAutomationContext.NotifyUserAutoClose(swApp, msg);
                return true;
            }

            if (reportPass)
            {
                BridgeAutomationContext.NotifyUserAutoClose(
                    swApp,
                    $"检查通过：{arcs.Count} 处圆孔/圆弧圆心到最近折弯均满足间距要求。");
            }

            return false;
        }

        static void ResolveClearanceRule(
            CircleArcItem arc,
            double thicknessMm,
            double holeRadiusMm,
            out double requiredCenterDistMm,
            out string ruleDesc,
            out string ruleFormula)
        {
            double radiusFactor;
            if (arc.Kind == "圆孔" && !arc.IsTapHole)
            {
                radiusFactor = MinClearanceRadiusFactorPlainHole;
                ruleDesc = "2×板厚+½圆R";
                ruleFormula =
                    $"2×{thicknessMm:F2}+{holeRadiusMm * radiusFactor:F2}";
            }
            else
            {
                radiusFactor = MinClearanceRadiusFactorTap;
                ruleDesc = arc.IsTapHole ? "2×板厚+圆R（攻牙）" : "2×板厚+圆R";
                ruleFormula = $"2×{thicknessMm:F2}+{holeRadiusMm:F2}";
            }

            requiredCenterDistMm =
                thicknessMm * MinClearanceThicknessFactor + holeRadiusMm * radiusFactor;
        }

        /// <summary>与 benddim 一致：草图局部 → 逆 ModelToSketch → 逆 ModelToView → 模型坐标。</summary>
        static List<ModelSegment3D> CollectBendLineSegmentsModel3D(SldWorks swApp, View view)
        {
            var segments = new List<ModelSegment3D>();
            object? raw;
            try
            {
                raw = view.GetBendLines();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] GetBendLines 异常：{ex.Message}");
                return segments;
            }

            if (raw is not object[] arr || arr.Length == 0)
            {
                return segments;
            }

            Sketch? viewSketch = null;
            try
            {
                viewSketch = (Sketch)view.GetSketch();
            }
            catch
            {
                viewSketch = null;
            }

            if (viewSketch == null)
            {
                Console.WriteLine("[arc_bend_clearance] view.GetSketch() 为空，无法将折弯线变换到模型坐标");
                return segments;
            }

            foreach (object item in arr)
            {
                if (item is not SketchSegment seg || seg is not SketchLine line)
                {
                    continue;
                }

                try
                {
                    var sp0 = line.GetStartPoint2() as SketchPoint;
                    var sp1 = line.GetEndPoint2() as SketchPoint;
                    if (sp0 == null || sp1 == null)
                    {
                        continue;
                    }

                    var sk0 = new[] { sp0.X, sp0.Y, sp0.Z };
                    var sk1 = new[] { sp1.X, sp1.Y, sp1.Z };

                    if (!TrySketchLocalToModelPoint(swApp, view, viewSketch, sk0, out var m0)
                        || !TrySketchLocalToModelPoint(swApp, view, viewSketch, sk1, out var m1)
                        || m0 == null || m1 == null)
                    {
                        continue;
                    }

                    if (Distance3D(m0, m1) < 1e-6)
                    {
                        continue;
                    }

                    segments.Add(new ModelSegment3D { P0 = m0, P1 = m1 });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[arc_bend_clearance] 折弯线段读取失败：{ex.Message}");
                }
            }

            return segments;
        }

        static List<CircleArcItem> CollectCircleArcItems(
            SldWorks swApp,
            View view,
            List<BendRefInfo> distanceRefs,
            HashSet<Face> filletFaces,
            Dictionary<string, string> tapHoleCenterKeys)
        {
            var bestByCenter = new Dictionary<string, CircleArcItem>(StringComparer.Ordinal);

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
                return new List<CircleArcItem>();
            }

            foreach (Component2 comp in comps)
            {
                if (comp == null)
                {
                    continue;
                }

                object[]? edges = null;
                try
                {
                    edges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                }
                catch
                {
                    edges = null;
                }

                if (edges == null)
                {
                    continue;
                }

                foreach (object edgeObj in edges)
                {
                    if (edgeObj is not Edge edge)
                    {
                        continue;
                    }

                    if (!TryParseCircleEdge(edge, out var cp, out var span))
                    {
                        continue;
                    }

                    double radiusM = cp[6];
                    var centerModel = new[] { cp[0], cp[1], cp[2] };
                    var axisModel = new[] { cp[3], cp[4], cp[5] };
                    if (ShouldSkipNonHoleArc(edge, span, radiusM, centerModel, distanceRefs, filletFaces, out string skipReason))
                    {
                        RecordSkippedArc(skipReason, radiusM, span);
                        continue;
                    }

                    string kind = span >= NearFullCircleParamSpanRad ? "圆孔" : "圆弧";
                    string centerKey = BuildCircleCenterDedupeKey(
                        centerModel[0], centerModel[1], centerModel[2], radiusM, axisModel);
                    tapHoleCenterKeys.TryGetValue(centerKey, out string? tapFeatureName);
                    TryKeepCloserCircleByCenter(
                        bestByCenter,
                        new CircleArcItem
                        {
                            RadiusM = radiusM,
                            ParamSpanRad = span,
                            Kind = kind,
                            IsTapHole = tapHoleCenterKeys.ContainsKey(centerKey),
                            FeatureName = tapFeatureName ?? string.Empty,
                            CenterModel = centerModel,
                            AxisModel = axisModel,
                        },
                        distanceRefs);
                }
            }

            return CircleArcItemsFromCenterMap(bestByCenter);
        }

        static List<CircleArcItem> CollectCircleArcItemsFromPart(
            PartDoc partDoc,
            List<BendRefInfo> distanceRefs,
            HashSet<Face> filletFaces,
            Dictionary<string, string> tapHoleCenterKeys)
        {
            var bestByCenter = new Dictionary<string, CircleArcItem>(StringComparer.Ordinal);

            object[]? bodies;
            try
            {
                bodies = (object[]?)partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
            }
            catch
            {
                return new List<CircleArcItem>();
            }

            if (bodies == null || bodies.Length == 0)
            {
                return new List<CircleArcItem>();
            }

            foreach (Body2 body in bodies)
            {
                if (body == null)
                {
                    continue;
                }

                object[]? edges;
                try
                {
                    edges = (object[]?)body.GetEdges();
                }
                catch
                {
                    edges = null;
                }

                if (edges == null)
                {
                    continue;
                }

                foreach (object edgeObj in edges)
                {
                    if (edgeObj is not Edge edge)
                    {
                        continue;
                    }

                    if (!TryParseCircleEdge(edge, out var cp, out var span))
                    {
                        continue;
                    }

                    double radiusM = cp[6];
                    var centerModel = new[] { cp[0], cp[1], cp[2] };
                    var axisModel = new[] { cp[3], cp[4], cp[5] };
                    if (ShouldSkipNonHoleArc(edge, span, radiusM, centerModel, distanceRefs, filletFaces, out string skipReason))
                    {
                        RecordSkippedArc(skipReason, radiusM, span);
                        continue;
                    }

                    string kind = span >= NearFullCircleParamSpanRad ? "圆孔" : "圆弧";
                    string centerKey = BuildCircleCenterDedupeKey(
                        centerModel[0], centerModel[1], centerModel[2], radiusM, axisModel);
                    tapHoleCenterKeys.TryGetValue(centerKey, out string? tapFeatureName);
                    TryKeepCloserCircleByCenter(
                        bestByCenter,
                        new CircleArcItem
                        {
                            RadiusM = radiusM,
                            ParamSpanRad = span,
                            Kind = kind,
                            IsTapHole = tapHoleCenterKeys.ContainsKey(centerKey),
                            FeatureName = tapFeatureName ?? string.Empty,
                            CenterModel = centerModel,
                            AxisModel = axisModel,
                        },
                        distanceRefs);
                }
            }

            return CircleArcItemsFromCenterMap(bestByCenter);
        }

        static bool ShouldSkipNonHoleArc(
            Edge edge,
            double spanRad,
            double radiusM,
            double[] centerModel,
            List<BendRefInfo> distanceRefs,
            HashSet<Face> filletFaces,
            out string skipReason)
        {
            if (IsLikelyBendReliefArc(spanRad, centerModel, distanceRefs))
            {
                skipReason = "折弯圆角弧";
                return true;
            }

            if (IsFilletFeatureArc(edge, spanRad, filletFaces))
            {
                skipReason = "圆角特征弧";
                return true;
            }

            skipReason = string.Empty;
            return false;
        }

        static HashSet<Face> BuildFilletFeatureFaces(ModelDoc2 partModel, PartDoc partDoc)
        {
            var faces = new HashSet<Face>();
            int count = 0;

            try
            {
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    if (body == null)
                    {
                        continue;
                    }

                    object[]? bodyFeatures = (object[]?)body.GetFeatures();
                    if (bodyFeatures == null)
                    {
                        continue;
                    }

                    foreach (object featureObject in bodyFeatures)
                    {
                        if (featureObject is Feature feat)
                        {
                            CollectFilletFeatureFaces(feat, faces, ref count);
                        }
                    }
                }

                int steps = 0;
                Feature? top = (Feature?)partModel.FirstFeature();
                while (top != null && steps < MaxSubFeatureWalkSteps)
                {
                    CollectFilletFeatureFaces(top, faces, ref count);
                    top = (Feature?)top.GetNextFeature();
                    steps++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] 读取圆角特征面失败：{ex.Message}");
            }

            Console.WriteLine($"[arc_bend_clearance] 圆角特征面 {faces.Count} 处（特征节点 {count} 个）");
            return faces;
        }

        static Dictionary<string, string> BuildTapHoleCenterKeyToFeatureName(ModelDoc2 partModel, PartDoc partDoc)
        {
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            int featureCount = 0;

            try
            {
                int steps = 0;
                Feature? top = (Feature?)partModel.FirstFeature();
                while (top != null && steps < MaxSubFeatureWalkSteps)
                {
                    WalkTapHoleFeatureSubtree(partModel, top, keys, ref featureCount, ref steps);
                    top = (Feature?)top.GetNextFeature();
                    steps++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] 读取攻牙孔特征失败：{ex.Message}");
            }

            Console.WriteLine($"[arc_bend_clearance] 攻牙圆孔 {keys.Count} 处（特征节点 {featureCount} 个）");
            return keys;
        }

        static void WalkTapHoleFeatureSubtree(
            ModelDoc2 partModel,
            Feature node,
            Dictionary<string, string> sink,
            ref int featureCount,
            ref int steps)
        {
            if (node == null || steps >= MaxSubFeatureWalkSteps)
            {
                return;
            }

            steps++;
            if (IsTapHoleFeature(partModel, node))
            {
                featureCount++;
                CollectTapHoleCenterKeysFromFeature(partModel, node, sink);
            }

            Feature? sub = (Feature?)node.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                WalkTapHoleFeatureSubtree(partModel, sub, sink, ref featureCount, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        static bool IsTapHoleFeature(ModelDoc2 partModel, Feature feat)
        {
            if (feat == null)
            {
                return false;
            }

            string tn;
            try
            {
                tn = feat.GetTypeName2() ?? string.Empty;
            }
            catch
            {
                return false;
            }

            if (string.Equals(tn, "CosmeticThread", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(tn, "HoleWzd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tn, "AdvHole", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tn, "AdvancedHole", StringComparison.OrdinalIgnoreCase))
            {
                return IsThreadedHoleWizardFeature(feat);
            }

            return string.Equals(tn, "Thread", StringComparison.OrdinalIgnoreCase)
                || tn.IndexOf("thread", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsThreadedHoleWizardFeature(Feature feat)
        {
            string name;
            try
            {
                name = feat.Name ?? string.Empty;
            }
            catch
            {
                name = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(name) && ThreadCalloutInFeatureName.IsMatch(name))
            {
                return true;
            }

            if (feat.GetDefinition() is not WizardHoleFeatureData2 data)
            {
                return false;
            }

            try
            {
                return data.TapDrillDepth > 1e-12
                    || data.ThreadDepth > 1e-12
                    || data.ThruTapDrillDepth > 1e-12
                    || data.TapDrillDiameter > 1e-12
                    || data.ThruTapDrillDiameter > 1e-12;
            }
            catch
            {
                return false;
            }
        }

        static void CollectTapHoleCenterKeysFromFeature(
            ModelDoc2 partModel,
            Feature feat,
            Dictionary<string, string> sink)
        {
            string featureName;
            try
            {
                featureName = feat.Name ?? string.Empty;
            }
            catch
            {
                featureName = string.Empty;
            }

            string tn;
            try
            {
                tn = feat.GetTypeName2() ?? string.Empty;
            }
            catch
            {
                tn = string.Empty;
            }

            if (string.Equals(tn, "CosmeticThread", StringComparison.OrdinalIgnoreCase))
            {
                TryAddTapHoleCenterKeyFromCosmeticThread(partModel, feat, sink, featureName);
                return;
            }

            foreach (Face face in EnumerateFeatureFaces(feat))
            {
                object? edgesObj;
                try
                {
                    edgesObj = face.GetEdges();
                }
                catch
                {
                    continue;
                }

                if (edgesObj is not object[] edgeArr)
                {
                    continue;
                }

                foreach (object? edgeObj in edgeArr)
                {
                    if (edgeObj is Edge edge)
                    {
                        TryAddTapHoleCenterKey(sink, edge, featureName);
                    }
                }
            }
        }

        static void TryAddTapHoleCenterKeyFromCosmeticThread(
            ModelDoc2 partModel,
            Feature feat,
            Dictionary<string, string> sink,
            string featureName)
        {
            object? defObj;
            try
            {
                defObj = feat.GetDefinition();
            }
            catch
            {
                return;
            }

            if (defObj is not CosmeticThreadFeatureData ctData)
            {
                return;
            }

            Edge? edge = TryGetCosmeticThreadAttachmentEdge(partModel, ctData);
            if (edge != null)
            {
                TryAddTapHoleCenterKey(sink, edge, featureName);
            }
        }

        static Edge? TryGetCosmeticThreadAttachmentEdge(ModelDoc2 partModel, CosmeticThreadFeatureData ctData)
        {
            try
            {
                var edge = ctData.Edge;
                if (edge != null)
                {
                    return edge;
                }
            }
            catch
            {
                // 部分版本需 AccessSelections 后才可读 Edge
            }

            try
            {
                try
                {
                    partModel.ClearSelection2(true);
                }
                catch
                {
                    // ignored
                }

                if (!ctData.AccessSelections(partModel, null))
                {
                    return null;
                }

                try
                {
                    return ctData.Edge;
                }
                finally
                {
                    try
                    {
                        ctData.ReleaseSelectionAccess();
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        static void TryAddTapHoleCenterKey(Dictionary<string, string> sink, Edge edge, string featureName)
        {
            if (!TryParseCircleEdge(edge, out var cp, out var span)
                || span < NearFullCircleParamSpanRad)
            {
                return;
            }

            string key = BuildCircleCenterDedupeKey(
                cp[0], cp[1], cp[2], cp[6], new[] { cp[3], cp[4], cp[5] });
            if (string.IsNullOrWhiteSpace(featureName))
            {
                if (!sink.ContainsKey(key))
                    sink[key] = string.Empty;
                return;
            }

            sink[key] = featureName.Trim();
        }

        static void CollectFilletFeatureFaces(Feature feat, HashSet<Face> sink, ref int featureCount)
        {
            if (feat == null)
            {
                return;
            }

            int steps = 0;
            WalkFilletFeatureSubtree(feat, sink, ref featureCount, ref steps);
        }

        static void WalkFilletFeatureSubtree(
            Feature node,
            HashSet<Face> sink,
            ref int featureCount,
            ref int steps)
        {
            if (node == null || steps >= MaxSubFeatureWalkSteps)
            {
                return;
            }

            steps++;
            if (IsFilletLikeFeature(node))
            {
                featureCount++;
                foreach (Face face in EnumerateFeatureFaces(node))
                {
                    sink.Add(face);
                }
            }

            Feature? sub = (Feature?)node.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                WalkFilletFeatureSubtree(sub, sink, ref featureCount, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        static bool IsFilletLikeFeature(Feature feat)
        {
            string type1 = string.Empty;
            string type2 = string.Empty;
            try
            {
                type1 = feat.GetTypeName() ?? string.Empty;
                type2 = feat.GetTypeName2() ?? string.Empty;
            }
            catch
            {
                return false;
            }

            return IsFilletLikeFeatureType(type1) || IsFilletLikeFeatureType(type2);
        }

        static bool IsFilletLikeFeatureType(string typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return false;
            }

            return string.Equals(typeName, "Fillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "AdvFillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "VarFillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "FaceFillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "ConstRadiusFillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "SimpleFillet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "FullRoundFillet", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>仅当圆弧邻接面属于特征树中的 Fillet 类特征时跳过；切除/造型圆弧不在此列。</summary>
        static bool IsFilletFeatureArc(Edge edge, double spanRad, HashSet<Face> filletFaces)
        {
            if (spanRad >= NearFullCircleParamSpanRad)
            {
                return false;
            }

            return IsEdgeOnFilletFeatureFace(edge, filletFaces);
        }

        static bool IsEdgeOnFilletFeatureFace(Edge edge, HashSet<Face> filletFaces)
        {
            if (filletFaces.Count == 0)
            {
                return false;
            }

            object[]? adjFaces;
            try
            {
                adjFaces = (object[]?)edge.GetTwoAdjacentFaces();
            }
            catch
            {
                return false;
            }

            if (adjFaces == null)
            {
                return false;
            }

            foreach (object faceObj in adjFaces)
            {
                if (faceObj is Face face && filletFaces.Contains(face))
                {
                    return true;
                }
            }

            return false;
        }

        static bool TryParseCircleEdge(Edge edge, out double[] cp, out double span)
        {
            cp = Array.Empty<double>();
            span = 0;
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                {
                    return false;
                }

                cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7 || cp[6] <= 1e-9)
                {
                    return false;
                }

                curve.GetEndParams(out var t0, out var t1, out _, out _);
                span = Math.Abs(t1 - t0);
                return span >= MinCircleEdgeParamSpanRad;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>沿圆轴线投影后的圆心 + 半径，通孔上下两面边视为同一圆心。</summary>
        static string BuildCircleCenterDedupeKey(
            double cx, double cy, double cz, double r, double[] axisModel)
        {
            double ax = axisModel.Length > 0 ? axisModel[0] : 0;
            double ay = axisModel.Length > 1 ? axisModel[1] : 0;
            double az = axisModel.Length > 2 ? axisModel[2] : 0;
            double lenSq = ax * ax + ay * ay + az * az;
            double px = cx;
            double py = cy;
            double pz = cz;
            if (lenSq > 1e-18)
            {
                double dot = (cx * ax + cy * ay + cz * az) / lenSq;
                px = cx - dot * ax;
                py = cy - dot * ay;
                pz = cz - dot * az;
            }

            double cTol = CircleDedupeCenterTolM;
            double rTol = Math.Max(1e-6, r * CircleDedupeRadiusRelTol);
            long qx = (long)Math.Round(px / cTol);
            long qy = (long)Math.Round(py / cTol);
            long qz = (long)Math.Round(pz / cTol);
            long qr = (long)Math.Round(r / rTol);
            return $"{qx}:{qy}:{qz}:{qr}";
        }

        static void TryKeepCloserCircleByCenter(
            Dictionary<string, CircleArcItem> bestByCenter,
            CircleArcItem candidate,
            List<BendRefInfo> distanceRefs)
        {
            string centerKey = BuildCircleCenterDedupeKey(
                candidate.CenterModel[0],
                candidate.CenterModel[1],
                candidate.CenterModel[2],
                candidate.RadiusM,
                candidate.AxisModel);
            if (bestByCenter.TryGetValue(centerKey, out var existing)
                && !IsCloserToBends(candidate, existing, distanceRefs))
            {
                if (candidate.IsTapHole)
                {
                    existing.IsTapHole = true;
                }

                return;
            }

            bestByCenter[centerKey] = candidate;
        }

        static bool IsCloserToBends(
            CircleArcItem candidate,
            CircleArcItem existing,
            List<BendRefInfo> distanceRefs)
        {
            double dNew = MinDistancePointToBendRefs(candidate.CenterModel, distanceRefs, out _);
            double dOld = MinDistancePointToBendRefs(existing.CenterModel, distanceRefs, out _);
            return dNew < dOld - 1e-9;
        }

        static List<CircleArcItem> CircleArcItemsFromCenterMap(
            Dictionary<string, CircleArcItem> bestByCenter)
        {
            var items = new List<CircleArcItem>(bestByCenter.Count);
            foreach (var entry in bestByCenter.Values)
            {
                items.Add(entry);
            }

            return items;
        }

        static bool IsLikelyBendReliefArc(double spanRad, double[] centerModel, List<BendRefInfo> distanceRefs)
        {
            if (spanRad >= NearFullCircleParamSpanRad)
            {
                return false;
            }

            double d = MinDistancePointToBendRefs(centerModel, distanceRefs, out _);
            return d <= BendLineCoincidentTolM;
        }

        static List<BendRefInfo> BuildDistanceRefs(List<BendRefInfo> bendRefs, List<ModelSegment3D> viewBendLines)
        {
            if (bendRefs.Count > 0)
            {
                return bendRefs;
            }

            var fallback = new List<BendRefInfo>();
            for (int i = 0; i < viewBendLines.Count; i++)
            {
                var seg = viewBendLines[i];
                fallback.Add(new BendRefInfo
                {
                    FullName = $"工程图折弯线#{i + 1}",
                    HasCenterLineSegment = true,
                    CenterLineP0 = seg.P0,
                    CenterLineP1 = seg.P1,
                });
            }

            return fallback;
        }

        static double MinDistancePointToBendRefs(
            double[] point,
            List<BendRefInfo> bendRefs,
            out string nearestBendName)
        {
            nearestBendName = string.Empty;
            double best = double.MaxValue;
            foreach (var br in bendRefs)
            {
                double d = MinDistancePointToSingleBendRef(point, br);
                if (d < best)
                {
                    best = d;
                    nearestBendName = br.FullName;
                }
            }

            return best;
        }

        static double MinDistancePointToSingleBendRef(double[] point, BendRefInfo br)
        {
            if (br.HasAxis)
            {
                return PointToLineDistance3D(point, br.AxisCenter, br.AxisDir);
            }

            if (br.HasCenterLineSegment)
            {
                return PointToSegmentDistance3D(point, br.CenterLineP0, br.CenterLineP1);
            }

            return double.MaxValue;
        }

        static double MinDistancePointToSegments3D(
            double[] point,
            List<ModelSegment3D> segments,
            out int bestSegmentIndex)
        {
            bestSegmentIndex = -1;
            double best = double.MaxValue;
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                double d = PointToSegmentDistance3D(point, seg.P0, seg.P1);
                if (d < best)
                {
                    best = d;
                    bestSegmentIndex = i;
                }
            }

            return best;
        }

        static double PointToLineDistance3D(double[] p, double[] linePoint, double[] lineDir)
        {
            double dx = lineDir[0];
            double dy = lineDir[1];
            double dz = lineDir[2];
            double lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq < 1e-18)
            {
                return Distance3D(p, linePoint);
            }

            double vx = p[0] - linePoint[0];
            double vy = p[1] - linePoint[1];
            double vz = p[2] - linePoint[2];
            double t = (vx * dx + vy * dy + vz * dz) / lenSq;
            var q = new[]
            {
                linePoint[0] + t * dx,
                linePoint[1] + t * dy,
                linePoint[2] + t * dz,
            };
            return Distance3D(p, q);
        }

        static bool TrySketchLocalToModelPoint(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            double[] sketchLocal3,
            out double[]? model3)
        {
            model3 = null;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(sketchLocal3);
                if (mp == null)
                {
                    return false;
                }

                var skInv = (MathTransform)sketch.ModelToSketchTransform.Inverse();
                mp = (MathPoint)mp.MultiplyTransform(skInv);
                var viewInv = (MathTransform)view.ModelToViewTransform.Inverse();
                mp = (MathPoint)mp.MultiplyTransform(viewInv);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                {
                    return false;
                }

                model3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        static double PointToSegmentDistance3D(double[] p, double[] a, double[] b)
        {
            double dx = b[0] - a[0];
            double dy = b[1] - a[1];
            double dz = b[2] - a[2];
            double lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq < 1e-18)
            {
                return Distance3D(p, a);
            }

            double t = ((p[0] - a[0]) * dx + (p[1] - a[1]) * dy + (p[2] - a[2]) * dz) / lenSq;
            if (t < 0.0)
            {
                t = 0.0;
            }
            else if (t > 1.0)
            {
                t = 1.0;
            }

            var q = new[]
            {
                a[0] + t * dx,
                a[1] + t * dy,
                a[2] + t * dz,
            };
            return Distance3D(p, q);
        }

        static double Distance3D(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        static void LogNamedBendRefs(List<BendRefInfo> bendRefs)
        {
            if (bendRefs.Count == 0)
            {
                Console.WriteLine("[arc_bend_clearance] 零件特征树未读到 OneBend 折弯（将回退工程图折弯线）");
                return;
            }

            Console.WriteLine($"[arc_bend_clearance] 零件 OneBend 折弯 {bendRefs.Count} 处（折弯前 3D 中心线）");
            if (!ArcBendClearanceVerboseLog)
            {
                return;
            }

            foreach (var br in bendRefs)
            {
                if (br.HasAxis)
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance]   折弯「{br.FullName}」圆柱 R={br.RadiusM * 1000:F2} mm "
                        + $"轴心 {FormatPointMm(br.AxisCenter)}");
                    Console.WriteLine(
                        $"[arc_bend_clearance]     轴线 {FormatAxisParametricMm(br.AxisCenter, br.AxisDir)}");
                    if (br.HasCenterLineSegment)
                    {
                        Console.WriteLine(
                            $"[arc_bend_clearance]     中心线段 "
                            + FormatPointMm(br.CenterLineP0) + " → " + FormatPointMm(br.CenterLineP1));
                        Console.WriteLine(
                            $"[arc_bend_clearance]       参数式 "
                            + FormatSegmentParametricMm(br.CenterLineP0, br.CenterLineP1));
                    }
                }
                else
                {
                    Console.WriteLine($"[arc_bend_clearance]   折弯「{br.FullName}」未读到折弯前圆柱轴线");
                }
            }
        }

        static void LogViewBendLineRefs(List<ModelSegment3D> viewBendLines)
        {
            if (viewBendLines.Count == 0)
            {
                return;
            }

            Console.WriteLine(
                $"[arc_bend_clearance] 工程图 GetBendLines 对照 {viewBendLines.Count} 条（模型 3D，不参与主判定）");
            if (!ArcBendClearanceVerboseLog)
            {
                return;
            }

            for (int i = 0; i < viewBendLines.Count; i++)
            {
                var seg = viewBendLines[i];
                Console.WriteLine(
                    $"[arc_bend_clearance]   对照折弯线#{i + 1} "
                    + FormatPointMm(seg.P0) + " → " + FormatPointMm(seg.P1));
                Console.WriteLine(
                    $"[arc_bend_clearance]     参数式 {FormatSegmentParametricMm(seg.P0, seg.P1)}");
            }
        }

        static string TryResolveFoldedConfigurationName(ModelDoc2 partModel)
        {
            string activeName = string.Empty;
            try
            {
                activeName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? string.Empty;
            }
            catch
            {
                activeName = string.Empty;
            }

            activeName = activeName.Trim();
            if (string.IsNullOrEmpty(activeName))
            {
                return string.Empty;
            }

            try
            {
                var cfg = partModel.ConfigurationManager?.ActiveConfiguration as Configuration;
                Configuration? parent = cfg?.GetParent() as Configuration;
                string parentName = parent?.Name?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(parentName)
                    && !string.Equals(parentName, activeName, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance] 折弯中心线读取配置「{parentName}」（视图引用「{activeName}」）");
                    return parentName;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] 解析折叠配置失败：{ex.Message}，使用当前配置");
            }

            Console.WriteLine($"[arc_bend_clearance] 折弯中心线读取配置「{activeName}」");
            return activeName;
        }

        static List<BendRefInfo> CollectNamedBendRefsFromPart(ModelDoc2 partModel, PartDoc partDoc)
        {
            var list = new List<BendRefInfo>();
            var seenFeatIds = new HashSet<int>();

            try
            {
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    if (body == null)
                    {
                        continue;
                    }

                    object[]? features = (object[]?)body.GetFeatures();
                    if (features == null)
                    {
                        continue;
                    }

                    foreach (object featureObject in features)
                    {
                        if (featureObject is not Feature parentFeat)
                        {
                            continue;
                        }

                        string parentName = parentFeat.Name ?? string.Empty;
                        var subFeat = (Feature?)parentFeat.GetFirstSubFeature();
                        while (subFeat != null)
                        {
                            if (IsLinearSheetMetalBendSubFeature(subFeat))
                            {
                                string fullName = string.IsNullOrEmpty(parentName)
                                    ? subFeat.Name ?? "?"
                                    : $"{parentName}+{subFeat.Name}";
                                TryAddBendRef(subFeat, fullName, list, seenFeatIds);
                            }

                            subFeat = (Feature?)subFeat.GetNextSubFeature();
                        }
                    }
                }

                int steps = 0;
                Feature? top = (Feature?)partModel.FirstFeature();
                while (top != null && steps < MaxSubFeatureWalkSteps)
                {
                    steps++;
                    CollectOneBendsInPartSubtree(top, string.Empty, list, seenFeatIds, ref steps);
                    top = (Feature?)top.GetNextFeature();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[arc_bend_clearance] 读取零件折弯失败：{ex.Message}");
            }

            return list;
        }

        static void CollectOneBendsInPartSubtree(
            Feature node,
            string parentPath,
            List<BendRefInfo> sink,
            HashSet<int> seenFeatIds,
            ref int steps)
        {
            if (steps >= MaxSubFeatureWalkSteps)
            {
                return;
            }

            steps++;
            string nodeName = node.Name ?? string.Empty;
            string path = string.IsNullOrEmpty(parentPath) ? nodeName : $"{parentPath}+{nodeName}";

            if (IsLinearSheetMetalBendSubFeature(node))
            {
                TryAddBendRef(node, path, sink, seenFeatIds);
            }

            Feature? sub = (Feature?)node.GetFirstSubFeature();
            while (sub != null && steps < MaxSubFeatureWalkSteps)
            {
                if (IsLinearSheetMetalBendSubFeature(sub))
                {
                    string bendPath = string.IsNullOrEmpty(path)
                        ? sub.Name ?? "?"
                        : $"{path}+{sub.Name}";
                    TryAddBendRef(sub, bendPath, sink, seenFeatIds);
                }

                string type2 = string.Empty;
                try
                {
                    type2 = sub.GetTypeName2() ?? string.Empty;
                }
                catch
                {
                    type2 = string.Empty;
                }

                if (!string.Equals(type2, "FlatPattern", StringComparison.Ordinal))
                {
                    CollectOneBendsInPartSubtree(sub, path, sink, seenFeatIds, ref steps);
                }

                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        static void TryAddBendRef(
            Feature bendFeat,
            string fullName,
            List<BendRefInfo> sink,
            HashSet<int> seenFeatIds)
        {
            int featId;
            try
            {
                featId = bendFeat.GetID();
            }
            catch
            {
                featId = (fullName ?? string.Empty).GetHashCode();
            }

            if (!seenFeatIds.Add(featId))
            {
                return;
            }

            var info = new BendRefInfo { FullName = fullName ?? "?" };
            if (!TryReadMainBendCylinderAxis(bendFeat, out var center, out var axis, out var radius, out Face? mainCylFace))
            {
                return;
            }

            info.HasAxis = true;
            info.AxisCenter = center;
            info.AxisDir = axis;
            info.RadiusM = radius;
            if (mainCylFace != null
                && TryReadBendCenterLineSegment(mainCylFace, center, axis, out var p0, out var p1))
            {
                info.HasCenterLineSegment = true;
                info.CenterLineP0 = p0;
                info.CenterLineP1 = p1;
            }

            sink.Add(info);
        }

        static bool TryReadMainBendCylinderAxis(
            Feature bendFeat,
            out double[] center,
            out double[] axis,
            out double radius,
            out Face? mainCylinderFace)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;
            mainCylinderFace = null;
            double maxArea = 0;
            foreach (Face face in EnumerateFeatureFaces(bendFeat))
            {
                if (!TryGetCylinderData(face, out var ctr, out var ax, out var r))
                {
                    continue;
                }

                double area;
                try
                {
                    area = face.GetArea();
                }
                catch
                {
                    area = 0;
                }

                if (area > maxArea)
                {
                    maxArea = area;
                    center = ctr;
                    axis = ax;
                    radius = r;
                    mainCylinderFace = face;
                }
            }

            return maxArea > 0;
        }

        static bool TryReadBendCenterLineSegment(
            Face cylinderFace,
            double[] axisCenter,
            double[] axisDir,
            out double[] p0,
            out double[] p1)
        {
            p0 = axisCenter;
            p1 = axisCenter;
            double tMin = double.MaxValue;
            double tMax = double.MinValue;
            bool hasSample = false;

            object[]? edges = null;
            try
            {
                edges = (object[]?)cylinderFace.GetEdges();
            }
            catch
            {
                edges = null;
            }

            if (edges == null)
            {
                return false;
            }

            foreach (object edgeObj in edges)
            {
                if (edgeObj is not Edge edge)
                {
                    continue;
                }

                if (!TrySampleEdgePoints(edge, out var samples))
                {
                    continue;
                }

                foreach (double[] pt in samples)
                {
                    double t = ProjectPointOnAxis(axisCenter, axisDir, pt);
                    tMin = Math.Min(tMin, t);
                    tMax = Math.Max(tMax, t);
                    hasSample = true;
                }
            }

            if (!hasSample || tMax + 1e-9 < tMin)
            {
                return false;
            }

            p0 = PointOnAxis(axisCenter, axisDir, tMin);
            p1 = PointOnAxis(axisCenter, axisDir, tMax);
            return Distance3D(p0, p1) > 1e-6;
        }

        static bool TrySampleEdgePoints(Edge edge, out List<double[]> samples)
        {
            samples = new List<double[]>();
            try
            {
                var v0 = (edge.GetStartVertex() as Vertex)?.GetPoint() as double[];
                var v1 = (edge.GetEndVertex() as Vertex)?.GetPoint() as double[];
                if (v0 != null && v0.Length >= 3)
                {
                    samples.Add(new[] { v0[0], v0[1], v0[2] });
                }

                if (v1 != null && v1.Length >= 3)
                {
                    samples.Add(new[] { v1[0], v1[1], v1[2] });
                }

                var curve = (Curve?)edge.GetCurve();
                if (curve != null)
                {
                    curve.GetEndParams(out double t0, out double t1, out _, out _);
                    for (int i = 1; i < 4; i++)
                    {
                        double t = t0 + (t1 - t0) * i / 4.0;
                        var raw = (double[]?)curve.Evaluate(t);
                        if (raw != null && raw.Length >= 3)
                        {
                            samples.Add(new[] { raw[0], raw[1], raw[2] });
                        }
                    }
                }
            }
            catch
            {
                samples.Clear();
            }

            return samples.Count > 0;
        }

        static double ProjectPointOnAxis(double[] axisCenter, double[] axisDir, double[] point)
        {
            double dx = axisDir[0];
            double dy = axisDir[1];
            double dz = axisDir[2];
            double lenSq = dx * dx + dy * dy + dz * dz;
            if (lenSq < 1e-18)
            {
                return 0;
            }

            double vx = point[0] - axisCenter[0];
            double vy = point[1] - axisCenter[1];
            double vz = point[2] - axisCenter[2];
            return (vx * dx + vy * dy + vz * dz) / lenSq;
        }

        static double[] PointOnAxis(double[] axisCenter, double[] axisDir, double t)
            => new[]
            {
                axisCenter[0] + t * axisDir[0],
                axisCenter[1] + t * axisDir[1],
                axisCenter[2] + t * axisDir[2],
            };

        static bool IsLinearSheetMetalBendSubFeature(Feature subFeat)
        {
            try
            {
                if (string.Equals(subFeat.GetTypeName(), "OneBend", StringComparison.Ordinal)
                    || string.Equals(subFeat.GetTypeName2() ?? "", "OneBend", StringComparison.Ordinal))
                {
                    return true;
                }

                return subFeat.GetDefinition() is OneBendFeatureData;
            }
            catch
            {
                return false;
            }
        }

        static IEnumerable<Face> EnumerateFeatureFaces(Feature feat)
        {
            if (feat == null)
            {
                yield break;
            }

            object? raw;
            try
            {
                raw = feat.GetFaces();
            }
            catch
            {
                yield break;
            }

            if (raw == null)
            {
                yield break;
            }

            if (raw is object[] arr)
            {
                foreach (object o in arr)
                {
                    if (o is Face f)
                    {
                        yield return f;
                    }
                }

                yield break;
            }

            if (raw is Face one)
            {
                yield return one;
            }
        }

        static bool TryGetCylinderData(Face face, out double[] center, out double[] axis, out double radius)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;
            if (face == null)
            {
                return false;
            }

            try
            {
                var s = (Surface)face.GetSurface();
                if (s == null || !s.IsCylinder())
                {
                    return false;
                }

                var p = (double[])s.CylinderParams;
                if (p == null || p.Length < 7)
                {
                    return false;
                }

                center = new[] { p[0], p[1], p[2] };
                axis = new[] { p[3], p[4], p[5] };
                radius = p[6];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static string FormatPointMm(double[] p)
            => $"({p[0] * 1000:F3},{p[1] * 1000:F3},{p[2] * 1000:F3}) mm";

        static string FormatAxisParametricMm(double[] center, double[] axis)
            => $"P(t)=({center[0] * 1000:F3},{center[1] * 1000:F3},{center[2] * 1000:F3}) mm"
               + $"+t·({axis[0]:G6},{axis[1]:G6},{axis[2]:G6})";

        static string FormatSegmentParametricMm(double[] p0, double[] p1)
        {
            var d = new[]
            {
                (p1[0] - p0[0]) * 1000.0,
                (p1[1] - p0[1]) * 1000.0,
                (p1[2] - p0[2]) * 1000.0,
            };
            return $"P(u)={FormatPointMm(p0)}+u·({d[0]:F3},{d[1]:F3},{d[2]:F3}) mm，u∈[0,1]";
        }

        static IDisposable ActivateViewReferencedPartConfiguration(ModelDoc2 partModel, View view)
            => new ViewReferencedConfigurationScope(partModel, view);

        sealed class PartConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public PartConfigurationScope(ModelDoc2 partModel, string targetConfigName)
            {
                _model = partModel;
                _restoreName = string.Empty;
                _switched = false;
                string target = (targetConfigName ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(target))
                {
                    return;
                }

                try
                {
                    _restoreName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? string.Empty;
                }
                catch
                {
                    _restoreName = string.Empty;
                }

                if (string.Equals(_restoreName, target, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                try
                {
                    partModel.ShowConfiguration2(target);
                    _switched = true;
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[arc_bend_clearance] 切换折叠配置失败：{ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (!_switched || string.IsNullOrEmpty(_restoreName))
                {
                    return;
                }

                try
                {
                    _model.ShowConfiguration2(_restoreName);
                }
                catch
                {
                    // ignored
                }
            }
        }

        sealed class ViewReferencedConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public ViewReferencedConfigurationScope(ModelDoc2 partModel, View view)
            {
                _model = partModel;
                _restoreName = "";
                _switched = false;
                try
                {
                    _restoreName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                string refCfg = "";
                try
                {
                    refCfg = (view.ReferencedConfiguration ?? "").Trim();
                }
                catch
                {
                    refCfg = "";
                }

                if (string.IsNullOrEmpty(refCfg))
                {
                    Console.WriteLine("[arc_bend_clearance] 视图未指定引用配置，使用零件当前活动配置");
                    return;
                }

                if (string.Equals(_restoreName, refCfg, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                try
                {
                    Console.WriteLine(
                        $"[arc_bend_clearance] 切换零件到视图引用配置「{refCfg}」（原「{_restoreName}」）");
                    partModel.ShowConfiguration2(refCfg);
                    _switched = true;
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[arc_bend_clearance] 切换配置失败：{ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (!_switched || string.IsNullOrEmpty(_restoreName))
                {
                    return;
                }

                try
                {
                    _model.ShowConfiguration2(_restoreName);
                }
                catch
                {
                    // ignored
                }
            }
        }
    }
}
