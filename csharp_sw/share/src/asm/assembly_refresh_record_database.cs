using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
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
        /// <summary>最近一次刷新/导出登记时间（排序与列表展示优先用此字段）。</summary>
        public string LastRefreshedAt { get; set; } = "";
    }

    /// <summary>
    /// 「刷新模型」/导出零件·喷漆 BOM 时记录装配体路径、首次与最近时间、缩略图。
    /// 默认库：<c>E:\my_data\assembly_refresh_records.db</c>。
    /// </summary>
    public sealed class AssemblyRefreshRecordDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("assembly_refresh_records.db");
        public const string RemoteTableName = "assembly_refresh_records__assembly_refresh_records";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private bool _useRemote;

        public AssemblyRefreshRecordDatabase(string? dbPath = null)
        {
            // 本地优先：装配体 BOM 页读 E:\my_data\assembly_refresh_records.db。
            // 远程经 chat-proxy；不可用时不阻断本地写入。
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;";
            InitializeDatabase();

            _useRemote = true;
            ApiDbProxyClient? remote = null;
            try
            {
                remote = new ApiDbProxyClient();
                _remote = remote;
                EnsureRemoteTable();
            }
            catch (Exception ex)
            {
                _useRemote = false;
                _remote = null;
                try { remote?.Dispose(); } catch { /* ignore */ }
                Console.WriteLine($"[assembly_refresh] 远程初始化失败，仅写本地库: {ex.Message}");
                Debug.WriteLine($"[assembly_refresh] 远程初始化失败: {ex}");
            }
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            // 勿在 EnsureColumn 之前建 last_refreshed_at 索引：旧库尚无该列时整批 SQL 会失败。
            string sql = @"
                CREATE TABLE IF NOT EXISTS assembly_refresh_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    assembly_name TEXT NOT NULL,
                    assembly_path TEXT NOT NULL UNIQUE,
                    thumbnail_png BLOB,
                    first_refreshed_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    last_refreshed_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_arr_assembly_path ON assembly_refresh_records(assembly_path);
                CREATE INDEX IF NOT EXISTS idx_arr_first_refreshed_at ON assembly_refresh_records(first_refreshed_at);
            ";
            using (var cmd = new SQLiteCommand(sql, connection))
            {
                cmd.ExecuteNonQuery();
            }

            EnsureColumnExists(
                connection,
                "last_refreshed_at",
                "ALTER TABLE assembly_refresh_records ADD COLUMN last_refreshed_at TEXT");

            // 旧库无最近更新：用首次刷新回填，避免列表时间为空
            using (var backfill = new SQLiteCommand(@"
                UPDATE assembly_refresh_records
                SET last_refreshed_at = first_refreshed_at
                WHERE last_refreshed_at IS NULL
                   OR TRIM(last_refreshed_at) = ''", connection))
            {
                backfill.ExecuteNonQuery();
            }

            using (var idx = new SQLiteCommand(
                "CREATE INDEX IF NOT EXISTS idx_arr_last_refreshed_at ON assembly_refresh_records(last_refreshed_at)",
                connection))
            {
                idx.ExecuteNonQuery();
            }
        }

        private static void EnsureColumnExists(SQLiteConnection connection, string columnName, string alterSql)
        {
            try
            {
                using var info = new SQLiteCommand("PRAGMA table_info(assembly_refresh_records);", connection);
                using var reader = info.ExecuteReader();
                while (reader.Read())
                {
                    string name = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    if (string.Equals(name, columnName, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                using var alter = new SQLiteCommand(alterSql, connection);
                alter.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EnsureColumnExists({columnName}) 失败: {ex.Message}");
            }
        }

        public bool ExistsByPath(string assemblyPath)
        {
            string normalized = NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            // 本机库优先（装配体 BOM 页读本地）；远程仅作补充判断。
            if (!string.IsNullOrEmpty(_connectionString) && ExistsByPathLocal(normalized))
            {
                return true;
            }

            if (_useRemote)
            {
                try
                {
                    JArray? rows = _remote?.SelectWhere(RemoteTableName, "assembly_path", normalized, 1);
                    return rows != null && rows.Count > 0;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ExistsByPath remote: {ex.Message}");
                }
            }

            return false;
        }

        private bool ExistsByPathLocal(string normalizedPath)
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT 1 FROM assembly_refresh_records WHERE assembly_path = @assembly_path LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@assembly_path", normalizedPath);
            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value;
        }

        /// <summary>仅查本机库是否已有该装配体路径。</summary>
        public bool ExistsByPathLocalPublic(string assemblyPath)
        {
            string normalized = NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalized) || string.IsNullOrEmpty(_connectionString))
            {
                return false;
            }

            return ExistsByPathLocal(normalized);
        }

        /// <summary>
        /// 写入或刷新：首次插入记 <see cref="AssemblyRefreshRecord.FirstRefreshedAt"/>；
        /// 已存在则只更新 <see cref="AssemblyRefreshRecord.LastRefreshedAt"/>（及缩略图/名称）。
        /// </summary>
        public long UpsertRefresh(AssemblyRefreshRecord record)
        {
            string normalized = NormalizeAssemblyPath(record.AssemblyPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return 0;
            }

            long localId = UpsertRefreshLocal(record, normalized);

            if (_useRemote)
            {
                try
                {
                    UpsertRefreshRemote(record, normalized);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[assembly_refresh] 远程同步失败（本地 #{localId}）：{ex.Message}");
                }
            }

            return localId;
        }

        /// <summary>兼容旧调用：等同 <see cref="UpsertRefresh"/>。</summary>
        public long InsertIfAbsent(AssemblyRefreshRecord record) => UpsertRefresh(record);

        private long UpsertRefreshLocal(AssemblyRefreshRecord record, string normalizedPath)
        {
            if (string.IsNullOrEmpty(_connectionString))
            {
                return 0;
            }

            string now = string.IsNullOrWhiteSpace(record.LastRefreshedAt)
                ? (string.IsNullOrWhiteSpace(record.FirstRefreshedAt)
                    ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    : record.FirstRefreshedAt)
                : record.LastRefreshedAt;
            string firstAt = string.IsNullOrWhiteSpace(record.FirstRefreshedAt) ? now : record.FirstRefreshedAt;

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            if (ExistsByPathLocal(normalizedPath))
            {
                string updateSql = record.ThumbnailPng != null && record.ThumbnailPng.Length > 0
                    ? @"
                        UPDATE assembly_refresh_records
                        SET assembly_name = @assembly_name,
                            last_refreshed_at = @last_refreshed_at,
                            thumbnail_png = @thumbnail_png
                        WHERE assembly_path = @assembly_path"
                    : @"
                        UPDATE assembly_refresh_records
                        SET assembly_name = @assembly_name,
                            last_refreshed_at = @last_refreshed_at
                        WHERE assembly_path = @assembly_path";

                using (var updateCmd = new SQLiteCommand(updateSql, connection))
                {
                    updateCmd.Parameters.AddWithValue("@assembly_name", record.AssemblyName ?? "");
                    updateCmd.Parameters.AddWithValue("@last_refreshed_at", now);
                    updateCmd.Parameters.AddWithValue("@assembly_path", normalizedPath);
                    if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
                    {
                        updateCmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = record.ThumbnailPng;
                    }

                    updateCmd.ExecuteNonQuery();
                }

                long id = 0;
                using (var idCmd = new SQLiteCommand(
                    "SELECT id FROM assembly_refresh_records WHERE assembly_path = @assembly_path LIMIT 1",
                    connection))
                {
                    idCmd.Parameters.AddWithValue("@assembly_path", normalizedPath);
                    object? updatedId = idCmd.ExecuteScalar();
                    id = updatedId == null || updatedId == DBNull.Value ? 0 : Convert.ToInt64(updatedId);
                }

                if (id > 0)
                {
                    Console.WriteLine($"[assembly_refresh] 本地已更新最近时间 #{id} {record.AssemblyName} @ {now}");
                }

                return id;
            }

            using (var insertCmd = new SQLiteCommand(@"
                INSERT INTO assembly_refresh_records
                    (assembly_name, assembly_path, thumbnail_png, first_refreshed_at, last_refreshed_at)
                VALUES
                    (@assembly_name, @assembly_path, @thumbnail_png, @first_refreshed_at, @last_refreshed_at)",
                connection))
            {
                insertCmd.Parameters.AddWithValue("@assembly_name", record.AssemblyName ?? "");
                insertCmd.Parameters.AddWithValue("@assembly_path", normalizedPath);
                if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
                {
                    insertCmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = record.ThumbnailPng;
                }
                else
                {
                    insertCmd.Parameters.AddWithValue("@thumbnail_png", DBNull.Value);
                }

                insertCmd.Parameters.AddWithValue("@first_refreshed_at", firstAt);
                insertCmd.Parameters.AddWithValue("@last_refreshed_at", now);
                insertCmd.ExecuteNonQuery();
            }

            long newId = 0;
            using (var idCmd = new SQLiteCommand("SELECT last_insert_rowid()", connection))
            {
                object? rowId = idCmd.ExecuteScalar();
                newId = rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
            }

            if (newId > 0)
            {
                Console.WriteLine($"[assembly_refresh] 本地已写入 #{newId} {record.AssemblyName} → {normalizedPath}");
            }

            return newId;
        }

        public List<AssemblyRefreshRecord> QueryAllWithThumbnails(int limit = 5000, string? search = null)
        {
            if (_useRemote)
            {
                return QueryAllWithThumbnailsRemote(limit, search);
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            string sql = @"
                SELECT id, assembly_name, assembly_path, first_refreshed_at, last_refreshed_at, thumbnail_png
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

            sql += " ORDER BY COALESCE(NULLIF(TRIM(last_refreshed_at), ''), first_refreshed_at) DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<AssemblyRefreshRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                byte[]? thumb = null;
                if (!reader.IsDBNull(5))
                {
                    thumb = (byte[])reader.GetValue(5);
                }

                string firstAt = reader.IsDBNull(3) ? "" : reader.GetString(3);
                string lastAt = reader.IsDBNull(4) ? "" : reader.GetString(4);
                if (string.IsNullOrWhiteSpace(lastAt))
                {
                    lastAt = firstAt;
                }

                rows.Add(new AssemblyRefreshRecord
                {
                    Id = reader.GetInt64(0),
                    AssemblyName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    AssemblyPath = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    FirstRefreshedAt = firstAt,
                    LastRefreshedAt = lastAt,
                    ThumbnailPng = thumb,
                });
            }

            return rows;
        }

        private void EnsureRemoteTable()
        {
            if (_remote == null)
            {
                return;
            }

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS assembly_refresh_records__assembly_refresh_records (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    assembly_name TEXT NOT NULL,
                    assembly_path TEXT NOT NULL,
                    thumbnail_png TEXT,
                    first_refreshed_at TEXT NOT NULL,
                    last_refreshed_at TEXT
                );");
            try
            {
                _remote.ExecDdl(@"
                    ALTER TABLE assembly_refresh_records__assembly_refresh_records
                    ADD COLUMN last_refreshed_at TEXT;");
            }
            catch (Exception ex)
            {
                // 列已存在时忽略
                Debug.WriteLine($"EnsureRemoteTable last_refreshed_at: {ex.Message}");
            }

            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_arr_assembly_path ON assembly_refresh_records__assembly_refresh_records(assembly_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_arr_first_refreshed_at ON assembly_refresh_records__assembly_refresh_records(first_refreshed_at(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_arr_last_refreshed_at ON assembly_refresh_records__assembly_refresh_records(last_refreshed_at(255));");
        }

        private void UpsertRefreshRemote(AssemblyRefreshRecord record, string normalizedPath)
        {
            if (_remote == null)
            {
                return;
            }

            string now = string.IsNullOrWhiteSpace(record.LastRefreshedAt)
                ? (string.IsNullOrWhiteSpace(record.FirstRefreshedAt)
                    ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                    : record.FirstRefreshedAt)
                : record.LastRefreshedAt;
            string firstAt = string.IsNullOrWhiteSpace(record.FirstRefreshedAt) ? now : record.FirstRefreshedAt;

            JArray? rows = _remote.SelectWhere(RemoteTableName, "assembly_path", normalizedPath, 1);
            bool remoteExists = rows != null && rows.Count > 0;
            if (remoteExists)
            {
                var set = new Dictionary<string, object?>
                {
                    ["assembly_name"] = record.AssemblyName ?? "",
                    ["last_refreshed_at"] = now,
                };
                if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
                {
                    set["thumbnail_png"] = ApiDbProxyClient.BytesToHex(record.ThumbnailPng);
                }

                int updated = _remote.UpdateWhere(RemoteTableName, set, "assembly_path", normalizedPath);
                if (updated > 0)
                {
                    Console.WriteLine($"[assembly_refresh] 远程已更新最近时间 {record.AssemblyName} @ {now}");
                }

                return;
            }

            var columns = new List<string>
            {
                "assembly_name",
                "assembly_path",
                "thumbnail_png",
                "first_refreshed_at",
                "last_refreshed_at",
            };
            var row = new Dictionary<string, object?>
            {
                ["assembly_name"] = record.AssemblyName ?? "",
                ["assembly_path"] = normalizedPath,
                ["thumbnail_png"] = record.ThumbnailPng != null && record.ThumbnailPng.Length > 0
                    ? ApiDbProxyClient.BytesToHex(record.ThumbnailPng)
                    : null,
                ["first_refreshed_at"] = firstAt,
                ["last_refreshed_at"] = now,
            };
            int inserted = _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { row });
            if (inserted > 0)
            {
                Console.WriteLine($"[assembly_refresh] 远程已同步 {record.AssemblyName}");
            }
        }

        private List<AssemblyRefreshRecord> QueryAllWithThumbnailsRemote(int limit, string? search)
        {
            if (_remote == null)
            {
                return new List<AssemblyRefreshRecord>();
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return new List<AssemblyRefreshRecord>();
            }

            var all = new List<AssemblyRefreshRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    all.Add(ReadRemoteRow(o));
                }
            }

            string q = (search ?? "").Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(q))
            {
                all = all.Where(r =>
                    (r.AssemblyName ?? "").ToLowerInvariant().Contains(q) ||
                    (r.AssemblyPath ?? "").ToLowerInvariant().Contains(q)
                ).ToList();
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            return all
                .OrderByDescending(r => string.IsNullOrWhiteSpace(r.LastRefreshedAt) ? r.FirstRefreshedAt : r.LastRefreshedAt)
                .ThenByDescending(r => r.Id)
                .Take(safeLimit)
                .ToList();
        }

        private static AssemblyRefreshRecord ReadRemoteRow(JObject o)
        {
            byte[]? thumb = null;
            string? thumbHex = o["thumbnail_png"]?.Value<string>();
            if (!string.IsNullOrEmpty(thumbHex))
            {
                byte[] bytes = ApiDbProxyClient.HexToBytes(thumbHex);
                if (bytes.Length > 0)
                {
                    thumb = bytes;
                }
            }

            string firstAt = o["first_refreshed_at"]?.Value<string>() ?? "";
            string lastAt = o["last_refreshed_at"]?.Value<string>() ?? "";
            if (string.IsNullOrWhiteSpace(lastAt))
            {
                lastAt = firstAt;
            }

            return new AssemblyRefreshRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                AssemblyName = o["assembly_name"]?.Value<string>() ?? "",
                AssemblyPath = o["assembly_path"]?.Value<string>() ?? "",
                FirstRefreshedAt = firstAt,
                LastRefreshedAt = lastAt,
                ThumbnailPng = thumb
            };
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
        /// 刷新模型 / 导出零件·喷漆 BOM 成功时写入或更新记录：
        /// 首次记 <c>first_refreshed_at</c>；每次都更新 <c>last_refreshed_at</c>（及缩略图）。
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
                string assemblyName = Path.GetFileNameWithoutExtension(normalized);
                byte[]? thumbnailPng = null;
                if (swApp != null
                    && asm2bom.TryExportPartThumbnailPngBytes(swApp, normalized, out byte[]? pngBytes)
                    && pngBytes != null
                    && pngBytes.Length > 0)
                {
                    thumbnailPng = pngBytes;
                }

                string stamped = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                var row = new AssemblyRefreshRecord
                {
                    AssemblyName = assemblyName,
                    AssemblyPath = normalized,
                    ThumbnailPng = thumbnailPng,
                    FirstRefreshedAt = stamped,
                    LastRefreshedAt = stamped,
                };

                long id = Db.UpsertRefresh(row);
                if (id <= 0)
                {
                    return Db.ExistsByPathLocalPublic(normalized);
                }

                Console.WriteLine(
                    $"[assembly_refresh_records] 已登记 #{id} 最近更新 @ {stamped}: {assemblyName} | 缩略图={(thumbnailPng != null ? $"{thumbnailPng.Length}B" : "无")} | {normalized}");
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
