using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>工程图尺寸公差记录行（drawing_tolerances 表）。</summary>
    public sealed class DrawingToleranceRecord
    {
        public long Id { get; set; }

        /// <summary>零件名（视图引用模型文件名；无引用时为工程图文件名）。</summary>
        public string PartName { get; set; } = "";

        public string? PartPath { get; set; }

        /// <summary>工程图完整路径（未保存时为空，此时不落库）。</summary>
        public string? DrwPath { get; set; }

        /// <summary>出图时所属装配体完整路径（newdrw 上下文有值）。</summary>
        public string? AssemblyPath { get; set; }

        /// <summary>尺寸全名（如 D1@草图1@零件1.SLDPRT）。</summary>
        public string DimensionFullName { get; set; } = "";

        /// <summary>标称值（线性为 mm，角度为 °）。</summary>
        public double? DimensionValue { get; set; }

        public bool IsAngular { get; set; }

        /// <summary>公差类型中文名：无公差/对称/双边/极限/基础/最小/最大/配合/配合带公差/配合仅公差/块/通用。</summary>
        public string ToleranceType { get; set; } = "";

        /// <summary>上偏差（线性 mm / 角度 °；按 API 返回值换算，显示以 tolerance_text 为准）。</summary>
        public double? UpperDev { get; set; }

        /// <summary>下偏差（线性 mm / 角度 °；按 API 返回值换算，显示以 tolerance_text 为准）。</summary>
        public double? LowerDev { get; set; }

        /// <summary>极限公差上下限文本（LIMIT 类型；如 31.98~32.02）。</summary>
        public string LimitText { get; set; } = "";

        /// <summary>配合标注（如 H7 / g6 / H7-g6）。</summary>
        public string FitText { get; set; } = "";

        /// <summary>展示文本（如 ±0.05 / +0.02/-0.01 / 32H7）。</summary>
        public string ToleranceText { get; set; } = "";

        public string Source { get; set; } = "";

        public string CreatedAt { get; set; } = "";

        public string UpdatedAt { get; set; } = "";
    }

    /// <summary>
    /// 工程图尺寸公差记录库（本地 SQLite，独立库）。
    /// 默认库：<c>E:\my_data\drawing_tolerances.db</c>（可用环境变量 <c>SW_DATA_DIR</c> 重定向）。
    /// 每张工程图按 (drw_path, dimension_full_name) 唯一，重新扫描时整图替换，保证与图纸现状一致。
    /// </summary>
    public sealed class DrawingToleranceDatabase
    {
        public static readonly string DefaultDbPath = DataPaths.DbFile("drawing_tolerances.db");

        private readonly string _connectionString;

        public DrawingToleranceDatabase(string? dbPath = null)
        {
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _connectionString = $"Data Source={path};Version=3;";
            EnsureSchema();
        }

        private void EnsureSchema()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                @"
                CREATE TABLE IF NOT EXISTS drawing_tolerances (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    part_name TEXT NOT NULL,
                    part_path TEXT,
                    drw_path TEXT,
                    assembly_path TEXT,
                    dimension_full_name TEXT NOT NULL DEFAULT '',
                    dimension_value REAL,
                    is_angular INTEGER NOT NULL DEFAULT 0,
                    tolerance_type TEXT NOT NULL DEFAULT '',
                    upper_dev REAL,
                    lower_dev REAL,
                    limit_text TEXT NOT NULL DEFAULT '',
                    fit_text TEXT NOT NULL DEFAULT '',
                    tolerance_text TEXT NOT NULL DEFAULT '',
                    source TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime'))
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ux_drawing_tolerances_drw_dim
                    ON drawing_tolerances(drw_path, dimension_full_name);
                CREATE INDEX IF NOT EXISTS ix_drawing_tolerances_part_name
                    ON drawing_tolerances(part_name COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS ix_drawing_tolerances_drw_path
                    ON drawing_tolerances(drw_path);
                CREATE INDEX IF NOT EXISTS ix_drawing_tolerances_assembly
                    ON drawing_tolerances(assembly_path);",
                connection);
            cmd.ExecuteNonQuery();
        }

        /// <summary>替换指定工程图全部公差记录（先删后插，单事务）。返回写入条数。</summary>
        public int ReplaceForDrawing(string drwPath, IReadOnlyList<DrawingToleranceRecord> records)
        {
            string key = (drwPath ?? string.Empty).Trim();
            if (key.Length == 0)
            {
                return 0;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            try
            {
                using (var del = new SQLiteCommand("DELETE FROM drawing_tolerances WHERE drw_path = @drw_path", connection, tx))
                {
                    del.Parameters.AddWithValue("@drw_path", key);
                    del.ExecuteNonQuery();
                }

                int inserted = 0;
                if (records != null)
                {
                    foreach (DrawingToleranceRecord r in records)
                    {
                        if (r == null || string.IsNullOrWhiteSpace(r.DimensionFullName))
                        {
                            continue;
                        }

                        InsertCore(connection, tx, key, r);
                        inserted++;
                    }
                }

                tx.Commit();
                return inserted;
            }
            catch
            {
                try
                {
                    tx.Rollback();
                }
                catch
                {
                    // ignore
                }

                throw;
            }
        }

        private static void InsertCore(SQLiteConnection connection, SQLiteTransaction tx, string drwPath, DrawingToleranceRecord r)
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            using var cmd = new SQLiteCommand(
                @"
                INSERT INTO drawing_tolerances
                    (part_name, part_path, drw_path, assembly_path, dimension_full_name,
                     dimension_value, is_angular, tolerance_type, upper_dev, lower_dev,
                     limit_text, fit_text, tolerance_text, source, created_at, updated_at)
                VALUES
                    (@part_name, @part_path, @drw_path, @assembly_path, @dimension_full_name,
                     @dimension_value, @is_angular, @tolerance_type, @upper_dev, @lower_dev,
                     @limit_text, @fit_text, @tolerance_text, @source, @created_at, @updated_at)",
                connection,
                tx);
            cmd.Parameters.AddWithValue("@part_name", (r.PartName ?? string.Empty).Trim());
            cmd.Parameters.AddWithValue("@part_path", (object?)r.PartPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@drw_path", drwPath);
            cmd.Parameters.AddWithValue("@assembly_path", (object?)r.AssemblyPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@dimension_full_name", r.DimensionFullName ?? string.Empty);
            cmd.Parameters.AddWithValue("@dimension_value", (object?)r.DimensionValue ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@is_angular", r.IsAngular ? 1 : 0);
            cmd.Parameters.AddWithValue("@tolerance_type", r.ToleranceType ?? string.Empty);
            cmd.Parameters.AddWithValue("@upper_dev", (object?)r.UpperDev ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@lower_dev", (object?)r.LowerDev ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@limit_text", r.LimitText ?? string.Empty);
            cmd.Parameters.AddWithValue("@fit_text", r.FitText ?? string.Empty);
            cmd.Parameters.AddWithValue("@tolerance_text", r.ToleranceText ?? string.Empty);
            cmd.Parameters.AddWithValue("@source", r.Source ?? string.Empty);
            cmd.Parameters.AddWithValue("@created_at", now);
            cmd.Parameters.AddWithValue("@updated_at", now);
            cmd.ExecuteNonQuery();
        }

        /// <summary>查询公差记录（search 模糊匹配零件名/公差文本/尺寸名；可精确按零件名或工程图路径过滤）。</summary>
        public List<DrawingToleranceRecord> ListRecords(string? search = null, string? partName = null, string? drwPath = null, int limit = 500)
        {
            int safeLimit = Math.Max(1, Math.Min(limit, 5000));
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            var conditions = new List<string>();
            var cmd = new SQLiteCommand(connection);

            string q = (search ?? string.Empty).Trim();
            if (q.Length > 0)
            {
                conditions.Add(
                    "(part_name LIKE @q COLLATE NOCASE OR tolerance_text LIKE @q COLLATE NOCASE OR dimension_full_name LIKE @q COLLATE NOCASE)");
                cmd.Parameters.AddWithValue("@q", $"%{q}%");
            }

            string pn = (partName ?? string.Empty).Trim();
            if (pn.Length > 0)
            {
                conditions.Add("part_name = @pn COLLATE NOCASE");
                cmd.Parameters.AddWithValue("@pn", pn);
            }

            string dp = (drwPath ?? string.Empty).Trim();
            if (dp.Length > 0)
            {
                conditions.Add("drw_path = @dp");
                cmd.Parameters.AddWithValue("@dp", dp);
            }

            string where = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
            cmd.CommandText =
                $@"
                SELECT id, part_name, part_path, drw_path, assembly_path, dimension_full_name,
                       dimension_value, is_angular, tolerance_type, upper_dev, lower_dev,
                       limit_text, fit_text, tolerance_text, source, created_at, updated_at
                FROM drawing_tolerances
                {where}
                ORDER BY updated_at DESC, id DESC
                LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", safeLimit);
            return ReadAll(cmd);
        }

        private static List<DrawingToleranceRecord> ReadAll(SQLiteCommand cmd)
        {
            var list = new List<DrawingToleranceRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(
                    new DrawingToleranceRecord
                    {
                        Id = reader.GetInt64(0),
                        PartName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        PartPath = reader.IsDBNull(2) ? null : reader.GetString(2),
                        DrwPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                        AssemblyPath = reader.IsDBNull(4) ? null : reader.GetString(4),
                        DimensionFullName = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                        DimensionValue = reader.IsDBNull(6) ? null : (double?)reader.GetDouble(6),
                        IsAngular = !reader.IsDBNull(7) && reader.GetInt32(7) != 0,
                        ToleranceType = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                        UpperDev = reader.IsDBNull(9) ? null : (double?)reader.GetDouble(9),
                        LowerDev = reader.IsDBNull(10) ? null : (double?)reader.GetDouble(10),
                        LimitText = reader.IsDBNull(11) ? string.Empty : reader.GetString(11),
                        FitText = reader.IsDBNull(12) ? string.Empty : reader.GetString(12),
                        ToleranceText = reader.IsDBNull(13) ? string.Empty : reader.GetString(13),
                        Source = reader.IsDBNull(14) ? string.Empty : reader.GetString(14),
                        CreatedAt = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
                        UpdatedAt = reader.IsDBNull(16) ? string.Empty : reader.GetString(16),
                    });
            }

            return list;
        }
    }

    /// <summary>
    /// 扫描工程图全部图纸/视图的 DisplayDimension，读取尺寸公差。
    /// 仅记录带公差的尺寸（swTolType != NONE 或配合标注/公差文本非空）。
    /// 尺寸标称值与偏差按 API 返回（线性米/角度弧度）换算为 mm/°。
    /// </summary>
    public static class DrawingToleranceScanner
    {
        /// <summary>
        /// 扫描并替换写入指定工程图的公差记录（内部吞异常，不影响出图流程）。返回写入条数。
        /// </summary>
        public static int RecordDrawingTolerances(ModelDoc2 drawingModel, string? assemblyPath, string source)
        {
            try
            {
                if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    return 0;
                }

                string drawingPath = drawingModel.GetPathName()?.Trim() ?? string.Empty;
                if (drawingPath.Length == 0)
                {
                    return 0;
                }

                List<DrawingToleranceRecord> records = Collect(drawingModel, assemblyPath, source);
                return new DrawingToleranceDatabase().ReplaceForDrawing(drawingPath, records);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[drawing_tolerances] 记录公差失败: {ex.Message}");
                return 0;
            }
        }

        /// <summary>仅收集（不落库）：遍历图纸→视图→尺寸，返回带公差的尺寸记录。</summary>
        public static List<DrawingToleranceRecord> Collect(ModelDoc2 drawingModel, string? assemblyPath, string source)
        {
            var records = new List<DrawingToleranceRecord>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return records;
            }

            string drawingPath = drawingModel.GetPathName()?.Trim() ?? string.Empty;
            string drawingBase = Path.GetFileNameWithoutExtension(drawingPath);
            if (drawingBase.Length == 0)
            {
                drawingBase = Path.GetFileNameWithoutExtension(drawingModel.GetTitle() ?? string.Empty) ?? string.Empty;
            }

            if (drawingBase.Length == 0)
            {
                return records;
            }

            var drawingDoc = (DrawingDoc)drawingModel;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            if (sheetNames == null)
            {
                return records;
            }

            foreach (object sheetObj in sheetNames)
            {
                string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                if (sheetName.Length == 0)
                {
                    continue;
                }

                Sheet? sheet = null;
                try
                {
                    drawingDoc.ActivateSheet(sheetName);
                    sheet = drawingDoc.IGetCurrentSheet() as Sheet;
                }
                catch
                {
                    // ignore
                }

                if (sheet == null)
                {
                    continue;
                }

                object[]? views = sheet.GetViews() as object[];
                if (views != null)
                {
                    foreach (object viewObj in views)
                    {
                        if (viewObj is not View view)
                        {
                            continue;
                        }

                        // 视图引用模型 → 零件名/路径
                        string partName = drawingBase;
                        string? partPath = null;
                        try
                        {
                            if (view.ReferencedDocument is ModelDoc2 refDoc)
                            {
                                partPath = refDoc.GetPathName()?.Trim() ?? string.Empty;
                                partName = partPath.Length > 0
                                    ? Path.GetFileNameWithoutExtension(partPath)
                                    : (Path.GetFileNameWithoutExtension(refDoc.GetTitle() ?? string.Empty) ?? drawingBase);
                            }
                        }
                        catch
                        {
                            // ignore
                        }

                        object[]? dims = view.GetDisplayDimensions() as object[];
                        CollectDimensions(dims, partName, partPath, assemblyPath, source, records, seen);
                    }
                }
            }

            return records;
        }

        private static void CollectDimensions(
            object[]? dims,
            string partName,
            string? partPath,
            string? assemblyPath,
            string source,
            List<DrawingToleranceRecord> records,
            HashSet<string> seen)
        {
            if (dims == null)
            {
                return;
            }

            foreach (object dimObj in dims)
            {
                if (dimObj is not DisplayDimension displayDim)
                {
                    continue;
                }

                try
                {
                    if (displayDim.GetDimension() is not Dimension dim)
                    {
                        continue;
                    }

                    int tolType = dim.GetToleranceType();
                    string fitText = (dim.GetToleranceFitValues() ?? string.Empty).Trim();
                    string? toleranceText = BuildToleranceText(dim, tolType, fitText);
                    if (tolType == (int)swTolType_e.swTolNONE
                        && fitText.Length == 0
                        && string.IsNullOrWhiteSpace(toleranceText))
                    {
                        continue;
                    }

                    string fullName = (dim.FullName ?? string.Empty).Trim();
                    if (fullName.Length == 0 || !seen.Add(fullName))
                    {
                        continue;
                    }

                    bool isAngular = displayDim.Type2 == (int)swDimensionType_e.swAngularDimension;
                    double? nominal = isAngular
                        ? Math.Round(dim.SystemValue * 180.0 / Math.PI, 4)
                        : Math.Round(dim.SystemValue * 1000.0, 4);

                    double? upper = null;
                    double? lower = null;
                    string limitText = string.Empty;
                    if (tolType == (int)swTolType_e.swTolLIMIT)
                    {
                        limitText = BuildLimitText(dim, isAngular);
                    }
                    else
                    {
                        ReadToleranceValues(dim, isAngular, out upper, out lower);
                    }

                    records.Add(
                        new DrawingToleranceRecord
                        {
                            PartName = partName ?? string.Empty,
                            PartPath = partPath,
                            DrwPath = null, // 由 ReplaceForDrawing 统一写入
                            AssemblyPath = assemblyPath,
                            DimensionFullName = fullName,
                            DimensionValue = nominal,
                            IsAngular = isAngular,
                            ToleranceType = DescribeToleranceType(tolType),
                            UpperDev = upper,
                            LowerDev = lower,
                            LimitText = limitText,
                            FitText = fitText,
                            ToleranceText = toleranceText ?? string.Empty,
                            Source = source,
                        });
                }
                catch
                {
                    // 单个尺寸读取失败不影响整体扫描
                }
            }
        }

        /// <summary>
        /// 按公差类型生成展示文本：
        /// 对称 → ±0.05；双边 → +0.02/-0.01；极限 → 31.98~32.02；配合 → H7 / g6 组合；其余 → 类型名。
        /// </summary>
        private static string? BuildToleranceText(Dimension dim, int tolType, string fitText)
        {
            try
            {
                switch ((swTolType_e)tolType)
                {
                    case swTolType_e.swTolNONE:
                        return fitText.Length > 0 ? fitText : null;
                    case swTolType_e.swTolSYMMETRIC:
                        if (TryReadToleranceValues(dim, out double[] sym) && sym.Length >= 1)
                        {
                            return "±" + FormatDev(ToMm(sym[0]));
                        }

                        return "对称";
                    case swTolType_e.swTolBILAT:
                        if (TryReadToleranceValues(dim, out double[] bil) && bil.Length >= 2)
                        {
                            double u = ToMm(bil[0]);
                            double l = ToMm(bil[1]);
                            return $"{FormatSigned(u)}/{FormatSigned(l)}";
                        }

                        return "双边";
                    case swTolType_e.swTolLIMIT:
                        return BuildLimitText(dim, isAngular: false) is { Length: > 0 } lim ? lim : "极限";
                    case swTolType_e.swTolFIT:
                    case swTolType_e.swTolFITWITHTOL:
                    case swTolType_e.swTolFITTOLONLY:
                        string fit = BuildFitText(dim, fitText);
                        return fit.Length > 0 ? fit : "配合";
                    default:
                        return DescribeToleranceType(tolType);
                }
            }
            catch
            {
                return DescribeToleranceType(tolType);
            }
        }

        private static string BuildLimitText(Dimension dim, bool isAngular)
        {
            try
            {
                if (dim.Tolerance is not DimensionTolerance tol)
                {
                    return string.Empty;
                }

                double min = isAngular
                    ? Math.Round(tol.GetMinValue() * 180.0 / Math.PI, 4)
                    : Math.Round(ToMm(tol.GetMinValue()), 4);
                double max = isAngular
                    ? Math.Round(tol.GetMaxValue() * 180.0 / Math.PI, 4)
                    : Math.Round(ToMm(tol.GetMaxValue()), 4);
                if (double.IsNaN(min) || double.IsNaN(max))
                {
                    return string.Empty;
                }

                return $"{min:0.####}~{max:0.####}";
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string BuildFitText(Dimension dim, string fitText)
        {
            if (fitText.Length > 0)
            {
                return fitText;
            }

            try
            {
                if (dim.Tolerance is not DimensionTolerance tol)
                {
                    return string.Empty;
                }

                string hole = (tol.GetHoleFitValue() ?? string.Empty).Trim();
                string shaft = (tol.GetShaftFitValue() ?? string.Empty).Trim();
                if (hole.Length > 0 && shaft.Length > 0)
                {
                    return $"{hole}-{shaft}";
                }

                return hole.Length > 0 ? hole : shaft;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>读取上下偏差（API 返回线性米/角度弧度 → mm/°）。</summary>
        private static void ReadToleranceValues(Dimension dim, bool isAngular, out double? upper, out double? lower)
        {
            upper = null;
            lower = null;
            try
            {
                if (!TryReadToleranceValues(dim, out double[] arr) || arr.Length < 2)
                {
                    return;
                }

                if (isAngular)
                {
                    upper = Math.Round(arr[0] * 180.0 / Math.PI, 4);
                    lower = Math.Round(arr[1] * 180.0 / Math.PI, 4);
                }
                else
                {
                    upper = Math.Round(ToMm(arr[0]), 4);
                    lower = Math.Round(ToMm(arr[1]), 4);
                }
            }
            catch
            {
                // ignore
            }
        }

        /// <summary>Dimension.GetToleranceValues() 返回 SafeArray（可能为 double[] 或 object[]），统一转 double[]。</summary>
        private static bool TryReadToleranceValues(Dimension dim, out double[] values)
        {
            values = Array.Empty<double>();
            try
            {
                object raw = dim.GetToleranceValues();
                if (raw is double[] dbls)
                {
                    values = dbls;
                    return true;
                }

                if (raw is object[] objs && objs.Length > 0)
                {
                    var arr = new double[objs.Length];
                    for (int i = 0; i < objs.Length; i++)
                    {
                        if (objs[i] is double d)
                        {
                            arr[i] = d;
                        }
                        else
                        {
                            arr[i] = 0;
                        }
                    }

                    values = arr;
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>线性公差值换算：API 按米返回；若绝对值已超过 1000（已似 mm），则视为已是 mm（防御性兼容）。</summary>
        private static double ToMm(double raw)
        {
            if (double.IsNaN(raw) || double.IsInfinity(raw))
            {
                return 0;
            }

            return Math.Abs(raw) > 1000.0 ? raw : raw * 1000.0;
        }

        private static string FormatDev(double v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        private static string FormatSigned(double v)
        {
            string t = FormatDev(Math.Abs(v));
            return v < 0 ? "-" + t : "+" + t;
        }

        /// <summary>swTolType_e → 中文类型名（与 SolidWorks.Interop.swconst 一致）。</summary>
        public static string DescribeToleranceType(int tolType)
        {
            switch ((swTolType_e)tolType)
            {
                case swTolType_e.swTolNONE:
                    return "无公差";
                case swTolType_e.swTolBASIC:
                    return "基础";
                case swTolType_e.swTolBILAT:
                    return "双边";
                case swTolType_e.swTolLIMIT:
                    return "极限";
                case swTolType_e.swTolSYMMETRIC:
                    return "对称";
                case swTolType_e.swTolMIN:
                    return "最小";
                case swTolType_e.swTolMAX:
                    return "最大";
                case swTolType_e.swTolFIT:
                    return "配合";
                case swTolType_e.swTolFITWITHTOL:
                    return "配合带公差";
                case swTolType_e.swTolFITTOLONLY:
                    return "配合仅公差";
                case swTolType_e.swTolBLOCK:
                    return "块";
                case swTolType_e.swTolGeneral:
                    return "通用";
                default:
                    return $"类型{tolType}";
            }
        }
    }
}
