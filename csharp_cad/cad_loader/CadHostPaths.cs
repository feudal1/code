using System;
using System.IO;
using System.Linq;

namespace cad_loader;

/// <summary>业务核心（cad_plugin.dll）在磁盘上的 slot 布局：core/{slotId}/*.dll（对齐 SW 插件）。</summary>
internal static class CadHostPaths
{
    public const string CoreFolderName = "core";
    public const string ActiveSlotFileName = "active.txt";
    public const string ReloadRequestFileName = "reload.request";
    public const string CoreAssemblySimpleName = "cad_plugin";
    public const string CoreEntryTypeName = "cad_plugin.PluginCore";

    public static string LoaderDirectory =>
        Path.GetDirectoryName(typeof(CadHostPaths).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;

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
}
