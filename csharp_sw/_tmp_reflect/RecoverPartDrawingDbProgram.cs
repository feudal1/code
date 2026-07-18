using System;
using System.Data.SQLite;
using System.IO;
using tools;

internal static class RecoverPartDrawingDbProgram
{
    private static readonly string DefaultDbPath = DataPaths.DbFile("part_drawing_dimensions.db");

    private static int Main(string[] args)
    {
        string srcPath = args.Length > 0 ? args[0] : DefaultDbPath;
        string dstPath = args.Length > 1
            ? args[1]
            : srcPath + ".recovered.db";

        if (!File.Exists(srcPath))
        {
            Console.Error.WriteLine($"源库不存在: {srcPath}");
            return 1;
        }

        string backupPath = srcPath + ".corrupt." + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bak";
        File.Copy(srcPath, backupPath, overwrite: false);
        Console.WriteLine($"已备份损坏库: {backupPath}");

        if (File.Exists(dstPath))
        {
            File.Delete(dstPath);
        }

        string dstConnStr = $"Data Source={dstPath};Version=3;";
        string srcConnStr = $"Data Source={srcPath};Version=3;";

        using (var dst = new SQLiteConnection(dstConnStr))
        {
            dst.Open();
            using (var create = new SQLiteCommand(@"
                CREATE TABLE part_drawing_dimensions (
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
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    thickness_mm REAL,
                    is_stainless INTEGER NOT NULL DEFAULT 0,
                    material_display TEXT,
                    is_cut INTEGER NOT NULL DEFAULT 0,
                    part_path TEXT,
                    paint_color TEXT,
                    is_painted INTEGER NOT NULL DEFAULT 0
                );
                CREATE UNIQUE INDEX idx_pdd_file_path_unique ON part_drawing_dimensions(file_path);
            ", dst))
            {
                create.ExecuteNonQuery();
            }
        }

        long maxId = 0;
        try
        {
            using var src = new SQLiteConnection(srcConnStr);
            src.Open();
            using var maxCmd = new SQLiteCommand("SELECT COALESCE(MAX(id), 0) FROM part_drawing_dimensions", src);
            maxId = Convert.ToInt64(maxCmd.ExecuteScalar() ?? 0L);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"读取 max(id) 失败，将按 1..10000 扫描: {ex.Message}");
            maxId = 10000;
        }

        int copied = 0;
        int failed = 0;
        for (long id = 1; id <= maxId; id++)
        {
            try
            {
                using var src = new SQLiteConnection(srcConnStr);
                src.Open();
                using var read = new SQLiteCommand("SELECT * FROM part_drawing_dimensions WHERE id = @id", src);
                read.Parameters.AddWithValue("@id", id);
                using var reader = read.ExecuteReader();
                if (!reader.Read())
                {
                    continue;
                }

                using var dst = new SQLiteConnection(dstConnStr);
                dst.Open();
                using var insert = new SQLiteCommand(@"
                    INSERT OR REPLACE INTO part_drawing_dimensions
                        (id, part_name, file_path, drw_path, category, spec_dimension, unfolded_dimension,
                         surface_area, thumbnail_png, quantity, assembly_path, source, created_at,
                         thickness_mm, is_stainless, material_display, is_cut, part_path, paint_color, is_painted)
                    VALUES
                        (@id, @part_name, @file_path, @drw_path, @category, @spec_dimension, @unfolded_dimension,
                         @surface_area, @thumbnail_png, @quantity, @assembly_path, @source, @created_at,
                         @thickness_mm, @is_stainless, @material_display, @is_cut, @part_path, @paint_color, @is_painted)", dst);

                insert.Parameters.AddWithValue("@id", id);
                insert.Parameters.AddWithValue("@part_name", GetString(reader, "part_name"));
                insert.Parameters.AddWithValue("@file_path", GetString(reader, "file_path"));
                insert.Parameters.AddWithValue("@drw_path", GetNullableString(reader, "drw_path"));
                insert.Parameters.AddWithValue("@category", GetString(reader, "category"));
                insert.Parameters.AddWithValue("@spec_dimension", GetString(reader, "spec_dimension"));
                insert.Parameters.AddWithValue("@unfolded_dimension", GetString(reader, "unfolded_dimension"));
                insert.Parameters.AddWithValue("@surface_area", GetNullableInt(reader, "surface_area"));
                insert.Parameters.Add("@thumbnail_png", System.Data.DbType.Binary).Value =
                    GetNullableBlob(reader, "thumbnail_png") ?? (object)DBNull.Value;
                insert.Parameters.AddWithValue("@quantity", GetInt(reader, "quantity", 1));
                insert.Parameters.AddWithValue("@assembly_path", GetNullableString(reader, "assembly_path"));
                insert.Parameters.AddWithValue("@source", GetString(reader, "source"));
                insert.Parameters.AddWithValue("@created_at", GetString(reader, "created_at"));
                insert.Parameters.AddWithValue("@thickness_mm", GetNullableDouble(reader, "thickness_mm"));
                insert.Parameters.AddWithValue("@is_stainless", GetInt(reader, "is_stainless", 0));
                insert.Parameters.AddWithValue("@material_display", GetNullableString(reader, "material_display"));
                insert.Parameters.AddWithValue("@is_cut", GetInt(reader, "is_cut", 0));
                insert.Parameters.AddWithValue("@part_path", GetNullableString(reader, "part_path"));
                insert.Parameters.AddWithValue("@paint_color", GetNullableString(reader, "paint_color"));
                insert.Parameters.AddWithValue("@is_painted", GetInt(reader, "is_painted", 0));
                insert.ExecuteNonQuery();
                copied++;
                if (copied % 25 == 0)
                {
                    Console.WriteLine($"已复制 {copied} 条 (当前 id={id})");
                }
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"跳过损坏 id={id}: {ex.Message}");
            }
        }

        File.Copy(dstPath, srcPath, overwrite: true);
        Console.WriteLine($"完成: 复制 {copied} 条, 跳过 {failed} 条; 已覆盖 {srcPath}");
        return failed > 0 ? 2 : 0;
    }

    private static bool HasColumn(SQLiteDataReader reader, string name)
    {
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (string.Equals(reader.GetName(i), name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetString(SQLiteDataReader reader, string col)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return "";
        }

        return reader.GetString(reader.GetOrdinal(col)) ?? "";
    }

    private static string? GetNullableString(SQLiteDataReader reader, string col)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return null;
        }

        return reader.GetString(reader.GetOrdinal(col));
    }

    private static int GetInt(SQLiteDataReader reader, string col, int fallback)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return fallback;
        }

        return reader.GetInt32(reader.GetOrdinal(col));
    }

    private static object? GetNullableInt(SQLiteDataReader reader, string col)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return DBNull.Value;
        }

        return reader.GetInt32(reader.GetOrdinal(col));
    }

    private static object? GetNullableDouble(SQLiteDataReader reader, string col)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return DBNull.Value;
        }

        return reader.GetDouble(reader.GetOrdinal(col));
    }

    private static byte[]? GetNullableBlob(SQLiteDataReader reader, string col)
    {
        if (!HasColumn(reader, col) || reader.IsDBNull(reader.GetOrdinal(col)))
        {
            return null;
        }

        return (byte[])reader.GetValue(reader.GetOrdinal(col));
    }
}
