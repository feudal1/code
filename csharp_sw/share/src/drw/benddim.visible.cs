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
            var candidates = new List<(Edge edge, double len, bool visible)>();
            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };

                if (axis != null && IsParallel(edgeDir, axis))
                    continue;

                c.GetEndParams(out var startParam, out var endParam, out _, out _);
                double len = Math.Abs(endParam - startParam);
                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                candidates.Add((e, len, vis));
            }

            if (rankByVisibility)
            {
                candidates.Sort((a, b) =>
                {
                    if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                    return b.len.CompareTo(a.len);
                });
            }
            else
                candidates.Sort((a, b) => b.len.CompareTo(a.len));

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            if (logCandidates)
            {
                foreach (var item in candidates)
                {
                    string visTag = rankByVisibility && item.visible ? "·可见" : "";
                    string edgeOnTag = rankByVisibility && IsEdgeEdgeOnInDrawingView(swApp, view, item.edge)
                        ? "·视图中为点(边线)"
                        : "";
                    if (edgeOnTag.Length > 0 && rankByVisibility &&
                        TryGetEdgeProjectionLengths(swApp, view, item.edge, out var lm, out var l2))
                    {
                        Console.WriteLine(
                            $"  {label}候选标注边，长度: {item.len * 1000:F2} mm{visTag}{edgeOnTag} " +
                            $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm)");
                    }
                    else
                        Console.WriteLine($"  {label}候选标注边，长度: {item.len * 1000:F2} mm{visTag}{edgeOnTag}");
                }

                if (candidates.Count == 0)
                    Console.WriteLine($"  {label}未找到不平行于轴线的直边");
            }

            var result = candidates.Select(x => x.edge).ToList();
            if (logCandidates && rankByVisibility && result.Count > 0)
            {
                int drawable = result.Count(e =>
                    IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView));
                if (drawable == 0)
                {
                    Console.WriteLine(allowEdgeOnInView
                        ? $"  {label}无 Select4 可见边，保留 {result.Count} 条与折弯轴不平行的直线棱供面约束 SelectByRay（含视图中为边线/点）"
                        : $"  {label}无图纸可见直线棱，保留 {result.Count} 条与折弯轴不平行的棱供隐藏回退 SelectByRay");
                }
            }

            return result;
        }

        /// <summary>
        /// 在视图中查找模型边对应的可见边：GetCorresponding → GetVisibleEntities → GetPolylines7 → 共线/图纸 XY 等回退。
        /// </summary>
        static Edge FindVisibleEdge(ISldWorks swApp, View view, Edge modelEdge)
        {
            if (modelEdge == null) return null;
            if (_visibleEdgeLookupCache.TryGetValue(modelEdge, out var cached))
                return cached;

            var viaCorr = TryFindVisibleEdgeViaCorresponding(view, modelEdge);
            if (viaCorr != null)
            {
                _visibleEdgeLookupCache[modelEdge] = viaCorr;
                return viaCorr;
            }

            var startVert = (Vertex)modelEdge.GetStartVertex();
            var endVert = (Vertex)modelEdge.GetEndVertex();
            if (startVert == null || endVert == null)
            {
                _visibleEdgeLookupCache[modelEdge] = null;
                return null;
            }

            var edgeStart = (double[])startVert.GetPoint();
            var edgeEnd = (double[])endVert.GetPoint();
            if (edgeStart == null || edgeEnd == null)
            {
                _visibleEdgeLookupCache[modelEdge] = null;
                return null;
            }

            double lenModel = Distance3D(edgeStart, edgeEnd);
            double lenTol = lenModel > 1e-4
                ? Math.Max(VisibleEdgeLengthAbsFloorM, lenModel * VisibleEdgeLengthRelTol)
                : VisibleEdgeLengthAbsFloorM;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;
            double tol = VisibleEdgeEndpointTolM;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;

                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null) continue;
                    if (!(obj is Edge visEdge)) continue;

                    try
                    {
                        if (Object.ReferenceEquals(visEdge, modelEdge))
                        {
                            _visibleEdgeLookupCache[modelEdge] = visEdge;
                            return visEdge;
                        }

                        var meStartVert = (Vertex)visEdge.GetStartVertex();
                        var meEndVert = (Vertex)visEdge.GetEndVertex();
                        if (meStartVert == null || meEndVert == null) continue;

                        var meStart = (double[])meStartVert.GetPoint();
                        var meEnd = (double[])meEndVert.GetPoint();
                        if (meStart == null || meEnd == null) continue;

                        double lenVis = Distance3D(meStart, meEnd);
                        if (Math.Abs(lenModel - lenVis) > lenTol)
                            continue;

                        bool endpointsMatch =
                            (PointsWithinDistance(edgeStart, meStart, tol) && PointsWithinDistance(edgeEnd, meEnd, tol))
                            ||
                            (PointsWithinDistance(edgeStart, meEnd, tol) && PointsWithinDistance(edgeEnd, meStart, tol));

                        bool segmentMatch = SegmentsLikelyCoincidentVisible(edgeStart, edgeEnd, meStart, meEnd, tol);

                        if (!endpointsMatch && !segmentMatch)
                            continue;

                        double d0 = Distance3D(edgeStart, meStart) + Distance3D(edgeEnd, meEnd);
                        double d1 = Distance3D(edgeStart, meEnd) + Distance3D(edgeEnd, meStart);
                        double score = Math.Min(d0, d1);
                        if (segmentMatch && !endpointsMatch)
                            score *= 0.92;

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

            if (best != null)
            {
                _visibleEdgeLookupCache[modelEdge] = best;
                return best;
            }

            var viaPoly = TryFindVisibleEdgeViaPolylines7(view, modelEdge, edgeStart, edgeEnd, lenModel, lenTol);
            if (viaPoly != null)
            {
                _visibleEdgeLookupCache[modelEdge] = viaPoly;
                return viaPoly;
            }

            if (lenModel > 1e-5)
            {
                var subset = FindVisibleEdgeColinearSubset(swApp, view, edgeStart, edgeEnd, lenModel);
                if (subset != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = subset;
                    return subset;
                }
            }

            if (lenModel > 1e-6 && lenModel <= VisibleEdgeShortStubMaxLenM)
            {
                var stub = FindVisibleEdgeShortStubLoose(swApp, view, edgeStart, edgeEnd, lenModel);
                if (stub != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = stub;
                    return stub;
                }
            }

            if (lenModel > VisibleEdgeShortStubMaxLenM && lenModel <= VisibleEdgeBendChunkMaxLenM)
            {
                var bend = FindVisibleEdgeBendChunkLoose(swApp, view, edgeStart, edgeEnd, lenModel);
                if (bend != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = bend;
                    return bend;
                }
            }

            var sheet2d = FindVisibleEdgeSheetSpace2D(swApp, view, edgeStart, edgeEnd, lenModel);
            if (sheet2d != null)
            {
                _visibleEdgeLookupCache[modelEdge] = sheet2d;
                return sheet2d;
            }

            var sheetLoose = FindVisibleEdgeSheetSpace2DLoose(swApp, view, edgeStart, edgeEnd, lenModel);
            if (sheetLoose != null)
            {
                _visibleEdgeLookupCache[modelEdge] = sheetLoose;
                return sheetLoose;
            }

            _visibleEdgeLookupCache[modelEdge] = null;

            if (BendDimLogVisibleEdgesOnFindVisibleEdgeFail &&
                _bendDimVisibleEdgeFailDumpCount < BendDimLogVisibleEdgesMaxDumpsPerRun)
            {
                _bendDimVisibleEdgeFailDumpCount++;
                LogVisibleEdgesForViewOnMatchFail(view, edgeStart, edgeEnd, lenModel);
            }
            else if (BendDimLogVisibleEdgesOnFindVisibleEdgeFail &&
                     _bendDimVisibleEdgeBriefFailCount < BendDimVisibleEdgeBriefFailLogMax)
            {
                _bendDimVisibleEdgeBriefFailCount++;
                Console.WriteLine(
                    $"[benddim 可见边] 未匹配（略）：L={lenModel * 1000:F3} mm，端点(mm) " +
                    $"({edgeStart[0] * 1000:F1},{edgeStart[1] * 1000:F1},{edgeStart[2] * 1000:F1})→" +
                    $"({edgeEnd[0] * 1000:F1},{edgeEnd[1] * 1000:F1},{edgeEnd[2] * 1000:F1})（完整清单仅打印一次，不再重复）");
            }

            return null;
        }

        /// <summary>
        /// 极短直棱：展开图与 BREP 可有约 1～2mm 错层，严格端点失败时用「等长+同向+中点近」匹配可见边。
        /// </summary>
        static Edge FindVisibleEdgeShortStubLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var u = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (u == null) return null;

            double midM0 = (m0[0] + m1[0]) * 0.5;
            double midM1 = (m0[1] + m1[1]) * 0.5;
            double midM2 = (m0[2] + m1[2]) * 0.5;
            double lenTol = Math.Max(
                VisibleEdgeLengthAbsFloorM,
                VisibleEdgeShortStubLengthExtraM + lenModel * 0.08);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestMidDist = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (Math.Abs(lenVis - lenModel) > lenTol) continue;

                        var w = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (w == null) continue;

                        double align = Math.Abs(u[0] * w[0] + u[1] * w[1] + u[2] * w[2]);
                        if (align < 0.97) continue;

                        double midV0 = (v0[0] + v1[0]) * 0.5;
                        double midV1 = (v0[1] + v1[1]) * 0.5;
                        double midV2 = (v0[2] + v1[2]) * 0.5;
                        double midDist = Distance3D(
                            new[] { midM0, midM1, midM2 },
                            new[] { midV0, midV1, midV2 });
                        if (midDist > VisibleEdgeShortStubMidpointMaxM) continue;

                        if (midDist < bestMidDist)
                        {
                            bestMidDist = midDist;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }

        static double Distance2D(double x0, double y0, double x1, double y1)
        {
            double dx = x1 - x0;
            double dy = y1 - y0;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        static bool PointsWithinDistance2D(double x0, double y0, double x1, double y1, double tol)
            => Distance2D(x0, y0, x1, y1) <= tol;

        /// <summary>
        /// 展开图：折叠 BREP 与视图可见边模型坐标常不一致，用 ModelToViewTransform 投影到图纸 XY 再匹配。
        /// </summary>
        static Edge FindVisibleEdgeSheetSpace2D(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            if (!TryModelPointToSheetXY(swApp, view, m0, out var msx0, out var msy0) ||
                !TryModelPointToSheetXY(swApp, view, m1, out var msx1, out var msy1))
                return null;

            double lenModel2d = Distance2D(msx0, msy0, msx1, msy1);
            if (lenModel2d < 1e-5)
                return null;

            double lenTol = Math.Max(
                VisibleEdgeSheet2DLenAbsFloorM,
                Math.Max(lenModel, lenModel2d) * VisibleEdgeSheet2DLenRelTol);
            double tol = VisibleEdgeSheet2DEndpointTolM;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        if (!TryModelPointToSheetXY(swApp, view, v0, out var vsx0, out var vsy0) ||
                            !TryModelPointToSheetXY(swApp, view, v1, out var vsx1, out var vsy1))
                            continue;

                        double lenVis2d = Distance2D(vsx0, vsy0, vsx1, vsy1);
                        if (lenVis2d < 1e-5) continue;
                        if (Math.Abs(lenModel2d - lenVis2d) > lenTol) continue;

                        bool endpointsMatch =
                            (PointsWithinDistance2D(msx0, msy0, vsx0, vsy0, tol) &&
                             PointsWithinDistance2D(msx1, msy1, vsx1, vsy1, tol))
                            ||
                            (PointsWithinDistance2D(msx0, msy0, vsx1, vsy1, tol) &&
                             PointsWithinDistance2D(msx1, msy1, vsx0, vsy0, tol));

                        if (!endpointsMatch) continue;

                        double d0 = Distance2D(msx0, msy0, vsx0, vsy0) + Distance2D(msx1, msy1, vsx1, vsy1);
                        double d1 = Distance2D(msx0, msy0, vsx1, vsy1) + Distance2D(msx1, msy1, vsx0, vsy0);
                        double score = Math.Min(d0, d1);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }

        /// <summary>展开图：图纸 XY 上等长、同向且中点接近即视为同一条棱（不强制端点重合，适配 Z 错层）。</summary>
        static Edge FindVisibleEdgeSheetSpace2DLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            if (!TryModelPointToSheetXY(swApp, view, m0, out var ax0, out var ay0) ||
                !TryModelPointToSheetXY(swApp, view, m1, out var ax1, out var ay1))
                return null;

            double len2d = Distance2D(ax0, ay0, ax1, ay1);
            if (len2d < 1e-5 || len2d > 0.30)
                return null;

            double lenTol = Math.Max(VisibleEdgeSheet2DLenAbsFloorM, len2d * 0.025);
            double midTol = Math.Max(VisibleEdgeSheet2DEndpointTolM * 2.5, len2d * 0.06);
            double ux = (ax1 - ax0) / len2d;
            double uy = (ay1 - ay0) / len2d;
            double midMx = (ax0 + ax1) * 0.5;
            double midMy = (ay0 + ay1) * 0.5;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestMid = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        if (!TryModelPointToSheetXY(swApp, view, v0, out var bx0, out var by0) ||
                            !TryModelPointToSheetXY(swApp, view, v1, out var bx1, out var by1))
                            continue;

                        double lv = Distance2D(bx0, by0, bx1, by1);
                        if (lv < 1e-5) continue;
                        if (Math.Abs(lv - len2d) > lenTol) continue;

                        double vx = (bx1 - bx0) / lv;
                        double vy = (by1 - by0) / lv;
                        double align = Math.Abs(ux * vx + uy * vy);
                        if (align < 0.985) continue;

                        double midVx = (bx0 + bx1) * 0.5;
                        double midVy = (by0 + by1) * 0.5;
                        double midDist = Distance2D(midMx, midMy, midVx, midVy);
                        if (midDist > midTol) continue;

                        if (midDist < bestMid)
                        {
                            bestMid = midDist;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// 折弯附近中等长度直棱：模型与展开图边长可差数毫米（用户口头的 21/23 mm 即约 22.94、23.94），
        /// 在严格等长失败后，用「同向 + 到对方直线距离 + 放宽长度差」匹配可见边。
        /// </summary>
        static Edge FindVisibleEdgeBendChunkLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var u = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (u == null) return null;

            double lenTol = Math.Max(
                VisibleEdgeBendChunkLenTolFloorM,
                lenModel * VisibleEdgeBendChunkLenTolPerLen);
            double lineTol = Math.Max(
                VisibleEdgeBendChunkLineDistFloorM,
                lenModel * VisibleEdgeBendChunkLineDistPerLen);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (Math.Abs(lenVis - lenModel) > lenTol) continue;

                        var w = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (w == null) continue;

                        double align = Math.Abs(u[0] * w[0] + u[1] * w[1] + u[2] * w[2]);
                        if (align < VisibleEdgeBendChunkMinAlignAbsCos) continue;

                        double dM0 = PointToLineDistance3D(m0, v0, v1);
                        double dM1 = PointToLineDistance3D(m1, v0, v1);
                        double dV0 = PointToLineDistance3D(v0, m0, m1);
                        double dV1 = PointToLineDistance3D(v1, m0, m1);
                        double lineSpread = Math.Max(Math.Max(dM0, dM1), Math.Max(dV0, dV1));
                        if (lineSpread > lineTol) continue;

                        double score = lineSpread + Math.Abs(lenVis - lenModel) * 0.35;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }

        /// <summary>新一次折弯标注入口前可调用，使可见边调试计数归零。</summary>
        public static void ResetBendDimVisibleEdgeDebugDumpCount()
        {
            _bendDimVisibleEdgeFailDumpCount = 0;
            _bendDimVisibleEdgeBriefFailCount = 0;
            _visibleEdgeLookupCache.Clear();
            ClearViewPolylineCache();
        }

        static void ClearViewPolylineCache()
        {
            _polylineCacheView = null;
            _polylineSegCache = null;
        }

        static void RestoreViewPolylineDisplayModeIfNeeded()
        {
            if (_polylineDisplayRestoreView == null || _polylineDisplayRestoreMode < 0)
                return;
            try
            {
                _polylineDisplayRestoreView.SetDisplayMode3(
                    false, _polylineDisplayRestoreMode, false, true);
            }
            catch
            {
                // ignored
            }

            _polylineDisplayRestoreView = null;
            _polylineDisplayRestoreMode = -1;
        }

        static int CountVisibleStraightEdgesInView(View view)
        {
            int total = 0;
            try
            {
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps == null) return 0;
                foreach (Component2 comp in visibleComps)
                {
                    if (comp == null) continue;
                    var visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                    if (visibleEdges == null) continue;
                    foreach (object obj in visibleEdges)
                    {
                        if (obj == null || !(obj is Edge visEdge)) continue;
                        try
                        {
                            var c = (Curve)visEdge.GetCurve();
                            if (c != null && c.IsLine()) total++;
                        }
                        catch
                        {
                            // skip
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return total;
        }

        static bool TryFetchPolylines7(View view, out double[]? polylines, out object[]? modelEdges)
        {
            polylines = null;
            modelEdges = null;
            try
            {
                object polyObj = null;
                object ret = view.GetPolylines7(PolylineCrossHatchExclude, out polyObj);
                polylines = polyObj as double[];
                if (ret is object[] edgeArr)
                    modelEdges = edgeArr;
                return polylines != null && polylines.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>标注开始前构建 <see cref="GetPolylines7"/> 直线段缓存；着色视图无数据时临时切 HLV。</summary>
        static void PrepareViewPolylineCacheForBendDim(View view)
        {
            ClearViewPolylineCache();
            _polylineCacheView = view;

            int visLineCount = CountVisibleStraightEdgesInView(view);
            bool fetched = TryFetchPolylines7(view, out var polyData, out var edgeArr);
            if (!fetched)
            {
                try
                {
                    int prevMode = view.GetDisplayMode();
                    view.SetDisplayMode3(
                        false, (int)swDisplayMode_e.swFACETED_HIDDEN_GREYED, false, true);
                    _polylineDisplayRestoreView = view;
                    _polylineDisplayRestoreMode = prevMode;
                    fetched = TryFetchPolylines7(view, out polyData, out edgeArr);
                    if (fetched)
                        Console.WriteLine(
                            $"[benddim 可见边] 视图原为显示模式 {prevMode}，已临时切换为 HLV 以读取 GetPolylines7");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[benddim 可见边] 临时切换 HLV 失败: {ex.Message}");
                }
            }

            if (fetched && polyData != null)
                _polylineSegCache = ParsePolylines7Records(polyData, edgeArr);
            else
                _polylineSegCache = new List<PolylineSeg>();

            int polyLineCount = _polylineSegCache.Count(s => s.SegLen > 1e-6);
            int polyWithEdge = _polylineSegCache.Count(s => s.DrawableEdge != null);
            Console.WriteLine(
                $"[benddim 可见边] GetPolylines7 折线段 {polyLineCount} 条（视图空间坐标，匹配时用并行 Edge 的模型坐标），" +
                $"其中并行 Edge 非空 {polyWithEdge} 条；GetVisibleEntities 直线 {visLineCount} 条");
        }

        static List<PolylineSeg> ParsePolylines7Records(double[] data, object[]? edgeArray)
        {
            var list = new List<PolylineSeg>();
            if (data == null || data.Length < 2)
                return list;

            int i = 0;
            int edgeIdx = 0;
            while (i < data.Length)
            {
                int type = (int)Math.Round(data[i++]);
                if (i >= data.Length) break;

                int geomSize = (int)Math.Round(data[i++]);
                double[]? segStart = null;
                double[]? segEnd = null;

                if (type == 1 && geomSize >= 12 && i + geomSize <= data.Length)
                {
                    int g = i;
                    segStart = new[] { data[g + 3], data[g + 4], data[g + 5] };
                    segEnd = new[] { data[g + 6], data[g + 7], data[g + 8] };
                    i += geomSize;
                }
                else if (type == 0)
                {
                    // geomSize 应为 0，无 GeomData
                }
                else
                {
                    if (geomSize > 0 && i + geomSize <= data.Length)
                        i += geomSize;
                    if (i + 6 > data.Length) break;
                    i += 6;
                    if (i >= data.Length) break;
                    int skipPts = (int)Math.Round(data[i++]);
                    if (skipPts > 0 && i + skipPts * 3 <= data.Length)
                        i += skipPts * 3;
                    edgeIdx++;
                    continue;
                }

                if (i + 6 > data.Length) break;
                i += 6;

                if (i >= data.Length) break;
                int numPoints = (int)Math.Round(data[i++]);
                if (type == 0 && numPoints >= 2 && i + numPoints * 3 <= data.Length)
                {
                    int i0 = i;
                    int i1 = i + (numPoints - 1) * 3;
                    segStart = new[] { data[i0], data[i0 + 1], data[i0 + 2] };
                    segEnd = new[] { data[i1], data[i1 + 1], data[i1 + 2] };
                }

                if (numPoints > 0 && i + numPoints * 3 <= data.Length)
                    i += numPoints * 3;
                else if (numPoints > 0)
                    break;

                Edge? drawable = null;
                if (edgeArray != null && edgeIdx < edgeArray.Length && edgeArray[edgeIdx] is Edge de)
                    drawable = de;

                if (segStart != null && segEnd != null)
                {
                    list.Add(new PolylineSeg
                    {
                        DrawableEdge = drawable,
                        SegStart = segStart,
                        SegEnd = segEnd,
                        SegLen = Distance3D(segStart, segEnd),
                    });
                }

                edgeIdx++;
            }

            return list;
        }

        static List<PolylineSeg> GetOrBuildPolylineSegCache(View view)
        {
            if (_polylineSegCache != null && ReferenceEquals(_polylineCacheView, view))
                return _polylineSegCache;
            PrepareViewPolylineCacheForBendDim(view);
            return _polylineSegCache ?? new List<PolylineSeg>();
        }

        /// <summary>
        /// <see cref="View.GetPolylines7"/> 并行 Edge[]：用模型空间端点匹配（勿用折线视图空间端点，与 BREP 差数百 mm）。
        /// </summary>
        static Edge? TryFindVisibleEdgeViaPolylines7(
            View view,
            Edge modelEdge,
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol)
        {
            var cache = GetOrBuildPolylineSegCache(view);
            if (cache.Count == 0)
                return null;

            Edge? best = null;
            double bestScore = double.MaxValue;

            foreach (var rec in cache)
            {
                var matched = TryMatchDrawableEdgeToModelEdge(
                    modelEdge, edgeStart, edgeEnd, lenModel, lenTol, rec.DrawableEdge);
                if (matched == null) continue;
                if (!TryGetEdgeLineEndpointsModel(matched, out var c0, out var c1, out _))
                    return matched;
                if (!TryMatchModelLineEdgeEndpoints(edgeStart, edgeEnd, lenModel, lenTol, c0, c1, out var score))
                    return matched;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = matched;
                }
            }

            return best;
        }

        sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T : class
        {
            public bool Equals(T x, T y) => ReferenceEquals(x, y);
            public int GetHashCode(T obj) => obj == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        /// <summary>工程图 API：折叠零件边 → 展开/视图边（优先于模型坐标比对）。</summary>
        static Edge? TryFindVisibleEdgeViaCorresponding(View view, Edge modelEdge)
        {
            try
            {
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps != null)
                {
                    foreach (Component2 comp in visibleComps)
                    {
                        if (comp == null) continue;
                        try
                        {
                            object corr = comp.GetCorresponding((Entity)modelEdge);
                            if (corr is Edge e) return e;
                        }
                        catch
                        {
                            // continue
                        }
                    }
                }

                object viewCorr = view.GetCorresponding((Entity)modelEdge);
                if (viewCorr is Edge ve) return ve;
            }
            catch
            {
                // fall through
            }

            return null;
        }

        /// <summary>
        /// FindVisibleEdge 失败时：打印当前视图全部可见直边（模型空间端点、长度），按长度降序取前若干条。
        /// </summary>
        static void LogVisibleEdgesForViewOnMatchFail(View view, double[] modelP0, double[] modelP1, double lenModelM)
        {
            try
            {
                var rows = new List<(double lenMm, string text)>();
                int total = 0;
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps == null)
                {
                    Console.WriteLine("[benddim 可见边] GetVisibleComponents 为空，无法列举可见边。");
                    return;
                }

                foreach (Component2 comp in visibleComps)
                {
                    if (comp == null) continue;
                    var visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                    if (visibleEdges == null) continue;

                    foreach (object obj in visibleEdges)
                    {
                        if (obj == null || !(obj is Edge visEdge)) continue;
                        try
                        {
                            var sv = (Vertex)visEdge.GetStartVertex();
                            var ev = (Vertex)visEdge.GetEndVertex();
                            if (sv == null || ev == null) continue;
                            var v0 = (double[])sv.GetPoint();
                            var v1 = (double[])ev.GetPoint();
                            if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                            var c = (Curve)visEdge.GetCurve();
                            if (c == null || !c.IsLine()) continue;

                            double lenM = Distance3D(v0, v1);
                            total++;
                            string line =
                                $"L={lenM * 1000:F2} mm  " +
                                $"({v0[0] * 1000:F2},{v0[1] * 1000:F2},{v0[2] * 1000:F2})→" +
                                $"({v1[0] * 1000:F2},{v1[1] * 1000:F2},{v1[2] * 1000:F2})";
                            rows.Add((lenM * 1000, line));
                        }
                        catch
                        {
                            // skip
                        }
                    }
                }

                rows.Sort((a, b) => b.lenMm.CompareTo(a.lenMm));

                Console.WriteLine(
                    $"[benddim 可见边] 未匹配到模型边：长度={lenModelM * 1000:F3} mm，" +
                    $"端点(mm) ({modelP0[0] * 1000:F2},{modelP0[1] * 1000:F2},{modelP0[2] * 1000:F2})→" +
                    $"({modelP1[0] * 1000:F2},{modelP1[1] * 1000:F2},{modelP1[2] * 1000:F2})");
                Console.WriteLine(
                    $"[benddim 可见边] 当前视图直可见边共 {total} 条（仅直线），下列按长度降序最多 {BendDimLogVisibleEdgesMaxLines} 条（本命令仅完整列举一次）：");

                int n = Math.Min(rows.Count, BendDimLogVisibleEdgesMaxLines);
                for (int i = 0; i < n; i++)
                    Console.WriteLine($"  [{i + 1}] {rows[i].text}");

                if (rows.Count > BendDimLogVisibleEdgesMaxLines)
                    Console.WriteLine($"  … 另有 {rows.Count - BendDimLogVisibleEdgesMaxLines} 条未列出。");

                var polyRows = new List<(double lenMm, string text)>();
                foreach (var rec in GetOrBuildPolylineSegCache(view))
                {
                    if (rec.SegLen < 1e-6) continue;
                    string edgeTag = rec.DrawableEdge != null ? "·Edge" : "·无Edge(轮廓等)";
                    string modelPart = "";
                    if (rec.DrawableEdge != null &&
                        TryGetEdgeLineEndpointsModel(rec.DrawableEdge, out var mp0, out var mp1, out var lm))
                    {
                        modelPart =
                            $"  modelMm L={lm * 1000:F2} ({mp0[0] * 1000:F1},{mp0[1] * 1000:F1},{mp0[2] * 1000:F1})→" +
                            $"({mp1[0] * 1000:F1},{mp1[1] * 1000:F1},{mp1[2] * 1000:F1})";
                    }

                    polyRows.Add((
                        rec.SegLen * 1000,
                        $"L={rec.SegLen * 1000:F2} mm{edgeTag} viewMm " +
                        $"({rec.SegStart[0] * 1000:F2},{rec.SegStart[1] * 1000:F2},{rec.SegStart[2] * 1000:F2})→" +
                        $"({rec.SegEnd[0] * 1000:F2},{rec.SegEnd[1] * 1000:F2},{rec.SegEnd[2] * 1000:F2}){modelPart}"));
                }

                polyRows.Sort((a, b) => b.lenMm.CompareTo(a.lenMm));
                Console.WriteLine(
                    $"[benddim 可见边] GetPolylines7 直线段共 {polyRows.Count} 条（视图空间，按长度降序最多 {BendDimLogVisibleEdgesMaxLines} 条）：");
                int pn = Math.Min(polyRows.Count, BendDimLogVisibleEdgesMaxLines);
                for (int pi = 0; pi < pn; pi++)
                    Console.WriteLine($"  [P{pi + 1}] {polyRows[pi].text}");
                if (polyRows.Count > BendDimLogVisibleEdgesMaxLines)
                    Console.WriteLine($"  … 另有 {polyRows.Count - BendDimLogVisibleEdgesMaxLines} 条 polyline 未列出。");

                Console.WriteLine("[benddim 可见边] 后续其它模型边若仍匹配失败，仅打一行摘要，不再重复整表。");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[benddim 可见边] 列举失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 模型长棱在展开图中常被拆成多段较短可见边；严格等长匹配失败后，
        /// 取与模型棱共线且其投影落在模型线段上并有足够重叠的可见边（优先更长重叠）。
        /// </summary>
        static Edge FindVisibleEdgeColinearSubset(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var axisU = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (axisU == null || lenModel < 1e-6) return null;

            double tolDist = Math.Max(VisibleEdgeColinearSubsetLineDistM, VisibleEdgeEndpointTolM * 3.0);
            double tolAlong = Math.Max(VisibleEdgeColinearSubsetAlongTolM, lenModel * 0.002);
            double minOverlap = Math.Max(
                VisibleEdgeColinearSubsetOverlapFloorM,
                lenModel * VisibleEdgeColinearSubsetOverlapFracLen);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestOverlap = -1;
            double bestLineDist = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;

                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;

                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;

                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (lenVis < 1e-5) continue;

                        var dirVis = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (dirVis == null) continue;

                        double align = Math.Abs(
                            dirVis[0] * axisU[0] + dirVis[1] * axisU[1] + dirVis[2] * axisU[2]);
                        if (align < 0.985) continue;

                        double d0 = PointToLineDistance3D(v0, m0, m1);
                        double d1 = PointToLineDistance3D(v1, m0, m1);
                        double lineDist = Math.Max(d0, d1);
                        if (lineDist > tolDist) continue;

                        double t0 =
                            (v0[0] - m0[0]) * axisU[0] + (v0[1] - m0[1]) * axisU[1] + (v0[2] - m0[2]) * axisU[2];
                        double t1 =
                            (v1[0] - m0[0]) * axisU[0] + (v1[1] - m0[1]) * axisU[1] + (v1[2] - m0[2]) * axisU[2];
                        double ta = Math.Min(t0, t1);
                        double tb = Math.Max(t0, t1);

                        if (tb < -tolAlong || ta > lenModel + tolAlong) continue;

                        double oa = Math.Max(0, ta);
                        double ob = Math.Min(lenModel, tb);
                        double overlap = ob - oa;
                        if (overlap < minOverlap) continue;

                        if (overlap > bestOverlap + 1e-6 ||
                            (Math.Abs(overlap - bestOverlap) < 1e-6 && lineDist < bestLineDist))
                        {
                            bestOverlap = overlap;
                            bestLineDist = lineDist;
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

        /// <summary>FindVisibleEdge 用：比 SegmentsLikelyCoincident 更严的共线、等长与中点对齐。</summary>
        static bool SegmentsLikelyCoincidentVisible(double[] a0, double[] a1, double[] b0, double[] b1, double tol)
        {
            double la = Distance3D(a0, a1);
            double lb = Distance3D(b0, b1);
            if (la < 1e-9 || lb < 1e-9) return false;

            double lenTol = Math.Max(tol * 1.2, Math.Max(la, lb) * 0.004);
            if (Math.Abs(la - lb) > lenTol) return false;

            double dA0 = PointToLineDistance3D(a0, b0, b1);
            double dA1 = PointToLineDistance3D(a1, b0, b1);
            double dB0 = PointToLineDistance3D(b0, a0, a1);
            double dB1 = PointToLineDistance3D(b1, a0, a1);
            double maxLineDist = Math.Max(Math.Max(dA0, dA1), Math.Max(dB0, dB1));
            if (maxLineDist > tol * 1.1) return false;

            double[] ma = { (a0[0] + a1[0]) * 0.5, (a0[1] + a1[1]) * 0.5, (a0[2] + a1[2]) * 0.5 };
            double[] mb = { (b0[0] + b1[0]) * 0.5, (b0[1] + b1[1]) * 0.5, (b0[2] + b1[2]) * 0.5 };
            return Distance3D(ma, mb) <= tol * 1.4;
        }

        static bool PointsWithinDistance(double[] p1, double[] p2, double maxDist)
        {
            if (p1 == null || p2 == null || p1.Length < 3 || p2.Length < 3) return false;
            return Distance3D(p1, p2) <= maxDist;
        }

        static double PointToLineDistance3D(double[] p, double[] lineA, double[] lineB)
        {
            double dx = lineB[0] - lineA[0];
            double dy = lineB[1] - lineA[1];
            double dz = lineB[2] - lineA[2];
            double L = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (L < 1e-12) return Distance3D(p, lineA);
            dx /= L;
            dy /= L;
            dz /= L;
            double vx = p[0] - lineA[0];
            double vy = p[1] - lineA[1];
            double vz = p[2] - lineA[2];
            double proj = vx * dx + vy * dy + vz * dz;
            var cx = lineA[0] + proj * dx;
            var cy = lineA[1] + proj * dy;
            var cz = lineA[2] + proj * dz;
            return Distance3D(p, new[] { cx, cy, cz });
        }

        /// <summary>
        /// 解析工程图视图对应的钣金零件（零件图直接引用；装配图取可见组件中含折弯最多的零件）。
        /// </summary>
        static bool TryResolvePartModelForBendDim(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

            ModelDoc2? refModel = null;
            try
            {
                refModel = view.ReferencedDocument as ModelDoc2;
            }
            catch
            {
                refModel = null;
            }

            if (refModel == null)
            {
                try
                {
                    var raw = view.ReferencedDocument;
                    if (raw != null)
                        refModel = (ModelDoc2)raw;
                }
                catch
                {
                    refModel = null;
                }
            }

            if (refModel == null)
            {
                failReason = "无法获取视图关联文档";
                return false;
            }

            int docType;
            try
            {
                docType = refModel.GetType();
            }
            catch
            {
                failReason = "无法识别视图关联文档类型";
                return false;
            }

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                partModel = refModel;
                return true;
            }

            if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                return TryResolveSheetMetalPartFromViewComponents(view, out partModel, out scopeComponent, out failReason);

            failReason =
                $"视图关联文档类型({docType})不支持；需要零件或装配工程图中的钣金零件视图";
            return false;
        }

        static bool TryGetPartDocFromModel(ModelDoc2 partModel, out PartDoc partDoc)
        {
            partDoc = null!;
            if (partModel == null) return false;
            if (partModel is PartDoc pd)
            {
                partDoc = pd;
                return true;
            }

            try
            {
                if (partModel.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    partDoc = (PartDoc)(object)partModel;
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryResolveSheetMetalPartFromViewComponents(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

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
                failReason = "装配工程图视图中无可见零件组件";
                return false;
            }

            int bestBends = -1;
            string? bestName = null;

            foreach (var obj in comps)
            {
                if (obj is not Component2 comp) continue;

                ModelDoc2? compDoc = null;
                try
                {
                    compDoc = comp.GetModelDoc2() as ModelDoc2;
                }
                catch
                {
                    compDoc = null;
                }

                if (compDoc == null) continue;
                try
                {
                    if (compDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        continue;
                }
                catch
                {
                    continue;
                }

                int bends = CountSheetMetalBendSubFeaturesInPart(compDoc);
                if (bends <= bestBends) continue;

                bestBends = bends;
                partModel = compDoc;
                scopeComponent = comp;
                try
                {
                    bestName = comp.Name2;
                }
                catch
                {
                    bestName = null;
                }
            }

            if (partModel == null || bestBends <= 0)
            {
                failReason =
                    "装配视图中未找到含边线折弯的零件组件；请使用仅显示目标钣金的视图，或在视图中选中该零件后重试";
                return false;
            }

            Console.WriteLine(
                $"[benddim] 装配工程图：使用可见组件「{bestName ?? "?"}」零件（边线折弯子特征 {bestBends} 个）");
            return true;
        }

        static int CountSheetMetalBendSubFeaturesInPart(ModelDoc2 partModel)
        {
            if (!TryGetPartDocFromModel(partModel, out var partDoc))
                return 0;

            int count = 0;
            try
            {
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    if (body == null) continue;
                    foreach (Feature feat in (object[])body.GetFeatures())
                    {
                        var subFeat = (Feature)feat.GetFirstSubFeature();
                        while (subFeat != null)
                        {
                            if (IsLinearSheetMetalBendSubFeature(subFeat))
                                count++;
                            subFeat = (Feature)subFeat.GetNextSubFeature();
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return count;
        }

        /// <summary>
        /// 工程图展开视图引用平板配置时，在零件上切换到同一配置再取 BREP/折弯特征，避免模型边 Z 与视图可见边不一致。
        /// </summary>
        static IDisposable ActivateViewReferencedPartConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent = null)
            => new ViewReferencedConfigurationScope(partModel, view, scopeComponent);

        sealed class ViewReferencedConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public ViewReferencedConfigurationScope(ModelDoc2 partModel, View view, Component2? scopeComponent)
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
                    refCfg = (scopeComponent?.ReferencedConfiguration ?? view.ReferencedConfiguration ?? "").Trim();
                }
                catch
                {
                    refCfg = "";
                }

                if (string.IsNullOrEmpty(refCfg))
                {
                    Console.WriteLine("[benddim] 视图未指定引用配置，使用零件当前活动配置");
                    return;
                }

                if (string.Equals(_restoreName, refCfg, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[benddim] 零件已处于视图引用配置「{refCfg}」");
                    return;
                }

                try
                {
                    Console.WriteLine(
                        $"[benddim] 切换零件到视图引用配置「{refCfg}」（原「{_restoreName}」），以匹配展开图几何");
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
                    Console.WriteLine($"[benddim] 切换配置失败: {ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (!_switched || string.IsNullOrEmpty(_restoreName)) return;

                string current = "";
                try
                {
                    current = _model.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                if (string.Equals(current, _restoreName, StringComparison.OrdinalIgnoreCase)) return;

                try
                {
                    _model.ShowConfiguration2(_restoreName);
                    Console.WriteLine($"[benddim] 已恢复零件配置「{_restoreName}」");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[benddim] 恢复配置失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 使用零件文档全局明细注释文字格式，避免折弯注释被局部样式托管覆盖。
        /// </summary>
        static void ApplyGlobalAnnotationTextHeight(ModelDoc2 partModel)
        {
            try
            {
                var myTextFormat = partModel.Extension.GetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingAnnotationTextFormat, 0) as TextFormat;
                if (myTextFormat == null) return;

                myTextFormat.CharHeight = 0.0035;
                bool boolstatus = partModel.Extension.SetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingAnnotationTextFormat, 0, myTextFormat);
                Console.WriteLine($"全局注释文字高度设置为 0.0035，结果: {boolstatus}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"设置全局注释文字高度失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 生成一对面的唯一标识键，用于防止重复标注
        /// 基于Face对象的引用生成唯一键，确保只有完全相同的物理面才会被去重
        /// </summary>
        static string GetFacePairKey(Face face1, Face face2, string level)
        {
            // 使用Face对象的HashCode生成唯一标识
            // 按HashCode排序生成键，确保 (A,B) 和 (B,A) 生成相同的键
            int hash1 = face1.GetHashCode();
            int hash2 = face2.GetHashCode();
            
            var hashes = new[] { hash1, hash2 };
            Array.Sort(hashes);
            
            // 加入配对级别，确保一级对二级 与 一级对三级 不会互相去重
            return $"{hashes[0]}|{hashes[1]}|{level}";
        }
    }
}
