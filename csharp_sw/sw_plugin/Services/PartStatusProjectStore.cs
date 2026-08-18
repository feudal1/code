using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 按装配体路径持久化「零件处理状态」任务窗格中的出图状态（项目制）。
    /// </summary>
    public static class PartStatusProjectStore
    {
        private static readonly object FileLock = new object();

        private static string RootDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SolidWorksAddinStudy", "part_status_by_assembly");

        private static string LatestProjectPath => Path.Combine(RootDirectory, "latest_project.json");

        private class PersistedProject
        {
            public string AssemblyPath { get; set; } = string.Empty;
            public Dictionary<string, string> PartDrawnByName { get; set; } =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>键为 <see cref="GetPartMarkKey"/>；值为 true 表示已标记。</summary>
            public Dictionary<string, bool> PartMarks { get; set; } =
                new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            public List<PartStatusInfo> SnapshotParts { get; set; } = new List<PartStatusInfo>();
        }

        private class LatestProjectRef
        {
            public string AssemblyPath { get; set; } = string.Empty;
        }

        private static string GetStoreFilePath(string assemblyFullPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                throw new ArgumentException("装配体路径不能为空", nameof(assemblyFullPath));
            }

            string normalized = assemblyFullPath.Trim();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                string name = BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty) + ".json";
                return Path.Combine(RootDirectory, name);
            }
        }

        private static PersistedProject ReadProject(string assemblyFullPath)
        {
            lock (FileLock)
            {
                string path = GetStoreFilePath(assemblyFullPath);
                if (!File.Exists(path))
                {
                    return new PersistedProject { AssemblyPath = assemblyFullPath.Trim() };
                }

                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    PersistedProject? loaded = JsonConvert.DeserializeObject<PersistedProject>(json);
                    if (loaded?.PartDrawnByName == null)
                    {
                        return new PersistedProject { AssemblyPath = assemblyFullPath.Trim() };
                    }

                    var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, string> kv in loaded.PartDrawnByName)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            normalized[kv.Key] = kv.Value ?? "未出图";
                        }
                    }

                    loaded.PartDrawnByName = normalized;
                    if (loaded.PartMarks == null)
                    {
                        loaded.PartMarks = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    }

                    return loaded;
                }
                catch
                {
                    return new PersistedProject { AssemblyPath = assemblyFullPath.Trim() };
                }
            }
        }

        private static void WriteProject(PersistedProject project, string assemblyFullPath)
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(RootDirectory);
                string path = GetStoreFilePath(assemblyFullPath);
                project.AssemblyPath = assemblyFullPath.Trim();
                string json = JsonConvert.SerializeObject(project, Formatting.Indented);
                File.WriteAllText(path, json, Encoding.UTF8);
                File.WriteAllText(
                    LatestProjectPath,
                    JsonConvert.SerializeObject(new LatestProjectRef { AssemblyPath = project.AssemblyPath }, Formatting.Indented),
                    Encoding.UTF8);
            }
        }

        /// <summary>将已保存的出图状态合并到当前列表（按零件名称匹配）。</summary>
        public static void MergePersistedDrawn(string assemblyFullPath, List<PartStatusInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath) || parts == null || parts.Count == 0)
            {
                return;
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            foreach (PartStatusInfo p in parts)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                {
                    continue;
                }

                // 本次从 BOM 读到的「已出图」优先：不要被项目文件里旧的「未出图」缓存盖掉。
                if (IsDrawnYes(p.IsDrawn))
                {
                    continue;
                }

                // BOM 已标明「未出图」时以 BOM 为准（例如已删除工程图/DWG 后用户在表中改过），不要用磁盘里旧的「已出图」覆盖。
                if (IsDrawnNo(p.IsDrawn))
                {
                    continue;
                }

                if (disk.PartDrawnByName.TryGetValue(p.PartName, out string saved) && !string.IsNullOrWhiteSpace(saved))
                {
                    p.IsDrawn = saved;
                }
            }
        }

        private static bool IsDrawnYes(string? isDrawn)
        {
            return string.Equals((isDrawn ?? string.Empty).Trim(), "已出图", StringComparison.Ordinal);
        }

        private static bool IsDrawnNo(string? isDrawn)
        {
            return string.Equals((isDrawn ?? string.Empty).Trim(), "未出图", StringComparison.Ordinal);
        }

        /// <summary>刷新 BOM 后把已保存的用户标记合并回列表（优先 partPath，其次 partName）。</summary>
        public static void MergePersistedMarks(string assemblyFullPath, List<PartStatusInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath) || parts == null || parts.Count == 0)
            {
                return;
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            if (disk.PartMarks == null || disk.PartMarks.Count == 0)
            {
                return;
            }

            foreach (PartStatusInfo p in parts)
            {
                if (p == null)
                {
                    continue;
                }

                string key = GetPartMarkKey(p.PartPath, p.PartName);
                if (key.Length == 0)
                {
                    continue;
                }

                if (disk.PartMarks.TryGetValue(key, out bool marked) && marked)
                {
                    p.Marked = true;
                }
            }
        }

        /// <summary>
        /// 删除指定装配体持久化的出图状态项目（快照 / 已出图 / 标记），并清理指向它的 latest_project 引用。
        /// 零件出图状态页「清除出图状态」使用：下次刷新该装配体时从零开始，不再恢复旧状态。
        /// </summary>
        public static void ClearProject(string assemblyFullPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return;
            }

            string normalized = assemblyFullPath.Trim();
            lock (FileLock)
            {
                try
                {
                    string path = GetStoreFilePath(normalized);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    if (File.Exists(LatestProjectPath))
                    {
                        try
                        {
                            string json = File.ReadAllText(LatestProjectPath, Encoding.UTF8);
                            LatestProjectRef? dto = JsonConvert.DeserializeObject<LatestProjectRef>(json);
                            if (dto != null
                                && string.Equals(
                                    dto.AssemblyPath?.Trim(),
                                    normalized,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                File.Delete(LatestProjectPath);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"PartStatusProjectStore.ClearProject: 清理 latest_project 失败: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartStatusProjectStore.ClearProject: {ex.Message}");
                }
            }
        }

        /// <summary>保存或清除单个零件的用户标记。</summary>
        public static void SavePartMark(string assemblyFullPath, string partName, string partPath, bool marked)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return;
            }

            string key = GetPartMarkKey(partPath, partName);
            if (key.Length == 0)
            {
                return;
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            if (disk.PartMarks == null)
            {
                disk.PartMarks = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            }

            if (marked)
            {
                disk.PartMarks[key] = true;
            }
            else
            {
                disk.PartMarks.Remove(key);
            }

            WriteProject(disk, assemblyFullPath);
        }

        internal static string GetPartMarkKey(string? partPath, string? partName)
        {
            string pathKey = NormalizePathKey(partPath);
            if (pathKey.Length > 0)
            {
                return "path:" + pathKey;
            }

            string name = (partName ?? string.Empty).Trim();
            return name.Length > 0 ? "name:" + name : string.Empty;
        }

        private static string NormalizePathKey(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path.Trim();
            }
        }

        /// <summary>更新单个零件的出图状态并保存到当前项目文件。</summary>
        public static void SavePartDrawn(string assemblyFullPath, string partName, string isDrawn)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath) || string.IsNullOrWhiteSpace(partName))
            {
                return;
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            disk.PartDrawnByName[partName] = isDrawn ?? "未出图";
            WriteProject(disk, assemblyFullPath);
        }

        /// <summary>保存当前零件状态完整快照（用于重启后直接恢复列表）。</summary>
        public static void SaveSnapshot(string assemblyFullPath, List<PartStatusInfo> parts)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath) || parts == null)
            {
                return;
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            var snapshot = new List<PartStatusInfo>(parts.Count);
            foreach (PartStatusInfo part in parts)
            {
                if (part == null || string.IsNullOrWhiteSpace(part.PartName))
                {
                    continue;
                }

                var cloned = new PartStatusInfo(
                    part.PartName ?? string.Empty,
                    part.PartType ?? string.Empty,
                    part.Dimension ?? string.Empty,
                    part.IsDrawn ?? "未出图",
                    part.Quantity ?? string.Empty,
                    part.PartPath ?? string.Empty,
                    part.Expanded ?? "未展开",
                    part.CheckError ?? string.Empty,
                    part.HasSlddrw ?? "无SLDDRW")
                {
                    Marked = part.Marked
                };
                snapshot.Add(cloned);

                disk.PartDrawnByName[part.PartName] = part.IsDrawn ?? "未出图";
                string markKey = GetPartMarkKey(part.PartPath, part.PartName);
                if (markKey.Length > 0)
                {
                    if (part.Marked)
                    {
                        disk.PartMarks[markKey] = true;
                    }
                    else
                    {
                        disk.PartMarks.Remove(markKey);
                    }
                }
            }

            disk.SnapshotParts = snapshot;
            WriteProject(disk, assemblyFullPath);
        }

        /// <summary>读取指定装配体的列表快照。</summary>
        public static List<PartStatusInfo> LoadSnapshot(string assemblyFullPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return new List<PartStatusInfo>();
            }

            PersistedProject disk = ReadProject(assemblyFullPath);
            return CloneSnapshot(disk.SnapshotParts);
        }

        /// <summary>读取最近一次保存过的列表快照（跨重启恢复使用）。</summary>
        public static bool TryLoadLatestSnapshot(out string assemblyFullPath, out List<PartStatusInfo> parts)
        {
            assemblyFullPath = string.Empty;
            parts = new List<PartStatusInfo>();
            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestProjectPath))
                    {
                        return false;
                    }

                    string json = File.ReadAllText(LatestProjectPath, Encoding.UTF8);
                    LatestProjectRef? dto = JsonConvert.DeserializeObject<LatestProjectRef>(json);
                    string path = dto?.AssemblyPath?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        return false;
                    }

                    PersistedProject disk = ReadProject(path);
                    List<PartStatusInfo> loaded = CloneSnapshot(disk.SnapshotParts);
                    if (loaded.Count == 0)
                    {
                        return false;
                    }

                    assemblyFullPath = path;
                    parts = loaded;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static List<PartStatusInfo> CloneSnapshot(List<PartStatusInfo> source)
        {
            var cloned = new List<PartStatusInfo>();
            if (source == null || source.Count == 0)
            {
                return cloned;
            }

            foreach (PartStatusInfo p in source)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                {
                    continue;
                }

                cloned.Add(new PartStatusInfo(
                    p.PartName ?? string.Empty,
                    p.PartType ?? string.Empty,
                    p.Dimension ?? string.Empty,
                    p.IsDrawn ?? "未出图",
                    p.Quantity ?? string.Empty,
                    p.PartPath ?? string.Empty,
                    p.Expanded ?? "未展开",
                    p.CheckError ?? string.Empty,
                    p.HasSlddrw ?? "无SLDDRW")
                {
                    Marked = p.Marked
                });
            }

            return cloned;
        }
    }
}
