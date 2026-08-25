namespace CadContracts;

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

/// <summary>
/// CAD 插件日志（镜像 CAXA 的写法）：同时写入
///  ① 共享插件日志 %APPDATA%\SolidWorksAddinStudy\plugin_runtime_log.txt（带 [CAD] 标记，
///     与 SolidWorks / CAXA 日志同文件，供「插件日志」页经 GET /api/sw-plugin-log 或文件回退读取）；
///  ② CAD 专属日志 %TEMP%\mycad-bridge.log（「插件日志」页 Electron 版直接读取，与 mycaxa-bridge.log 对应）。
/// 线程安全；写入失败静默忽略（不干扰插件主流程）。
/// </summary>
public static class CadLog
{
    private static readonly object Sync = new object();

    /// <summary>共享插件日志路径（SW / CAXA / CAD 共用）。</summary>
    public static string SharedLogFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SolidWorksAddinStudy",
            "plugin_runtime_log.txt");

    /// <summary>CAD 专属桥日志路径（%TEMP%\mycad-bridge.log）。</summary>
    public static string BridgeLogFilePath =>
        Path.Combine(Path.GetTempPath(), "mycad-bridge.log");

    /// <summary>写一行 CAD 日志（共享日志带 [CAD] 标记，专属日志带时间戳）。</summary>
    public static void Trace(string message, [CallerFilePath] string callerFilePath = "")
    {
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string callerFolder = "";
        try
        {
            callerFolder = Path.GetDirectoryName(callerFilePath ?? "") ?? "";
        }
        catch
        {
            callerFolder = "";
        }

        PluginLogDatabase.Append("CAD", "CAD 日志", $"[{stamp}] {message}", callerFolder);
        AppendLine(SharedLogFilePath, $"[{stamp}] [CAD] {message}");
        AppendLine(BridgeLogFilePath, $"[{stamp}] {message}");
    }

    /// <summary>格式化后写一行。</summary>
    public static void Trace(string format, params object[] args)
    {
        string message;
        try
        {
            message = string.Format(format, args);
        }
        catch (FormatException)
        {
            message = format;
        }

        string callerFolder = "";
        try
        {
            callerFolder = Path.GetDirectoryName(new System.Diagnostics.StackFrame(1, true).GetFileName() ?? "") ?? "";
        }
        catch
        {
            callerFolder = "";
        }

        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        PluginLogDatabase.Append("CAD", "CAD 日志", $"[{stamp}] {message}", callerFolder);
        AppendLine(SharedLogFilePath, $"[{stamp}] [CAD] {message}");
        AppendLine(BridgeLogFilePath, $"[{stamp}] {message}");
    }

    private static void AppendLine(string path, string line)
    {
        try
        {
            lock (Sync)
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using var writer = new StreamWriter(
                    new FileStream(
                        path,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete),
                    new UTF8Encoding(false))
                { AutoFlush = true };
                writer.WriteLine(line);
            }
        }
        catch
        {
            // 日志写入失败不影响插件主流程
        }
    }
}
