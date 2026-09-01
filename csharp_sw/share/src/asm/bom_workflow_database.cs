using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace tools
{
    public static class BomProductionStatus
    {
        public const string DefaultStatus = "未提交";

        public static readonly string[] SheetMetalStatuses = { "未提交", "已下料折弯", "已喷漆入库" };
        public static readonly string[] PurchasedStatuses = { "未提交", "已提交", "已入库" };
        public static readonly string[] PipeStatuses = { "未提交", "已提交", "已焊接", "已喷漆入库" };

        public static IReadOnlyList<string> OptionsForCategory(string categoryGroup)
        {
            string c = (categoryGroup ?? "").Trim();
            if (c == "钣金")
            {
                return SheetMetalStatuses;
            }

            if (c == "方管")
            {
                return PipeStatuses;
            }

            if (c == "外购")
            {
                return PurchasedStatuses;
            }

            return PurchasedStatuses;
        }

        public static string FinalStatusForCategory(string categoryGroup)
        {
            string c = (categoryGroup ?? "").Trim();
            if (c == "钣金" || c == "方管")
            {
                return "已喷漆入库";
            }

            if (c == "外购")
            {
                return "已入库";
            }

            return "已入库";
        }

        public static string Coerce(string categoryGroup, string raw)
        {
            string text = (raw ?? "").Trim();
            foreach (string option in OptionsForCategory(categoryGroup))
            {
                if (string.Equals(option, text, StringComparison.Ordinal))
                {
                    return option;
                }
            }

            return DefaultStatus;
        }

        public static int Rank(string categoryGroup, string status)
        {
            string coerced = Coerce(categoryGroup, status);
            IReadOnlyList<string> options = OptionsForCategory(categoryGroup);
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i], coerced, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return options.Count;
        }

        public static string FromLegacyIsProduced(string categoryGroup, bool isProduced)
        {
            return isProduced ? FinalStatusForCategory(categoryGroup) : DefaultStatus;
        }
    }

    public sealed class BomWorkflowExportRecord
    {
        public long Id { get; set; }
        public string AssemblyPath { get; set; } = "";
        public string ExportType { get; set; } = "";
        public string ExcelPath { get; set; } = "";
        public string AssemblyDisplayName { get; set; } = "";
        public string ExportedAt { get; set; } = "";
    }

    public sealed class BomWorkflowStatusLogRecord
    {
        public long Id { get; set; }
        public string ProductionStatus { get; set; } = "";
        public string ChangedAt { get; set; } = "";
    }

    public sealed class BomWorkflowItemRecord
    {
        public long Id { get; set; }
        public long ExportId { get; set; }
        public int RowIndex { get; set; }
        public string PartName { get; set; } = "";
        public int Quantity { get; set; } = 1;
        public string Dimension { get; set; } = "";
        public string CategoryGroup { get; set; } = "";
        public string PaintStatus { get; set; } = "";
        public string PaintColor { get; set; } = "";
        public string ProductionStatus { get; set; } = BomProductionStatus.DefaultStatus;
        /// <summary>Excel 分页 / 整机段名（零件 BOM 反查整机用）</summary>
        public string SectionName { get; set; } = "";
        public string PartPath { get; set; } = "";
        public int ChildCount { get; set; }
        public List<BomWorkflowItemChildRecord> Children { get; set; } = new();
    }

    public sealed class BomWorkflowItemChildRecord
    {
        public string ParentPartName { get; set; } = "";
        public int RowIndex { get; set; }
        public string PartName { get; set; } = "";
        public int Quantity { get; set; } = 1;
        public string Dimension { get; set; } = "";
        public string CategoryGroup { get; set; } = "";
        public string PaintStatus { get; set; } = "";
        public string PaintColor { get; set; } = "";
    }

    /// <summary>零件类别人工覆盖记录（自选下料页改类别，写 bom_part_category_overrides 表）。</summary>
    public sealed class BomWorkflowPartCategoryOverrideRecord
    {
        public string PartName { get; set; } = "";
        public string PartPath { get; set; } = "";
        /// <summary>BOM 标准类别：钣金件 / 管件 / 机加件 / 外购件 / 组合件 / 其他。</summary>
        public string Category { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// 数据根目录配置。通过环境变量 SW_DATA_DIR 可把所有 SQLite 数据库重定向到网络/公网共享目录。
    /// </summary>
    public static class DataPaths
    {
        public const string DefaultRoot = @"E:\my_data";
        public const string EnvironmentVariableName = "SW_DATA_DIR";

        public static string Root
        {
            get
            {
                string? env = Environment.GetEnvironmentVariable(EnvironmentVariableName)?.Trim();
                return string.IsNullOrWhiteSpace(env) ? DefaultRoot : env;
            }
        }

        public static string DbFile(string fileName)
        {
            return Path.Combine(Root, fileName);
        }
    }

    /// <summary>
    /// 流程大厅 BOM 明细与生产状态。默认库：<c>E:\my_data\bom_workflow.db</c>。
    /// </summary>
    public sealed class BomWorkflowDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("bom_workflow.db");

        /// <summary>
        /// 数据库路径配置覆盖（最高优先）。为空时退回到 <see cref="EnvironmentDbPathVariable"/> 环境变量，
        /// 再退回到 <see cref="DefaultDbPath"/>。支持在插件代码或外部脚本中临时切换。
        /// </summary>
        public static string? OverrideDbPath { get; set; }

        /// <summary>环境变量名：在不修改代码的情况下，可通过 set BOM_WORKFLOW_DB_PATH=... 切换数据库文件。</summary>
        public const string EnvironmentDbPathVariable = "BOM_WORKFLOW_DB_PATH";

        /// <summary>解析当前实际生效的数据库路径（Override &gt; 环境变量 &gt; 默认）。</summary>
        public static string ResolveDbPath()
        {
            string? overridePath = OverrideDbPath;
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return overridePath.Trim();
            }

            string? envPath = Environment.GetEnvironmentVariable(EnvironmentDbPathVariable);
            if (!string.IsNullOrWhiteSpace(envPath))
            {
                return envPath.Trim();
            }

            return DefaultDbPath;
        }

        private static readonly string[] CategorySortOrder =
        {
            "钣金", "方管", "机加", "外购", "喷漆", "焊接件", "装配体", "组合件", "其他", "",
        };

        private const string PaintUnitPartBomExportType = "喷漆单位零件BOM";
        private static readonly string[] OrderScopePathMarkers = { "订单", "散件", "打包机" };

        private const string RemoteExportsTable = "bom_workflow__bom_exports";
        private const string RemoteItemsTable = "bom_workflow__bom_export_items";
        private const string RemoteChildrenTable = "bom_workflow__bom_export_item_children";
        private const string RemoteStatusLogTable = "bom_workflow__bom_export_item_status_log";
        private const string RemotePartCategoryOverridesTable = "bom_workflow__part_category_overrides";

        private static readonly object _ensureRemoteTablesLock = new object();
        private static bool _remoteTablesEnsured;

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private bool _useRemote;

        public BomWorkflowDatabase(string? dbPath = null)
        {
            // 本地优先：流程大厅 / Electron 读 E:\my_data\bom_workflow.db。
            // 远程经 chat-proxy 同步；chat-proxy 不可用时绝不能阻断本地写入。
            string path = string.IsNullOrWhiteSpace(dbPath) ? ResolveDbPath() : dbPath.Trim();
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
                Console.WriteLine($"[bom_workflow] 远程初始化失败，仅写本地库: {ex.Message}");
                Debug.WriteLine($"[bom_workflow] 远程初始化失败: {ex}");
            }
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS bom_exports (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    assembly_path TEXT NOT NULL,
                    export_type TEXT NOT NULL,
                    excel_path TEXT NOT NULL,
                    assembly_display_name TEXT,
                    exported_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    UNIQUE(assembly_path, export_type)
                );
                CREATE INDEX IF NOT EXISTS idx_be_excel_path ON bom_exports(excel_path);
                CREATE TABLE IF NOT EXISTS bom_export_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    export_id INTEGER NOT NULL,
                    row_index INTEGER NOT NULL,
                    part_name TEXT NOT NULL,
                    quantity INTEGER NOT NULL DEFAULT 1,
                    dimension TEXT,
                    category_group TEXT NOT NULL DEFAULT '',
                    paint_status TEXT,
                    paint_color TEXT,
                    production_status TEXT NOT NULL DEFAULT '未提交',
                    UNIQUE(export_id, row_index),
                    FOREIGN KEY(export_id) REFERENCES bom_exports(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_bei_export_id ON bom_export_items(export_id);
                CREATE INDEX IF NOT EXISTS idx_bei_category ON bom_export_items(category_group);
                CREATE TABLE IF NOT EXISTS bom_export_item_children (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    export_id INTEGER NOT NULL,
                    parent_part_name TEXT NOT NULL,
                    row_index INTEGER NOT NULL DEFAULT 0,
                    part_name TEXT NOT NULL,
                    quantity INTEGER NOT NULL DEFAULT 1,
                    dimension TEXT,
                    category_group TEXT NOT NULL DEFAULT '',
                    paint_status TEXT,
                    paint_color TEXT,
                    FOREIGN KEY(export_id) REFERENCES bom_exports(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_beic_export_parent ON bom_export_item_children(export_id, parent_part_name);
                CREATE TABLE IF NOT EXISTS bom_export_item_status_log (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    export_id INTEGER NOT NULL,
                    part_name TEXT NOT NULL,
                    category_group TEXT NOT NULL,
                    production_status TEXT NOT NULL,
                    changed_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_beisl_export_part ON bom_export_item_status_log(export_id, part_name, category_group);
                CREATE TABLE IF NOT EXISTS bom_part_category_overrides (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name TEXT NOT NULL UNIQUE,
                    part_path TEXT NOT NULL DEFAULT '',
                    category TEXT NOT NULL DEFAULT '',
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE INDEX IF NOT EXISTS idx_bpco_part_name ON bom_part_category_overrides(part_name);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
            EnsureBomExportsUniqueConstraint(connection);
            EnsureProductionStatusColumn(connection);
            EnsureSectionNameColumn(connection);
            EnsureWorkflowCompleteColumn(connection);
        }

        /// <summary>
        /// 旧库 <c>bom_exports</c> 可能无 <c>UNIQUE(assembly_path, export_type)</c>，
        /// 导致 <c>ON CONFLICT(assembly_path, export_type)</c> 报 SQL logic error。
        /// </summary>
        private static void EnsureBomExportsUniqueConstraint(SQLiteConnection connection)
        {
            try
            {
                using (var check = new SQLiteCommand(
                    "SELECT 1 FROM sqlite_master WHERE type='index' AND name='idx_be_assembly_export_uq' LIMIT 1",
                    connection))
                {
                    if (check.ExecuteScalar() != null)
                    {
                        return;
                    }
                }

                // 表级 UNIQUE 已存在时无需再建索引（新建库走 CREATE TABLE 路径）。
                using (var checkTable = new SQLiteCommand(
                    @"SELECT sql FROM sqlite_master WHERE type='table' AND name='bom_exports' LIMIT 1",
                    connection))
                {
                    object? sqlObj = checkTable.ExecuteScalar();
                    string? createSql = sqlObj as string;
                    if (!string.IsNullOrEmpty(createSql)
                        && createSql.IndexOf("UNIQUE(assembly_path, export_type)", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return;
                    }
                }

                // 保留每个 (assembly_path, export_type) 最大 id，删掉重复头及其明细。
                using (var orphanIds = new SQLiteCommand(@"
                    SELECT id FROM bom_exports
                    WHERE id NOT IN (
                        SELECT MAX(id) FROM bom_exports GROUP BY assembly_path, export_type
                    )", connection))
                using (var reader = orphanIds.ExecuteReader())
                {
                    var ids = new List<long>();
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(0))
                        {
                            ids.Add(reader.GetInt64(0));
                        }
                    }

                    reader.Close();
                    foreach (long id in ids)
                    {
                        using var delChildren = new SQLiteCommand(
                            "DELETE FROM bom_export_item_children WHERE export_id = @id", connection);
                        delChildren.Parameters.AddWithValue("@id", id);
                        delChildren.ExecuteNonQuery();

                        using var delItems = new SQLiteCommand(
                            "DELETE FROM bom_export_items WHERE export_id = @id", connection);
                        delItems.Parameters.AddWithValue("@id", id);
                        delItems.ExecuteNonQuery();

                        using var delLog = new SQLiteCommand(
                            "DELETE FROM bom_export_item_status_log WHERE export_id = @id", connection);
                        delLog.Parameters.AddWithValue("@id", id);
                        delLog.ExecuteNonQuery();

                        using var delHeader = new SQLiteCommand(
                            "DELETE FROM bom_exports WHERE id = @id", connection);
                        delHeader.Parameters.AddWithValue("@id", id);
                        delHeader.ExecuteNonQuery();
                    }

                    if (ids.Count > 0)
                    {
                        Console.WriteLine($"[bom_workflow] 已清理 {ids.Count} 条重复 bom_exports 记录（补 UNIQUE 前）");
                    }
                }

                using var idx = new SQLiteCommand(
                    "CREATE UNIQUE INDEX IF NOT EXISTS idx_be_assembly_export_uq ON bom_exports(assembly_path, export_type)",
                    connection);
                idx.ExecuteNonQuery();
                Console.WriteLine("[bom_workflow] 已补齐 UNIQUE 索引 idx_be_assembly_export_uq(assembly_path, export_type)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[bom_workflow] EnsureBomExportsUniqueConstraint 失败: {ex.Message}");
            }
        }

        private static void EnsureProductionStatusColumn(SQLiteConnection connection)
        {
            if (!ColumnExists(connection, "production_status"))
            {
                using var alter = new SQLiteCommand(
                    "ALTER TABLE bom_export_items ADD COLUMN production_status TEXT NOT NULL DEFAULT '未提交'",
                    connection);
                alter.ExecuteNonQuery();
            }

            if (!ColumnExists(connection, "is_produced"))
            {
                return;
            }

            using var select = new SQLiteCommand(@"
                SELECT id, category_group, is_produced, production_status
                FROM bom_export_items", connection);
            using var reader = select.ExecuteReader();
            var updates = new List<(long Id, string Status)>();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string category = reader.IsDBNull(1) ? "" : reader.GetString(1);
                bool isProduced = !reader.IsDBNull(2) && reader.GetInt32(2) != 0;
                string current = reader.IsDBNull(3) ? "" : reader.GetString(3);
                if (!string.IsNullOrWhiteSpace(current)
                    && !string.Equals(current.Trim(), BomProductionStatus.DefaultStatus, StringComparison.Ordinal))
                {
                    continue;
                }

                updates.Add((id, BomProductionStatus.FromLegacyIsProduced(category, isProduced)));
            }

            foreach ((long id, string status) in updates)
            {
                using var update = new SQLiteCommand(
                    "UPDATE bom_export_items SET production_status = @production_status WHERE id = @id",
                    connection);
                update.Parameters.AddWithValue("@production_status", status);
                update.Parameters.AddWithValue("@id", id);
                update.ExecuteNonQuery();
            }
        }

        private static bool ColumnExists(SQLiteConnection connection, string columnName)
            => ColumnExistsOnTable(connection, "bom_export_items", columnName);

        private static bool ColumnExistsOnTable(SQLiteConnection connection, string tableName, string columnName)
        {
            using var cmd = new SQLiteCommand(
                $"SELECT COUNT(*) FROM pragma_table_info('{tableName}') WHERE name = @name",
                connection);
            cmd.Parameters.AddWithValue("@name", columnName);
            object? value = cmd.ExecuteScalar();
            return value != null && value != DBNull.Value && Convert.ToInt32(value) > 0;
        }

        private static void EnsureSectionNameColumn(SQLiteConnection connection)
        {
            if (ColumnExistsOnTable(connection, "bom_export_items", "section_name"))
            {
                return;
            }

            using var alter = new SQLiteCommand(
                "ALTER TABLE bom_export_items ADD COLUMN section_name TEXT NOT NULL DEFAULT ''",
                connection);
            alter.ExecuteNonQuery();
        }

        private static void EnsureWorkflowCompleteColumn(SQLiteConnection connection)
        {
            if (ColumnExistsOnTable(connection, "bom_exports", "workflow_complete"))
            {
                return;
            }

            using var alter = new SQLiteCommand(
                "ALTER TABLE bom_exports ADD COLUMN workflow_complete INTEGER NOT NULL DEFAULT 0",
                connection);
            alter.ExecuteNonQuery();
        }

        private void EnsureRemoteTable()
        {
            if (_remote == null || _remoteTablesEnsured)
            {
                return;
            }

            lock (_ensureRemoteTablesLock)
            {
                if (_remoteTablesEnsured)
                {
                    return;
                }

                _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS bom_workflow__bom_exports (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    assembly_path TEXT NOT NULL,
                    export_type TEXT NOT NULL,
                    excel_path TEXT NOT NULL,
                    assembly_display_name TEXT,
                    exported_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_be_assembly_path ON bom_workflow__bom_exports(assembly_path(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_be_excel_path ON bom_workflow__bom_exports(excel_path(255));");

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_items (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    export_id INT NOT NULL,
                    row_index INT NOT NULL,
                    part_name TEXT NOT NULL,
                    quantity INT NOT NULL DEFAULT 1,
                    dimension TEXT,
                    category_group TEXT NOT NULL DEFAULT '',
                    paint_status TEXT,
                    paint_color TEXT,
                    production_status TEXT NOT NULL DEFAULT '未提交'
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_bei_export_id ON bom_workflow__bom_export_items(export_id);");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_bei_category ON bom_workflow__bom_export_items(category_group(255));");

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_item_children (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    export_id INT NOT NULL,
                    parent_part_name TEXT NOT NULL,
                    row_index INT NOT NULL DEFAULT 0,
                    part_name TEXT NOT NULL,
                    quantity INT NOT NULL DEFAULT 1,
                    dimension TEXT,
                    category_group TEXT NOT NULL DEFAULT '',
                    paint_status TEXT,
                    paint_color TEXT
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_beic_export_id ON bom_workflow__bom_export_item_children(export_id);");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_beic_parent ON bom_workflow__bom_export_item_children(parent_part_name(255));");

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_item_status_log (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    export_id INT NOT NULL,
                    part_name TEXT NOT NULL,
                    category_group TEXT NOT NULL,
                    production_status TEXT NOT NULL,
                    changed_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_beisl_export_id ON bom_workflow__bom_export_item_status_log(export_id);");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_beisl_part ON bom_workflow__bom_export_item_status_log(part_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_beisl_category ON bom_workflow__bom_export_item_status_log(category_group(255));");

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS bom_workflow__part_category_overrides (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    part_name TEXT NOT NULL UNIQUE,
                    part_path TEXT NOT NULL DEFAULT '',
                    category TEXT NOT NULL DEFAULT '',
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_bpco_part_name ON bom_workflow__part_category_overrides(part_name(255));");

                _remoteTablesEnsured = true;
            }
        }

        public long UpsertExportWithItems(
            string assemblyPath,
            string exportType,
            string excelPath,
            string assemblyDisplayName,
            IReadOnlyList<BomWorkflowItemRecord> items)
        {
            string asm = NormalizePath(assemblyPath);
            string type = (exportType ?? "").Trim();
            string excel = NormalizePath(excelPath);
            if (string.IsNullOrEmpty(excel))
            {
                return 0;
            }

            // 先写本地：装配体 BOM 页 / Electron 读的是本机 bom_workflow.db
            long localId = UpsertExportWithItemsLocal(asm, type, excel, assemblyDisplayName, items);

            if (_useRemote)
            {
                try
                {
                    long remoteId = UpsertExportWithItemsRemote(asm, type, excel, assemblyDisplayName, items);
                    if (remoteId > 0)
                    {
                        Console.WriteLine($"[bom_workflow] 远程已同步 #{remoteId} {type}");
                    }
                    else
                    {
                        Console.WriteLine($"[bom_workflow] 远程同步未返回 id（本地已写入 #{localId}）");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[bom_workflow] 远程同步失败（本地已写入 #{localId}）：{ex.Message}");
                }
            }

            return localId;
        }

        private long UpsertExportWithItemsLocal(
            string asm,
            string type,
            string excel,
            string assemblyDisplayName,
            IReadOnlyList<BomWorkflowItemRecord> items)
        {
            if (string.IsNullOrEmpty(_connectionString))
            {
                return 0;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSectionNameColumn(connection);
            EnsureWorkflowCompleteColumn(connection);
            using var tx = connection.BeginTransaction();

            long exportId = UpsertExportHeader(connection, tx, asm, type, excel, assemblyDisplayName);
            if (exportId <= 0)
            {
                tx.Rollback();
                return 0;
            }

            // 流程大厅：同一订单/项目只保留一张「喷漆单位零件BOM」，新导出覆盖旧库记录
            if (string.Equals(type, PaintUnitPartBomExportType, StringComparison.OrdinalIgnoreCase))
            {
                int removed = ReplaceOtherPartBomsInSameOrderFolder(
                    connection, tx, exportId, type, asm, excel);
                if (removed > 0)
                {
                    Console.WriteLine(
                        $"[bom_workflow] 同项目已删除 {removed} 张旧零件 BOM（保留 #{exportId}）");
                }
            }

            var preserved = LoadProductionStatuses(connection, tx, exportId);
            DeleteItemChildren(connection, tx, exportId);
            DeleteItems(connection, tx, exportId);

            int rowIndex = 0;
            int childRows = 0;
            foreach (BomWorkflowItemRecord item in items ?? Array.Empty<BomWorkflowItemRecord>())
            {
                if (string.IsNullOrWhiteSpace(item.PartName))
                {
                    continue;
                }

                string cat = (item.CategoryGroup ?? "").Trim();
                string key = BuildItemKey(item.PartName, cat);
                string status = preserved.TryGetValue(key, out string prev)
                    ? prev
                    : BomProductionStatus.Coerce(cat, item.ProductionStatus);

                InsertItem(connection, tx, exportId, rowIndex, item, status);
                if (item.Children != null && item.Children.Count > 0)
                {
                    childRows += InsertItemChildren(connection, tx, exportId, item.PartName, item.Children);
                }

                rowIndex++;
            }

            tx.Commit();
            Console.WriteLine(
                childRows > 0
                    ? $"[bom_workflow] 本地已写入 #{exportId} {type} · {items?.Count ?? 0} 行 + {childRows} 子件 → {excel}"
                    : $"[bom_workflow] 本地已写入 #{exportId} {type} · {items?.Count ?? 0} 行 → {excel}");
            return exportId;
        }

        /// <summary>
        /// 按零件/总装名查最近的导出记录。匹配优先级：
        /// 1) <c>assembly_display_name</c> 完全匹配（COLLATE NOCASE）；
        /// 2) <c>assembly_path</c> 等于 <c>&lt;name&gt;.sldprt</c>；
        /// 3) <c>assembly_path</c> 等于 <c>&lt;name&gt;.sldasm</c>。
        /// 返回最近一次（按 <c>exported_at DESC</c>）。
        /// </summary>
        /// <param name="exportType">
        /// 可选：限定导出类型（如「喷漆单位零件BOM」）。零件整机嵌套明细必须传此参数，
        /// 否则会误命中「喷漆」等目录表（<c>*_喷漆.xlsx</c>）。
        /// </param>
        public BomWorkflowExportRecord? FindExportByPartName(string partName, string? exportType = null)
        {
            if (string.IsNullOrWhiteSpace(partName))
            {
                return null;
            }

            string name = partName.Trim();
            string? typeFilter = string.IsNullOrWhiteSpace(exportType) ? null : exportType.Trim();

            if (_useRemote)
            {
                try
                {
                    BomWorkflowExportRecord? remote = FindExportByPartNameRemote(name, typeFilter);
                    if (remote != null)
                    {
                        return remote;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"FindExportByPartNameRemote 失败，回退本地: {ex.Message}");
                }
            }

            if (string.IsNullOrEmpty(_connectionString))
            {
                return null;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                SELECT id, assembly_path, export_type, excel_path, assembly_display_name, exported_at
                FROM bom_exports
                WHERE (assembly_display_name = @name COLLATE NOCASE
                   OR lower(assembly_path) = lower(@path_prt)
                   OR lower(assembly_path) = lower(@path_asm))";
            if (typeFilter != null)
            {
                sql += " AND export_type = @export_type COLLATE NOCASE";
            }

            sql += " ORDER BY exported_at DESC LIMIT 1;";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@name", name);
            cmd.Parameters.AddWithValue("@path_prt", name + ".sldprt");
            cmd.Parameters.AddWithValue("@path_asm", name + ".sldasm");
            if (typeFilter != null)
            {
                cmd.Parameters.AddWithValue("@export_type", typeFilter);
            }

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return new BomWorkflowExportRecord
            {
                Id = reader.GetInt64(0),
                AssemblyPath = reader.IsDBNull(1) ? "" : reader.GetString(1),
                ExportType = reader.IsDBNull(2) ? "" : reader.GetString(2),
                ExcelPath = reader.IsDBNull(3) ? "" : reader.GetString(3),
                AssemblyDisplayName = reader.IsDBNull(4) ? "" : reader.GetString(4),
                ExportedAt = reader.IsDBNull(5) ? "" : reader.GetString(5),
            };
        }

        public List<BomWorkflowItemRecord> QueryItemsByExportId(long exportId)
        {
            if (exportId <= 0)
            {
                return new List<BomWorkflowItemRecord>();
            }

            if (_useRemote)
            {
                return QueryItemsByExportIdRemote(exportId);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            bool hasLegacy = ColumnExists(connection, "is_produced");
            string selectCols = hasLegacy
                ? "id, export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status, is_produced"
                : "id, export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status";
            using var cmd = new SQLiteCommand($@"
                SELECT {selectCols}
                FROM bom_export_items
                WHERE export_id = @export_id", connection);
            cmd.Parameters.AddWithValue("@export_id", exportId);

            var rows = new List<BomWorkflowItemRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadItem(reader, hasLegacy));
            }

            rows.Sort(CompareItemsByCategoryThenName);
            return rows;
        }

        /// <summary>零件名归一（与 asm2bom.NormalizeMaterialPrepPartName 同口径，去 .sldprt/.sldasm 后缀）。</summary>
        public static string NormalizePartCategoryOverrideName(string? partName)
        {
            string name = (partName ?? string.Empty).Trim();
            if (name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    name = Path.GetFileNameWithoutExtension(name) ?? name;
                }
                catch
                {
                    // ignore
                }
            }

            return name.Trim();
        }

        /// <summary>
        /// 写入/清除零件类别人工覆盖。category 为空串时删除覆盖（恢复自动识别）。
        /// 本地库必写；远程 <c>bom_workflow__part_category_overrides</c> 尽力同步，失败不阻断。
        /// </summary>
        public bool SetPartCategoryOverride(string partName, string partPath, string category)
        {
            string name = NormalizePartCategoryOverrideName(partName);
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            string cat = (category ?? "").Trim();
            string path = NormalizePath(partPath);

            using (var connection = new SQLiteConnection(_connectionString))
            {
                connection.Open();
                if (string.IsNullOrEmpty(cat))
                {
                    using var del = new SQLiteCommand(
                        "DELETE FROM bom_part_category_overrides WHERE lower(part_name) = lower(@part_name)",
                        connection);
                    del.Parameters.AddWithValue("@part_name", name);
                    del.ExecuteNonQuery();
                }
                else
                {
                    using var cmd = new SQLiteCommand(@"
                        INSERT INTO bom_part_category_overrides (part_name, part_path, category, updated_at)
                        VALUES (@part_name, @part_path, @category, datetime('now','localtime'))
                        ON CONFLICT(part_name) DO UPDATE SET
                            part_path = excluded.part_path,
                            category = excluded.category,
                            updated_at = excluded.updated_at;",
                        connection);
                    cmd.Parameters.AddWithValue("@part_name", name);
                    cmd.Parameters.AddWithValue("@part_path", path);
                    cmd.Parameters.AddWithValue("@category", cat);
                    cmd.ExecuteNonQuery();
                }
            }

            Console.WriteLine(
                $"[bom_workflow] 类别覆盖已写入：{name} → {(string.IsNullOrEmpty(cat) ? "（清除，恢复自动识别）" : cat)}");
            SyncPartCategoryOverrideRemote(name, path, cat);
            return true;
        }

        /// <summary>读取全部类别覆盖（本地库；自选下料刷新与下料导出过滤用）。</summary>
        public List<BomWorkflowPartCategoryOverrideRecord> ListPartCategoryOverrides()
        {
            var result = new List<BomWorkflowPartCategoryOverrideRecord>();
            if (string.IsNullOrEmpty(_connectionString))
            {
                return result;
            }

            try
            {
                using var connection = new SQLiteConnection(_connectionString);
                connection.Open();
                using var cmd = new SQLiteCommand(
                    "SELECT part_name, part_path, category, updated_at FROM bom_part_category_overrides",
                    connection);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(new BomWorkflowPartCategoryOverrideRecord
                    {
                        PartName = reader.IsDBNull(0) ? "" : reader.GetString(0),
                        PartPath = reader.IsDBNull(1) ? "" : reader.GetString(1),
                        Category = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        UpdatedAt = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[bom_workflow] 读取类别覆盖失败: {ex.Message}");
            }

            return result;
        }

        private const double PartCategoryOverrideCacheTtlSeconds = 3;

        private static readonly object _partCategoryOverrideLock = new object();
        private static Dictionary<string, string>? _overrideByName;
        private static Dictionary<string, string>? _overrideByPath;
        private static DateTime _overrideCacheLoadedUtc = DateTime.MinValue;

        /// <summary>桥接写入覆盖后立即调用，保证同进程采集立刻生效。</summary>
        public static void InvalidatePartCategoryOverrideCache()
        {
            lock (_partCategoryOverrideLock)
            {
                _overrideByName = null;
                _overrideByPath = null;
                _overrideCacheLoadedUtc = DateTime.MinValue;
            }
        }

        /// <summary>
        /// 查询零件类别人工覆盖（按零件完整路径优先、零件名次之，均忽略大小写）。
        /// 供 BOM 采集/下料导出热路径使用；内部缓存 3 秒，避免每行查库。
        /// </summary>
        public static bool TryGetPartCategoryOverride(string partPath, string partName, out string category)
        {
            category = "";
            lock (_partCategoryOverrideLock)
            {
                if (_overrideByName == null
                    || (DateTime.UtcNow - _overrideCacheLoadedUtc).TotalSeconds > PartCategoryOverrideCacheTtlSeconds)
                {
                    _overrideByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _overrideByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (BomWorkflowPartCategoryOverrideRecord rec in new BomWorkflowDatabase().ListPartCategoryOverrides())
                    {
                        string nameKey = NormalizePartCategoryOverrideName(rec.PartName).ToLowerInvariant();
                        string pathKey = NormalizePath(rec.PartPath);
                        if (!string.IsNullOrEmpty(nameKey) && !_overrideByName.ContainsKey(nameKey))
                        {
                            _overrideByName[nameKey] = rec.Category;
                        }

                        if (!string.IsNullOrEmpty(pathKey) && !_overrideByPath.ContainsKey(pathKey))
                        {
                            _overrideByPath[pathKey] = rec.Category;
                        }
                    }

                    _overrideCacheLoadedUtc = DateTime.UtcNow;
                }

                string path = NormalizePath(partPath);
                if (!string.IsNullOrEmpty(path) && _overrideByPath!.TryGetValue(path, out string byPath))
                {
                    category = byPath;
                    return true;
                }

                string name = NormalizePartCategoryOverrideName(partName).ToLowerInvariant();
                if (!string.IsNullOrEmpty(name) && _overrideByName!.TryGetValue(name, out string byName))
                {
                    category = byName;
                    return true;
                }

                return false;
            }
        }

        private void SyncPartCategoryOverrideRemote(string name, string path, string category)
        {
            if (!_useRemote || _remote == null)
            {
                return;
            }

            try
            {
                if (string.IsNullOrEmpty(category))
                {
                    _remote.DeleteWhere(RemotePartCategoryOverridesTable, "part_name", name);
                }
                else
                {
                    _remote.DeleteWhere(RemotePartCategoryOverridesTable, "part_name", name);
                    _remote.InsertBatch(
                        RemotePartCategoryOverridesTable,
                        new List<string> { "part_name", "part_path", "category", "updated_at" },
                        new List<Dictionary<string, object?>>
                        {
                            new Dictionary<string, object?>
                            {
                                ["part_name"] = name,
                                ["part_path"] = path,
                                ["category"] = category,
                                ["updated_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                            },
                        });
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[bom_workflow] 类别覆盖远程同步失败（本地已写入）：{ex.Message}");
            }
        }

        public bool UpdateItemProductionStatus(long itemId, string categoryGroup, string productionStatus)
        {
            if (itemId <= 0)
            {
                return false;
            }

            if (_useRemote)
            {
                return UpdateItemProductionStatusRemote(itemId, categoryGroup, productionStatus);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            BomWorkflowItemRecord? current = TryReadItemById(connection, itemId);
            if (current == null)
            {
                return false;
            }

            string status = BomProductionStatus.Coerce(categoryGroup, productionStatus);
            if (string.Equals(current.ProductionStatus, status, StringComparison.Ordinal))
            {
                return true;
            }

            using (var cmd = new SQLiteCommand(
                "UPDATE bom_export_items SET production_status = @production_status WHERE id = @id",
                connection))
            {
                cmd.Parameters.AddWithValue("@production_status", status);
                cmd.Parameters.AddWithValue("@id", itemId);
                if (cmd.ExecuteNonQuery() <= 0)
                {
                    return false;
                }
            }

            AppendStatusLogIfNeeded(
                connection,
                current.ExportId,
                current.PartName,
                current.CategoryGroup,
                current.ProductionStatus,
                status);
            return true;
        }

        public int MarkCategoryProductionStatus(long exportId, string categoryGroup, string productionStatus)
        {
            if (exportId <= 0)
            {
                return 0;
            }

            string cat = (categoryGroup ?? "").Trim();
            string status = BomProductionStatus.Coerce(cat, productionStatus);

            if (_useRemote)
            {
                return MarkCategoryProductionStatusRemote(exportId, cat, status);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            var beforeItems = QueryItemsByExportId(exportId)
                .Where(x => string.Equals(x.CategoryGroup, cat, StringComparison.Ordinal))
                .ToList();

            using (var cmd = new SQLiteCommand(@"
                UPDATE bom_export_items
                SET production_status = @production_status
                WHERE export_id = @export_id
                  AND category_group = @category_group",
                connection))
            {
                cmd.Parameters.AddWithValue("@production_status", status);
                cmd.Parameters.AddWithValue("@export_id", exportId);
                cmd.Parameters.AddWithValue("@category_group", cat);
                cmd.ExecuteNonQuery();
            }

            int changed = 0;
            foreach (BomWorkflowItemRecord item in beforeItems)
            {
                if (string.Equals(item.ProductionStatus, status, StringComparison.Ordinal))
                {
                    continue;
                }

                AppendStatusLogIfNeeded(
                    connection,
                    exportId,
                    item.PartName,
                    item.CategoryGroup,
                    item.ProductionStatus,
                    status);
                changed++;
            }

            return changed;
        }

        private static void AppendStatusLogIfNeeded(
            SQLiteConnection connection,
            long exportId,
            string partName,
            string categoryGroup,
            string previousStatus,
            string nextStatus)
        {
            string prev = (previousStatus ?? "").Trim();
            string next = (nextStatus ?? "").Trim();
            if (string.IsNullOrEmpty(next) || string.Equals(prev, next, StringComparison.Ordinal))
            {
                return;
            }

            using var cmd = new SQLiteCommand(@"
                INSERT INTO bom_export_item_status_log
                    (export_id, part_name, category_group, production_status, changed_at)
                VALUES
                    (@export_id, @part_name, @category_group, @production_status, datetime('now','localtime'));",
                connection);
            cmd.Parameters.AddWithValue("@export_id", exportId);
            cmd.Parameters.AddWithValue("@part_name", partName ?? "");
            cmd.Parameters.AddWithValue("@category_group", categoryGroup ?? "");
            cmd.Parameters.AddWithValue("@production_status", next);
            cmd.ExecuteNonQuery();
        }

        private static BomWorkflowItemRecord? TryReadItemById(SQLiteConnection connection, long itemId)
        {
            bool hasLegacy = ColumnExists(connection, "is_produced");
            string selectCols = hasLegacy
                ? "id, export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status, is_produced"
                : "id, export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status";
            using var cmd = new SQLiteCommand(
                $"SELECT {selectCols} FROM bom_export_items WHERE id = @id LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@id", itemId);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadItem(reader, hasLegacy) : null;
        }

        public static int CompareItemsByCategoryThenName(BomWorkflowItemRecord a, BomWorkflowItemRecord b)
        {
            int cat = CategoryRank(a.CategoryGroup).CompareTo(CategoryRank(b.CategoryGroup));
            if (cat != 0)
            {
                return cat;
            }

            int status = BomProductionStatus.Rank(a.CategoryGroup, a.ProductionStatus)
                .CompareTo(BomProductionStatus.Rank(b.CategoryGroup, b.ProductionStatus));
            if (status != 0)
            {
                return status;
            }

            return string.Compare(a.PartName, b.PartName, StringComparison.OrdinalIgnoreCase);
        }

        public static string MapBomCategoryToGroup(string category)
        {
            string c = (category ?? "").Trim();
            if (c.Contains("钣金"))
            {
                return "钣金";
            }

            if (c.Contains("管件") || c.Contains("方管"))
            {
                return "方管";
            }

            if (c.Contains("机加"))
            {
                return "机加";
            }

            if (c.Contains("外购"))
            {
                return "外购";
            }

            if (c.Contains("组合") || c.Contains("装配"))
            {
                return "装配体";
            }

            return string.IsNullOrEmpty(c) ? "其他" : c;
        }

        private static int CategoryRank(string categoryGroup)
        {
            string c = (categoryGroup ?? "").Trim();
            for (int i = 0; i < CategorySortOrder.Length; i++)
            {
                if (string.Equals(CategorySortOrder[i], c, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return CategorySortOrder.Length;
        }

        private static string BuildItemKey(string partName, string categoryGroup)
        {
            return $"{(partName ?? "").Trim().ToLowerInvariant()}\0{(categoryGroup ?? "").Trim().ToLowerInvariant()}";
        }

        private static string NormalizePath(string path)
        {
            string p = (path ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return "";
            }

            try
            {
                return Path.GetFullPath(p);
            }
            catch
            {
                return p;
            }
        }

        private static long UpsertExportHeader(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            string assemblyPath,
            string exportType,
            string excelPath,
            string assemblyDisplayName)
        {
            bool hasComplete = ColumnExistsOnTable(connection, "bom_exports", "workflow_complete");
            string sql = hasComplete
                ? @"
                INSERT INTO bom_exports (assembly_path, export_type, excel_path, assembly_display_name, exported_at, workflow_complete)
                VALUES (@assembly_path, @export_type, @excel_path, @assembly_display_name, datetime('now','localtime'), 0)
                ON CONFLICT(assembly_path, export_type) DO UPDATE SET
                    excel_path = excluded.excel_path,
                    assembly_display_name = excluded.assembly_display_name,
                    exported_at = excluded.exported_at,
                    workflow_complete = 0;
                SELECT id FROM bom_exports
                WHERE lower(assembly_path) = lower(@assembly_path)
                  AND lower(export_type) = lower(@export_type)
                LIMIT 1;"
                : @"
                INSERT INTO bom_exports (assembly_path, export_type, excel_path, assembly_display_name, exported_at)
                VALUES (@assembly_path, @export_type, @excel_path, @assembly_display_name, datetime('now','localtime'))
                ON CONFLICT(assembly_path, export_type) DO UPDATE SET
                    excel_path = excluded.excel_path,
                    assembly_display_name = excluded.assembly_display_name,
                    exported_at = excluded.exported_at;
                SELECT id FROM bom_exports
                WHERE lower(assembly_path) = lower(@assembly_path)
                  AND lower(export_type) = lower(@export_type)
                LIMIT 1;";
            using var cmd = new SQLiteCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue("@assembly_path", assemblyPath);
            cmd.Parameters.AddWithValue("@export_type", exportType);
            cmd.Parameters.AddWithValue("@excel_path", excelPath);
            cmd.Parameters.AddWithValue("@assembly_display_name", assemblyDisplayName ?? "");
            object? rowId = cmd.ExecuteScalar();
            return rowId == null || rowId == DBNull.Value ? 0 : Convert.ToInt64(rowId);
        }

        /// <summary>
        /// 从装配体/Excel 绝对路径解析业务项目文件夹（锚点「订单|散件|打包机」的下一级）。
        /// </summary>
        private static string? ResolveOrderFolderFromPath(string fullPath)
        {
            string raw = (fullPath ?? "").Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            bool scoped = false;
            foreach (string marker in OrderScopePathMarkers)
            {
                if (raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    scoped = true;
                    break;
                }
            }

            if (!scoped)
            {
                return null;
            }

            char sep = raw.IndexOf('\\') >= 0 ? '\\' : '/';
            string trimmed = raw.TrimEnd('\\', '/');
            string[] parts = trimmed.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string seg = parts[i];
                bool isAnchor = false;
                foreach (string marker in OrderScopePathMarkers)
                {
                    if (string.Equals(seg, marker, StringComparison.OrdinalIgnoreCase)
                        || seg.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isAnchor = true;
                        break;
                    }
                }

                if (!isAnchor)
                {
                    continue;
                }

                if (i + 1 < parts.Length)
                {
                    return string.Join(sep.ToString(), parts.Take(i + 2));
                }

                return string.Join(sep.ToString(), parts.Take(i + 1));
            }

            return null;
        }

        private static bool OrderFoldersEqual(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return false;
            }

            return string.Equals(
                a.Trim().TrimEnd('\\', '/'),
                b.Trim().TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 删除同订单/项目下、同导出类型的其它 bom_exports（含明细/子件/状态日志），使新 BOM 完全覆盖旧库内容。
        /// </summary>
        private static int ReplaceOtherPartBomsInSameOrderFolder(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            long keepExportId,
            string exportType,
            string assemblyPath,
            string excelPath)
        {
            string? orderFolder =
                ResolveOrderFolderFromPath(excelPath) ?? ResolveOrderFolderFromPath(assemblyPath);
            if (string.IsNullOrEmpty(orderFolder))
            {
                return 0;
            }

            var victims = new List<long>();
            using (var cmd = new SQLiteCommand(
                @"SELECT id, assembly_path, excel_path FROM bom_exports
                  WHERE lower(export_type) = lower(@export_type)
                    AND id != @keep_id",
                connection,
                tx))
            {
                cmd.Parameters.AddWithValue("@export_type", exportType);
                cmd.Parameters.AddWithValue("@keep_id", keepExportId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long id = reader.GetInt64(0);
                    string otherAsm = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    string otherExcel = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    string? otherFolder =
                        ResolveOrderFolderFromPath(otherExcel) ?? ResolveOrderFolderFromPath(otherAsm);
                    if (OrderFoldersEqual(orderFolder, otherFolder))
                    {
                        victims.Add(id);
                    }
                }
            }

            foreach (long id in victims)
            {
                DeleteExportCascade(connection, tx, id);
            }

            return victims.Count;
        }

        private static void DeleteExportCascade(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            long exportId)
        {
            if (exportId <= 0)
            {
                return;
            }

            using (var cmd = new SQLiteCommand(
                "DELETE FROM bom_export_item_status_log WHERE export_id = @export_id",
                connection,
                tx))
            {
                cmd.Parameters.AddWithValue("@export_id", exportId);
                cmd.ExecuteNonQuery();
            }

            DeleteItemChildren(connection, tx, exportId);
            DeleteItems(connection, tx, exportId);

            using (var cmd = new SQLiteCommand(
                "DELETE FROM bom_exports WHERE id = @export_id",
                connection,
                tx))
            {
                cmd.Parameters.AddWithValue("@export_id", exportId);
                cmd.ExecuteNonQuery();
            }
        }

        private static Dictionary<string, string> LoadProductionStatuses(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            long exportId)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            bool hasLegacy = ColumnExists(connection, "is_produced");
            string selectCols = hasLegacy
                ? "part_name, category_group, production_status, is_produced"
                : "part_name, category_group, production_status";
            using var cmd = new SQLiteCommand($@"
                SELECT {selectCols}
                FROM bom_export_items
                WHERE export_id = @export_id", connection, tx);
            cmd.Parameters.AddWithValue("@export_id", exportId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string part = reader.IsDBNull(0) ? "" : reader.GetString(0);
                string cat = reader.IsDBNull(1) ? "" : reader.GetString(1);
                string current = reader.IsDBNull(2) ? "" : reader.GetString(2);
                if (!string.IsNullOrWhiteSpace(current))
                {
                    map[BuildItemKey(part, cat)] = BomProductionStatus.Coerce(cat, current);
                    continue;
                }

                if (hasLegacy && !reader.IsDBNull(3))
                {
                    bool isProduced = reader.GetInt32(3) != 0;
                    map[BuildItemKey(part, cat)] = BomProductionStatus.FromLegacyIsProduced(cat, isProduced);
                }
            }

            return map;
        }

        private static void DeleteItemChildren(SQLiteConnection connection, SQLiteTransaction tx, long exportId)
        {
            using var cmd = new SQLiteCommand(
                "DELETE FROM bom_export_item_children WHERE export_id = @export_id",
                connection,
                tx);
            cmd.Parameters.AddWithValue("@export_id", exportId);
            cmd.ExecuteNonQuery();
        }

        private static void DeleteItems(SQLiteConnection connection, SQLiteTransaction tx, long exportId)
        {
            using var cmd = new SQLiteCommand(
                "DELETE FROM bom_export_items WHERE export_id = @export_id",
                connection,
                tx);
            cmd.Parameters.AddWithValue("@export_id", exportId);
            cmd.ExecuteNonQuery();
        }

        private static void InsertItem(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            long exportId,
            int rowIndex,
            BomWorkflowItemRecord item,
            string productionStatus)
        {
            using var cmd = new SQLiteCommand(
                ColumnExistsOnTable(connection, "bom_export_items", "section_name")
                    ? @"
                INSERT INTO bom_export_items
                    (export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status, section_name)
                VALUES
                    (@export_id, @row_index, @part_name, @quantity, @dimension, @category_group, @paint_status, @paint_color, @production_status, @section_name);"
                    : @"
                INSERT INTO bom_export_items
                    (export_id, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color, production_status)
                VALUES
                    (@export_id, @row_index, @part_name, @quantity, @dimension, @category_group, @paint_status, @paint_color, @production_status);",
                connection,
                tx);
            cmd.Parameters.AddWithValue("@export_id", exportId);
            cmd.Parameters.AddWithValue("@row_index", rowIndex);
            cmd.Parameters.AddWithValue("@part_name", item.PartName ?? "");
            int qty = item.Quantity < 1 ? 1 : item.Quantity;
            cmd.Parameters.AddWithValue("@quantity", qty);
            cmd.Parameters.AddWithValue("@dimension", item.Dimension ?? "");
            cmd.Parameters.AddWithValue("@category_group", item.CategoryGroup ?? "");
            cmd.Parameters.AddWithValue("@paint_status", item.PaintStatus ?? "");
            cmd.Parameters.AddWithValue("@paint_color", item.PaintColor ?? "");
            cmd.Parameters.AddWithValue("@production_status", productionStatus);
            if (ColumnExistsOnTable(connection, "bom_export_items", "section_name"))
            {
                cmd.Parameters.AddWithValue("@section_name", item.SectionName ?? "");
            }
            cmd.ExecuteNonQuery();
        }

        private static int InsertItemChildren(
            SQLiteConnection connection,
            SQLiteTransaction tx,
            long exportId,
            string parentPartName,
            IReadOnlyList<BomWorkflowItemChildRecord> children)
        {
            int inserted = 0;
            int rowIndex = 0;
            foreach (BomWorkflowItemChildRecord child in children)
            {
                if (string.IsNullOrWhiteSpace(child.PartName))
                {
                    continue;
                }

                using var cmd = new SQLiteCommand(@"
                    INSERT INTO bom_export_item_children
                        (export_id, parent_part_name, row_index, part_name, quantity, dimension, category_group, paint_status, paint_color)
                    VALUES
                        (@export_id, @parent_part_name, @row_index, @part_name, @quantity, @dimension, @category_group, @paint_status, @paint_color);",
                    connection,
                    tx);
                cmd.Parameters.AddWithValue("@export_id", exportId);
                cmd.Parameters.AddWithValue("@parent_part_name", parentPartName ?? "");
                cmd.Parameters.AddWithValue("@row_index", rowIndex);
                cmd.Parameters.AddWithValue("@part_name", child.PartName ?? "");
                int qty = child.Quantity < 1 ? 1 : child.Quantity;
                cmd.Parameters.AddWithValue("@quantity", qty);
                cmd.Parameters.AddWithValue("@dimension", child.Dimension ?? "");
                cmd.Parameters.AddWithValue("@category_group", child.CategoryGroup ?? "");
                cmd.Parameters.AddWithValue("@paint_status", child.PaintStatus ?? "");
                cmd.Parameters.AddWithValue("@paint_color", child.PaintColor ?? "");
                cmd.ExecuteNonQuery();
                rowIndex++;
                inserted++;
            }

            return inserted;
        }

        private long UpsertExportWithItemsRemote(
            string asm,
            string type,
            string excel,
            string assemblyDisplayName,
            IReadOnlyList<BomWorkflowItemRecord> items)
        {
            if (_remote == null)
            {
                return 0;
            }

            var sw = Stopwatch.StartNew();
            long exportId = EnsureExportHeaderRemote(asm, type, excel, assemblyDisplayName);
            if (exportId <= 0)
            {
                return 0;
            }

            Dictionary<string, string> preserved = LoadProductionStatusesRemote(exportId);

            _remote.DeleteWhere(RemoteItemsTable, "export_id", exportId.ToString(), 100000);
            _remote.DeleteWhere(RemoteChildrenTable, "export_id", exportId.ToString(), 100000);

            var itemColumns = new List<string>
            {
                "export_id", "row_index", "part_name", "quantity", "dimension",
                "category_group", "paint_status", "paint_color", "production_status"
            };
            var childColumns = new List<string>
            {
                "export_id", "parent_part_name", "row_index", "part_name", "quantity",
                "dimension", "category_group", "paint_status", "paint_color"
            };

            var itemRows = new List<Dictionary<string, object?>>();
            var childRows = new List<Dictionary<string, object?>>();
            int rowIndex = 0;
            int childRowsCount = 0;

            foreach (BomWorkflowItemRecord item in items ?? Array.Empty<BomWorkflowItemRecord>())
            {
                if (string.IsNullOrWhiteSpace(item.PartName))
                {
                    continue;
                }

                string cat = (item.CategoryGroup ?? "").Trim();
                string key = BuildItemKey(item.PartName, cat);
                string status = preserved.TryGetValue(key, out string prev)
                    ? prev
                    : BomProductionStatus.Coerce(cat, item.ProductionStatus);

                itemRows.Add(new Dictionary<string, object?>
                {
                    ["export_id"] = exportId,
                    ["row_index"] = rowIndex,
                    ["part_name"] = item.PartName ?? "",
                    ["quantity"] = item.Quantity < 1 ? 1 : item.Quantity,
                    ["dimension"] = item.Dimension ?? "",
                    ["category_group"] = cat,
                    ["paint_status"] = item.PaintStatus ?? "",
                    ["paint_color"] = item.PaintColor ?? "",
                    ["production_status"] = status
                });

                if (item.Children != null && item.Children.Count > 0)
                {
                    int childRow = 0;
                    foreach (BomWorkflowItemChildRecord child in item.Children)
                    {
                        if (string.IsNullOrWhiteSpace(child.PartName))
                        {
                            continue;
                        }

                        childRows.Add(new Dictionary<string, object?>
                        {
                            ["export_id"] = exportId,
                            ["parent_part_name"] = item.PartName ?? "",
                            ["row_index"] = childRow,
                            ["part_name"] = child.PartName ?? "",
                            ["quantity"] = child.Quantity < 1 ? 1 : child.Quantity,
                            ["dimension"] = child.Dimension ?? "",
                            ["category_group"] = child.CategoryGroup ?? "",
                            ["paint_status"] = child.PaintStatus ?? "",
                            ["paint_color"] = child.PaintColor ?? ""
                        });
                        childRow++;
                        childRowsCount++;
                    }
                }

                rowIndex++;
            }

            if (itemRows.Count > 0)
            {
                _remote.InsertBatch(RemoteItemsTable, itemColumns, itemRows);
            }

            if (childRows.Count > 0)
            {
                _remote.InsertBatch(RemoteChildrenTable, childColumns, childRows);
            }

            Console.WriteLine(
                childRowsCount > 0
                    ? $"[bom_workflow] 已写入 #{exportId} {type} · {items?.Count ?? 0} 行 + {childRowsCount} 子件 → {excel} ({sw.ElapsedMilliseconds}ms)"
                    : $"[bom_workflow] 已写入 #{exportId} {type} · {items?.Count ?? 0} 行 → {excel} ({sw.ElapsedMilliseconds}ms)");
            return exportId;
        }

        private long EnsureExportHeaderRemote(string assemblyPath, string exportType, string excelPath, string assemblyDisplayName)
        {
            if (_remote == null)
            {
                return 0;
            }

            JArray? existing = _remote.SelectWhere(RemoteExportsTable, "assembly_path", assemblyPath, 100);
            long exportId = 0;
            if (existing != null)
            {
                foreach (JToken t in existing)
                {
                    if (string.Equals(t["export_type"]?.Value<string>(), exportType, StringComparison.OrdinalIgnoreCase))
                    {
                        exportId = t["id"]?.Value<long>() ?? 0;
                        break;
                    }
                }
            }

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var set = new Dictionary<string, object?>
            {
                ["assembly_path"] = assemblyPath,
                ["export_type"] = exportType,
                ["excel_path"] = excelPath,
                ["assembly_display_name"] = assemblyDisplayName ?? "",
                ["exported_at"] = now
            };

            if (exportId > 0)
            {
                _remote.UpdateWhere(RemoteExportsTable, set, "id", exportId.ToString());
                return exportId;
            }

            var columns = new List<string>(set.Keys);
            int inserted = _remote.InsertBatch(RemoteExportsTable, columns, new List<Dictionary<string, object?>> { set });
            if (inserted <= 0)
            {
                return 0;
            }

            JArray? rows = _remote.SelectWhere(RemoteExportsTable, "assembly_path", assemblyPath, 100);
            if (rows != null)
            {
                foreach (JToken t in rows)
                {
                    if (string.Equals(t["export_type"]?.Value<string>(), exportType, StringComparison.OrdinalIgnoreCase))
                    {
                        long id = t["id"]?.Value<long>() ?? 0;
                        if (id > 0)
                        {
                            exportId = Math.Max(exportId, id);
                        }
                    }
                }
            }

            return exportId;
        }

        private Dictionary<string, string> LoadProductionStatusesRemote(long exportId)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (_remote == null)
            {
                return map;
            }

            JArray? rows = _remote.SelectWhere(RemoteItemsTable, "export_id", exportId.ToString(), 5000);
            if (rows == null)
            {
                return map;
            }

            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string part = o["part_name"]?.Value<string>() ?? "";
                string cat = o["category_group"]?.Value<string>() ?? "";
                string current = o["production_status"]?.Value<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(current))
                {
                    map[BuildItemKey(part, cat)] = BomProductionStatus.Coerce(cat, current);
                }
            }

            return map;
        }

        private void AppendStatusLogIfNeededRemote(long exportId, string partName, string categoryGroup, string previousStatus, string nextStatus)
        {
            string prev = (previousStatus ?? "").Trim();
            string next = (nextStatus ?? "").Trim();
            if (string.IsNullOrEmpty(next) || string.Equals(prev, next, StringComparison.Ordinal))
            {
                return;
            }

            if (_remote == null)
            {
                return;
            }

            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var columns = new List<string> { "export_id", "part_name", "category_group", "production_status", "changed_at" };
            var row = new Dictionary<string, object?>
            {
                ["export_id"] = exportId,
                ["part_name"] = partName ?? "",
                ["category_group"] = categoryGroup ?? "",
                ["production_status"] = next,
                ["changed_at"] = now
            };
            _remote.InsertBatch(RemoteStatusLogTable, columns, new List<Dictionary<string, object?>> { row });
        }

        private static BomWorkflowItemRecord ReadRemoteItem(JObject o)
        {
            string categoryGroup = o["category_group"]?.Value<string>() ?? "";
            string productionStatus = o["production_status"]?.Value<string>() ?? "";
            return new BomWorkflowItemRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                ExportId = o["export_id"]?.Value<long>() ?? 0,
                RowIndex = o["row_index"]?.Value<int>() ?? 0,
                PartName = o["part_name"]?.Value<string>() ?? "",
                Quantity = o["quantity"]?.Value<int>() ?? 1,
                Dimension = o["dimension"]?.Value<string>() ?? "",
                CategoryGroup = categoryGroup,
                PaintStatus = o["paint_status"]?.Value<string>() ?? "",
                PaintColor = o["paint_color"]?.Value<string>() ?? "",
                ProductionStatus = BomProductionStatus.Coerce(categoryGroup, productionStatus),
            };
        }

        private static BomWorkflowExportRecord ReadRemoteExport(JObject o)
        {
            return new BomWorkflowExportRecord
            {
                Id = o["id"]?.Value<long>() ?? 0,
                AssemblyPath = o["assembly_path"]?.Value<string>() ?? "",
                ExportType = o["export_type"]?.Value<string>() ?? "",
                ExcelPath = o["excel_path"]?.Value<string>() ?? "",
                AssemblyDisplayName = o["assembly_display_name"]?.Value<string>() ?? "",
                ExportedAt = o["exported_at"]?.Value<string>() ?? ""
            };
        }

        private BomWorkflowExportRecord? FindExportByPartNameRemote(string name, string? exportType = null)
        {
            if (_remote == null)
            {
                return null;
            }

            string prt = (name + ".sldprt").ToLowerInvariant();
            string asm = (name + ".sldasm").ToLowerInvariant();
            string? typeFilter = string.IsNullOrWhiteSpace(exportType) ? null : exportType.Trim();
            JArray? rows = _remote.SelectAll(RemoteExportsTable);
            if (rows == null)
            {
                return null;
            }

            var matched = new List<BomWorkflowExportRecord>();
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? displayName = o["assembly_display_name"]?.Value<string>();
                string? path = o["assembly_path"]?.Value<string>();
                if (!(string.Equals(displayName, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals((path ?? "").ToLowerInvariant(), prt, StringComparison.Ordinal)
                    || string.Equals((path ?? "").ToLowerInvariant(), asm, StringComparison.Ordinal)))
                {
                    continue;
                }

                BomWorkflowExportRecord rec = ReadRemoteExport(o);
                if (typeFilter != null
                    && !string.Equals(rec.ExportType, typeFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                matched.Add(rec);
            }

            return matched
                .OrderByDescending(r => r.ExportedAt)
                .FirstOrDefault();
        }

        private List<BomWorkflowItemRecord> QueryItemsByExportIdRemote(long exportId)
        {
            if (_remote == null)
            {
                return new List<BomWorkflowItemRecord>();
            }

            JArray? rows = _remote.SelectWhere(RemoteItemsTable, "export_id", exportId.ToString(), 5000);
            if (rows == null)
            {
                return new List<BomWorkflowItemRecord>();
            }

            var items = new List<BomWorkflowItemRecord>();
            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    items.Add(ReadRemoteItem(o));
                }
            }

            items.Sort(CompareItemsByCategoryThenName);
            return items;
        }

        private bool TryReadItemByIdRemote(long itemId, out BomWorkflowItemRecord? item)
        {
            item = null;
            if (_remote == null)
            {
                return false;
            }

            JArray? rows = _remote.SelectWhere(RemoteItemsTable, "id", itemId.ToString(), 1);
            if (rows == null || rows.Count == 0 || rows[0] is not JObject o)
            {
                return false;
            }

            item = ReadRemoteItem(o);
            return true;
        }

        private bool UpdateItemProductionStatusRemote(long itemId, string categoryGroup, string productionStatus)
        {
            string cat = (categoryGroup ?? "").Trim();
            string status = BomProductionStatus.Coerce(cat, productionStatus);

            if (!TryReadItemByIdRemote(itemId, out BomWorkflowItemRecord? current) || current == null)
            {
                return false;
            }

            if (string.Equals(current.ProductionStatus, status, StringComparison.Ordinal))
            {
                return true;
            }

            if (_remote == null)
            {
                return false;
            }

            _remote.UpdateWhere(RemoteItemsTable, new Dictionary<string, object?> { ["production_status"] = status }, "id", itemId.ToString());
            AppendStatusLogIfNeededRemote(current.ExportId, current.PartName, current.CategoryGroup, current.ProductionStatus, status);
            return true;
        }

        private int MarkCategoryProductionStatusRemote(long exportId, string cat, string status)
        {
            if (_remote == null)
            {
                return 0;
            }

            JArray? rows = _remote.SelectWhere(RemoteItemsTable, "export_id", exportId.ToString(), 5000);
            if (rows == null)
            {
                return 0;
            }

            var items = new List<(long Id, string PartName, string Category, string OldStatus)>();
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string categoryGroup = o["category_group"]?.Value<string>() ?? "";
                if (string.Equals(categoryGroup, cat, StringComparison.Ordinal))
                {
                    items.Add((o["id"]?.Value<long>() ?? 0, o["part_name"]?.Value<string>() ?? "", categoryGroup, o["production_status"]?.Value<string>() ?? ""));
                }
            }

            int changed = 0;
            foreach (var item in items)
            {
                if (item.Id <= 0 || string.Equals(item.OldStatus, status, StringComparison.Ordinal))
                {
                    continue;
                }

                _remote.UpdateWhere(RemoteItemsTable, new Dictionary<string, object?> { ["production_status"] = status }, "id", item.Id.ToString());
                AppendStatusLogIfNeededRemote(exportId, item.PartName, item.Category, item.OldStatus, status);
                changed++;
            }

            return changed;
        }

        private static BomWorkflowItemRecord ReadItem(SQLiteDataReader reader, bool hasLegacy)
        {
            string categoryGroup = reader.IsDBNull(6) ? "" : reader.GetString(6);
            string productionStatus = reader.IsDBNull(9) ? "" : reader.GetString(9);
            if (string.IsNullOrWhiteSpace(productionStatus) && hasLegacy && !reader.IsDBNull(10))
            {
                bool isProduced = reader.GetInt32(10) != 0;
                productionStatus = BomProductionStatus.FromLegacyIsProduced(categoryGroup, isProduced);
            }

            return new BomWorkflowItemRecord
            {
                Id = reader.GetInt64(0),
                ExportId = reader.GetInt64(1),
                RowIndex = reader.GetInt32(2),
                PartName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                Quantity = reader.IsDBNull(4) ? 1 : reader.GetInt32(4),
                Dimension = reader.IsDBNull(5) ? "" : reader.GetString(5),
                CategoryGroup = categoryGroup,
                PaintStatus = reader.IsDBNull(7) ? "" : reader.GetString(7),
                PaintColor = reader.IsDBNull(8) ? "" : reader.GetString(8),
                ProductionStatus = BomProductionStatus.Coerce(categoryGroup, productionStatus),
            };
        }
    }
}
