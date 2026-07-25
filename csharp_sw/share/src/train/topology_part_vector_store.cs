using System;
using System.Collections.Concurrent;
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
using SolidWorksAddinStudy.Services;

namespace tools
{
    /// <summary>
    /// 拓扑件文档向量库：将 sldprt / sldasm 的文档名与拓扑标注写入 SQLite，并通过 Ollama /api/embed 生成向量。
    /// 与 PaintedPartVectorStore 同源，用于 BOM 类别按向量相似度 &gt;= 0.90 归并。
    /// </summary>
    public static class TopologyPartVectorStore
    {
        public const string LabelTopologyPart = "拓扑件";
        private static readonly string DefaultDbPath = DataPaths.DbFile("topology_parts_vector.db");
        private static TopologyPartVectorDatabase? _database;
        private static string? _lastInitError;
        private static readonly ConcurrentDictionary<string, float[]> QueryEmbeddingCache = new ConcurrentDictionary<string, float[]>();
        private static readonly ConcurrentDictionary<string, (DateTime Expiry, List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> Matches)> SearchResultCache = new ConcurrentDictionary<string, (DateTime, List<(string, string, string, string, string, double)>)>();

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

                _database = new TopologyPartVectorDatabase(path);
                _lastInitError = null;
            }
            catch (DllNotFoundException ex)
            {
                _lastInitError = FlattenExceptionMessage(ex);
                PluginRuntimeLog.WriteLine(
                    $"[TopologyPartVectorStore] SQLite 加载失败，降级: {_lastInitError}{System.Environment.NewLine}{ex}");
                _database = null;
            }
            catch (Exception ex)
            {
                _lastInitError = FlattenExceptionMessage(ex);
                PluginRuntimeLog.WriteLine(
                    $"[TopologyPartVectorStore] 初始化失败，降级: {_lastInitError}{System.Environment.NewLine}{ex}");
                _database = null;
            }
        }

        public static TopologyPartVectorDatabase? GetDatabase()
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
                        $"[TopologyPartVectorStore] SQLite 加载失败，降级: {ex.Message}");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[TopologyPartVectorStore] 初始化失败，降级: {ex.Message}");
                }
            }

            return _database;
        }

        private static string BuildInitFailureMessage()
        {
            return string.IsNullOrEmpty(_lastInitError)
                ? "拓扑向量库未初始化"
                : $"拓扑向量库未初始化：{_lastInitError}";
        }

        private static string FlattenExceptionMessage(Exception ex)
        {
            var parts = new List<string>();
            Exception? cur = ex;
            while (cur != null)
            {
                parts.Add(cur.Message);
                cur = cur.InnerException;
            }

            return string.Join(" ← ", parts);
        }

        /// <summary>
        /// 按文件路径与文档名标注拓扑件，并写入 label_category / label_value / embedding。
        /// </summary>
        public static bool TryMarkByFilePath(
            string filePath,
            string labelCategory,
            string labelValue,
            out string message)
        {
            message = string.Empty;
            if (!TryValidateTopologyTargetPath(filePath, out string normalizedPath, out string documentName, out string docTypeKey, out message))
            {
                return false;
            }

            TopologyPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                message = BuildInitFailureMessage();
                return false;
            }

            string normalizedCategory = labelCategory?.Trim() ?? string.Empty;
            string normalizedValue = labelValue?.Trim() ?? string.Empty;
            string embedText = NormalizeEmbeddingText(documentName);
            float[]? embedding = OllamaEmbeddingClient.TryEmbed(embedText, out string? embedErr);
            db.UpsertTopologyPart(documentName, normalizedPath, docTypeKey, normalizedCategory, normalizedValue, embedText, embedding);
            InvalidateSearchCache();
            Console.WriteLine($"[向量库写入] {documentName} docType={docTypeKey} cat={normalizedCategory} val={normalizedValue} embedText={embedText} embedDim={embedding?.Length ?? 0}");

            string embedNote = embedding != null && embedding.Length > 0
                ? $"向量维度={embedding.Length}"
                : (string.IsNullOrEmpty(embedErr) ? "未生成向量" : $"未生成向量（{embedErr}）");

            message = $"已标注拓托件：{documentName}（{docTypeKey}）{System.Environment.NewLine}{embedNote}";
            if (normalizedCategory.Length > 0)
            {
                message += System.Environment.NewLine + $"标签类别：{normalizedCategory}";
            }
            if (normalizedValue.Length > 0)
            {
                message += System.Environment.NewLine + $"标签值：{normalizedValue}";
            }

            return true;
        }

        /// <summary>从拓扑向量库按文件路径读取 label_value（按文档名匹配）。</summary>
        public static string GetLabelValueByFilePath(string? filePath, string? labelCategory = null)
        {
            string? documentName = ExtractDocumentNameFromPath(filePath);
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return string.Empty;
            }

            TopologyPartVectorDatabase? db = GetDatabase();
            return db?.TryGetLabelValueByDocumentName(documentName, labelCategory, out _, out string value) == true
                ? value
                : string.Empty;
        }

        /// <summary>从拓扑向量库按文件路径删除记录。</summary>
        public static bool TryDeleteByFilePath(string filePath, out string message)
        {
            message = string.Empty;
            if (!TryValidateTopologyTargetPath(filePath, out string normalizedPath, out string documentName, out string docTypeKey, out message))
            {
                return false;
            }

            TopologyPartVectorDatabase? db = GetDatabase();
            if (db == null)
            {
                message = BuildInitFailureMessage();
                return false;
            }

            if (!db.DeleteByDocumentName(documentName))
            {
                message = $"拓扑向量库中无此记录：{documentName}（{docTypeKey}）";
                return false;
            }

            InvalidateSearchCache();
            message = $"已删除拓扑标注：{documentName}（{docTypeKey}）";
            return true;
        }

        private static void InvalidateSearchCache()
        {
            SearchResultCache.Clear();
        }

        /// <summary>工具栏：从当前已打开的活动文档读取路径后标注。</summary>
        public static bool TryMarkDocument(
            ModelDoc2? model,
            string labelCategory,
            string labelValue,
            out string message)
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

            return TryMarkByFilePath(path, labelCategory, labelValue, out message);
        }

        public static bool TryIsTopologyPart(string filePath, out bool isTopology)
        {
            isTopology = false;
            TopologyPartVectorDatabase? db = GetDatabase();
            if (db == null || string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            isTopology = db.ExistsByDocumentName(ExtractDocumentNameFromPath(filePath));
            return true;
        }

        private static bool TryValidateTopologyTargetPath(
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

        public static string? ExtractDocumentNameFromPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            string? name = Path.GetFileNameWithoutExtension(filePath.Trim());
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }

        /// <summary>生成匹配用的归一化文本：去掉数字、ASCII 字母、标点及符号。</summary>
        internal static string NormalizeEmbeddingText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string normalized = new string(text.Where(c =>
                !char.IsDigit(c)
                && !IsAsciiLetter(c)
                && !char.IsPunctuation(c)
                && !char.IsSymbol(c)).ToArray()).Trim();
            return string.IsNullOrWhiteSpace(normalized) ? text.Trim() : normalized;
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        public static List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchSimilar(
            string queryText,
            int topK = 5)
        {
            var empty = new List<(string, string, string, string, string, double)>();
            TopologyPartVectorDatabase? db = GetDatabase();
            if (db == null || string.IsNullOrWhiteSpace(queryText))
            {
                return empty;
            }

            // 中文零件名用字面 Jaccard/包含，不用向量余弦（nomic 对短中文虚高）
            string normalizedQuery = NormalizeEmbeddingText(queryText.Trim());
            string cacheKey = $"literal|{normalizedQuery}|{topK}";
            if (SearchResultCache.TryGetValue(cacheKey, out var cached) && DateTime.Now < cached.Expiry)
            {
                Console.WriteLine($"[拓扑库字面查询] {normalizedQuery} 缓存命中 {cached.Matches.Count} 条");
                return cached.Matches;
            }

            var matches = db.SearchByLiteralName(normalizedQuery, topK);
            Console.WriteLine($"[拓扑库字面查询] {normalizedQuery} 命中 {matches.Count} 条 top={(matches.Count > 0 ? $"{matches[0].DocumentName}:{matches[0].Score:F2}" : "-")}");
            SearchResultCache[cacheKey] = (DateTime.Now.AddSeconds(60), matches);
            return matches;
        }

        /// <summary>按文档名语义搜索已注册的拓扑件，返回最佳匹配及其标签。</summary>
        public static bool TryFindBestMatch(
            string filePath,
            out (string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score) info,
            double threshold = 0.9)
        {
            info = default;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string? docName = ExtractDocumentNameFromPath(filePath);
            if (string.IsNullOrWhiteSpace(docName))
            {
                return false;
            }

            var matches = SearchSimilar(docName, topK: 5);
            var best = matches
                .Where(m => m.Score >= threshold)
                .OrderByDescending(m => m.Score)
                .FirstOrDefault();
            if (best == default || string.IsNullOrWhiteSpace(best.DocumentName))
            {
                return false;
            }

            info = best;
            return true;
        }

        /// <summary>计算两段文本在归一化后的向量相似度（调试用）。</summary>
        public static (double Score, string Normalized1, string Normalized2, string? Error) ComputeEmbeddingSimilarity(
            string text1,
            string text2)
        {
            string normalized1 = NormalizeEmbeddingText(text1?.Trim() ?? string.Empty);
            string normalized2 = NormalizeEmbeddingText(text2?.Trim() ?? string.Empty);
            if (string.IsNullOrWhiteSpace(normalized1) || string.IsNullOrWhiteSpace(normalized2))
            {
                return (0.0, normalized1, normalized2, "归一化后文本为空");
            }

            float[]? vec1 = OllamaEmbeddingClient.TryEmbed(normalized1, out string? err1);
            float[]? vec2 = OllamaEmbeddingClient.TryEmbed(normalized2, out string? err2);
            if (vec1 == null || vec2 == null)
            {
                string error = $"嵌入失败: {(err1 ?? "")} | {(err2 ?? "")}";
                return (0.0, normalized1, normalized2, error);
            }

            double score = PaintedPartVectorDatabase.CosineSimilarity(vec1, vec2);
            return (score, normalized1, normalized2, null);
        }
    }

    public sealed class TopologyPartVectorDatabase
    {
        private const string RemoteTableName = "topology_part_vector__topology_parts";

        private readonly string _connectionString;
        private readonly ApiDbProxyClient? _remote;
        private readonly bool _useRemote;

        public TopologyPartVectorDatabase(string dbPath)
        {
            // 默认本机 SQLite；设 SW_USE_REMOTE_VECTOR_DB=1 可回退公网（经 chat-proxy）
            _useRemote = PreferRemoteVectorDb();
            if (_useRemote)
            {
                _remote = new ApiDbProxyClient();
                _connectionString = string.Empty;
                EnsureRemoteTable();
                return;
            }

            _connectionString = $"Data Source={dbPath};Version=3;";
            InitializeDatabase();
            Console.WriteLine($"[TopologyPartVectorStore] 本机 SQLite: {dbPath}");
        }

        private static bool PreferRemoteVectorDb()
        {
            string? env = System.Environment.GetEnvironmentVariable("SW_USE_REMOTE_VECTOR_DB");
            return string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
        }

        public bool IsRemote => _useRemote;

        private void InitializeDatabase()
        {
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                CREATE TABLE IF NOT EXISTS topology_parts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    document_name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    doc_type TEXT NOT NULL,
                    label_category TEXT NOT NULL DEFAULT '',
                    label_value TEXT NOT NULL DEFAULT '',
                    embed_text TEXT NOT NULL,
                    embedding_json TEXT,
                    created_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now','localtime')),
                    UNIQUE(document_name)
                );
                CREATE INDEX IF NOT EXISTS idx_topology_document_name ON topology_parts(document_name);
                CREATE INDEX IF NOT EXISTS idx_topology_doc_type ON topology_parts(doc_type);
            ";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.ExecuteNonQuery();
        }

        private void EnsureRemoteTable()
        {
            if (_remote == null)
            {
                return;
            }

            _remote.ExecDdl(@"
                CREATE TABLE IF NOT EXISTS topology_part_vector__topology_parts (
                    id INT AUTO_INCREMENT PRIMARY KEY,
                    document_name TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    doc_type TEXT NOT NULL,
                    label_category TEXT NOT NULL DEFAULT '',
                    label_value TEXT NOT NULL DEFAULT '',
                    embed_text TEXT NOT NULL,
                    embedding_json TEXT,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_topology_document_name ON topology_part_vector__topology_parts(document_name(255));");
            _remote.ExecDdl(@"
                CREATE INDEX IF NOT EXISTS idx_topology_doc_type ON topology_part_vector__topology_parts(doc_type(255));");
        }

        public void UpsertTopologyPart(
            string documentName,
            string filePath,
            string docType,
            string labelCategory,
            string labelValue,
            string embedText,
            float[]? embedding)
        {
            string embeddingJson = embedding != null && embedding.Length > 0
                ? JsonConvert.SerializeObject(embedding)
                : null;

            if (_useRemote)
            {
                UpsertRemote(documentName, filePath, docType, labelCategory, labelValue, embedText, embeddingJson);
                return;
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var tx = connection.BeginTransaction();
            try
            {
                using (var del = new SQLiteCommand(
                    "DELETE FROM topology_parts WHERE document_name = @document_name COLLATE NOCASE",
                    connection,
                    tx))
                {
                    del.Parameters.AddWithValue("@document_name", documentName);
                    del.ExecuteNonQuery();
                }

                string sql = @"
                    INSERT INTO topology_parts (document_name, file_path, doc_type, label_category, label_value, embed_text, embedding_json, created_at, updated_at)
                    VALUES (@document_name, @file_path, @doc_type, @label_category, @label_value, @embed_text, @embedding_json, datetime('now','localtime'), datetime('now','localtime'));";
                using var cmd = new SQLiteCommand(sql, connection, tx);
                cmd.Parameters.AddWithValue("@document_name", documentName);
                cmd.Parameters.AddWithValue("@file_path", filePath);
                cmd.Parameters.AddWithValue("@doc_type", docType);
                cmd.Parameters.AddWithValue("@label_category", labelCategory?.Trim() ?? string.Empty);
                cmd.Parameters.AddWithValue("@label_value", labelValue?.Trim() ?? string.Empty);
                cmd.Parameters.AddWithValue("@embed_text", embedText);
                cmd.Parameters.AddWithValue("@embedding_json", (object?)embeddingJson ?? DBNull.Value);
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        public bool TryGetLabelValueByDocumentName(
            string documentName,
            string? labelCategory,
            out string outLabelCategory,
            out string outLabelValue)
        {
            outLabelCategory = string.Empty;
            outLabelValue = string.Empty;
            if (string.IsNullOrWhiteSpace(documentName))
            {
                return false;
            }

            if (_useRemote)
            {
                return TryGetLabelByDocumentNameRemote(documentName, labelCategory, out outLabelCategory, out outLabelValue);
            }

            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = string.IsNullOrWhiteSpace(labelCategory)
                ? "SELECT label_category, label_value FROM topology_parts WHERE document_name = @n COLLATE NOCASE LIMIT 1"
                : "SELECT label_category, label_value FROM topology_parts WHERE document_name = @n COLLATE NOCASE AND label_category = @c LIMIT 1";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            if (!string.IsNullOrWhiteSpace(labelCategory))
            {
                cmd.Parameters.AddWithValue("@c", labelCategory.Trim());
            }

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                outLabelCategory = reader["label_category"]?.ToString()?.Trim() ?? string.Empty;
                outLabelValue = reader["label_value"]?.ToString()?.Trim() ?? string.Empty;
                return true;
            }

            return false;
        }

        public bool ExistsByDocumentName(string? documentName)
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
                "SELECT 1 FROM topology_parts WHERE document_name = @n COLLATE NOCASE LIMIT 1",
                connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            return cmd.ExecuteScalar() != null;
        }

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
                "DELETE FROM topology_parts WHERE document_name = @n COLLATE NOCASE",
                connection);
            cmd.Parameters.AddWithValue("@n", documentName.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }

        public List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByLiteralName(
            string normalizedQuery,
            int topK)
        {
            if (_useRemote)
            {
                return SearchByLiteralNameRemote(normalizedQuery, topK);
            }

            var scored = new List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)>();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT document_name, file_path, doc_type, label_category, label_value, embed_text FROM topology_parts",
                connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string documentName = reader.GetString(0);
                string embedText = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
                string candidate = TopologyPartVectorStore.NormalizeEmbeddingText(
                    !string.IsNullOrWhiteSpace(embedText) ? embedText : documentName);
                double score = PaintedPartVectorDatabase.LiteralNameSimilarity(normalizedQuery, candidate);
                if (score <= 0)
                {
                    continue;
                }

                scored.Add((
                    documentName,
                    reader.GetString(1),
                    reader["label_category"]?.ToString()?.Trim() ?? string.Empty,
                    reader["label_value"]?.ToString()?.Trim() ?? string.Empty,
                    reader.GetString(2),
                    score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.DocumentName, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(1, topK))
                .ToList();
        }

        public List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByDocumentNameKeyword(
            string keyword,
            int topK)
        {
            if (_useRemote)
            {
                return SearchByDocumentNameKeywordRemote(keyword, topK);
            }

            var result = new List<(string, string, string, string, string, double)>();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            string sql = @"
                SELECT document_name, file_path, doc_type, label_category, label_value
                FROM topology_parts
                WHERE embed_text LIKE @kw
                ORDER BY updated_at DESC
                LIMIT @limit;";
            using var cmd = new SQLiteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@kw", $"%{keyword}%");
            cmd.Parameters.AddWithValue("@limit", Math.Max(1, topK));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader["label_category"]?.ToString()?.Trim() ?? string.Empty,
                    reader["label_value"]?.ToString()?.Trim() ?? string.Empty,
                    reader.GetString(2),
                    1.0));
            }

            return result;
        }

        public List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByEmbedding(
            float[] query,
            int topK)
        {
            if (_useRemote)
            {
                return SearchByEmbeddingRemote(query, topK);
            }

            var scored = new List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)>();
            using var connection = new SQLiteConnection(_connectionString);
            connection.Open();
            using var cmd = new SQLiteCommand(
                "SELECT document_name, file_path, doc_type, label_category, label_value, embedding_json FROM topology_parts WHERE embedding_json IS NOT NULL",
                connection);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string? json = reader.IsDBNull(5) ? null : reader.GetString(5);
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

                double score = PaintedPartVectorDatabase.CosineSimilarity(query, vec);
                scored.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader["label_category"]?.ToString()?.Trim() ?? string.Empty,
                    reader["label_value"]?.ToString()?.Trim() ?? string.Empty,
                    reader.GetString(2),
                    score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .Take(Math.Max(1, topK))
                .ToList();
        }

        private void UpsertRemote(
            string documentName,
            string filePath,
            string docType,
            string labelCategory,
            string labelValue,
            string embedText,
            string? embeddingJson)
        {
            if (_remote == null)
            {
                return;
            }

            _remote.DeleteWhere(RemoteTableName, "document_name", documentName.Trim(), 10);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var columns = new List<string>
            {
                "document_name", "file_path", "doc_type", "label_category", "label_value", "embed_text", "embedding_json", "created_at", "updated_at"
            };
            var row = new Dictionary<string, object?>
            {
                ["document_name"] = documentName.Trim(),
                ["file_path"] = filePath,
                ["doc_type"] = docType,
                ["label_category"] = labelCategory?.Trim() ?? string.Empty,
                ["label_value"] = labelValue?.Trim() ?? string.Empty,
                ["embed_text"] = embedText,
                ["embedding_json"] = embeddingJson,
                ["created_at"] = now,
                ["updated_at"] = now
            };
            _remote.InsertBatch(RemoteTableName, columns, new List<Dictionary<string, object?>> { row });
        }

        private bool TryGetLabelByDocumentNameRemote(
            string documentName,
            string? labelCategory,
            out string outLabelCategory,
            out string outLabelValue)
        {
            outLabelCategory = string.Empty;
            outLabelValue = string.Empty;
            if (_remote == null)
            {
                return false;
            }

            JArray? rows = _remote.SelectWhere(RemoteTableName, "document_name", documentName.Trim(), 1);
            if (rows == null || rows.Count == 0)
            {
                return false;
            }

            JObject o = (JObject)rows[0];
            if (!string.IsNullOrWhiteSpace(labelCategory)
                && !string.Equals(o["label_category"]?.Value<string>()?.Trim() ?? string.Empty, labelCategory.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            outLabelCategory = o["label_category"]?.Value<string>()?.Trim() ?? string.Empty;
            outLabelValue = o["label_value"]?.Value<string>()?.Trim() ?? string.Empty;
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

        private List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByDocumentNameKeywordRemote(
            string keyword,
            int topK)
        {
            var result = new List<(string, string, string, string, string, double)>();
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
            var matched = new List<(string DocumentName, string FilePath, string DocType, string LabelCategory, string LabelValue, string UpdatedAt)>();
            foreach (JToken token in rows)
            {
                if (token is not JObject o)
                {
                    continue;
                }

                string? embed = o["embed_text"]?.Value<string>()?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(embed) && embed.Contains(kw))
                {
                    matched.Add((
                        o["document_name"]?.Value<string>() ?? "",
                        o["file_path"]?.Value<string>() ?? "",
                        o["doc_type"]?.Value<string>() ?? "",
                        o["label_category"]?.Value<string>() ?? "",
                        o["label_value"]?.Value<string>() ?? "",
                        o["updated_at"]?.Value<string>() ?? ""));
                }
            }

            int safeTop = Math.Max(1, topK);
            return matched
                .OrderByDescending(x => x.UpdatedAt)
                .Take(safeTop)
                .Select(x => (x.DocumentName, x.FilePath, x.LabelCategory, x.LabelValue, x.DocType, 1.0))
                .ToList();
        }

        private List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByLiteralNameRemote(
            string normalizedQuery,
            int topK)
        {
            var scored = new List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)>();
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

                string documentName = o["document_name"]?.Value<string>() ?? "";
                string embedText = o["embed_text"]?.Value<string>() ?? "";
                string candidate = TopologyPartVectorStore.NormalizeEmbeddingText(
                    !string.IsNullOrWhiteSpace(embedText) ? embedText : documentName);
                double score = PaintedPartVectorDatabase.LiteralNameSimilarity(normalizedQuery, candidate);
                if (score <= 0)
                {
                    continue;
                }

                scored.Add((
                    documentName,
                    o["file_path"]?.Value<string>() ?? "",
                    o["label_category"]?.Value<string>() ?? "",
                    o["label_value"]?.Value<string>() ?? "",
                    o["doc_type"]?.Value<string>() ?? "",
                    score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.DocumentName, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(1, topK))
                .ToList();
        }

        /// <summary>兼容旧调用：远程检索改为字面相似度（不再走 embedding vector_search）。</summary>
        public List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByQueryTextRemote(
            string queryText,
            int topK)
        {
            return SearchByLiteralNameRemote(queryText, topK);
        }

        private List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)> SearchByEmbeddingRemote(
            float[] query,
            int topK)
        {
            var scored = new List<(string DocumentName, string FilePath, string LabelCategory, string LabelValue, string DocType, double Score)>();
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

                double score = PaintedPartVectorDatabase.CosineSimilarity(query, vec);
                scored.Add((
                    o["document_name"]?.Value<string>() ?? "",
                    o["file_path"]?.Value<string>() ?? "",
                    o["label_category"]?.Value<string>() ?? "",
                    o["label_value"]?.Value<string>() ?? "",
                    o["doc_type"]?.Value<string>() ?? "",
                    score));
            }

            return scored
                .OrderByDescending(x => x.Score)
                .Take(Math.Max(1, topK))
                .ToList();
        }
    }
}
