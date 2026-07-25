using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public static class PartDimensionChangeMatchTypes
    {
        public const string FunctionalComponentContains = "functional_component_contains";
        public const string PartNameContains = "part_name_contains";
        public const string FunctionalComponentExact = "functional_component_exact";
    }

    public static class PartDimensionChangeGeometryTypes
    {
        public const string CircleDiameter = "circle_diameter";
    }

    public sealed class PartDimensionChangeRecord
    {
        public long Id { get; set; }
        public string MatchKey { get; set; } = "";
        public string MatchType { get; set; } = PartDimensionChangeMatchTypes.FunctionalComponentContains;
        public string FeatureDescription { get; set; } = "";
        public string GeometryType { get; set; } = PartDimensionChangeGeometryTypes.CircleDiameter;
        public double OldValueMm { get; set; }
        public double NewValueMm { get; set; }
        public double ToleranceMm { get; set; } = 0.05;
        public string? Note { get; set; }
        public bool Enabled { get; set; } = true;
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
    }

    public sealed class PartDimensionChangeHit
    {
        public PartDimensionChangeRecord Record { get; set; } = new();
        public List<double> FoundOldDiametersMm { get; set; } = new();
    }

    /// <summary>
    /// 模型尺寸变更记录库：按功能构件/零件名匹配规则，在拓扑中检查是否仍残留旧直径圆孔。
    /// 默认库：<c>E:\my_data\part_dimension_changes.db</c>。
    /// </summary>
    public sealed class PartDimensionChangeDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("part_dimension_changes.db");
        public const string RemoteTableName = "part_dimension_changes__dimension_change_records";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;

        public PartDimensionChangeDatabase(string? dbPath = null)
        {
            _useRemote = true;
            if (_useRemote)
            {
                _remote = new ApiDbProxyClient();
                _connectionString = string.Empty;
                EnsureRemoteTable();
                SeedDefaultsIfEmpty();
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
            SeedDefaultsIfEmpty();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS dimension_change_records (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    match_key TEXT NOT NULL,
                    match_type TEXT NOT NULL DEFAULT 'functional_component_contains',
                    feature_description TEXT NOT NULL DEFAULT '',
                    geometry_type TEXT NOT NULL DEFAULT 'circle_diameter',
                    old_value_mm REAL NOT NULL,
                    new_value_mm REAL NOT NULL,
                    tolerance_mm REAL NOT NULL DEFAULT 0.05,
                    note TEXT,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_dcr_match_key ON dimension_change_records(match_key COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS idx_dcr_enabled ON dimension_change_records(enabled);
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
                CREATE TABLE IF NOT EXISTS part_dimension_changes__dimension_change_records (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    match_key TEXT NOT NULL,
                    match_type TEXT NOT NULL DEFAULT 'functional_component_contains',
                    feature_description TEXT NOT NULL DEFAULT '',
                    geometry_type TEXT NOT NULL DEFAULT 'circle_diameter',
                    old_value_mm DOUBLE NOT NULL,
                    new_value_mm DOUBLE NOT NULL,
                    tolerance_mm DOUBLE NOT NULL DEFAULT 0.05,
                    note TEXT,
                    enabled INT NOT NULL DEFAULT 1,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_dcr_match_key ON part_dimension_changes__dimension_change_records(match_key(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_dcr_enabled ON part_dimension_changes__dimension_change_records(enabled);");
        }

        private void SeedDefaultsIfEmpty()
        {
            if (CountAll() > 0)
            {
                return;
            }

            Insert(
                new PartDimensionChangeRecord
                {
                    MatchKey = "固定梁",
                    MatchType = PartDimensionChangeMatchTypes.FunctionalComponentContains,
                    FeatureDescription = "滚筒固定孔",
                    GeometryType = PartDimensionChangeGeometryTypes.CircleDiameter,
                    OldValueMm = 8,
                    NewValueMm = 8.2,
                    ToleranceMm = 0.05,
                    Note = "内置示例：固定梁滚筒固定孔由 Ø8 改为 Ø8.2",
                    Enabled = true,
                });
        }

        public long Insert(PartDimensionChangeRecord record)
        {
            string matchKey = (record.MatchKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(matchKey))
            {
                return 0;
            }

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            if (_useRemote)
            {
                return InsertRemote(record, matchKey, now);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                INSERT INTO dimension_change_records
                    (match_key, match_type, feature_description, geometry_type,
                     old_value_mm, new_value_mm, tolerance_mm, note, enabled, created_at, updated_at)
                VALUES
                    (@match_key, @match_type, @feature_description, @geometry_type,
                     @old_value_mm, @new_value_mm, @tolerance_mm, @note, @enabled, @created_at, @updated_at);
                SELECT last_insert_rowid();";
            using var cmd = new SQLiteCommand(sql, connection);
            BindRecord(cmd, record, now);
            object? rowId = cmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        public List<PartDimensionChangeRecord> QueryEnabled()
        {
            if (_useRemote)
            {
                return QueryEnabledRemote();
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                @"SELECT id, match_key, match_type, feature_description, geometry_type,
                         old_value_mm, new_value_mm, tolerance_mm, note, enabled, created_at, updated_at
                  FROM dimension_change_records
                  WHERE enabled = 1
                  ORDER BY id ASC",
                connection);
            return ReadAll(cmd);
        }

        public List<PartDimensionChangeRecord> QueryRecent(int limit = 500, string? search = null)
        {
            if (_useRemote)
            {
                return QueryRecentRemote(limit, search);
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                SELECT id, match_key, match_type, feature_description, geometry_type,
                       old_value_mm, new_value_mm, tolerance_mm, note, enabled, created_at, updated_at
                FROM dimension_change_records";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += @"
                WHERE match_key LIKE @q COLLATE NOCASE
                   OR feature_description LIKE @q COLLATE NOCASE
                   OR note LIKE @q COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY updated_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);
            return ReadAll(cmd);
        }

        private int CountAll()
        {
            if (_useRemote)
            {
                return _remote?.TableInfo(RemoteTableName).RowCount ?? 0;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand("SELECT COUNT(1) FROM dimension_change_records", connection);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }

        private long InsertRemote(PartDimensionChangeRecord record, string matchKey, string timestamp)
        {
            if (_remote == null)
            {
                return 0;
            }

            var columns = new List<string>
            {
                "match_key", "match_type", "feature_description", "geometry_type",
                "old_value_mm", "new_value_mm", "tolerance_mm", "note", "enabled", "created_at", "updated_at"
            };
            var row = new Dictionary<string, object?>
            {
                ["match_key"] = matchKey,
                ["match_type"] = NormalizeMatchType(record.MatchType),
                ["feature_description"] = record.FeatureDescription ?? "",
                ["geometry_type"] = NormalizeGeometryType(record.GeometryType),
                ["old_value_mm"] = record.OldValueMm,
                ["new_value_mm"] = record.NewValueMm,
                ["tolerance_mm"] = record.ToleranceMm > 0 ? record.ToleranceMm : 0.05,
                ["note"] = record.Note,
                ["enabled"] = record.Enabled ? 1 : 0,
                ["created_at"] = string.IsNullOrWhiteSpace(record.CreatedAt) ? timestamp : record.CreatedAt,
                ["updated_at"] = string.IsNullOrWhiteSpace(record.UpdatedAt) ? timestamp : record.UpdatedAt
            };

            int inserted = _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { row });
            if (inserted <= 0)
            {
                return 0;
            }

            long id = 0;
            JArray? rows = _remote.SelectWhere(RemoteTableName, "match_key", matchKey, 100);
            if (rows != null)
            {
                foreach (JToken t in rows)
                {
                    id = Math.Max(id, t["id"]?.Value<long>() ?? 0);
                }
            }
            return id;
        }

        private List<PartDimensionChangeRecord> QueryEnabledRemote()
        {
            if (_remote == null)
            {
                return new List<PartDimensionChangeRecord>();
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return new List<PartDimensionChangeRecord>();
            }

            var all = new List<PartDimensionChangeRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    all.Add(ReadRemoteRow(o));
                }
            }
            return all
                .Where(r => r.Enabled)
                .OrderBy(r => r.Id)
                .ToList();
        }

        private List<PartDimensionChangeRecord> QueryRecentRemote(int limit, string? search)
        {
            if (_remote == null)
            {
                return new List<PartDimensionChangeRecord>();
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return new List<PartDimensionChangeRecord>();
            }

            var all = new List<PartDimensionChangeRecord>();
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
                    (r.MatchKey ?? "").ToLowerInvariant().Contains(q) ||
                    (r.FeatureDescription ?? "").ToLowerInvariant().Contains(q) ||
                    (r.Note ?? "").ToLowerInvariant().Contains(q)
                ).ToList();
            }

            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            return all
                .OrderByDescending(r => r.UpdatedAt)
                .ThenByDescending(r => r.Id)
                .Take(safeLimit)
                .ToList();
        }

        private static PartDimensionChangeRecord ReadRemoteRow(JObject o)
        {
            return new PartDimensionChangeRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                MatchKey = o["match_key"]?.Value<string>() ?? "",
                MatchType = o["match_type"]?.Value<string>() ?? PartDimensionChangeMatchTypes.FunctionalComponentContains,
                FeatureDescription = o["feature_description"]?.Value<string>() ?? "",
                GeometryType = o["geometry_type"]?.Value<string>() ?? PartDimensionChangeGeometryTypes.CircleDiameter,
                OldValueMm = o["old_value_mm"]?.Value<double>() ?? 0,
                NewValueMm = o["new_value_mm"]?.Value<double>() ?? 0,
                ToleranceMm = o["tolerance_mm"]?.Value<double>() ?? 0,
                Note = o["note"]?.Value<string>(),
                Enabled = (o["enabled"]?.Value<int?>() ?? 0) != 0,
                CreatedAt = o["created_at"]?.Value<string>() ?? "",
                UpdatedAt = o["updated_at"]?.Value<string>() ?? ""
            };
        }

        private static void BindRecord(SQLiteCommand cmd, PartDimensionChangeRecord record, string timestamp)
        {
            cmd.Parameters.AddWithValue("@match_key", (record.MatchKey ?? "").Trim());
            cmd.Parameters.AddWithValue("@match_type", NormalizeMatchType(record.MatchType));
            cmd.Parameters.AddWithValue("@feature_description", record.FeatureDescription ?? "");
            cmd.Parameters.AddWithValue("@geometry_type", NormalizeGeometryType(record.GeometryType));
            cmd.Parameters.AddWithValue("@old_value_mm", record.OldValueMm);
            cmd.Parameters.AddWithValue("@new_value_mm", record.NewValueMm);
            cmd.Parameters.AddWithValue("@tolerance_mm", record.ToleranceMm > 0 ? record.ToleranceMm : 0.05);
            cmd.Parameters.AddWithValue("@note", (object?)record.Note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@enabled", record.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt) ? timestamp : record.CreatedAt);
            cmd.Parameters.AddWithValue("@updated_at", string.IsNullOrWhiteSpace(record.UpdatedAt) ? timestamp : record.UpdatedAt);
        }

        private static List<PartDimensionChangeRecord> ReadAll(SQLiteCommand cmd)
        {
            var rows = new List<PartDimensionChangeRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRow(reader));
            }

            return rows;
        }

        private static PartDimensionChangeRecord ReadRow(SQLiteDataReader reader)
        {
            static string Str(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? "" : r.GetString(r.GetOrdinal(col));

            static string? OptStr(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));

            return new PartDimensionChangeRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                MatchKey = Str(reader, "match_key"),
                MatchType = Str(reader, "match_type"),
                FeatureDescription = Str(reader, "feature_description"),
                GeometryType = Str(reader, "geometry_type"),
                OldValueMm = reader.GetDouble(reader.GetOrdinal("old_value_mm")),
                NewValueMm = reader.GetDouble(reader.GetOrdinal("new_value_mm")),
                ToleranceMm = reader.GetDouble(reader.GetOrdinal("tolerance_mm")),
                Note = OptStr(reader, "note"),
                Enabled = reader.GetInt32(reader.GetOrdinal("enabled")) != 0,
                CreatedAt = Str(reader, "created_at"),
                UpdatedAt = Str(reader, "updated_at"),
            };
        }

        private static string NormalizeMatchType(string? value)
        {
            string v = (value ?? "").Trim();
            if (string.Equals(v, PartDimensionChangeMatchTypes.PartNameContains, StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, PartDimensionChangeMatchTypes.FunctionalComponentExact, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }

            return PartDimensionChangeMatchTypes.FunctionalComponentContains;
        }

        private static string NormalizeGeometryType(string? value)
        {
            string v = (value ?? "").Trim();
            return string.IsNullOrWhiteSpace(v)
                ? PartDimensionChangeGeometryTypes.CircleDiameter
                : v;
        }
    }

    public static class PartDimensionChangeChecker
    {
        private static PartDimensionChangeDatabase? _db;

        private static PartDimensionChangeDatabase? Db
        {
            get
            {
                if (_db != null)
                {
                    return _db;
                }

                try
                {
                    _db = new PartDimensionChangeDatabase();
                    return _db;
                }
                catch (DllNotFoundException ex)
                {
                    Debug.WriteLine($"[PartDimensionChangeChecker] SQLite 加载失败，跳过尺寸变更检查: {ex.Message}");
                    _db = null;
                    return null;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PartDimensionChangeChecker] 数据库初始化失败: {ex.Message}");
                    _db = null;
                    return null;
                }
            }
        }

        public static PartDimensionChangeDatabase? GetDatabase() => Db;

        public static bool RecordMatchesPart(
            PartDimensionChangeRecord record,
            string partName,
            string? functionalComponent)
        {
            string key = (record.MatchKey ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            string functional = (functionalComponent ?? "").Trim();
            string name = (partName ?? "").Trim();
            string matchType = (record.MatchType ?? "").Trim();

            if (string.Equals(matchType, PartDimensionChangeMatchTypes.FunctionalComponentExact, StringComparison.OrdinalIgnoreCase))
            {
                return string.Equals(functional, key, StringComparison.OrdinalIgnoreCase);
            }

            if (string.Equals(matchType, PartDimensionChangeMatchTypes.PartNameContains, StringComparison.OrdinalIgnoreCase))
            {
                return name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return (!string.IsNullOrEmpty(functional) && functional.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                   || name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static List<double> CollectCircleDiametersMm(ModelDoc2 partDoc)
        {
            var diameters = new HashSet<double>();
            if (partDoc is not PartDoc part)
            {
                return new List<double>();
            }

            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodies == null)
            {
                return new List<double>();
            }

            foreach (Body2 body in bodies)
            {
                object[]? faces = body.GetFaces() as object[];
                if (faces == null)
                {
                    continue;
                }

                foreach (Face2 face in faces)
                {
                    TryAddCylinderDiameter(face, diameters);
                    object[]? edges = face.GetEdges() as object[];
                    if (edges == null)
                    {
                        continue;
                    }

                    foreach (Edge edge in edges)
                    {
                        TryAddCircleEdgeDiameter(edge, diameters);
                    }
                }
            }

            return diameters.OrderBy(d => d).ToList();
        }

        private static void TryAddCylinderDiameter(Face2 face, ISet<double> diameters)
        {
            try
            {
                var surf = face.IGetSurface();
                if (surf == null || !surf.IsCylinder())
                {
                    return;
                }

                double[]? cp = surf.CylinderParams as double[];
                if (cp == null || cp.Length < 7)
                {
                    return;
                }

                double diaMm = Math.Round(cp[6] * 2000.0, 3);
                if (diaMm > 0)
                {
                    diameters.Add(diaMm);
                }
            }
            catch
            {
            }
        }

        private static void TryAddCircleEdgeDiameter(Edge edge, ISet<double> diameters)
        {
            try
            {
                var curve = edge.GetCurve() as Curve;
                if (curve == null || !curve.IsCircle())
                {
                    return;
                }

                double[]? cp = curve.CircleParams as double[];
                if (cp == null || cp.Length < 7)
                {
                    return;
                }

                double diaMm = Math.Round(cp[6] * 2000.0, 3);
                if (diaMm > 0)
                {
                    diameters.Add(diaMm);
                }
            }
            catch
            {
            }
        }

        public static bool DiameterMatchesTarget(double diameterMm, double targetMm, double toleranceMm)
        {
            double tol = toleranceMm > 0 ? toleranceMm : 0.05;
            return Math.Abs(diameterMm - targetMm) <= tol;
        }

        /// <param name="allowTopologyLookup">
        /// true：可触发拓扑库初始化并按功能构件匹配；false：仅按零件名匹配，不初始化拓扑（newdrw 用，避免卡住）。
        /// </param>
        public static List<PartDimensionChangeHit> CheckPart(ModelDoc2 partDoc, bool allowTopologyLookup = true)
        {
            var hits = new List<PartDimensionChangeHit>();
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return hits;
            }

            string path = partDoc.GetPathName()?.Trim() ?? "";
            string partName = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = partDoc.GetTitle()?.Trim() ?? "";
            }

            string? functional = null;
            try
            {
                // allowTopologyLookup=false（newdrw）：绝不 Initialize，仅在已暖机时顺带取功能构件。
                TopologyDatabase? topo = allowTopologyLookup
                    ? TopologyLabeler.GetDatabase()
                    : TopologyLabeler.TryGetDatabase();
                if (topo != null && !string.IsNullOrWhiteSpace(path))
                {
                    functional = topo.TryGetUserFunctionalComponentType(partName, path);
                }
            }
            catch
            {
            }

            List<PartDimensionChangeRecord> records = Db?.QueryEnabled() ?? new List<PartDimensionChangeRecord>();
            if (records.Count == 0)
            {
                return hits;
            }

            List<double> diameters = CollectCircleDiametersMm(partDoc);
            foreach (PartDimensionChangeRecord record in records)
            {
                if (!RecordMatchesPart(record, partName, functional))
                {
                    continue;
                }

                if (!string.Equals(
                        record.GeometryType,
                        PartDimensionChangeGeometryTypes.CircleDiameter,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                List<double> found = diameters
                    .Where(d => DiameterMatchesTarget(d, record.OldValueMm, record.ToleranceMm))
                    .Distinct()
                    .OrderBy(d => d)
                    .ToList();
                if (found.Count > 0)
                {
                    hits.Add(new PartDimensionChangeHit
                    {
                        Record = record,
                        FoundOldDiametersMm = found,
                    });
                }
            }

            return hits;
        }

        public static string FormatHitsMessage(string partName, IReadOnlyList<PartDimensionChangeHit> hits)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"零件「{partName}」发现尺寸变更遗留（拓扑仍含旧直径圆）：");
            foreach (PartDimensionChangeHit hit in hits)
            {
                string diams = string.Join("、", hit.FoundOldDiametersMm.Select(d => $"Ø{d:0.##}"));
                string desc = string.IsNullOrWhiteSpace(hit.Record.FeatureDescription)
                    ? hit.Record.MatchKey
                    : $"{hit.Record.MatchKey} / {hit.Record.FeatureDescription}";
                sb.AppendLine(
                    $"· {desc}：检测到旧直径 {diams} mm，应改为 Ø{hit.Record.NewValueMm:0.##} mm");
            }

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// new_drw 出图前：检查是否存在尺寸变更遗留记录，若存在则让用户选择「修改」或「继续出图」。
        /// 返回 true 表示可以继续出图；返回 false 表示用户选择修改，需要中止。
        /// </summary>
        public static bool CheckAndConfirmForNewDrw(
            SldWorks? swApp,
            ModelDoc2? partDoc,
            out string? blockedReason)
        {
            blockedReason = null;
            if (partDoc == null)
            {
                return true;
            }

            // 出图热路径：禁止拓扑库 Initialize（远程 DDL/建连很慢），仅按零件名匹配规则。
            List<PartDimensionChangeHit> hits = CheckPart(partDoc, allowTopologyLookup: false);
            if (hits.Count == 0)
            {
                return true;
            }

            string path = partDoc.GetPathName()?.Trim() ?? "";
            string partName = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = partDoc.GetTitle()?.Trim() ?? "当前零件";
            }

            string message = FormatHitsMessage(partName, hits);
            Debug.WriteLine($"[dimension_change] {message}");
            Console.WriteLine($"[dimension_change] {message}");

            // 与板厚/材质检查一致：trueButton = 修改，falseButton = 继续出图。
            // 桥接抑制弹窗时默认停止出图（去修改），避免静默跳过尺寸变更遗留。
            bool stopToModify = BridgeAutomationContext.AskUserTwoButtonChoice(
                swApp,
                message,
                trueButtonText: "修改",
                falseButtonText: "继续出图",
                defaultWhenSuppressed: true);

            if (stopToModify)
            {
                blockedReason = message;
                Console.WriteLine("[new_drw] 用户选择停止出图以修改尺寸变更遗留。");
            }

            return !stopToModify;
        }

        public static bool RunAndNotify(SldWorks? swApp, ModelDoc2? partDoc)
        {
            if (partDoc == null)
            {
                return false;
            }

            List<PartDimensionChangeHit> hits = CheckPart(partDoc);
            if (hits.Count == 0)
            {
                return false;
            }

            string path = partDoc.GetPathName()?.Trim() ?? "";
            string partName = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = partDoc.GetTitle()?.Trim() ?? "当前零件";
            }

            string message = FormatHitsMessage(partName, hits);
            Debug.WriteLine($"[dimension_change] {message}");
            Console.WriteLine($"[dimension_change] {message}");
            BridgeAutomationContext.NotifyUser(swApp, message);
            return true;
        }
    }
}
