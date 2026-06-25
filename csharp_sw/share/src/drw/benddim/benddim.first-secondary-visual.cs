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
        const int BendFsVisualPaddingPx = 32;
        const int BendFsVisualMinCanvasW = 1200;
        const int BendFsVisualMinCanvasH = 900;

        sealed class BendFirstSecondaryVisualPair
        {
            public int NodeIndex;
            public string NodeLabel = "";
            public double OuterFirstAreaMm2;
            public double SecondaryAreaMm2;
            public double ExpectedDistMm;
            public bool Parallel;
            public double SheetAx = double.NaN;
            public double SheetAy = double.NaN;
            public double SheetBx = double.NaN;
            public double SheetBy = double.NaN;
        }

        sealed class BendFsLineSeg2D
        {
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
        }

        static void SaveBendDimArtifactVisualizations(
            ISldWorks? swApp,
            View? view,
            List<BendNode> nodes,
            List<BendEdge> graphEdges)
        {
            if (nodes == null || nodes.Count == 0)
                return;

            var pairs = CollectFirstSecondaryVisualPairs(nodes, graphEdges, swApp, view);
            try
            {
                SaveBendGraphVisualization(nodes, graphEdges, pairs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"保存折弯图可视化失败: {ex.Message}");
            }

            if (swApp == null || view == null)
                return;

            try
            {
                SaveBendFirstSecondarySheetVisualization(swApp, view, pairs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"保存一级—二级标注可视化失败: {ex.Message}");
            }
        }

        static List<BendFirstSecondaryVisualPair> CollectFirstSecondaryVisualPairs(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            ISldWorks? swApp = null,
            View? view = null)
        {
            var pairs = new List<BendFirstSecondaryVisualPair>();
            var emptyReasons = new Dictionary<string, int>();
            var emptyDimensioned = new HashSet<string>();

            for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                var axis = node.Axis;
                if (axis == null)
                    continue;

                string nodeLabel = FormatBendNodeContext(node, nodeIndex);
                var secondaryFaces = GetSecondaryFacesForNodeDimension(node, nodeIndex, graphEdges, nodes);

                if (!BendNodeIsAbout90Degrees(node))
                {
                    CollectNon90FirstSecondaryVisualPairs(
                        node, nodeIndex, nodeLabel, secondaryFaces, pairs, swApp, view);
                    continue;
                }

                var outerFirstFaces = GetNodeInternalOuterFirstHostFaces(node, nodeIndex, node.FirstLevelFaces);
                foreach (var firstFace in outerFirstFaces)
                {
                    var candidates =
                        new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
                    int diagScanned = 0;
                    int diagTooClose = 0;
                    int diagTooFar = 0;
                    int diagNotParallel = 0;
                    int diagSameSide = 0;
                    int diagInnerArcSubstitute = 0;
                    double? diagNearestParallelDistMm = null;

                    CollectCrossArcSecondaryCandidatesOnNode(
                        node, firstFace, axis, secondaryFaces, nodeLabel, emptyDimensioned, emptyReasons,
                        ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel, ref diagSameSide,
                        ref diagInnerArcSubstitute, ref diagNearestParallelDistMm, ref candidates,
                        requireOppositeArcSource: true);

                    if (candidates.Count == 0)
                    {
                        if (TrySelectFarthestPropagatedOppositeArcSecondary(
                                node, firstFace, secondaryFaces, out var farthestSec))
                        {
                            TryAddFirstSecondaryVisualPair(
                                pairs, nodeIndex, nodeLabel, firstFace, farthestSec.face, axis, swApp, view);
                        }

                        continue;
                    }

                    candidates = FilterNodeInternalFirstSecondaryCandidates(
                        node, firstFace, secondaryFaces, candidates);
                    if (candidates.Count == 0)
                    {
                        if (TrySelectFarthestPropagatedOppositeArcSecondary(
                                node, firstFace, secondaryFaces, out var farthestSec))
                        {
                            TryAddFirstSecondaryVisualPair(
                                pairs, nodeIndex, nodeLabel, firstFace, farthestSec.face, axis, swApp, view);
                        }

                        continue;
                    }

                    candidates = FilterCrossArcSecondariesByStepBand(firstFace, candidates);
                    candidates = KeepOnlyFarthestCrossArcSecondaryCandidate(node, firstFace, axis, candidates);
                    SortCrossArcTertiaryCandidates(node, firstFace, secondaryFaces, candidates);

                    foreach (var cand in candidates)
                    {
                        if (IsFacePairUsedInInterNodeMeasure(firstFace, cand.secFace))
                            continue;
                        TryAddFirstSecondaryVisualPair(
                            pairs, nodeIndex, nodeLabel, firstFace, cand.secFace, axis, swApp, view, cand.dist);
                    }
                }
            }

            return pairs;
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
            if (node.InnerCylinderFace == null || node.Axis == null)
                return;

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

            var orderedSecondary = secondaryFaces.ToList();
            orderedSecondary.Sort((a, b) =>
                CompareSecondaryFaceForInnerArcPoint(a, b, orderedSecondary));

            if (!TryResolveInnerArcTerminalSecondaryFace(orderedSecondary, out var terminalSecondary) ||
                terminalSecondary == null)
                return;

            TryAddFirstSecondaryVisualPair(
                pairs, nodeIndex, nodeLabel, innerFirst ?? node.InnerCylinderFace, terminalSecondary, node.Axis,
                swApp, view);
        }

        static void TryAddFirstSecondaryVisualPair(
            List<BendFirstSecondaryVisualPair> pairs,
            int nodeIndex,
            string nodeLabel,
            Face outerFirst,
            Face secFace,
            double[] axis,
            ISldWorks? swApp,
            View? view,
            double brepDistM = 0)
        {
            if (outerFirst == null || secFace == null)
                return;

            double brep = brepDistM > 1e-6
                ? brepDistM
                : FaceToFaceDistance(outerFirst, secFace, axis, innerFirstToSecond: true);
            double expectedDistM = GetNodeInternalAnnotationDistM(outerFirst, secFace, brep, axis);
            if (expectedDistM <= 1e-6)
                return;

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
                OuterFirstAreaMm2 = oArea,
                SecondaryAreaMm2 = sArea,
                ExpectedDistMm = expectedDistM * 1000.0,
                Parallel = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg)
            };

            if (swApp != null && view != null)
            {
                TryResolveVisualPairSheetAnchors(
                    swApp, view, outerFirst, secFace, expectedDistM, axis,
                    out pair.SheetAx, out pair.SheetAy, out pair.SheetBx, out pair.SheetBy);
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

        static void SaveBendFirstSecondarySheetVisualization(
            ISldWorks swApp,
            View view,
            List<BendFirstSecondaryVisualPair> pairs)
        {
            var visibleLines = CollectBendFsVisibleStraightSegmentsSheet2D(swApp, view);
            BuildBendFsSheetFitLayout(visibleLines, pairs, out var minX, out var minY, out var maxX, out var maxY,
                out int canvasW, out int canvasH);

            var dir = GetBendDimSourceDirectory();
            Directory.CreateDirectory(dir);
            var pngPath = Path.Combine(dir, "benddim_first_secondary_debug.png");
            var svgPath = Path.Combine(dir, "benddim_first_secondary_debug.svg");

            using (var bmp = RenderBendFsSheetBitmap(
                       visibleLines, pairs, minX, minY, maxX, maxY, canvasW, canvasH))
            {
                bmp.Save(pngPath, ImageFormat.Png);
            }

            var svg = BuildBendFsSheetSvg(visibleLines, pairs, minX, minY, maxX, maxY, canvasW, canvasH);
            File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            int withAnchors = pairs.Count(p =>
                !double.IsNaN(p.SheetAx) && !double.IsNaN(p.SheetAy) &&
                !double.IsNaN(p.SheetBx) && !double.IsNaN(p.SheetBy));
            Console.WriteLine(
                $"一级—二级预期标注可视化已保存: {pngPath}（{pairs.Count} 组配对，{withAnchors} 组已解析图纸锚点）");
            Console.WriteLine($"一级—二级预期标注 SVG: {svgPath}");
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

        static void BuildBendFsSheetFitLayout(
            List<BendFsLineSeg2D> visibleLines,
            List<BendFirstSecondaryVisualPair> pairs,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY,
            out int canvasW,
            out int canvasH)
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
            float px = BendFsVisualPaddingPx + (float)((x - minX) / spanX * drawW);
            float py = BendFsVisualPaddingPx + (float)((maxY - y) / spanY * drawH);
            return new PointF(px, py);
        }

        static Bitmap RenderBendFsSheetBitmap(
            List<BendFsLineSeg2D> visibleLines,
            List<BendFirstSecondaryVisualPair> pairs,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            var bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(250, 252, 255));

                using (var visiblePen = new Pen(Color.FromArgb(148, 163, 184), 1f))
                using (var dimPen = new Pen(Color.FromArgb(220, 38, 38), 2f))
                using (var firstBrush = new SolidBrush(Color.FromArgb(37, 99, 235)))
                using (var secBrush = new SolidBrush(Color.FromArgb(234, 88, 12)))
                using (var labelFont = CreateBendGraphFont(8f))
                using (var titleFont = CreateBendGraphFont(11f))
                using (var titleBrush = new SolidBrush(Color.FromArgb(26, 32, 44)))
                {
                    string title =
                        $"benddim 一级—二级预期标注  配对={pairs.Count}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                    var titleSize = g.MeasureString(title, titleFont);
                    g.DrawString(title, titleFont, titleBrush, (canvasW - titleSize.Width) * 0.5f, 8f);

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
                        g.FillEllipse(firstBrush, a.X - 4, a.Y - 4, 8, 8);
                        g.FillEllipse(secBrush, b.X - 4, b.Y - 4, 8, 8);

                        string label = $"{p.ExpectedDistMm:F1} mm";
                        var labelSize = g.MeasureString(label, labelFont);
                        var mid = new PointF((a.X + b.X) * 0.5f, (a.Y + b.Y) * 0.5f - labelSize.Height);
                        using (var bg = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                        {
                            g.FillRectangle(bg, mid.X - 2, mid.Y - 2, labelSize.Width + 4, labelSize.Height + 4);
                        }

                        g.DrawString(label, labelFont, dimPen.Brush, mid.X, mid.Y);

                        string tip =
                            $"{p.NodeLabel} · 外一级{p.OuterFirstAreaMm2:F0}→二级{p.SecondaryAreaMm2:F0}";
                        g.DrawString(tip, labelFont, titleBrush, a.X + 6, a.Y - 14);
                    }
                }
            }

            return bmp;
        }

        static string BuildBendFsSheetSvg(
            List<BendFsLineSeg2D> visibleLines,
            List<BendFirstSecondaryVisualPair> pairs,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            var sb = new StringBuilder();
            sb.AppendLine(
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW}\" height=\"{canvasH}\" viewBox=\"0 0 {canvasW} {canvasH}\">");
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fafcff\"/>");
            sb.AppendLine(
                $"<text x=\"{canvasW / 2}\" y=\"24\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" fill=\"#1a202c\">benddim 一级—二级预期标注 · 配对={pairs.Count}</text>");

            foreach (var line in visibleLines)
            {
                var a = BendFsDataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = BendFsDataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(
                    $"<line x1=\"{a.X:F1}\" y1=\"{a.Y:F1}\" x2=\"{b.X:F1}\" y2=\"{b.Y:F1}\" stroke=\"#94a3b8\" stroke-width=\"1\"/>");
            }

            foreach (var p in pairs)
            {
                if (double.IsNaN(p.SheetAx))
                    continue;

                var a = BendFsDataToCanvas(p.SheetAx, p.SheetAy, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = BendFsDataToCanvas(p.SheetBx, p.SheetBy, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(
                    $"<line x1=\"{a.X:F1}\" y1=\"{a.Y:F1}\" x2=\"{b.X:F1}\" y2=\"{b.Y:F1}\" stroke=\"#dc2626\" stroke-width=\"2\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{a.X:F1}\" cy=\"{a.Y:F1}\" r=\"4\" fill=\"#2563eb\"/>");
                sb.AppendLine(
                    $"<circle cx=\"{b.X:F1}\" cy=\"{b.Y:F1}\" r=\"4\" fill=\"#ea580c\"/>");

                float mx = (a.X + b.X) * 0.5f;
                float my = (a.Y + b.Y) * 0.5f - 6;
                string label = $"{p.ExpectedDistMm:F1} mm";
                sb.AppendLine(
                    $"<text x=\"{mx:F1}\" y=\"{my:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"11\" fill=\"#dc2626\">{EscapeSvgText(label)}</text>");
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }
    }
}
