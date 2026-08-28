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
        }

        private sealed class SnapshotFile
        {
            public Record Meta { get; set; } = new Record();
            public List<VisualizeMateFacesService.FaceRow> Rows { get; set; } =
                new List<VisualizeMateFacesService.FaceRow>();
            public List<VisualizeMateFacesService.ComponentCloud> Backgrounds { get; set; } =
                new List<VisualizeMateFacesService.ComponentCloud>();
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
                string pngPath = Path.Combine(Root, id + ".png");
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
                    Summary = string.Join("；", result.Rows
                        .Select(r => $"{r.MateName} {r.MateType} {r.ComponentName} {r.EntityType}".Trim())
                        .Distinct()
                        .Take(8))
                };

                var snap = new SnapshotFile
                {
                    Meta = record,
                    Rows = result.Rows,
                    Backgrounds = result.BackgroundClouds ?? new List<VisualizeMateFacesService.ComponentCloud>()
                };
                File.WriteAllText(jsonPath, JsonConvert.SerializeObject(snap, Formatting.Indented));
                TryWritePreviewPng(result, pngPath);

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
                result.Rows = snap.Rows;
                result.BackgroundClouds = snap.Backgrounds ?? new List<VisualizeMateFacesService.ComponentCloud>();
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

        private static void TryWritePreviewPng(VisualizeMateFacesService.Result result, string pngPath)
        {
            const int width = 960;
            const int height = 640;
            const int legendW = 250;
            const int pad = 28;

            var faceProj = new List<(float Sx, float Sy, Color Color, int Size)>();
            var bgProj = new List<(float Sx, float Sy, Color Color, int Size)>();
            foreach (VisualizeMateFacesService.ComponentCloud cloud in result.BackgroundClouds
                         ?? new List<VisualizeMateFacesService.ComponentCloud>())
            {
                foreach (double[] p in cloud.Points ?? new List<double[]>())
                {
                    if (p == null || p.Length < 3)
                    {
                        continue;
                    }

                    Project(p[0], p[1], p[2], out float sx, out float sy);
                    bgProj.Add((sx, sy, Color.FromArgb(180, 148, 163, 184), 2));
                }
            }

            foreach (VisualizeMateFacesService.FaceRow row in result.Rows)
            {
                Color c = ParseHex(row.ColorHex);
                int size = string.Equals(row.EntityType, "顶点", StringComparison.Ordinal) ? 9 : 5;
                foreach (double[] p in row.Points ?? new List<double[]>())
                {
                    if (p == null || p.Length < 3)
                    {
                        continue;
                    }

                    Project(p[0], p[1], p[2], out float sx, out float sy);
                    faceProj.Add((sx, sy, c, size));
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

            List<(float Sx, float Sy, Color Color, int Size)> fitSrc =
                faceProj.Count > 0 ? faceProj : bgProj;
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

            foreach (var p in bgProj)
            {
                DrawDot(p);
            }

            foreach (var p in faceProj)
            {
                DrawDot(p);
            }

            using var legendFont = new Font(FontFamily.GenericSansSerif, 9f, FontStyle.Regular, GraphicsUnit.Point);
            using var titleFont = new Font(FontFamily.GenericSansSerif, 10f, FontStyle.Bold, GraphicsUnit.Point);
            using var textBrush = new SolidBrush(Color.FromArgb(60, 60, 70));
            float lx = width - legendW + 8;
            float ly = pad;
            g.DrawString("配合面", titleFont, textBrush, lx, ly);
            ly += 22;
            using (var bg = new SolidBrush(Color.FromArgb(148, 163, 184)))
            {
                g.FillEllipse(bg, lx, ly + 3, 10, 10);
            }

            g.DrawString("零件外形", legendFont, textBrush, lx + 16, ly);
            ly += 20;
            foreach (VisualizeMateFacesService.FaceRow row in result.Rows.Take(12))
            {
                using var sw = new SolidBrush(ParseHex(row.ColorHex));
                g.FillRectangle(sw, lx, ly + 3, 10, 10);
                string line = $"{row.MateName} {row.ComponentName} {row.EntityType}".Trim();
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
