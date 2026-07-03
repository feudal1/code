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

                        var modelMid = new[]
                        {
                            (m0[0] + m1[0]) * 0.5,
                            (m0[1] + m1[1]) * 0.5,
                            (m0[2] + m1[2]) * 0.5
                        };
                        var visMid = new[]
                        {
                            (v0[0] + v1[0]) * 0.5,
                            (v0[1] + v1[1]) * 0.5,
                            (v0[2] + v1[2]) * 0.5
                        };
                        if (Distance3D(modelMid, visMid) > VisibleEdgeModelMidpointMaxSepM)
                            continue;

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

                        var modelMid = new[]
                        {
                            (m0[0] + m1[0]) * 0.5,
                            (m0[1] + m1[1]) * 0.5,
                            (m0[2] + m1[2]) * 0.5
                        };
                        var visMid = new[]
                        {
                            (v0[0] + v1[0]) * 0.5,
                            (v0[1] + v1[1]) * 0.5,
                            (v0[2] + v1[2]) * 0.5
                        };
                        if (Distance3D(modelMid, visMid) > VisibleEdgeModelMidpointMaxSepM)
                            continue;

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
                    int hlvMode = (int)swDisplayMode_e.swFACETED_HIDDEN_GREYED;
                    if (prevMode != hlvMode)
                    {
                        view.SetDisplayMode3(false, hlvMode, false, true);
                        _polylineDisplayRestoreView = view;
                        _polylineDisplayRestoreMode = prevMode;
                    }

                    fetched = TryFetchPolylines7(view, out polyData, out edgeArr);
                    if (fetched && _polylineDisplayRestoreView != null)
                        Console.WriteLine(
                            $"[benddim 可见边] 视图原为显示模式 {prevMode}，已临时切换为 HLV 以读取 GetPolylines7");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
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
            BendDimLogVerbose(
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
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine("[benddim 可见边] 列举失败: " + ex.Message);
            }
        }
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
    }
}