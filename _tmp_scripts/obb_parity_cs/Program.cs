using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// 与 cad_plugin/src/cad/obb_annotation.cs 中数学部分逐行对应（仅去除 AutoCAD 依赖）
public static class ObbMath
{
    public readonly struct Bounds
    {
        public Bounds(double minX, double maxX, double minY, double maxY)
        {
            MinX = minX; MaxX = maxX; MinY = minY; MaxY = maxY;
        }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinY { get; }
        public double MaxY { get; }
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double Area => Width * Height;
    }

    public sealed class Obb
    {
        public Point2d[] Corners = Array.Empty<Point2d>();
        public double Width;
        public double Height;
        public double Area;
        public double Angle;
        public Point2d Center;
    }

    public readonly struct Point2d : IEquatable<Point2d>
    {
        public Point2d(double x, double y) { X = x; Y = y; }
        public double X { get; }
        public double Y { get; }
        public double GetDistanceTo(Point2d p) => Math.Sqrt((X - p.X) * (X - p.X) + (Y - p.Y) * (Y - p.Y));
        public bool Equals(Point2d other) => X.Equals(other.X) && Y.Equals(other.Y);
        public override bool Equals(object? obj) => obj is Point2d p && Equals(p);
        public override int GetHashCode() => (X.GetHashCode() * 397) ^ Y.GetHashCode();
        public static bool operator ==(Point2d a, Point2d b) => a.Equals(b);
        public static bool operator !=(Point2d a, Point2d b) => !a.Equals(b);
    }

    private static Point2d RotatePoint(Point2d p, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        return new Point2d(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
    }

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

    private static double NormAngle(double angle)
    {
        angle %= 180.0;
        if (angle < 0)
        {
            angle += 180.0;
        }

        return angle;
    }

    public static Obb? ComputeObb(List<Point2d> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        var anglesToCheck = new HashSet<double>();
        for (int i = 0; i < 180; i += 2)
        {
            anglesToCheck.Add(i);
        }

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
}

public static class Program
{
    public static void Main(string[] args)
    {
        string path = args.Length > 0 ? args[0] : @"E:\code\code\_tmp_scripts\obb_parity_python.json";
        JObject data = JObject.Parse(File.ReadAllText(path));
        var pointsAll = data["points_all"]!.ToObject<List<List<double[]>>>()!;
        var results = data["results"]!.ToObject<List<JObject>>()!;

        double maxAreaDelta = 0, maxCornerDelta = 0, maxCenterDelta = 0;
        int mismatches = 0;
        for (int c = 0; c < pointsAll.Count; c++)
        {
            var pts = pointsAll[c].Select(a => new ObbMath.Point2d(a[0], a[1])).ToList();
            var obb = ObbMath.ComputeObb(pts)!;
            var expected = results[c];

            double pyArea = (double)expected["area"]!;
            double pyWidth = (double)expected["width"]!;
            double pyHeight = (double)expected["height"]!;
            double[] pyCenter = expected["center"]!.ToObject<double[]>()!;
            var pyCorners = expected["corners"]!.ToObject<List<double[]>>()!;

            double areaDelta = Math.Abs(obb.Area - pyArea);
            double centerDelta = Math.Abs(obb.Center.X - pyCenter[0]) + Math.Abs(obb.Center.Y - pyCenter[1]);

            // 角点按集合匹配（OBB 与 90° 旋转是同一矩形，角点顺序/宽高会互换，属合法等价结果）
            double cornerDelta = 0;
            foreach (var pc in pyCorners)
            {
                double d = double.MaxValue;
                foreach (var cc in obb.Corners)
                {
                    d = Math.Min(d, Math.Abs(cc.X - pc[0]) + Math.Abs(cc.Y - pc[1]));
                }
                cornerDelta = Math.Max(cornerDelta, d);
            }

            // 宽高按多重集匹配（90° 旋转时互换）
            double[] csWh = { obb.Width, obb.Height };
            double[] pyWh = { pyWidth, pyHeight };
            Array.Sort(csWh);
            Array.Sort(pyWh);
            double whDelta = Math.Max(Math.Abs(csWh[0] - pyWh[0]), Math.Abs(csWh[1] - pyWh[1]));

            maxAreaDelta = Math.Max(maxAreaDelta, areaDelta);
            maxCenterDelta = Math.Max(maxCenterDelta, centerDelta);
            maxCornerDelta = Math.Max(maxCornerDelta, cornerDelta);

            bool ok = areaDelta <= Math.Max(1e-4, pyArea * 1e-8)
                && centerDelta <= 1e-4
                && cornerDelta <= 1e-4
                && whDelta <= 1e-4;
            if (!ok)
            {
                mismatches++;
                if (mismatches <= 5)
                {
                    Console.WriteLine($"MISMATCH case {c}: area {obb.Area:F6} vs {pyArea:F6}, wh {csWh[0]:F6}/{csWh[1]:F6} vs {pyWh[0]:F6}/{pyWh[1]:F6}");
                }
            }
        }

        Console.WriteLine($"total={pointsAll.Count} mismatches={mismatches}");
        Console.WriteLine($"max area delta={maxAreaDelta:E2} center delta={maxCenterDelta:E2} corner delta={maxCornerDelta:E2}");
        Console.WriteLine(mismatches == 0 ? "PARITY OK" : "PARITY FAILED");
    }
}
