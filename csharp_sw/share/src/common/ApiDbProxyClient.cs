using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorksAddinStudy.Services;

namespace tools
{
    /// <summary>
    /// InfinityFree PHP API 代理的 C# 客户端。
    /// 支持按条件查询(select_where)、删除(delete_where)、批量插入(insert_batch)等。
    /// 自动处理 InfinityFree JS 挑战(__test cookie)。
    /// </summary>
    public sealed class ApiDbProxyClient : IDisposable
    {
        /// <summary>仅当显式设置 SW_API_BASE_URL / 允许直连回退时使用；默认不再打 InfinityFree。</summary>
        public const string DefaultBaseUrl = "";
        public const string DefaultAuthToken = "sw_sync_2026_8f3a";
        /// <summary>本机 chat-proxy（Node）转发端点：拓扑/向量等表在此落本机 SQLite；跨机经 FRP→vite→本地址。</summary>
        public const string DefaultLocalForwardUrl = "http://127.0.0.1:8787/api/db-proxy-forward";

        private static readonly Regex ChallengeRegex = new Regex(
            "toNumbers\\(\"([a-f0-9]+)\"\\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly string _baseUrl;
        private readonly string _authToken;
        private readonly string? _localForwardUrl;
        private readonly bool _allowDirectFallback;
        private readonly HttpClient _httpClient;
        private static readonly HttpClient LocalForwardHttpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        private readonly CookieContainer _cookieContainer;
        private bool _challengeCookieSet;

        public ApiDbProxyClient(string? baseUrl = null, string? authToken = null)
        {
            _baseUrl = baseUrl
                ?? Environment.GetEnvironmentVariable("SW_API_BASE_URL")?.Trim()
                ?? DefaultBaseUrl;
            _authToken = authToken
                ?? Environment.GetEnvironmentVariable("SW_API_AUTH_TOKEN")?.Trim()
                ?? DefaultAuthToken;

            // 所有数据库请求强制走本地 chat-proxy (127.0.0.1:8787 /api/db-proxy-forward) 转发，
            // 不再允许任何直连公网的回退路径。
            _localForwardUrl = Environment.GetEnvironmentVariable("SW_DB_PROXY_FORWARD_URL")?.Trim() is string fw && fw.Length > 0
                ? fw
                : DefaultLocalForwardUrl;
            _allowDirectFallback = false;

            // net48 下默认 TLS 协议可能不包含 TLS1.2，显式指定以避免 HTTPS 请求失败
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 20);

            _cookieContainer = new CookieContainer();
            var handler = new HttpClientHandler { CookieContainer = _cookieContainer };
            _httpClient = new HttpClient(handler);
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36");
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/html, */*");
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("X-Auth-Token", _authToken);
            _httpClient.Timeout = TimeSpan.FromMinutes(5);
        }

        public void Dispose()
        {
            _httpClient.Dispose();
        }

        public bool Ping()
        {
            try
            {
                var resp = Post(new Dictionary<string, object?> { ["action"] = "ping" });
                return resp.Value<bool>("ok");
            }
            catch
            {
                return false;
            }
        }

        public JArray? SelectWhere(string table, string column, string value, int limit = 100)
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "select_where",
                ["table"] = table,
                ["column"] = column,
                ["value"] = value,
                ["limit"] = Math.Max(1, Math.Min(limit, 50000))
            });
            return resp["rows"] as JArray;
        }

        public int UpdateWhere(string table, Dictionary<string, object?> set, string whereColumn, string whereValue)
        {
            if (set == null || set.Count == 0)
            {
                return 0;
            }

            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "update_where",
                ["table"] = table,
                ["set"] = set,
                ["where_column"] = whereColumn,
                ["where_value"] = whereValue
            });
            return resp.Value<int?>("updated") ?? 0;
        }

        public int DeleteWhere(string table, string column, string value, int limit = 1000)
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "delete_where",
                ["table"] = table,
                ["column"] = column,
                ["value"] = value,
                ["limit"] = Math.Max(1, Math.Min(limit, 50000))
            });
            return resp.Value<int?>("deleted") ?? 0;
        }

        public int InsertBatch(string table, IReadOnlyList<string> columns, IReadOnlyList<Dictionary<string, object?>> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return 0;
            }

            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "insert_batch",
                ["table"] = table,
                ["columns"] = columns,
                ["rows"] = rows
            });
            return resp.Value<int?>("inserted") ?? 0;
        }

        private static IEnumerable<string> NormalizeRemoteDdl(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                yield break;
            }

            string trimmed = sql.Trim();
            if (Regex.IsMatch(trimmed, @"^\s*CREATE\s+TABLE\b", RegexOptions.IgnoreCase))
            {
                foreach (var s in NormalizeCreateTable(trimmed))
                {
                    yield return s;
                }
                yield break;
            }
            if (Regex.IsMatch(trimmed, @"^\s*CREATE\s+(?:UNIQUE\s+)?INDEX\b", RegexOptions.IgnoreCase))
            {
                foreach (var s in NormalizeCreateIndex(trimmed))
                {
                    yield return s;
                }
                yield break;
            }
            if (Regex.IsMatch(trimmed, @"^\s*ALTER\s+TABLE\b", RegexOptions.IgnoreCase))
            {
                yield return NormalizeAlterTable(trimmed);
                yield break;
            }
            yield return trimmed;
        }

        private static IEnumerable<string> NormalizeCreateTable(string sql)
        {
            var tableMatch = Regex.Match(sql, @"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?([^\s\(]+)", RegexOptions.IgnoreCase);
            if (!tableMatch.Success)
            {
                yield return sql;
                yield break;
            }
            string tableName = tableMatch.Groups[1].Value;

            int open = sql.IndexOf('(');
            int close = sql.LastIndexOf(')');
            if (open < 0 || close < 0 || close < open)
            {
                yield return sql;
                yield break;
            }

            string before = sql.Substring(0, open + 1);
            string body = sql.Substring(open + 1, close - open - 1);
            string after = sql.Substring(close);

            var lines = body.Split(new[] { '\n' }, StringSplitOptions.None);
            var indexedCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var indexRegex = new Regex(@"^\s*(?:UNIQUE|KEY|INDEX)(?:\s+\w+)?\s*\((.*)\)", RegexOptions.IgnoreCase);
            foreach (var l in lines)
            {
                var m = indexRegex.Match(l);
                if (m.Success)
                {
                    foreach (var token in m.Groups[1].Value.Split(','))
                    {
                        var col = Regex.Replace(token.Trim(), @"\s*\(\d+\)\s*$", "").Trim();
                        if (!string.IsNullOrEmpty(col))
                        {
                            indexedCols.Add(col);
                        }
                    }
                }
            }

            var normalizedLines = new List<string>();
            var indexedStringCols = new List<string>();
            foreach (var l in lines)
            {
                var colMatch = Regex.Match(l, @"^\s*([a-zA-Z_][a-zA-Z0-9_]*)", RegexOptions.IgnoreCase);
                if (colMatch.Success && Regex.IsMatch(l, @"\bTEXT\b"))
                {
                    string colName = colMatch.Groups[1].Value;
                    bool isIndexed = indexedCols.Contains(colName);
                    bool hasDefault = l.IndexOf("DEFAULT", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isIndexed || hasDefault)
                    {
                        normalizedLines.Add(Regex.Replace(l, @"\bTEXT\b", "VARCHAR(500)"));
                        if (isIndexed)
                        {
                            indexedStringCols.Add(colName);
                        }
                    }
                    else
                    {
                        normalizedLines.Add(Regex.Replace(l, @"\bTEXT\b", "LONGTEXT"));
                    }
                }
                else
                {
                    normalizedLines.Add(l);
                }
            }

            string normalizedBody = string.Join("\n", normalizedLines).Replace("(255)", "(191)");
            string afterNorm = Regex.Replace(after, @"^\s*(\))\s*(;)", "$1 ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci$2");
            yield return before + normalizedBody + afterNorm;

            foreach (var col in indexedStringCols)
            {
                yield return $"ALTER TABLE {tableName} MODIFY {col} VARCHAR(500);";
            }
        }

        private static IEnumerable<string> NormalizeCreateIndex(string sql)
        {
            var m = Regex.Match(
                sql,
                @"^\s*CREATE\s+(?:UNIQUE\s+)?INDEX\s+(?:IF\s+NOT\s+EXISTS\s+)?([^\s\(]+)\s+ON\s+([^\s\(]+)\s*\((.*)\)\s*;",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!m.Success)
            {
                yield return sql;
                yield break;
            }

            string tableName = m.Groups[2].Value;
            string colsGroup = m.Groups[3].Value;
            var columns = colsGroup
                .Split(',')
                .Select(t => t.Trim())
                .Select(t => Regex.Replace(t, @"\s*\(\d+\)\s*$", "").Trim())
                .Where(t => !string.IsNullOrEmpty(t));

            foreach (var col in columns)
            {
                if (!IsKnownIntegerColumn(col))
                {
                    yield return $"ALTER TABLE {tableName} MODIFY {col} VARCHAR(500);";
                }
            }

            yield return sql.Replace("(255)", "(191)");
        }

        private static string NormalizeAlterTable(string sql)
        {
            return Regex.Replace(sql, @"\bTEXT\b", "VARCHAR(500)");
        }

        private static bool IsKnownIntegerColumn(string col)
        {
            if (string.IsNullOrWhiteSpace(col))
            {
                return false;
            }
            return Regex.IsMatch(col.Trim(), @"^(?:id|.*_id|.*_index|.*_count|.*_mm|.*_area|area|enabled|iteration|quantity|row_index|face_index|confidence|is_.*|part_count|face_count|wl_iteration|surface_area|thickness_mm|export_id|assembly_part_id)$", RegexOptions.IgnoreCase);
        }

        public void ExecDdl(string sql)
        {
            foreach (var stmt in NormalizeRemoteDdl(sql))
            {
                if (string.IsNullOrWhiteSpace(stmt))
                {
                    continue;
                }

                var resp = Post(new Dictionary<string, object?>
                {
                    ["action"] = "exec_ddl",
                    ["sql"] = stmt
                });
                if (resp.Value<bool?>("ddl_ok") != true)
                {
                    throw new InvalidOperationException("DDL 未成功: " + stmt + " -> " + resp.ToString());
                }
            }
        }

        public JArray? SelectAll(string table, IReadOnlyList<string>? columns = null, IReadOnlyList<string>? computed = null)
        {
            var body = new Dictionary<string, object?>
            {
                ["action"] = "select_all",
                ["table"] = table
            };
            if (columns != null && columns.Count > 0)
            {
                body["columns"] = columns;
            }
            if (computed != null && computed.Count > 0)
            {
                body["computed"] = computed;
            }
            var resp = Post(body);
            return resp["rows"] as JArray;
        }

        public JArray? VectorSearch(string table, string query, int topK = 5, string? docType = null)
        {
            var body = new Dictionary<string, object?>
            {
                ["action"] = "vector_search",
                ["table"] = table,
                ["query"] = query,
                ["topK"] = topK
            };
            if (!string.IsNullOrEmpty(docType))
            {
                body["docType"] = docType;
            }
            var resp = Post(body);
            if (resp["debug"] != null)
            {
                Console.WriteLine("[ApiDbProxyClient.VectorSearch] " + resp["debug"]);
            }
            return resp["rows"] as JArray;
        }

        public int DeleteAll(string table)
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "delete_all",
                ["table"] = table
            });
            return resp.Value<bool?>("deleted") == true ? 1 : 0;
        }

        public IReadOnlyList<string> ListTables()
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "list_tables"
            });
            var tables = resp["tables"] as JArray;
            return tables?.Select(t => t.ToString()).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList() ?? new List<string>();
        }

        public (int RowCount, IReadOnlyList<(string Name, string Type)> Columns) TableInfo(string table)
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "table_info",
                ["table"] = table
            });
            int rowCount = resp.Value<int?>("row_count") ?? 0;
            var columns = resp["columns"] as JArray;
            var list = columns?.Select(c => (
                Name: c["name"]?.ToString() ?? "",
                Type: c["type"]?.ToString() ?? "")).ToList()
                ?? new List<(string, string)>();
            return (rowCount, list);
        }

        private JObject Post(Dictionary<string, object?> body)
        {
            // 插件/同步场景多为同步调用，包一层 Task.Run 避免在 UI 线程死锁
            return Task.Run(() => PostAsync(body)).GetAwaiter().GetResult();
        }

        private async Task<JObject> PostAsync(Dictionary<string, object?> body)
        {
            string action = body.TryGetValue("action", out object? actionObj) ? actionObj?.ToString() ?? "" : "";

            if (!string.IsNullOrEmpty(_localForwardUrl))
            {
                try
                {
                    return await PostViaLocalForwardAsync(body, _localForwardUrl!).ConfigureAwait(false);
                }
                catch (Exception forwardEx)
                {
                    if (!_allowDirectFallback)
                    {
                        throw new InvalidOperationException(
                            $"本机 chat-proxy 转发失败（{_localForwardUrl}）。请确认 chat-proxy 已启动，或设置环境变量 SW_DB_PROXY_FALLBACK_DIRECT=1 使用直连回退。",
                            forwardEx);
                    }

                    PluginRuntimeLog.WriteLine(
                        $"[ApiDbProxyClient] 本机 chat-proxy 转发失败（action={action} url={_localForwardUrl}），回退直连: {FlattenExceptionMessage(forwardEx)}");
                }
            }

            try
            {
                return await PostDirectAsync(body).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                string detail = FlattenExceptionMessage(ex);
                PluginRuntimeLog.WriteLine(
                    $"[ApiDbProxyClient] 请求失败 action={action} url={_baseUrl}: {detail}{Environment.NewLine}{ex}");
                throw new InvalidOperationException($"请求 {_baseUrl} 失败: {detail}", ex);
            }
        }

        /// <summary>优先路径：经本机 chat-proxy（Node 进程，不受 SLDWORKS.exe 防火墙规则限制）中转，由其处理 InfinityFree 挑战后原样返回上游响应。</summary>
        private static async Task<JObject> PostViaLocalForwardAsync(Dictionary<string, object?> body, string forwardUrl)
        {
            var json = JsonConvert.SerializeObject(body);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await LocalForwardHttpClient.PostAsync(forwardUrl, content).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(text))
            {
                return new JObject();
            }

            var result = JObject.Parse(text);
            if (result["error"] != null)
            {
                throw new InvalidOperationException($"API error: {result["error"]}");
            }

            return result;
        }

        /// <summary>回退路径：插件进程直连上游（chat-proxy 未运行或未部署时），保留原有 InfinityFree 挑战解析逻辑。</summary>
        private async Task<JObject> PostDirectAsync(Dictionary<string, object?> body)
        {
            await EnsureChallengeCookieAsync().ConfigureAwait(false);
            var json = JsonConvert.SerializeObject(body);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(_baseUrl, content).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            if (IsChallengeResponse(text))
            {
                var cookieValue = SolveChallenge(text);
                _cookieContainer.SetCookies(new Uri(_baseUrl), $"__test={cookieValue}; path=/");

                using var retryContent = new StringContent(json, Encoding.UTF8, "application/json");
                response = await _httpClient.PostAsync(_baseUrl, retryContent).ConfigureAwait(false);
                text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return new JObject();
            }

            var result = JObject.Parse(text);
            if (result["error"] != null)
            {
                throw new InvalidOperationException($"API error: {result["error"]}");
            }

            return result;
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

        private async Task EnsureChallengeCookieAsync()
        {
            if (_challengeCookieSet)
            {
                return;
            }

            try
            {
                using var response = await _httpClient.GetAsync(_baseUrl).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (IsChallengeResponse(text))
                {
                    var cookieValue = SolveChallenge(text);
                    _cookieContainer.SetCookies(new Uri(_baseUrl), $"__test={cookieValue}; path=/");
                }
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine(
                    $"[ApiDbProxyClient] challenge warm-up failed: {FlattenExceptionMessage(ex)}{Environment.NewLine}{ex}");
            }

            _challengeCookieSet = true;
        }

        private static bool IsChallengeResponse(string text)
        {
            return text.Contains("aes.js") || text.Contains("toNumbers(");
        }

        private static string SolveChallenge(string html)
        {
            var matches = ChallengeRegex.Matches(html);
            if (matches.Count < 3)
            {
                throw new InvalidOperationException("无法解析 InfinityFree JS 挑战");
            }

            byte[] key = HexToBytes(matches[0].Groups[1].Value);
            byte[] iv = HexToBytes(matches[1].Groups[1].Value);
            byte[] data = HexToBytes(matches[2].Groups[1].Value);

            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.None;
                using var decryptor = aes.CreateDecryptor();
                byte[] decrypted = decryptor.TransformFinalBlock(data, 0, data.Length);
                return BytesToHex(decrypted);
            }
        }

        public static string BytesToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                return string.Empty;
            }

            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        public static byte[] HexToBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex))
            {
                return Array.Empty<byte>();
            }

            string h = hex.Length % 2 == 1 ? "0" + hex : hex;
            byte[] bytes = new byte[h.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            }

            return bytes;
        }
    }
}
