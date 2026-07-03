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
    }
}