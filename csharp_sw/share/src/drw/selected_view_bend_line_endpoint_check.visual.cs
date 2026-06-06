using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace tools
{
    public static partial class selected_view_bend_line_endpoint_check
    {
        const int VisualPaddingPx = 32;
        const int VisualMinCanvasW = 1200;
        const int VisualMinCanvasH = 900;

        sealed class LineSeg2D
        {
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
        }

        static void SaveDebugVisualization(
            List<ModelSegment3D> bendLines,
            List<SheetSegment2D> visibleLinesSheet2D,
            List<EndpointViolation> violations)
        {
            try
            {
                var visibleSheet2D = ConvertSheetSegmentsToLineSeg2D(visibleLinesSheet2D);
                var bendSheet2D = ConvertBendSegmentsToSheet2D(bendLines);

                if (bendSheet2D.Count == 0 && visibleSheet2D.Count == 0)
                {
                    Console.WriteLine("[bend_line_endpoint] 可视化跳过：未收集到可绘制的线段");
                    return;
                }

                LogSegmentBounds("[bend_line_endpoint] 可见线 bbox(图纸)", visibleSheet2D);
                LogSegmentBounds("[bend_line_endpoint] 折弯线 bbox(图纸)", bendSheet2D);

                BuildFitLayout(
                    visibleSheet2D,
                    bendSheet2D,
                    out double minX,
                    out double minY,
                    out double maxX,
                    out double maxY,
                    out int canvasW,
                    out int canvasH);

                var dir = GetDrwSourceDirectory();
                Directory.CreateDirectory(dir);
                string pngPath = Path.Combine(dir, "bend_line_endpoint_debug.png");
                string svgPath = Path.Combine(dir, "bend_line_endpoint_debug.svg");

                string svg = BuildLinesOnlySvg(
                    visibleSheet2D, bendSheet2D, minX, minY, maxX, maxY, canvasW, canvasH);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                using (var bmp = RenderLinesOnlyBitmap(
                           visibleSheet2D, bendSheet2D, minX, minY, maxX, maxY, canvasW, canvasH))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                Console.WriteLine(
                    $"[bend_line_endpoint] 可视化：可见线 {visibleSheet2D.Count} 条，折弯线 {bendSheet2D.Count} 条（图纸 2D）");
                Console.WriteLine($"[bend_line_endpoint] 可视化 PNG: {pngPath}");
                Console.WriteLine($"[bend_line_endpoint] 可视化 SVG: {svgPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[bend_line_endpoint] 保存可视化失败: {ex.Message}");
            }
        }

        static List<LineSeg2D> ConvertSheetSegmentsToLineSeg2D(List<SheetSegment2D> sheetSegments)
        {
            var list = new List<LineSeg2D>();
            foreach (var seg in sheetSegments)
            {
                list.Add(new LineSeg2D { X0 = seg.X0, Y0 = seg.Y0, X1 = seg.X1, Y1 = seg.Y1 });
            }

            return list;
        }

        static List<LineSeg2D> ConvertBendSegmentsToSheet2D(List<ModelSegment3D> bendLines)
        {
            var list = new List<LineSeg2D>();
            foreach (var seg in bendLines)
            {
                if (!seg.HasSheet2D)
                {
                    continue;
                }

                if (Distance2D(seg.SheetX0, seg.SheetY0, seg.SheetX1, seg.SheetY1) < 1e-9)
                {
                    continue;
                }

                list.Add(new LineSeg2D
                {
                    X0 = seg.SheetX0,
                    Y0 = seg.SheetY0,
                    X1 = seg.SheetX1,
                    Y1 = seg.SheetY1,
                });
            }

            return list;
        }

        static void LogSegmentBounds(string tag, List<LineSeg2D> segments)
        {
            if (segments.Count == 0)
            {
                Console.WriteLine($"{tag}: (空)");
                return;
            }

            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            foreach (var seg in segments)
            {
                minX = Math.Min(minX, Math.Min(seg.X0, seg.X1));
                minY = Math.Min(minY, Math.Min(seg.Y0, seg.Y1));
                maxX = Math.Max(maxX, Math.Max(seg.X0, seg.X1));
                maxY = Math.Max(maxY, Math.Max(seg.Y0, seg.Y1));
            }

            Console.WriteLine(
                $"{tag}: X[{minX * 1000:F2},{maxX * 1000:F2}] mm "
                + $"Y[{minY * 1000:F2},{maxY * 1000:F2}] mm，{segments.Count} 条");
        }

        static void BuildFitLayout(
            List<LineSeg2D> visibleLines,
            List<LineSeg2D> bendLines,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY,
            out int canvasW,
            out int canvasH)
        {
            minX = double.PositiveInfinity;
            minY = double.PositiveInfinity;
            maxX = double.NegativeInfinity;
            maxY = double.NegativeInfinity;

            foreach (var seg in visibleLines)
            {
                minX = Math.Min(minX, Math.Min(seg.X0, seg.X1));
                minY = Math.Min(minY, Math.Min(seg.Y0, seg.Y1));
                maxX = Math.Max(maxX, Math.Max(seg.X0, seg.X1));
                maxY = Math.Max(maxY, Math.Max(seg.Y0, seg.Y1));
            }

            foreach (var seg in bendLines)
            {
                minX = Math.Min(minX, Math.Min(seg.X0, seg.X1));
                minY = Math.Min(minY, Math.Min(seg.Y0, seg.Y1));
                maxX = Math.Max(maxX, Math.Max(seg.X0, seg.X1));
                maxY = Math.Max(maxY, Math.Max(seg.Y0, seg.Y1));
            }

            if (double.IsInfinity(minX))
            {
                minX = minY = 0;
                maxX = maxY = 1;
            }

            double spanX = Math.Max(maxX - minX, 1e-9);
            double spanY = Math.Max(maxY - minY, 1e-9);
            double padX = spanX * 0.06;
            double padY = spanY * 0.06;
            minX -= padX;
            minY -= padY;
            maxX += padX;
            maxY += padY;
            spanX = maxX - minX;
            spanY = maxY - minY;

            double aspect = spanX / spanY;
            if (aspect > (double)VisualMinCanvasW / VisualMinCanvasH)
            {
                canvasW = VisualMinCanvasW;
                canvasH = Math.Max(VisualMinCanvasH, (int)Math.Round(VisualMinCanvasW / aspect));
            }
            else
            {
                canvasH = VisualMinCanvasH;
                canvasW = Math.Max(VisualMinCanvasW, (int)Math.Round(VisualMinCanvasH * aspect));
            }
        }

        static PointF DataToCanvas(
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
            double drawW = canvasW - VisualPaddingPx * 2.0;
            double drawH = canvasH - VisualPaddingPx * 2.0;
            float px = VisualPaddingPx + (float)((x - minX) / spanX * drawW);
            float py = VisualPaddingPx + (float)((maxY - y) / spanY * drawH);
            return new PointF(px, py);
        }

        static Bitmap RenderLinesOnlyBitmap(
            List<LineSeg2D> visibleLines,
            List<LineSeg2D> bendLines,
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
                g.Clear(Color.White);

                using (var visiblePen = new Pen(Color.FromArgb(51, 65, 85), 1f))
                using (var bendPen = new Pen(Color.FromArgb(220, 38, 38), 2.5f))
                {
                    foreach (var line in visibleLines)
                    {
                        var a = DataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                        var b = DataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                        g.DrawLine(visiblePen, a, b);
                    }

                    foreach (var line in bendLines)
                    {
                        var a = DataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                        var b = DataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                        g.DrawLine(bendPen, a, b);
                    }
                }
            }

            return bmp;
        }

        static string BuildLinesOnlySvg(
            List<LineSeg2D> visibleLines,
            List<LineSeg2D> bendLines,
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
            sb.AppendLine("<rect width=\"100%\" height=\"100%\" fill=\"#ffffff\"/>");

            foreach (var line in visibleLines)
            {
                var a = DataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = DataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(FormattableString.Invariant(
                    $"<line x1=\"{a.X:F2}\" y1=\"{a.Y:F2}\" x2=\"{b.X:F2}\" y2=\"{b.Y:F2}\" stroke=\"#334155\" stroke-width=\"1\"/>"));
            }

            foreach (var line in bendLines)
            {
                var a = DataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = DataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(FormattableString.Invariant(
                    $"<line x1=\"{a.X:F2}\" y1=\"{a.Y:F2}\" x2=\"{b.X:F2}\" y2=\"{b.Y:F2}\" stroke=\"#dc2626\" stroke-width=\"2.5\"/>"));
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static string GetDrwSourceDirectory()
        {
            try
            {
                var loc = typeof(selected_view_bend_line_endpoint_check).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var asmDir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(asmDir))
                    {
                        var fromSwPlugin = Path.GetFullPath(Path.Combine(
                            asmDir, "..", "..", "..", "..", "share", "src", "drw"));
                        if (Directory.Exists(fromSwPlugin))
                        {
                            return fromSwPlugin;
                        }

                        var fromShare = Path.GetFullPath(Path.Combine(
                            asmDir, "..", "..", "..", "src", "drw"));
                        if (Directory.Exists(fromShare))
                        {
                            return fromShare;
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return Path.Combine(AppContext.BaseDirectory, "bend_line_endpoint_debug");
        }
    }
}
