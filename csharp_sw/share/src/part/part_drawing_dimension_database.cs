using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class PartDrawingDimensionRecord
    {
        public long Id { get; set; }
        public string PartName { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string? DrwPath { get; set; }
        public string Category { get; set; } = "";
        public string SpecDimension { get; set; } = "";
        public string UnfoldedDimension { get; set; } = "";
        public int? SurfaceArea { get; set; }
        public byte[]? ThumbnailPng { get; set; }
        public string Source { get; set; } = "";
        public string CreatedAt { get; set; } = "";
    }

    /// <summary>
    /// 出图时记录的零件规格尺寸、展开尺寸、表面积（与 BOM 列逻辑同源）。
    /// 默认库：<c>E:\my_data\part_drawing_dimensions.db</c>。
    /// </summary>
    public class PartDrawingDimensionDatabase
    {
        public static readonly string DefaultDbPath = @"E:\my_data\part_drawing_dimensions.db";

        private readonly string _connectionString;

        public PartDrawingDimensionDatabase(string? dbPath = null)
        {
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;";
            InitializeDatabase();
            UpgradeDatabase();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS part_drawing_dimensions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    drw_path TEXT,
                    category TEXT,
                    spec_dimension TEXT,
                    unfolded_dimension TEXT,
                    surface_area INTEGER,
                    thumbnail_png BLOB,
                    source TEXT,
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_pdd_file_path ON part_drawing_dimensions(file_path);
                CREATE INDEX IF NOT EXISTS idx_pdd_part_name ON part_drawing_dimensions(part_name);
                CREATE INDEX IF NOT EXISTS idx_pdd_created_at ON part_drawing_dimensions(created_at);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        private void UpgradeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var check = new SQLiteCommand(
                "SELECT COUNT(*) FROM pragma_table_info('part_drawing_dimensions') WHERE name = 'thumbnail_png'",
                connection);
            object? count = check.ExecuteScalar();
            if (count == null || Convert.ToInt32(count) > 0)
            {
                return;
            }

            using var alter = new SQLiteCommand(
                "ALTER TABLE part_drawing_dimensions ADD COLUMN thumbnail_png BLOB",
                connection);
            alter.ExecuteNonQuery();
        }

        public long Insert(PartDrawingDimensionRecord record)
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                INSERT INTO part_drawing_dimensions
                    (part_name, file_path, drw_path, category, spec_dimension, unfolded_dimension, surface_area, thumbnail_png, source, created_at)
                VALUES
                    (@part_name, @file_path, @drw_path, @category, @spec_dimension, @unfolded_dimension, @surface_area, @thumbnail_png, @source, @created_at);
                SELECT last_insert_rowid();";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@part_name", record.PartName ?? "");
            cmd.Parameters.AddWithValue("@file_path", record.FilePath ?? "");
            cmd.Parameters.AddWithValue("@drw_path", (object?)record.DrwPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@category", record.Category ?? "");
            cmd.Parameters.AddWithValue("@spec_dimension", record.SpecDimension ?? "");
            cmd.Parameters.AddWithValue("@unfolded_dimension", record.UnfoldedDimension ?? "");
            cmd.Parameters.AddWithValue("@surface_area", record.SurfaceArea.HasValue ? (object)record.SurfaceArea.Value : DBNull.Value);
            if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
            {
                cmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = record.ThumbnailPng;
            }
            else
            {
                cmd.Parameters.AddWithValue("@thumbnail_png", DBNull.Value);
            }
            cmd.Parameters.AddWithValue("@source", record.Source ?? "");
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.CreatedAt);
            object? rowId = cmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        /// <summary>按出图时间倒序查询历史记录（供 TS 页面 / 命令桥）。</summary>
        public List<PartDrawingDimensionRecord> QueryRecent(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            string sql = @"
                SELECT id, part_name, file_path, drw_path, category, spec_dimension,
                       unfolded_dimension, surface_area, source, created_at
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR file_path LIKE @q COLLATE NOCASE
                   OR category LIKE @q COLLATE NOCASE
                   OR spec_dimension LIKE @q COLLATE NOCASE
                   OR unfolded_dimension LIKE @q COLLATE NOCASE
                   OR source LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY created_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartDrawingDimensionRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new PartDrawingDimensionRecord
                {
                    Id = reader.GetInt64(0),
                    PartName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    FilePath = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    DrwPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Category = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    SpecDimension = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    UnfoldedDimension = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    SurfaceArea = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    Source = reader.IsDBNull(8) ? "" : reader.GetString(8),
                    CreatedAt = reader.IsDBNull(9) ? "" : reader.GetString(9),
                });
            }

            return rows;
        }

        /// <summary>导出 Excel 用：含缩略图 BLOB。</summary>
        public List<PartDrawingDimensionRecord> QueryRecentWithThumbnails(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            string sql = @"
                SELECT id, part_name, file_path, drw_path, category, spec_dimension,
                       unfolded_dimension, surface_area, source, created_at, thumbnail_png
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR file_path LIKE @q COLLATE NOCASE
                   OR category LIKE @q COLLATE NOCASE
                   OR spec_dimension LIKE @q COLLATE NOCASE
                   OR unfolded_dimension LIKE @q COLLATE NOCASE
                   OR source LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY created_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartDrawingDimensionRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                byte[]? thumb = null;
                if (!reader.IsDBNull(10))
                {
                    thumb = (byte[])reader.GetValue(10);
                }

                rows.Add(new PartDrawingDimensionRecord
                {
                    Id = reader.GetInt64(0),
                    PartName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    FilePath = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    DrwPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                    Category = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    SpecDimension = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    UnfoldedDimension = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    SurfaceArea = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    Source = reader.IsDBNull(8) ? "" : reader.GetString(8),
                    CreatedAt = reader.IsDBNull(9) ? "" : reader.GetString(9),
                    ThumbnailPng = thumb,
                });
            }

            return rows;
        }
    }

    public static class PartDrawingDimensionRecorder
    {
        private static PartDrawingDimensionDatabase? _db;

        private static PartDrawingDimensionDatabase Db => _db ??= new PartDrawingDimensionDatabase();

        public static void Record(
            SldWorks? swApp,
            ModelDoc2 partDoc,
            asm2bom.BomPartCategoryResolution resolution,
            string? drwPath,
            string source)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return;
            }

            try
            {
                string filePath = partDoc.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    return;
                }

                filePath = Path.GetFullPath(filePath);
                string partName = Path.GetFileNameWithoutExtension(filePath);
                int? surfaceArea = resolution.HasCutListBlankAreaProp
                    ? (int)Math.Round(resolution.CutListBlankAreaSum)
                    : null;

                string? normalizedDrwPath = null;
                if (!string.IsNullOrWhiteSpace(drwPath))
                {
                    normalizedDrwPath = File.Exists(drwPath) || drwPath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFullPath(drwPath)
                        : drwPath.Trim();
                }

                byte[]? thumbnailPng = null;
                if (swApp != null
                    && asm2bom.TryExportPartThumbnailPngBytes(swApp, filePath, out byte[]? pngBytes)
                    && pngBytes != null
                    && pngBytes.Length > 0)
                {
                    thumbnailPng = pngBytes;
                }

                var row = new PartDrawingDimensionRecord
                {
                    PartName = partName,
                    FilePath = filePath,
                    DrwPath = normalizedDrwPath,
                    Category = resolution.Category ?? "",
                    SpecDimension = resolution.DimensionDisplay ?? "",
                    UnfoldedDimension = resolution.UnfoldedDimensionDisplay ?? "",
                    SurfaceArea = surfaceArea,
                    ThumbnailPng = thumbnailPng,
                    Source = source ?? "",
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };

                long id = Db.Insert(row);
                Console.WriteLine(
                    $"[part_drawing_dimensions] 已记录 #{id} @ {row.CreatedAt}: {partName} | 规格={row.SpecDimension} | 展开={row.UnfoldedDimension} | 表面积={surfaceArea?.ToString() ?? "—"} | 缩略图={(thumbnailPng != null ? $"{thumbnailPng.Length}B" : "无")} | 来源={source}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingDimensionRecorder.Record 失败: {ex.Message}");
                Console.WriteLine($"[part_drawing_dimensions] 写入失败: {ex.Message}");
            }
        }

        public static asm2bom.BomPartCategoryResolution ComputeAndRecord(
            SldWorks? swApp,
            ModelDoc2 partDoc,
            string? drwPath,
            string source,
            bool allowMaterialPropertyWrite = false)
        {
            var resolution = asm2bom.ComputeBomStylePartCategory(
                partDoc,
                null,
                allowMaterialPropertyWrite,
                Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? ""));
            Record(swApp, partDoc, resolution, drwPath, source);
            return resolution;
        }
    }
}
