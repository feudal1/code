using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SolidWorksAddinStudy.Loader
{
    /// <summary>业务插件（sw_plugin.dll）在磁盘上的 slot 布局：core/{slotId}/*.dll。</summary>
    internal static class PluginHostPaths
    {
        public const string CoreFolderName = "core";
        public const string ActiveSlotFileName = "active.txt";
        public const string ReloadRequestFileName = "reload.request";
        public const string CoreAssemblySimpleName = "sw_plugin";
        public const string CoreEntryTypeName = "SolidWorksAddinStudy.AddinStudy";

        public static string LoaderDirectory =>
            Path.GetDirectoryName(typeof(PluginHostPaths).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;

        public static string CoreRootDirectory => Path.Combine(LoaderDirectory, CoreFolderName);

        public static string ActiveSlotFilePath => Path.Combine(CoreRootDirectory, ActiveSlotFileName);

        public static string ReloadRequestFilePath => Path.Combine(CoreRootDirectory, ReloadRequestFileName);

        public static void EnsureCoreRoot()
        {
            Directory.CreateDirectory(CoreRootDirectory);
        }

        public static string? ReadActiveSlotId()
        {
            try
            {
                if (!File.Exists(ActiveSlotFilePath))
                {
                    return null;
                }

                string text = File.ReadAllText(ActiveSlotFilePath).Trim();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch
            {
                return null;
            }
        }

        public static void WriteActiveSlotId(string slotId)
        {
            EnsureCoreRoot();
            File.WriteAllText(ActiveSlotFilePath, slotId.Trim());
        }

        public static string GetSlotDirectory(string slotId) => Path.Combine(CoreRootDirectory, slotId);

        public static string GetCoreDllPath(string slotId) =>
            Path.Combine(GetSlotDirectory(slotId), CoreAssemblySimpleName + ".dll");

        public static string? ResolveActiveCoreDllPath()
        {
            EnsureCoreRoot();

            string? active = ReadActiveSlotId();
            if (!string.IsNullOrWhiteSpace(active))
            {
                string fromActive = GetCoreDllPath(active);
                if (File.Exists(fromActive))
                {
                    return fromActive;
                }
            }

            string legacy = Path.Combine(CoreRootDirectory, CoreAssemblySimpleName + ".dll");
            if (File.Exists(legacy))
            {
                return legacy;
            }

            if (!Directory.Exists(CoreRootDirectory))
            {
                return null;
            }

            var slots = Directory.GetDirectories(CoreRootDirectory)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n)
                    && !string.Equals(n, ActiveSlotFileName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (string? slot in slots)
            {
                if (string.IsNullOrWhiteSpace(slot))
                {
                    continue;
                }

                string candidate = GetCoreDllPath(slot);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        public static string CreateNewSlotId() => DateTime.Now.ToString("yyyyMMddHHmmssfff");

        public static string DeploySlotFromDirectory(string sourceDirectory, out string slotId)
        {
            if (!Directory.Exists(sourceDirectory))
            {
                throw new DirectoryNotFoundException($"业务插件输出目录不存在: {sourceDirectory}");
            }

            EnsureCoreRoot();
            slotId = CreateNewSlotId();
            string targetDir = GetSlotDirectory(slotId);
            Directory.CreateDirectory(targetDir);

            foreach (string file in Directory.GetFiles(sourceDirectory))
            {
                string name = Path.GetFileName(file);
                if (string.Equals(name, ActiveSlotFileName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, ReloadRequestFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                File.Copy(file, Path.Combine(targetDir, name), overwrite: true);
            }

            WriteActiveSlotId(slotId);
            PruneOldSlots(5);
            return GetCoreDllPath(slotId);
        }

        public static void TouchReloadRequest()
        {
            EnsureCoreRoot();
            File.WriteAllText(ReloadRequestFilePath, DateTime.Now.ToString("O"));
        }

        /// <summary>
        /// 清理旧 slot 目录，保留最近 keepCount 个 + 始终保留 active 指向的那个。
        /// slotId 形如 yyyyMMddHHmmssfff，字典序 == 时间序，可直接 OrderByDescending 排序。
        /// SW 进程若仍持有 dll 句柄，删除可能失败 → 静默跳过，下次热重载再试。
        /// </summary>
        public static int PruneOldSlots(int keepCount = 5)
        {
            EnsureCoreRoot();
            if (keepCount < 1) keepCount = 1;
            if (!Directory.Exists(CoreRootDirectory)) return 0;

            string? activeId = ReadActiveSlotId();

            var slots = Directory.GetDirectories(CoreRootDirectory)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n)
                    && !string.Equals(n, ActiveSlotFileName, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(n, ReloadRequestFileName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in slots.Take(keepCount))
            {
                if (s != null) keep.Add(s);
            }
            if (!string.IsNullOrWhiteSpace(activeId))
            {
                keep.Add(activeId);
            }

            int deleted = 0;
            foreach (var s in slots)
            {
                if (s == null || keep.Contains(s)) continue;
                try
                {
                    Directory.Delete(Path.Combine(CoreRootDirectory, s), recursive: true);
                    deleted++;
                }
                catch
                {
                    // SW 进程可能仍持有 dll 句柄 / 防病毒软件锁文件 → 跳过，下轮再试
                }
            }
            return deleted;
        }
    }
}
