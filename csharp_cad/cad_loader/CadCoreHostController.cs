using CadContracts;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;

namespace cad_loader;

/// <summary>
/// Loader 侧：Load(byte[]) 业务 cad_plugin.dll，支持热重载到新 slot。
/// 与 SW 插件相同的机制：Load(byte[]) 把 DLL 视为全新动态程序集，绕开 LoadFrom
/// 命中 Default context 旧副本的问题；配合 Debug 构建的 1.0.0.* 自动 Revision
/// 保证 identity 每次编译都不同。
/// </summary>
internal sealed class CadCoreHostController : IDisposable
{
    private readonly object _sync = new();
    private FileSystemWatcher? _reloadWatcher;
    private int _reloadPending;

    private ICadPluginCore? _core;
    private Assembly? _coreAssembly;
    private string? _loadedCorePath;
    private string? _loadedCoreDirectory;

    public static CadCoreHostController Instance { get; } = new CadCoreHostController();

    public ICadPluginCore? Core
    {
        get
        {
            lock (_sync)
            {
                return _core;
            }
        }
    }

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

    public void StartReloadWatcher()
    {
        lock (_sync)
        {
            if (_reloadWatcher != null)
            {
                return;
            }

            CadHostPaths.EnsureCoreRoot();
            _reloadWatcher = new FileSystemWatcher(CadHostPaths.CoreRootDirectory)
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
        CadLog.Trace($"[CadLoader] FSW error: {e.GetException().Message}");
        Debug.WriteLine($"[CadLoader] FSW error: {e.GetException().Message}");
        try
        {
            Dispose();
            StartReloadWatcher();
        }
        catch (Exception ex)
        {
            CadLog.Trace($"[CadLoader] FSW rebuild failed: {ex.Message}");
            Debug.WriteLine($"[CadLoader] FSW rebuild failed: {ex.Message}");
        }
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
        }
    }

    /// <summary>首次加载（AutoCAD 主线程调用）。</summary>
    public bool LoadCoreInitial(out string message)
    {
        lock (_sync)
        {
            return ConnectCoreCore(out message);
        }
    }

    public bool TryHotReload(out string message)
    {
        lock (_sync)
        {
            string? nextPath = CadHostPaths.ResolveActiveCoreDllPath();
            if (string.IsNullOrWhiteSpace(nextPath) || !File.Exists(nextPath))
            {
                message = "未找到可加载的业务核心 DLL（core/active.txt 或 core/cad_plugin.dll）";
                return false;
            }

            if (_core != null
                && string.Equals(_loadedCorePath, nextPath, StringComparison.OrdinalIgnoreCase))
            {
                message = $"当前已是活动 core: {nextPath}";
                return true;
            }

            if (!ConnectCoreCore(nextPath, out message))
            {
                // 加载新 core 失败时保留旧 core 继续工作（不回滚逻辑，因为旧 core 未被 Terminate）
                return false;
            }

            message = $"热重载完成: {nextPath}";
            return true;
        }
    }

    public static bool TryHotReloadStatic(out string message) => Instance.TryHotReload(out message);

    public string GetPluginHostInfo()
    {
        lock (_sync)
        {
            if (_core == null)
            {
                return "未加载业务核心（请先构建 cad_plugin 并部署 core 槽，或重启 AutoCAD）";
            }

            return $"cad_loader -> core: {_core.CoreName} v{_core.Version} @ {_loadedCorePath}";
        }
    }

    private void OnCoreRootReloadSignal(object sender, FileSystemEventArgs e)
    {
        string name = e.Name ?? "";
        if (name.Length > 0
            && !string.Equals(name, CadHostPaths.ReloadRequestFileName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, CadHostPaths.ActiveSlotFileName, StringComparison.OrdinalIgnoreCase))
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
                CadLog.Trace($"[CadLoader] {msg}");
                Debug.WriteLine($"[CadLoader] {msg}");
            }
            catch (Exception ex)
            {
                CadLog.Trace($"[CadLoader] reload.request 处理失败: {ex.Message}");
                Debug.WriteLine($"[CadLoader] reload.request 处理失败: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _reloadPending, 0);
            }
        }

        // FileSystemWatcher 在线程池线程回调；AutoCAD API 必须在主线程使用 → 走 Application.Idle。
        if (Application.DocumentManager != null)
        {
            try
            {
                var done = new ManualResetEventSlim(false);
                Exception? marshalError = null;

                void IdleHandler(object? s, EventArgs args)
                {
                    Application.Idle -= IdleHandler;
                    try
                    {
                        RunReload();
                    }
                    catch (Exception ex)
                    {
                        marshalError = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                }

                Application.Idle += IdleHandler;
                if (!done.Wait(TimeSpan.FromSeconds(30)))
                {
                    Application.Idle -= IdleHandler;
                    Interlocked.Exchange(ref _reloadPending, 0);
                }
                return;
            }
            catch (Exception ex)
            {
                CadLog.Trace($"[CadLoader] Idle 调度热重载失败，回退当前线程: {ex.Message}");
                Debug.WriteLine($"[CadLoader] Idle 调度热重载失败，回退当前线程: {ex.Message}");
            }
        }

        RunReload();
    }

    private bool ConnectCoreCore(out string message) =>
        ConnectCoreCore(null, out message);

    private bool ConnectCoreCore(string? explicitCorePath, out string message)
    {
        message = "ok";
        string? corePath = string.IsNullOrWhiteSpace(explicitCorePath)
            ? CadHostPaths.ResolveActiveCoreDllPath()
            : explicitCorePath;
        if (string.IsNullOrWhiteSpace(corePath) || !File.Exists(corePath))
        {
            message = "未找到 core 业务插件 cad_plugin.dll（先 dotnet build cad_plugin -c Debug）";
            return false;
        }

        try
        {
            string coreDirectory = Path.GetDirectoryName(corePath) ?? CadHostPaths.CoreRootDirectory;
            EnsureCoreAssemblyResolve(coreDirectory);

            // Load(byte[]) 把 DLL 视为全新动态程序集；版本不一致即视为 AppDomain 缓存命中旧副本。
            AssemblyName diskName = AssemblyName.GetAssemblyName(corePath);
            Assembly loaded = Assembly.Load(File.ReadAllBytes(corePath));
            AssemblyName loadedName = loaded.GetName();
            if (!AssemblyVersionEquals(loadedName.Version, diskName.Version))
            {
                message =
                    $"热重载未生效：AppDomain 仍缓存 v{loadedName.Version}，磁盘 v{diskName.Version}。" +
                    "请完全退出 AutoCAD 后重启（Debug 构建已启用 1.0.0.* 自动版本）。";
                return false;
            }
            if (!string.Equals(loadedName.Name, diskName.Name, StringComparison.OrdinalIgnoreCase))
            {
                message =
                    $"热重载未生效：AppDomain 加载了 v{loadedName.Version} {loadedName.Name}，" +
                    $"磁盘为 v{diskName.Version} {diskName.Name}。请完全退出 AutoCAD 后重启。";
                return false;
            }

            Type? entryType = loaded.GetType(CadHostPaths.CoreEntryTypeName, throwOnError: false, ignoreCase: false);
            if (entryType == null)
            {
                message = $"业务 DLL 中未找到类型 {CadHostPaths.CoreEntryTypeName}";
                return false;
            }

            if (Activator.CreateInstance(entryType) is not ICadPluginCore nextCore)
            {
                message = "业务入口未实现 ICadPluginCore";
                return false;
            }

            ICadPluginCore? oldCore = null;
            lock (_sync)
            {
                oldCore = _core;
                _core = nextCore;
                _coreAssembly = loaded;
                _loadedCorePath = corePath;
                _loadedCoreDirectory = coreDirectory;
            }

            // 新核心就位后再卸载旧核心（新核心 Initialize 失败则回滚）
            try
            {
                nextCore.Initialize(coreDirectory);
                oldCore?.Terminate();
            }
            catch (Exception ex)
            {
                lock (_sync)
                {
                    _core = oldCore;
                    _coreAssembly = null;
                    _loadedCorePath = null;
                    _loadedCoreDirectory = null;
                }
                message = $"业务核心 Initialize 失败，已回滚: {ex.Message}";
                return false;
            }

            message = $"业务核心已加载: {corePath} (v{nextCore.Version})";
            return true;
        }
        catch (Exception ex)
        {
            message = $"加载业务核心失败: {ex.Message}";
            CadLog.Trace($"[CadLoader] {message}");
            Debug.WriteLine(message);
            _core = null;
            _coreAssembly = null;
            _loadedCorePath = null;
            _loadedCoreDirectory = null;
            return false;
        }
    }

    private static bool _coreAssemblyResolveRegistered;
    private static string? _coreDependencyDirectory;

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
            CadLog.Trace($"Core AssemblyResolve 失败 ({args.Name}): {ex.Message}");
            Debug.WriteLine($"Core AssemblyResolve 失败 ({args.Name}): {ex.Message}");
            return null;
        }
    }
}
