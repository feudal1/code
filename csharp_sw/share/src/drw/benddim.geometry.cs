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
        static double AcuteAngleBetweenPlanesDegrees(double[] n1, double[] n2)
        {
            double dot = n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2];
            dot = Math.Max(-1, Math.Min(1, dot));
            double ang = Math.Acos(dot) * 180 / Math.PI;
            return ang > 90 ? 180 - ang : ang;
        }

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

        /// <summary>SolidWorks 平面 ax+by+cz=root；取平面上距原点最近的一点（米）。</summary>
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

        /// <summary>面上实际区域的内点（顶点重心）；避免平面方程根点落在原点附近、SelectByRay 拾不到钣金。</summary>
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

        /// <summary>两平行面法向间距低于本值时，改用沿折弯测量方向的面内区间间隙（米）。</summary>
        const double CoplanarPlanePerpTolM = 0.002;

        /// <summary>法向间距明显大于面内/轴向间隙时，优先面内值（避免 568 误当 536）。</summary>
        const double FaceDistPreferInPlaneOverPerpMarginM = 0.02;

        /// <summary>法向间距在此范围内且面内跨度不大时，视为台阶尺寸，保留法向值（约 20～40 mm）。</summary>
        const double FaceDistStepPerpMinM = 0.005;
        const double FaceDistStepPerpMaxM = 0.10;

        /// <summary>节点间：法向距低于本值时改优先沿折弯/面内台阶（米），避免 10 mm 法向误当主间距。</summary>
        const double InterNodeSmallPerpMaxM = 0.015;

        /// <summary>节点间沿折弯/面内主台阶常见范围（米），可含略超 100 mm 台阶带的 101 mm 等。</summary>
        const double InterNodeSpanPreferMinM = 0.035;
        const double InterNodeSpanPreferMaxM = 0.120;

        /// <summary>节点间：法向距很小时，两面顶点最小距超过本值则优先该跨距（如 161 mm 板长向）。</summary>
        const double InterNodeLargeVtxSpanMinM = 0.080;
        const double InterNodeLargeVtxSpanMaxM = 0.250;

        /// <summary>点到平面的垂直距离（米）；平面方程 ax+by+cz=root。</summary>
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

        /// <summary>钣金标注常用测量方向：平面法向 × 折弯轴（在面内、垂直于折弯线）。</summary>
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

        /// <summary>沿单位方向，两平面面域投影区间之间的最小间隙（米）；重叠则 0。</summary>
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

        /// <summary>两平面各自顶点之间的最小 3D 距离（共面但区域分离时 ≈ 536 mm）。</summary>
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

        /// <summary>两面顶点最小距及其单位方向（A→B）。</summary>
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

        /// <summary>两棱端点之间的最小 3D 距离（台阶面距常对应端点对，而非棱中点）。</summary>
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

        /// <summary>两点沿单位测量方向的标量间距（米），与两面几何面距同一方向。</summary>
        static double GetSeparationAlongUnitDirection(double[] pointA, double[] pointB, double[] unitDir) =>
            Math.Abs(Dot3(Subtract3(pointA, pointB), unitDir));

        /// <summary>将 faceA 平面法向调整为指向 faceB 一侧。</summary>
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

        /// <summary>
        /// 解析与 <paramref name="referenceDistM"/> / 两面几何面距一致的测量单位方向（模型空间）。
        /// 平行面优先法向、沿折弯轴、面内台阶方向；无法解析时返回 false。
        /// </summary>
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

        /// <summary>两棱中点沿测量方向间距（与两面距同向；无面信息时退回模型 3D 直线距）。</summary>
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

        /// <summary>将模型点正交投影到平面 Face 上（米）。</summary>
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

        /// <summary>模型点是否在目标平面 Face 上（法向距，米）。</summary>
        static bool IsModelPointOnTargetPlane(Face face, double[] point, double maxDistM = 0.0002)
        {
            if (face == null || point == null || point.Length < 3)
                return false;
            if (!TryPointToPlaneDistanceM(face, point, out var d))
                return false;
            return d <= maxDistM;
        }

        /// <summary>两平行面各自在面内两正交方向上的投影区间最大间隙（米）；不用世界 XYZ，避免错取板长 536。</summary>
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

        /// <summary>平行面：台阶用法向距；共面用法向面内间隙与顶点最小距（展开板长 536/350）。</summary>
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

        /// <summary>两面均为平面且夹角在 90°±tol 内则返回 true（不创建该尺寸）。非平面不参与判断。</summary>
        static bool IsAbout90DegreesBetweenPlanes(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return Math.Abs(acute - 90) <= tolDeg;
        }

        /// <summary>两面均为平面且法向平行（同向或反向，锐角为 0°）在容差内则 true；任一面非平面则 false。</summary>
        static bool ArePlanesParallelWithinTolerance(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return acute <= tolDeg;
        }

        /// <summary>直棱 3D 长度与投影到图纸 XY 后的 2D 长度（用于识别视图中退化为点的边线）。</summary>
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

        /// <summary>棱与视图法向平行：工程图里常显示为点，GetVisibleEntities 通常无对应 Edge。</summary>
        static bool IsEdgeEdgeOnInDrawingView(ISldWorks swApp, View view, Edge edge)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var len3, out var len2))
                return false;
            return len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
        }

        /// <summary>
        /// 工程图标注/调试锚点：边线棱用两端点图纸投影的中点（与 SelectByRay 拾取位置一致）；
        /// 非边线棱用 3D 几何中点。
        /// </summary>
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

        /// <summary>有视图上下文时优先 <see cref="TryGetEdgeDrawingAnchorForView"/>，否则退回 3D 中点。</summary>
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

        /// <summary>棱在图纸 XY 上投影长度足够，可作边—边或草图锚点（非边线/点）。</summary>
        /// <param name="allowEdgeOnInView">非 90° 折弯：允许视图中退化为边线/点的长棱，以及能匹配工程图可见边的模型棱。</param>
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

        /// <summary>模型空间点经 ModelToViewTransform 到工程图文档空间（AddDimension2 / SelectByRay 用）。</summary>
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

        /// <summary>模型空间点变换到工程图图纸坐标 XY（与 IView.ModelToViewTransform 一致，AddDimension2 使用）。</summary>
        static bool TryModelPointToSheetXY(ISldWorks swApp, View view, double[] model3, out double sheetX, out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out sheetX, out sheetY, out _))
                return false;
            return true;
        }

        /// <summary>打印新建 DisplayDimension 的测量值与图纸文字（前缀/后缀/标注等）。</summary>
        static void LogCreatedDisplayDimension(
            DisplayDimension? displayDim,
            string context,
            double leaderSheetX = double.NaN,
            double leaderSheetY = double.NaN)
        {
            if (displayDim == null)
            {
                Console.WriteLine($"[benddim 已建尺寸] {context} · DisplayDimension 为空");
                return;
            }

            try
            {
                string prefix = "";
                string suffix = "";
                string calloutAbove = "";
                string calloutBelow = "";
                try
                {
                    prefix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextPrefix) ?? "";
                    suffix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextSuffix) ?? "";
                    calloutAbove = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove) ?? "";
                    calloutBelow = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow) ?? "";
                }
                catch
                {
                    // ignored
                }

                double systemMm = double.NaN;
                double valuePropMm = double.NaN;
                string dimName = "";
                string dimTypeStr = "";
                try
                {
                    var dim = displayDim.GetDimension() as Dimension;
                    if (dim != null)
                    {
                        systemMm = dim.SystemValue * 1000;
                        try
                        {
                            valuePropMm = dim.Value * 1000;
                        }
                        catch
                        {
                            // ignored
                        }

                        dimName = dim.FullName ?? "";
                        try
                        {
                            dimTypeStr = dim.GetType().ToString();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
                catch
                {
                    // ignored
                }

                var textParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(prefix)) textParts.Add($"前缀={prefix}");
                if (!string.IsNullOrWhiteSpace(calloutAbove)) textParts.Add($"上={calloutAbove}");
                if (!string.IsNullOrWhiteSpace(calloutBelow)) textParts.Add($"下={calloutBelow}");
                if (!string.IsNullOrWhiteSpace(suffix)) textParts.Add($"后缀={suffix}");
                string textJoined = textParts.Count > 0 ? string.Join(" ", textParts) : "(无附加文字)";

                string measureStr = !double.IsNaN(systemMm)
                    ? $"SystemValue={systemMm:F4} mm"
                    : !double.IsNaN(valuePropMm)
                        ? $"Value={valuePropMm:F4} mm"
                        : "测量值未知";

                if (!double.IsNaN(valuePropMm) && !double.IsNaN(systemMm) &&
                    Math.Abs(valuePropMm - systemMm) > 0.01)
                    measureStr += $"，Value={valuePropMm:F4} mm";

                string placeStr = !double.IsNaN(leaderSheetX) && !double.IsNaN(leaderSheetY)
                    ? $" · 放置点图纸({leaderSheetX * 1000:F3},{leaderSheetY * 1000:F3}) mm"
                    : "";

                string typeStr = string.IsNullOrEmpty(dimTypeStr) ? "" : $" · 类型={dimTypeStr}";
                string nameStr = string.IsNullOrEmpty(dimName) ? "" : $" · {dimName}";

                Console.WriteLine(
                    $"[benddim 已建尺寸] {context} · {measureStr} · 文字「{textJoined}」{typeStr}{nameStr}{placeStr}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 已建尺寸] {context} · 读取尺寸内容失败: {ex.Message}");
            }
        }

        static bool TryGetDisplayDimensionSystemValueM(DisplayDimension? displayDim, out double valueM)
        {
            valueM = double.NaN;
            if (displayDim == null) return false;
            try
            {
                if (displayDim.GetDimension() is Dimension dim)
                {
                    valueM = dim.SystemValue;
                    return !double.IsNaN(valueM) && valueM > 0;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static double GetDimensionMatchSlackM(double referenceM)
        {
            if (referenceM <= 1e-6)
                return BendDimMeasureMaxDeviationM;
            double slack = Math.Max(
                BendDimMeasureMaxDeviationM,
                Math.Abs(referenceM) * BendDimMeasureMaxDeviationRelative);
            if (referenceM > 0.2)
                slack = Math.Max(slack, BendDimMeasureMaxDeviationLargeFloorM);
            else if (referenceM < 0.05)
                slack = Math.Max(slack, BendDimMeasureMaxDeviationSmallFloorM);
            return slack;
        }

        /// <summary>可见边配对：棱中点距与两面几何面距允许的最大偏差（米）。</summary>
        static double GetVisiblePairFaceDistanceSlackM(double faceDistM) =>
            faceDistM <= 1e-6 ? BendDimVisiblePairFaceDistSlackFloorM : GetDimensionMatchSlackM(faceDistM);

        /// <summary>
        /// 可见边—边几何自检：用两面距 + 棱长/中点距，不用分档「期望容差」。
        /// </summary>
        static bool IsVisibleEdgePairGeometricallyPlausible(
            Edge edge1,
            Edge edge2,
            double midSepM,
            double faceDistM,
            out string? rejectReason)
        {
            rejectReason = null;
            if (edge1 == null || edge2 == null || midSepM <= 1e-9)
                return false;

            if (faceDistM > 1e-6)
            {
                double slack = GetVisiblePairFaceDistanceSlackM(faceDistM);
                double faceDiff = Math.Abs(midSepM - faceDistM);
                if (faceDiff > slack)
                {
                    rejectReason =
                        $"棱中点距{midSepM * 1000:F1}mm与两面距{faceDistM * 1000:F1}mm差{faceDiff * 1000:F1}mm(限{slack * 1000:F1}mm)";
                    return false;
                }
            }

            if (midSepM > BendDimEdgePairShortEdgeMidSepThresholdM &&
                TryGetEdgeLineEndpointsModel(edge1, out _, out _, out var len1) &&
                TryGetEdgeLineEndpointsModel(edge2, out _, out _, out var len2))
            {
                double maxLen = Math.Max(len1, len2);
                if (maxLen < midSepM * BendDimEdgePairShortEdgeMaxLenVsMidSep)
                {
                    rejectReason =
                        $"两棱偏短(Lmax={maxLen * 1000:F1}mm)相对中点距{midSepM * 1000:F1}mm，不宜代表两面间距";
                    return false;
                }
            }

            return true;
        }

        static bool IsDimensionValuePlausible(double measuredM, double referenceM, out string reason)
        {
            reason = "";
            if (referenceM <= 1e-6 || double.IsNaN(measuredM) || measuredM <= 0)
                return true;

            double diff = Math.Abs(measuredM - referenceM);
            double slack = GetDimensionMatchSlackM(referenceM);
            if (diff <= slack)
                return true;

            reason = $"偏差{diff * 1000:F2}mm>限{slack * 1000:F1}mm";
            return false;
        }

        /// <summary>
        /// 棱中点/锚点间距：模型空间沿两面测量方向投影（与 FaceToFaceDistance 一致）；
        /// 无法解析方向时退回 3D 直线距（不用图纸 XY，避免边线棱投影坍缩）。
        /// </summary>
        static double GetAnchorSeparationForFaceDistanceCheck(
            ISldWorks? swApp,
            View? view,
            double[] pointA,
            double[] pointB,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            double referenceDistM = 0)
        {
            if (measureFaceA != null && measureFaceB != null)
            {
                if (TryResolveFacePairMeasureUnitDirection(
                        measureFaceA, measureFaceB, bendAxis, referenceDistM, out var unitDir) &&
                    unitDir != null && unitDir.Length >= 3)
                    return GetSeparationAlongUnitDirection(pointA, pointB, unitDir);

                if (TryGetMinVertexSeparationUnitDirection(
                        measureFaceA, measureFaceB, out var vtxDir, out _) &&
                    vtxDir != null && vtxDir.Length >= 3)
                    return GetSeparationAlongUnitDirection(pointA, pointB, vtxDir);
            }

            return Distance3D(pointA, pointB);
        }

        static bool AreModelPointsPlausibleForHiddenFallback(
            double[] pointA,
            double[] pointB,
            double faceDistM,
            out double separationM,
            ISldWorks? swApp = null,
            View? view = null,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            bool interNodePair = false)
        {
            separationM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, pointA, pointB, measureFaceA, measureFaceB, bendAxis, faceDistM);
            if (faceDistM <= 1e-6 || double.IsNaN(separationM) || separationM <= 0)
                return true;

            double slack = GetDimensionMatchSlackM(faceDistM);
            if (interNodePair)
                slack = Math.Max(slack, 0.002);

            if (Math.Abs(separationM - faceDistM) <= slack)
                return true;

            // 节点间外一级：顶点 3D 跨距与 FaceToFaceDistanceInterNode 常差 0.02 mm，投影分量可能误为板厚
            if (interNodePair)
            {
                double d3 = Distance3D(pointA, pointB);
                if (Math.Abs(d3 - faceDistM) <= slack)
                {
                    separationM = d3;
                    return true;
                }
            }

            return false;
        }

        static int GetMeasureValueBucket(double measuredM) =>
            (int)Math.Round(measuredM / BendDimDuplicateMeasureBucketM);

        static void RecordInterNodeMeasureAttempt(double distM, double areaAMm2, double areaBMm2)
        {
            _interNodeAttemptedMeasures ??= new List<(double distM, double areaAMm2, double areaBMm2)>();
            _interNodeAttemptedMeasures.Add((distM, areaAMm2, areaBMm2));
        }

        static bool AreasMatchCrossPairMm2(double a1, double a2, double b1, double b2)
        {
            double tol = Math.Max(Math.Max(a1, a2), Math.Max(b1, b2)) * 0.02;
            return (Math.Abs(a1 - b1) <= tol && Math.Abs(a2 - b2) <= tol) ||
                   (Math.Abs(a1 - b2) <= tol && Math.Abs(a2 - b1) <= tol);
        }

        /// <summary>节点间已尝试过的跨距，节点内三级面不再重复（如 32.13 mm）。</summary>
        static bool TertiaryMatchesInterNodeAttempt(Face firstFace, Face secFace, double distM)
        {
            if (_interNodeAttemptedMeasures == null || _interNodeAttemptedMeasures.Count == 0)
                return false;
            double a1 = GetFaceAreaMm2(firstFace);
            double a2 = GetFaceAreaMm2(secFace);
            foreach (var t in _interNodeAttemptedMeasures)
            {
                double slack = GetDimensionMatchSlackM(Math.Max(t.distM, distM));
                if (Math.Abs(t.distM - distM) > slack)
                    continue;
                if (AreasMatchCrossPairMm2(a1, a2, t.areaAMm2, t.areaBMm2))
                    return true;
            }

            return false;
        }

        static bool IsMeasureValueBucketOccupied(double measuredM)
        {
            if (measuredM <= 1e-6)
                return false;
            _placedMeasureValueBuckets ??= new HashSet<int>();
            return _placedMeasureValueBuckets.Contains(GetMeasureValueBucket(measuredM));
        }

        static bool TryRegisterUniqueMeasureValue(double measuredM, out string failReason)
        {
            failReason = "";
            _placedMeasureValueBuckets ??= new HashSet<int>();
            if (_placedMeasureValueBuckets.Add(GetMeasureValueBucket(measuredM)))
                return true;

            failReason = $"测量值{measuredM * 1000:F1}mm与本命令已建尺寸重复";
            return false;
        }

        /// <summary>丢弃误建尺寸：须紧接在 AddDimension2 之后调用（中间勿 ClearSelection2，否则 Undo 撤不掉尺寸）。</summary>
        static bool TryRevertErroneousDimension(ModelDoc2 drawingDoc, DisplayDimension? displayDim)
        {
            if (displayDim == null) return true;

            try
            {
                drawingDoc.EditUndo2(1);
                return true;
            }
            catch
            {
                // ignored
            }

            try
            {
                drawingDoc.ClearSelection2(true);
                ((Entity)displayDim).Select4(false, null);
                drawingDoc.EditDelete();
                drawingDoc.ClearSelection2(true);
                return true;
            }
            catch
            {
                // ignored
            }

            Console.WriteLine("[benddim] 警告: 误建尺寸未能撤销/删除，请手动删除图纸上残留尺寸");
            return false;
        }

        /// <summary>AddDimension2 成功后校验 SystemValue；离谱则删尺寸并返回 false。</summary>
    }
}
