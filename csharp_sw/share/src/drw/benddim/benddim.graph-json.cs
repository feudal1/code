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
        static void SaveBendGraphAsJson(List<BendNode> nodes, List<BendEdge> edges)
        {
            try
            {
                var dump = new BendGraphDump
                {
                    CreatedAt = DateTime.Now,
                    NodeCount = nodes.Count,
                    EdgeCount = edges.Count
                };

                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    var nodeObj = new
                    {
                        index = i,
                        featureName = n.BendFeature?.Name ?? "",
                        mainCylinderAreaMm2 = n.MainCylinderFace != null ? n.MainCylinderFace.GetArea() * 1000000 : 0,
                        innerRadiusMm = TryGetCylinderRadiusMm(n.InnerCylinderFace),
                        outerRadiusMm = TryGetCylinderRadiusMm(n.OuterCylinderFace),
                        firstLevelFaceAreasMm2 = n.FirstLevelFaces.Select(f => Math.Round(f.GetArea() * 1000000, 3)).ToList(),
                        outerFirstLevelFaces = n.OuterFirstLevelFaces.Select(f => ToFaceViewJson(f)).ToList(),
                        innerFirstLevelFaces = n.InnerFirstLevelFaces.Select(f => ToFaceViewJson(f)).ToList(),
                        secondaryFaces = n.SecondaryFaces.Select(x => new
                        {
                            areaMm2 = Math.Round(x.face.GetArea() * 1000000, 3),
                            level = x.level,
                            view = ToFaceViewJson(x.face)
                        }).ToList(),
                        outerPlaneSecondaryFaceAreasMm2 = GetOuterPlaneSecondaryFaces(n)
                            .Select(x => Math.Round(x.face.GetArea() * 1000000, 3))
                            .Distinct()
                            .OrderByDescending(a => a)
                            .ToList()
                    };
                    dump.Nodes.Add(nodeObj);
                }

                foreach (var e in edges)
                {
                    string nameA = e.NodeA >= 0 && e.NodeA < nodes.Count ? (nodes[e.NodeA].BendFeature?.Name ?? "") : "";
                    string nameB = e.NodeB >= 0 && e.NodeB < nodes.Count ? (nodes[e.NodeB].BendFeature?.Name ?? "") : "";
                    var edgeObj = new
                    {
                        nodeA = e.NodeA,
                        nodeB = e.NodeB,
                        featureNameA = nameA,
                        featureNameB = nameB,
                        connectedFaceAAreaMm2 = e.ConnectedFirstFaceA != null ? Math.Round(e.ConnectedFirstFaceA.GetArea() * 1000000, 3) : 0,
                        connectedFaceBAreaMm2 = e.ConnectedFirstFaceB != null ? Math.Round(e.ConnectedFirstFaceB.GetArea() * 1000000, 3) : 0
                    };
                    dump.Edges.Add(edgeObj);
                }

                var outDir = GetBendDimSourceDirectory();
                Directory.CreateDirectory(outDir);
                var outPath = Path.Combine(outDir, "bend_graph.json");
                var json = JsonConvert.SerializeObject(dump, Formatting.Indented);
                File.WriteAllText(outPath, json);
                Console.WriteLine($"折弯图已保存: {outPath}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"保存折弯图JSON失败: {ex.Message}");
            }
        }

        static double TryGetCylinderRadiusMm(Face? face)
        {
            if (face == null) return 0;
            if (!TryGetCylinderData(face, out _, out _, out var radius)) return 0;
            return Math.Round(radius * 1000, 3);
        }

        static string GetPlacement(Face face, double[] xf)
        {
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return "none";
            var p = (double[])s.PlaneParams;
            double nx = Math.Abs(p[0]), ny = Math.Abs(p[1]), nz = Math.Abs(p[2]);

            if (nx > ny && nx > nz)
                return Math.Round(xf[0]) != 0 ? "h" : (Math.Round(xf[1]) != 0 ? "v" : "none");
            if (ny > nx && ny > nz)
                return Math.Round(xf[3]) != 0 ? "h" : (Math.Round(xf[4]) != 0 ? "v" : "none");
            if (nz > nx && nz > ny)
                return Math.Round(xf[6]) != 0 ? "h" : (Math.Round(xf[7]) != 0 ? "v" : "none");
            return "none";
        }
        static bool EdgeIsSharedWithFace(Edge edge, Face otherFace)
        {
            if (edge == null || otherFace == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (adj != null && adj == otherFace)
                    return true;
            }

            return false;
        }
        static bool EdgeIsOnInnerArcFirstLevelFace(BendNode node, Edge edge)
        {
            if (node?.InnerFirstLevelFaces == null || edge == null)
                return false;
            foreach (var inner in node.InnerFirstLevelFaces)
            {
                if (inner == null || IsOuterCylinderFirstLevelFace(node, inner))
                    continue;
                if (EdgeIsAdjacentToFace(edge, inner))
                    return true;
            }

            return false;
        }

        /// <summary>剔除贴内弧一级、且不属于 host 外一级轮廓侧的棱（保留二级面外棱 y=30 等）。</summary>
        static bool ShouldExcludeInnerArcEdgeFromHostFace(BendNode node, Face hostFace, Edge edge)
        {
            if (node == null || hostFace == null || edge == null)
                return false;
            if (IsOuterCylinderFirstLevelFace(node, hostFace))
                return false;
            if (!EdgeIsOnInnerArcFirstLevelFace(node, edge))
                return false;
            return EdgeIsAdjacentToFace(edge, hostFace);
        }

        static int PruneEdgesOnInnerArcFirstLevelFaces(BendNode node, Face hostFace, List<Edge> edges)
        {
            if (node == null || edges == null || hostFace == null ||
                !IsOuterCylinderFirstLevelFace(node, hostFace))
                return 0;

            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsOnInnerArcFirstLevelFace(node, edges[i]))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }
        static int PruneEdgesSharedWithOtherFace(List<Edge> edges, Face otherFace)
        {
            if (edges == null || otherFace == null) return 0;
            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsSharedWithFace(edges[i], otherFace))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }
        static List<Edge> CollectSharedLineEdgesBetweenFaces(Face faceA, Face faceB)
        {
            var list = new List<Edge>();
            var seen = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());
            if (faceA == null || faceB == null) return list;

            foreach (Edge e in (object[])faceA.GetEdges())
            {
                if (e == null) continue;
                var c = (Curve)e.GetCurve();
                if (c == null || !c.IsLine()) continue;
                foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                {
                    if (adj != null && adj == faceB && seen.Add(e))
                    {
                        list.Add(e);
                        break;
                    }
                }
            }

            return list;
        }

        static void LogExcludedSharedEdgesBetweenFaces(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> candidatesA,
            List<Edge> candidatesB)
        {
            int removedA = PruneEdgesSharedWithOtherFace(candidatesA, faceB);
            int removedB = PruneEdgesSharedWithOtherFace(candidatesB, faceA);
            var shared = CollectSharedLineEdgesBetweenFaces(faceA, faceB);
            if (shared.Count == 0 && removedA == 0 && removedB == 0)
                return;

            Console.WriteLine(
                $"  [一级—二级] 排除公共棱 {shared.Count} 条（仅用各面非交界棱；一级候选 -{removedA}，二级候选 -{removedB}）");
            foreach (var e in shared)
            {
                if (!TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var len)) continue;
                bool vis = FindVisibleEdge(swApp, view, e) != null;
                string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e) ? "·视图中为点(边线)" : "";
                if (TryGetEdgeProjectionLengths(swApp, view, e, out var lm, out var l2))
                {
                    Console.WriteLine(
                        $"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn} " +
                        $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm) " +
                        $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                        $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
                }
                else
                    Console.WriteLine($"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn}");
            }
        }
struct PerpEdgeMid { public Edge Edge; public double[] Mid; public double Len; public bool Visible; }

        static void CollectFacePerpAxisEdgeMids(Face face, double[]? bendAxis, Face? pruneSharedWithFace,
            ISldWorks? swApp, View? view, List<PerpEdgeMid> dest)
        {
            if (face == null) return;
            const double minFlangeEdgeLenM = 0.005;
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (e == null) continue;
                var curve = (Curve)e.GetCurve();
                if (curve == null || !curve.IsLine()) continue;
                if (bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis)) continue;
                if (pruneSharedWithFace != null && EdgeIsSharedWithFace(e, pruneSharedWithFace)) continue;
                if (!EdgeIsAdjacentToFace(e, face)) continue;
                if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len)) continue;
                bool vis = swApp != null && view != null &&
                    IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView: true);
                if (len < minFlangeEdgeLenM && dest.Any(c => c.Len >= minFlangeEdgeLenM)) continue;
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) || mid == null) continue;
                dest.Add(new PerpEdgeMid { Edge = e, Mid = new[] { mid[0], mid[1], mid[2] }, Len = len, Visible = vis });
            }
            dest.Sort((a, b) => a.Visible != b.Visible ? b.Visible.CompareTo(a.Visible) : b.Len.CompareTo(a.Len));
        }

        static double StepDistanceBetweenEdgeMidsM(Face firstFace, Face secondaryFace, double[] midA, double[] midB, bool parallel)
        {
            if (parallel && TryGetFacePairNormalAxisPositionDistanceM(firstFace, secondaryFace, out var d))
                return d;
            return Distance3D(midA, midB);
        }

        static bool TryResolveFirstSecondarySketchAnchorPoints(
            Face firstFace, Face secondaryFace, double expectedDistM, double[]? bendAxis,
            out double[]? pointOnFirst, out double[]? pointOnSecondary,
            out Edge? edgeOnFirst, out Edge? edgeOnSecondary,
            ISldWorks? swApp = null, View? view = null)
        {
            pointOnFirst = pointOnSecondary = null; edgeOnFirst = edgeOnSecondary = null;
            var onFirst = new List<PerpEdgeMid>(); var onSecondary = new List<PerpEdgeMid>();
            CollectFacePerpAxisEdgeMids(firstFace, bendAxis, secondaryFace, swApp, view, onFirst);
            CollectFacePerpAxisEdgeMids(secondaryFace, bendAxis, firstFace, swApp, view, onSecondary);
            if (onFirst.Count == 0 || onSecondary.Count == 0) return false;
            bool parallel = ArePlanesParallelWithinTolerance(firstFace, secondaryFace, ParallelPlaneToleranceDeg);
            double slack = Math.Max(GetDimensionMatchSlackM(expectedDistM), 0.002);
            double bestErr = double.MaxValue; PerpEdgeMid pickA = default, pickB = default; bool hasPick = false;
            foreach (var a in onFirst) foreach (var b in onSecondary)
            {
                double dStep = StepDistanceBetweenEdgeMidsM(firstFace, secondaryFace, a.Mid, b.Mid, parallel);
                if (parallel && Math.Abs(dStep - expectedDistM) > slack) continue;
                double err = Math.Abs(Distance3D(a.Mid, b.Mid) - expectedDistM);
                if (err >= bestErr) continue;
                bestErr = err; pickA = a; pickB = b; hasPick = true;
            }
            if (!hasPick || bestErr > slack) return false;
            pointOnFirst = pickA.Mid; pointOnSecondary = pickB.Mid;
            edgeOnFirst = pickA.Edge; edgeOnSecondary = pickB.Edge;
            return true;
        }
static List<Edge> GetEdgesForDimension(
            Face face,
            double[] axis,
            string faceLevel = "",
            bool allowParallelEdges = false,
            ISldWorks swApp = null,
            View view = null,
            bool allowEdgeOnInView = false,
            bool logCandidates = BendDimVerboseLog)
        {
            var lineCandidates = new List<(Edge edge, double len, bool visible, bool onOuter)>();
            var arcCandidates = new List<(Edge edge, double len, bool visible, bool onOuter)>();
            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (c == null) continue;
                bool isLine = c.IsLine();
                bool isArc = c.IsCircle();
                // 边弧仅作直线缺失时的回退；直线仍走原过滤
                if (!isLine && !isArc) continue;

                // 直线：丢掉 ∥ 折弯轴；圆弧不做平行轴剔除（投影常有双向分量）
                if (isLine && axis != null && !allowParallelEdges)
                {
                    var lineParams = (double[])c.LineParams;
                    var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                    if (IsParallel(edgeDir, axis))
                        continue;
                }

                if (!TryGetEdgeSpanEndpointsModel(e, out _, out _, out var len) || len < 1e-12)
                    continue;
                bool edgeOn = rankByVisibility && IsEdgeEdgeOnInDrawingView(swApp, view, e);
                // 短于 8mm 丢弃；≈板厚或边线化短台阶（allowEdgeOnInView）除外
                if (!IsBendDimEdgeLenKeptForPairing(len) && !(allowEdgeOnInView && edgeOn))
                    continue;

                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                bool onOuter = EdgeIsOnFaceOuterLoop(e, face);
                var item = (e, len, vis, onOuter);
                if (isLine)
                    lineCandidates.Add(item);
                else
                    arcCandidates.Add(item);
            }

            // 先匹配不平行直线；没有直线才允许边弧
            var candidates = lineCandidates.Count > 0 ? lineCandidates : arcCandidates;
            bool usedArcsOnly = lineCandidates.Count == 0 && arcCandidates.Count > 0;

            void SortCandidates(List<(Edge edge, double len, bool visible, bool onOuter)> list)
            {
                if (rankByVisibility)
                {
                    list.Sort((a, b) =>
                    {
                        if (a.onOuter != b.onOuter) return b.onOuter.CompareTo(a.onOuter);
                        if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                        return b.len.CompareTo(a.len);
                    });
                }
                else
                {
                    list.Sort((a, b) =>
                    {
                        if (a.onOuter != b.onOuter) return b.onOuter.CompareTo(a.onOuter);
                        return b.len.CompareTo(a.len);
                    });
                }
            }

            SortCandidates(candidates);

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            if (logCandidates)
            {
                if (usedArcsOnly)
                    Console.WriteLine($"  {label}无⊥折弯轴直线，回退边弧 {candidates.Count} 条");
                foreach (var item in candidates)
                {
                    string visTag = rankByVisibility && item.visible ? "·可见" : "";
                    string edgeOnTag = rankByVisibility && IsEdgeEdgeOnInDrawingView(swApp, view, item.edge)
                        ? "·视图中为点(边线)"
                        : "";
                    string kind = ((Curve)item.edge.GetCurve()).IsCircle() ? "·边弧" : "";
                    if (edgeOnTag.Length > 0 && rankByVisibility &&
                        TryGetEdgeProjectionLengths(swApp, view, item.edge, out var lm, out var l2))
                    {
                        Console.WriteLine(
                            $"  {label}候选标注边，长度: {item.len * 1000:F2} mm{kind}{visTag}{edgeOnTag} " +
                            $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm)");
                    }
                    else
                        Console.WriteLine($"  {label}候选标注边，长度: {item.len * 1000:F2} mm{kind}{visTag}{edgeOnTag}");
                }

                if (candidates.Count == 0)
                    Console.WriteLine($"  {label}未找到可用直线/圆棱（直线须不平行折弯轴）");
            }

            var result = candidates.Select(x => x.edge).ToList();
            if (logCandidates && rankByVisibility && result.Count > 0)
            {
                int drawable = result.Count(e =>
                    IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView));
                if (drawable == 0)
                {
                    Console.WriteLine(allowEdgeOnInView
                        ? $"  {label}无 Select4 可见边，保留 {result.Count} 条棱供面约束 SelectByRay（{(usedArcsOnly ? "边弧回退" : "直线⊥轴")}；含视图中为边线/点）"
                        : $"  {label}无图纸可见棱，保留 {result.Count} 条棱供隐藏回退 SelectByRay（{(usedArcsOnly ? "边弧回退" : "直线⊥轴")}）");
                }
            }

            return result;
        }
    }
}