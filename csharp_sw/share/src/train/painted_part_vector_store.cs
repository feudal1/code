using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 喷漆件文档向量库：将 sldprt / sldasm 的文档名写入 SQLite，并通过 Ollama <c>/api/embed</c> 生成向量（与 Python llama_index 向量记忆同源思路）。
    /// </summary>
    public static class PaintedPartVectorStore
    {
        public const string LabelPaintedPart = "喷漆件";
        private static readonly string DefaultDbPath = DataPaths.DbFile("painted_parts_vector.db");
        private static PaintedPartVectorDatabase? _database;

        public static void Initialize(string? dbPath = null)
        {
            if (_database != null)
            {
                return;
            }

            string path = dbPath ?? DefaultDbPath;
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                _database = new PaintedPartVectorDatabase(path);
            }
            catch (DllNotFoundException ex)
            {
                // SQLite.Interop.dll 加载失败（如 VC++ 运行时缺失）：降级，不影响出图
                System.Diagnostics.Debug.WriteLine(
                    $"[PaintedPartVectorStore] SQLite 加载失败，降级（喷漆颜色查询将返回空）: {ex.Message}");
                _database = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[PaintedPartVectorStore] 初始化失败，降级: {ex.Message}");
                _database = null;
            }
        }

        public static PaintedPartVectorDatabase? GetDatabase()
        {
            if (_database == null)
            {
                try
                {
                    Initialize();
                }
                catch (DllNotFoundException ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[PaintedPartVectorStore] SQLite 加载失败，降级: {ex.Message}");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[PaintedPartVectorStore] 初始化失败，降级: {ex.Message}");
                }
            }

            return _database;
        }

        /// <summary>
        /// 按文件路径与文档名标注喷漆件（无需在 SolidWorks 中打开目标文档）。
        /// <paramref name="paintColor"/> 写入向量库 <c>paint_color</c> 列，不修改零件/装配体自定义属性。
        /// </summary>
        public static bool TryMarkByFilePath(string filePath, out string message, string? paintColor = null)
        {
            message = string.Empty;
            if (!TryValidatePaintTargetPath(filePath, out string normalizedPath, out string documentName, out string docTypeKey, out message))
            {
                return false;
            }

            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                message = "向量库未初始化";
                return false;
            }

            string normalizedColor = paintColor?.Trim() ?? string.Empty;
            float[]? embedding = OllamaEmbeddingClient.TryEmbed(documentName, out string? embedErr);
            db.UpsertPaintedPart(documentName, normalizedPath, docTypeKey, LabelPaintedPart, documentName, embedding, normalizedColor);

            string embedNote = embedding != null && embedding.Length > 0
                ? $"向量维度={embedding.Length}"
                : (string.IsNullOrEmpty(embedErr) ? "未生成向量" : $"未生成向量（{embedErr}）");

            message = $"已标注喷漆件：{documentName}（{docTypeKey}）{System.Environment.NewLine}{embedNote}";
            if (normalizedColor.Length > 0)
            {
                message += System.Environment.NewLine + $"喷漆颜色：{normalizedColor}";
            }

            return true;
        }

        /// <summary>从喷漆件向量库按文件路径读取喷漆颜色（按文档名匹配，不读 SW 自定义属性）。</summary>
        public static string GetPaintColorByFilePath(string? filePath)
        {
            string? documentName = ExtractDocumentNameFromPath(filePath);
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return string.Empty;
            }

            PaintedPartVectorDatabase? db = GetDatabase();
            return db?.TryGetPaintColorByDocumentName(documentName, out string color) == true
                ? color
                : string.Empty;
        }

        /// <summary>从喷漆件向量库按文档名删除记录（无需打开文档）。</summary>
        public static bool TryDeleteByFilePath(string filePath, out string message)
        {
            message = string.Empty;
            if (!TryValidatePaintTargetPath(filePath, out string normalizedPath, out string documentName, out string docTypeKey, out message))
            {
                return false;
            }

            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                message = "向量库未初始化";
                return false;
            }

            if (!db.DeleteByDocumentName(documentName))
            {
                message = $"喷漆件库中无此记录：{documentName}（{docTypeKey}）";
                return false;
            }

            message = $"已删除喷漆件标注：{documentName}（{docTypeKey}）";
            return true;
        }

        /// <summary>工具栏：从当前已打开的活动文档读取路径后标注。</summary>
        public static bool TryMarkDocumentAsPaintedPart(ModelDoc2? model, out string message)
        {
            message = string.Empty;
            if (model == null)
            {
                message = "没有打开的文档";
                return false;
            }

            string? path = model.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                message = "文档尚未保存，请先保存后再操作";
                return false;
            }

            return TryMarkByFilePath(path, out message);
        }

        /// <summary>工具栏：从当前已打开的活动文档读取路径后删除标注。</summary>
        public static bool TryDeleteDocumentPaintedPart(ModelDoc2? model, out string message)
        {
            message = string.Empty;
            if (model == null)
            {
                message = "没有打开的文档";
                return false;
            }

            string? path = model.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                message = "文档尚未保存，请先保存后再操作";
                return false;
            }

            return TryDeleteByFilePath(path, out message);
        }

        public static bool TryMarkActiveDocumentAsPaintedPart(ModelDoc2? model, out string message)
            => TryMarkDocumentAsPaintedPart(model, out message);

        private static bool TryValidatePaintTargetPath(
            string filePath,
            out string normalizedPath,
            out string documentName,
            out string docTypeKey,
            out string message)
        {
            normalizedPath = filePath?.Trim() ?? string.Empty;
            documentName = string.Empty;
            docTypeKey = string.Empty;
            message = string.Empty;

            if (string.IsNullOrEmpty(normalizedPath))
            {
                message = "文件路径为空";
                return false;
            }

            string ext = Path.GetExtension(normalizedPath);
            if (ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                docTypeKey = "part";
            }
            else if (ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                docTypeKey = "assembly";
            }
            else
            {
                message = "仅支持 .sldprt 或 .sldasm 文件";
                return false;
            }

            documentName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (string.IsNullOrEmpty(documentName))
            {
                message = "无法解析文档名";
                return false;
            }

            return true;
        }

        public static bool TryIsPaintedPart(string filePath, out bool isPainted)
        {
            isPainted = false;
            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null || string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            isPainted = db.ExistsByDocumentName(ExtractDocumentNameFromPath(filePath));
            return true;
        }

        /// <summary>加载向量库中全部已标注文档名（不含扩展名），供 BOM 层级遍历匹配。</summary>
        public static HashSet<string> LoadPaintedDocumentNameSet()
        {
            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            return db.LoadAllDocumentNames();
        }

        /// <summary>按文件路径判断是否为喷漆件（仅比较文件名，不含扩展名）。</summary>
        public static bool IsFileMarkedAsPainted(string? filePath, HashSet<string> paintedNameSet)
        {
            if (string.IsNullOrWhiteSpace(filePath) || paintedNameSet.Count == 0)
            {
                return false;
            }

            string? name = ExtractDocumentNameFromPath(filePath);
            return !string.IsNullOrEmpty(name) && paintedNameSet.Contains(name);
        }

        public static string? ExtractDocumentNameFromPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            string? name = Path.GetFileNameWithoutExtension(filePath.Trim());
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        public static List<(string DocumentName, string FilePath, string DocType, double Score)> SearchSimilar(
            string queryText,
            int topK = 5)
        {
            var empty = new List<(string, string, string, double)>();
            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null || string.IsNullOrWhiteSpace(queryText))
            {
                return empty;
            }

            float[]? queryVec = OllamaEmbeddingClient.TryEmbed(queryText.Trim(), out _);
            if (queryVec == null || queryVec.Length == 0)
            {
                return db.SearchByDocumentNameKeyword(queryText.Trim(), topK);
            }

            return db.SearchByEmbedding(queryVec, topK);
        }
    }

    public sealed class PaintedPartVectorDatabase
    {
        private const string RemoteTableName = "painted_parts_vector__painted_parts";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;

        public PaintedPartVectorDatabase(string dbPath)
        {
            _useRemote = true;
            if (_useRemote)
            {
                _remote = new ApiDbProxyClient();
                _connectionString = string.Empty;
                EnsureRemoteTable();
                return;
            }

            _connectionString = $"Data Source={dbPath};Version=3;";
            InitializeDatabase();
        }

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS painted_parts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    document_name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    doc_type TEXT NOT NULL,
                    label TEXT NOT NULL DEFAULT '喷漆件',
                    embed_text TEXT NOT NULL,
                    embedding_json TEXT,
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    UNIQUE(document_name)
                );
                CREATE INDEX IF NOT EXISTS idx_painted_document_name ON painted_parts(document_name);
                CREATE INDEX IF NOT EXISTS idx_painted_doc_type ON painted_parts(doc_type);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
            TryMigrateToDocumentNameUniqueKey(connection);
            EnsurePaintColorColumn(connection);
        }

        private void EnsureRemoteTable()
        {
            if (_remote == null)
            {
                return;
            }

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS painted_parts_vector__painted_parts (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    document_name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    doc_type TEXT NOT NULL,
                    label TEXT NOT NULL DEFAULT '喷漆件',
                    embed_text TEXT NOT NULL,
                    embedding_json TEXT,
                    paint_color TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_painted_document_name ON painted_parts_vector__painted_parts(document_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_painted_doc_type ON painted_parts_vector__painted_parts(doc_type(255));");
        }

        private static void EnsurePaintColorColumn(SQLiteConnection connection)
        {
            using var check = new SQLiteCommand(
                "SELECT 1 FROM pragma_table_info('painted_parts') WHERE name='paint_color' LIMIT 1",
                connection);
            if (check.ExecuteScalar() != null)
            {
                return;
            }

            using var alter = new SQLiteCommand(
                "ALTER TABLE painted_parts ADD COLUMN paint_color TEXT NOT NULL DEFAULT ''",
                connection);
            alter.ExecuteNonQuery();
        }

        /// <summary>旧库按 file_path 唯一；迁移为按 document_name 唯一（BOM 匹配仅看文件名）。</summary>
        private void TryMigrateToDocumentNameUniqueKey(SQLiteConnection connection)
        {
            try
            {
                using var check = new SQLiteCommand(
                    "SELECT 1 FROM sqlite_master WHERE type='index' AND name='idx_painted_document_name_uq' LIMIT 1",
                    connection);
                if (check.ExecuteScalar() != null)
                {
                    return;
                }

                using (var dedupe = new SQLiteCommand(@"
                    DELETE FROM painted_parts
                    WHERE id NOT IN (
                        SELECT MAX(id) FROM painted_parts GROUP BY document_name COLLATE NOCASE
                    );", connection))
                {
                    dedupe.ExecuteNonQuery();
                }

                using (var idx = new SQLiteCommand(
                    "CREATE UNIQUE INDEX idx_painted_document_name_uq ON painted_parts(document_name COLLATE NOCASE);",
                    connection))
                {
                    idx.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PaintedPartVectorDatabase migration: {ex.Message}");
            }
        }

        public void UpsertPaintedPart(
            string documentName,
            string filePath,
            string docType,
            string label,
            string embedText,
            float[]? embedding,
            string paintColor = "")
        {
            string embeddingJson = embedding != null && embedding.Length > 0
                ? JsonConvert.SerializeObject(embedding)
                : null;

            if (_useRemote)
            {
                UpsertPaintedPartRemote(documentName, filePath, docType, label, embedText, embeddingJson, paintColor);
                return;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            try
            {
                using (var del = new SQLiteCommand(
                    "DELETE FROM painted_parts WHERE document_name = @document_name COLLATE NOCASE",
                    connection,
                    tx))
                {
                    del.Parameters.AddWithValue("@document_name", documentName);
                    del.ExecuteNonQuery();
                }

                string sql = @"
                    INSERT INTO painted_parts (document_name, file_path, doc_type, label, embed_text, embedding_json, paint_color, created_at, updated_at)
                    VALUES (@document_name, @file_path, @doc_type, @label, @embed_text, @embedding_json, @paint_color, datetime('now','localtime'), datetime('now','localtime'));";
                using var cmd = new SQLiteCommand(sql, connection, tx);
                cmd.Parameters.AddWithValue("@document_name", documentName);
                cmd.Parameters.AddWithValue("@file_path", filePath);
                cmd.Parameters.AddWithValue("@doc_type", docType);
                cmd.Parameters.AddWithValue("@label", label);
                cmd.Parameters.AddWithValue("@embed_text", embedText);
                cmd.Parameters.AddWithValue("@embedding_json", (object?)embeddingJson ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@paint_color", paintColor?.Trim() ?? string.Empty);
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public bool TryGetPaintColorByDocumentName(string documentName, out string paintColor)
        {
            paintColor = string.Empty;
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return false;
            }

            if (_useRemote)
            {
                return TryGetPaintColorByDocumentNameRemote(documentName, out paintColor);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            EnsurePaintColorColumn(connection);
            using var cmd = new SQLiteCommand(
                "SELECT paint_color FROM painted_parts WHERE document_name = @n COLLATE NOCASE LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            object? scalar = cmd.ExecuteScalar();
            if (scalar == null || scalar == DBNull.Value)
            {
                return false;
            }

            paintColor = scalar.ToString()?.Trim() ?? string.Empty;
            return true;
        }

        public bool ExistsByDocumentName(string documentName)
        {
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return false;
            }

            if (_useRemote)
            {
                return ExistsByDocumentNameRemote(documentName);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT 1 FROM painted_parts WHERE document_name = @n COLLATE NOCASE LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            return cmd.ExecuteScalar() != null;
        }

        /// <summary>按文档名删除喷漆件记录；存在并已删除返回 true。</summary>
        public bool DeleteByDocumentName(string documentName)
        {
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return false;
            }

            if (_useRemote)
            {
                return DeleteByDocumentNameRemote(documentName);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "DELETE FROM painted_parts WHERE document_name = @n COLLATE NOCASE",
                connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }

        public HashSet<string> LoadAllDocumentNames()
        {
            if (_useRemote)
            {
                return LoadAllDocumentNamesRemote();
            }

            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand("SELECT document_name FROM painted_parts", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0))
                {
                    continue;
                }

                string name = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    set.Add(name.Trim());
                }
            }

            return set;
        }

        public List<(string DocumentName, string FilePath, string DocType, double Score)> SearchByDocumentNameKeyword(
            string keyword,
            int topK)
        {
            if (_useRemote)
            {
                return SearchByDocumentNameKeywordRemote(keyword, topK);
            }

            var result = new List<(string, string, string, double)>();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                SELECT document_name, file_path, doc_type
                FROM painted_parts
                WHERE document_name LIKE @kw OR embed_text LIKE @kw
                ORDER BY updated_at DESC
                LIMIT @limit;";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@kw", $"%{keyword}%");
            cmd.Parameters.AddWithValue("@limit", Math.Max(1, topK));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), 1.0));
            }

            return result;
        }

        public List<(string DocumentName, string FilePath, string DocType, double Score)> SearchByEmbedding(
            float[] query,
            int topK)
        {
            if (_useRemote)
            {
                return SearchByEmbeddingRemote(query, topK);
            }

            var scored = new List<(string DocumentName, string FilePath, string DocType, double Score)>();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT document_name, file_path, doc_type, embedding_json FROM painted_parts WHERE embedding_json IS NOT NULL",
                connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string? json = reader.IsDBNull(3) ? null : reader.GetString(3);
                if (string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }

                float[]? vec;
                try
                {
                    vec = JsonConvert.DeserializeObject<float[]>(json);
                }
                catch
                {
                    continue;
                }

                if (vec == null || vec.Length == 0)
                {
                    continue;
                }

                double score = CosineSimilarity(query, vec);
                scored.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .Take(Math.Max(1, topK))
                .ToList();
        }

        private void UpsertPaintedPartRemote(
            string documentName,
            string filePath,
            string docType,
            string label,
            string embedText,
            string? embeddingJson,
            string paintColor)
        {
            if (_remote == null)
            {
                return;
            }

            _remote.DeleteWhere(RemoteTableName, "document_name", documentName.Trim(), 10);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var columns = new List<string>
            {
                "document_name", "file_path", "doc_type", "label", "embed_text", "embedding_json", "paint_color", "created_at", "updated_at"
            };
            var row = new Dictionary<string, object?>
            {
                ["document_name"] = documentName.Trim(),
                ["file_path"] = filePath,
                ["doc_type"] = docType,
                ["label"] = label,
                ["embed_text"] = embedText,
                ["embedding_json"] = embeddingJson,
                ["paint_color"] = paintColor?.Trim() ?? string.Empty,
                ["created_at"] = now,
                ["updated_at"] = now
            };
            _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { row });
        }

        private bool TryGetPaintColorByDocumentNameRemote(string documentName, out string paintColor)
        {
            paintColor = string.Empty;
            if (_remote == null)
            {
                return false;
            }

            JArray? rows = _remote.SelectWhere(RemoteTableName, "document_name", documentName.Trim(), 1);
            if (rows == null || rows.Count == 0)
            {
                return false;
            }

            paintColor = rows[0]["paint_color"]?.Value<string>()?.Trim() ?? string.Empty;
            return true;
        }

        private bool ExistsByDocumentNameRemote(string documentName)
        {
            if (_remote == null)
            {
                return false;
            }

            JArray? rows = _remote.SelectWhere(RemoteTableName, "document_name", documentName.Trim(), 1);
            return rows != null && rows.Count > 0;
        }

        private bool DeleteByDocumentNameRemote(string documentName)
        {
            if (_remote == null)
            {
                return false;
            }

            return _remote.DeleteWhere(RemoteTableName, "document_name", documentName.Trim(), 10) > 0;
        }

        private HashSet<string> LoadAllDocumentNamesRemote()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_remote == null)
            {
                return set;
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return set;
            }

            foreach (JToken token in rows)
            {
                if (token is JObject o)
                {
                    string? name = o["document_name"]?.Value<string>()?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        set.Add(name);
                    }
                }
            }

            return set;
        }

        private List<(string DocumentName, string FilePath, string DocType, double Score)> SearchByDocumentNameKeywordRemote(string keyword, int topK)
        {
            var result = new List<(string, string, string, double)>();
            if (_remote == null)
            {
                return result;
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return result;
            }

            string kw = keyword.Trim().ToLowerInvariant();
            var matched = new List<(string DocumentName, string FilePath, string DocType, string UpdatedAt)>();
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? docName = o["document_name"]?.Value<string>()?.ToLowerInvariant();
                string? embed = o["embed_text"]?.Value<string>()?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(docName) && docName.Contains(kw)
                    || !string.IsNullOrEmpty(embed) && embed.Contains(kw))
                {
                    matched.Add((
                        o["document_name"]?.Value<string>() ?? "",
                        o["file_path"]?.Value<string>() ?? "",
                        o["doc_type"]?.Value<string>() ?? "",
                        o["updated_at"]?.Value<string>() ?? ""));
                }
            }

            int safeTop = Math.Max(1, topK);
            return matched
                .OrderByDescending(x => x.UpdatedAt)
                .Take(safeTop)
                .Select(x => (x.DocumentName, x.FilePath, x.DocType, 1.0))
                .ToList();
        }

        private List<(string DocumentName, string FilePath, string DocType, double Score)> SearchByEmbeddingRemote(float[] query, int topK)
        {
            var scored = new List<(string DocumentName, string FilePath, string DocType, double Score)>();
            if (_remote == null)
            {
                return scored;
            }

            JArray? rows = _remote.SelectAll(RemoteTableName);
            if (rows == null)
            {
                return scored;
            }

            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? json = o["embedding_json"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }

                float[]? vec;
                try
                {
                    vec = JsonConvert.DeserializeObject<float[]>(json);
                }
                catch
                {
                    continue;
                }

                if (vec == null || vec.Length == 0)
                {
                    continue;
                }

                double score = CosineSimilarity(query, vec);
                scored.Add((
                    o["document_name"]?.Value<string>() ?? "",
                    o["file_path"]?.Value<string>() ?? "",
                    o["doc_type"]?.Value<string>() ?? "",
                    score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .Take(Math.Max(1, topK))
                .ToList();
        }

        private static double CosineSimilarity(float[] a, float[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            if (n == 0)
            {
                return 0;
            }

            double dot = 0;
            double normA = 0;
            double normB = 0;
            for (int i = 0; i < n; i++)
            {
                dot += a[i] * b[i];
                normA += a[i] * a[i];
                normB += b[i] * b[i];
            }

            if (normA <= 0 || normB <= 0)
            {
                return 0;
            }

            return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
        }
    }

    internal static class OllamaEmbeddingClient
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };

        public static float[]? TryEmbed(string text, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                error = "嵌入文本为空";
                return null;
            }

            string host = System.Environment.GetEnvironmentVariable("OLLAMA_HOST") ?? "http://127.0.0.1:11434";
            if (!host.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                host = "http://" + host;
            }

            string model = System.Environment.GetEnvironmentVariable("OLLAMA_EMBED_MODEL") ?? "nomic-embed-text";
            string url = host.TrimEnd('/') + "/api/embed";
            var payload = new { model, input = text };

            try
            {
                string body = JsonConvert.SerializeObject(payload);
                var content = new StringContent(body, Encoding.UTF8, "application/json");
                var response = Http.PostAsync(url, content).GetAwaiter().GetResult();
                string responseText = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    error = $"HTTP {(int)response.StatusCode}: {Truncate(responseText, 200)}";
                    return null;
                }

                JObject root = JObject.Parse(responseText);
                JArray? embeddings = root["embeddings"] as JArray;
                JToken? first = embeddings?.First ?? root["embedding"];
                if (first == null)
                {
                    error = "响应中无 embeddings";
                    return null;
                }

                if (first is JArray arr)
                {
                    return arr.Select(t => (float)t.Value<double>()).ToArray();
                }

                if (first.Type == JTokenType.Array)
                {
                    return first.ToObject<float[]>();
                }

                error = "无法解析 embedding 数组";
                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max)
            {
                return s ?? string.Empty;
            }

            return s.Substring(0, max) + "...";
        }
    }
}
