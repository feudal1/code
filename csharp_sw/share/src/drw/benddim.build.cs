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
        static bool FeatureDefinesOneBendData(Feature feat)
        {
            try
            {
                return feat.GetDefinition() is OneBendFeatureData;
            }
            catch
            {
                return false;
            }
        }

        static bool IsLinearSheetMetalBendSubFeature(Feature subFeat) =>
            string.Equals(subFeat.GetTypeName(), "OneBend", StringComparison.Ordinal)
            || string.Equals(subFeat.GetTypeName2() ?? "", "OneBend", StringComparison.Ordinal)
            || FeatureDefinesOneBendData(subFeat);

        static bool TryReadOneBendAngleDegrees(Feature bendFeat, out double bendAngleDeg)
        {
            bendAngleDeg = double.NaN;
            try
            {
                if (bendFeat.GetDefinition() is OneBendFeatureData ob)
                {
                    bendAngleDeg = ob.BendAngle * 180.0 / Math.PI;
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        /// <summary>
        /// Feature.GetFaces() 可能为 null；COM 在仅一面时有时返回单个 <see cref="Face"/> 而非 object[]。
        /// </summary>
        static IEnumerable<Face> EnumerateFeatureFaces(Feature feat)
        {
            if (feat == null) yield break;
            object raw;
            try
            {
                raw = feat.GetFaces();
            }
            catch
            {
                yield break;
            }

            if (raw == null) yield break;
            if (raw is object[] arr)
            {
                foreach (var o in arr)
                {
                    if (o is Face f) yield return f;
                }

                yield break;
            }

            if (raw is Face one) yield return one;
        }

        /// <summary>折弯角是否视为约 90°（±<see cref="BendAngleNear90DegTolDeg"/>°）。</summary>
        static bool BendNodeIsAbout90Degrees(BendNode node)
        {
            if (double.IsNaN(node.BendAngleDeg)) return false;
            return Math.Abs(node.BendAngleDeg - 90.0) <= BendAngleNear90DegTolDeg;
        }

        /// <summary>是否允许内弧中心草图点类标注（非 90° 才允许）。</summary>
        static bool BendNodeAllowsInnerArcCenterSketchDimensions(BendNode node)
            => !BendNodeIsAbout90Degrees(node);

        static void LogBendAngleDimensionPolicy(Feature bendFeat, BendNode node)
        {
            double angDeg = node.BendAngleDeg;
            if (double.IsNaN(angDeg)) return;

            if (Math.Abs(angDeg - 90.0) <= BendAngleNear90DegTolDeg)
            {
                Console.WriteLine(
                    $"折弯「{bendFeat.Name}」角度≈90°（{angDeg:F1}°，容差±{BendAngleNear90DegTolDeg:F0}°）：本折弯二级面不标；外圆柱一级面—另一侧三级台阶面边—边（台阶面距约 5～100 mm）；节点间外圆柱非连接一级面边—边；不使用内弧中心标注");
                return;
            }

            Console.WriteLine(
                $"折弯「{bendFeat.Name}」非约90°（{angDeg:F1}°）：节点内相交一级面间标角度；一级—二级仅内弧草图点—二级面；节点间双侧非约90°草图双点；与约90°邻接时草图点—邻折弯非共边一级面");
        }

        static BendNode? BuildBendNode(Feature bendFeat)
        {
            var node = new BendNode { BendFeature = bendFeat };

            if (TryReadOneBendAngleDegrees(bendFeat, out var angDeg))
                node.BendAngleDeg = angDeg;

            // 1. 找最大圆柱面（节点主圆柱）
            Face cylFace = null;
            double[] axis = null;
            double[] center = null;
            double maxArea = 0;

            foreach (Face f in EnumerateFeatureFaces(bendFeat))
            {
                if (!TryGetCylinderData(f, out var ctr, out var ax, out _)) continue;

                double area = f.GetArea();
                if (area > maxArea)
                {
                    maxArea = area;
                    axis = ax;
                    center = ctr;
                    cylFace = f;
                }
            }
            if (cylFace == null) return null;
            Console.WriteLine("最大圆柱面面积: " + maxArea * 1000000 + " mm^2");
            node.MainCylinderFace = cylFace;
            node.Axis = axis;
            node.Center = center;

            if (!double.IsNaN(node.BendAngleDeg))
                LogBendAngleDimensionPolicy(bendFeat, node);

            // 1.1 当前折弯通常有一对内/外圆柱面：半径小的是内圆柱，半径大的是外圆柱
            Face bendInnerCylinderFace = null;
            Face bendOuterCylinderFace = null;
            double minRadius = double.MaxValue;
            double maxRadius = double.MinValue;
            foreach (Face f in EnumerateFeatureFaces(bendFeat))
            {
                if (!TryGetCylinderData(f, out _, out var cylAxis, out var radius)) continue;
                if (!IsParallel(cylAxis, axis)) continue;

                if (radius < minRadius)
                {
                    minRadius = radius;
                    bendInnerCylinderFace = f;
                }

                if (radius > maxRadius)
                {
                    maxRadius = radius;
                    bendOuterCylinderFace = f;
                }
            }
            if (bendInnerCylinderFace != null && bendOuterCylinderFace != null && bendInnerCylinderFace != bendOuterCylinderFace)
                Console.WriteLine($"识别到折弯内外圆柱面：R内={minRadius * 1000:F2} mm, R外={maxRadius * 1000:F2} mm");
            node.InnerCylinderFace = bendInnerCylinderFace;
            node.OuterCylinderFace = bendOuterCylinderFace;

            // 2/3. 从外圆柱和内圆柱都收集一级面（每个节点应包含两侧共4个一级面）
            var firstLevelFaces = new List<Face>();
            int parallelEdgeCount = 0;
            var outerFirstLevelFaces = new List<Face>();
            var innerSourcedFirstLevelFaces = new List<Face>();
            if (bendOuterCylinderFace != null)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(bendOuterCylinderFace, axis, firstLevelFaces, outerFirstLevelFaces);
            if (bendInnerCylinderFace != null && bendInnerCylinderFace != bendOuterCylinderFace)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(
                    bendInnerCylinderFace, axis, firstLevelFaces, innerSourcedFirstLevelFaces);

            var innerArcFirstLevelFaces = BuildInnerArcFirstLevelFaceList(
                firstLevelFaces, outerFirstLevelFaces, innerSourcedFirstLevelFaces);

            Console.WriteLine("找到 " + parallelEdgeCount + " 条与轴线平行的边");
            if (firstLevelFaces.Count == 0) return null;
            Console.WriteLine("找到 " + firstLevelFaces.Count + " 个下一级面");
            Console.WriteLine("其中外圆柱来源一级面: " + outerFirstLevelFaces.Count + " 个");
            var innerArcAreaMm2 = innerArcFirstLevelFaces.Count > 0
                ? string.Join(", ", innerArcFirstLevelFaces.Select(f => $"{f.GetArea() * 1000000:F2}"))
                : "(无)";
            Console.WriteLine(
                $"其中内圆柱扫出一级面: {innerSourcedFirstLevelFaces.Count} 个，内弧一级面(剔除外一级): {innerArcFirstLevelFaces.Count} 个（面积 mm²: {innerArcAreaMm2}）");
            node.FirstLevelFaces = firstLevelFaces;
            node.OuterFirstLevelFaces = outerFirstLevelFaces;
            node.InnerFirstLevelFaces = innerArcFirstLevelFaces;

            // 4. 二级面：外圆柱一级面上与折弯轴平行的直线棱 → 邻面；遇圆柱/圆弧面则沿同向棱继续传递到下一平面（三级面当作二级面）
            var secondLevelPairs = new List<(Face sourceFirstFace, Face secondFace, Face? bridgeArcFace)>();
            int secondLevelParallelEdgeCount = 0;
            int secondLevelPropagatedThroughCylinder = 0;

            void TryAddSecondLevelPair(Face sourceFirstFace, Face adjacentFace)
            {
                if (!TryResolvePlaneSecondaryFaceThroughCylinder(
                        sourceFirstFace, adjacentFace, axis, out var resolved, out var bridgeArc) ||
                    resolved == null)
                    return;

                if (secondLevelPairs.Any(x =>
                        IsSameFace(x.secondFace, resolved) ||
                        FacesAreGeometricallySamePlane(x.secondFace, resolved)))
                    return;

                if (bridgeArc != null)
                    secondLevelPropagatedThroughCylinder++;

                if (!secondLevelPairs.Any(x =>
                        x.sourceFirstFace == sourceFirstFace &&
                        (IsSameFace(x.secondFace, resolved) ||
                         FacesAreGeometricallySamePlane(x.secondFace, resolved))))
                    secondLevelPairs.Add((sourceFirstFace, resolved, bridgeArc));
            }

            foreach (var face in outerFirstLevelFaces)
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine()) continue;

                    var lineParams = (double[])c.LineParams;
                    var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                    if (!IsParallel(edgeDir, axis))
                        continue;

                    secondLevelParallelEdgeCount++;
                    foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                        TryAddSecondLevelPair(face, f);
                }
            }

            if (secondLevelParallelEdgeCount > 0)
                Console.WriteLine("外圆柱一级面上找到 " + secondLevelParallelEdgeCount + " 条与轴线平行的边（用于引出二级面）");
            if (secondLevelPropagatedThroughCylinder > 0)
                Console.WriteLine("其中经圆柱/圆弧面传递到下一平面（三级作二级）: " + secondLevelPropagatedThroughCylinder + " 次");
            if (secondLevelPairs.Count == 0)
            {
                Console.WriteLine("未找到可用二级面：保留折弯节点，仅参与跨节点处理");
            }
            else
                Console.WriteLine("找到 " + secondLevelPairs.Count + " 个二级面（仅外圆柱一级面引出，面去重）");

            // 5. 二级面列表：同一平面只保留一条（面配对去重，不区分来源一级面重复）
            var secondaryFaces = new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            foreach (var pair in secondLevelPairs)
            {
                var sourceFirstFace = pair.sourceFirstFace;
                var face = pair.secondFace;
                if (secondaryFaces.Any(x =>
                        IsSameFace(x.face, face) || FacesAreGeometricallySamePlane(x.face, face)))
                    continue;
                secondaryFaces.Add((face, "二级面", sourceFirstFace, pair.bridgeArcFace));
            }
            node.SecondaryFaces = secondaryFaces;

            return node;
        }

        static string FormatBendNodeContext(BendNode node, int nodeIndex)
        {
            var name = node.BendFeature?.Name;
            return string.IsNullOrEmpty(name) ? $"#{nodeIndex}" : $"#{nodeIndex} {name}";
        }

        static string FormatGraphEdgeContext(List<BendNode> nodes, BendEdge edge)
        {
            string nameA = nodes[edge.NodeA].BendFeature?.Name ?? "?";
            string nameB = nodes[edge.NodeB].BendFeature?.Name ?? "?";
            return $"#{edge.NodeA}:{nameA} ↔ #{edge.NodeB}:{nameB}";
        }

        static string FormatOuterFirstFaceAreaMm2(Face face) =>
            face == null ? "?" : $"{face.GetArea() * 1000000:F2}";

        static double GetFaceAreaMm2(Face face) => face == null ? 0 : face.GetArea() * 1000000;

        /// <summary>小折弯角（如 10°）在工程图上标内弧一级面间角度时用补角（如 170°）。</summary>
        static double ResolveInnerInnerDisplayAngleDeg(double bendAngleDeg)
        {
            if (double.IsNaN(bendAngleDeg) || bendAngleDeg <= 0)
                return bendAngleDeg;
            return bendAngleDeg < 90.0 ? 180.0 - bendAngleDeg : bendAngleDeg;
        }

        static bool IsPlateThicknessScaleDistanceM(double dM) =>
            dM >= _crossBendTargetThicknessM * 0.45 && dM <= _crossBendTargetThicknessM * 2.5;

        static bool IsTypicalCrossArcStepSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= CrossArcTypicalStepSecondaryAreaLoMm2 && a <= CrossArcTypicalStepSecondaryAreaHiMm2;
        }

        static bool IsPreferredInnerArcToSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= InnerArcToSecondaryPreferredAreaLoMm2 && a <= InnerArcToSecondaryPreferredAreaHiMm2;
        }

        static int CompareSecondaryFaceForInnerArcPoint(
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) a,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) b)
        {
            bool aPref = IsPreferredInnerArcToSecondaryArea(a.face);
            bool bPref = IsPreferredInnerArcToSecondaryArea(b.face);
            if (aPref != bPref)
                return bPref.CompareTo(aPref);
            bool aTyp = IsTypicalCrossArcStepSecondaryArea(a.face);
            bool bTyp = IsTypicalCrossArcStepSecondaryArea(b.face);
            if (aTyp != bTyp)
                return bTyp.CompareTo(aTyp);
            return GetFaceAreaMm2(b.face).CompareTo(GetFaceAreaMm2(a.face));
        }

        static HashSet<Face> GetOrCreateInterNodeUsedFacesForNode(
            Dictionary<int, HashSet<Face>> byNode,
            int nodeIndex)
        {
            if (!byNode.TryGetValue(nodeIndex, out var set))
            {
                set = new HashSet<Face>(new ReferenceEqualityComparer<Face>());
                byNode[nodeIndex] = set;
            }

            return set;
        }

        static void RecordInterNodeOuterFirstFaceUsed(
            Dictionary<int, HashSet<Face>> byNode,
            List<BendDimInterNodeFaceReservation> reservations,
            List<BendNode> nodes,
            int nodeIndex,
            Face face,
            int partnerNodeIndex,
            BendEdge edge,
            double distM)
        {
            if (face == null) return;
            GetOrCreateInterNodeUsedFacesForNode(byNode, nodeIndex).Add(face);
            string edgeCtx = FormatGraphEdgeContext(nodes, edge);
            double areaMm2 = face.GetArea() * 1000000;
            reservations.Add(new BendDimInterNodeFaceReservation
            {
                NodeIndex = nodeIndex,
                Face = face,
                PartnerNodeIndex = partnerNodeIndex,
                EdgeCtx = edgeCtx,
                DistM = distM,
                AreaMm2 = areaMm2
            });
            Console.WriteLine(
                $"[benddim 节点间占用] {FormatBendNodeContext(nodes[nodeIndex], nodeIndex)} · 外一级面 {areaMm2:F2} mm² · 节点间 {edgeCtx} · 面距 {distM * 1000:F2} mm · 对面 {FormatBendNodeContext(nodes[partnerNodeIndex], partnerNodeIndex)}");
        }

        static bool IsOuterFirstFaceUsedInInterNodeOnBend(
            Dictionary<int, HashSet<Face>> byNode,
            int nodeIndex,
            Face face) =>
            byNode.TryGetValue(nodeIndex, out var set) && set.Contains(face);

        static string? DescribeInterNodeReservationOnBend(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face)
        {
            foreach (var r in reservations)
            {
                if (r.NodeIndex != nodeIndex || !IsSameFace(r.Face, face))
                    continue;
                return $"节点间 {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，占用面 {r.AreaMm2:F2} mm²，对面 #{r.PartnerNodeIndex}";
            }

            return null;
        }

        static void PrintInterNodeOuterFirstReservationsSummary(
            List<BendDimInterNodeFaceReservation> reservations,
            List<BendNode> nodes)
        {
            if (reservations.Count == 0)
            {
                Console.WriteLine("[benddim 节点间占用] 本命令无节点间外一级面占用记录");
                return;
            }

            Console.WriteLine($"[benddim 节点间占用] 汇总（共 {reservations.Count} 条，按折弯节点分组；仅阻塞本节点内跨折弯一级—二级）：");
            foreach (var g in reservations.GroupBy(r => r.NodeIndex).OrderBy(x => x.Key))
            {
                var node = nodes[g.Key];
                Console.WriteLine($"  {FormatBendNodeContext(node, g.Key)}：");
                foreach (var r in g)
                    Console.WriteLine(
                        $"    外一级 {r.AreaMm2:F2} mm² ← {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，对面 #{r.PartnerNodeIndex} {nodes[r.PartnerNodeIndex].BendFeature?.Name ?? "?"}");
            }
        }

        /// <summary>
        /// 两平面法向量夹角换算为「平面间锐角」0~90°（与工程图常见二面角一致）。
        /// </summary>
    }
}
