using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        static void ResetBendDimSelectByRayDebug()
        {
            _selectByRayProbes.Clear();
            BendDimSelectByRayVisualScope.Reset();
        }

        /// <summary>标注尝试期间绑定 SelectByRay 探针到折弯图节点或图边（仅实际 SW SelectByRay 调用会记录）。</summary>
        sealed class BendDimSelectByRayVisualScope : IDisposable
        {
            readonly BendDimSelectByRayVisualScope? _previous;
            public int NodeIndex { get; }
            public string EdgeCtx { get; }
            public string LogTag { get; set; }

            BendDimSelectByRayVisualScope(
                int nodeIndex,
                string edgeCtx,
                string logTag,
                BendDimSelectByRayVisualScope? previous)
            {
                NodeIndex = nodeIndex;
                EdgeCtx = edgeCtx ?? "";
                LogTag = logTag ?? "";
                _previous = previous;
            }

            static BendDimSelectByRayVisualScope? _current;

            public static BendDimSelectByRayVisualScope? Current => _current;

            public static void Reset()
            {
                _current = null;
            }

            public static BendDimSelectByRayVisualScope Push(int nodeIndex = -1, string edgeCtx = "", string logTag = "")
            {
                var scope = new BendDimSelectByRayVisualScope(nodeIndex, edgeCtx, logTag, _current);
                _current = scope;
                return scope;
            }

            public static void SetLogTag(string logTag)
            {
                if (_current != null)
                    _current.LogTag = logTag ?? "";
            }

            public void Dispose()
            {
                if (_current == this)
                    _current = _previous;
            }
        }

        static bool IsActualSelectByRayProbe(BendDimSelectByRayProbe probe) =>
            probe != null &&
            !string.IsNullOrEmpty(probe.RayTag) &&
            !probe.RayTag.StartsWith("候选·", StringComparison.Ordinal);

        static (Dictionary<int, List<BendDimSelectByRayProbe>> ByNode, Dictionary<string, List<BendDimSelectByRayProbe>> ByEdge)
            BuildSelectByRayProbeVisualIndex()
        {
            var byNode = new Dictionary<int, List<BendDimSelectByRayProbe>>();
            var byEdge = new Dictionary<string, List<BendDimSelectByRayProbe>>();
            foreach (var probe in _selectByRayProbes.Where(IsActualSelectByRayProbe))
            {
                if (!string.IsNullOrEmpty(probe.EdgeCtx))
                {
                    if (!byEdge.TryGetValue(probe.EdgeCtx, out var edgeList))
                        byEdge[probe.EdgeCtx] = edgeList = new List<BendDimSelectByRayProbe>();
                    edgeList.Add(probe);
                    continue;
                }

                if (probe.NodeIndex >= 0)
                {
                    if (!byNode.TryGetValue(probe.NodeIndex, out var nodeList))
                        byNode[probe.NodeIndex] = nodeList = new List<BendDimSelectByRayProbe>();
                    nodeList.Add(probe);
                }
            }

            return (byNode, byEdge);
        }

        static string FormatSelectByRaySheetPoint(BendDimSelectByRayProbe probe)
        {
            if (double.IsNaN(probe.SheetX))
                return "—";
            return $"({probe.SheetX * 1000:F0},{probe.SheetY * 1000:F0})";
        }

        static string FormatSelectByRayProbePairCoords(
            BendDimSelectByRayProbe first,
            BendDimSelectByRayProbe? second = null) =>
            second == null
                ? FormatSelectByRaySheetPoint(first)
                : $"{FormatSelectByRaySheetPoint(first)}{FormatSelectByRaySheetPoint(second)}";

        /// <summary>按调用顺序两两成对（双边建尺一次 SelectByRay×2）；不去重，允许坐标叠加。</summary>
        static List<string> FormatSelectByRayProbePairLines(IReadOnlyList<BendDimSelectByRayProbe> probes)
        {
            var lines = new List<string>();
            if (probes == null || probes.Count == 0)
                return lines;

            for (int i = 0; i < probes.Count; i += 2)
            {
                var a = probes[i];
                var b = i + 1 < probes.Count ? probes[i + 1] : null;
                string tag = !string.IsNullOrEmpty(a.LogTag)
                    ? a.LogTag
                    : (!string.IsNullOrEmpty(a.Context) ? a.Context : a.RayTag);
                bool ok = a.SelectOk && (b == null || b.SelectOk);
                lines.Add($"SelectByRay {(ok ? "OK" : "FAIL")} · {tag} · {FormatSelectByRayProbePairCoords(a, b)}");
            }

            return lines;
        }

        static string FormatSelectByRayProbeVisualLine(BendDimSelectByRayProbe probe)
        {
            string tag = !string.IsNullOrEmpty(probe.LogTag)
                ? probe.LogTag
                : (!string.IsNullOrEmpty(probe.Context) ? probe.Context : probe.RayTag);
            return $"SelectByRay {(probe.SelectOk ? "OK" : "FAIL")} · {tag}/{probe.RayTag} · {FormatSelectByRaySheetPoint(probe)}";
        }

        static string FormatSelectByRayVisualSummary(IReadOnlyList<BendDimSelectByRayProbe> probes)
        {
            if (probes == null || probes.Count == 0)
                return "";

            var pairCoords = new List<string>();
            for (int i = 0; i < probes.Count; i += 2)
            {
                var a = probes[i];
                var b = i + 1 < probes.Count ? probes[i + 1] : null;
                pairCoords.Add(FormatSelectByRayProbePairCoords(a, b));
            }

            int pairCount = pairCoords.Count;
            int rayCount = probes.Count;
            return $" · SelectByRay×{pairCount}({rayCount}次) " + string.Join(" · ", pairCoords);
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
                if (axis == null || !IsBendAxisPerpendicularToDrawingViewPlane(axis, xformData))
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
            string context,
            int nodeIndex = -1)
        {
            if ((!BendDimDebugDrawSelectByRayPoints && !BendDimExportSelectByRayVisualization) ||
                model3 == null || model3.Length < 3)
                return;

            double sheetX = double.NaN;
            double sheetY = double.NaN;
            if (swApp != null && view != null &&
                TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                sheetX = sx;
                sheetY = sy;
            }

            var scope = BendDimSelectByRayVisualScope.Current;
            string edgeCtx = scope?.EdgeCtx ?? "";
            string logTag = scope?.LogTag ?? "";
            int resolvedNode = nodeIndex;
            if (resolvedNode < 0 && scope != null && scope.NodeIndex >= 0)
                resolvedNode = scope.NodeIndex;
            if (!string.IsNullOrEmpty(edgeCtx))
                resolvedNode = -1;

            _selectByRayProbes.Add(new BendDimSelectByRayProbe
            {
                Index = _selectByRayProbes.Count + 1,
                NodeIndex = resolvedNode,
                EdgeCtx = edgeCtx,
                LogTag = logTag,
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
            if (!BendDimVerboseLog)
            {
                return;
            }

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

        /// <summary>
        /// 非90° 一级面间角度标注放置诊断：收集 A板棱中点/B折边弧中点/C内弧中点 三点、
        /// 外接圆圆心与实际放置点，控制台打印坐标并登记条目（SVG 由
        /// <see cref="BendDimSaveAngleLeaderDebugSvgs"/> 在可视化阶段写出并入库，供 TS 页面展示）。
        /// </summary>
        static void BendDimDumpAngleLeaderDebug(
            ISldWorks swApp,
            View view,
            BendNode node,
            double[] modelA,
            double[] modelB,
            double leaderSheetX,
            double leaderSheetY,
            string leaderMode)
        {
            try
            {
                if (node?.BendFeature == null || modelA == null || modelB == null)
                    return;

                double[]? arcModel = null;
                if (node.InnerCylinderFace != null)
                    TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out arcModel);
                if (arcModel == null ||
                    !TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay) ||
                    !TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by) ||
                    !TryModelPointToSheetXY(swApp, view, arcModel, out var cx, out var cy))
                    return;

                double axM = ax * 1000.0, ayM = ay * 1000.0;
                double bxM = bx * 1000.0, byM = by * 1000.0;
                double cxM = cx * 1000.0, cyM = cy * 1000.0;
                double d = 2.0 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by));
                bool degenerate = Math.Abs(d) < 1e-12;
                double oxM = double.NaN, oyM = double.NaN;
                if (!degenerate)
                {
                    double a2 = ax * ax + ay * ay;
                    double b2 = bx * bx + by * by;
                    double c2 = cx * cx + cy * cy;
                    oxM = (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d * 1000.0;
                    oyM = (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d * 1000.0;
                }

                double sepMm = Distance2D(axM, ayM, bxM, byM);
                double reachMm = double.IsNaN(oxM)
                    ? double.NaN
                    : Distance2D(oxM, oyM, (axM + bxM) * 0.5, (ayM + byM) * 0.5);
                double lxM = leaderSheetX * 1000.0;
                double lyM = leaderSheetY * 1000.0;
                double expectedDeg = double.IsNaN(node.BendAngleDeg)
                    ? 0
                    : ResolveInnerInnerDisplayAngleDeg(node.BendAngleDeg);
                string nodeName = node.BendFeature.Name ?? "?";
                Console.WriteLine(
                    $"[benddim 角度放置调试] {nodeName} · 期望{expectedDeg:F1}° · " +
                    $"A板棱中点({axM:F1},{ayM:F1}) · B折边弧中点({bxM:F1},{byM:F1}) · C内弧中点({cxM:F1},{cyM:F1}) mm · " +
                    (degenerate
                        ? "三点共线(退化)"
                        : $"外接圆圆心({oxM:F1},{oyM:F1}) · 距锚点中点{reachMm:F1}mm(锚距{sepMm:F1}mm)") +
                    $" · 实际放置({lxM:F1},{lyM:F1})距中点{Distance2D(lxM, lyM, (axM + bxM) * 0.5, (ayM + byM) * 0.5):F1}mm · 放置模式={leaderMode}");

                _bendDimAngleLeaderDebugEntries ??= new List<BendDimAngleLeaderDebugEntry>();
                _bendDimAngleLeaderDebugEntries.Add(new BendDimAngleLeaderDebugEntry
                {
                    NodeName = nodeName,
                    ExpectedDeg = expectedDeg,
                    Ax = axM,
                    Ay = ayM,
                    Bx = bxM,
                    By = byM,
                    Cx = cxM,
                    Cy = cyM,
                    Ox = oxM,
                    Oy = oyM,
                    Degenerate = degenerate,
                    SepMm = sepMm,
                    ReachMm = reachMm,
                    Lx = lxM,
                    Ly = lyM,
                    LeaderMode = leaderMode
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BendDimLogVerbose($"[benddim 角度放置调试] 记录失败: {ex.Message}");
            }
        }

        /// <summary>可视化阶段：把角度放置诊断条目写成 SVG（零件可见轮廓线 + A/B/C 三点 + 外接圆圆心 + 实际放置点），供入库后在 TS 页面查看。</summary>
        static void BendDimSaveAngleLeaderDebugSvgs(ISldWorks? swApp, View? view)
        {
            try
            {
                if (_bendDimAngleLeaderDebugEntries == null || _bendDimAngleLeaderDebugEntries.Count == 0)
                    return;

                // 零件可见直线段（图纸坐标，米）→ mm；弧/圆边不在此列，由 C 点标注弧位置
                var partSegs = new List<(double x0, double y0, double x1, double y1)>();
                if (swApp != null && view != null)
                {
                    foreach (var seg in CollectBendFsVisibleStraightSegmentsSheet2D(swApp, view))
                    {
                        if (double.IsNaN(seg.X0) || double.IsNaN(seg.Y0) ||
                            double.IsNaN(seg.X1) || double.IsNaN(seg.Y1))
                            continue;
                        partSegs.Add((seg.X0 * 1000.0, seg.Y0 * 1000.0, seg.X1 * 1000.0, seg.Y1 * 1000.0));
                    }
                }

                string dir = GetBendDimSourceDirectory();
                Directory.CreateDirectory(dir);
                foreach (var e in _bendDimAngleLeaderDebugEntries)
                {
                    var pts = new List<(double x, double y, string label, string color)>
                    {
                        (e.Ax, e.Ay, "A 板棱中点", "#d33"),
                        (e.Bx, e.By, "B 折边弧中点", "#36c"),
                        (e.Cx, e.Cy, "C 内弧中点", "#2a7"),
                        (e.Lx, e.Ly, $"L 实际放置({e.LeaderMode})", "#e80")
                    };

                    double minX = pts.Min(p => p.x), maxX = pts.Max(p => p.x);
                    double minY = pts.Min(p => p.y), maxY = pts.Max(p => p.y);
                    if (partSegs.Count > 0)
                    {
                        minX = Math.Min(minX, partSegs.Min(s => Math.Min(s.x0, s.x1)));
                        maxX = Math.Max(maxX, partSegs.Max(s => Math.Max(s.x0, s.x1)));
                        minY = Math.Min(minY, partSegs.Min(s => Math.Min(s.y0, s.y1)));
                        maxY = Math.Max(maxY, partSegs.Max(s => Math.Max(s.y0, s.y1)));
                    }
                    double pad = Math.Max(30.0, Math.Max(maxX - minX, maxY - minY) * 0.1);
                    minX -= pad; minY -= pad; maxX += pad; maxY += pad;
                    double w = maxX - minX, h = maxY - minY;
                    double scale = Math.Min(1400.0 / w, 900.0 / h);
                    double W = w * scale, H = h * scale;
                    double Tx(double x) => (x - minX) * scale;
                    double Ty(double y) => H - (y - minY) * scale;

                    var sb = new StringBuilder();
                    sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{W:F0}\" height=\"{H:F0}\" viewBox=\"0 0 {W:F0} {H:F0}\">");
                    sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>");
                    sb.AppendLine(
                        $"<text x=\"10\" y=\"22\" font-family=\"Microsoft YaHei UI, sans-serif\" font-size=\"15\" fill=\"#111\">" +
                        $"benddim 角度放置调试 · {SecurityElementEscape(e.NodeName)} · 期望{e.ExpectedDeg:F1}° · 图纸mm" +
                        (partSegs.Count > 0 ? $" · 零件轮廓{partSegs.Count}段" : "") + "</text>");
                    // 零件可见轮廓线（置于最底层）
                    foreach (var s in partSegs)
                    {
                        sb.AppendLine(
                            $"<line x1=\"{Tx(s.x0)}\" y1=\"{Ty(s.y0)}\" x2=\"{Tx(s.x1)}\" y2=\"{Ty(s.y1)}\" " +
                            "stroke=\"#777\" stroke-width=\"1.2\"/>");
                    }
                    sb.AppendLine(
                        $"<polygon points=\"{Tx(e.Ax)},{Ty(e.Ay)} {Tx(e.Bx)},{Ty(e.By)} {Tx(e.Cx)},{Ty(e.Cy)}\" " +
                        "fill=\"none\" stroke=\"#999\" stroke-width=\"1.5\"/>");
                    if (!double.IsNaN(e.Ox) && !double.IsNaN(e.Oy))
                    {
                        // 三点外接圆弧：直接看三点共圆的弯曲方向（圆心可能很远，圆只显示经过三点的弧段）
                        double rMm = Distance2D(e.Ox, e.Oy, e.Ax, e.Ay);
                        if (rMm > 1e-6)
                        {
                            sb.AppendLine(
                                $"<circle cx=\"{Tx(e.Ox)}\" cy=\"{Ty(e.Oy)}\" r=\"{rMm * scale:F1}\" " +
                                "fill=\"none\" stroke=\"#93c\" stroke-width=\"1.2\" stroke-dasharray=\"6 4\"/>");
                        }

                        // 圆心方向指示：固定短线 + 距离标签（不把远圆心纳入包围盒）
                        double mx = (e.Ax + e.Bx + e.Cx) / 3.0;
                        double my = (e.Ay + e.By + e.Cy) / 3.0;
                        double dx = e.Ox - mx;
                        double dy = e.Oy - my;
                        double dl = Math.Sqrt(dx * dx + dy * dy);
                        if (dl > 15.0)
                        {
                            double arm = Math.Min(50.0, dl * 0.6);
                            double ex = mx + dx / dl * arm;
                            double ey = my + dy / dl * arm;
                            sb.AppendLine(
                                $"<line x1=\"{Tx(mx)}\" y1=\"{Ty(my)}\" x2=\"{Tx(ex)}\" y2=\"{Ty(ey)}\" " +
                                "stroke=\"#93c\" stroke-width=\"1\" stroke-dasharray=\"3 3\"/>");
                            sb.AppendLine(
                                $"<text x=\"{Tx(ex) + 6}\" y=\"{Ty(ey) - 6}\" font-family=\"Microsoft YaHei UI, sans-serif\" font-size=\"12\" fill=\"#93c\">" +
                                $"O 方向 {dl:F0}mm</text>");
                        }
                    }
                    foreach (var p in pts)
                    {
                        sb.AppendLine($"<circle cx=\"{Tx(p.x)}\" cy=\"{Ty(p.y)}\" r=\"6\" fill=\"{p.color}\"/>");
                        sb.AppendLine(
                            $"<text x=\"{Tx(p.x) + 9}\" y=\"{Ty(p.y) - 8}\" font-family=\"Microsoft YaHei UI, sans-serif\" font-size=\"14\" fill=\"{p.color}\">" +
                            $"{SecurityElementEscape(p.label)} ({p.x:F1},{p.y:F1})</text>");
                    }
                    sb.AppendLine("</svg>");

                    string safe = Regex.Replace(e.NodeName, "[^0-9A-Za-z\u4e00-\u9fa5]+", "_");
                    string path = Path.Combine(dir, $"benddim_angle_leader_debug_{safe}.svg");
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                    Console.WriteLine($"[benddim 角度放置调试] SVG: {path}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BendDimLogVerbose($"[benddim 角度放置调试] 导出失败: {ex.Message}");
            }
        }

        static string SecurityElementEscape(string text) =>
            string.IsNullOrEmpty(text) ? "" : System.Security.SecurityElement.Escape(text);

        /// <summary>在视图草图绘制非90° 角度锚点十字标记（A板棱中点/B折边弧中点/C内弧中点，每点 5 个点）。</summary>
        static void BendDimFlushAngleAnchorDebugMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            if (_bendDimAngleAnchorDebugPoints == null || _bendDimAngleAnchorDebugPoints.Count == 0)
                return;
            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                return;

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
                    Console.WriteLine("[benddim 角度锚点调试] view.GetSketch() 为空，无法建点");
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

                const double arm = 0.0006; // 十字臂长（米）
                foreach (var (model, tag) in _bendDimAngleAnchorDebugPoints)
                {
                    if (!TryModelPointToDrawingViewSketchLocal(
                            swApp, view, swModel, model, out var sk, out var tfFail))
                    {
                        Console.WriteLine($"[benddim 角度锚点调试] {tag} 草图坐标变换失败: {tfFail ?? "?"}");
                        continue;
                    }

                    foreach (var (ox, oy) in new[]
                    {
                        (0.0, 0.0), (arm, 0.0), (-arm, 0.0), (0.0, arm), (0.0, -arm)
                    })
                    {
                        try
                        {
                            if (swModel.SketchManager.CreatePoint(sk[0] + ox, sk[1] + oy, sk[2]) != null)
                                created++;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[benddim 角度锚点调试] {tag} CreatePoint 异常: {ex.Message}");
                        }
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
                    $"[benddim 角度锚点调试] 已在视图「{view.Name}」草图创建 {created} 个十字点" +
                    "（A板棱中点/B折边弧中点/C内弧中点，每锚点5个；删除视图草图即可清除）");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 角度锚点调试] 建点过程异常: {ex.Message}");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
    }
}