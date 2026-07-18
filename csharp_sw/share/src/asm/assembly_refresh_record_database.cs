using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class AssemblyRefreshRecord
    {
        public long Id { get; set; }
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public byte[]? ThumbnailPng { get; set; }
        public string FirstRefreshedAt { get; set; } = "";
    }

    /// <summary>
    /// 「刷新模型」首次触及时记录装配体路径、时间与缩略图。
    /// 默认库：<c>E:\my_data\assembly_refresh_records.db</c>。
    /// </summary>
    public sealed class AssemblyRefreshRecordDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("assembly_refresh_records.db");

        private readonly string _connectionString;

        public AssemblyRefreshRecordDatabase(string? dbPath = null)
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
                CREATE TABLE IF NOT EXISTS assembly_refresh_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    assembly_name TEXT NOT NULL,
                    assembly_path TEXT NOT NULL UNIQUE,
                    thumbnail_png BLOB,
                    first_refreshed_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_arr_assembly_path ON assembly_refresh_records(assembly_path);
                CREATE INDEX IF NOT EXISTS idx_arr_first_refreshed_at ON assembly_refresh_records(first_refreshed_at);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        public bool ExistsByPath(string assemblyPath)
        {
            string normalized = NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT 1 FROM assembly_refresh_records WHERE assembly_path = @assembly_path LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@assembly_path", normalized);
            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value;
        }

        public long InsertIfAbsent(AssemblyRefreshRecord record)
        {
            string normalized = NormalizeAssemblyPath(record.AssemblyPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return 0;
            }

            if (ExistsByPath(normalized))
            {
                return 0;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                INSERT INTO assembly_refresh_records
                    (assembly_name, assembly_path, thumbnail_png, first_refreshed_at)
                VALUES
                    (@assembly_name, @assembly_path, @thumbnail_png, @first_refreshed_at);
                SELECT last_insert_rowid();";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@assembly_name", record.AssemblyName ?? "");
            cmd.Parameters.AddWithValue("@assembly_path", normalized);
            if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
            {
                cmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = record.ThumbnailPng;
            }
            else
            {
                cmd.Parameters.AddWithValue("@thumbnail_png", DBNull.Value);
            }

            cmd.Parameters.AddWithValue("@first_refreshed_at", string.IsNullOrWhiteSpace(record.FirstRefreshedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.FirstRefreshedAt);
            object? rowId = cmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        public List<AssemblyRefreshRecord> QueryAllWithThumbnails(int limit = 5000, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            string sql = @"
                SELECT id, assembly_name, assembly_path, first_refreshed_at, thumbnail_png
                FROM assembly_refresh_records";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE assembly_name LIKE @q COLLATE NOCASE
                   OR assembly_path LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY first_refreshed_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<AssemblyRefreshRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                byte[]? thumb = null;
                if (!reader.IsDBNull(4))
                {
                    thumb = (byte[])reader.GetValue(4);
                }

                rows.Add(new AssemblyRefreshRecord
                {
                    Id = reader.GetInt64(0),
                    AssemblyName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    AssemblyPath = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    FirstRefreshedAt = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    ThumbnailPng = thumb,
                });
            }

            return rows;
        }

        private static string NormalizeAssemblyPath(string assemblyPath)
        {
            string trimmed = (assemblyPath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return "";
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

    public static class AssemblyRefreshRecordRecorder
    {
        private static AssemblyRefreshRecordDatabase? _db;

        private static AssemblyRefreshRecordDatabase Db => _db ??= new AssemblyRefreshRecordDatabase();

        /// <summary>
        /// 装配体首次「刷新模型」成功时写入记录（同一路径仅记一次）。
        /// </summary>
        public static bool TryRecordFirstRefresh(SldWorks? swApp, ModelDoc2? assemblyModel, string assemblyPath)
        {
            if (assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY
                || string.IsNullOrWhiteSpace(assemblyPath))
            {
                return false;
            }

            try
            {
                string normalized = Path.GetFullPath(assemblyPath.Trim());
                if (Db.ExistsByPath(normalized))
                {
                    return false;
                }

                string assemblyName = Path.GetFileNameWithoutExtension(normalized);
                byte[]? thumbnailPng = null;
                if (swApp != null
                    && asm2bom.TryExportPartThumbnailPngBytes(swApp, normalized, out byte[]? pngBytes)
                    && pngBytes != null
                    && pngBytes.Length > 0)
                {
                    thumbnailPng = pngBytes;
                }

                var row = new AssemblyRefreshRecord
                {
                    AssemblyName = assemblyName,
                    AssemblyPath = normalized,
                    ThumbnailPng = thumbnailPng,
                    FirstRefreshedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };

                long id = Db.InsertIfAbsent(row);
                if (id <= 0)
                {
                    return false;
                }

                Console.WriteLine(
                    $"[assembly_refresh_records] 已记录 #{id} @ {row.FirstRefreshedAt}: {assemblyName} | 缩略图={(thumbnailPng != null ? $"{thumbnailPng.Length}B" : "无")} | {normalized}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyRefreshRecordRecorder.TryRecordFirstRefresh: {ex.Message}");
                Console.WriteLine($"[assembly_refresh_records] 写入失败: {ex.Message}");
                return false;
            }
        }
    }
}
