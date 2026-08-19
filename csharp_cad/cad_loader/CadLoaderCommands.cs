using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadContracts;
using System;

namespace cad_loader;

/// <summary>
/// 固定命令集合（注册在壳上；AutoCAD 只在程序集加载时注册 [CommandMethod]，
/// 动态 Load(byte[]) 的核心不注册命令，因此所有命令都经由这里转发到核心）。
/// </summary>
public static class CadLoaderCommands
{
    private static Editor? ActiveEditor => Application.DocumentManager?.MdiActiveDocument?.Editor;

    private static ICadPluginCore? RequireCore()
    {
        ICadPluginCore? core = CadCoreHostController.Instance.Core;
        if (core == null)
        {
            ActiveEditor?.WriteMessage("\n[CadLoader] 业务核心未加载，请先部署 core 槽并重试（或执行 CAD_HOTRELOAD）。\n");
        }
        return core;
    }

    private static void ForwardInteractive(string commandName)
    {
        ICadPluginCore? core = RequireCore();
        if (core == null)
        {
            return;
        }

        CadLog.Trace($"[Cmd] 命令 {commandName} 已转发到业务核心");
        try
        {
            core.RunInteractiveCommand(commandName);
        }
        catch (System.Exception ex)
        {
            CadLog.Trace($"[Cmd] 命令 {commandName} 执行异常: {ex.Message}");
            ActiveEditor?.WriteMessage($"\n[CadLoader] 命令 {commandName} 执行异常: {ex.Message}\n");
        }
    }

    [CommandMethod("HELLO")]
    public static void HelloCommand() => ForwardInteractive("HELLO");

    [CommandMethod("mergedwg")]
    public static void MergeDwgCommand() => ForwardInteractive("MERGEDWG");

    [CommandMethod("COPYFILE")]
    public static void CopyFileCommand() => ForwardInteractive("COPYFILE");

    [CommandMethod("ADD_CNC_TEXT")]
    public static void AddCncTextCommand() => ForwardInteractive("ADD_CNC_TEXT");

    [CommandMethod("WL_LEARN_CURRENT")]
    public static void WlLearnCurrentCommand() => ForwardInteractive("WL_LEARN_CURRENT");

    [CommandMethod("WL_RECOMMEND_CURRENT")]
    public static void WlRecommendCurrentCommand() => ForwardInteractive("WL_RECOMMEND_CURRENT");

    [CommandMethod("WL_APPLY_SUGGESTIONS")]
    public static void WlApplySuggestionsCommand() => ForwardInteractive("WL_APPLY_SUGGESTIONS");

    [CommandMethod("WL_EVAL_CURRENT")]
    public static void WlEvalCurrentCommand() => ForwardInteractive("WL_EVAL_CURRENT");

    [CommandMethod("OBB_ANNOTATE", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public static void ObbAnnotateCommand() => ForwardInteractive("OBB_ANNOTATE");

    [CommandMethod("READ_SELECTED_GEOMETRY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public static void ReadSelectedGeometryCommand()
    {
        // 桥的挂起请求由核心在命令线程构造结果后完成
        CadCommandBridge.CompleteReadSelectedGeometryCommand();
    }

    /// <summary>手动触发热重载（通常无需手动：编译后 deploy 脚本会自动写 reload.request）。</summary>
    [CommandMethod("CAD_HOTRELOAD")]
    public static void HotReloadCommand()
    {
        bool ok = CadCoreHostController.TryHotReloadStatic(out string message);
        CadLog.Trace($"[Cmd] 热重载{(ok ? "完成" : "失败")}: {message}");
        ActiveEditor?.WriteMessage($"\n[CadLoader] 热重载{(ok ? "完成" : "失败")}: {message}\n");
    }

    /// <summary>查看当前核心信息。</summary>
    [CommandMethod("CAD_CORE_INFO")]
    public static void CoreInfoCommand()
    {
        ActiveEditor?.WriteMessage($"\n[CadLoader] {CadCoreHostController.Instance.GetPluginHostInfo()}\n");
    }

    /// <summary>查看命令桥状态。</summary>
    [CommandMethod("CAD_BRIDGE_STATUS")]
    public static void BridgeStatusCommand()
    {
        ActiveEditor?.WriteMessage($"\n[CadLoader] {CadCommandBridge.GetStatusText()}\n");
    }
}
