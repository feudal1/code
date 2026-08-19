using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace cad_tools
{
    /// <summary>
    /// OBB 标注（由 my_python\ptools\cad_server\OBB_box.py 移植）：
    /// 选取直线 / 多段线（含圆弧段）/ 圆弧 / 圆 → 提取边界点 → 计算 AABB 与
    /// 最小面积 OBB（粗角度扫描 + 三分法精搜）→ 在 "obb" 图层绘制绿色包围框，
    /// 在右上角旁添加 "长度W*宽度H" 尺寸文本，并把 "W*H" 复制到剪贴板。
    /// </summary>
    public static class obb_annotation
    {
        private const int ObbColorIndex = 3;   // 绿色（同 Python color_index=3）
        private const string ObbLayerName = "obb";
        private const int ArcSampleCount = 40;   // Python 圆弧采样 40 点
        private const int CircleSampleCount = 80; // Python 圆采样 80 点
        private const int BulgeArcSampleCount = 8; // 多段线圆弧段采样点（Python 注释建议采样）
        private const double TextOffset = 5.0;     // 文本相对右上角偏移（同 Python +5,+5）

        public sealed class Result
        {
            public bool Success { get; init; }
            public string? Message { get; init; }
            public double Width { get; init; }
            public double Height { get; init; }
            public double Area { get; init; }
            public double Angle { get; init; }
            public string? Dimensions { get; init; }
            public Point2d[]? Corners { get; init; }
            public Point2d Center { get; init; }
        }

        private readonly struct Bounds
        {
            public Bounds(double minX, double maxX, double minY, double maxY)
            {
                MinX = minX;
                MaxX = maxX;
                MinY = minY;
                MaxY = maxY;
            }

            public double MinX { get; }
            public double MaxX { get; }
            public double MinY { get; }
            public double MaxY { get; }

            public double Width => MaxX - MinX;
            public double Height => MaxY - MinY;
            public double Area => Width * Height;
        }

        private sealed class Obb
        {
            public Point2d[] Corners = Array.Empty<Point2d>();
            public double Width;
            public double Height;
            public double Area;
            public double Angle;
            public Point2d Center;
        }

        /// <summary>
        /// 执行 OBB 标注流程。interactive=true 时在无预选/上一选集时提示用户点选；
        /// false（HTTP 桥）时仅使用预选集（pickfirst）与上一选集，避免桥上下文弹窗。
        /// </summary>
        public static Result Run(bool interactive = true)
        {
            Document? doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager?.MdiActiveDocument;
            Editor? ed = doc?.Editor;
            if (doc == null || ed == null)
            {
                return Fail("AutoCAD 没有活动图纸");
            }

            // 读取顺序：① 当前预选集（pickfirst）→ ② 上一选集 → ③ 图面提示选取（仅交互模式）
            PromptSelectionResult? selection = SafeSelect(() => ed.SelectImplied());
            if (!HasSelection(selection))
            {
                selection = SafeSelect(() => ed.SelectPrevious());
            }

            if (!HasSelection(selection))
            {
                if (!interactive)
                {
                    return Fail("未选择对象，请先在图纸中选中要标注的实体");
                }

                selection = SafeSelect(() => ed.GetSelection(new PromptSelectionOptions
                {
                    MessageForAdding = "\n请选择要标注 OBB 的对象（直线/多段线/圆弧/圆）: ",
                }));
            }

            if (!HasSelection(selection))
            {
                return Fail("未选择对象。");
            }

            try
            {
                int entityCount = selection!.Value.Count;
                var points = ExtractPoints(doc, selection.Value);
                points = Dedupe(points);

                if (points.Count < 1)
                {
                    return Fail("未提取到有效边界点（仅支持直线/多段线/圆弧/圆）");
                }

                Bounds aabb = GetAabb(points);
                Obb? obb = ComputeObb(points);
                if (obb == null)
                {
                    return Fail("OBB 计算失败（边界点不足）");
                }

                string dimensions = $"{Math.Round(obb.Width)}*{Math.Round(obb.Height)}";
                double saving = aabb.Area > 1e-12 ? (1 - obb.Area / aabb.Area) * 100 : 0;

                var lines = new List<string>
                {
                    $"正在分析 {entityCount} 个实体",
                    $"共提取到 {points.Count} 个不重复的点",
                    $"AABB 尺寸: {aabb.Width:0.###} * {aabb.Height:0.###}，面积: {aabb.Area:0.###}",
                    $"OBB 尺寸: {obb.Width:0.###} x {obb.Height:0.###}，面积: {obb.Area:0.###}",
                    $"OBB 旋转角度: {obb.Angle:0.##} 度，中心点: ({obb.Center.X:0.###}, {obb.Center.Y:0.###})",
                    $"相比 AABB 节省: {saving:0.##}%",
                };

                string? drawError = DrawObb(doc, obb);
                lines.Add(drawError == null
                    ? "已绘制 OBB（绿色）和尺寸文本"
                    : $"绘制 OBB 失败: {drawError}");

                string? clipboardError = null;
                try
                {
                    Clipboard.SetText(dimensions);
                    lines.Add($"OBB 尺寸已复制到剪贴板: {dimensions}");
                }
                catch (Exception ex)
                {
                    clipboardError = ex.Message;
                    lines.Add($"复制到剪贴板失败: {clipboardError}");
                }

                return new Result
                {
                    Success = drawError == null,
                    Message = string.Join("\n", lines),
                    Width = obb.Width,
                    Height = obb.Height,
                    Area = obb.Area,
                    Angle = obb.Angle,
                    Dimensions = dimensions,
                    Corners = obb.Corners,
                    Center = obb.Center,
                };
            }
            catch (Exception ex)
            {
                return Fail($"OBB 标注异常: {ex.Message}");
            }
        }

        #region 实体点提取

        /// <summary>从选中实体提取 2D 边界点（Z 忽略，同 Python 的 points[:2]）。</summary>
        private static List<Point2d> ExtractPoints(Document doc, SelectionSet selection)
        {
            var points = new List<Point2d>();
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId objectId in selection.GetObjectIds())
                {
                    if (!objectId.IsValid || objectId.IsErased)
                    {
                        continue;
                    }

                    var entity = tr.GetObject(objectId, OpenMode.ForRead) as Entity;
                    if (entity == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (entity is Line line)
                        {
                            points.Add(Xy(line.StartPoint));
                            points.Add(Xy(line.EndPoint));
                        }
                        else if (entity is Polyline pline)
                        {
                            ExtractPolylinePoints(pline, points);
                        }
                        else if (entity is Polyline2d pline2d)
                        {
                            ExtractPolyline2dPoints(pline2d, points);
                        }
                        else if (entity is Arc arc)
                        {
                            ExtractArcPoints(arc, points);
                        }
                        else if (entity is Circle circle)
                        {
                            ExtractCirclePoints(circle, points);
                        }
                        // 其他实体类型跳过（同 Python 的 else 分支）
                    }
                    catch
                    {
                        // 单个实体提取失败不影响整体
                    }
                }

                tr.Commit();
            }

            return points;
        }

        private static void ExtractPolylinePoints(Polyline pline, List<Point2d> points)
        {
            int vertexCount = pline.NumberOfVertices;
            for (int i = 0; i < vertexCount; i++)
            {
                points.Add(pline.GetPoint2dAt(i));
            }

            // 注意：.NET 的 Polyline 关闭时不额外存闭合重复点（与 Python COM Coordinates 不同），
            // 无需 pop；真正重复的端点由外层 Dedupe 去重。
            // 采样带圆弧（凸度）的段，提高边界精度（Python 注释中预留但未实现的部分）
            for (int i = 0; i + 1 < vertexCount; i++)
            {
                double bulge = pline.GetBulgeAt(i);
                if (Math.Abs(bulge) < 1e-12)
                {
                    continue;
                }

                try
                {
                    CircularArc2d arc = pline.GetArcSegment2dAt(i);
                    AddArcSamples(arc, BulgeArcSampleCount, points);
                }
                catch
                {
                    // 个别段采样失败时仅取顶点
                }
            }
        }

        private static void ExtractPolyline2dPoints(Polyline2d pline2d, List<Point2d> points)
        {
            foreach (Vertex2d vertex in pline2d)
            {
                points.Add(Xy(vertex.Position));
            }
        }

        private static void ExtractArcPoints(Arc arc, List<Point2d> points)
        {
            double startAngle = arc.StartAngle;
            double endAngle = arc.EndAngle;
            if (endAngle < startAngle)
            {
                endAngle += Math.PI * 2.0;
            }

            for (int k = 0; k < ArcSampleCount; k++)
            {
                double angle = startAngle + (endAngle - startAngle) * k / (ArcSampleCount - 1);
                points.Add(new Point2d(
                    arc.Center.X + arc.Radius * Math.Cos(angle),
                    arc.Center.Y + arc.Radius * Math.Sin(angle)));
            }
        }

        private static void ExtractCirclePoints(Circle circle, List<Point2d> points)
        {
            for (int k = 0; k < CircleSampleCount; k++)
            {
                double angle = Math.PI * 2.0 * k / CircleSampleCount;
                points.Add(new Point2d(
                    circle.Center.X + circle.Radius * Math.Cos(angle),
                    circle.Center.Y + circle.Radius * Math.Sin(angle)));
            }
        }

        /// <summary>沿圆弧均匀采样 numPoints 个点（含端点则由调用方自行去重）。</summary>
        private static void AddArcSamples(CircularArc2d arc, int numPoints, List<Point2d> points)
        {
            double a0 = arc.StartAngle;
            double a1 = arc.EndAngle;
            double sweep = a1 - a0;
            if (sweep < 0)
            {
                sweep += Math.PI * 2.0;
            }

            double direction = arc.IsClockWise ? -1.0 : 1.0;
            for (int k = 1; k < numPoints; k++)
            {
                double angle = a0 + direction * sweep * k / numPoints;
                points.Add(arc.Center + new Vector2d(Math.Cos(angle), Math.Sin(angle)) * arc.Radius);
            }
        }

        private static Point2d Xy(Point3d p) => new Point2d(p.X, p.Y);

        private static List<Point2d> Dedupe(List<Point2d> points)
        {
            var seen = new HashSet<Point2d>();
            var result = new List<Point2d>(points.Count);
            foreach (Point2d p in points)
            {
                if (seen.Add(p))
                {
                    result.Add(p);
                }
            }

            return result;
        }

        #endregion

        #region AABB / OBB 计算（Python 算法移植）

        private static Bounds GetAabb(List<Point2d> points)
        {
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (Point2d p in points)
            {
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }

            return new Bounds(minX, maxX, minY, maxY);
        }

        /// <summary>绕原点旋转点（角度为度）。</summary>
        private static Point2d RotatePoint(Point2d p, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            return new Point2d(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
        }

        /// <summary>计算给定角度（度）下旋转后的包围盒面积与边界（同 Python get_bounding_box_area）。</summary>
        private static (double Area, Bounds Bounds) GetBoundingBoxArea(List<Point2d> points, double angleDeg)
        {
            double rad = -angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (Point2d p in points)
            {
                double x = p.X * cos - p.Y * sin;
                double y = p.X * sin + p.Y * cos;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            var bounds = new Bounds(minX, maxX, minY, maxY);
            return (bounds.Area, bounds);
        }

        /// <summary>三分法搜索最小面积角度（同 Python ternary_search_min_area）。</summary>
        private static (double Angle, double Area, Bounds Bounds) TernarySearchMinArea(
            List<Point2d> points, double left, double right)
        {
            const double eps = 1e-6;
            while (right - left > eps)
            {
                double mid1 = left + (right - left) / 3.0;
                double mid2 = right - (right - left) / 3.0;
                (double area1, _) = GetBoundingBoxArea(points, mid1);
                (double area2, _) = GetBoundingBoxArea(points, mid2);
                if (area1 < area2)
                {
                    right = mid2;
                }
                else
                {
                    left = mid1;
                }
            }

            double optimalAngle = (left + right) / 2.0;
            (double minArea, Bounds bounds) = GetBoundingBoxArea(points, optimalAngle);
            return (optimalAngle, minArea, bounds);
        }

        /// <summary>归一到 [0, 180)（Python 的 a % 180 对负数取非负余数）。</summary>
        private static double NormAngle(double angle)
        {
            angle %= 180.0;
            if (angle < 0)
            {
                angle += 180.0;
            }

            return angle;
        }

        /// <summary>最小面积 OBB（同 Python get_oriented_bounding_box_approx）。</summary>
        private static Obb? ComputeObb(List<Point2d> points)
        {
            if (points.Count < 2)
            {
                return null;
            }

            // ① 粗扫描：每 2° 一个候选角度
            var anglesToCheck = new HashSet<double>();
            for (int i = 0; i < 180; i += 2)
            {
                anglesToCheck.Add(i);
            }

            // ② 加入最远点对方向及其 +90°
            double maxDist = -1.0;
            Point2d fp1 = default, fp2 = default;
            for (int i = 0; i < points.Count; i++)
            {
                for (int j = i + 1; j < points.Count; j++)
                {
                    double dist = points[i].GetDistanceTo(points[j]);
                    if (dist > maxDist)
                    {
                        maxDist = dist;
                        fp1 = points[i];
                        fp2 = points[j];
                    }
                }
            }

            if (maxDist >= 0)
            {
                double angle = Math.Atan2(fp2.Y - fp1.Y, fp2.X - fp1.X) * 180.0 / Math.PI;
                anglesToCheck.Add(NormAngle(angle));
                anglesToCheck.Add(NormAngle(angle + 90.0));
            }

            // ③ 粗扫描找最佳角度
            double bestAngle = 0;
            double minArea = double.MaxValue;
            Bounds bestBounds = default;
            foreach (double angle in anglesToCheck)
            {
                (double area, Bounds bounds) = GetBoundingBoxArea(points, angle);
                if (area < minArea)
                {
                    minArea = area;
                    bestAngle = angle;
                    bestBounds = bounds;
                }
            }

            // ④ 在最佳角度 ±5° 内三分法精搜（处理跨 0°/180° 的环绕）
            const double searchRange = 5.0;
            double leftAngle = NormAngle(bestAngle - searchRange);
            double rightAngle = NormAngle(bestAngle + searchRange);

            double optimalAngle, finalArea;
            Bounds finalBounds;
            if (leftAngle > rightAngle)
            {
                (double a1, double area1, Bounds b1) = TernarySearchMinArea(points, 0, rightAngle);
                (double a2, double area2, Bounds b2) = TernarySearchMinArea(points, leftAngle, 180);
                if (area1 < area2)
                {
                    optimalAngle = a1;
                    finalArea = area1;
                    finalBounds = b1;
                }
                else
                {
                    optimalAngle = a2;
                    finalArea = area2;
                    finalBounds = b2;
                }
            }
            else
            {
                (optimalAngle, finalArea, finalBounds) = TernarySearchMinArea(points, leftAngle, rightAngle);
            }

            // ⑤ 把旋转坐标系下的包围盒角点旋转回原始坐标系
            Point2d[] rotatedCorners =
            {
                new Point2d(finalBounds.MinX, finalBounds.MinY),
                new Point2d(finalBounds.MaxX, finalBounds.MinY),
                new Point2d(finalBounds.MaxX, finalBounds.MaxY),
                new Point2d(finalBounds.MinX, finalBounds.MaxY),
            };

            var corners = new Point2d[4];
            for (int i = 0; i < 4; i++)
            {
                corners[i] = RotatePoint(rotatedCorners[i], optimalAngle);
            }

            Point2d center = RotatePoint(
                new Point2d((finalBounds.MinX + finalBounds.MaxX) / 2.0, (finalBounds.MinY + finalBounds.MaxY) / 2.0),
                optimalAngle);

            return new Obb
            {
                Corners = corners,
                Width = finalBounds.Width,
                Height = finalBounds.Height,
                Area = finalArea,
                Angle = optimalAngle,
                Center = center,
            };
        }

        #endregion

        #region 绘制与剪贴板

        /// <summary>在 "obb" 图层绘制绿色包围框 + 尺寸文本；返回 null 表示成功，否则返回错误信息。</summary>
        private static string? DrawObb(Document doc, Obb obb)
        {
            Database db = doc.Database;
            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    EnsureLayer(tr, db, ObbLayerName);

                    var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                    // 四条边闭合矩形
                    for (int i = 0; i < 4; i++)
                    {
                        Point2d p1 = obb.Corners[i];
                        Point2d p2 = obb.Corners[(i + 1) % 4];
                        var line = new Line(
                            new Point3d(p1.X, p1.Y, 0),
                            new Point3d(p2.X, p2.Y, 0))
                        {
                            ColorIndex = ObbColorIndex,
                            Layer = ObbLayerName,
                        };
                        modelSpace.AppendEntity(line);
                        tr.AddNewlyCreatedDBObject(line, true);
                    }

                    // 尺寸文本：右上角（x+y 最大）旁 +5,+5；文本高度随包围盒比例缩放
                    Point2d topRight = obb.Corners.OrderByDescending(p => p.X + p.Y).First();
                    double textHeight = Math.Max(2.5, Math.Max(obb.Width, obb.Height) * 0.05);
                    var text = new DBText
                    {
                        Position = new Point3d(topRight.X + TextOffset, topRight.Y + TextOffset, 0),
                        Height = textHeight,
                        TextString = $"长度{Math.Round(obb.Width)}*宽度{Math.Round(obb.Height)}",
                        ColorIndex = ObbColorIndex,
                        Layer = ObbLayerName,
                        TextStyleId = EnsureChineseTextStyle(tr, db),
                    };
                    modelSpace.AppendEntity(text);
                    tr.AddNewlyCreatedDBObject(text, true);

                    tr.Commit();
                }

                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static void EnsureLayer(Transaction tr, Database db, string layerName)
        {
            var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (layerTable.Has(layerName))
            {
                return;
            }

            layerTable.UpgradeOpen();
            var layer = new LayerTableRecord { Name = layerName };
            layerTable.Add(layer);
            tr.AddNewlyCreatedDBObject(layer, true);
        }

        /// <summary>确保存在支持中文的文本样式（SimSun 优先，回退 gbcbig.shx / txt.shx）。</summary>
        private static ObjectId EnsureChineseTextStyle(Transaction tr, Database db)
        {
            const string styleName = "OBB_Text_Style";
            var styleTable = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);

            if (styleTable.Has(styleName))
            {
                return styleTable[styleName];
            }

            styleTable.UpgradeOpen();
            var style = new TextStyleTableRecord { Name = styleName };

            try
            {
                style.FileName = "SimSun.ttf";
            }
            catch
            {
                try
                {
                    style.FileName = "gbcbig.shx";
                }
                catch
                {
                    style.FileName = "txt.shx";
                }
            }

            styleTable.Add(style);
            tr.AddNewlyCreatedDBObject(style, true);
            return style.Id;
        }

        #endregion

        #region 工具

        private static PromptSelectionResult? SafeSelect(Func<PromptSelectionResult> action)
        {
            try
            {
                return action();
            }
            catch
            {
                return null;
            }
        }

        private static bool HasSelection(PromptSelectionResult? result)
        {
            return result != null && result.Status == PromptStatus.OK && result.Value != null && result.Value.Count > 0;
        }

        private static Result Fail(string message) =>
            new Result { Success = false, Message = message };

        #endregion
    }
}
