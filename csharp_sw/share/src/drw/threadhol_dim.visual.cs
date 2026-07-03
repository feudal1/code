using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static partial class threadhol_dim
    {
        const int ThreadHolVisualPaddingPx = 32;
        const int ThreadHolVisualMinCanvasW = 1200;
        const int ThreadHolVisualMinCanvasH = 900;
        const int CirclePolylineSegments = 48;

        sealed class LineSeg2D
        {
            public double X0;
            public double Y0;
            public double X1;
            public double Y1;
        }

        sealed class Polyline2D
        {
            public List<(double X, double Y)> Points = new();
            public string Label = "";
        }

        sealed class CircleMarker2D
        {
            public double CenterX;
            public double CenterY;
            public double RadiusSheetM;
            public string Label = "";
            public bool Matched;
        }

        static bool TryGetModelCircleCenterMm(Edge edge, out double cxMm, out double cyMm, out double czMm, out double rMm)
        {
            cxMm = cyMm = czMm = rMm = 0;
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;
                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;
                cxMm = cp[0] * 1000.0;
                cyMm = cp[1] * 1000.0;
                czMm = cp[2] * 1000.0;
                rMm = cp[6] * 1000.0;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static List<(Polyline2D Poly, CircleMarker2D Marker)> CollectHoleCirclePolylinesInConfiguration(
            ISldWorks swApp,
            ModelDoc2 partModel,
            View view,
            List<Feature> candidates,
            string targetConfigName,
            string configTag,
            Component2? restrictComp = null)
        {
            var list = new List<(Polyline2D Poly, CircleMarker2D Marker)>();
            if (string.IsNullOrWhiteSpace(targetConfigName))
                return list;

            string restoreCfg = GetActiveConfigurationName(partModel);
            bool switched = false;
            try
            {
                if (!string.Equals(restoreCfg, targetConfigName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    partModel.ShowConfiguration2(targetConfigName.Trim());
                    partModel.EditRebuild3();
                    switched = true;
                }

                bool isFlatCfg = IsFlatPatternSheetMetalConfigurationName(targetConfigName);
                if (isFlatCfg)
                {
                    TryEnsureFlatPatternFeaturesUnsuppressed(partModel);
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }

                var flatBodies = isFlatCfg
                    ? GetFlatPatternBodiesForView(view, partModel, restrictComp, swApp)
                    : new List<Body2>();
                var targets = isFlatCfg && flatBodies.Count > 0
                    ? BuildThreadHoleCircleDimTargetsForFlatPattern(partModel, candidates, flatBodies)
                    : BuildThreadHoleCircleDimTargets(partModel, candidates);
                foreach (var t in targets)
                {
                    if (!TryGetModelCircleCenterMm(t.ModelEdge, out var cxMm, out var cyMm, out var czMm, out var rMm))
                        continue;
                    if (!TryEdgeToSheetPolyline(swApp, view, t.ModelEdge, out var poly, out var marker))
                        continue;

                    string callout = string.IsNullOrWhiteSpace(t.ThreadCalloutDisplay)
                        ? $"R={rMm:F2}mm"
                        : t.ThreadCalloutDisplay.Trim();
                    marker.Label = $"{configTag} {callout}";
                    list.Add((poly, marker));

                    Console.WriteLine(
                        $"[threadhol_dim] {configTag}配置「{targetConfigName}」孔圆: {callout} "
                        + $"R={rMm:F2}mm 中心3D({cxMm:F2},{cyMm:F2},{czMm:F2})mm "
                        + $"图纸({marker.CenterX * 1000:F2},{marker.CenterY * 1000:F2})mm");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[threadhol_dim] 读取{configTag}配置「{targetConfigName}」孔圆失败: {ex.Message}");
            }
            finally
            {
                if (switched && !string.IsNullOrEmpty(restoreCfg))
                {
                    try
                    {
                        partModel.ShowConfiguration2(restoreCfg);
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }

            return list;
        }

        static void IncludeConfigCirclesInBounds(
            List<(Polyline2D Poly, CircleMarker2D Marker)> circles,
            ref double bxMin,
            ref double byMin,
            ref double bxMax,
            ref double byMax)
        {
            foreach (var (poly, marker) in circles)
            {
                foreach (var (x, y) in poly.Points)
                {
                    bxMin = Math.Min(bxMin, x);
                    byMin = Math.Min(byMin, y);
                    bxMax = Math.Max(bxMax, x);
                    byMax = Math.Max(byMax, y);
                }

                bxMin = Math.Min(bxMin, marker.CenterX);
                byMin = Math.Min(byMin, marker.CenterY);
                bxMax = Math.Max(bxMax, marker.CenterX);
                byMax = Math.Max(byMax, marker.CenterY);
            }
        }

        static void SaveThreadHoleDebugVisualizationImage(
            ISldWorks swApp,
            ModelDoc2 partModel,
            View view,
            Component2? restrictComp,
            List<Feature> candidates,
            List<(Edge ModelEdge, string? ThreadCalloutDisplay)> circleDimTargets)
        {
            try
            {
                var visibleLines = CollectVisibleStraightSegmentsSheet2D(swApp, view, restrictComp);
                var visibleCircles = CollectVisibleCirclePolylinesSheet2D(swApp, view, restrictComp);

                string flatCfg = ResolveViewReferencedConfiguration(partModel, view, restrictComp);
                string holeCfg = ResolveHoleSheetMarkerConfiguration(partModel, view, restrictComp);
                string? foldedCfg = TryFindFoldedConfigurationName(partModel, flatCfg);
                string activeCfg = GetActiveConfigurationName(partModel);
                bool flatPatternView = ViewNeedsFlatPatternConfiguration(view);
                ThdLogVerbose(
                    $"[threadhol_dim] 可视化配置：活动「{activeCfg}」视图展开「{flatCfg}」孔圆读取「{holeCfg}」"
                    + (flatPatternView ? "（FlatPattern 钣金实体）" : ""));

                var foldedConfigHoles = new List<(Polyline2D Poly, CircleMarker2D Marker)>();
                var flatConfigHoles = new List<(Polyline2D Poly, CircleMarker2D Marker)>();

                if (!flatPatternView
                    && !string.IsNullOrWhiteSpace(foldedCfg)
                    && !string.Equals(foldedCfg, flatCfg, StringComparison.OrdinalIgnoreCase))
                {
                    foldedConfigHoles = CollectHoleCirclePolylinesInConfiguration(
                        swApp, partModel, view, candidates, foldedCfg, "折叠", restrictComp);
                }

                if (!string.IsNullOrWhiteSpace(holeCfg))
                {
                    string refTag = flatPatternView ? "展开FlatPattern实体" : "孔圆基准";
                    flatConfigHoles = CollectHoleCirclePolylinesInConfiguration(
                        swApp, partModel, view, candidates, holeCfg, refTag, restrictComp);
                }

                var modelTargets = new List<(Polyline2D Poly, CircleMarker2D Marker, Edge? MatchedVisEdge)>();
                foreach (var t in circleDimTargets)
                {
                    Edge drawEdge = t.ModelEdge;
                    if (!TryEdgeToSheetPolyline(swApp, view, drawEdge, out var poly, out var marker))
                    {
                        Edge? byGeom = null;
                        if (TryBuildHoleSheetMarker(swApp, view, t.ModelEdge, out var expSheet))
                            byGeom = FindVisibleCircleEdgeNearSheetMarker(
                                swApp, view, expSheet, restrictComp);
                        if (byGeom != null
                            && TryEdgeToSheetPolyline(swApp, view, byGeom, out poly, out marker))
                        {
                            drawEdge = byGeom;
                        }
                        else
                        {
                            continue;
                        }
                    }

                    marker.Label = string.IsNullOrWhiteSpace(t.ThreadCalloutDisplay)
                        ? $"标注 {marker.RadiusSheetM * 1000:F2}mm"
                        : $"标注 {t.ThreadCalloutDisplay}";
                    var matched = FindVisibleCircleEdge(swApp, view, drawEdge, restrictComp);
                    marker.Matched = matched != null;
                    marker.Label += marker.Matched ? " ✓" : " ✗";

                    if (TryGetModelCircleCenterMm(drawEdge, out var cxMm, out var cyMm, out var czMm, out var rMm))
                    {
                        marker.Label += $" 3D({cxMm:F1},{cyMm:F1},{czMm:F1})";
                    }

                    modelTargets.Add((poly, marker, matched));
                }

                var matchedCircles = new List<Polyline2D>();
                foreach (var (_, _, matched) in modelTargets)
                {
                    if (matched == null)
                        continue;
                    if (TryEdgeToSheetPolyline(swApp, view, matched, out var poly, out _))
                        matchedCircles.Add(poly);
                }

                if (visibleLines.Count == 0
                    && visibleCircles.Count == 0
                    && modelTargets.Count == 0
                    && foldedConfigHoles.Count == 0
                    && flatConfigHoles.Count == 0)
                {
                    Console.WriteLine("[threadhol_dim] 可视化跳过：未收集到可绘制的线段或圆");
                    return;
                }

                LogLineBounds("[threadhol_dim] 可见直线 bbox(图纸)", visibleLines);
                ThdLogVerbose(
                    $"[threadhol_dim] 可视化：可见直线 {visibleLines.Count} 条，可见圆 {visibleCircles.Count} 条，"
                    + $"折叠配置孔圆 {foldedConfigHoles.Count} 条，展开配置孔圆 {flatConfigHoles.Count} 条，"
                    + $"标注目标 {modelTargets.Count} 条");

                BuildThreadHolFitLayout(
                    visibleLines,
                    visibleCircles,
                    foldedConfigHoles,
                    flatConfigHoles,
                    modelTargets,
                    matchedCircles,
                    out double minX,
                    out double minY,
                    out double maxX,
                    out double maxY,
                    out int canvasW,
                    out int canvasH);

                var dir = GetThreadHolDebugOutputDirectory();
                Directory.CreateDirectory(dir);
                string pngPath = Path.Combine(dir, "threadhol_dim_debug.png");
                string svgPath = Path.Combine(dir, "threadhol_dim_debug.svg");

                string svg = BuildThreadHolDebugSvg(
                    visibleLines,
                    visibleCircles,
                    foldedConfigHoles,
                    flatConfigHoles,
                    modelTargets,
                    matchedCircles,
                    minX,
                    minY,
                    maxX,
                    maxY,
                    canvasW,
                    canvasH);
                File.WriteAllText(svgPath, svg, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                using (var bmp = RenderThreadHolDebugBitmap(
                           visibleLines,
                           visibleCircles,
                           foldedConfigHoles,
                           flatConfigHoles,
                           modelTargets,
                           matchedCircles,
                           minX,
                           minY,
                           maxX,
                           maxY,
                           canvasW,
                           canvasH))
                {
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                Console.WriteLine($"[threadhol_dim] 可视化 PNG: {pngPath}");
                ThdLogVerbose($"[threadhol_dim] 可视化 SVG: {svgPath}");
                ThdLogVerbose(
                    "[threadhol_dim] 图例：灰=可见直线，蓝=可见圆，橙=折叠配置孔圆，紫虚线=展开配置孔圆，"
                    + "红虚线=当前标注目标，绿=匹配可见圆");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[threadhol_dim] 保存可视化失败: {ex.Message}");
            }
        }

        static List<LineSeg2D> CollectVisibleStraightSegmentsSheet2D(
            ISldWorks swApp,
            View view,
            Component2? restrictComp)
        {
            var segments = new List<LineSeg2D>();
            object[]? comps;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                return segments;
            }

            if (comps == null || comps.Length == 0)
            {
                TryAddVisibleStraightSegmentSheet2DFromComponent(
                    swApp, view, null, restrictComp, segments);
                return segments;
            }

            foreach (Component2 comp in comps)
            {
                TryAddVisibleStraightSegmentSheet2DFromComponent(
                    swApp, view, comp, restrictComp, segments);
            }

            return segments;
        }

        static void TryAddVisibleStraightSegmentSheet2DFromComponent(
            ISldWorks swApp,
            View view,
            Component2? comp,
            Component2? restrictComp,
            List<LineSeg2D> segments)
        {
            if (restrictComp != null && comp != null && !ComponentSubtreeContains(comp, restrictComp))
                return;

            object[]? visibleEdges;
            try
            {
                visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
            }
            catch
            {
                return;
            }

            if (visibleEdges == null)
                return;

            foreach (object obj in visibleEdges)
            {
                if (obj is not Edge edge)
                    continue;

                TryAddVisibleStraightSegmentSheet2D(swApp, view, edge, segments);
            }
        }

        static void TryAddVisibleStraightSegmentSheet2D(
            ISldWorks swApp,
            View view,
            Edge edge,
            List<LineSeg2D> sink)
        {
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsLine())
                    return;

                var sv = (Vertex)edge.GetStartVertex();
                var ev = (Vertex)edge.GetEndVertex();
                if (sv == null || ev == null)
                    return;

                var v0 = (double[])sv.GetPoint();
                var v1 = (double[])ev.GetPoint();
                if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3)
                    return;

                if (!TryModelPointToSheetXY(swApp, view, v0, out var x0, out var y0)
                    || !TryModelPointToSheetXY(swApp, view, v1, out var x1, out var y1))
                    return;

                if (ThreadHolDistance2D(x0, y0, x1, y1) < 1e-9)
                    return;

                sink.Add(new LineSeg2D { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1 });
            }
            catch
            {
                // skip
            }
        }

        static List<Polyline2D> CollectVisibleCirclePolylinesSheet2D(
            ISldWorks swApp,
            View view,
            Component2? restrictComp)
        {
            var list = new List<Polyline2D>();
            object[]? comps;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                return list;
            }

            if (comps == null || comps.Length == 0)
            {
                TryAddVisibleCirclePolylinesFromComponent(swApp, view, null, restrictComp, list);
                return list;
            }

            foreach (Component2 comp in comps)
            {
                TryAddVisibleCirclePolylinesFromComponent(swApp, view, comp, restrictComp, list);
            }

            return list;
        }

        static void TryAddVisibleCirclePolylinesFromComponent(
            ISldWorks swApp,
            View view,
            Component2? comp,
            Component2? restrictComp,
            List<Polyline2D> list)
        {
            if (restrictComp != null && comp != null && !ComponentSubtreeContains(comp, restrictComp))
                return;

            object[]? visibleEdges;
            try
            {
                visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
            }
            catch
            {
                return;
            }

            if (visibleEdges == null)
                return;

            foreach (object obj in visibleEdges)
            {
                if (obj is not Edge edge)
                    continue;
                if (!TryEdgeToSheetPolyline(swApp, view, edge, out var poly, out var marker))
                    continue;
                poly.Label = $"vis R={marker.RadiusSheetM * 1000:F2}";
                list.Add(poly);
            }
        }

        static bool TryEdgeToSheetPolyline(
            ISldWorks swApp,
            View view,
            Edge edge,
            out Polyline2D poly,
            out CircleMarker2D marker)
        {
            poly = new Polyline2D();
            marker = new CircleMarker2D();
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                    return false;

                curve.GetEndParams(out var t0, out var t1, out _, out _);
                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;

                var centerModel = new[] { cp[0], cp[1], cp[2] };
                if (!TryModelPointToSheetXY(swApp, view, centerModel, out var cx, out var cy))
                    return false;

                marker.CenterX = cx;
                marker.CenterY = cy;

                double maxR = 0;
                for (int i = 0; i <= CirclePolylineSegments; i++)
                {
                    double t = t0 + (t1 - t0) * i / CirclePolylineSegments;
                    var eval = (double[])curve.Evaluate2(t, 0);
                    if (eval == null || eval.Length < 3)
                        continue;

                    var p3 = new[] { eval[0], eval[1], eval[2] };
                    if (!TryModelPointToSheetXY(swApp, view, p3, out var sx, out var sy))
                        continue;

                    poly.Points.Add((sx, sy));
                    maxR = Math.Max(maxR, ThreadHolDistance2D(sx, sy, cx, cy));
                }

                if (poly.Points.Count < 3)
                    return false;

                marker.RadiusSheetM = maxR;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static void LogLineBounds(string tag, List<LineSeg2D> segments)
        {
            if (!ThreadholDimVerboseLog)
            {
                return;
            }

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

        static void BuildThreadHolFitLayout(
            List<LineSeg2D> visibleLines,
            List<Polyline2D> visibleCircles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> foldedConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> flatConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker, Edge? MatchedVisEdge)> modelTargets,
            List<Polyline2D> matchedCircles,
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

            foreach (var poly in visibleCircles)
            {
                foreach (var (x, y) in poly.Points)
                {
                    bxMin = Math.Min(bxMin, x);
                    byMin = Math.Min(byMin, y);
                    bxMax = Math.Max(bxMax, x);
                    byMax = Math.Max(byMax, y);
                }
            }

            IncludeConfigCirclesInBounds(foldedConfigHoles, ref bxMin, ref byMin, ref bxMax, ref byMax);
            IncludeConfigCirclesInBounds(flatConfigHoles, ref bxMin, ref byMin, ref bxMax, ref byMax);

            foreach (var (poly, marker, _) in modelTargets)
            {
                foreach (var (x, y) in poly.Points)
                {
                    bxMin = Math.Min(bxMin, x);
                    byMin = Math.Min(byMin, y);
                    bxMax = Math.Max(bxMax, x);
                    byMax = Math.Max(byMax, y);
                }

                bxMin = Math.Min(bxMin, marker.CenterX);
                byMin = Math.Min(byMin, marker.CenterY);
                bxMax = Math.Max(bxMax, marker.CenterX);
                byMax = Math.Max(byMax, marker.CenterY);
            }

            foreach (var poly in matchedCircles)
            {
                foreach (var (x, y) in poly.Points)
                {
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
            if (aspect > (double)ThreadHolVisualMinCanvasW / ThreadHolVisualMinCanvasH)
            {
                canvasW = ThreadHolVisualMinCanvasW;
                canvasH = Math.Max(ThreadHolVisualMinCanvasH, (int)Math.Round(ThreadHolVisualMinCanvasW / aspect));
            }
            else
            {
                canvasH = ThreadHolVisualMinCanvasH;
                canvasW = Math.Max(ThreadHolVisualMinCanvasW, (int)Math.Round(ThreadHolVisualMinCanvasH * aspect));
            }
        }

        static PointF ThreadHolDataToCanvas(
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
            double drawW = canvasW - ThreadHolVisualPaddingPx * 2.0;
            double drawH = canvasH - ThreadHolVisualPaddingPx * 2.0;
            float px = ThreadHolVisualPaddingPx + (float)((x - minX) / spanX * drawW);
            float py = ThreadHolVisualPaddingPx + (float)((maxY - y) / spanY * drawH);
            return new PointF(px, py);
        }

        static Bitmap RenderThreadHolDebugBitmap(
            List<LineSeg2D> visibleLines,
            List<Polyline2D> visibleCircles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> foldedConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> flatConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker, Edge? MatchedVisEdge)> modelTargets,
            List<Polyline2D> matchedCircles,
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

                using var visiblePen = new Pen(Color.FromArgb(51, 65, 85), 1f);
                using var visibleCirclePen = new Pen(Color.FromArgb(37, 99, 235), 1.5f);
                using var foldedPen = new Pen(Color.FromArgb(234, 88, 12), 2.2f);
                using var flatPen = new Pen(Color.FromArgb(147, 51, 234), 2.2f) { DashStyle = DashStyle.Dash };
                using var modelCirclePen = new Pen(Color.FromArgb(220, 38, 38), 2.5f) { DashStyle = DashStyle.Dash };
                using var matchedCirclePen = new Pen(Color.FromArgb(22, 163, 74), 2.5f);
                using var modelCenterBrush = new SolidBrush(Color.FromArgb(220, 38, 38));
                using var matchedCenterBrush = new SolidBrush(Color.FromArgb(22, 163, 74));
                using var configCenterBrush = new SolidBrush(Color.FromArgb(147, 51, 234));

                foreach (var line in visibleLines)
                {
                    var a = ThreadHolDataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                    var b = ThreadHolDataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                    g.DrawLine(visiblePen, a, b);
                }

                DrawPolylines(g, visibleCircles, visibleCirclePen, minX, minY, maxX, maxY, canvasW, canvasH);
                DrawConfigCirclePolylines(g, foldedConfigHoles, foldedPen, configCenterBrush, minX, minY, maxX, maxY, canvasW, canvasH);
                DrawConfigCirclePolylines(g, flatConfigHoles, flatPen, configCenterBrush, minX, minY, maxX, maxY, canvasW, canvasH);

                foreach (var (poly, marker, _) in modelTargets)
                {
                    DrawPolyline(g, poly, modelCirclePen, minX, minY, maxX, maxY, canvasW, canvasH);
                    var c = ThreadHolDataToCanvas(
                        marker.CenterX, marker.CenterY, minX, minY, maxX, maxY, canvasW, canvasH);
                    var brush = marker.Matched ? matchedCenterBrush : modelCenterBrush;
                    g.FillEllipse(brush, c.X - 4, c.Y - 4, 8, 8);
                    if (!string.IsNullOrWhiteSpace(marker.Label))
                    {
                        using var font = new Font("Segoe UI", 8f);
                        g.DrawString(marker.Label, font, brush, c.X + 6, c.Y - 8);
                    }
                }

                DrawPolylines(g, matchedCircles, matchedCirclePen, minX, minY, maxX, maxY, canvasW, canvasH);
            }

            return bmp;
        }

        static void DrawConfigCirclePolylines(
            Graphics g,
            List<(Polyline2D Poly, CircleMarker2D Marker)> circles,
            Pen pen,
            Brush centerBrush,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            using var font = new Font("Segoe UI", 8f);
            foreach (var (poly, marker) in circles)
            {
                DrawPolyline(g, poly, pen, minX, minY, maxX, maxY, canvasW, canvasH);
                var c = ThreadHolDataToCanvas(
                    marker.CenterX, marker.CenterY, minX, minY, maxX, maxY, canvasW, canvasH);
                g.FillEllipse(centerBrush, c.X - 3, c.Y - 3, 6, 6);
                if (!string.IsNullOrWhiteSpace(marker.Label))
                    g.DrawString(marker.Label, font, centerBrush, c.X + 5, c.Y - 8);
            }
        }

        static void DrawPolylines(
            Graphics g,
            List<Polyline2D> polys,
            Pen pen,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            foreach (var poly in polys)
                DrawPolyline(g, poly, pen, minX, minY, maxX, maxY, canvasW, canvasH);
        }

        static void DrawPolyline(
            Graphics g,
            Polyline2D poly,
            Pen pen,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            if (poly.Points.Count < 2)
                return;

            var pts = new PointF[poly.Points.Count];
            for (int i = 0; i < poly.Points.Count; i++)
            {
                var (x, y) = poly.Points[i];
                pts[i] = ThreadHolDataToCanvas(x, y, minX, minY, maxX, maxY, canvasW, canvasH);
            }

            g.DrawLines(pen, pts);
        }

        static string BuildThreadHolDebugSvg(
            List<LineSeg2D> visibleLines,
            List<Polyline2D> visibleCircles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> foldedConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker)> flatConfigHoles,
            List<(Polyline2D Poly, CircleMarker2D Marker, Edge? MatchedVisEdge)> modelTargets,
            List<Polyline2D> matchedCircles,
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
            sb.AppendLine(
                "<text x=\"12\" y=\"20\" font-family=\"Segoe UI,sans-serif\" font-size=\"12\" fill=\"#334155\">"
                + "灰=可见直线 蓝=可见圆 橙=折叠配置孔圆 紫虚线=展开配置孔圆 红虚线=标注目标 绿=匹配可见圆</text>");

            foreach (var line in visibleLines)
            {
                var a = ThreadHolDataToCanvas(line.X0, line.Y0, minX, minY, maxX, maxY, canvasW, canvasH);
                var b = ThreadHolDataToCanvas(line.X1, line.Y1, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(FormattableString.Invariant(
                    $"<line x1=\"{a.X:F2}\" y1=\"{a.Y:F2}\" x2=\"{b.X:F2}\" y2=\"{b.Y:F2}\" stroke=\"#334155\" stroke-width=\"1\"/>"));
            }

            AppendPolylineSvg(sb, visibleCircles, "#2563eb", 1.5, false, minX, minY, maxX, maxY, canvasW, canvasH);
            AppendConfigCircleSvg(sb, foldedConfigHoles, "#ea580c", 2.2, false, minX, minY, maxX, maxY, canvasW, canvasH);
            AppendConfigCircleSvg(sb, flatConfigHoles, "#9333ea", 2.2, true, minX, minY, maxX, maxY, canvasW, canvasH);
            AppendPolylineSvg(sb, modelTargets.ConvertAll(t => t.Poly), "#dc2626", 2.5, true, minX, minY, maxX, maxY, canvasW, canvasH);
            AppendPolylineSvg(sb, matchedCircles, "#16a34a", 2.5, false, minX, minY, maxX, maxY, canvasW, canvasH);

            foreach (var (_, marker, _) in modelTargets)
            {
                var c = ThreadHolDataToCanvas(
                    marker.CenterX, marker.CenterY, minX, minY, maxX, maxY, canvasW, canvasH);
                string color = marker.Matched ? "#16a34a" : "#dc2626";
                sb.AppendLine(FormattableString.Invariant(
                    $"<circle cx=\"{c.X:F2}\" cy=\"{c.Y:F2}\" r=\"4\" fill=\"{color}\"/>"));
                if (!string.IsNullOrWhiteSpace(marker.Label))
                {
                    sb.AppendLine(FormattableString.Invariant(
                        $"<text x=\"{c.X + 6:F2}\" y=\"{c.Y - 4:F2}\" font-family=\"Segoe UI,sans-serif\" font-size=\"11\" fill=\"{color}\">{EscapeSvgText(marker.Label)}</text>"));
                }
            }

            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static void AppendConfigCircleSvg(
            StringBuilder sb,
            List<(Polyline2D Poly, CircleMarker2D Marker)> circles,
            string stroke,
            double strokeWidth,
            bool dashed,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            AppendPolylineSvg(sb, circles.ConvertAll(c => c.Poly), stroke, strokeWidth, dashed, minX, minY, maxX, maxY, canvasW, canvasH);
            foreach (var (_, marker) in circles)
            {
                var c = ThreadHolDataToCanvas(
                    marker.CenterX, marker.CenterY, minX, minY, maxX, maxY, canvasW, canvasH);
                sb.AppendLine(FormattableString.Invariant(
                    $"<circle cx=\"{c.X:F2}\" cy=\"{c.Y:F2}\" r=\"3\" fill=\"{stroke}\"/>"));
                if (!string.IsNullOrWhiteSpace(marker.Label))
                {
                    sb.AppendLine(FormattableString.Invariant(
                        $"<text x=\"{c.X + 5:F2}\" y=\"{c.Y - 4:F2}\" font-family=\"Segoe UI,sans-serif\" font-size=\"10\" fill=\"{stroke}\">{EscapeSvgText(marker.Label)}</text>"));
                }
            }
        }

        static void AppendPolylineSvg(
            StringBuilder sb,
            List<Polyline2D> polys,
            string stroke,
            double strokeWidth,
            bool dashed,
            double minX,
            double minY,
            double maxX,
            double maxY,
            int canvasW,
            int canvasH)
        {
            string dash = dashed ? " stroke-dasharray=\"6 4\"" : "";
            foreach (var poly in polys)
            {
                if (poly.Points.Count < 2)
                    continue;

                var sbPts = new StringBuilder();
                foreach (var (x, y) in poly.Points)
                {
                    var p = ThreadHolDataToCanvas(x, y, minX, minY, maxX, maxY, canvasW, canvasH);
                    sbPts.Append(FormattableString.Invariant($"{p.X:F2},{p.Y:F2} "));
                }

                sb.AppendLine(FormattableString.Invariant(
                    $"<polyline points=\"{sbPts.ToString().Trim()}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"{strokeWidth:F1}\"{dash}/>"));
            }
        }

        static string EscapeSvgText(string text)
            => text
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;");

        static double ThreadHolDistance2D(double x0, double y0, double x1, double y1)
        {
            double dx = x1 - x0;
            double dy = y1 - y0;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Loader 模式写 core/active.txt 指向的 slot；非 Loader 回退插件目录下 threadhol_dim_debug 子文件夹。</summary>
        static string GetThreadHolDebugOutputDirectory()
        {
            if (TryGetActiveCoreSlotDirectory(out string slotDir))
                return slotDir;

            string baseDir = asm2bom.ResolvePluginOutputDirectory() ?? AppContext.BaseDirectory;
            if (IsCoreSlotDirectory(baseDir))
                return baseDir;

            return Path.Combine(baseDir, "threadhol_dim_debug");
        }

        static bool IsCoreSlotDirectory(string dir)
            => !string.IsNullOrWhiteSpace(dir)
               && dir.IndexOf(
                   $"{Path.DirectorySeparatorChar}core{Path.DirectorySeparatorChar}",
                   StringComparison.OrdinalIgnoreCase) >= 0;

        static bool TryGetActiveCoreSlotDirectory(out string slotDirectory)
        {
            slotDirectory = "";
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var hotReloadType = asm.GetType(
                        "SolidWorksAddinStudy.Services.PluginHotReload",
                        throwOnError: false);
                    var method = hotReloadType?.GetMethod(
                        "TryGetActiveSlotDirectory",
                        BindingFlags.Public | BindingFlags.Static);
                    if (method == null)
                        continue;

                    object?[] args = { null };
                    if (method.Invoke(null, args) is true
                        && args[0] is string dir
                        && !string.IsNullOrWhiteSpace(dir))
                    {
                        slotDirectory = dir;
                        return true;
                    }
                }

                string pluginDir = asm2bom.ResolvePluginOutputDirectory() ?? AppContext.BaseDirectory;
                string? coreRoot = Path.GetDirectoryName(
                    pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(coreRoot))
                    return false;

                string activeFile = Path.Combine(coreRoot, "active.txt");
                if (!File.Exists(activeFile))
                    return false;

                string activeSlot = File.ReadAllText(activeFile).Trim();
                if (string.IsNullOrWhiteSpace(activeSlot))
                    return false;

                string fallbackDir = Path.Combine(coreRoot, activeSlot);
                if (!Directory.Exists(fallbackDir))
                    return false;

                slotDirectory = fallbackDir;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
