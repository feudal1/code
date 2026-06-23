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
            Assembly? loaderAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, LoaderAssemblyName, StringComparison.OrdinalIgnoreCase));
            if (loaderAssembly == null)
            {
                message = "当前未使用 Loader 壳（仍为旧版单 DLL 模式）；请用 reload-sw-plugin.ps1 手动重载或迁移到 sw_plugin_loader。";
                return false;
            }

            Type? controllerType = loaderAssembly.GetType(ControllerTypeName, throwOnError: false, ignoreCase: false);
            if (controllerType == null)
            {
                message = $"Loader 中未找到 {ControllerTypeName}";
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
            Type? controllerType = loaderAssembly.GetType(ControllerTypeName, throwOnError: false, ignoreCase: false);
            if (controllerType == null)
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
