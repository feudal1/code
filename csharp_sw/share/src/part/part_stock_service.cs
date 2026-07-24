using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace tools
{
    /// <summary>
    /// 零件库存数量：公网 MySQL（经 InfinityFree PHP 代理）为主数据源，本地 JSON 缓存兜底。
    /// 字段、约定、API 行为与 TypeScript 端 <c>partInventoryCloudDb.mjs</c> 完全一致：
    ///   - 表名：<c>part_inventory__part_inventory</c>
    ///   - 唯一键：(part_name, part_type) 联合
    ///   - 字段：part_name, part_type, quantity, note（其余 created_at/updated_at 由 MySQL 自动维护）
    ///   - TS 端 id 格式：<c>{partType}::{partName}</c> 小写（仅 TS 端用；C# 直接走 id 列）
    /// 供右键「修改零件库存数量」、零件 BOM 任务窗格库存列等共用。
    /// </summary>
    public static class PartStockService
    {
        /// <summary>公网 MySQL 中的表名：{库名}__{表名}。</summary>
        public const string RemoteTableName = "part_inventory__part_inventory";

        /// <summary>零件类型选项（与 TS 端 <c>PART_DRAWING_KNOWN_TYPES</c> 对齐：钣金件 / 管件 / 机加件 / 组合件 / 其他 / 外购件）。</summary>
        public static readonly string[] KnownPartTypes =
        {
            "钣金件",
            "管件",
            "机加件",
            "组合件",
            "其他",
            "外购件",
        };

        private const string CacheFileName = "part_inventory_cache.json";
        private const string CacheRootEnvironmentVariable = "SW_DATA_DIR";
        private const string DefaultCacheRoot = @"E:\my_data";

        private static readonly object CacheLock = new object();

        private sealed class StockCacheEntry
        {
            [JsonProperty("part_name")]
            public string PartName { get; set; } = "";

            [JsonProperty("part_type")]
            public string PartType { get; set; } = "";

            [JsonProperty("quantity")]
            public int Quantity { get; set; }

            [JsonProperty("note")]
            public string Note { get; set; } = "";

            [JsonProperty("updated_at")]
            public string UpdatedAt { get; set; } = "";
        }

        private sealed class StockCacheFile
        {
            [JsonProperty("entries")]
            public Dictionary<string, StockCacheEntry> Entries { get; set; } =
                new Dictionary<string, StockCacheEntry>(StringComparer.OrdinalIgnoreCase);
        }

        private static string CacheFilePath
        {
            get
            {
                string? root = Environment.GetEnvironmentVariable(CacheRootEnvironmentVariable)?.Trim();
                if (string.IsNullOrWhiteSpace(root))
                {
                    root = DefaultCacheRoot;
                }

                return Path.Combine(root, CacheFileName);
            }
        }

        /// <summary>构造与 TS 端一致的缓存 key：<c>{partType}::{partName}</c>（小写；与 TS id 字段一致）。</summary>
        public static string BuildCacheKey(string partName, string partType)
        {
            string pn = (partName ?? string.Empty).Trim();
            string pt = string.IsNullOrWhiteSpace(partType) ? "其他" : partType.Trim();
            return $"{pt}::{pn}".ToLowerInvariant();
        }

        /// <summary>把字符串规整为已知类型之一；不在白名单时返回 "其他"。</summary>
        public static string NormalizePartType(string? raw)
        {
            string t = (raw ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(t))
            {
                return "其他";
            }

            foreach (string known in KnownPartTypes)
            {
                if (string.Equals(t, known, StringComparison.OrdinalIgnoreCase))
                {
                    return known;
                }
            }

            return t;
        }

        /// <summary>
        /// 同步读公网库存：按 (partName, partType) 唯一定位；先按 part_name 查多条，客户端按 part_type 过滤。
        /// 找到则 quantity ≥ 0；未找到返回 false。
        /// </summary>
        public static bool TryGetStock(string partName, string partType, out int quantity, out string? note)
        {
            quantity = 0;
            note = string.Empty;

            string trimmedName = (partName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmedName))
            {
                return false;
            }

            string normalizedType = NormalizePartType(partType);

            try
            {
                using (var remote = new ApiDbProxyClient())
                {
                    JArray? rows = remote.SelectWhere(RemoteTableName, "part_name", trimmedName, 10);
                    if (rows != null)
                    {
                        foreach (JToken token in rows)
                        {
                            if (token is not JObject obj)
                            {
                                continue;
                            }

                            JToken? typeToken = obj["part_type"];
                            string rowType = typeToken?.ToString()?.Trim() ?? string.Empty;
                            if (!string.Equals(rowType, normalizedType, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            JToken? qtyToken = obj["quantity"];
                            if (qtyToken != null && int.TryParse(qtyToken.ToString(), out int remoteQty) && remoteQty >= 0)
                            {
                                quantity = remoteQty;
                                JToken? noteToken = obj["note"];
                                note = noteToken?.ToString() ?? string.Empty;
                                UpdateLocalCache(trimmedName, normalizedType, quantity, note ?? string.Empty, source: "remote", persistUpdatedAt: false);
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PartStockService] 公网读取库存失败（回落本地缓存）: {ex.Message}");
            }

            StockCacheEntry? cached = ReadLocalCacheEntry(trimmedName, normalizedType);
            if (cached != null)
            {
                quantity = cached.Quantity;
                note = cached.Note;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 同步写公网：按 (partName, partType) 唯一定位；存在则 UPDATE（按 id 精确更新），否则 INSERT。
        /// 同时更新本地 JSON 缓存（同步持久化）。失败返回 false。
        /// </summary>
        public static bool TrySetStock(
            string partName,
            string partType,
            int quantity,
            string note,
            out string? errorMessage)
        {
            errorMessage = null;

            string trimmedName = (partName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmedName))
            {
                errorMessage = "零件名为空";
                return false;
            }

            if (quantity < 0)
            {
                errorMessage = "库存数量不能为负";
                return false;
            }

            string normalizedType = NormalizePartType(partType);
            string trimmedNote = (note ?? string.Empty).Trim();

            using (var remote = new ApiDbProxyClient())
            {
                JArray? existing = remote.SelectWhere(RemoteTableName, "part_name", trimmedName, 10);
                JObject? targetRow = null;
                if (existing != null)
                {
                    foreach (JToken token in existing)
                    {
                        if (token is not JObject obj)
                        {
                            continue;
                        }

                        JToken? typeToken = obj["part_type"];
                        string rowType = typeToken?.ToString()?.Trim() ?? string.Empty;
                        if (string.Equals(rowType, normalizedType, StringComparison.OrdinalIgnoreCase))
                        {
                            targetRow = obj;
                            break;
                        }
                    }
                }

                if (targetRow != null)
                {
                    JToken? idToken = targetRow["id"];
                    string idString = idToken?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(idString))
                    {
                        errorMessage = "公网已有行缺少 id，无法更新";
                        return false;
                    }

                    var setFields = new Dictionary<string, object?>
                    {
                        ["quantity"] = quantity,
                        ["note"] = trimmedNote,
                    };

                    int updated = remote.UpdateWhere(RemoteTableName, setFields, "id", idString);
                    if (updated <= 0)
                    {
                        errorMessage = $"公网 UPDATE 返回 {updated}";
                        return false;
                    }
                }
                else
                {
                    var insertRow = new Dictionary<string, object?>
                    {
                        ["part_name"] = trimmedName,
                        ["part_type"] = normalizedType,
                        ["quantity"] = quantity,
                        ["note"] = trimmedNote,
                    };
                    int inserted = remote.InsertBatch(
                        RemoteTableName,
                        insertRow.Keys.ToList(),
                        new List<Dictionary<string, object?>> { insertRow });
                    if (inserted <= 0)
                    {
                        errorMessage = $"公网 INSERT 返回 {inserted}";
                        return false;
                    }
                }
            }

            UpdateLocalCache(trimmedName, normalizedType, quantity, trimmedNote, source: "remote_set", persistUpdatedAt: true);
            return true;
        }

        /// <summary>批量读公网库存：按多条 (partName, partType) 查询，返回 key → quantity 字典；公网失败的走本地缓存兜底。</summary>
        public static Dictionary<string, int> ReadStocksForEntries(IEnumerable<(string PartName, string PartType)> entries)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (entries == null)
            {
                return result;
            }

            var groupedByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, type) in entries)
            {
                string trimmedName = (name ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(trimmedName))
                {
                    continue;
                }

                string normalizedType = NormalizePartType(type);
                if (!groupedByName.TryGetValue(trimmedName, out List<string>? list))
                {
                    list = new List<string>();
                    groupedByName[trimmedName] = list;
                }

                if (!list.Contains(normalizedType))
                {
                    list.Add(normalizedType);
                }
            }

            if (groupedByName.Count == 0)
            {
                return result;
            }

            try
            {
                using (var remote = new ApiDbProxyClient())
                {
                    foreach (KeyValuePair<string, List<string>> pair in groupedByName)
                    {
                        JArray? rows = remote.SelectWhere(RemoteTableName, "part_name", pair.Key, 10);
                        if (rows == null)
                        {
                            continue;
                        }

                        foreach (JToken token in rows)
                        {
                            if (token is not JObject obj)
                            {
                                continue;
                            }

                            JToken? typeToken = obj["part_type"];
                            string rowType = NormalizePartType(typeToken?.ToString());
                            if (!pair.Value.Contains(rowType, StringComparer.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            JToken? qtyToken = obj["quantity"];
                            if (qtyToken != null && int.TryParse(qtyToken.ToString(), out int qty) && qty >= 0)
                            {
                                result[BuildCacheKey(pair.Key, rowType)] = qty;
                                JToken? noteToken = obj["note"];
                                string remoteNote = noteToken?.ToString() ?? string.Empty;
                                UpdateLocalCache(pair.Key, rowType, qty, remoteNote, source: "remote", persistUpdatedAt: false);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PartStockService] 公网批量读取库存失败: {ex.Message}");
            }

            foreach (KeyValuePair<string, List<string>> pair in groupedByName)
            {
                foreach (string type in pair.Value)
                {
                    string key = BuildCacheKey(pair.Key, type);
                    if (result.ContainsKey(key))
                    {
                        continue;
                    }

                    StockCacheEntry? cached = ReadLocalCacheEntry(pair.Key, type);
                    if (cached != null)
                    {
                        result[key] = cached.Quantity;
                    }
                }
            }

            return result;
        }

        private static StockCacheEntry? ReadLocalCacheEntry(string partName, string partType)
        {
            string normalizedType = NormalizePartType(partType);
            string key = BuildCacheKey(partName, normalizedType);

            lock (CacheLock)
            {
                try
                {
                    string path = CacheFilePath;
                    if (!File.Exists(path))
                    {
                        return null;
                    }

                    string json = File.ReadAllText(path, Encoding.UTF8);
                    StockCacheFile? file = JsonConvert.DeserializeObject<StockCacheFile>(json);
                    if (file?.Entries == null)
                    {
                        return null;
                    }

                    if (file.Entries.TryGetValue(key, out StockCacheEntry? entry) && entry != null)
                    {
                        return entry;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PartStockService] 本地缓存读取失败: {ex.Message}");
                }
            }

            return null;
        }

        private static void UpdateLocalCache(
            string partName,
            string partType,
            int quantity,
            string note,
            string source,
            bool persistUpdatedAt,
            string? updatedAt = null)
        {
            string normalizedType = NormalizePartType(partType);
            string key = BuildCacheKey(partName, normalizedType);

            lock (CacheLock)
            {
                try
                {
                    string path = CacheFilePath;
                    StockCacheFile file;
                    if (File.Exists(path))
                    {
                        try
                        {
                            string existing = File.ReadAllText(path, Encoding.UTF8);
                            file = JsonConvert.DeserializeObject<StockCacheFile>(existing) ?? new StockCacheFile();
                        }
                        catch
                        {
                            file = new StockCacheFile();
                        }
                    }
                    else
                    {
                        file = new StockCacheFile();
                    }

                    if (file.Entries == null)
                    {
                        file.Entries = new Dictionary<string, StockCacheEntry>(StringComparer.OrdinalIgnoreCase);
                    }

                    file.Entries[key] = new StockCacheEntry
                    {
                        PartName = partName.Trim(),
                        PartType = normalizedType,
                        Quantity = quantity,
                        Note = (note ?? string.Empty).Trim(),
                        UpdatedAt = persistUpdatedAt
                            ? (updatedAt ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
                            : (file.Entries.TryGetValue(key, out StockCacheEntry? prev) && prev != null
                                ? prev.UpdatedAt
                                : (updatedAt ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))),
                    };

                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string serialized = JsonConvert.SerializeObject(file, Formatting.Indented);
                    File.WriteAllText(path, serialized, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PartStockService] 本地缓存写入失败（source={source}）: {ex.Message}");
                }
            }
        }
    }
}
