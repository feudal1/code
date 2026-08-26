using System;
using System.Collections.Generic;
using System.IO;
using System.Data.SQLite;
using Newtonsoft.Json;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>插件日志专用 SQLite：一条方法执行对应一条记录。</summary>
    internal static class PluginLogDatabase
    {
        private static readonly object Sync = new object();
        private static string DbPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SolidWorksAddinStudy", "plugin_logs.db");

        private static string ConnectionString => $"Data Source={DbPath};Version=3;busy_timeout=3000;";

        public static void Append(string plugin, string title, string content, long timestampMs, string? callerFolder = null)
        {
            if (string.IsNullOrWhiteSpace(content)) return;
            try
            {
                lock (Sync)
                {
                    string? dir = Path.GetDirectoryName(DbPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using var connection = new SQLiteConnection(ConnectionString);
                    connection.Open();
                    EnsureSchema(connection);
                    (int year, int month, int day, string localDate) = LocalCalendar(timestampMs);
                    using var command = new SQLiteCommand(@"
INSERT INTO plugin_logs(timestamp_ms, year, month, day, local_date, plugin, title, content, caller_folder)
VALUES(@timestamp_ms, @year, @month, @day, @local_date, @plugin, @title, @content, @caller_folder);", connection);
                    command.Parameters.AddWithValue("@timestamp_ms", timestampMs);
                    command.Parameters.AddWithValue("@year", year);
                    command.Parameters.AddWithValue("@month", month);
                    command.Parameters.AddWithValue("@day", day);
                    command.Parameters.AddWithValue("@local_date", localDate);
                    command.Parameters.AddWithValue("@plugin", plugin ?? "unknown");
                    command.Parameters.AddWithValue("@title", title ?? "未命名日志");
                    command.Parameters.AddWithValue("@content", content);
                    command.Parameters.AddWithValue("@caller_folder", callerFolder ?? "");
                    command.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PluginLogDatabase.Append: {ex.Message}");
            }
        }

        internal static string DatabasePath => DbPath;

        internal sealed class PluginLogRecord
        {
            public long Id { get; set; }
            public long TimestampMs { get; set; }
            public int Year { get; set; }
            public int Month { get; set; }
            public int Day { get; set; }
            public string LocalDate { get; set; } = "";
            public string Plugin { get; set; } = "";
            public string Title { get; set; } = "";
            public string Content { get; set; } = "";
            public string CallerFolder { get; set; } = "";
        }

        /// <summary>
        /// 查询插件日志库。search 模糊匹配行字段（plugin/title/caller_folder/local_date），不搜正文；recordId 取单条。
        /// </summary>
        public static List<PluginLogRecord> Query(int limit = 200, string search = "", long? recordId = null)
        {
            lock (Sync)
            {
                var rows = new List<PluginLogRecord>();
                if (!File.Exists(DbPath)) return rows;
                using var connection = new SQLiteConnection(ConnectionString);
                connection.Open();
                EnsureSchema(connection);
                using var command = new SQLiteCommand(@"
SELECT id, timestamp_ms, year, month, day, local_date, plugin, title, content, caller_folder
FROM plugin_logs
WHERE (@id = 0 OR id = @id)
  AND (@search = '' OR plugin LIKE @like OR title LIKE @like OR caller_folder LIKE @like OR local_date LIKE @like)
ORDER BY timestamp_ms DESC, id DESC
LIMIT @limit;", connection);
                long idFilter = recordId.GetValueOrDefault();
                string term = (search ?? string.Empty).Trim();
                command.Parameters.AddWithValue("@id", idFilter);
                command.Parameters.AddWithValue("@search", term);
                command.Parameters.AddWithValue("@like", "%" + term + "%");
                command.Parameters.AddWithValue("@limit", Math.Max(1, Math.Min(limit, 1000)));
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    long timestampMs = reader.GetInt64(1);
                    int year = ReadInt(reader, 2);
                    int month = ReadInt(reader, 3);
                    int day = ReadInt(reader, 4);
                    string localDate = reader.IsDBNull(5) ? "" : reader.GetString(5);
                    if (string.IsNullOrWhiteSpace(localDate) || year <= 0)
                    {
                        (year, month, day, localDate) = LocalCalendar(timestampMs);
                    }

                    rows.Add(new PluginLogRecord
                    {
                        Id = reader.GetInt64(0),
                        TimestampMs = timestampMs,
                        Year = year,
                        Month = month,
                        Day = day,
                        LocalDate = localDate,
                        Plugin = reader.GetString(6),
                        Title = reader.GetString(7),
                        Content = reader.GetString(8),
                        CallerFolder = reader.FieldCount > 9 && !reader.IsDBNull(9) ? reader.GetString(9) : "",
                    });
                }
                return rows;
            }
        }

        public static string ReadJson(int limit = 200)
        {
            try
            {
                List<PluginLogRecord> records = Query(limit);
                var rows = new List<object>(records.Count);
                foreach (PluginLogRecord r in records)
                {
                    rows.Add(new
                    {
                        id = r.Id,
                        timestamp = r.TimestampMs,
                        year = r.Year,
                        month = r.Month,
                        day = r.Day,
                        localDate = r.LocalDate,
                        plugin = r.Plugin,
                        title = r.Title,
                        content = r.Content,
                        callerFolder = r.CallerFolder,
                    });
                }
                return JsonConvert.SerializeObject(rows);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { error = ex.Message });
            }
        }

        public static string Clear()
        {
            try
            {
                lock (Sync)
                {
                    if (!File.Exists(DbPath)) return "";
                    using var connection = new SQLiteConnection(ConnectionString);
                    connection.Open();
                    EnsureSchema(connection);
                    using var command = new SQLiteCommand("DELETE FROM plugin_logs;", connection);
                    command.ExecuteNonQuery();
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        private static void EnsureSchema(SQLiteConnection connection)
        {
            using (var command = new SQLiteCommand(@"
CREATE TABLE IF NOT EXISTS plugin_logs(
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  timestamp_ms INTEGER NOT NULL,
  year INTEGER NOT NULL DEFAULT 0,
  month INTEGER NOT NULL DEFAULT 0,
  day INTEGER NOT NULL DEFAULT 0,
  local_date TEXT NOT NULL DEFAULT '',
  plugin TEXT NOT NULL,
  title TEXT NOT NULL,
  content TEXT NOT NULL,
  caller_folder TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_plugin_logs_time ON plugin_logs(timestamp_ms DESC);", connection))
            {
                command.ExecuteNonQuery();
            }

            EnsureColumn(connection, "year", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "month", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "day", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumn(connection, "local_date", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(connection, "caller_folder", "TEXT NOT NULL DEFAULT ''");

            using (var scrub = new SQLiteCommand(@"
UPDATE plugin_logs
SET caller_folder = ''
WHERE caller_folder LIKE '%\sw_plugin\%'
   OR caller_folder LIKE '%/sw_plugin/%'
   OR caller_folder LIKE '%\cad_plugin\%'
   OR caller_folder LIKE '%/cad_plugin/%'
   OR caller_folder LIKE '%\cad_loader\%'
   OR caller_folder LIKE '%\cad_contracts\%';", connection))
            {
                scrub.ExecuteNonQuery();
            }

            using (var dateIndex = new SQLiteCommand(
                "CREATE INDEX IF NOT EXISTS idx_plugin_logs_local_date ON plugin_logs(local_date DESC);",
                connection))
            {
                dateIndex.ExecuteNonQuery();
            }

            using var backfill = new SQLiteCommand(@"
UPDATE plugin_logs
SET
  year = CAST(strftime('%Y', timestamp_ms / 1000.0, 'unixepoch', 'localtime') AS INTEGER),
  month = CAST(strftime('%m', timestamp_ms / 1000.0, 'unixepoch', 'localtime') AS INTEGER),
  day = CAST(strftime('%d', timestamp_ms / 1000.0, 'unixepoch', 'localtime') AS INTEGER),
  local_date = strftime('%Y-%m-%d', timestamp_ms / 1000.0, 'unixepoch', 'localtime')
WHERE local_date IS NULL OR TRIM(local_date) = '' OR year IS NULL OR year = 0;", connection);
            backfill.ExecuteNonQuery();
        }

        private static void EnsureColumn(SQLiteConnection connection, string name, string typeSql)
        {
            bool exists = false;
            using (var info = new SQLiteCommand("PRAGMA table_info(plugin_logs);", connection))
            using (var reader = info.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(1), name, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }

            if (exists) return;
            using var alter = new SQLiteCommand(
                $"ALTER TABLE plugin_logs ADD COLUMN {name} {typeSql};",
                connection);
            alter.ExecuteNonQuery();
        }

        private static (int year, int month, int day, string localDate) LocalCalendar(long timestampMs)
        {
            DateTime local = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime().DateTime;
            return (local.Year, local.Month, local.Day, local.ToString("yyyy-MM-dd"));
        }

        private static int ReadInt(SQLiteDataReader reader, int ordinal)
        {
            if (reader.IsDBNull(ordinal)) return 0;
            return Convert.ToInt32(reader.GetValue(ordinal));
        }

        internal static string FolderFromDocumentPath(string? documentPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath)) return "";
            try
            {
                string path = documentPath.Trim();
                if (!Path.IsPathRooted(path)) return "";
                if (Directory.Exists(path)) return path;
                return Path.GetDirectoryName(path) ?? "";
            }
            catch
            {
                return "";
            }
        }
    }
}
