using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;

namespace tools
{
    public sealed class PartModificationRecord
    {
        public long Id { get; set; }
        public string PartName { get; set; } = "";
        public string? PartPath { get; set; }
        public string? DrwPath { get; set; }
        public double? DimensionMm { get; set; }
        public string DimensionDisplay { get; set; } = "";
        public string? DimensionName { get; set; }
        public string? AnnotationName { get; set; }
        public string Source { get; set; } = "";
        public string CreatedAt { get; set; } = "";
    }

    /// <summary>
    /// 零件修改库：记录零件名称与从工程图/零件选中的尺寸标注。
    /// 默认库：<c>E:\my_data\part_modifications.db</c>。
    /// </summary>
    public class PartModificationDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("part_modifications.db");

        private readonly string _connectionString;

        public PartModificationDatabase(string? dbPath = null)
        {
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;";
            InitializeDatabase();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS part_modifications (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name TEXT NOT NULL,
                    part_path TEXT,
                    drw_path TEXT,
                    dimension_mm REAL,
                    dimension_display TEXT NOT NULL DEFAULT '',
                    dimension_name TEXT,
                    annotation_name TEXT,
                    source TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_pm_part_name_uq
                    ON part_modifications(part_name COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS idx_pm_created_at ON part_modifications(created_at);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        /// <summary>按零件名 upsert（同名覆盖为最新标注）。</summary>
        public long Upsert(PartModificationRecord record)
        {
            string partName = (record.PartName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(partName))
            {
                return 0;
            }

            string? partPath = NormalizeOptionalPath(record.PartPath);
            string? drwPath = NormalizeOptionalPath(record.DrwPath);

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                INSERT INTO part_modifications
                    (part_name, part_path, drw_path, dimension_mm, dimension_display,
                     dimension_name, annotation_name, source, created_at)
                VALUES
                    (@part_name, @part_path, @drw_path, @dimension_mm, @dimension_display,
                     @dimension_name, @annotation_name, @source, @created_at)
                ON CONFLICT(part_name) DO UPDATE SET
                    part_path = excluded.part_path,
                    drw_path = excluded.drw_path,
                    dimension_mm = excluded.dimension_mm,
                    dimension_display = excluded.dimension_display,
                    dimension_name = excluded.dimension_name,
                    annotation_name = excluded.annotation_name,
                    source = excluded.source,
                    created_at = excluded.created_at;
                SELECT id FROM part_modifications WHERE part_name = @part_name COLLATE NOCASE LIMIT 1;";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@part_name", partName);
            cmd.Parameters.AddWithValue("@part_path", (object?)partPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@drw_path", (object?)drwPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dimension_mm", record.DimensionMm.HasValue
                ? (object)record.DimensionMm.Value
                : DBNull.Value);
            cmd.Parameters.AddWithValue("@dimension_display", record.DimensionDisplay ?? "");
            cmd.Parameters.AddWithValue("@dimension_name", (object?)record.DimensionName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@annotation_name", (object?)record.AnnotationName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@source", record.Source ?? "");
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.CreatedAt);
            object? rowId = cmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        public List<PartModificationRecord> QueryRecent(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                SELECT id, part_name, part_path, drw_path, dimension_mm, dimension_display,
                       dimension_name, annotation_name, source, created_at
                FROM part_modifications";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR part_path LIKE @q COLLATE NOCASE
                   OR dimension_display LIKE @q COLLATE NOCASE
                   OR dimension_name LIKE @q COLLATE NOCASE
                   OR annotation_name LIKE @q COLLATE NOCASE
                   OR source LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY created_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartModificationRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRow(reader));
            }

            return rows;
        }

        private static PartModificationRecord ReadRow(SQLiteDataReader reader)
        {
            static string Str(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? "" : r.GetString(r.GetOrdinal(col));

            static string? OptStr(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));

            double? dimensionMm = null;
            int dimOrd = reader.GetOrdinal("dimension_mm");
            if (!reader.IsDBNull(dimOrd))
            {
                dimensionMm = reader.GetDouble(dimOrd);
            }

            return new PartModificationRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                PartName = Str(reader, "part_name"),
                PartPath = OptStr(reader, "part_path"),
                DrwPath = OptStr(reader, "drw_path"),
                DimensionMm = dimensionMm,
                DimensionDisplay = Str(reader, "dimension_display"),
                DimensionName = OptStr(reader, "dimension_name"),
                AnnotationName = OptStr(reader, "annotation_name"),
                Source = Str(reader, "source"),
                CreatedAt = Str(reader, "created_at"),
            };
        }

        private static string? NormalizeOptionalPath(string? path)
        {
            string trimmed = (path ?? "").Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }
        }
    }

    public static class PartModificationRecorder
    {
        private static PartModificationDatabase? _db;

        private static PartModificationDatabase Db => _db ??= new PartModificationDatabase();

        public static bool TryRecordFromSelectedAnnotation(
            ModelDoc2? model,
            string source,
            out string message)
        {
            message = string.Empty;
            if (model == null)
            {
                message = "没有打开的文档";
                return false;
            }

            if (!SelectedAnnotationDimensionReader.TryReadSelectedDimension(model, out var info, out string error))
            {
                message = error;
                return false;
            }

            var row = new PartModificationRecord
            {
                PartName = info.PartName ?? "",
                PartPath = info.PartPath,
                DrwPath = info.DrwPath,
                DimensionMm = info.DimensionMm,
                DimensionDisplay = info.DimensionDisplay ?? "",
                DimensionName = info.DimensionName,
                AnnotationName = info.AnnotationName,
                Source = source ?? "",
                CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };

            long id = Db.Upsert(row);
            if (id <= 0)
            {
                message = "写入零件修改库失败";
                return false;
            }

            message =
                $"已写入零件修改库 #{id}：{row.PartName} | 尺寸={row.DimensionDisplay}" +
                (string.IsNullOrWhiteSpace(row.DimensionName) ? "" : $" | {row.DimensionName}");
            Debug.WriteLine($"[part_modifications] {message}");
            Console.WriteLine($"[part_modifications] {message}");
            return true;
        }
    }
}
