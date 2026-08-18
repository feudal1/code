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
static int ProcessBendNode(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> allBendNodes,
            List<BendEdge> graphEdges,
            BendNode node,
            int nodeIndex,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            BendDimThrowIfCancelRequested("节点内");

            var nodeInternalLineLineCtx = new BendDimNodeInternalLineLineContext
            {
                Node = node,
                NodeIndex = nodeIndex,
                BendCenter = node.Center,
                InterNodeUsedOuterFirstByNode = interNodeUsedOuterFirstByNode,
                InterNodeFaceReservations = interNodeFaceReservations
            };

            var axis = node.Axis;
            if (axis == null) return 0;
            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            if (!IsBendAxisPerpendicularToDrawingViewPlane(axis, xformData, nodeCtx))
            {
                AddReason(reasonStats, "跳过_圆柱轴不垂直于视图平面", nodeCtx);
                return 0;
            }

            using (BendDimSelectByRayVisualScope.Push(nodeIndex))
            {
            var firstLevelFaces = node.FirstLevelFaces;
            var secondaryFaces = GetSecondaryFacesForNodeDimension(node, nodeIndex, graphEdges, allBendNodes);

            // 6. 为每个一级面找到对应的二级面并标注
            // 使用全局已标注面集合防止重复标注（跨折弯共享）
            int dimensionCount = 0;
            bool bend90Node = BendNodeIsAbout90Degrees(node);

            // 非约 90°：标注两个外一级面之间的折弯角度；内弧一级只作为后续拓扑辅助。
            if (!bend90Node)
            {
                var outerFirstFaces = GetNodeInternalOuterFirstHostFaces(node, nodeIndex, firstLevelFaces);
                if (outerFirstFaces.Count >= 2)
                {
                    var fa = outerFirstFaces[0];
                    var fb = outerFirstFaces[1];
                    if (fb.GetArea() > fa.GetArea())
                        (fa, fb) = (fb, fa);

                    BendDimLogVerbose(
                        $"[benddim 外一级面间] {nodeCtx}：{fa.GetArea() * 1000000:F2} mm² ↔ {fb.GetArea() * 1000000:F2} mm²（外一级面，标角度）");

                    ExitDrawingSketchIfActive(swModel);
                    dimensionCount += TryDimensionNodeInnerInnerFirstLevelPair(
                        swApp, swModel, view, xformData, node, fa, fb, axis, ref textStaggerM, nodeCtx,
                        reasonStats, dimensionedPairs, out _);
                }
                else
                {
                    AddReason(reasonStats, "节点内外一级面间_无法解析配对", nodeCtx);
                    Console.WriteLine($"[benddim 外一级面间] {nodeCtx}：外一级面少于两个，跳过角度标注");
                }
            }

            // 非约 90°：先外三级（台阶距），再内弧—二级斜棱（跳过贴弧/板厚法向距的二级面）
            if (!bend90Node)
            {
                dimensionCount += ProcessBendNodeNon90InnerArcToOuterTertiary(
                    swApp, swModel, view, xformData, allBendNodes, graphEdges, node, nodeIndex,
                    ref textStaggerM, dimensionedPairs, reasonStats);
                dimensionCount += ProcessBendNodeNon90InnerFirstSecondary(
                    swApp, swModel, view, xformData, allBendNodes, graphEdges, node, nodeIndex,
                    ref textStaggerM, dimensionedPairs, reasonStats);
                return dimensionCount;
            }

            // 约 90°：本折弯外圆柱一级 ↔ 另一侧二级台阶面（~20 mm；优先图边共用外一级）

            int innerFirstSecondaryCountBefore = dimensionCount;

            var outerFirstForNodeDim = GetNodeInternalOuterFirstHostFaces(node, nodeIndex, firstLevelFaces);

            foreach (var firstFace in outerFirstForNodeDim)
            {
                BendDimThrowIfCancelRequested("节点内一级面");

                ExitDrawingSketchIfActive(swModel);

                var candidates = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
                int diagScanned = 0;
                int diagTooClose = 0;
                int diagTooFar = 0;
                int diagNotParallel = 0;
                int diagSameSide = 0;
                int diagInnerArcSubstitute = 0;
                double? diagNearestParallelDistMm = null;

                CollectCrossArcSecondaryCandidatesOnNode(
                    node, firstFace, axis, secondaryFaces, nodeCtx, dimensionedPairs, reasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel, ref diagSameSide,
                    ref diagInnerArcSubstitute, ref diagNearestParallelDistMm, ref candidates,
                    requireOppositeArcSource: true);

                candidates = candidates
                    .Where(c => !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                        nodeIndex, firstFace, c.dist,
                        interNodeUsedOuterFirstByNode, interNodeFaceReservations, c.secFace))
                    .ToList();

                if (candidates.Count == 0)
                {
                    bool capPlaced = false;
                    if (bend90Node &&
                        TrySelectFarthestPropagatedOppositeArcSecondary(
                            node, firstFace, secondaryFaces, out var farthestSec) &&
                        !IsNodeInternalNormalPositionPairPlaced(nodeIndex, firstFace, farthestSec.face) &&
                        !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                            nodeIndex, firstFace,
                            FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, farthestSec.face))
                    {
                        nodeInternalLineLineCtx.OuterFirstFace = firstFace;
                        nodeInternalLineLineCtx.ExpectedFaceDistM = GetNodeInternalAnnotationDistM(
                            firstFace, farthestSec.face,
                            FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                            axis);
                        if (TryAddCrossFaceSketchLineLineDimension(
                                swApp, swModel, view, firstFace, farthestSec.face, axis, ref textStaggerM,
                                out _, skipGlobalMeasureDedup: true, logTag: "一级—二级·草图线—线",
                                nodeInternalCtx: nodeInternalLineLineCtx))
                        {
                            dimensionCount++;
                            capPlaced = true;
                            Console.WriteLine(
                                $"一级—二级配对成功：草图线—线（外一级 {firstFace.GetArea() * 1000000:F2} mm² ↔ 二级 {farthestSec.face.GetArea() * 1000000:F2} mm² · 面距最大）");
                            AddReason(reasonStats, "一级—二级_配对成功_草图线线", nodeCtx);
                        }
                    }

                    if (!capPlaced)
                    {
                        LogCrossArcNoCandidateDiagnostics(
                            node, firstFace, axis, secondaryFaces, nodeCtx,
                            diagScanned, diagTooClose, diagTooFar, diagNotParallel, diagSameSide,
                            diagInnerArcSubstitute, diagNearestParallelDistMm);
                        AddReason(reasonStats, "三级面_无另一侧候选", nodeCtx);
                    }

                    continue;
                }

                candidates = FilterNodeInternalFirstSecondaryCandidates(
                    node, firstFace, secondaryFaces, candidates);
                if (candidates.Count == 0)
                {
                    bool lineLineFromFilter = false;
                    if (bend90Node &&
                        TrySelectFarthestPropagatedOppositeArcSecondary(
                            node, firstFace, secondaryFaces, out var farthestSec))
                    {
                        var pairKey = GetFacePairKey(firstFace, farthestSec.face, CrossArcFirstSecondaryLevel);
                        if (!dimensionedPairs.Contains(pairKey) &&
                            !IsNodeInternalNormalPositionPairPlaced(nodeIndex, firstFace, farthestSec.face) &&
                            !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                                nodeIndex, firstFace,
                                FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                                interNodeUsedOuterFirstByNode, interNodeFaceReservations, farthestSec.face))
                        {
                            nodeInternalLineLineCtx.OuterFirstFace = firstFace;
                            nodeInternalLineLineCtx.ExpectedFaceDistM = GetNodeInternalAnnotationDistM(
                                firstFace, farthestSec.face,
                                FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                                axis);
                            if (TryAddCrossFaceSketchLineLineDimension(
                                    swApp, swModel, view, firstFace, farthestSec.face, axis, ref textStaggerM,
                                    out _, skipGlobalMeasureDedup: true, logTag: "一级—二级·草图线—线",
                                    nodeInternalCtx: nodeInternalLineLineCtx))
                            {
                                dimensionedPairs.Add(pairKey);
                                dimensionCount++;
                                lineLineFromFilter = true;
                                Console.WriteLine(
                                    $"一级—二级配对成功：草图线—线（BREP 候选已滤空，外一级 {FormatOuterFirstFaceAreaMm2(firstFace)} mm² ↔ 二级 {FormatOuterFirstFaceAreaMm2(farthestSec.face)} mm² · 面距最大）");
                                AddReason(reasonStats, "一级—二级_配对成功_草图线线", nodeCtx);
                            }
                        }
                    }

                    if (!lineLineFromFilter)
                    {
                        LogCrossArcNoCandidateDiagnostics(
                            node, firstFace, axis, secondaryFaces, nodeCtx,
                            diagScanned, diagTooClose, diagTooFar, diagNotParallel, diagSameSide,
                            diagInnerArcSubstitute, diagNearestParallelDistMm);
                        AddReason(reasonStats, "一级—二级_无传播台阶候选", nodeCtx);
                    }

                    continue;
                }

                candidates = FilterCrossArcSecondariesByStepBand(firstFace, candidates);
                candidates = KeepOnlyFarthestCrossArcSecondaryCandidate(node, firstFace, axis, candidates);
                SortCrossArcTertiaryCandidates(node, firstFace, secondaryFaces, candidates);

                bool placed = false;
                string? lastBlockReason = null;
                foreach (var cand in candidates)
                {
                    BendDimThrowIfCancelRequested("节点内候选面");

                    if (IsNodeInternalNormalPositionPairPlaced(nodeIndex, firstFace, cand.secFace))
                    {
                        lastBlockReason = "同法向位置面在同轴折弯已标注";
                        AddReason(reasonStats, "三级面_跳过同轴法向位置已标", nodeCtx);
                        continue;
                    }

                    if (ShouldSkipNodeInternalShorterThanInterNodeReservation(
                            nodeIndex, firstFace, cand.dist,
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, cand.secFace))
                    {
                        lastBlockReason = DescribeInterNodeReservationSkipReason(
                            nodeIndex, firstFace, cand.dist, interNodeFaceReservations, cand.secFace)
                            ?? "节点间占用面距内";
                        AddReason(reasonStats, "一级—二级_跳过节点间占用面距内", nodeCtx);
                        BendDimLogVerbose(
                            $"[benddim 一级—二级跳过] {nodeCtx} · {lastBlockReason}");
                        continue;
                    }

                    ExitDrawingSketchIfActive(swModel);
                    BendDimLogVerbose(
                        $"三级面配对尝试：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ 三级面 {cand.secFace.GetArea() * 1000000:F2} mm^2, 面距 = {cand.dist * 1000:F2} mm（法向位置）");

                    double annExpectedDistM = bend90Node
                        ? GetNodeInternalAnnotationDistM(firstFace, cand.secFace, cand.dist, axis)
                        : GetNodeInternalBrepGateDistM(firstFace, cand.secFace, cand.dist);
                    bool allowEdgeOnInView = bend90Node || BendNodeAllowsInnerArcCenterSketchDimensions(node);
                    var edgeCandidates1 = CollectOuterFirstParallelFaceNonParallelEdges(
                        node, firstFace, axis, swApp, view, allowEdgeOnInView,
                        includeParallelSiblingOuterFirstFaces: bend90Node);
                    var edgeCandidates2 = GetEdgesForDimension(
                        cand.secFace, axis, cand.level, false, swApp, view, allowEdgeOnInView);
                    LogExcludedSharedEdgesBetweenFaces(
                        swApp, view, firstFace, cand.secFace, edgeCandidates1, edgeCandidates2);
                    bool parallelOk =
                        ArePlanesParallelWithinTolerance(firstFace, cand.secFace, ParallelPlaneToleranceDeg);
                    bool bend90 = BendNodeIsAbout90Degrees(node);
                    bool stepBandOpposite = IsCrossArcOppositeSecondarySource(node, firstFace, cand.sourceFirstFace) &&
                        (parallelOk ? IsNodeInternalPrimarySecondaryStepDistM(cand.dist) : true);

                    double measureDedupeCheckM = annExpectedDistM > 1e-6 ? annExpectedDistM : cand.dist;
                    if (IsMeasureValueBucketOccupied(measureDedupeCheckM))
                    {
                        lastBlockReason = $"同测量值{measureDedupeCheckM * 1000:F1}mm本命令已建尺寸";
                        AddReason(reasonStats, "三级面_跳过同测量值已标", nodeCtx);
                        continue;
                    }

                    // 约 90°：优先外一级⊥棱 SelectByRay（实测≈40 mm）；勿标 BREP 内一级面距≈37 mm
                    if (bend90 && stepBandOpposite)
                    {
                        BendDimSelectByRayVisualScope.SetLogTag("一级—二级·外一级⊥棱中点SelectByRay");
                        if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, firstFace, edgeCandidates1, cand.secFace, edgeCandidates2,
                            annExpectedDistM, ref textStaggerM, out var outerPerpRayFail,
                            skipGlobalMeasureDedup: false, bendAxis: axis, allowParallelPlaneFallback: false,
                            logTag: "一级—二级·外一级⊥棱中点SelectByRay"))
                    {
                        dimensionedPairs.Add(cand.pairKey);
                        dimensionCount++;
                        placed = true;
                        RecordNodeInternalNormalPositionPair(nodeIndex, firstFace, cand.secFace);
                        Console.WriteLine(
                            $"三级面配对成功：外一级⊥棱中点 SelectByRay（面距 {cand.dist * 1000:F2} mm）");
                        AddReason(reasonStats, "三级面_配对成功_外一级⊥棱SelectByRay", nodeCtx);
                        break;
                    }
                    }

                    bool propagatedLineLineTried = false;
                    if (bend90Node && parallelOk &&
                        IsNodeInternalPropagatedStepCandidate(
                            node, firstFace, cand.secFace, cand.sourceFirstFace, secondaryFaces))
                    {
                        propagatedLineLineTried = true;
                        nodeInternalLineLineCtx.OuterFirstFace = firstFace;
                        nodeInternalLineLineCtx.ExpectedFaceDistM = annExpectedDistM > 1e-6
                            ? annExpectedDistM
                            : double.NaN;
                        if (TryAddCrossFaceSketchLineLineDimension(
                                swApp, swModel, view, firstFace, cand.secFace, node.Axis, ref textStaggerM,
                                out var capFail, skipGlobalMeasureDedup: true, logTag: "一级—二级·草图线—线",
                                nodeInternalCtx: nodeInternalLineLineCtx))
                        {
                            dimensionedPairs.Add(cand.pairKey);
                            dimensionCount++;
                            placed = true;
                            RecordNodeInternalNormalPositionPair(nodeIndex, firstFace, cand.secFace);
                            Console.WriteLine(
                                $"一级—二级配对成功：草图线—线（传播台阶面 {FormatOuterFirstFaceAreaMm2(cand.secFace)} mm²）");
                            AddReason(reasonStats, "一级—二级_配对成功_草图线线", nodeCtx);
                            break;
                        }

                        if (!string.IsNullOrEmpty(capFail))
                            lastBlockReason = capFail;
                    }

                    // 标注 - 一级面 + 匹配二级面；仅用各面上非公共棱（交界棱与面距无关，易误拾取）
                    // 约 90° 节点内一级—二级：须保留视图中边线化的短台阶棱（如 1.8mm），否则二级「可见：无」只能走易错的 SelectByRay。
                    bool useParallelPointDimPath = parallelOk || (bend90 && stepBandOpposite);

                    string? planePtEarlyFail = null;
                    if (bend90 && parallelOk && useParallelPointDimPath && !propagatedLineLineTried &&
                        TryAdd90NodeInternalFirstSecondaryParallelDimension(
                            swApp, swModel, view, firstFace, cand.secFace, cand.dist, node.Axis,
                            ref textStaggerM, out planePtEarlyFail, nodeInternalLineLineCtx, cand.sourceFirstFace))
                    {
                        dimensionedPairs.Add(cand.pairKey);
                        dimensionCount++;
                        placed = true;
                        RecordNodeInternalNormalPositionPair(nodeIndex, firstFace, cand.secFace);
                        Console.WriteLine(
                            $"一级—二级配对成功：草图线—线（面距 {cand.dist * 1000:F2} mm 仅作候选排序）");
                        AddReason(reasonStats, "一级—二级_配对成功_草图线线", nodeCtx);
                        break;
                    }

                    if (bend90 && parallelOk && useParallelPointDimPath && !propagatedLineLineTried &&
                        !string.IsNullOrEmpty(planePtEarlyFail))
                        lastBlockReason = planePtEarlyFail;

                    string? ptOnlyFail = null;
                    if (edgeCandidates2.Count == 0)
                    {
                        if (!bend90 && allowEdgeOnInView &&
                            TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                ref textStaggerM, dimensionedPairs, out ptOnlyFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine("节点内配对成功：二级无直边棱，已用两面代表点画点标注（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                            break;
                        }

                        Console.WriteLine($"[{cand.level}] 未找到不平行于轴线的直边，按规则跳过该候选");
                        lastBlockReason = ptOnlyFail ?? "二级面无可用直边";
                        AddReason(reasonStats, "节点内_二级面无可用直边", nodeCtx);
                        continue;
                    }

                    // 一级—二级：90° 仅边—边（两面须平行）；非 90° 不平行时优先两面画点，再试内弧—非边线棱。
                    if (!parallelOk)
                    {
                        if (bend90 && !stepBandOpposite)
                        {
                            lastBlockReason = "折弯角约90°一级二级不平行跳过";
                            AddReason(reasonStats, "节点内_90度_一级二级不平行跳过", nodeCtx);
                            continue;
                        }

                        if (!bend90)
                        {
                            lastBlockReason = "一级二级不平行_跳过边边直接标注";
                            Console.WriteLine(
                                "两面不平行：一级—二级跳过边—边（非90°优先两面代表点画点，再试内弧—非边线棱）");

                            if (TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                    swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                    ref textStaggerM, dimensionedPairs, out var facePtFail))
                            {
                                dimensionCount++;
                                placed = true;
                                Console.WriteLine("节点内配对成功：已用两面代表点画点标注（非90°·两面不平行）");
                                AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                                break;
                            }

                            if (TryNodeInnerFirstSecondaryInnerArcPointDimension(
                                    swApp, swModel, view, node, nodeIndex, firstFace, cand,
                                    edgeCandidates2, xformData, ref textStaggerM, dimensionedPairs,
                                    firstLevelFaces, secondaryFaces, out var ptFailReason))
                            {
                                dimensionCount++;
                                placed = true;
                                Console.WriteLine(
                                    "节点内配对成功：面点画点失败后已用内弧中心与非边线二级棱标注（非90°）");
                                AddReason(reasonStats, "节点内_配对成功_内弧中心二级边", nodeCtx);
                                break;
                            }

                            Console.WriteLine($"两面不平行，面点/内弧标注均未成功：{facePtFail ?? ptFailReason}");
                            lastBlockReason = facePtFail ?? ptFailReason;
                            if (ptFailReason == "内弧点二级本命令已尝试过")
                                AddReason(reasonStats, "节点内_跳过内弧点二级已尝试", nodeCtx);
                            else if (ptFailReason == "二级面候选边在视图中均不可见" || ptFailReason == "二级无非边线棱可配内弧点")
                                AddReason(reasonStats, "节点内_不平行_二级边不可见", nodeCtx);
                            else if (ptFailReason == "内弧中点二级已标注")
                                AddReason(reasonStats, "节点内_跳过内弧中点二级已标注", nodeCtx);
                            else if (ptFailReason == "镜像侧已边边一级二级跳过内弧对侧二级")
                                AddReason(reasonStats, "节点内_跳过镜像内弧对侧已边边一级二级", nodeCtx);
                            else
                                AddReason(reasonStats, $"节点内_不平行_面点或内弧失败({lastBlockReason})", nodeCtx);
                            continue;
                        }

                        // 约 90° 且 stepBandOpposite：外一级⊥棱已在上方试过，继续边—边 / 线—线
                    }

                    string? edgeFailPar = null;
                    bool usedSketchFallback = false;
                    if (!TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                            swApp, swModel, view, firstFace, cand.secFace,
                            edgeCandidates1, edgeCandidates2, ref textStaggerM, out edgeFailPar,
                            out usedSketchFallback,
                            allowHiddenPrimaryEdgeSketchFallback: true,
                            nodeForCoplanarLevel1: node,
                            allowEdgeOnInView: allowEdgeOnInView,
                            innerFirstToSecondaryPair: true,
                            overrideExpectedFaceDistM: annExpectedDistM,
                            skipGlobalMeasureDedup: true))
                    {
                        Console.WriteLine($"节点内 SelectByRay 回退未成功：{edgeFailPar}");
                        AddReason(reasonStats, $"节点内_SelectByRay回退失败({edgeFailPar})", nodeCtx);

                        string? arcPtFail = null;
                        string? facePtFbFail = null;
                        if (!bend90 &&
                            TryAdd90NodeInternalFirstSecondaryParallelDimension(
                                swApp, swModel, view, firstFace, cand.secFace, cand.dist, node.Axis,
                                ref textStaggerM, out facePtFbFail, nodeInternalLineLineCtx, cand.sourceFirstFace))
                        {
                            dimensionedPairs.Add(cand.pairKey);
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                $"一级—二级配对成功：边—边失败后已用平行面点—点（面距 {cand.dist * 1000:F2} mm）");
                            AddReason(reasonStats, "一级—二级_配对成功_平行面点", nodeCtx);
                            break;
                        }

                        if (BendNodeAllowsInnerArcCenterSketchDimensions(node) &&
                            TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                ref textStaggerM, dimensionedPairs, out facePtFbFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine("节点内配对成功：边—边失败后已用两面代表点画点（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                            break;
                        }

                        if (BendNodeAllowsInnerArcCenterSketchDimensions(node) &&
                            TryNodeInnerFirstSecondaryInnerArcPointDimension(
                                swApp, swModel, view, node, nodeIndex, firstFace, cand,
                                edgeCandidates2, xformData, ref textStaggerM, dimensionedPairs,
                                firstLevelFaces, secondaryFaces, out arcPtFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                "节点内配对成功：边—边/面点失败后已用内弧中心与非边线二级棱标注（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_内弧中心二级边", nodeCtx);
                            break;
                        }

                        if (facePtFbFail != null)
                            arcPtFail = facePtFbFail + (arcPtFail != null ? $"；{arcPtFail}" : "");

                        Console.WriteLine($"节点内两可见边标注未成功：{edgeFailPar}"
                            + (arcPtFail != null ? $"；内弧中心回退：{arcPtFail}" : ""));
                        lastBlockReason = edgeFailPar;
                        if (edgeFailPar == "一级面边不可见")
                            AddReason(reasonStats, "节点内_一级面边不可见", nodeCtx);
                        else if (edgeFailPar == "二级面边不可见")
                            AddReason(reasonStats, "节点内_二级面边不可见", nodeCtx);
                        else if (edgeFailPar == "两面夹角约90°不标注")
                            AddReason(reasonStats, "节点内_跳过两面夹角约90度", nodeCtx);
                        else if (edgeFailPar == "AddDimension2返回空")
                            AddReason(reasonStats, "节点内_AddDimension2返回空", nodeCtx);
                        else if (edgeFailPar == "尺寸放置点(图纸坐标)计算失败")
                            AddReason(reasonStats, "节点内_尺寸放置点计算失败", nodeCtx);
                        else
                            AddReason(reasonStats, $"节点内_边边标注失败({edgeFailPar})", nodeCtx);
                        if (arcPtFail != null)
                            AddReason(reasonStats, $"节点内_内弧中心二级边失败({arcPtFail})", nodeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(cand.pairKey);
                    dimensionCount++;
                    placed = true;
                    RecordNodeInternalNormalPositionPair(nodeIndex, firstFace, cand.secFace);
                    if (usedSketchFallback)
                    {
                        Console.WriteLine($"三级面配对成功：已用棱中点 SelectByRay 创建尺寸");
                        AddReason(reasonStats, "三级面_配对成功_SelectByRay", nodeCtx);
                    }
                    else
                    {
                        Console.WriteLine($"三级面配对成功：已创建尺寸");
                        AddReason(reasonStats, "三级面_配对成功", nodeCtx);
                    }

                    break;
                }

                if (!placed)
                {
                    Console.WriteLine($"一级—二级配对失败：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2，另一侧台阶面候选均不可标注");
                    var tail = lastBlockReason ?? (candidates.Count == 0 ? "无候选" : "未知");
                    AddReason(reasonStats, $"三级面_配对失败(全部候选未通过·末次:{tail})", nodeCtx);
                }
            }

            if (dimensionCount == innerFirstSecondaryCountBefore)
            {
                dimensionCount += TryPlaceNodeGraphComponentStepLineLine(
                    swApp, swModel, view, node, nodeIndex, axis, allBendNodes, graphEdges,
                    ref textStaggerM, nodeInternalLineLineCtx, dimensionedPairs, reasonStats, nodeCtx);
            }

            return dimensionCount;
            }
        }

        /// <summary>约 90°：本节点建图无二级时，用图连通分量内已知台阶二级对外一级试线—线（每节点最多 1 条）。</summary>
        static int TryPlaceNodeGraphComponentStepLineLine(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            int nodeIndex,
            double[]? axis,
            List<BendNode> allNodes,
            List<BendEdge> graphEdges,
            ref BendDimPerpStaggerState textStaggerM,
            BendDimNodeInternalLineLineContext ctx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            string nodeCtx)
        {
            if (axis == null || node.OuterFirstLevelFaces == null)
                return 0;

            var secondaries = GetSecondaryFacesForNodeDimension(node, nodeIndex, graphEdges, allNodes);
            if (secondaries.Count == 0)
                return 0;

            Face? bestOuter = null;
            Face? bestSec = null;
            double bestScore = double.MinValue;
            double bestStepM = 0;

            foreach (var outer in node.OuterFirstLevelFaces)
            {
                if (!IsNodeInternalOuterFirstHostFace(node, nodeIndex, outer))
                    continue;

                foreach (var item in secondaries)
                {
                    if (item.face == null)
                        continue;

                    double faceDist = GetCrossArcOuterToSecondaryFaceDistM(
                        outer, item.face, item.sourceFirstFace, axis);
                    if (faceDist < GetNodeInternalPrimarySecondaryMinDistM())
                        continue;

                    if (ShouldSkipNodeInternalShorterThanInterNodeReservation(
                            nodeIndex, outer, faceDist,
                            ctx.InterNodeUsedOuterFirstByNode, ctx.InterNodeFaceReservations, item.face))
                        continue;
                    if (!AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(node, outer, item.face))
                        continue;

                    bool stepLike = IsStepBandDistanceM(faceDist) ||
                                    IsCompactEndCapSecondaryFace(item.face) ||
                                    IsTypicalCrossArcStepSecondaryArea(item.face);
                    if (!stepLike)
                        continue;

                    if (faceDist > bestScore)
                    {
                        bestScore = faceDist;
                        bestOuter = outer;
                        bestSec = item.face;
                        bestStepM = faceDist;
                    }
                }
            }

            if (bestOuter == null || bestSec == null)
            {
                AddReason(reasonStats, "一级—二级_图分量无台阶配对", nodeCtx);
                return 0;
            }

            var pairKey = GetFacePairKey(bestOuter, bestSec, CrossArcFirstSecondaryLevel);
            if (dimensionedPairs.Contains(pairKey))
                return 0;

            ctx.OuterFirstFace = bestOuter;
            ctx.ExpectedFaceDistM = GetNodeInternalAnnotationDistM(bestOuter, bestSec, bestStepM, axis);
            if (!TryAddCrossFaceSketchLineLineDimension(
                    swApp, swModel, view, bestOuter, bestSec, axis, ref textStaggerM,
                    out var fail, skipGlobalMeasureDedup: true, logTag: "一级—二级·草图线—线",
                    nodeInternalCtx: ctx))
            {
                if (!string.IsNullOrEmpty(fail))
                    AddReason(reasonStats, $"一级—二级_图分量线线失败({fail})", nodeCtx);
                return 0;
            }

            dimensionedPairs.Add(pairKey);
            Console.WriteLine(
                $"一级—二级配对成功：图分量台阶线—线（{FormatOuterFirstFaceAreaMm2(bestOuter)} mm² ↔ {FormatOuterFirstFaceAreaMm2(bestSec)} mm²）");
            AddReason(reasonStats, "一级—二级_配对成功_图分量台阶线线", nodeCtx);
            return 1;
        }

        const string InterNodeInnerArcToNonSharedFaceDedupeLevel = "节点间内弧点非共边面";
        const string InterNodeInnerArcToNonSharedFaceLogTag = "节点间内弧点—非共边面";
        const string InterNodeMixedInnerArcToSecondaryDedupeLevel = "节点间混合内弧点—本折弯二级";
        const string InterNodeMixedInnerArcToOuterFirstDedupeLevel = "节点间混合内弧点—邻接非共用外一级";
        const string InterNodeMixedInnerArcToSecondaryLogTag = "节点间·混合边内弧点—本折弯二级";
        const string InterNodeMixedInnerArcToOuterFirstLogTag = "节点间·混合边内弧点—邻接非共用外一级";
        const string IntraNodeInnerArcToSecondaryLogTag = "节点内内弧点—二级面";
        const string IntraNodeInnerArcToOuterTertiaryLogTag = "节点内内弧点—外三级面";

        static bool IsGraphEdgeConnectedFace(Face? candidate, Face? connectedFace) =>
            candidate != null && connectedFace != null &&
            (IsSameFace(candidate, connectedFace) ||
             FacesAreGeometricallySamePlane(candidate, connectedFace));

        static double _mixedInterNodeLastPlacedMeasureM;

        static string GetGraphEdgeStandardInterNodeKey(int nodeA, int nodeB) =>
            $"节点间标准|{Math.Min(nodeA, nodeB)}|{Math.Max(nodeA, nodeB)}";

        static string GetGraphEdgeMixedInterNodeSecondaryKey(int nodeA, int nodeB) =>
            $"节点间混合|本折弯二级|{Math.Min(nodeA, nodeB)}|{Math.Max(nodeA, nodeB)}";

        static string GetGraphEdgeMixedInterNodeOuterFirstKey(int nodeA, int nodeB) =>
            $"节点间混合|邻接非共用外一级|{Math.Min(nodeA, nodeB)}|{Math.Max(nodeA, nodeB)}";

        static bool IsNon90FirstSecondaryArcDimensionLogTag(string logTag) =>
            logTag == IntraNodeInnerArcToSecondaryLogTag ||
            logTag == InterNodeMixedInnerArcToSecondaryLogTag;

        /// <summary>混合边内弧点—二级：仅排除贴弧/板厚量级与内圆柱相交，不假定台阶深。</summary>
        static bool IsViableMixedInterNodeInnerArcToSecondaryOpening(
            BendNode node, Face secFace, double arcPlaneDistM)
        {
            if (secFace == null || arcPlaneDistM <= 1e-6)
                return false;
            if (IsCompactEndCapSecondaryFace(secFace))
                return node.InnerCylinderFace == null || !FacesIntersect(secFace, node.InnerCylinderFace);
            if (IsPlateThicknessScaleDistanceM(arcPlaneDistM))
                return false;
            if (node.InnerCylinderFace != null && FacesIntersect(secFace, node.InnerCylinderFace))
                return false;
            return true;
        }

        /// <summary>二级面是否与约 90° 邻接折弯的一级面共面（如 9451 误作非 90° 侧二级）。</summary>
        static bool IsMixedEdgeFaceOnNeighborBend(Face? face, BendNode ninetyNode)
        {
            if (face == null)
                return false;
            foreach (var f in ninetyNode.FirstLevelFaces)
            {
                if (f == null)
                    continue;
                if (IsSameFace(face, f) || FacesAreGeometricallySamePlane(face, f))
                    return true;
            }

            return false;
        }

        /// <summary>混合边非 90° 侧：本折弯真实二级面（剔邻接 90° 一级面；含内弧一级邻面）。</summary>
        static List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>
            CollectMixedNon90LocalSecondaryFaces(
            BendNode non90Node,
            int non90Idx,
            BendNode ninetyNode,
            Face? connectedNon90Face)
        {
            var list = new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();

            void TryAdd(Face? secFace, Face? sourceFirst, string tag)
            {
                if (secFace == null || sourceFirst == null)
                    return;

                Surface surf;
                try
                {
                    surf = (Surface)secFace.GetSurface();
                }
                catch
                {
                    return;
                }

                if (!surf.IsPlane() && !surf.IsCylinder())
                    return;
                if (IsFaceBelowBendDimMinArea(secFace))
                    return;
                if (IsMixedEdgeFaceOnNeighborBend(secFace, ninetyNode))
                    return;
                if (list.Any(x => AreSameSecondaryFace(x.face, secFace)))
                    return;
                list.Add((secFace, tag, sourceFirst, null));
            }

            foreach (var item in non90Node.SecondaryFaces)
                TryAdd(item.face, item.sourceFirstFace, item.level);

            var axis = non90Node.Axis;
            if (axis == null)
                return list;

            foreach (var innerFirst in GetInnerArcFirstLevelFaces(non90Node, non90Idx, null))
            {
                if (connectedNon90Face != null &&
                    (IsSameFace(innerFirst, connectedNon90Face) ||
                     FacesAreGeometricallySamePlane(innerFirst, connectedNon90Face)))
                    continue;

                foreach (Edge e in (object[])innerFirst.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine())
                        continue;

                    var lineParams = (double[])c.LineParams;
                    var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                    if (!IsParallel(edgeDir, axis))
                        continue;

                    foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                    {
                        if (!TryResolveAdjacentSecondaryFace(innerFirst, adj, out var resolved) ||
                            resolved == null)
                            continue;
                        TryAdd(resolved, innerFirst,
                            SecondaryFaceLevelLabel(resolved) == "弧二级"
                                ? "内弧一级引出弧二级"
                                : "内弧一级引出二级");
                    }
                }
            }

            return list;
        }

        /// <summary>斜棱拾取：实测不应≈法向面距（相对关系，非固定尺寸带）。</summary>
        static bool IsSlantEdgePickNotNormalDistance(double measuredM, double planeNormalDistM)
        {
            if (planeNormalDistM <= 0.02 || measuredM <= 1e-6)
                return true;
            return !IsDimensionValuePlausible(measuredM, planeNormalDistM, out _);
        }

        /// <summary>
        /// 内弧—二级斜棱开口：实测在台阶带且明显≠法向距时，即使法向距很大（封盖面）也视为合法斜边开口。
        /// </summary>
        static bool IsValidInnerArcSlantOpeningMeasure(double measuredM, double planeNormalDistM) =>
            IsStepBandDistanceM(measuredM) &&
            IsSlantEdgePickNotNormalDistance(measuredM, planeNormalDistM);

        static void TryAddInterNodeParallelFacePairCandidates(
            List<(Face faceA, Face faceB, string pairKey, double dist)> pairCandidates,
            HashSet<string> dimensionedPairs,
            BendNode nodeA,
            Face faceA,
            Face? skipFaceA,
            BendNode nodeB,
            Face faceB,
            Face? skipFaceB,
            double[]? axisA,
            string pairLevel)
        {
            if (faceA == null || faceB == null || axisA == null)
                return;
            if (skipFaceA != null && IsSameFace(faceA, skipFaceA))
                return;
            if (skipFaceB != null && IsSameFace(faceB, skipFaceB))
                return;
            if (IsSameFace(faceA, faceB) || FacesIntersect(faceA, faceB))
                return;

            var pairKey = GetFacePairKey(faceA, faceB, pairLevel);
            if (dimensionedPairs.Contains(pairKey))
                return;
            if (pairCandidates.Any(c => c.pairKey == pairKey))
                return;

            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return;

            if (!AreInterNodeOuterFirstFacesOppositeArcRelativeSide(nodeA, faceA, nodeB, faceB))
                return;

            double dist = FaceToFaceDistanceInterNode(faceA, faceB, axisA);
            if (dist < 0.001)
                return;

            pairCandidates.Add((faceA, faceB, pairKey, dist));
        }

        /// <summary>
        /// 混合图边节点间：非 90° 内弧草图点 → 本折弯二级面，或 → 约 90° 邻接节点非共用外一级面。
        /// </summary>
        static int TryPlaceMixedInterNodeInnerArcDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode ninetyNode,
            BendNode non90Node,
            int ninetyIdx,
            int non90Idx,
            BendEdge edge,
            string edgeCtx,
            Face? connectedNinetyFace,
            Face? connectedNon90Face,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            List<BendNode> nodes,
            Dictionary<string, int> reasonStats)
        {
            if (non90Node.InnerCylinderFace == null || non90Node.Axis == null)
                return 0;

            if (!TryGetInnerBendArcMidpointModel(non90Node.InnerCylinderFace, out var arcModelM) ||
                arcModelM == null)
            {
                AddReason(reasonStats, "节点间混合内弧点_非约90侧无弧中点", edgeCtx);
                return 0;
            }

            Face? innerFirst = null;
            foreach (var f in non90Node.FirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (IsInnerArcFirstLevelFace(non90Node, f, non90Idx))
                {
                    innerFirst = f;
                    break;
                }
            }

            string? lastFail = null;
            int dimensionCount = 0;

            using (BendDimSelectByRayVisualScope.Push(-1, edgeCtx))
            {
            var orderedSecondary = CollectMixedNon90LocalSecondaryFaces(
                non90Node, non90Idx, ninetyNode, connectedNon90Face);
            orderedSecondary.Sort((a, b) =>
                CompareSecondaryFaceForInnerArcSlantOpening(a, b, arcModelM, orderedSecondary));
            BendDimLogVerbose(
                $"[benddim 节点间混合内弧点] {edgeCtx} · 阶段1 本折弯二级面 {orderedSecondary.Count} 个（已剔邻接90°一级）");

            bool hasTerminalSecondary =
                TryResolveInnerArcTerminalSecondaryFace(orderedSecondary, out _);

            foreach (var item in orderedSecondary)
            {
                var secFace = item.face;
                if (secFace == null || !((Surface)secFace.GetSurface()).IsPlane())
                    continue;

                if (hasTerminalSecondary && !IsInnerArcTerminalSecondaryFace(secFace, orderedSecondary))
                    continue;

                var pairKey = GetFacePairKey(
                    non90Node.InnerCylinderFace, secFace, InterNodeMixedInnerArcToSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                if (!TryPointToPlaneDistanceM(secFace, arcModelM, out var planeDist))
                    continue;
                if (!IsViableMixedInterNodeInnerArcToSecondaryOpening(non90Node, secFace, planeDist))
                    continue;

                double secArea = GetFaceAreaMm2(secFace);
                BendDimLogVerbose(
                    $"[benddim 节点间混合内弧点—二级] {edgeCtx} · 二级 {secArea:F2} mm² · 来源{GetFaceAreaMm2(item.sourceFirstFace):F2} · 法向距≈{planeDist * 1000:F1} mm");

                if (TryAddInnerArcSketchPointToPlaneFacePoint(
                        swApp, swModel, view, arcModelM, innerFirst, secFace, planeDist, non90Node.Axis,
                        ref textStaggerM, out lastFail, InterNodeMixedInnerArcToSecondaryLogTag,
                        finalizeAgainstPlaneNormal: false,
                        finalizeDistanceOverrideM: null,
                        preferSlantEdgePick: true,
                        node: non90Node))
                {
                    double placedM = _mixedInterNodeLastPlacedMeasureM;
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetGraphEdgeMixedInterNodeSecondaryKey(edge.NodeA, edge.NodeB));
                    RecordInterNodeMeasureAttempt(placedM, 0, secArea);
                    dimensionCount++;
                    AddReason(reasonStats, "节点间_配对成功_混合内弧点本折弯二级", edgeCtx);
                    Console.WriteLine(
                        $"节点间混合内弧点—本折弯二级配对成功：{edgeCtx}，实测≈{placedM * 1000:F1} mm · 二级 {secArea:F2} mm²");
                    break;
                }

                if (lastFail != null)
                    AddReason(reasonStats, $"节点间混合内弧点二级_{lastFail}", edgeCtx);
            }

            var outerFirstCandidates = new List<(Face face, double planeDist, double areaMm2)>();
            foreach (var outerFirst in ninetyNode.OuterFirstLevelFaces)
            {
                if (outerFirst == null || !IsOuterCylinderFirstLevelFace(ninetyNode, outerFirst))
                    continue;
                if (IsGraphEdgeConnectedFace(outerFirst, connectedNinetyFace))
                    continue;
                if (!TryPointToPlaneDistanceM(outerFirst, arcModelM, out var outerPlaneDist) ||
                    outerPlaneDist <= 1e-6)
                    continue;
                outerFirstCandidates.Add((outerFirst, outerPlaneDist, GetFaceAreaMm2(outerFirst)));
            }

            outerFirstCandidates.Sort((a, b) => a.planeDist.CompareTo(b.planeDist));
            BendDimLogVerbose(
                $"[benddim 节点间混合内弧点] {edgeCtx} · 阶段2 非共用外一级 {outerFirstCandidates.Count} 个");

            foreach (var (outerFirst, planeDist, areaMm2) in outerFirstCandidates)
            {
                var pairKey = GetFacePairKey(
                    non90Node.InnerCylinderFace, outerFirst, InterNodeMixedInnerArcToOuterFirstDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                BendDimLogVerbose(
                    $"[benddim 节点间混合内弧点—邻接外一级] {edgeCtx} · 外一级 {areaMm2:F2} mm² · 法向距≈{planeDist * 1000:F2} mm");

                // 邻接外一级：期望为法向面距，不用斜棱优先（易拾取 ∥ 折弯轴长棱 ~620 mm）
                bool placed = TryAddInnerArcSketchPointToPlaneFacePoint(
                    swApp, swModel, view, arcModelM, innerFirst, outerFirst, planeDist, ninetyNode.Axis,
                    ref textStaggerM, out lastFail, InterNodeMixedInnerArcToOuterFirstLogTag,
                    finalizeAgainstPlaneNormal: true,
                    finalizeDistanceOverrideM: planeDist,
                    preferSlantEdgePick: false,
                    node: ninetyNode);

                if (!placed)
                {
                    if (lastFail != null)
                        AddReason(reasonStats, $"节点间混合内弧点外一级_{lastFail}", edgeCtx);
                    continue;
                }

                dimensionedPairs.Add(pairKey);
                dimensionedPairs.Add(GetGraphEdgeMixedInterNodeOuterFirstKey(edge.NodeA, edge.NodeB));
                RecordInterNodeMeasureAttempt(planeDist, areaMm2, 0);
                RecordInterNodeOuterFirstFaceUsed(
                    interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                    ninetyIdx, outerFirst, non90Idx, edge, planeDist);
                dimensionCount++;
                AddReason(reasonStats, "节点间_配对成功_混合内弧点邻接外一级", edgeCtx);
                Console.WriteLine(
                    $"节点间混合内弧点—邻接非共用外一级配对成功：{edgeCtx}，外一级 {areaMm2:F2} mm²，面距≈{planeDist * 1000:F2} mm");
                break;
            }

            if (dimensionCount == 0)
            {
                if (lastFail != null)
                    AddReason(reasonStats, $"节点间_混合内弧点失败(末次:{lastFail})", edgeCtx);
                else
                    AddReason(reasonStats, "节点间_混合内弧点无可标注目标", edgeCtx);
            }

            return dimensionCount;
            }
        }

        static bool TryFinalizeInnerArcPointToPlaneDimension(
            ModelDoc2 swModel,
            DisplayDimension? added,
            double brepExpectedDistM,
            double planeNormalDistHintM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            double anchorPointDistM = 0)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (!TryGetDisplayDimensionSystemValueM(added, out var measuredM) || measuredM <= 1e-6)
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason = "无法读取尺寸SystemValue";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (planeNormalDistHintM > 0.02 && IsPlateThicknessScaleDistanceM(measuredM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"实测{measuredM * 1000:F2}mm为板厚量级，与法向开口{planeNormalDistHintM * 1000:F1}mm不符";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (brepExpectedDistM <= 1e-6 && planeNormalDistHintM > 0.05 &&
                measuredM < planeNormalDistHintM * 0.08 &&
                !IsValidInnerArcSlantOpeningMeasure(measuredM, planeNormalDistHintM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"实测{measuredM * 1000:F2}mm相对法向开口{planeNormalDistHintM * 1000:F1}mm过小(斜棱拾取异常)";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToSecondaryLogTag &&
                planeNormalDistHintM > 0 &&
                IsPlateThicknessScaleDistanceM(planeNormalDistHintM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"内弧—二级面法向距{planeNormalDistHintM * 1000:F1}mm过小(贴弧/板厚，非有效开口面)";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToSecondaryLogTag &&
                planeNormalDistHintM > 0.02 &&
                !IsSlantEdgePickNotNormalDistance(measuredM, planeNormalDistHintM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"二级面斜棱拾取实测{measuredM * 1000:F1}mm≈法向距{planeNormalDistHintM * 1000:F1}mm(非斜边开口)";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToSecondaryLogTag &&
                planeNormalDistHintM > 1e-6 &&
                measuredM > planeNormalDistHintM * 2.5 + GetDimensionMatchSlackM(planeNormalDistHintM) &&
                !IsValidInnerArcSlantOpeningMeasure(measuredM, planeNormalDistHintM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"实测{measuredM * 1000:F1}mm相对法向开口{planeNormalDistHintM * 1000:F1}mm过大(斜棱拾取沿长棱)";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToOuterTertiaryLogTag &&
                anchorPointDistM > 1e-6 &&
                !IsDimensionValuePlausible(measuredM, anchorPointDistM, out var tertiaryPtWhy))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"测量{measuredM * 1000:F1}mm与草图点距{anchorPointDistM * 1000:F1}mm不符({tertiaryPtWhy})";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToOuterTertiaryLogTag &&
                brepExpectedDistM > 1e-6 &&
                measuredM < brepExpectedDistM * 0.35)
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"外三级应为台阶带法向距，实测{measuredM * 1000:F1}mm<<期望{brepExpectedDistM * 1000:F1}mm(斜棱开口属二级面)";
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == InterNodeMixedInnerArcToSecondaryLogTag)
            {
                if (IsPlateThicknessScaleDistanceM(measuredM))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"实测{measuredM * 1000:F2}mm为板厚/弧半径量级(斜棱拾取异常)";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (!IsSlantEdgePickNotNormalDistance(measuredM, planeNormalDistHintM))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"斜棱拾取实测{measuredM * 1000:F1}mm≈法向距{planeNormalDistHintM * 1000:F1}mm(非斜边开口)";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                _mixedInterNodeLastPlacedMeasureM = measuredM;
                return FinalizeCreatedDimension(
                    swModel, added, measuredM, logTag, leaderSheetX, leaderSheetY, out failReason,
                    anchorSeparationM: measuredM, registerUniqueMeasure: false);
            }

            if (logTag == InterNodeMixedInnerArcToOuterFirstLogTag)
            {
                if (IsPlateThicknessScaleDistanceM(measuredM))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason = $"实测{measuredM * 1000:F2}mm为板厚/弧半径量级";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                double expectedNormalM = brepExpectedDistM > 1e-6 ? brepExpectedDistM : planeNormalDistHintM;
                if (expectedNormalM > 0.02 &&
                    measuredM > expectedNormalM * 2.5 + GetDimensionMatchSlackM(expectedNormalM))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"实测{measuredM * 1000:F1}mm相对法向距{expectedNormalM * 1000:F1}mm过大(斜棱/长棱拾取异常)";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (expectedNormalM > 1e-6 &&
                    !IsDimensionValuePlausible(measuredM, expectedNormalM, out var normalWhy))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"测量{measuredM * 1000:F1}mm与法向面距{expectedNormalM * 1000:F1}mm不符({normalWhy})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                double anchorM = anchorPointDistM > 1e-6 ? anchorPointDistM : expectedNormalM;
                return FinalizeCreatedDimension(
                    swModel, added, expectedNormalM, logTag, leaderSheetX, leaderSheetY, out failReason,
                    anchorSeparationM: anchorM, registerUniqueMeasure: false);
            }

            if ((logTag == IntraNodeInnerArcToOuterTertiaryLogTag ||
                 logTag == InterNodeInnerArcToNonSharedFaceLogTag) &&
                brepExpectedDistM > 1e-6)
            {
                bool innerArcOuterTertiary = logTag == IntraNodeInnerArcToOuterTertiaryLogTag;
                if (!IsCrossArcStepMeasurePlausible(
                        measuredM, brepExpectedDistM, out var stepWhy, innerArcOuterTertiary))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"测量{measuredM * 1000:F1}mm与台阶距{brepExpectedDistM * 1000:F1}mm不符({stepWhy})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                double tertiaryAnchor = anchorPointDistM > 1e-6 ? anchorPointDistM : measuredM;
                return FinalizeCreatedDimension(
                    swModel, added, measuredM, logTag, leaderSheetX, leaderSheetY, out failReason,
                    anchorSeparationM: tertiaryAnchor);
            }

            double expectedM = brepExpectedDistM > 1e-6 ? brepExpectedDistM : measuredM;
            double fallbackAnchor = anchorPointDistM > 1e-6 ? anchorPointDistM : measuredM;
            return FinalizeCreatedDimension(
                swModel, added, expectedM, logTag, leaderSheetX, leaderSheetY, out failReason,
                anchorSeparationM: fallbackAnchor);
        }
        static bool TrySelectInnerArcPointToPlaneTarget(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face targetFace,
            double[] pickPref,
            double[]? bendAxis,
            bool append,
            out string failDetail,
            out double[]? anchorModelUsed,
            bool preferSlantEdgePick = true,
            bool preferLongerSlantEdge = false)
        {
            anchorModelUsed = pickPref;
            failDetail = "";

            if (preferSlantEdgePick &&
                bendAxis != null &&
                TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, bendAxis, append, out failDetail,
                    preferNearModel: pickPref, preferLongerSlantEdge: preferLongerSlantEdge))
                return true;

            if (TrySelectModelPointOnFaceByRay(swModel, swApp, view, pickPref, targetFace, append, out failDetail))
                return true;

            var rayPts = new List<double[]>();
            if (TryGetFaceInteriorPoint(targetFace, out var interior) && interior != null)
                rayPts.Add(interior);

            var seen = new HashSet<string>();
            foreach (Edge e in (object[])targetFace.GetEdges())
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
                    rayPts.Add(p);
                }
            }

            foreach (var p in rayPts)
            {
                if (TrySelectModelPointOnFaceByRay(swModel, swApp, view, p, targetFace, append, out failDetail))
                {
                    anchorModelUsed = p;
                    return true;
                }
            }

            if (TryFindEdgeOnFaceNearModelPoint(
                    targetFace, pickPref, bendAxis, out var nearEdge, includeParallelToBendAxis: false,
                    maxDistM: 0.05) &&
                nearEdge != null &&
                TrySelectEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, nearEdge, append, out failDetail))
            {
                if (TryGetEdgeDrawingAnchorModel(swApp, view, nearEdge, out var edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                else if (TryGetEdgeMidpointModel(nearEdge, out edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                return true;
            }

            foreach (Edge e in (object[])targetFace.GetEdges())
            {
                if (e == null || !EdgeIsAdjacentToFace(e, targetFace))
                    continue;
                if (bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis))
                    continue;
                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, targetFace, e, append, out failDetail))
                    continue;

                if (TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) && mid != null)
                    anchorModelUsed = mid;
                else if (TryGetEdgeMidpointModel(e, out mid) && mid != null)
                    anchorModelUsed = mid;
                return true;
            }

            if (TryFindEdgeOnFaceNearModelPoint(
                    targetFace, pickPref, bendAxis, out nearEdge, includeParallelToBendAxis: true,
                    maxDistM: 0.05) &&
                nearEdge != null &&
                TrySelectEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, nearEdge, append, out failDetail))
            {
                if (TryGetEdgeDrawingAnchorModel(swApp, view, nearEdge, out var edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                else if (TryGetEdgeMidpointModel(nearEdge, out edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                return true;
            }

            if (!preferSlantEdgePick &&
                bendAxis != null &&
                TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, bendAxis, append, out failDetail,
                    preferNearModel: pickPref))
                return true;

            foreach (Edge e in (object[])targetFace.GetEdges())
            {
                if (e == null || !EdgeIsAdjacentToFace(e, targetFace))
                    continue;
                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, targetFace, e, append, out failDetail))
                    continue;

                if (TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) && mid != null)
                    anchorModelUsed = mid;
                else if (TryGetEdgeMidpointModel(e, out mid) && mid != null)
                    anchorModelUsed = mid;
                return true;
            }

            if (string.IsNullOrEmpty(failDetail))
                failDetail = "目标面垂足/顶点/棱均无法拾取";
            return false;
        }
        static bool TryAddInnerArcSketchPointToPlaneFacePoint(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] arcModelM,
            Face? measureFaceA,
            Face targetFace,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool finalizeAgainstPlaneNormal = false,
            double? finalizeDistanceOverrideM = null,
            bool? preferSlantEdgePick = null,
            BendNode? node = null)
        {
            failReason = "";
            BendDimThrowIfCancelRequested("草图点—面");
            bool slantEdgePick = preferSlantEdgePick ??
                (logTag == IntraNodeInnerArcToSecondaryLogTag);
            bool preferLongerSlantEdge = slantEdgePick &&
                (logTag == InterNodeMixedInnerArcToSecondaryLogTag ||
                 logTag == IntraNodeInnerArcToSecondaryLogTag) &&
                expectedDistM > 0.05;
            if (arcModelM == null || arcModelM.Length < 3 || targetFace == null ||
                !((Surface)targetFace.GetSurface()).IsPlane())
            {
                failReason = "参数无效";
                return false;
            }

            if (!TryCreateSketchPointAtModelInView(
                    swApp, swModel, view, arcModelM, logTag, out var arcSketchPoint, out failReason) ||
                arcSketchPoint == null)
                return false;

            if (!TryPointToPlaneDistanceM(targetFace, arcModelM, out expectedDistM))
            {
                failReason = "内弧点到目标面法向距无效";
                return false;
            }

            if (expectedDistM < 0.001)
            {
                failReason = "内弧点到目标面法向距过小";
                return false;
            }

            double[]? onTarget = null;
            if (!TrySnapModelPointOntoFacePlane(targetFace, arcModelM, out onTarget) || onTarget == null)
            {
                if (!TryGetFaceInteriorPoint(targetFace, out onTarget) || onTarget == null)
                {
                    failReason = "目标面拾取点无效";
                    return false;
                }
            }

            double anchorSep = Distance3D(arcModelM, onTarget);
            if (Math.Abs(anchorSep - expectedDistM) > GetDimensionMatchSlackM(expectedDistM))
            {
                failReason =
                    $"草图点距{anchorSep * 1000:F1}mm与法向距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectSketchPointInView(swModel, view, arcSketchPoint, false, out failReason))
                    return false;

                if (!TrySelectInnerArcPointToPlaneTarget(
                        swApp, swModel, view, targetFace, onTarget, bendAxis, true, out failReason,
                        out var pickAnchor, preferSlantEdgePick: slantEdgePick,
                        preferLongerSlantEdge: preferLongerSlantEdge))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (pickAnchor != null)
                    onTarget = pickAnchor;

                if (!TrySnapModelPointOntoFacePlane(targetFace, onTarget, out var snappedOnFace) ||
                    snappedOnFace == null)
                {
                    swModel.ClearSelection2(true);
                    failReason = "目标面拾取点投影失败";
                    return false;
                }

                onTarget = snappedOnFace;
                double anchorPointDistM = Distance3D(arcModelM, onTarget);

                if (finalizeAgainstPlaneNormal &&
                    finalizeDistanceOverrideM == null &&
                    !IsModelPointOnTargetPlane(targetFace, onTarget))
                {
                    swModel.ClearSelection2(true);
                    failReason = "拾取锚点不在目标平面上(可能落到圆弧/圆柱)";
                    return false;
                }

                double finalizeExpectedM = 0;
                if (finalizeDistanceOverrideM is > 1e-6)
                    finalizeExpectedM = finalizeDistanceOverrideM.Value;
                else if (finalizeAgainstPlaneNormal)
                {
                    if (!TryPointToPlaneDistanceM(targetFace, arcModelM, out var planeDistM) || planeDistM < 0.001)
                    {
                        swModel.ClearSelection2(true);
                        failReason = "内弧点到目标面法向距无效";
                        return false;
                    }

                    finalizeExpectedM = planeDistM;
                }

                BendDimLeaderHint? leaderHint = IsNon90FirstSecondaryArcDimensionLogTag(logTag)
                    ? BendDimLeaderHint.ForNon90FirstSecondaryArcToTarget(node, arcModelM, targetFace)
                    : null;
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, arcModelM, onTarget, ref textStaggerM, out var x, out var y,
                        leaderHint))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                if (!EnsureExitedSketchForAddDimension(swModel, out failReason, view, minSelectedCount: 2))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!TryFinalizeInnerArcPointToPlaneDimension(
                        swModel, added, finalizeExpectedM, expectedDistM, logTag, x, y, out failReason,
                        anchorPointDistM))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                swModel.ClearSelection2(true);
                // 记录锚点供一二级可视化叠画（弧草图点 ↔ 目标面拾取点）
                if (TryModelPointToSheetXY(swApp, view, arcModelM, out var arcSheetX, out var arcSheetY) &&
                    TryModelPointToSheetXY(swApp, view, onTarget, out var faceSheetX, out var faceSheetY))
                {
                    AttachLastBendDimLeaderAnchors(arcSheetX, arcSheetY, faceSheetX, faceSheetY);
                }
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
        }

        /// <summary>约 90° 节点内一级—二级：仅草图线—线（两面平行棱），不算法向面距。</summary>
        static bool TryAdd90NodeInternalFirstSecondaryParallelDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face firstFace,
            Face secFace,
            double candDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            BendDimNodeInternalLineLineContext? nodeInternalCtx = null,
            Face? sourceFirstFace = null)
        {
            if (nodeInternalCtx != null)
            {
                nodeInternalCtx.OuterFirstFace = firstFace;
                var bendNode = nodeInternalCtx.Node;
                double gate = bendNode != null && bendAxis != null
                    ? GetNodeInternalAnnotationDistM(
                        firstFace, secFace, candDistM, bendAxis)
                    : GetNodeInternalBrepGateDistM(firstFace, secFace, candDistM);
                nodeInternalCtx.ExpectedFaceDistM = gate > 1e-6 ? gate : double.NaN;
            }
            return TryAddCrossFaceSketchLineLineDimension(
                swApp, swModel, view, firstFace, secFace, bendAxis, ref textStaggerM,
                out failReason, skipGlobalMeasureDedup: true, logTag: "一级—二级·草图线—线",
                nodeInternalCtx: nodeInternalCtx);
        }

        static bool BendNodeHasMixed90GraphNeighbor(int nodeIndex, List<BendEdge> edges, List<BendNode> nodes)
        {
            if (edges == null || nodes == null || nodeIndex < 0 || nodeIndex >= nodes.Count)
                return false;
            bool self90 = BendNodeIsAbout90Degrees(nodes[nodeIndex]);
            foreach (var e in edges)
            {
                if (e.NodeA != nodeIndex && e.NodeB != nodeIndex)
                    continue;
                int other = e.NodeA == nodeIndex ? e.NodeB : e.NodeA;
                if (other < 0 || other >= nodes.Count)
                    continue;
                if (BendNodeIsAbout90Degrees(nodes[other]) != self90)
                    return true;
            }

            return false;
        }

        /// <summary>图邻接折弯均为非约 90° 时，外三级台阶距由节点间内弧草图双点承担，不再做节点内内弧点—外三级。</summary>
        static bool BendNodeDeferNon90ArcPointTertiaryToInterNodeSketchPair(
            int nodeIndex, List<BendEdge> edges, List<BendNode> nodes)
        {
            if (edges == null || nodes == null || nodeIndex < 0 || nodeIndex >= nodes.Count)
                return false;
            if (BendNodeIsAbout90Degrees(nodes[nodeIndex]))
                return false;

            bool hasNeighbor = false;
            foreach (var e in edges)
            {
                if (e.NodeA != nodeIndex && e.NodeB != nodeIndex)
                    continue;
                hasNeighbor = true;
                int other = e.NodeA == nodeIndex ? e.NodeB : e.NodeA;
                if (other < 0 || other >= nodes.Count)
                    continue;
                if (BendNodeIsAbout90Degrees(nodes[other]))
                    return false;
            }

            return hasNeighbor;
        }

        static int ProcessBendNodeNon90InnerFirstSecondary(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> bendNodes,
            List<BendEdge> graphEdges,
            BendNode node,
            int nodeIndex,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null || node.Axis == null)
                return 0;

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModelM) || arcModelM == null)
            {
                AddReason(reasonStats, "节点内非90_无内弧中点", FormatBendNodeContext(node, nodeIndex));
                return 0;
            }

            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            if (BendNodeHasMixed90GraphNeighbor(nodeIndex, graphEdges, bendNodes))
            {
                AddReason(reasonStats, "节点内非90_跳过内弧点二级留混合边节点间", nodeCtx);
                return 0;
            }

            int dimensionCount = 0;
            var axis = node.Axis;
            var firstLevelFaces = node.FirstLevelFaces;
            var secondaryFaces = node.SecondaryFaces;

            Face? innerFirst = null;
            foreach (var f in firstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (IsInnerArcFirstLevelFace(node, f, nodeIndex))
                {
                    innerFirst = f;
                    break;
                }
            }

            var orderedSecondary = secondaryFaces.ToList();
            orderedSecondary.Sort((a, b) =>
                CompareSecondaryFaceForInnerArcSlantOpening(a, b, arcModelM, orderedSecondary));

            if (!TryResolveInnerArcTerminalSecondaryFace(orderedSecondary, out var terminalSecondary) ||
                terminalSecondary == null)
            {
                AddReason(reasonStats, "节点内非90_无传播末端二级面", nodeCtx);
                return 0;
            }

            foreach (var item in orderedSecondary)
            {
                var secFace = item.face;
                if (secFace == null || !((Surface)secFace.GetSurface()).IsPlane())
                    continue;

                if (!IsInnerArcTerminalSecondaryFace(secFace, orderedSecondary))
                    continue;

                var pairKey = GetFacePairKey(
                    node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                double dist = 0;
                if (!TryPointToPlaneDistanceM(secFace, arcModelM, out dist))
                    continue;

                if (!IsViableMixedInterNodeInnerArcToSecondaryOpening(node, secFace, dist))
                {
                    AddReason(reasonStats, "节点内非90_跳过贴弧二级面", nodeCtx);
                    continue;
                }

                if (TryAddInnerArcSketchPointToPlaneFacePoint(
                        swApp, swModel, view, arcModelM, innerFirst, secFace, dist, axis,
                        ref textStaggerM, out var fail, IntraNodeInnerArcToSecondaryLogTag,
                        node: node))
                {
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetFacePairKey(innerFirst ?? node.InnerCylinderFace, secFace, "节点内一级—二级"));
                    dimensionCount++;
                    AddReason(reasonStats, "节点内_配对成功_内弧点二级面", nodeCtx);
                    Console.WriteLine(
                        $"节点内非90°配对成功（{nodeCtx}）：内弧草图点—二级面 {GetFaceAreaMm2(secFace):F2} mm²，面距≈{dist * 1000:F1} mm");
                    break;
                }

                if (fail != null)
                    AddReason(reasonStats, $"节点内非90_内弧点二级面失败({fail})", nodeCtx);
            }

            return dimensionCount;
        }

        static List<(Face tertiaryFace, double distM, Face outerFirst)> CollectNon90InnerArcTertiaryCandidates(
            BendNode node,
            double[] arcModelM,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces)
        {
            var list = new List<(Face tertiaryFace, double distM, Face outerFirst)>();
            var seen = new HashSet<Face>(new ReferenceEqualityComparer<Face>());

            foreach (var outerFirst in node.OuterFirstLevelFaces)
            {
                if (outerFirst == null || !IsOuterCylinderFirstLevelFace(node, outerFirst))
                    continue;
                if (!((Surface)outerFirst.GetSurface()).IsPlane())
                    continue;

                foreach (var item in secondaryFaces)
                {
                    var tertiaryFace = ResolveCrossArcTertiaryFace(
                        node, outerFirst, item.sourceFirstFace, item.face, item.bridgeArcFace);
                    if (tertiaryFace == null || !((Surface)tertiaryFace.GetSurface()).IsPlane())
                        continue;
                    if (!IsCrossArcOppositeSecondarySource(node, outerFirst, item.sourceFirstFace))
                        continue;
                    if (!AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(node, outerFirst, tertiaryFace))
                        continue;
                    if (IsSameFace(tertiaryFace, outerFirst) || FacesIntersect(tertiaryFace, outerFirst))
                        continue;
                    if (seen.Contains(tertiaryFace))
                        continue;

                    if (node.Axis == null)
                        continue;

                    double stepDist = ComputeCrossArcOuterToSecondaryDistanceM(
                        outerFirst, tertiaryFace, item.sourceFirstFace, node.Axis);
                    if (stepDist < _crossBendStepMinDistM)
                        continue;
                    if (!BendNodeIsAbout90Degrees(node) && !IsStepBandDistanceM(stepDist))
                        continue;

                    if (!TryPointToPlaneDistanceM(tertiaryFace, arcModelM, out var arcDist) ||
                        arcDist < _crossBendStepMinDistM)
                        continue;

                    seen.Add(tertiaryFace);
                    list.Add((tertiaryFace, stepDist, outerFirst));
                }
            }

            list.Sort((a, b) => CompareInnerArcTertiaryCandidate(a, b, node));

            return list;
        }

        /// <summary>非约 90° 内弧—外三级：台阶带内优先接近 ~50 mm 的台阶，避免误试传播面或超大跨距。</summary>
        static int CompareInnerArcTertiaryCandidate(
            (Face tertiaryFace, double distM, Face outerFirst) a,
            (Face tertiaryFace, double distM, Face outerFirst) b,
            BendNode node)
        {
            bool aStep = IsStepBandDistanceM(a.distM);
            bool bStep = IsStepBandDistanceM(b.distM);
            if (aStep != bStep)
                return bStep.CompareTo(aStep);
            return a.distM.CompareTo(b.distM);
        }

        static int ProcessBendNodeNon90InnerArcToOuterTertiary(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> bendNodes,
            List<BendEdge> graphEdges,
            BendNode node,
            int nodeIndex,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null || node.Axis == null)
                return 0;

            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            if (BendNodeHasMixed90GraphNeighbor(nodeIndex, graphEdges, bendNodes))
            {
                AddReason(reasonStats, "节点内非90_跳过外三级留混合边节点间", nodeCtx);
                return 0;
            }

            if (BendNodeDeferNon90ArcPointTertiaryToInterNodeSketchPair(nodeIndex, graphEdges, bendNodes))
            {
                AddReason(reasonStats, "节点内非90_跳过外三级留双侧非90节点间草图双点", nodeCtx);
                return 0;
            }

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModelM) || arcModelM == null)
            {
                AddReason(reasonStats, "节点内非90_无内弧中点", nodeCtx);
                return 0;
            }

            int dimensionCount = 0;
            var axis = node.Axis;
            var secondaryFaces = node.SecondaryFaces;

            Face? innerFirst = null;
            foreach (var f in node.FirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (IsInnerArcFirstLevelFace(node, f, nodeIndex))
                {
                    innerFirst = f;
                    break;
                }
            }

            bool placed = false;
            string? lastFail = null;
            var tertiaryCandidates = CollectNon90InnerArcTertiaryCandidates(node, arcModelM, secondaryFaces);

            if (tertiaryCandidates.Count == 0)
            {
                Console.WriteLine(
                    $"[benddim 非90外三级面无候选] {nodeCtx} · 外一级 {node.OuterFirstLevelFaces.Count} 个 · 二级传播 {secondaryFaces.Count} 个");
                AddReason(reasonStats, "节点内非90_外三级面无候选", nodeCtx);
                return 0;
            }

            foreach (var (tertiaryFace, stepDist, outerFirst) in tertiaryCandidates)
            {
                var pairKey = GetFacePairKey(
                    node.InnerCylinderFace, tertiaryFace, InnerArcPointOuterTertiaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                if (!TryPointToPlaneDistanceM(tertiaryFace, arcModelM, out var arcDist) ||
                    arcDist < _crossBendStepMinDistM)
                    continue;

                if (TryAddInnerArcToOuterTertiaryDimension(
                        swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDist, axis,
                        stepDist, ref textStaggerM, out var fail))
                {
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetFacePairKey(outerFirst, tertiaryFace, CrossArcFirstSecondaryLevel));
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点内_配对成功_内弧点外三级面", nodeCtx);
                    Console.WriteLine(
                        $"节点内非90°配对成功（{nodeCtx}）：内弧草图点—外三级面 {FormatOuterFirstFaceAreaMm2(tertiaryFace)} mm²，台阶距≈{stepDist * 1000:F1} mm");
                    break;
                }

                lastFail = fail;
                AddReason(reasonStats, $"节点内非90_内弧点外三级面失败({fail})", nodeCtx);
            }

            if (!placed && lastFail != null)
                Console.WriteLine($"节点内非90°内弧—外三级面标注未成功（{nodeCtx}）：{lastFail}");

            return dimensionCount;
        }

        static bool TryAddInnerArcToOuterTertiaryDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] arcModelM,
            Face? innerFirst,
            Face tertiaryFace,
            double arcDistM,
            double[]? bendAxis,
            double stepDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason)
        {
            if (TryAddInnerArcSketchPointToPlaneFacePoint(
                    swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDistM, bendAxis,
                    ref textStaggerM, out failReason, IntraNodeInnerArcToOuterTertiaryLogTag,
                    finalizeAgainstPlaneNormal: false,
                    finalizeDistanceOverrideM: stepDistM,
                    preferSlantEdgePick: false))
                return true;

            if (TryAddInnerArcSketchPointToPlaneFacePoint(
                    swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDistM, bendAxis,
                    ref textStaggerM, out failReason, IntraNodeInnerArcToOuterTertiaryLogTag,
                    finalizeAgainstPlaneNormal: false,
                    finalizeDistanceOverrideM: stepDistM,
                    preferSlantEdgePick: true))
                return true;

            return false;
        }

        static int ProcessGraphEdges(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                BendDimThrowIfCancelRequested("节点间");

                ExitDrawingSketchIfActive(swModel);
                var connectedFaceA = edge.ConnectedFirstFaceA;
                var connectedFaceB = edge.ConnectedFirstFaceB;
                var axisA = nodes[edge.NodeA].Axis;
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);

                if (connectedFaceA == null || connectedFaceB == null || axisA == null)
                {
                    AddReason(reasonStats, "节点间_连接信息缺失", edgeCtx);
                    continue;
                }

                var axisB = nodes[edge.NodeB].Axis;
                bool axisAOk = IsBendAxisPerpendicularToDrawingViewPlane(axisA, xformData, $"{edgeCtx}·节点A");
                bool axisBOk = axisB != null &&
                    IsBendAxisPerpendicularToDrawingViewPlane(axisB, xformData, $"{edgeCtx}·节点B");
                if (!axisAOk || !axisBOk)
                {
                    if (axisB == null)
                        BendDimLogVerbose($"[benddim 轴—视图] {edgeCtx}·节点B：折弯轴为空");
                    AddReason(reasonStats, "节点间_跳过_一侧或两侧圆柱轴不垂直于视图平面", edgeCtx);
                    continue;
                }

                bool bendA90 = BendNodeIsAbout90Degrees(nodes[edge.NodeA]);
                bool bendB90 = BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                if (!bendA90 && !bendB90)
                {
                    AddReason(reasonStats, "节点间_双侧非约90留内弧草图双点", edgeCtx);
                    continue;
                }

                bool mixed90Edge = !bendA90 || !bendB90;
                if (mixed90Edge)
                {
                    int ninetyIdx = bendA90 ? edge.NodeA : edge.NodeB;
                    int non90Idx = bendA90 ? edge.NodeB : edge.NodeA;
                    Face? connectedNinetyFace =
                        ninetyIdx == edge.NodeA ? connectedFaceA : connectedFaceB;
                    Face? connectedNon90Face =
                        non90Idx == edge.NodeA ? connectedFaceA : connectedFaceB;

                    AddReason(reasonStats, "节点间_混合边内弧点(本折弯二级与邻接非共用外一级可各标一项)", edgeCtx);
                    int mixedPlaced = TryPlaceMixedInterNodeInnerArcDimension(
                            swApp, swModel, view, nodes[ninetyIdx], nodes[non90Idx],
                            ninetyIdx, non90Idx, edge, edgeCtx,
                            connectedNinetyFace, connectedNon90Face,
                            ref textStaggerM, dimensionedPairs,
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes, reasonStats);
                    if (mixedPlaced > 0)
                        dimensionCount += mixedPlaced;
                    else
                        Console.WriteLine($"节点间混合边配对失败：{edgeCtx}");

                    continue;
                }

                // 约 90° 图边：跳过连接面，只处理两节点外圆柱来源一级面中的非连接面配对
                var nodeAOuterFaces = nodes[edge.NodeA].OuterFirstLevelFaces;
                var nodeBOuterFaces = nodes[edge.NodeB].OuterFirstLevelFaces;
                if (nodeAOuterFaces.Count == 0 || nodeBOuterFaces.Count == 0)
                {
                    AddReason(reasonStats, "节点间_外圆柱一级面不足", edgeCtx);
                    continue;
                }

                var pairCandidates = new List<(Face faceA, Face faceB, string pairKey, double dist)>();
                foreach (var faceA in nodeAOuterFaces)
                {
                    foreach (var faceB in nodeBOuterFaces)
                    {
                        TryAddInterNodeParallelFacePairCandidates(
                            pairCandidates, dimensionedPairs,
                            nodes[edge.NodeA], faceA, connectedFaceA,
                            nodes[edge.NodeB], faceB, connectedFaceB,
                            axisA, "节点间外圆柱非连接一级面");
                    }
                }

                if (pairCandidates.Count == 0)
                {
                    Console.WriteLine($"节点间未找到可标注的外圆柱非连接面配对：NodeA={edge.NodeA}, NodeB={edge.NodeB}");
                    AddReason(reasonStats, "节点间_无可标注面配对", edgeCtx);
                    continue;
                }

                pairCandidates.Sort((a, b) =>
                {
                    bool aInner = IsInnerArcFirstLevelFace(nodes[edge.NodeA], a.faceA, edge.NodeA) ||
                                  IsInnerArcFirstLevelFace(nodes[edge.NodeB], a.faceB, edge.NodeB);
                    bool bInner = IsInnerArcFirstLevelFace(nodes[edge.NodeA], b.faceA, edge.NodeA) ||
                                  IsInnerArcFirstLevelFace(nodes[edge.NodeB], b.faceB, edge.NodeB);
                    if (aInner != bInner)
                        return aInner.CompareTo(bInner);

                    bool aBand = IsStepBandDistanceM(a.dist);
                    bool bBand = IsStepBandDistanceM(b.dist);
                    if (aBand != bBand)
                        return bBand.CompareTo(aBand);
                    return a.dist.CompareTo(b.dist);
                });

                bool InterNodeCandidateUsesInnerArc((Face faceA, Face faceB, string pairKey, double dist) c) =>
                    IsInnerArcFirstLevelFace(nodes[edge.NodeA], c.faceA, edge.NodeA) ||
                    IsInnerArcFirstLevelFace(nodes[edge.NodeB], c.faceB, edge.NodeB);

                bool hasNonInnerCandidate = pairCandidates.Any(c => !InterNodeCandidateUsesInnerArc(c));

                bool placed = false;
                string? lastInterFail = null;

                for (int interPass = 0; interPass < 2 && !placed; interPass++)
                {
                    if (interPass == 1 && !hasNonInnerCandidate)
                        break;

                    foreach (var candidate in pairCandidates)
                    {
                        if (interPass == 0)
                        {
                            if (hasNonInnerCandidate && InterNodeCandidateUsesInnerArc(candidate))
                                continue;
                        }
                        else if (!InterNodeCandidateUsesInnerArc(candidate))
                        {
                            continue;
                        }

                        var areaA = candidate.faceA.GetArea() * 1000000;
                        var areaB = candidate.faceB.GetArea() * 1000000;

                        if (IsFacePairUsedInInterNodeMeasure(candidate.faceA, candidate.faceB))
                        {
                            lastInterFail = "同面积对已在节点间标注";
                            AddReason(reasonStats, "节点间_跳过_同面积对已标", edgeCtx);
                            continue;
                        }

                        if (IsOuterFirstFaceAlreadyUsedInInterNode(
                                interNodeUsedOuterFirstByNode, interNodeFaceReservations,
                                edge.NodeA, candidate.faceA))
                        {
                            lastInterFail = "节点A外一级面已参与节点间标注";
                            AddReason(reasonStats, "节点间_跳过_节点A外一级已占用", edgeCtx);
                            continue;
                        }

                        if (IsOuterFirstFaceAlreadyUsedInInterNode(
                                interNodeUsedOuterFirstByNode, interNodeFaceReservations,
                                edge.NodeB, candidate.faceB))
                        {
                            lastInterFail = "节点B外一级面已参与节点间标注";
                            AddReason(reasonStats, "节点间_跳过_节点B外一级已占用", edgeCtx);
                            continue;
                        }

                        string innerTag = InterNodeCandidateUsesInnerArc(candidate) ? "·含内弧一级" : "";
                        BendDimLogVerbose(
                            $"[benddim 节点间面距] {edgeCtx}{innerTag} · A={areaA:F2} B={areaB:F2} mm² · 采用={candidate.dist * 1000:F2} mm"
                            + FormatFacePairProjectionLog(
                                candidate.faceA, candidate.faceB, axisA,
                                nodes[edge.NodeA], nodes[edge.NodeB]));

                        var spanAugment = new List<Face>();
                        spanAugment.AddRange(nodeAOuterFaces);
                        spanAugment.AddRange(nodeBOuterFaces);
                        if (!TryAddDimension(
                                swApp, swModel, view, xformData, candidate.faceA, candidate.faceB, axisA,
                                "节点间外圆柱非连接一级面", ref textStaggerM, out var failReason, out var placedDistM,
                                allowEdgeOnInView: true, coplanarSpanAugmentFaces: spanAugment,
                                skipGlobalMeasureDedup: false, bendNodeA: nodes[edge.NodeA], bendNodeB: nodes[edge.NodeB],
                                interNodeDebugCtx: edgeCtx, interNodeNodeIndexA: edge.NodeA, interNodeNodeIndexB: edge.NodeB))
                        {
                            lastInterFail = failReason;
                            AddReason(reasonStats, $"节点间_{failReason}", edgeCtx);
                            continue;
                        }

                        dimensionedPairs.Add(candidate.pairKey);
                        dimensionedPairs.Add(GetGraphEdgeStandardInterNodeKey(edge.NodeA, edge.NodeB));
                        double recordDistM = placedDistM > 1e-6 ? placedDistM : candidate.dist;
                        RecordInterNodeMeasureAttempt(recordDistM, areaA, areaB, candidate.faceA, candidate.faceB);
                        RecordInterNodeOuterFirstFaceUsed(
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                            edge.NodeA, candidate.faceA, edge.NodeB, edge, recordDistM);
                        RecordInterNodeOuterFirstFaceUsed(
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                            edge.NodeB, candidate.faceB, edge.NodeA, edge, recordDistM);
                        dimensionCount++;
                        placed = true;
                        AddReason(reasonStats, "节点间_配对成功", edgeCtx);
                        Console.WriteLine(
                            $"节点间配对成功：NodeA={edge.NodeA}, NodeB={edge.NodeB}, A面积={areaA:F2} mm^2, B面积={areaB:F2} mm^2（仅各自折弯上的该外一级面不再参与本节点内跨折弯一级—二级）");
                        break;
                    }
                }

                if (!placed)
                {
                    if (pairCandidates.Count == 0)
                    {
                        Console.WriteLine($"节点间未找到可标注的外圆柱非连接面配对：NodeA={edge.NodeA}, NodeB={edge.NodeB}");
                        AddReason(reasonStats, "节点间_无可标注面配对", edgeCtx);
                    }
                    else
                    {
                        Console.WriteLine($"节点间配对失败：NodeA={edge.NodeA}, NodeB={edge.NodeB}，候选均不可标注");
                        var tail = lastInterFail ?? "未知";
                        AddReason(reasonStats, $"节点间_配对失败(全部候选未通过·末次:{tail})", edgeCtx);
                    }
                }
            }
            return dimensionCount;
        }
        static bool TryCreateSketchPointAtModelInView(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelM,
            string pathTag,
            out SketchPoint? sketchPoint,
            out string failReason)
        {
            sketchPoint = null;
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            BendDimActivateDrawingView(swModel, view);
            swModel.ClearSelection2(true);

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                if (!BendDimEnsureViewSketchReady(swModel, view, out var vSketch, out var enteredEdit, out failReason) ||
                    vSketch == null)
                    return false;

                var fingerprintsBefore = GetSketchPointFingerprints(vSketch);
                Sketch? activeSk = enteredEdit ? swModel.SketchManager.ActiveSketch as Sketch : null;

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelM, out var skCoords, out var tfArc))
                {
                    failReason = "模型点到视图草图局部坐标变换失败(" + (tfArc ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure(pathTag + "·变换", view, modelM, null, tfArc ?? "");
                    return false;
                }

                swModel.SketchManager.AddToDB = true;
                object? retPt = swModel.SketchManager.CreatePoint(skCoords[0], skCoords[1], skCoords[2]);
                if (retPt == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint失败";
                    BendDimLogSketchCreatePointFailure(
                        pathTag + "·CreatePoint", view, modelM, skCoords, "SketchManager.CreatePoint 返回 null");
                    return false;
                }

                if (TryCoerceCreatePointResultToSketchPoint(retPt) == null)
                {
                    Console.WriteLine(
                        $"[benddim 草图建点] {pathTag} CreatePoint 返回非 SketchPoint 可识别类型: {retPt.GetType().FullName}");
                }

                swModel.SketchManager.AddToDB = false;

                if (activeSk == null && enteredEdit)
                {
                    try
                    {
                        activeSk = swModel.SketchManager.ActiveSketch as Sketch;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                SketchPoint? resolved = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skCoords, retPt, null, SketchPointPickSketchSpaceTolM);

                BendDimFinishViewSketchEntityCreate(swModel, view, enteredEdit);

                vSketch = view.GetSketch() as Sketch;
                if (vSketch == null)
                {
                    failReason = "退出草图后无法取视图草图";
                    return false;
                }

                const double modelPickTolM = 0.006;
                if (resolved == null)
                {
                    resolved = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skCoords, modelM, null,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (resolved == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] {pathTag}·点未匹配 · 视图「{view.Name}」 · 模型mm({modelM[0] * 1000:F3},{modelM[1] * 1000:F3},{modelM[2] * 1000:F3}) · 草图局部({skCoords[0]:G9},{skCoords[1]:G9},{skCoords[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点(草图坐标/模型校验)";
                    return false;
                }

                sketchPoint = resolved;
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TrySelectSketchPointInView(
            ModelDoc2 swModel,
            View view,
            SketchPoint sp,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            try
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchPointInView(sp, append, selData);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failDetail = "Select4草图点异常: " + ex.Message;
                return false;
            }
        }
        static int ProcessGraphEdgesInnerArcMidpointDimensions(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> doneKeys,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                BendDimThrowIfCancelRequested("节点间内弧中点");

                ExitDrawingSketchIfActive(swModel);
                int iLo = Math.Min(edge.NodeA, edge.NodeB);
                int iHi = Math.Max(edge.NodeA, edge.NodeB);
                string pairKey = $"节点间内弧中点|{iLo}|{iHi}";
                if (doneKeys.Contains(pairKey)) continue;

                var na = nodes[edge.NodeA];
                var nb = nodes[edge.NodeB];
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);

                var axisGa = na.Axis;
                var axisGb = nb.Axis;
                if (axisGa == null)
                {
                    BendDimLogVerbose($"[benddim 轴—视图] {edgeCtx}·节点A：折弯轴为空");
                    AddReason(reasonStats, "节点间内弧中点_跳过_一侧或两侧圆柱轴不垂直于视图平面", edgeCtx);
                    continue;
                }
                if (axisGb == null)
                {
                    BendDimLogVerbose($"[benddim 轴—视图] {edgeCtx}·节点B：折弯轴为空");
                    AddReason(reasonStats, "节点间内弧中点_跳过_一侧或两侧圆柱轴不垂直于视图平面", edgeCtx);
                    continue;
                }
                if (!IsBendAxisPerpendicularToDrawingViewPlane(axisGa, xformData, $"{edgeCtx}·节点A") ||
                    !IsBendAxisPerpendicularToDrawingViewPlane(axisGb, xformData, $"{edgeCtx}·节点B"))
                {
                    AddReason(reasonStats, "节点间内弧中点_跳过_一侧或两侧圆柱轴不垂直于视图平面", edgeCtx);
                    continue;
                }

                if (BendNodeIsAbout90Degrees(na) || BendNodeIsAbout90Degrees(nb))
                {
                    AddReason(reasonStats, "节点间内弧中点_折弯角约90跳过画点", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(na.InnerCylinderFace, out var ma) || ma == null)
                {
                    AddReason(reasonStats, "节点间内弧中点_A无弧中点", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(nb.InnerCylinderFace, out var mb) || mb == null)
                {
                    AddReason(reasonStats, "节点间内弧中点_B无弧中点", edgeCtx);
                    continue;
                }

                if (!TryCreateTwoSketchPointsThenPointToPointDimension(
                        swApp, swModel, view, ma, mb, ref textStaggerM, out var fail,
                        logTag: "节点间·内弧草图双点", registerUniqueMeasure: false))
                {
                    AddReason(reasonStats, $"节点间内弧中点标注失败({fail})", edgeCtx);
                    continue;
                }

                doneKeys.Add(pairKey);
                dimensionCount++;
                AddReason(reasonStats, "节点间内弧中点标注成功", edgeCtx);
                Console.WriteLine($"节点间内弧中点标注成功：{edgeCtx}");
            }

            return dimensionCount;
        }
        const double InnerBendArcSkipNearFullCircleFactor = 0.92;
        static bool TryGetInnerBendArcMidpointModel(Face? innerCylinderFace, out double[]? midOut)
        {
            midOut = null;
            if (innerCylinderFace == null) return false;
            if (!TryGetCylinderData(innerCylinderFace, out _, out _, out var innerRadius) || innerRadius < 1e-9)
                return false;

            double radiusTol = Math.Max(innerRadius * 0.06, 5e-5);
            double maxSpanForBendArc = 2.0 * Math.PI * InnerBendArcSkipNearFullCircleFactor;
            Edge? bestEdge = null;
            double bestParamSpan = -1;

            foreach (Edge e in (object[])innerCylinderFace.GetEdges())
            {
                var curve = (Curve)e.GetCurve();
                if (curve == null || !curve.IsCircle()) continue;

                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7) continue;
                double r = cp[6];
                if (Math.Abs(r - innerRadius) > radiusTol) continue;

                curve.GetEndParams(out var t0, out var t1, out _, out _);
                double span = Math.Abs(t1 - t0);
                if (span < 1e-12) continue;
                if (span >= maxSpanForBendArc)
                    continue;

                if (span > bestParamSpan)
                {
                    bestParamSpan = span;
                    bestEdge = e;
                }
            }

            if (bestEdge == null)
                return false;

            var c = (Curve)bestEdge.GetCurve();
            c.GetEndParams(out var p0, out var p1, out _, out _);
            double tMid = (p0 + p1) * 0.5;

            if (!TryCurveEvaluatePoint3D(c, tMid, out var pt))
                return false;

            midOut = pt;
            return true;
        }

        static bool TryCurveEvaluatePoint3D(Curve curve, double t, out double[]? pt)
        {
            pt = null;
            try
            {
                var ev = curve.Evaluate(t);
                if (ev is double[] da && da.Length >= 3)
                {
                    pt = new[] { da[0], da[1], da[2] };
                    return true;
                }

                if (ev is object[] oa && oa.Length >= 3 &&
                    TryCoerceToDouble(oa[0], out var x) &&
                    TryCoerceToDouble(oa[1], out var y) &&
                    TryCoerceToDouble(oa[2], out var z))
                {
                    pt = new[] { x, y, z };
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryCoerceToDouble(object? o, out double v)
        {
            v = 0;
            if (o == null) return false;
            switch (o)
            {
                case double d:
                    v = d;
                    return true;
                case float f:
                    v = f;
                    return true;
                case int i:
                    v = i;
                    return true;
                default:
                    return double.TryParse(o.ToString(), out v);
            }
        }
        static bool TryModelPointToDrawingViewSketchLocal(
            ISldWorks swApp,
            View view,
            ModelDoc2 swModel,
            double[] model3,
            out double[] sketch3,
            out string? transformFailDetail)
        {
            sketch3 = Array.Empty<double>();
            transformFailDetail = null;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    transformFailDetail = "IGetMathUtility 为空";
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(model3);
                if (mp == null)
                {
                    transformFailDetail = "MathUtility.CreatePoint(模型点) 返回空";
                    return false;
                }

                var modelToSheet = (MathTransform)view.ModelToViewTransform;
                if (modelToSheet == null)
                {
                    transformFailDetail = "view.ModelToViewTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(modelToSheet);

                Sketch? sk = null;
                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        sk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                if (sk == null)
                {
                    try
                    {
                        sk = (Sketch)view.GetSketch();
                    }
                    catch
                    {
                        sk = null;
                    }
                }

                if (sk == null)
                {
                    transformFailDetail = "无法取得视图草图(ActiveSketch 与 view.GetSketch 均为空)";
                    return false;
                }

                var sheetToSketch = (MathTransform)sk.ModelToSketchTransform;
                if (sheetToSketch == null)
                {
                    transformFailDetail = "sketch.ModelToSketchTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(sheetToSketch);

                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                {
                    transformFailDetail = "变换后 ArrayData 无效";
                    return false;
                }

                if (double.IsNaN(arr[0]) || double.IsInfinity(arr[0])
                    || double.IsNaN(arr[1]) || double.IsInfinity(arr[1])
                    || double.IsNaN(arr[2]) || double.IsInfinity(arr[2]))
                {
                    transformFailDetail =
                        $"变换后坐标非有限值 ({arr[0]:G},{arr[1]:G},{arr[2]:G})";
                    return false;
                }

                sketch3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }
        static bool TrySheetXYToDrawingViewSketchLocal(
            ISldWorks swApp,
            View view,
            ModelDoc2 swModel,
            double sheetX,
            double sheetY,
            out double[] sketch3,
            out string? transformFailDetail)
        {
            sketch3 = Array.Empty<double>();
            transformFailDetail = null;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    transformFailDetail = "IGetMathUtility 为空";
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(new[] { sheetX, sheetY, 0.0 });
                if (mp == null)
                {
                    transformFailDetail = "MathUtility.CreatePoint(图纸点) 返回空";
                    return false;
                }

                Sketch? sk = null;
                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        sk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                if (sk == null)
                {
                    try
                    {
                        sk = (Sketch)view.GetSketch();
                    }
                    catch
                    {
                        sk = null;
                    }
                }

                if (sk == null)
                {
                    transformFailDetail = "无法取得视图草图(ActiveSketch 与 view.GetSketch 均为空)";
                    return false;
                }

                var sheetToSketch = (MathTransform)sk.ModelToSketchTransform;
                if (sheetToSketch == null)
                {
                    transformFailDetail = "sketch.ModelToSketchTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(sheetToSketch);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                {
                    transformFailDetail = "变换后 ArrayData 无效";
                    return false;
                }

                if (double.IsNaN(arr[0]) || double.IsInfinity(arr[0])
                    || double.IsNaN(arr[1]) || double.IsInfinity(arr[1])
                    || double.IsNaN(arr[2]) || double.IsInfinity(arr[2]))
                {
                    transformFailDetail =
                        $"变换后坐标非有限值 ({arr[0]:G},{arr[1]:G},{arr[2]:G})";
                    return false;
                }

                sketch3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }
        static bool BendDimTryEnterViewSketchForDrawingDebug(
            DrawingDoc drawingDoc,
            ModelDoc2 swModel,
            View view,
            out Sketch? sketch,
            out string? failDetail)
        {
            sketch = null;
            failDetail = null;
            try
            {
                drawingDoc.ActivateView(view.Name);
                sketch = (Sketch)view.GetSketch();
                if (sketch == null)
                {
                    failDetail = "view.GetSketch() 为空";
                    return false;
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
                try
                {
                    swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                }
                catch
                {
                    // 部分版本无需先选视图
                }

                swModel.SketchManager.InsertSketch(true);
                if (swModel.SketchManager.ActiveSketch != null)
                    sketch = (Sketch)swModel.SketchManager.ActiveSketch;

                if (sketch == null)
                {
                    failDetail = "InsertSketch(true) 后 ActiveSketch 仍为空";
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failDetail = ex.Message;
                return false;
            }
        }

        static void BendDimLogSketchCreatePointFailure(
            string pathTag,
            View view,
            double[] modelMeters,
            double[]? sketchLocalMeters,
            string detail)
        {
            static string Mm3(double[] m) =>
                $"({m[0] * 1000:F3},{m[1] * 1000:F3},{m[2] * 1000:F3})";
            string sk = sketchLocalMeters == null
                ? "—"
                : $"({sketchLocalMeters[0]:G9},{sketchLocalMeters[1]:G9},{sketchLocalMeters[2]:G9})";
            Console.WriteLine(
                $"[benddim 草图建点] {pathTag} · 视图「{view?.Name ?? "?"}」 · 模型mm{Mm3(modelMeters)} · 草图局部 {sk} · {detail}");
        }

    }
}