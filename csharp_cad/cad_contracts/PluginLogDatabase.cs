namespace CadContracts;

using System;
using System.Data.SQLite;
using System.IO;

/// <summary>与 SolidWorks 共用的插件日志 SQLite 写入器。</summary>
public static class PluginLogDatabase
{
    private static readonly object Sync = new object();
    private static string DbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SolidWorksAddinStudy", "plugin_logs.db");
    private static string ConnectionString => $"Data Source={DbPath};Version=3;busy_timeout=3000;";

    public static void Append(string plugin, string title, string content, string? callerFolder = null)
    {
        if (string.IsNullOrWhiteSpace(content)) return;
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
                using var c = new SQLiteConnection(ConnectionString);
                c.Open();
                EnsureSchema(c);
                long timestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                DateTime local = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime().DateTime;
                using var cmd = new SQLiteCommand(@"
INSERT INTO plugin_logs(timestamp_ms, year, month, day, local_date, plugin, title, content, caller_folder)
VALUES(@t, @y, @m, @d, @ld, @p, @n, @c, @cf);", c);
                cmd.Parameters.AddWithValue("@t", timestampMs);
                cmd.Parameters.AddWithValue("@y", local.Year);
                cmd.Parameters.AddWithValue("@m", local.Month);
                cmd.Parameters.AddWithValue("@d", local.Day);
                cmd.Parameters.AddWithValue("@ld", local.ToString("yyyy-MM-dd"));
                cmd.Parameters.AddWithValue("@p", plugin ?? "CAD");
                cmd.Parameters.AddWithValue("@n", title ?? "CAD 日志");
                cmd.Parameters.AddWithValue("@c", content);
                cmd.Parameters.AddWithValue("@cf", callerFolder ?? "");
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"PluginLogDatabase.Append: {ex.Message}"); }
    }

    private static void EnsureSchema(SQLiteConnection c)
    {
        using (var cmd = new SQLiteCommand(@"CREATE TABLE IF NOT EXISTS plugin_logs(
id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp_ms INTEGER NOT NULL,
year INTEGER NOT NULL DEFAULT 0, month INTEGER NOT NULL DEFAULT 0, day INTEGER NOT NULL DEFAULT 0,
local_date TEXT NOT NULL DEFAULT '',
plugin TEXT NOT NULL, title TEXT NOT NULL, content TEXT NOT NULL,
caller_folder TEXT NOT NULL DEFAULT '');
CREATE INDEX IF NOT EXISTS idx_plugin_logs_time ON plugin_logs(timestamp_ms DESC);", c))
        {
            cmd.ExecuteNonQuery();
        }

        EnsureColumn(c, "year", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "month", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "day", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(c, "local_date", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(c, "caller_folder", "TEXT NOT NULL DEFAULT ''");

        using (var scrub = new SQLiteCommand(@"
UPDATE plugin_logs
SET caller_folder = ''
WHERE caller_folder LIKE '%\sw_plugin\%'
   OR caller_folder LIKE '%/sw_plugin/%'
   OR caller_folder LIKE '%\cad_plugin\%'
   OR caller_folder LIKE '%/cad_plugin/%'
   OR caller_folder LIKE '%\cad_loader\%'
   OR caller_folder LIKE '%\cad_contracts\%';", c))
        {
            scrub.ExecuteNonQuery();
        }

        using (var dateIndex = new SQLiteCommand(
            "CREATE INDEX IF NOT EXISTS idx_plugin_logs_local_date ON plugin_logs(local_date DESC);", c))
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
WHERE local_date IS NULL OR TRIM(local_date) = '' OR year IS NULL OR year = 0;", c);
        backfill.ExecuteNonQuery();
    }

    private static void EnsureColumn(SQLiteConnection c, string name, string typeSql)
    {
        bool exists = false;
        using (var info = new SQLiteCommand("PRAGMA table_info(plugin_logs);", c))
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
        using var alter = new SQLiteCommand($"ALTER TABLE plugin_logs ADD COLUMN {name} {typeSql};", c);
        alter.ExecuteNonQuery();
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
