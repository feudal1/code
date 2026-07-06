using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;

namespace tools
{
    /// <summary>
    /// 统一零件缩略图存储。独立数据库 <c>E:\my_data\part_thumbnails.db</c>，
    /// 供拓扑库、出图尺寸库、BOM 导出等共用同一份缩略图，避免重复生成。
    /// </summary>
    public sealed class PartThumbnailStore
    {
        public static readonly string DefaultDbPath = @"E:\my_data\part_thumbnails.db";

        private static PartThumbnailStore? _shared;
        private static readonly object _sharedLock = new object();

        /// <summary>全局共享实例，避免多连接导致 database is locked。</summary>
        public static PartThumbnailStore Shared
        {
            get
            {
                if (_shared != null)
                {
                    return _shared;
                }

                lock (_sharedLock)
                {
                    if (_shared == null)
                    {
                        _shared = new PartThumbnailStore();
                    }

                    return _shared;
                }
            }
        }

        private readonly string _connectionString;

        public PartThumbnailStore(string? dbPath = null)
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
            using var cmd = new SQLiteCommand(@"
                CREATE TABLE IF NOT EXISTS part_thumbnails (
                    id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name   TEXT    NOT NULL,
                    part_path   TEXT,
                    thumbnail_png BLOB  NOT NULL,
                    source      TEXT,
                    file_size   INTEGER,
                    created_at  TEXT    DEFAULT (datetime('now','localtime')),
                    updated_at  TEXT    DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_part_thumbnails_path
                    ON part_thumbnails(part_path);
                CREATE INDEX IF NOT EXISTS idx_part_thumbnails_name
                    ON part_thumbnails(part_name COLLATE NOCASE);", connection);
            cmd.ExecuteNonQuery();
            EnsureFileSizeColumn(connection);
        }

        private static void EnsureFileSizeColumn(SQLiteConnection connection)
        {
            using var check = new SQLiteCommand(
                "SELECT COUNT(*) FROM pragma_table_info('part_thumbnails') WHERE name = 'file_size'",
                connection);
            object? count = check.ExecuteScalar();
            if (count != null && Convert.ToInt32(count) > 0)
            {
                return;
            }

            try
            {
                using var alter = new SQLiteCommand(
                    "ALTER TABLE part_thumbnails ADD COLUMN file_size INTEGER",
                    connection);
                alter.ExecuteNonQuery();
                Console.WriteLine("[part_thumbnail_store] 已添加 file_size 列");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EnsureFileSizeColumn 失败: {ex.Message}");
            }
        }

        /// <summary>按零件名和/或路径查找缩略图。优先精确路径匹配，其次按零件名模糊匹配。</summary>
        public byte[]? TryGetThumbnail(string partName, string? partPath = null)
        {
            return TryGetThumbnail(partName, partPath, null);
        }

        /// <summary>按零件名和/或路径查找缩略图，可选按文件大小过滤。优先精确路径+大小匹配，其次路径匹配，再次零件名+大小匹配，最后零件名匹配。</summary>
        public byte[]? TryGetThumbnail(string partName, string? partPath = null, long? fileSize = null)
        {
            string normalizedName = NormalizePartName(partName, partPath);
            string normalizedPath = NormalizePartPath(partPath);

            if (string.IsNullOrWhiteSpace(normalizedName) && string.IsNullOrWhiteSpace(normalizedPath))
            {
                return null;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureFileSizeColumn(connection);

            string sql;
            if (fileSize.HasValue)
            {
                sql = @"
                    SELECT thumbnail_png
                    FROM part_thumbnails
                    WHERE
                        (@part_path != '' AND part_path = @part_path AND file_size = @file_size)
                        OR (@part_path != '' AND part_path = @part_path AND file_size IS NULL)
                        OR (@part_name != '' AND part_name = @part_name COLLATE NOCASE AND file_size = @file_size)
                        OR (@part_name != '' AND part_name = @part_name COLLATE NOCASE AND file_size IS NULL)
                    ORDER BY
                        CASE WHEN @part_path != '' AND part_path = @part_path AND file_size = @file_size THEN 0 ELSE 1 END,
                        CASE WHEN @part_path != '' AND part_path = @part_path THEN 1 ELSE 2 END,
                        CASE WHEN @part_name != '' AND part_name = @part_name COLLATE NOCASE AND file_size = @file_size THEN 2 ELSE 3 END,
                        updated_at DESC
                    LIMIT 1";
            }
            else
            {
                sql = @"
                    SELECT thumbnail_png
                    FROM part_thumbnails
                    WHERE
                        (@part_path != '' AND part_path = @part_path)
                        OR (@part_name != '' AND part_name = @part_name COLLATE NOCASE)
                    ORDER BY
                        CASE WHEN @part_path != '' AND part_path = @part_path THEN 0 ELSE 1 END,
                        updated_at DESC
                    LIMIT 1";
            }

            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@part_name", normalizedName);
            cmd.Parameters.AddWithValue("@part_path", normalizedPath);
            cmd.Parameters.AddWithValue("@file_size", fileSize.HasValue ? (object)fileSize.Value : DBNull.Value);

            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = (byte[])value;
            return bytes.Length > 0 ? bytes : null;
        }

        /// <summary>仅按路径查找缩略图。</summary>
        public byte[]? TryGetThumbnailByPath(string partPath)
        {
            string normalizedPath = NormalizePartPath(partPath);
            if (string.IsNullOrWhiteSpace(normalizedPath))
            {
                return null;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT thumbnail_png
                FROM part_thumbnails
                WHERE part_path = @part_path
                  AND thumbnail_png IS NOT NULL
                  AND length(thumbnail_png) > 0
                ORDER BY updated_at DESC
                LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@part_path", normalizedPath);

            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = (byte[])value;
            return bytes.Length > 0 ? bytes : null;
        }

        /// <summary>是否已有缩略图（不加载 BLOB）。</summary>
        public bool HasThumbnail(string partName, string? partPath = null)
        {
            string normalizedName = NormalizePartName(partName, partPath);
            string normalizedPath = NormalizePartPath(partPath);

            if (string.IsNullOrWhiteSpace(normalizedName) && string.IsNullOrWhiteSpace(normalizedPath))
            {
                return false;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT 1
                FROM part_thumbnails
                WHERE
                    (@part_path != '' AND part_path = @part_path)
                    OR (@part_name != '' AND part_name = @part_name COLLATE NOCASE)
                  AND thumbnail_png IS NOT NULL
                  AND length(thumbnail_png) > 0
                LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@part_name", normalizedName);
            cmd.Parameters.AddWithValue("@part_path", normalizedPath);

            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value;
        }

        /// <summary>写入或更新缩略图。按 part_path 匹配已有行；无路径则按 part_name 匹配。</summary>
        public void UpsertThumbnail(string partName, string? partPath, byte[] pngBytes, string? source = null, long? fileSize = null)
        {
            if (pngBytes == null || pngBytes.Length == 0)
            {
                return;
            }

            string normalizedName = NormalizePartName(partName, partPath);
            string normalizedPath = NormalizePartPath(partPath);

            if (string.IsNullOrWhiteSpace(normalizedName))
            {
                return;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureFileSizeColumn(connection);

            // 尝试更新已有行
            bool updated = false;
            if (!string.IsNullOrWhiteSpace(normalizedPath))
            {
                using var updateCmd = new SQLiteCommand(@"
                    UPDATE part_thumbnails
                    SET thumbnail_png = @png,
                        source = COALESCE(@source, source),
                        file_size = @file_size,
                        updated_at = datetime('now','localtime')
                    WHERE part_path = @part_path
                      AND (thumbnail_png IS NULL OR length(thumbnail_png) = 0)", connection);
                updateCmd.Parameters.Add("@png", System.Data.DbType.Binary).Value = pngBytes;
                updateCmd.Parameters.AddWithValue("@source", (object?)source ?? DBNull.Value);
                updateCmd.Parameters.AddWithValue("@file_size", fileSize.HasValue ? (object)fileSize.Value : DBNull.Value);
                updateCmd.Parameters.AddWithValue("@part_path", normalizedPath);
                updated = updateCmd.ExecuteNonQuery() > 0;
            }

            if (!updated)
            {
                using var updateByName = new SQLiteCommand(@"
                    UPDATE part_thumbnails
                    SET thumbnail_png = @png,
                        part_path = CASE WHEN (part_path IS NULL OR part_path = '') THEN @part_path ELSE part_path END,
                        source = COALESCE(@source, source),
                        file_size = @file_size,
                        updated_at = datetime('now','localtime')
                    WHERE part_name = @part_name COLLATE NOCASE
                      AND (thumbnail_png IS NULL OR length(thumbnail_png) = 0)", connection);
                updateByName.Parameters.Add("@png", System.Data.DbType.Binary).Value = pngBytes;
                updateByName.Parameters.AddWithValue("@source", (object?)source ?? DBNull.Value);
                updateByName.Parameters.AddWithValue("@part_name", normalizedName);
                updateByName.Parameters.AddWithValue("@part_path", normalizedPath);
                updateByName.Parameters.AddWithValue("@file_size", fileSize.HasValue ? (object)fileSize.Value : DBNull.Value);
                updated = updateByName.ExecuteNonQuery() > 0;
            }

            // 无匹配行则插入
            if (!updated)
            {
                using var insertCmd = new SQLiteCommand(@"
                    INSERT INTO part_thumbnails (part_name, part_path, thumbnail_png, source, file_size)
                    VALUES (@part_name, @part_path, @png, @source, @file_size)", connection);
                insertCmd.Parameters.AddWithValue("@part_name", normalizedName);
                insertCmd.Parameters.AddWithValue("@part_path", string.IsNullOrWhiteSpace(normalizedPath) ? DBNull.Value : normalizedPath);
                insertCmd.Parameters.Add("@png", System.Data.DbType.Binary).Value = pngBytes;
                insertCmd.Parameters.AddWithValue("@source", (object?)source ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@file_size", fileSize.HasValue ? (object)fileSize.Value : DBNull.Value);
                insertCmd.ExecuteNonQuery();
            }
        }

        /// <summary>从另一个库迁移缩略图数据到统一库（一次性迁移工具）。</summary>
        public int MigrateFromPartDrawingDimensionDatabase(PartDrawingDimensionDatabase drwDb)
        {
            // 这个方法的实现需要在调用方处理，因为 drwDb 没有枚举所有缩略图的方法
            // 调用方应该逐个调用 UpsertThumbnail
            return 0;
        }

        private static string NormalizePartName(string? partName, string? partPathFallback = null)
        {
            string path = NormalizePartPath(partPathFallback);
            if (!string.IsNullOrWhiteSpace(path))
            {
                string stem = Path.GetFileNameWithoutExtension(path).Trim();
                if (!string.IsNullOrWhiteSpace(stem))
                {
                    return stem;
                }
            }

            return (partName ?? "").Trim();
        }

        private static string NormalizePartPath(string? filePath)
        {
            string normalized = (filePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFullPath(normalized);
            }
            catch
            {
                return normalized;
            }
        }
    }
}
