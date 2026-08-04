using SolidWorks.Interop.swpublished;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace SolidWorksAddinStudy.Loader
{
    /// <summary>Loader 侧：Load(byte[]) 业务 sw_plugin.dll，支持热重载到新 slot（避免 LoadFrom 同 identity 复用旧程序集）。</summary>
    internal sealed class PluginHostController : IDisposable
    {
        private readonly object _sync = new object();
        private FileSystemWatcher? _reloadWatcher;
        private int _reloadPending;
        private object? _swApp;
        private int _cookie;
        private bool _connected;
        private ISwAddin? _coreAddin;
        private Assembly? _coreAssembly;
        private string? _loadedCorePath;
        private string? _loadedCoreDirectory;
        private Control? _uiSyncControl;
        private bool _skipWelcomeOnce;

        public static PluginHostController Instance { get; } = new PluginHostController();

        public bool IsConnected => _connected;

        /// <summary>当前已连接的业务 ISwAddin（热重载后由 core 侧解析活动实例）。</summary>
        public ISwAddin? ConnectedCoreAddin
        {
            get
            {
                lock (_sync)
                {
                    return _connected ? _coreAddin : null;
                }
            }
        }

        public static string? ActiveSlotId => PluginHostPaths.ReadActiveSlotId();

        public static string CoreRootDirectory => PluginHostPaths.CoreRootDirectory;

        public string? LoadedCorePath
        {
            get
            {
                lock (_sync)
                {
                    return _loadedCorePath;
                }
            }
        }

        public void AttachSolidWorks(object swApp, int cookie)
        {
            lock (_sync)
            {
                _swApp = swApp;
                _cookie = cookie;
            }
        }

        /// <summary>
        /// 必须在 SolidWorks 主线程（Loader.ConnectToSW）调用：创建用于把 FSW 热重载切回 UI 线程的 HWND。
        /// 任务窗格 WinForms / CreateTaskpaneView2 不能在 FileSystemWatcher 线程执行，否则 SW 易卡死。
        /// </summary>
        public void EnsureUiSyncControl()
        {
            lock (_sync)
            {
                if (_uiSyncControl != null && !_uiSyncControl.IsDisposed && _uiSyncControl.IsHandleCreated)
                {
                    return;
                }

                try
                {
                    _uiSyncControl?.Dispose();
                }
                catch
                {
                    // ignore
                }

                _uiSyncControl = new Control();
                // 强制在当前（SW 主）线程创建句柄
                _ = _uiSyncControl.Handle;
            }
        }

        /// <summary>热重载 Connect 前设为 true；core 侧读取后清除，用于跳过欢迎 ShowDialog。</summary>
        public static bool ConsumeSkipWelcomeOnce()
        {
            lock (Instance._sync)
            {
                bool skip = Instance._skipWelcomeOnce;
                Instance._skipWelcomeOnce = false;
                return skip;
            }
        }

        public void StartReloadWatcher()
        {
            lock (_sync)
            {
                if (_reloadWatcher != null)
                {
                    return;
                }

                PluginHostPaths.EnsureCoreRoot();
                _reloadWatcher = new FileSystemWatcher(PluginHostPaths.CoreRootDirectory)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true,
                    InternalBufferSize = 64 * 1024,
                };
                _reloadWatcher.Created += OnCoreRootReloadSignal;
                _reloadWatcher.Changed += OnCoreRootReloadSignal;
                _reloadWatcher.Renamed += OnCoreRootReloadSignal;
                _reloadWatcher.Error += OnWatcherError;
            }
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            Debug.WriteLine($"[PluginHost] FSW error: {e.GetException().Message}");
            try { Dispose(); StartReloadWatcher(); }
            catch (Exception ex) { Debug.WriteLine($"[PluginHost] rebuild failed: {ex.Message}"); }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_reloadWatcher != null)
                {
                    _reloadWatcher.EnableRaisingEvents = false;
                    _reloadWatcher.Created -= OnCoreRootReloadSignal;
                    _reloadWatcher.Changed -= OnCoreRootReloadSignal;
                    _reloadWatcher.Dispose();
                    _reloadWatcher = null;
                }

                try
                {
                    _uiSyncControl?.Dispose();
                }
                catch
                {
                    // ignore
                }

                _uiSyncControl = null;
            }
        }

        public bool ConnectCore(out string message)
        {
            lock (_sync)
            {
                return ConnectCoreCore(out message);
            }
        }

        public bool DisconnectCore(out string message)
        {
            lock (_sync)
            {
                message = "ok";
                if (_coreAddin != null && _connected)
                {
                    TryForceStopCoreCommandBridge(_coreAssembly);
                    try
                    {
                        _coreAddin.DisconnectFromSW();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"DisconnectCore 异常: {ex.Message}");
                    }
                }

                _connected = false;
                _coreAddin = null;
                _coreAssembly = null;
                _loadedCorePath = null;
                _loadedCoreDirectory = null;
                return true;
            }
        }

        public bool TryHotReload(out string message)
        {
            lock (_sync)
            {
                string? nextPath = PluginHostPaths.ResolveActiveCoreDllPath();
                if (string.IsNullOrWhiteSpace(nextPath) || !File.Exists(nextPath))
                {
                    message = "未找到可加载的业务插件 DLL（core/active.txt 或 core/sw_plugin.dll）";
                    return false;
                }

                if (_connected &&
                    string.Equals(_loadedCorePath, nextPath, StringComparison.OrdinalIgnoreCase))
                {
                    message = $"当前已是活动 core: {nextPath}";
                    return true;
                }

                string? rollbackPath = _loadedCorePath;
                bool wasConnected = _connected;

                if (_connected)
                {
                    DisconnectCore(out _);
                }

                _skipWelcomeOnce = true;
                if (ConnectCoreCore(nextPath, out message))
                {
                    message = $"热重载完成: {nextPath}";
                    return true;
                }

                _skipWelcomeOnce = false;

                string failDetail = message;
                if (wasConnected &&
                    !string.IsNullOrWhiteSpace(rollbackPath) &&
                    File.Exists(rollbackPath) &&
                    !string.Equals(rollbackPath, nextPath, StringComparison.OrdinalIgnoreCase))
                {
                    _skipWelcomeOnce = true;
                    if (ConnectCoreCore(rollbackPath, out string rollbackMsg))
                    {
                        message =
                            $"热重载到新 core 失败: {failDetail}" +
                            Environment.NewLine +
                            $"已回滚到上一 core: {rollbackPath}";
                        return false;
                    }

                    _skipWelcomeOnce = false;

                    message =
                        $"热重载失败: {failDetail}" +
                        Environment.NewLine +
                        $"回滚也失败: {rollbackMsg}。请重启 SolidWorks。";
                    return false;
                }

                message = $"热重载失败: {failDetail}。请重启 SolidWorks 或重新勾选插件。";
                return false;
            }
        }

        public static bool TryHotReloadStatic(out string message) => Instance.TryHotReload(out message);

        public static bool TryDeployFromBuildOutput(string sourceDirectory, out string message)
        {
            try
            {
                string dllPath = PluginHostPaths.DeploySlotFromDirectory(sourceDirectory, out string slotId);
                PluginHostPaths.TouchReloadRequest();
                message = $"已部署 slot「{slotId}」: {dllPath}";
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        private void OnCoreRootReloadSignal(object sender, FileSystemEventArgs e)
        {
            string name = e.Name ?? "";
            if (name.Length > 0
                && !string.Equals(name, PluginHostPaths.ReloadRequestFileName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, PluginHostPaths.ActiveSlotFileName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            OnReloadSignal(sender, e);
        }

        private void OnReloadSignal(object sender, FileSystemEventArgs e)
        {
            if (Interlocked.Exchange(ref _reloadPending, 1) == 1)
            {
                return;
            }

            void RunReload()
            {
                try
                {
                    Thread.Sleep(120);
                    TryHotReload(out string msg);
                    Debug.WriteLine($"[PluginHost] {msg}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PluginHost] reload.request 处理失败: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _reloadPending, 0);
                }
            }

            Control? ui;
            lock (_sync)
            {
                ui = _uiSyncControl;
            }

            // FileSystemWatcher 在线程池线程回调；任务窗格/WinForms 必须回到 SW 主线程。
            if (ui != null && !ui.IsDisposed && ui.IsHandleCreated && ui.InvokeRequired)
            {
                try
                {
                    ui.BeginInvoke((Action)RunReload);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PluginHost] BeginInvoke 热重载失败，回退当前线程: {ex.Message}");
                }
            }

            RunReload();
        }

        private bool ConnectCoreCore(out string message) =>
            ConnectCoreCore(null, out message);

        private bool ConnectCoreCore(string? explicitCorePath, out string message)
        {
            message = "ok";
            if (_swApp == null)
            {
                message = "SolidWorks 未附加";
                return false;
            }

            string? corePath = string.IsNullOrWhiteSpace(explicitCorePath)
                ? PluginHostPaths.ResolveActiveCoreDllPath()
                : explicitCorePath;
            if (string.IsNullOrWhiteSpace(corePath) || !File.Exists(corePath))
            {
                message = "未找到 core 业务插件 sw_plugin.dll";
                return false;
            }

            try
            {
                string coreDirectory = Path.GetDirectoryName(corePath) ?? PluginHostPaths.CoreRootDirectory;
                EnsureCoreAssemblyResolve(coreDirectory);
                _loadedCorePath = corePath;
                _loadedCoreDirectory = coreDirectory;

                // Load(byte[]) 把 DLL 视为全新动态程序集，绕开 LoadFrom 命中 Default context 旧副本的问题。
                // 副作用：_coreAssembly.Location 为空字符串（动态程序集无路径），后续路径校验走空分支直接跳过；
                // _loadedCorePath 已在 line 271 记下，后续热重载/路径检查均以 _loadedCorePath 为准。
                AssemblyName diskName = AssemblyName.GetAssemblyName(corePath);
                _coreAssembly = Assembly.Load(File.ReadAllBytes(corePath));
                AssemblyName loadedName = _coreAssembly.GetName();
                // 跳过原 Location 路径校验：Load(byte[]) 加载的动态程序集 Location 为空，无法做路径比对。
                // 改用「磁盘 identity（Name/Version） vs 加载 identity」严格比对：版本号不一致即视为缓存命中旧副本。
                if (!AssemblyVersionEquals(loadedName.Version, diskName.Version))
                {
                    message =
                        $"热重载未生效：AppDomain 仍缓存 v{loadedName.Version}，磁盘 v{diskName.Version}。" +
                        "请完全退出 SolidWorks 后重启（Debug 构建已启用 1.0.0.* 自动版本）。";
                    _coreAddin = null;
                    _coreAssembly = null;
                    _loadedCorePath = null;
                    _loadedCoreDirectory = null;
                    _connected = false;
                    return false;
                }
                if (!string.Equals(loadedName.Name, diskName.Name, StringComparison.OrdinalIgnoreCase))
                {
                    message =
                        $"热重载未生效：AppDomain 加载了 v{loadedName.Version} {loadedName.Name}，" +
                        $"磁盘为 v{diskName.Version} {diskName.Name}。请完全退出 SolidWorks 后重启。";
                    _coreAddin = null;
                    _coreAssembly = null;
                    _loadedCorePath = null;
                    _loadedCoreDirectory = null;
                    _connected = false;
                    return false;
                }

                Type? entryType = _coreAssembly.GetType(PluginHostPaths.CoreEntryTypeName, throwOnError: false, ignoreCase: false);
                if (entryType == null)
                {
                    message = $"业务 DLL 中未找到类型 {PluginHostPaths.CoreEntryTypeName}";
                    return false;
                }

                TrySetCorePluginRootDirectory(entryType, _loadedCoreDirectory);

                object? instance = Activator.CreateInstance(entryType);
                if (instance is not ISwAddin addin)
                {
                    message = "业务入口未实现 ISwAddin";
                    return false;
                }

                _coreAddin = addin;

                bool ok = _coreAddin.ConnectToSW(_swApp, _cookie);
                _connected = ok;
                if (ok)
                {
                    TryEnsureCoreCommandBridgeRunning(_coreAssembly);
                }

                message = ok ? $"业务插件已连接: {corePath}" : "业务插件 ConnectToSW 返回 false";
                return ok;
            }
            catch (Exception ex)
            {
                message = $"加载业务插件失败: {ex.Message}";
                Debug.WriteLine(message);
                _coreAddin = null;
                _coreAssembly = null;
                _loadedCorePath = null;
                _loadedCoreDirectory = null;
                _connected = false;
                return false;
            }
        }

        private static void TryForceStopCoreCommandBridge(Assembly? coreAssembly)
        {
            try
            {
                Type? entryType = coreAssembly?.GetType(PluginHostPaths.CoreEntryTypeName, throwOnError: false, ignoreCase: false);
                MethodInfo? method = entryType?.GetMethod(
                    "ForceStopCommandBridgeServer",
                    BindingFlags.Public | BindingFlags.Static);
                method?.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryForceStopCoreCommandBridge: {ex.Message}");
            }
        }

        private static void TryEnsureCoreCommandBridgeRunning(Assembly? coreAssembly)
        {
            try
            {
                Type? entryType = coreAssembly?.GetType(PluginHostPaths.CoreEntryTypeName, throwOnError: false, ignoreCase: false);
                MethodInfo? method = entryType?.GetMethod(
                    "EnsureCommandBridgeRunning",
                    BindingFlags.Public | BindingFlags.Static);
                method?.Invoke(null, null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryEnsureCoreCommandBridgeRunning: {ex.Message}");
            }
        }

        private static bool _coreAssemblyResolveRegistered;
        private static string? _coreDependencyDirectory;

        private static void TrySetCorePluginRootDirectory(Type entryType, string? directory)
        {
            try
            {
                PropertyInfo? prop = entryType.GetProperty(
                    "PluginRootDirectory",
                    BindingFlags.Public | BindingFlags.Static);
                if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string))
                {
                    prop.SetValue(null, directory);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置 PluginRootDirectory 失败: {ex.Message}");
            }
        }

        private static void EnsureCoreAssemblyResolve(string dependencyDirectory)
        {
            _coreDependencyDirectory = dependencyDirectory;
            if (_coreAssemblyResolveRegistered)
            {
                return;
            }

            _coreAssemblyResolveRegistered = true;
            AppDomain.CurrentDomain.AssemblyResolve += OnCoreDependencyAssemblyResolve;
        }

        private static bool AssemblyVersionEquals(Version? a, Version? b)
        {
            if (a == null || b == null)
            {
                return false;
            }

            return a.Major == b.Major
                && a.Minor == b.Minor
                && a.Build == b.Build
                && a.Revision == b.Revision;
        }

        private static Assembly? OnCoreDependencyAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            try
            {
                var requested = new AssemblyName(args.Name);
                string? simpleName = requested.Name;
                if (string.IsNullOrEmpty(simpleName) || string.IsNullOrEmpty(_coreDependencyDirectory))
                {
                    return null;
                }

                string dllPath = Path.Combine(_coreDependencyDirectory, simpleName + ".dll");
                if (!File.Exists(dllPath))
                {
                    return null;
                }

                return Assembly.LoadFrom(dllPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Core AssemblyResolve 失败 ({args.Name}): {ex.Message}");
                return null;
            }
        }
    }
}
