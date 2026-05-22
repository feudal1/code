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
        private static readonly string DefaultDbPath = @"E:\my_data\painted_parts_vector.db";
        private static PaintedPartVectorDatabase? _database;

        public static void Initialize(string? dbPath = null)
        {
            string path = dbPath ?? DefaultDbPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            _database = new PaintedPartVectorDatabase(path);
        }

        public static PaintedPartVectorDatabase? GetDatabase()
        {
            if (_database == null)
            {
                Initialize();
            }

            return _database;
        }

        /// <summary>
        /// 按文件路径与文档名标注喷漆件（无需在 SolidWorks 中打开目标文档）。
        /// </summary>
        public static bool TryMarkByFilePath(string filePath, out string message)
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

            float[]? embedding = OllamaEmbeddingClient.TryEmbed(documentName, out string? embedErr);
            db.UpsertPaintedPart(documentName, normalizedPath, docTypeKey, LabelPaintedPart, documentName, embedding);

            string embedNote = embedding != null && embedding.Length > 0
                ? $"向量维度={embedding.Length}"
                : (string.IsNullOrEmpty(embedErr) ? "未生成向量" : $"未生成向量（{embedErr}）");

            message = $"已标注喷漆件：{documentName}（{docTypeKey}）{System.Environment.NewLine}{embedNote}";
            return true;
        }

        /// <summary>从喷漆件向量库按路径删除记录（无需打开文档）。</summary>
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

            if (!db.DeleteByFilePath(normalizedPath))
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

            isPainted = db.ExistsByFilePath(filePath.Trim());
            return true;
        }

        /// <summary>加载向量库中全部已标注文件的规范化路径，供 BOM 层级遍历匹配。</summary>
        public static HashSet<string> LoadPaintedPathSet()
        {
            PaintedPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            return db.LoadAllFilePathsNormalized();
        }

        public static bool IsPathMarkedAsPainted(string? filePath, HashSet<string> paintedPathSet)
        {
            if (string.IsNullOrWhiteSpace(filePath) || paintedPathSet.Count == 0)
            {
                return false;
            }

            return paintedPathSet.Contains(NormalizePathForLookup(filePath));
        }

        public static string NormalizePathForLookup(string filePath)
        {
            string trimmed = filePath.Trim();
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }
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
        private readonly string _connectionString;

        public PaintedPartVectorDatabase(string dbPath)
        {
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
                    UNIQUE(file_path)
                );
                CREATE INDEX IF NOT EXISTS idx_painted_document_name ON painted_parts(document_name);
                CREATE INDEX IF NOT EXISTS idx_painted_doc_type ON painted_parts(doc_type);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        public void UpsertPaintedPart(
            string documentName,
            string filePath,
            string docType,
            string label,
            string embedText,
            float[]? embedding)
        {
            string embeddingJson = embedding != null && embedding.Length > 0
                ? JsonConvert.SerializeObject(embedding)
                : null;

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                INSERT INTO painted_parts (document_name, file_path, doc_type, label, embed_text, embedding_json, created_at, updated_at)
                VALUES (@document_name, @file_path, @doc_type, @label, @embed_text, @embedding_json, datetime('now','localtime'), datetime('now','localtime'))
                ON CONFLICT(file_path) DO UPDATE SET
                    document_name = excluded.document_name,
                    doc_type = excluded.doc_type,
                    label = excluded.label,
                    embed_text = excluded.embed_text,
                    embedding_json = excluded.embedding_json,
                    updated_at = datetime('now','localtime');";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@document_name", documentName);
            cmd.Parameters.AddWithValue("@file_path", filePath);
            cmd.Parameters.AddWithValue("@doc_type", docType);
            cmd.Parameters.AddWithValue("@label", label);
            cmd.Parameters.AddWithValue("@embed_text", embedText);
            cmd.Parameters.AddWithValue("@embedding_json", (object?)embeddingJson ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        public bool ExistsByFilePath(string filePath)
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand("SELECT 1 FROM painted_parts WHERE file_path = @p LIMIT 1", connection);
            cmd.Parameters.AddWithValue("@p", filePath);
            return cmd.ExecuteScalar() != null;
        }

        /// <summary>按完整路径删除喷漆件记录；存在并已删除返回 true。</summary>
        public bool DeleteByFilePath(string filePath)
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand("DELETE FROM painted_parts WHERE file_path = @p", connection);
            cmd.Parameters.AddWithValue("@p", filePath);
            return cmd.ExecuteNonQuery() > 0;
        }

        public HashSet<string> LoadAllFilePathsNormalized()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand("SELECT file_path FROM painted_parts", connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0))
                {
                    continue;
                }

                string path = reader.GetString(0);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    set.Add(PaintedPartVectorStore.NormalizePathForLookup(path));
                }
            }

            return set;
        }

        public List<(string DocumentName, string FilePath, string DocType, double Score)> SearchByDocumentNameKeyword(
            string keyword,
            int topK)
        {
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
