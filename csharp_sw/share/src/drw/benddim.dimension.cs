using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        /// <summary>节点间：拾取成功后直接保留 SW 测量值，不按 BREP 面距/棱中点距复核丢弃。</summary>
        static bool BendDimIsInterNodeDirectPlaceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间", StringComparison.Ordinal);

        static bool FinalizeCreatedDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedDistM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            double anchorSeparationM = 0,
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (BendDimIsInterNodeDirectPlaceLogTag(logTag))
            {
                if (registerUniqueMeasure &&
                    TryGetDisplayDimensionSystemValueM(added, out var interMeasuredM) &&
                    !TryRegisterUniqueMeasureValue(interMeasuredM, out failReason))
                {
                    TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        "（撤销失败，图面可能仍残留该尺寸）");
                    return false;
                }

                LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
                return true;
            }

            if (TryGetDisplayDimensionSystemValueM(added, out var measuredM))
            {
                bool okExpected = expectedDistM <= 1e-5 ||
                                  IsDimensionValuePlausible(measuredM, expectedDistM, out _);
                bool okAnchor = anchorSeparationM <= 1e-5 ||
                                IsDimensionValuePlausible(measuredM, anchorSeparationM, out _);

                // 有明确期望面距时，必须匹配期望；勿因锚点距与测量同为板厚 1.8mm 而误保留
                if (expectedDistM > 1e-5 && !okExpected)
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    IsDimensionValuePlausible(measuredM, expectedDistM, out var why);
                    failReason = $"测量{measuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符({why})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (!okExpected && !okAnchor)
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    if (!okExpected && expectedDistM > 1e-5)
                    {
                        IsDimensionValuePlausible(measuredM, expectedDistM, out var why);
                        failReason = $"测量{measuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符({why})";
                    }
                    else
                    {
                        IsDimensionValuePlausible(measuredM, anchorSeparationM, out var whyAnchor);
                        failReason =
                            $"测量{measuredM * 1000:F1}mm与锚点距{anchorSeparationM * 1000:F1}mm不符({whyAnchor})";
                    }

                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure && !TryRegisterUniqueMeasureValue(measuredM, out failReason))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }
            }

            LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
            return true;
        }

        static double ScoreVisibleEdgeForPairDimension(
            ISldWorks swApp,
            View view,
            Edge drawingEdge,
            double expectedDistM,
            bool allowEdgeOnInView = false,
            bool isStepOrCrossBendPair = false,
            bool preferSpanEdge = false,
            double[]? bendAxis = null)
        {
            if (drawingEdge == null ||
                !TryGetEdgeLineEndpointsModel(drawingEdge, out _, out _, out var len3) ||
                !TryGetEdgeProjectionLengths(swApp, view, drawingEdge, out _, out var lenSheet2d))
                return -1e9;

            if (IsEdgeParallelToBendAxis(drawingEdge, bendAxis))
                return -1e9;

            bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, drawingEdge);
            if (edgeOn && !allowEdgeOnInView)
                return -1e9;

            double score = edgeOn
                ? Math.Min(len3 * 500.0, 40.0)
                : Math.Min(lenSheet2d * 500.0, 40.0);
            if (preferSpanEdge && expectedDistM > 1e-6)
            {
                if (len3 < expectedDistM * 0.35)
                    return -1e9;
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 80.0;
            }
            else if (expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM && !isStepOrCrossBendPair)
            {
                if (len3 < BendDimVisibleEdgeMinLenForLargePairM)
                    return -1e9;
                if (len3 > expectedDistM * BendDimVisibleEdgeMaxLenRatio)
                    score -= 120.0;
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 60.0;
            }
            else if (isStepOrCrossBendPair && expectedDistM > 1e-6)
            {
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 40.0;
            }

            return score;
        }

        static List<Edge> FilterAndOrderVisibleEdgesForPairDimension(
            ISldWorks swApp,
            View view,
            List<Edge> visibleDrawingEdges,
            double expectedDistM,
            bool allowEdgeOnInView = false,
            bool isStepOrCrossBendPair = false,
            bool preferSpanEdge = false,
            double[]? bendAxis = null)
        {
            return visibleDrawingEdges
                .Select(e => (e, score: ScoreVisibleEdgeForPairDimension(
                    swApp, view, e, expectedDistM, allowEdgeOnInView, isStepOrCrossBendPair, preferSpanEdge, bendAxis)))
                .Where(x => x.score > -1e8)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

        static void ResetBendDimSelectByRayDebug()
        {
            _selectByRayProbes.Clear();
        }

        static void ResetBendDimNonParallelEdgeMidpointDebug()
        {
            _nonParallelEdgeMidpointAnchorEdges.Clear();
            _nonParallelEdgeMidpointAnchors.Clear();
        }

        static void ResetBendDimFaceEdgeMidpointDebug()
        {
            _faceEdgeMidpointProbes.Clear();
            _faceEdgeMidpointDedupeKeys.Clear();
        }

        static bool BendDimTryRecordFaceEdgeMidpointDeduped(
            ISldWorks swApp,
            View view,
            double[] modelMid,
            string dedupeScope,
            string nodeLabel,
            string pairLabel,
            string pointKind,
            double edgeLenM,
            double faceDistM,
            double sheetX = double.NaN,
            double sheetY = double.NaN,
            string anchorSource = "")
        {
            if (!BendDimDebugDrawFaceEdgeMidpoints || modelMid == null || modelMid.Length < 3)
                return false;

            string dedupeKey =
                $"{dedupeScope}|{modelMid[0]:F6}|{modelMid[1]:F6}|{modelMid[2]:F6}";
            if (!_faceEdgeMidpointDedupeKeys.Add(dedupeKey))
                return false;

            if (double.IsNaN(sheetX) || double.IsNaN(sheetY))
            {
                if (!TryModelPointToSheetXY(swApp, view, modelMid, out sheetX, out sheetY))
                {
                    sheetX = double.NaN;
                    sheetY = double.NaN;
                }
            }

            _faceEdgeMidpointProbes.Add(new BendDimFaceEdgeMidpointProbe
            {
                Index = _faceEdgeMidpointProbes.Count + 1,
                Model = new[] { modelMid[0], modelMid[1], modelMid[2] },
                SheetX = sheetX,
                SheetY = sheetY,
                AnchorSource = anchorSource ?? "",
                NodeLabel = nodeLabel ?? "",
                PairLabel = pairLabel ?? "",
                PointKind = pointKind ?? "",
                EdgeLenMm = edgeLenM * 1000.0,
                FaceDistMm = faceDistM * 1000.0
            });
            return true;
        }

        static List<(double sheetX, double sheetY, double lenMm)> BuildSharedEdgeSheetAnchors(
            ISldWorks swApp,
            View view,
            Face outerFirstFace,
            Face secondaryFace)
        {
            var list = new List<(double, double, double)>();
            foreach (var se in CollectSharedLineEdgesBetweenFaces(outerFirstFace, secondaryFace))
            {
                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, se, out _, out var sx, out var sy, out _))
                    continue;
                if (double.IsNaN(sx) || double.IsNaN(sy))
                    continue;
                list.Add((sx, sy, GetEdgeLengthModel(se) * 1000.0));
            }

            return list;
        }

        static bool SheetAnchorNearSharedEdge(
            double sheetX,
            double sheetY,
            List<(double sheetX, double sheetY, double lenMm)> sharedAnchors,
            out double nearestSharedLenMm)
        {
            nearestSharedLenMm = 0;
            if (sharedAnchors == null || sharedAnchors.Count == 0)
                return false;

            double best = double.MaxValue;
            foreach (var s in sharedAnchors)
            {
                double d = Distance2D(sheetX, sheetY, s.sheetX, s.sheetY);
                if (d < best)
                {
                    best = d;
                    nearestSharedLenMm = s.lenMm;
                }
            }

            return best <= BendDimDebugSharedEdgeSheetCoincidenceTolM;
        }

        /// <summary>
        /// 90°：外圆柱一级面上与二级面<strong>非公共</strong>的直棱锚点。
        /// 调试须包含图纸上有长度的可见非公共棱（如 ~35mm）；勿仅画边线棱（185mm 等与公共棱同投影叠在轮廓上）。
        /// </summary>
        static void BendDimCollectOuterFirstLevelNonSharedMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] axis,
            BendNode node,
            int nodeIndex,
            Face outerFirstFace,
            Face secondaryFace,
            string secondaryLevel)
        {
            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            double faceDistM = FaceToFaceDistance(outerFirstFace, secondaryFace, node.Axis, innerFirstToSecond: true);
            string pairLabel = $"节点内·{secondaryLevel}·面距{faceDistM * 1000:F0}mm";
            string dedupeScope = $"{nodeLabel}|{pairLabel}|一级非公共棱";

            var edges = GetEdgesForDimension(
                outerFirstFace, axis, "一级面", false, swApp, view, allowEdgeOnInView: true, logCandidates: false);
            int pruned = PruneEdgesSharedWithOtherFace(edges, secondaryFace);
            var sharedSheet = BuildSharedEdgeSheetAnchors(swApp, view, outerFirstFace, secondaryFace);

            if (BendDimDebugDrawFaceEdgeMidpoints)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · {pairLabel} · 一级面非公共棱 {edges.Count} 条（已剔除公共 {pruned} 条，公共棱图纸锚点 {sharedSheet.Count} 个）");
                foreach (var se in CollectSharedLineEdgesBetweenFaces(outerFirstFace, secondaryFace))
                {
                    if (!TryGetEdgeLineEndpointsModel(se, out var p0, out var p1, out var len)) continue;
                    TryGetEdgeProjectionLengths(swApp, view, se, out _, out var l2);
                    TryGetEdgeDrawingAnchorForView(
                        swApp, view, se, out _, out var sx, out var sy, out _);
                    string sheet = double.IsNaN(sx)
                        ? "—"
                        : $"图纸XY({sx * 1000:F2},{sy * 1000:F2})";
                    Console.WriteLine(
                        $"    公共棱 L={len * 1000:F1}mm 投影≈{l2 * 1000:F2}mm {sheet} " +
                        $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                        $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
                }
            }

            int skippedCoincident = 0;
            foreach (var e in edges)
            {
                if (EdgeIsSharedWithFace(e, secondaryFace))
                    continue;

                if (!TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                    continue;

                bool edgeOn = len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
                bool visibleOnSheet = len2 > VisibleEdgeEdgeOnSheetLenMaxM;
                if (!edgeOn && !visibleOnSheet)
                    continue;

                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, e, out var anchor, out var sheetX, out var sheetY, out var anchorSrc))
                    continue;

                string kind = visibleOnSheet ? "外一级·非公共·可见棱" : "外一级·非公共·边线棱";
                if (!visibleOnSheet &&
                    SheetAnchorNearSharedEdge(sheetX, sheetY, sharedSheet, out var nearSharedLen))
                {
                    skippedCoincident++;
                    if (BendDimDebugDrawFaceEdgeMidpoints)
                    {
                        Console.WriteLine(
                            $"    跳过边线棱(与公共棱图纸同点，Δ≤{BendDimDebugSharedEdgeSheetCoincidenceTolM * 1000:F1}mm) " +
                            $"L={len3 * 1000:F1}mm 近公共L≈{nearSharedLen:F1}mm 图纸XY({sheetX * 1000:F2},{sheetY * 1000:F2})");
                    }

                    continue;
                }

                BendDimTryRecordFaceEdgeMidpointDeduped(
                    swApp, view, anchor, dedupeScope, nodeLabel, pairLabel,
                    kind, len3, faceDistM, sheetX, sheetY, anchorSrc);
            }

            if (BendDimDebugDrawFaceEdgeMidpoints && skippedCoincident > 0)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · 已跳过 {skippedCoincident} 条边线棱（图纸位置与公共棱重合，请对照「外一级·非公共·可见棱」草图点）");
            }
        }

        /// <summary>90°：二级面上与一级面非公共的直棱锚点（含 ~1.8mm 可见台阶边）。</summary>
        static void BendDimCollectSecondaryFaceNonSharedMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] axis,
            BendNode node,
            int nodeIndex,
            Face outerFirstFace,
            Face secondaryFace,
            string secondaryLevel)
        {
            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            double faceDistM = FaceToFaceDistance(outerFirstFace, secondaryFace, node.Axis, innerFirstToSecond: true);
            string pairLabel = $"节点内·{secondaryLevel}·面距{faceDistM * 1000:F0}mm";
            string dedupeScope = $"{nodeLabel}|{pairLabel}|二级非公共棱";

            var edges = GetEdgesForDimension(
                secondaryFace, axis, secondaryLevel, false, swApp, view, allowEdgeOnInView: true, logCandidates: false);
            int pruned = PruneEdgesSharedWithOtherFace(edges, outerFirstFace);

            if (BendDimDebugDrawFaceEdgeMidpoints)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · {pairLabel} · 二级面非公共棱 {edges.Count} 条（已剔除公共 {pruned} 条）");
            }

            foreach (var e in edges)
            {
                if (EdgeIsSharedWithFace(e, outerFirstFace))
                    continue;
                if (!TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                    continue;

                bool edgeOn = len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
                bool visibleOnSheet = len2 > VisibleEdgeEdgeOnSheetLenMaxM;
                if (!edgeOn && !visibleOnSheet)
                    continue;

                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, e, out var anchor, out var sheetX, out var sheetY, out var anchorSrc))
                    continue;

                string kind = visibleOnSheet ? "二级·非公共·可见棱" : "二级·非公共·边线棱";
                BendDimTryRecordFaceEdgeMidpointDeduped(
                    swApp, view, anchor, dedupeScope, nodeLabel, pairLabel,
                    kind, len3, faceDistM, sheetX, sheetY, anchorSrc);
            }
        }

        /// <summary>非 90°：内圆柱折弯轮廓弧上的中点（与标注用 TryGetInnerBendArcMidpointModel 一致）。</summary>
        static void BendDimCollectInnerArcMidpointDebug(
            ISldWorks swApp,
            View view,
            BendNode node,
            int nodeIndex)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null)
                return;

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcMid) || arcMid == null)
                return;

            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            string dedupeScope = $"{nodeLabel}|内弧中点";
            BendDimTryRecordFaceEdgeMidpointDeduped(
                swApp, view, arcMid, dedupeScope, nodeLabel, "内圆弧轮廓",
                "内弧中点", 0, 0);
        }

        static double GetEdgeLengthModel(Edge edge)
        {
            return TryGetEdgeLineEndpointsModel(edge, out _, out _, out var len) ? len : 0;
        }

        /// <summary>仅收集：90° 外圆柱一级面边线棱中点 + 非 90° 内圆弧轮廓中点（与正式标注锚点一致）。</summary>
        static void BendDimCollectFaceEdgeMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] xformData,
            List<BendNode> bendNodes,
            List<BendEdge> graphEdges)
        {
            if (view == null || bendNodes == null)
                return;

            int visibleNonSharedCount = 0;
            int edgeOnNonSharedCount = 0;
            int arcCount = 0;

            for (int nodeIndex = 0; nodeIndex < bendNodes.Count; nodeIndex++)
            {
                var node = bendNodes[nodeIndex];
                var axis = node.Axis;
                if (axis == null || !IsBendAxisNormalToDrawingViewPlane(axis, xformData))
                    continue;

                if (!BendNodeIsAbout90Degrees(node))
                {
                    int before = _faceEdgeMidpointProbes.Count;
                    BendDimCollectInnerArcMidpointDebug(swApp, view, node, nodeIndex);
                    arcCount += _faceEdgeMidpointProbes.Count - before;
                    continue;
                }

                var attemptedSec90 = new HashSet<int>();
                foreach (var firstFace in node.FirstLevelFaces)
                {
                    if (!IsOuterCylinderFirstLevelFace(node, firstFace))
                        continue;
                    if (!((Surface)firstFace.GetSurface()).IsPlane())
                        continue;

                    foreach (var item in node.SecondaryFaces)
                    {
                        if (item.sourceFirstFace == firstFace)
                            continue;
                        if (!IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace))
                            continue;
                        var secFace = item.face;
                        if (secFace == firstFace || FacesIntersect(firstFace, secFace))
                            continue;
                        if (!((Surface)secFace.GetSurface()).IsPlane())
                            continue;
                        int secHash = secFace.GetHashCode();
                        if (!attemptedSec90.Add(secHash))
                            continue;

                        int before = _faceEdgeMidpointProbes.Count;
                        BendDimCollectOuterFirstLevelNonSharedMidpointsDebug(
                            swApp, view, axis, node, nodeIndex, firstFace, secFace, item.level);
                        BendDimCollectSecondaryFaceNonSharedMidpointsDebug(
                            swApp, view, axis, node, nodeIndex, firstFace, secFace, item.level);
                        int added = _faceEdgeMidpointProbes.Count - before;
                        for (int i = before; i < _faceEdgeMidpointProbes.Count; i++)
                        {
                            if (_faceEdgeMidpointProbes[i].PointKind.Contains("可见棱"))
                                visibleNonSharedCount++;
                            else if (_faceEdgeMidpointProbes[i].PointKind.Contains("边线棱"))
                                edgeOnNonSharedCount++;
                        }
                    }
                }
            }

            _ = graphEdges;

            Console.WriteLine(
                $"[benddim 棱中点调试] 已收集 {_faceEdgeMidpointProbes.Count} 个调试点（外一级·非公共·可见棱 {visibleNonSharedCount}，" +
                $"外一级·非公共·边线棱 {edgeOnNonSharedCount}，含二级·非公共棱，内弧 {arcCount}；命令结束将画入视图草图）");
        }

        static void BendDimLogFaceEdgeMidpointTable()
        {
            if (_faceEdgeMidpointProbes.Count == 0)
            {
                Console.WriteLine("[benddim 棱中点调试] 无记录");
                return;
            }

            Console.WriteLine(
                $"[benddim 棱中点调试] 共 {_faceEdgeMidpointProbes.Count} 点（[#n] 与草图点一致；重合点 Y 错开 {BendDimDebugFaceMidSketchCoincidentOffsetM * 1000:F1} mm）：");
            foreach (var p in _faceEdgeMidpointProbes)
            {
                string sheet = double.IsNaN(p.SheetX)
                    ? "图纸XY—"
                    : $"图纸XY({p.SheetX * 1000:F2},{p.SheetY * 1000:F2})";
                string lenPart = p.EdgeLenMm > 0.01 ? $"L={p.EdgeLenMm:F1}mm · " : "";
                string distPart = p.FaceDistMm > 0.01 ? $"面距{p.FaceDistMm:F0}mm" : "";
                string srcPart = string.IsNullOrEmpty(p.AnchorSource) ? "" : $" · {p.AnchorSource}";
                Console.WriteLine(
                    $"  [#{p.Index}] {p.NodeLabel} · {p.PairLabel} · {p.PointKind} · {lenPart}" +
                    $"模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · {sheet}{srcPart}" +
                    (distPart.Length > 0 ? $" · {distPart}" : ""));
            }
        }

        static void BendDimFlushFaceEdgeMidpointDebugMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            BendDimLogFaceEdgeMidpointTable();
            if (_faceEdgeMidpointProbes.Count == 0)
                return;

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim 棱中点调试] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            var sheetCoincident = new Dictionary<string, int>();
            int created = 0;
            int verifyWarn = 0;
            try
            {
                if (!BendDimTryEnterViewSketchForDrawingDebug(
                        drawingDoc, swModel, view, out var viewSketch, out var enterFail))
                {
                    Console.WriteLine($"[benddim 棱中点调试] 无法进入视图草图: {enterFail ?? "?"}");
                    return;
                }

                foreach (var p in _faceEdgeMidpointProbes)
                {
                    double[] sk;
                    string pathTag;
                    string? tfFail = null;
                    if (!double.IsNaN(p.SheetX) && !double.IsNaN(p.SheetY) &&
                        TrySheetXYToDrawingViewSketchLocal(
                            swApp, view, swModel, p.SheetX, p.SheetY, out sk, out tfFail))
                    {
                        pathTag = "图纸XY→草图";
                    }
                    else if (TryModelPointToDrawingViewSketchLocal(
                                 swApp, view, swModel, p.Model, out sk, out tfFail))
                    {
                        pathTag = "模型→草图(回退)";
                    }
                    else
                    {
                        Console.WriteLine(
                            $"[benddim 棱中点调试] [#{p.Index}] 草图变换失败: {tfFail ?? "?"}");
                        continue;
                    }

                    if (!double.IsNaN(p.SheetX))
                    {
                        string key = $"{p.SheetX * 1000:F2},{p.SheetY * 1000:F2}";
                        if (sheetCoincident.TryGetValue(key, out var n))
                        {
                            n++;
                            sheetCoincident[key] = n;
                            sk[1] += n * BendDimDebugFaceMidSketchCoincidentOffsetM;
                        }
                        else
                            sheetCoincident[key] = 0;
                    }

                    try
                    {
                        var sp = swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]);
                        if (sp == null)
                            continue;

                        created++;
                        if (viewSketch != null &&
                            TrySketchLocalToModelPoint(swApp, view, viewSketch, sk, out var roundTrip) &&
                            roundTrip != null &&
                            TryModelPointToSheetXY(swApp, view, roundTrip, out var rtx, out var rty))
                        {
                            double errMm = Distance2D(rtx, rty, p.SheetX, p.SheetY) * 1000.0;
                            if (!double.IsNaN(p.SheetX) && errMm > 0.5)
                            {
                                verifyWarn++;
                                Console.WriteLine(
                                    $"[benddim 棱中点调试] [#{p.Index}] 建点后回读图纸偏差 {errMm:F2} mm（{pathTag}）");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[benddim 棱中点调试] [#{p.Index}] CreatePoint: {ex.Message}");
                    }
                }

                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                swModel.ClearSelection2(true);
                string warnPart = verifyWarn > 0
                    ? $"；{verifyWarn} 点回读图纸偏差>0.5mm"
                    : "";
                Console.WriteLine(
                    $"[benddim 棱中点调试] 已在视图「{view.Name}」草图创建 {created}/{_faceEdgeMidpointProbes.Count} 个点（{warnPart}）；" +
                    "草图点含「外一级/二级·非公共·可见棱」；边线棱若与公共棱同投影则已跳过。");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 棱中点调试] 建点异常: {ex.Message}");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>记录与折弯轴不平行的棱中点（SelectByRay 锚点），命令结束在视图草图建点。</summary>
        static void BendDimRecordNonParallelEdgeMidpointAnchor(
            ISldWorks? swApp,
            View? view,
            Edge edge,
            Face hostFace,
            string sideLabel,
            string context,
            double[]? bendAxis)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints || edge == null || hostFace == null)
                return;
            if (bendAxis != null && IsEdgeParallelToBendAxis(edge, bendAxis))
                return;
            if (!EdgeIsAdjacentToFace(edge, hostFace))
                return;
            if (!_nonParallelEdgeMidpointAnchorEdges.Add(edge))
                return;
            if (!TryGetEdgeMidpointModel(edge, out var mid) || mid == null)
                return;

            string lenTag = "";
            if (TryGetEdgeLineEndpointsModel(edge, out _, out _, out var len))
                lenTag = $"·L{len * 1000:F0}mm";
            _nonParallelEdgeMidpointAnchors.Add((
                new[] { mid[0], mid[1], mid[2] },
                $"{sideLabel}·⊥折弯轴棱中点{lenTag}",
                context));
        }

        /// <summary>该折弯所有外圆柱一级面：与折弯轴不平行的直线棱中点（调试建点）。</summary>
        static int BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
            ISldWorks swApp,
            View view,
            BendNode? node,
            int nodeIndex,
            string pairContext)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints || node?.OuterFirstLevelFaces == null)
                return 0;

            int added = 0;
            string bendName = node.BendFeature?.Name ?? $"#{nodeIndex}";
            string ctx = $"{pairContext}·{bendName}";
            var axis = node.Axis;

            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (f == null)
                    continue;
                double areaMm2 = f.GetArea() * 1000000;
                string faceTag = $"外一级{areaMm2:F0}mm²";

                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null)
                        continue;
                    var curve = (Curve)e.GetCurve();
                    if (curve == null || !curve.IsLine())
                        continue;
                    if (axis != null && IsEdgeParallelToBendAxis(e, axis))
                        continue;

                    int before = _nonParallelEdgeMidpointAnchors.Count;
                    BendDimRecordNonParallelEdgeMidpointAnchor(
                        swApp, view, e, f, $"{bendName}·{faceTag}", ctx, axis);
                    if (_nonParallelEdgeMidpointAnchors.Count > before)
                        added++;
                }
            }

            return added;
        }

        static void BendDimRecordInterNodeNonParallelEdgeMidpoints(
            ISldWorks swApp,
            View view,
            BendNode? bendNodeA,
            BendNode? bendNodeB,
            int nodeIndexA,
            int nodeIndexB,
            double expectedDistM,
            string context,
            List<Edge> candA,
            List<Edge> candB)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints)
                return;

            string pairCtx = $"{context}·面距{expectedDistM * 1000:F1}mm";
            int nA = BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
                swApp, view, bendNodeA, nodeIndexA, pairCtx);
            int nB = BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
                swApp, view, bendNodeB, nodeIndexB, pairCtx);

            Console.WriteLine(
                $"[benddim ⊥棱中点] {context} · 外一级面⊥轴棱中点 折弯A={nA} 折弯B={nB} 条" +
                $"（节点间候选 A={candA.Count} B={candB.Count}）");
        }

        /// <summary>命令结束：在视图草图仅为已记录的 ⊥ 棱中点建点。</summary>
        static void BendDimFlushNonParallelEdgeMidpointMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            if (_nonParallelEdgeMidpointAnchors.Count == 0)
            {
                Console.WriteLine("[benddim ⊥棱中点] 本次无 ⊥折弯轴棱中点记录");
                return;
            }

            Console.WriteLine(
                $"[benddim ⊥棱中点] 共 {_nonParallelEdgeMidpointAnchors.Count} 个（与折弯轴不平行的棱中点，即 SelectByRay 锚点）：");
            for (int i = 0; i < _nonParallelEdgeMidpointAnchors.Count; i++)
            {
                var p = _nonParallelEdgeMidpointAnchors[i];
                string sheet = double.IsNaN(p.Model[0])
                    ? "—"
                    : TryModelPointToSheetXY(swApp, view, p.Model, out var sx, out var sy)
                        ? $"图纸XY({sx * 1000:F2},{sy * 1000:F2})"
                        : "—";
                Console.WriteLine(
                    $"  [#{i + 1}] {p.Label} · {p.Context} · 模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · {sheet}");
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim ⊥棱中点] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);
            int created = 0;
            try
            {
                drawingDoc.ActivateView(view.Name);
                if (view.GetSketch() == null)
                {
                    Console.WriteLine("[benddim ⊥棱中点] view.GetSketch() 为空");
                    return;
                }

                swModel.SketchManager.AddToDB = true;
                swModel.SketchManager.DisplayWhenAdded = true;
                foreach (var (model, _, _) in _nonParallelEdgeMidpointAnchors)
                {
                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, model, out var sk, out _))
                        continue;
                    try
                    {
                        if (swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]) != null)
                            created++;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                swModel.SketchManager.AddToDB = false;
                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                Console.WriteLine(
                    $"[benddim ⊥棱中点] 已在视图「{view.Name}」草图创建 {created}/{_nonParallelEdgeMidpointAnchors.Count} 个点");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>调试：记录候选锚点（未发射射线），便于对照 185mm 边线棱等。</summary>
        static void BendDimRecordAnchorCandidateProbe(
            ISldWorks? swApp,
            View? view,
            double[]? model3,
            string note,
            string context = "")
        {
            if (!BendDimDebugDrawSelectByRayPoints || model3 == null || model3.Length < 3)
                return;

            BendDimRecordSelectByRayProbe(
                swApp, view, model3, 0, 0, 0, $"候选·{note}", false, context);
        }

        static void BendDimRecordSelectByRayProbe(
            ISldWorks? swApp,
            View? view,
            double[]? model3,
            double docX,
            double docY,
            double docZ,
            string rayTag,
            bool selectOk,
            string context)
        {
            if (!BendDimDebugDrawSelectByRayPoints || model3 == null || model3.Length < 3)
                return;

            double sheetX = double.NaN;
            double sheetY = double.NaN;
            if (swApp != null && view != null &&
                TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                sheetX = sx;
                sheetY = sy;
            }

            _selectByRayProbes.Add(new BendDimSelectByRayProbe
            {
                Index = _selectByRayProbes.Count + 1,
                Model = new[] { model3[0], model3[1], model3[2] },
                DocX = docX,
                DocY = docY,
                DocZ = docZ,
                SheetX = sheetX,
                SheetY = sheetY,
                RayTag = rayTag ?? "",
                SelectOk = selectOk,
                Context = context ?? ""
            });
        }

        static void BendDimLogSelectByRayProbeTable()
        {
            if (_selectByRayProbes.Count == 0)
            {
                Console.WriteLine("[benddim Ray调试点] 本次命令无 SelectByRay 记录");
                return;
            }

            int rayCount = _selectByRayProbes.Count(p => !p.RayTag.StartsWith("候选·", StringComparison.Ordinal));
            int candCount = _selectByRayProbes.Count - rayCount;
            Console.WriteLine(
                $"[benddim Ray调试点] 共 {_selectByRayProbes.Count} 个标记（实际 SelectByRay {rayCount} 次，仅候选锚点 {candCount} 个；序号 [#n] 与草图点一致）：");
            var sheetGroups = new Dictionary<string, List<BendDimSelectByRayProbe>>();
            foreach (var p in _selectByRayProbes)
            {
                string sheet = double.IsNaN(p.SheetX)
                    ? "—"
                    : $"图纸XY({p.SheetX * 1000:F2},{p.SheetY * 1000:F2})";
                Console.WriteLine(
                    $"  [#{p.Index}] {(p.SelectOk ? "成功" : "失败")} · {p.RayTag} · {p.Context} · " +
                    $"模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · " +
                    (p.RayTag.StartsWith("候选·", StringComparison.Ordinal)
                        ? sheet
                        : $"射线起点m({p.DocX:F6},{p.DocY:F6},{p.DocZ:F6}) · {sheet}"));

                if (!double.IsNaN(p.SheetX))
                {
                    string key = $"{p.SheetX * 1000:F2},{p.SheetY * 1000:F2}";
                    if (!sheetGroups.TryGetValue(key, out var list))
                        sheetGroups[key] = list = new List<BendDimSelectByRayProbe>();
                    list.Add(p);
                }
            }

            foreach (var kv in sheetGroups.Where(g => g.Value.Count > 1))
            {
                var ids = string.Join(",", kv.Value.Select(p => $"#{p.Index}"));
                Console.WriteLine(
                    $"  [benddim Ray调试点] 图纸位置重合 {kv.Key} mm：{ids}（边线棱在视图上投影为同一点，模型 Z/坐标不同）");
            }
        }

        /// <summary>在工程图视图草图上为本次命令记录的 SelectByRay 目标点建点（失败点略偏移便于区分）。</summary>
        static void BendDimFlushSelectByRayDebugMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            BendDimLogSelectByRayProbeTable();
            if (_selectByRayProbes.Count == 0)
                return;

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim Ray调试点] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            int created = 0;
            try
            {
                drawingDoc.ActivateView(view.Name);
                var viewSketch = (Sketch)view.GetSketch();
                if (viewSketch == null)
                {
                    Console.WriteLine("[benddim Ray调试点] view.GetSketch() 为空，无法在视图草图建点");
                    return;
                }

                bool prevAddToDb = false;
                bool prevDisplay = true;
                try
                {
                    prevAddToDb = swModel.SketchManager.AddToDB;
                    prevDisplay = swModel.SketchManager.DisplayWhenAdded;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    swModel.SketchManager.AddToDB = true;
                    swModel.SketchManager.DisplayWhenAdded = true;
                }
                catch
                {
                    // ignored
                }

                int failStagger = 0;
                foreach (var p in _selectByRayProbes)
                {
                    if (!TryModelPointToDrawingViewSketchLocal(
                            swApp, view, swModel, p.Model, out var sk, out var tfFail))
                    {
                        Console.WriteLine(
                            $"[benddim Ray调试点] [#{p.Index}] 草图坐标变换失败: {tfFail ?? "?"}");
                        continue;
                    }

                    if (!p.SelectOk)
                    {
                        failStagger++;
                        sk[0] += failStagger * BendDimDebugRayPointFailSketchOffsetM;
                    }

                    try
                    {
                        var sp = swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]);
                        if (sp != null)
                            created++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[benddim Ray调试点] [#{p.Index}] CreatePoint 异常: {ex.Message}");
                    }
                }

                try
                {
                    swModel.SketchManager.AddToDB = prevAddToDb;
                    swModel.SketchManager.DisplayWhenAdded = prevDisplay;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                swModel.ClearSelection2(true);
                Console.WriteLine(
                    $"[benddim Ray调试点] 已在视图「{view.Name}」草图创建 {created}/{_selectByRayProbes.Count} 个点；" +
                    "失败尝试相对成功点沿草图 X 方向依次错开 " +
                    $"{BendDimDebugRayPointFailSketchOffsetM * 1000:F1} mm");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim Ray调试点] 建点过程异常: {ex.Message}");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>单次 SelectByRay（工程图文档/视图坐标，米）。</summary>
        static bool TrySelectByRayAtDocPoint(
            ModelDoc2 drawingDoc,
            double x,
            double y,
            double z,
            double dirX,
            double dirY,
            double dirZ,
            bool append,
            out string failDetail,
            ISldWorks? debugSwApp = null,
            View? debugView = null,
            double[]? debugModel3 = null,
            string? debugRayTag = null,
            string debugContext = "")
        {
            failDetail = "";
            try
            {
                bool ok = drawingDoc.Extension.SelectByRay(
                    x, y, z, dirX, dirY, dirZ, BendDimSelectByRayTolM, 1, append, 0, 0);
                if (!ok)
                    failDetail = $"SelectByRay返回false 图纸m({x:F6},{y:F6},{z:F6}) 方向({dirX:F3},{dirY:F3},{dirZ:F3})";

                if (BendDimDebugDrawSelectByRayPoints && debugModel3 != null)
                {
                    BendDimRecordSelectByRayProbe(
                        debugSwApp, debugView, debugModel3, x, y, z,
                        debugRayTag ?? "", ok, debugContext);
                }

                return ok;
            }
            catch (Exception ex)
            {
                failDetail = "SelectByRay异常: " + ex.Message;
                if (BendDimDebugDrawSelectByRayPoints && debugModel3 != null)
                {
                    BendDimRecordSelectByRayProbe(
                        debugSwApp, debugView, debugModel3, x, y, z,
                        debugRayTag ?? "异常", false, debugContext);
                }

                return false;
            }
        }

        /// <summary>
        /// 在工程图用 SelectByRay 拾取模型点。优先 Z=0（与手工宏一致），再试变换 Z 与视图法向射线。
        /// </summary>
        static bool TrySelectModelPointByRayInDrawing(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            bool append,
            out string failDetail,
            bool logFailures = BendDimVerboseLog,
            string debugContext = "")
        {
            failDetail = "";
            if (model3 == null || model3.Length < 3)
            {
                failDetail = "模型点无效";
                return false;
            }

            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out var x, out var y, out var z))
            {
                failDetail = "模型点到图纸坐标失败";
                return false;
            }

            string? lastFail = null;
            void NoteFail(string tag, string detail)
            {
                lastFail = $"{tag}:{detail}";
            }

            // 1) 宏路径：ModelToView 后的 XY + Z=0（old.cs）
            if (TrySelectByRayAtDocPoint(
                    drawingDoc, x, y, 0, 0, 0, -1, append, out var f0,
                    swApp, view, model3, "Z0视图XY", debugContext))
                return true;
            NoteFail("Z0视图XY", f0);

            // 2) 图纸 XY（与 AddDimension2 一致）+ Z=0
            if (TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                if (TrySelectByRayAtDocPoint(
                        drawingDoc, sx, sy, 0, 0, 0, -1, append, out var f1,
                        swApp, view, model3, "Z0图纸XY", debugContext))
                    return true;
                NoteFail("Z0图纸XY", f1);
            }

            // 3) 变换后 Z + 微移
            double oz = z + BendDimSelectByRayOriginZBiasM;
            if (TrySelectByRayAtDocPoint(
                    drawingDoc, x, y, oz, 0, 0, -1, append, out var f2,
                    swApp, view, model3, "变换Z", debugContext))
                return true;
            NoteFail("变换Z", f2);

            // 4) 沿视图法向（ModelToView 第三轴）反向
            var xform = (double[])view.ModelToViewTransform.ArrayData;
            if (xform != null && xform.Length >= 11)
            {
                double nx = xform[8];
                double ny = xform[9];
                double nz = xform[10];
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl > 1e-9)
                {
                    nx /= nl;
                    ny /= nl;
                    nz /= nl;
                    if (TrySelectByRayAtDocPoint(
                            drawingDoc, x, y, 0, -nx, -ny, -nz, append, out var f3,
                            swApp, view, model3, "视图法向", debugContext))
                        return true;
                    NoteFail("视图法向", f3);
                }
            }

            failDetail =
                $"SelectByRay均未成功 模型mm({model3[0] * 1000:F3},{model3[1] * 1000:F3},{model3[2] * 1000:F3}) · {lastFail}";
            if (logFailures)
                Console.WriteLine($"[benddim SelectByRay] {failDetail}");
            return false;
        }

        static bool TryGetEdgeMidpointModel(Edge edge, out double[]? mid)
        {
            mid = null;
            try
            {
                if (!TryGetEdgeLineEndpointsModel(edge, out var ps, out var pe, out _))
                    return false;
                mid = new[]
                {
                    (ps[0] + pe[0]) * 0.5,
                    (ps[1] + pe[1]) * 0.5,
                    (ps[2] + pe[2]) * 0.5
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>直边两端点（模型空间，与 GetVisibleEntities 的 Edge 一致）。</summary>
        static bool TryGetEdgeLineEndpointsModel(Edge edge, out double[] p0, out double[] p1, out double len)
        {
            p0 = p1 = Array.Empty<double>();
            len = 0;
            try
            {
                var sv = (Vertex)edge.GetStartVertex();
                var ev = (Vertex)edge.GetEndVertex();
                if (sv == null || ev == null) return false;
                var ps = (double[])sv.GetPoint();
                var pe = (double[])ev.GetPoint();
                if (ps == null || pe == null || ps.Length < 3 || pe.Length < 3) return false;
                p0 = ps;
                p1 = pe;
                len = Distance3D(p0, p1);
                return len > 1e-9;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>模型空间：候选边与目标端点/长度是否可视为同一条直棱（供可见边与 GetPolylines7 并行 Edge 共用）。</summary>
        static bool TryMatchModelLineEdgeEndpoints(
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol,
            double[] candStart,
            double[] candEnd,
            out double matchScore)
        {
            matchScore = double.MaxValue;
            double tol = VisibleEdgeEndpointTolM;

            double lenCand = Distance3D(candStart, candEnd);
            if (Math.Abs(lenModel - lenCand) > lenTol)
                return false;

            bool endpointsMatch =
                (PointsWithinDistance(edgeStart, candStart, tol) && PointsWithinDistance(edgeEnd, candEnd, tol))
                ||
                (PointsWithinDistance(edgeStart, candEnd, tol) && PointsWithinDistance(edgeEnd, candStart, tol));

            bool segmentMatch = SegmentsLikelyCoincidentVisible(edgeStart, edgeEnd, candStart, candEnd, tol);
            if (!endpointsMatch && !segmentMatch)
                return false;

            double d0 = Distance3D(edgeStart, candStart) + Distance3D(edgeEnd, candEnd);
            double d1 = Distance3D(edgeStart, candEnd) + Distance3D(edgeEnd, candStart);
            matchScore = Math.Min(d0, d1);
            if (segmentMatch && !endpointsMatch)
                matchScore *= 0.92;
            return true;
        }

        static Edge? TryMatchDrawableEdgeToModelEdge(
            Edge modelEdge,
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol,
            Edge? drawable)
        {
            if (drawable == null) return null;
            if (ReferenceEquals(drawable, modelEdge))
                return drawable;
            if (!TryGetEdgeLineEndpointsModel(drawable, out var c0, out var c1, out _))
                return null;
            if (!TryMatchModelLineEdgeEndpoints(edgeStart, edgeEnd, lenModel, lenTol, c0, c1, out _))
                return null;
            return drawable;
        }

        /// <summary>由两模型空间参考点得图纸 XY：弦中点 + 法向偏移 + 累积错开，使文字靠近被标边且多道尺寸不叠。</summary>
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
            if (!TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay)) return false;
            if (!TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by)) return false;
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

        /// <summary>从候选 BREP 棱收集工程图可见边（去重）。</summary>
        static int CollectVisibleDrawingEdgesFromCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            List<Edge> visibleOut,
            bool allowEdgeOnInView = false)
        {
            int added = 0;
            foreach (var e in candidates)
            {
                if (e == null) continue;
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView))
                    continue;
                var v = FindVisibleEdge(swApp, view, e);
                if (v == null || !IsEdgeUsableForDrawingDimensionAnchor(swApp, view, v, allowEdgeOnInView))
                    continue;
                bool dup = false;
                foreach (var u in visibleOut)
                {
                    if (ReferenceEquals(u, v)) { dup = true; break; }
                }

                if (!dup)
                {
                    visibleOut.Add(v);
                    added++;
                }
            }

            return added;
        }

        /// <summary>候选棱中是否存在工程图可见直边（GetVisibleEntities / FindVisibleEdge）。</summary>
        static bool AnyVisibleDrawingEdgesAmongCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            bool allowEdgeOnInView = false)
        {
            var tmp = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, candidates, tmp, allowEdgeOnInView);
            PruneEdgeOnEdgesFromList(swApp, view, tmp, allowEdgeOnInView);
            return tmp.Count > 0;
        }

        /// <summary>节点间大跨度或共面台阶：从平行外一级面补扫长度≈期望面距的可见边（排除与折弯轴平行的棱）。</summary>
        static int AugmentVisibleEdgesForCoplanarSpanDimension(
            ISldWorks swApp,
            View view,
            Face planeA,
            Face planeB,
            IEnumerable<Face> facesToScan,
            double expectedDistM,
            List<Edge> visibleOut,
            double[]? bendAxis = null)
        {
            if (expectedDistM < BendDimVisibleEdgeFilterExpectedThresholdM ||
                !ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg))
                return 0;

            bool largeInterNodeSpan = expectedDistM >= InterNodeLargeSpanPreferDistM;
            if (!largeInterNodeSpan)
            {
                double dPerp = FaceToFaceDistance(planeA, planeB, null, innerFirstToSecond: false);
                if (dPerp >= CoplanarPlanePerpTolM)
                    return 0;
            }

            int added = 0;
            double tol = Math.Max(0.008, expectedDistM * 0.06);
            foreach (var f in facesToScan ?? Array.Empty<Face>())
            {
                if (f == null || !ArePlanesParallelWithinTolerance(f, planeA, ParallelPlaneToleranceDeg))
                    continue;
                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null) continue;
                    var c = (Curve)e.GetCurve();
                    if (c == null || !c.IsLine()) continue;
                    if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len)) continue;
                    if (Math.Abs(len - expectedDistM) > tol) continue;
                    if (IsEdgeParallelToBendAxis(e, bendAxis)) continue;
                    added += CollectVisibleDrawingEdgesFromCandidates(
                        swApp, view, new[] { e }, visibleOut, allowEdgeOnInView: true);
                }
            }

            return added;
        }

        /// <summary>当前一级面无可见边时：从同节点其它与 planeA 平行的外圆柱一级面补扫可见边（仍与二级可见边配）。</summary>
        static int AugmentVisibleEdgesFromCoplanarOuterFirstFaces(
            ISldWorks swApp,
            View view,
            Face planeA,
            BendNode node,
            List<Edge> visibleLevel1)
        {
            if (node?.OuterFirstLevelFaces == null) return 0;
            int added = 0;

            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (f == null || ReferenceEquals(f, planeA)) continue;
                if (!ArePlanesParallelWithinTolerance(f, planeA, ParallelPlaneToleranceDeg)) continue;

                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null) continue;
                    var c = (Curve)e.GetCurve();
                    if (c == null || !c.IsLine()) continue;
                    added += CollectVisibleDrawingEdgesFromCandidates(
                        swApp, view, new[] { e }, visibleLevel1);
                }
            }

            return added;
        }

        static void LogVisibleEdgePairingAttempt(
            ISldWorks swApp,
            View view,
            List<Edge> vis1List,
            List<Edge> vis2List,
            int coplanarExtra)
        {
            if (!BendDimVerboseLog)
                return;

            Console.WriteLine(
                $"  [边—边] 一级可见边 {vis1List.Count} 条 × 二级可见边 {vis2List.Count} 条 配对" +
                (coplanarExtra > 0 ? $"（含同节点平行外一级面补扫 +{coplanarExtra}）" : ""));
            LogVisibleEdgeListBrief(swApp, view, "一级可见", vis1List);
            LogVisibleEdgeListBrief(swApp, view, "二级可见", vis2List);
        }

        static void LogVisibleEdgeListBrief(ISldWorks swApp, View view, string tag, List<Edge> edges)
        {
            if (!BendDimVerboseLog)
                return;

            if (edges.Count == 0)
            {
                Console.WriteLine($"    {tag}：无");
                return;
            }

            for (int i = 0; i < edges.Count; i++)
            {
                if (!TryGetEdgeLineEndpointsModel(edges[i], out var p0, out var p1, out var len)) continue;
                string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, edges[i]) ? "·视图中为点" : "";
                Console.WriteLine(
                    $"    {tag}[{i + 1}] L={len * 1000:F2} mm{edgeOn} " +
                    $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                    $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
            }
        }

        /// <summary>
        /// 一级面可见边 × 二级面可见边 配对标注（仅当两面均有 GetVisibleEntities 可拾取的 Edge 时成功）。
        /// </summary>
        static bool TryAddEdgeEdgeDrawingDimensionBetweenFaces(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face planeA,
            Face planeB,
            List<Edge> edgeCandidates1,
            List<Edge> edgeCandidates2,
            ref double textStaggerM,
            out string failReason,
            out bool usedHiddenEdgeSketchFallback,
            bool skipAbout90PlaneCheck = false,
            bool allowHiddenPrimaryEdgeSketchFallback = true,
            BendNode nodeForCoplanarLevel1 = null,
            bool allowEdgeOnInView = false,
            double[]? bendAxisForFaceDist = null,
            bool innerFirstToSecondaryPair = false,
            IEnumerable<Face> coplanarSpanAugmentFaces = null,
            bool skipGlobalMeasureDedup = false,
            bool interNodeOuterFirstPair = false,
            bool innerInnerFirstLevelPair = false,
            double? overrideExpectedFaceDistM = null)
        {
            failReason = "";
            usedHiddenEdgeSketchFallback = false;
            ExitDrawingSketchIfActive(swModel);

            if (!skipAbout90PlaneCheck &&
                IsAbout90DegreesBetweenPlanes(planeA, planeB, RightAngleSkipToleranceDeg))
            {
                failReason = "两面夹角约90°不标注";
                return false;
            }

            var axisForDist = bendAxisForFaceDist ?? nodeForCoplanarLevel1?.Axis;
            double expectedDistM = overrideExpectedFaceDistM ?? (innerInnerFirstLevelPair
                ? FaceToFaceDistanceForInnerInnerPair(planeA, planeB, axisForDist)
                : interNodeOuterFirstPair
                    ? FaceToFaceDistanceInterNode(planeA, planeB, axisForDist)
                    : FaceToFaceDistance(planeA, planeB, axisForDist, innerFirstToSecondaryPair));

            var vis1List = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates1, vis1List, allowEdgeOnInView);
            int coplanarExtra = 0;
            if (vis1List.Count == 0 && nodeForCoplanarLevel1 != null)
                coplanarExtra = AugmentVisibleEdgesFromCoplanarOuterFirstFaces(
                    swApp, view, planeA, nodeForCoplanarLevel1, vis1List);

            var vis2List = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates2, vis2List, allowEdgeOnInView);

            PruneEdgeOnEdgesFromList(swApp, view, vis1List, allowEdgeOnInView);
            PruneEdgeOnEdgesFromList(swApp, view, vis2List, allowEdgeOnInView);

            int spanExtra1 = 0;
            int spanExtra2 = 0;
            if (coplanarSpanAugmentFaces != null)
            {
                spanExtra1 = AugmentVisibleEdgesForCoplanarSpanDimension(
                    swApp, view, planeA, planeB, coplanarSpanAugmentFaces, expectedDistM, vis1List, bendAxisForFaceDist);
                spanExtra2 = AugmentVisibleEdgesForCoplanarSpanDimension(
                    swApp, view, planeB, planeA, coplanarSpanAugmentFaces, expectedDistM, vis2List, bendAxisForFaceDist);
            }

            bool isStepOrCross = innerFirstToSecondaryPair || innerInnerFirstLevelPair;
            bool preferSpanEdge = !isStepOrCross && (
                (interNodeOuterFirstPair &&
                 (expectedDistM >= InterNodeSpanPreferMinM || IsStepBandDistanceM(expectedDistM))) ||
                expectedDistM >= InterNodeLargeSpanPreferDistM);
            vis1List = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, vis1List, expectedDistM, allowEdgeOnInView, isStepOrCross, preferSpanEdge, bendAxisForFaceDist);
            vis2List = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, vis2List, expectedDistM, allowEdgeOnInView, isStepOrCross, preferSpanEdge, bendAxisForFaceDist);

            LogVisibleEdgePairingAttempt(swApp, view, vis1List, vis2List, coplanarExtra + spanExtra1 + spanExtra2);

            if (vis1List.Count == 0 && vis2List.Count == 0 && !allowHiddenPrimaryEdgeSketchFallback)
            {
                failReason = "一级与二级均无可见边可配";
                return false;
            }

            if (!allowHiddenPrimaryEdgeSketchFallback)
            {
                if (vis1List.Count == 0)
                {
                    failReason = vis2List.Count > 0
                        ? "一级面无可见边，无法与二级可见边配对"
                        : "一级面边不可见";
                    return false;
                }

                if (vis2List.Count == 0)
                {
                    failReason = "二级面无可见边，无法与一级可见边配对";
                    return false;
                }
            }

            if (vis1List.Count > 0 && vis2List.Count > 0)
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;

                var visPairs = new List<(Edge e1, Edge e2, double midSep, double sepErr)>();
                foreach (var visEdge1 in vis1List)
                {
                    foreach (var visEdge2 in vis2List)
                    {
                        if (ReferenceEquals(visEdge1, visEdge2)) continue;
                        if (!TryGetEdgeDrawingAnchorModel(swApp, view, visEdge1, out var mid1) || mid1 == null ||
                            !TryGetEdgeDrawingAnchorModel(swApp, view, visEdge2, out var mid2) || mid2 == null)
                            continue;
                        double sep = GetAnchorSeparationForFaceDistanceCheck(
                            swApp, view, mid1, mid2, planeA, planeB, bendAxisForFaceDist, expectedDistM);
                        visPairs.Add((visEdge1, visEdge2, sep, Math.Abs(sep - expectedDistM)));
                    }
                }

                visPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
                int pairAttempts = visPairs.Count;
                string? lastVisFail = null;

                foreach (var (visEdge1, visEdge2, midSep, sepErr) in visPairs)
                {
                    if (!interNodeOuterFirstPair &&
                        !IsVisibleEdgePairGeometricallyPlausible(
                            visEdge1, visEdge2, midSep, expectedDistM, out _))
                        continue;

                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, visEdge1, out var mid1) || mid1 == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, visEdge2, out var mid2) || mid2 == null ||
                        !TryGetDimensionLeaderSheetXYFromTwoModelPoints(swApp, view, mid1, mid2, ref textStaggerM, out var x, out var y))
                        continue;

                    swModel.ClearSelection2(true);
                    ((Entity)visEdge1).Select4(true, selData);
                    ((Entity)visEdge2).Select4(true, selData);

                    var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                    if (added == null)
                    {
                        ((Entity)visEdge2).Select4(false, selData);
                        ((Entity)visEdge1).Select4(true, selData);
                        added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                    }

                    if (added == null)
                    {
                        swModel.ClearSelection2(true);
                        continue;
                    }

                    string visLogTag = interNodeOuterFirstPair
                        ? $"节点间·边—边可见×可见 中点距{midSep * 1000:F1}mm"
                        : $"边—边 可见×可见 中点距{midSep * 1000:F1}mm";
                    if (FinalizeCreatedDimension(
                            swModel, added, expectedDistM,
                            visLogTag,
                            x, y, out var visFail, anchorSeparationM: midSep,
                            registerUniqueMeasure: !skipGlobalMeasureDedup))
                    {
                        swModel.ClearSelection2(true);
                        Console.WriteLine(
                            $"  [边—边] 配对成功（{pairAttempts} 组候选，两面距≈{expectedDistM * 1000:F1}mm，棱中点距≈{midSep * 1000:F1}mm）");
                        failReason = "";
                        return true;
                    }

                    swModel.ClearSelection2(true);
                    lastVisFail = visFail;
                }

                if (pairAttempts > 0)
                {
                    failReason = lastVisFail ?? "可见边组合均未通过校验";
                    if (BendDimVerboseLog)
                    {
                        Console.WriteLine(
                            $"  [边—边] 一级可见×二级可见共 {pairAttempts} 组，均未保留有效尺寸" +
                            (lastVisFail != null ? $"（末次:{lastVisFail}）" : "（棱中点距与两面距偏差>0.1mm 或 SystemValue 不符）"));
                    }
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback)
            {
                string interHiddenVisLogTag = interNodeOuterFirstPair ? "节点间·面约束点—边" : "面约束点—边";
                if (vis1List.Count == 0 && vis2List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 一级无可见边，已用一级面约束棱拾取 + 二级可见边 Select4 标注");
                    return true;
                }

                if (vis2List.Count == 0 && vis1List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 二级无可见边，已用二级面约束棱拾取 + 一级可见边 Select4 标注");
                    return true;
                }

                if (vis1List.Count == 0 && vis2List.Count == 0 &&
                    TryAddHiddenEdgesMidpointsPointToPointDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxisForFaceDist,
                        logTag: interNodeOuterFirstPair ? "节点间·外一级⊥棱中点SelectByRay" : "面约束棱—棱"))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 双侧无可见边，已用两侧面约束棱拾取标注");
                    return true;
                }

                // 一侧无可见边：隐藏侧 SelectByRay + 对侧可见边 Select4（40mm 等）
                if (vis1List.Count == 0 || vis2List.Count == 0)
                {
                    if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxisForFaceDist,
                            logTag: interNodeOuterFirstPair ? "节点间·外一级⊥棱中点SelectByRay" : "面约束棱—棱"))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 单侧无可见边，已用对侧可见边 Select4 + 本侧棱 SelectByRay 标注");
                        return true;
                    }
                }

                if (vis1List.Count > 0 && vis2List.Count > 0)
                {
                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用一级面约束棱 + 二级可见边 Select4 标注");
                        return true;
                    }

                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用二级面约束棱 + 一级可见边 Select4 标注");
                        return true;
                    }
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback &&
                ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg) &&
                TryAddParallelPlaneFacePointToPointDimension(
                    swApp, swModel, view, planeA, planeB, expectedDistM, ref textStaggerM, out var planePtFail,
                    skipGlobalMeasureDedup, "边—边回退·平行面点—点", bendAxisForFaceDist,
                    tryEdgeMidpointsFirst: false, allowNeighborEdgeFallback: false))
            {
                usedHiddenEdgeSketchFallback = true;
                failReason = "";
                Console.WriteLine("  [边—边] 边—边未成功，已用平行面拾取点 SelectByRay 标注");
                return true;
            }

            if (vis1List.Count == 0)
            {
                failReason = allowHiddenPrimaryEdgeSketchFallback
                    ? "一级面边不可见_SelectByRay回退失败"
                    : "一级面边不可见";
                return false;
            }

            if (vis2List.Count == 0)
            {
                failReason = allowHiddenPrimaryEdgeSketchFallback
                    ? "二级面边不可见_SelectByRay回退失败"
                    : "二级面边不可见";
                return false;
            }

            failReason = "AddDimension2返回空";
            return false;
        }

        /// <summary>取候选棱中图纸投影最长的一条的中点（模型空间）。</summary>
        static bool TryGetLongestEdgeMidpointModel(
            ISldWorks swApp, View view, IEnumerable<Edge> edges, out double[]? mid, out double lenM)
        {
            mid = null;
            lenM = 0;
            Edge? best = null;
            double bestSheetLen = 0;
            foreach (var e in edges)
            {
                if (e == null) continue;
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e)) continue;
                if (!TryGetEdgeProjectionLengths(swApp, view, e, out _, out var len2)) continue;
                if (len2 > bestSheetLen)
                {
                    bestSheetLen = len2;
                    best = e;
                }
            }

            if (best == null || bestSheetLen < 1e-6)
                return false;
            lenM = bestSheetLen;
            return TryGetEdgeDrawingAnchorModel(swApp, view, best, out mid) && mid != null;
        }

        /// <summary>草图锚点候选：排除图纸 XY 投影退化为点的棱，按投影长度优先。</summary>
        static List<Edge> OrderEdgeCandidatesForSketchAnchor(
            ISldWorks swApp, View view, IEnumerable<Edge> candidates)
        {
            return candidates
                .Select(e =>
                {
                    if (e == null || !TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                        return (e: (Edge)null, len3: 0.0, len2: 0.0);
                    return (e, len3, len2);
                })
                .Where(x => x.e != null && x.len3 > 1e-6 && x.len2 > VisibleEdgeEdgeOnSheetLenMaxM)
                .OrderByDescending(x => x.len2)
                .ThenByDescending(x => x.len3)
                .Select(x => x.e)
                .ToList();
        }

        static string EdgeOnOnlySketchAnchorFailReason =>
            "候选棱在视图中投影退化为点(边线)，不可用棱中点建草图锚点";

        /// <summary>SelectByRay：排除与折弯轴平行的棱；优先可见、长度接近期望面距的棱。</summary>
        static List<Edge> OrderEdgeCandidatesForSelectByRayAnchor(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            double expectedDistM = 0,
            double[]? bendAxis = null)
        {
            return candidates
                .Select(e =>
                {
                    if (e == null || IsEdgeParallelToBendAxis(e, bendAxis) ||
                        !TryGetEdgeLineEndpointsModel(e, out _, out _, out var len3))
                        return (e: (Edge)null, score: -1.0);
                    bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e);
                    double score = -Math.Abs(len3 - expectedDistM);
                    if (!edgeOn)
                        score += 0.05;
                    else
                        score -= 0.04;
                    if (FindVisibleEdge(swApp, view, e) != null)
                        score += 0.03;
                    return (e, score);
                })
                .Where(x => x.e != null)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

        /// <summary>三级台阶（~20 mm）：排除平行于折弯轴的棱；优先长度接近期望面距的可见棱。</summary>
        static List<Edge> OrderEdgeCandidatesForCrossArcStepDimension(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            double expectedDistM,
            double[]? bendAxis = null)
        {
            return OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, candidates, expectedDistM, bendAxis);
        }

        static void BendDimDebugRecordEdgeAnchorCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> edges,
            string context,
            int maxEdges = 4)
        {
            if (!BendDimDebugDrawSelectByRayPoints && !BendDimDebugDrawNonParallelEdgeMidpoints)
                return;

            int n = 0;
            foreach (var e in edges)
            {
                if (e == null || n >= maxEdges)
                    break;
                if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len))
                    continue;
                if (!TryGetEdgeMidpointModel(e, out var mid) || mid == null)
                    continue;
                if (BendDimDebugDrawSelectByRayPoints)
                {
                    string lenTag = $"{len * 1000:F1}mm";
                    string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e) ? "边线" : "棱";
                    BendDimRecordAnchorCandidateProbe(swApp, view, mid, $"{edgeOn}·中点·L={lenTag}", context);
                }

                n++;
            }
        }

        /// <summary>
        /// 两侧候选棱在视图中均不可见：各棱限定在所属面上拾取后 AddDimension2（不建草图点）。
        /// </summary>
        static bool TryAddHiddenEdgesMidpointsPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            List<Edge> edgeCandidatesA,
            Face faceB,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            bool allowParallelPlaneFallback = true,
            string logTag = "面约束棱—棱")
        {
            failReason = "";
            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesA, expectedDistM, bendAxis);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesB, expectedDistM, bendAxis);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, orderedA, "双侧棱·A", 3);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, orderedB, "双侧棱·B", 3);
            if (orderedA.Count == 0 || orderedB.Count == 0)
            {
                failReason = orderedA.Count == 0 && orderedB.Count == 0
                    ? "两侧均无候选棱"
                    : orderedA.Count == 0 ? "一侧无候选棱" : "对侧无候选棱";
                return false;
            }

            var rankedPairs = new List<(Edge ea, Edge eb, double sepErr)>();
            foreach (var ea in orderedA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in orderedB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midEa) || midEa == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midEb) || midEb == null)
                        continue;
                    double sepErr = 0;
                    if (!interNodePair)
                    {
                        if (!AreModelPointsPlausibleForHiddenFallback(
                                midEa, midEb, expectedDistM, out var sepM, swApp, view, faceA, faceB, bendAxis,
                                false))
                            continue;
                        sepErr = Math.Abs(sepM - expectedDistM);
                    }

                    rankedPairs.Add((ea, eb, sepErr));
                }
            }

            if (interNodePair && rankedPairs.Count == 0)
            {
                foreach (var ea in orderedA)
                {
                    if (!EdgeIsAdjacentToFace(ea, faceA))
                        continue;
                    foreach (var eb in orderedB)
                    {
                        if (!EdgeIsAdjacentToFace(eb, faceB))
                            continue;
                        rankedPairs.Add((ea, eb, 0));
                    }
                }
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            string? lastFail = null;
            foreach (var (ea, eb, _) in rankedPairs)
            {
                if (TryAddDimensionBetweenEdgesOnFaces(
                        swApp, swModel, view, faceA, ea, faceB, eb, expectedDistM, ref textStaggerM, out var oneFail,
                        logTag, skipGlobalMeasureDedup, bendAxis))
                    return true;
                lastFail = oneFail;
            }

            if (TryAddInterNodeDimensionViaRankedEdgeMidpoints(
                    swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM, bendAxis,
                    ref textStaggerM, out var interNodeEdgeFail, skipGlobalMeasureDedup))
                return true;

            string? planePtFail = null;
            if (allowParallelPlaneFallback &&
                ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg) &&
                TryAddParallelPlaneFacePointToPointDimension(
                    swApp, swModel, view, faceA, faceB, expectedDistM, ref textStaggerM, out planePtFail,
                    skipGlobalMeasureDedup, "面约束平行面点—点", bendAxis, tryEdgeMidpointsFirst: false))
                return true;

            failReason = lastFail ?? planePtFail ?? "面约束棱—棱均未成功";
            return false;
        }

        /// <summary>
        /// 一侧不可见、一侧可见：隐藏侧棱限定在 hiddenFace 上拾取；可见侧用 Select4 绑定工程图边（不盲目 SelectByRay）。
        /// </summary>
        static bool TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hiddenFace,
            List<Edge> hiddenFaceEdgeCandidates,
            Face visibleFace,
            List<Edge> visibleDrawingEdges,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool allowEdgeOnInView = false,
            bool preferSpanEdge = false,
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            string logTag = "面约束点—边")
        {
            failReason = "";
            if (hiddenFaceEdgeCandidates == null || hiddenFaceEdgeCandidates.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            if (visibleDrawingEdges == null || visibleDrawingEdges.Count == 0)
            {
                failReason = "对侧无可见边";
                return false;
            }

            var ordered = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, hiddenFaceEdgeCandidates, expectedDistM, bendAxis);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, ordered, "隐藏侧棱", 3);
            if (ordered.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            var orderedVis = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, visibleDrawingEdges, expectedDistM, allowEdgeOnInView, false, preferSpanEdge, bendAxis);
            if (orderedVis.Count == 0)
            {
                failReason = "对侧可见边均不适合该面距配对";
                return false;
            }

            string? lastFail = null;
            foreach (var modelEdge in ordered)
            {
                if (!EdgeIsAdjacentToFace(modelEdge, hiddenFace))
                    continue;

                if (!TryGetEdgeDrawingAnchorModel(swApp, view, modelEdge, out var modelMid) || modelMid == null)
                    continue;

                foreach (var visEdge in orderedVis)
                {
                    if (!preferSpanEdge &&
                        TryGetEdgeLineEndpointsModel(visEdge, out _, out _, out var visLen3) &&
                        expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM &&
                        visLen3 < expectedDistM * 0.2)
                        continue;

                    if (TryAddSketchPointToVisibleEdgeDimension(
                            swApp, swModel, view,
                            hiddenFace, modelEdge, modelMid,
                            visibleFace, visEdge, null,
                            expectedDistM,
                            ref textStaggerM, out var oneFail, logTag))
                        return true;
                    lastFail = oneFail;
                }
            }

            failReason = lastFail ?? $"{logTag}均未成功";
            return false;
        }

        /// <summary>两面各一条棱：拾取限定在各自面上，AddDimension2。</summary>
        static bool TryAddDimensionBetweenEdgesOnFaces(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Edge edgeA,
            Face faceB,
            Edge edgeB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            string logTag = "面约束棱—棱",
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null)
        {
            failReason = "";
            if (!EdgeIsAdjacentToFace(edgeA, faceA))
            {
                failReason = "A棱不属于指定面";
                return false;
            }

            if (!EdgeIsAdjacentToFace(edgeB, faceB))
            {
                failReason = "B棱不属于指定面";
                return false;
            }

            if (!TryGetEdgeDrawingAnchorModel(swApp, view, edgeA, out var midA) || midA == null)
            {
                failReason = "A棱锚点无效";
                return false;
            }

            if (!TryGetEdgeDrawingAnchorModel(swApp, view, edgeB, out var midB) || midB == null)
            {
                failReason = "B棱锚点无效";
                return false;
            }

            bool interNodePair = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            double anchorSepM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, midA, midB, faceA, faceB, bendAxis, expectedDistM);
            if (!interNodePair &&
                !AreModelPointsPlausibleForHiddenFallback(
                    midA, midB, expectedDistM, out anchorSepM, swApp, view, faceA, faceB, bendAxis, false))
            {
                failReason = $"棱中点距{anchorSepM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceA, edgeA, false, out failReason, bendAxis))
                    return false;

                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceB, edgeB, true, out failReason, bendAxis))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                bool ok = FinalizeCreatedDimension(
                    swModel, added, expectedDistM, logTag, x, y, out failReason,
                    anchorSeparationM: anchorSepM,
                    registerUniqueMeasure: !skipGlobalMeasureDedup);
                swModel.ClearSelection2(true);
                return ok;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>
        /// 节点内两内圆弧一级面「一级面间」：边—边失败后，用内圆柱弧中点与各二级面可见直边尝试草图点路径（与一级—二级不平行回退一致），不使用对侧一级面棱。
        /// 同一 <paramref name="node"/> 上同一二级面与内弧点的组合在 <paramref name="dimensionedPairs"/> 中只成功一次，避免与后续一级—二级内弧路径重复。
        /// </summary>
        static bool TryInnerArcMidpointToNodeSecondaryForInnerInnerPair(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            int nodeIndex,
            Face faceA,
            Face faceB,
            double[] axis,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            out string? lastFailDetail)
        {
            lastFailDetail = null;
            if (node.SecondaryFaces == null || node.SecondaryFaces.Count == 0)
            {
                lastFailDetail = "无二级面";
                return false;
            }

            if (BendNodeIsAbout90Degrees(node))
            {
                lastFailDetail = "折弯角约90°跳过内弧一级面间";
                return false;
            }

            if (node.InnerCylinderFace != null)
            {
                bool allSecondaryArcDuped = true;
                foreach (var item in node.SecondaryFaces)
                {
                    if (item.face == null)
                    {
                        allSecondaryArcDuped = false;
                        break;
                    }

                    var k0 = GetFacePairKey(node.InnerCylinderFace, item.face, InnerArcPointSecondaryDedupeLevel);
                    if (!dimensionedPairs.Contains(k0))
                    {
                        allSecondaryArcDuped = false;
                        break;
                    }
                }

                if (allSecondaryArcDuped)
                {
                    lastFailDetail = "内弧中点二级已标注";
                    return false;
                }
            }

            string? lastPtTry = null;
            bool anySecondaryVisible = false;
            foreach (var item in node.SecondaryFaces)
            {
                var secFace = item.face;
                if (node.InnerCylinderFace != null && secFace != null)
                {
                    var dedupeKey = GetFacePairKey(node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel);
                    if (dimensionedPairs.Contains(dedupeKey))
                        continue;
                }

                if (node.InnerCylinderFace != null && secFace != null)
                {
                    var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                    if (!string.IsNullOrEmpty(arcAttemptKey) && dimensionedPairs.Contains(arcAttemptKey))
                        continue;
                }

                var edgeCandidates2 = GetEdgesForDimension(secFace, axis, item.level, false, swApp, view, allowEdgeOnInView: true);
                foreach (var e2 in edgeCandidates2)
                {
                    if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                        continue;

                    var visEdge2 = FindVisibleEdge(swApp, view, e2);
                    Edge modelEdge2 = null;
                    if (visEdge2 != null)
                        modelEdge2 = e2;
                    else if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e2, allowEdgeOnInView: true))
                        continue;
                    else
                        modelEdge2 = e2;
                    anySecondaryVisible = true;

                    if (TryAddInnerArcCenterPointToSecondaryEdgeDimension(
                            swApp, swModel, view, node, nodeIndex,
                            faceA, secFace, visEdge2, modelEdge2, xformData, ref textStaggerM,
                            out var ptFail))
                    {
                        if (node.InnerCylinderFace != null && secFace != null)
                        {
                            dimensionedPairs.Add(
                                GetFacePairKey(node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel));
                            var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                            if (!string.IsNullOrEmpty(arcAttemptKey))
                                dimensionedPairs.Add(arcAttemptKey);
                        }

                        return true;
                    }

                    lastPtTry = ptFail;
                    if (node.InnerCylinderFace != null && secFace != null)
                    {
                        var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                        if (!string.IsNullOrEmpty(arcAttemptKey))
                            dimensionedPairs.Add(arcAttemptKey);
                    }

                    break;
                }
            }

            lastFailDetail = anySecondaryVisible
                ? (lastPtTry ?? "内弧中点-二级边路径未知失败")
                : "二级面候选边在视图中均不可见";
            return false;
        }

        const double InnerInnerAngleMatchSlackDeg = 2.5;

        static double AcuteAngleBetweenLineDirectionsDegrees(double[] p0, double[] p1, double[] q0, double[] q1)
        {
            var u = NormalizeVector3(new[] { p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2] });
            var v = NormalizeVector3(new[] { q1[0] - q0[0], q1[1] - q0[1], q1[2] - q0[2] });
            if (u == null || v == null)
                return double.NaN;
            double c = Math.Abs(Dot3(u, v));
            c = Math.Min(1.0, Math.Max(-1.0, c));
            return Math.Acos(c) * 180.0 / Math.PI;
        }

        static bool IsEdgeDirectionPlausibleForBendAngle(
            Edge edgeA,
            Edge edgeB,
            double expectedAngleDeg)
        {
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                return true;
            if (!TryGetEdgeLineEndpointsModel(edgeA, out var a0, out var a1, out _) ||
                !TryGetEdgeLineEndpointsModel(edgeB, out var b0, out var b1, out _))
                return true;

            double acute = AcuteAngleBetweenLineDirectionsDegrees(a0, a1, b0, b1);
            if (double.IsNaN(acute))
                return true;

            foreach (var exp in new[] { expectedAngleDeg, 180.0 - expectedAngleDeg })
            {
                if (Math.Abs(acute - exp) <= InnerInnerAngleMatchSlackDeg + 5.0)
                    return true;
            }

            return false;
        }

        static bool IsAngularValuePlausibleDeg(double measuredDeg, double expectedDeg, out string why)
        {
            why = "";
            if (double.IsNaN(expectedDeg) || expectedDeg <= 0)
                return true;

            double Diff(double a, double b) => Math.Abs(a - b);
            var candidates = new[]
            {
                expectedDeg,
                180.0 - expectedDeg,
                360.0 - expectedDeg
            };
            foreach (var exp in candidates)
            {
                if (Diff(measuredDeg, exp) <= InnerInnerAngleMatchSlackDeg)
                    return true;
            }

            why = $"测量{measuredDeg:F1}°与折弯角{expectedDeg:F1}°不符(容差{InnerInnerAngleMatchSlackDeg:F1}°)";
            return false;
        }

        static bool FinalizeCreatedAngularDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedAngleDeg,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (TryGetDisplayDimensionSystemValueM(added, out var measuredRad))
            {
                double measuredDeg = measuredRad * 180.0 / Math.PI;
                if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                    !IsAngularValuePlausibleDeg(measuredDeg, expectedAngleDeg, out var why))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason = why;
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure && !TryRegisterUniqueMeasureValue(measuredRad, out failReason))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }
            }

            LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
            return true;
        }

        /// <summary>
        /// 两内弧一级面之间标角度：各面一条与折弯轴非平行的棱，在棱中点用 SelectByRay 拾取（限定所属面），再 AddDimension2。
        /// </summary>
        static bool TryAddInnerInnerAngularDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double[] axis,
            double expectedAngleDeg,
            ref double textStaggerM,
            out string failReason)
        {
            failReason = "";
            var edgesA = GetEdgesForInnerInnerDimension(faceA, axis, "一级面间A", swApp, view);
            var edgesB = GetEdgesForInnerInnerDimension(faceB, axis, "一级面间B", swApp, view);
            PruneEdgesSharedWithOtherFace(edgesA, faceB);
            PruneEdgesSharedWithOtherFace(edgesB, faceA);
            PruneEdgeOnEdgesFromList(swApp, view, edgesA, allowEdgeOnInView: true);
            PruneEdgeOnEdgesFromList(swApp, view, edgesB, allowEdgeOnInView: true);

            if (edgesA.Count == 0 || edgesB.Count == 0)
            {
                failReason = edgesA.Count == 0 && edgesB.Count == 0
                    ? "两侧均无与折弯轴足够偏离的直边"
                    : edgesA.Count == 0 ? "A面无可用直边" : "B面无可用直边";
                return false;
            }

            var ranked = new List<(Edge ea, Edge eb, int visScore, double angErr)>();
            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!IsEdgeDirectionPlausibleForBendAngle(ea, eb, expectedAngleDeg))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midA) || midA == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midB) || midB == null)
                        continue;

                    double angErr = 0;
                    if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                        TryGetEdgeLineEndpointsModel(ea, out var a0, out var a1, out _) &&
                        TryGetEdgeLineEndpointsModel(eb, out var b0, out var b1, out _))
                    {
                        double acute = AcuteAngleBetweenLineDirectionsDegrees(a0, a1, b0, b1);
                        if (!double.IsNaN(acute))
                        {
                            angErr = Math.Min(
                                Math.Abs(acute - expectedAngleDeg),
                                Math.Abs(acute - (180.0 - expectedAngleDeg)));
                        }
                    }

                    int vis = 0;
                    if (FindVisibleEdge(swApp, view, ea) != null)
                        vis++;
                    if (FindVisibleEdge(swApp, view, eb) != null)
                        vis++;
                    ranked.Add((ea, eb, vis, angErr));
                }
            }

            if (ranked.Count == 0)
            {
                failReason = "无可用棱中点配对";
                return false;
            }

            ranked.Sort((a, b) =>
            {
                if (a.visScore != b.visScore)
                    return b.visScore.CompareTo(a.visScore);
                return a.angErr.CompareTo(b.angErr);
            });

            string? lastFail = null;
            foreach (var (ea, eb, _, angErr) in ranked)
            {
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midEa) || midEa == null ||
                    !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midEb) || midEb == null)
                    continue;

                ExitDrawingSketchIfActive(swModel);
                swModel.ClearSelection2(true);

                if (!TrySelectEdgeOnAnchorByRay(swModel, swApp, view, ea, faceA, false, out var failA))
                {
                    lastFail = $"A棱中点SelectByRay:{failA}";
                    swModel.ClearSelection2(true);
                    continue;
                }

                if (!TrySelectEdgeOnAnchorByRay(swModel, swApp, view, eb, faceB, true, out var failB))
                {
                    lastFail = $"B棱中点SelectByRay:{failB}";
                    swModel.ClearSelection2(true);
                    continue;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midEa, midEb, ref textStaggerM, out var x, out var y))
                {
                    lastFail = "尺寸放置点(图纸坐标)计算失败";
                    swModel.ClearSelection2(true);
                    continue;
                }

                var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (FinalizeCreatedAngularDimension(
                        swModel, added, expectedAngleDeg, "节点内一级面间·角度", x, y, out lastFail,
                        registerUniqueMeasure: false))
                {
                    swModel.ClearSelection2(true);
                    Console.WriteLine(
                        $"  [一级面间·角度] SelectByRay棱中点已创建（期望≈{expectedAngleDeg:F1}°，棱夹角误差≈{angErr:F1}°）");
                    failReason = "";
                    return true;
                }

                swModel.ClearSelection2(true);
            }

            failReason = lastFail ?? "棱中点SelectByRay角度标注均未成功";
            return false;
        }

        /// <summary>
        /// 非约 90° 节点内：两相交一级面之间标角度（2823↔1996 等），不标线性面距。
        /// </summary>
        static int TryDimensionNodeInnerInnerFirstLevelPair(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            Face faceA,
            Face faceB,
            double[] axis,
            ref double textStaggerM,
            string nodeCtx,
            Dictionary<string, int> reasonStats,
            HashSet<string> dimensionedPairs,
            out string? lastBlockReason)
        {
            lastBlockReason = null;
            ExitDrawingSketchIfActive(swModel);

            if (BendNodeIsAbout90Degrees(node))
            {
                lastBlockReason = "折弯角约90°跳过内弧一级面间";
                AddReason(reasonStats, "节点内一级面间_折弯角约90跳过", nodeCtx);
                return 0;
            }

            var keyEdge = GetFacePairKey(faceA, faceB, "节点内一级面间|角度");
            if (dimensionedPairs.Contains(keyEdge))
                return 0;

            if (!TryGetPlaneUnitNormal(faceA, out var nAx, out var nAy, out var nAz) ||
                !TryGetPlaneUnitNormal(faceB, out var nBx, out var nBy, out var nBz))
            {
                lastBlockReason = "一级面无法线向";
                AddReason(reasonStats, "节点内一级面间_面无法向", nodeCtx);
                return 0;
            }

            double planeAcuteDeg = AcuteAngleBetweenPlanesDegrees(
                new[] { nAx, nAy, nAz }, new[] { nBx, nBy, nBz });
            int sharedEdgeCount = CollectSharedLineEdgesBetweenFaces(faceA, faceB).Count;
            Console.WriteLine(
                $"  [一级面间] 两面锐角 {planeAcuteDeg:F1}°，公共棱 {sharedEdgeCount} 条（SelectByRay 两棱中点标角度）");

            double expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(node.BendAngleDeg);
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(planeAcuteDeg);

            if (TryAddInnerInnerAngularDimension(
                    swApp, swModel, view, faceA, faceB, axis, expectedAngleDeg, ref textStaggerM, out var angFail))
            {
                dimensionedPairs.Add(keyEdge);
                Console.WriteLine($"节点内一级面间（独立）角度尺寸已创建（期望≈{expectedAngleDeg:F1}°）");
                AddReason(reasonStats, "节点内一级面间_配对成功_角度", nodeCtx);
                return 1;
            }

            lastBlockReason = angFail;
            Console.WriteLine($"节点内一级面间（独立）角度标注未成功：{angFail}");
            if (angFail == "AddDimension2返回空")
                AddReason(reasonStats, "节点内一级面间_AddDimension2返回空", nodeCtx);
            else if (angFail == "尺寸放置点(图纸坐标)计算失败")
                AddReason(reasonStats, "节点内一级面间_尺寸放置点计算失败", nodeCtx);
            else if (angFail != null && angFail.Contains("SelectByRay"))
                AddReason(reasonStats, "节点内一级面间_棱中点SelectByRay失败", nodeCtx);
            else
                AddReason(reasonStats, $"节点内一级面间_角度标注失败({angFail})", nodeCtx);

            return 0;
        }

        const string CrossArcFirstSecondaryLevel = "一级—三级面";

        /// <summary>折弯图中与 <paramref name="nodeIndex"/> 通过共享一级面相连的邻接节点。</summary>
        static IEnumerable<(int neighborIndex, BendEdge edge, BendNode neighbor)> EnumerateGraphNeighborBends(
            int nodeIndex,
            List<BendEdge> graphEdges,
            List<BendNode> nodes)
        {
            if (graphEdges == null || nodes == null)
                yield break;

            foreach (var ge in graphEdges)
            {
                if (ge.NodeA == nodeIndex)
                    yield return (ge.NodeB, ge, nodes[ge.NodeB]);
                else if (ge.NodeB == nodeIndex)
                    yield return (ge.NodeA, ge, nodes[ge.NodeA]);
            }
        }

    }
}
