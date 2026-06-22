using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class PartDrawingDimensionRecord
    {
        public long Id { get; set; }
        public string PartName { get; set; } = "";
        public string FilePath { get; set; } = "";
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
        public string Source { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        /// <summary>BOM/零件自定义属性「数量」；缺省为 1。</summary>
        public int Quantity { get; set; } = 1;
        /// <summary>调用 newdrw 时所在的装配体完整路径（右键从装配体出图时有值）。</summary>
        public string? AssemblyPath { get; set; }
    }

    /// <summary>
    /// 出图时记录的零件规格尺寸、展开尺寸、表面积（与 BOM 列逻辑同源）。
    /// 默认库：<c>E:\my_data\part_drawing_dimensions.db</c>。
    /// </summary>
    public class PartDrawingDimensionDatabase
    {
        public static readonly string DefaultDbPath = @"E:\my_data\part_drawing_dimensions.db";

        private readonly string _connectionString;

        public PartDrawingDimensionDatabase(string? dbPath = null)
        {
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;";
            InitializeDatabase();
            UpgradeDatabase();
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
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsureSchema(connection);
            bool hasAssemblyPath = ColumnExists(connection, "assembly_path");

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
            if (hasAssemblyPath)
            {
                insertCols = "part_name, file_path, drw_path, category, spec_dimension, unfolded_dimension, surface_area, thickness_mm, is_stainless, material_display, thumbnail_png, quantity, assembly_path, source, created_at";
                insertVals = "@part_name, @file_path, @drw_path, @category, @spec_dimension, @unfolded_dimension, @surface_area, @thickness_mm, @is_stainless, @material_display, @thumbnail_png, @quantity, @assembly_path, @source, @created_at";
                updateSet += @",
                assembly_path = excluded.assembly_path";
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
            bool hasMaterialDisplayCol)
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

            return new PartDrawingDimensionRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                PartName = Str(reader, "part_name"),
                FilePath = Str(reader, "file_path"),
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
            };
        }

        private static string BuildRecentSearchClause(bool hasAssemblyPath, bool hasMaterialDisplayCol = true)
        {
            string clause = @"
                WHERE part_name LIKE @q COLLATE NOCASE
                   OR file_path LIKE @q COLLATE NOCASE
                   OR category LIKE @q COLLATE NOCASE
                   OR spec_dimension LIKE @q COLLATE NOCASE
                   OR unfolded_dimension LIKE @q COLLATE NOCASE
                   OR source LIKE @q COLLATE NOCASE";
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

            string selectCols = @"
                id, part_name, file_path, drw_path, category, spec_dimension,
                unfolded_dimension, surface_area, source, created_at, quantity";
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

            string sql = $@"
                SELECT {selectCols}
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += BuildRecentSearchClause(hasAssemblyPath, hasMaterialDisplayCol);
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            sql += " ORDER BY created_at DESC, id DESC LIMIT @limit";
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@limit", safeLimit);

            var rows = new List<PartDrawingDimensionRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(ReadRecentRow(reader, hasAssemblyPath, hasThicknessCols, hasMaterialDisplayCol));
            }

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
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "UPDATE part_drawing_dimensions SET quantity = @quantity WHERE id = @id",
                connection);
            cmd.Parameters.AddWithValue("@quantity", safeQty);
            cmd.Parameters.AddWithValue("@id", id);
            return cmd.ExecuteNonQuery() > 0;
        }

        /// <summary>按零件路径取最近一条非空缩略图（new_drw 等复用，避免重复 SaveBMP）。</summary>
        public byte[]? TryGetLatestThumbnailByFilePath(string filePath)
        {
            string normalized = (filePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return null;
            }

            normalized = Path.GetFullPath(normalized);
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(@"
                SELECT thumbnail_png
                FROM part_drawing_dimensions
                WHERE file_path = @file_path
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

            string selectCols = @"
                id, part_name, file_path, drw_path, category, spec_dimension,
                unfolded_dimension, surface_area, source, created_at, thumbnail_png, quantity";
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

            string sql = $@"
                SELECT {selectCols}
                FROM part_drawing_dimensions";
            using var cmd = new SQLiteCommand(connection);
            string q = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(q))
            {
                sql += BuildRecentSearchClause(hasAssemblyPath, hasMaterialDisplayCol);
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

                var row = ReadRecentRow(reader, hasAssemblyPath, hasThicknessCols, hasMaterialDisplayCol);
                row.ThumbnailPng = thumb;
                rows.Add(row);
            }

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

                byte[]? thumbnailPng = Db.TryGetLatestThumbnailByFilePath(filePath);
                string thumbnailSource = thumbnailPng != null ? "沿用已有" : "无";
                if (thumbnailPng == null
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

                var row = new PartDrawingDimensionRecord
                {
                    PartName = partName,
                    FilePath = filePath,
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
                    AssemblyPath = NormalizeAssemblyPath(assemblyPath) ?? TryResolveOpenAssemblyPath(swApp),
                    Source = source ?? "",
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };

                long id = Db.Upsert(row);
                string massText = PartDrawingDimensionDatabase.FormatMassDisplay(row);
                Console.WriteLine(
                    $"[part_drawing_dimensions] 已写入（覆盖同路径） #{id} @ {row.CreatedAt}: {partName} | 数量={row.Quantity} | 规格={row.SpecDimension} | 展开={row.UnfoldedDimension} | 表面积={surfaceArea?.ToString() ?? "—"} | 板厚={thicknessMm?.ToString("F2") ?? "—"} | 材质={(!string.IsNullOrWhiteSpace(row.MaterialDisplay) ? row.MaterialDisplay : "—")} | 质量={(!string.IsNullOrEmpty(massText) ? massText + "kg" : "—")} | 装配体={(string.IsNullOrWhiteSpace(row.AssemblyPath) ? "—" : row.AssemblyPath)} | 缩略图={(thumbnailPng != null ? $"{thumbnailPng.Length}B({thumbnailSource})" : "无")} | 来源={source}");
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
