using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class PartAssemblyMembershipRecord
    {
        public long Id { get; set; }
        public string PartName { get; set; } = "";
        public string PartPath { get; set; } = "";
        public string? DrwPath { get; set; }
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// 零件与其所属装配体（名称 + 磁盘路径）索引，供 drw2dwg 按「所属装配体」落盘及桥接查询。
    /// 默认库：<c>E:\my_data\part_assembly_membership.db</c>。
    /// </summary>
    public sealed class PartAssemblyMembershipDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("part_assembly_membership.db");
        public const string MembersRemoteTableName = "part_assembly_membership__part_assembly_members";
        public const string RegistryRemoteTableName = "part_assembly_membership__assembly_registry";

        private static PartAssemblyMembershipDatabase? _shared;
        private static readonly object _sharedLock = new object();

        /// <summary>全局共享实例，避免多连接导致 database is locked。</summary>
        public static PartAssemblyMembershipDatabase Shared
        {
            get
            {
                if (_shared != null) return _shared;
                lock (_sharedLock) { _shared ??= new PartAssemblyMembershipDatabase(); }
                return _shared;
            }
        }

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;
        private readonly object _writeLock = new object();

        public PartAssemblyMembershipDatabase(string? dbPath = null)
        {
            _useRemote = true;
            if (_useRemote)
            {
                _remote = new ApiDbProxyClient();
                _connectionString = string.Empty;
                EnsureRemoteTable();
                return;
            }

            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;Busy Timeout=5000;";
            InitializeDatabase();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            const string sql = @"
                CREATE TABLE IF NOT EXISTS part_assembly_members (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name TEXT NOT NULL DEFAULT '',
                    part_path TEXT NOT NULL,
                    drw_path TEXT,
                    assembly_name TEXT NOT NULL DEFAULT '',
                    assembly_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    UNIQUE(part_path, assembly_path)
                );
                CREATE INDEX IF NOT EXISTS idx_pam_part_path ON part_assembly_members(part_path);
                CREATE INDEX IF NOT EXISTS idx_pam_assembly_name ON part_assembly_members(assembly_name);
                CREATE INDEX IF NOT EXISTS idx_pam_assembly_path ON part_assembly_members(assembly_path);
                CREATE INDEX IF NOT EXISTS idx_pam_drw_path ON part_assembly_members(drw_path);

                CREATE TABLE IF NOT EXISTS assembly_registry (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    assembly_name TEXT NOT NULL,
                    assembly_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    UNIQUE(assembly_path)
                );
                CREATE UNIQUE INDEX IF NOT EXISTS idx_ar_assembly_name_path
                    ON assembly_registry(assembly_name COLLATE NOCASE, assembly_path);
                CREATE INDEX IF NOT EXISTS idx_ar_assembly_name ON assembly_registry(assembly_name COLLATE NOCASE);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        private void EnsureRemoteTable()
        {
            if (_remote == null)
            {
                return;
            }

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS part_assembly_membership__part_assembly_members (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    part_name TEXT NOT NULL DEFAULT '',
                    part_path TEXT NOT NULL,
                    drw_path TEXT,
                    assembly_name TEXT NOT NULL DEFAULT '',
                    assembly_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_pam_part_path ON part_assembly_membership__part_assembly_members(part_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_pam_assembly_name ON part_assembly_membership__part_assembly_members(assembly_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_pam_assembly_path ON part_assembly_membership__part_assembly_members(assembly_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_pam_drw_path ON part_assembly_membership__part_assembly_members(drw_path(255));");

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS part_assembly_membership__assembly_registry (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    assembly_name TEXT NOT NULL,
                    assembly_path TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_ar_assembly_name ON part_assembly_membership__assembly_registry(assembly_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_ar_assembly_path ON part_assembly_membership__assembly_registry(assembly_path(255));");
        }

        public void UpsertMembership(
            string partName,
            string partPath,
            string assemblyPath,
            string? drwPath = null)
        {
            string normalizedPart = NormalizePartPath(partPath);
            string normalizedAssembly = NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalizedPart) || string.IsNullOrWhiteSpace(normalizedAssembly))
            {
                return;
            }

            string assemblyName = Path.GetFileNameWithoutExtension(normalizedAssembly);
            string name = (partName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                name = Path.GetFileNameWithoutExtension(normalizedPart);
            }

            string? normalizedDrw = NormalizeOptionalPath(drwPath);
            if (string.IsNullOrWhiteSpace(normalizedDrw))
            {
                normalizedDrw = TryGuessDrwPath(normalizedPart);
            }

            if (_useRemote)
            {
                lock (_writeLock)
                {
                    UpsertMembershipRemote(name, normalizedPart, normalizedDrw, assemblyName, normalizedAssembly);
                }
                return;
            }

            lock (_writeLock)
            {
                using var connection = new SQLiteConnection(_connectionString);
                connection.Open();
                using var tx = connection.BeginTransaction();

                RegisterAssembly(connection, tx, assemblyName, normalizedAssembly);

                const string upsertMember = @"
                    INSERT INTO part_assembly_members
                        (part_name, part_path, drw_path, assembly_name, assembly_path, updated_at)
                    VALUES
                        (@part_name, @part_path, @drw_path, @assembly_name, @assembly_path, datetime('now','localtime'))
                    ON CONFLICT(part_path, assembly_path) DO UPDATE SET
                        part_name = excluded.part_name,
                        drw_path = COALESCE(excluded.drw_path, part_assembly_members.drw_path),
                        assembly_name = excluded.assembly_name,
                        updated_at = excluded.updated_at;";
                using (var cmd = new SQLiteCommand(upsertMember, connection, tx))
                {
                    cmd.Parameters.AddWithValue("@part_name", name);
                    cmd.Parameters.AddWithValue("@part_path", normalizedPart);
                    cmd.Parameters.AddWithValue("@drw_path", (object?)normalizedDrw ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@assembly_name", assemblyName);
                    cmd.Parameters.AddWithValue("@assembly_path", normalizedAssembly);
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public void UpsertBatch(string assemblyPath, IEnumerable<BomPartExportInfo> parts)
        {
            string normalizedAssembly = NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalizedAssembly) || parts == null)
            {
                return;
            }

            string assemblyName = Path.GetFileNameWithoutExtension(normalizedAssembly);
            var validParts = parts
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.PartPath))
                .ToList();
            if (validParts.Count == 0)
            {
                return;
            }

            if (_useRemote)
            {
                lock (_writeLock)
                {
                    UpsertBatchRemote(normalizedAssembly, assemblyName, validParts);
                }
                return;
            }

            lock (_writeLock)
            {
                using var connection = new SQLiteConnection(_connectionString);
                connection.Open();
                using var tx = connection.BeginTransaction();

                RegisterAssembly(connection, tx, assemblyName, normalizedAssembly);

                const string upsertMember = @"
                    INSERT INTO part_assembly_members
                        (part_name, part_path, drw_path, assembly_name, assembly_path, updated_at)
                    VALUES
                        (@part_name, @part_path, @drw_path, @assembly_name, @assembly_path, datetime('now','localtime'))
                    ON CONFLICT(part_path, assembly_path) DO UPDATE SET
                        part_name = excluded.part_name,
                        drw_path = COALESCE(excluded.drw_path, part_assembly_members.drw_path),
                        assembly_name = excluded.assembly_name,
                        updated_at = excluded.updated_at;";

                foreach (BomPartExportInfo part in validParts)
                {
                    string normalizedPart = NormalizePartPath(part.PartPath);
                    if (string.IsNullOrWhiteSpace(normalizedPart))
                    {
                        continue;
                    }

                    string name = (part.PartName ?? string.Empty).Trim();
                    if (name.Length == 0)
                    {
                        name = Path.GetFileNameWithoutExtension(normalizedPart);
                    }

                    string? normalizedDrw = TryGuessDrwPath(normalizedPart);

                    using var cmd = new SQLiteCommand(upsertMember, connection, tx);
                    cmd.Parameters.AddWithValue("@part_name", name);
                    cmd.Parameters.AddWithValue("@part_path", normalizedPart);
                    cmd.Parameters.AddWithValue("@drw_path", (object?)normalizedDrw ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@assembly_name", assemblyName);
                    cmd.Parameters.AddWithValue("@assembly_path", normalizedAssembly);
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public bool TryResolveAssemblyPathByPartPath(string partPath, out string assemblyPath)
        {
            assemblyPath = string.Empty;
            string normalizedPart = NormalizePartPath(partPath);
            if (string.IsNullOrWhiteSpace(normalizedPart))
            {
                return false;
            }

            if (_useRemote)
            {
                return TryResolveAssemblyPathByPartPathRemote(normalizedPart, out assemblyPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                @"SELECT assembly_path FROM part_assembly_members
                  WHERE part_path = @part_path
                  ORDER BY updated_at DESC, id DESC
                  LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@part_path", normalizedPart);
            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return false;
            }

            assemblyPath = value.ToString()?.Trim() ?? string.Empty;
            return assemblyPath.Length > 0 && File.Exists(assemblyPath);
        }

        public bool TryResolveAssemblyPathByAssemblyName(string assemblyName, string? hintPartPath, out string assemblyPath)
        {
            assemblyPath = string.Empty;
            string name = NormalizeAssemblyName(assemblyName);
            if (name.Length == 0)
            {
                return false;
            }

            if (_useRemote)
            {
                return TryResolveAssemblyPathByAssemblyNameRemote(name, hintPartPath, out assemblyPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            if (!string.IsNullOrWhiteSpace(hintPartPath))
            {
                string normalizedPart = NormalizePartPath(hintPartPath);
                if (normalizedPart.Length > 0)
                {
                    using var byPart = new SQLiteCommand(
                        @"SELECT assembly_path FROM part_assembly_members
                          WHERE part_path = @part_path
                            AND assembly_name = @assembly_name COLLATE NOCASE
                          ORDER BY updated_at DESC, id DESC
                          LIMIT 1",
                        connection);
                    byPart.Parameters.AddWithValue("@part_path", normalizedPart);
                    byPart.Parameters.AddWithValue("@assembly_name", name);
                    object? direct = byPart.ExecuteScalar();
                    if (direct != null && direct != DBNull.Value)
                    {
                        assemblyPath = direct.ToString()?.Trim() ?? string.Empty;
                        if (assemblyPath.Length > 0 && File.Exists(assemblyPath))
                        {
                            return true;
                        }
                    }
                }
            }

            var candidates = new List<string>();
            using (var cmd = new SQLiteCommand(
                       @"SELECT assembly_path FROM assembly_registry
                         WHERE assembly_name = @assembly_name COLLATE NOCASE
                         ORDER BY updated_at DESC, id DESC",
                       connection))
            {
                cmd.Parameters.AddWithValue("@assembly_name", name);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        candidates.Add(reader.GetString(0));
                    }
                }
            }

            if (candidates.Count == 0)
            {
                using var fallback = new SQLiteCommand(
                    @"SELECT assembly_path FROM part_assembly_members
                      WHERE assembly_name = @assembly_name COLLATE NOCASE
                      ORDER BY updated_at DESC, id DESC",
                    connection);
                fallback.Parameters.AddWithValue("@assembly_name", name);
                using var reader = fallback.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        candidates.Add(reader.GetString(0));
                    }
                }
            }

            candidates = candidates
                .Select(NormalizeAssemblyPath)
                .Where(p => p.Length > 0 && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count == 0)
            {
                return false;
            }

            if (candidates.Count == 1)
            {
                assemblyPath = candidates[0];
                return true;
            }

            string? hintDir = string.IsNullOrWhiteSpace(hintPartPath)
                ? null
                : Path.GetDirectoryName(NormalizePartPath(hintPartPath));
            if (!string.IsNullOrWhiteSpace(hintDir))
            {
                foreach (string candidate in candidates)
                {
                    string? asmDir = Path.GetDirectoryName(candidate);
                    if (string.IsNullOrWhiteSpace(asmDir))
                    {
                        continue;
                    }

                    if (hintDir.StartsWith(asmDir, StringComparison.OrdinalIgnoreCase))
                    {
                        assemblyPath = candidate;
                        return true;
                    }
                }
            }

            assemblyPath = candidates[0];
            return true;
        }

        public List<PartAssemblyMembershipRecord> Query(string? search, int limit = 500)
        {
            if (_useRemote)
            {
                return QueryRemote(search, limit);
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            string sql = @"
                SELECT id, part_name, part_path, drw_path, assembly_name, assembly_path, updated_at
                FROM part_assembly_members";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? string.Empty).Trim();
            if (q.Length > 0)
            {
                sql += @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR part_path LIKE @q COLLATE NOCASE
                   OR drw_path LIKE @q COLLATE NOCASE
                   OR assembly_name LIKE @q COLLATE NOCASE
                   OR assembly_path LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY updated_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartAssemblyMembershipRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new PartAssemblyMembershipRecord
                {
                    Id = reader.GetInt64(0),
                    PartName = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    PartPath = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    DrwPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                    AssemblyName = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    AssemblyPath = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    UpdatedAt = reader.IsDBNull(6) ? "" : reader.GetString(6),
                });
            }

            return rows;
        }

        private void RegisterAssemblyRemote(string assemblyName, string assemblyPath)
        {
            if (_remote == null)
            {
                return;
            }

            _remote.DeleteWhere(RegistryRemoteTableName, "assembly_path", assemblyPath, 10);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var columns = new List<string> { "assembly_name", "assembly_path", "updated_at" };
            var row = new Dictionary<string, object?>
            {
                ["assembly_name"] = assemblyName,
                ["assembly_path"] = assemblyPath,
                ["updated_at"] = now
            };
            _remote.InsertBatch(RegistryRemoteTableName, columns, new List<Dictionary<string, object?>> { row });
        }

        private void UpsertMemberRemote(string name, string normalizedPart, string? normalizedDrw, string assemblyName, string normalizedAssembly)
        {
            if (_remote == null)
            {
                return;
            }

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            long existingId = 0;
            JArray? existing = _remote.SelectWhere(MembersRemoteTableName, "part_path", normalizedPart, 200);
            if (existing != null)
            {
                foreach (JToken t in existing)
                {
                    if (string.Equals(t["assembly_path"]?.Value<string>(), normalizedAssembly, StringComparison.OrdinalIgnoreCase))
                    {
                        existingId = t["id"]?.Value<long>() ?? 0;
                        break;
                    }
                }
            }

            var set = new Dictionary<string, object?>
            {
                ["part_name"] = name,
                ["part_path"] = normalizedPart,
                ["drw_path"] = normalizedDrw,
                ["assembly_name"] = assemblyName,
                ["assembly_path"] = normalizedAssembly,
                ["updated_at"] = now
            };

            if (existingId > 0)
            {
                _remote.UpdateWhere(MembersRemoteTableName, set, "id", existingId.ToString());
                return;
            }

            var columns = new List<string>(set.Keys);
            _remote.InsertBatch(MembersRemoteTableName, columns, new List<Dictionary<string, object?>> { set });
        }

        private void UpsertMembershipRemote(string name, string normalizedPart, string? normalizedDrw, string assemblyName, string normalizedAssembly)
        {
            RegisterAssemblyRemote(assemblyName, normalizedAssembly);
            UpsertMemberRemote(name, normalizedPart, normalizedDrw, assemblyName, normalizedAssembly);
        }

        private void UpsertBatchRemote(string normalizedAssembly, string assemblyName, List<BomPartExportInfo> validParts)
        {
            if (_remote == null)
            {
                return;
            }

            RegisterAssemblyRemote(assemblyName, normalizedAssembly);
            _remote.DeleteWhere(MembersRemoteTableName, "assembly_path", normalizedAssembly, 100000);

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var columns = new List<string> { "part_name", "part_path", "drw_path", "assembly_name", "assembly_path", "updated_at" };
            var rows = new List<Dictionary<string, object?>>();
            foreach (BomPartExportInfo part in validParts)
            {
                string partPath = NormalizePartPath(part.PartPath);
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    continue;
                }

                string name = (part.PartName ?? string.Empty).Trim();
                if (name.Length == 0)
                {
                    name = Path.GetFileNameWithoutExtension(partPath);
                }

                string? drw = TryGuessDrwPath(partPath);
                rows.Add(new Dictionary<string, object?>
                {
                    ["part_name"] = name,
                    ["part_path"] = partPath,
                    ["drw_path"] = drw,
                    ["assembly_name"] = assemblyName,
                    ["assembly_path"] = normalizedAssembly,
                    ["updated_at"] = now
                });
            }

            if (rows.Count > 0)
            {
                _remote.InsertBatch(MembersRemoteTableName, columns, rows);
            }
        }

        private bool TryResolveAssemblyPathByPartPathRemote(string normalizedPart, out string assemblyPath)
        {
            assemblyPath = string.Empty;
            if (_remote == null)
            {
                return false;
            }

            JArray? rows = _remote.SelectWhere(MembersRemoteTableName, "part_path", normalizedPart, 1000);
            if (rows == null)
            {
                return false;
            }

            var candidates = new List<PartAssemblyMembershipRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    candidates.Add(ReadRemoteRow(o));
                }
            }

            candidates = candidates
                .OrderByDescending(r => r.UpdatedAt)
                .ThenByDescending(r => r.Id)
                .ToList();

            foreach (PartAssemblyMembershipRecord r in candidates)
            {
                string p = r.AssemblyPath.Trim();
                if (p.Length > 0 && File.Exists(p))
                {
                    assemblyPath = p;
                    return true;
                }
            }

            return false;
        }

        private bool TryResolveAssemblyPathByAssemblyNameRemote(string name, string? hintPartPath, out string assemblyPath)
        {
            assemblyPath = string.Empty;
            if (_remote == null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(hintPartPath))
            {
                string normalizedPart = NormalizePartPath(hintPartPath);
                if (!string.IsNullOrWhiteSpace(normalizedPart))
                {
                    JArray? byPart = _remote.SelectWhere(MembersRemoteTableName, "part_path", normalizedPart, 1000);
                    if (byPart != null)
                    {
                        PartAssemblyMembershipRecord? direct = byPart
                            .OfType<JObject>()
                            .Select(ReadRemoteRow)
                            .Where(r => string.Equals(r.AssemblyName, name, StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(r => r.UpdatedAt)
                            .ThenByDescending(r => r.Id)
                            .FirstOrDefault();
                        if (direct != null)
                        {
                            string p = direct.AssemblyPath.Trim();
                            if (p.Length > 0 && File.Exists(p))
                            {
                                assemblyPath = p;
                                return true;
                            }
                        }
                    }
                }
            }

            var candidates = new List<string>();
            JArray? registryRows = _remote.SelectWhere(RegistryRemoteTableName, "assembly_name", name, 5000);
            if (registryRows != null)
            {
                candidates.AddRange(registryRows.OfType<JObject>().Select(ReadRemoteRow).Select(r => r.AssemblyPath));
            }

            if (candidates.Count == 0)
            {
                JArray? memberRows = _remote.SelectWhere(MembersRemoteTableName, "assembly_name", name, 5000);
                if (memberRows != null)
                {
                    candidates.AddRange(memberRows.OfType<JObject>().Select(ReadRemoteRow).Select(r => r.AssemblyPath));
                }
            }

            candidates = candidates
                .Select(NormalizeAssemblyPath)
                .Where(p => p.Length > 0 && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count == 0)
            {
                return false;
            }

            if (candidates.Count == 1)
            {
                assemblyPath = candidates[0];
                return true;
            }

            string? hintDir = string.IsNullOrWhiteSpace(hintPartPath)
                ? null
                : Path.GetDirectoryName(NormalizePartPath(hintPartPath));
            if (!string.IsNullOrWhiteSpace(hintDir))
            {
                foreach (string candidate in candidates)
                {
                    string? asmDir = Path.GetDirectoryName(candidate);
                    if (string.IsNullOrWhiteSpace(asmDir))
                    {
                        continue;
                    }

                    if (hintDir.StartsWith(asmDir, StringComparison.OrdinalIgnoreCase))
                    {
                        assemblyPath = candidate;
                        return true;
                    }
                }
            }

            assemblyPath = candidates[0];
            return true;
        }

        private List<PartAssemblyMembershipRecord> QueryRemote(string? search, int limit)
        {
            if (_remote == null)
            {
                return new List<PartAssemblyMembershipRecord>();
            }

            JArray? rows = _remote.SelectAll(MembersRemoteTableName);
            if (rows == null)
            {
                return new List<PartAssemblyMembershipRecord>();
            }

            var all = rows.OfType<JObject>().Select(ReadRemoteRow).ToList();
            string q = (search ?? string.Empty).Trim().ToLowerInvariant();
            if (q.Length > 0)
            {
                all = all.Where(r =>
                    (r.PartName ?? string.Empty).ToLowerInvariant().Contains(q) ||
                    (r.PartPath ?? string.Empty).ToLowerInvariant().Contains(q) ||
                    (r.DrwPath ?? string.Empty).ToLowerInvariant().Contains(q) ||
                    (r.AssemblyName ?? string.Empty).ToLowerInvariant().Contains(q) ||
                    (r.AssemblyPath ?? string.Empty).ToLowerInvariant().Contains(q)
                ).ToList();
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            return all
                .OrderByDescending(r => r.UpdatedAt)
                .ThenByDescending(r => r.Id)
                .Take(safeLimit)
                .ToList();
        }

        private static PartAssemblyMembershipRecord ReadRemoteRow(JObject o)
        {
            return new PartAssemblyMembershipRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                PartName = o["part_name"]?.Value<string>() ?? "",
                PartPath = o["part_path"]?.Value<string>() ?? "",
                DrwPath = o["drw_path"]?.Value<string>(),
                AssemblyName = o["assembly_name"]?.Value<string>() ?? "",
                AssemblyPath = o["assembly_path"]?.Value<string>() ?? "",
                UpdatedAt = o["updated_at"]?.Value<string>() ?? ""
            };
        }

        private static void RegisterAssembly(SQLiteConnection connection, SQLiteTransaction tx, string assemblyName, string assemblyPath)
        {
            const string sql = @"
                INSERT INTO assembly_registry (assembly_name, assembly_path, updated_at)
                VALUES (@assembly_name, @assembly_path, datetime('now','localtime'))
                ON CONFLICT(assembly_path) DO UPDATE SET
                    assembly_name = excluded.assembly_name,
                    updated_at = excluded.updated_at;";
            using var cmd = new SQLiteCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue("@assembly_name", assemblyName);
            cmd.Parameters.AddWithValue("@assembly_path", assemblyPath);
            cmd.ExecuteNonQuery();
        }

        private static string? TryGuessDrwPath(string partPath)
        {
            string? dir = Path.GetDirectoryName(partPath);
            if (string.IsNullOrEmpty(dir))
            {
                return null;
            }

            string drw = Path.Combine(dir, Path.GetFileNameWithoutExtension(partPath) + ".slddrw");
            return File.Exists(drw) ? NormalizeOptionalPath(drw) : null;
        }

        private static string NormalizeAssemblyName(string? assemblyNameOrPath)
        {
            string trimmed = (assemblyNameOrPath ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                if (trimmed.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFileNameWithoutExtension(trimmed);
                }

                return Path.GetFileNameWithoutExtension(trimmed).Length > 0
                    ? Path.GetFileNameWithoutExtension(trimmed)
                    : trimmed;
            }
            catch
            {
                return trimmed;
            }
        }

        internal static string NormalizePartPath(string? partPath)
        {
            string trimmed = (partPath ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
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

        internal static string NormalizeAssemblyPath(string? assemblyPath)
        {
            string trimmed = (assemblyPath ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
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

        private static string? NormalizeOptionalPath(string? path)
        {
            string trimmed = (path ?? string.Empty).Trim();
            if (trimmed.Length == 0)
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

    public static class PartAssemblyMembershipIndexer
    {
        private static PartAssemblyMembershipDatabase Db => PartAssemblyMembershipDatabase.Shared;

        /// <summary>BOM 导出或任务窗格采集完成后，写入零件 → 所属装配体索引。</summary>
        public static void TryIndexFromBom(string assemblyPath, IEnumerable<BomPartExportInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || parts == null)
            {
                return;
            }

            try
            {
                Db.UpsertBatch(assemblyPath, parts);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartAssemblyMembershipIndexer.TryIndexFromBom: {ex.Message}");
                Console.WriteLine($"[part_assembly_membership] 索引写入失败: {ex.Message}");
            }
        }
    }

    /// <summary>drw2dwg 输出根目录：工程图/零件含「所属装配体」时落到装配体侧「钣金\工程图」（散件目录零件除外）。</summary>
    public static class PartAssemblyMembershipResolver
    {
        private static PartAssemblyMembershipDatabase Db => PartAssemblyMembershipDatabase.Shared;

        /// <summary>
        /// 若工程图或引用零件有「所属装配体」，且索引库能解析出装配体 .sldasm 路径，则返回装配体所在目录。
        /// 散件文件夹内的零件/工程图不归集到所属装配体侧，返回 false。
        /// </summary>
        public static bool TryResolveAssemblyDirectoryForDrawing(ModelDoc2 drawingModel, out string? assemblyDirectory)
        {
            assemblyDirectory = null;
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return false;
            }

            string drawingPath = drawingModel.GetPathName()?.Trim() ?? string.Empty;
            string? refPartPath = null;
            string refAssemblyName = string.Empty;
            if (drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refDoc))
            {
                refPartPath = refDoc.GetPathName()?.Trim();
                refAssemblyName = PartCustomProperties.ReadBelongingAssemblyCustomProperty(refDoc)?.Trim() ?? string.Empty;
            }

            // 散件批次目录下的零件：DWG 留在散件侧，不导出到母装配体文件夹
            if (DwgOutputPaths.IsSanjianScopedPath(drawingPath)
                || DwgOutputPaths.IsSanjianScopedPath(refPartPath))
            {
                Console.WriteLine("[DWG输出根] 散件目录零件，跳过所属装配体归集");
                return false;
            }

            string drawingAssemblyName = PartCustomProperties.ReadBelongingAssemblyCustomProperty(drawingModel)?.Trim() ?? string.Empty;
            string assemblyName = drawingAssemblyName.Length > 0 ? drawingAssemblyName : refAssemblyName;
            if (assemblyName.Length == 0 && string.IsNullOrWhiteSpace(refPartPath))
            {
                return false;
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(refPartPath)
                    && Db.TryResolveAssemblyPathByPartPath(refPartPath, out string byPartPath)
                    && TryGetExistingAssemblyDirectory(byPartPath, out assemblyDirectory))
                {
                    return true;
                }

                if (assemblyName.Length > 0
                    && Db.TryResolveAssemblyPathByAssemblyName(assemblyName, refPartPath, out string byName)
                    && TryGetExistingAssemblyDirectory(byName, out assemblyDirectory))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartAssemblyMembershipResolver: {ex.Message}");
            }

            return false;
        }

        private static bool TryGetExistingAssemblyDirectory(string assemblyPath, out string? assemblyDirectory)
        {
            assemblyDirectory = null;
            string normalized = PartAssemblyMembershipDatabase.NormalizeAssemblyPath(assemblyPath);
            if (string.IsNullOrWhiteSpace(normalized) || !File.Exists(normalized))
            {
                return false;
            }

            assemblyDirectory = Path.GetDirectoryName(normalized);
            return !string.IsNullOrWhiteSpace(assemblyDirectory);
        }
    }
}
