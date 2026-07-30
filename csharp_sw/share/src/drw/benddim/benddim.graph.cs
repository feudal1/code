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
        static List<BendEdge> BuildBendEdges(List<BendNode> nodes)
        {
            var edges = new List<BendEdge>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var axisI = nodes[i].Axis;
                if (axisI == null) continue;

                for (int j = i + 1; j < nodes.Count; j++)
                {
                    var axisJ = nodes[j].Axis;
                    if (axisJ == null) continue;

                    // 除共享一级面外，两折弯的轴线（与一级面上折弯对应平行边同向）须互相平行
                    if (!IsParallel(axisI, axisJ)) continue;

                    Face? connectedA = null;
                    Face? connectedB = null;
                    foreach (var fa in nodes[i].FirstLevelFaces)
                    {
                        foreach (var fb in nodes[j].FirstLevelFaces)
                        {
                            if (!IsSameFace(fa, fb)) continue;
                            connectedA = fa;
                            connectedB = fb;
                            break;
                        }
                        if (connectedA != null) break;
                    }
                    if (connectedA == null || connectedB == null) continue;

                    edges.Add(new BendEdge
                    {
                        NodeA = i,
                        NodeB = j,
                        ConnectedFirstFaceA = connectedA,
                        ConnectedFirstFaceB = connectedB
                    });
                }
            }
            return edges;
        }

        static bool AreBendAxesCoaxial(BendNode? a, BendNode? b)
        {
            if (a == null || b == null)
                return false;
            if (a.Axis == null || b.Axis == null || a.Center == null || b.Center == null)
                return false;
            if (!IsParallel(a.Axis, b.Axis))
                return false;
            return PointToAxisDistance(a.Center, b.Center, b.Axis) <= CoaxialBendAxisMaxLineOffsetM &&
                   PointToAxisDistance(b.Center, a.Center, a.Axis) <= CoaxialBendAxisMaxLineOffsetM;
        }

        static void BuildCoaxialBendAxisGroupReps(List<BendNode> nodes)
        {
            _coaxialBendAxisGroupRepByNodeIndex = new Dictionary<int, int>();
            var reps = new List<int>();
            for (int i = 0; i < nodes.Count; i++)
            {
                int rep = -1;
                foreach (int r in reps)
                {
                    if (AreBendAxesCoaxial(nodes[i], nodes[r]))
                    {
                        rep = r;
                        break;
                    }
                }

                if (rep < 0)
                {
                    rep = i;
                    reps.Add(i);
                }

                _coaxialBendAxisGroupRepByNodeIndex[i] = rep;
            }
        }

        static int GetCoaxialBendAxisGroupRep(int nodeIndex)
        {
            if (nodeIndex < 0)
                return nodeIndex;
            if (_coaxialBendAxisGroupRepByNodeIndex != null &&
                _coaxialBendAxisGroupRepByNodeIndex.TryGetValue(nodeIndex, out var rep))
                return rep;
            return nodeIndex;
        }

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
        static bool BendNodeIsAbout90Degrees(BendNode node)
        {
            if (double.IsNaN(node.BendAngleDeg)) return false;
            return Math.Abs(node.BendAngleDeg - 90.0) <= BendAngleNear90DegTolDeg;
        }
        static bool BendNodeAllowsInnerArcCenterSketchDimensions(BendNode node)
            => !BendNodeIsAbout90Degrees(node);

        static void LogBendAngleDimensionPolicy(Feature bendFeat, BendNode node)
        {
            double angDeg = node.BendAngleDeg;
            if (double.IsNaN(angDeg)) return;

            if (Math.Abs(angDeg - 90.0) <= BendAngleNear90DegTolDeg)
            {
                BendDimLogVerbose(
                    $"折弯「{bendFeat.Name}」角度≈90°（{angDeg:F1}°，容差±{BendAngleNear90DegTolDeg:F0}°）：本折弯内弧二级面不标；外圆柱一级—另一侧二级面边—边（法向位置面距，优先图边共用外一级）；节点间外圆柱非连接一级面边—边；不使用内弧中心标注");
                return;
            }

            BendDimLogVerbose(
                $"折弯「{bendFeat.Name}」非约90°（{angDeg:F1}°）：节点内两内一级面间标角度；内弧草图点—二级面；内弧草图点—外三级面；节点间双侧非约90°草图双点；与约90°邻接时节点间内弧点—本折弯二级及邻接非共用外一级（各一项）");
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
            BendDimLogVerbose("最大圆柱面面积: " + maxArea * 1000000 + " mm^2");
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
                BendDimLogVerbose($"识别到折弯内外圆柱面：R内={minRadius * 1000:F2} mm, R外={maxRadius * 1000:F2} mm");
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

            BendDimLogVerbose("找到 " + parallelEdgeCount + " 条与轴线平行的边");
            if (firstLevelFaces.Count == 0) return null;
            BendDimLogVerbose("找到 " + firstLevelFaces.Count + " 个下一级面");
            BendDimLogVerbose("其中外圆柱来源一级面: " + outerFirstLevelFaces.Count + " 个");
            var innerArcAreaMm2 = innerArcFirstLevelFaces.Count > 0
                ? string.Join(", ", innerArcFirstLevelFaces.Select(f => $"{f.GetArea() * 1000000:F2}"))
                : "(无)";
            BendDimLogVerbose(
                $"其中内圆柱扫出一级面: {innerSourcedFirstLevelFaces.Count} 个，内弧一级面(剔除外一级): {innerArcFirstLevelFaces.Count} 个（面积 mm²: {innerArcAreaMm2}）");
            node.FirstLevelFaces = firstLevelFaces;
            node.OuterFirstLevelFaces = outerFirstLevelFaces;
            node.InnerFirstLevelFaces = innerArcFirstLevelFaces;

            LogFirstLevelFaceOuterLoopEdges(
                bendFeat, node, axis, firstLevelFaces, outerFirstLevelFaces, innerArcFirstLevelFaces);

            // 4. 二级面：外圆柱一级面上与折弯轴平行的直线棱 → 邻面（平面或圆柱，不传播）
            var secondLevelPairs = new List<(Face sourceFirstFace, Face secondFace, Face? bridgeArcFace)>();
            int secondLevelParallelEdgeCount = 0;

            void TryAddSecondLevelPair(Face sourceFirstFace, Face adjacentFace)
            {
                if (!TryResolveAdjacentSecondaryFace(sourceFirstFace, adjacentFace, out var resolved) ||
                    resolved == null)
                    return;

                if (secondLevelPairs.Any(x => AreSameSecondaryFace(x.secondFace, resolved)))
                    return;

                if (!secondLevelPairs.Any(x =>
                        x.sourceFirstFace == sourceFirstFace &&
                        AreSameSecondaryFace(x.secondFace, resolved)))
                    secondLevelPairs.Add((sourceFirstFace, resolved, null));
            }

            void ScanOuterFirstEdgesForSecondary(bool parallelToAxis, ref int edgeHitCount)
            {
                foreach (var face in outerFirstLevelFaces)
                {
                    foreach (Edge e in (object[])face.GetEdges())
                    {
                        if (e == null || !EdgeIsOnFaceOuterLoop(e, face))
                            continue;

                        var c = (Curve)e.GetCurve();
                        if (!c.IsLine())
                            continue;

                        var lineParams = (double[])c.LineParams;
                        var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                        bool isParallel = IsParallel(edgeDir, axis);
                        if (parallelToAxis ? !isParallel : isParallel)
                            continue;

                        edgeHitCount++;
                        foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                        {
                            if (f == null || f == face)
                                continue;
                            TryAddSecondLevelPair(face, f);
                        }
                    }
                }
            }

            ScanOuterFirstEdgesForSecondary(parallelToAxis: true, ref secondLevelParallelEdgeCount);

            if (secondLevelPairs.Count == 0)
            {
                int secondLevelPerpEdgeCount = 0;
                ScanOuterFirstEdgesForSecondary(parallelToAxis: false, ref secondLevelPerpEdgeCount);
                if (secondLevelPerpEdgeCount > 0)
                    BendDimLogVerbose(
                        "外圆柱一级外轮廓⊥折弯轴边 " + secondLevelPerpEdgeCount +
                        " 条（∥边未引出二级，回退⊥边扫描）");
            }

            if (secondLevelParallelEdgeCount > 0)
                BendDimLogVerbose("外圆柱一级面上找到 " + secondLevelParallelEdgeCount + " 条与轴线平行的边（用于引出二级面）");

            // 5. 外二级面列表：邻面去重，平面不得与外一级面共面
            var secondaryFaces = new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            foreach (var pair in secondLevelPairs)
            {
                var sourceFirstFace = pair.sourceFirstFace;
                var face = pair.secondFace;
                if (IsFaceBelowBendDimMinArea(face))
                {
                    BendDimLogVerbose(
                        $"[benddim 二级面剔除·构建] {bendFeat.Name} · 邻面 {GetFaceAreaMm2(face):F2} mm² · 面积<{GetBendDimMinFaceAreaMm2():F1}mm²");
                    continue;
                }
                if (!IsOuterSecondaryFace(node, face, sourceFirstFace))
                {
                    string why = IsSamePlaneAsAnyFirstLevel(node, face)
                        ? "与本节点一级共面"
                        : "非外二级邻面";
                    BendDimLogVerbose(
                        $"[benddim 二级面剔除·构建] {bendFeat.Name} · 邻面 {GetFaceAreaMm2(face):F2} mm² · {why} · " +
                        $"来源外一级 {GetFaceAreaMm2(sourceFirstFace):F2} mm²");
                    continue;
                }
                if (secondaryFaces.Any(x => AreSameSecondaryFace(x.face, face)))
                    continue;
                secondaryFaces.Add((face, SecondaryFaceLevelLabel(face), sourceFirstFace, null));
            }
            node.SecondaryFaces = secondaryFaces;

            if (secondLevelPairs.Count == 0)
            {
                BendDimLogVerbose("未找到可用二级面：保留折弯节点，仅参与跨节点处理");
            }
            else if (secondaryFaces.Count == 0)
            {
                BendDimLogVerbose(
                    $"外圆柱一级引出 {secondLevelPairs.Count} 个邻面，经剔除后无可用二级面");
            }
            else
            {
                var areas = string.Join(", ",
                    secondaryFaces.Select(x => $"{x.face.GetArea() * 1000000:F2}").Distinct());
                BendDimLogVerbose(
                    $"找到 {secondaryFaces.Count} 个外二级面（外圆柱一级引出，mm²: {areas}）");
            }

            return node;
        }

        static HashSet<int> CollectGraphComponentNodeIndices(
            int nodeIndex,
            List<BendEdge> graphEdges,
            int nodeCount)
        {
            var component = new HashSet<int> { nodeIndex };
            if (graphEdges == null || nodeCount <= 0)
                return component;

            var queue = new Queue<int>();
            queue.Enqueue(nodeIndex);
            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                foreach (var ge in graphEdges)
                {
                    if (ge.NodeA != u && ge.NodeB != u)
                        continue;
                    int v = ge.NodeA == u ? ge.NodeB : ge.NodeA;
                    if (v < 0 || v >= nodeCount || !component.Add(v))
                        continue;
                    queue.Enqueue(v);
                }
            }

            return component;
        }

        /// <summary>折弯图上一跳邻接节点（不含自身）。二级面邻接补全仅从此处借用，避免全连通分量把远端台阶面（如 573 mm² 端盖）灌入无关折弯。</summary>
        static HashSet<int> CollectDirectGraphNeighborNodeIndices(
            int nodeIndex,
            List<BendEdge> graphEdges,
            int nodeCount)
        {
            var neighbors = new HashSet<int>();
            if (graphEdges == null || nodeCount <= 0 || nodeIndex < 0)
                return neighbors;

            foreach (var ge in graphEdges)
            {
                if (ge.NodeA != nodeIndex && ge.NodeB != nodeIndex)
                    continue;
                int other = ge.NodeA == nodeIndex ? ge.NodeB : ge.NodeA;
                if (other >= 0 && other < nodeCount)
                    neighbors.Add(other);
            }

            return neighbors;
        }

        static bool IsBorrowableNeighborSecondaryFace(
            BendNode node,
            int nodeIndex,
            BendNode neighborNode,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) item,
            List<BendNode> allNodes,
            List<BendEdge> graphEdges)
        {
            if (item.face == null || item.sourceFirstFace == null || neighborNode == null)
                return false;
            if (!IsOuterSecondaryFace(neighborNode, item.face, item.sourceFirstFace))
                return false;
            if (!(neighborNode.FirstLevelFaces?.Any(f =>
                    f != null && IsSameFirstLevelFace(f, item.sourceFirstFace)) ?? false))
                return false;
            if (IsCrossArcPropagatedFirstLevelPlane(node, nodeIndex, item.face, allNodes, graphEdges))
                return false;
            return true;
        }

        static List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>
            GetSecondaryFacesForNodeDimension(
                BendNode node,
                int nodeIndex,
                List<BendEdge> graphEdges,
                List<BendNode> allNodes)
        {
            var local = node.SecondaryFaces ?? new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            if (local.Count > 0 || graphEdges == null || allNodes == null || nodeIndex < 0)
                return local;

            var neighbors = CollectDirectGraphNeighborNodeIndices(nodeIndex, graphEdges, allNodes.Count);
            var merged = new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            foreach (int idx in neighbors)
            {
                var neighborNode = allNodes[idx];
                foreach (var item in neighborNode.SecondaryFaces ?? local)
                {
                    if (item.face == null)
                        continue;
                    if (!IsBorrowableNeighborSecondaryFace(
                            node, nodeIndex, neighborNode, item, allNodes, graphEdges))
                        continue;
                    if (merged.Any(x =>
                            IsSameFace(x.face, item.face) ||
                            FacesAreGeometricallySamePlane(x.face, item.face)))
                        continue;
                    merged.Add(item);
                }
            }

            if (merged.Count > 0)
            {
                BendDimLogVerbose(
                    $"[benddim 二级面邻接补全] {FormatBendNodeContext(node, nodeIndex)}：本地无二级，" +
                    $"自图邻接节点({neighbors.Count}个)合并 {merged.Count} 个（mm²: {string.Join(", ", merged.Select(x => $"{GetFaceAreaMm2(x.face):F2}"))}）");
            }
            else
            {
                BendDimLogVerbose(
                    $"[benddim 二级面邻接补全] {FormatBendNodeContext(node, nodeIndex)}：本地无二级，" +
                    $"图邻接 {neighbors.Count} 个节点亦无可用二级面");
            }

            return merged.Count > 0 ? merged : local;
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

        static string FormatFaceAreaWithNormalAxisLabel(BendNode? node, Face? face)
        {
            if (face == null)
                return "?";
            double area = GetFaceAreaMm2(face);
            string detail = FormatFaceVisualDetailLabel(node, face);
            return detail.Length > 0 ? $"{area:F0}({detail})" : $"{area:F0}";
        }

        /// <summary>同节点内：外一级与二级面积摘要（仅调试/可视化索引）。</summary>
        static string GetNodeInternalFirstSecondaryAttemptKey(Face outerFirst, Face secFace)
        {
            double o = GetFaceAreaMm2(outerFirst);
            double s = GetFaceAreaMm2(secFace);
            return $"{o:F0}:{s:F0}";
        }

        static double GetBendDimMinFaceAreaMm2() => _bendDimMinFaceAreaMm2;

        static bool IsFaceBelowBendDimMinArea(Face? face) =>
            face != null && GetFaceAreaMm2(face) < GetBendDimMinFaceAreaMm2();
        static double ResolveInnerInnerDisplayAngleDeg(double bendAngleDeg)
        {
            if (double.IsNaN(bendAngleDeg) || bendAngleDeg <= 0)
                return bendAngleDeg;
            return bendAngleDeg < 90.0 ? 180.0 - bendAngleDeg : bendAngleDeg;
        }

        static bool IsPlateThicknessScaleDistanceM(double dM) =>
            dM >= _crossBendTargetThicknessM * 0.45 && dM <= _crossBendTargetThicknessM * 2.5;

        /// <summary>棱长≈当前钣金板厚（短于 8mm 下限的例外，保留台阶短棱）。</summary>
        static bool IsApproxPlateThicknessLengthM(double lenM)
        {
            double t = _crossBendTargetThicknessM;
            if (t <= 1e-9 || lenM <= 1e-9)
                return false;
            double slack = Math.Max(0.0002, t * 0.15);
            return Math.Abs(lenM - t) <= slack;
        }

        /// <summary>配对/轮廓候选棱长：≥8mm，或≈板厚。</summary>
        static bool IsBendDimEdgeLenKeptForPairing(double lenM) =>
            lenM >= BendDimPairingMinEdgeLenM || IsApproxPlateThicknessLengthM(lenM);

        /// <summary>内弧—二级斜棱开口：法向距须明显大于板厚/贴弧距离，且二级面不与内圆柱面相交。</summary>
        static bool IsViableInnerArcToSecondarySlantOpening(BendNode node, Face secFace, double arcPlaneDistM)
        {
            if (secFace == null || arcPlaneDistM < FaceDistStepPerpMinM)
                return false;
            if (IsPlateThicknessScaleDistanceM(arcPlaneDistM))
                return false;
            if (node.InnerCylinderFace != null && FacesIntersect(secFace, node.InnerCylinderFace))
                return false;
            return true;
        }

        static bool IsTypicalCrossArcStepSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= CrossArcTypicalStepSecondaryAreaLoMm2 && a <= CrossArcTypicalStepSecondaryAreaHiMm2;
        }

        static bool IsCompactEndCapSecondaryFace(Face? secFace) =>
            secFace != null && GetFaceAreaMm2(secFace) <= CrossArcCompactEndCapSecondaryAreaMaxMm2;

        static bool IsInnerArcTerminalSecondaryFace(
            Face? secFace,
            IEnumerable<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaries)
        {
            if (secFace == null)
                return false;
            if (!TryResolveInnerArcTerminalSecondaryFace(secondaries, out var terminal) || terminal == null)
                return false;
            return IsSameFace(secFace, terminal) || FacesAreGeometricallySamePlane(secFace, terminal);
        }

        /// <summary>同节点多个二级面时，取面积远小于最大者的末端面（大法兰 vs 传播末端小面）。</summary>
        static bool TryResolveInnerArcTerminalSecondaryFace(
            IEnumerable<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaries,
            out Face? terminalFace)
        {
            terminalFace = null;
            var planes = secondaries
                .Where(s => s.face != null && ((Surface)s.face.GetSurface()).IsPlane())
                .Select(s => s.face!)
                .ToList();
            if (planes.Count == 1)
            {
                terminalFace = planes[0];
                return true;
            }

            if (planes.Count < 2)
                return false;

            double minA = planes.Min(f => GetFaceAreaMm2(f));
            double maxA = planes.Max(f => GetFaceAreaMm2(f));
            if (maxA <= 1e-6 || minA >= maxA * InnerArcTerminalSecondaryMaxAreaRatio)
                return false;

            double areaTol = Math.Max(minA * 0.02, 0.01);
            terminalFace = planes.FirstOrDefault(f => Math.Abs(GetFaceAreaMm2(f) - minA) <= areaTol);
            return terminalFace != null;
        }

        static bool IsPreferredInnerArcToSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= InnerArcToSecondaryPreferredAreaLoMm2 && a <= InnerArcToSecondaryPreferredAreaHiMm2;
        }

        static int CompareSecondaryFaceForInnerArcPoint(
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) a,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) b,
            IEnumerable<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>? allSecondaries = null)
        {
            if (allSecondaries != null &&
                TryResolveInnerArcTerminalSecondaryFace(allSecondaries, out var terminal) &&
                terminal != null)
            {
                bool aTerm = IsSameFace(a.face, terminal) || FacesAreGeometricallySamePlane(a.face, terminal);
                bool bTerm = IsSameFace(b.face, terminal) || FacesAreGeometricallySamePlane(b.face, terminal);
                if (aTerm != bTerm)
                    return bTerm.CompareTo(aTerm);
            }
            else
            {
                bool aCap = IsCompactEndCapSecondaryFace(a.face);
                bool bCap = IsCompactEndCapSecondaryFace(b.face);
                if (aCap != bCap)
                    return bCap.CompareTo(aCap);
            }

            bool aPref = IsPreferredInnerArcToSecondaryArea(a.face);
            bool bPref = IsPreferredInnerArcToSecondaryArea(b.face);
            if (aPref != bPref)
                return bPref.CompareTo(aPref);
            bool aTyp = IsTypicalCrossArcStepSecondaryArea(a.face);
            bool bTyp = IsTypicalCrossArcStepSecondaryArea(b.face);
            if (aTyp != bTyp)
                return bTyp.CompareTo(aTyp);
            return GetFaceAreaMm2(a.face).CompareTo(GetFaceAreaMm2(b.face));
        }

        /// <summary>内弧—二级面：优先传播末端小面，其次台阶带法向距的二级面。</summary>
        static int CompareSecondaryFaceForInnerArcSlantOpening(
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) a,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) b,
            double[] arcModelM,
            IEnumerable<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>? allSecondaries = null)
        {
            bool aStep = TryPointToPlaneDistanceM(a.face, arcModelM, out var da) && IsStepBandDistanceM(da);
            bool bStep = TryPointToPlaneDistanceM(b.face, arcModelM, out var db) && IsStepBandDistanceM(db);
            if (aStep != bStep)
                return bStep.CompareTo(aStep);
            return CompareSecondaryFaceForInnerArcPoint(a, b, allSecondaries);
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
            string normalLabel = FormatFaceArcMidRelativeLabel(nodes[nodeIndex], face);
            if (string.IsNullOrEmpty(normalLabel))
                normalLabel = FormatFaceNormalAxisPositionLabel(face);
            reservations.Add(new BendDimInterNodeFaceReservation
            {
                NodeIndex = nodeIndex,
                Face = face,
                PartnerNodeIndex = partnerNodeIndex,
                EdgeCtx = edgeCtx,
                DistM = distM,
                AreaMm2 = areaMm2,
                NormalLabel = normalLabel
            });
            string normalPart = string.IsNullOrEmpty(normalLabel) ? "" : $" · 法向 {normalLabel}";
            BendDimLogVerbose(
                $"[benddim 节点间占用] {FormatBendNodeContext(nodes[nodeIndex], nodeIndex)} · 外一级面 {areaMm2:F2} mm²{normalPart} · 节点间 {edgeCtx} · 面距 {distM * 1000:F2} mm · 对面 {FormatBendNodeContext(nodes[partnerNodeIndex], partnerNodeIndex)}");
        }

        static bool IsOuterFirstFaceUsedInInterNodeOnBend(
            Dictionary<int, HashSet<Face>> byNode,
            int nodeIndex,
            Face face) =>
            byNode.TryGetValue(nodeIndex, out var set) && set.Contains(face);

        /// <summary>节点间：该折弯上的外一级面（Face 或同法向位置标签）已参与过节点间标注则不再复用。</summary>
        static bool IsOuterFirstFaceAlreadyUsedInInterNode(
            Dictionary<int, HashSet<Face>> byNode,
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face)
        {
            if (face == null)
                return false;
            if (IsOuterFirstFaceUsedInInterNodeOnBend(byNode, nodeIndex, face))
                return true;
            return IsOuterFirstFaceReservedInInterNode(nodeIndex, face, reservations);
        }

        static bool IsSameOuterFirstFaceForInterNodeReservation(Face? reserved, Face? candidate)
        {
            if (reserved == null || candidate == null)
                return false;
            if (IsSameFace(reserved, candidate))
                return true;
            return FacesAreGeometricallySamePlane(reserved, candidate);
        }

        static bool FaceMatchesInterNodeReservationFace(
            BendDimInterNodeFaceReservation res,
            Face? candidate)
        {
            if (candidate == null)
                return false;
            if (IsSameOuterFirstFaceForInterNodeReservation(res.Face, candidate))
                return true;
            if (string.IsNullOrEmpty(res.NormalLabel))
                return false;
            string candidateLabel = FormatFaceNormalAxisPositionLabel(candidate);
            return !string.IsNullOrEmpty(candidateLabel) &&
                   string.Equals(candidateLabel, res.NormalLabel, StringComparison.Ordinal);
        }

        static bool TryGetInterNodeReservationForFace(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face,
            out BendDimInterNodeFaceReservation reservation)
        {
            foreach (var res in reservations)
            {
                if (res.NodeIndex != nodeIndex)
                    continue;
                if (!FaceMatchesInterNodeReservationFace(res, face))
                    continue;
                reservation = res;
                return true;
            }

            reservation = null!;
            return false;
        }

        static bool IsOuterFirstFaceReservedInInterNode(
            int nodeIndex,
            Face? face,
            List<BendDimInterNodeFaceReservation>? reservations) =>
            face != null &&
            reservations != null &&
            TryGetInterNodeReservationForFace(reservations, nodeIndex, face, out _);

        static bool TryGetMaxInterNodeReservationDistMForNode(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            out double maxDistM,
            out BendDimInterNodeFaceReservation? matched)
        {
            maxDistM = 0;
            matched = null;
            bool found = false;
            foreach (var res in reservations)
            {
                if (res.NodeIndex != nodeIndex)
                    continue;
                if (!found || res.DistM > maxDistM)
                {
                    maxDistM = res.DistM;
                    matched = res;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>两平面主法向同轴（x/y/z 之一，不分 ±）。</summary>
        static bool PlanesShareDominantNormalAxis(Face? faceA, Face? faceB)
        {
            if (faceA == null || faceB == null)
                return false;
            if (!TryGetPlaneDominantNormalAxis(faceA, out var axisA, out _))
                return false;
            if (!TryGetPlaneDominantNormalAxis(faceB, out var axisB, out _))
                return false;
            return axisA == axisB;
        }

        /// <summary>
        /// 本折弯外一级面已参与节点间标注，且候选二级面与节点间占用外一级<strong>同法向轴</strong>（x/y/z 不分 ±）、
        /// 面距≤节点间面距时跳过；不同轴的台阶面（如 y 外一级 ↔ z 二级）保留。
        /// </summary>
        static bool ShouldSkipNodeInternalShorterThanInterNodeReservation(
            int nodeIndex,
            Face? outerFirstFace,
            double candidateDistM,
            Dictionary<int, HashSet<Face>>? byNode,
            List<BendDimInterNodeFaceReservation>? reservations,
            Face? pairedFace = null)
        {
            _ = byNode;
            if (candidateDistM <= 1e-9 || reservations == null || outerFirstFace == null)
                return false;

            if (!TryGetInterNodeReservationForFace(reservations, nodeIndex, outerFirstFace, out var res))
                return false;

            if (pairedFace != null && !PlanesShareDominantNormalAxis(res.Face, pairedFace))
                return false;

            double slack = GetDimensionMatchSlackM(Math.Max(res.DistM, candidateDistM));
            return candidateDistM <= res.DistM + slack;
        }

        static string? DescribeInterNodeReservationSkipReason(
            int nodeIndex,
            Face? outerFirstFace,
            double candidateDistM,
            List<BendDimInterNodeFaceReservation>? reservations,
            Face? pairedFace = null)
        {
            if (reservations == null || outerFirstFace == null ||
                !TryGetInterNodeReservationForFace(reservations, nodeIndex, outerFirstFace, out var res))
                return null;
            if (pairedFace != null && !PlanesShareDominantNormalAxis(res.Face, pairedFace))
                return null;

            string label = FormatFaceNormalAxisPositionLabel(outerFirstFace);
            string normalPart = string.IsNullOrEmpty(label) ? "" : $"法向 {label} · ";
            return $"{normalPart}节点间面距 {res.DistM * 1000:F2} mm ≥ 候选 {candidateDistM * 1000:F2} mm（{res.EdgeCtx}）";
        }

        static bool TryGetInterNodeReservationDistM(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face,
            out double distM)
        {
            if (TryGetInterNodeReservationForFace(reservations, nodeIndex, face, out var res))
            {
                distM = res.DistM;
                return true;
            }

            distM = 0;
            return false;
        }

        static string? DescribeInterNodeReservationOnBend(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face)
        {
            foreach (var r in reservations)
            {
                if (r.NodeIndex != nodeIndex || !IsSameOuterFirstFaceForInterNodeReservation(r.Face, face))
                    continue;
                return $"节点间 {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，占用面 {r.AreaMm2:F2} mm²，对面 #{r.PartnerNodeIndex}";
            }

            return null;
        }

        static void PrintInterNodeOuterFirstReservationsSummary(
            List<BendDimInterNodeFaceReservation> reservations,
            List<BendNode> nodes)
        {
            if (!BendDimVerboseLog)
            {
                return;
            }

            if (reservations.Count == 0)
            {
                Console.WriteLine("[benddim 节点间占用] 本命令无节点间外一级面占用记录");
                return;
            }

            Console.WriteLine($"[benddim 节点间占用] 汇总（共 {reservations.Count} 条，按折弯节点分组；同法向轴外一级已标节点间时，同轴一级—二级面距≤节点间面距则跳过）：");
            foreach (var g in reservations.GroupBy(r => r.NodeIndex).OrderBy(x => x.Key))
            {
                var node = nodes[g.Key];
                Console.WriteLine($"  {FormatBendNodeContext(node, g.Key)}：");
                foreach (var r in g)
                {
                    string normalPart = string.IsNullOrEmpty(r.NormalLabel) ? "" : $" · {r.NormalLabel}";
                    Console.WriteLine(
                        $"    外一级 {r.AreaMm2:F2} mm²{normalPart} ← {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，对面 #{r.PartnerNodeIndex} {nodes[r.PartnerNodeIndex].BendFeature?.Name ?? "?"}");
                }
            }
        }
static double AcuteAngleBetweenPlanesDegrees(double[] n1, double[] n2)
        {
            double dot = n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2];
            dot = Math.Max(-1, Math.Min(1, dot));
            double ang = Math.Acos(dot) * 180 / Math.PI;
            return ang > 90 ? 180 - ang : ang;
        }

    }
}