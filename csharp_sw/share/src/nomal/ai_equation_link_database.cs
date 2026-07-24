using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace tools
{
    /// <summary>
    /// 一条尺寸-方程式关联记忆记录。
    /// </summary>
    public sealed class AiEquationLinkRecord
    {
        public long Id { get; set; }
        public string PartPath { get; set; } = "";
        public string PartName { get; set; } = "";
        public string FeatureName { get; set; } = "";
        public string FeatureTypeName { get; set; } = "";
        public string DimensionFullName { get; set; } = "";
        public string DimensionName { get; set; } = "";
        public double DimensionValueMm { get; set; }
        public string DimensionType { get; set; } = "";
        public string VariableName { get; set; } = "";
        public string EquationExpression { get; set; } = "";
        public int EquationIndex { get; set; } = -1;
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// AI 方程式关联记忆库：记录哪个零件的哪个特征的什么尺寸被和什么全局变量方程式关联了。
    /// 默认库：<c>E:\my_data\ai_equation_links.db</c>。
    /// </summary>
    public sealed class AiEquationLinkDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("ai_equation_links.db");
        public const string RemoteTableName = "ai_equation_links__ai_equation_links";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;

        public AiEquationLinkDatabase(string? dbPath = null)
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

            _connectionString = $"Data Source={path};Version=3;";
            InitializeDatabase();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS ai_equation_links (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_path TEXT NOT NULL DEFAULT '',
                    part_name TEXT NOT NULL DEFAULT '',
                    feature_name TEXT NOT NULL DEFAULT '',
                    feature_type_name TEXT NOT NULL DEFAULT '',
                    dimension_full_name TEXT NOT NULL DEFAULT '',
                    dimension_name TEXT NOT NULL DEFAULT '',
                    dimension_value_mm REAL NOT NULL DEFAULT 0,
                    dimension_type TEXT NOT NULL DEFAULT '',
                    variable_name TEXT NOT NULL DEFAULT '',
                    equation_expression TEXT NOT NULL DEFAULT '',
                    equation_index INTEGER NOT NULL DEFAULT -1,
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_ael_part_path ON ai_equation_links(part_path COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS idx_ael_dim_full_name ON ai_equation_links(dimension_full_name COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS idx_ael_variable ON ai_equation_links(variable_name COLLATE NOCASE);
                CREATE UNIQUE INDEX IF NOT EXISTS idx_ael_unique ON ai_equation_links(part_path COLLATE NOCASE, dimension_full_name COLLATE NOCASE);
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
                CREATE TABLE IF NOT EXISTS ai_equation_links__ai_equation_links (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    part_path TEXT NOT NULL DEFAULT '',
                    part_name TEXT NOT NULL DEFAULT '',
                    feature_name TEXT NOT NULL DEFAULT '',
                    feature_type_name TEXT NOT NULL DEFAULT '',
                    dimension_full_name TEXT NOT NULL DEFAULT '',
                    dimension_name TEXT NOT NULL DEFAULT '',
                    dimension_value_mm DOUBLE NOT NULL DEFAULT 0,
                    dimension_type TEXT NOT NULL DEFAULT '',
                    variable_name TEXT NOT NULL DEFAULT '',
                    equation_expression TEXT NOT NULL DEFAULT '',
                    equation_index INT NOT NULL DEFAULT -1,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_ael_part_path ON ai_equation_links__ai_equation_links(part_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_ael_dim_full_name ON ai_equation_links__ai_equation_links(dimension_full_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_ael_variable ON ai_equation_links__ai_equation_links(variable_name(255));");
        }

        /// <summary>
        /// 插入或更新一条关联记录（按 part_path + dimension_full_name 去重）。
        /// </summary>
        public long Upsert(AiEquationLinkRecord record)
        {
            string partPath = (record.PartPath ?? "").Trim();
            string dimFullName = (record.DimensionFullName ?? "").Trim();
            if (string.IsNullOrEmpty(partPath) || string.IsNullOrEmpty(dimFullName))
                return 0;

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            if (_useRemote)
            {
                return UpsertRemote(record, partPath, dimFullName, now);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            // 先查是否已存在
            using var checkCmd = new SQLiteCommand(
                "SELECT id FROM ai_equation_links WHERE part_path = @part_path AND dimension_full_name = @dim_full_name COLLATE NOCASE",
                connection);
            checkCmd.Parameters.AddWithValue("@part_path", partPath);
            checkCmd.Parameters.AddWithValue("@dim_full_name", dimFullName);
            object? existing = checkCmd.ExecuteScalar();

            if (existing != null && existing != DBNull.Value)
            {
                // 更新
                long id = Convert.ToInt64(existing);
                using var updateCmd = new SQLiteCommand(@"
                    UPDATE ai_equation_links SET
                        part_name = @part_name,
                        feature_name = @feature_name,
                        feature_type_name = @feature_type_name,
                        dimension_name = @dimension_name,
                        dimension_value_mm = @dimension_value_mm,
                        dimension_type = @dimension_type,
                        variable_name = @variable_name,
                        equation_expression = @equation_expression,
                        equation_index = @equation_index,
                        updated_at = @updated_at
                    WHERE id = @id", connection);
                BindRecord(updateCmd, record, now);
                updateCmd.Parameters.AddWithValue("@id", id);
                updateCmd.ExecuteNonQuery();
                return id;
            }

            // 插入
            using var insertCmd = new SQLiteCommand(@"
                INSERT INTO ai_equation_links
                    (part_path, part_name, feature_name, feature_type_name,
                     dimension_full_name, dimension_name, dimension_value_mm, dimension_type,
                     variable_name, equation_expression, equation_index, created_at, updated_at)
                VALUES
                    (@part_path, @part_name, @feature_name, @feature_type_name,
                     @dimension_full_name, @dimension_name, @dimension_value_mm, @dimension_type,
                     @variable_name, @equation_expression, @equation_index, @created_at, @updated_at);
                SELECT last_insert_rowid();", connection);
            BindRecord(insertCmd, record, now);
            object? rowId = insertCmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        /// <summary>
        /// 按零件路径查询所有关联记录。
        /// </summary>
        public List<AiEquationLinkRecord> QueryByPartPath(string partPath)
        {
            if (_useRemote)
            {
                return QueryByPartPathRemote(partPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT * FROM ai_equation_links
                WHERE part_path = @part_path COLLATE NOCASE
                ORDER BY updated_at DESC", connection);
            cmd.Parameters.AddWithValue("@part_path", (partPath ?? "").Trim());
            return ReadAll(cmd);
        }

        /// <summary>
        /// 模糊搜索关联记录。
        /// </summary>
        public List<AiEquationLinkRecord> QueryRecent(int limit = 500, string? search = null)
        {
            if (_useRemote)
            {
                return QueryRecentRemote(limit, search);
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = "SELECT * FROM ai_equation_links";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE part_path LIKE @q COLLATE NOCASE
                   OR part_name LIKE @q COLLATE NOCASE
                   OR feature_name LIKE @q COLLATE NOCASE
                   OR dimension_full_name LIKE @q COLLATE NOCASE
                   OR variable_name LIKE @q COLLATE NOCASE
                   OR equation_expression LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }
            sql += " ORDER BY updated_at DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);
            return ReadAll(cmd);
        }

        /// <summary>
        /// 按尺寸全名查询关联（跨所有零件）。
        /// </summary>
        public List<AiEquationLinkRecord> QueryByDimensionFullName(string dimensionFullName)
        {
            if (_useRemote)
            {
                return QueryByDimensionFullNameRemote(dimensionFullName);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT * FROM ai_equation_links
                WHERE dimension_full_name = @dim_full_name COLLATE NOCASE
                ORDER BY updated_at DESC", connection);
            cmd.Parameters.AddWithValue("@dim_full_name", (dimensionFullName ?? "").Trim());
            return ReadAll(cmd);
        }

        /// <summary>
        /// 删除指定零件路径下的所有关联记录。
        /// </summary>
        public int DeleteByPartPath(string partPath)
        {
            if (_useRemote)
            {
                return DeleteByPartPathRemote(partPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "DELETE FROM ai_equation_links WHERE part_path = @part_path COLLATE NOCASE",
                connection);
            cmd.Parameters.AddWithValue("@part_path", (partPath ?? "").Trim());
            return cmd.ExecuteNonQuery();
        }

        private long UpsertRemote(AiEquationLinkRecord record, string partPath, string dimFullName, string now)
        {
            if (_remote == null)
            {
                return 0;
            }

            long existingId = 0;
            JArray? existingRows = _remote.SelectWhere(RemoteTableName, "part_path", partPath, 200);
            if (existingRows != null)
            {
                foreach (JToken t in existingRows)
                {
                    string? rowDim = t["dimension_full_name"]?.Value<string>();
                    if (string.Equals(rowDim, dimFullName, StringComparison.OrdinalIgnoreCase))
                    {
                        existingId = t["id"]?.Value<long>() ?? 0;
                        break;
                    }
                }
            }

            var set = new Dictionary<string, object?>
            {
                ["part_name"] = (record.PartName ?? "").Trim(),
                ["feature_name"] = (record.FeatureName ?? "").Trim(),
                ["feature_type_name"] = (record.FeatureTypeName ?? "").Trim(),
                ["dimension_name"] = (record.DimensionName ?? "").Trim(),
                ["dimension_value_mm"] = record.DimensionValueMm,
                ["dimension_type"] = (record.DimensionType ?? "").Trim(),
                ["variable_name"] = (record.VariableName ?? "").Trim(),
                ["equation_expression"] = (record.EquationExpression ?? "").Trim(),
                ["equation_index"] = record.EquationIndex,
                ["updated_at"] = now
            };

            if (existingId > 0)
            {
                _remote.UpdateWhere(RemoteTableName, set, "id", existingId.ToString());
                return existingId;
            }

            set["part_path"] = partPath;
            set["dimension_full_name"] = dimFullName;
            set["created_at"] = string.IsNullOrWhiteSpace(record.CreatedAt) ? now : record.CreatedAt;

            var columns = new List<string>(set.Keys);
            int inserted = _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { set });
            if (inserted <= 0)
            {
                return 0;
            }

            long id = 0;
            JArray? rows = _remote.SelectWhere(RemoteTableName, "part_path", partPath, 200);
            if (rows != null)
            {
                foreach (JToken t in rows)
                {
                    string? rowDim = t["dimension_full_name"]?.Value<string>();
                    if (string.Equals(rowDim, dimFullName, StringComparison.OrdinalIgnoreCase))
                    {
                        id = Math.Max(id, t["id"]?.Value<long>() ?? 0);
                    }
                }
            }
            return id;
        }

        private List<AiEquationLinkRecord> QueryByPartPathRemote(string partPath)
        {
            if (_remote == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            JArray? rows = _remote.SelectWhere(RemoteTableName, "part_path", partPath.Trim(), 5000);
            if (rows == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            var all = new List<AiEquationLinkRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    all.Add(ReadRemoteRow(o));
                }
            }
            return all.OrderByDescending(r => r.UpdatedAt).ToList();
        }

        private List<AiEquationLinkRecord> QueryByDimensionFullNameRemote(string dimensionFullName)
        {
            if (_remote == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            string dim = (dimensionFullName ?? "").Trim();
            JArray? rows = _remote.SelectWhere(RemoteTableName, "dimension_full_name", dim, 5000);
            if (rows == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            var all = new List<AiEquationLinkRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    all.Add(ReadRemoteRow(o));
                }
            }
            return all.OrderByDescending(r => r.UpdatedAt).ToList();
        }

        private List<AiEquationLinkRecord> QueryRecentRemote(int limit, string? search)
        {
            if (_remote == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return new List<AiEquationLinkRecord>();
            }

            var all = new List<AiEquationLinkRecord>();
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
                    (r.PartPath ?? "").ToLowerInvariant().Contains(q) ||
                    (r.PartName ?? "").ToLowerInvariant().Contains(q) ||
                    (r.FeatureName ?? "").ToLowerInvariant().Contains(q) ||
                    (r.DimensionFullName ?? "").ToLowerInvariant().Contains(q) ||
                    (r.VariableName ?? "").ToLowerInvariant().Contains(q) ||
                    (r.EquationExpression ?? "").ToLowerInvariant().Contains(q)
                ).ToList();
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            return all
                .OrderByDescending(r => r.UpdatedAt)
                .Take(safeLimit)
                .ToList();
        }

        private int DeleteByPartPathRemote(string partPath)
        {
            if (_remote == null)
            {
                return 0;
            }

            return _remote.DeleteWhere(RemoteTableName, "part_path", partPath.Trim(), 100000);
        }

        private static AiEquationLinkRecord ReadRemoteRow(JObject o)
        {
            return new AiEquationLinkRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                PartPath = o["part_path"]?.Value<string>() ?? "",
                PartName = o["part_name"]?.Value<string>() ?? "",
                FeatureName = o["feature_name"]?.Value<string>() ?? "",
                FeatureTypeName = o["feature_type_name"]?.Value<string>() ?? "",
                DimensionFullName = o["dimension_full_name"]?.Value<string>() ?? "",
                DimensionName = o["dimension_name"]?.Value<string>() ?? "",
                DimensionValueMm = o["dimension_value_mm"]?.Value<double>() ?? 0,
                DimensionType = o["dimension_type"]?.Value<string>() ?? "",
                VariableName = o["variable_name"]?.Value<string>() ?? "",
                EquationExpression = o["equation_expression"]?.Value<string>() ?? "",
                EquationIndex = o["equation_index"]?.Value<int>() ?? -1,
                CreatedAt = o["created_at"]?.Value<string>() ?? "",
                UpdatedAt = o["updated_at"]?.Value<string>() ?? ""
            };
        }

        private static void BindRecord(SQLiteCommand cmd, AiEquationLinkRecord record, string timestamp)
        {
            cmd.Parameters.AddWithValue("@part_path", (record.PartPath ?? "").Trim());
            cmd.Parameters.AddWithValue("@part_name", (record.PartName ?? "").Trim());
            cmd.Parameters.AddWithValue("@feature_name", (record.FeatureName ?? "").Trim());
            cmd.Parameters.AddWithValue("@feature_type_name", (record.FeatureTypeName ?? "").Trim());
            cmd.Parameters.AddWithValue("@dimension_full_name", (record.DimensionFullName ?? "").Trim());
            cmd.Parameters.AddWithValue("@dimension_name", (record.DimensionName ?? "").Trim());
            cmd.Parameters.AddWithValue("@dimension_value_mm", record.DimensionValueMm);
            cmd.Parameters.AddWithValue("@dimension_type", (record.DimensionType ?? "").Trim());
            cmd.Parameters.AddWithValue("@variable_name", (record.VariableName ?? "").Trim());
            cmd.Parameters.AddWithValue("@equation_expression", (record.EquationExpression ?? "").Trim());
            cmd.Parameters.AddWithValue("@equation_index", record.EquationIndex);
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt) ? timestamp : record.CreatedAt);
            cmd.Parameters.AddWithValue("@updated_at", string.IsNullOrWhiteSpace(record.UpdatedAt) ? timestamp : record.UpdatedAt);
        }

        private static List<AiEquationLinkRecord> ReadAll(SQLiteCommand cmd)
        {
            var rows = new List<AiEquationLinkRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRow(reader));
            }
            return rows;
        }

        private static AiEquationLinkRecord ReadRow(SQLiteDataReader reader)
        {
            static string Str(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? "" : r.GetString(r.GetOrdinal(col));

            return new AiEquationLinkRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                PartPath = Str(reader, "part_path"),
                PartName = Str(reader, "part_name"),
                FeatureName = Str(reader, "feature_name"),
                FeatureTypeName = Str(reader, "feature_type_name"),
                DimensionFullName = Str(reader, "dimension_full_name"),
                DimensionName = Str(reader, "dimension_name"),
                DimensionValueMm = reader.GetDouble(reader.GetOrdinal("dimension_value_mm")),
                DimensionType = Str(reader, "dimension_type"),
                VariableName = Str(reader, "variable_name"),
                EquationExpression = Str(reader, "equation_expression"),
                EquationIndex = reader.GetInt32(reader.GetOrdinal("equation_index")),
                CreatedAt = Str(reader, "created_at"),
                UpdatedAt = Str(reader, "updated_at"),
            };
        }
    }
}
