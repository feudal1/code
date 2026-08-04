using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;

namespace tools
{
    /// <summary>
    /// BOM 类别/规格尺寸缓存：按零件文件路径保存上次计算结果，避免每次刷新都重新遍历特征树。
    /// 以文件最后修改时间（UTC）作为失效键；文件被修改后自动重新计算。
    /// </summary>
    public static class BomCategoryCache
    {
        private static readonly string CacheFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SolidWorksAddinStudy",
            "bom_category_cache.json");

        private static readonly ReaderWriterLockSlim Lock = new ReaderWriterLockSlim();
        private static Dictionary<string, BomCategoryCacheEntry>? _memoryCache;
        private static bool _loaded;
        private static bool _dirty;

        public static bool TryGetCached(
            string partPath,
            string configName,
            out string category,
            out string dimension,
            out string unfoldedDimension,
            out double cutListBlankAreaSum,
            out bool hasCutListBlankAreaProp,
            out double sheetMetalThicknessMm,
            out bool isStainlessSheetMetal,
            out string materialDisplay)
        {
            category = string.Empty;
            dimension = string.Empty;
            unfoldedDimension = string.Empty;
            cutListBlankAreaSum = 0;
            hasCutListBlankAreaProp = false;
            sheetMetalThicknessMm = 0;
            isStainlessSheetMetal = false;
            materialDisplay = string.Empty;

            if (!TryNormalizeKey(partPath, configName, out string key, out string normalizedPath))
            {
                return false;
            }

            DateTime currentFileTime = SafeGetLastWriteTimeUtc(normalizedPath);
            if (currentFileTime == DateTime.MinValue)
            {
                return false;
            }

            Dictionary<string, BomCategoryCacheEntry> cache = LoadCache();
            if (!cache.TryGetValue(key, out BomCategoryCacheEntry? entry)
                || entry == null)
            {
                return false;
            }

            if (entry.FileLastWriteUtc != currentFileTime.ToString("O"))
            {
                return false;
            }

            category = entry.Category ?? string.Empty;
            dimension = entry.Dimension ?? string.Empty;
            unfoldedDimension = entry.UnfoldedDimension ?? string.Empty;
            cutListBlankAreaSum = entry.CutListBlankAreaSum;
            hasCutListBlankAreaProp = entry.HasCutListBlankAreaProp;
            sheetMetalThicknessMm = entry.SheetMetalThicknessMm;
            isStainlessSheetMetal = entry.IsStainlessSheetMetal;
            materialDisplay = entry.MaterialDisplay ?? string.Empty;
            return true;
        }

        public static void SetCached(
            string partPath,
            string configName,
            string category,
            string dimension,
            string unfoldedDimension,
            double cutListBlankAreaSum,
            bool hasCutListBlankAreaProp,
            double sheetMetalThicknessMm,
            bool isStainlessSheetMetal,
            string materialDisplay,
            int materialCustomPropertyWrites)
        {
            if (!TryNormalizeKey(partPath, configName, out string key, out string normalizedPath))
            {
                return;
            }

            DateTime currentFileTime = SafeGetLastWriteTimeUtc(normalizedPath);
            if (currentFileTime == DateTime.MinValue)
            {
                return;
            }

            var entry = new BomCategoryCacheEntry
            {
                CacheKey = key,
                PartPath = normalizedPath,
                ConfigurationName = configName ?? string.Empty,
                Category = category,
                Dimension = dimension,
                UnfoldedDimension = unfoldedDimension,
                CutListBlankAreaSum = cutListBlankAreaSum,
                HasCutListBlankAreaProp = hasCutListBlankAreaProp,
                SheetMetalThicknessMm = sheetMetalThicknessMm,
                IsStainlessSheetMetal = isStainlessSheetMetal,
                MaterialDisplay = materialDisplay,
                MaterialCustomPropertyWrites = materialCustomPropertyWrites,
                FileLastWriteUtc = currentFileTime.ToString("O"),
                CacheTimestampUtc = DateTime.UtcNow.ToString("O"),
            };

            Lock.EnterWriteLock();
            try
            {
                Dictionary<string, BomCategoryCacheEntry> cache = LoadCacheUnlocked();
                cache[key] = entry;
                _memoryCache = cache;
                _dirty = true;
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        /// <summary>将内存中的缓存批量写入磁盘；应在 BOM 采集结束后调用一次，避免逐件写文件。</summary>
        public static void Save()
        {
            Lock.EnterWriteLock();
            try
            {
                if (!_dirty || _memoryCache == null)
                {
                    return;
                }

                SaveCacheUnlocked(_memoryCache);
                _dirty = false;
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        /// <summary>清除全部 BOM 类别缓存；可在零件大量修改后手动调用。</summary>
        public static void ClearCache()
        {
            Lock.EnterWriteLock();
            try
            {
                _memoryCache = new Dictionary<string, BomCategoryCacheEntry>(StringComparer.OrdinalIgnoreCase);
                _dirty = true;
                SaveCacheUnlocked(_memoryCache);
                _dirty = false;
                if (File.Exists(CacheFilePath))
                {
                    try
                    {
                        File.Delete(CacheFilePath);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        /// <summary>
        /// 使某零件全部配置的类别缓存失效（改板厚/材质后、文件尚未保存时 FileLastWriteUtc 不变，须主动失效）。
        /// </summary>
        public static void InvalidatePart(string? partPath)
        {
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return;
            }

            string normalized;
            try
            {
                normalized = Path.GetFullPath(partPath.Trim());
            }
            catch
            {
                return;
            }

            Lock.EnterWriteLock();
            try
            {
                Dictionary<string, BomCategoryCacheEntry> cache = LoadCacheUnlocked();
                var keysToRemove = cache.Keys
                    .Where(k =>
                    {
                        if (string.Equals(k, normalized, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        return k.StartsWith(normalized + "|", StringComparison.OrdinalIgnoreCase);
                    })
                    .ToList();
                if (keysToRemove.Count == 0)
                {
                    return;
                }

                foreach (string key in keysToRemove)
                {
                    cache.Remove(key);
                }

                _memoryCache = cache;
                _dirty = true;
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        private static Dictionary<string, BomCategoryCacheEntry> LoadCache()
        {
            Lock.EnterReadLock();
            try
            {
                if (_memoryCache != null)
                {
                    return _memoryCache;
                }

                return LoadCacheUnlocked();
            }
            finally
            {
                Lock.ExitReadLock();
            }
        }

        private static Dictionary<string, BomCategoryCacheEntry> LoadCacheUnlocked()
        {
            if (_memoryCache != null)
            {
                return _memoryCache;
            }

            if (!_loaded && File.Exists(CacheFilePath))
            {
                try
                {
                    string json = File.ReadAllText(CacheFilePath);
                    var entries = JsonConvert.DeserializeObject<List<BomCategoryCacheEntry>>(json);
                    if (entries != null)
                    {
                        // 查找键为 path|config（见 TryNormalizeKey），加载时必须用同一键，否则冷启动全 miss
                        _memoryCache = new Dictionary<string, BomCategoryCacheEntry>(StringComparer.OrdinalIgnoreCase);
                        foreach (BomCategoryCacheEntry? e in entries)
                        {
                            if (e == null || string.IsNullOrWhiteSpace(e.PartPath))
                            {
                                continue;
                            }

                            string key = !string.IsNullOrWhiteSpace(e.CacheKey)
                                ? e.CacheKey!
                                : (string.IsNullOrWhiteSpace(e.ConfigurationName)
                                    ? e.PartPath
                                    : $"{e.PartPath}|{e.ConfigurationName}");
                            _memoryCache[key] = e;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"BomCategoryCache.LoadCache: {ex.Message}");
                }
                finally
                {
                    _loaded = true;
                }
            }

            if (_memoryCache == null)
            {
                _memoryCache = new Dictionary<string, BomCategoryCacheEntry>(StringComparer.OrdinalIgnoreCase);
            }

            return _memoryCache;
        }

        private static bool TryNormalizeKey(string partPath, string? configName, out string key, out string normalizedPath)
        {
            key = string.Empty;
            normalizedPath = string.Empty;

            if (string.IsNullOrWhiteSpace(partPath))
            {
                return false;
            }

            try
            {
                normalizedPath = Path.GetFullPath(partPath.Trim());
            }
            catch
            {
                return false;
            }

            string cfg = (configName ?? string.Empty).Trim();
            key = cfg.Length > 0 ? $"{normalizedPath}|{cfg}" : normalizedPath;
            return true;
        }

        private static void SaveCacheUnlocked(Dictionary<string, BomCategoryCacheEntry> cache)
        {
            try
            {
                string? dir = Path.GetDirectoryName(CacheFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var list = cache.Values.ToList();
                string json = JsonConvert.SerializeObject(list, Formatting.Indented);
                File.WriteAllText(CacheFilePath, json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"BomCategoryCache.SaveCache: {ex.Message}");
            }
        }

        private static DateTime SafeGetLastWriteTimeUtc(string path)
        {
            try
            {
                return File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private class BomCategoryCacheEntry
        {
            public string CacheKey { get; set; } = string.Empty;
            public string PartPath { get; set; } = string.Empty;
            public string ConfigurationName { get; set; } = string.Empty;
            public string Category { get; set; } = string.Empty;
            public string Dimension { get; set; } = string.Empty;
            public string UnfoldedDimension { get; set; } = string.Empty;
            public double CutListBlankAreaSum { get; set; }
            public bool HasCutListBlankAreaProp { get; set; }
            public double SheetMetalThicknessMm { get; set; }
            public bool IsStainlessSheetMetal { get; set; }
            public string MaterialDisplay { get; set; } = string.Empty;
            public int MaterialCustomPropertyWrites { get; set; }
            public string FileLastWriteUtc { get; set; } = string.Empty;
            public string CacheTimestampUtc { get; set; } = string.Empty;
        }
    }
}
