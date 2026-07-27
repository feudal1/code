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

        static double GetModelPointAxisCoordMm(double[] pt, char axis) =>
            axis == 'x' ? pt[0] * 1000.0 : axis == 'y' ? pt[1] * 1000.0 : pt[2] * 1000.0;

        static double GetModelPointAxisCoordM(double[] pt, char axis) =>
            axis == 'x' ? pt[0] : axis == 'y' ? pt[1] : pt[2];

        /// <summary>折弯圆弧中点（内弧棱中点）；失败则退回圆柱轴心。</summary>
        static bool TryGetBendArcMidpointModel(BendNode? node, out double[]? arcMid)
        {
            arcMid = null;
            if (node == null)
                return false;
            if (node.InnerCylinderFace != null &&
                TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out arcMid) &&
                arcMid != null)
                return true;
            if (node.Center != null && node.Center.Length >= 3)
            {
                arcMid = new[] { node.Center[0], node.Center[1], node.Center[2] };
                return true;
            }

            return false;
        }

        /// <summary>平面法向主分量轴（±x/±y/±z），轴由 SW PlaneParams 决定。</summary>
        static bool TryGetPlaneDominantNormalAxis(Face face, out char axis, out int normalSign)
        {
            axis = 'x';
            normalSign = 0;
            if (!TryGetPlaneUnitNormal(face, out var nx, out var ny, out var nz))
                return false;

            double ax = Math.Abs(nx);
            double ay = Math.Abs(ny);
            double az = Math.Abs(nz);
            if (ax >= ay && ax >= az)
            {
                axis = 'x';
                normalSign = nx < -1e-6 ? -1 : (nx > 1e-6 ? 1 : 0);
            }
            else if (ay >= ax && ay >= az)
            {
                axis = 'y';
                normalSign = ny < -1e-6 ? -1 : (ny > 1e-6 ? 1 : 0);
            }
            else
            {
                axis = 'z';
                normalSign = nz < -1e-6 ? -1 : (nz > 1e-6 ? 1 : 0);
            }

            return normalSign != 0;
        }

        /// <summary>平面主法向轴（±x/±y/±z）及面上代表点在该轴坐标（mm）。</summary>
        static bool TryGetPlaneDominantNormalAxisPosition(
            Face face,
            out char axis,
            out int normalSign,
            out double positionMm)
        {
            axis = 'x';
            normalSign = 0;
            positionMm = 0;
            if (!TryGetPlaneDominantNormalAxis(face, out axis, out normalSign))
                return false;
            if (!TryGetFaceInteriorPoint(face, out var pt) || pt == null)
                return false;

            positionMm = GetModelPointAxisCoordMm(pt, axis);
            return true;
        }

        static string FormatFaceNormalAxisPositionLabel(Face? face)
        {
            if (face == null || !TryGetPlaneDominantNormalAxisPosition(face, out var axis, out var sign, out var posMm))
                return "";
            return $"{sign}{axis}@{posMm:F1}";
        }

        /// <summary>两平面主法向同轴且平行时，面距 = |法向位置坐标差|（米）。</summary>
        static bool TryGetFacePairNormalAxisPositionDistanceM(Face faceA, Face faceB, out double distM)
        {
            distM = 0;
            if (faceA == null || faceB == null)
                return false;
            if (!((Surface)faceA.GetSurface()).IsPlane() || !((Surface)faceB.GetSurface()).IsPlane())
                return false;
            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;
            if (!TryGetPlaneDominantNormalAxisPosition(faceA, out var axisA, out _, out var posAMm) ||
                !TryGetPlaneDominantNormalAxisPosition(faceB, out var axisB, out _, out var posBMm))
                return false;
            if (axisA != axisB)
                return false;

            distM = Math.Abs(posAMm - posBMm) / 1000.0;
            return distM > 1e-9;
        }

        static bool TryPickArcRelativeAxisByCoordinateDelta(
            double[] pt,
            double[] arcMid,
            out char axis,
            out int directionSign,
            out double positionMm)
        {
            axis = 'x';
            directionSign = 0;
            positionMm = 0;
            double dx = pt[0] - arcMid[0];
            double dy = pt[1] - arcMid[1];
            double dz = pt[2] - arcMid[2];

            char bestAxis = 'x';
            double bestAbsDelta = -1;
            void Consider(char ax, double delta)
            {
                double ad = Math.Abs(delta);
                if (ad > bestAbsDelta)
                {
                    bestAbsDelta = ad;
                    bestAxis = ax;
                }
            }

            Consider('x', dx);
            Consider('y', dy);
            Consider('z', dz);
            if (bestAbsDelta < 1e-9)
                return false;

            axis = bestAxis;
            double delta = axis == 'x' ? dx : axis == 'y' ? dy : dz;
            directionSign = delta > 0 ? 1 : -1;
            positionMm = GetModelPointAxisCoordMm(pt, axis);
            return true;
        }

        /// <summary>
        /// 方向轴：SW 平面法向主分量；正=面坐标 &lt; 弧中点坐标（面50、弧55 → 1x@50(弧55)）。
        /// </summary>
        static bool TryGetFaceArcMidRelativeAxisPosition(
            BendNode? node,
            Face face,
            out char axis,
            out int directionSign,
            out double facePositionMm,
            out double arcMidPositionMm)
        {
            axis = 'x';
            directionSign = 0;
            facePositionMm = 0;
            arcMidPositionMm = 0;
            if (face == null || node == null)
                return false;
            if (!TryGetBendArcMidpointModel(node, out var arcMid) || arcMid == null)
                return false;
            if (!TryGetFaceInteriorPoint(face, out var pt) || pt == null)
                return false;

            if (!TryGetPlaneDominantNormalAxis(face, out axis, out _))
            {
                if (!TryPickArcRelativeAxisByCoordinateDelta(pt, arcMid, out axis, out directionSign, out facePositionMm))
                    return false;
                arcMidPositionMm = GetModelPointAxisCoordMm(arcMid, axis);
                return true;
            }

            double faceCoordM = GetModelPointAxisCoordM(pt, axis);
            double arcCoordM = GetModelPointAxisCoordM(arcMid, axis);
            facePositionMm = faceCoordM * 1000.0;
            arcMidPositionMm = arcCoordM * 1000.0;
            directionSign = faceCoordM < arcCoordM ? 1 : -1;
            return true;
        }

        static bool TryGetFaceArcMidRelativeAxisPosition(
            BendNode? node,
            Face face,
            out char axis,
            out int directionSign,
            out double positionMm) =>
            TryGetFaceArcMidRelativeAxisPosition(
                node, face, out axis, out directionSign, out positionMm, out _);

        static string FormatFaceArcMidRelativeLabel(BendNode? node, Face? face)
        {
            if (node == null || face == null ||
                !TryGetFaceArcMidRelativeAxisPosition(
                    node, face, out var axis, out var sign, out var faceMm, out var arcMm))
                return "";
            return $"{sign}{axis}@{faceMm:F1}(弧{arcMm:F1})";
        }

        /// <summary>
        /// 节点间外一级：两面的弧相对方向须相反（同轴、相对各自内弧中点 ± 不同）。
        /// 正=面坐标 &lt; 弧中点；两面同号表示同侧，不标节点间面距。
        /// </summary>
        static bool AreInterNodeOuterFirstFacesOppositeArcRelativeSide(
            BendNode? nodeA,
            Face faceA,
            BendNode? nodeB,
            Face faceB)
        {
            if (faceA == null || faceB == null)
                return false;
            if (nodeA != null && nodeB != null &&
                TryGetFaceArcMidRelativeAxisPosition(nodeA, faceA, out var axisA, out var signA, out _) &&
                TryGetFaceArcMidRelativeAxisPosition(nodeB, faceB, out var axisB, out var signB, out _) &&
                axisA == axisB)
                return signA != signB;

            return !AreParallelPlaneNormalsSameDirection(faceA, faceB);
        }

        /// <summary>
        /// 节点内一级—二级：外一级与二级须相对同一折弯内弧中点异侧（同轴、± 不同）。
        /// 正=面坐标 &lt; 弧中点；两面同号（如均为 -1y）不配对。
        /// </summary>
        static bool AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(
            BendNode? node,
            Face outerFirst,
            Face secFace)
        {
            if (node == null || outerFirst == null || secFace == null)
                return false;
            if (!TryGetFaceArcMidRelativeAxisPosition(node, outerFirst, out var axisA, out var signA, out _) ||
                !TryGetFaceArcMidRelativeAxisPosition(node, secFace, out var axisB, out var signB, out _))
                return false;
            return axisA == axisB && signA != signB;
        }

        /// <summary>可视化：相对折弯内弧中点的方向 + 面坐标 + 弧中点坐标；无节点时回退法向轴位置。</summary>
        static string FormatFaceVisualDetailLabel(BendNode? node, Face? face)
        {
            if (face == null)
                return "";
            if (node != null)
            {
                string arc = FormatFaceArcMidRelativeLabel(node, face);
                if (arc.Length > 0)
                    return arc;
            }
            return FormatFaceNormalAxisPositionLabel(face);
        }

        const double CoplanarPlanePerpTolM = 0.002;
        const double FaceDistPreferInPlaneOverPerpMarginM = 0.02;
        /// <summary>台阶带面距分量噪声下限（5 mm）；无 mm 上限，大跨距由 BREP Pick 决定。</summary>
        const double FaceDistStepPerpMinM = 0.005;
        const double InterNodeSmallPerpMaxM = 0.015;
        /// <summary>节点间/跨距分量噪声下限（35 mm）；无 mm 上限。</summary>
        const double InterNodeSpanPreferMinM = 0.035;
        const double InterNodeLargeVtxSpanMinM = 0.080;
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

        /// <summary>单面上一根直棱的头尾端点；棱长须与期望面距一致（容差内）。</summary>
        static bool TryGetStepBandEdgeEndpointsOnFace(
            Face face,
            double[]? bendAxis,
            double preferDistM,
            out double[]? point0,
            out double[]? point1,
            out double edgeLenM,
            bool requireNonParallelToBendAxis = true)
        {
            point0 = point1 = null;
            edgeLenM = 0;
            if (face == null || preferDistM <= 1e-6)
                return false;

            double slack = GetDimensionMatchSlackM(preferDistM);
            var candidates = new List<(double[] p0, double[] p1, double len)>();
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (!EdgeIsAdjacentToFace(e, face) ||
                    !TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var len))
                    continue;
                if (Math.Abs(len - preferDistM) > slack)
                    continue;
                if (requireNonParallelToBendAxis && bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis))
                    continue;
                candidates.Add((p0, p1, len));
            }

            if (candidates.Count == 0)
                return false;

            var pick = candidates.OrderBy(c => Math.Abs(c.len - preferDistM)).First();
            point0 = pick.p0;
            point1 = pick.p1;
            edgeLenM = pick.len;
            return true;
        }

        readonly struct FaceEdgeLineInfo
        {
            public FaceEdgeLineInfo(
                Face face,
                Edge edge,
                double[] p0,
                double[] p1,
                double lenM,
                bool parallelToBendAxis,
                bool inStepBand)
            {
                Face = face;
                Edge = edge;
                P0 = p0;
                P1 = p1;
                LenM = lenM;
                ParallelToBendAxis = parallelToBendAxis;
                InStepBand = inStepBand;
            }

            public Face Face { get; }
            public Edge Edge { get; }
            public double[] P0 { get; }
            public double[] P1 { get; }
            public double LenM { get; }
            public bool ParallelToBendAxis { get; }
            public bool InStepBand { get; }
            public double[] Midpoint => new[]
            {
                (P0[0] + P1[0]) * 0.5,
                (P0[1] + P1[1]) * 0.5,
                (P0[2] + P1[2]) * 0.5
            };
        }

        static List<FaceEdgeLineInfo> CollectFaceLineEdgesForStepDebug(Face face, double[]? bendAxis)
        {
            var list = new List<FaceEdgeLineInfo>();
            if (face == null)
                return list;
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (!EdgeIsAdjacentToFace(e, face) ||
                    !EdgeIsOnFaceOuterLoop(e, face) ||
                    !TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var len))
                    continue;
                bool parallelBend = bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis);
                list.Add(new FaceEdgeLineInfo(face, e, p0, p1, len, parallelBend, false));
            }

            return list.OrderBy(l => l.ParallelToBendAxis ? 0 : 1).ThenByDescending(l => l.LenM).ToList();
        }

        static bool TryGetBendAxisCenterForFace(Face face, double[] bendAxis, out double[]? center)
        {
            center = null;
            if (face == null)
                return false;
            try
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    if (e == null)
                        continue;
                    foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                    {
                        if (adj == null || ReferenceEquals(adj, face))
                            continue;
                        if (TryGetCylinderData(adj, out var ctr, out var ax, out _) &&
                            ax != null && IsParallel(ax, bendAxis))
                        {
                            center = ctr;
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            var mids = new List<double[]>();
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (!EdgeIsOnFaceOuterLoop(e, face) ||
                    !TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out _))
                    continue;
                mids.Add(new[]
                {
                    (p0[0] + p1[0]) * 0.5,
                    (p0[1] + p1[1]) * 0.5,
                    (p0[2] + p1[2]) * 0.5
                });
            }

            if (mids.Count == 0)
                return false;

            center = new[]
            {
                mids.Average(m => m[0]),
                mids.Average(m => m[1]),
                mids.Average(m => m[2])
            };
            return true;
        }

        static double ScoreFaceEdgeLineForPairing(FaceEdgeLineInfo line, double[]? bendAxis, double[]? bendCenter)
        {
            double dist = bendAxis != null && bendCenter != null
                ? PointToAxisDistance(line.Midpoint, bendCenter, bendAxis)
                : 0;
            // 最长外环轮廓优先；同长度再偏离折弯远
            return line.LenM * 1e6 + dist;
        }

        static List<FaceEdgeLineInfo> PruneFaceLineEdgesForPairing(
            IReadOnlyList<FaceEdgeLineInfo> lines,
            double[]? bendAxis,
            double[]? bendCenter,
            int maxPerOrientation)
        {
            if (lines.Count == 0)
                return new List<FaceEdgeLineInfo>();

            List<FaceEdgeLineInfo> TakeGroup(bool parallel)
            {
                var group = lines.Where(l => l.ParallelToBendAxis == parallel)
                    .OrderByDescending(l => ScoreFaceEdgeLineForPairing(l, bendAxis, bendCenter))
                    .ToList();
                return group.Count <= maxPerOrientation ? group : group.Take(maxPerOrientation).ToList();
            }

            return TakeGroup(true).Concat(TakeGroup(false))
                .OrderBy(l => l.ParallelToBendAxis ? 0 : 1)
                .ThenByDescending(l => l.LenM)
                .ToList();
        }

        /// <summary>线—线配对用外环直棱：≥8mm（≈板厚除外）、最长轮廓优先、每取向封顶。</summary>
        static List<FaceEdgeLineInfo> CollectFaceLineEdgesForPairing(
            Face face,
            double[]? bendAxis,
            double[]? bendCenter,
            bool interNode)
        {
            var raw = CollectFaceLineEdgesForStepDebug(face, bendAxis)
                .Where(l => IsBendDimEdgeLenKeptForPairing(l.LenM))
                .ToList();

            double[]? center = bendCenter;
            if (center == null && bendAxis != null)
                TryGetBendAxisCenterForFace(face, bendAxis, out center);

            int maxPer = interNode
                ? BendDimMaxPairingEdgesPerOrientationInterNode
                : BendDimMaxPairingEdgesPerOrientationNodeInternal;
            var pruned = PruneFaceLineEdgesForPairing(raw, bendAxis, center, maxPer);
            if (raw.Count > pruned.Count)
            {
                BendDimLogVerbose(
                    $"  [线—线棱裁剪] 面 {GetFaceAreaMm2(face):F2} mm² · {raw.Count}→{pruned.Count} 条" +
                    $"（≥{BendDimPairingMinEdgeLenM * 1000:F0} mm或≈板厚 · 最长轮廓优先 · 每向≤{maxPer}）");
            }

            return pruned;
        }

        /// <summary>节点内一级—二级：⊥↔⊥ 大跨距台阶（BREP 面距 Pick，非固定 mm 上限）。</summary>
        static bool IsNodeInternalSpanStepLineSeparationM(double sepM) =>
            sepM >= InterNodeSpanPreferMinM;

        /// <summary>台阶带线—线：短棱+长棱长度比悬殊且短棱为板厚量级，工程图沿长棱会误量。</summary>
        static bool IsStepBandMismatchedEdgeLinePair(
            FaceEdgeLineInfo la,
            FaceEdgeLineInfo lb,
            double sepM)
        {
            if (!IsStepBandDistanceM(sepM))
                return false;
            double minLen = Math.Min(la.LenM, lb.LenM);
            if (minLen < 1e-9)
                return false;
            double ratio = Math.Max(la.LenM, lb.LenM) / minLen;
            return ratio >= 4.0 && IsPlateThicknessScaleDistanceM(minLen);
        }

        static bool LineSeparationMatchesExpectedFaceDistM(double sepM, double expectedFaceDistM)
        {
            if (double.IsNaN(expectedFaceDistM) || expectedFaceDistM <= 1e-6)
                return true;
            return Math.Abs(sepM - expectedFaceDistM) <=
                   GetNodeInternalSpanStepLineMatchSlackM(expectedFaceDistM, expectedFaceDistM);
        }

        static double NodeInternalLinePairLengthBalanceScore(FaceEdgeLineInfo la, FaceEdgeLineInfo lb)
        {
            double minLen = Math.Min(la.LenM, lb.LenM);
            return minLen < 1e-9 ? double.MaxValue : Math.Max(la.LenM, lb.LenM) / minLen;
        }

        static int CrossFaceParallelLinePairTier(FaceEdgeLineInfo la, FaceEdgeLineInfo lb)
        {
            if (la.ParallelToBendAxis && lb.ParallelToBendAxis)
                return 0;
            if (!la.ParallelToBendAxis && !lb.ParallelToBendAxis)
                return 1;
            return 2;
        }

        /// <summary>线距分档：同档视为同样近。</summary>
        static double LinePairSepNearBucket(double sepM) =>
            Math.Round(sepM / BendDimLinePairSameNearTolM);

        /// <summary>同样近时优先更长棱（先抬短边，再抬总长）。</summary>
        static double LinePairLengthPreferScore(FaceEdgeLineInfo la, FaceEdgeLineInfo lb) =>
            Math.Min(la.LenM, lb.LenM) * 1000.0 + (la.LenM + lb.LenM);

        /// <summary>线—线池排序：tier / 期望偏差 → 同近档 → 更长棱 → 精细线距。</summary>
        static List<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)> SortCrossFaceLinePairsNearThenLong(
            IEnumerable<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)> pairs,
            double expectedFaceDistM = double.NaN)
        {
            bool byExpected = !double.IsNaN(expectedFaceDistM) && expectedFaceDistM > 1e-6;
            if (byExpected)
            {
                return pairs
                    .OrderBy(p => LinePairSepNearBucket(Math.Abs(p.sep - expectedFaceDistM)))
                    .ThenBy(p => p.tier)
                    .ThenByDescending(p => LinePairLengthPreferScore(p.la, p.lb))
                    .ThenBy(p => Math.Abs(p.sep - expectedFaceDistM))
                    .ToList();
            }

            return pairs
                .OrderBy(p => p.tier)
                .ThenBy(p => LinePairSepNearBucket(p.sep))
                .ThenByDescending(p => LinePairLengthPreferScore(p.la, p.lb))
                .ThenBy(p => p.sep)
                .ToList();
        }

        /// <summary>节点内线—线：优先 ⊥↔⊥；无则回退同折弯 ∥↔∥（同近取长，不用 mm 腿长上限剔除）。</summary>
        static List<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)> SortNodeInternalLineLinePairs(
            List<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)> pairs)
        {
            var perp = pairs.Where(p => p.tier == 1).ToList();
            if (perp.Count > 0)
            {
                if (perp.Any(p => IsStepBandDistanceM(p.sep)))
                {
                    return perp
                        .OrderBy(p => NodeInternalLinePairLengthBalanceScore(p.la, p.lb))
                        .ThenBy(p => LinePairSepNearBucket(p.sep))
                        .ThenByDescending(p => LinePairLengthPreferScore(p.la, p.lb))
                        .ThenBy(p => p.sep)
                        .ToList();
                }

                return SortCrossFaceLinePairsNearThenLong(perp);
            }

            return SortCrossFaceLinePairsNearThenLong(pairs.Where(p => p.tier == 0));
        }

        static void LogStepBandFaceEdgeLinesTable(
            Face faceA,
            Face faceB,
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            FaceEdgeLineInfo? pickA = null,
            FaceEdgeLineInfo? pickB = null,
            double pickLineSepM = 0)
        {
            if (!BendDimVerboseLog)
            {
                return;
            }

            int aPar = linesA.Count(l => l.ParallelToBendAxis);
            int bPar = linesB.Count(l => l.ParallelToBendAxis);
            Console.WriteLine(
                "[benddim 台阶棱线] 折弯图见 " +
                Path.Combine(GetBendDimSourceDirectory(), "bend_graph.svg") + " · " +
                $"外一级 {FormatOuterFirstFaceAreaMm2(faceA)} mm² ↔ 二级 {FormatOuterFirstFaceAreaMm2(faceB)} mm² · " +
                $"A面{linesA.Count}条（∥折弯轴{aPar} ⊥{linesA.Count - aPar}） " +
                $"B面{linesB.Count}条（∥折弯轴{bPar} ⊥{linesB.Count - bPar}）· 仅线—线");
            void LogOne(string tag, IReadOnlyList<FaceEdgeLineInfo> lines)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    var L = lines[i];
                    string bandTag = L.ParallelToBendAxis ? "∥折弯轴" : "⊥折弯轴";
                    string pickMark = (pickA.HasValue && ReferenceEquals(L.Edge, pickA.Value.Edge)) ||
                                      (pickB.HasValue && ReferenceEquals(L.Edge, pickB.Value.Edge))
                        ? " ★选用"
                        : "";
                    Console.WriteLine(
                        $"  [{tag}#{i}] L={L.LenM * 1000:F1}mm {bandTag}{pickMark} · " +
                        $"端点({L.P0[0] * 1000:F1},{L.P0[1] * 1000:F1},{L.P0[2] * 1000:F1})→" +
                        $"({L.P1[0] * 1000:F1},{L.P1[1] * 1000:F1},{L.P1[2] * 1000:F1})");
                }
            }

            LogOne("A", linesA);
            LogOne("B", linesB);
            if (pickA.HasValue && pickB.HasValue)
            {
                Console.WriteLine(
                    $"  [线—线选用] A L={pickA.Value.LenM * 1000:F1}mm ↔ B L={pickB.Value.LenM * 1000:F1}mm · " +
                    $"两线3D线距≈{pickLineSepM * 1000:F1}mm");
            }
        }

        static bool CrossFaceLineDirectionsParallelForPair(
            FaceEdgeLineInfo la,
            FaceEdgeLineInfo lb,
            bool nodeInternalSameBend)
        {
            // 同折弯节点：两棱均 ∥ 折弯轴 → 方向平行（拓扑），勿因两面法向不同误判
            if (nodeInternalSameBend && la.ParallelToBendAxis && lb.ParallelToBendAxis)
                return true;
            // 传播台阶面 ⊥ 棱为板厚量级时，可与外一级 ⊥ 台阶棱配对（方向容差放宽）
            if (nodeInternalSameBend && !la.ParallelToBendAxis && !lb.ParallelToBendAxis &&
                (IsPlateThicknessScaleDistanceM(la.LenM) || IsPlateThicknessScaleDistanceM(lb.LenM)))
                return true;

            double acute = AcuteAngleBetweenLineDirectionsDegrees(la.P0, la.P1, lb.P0, lb.P1);
            return double.IsNaN(acute) || acute <= 8.0 || Math.Abs(acute - 180.0) <= 8.0;
        }

        static List<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)> EnumerateCrossFaceParallelLinePairs(
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            bool nodeInternalSameBend = false,
            double expectedFaceDistM = double.NaN)
        {
            var pool = new List<(FaceEdgeLineInfo la, FaceEdgeLineInfo lb, double sep, int tier)>();
            if (linesA.Count == 0 || linesB.Count == 0)
                return pool;

            bool filterByExpected = nodeInternalSameBend &&
                                    !double.IsNaN(expectedFaceDistM) && expectedFaceDistM > 1e-6;

            foreach (var la in linesA)
            {
                foreach (var lb in linesB)
                {
                    if (!CrossFaceLineDirectionsParallelForPair(la, lb, nodeInternalSameBend))
                        continue;

                    double sep = MinVertexSeparationBetweenEdgesM(la.Edge, lb.Edge, out _, out _);
                    if (sep <= 1e-9)
                        sep = Distance3D(la.Midpoint, lb.Midpoint);
                    if (sep < _crossBendStepMinDistM)
                        continue;
                    if (filterByExpected && !LineSeparationMatchesExpectedFaceDistM(sep, expectedFaceDistM))
                        continue;

                    int tier = CrossFaceParallelLinePairTier(la, lb);
                    pool.Add((la, lb, sep, tier));
                }
            }

            if (filterByExpected)
                return SortCrossFaceLinePairsNearThenLong(pool, expectedFaceDistM);

            return SortCrossFaceLinePairsNearThenLong(pool);
        }

        static void LogCrossFaceParallelLinePairDiagnostics(
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            double expectedFaceDistM = double.NaN)
        {
            var rejected = new List<string>();
            bool filterByExpected = !double.IsNaN(expectedFaceDistM) && expectedFaceDistM > 1e-6;
            foreach (var la in linesA)
            {
                foreach (var lb in linesB)
                {
                    double acute = AcuteAngleBetweenLineDirectionsDegrees(la.P0, la.P1, lb.P0, lb.P1);
                    if (!double.IsNaN(acute) && acute > 8.0 && Math.Abs(acute - 180.0) > 8.0)
                        continue;

                    double sep = MinVertexSeparationBetweenEdgesM(la.Edge, lb.Edge, out _, out _);
                    if (sep <= 1e-9)
                        sep = Distance3D(la.Midpoint, lb.Midpoint);
                    string tagA = la.ParallelToBendAxis ? "∥" : "⊥";
                    string tagB = lb.ParallelToBendAxis ? "∥" : "⊥";
                    if (sep < _crossBendStepMinDistM)
                        rejected.Add($"{tagA}↔{tagB} {sep * 1000:F1}mm<下限");
                    else if (filterByExpected && !LineSeparationMatchesExpectedFaceDistM(sep, expectedFaceDistM))
                    {
                        double slack = GetNodeInternalSpanStepLineMatchSlackM(expectedFaceDistM, expectedFaceDistM);
                        rejected.Add(
                            $"{tagA}↔{tagB} {sep * 1000:F1}mm≠期望{expectedFaceDistM * 1000:F1}mm(±{slack * 1000:F1})");
                    }
                }
            }

            if (rejected.Count > 0)
            {
                Console.WriteLine(
                    $"  [线—线诊断] 无可用平行棱对；排除 {rejected.Count} 组：" +
                    string.Join(" · ", rejected.Take(8)) +
                    (rejected.Count > 8 ? " …" : ""));
            }
            else
                Console.WriteLine("  [线—线诊断] 两面无方向平行的棱对");
        }

        /// <summary>两面各选一棱：方向平行，线距为 MinVertexSeparation（SW 线—线实测方向），不算法向面距。</summary>
        static bool TryPickCrossFaceParallelLinePair(
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            out FaceEdgeLineInfo pickA,
            out FaceEdgeLineInfo pickB,
            out double lineSepM)
        {
            pickA = default;
            pickB = default;
            lineSepM = 0;
            var pool = EnumerateCrossFaceParallelLinePairs(linesA, linesB);
            if (pool.Count == 0)
                return false;

            var best = pool[0];
            pickA = best.la;
            pickB = best.lb;
            lineSepM = best.sep;
            return true;
        }

        static bool TryGetBestParallelEdgePairBetweenFaces(
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            out FaceEdgeLineInfo pickA,
            out FaceEdgeLineInfo pickB,
            out double midSepM)
        {
            _ = faceA;
            _ = faceB;
            _ = bendAxis;
            return TryPickCrossFaceParallelLinePair(linesA, linesB, out pickA, out pickB, out midSepM);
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

            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;

            if (!TryOrientPlaneNormalTowardFace(faceA, faceB, out var normal))
                return false;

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

        /// <summary>平行面单位法向同向（dot&gt;0）：间距多为板厚/贴弧碎差，非相向台阶，一级—二级不标。</summary>
        static bool AreParallelPlaneNormalsSameDirection(Face planeA, Face planeB)
        {
            if (!ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg))
                return false;
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az) ||
                !TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz))
                return false;
            double dot = ax * bx + ay * by + az * bz;
            return dot > 0.05;
        }
        static bool TryGetEdgeProjectionLengths(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double lenModelM,
            out double lenSheet2dM)
        {
            lenModelM = lenSheet2dM = 0;
            if (!TryGetEdgeSpanEndpointsModel(edge, out var p0, out var p1, out lenModelM))
                return false;
            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;
            lenSheet2dM = Distance2D(x0, y0, x1, y1);
            return true;
        }

        /// <summary>
        /// 棱端点经 ModelToView 后，方向在视图 XY 内有分量（非 ∥视图法向 Z）→ 投影为线段而非点。
        /// 圆棱用弧上参数中点作 SelectByRay 锚；跨度仍看端点投影。
        /// </summary>
        static bool IsEdgeLineVisibleInDrawingView(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double docMidX,
            out double docMidY,
            out double sheetSpan2dM,
            out double[] modelMid)
        {
            docMidX = docMidY = sheetSpan2dM = 0;
            modelMid = Array.Empty<double>();
            if (!TryGetEdgeSpanEndpointsModel(edge, out var p0, out var p1, out var lenModelM))
                return false;
            if (lenModelM < 1e-9)
                return false;
            if (!TryModelPointToDrawingDocSpace(swApp, view, p0, out var x0, out var y0, out var z0) ||
                !TryModelPointToDrawingDocSpace(swApp, view, p1, out var x1, out var y1, out var z1))
                return false;

            double dx = x1 - x0;
            double dy = y1 - y0;
            double dz = z1 - z0;
            double lenXY = Math.Sqrt(dx * dx + dy * dy);
            double lenView = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (lenView < 1e-9)
                return false;

            double xyFrac = lenXY / lenView;
            if (lenXY < EdgeViewProjectionMinSheetLenM &&
                xyFrac < EdgeViewProjectionMinXYFraction)
                return false;

            sheetSpan2dM = lenXY;
            if (!TryGetEdgeMidpointModel(edge, out var mid) || mid == null)
            {
                docMidX = (x0 + x1) * 0.5;
                docMidY = (y0 + y1) * 0.5;
                modelMid = new[]
                {
                    (p0[0] + p1[0]) * 0.5,
                    (p0[1] + p1[1]) * 0.5,
                    (p0[2] + p1[2]) * 0.5
                };
                return true;
            }

            modelMid = mid;
            if (TryModelPointToDrawingDocSpace(swApp, view, mid, out var mx, out var my, out _))
            {
                docMidX = mx;
                docMidY = my;
            }
            else
            {
                docMidX = (x0 + x1) * 0.5;
                docMidY = (y0 + y1) * 0.5;
            }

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
            if (!TryGetEdgeSpanEndpointsModel(edge, out var p0, out var p1, out _))
                return false;

            if (!TryGetEdgeMidpointModel(edge, out var mid) || mid == null)
            {
                mid = new[]
                {
                    (p0[0] + p1[0]) * 0.5,
                    (p0[1] + p1[1]) * 0.5,
                    (p0[2] + p1[2]) * 0.5
                };
            }

            if (!TryModelPointToSheetXY(swApp, view, mid, out sheetX, out sheetY))
            {
                if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                    !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                    return false;
                sheetX = (x0 + x1) * 0.5;
                sheetY = (y0 + y1) * 0.5;
            }

            modelAnchor = mid;

            var curve = (Curve)edge.GetCurve();
            bool isArc = curve != null && curve.IsCircle();
            if (IsEdgeEdgeOnInDrawingView(swApp, view, edge))
            {
                if (TryModelPointToSheetXY(swApp, view, p0, out var sx0, out var sy0) &&
                    TryModelPointToSheetXY(swApp, view, p1, out var sx1, out var sy1))
                {
                    double sheetSpanMm = Distance2D(sx0, sy0, sx1, sy1) * 1000.0;
                    anchorSource = isArc
                        ? $"边弧·弧中点(端点投影Δ{sheetSpanMm:F2}mm)"
                        : $"边线棱·端点投影中点(图纸Δ{sheetSpanMm:F2}mm)";
                }
                else
                    anchorSource = isArc ? "边弧·弧中点" : "边线棱·端点投影中点";
                return true;
            }

            anchorSource = isArc ? "边弧·弧中点" : "3D棱中点";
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