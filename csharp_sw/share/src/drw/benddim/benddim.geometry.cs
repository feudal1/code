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
        static bool TryGetPlaneUnitNormal(Face face, out double nx, out double ny, out double nz)
        {
            nx = ny = nz = 0;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            double len = Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
            if (len < 1e-12) return false;
            nx = p[0] / len;
            ny = p[1] / len;
            nz = p[2] / len;
            return true;
        }
        static bool TryGetPointOnPlane(Face face, out double[]? point)
        {
            point = null;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            if (p == null || p.Length < 4) return false;
            double len2 = p[0] * p[0] + p[1] * p[1] + p[2] * p[2];
            if (len2 < 1e-24) return false;
            double root = p[3];
            point = new[] { p[0] * root / len2, p[1] * root / len2, p[2] * root / len2 };
            return true;
        }
        static bool TryGetFaceInteriorPoint(Face face, out double[]? point)
        {
            point = null;
            if (face == null)
                return false;

            double sx = 0, sy = 0, sz = 0;
            int n = 0;
            var seen = new HashSet<string>();
            foreach (Edge e in (object[])face.GetEdges())
            {
                foreach (var vObj in new object[] { e.GetStartVertex(), e.GetEndVertex() })
                {
                    if (vObj is not Vertex v)
                        continue;
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3)
                        continue;
                    string key = $"{p[0]:F6}|{p[1]:F6}|{p[2]:F6}";
                    if (!seen.Add(key))
                        continue;
                    sx += p[0];
                    sy += p[1];
                    sz += p[2];
                    n++;
                }
            }

            if (n > 0)
            {
                point = new[] { sx / n, sy / n, sz / n };
                return true;
            }

            return TryGetPointOnPlane(face, out point);
        }
        const double CoplanarPlanePerpTolM = 0.002;
        const double FaceDistPreferInPlaneOverPerpMarginM = 0.02;
        const double FaceDistStepPerpMinM = 0.005;
        const double FaceDistStepPerpMaxM = 0.10;
        const double InterNodeSmallPerpMaxM = 0.015;
        const double InterNodeSpanPreferMinM = 0.035;
        const double InterNodeSpanPreferMaxM = 0.120;
        const double InterNodeLargeVtxSpanMinM = 0.080;
        const double InterNodeLargeVtxSpanMaxM = 0.250;
        static bool TryPointToPlaneDistanceM(Face planeFace, double[] point, out double distM)
        {
            distM = 0;
            var s = (Surface)planeFace.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            if (p == null || p.Length < 4 || point == null || point.Length < 3) return false;
            double len = Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
            if (len < 1e-12) return false;
            distM = Math.Abs((p[0] * point[0] + p[1] * point[1] + p[2] * point[2] - p[3]) / len);
            return true;
        }
        static bool TryGetBendMeasureDirectionInPlane(Face face, double[] bendAxis, out double[]? dir)
        {
            dir = null;
            if (bendAxis == null || !TryGetPlaneUnitNormal(face, out var nx, out var ny, out var nz))
                return false;

            double cx = ny * bendAxis[2] - nz * bendAxis[1];
            double cy = nz * bendAxis[0] - nx * bendAxis[2];
            double cz = nx * bendAxis[1] - ny * bendAxis[0];
            double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (len < 1e-9)
                return false;

            dir = new[] { cx / len, cy / len, cz / len };
            return true;
        }

        static void AccumulateFaceProjectionIntervalOnDirection(
            Face face,
            double[] dir,
            ref double minT,
            ref double maxT)
        {
            foreach (Edge e in (object[])face.GetEdges())
            {
                foreach (var vObj in new object[] { e.GetStartVertex(), e.GetEndVertex() })
                {
                    if (vObj is not Vertex v) continue;
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3) continue;
                    double t = p[0] * dir[0] + p[1] * dir[1] + p[2] * dir[2];
                    if (t < minT) minT = t;
                    if (t > maxT) maxT = t;
                }
            }
        }
        static double IntervalGapAlongDirection(Face faceA, Face faceB, double[] dir)
        {
            double minA = double.MaxValue, maxA = double.MinValue;
            double minB = double.MaxValue, maxB = double.MinValue;
            AccumulateFaceProjectionIntervalOnDirection(faceA, dir, ref minA, ref maxA);
            AccumulateFaceProjectionIntervalOnDirection(faceB, dir, ref minB, ref maxB);
            if (minA > maxA || minB > maxB)
                return 0;

            if (maxA < minB - 1e-9)
                return minB - maxA;
            if (maxB < minA - 1e-9)
                return minA - maxB;
            return 0;
        }

        static double TryParallelPlaneInPlaneSeparationM(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (bendAxis == null ||
                !ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return 0;

            double best = 0;
            if (TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) && dimDir != null)
                best = Math.Max(best, IntervalGapAlongDirection(faceA, faceB, dimDir));

            double axLen = Math.Sqrt(
                bendAxis[0] * bendAxis[0] + bendAxis[1] * bendAxis[1] + bendAxis[2] * bendAxis[2]);
            if (axLen > 1e-9)
            {
                var axUnit = new[]
                {
                    bendAxis[0] / axLen,
                    bendAxis[1] / axLen,
                    bendAxis[2] / axLen
                };
                best = Math.Max(best, IntervalGapAlongDirection(faceA, faceB, axUnit));
            }

            return best;
        }
        static double MinVertexSeparationBetweenFacesM(Face faceA, Face faceB) =>
            MinVertexSeparationBetweenFacesM(faceA, faceB, out _, out _);

        static double MinVertexSeparationBetweenFacesM(
            Face faceA,
            Face faceB,
            out double[]? bestOnA,
            out double[]? bestOnB)
        {
            bestOnA = bestOnB = null;
            double min = double.MaxValue;
            foreach (Edge ea in (object[])faceA.GetEdges())
            {
                foreach (Edge eb in (object[])faceB.GetEdges())
                {
                    if (!TryGetEdgeLineEndpointsModel(ea, out var pa0, out var pa1, out _) ||
                        !TryGetEdgeLineEndpointsModel(eb, out var pb0, out var pb1, out _))
                        continue;
                    foreach (var pa in new[] { pa0, pa1 })
                    {
                        foreach (var pb in new[] { pb0, pb1 })
                        {
                            double d = Distance3D(pa, pb);
                            if (d < min)
                            {
                                min = d;
                                bestOnA = pa;
                                bestOnB = pb;
                            }
                        }
                    }
                }
            }

            return min >= double.MaxValue * 0.5 ? 0 : min;
        }
        static bool TryGetMinVertexSeparationUnitDirection(
            Face faceA,
            Face faceB,
            out double[]? unitDir,
            out double separationM)
        {
            unitDir = null;
            separationM = MinVertexSeparationBetweenFacesM(faceA, faceB, out var onA, out var onB);
            if (separationM <= 1e-9 || onA == null || onB == null)
                return false;
            return TryNormalize3(Subtract3(onA, onB), out unitDir);
        }
        static double MinVertexSeparationBetweenEdgesM(
            Edge edgeA,
            Edge edgeB,
            out double[]? bestOnA,
            out double[]? bestOnB)
        {
            bestOnA = bestOnB = null;
            if (!TryGetEdgeLineEndpointsModel(edgeA, out var pa0, out var pa1, out _) ||
                !TryGetEdgeLineEndpointsModel(edgeB, out var pb0, out var pb1, out _))
                return 0;

            double min = double.MaxValue;
            foreach (var pa in new[] { pa0, pa1 })
            {
                foreach (var pb in new[] { pb0, pb1 })
                {
                    double d = Distance3D(pa, pb);
                    if (d < min)
                    {
                        min = d;
                        bestOnA = pa;
                        bestOnB = pb;
                    }
                }
            }

            return min >= double.MaxValue * 0.5 ? 0 : min;
        }

        static double Dot3(double[] a, double[] b) =>
            a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        static double[] Subtract3(double[] a, double[] b) =>
            new[] { b[0] - a[0], b[1] - a[1], b[2] - a[2] };

        static bool TryNormalize3(double[] v, out double[] unit)
        {
            unit = v;
            if (v == null || v.Length < 3)
                return false;
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12)
                return false;
            unit = new[] { v[0] / len, v[1] / len, v[2] / len };
            return true;
        }
        static double GetSeparationAlongUnitDirection(double[] pointA, double[] pointB, double[] unitDir) =>
            Math.Abs(Dot3(Subtract3(pointA, pointB), unitDir));
        static bool TryOrientPlaneNormalTowardFace(Face faceA, Face faceB, out double[] unitNormal)
        {
            unitNormal = Array.Empty<double>();
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return false;

            if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null &&
                TryGetFaceInteriorPoint(faceA, out var probeA) && probeA != null)
            {
                double dot = (probeB[0] - probeA[0]) * nx + (probeB[1] - probeA[1]) * ny +
                             (probeB[2] - probeA[2]) * nz;
                if (dot < 0)
                {
                    nx = -nx;
                    ny = -ny;
                    nz = -nz;
                }
            }

            unitNormal = new[] { nx, ny, nz };
            return true;
        }
        static bool TryResolveFacePairMeasureUnitDirection(
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            double referenceDistM,
            out double[]? unitDir)
        {
            unitDir = null;
            if (faceA == null || faceB == null)
                return false;

            GetParallelPlaneDistanceBreakdownM(
                faceA, faceB, bendAxis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out var dPicked, out var parallel, out _);

            if (!parallel)
                return false;

            if (!TryOrientPlaneNormalTowardFace(faceA, faceB, out var normal))
                return false;

            double refD = referenceDistM > 1e-9 ? referenceDistM : dPicked;
            double slack = refD > 1e-6 ? GetDimensionMatchSlackM(refD) : 1e-4;
            if (refD >= 0.015)
                slack = Math.Max(slack, 0.002);

            bool Matches(double d) => !double.IsNaN(d) && d > 1e-9 && Math.Abs(d - refD) <= slack;

            double dInBend = bendAxis != null ? TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis) : 0;

            // 节点间 ~30 mm：ref 与顶点跨距一致时沿顶点方向量，勿落回面内 2 mm 导致拾取校验失败
            if (Matches(dMinVtx) &&
                TryGetMinVertexSeparationUnitDirection(faceA, faceB, out var vtxDir, out _) &&
                vtxDir != null)
            {
                unitDir = vtxDir;
                return true;
            }

            // 与节点间面距一致：先匹配沿折弯/面内分量，再匹配法向（避免 ref=50 却用法向校 101 mm）
            if (Matches(dAlong) && bendAxis != null && TryNormalize3(bendAxis, out var axDir))
            {
                unitDir = axDir;
                return true;
            }

            if (bendAxis != null &&
                TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) &&
                dimDir != null &&
                Matches(dInBend) &&
                TryNormalize3(dimDir, out var bendInPlaneDir))
            {
                if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null &&
                    TryGetFaceInteriorPoint(faceA, out var probeA) && probeA != null)
                {
                    double along = Dot3(Subtract3(probeA, probeB), bendInPlaneDir);
                    if (along < 0)
                        bendInPlaneDir = new[] { -bendInPlaneDir[0], -bendInPlaneDir[1], -bendInPlaneDir[2] };
                }

                unitDir = bendInPlaneDir;
                return true;
            }

            if (Matches(dInPlane) &&
                MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out var inPlaneDir) > 1e-9 &&
                inPlaneDir != null && TryNormalize3(inPlaneDir, out var ipDir))
            {
                unitDir = ipDir;
                return true;
            }

            if (Matches(dPerp))
            {
                unitDir = normal;
                return true;
            }

            if (Matches(dPicked))
            {
                if (IsStepBandDistanceM(dPerp) || (!double.IsNaN(dPerp) && dPerp > 1e-9 &&
                    (double.IsNaN(dAlong) || dPerp >= dAlong) &&
                    (dInPlane < 1e-9 || dPerp >= dInPlane)))
                {
                    unitDir = normal;
                    return true;
                }

                double span = Math.Max(dAlong, Math.Max(dInPlane, dMinVtx));
                if (Math.Abs(span - refD) <= slack)
                {
                    if (dAlong >= dInPlane - 1e-9 && dAlong >= dMinVtx - 1e-9 &&
                        bendAxis != null && TryNormalize3(bendAxis, out axDir))
                    {
                        unitDir = axDir;
                        return true;
                    }

                    if (dInPlane > 1e-9 &&
                        MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out inPlaneDir) > 1e-9 &&
                        inPlaneDir != null && TryNormalize3(inPlaneDir, out ipDir))
                    {
                        unitDir = ipDir;
                        return true;
                    }
                }
            }

            unitDir = normal;
            return true;
        }
        static bool TryGetEdgeMidpointSeparationM(
            Edge edgeA,
            Edge edgeB,
            ISldWorks? swApp,
            View? view,
            out double[]? midA,
            out double[]? midB,
            out double separationM,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            double referenceDistM = 0)
        {
            midA = midB = null;
            separationM = 0;
            if (swApp != null && view != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, edgeA, out midA) && midA != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, edgeB, out midB) && midB != null)
            {
                separationM = GetAnchorSeparationForFaceDistanceCheck(
                    swApp, view, midA, midB, measureFaceA, measureFaceB, bendAxis, referenceDistM);
                return separationM > 1e-9;
            }

            if (!TryGetEdgeMidpointModel(edgeA, out midA) || midA == null ||
                !TryGetEdgeMidpointModel(edgeB, out midB) || midB == null)
                return false;
            separationM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, midA, midB, measureFaceA, measureFaceB, bendAxis, referenceDistM);
            return separationM > 1e-9;
        }

        static double MinDistancePointToSegment(double[] p, double[] a, double[] b)
        {
            var ab = new[] { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
            double ab2 = ab[0] * ab[0] + ab[1] * ab[1] + ab[2] * ab[2];
            if (ab2 < 1e-18)
                return Distance3D(p, a);
            double t = ((p[0] - a[0]) * ab[0] + (p[1] - a[1]) * ab[1] + (p[2] - a[2]) * ab[2]) / ab2;
            t = Math.Max(0, Math.Min(1, t));
            var q = new[] { a[0] + ab[0] * t, a[1] + ab[1] * t, a[2] + ab[2] * t };
            return Distance3D(p, q);
        }
        static bool TrySnapModelPointOntoFacePlane(Face face, double[] pointIn, out double[]? onPlane)
        {
            onPlane = null;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane() || pointIn == null || pointIn.Length < 3)
                return false;
            var pl = (double[])s.PlaneParams;
            if (pl == null || pl.Length < 4)
                return false;
            double len = Math.Sqrt(pl[0] * pl[0] + pl[1] * pl[1] + pl[2] * pl[2]);
            if (len < 1e-12)
                return false;
            double signedDist = (pl[0] * pointIn[0] + pl[1] * pointIn[1] + pl[2] * pointIn[2] - pl[3]) / len;
            onPlane = new[]
            {
                pointIn[0] - pl[0] / len * signedDist,
                pointIn[1] - pl[1] / len * signedDist,
                pointIn[2] - pl[2] / len * signedDist
            };
            return true;
        }
        static bool IsModelPointOnTargetPlane(Face face, double[] point, double maxDistM = 0.0002)
        {
            if (face == null || point == null || point.Length < 3)
                return false;
            if (!TryPointToPlaneDistanceM(face, point, out var d))
                return false;
            return d <= maxDistM;
        }
        static double MaxInPlaneProjectionGapBetweenFacesM(Face faceA, Face faceB) =>
            MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out _);

        static double MaxInPlaneProjectionGapBetweenFacesM(
            Face faceA,
            Face faceB,
            out double[]? gapUnitDir)
        {
            gapUnitDir = null;
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return 0;

            // u = n × Z
            double ux = ny;
            double uy = -nx;
            double uz = 0;
            double uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            if (uLen < 1e-9)
            {
                ux = 0;
                uy = nz;
                uz = -ny;
                uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            }

            if (uLen < 1e-9)
                return 0;

            ux /= uLen;
            uy /= uLen;
            uz /= uLen;

            double vx = ny * uz - nz * uy;
            double vy = nz * ux - nx * uz;
            double vz = nx * uy - ny * ux;
            double vLen = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (vLen < 1e-9)
            {
                gapUnitDir = new[] { ux, uy, uz };
                return IntervalGapAlongDirection(faceA, faceB, gapUnitDir);
            }

            vx /= vLen;
            vy /= vLen;
            vz /= vLen;

            double gu = IntervalGapAlongDirection(faceA, faceB, new[] { ux, uy, uz });
            double gv = IntervalGapAlongDirection(faceA, faceB, new[] { vx, vy, vz });
            if (gu >= gv)
            {
                gapUnitDir = new[] { ux, uy, uz };
                return gu;
            }

            gapUnitDir = new[] { vx, vy, vz };
            return gv;
        }
        static double PickParallelPlaneFaceDistanceM(
            double dPerp,
            double dInBend,
            double dInPlaneGap,
            double dMinVertex,
            bool parallel)
        {
            // 外圆柱一级面—二级面台阶（约 20～40 mm）：法向距即标注面距，勿用面内 568 斜距
            if (!double.IsNaN(dPerp) &&
                dPerp >= FaceDistStepPerpMinM &&
                dPerp <= FaceDistStepPerpMaxM)
                return dPerp;

            double dSpan = Math.Max(dInBend, dInPlaneGap);
            if (parallel && dPerp < CoplanarPlanePerpTolM && dMinVertex > dSpan + 1e-9)
                dSpan = dMinVertex;

            if (!double.IsNaN(dPerp))
            {
                if (dPerp < CoplanarPlanePerpTolM && dSpan > dPerp + 1e-9)
                    return dSpan;

                if (dSpan > dPerp + FaceDistPreferInPlaneOverPerpMarginM)
                    return dSpan;

                return Math.Max(dPerp, dSpan);
            }

            return dSpan;
        }
        static bool IsAbout90DegreesBetweenPlanes(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return Math.Abs(acute - 90) <= tolDeg;
        }
        static bool ArePlanesParallelWithinTolerance(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return acute <= tolDeg;
        }
        static bool TryGetEdgeProjectionLengths(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double lenModelM,
            out double lenSheet2dM)
        {
            lenModelM = lenSheet2dM = 0;
            if (!TryGetEdgeLineEndpointsModel(edge, out var p0, out var p1, out lenModelM))
                return false;
            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;
            lenSheet2dM = Distance2D(x0, y0, x1, y1);
            return true;
        }
        static bool IsEdgeEdgeOnInDrawingView(ISldWorks swApp, View view, Edge edge)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var len3, out var len2))
                return false;
            return len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
        }
        static bool TryGetEdgeDrawingAnchorForView(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double[] modelAnchor,
            out double sheetX,
            out double sheetY,
            out string anchorSource)
        {
            modelAnchor = Array.Empty<double>();
            sheetX = sheetY = double.NaN;
            anchorSource = "";
            if (!TryGetEdgeLineEndpointsModel(edge, out var p0, out var p1, out _))
                return false;

            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;

            sheetX = (x0 + x1) * 0.5;
            sheetY = (y0 + y1) * 0.5;
            modelAnchor = new[]
            {
                (p0[0] + p1[0]) * 0.5,
                (p0[1] + p1[1]) * 0.5,
                (p0[2] + p1[2]) * 0.5
            };

            if (IsEdgeEdgeOnInDrawingView(swApp, view, edge))
            {
                double sheetSpanMm = Distance2D(x0, y0, x1, y1) * 1000.0;
                anchorSource = $"边线棱·端点投影中点(图纸Δ{sheetSpanMm:F2}mm)";
                return true;
            }

            anchorSource = "3D棱中点";
            return true;
        }
        static bool TryGetEdgeDrawingAnchorModel(
            ISldWorks? swApp,
            View? view,
            Edge edge,
            out double[]? anchor)
        {
            anchor = null;
            if (swApp != null && view != null &&
                TryGetEdgeDrawingAnchorForView(swApp, view, edge, out var a, out _, out _, out _))
            {
                anchor = a;
                return true;
            }

            return TryGetEdgeMidpointModel(edge, out anchor);
        }
        static bool IsEdgeUsableForDrawingDimensionAnchor(
            ISldWorks swApp, View view, Edge edge, bool allowEdgeOnInView = false)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var lenModelM, out var lenSheet2d))
                return false;
            if (lenSheet2d > VisibleEdgeEdgeOnSheetLenMaxM)
                return true;
            if (!allowEdgeOnInView || lenModelM < 1e-6)
                return false;
            if (IsEdgeEdgeOnInDrawingView(swApp, view, edge))
                return true;
            return swApp != null && view != null && FindVisibleEdge(swApp, view, edge) != null;
        }

        static void PruneEdgeOnEdgesFromList(ISldWorks swApp, View view, List<Edge> edges, bool allowEdgeOnInView = false)
        {
            if (allowEdgeOnInView)
                return;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, edges[i]))
                    edges.RemoveAt(i);
            }
        }
        static bool TryModelPointToDrawingDocSpace(
            ISldWorks swApp, View view, double[] model3, out double docX, out double docY, out double docZ)
        {
            docX = docY = docZ = 0;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null) return false;
                var mp = (MathPoint)math.CreatePoint(model3);
                if (mp == null) return false;
                var modelToSheet = (MathTransform)view.ModelToViewTransform;
                if (modelToSheet == null) return false;
                mp = (MathPoint)mp.MultiplyTransform(modelToSheet);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3) return false;
                docX = arr[0];
                docY = arr[1];
                docZ = arr[2];
                return true;
            }
            catch
            {
                return false;
            }
        }
        static bool TryModelPointToSheetXY(ISldWorks swApp, View view, double[] model3, out double sheetX, out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out sheetX, out sheetY, out _))
                return false;
            return true;
        }
    }
}