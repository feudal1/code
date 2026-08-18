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
        static bool IsOuterCylinderFirstLevelFace(BendNode node, Face face)
        {
            if (face == null || node.OuterFirstLevelFaces == null) return false;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }

        /// <summary>节点内一级—二级宿主：外圆柱扫出的一级平面（外一级）；内圆弧扫出的内弧一级不参与。</summary>
        static bool IsNodeInternalOuterFirstHostFace(BendNode node, int nodeIndex, Face? face)
        {
            if (face == null || !IsOuterCylinderFirstLevelFace(node, face))
                return false;
            if (!((Surface)face.GetSurface()).IsPlane())
                return false;
            // 外圆柱一级列表为权威；勿因面积分组误入 InnerFirstLevelFaces 而排除（边线折弯3：2501 外一级）
            return true;
        }

        static List<Face> GetNodeInternalOuterFirstHostFaces(
            BendNode node,
            int nodeIndex,
            IEnumerable<Face>? firstLevelFaces)
        {
            var hosts = new List<Face>();
            if (firstLevelFaces == null)
                return hosts;

            foreach (var f in firstLevelFaces)
            {
                if (!IsNodeInternalOuterFirstHostFace(node, nodeIndex, f))
                    continue;
                if (hosts.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    continue;
                hosts.Add(f);
            }

            return hosts;
        }

        /// <summary>外圆柱一级引出的二级面：平面或圆柱邻面；平面不得与本节点任一一级面共面。</summary>
        static bool IsOuterSecondaryFace(BendNode node, Face face, Face sourceFirstFace)
        {
            if (face == null || sourceFirstFace == null)
                return false;
            if (!IsOuterCylinderFirstLevelFace(node, sourceFirstFace))
                return false;

            Surface surf;
            try
            {
                surf = (Surface)face.GetSurface();
            }
            catch
            {
                return false;
            }

            if (surf.IsPlane())
                return !IsSamePlaneAsAnyFirstLevel(node, face);

            if (surf.IsCylinder())
            {
                if (node.OuterCylinderFace != null &&
                    (IsSameFace(face, node.OuterCylinderFace) ||
                     CylinderFacesMatch(face, node.OuterCylinderFace)))
                    return false;
                if (node.InnerCylinderFace != null &&
                    (IsSameFace(face, node.InnerCylinderFace) ||
                     CylinderFacesMatch(face, node.InnerCylinderFace)))
                    return false;
                return true;
            }

            return false;
        }

        static bool AreSameSecondaryFace(Face? a, Face? b)
        {
            if (a == null || b == null)
                return false;
            if (IsSameFace(a, b))
                return true;

            Surface sa;
            Surface sb;
            try
            {
                sa = (Surface)a.GetSurface();
                sb = (Surface)b.GetSurface();
            }
            catch
            {
                return false;
            }

            if (sa.IsPlane() && sb.IsPlane())
                return FacesAreGeometricallySamePlane(a, b);
            if (sa.IsCylinder() && sb.IsCylinder())
                return CylinderFacesMatch(a, b);
            return false;
        }

        static string SecondaryFaceLevelLabel(Face face)
        {
            try
            {
                if (((Surface)face.GetSurface()).IsCylinder())
                    return "弧二级";
            }
            catch
            {
                // ignored
            }

            return "二级面";
        }

        /// <summary>外圆柱一级 ∥ 轴棱邻面：平面或圆柱即二级，不再经弧面传播。</summary>
        static bool TryResolveAdjacentSecondaryFace(
            Face sourceFirstFace,
            Face? adjacentFace,
            out Face? resolvedFace)
        {
            resolvedFace = null;
            if (adjacentFace == null || adjacentFace == sourceFirstFace)
                return false;

            Surface surf;
            try
            {
                surf = (Surface)adjacentFace.GetSurface();
            }
            catch
            {
                return false;
            }

            if (!surf.IsPlane() && !surf.IsCylinder())
                return false;

            resolvedFace = adjacentFace;
            return true;
        }

        static bool IsSamePlaneAsAnyFirstLevel(BendNode node, Face face)
        {
            if (face == null || node.FirstLevelFaces == null)
                return false;
            foreach (var f in node.FirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }

        static bool IsSamePlaneAsAnyOuterFirstLevel(BendNode node, Face face)
        {
            if (face == null || node.OuterFirstLevelFaces == null)
                return false;
            foreach (var of in node.OuterFirstLevelFaces)
            {
                if (IsSameFace(of, face) || FacesAreGeometricallySamePlane(of, face))
                    return true;
            }

            return false;
        }

        static bool IsOuterPlaneSecondaryFace(BendNode node, Face face, Face sourceFirstFace)
        {
            if (face == null || sourceFirstFace == null)
                return false;
            if (!((Surface)face.GetSurface()).IsPlane())
                return false;
            if (!IsOuterCylinderFirstLevelFace(node, sourceFirstFace))
                return false;
            return !IsSamePlaneAsAnyFirstLevel(node, face);
        }

        /// <summary>跨弧传播平面与图邻接节点的一级面共面 → 属节点间一级，非本折弯二级。</summary>
        static bool IsSamePlaneAsGraphNeighborFirstLevel(
            int nodeIndex,
            Face face,
            List<BendNode> nodes,
            List<BendEdge> graphEdges)
        {
            if (face == null || graphEdges == null || nodes == null)
                return false;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA != nodeIndex && ge.NodeB != nodeIndex)
                    continue;
                int other = ge.NodeA == nodeIndex ? ge.NodeB : ge.NodeA;
                if (other < 0 || other >= nodes.Count)
                    continue;
                foreach (var nf in nodes[other].FirstLevelFaces)
                {
                    if (nf == null)
                        continue;
                    if (IsSameFace(nf, face) || FacesAreGeometricallySamePlane(nf, face))
                        return true;
                }
            }

            return false;
        }

        static bool IsCrossArcPropagatedFirstLevelPlane(
            BendNode node,
            int nodeIndex,
            Face face,
            List<BendNode>? allNodes,
            List<BendEdge>? graphEdges)
        {
            if (face == null)
                return false;
            if (IsSamePlaneAsAnyFirstLevel(node, face))
                return true;
            if (graphEdges != null && IsGraphConnectedFirstLevelFace(nodeIndex, face, graphEdges))
                return true;
            if (allNodes != null && graphEdges != null &&
                IsSamePlaneAsGraphNeighborFirstLevel(nodeIndex, face, allNodes, graphEdges))
                return true;
            return false;
        }

        static void PruneCrossArcFirstLevelFromSecondaryFaces(List<BendNode> nodes, List<BendEdge> graphEdges)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node.SecondaryFaces == null || node.SecondaryFaces.Count == 0)
                    continue;

                int before = node.SecondaryFaces.Count;
                node.SecondaryFaces = node.SecondaryFaces
                    .Where(item => item.face != null &&
                                    !IsCrossArcPropagatedFirstLevelPlane(node, i, item.face, nodes, graphEdges))
                    .ToList();

                int pruned = before - node.SecondaryFaces.Count;
                if (pruned > 0)
                    Console.WriteLine(
                        $"[benddim 二级面剔除] #{i} {node.BendFeature?.Name}：去除跨弧一级/邻节点一级共面 {pruned} 个");
            }
        }

        static List<(Face face, Face sourceFirstFace, Face? bridgeArcFace)> GetOuterPlaneSecondaryFaces(BendNode node)
        {
            var list = new List<(Face face, Face sourceFirstFace, Face? bridgeArcFace)>();
            if (node?.SecondaryFaces == null)
                return list;

            foreach (var item in node.SecondaryFaces)
            {
                if (!IsOuterPlaneSecondaryFace(node, item.face, item.sourceFirstFace))
                    continue;
                if (list.Any(x =>
                        IsSameFace(x.face, item.face) ||
                        FacesAreGeometricallySamePlane(x.face, item.face)))
                    continue;
                list.Add((item.face, item.sourceFirstFace, item.bridgeArcFace));
            }

            return list;
        }

        static bool IsOuterCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.OuterCylinderFace != null &&
            node.InnerCylinderFace != node.OuterCylinderFace &&
            FacesIntersect(firstLevelFace, node.OuterCylinderFace);

        static bool IsGraphConnectedFirstLevelFace(int nodeIndex, Face face, List<BendEdge>? graphEdges)
        {
            if (face == null || graphEdges == null)
                return false;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null &&
                    (IsSameFace(ge.ConnectedFirstFaceA, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceA, face)))
                    return true;
                if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null &&
                    (IsSameFace(ge.ConnectedFirstFaceB, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceB, face)))
                    return true;
            }

            return false;
        }

        /// <summary>图边共用外圆柱一级面（折弯图 ConnectedFirstFace）；可参与节点内一级—三级/一二级标注，图邻接优先。</summary>
        static bool IsGraphEdgeSharedOuterFirstFace(
            BendNode node,
            int nodeIndex,
            Face face,
            List<BendEdge>? graphEdges) =>
            face != null &&
            IsOuterCylinderFirstLevelFace(node, face) &&
            nodeIndex >= 0 &&
            IsGraphConnectedFirstLevelFace(nodeIndex, face, graphEdges);

        static void ResolveCrossBendStepMinDistM(ModelDoc2 partModel)
        {
            double thickMm = get_thickness.run(partModel);
            if (thickMm > 0.5)
            {
                _crossBendTargetThicknessM = thickMm / 1000.0;
                _crossBendStepMinDistM = Math.Max(0.0008, _crossBendTargetThicknessM * 0.75);
            }
            else
            {
                _crossBendTargetThicknessM = 0.0018;
                _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
            }

            ResolveBendDimMinFaceAreaMm2(partModel);

            Console.WriteLine(
                $"[benddim] 一级—二级噪声下限 {_crossBendStepMinDistM * 1000:F2} mm · 台阶标注下限 {GetNodeInternalPrimarySecondaryMinDistM() * 1000:F2} mm（2×板厚；无上限；同轴平行面用法向位置 |Δ坐标|）"
                + (thickMm > 0.5 ? $" · 板厚 {thickMm:F2} mm" : "（未读到板厚，用默认下限）")
                + $" · 碎面最小面积 {GetBendDimMinFaceAreaMm2():F1} mm²");
        }

        /// <summary>
        /// 碎面最小面积 = min(0.5×展开边界框短边, 15) mm²；读切割清单「边界框长度/宽度」，失败则用 15。
        /// </summary>
        static void ResolveBendDimMinFaceAreaMm2(ModelDoc2 partModel)
        {
            _bendDimMinFaceAreaMm2 = BendDimMinFaceAreaCapMm2;
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
                return;

            try
            {
                Feature? feat = (Feature?)partModel.FirstFeature();
                while (feat != null)
                {
                    if (string.Equals(feat.GetTypeName2(), "SolidBodyFolder", StringComparison.OrdinalIgnoreCase))
                    {
                        BodyFolder? bodyFolder = feat.GetSpecificFeature2() as BodyFolder;
                        CutListProperties.PrepareCutListFolder(bodyFolder);

                        double? bestShortMm = null;
                        Feature? sub = (Feature?)feat.GetFirstSubFeature();
                        while (sub != null)
                        {
                            if (CutListProperties.TryReadItemMeasurements(sub.CustomPropertyManager, out CutListItemMeasurements meas)
                                && meas.IsSheetMetal
                                && meas.BoundingBoxLength > 0
                                && meas.BoundingBoxWidth > 0)
                            {
                                double shortMm = Math.Min(meas.BoundingBoxLength, meas.BoundingBoxWidth);
                                if (!bestShortMm.HasValue || shortMm > bestShortMm.Value)
                                    bestShortMm = shortMm;
                            }

                            sub = (Feature?)sub.GetNextSubFeature();
                        }

                        if (bestShortMm.HasValue && bestShortMm.Value > 0)
                        {
                            _bendDimMinFaceAreaMm2 = Math.Min(0.5 * bestShortMm.Value, BendDimMinFaceAreaCapMm2);
                            Console.WriteLine(
                                $"[benddim] 碎面最小面积 = min(0.5×展开短边 {bestShortMm.Value:F1}mm, {BendDimMinFaceAreaCapMm2:F0}) = {_bendDimMinFaceAreaMm2:F1} mm²");
                        }
                        else
                        {
                            Console.WriteLine(
                                $"[benddim] 未读到展开边界框，碎面最小面积用上限 {BendDimMinFaceAreaCapMm2:F0} mm²");
                        }

                        return;
                    }

                    feat = (Feature?)feat.GetNextFeature();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim] 解析碎面最小面积失败，用上限 {BendDimMinFaceAreaCapMm2:F0} mm²: {ex.Message}");
            }
        }

        /// <summary>节点内一级—二级台阶面距下限：2×板厚（替代外 R+0.5 mm 贴弧噪声带）。</summary>
        static double GetNodeInternalPrimarySecondaryMinDistM() =>
            Math.Max(0.0008, _crossBendTargetThicknessM * 2.0);

        static bool IsNodeInternalPrimarySecondaryStepDistM(double dM) =>
            dM >= GetNodeInternalPrimarySecondaryMinDistM();
        static bool IsSameFirstLevelFace(Face a, Face b)
        {
            if (a == null || b == null)
                return false;
            if (IsSameFace(a, b))
                return true;

            double aa = a.GetArea();
            double bb = b.GetArea();
            double tol = Math.Max(aa, bb) * 1e-5;
            return Math.Abs(aa - bb) <= tol;
        }
        /// <summary>
        /// 当前外一级与二级传播来源是否属折弯「另一侧」（不同一级面即可；同面积外/内弧勿混判）。
        /// </summary>
        static bool IsCrossArcOppositeSecondarySource(BendNode node, Face outerFirst, Face sourceFirst)
        {
            if (sourceFirst == null || outerFirst == null)
                return false;
            if (IsSameFirstLevelFace(outerFirst, sourceFirst))
                return false;

            // 90°：纯内弧一级作来源才排除；外圆柱一级（即便也入 Inner 列表）仍可与另一外一级配二级
            if (node != null && BendNodeIsAbout90Degrees(node) &&
                IsInnerArcFirstLevelFace(node, sourceFirst) &&
                !IsOuterCylinderFirstLevelFace(node, sourceFirst))
                return false;

            return true;
        }

        /// <summary>解析三级面时，在传播台阶平面上找到对应 secondary 项（拓扑，非面积/面距阈值）。</summary>
        static bool TryGetSecondaryPropagationForResolvedFace(
            BendNode node,
            Face outerFirst,
            Face resolvedFace,
            Face sourceFirstFace,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            out Face propagatedPlane,
            out Face? bridgeArcFace)
        {
            propagatedPlane = null!;
            bridgeArcFace = null;
            if (node == null || outerFirst == null || resolvedFace == null || sourceFirstFace == null)
                return false;

            foreach (var item in secondaryFaces)
            {
                if (item.sourceFirstFace == null ||
                    (!IsSameFirstLevelFace(item.sourceFirstFace, sourceFirstFace) &&
                     !FacesAreGeometricallySamePlane(item.sourceFirstFace, sourceFirstFace)))
                    continue;

                var resolved = ResolveCrossArcTertiaryFace(
                    node, outerFirst, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (resolved == null)
                    continue;
                if (!IsSameFace(resolved, resolvedFace) &&
                    !FacesAreGeometricallySamePlane(resolved, resolvedFace))
                    continue;

                propagatedPlane = item.face;
                bridgeArcFace = item.bridgeArcFace;
                return true;
            }

            return false;
        }

        /// <summary>本折弯对侧弧传播台阶面：Resolve 结果仍为传播平面（未被内弧路径替换为同节点平行外一级）。</summary>
        static bool IsPropagatedOppositeArcStepFace(
            BendNode node,
            Face outerFirst,
            Face secFace,
            Face sourceFirstFace,
            Face propagatedPlane,
            Face? bridgeArcFace)
        {
            if (!IsCrossArcOppositeSecondarySource(node, outerFirst, sourceFirstFace))
                return false;

            var resolved = ResolveCrossArcTertiaryFace(
                node, outerFirst, sourceFirstFace, propagatedPlane, bridgeArcFace);
            if (resolved == null)
                return false;
            if (!IsSameFace(resolved, secFace) && !FacesAreGeometricallySamePlane(resolved, secFace))
                return false;

            return IsSameFace(resolved, propagatedPlane) ||
                   FacesAreGeometricallySamePlane(resolved, propagatedPlane);
        }

        static bool IsPropagatedOppositeArcStepSecondaryItem(
            BendNode node,
            Face outerFirst,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) item)
        {
            if (item.face == null || item.sourceFirstFace == null)
                return false;
            return IsPropagatedOppositeArcStepFace(
                node, outerFirst, item.face, item.sourceFirstFace, item.face, item.bridgeArcFace);
        }

        static bool IsNodeInternalPropagatedStepCandidate(
            BendNode node,
            Face outerFirst,
            Face secFace,
            Face sourceFirstFace,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces)
        {
            if (!TryGetSecondaryPropagationForResolvedFace(
                    node, outerFirst, secFace, sourceFirstFace, secondaryFaces,
                    out var propagated, out var bridge))
                return false;
            return IsPropagatedOppositeArcStepFace(
                node, outerFirst, secFace, sourceFirstFace, propagated, bridge);
        }
        static bool IsBridgeArcOnOuterCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.OuterCylinderFace == null)
                return false;
            if (IsSameFace(bridgeArcFace, node.OuterCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.OuterCylinderFace);
        }
        static bool IsBridgeArcOnInnerCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.InnerCylinderFace == null ||
                node.InnerCylinderFace == node.OuterCylinderFace)
                return false;
            if (IsSameFace(bridgeArcFace, node.InnerCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.InnerCylinderFace);
        }

        static bool CylinderFacesMatch(Face a, Face b)
        {
            if (!TryGetCylinderData(a, out _, out var axA, out var rA) ||
                !TryGetCylinderData(b, out _, out var axB, out var rB))
                return false;
            if (!IsParallel(axA, axB))
                return false;
            double tol = Math.Max(rA, rB) * 0.08;
            return Math.Abs(rA - rB) <= tol;
        }
        static Face? ResolveCrossArcTertiaryFace(
            BendNode node,
            Face outerFirstFace,
            Face sourceFirstFace,
            Face propagatedPlane,
            Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || !IsBridgeArcOnInnerCylinder(node, bridgeArcFace))
                return propagatedPlane;

            Face? best = null;
            double bestDistMm = double.MaxValue;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (!IsOuterCylinderFirstLevelFace(node, f))
                    continue;
                if (IsSameFirstLevelFace(f, outerFirstFace))
                    continue;
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, f, ParallelPlaneToleranceDeg))
                    continue;
                if (!IsCrossArcOppositeSecondarySource(node, outerFirstFace, f))
                    continue;

                double dMm = FaceToFaceDistance(outerFirstFace, f, node.Axis, innerFirstToSecond: true) * 1000;
                if (dMm < bestDistMm)
                {
                    bestDistMm = dMm;
                    best = f;
                }
            }

            // 约 90° 时两外一级面互相垂直，无法_substitute 平行对侧外一级；仍用传播台阶平面（~20 mm）
            return best ?? propagatedPlane;
        }
        static void GetParallelPlaneDistanceBreakdownM(
            Face faceA,
            Face faceB,
            double[]? axis,
            out double dPerp,
            out double dAlongBend,
            out double dInPlane,
            out double dMinVtx,
            out double dPicked,
            out bool parallel,
            out double planeAcuteDeg)
        {
            dPerp = double.NaN;
            dAlongBend = 0;
            dInPlane = 0;
            dMinVtx = 0;
            dPicked = 0;
            parallel = false;
            planeAcuteDeg = double.NaN;

            if (faceA == null || faceB == null)
                return;

            if (!TryGetPlaneUnitNormal(faceA, out var nAx, out var nAy, out var nAz) ||
                !TryGetPlaneUnitNormal(faceB, out var nBx, out var nBy, out var nBz))
                return;

            planeAcuteDeg = AcuteAngleBetweenPlanesDegrees(new[] { nAx, nAy, nAz }, new[] { nBx, nBy, nBz });
            parallel = planeAcuteDeg <= ParallelPlaneToleranceDeg;

            if (TryGetFacePairNormalAxisPositionDistanceM(faceA, faceB, out var dNorm))
            {
                dPerp = dNorm;
                dPicked = dNorm;
            }
        }

        static double ComputeCrossArcOuterToSecondaryDistanceM(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis)
        {
            // 优先法向位置 |Δ坐标|：钣金平行外表面 SW 法向常同向，仍有台阶距（如 6574↔331）。
            if (TryGetFacePairNormalAxisPositionDistanceM(outerFirst, secFace, out var d))
                return d;

            if (AreParallelPlaneNormalsSameDirection(outerFirst, secFace))
                return 0;

            if (sourceFirst != null && !IsSameFirstLevelFace(outerFirst, sourceFirst) &&
                TryGetFacePairNormalAxisPositionDistanceM(sourceFirst, secFace, out var fromSource) &&
                fromSource >= _crossBendStepMinDistM)
                return fromSource;

            return 0;
        }

        static bool IsStepBandDistanceM(double dM) =>
            dM >= FaceDistStepPerpMinM;

        static bool IsInterNodeSpanPreferDistanceM(double dM) =>
            dM >= InterNodeSpanPreferMinM;

        /// <summary>节点内一级—二级：仅当与已标节点间面距同量级时排除，勿用固定 mm 阈值误杀合法面距。</summary>
        static bool IsInterNodeScaleStepDistanceM(double distM)
        {
            if (_interNodeAttemptedMeasures == null || _interNodeAttemptedMeasures.Count == 0)
                return distM >= InterNodeSpanPreferMinM;

            foreach (var t in _interNodeAttemptedMeasures)
            {
                double slack = GetDimensionMatchSlackM(Math.Max(t.distM, distM));
                if (Math.Abs(t.distM - distM) <= slack)
                    return true;
            }

            return distM >= InterNodeSpanPreferMinM;
        }

        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterNodeInternalFirstSecondaryCandidates(
                BendNode node,
                Face outerFirst,
                List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count == 0)
                return candidates;

            var kept = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!TryGetSecondaryPropagationForResolvedFace(
                        node, outerFirst, c.secFace, c.sourceFirstFace, secondaryFaces,
                        out var propagated, out var bridge))
                    continue;
                if (!IsPropagatedOppositeArcStepFace(
                        node, outerFirst, c.secFace, c.sourceFirstFace, propagated, bridge))
                    continue;
                kept.Add(c);
            }

            return kept;
        }

        static void LogCrossArcDistanceBreakdown(
            string tag,
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            double chosenDistM)
        {
            if (!BendDimVerboseLog)
                return;

            string labelA = FormatFaceVisualDetailLabel(null, outerFirst);
            string labelB = FormatFaceVisualDetailLabel(null, secFace);
            bool parallel = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg);

            Console.WriteLine(
                $"[benddim 三级面距·{tag}] 外一级 {FormatOuterFirstFaceAreaMm2(outerFirst)} mm²({labelA}) ↔ 三级面 {FormatOuterFirstFaceAreaMm2(secFace)} mm²({labelB})"
                + $" · 平行:{parallel} · 法向位置面距 {chosenDistM * 1000:F2} mm");

            if (sourceFirst != null &&
                TryGetFacePairNormalAxisPositionDistanceM(sourceFirst, secFace, out var fromSource))
            {
                Console.WriteLine(
                    $"  来源一级 {FormatOuterFirstFaceAreaMm2(sourceFirst)} mm²—二级：法向位置 {fromSource * 1000:F2} mm");
            }
        }

        static bool TryResolveCrossArcStepDistance(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            out double distM,
            out bool parallelOk,
            out bool usedSourceStepDist)
        {
            usedSourceStepDist = false;
            double dPerpOnly = FaceToFaceDistance(outerFirst, secFace, axis, innerFirstToSecond: true);
            distM = ComputeCrossArcOuterToSecondaryDistanceM(outerFirst, secFace, sourceFirst, axis);
            parallelOk = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg);

            if (Math.Abs(distM - dPerpOnly) > 0.0005)
                usedSourceStepDist = true;

            return true;
        }

        static void CollectCrossArcSecondaryCandidatesOnNode(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref int diagSameSide,
            ref int diagInnerArcSubstitute,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            bool requireOppositeArcSource)
        {
            foreach (var item in secondaryFaces)
            {
                string srcTag = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace)
                    ? $"外一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}"
                    : $"一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}";
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                {
                    diagInnerArcSubstitute++;
                    continue;
                }

                string tertTag = IsSameFace(tertiaryFace, item.face)
                    ? FormatOuterFirstFaceAreaMm2(item.face)
                    : $"外一级代三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)}(原台阶{FormatOuterFirstFaceAreaMm2(item.face)})";
                TryCollectCrossBendSecondaryCandidate(
                    node, firstFace, tertiaryFace, null, axis,
                    $"{nodeCtx}·{tertTag}·来源{srcTag}",
                    nodeCtx, dimensionedPairs, reasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel,
                    ref diagNearestParallelDistMm, ref candidates,
                    item.sourceFirstFace, nodeCtx + "·三级台阶面",
                    requireOppositeArcSource, ref diagSameSide, item.face, item.bridgeArcFace);
            }
        }

        static void LogCrossArcNoCandidateDiagnostics(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            int diagScanned,
            int diagTooClose,
            int diagTooFar,
            int diagNotParallel,
            int diagSameSide,
            int diagInnerArcSubstitute,
            double? diagNearestParallelDistMm)
        {
            string nearPart = diagNearestParallelDistMm.HasValue
                ? $"，平行面距最近≈{diagNearestParallelDistMm.Value:F2} mm（相对板厚 {_crossBendTargetThicknessM * 1000:F2} mm）"
                : "";
            Console.WriteLine(
                $"[benddim 三级面无候选] {nodeCtx} · 外一级 {FormatOuterFirstFaceAreaMm2(firstFace)} mm² · 本折弯三级面扫描 {diagScanned} 个"
                + $" · 同侧来源:{diagSameSide} · 内弧改外一级失败:{diagInnerArcSubstitute}"
                + $" · 面距<{GetNodeInternalPrimarySecondaryMinDistM() * 1000:F2}mm:{diagTooClose}"
                + $" · 不平行:{diagNotParallel}{nearPart}");
            if (!BendDimVerboseLog)
            {
                return;
            }

            int n = 0;
            foreach (var item in secondaryFaces)
            {
                if (n >= 12)
                    break;
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                    continue;
                if (!((Surface)tertiaryFace.GetSurface()).IsPlane())
                    continue;
                bool par = ArePlanesParallelWithinTolerance(firstFace, tertiaryFace, ParallelPlaneToleranceDeg);
                bool opp = IsCrossArcOppositeSecondarySource(node, firstFace, item.sourceFirstFace);
                string src = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace) ? "外" : "内";
                string arc = item.bridgeArcFace == null
                    ? "无圆弧"
                    : (IsBridgeArcOnInnerCylinder(node, item.bridgeArcFace) ? "内圆柱" : "外圆柱");
                GetParallelPlaneDistanceBreakdownM(
                    firstFace, tertiaryFace, axis,
                    out var dp, out var db, out var di, out var dv, out var dk, out _, out var ang);
                double dStepMm = ComputeCrossArcOuterToSecondaryDistanceM(
                    firstFace, tertiaryFace, item.sourceFirstFace, axis) * 1000;
                Console.WriteLine(
                    $"  [三级面诊断] 三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)} mm² · 传播面{FormatOuterFirstFaceAreaMm2(item.face)} · 二级弧{arc}"
                    + $" · 来源{src}一级 {FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)} mm²"
                    + $" · 锐角{ang:F1}° · ①法向{dp * 1000:F2} ②沿折弯{db * 1000:F2} ③面内{di * 1000:F2} ④顶点{dv * 1000:F2} ⑤Pick{dk * 1000:F2} →采用{dStepMm:F2}mm · 平行:{par} · 另一侧:{opp}");
                n++;
            }
        }
        static bool IsGraphConnectedOuterFirstFaceOnEdge(int nodeIndex, BendEdge ge, Face firstFace)
        {
            Face? connectedOnThis = ge.NodeA == nodeIndex ? ge.ConnectedFirstFaceA : ge.ConnectedFirstFaceB;
            if (connectedOnThis == null || firstFace == null)
                return false;
            if (IsSameFace(firstFace, connectedOnThis))
                return true;

            double a = firstFace.GetArea();
            double b = connectedOnThis.GetArea();
            double tol = Math.Max(a, b) * 1e-5;
            return Math.Abs(a - b) <= tol;
        }

        static bool IsSharedOuterFirstFaceOnAnyGraphEdge(
            int nodeIndex,
            List<BendEdge> graphEdges,
            Face firstFace,
            out BendEdge? matchedEdge)
        {
            matchedEdge = null;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA != nodeIndex && ge.NodeB != nodeIndex)
                    continue;
                if (!IsGraphConnectedOuterFirstFaceOnEdge(nodeIndex, ge, firstFace))
                    continue;
                matchedEdge = ge;
                return true;
            }

            return false;
        }
        static bool TryCollectCrossBendSecondaryCandidate(
            BendNode node,
            Face firstFace,
            Face secFace,
            Face? connectedOnNeighbor,
            double[] axis,
            string candTag,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            Face sourceFirstFace,
            string neighborCtx,
            bool requireOppositeArcSource,
            ref int diagSameSide,
            Face propagatedPlane,
            Face? bridgeArcFace)
        {
            if (secFace == null || firstFace == null)
                return false;
            if (IsFaceBelowBendDimMinArea(secFace))
                return false;
            if (IsSameFace(secFace, firstFace))
                return false;
            if (connectedOnNeighbor != null && IsSameFace(secFace, connectedOnNeighbor))
                return false;
            if (FacesIntersect(firstFace, secFace))
                return false;
            if (!((Surface)secFace.GetSurface()).IsPlane())
                return false;

            diagScanned++;

            if (requireOppositeArcSource && !IsCrossArcOppositeSecondarySource(node, firstFace, sourceFirstFace))
            {
                diagSameSide++;
                return false;
            }

            if (!AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(node, firstFace, secFace))
            {
                diagSameSide++;
                return false;
            }

            var pairKey = GetFacePairKey(firstFace, secFace, CrossArcFirstSecondaryLevel);
            if (dimensionedPairs.Contains(pairKey))
            {
                Console.WriteLine(
                    $"跳过已标注组合（跨折弯）：本节点一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ {candTag} 二级 {secFace.GetArea() * 1000000:F2} mm^2");
                AddReason(reasonStats, "跨折弯_跳过已标注组合", nodeCtx);
                return false;
            }

            TryResolveCrossArcStepDistance(
                firstFace, secFace, sourceFirstFace, axis, out var dist, out var parallel, out var usedSourceStepDist);
            if (parallel)
            {
                double dMm = dist * 1000;
                if (diagNearestParallelDistMm == null || dMm < diagNearestParallelDistMm.Value)
                    diagNearestParallelDistMm = dMm;
            }

            if (dist < GetNodeInternalPrimarySecondaryMinDistM())
            {
                diagTooClose++;
                return false;
            }

            if (!parallel)
            {
                bool allowStepNonParallel =
                    propagatedPlane != null &&
                    IsPropagatedOppositeArcStepFace(
                        node, firstFace, secFace, sourceFirstFace, propagatedPlane, bridgeArcFace);
                if (!allowStepNonParallel)
                {
                    diagNotParallel++;
                    return false;
                }
            }

            foreach (var existing in candidates)
            {
                if (IsSameFace(existing.secFace, secFace))
                    return false;
            }

            LogCrossArcDistanceBreakdown(
                $"{nodeCtx}·二级{FormatOuterFirstFaceAreaMm2(secFace)}", firstFace, secFace, sourceFirstFace, axis, dist);

            candidates.Add((secFace, CrossArcFirstSecondaryLevel, pairKey, dist, sourceFirstFace, neighborCtx));
            return true;
        }
        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterCrossArcSecondariesByStepBand(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < GetNodeInternalPrimarySecondaryMinDistM())
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return candidates.OrderBy(c => c.dist).ToList();

            var kept = parallel
                .OrderBy(c => c.dist)
                .ThenByDescending(c => IsTypicalCrossArcStepSecondaryArea(c.secFace))
                .ThenByDescending(c => GetFaceAreaMm2(c.secFace))
                .ToList();
            int dropped = candidates.Count - kept.Count;
            if (dropped > 0)
            {
                var best = kept[0];
                Console.WriteLine(
                    $"  [一级—二级] 外一级面保留平行候选 {kept.Count} 组（首选面距 {best.dist * 1000:F2} mm，剔除 {dropped} 组）");
            }

            return kept;
        }

        /// <summary>外一级—二级面距：同轴平行面法向位置坐标差。</summary>
        static double GetCrossArcOuterToSecondaryFaceDistM(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[]? axis)
        {
            if (outerFirst == null || secFace == null)
                return 0;
            return ComputeCrossArcOuterToSecondaryDistanceM(outerFirst, secFace, sourceFirst, axis);
        }

        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            KeepOnlyFarthestCrossArcSecondaryCandidate(
                BendNode node,
                Face outerFirst,
                double[]? axis,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            var eligible = candidates
                .Where(c => c.dist >= GetNodeInternalPrimarySecondaryMinDistM())
                .ToList();
            if (eligible.Count == 0)
                eligible = candidates.Where(c => c.dist >= GetNodeInternalPrimarySecondaryMinDistM()).ToList();
            if (eligible.Count == 0)
                return candidates;

            var best = eligible
                .OrderByDescending(c => c.dist)
                .ThenByDescending(c => GetFaceAreaMm2(c.secFace))
                .First();

            BendDimLogVerbose(
                $"  [一级—二级] 二级候选 {candidates.Count} 个，仅保留面距最大 · " +
                $"面距≈{best.dist * 1000:F1}mm · 二级 {FormatOuterFirstFaceAreaMm2(best.secFace)} mm²");
            return new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> { best };
        }

        static bool TrySelectFarthestPropagatedOppositeArcSecondary(
            BendNode node,
            Face outerFirst,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            out (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) selected)
        {
            selected = default;
            double bestScore = double.MinValue;
            bool found = false;
            foreach (var sec in secondaryFaces)
            {
                if (!IsPropagatedOppositeArcStepSecondaryItem(node, outerFirst, sec))
                    continue;
                if (!AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(node, outerFirst, sec.face))
                    continue;

                double score = GetCrossArcOuterToSecondaryFaceDistM(
                    outerFirst, sec.face, sec.sourceFirstFace, node.Axis);
                if (score < GetNodeInternalPrimarySecondaryMinDistM())
                    continue;
                if (!found || score > bestScore)
                {
                    bestScore = score;
                    selected = sec;
                    found = true;
                }
            }

            return found;
        }

        static int CompareCrossArcByStepDistance(
            BendNode node,
            Face outerFirst,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
        {
            bool aProp = TryGetSecondaryPropagationForResolvedFace(
                    node, outerFirst, a.secFace, a.sourceFirstFace, secondaryFaces,
                    out var aPlane, out var aBridge) &&
                IsPropagatedOppositeArcStepFace(node, outerFirst, a.secFace, a.sourceFirstFace, aPlane, aBridge);
            bool bProp = TryGetSecondaryPropagationForResolvedFace(
                    node, outerFirst, b.secFace, b.sourceFirstFace, secondaryFaces,
                    out var bPlane, out var bBridge) &&
                IsPropagatedOppositeArcStepFace(node, outerFirst, b.secFace, b.sourceFirstFace, bPlane, bBridge);
            if (aProp != bProp)
                return bProp.CompareTo(aProp);
            return a.dist.CompareTo(b.dist);
        }

        static void SortCrossArcTertiaryCandidates(
            BendNode node,
            Face outerFirst,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            candidates.Sort((a, b) =>
            {
                bool aOcc = IsMeasureValueBucketOccupied(a.dist);
                bool bOcc = IsMeasureValueBucketOccupied(b.dist);
                if (aOcc != bOcc)
                    return aOcc.CompareTo(bOcc);
                return CompareCrossArcByStepDistance(node, outerFirst, secondaryFaces, a, b);
            });
        }
        static double FaceToFaceDistance(Face faceA, Face faceB, double[]? bendAxis = null, bool innerFirstToSecond = false)
        {
            if (faceA == null || faceB == null)
                return 0;

            if (TryGetFacePairNormalAxisPositionDistanceM(faceA, faceB, out var d))
                return d;

            if (innerFirstToSecond && AreParallelPlaneNormalsSameDirection(faceA, faceB))
                return 0;

            return 0;
        }

        static double FaceToFaceDistanceInterNode(Face faceA, Face faceB, double[]? bendAxis) =>
            FaceToFaceDistance(faceA, faceB, bendAxis);

        /// <summary>节点间标注：法向位置面距（同轴平行面 |Δ坐标|）。</summary>
        static List<double> CollectInterNodeDistanceTryOrderM(Face faceA, Face faceB, double[]? bendAxis)
        {
            var order = new List<double>();
            double d = FaceToFaceDistanceInterNode(faceA, faceB, bendAxis);
            if (d >= _crossBendStepMinDistM)
                order.Add(d);
            return order;
        }

        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterInnerSecondaryCandidatesToNearestParallelStep(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < _crossBendStepMinDistM)
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();

            double minDist = parallel.Min(c => c.dist);
            double maxKeep = minDist + InnerSecondaryNearestStepSlackM;
            var kept = parallel.Where(c => c.dist <= maxKeep).ToList();
            if (kept.Count == 0)
                kept.Add(parallel.OrderBy(c => c.dist).First());

            int dropped = candidates.Count - kept.Count;
            if (dropped > 0)
            {
                Console.WriteLine(
                    $"  [跨折弯一级—二级] 外一级面仅保留最近平行台阶 {kept.Count} 组（最小面距 {minDist * 1000:F1} mm，容差 {InnerSecondaryNearestStepSlackM * 1000:F1} mm，剔除远距 {dropped} 组）");
            }

            return kept;
        }
        static int CompareCrossBendDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
            => a.dist.CompareTo(b.dist);
        static int CompareNodeDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) b)
        {
            bool aFf = a.level == "一级面间";
            bool bFf = b.level == "一级面间";
            if (aFf != bFf)
                return aFf ? 1 : -1;
            // 节点内一级—二级：近距（台阶 20～40）优先，避免先试 245/568 的错误远距配对
            if (!aFf)
                return a.dist.CompareTo(b.dist);
            return a.dist.CompareTo(b.dist);
        }
        static bool IsInnerCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.InnerCylinderFace != null && FacesIntersect(firstLevelFace, node.InnerCylinderFace);

        static bool IsFaceAmongOuterFirstLevels(IReadOnlyList<Face> outerFirstLevelFaces, Face face)
        {
            if (face == null || outerFirstLevelFaces == null)
                return false;
            foreach (var f in outerFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }
        static List<Face> BuildInnerArcFirstLevelFaceList(
            List<Face> allFirstLevelFaces,
            List<Face> outerFirstLevelFaces,
            List<Face> innerSourcedFirstLevelFaces)
        {
            var list = new List<Face>();
            void TryAdd(Face? f, bool skipOuterListCheck = false)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    return;
                if (!skipOuterListCheck && IsFaceAmongOuterFirstLevels(outerFirstLevelFaces, f))
                    return;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    return;
                list.Add(f);
            }

            var planes = allFirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList() ?? new List<Face>();

            // 阈值用外一级 Max（外列表若含 1996+2823，Min 会把 2823 也选进来）
            if (outerFirstLevelFaces.Count > 0 && planes.Count >= 2)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: false);
                }

                if (list.Count >= 2)
                    return list;
                list.Clear();
            }

            // 边线折弯：四个一级面两档面积（1996×2、2823×2）→ 取最小档且不少于 2 面
            if (planes.Count >= 2)
            {
                foreach (var g in planes
                             .GroupBy(f => Math.Round(f.GetArea() * 1000000, 0))
                             .OrderBy(x => x.Key))
                {
                    var faces = g.ToList();
                    if (faces.Count < 2)
                        continue;
                    list.Clear();
                    foreach (var f in faces)
                        TryAdd(f, skipOuterListCheck: false);
                    if (list.Count >= 2)
                        return list;
                }
                list.Clear();
            }

            foreach (var f in innerSourcedFirstLevelFaces)
                TryAdd(f);

            if (list.Count < 2 && outerFirstLevelFaces.Count > 0)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: false);
                }
            }

            return list;
        }
        static bool IsInnerArcFirstLevelFace(
            BendNode node,
            Face firstLevelFace,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            if (node?.InnerFirstLevelFaces == null || firstLevelFace == null)
                return false;
            if (IsOuterCylinderFirstLevelFace(node, firstLevelFace))
                return false;

            bool listed = false;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (IsSameFace(f, firstLevelFace) || FacesAreGeometricallySamePlane(f, firstLevelFace))
                {
                    listed = true;
                    break;
                }
            }

            return listed;
        }

        static List<Face> GetInnerArcFirstLevelFaces(
            BendNode node,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            var list = new List<Face>();
            if (node?.InnerFirstLevelFaces == null)
                return list;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    continue;
                list.Add(f);
            }

            return list;
        }
        static double FaceToFaceDistanceForInnerInnerPair(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (faceA == null || faceB == null)
                return 0;

            if (TryGetFacePairNormalAxisPositionDistanceM(faceA, faceB, out var d))
                return d;

            return 0;
        }
        static bool TryEstimateInnerInnerEdgeEdgeDistanceM(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> edgesA,
            List<Edge> edgesB,
            out double distM)
        {
            distM = 0;
            var samples = new List<(double sep, double errToEdgeLen)>();

            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(ea, out _, out _, out var lenA))
                    continue;

                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var ma) || ma == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var mb) || mb == null)
                        continue;
                    if (!TryGetEdgeLineEndpointsModel(eb, out _, out _, out var lenB))
                        continue;

                    double sepMid = Distance3D(ma, mb);
                    double sepEdge = MinVertexSeparationBetweenEdgesM(ea, eb, out _, out _);
                    double sep = sepMid;
                    if (sepEdge > 1e-6 && (sepMid < 1e-6 || sepEdge < sepMid))
                        sep = sepEdge;
                    if (sep < 0.008 || sep > 0.2)
                        continue;

                    double refLen = Math.Min(lenA, lenB);
                    samples.Add((sep, Math.Abs(sep - refLen)));
                }
            }

            if (samples.Count == 0)
                return false;

            var inBand = samples
                .Where(s => s.sep >= 0.02 && s.sep <= 0.08)
                .OrderBy(s => s.errToEdgeLen)
                .ToList();
            if (inBand.Count > 0)
            {
                distM = inBand[0].sep;
                return true;
            }

            distM = samples.OrderBy(s => s.sep).First().sep;
            return true;
        }
        static bool TryResolveInnerInnerFirstLevelPair(
            BendNode node,
            int nodeIndex,
            List<BendEdge>? graphEdges,
            out Face? faceLarge,
            out Face? faceSmall)
        {
            faceLarge = faceSmall = null;
            var planes = node.FirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList();
            if (planes == null || planes.Count < 2)
                return false;

            Face? MatchInPlanes(Face? refFace)
            {
                if (refFace == null)
                    return null;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, refFace) || FacesAreGeometricallySamePlane(f, refFace))
                        return f;
                }

                return null;
            }

            Face? graphConnected = null;
            if (graphEdges != null)
            {
                foreach (var ge in graphEdges)
                {
                    if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null)
                        graphConnected = ge.ConnectedFirstFaceA;
                    else if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null)
                        graphConnected = ge.ConnectedFirstFaceB;
                }
            }

            var largeFace = MatchInPlanes(graphConnected);
            if (largeFace != null)
            {
                double largeA = largeFace.GetArea();
                Face? bestSmall = null;
                double bestScore = double.MaxValue;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, largeFace) || FacesAreGeometricallySamePlane(f, largeFace))
                        continue;
                    if (f.GetArea() >= largeA * 0.92)
                        continue;

                    double d = FaceToFaceDistanceForInnerInnerPair(largeFace, f, node.Axis);
                    bool adjacent = FacesIntersect(largeFace, f);
                    double score = adjacent ? d : d + 0.5;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestSmall = f;
                    }
                }

                if (bestSmall != null)
                {
                    faceLarge = largeFace;
                    faceSmall = bestSmall;
                    return true;
                }
            }

            var byArea = planes.OrderBy(f => f.GetArea()).ToList();
            faceSmall = byArea[0];
            faceLarge = byArea[byArea.Count - 1];
            if (FacesAreGeometricallySamePlane(faceLarge, faceSmall))
            {
                if (byArea.Count < 2)
                    return false;
                faceLarge = byArea[byArea.Count - 1];
                faceSmall = byArea[byArea.Count - 2];
            }

            return faceLarge != null && faceSmall != null &&
                   !FacesAreGeometricallySamePlane(faceLarge, faceSmall);
        }

        static double GetInnerInnerPairMaxRepresentativeDistM(BendNode node)
        {
            double maxRepDist = InnerInnerPairDistFloorM;
            if (node.InnerCylinderFace != null &&
                TryGetCylinderData(node.InnerCylinderFace, out _, out _, out var innerRad) &&
                innerRad > 1e-9)
                maxRepDist = Math.Max(InnerInnerPairDistFloorM, innerRad * InnerInnerPairDistPerInnerRadius);
            return maxRepDist;
        }
        static bool ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
            BendNode node,
            Face currentOuterFirst,
            Face currentCandSourceInner,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            HashSet<string> dimensionedPairs)
        {
            if (node.InnerCylinderFace == null) return false;
            if (IsInnerCylinderAdjacentFirstLevel(node, currentOuterFirst)) return false;

            foreach (var fo in firstLevelFaces)
            {
                if (ReferenceEquals(fo, currentOuterFirst)) continue;
                if (IsInnerCylinderAdjacentFirstLevel(node, fo)) continue;

                foreach (var item in secondaryFaces)
                {
                    if (ReferenceEquals(item.sourceFirstFace, fo)) continue;

                    var pk = GetFacePairKey(fo, item.face, item.level);
                    if (!dimensionedPairs.Contains(pk)) continue;

                    var arcK = GetFacePairKey(node.InnerCylinderFace, item.face, InnerArcPointSecondaryDedupeLevel);
                    if (dimensionedPairs.Contains(arcK)) continue;

                    if (!ReferenceEquals(item.sourceFirstFace, currentCandSourceInner))
                        return true;
                }
            }

            return false;
        }

        static double[]? GetFaceRepresentativePoint(Face face)
        {
            if (TryGetFaceInteriorPoint(face, out var interior) && interior != null)
                return interior;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var v = (Vertex)e.GetStartVertex();
                if (v == null) continue;
                var pt = (double[])v.GetPoint();
                if (pt != null && pt.Length >= 3) return new[] { pt[0], pt[1], pt[2] };
            }

            return null;
        }

        static double Distance3D(double[] a, double[] b)
        {
            var dx = a[0] - b[0];
            var dy = a[1] - b[1];
            var dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>视图草图平面内两点距（工程图点—点尺寸与 SW 实测一致）。</summary>
        static double DistanceSketchPlane2D(double[] skA, double[] skB)
        {
            var dx = skA[0] - skB[0];
            var dy = skA[1] - skB[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }
        static int CollectFirstLevelFacesFromCylinder(Face cylFace, double[] axis, List<Face> firstLevelFaces, List<Face>? sourceFacesCollector = null)
        {
            int parallelCount = 0;
            foreach (Edge e in (object[])cylFace.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                if (!IsParallel(edgeDir, axis)) continue;

                parallelCount++;
                foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                {
                    if (f == cylFace) continue;
                    if (IsFaceBelowBendDimMinArea(f))
                        continue;
                    if (!firstLevelFaces.Contains(f))
                        firstLevelFaces.Add(f);

                    if (sourceFacesCollector != null && !sourceFacesCollector.Contains(f))
                        sourceFacesCollector.Add(f);
                }
            }
            return parallelCount;
        }

        static bool IsParallel(double[] a, double[] b)
        {
            double dot = Math.Abs(a[0] * b[0] + a[1] * b[1] + a[2] * b[2]);
            double ma = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            double mb = Math.Sqrt(b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
            return Math.Abs(dot - ma * mb) < 0.001;
        }
        static bool IsEdgeParallelToBendAxis(Edge? edge, double[]? axis)
        {
            if (edge == null || axis == null)
                return false;
            var c = (Curve)edge.GetCurve();
            if (c == null || !c.IsLine())
                return false;
            var lineParams = (double[])c.LineParams;
            var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
            return IsParallel(edgeDir, axis);
        }

        static List<Edge> FilterEdgesNotParallelToBendAxis(IEnumerable<Edge> edges, double[]? axis)
        {
            if (axis == null)
                return edges.Where(e => e != null).ToList();
            return edges.Where(e => e != null && !IsEdgeParallelToBendAxis(e, axis)).ToList();
        }
        /// <summary>
        /// 模型方向右乘 ModelToView 3×3 旋转（与 SW MathPoint.MultiplyTransform 一致：行向量 × 矩阵行存储）。
        /// 视图15 例：模型 X→视图 Z，Y→X，Z→-Y。
        /// </summary>
        static bool TryTransformModelDirectionToViewSpace(
            double[] modelDir,
            double[] modelToViewArrayData,
            out double[] viewDir)
        {
            viewDir = Array.Empty<double>();
            if (modelDir == null || modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;

            viewDir = new[]
            {
                modelToViewArrayData[0] * modelDir[0] + modelToViewArrayData[3] * modelDir[1] +
                modelToViewArrayData[6] * modelDir[2],
                modelToViewArrayData[1] * modelDir[0] + modelToViewArrayData[4] * modelDir[1] +
                modelToViewArrayData[7] * modelDir[2],
                modelToViewArrayData[2] * modelDir[0] + modelToViewArrayData[5] * modelDir[1] +
                modelToViewArrayData[8] * modelDir[2]
            };
            return true;
        }

        /// <summary>
        /// 折弯圆柱轴经 ModelToView 旋转后视图空间 |Z|/|V|≈1（轴垂直于图面），
        /// ⊥ 折弯轴棱在图纸上表现为轮廓边线，用于一级—二级台阶线—线。
        /// </summary>
        static bool IsBendAxisPerpendicularToDrawingViewPlane(
            double[] bendAxis,
            double[] modelToViewArrayData,
            string? logContext = null)
        {
            if (!TryTransformModelDirectionToViewSpace(bendAxis, modelToViewArrayData, out var axisView))
            {
                if (logContext != null)
                    BendDimLogVerbose(
                        $"[benddim 轴—视图] {logContext}：输入无效 " +
                        $"bendAxis={(bendAxis == null ? "null" : "ok")} xformLen={modelToViewArrayData?.Length ?? 0}");
                return false;
            }

            double viewLen = Math.Sqrt(
                axisView[0] * axisView[0] + axisView[1] * axisView[1] + axisView[2] * axisView[2]);
            if (viewLen < 1e-12)
            {
                if (logContext != null)
                    BendDimLogVerbose($"[benddim 轴—视图] {logContext}：折弯轴变换后长度为零");
                return false;
            }

            double absCosViewZ = Math.Abs(axisView[2]) / viewLen;
            bool alongViewNormal = absCosViewZ > 0.999;
            if (!alongViewNormal && logContext != null)
            {
                double angleDeg = Math.Acos(Math.Min(1.0, absCosViewZ)) * 180.0 / Math.PI;
                BendDimLogVerbose(
                    $"[benddim 轴—视图] {logContext}：圆柱轴未垂直于视图平面 " +
                    $"(视图空间 |Z|/|V|={absCosViewZ:F6}，与视图法向夹角≈{angleDeg:F2}°；要求 |Z|/|V|>0.999)");
                BendDimLogVerbose(
                    $"  折弯轴(模型) [{bendAxis[0]:F6}, {bendAxis[1]:F6}, {bendAxis[2]:F6}]");
                BendDimLogVerbose(
                    $"  → 视图空间 [{axisView[0]:F6}, {axisView[1]:F6}, {axisView[2]:F6}] " +
                    $"(ModelToView 右乘 3×3)");
            }

            return alongViewNormal;
        }

        /// <summary>模型空间视图法向：右乘后映射到视图 +Z 的单位方向（±模型主轴之一）。</summary>
        static bool TryGetDrawingViewPlaneUnitNormal(double[]? modelToViewArrayData, out double[]? unitNormal)
        {
            unitNormal = null;
            if (modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;

            double zx = Math.Abs(modelToViewArrayData[2]);
            double zy = Math.Abs(modelToViewArrayData[5]);
            double zz = Math.Abs(modelToViewArrayData[8]);
            double[] raw;
            if (zx >= zy && zx >= zz && zx > 1e-12)
                raw = new[] { Math.Sign(modelToViewArrayData[2]), 0.0, 0.0 };
            else if (zy >= zz && zy > 1e-12)
                raw = new[] { 0.0, Math.Sign(modelToViewArrayData[5]), 0.0 };
            else if (zz > 1e-12)
                raw = new[] { 0.0, 0.0, Math.Sign(modelToViewArrayData[8]) };
            else
                return false;

            unitNormal = NormalizeVector3(raw);
            return unitNormal != null;
        }

        static double EdgeDirectionAbsCosViewNormal(double[] edgeDir, double[]? viewPlaneUnitNormal)
        {
            if (viewPlaneUnitNormal == null) return 0.5;
            var u = NormalizeVector3(edgeDir);
            if (u == null) return 1.0;
            return Math.Abs(u[0] * viewPlaneUnitNormal[0] + u[1] * viewPlaneUnitNormal[1] + u[2] * viewPlaneUnitNormal[2]);
        }

        static double[]? TryGetViewPlaneNormal(double[]? xformData)
        {
            TryGetDrawingViewPlaneUnitNormal(xformData, out var n);
            return n;
        }

        static double[]? NormalizeVector3(double[] v)
        {
            double m = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (m < 1e-12) return null;
            return new[] { v[0] / m, v[1] / m, v[2] / m };
        }
        /// <summary>棱两端点在图纸上的投影方向（归一化）与投影跨度；圆棱取弦投影。</summary>
        static bool TryGetEdgeSheetSpanDirection2D(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double dirX,
            out double dirY,
            out double sheetLenM)
        {
            dirX = dirY = 0;
            sheetLenM = 0;
            if (!TryGetEdgeSpanEndpointsModel(edge, out var p0, out var p1, out _))
                return false;
            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;
            double dx = x1 - x0;
            double dy = y1 - y0;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12)
                return false;
            dirX = dx / len;
            dirY = dy / len;
            sheetLenM = len;
            return true;
        }

        /// <summary>
        /// 非直线棱（端部圆弧）在图纸上的投影是否近似直线：采样点对弦的最大偏离。
        /// 折弯端部圆弧所在平面包含折弯轴（轴⊥图面），投影即弦；圆头折边由此获得直线轮廓边。
        /// </summary>
        static bool TryGetEdgeSheetProjectionStraightnessM(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double sheetLenM,
            out double maxDevM)
        {
            sheetLenM = 0;
            maxDevM = 0;
            var c = (Curve)edge.GetCurve();
            if (c == null)
                return false;
            if (c.IsLine())
                return TryGetEdgeSheetSpanDirection2D(swApp, view, edge, out _, out _, out sheetLenM);

            if (!TryGetEdgeSheetSpanDirection2D(swApp, view, edge, out var ux, out var uy, out sheetLenM))
                return false;
            if (sheetLenM < 1e-12)
                return false;
            if (!TryGetEdgeSpanEndpointsModel(edge, out var p0, out _, out _) ||
                !TryModelPointToSheetXY(swApp, view, p0, out var ax, out var ay))
                return false;

            c.GetEndParams(out var t0, out var t1, out _, out _);
            const int samples = 9;
            for (int i = 1; i < samples; i++)
            {
                double t = t0 + (t1 - t0) * i / (samples - 1);
                if (!TryCurveEvaluatePoint3D(c, t, out var pt) || pt == null ||
                    !TryModelPointToSheetXY(swApp, view, pt, out var sx, out var sy))
                    continue;
                double rx = sx - ax;
                double ry = sy - ay;
                double cross = Math.Abs(rx * uy - ry * ux);
                if (cross > maxDevM)
                    maxDevM = cross;
            }

            return true;
        }

        static List<Edge> GetEdgesForInnerInnerDimension(
            Face face,
            double[] axis,
            string faceLevel,
            ISldWorks swApp = null,
            View view = null)
        {
            var candidates = new List<(Edge edge, double len, double absCos, bool visible)>();
            var axisU = NormalizeVector3(axis);
            if (axisU == null)
                return GetEdgesForDimension(face, axis, faceLevel, false, swApp, view);

            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;
                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                var edgeU = NormalizeVector3(edgeDir);
                if (edgeU == null) continue;

                double absCos = Math.Abs(edgeU[0] * axisU[0] + edgeU[1] * axisU[1] + edgeU[2] * axisU[2]);
                if (absCos > InnerInnerEdgeMaxAbsCosAxis)
                    continue;

                c.GetEndParams(out var t0, out var t1, out _, out _);
                double len = Math.Abs(t1 - t0);
                if (len < InnerInnerMinEdgeLengthM)
                    continue;
                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                candidates.Add((e, len, absCos, vis));
            }

            if (rankByVisibility)
            {
                candidates.Sort((a, b) =>
                {
                    if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }
            else
            {
                candidates.Sort((a, b) =>
                {
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            foreach (var item in candidates)
                BendDimLogVerbose($"  {label}候选标注边(内一级面间·与轴非平行优先)，长度: {item.len * 1000:F2} mm");

            if (candidates.Count == 0 && rankByVisibility)
            {
                // 圆弧轮廓回退：端部圆弧（圆头折边）在图纸上投影为直线轮廓，可作非90°角度轮廓边
                var arcCandidates = new List<(Edge edge, double len, double absCos, bool visible)>();
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (c == null || c.IsLine()) continue;
                    if (!TryGetEdgeSheetProjectionStraightnessM(swApp, view, e, out var sheetLenM, out var maxDevM))
                        continue;
                    if (sheetLenM < InnerInnerMinEdgeLengthM || maxDevM > InnerInnerArcProjectionMaxDevM)
                        continue;
                    bool vis = FindVisibleEdge(swApp, view, e) != null;
                    arcCandidates.Add((e, sheetLenM, 0.5, vis));
                }

                if (arcCandidates.Count > 0)
                {
                    arcCandidates.Sort((a, b) =>
                    {
                        if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                        return b.len.CompareTo(a.len);
                    });
                    Console.WriteLine($"  {label}圆弧轮廓边回退（图纸投影直线），共 {arcCandidates.Count} 条");
                    candidates.AddRange(arcCandidates);
                }
            }

            if (candidates.Count == 0)
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine()) continue;
                    c.GetEndParams(out var t0, out var t1, out _, out _);
                    double len = Math.Abs(t1 - t0);
                    if (len < InnerInnerMinEdgeLengthM)
                        continue;
                    bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                    candidates.Add((e, len, 1.0, vis));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) =>
                    {
                        if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                        return b.len.CompareTo(a.len);
                    });
                    Console.WriteLine($"  {label}与轴平行棱回退，共 {candidates.Count} 条");
                }
            }

            if (candidates.Count == 0)
                Console.WriteLine($"  {label}未找到与折弯轴线足够偏离的直边");

            return candidates.Select(x => x.edge).ToList();
        }

        static double PointToAxisDistance(double[] point, double[] axisCenter, double[] axisDir)
        {
            // 计算点到轴线的距离
            // 向量从轴线中心指向点
            double[] v = { point[0] - axisCenter[0], point[1] - axisCenter[1], point[2] - axisCenter[2] };
            
            // 投影到轴线方向
            double dot = v[0] * axisDir[0] + v[1] * axisDir[1] + v[2] * axisDir[2];
            double axisLen = Math.Sqrt(axisDir[0] * axisDir[0] + axisDir[1] * axisDir[1] + axisDir[2] * axisDir[2]);
            double proj = dot / axisLen;
            
            // 投影点
            double[] projPoint = {
                axisCenter[0] + proj * axisDir[0] / axisLen,
                axisCenter[1] + proj * axisDir[1] / axisLen,
                axisCenter[2] + proj * axisDir[2] / axisLen
            };
            
            // 距离
            double dx = point[0] - projPoint[0];
            double dy = point[1] - projPoint[1];
            double dz = point[2] - projPoint[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        static bool TryGetCylinderData(Face face, out double[] center, out double[] axis, out double radius)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;

            if (face == null) return false;

            var s = (Surface)face.GetSurface();
            if (s == null || !s.IsCylinder()) return false;

            var p = (double[])s.CylinderParams;
            if (p == null || p.Length < 7) return false;

            center = new[] { p[0], p[1], p[2] };
            axis = new[] { p[3], p[4], p[5] };
            radius = p[6];
            return true;
        }
    }
}