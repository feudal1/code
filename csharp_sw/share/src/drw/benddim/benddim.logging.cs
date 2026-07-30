using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        static void AddReason(Dictionary<string, int> reasonStats, string reason, string? context = null)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            var key = string.IsNullOrEmpty(context) ? reason : $"{reason} · {context}";
            if (!reasonStats.TryGetValue(key, out var count))
                reasonStats[key] = 1;
            else
                reasonStats[key] = count + 1;
        }
        static string ReasonBaseKey(string fullKey)
        {
            const string sep = " · ";
            int i = fullKey.IndexOf(sep, StringComparison.Ordinal);
            return i < 0 ? fullKey : fullKey.Substring(0, i);
        }
        static string GetBendDimPluginDirectory()
        {
            try
            {
                string? pluginDir = asm2bom.ResolvePluginOutputDirectory();
                if (!string.IsNullOrWhiteSpace(pluginDir))
                {
                    return pluginDir;
                }
            }
            catch
            {
                // ignored
            }

            return string.IsNullOrEmpty(AppContext.BaseDirectory) ? "." : AppContext.BaseDirectory;
        }

        static Assembly? FindSwPluginAssembly()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                catch
                {
                    // ignored
                }
            }

            return null;
        }

        static string? GetInjectedPluginRootDirectory()
        {
            try
            {
                var swPluginAsm = FindSwPluginAssembly();
                if (swPluginAsm != null)
                {
                    var hotReloadType = swPluginAsm.GetType(
                        "SolidWorksAddinStudy.Services.PluginHotReload",
                        throwOnError: false);
                    var tryGetSlot = hotReloadType?.GetMethod(
                        "TryGetCoreSlot",
                        BindingFlags.Public | BindingFlags.Static);
                    if (tryGetSlot != null)
                    {
                        object?[] args = { swPluginAsm, null };
                        if (tryGetSlot.Invoke(null, args) is true &&
                            args[1] is string registered &&
                            !string.IsNullOrWhiteSpace(registered))
                        {
                            return registered;
                        }
                    }

                    var addinType = swPluginAsm.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
                    if (addinType != null)
                    {
                        var currentProp = addinType.GetProperty(
                            "Current",
                            BindingFlags.Public | BindingFlags.Static);
                        var current = currentProp?.GetValue(null);
                        if (current != null)
                        {
                            var instanceProp = addinType.GetProperty(
                                "InstanceSlotDirectory",
                                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            if (instanceProp?.GetValue(current) is string instanceSlot &&
                                !string.IsNullOrWhiteSpace(instanceSlot))
                            {
                                return instanceSlot;
                            }
                        }

                        var prop = addinType.GetProperty(
                            "PluginRootDirectory",
                            BindingFlags.Public | BindingFlags.Static);
                        if (prop?.GetValue(null) is string root && !string.IsNullOrWhiteSpace(root))
                        {
                            return root;
                        }
                    }
                }

                var asm = typeof(benddim).Assembly;
                var addinFromShare = asm.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
                if (addinFromShare != null)
                {
                    var prop = addinFromShare.GetProperty(
                        "PluginRootDirectory",
                        BindingFlags.Public | BindingFlags.Static);
                    return prop?.GetValue(null) as string;
                }
            }
            catch
            {
                // ignored
            }

            return null;
        }

        static bool TryRequestHotReloadViaReflection(out string message)
        {
            message = "";
            try
            {
                var swPluginAsm = FindSwPluginAssembly();
                var hotReloadType = swPluginAsm?.GetType(
                    "SolidWorksAddinStudy.Services.PluginHotReload",
                    throwOnError: false);
                var method = hotReloadType?.GetMethod(
                    "TryRequestHotReload",
                    BindingFlags.Public | BindingFlags.Static);
                if (method == null)
                {
                    message = "未找到 PluginHotReload.TryRequestHotReload";
                    return false;
                }

                object?[] args = { null };
                var ok = method.Invoke(null, args) is true;
                message = args[0]?.ToString() ?? "";
                return ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message = ex.Message;
                return false;
            }
        }

        /// <summary>若当前 benddim 落在旧 core slot，触发热重载并转发到新 core 执行。</summary>
        static bool TryEnsureFreshCoreForBendDim(ISldWorks swApp, ModelDoc2 swModel, View debugView, out string message)
        {
            message = "";
            if (!IsRunningStaleCoreSlot(out string staleDetail))
            {
                return true;
            }

            Console.WriteLine(staleDetail);
            if (!TryRequestHotReloadViaReflection(out message))
            {
                message =
                    "检测到旧 core slot，热重载失败。请运行 launch「SW插件: 桥接触发 reload_plugin」或右键插件菜单后再试。" +
                    System.Environment.NewLine + message;
                Console.WriteLine(message);
                return false;
            }

            Console.WriteLine("[benddim] 热重载: " + message);
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (TryForwardBendDimToActiveCore(swApp, swModel, debugView, out string forwardMsg))
                {
                    Console.WriteLine("[benddim] 已转发到新 core 执行: " + forwardMsg);
                    message = forwardMsg;
                    return false;
                }

                if (attempt < 19)
                {
                    System.Threading.Thread.Sleep(50);
                }
                else if (!string.IsNullOrWhiteSpace(forwardMsg))
                {
                    message =
                        "热重载已执行，但转发到新 core 失败。" +
                        System.Environment.NewLine + forwardMsg +
                        System.Environment.NewLine +
                        "请再点一次「标折弯尺寸」，或执行 reload_plugin / 重启 SolidWorks。";
                    Console.WriteLine(message);
                    return false;
                }
            }

            message =
                "热重载已执行，但转发到新 core 失败。" +
                System.Environment.NewLine +
                "请再点一次「标折弯尺寸」，或执行 reload_plugin / 重启 SolidWorks。";
            Console.WriteLine(message);
            return false;
        }

        static bool TryForwardBendDimToActiveCore(ISldWorks swApp, ModelDoc2 swModel, View debugView, out string message)
        {
            message = "";
            try
            {
                var executingAsm = typeof(benddim).Assembly;
                var swPluginAsm = FindSwPluginAssemblyWithActiveHost();
                if (swPluginAsm == null)
                {
                    message = "未找到已连接的新 core 实例";
                    return false;
                }

                if (ReferenceEquals(swPluginAsm, executingAsm) && IsRunningStaleCoreSlot(out _))
                {
                    message = "转发目标与当前相同，仍为旧 core slot";
                    return false;
                }

                var benddimType = swPluginAsm.GetType("tools.benddim", throwOnError: false);
                var runForView = benddimType?.GetMethod(
                    "runForView",
                    BindingFlags.Public | BindingFlags.Static);
                if (runForView != null && swModel != null && debugView != null)
                {
                    runForView.Invoke(null, new object[] { swApp, swModel, debugView });
                    message = "runForView";
                    return true;
                }

                var hotReloadType = swPluginAsm.GetType(
                    "SolidWorksAddinStudy.Services.PluginHotReload",
                    throwOnError: false);
                var executeMethod = hotReloadType?.GetMethod(
                    "TryExecuteCommandOnActiveCore",
                    BindingFlags.Public | BindingFlags.Static);
                if (executeMethod != null)
                {
                    object?[] args = { "dimension_bends", null };
                    if (executeMethod.Invoke(null, args) is true)
                    {
                        message = "dimension_bends";
                        return true;
                    }

                    message = args[1]?.ToString() ?? "TryExecuteCommandOnActiveCore 失败";
                }

                if (string.IsNullOrWhiteSpace(message))
                {
                    message = "未找到新 core 上的 benddim.runForView";
                }

                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message = ex.Message;
                return false;
            }
        }

        static Assembly? FindSwPluginAssemblyWithActiveHost()
        {
            try
            {
                var swPluginAsm = FindSwPluginAssembly();
                var hotReloadType = swPluginAsm?.GetType(
                    "SolidWorksAddinStudy.Services.PluginHotReload",
                    throwOnError: false);
                var resolveMethod = hotReloadType?.GetMethod(
                    "ResolveActiveCoreAssembly",
                    BindingFlags.Public | BindingFlags.Static);
                if (resolveMethod != null)
                {
                    return resolveMethod.Invoke(null, null) as Assembly;
                }
            }
            catch
            {
                // fall through to legacy scan
            }

            return FindSwPluginAssemblyWithActiveHostLegacy();
        }

        static Assembly? FindSwPluginAssemblyWithActiveHostLegacy()
        {
            string? activeSlot = null;
            string pluginDir = GetBendDimPluginDirectory();
            if (!string.IsNullOrWhiteSpace(pluginDir))
            {
                string? coreRoot = Path.GetDirectoryName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(coreRoot))
                {
                    string activeFile = Path.Combine(coreRoot, "active.txt");
                    if (File.Exists(activeFile))
                    {
                        activeSlot = File.ReadAllText(activeFile).Trim();
                    }
                }
            }

            Assembly? fallback = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var addinType = asm.GetType("SolidWorksAddinStudy.AddinStudy", throwOnError: false);
                if (addinType?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) == null)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(activeSlot))
                {
                    return asm;
                }

                string? slotDir = TryResolveCoreSlotDirectoryViaReflection(asm, addinType);
                if (!string.IsNullOrWhiteSpace(slotDir))
                {
                    string runningSlot = Path.GetFileName(slotDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.Equals(activeSlot, runningSlot, StringComparison.OrdinalIgnoreCase))
                    {
                        return asm;
                    }
                }

                fallback ??= asm;
            }

            return string.IsNullOrWhiteSpace(activeSlot) ? fallback : null;
        }

        static string? TryResolveCoreSlotDirectoryViaReflection(Assembly asm, Type addinType)
        {
            var hotReloadType = asm.GetType("SolidWorksAddinStudy.Services.PluginHotReload", throwOnError: false);
            var tryGetSlot = hotReloadType?.GetMethod("TryGetCoreSlot", BindingFlags.Public | BindingFlags.Static);
            if (tryGetSlot != null)
            {
                object?[] args = { asm, null };
                if (tryGetSlot.Invoke(null, args) is true && args[1] is string registered &&
                    !string.IsNullOrWhiteSpace(registered))
                {
                    return registered;
                }
            }

            object? current = addinType.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (current == null)
            {
                return null;
            }

            var instanceProp = addinType.GetProperty(
                "InstanceSlotDirectory",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (instanceProp?.GetValue(current) is string instanceSlot && !string.IsNullOrWhiteSpace(instanceSlot))
            {
                return instanceSlot;
            }

            var rootProp = addinType.GetProperty("PluginRootDirectory", BindingFlags.Static | BindingFlags.Public);
            if (rootProp?.GetValue(null) is string root && !string.IsNullOrWhiteSpace(root))
            {
                return root;
            }

            return null;
        }

        /// <summary>当前 benddim 所在程序集的 slot 目录（勿用制品/active 目录，避免旧 core 误判为已是最新）。</summary>
        static bool TryGetBendDimExecutingSlotDirectory(out string slotDirectory)
        {
            slotDirectory = "";
            var executingAsm = typeof(benddim).Assembly;
            string? loc = executingAsm.Location;
            if (!string.IsNullOrWhiteSpace(loc))
            {
                string? dir = Path.GetDirectoryName(loc);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    slotDirectory = dir;
                    return true;
                }
            }

            try
            {
                var hotReloadType = executingAsm.GetType(
                    "SolidWorksAddinStudy.Services.PluginHotReload",
                    throwOnError: false);
                var tryGetSlot = hotReloadType?.GetMethod(
                    "TryGetCoreSlot",
                    BindingFlags.Public | BindingFlags.Static);
                if (tryGetSlot != null)
                {
                    object?[] args = { executingAsm, null };
                    if (tryGetSlot.Invoke(null, args) is true &&
                        args[1] is string registered &&
                        !string.IsNullOrWhiteSpace(registered))
                    {
                        slotDirectory = registered;
                        return true;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        /// <summary>
        /// 热重载后 SW 右键菜单/COM 回调可能仍落在旧 core slot；对比 core/active.txt 与<strong>当前执行程序集</strong>所在 slot。
        /// </summary>
        static bool IsRunningStaleCoreSlot(out string detail)
        {
            detail = "";
            if (!TryGetBendDimExecutingSlotDirectory(out string pluginDir) ||
                string.IsNullOrWhiteSpace(pluginDir))
            {
                return false;
            }

            string? coreRoot = Path.GetDirectoryName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(coreRoot))
                return false;

            string activeFile = Path.Combine(coreRoot, "active.txt");
            if (!File.Exists(activeFile))
                return false;

            string activeSlot = File.ReadAllText(activeFile).Trim();
            if (string.IsNullOrWhiteSpace(activeSlot))
                return false;

            string runningSlot = Path.GetFileName(pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(activeSlot, runningSlot, StringComparison.OrdinalIgnoreCase))
                return false;

            string activeDll = Path.Combine(coreRoot, activeSlot, "sw_plugin.dll");
            detail =
                $"[benddim] 当前运行 core slot「{runningSlot}」，但 active.txt 指向「{activeSlot}」。" +
                System.Environment.NewLine +
                $"  运行中: {Path.Combine(pluginDir, "sw_plugin.dll")}" +
                System.Environment.NewLine +
                $"  应为:   {activeDll}" +
                System.Environment.NewLine +
                "  若仍出现此提示：在图形区右键执行任意插件菜单项将自动热重载并转发到新 core；" +
                "或执行 reload_plugin / 重启 SolidWorks。";
            return true;
        }

        /// <summary>制品输出目录：Loader 模式下写 core/active.txt 指向的 slot，避免 stale core 写到旧目录。</summary>
        static string GetBendDimArtifactDirectory()
        {
            if (TryGetActiveSlotDirectoryForArtifacts(out string activeDir))
            {
                return activeDir;
            }

            return GetBendDimPluginDirectory();
        }

        static bool TryGetActiveSlotDirectoryForArtifacts(out string slotDirectory)
        {
            slotDirectory = "";
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var hotReloadType = asm.GetType(
                        "SolidWorksAddinStudy.Services.PluginHotReload",
                        throwOnError: false);
                    var method = hotReloadType?.GetMethod(
                        "TryGetActiveSlotDirectory",
                        BindingFlags.Public | BindingFlags.Static);
                    if (method == null)
                    {
                        continue;
                    }

                    object?[] args = { null };
                    if (method.Invoke(null, args) is true &&
                        args[0] is string dir &&
                        !string.IsNullOrWhiteSpace(dir))
                    {
                        slotDirectory = dir;
                        return true;
                    }
                }

                string pluginDir = GetBendDimPluginDirectory();
                if (string.IsNullOrWhiteSpace(pluginDir))
                {
                    return false;
                }

                string? coreRoot = Path.GetDirectoryName(
                    pluginDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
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

                string fallbackDir = Path.Combine(coreRoot, activeSlot);
                if (!Directory.Exists(fallbackDir))
                {
                    return false;
                }

                slotDirectory = fallbackDir;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>折弯图 JSON/PNG/SVG 输出目录：core slot 写 active.txt；非 Loader 回退源码 share/src/drw/benddim。</summary>
        static string GetBendDimSourceDirectory()
        {
            try
            {
                var loc = typeof(benddim).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var asmDir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(asmDir))
                    {
                        // Loader core slot：写 active.txt 指向目录，避免 stale core 落到旧 slot
                        if (asmDir.IndexOf($"{Path.DirectorySeparatorChar}core{Path.DirectorySeparatorChar}",
                                StringComparison.OrdinalIgnoreCase) >= 0)
                            return GetBendDimArtifactDirectory();

                        // sw_plugin\bin\Debug\net48\*.dll → csharp_sw\share\src\drw\benddim
                        var fromSwPlugin = Path.GetFullPath(Path.Combine(
                            asmDir, "..", "..", "..", "..", "share", "src", "drw", "benddim"));
                        if (Directory.Exists(fromSwPlugin))
                            return fromSwPlugin;

                        // share\bin\Debug\net48\share.dll → share\src\drw\benddim
                        var fromShare = Path.GetFullPath(Path.Combine(
                            asmDir, "..", "..", "..", "src", "drw", "benddim"));
                        if (Directory.Exists(fromShare))
                            return fromShare;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return GetBendDimArtifactDirectory();
        }
static void PrintReasonStats(Dictionary<string, int> reasonStats)
        {
            var sb = new StringBuilder();
            void Emit(string line = "")
            {
                sb.AppendLine(line);
                if (BendDimVerboseLog)
                {
                    Console.WriteLine(line);
                }
            }

            Emit($"[benddim 原因统计 v2] {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Emit("若下面明细行没有「·」及折弯名/边信息，说明 SW 仍在使用旧版 DLL；请重新编译 sw_plugin 后完全退出并重启 SolidWorks。");
            string asmLoc = typeof(benddim).Assembly.Location;
            if (string.IsNullOrEmpty(asmLoc))
                asmLoc = GetBendDimPluginDirectory();
            Emit($"当前程序集: {asmLoc} v{typeof(benddim).Assembly.GetName().Version}");
            if (IsRunningStaleCoreSlot(out var staleDetail))
                Emit(staleDetail);
            Emit();

            Emit("标注原因统计（明细，「·」后为折弯或节点边）：");
            if (reasonStats.Count == 0)
            {
                Emit("  无统计数据");
            }
            else
            {
                foreach (var item in reasonStats.OrderByDescending(x => x.Value).ThenBy(x => x.Key))
                    Emit($"  {item.Key}: {item.Value}");

                Emit();
                Emit("按原因类型汇总（合并相同原因、忽略折弯/边上下文）：");
                foreach (var g in reasonStats
                             .GroupBy(kv => ReasonBaseKey(kv.Key))
                             .Select(x => (Key: x.Key, Sum: x.Sum(p => p.Value), Lines: x.Count()))
                             .OrderByDescending(x => x.Sum)
                             .ThenBy(x => x.Key))
                {
                    var spread = g.Lines > 1 ? $"，分布于 {g.Lines} 条明细" : "";
                    Emit($"  {g.Key}: {g.Sum} 次{spread}");
                }
            }

            var logPath = Path.Combine(GetBendDimArtifactDirectory(), "benddim_reason_stats.log");
            Emit();
            Emit($"[benddim] 本日志路径: {logPath}");
            try
            {
                File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Emit($"[benddim] 写入原因统计文件失败: {ex.Message}");
            }
        }

        static bool FacesIntersect(Face faceA, Face faceB)
        {
            foreach (Edge e in (object[])faceA.GetEdges())
            {
                foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                {
                    if (adj == faceB) return true;
                }
            }
            return false;
        }

        static bool IsSameFace(Face faceA, Face faceB)
        {
            if (faceA == null || faceB == null) return false;
            if (Object.ReferenceEquals(faceA, faceB)) return true;
            return faceA.GetHashCode() == faceB.GetHashCode();
        }
        static bool FacesAreGeometricallySamePlane(Face faceA, Face faceB, double areaRelTol = 0.002)
        {
            if (IsSameFace(faceA, faceB))
                return true;
            if (faceA == null || faceB == null)
                return false;

            double aa = faceA.GetArea();
            double ab = faceB.GetArea();
            if (aa <= 0 || ab <= 0)
                return false;
            if (Math.Abs(aa - ab) / Math.Max(aa, ab) > areaRelTol)
                return false;
            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;
            if (!TryGetFaceInteriorPoint(faceB, out var pb) || pb == null)
                return false;

            return TryPointToPlaneDistanceM(faceA, pb, out var d) && d < 0.0005;
        }

        static bool EdgeIsAdjacentToFace(Edge? edge, Face? face)
        {
            if (edge == null || face == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (IsSameFace(adj, face)) return true;
            }

            return false;
        }

        /// <summary>SW 外环（Loop2.IsOuter）；回退取实际棱长周长最大环（不用曲线参数，避免圆弧弧度误判）。</summary>
        static bool TryGetFaceOuterLoopEdges(Face face, out HashSet<Edge> outerEdges)
        {
            outerEdges = new HashSet<Edge>();
            try
            {
                if (face is not Face2 face2 || face2.GetLoops() is not object[] loops || loops.Length == 0)
                    return false;

                foreach (var lo in loops)
                {
                    if (lo is not Loop2 loop2)
                        continue;

                    bool isOuter = true;
                    try
                    {
                        isOuter = loop2.IsOuter();
                    }
                    catch
                    {
                        // ignore
                    }

                    if (!isOuter)
                        continue;

                    if (loop2.GetEdges() is not object[] outerEs)
                        continue;

                    foreach (Edge e in outerEs)
                    {
                        if (e != null)
                            outerEdges.Add(e);
                    }
                }

                if (outerEdges.Count > 0)
                    return true;

                // 回退：实际棱长之和最大环
                Loop2? bestLoop = null;
                double bestPerim = 0;
                foreach (var lo in loops)
                {
                    if (lo is not Loop2 loop2)
                        continue;

                    double perim = 0;
                    if (loop2.GetEdges() is object[] es)
                    {
                        foreach (Edge e in es)
                        {
                            if (e != null)
                                perim += GetOuterLoopEdgeLengthMeters(e);
                        }
                    }

                    if (perim > bestPerim)
                    {
                        bestPerim = perim;
                        bestLoop = loop2;
                    }
                }

                if (bestLoop?.GetEdges() is not object[] outerArr)
                    return false;

                foreach (Edge e in outerArr)
                {
                    if (e != null)
                        outerEdges.Add(e);
                }

                return outerEdges.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        static double GetOuterLoopEdgeLengthMeters(Edge edge)
        {
            if (TryGetEdgeLineEndpointsModel(edge, out _, out _, out var len))
                return len;

            try
            {
                var c = (Curve)edge.GetCurve();
                if (c == null)
                    return 0;

                if (c.IsCircle())
                {
                    c.GetEndParams(out var t0, out var t1, out _, out _);
                    var cp = (double[])c.CircleParams;
                    if (cp != null && cp.Length > 6)
                        return Math.Abs(t1 - t0) * cp[6];
                }

                c.GetEndParams(out var a0, out var a1, out _, out _);
                if (TryCurveEvaluatePoint3D(c, a0, out var pt0) &&
                    TryCurveEvaluatePoint3D(c, a1, out var pt1) &&
                    pt0 != null && pt1 != null)
                {
                    double dx = pt1[0] - pt0[0], dy = pt1[1] - pt0[1], dz = pt1[2] - pt0[2];
                    return Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }
            catch
            {
                // ignore
            }

            return 0;
        }

        /// <summary>无法判定外轮廓时不剔除（兼容无环数据）。</summary>
        static bool EdgeIsOnFaceOuterLoop(Edge? edge, Face? face)
        {
            if (edge == null || face == null)
                return false;
            if (!TryGetFaceOuterLoopEdges(face, out var outer))
                return true;
            return outer.Contains(edge);
        }

        static string GetFaceSurfaceKindBrief(Face? face)
        {
            if (face == null)
                return "?";
            try
            {
                var s = (Surface)face.GetSurface();
                if (s.IsPlane())
                    return "平面";
                if (s.IsCylinder())
                    return "圆柱";
                if (s.IsSphere())
                    return "球";
                if (s.IsTorus())
                    return "环面";
                return "其它曲面";
            }
            catch
            {
                return "?";
            }
        }

        static string DiagnoseSecondaryFromOuterLoopEdge(
            BendNode node,
            Face sourceFirstFace,
            Face? adjacentFace,
            double[] axis)
        {
            if (adjacentFace == null)
                return "邻面空";
            var adjBrief = $"{GetFaceSurfaceKindBrief(adjacentFace)} {GetFaceAreaMm2(adjacentFace):F2}mm²";
            if (!TryResolveAdjacentSecondaryFace(sourceFirstFace, adjacentFace, out var resolved))
                return $"非平面/圆柱邻面 · 邻={adjBrief}";

            if (resolved == null)
                return $"邻面空 · 邻={adjBrief}";

            var resBrief = $"{GetFaceSurfaceKindBrief(resolved)} {GetFaceAreaMm2(resolved):F2}mm²";
            if (IsFaceBelowBendDimMinArea(resolved))
                return $"→{resBrief} · 面积<{GetBendDimMinFaceAreaMm2():F1}mm²剔除";
            if (!IsOuterSecondaryFace(node, resolved, sourceFirstFace))
            {
                if (IsSamePlaneAsAnyFirstLevel(node, resolved))
                    return $"→{resBrief} · 与本节点一级共面(非二级)";
                return $"→{resBrief} · 非外二级邻面";
            }

            return $"→{resBrief} · 可作二级";
        }

        /// <summary>打印各一级面外轮廓（及 ≥500mm 非外环长边）及二级邻面诊断。</summary>
        static void LogFirstLevelFaceOuterLoopEdges(
            Feature bendFeat,
            BendNode node,
            double[] axis,
            List<Face> firstLevelFaces,
            List<Face> outerFirstLevelFaces,
            List<Face> innerArcFirstLevelFaces)
        {
            if (!BendDimVerboseLog)
            {
                return;
            }

            var featName = bendFeat?.Name ?? "?";
            Console.WriteLine(
                $"[benddim 一级面外轮廓] {featName} · 一级{firstLevelFaces.Count} " +
                $"外圆柱一级{outerFirstLevelFaces.Count} 内弧一级{innerArcFirstLevelFaces.Count}");

            string RoleOf(Face f)
            {
                if (outerFirstLevelFaces.Any(x =>
                        IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    return "外圆柱一级";
                if (innerArcFirstLevelFaces.Any(x =>
                        IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    return "内弧一级";
                return "一级";
            }

            var uniqueFaces = new List<Face>();
            foreach (var face in firstLevelFaces)
            {
                if (face == null)
                    continue;
                if (uniqueFaces.Any(u =>
                        IsSameFace(u, face) || FacesAreGeometricallySamePlane(u, face)))
                    continue;
                uniqueFaces.Add(face);
            }

            for (int fi = 0; fi < uniqueFaces.Count; fi++)
            {
                var face = uniqueFaces[fi];
                var role = RoleOf(face);
                var areaMm2 = GetFaceAreaMm2(face);
                var surf = GetFaceSurfaceKindBrief(face);
                bool isOuterFirst = role == "外圆柱一级";
                TryGetFaceOuterLoopEdges(face, out var outerLoop);
                bool outerLoopKnown = outerLoop != null && outerLoop.Count > 0;

                Console.WriteLine(
                    $"  [F#{fi}] {role} · {surf} · {areaMm2:F2} mm² · " +
                    $"外环{(outerLoopKnown ? outerLoop!.Count + "条棱" : "未判定")}");

                var edgeRows = new List<(Edge edge, bool onOuter, bool isLine, double lenMm, bool parAxis, string endPts)>();
                foreach (Edge e in (object[])face.GetEdges())
                {
                    if (e == null)
                        continue;
                    bool onOuter = EdgeIsOnFaceOuterLoop(e, face);
                    bool isLine = false;
                    double lenMm = 0;
                    bool parAxis = false;
                    string endPts = "";
                    var c = (Curve)e.GetCurve();
                    if (c != null && c.IsLine() &&
                        TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var lenM))
                    {
                        isLine = true;
                        lenMm = lenM * 1000;
                        parAxis = IsEdgeParallelToBendAxis(e, axis);
                        endPts =
                            $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                            $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})";
                    }

                    edgeRows.Add((e, onOuter, isLine, lenMm, parAxis, endPts));
                }

                foreach (var row in edgeRows
                             .OrderByDescending(r => r.onOuter)
                             .ThenByDescending(r => r.lenMm))
                {
                    if (!row.onOuter && row.lenMm < 500)
                        continue;

                    string loopTag = row.onOuter ? "外环" : "非外环";
                    string axisTag = row.isLine ? (row.parAxis ? "∥折弯轴" : "⊥折弯轴") : "非直线";
                    string lenTag = row.isLine ? $"{row.lenMm:F1}mm" : "(非直线)";
                    string star = row.isLine && row.lenMm >= 600 && row.lenMm <= 640 ? " ★≈620" : "";
                    Console.WriteLine(
                        $"    [{loopTag}] {lenTag} {axisTag}{star} · {row.endPts}");

                    if (!row.isLine || !row.onOuter || !isOuterFirst)
                        continue;

                    var scanUse = row.parAxis ? "二级扫描用∥边" : "二级扫描用⊥边(回退)";
                    foreach (Face adj in (object[])row.edge.GetTwoAdjacentFaces())
                    {
                        if (adj == null || adj == face)
                            continue;
                        var diag = DiagnoseSecondaryFromOuterLoopEdge(node, face, adj, axis);
                        Console.WriteLine(
                            $"      邻面 {GetFaceSurfaceKindBrief(adj)} {GetFaceAreaMm2(adj):F2}mm² · {scanUse} · {diag}");
                    }
                }
            }
        }

        static bool TrySelectAtProjectedDrawingPoint(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double docX,
            double docY,
            double[] model3ForDebug,
            bool append,
            out string failDetail,
            string rayTag = "投影中点",
            string debugContext = "面点")
        {
            return TrySelectByRayAtDocPoint(
                drawingDoc, docX, docY, 0, 0, 0, -1, append, out failDetail,
                swApp, view, model3ForDebug, rayTag, debugContext);
        }

        /// <summary>棱 ModelToView 投影为线时，在端点投影中点处单次 SelectByRay（Z=0，-Z）；失败不沿棱重试。</summary>
        static bool TrySelectEdgeByProjectedMidpoint(
            ModelDoc2 swModel,
            ISldWorks swApp,
            View view,
            Edge edge,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (!IsEdgeLineVisibleInDrawingView(
                    swApp, view, edge, out var docX, out var docY, out _, out var modelMid))
            {
                failDetail = "棱在视图上投影为点（方向∥视图法向）";
                return false;
            }

            return TrySelectAtProjectedDrawingPoint(
                swModel, swApp, view, docX, docY, modelMid, append, out failDetail,
                "棱投影中点", "棱投影中点");
        }

        static bool TrySelectDrawingEdgeInView(
            ModelDoc2 swModel,
            View view,
            Edge drawingEdge,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (drawingEdge == null)
            {
                failDetail = "可见边为空";
                return false;
            }

            try
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                ((Entity)drawingEdge).Select4(append, selData);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failDetail = "Select4可见边异常: " + ex.Message;
                return false;
            }
        }
        /// <summary>线—线：选中指定模型棱（含 ∥折弯轴），勿误换为 ⊥ 棱。</summary>
        static bool TrySelectExplicitEdgeForLineLineDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            Edge modelEdge,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (modelEdge == null || hostFace == null)
            {
                failDetail = "棱或面为空";
                return false;
            }

            if (!EdgeIsAdjacentToFace(modelEdge, hostFace))
            {
                failDetail = "棱不属于指定面";
                return false;
            }

            if (TrySelectEdgeByProjectedMidpoint(swModel, swApp, view, modelEdge, append, out failDetail))
                return true;

            var vis = FindVisibleEdge(swApp, view, modelEdge);
            if (vis != null &&
                TryGetEdgeMidpointModel(modelEdge, out var modelMid) && modelMid != null &&
                TryGetEdgeMidpointModel(vis, out var visMid) && visMid != null)
            {
                double sep3d = Distance3D(modelMid, visMid);
                if (sep3d > VisibleEdgeModelMidpointMaxSepM)
                {
                    Console.WriteLine(
                        $"[benddim 可见边] 2D匹配棱与模型棱3D中点偏离 {sep3d * 1000:F1}mm（限{VisibleEdgeModelMidpointMaxSepM * 1000:F1}），改用投影中点 · " +
                        $"模型mm({modelMid[0] * 1000:F1},{modelMid[1] * 1000:F1},{modelMid[2] * 1000:F1})");
                    vis = null;
                }
            }

            if (vis != null)
                return TrySelectDrawingEdgeInView(swModel, view, vis, append, out failDetail);

            failDetail = failDetail.Length > 0 ? failDetail : "指定棱在视图上投影为点且无可见边";
            return false;
        }

        static bool TrySelectEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            Edge modelEdge,
            bool append,
            out string failDetail,
            double[]? bendAxis = null)
        {
            failDetail = "";
            if (modelEdge == null || hostFace == null)
            {
                failDetail = "棱或面为空";
                return false;
            }

            if (!EdgeIsAdjacentToFace(modelEdge, hostFace))
            {
                failDetail = "棱不属于指定面";
                return false;
            }

            if (TrySelectEdgeByProjectedMidpoint(swModel, swApp, view, modelEdge, append, out failDetail))
                return true;

            var vis = FindVisibleEdge(swApp, view, modelEdge);
            if (vis != null && TrySelectDrawingEdgeInView(swModel, view, vis, append, out failDetail))
                return true;

            if (bendAxis != null && IsEdgeParallelToBendAxis(modelEdge, bendAxis))
            {
                double[]? preferNear = null;
                if (TryGetEdgeMidpointModel(modelEdge, out var midPrefer) && midPrefer != null)
                    preferNear = midPrefer;
                return TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, hostFace, bendAxis, append, out failDetail, preferNear);
            }

            failDetail = failDetail.Length > 0 ? failDetail : "棱在视图上不可标注（投影为点且无可见边）";
            return false;
        }
        static bool TrySelectNonParallelEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            double[] bendAxis,
            bool append,
            out string failDetail,
            double[]? preferNearModel = null,
            bool preferLongerSlantEdge = false)
        {
            _ = preferLongerSlantEdge;
            failDetail = "";
            var alts = new List<(Edge e, bool vis, bool edgeOn, double len, bool onOuter)>();
            foreach (Edge e2 in (object[])hostFace.GetEdges())
            {
                if (e2 == null || IsEdgeParallelToBendAxis(e2, bendAxis))
                    continue;
                if (!EdgeIsAdjacentToFace(e2, hostFace))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(e2, out _, out _, out var len2))
                    continue;
                bool vis = FindVisibleEdge(swApp, view, e2) != null;
                bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e2);
                if (!IsBendDimEdgeLenKeptForPairing(len2) && !edgeOn)
                    continue;
                bool onOuter = EdgeIsOnFaceOuterLoop(e2, hostFace);
                alts.Add((e2, vis, edgeOn, len2, onOuter));
            }

            alts.Sort((a, b) =>
            {
                if (a.onOuter != b.onOuter) return b.onOuter.CompareTo(a.onOuter);
                if (a.vis != b.vis) return b.vis.CompareTo(a.vis);
                if (a.edgeOn != b.edgeOn) return a.edgeOn.CompareTo(b.edgeOn);
                if (preferNearModel != null &&
                    TryGetEdgeMidpointModel(a.e, out var ma) && ma != null &&
                    TryGetEdgeMidpointModel(b.e, out var mb) && mb != null)
                {
                    double da = Distance3D(preferNearModel, ma);
                    double db = Distance3D(preferNearModel, mb);
                    // 近点差超过同近档才比远近；同档再取长
                    if (Math.Abs(da - db) > BendDimLinePairSameNearTolM)
                        return da.CompareTo(db);
                }

                return b.len.CompareTo(a.len);
            });

            foreach (var (e2, vis, _, _, _) in alts)
            {
                if (TrySelectEdgeByProjectedMidpoint(swModel, swApp, view, e2, append, out failDetail))
                    return true;

                if (vis)
                {
                    var drawingEdge = FindVisibleEdge(swApp, view, e2);
                    if (drawingEdge != null &&
                        TrySelectDrawingEdgeInView(swModel, view, drawingEdge, append, out failDetail))
                        return true;
                }
            }

            failDetail = "面上无在视图可投影为线的⊥折弯轴棱";
            return false;
        }
        static bool TrySelectEdgeOnAnchorByRay(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            Edge modelEdge,
            Face hostFace,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (TrySelectEdgeByProjectedMidpoint(drawingDoc, swApp, view, modelEdge, append, out failDetail))
                return true;

            var vis = FindVisibleEdge(swApp, view, modelEdge);
            if (vis != null)
                return TrySelectDrawingEdgeInView(drawingDoc, view, vis, append, out failDetail);

            failDetail = failDetail.Length > 0 ? failDetail : "棱投影为点且无可见边";
            return false;
        }
        static bool TrySelectModelPointOnFaceByRay(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            Face hostFace,
            bool append,
            out string failDetail)
        {
            double[] pick = model3;
            if (TrySnapModelPointOntoFacePlane(hostFace, model3, out var onPlane) && onPlane != null)
                pick = onPlane;

            if (!TryModelPointToDrawingDocSpace(swApp, view, pick, out var docX, out var docY, out _))
            {
                failDetail = "模型点到图纸坐标失败";
                return false;
            }

            return TrySelectAtProjectedDrawingPoint(
                drawingDoc, swApp, view, docX, docY, pick, append, out failDetail,
                "面点投影", "面点");
        }

    }
}