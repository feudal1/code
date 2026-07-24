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

namespace tools
{
    /// <summary>
    /// InfinityFree PHP API 代理的 C# 客户端。
    /// 支持按条件查询(select_where)、删除(delete_where)、批量插入(insert_batch)等。
    /// 自动处理 InfinityFree JS 挑战(__test cookie)。
    /// </summary>
    public sealed class ApiDbProxyClient : IDisposable
    {
        public const string DefaultBaseUrl = "https://rjbbom.ifree.page/api_db_proxy.php";
        public const string DefaultAuthToken = "sw_sync_2026_8f3a";

        private static readonly Regex ChallengeRegex = new Regex(
            "toNumbers\\(\"([a-f0-9]+)\"\\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly string _baseUrl;
        private readonly string _authToken;
        private readonly HttpClient _httpClient;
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

        public void ExecDdl(string sql)
        {
            var resp = Post(new Dictionary<string, object?>
            {
                ["action"] = "exec_ddl",
                ["sql"] = sql
            });
            if (resp.Value<bool?>("ddl_ok") != true)
            {
                throw new InvalidOperationException("DDL 未成功: " + resp.ToString());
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
                System.Diagnostics.Debug.WriteLine($"[ApiDbProxyClient] challenge warm-up failed: {ex.Message}");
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
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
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
