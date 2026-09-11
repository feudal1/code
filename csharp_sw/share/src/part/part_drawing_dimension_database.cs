using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class PartDrawingDimensionRecord
    {
        public long Id { get; set; }
        public string PartName { get; set; } = "";
        /// <summary>页面「零件路径」列：工程图导出的 DWG 完整路径。</summary>
        public string FilePath { get; set; } = "";
        /// <summary>零件 .sldprt 完整路径。</summary>
        public string? PartPath { get; set; }
        public string? DrwPath { get; set; }
        public string Category { get; set; } = "";
        public string SpecDimension { get; set; } = "";
        public string UnfoldedDimension { get; set; } = "";
        public int? SurfaceArea { get; set; }
        /// <summary>钣金板厚（mm）；new_drw 时从 BOM 切割清单读取。</summary>
        public double? ThicknessMm { get; set; }
        /// <summary>是否不锈钢钣金（密度 7.93，否则 7.85 g/cm³）。</summary>
        public bool IsStainless { get; set; }
        /// <summary>BOM「材质」列展示（如 不锈钢 3、铁 2.75）。</summary>
        public string MaterialDisplay { get; set; } = "";
        public byte[]? ThumbnailPng { get; set; }
        /// <summary>库中是否有非空 thumbnail_png（列表查询不加载 BLOB）。</summary>
        public bool HasThumbnail { get; set; }
        public string Source { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        /// <summary>BOM/零件自定义属性「数量」；缺省为 1。</summary>
        public int Quantity { get; set; } = 1;
        /// <summary>调用 newdrw 时所在的装配体完整路径（右键从装配体出图时有值）。</summary>
        public string? AssemblyPath { get; set; }
        /// <summary>人工勾选：是否已切割（页面第三列；出图 upsert 不覆盖）。</summary>
        public bool IsCut { get; set; }
        /// <summary>是否喷漆件（出图时解析；向量库可补全 is_painted）。</summary>
        public bool IsPainted { get; set; }
        /// <summary>喷漆颜色（零件/喷漆装配体自定义属性「喷漆颜色」等）。</summary>
        public string PaintColor { get; set; } = "";
        /// <summary>零件文件修改时间（用于批量 newdrw 缓存跳过）。</summary>
        public string? PartModificationTime { get; set; }
    }

    /// <summary>
    /// 出图时记录的零件规格尺寸、展开尺寸、表面积（与 BOM 列逻辑同源）。
    /// 默认库：<c>E:\my_data\part_drawing_dimensions.db</c>。
    /// </summary>
    public class PartDrawingDimensionDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("part_drawing_dimensions.db");
        public const int AutoBackupRetentionCount = 14;
        private static readonly TimeSpan AutoBackupIntervalBeforeWrite = TimeSpan.FromHours(1);
        private static readonly TimeSpan AutoBackupIntervalOnOpen = TimeSpan.FromHours(24);
        private static readonly object AutoBackupLock = new object();

        private readonly string _connectionString;
        private readonly string _dbPath;

        internal string ConnectionString => _connectionString;

        /// <summary>公网 MySQL（经 InfinityFree PHP 代理）中的表名：{库名}__{表名}。</summary>
        public const string RemoteTableName = "part_drawing_dimensions__part_drawing_dimensions";

        private static ApiDbProxyClient? _remoteClient;
        private static readonly object _remoteClientLock = new object();
        internal readonly bool _useRemote;

        internal static ApiDbProxyClient RemoteClient
        {
            get
            {
                if (_remoteClient != null)
                {
                    return _remoteClient;
                }

                lock (_remoteClientLock)
                {
                    return _remoteClient ??= new ApiDbProxyClient();
                }
            }
        }

        private static Dictionary<string, object?> BuildRemoteFields(PartDrawingDimensionRecord record)
        {
            var fields = new Dictionary<string, object?>
            {
                ["part_name"] = record.PartName ?? "",
                ["part_path"] = string.IsNullOrWhiteSpace(record.PartPath) ? null : record.PartPath,
                ["drw_path"] = record.DrwPath,
                ["category"] = record.Category ?? "",
                ["spec_dimension"] = record.SpecDimension ?? "",
                ["unfolded_dimension"] = record.UnfoldedDimension ?? "",
                ["surface_area"] = record.SurfaceArea,
                ["thickness_mm"] = record.ThicknessMm.HasValue && record.ThicknessMm.Value > 0 ? record.ThicknessMm : null,
                ["is_stainless"] = record.IsStainless ? 1 : 0,
                ["material_display"] = record.MaterialDisplay,
                ["quantity"] = record.Quantity < 1 ? 1 : record.Quantity,
                ["assembly_path"] = record.AssemblyPath,
                ["paint_color"] = record.PaintColor,
                ["is_painted"] = record.IsPainted ? 1 : 0,
                ["part_modification_time"] = record.PartModificationTime,
                ["source"] = record.Source ?? "",
                ["is_cut"] = record.IsCut ? 1 : 0,
                ["updated_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
            {
                fields["thumbnail_png"] = ApiDbProxyClient.BytesToHex(record.ThumbnailPng);
            }

            return fields;
        }

        /// <summary>本地写入后异步、best-effort 推送到公网 MySQL（本地库始终为准，公网失败不影响本地）。</summary>
        private static void PushUpsertToRemote(PartDrawingDimensionRecord record)
        {
            string filePath = (record.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    MergeAndPushRemote(filePath, BuildRemoteFields(record), preserveThumbnailIfEmpty: true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[part_drawing_dimensions] 推送公网失败: {ex.Message}");
                    Console.WriteLine($"[part_drawing_dimensions] 推送公网失败: {ex.Message}");
                }
            });
        }

        /// <summary>按 <paramref name="filePath"/> 异步 best-effort 推送局部字段更新（如 is_cut / quantity）到公网。</summary>
        private static void PushFieldsToRemote(string? filePath, Dictionary<string, object?> fields)
        {
            string fp = (filePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(fp) || fields.Count == 0)
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    MergeAndPushRemote(fp, fields, preserveThumbnailIfEmpty: true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[part_drawing_dimensions] 推送公网失败: {ex.Message}");
                    Console.WriteLine($"[part_drawing_dimensions] 推送公网失败: {ex.Message}");
                }
            });
        }

        /// <summary>按 file_path 读取远端已有行；存在则原地 UPDATE（保留 id），否则 INSERT 新行。</summary>
        private static void MergeAndPushRemote(string filePath, Dictionary<string, object?> fields, bool preserveThumbnailIfEmpty)
        {
            var client = RemoteClient;
            JArray? existingRows = client.SelectWhere(RemoteTableName, "file_path", filePath, 1);
            bool hasExisting = existingRows != null && existingRows.Count > 0 && existingRows[0] is JObject;

            var setFields = new Dictionary<string, object?>();
            foreach (KeyValuePair<string, object?> kv in fields)
            {
                if (preserveThumbnailIfEmpty
                    && string.Equals(kv.Key, "thumbnail_png", StringComparison.OrdinalIgnoreCase)
                    && (kv.Value == null || string.IsNullOrEmpty(kv.Value as string)))
                {
                    continue;
                }
                setFields[kv.Key] = kv.Value;
            }

            if (hasExisting)
            {
                setFields["file_path"] = filePath;
                client.UpdateWhere(RemoteTableName, setFields, "file_path", filePath);
                return;
            }

            setFields["file_path"] = filePath;
            if (!setFields.TryGetValue("created_at", out object? createdAtVal) || string.IsNullOrWhiteSpace(createdAtVal as string))
            {
                setFields["created_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            }
            List<string> columns = setFields.Keys.ToList();
            client.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { setFields });
        }

        private static void EnsureRemoteTable()
        {
            var client = RemoteClient;
            client.ExecDdl($@"
                CREATE TABLE IF NOT EXISTS {RemoteTableName} (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    file_path TEXT NOT NULL,
                    part_name TEXT,
                    part_path TEXT,
                    drw_path TEXT,
                    category TEXT,
                    spec_dimension TEXT,
                    unfolded_dimension TEXT,
                    surface_area INT,
                    thickness_mm DOUBLE,
                    is_stainless INT,
                    material_display TEXT,
                    thumbnail_png LONGTEXT,
                    source TEXT,
                    created_at TEXT,
                    updated_at TEXT,
                    quantity INT,
                    assembly_path TEXT,
                    paint_color TEXT,
                    is_painted INT,
                    part_modification_time TEXT,
                    is_cut INT NOT NULL DEFAULT 0
                );");
            client.ExecDdl($@"
                CREATE INDEX IF NOT EXISTS idx_pdd_file_path ON {RemoteTableName}(file_path(255));");
            client.ExecDdl($@"
                CREATE INDEX IF NOT EXISTS idx_pdd_part_name ON {RemoteTableName}(part_name(255));");
            client.ExecDdl($@"
                CREATE INDEX IF NOT EXISTS idx_pdd_part_path ON {RemoteTableName}(part_path(255));");

            try
            {
                var (_, columns) = client.TableInfo(RemoteTableName);
                var existing = new HashSet<string>(columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
                var required = new Dictionary<string, string>
                {
                    ["file_path"] = "TEXT NOT NULL",
                    ["part_name"] = "TEXT",
                    ["part_path"] = "TEXT",
                    ["drw_path"] = "TEXT",
                    ["category"] = "TEXT",
                    ["spec_dimension"] = "TEXT",
                    ["unfolded_dimension"] = "TEXT",
                    ["surface_area"] = "INT",
                    ["thickness_mm"] = "DOUBLE",
                    ["is_stainless"] = "INT",
                    ["material_display"] = "TEXT",
                    ["thumbnail_png"] = "LONGTEXT",
                    ["source"] = "TEXT",
                    ["created_at"] = "TEXT",
                    ["updated_at"] = "TEXT",
                    ["quantity"] = "INT",
                    ["assembly_path"] = "TEXT",
                    ["paint_color"] = "TEXT",
                    ["is_painted"] = "INT",
                    ["part_modification_time"] = "TEXT",
                    ["is_cut"] = "INT NOT NULL DEFAULT 0"
                };
                foreach (var kv in required)
                {
                    if (!existing.Contains(kv.Key))
                    {
                        client.ExecDdl($"ALTER TABLE {RemoteTableName} ADD COLUMN {kv.Key} {kv.Value};");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[part_drawing_dimensions] 远端表结构检查/扩展失败: {ex.Message}");
            }
        }

        public PartDrawingDimensionDatabase(string? dbPath = null)
        {
            _useRemote = true;
            if (_useRemote)
            {
                try
                {
                    _dbPath = string.Empty;
                    _connectionString = string.Empty;
                    EnsureRemoteTable();
                    return;
                }
                catch (Exception ex)
                {
                    // 与 bom_workflow 同约定：远程（公网 MySQL 代理）不可达时降级为本地库，
                    // 否则刷新补缩略图等阶段会在首个库访问处抛异常被整体跳过。
                    _useRemote = false;
                    Console.WriteLine($"[part_drawing_dimensions] 远程初始化失败，仅读写本地库: {ex.Message}");
                    Debug.WriteLine($"[part_drawing_dimensions] 远程初始化失败: {ex}");
                }
            }

            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _dbPath = path;
            _connectionString = $"Data Source={path};Version=3;";
            TryAutoBackup(AutoBackupIntervalOnOpen);
            InitializeDatabase();
            UpgradeDatabase();
        }

        /// <summary>
        /// 将当前库备份到同目录 <c>part_drawing_dimensions_backups</c>，保留最近
        /// <see cref="AutoBackupRetentionCount"/> 份。
        /// </summary>
        public static string GetBackupDirectory(string dbPath)
        {
            string? dir = Path.GetDirectoryName(dbPath);
            if (string.IsNullOrEmpty(dir))
            {
                dir = Path.GetDirectoryName(DefaultDbPath) ?? @"E:\my_data";
            }

            return Path.Combine(dir, "part_drawing_dimensions_backups");
        }

        private static bool ShouldAutoBackup(string backupDir, TimeSpan minInterval)
        {
            if (!Directory.Exists(backupDir))
            {
                return true;
            }

            FileInfo? latest = Directory
                .GetFiles(backupDir, "part_drawing_dimensions_*.db")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (latest == null)
            {
                return true;
            }

            return DateTime.UtcNow - latest.LastWriteTimeUtc >= minInterval;
        }

        private static void PruneAutoBackups(string backupDir, int keepCount)
        {
            if (!Directory.Exists(backupDir) || keepCount < 1)
            {
                return;
            }

            foreach (FileInfo stale in Directory
                         .GetFiles(backupDir, "part_drawing_dimensions_*.db")
                         .Select(f => new FileInfo(f))
                         .OrderByDescending(f => f.LastWriteTimeUtc)
                         .Skip(keepCount))
            {
                try
                {
                    stale.Delete();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PruneAutoBackups 删除失败 {stale.FullName}: {ex.Message}");
                }
            }
        }

        /// <summary>使用 SQLite 在线备份 API，避免直接复制正在写入的 .db 文件。</summary>
        public static bool TryAutoBackup(string dbPath, TimeSpan minInterval, out string? backupPath)
        {
            backupPath = null;
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                return false;
            }

            if (new FileInfo(dbPath).Length <= 0)
            {
                return false;
            }

            string backupDir = GetBackupDirectory(dbPath);
            lock (AutoBackupLock)
            {
                if (!ShouldAutoBackup(backupDir, minInterval))
                {
                    return false;
                }

                try
                {
                    Directory.CreateDirectory(backupDir);
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    backupPath = Path.Combine(backupDir, $"part_drawing_dimensions_{stamp}.db");

                    using var source = new SQLiteConnection($"Data Source={dbPath};Version=3;");
                    source.Open();
                    using var dest = new SQLiteConnection($"Data Source={backupPath};Version=3;");
                    dest.Open();
                    source.BackupDatabase(dest, "main", "main", -1, null, 0);

                    PruneAutoBackups(backupDir, AutoBackupRetentionCount);
                    Console.WriteLine($"[part_drawing_dimensions] 已自动备份 -> {backupPath}");
                    return true;
                }
                catch (Exception ex)
                {
                    backupPath = null;
                    Debug.WriteLine($"TryAutoBackup 失败: {ex.Message}");
                    Console.WriteLine($"[part_drawing_dimensions] 自动备份失败: {ex.Message}");
                    return false;
                }
            }
        }

        private void TryAutoBackup(TimeSpan minInterval)
        {
            TryAutoBackup(_dbPath, minInterval, out _);
        }

        private void TryAutoBackupBeforeWrite()
        {
            TryAutoBackup(AutoBackupIntervalBeforeWrite);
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
                    quantity INTEGER NOT NULL DEFAULT 1,
                    assembly_path TEXT,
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

        private static bool ColumnExists(SQLiteConnection connection, string columnName)
        {
            using var check = new SQLiteCommand(
                "SELECT COUNT(*) FROM pragma_table_info('part_drawing_dimensions') WHERE name = @name",
                connection);
            check.Parameters.AddWithValue("@name", columnName);
            object? count = check.ExecuteScalar();
            return count != null && Convert.ToInt32(count) > 0;
        }

        private static void EnsureColumnExists(SQLiteConnection connection, string columnName, string alterSql)
        {
            if (ColumnExists(connection, columnName))
            {
                return;
            }

            try
            {
                using var alter = new SQLiteCommand(alterSql, connection);
                alter.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EnsureColumnExists({columnName}) 失败: {ex.Message}");
                Console.WriteLine($"[part_drawing_dimensions] 补列 {columnName} 失败: {ex.Message}");
            }
        }

        private static void EnsureIndexExists(SQLiteConnection connection, string indexName, string createIndexSql)
        {
            using var check = new SQLiteCommand(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = @name",
                connection);
            check.Parameters.AddWithValue("@name", indexName);
            object? count = check.ExecuteScalar();
            if (count != null && Convert.ToInt32(count) > 0)
            {
                return;
            }

            using var create = new SQLiteCommand(createIndexSql, connection);
            create.ExecuteNonQuery();
        }

        /// <summary>旧库可能有多条同零件路径记录；保留 id 最大（最近写入）的一条。</summary>
        private static void DedupeByFilePath(SQLiteConnection connection)
        {
            using var cmd = new SQLiteCommand(@"
                DELETE FROM part_drawing_dimensions
                WHERE id NOT IN (
                    SELECT MAX(id) FROM part_drawing_dimensions GROUP BY file_path
                )", connection);
            int removed = cmd.ExecuteNonQuery();
            if (removed > 0)
            {
                Console.WriteLine($"[part_drawing_dimensions] 已清理 {removed} 条重复零件路径记录");
            }
        }

        private static void EnsureUniqueFilePathIndex(SQLiteConnection connection)
        {
            EnsureIndexExists(
                connection,
                "idx_pdd_file_path_unique",
                "CREATE UNIQUE INDEX IF NOT EXISTS idx_pdd_file_path_unique ON part_drawing_dimensions(file_path)");
        }

        /// <summary>旧库补列/补索引；须在写入前调用（旧库上 Init 不能对尚不存在的列建索引）。</summary>
        private static void MigrateLegacyPartPaths(SQLiteConnection connection)
        {
            if (!ColumnExists(connection, "part_path"))
            {
                return;
            }

            try
            {
                using var copy = new SQLiteCommand(@"
                    UPDATE part_drawing_dimensions
                    SET part_path = file_path
                    WHERE (part_path IS NULL OR part_path = '')
                      AND lower(file_path) LIKE '%.sldprt'", connection);
                copy.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MigrateLegacyPartPaths 失败: {ex.Message}");
            }
        }

        /// <summary>旧库补列/补索引；须在写入前调用（旧库上 Init 不能对尚不存在的列建索引）。</summary>
        internal static void EnsureSchema(SQLiteConnection connection)
        {
            // 防御：如果表因任何原因不存在，先建表
            using var ensureTable = new SQLiteCommand(
                "CREATE TABLE IF NOT EXISTS part_drawing_dimensions (" +
                "id INTEGER PRIMARY KEY AUTOINCREMENT, " +
                "part_name TEXT NOT NULL, " +
                "file_path TEXT NOT NULL, " +
                "drw_path TEXT, " +
                "category TEXT, " +
                "spec_dimension TEXT, " +
                "unfolded_dimension TEXT, " +
                "surface_area INTEGER, " +
                "thumbnail_png BLOB, " +
                "quantity INTEGER NOT NULL DEFAULT 1, " +
                "assembly_path TEXT, " +
                "source TEXT, " +
                "created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')))",
                connection);
            ensureTable.ExecuteNonQuery();

            EnsureColumnExists(
                connection,
                "thumbnail_png",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN thumbnail_png BLOB");
            EnsureColumnExists(
                connection,
                "quantity",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN quantity INTEGER NOT NULL DEFAULT 1");
            EnsureColumnExists(
                connection,
                "assembly_path",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN assembly_path TEXT");
            EnsureColumnExists(
                connection,
                "thickness_mm",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN thickness_mm REAL");
            EnsureColumnExists(
                connection,
                "is_stainless",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN is_stainless INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(
                connection,
                "material_display",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN material_display TEXT");
            EnsureColumnExists(
                connection,
                "is_cut",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN is_cut INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(
                connection,
                "part_path",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN part_path TEXT");
            EnsureColumnExists(
                connection,
                "paint_color",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN paint_color TEXT");
            EnsureColumnExists(
                connection,
                "is_painted",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN is_painted INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(
                connection,
                "part_modification_time",
                "ALTER TABLE part_drawing_dimensions ADD COLUMN part_modification_time TEXT");

            MigrateLegacyPartPaths(connection);

            if (ColumnExists(connection, "assembly_path"))
            {
                EnsureIndexExists(
                    connection,
                    "idx_pdd_assembly_path",
                    "CREATE INDEX IF NOT EXISTS idx_pdd_assembly_path ON part_drawing_dimensions(assembly_path)");
            }

            DedupeByFilePath(connection);
            EnsureUniqueFilePathIndex(connection);
        }

        private void UpgradeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
        }

        private long UpsertRemote(PartDrawingDimensionRecord record)
        {
            string filePath = (record.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return 0;
            }

            try
            {
                filePath = Path.GetFullPath(filePath);
            }
            catch
            {
                // 保留原路径
            }

            record.FilePath = filePath;

            string? partPath = (record.PartPath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(partPath))
            {
                partPath = null;
            }
            else
            {
                try
                {
                    partPath = Path.GetFullPath(partPath);
                }
                catch
                {
                    // 保留原路径
                }

                record.PartPath = partPath;
            }

            var fields = BuildRemoteFields(record);
            try
            {
                MergeAndPushRemote(filePath, fields, preserveThumbnailIfEmpty: true);
                JArray? rows = RemoteClient.SelectWhere(RemoteTableName, "file_path", filePath, 1);
                if (rows != null && rows.Count > 0 && rows[0] is JObject o)
                {
                    long id = o["id"]?.Value<long>() ?? 0;
                    if (id > 0)
                    {
                        return id;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[part_drawing_dimensions] 远端 upsert 失败: {ex.Message}");
            }

            return 0;
        }

        /// <summary>按 <see cref="PartDrawingDimensionRecord.FilePath"/> 去重：已存在则覆盖，否则插入。</summary>
        public long Upsert(PartDrawingDimensionRecord record)
        {
            if (_useRemote)
            {
                return UpsertRemote(record);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasAssemblyPath = ColumnExists(connection, "assembly_path");
            bool hasPartPath = ColumnExists(connection, "part_path");
            bool hasPaintCols = ColumnExists(connection, "paint_color");

            string filePath = (record.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return 0;
            }

            try
            {
                filePath = Path.GetFullPath(filePath);
            }
            catch
            {
                // 保留原路径
            }

            record.FilePath = filePath;

            string? partPath = (record.PartPath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(partPath))
            {
                partPath = null;
            }
            else
            {
                try
                {
                    partPath = Path.GetFullPath(partPath);
                }
                catch
                {
                    // 保留原路径
                }

                record.PartPath = partPath;
            }

            if (hasPartPath && !string.IsNullOrWhiteSpace(partPath))
            {
                using var delLegacy = new SQLiteCommand(@"
                    DELETE FROM part_drawing_dimensions
                    WHERE file_path != @file_path
                      AND (
                          part_path = @part_path
                          OR ((part_path IS NULL OR part_path = '') AND file_path = @part_path)
                      )", connection);
                delLegacy.Parameters.AddWithValue("@file_path", filePath);
                delLegacy.Parameters.AddWithValue("@part_path", partPath);
                delLegacy.ExecuteNonQuery();
            }

            string insertCols = "part_name, file_path, drw_path, category, spec_dimension, unfolded_dimension, surface_area, thickness_mm, is_stainless, material_display, thumbnail_png, quantity, source, created_at";
            string insertVals = "@part_name, @file_path, @drw_path, @category, @spec_dimension, @unfolded_dimension, @surface_area, @thickness_mm, @is_stainless, @material_display, @thumbnail_png, @quantity, @source, @created_at";
            string updateSet = @"
                part_name = excluded.part_name,
                drw_path = excluded.drw_path,
                category = excluded.category,
                spec_dimension = excluded.spec_dimension,
                unfolded_dimension = excluded.unfolded_dimension,
                surface_area = excluded.surface_area,
                thickness_mm = excluded.thickness_mm,
                is_stainless = excluded.is_stainless,
                material_display = excluded.material_display,
                thumbnail_png = CASE
                    WHEN excluded.thumbnail_png IS NOT NULL AND length(excluded.thumbnail_png) > 0
                    THEN excluded.thumbnail_png
                    ELSE part_drawing_dimensions.thumbnail_png
                END,
                quantity = excluded.quantity,
                source = excluded.source,
                created_at = excluded.created_at";
            if (hasPartPath)
            {
                insertCols = "part_name, file_path, part_path, drw_path, category, spec_dimension, unfolded_dimension, surface_area, thickness_mm, is_stainless, material_display, thumbnail_png, quantity, source, created_at";
                insertVals = "@part_name, @file_path, @part_path, @drw_path, @category, @spec_dimension, @unfolded_dimension, @surface_area, @thickness_mm, @is_stainless, @material_display, @thumbnail_png, @quantity, @source, @created_at";
                updateSet += @",
                part_path = excluded.part_path";
            }
            if (hasAssemblyPath)
            {
                insertCols = "part_name, file_path, drw_path, category, spec_dimension, unfolded_dimension, surface_area, thickness_mm, is_stainless, material_display, thumbnail_png, quantity, assembly_path, source, created_at";
                insertVals = "@part_name, @file_path, @drw_path, @category, @spec_dimension, @unfolded_dimension, @surface_area, @thickness_mm, @is_stainless, @material_display, @thumbnail_png, @quantity, @assembly_path, @source, @created_at";
                updateSet += @",
                assembly_path = excluded.assembly_path";
            }
            if (hasPaintCols)
            {
                insertCols += ", paint_color, is_painted";
                insertVals += ", @paint_color, @is_painted";
                updateSet += @",
                paint_color = excluded.paint_color,
                is_painted = excluded.is_painted";
            }
            if (ColumnExists(connection, "part_modification_time"))
            {
                insertCols += ", part_modification_time";
                insertVals += ", @part_modification_time";
                updateSet += @",
                part_modification_time = excluded.part_modification_time";
            }

            string sql = $@"
                INSERT INTO part_drawing_dimensions
                    ({insertCols})
                VALUES
                    ({insertVals})
                ON CONFLICT(file_path) DO UPDATE SET
                    {updateSet};
                SELECT id FROM part_drawing_dimensions WHERE file_path = @file_path LIMIT 1;";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@part_name", record.PartName ?? "");
            cmd.Parameters.AddWithValue("@file_path", filePath);
            if (hasPartPath)
            {
                cmd.Parameters.AddWithValue("@part_path", (object?)partPath ?? DBNull.Value);
            }
            cmd.Parameters.AddWithValue("@drw_path", (object?)record.DrwPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@category", record.Category ?? "");
            cmd.Parameters.AddWithValue("@spec_dimension", record.SpecDimension ?? "");
            cmd.Parameters.AddWithValue("@unfolded_dimension", record.UnfoldedDimension ?? "");
            cmd.Parameters.AddWithValue("@surface_area", record.SurfaceArea.HasValue ? (object)record.SurfaceArea.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@thickness_mm", record.ThicknessMm.HasValue && record.ThicknessMm.Value > 0
                ? (object)record.ThicknessMm.Value
                : DBNull.Value);
            cmd.Parameters.AddWithValue("@is_stainless", record.IsStainless ? 1 : 0);
            cmd.Parameters.AddWithValue("@material_display", (object?)record.MaterialDisplay ?? DBNull.Value);
            if (record.ThumbnailPng != null && record.ThumbnailPng.Length > 0)
            {
                cmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = record.ThumbnailPng;
            }
            else
            {
                cmd.Parameters.AddWithValue("@thumbnail_png", DBNull.Value);
            }
            int quantity = record.Quantity < 1 ? 1 : record.Quantity;
            cmd.Parameters.AddWithValue("@quantity", quantity);
            if (hasAssemblyPath)
            {
                cmd.Parameters.AddWithValue("@assembly_path", (object?)record.AssemblyPath ?? DBNull.Value);
            }
            if (hasPaintCols)
            {
                cmd.Parameters.AddWithValue("@paint_color", (object?)record.PaintColor ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@is_painted", record.IsPainted ? 1 : 0);
            }
            if (ColumnExists(connection, "part_modification_time"))
            {
                cmd.Parameters.AddWithValue("@part_modification_time", (object?)record.PartModificationTime ?? DBNull.Value);
            }
            cmd.Parameters.AddWithValue("@source", record.Source ?? "");
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.CreatedAt);
            object? rowId = cmd.ExecuteScalar();
            PushUpsertToRemote(record);
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        /// <inheritdoc cref="Upsert"/>
        public long Insert(PartDrawingDimensionRecord record) => Upsert(record);

        /// <summary>总质量（kg）= 数量 × 板厚 × 表面积 × 密度（与 BOM「总重量」同源）。</summary>
        public static string FormatMassDisplay(PartDrawingDimensionRecord record)
        {
            if (record == null
                || !record.SurfaceArea.HasValue
                || record.SurfaceArea.Value <= 0
                || !record.ThicknessMm.HasValue
                || record.ThicknessMm.Value <= 0)
            {
                return "";
            }

            return asm2bom.FormatSheetMetalTotalWeightKgDisplay(
                record.Quantity < 1 ? 1 : record.Quantity,
                record.ThicknessMm.Value,
                record.SurfaceArea.Value,
                record.IsStainless);
        }

        private static PartDrawingDimensionRecord ReadRecentRow(
            SQLiteDataReader reader,
            bool hasAssemblyPath,
            bool hasThicknessCols,
            bool hasMaterialDisplayCol,
            bool hasIsCutCol = false,
            bool hasPartPathCol = false,
            bool hasPaintCols = false)
        {
            static string Str(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? "" : r.GetString(r.GetOrdinal(col));

            static string? OptStr(SQLiteDataReader r, string col) =>
                r.IsDBNull(r.GetOrdinal(col)) ? null : r.GetString(r.GetOrdinal(col));

            int? surfaceArea = null;
            int saOrd = reader.GetOrdinal("surface_area");
            if (!reader.IsDBNull(saOrd))
            {
                surfaceArea = reader.GetInt32(saOrd);
            }

            int quantity = 1;
            int qtyOrd = reader.GetOrdinal("quantity");
            if (!reader.IsDBNull(qtyOrd))
            {
                quantity = Math.Max(1, reader.GetInt32(qtyOrd));
            }

            double? thicknessMm = null;
            bool isStainless = false;
            string materialDisplay = "";
            if (hasThicknessCols)
            {
                int thickOrd = reader.GetOrdinal("thickness_mm");
                if (!reader.IsDBNull(thickOrd))
                {
                    double thick = reader.GetDouble(thickOrd);
                    if (thick > 0)
                    {
                        thicknessMm = thick;
                    }
                }

                int stainlessOrd = reader.GetOrdinal("is_stainless");
                if (!reader.IsDBNull(stainlessOrd))
                {
                    isStainless = reader.GetInt32(stainlessOrd) != 0;
                }

                if (hasMaterialDisplayCol)
                {
                    int materialOrd = reader.GetOrdinal("material_display");
                    if (!reader.IsDBNull(materialOrd))
                    {
                        materialDisplay = reader.GetString(materialOrd) ?? "";
                    }
                }
            }

            bool isCut = false;
            if (hasIsCutCol)
            {
                int isCutOrd = reader.GetOrdinal("is_cut");
                if (!reader.IsDBNull(isCutOrd))
                {
                    isCut = reader.GetInt32(isCutOrd) != 0;
                }
            }

            bool hasThumbnail = false;
            try
            {
                int hasThumbOrd = reader.GetOrdinal("has_thumbnail");
                if (!reader.IsDBNull(hasThumbOrd))
                {
                    hasThumbnail = reader.GetInt32(hasThumbOrd) != 0;
                }
            }
            catch
            {
                // 旧查询未带 has_thumbnail
            }

            bool isPainted = false;
            string paintColor = "";
            if (hasPaintCols)
            {
                int isPaintedOrd = reader.GetOrdinal("is_painted");
                if (!reader.IsDBNull(isPaintedOrd))
                {
                    isPainted = reader.GetInt32(isPaintedOrd) != 0;
                }

                int paintColorOrd = reader.GetOrdinal("paint_color");
                if (!reader.IsDBNull(paintColorOrd))
                {
                    paintColor = reader.GetString(paintColorOrd) ?? "";
                }
            }

            string? partModificationTime = null;
            try
            {
                int modTimeOrd = reader.GetOrdinal("part_modification_time");
                if (!reader.IsDBNull(modTimeOrd))
                {
                    partModificationTime = reader.GetString(modTimeOrd);
                }
            }
            catch
            {
                // 旧查询未带 part_modification_time
            }

            return new PartDrawingDimensionRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                PartName = Str(reader, "part_name"),
                FilePath = Str(reader, "file_path"),
                PartPath = hasPartPathCol && !reader.IsDBNull(reader.GetOrdinal("part_path"))
                    ? reader.GetString(reader.GetOrdinal("part_path"))
                    : null,
                DrwPath = OptStr(reader, "drw_path"),
                Category = Str(reader, "category"),
                SpecDimension = Str(reader, "spec_dimension"),
                UnfoldedDimension = Str(reader, "unfolded_dimension"),
                SurfaceArea = surfaceArea,
                ThicknessMm = thicknessMm,
                IsStainless = isStainless,
                MaterialDisplay = materialDisplay,
                Source = Str(reader, "source"),
                CreatedAt = Str(reader, "created_at"),
                Quantity = quantity,
                AssemblyPath = hasAssemblyPath && !reader.IsDBNull(reader.GetOrdinal("assembly_path"))
                    ? reader.GetString(reader.GetOrdinal("assembly_path"))
                    : null,
                IsCut = isCut,
                HasThumbnail = hasThumbnail,
                IsPainted = isPainted,
                PaintColor = paintColor,
                PartModificationTime = partModificationTime,
            };
        }

        private static PartDrawingDimensionRecord ReadRemoteRow(JObject o, bool includeThumbnail)
        {
            string? thumbnailHex = o["thumbnail_png"]?.Value<string>();
            byte[]? thumbnail = null;
            if (includeThumbnail && !string.IsNullOrWhiteSpace(thumbnailHex))
            {
                try
                {
                    thumbnail = ApiDbProxyClient.HexToBytes(thumbnailHex);
                }
                catch
                {
                    thumbnail = null;
                }
            }

            int? ParseInt(string key)
            {
                JToken? t = o[key];
                if (t == null || t.Type == JTokenType.Null)
                {
                    return null;
                }
                return t.Value<int?>();
            }

            double? ParseDouble(string key)
            {
                JToken? t = o[key];
                if (t == null || t.Type == JTokenType.Null)
                {
                    return null;
                }
                return t.Value<double?>();
            }

            string Str(string key) => o[key]?.Value<string>() ?? "";
            bool IntFlag(string key) => ParseInt(key) == 1;
            string? OptStr(string key)
            {
                string? v = o[key]?.Value<string>();
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }

            return new PartDrawingDimensionRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                PartName = Str("part_name"),
                FilePath = Str("file_path"),
                PartPath = OptStr("part_path"),
                DrwPath = OptStr("drw_path"),
                Category = Str("category"),
                SpecDimension = Str("spec_dimension"),
                UnfoldedDimension = Str("unfolded_dimension"),
                SurfaceArea = ParseInt("surface_area"),
                ThicknessMm = ParseDouble("thickness_mm"),
                IsStainless = IntFlag("is_stainless"),
                MaterialDisplay = Str("material_display"),
                Source = Str("source"),
                CreatedAt = Str("created_at"),
                Quantity = ParseInt("quantity") ?? 1,
                AssemblyPath = OptStr("assembly_path"),
                IsCut = IntFlag("is_cut"),
                HasThumbnail = !string.IsNullOrWhiteSpace(thumbnailHex) && thumbnailHex.Length > 1,
                IsPainted = IntFlag("is_painted"),
                PaintColor = Str("paint_color"),
                PartModificationTime = OptStr("part_modification_time"),
                ThumbnailPng = thumbnail
            };
        }

        private List<PartDrawingDimensionRecord> QueryRecentRemote(int limit, string? search, bool includeThumbnail)
        {
            var rows = new List<PartDrawingDimensionRecord>();
            JArray? all = RemoteClient.SelectAll(RemoteTableName);
            if (all == null)
            {
                return rows;
            }

            string q = (search ?? "").Trim().ToLowerInvariant();
            foreach (JToken token in all)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                PartDrawingDimensionRecord row = ReadRemoteRow(o, includeThumbnail);
                if (!string.IsNullOrEmpty(q))
                {
                    bool partName = (row.PartName ?? "").ToLowerInvariant().Contains(q);
                    bool filePath = (row.FilePath ?? "").ToLowerInvariant().Contains(q);
                    bool category = (row.Category ?? "").ToLowerInvariant().Contains(q);
                    bool spec = (row.SpecDimension ?? "").ToLowerInvariant().Contains(q);
                    bool unfolded = (row.UnfoldedDimension ?? "").ToLowerInvariant().Contains(q);
                    bool source = (row.Source ?? "").ToLowerInvariant().Contains(q);
                    bool partPath = (row.PartPath ?? "").ToLowerInvariant().Contains(q);
                    bool material = (row.MaterialDisplay ?? "").ToLowerInvariant().Contains(q);
                    bool assembly = (row.AssemblyPath ?? "").ToLowerInvariant().Contains(q);
                    bool paint = (row.PaintColor ?? "").ToLowerInvariant().Contains(q);
                    if (!partName && !filePath && !category && !spec && !unfolded && !source && !partPath && !material && !assembly && !paint)
                    {
                        continue;
                    }
                }

                rows.Add(row);
            }

            rows = rows
                .OrderByDescending(r => r.CreatedAt)
                .ThenByDescending(r => r.Id)
                .Take(limit)
                .ToList();
            EnrichPaintFromVectorStore(rows);
            return rows;
        }

        private static string? TryGetFilePathByIdRemote(long id)
        {
            JArray? rows = RemoteClient.SelectWhere(RemoteTableName, "id", id.ToString(), 1);
            if (rows == null || rows.Count == 0 || rows[0] is not JObject o)
            {
                return null;
            }

            return o["file_path"]?.Value<string>()?.Trim();
        }

        private bool UpdateQuantityRemote(long id, int quantity)
        {
            string? filePath = TryGetFilePathByIdRemote(id);
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            try
            {
                MergeAndPushRemote(filePath, new Dictionary<string, object?>
                {
                    ["quantity"] = quantity,
                    ["updated_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                }, preserveThumbnailIfEmpty: true);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[part_drawing_dimensions] 远端更新 quantity 失败: {ex.Message}");
                return false;
            }
        }

        private bool UpdateIsCutRemote(long id, bool isCut)
        {
            string? filePath = TryGetFilePathByIdRemote(id);
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            try
            {
                MergeAndPushRemote(filePath, new Dictionary<string, object?>
                {
                    ["is_cut"] = isCut ? 1 : 0,
                    ["updated_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                }, preserveThumbnailIfEmpty: true);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[part_drawing_dimensions] 远端更新 is_cut 失败: {ex.Message}");
                return false;
            }
        }

        private bool HasThumbnailInLocalDbRemote(string normalized, string? partPath)
        {
            string? pPath = string.IsNullOrWhiteSpace(partPath) ? null : partPath.Trim();
            JArray? rows = !string.IsNullOrWhiteSpace(pPath)
                ? RemoteClient.SelectWhere(RemoteTableName, "part_path", pPath, 50)
                : RemoteClient.SelectWhere(RemoteTableName, "part_name", normalized, 50);
            if (rows == null)
            {
                return false;
            }

            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? name = o["part_name"]?.Value<string>()?.Trim();
                string? path = o["part_path"]?.Value<string>()?.Trim() ?? o["file_path"]?.Value<string>()?.Trim();
                if (string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(path, pPath, StringComparison.Ordinal))
                {
                    string? hex = o["thumbnail_png"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(hex) && hex.Length > 1)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>查询结果用喷漆件向量库（拓扑注册时同步写入）补全 is_painted。</summary>
        public static void EnrichPaintFromVectorStore(IList<PartDrawingDimensionRecord> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            if (paintedNameSet.Count == 0)
            {
                return;
            }

            foreach (PartDrawingDimensionRecord row in rows)
            {
                if (row.IsPainted)
                {
                    continue;
                }

                string lookupPath = !string.IsNullOrWhiteSpace(row.PartPath) ? row.PartPath! : row.PartName;
                if (PaintedPartVectorStore.IsFileMarkedAsPainted(lookupPath, paintedNameSet))
                {
                    row.IsPainted = true;
                }
            }
        }

        private static string BuildRecentSearchClause(
            bool hasAssemblyPath,
            bool hasMaterialDisplayCol = true,
            bool hasPartPathCol = false,
            bool hasPaintCols = false)
        {
            string clause = @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR file_path LIKE @q COLLATE NOCASE
                   OR category LIKE @q COLLATE NOCASE
                   OR spec_dimension LIKE @q COLLATE NOCASE
                   OR unfolded_dimension LIKE @q COLLATE NOCASE
                   OR source LIKE @q COLLATE NOCASE";
            if (hasPartPathCol)
            {
                clause += @"
                   OR part_path LIKE @q COLLATE NOCASE";
            }
            if (hasMaterialDisplayCol)
            {
                clause += @"
                   OR material_display LIKE @q COLLATE NOCASE";
            }
            if (hasAssemblyPath)
            {
                clause += @"
                   OR assembly_path LIKE @q COLLATE NOCASE";
            }
            if (hasPaintCols)
            {
                clause += @"
                   OR paint_color LIKE @q COLLATE NOCASE";
            }

            return clause;
        }

        /// <summary>按出图时间倒序查询历史记录（供 TS 页面 / 命令桥）。</summary>
        public List<PartDrawingDimensionRecord> QueryRecent(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));

            if (_useRemote)
            {
                return QueryRecentRemote(safeLimit, search, includeThumbnail: false);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasAssemblyPath = ColumnExists(connection, "assembly_path");
            bool hasThicknessCols = ColumnExists(connection, "thickness_mm");
            bool hasMaterialDisplayCol = ColumnExists(connection, "material_display");
            bool hasIsCutCol = ColumnExists(connection, "is_cut");
            bool hasPartPathCol = ColumnExists(connection, "part_path");
            bool hasPaintCols = ColumnExists(connection, "paint_color");

            string selectCols = @"
                id, part_name, file_path, drw_path, category, spec_dimension,
                unfolded_dimension, surface_area, source, created_at, quantity,
                (CASE WHEN thumbnail_png IS NOT NULL AND length(thumbnail_png) > 0 THEN 1 ELSE 0 END) AS has_thumbnail";
            if (hasPartPathCol)
            {
                selectCols += ", part_path";
            }
            if (hasThicknessCols)
            {
                selectCols += ", thickness_mm, is_stainless";
            }
            if (hasMaterialDisplayCol)
            {
                selectCols += ", material_display";
            }
            if (hasAssemblyPath)
            {
                selectCols += ", assembly_path";
            }
            if (hasIsCutCol)
            {
                selectCols += ", is_cut";
            }
            if (hasPaintCols)
            {
                selectCols += ", paint_color, is_painted";
            }

            string sql = $@"
                SELECT {selectCols}
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += BuildRecentSearchClause(hasAssemblyPath, hasMaterialDisplayCol, hasPartPathCol, hasPaintCols);
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY created_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartDrawingDimensionRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecentRow(reader, hasAssemblyPath, hasThicknessCols, hasMaterialDisplayCol, hasIsCutCol, hasPartPathCol, hasPaintCols));
            }

            EnrichPaintFromVectorStore(rows);
            return rows;
        }

        /// <summary>更新单条记录数量（供 TS 页面编辑）。</summary>
        public bool UpdateQuantity(long id, int quantity)
        {
            if (id <= 0)
            {
                return false;
            }

            int safeQty = quantity < 1 ? 1 : quantity;

            if (_useRemote)
            {
                return UpdateQuantityRemote(id, safeQty);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string? filePath = TryGetFilePathById(connection, id);
            using var cmd = new SQLiteCommand(
                "UPDATE part_drawing_dimensions SET quantity = @quantity WHERE id = @id",
                connection);
            cmd.Parameters.AddWithValue("@quantity", safeQty);
            cmd.Parameters.AddWithValue("@id", id);
            bool ok = cmd.ExecuteNonQuery() > 0;
            if (ok)
            {
                PushFieldsToRemote(filePath, new Dictionary<string, object?> { ["quantity"] = safeQty });
            }
            return ok;
        }

        /// <summary>更新单条记录「是否已切割」（供 TS 页面人工勾选）。</summary>
        public bool UpdateIsCut(long id, bool isCut)
        {
            if (id <= 0)
            {
                return false;
            }

            if (_useRemote)
            {
                return UpdateIsCutRemote(id, isCut);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            string? filePath = TryGetFilePathById(connection, id);
            using var cmd = new SQLiteCommand(
                "UPDATE part_drawing_dimensions SET is_cut = @is_cut WHERE id = @id",
                connection);
            cmd.Parameters.AddWithValue("@is_cut", isCut ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", id);
            bool ok = cmd.ExecuteNonQuery() > 0;
            if (ok)
            {
                PushFieldsToRemote(filePath, new Dictionary<string, object?> { ["is_cut"] = isCut ? 1 : 0 });
            }
            return ok;
        }

        private static string? TryGetFilePathById(SQLiteConnection connection, long id)
        {
            using var cmd = new SQLiteCommand(
                "SELECT file_path FROM part_drawing_dimensions WHERE id = @id LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@id", id);
            object? value = cmd.ExecuteScalar();
            return value == null || value == DBNull.Value ? null : Convert.ToString(value);
        }

        private static string NormalizePartFilePath(string? filePath)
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

        /// <summary>优先用 .sldprt 文件名（stem），避免 SW 配置名与 BOM/磁盘名不一致。</summary>
        private static string NormalizePartName(string? partName, string? partPathFallback = null)
        {
            string path = NormalizePartFilePath(partPathFallback);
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

        private static string ToSqlLikeFileSuffix(string partName)
        {
            string escaped = (partName ?? "")
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
            return "%" + escaped + ".sldprt";
        }

        private static void BindThumbnailLookupParameters(
            SQLiteCommand cmd,
            string partName,
            string? partPath = null)
        {
            string normalizedPath = NormalizePartFilePath(partPath);
            cmd.Parameters.AddWithValue("@part_name", partName);
            cmd.Parameters.AddWithValue("@part_path", normalizedPath);
            cmd.Parameters.AddWithValue("@file_suffix", ToSqlLikeFileSuffix(partName));
        }

        private const string ThumbnailLookupMatchSql = @"
                  (
                    part_name = @part_name COLLATE NOCASE
                    OR (@part_path != '' AND (file_path = @part_path OR part_path = @part_path))
                    OR lower(file_path) LIKE lower(@file_suffix) ESCAPE '\'
                    OR (part_path IS NOT NULL AND lower(part_path) LIKE lower(@file_suffix) ESCAPE '\')
                  )";

        /// <summary>按零件名是否已有非空缩略图（不加载 BLOB）。优先查统一缩略图库。可选 <paramref name="partPath"/> 按磁盘路径匹配。</summary>
        public bool HasThumbnailByPartName(string partName, string? partPath = null)
        {
            string normalized = NormalizePartName(partName, partPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            // 优先查统一缩略图库
            try
            {
                if (PartThumbnailStore.Shared.HasThumbnail(normalized, partPath))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"HasThumbnailByPartName: 统一库查询失败 {ex.Message}");
            }

            if (_useRemote)
            {
                return HasThumbnailInLocalDbRemote(normalized, partPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand($@"
                SELECT 1
                FROM part_drawing_dimensions
                WHERE {ThumbnailLookupMatchSql}
                  AND thumbnail_png IS NOT NULL
                  AND length(thumbnail_png) > 0
                LIMIT 1", connection);
            BindThumbnailLookupParameters(cmd, normalized, partPath);
            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value;
        }

        /// <summary>兼容旧调用：从路径取文件名作为零件名再查。</summary>
        public bool HasThumbnailByFilePath(string filePath)
        {
            return HasThumbnailByPartName(NormalizePartName(null, filePath), filePath);
        }

        /// <summary>仅查本地出图尺寸库是否有缩略图（不查统一缩略图库）。</summary>
        public bool HasThumbnailInLocalDb(string partName, string? partPath = null)
        {
            string normalized = NormalizePartName(partName, partPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return false;
            }

            if (_useRemote)
            {
                return HasThumbnailInLocalDbRemote(normalized, partPath);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand($@"
                SELECT 1
                FROM part_drawing_dimensions
                WHERE {ThumbnailLookupMatchSql}
                  AND thumbnail_png IS NOT NULL
                  AND length(thumbnail_png) > 0
                LIMIT 1", connection);
            BindThumbnailLookupParameters(cmd, normalized, partPath);
            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value;
        }

        /// <summary>将 <c>part_name</c> 纠正为 .sldprt 文件名（配置名残留时）。</summary>
        public int FixMisalignedPartNameFromPath(string partPath, string? canonicalPartName = null)
        {
            string normalizedPath = NormalizePartFilePath(partPath);
            string canonical = NormalizePartName(canonicalPartName, normalizedPath);
            if (string.IsNullOrWhiteSpace(normalizedPath) || string.IsNullOrWhiteSpace(canonical))
            {
                return 0;
            }

            if (_useRemote)
            {
                return FixMisalignedPartNameFromPathRemote(normalizedPath, canonical);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand(@"
                UPDATE part_drawing_dimensions
                SET part_name = @part_name
                WHERE (file_path = @part_path OR part_path = @part_path)
                  AND part_name != @part_name COLLATE NOCASE", connection);
            cmd.Parameters.AddWithValue("@part_name", canonical);
            cmd.Parameters.AddWithValue("@part_path", normalizedPath);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>将已有缩略图复制到同名但 <c>thumbnail_png</c> 为空的行。</summary>
        public int PropagateThumbnailToMissingRowsByPartName(string partName, string? partPath = null)
        {
            string normalized = NormalizePartName(partName, partPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return 0;
            }

            byte[]? png = TryGetLatestThumbnailByPartName(normalized, partPath);
            if (png == null || png.Length == 0)
            {
                return 0;
            }

            if (_useRemote)
            {
                return PropagateThumbnailToMissingRowsByPartNameRemote(normalized, partPath, png);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand($@"
                UPDATE part_drawing_dimensions
                SET thumbnail_png = @thumbnail_png
                WHERE {ThumbnailLookupMatchSql}
                  AND (thumbnail_png IS NULL OR length(thumbnail_png) = 0)", connection);
            cmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = png;
            BindThumbnailLookupParameters(cmd, normalized, partPath);
            return cmd.ExecuteNonQuery();
        }

        private int FixMisalignedPartNameFromPathRemote(string normalizedPath, string canonical)
        {
            JArray? byFile = RemoteClient.SelectWhere(RemoteTableName, "file_path", normalizedPath, 50);
            JArray? byPart = RemoteClient.SelectWhere(RemoteTableName, "part_path", normalizedPath, 50);
            var ids = new HashSet<long>();
            foreach (JArray? arr in new[] { byFile, byPart })
            {
                if (arr == null)
                {
                    continue;
                }

                foreach (JToken token in arr)
                {
                    if (token is not JObject o)
                    {
                        continue;
                    }

                    long id = o["id"]?.Value<long>() ?? 0;
                    if (id <= 0)
                    {
                        continue;
                    }

                    string? existing = o["part_name"]?.Value<string>() ?? "";
                    if (string.Equals(existing.Trim(), canonical.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ids.Add(id);
                }
            }

            int changed = 0;
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            foreach (long id in ids)
            {
                try
                {
                    RemoteClient.UpdateWhere(RemoteTableName, new Dictionary<string, object?> { ["part_name"] = canonical, ["updated_at"] = now }, "id", id.ToString());
                    changed++;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[part_drawing_dimensions] 远端修正 part_name 失败: {ex.Message}");
                }
            }

            return changed;
        }

        private int PropagateThumbnailToMissingRowsByPartNameRemote(string normalized, string? partPath, byte[] png)
        {
            JArray? rows = RemoteClient.SelectWhere(RemoteTableName, "part_name", normalized, 100);
            if (rows == null || rows.Count == 0)
            {
                return 0;
            }

            string? pPath = string.IsNullOrWhiteSpace(partPath) ? null : partPath.Trim();
            string hex = ApiDbProxyClient.BytesToHex(png);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            int changed = 0;
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                long id = o["id"]?.Value<long>() ?? 0;
                if (id <= 0)
                {
                    continue;
                }

                string? name = o["part_name"]?.Value<string>()?.Trim();
                string? path = o["part_path"]?.Value<string>()?.Trim() ?? o["file_path"]?.Value<string>()?.Trim();
                string? existingHex = o["thumbnail_png"]?.Value<string>();
                if (!string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(path, pPath, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(existingHex) && existingHex.Length > 1)
                {
                    continue;
                }

                try
                {
                    RemoteClient.UpdateWhere(RemoteTableName, new Dictionary<string, object?> { ["thumbnail_png"] = hex, ["updated_at"] = now }, "id", id.ToString());
                    changed++;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[part_drawing_dimensions] 远端传播缩略图失败: {ex.Message}");
                }
            }

            return changed;
        }

        private bool TryWriteMissingThumbnailRemote(
            string normalizedPartPath,
            string normalizedPartName,
            string category,
            byte[] thumbnailPng,
            string? assemblyPath,
            string source,
            bool syncToUnifiedStore)
        {
            // 与本地路径一致：仅以出图尺寸库是否已有缩略图为准。
            if (HasThumbnailInLocalDb(normalizedPartName, normalizedPartPath))
            {
                FixMisalignedPartNameFromPathRemote(normalizedPartPath, normalizedPartName);
                return false;
            }

            string? pPath = string.IsNullOrWhiteSpace(normalizedPartPath) ? null : normalizedPartPath;
            JArray? byName = RemoteClient.SelectWhere(RemoteTableName, "part_name", normalizedPartName, 50);
            JArray? byPath = string.IsNullOrWhiteSpace(pPath)
                ? null
                : RemoteClient.SelectWhere(RemoteTableName, "part_path", pPath, 50);
            JObject? existing = null;
            foreach (JArray? arr in new[] { byName, byPath })
            {
                if (arr == null)
                {
                    continue;
                }

                foreach (JToken token in arr)
                {
                    if (token is not JObject o)
                    {
                        continue;
                    }

                    string? name = o["part_name"]?.Value<string>()?.Trim();
                    string? path = o["part_path"]?.Value<string>()?.Trim() ?? o["file_path"]?.Value<string>()?.Trim();
                    if (string.Equals(name, normalizedPartName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(path, pPath, StringComparison.Ordinal))
                    {
                        existing = o;
                        break;
                    }
                }

                if (existing != null)
                {
                    break;
                }
            }

            string hex = ApiDbProxyClient.BytesToHex(thumbnailPng);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            if (existing != null)
            {
                long id = existing["id"]?.Value<long>() ?? 0;
                string? existingHex = existing["thumbnail_png"]?.Value<string>();
                if (id > 0 && (string.IsNullOrWhiteSpace(existingHex) || existingHex.Length <= 1))
                {
                    try
                    {
                        RemoteClient.UpdateWhere(RemoteTableName, new Dictionary<string, object?>
                        {
                            ["thumbnail_png"] = hex,
                            ["part_name"] = normalizedPartName,
                            ["updated_at"] = now
                        }, "id", id.ToString());
                        if (syncToUnifiedStore)
                        {
                            TrySyncThumbnailToUnifiedStore(normalizedPartName, normalizedPartPath, thumbnailPng, source);
                        }

                        return true;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[part_drawing_dimensions] 远端更新缺失缩略图失败: {ex.Message}");
                        return false;
                    }
                }
            }

            string insertFilePath = string.IsNullOrWhiteSpace(normalizedPartPath)
                ? normalizedPartName
                : normalizedPartPath;
            try
            {
                var fields = new Dictionary<string, object?>
                {
                    ["part_name"] = normalizedPartName,
                    ["part_path"] = pPath,
                    ["file_path"] = insertFilePath,
                    ["category"] = category ?? "",
                    ["thumbnail_png"] = hex,
                    ["quantity"] = 1,
                    ["source"] = source ?? "",
                    ["created_at"] = now,
                    ["updated_at"] = now
                };
                if (!string.IsNullOrWhiteSpace(assemblyPath))
                {
                    fields["assembly_path"] = assemblyPath.Trim();
                }

                RemoteClient.InsertBatch(RemoteTableName, fields.Keys.ToList(), new List<Dictionary<string, object?>> { fields });
                if (syncToUnifiedStore)
                {
                    TrySyncThumbnailToUnifiedStore(normalizedPartName, normalizedPartPath, thumbnailPng, source);
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[part_drawing_dimensions] 远端插入缺失缩略图失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 仅在尚无缩略图时写入：按零件名匹配已有行并只更新 <c>thumbnail_png</c>；无行则插入最小记录。
        /// </summary>
        public bool TryWriteMissingThumbnail(
            string partPath,
            string partName,
            string category,
            byte[] thumbnailPng,
            string? assemblyPath,
            string source,
            bool syncToUnifiedStore = true)
        {
            if (thumbnailPng == null || thumbnailPng.Length == 0)
            {
                return false;
            }

            string normalizedPartPath = NormalizePartFilePath(partPath);
            string normalizedPartName = NormalizePartName(partName, normalizedPartPath);
            if (string.IsNullOrWhiteSpace(normalizedPartName))
            {
                return false;
            }

            // 只查出图尺寸库：统一库已有不等于本表已有（刷新回填 / 新写入都依赖此判断）。
            if (HasThumbnailInLocalDb(normalizedPartName, normalizedPartPath))
            {
                FixMisalignedPartNameFromPath(normalizedPartPath, normalizedPartName);
                return false;
            }

            if (_useRemote)
            {
                return TryWriteMissingThumbnailRemote(normalizedPartPath, normalizedPartName, category, thumbnailPng, assemblyPath, source, syncToUnifiedStore);
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasPartPathCol = ColumnExists(connection, "part_path");
            bool hasAssemblyPathCol = ColumnExists(connection, "assembly_path");

            long existingId = 0;
            using (var findCmd = new SQLiteCommand($@"
                SELECT id
                FROM part_drawing_dimensions
                WHERE {ThumbnailLookupMatchSql}
                ORDER BY created_at DESC, id DESC
                LIMIT 1", connection))
            {
                BindThumbnailLookupParameters(findCmd, normalizedPartName, normalizedPartPath);
                object? idVal = findCmd.ExecuteScalar();
                if (idVal != null && idVal != DBNull.Value)
                {
                    existingId = Convert.ToInt64(idVal);
                }
            }

            if (existingId > 0)
            {
                using var updateCmd = new SQLiteCommand(@"
                    UPDATE part_drawing_dimensions
                    SET thumbnail_png = @thumbnail_png,
                        part_name = @part_name
                    WHERE id = @id
                      AND (thumbnail_png IS NULL OR length(thumbnail_png) = 0)", connection);
                updateCmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = thumbnailPng;
                updateCmd.Parameters.AddWithValue("@part_name", normalizedPartName);
                updateCmd.Parameters.AddWithValue("@id", existingId);
                bool updateOk = updateCmd.ExecuteNonQuery() > 0;
                if (updateOk && syncToUnifiedStore)
                {
                    TrySyncThumbnailToUnifiedStore(normalizedPartName, normalizedPartPath, thumbnailPng, source);
                }
                return updateOk;
            }

            string insertCols = "part_name, file_path, category, thumbnail_png, quantity, source, created_at";
            string insertVals = "@part_name, @file_path, @category, @thumbnail_png, @quantity, @source, @created_at";
            if (hasPartPathCol)
            {
                insertCols += ", part_path";
                insertVals += ", @part_path";
            }

            if (hasAssemblyPathCol)
            {
                insertCols += ", assembly_path";
                insertVals += ", @assembly_path";
            }

            string insertFilePath = string.IsNullOrWhiteSpace(normalizedPartPath)
                ? normalizedPartName
                : normalizedPartPath;

            using var insertCmd = new SQLiteCommand($@"
                INSERT INTO part_drawing_dimensions ({insertCols})
                VALUES ({insertVals})", connection);
            insertCmd.Parameters.AddWithValue("@part_name", normalizedPartName);
            insertCmd.Parameters.AddWithValue("@file_path", insertFilePath);
            insertCmd.Parameters.AddWithValue("@category", category ?? "");
            insertCmd.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value = thumbnailPng;
            insertCmd.Parameters.AddWithValue("@quantity", 1);
            insertCmd.Parameters.AddWithValue("@source", source ?? "");
            insertCmd.Parameters.AddWithValue("@created_at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            if (hasPartPathCol && !string.IsNullOrWhiteSpace(normalizedPartPath))
            {
                insertCmd.Parameters.AddWithValue("@part_path", normalizedPartPath);
            }

            if (hasAssemblyPathCol)
            {
                string? asm = (assemblyPath ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(asm))
                {
                    try
                    {
                        asm = Path.GetFullPath(asm);
                    }
                    catch
                    {
                        // 保留原路径
                    }
                }

                insertCmd.Parameters.AddWithValue(
                    "@assembly_path",
                    string.IsNullOrWhiteSpace(asm) ? (object)DBNull.Value : asm);
            }

            bool insertOk = insertCmd.ExecuteNonQuery() > 0;
            if (insertOk && syncToUnifiedStore)
            {
                TrySyncThumbnailToUnifiedStore(normalizedPartName, normalizedPartPath, thumbnailPng, source);
            }
            return insertOk;
        }

        /// <summary>将缩略图同步到统一缩略图库（静默失败）。</summary>
        private static void TrySyncThumbnailToUnifiedStore(string partName, string? partPath, byte[] pngBytes, string? source, long? fileSize = null)
        {
            try
            {
                PartThumbnailStore.Shared.UpsertThumbnail(partName, partPath, pngBytes, source, fileSize);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TrySyncThumbnailToUnifiedStore: {ex.Message}");
            }
        }

        private byte[]? TryGetThumbnailPngByIdRemote(long id)
        {
            if (id <= 0)
            {
                return null;
            }

            JArray? rows = RemoteClient.SelectWhere(RemoteTableName, "id", id.ToString(), 1);
            if (rows == null || rows.Count == 0 || rows[0] is not JObject o)
            {
                return null;
            }

            string? hex = o["thumbnail_png"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(hex) || hex.Length <= 1)
            {
                return null;
            }

            try
            {
                byte[] bytes = ApiDbProxyClient.HexToBytes(hex);
                return bytes.Length > 0 ? bytes : null;
            }
            catch
            {
                return null;
            }
        }

        private Dictionary<long, byte[]> QueryThumbnailsByIdsRemote(IEnumerable<long> ids)
        {
            var result = new Dictionary<long, byte[]>();
            if (ids == null)
            {
                return result;
            }

            List<long> validIds = ids.Where(id => id > 0).Distinct().ToList();
            if (validIds.Count == 0)
            {
                return result;
            }

            JArray? all = RemoteClient.SelectAll(RemoteTableName);
            if (all == null)
            {
                return result;
            }

            var idSet = new HashSet<long>(validIds);
            foreach (JToken token in all)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                long rowId = o["id"]?.Value<long>() ?? 0;
                if (!idSet.Contains(rowId))
                {
                    continue;
                }

                string? hex = o["thumbnail_png"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(hex) || hex.Length <= 1)
                {
                    continue;
                }

                try
                {
                    byte[] bytes = ApiDbProxyClient.HexToBytes(hex);
                    if (bytes.Length > 0)
                    {
                        result[rowId] = bytes;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return result;
        }

        /// <summary>兼容旧调用：从路径取文件名作为零件名再查。</summary>
        public byte[]? TryGetLatestThumbnailByFilePath(string filePath)
        {
            return TryGetLatestThumbnailByPartName(NormalizePartName(null, filePath), filePath);
        }

        /// <summary>按零件名取最近一条非空缩略图（new_drw 等复用，避免重复 SaveBMP）。优先查统一缩略图库。可选 <paramref name="partPath"/> 按磁盘路径匹配。</summary>
        public byte[]? TryGetLatestThumbnailByPartName(string partName, string? partPath = null, long? fileSize = null)
        {
            string normalized = NormalizePartName(partName, partPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return null;
            }

            // 优先从统一缩略图库查找
            try
            {
                byte[]? unified = PartThumbnailStore.Shared.TryGetThumbnail(normalized, partPath, fileSize);
                if (unified != null && unified.Length > 0)
                {
                    return unified;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetLatestThumbnailByPartName: 统一库查询失败 {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// 查询选中零件在数据库中的缩略图，用于显示。
        /// 若存在缩略图则返回 PNG 字节数组且 <paramref name="hasThumbnail"/> 为 true；
        /// 否则返回 null 且 <paramref name="hasThumbnail"/> 为 false（调用方可据此显示"没有缩略图"）。
        /// </summary>
        public byte[]? QueryThumbnailForDisplay(string filePath, out bool hasThumbnail)
        {
            byte[]? png = TryGetLatestThumbnailByFilePath(filePath);
            hasThumbnail = png != null && png.Length > 0;
            if (hasThumbnail)
            {
                Console.WriteLine($"[缩略图查询] {Path.GetFileName(filePath)}: 有缩略图 ({png!.Length} bytes)");
                return png;
            }

            Console.WriteLine($"[缩略图查询] {Path.GetFileName(filePath)}: 没有缩略图");
            return null;
        }

        /// <summary>按记录 id 读取缩略图 PNG BLOB。</summary>
        public byte[]? TryGetThumbnailPngById(long id)
        {
            if (id <= 0)
            {
                return null;
            }

            if (_useRemote)
            {
                return TryGetThumbnailPngByIdRemote(id);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT thumbnail_png
                FROM part_drawing_dimensions
                WHERE id = @id
                  AND thumbnail_png IS NOT NULL
                LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@id", id);
            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = (byte[])value;
            return bytes.Length > 0 ? bytes : null;
        }

        /// <summary>批量查询选中记录的缩略图（跳过无缩略图的记录）。</summary>
        /// <returns>id → thumbnail_png 字典；仅包含有非空缩略图的记录。</returns>
        public Dictionary<long, byte[]> QueryThumbnailsByIds(IEnumerable<long> ids)
        {
            var result = new Dictionary<long, byte[]>();
            if (ids == null)
            {
                return result;
            }

            List<long> validIds = ids.Where(id => id > 0).Distinct().ToList();
            if (validIds.Count == 0)
            {
                return result;
            }

            if (_useRemote)
            {
                return QueryThumbnailsByIdsRemote(validIds);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();

            // 分批查询，避免 IN 子句过长
            const int batchSize = 200;
            for (int i = 0; i < validIds.Count; i += batchSize)
            {
                List<long> batch = validIds.GetRange(i, Math.Min(batchSize, validIds.Count - i));
                string placeholders = string.Join(",", batch.Select((_, idx) => $"@id{idx}"));
                string sql = $@"
                    SELECT id, thumbnail_png
                    FROM part_drawing_dimensions
                    WHERE id IN ({placeholders})
                      AND thumbnail_png IS NOT NULL
                      AND length(thumbnail_png) > 0";
                using var cmd = new SQLiteCommand(sql, connection);
                for (int j = 0; j < batch.Count; j++)
                {
                    cmd.Parameters.AddWithValue($"@id{j}", batch[j]);
                }

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long rowId = reader.GetInt64(0);
                    if (!reader.IsDBNull(1))
                    {
                        byte[] bytes = (byte[])reader.GetValue(1);
                        if (bytes.Length > 0)
                        {
                            result[rowId] = bytes;
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>导出 Excel 用：含缩略图 BLOB。</summary>
        public List<PartDrawingDimensionRecord> QueryRecentWithThumbnails(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));

            if (_useRemote)
            {
                return QueryRecentRemote(safeLimit, search, includeThumbnail: true);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasAssemblyPath = ColumnExists(connection, "assembly_path");
            bool hasThicknessCols = ColumnExists(connection, "thickness_mm");
            bool hasMaterialDisplayCol = ColumnExists(connection, "material_display");
            bool hasIsCutCol = ColumnExists(connection, "is_cut");
            bool hasPartPathCol = ColumnExists(connection, "part_path");
            bool hasPaintCols = ColumnExists(connection, "paint_color");

            string selectCols = @"
                id, part_name, file_path, drw_path, category, spec_dimension,
                unfolded_dimension, surface_area, source, created_at, thumbnail_png, quantity";
            if (hasPartPathCol)
            {
                selectCols += ", part_path";
            }
            if (hasThicknessCols)
            {
                selectCols += ", thickness_mm, is_stainless";
            }
            if (hasMaterialDisplayCol)
            {
                selectCols += ", material_display";
            }
            if (hasAssemblyPath)
            {
                selectCols += ", assembly_path";
            }
            if (hasIsCutCol)
            {
                selectCols += ", is_cut";
            }
            if (hasPaintCols)
            {
                selectCols += ", paint_color, is_painted";
            }

            string sql = $@"
                SELECT {selectCols}
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += BuildRecentSearchClause(hasAssemblyPath, hasMaterialDisplayCol, hasPartPathCol, hasPaintCols);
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
                int thumbOrd = reader.GetOrdinal("thumbnail_png");
                if (!reader.IsDBNull(thumbOrd))
                {
                    thumb = (byte[])reader.GetValue(thumbOrd);
                }

                var row = ReadRecentRow(reader, hasAssemblyPath, hasThicknessCols, hasMaterialDisplayCol, hasIsCutCol, hasPartPathCol, hasPaintCols);
                row.ThumbnailPng = thumb;
                rows.Add(row);
            }

            EnrichPaintFromVectorStore(rows);
            return rows;
        }
    }

    public static class PartDrawingDimensionRecorder
    {
        /// <summary>仅记录路径落在 cqh-图纸 下「散件 / 订单 / 打包机」目录树的零件。</summary>
        private static readonly string[] RecordablePathMarkers = { "散件", "订单", "打包机" };

        private static PartDrawingDimensionDatabase? _db;

        private static PartDrawingDimensionDatabase Db => _db ??= new PartDrawingDimensionDatabase();

        private static string DbConnectionString => Db.ConnectionString;

        private static bool ShouldRecordPartPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            foreach (string marker in RecordablePathMarkers)
            {
                if (filePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static int ResolvePartQuantity(ModelDoc2 partDoc)
        {
            string[] scopes = { "", "Default" };
            foreach (string scope in scopes)
            {
                try
                {
                    string raw = partDoc.GetCustomInfoValue(scope, "数量")?.Trim() ?? "";
                    if (int.TryParse(raw, out int qty) && qty > 0)
                    {
                        return qty;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return 1;
        }

        private static string? NormalizeAssemblyPath(string? assemblyPath)
        {
            string trimmed = (assemblyPath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return null;
            }

            try
            {
                return File.Exists(trimmed) ? Path.GetFullPath(trimmed) : trimmed;
            }
            catch
            {
                return trimmed;
            }
        }

        /// <summary>
        /// 活动文档为装配体时用其路径；否则 SW 中仅有一个已保存装配体仍打开时用该路径。
        /// </summary>
        public static string? TryResolveOpenAssemblyPath(SldWorks? swApp)
        {
            if (swApp == null)
            {
                return null;
            }

            var active = (ModelDoc2)swApp.ActiveDoc;
            if (active != null && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return NormalizeAssemblyPath(active.GetPathName());
            }

            object? docsRaw = swApp.GetDocuments();
            if (docsRaw is not object[] docs)
            {
                return null;
            }

            string? candidate = null;
            foreach (object item in docs)
            {
                if (item is not ModelDoc2 doc)
                {
                    continue;
                }

                if (doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    continue;
                }

                string? path = NormalizeAssemblyPath(doc.GetPathName());
                if (path == null)
                {
                    continue;
                }

                if (candidate != null
                    && !string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                candidate = path;
            }

            return candidate;
        }

        /// <summary>解析工程图 DWG 输出路径（已存在则取实际路径，否则取规则路径）。</summary>
        private static string ResolveRecordedDwgPath(
            ModelDoc2 partDoc,
            string partFilePath,
            string? drwPath,
            string? assemblyPath)
        {
            string? dwgOutputRootOverride = null;
            string? normalizedAssembly = NormalizeAssemblyPath(assemblyPath);
            if (!string.IsNullOrWhiteSpace(normalizedAssembly))
            {
                dwgOutputRootOverride = Path.GetDirectoryName(normalizedAssembly);
            }

            string? normalizedDrwPath = null;
            if (!string.IsNullOrWhiteSpace(drwPath))
            {
                normalizedDrwPath = File.Exists(drwPath) || drwPath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFullPath(drwPath)
                    : drwPath.Trim();
            }
            else
            {
                string? partDir = Path.GetDirectoryName(partFilePath);
                string partBase = Path.GetFileNameWithoutExtension(partFilePath);
                if (!string.IsNullOrEmpty(partDir) && !string.IsNullOrEmpty(partBase))
                {
                    normalizedDrwPath = Path.Combine(partDir, partBase + ".slddrw");
                }
            }

            if (!string.IsNullOrWhiteSpace(normalizedDrwPath))
            {
                if (DwgOutputPaths.TryResolveExistingDrawingDwgPath(
                        normalizedDrwPath,
                        partDoc,
                        out string existingDwg,
                        dwgOutputRootOverride)
                    && !string.IsNullOrWhiteSpace(existingDwg))
                {
                    return existingDwg;
                }

                string computed = DwgOutputPaths.GetDrawingDwgFilePath(
                    normalizedDrwPath,
                    partDoc,
                    dwgOutputRootOverride);
                if (!string.IsNullOrWhiteSpace(computed))
                {
                    return computed;
                }
            }

            return partFilePath;
        }

        public static void Record(
            SldWorks? swApp,
            ModelDoc2 partDoc,
            asm2bom.BomPartCategoryResolution resolution,
            string? drwPath,
            string source,
            string? assemblyPath = null,
            bool forceRegenerate = false)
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
                if (!ShouldRecordPartPath(filePath))
                {
                    Console.WriteLine(
                        $"[part_drawing_dimensions] 跳过（路径不含散件/订单/打包机）: {filePath}");
                    return;
                }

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

                string? resolvedAssemblyPath = NormalizeAssemblyPath(assemblyPath) ?? TryResolveOpenAssemblyPath(swApp);
                string recordedFilePath = ResolveRecordedDwgPath(
                    partDoc,
                    filePath,
                    normalizedDrwPath,
                    resolvedAssemblyPath);

                // 获取零件文件大小，用于缩略图缓存优化
                long? fileSize = null;
                string? partModificationTime = null;
                try
                {
                    if (File.Exists(filePath))
                    {
                        var fileInfo = new FileInfo(filePath);
                        fileSize = fileInfo.Length;
                        partModificationTime = fileInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"获取零件文件信息失败: {ex.Message}");
                }

                // 出图（new_drw / new_drw_cnc）时生成；刷新模型时由 EnsureMissingThumbnails 批量补缺失缩略图。
                byte[]? thumbnailPng = PartThumbnailStore.Shared.TryGetThumbnail(partName, filePath, fileSize);
                string thumbnailSource = thumbnailPng != null ? "沿用已有" : "无";
                bool allowRegenerateThumbnail =
                    IsSheetMetalCategory(resolution.Category)
                    && (string.Equals(source, "new_drw", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(source, "new_drw_cnc", StringComparison.OrdinalIgnoreCase));
                if (thumbnailPng == null
                    && allowRegenerateThumbnail
                    && swApp != null
                    && asm2bom.TryExportPartThumbnailPngBytes(swApp, filePath, out byte[]? pngBytes)
                    && pngBytes != null
                    && pngBytes.Length > 0)
                {
                    thumbnailPng = pngBytes;
                    thumbnailSource = "新生成";
                    // 存储到统一缩略图库，带上文件大小
                    PartThumbnailStore.Shared.UpsertThumbnail(partName, filePath, pngBytes, source, fileSize);
                }

                double? thicknessMm = resolution.SheetMetalThicknessMm > 0
                    ? resolution.SheetMetalThicknessMm
                    : null;

                drawing_process_flow.PartPaintInfo paintInfo = drawing_process_flow.ResolvePaintInfo(
                    swApp,
                    partDoc,
                    resolvedAssemblyPath);

                string specDimension = resolution.DimensionDisplay ?? "";
                if (string.Equals(source, "new_drw_cnc", StringComparison.OrdinalIgnoreCase) && partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    if (PartDimensionHelper.TryFormatCylinderSpecDisplay((PartDoc)partDoc, out string cylinderSpec))
                    {
                        // 圆柱件：规格用 Ø直径x长度，不追加长×宽×高
                        specDimension = cylinderSpec;
                    }
                    else
                    {
                        string bodyBox = asm2bom.FormatPartSolidBodiesUnionBoxDisplay((PartDoc)partDoc);
                        if (!string.IsNullOrWhiteSpace(bodyBox))
                        {
                            specDimension = string.IsNullOrWhiteSpace(specDimension) ? bodyBox : $"{specDimension} {bodyBox}";
                        }
                    }
                }

                var row = new PartDrawingDimensionRecord
                {
                    PartName = partName,
                    FilePath = recordedFilePath,
                    PartPath = filePath,
                    DrwPath = normalizedDrwPath,
                    Category = resolution.Category ?? "",
                    SpecDimension = specDimension,
                    UnfoldedDimension = resolution.UnfoldedDimensionDisplay ?? "",
                    SurfaceArea = surfaceArea,
                    ThicknessMm = thicknessMm,
                    IsStainless = resolution.IsStainlessSheetMetal,
                    MaterialDisplay = resolution.MaterialDisplay ?? "",
                    ThumbnailPng = thumbnailPng,
                    Quantity = ResolvePartQuantity(partDoc),
                    AssemblyPath = resolvedAssemblyPath,
                    IsPainted = paintInfo.IsPainted,
                    PaintColor = paintInfo.PaintColor ?? "",
                    Source = source ?? "",
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    PartModificationTime = partModificationTime,
                };

                long id = Db.Upsert(row);
                string massText = PartDrawingDimensionDatabase.FormatMassDisplay(row);
                Console.WriteLine(
                    $"[part_drawing_dimensions] 已写入（覆盖同路径） #{id} @ {row.CreatedAt}: {partName} | DWG={recordedFilePath} | 数量={row.Quantity} | 规格={row.SpecDimension} | 展开={row.UnfoldedDimension} | 表面积={surfaceArea?.ToString() ?? "—"} | 板厚={thicknessMm?.ToString("F2") ?? "—"} | 材质={(!string.IsNullOrWhiteSpace(row.MaterialDisplay) ? row.MaterialDisplay : "—")} | 喷漆={(!string.IsNullOrWhiteSpace(row.PaintColor) ? row.PaintColor : row.IsPainted ? "喷漆" : "—")} | 质量={(!string.IsNullOrEmpty(massText) ? massText + "kg" : "—")} | 装配体={(string.IsNullOrWhiteSpace(row.AssemblyPath) ? "—" : row.AssemblyPath)} | 缩略图={(thumbnailPng != null ? $"{thumbnailPng.Length}B({thumbnailSource})" : "无")} | 来源={source}");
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
            bool allowMaterialPropertyWrite = false,
            string? assemblyPath = null,
            bool forceRegenerate = false)
        {
            var resolution = asm2bom.ComputeBomStylePartCategory(
                partDoc,
                null,
                allowMaterialPropertyWrite,
                Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? ""));
            Record(swApp, partDoc, resolution, drwPath, source, assemblyPath, forceRegenerate);
            return resolution;
        }

        /// <summary>
        /// 检查零件自上次 newdrw 后是否已修改（用于批量导出缓存跳过）。
        /// 返回 true 表示零件已修改或无记录，需要重新生成工程图。
        /// </summary>
        public static bool IsPartModifiedSinceLastNewDrw(string partPath, string? assemblyPath = null)
        {
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
            {
                return true; // 文件不存在，需要生成
            }

            try
            {
                string normalizedPath = Path.GetFullPath(partPath);
                var fileInfo = new FileInfo(normalizedPath);
                string currentModTime = fileInfo.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");

                if (Db._useRemote)
                {
                    return IsPartModifiedSinceLastNewDrwRemote(normalizedPath, assemblyPath, currentModTime);
                }

                using var connection = new SQLiteConnection(DbConnectionString);
                connection.Open();
                PartDrawingDimensionDatabase.EnsureSchema(connection);

                // 优先按装配体上下文匹配；无命中时回退到该零件任意最近记录
                // （New_drw 曾清空 assemblyPath 导致历史行装配体字段为空/不一致）。
                object? result = null;
                if (!string.IsNullOrWhiteSpace(assemblyPath))
                {
                    using var cmdAsm = new SQLiteCommand(@"
                        SELECT part_modification_time
                        FROM part_drawing_dimensions
                        WHERE part_path = @part_path AND assembly_path = @assembly_path
                        ORDER BY id DESC LIMIT 1", connection);
                    cmdAsm.Parameters.AddWithValue("@part_path", normalizedPath);
                    cmdAsm.Parameters.AddWithValue("@assembly_path", Path.GetFullPath(assemblyPath));
                    result = cmdAsm.ExecuteScalar();
                }

                if (result == null || result == DBNull.Value)
                {
                    using var cmdAny = new SQLiteCommand(@"
                        SELECT part_modification_time
                        FROM part_drawing_dimensions
                        WHERE part_path = @part_path
                        ORDER BY id DESC LIMIT 1", connection);
                    cmdAny.Parameters.AddWithValue("@part_path", normalizedPath);
                    result = cmdAny.ExecuteScalar();
                }

                if (result == null || result == DBNull.Value)
                {
                    return true; // 无记录，需要生成
                }

                string lastModTime = result.ToString() ?? "";
                return !string.Equals(currentModTime, lastModTime, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IsPartModifiedSinceLastNewDrw 检查失败: {ex.Message}");
                return true; // 出错时保守处理，需要生成
            }
        }

        /// <summary>
        /// 查找已存在的工程图：优先零件同目录（与 New_drw 实际落盘一致），其次装配体目录。
        /// </summary>
        public static string? FindExistingDrawingPath(string partPath, string? assemblyPath = null)
        {
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return null;
            }

            try
            {
                string? partDrw = Path.ChangeExtension(Path.GetFullPath(partPath), ".slddrw");
                if (!string.IsNullOrWhiteSpace(partDrw) && File.Exists(partDrw))
                {
                    return partDrw;
                }

                string? ctxDrw = ResolveDrawingPathWithContext(partPath, assemblyPath);
                if (!string.IsNullOrWhiteSpace(ctxDrw) && File.Exists(ctxDrw))
                {
                    return Path.GetFullPath(ctxDrw);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"FindExistingDrawingPath: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// 批量 newdrw：零件未改且已有工程图时可整件跳过。
        /// </summary>
        public static bool ShouldSkipUnmodifiedNewDrw(string partPath, string? assemblyPath = null)
        {
            if (IsPartModifiedSinceLastNewDrw(partPath, assemblyPath))
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(FindExistingDrawingPath(partPath, assemblyPath));
        }

        /// <summary>
        /// 获取零件的工程图路径（考虑装配体上下文）。
        /// 装配体上下文时，工程图应生成在装配体文件夹而非零件文件夹。
        /// </summary>
        private static bool IsPartModifiedSinceLastNewDrwRemote(string normalizedPath, string? assemblyPath, string currentModTime)
        {
            JArray? rows = PartDrawingDimensionDatabase.RemoteClient.SelectWhere(PartDrawingDimensionDatabase.RemoteTableName, "part_path", normalizedPath, 100);
            if (rows == null || rows.Count == 0)
            {
                return true;
            }

            string? normalizedAssemblyPath = null;
            if (!string.IsNullOrWhiteSpace(assemblyPath))
            {
                try
                {
                    normalizedAssemblyPath = Path.GetFullPath(assemblyPath);
                }
                catch
                {
                    normalizedAssemblyPath = assemblyPath;
                }
            }

            var candidates = new List<(long Id, string ModTime, bool AsmMatch)>();
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? rowPartPath = o["part_path"]?.Value<string>();
                if (!string.Equals(rowPartPath, normalizedPath, StringComparison.Ordinal))
                {
                    continue;
                }

                string? mod = o["part_modification_time"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(mod))
                {
                    continue;
                }

                string? rowAssembly = o["assembly_path"]?.Value<string>();
                bool asmMatch = string.IsNullOrWhiteSpace(normalizedAssemblyPath)
                    || string.Equals(rowAssembly, normalizedAssemblyPath, StringComparison.OrdinalIgnoreCase);
                candidates.Add((o["id"]?.Value<long>() ?? 0, mod, asmMatch));
            }

            // 优先装配体匹配行；无命中则回退任意最近行
            string? lastModTime = candidates
                .Where(c => c.AsmMatch)
                .OrderByDescending(c => c.Id)
                .Select(c => c.ModTime)
                .FirstOrDefault()
                ?? candidates
                    .OrderByDescending(c => c.Id)
                    .Select(c => c.ModTime)
                    .FirstOrDefault();
            if (string.IsNullOrEmpty(lastModTime))
            {
                return true;
            }

            return !string.Equals(currentModTime, lastModTime, StringComparison.Ordinal);
        }

        public static string? ResolveDrawingPathWithContext(
            string partPath,
            string? assemblyPath = null)
        {
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return null;
            }

            string partDir = Path.GetDirectoryName(partPath) ?? "";
            string partName = Path.GetFileNameWithoutExtension(partPath);

            // 散件目录零件：工程图始终在零件旁，不进母装配体文件夹
            if (DwgOutputPaths.IsSanjianScopedPath(partPath))
            {
                return Path.Combine(partDir, partName + ".slddrw");
            }

            // 如果有装配体上下文，工程图生成在装配体文件夹
            if (!string.IsNullOrWhiteSpace(assemblyPath) && File.Exists(assemblyPath))
            {
                string assemblyDir = Path.GetDirectoryName(assemblyPath) ?? "";
                return Path.Combine(assemblyDir, partName + ".slddrw");
            }

            // 否则生成在零件文件夹
            return Path.Combine(partDir, partName + ".slddrw");
        }

        private static bool IsSheetMetalCategory(string? category)
        {
            string cat = (category ?? "").Trim();
            return string.Equals(cat, "钣金件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cat, "钣金件展开错误", StringComparison.OrdinalIgnoreCase)
                || cat.StartsWith("钣金件", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolvePartNameForThumbnail(string? partName, string partPath)
        {
            string fileStem = Path.GetFileNameWithoutExtension(partPath).Trim();
            if (!string.IsNullOrWhiteSpace(fileStem))
            {
                return fileStem;
            }

            return (partName ?? "").Trim();
        }

        /// <summary>刷新模型补缺失缩略图的统计结果（供进度弹窗明细展示）。</summary>
        public struct MissingThumbnailsEnsureResult
        {
            public int CandidateCount;
            public int UniqueScanned;
            public int Generated;
            public int Propagated;
            public int AlreadyHad;
            public int Skipped;
            public int Failed;
            public long UnifiedSyncMs;

            public int WrittenCount => Generated + Propagated;

            public string Summary =>
                $"扫描 {CandidateCount} 候选（去重 {UniqueScanned}），新生成 {Generated}，同名补全 {Propagated}，已有跳过 {AlreadyHad}，条件跳过 {Skipped}，失败 {Failed}";
        }

        /// <summary>
        /// 刷新模型：库中尚无缩略图的零件与喷漆装配体生成并写入。
        /// 统一库或出图库已命中则只做存在性扫描，不拉 BLOB、不回填。
        /// 除 BOM 扁平表外，亦扫描装配树内子装配体零件与喷漆 / 外购子装配体。
        /// </summary>
        /// <param name="onProgress">
        /// 进度回调：index（1-based 去重序号）、total（去重上限估）、partName、phase（scan/generate/propagate/sync）。
        /// </param>
        public static MissingThumbnailsEnsureResult EnsureMissingThumbnails(
            SldWorks? swApp,
            IEnumerable<(string PartPath, string PartName, string Category)>? parts,
            string? assemblyPath,
            ModelDoc2? assemblyModel = null,
            Action? shouldCancel = null,
            Action<int, int, string, string>? onProgress = null)
        {
            if (swApp == null)
            {
                return default;
            }

            var mergedParts = new List<(string PartPath, string PartName, string Category)>();
            if (parts != null)
            {
                mergedParts.AddRange(parts);
            }

            if (assemblyModel != null)
            {
                mergedParts.AddRange(asm2bom.CollectAllPartThumbnailCandidatesFromAssembly(assemblyModel, swApp));
            }

            if (mergedParts.Count == 0)
            {
                return default;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unifiedSyncBatch = new List<(string PartName, string? PartPath, byte[] PngBytes, string? Source, long? FileSize)>();
            int generated = 0;
            int propagated = 0;
            int alreadyHad = 0;
            int skipped = 0;
            int failed = 0;
            int uniqueIndex = 0;
            // 去重后上限未知，先用候选数作分母，进度弹窗显示用
            int progressTotal = Math.Max(1, mergedParts.Count);

            foreach ((string PartPath, string PartName, string Category) part in mergedParts)
            {
                shouldCancel?.Invoke();
                string path = (part.PartPath ?? "").Trim();
                if (string.IsNullOrWhiteSpace(path))
                {
                    skipped++;
                    continue;
                }

                bool isPart = path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool isAsm = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isAsm)
                {
                    skipped++;
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(path);
                }
                catch
                {
                    fullPath = path;
                }

                if (!seen.Add(fullPath))
                {
                    continue;
                }

                uniqueIndex++;
                string partName = ResolvePartNameForThumbnail(part.PartName, fullPath);
                if (string.IsNullOrWhiteSpace(partName))
                {
                    skipped++;
                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    failed++;
                    continue;
                }

                bool alreadyHasThumbnail;
                try
                {
                    alreadyHasThumbnail = Db.HasThumbnailByPartName(partName, fullPath);
                }
                catch (Exception thumbDbEx)
                {
                    // 单个零件的库检查失败不拖垮整批（如远程库瞬时不可达），按缺失记失败并继续。
                    failed++;
                    Debug.WriteLine($"EnsureMissingThumbnails: HasThumbnailByPartName({partName}): {thumbDbEx.Message}");
                    continue;
                }

                if (alreadyHasThumbnail)
                {
                    // 统一库或出图库已有：只做存在性检查，禁止拉 BLOB / 回填出图库（否则每次刷新都读整图且因
                    // TryWriteMissingThumbnail 早退写不上，同名补全会空转）。
                    if (uniqueIndex == 1 || uniqueIndex % 10 == 0)
                    {
                        onProgress?.Invoke(uniqueIndex, progressTotal, partName, "scan");
                    }

                    alreadyHad++;
                    continue;
                }

                try
                {
                    onProgress?.Invoke(uniqueIndex, progressTotal, partName, "generate");
                    // 与零件 BOM 同源：库未命中时优先 Shell GetJPGThumbnail（thumbcache），失败再 SaveBMP
                    if (!asm2bom.TryExportPartThumbnailPngBytes(swApp, fullPath, out byte[]? pngBytes)
                        || pngBytes == null
                        || pngBytes.Length == 0)
                    {
                        failed++;
                        Console.WriteLine($"[part_drawing_dimensions] 刷新模型：缩略图生成失败 {partName} ({fullPath})");
                        continue;
                    }
                    if (Db.TryWriteMissingThumbnail(
                            fullPath,
                            partName,
                            part.Category ?? "",
                            pngBytes,
                            assemblyPath,
                            "refresh_model",
                            syncToUnifiedStore: false))
                    {
                        generated++;
                        unifiedSyncBatch.Add((partName, fullPath, pngBytes, "refresh_model", null));
                        Db.FixMisalignedPartNameFromPath(fullPath, partName);
                        int filled = Db.PropagateThumbnailToMissingRowsByPartName(partName, fullPath);
                        if (filled > 0)
                        {
                            propagated += filled;
                        }

                        Console.WriteLine(
                            $"[part_drawing_dimensions] 刷新模型：缩略图已写入 {partName} ({pngBytes.Length}B)");
                    }
                    else
                    {
                        alreadyHad++;
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.WriteLine($"EnsureMissingThumbnails: {fullPath}: {ex.Message}");
                    Console.WriteLine($"[part_drawing_dimensions] 刷新模型：缩略图异常 {fullPath}: {ex.Message}");
                }
            }

            long unifiedSyncMs = 0;
            if (unifiedSyncBatch.Count > 0)
            {
                try
                {
                    onProgress?.Invoke(uniqueIndex, Math.Max(progressTotal, uniqueIndex), "统一库", "sync");
                    var syncSw = Stopwatch.StartNew();
                    PartThumbnailStore.Shared.UpsertThumbnails(unifiedSyncBatch);
                    syncSw.Stop();
                    unifiedSyncMs = syncSw.ElapsedMilliseconds;
                    Console.WriteLine(
                        $"[part_drawing_dimensions] 刷新模型：批量同步 {unifiedSyncBatch.Count} 条缩略图到统一库（{unifiedSyncMs}ms）");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"EnsureMissingThumbnails: 批量同步统一库失败 {ex.Message}");
                    Console.WriteLine($"[part_drawing_dimensions] 刷新模型：批量同步统一库失败 {ex.Message}");
                }
            }

            var result = new MissingThumbnailsEnsureResult
            {
                CandidateCount = mergedParts.Count,
                UniqueScanned = uniqueIndex,
                Generated = generated,
                Propagated = propagated,
                AlreadyHad = alreadyHad,
                Skipped = skipped,
                Failed = failed,
                UnifiedSyncMs = unifiedSyncMs,
            };

            Console.WriteLine(
                $"[part_drawing_dimensions] 刷新模型补缺失缩略图：{result.Summary}");

            return result;
        }
    }
}
