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
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        const int BendGraphVisualPaddingPx = 64;
        const int BendGraphVisualNodeWidthPx = 640;
        const int BendGraphVisualLineHeightPx = 34;
        const int BendGraphVisualNodePadPx = 24;
        const int BendGraphVisualPairRowHeightPx = 48;
        const float BendGraphChainStepPx = 640f;
        const int BendGraphTitleBandPx = 56;
        const float BendGraphNodeGapPx = 56f;
        const float BendGraphPngSupersample = 2f;

        sealed class BendGraphLayoutState
        {
            public List<(int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs, List<string> rayLines)> NodeBoxes = new();
            public Dictionary<int, PointF> Positions = new();
            public Dictionary<int, PointF> CenterAnchors = new();
            public List<BendDimInterNodeFaceReservation> InterNodeReservations = new();
            public List<BendInterNodeVisualPair> InterNodeVisualPairs = new();
            /// <summary>折弯轴经 ModelToView 后视图空间 |Z|/|V|&gt;0.999 的节点（轴沿视图法向，可标台阶）。</summary>
            public HashSet<int> BendAxisAlongViewZ = new HashSet<int>();
            public Dictionary<int, List<BendDimSelectByRayProbe>> SelectByRayProbesByNode = new();
            public Dictionary<string, List<BendDimSelectByRayProbe>> SelectByRayProbesByEdge = new();
            public int CanvasW;
            public int CanvasH;
        }

        static void SaveBendGraphVisualization(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs = null,
            List<BendDimInterNodeFaceReservation>? interNodeReservations = null,
            List<BendInterNodeVisualPair>? interNodeVisualPairs = null,
            ISldWorks? swApp = null,
            View? view = null)
        {
            if (nodes == null || nodes.Count == 0)
                return;

            try
            {
                var dir = GetBendDimSourceDirectory();
                Directory.CreateDirectory(dir);
                var svgPath = Path.Combine(dir, "bend_graph.svg");
                var pngPath = Path.Combine(dir, "bend_graph.png");

                var layout = BuildBendGraphLayout(
                    nodes, graphEdges, firstSecondaryPairs, interNodeReservations,
                    interNodeVisualPairs, swApp, view);

                var svg = BuildBendGraphSvg(nodes, graphEdges, layout, swApp, view);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                using (var bmp = RenderBendGraphBitmap(nodes, graphEdges, layout, swApp, view))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                int pairCount = firstSecondaryPairs?.Count ?? 0;
                int interCount = interNodeVisualPairs?.Count ?? 0;
                int rayCount = layout.SelectByRayProbesByNode.Values.Sum(l => l.Count)
                    + layout.SelectByRayProbesByEdge.Values.Sum(l => l.Count);
                Console.WriteLine(
                    pairCount + interCount + rayCount > 0
                        ? $"折弯图可视化已保存: {pngPath}（一级—二级 {pairCount} 组 · 节点间 {interCount} 条 · SelectByRay {rayCount} 次；有坐标即曾调用 SelectByRay）"
                        : $"折弯图可视化已保存: {pngPath}（节点等距拓扑排布）");
                Console.WriteLine($"折弯图 SVG: {svgPath}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"保存折弯图可视化失败: {ex.Message}");
            }
        }

        static BendGraphLayoutState BuildBendGraphLayout(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs,
            List<BendDimInterNodeFaceReservation>? interNodeReservations,
            List<BendInterNodeVisualPair>? interNodeVisualPairs,
            ISldWorks? swApp,
            View? view)
        {
            var layout = new BendGraphLayoutState
            {
                InterNodeReservations = interNodeReservations ?? new List<BendDimInterNodeFaceReservation>(),
                InterNodeVisualPairs = interNodeVisualPairs ?? new List<BendInterNodeVisualPair>(),
                SelectByRayProbesByNode = new Dictionary<int, List<BendDimSelectByRayProbe>>(),
                SelectByRayProbesByEdge = new Dictionary<string, List<BendDimSelectByRayProbe>>()
            };
            if (BendDimExportSelectByRayVisualization)
            {
                var (byNode, byEdge) = BuildSelectByRayProbeVisualIndex();
                layout.SelectByRayProbesByNode = byNode;
                layout.SelectByRayProbesByEdge = byEdge;
            }
            int maxNodeH = 0;

            for (int i = 0; i < nodes.Count; i++)
            {
                var lines = BuildBendGraphNodeLines(nodes[i], i);
                if (nodes[i].Axis != null &&
                    _bendDimModelToViewXform != null)
                {
                    if (IsBendAxisPerpendicularToDrawingViewPlane(nodes[i].Axis, _bendDimModelToViewXform))
                    {
                        layout.BendAxisAlongViewZ.Add(i);
                        lines.Insert(1, "折弯轴→视图Z（⊥图面，可标）");
                    }
                    else
                    {
                        lines.Insert(1, "折弯轴不⊥图面（跳过一二级标注）");
                    }
                }

                var nodePairs = layout.BendAxisAlongViewZ.Contains(i)
                    ? firstSecondaryPairs?
                        .Where(p => p.NodeIndex == i)
                        .OrderBy(p => p.OuterFirstAreaMm2)
                        .ThenByDescending(p => p.ExpectedDistMm)
                        .ToList() ?? new List<BendFirstSecondaryVisualPair>()
                    : new List<BendFirstSecondaryVisualPair>();

                if (nodePairs.Count > 0)
                    lines.Add($"一级—二级预期 {nodePairs.Count} 组");

                layout.SelectByRayProbesByNode.TryGetValue(i, out var nodeRays);
                nodeRays ??= new List<BendDimSelectByRayProbe>();
                var rayLines = new List<string>();
                if (nodeRays.Count > 0)
                {
                    foreach (var pairLine in FormatSelectByRayProbePairLines(nodeRays))
                        rayLines.Add(pairLine);
                }

                int pairBlockH = nodePairs.Count > 0
                    ? BendGraphVisualLineHeightPx + nodePairs.Count * BendGraphVisualPairRowHeightPx + 8
                    : 0;
                int h = BendGraphVisualNodePadPx * 2
                    + lines.Count * BendGraphVisualLineHeightPx
                    + pairBlockH
                    + rayLines.Count * BendGraphVisualLineHeightPx;
                maxNodeH = Math.Max(maxNodeH, h);
                layout.NodeBoxes.Add((i, BendGraphVisualNodeWidthPx, h, lines, nodePairs, rayLines));
            }

            BuildBendGraphLayoutEqualSpacing(layout, nodes, graphEdges, maxNodeH);
            return layout;
        }

        /// <summary>沿图边等距排布；边方向仍取配对面法向在视图 XY 的投影。</summary>
        static void BuildBendGraphLayoutEqualSpacing(
            BendGraphLayoutState layout,
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            int maxNodeH)
        {
            var adj = BuildBendGraphAdjacency(graphEdges);
            int start = nodes.Count > 0
                ? (adj.Count > 0
                    ? adj.OrderBy(kv => kv.Value.Count).ThenBy(kv => kv.Key).First().Key
                    : 0)
                : 0;

            var layoutPts = new Dictionary<int, PointF>();
            if (nodes.Count > 0)
            {
                float halfW = BendGraphVisualNodeWidthPx * 0.5f;
                float halfH = maxNodeH * 0.5f;
                layoutPts[start] = new PointF(0, 0);
                var placed = new HashSet<int> { start };
                var queue = new Queue<int>();
                queue.Enqueue(start);
                var prevStepDir = new Dictionary<int, PointF>();

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    if (!adj.TryGetValue(cur, out var nbs))
                        continue;

                    foreach (var nb in nbs.OrderBy(x => x))
                    {
                        if (!placed.Add(nb))
                            continue;

                        var edge = graphEdges.FirstOrDefault(e =>
                            (e.NodeA == cur && e.NodeB == nb) || (e.NodeA == nb && e.NodeB == cur));
                        PointF dir = edge != null
                            ? GetEdgeLayoutDirectionUnit(nodes, edge, layoutPts[cur], layoutPts.Values.ToList())
                            : new PointF(1f, 0f);

                        if (prevStepDir.TryGetValue(cur, out var inDir) &&
                            Dot2(inDir, dir) < -0.15f)
                        {
                            var lane = PerpUnit2(inDir);
                            if (Dot2(lane, dir) < 0)
                                lane = new PointF(-lane.X, -lane.Y);
                            dir = Normalize2(new PointF(dir.X + lane.X * 0.65f, dir.Y + lane.Y * 0.65f));
                        }

                        layoutPts[nb] = FindNonOverlappingLayoutPoint(
                            layoutPts[cur], dir, layoutPts, halfW, halfH, BendGraphNodeGapPx);
                        prevStepDir[nb] = Normalize2(new PointF(
                            layoutPts[nb].X - layoutPts[cur].X,
                            layoutPts[nb].Y - layoutPts[cur].Y));
                        queue.Enqueue(nb);
                    }
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    if (layoutPts.ContainsKey(i))
                        continue;
                    layoutPts[i] = FindNonOverlappingLayoutPoint(
                        new PointF(0, layoutPts.Count * BendGraphChainStepPx),
                        new PointF(1f, 0f),
                        layoutPts, halfW, halfH, BendGraphNodeGapPx);
                }
            }

            float minLX = layoutPts.Count > 0 ? layoutPts.Values.Min(p => p.X) : 0;
            float minLY = layoutPts.Count > 0 ? layoutPts.Values.Min(p => p.Y) : 0;

            foreach (var kv in layoutPts)
            {
                float cx = (kv.Value.X - minLX) + BendGraphVisualNodeWidthPx * 0.5f;
                float cy = (kv.Value.Y - minLY) + maxNodeH * 0.5f;
                var box = layout.NodeBoxes[kv.Key];
                layout.CenterAnchors[kv.Key] = new PointF(cx, cy);
                layout.Positions[kv.Key] = new PointF(cx - box.width * 0.5f, cy - box.height * 0.5f);
            }

            ResolveBendGraphNodeOverlaps(layout);
            FitBendGraphLayoutToCanvas(layout, maxNodeH);
        }

        static float Dot2(PointF a, PointF b) => a.X * b.X + a.Y * b.Y;

        static PointF Normalize2(PointF v)
        {
            float len = (float)Math.Sqrt(v.X * v.X + v.Y * v.Y);
            if (len < 1e-4f)
                return new PointF(1f, 0f);
            return new PointF(v.X / len, v.Y / len);
        }

        static PointF PerpUnit2(PointF v)
        {
            var p = new PointF(-v.Y, v.X);
            return Normalize2(p);
        }

        static bool LogicalNodeRectsOverlap(
            PointF a,
            PointF b,
            float halfW,
            float halfH,
            float gap)
        {
            return Math.Abs(a.X - b.X) < halfW * 2 + gap &&
                   Math.Abs(a.Y - b.Y) < halfH * 2 + gap;
        }

        static bool LogicalNodeOverlapsAny(
            PointF candidate,
            Dictionary<int, PointF> layoutPts,
            float halfW,
            float halfH,
            float gap)
        {
            foreach (var kv in layoutPts)
            {
                if (LogicalNodeRectsOverlap(candidate, kv.Value, halfW, halfH, gap))
                    return true;
            }

            return false;
        }

        static PointF FindNonOverlappingLayoutPoint(
            PointF from,
            PointF preferredDir,
            Dictionary<int, PointF> layoutPts,
            float halfW,
            float halfH,
            float gap)
        {
            PointF baseDir = Normalize2(preferredDir);
            float step = BendGraphChainStepPx;

            for (int attempt = 0; attempt < 20; attempt++)
            {
                PointF dir = baseDir;
                float useStep = step;

                if (attempt == 1)
                    dir = PerpUnit2(baseDir);
                else if (attempt == 2)
                {
                    var p = PerpUnit2(baseDir);
                    dir = new PointF(-p.X, -p.Y);
                }
                else if (attempt == 3)
                    dir = new PointF(-baseDir.X, -baseDir.Y);
                else if (attempt >= 4 && attempt < 8)
                {
                    dir = baseDir;
                    useStep = step * (1f + (attempt - 3) * 0.12f);
                }
                else if (attempt >= 8)
                {
                    var lane = PerpUnit2(baseDir);
                    float laneSign = ((attempt - 8) % 2 == 0) ? 1f : -1f;
                    float laneMag = (BendGraphChainStepPx * 0.55f) * (((attempt - 8) / 2) + 1);
                    var candidate = new PointF(
                        from.X + baseDir.X * step + lane.X * laneMag * laneSign,
                        from.Y + baseDir.Y * step + lane.Y * laneMag * laneSign);
                    if (!LogicalNodeOverlapsAny(candidate, layoutPts, halfW, halfH, gap))
                        return candidate;
                    continue;
                }

                var pt = new PointF(from.X + dir.X * useStep, from.Y + dir.Y * useStep);
                if (!LogicalNodeOverlapsAny(pt, layoutPts, halfW, halfH, gap))
                    return pt;
            }

            return new PointF(from.X + baseDir.X * step, from.Y + baseDir.Y * step);
        }

        static void ResolveBendGraphNodeOverlaps(BendGraphLayoutState layout)
        {
            const float gap = BendGraphNodeGapPx;
            const int maxIter = 24;

            for (int iter = 0; iter < maxIter; iter++)
            {
                bool moved = false;
                var keys = layout.Positions.Keys.OrderBy(k => k).ToList();
                for (int i = 0; i < keys.Count; i++)
                {
                    for (int j = i + 1; j < keys.Count; j++)
                    {
                        int ki = keys[i];
                        int kj = keys[j];
                        var ri = NodeBoxRect(layout.Positions[ki], layout.NodeBoxes[ki]);
                        var rj = NodeBoxRect(layout.Positions[kj], layout.NodeBoxes[kj]);
                        ri.Inflate(gap * 0.5f, gap * 0.5f);
                        rj.Inflate(gap * 0.5f, gap * 0.5f);
                        if (!ri.IntersectsWith(rj))
                            continue;

                        float overlapX = Math.Min(ri.Right, rj.Right) - Math.Max(ri.Left, rj.Left);
                        float overlapY = Math.Min(ri.Bottom, rj.Bottom) - Math.Max(ri.Top, rj.Top);
                        float cxI = (ri.Left + ri.Right) * 0.5f;
                        float cyI = (ri.Top + ri.Bottom) * 0.5f;
                        float cxJ = (rj.Left + rj.Right) * 0.5f;
                        float cyJ = (rj.Top + rj.Bottom) * 0.5f;

                        float pushX = 0;
                        float pushY = 0;
                        if (overlapX > 0 && overlapY > 0)
                        {
                            if (overlapX <= overlapY)
                                pushX = (overlapX + gap) * (cxJ >= cxI ? 1f : -1f);
                            else
                                pushY = (overlapY + gap) * (cyJ >= cyI ? 1f : -1f);
                        }

                        if (Math.Abs(pushX) < 1e-3f && Math.Abs(pushY) < 1e-3f)
                            pushY = overlapY + gap;

                        layout.Positions[kj] = new PointF(
                            layout.Positions[kj].X + pushX,
                            layout.Positions[kj].Y + pushY);
                        if (layout.CenterAnchors.TryGetValue(kj, out var anchor))
                        {
                            layout.CenterAnchors[kj] = new PointF(anchor.X + pushX, anchor.Y + pushY);
                        }

                        moved = true;
                    }
                }

                if (!moved)
                    break;
            }
        }

        static void FitBendGraphLayoutToCanvas(BendGraphLayoutState layout, int maxNodeH)
        {
            if (layout.Positions.Count == 0)
            {
                layout.CanvasW = 640;
                layout.CanvasH = 480;
                return;
            }

            float minX = float.MaxValue;
            float minY = float.MaxValue;
            float maxX = float.MinValue;
            float maxY = float.MinValue;
            foreach (var kv in layout.Positions)
            {
                var box = layout.NodeBoxes[kv.Key];
                minX = Math.Min(minX, kv.Value.X);
                minY = Math.Min(minY, kv.Value.Y);
                maxX = Math.Max(maxX, kv.Value.X + box.width);
                maxY = Math.Max(maxY, kv.Value.Y + box.height);
            }

            float shiftX = BendGraphVisualPaddingPx - minX;
            float shiftY = BendGraphVisualPaddingPx + BendGraphTitleBandPx - minY;
            if (Math.Abs(shiftX) > 0.01f || Math.Abs(shiftY) > 0.01f)
            {
                var newPos = new Dictionary<int, PointF>();
                var newAnchors = new Dictionary<int, PointF>();
                foreach (var kv in layout.Positions)
                {
                    newPos[kv.Key] = new PointF(kv.Value.X + shiftX, kv.Value.Y + shiftY);
                    if (layout.CenterAnchors.TryGetValue(kv.Key, out var a))
                        newAnchors[kv.Key] = new PointF(a.X + shiftX, a.Y + shiftY);
                }

                layout.Positions = newPos;
                layout.CenterAnchors = newAnchors;
                minX += shiftX;
                minY += shiftY;
                maxX += shiftX;
                maxY += shiftY;
            }

            layout.CanvasW = Math.Max(480, (int)Math.Ceiling(maxX + BendGraphVisualPaddingPx));
            layout.CanvasH = Math.Max(320, (int)Math.Ceiling(maxY + BendGraphVisualPaddingPx));
        }

        static int ResolveSelectByRayProbeNodeIndex(BendDimSelectByRayProbe probe, List<BendNode> nodes)
        {
            if (probe.NodeIndex >= 0 && probe.NodeIndex < nodes.Count)
                return probe.NodeIndex;

            foreach (var text in new[] { probe.Context, probe.RayTag })
            {
                if (string.IsNullOrEmpty(text))
                    continue;

                var m = Regex.Match(text, @"#(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int idx) && idx >= 0 && idx < nodes.Count)
                    return idx;

                for (int i = 0; i < nodes.Count; i++)
                {
                    var name = nodes[i].BendFeature?.Name;
                    if (!string.IsNullOrEmpty(name) && text.Contains(name))
                        return i;
                }
            }

            if (probe.Model == null || probe.Model.Length < 3)
                return -1;

            int best = -1;
            double bestDist = double.MaxValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                double d = MinDistanceFromPointToNodeOuterFirstFacesM(probe.Model, nodes[i], i);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }

            return bestDist <= 0.015 ? best : -1;
        }

        static double MinDistanceFromPointToNodeOuterFirstFacesM(double[] point, BendNode node, int nodeIndex)
        {
            double best = double.MaxValue;
            if (node.OuterFirstLevelFaces == null)
                return best;

            foreach (var face in node.OuterFirstLevelFaces)
            {
                if (face == null)
                    continue;
                if (TryGetFaceInteriorPoint(face, out var interior) && interior != null)
                {
                    best = Math.Min(best, Distance3D(point, interior));
                    continue;
                }

                foreach (Edge e in (object[])face.GetEdges())
                {
                    if (e == null || !TryGetEdgeMidpointModel(e, out var mid) || mid == null)
                        continue;
                    best = Math.Min(best, Distance3D(point, mid));
                }
            }

            return best;
        }

        static Dictionary<int, List<int>> BuildBendGraphAdjacency(List<BendEdge> graphEdges)
        {
            var adj = new Dictionary<int, List<int>>();
            void Add(int a, int b)
            {
                if (!adj.TryGetValue(a, out var list))
                    adj[a] = list = new List<int>();
                if (!list.Contains(b))
                    list.Add(b);
            }

            foreach (var e in graphEdges)
            {
                Add(e.NodeA, e.NodeB);
                Add(e.NodeB, e.NodeA);
            }

            return adj;
        }

        static PointF GetEdgeLayoutDirectionUnit(
            List<BendNode> nodes,
            BendEdge edge,
            PointF fromLayout,
            List<PointF> usedPts)
        {
            if (TryGetEdgePairLayoutDir2D(nodes, edge, out var dx, out var dy))
            {
                float len = (float)Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-4f)
                    return new PointF(dx / len, dy / len);
            }

            return new PointF(1f, 0f);
        }

        static bool TryGetEdgePairLayoutDir2D(BendNode nodeA, BendNode nodeB, Face? faceA, Face? faceB, out float dx, out float dy)
        {
            dx = dy = 0;
            if (faceA == null || faceB == null)
                return false;

            if (TryComputeFacePairParallelMeasure(faceA, faceB, nodeA.Axis, out var m) &&
                m.PairNormalView.Length >= 3)
            {
                double nx = m.PairNormalView[0];
                double ny = m.PairNormalView[1];
                double nz = m.PairNormalView[2];
                double inPlane = Math.Sqrt(nx * nx + ny * ny);
                if (inPlane > 0.15)
                {
                    dx = (float)nx;
                    dy = (float)-ny;
                    return true;
                }

                if (Math.Abs(nz) > 0.85 &&
                    TryGetBendMeasureDirectionInPlane(faceA, nodeA.Axis ?? Array.Empty<double>(), out var inDir) &&
                    inDir != null &&
                    TryTransformModelDirectionToViewSpace(
                        inDir, _bendDimModelToViewXform ?? Array.Empty<double>(), out var inView))
                {
                    dx = (float)inView[0];
                    dy = (float)-inView[1];
                    return Math.Abs(dx) + Math.Abs(dy) > 1e-4f;
                }
            }

            if (TryOrientPlaneNormalTowardFace(faceA, faceB, out var pairN) &&
                TryTransformModelDirectionToViewSpace(
                    pairN, _bendDimModelToViewXform ?? Array.Empty<double>(), out var nView))
            {
                dx = (float)nView[0];
                dy = (float)-nView[1];
                if (Math.Abs(dx) + Math.Abs(dy) > 1e-4f)
                    return true;
            }

            return false;
        }

        static bool TryGetEdgePairLayoutDir2D(List<BendNode> nodes, BendEdge edge, out float dx, out float dy)
        {
            dx = dy = 0;
            var nodeA = nodes[edge.NodeA];
            var nodeB = nodes[edge.NodeB];
            if (!TryFindInterNodeOuterFacePair(edge, nodeA, nodeB, out var faceA, out var faceB, out _))
                return false;
            return TryGetEdgePairLayoutDir2D(nodeA, nodeB, faceA, faceB, out dx, out dy);
        }

        static bool TryFindInterNodeOuterFacePair(
            BendEdge edge,
            BendNode nodeA,
            BendNode nodeB,
            out Face? faceA,
            out Face? faceB,
            out double distM)
        {
            faceA = faceB = null;
            distM = 0;
            foreach (var fa in nodeA.OuterFirstLevelFaces)
            {
                if (edge.ConnectedFirstFaceA != null && IsSameFace(fa, edge.ConnectedFirstFaceA))
                    continue;
                foreach (var fb in nodeB.OuterFirstLevelFaces)
                {
                    if (edge.ConnectedFirstFaceB != null && IsSameFace(fb, edge.ConnectedFirstFaceB))
                        continue;
                    if (!ArePlanesParallelWithinTolerance(fa, fb, ParallelPlaneToleranceDeg))
                        continue;
                    if (!AreInterNodeOuterFirstFacesOppositeArcRelativeSide(nodeA, fa, nodeB, fb))
                        continue;
                    faceA = fa;
                    faceB = fb;
                    distM = FaceToFaceDistanceInterNode(fa, fb, nodeA.Axis);
                    return distM > 1e-6;
                }
            }

            return false;
        }

        static PointF RectBorderPointToward(RectangleF rect, PointF toward)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float dx = toward.X - cx;
            float dy = toward.Y - cy;
            if (Math.Abs(dx) < 1e-4f && Math.Abs(dy) < 1e-4f)
                return new PointF(cx, cy);

            float hw = rect.Width * 0.5f;
            float hh = rect.Height * 0.5f;
            float scale = Math.Min(Math.Abs(hw / dx), Math.Abs(hh / dy));
            return new PointF(cx + dx * scale, cy + dy * scale);
        }

        static List<string> BuildBendGraphNodeLines(BendNode node, int index)
        {
            var lines = new List<string>
            {
                $"#{index} {node.BendFeature?.Name ?? "?"}"
            };

            if (!double.IsNaN(node.BendAngleDeg))
                lines.Add($"折弯角 {node.BendAngleDeg:F1}°");

            double rIn = TryGetCylinderRadiusMm(node.InnerCylinderFace);
            double rOut = TryGetCylinderRadiusMm(node.OuterCylinderFace);
            if (rIn > 0 || rOut > 0)
                lines.Add($"R内={rIn:F2} R外={rOut:F2} mm");

            if (node.OuterFirstLevelFaces.Count > 0)
            {
                lines.Add("外一级 mm²·法向");
                foreach (var label in node.OuterFirstLevelFaces
                             .Select(f => FormatFaceAreaWithNormalAxisLabel(node, f))
                             .Distinct()
                             .OrderByDescending(s => s))
                    lines.Add($"  · {label}");
            }

            var outerSec = GetOuterPlaneSecondaryFaces(node);
            if (outerSec.Count == 0)
            {
                lines.Add("外二级(平面): 无");
            }
            else
            {
                lines.Add($"外二级(平面) {outerSec.Count} 个");
                foreach (var label in outerSec
                             .Select(x => FormatFaceAreaWithNormalAxisLabel(node, x.face))
                             .Distinct()
                             .OrderByDescending(s => s))
                    lines.Add($"  · {label}");
            }
            return lines;
        }

        static Font CreateBendGraphFont(float size) =>
            new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Point);

        static float DrawBendGraphVisualPairBlock(
            Graphics g,
            RectangleF rect,
            float textTopY,
            List<BendFirstSecondaryVisualPair> pairs,
            string rightColHeader)
        {
            if (pairs == null || pairs.Count == 0)
                return textTopY;

            float leftX = rect.X + BendGraphVisualNodePadPx + 4;
            float rightX = rect.Right - BendGraphVisualNodePadPx - 4;
            float rowH = BendGraphVisualPairRowHeightPx;
            float headerY = textTopY + 4;

            using (var headerFont = CreateBendGraphFont(10f))
            using (var headerBrush = new SolidBrush(Color.FromArgb(74, 85, 104)))
            using (var firstBrush = new SolidBrush(Color.FromArgb(37, 99, 235)))
            using (var secBrush = new SolidBrush(Color.FromArgb(234, 88, 12)))
            using (var distBrush = new SolidBrush(Color.FromArgb(185, 28, 28)))
            using (var linePen = new Pen(Color.FromArgb(220, 38, 38), 1.5f))
            {
                g.DrawString("外一级 mm²·法向", headerFont, firstBrush, leftX, headerY);
                var distHeaderSize = g.MeasureString("面距", headerFont);
                g.DrawString("面距", headerFont, distBrush,
                    (leftX + rightX - distHeaderSize.Width) * 0.5f, headerY);
                g.DrawString(rightColHeader, headerFont, secBrush, rightX - 120, headerY);

                for (int i = 0; i < pairs.Count; i++)
                {
                    var p = pairs[i];
                    float cy = headerY + BendGraphVisualLineHeightPx + i * rowH + rowH * 0.5f;
                    var leftPt = new PointF(leftX + 48, cy);
                    var rightPt = new PointF(rightX - 48, cy);
                    g.DrawLine(linePen, leftPt, rightPt);

                    string firstLabel = FormatFirstSecondaryVisualFaceColumnLabel(
                        p.OuterFirstAreaMm2, p.FirstFaceNormalLabel);
                    string secLabel = FormatFirstSecondaryVisualFaceColumnLabel(
                        p.SecondaryAreaMm2, p.SecondaryNormalLabel);
                    string distLabel = FormatFirstSecondaryVisualDistLabel(p);
                    using (var rowFont = CreateBendGraphFont(10f))
                    {
                        g.DrawString(firstLabel, rowFont, firstBrush, leftX, cy - 10);
                        g.DrawString(secLabel, rowFont, secBrush, rightX - 200, cy - 10);
                        var distSize = g.MeasureString(distLabel, rowFont);
                        g.DrawString(distLabel, rowFont, distBrush,
                            (leftPt.X + rightPt.X - distSize.Width) * 0.5f, cy - distSize.Height - 2);
                    }
                }
            }

            return headerY + BendGraphVisualLineHeightPx + pairs.Count * rowH + 8;
        }

        static Bitmap RenderBendGraphBitmap(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            BendGraphLayoutState layout,
            ISldWorks? swApp = null,
            View? view = null)
        {
            float s = BendGraphPngSupersample;
            int bmpW = Math.Max(1, (int)Math.Ceiling(layout.CanvasW * s));
            int bmpH = Math.Max(1, (int)Math.Ceiling(layout.CanvasH * s));
            var bmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.ScaleTransform(s, s);
                g.Clear(Color.FromArgb(250, 252, 255));

                int axisZCount = layout.BendAxisAlongViewZ.Count;
                DrawBendGraphTitle(g, layout.CanvasW, nodes.Count, graphEdges.Count, axisZCount);

                var edgeLabels = new List<(string label, PointF position, float angleDeg)>();
                using (var edgePen = new Pen(Color.FromArgb(192, 86, 33), 2.5f))
                {
                    foreach (var edge in graphEdges)
                    {
                        var (points, label, labelPosition, labelAngleDeg) = BuildGraphEdgeVisual(
                            edge, nodes, layout, layout.InterNodeReservations);
                        if (points.Count < 2)
                            continue;

                        if (points.Count == 2)
                            g.DrawLine(edgePen, points[0], points[1]);
                        else
                            g.DrawLines(edgePen, points.ToArray());

                        DrawGraphEdgeArrowHead(g, edgePen.Color, points);

                        if (!string.IsNullOrEmpty(label))
                            edgeLabels.Add((label, labelPosition, labelAngleDeg));
                    }
                }

                using (var borderPen = new Pen(Color.FromArgb(43, 108, 176), 2f))
                using (var titleFont = CreateBendGraphFont(11f))
                using (var titleBrush = new SolidBrush(Color.FromArgb(26, 54, 93)))
                using (var subFont = CreateBendGraphFont(10f))
                using (var subBrush = new SolidBrush(Color.FromArgb(45, 55, 72)))
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!layout.Positions.TryGetValue(i, out var pos))
                            continue;

                        var box = layout.NodeBoxes[i];
                        var rect = new RectangleF(pos.X, pos.Y, box.width, box.height);
                        using (var fill = new SolidBrush(Color.FromArgb(232, 244, 252)))
                        {
                            g.FillRectangle(fill, rect);
                        }

                        using (var path = RoundedRect(rect, 8))
                        {
                            g.DrawPath(borderPen, path);
                        }

                        if (layout.BendAxisAlongViewZ.Contains(i))
                        {
                            var outer = RectangleF.Inflate(rect, 6f, 6f);
                            using (var axisPen = new Pen(Color.FromArgb(56, 161, 105), 3f) { DashStyle = DashStyle.Dash })
                            using (var outerPath = RoundedRect(outer, 10))
                            {
                                g.DrawPath(axisPen, outerPath);
                            }
                        }

                        if (layout.CenterAnchors.TryGetValue(i, out var anchor))
                        {
                            using (var anchorBrush = new SolidBrush(Color.FromArgb(43, 108, 176)))
                            {
                                g.FillEllipse(anchorBrush, anchor.X - 3f, anchor.Y - 3f, 6f, 6f);
                            }
                        }

                        float ty = rect.Y + BendGraphVisualNodePadPx;
                        for (int li = 0; li < box.lines.Count; li++)
                        {
                            var font = li == 0 ? titleFont : subFont;
                            var brush = li == 0 ? titleBrush : subBrush;
                            g.DrawString(box.lines[li], font, brush, rect.X + BendGraphVisualNodePadPx, ty);
                            ty += BendGraphVisualLineHeightPx;
                        }

                        if (box.pairs.Count > 0)
                            ty = DrawBendGraphVisualPairBlock(g, rect, ty, box.pairs, "二级 mm²");

                        if (box.rayLines.Count > 0)
                        {
                            using (var rayFont = CreateBendGraphFont(9f))
                            using (var rayBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
                            {
                                foreach (var rayLine in box.rayLines)
                                {
                                    g.DrawString(rayLine, rayFont, rayBrush, rect.X + BendGraphVisualNodePadPx, ty);
                                    ty += BendGraphVisualLineHeightPx;
                                }
                            }
                        }
                    }
                }

                using (var edgeFont = CreateBendGraphFont(8f))
                using (var edgeBrush = new SolidBrush(Color.FromArgb(120, 53, 15)))
                {
                    foreach (var (label, position, angleDeg) in edgeLabels)
                        DrawGraphEdgeLabel(g, label, position, angleDeg, edgeFont, edgeBrush);
                }
            }

            return bmp;
        }

        static void DrawGraphEdgeArrowHead(Graphics g, Color color, IReadOnlyList<PointF> points)
        {
            if (points.Count < 2)
                return;

            var tip = points[points.Count - 1];
            var prev = points[points.Count - 2];
            float dx = tip.X - prev.X;
            float dy = tip.Y - prev.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-3f)
                return;

            dx /= len;
            dy /= len;
            float size = 8f;
            var left = new PointF(tip.X - dx * size - dy * size * 0.45f, tip.Y - dy * size + dx * size * 0.45f);
            var right = new PointF(tip.X - dx * size + dy * size * 0.45f, tip.Y - dy * size - dx * size * 0.45f);
            using (var brush = new SolidBrush(color))
            {
                g.FillPolygon(brush, new[] { tip, left, right });
            }
        }

        static void DrawBendGraphTitle(Graphics g, int canvasW, int nodeCount, int edgeCount, int axisAlongViewZCount = 0)
        {
            using (var font = CreateBendGraphFont(11f))
            using (var brush = new SolidBrush(Color.FromArgb(26, 32, 44)))
            {
                string title =
                    $"benddim 折弯图  节点={nodeCount}  边={edgeCount}  轴→视图Z={axisAlongViewZCount}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                var size = g.MeasureString(title, font);
                g.DrawString(title, font, brush, (canvasW - size.Width) * 0.5f, 8f);
            }
        }

        static PointF CenterOfNodeBox(
            PointF topLeft,
            (int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs, List<string> rayLines) box) =>
            new PointF(topLeft.X + box.width * 0.5f, topLeft.Y + box.height * 0.5f);

        static RectangleF NodeBoxRect(
            PointF topLeft,
            (int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs, List<string> rayLines) box) =>
            new RectangleF(topLeft.X, topLeft.Y, box.width, box.height);

        const float BendGraphEdgeRouteClearancePx = 18f;

        static string FormatBendGraphEdgeLabel(
            BendEdge edge,
            List<BendNode> nodes,
            List<BendDimInterNodeFaceReservation>? interNodeReservations,
            Dictionary<string, List<BendDimSelectByRayProbe>>? selectByRayProbesByEdge = null)
        {
            string nameA = ShortBendFeatureLabel(nodes, edge.NodeA);
            string nameB = ShortBendFeatureLabel(nodes, edge.NodeB);
            string edgeCtx = FormatGraphEdgeContext(nodes, edge);
            string baseLabel;
            if (interNodeReservations != null)
            {
                var onEdge = interNodeReservations
                    .Where(r => r.EdgeCtx == edgeCtx)
                    .OrderBy(r => r.NodeIndex)
                    .ToList();
                if (onEdge.Count > 0)
                {
                    var dists = onEdge.Select(r => r.DistM * 1000).Distinct().OrderByDescending(d => d).ToList();
                    string distText = dists.Count == 1
                        ? $"{dists[0]:F1}mm"
                        : string.Join("/", dists.Select(d => $"{d:F1}mm"));
                    baseLabel = $"{nameA}→{nameB} · 节点间 {distText}";
                }
                else
                    baseLabel = FormatBendGraphEdgeLabelFallback(edge, nodes, nameA, nameB);
            }
            else
                baseLabel = FormatBendGraphEdgeLabelFallback(edge, nodes, nameA, nameB);

            if (selectByRayProbesByEdge != null &&
                selectByRayProbesByEdge.TryGetValue(edgeCtx, out var edgeRays) &&
                edgeRays.Count > 0)
            {
                baseLabel += FormatSelectByRayVisualSummary(edgeRays);
            }

            return baseLabel;
        }

        static string FormatBendGraphEdgeLabelFallback(
            BendEdge edge,
            List<BendNode> nodes,
            string nameA,
            string nameB)
        {
            var nodeA = nodes[edge.NodeA];
            var nodeB = nodes[edge.NodeB];
            if (TryFindInterNodeOuterFacePair(edge, nodeA, nodeB, out _, out _, out var distM) && distM > 1e-6)
                return $"{nameA}→{nameB} · {distM * 1000:F1}mm";

            double area = edge.ConnectedFirstFaceA?.GetArea() * 1000000 ?? 0;
            return area > 0
                ? $"{nameA}↔{nameB} · 共用 {area:F0} mm²"
                : $"{nameA}↔{nameB}";
        }

        static string ShortBendFeatureLabel(List<BendNode> nodes, int nodeIndex)
        {
            string? raw = nodes[nodeIndex].BendFeature?.Name;
            if (string.IsNullOrWhiteSpace(raw))
                return $"#{nodeIndex}";
            return raw.StartsWith("边线", StringComparison.Ordinal) && raw.Length > 2
                ? raw.Substring(2)
                : raw;
        }

        static bool SegmentIntersectsRect(PointF a, PointF b, RectangleF rect, float margin = 0f)
        {
            if (margin > 0f)
                rect.Inflate(margin, margin);

            if (rect.Contains(a) || rect.Contains(b))
                return true;

            var tl = new PointF(rect.Left, rect.Top);
            var tr = new PointF(rect.Right, rect.Top);
            var br = new PointF(rect.Right, rect.Bottom);
            var bl = new PointF(rect.Left, rect.Bottom);
            return SegmentsIntersect(a, b, tl, tr)
                || SegmentsIntersect(a, b, tr, br)
                || SegmentsIntersect(a, b, br, bl)
                || SegmentsIntersect(a, b, bl, tl);
        }

        static bool SegmentsIntersect(PointF p1, PointF p2, PointF p3, PointF p4)
        {
            float d1 = Cross(p3, p4, p1);
            float d2 = Cross(p3, p4, p2);
            float d3 = Cross(p1, p2, p3);
            float d4 = Cross(p1, p2, p4);
            if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
                ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
                return true;
            if (Math.Abs(d1) < 1e-6f && OnSegment(p3, p4, p1)) return true;
            if (Math.Abs(d2) < 1e-6f && OnSegment(p3, p4, p2)) return true;
            if (Math.Abs(d3) < 1e-6f && OnSegment(p1, p2, p3)) return true;
            if (Math.Abs(d4) < 1e-6f && OnSegment(p1, p2, p4)) return true;
            return false;
        }

        static float Cross(PointF a, PointF b, PointF c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        static bool OnSegment(PointF a, PointF b, PointF c) =>
            Math.Min(a.X, b.X) - 1e-6f <= c.X && c.X <= Math.Max(a.X, b.X) + 1e-6f &&
            Math.Min(a.Y, b.Y) - 1e-6f <= c.Y && c.Y <= Math.Max(a.Y, b.Y) + 1e-6f;

        static bool PolylineIntersectsAnyRect(
            IReadOnlyList<PointF> points,
            IEnumerable<RectangleF> obstacles,
            float margin)
        {
            for (int i = 0; i + 1 < points.Count; i++)
            {
                foreach (var rect in obstacles)
                {
                    if (SegmentIntersectsRect(points[i], points[i + 1], rect, margin))
                        return true;
                }
            }

            return false;
        }

        static float PolylineLength(IReadOnlyList<PointF> points)
        {
            float len = 0f;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                float dx = points[i + 1].X - points[i].X;
                float dy = points[i + 1].Y - points[i].Y;
                len += (float)Math.Sqrt(dx * dx + dy * dy);
            }

            return len;
        }

        static List<PointF> BuildDetourPolyline(PointF start, PointF end, float routeY) =>
            new List<PointF> { start, new PointF(start.X, routeY), new PointF(end.X, routeY), end };

        static List<PointF> BuildGraphEdgeRoutePoints(
            PointF start,
            PointF end,
            List<RectangleF> obstacles)
        {
            var blocking = obstacles
                .Where(o => SegmentIntersectsRect(start, end, o, BendGraphEdgeRouteClearancePx * 0.5f))
                .ToList();
            if (blocking.Count == 0)
                return new List<PointF> { start, end };

            float minTop = blocking.Min(r => r.Top);
            float maxBottom = blocking.Max(r => r.Bottom);
            float aboveY = minTop - BendGraphEdgeRouteClearancePx;
            float belowY = maxBottom + BendGraphEdgeRouteClearancePx;

            var aboveRoute = BuildDetourPolyline(start, end, aboveY);
            var belowRoute = BuildDetourPolyline(start, end, belowY);

            bool aboveOk = !PolylineIntersectsAnyRect(aboveRoute, blocking, 2f);
            bool belowOk = !PolylineIntersectsAnyRect(belowRoute, blocking, 2f);

            if (aboveOk && belowOk)
            {
                return PolylineLength(aboveRoute) <= PolylineLength(belowRoute)
                    ? aboveRoute
                    : belowRoute;
            }

            if (aboveOk)
                return aboveRoute;
            if (belowOk)
                return belowRoute;

            // 仍冲突时加大偏移再试一次
            aboveRoute = BuildDetourPolyline(start, end, minTop - BendGraphEdgeRouteClearancePx * 2f);
            belowRoute = BuildDetourPolyline(start, end, maxBottom + BendGraphEdgeRouteClearancePx * 2f);
            if (!PolylineIntersectsAnyRect(aboveRoute, blocking, 2f))
                return aboveRoute;
            if (!PolylineIntersectsAnyRect(belowRoute, blocking, 2f))
                return belowRoute;

            return new List<PointF> { start, end };
        }

        static (PointF a, PointF b) GetGraphEdgeLabelSegment(IReadOnlyList<PointF> points)
        {
            if (points.Count >= 4)
                return (points[1], points[2]);

            if (points.Count >= 2)
                return (points[0], points[points.Count - 1]);

            return (PointF.Empty, PointF.Empty);
        }

        static (PointF position, float angleDeg) GetGraphEdgeLabelLayout(IReadOnlyList<PointF> points)
        {
            var (a, b) = GetGraphEdgeLabelSegment(points);
            if (a == PointF.Empty && b == PointF.Empty)
                return (PointF.Empty, 0f);

            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-3f)
                return (new PointF((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f), 0f);

            float nx = dx / len;
            float ny = dy / len;
            float px = -ny;
            float py = nx;
            const float offset = 12f;
            float cx = (a.X + b.X) * 0.5f + px * offset;
            float cy = (a.Y + b.Y) * 0.5f + py * offset;

            float angleDeg = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI) + 90f;
            if (angleDeg > 90f)
                angleDeg -= 180f;
            else if (angleDeg <= -90f)
                angleDeg += 180f;

            return (new PointF(cx, cy), angleDeg);
        }

        static void DrawGraphEdgeLabel(Graphics g, string label, PointF position, float angleDeg, Font font, Brush brush)
        {
            if (string.IsNullOrEmpty(label))
                return;

            var labelSize = g.MeasureString(label, font);
            var state = g.Save();
            g.TranslateTransform(position.X, position.Y);
            g.RotateTransform(angleDeg);
            g.DrawString(label, font, brush, -labelSize.Width * 0.5f, -labelSize.Height * 0.5f);
            g.Restore(state);
        }

        static (List<PointF> points, string label, PointF labelPosition, float labelAngleDeg) BuildGraphEdgeVisual(
            BendEdge edge,
            List<BendNode> nodes,
            BendGraphLayoutState layout,
            List<BendDimInterNodeFaceReservation>? interNodeReservations)
        {
            if (!layout.Positions.TryGetValue(edge.NodeA, out var pa) ||
                !layout.Positions.TryGetValue(edge.NodeB, out var pb) ||
                !layout.CenterAnchors.TryGetValue(edge.NodeA, out var ca) ||
                !layout.CenterAnchors.TryGetValue(edge.NodeB, out var cb))
                return (new List<PointF>(), string.Empty, PointF.Empty, 0f);

            var rectA = NodeBoxRect(pa, layout.NodeBoxes[edge.NodeA]);
            var rectB = NodeBoxRect(pb, layout.NodeBoxes[edge.NodeB]);
            var start = RectBorderPointToward(rectA, cb);
            var end = RectBorderPointToward(rectB, ca);

            var obstacles = new List<RectangleF>();
            for (int i = 0; i < layout.NodeBoxes.Count; i++)
            {
                if (i == edge.NodeA || i == edge.NodeB)
                    continue;
                if (!layout.Positions.TryGetValue(i, out var pos))
                    continue;
                obstacles.Add(NodeBoxRect(pos, layout.NodeBoxes[i]));
            }

            var points = BuildGraphEdgeRoutePoints(start, end, obstacles);
            var (labelPosition, labelAngleDeg) = GetGraphEdgeLabelLayout(points);
            return (points, FormatBendGraphEdgeLabel(edge, nodes, interNodeReservations, layout.SelectByRayProbesByEdge),
                labelPosition, labelAngleDeg);
        }

        static float AppendBendGraphVisualPairBlockSvg(
            StringBuilder sb,
            float posX,
            float boxWidth,
            float pairTop,
            List<BendFirstSecondaryVisualPair> pairs,
            string rightColHeader)
        {
            if (pairs == null || pairs.Count == 0)
                return pairTop;

            float leftX = posX + BendGraphVisualNodePadPx + 4;
            float rightX = posX + boxWidth - BendGraphVisualNodePadPx - 4;
            float headerY = pairTop + 14;
            float headerMidX = (leftX + rightX) * 0.5f;
            sb.AppendLine(
                $"<text x=\"{leftX:F1}\" y=\"{headerY:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#2563eb\">外一级 mm²·法向</text>");
            sb.AppendLine(
                $"<text x=\"{headerMidX:F1}\" y=\"{headerY:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#b91c1c\">面距</text>");
            sb.AppendLine(
                $"<text x=\"{rightX - 120:F1}\" y=\"{headerY:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#ea580c\">{EscapeSvgText(rightColHeader)}</text>");

            for (int pi = 0; pi < pairs.Count; pi++)
            {
                var p = pairs[pi];
                float cy = pairTop + BendGraphVisualLineHeightPx + pi * BendGraphVisualPairRowHeightPx +
                           BendGraphVisualPairRowHeightPx * 0.5f;
                float lx = leftX + 48;
                float rx = rightX - 48;
                sb.AppendLine(
                    $"<line x1=\"{lx:F1}\" y1=\"{cy:F1}\" x2=\"{rx:F1}\" y2=\"{cy:F1}\" stroke=\"#dc2626\" stroke-width=\"1.5\"/>");
                sb.AppendLine(
                    $"<text x=\"{leftX:F1}\" y=\"{cy - 2:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#2563eb\">{EscapeSvgText(FormatFirstSecondaryVisualFaceColumnLabel(p.OuterFirstAreaMm2, p.FirstFaceNormalLabel))}</text>");
                sb.AppendLine(
                    $"<text x=\"{rx:F1}\" y=\"{cy - 2:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#ea580c\">{EscapeSvgText(FormatFirstSecondaryVisualFaceColumnLabel(p.SecondaryAreaMm2, p.SecondaryNormalLabel))}</text>");
                float mx = (lx + rx) * 0.5f;
                sb.AppendLine(
                    $"<text x=\"{mx:F1}\" y=\"{cy - 10:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" fill=\"#b91c1c\">{EscapeSvgText(FormatFirstSecondaryVisualDistLabel(p))}</text>");
            }

            return pairTop + BendGraphVisualLineHeightPx + pairs.Count * BendGraphVisualPairRowHeightPx + 8;
        }

        static string BuildBendGraphSvg(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            BendGraphLayoutState layout,
            ISldWorks? swApp = null,
            View? view = null)
        {
            int canvasW = layout.CanvasW;
            int canvasH = layout.CanvasH;
            var nodeBoxes = layout.NodeBoxes;
            var positions = layout.Positions;
            var sb = new StringBuilder();
            sb.AppendLine(
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW}\" height=\"{canvasH}\" viewBox=\"0 0 {canvasW} {canvasH}\">");
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fafcff\"/>");
            sb.AppendLine(
                "<defs><marker id=\"arrow\" markerWidth=\"8\" markerHeight=\"8\" refX=\"6\" refY=\"3\" orient=\"auto\"><path d=\"M0,0 L6,3 L0,6 Z\" fill=\"#c05621\"/></marker></defs>");
            sb.AppendLine(
                $"<text x=\"{canvasW / 2}\" y=\"30\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"18\" fill=\"#1a202c\">benddim 折弯图 · 节点={nodes.Count} · 边={graphEdges.Count} · 轴→视图Z={layout.BendAxisAlongViewZ.Count}</text>");

            var edgeLabelEntries = new List<(string label, PointF position, float angleDeg)>();
            foreach (var edge in graphEdges)
            {
                var (points, label, labelPosition, labelAngleDeg) = BuildGraphEdgeVisual(
                    edge, nodes, layout, layout.InterNodeReservations);
                if (points.Count < 2)
                    continue;

                if (points.Count == 2)
                {
                    sb.AppendLine(
                        $"<line x1=\"{points[0].X:F1}\" y1=\"{points[0].Y:F1}\" x2=\"{points[1].X:F1}\" y2=\"{points[1].Y:F1}\" stroke=\"#c05621\" stroke-width=\"2\" fill=\"none\" marker-end=\"url(#arrow)\"/>");
                }
                else
                {
                    string poly = string.Join(" ",
                        points.Select(p => $"{p.X:F1},{p.Y:F1}"));
                    sb.AppendLine(
                        $"<polyline points=\"{poly}\" stroke=\"#c05621\" stroke-width=\"2\" fill=\"none\" marker-end=\"url(#arrow)\"/>");
                }

                if (!string.IsNullOrEmpty(label))
                    edgeLabelEntries.Add((label, labelPosition, labelAngleDeg));
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (!positions.TryGetValue(i, out var pos))
                    continue;

                var box = nodeBoxes[i];
                sb.AppendLine(
                    $"<rect x=\"{pos.X:F1}\" y=\"{pos.Y:F1}\" width=\"{box.width}\" height=\"{box.height}\" rx=\"8\" fill=\"#e8f4fc\" stroke=\"#2b6cb0\" stroke-width=\"2\"/>");

                if (layout.BendAxisAlongViewZ.Contains(i))
                {
                    float pad = 6f;
                    sb.AppendLine(
                        $"<rect x=\"{pos.X - pad:F1}\" y=\"{pos.Y - pad:F1}\" width=\"{box.width + pad * 2:F1}\" height=\"{box.height + pad * 2:F1}\" rx=\"10\" fill=\"none\" stroke=\"#38a169\" stroke-width=\"3\" stroke-dasharray=\"8,4\"/>");
                }

                if (layout.CenterAnchors.TryGetValue(i, out var anchor))
                {
                    sb.AppendLine(
                        $"<circle cx=\"{anchor.X:F1}\" cy=\"{anchor.Y:F1}\" r=\"3\" fill=\"#2b6cb0\"/>");
                }

                float ty = pos.Y + BendGraphVisualNodePadPx + 14;
                for (int li = 0; li < box.lines.Count; li++)
                {
                    string weight = li == 0 ? "600" : "400";
                    string color = li == 0 ? "#1a365d" : "#2d3748";
                    sb.AppendLine(
                        $"<text x=\"{pos.X + BendGraphVisualNodePadPx:F1}\" y=\"{ty:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" font-weight=\"{weight}\" fill=\"{color}\">{EscapeSvgText(box.lines[li])}</text>");
                    ty += BendGraphVisualLineHeightPx;
                }

                if (box.pairs.Count > 0)
                    ty = AppendBendGraphVisualPairBlockSvg(sb, pos.X, box.width, ty + 4, box.pairs, "二级 mm²");

                foreach (var rayLine in box.rayLines)
                {
                    sb.AppendLine(
                        $"<text x=\"{pos.X + BendGraphVisualNodePadPx:F1}\" y=\"{ty:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"11\" fill=\"#64748b\">{EscapeSvgText(rayLine)}</text>");
                    ty += BendGraphVisualLineHeightPx;
                }
            }

            foreach (var (label, position, angleDeg) in edgeLabelEntries)
            {
                sb.AppendLine(
                    $"<text x=\"{position.X:F1}\" y=\"{position.Y:F1}\" transform=\"rotate({angleDeg:F1},{position.X:F1},{position.Y:F1})\" text-anchor=\"middle\" dominant-baseline=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"11\" fill=\"#78350f\">{EscapeSvgText(label)}</text>");
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static string EscapeSvgText(string text) =>
            text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }
}
