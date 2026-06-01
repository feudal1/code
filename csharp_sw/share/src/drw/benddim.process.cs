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
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            var axis = node.Axis;
            if (axis == null) return 0;
            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            if (!IsBendAxisNormalToDrawingViewPlane(axis, xformData))
            {
                AddReason(reasonStats, "跳过_圆柱轴未垂直于视图平面", nodeCtx);
                return 0;
            }

            var firstLevelFaces = node.FirstLevelFaces;
            var secondaryFaces = node.SecondaryFaces;

            // 6. 为每个一级面找到对应的二级面并标注
            // 使用全局已标注面集合防止重复标注（跨折弯共享）
            int dimensionCount = 0;
            bool bend90Node = BendNodeIsAbout90Degrees(node);
            // 90°：同一节点上同一二级面只尝试一次（对称外一级面否则会重复配对/打日志）
            var attemptedInnerSecondary90 = bend90Node ? new HashSet<int>() : null;

            // 独立阶段：非约 90° 节点内一级面间（边线折弯：图邻接大面 2823 ↔ 内法兰小面 1996，非两个同面积内面）
            if (!bend90Node)
            {
                if (TryResolveInnerInnerFirstLevelPair(node, nodeIndex, graphEdges, out var fa, out var fb) &&
                    fa != null && fb != null)
                {
                    if (fb.GetArea() > fa.GetArea())
                        (fa, fb) = (fb, fa);

                    Console.WriteLine(
                        $"[benddim 内弧一级面间] {nodeCtx}：{fa.GetArea() * 1000000:F2} mm² ↔ {fb.GetArea() * 1000000:F2} mm²（相交面，标角度）");

                    ExitDrawingSketchIfActive(swModel);
                    dimensionCount += TryDimensionNodeInnerInnerFirstLevelPair(
                        swApp, swModel, view, xformData, node, fa, fb, axis, ref textStaggerM, nodeCtx,
                        reasonStats, dimensionedPairs, out _);
                }
                else
                {
                    AddReason(reasonStats, "节点内一级面间_无法解析配对", nodeCtx);
                    Console.WriteLine($"[benddim 内弧一级面间] {nodeCtx}：无法解析大/小一级面配对，跳过");
                }
            }

            // 非约 90°：内弧侧一级面—二级面（外圆柱一级—三级面仅在约 90° 路径）
            if (!bend90Node)
            {
                dimensionCount += ProcessBendNodeNon90InnerFirstSecondary(
                    swApp, swModel, view, xformData, node, nodeIndex, ref textStaggerM,
                    dimensionedPairs, reasonStats);
                return dimensionCount;
            }

            // 约 90°：本折弯外圆柱一级 × 另一侧三级台阶面（同折弯面配对，面去重；不用折弯图邻接逻辑）

            foreach (var firstFace in firstLevelFaces)
            {
                ExitDrawingSketchIfActive(swModel);
                if (!IsOuterCylinderFirstLevelFace(node, firstFace))
                    continue;

                var s1 = (Surface)firstFace.GetSurface();
                if (!s1.IsPlane()) continue;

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

                if (candidates.Count == 0)
                {
                    LogCrossArcNoCandidateDiagnostics(
                        node, firstFace, axis, secondaryFaces, nodeCtx,
                        diagScanned, diagTooClose, diagTooFar, diagNotParallel, diagSameSide,
                        diagInnerArcSubstitute, diagNearestParallelDistMm);
                    AddReason(reasonStats, "三级面_无另一侧候选", nodeCtx);
                    continue;
                }

                candidates = FilterCrossArcSecondariesByStepBand(firstFace, candidates);
                candidates.Sort(CompareCrossArcByStepDistance);

                bool placed = false;
                string? lastBlockReason = null;
                foreach (var cand in candidates)
                {
                    if (bend90Node && attemptedInnerSecondary90 != null)
                    {
                        int secHash = cand.secFace.GetHashCode();
                        if (!attemptedInnerSecondary90.Add(secHash))
                            continue;
                    }

                    if (IsMeasureValueBucketOccupied(cand.dist))
                    {
                        lastBlockReason = $"测量值{cand.dist * 1000:F1}mm与本命令已建尺寸重复";
                        AddReason(reasonStats, "三级面_跳过测量值重复", nodeCtx);
                        continue;
                    }

                    if (TertiaryMatchesInterNodeAttempt(firstFace, cand.secFace, cand.dist))
                    {
                        lastBlockReason = $"面距{cand.dist * 1000:F1}mm与已尝试节点间跨距重复";
                        AddReason(reasonStats, "三级面_跳过节点间已尝试同距", nodeCtx);
                        continue;
                    }

                    if (IsOuterFirstFaceUsedInInterNodeOnBend(interNodeUsedOuterFirstByNode, nodeIndex, firstFace))
                    {
                        foreach (var res in interNodeFaceReservations)
                        {
                            if (res.NodeIndex != nodeIndex || !IsSameFace(res.Face, firstFace))
                                continue;
                            double slack = GetDimensionMatchSlackM(Math.Max(res.DistM, cand.dist));
                            if (Math.Abs(res.DistM - cand.dist) <= slack)
                            {
                                lastBlockReason =
                                    $"外一级已在节点间标过面距{res.DistM * 1000:F1}mm（本候选{cand.dist * 1000:F1}mm）";
                                AddReason(reasonStats, "三级面_跳过节点间已标同距", nodeCtx);
                                continue;
                            }
                        }
                    }

                    ExitDrawingSketchIfActive(swModel);
                    BendDimLogVerbose(
                        $"三级面配对尝试：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ 三级面 {cand.secFace.GetArea() * 1000000:F2} mm^2, 面距 = {cand.dist * 1000:F2} mm（台阶带 {FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm，常见 ~20 mm）");

                    // 标注 - 一级面 + 匹配二级面；仅用各面上非公共棱（交界棱与面距无关，易误拾取）
                    // 约 90° 节点内一级—二级：须保留视图中边线化的短台阶棱（如 1.8mm），否则二级「可见：无」只能走易错的 SelectByRay。
                    bool allowEdgeOnInView = bend90Node || BendNodeAllowsInnerArcCenterSketchDimensions(node);
                    var edgeCandidates1 = CollectOuterFirstParallelFaceNonParallelEdges(
                        node, firstFace, axis, swApp, view, allowEdgeOnInView);
                    var edgeCandidates2 = GetEdgesForDimension(
                        cand.secFace, axis, cand.level, false, swApp, view, allowEdgeOnInView);
                    PruneEdgesOnInnerArcFirstLevelFaces(node, cand.secFace, edgeCandidates2);
                    LogExcludedSharedEdgesBetweenFaces(
                        swApp, view, firstFace, cand.secFace, edgeCandidates1, edgeCandidates2);
                    bool parallelOk =
                        ArePlanesParallelWithinTolerance(firstFace, cand.secFace, ParallelPlaneToleranceDeg);
                    bool bend90 = BendNodeIsAbout90Degrees(node);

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
                        if (bend90)
                        {
                            lastBlockReason = "折弯角约90°一级二级不平行跳过";
                            AddReason(reasonStats, "节点内_90度_一级二级不平行跳过", nodeCtx);
                            continue;
                        }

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

                    string? edgeFailPar = null;
                    bool usedSketchFallback = false;
                    if (bend90 && parallelOk &&
                        TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, firstFace, edgeCandidates1, cand.secFace, edgeCandidates2,
                            cand.dist, ref textStaggerM, out edgeFailPar, skipGlobalMeasureDedup: false,
                            bendAxis: axis, allowParallelPlaneFallback: false,
                            logTag: "三级面·外一级⊥棱中点SelectByRay"))
                    {
                        dimensionedPairs.Add(cand.pairKey);
                        dimensionCount++;
                        placed = true;
                        Console.WriteLine(
                            $"三级面配对成功：外一级⊥棱中点 SelectByRay（面距 {cand.dist * 1000:F2} mm）");
                        AddReason(reasonStats, "三级面_配对成功_外一级⊥棱SelectByRay", nodeCtx);
                        break;
                    }

                    if (!TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                            swApp, swModel, view, firstFace, cand.secFace,
                            edgeCandidates1, edgeCandidates2, ref textStaggerM, out edgeFailPar,
                            out usedSketchFallback,
                            allowHiddenPrimaryEdgeSketchFallback: true,
                            nodeForCoplanarLevel1: node,
                            allowEdgeOnInView: allowEdgeOnInView,
                            innerFirstToSecondaryPair: true,
                            overrideExpectedFaceDistM: cand.dist))
                    {
                        Console.WriteLine($"节点内 SelectByRay 回退未成功：{edgeFailPar}");
                        AddReason(reasonStats, $"节点内_SelectByRay回退失败({edgeFailPar})", nodeCtx);

                        string? arcPtFail = null;
                        string? facePtFbFail = null;
                        if (bend90 &&
                            TryAddParallelPlaneFacePointToPointDimension(
                                swApp, swModel, view, firstFace, cand.secFace, cand.dist, ref textStaggerM,
                                out facePtFbFail, logTag: "三级面·平行面点—点", bendAxis: node.Axis,
                                tryEdgeMidpointsFirst: false, allowNeighborEdgeFallback: false))
                        {
                            dimensionedPairs.Add(cand.pairKey);
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                $"三级面配对成功：边—边失败后已用两面法向拾取点 SelectByRay（面距 {cand.dist * 1000:F2} mm）");
                            AddReason(reasonStats, "三级面_配对成功_平行面点", nodeCtx);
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
                    Console.WriteLine($"三级面配对失败：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2，另一侧三级面候选均不可标注");
                    var tail = lastBlockReason ?? (candidates.Count == 0 ? "无候选" : "未知");
                    AddReason(reasonStats, $"三级面_配对失败(全部候选未通过·末次:{tail})", nodeCtx);
                }
            }

            return dimensionCount;
        }

        const string InterNodeInnerArcToNonSharedFaceDedupeLevel = "节点间内弧点非共边面";
        const string InterNodeInnerArcToNonSharedFaceLogTag = "节点间内弧点—非共边面";
        const string IntraNodeInnerArcToSecondaryLogTag = "节点内内弧点—二级面";

        /// <summary>
        /// 内弧草图点—面：Finalize 以 SW SystemValue 为准（拾取回退到棱/顶点时 BREP 锚点 3D 距或法向距均可与实测差 10+ mm，如 33.5 vs 44.9）。
        /// </summary>
        static bool TryFinalizeInnerArcPointToPlaneDimension(
            ModelDoc2 swModel,
            DisplayDimension? added,
            double brepExpectedDistM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason)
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
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            double expectedM = brepExpectedDistM > 1e-6 ? brepExpectedDistM : measuredM;
            // 点—面：SW 实测值可能与 BREP 法向距差一倍以上（拾到棱/弦长），以 SystemValue 为准，不按期望面距硬拒
            return FinalizeCreatedDimension(
                swModel, added, 0, logTag, leaderSheetX, leaderSheetY, out failReason,
                anchorSeparationM: 0);
        }

        /// <summary>
        /// 内弧草图点—面：第二选集。优先与折弯轴不平行的外一级棱（避免拾到与圆柱相切的平行棱/圆弧）；
        /// 再试垂足 Ray、面内点；平行于折弯轴的棱仅作最后手段。
        /// </summary>
        static bool TrySelectInnerArcPointToPlaneTarget(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face targetFace,
            double[] pickPref,
            double[]? bendAxis,
            bool append,
            out string failDetail,
            out double[]? anchorModelUsed)
        {
            anchorModelUsed = pickPref;
            failDetail = "";

            if (bendAxis != null &&
                TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, bendAxis, append, out failDetail))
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

        /// <summary>内弧草图点 + 目标平面面上拾取点（点—面）；草图点按参考非90°路径按需 CreatePoint。</summary>
        static bool TryAddInnerArcSketchPointToPlaneFacePoint(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] arcModelM,
            Face? measureFaceA,
            Face targetFace,
            double expectedDistM,
            double[]? bendAxis,
            ref double textStaggerM,
            out string failReason,
            string logTag,
            bool finalizeAgainstPlaneNormal = false)
        {
            failReason = "";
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

            // 点—面：期望值为内弧点到目标平面的法向距，拾取点为垂足（勿用面心/面间距，否则 48mm 法向距会误拒 97mm 弦长）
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
                        out var pickAnchor))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (pickAnchor != null)
                    onTarget = pickAnchor;

                if (finalizeAgainstPlaneNormal && !IsModelPointOnTargetPlane(targetFace, onTarget))
                {
                    swModel.ClearSelection2(true);
                    failReason = "拾取锚点不在目标外一级平面上(可能落到圆弧/圆柱)";
                    return false;
                }

                double finalizeExpectedM = 0;
                if (finalizeAgainstPlaneNormal)
                {
                    if (!TryPointToPlaneDistanceM(targetFace, arcModelM, out var planeDistM) || planeDistM < 0.001)
                    {
                        swModel.ClearSelection2(true);
                        failReason = "内弧点到目标面法向距无效";
                        return false;
                    }

                    finalizeExpectedM = planeDistM;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, arcModelM, onTarget, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!TryFinalizeInnerArcPointToPlaneDimension(
                        swModel, added, finalizeExpectedM, logTag, x, y, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
        }

        /// <summary>非约 90° 节点内一级—二级：仅内弧草图点—二级面（点—面）。禁止边—边、两面代表点、二级棱。</summary>
        static int ProcessBendNodeNon90InnerFirstSecondary(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            int nodeIndex,
            ref double textStaggerM,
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

            foreach (var item in secondaryFaces.OrderBy(x => x, Comparer<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>.Create(CompareSecondaryFaceForInnerArcPoint)))
            {
                var secFace = item.face;
                if (secFace == null || !((Surface)secFace.GetSurface()).IsPlane())
                    continue;

                var pairKey = GetFacePairKey(
                    node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                double dist = 0;
                if (!TryPointToPlaneDistanceM(secFace, arcModelM, out dist))
                    continue;

                if (TryAddInnerArcSketchPointToPlaneFacePoint(
                        swApp, swModel, view, arcModelM, innerFirst, secFace, dist, axis,
                        ref textStaggerM, out var fail, IntraNodeInnerArcToSecondaryLogTag))
                {
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetFacePairKey(innerFirst ?? node.InnerCylinderFace, secFace, "节点内一级—二级"));
                    dimensionCount++;
                    AddReason(reasonStats, "节点内_配对成功_内弧点二级面", nodeCtx);
                    Console.WriteLine(
                        $"节点内非90°配对成功（{nodeCtx}）：内弧草图点—二级面 {FormatOuterFirstFaceAreaMm2(secFace)} mm²，面距≈{dist * 1000:F1} mm");
                    break;
                }
                else if (fail != null)
                    AddReason(reasonStats, $"节点内非90_内弧点二级面失败({fail})", nodeCtx);
            }

            return dimensionCount;
        }

        /// <summary>
        /// 图边一侧约 90°、一侧非约 90°：非约 90° 侧内弧草图点 ↔ 约 90° 侧非共边一级面（点—面，非图连接面）。
        /// </summary>
        static int ProcessGraphEdgesMixedInnerArcToOuterFirst(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                ExitDrawingSketchIfActive(swModel);
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);
                bool bendA90 = BendNodeIsAbout90Degrees(nodes[edge.NodeA]);
                bool bendB90 = BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                if (bendA90 == bendB90)
                    continue;

                int non90Idx = bendA90 ? edge.NodeB : edge.NodeA;
                int ninetyIdx = bendA90 ? edge.NodeA : edge.NodeB;
                var non90Node = nodes[non90Idx];
                var ninetyNode = nodes[ninetyIdx];
                Face? connectedOn90 = bendA90 ? edge.ConnectedFirstFaceA : edge.ConnectedFirstFaceB;

                var axisGa = non90Node.Axis;
                var axisGb = ninetyNode.Axis;
                if (axisGa == null || axisGb == null ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGa, xformData) ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGb, xformData))
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_跳过_圆柱轴未垂直于视图", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(non90Node.InnerCylinderFace, out var arcModelM) ||
                    arcModelM == null)
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_非约90侧无弧中点", edgeCtx);
                    continue;
                }

                Face? innerPlane = null;
                foreach (var f in non90Node.FirstLevelFaces)
                {
                    if (f == null || !((Surface)f.GetSurface()).IsPlane())
                        continue;
                    if (non90Node.InnerCylinderFace != null && FacesIntersect(f, non90Node.InnerCylinderFace))
                    {
                        innerPlane = f;
                        break;
                    }
                }

                var targetFaces = new List<Face>();
                void TryAddTargetFace(Face? f)
                {
                    if (f == null || !((Surface)f.GetSurface()).IsPlane())
                        return;
                    if (connectedOn90 != null && IsSameFace(f, connectedOn90))
                        return;
                    if (targetFaces.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                        return;
                    targetFaces.Add(f);
                }

                foreach (var f in ninetyNode.OuterFirstLevelFaces)
                    TryAddTargetFace(f);
                // 约 90° 侧跨节点目标可为内弧一级面（如 25189 mm²），不限于外圆柱一级面
                foreach (var f in GetInnerArcFirstLevelFaces(ninetyNode, ninetyIdx, edges))
                    TryAddTargetFace(f);

                var candidates = new List<(Face face, string pairKey, double dist, bool innerArcFirst)>();
                foreach (var targetFace in targetFaces)
                {
                    bool innerArcFirst = IsInnerArcFirstLevelFace(ninetyNode, targetFace, ninetyIdx, edges);

                    var pairKey = GetFacePairKey(
                        non90Node.InnerCylinderFace, targetFace, InterNodeInnerArcToNonSharedFaceDedupeLevel);
                    if (dimensionedPairs.Contains(pairKey))
                        continue;

                    double dist = 0;
                    if (TryPointToPlaneDistanceM(targetFace, arcModelM, out var dPlane))
                        dist = dPlane;
                    else if (innerPlane != null)
                        dist = FaceToFaceDistance(innerPlane, targetFace, axisGb);
                    else if (non90Node.InnerCylinderFace != null)
                        dist = FaceToFaceDistance(non90Node.InnerCylinderFace, targetFace, axisGb);

                    if (dist < 0.001)
                        continue;

                    candidates.Add((targetFace, pairKey, dist, innerArcFirst));
                }

                if (candidates.Count == 0)
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_无可选一级面", edgeCtx);
                    continue;
                }

                candidates.Sort((a, b) =>
                {
                    if (a.innerArcFirst != b.innerArcFirst)
                        return b.innerArcFirst.CompareTo(a.innerArcFirst);
                    return a.dist.CompareTo(b.dist);
                });
                bool placed = false;
                string? lastFail = null;
                foreach (var cand in candidates)
                {
                    double areaMm2 = cand.face.GetArea() * 1000000;
                    string faceRole = cand.innerArcFirst
                        ? "内弧一级"
                        : (IsOuterCylinderFirstLevelFace(ninetyNode, cand.face) ? "外一级" : "一级");
                    Console.WriteLine(
                        $"[benddim 节点间内弧点—非共边面] {edgeCtx} · {faceRole} {areaMm2:F2} mm² · 面距≈{cand.dist * 1000:F2} mm");

                    if (!TryAddInnerArcSketchPointToPlaneFacePoint(
                            swApp, swModel, view, arcModelM, innerPlane, cand.face, cand.dist, axisGb,
                            ref textStaggerM, out lastFail, InterNodeInnerArcToNonSharedFaceLogTag,
                            finalizeAgainstPlaneNormal: true))
                    {
                        AddReason(reasonStats, $"节点间内弧点非共边面_{lastFail}", edgeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(cand.pairKey);
                    if (IsOuterCylinderFirstLevelFace(ninetyNode, cand.face))
                        RecordInterNodeOuterFirstFaceUsed(
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                            ninetyIdx, cand.face, non90Idx, edge, cand.dist);
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点间内弧点非共边面_配对成功", edgeCtx);
                    Console.WriteLine(
                        $"节点间内弧点—非共边面配对成功：{edgeCtx}，一级 {areaMm2:F2} mm²，面距≈{cand.dist * 1000:F2} mm");
                    break;
                }

                if (!placed)
                    AddReason(reasonStats, $"节点间内弧点非共边面_配对失败(末次:{lastFail ?? "未知"})", edgeCtx);
            }

            return dimensionCount;
        }

        static int ProcessGraphEdges(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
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
                if (!IsBendAxisNormalToDrawingViewPlane(axisA, xformData) ||
                    axisB == null || !IsBendAxisNormalToDrawingViewPlane(axisB, xformData))
                {
                    AddReason(reasonStats, "节点间_跳过_一侧或两侧圆柱轴未垂直于视图平面", edgeCtx);
                    continue;
                }

                bool bendA90 = BendNodeIsAbout90Degrees(nodes[edge.NodeA]);
                bool bendB90 = BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                if (!bendA90 && !bendB90)
                {
                    AddReason(reasonStats, "节点间_双侧非约90留内弧草图双点", edgeCtx);
                    continue;
                }

                if (!bendA90 || !bendB90)
                {
                    AddReason(reasonStats, "节点间_约90与非约90留内弧点非共边面", edgeCtx);
                    continue;
                }

                // 双侧约 90° 节点间：完全跳过连接面，只处理两节点外圆柱来源一级面中的非连接面配对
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
                    if (IsSameFace(faceA, connectedFaceA)) continue;
                    foreach (var faceB in nodeBOuterFaces)
                    {
                        if (IsSameFace(faceB, connectedFaceB)) continue;
                        if (IsSameFace(faceA, faceB)) continue;
                        if (FacesIntersect(faceA, faceB)) continue;

                        var pairKey = GetFacePairKey(faceA, faceB, "节点间外圆柱非连接一级面");
                        if (dimensionedPairs.Contains(pairKey)) continue;

                        if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                            continue;

                        double dist = FaceToFaceDistanceInterNode(faceA, faceB, axisA);
                        if (dist < 0.001)
                            continue;

                        pairCandidates.Add((faceA, faceB, pairKey, dist));
                    }
                }

                if (pairCandidates.Count == 0)
                {
                    Console.WriteLine($"节点间未找到可标注的外圆柱非连接面配对：NodeA={edge.NodeA}, NodeB={edge.NodeB}");
                    AddReason(reasonStats, "节点间_无可标注面配对", edgeCtx);
                    continue;
                }

                const double nominalStepM = 0.02;
                pairCandidates.Sort((a, b) =>
                {
                    bool aBand = IsStepBandDistanceM(a.dist);
                    bool bBand = IsStepBandDistanceM(b.dist);
                    if (aBand != bBand)
                        return bBand.CompareTo(aBand);
                    if (aBand)
                        return Math.Abs(a.dist - nominalStepM).CompareTo(Math.Abs(b.dist - nominalStepM));
                    return b.dist.CompareTo(a.dist);
                });
                bool placed = false;
                string? lastInterFail = null;
                foreach (var candidate in pairCandidates)
                {
                    var areaA = candidate.faceA.GetArea() * 1000000;
                    var areaB = candidate.faceB.GetArea() * 1000000;
                    GetParallelPlaneDistanceBreakdownM(
                        candidate.faceA, candidate.faceB, axisA,
                        out var dp, out var da, out var di, out var dv, out var dk, out _, out _);
                    Console.WriteLine(
                        $"[benddim 节点间面距] {edgeCtx} · A={areaA:F2} B={areaB:F2} mm² · 采用={candidate.dist * 1000:F2} mm"
                        + $" · 分解 法向{dp * 1000:F1} 沿折弯{da * 1000:F1} 面内{di * 1000:F1} 顶点{dv * 1000:F1} Pick{dk * 1000:F1}");

                    var spanAugment = new List<Face>();
                    spanAugment.AddRange(nodeAOuterFaces);
                    spanAugment.AddRange(nodeBOuterFaces);
                    if (!TryAddDimension(
                            swApp, swModel, view, xformData, candidate.faceA, candidate.faceB, axisA,
                            "节点间外圆柱非连接一级面", ref textStaggerM, out var failReason,
                            allowEdgeOnInView: true, coplanarSpanAugmentFaces: spanAugment,
                            skipGlobalMeasureDedup: false, bendNodeA: nodes[edge.NodeA], bendNodeB: nodes[edge.NodeB],
                            interNodeDebugCtx: edgeCtx, interNodeNodeIndexA: edge.NodeA, interNodeNodeIndexB: edge.NodeB))
                    {
                        lastInterFail = failReason;
                        AddReason(reasonStats, $"节点间_{failReason}", edgeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(candidate.pairKey);
                    RecordInterNodeMeasureAttempt(candidate.dist, areaA, areaB);
                    RecordInterNodeOuterFirstFaceUsed(
                        interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                        edge.NodeA, candidate.faceA, edge.NodeB, edge, candidate.dist);
                    RecordInterNodeOuterFirstFaceUsed(
                        interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                        edge.NodeB, candidate.faceB, edge.NodeA, edge, candidate.dist);
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点间_配对成功", edgeCtx);
                    Console.WriteLine(
                        $"节点间配对成功：NodeA={edge.NodeA}, NodeB={edge.NodeB}, A面积={areaA:F2} mm^2, B面积={areaB:F2} mm^2（仅各自折弯上的该外一级面不再参与本节点内跨折弯一级—二级）");
                    break;
                }

                if (!placed)
                {
                    Console.WriteLine($"节点间配对失败：NodeA={edge.NodeA}, NodeB={edge.NodeB}，候选均不可标注");
                    var tail = lastInterFail ?? "未知";
                    AddReason(reasonStats, $"节点间_配对失败(全部候选未通过·末次:{tail})", edgeCtx);
                }
            }
            return dimensionCount;
        }

        /// <summary>
        /// 非约 90°：在视图草图按需 CreatePoint，退出后用草图坐标/模型坐标重找 SketchPoint（与参考非90°路径一致）。
        /// </summary>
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
            swModel.ClearSelection2(true);

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                var fingerprintsBefore = GetSketchPointFingerprints((Sketch)view.GetSketch());
                swModel.SketchManager.InsertSketch(true);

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

                Sketch? activeSk = null;
                try
                {
                    activeSk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                SketchPoint? resolved = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skCoords, retPt, null, SketchPointPickSketchSpaceTolM);

                swModel.SketchManager.InsertSketch(false);

                var vSketch = (Sketch)view.GetSketch();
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
            catch (Exception ex)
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
            catch (Exception ex)
            {
                failDetail = "Select4草图点异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 非约 90° 节点间：图边相连的两折弯，在同一视图草图建两侧内圆弧中点并标两点距离（退出草图后按坐标重找 SketchPoint 再选）。
        /// </summary>
        static int ProcessGraphEdgesInnerArcMidpointDimensions(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> doneKeys,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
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
                if (axisGa == null || axisGb == null ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGa, xformData) ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGb, xformData))
                {
                    AddReason(reasonStats, "节点间内弧中点_跳过_一侧或两侧圆柱轴未垂直于视图平面", edgeCtx);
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
                        swApp, swModel, view, ma, mb, ref textStaggerM, out var fail))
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

        /// <summary>内圆柱面上与折弯轮廓相关的圆弧边：排除近整圆（拓扑缝），避免用其参数中点误标到非折弯弧位置。</summary>
        const double InnerBendArcSkipNearFullCircleFactor = 0.92;

        /// <summary>
        /// 内圆柱面上与内半径一致的圆/圆弧边中，在「非近整圆」的边里取参数跨度最大的一条（通常为折弯轮廓弧），
        /// 用曲线参数中点 <see cref="Curve.Evaluate"/> 得到弧线上的中点（非圆心）。
        /// 不再使用圆柱轴向带中点作后备：该点不在折弯内圆弧上，会导致多标一个「非弧中点」。
        /// </summary>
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

        /// <summary>
        /// 将零件模型空间点变到「当前工程图视图草图」局部坐标：先 IView.ModelToViewTransform（模型→图纸/视图在图纸上的位置），
        /// 再 ISketch.ModelToSketchTransform（图纸上的视图区域→该视图草图局部）。仅用第一步时 CreatePoint 会偏位。
        /// </summary>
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
            catch (Exception ex)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>图纸 XY（ModelToView 输出，Z=0）→ 视图草图局部；边线棱建点应走此路径，避免 3D 中点经两次变换偏位。</summary>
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
            catch (Exception ex)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>进入工程图视图草图编辑（InsertSketch true），供调试建点；勿在无活动草图时盲目 InsertSketch(false)。</summary>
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
            catch (Exception ex)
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

        static void ExitDrawingSketchIfActive(ModelDoc2 swModel)
        {
            try
            {
                try
                {
                    swModel.SketchManager.AddToDB = false;
                }
                catch
                {
                    // ignored
                }

                // 非 90° 走「视图草图建点」路径时，若未完全退出编辑草图或 AddToDB 残留为 true，后续边到边 AddDimension2 会全部失败
                for (int i = 0; i < 6; i++)
                {
                    try
                    {
                        if (swModel.SketchManager.ActiveSketch == null)
                            break;
                        swModel.SketchManager.InsertSketch(false);
                    }
                    catch
                    {
                        break;
                    }
                }

                try
                {
                    swModel.ClearSelection2(true);
                }
                catch
                {
                    // ignored
                }
            }
            catch
            {
                // ignored
            }
        }

        static List<SketchPoint> CollectSketchPointsFromSketch(Sketch sketch)
        {
            var list = new List<SketchPoint>();
            if (sketch == null) return list;
            try
            {
                object? raw = null;
                try
                {
                    raw = sketch.GetSketchPoints();
                }
                catch
                {
                    // ignored
                }

                if (raw == null)
                {
                    try
                    {
                        raw = sketch.GetSketchPoints2();
                    }
                    catch
                    {
                        // ignored — 当前互操作无带参数的 GetSketchPoints2 重载
                    }
                }

                if (raw is object[] arr)
                {
                    foreach (var o in arr)
                    {
                        if (o == null) continue;
                        if (o is SketchPoint sp)
                        {
                            list.Add(sp);
                            continue;
                        }

                        try
                        {
                            list.Add((SketchPoint)o);
                        }
                        catch
                        {
                            // ignored — 部分 SW 版本返回非 SketchPoint 的 dispatch
                        }
                    }
                }
                else if (raw is SketchPoint single)
                {
                    list.Add(single);
                }
            }
            catch
            {
                // ignored
            }

            return list;
        }

        static SketchPoint? TryCoerceCreatePointResultToSketchPoint(object? createPointReturn)
        {
            if (createPointReturn == null) return null;
            if (createPointReturn is SketchPoint sp) return sp;
            try
            {
                return (SketchPoint)createPointReturn;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>仍在编辑视图草图时解析刚 CreatePoint 的点：优先 API 返回值，其次枚举（退出后 GetSketchPoints 常为空）。</summary>
        static SketchPoint? ResolveCreatedSketchPointWhileSketchActive(
            Sketch? activeSketch,
            HashSet<string> fingerprintsBefore,
            double[] sketchLocalUsedAtCreate,
            object? createPointReturn,
            SketchPoint? exclude,
            double sketchSpaceTolM)
        {
            var fromApi = TryCoerceCreatePointResultToSketchPoint(createPointReturn);
            if (fromApi != null)
                return fromApi;

            if (activeSketch == null)
                return null;

            var picked = PickSketchPointNearestCreatedLocal(
                activeSketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: true);
            if (picked != null)
                return picked;

            return PickSketchPointNearestCreatedLocal(
                activeSketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: false);
        }

        static string SketchPointFingerprint(SketchPoint sp)
        {
            return $"{Math.Round(sp.X, 9)}|{Math.Round(sp.Y, 9)}|{Math.Round(sp.Z, 9)}";
        }

        static HashSet<string> GetSketchPointFingerprints(Sketch? sketch)
        {
            var hs = new HashSet<string>();
            if (sketch == null) return hs;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                try
                {
                    hs.Add(SketchPointFingerprint(sp));
                }
                catch
                {
                    // ignored
                }
            }

            return hs;
        }

        /// <summary>视图草图局部坐标 → 零件模型坐标（与 TryModelPointToDrawingViewSketchLocal 互逆）。</summary>
        static bool TrySketchLocalToModelPoint(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            double[] sketchLocal3,
            out double[]? model3)
        {
            model3 = null;
            try
            {
                var math = swApp.IGetMathUtility();
                var mp = (MathPoint)math.CreatePoint(sketchLocal3);
                var skInv = ((MathTransform)sketch.ModelToSketchTransform).Inverse();
                mp = (MathPoint)mp.MultiplyTransform(skInv);
                var viewInv = ((MathTransform)view.ModelToViewTransform).Inverse();
                mp = (MathPoint)mp.MultiplyTransform(viewInv);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3) return false;
                model3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 在视图草图点中选取「本轮新建」或「模型位置与目标一致」的点；避免误选视图自带投影/一级面边端点（仅用草图距离最近会错）。
        /// </summary>
        static SketchPoint? PickSketchPointForModelTarget(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double modelMatchTolM,
            bool newPointsOnly)
        {
            SketchPoint? best = null;
            double bestErr = double.MaxValue;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                if (exclude != null && ReferenceEquals(sp, exclude)) continue;
                try
                {
                    string fp = SketchPointFingerprint(sp);
                    if (newPointsOnly && fingerprintsBeforeCreate.Contains(fp))
                        continue;

                    if (!TrySketchLocalToModelPoint(swApp, view, sketch, new[] { sp.X, sp.Y, sp.Z }, out var pm) ||
                        pm == null)
                        continue;

                    double err = Distance3D(pm, modelTarget);
                    if (err < bestErr && err <= modelMatchTolM)
                    {
                        bestErr = err;
                        best = sp;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return best;
        }

        static SketchPoint? PickSketchPointForModelTargetWithFallback(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double modelMatchTolM)
        {
            var p = PickSketchPointForModelTarget(
                swApp, view, sketch, fingerprintsBeforeCreate, modelTarget, exclude, modelMatchTolM, newPointsOnly: true);
            if (p != null) return p;
            return PickSketchPointForModelTarget(
                swApp, view, sketch, fingerprintsBeforeCreate, modelTarget, exclude, modelMatchTolM, newPointsOnly: false);
        }

        /// <summary>
        /// 用 CreatePoint 时传入的草图局部坐标匹配点（与 TrySketchLocalToModelPoint 逆变换解耦，避免「点画对但模型校验失败」）。
        /// </summary>
        static SketchPoint? PickSketchPointNearestCreatedLocal(
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] sketchTarget3,
            SketchPoint? exclude,
            double absTolM,
            bool newPointsOnly)
        {
            SketchPoint? best = null;
            double bestD2 = double.MaxValue;
            double tol2 = absTolM * absTolM;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                if (exclude != null && ReferenceEquals(sp, exclude)) continue;
                try
                {
                    string fp = SketchPointFingerprint(sp);
                    if (newPointsOnly && fingerprintsBeforeCreate.Contains(fp))
                        continue;

                    double dx = sp.X - sketchTarget3[0];
                    double dy = sp.Y - sketchTarget3[1];
                    double dz = sp.Z - sketchTarget3[2];
                    double d2 = dx * dx + dy * dy + dz * dz;
                    double d2xy = dx * dx + dy * dy;
                    bool ok3 = d2 <= tol2;
                    bool okPlanar = d2xy <= tol2 && Math.Abs(dz) <= SketchPointPickZSlackM;
                    if (!ok3 && !okPlanar)
                        continue;

                    double score = ok3 ? d2 : d2xy;
                    if (score < bestD2)
                    {
                        bestD2 = score;
                        best = sp;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return best;
        }

        /// <summary>退出草图后解析新建点：优先草图坐标，其次模型坐标匹配，最后放宽指纹再试草图坐标。</summary>
        static SketchPoint? ResolveSketchPointAfterCreate(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBefore,
            double[] sketchLocalUsedAtCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double sketchSpaceTolM,
            double modelMatchTolM)
        {
            var bySketch = PickSketchPointNearestCreatedLocal(
                sketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: true);
            if (bySketch != null)
                return bySketch;

            var byModel = PickSketchPointForModelTargetWithFallback(
                swApp, view, sketch, fingerprintsBefore, modelTarget, exclude, modelMatchTolM);
            if (byModel != null)
                return byModel;

            return PickSketchPointNearestCreatedLocal(
                sketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: false);
        }

        /// <summary>工程图视图草图上的点：用 <see cref="SketchPoint.Select4"/>，不能强转为 <see cref="Entity"/>（E_NOINTERFACE）。</summary>
        static void SelectSketchPointInView(SketchPoint sp, bool append, SelectData selData)
        {
            sp.Select4(append, selData);
        }

        /// <summary>先在同一视图草图建两点，退出草图后重取 SketchPoint，再标点点距离（非约 90° 节点间双内弧点 / 约 90° 外一级顶点跨距）。</summary>
        static bool TryCreateTwoSketchPointsThenPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelA,
            double[] modelB,
            ref double textStaggerM,
            out string failReason,
            double? finalizeExpectedDistM = null,
            string logTag = "内弧草图双点",
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)swModel.SelectionManager;

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                var fingerprintsBefore = GetSketchPointFingerprints((Sketch)view.GetSketch());
                swModel.SketchManager.InsertSketch(true);

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelA, out var skA, out var tfA))
                {
                    failReason = "点A模型到草图坐标失败(" + (tfA ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure("节点间/双点·点A变换", view, modelA, null, tfA ?? "");
                    return false;
                }

                swModel.SketchManager.AddToDB = true;
                object? retA = swModel.SketchManager.CreatePoint(skA[0], skA[1], skA[2]);
                if (retA == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint_A失败";
                    BendDimLogSketchCreatePointFailure(
                        "节点间/双点·CreatePoint_A",
                        view, modelA, skA, "SketchManager.CreatePoint 返回 null（草图可能未进入编辑/坐标越界/互操作状态异常）");
                    return false;
                }

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelB, out var skB, out var tfB))
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "点B模型到草图坐标失败(" + (tfB ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure("节点间/双点·点B变换", view, modelB, null, tfB ?? "");
                    return false;
                }

                object? retB = swModel.SketchManager.CreatePoint(skB[0], skB[1], skB[2]);
                if (retB == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint_B失败";
                    BendDimLogSketchCreatePointFailure(
                        "节点间/双点·CreatePoint_B",
                        view, modelB, skB, "SketchManager.CreatePoint 返回 null");
                    return false;
                }

                swModel.SketchManager.AddToDB = false;

                Sketch? activeSk = null;
                try
                {
                    activeSk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                SketchPoint? spA = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skA, retA, null, SketchPointPickSketchSpaceTolM);
                SketchPoint? spB = spA != null
                    ? ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, spA, SketchPointPickSketchSpaceTolM)
                    : ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, null, SketchPointPickSketchSpaceTolM);

                swModel.SketchManager.InsertSketch(false);

                var vSketch = (Sketch)view.GetSketch();
                if (vSketch == null)
                {
                    failReason = "退出草图后无法取视图草图";
                    return false;
                }

                const double modelPickTolM = 0.006;
                if (spA == null)
                {
                    spA = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skA, modelA, null,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (spB == null)
                {
                    spB = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skB, modelB, spA,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (spA == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] 双点距·点A 未匹配 · 视图「{view.Name}」 · 模型mm({modelA[0] * 1000:F3},{modelA[1] * 1000:F3},{modelA[2] * 1000:F3}) · 草图局部({skA[0]:G9},{skA[1]:G9},{skA[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点A(草图坐标/模型校验)";
                    return false;
                }

                if (spB == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] 双点距·点B 未匹配 · 视图「{view.Name}」 · 模型mm({modelB[0] * 1000:F3},{modelB[1] * 1000:F3},{modelB[2] * 1000:F3}) · 草图局部({skB[0]:G9},{skB[1]:G9},{skB[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点B(草图坐标/模型校验)";
                    return false;
                }

                swModel.ClearSelection2(true);
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchPointInView(spA, false, selData);
                SelectSketchPointInView(spB, true, selData);

                double expectedDistM = finalizeExpectedDistM ?? Distance3D(modelA, modelB);
                double anchorSepM = Distance3D(modelA, modelB);
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, modelA, modelB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    SelectSketchPointInView(spB, false, selData);
                    SelectSketchPointInView(spA, true, selData);
                    added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                }

                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空";
                    return false;
                }

                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSepM,
                        registerUniqueMeasure: registerUniqueMeasure))
                {
                    if (string.IsNullOrEmpty(failReason))
                        failReason = "AddDimension2返回空";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>
        /// 本折弯外一级（与 host 法向平行）上所有与折弯轴不平行的直线棱，供 SelectByRay 锚点。
        /// </summary>
        static List<Edge> CollectOuterFirstParallelFaceNonParallelEdges(
            BendNode node,
            Face hostOuterFirst,
            double[]? bendAxis,
            ISldWorks swApp,
            View view,
            bool allowEdgeOnInView)
        {
            var list = new List<Edge>();
            var seen = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());

            void AddFromFace(Face? f)
            {
                if (f == null || hostOuterFirst == null)
                    return;
                if (!ArePlanesParallelWithinTolerance(f, hostOuterFirst, ParallelPlaneToleranceDeg))
                    return;
                foreach (var e in GetEdgesForDimension(
                             f, bendAxis, "", false, swApp, view, allowEdgeOnInView, logCandidates: false))
                {
                    if (e != null && seen.Add(e))
                        list.Add(e);
                }
            }

            AddFromFace(hostOuterFirst);
            if (node.OuterFirstLevelFaces != null)
            {
                foreach (var f in node.OuterFirstLevelFaces)
                    AddFromFace(f);
            }

            PruneEdgesOnInnerArcFirstLevelFaces(node, hostOuterFirst, list);
            return list;
        }

        /// <summary>
        /// 节点间外一级：收集与折弯轴不平行的直线棱；不足时从同节点共面外一级及 span 面补扫。
        /// </summary>
        static void CollectInterNodeNonParallelEdgeCandidates(
            Face hostFace,
            BendNode? bendNode,
            double[]? bendAxis,
            IEnumerable<Face>? spanAugmentFaces,
            List<Edge> into,
            ISldWorks swApp,
            View view,
            bool allowEdgeOnInView)
        {
            var seen = new HashSet<Edge>(into);

            void AddFromFace(Face? f)
            {
                if (f == null)
                    return;
                foreach (var e in GetEdgesForDimension(
                             f, bendAxis, "", allowParallelEdges: false, swApp, view, allowEdgeOnInView,
                             logCandidates: false))
                {
                    if (e != null && seen.Add(e))
                        into.Add(e);
                }
            }

            AddFromFace(hostFace);
            if (bendNode?.OuterFirstLevelFaces != null)
            {
                foreach (var f in bendNode.OuterFirstLevelFaces)
                {
                    if (f == null || ReferenceEquals(f, hostFace))
                        continue;
                    if (!ArePlanesParallelWithinTolerance(f, hostFace, ParallelPlaneToleranceDeg))
                        continue;
                    AddFromFace(f);
                }
            }

            if (spanAugmentFaces == null)
                return;
            foreach (var f in spanAugmentFaces)
            {
                if (f == null || ReferenceEquals(f, hostFace))
                    continue;
                if (!ArePlanesParallelWithinTolerance(f, hostFace, ParallelPlaneToleranceDeg))
                    continue;
                AddFromFace(f);
            }
        }

        /// <summary>
        /// 约 90° 节点间外一级跨距：两面最近顶点在视图草图建双点标距（仅作最后手段，尺寸易不平行）。
        /// </summary>
        static bool TryAddInterNodeOuterFirstVertexSketchDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            failReason = "";
            double dVtx = MinVertexSeparationBetweenFacesM(faceA, faceB, out var va, out var vb);
            if (va == null || vb == null || dVtx < 1e-6)
            {
                failReason = "外一级顶点对无效";
                return false;
            }

            double slack = Math.Max(GetDimensionMatchSlackM(expectedDistM), 0.002);
            if (expectedDistM > 1e-6 && Math.Abs(dVtx - expectedDistM) > slack)
            {
                failReason =
                    $"顶点距{dVtx * 1000:F2}mm与面距{expectedDistM * 1000:F2}mm不符";
                return false;
            }

            if (!TryCreateTwoSketchPointsThenPointToPointDimension(
                    swApp, swModel, view, va, vb, ref textStaggerM, out failReason,
                    finalizeExpectedDistM: expectedDistM,
                    logTag: "节点间·外一级顶点草图双点",
                    registerUniqueMeasure: !skipGlobalMeasureDedup))
                return false;

            Console.WriteLine(
                $"  [节点间·外一级顶点草图双点] 成功 · 面距≈{expectedDistM * 1000:F1}mm · 顶点3D≈{dVtx * 1000:F1}mm");
            return true;
        }

        static string GetInnerArcSecondaryAttemptKey(Face? innerCylinderFace, Face? secondaryFace) =>
            innerCylinderFace != null && secondaryFace != null
                ? GetFacePairKey(innerCylinderFace, secondaryFace, InnerArcPointSecondaryDedupeLevel) + BendDimAttemptedPairSuffix
                : "";

        static string GetFirstSecondaryFacePointAttemptKey(Face firstFace, Face secFace) =>
            GetFacePairKey(firstFace, secFace, FirstSecondaryFacePointDedupeLevel) + BendDimAttemptedPairSuffix;

        /// <summary>在面上找距模型点最近的直棱（点到棱段距离；节点间可含平行于折弯轴的棱）。</summary>
        static bool TryFindEdgeOnFaceNearModelPoint(
            Face face,
            double[] target,
            double[]? bendAxis,
            out Edge? edge,
            bool includeParallelToBendAxis = false,
            double maxDistM = 0.003)
        {
            edge = null;
            if (face == null || target == null || target.Length < 3)
                return false;

            double best = double.MaxValue;
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (e == null)
                    continue;
                if (!includeParallelToBendAxis && bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis))
                    continue;
                if (!EdgeIsAdjacentToFace(e, face))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out _))
                    continue;
                double d = MinDistancePointToSegment(target, p0, p1);
                if (d < best)
                {
                    best = d;
                    edge = e;
                }
            }

            return edge != null && best <= maxDistM;
        }

        static bool TryFindEdgeOnFaceNearestToModelPoint(
            Face face,
            double[] target,
            double[]? bendAxis,
            out Edge? edge,
            out double[]? edgeMid)
        {
            edgeMid = null;
            if (TryFindEdgeOnFaceNearModelPoint(face, target, bendAxis, out edge, false, 0.05))
            {
                if (edge != null && TryGetEdgeMidpointModel(edge, out edgeMid))
                    return true;
            }

            edge = null;
            return false;
        }

        /// <summary>两面候选棱按棱中点沿测量方向距与期望面距偏差排序，逐一边—边（不再用「距拾取点最近棱」，避免 56.6mm 面距误选 40mm 分量棱）。</summary>
        static bool TryAddDimensionViaRankedMidpointEdgePairs(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            List<Edge> edgeCandidatesA,
            Face faceB,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            string logTag = "棱中点—棱",
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null)
        {
            failReason = "";
            bool interNodeDirect = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            var rankedPairs = new List<(Edge ea, Edge eb, double midSep, double sepErr)>();
            double slack = expectedDistM > 1e-6 ? GetDimensionMatchSlackM(expectedDistM) : BendDimMeasureMaxDeviationM;

            foreach (var ea in edgeCandidatesA)
            {
                if (ea == null || !EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in edgeCandidatesB)
                {
                    if (eb == null || !EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    double midSep = 0;
                    if (!TryGetEdgeMidpointSeparationM(
                            ea, eb, swApp, view, out _, out _, out midSep, faceA, faceB, bendAxis, expectedDistM))
                    {
                        if (!interNodeDirect)
                            continue;
                    }

                    double sepErr = interNodeDirect ? 0 : Math.Abs(midSep - expectedDistM);
                    rankedPairs.Add((ea, eb, midSep, sepErr));
                }
            }

            if (rankedPairs.Count == 0)
            {
                failReason = "无棱中点配对";
                return false;
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            string? lastFail = null;
            int attempts = 0;
            foreach (var (ea, eb, midSep, sepErr) in rankedPairs)
            {
                if (!interNodeDirect && expectedDistM > 1e-6 && sepErr > slack * 4 && attempts > 12)
                    break;
                attempts++;
                if (TryAddDimensionBetweenEdgesOnFaces(
                        swApp, swModel, view, faceA, ea, faceB, eb, expectedDistM, ref textStaggerM, out var oneFail,
                        logTag, skipGlobalMeasureDedup, bendAxis))
                {
                    Console.WriteLine(
                        $"  [{logTag}] 配对成功（{rankedPairs.Count} 组候选，棱中点距≈{midSep * 1000:F1}mm，面距≈{expectedDistM * 1000:F1}mm）");
                    failReason = "";
                    return true;
                }

                lastFail = oneFail;
            }

            failReason = lastFail ?? "棱中点—棱均未成功";
            return false;
        }

        /// <summary>平行面回退：在两面候选棱中按棱中点 3D 距选边—边（不再按距拾取点最近单棱）。</summary>
        static bool TryAddDimensionViaNearestEdgesToAnchorPoints(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double[] anchorA,
            double[] anchorB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            string logTag = "拾取点邻棱—棱",
            double[]? bendAxis = null)
        {
            failReason = "";
            var candA = GetEdgesForDimension(faceA, bendAxis, "", false, swApp, view);
            var candB = GetEdgesForDimension(faceB, bendAxis, "", false, swApp, view);
            PruneEdgesSharedWithOtherFace(candA, faceB);
            PruneEdgesSharedWithOtherFace(candB, faceA);
            if (candA.Count == 0 || candB.Count == 0)
            {
                failReason = "拾取点邻棱未找到";
                return false;
            }

            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, candA, faceB, candB, expectedDistM, ref textStaggerM, out failReason,
                logTag, skipGlobalMeasureDedup, bendAxis);
        }

        /// <summary>节点间：校验顶点拾取点与面距一致后，走棱中点 3D 距排序边—边（不再按距顶点最近单棱）。</summary>
        static bool TryAddInterNodeDimensionViaVertexAnchors(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> edgeCandidatesA,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            double[]? bendAxis,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            failReason = "";
            if (!TryGetParallelPlaneDimensionAnchorPoints(
                    faceA, faceB, expectedDistM, bendAxis, out var va, out var vb) ||
                va == null || vb == null)
            {
                failReason = "顶点拾取点无效";
                return false;
            }

            if (!AreModelPointsPlausibleForHiddenFallback(
                    va, vb, expectedDistM, out var vtxSep, swApp, view, faceA, faceB, bendAxis,
                    interNodePair: true))
            {
                failReason = $"顶点距{vtxSep * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM,
                ref textStaggerM, out failReason, "节点间·顶点邻棱", skipGlobalMeasureDedup, bendAxis);
        }

        /// <summary>节点间：两面候选棱按棱中点 3D 距与期望面距偏差排序，逐一尝试边—边。</summary>
        static bool TryAddInterNodeDimensionViaRankedEdgeMidpoints(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            List<Edge> edgeCandidatesA,
            Face faceB,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            double[]? bendAxis,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM,
                ref textStaggerM, out failReason, "节点间·非平行棱中点SelectByRay", skipGlobalMeasureDedup, bendAxis);
        }

        /// <summary>
        /// 两平行面拾取点对：优先与 <paramref name="expectedDistM"/> 一致的顶点对/法向距/沿折弯测量方向偏移（避免板厚 1.8mm 误当 40mm）。
        /// </summary>
        static bool TryGetParallelPlaneDimensionAnchorPoints(
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            out double[]? pointOnA,
            out double[]? pointOnB)
        {
            pointOnA = pointOnB = null;
            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;
            if (!TryGetFaceInteriorPoint(faceA, out pointOnA) || pointOnA == null)
                return false;
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return false;

            if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null)
            {
                double dot = (probeB[0] - pointOnA[0]) * nx + (probeB[1] - pointOnA[1]) * ny +
                             (probeB[2] - pointOnA[2]) * nz;
                if (dot < 0)
                {
                    nx = -nx;
                    ny = -ny;
                    nz = -nz;
                }
            }

            double slack = expectedDistM > 1e-6 ? GetDimensionMatchSlackM(expectedDistM) : BendDimMeasureMaxDeviationM;
            double vtxSlack = Math.Max(slack, 0.002);

            double dVtx = MinVertexSeparationBetweenFacesM(faceA, faceB, out var vtxA, out var vtxB);
            if (expectedDistM > 1e-6 && vtxA != null && vtxB != null && dVtx > 1e-9 &&
                Math.Abs(dVtx - expectedDistM) <= vtxSlack)
            {
                pointOnA = vtxA;
                pointOnB = vtxB;
                return true;
            }

            if (TryPointToPlaneDistanceM(faceB, pointOnA, out var dPerp) && dPerp > 1e-9 &&
                (expectedDistM <= 1e-6 || Math.Abs(dPerp - expectedDistM) <= slack))
            {
                pointOnB = new[]
                {
                    pointOnA[0] + nx * dPerp,
                    pointOnA[1] + ny * dPerp,
                    pointOnA[2] + nz * dPerp
                };
                return true;
            }

            if (expectedDistM > 1e-6 && bendAxis != null &&
                TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) && dimDir != null)
            {
                if (probeB != null)
                {
                    double along = (probeB[0] - pointOnA[0]) * dimDir[0] +
                                   (probeB[1] - pointOnA[1]) * dimDir[1] +
                                   (probeB[2] - pointOnA[2]) * dimDir[2];
                    if (along < 0)
                        dimDir = new[] { -dimDir[0], -dimDir[1], -dimDir[2] };
                }

                var pbGuess = new[]
                {
                    pointOnA[0] + dimDir[0] * expectedDistM,
                    pointOnA[1] + dimDir[1] * expectedDistM,
                    pointOnA[2] + dimDir[2] * expectedDistM
                };
                if (TrySnapModelPointOntoFacePlane(faceB, pbGuess, out var snapped) && snapped != null)
                    pointOnB = snapped;
                else
                    pointOnB = pbGuess;
                return true;
            }

            if (TryPointToPlaneDistanceM(faceB, pointOnA, out dPerp) && dPerp > 1e-9)
            {
                pointOnB = new[]
                {
                    pointOnA[0] + nx * dPerp,
                    pointOnA[1] + ny * dPerp,
                    pointOnA[2] + nz * dPerp
                };
                return true;
            }

            return false;
        }

        /// <summary>平行面：有可见边则边—边 Select4；双侧均不可见时再面点 SelectByRay。</summary>
        static bool TryAddParallelPlaneFacePointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            string logTag = "平行面约束点—点",
            double[]? bendAxis = null,
            bool tryEdgeMidpointsFirst = true,
            bool allowNeighborEdgeFallback = true)
        {
            failReason = "";
            // tryEdgeMidpointsFirst：由边—边主路径调用；节点间/回退路径应传 false，直接面点 SelectByRay
            if (!tryEdgeMidpointsFirst)
                allowNeighborEdgeFallback = false;

            if (!TryGetParallelPlaneDimensionAnchorPoints(
                    faceA, faceB, expectedDistM, bendAxis, out var pa, out var pb) ||
                pa == null || pb == null)
            {
                failReason = "平行面拾取点无效";
                return false;
            }

            double anchorSep = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, pa, pb, faceA, faceB, bendAxis, expectedDistM);
            BendDimLogVerbose(
                $"  [平行面拾取点] A({pa[0] * 1000:F1},{pa[1] * 1000:F1},{pa[2] * 1000:F1}) → B({pb[0] * 1000:F1},{pb[1] * 1000:F1},{pb[2] * 1000:F1}) · 沿测量方向{anchorSep * 1000:F2}mm · 期望{expectedDistM * 1000:F2}mm");

            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
            if (expectedDistM > 1e-6 &&
                !AreModelPointsPlausibleForHiddenFallback(
                    pa, pb, expectedDistM, out _, swApp, view, faceA, faceB, bendAxis, interNodePair))
            {
                failReason = $"拾取点距{anchorSep * 1000:F1}mm与期望面距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            if (tryEdgeMidpointsFirst &&
                TryAddDimensionViaNearestEdgesToAnchorPoints(
                    swApp, swModel, view, faceA, faceB, pa, pb, expectedDistM, ref textStaggerM, out failReason,
                    skipGlobalMeasureDedup, logTag + "·邻棱", bendAxis))
            {
                Console.WriteLine($"  [{logTag}] 已用拾取点邻棱中点边—边（面距≈{expectedDistM * 1000:F1}mm）");
                return true;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pa, faceA, false, out failReason))
                    return false;

                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pb, faceB, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSep,
                        registerUniqueMeasure: !skipGlobalMeasureDedup))
                {
                    swModel.ClearSelection2(true);
                    if (allowNeighborEdgeFallback &&
                        TryAddDimensionViaNearestEdgesToAnchorPoints(
                            swApp, swModel, view, faceA, faceB, pa, pb, expectedDistM, ref textStaggerM,
                            out failReason, skipGlobalMeasureDedup, logTag + "·面点失败回退邻棱", bendAxis))
                    {
                        Console.WriteLine($"  [{logTag}] 面点测量异常，已回退拾取点邻棱边—边");
                        return true;
                    }

                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>
        /// 非 90°、两面不平行：在两面代表点（视图中退化为点/边线时）SelectByRay 拾取后标面距，不绑内弧中点与短边。
        /// </summary>
        static bool TryAddFirstSecondaryFacePointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face firstFace,
            Face secFace,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason)
        {
            failReason = "";
            double[]? pa;
            double[]? pb;
            if (ArePlanesParallelWithinTolerance(firstFace, secFace, ParallelPlaneToleranceDeg) &&
                TryGetParallelPlaneDimensionAnchorPoints(firstFace, secFace, expectedDistM, null, out pa, out pb) &&
                pa != null && pb != null)
            {
                // 平行面：用法向拾取点对
            }
            else
            {
                pa = GetFaceRepresentativePoint(firstFace);
                pb = GetFaceRepresentativePoint(secFace);
            }

            if (pa == null || pb == null)
            {
                failReason = "面代表点无效";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pa, firstFace, false, out failReason))
                    return false;

                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pb, secFace, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    failReason = "AddDimension2返回空";
                    return false;
                }

                bool ok = FinalizeCreatedDimension(
                    swModel, added, expectedDistM, "一级—二级面点", x, y, out failReason);
                swModel.ClearSelection2(true);
                return ok;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face firstFace,
            Face secFace,
            string pairKey,
            double expectedDistM,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            out string? failReason)
        {
            failReason = null;
            var attemptKey = GetFirstSecondaryFacePointAttemptKey(firstFace, secFace);
            if (dimensionedPairs.Contains(attemptKey))
            {
                failReason = "面点标注本命令已尝试过";
                return false;
            }

            if (TryAddFirstSecondaryFacePointToPointDimension(
                    swApp, swModel, view, firstFace, secFace, expectedDistM, ref textStaggerM, out var oneFail))
            {
                dimensionedPairs.Add(pairKey);
                dimensionedPairs.Add(attemptKey);
                dimensionedPairs.Add(GetFacePairKey(firstFace, secFace, FirstSecondaryFacePointDedupeLevel));
                return true;
            }

            dimensionedPairs.Add(attemptKey);
            failReason = oneFail;
            return false;
        }

        /// <summary>
        /// 一级—二级（非 90°）：内弧草图点 + 二级面非公共棱（与一级交界棱已剔除）。
        /// </summary>
        static bool TryNodeInnerFirstSecondaryInnerArcPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            int nodeIndex,
            Face firstFace,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) cand,
            List<Edge> edgeCandidates2,
            double[] xformData,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            out string failDetail)
        {
            failDetail = "";
            if (BendNodeIsAbout90Degrees(node))
            {
                failDetail = "折弯角约90°不使用内弧中心标注";
                return false;
            }

            if (node.InnerCylinderFace != null)
            {
                var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, cand.secFace);
                if (!string.IsNullOrEmpty(arcAttemptKey) && dimensionedPairs.Contains(arcAttemptKey))
                {
                    failDetail = "内弧点二级本命令已尝试过";
                    return false;
                }

                var innerArcSecKey = GetFacePairKey(
                    node.InnerCylinderFace, cand.secFace, InnerArcPointSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(innerArcSecKey))
                {
                    failDetail = "内弧中点二级已标注";
                    return false;
                }
            }

            Edge visEdge2 = null;
            Edge modelEdge2Fallback = null;
            foreach (var e2 in edgeCandidates2)
            {
                if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                    continue;
                visEdge2 = FindVisibleEdge(swApp, view, e2);
                if (visEdge2 != null)
                {
                    modelEdge2Fallback = e2;
                    break;
                }
            }

            if (visEdge2 == null)
            {
                foreach (var e2 in edgeCandidates2)
                {
                    if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                        continue;
                    if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e2, allowEdgeOnInView: true))
                        continue;
                    modelEdge2Fallback = e2;
                    break;
                }
            }

            if (visEdge2 == null && modelEdge2Fallback == null)
            {
                failDetail = "二级无非边线棱可配内弧点";
                return false;
            }

            if (ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
                    node, firstFace, cand.sourceFirstFace, firstLevelFaces, secondaryFaces, dimensionedPairs))
            {
                failDetail = "镜像侧已边边一级二级跳过内弧对侧二级";
                return false;
            }

            bool ok = TryAddInnerArcCenterPointToSecondaryEdgeDimension(
                swApp, swModel, view, node, nodeIndex,
                firstFace, cand.secFace, visEdge2, modelEdge2Fallback, xformData, ref textStaggerM, out failDetail);

            if (node.InnerCylinderFace != null)
            {
                var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, cand.secFace);
                if (!string.IsNullOrEmpty(arcAttemptKey))
                    dimensionedPairs.Add(arcAttemptKey);
            }

            if (!ok)
                return false;

            dimensionedPairs.Add(cand.pairKey);
            if (node.InnerCylinderFace != null)
                dimensionedPairs.Add(GetFacePairKey(
                    node.InnerCylinderFace, cand.secFace, InnerArcPointSecondaryDedupeLevel));
            return true;
        }

        /// <summary>
        /// 隐藏侧：棱限定在 hiddenFace 上拾取（可见则 Select4，否则面法向偏移 SelectByRay）；
        /// 可见侧：工程图边 Select4；无可见边时可用 <paramref name="visibleFaceModelEdge"/> 在所属面上 SelectByRay（非 90° 边线棱）。
        /// </summary>
        static bool TryAddSketchPointToVisibleEdgeDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hiddenFace,
            Edge? hiddenModelEdge,
            double[] modelAnchor,
            Face visibleFace,
            Edge? visibleDrawingEdge,
            Edge? visibleFaceModelEdge,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            string logTag = "面约束点—边",
            SketchPoint? anchorSketchPoint = null,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxisForMeasure = null)
        {
            failReason = "";
            if (hiddenFace == null || visibleFace == null ||
                (visibleDrawingEdge == null && visibleFaceModelEdge == null))
            {
                failReason = "参数无效";
                return false;
            }

            if (modelAnchor == null || modelAnchor.Length < 3)
            {
                failReason = "锚点无效";
                return false;
            }

            double[]? visMid = null;
            if (visibleDrawingEdge != null)
            {
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, visibleDrawingEdge, out visMid) || visMid == null)
                {
                    failReason = "可见边锚点无效";
                    return false;
                }
            }
            else if (!TryGetEdgeDrawingAnchorModel(swApp, view, visibleFaceModelEdge, out visMid) || visMid == null)
            {
                failReason = "边线棱锚点无效";
                return false;
            }

            var leaderA = modelAnchor;
            if (hiddenModelEdge != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, hiddenModelEdge, out var hiddenMid) &&
                hiddenMid != null)
                leaderA = hiddenMid;

            var mFaceA = measureFaceA ?? hiddenFace;
            var mFaceB = measureFaceB ?? visibleFace;
            bool interNodeDirect = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            double anchorSepM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, leaderA, visMid, mFaceA, mFaceB, bendAxisForMeasure, expectedDistM);
            if (!interNodeDirect &&
                !AreModelPointsPlausibleForHiddenFallback(
                    leaderA, visMid, expectedDistM, out anchorSepM, swApp, view, mFaceA, mFaceB, bendAxisForMeasure))
            {
                failReason = $"锚点距{anchorSepM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            if (!interNodeDirect &&
                visibleDrawingEdge != null &&
                anchorSepM > BendDimEdgePairShortEdgeMidSepThresholdM &&
                TryGetEdgeLineEndpointsModel(visibleDrawingEdge, out _, out _, out var visLen) &&
                visLen < anchorSepM * BendDimEdgePairShortEdgeMaxLenVsMidSep)
            {
                failReason =
                    $"可见棱过短(L={visLen * 1000:F1}mm)相对锚点距{anchorSepM * 1000:F1}mm，不宜标两面间距";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                bool okHidden;
                if (hiddenModelEdge != null)
                    okHidden = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, hiddenFace, hiddenModelEdge, false, out failReason);
                else if (anchorSketchPoint != null)
                    okHidden = TrySelectSketchPointInView(swModel, view, anchorSketchPoint, false, out failReason);
                else
                    okHidden = TrySelectModelPointOnFaceByRay(
                        swModel, swApp, view, modelAnchor, hiddenFace, false, out failReason);
                if (!okHidden)
                    return false;

                bool okVisible;
                if (visibleDrawingEdge != null)
                    okVisible = TrySelectDrawingEdgeInView(swModel, view, visibleDrawingEdge, true, out failReason);
                else
                    okVisible = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, visibleFace, visibleFaceModelEdge, true, out failReason);
                if (!okVisible)
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, leaderA, visMid, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? addedDimension = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!FinalizeCreatedDimension(
                        swModel, addedDimension, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSepM))
                {
                    swModel.ClearSelection2(true);
                    if (string.IsNullOrEmpty(failReason))
                        failReason = "AddDimension2返回空";
                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>
        /// 两面不平行时：在视图草图中建「内圆弧中点」，再与二级可见边标注（非约 90° 按需建点，参考非90°路径）。
        /// </summary>
        static bool TryAddInnerArcCenterPointToSecondaryEdgeDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            int nodeIndex,
            Face placementFirstFace,
            Face secondaryFace,
            Edge? visEdge2,
            Edge? modelEdge2OnSecondary,
            double[] xformData,
            ref double textStaggerM,
            out string failReason)
        {
            failReason = "";
            if (node.InnerCylinderFace == null)
            {
                failReason = "无内圆柱面";
                return false;
            }

            if (BendNodeIsAbout90Degrees(node))
            {
                failReason = "折弯角约90°跳过内弧草图点路径";
                return false;
            }

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var modelCenter) || modelCenter == null)
            {
                failReason = "内弧中点计算失败";
                return false;
            }

            if (GetPlacement(placementFirstFace, xformData) == "none")
            {
                failReason = "放置方向无效";
                return false;
            }

            if (!TryCreateSketchPointAtModelInView(
                    swApp, swModel, view, modelCenter, "内弧中点—二级边", out var arcSketchPoint, out failReason) ||
                arcSketchPoint == null)
                return false;

            double expectedDistM = FaceToFaceDistance(node.InnerCylinderFace, secondaryFace, node.Axis);
            return TryAddSketchPointToVisibleEdgeDimension(
                swApp, swModel, view,
                node.InnerCylinderFace, null, modelCenter,
                secondaryFace, visEdge2, modelEdge2OnSecondary,
                expectedDistM,
                ref textStaggerM, out failReason,
                logTag: "内弧草图点—二级边",
                anchorSketchPoint: arcSketchPoint);
        }

        static bool TryAddDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            Face face1,
            Face face2,
            double[] axis,
            string level,
            ref double textStaggerM,
            out string failReason,
            bool allowEdgeOnInView = false,
            IEnumerable<Face> coplanarSpanAugmentFaces = null,
            bool skipGlobalMeasureDedup = false,
            BendNode? bendNodeA = null,
            BendNode? bendNodeB = null,
            string? interNodeDebugCtx = null,
            int interNodeNodeIndexA = -1,
            int interNodeNodeIndexB = -1)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);

            string placement = GetPlacement(face1, xformData);
            if (placement == "none")
            {
                failReason = "放置方向无效";
                return false;
            }

            if (!ArePlanesParallelWithinTolerance(face1, face2, ParallelPlaneToleranceDeg))
            {
                failReason = "两面非法向平行";
                return false;
            }

            if (IsAbout90DegreesBetweenPlanes(face1, face2, RightAngleSkipToleranceDeg))
            {
                failReason = "两面夹角约90°不标注";
                return false;
            }

            double faceDistM = FaceToFaceDistanceInterNode(face1, face2, axis);
            bool interNodeOuterFirst = bendNodeA != null && bendNodeB != null;

            var edgeCandidates1 = new List<Edge>();
            var edgeCandidates2 = new List<Edge>();
            double[]? axisB = bendNodeB?.Axis ?? axis;
            if (interNodeOuterFirst)
            {
                if (bendNodeA != null)
                    edgeCandidates1.AddRange(CollectOuterFirstParallelFaceNonParallelEdges(
                        bendNodeA, face1, bendNodeA.Axis, swApp, view, allowEdgeOnInView));
                else
                    edgeCandidates1.AddRange(GetEdgesForDimension(
                        face1, axis, "一级面", false, swApp, view, allowEdgeOnInView));

                if (bendNodeB != null)
                    edgeCandidates2.AddRange(CollectOuterFirstParallelFaceNonParallelEdges(
                        bendNodeB, face2, axisB, swApp, view, allowEdgeOnInView));
                else
                    edgeCandidates2.AddRange(GetEdgesForDimension(
                        face2, axisB, level, false, swApp, view, allowEdgeOnInView));

                if (coplanarSpanAugmentFaces != null)
                {
                    CollectInterNodeNonParallelEdgeCandidates(
                        face1, bendNodeA, axis, coplanarSpanAugmentFaces, edgeCandidates1, swApp, view, allowEdgeOnInView);
                    CollectInterNodeNonParallelEdgeCandidates(
                        face2, bendNodeB, axisB, coplanarSpanAugmentFaces, edgeCandidates2, swApp, view, allowEdgeOnInView);
                }
            }
            else
            {
                edgeCandidates1.AddRange(
                    GetEdgesForDimension(face1, axis, "一级面", false, swApp, view, allowEdgeOnInView));
                edgeCandidates2.AddRange(
                    GetEdgesForDimension(face2, axis, level, false, swApp, view, allowEdgeOnInView));
            }

            if (bendNodeA != null)
                PruneEdgesOnInnerArcFirstLevelFaces(bendNodeA, face1, edgeCandidates1);
            if (bendNodeB != null)
                PruneEdgesOnInnerArcFirstLevelFaces(bendNodeB, face2, edgeCandidates2);
            // 节点间两外一级通常不共面邻接：勿按「邻面」整面剔除，否则 B 侧 ⊥ 短棱全无（如 659 上 L19）

            // 节点间：须用与圆柱轴不平行的棱中点 SelectByRay（勿顶点/草图点，尺寸才不平行）
            if (interNodeOuterFirst)
            {
                string dbgCtx = interNodeDebugCtx ?? "外一级";
                BendDimRecordInterNodeNonParallelEdgeMidpoints(
                    swApp, view, bendNodeA, bendNodeB, interNodeNodeIndexA, interNodeNodeIndexB, faceDistM, dbgCtx,
                    edgeCandidates1, edgeCandidates2);

                Console.WriteLine(
                    $"  [节点间棱] {dbgCtx} · 非平行候选 A={edgeCandidates1.Count} B={edgeCandidates2.Count} · 面距{faceDistM * 1000:F2}mm");

                if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                        swApp, swModel, view, face1, edgeCandidates1, face2, edgeCandidates2, faceDistM,
                        ref textStaggerM, out failReason, skipGlobalMeasureDedup, axis,
                        allowParallelPlaneFallback: false,
                        logTag: "节点间·外一级⊥棱中点SelectByRay"))
                    return true;

                if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                        swApp, swModel, view, face1, face2,
                        edgeCandidates1, edgeCandidates2, ref textStaggerM, out failReason, out _,
                        allowEdgeOnInView: allowEdgeOnInView,
                        bendAxisForFaceDist: axis,
                        coplanarSpanAugmentFaces: coplanarSpanAugmentFaces,
                        skipGlobalMeasureDedup: skipGlobalMeasureDedup,
                        interNodeOuterFirstPair: true))
                    return true;

                if (TryAddInterNodeDimensionViaRankedEdgeMidpoints(
                        swApp, swModel, view, face1, edgeCandidates1, face2, edgeCandidates2, faceDistM, axis,
                        ref textStaggerM, out failReason, skipGlobalMeasureDedup))
                    return true;

                if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
                    failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
                else
                    failReason = failReason.Length > 0 ? failReason : "非平行棱中点SelectByRay均未成功";

                return false;
            }

            if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
            {
                failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
                return false;
            }

            if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                    swApp, swModel, view, face1, face2,
                    edgeCandidates1, edgeCandidates2, ref textStaggerM, out failReason, out _,
                    allowEdgeOnInView: allowEdgeOnInView,
                    bendAxisForFaceDist: axis,
                    coplanarSpanAugmentFaces: coplanarSpanAugmentFaces,
                    skipGlobalMeasureDedup: skipGlobalMeasureDedup,
                    interNodeOuterFirstPair: false))
                return true;

            return false;
        }

        static void AddReason(Dictionary<string, int> reasonStats, string reason, string? context = null)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            var key = string.IsNullOrEmpty(context) ? reason : $"{reason} · {context}";
            if (!reasonStats.TryGetValue(key, out var count))
                reasonStats[key] = 1;
            else
                reasonStats[key] = count + 1;
        }

        /// <summary>
        /// 去掉「 · 」后的折弯/边上下文，用于汇总行与「原因类型」一致时的合计。
        /// </summary>
        static string ReasonBaseKey(string fullKey)
        {
            const string sep = " · ";
            int i = fullKey.IndexOf(sep, StringComparison.Ordinal);
            return i < 0 ? fullKey : fullKey.Substring(0, i);
        }

        /// <summary>
        /// 与 bend_graph.json 相同：当前加载的插件 DLL 所在目录（SolidWorks 可能未从 bin\Debug 加载）。
        /// </summary>
        static string GetBendDimPluginDirectory()
        {
            try
            {
                var loc = typeof(benddim).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var dir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
            }
            catch
            {
                // ignored
            }

            return string.IsNullOrEmpty(AppContext.BaseDirectory) ? "." : AppContext.BaseDirectory;
        }

    }
}
