using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
                var pluginRoot = GetInjectedPluginRootDirectory();
                if (!string.IsNullOrEmpty(pluginRoot))
                    return pluginRoot;

                var loc = typeof(benddim).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var dir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
            }
            catch
            {
                // ignored
            }

            return string.IsNullOrEmpty(AppContext.BaseDirectory) ? "." : AppContext.BaseDirectory;
        }

        static string? GetInjectedPluginRootDirectory()
        {
            try
            {
                var addinType = Type.GetType("SolidWorksAddinStudy.AddinStudy, sw_plugin", throwOnError: false);
                var prop = addinType?.GetProperty(
                    "PluginRootDirectory",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                return prop?.GetValue(null) as string;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 热重载后 SW 右键菜单/COM 回调可能仍落在旧 core slot；对比 core/active.txt 与当前运行目录。
        /// </summary>
        static bool IsRunningStaleCoreSlot(out string detail)
        {
            detail = "";
            string pluginDir = GetBendDimPluginDirectory();
            if (string.IsNullOrWhiteSpace(pluginDir))
                return false;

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

        /// <summary>折弯图 JSON/PNG/SVG 输出目录：优先源码 share/src/drw/benddim，找不到则回退插件目录。</summary>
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

            return GetBendDimPluginDirectory();
        }
static void PrintReasonStats(Dictionary<string, int> reasonStats)
        {
            var sb = new StringBuilder();
            void Emit(string line = "")
            {
                sb.AppendLine(line);
                Console.WriteLine(line);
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

            var logPath = Path.Combine(GetBendDimPluginDirectory(), "benddim_reason_stats.log");
            Emit();
            Emit($"[benddim] 本日志路径: {logPath}");
            try
            {
                File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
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
            catch (Exception ex)
            {
                failDetail = "Select4可见边异常: " + ex.Message;
                return false;
            }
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

            if (bendAxis != null && IsEdgeParallelToBendAxis(modelEdge, bendAxis))
                return TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, hostFace, bendAxis, append, out failDetail);

            var vis = FindVisibleEdge(swApp, view, modelEdge);
            if (vis != null)
                return TrySelectDrawingEdgeInView(swModel, view, vis, append, out failDetail);

            if (IsEdgeEdgeOnInDrawingView(swApp, view, modelEdge) &&
                TrySelectEdgeOnAnchorByRay(swModel, swApp, view, modelEdge, hostFace, append, out failDetail))
                return true;

            if (!TryGetEdgeMidpointModel(modelEdge, out var mid) || mid == null)
            {
                failDetail = "棱中点无效";
                return false;
            }

            return TrySelectModelPointOnFaceByRay(swModel, swApp, view, mid, hostFace, append, out failDetail);
        }
        static bool TrySelectNonParallelEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            double[] bendAxis,
            bool append,
            out string failDetail,
            double[]? preferNearModel = null)
        {
            failDetail = "";
            var alts = new List<(Edge e, bool vis, bool edgeOn, double len)>();
            foreach (Edge e2 in (object[])hostFace.GetEdges())
            {
                if (e2 == null || IsEdgeParallelToBendAxis(e2, bendAxis))
                    continue;
                if (!EdgeIsAdjacentToFace(e2, hostFace))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(e2, out _, out _, out var len2))
                    continue;
                if (preferNearModel != null && IsNodeInternalLegSpanLineSeparationM(len2))
                    continue;
                bool vis = FindVisibleEdge(swApp, view, e2) != null;
                bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e2);
                alts.Add((e2, vis, edgeOn, len2));
            }

            alts.Sort((a, b) =>
            {
                if (a.vis != b.vis) return b.vis.CompareTo(a.vis);
                if (a.edgeOn != b.edgeOn) return a.edgeOn.CompareTo(b.edgeOn);
                if (preferNearModel != null &&
                    TryGetEdgeMidpointModel(a.e, out var ma) && ma != null &&
                    TryGetEdgeMidpointModel(b.e, out var mb) && mb != null)
                {
                    double da = Distance3D(preferNearModel, ma);
                    double db = Distance3D(preferNearModel, mb);
                    int nearCmp = da.CompareTo(db);
                    if (nearCmp != 0)
                        return nearCmp;
                }

                if (preferNearModel != null)
                    return a.len.CompareTo(b.len);

                return b.len.CompareTo(a.len);
            });

            foreach (var (e2, vis, _, _) in alts)
            {
                if (vis)
                {
                    var drawingEdge = FindVisibleEdge(swApp, view, e2);
                    if (drawingEdge != null &&
                        TrySelectDrawingEdgeInView(swModel, view, drawingEdge, append, out failDetail))
                        return true;
                }

                if (TrySelectEdgeOnAnchorByRay(swModel, swApp, view, e2, hostFace, append, out failDetail))
                    return true;
            }

            failDetail = "面上无与折弯轴不平行的可用棱";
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
            if (!TryGetEdgeMidpointModel(modelEdge, out var mid) || mid == null)
            {
                failDetail = "棱中点无效";
                return false;
            }

            if (TrySelectModelPointOnFaceByRay(drawingDoc, swApp, view, mid, hostFace, append, out failDetail))
                return true;

            failDetail = failDetail.Length > 0 ? failDetail : "棱中点SelectByRay失败";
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

            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, pick, append, out failDetail, debugContext: "面点"))
                return true;

            if (!TryGetPlaneUnitNormal(hostFace, out var nx, out var ny, out var nz))
                return false;

            double bias = BendDimFaceRayNormalBiasM;
            double[] pos = {
                pick[0] + nx * bias,
                pick[1] + ny * bias,
                pick[2] + nz * bias };
            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, pos, append, out failDetail,
                    logFailures: false, debugContext: "面点·法向+"))
                return true;

            double[] neg = {
                pick[0] - nx * bias,
                pick[1] - ny * bias,
                pick[2] - nz * bias };
            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, neg, append, out failDetail, debugContext: "面点·法向-"))
                return true;

            double bias2 = bias * 3.0;
            double[] pos2 = { pick[0] + nx * bias2, pick[1] + ny * bias2, pick[2] + nz * bias2 };
            return TrySelectModelPointByRayInDrawing(
                drawingDoc, swApp, view, pos2, append, out failDetail, debugContext: "面点·法向++");
        }

    }
}