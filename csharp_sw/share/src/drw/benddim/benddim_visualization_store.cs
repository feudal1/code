using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace tools
{
    /// <summary>
    /// 可视化入库（折弯标注、方管插槽等各来源共用）。默认本机 SQLite（SW_DATA_DIR/benddim_visualizations.db）；
    /// 优先存 SVG（矢量清晰）；仅当 SW_USE_REMOTE_DB=1 时走 ApiDbProxy。用 source 字段区分来源
    /// （默认 "benddim"；方管插槽等新来源自行传入）。
    /// </summary>
    public static class BendDimVisualizationStore
    {
        public const string SourceBendDim = "benddim";
        public const string SourceSquareTubeSlot = "square_tube_slot";
        public static readonly string DefaultDbPath = DataPaths.DbFile("benddim_visualizations.db");
        public const string RemoteTableName = "benddim_visualizations__benddim_visualizations";
        public const string LocalTableName = "benddim_visualizations";

        static List<(string Kind, string SvgFileName, string PngFileName)> GetArtifactDescriptors(
            string artifactDirectory,
            DateTime artifactStartedAtUtc)
        {
            bool WrittenDuringRun(string path)
            {
                try
                {
                    return File.GetLastWriteTimeUtc(path) >= artifactStartedAtUtc;
                }
                catch
                {
                    return false;
                }
            }

            var descriptors = new List<(string Kind, string SvgFileName, string PngFileName)>();
            string graphSvg = Path.Combine(artifactDirectory, "bend_graph.svg");
            string graphPng = Path.Combine(artifactDirectory, "bend_graph.png");
            if (WrittenDuringRun(graphSvg) || WrittenDuringRun(graphPng))
                descriptors.Add(("graph", "bend_graph.svg", "bend_graph.png"));

            foreach (string prefix in new[]
            {
                "benddim_first_first_debug_",
                "benddim_first_secondary_debug_",
                "benddim_inter_node_debug_",
                "benddim_angle_leader_debug_"
            })
            {
                var stems = Directory.GetFiles(artifactDirectory, prefix + "*.*")
                    .Where(WrittenDuringRun)
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
                foreach (string stem in stems)
                {
                    string kind;
                    if (stem.StartsWith("benddim_first_first_debug_", StringComparison.OrdinalIgnoreCase))
                        kind = "first_first_" + stem.Substring("benddim_first_first_debug_".Length);
                    else if (stem.StartsWith("benddim_first_secondary_debug_", StringComparison.OrdinalIgnoreCase))
                        kind = "first_secondary_" + stem.Substring("benddim_first_secondary_debug_".Length);
                    else if (stem.StartsWith("benddim_angle_leader_debug_", StringComparison.OrdinalIgnoreCase))
                        kind = "angle_leader_" + stem.Substring("benddim_angle_leader_debug_".Length);
                    else
                        kind = "inter_node_" + stem.Substring("benddim_inter_node_debug_".Length);
                    descriptors.Add((kind, stem + ".svg", stem + ".png"));
                }
            }

            return descriptors;
        }

        static readonly object Gate = new object();
        static bool _localReady;
        static bool _remoteTableEnsured;
        static string? _connectionString;
        static ApiDbProxyClient? _remote;

        static bool PreferRemoteDb()
        {
            string? env = Environment.GetEnvironmentVariable("SW_USE_REMOTE_DB");
            return string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
        }

        static ApiDbProxyClient RemoteClient
        {
            get
            {
                if (_remote == null)
                {
                    _remote = new ApiDbProxyClient();
                }

                return _remote;
            }
        }

        static void EnsureLocalDatabase()
        {
            lock (Gate)
            {
                if (_localReady)
                {
                    return;
                }

                string path = DefaultDbPath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                _connectionString = $"Data Source={path};Version=3;";
                using var connection = new SQLiteConnection(_connectionString);
                connection.Open();
                using var cmd = new SQLiteCommand(@"
                    CREATE TABLE IF NOT EXISTS benddim_visualizations (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        run_id TEXT,
                        part_name TEXT,
                        part_path TEXT,
                        drw_path TEXT,
                        view_name TEXT,
                        kind TEXT,
                        dimension_count INTEGER,
                        png_blob BLOB,
                        svg_text TEXT,
                        created_at TEXT
                    );
                    CREATE INDEX IF NOT EXISTS idx_bdv_run_id ON benddim_visualizations(run_id);
                    CREATE INDEX IF NOT EXISTS idx_bdv_part_name ON benddim_visualizations(part_name COLLATE NOCASE);
                    CREATE INDEX IF NOT EXISTS idx_bdv_created_at ON benddim_visualizations(created_at);",
                    connection);
                cmd.ExecuteNonQuery();
                EnsureLocalColumn(connection, "svg_text", "TEXT");
                EnsureLocalColumn(connection, "source", "TEXT");
                using (var backfill = new SQLiteCommand(
                    "UPDATE benddim_visualizations SET source = @source WHERE source IS NULL OR source = '';",
                    connection))
                {
                    backfill.Parameters.AddWithValue("@source", SourceBendDim);
                    backfill.ExecuteNonQuery();
                }
                _localReady = true;
                Console.WriteLine($"[benddim 可视化入库] 本机 SQLite: {path}");
            }
        }

        static void EnsureLocalColumn(SQLiteConnection connection, string columnName, string columnTypeSql)
        {
            using var info = new SQLiteCommand("PRAGMA table_info(benddim_visualizations);", connection);
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                string name = reader["name"]?.ToString() ?? "";
                if (string.Equals(name, columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            using var alter = new SQLiteCommand(
                $"ALTER TABLE benddim_visualizations ADD COLUMN {columnName} {columnTypeSql};",
                connection);
            alter.ExecuteNonQuery();
        }

        static void EnsureRemoteTable()
        {
            lock (Gate)
            {
                if (_remoteTableEnsured)
                {
                    return;
                }

                var client = RemoteClient;
                client.ExecDdl($@"
                    CREATE TABLE IF NOT EXISTS {RemoteTableName} (
                        id INT AUTO_INCREMENT PRIMARY KEY,
                        run_id TEXT,
                        part_name TEXT,
                        part_path TEXT,
                        drw_path TEXT,
                        view_name TEXT,
                        kind TEXT,
                        dimension_count INT,
                        png_hex LONGTEXT,
                        svg_text LONGTEXT,
                        created_at TEXT
                    );");
                try
                {
                    client.ExecDdl($"ALTER TABLE {RemoteTableName} ADD COLUMN svg_text LONGTEXT;");
                }
                catch
                {
                    // 列已存在时忽略
                }

                try
                {
                    client.ExecDdl($"ALTER TABLE {RemoteTableName} ADD COLUMN source TEXT;");
                }
                catch
                {
                    // 列已存在时忽略
                }

                _remoteTableEnsured = true;
            }
        }

        /// <summary>
        /// 将制品目录下 SVG（优先）写入本机库；无 SVG 时回退 PNG。失败只打日志，不抛。
        /// </summary>
        public static int TryUploadArtifacts(
            string artifactDirectory,
            string? partPath,
            string? drwPath,
            string? viewName,
            int dimensionCount = 0,
            DateTime? artifactStartedAtUtc = null,
            string source = SourceBendDim)
        {
            if (string.IsNullOrWhiteSpace(artifactDirectory) || !Directory.Exists(artifactDirectory))
            {
                return 0;
            }

            try
            {
                string runId = Guid.NewGuid().ToString("N");
                string createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string partPathTrim = partPath?.Trim() ?? "";
                string partName = string.IsNullOrWhiteSpace(partPathTrim)
                    ? ""
                    : Path.GetFileNameWithoutExtension(partPathTrim);
                string drwPathTrim = drwPath?.Trim() ?? "";
                string viewTrim = viewName?.Trim() ?? "";

                var items = new List<(string Kind, string? SvgText, byte[]? Png)>();
                foreach (var descriptor in GetArtifactDescriptors(
                    artifactDirectory,
                    artifactStartedAtUtc ?? DateTime.MinValue))
                {
                    string? svgText = null;
                    string svgPath = Path.Combine(artifactDirectory, descriptor.SvgFileName);
                    if (File.Exists(svgPath))
                    {
                        try
                        {
                            svgText = File.ReadAllText(svgPath, Encoding.UTF8);
                            if (string.IsNullOrWhiteSpace(svgText))
                                svgText = null;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[benddim 可视化入库] 读 {descriptor.SvgFileName} 失败: {ex.Message}");
                        }
                    }

                    byte[]? png = null;
                    if (svgText == null)
                    {
                        string pngPath = Path.Combine(artifactDirectory, descriptor.PngFileName);
                        if (File.Exists(pngPath))
                        {
                            try
                            {
                                png = File.ReadAllBytes(pngPath);
                                if (png.Length == 0)
                                    png = null;
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[benddim 可视化入库] 读 {descriptor.PngFileName} 失败: {ex.Message}");
                            }
                        }
                    }

                    if (svgText != null || png != null)
                        items.Add((descriptor.Kind, svgText, png));
                }

                if (items.Count == 0)
                {
                    Console.WriteLine("[benddim 可视化入库] 制品目录无 SVG/PNG，跳过");
                    return 0;
                }

                int inserted = PreferRemoteDb()
                    ? InsertRemote(runId, partName, partPathTrim, drwPathTrim, viewTrim, dimensionCount, createdAt, items, source)
                    : InsertLocal(runId, partName, partPathTrim, drwPathTrim, viewTrim, dimensionCount, createdAt, items, source);

                int svgN = items.Count(x => !string.IsNullOrWhiteSpace(x.SvgText));
                Console.WriteLine(
                    $"[benddim 可视化入库] 已写入 {inserted}/{items.Count}（SVG {svgN}）· {(PreferRemoteDb() ? "远程" : "本机")} · run={runId} · {partName} · 视图「{viewTrim}」");
                return inserted;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 可视化入库] 失败（不影响标注）: {ex.Message}");
                Debug.WriteLine($"[benddim_visualizations] {ex}");
                return 0;
            }
        }

        /// <summary>
        /// 通用单张 SVG 入库（供折弯标注以外的来源，如方管插槽，直接调用；不依赖制品目录扫描）。
        /// 失败只打日志，不抛。
        /// </summary>
        public static bool UploadSvg(
            string source,
            string kind,
            string svgText,
            string? partPath = null,
            string? drwPath = null,
            string? viewName = null,
            int dimensionCount = 0,
            string? runId = null)
        {
            if (string.IsNullOrWhiteSpace(svgText))
            {
                return false;
            }

            try
            {
                string resolvedRunId = runId ?? Guid.NewGuid().ToString("N");
                string createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string partPathTrim = partPath?.Trim() ?? "";
                string partName = string.IsNullOrWhiteSpace(partPathTrim)
                    ? ""
                    : Path.GetFileNameWithoutExtension(partPathTrim);
                var items = new List<(string Kind, string? SvgText, byte[]? Png)> { (kind, svgText, null) };

                int inserted = PreferRemoteDb()
                    ? InsertRemote(resolvedRunId, partName, partPathTrim, drwPath?.Trim() ?? "", viewName?.Trim() ?? "", dimensionCount, createdAt, items, source)
                    : InsertLocal(resolvedRunId, partName, partPathTrim, drwPath?.Trim() ?? "", viewName?.Trim() ?? "", dimensionCount, createdAt, items, source);

                Console.WriteLine(
                    $"[可视化入库] 已写入 {inserted}（source={source} kind={kind}）· {(PreferRemoteDb() ? "远程" : "本机")} · run={resolvedRunId} · {partName}");
                return inserted > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[可视化入库] 失败（source={source}，不影响主流程）: {ex.Message}");
                Debug.WriteLine($"[benddim_visualizations] {ex}");
                return false;
            }
        }

        static int InsertLocal(
            string runId,
            string partName,
            string partPath,
            string drwPath,
            string viewName,
            int dimensionCount,
            string createdAt,
            List<(string Kind, string? SvgText, byte[]? Png)> items,
            string source = SourceBendDim)
        {
            EnsureLocalDatabase();
            int inserted = 0;
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            foreach (var item in items)
            {
                using var cmd = new SQLiteCommand(@"
                    INSERT INTO benddim_visualizations
                        (run_id, part_name, part_path, drw_path, view_name, kind, dimension_count, png_blob, svg_text, created_at, source)
                    VALUES
                        (@run_id, @part_name, @part_path, @drw_path, @view_name, @kind, @dimension_count, @png_blob, @svg_text, @created_at, @source);",
                    connection, tx);
                cmd.Parameters.AddWithValue("@run_id", runId);
                cmd.Parameters.AddWithValue("@part_name", partName);
                cmd.Parameters.AddWithValue("@part_path", partPath);
                cmd.Parameters.AddWithValue("@drw_path", drwPath);
                cmd.Parameters.AddWithValue("@view_name", viewName);
                cmd.Parameters.AddWithValue("@kind", item.Kind);
                cmd.Parameters.AddWithValue("@dimension_count", dimensionCount);
                if (item.Png != null && item.Png.Length > 0)
                {
                    cmd.Parameters.Add("@png_blob", System.Data.DbType.Binary).Value = item.Png;
                }
                else
                {
                    cmd.Parameters.AddWithValue("@png_blob", DBNull.Value);
                }

                cmd.Parameters.AddWithValue("@svg_text", (object?)item.SvgText ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@created_at", createdAt);
                cmd.Parameters.AddWithValue("@source", source);
                cmd.ExecuteNonQuery();
                inserted++;
            }

            tx.Commit();
            return inserted;
        }

        static int InsertRemote(
            string runId,
            string partName,
            string partPath,
            string drwPath,
            string viewName,
            int dimensionCount,
            string createdAt,
            List<(string Kind, string? SvgText, byte[]? Png)> items,
            string source = SourceBendDim)
        {
            EnsureRemoteTable();
            var columns = new List<string>
            {
                "run_id",
                "part_name",
                "part_path",
                "drw_path",
                "view_name",
                "kind",
                "dimension_count",
                "png_hex",
                "svg_text",
                "created_at",
                "source",
            };
            var rows = items.Select(item => new Dictionary<string, object?>
            {
                ["run_id"] = runId,
                ["part_name"] = partName,
                ["part_path"] = partPath,
                ["drw_path"] = drwPath,
                ["view_name"] = viewName,
                ["kind"] = item.Kind,
                ["dimension_count"] = dimensionCount,
                ["png_hex"] = item.Png != null && item.Png.Length > 0
                    ? ApiDbProxyClient.BytesToHex(item.Png)
                    : "",
                ["svg_text"] = item.SvgText ?? "",
                ["created_at"] = createdAt,
                ["source"] = source,
            }).ToList();
            return RemoteClient.InsertBatch(RemoteTableName, columns, rows);
        }
    }
}
