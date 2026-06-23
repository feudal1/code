using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>通过 Loader 壳插件热重载业务 sw_plugin.dll（反射调用 sw_plugin_loader）。</summary>
    internal static class PluginHotReload
    {
        private const string LoaderAssemblyName = "sw_plugin_loader";
        private const string ControllerTypeName = "SolidWorksAddinStudy.Loader.PluginHostController";

        public static bool TryRequestHotReload(out string message)
        {
            if (!TryGetLoaderControllerType(out Type? controllerType, out string fail))
            {
                message = fail;
                return false;
            }

            MethodInfo? reloadMethod = controllerType.GetMethod(
                "TryHotReloadStatic",
                BindingFlags.Public | BindingFlags.Static);
            if (reloadMethod == null)
            {
                message = "Loader 未暴露 TryHotReloadStatic";
                return false;
            }

            object?[] args = { null };
            object? result = reloadMethod.Invoke(null, args);
            message = args[0]?.ToString() ?? "";
            return result is bool ok && ok;
        }

        /// <summary>对比 PluginRootDirectory 与 core/active.txt，判断当前回调是否落在旧 slot。</summary>
        public static bool IsRunningStaleCoreSlot(out string detail)
        {
            detail = "";
            string? pluginDir = ResolveRunningPluginDirectory();
            if (string.IsNullOrWhiteSpace(pluginDir))
            {
                return false;
            }

            string? coreRoot = Path.GetDirectoryName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(coreRoot))
            {
                return false;
            }

            string activeFile = Path.Combine(coreRoot, "active.txt");
            if (!File.Exists(activeFile))
            {
                return false;
            }

            string activeSlot = File.ReadAllText(activeFile).Trim();
            if (string.IsNullOrWhiteSpace(activeSlot))
            {
                return false;
            }

            string runningSlot = Path.GetFileName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(activeSlot, runningSlot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string activeDll = Path.Combine(coreRoot, activeSlot, "sw_plugin.dll");
            detail =
                $"当前运行 core slot「{runningSlot}」，active.txt 指向「{activeSlot}」。" +
                Environment.NewLine +
                $"  运行中: {Path.Combine(pluginDir, "sw_plugin.dll")}" +
                Environment.NewLine +
                $"  应为:   {activeDll}";
            return true;
        }

        /// <summary>若 slot 过期则触发热重载（含右键菜单重新注册）。</summary>
        public static bool TryEnsureActiveCoreLoaded(out string message)
        {
            if (!IsRunningStaleCoreSlot(out _))
            {
                message = "当前 slot 已是最新";
                return true;
            }

            return TryRequestHotReload(out message);
        }

        /// <summary>热重载后把右键命令转发到当前已连接 core 实例执行。</summary>
        public static bool TryExecuteCommandOnActiveCore(string commandName, out string? errorMessage)
        {
            errorMessage = null;
            var current = AddinStudy.Current;
            if (current == null)
            {
                errorMessage = "热重载后无活动 core 实例";
                return false;
            }

            try
            {
                if (current.ExecuteCommandByName(commandName, CommandSource.ContextMenu))
                {
                    return true;
                }

                errorMessage = $"未找到或执行失败: {commandName}";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        private static string? ResolveRunningPluginDirectory()
        {
            if (!string.IsNullOrWhiteSpace(AddinStudy.PluginRootDirectory))
            {
                return AddinStudy.PluginRootDirectory;
            }

            string loc = typeof(AddinStudy).Assembly.Location;
            return string.IsNullOrEmpty(loc) ? null : Path.GetDirectoryName(loc);
        }

        private static bool TryGetLoaderControllerType(out Type controllerType, out string message)
        {
            controllerType = null!;
            message = "";
            Assembly? loaderAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, LoaderAssemblyName, StringComparison.OrdinalIgnoreCase));
            if (loaderAssembly == null)
            {
                message = "当前未使用 Loader 壳（仍为旧版单 DLL 模式）；请用 reload-sw-plugin.ps1 手动重载或迁移到 sw_plugin_loader。";
                return false;
            }

            Type? type = loaderAssembly.GetType(ControllerTypeName, throwOnError: false, ignoreCase: false);
            if (type == null)
            {
                message = $"Loader 中未找到 {ControllerTypeName}";
                return false;
            }

            controllerType = type;
            return true;
        }

        public static bool TryGetHostInfo(out string loaderPath, out string? corePath, out string message)
        {
            loaderPath = "";
            corePath = null;
            message = "";

            Assembly? loaderAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, LoaderAssemblyName, StringComparison.OrdinalIgnoreCase));
            if (loaderAssembly == null)
            {
                message = "legacy-single-dll";
                loaderPath = typeof(AddinStudy).Assembly.Location;
                corePath = loaderPath;
                return false;
            }

            loaderPath = loaderAssembly.Location;
            if (!TryGetLoaderControllerType(out Type? controllerType, out message))
            {
                message = "controller-type-missing";
                return false;
            }

            PropertyInfo? instanceProp = controllerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            object? instance = instanceProp?.GetValue(null);
            PropertyInfo? loadedPathProp = controllerType.GetProperty("LoadedCorePath", BindingFlags.Public | BindingFlags.Instance);
            corePath = loadedPathProp?.GetValue(instance)?.ToString();
            message = "loader";
            return true;
        }

        public static string FormatBuildStamp(string? assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                return "unknown";
            }

            return File.GetLastWriteTime(assemblyPath).ToString("yyyy-MM-dd HH:mm:ss");
        }

        public static string FormatAssemblyVersion(string? assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                return "unknown";
            }

            try
            {
                AssemblyName name = AssemblyName.GetAssemblyName(assemblyPath);
                return name.Version?.ToString() ?? "unknown";
            }
            catch
            {
                return "unknown";
            }
        }

        public static string FormatInformationalVersion(Assembly assembly)
        {
            string? informational = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                return informational.Trim();
            }

            return assembly.GetName().Version?.ToString() ?? "unknown";
        }

        public static string FormatInformationalVersion(string? assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                return "unknown";
            }

            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(assemblyPath);
                if (!string.IsNullOrWhiteSpace(info.ProductVersion))
                {
                    return info.ProductVersion.Trim();
                }

                return FormatAssemblyVersion(assemblyPath);
            }
            catch
            {
                return "unknown";
            }
        }
    }
}
