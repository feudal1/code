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

        private static readonly object CoreSlotLock = new();
        private static readonly Dictionary<Assembly, string> CoreSlotByAssembly = new();

        /// <summary>Connect 时登记本 core 程序集 → slot 目录（勿依赖可被新 core 覆盖的 static PluginRootDirectory）。</summary>
        public static void RegisterCoreSlot(Assembly coreAssembly, string slotDirectory)
        {
            if (coreAssembly == null || string.IsNullOrWhiteSpace(slotDirectory))
            {
                return;
            }

            lock (CoreSlotLock)
            {
                CoreSlotByAssembly[coreAssembly] = slotDirectory;
            }
        }

        public static bool TryGetCoreSlot(Assembly coreAssembly, out string slotDirectory)
        {
            slotDirectory = "";
            if (coreAssembly == null)
            {
                return false;
            }

            lock (CoreSlotLock)
            {
                return CoreSlotByAssembly.TryGetValue(coreAssembly, out slotDirectory!);
            }
        }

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

        /// <summary>热重载 Connect 时跳过欢迎 ShowDialog（由 Loader.ConsumeSkipWelcomeOnce 驱动）。</summary>
        public static bool ConsumeSkipWelcomeOnce()
        {
            if (!TryGetLoaderControllerType(out Type? controllerType, out _))
            {
                return false;
            }

            MethodInfo? method = controllerType.GetMethod(
                "ConsumeSkipWelcomeOnce",
                BindingFlags.Public | BindingFlags.Static);
            if (method == null)
            {
                return false;
            }

            try
            {
                return method.Invoke(null, null) is true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ConsumeSkipWelcomeOnce: {ex.Message}");
                return false;
            }
        }

        /// <summary>对比实例 slot 与 core/active.txt，判断当前回调是否落在旧 core。</summary>
        public static bool IsRunningStaleCoreSlot(AddinStudy? host, out string detail)
        {
            detail = "";
            string? pluginDir = ResolveHostSlotDirectory(host);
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

        /// <summary>若 host 落在旧 slot 则热重载；返回是否应改由 activeHost 继续执行。</summary>
        public static bool TryReloadIfStaleHost(AddinStudy? host, out AddinStudy? activeHost, out string message)
        {
            return TryReloadIfStaleHost(host, out activeHost, out message, out _);
        }

        /// <summary>若 host 落在旧 slot 则热重载；reloadSucceeded 表示热重载是否成功（非 stale 时为 true）。</summary>
        public static bool TryReloadIfStaleHost(
            AddinStudy? host,
            out AddinStudy? activeHost,
            out string message,
            out bool reloadSucceeded)
        {
            activeHost = host;
            message = "";
            reloadSucceeded = true;
            if (host == null || !IsRunningStaleCoreSlot(host, out string staleDetail))
            {
                return false;
            }

            Debug.WriteLine($"[PluginHotReload] 检测到旧 core slot，触发热重载…{Environment.NewLine}{staleDetail}");
            reloadSucceeded = TryRequestHotReload(out message);
            if (!reloadSucceeded)
            {
                message = string.IsNullOrWhiteSpace(message)
                    ? $"热重载失败，仍运行旧 slot。{Environment.NewLine}{staleDetail}"
                    : $"{message}{Environment.NewLine}{staleDetail}";
                return true;
            }

            activeHost = ResolveActiveCoreHost() ?? host;
            Debug.WriteLine($"[PluginHotReload] 热重载完成: {message}");
            return true;
        }

        /// <summary>
        /// 跨已加载 core 程序集查找与 core/active.txt 匹配的 sw_plugin 程序集。
        /// 热重载后 AppDomain 内可能并存多个 sw_plugin，不可用 <c>is AddinStudy</c>（跨 Load 非同一类型）。
        /// </summary>
        public static Assembly? ResolveActiveCoreAssembly()
        {
            Assembly? fromLoader = TryResolveLoaderConnectedCoreAssembly();
            if (fromLoader != null)
            {
                return fromLoader;
            }

            string? activeSlot = TryReadActiveSlotId(out _);
            Assembly? fallback = null;
            int connectedCount = 0;

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Type? addinType = asm.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
                if (addinType?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) == null)
                {
                    continue;
                }

                connectedCount++;
                if (string.IsNullOrWhiteSpace(activeSlot))
                {
                    return asm;
                }

                if (TryResolveCoreSlotDirectory(asm, addinType, out string? slotDir) &&
                    SlotDirectoryMatchesActiveSlot(slotDir, activeSlot))
                {
                    return asm;
                }

                fallback ??= asm;
            }

            if (fallback != null && (string.IsNullOrWhiteSpace(activeSlot) || connectedCount == 1))
            {
                return fallback;
            }

            return null;
        }

        /// <summary>
        /// 跨已加载 core 程序集查找当前活动 AddinStudy（仅当与调用方处于同一 sw_plugin 程序集时返回强类型）。
        /// 热重载后旧 slot 的 static Current 已为 null，不可读调用方程序集内的 AddinStudy.Current。
        /// </summary>
        public static AddinStudy? ResolveActiveCoreHost()
        {
            Assembly? asm = ResolveActiveCoreAssembly();
            if (asm == null || asm != typeof(AddinStudy).Assembly)
            {
                return null;
            }

            return asm.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false)
                ?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)
                ?.GetValue(null) as AddinStudy;
        }

        private static string? TryReadActiveSlotId(out string? coreRoot)
        {
            coreRoot = null;
            string? fromLoader = TryReadActiveSlotIdFromLoader(out coreRoot);
            if (!string.IsNullOrWhiteSpace(fromLoader))
            {
                return fromLoader;
            }

            string? pluginDir = ResolveSlotDirectoryFromAssembly(typeof(PluginHotReload).Assembly);
            if (string.IsNullOrWhiteSpace(pluginDir))
            {
                return null;
            }

            coreRoot = Path.GetDirectoryName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(coreRoot))
            {
                return null;
            }

            string activeFile = Path.Combine(coreRoot, "active.txt");
            if (!File.Exists(activeFile))
            {
                return null;
            }

            string activeSlot = File.ReadAllText(activeFile).Trim();
            return string.IsNullOrWhiteSpace(activeSlot) ? null : activeSlot;
        }

        private static string? TryReadActiveSlotIdFromLoader(out string? coreRoot)
        {
            coreRoot = null;
            if (!TryGetLoaderControllerType(out Type? controllerType, out _))
            {
                return null;
            }

            PropertyInfo? activeProp = controllerType.GetProperty(
                "ActiveSlotId",
                BindingFlags.Public | BindingFlags.Static);
            string? activeSlot = activeProp?.GetValue(null)?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(activeSlot))
            {
                return null;
            }

            PropertyInfo? coreRootProp = controllerType.GetProperty(
                "CoreRootDirectory",
                BindingFlags.Public | BindingFlags.Static);
            coreRoot = coreRootProp?.GetValue(null)?.ToString();
            return activeSlot;
        }

        private static Assembly? TryResolveLoaderConnectedCoreAssembly()
        {
            object? current = TryGetLoaderConnectedCoreInstance();
            return current?.GetType().Assembly;
        }

        private static object? TryGetLoaderConnectedCoreInstance()
        {
            if (!TryGetLoaderControllerType(out Type? controllerType, out _))
            {
                return null;
            }

            PropertyInfo? instanceProp = controllerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
            object? controller = instanceProp?.GetValue(null);
            if (controller == null)
            {
                return null;
            }

            PropertyInfo? addinProp = controllerType.GetProperty(
                "ConnectedCoreAddin",
                BindingFlags.Public | BindingFlags.Instance);
            return addinProp?.GetValue(controller);
        }

        /// <summary>若 slot 过期则触发热重载（含右键菜单重新注册）。</summary>
        public static bool TryEnsureActiveCoreLoaded(out string message)
        {
            if (!IsRunningStaleCoreSlot(AddinStudy.Current, out _))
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
            object? current = TryGetLoaderConnectedCoreInstance();
            Assembly? activeAssembly = current?.GetType().Assembly ?? ResolveActiveCoreAssembly();
            if (activeAssembly == null)
            {
                errorMessage = "热重载后无活动 core 实例（请重启 SolidWorks 或重新勾选插件）";
                return false;
            }

            try
            {
                Type? addinType = activeAssembly.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
                current ??= addinType?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (current == null)
                {
                    errorMessage = "热重载后无活动 core 实例（ConnectToSW 未完成）";
                    return false;
                }

                MethodInfo? executeMethod = addinType?.GetMethod(
                    "ExecuteCommandByName",
                    BindingFlags.Instance | BindingFlags.Public,
                    binder: null,
                    types: new[] { typeof(string), typeof(CommandSource?) },
                    modifiers: null);
                if (executeMethod == null)
                {
                    errorMessage = "未找到 ExecuteCommandByName";
                    return false;
                }

                if (executeMethod.Invoke(current, new object?[] { commandName, CommandSource.ContextMenu }) is true)
                {
                    return true;
                }

                errorMessage = $"未找到或执行失败: {commandName}";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.InnerException?.Message ?? ex.Message;
                return false;
            }
        }

        /// <summary>core/active.txt 指向的 slot 目录（折弯图、欢迎页构建时间等制品统一写/读此路径）。</summary>
        public static bool TryGetActiveSlotDirectory(out string slotDirectory)
        {
            slotDirectory = "";
            string? activeSlot = TryReadActiveSlotId(out string? coreRoot);
            if (string.IsNullOrWhiteSpace(activeSlot) || string.IsNullOrWhiteSpace(coreRoot))
            {
                return false;
            }

            string dir = Path.Combine(coreRoot, activeSlot);
            if (!Directory.Exists(dir))
            {
                return false;
            }

            slotDirectory = dir;
            return true;
        }

        private static bool SlotDirectoryMatchesActiveSlot(string? slotDirectory, string activeSlot)
        {
            if (string.IsNullOrWhiteSpace(slotDirectory) || string.IsNullOrWhiteSpace(activeSlot))
            {
                return false;
            }

            string runningSlot = Path.GetFileName(
                slotDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.Equals(activeSlot, runningSlot, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryResolveCoreSlotDirectory(Assembly asm, Type addinType, out string? slotDirectory)
        {
            slotDirectory = null;
            if (TryInvokeTryGetCoreSlot(asm, out string? registered))
            {
                slotDirectory = registered;
                return true;
            }

            object? current = addinType.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (current == null)
            {
                return false;
            }

            PropertyInfo? instanceProp = addinType.GetProperty(
                "InstanceSlotDirectory",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (instanceProp?.GetValue(current) is string instanceSlot && !string.IsNullOrWhiteSpace(instanceSlot))
            {
                slotDirectory = instanceSlot;
                return true;
            }

            PropertyInfo? rootProp = addinType.GetProperty(
                "PluginRootDirectory",
                BindingFlags.Static | BindingFlags.Public);
            if (rootProp?.GetValue(null) is string root && !string.IsNullOrWhiteSpace(root))
            {
                slotDirectory = root;
                return true;
            }

            return false;
        }

        private static bool TryInvokeTryGetCoreSlot(Assembly asm, out string? slotDirectory)
        {
            slotDirectory = null;
            Type? hotReloadType = asm.GetType("SolidWorksAddinStudy.Services.PluginHotReload", throwOnError: false);
            MethodInfo? method = hotReloadType?.GetMethod("TryGetCoreSlot", BindingFlags.Public | BindingFlags.Static);
            if (method == null)
            {
                return false;
            }

            object?[] args = { asm, null };
            if (method.Invoke(null, args) is true && args[1] is string dir && !string.IsNullOrWhiteSpace(dir))
            {
                slotDirectory = dir;
                return true;
            }

            return false;
        }

        private static string? ResolveHostSlotDirectory(AddinStudy? host)
        {
            if (host != null)
            {
                var hostAsm = host.GetType().Assembly;
                if (TryGetCoreSlot(hostAsm, out var registered))
                {
                    return registered;
                }

                if (!string.IsNullOrWhiteSpace(host.InstanceSlotDirectory))
                {
                    return host.InstanceSlotDirectory;
                }
            }

            return ResolveSlotDirectoryFromAssembly(typeof(PluginHotReload).Assembly);
        }

        private static string? ResolveSlotDirectoryFromAssembly(Assembly assembly)
        {
            if (TryGetCoreSlot(assembly, out var registered))
            {
                return registered;
            }

            Type? addinType = assembly.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
            if (addinType != null)
            {
                PropertyInfo? prop = addinType.GetProperty(
                    "PluginRootDirectory",
                    BindingFlags.Public | BindingFlags.Static);
                if (prop?.GetValue(null) is string root && !string.IsNullOrWhiteSpace(root))
                {
                    return root;
                }
            }

            string loc = assembly.Location;
            return string.IsNullOrWhiteSpace(loc) ? null : Path.GetDirectoryName(loc);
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
