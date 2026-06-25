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

namespace tools
{
    public partial class benddim
    {
        const int BendGraphVisualPaddingPx = 36;
        const int BendGraphVisualNodeWidthPx = 300;
        const int BendGraphVisualLineHeightPx = 18;
        const int BendGraphVisualNodePadPx = 12;
        const int BendGraphVisualPairRowHeightPx = 22;

        static void SaveBendGraphVisualization(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs = null)
        {
            if (nodes == null || nodes.Count == 0)
                return;

            try
            {
                var dir = GetBendDimSourceDirectory();
                Directory.CreateDirectory(dir);
                var svgPath = Path.Combine(dir, "bend_graph.svg");
                var pngPath = Path.Combine(dir, "bend_graph.png");

                BuildBendGraphLayout(
                    nodes, graphEdges, firstSecondaryPairs,
                    out var nodeBoxes, out var positions, out int canvasW, out int canvasH);

                var svg = BuildBendGraphSvg(
                    nodes, graphEdges, nodeBoxes, positions, firstSecondaryPairs, canvasW, canvasH);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                using (var bmp = RenderBendGraphBitmap(
                           nodes, graphEdges, nodeBoxes, positions, firstSecondaryPairs, canvasW, canvasH))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                int pairCount = firstSecondaryPairs?.Count ?? 0;
                Console.WriteLine(
                    pairCount > 0
                        ? $"折弯图可视化已保存: {pngPath}（含 {pairCount} 组一级—二级预期标注连线）"
                        : $"折弯图可视化已保存: {pngPath}");
                Console.WriteLine($"折弯图 SVG: {svgPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"保存折弯图可视化失败: {ex.Message}");
            }
        }

        static void BuildBendGraphLayout(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs,
            out List<(int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs)> nodeBoxes,
            out Dictionary<int, PointF> positions,
            out int canvasW,
            out int canvasH)
        {
            nodeBoxes = new List<(int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs)>();
            positions = new Dictionary<int, PointF>();

            int maxNodeH = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                var lines = BuildBendGraphNodeLines(nodes[i], i);
                var nodePairs = firstSecondaryPairs?
                    .Where(p => p.NodeIndex == i)
                    .OrderBy(p => p.OuterFirstAreaMm2)
                    .ThenByDescending(p => p.ExpectedDistMm)
                    .ToList() ?? new List<BendFirstSecondaryVisualPair>();

                if (nodePairs.Count > 0)
                    lines.Add($"一级—二级预期 {nodePairs.Count} 组");

                int pairBlockH = nodePairs.Count > 0
                    ? BendGraphVisualLineHeightPx + nodePairs.Count * BendGraphVisualPairRowHeightPx + 8
                    : 0;
                int h = BendGraphVisualNodePadPx * 2 + lines.Count * BendGraphVisualLineHeightPx + pairBlockH;
                maxNodeH = Math.Max(maxNodeH, h);
                nodeBoxes.Add((i, BendGraphVisualNodeWidthPx, h, lines, nodePairs));
            }

            int n = nodes.Count;
            int cols = n <= 3 ? n : (int)Math.Ceiling(Math.Sqrt(n));
            int rows = (int)Math.Ceiling(n / (double)cols);
            int cellW = BendGraphVisualNodeWidthPx + 80;
            int cellH = maxNodeH + 80;

            canvasW = Math.Max(480, BendGraphVisualPaddingPx * 2 + cols * cellW);
            canvasH = Math.Max(320, BendGraphVisualPaddingPx * 2 + rows * cellH + 40);

            for (int i = 0; i < n; i++)
            {
                int col = i % cols;
                int row = i / cols;
                float x = BendGraphVisualPaddingPx + col * cellW + (cellW - BendGraphVisualNodeWidthPx) * 0.5f;
                float y = BendGraphVisualPaddingPx + row * cellH + (cellH - nodeBoxes[i].height) * 0.5f;
                positions[i] = new PointF(x, y);
            }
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
                var areas = node.OuterFirstLevelFaces
                    .Select(f => f.GetArea() * 1000000)
                    .Distinct()
                    .OrderByDescending(a => a)
                    .Select(a => a.ToString("F2", CultureInfo.InvariantCulture));
                lines.Add("外一级 mm²: " + string.Join(", ", areas));
            }

            var outerSec = GetOuterPlaneSecondaryFaces(node);
            if (outerSec.Count == 0)
            {
                lines.Add("外二级(平面): 无");
            }
            else
            {
                var secAreas = outerSec
                    .Select(x => x.face.GetArea() * 1000000)
                    .Distinct()
                    .OrderByDescending(a => a)
                    .Select(a => a.ToString("F2", CultureInfo.InvariantCulture));
                lines.Add($"外二级(平面) {outerSec.Count} 个: " + string.Join(", ", secAreas) + " mm²");
            }
            return lines;
        }

        static Font CreateBendGraphFont(float size) =>
            new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Point);

        static void DrawBendGraphFirstSecondaryPairs(
            Graphics g,
            RectangleF rect,
            List<BendFirstSecondaryVisualPair> pairs,
            float textTopY)
        {
            if (pairs == null || pairs.Count == 0)
                return;

            float leftX = rect.X + BendGraphVisualNodePadPx + 4;
            float rightX = rect.Right - BendGraphVisualNodePadPx - 4;
            float rowH = BendGraphVisualPairRowHeightPx;
            float headerY = textTopY + 4;

            using (var headerFont = CreateBendGraphFont(8f))
            using (var headerBrush = new SolidBrush(Color.FromArgb(74, 85, 104)))
            using (var firstBrush = new SolidBrush(Color.FromArgb(37, 99, 235)))
            using (var secBrush = new SolidBrush(Color.FromArgb(234, 88, 12)))
            using (var distBrush = new SolidBrush(Color.FromArgb(185, 28, 28)))
            using (var linePen = new Pen(Color.FromArgb(220, 38, 38), 1.5f))
            {
                g.DrawString("外一级 mm²", headerFont, firstBrush, leftX, headerY);
                g.DrawString("二级 mm²", headerFont, secBrush, rightX - 52, headerY);

                for (int i = 0; i < pairs.Count; i++)
                {
                    var p = pairs[i];
                    float cy = headerY + BendGraphVisualLineHeightPx + i * rowH + rowH * 0.5f;
                    var leftPt = new PointF(leftX + 36, cy);
                    var rightPt = new PointF(rightX - 36, cy);
                    g.DrawLine(linePen, leftPt, rightPt);

                    string firstLabel = $"{p.OuterFirstAreaMm2:F0}";
                    string secLabel = $"{p.SecondaryAreaMm2:F0}";
                    string distLabel = $"{p.ExpectedDistMm:F1}mm";
                    using (var rowFont = CreateBendGraphFont(8f))
                    {
                        g.DrawString(firstLabel, rowFont, firstBrush, leftX, cy - 6);
                        g.DrawString(secLabel, rowFont, secBrush, rightX - 36, cy - 6);
                        var distSize = g.MeasureString(distLabel, rowFont);
                        g.DrawString(distLabel, rowFont, distBrush,
                            (leftPt.X + rightPt.X - distSize.Width) * 0.5f, cy - distSize.Height - 2);
                    }
                }
            }
        }

        static Bitmap RenderBendGraphBitmap(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<(int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs)> nodeBoxes,
            Dictionary<int, PointF> positions,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs,
            int canvasW,
            int canvasH)
        {
            var bmp = new Bitmap(canvasW, canvasH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(250, 252, 255));

                DrawBendGraphTitle(g, canvasW, nodes.Count, graphEdges.Count);

                using (var edgePen = new Pen(Color.FromArgb(192, 86, 33), 2f))
                using (var edgeFont = CreateBendGraphFont(8f))
                using (var edgeBrush = new SolidBrush(Color.FromArgb(120, 53, 15)))
                {
                    foreach (var edge in graphEdges)
                    {
                        if (!positions.TryGetValue(edge.NodeA, out var pa) ||
                            !positions.TryGetValue(edge.NodeB, out var pb))
                            continue;

                        var ca = CenterOfNodeBox(pa, nodeBoxes[edge.NodeA]);
                        var cb = CenterOfNodeBox(pb, nodeBoxes[edge.NodeB]);
                        g.DrawLine(edgePen, ca, cb);

                        double area = edge.ConnectedFirstFaceA?.GetArea() * 1000000 ?? 0;
                        string label = area > 0
                            ? $"共用一级 {area:F2} mm²"
                            : "图边";
                        var labelSize = g.MeasureString(label, edgeFont);
                        var mid = new PointF((ca.X + cb.X) * 0.5f, (ca.Y + cb.Y) * 0.5f - labelSize.Height * 0.5f);
                        g.DrawString(label, edgeFont, edgeBrush, mid.X - labelSize.Width * 0.5f, mid.Y);
                    }
                }

                using (var borderPen = new Pen(Color.FromArgb(43, 108, 176), 2f))
                using (var titleFont = CreateBendGraphFont(9.5f))
                using (var titleBrush = new SolidBrush(Color.FromArgb(26, 54, 93)))
                using (var subFont = CreateBendGraphFont(8.5f))
                using (var subBrush = new SolidBrush(Color.FromArgb(45, 55, 72)))
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!positions.TryGetValue(i, out var pos))
                            continue;

                        var box = nodeBoxes[i];
                        var rect = new RectangleF(pos.X, pos.Y, box.width, box.height);
                        using (var fill = new SolidBrush(Color.FromArgb(232, 244, 252)))
                        {
                            g.FillRectangle(fill, rect);
                        }

                        using (var path = RoundedRect(rect, 8))
                        {
                            g.DrawPath(borderPen, path);
                        }

                        float ty = rect.Y + BendGraphVisualNodePadPx;
                        for (int li = 0; li < box.lines.Count; li++)
                        {
                            var font = li == 0 ? titleFont : subFont;
                            var brush = li == 0 ? titleBrush : subBrush;
                            g.DrawString(box.lines[li], font, brush, rect.X + BendGraphVisualNodePadPx, ty);
                            ty += BendGraphVisualLineHeightPx;
                        }

                        DrawBendGraphFirstSecondaryPairs(g, rect, box.pairs, ty);
                    }
                }
            }

            return bmp;
        }

        static void DrawBendGraphTitle(Graphics g, int canvasW, int nodeCount, int edgeCount)
        {
            using (var font = CreateBendGraphFont(11f))
            using (var brush = new SolidBrush(Color.FromArgb(26, 32, 44)))
            {
                string title = $"benddim 折弯图  节点={nodeCount}  边={edgeCount}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                var size = g.MeasureString(title, font);
                g.DrawString(title, font, brush, (canvasW - size.Width) * 0.5f, 8f);
            }
        }

        static PointF CenterOfNodeBox(
            PointF topLeft,
            (int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs) box) =>
            new PointF(topLeft.X + box.width * 0.5f, topLeft.Y + box.height * 0.5f);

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

        static string BuildBendGraphSvg(
            List<BendNode> nodes,
            List<BendEdge> graphEdges,
            List<(int index, int width, int height, List<string> lines, List<BendFirstSecondaryVisualPair> pairs)> nodeBoxes,
            Dictionary<int, PointF> positions,
            List<BendFirstSecondaryVisualPair>? firstSecondaryPairs,
            int canvasW,
            int canvasH)
        {
            var sb = new StringBuilder();
            sb.AppendLine(
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{canvasW}\" height=\"{canvasH}\" viewBox=\"0 0 {canvasW} {canvasH}\">");
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#fafcff\"/>");
            sb.AppendLine(
                $"<text x=\"{canvasW / 2}\" y=\"24\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"14\" fill=\"#1a202c\">benddim 折弯图 · 节点={nodes.Count} · 边={graphEdges.Count}</text>");

            foreach (var edge in graphEdges)
            {
                if (!positions.TryGetValue(edge.NodeA, out var pa) ||
                    !positions.TryGetValue(edge.NodeB, out var pb))
                    continue;

                var ca = CenterOfNodeBox(pa, nodeBoxes[edge.NodeA]);
                var cb = CenterOfNodeBox(pb, nodeBoxes[edge.NodeB]);
                sb.AppendLine(
                    $"<line x1=\"{ca.X:F1}\" y1=\"{ca.Y:F1}\" x2=\"{cb.X:F1}\" y2=\"{cb.Y:F1}\" stroke=\"#c05621\" stroke-width=\"2\"/>");

                double area = edge.ConnectedFirstFaceA?.GetArea() * 1000000 ?? 0;
                string label = area > 0 ? $"共用一级 {area:F2} mm²" : "图边";
                float mx = (ca.X + cb.X) * 0.5f;
                float my = (ca.Y + cb.Y) * 0.5f;
                sb.AppendLine(
                    $"<text x=\"{mx:F1}\" y=\"{my:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"11\" fill=\"#78350f\">{EscapeSvgText(label)}</text>");
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (!positions.TryGetValue(i, out var pos))
                    continue;

                var box = nodeBoxes[i];
                sb.AppendLine(
                    $"<rect x=\"{pos.X:F1}\" y=\"{pos.Y:F1}\" width=\"{box.width}\" height=\"{box.height}\" rx=\"8\" fill=\"#e8f4fc\" stroke=\"#2b6cb0\" stroke-width=\"2\"/>");

                float ty = pos.Y + BendGraphVisualNodePadPx + 12;
                for (int li = 0; li < box.lines.Count; li++)
                {
                    string weight = li == 0 ? "600" : "400";
                    string color = li == 0 ? "#1a365d" : "#2d3748";
                    sb.AppendLine(
                        $"<text x=\"{pos.X + BendGraphVisualNodePadPx:F1}\" y=\"{ty:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"12\" font-weight=\"{weight}\" fill=\"{color}\">{EscapeSvgText(box.lines[li])}</text>");
                    ty += BendGraphVisualLineHeightPx;
                }

                float pairTop = ty + 4;
                float leftX = pos.X + BendGraphVisualNodePadPx + 4;
                float rightX = pos.X + box.width - BendGraphVisualNodePadPx - 4;
                for (int pi = 0; pi < box.pairs.Count; pi++)
                {
                    var p = box.pairs[pi];
                    float cy = pairTop + BendGraphVisualLineHeightPx + pi * BendGraphVisualPairRowHeightPx +
                               BendGraphVisualPairRowHeightPx * 0.5f;
                    float lx = leftX + 36;
                    float rx = rightX - 36;
                    sb.AppendLine(
                        $"<line x1=\"{lx:F1}\" y1=\"{cy:F1}\" x2=\"{rx:F1}\" y2=\"{cy:F1}\" stroke=\"#dc2626\" stroke-width=\"1.5\"/>");
                    sb.AppendLine(
                        $"<text x=\"{leftX:F1}\" y=\"{cy - 2:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"10\" fill=\"#2563eb\">{p.OuterFirstAreaMm2:F0}</text>");
                    sb.AppendLine(
                        $"<text x=\"{rx:F1}\" y=\"{cy - 2:F1}\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"10\" fill=\"#ea580c\">{p.SecondaryAreaMm2:F0}</text>");
                    float mx = (lx + rx) * 0.5f;
                    sb.AppendLine(
                        $"<text x=\"{mx:F1}\" y=\"{cy - 8:F1}\" text-anchor=\"middle\" font-family=\"Microsoft YaHei UI, Segoe UI, sans-serif\" font-size=\"10\" fill=\"#b91c1c\">{p.ExpectedDistMm:F1}mm</text>");
                }
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static string EscapeSvgText(string text) =>
            text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }
}
