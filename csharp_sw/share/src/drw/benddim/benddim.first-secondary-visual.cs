using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        const int BendFsVisualPaddingPx = 56;
        /// <summary>节点间/图纸贴合可视化最小画布（提高清晰度，SVG 入库后缩放仍锐利）。</summary>
        const int BendFsVisualMinCanvasW = 2400;
        const int BendFsVisualMinCanvasH = 1800;
        const int BendFsPairRowHeightPx = 140;
        const int BendFsPairTitleBandPx = 64;
        const int BendFsPairBottomPadPx = 48;
        const int BendFsPairSideInsetPx = 80;
        const float BendFsPairDimHalfLenPx = 96f;
        /// <summary>本地 PNG 预览超采样倍率（入库以 SVG 为准）。</summary>
        const float BendFsPngSupersample = 2f;
        /// <summary>等距坐标：仅合并浮点重复的端点（mm），不合并几何上相近的不同层级。</summary>
        const double BendFsEqualSpacingDedupeMm = 0.01;

        sealed class BendFirstSecondaryVisualPair
        {
            public int NodeIndex;
            public string NodeLabel = "";
            public string FirstFaceRole = "";
            public string SecondaryLevel = "";
            public double OuterFirstAreaMm2;
            public double SecondaryAreaMm2;
            public string FirstFaceNormalLabel = "";
            public string SecondaryNormalLabel = "";
            public double ExpectedDistMm;
            public double ExpectedAngleDeg;
            public bool Angular;
            public bool Parallel;
            public double SheetAx = double.NaN;
            public double SheetAy = double.NaN;
            public double SheetBx = double.NaN;
            public double SheetBy = double.NaN;
            public double LeaderSheetX = double.NaN;
            public double LeaderSheetY = double.NaN;
        }

        sealed class BendFsLineSeg2D
        {
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
        }

        sealed class BendInterNodeVisualPair
        {
            public string EdgeCtx = "";
            public int NodeA;
            public int NodeB;
            public double DistMm;
            public string MeasurementLabel = "";
            public double FaceAAreaMm2;
            public double FaceBAreaMm2;
            public string FaceANormalLabel = "";
            public string FaceBNormalLabel = "";
            public double SheetAx = double.NaN;
            public double SheetAy = double.NaN;
            public double SheetBx = double.NaN;
            public double SheetBy = double.NaN;
            /// <summary>与 AddDimension2 同公式的预期文字放置点（图纸米；无 stagger）。</summary>
            public double LeaderSheetX = double.NaN;
            public double LeaderSheetY = double.NaN;
        }

        static void SaveBendDimArtifactVisualizations(
            ISldWorks? swApp,
            View? view,
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendDimInterNodeFaceReservation>? interNodeReservations = null,
            ModelDoc2? drawingModel = null,
            ModelDoc2? partModel = null,
            int dimensionCount = 0)
        {
            if (nodes == null || nodes.Count == 0)
                return;

            DateTime artifactStartedAtUtc = DateTime.UtcNow;
            var pairs = CollectFirstSecondaryVisualPairs(
                nodes, graphEdges, interNodeReservations, swApp, view);
            List<BendInterNodeVisualPair>? interPairs = null;
            if (swApp != null && view != null)
            {
                interPairs = CollectInterNodeVisualPairs(
                    nodes, graphEdges, interNodeReservations, swApp, view);
            }

            try
            {
                SaveBendGraphVisualization(
                    nodes, graphEdges, pairs, interNodeReservations, interPairs, swApp, view);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"保存折弯图可视化失败: {ex.Message}");
            }

            if (swApp != null && view != null && pairs.Count > 0)
            {
                try
                {
                    SaveBendFirstSecondarySheetVisualization(swApp, view, pairs);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"保存一级—二级标注可视化失败: {ex.Message}");
                }
            }

            if (swApp != null && view != null && interPairs != null && interPairs.Count > 0)
            {
                try
                {
                    SaveInterNodeSheetVisualization(swApp, view, interPairs, graphEdges?.Count ?? 0);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"保存节点间标注可视化失败: {ex.Message}");
                }
            }

            if (BendDimExportSelectByRayVisualization)
                BendDimLogSelectByRayProbeTable();

            try
            {
                // 非90° 角度放置诊断 SVG（零件轮廓 + A/B/C 三点 + 外接圆圆心 + 实际放置点），随制品入库供 TS 页面查看
                BendDimSaveAngleLeaderDebugSvgs(swApp, view);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[benddim 角度放置调试] 导出异常: {ex.Message}");
            }

            try
            {
                string artifactDir = GetBendDimSourceDirectory();
                string partPath = partModel?.GetPathName()?.Trim() ?? "";
                string drwPath = drawingModel?.GetPathName()?.Trim() ?? "";
                string viewName = view?.Name?.Trim() ?? "";
                BendDimVisualizationStore.TryUploadArtifacts(
                    artifactDir, partPath, drwPath, viewName, dimensionCount, artifactStartedAtUtc);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[benddim 可视化入库] 异常: {ex.Message}");
            }
        }

        static List<BendInterNodeVisualPair> CollectInterNodeVisualPairs(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendDimInterNodeFaceReservation> reservations,
            ISldWorks swApp,
            View view)
        {
            var pairs = new List<BendInterNodeVisualPair>();
            var seenEdgeCtx = new HashSet<string>();
            var pairedEdgeCtxs = new HashSet<string>();

            foreach (var edge in graphEdges)
            {
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);
                if (!seenEdgeCtx.Add(edgeCtx))
                    continue;

                var resOnA = reservations
                    .Where(r => r.EdgeCtx == edgeCtx && r.NodeIndex == edge.NodeA)
                    .ToList();
                var resOnB = reservations
                    .Where(r => r.EdgeCtx == edgeCtx && r.NodeIndex == edge.NodeB)
                    .ToList();
                if (resOnA.Count == 0 || resOnB.Count == 0)
                    continue;
                pairedEdgeCtxs.Add(edgeCtx);

                var pickA = resOnA[0];
                var pickB = resOnB[0];
                var axis = nodes[edge.NodeA].Axis;
                if (axis == null)
                    continue;

                var pair = new BendInterNodeVisualPair
                {
                    EdgeCtx = edgeCtx,
                    NodeA = edge.NodeA,
                    NodeB = edge.NodeB,
                    DistMm = pickA.DistM * 1000.0,
                    FaceAAreaMm2 = pickA.AreaMm2,
                    FaceBAreaMm2 = pickB.AreaMm2,
                    FaceANormalLabel = FormatFaceVisualDetailLabel(nodes[edge.NodeA], pickA.Face),
                    FaceBNormalLabel = FormatFaceVisualDetailLabel(nodes[edge.NodeB], pickB.Face)
                };

                if (!TryResolveVisualPairSheetAnchors(
                        swApp, view, pickA.Face, pickB.Face, pickA.DistM, axis,
                        out pair.SheetAx, out pair.SheetAy, out pair.SheetBx, out pair.SheetBy))
                    continue;

                TryComputeSheetLeaderFromTwoSheetAnchors(
                    view,
                    pair.SheetAx, pair.SheetAy, pair.SheetBx, pair.SheetBy,
                    out pair.LeaderSheetX, out pair.LeaderSheetY,
                    faceA: pickA.Face, faceB: pickB.Face,
                    nodeA: nodes[edge.NodeA], nodeB: nodes[edge.NodeB]);

                if (TryGetNearestRecordedBendDimGeometry(
                        pair.SheetAx, pair.SheetAy, pair.SheetBx, pair.SheetBy,
                        out var geometry) && geometry != null)
                {
                    pair.SheetAx = geometry.AnchorAX;
                    pair.SheetAy = geometry.AnchorAY;
                    pair.SheetBx = geometry.AnchorBX;
                    pair.SheetBy = geometry.AnchorBY;
                    pair.LeaderSheetX = geometry.SheetX;
                    pair.LeaderSheetY = geometry.SheetY;
                }

                pairs.Add(pair);
            }

            // 双侧非约90° 图边：内弧草图双点成功但该路径不登记 reservation，
            // 从本轮实际放置标记（Label 含「节点间·内弧草图双点」）补齐节点间可视化。
            var dualPointSeen = new HashSet<string>();
            foreach (var edge in graphEdges)
            {
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);
                if (pairedEdgeCtxs.Contains(edgeCtx) || !dualPointSeen.Add(edgeCtx))
                    continue;

                try
                {
                    var na = nodes[edge.NodeA];
                var nb = nodes[edge.NodeB];
                if (na == null || nb == null || na.InnerCylinderFace == null || nb.InnerCylinderFace == null)
                    continue;
                if (BendNodeIsAbout90Degrees(na) || BendNodeIsAbout90Degrees(nb))
                    continue;
                if (!TryGetInnerBendArcMidpointModel(na.InnerCylinderFace, out var ma) || ma == null ||
                    !TryGetInnerBendArcMidpointModel(nb.InnerCylinderFace, out var mb) || mb == null)
                    continue;
                if (!TryModelPointToSheetXY(swApp, view, ma, out var ax, out var ay) ||
                    !TryModelPointToSheetXY(swApp, view, mb, out var bx, out var by))
                    continue;

                double midX = (ax + bx) * 0.5;
                double midY = (ay + by) * 0.5;
                double leaderX = double.NaN;
                double leaderY = double.NaN;
                double measureMm = double.NaN;
                if (_bendDimLeaderPlacementMarks != null)
                {
                    double best = 0.08;
                    for (int i = _bendDimLeaderPlacementMarks.Count - 1; i >= 0; i--)
                    {
                        var mark = _bendDimLeaderPlacementMarks[i];
                        if (!mark.Kept || mark.UsedForVisualization ||
                            mark.Label.IndexOf("内弧草图双点", StringComparison.Ordinal) < 0 ||
                            double.IsNaN(mark.SheetX) || double.IsNaN(mark.SheetY))
                            continue;
                        double d = Distance2D(mark.SheetX, mark.SheetY, midX, midY);
                        if (d >= best)
                            continue;
                        best = d;
                        leaderX = mark.SheetX;
                        leaderY = mark.SheetY;
                        measureMm = mark.MeasureMm;
                        mark.UsedForVisualization = true;
                    }
                }

                // 仅当该边确实放置了内弧草图双点尺寸时才画，避免把失败边画成已标注
                if (double.IsNaN(leaderX) || double.IsNaN(leaderY))
                    continue;

                var dualPair = new BendInterNodeVisualPair
                {
                    EdgeCtx = edgeCtx,
                    NodeA = edge.NodeA,
                    NodeB = edge.NodeB,
                    // 显示实测模型值（图纸距离受视图比例缩放，如 1:5 时 84mm 实为 420mm）
                    DistMm = !double.IsNaN(measureMm)
                        ? measureMm
                        : Distance2D(ax, ay, bx, by) * 1000.0,
                    FaceAAreaMm2 = GetFaceAreaMm2(na.InnerCylinderFace),
                    FaceBAreaMm2 = GetFaceAreaMm2(nb.InnerCylinderFace),
                    FaceANormalLabel = FormatFaceVisualDetailLabel(na, na.InnerCylinderFace),
                    FaceBNormalLabel = FormatFaceVisualDetailLabel(nb, nb.InnerCylinderFace),
                    SheetAx = ax,
                    SheetAy = ay,
                    SheetBx = bx,
                    SheetBy = by,
                    LeaderSheetX = leaderX,
                    LeaderSheetY = leaderY
                };
                pairs.Add(dualPair);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    BendDimLogVerbose($"[benddim 可视化] 节点间内弧草图双点收集失败 {edgeCtx}: {ex.Message}");
                }
            }

            return pairs;
        }

        /// <summary>
        /// 与 <see cref="TryGetDimensionLeaderSheetXYFromTwoModelPoints"/> 一致：
        /// 两锚点中点 + 垂直于折弯面法向 × 15mm；符号按包围框外偏。
        /// </summary>
        static bool TryComputeSheetLeaderFromTwoSheetAnchors(
            View view,
            double sheetAx,
            double sheetAy,
            double sheetBx,
            double sheetBy,
            out double leaderX,
            out double leaderY,
            double offsetM = DimensionTextPerpBaseOffsetM,
            Face? faceA = null,
            Face? faceB = null,
            BendNode? nodeA = null,
            BendNode? nodeB = null)
        {
            leaderX = leaderY = double.NaN;
            if (double.IsNaN(sheetAx) || double.IsNaN(sheetAy) ||
                double.IsNaN(sheetBx) || double.IsNaN(sheetBy))
                return false;

            double mx = (sheetAx + sheetBx) * 0.5;
            double my = (sheetAy + sheetBy) * 0.5;
            // 折弯面法向（非棱方向）；无面时回退锚点连线（≈平行面间距）
            var hint = BendDimLeaderHint.ForFaces(faceA, faceB, nodeA, nodeB);
            if (!TryComputeLeaderMeasureNormal2D(
                    sheetAx, sheetAy, sheetBx, sheetBy, hint, out var faceNx, out var faceNy))
            {
                faceNx = sheetBx - sheetAx;
                faceNy = sheetBy - sheetAy;
            }

            if (!TryComputeLeaderOffsetDirPerpToFaceNormal(
                    view, mx, my, faceNx, faceNy, out var dirX, out var dirY))
            {
                double len = Math.Sqrt(faceNx * faceNx + faceNy * faceNy);
                if (len < 1e-12)
                    return false;
                dirX = -faceNy / len;
                dirY = faceNx / len;
            }

            leaderX = mx + dirX * offsetM;
            leaderY = my + dirY * offsetM;
            return true;
        }

        static bool TryGetRecordedBendDimLeader(string nodeLabel, out double leaderX, out double leaderY)
        {
            leaderX = leaderY = double.NaN;
            if (_bendDimLeaderPlacementMarks == null || string.IsNullOrWhiteSpace(nodeLabel))
                return false;

            string key = nodeLabel.Trim();
            if (key.Length > 20)
                key = key.Substring(0, 20);
            for (int i = _bendDimLeaderPlacementMarks.Count - 1; i >= 0; i--)
            {
                var mark = _bendDimLeaderPlacementMarks[i];
                if (!mark.Kept || string.IsNullOrEmpty(mark.Label) ||
                    (mark.Label.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0 &&
                     mark.Label.IndexOf("节点内一级面间·角度", StringComparison.OrdinalIgnoreCase) < 0))
                    continue;
                leaderX = mark.SheetX;
                leaderY = mark.SheetY;
                return true;
            }

            return false;
        }

        static bool TryGetNearestRecordedBendDimGeometry(
            double sheetAx,
            double sheetAy,
            double sheetBx,
            double sheetBy,
            out BendDimLeaderPlacementMark? geometry)
        {
            geometry = null;
            if (_bendDimLeaderPlacementMarks == null ||
                double.IsNaN(sheetAx) || double.IsNaN(sheetAy) ||
                double.IsNaN(sheetBx) || double.IsNaN(sheetBy))
                return false;
            double midX = (sheetAx + sheetBx) * 0.5;
            double midY = (sheetAy + sheetBy) * 0.5;
            double best = 0.08;
            for (int i = _bendDimLeaderPlacementMarks.Count - 1; i >= 0; i--)
            {
                var mark = _bendDimLeaderPlacementMarks[i];
                if (!mark.Kept || mark.UsedForVisualization || double.IsNaN(mark.SheetX) || double.IsNaN(mark.SheetY) ||
                    double.IsNaN(mark.AnchorAX) || double.IsNaN(mark.AnchorAY) ||
                    double.IsNaN(mark.AnchorBX) || double.IsNaN(mark.AnchorBY))
                    continue;
                double dx = mark.SheetX - midX;
                double dy = mark.SheetY - midY;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance < best)
                {
                    best = distance;
                    geometry = mark;
                }
            }
            if (geometry != null)
                geometry.UsedForVisualization = true;
            return geometry != null;
        }

        static bool TryGetNearestRecordedBendDimLeader(
            double sheetAx,
            double sheetAy,
            double sheetBx,
            double sheetBy,
            out double leaderX,
            out double leaderY)
        {
            leaderX = leaderY = double.NaN;
            if (_bendDimLeaderPlacementMarks == null ||
                double.IsNaN(sheetAx) || double.IsNaN(sheetAy) ||
                double.IsNaN(sheetBx) || double.IsNaN(sheetBy))
                return false;

            double midX = (sheetAx + sheetBx) * 0.5;
            double midY = (sheetAy + sheetBy) * 0.5;
            double best = 0.08;
            bool found = false;
            for (int i = _bendDimLeaderPlacementMarks.Count - 1; i >= 0; i--)
            {
                var mark = _bendDimLeaderPlacementMarks[i];
                if (!mark.Kept || double.IsNaN(mark.SheetX) || double.IsNaN(mark.SheetY))
                    continue;
                double dx = mark.SheetX - midX;
                double dy = mark.SheetY - midY;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance >= best)
                    continue;
                best = distance;
                leaderX = mark.SheetX;
                leaderY = mark.SheetY;
                found = true;
            }

            return found;
        }

        static bool TryComputeSheetLeaderTowardModelPoint(
            ISldWorks swApp,
            View view,
            double sheetAx,
            double sheetAy,
            double sheetBx,
            double sheetBy,
            double[]? targetModelPoint,
            out double leaderX,
            out double leaderY,
            double offsetM = DimensionTextPerpBaseOffsetM)
        {
            leaderX = leaderY = double.NaN;
            if (targetModelPoint == null || targetModelPoint.Length < 3 ||
                double.IsNaN(sheetAx) || double.IsNaN(sheetAy) ||
                double.IsNaN(sheetBx) || double.IsNaN(sheetBy) ||
                !TryModelPointToSheetXY(swApp, view, targetModelPoint, out var targetX, out var targetY))
                return false;

            double midX = (sheetAx + sheetBx) * 0.5;
            double midY = (sheetAy + sheetBy) * 0.5;
            double dx = targetX - midX;
            double dy = targetY - midY;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12)
                return false;

            leaderX = midX - dx / len * offsetM;
            leaderY = midY - dy / len * offsetM;
            return true;
        }

        static bool TryComputeNon90AngularInnerLeaderFromModelPoints(
            ISldWorks swApp,
            View view,
            BendNode node,
            double[] modelA,
            double[] modelB,
            out double leaderX,
            out double leaderY)
        {
            leaderX = leaderY = double.NaN;
            if (node?.InnerCylinderFace == null || modelA == null || modelB == null ||
                !TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModel) ||
                arcModel == null ||
                !TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay) ||
                !TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by) ||
                !TryModelPointToSheetXY(swApp, view, arcModel, out var cx, out var cy))
                return false;

            double d = 2.0 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by));
            if (Math.Abs(d) < 1e-12)
                return false;
            double a2 = ax * ax + ay * ay;
            double b2 = bx * bx + by * by;
            double c2 = cx * cx + cy * cy;
            leaderX = (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
            leaderY = (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;
            // 三点近共线（板棱中点×折边弧中点×内弧中点）时外接圆圆心会飞出图纸，
            // 距锚点中点超过 2.5×锚距视为退化，回退常规放置点
            double sep = Distance2D(ax, ay, bx, by);
            if (sep < 1e-9)
                return false;
            double reach = Distance2D(leaderX, leaderY, (ax + bx) * 0.5, (ay + by) * 0.5);
            if (reach > Math.Max(0.05, sep * 2.5))
                return false;
            return true;
        }

        static bool TryComputeNon90AngularInnerLeader(
            ISldWorks swApp,
            View view,
            BendNode node,
            Face faceA,
            Face faceB,
            double[] axis,
            out double sheetAx,
            out double sheetAy,
            out double sheetBx,
            out double sheetBy,
            out double leaderX,
            out double leaderY)
        {
            sheetAx = sheetAy = sheetBx = sheetBy = leaderX = leaderY = double.NaN;
            if (node?.InnerCylinderFace == null || node.Axis == null)
                return false;
            var edgesA = GetEdgesForInnerInnerDimension(faceA, axis, "一级面间A", swApp, view);
            var edgesB = GetEdgesForInnerInnerDimension(faceB, axis, "一级面间B", swApp, view);
            if (edgesA.Count == 0 || edgesB.Count == 0 ||
                !TryGetEdgeDrawingAnchorModel(swApp, view, edgesA[0], out var modelA) ||
                !TryGetEdgeDrawingAnchorModel(swApp, view, edgesB[0], out var modelB) ||
                !TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModel) ||
                modelA == null || modelB == null || arcModel == null ||
                !TryModelPointToSheetXY(swApp, view, modelA, out sheetAx, out sheetAy) ||
                !TryModelPointToSheetXY(swApp, view, modelB, out sheetBx, out sheetBy) ||
                !TryModelPointToSheetXY(swApp, view, arcModel, out var arcX, out var arcY))
                return false;

            double d = 2.0 * (sheetAx * (sheetBy - arcY) + sheetBx * (arcY - sheetAy) + arcX * (sheetAy - sheetBy));
            if (Math.Abs(d) < 1e-12)
                return false;
            double a2 = sheetAx * sheetAx + sheetAy * sheetAy;
            double b2 = sheetBx * sheetBx + sheetBy * sheetBy;
            double c2 = arcX * arcX + arcY * arcY;
            leaderX = (a2 * (sheetBy - arcY) + b2 * (arcY - sheetAy) + c2 * (sheetAy - sheetBy)) / d;
            leaderY = (a2 * (arcX - sheetBx) + b2 * (sheetAx - arcX) + c2 * (sheetBx - sheetAx)) / d;
            // 与 TryComputeNon90AngularInnerLeaderFromModelPoints 一致：近共线退化时回退
            double sep = Distance2D(sheetAx, sheetAy, sheetBx, sheetBy);
            if (sep < 1e-9)
                return false;
            double reach = Distance2D(leaderX, leaderY, (sheetAx + sheetBx) * 0.5, (sheetAy + sheetBy) * 0.5);
            if (reach > Math.Max(0.05, sep * 2.5))
                return false;
            return true;
        }

        static bool TryComputeAngularSheetLeader(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            double[] axis,
            double sheetAx,
            double sheetAy,
            double sheetBx,
            double sheetBy,
            out double leaderX,
            out double leaderY)
        {
            leaderX = leaderY = double.NaN;
            var edgesA = GetEdgesForInnerInnerDimension(faceA, axis, "一级面间A", swApp, view);
            var edgesB = GetEdgesForInnerInnerDimension(faceB, axis, "一级面间B", swApp, view);
            double[]? line = null;
            foreach (var edge in edgesA)
            {
                if (TryGetAnnotationEdgeDirectionModel(edge, out var direction))
                {
                    line = direction;
                    break;
                }
            }
            if (line == null)
            {
                foreach (var edge in edgesB)
                {
                    if (TryGetAnnotationEdgeDirectionModel(edge, out var direction))
                    {
                        line = direction;
                        break;
                    }
                }
            }
            if (line == null || !TryTransformModelDirectionToViewSpace(
                    line, (double[])view.ModelToViewTransform.ArrayData, out var lineView))
                return false;

            double mx = (sheetAx + sheetBx) * 0.5;
            double my = (sheetAy + sheetBy) * 0.5;
            double sepX = sheetBx - sheetAx;
            double sepY = sheetBy - sheetAy;
            double lineLen = Math.Sqrt(lineView[0] * lineView[0] + lineView[1] * lineView[1]);
            double sepLen = Math.Sqrt(sepX * sepX + sepY * sepY);
            if (lineLen < 1e-12 || sepLen < 1e-12)
                return false;

            double faceNx = lineView[0] / lineLen;
            double faceNy = lineView[1] / lineLen;
            if ((-faceNy) * sepX + faceNx * sepY < 0)
            {
                faceNx = -faceNx;
                faceNy = -faceNy;
            }

            if (!TryComputeLeaderOffsetDirPerpToFaceNormal(
                    view, mx, my, faceNx, faceNy, out var dirX, out var dirY))
                return false;

            // 实际角度标注使用同一条棱方向；一级—一级只把符号反向到内侧。
            leaderX = mx - dirX * DimensionTextPerpBaseOffsetM;
            leaderY = my - dirY * DimensionTextPerpBaseOffsetM;
            return true;
        }

        static void SaveInterNodeSheetVisualization(
            ISldWorks swApp,
            View view,
            List<BendInterNodeVisualPair> pairs,
            int graphEdgeCount)
        {
            var visibleLines = CollectBendFsVisibleStraightSegmentsSheet2D(swApp, view);
            var dir = GetBendDimSourceDirectory();
            Directory.CreateDirectory(dir);
            int index = 0;
            foreach (var pair in pairs)
            {
                index++;
                var singlePair = new List<BendInterNodeVisualPair> { pair };
                var noPlacementMarks = new List<BendDimLeaderPlacementMark>();
                BuildBendFsSheetFitLayout(
                    visibleLines,
                    singlePair.Select(ToFirstSecondaryVisualStub).ToList(),
                    out var minX, out var minY, out var maxX, out var maxY,
                    out int canvasW, out int canvasH,
                    extraSheetPoints: EnumerateInterNodePlacementSheetPoints(singlePair, noPlacementMarks));

                string stem = $"benddim_inter_node_debug_{index:000}";
                var pngPath = Path.Combine(dir, stem + ".png");
                var svgPath = Path.Combine(dir, stem + ".svg");
                string categoryTitle = $"节点间 · {pair.EdgeCtx}";
                using (var bmp = RenderInterNodeSheetBitmap(
                           visibleLines, singlePair, noPlacementMarks,
                           minX, minY, maxX, maxY, canvasW, canvasH, graphEdgeCount,
                           categoryTitle: categoryTitle))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                var svg = BuildInterNodeSheetSvg(
                    visibleLines, singlePair, noPlacementMarks,
                    minX, minY, maxX, maxY, canvasW, canvasH, graphEdgeCount,
                    categoryTitle: categoryTitle);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                Console.WriteLine($"节点间单组标注可视化已保存: {pngPath}");
                Console.WriteLine($"节点间单组标注 SVG: {svgPath} · {pair.EdgeCtx} · {pair.DistMm:F1}mm");
            }
        }

        static IEnumerable<(double x, double y)> EnumerateInterNodePlacementSheetPoints(
            List<BendInterNodeVisualPair> pairs,
            List<BendDimLeaderPlacementMark> placementMarks)
        {
            foreach (var p in pairs)
            {
                if (!double.IsNaN(p.LeaderSheetX) && !double.IsNaN(p.LeaderSheetY))
                    yield return (p.LeaderSheetX, p.LeaderSheetY);
            }

            foreach (var m in placementMarks)
            {
                if (!double.IsNaN(m.SheetX) && !double.IsNaN(m.SheetY))
                    yield return (m.SheetX, m.SheetY);
            }
        }

        static BendFirstSecondaryVisualPair ToFirstSecondaryVisualStub(BendInterNodeVisualPair p) =>
            new BendFirstSecondaryVisualPair
            {
                SheetAx = p.SheetAx,
                SheetAy = p.SheetAy,
                SheetBx = p.SheetBx,
                SheetBy = p.SheetBy
            };

        static List<BendFirstSecondaryVisualPair> CollectFirstSecondaryVisualPairs(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendDimInterNodeFaceReservation>? interNodeReservations = null,
            ISldWorks? swApp = null,
            View? view = null)
        {
            var pairs = new List<BendFirstSecondaryVisualPair>();

            for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                var axis = node.Axis;
                if (axis == null)
                    continue;

                // 与 ProcessBendNodeDimensions 一致：轴不⊥图面时不标一二级，可视化也不展示预期配对
                if (_bendDimModelToViewXform != null &&
                    !IsBendAxisPerpendicularToDrawingViewPlane(axis, _bendDimModelToViewXform))
                    continue;

                string nodeLabel = FormatBendNodeContext(node, nodeIndex);
                var secondaryFaces = GetSecondaryFacesForNodeDimension(node, nodeIndex, graphEdges, nodes);

                if (!BendNodeIsAbout90Degrees(node))
                {
                    CollectNon90FirstSecondaryVisualPairs(
                        node, nodeIndex, nodeLabel, secondaryFaces, pairs, swApp, view);
                    continue;
                }

                CollectCrossArcFirstSecondaryVisualPairs(
                    node, nodeIndex, nodeLabel, secondaryFaces, pairs, interNodeReservations, swApp, view);
            }

            return pairs;
        }

        /// <summary>约 90° 节点：与标注流程一致的跨弧一级—二级预期配对。</summary>
        static void CollectCrossArcFirstSecondaryVisualPairs(
            BendNode node,
            int nodeIndex,
            string nodeLabel,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            List<BendFirstSecondaryVisualPair> pairs,
            List<BendDimInterNodeFaceReservation>? interNodeReservations,
            ISldWorks? swApp,
            View? view)
        {
            var axis = node.Axis;
            if (axis == null)
                return;

            var emptyDimensionedPairs = new HashSet<string>();
            var emptyReasonStats = new Dictionary<string, int>();

            foreach (var firstFace in GetNodeInternalOuterFirstHostFaces(node, nodeIndex, node.FirstLevelFaces))
            {
                var candidates = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
                int diagScanned = 0;
                int diagTooClose = 0;
                int diagTooFar = 0;
                int diagNotParallel = 0;
                int diagSameSide = 0;
                int diagInnerArcSubstitute = 0;
                double? diagNearestParallelDistMm = null;

                CollectCrossArcSecondaryCandidatesOnNode(
                    node, firstFace, axis, secondaryFaces, nodeLabel, emptyDimensionedPairs, emptyReasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel, ref diagSameSide,
                    ref diagInnerArcSubstitute, ref diagNearestParallelDistMm, ref candidates,
                    requireOppositeArcSource: true);

                candidates = candidates
                    .Where(c => !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                        nodeIndex, firstFace, c.dist, null, interNodeReservations, c.secFace))
                    .ToList();

                if (candidates.Count == 0)
                {
                    if (TrySelectFarthestPropagatedOppositeArcSecondary(node, firstFace, secondaryFaces, out var farthestSec) &&
                        !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                            nodeIndex, firstFace,
                            FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                            null, interNodeReservations, farthestSec.face))
                    {
                        double distM = GetCrossArcOuterToSecondaryFaceDistM(
                            firstFace, farthestSec.face, farthestSec.sourceFirstFace, axis);
                        TryAddFirstSecondaryVisualPair(
                            pairs, node, nodeIndex, nodeLabel, firstFace, farthestSec.face, axis, swApp, view,
                            secondaryLevel: farthestSec.level, secondaryFaces: secondaryFaces,
                            expectedDistMOverride: distM);
                    }

                    continue;
                }

                candidates = FilterNodeInternalFirstSecondaryCandidates(node, firstFace, secondaryFaces, candidates);
                if (candidates.Count == 0)
                {
                    if (TrySelectFarthestPropagatedOppositeArcSecondary(node, firstFace, secondaryFaces, out var farthestSec) &&
                        !ShouldSkipNodeInternalShorterThanInterNodeReservation(
                            nodeIndex, firstFace,
                            FaceToFaceDistance(firstFace, farthestSec.face, axis, innerFirstToSecond: true),
                            null, interNodeReservations, farthestSec.face))
                    {
                        double distM = GetCrossArcOuterToSecondaryFaceDistM(
                            firstFace, farthestSec.face, farthestSec.sourceFirstFace, axis);
                        TryAddFirstSecondaryVisualPair(
                            pairs, node, nodeIndex, nodeLabel, firstFace, farthestSec.face, axis, swApp, view,
                            secondaryLevel: farthestSec.level, secondaryFaces: secondaryFaces,
                            expectedDistMOverride: distM);
                    }

                    continue;
                }

                candidates = FilterCrossArcSecondariesByStepBand(firstFace, candidates);
                candidates = KeepOnlyFarthestCrossArcSecondaryCandidate(node, firstFace, axis, candidates);

                foreach (var cand in candidates)
                {
                    // 可视化在标注完成后收集：勿用 IsNodeInternalNormalPositionPairPlaced 排除已成功标注的配对
                    double distM = GetNodeInternalAnnotationDistM(firstFace, cand.secFace, cand.dist, axis);
                    TryAddFirstSecondaryVisualPair(
                        pairs, node, nodeIndex, nodeLabel, firstFace, cand.secFace, axis, swApp, view,
                        secondaryLevel: cand.level, secondaryFaces: secondaryFaces,
                        expectedDistMOverride: distM);
                }
            }
        }

        static void CollectNon90FirstSecondaryVisualPairs(
            BendNode node,
            int nodeIndex,
            string nodeLabel,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            List<BendFirstSecondaryVisualPair> pairs,
            ISldWorks? swApp,
            View? view)
        {
            if (node.Axis == null)
                return;

            var outerFirstFaces = GetNodeInternalOuterFirstHostFaces(node, nodeIndex, node.FirstLevelFaces);
            if (outerFirstFaces.Count == 0)
                return;
            Face outerFirst = outerFirstFaces[0];

            if (outerFirstFaces.Count >= 2)
            {
                double angleDeg = ResolveInnerInnerDisplayAngleDeg(node.BendAngleDeg);
                TryAddFirstSecondaryVisualPair(
                    pairs, node, nodeIndex, nodeLabel, outerFirst, outerFirstFaces[1],
                    node.Axis, swApp, view, secondaryLevel: "一级", secondaryFaces: null,
                    expectedAngleDegOverride: angleDeg,
                    allowUnmeasuredVisual: true,
                    requireOppositeArcRelativeSide: false);
            }

            var orderedSecondary = secondaryFaces.ToList();
            orderedSecondary.Sort((a, b) =>
                CompareSecondaryFaceForInnerArcPoint(a, b, orderedSecondary));

            if (!TryResolveInnerArcTerminalSecondaryFace(orderedSecondary, out var terminalSecondary) ||
                terminalSecondary == null)
            {
                terminalSecondary = orderedSecondary
                    .Select(x => x.face)
                    .LastOrDefault(f => f != null && ((Surface)f.GetSurface()).IsPlane());
                if (terminalSecondary == null)
                    return;
            }

            string? terminalLevel = null;
            foreach (var item in orderedSecondary)
            {
                if (IsSameFace(item.face, terminalSecondary) ||
                    FacesAreGeometricallySamePlane(item.face, terminalSecondary))
                {
                    terminalLevel = item.level;
                    break;
                }
            }

            double visualDistM = 0;
            if (node.InnerCylinderFace != null &&
                TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModelM) &&
                arcModelM != null)
            {
                TryPointToPlaneDistanceM(terminalSecondary, arcModelM, out visualDistM);
            }
            if (visualDistM <= 1e-9)
                visualDistM = Math.Max(0.001, FaceToFaceDistance(outerFirst, terminalSecondary, node.Axis, innerFirstToSecond: true));

            TryAddFirstSecondaryVisualPair(
                pairs, node, nodeIndex, nodeLabel, outerFirst, terminalSecondary,
                node.Axis, swApp, view, secondaryLevel: terminalLevel, secondaryFaces: secondaryFaces,
                expectedDistMOverride: visualDistM > 1e-9 ? visualDistM : null,
                requireOppositeArcRelativeSide: false);
        }

        static string FormatFirstLevelFaceTopologyRole(BendNode node, int nodeIndex, Face? face)
        {
            if (face == null)
                return "?";
            if (IsNodeInternalOuterFirstHostFace(node, nodeIndex, face))
                return "外圆柱一级";
            if (IsInnerArcFirstLevelFace(node, face, nodeIndex))
                return "内弧一级";
            if (node.InnerCylinderFace != null &&
                (IsSameFace(node.InnerCylinderFace, face) ||
                 FacesAreGeometricallySamePlane(node.InnerCylinderFace, face)))
                return "内圆柱";
            try
            {
                if (((Surface)face.GetSurface()).IsCylinder())
                    return "圆柱一级";
            }
            catch
            {
                // ignored
            }

            return "一级";
        }

        static string ResolveSecondaryTopologyLevel(
            string? explicitLevel,
            Face secFace,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>? secondaryFaces)
        {
            if (!string.IsNullOrEmpty(explicitLevel))
                return NormalizeSecondaryTopologyLevel(explicitLevel);

            if (secondaryFaces != null)
            {
                foreach (var item in secondaryFaces)
                {
                    if (IsSameFace(item.face, secFace) || FacesAreGeometricallySamePlane(item.face, secFace))
                        return NormalizeSecondaryTopologyLevel(item.level);
                }
            }

            return "二级";
        }

        static string NormalizeSecondaryTopologyLevel(string? level)
        {
            if (string.IsNullOrEmpty(level))
                return "二级";
            if (level.IndexOf("三级", StringComparison.Ordinal) >= 0)
                return "二级";
            if (level.IndexOf("内弧", StringComparison.Ordinal) >= 0)
                return "内弧二级";
            if (level == "一级面间")
                return "一级面间";
            if (level.IndexOf("二级", StringComparison.Ordinal) >= 0)
                return "二级";
            return level;
        }

        static string FormatFirstSecondaryVisualFaceColumnLabel(double areaMm2, string detailLabel) =>
            detailLabel.Length > 0 ? $"{areaMm2:F0}({detailLabel})" : $"{areaMm2:F0}";

        static string FormatFirstSecondaryVisualPairLabel(BendFirstSecondaryVisualPair pair) =>
            pair.Angular
                ? $"{pair.NodeLabel} · 一级—一级 · {FormatFirstSecondaryVisualDistLabel(pair)}"
                : $"{pair.NodeLabel} · {pair.FirstFaceRole}→{pair.SecondaryLevel} · {FormatFirstSecondaryVisualDistLabel(pair)}";

        static string FormatFirstSecondaryVisualDistLabel(BendFirstSecondaryVisualPair pair) =>
            pair.Angular
                ? $"夹角{pair.ExpectedAngleDeg:F1}°"
                : $"面距{pair.ExpectedDistMm:F1} mm";

        static string FormatFirstSecondaryVisualPairSummaryLine(BendFirstSecondaryVisualPair pair) =>
            $"  · {pair.FirstFaceRole}→{pair.SecondaryLevel} · {FormatFirstSecondaryVisualDistLabel(pair)}";

        static void TryAddFirstSecondaryVisualPair(
            List<BendFirstSecondaryVisualPair> pairs,
            BendNode node,
            int nodeIndex,
            string nodeLabel,
            Face outerFirst,
            Face secFace,
            double[] axis,
            ISldWorks? swApp,
            View? view,
            string? secondaryLevel = null,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>? secondaryFaces = null,
            double? expectedDistMOverride = null,
            double? expectedAngleDegOverride = null,
            bool allowUnmeasuredVisual = false,
            bool requireOppositeArcRelativeSide = true)
        {
            if (outerFirst == null || secFace == null)
                return;
            if (requireOppositeArcRelativeSide &&
                !AreNodeInternalFirstSecondaryFacesOppositeArcRelativeSide(node, outerFirst, secFace))
                return;

            double expectedDistM;
            if (expectedDistMOverride.HasValue && expectedDistMOverride.Value > 1e-9)
                expectedDistM = expectedDistMOverride.Value;
            else if (!TryGetFacePairNormalAxisPositionDistanceM(outerFirst, secFace, out expectedDistM))
            {
                if (!allowUnmeasuredVisual)
                    return;
                expectedDistM = 0;
            }

            double oArea = GetFaceAreaMm2(outerFirst);
            double sArea = GetFaceAreaMm2(secFace);
            if (pairs.Any(p =>
                    p.NodeIndex == nodeIndex &&
                    Math.Abs(p.OuterFirstAreaMm2 - oArea) < 0.5 &&
                    Math.Abs(p.SecondaryAreaMm2 - sArea) < 0.5))
                return;

            var pair = new BendFirstSecondaryVisualPair
            {
                NodeIndex = nodeIndex,
                NodeLabel = nodeLabel,
                FirstFaceRole = FormatFirstLevelFaceTopologyRole(node, nodeIndex, outerFirst),
                SecondaryLevel = ResolveSecondaryTopologyLevel(secondaryLevel, secFace, secondaryFaces),
                OuterFirstAreaMm2 = oArea,
                SecondaryAreaMm2 = sArea,
                FirstFaceNormalLabel = FormatFaceVisualDetailLabel(node, outerFirst),
                SecondaryNormalLabel = FormatFaceVisualDetailLabel(node, secFace),
                ExpectedDistMm = expectedDistM * 1000.0,
                ExpectedAngleDeg = expectedAngleDegOverride ?? 0,
                Angular = expectedAngleDegOverride.HasValue,
                Parallel = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg)
            };

            if (swApp != null && view != null)
            {
                TryResolveVisualPairSheetAnchors(
                    swApp, view, outerFirst, secFace, expectedDistM, axis,
                    out pair.SheetAx, out pair.SheetAy, out pair.SheetBx, out pair.SheetBy);
                TryComputeSheetLeaderFromTwoSheetAnchors(
                    view,
                    pair.SheetAx, pair.SheetAy, pair.SheetBx, pair.SheetBy,
                    out pair.LeaderSheetX, out pair.LeaderSheetY,
                    faceA: outerFirst, faceB: secFace, nodeA: node, nodeB: node);
                if (pair.Angular && !BendNodeIsAbout90Degrees(node))
                {
                    TryComputeNon90AngularInnerLeader(
                        swApp, view, node, outerFirst, secFace, axis,
                        out pair.SheetAx, out pair.SheetAy, out pair.SheetBx, out pair.SheetBy,
                        out pair.LeaderSheetX, out pair.LeaderSheetY);
                }
                else if (pair.Angular)
                {
                    TryComputeAngularSheetLeader(
                        swApp, view, outerFirst, secFace, axis,
                        pair.SheetAx, pair.SheetAy, pair.SheetBx, pair.SheetBy,
                        out pair.LeaderSheetX, out pair.LeaderSheetY);
                    if (TryGetRecordedBendDimLeader(nodeLabel, out var actualLeaderX, out var actualLeaderY))
                    {
                        pair.LeaderSheetX = actualLeaderX;
                        pair.LeaderSheetY = actualLeaderY;
                    }
                }
                if (!TryGetNearestRecordedBendDimGeometry(
                        pair.SheetAx, pair.SheetAy, pair.SheetBx, pair.SheetBy,
                        out var geometry))
                    return;
                pair.SheetAx = geometry!.AnchorAX;
                pair.SheetAy = geometry.AnchorAY;
                pair.SheetBx = geometry.AnchorBX;
                pair.SheetBy = geometry.AnchorBY;
                pair.LeaderSheetX = geometry.SheetX;
                pair.LeaderSheetY = geometry.SheetY;
            }
            else
            {
                return;
            }

            pairs.Add(pair);
        }

        static bool TryResolveVisualPairSheetAnchors(
            ISldWorks swApp,
            View view,
            Face outerFirst,
            Face secFace,
            double expectedDistM,
            double[] axis,
            out double sheetAx,
            out double sheetAy,
            out double sheetBx,
            out double sheetBy)
        {
            sheetAx = sheetAy = sheetBx = sheetBy = double.NaN;
            double[]? pointOnA = null;
            double[]? pointOnB = null;

            if (TryResolveFirstSecondarySketchAnchorPoints(
                    outerFirst, secFace, expectedDistM, axis,
                    out pointOnA, out pointOnB, out _, out _, swApp, view) &&
                pointOnA != null && pointOnB != null)
            {
            }
            else if (TryGetParallelPlaneDimensionAnchorPoints(
                         outerFirst, secFace, expectedDistM, axis,
                         out pointOnA, out pointOnB, swApp, view) &&
                     pointOnA != null && pointOnB != null)
            {
            }
            else if (TryGetFaceInteriorPoint(outerFirst, out pointOnA) && pointOnA != null &&
                     TryGetFaceInteriorPoint(secFace, out pointOnB) && pointOnB != null)
            {
            }
            else
            {
                return false;
            }

            return TryModelPointToSheetXY(swApp, view, pointOnA, out sheetAx, out sheetAy) &&
                   TryModelPointToSheetXY(swApp, view, pointOnB, out sheetBx, out sheetBy);
        }

        sealed class BendFsPairGridPlacement
        {
            public BendFirstSecondaryVisualPair Pair = null!;
            public PointF FirstPt;
            public PointF SecPt;
        }

        static string FormatInterNodeVisualMeasurement(BendInterNodeVisualPair pair) =>
            string.IsNullOrWhiteSpace(pair.MeasurementLabel)
                ? $"{pair.DistMm:F1} mm"
                : pair.MeasurementLabel;

        static string FormatFirstSecondaryVisualDistLabelFromInterNodeStub(BendInterNodeVisualPair pair) =>
            string.IsNullOrWhiteSpace(pair.MeasurementLabel)
                ? $"面距{pair.DistMm:F1} mm"
                : pair.MeasurementLabel;

        static void SaveBendFirstSecondarySheetVisualization(
            ISldWorks swApp,
            View view,
            List<BendFirstSecondaryVisualPair> pairs)
        {
            var visibleLines = CollectBendFsVisibleStraightSegmentsSheet2D(swApp, view);
            var drawable = pairs
                .Where(p => !double.IsNaN(p.SheetAx) && !double.IsNaN(p.SheetAy) &&
                            !double.IsNaN(p.SheetBx) && !double.IsNaN(p.SheetBy))
                .OrderBy(p => p.NodeIndex)
                .ThenBy(p => p.OuterFirstAreaMm2)
                .ThenBy(p => p.SecondaryAreaMm2)
                .ToList();
            var dir = GetBendDimSourceDirectory();
            Directory.CreateDirectory(dir);
            int index = 0;
            foreach (var pair in drawable)
            {
                index++;
                var single = new List<BendInterNodeVisualPair> { ToInterNodeVisualStub(pair) };
                var noPlacementMarks = new List<BendDimLeaderPlacementMark>();
                BuildBendFsSheetFitLayout(
                    visibleLines,
                    single.Select(ToFirstSecondaryVisualStub).ToList(),
                    out var minX, out var minY, out var maxX, out var maxY,
                    out int canvasW, out int canvasH,
                    extraSheetPoints: EnumerateInterNodePlacementSheetPoints(single, noPlacementMarks));

                string stem = pair.Angular
                    ? $"benddim_first_first_debug_{index:000}"
                    : $"benddim_first_secondary_debug_{index:000}";
                var pngPath = Path.Combine(dir, stem + ".png");
                var svgPath = Path.Combine(dir, stem + ".svg");
                string categoryTitle = pair.Angular
                    ? $"一一级 · {pair.NodeLabel}"
                    : $"一二级 · {pair.NodeLabel}";

                using (var bmp = RenderInterNodeSheetBitmap(
                           visibleLines, single, noPlacementMarks,
                           minX, minY, maxX, maxY, canvasW, canvasH, 0, firstSecondary: true,
                           categoryTitle: categoryTitle))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                var svg = BuildInterNodeSheetSvg(
                    visibleLines, single, noPlacementMarks,
                    minX, minY, maxX, maxY, canvasW, canvasH, 0, firstSecondary: true,
                    categoryTitle: categoryTitle);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                Console.WriteLine($"节点内一级关系单组原图可视化已保存: {pngPath} · {categoryTitle}");
                Console.WriteLine($"节点内一级关系单组原图 SVG: {svgPath} · {categoryTitle} · {FormatFirstSecondaryVisualDistLabel(pair)}");
            }
        }

        static BendInterNodeVisualPair ToInterNodeVisualStub(BendFirstSecondaryVisualPair p) =>
            new BendInterNodeVisualPair
            {
                EdgeCtx = $"{p.NodeLabel} · {p.FirstFaceRole}→{p.SecondaryLevel}",
                NodeA = p.NodeIndex,
                NodeB = p.NodeIndex,
                DistMm = p.ExpectedDistMm,
                MeasurementLabel = p.Angular
                    ? $"夹角{p.ExpectedAngleDeg:F1}°"
                    : $"面距{p.ExpectedDistMm:F1} mm",
                FaceAAreaMm2 = p.OuterFirstAreaMm2,
                FaceBAreaMm2 = p.SecondaryAreaMm2,
                FaceANormalLabel = p.FirstFaceNormalLabel,
                FaceBNormalLabel = p.SecondaryNormalLabel,
                SheetAx = p.SheetAx,
                SheetAy = p.SheetAy,
                SheetBx = p.SheetBx,
                SheetBy = p.SheetBy,
                LeaderSheetX = p.LeaderSheetX,
                LeaderSheetY = p.LeaderSheetY
            };

        static void BuildBendFsPairGridLayout(
            List<BendFirstSecondaryVisualPair> pairs,
            out int canvasW,
            out int canvasH,
            out List<BendFsPairGridPlacement> placements)
        {
            placements = new List<BendFsPairGridPlacement>();
            canvasW = BendFsVisualMinCanvasW;
            int rows = Math.Max(pairs.Count, 1);
            canvasH = Math.Max(
                BendFsVisualMinCanvasH,
                BendFsPairTitleBandPx + rows * BendFsPairRowHeightPx + BendFsPairBottomPadPx);

            float leftX = BendFsPairSideInsetPx + 40f;
            float rightX = canvasW - BendFsPairSideInsetPx - 40f;

            for (int i = 0; i < pairs.Count; i++)
            {
                float cy = BendFsPairTitleBandPx + i * BendFsPairRowHeightPx + BendFsPairRowHeightPx * 0.5f;
                placements.Add(new BendFsPairGridPlacement
                {
                    Pair = pairs[i],
                    FirstPt = new PointF(leftX, cy),
                    SecPt = new PointF(rightX, cy)
                });
            }
        }

        static List<BendFsLineSeg2D> CollectBendFsVisibleStraightSegmentsSheet2D(ISldWorks swApp, View view)
        {
            var segments = new List<BendFsLineSeg2D>();
            object[]? comps;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                return segments;
            }

            if (comps == null)
                return segments;

            foreach (Component2 comp in comps)
            {
                if (comp == null)
                    continue;

                object[]? visibleEdges;
                try
                {
                    visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                }
                catch
                {
                    continue;
                }

                if (visibleEdges == null)
                    continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj is not Edge edge)
                        continue;

                    try
                    {
                        var curve = (Curve)edge.GetCurve();
                        if (curve == null || !curve.IsLine())
                            continue;

                        var sv = (Vertex)edge.GetStartVertex();
                        var ev = (Vertex)edge.GetEndVertex();
                        if (sv == null || ev == null)
                            continue;

                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3)
                            continue;

                        if (!TryModelPointToSheetXY(swApp, view, v0, out var x0, out var y0) ||
                            !TryModelPointToSheetXY(swApp, view, v1, out var x1, out var y1))
                            continue;

                        segments.Add(new BendFsLineSeg2D { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 });
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }

            return segments;
        }

        /// <summary>将图纸坐标按 X/Y 轴独立映射为等距网格：每个不同层级占一格，相邻层级等距，丢弃原尺寸比例。</summary>
        static void ApplyBendFsEqualSpacingSchematic(
            List<BendFsLineSeg2D> visibleLines,
            List<BendFirstSecondaryVisualPair> pairs,
            out List<BendFsLineSeg2D> schematicLines,
            out List<BendFirstSecondaryVisualPair> schematicPairs)
        {
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var seg in visibleLines)
            {
                xs.Add(seg.X0);
                xs.Add(seg.X1);
                ys.Add(seg.Y0);
                ys.Add(seg.Y1);
            }

            foreach (var p in pairs)
            {
                if (double.IsNaN(p.SheetAx))
                    continue;
                xs.Add(p.SheetAx);
                xs.Add(p.SheetBx);
                ys.Add(p.SheetAy);
                ys.Add(p.SheetBy);
                if (!double.IsNaN(p.LeaderSheetX) && !double.IsNaN(p.LeaderSheetY))
                {
                    xs.Add(p.LeaderSheetX);
                    ys.Add(p.LeaderSheetY);
                }
            }

            var xLevels = BuildBendFsEqualSpacingLevels(xs);
            var yLevels = BuildBendFsEqualSpacingLevels(ys);

            schematicLines = new List<BendFsLineSeg2D>(visibleLines.Count);
            foreach (var seg in visibleLines)
            {
                double x0 = MapBendFsToEqualSpacingAxis(seg.X0, xLevels);
                double y0 = MapBendFsToEqualSpacingAxis(seg.Y0, yLevels);
                double x1 = MapBendFsToEqualSpacingAxis(seg.X1, xLevels);
                double y1 = MapBendFsToEqualSpacingAxis(seg.Y1, yLevels);
                if (Math.Abs(x0 - x1) < 1e-9 && Math.Abs(y0 - y1) < 1e-9)
                    continue;

                schematicLines.Add(new BendFsLineSeg2D { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 });
            }

            schematicPairs = new List<BendFirstSecondaryVisualPair>(pairs.Count);
            foreach (var p in pairs)
            {
                var copy = new BendFirstSecondaryVisualPair
                {
                    NodeIndex = p.NodeIndex,
                    NodeLabel = p.NodeLabel,
                    FirstFaceRole = p.FirstFaceRole,
                    SecondaryLevel = p.SecondaryLevel,
                    OuterFirstAreaMm2 = p.OuterFirstAreaMm2,
                    SecondaryAreaMm2 = p.SecondaryAreaMm2,
                    FirstFaceNormalLabel = p.FirstFaceNormalLabel,
                    SecondaryNormalLabel = p.SecondaryNormalLabel,
                    ExpectedDistMm = p.ExpectedDistMm,
                    ExpectedAngleDeg = p.ExpectedAngleDeg,
                    Angular = p.Angular,
                    Parallel = p.Parallel
                };
                if (!double.IsNaN(p.SheetAx))
                {
                    copy.SheetAx = MapBendFsToEqualSpacingAxis(p.SheetAx, xLevels);
                    copy.SheetAy = MapBendFsToEqualSpacingAxis(p.SheetAy, yLevels);
                    copy.SheetBx = MapBendFsToEqualSpacingAxis(p.SheetBx, xLevels);
                    copy.SheetBy = MapBendFsToEqualSpacingAxis(p.SheetBy, yLevels);
                    if (!double.IsNaN(p.LeaderSheetX) && !double.IsNaN(p.LeaderSheetY))
                    {
                        copy.LeaderSheetX = MapBendFsToEqualSpacingAxis(p.LeaderSheetX, xLevels);
                        copy.LeaderSheetY = MapBendFsToEqualSpacingAxis(p.LeaderSheetY, yLevels);
                    }
                }

                schematicPairs.Add(copy);
            }
        }

        static List<double> BuildBendFsEqualSpacingLevels(List<double> values)
        {
            var levels = new List<double>();
            if (values == null || values.Count == 0)
                return levels;

            foreach (var v in values.OrderBy(x => x))
            {
                if (levels.Count == 0 || Math.Abs(v - levels[levels.Count - 1]) > BendFsEqualSpacingDedupeMm)
                    levels.Add(v);
            }

            return levels;
        }

        static double MapBendFsToEqualSpacingAxis(double value, List<double> levels)
        {
            if (levels == null || levels.Count == 0)
                return 0;
            if (levels.Count == 1)
                return 0;

            int idx = 0;
            double bestDist = Math.Abs(value - levels[0]);
            for (int i = 1; i < levels.Count; i++)
            {
                double dist = Math.Abs(value - levels[i]);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    idx = i;
                }
            }

            return idx;
        }

        static void BuildBendFsSheetFitLayout(
            List<BendFsLineSeg2D> visibleLines,
            List<BendFirstSecondaryVisualPair> pairs,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY,
            out int canvasW,
            out int canvasH,
            IEnumerable<(double x, double y)>? extraSheetPoints = null)
        {
            double bxMin = double.PositiveInfinity;
            double byMin = double.PositiveInfinity;
            double bxMax = double.NegativeInfinity;
            double byMax = double.NegativeInfinity;

            foreach (var seg in visibleLines)
            {
                bxMin = Math.Min(bxMin, Math.Min(seg.X0, seg.X1));
                byMin = Math.Min(byMin, Math.Min(seg.Y0, seg.Y1));
                bxMax = Math.Max(bxMax, Math.Max(seg.X0, seg.X1));
                byMax = Math.Max(byMax, Math.Max(seg.Y0, seg.Y1));
            }

            foreach (var p in pairs)
            {
                if (double.IsNaN(p.SheetAx))
                    continue;
                bxMin = Math.Min(bxMin, Math.Min(p.SheetAx, p.SheetBx));
                byMin = Math.Min(byMin, Math.Min(p.SheetAy, p.SheetBy));
                bxMax = Math.Max(bxMax, Math.Max(p.SheetAx, p.SheetBx));
                byMax = Math.Max(byMax, Math.Max(p.SheetAy, p.SheetBy));
            }

            if (extraSheetPoints != null)
            {
                foreach (var (x, y) in extraSheetPoints)
                {
                    if (double.IsNaN(x) || double.IsNaN(y))
                        continue;
                    bxMin = Math.Min(bxMin, x);
                    byMin = Math.Min(byMin, y);
                    bxMax = Math.Max(bxMax, x);
                    byMax = Math.Max(byMax, y);
                }
            }

            if (double.IsInfinity(bxMin))
            {
                bxMin = byMin = 0;
                bxMax = byMax = 1;
            }

            double spanX = Math.Max(bxMax - bxMin, 1e-9);
            double spanY = Math.Max(byMax - byMin, 1e-9);
            double padX = spanX * 0.06;
            double padY = spanY * 0.06;
            minX = bxMin - padX;
            minY = byMin - padY;
            maxX = bxMax + padX;
            maxY = byMax + padY;
            spanX = maxX - minX;
            spanY = maxY - minY;

            double aspect = spanX / spanY;
            if (aspect > (double)BendFsVisualMinCanvasW / BendFsVisualMinCanvasH)
            {
                canvasW = BendFsVisualMinCanvasW;
                canvasH = Math.Max(BendFsVisualMinCanvasH, (int)Math.Round(BendFsVisualMinCanvasW / aspect));
            }
            else
            {
                canvasH = BendFsVisualMinCanvasH;
                canvasW = Math.Max(BendFsVisualMinCanvasW, (int)Math.Round(BendFsVisualMinCanvasH * aspect));
            }
        }

        static PointF BendFsDataToCanvas(
            double x,
            double y,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            double spanX = Math.Max(maxX - minX, 1e-9);
            double spanY = Math.Max(maxY - minY, 1e-9);
            double drawW = canvasW - BendFsVisualPaddingPx * 2.0;
            double drawH = canvasH - BendFsVisualPaddingPx * 2.0;
            // 等比缩放，避免图纸上垂直的放置偏移在预览里被拉成斜线
            double scale = Math.Min(drawW / spanX, drawH / spanY);
            double usedW = spanX * scale;
            double usedH = spanY * scale;
            float ox = BendFsVisualPaddingPx + (float)((drawW - usedW) * 0.5);
            float oy = BendFsVisualPaddingPx + (float)((drawH - usedH) * 0.5);
            float px = ox + (float)((x - minX) * scale);
            float py = oy + (float)((maxY - y) * scale);
            return new PointF(px, py);
        }

        /// <summary>在两锚点中点沿 A→B 方向画固定画布长度的等长线段。</summary>
        static void BuildBendFsEqualLengthCanvasLine(
            PointF anchorA,
            PointF anchorB,
            float halfLenPx,
            out PointF lineA,
            out PointF lineB,
            out PointF labelMid)
        {
            labelMid = new PointF(
                (anchorA.X + anchorB.X) * 0.5f,
                (anchorA.Y + anchorB.Y) * 0.5f);
            float dx = anchorB.X - anchorA.X;
            float dy = anchorB.Y - anchorA.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            float ux;
            float uy;
            if (len < 1e-6f)
            {
                ux = 1f;
                uy = 0f;
            }
            else
            {
                ux = dx / len;
                uy = dy / len;
            }

            lineA = new PointF(labelMid.X - ux * halfLenPx, labelMid.Y - uy * halfLenPx);
            lineB = new PointF(labelMid.X + ux * halfLenPx, labelMid.Y + uy * halfLenPx);
        }

        static Bitmap CreateBendFsSupersampledBitmap(int canvasW, int canvasH, Action<Graphics> draw)
        {
            float s = BendFsPngSupersample;
            int w = Math.Max(1, (int)Math.Ceiling(canvasW * s));
            int h = Math.Max(1, (int)Math.Ceiling(canvasH * s));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.ScaleTransform(s, s);
                draw(g);
            }

            return bmp;
        }

        static Bitmap RenderBendFsPairGridBitmap(
            List<BendFsPairGridPlacement> placements,
            int totalPairCount,
            int canvasW,
            int canvasH)
        {
            return CreateBendFsSupersampledBitmap(canvasW, canvasH, g =>
            {
                g.Clear(Color.FromArgb(250, 252, 255));

                using (var dimPen = new Pen(Color.FromArgb(220, 38, 38), 2.5f))
                using (var rowPen = new Pen(Color.FromArgb(226, 232, 240), 1.25f))
                using (var firstBrush = new SolidBrush(Color.FromArgb(37, 99, 235)))
                using (var secBrush = new SolidBrush(Color.FromArgb(234, 88, 12)))
                using (var labelFont = CreateBendGraphFont(11f))
                using (var titleFont = CreateBendGraphFont(15f))
                using (var titleBrush = new SolidBrush(Color.FromArgb(26, 32, 44)))
                {
                    string title =
                        $"benddim 节点内一级关系预期标注  配对={totalPairCount}（逐行等距排布）  {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                    var titleSize = g.MeasureString(title, titleFont);
                    g.DrawString(title, titleFont, titleBrush, (canvasW - titleSize.Width) * 0.5f, 8f);

                    const float dotR = 5f;

                    for (int i = 0; i < placements.Count; i++)
                    {
                        var item = placements[i];
                        var p = item.Pair;
                        var a = item.FirstPt;
                        var b = item.SecPt;

                        if (i > 0)
                        {
                            float sepY = BendFsPairTitleBandPx + i * BendFsPairRowHeightPx;
                            g.DrawLine(rowPen, BendFsPairSideInsetPx, sepY, canvasW - BendFsPairSideInsetPx, sepY);
                        }

                        BuildBendFsEqualLengthCanvasLine(
                            a, b, BendFsPairDimHalfLenPx, out var lineA, out var lineB, out var labelMid);
                        g.DrawLine(dimPen, lineA, lineB);
                        g.FillEllipse(firstBrush, a.X - dotR, a.Y - dotR, dotR * 2, dotR * 2);
                        g.FillEllipse(secBrush, b.X - dotR, b.Y - dotR, dotR * 2, dotR * 2);

                        string label = FormatFirstSecondaryVisualPairLabel(p);
                        string distLabel = FormatFirstSecondaryVisualDistLabel(p);
                        var labelSize = g.MeasureString(label, labelFont);
                        var distSize = g.MeasureString(distLabel, labelFont);
                        var mid = new PointF(
                            labelMid.X - labelSize.Width * 0.5f,
                            labelMid.Y - labelSize.Height - distSize.Height - 4f);
                        using (var bg = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                        {
                            g.FillRectangle(bg, mid.X - 2, mid.Y - 2, labelSize.Width + 4, labelSize.Height + 4);
                        }

                        g.DrawString(label, labelFont, dimPen.Brush, mid.X, mid.Y);
                        g.DrawString(distLabel, labelFont, dimPen.Brush,
                            labelMid.X - distSize.Width * 0.5f, labelMid.Y + 4f);
                        g.DrawString(
                            FormatFirstSecondaryVisualFaceColumnLabel(p.OuterFirstAreaMm2, p.FirstFaceNormalLabel),
                            labelFont, firstBrush, a.X + 8, a.Y - 14);
                        g.DrawString(
                            FormatFirstSecondaryVisualFaceColumnLabel(p.SecondaryAreaMm2, p.SecondaryNormalLabel),
                            labelFont, secBrush, b.X - 8, b.Y - 14,
                            new StringFormat { Alignment = StringAlignment.Far });
                    }
                }
            });
        }

        static string BuildBendFsPairGridSvg(
            List<BendFsPairGridPlacement> placements,
            int totalPairCount,
            int canvasW,
            int canvasH)
        {
            var sb = new StringBuilder();
            sb.AppendLine(
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW}\" height=\"{canvasH}\" viewBox=\"0 0 {canvasW} {canvasH}\">");
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fafcff\"/>");
            sb.AppendLine(
                $"<text x=\"{canvasW / 2}\" y=\"28\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"18\" fill=\"#1a202c\">benddim 节点内一级关系预期标注 · 配对={totalPairCount}（逐行等距排布）</text>");

            const float dotR = 6.5f;

            for (int i = 0; i < placements.Count; i++)
            {
                var item = placements[i];
                var p = item.Pair;
                var a = item.FirstPt;
                var b = item.SecPt;

                if (i > 0)
                {
                    float sepY = BendFsPairTitleBandPx + i * BendFsPairRowHeightPx;
                    sb.AppendLine(
                        $"<line x1=\"{BendFsPairSideInsetPx}\" y1=\"{sepY:F1}\" x2=\"{canvasW - BendFsPairSideInsetPx}\" y2=\"{sepY:F1}\" stroke=\"#e2e8f0\" stroke-width=\"1.5\"/>");
                }

                BuildBendFsEqualLengthCanvasLine(
                    a, b, BendFsPairDimHalfLenPx, out var lineA, out var lineB, out var labelMid);
                sb.AppendLine(
                    $"<line x1=\"{lineA.X:F1}\" y1=\"{lineA.Y:F1}\" x2=\"{lineB.X:F1}\" y2=\"{lineB.Y:F1}\" stroke=\"#dc2626\" stroke-width=\"3\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{a.X:F1}\" cy=\"{a.Y:F1}\" r=\"{dotR:F1}\" fill=\"#2563eb\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{b.X:F1}\" cy=\"{b.Y:F1}\" r=\"{dotR:F1}\" fill=\"#ea580c\"/>");

                string label = FormatFirstSecondaryVisualPairLabel(p);
                string distLabel = FormatFirstSecondaryVisualDistLabel(p);
                sb.AppendLine(
                    $"<text x=\"{labelMid.X:F1}\" y=\"{labelMid.Y - 20:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" fill=\"#dc2626\">{EscapeSvgText(label)}</text>");
                sb.AppendLine(
                    $"<text x=\"{labelMid.X:F1}\" y=\"{labelMid.Y + 16:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" font-weight=\"600\" fill=\"#dc2626\">{EscapeSvgText(distLabel)}</text>");
                sb.AppendLine(
                    $"<text x=\"{a.X + 8:F1}\" y=\"{a.Y - 8:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"13\" fill=\"#2563eb\">{EscapeSvgText(FormatFirstSecondaryVisualFaceColumnLabel(p.OuterFirstAreaMm2, p.FirstFaceNormalLabel))}</text>");
                sb.AppendLine(
                    $"<text x=\"{b.X - 8:F1}\" y=\"{b.Y - 8:F1}\" text-anchor=\"end\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"13\" fill=\"#ea580c\">{EscapeSvgText(FormatFirstSecondaryVisualFaceColumnLabel(p.SecondaryAreaMm2, p.SecondaryNormalLabel))}</text>");
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static Bitmap RenderInterNodeSheetBitmap(
            List<BendFsLineSeg2D> visibleLines,
            List<BendInterNodeVisualPair> pairs,
            List<BendDimLeaderPlacementMark> placementMarks,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH,
            int graphEdgeCount,
            bool firstSecondary = false,
            string? categoryTitle = null)
        {
            return CreateBendFsSupersampledBitmap(canvasW, canvasH, g =>
            {
                g.Clear(Color.FromArgb(250, 252, 255));

                using (var visiblePen = new Pen(Color.FromArgb(148, 163, 184), 1.5f))
                using (var dimPen = new Pen(Color.FromArgb(192, 86, 33), 3f))
                using (var leaderGuidePen = new Pen(Color.FromArgb(168, 85, 247), 1.6f) { DashStyle = DashStyle.Dash })
                using (var nodeABrush = new SolidBrush(Color.FromArgb(37, 99, 235)))
                using (var nodeBBrush = new SolidBrush(Color.FromArgb(234, 88, 12)))
                using (var predictedBrush = new SolidBrush(Color.FromArgb(168, 85, 247)))
                using (var keptBrush = new SolidBrush(Color.FromArgb(22, 163, 74)))
                using (var droppedBrush = new SolidBrush(Color.FromArgb(220, 38, 38)))
                using (var labelFont = CreateBendGraphFont(12f))
                using (var titleFont = CreateBendGraphFont(16f))
                using (var titleBrush = new SolidBrush(Color.FromArgb(26, 32, 44)))
                {
                    int keptN = placementMarks.Count(m => m.Kept);
                    int dropN = placementMarks.Count(m => !m.Kept);
                    string title = !string.IsNullOrEmpty(categoryTitle)
                        ? $"benddim {categoryTitle} · 放置✓{keptN}/×{dropN}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}"
                        : firstSecondary
                            ? $"benddim 一级—二级 · 对={pairs.Count} · 放置✓{keptN}/×{dropN}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}"
                            : $"benddim 节点间 · 图边={graphEdgeCount} · 对={pairs.Count} · 放置✓{keptN}/×{dropN}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                    var titleSize = g.MeasureString(title, titleFont);
                    g.DrawString(title, titleFont, titleBrush, (canvasW - titleSize.Width) * 0.5f, 8f);
                    g.DrawString(
                        firstSecondary
                            ? "灰=零件线段  橙线=一级—二级锚点对  紫◇=文字放置位置"
                            : "灰=轮廓  橙线=锚点对  紫◇=预期放置(中点⊥折弯面法向15mm，偏下往下)  绿●=实际保留  红●=Add后丢弃",
                        labelFont, titleBrush, 12f, 28f);

                    foreach (var line in visibleLines)
                    {
                        var a = BendFsDataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                        var b = BendFsDataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                        g.DrawLine(visiblePen, a, b);
                    }

                    foreach (var p in pairs)
                    {
                        if (double.IsNaN(p.SheetAx))
                            continue;

                        var a = BendFsDataToCanvas(p.SheetAx, p.SheetAy, minX, minY, maxX, maxY, canvasW, canvasH);
                        var b = BendFsDataToCanvas(p.SheetBx, p.SheetBy, minX, minY, maxX, maxY, canvasW, canvasH);
                        g.DrawLine(dimPen, a, b);
                        g.FillEllipse(nodeABrush, a.X - 6.5f, a.Y - 6.5f, 13, 13);
                        g.FillEllipse(nodeBBrush, b.X - 6.5f, b.Y - 6.5f, 13, 13);

                        var mid = new PointF((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f);
                        string label = firstSecondary
                            ? FormatFirstSecondaryVisualDistLabelFromInterNodeStub(p)
                            : FormatInterNodeVisualMeasurement(p);
                        var labelSize = g.MeasureString(label, labelFont);
                        using (var bg = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                        {
                            g.FillRectangle(
                                bg, mid.X - labelSize.Width * 0.5f - 2, mid.Y - labelSize.Height - 2,
                                labelSize.Width + 4, labelSize.Height + 4);
                        }

                        g.DrawString(
                            label, labelFont, dimPen.Brush,
                            mid.X - labelSize.Width * 0.5f, mid.Y - labelSize.Height);
                        g.DrawString(
                            firstSecondary
                                ? $"一级：{FormatFirstSecondaryVisualFaceColumnLabel(p.FaceAAreaMm2, p.FaceANormalLabel)}"
                                : $"{p.EdgeCtx} · {FormatFirstSecondaryVisualFaceColumnLabel(p.FaceAAreaMm2, p.FaceANormalLabel)}",
                            labelFont, titleBrush, a.X + 6, a.Y - 14);

                        if (!double.IsNaN(p.LeaderSheetX) && !double.IsNaN(p.LeaderSheetY))
                        {
                            var lp = BendFsDataToCanvas(
                                p.LeaderSheetX, p.LeaderSheetY, minX, minY, maxX, maxY, canvasW, canvasH);
                            g.DrawLine(leaderGuidePen, mid, lp);
                            DrawBendFsLeaderDiamond(g, predictedBrush, lp, 9f);
                            g.DrawString("预期放", labelFont, predictedBrush, lp.X + 8, lp.Y - 6);
                        }
                    }

                    foreach (var m in placementMarks)
                    {
                        if (double.IsNaN(m.SheetX) || double.IsNaN(m.SheetY))
                            continue;
                        var lp = BendFsDataToCanvas(
                            m.SheetX, m.SheetY, minX, minY, maxX, maxY, canvasW, canvasH);
                        var brush = m.Kept ? keptBrush : droppedBrush;
                        g.FillEllipse(brush, lp.X - 7, lp.Y - 7, 14, 14);
                        using (var ring = new Pen(Color.White, 1.8f))
                            g.DrawEllipse(ring, lp.X - 7, lp.Y - 7, 14, 14);
                        g.DrawString(m.Label, labelFont, brush, lp.X + 8, lp.Y + 2);
                    }
                }
            });
        }

        static void DrawBendFsLeaderDiamond(Graphics g, Brush brush, PointF c, float r)
        {
            var pts = new[]
            {
                new PointF(c.X, c.Y - r),
                new PointF(c.X + r, c.Y),
                new PointF(c.X, c.Y + r),
                new PointF(c.X - r, c.Y),
            };
            g.FillPolygon(brush, pts);
        }

        static string BuildInterNodeSheetSvg(
            List<BendFsLineSeg2D> visibleLines,
            List<BendInterNodeVisualPair> pairs,
            List<BendDimLeaderPlacementMark> placementMarks,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH,
            int graphEdgeCount,
            bool firstSecondary = false,
            string? categoryTitle = null)
        {
            int keptN = placementMarks.Count(m => m.Kept);
            int dropN = placementMarks.Count(m => !m.Kept);
            var sb = new StringBuilder();
            sb.AppendLine(
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW}\" height=\"{canvasH}\" viewBox=\"0 0 {canvasW} {canvasH}\">");
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fafcff\"/>");
            string title = !string.IsNullOrEmpty(categoryTitle)
                ? $"benddim {categoryTitle} · 放置✓{keptN}/×{dropN}"
                : firstSecondary
                    ? $"benddim 一级—二级 · 对={pairs.Count} · 放置✓{keptN}/×{dropN}"
                    : $"benddim 节点间 · 图边={graphEdgeCount} · 对={pairs.Count} · 放置✓{keptN}/×{dropN}";
            string legend = firstSecondary
                ? "灰=零件线段 · 橙线=一级—二级锚点对 · 紫◇=文字放置位置"
                : "灰=轮廓 · 橙线=锚点对 · 紫◇=预期放置(中点⊥折弯面法向，偏下往下) · 绿●=实际保留 · 红●=Add后丢弃";
            sb.AppendLine(
                $"<text x=\"{canvasW / 2}\" y=\"28\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"18\" fill=\"#1a202c\">{EscapeSvgText(title)}</text>");
            sb.AppendLine(
                $"<text x=\"16\" y=\"52\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" fill=\"#1a202c\">{EscapeSvgText(legend)}</text>");

            foreach (var line in visibleLines)
            {
                var a = BendFsDataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = BendFsDataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(
                    $"<line x1=\"{a.X:F1}\" y1=\"{a.Y:F1}\" x2=\"{b.X:F1}\" y2=\"{b.Y:F1}\" stroke=\"#94a3b8\" stroke-width=\"1.5\"/>");
            }

            foreach (var p in pairs)
            {
                if (double.IsNaN(p.SheetAx))
                    continue;

                var a = BendFsDataToCanvas(p.SheetAx, p.SheetAy, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = BendFsDataToCanvas(p.SheetBx, p.SheetBy, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(
                    $"<line x1=\"{a.X:F1}\" y1=\"{a.Y:F1}\" x2=\"{b.X:F1}\" y2=\"{b.Y:F1}\" stroke=\"#c05621\" stroke-width=\"3\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{a.X:F1}\" cy=\"{a.Y:F1}\" r=\"6.5\" fill=\"#2563eb\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{b.X:F1}\" cy=\"{b.Y:F1}\" r=\"6.5\" fill=\"#ea580c\"/>");

                float mx = (a.X + b.X) * 0.5f;
                float my = (a.Y + b.Y) * 0.5f - 8;
                string measurementLabel = firstSecondary
                    ? FormatFirstSecondaryVisualDistLabelFromInterNodeStub(p)
                    : FormatInterNodeVisualMeasurement(p);
                string faceLabel = firstSecondary
                    ? $"一级：{FormatFirstSecondaryVisualFaceColumnLabel(p.FaceAAreaMm2, p.FaceANormalLabel)}"
                    : $"{p.EdgeCtx} · {FormatFirstSecondaryVisualFaceColumnLabel(p.FaceAAreaMm2, p.FaceANormalLabel)}";
                sb.AppendLine(
                    $"<text x=\"{mx:F1}\" y=\"{my:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" fill=\"#c05621\">{EscapeSvgText(measurementLabel)}</text>");
                sb.AppendLine(
                    $"<text x=\"{a.X + 8:F1}\" y=\"{a.Y - 10:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"13\" fill=\"#1a202c\">{EscapeSvgText(faceLabel)}</text>");

                if (!double.IsNaN(p.LeaderSheetX) && !double.IsNaN(p.LeaderSheetY))
                {
                    var lp = BendFsDataToCanvas(
                        p.LeaderSheetX, p.LeaderSheetY, minX, minY, maxX, maxY, canvasW, canvasH);
                    sb.AppendLine(
                        $"<line x1=\"{mx:F1}\" y1=\"{(a.Y + b.Y) * 0.5f:F1}\" x2=\"{lp.X:F1}\" y2=\"{lp.Y:F1}\" stroke=\"#a855f7\" stroke-width=\"1.6\" stroke-dasharray=\"5 4\"/>");
                    sb.AppendLine(
                        $"<polygon points=\"{lp.X:F1},{lp.Y - 9:F1} {lp.X + 9:F1},{lp.Y:F1} {lp.X:F1},{lp.Y + 9:F1} {lp.X - 9:F1},{lp.Y:F1}\" fill=\"#a855f7\"/>");
                    sb.AppendLine(
                        $"<text x=\"{lp.X + 11:F1}\" y=\"{lp.Y - 2:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"13\" fill=\"#a855f7\">预期放</text>");
                }
            }

            foreach (var m in placementMarks)
            {
                if (double.IsNaN(m.SheetX) || double.IsNaN(m.SheetY))
                    continue;
                var lp = BendFsDataToCanvas(m.SheetX, m.SheetY, minX, minY, maxX, maxY, canvasW, canvasH);
                string fill = m.Kept ? "#16a34a" : "#dc2626";
                sb.AppendLine(
                    $"<circle cx=\"{lp.X:F1}\" cy=\"{lp.Y:F1}\" r=\"7.5\" fill=\"{fill}\" stroke=\"#fff\" stroke-width=\"1.8\"/>");
                sb.AppendLine(
                    $"<text x=\"{lp.X + 11:F1}\" y=\"{lp.Y + 5:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"13\" fill=\"{fill}\">{EscapeSvgText(m.Label)}</text>");
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }
    }
}
