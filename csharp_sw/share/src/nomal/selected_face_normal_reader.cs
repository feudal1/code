using System;
using System.Collections.Generic;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class SelectedFaceNormalSnapshot
    {
        public int SelectionIndex { get; set; }

        public string SurfaceType { get; set; } = "";

        public double AreaMm2 { get; set; }

        /// <summary>零件/模型文档坐标系下的单位法向 [x,y,z]。</summary>
        public double[] NormalModel { get; set; } = Array.Empty<double>();

        /// <summary>装配体全局坐标系法向；零件文档中与 <see cref="NormalModel"/> 相同。</summary>
        public double[] NormalAssembly { get; set; } = Array.Empty<double>();

        public string DominantNormalAxis { get; set; } = "";

        /// <summary>模型坐标系上面上的参考点，单位 mm。</summary>
        public double[] PointOnFaceModelMm { get; set; } = Array.Empty<double>();

        /// <summary>装配体坐标系参考点，单位 mm。</summary>
        public double[] PointOnFaceAssemblyMm { get; set; } = Array.Empty<double>();

        public string? ComponentName { get; set; }

        public string? ComponentPath { get; set; }
    }

    /// <summary>读取当前 SolidWorks 选择集中各面的法向与曲面类型。</summary>
    public static class SelectedFaceNormalReader
    {
        public static List<SelectedFaceNormalSnapshot> Collect(ISldWorks swApp, ModelDoc2 doc)
        {
            var rows = new List<SelectedFaceNormalSnapshot>();
            if (swApp == null || doc == null)
            {
                return rows;
            }

            var selMgr = doc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                return rows;
            }

            bool isAssembly = doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            int count = selMgr.GetSelectedObjectCount2(-1);

            for (int i = 1; i <= count; i++)
            {
                if (selMgr.GetSelectedObjectType3(i, -1) != (int)swSelectType_e.swSelFACES)
                {
                    continue;
                }

                if (selMgr.GetSelectedObject6(i, -1) is not Face2 face)
                {
                    continue;
                }

                Component2? comp = isAssembly
                    ? selMgr.GetSelectedObjectsComponent3(i, -1) as Component2
                    : null;

                if (!TryGetFaceNormalAndPoint(face, out double[] normalModel, out double[] pointModel))
                {
                    continue;
                }

                double[] normalAsm = isAssembly && comp != null
                    ? TransformVectorToAssembly(normalModel, comp, mathUtil)
                    : RoundNormal(normalModel);
                double[] pointAsmMm = isAssembly && comp != null
                    ? TransformPointToAssemblyMm(pointModel, comp, mathUtil)
                    : PointToMm(pointModel);

                rows.Add(new SelectedFaceNormalSnapshot
                {
                    SelectionIndex = i,
                    SurfaceType = SafeSurfaceType(face),
                    AreaMm2 = SafeFaceAreaMm2(face),
                    NormalModel = RoundNormal(normalModel),
                    NormalAssembly = normalAsm,
                    DominantNormalAxis = GetDominantNormalAxisLabel(normalAsm),
                    PointOnFaceModelMm = PointToMm(pointModel),
                    PointOnFaceAssemblyMm = pointAsmMm,
                    ComponentName = comp?.Name2?.Trim(),
                    ComponentPath = comp?.GetPathName()?.Trim()
                });
            }

            return rows;
        }

        public static string FormatSummary(IReadOnlyList<SelectedFaceNormalSnapshot> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return "未读取到选中面的法向信息";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"共 {rows.Count} 个面：");
            foreach (var row in rows)
            {
                sb.AppendLine($"— 选择 #{row.SelectionIndex} · {row.SurfaceType} · {row.AreaMm2} mm²");
                if (row.NormalModel.Length >= 3)
                {
                    sb.AppendLine(
                        $"  模型法向: ({row.NormalModel[0]:F4}, {row.NormalModel[1]:F4}, {row.NormalModel[2]:F4})");
                }

                if (row.NormalAssembly.Length >= 3)
                {
                    sb.AppendLine(
                        $"  装配法向: ({row.NormalAssembly[0]:F4}, {row.NormalAssembly[1]:F4}, {row.NormalAssembly[2]:F4}) · {row.DominantNormalAxis}");
                }
                if (!string.IsNullOrWhiteSpace(row.ComponentName))
                {
                    sb.AppendLine($"  零件实例: {row.ComponentName}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static bool TryGetFaceNormalAndPoint(
            Face2 face,
            out double[] normalModel,
            out double[] pointModel)
        {
            normalModel = Array.Empty<double>();
            pointModel = Array.Empty<double>();

            if (TryGetPlanarUnitNormal(face, out normalModel) && TryGetPlanarPoint(face, normalModel, out pointModel))
            {
                return true;
            }

            try
            {
                if (face.Normal is double[] n && n.Length >= 3)
                {
                    normalModel = Normalize3(new[] { n[0], n[1], n[2] });
                    if (TryGetFaceRepresentativePoint(face, out pointModel))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // fall through
            }

            if (!TryGetFaceRepresentativePoint(face, out pointModel))
            {
                return false;
            }

            double[]? evalNormal = TryGetSurfaceNormalAtPoint(face, pointModel);
            if (evalNormal == null || evalNormal.Length < 3)
            {
                return false;
            }

            normalModel = evalNormal;
            return true;
        }

        private static bool TryGetPlanarUnitNormal(Face2 face, out double[] n)
        {
            n = Array.Empty<double>();
            try
            {
                if (face.IGetSurface() is not Surface surf || !surf.IsPlane())
                {
                    return false;
                }

                if (surf.PlaneParams is not double[] ps || ps.Length < 3)
                {
                    return false;
                }

                n = Normalize3(new[] { ps[0], ps[1], ps[2] });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetPlanarPoint(Face2 face, double[] normal, out double[] pointOnPlane)
        {
            pointOnPlane = Array.Empty<double>();

            if (TryGetFaceRepresentativePoint(face, out pointOnPlane))
            {
                return true;
            }

            try
            {
                if (face.IGetSurface()?.PlaneParams is double[] ps && ps.Length >= 4)
                {
                    double d = ps[3];
                    pointOnPlane = new[] { normal[0] * d, normal[1] * d, normal[2] * d };
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static bool TryGetFaceRepresentativePoint(Face2 face, out double[] p)
        {
            p = Array.Empty<double>();
            double sx = 0;
            double sy = 0;
            double sz = 0;
            int count = 0;

            try
            {
                if (face.GetEdges() is not object[] edges)
                {
                    return false;
                }

                foreach (object edgeObj in edges)
                {
                    if (edgeObj is not Edge edge)
                    {
                        continue;
                    }

                    if (!TryGetEdgeEndPoints(edge, out double[] p0, out double[] p1))
                    {
                        continue;
                    }

                    sx += p0[0];
                    sy += p0[1];
                    sz += p0[2];
                    count++;
                    sx += p1[0];
                    sy += p1[1];
                    sz += p1[2];
                    count++;
                }
            }
            catch
            {
                return false;
            }

            if (count == 0)
            {
                return false;
            }

            p = new[] { sx / count, sy / count, sz / count };
            return true;
        }

        private static bool TryGetEdgeEndPoints(Edge edge, out double[] p0, out double[] p1)
        {
            p0 = Array.Empty<double>();
            p1 = Array.Empty<double>();
            try
            {
                if ((edge.GetStartVertex() as Vertex)?.GetPoint() is not double[] s || s.Length < 3)
                {
                    return false;
                }

                if ((edge.GetEndVertex() as Vertex)?.GetPoint() is not double[] e || e.Length < 3)
                {
                    return false;
                }

                p0 = new[] { s[0], s[1], s[2] };
                p1 = new[] { e[0], e[1], e[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double[]? TryGetSurfaceNormalAtPoint(Face2 face, double[] pointModel)
        {
            try
            {
                if (face.GetSurface() is not Surface surf)
                {
                    return null;
                }

                if (face.GetUVBounds() is not double[] uv || uv.Length < 4)
                {
                    return null;
                }

                double u = (uv[0] + uv[1]) * 0.5;
                double v = (uv[2] + uv[3]) * 0.5;
                if (surf.Evaluate(u, v, 1, 1) is not double[] eval || eval.Length < 6)
                {
                    return null;
                }

                return Normalize3(new[] { eval[3], eval[4], eval[5] });
            }
            catch
            {
                return null;
            }
        }

        private static double[] TransformPointToAssemblyMm(double[] pointModel, Component2 comp, MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                return PointToMm(pointModel);
            }

            try
            {
                if (mathUtil.CreatePoint(pointModel) is not MathPoint mp)
                {
                    return PointToMm(pointModel);
                }

                if (comp.Transform2 is MathTransform xform)
                {
                    mp = mp.MultiplyTransform(xform) as MathPoint;
                }

                if (mp?.ArrayData is not double[] data || data.Length < 3)
                {
                    return PointToMm(pointModel);
                }

                return new[]
                {
                    Math.Round(data[0] * 1000, 3),
                    Math.Round(data[1] * 1000, 3),
                    Math.Round(data[2] * 1000, 3)
                };
            }
            catch
            {
                return PointToMm(pointModel);
            }
        }

        private static double[] TransformVectorToAssembly(double[] vectorModel, Component2 comp, MathUtility? mathUtil)
        {
            double[] unit = Normalize3(vectorModel);
            if (mathUtil == null)
            {
                return unit;
            }

            try
            {
                if (mathUtil.CreateVector(unit) is not MathVector mv)
                {
                    return unit;
                }

                if (comp.Transform2 is MathTransform xform)
                {
                    mv = mv.MultiplyTransform(xform) as MathVector;
                }

                if (mv?.ArrayData is not double[] data || data.Length < 3)
                {
                    return unit;
                }

                return RoundNormal(data);
            }
            catch
            {
                return unit;
            }
        }

        private static double[] PointToMm(double[] pointModel) =>
            new[]
            {
                Math.Round(pointModel[0] * 1000, 3),
                Math.Round(pointModel[1] * 1000, 3),
                Math.Round(pointModel[2] * 1000, 3)
            };

        private static double[] RoundNormal(double[] n) =>
            new[]
            {
                Math.Round(n[0], 4),
                Math.Round(n[1], 4),
                Math.Round(n[2], 4)
            };

        private static double[] Normalize3(double[] v)
        {
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12)
            {
                return new[] { 0.0, 0.0, 0.0 };
            }

            return new[] { v[0] / len, v[1] / len, v[2] / len };
        }

        private static string GetDominantNormalAxisLabel(double[] normal)
        {
            if (normal.Length < 3)
            {
                return "";
            }

            double ax = Math.Abs(normal[0]);
            double ay = Math.Abs(normal[1]);
            double az = Math.Abs(normal[2]);
            if (ax >= ay && ax >= az)
            {
                return normal[0] >= 0 ? "+X" : "-X";
            }

            if (ay >= az)
            {
                return normal[1] >= 0 ? "+Y" : "-Y";
            }

            return normal[2] >= 0 ? "+Z" : "-Z";
        }

        private static double SafeFaceAreaMm2(Face2 face)
        {
            try
            {
                return Math.Round(face.GetArea() * 1_000_000, 2);
            }
            catch
            {
                return 0;
            }
        }

        private static string SafeSurfaceType(Face2 face)
        {
            try
            {
                if (face.GetSurface() is not Surface surf)
                {
                    return "";
                }

                if (surf.IsPlane())
                {
                    return "Plane";
                }

                if (surf.IsCylinder())
                {
                    return "Cylinder";
                }

                if (surf.IsCone())
                {
                    return "Cone";
                }

                if (surf.IsSphere())
                {
                    return "Sphere";
                }

                if (surf.IsTorus())
                {
                    return "Torus";
                }

                return "Surface";
            }
            catch
            {
                return "";
            }
        }
    }
}
