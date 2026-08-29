using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 配合面点云历史：JSON + 2D PNG，目录默认 E:\my_data\mate_face_visuals。
    /// </summary>
    public static class MateFaceVisualHistoryStore
    {
        public const int KeepCount = 50;

        public static string Root => Path.Combine(DataPaths.Root, "mate_face_visuals");

        public sealed class PartPng
        {
            public string ComponentName { get; set; } = "";
            public string PreviewPng { get; set; } = "";
            public int FaceCount { get; set; }
        }

        public sealed class Record
        {
            public string Id { get; set; } = "";
            public string CreatedAt { get; set; } = "";
            public string Source { get; set; } = "";
            public string Keyword { get; set; } = "";
            public string AssemblyPath { get; set; } = "";
            public string PreviewPng { get; set; } = "";
            public string JsonPath { get; set; } = "";
            public int EntityCount { get; set; }
            public string Summary { get; set; } = "";
            public List<PartPng> PartPngs { get; set; } = new List<PartPng>();
        }

        private sealed class SnapshotFile
        {
            public Record Meta { get; set; } = new Record();
            public List<VisualizeMateFacesService.FaceRow> Rows { get; set; } =
                new List<VisualizeMateFacesService.FaceRow>();
            public List<VisualizeMateFacesService.ComponentCloud> Backgrounds { get; set; } =
                new List<VisualizeMateFacesService.ComponentCloud>();
            public List<VisualizeMateFacesService.MatePreview> MatePreviews { get; set; } =
                new List<VisualizeMateFacesService.MatePreview>();
        }

        public static Record? TrySave(VisualizeMateFacesService.Result result, string keyword, string source)
        {
            if (result == null || !result.Success || result.Rows == null || result.Rows.Count == 0)
            {
                return null;
            }

            try
            {
                Directory.CreateDirectory(Root);
                string id = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
                string jsonPath = Path.Combine(Root, id + ".json");
                bool hasNativePreview = !string.IsNullOrWhiteSpace(result.NativePreviewPng)
                    && File.Exists(result.NativePreviewPng);
                List<PartPng> partPngs = hasNativePreview
                    ? result.Rows.Select(r => (r.ComponentName ?? "").Trim())
                        .Where(n => n.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(n => new PartPng
                        {
                            ComponentName = n,
                            PreviewPng = result.NativePreviewPng,
                            FaceCount = result.Rows.Count(r => string.Equals(r.ComponentName, n, StringComparison.OrdinalIgnoreCase))
                        }).ToList()
                    : WritePartPngs(result, id, keyword ?? "");
                string pngPath = hasNativePreview
                    ? result.NativePreviewPng
                    : (partPngs.Count > 0 ? partPngs[0].PreviewPng : Path.Combine(Root, id + ".png"));
                var record = new Record
                {
                    Id = id,
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    Source = (source ?? "").Trim(),
                    Keyword = (keyword ?? "").Trim(),
                    AssemblyPath = result.DocumentPath ?? "",
                    PreviewPng = pngPath,
                    JsonPath = jsonPath,
                    EntityCount = result.Rows.Count,
                    PartPngs = partPngs,
                    Summary = string.Join("；", partPngs
                        .Select(p => $"{p.ComponentName} {p.FaceCount}面")
                        .Take(8))
                };

                var snap = new SnapshotFile
                {
                    Meta = record,
                    Rows = result.Rows,
                    Backgrounds = result.BackgroundClouds ?? new List<VisualizeMateFacesService.ComponentCloud>(),
                    MatePreviews = result.MatePreviews ?? new List<VisualizeMateFacesService.MatePreview>()
                };
                File.WriteAllText(jsonPath, JsonConvert.SerializeObject(snap, Formatting.Indented));

                List<Record> index = LoadIndex();
                index.Insert(0, record);
                Prune(index);
                WriteIndex(index);
                return record;
            }
            catch
            {
                return null;
            }
        }

        public static List<Record> List(string? keyword, int limit)
        {
            string kw = (keyword ?? "").Trim();
            int take = limit <= 0 ? 40 : Math.Min(limit, 200);
            IEnumerable<Record> q = LoadIndex();
            if (kw.Length > 0)
            {
                q = q.Where(r =>
                    (r.Keyword ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.Summary ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.Source ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.Id ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return q.Take(take).ToList();
        }

        public static bool TryLoad(string id, out VisualizeMateFacesService.Result result, out Record? meta)
        {
            result = new VisualizeMateFacesService.Result();
            meta = null;
            string key = (id ?? "").Trim();
            if (key.Length == 0)
            {
                result.Message = "id 不能为空";
                return false;
            }

            string jsonPath = Path.Combine(Root, key + ".json");
            if (!File.Exists(jsonPath))
            {
                Record? hit = LoadIndex().FirstOrDefault(r =>
                    string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase));
                if (hit != null && File.Exists(hit.JsonPath))
                {
                    jsonPath = hit.JsonPath;
                }
                else
                {
                    result.Message = $"没有这条配合面历史：{key}";
                    return false;
                }
            }

            try
            {
                SnapshotFile? snap = JsonConvert.DeserializeObject<SnapshotFile>(File.ReadAllText(jsonPath));
                if (snap == null || snap.Rows == null || snap.Rows.Count == 0)
                {
                    result.Message = "历史文件为空";
                    return false;
                }

                meta = snap.Meta ?? new Record { Id = key };
                result.Success = true;
                result.DocumentPath = meta.AssemblyPath ?? "";
                result.HistoryId = meta.Id;
                result.PreviewPng = meta.PreviewPng ?? "";
                result.Source = meta.Source ?? "";
                result.PartPngs = meta.PartPngs ?? new List<PartPng>();
                result.Rows = snap.Rows;
                result.BackgroundClouds = snap.Backgrounds ?? new List<VisualizeMateFacesService.ComponentCloud>();
                result.MatePreviews = snap.MatePreviews ?? new List<VisualizeMateFacesService.MatePreview>();
                result.Message =
                    $"历史 {meta.CreatedAt} · {meta.Source} · {meta.Keyword} · {result.Rows.Count} 个实体";
                return true;
            }
            catch (Exception ex)
            {
                result.Message = "读取历史失败：" + ex.Message;
                return false;
            }
        }

        private static List<Record> LoadIndex()
        {
            string path = Path.Combine(Root, "index.json");
            try
            {
                if (File.Exists(path))
                {
                    List<Record>? rows = JsonConvert.DeserializeObject<List<Record>>(File.ReadAllText(path));
                    if (rows != null)
                    {
                        return rows;
                    }
                }
            }
            catch
            {
                // rebuild below
            }

            var rebuilt = new List<Record>();
            try
            {
                if (!Directory.Exists(Root))
                {
                    return rebuilt;
                }

                foreach (string file in Directory.GetFiles(Root, "*.json"))
                {
                    if (string.Equals(Path.GetFileName(file), "index.json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        SnapshotFile? snap = JsonConvert.DeserializeObject<SnapshotFile>(File.ReadAllText(file));
                        if (snap?.Meta != null && !string.IsNullOrEmpty(snap.Meta.Id))
                        {
                            rebuilt.Add(snap.Meta);
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }
            catch
            {
                return rebuilt;
            }

            return rebuilt
                .OrderByDescending(r => r.Id, StringComparer.Ordinal)
                .ToList();
        }

        private static void WriteIndex(List<Record> index)
        {
            File.WriteAllText(
                Path.Combine(Root, "index.json"),
                JsonConvert.SerializeObject(index, Formatting.Indented));
        }

        private static void Prune(List<Record> index)
        {
            if (index.Count <= KeepCount)
            {
                return;
            }

            List<Record> drop = index.Skip(KeepCount).ToList();
            index.RemoveRange(KeepCount, index.Count - KeepCount);
            foreach (Record rec in drop)
            {
                TryDelete(rec.JsonPath);
                TryDelete(rec.PreviewPng);
                if (rec.PartPngs != null)
                {
                    foreach (PartPng part in rec.PartPngs)
                    {
                        TryDelete(part.PreviewPng);
                    }
                }

                try
                {
                    if (!string.IsNullOrEmpty(rec.Id))
                    {
                        foreach (string extra in Directory.GetFiles(Root, rec.Id + "__*.png"))
                        {
                            TryDelete(extra);
                        }
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // ignore
            }
        }

        private static List<PartPng> WritePartPngs(
            VisualizeMateFacesService.Result result,
            string id,
            string keyword)
        {
            var partPngs = new List<PartPng>();
            var names = result.Rows
                .Select(r => (r.ComponentName ?? "").Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            names.Sort((a, b) =>
            {
                int ah = keyword.Length > 0 && a.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
                int bh = keyword.Length > 0 && b.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
                if (ah != bh)
                {
                    return ah.CompareTo(bh);
                }

                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });

            int index = 0;
            foreach (string name in names)
            {
                List<VisualizeMateFacesService.FaceRow> rows = result.Rows
                    .Where(r => string.Equals(r.ComponentName, name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                VisualizeMateFacesService.ComponentCloud? bg =
                    (result.BackgroundClouds ?? new List<VisualizeMateFacesService.ComponentCloud>())
                    .FirstOrDefault(c => string.Equals(c.ComponentName, name, StringComparison.OrdinalIgnoreCase));
                string pngPath = Path.Combine(Root, $"{id}__{index}_{SafeFileName(name)}.png");
                WriteOnePartPng(name, rows, bg, pngPath);
                partPngs.Add(new PartPng
                {
                    ComponentName = name,
                    PreviewPng = pngPath,
                    FaceCount = rows.Count
                });
                index++;
            }

            return partPngs;
        }

        private static string SafeFileName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            var chars = (name ?? "part").Select(c => bad.Contains(c) ? '_' : c).ToArray();
            string s = new string(chars).Trim();
            if (s.Length == 0)
            {
                return "part";
            }

            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        private static void WriteOnePartPng(
            string partName,
            List<VisualizeMateFacesService.FaceRow> rows,
            VisualizeMateFacesService.ComponentCloud? background,
            string pngPath)
        {
            const int width = 960;
            const int height = 640;
            const int legendW = 250;
            const int pad = 28;

            var faceProj = new List<(float Sx, float Sy, Color Color, int Size)>();
            var bgProj = new List<(float Sx, float Sy, Color Color, int Size)>();
            foreach (double[] p in background?.Points ?? new List<double[]>())
            {
                if (p == null || p.Length < 3)
                {
                    continue;
                }

                Project(p[0], p[1], p[2], out float sx, out float sy);
                bgProj.Add((sx, sy, Color.FromArgb(180, 148, 163, 184), 2));
            }

            foreach (double[] p in background?.MeshVertices ?? new List<double[]>())
            {
                if (p == null || p.Length < 3)
                {
                    continue;
                }

                Project(p[0], p[1], p[2], out float sx, out float sy);
                bgProj.Add((sx, sy, Color.FromArgb(160, 148, 163, 184), 2));
            }

            foreach (VisualizeMateFacesService.FaceRow row in rows)
            {
                Color c = ParseHex(row.ColorHex);
                int size = string.Equals(row.EntityType, "顶点", StringComparison.Ordinal) ? 9 : 5;
                foreach (double[] p in row.MeshVertices ?? new List<double[]>())
                {
                    if (p == null || p.Length < 3) continue;
                    Project(p[0], p[1], p[2], out float sx, out float sy);
                    faceProj.Add((sx, sy, c, size));
                }

                foreach (VisualizeMateFacesService.LoopRow loop in row.Loops ?? new List<VisualizeMateFacesService.LoopRow>())
                {
                    foreach (double[] p in loop.Points ?? new List<double[]>())
                    {
                        if (p == null || p.Length < 3) continue;
                        Project(p[0], p[1], p[2], out float sx, out float sy);
                        faceProj.Add((sx, sy, c, size));
                    }
                }

                if ((row.MeshVertices == null || row.MeshVertices.Count == 0)
                    && (row.Loops == null || row.Loops.Count == 0))
                {
                    foreach (double[] p in row.Points ?? new List<double[]>())
                    {
                        if (p == null || p.Length < 3) continue;
                        Project(p[0], p[1], p[2], out float sx, out float sy);
                        faceProj.Add((sx, sy, c, size));
                    }
                }
            }

            using var bmp = new Bitmap(width, height);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            if (faceProj.Count == 0 && bgProj.Count == 0)
            {
                bmp.Save(pngPath, ImageFormat.Png);
                return;
            }

            var fitSrc = new List<(float Sx, float Sy, Color Color, int Size)>();
            fitSrc.AddRange(faceProj);
            fitSrc.AddRange(bgProj);
            float minX = fitSrc.Min(p => p.Sx);
            float minY = fitSrc.Min(p => p.Sy);
            float maxX = fitSrc.Max(p => p.Sx);
            float maxY = fitSrc.Max(p => p.Sy);
            float padBox = Math.Max(8f, Math.Max(maxX - minX, maxY - minY) * 0.18f);
            minX -= padBox;
            minY -= padBox;
            maxX += padBox;
            maxY += padBox;

            float spanX = Math.Max(1f, maxX - minX);
            float spanY = Math.Max(1f, maxY - minY);
            int plotW = width - legendW - pad * 2;
            int plotH = height - pad * 2;
            float scale = Math.Min(plotW / spanX, plotH / spanY) * 0.92f;
            float ox = pad + (plotW - spanX * scale) / 2f;
            float oy = pad + (plotH - spanY * scale) / 2f;

            void DrawDot((float Sx, float Sy, Color Color, int Size) p)
            {
                if (p.Sx < minX || p.Sx > maxX || p.Sy < minY || p.Sy > maxY)
                {
                    return;
                }

                float px = ox + (p.Sx - minX) * scale;
                float py = oy + (maxY - p.Sy) * scale;
                using var brush = new SolidBrush(p.Color);
                g.FillEllipse(brush, px - p.Size / 2f, py - p.Size / 2f, p.Size, p.Size);
            }

            bool bgHasMesh = background?.MeshIndices != null && background.MeshIndices.Count >= 3;

            float MapX(float sx) => ox + (sx - minX) * scale;
            float MapY(float sy) => oy + (maxY - sy) * scale;

            if (!bgHasMesh && background?.BodyPointGroups != null)
            {
                using var bodyPen = new Pen(Color.FromArgb(125, 71, 85, 105), 1.05f);
                foreach (List<double[]> group in background.BodyPointGroups)
                {
                    var mapped = new List<PointF>();
                    foreach (double[] p in group)
                    {
                        if (p == null || p.Length < 3) continue;
                        Project(p[0], p[1], p[2], out float sx, out float sy);
                        mapped.Add(new PointF(MapX(sx), MapY(sy)));
                    }
                    if (mapped.Count < 2) continue;
                    float cx = mapped.Average(p => p.X);
                    float cy = mapped.Average(p => p.Y);
                    PointF[] ordered = mapped.OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx)).ToArray();
                    if (ordered.Length == 2) g.DrawLine(bodyPen, ordered[0], ordered[1]);
                    else g.DrawPolygon(bodyPen, ordered);
                }
            }
            if (!bgHasMesh)
            {
                foreach (var p in bgProj) DrawDot(p);
            }

            var tris = new List<(float Depth, PointF A, PointF B, PointF C, Color Color)>();
            void AddMesh(
                List<double[]> verts,
                List<int> idx,
                Color c)
            {
                if (verts.Count < 3 || idx.Count < 3)
                {
                    return;
                }

                for (int i = 0; i + 2 < idx.Count; i += 3)
                {
                    double[]? pa = idx[i] >= 0 && idx[i] < verts.Count ? verts[idx[i]] : null;
                    double[]? pb = idx[i + 1] >= 0 && idx[i + 1] < verts.Count ? verts[idx[i + 1]] : null;
                    double[]? pc = idx[i + 2] >= 0 && idx[i + 2] < verts.Count ? verts[idx[i + 2]] : null;
                    if (pa == null || pb == null || pc == null || pa.Length < 3 || pb.Length < 3 || pc.Length < 3)
                    {
                        continue;
                    }

                    Project(pa[0], pa[1], pa[2], out float ax, out float ay);
                    Project(pb[0], pb[1], pb[2], out float bx, out float by);
                    Project(pc[0], pc[1], pc[2], out float cx, out float cy);
                    tris.Add((
                        (ay + by + cy) / 3f,
                        new PointF(MapX(ax), MapY(ay)),
                        new PointF(MapX(bx), MapY(by)),
                        new PointF(MapX(cx), MapY(cy)),
                        c));
                }
            }

            if (bgHasMesh)
            {
                AddMesh(
                    background!.MeshVertices ?? new List<double[]>(),
                    background.MeshIndices ?? new List<int>(),
                    Color.FromArgb(110, 148, 163, 184));
            }

            foreach (VisualizeMateFacesService.FaceRow row in rows)
            {
                AddMesh(
                    row.MeshVertices ?? new List<double[]>(),
                    row.MeshIndices ?? new List<int>(),
                    ParseHex(row.ColorHex));
            }

            tris.Sort((a, b) => a.Depth.CompareTo(b.Depth));
            foreach (var tri in tris)
            {
                using var brush = new SolidBrush(Color.FromArgb(175, tri.Color));
                g.FillPolygon(brush, new[] { tri.A, tri.B, tri.C });
            }

            using (var edgePen = new Pen(Color.FromArgb(220, 15, 23, 42), 1.35f))
            using (var holePen = new Pen(Color.FromArgb(180, 51, 65, 85), 1f))
            {
                edgePen.LineJoin = LineJoin.Round;
                holePen.LineJoin = LineJoin.Round;
                foreach (VisualizeMateFacesService.FaceRow row in rows)
                {
                    foreach (VisualizeMateFacesService.LoopRow loop in row.Loops ?? new List<VisualizeMateFacesService.LoopRow>())
                    {
                        List<double[]> pts = loop.Points ?? new List<double[]>();
                        if (pts.Count < 2) continue;
                        var mapped = new List<PointF>();
                        foreach (double[] p in pts)
                        {
                            if (p == null || p.Length < 3) continue;
                            Project(p[0], p[1], p[2], out float sx, out float sy);
                            mapped.Add(new PointF(MapX(sx), MapY(sy)));
                        }

                        if (mapped.Count < 2) continue;
                        g.DrawLines(loop.IsOuter ? edgePen : holePen, mapped.ToArray());
                    }
                }
            }

            foreach (VisualizeMateFacesService.FaceRow row in rows)
            {
                bool hasMesh = row.MeshIndices != null && row.MeshIndices.Count >= 3;
                bool hasLoop = row.Loops != null && row.Loops.Any(l => l.Points != null && l.Points.Count >= 2);
                if (hasMesh || hasLoop)
                {
                    continue;
                }

                Color c = ParseHex(row.ColorHex);
                int size = string.Equals(row.EntityType, "顶点", StringComparison.Ordinal) ? 9 : 5;
                foreach (double[] p in row.Points ?? new List<double[]>())
                {
                    if (p == null || p.Length < 3) continue;
                    Project(p[0], p[1], p[2], out float sx, out float sy);
                    DrawDot((sx, sy, c, size));
                }
            }

            using var legendFont = new Font(FontFamily.GenericSansSerif, 9f, FontStyle.Regular, GraphicsUnit.Point);
            using var titleFont = new Font(FontFamily.GenericSansSerif, 10f, FontStyle.Bold, GraphicsUnit.Point);
            using var textBrush = new SolidBrush(Color.FromArgb(60, 60, 70));
            float lx = width - legendW + 8;
            float ly = pad;
            string title = partName;
            if (title.Length > 22)
            {
                title = title.Substring(0, 21) + "…";
            }

            g.DrawString(title, titleFont, textBrush, lx, ly);
            ly += 22;
            using (var bg = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.FillEllipse(bg, lx, ly + 3, 10, 10);
            }

            g.DrawString("零件外形", legendFont, textBrush, lx + 16, ly);
            ly += 20;
            foreach (VisualizeMateFacesService.FaceRow row in rows.Take(12))
            {
                using var sw = new SolidBrush(ParseHex(row.ColorHex));
                g.FillRectangle(sw, lx, ly + 3, 10, 10);
                string line = $"{row.EntityType} {row.MateType} {row.MateName}".Trim();
                if (line.Length > 28)
                {
                    line = line.Substring(0, 27) + "…";
                }

                g.DrawString(line, legendFont, textBrush, lx + 16, ly);
                ly += 18;
            }

            bmp.Save(pngPath, ImageFormat.Png);
        }

        private static void Project(double x, double y, double z, out float sx, out float sy)
        {
            sx = (float)(x - y);
            sy = (float)(-z + (x + y) * 0.35);
        }

        private static Color ParseHex(string hex)
        {
            string h = (hex ?? "").Trim().TrimStart('#');
            if (h.Length == 6
                && int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            {
                return Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            }

            return Color.SteelBlue;
        }
    }
}
