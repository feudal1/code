using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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

        public static void Append(string plugin, string title, string content, long timestampMs)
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
                    using var command = new SQLiteCommand(@"
INSERT INTO plugin_logs(timestamp_ms, plugin, title, content)
VALUES(@timestamp_ms, @plugin, @title, @content);", connection);
                    command.Parameters.AddWithValue("@timestamp_ms", timestampMs);
                    command.Parameters.AddWithValue("@plugin", plugin ?? "unknown");
                    command.Parameters.AddWithValue("@title", title ?? "未命名日志");
                    command.Parameters.AddWithValue("@content", content);
                    command.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PluginLogDatabase.Append: {ex.Message}");
            }
        }

        public static string ReadJson(int limit = 200)
        {
            try
            {
                lock (Sync)
                {
                    if (!File.Exists(DbPath)) return "[]";
                    using var connection = new SQLiteConnection(ConnectionString);
                    connection.Open();
                    EnsureSchema(connection);
                    using var command = new SQLiteCommand(@"
SELECT id, timestamp_ms, plugin, title, content
FROM plugin_logs ORDER BY timestamp_ms DESC, id DESC LIMIT @limit;", connection);
                    command.Parameters.AddWithValue("@limit", Math.Max(1, Math.Min(limit, 1000)));
                    using var reader = command.ExecuteReader();
                    var rows = new List<object>();
                    while (reader.Read())
                    {
                        rows.Add(new
                        {
                            id = reader.GetInt64(0),
                            timestamp = reader.GetInt64(1),
                            plugin = reader.GetString(2),
                            title = reader.GetString(3),
                            content = reader.GetString(4),
                        });
                    }
                    return JsonConvert.SerializeObject(rows);
                }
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
            using var command = new SQLiteCommand(@"
CREATE TABLE IF NOT EXISTS plugin_logs(
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  timestamp_ms INTEGER NOT NULL,
  plugin TEXT NOT NULL,
  title TEXT NOT NULL,
  content TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_plugin_logs_time ON plugin_logs(timestamp_ms DESC);", connection);
            command.ExecuteNonQuery();
        }
    }
}
