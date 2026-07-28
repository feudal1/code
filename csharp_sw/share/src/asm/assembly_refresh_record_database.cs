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
    }

    /// <summary>
    /// 「刷新模型」首次触及时记录装配体路径、时间与缩略图。
    /// 默认库：<c>E:\my_data\assembly_refresh_records.db</c>。
    /// </summary>
    public sealed class AssemblyRefreshRecordDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("assembly_refresh_records.db");
        public const string RemoteTableName = "assembly_refresh_records__assembly_refresh_records";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;

        public AssemblyRefreshRecordDatabase(string? dbPath = null)
        {
            // 远程：跨机同步；本地：装配体 BOM 页读 E:\my_data\assembly_refresh_records.db。
            // 写入双写（先本地后远程），避免只写远程导致列表缩略图读不到本机库。
            _useRemote = true;
            if (_useRemote)
            {
                _remote = new ApiDbProxyClient();
                EnsureRemoteTable();
            }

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

        public long InsertIfAbsent(AssemblyRefreshRecord record)
        {
            string normalized = NormalizeAssemblyPath(record.AssemblyPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return 0;
            }

            // 本地与远程各自去重：远程已有时仍要把缩略图落到本机库，供装配体 BOM 页读取。
            long localId = InsertIfAbsentLocal(record, normalized);

            if (_useRemote)
            {
                try
                {
                    JArray? rows = _remote?.SelectWhere(RemoteTableName, "assembly_path", normalized, 1);
                    bool remoteExists = rows != null && rows.Count > 0;
                    if (!remoteExists)
                    {
                        long remoteId = InsertIfAbsentRemote(record, normalized);
                        if (remoteId > 0)
                        {
                            Console.WriteLine($"[assembly_refresh] 远程已同步 #{remoteId} {record.AssemblyName}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[assembly_refresh] 远程同步失败（本地 #{localId}）：{ex.Message}");
                }
            }

            return localId;
        }

        private long InsertIfAbsentLocal(AssemblyRefreshRecord record, string normalizedPath)
        {
            if (string.IsNullOrEmpty(_connectionString))
            {
                return 0;
            }

            if (ExistsByPathLocal(normalizedPath))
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
            cmd.Parameters.AddWithValue("@assembly_path", normalizedPath);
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
            long id = rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
            if (id > 0)
            {
                Console.WriteLine($"[assembly_refresh] 本地已写入 #{id} {record.AssemblyName} → {normalizedPath}");
            }

            return id;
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
                    first_refreshed_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_arr_assembly_path ON assembly_refresh_records__assembly_refresh_records(assembly_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_arr_first_refreshed_at ON assembly_refresh_records__assembly_refresh_records(first_refreshed_at(255));");
        }

        private long InsertIfAbsentRemote(AssemblyRefreshRecord record, string normalizedPath)
        {
            if (_remote == null)
            {
                return 0;
            }

            string firstRefreshedAt = string.IsNullOrWhiteSpace(record.FirstRefreshedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.FirstRefreshedAt;

            var columns = new List<string> { "assembly_name", "assembly_path", "thumbnail_png", "first_refreshed_at" };
            var row = new Dictionary<string, object?>
            {
                ["assembly_name"] = record.AssemblyName ?? "",
                ["assembly_path"] = normalizedPath,
                ["thumbnail_png"] = record.ThumbnailPng != null && record.ThumbnailPng.Length > 0
                    ? ApiDbProxyClient.BytesToHex(record.ThumbnailPng)
                    : null,
                ["first_refreshed_at"] = firstRefreshedAt
            };
            int inserted = _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { row });
            if (inserted <= 0)
            {
                return 0;
            }

            JArray? rows = _remote.SelectWhere(RemoteTableName, "assembly_path", normalizedPath, 1);
            if (rows != null && rows.Count > 0)
            {
                return rows[0]["id"]?.Value<long>() ?? 0;
            }
            return 0;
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
                .OrderByDescending(r => r.FirstRefreshedAt)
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

            return new AssemblyRefreshRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                AssemblyName = o["assembly_name"]?.Value<string>() ?? "",
                AssemblyPath = o["assembly_path"]?.Value<string>() ?? "",
                FirstRefreshedAt = o["first_refreshed_at"]?.Value<string>() ?? "",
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
                // 勿用 ExistsByPath（含远程）：远程已有时仍须把缩略图落到本机库，供装配体 BOM 页读取。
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
                    // 本机已有该路径：仍算成功（列表可见）
                    return Db.ExistsByPathLocalPublic(normalized);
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
