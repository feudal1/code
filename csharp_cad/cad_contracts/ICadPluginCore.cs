namespace CadContracts;

/// <summary>
/// CAD 插件业务核心接口（热重载契约）。
/// cad_loader（壳，注册进 AutoCAD 的固定程序集）通过 Load(byte[]) 加载实现此接口的
/// cad_plugin.dll，业务核心可在 core\{slot} 槽目录间热切换而不必重启 AutoCAD。
/// </summary>
public interface ICadPluginCore
{
    /// <summary>业务核心名称。</summary>
    string CoreName { get; }

    /// <summary>业务核心版本（Debug 构建随编译自动递增 Revision）。</summary>
    string Version { get; }

    /// <summary>
    /// 核心被加载后调用（loader 主线程）。coreDirectory 为当前槽目录，
    /// 核心的附属数据文件（dwgmaping / type4_deduction_table.json 等）位于该目录。
    /// </summary>
    void Initialize(string coreDirectory);

    /// <summary>核心被替换/卸载前调用。</summary>
    void Terminate();

    /// <summary>
    /// 执行 HTTP 命令桥动作（loader 桥的 execute_command / open_dwg 等转发到这里）。
    /// 必须在 AutoCAD 主线程调用（loader 负责调度）。
    /// 返回 JSON 字符串：{"success":bool,"message":string,...}。
    /// </summary>
    string ExecuteBridgeAction(string action, string argsJson);

    /// <summary>
    /// 执行交互式命令（[CommandMethod] 转发：HELLO / MERGEDWG / COPYFILE / ADD_CNC_TEXT /
    /// READ_SELECTED_GEOMETRY / WL_*）。必须在 AutoCAD 命令线程调用。
    /// </summary>
    void RunInteractiveCommand(string commandName);
}
