using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        /// <summary>零件 .sldprt 完整路径（缩略图与去重键）。</summary>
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
    }

    /// <summary>
    /// 出图时记录的零件规格尺寸、展开尺寸、表面积（与 BOM 列逻辑同源）。
    /// 默认库：<c>E:\my_data\part_drawing_dimensions.db</c>。
    /// </summary>
    public class PartDrawingDimensionDatabase
    {
        public static readonly string DefaultDbPath = @"E:\my_data\part_drawing_dimensions.db";
        public const int AutoBackupRetentionCount = 14;
        private static readonly TimeSpan AutoBackupIntervalBeforeWrite = TimeSpan.FromHours(1);
        private static readonly TimeSpan AutoBackupIntervalOnOpen = TimeSpan.FromHours(24);
        private static readonly object AutoBackupLock = new object();

        private readonly string _connectionString;
        private readonly string _dbPath;

        public PartDrawingDimensionDatabase(string? dbPath = null)
        {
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
        private static void EnsureSchema(SQLiteConnection connection)
        {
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

        /// <summary>按 <see cref="PartDrawingDimensionRecord.FilePath"/> 去重：已存在则覆盖，否则插入。</summary>
        public long Upsert(PartDrawingDimensionRecord record)
        {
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
                thumbnail_png = excluded.thumbnail_png,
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
            cmd.Parameters.AddWithValue("@source", record.Source ?? "");
            cmd.Parameters.AddWithValue("@created_at", string.IsNullOrWhiteSpace(record.CreatedAt)
                ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                : record.CreatedAt);
            object? rowId = cmd.ExecuteScalar();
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
            };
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

            TryAutoBackupBeforeWrite();
            int safeQty = quantity < 1 ? 1 : quantity;
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "UPDATE part_drawing_dimensions SET quantity = @quantity WHERE id = @id",
                connection);
            cmd.Parameters.AddWithValue("@quantity", safeQty);
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>更新单条记录「是否已切割」（供 TS 页面人工勾选）。</summary>
        public bool UpdateIsCut(long id, bool isCut)
        {
            if (id <= 0)
            {
                return false;
            }

            TryAutoBackupBeforeWrite();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand(
                "UPDATE part_drawing_dimensions SET is_cut = @is_cut WHERE id = @id",
                connection);
            cmd.Parameters.AddWithValue("@is_cut", isCut ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>按零件 .sldprt 路径取最近一条非空缩略图（new_drw 等复用，避免重复 SaveBMP）。</summary>
        public byte[]? TryGetLatestThumbnailByFilePath(string filePath)
        {
            string normalized = (filePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return null;
            }

            try
            {
                normalized = Path.GetFullPath(normalized);
            }
            catch
            {
                // 保留原路径
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasPartPathCol = ColumnExists(connection, "part_path");

            string whereClause = hasPartPathCol
                ? "(part_path = @file_path OR file_path = @file_path)"
                : "file_path = @file_path";

            using var cmd = new SQLiteCommand($@"
                SELECT thumbnail_png
                FROM part_drawing_dimensions
                WHERE {whereClause}
                  AND thumbnail_png IS NOT NULL
                ORDER BY created_at DESC, id DESC
                LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@file_path", normalized);
            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = (byte[])value;
            return bytes.Length > 0 ? bytes : null;
        }

        /// <summary>按零件名取最近一条非空缩略图（路径未命中时的回退）。</summary>
        public byte[]? TryGetLatestThumbnailByPartName(string partName)
        {
            string normalized = (partName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return null;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            using var cmd = new SQLiteCommand(@"
                SELECT thumbnail_png
                FROM part_drawing_dimensions
                WHERE part_name = @part_name
                  AND thumbnail_png IS NOT NULL
                ORDER BY created_at DESC, id DESC
                LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@part_name", normalized);
            object? value = cmd.ExecuteScalar();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            byte[] bytes = (byte[])value;
            return bytes.Length > 0 ? bytes : null;
        }

        /// <summary>按记录 id 读取缩略图 PNG BLOB。</summary>
        public byte[]? TryGetThumbnailPngById(long id)
        {
            if (id <= 0)
            {
                return null;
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

        /// <summary>导出 Excel 用：含缩略图 BLOB。</summary>
        public List<PartDrawingDimensionRecord> QueryRecentWithThumbnails(int limit = 500, string? search = null)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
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
            string? assemblyPath = null)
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

                byte[]? thumbnailPng = Db.TryGetLatestThumbnailByFilePath(filePath);
                string thumbnailSource = thumbnailPng != null ? "沿用已有" : "无";
                bool allowRegenerateThumbnail =
                    string.Equals(source, "new_drw", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(source, "new_drw_cnc", StringComparison.OrdinalIgnoreCase);
                if (thumbnailPng == null
                    && allowRegenerateThumbnail
                    && swApp != null
                    && asm2bom.TryExportPartThumbnailPngBytes(swApp, filePath, out byte[]? pngBytes)
                    && pngBytes != null
                    && pngBytes.Length > 0)
                {
                    thumbnailPng = pngBytes;
                    thumbnailSource = "新生成";
                }

                double? thicknessMm = resolution.SheetMetalThicknessMm > 0
                    ? resolution.SheetMetalThicknessMm
                    : null;

                drawing_process_flow.PartPaintInfo paintInfo = drawing_process_flow.ResolvePaintInfo(
                    swApp,
                    partDoc,
                    resolvedAssemblyPath);

                var row = new PartDrawingDimensionRecord
                {
                    PartName = partName,
                    FilePath = recordedFilePath,
                    PartPath = filePath,
                    DrwPath = normalizedDrwPath,
                    Category = resolution.Category ?? "",
                    SpecDimension = resolution.DimensionDisplay ?? "",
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
            string? assemblyPath = null)
        {
            var resolution = asm2bom.ComputeBomStylePartCategory(
                partDoc,
                null,
                allowMaterialPropertyWrite,
                Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? ""));
            Record(swApp, partDoc, resolution, drwPath, source, assemblyPath);
            return resolution;
        }
    }
}
