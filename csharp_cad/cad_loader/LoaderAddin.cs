using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadContracts;
using System;

namespace cad_loader;

/// <summary>
/// AutoCAD 注册的壳插件入口（注册表 Applications\mycad 指向 cad_loader.dll）。
/// 固定命令集合注册在壳上，业务实现转发到热重载核心 ICadPluginCore。
/// </summary>
public sealed class LoaderAddin : IExtensionApplication
{
    public void Initialize()
    {
        try
        {
            CadLog.TryGetActiveDocumentPath = TryGetActiveDocumentPath;
            CadHostPaths.EnsureCoreRoot();
            CadCoreHostController.Instance.StartReloadWatcher();

            if (!CadCoreHostController.Instance.LoadCoreInitial(out string message))
            {
                CadLog.Trace($"[CadLoader] 首次加载业务核心失败: {message}");
                System.Diagnostics.Debug.WriteLine($"[CadLoader] 首次加载业务核心失败: {message}");
            }
            else
            {
                CadLog.Trace($"[CadLoader] {message}");
                System.Diagnostics.Debug.WriteLine($"[CadLoader] {message}");
            }

            CadCommandBridge.Start();

            Editor? ed = Application.DocumentManager?.MdiActiveDocument?.Editor;
            ed?.WriteMessage("\n========================================\n");
            ed?.WriteMessage("CAD 插件已成功加载 (cad_loader 热重载壳)!\n");
            ed?.WriteMessage("可用命令: HELLO, mergedwg, COPYFILE, ADD_CNC_TEXT, READ_SELECTED_GEOMETRY, WL_*\n");
            ed?.WriteMessage("热重载: CAD_HOTRELOAD（手动）/ 编译后自动部署 core 槽\n");
            ed?.WriteMessage("HTTP 命令桥: http://127.0.0.1:8792/ (MY_C_CAD_BRIDGE_HTTP_PORT 可改端口)\n");
            ed?.WriteMessage("========================================\n");
        }
        catch (System.Exception ex)
        {
            CadLog.Trace($"[CadLoader] Initialize 异常: {ex}");
            System.Diagnostics.Debug.WriteLine($"[CadLoader] Initialize 异常: {ex}");
        }
    }

    private static string? TryGetActiveDocumentPath()
    {
        try
        {
            return Application.DocumentManager?.MdiActiveDocument?.Name;
        }
        catch
        {
            return null;
        }
    }

    public void Terminate()
    {
        try
        {
            CadCommandBridge.Stop();
            CadCoreHostController.Instance.Dispose();
            CadLog.Trace("[CadLoader] 已卸载");
            System.Diagnostics.Debug.WriteLine("[CadLoader] 已卸载");
        }
        catch (System.Exception ex)
        {
            CadLog.Trace($"[CadLoader] Terminate 异常: {ex.Message}");
            System.Diagnostics.Debug.WriteLine($"[CadLoader] Terminate 异常: {ex.Message}");
        }
    }
}
