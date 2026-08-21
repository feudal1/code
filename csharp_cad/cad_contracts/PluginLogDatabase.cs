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

    public static void Append(string plugin, string title, string content)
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
                using var cmd = new SQLiteCommand("INSERT INTO plugin_logs(timestamp_ms,plugin,title,content) VALUES(@t,@p,@n,@c);", c);
                cmd.Parameters.AddWithValue("@t", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                cmd.Parameters.AddWithValue("@p", plugin ?? "CAD");
                cmd.Parameters.AddWithValue("@n", title ?? "CAD 日志");
                cmd.Parameters.AddWithValue("@c", content);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"PluginLogDatabase.Append: {ex.Message}"); }
    }

    private static void EnsureSchema(SQLiteConnection c)
    {
        using var cmd = new SQLiteCommand(@"CREATE TABLE IF NOT EXISTS plugin_logs(
id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp_ms INTEGER NOT NULL,
plugin TEXT NOT NULL, title TEXT NOT NULL, content TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS idx_plugin_logs_time ON plugin_logs(timestamp_ms DESC);", c);
        cmd.ExecuteNonQuery();
    }
}
