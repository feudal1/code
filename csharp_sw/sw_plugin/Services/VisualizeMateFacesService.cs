using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 采样当前装配体配合实体点云，供 TS 页面着色预览（不改 SolidWorks 显示颜色）。
    /// </summary>
    public static class VisualizeMateFacesService
    {
        public sealed class FaceRow
        {
            public string MateName { get; set; } = "";
            public string MateType { get; set; } = "";
            public string ComponentName { get; set; } = "";
            public string ComponentPath { get; set; } = "";
            public string EntityType { get; set; } = "";
            public string ColorHex { get; set; } = "";
            public int PointCount { get; set; }
            public List<double[]> Points { get; set; } = new List<double[]>();
        }

        public sealed class ComponentCloud
        {
            public string ComponentName { get; set; } = "";
            public string ComponentPath { get; set; } = "";
            public List<double[]> Points { get; set; } = new List<double[]>();
        }

        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string DocumentPath { get; set; } = "";
            public string Source { get; set; } = "";
            public string HistoryId { get; set; } = "";
            public string PreviewPng { get; set; } = "";
            public List<FaceRow> Rows { get; set; } = new List<FaceRow>();
            public List<ComponentCloud> BackgroundClouds { get; set; } = new List<ComponentCloud>();
        }

        private static readonly string[] Palette =
        {
            "#2563eb",
            "#ea580c",
            "#16a34a",
            "#9333ea",
            "#dc2626",
            "#0891b2",
            "#ca8a04",
            "#db2777",
        };

        public static Result TryVisualize(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source = "visualize_mate_faces")
        {
            var result = new Result();
            if (swApp == null || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                result.Message = "请先打开装配体";
                return result;
            }

            string kw = (keyword ?? "").Trim();
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents =
                CollectMateEntities(assemblyModel, kw);
            if (ents.Count == 0)
            {
                result.Message = string.IsNullOrEmpty(kw)
                    ? "当前装配体没有可采样的配合实体"
                    : $"没有找到名称含「{kw}」的配合实体";
                return result;
            }

            return BuildAndSave(swApp, assemblyModel, kw, source, ents);
        }

        /// <summary>
        /// 对即将 AddMate 的实体采样并写入历史（用于错层前核对拟用面）。
        /// </summary>
        public static Result TryVisualizeEntities(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents)
        {
            var result = new Result();
            if (swApp == null || assemblyModel == null || ents == null || ents.Count == 0)
            {
                result.Message = "没有可预览的配合实体";
                return result;
            }

            return BuildAndSave(swApp, assemblyModel, keyword ?? "", source ?? "preview", ents);
        }

        private static Result BuildAndSave(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents)
        {
            var result = new Result();
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            result.DocumentPath = assemblyModel.GetPathName()?.Trim() ?? "";
            result.Source = (source ?? "").Trim();
            int colorIdx = 0;
            var seenComp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string mateName, int mateType, Component2 comp, object reference, int refType) in ents)
            {
                string hex = Palette[colorIdx % Palette.Length];
                colorIdx++;
                Face2? face = reference as Face2;
                if (face == null && reference != null)
                {
                    try { face = comp.GetCorresponding(reference) as Face2; } catch { face = null; }
                }

                List<double[]> points = SampleEntity(reference, face, comp, mathUtil);
                result.Rows.Add(new FaceRow
                {
                    MateName = mateName,
                    MateType = MateTypeName(mateType),
                    ComponentName = ShortName(comp),
                    ComponentPath = SafePath(comp),
                    EntityType = face != null ? "面" : DescribeEntity(reference, refType),
                    ColorHex = hex,
                    Points = points,
                    PointCount = points.Count
                });

                string key = NameKey(comp);
                if (seenComp.Add(key))
                {
                    List<double[]> bodyPts = SampleComponentBody(comp, mathUtil);
                    if (bodyPts.Count > 0)
                    {
                        result.BackgroundClouds.Add(new ComponentCloud
                        {
                            ComponentName = ShortName(comp),
                            ComponentPath = SafePath(comp),
                            Points = bodyPts
                        });
                    }
                }
            }

            result.Success = result.Rows.Count > 0;
            result.Message =
                $"已采样 {result.Rows.Count} 个配合实体、{result.BackgroundClouds.Count} 个零件外形（仅点云，不改 SW 颜色）";
            if (!result.Success)
            {
                result.Message = "采样结果为空";
                return result;
            }

            MateFaceVisualHistoryStore.Record? saved =
                MateFaceVisualHistoryStore.TrySave(result, keyword, result.Source);
            if (saved != null)
            {
                result.HistoryId = saved.Id;
                result.PreviewPng = saved.PreviewPng;
                result.Message += $"；已存历史 {saved.Id}";
            }

            return result;
        }

        private static List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)>
            CollectMateEntities(ModelDoc2 assemblyDoc, string keyword)
        {
            var result = new List<(string, int, Component2, object, int)>();
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; } catch { feat = null; }
            while (feat != null)
            {
                CollectMateRecursive(feat, keyword, result);
                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; } catch { next = null; }
                feat = next;
            }

            return result;
        }

        private static void CollectMateRecursive(
            Feature feat,
            string keyword,
            List<(string, int, Component2, object, int)> result)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2 mate)
                {
                    ReadMateEntities(feat, mate, keyword, result);
                }
            }
            catch
            {
                // skip
            }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; } catch { sub = null; }
            while (sub != null)
            {
                CollectMateRecursive(sub, keyword, result);
                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; } catch { next = null; }
                sub = next;
            }
        }

        private static void ReadMateEntities(
            Feature feat,
            Mate2 mate,
            string keyword,
            List<(string, int, Component2, object, int)> result)
        {
            int count;
            try { count = mate.GetMateEntityCount(); } catch { return; }

            var ents = new List<(Component2 Comp, object Reference, int RefType)>();
            bool keywordHit = string.IsNullOrEmpty(keyword);
            for (int i = 0; i < count; i++)
            {
                MateEntity2? entity = null;
                try { entity = mate.MateEntity(i) as MateEntity2; } catch { continue; }
                if (entity == null) continue;
                Component2? comp = null;
                object? reference = null;
                int refType = 0;
                try { comp = entity.ReferenceComponent as Component2; } catch { }
                try { reference = entity.Reference; } catch { }
                try { refType = entity.ReferenceType; } catch { }
                if (comp == null || reference == null) continue;
                string name = comp.Name2?.Trim() ?? "";
                if (!string.IsNullOrEmpty(keyword)
                    && name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    keywordHit = true;
                }

                ents.Add((comp, reference, refType));
            }

            if (!keywordHit || ents.Count == 0)
            {
                return;
            }

            int mateType = 0;
            try { mateType = mate.Type; } catch { }
            string mateName = feat.Name?.Trim() ?? "";
            foreach ((Component2 comp, object reference, int refType) in ents)
            {
                result.Add((mateName, mateType, comp, reference, refType));
            }
        }

        private static List<double[]> SampleEntity(
            object reference,
            Face2? face,
            Component2 comp,
            MathUtility? mathUtil)
        {
            if (face != null)
            {
                return SampleFace(face, comp, mathUtil);
            }

            if (reference is Vertex v)
            {
                if (TryVertexPoint(v, comp, mathUtil, out double[] p))
                {
                    return new List<double[]> { p };
                }
            }

            if (reference is Edge edge)
            {
                return SampleEdge(edge, comp, mathUtil);
            }

            return new List<double[]>();
        }

        private static List<double[]> SampleFace(Face2 face, Component2 comp, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            try
            {
                double[]? uv = face.GetUVBounds() as double[];
                Surface? surf = face.GetSurface() as Surface;
                if (surf == null || uv == null || uv.Length < 4)
                {
                    return points;
                }

                const int grid = 7;
                for (int iu = 0; iu < grid; iu++)
                {
                    double u = uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        double v = uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                        double[]? eval = surf.Evaluate(u, v, 0, 0) as double[];
                        if (eval == null || eval.Length < 3)
                        {
                            continue;
                        }

                        points.Add(ToAssemblyMm(eval[0], eval[1], eval[2], comp, mathUtil));
                    }
                }
            }
            catch
            {
                // ignore
            }

            return points;
        }

        private static List<double[]> SampleEdge(Edge edge, Component2 comp, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            try
            {
                Curve? curve = edge.GetCurve() as Curve;
                if (curve == null)
                {
                    return points;
                }

                double start = 0;
                double end = 1;
                try
                {
                    double[] bounds = (double[])edge.GetCurveParams2();
                    if (bounds != null && bounds.Length >= 2)
                    {
                        start = bounds[0];
                        end = bounds[1];
                    }
                }
                catch
                {
                    // 0..1
                }

                const int samples = 10;
                for (int i = 0; i < samples; i++)
                {
                    double t = start + (end - start) * i / (samples - 1);
                    if (curve.Evaluate(t) is not double[] eval || eval.Length < 3)
                    {
                        continue;
                    }

                    points.Add(ToAssemblyMm(eval[0], eval[1], eval[2], comp, mathUtil));
                }
            }
            catch
            {
                // ignore
            }

            return points;
        }

        private static bool TryVertexPoint(Vertex v, Component2 comp, MathUtility? mathUtil, out double[] pt)
        {
            pt = new double[3];
            try
            {
                double[] raw = (double[])v.GetPoint();
                if (raw == null || raw.Length < 3)
                {
                    return false;
                }

                pt = ToAssemblyMm(raw[0], raw[1], raw[2], comp, mathUtil);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double[] ToAssemblyMm(
            double x,
            double y,
            double z,
            Component2? comp,
            MathUtility? mathUtil)
        {
            if (mathUtil == null || comp == null)
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }

            try
            {
                if (mathUtil.CreatePoint(new[] { x, y, z }) is not MathPoint mp)
                {
                    return new[] { x * 1000, y * 1000, z * 1000 };
                }

                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf != null)
                {
                    mp = mp.MultiplyTransform(xf) as MathPoint ?? mp;
                }

                double[] data = (double[])mp.ArrayData;
                return new[] { data[0] * 1000, data[1] * 1000, data[2] * 1000 };
            }
            catch
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }
        }

        private static List<double[]> SampleComponentBody(Component2 root, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            var comps = new List<Component2> { root };
            try
            {
                object[]? children = root.GetChildren() as object[];
                if (children != null)
                {
                    foreach (object c in children)
                    {
                        if (c is Component2 child)
                        {
                            comps.Add(child);
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            foreach (Component2 comp in comps)
            {
                object[]? bodies = null;
                try { bodies = comp.GetBodies3((int)swBodyType_e.swSolidBody, out _) as object[]; }
                catch { bodies = null; }
                if (bodies == null) continue;
                foreach (object b in bodies)
                {
                    if (b is not Body2 body) continue;
                    object[]? verts = null;
                    try { verts = body.GetVertices() as object[]; } catch { verts = null; }
                    if (verts == null) continue;
                    int step = verts.Length > 400 ? Math.Max(1, verts.Length / 400) : 1;
                    for (int i = 0; i < verts.Length; i += step)
                    {
                        if (verts[i] is not Vertex v) continue;
                        if (TryVertexPoint(v, comp, mathUtil, out double[] p))
                        {
                            points.Add(p);
                        }
                    }
                }
            }

            return points;
        }

        private static string NameKey(Component2 comp)
        {
            try
            {
                string n = comp.Name2?.Trim() ?? "";
                if (n.Length > 0) return n;
            }
            catch { }

            try { return "id:" + comp.GetID(); } catch { return ""; }
        }

        private static string DescribeEntity(object reference, int refType)
        {
            if (reference is Face2) return "面";
            if (reference is Edge) return "边";
            if (reference is Vertex) return "顶点";
            try
            {
                return ((swSelectType_e)refType).ToString();
            }
            catch
            {
                return "实体";
            }
        }

        private static string MateTypeName(int mateType)
        {
            try
            {
                return ((swMateType_e)mateType).ToString().Replace("swMate", "");
            }
            catch
            {
                return mateType.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string ShortName(Component2 comp)
        {
            string n = comp.Name2?.Trim() ?? "";
            int slash = n.LastIndexOf('/');
            return slash >= 0 && slash < n.Length - 1 ? n.Substring(slash + 1) : n;
        }

        private static string SafePath(Component2 comp)
        {
            try { return comp.GetPathName()?.Trim() ?? ""; } catch { return ""; }
        }
    }
}
