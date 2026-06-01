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
            Emit($"当前程序集: {typeof(benddim).Assembly.Location}");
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

        /// <summary>同一平面拓扑面（面积+共面），用于 OuterFirstLevelFaces 与 FirstLevelFaces 引用不一致时。</summary>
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

        /// <summary>工程图视图中用 Select4 选中已知可见边（不经过盲目 SelectByRay）。</summary>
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

        /// <summary>棱属于 hostFace 时优先 Select4 其可见边；否则用棱 3D 中点 SelectByRay（不用端点、不用平行于折弯轴的棱）。</summary>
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

        /// <summary>面上选一条与折弯轴不平行的棱拾取（可见边 Select4，否则棱中点 SelectByRay）。</summary>
        static bool TrySelectNonParallelEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            double[] bendAxis,
            bool append,
            out string failDetail)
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
                bool vis = FindVisibleEdge(swApp, view, e2) != null;
                bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e2);
                alts.Add((e2, vis, edgeOn, len2));
            }

            alts.Sort((a, b) =>
            {
                if (a.vis != b.vis) return b.vis.CompareTo(a.vis);
                if (a.edgeOn != b.edgeOn) return a.edgeOn.CompareTo(b.edgeOn);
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

        /// <summary>视图中为边线/点的棱：仅用棱 3D 中点 SelectByRay（不用端点）。</summary>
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

        /// <summary>先 Z=0 射线；非边线棱再试面法向微偏移，避免拾到折弯对面一级面。</summary>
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

        static bool IsOuterCylinderFirstLevelFace(BendNode node, Face face)
        {
            if (face == null || node.OuterFirstLevelFaces == null) return false;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }

        static bool IsOuterCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.OuterCylinderFace != null &&
            node.InnerCylinderFace != node.OuterCylinderFace &&
            FacesIntersect(firstLevelFace, node.OuterCylinderFace);

        static bool IsGraphConnectedFirstLevelFace(int nodeIndex, Face face, List<BendEdge>? graphEdges)
        {
            if (face == null || graphEdges == null)
                return false;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null &&
                    (IsSameFace(ge.ConnectedFirstFaceA, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceA, face)))
                    return true;
                if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null &&
                    (IsSameFace(ge.ConnectedFirstFaceB, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceB, face)))
                    return true;
            }

            return false;
        }

        static void ResolveCrossBendStepMinDistM(ModelDoc2 partModel)
        {
            double thickMm = get_thickness.run(partModel);
            if (thickMm > 0.5)
            {
                _crossBendTargetThicknessM = thickMm / 1000.0;
                _crossBendStepMinDistM = Math.Max(0.0008, _crossBendTargetThicknessM * 0.75);
            }
            else
            {
                _crossBendTargetThicknessM = 0.0018;
                _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
            }

            Console.WriteLine(
                $"[benddim] 一级—三级面台阶面距下限 {_crossBendStepMinDistM * 1000:F2} mm（无上限；面距优先 {FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm 台阶带，常见 ~20 mm）"
                + (thickMm > 0.5 ? $" · 板厚 {thickMm:F2} mm" : "（未读到板厚，用默认下限）"));
        }

        /// <summary>同一折弯上对称/共享一级面：引用相同或面积一致。</summary>
        static bool IsSameFirstLevelFace(Face a, Face b)
        {
            if (a == null || b == null)
                return false;
            if (IsSameFace(a, b))
                return true;

            double aa = a.GetArea();
            double bb = b.GetArea();
            double tol = Math.Max(aa, bb) * 1e-5;
            return Math.Abs(aa - bb) <= tol;
        }

        /// <summary>三级面是否由当前外一级「同侧」引出（一级—三级面须为另一侧一级面）。</summary>
        static bool IsCrossArcOppositeSecondarySource(Face outerFirst, Face sourceFirst) =>
            sourceFirst != null && !IsSameFirstLevelFace(outerFirst, sourceFirst);

        /// <summary>路径上二级圆柱/圆弧是否与本折弯外圆柱为同一柱面（半径+轴）。</summary>
        static bool IsBridgeArcOnOuterCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.OuterCylinderFace == null)
                return false;
            if (IsSameFace(bridgeArcFace, node.OuterCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.OuterCylinderFace);
        }

        /// <summary>路径上二级圆柱/圆弧是否与本折弯内圆柱为同一柱面。</summary>
        static bool IsBridgeArcOnInnerCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.InnerCylinderFace == null ||
                node.InnerCylinderFace == node.OuterCylinderFace)
                return false;
            if (IsSameFace(bridgeArcFace, node.InnerCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.InnerCylinderFace);
        }

        static bool CylinderFacesMatch(Face a, Face b)
        {
            if (!TryGetCylinderData(a, out _, out var axA, out var rA) ||
                !TryGetCylinderData(b, out _, out var axB, out var rB))
                return false;
            if (!IsParallel(axA, axB))
                return false;
            double tol = Math.Max(rA, rB) * 0.08;
            return Math.Abs(rA - rB) <= tol;
        }

        /// <summary>
        /// 三级面内外由路径上二级圆弧判定：经内圆柱传出时，不以内侧台阶平面为三级面，
        /// 改选与当前外一级面<strong>平行</strong>且来源为另一侧的外一级面（勿用折弯两侧互相垂直的法兰面）。
        /// </summary>
        static Face? ResolveCrossArcTertiaryFace(
            BendNode node,
            Face outerFirstFace,
            Face sourceFirstFace,
            Face propagatedPlane,
            Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || !IsBridgeArcOnInnerCylinder(node, bridgeArcFace))
                return propagatedPlane;

            Face? best = null;
            double bestDistMm = double.MaxValue;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (!IsOuterCylinderFirstLevelFace(node, f))
                    continue;
                if (IsSameFirstLevelFace(f, outerFirstFace))
                    continue;
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, f, ParallelPlaneToleranceDeg))
                    continue;
                if (!IsCrossArcOppositeSecondarySource(outerFirstFace, f))
                    continue;

                double dMm = FaceToFaceDistance(outerFirstFace, f, node.Axis, innerFirstToSecond: true) * 1000;
                if (dMm < bestDistMm)
                {
                    bestDistMm = dMm;
                    best = f;
                }
            }

            return best;
        }

        /// <summary>
        /// 分解两平面间距（米），便于核对日志中的 244.9 mm 等指标。
        /// ① dPerp：B 上一点到 A 平面的垂直距离（<see cref="FaceToFaceDistance"/> innerFirstToSecond=true，即旧日志「面距」）。
        /// ② dAlongBend：沿折弯轴/测量方向的面内区间间隙。
        /// ③ dInPlane：两面在面内两正交方向的投影区间最大间隙。
        /// ④ dMinVtx：两面顶点间最小 3D 距离。
        /// ⑤ dPicked：<see cref="PickParallelPlaneFaceDistanceM"/> 合并结果（非 inner 路径）。
        /// </summary>
        static void GetParallelPlaneDistanceBreakdownM(
            Face faceA,
            Face faceB,
            double[]? axis,
            out double dPerp,
            out double dAlongBend,
            out double dInPlane,
            out double dMinVtx,
            out double dPicked,
            out bool parallel,
            out double planeAcuteDeg)
        {
            dPerp = double.NaN;
            dAlongBend = 0;
            dInPlane = 0;
            dMinVtx = 0;
            dPicked = 0;
            parallel = false;
            planeAcuteDeg = double.NaN;

            if (faceA == null || faceB == null)
                return;

            if (!TryGetPlaneUnitNormal(faceA, out var nAx, out var nAy, out var nAz) ||
                !TryGetPlaneUnitNormal(faceB, out var nBx, out var nBy, out var nBz))
                return;

            planeAcuteDeg = AcuteAngleBetweenPlanesDegrees(new[] { nAx, nAy, nAz }, new[] { nBx, nBy, nBz });
            parallel = planeAcuteDeg <= ParallelPlaneToleranceDeg;

            if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                dPerp = dBtoA;
            if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

            if (parallel)
            {
                dAlongBend = TryParallelPlaneInPlaneSeparationM(faceA, faceB, axis);
                dInPlane = MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB);
                dMinVtx = MinVertexSeparationBetweenFacesM(faceA, faceB);
            }

            dPicked = PickParallelPlaneFaceDistanceM(dPerp, dAlongBend, dInPlane, dMinVtx, parallel);
        }

        /// <summary>一级—三级面：面距以外一级↔三级面分解为准（不用来源一级面覆盖，避免误选 1 mm 板厚分量）。</summary>
        static double ComputeCrossArcOuterToSecondaryDistanceM(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis)
        {
            _ = sourceFirst;
            GetParallelPlaneDistanceBreakdownM(
                outerFirst, secFace, axis,
                out var dPerp, out var dAlongBend, out var dInPlane, out var dMinVtx, out var dPicked, out _, out _);

            return SelectCrossArcStepDistanceM(
                dPerp, dPicked, dAlongBend, dInPlane, dMinVtx);
        }

        static bool IsStepBandDistanceM(double dM) =>
            dM >= FaceDistStepPerpMinM && dM <= FaceDistStepPerpMaxM;

        static bool IsInterNodeSpanPreferDistanceM(double dM) =>
            dM >= InterNodeSpanPreferMinM && dM <= InterNodeSpanPreferMaxM;

        /// <summary>在分解面距中优先 5～100 mm 台阶带；法向距过大时不用 244.9 这类展开法向距。</summary>
        static double SelectCrossArcStepDistanceM(
            double dPerpStrict,
            double dPicked,
            double dAlongBend,
            double dInPlane,
            double dMinVtx)
        {
            const double nominalStepM = 0.02;
            var vals = new List<double> { dPerpStrict, dPicked, dAlongBend, dInPlane, dMinVtx };
            vals = vals.Where(v => !double.IsNaN(v) && v > 1e-9).ToList();
            if (vals.Count == 0)
                return 0;

            var inStepBand = vals.Where(IsStepBandDistanceM).ToList();
            if (inStepBand.Count > 0)
                return inStepBand.OrderBy(v => Math.Abs(v - nominalStepM)).First();

            // 法向距 &gt;100mm 但沿折弯/面内有台阶间隙（折弯17：dPerp≈245，实际台阶≈20）
            if (dPerpStrict > FaceDistStepPerpMaxM)
            {
                double span = Math.Max(dAlongBend, Math.Max(dInPlane, dMinVtx));
                if (IsStepBandDistanceM(span))
                    return span;
                // 法向开口远大于面内/沿折弯分量：用法向距（跨大面到台阶，勿误选 ~1 mm 板厚方向分量）
                double inPlaneMax = Math.Max(dAlongBend, dInPlane);
                if (dPerpStrict <= 0.20 && inPlaneMax > 1e-9 && inPlaneMax < dPerpStrict * 0.15)
                    return dPerpStrict;
            }

            var moderate = vals.Where(v => v < 0.15).ToList();
            if (moderate.Count > 0)
                return moderate.OrderBy(v => Math.Abs(v - nominalStepM)).First();

            return vals.OrderBy(v => Math.Abs(v - nominalStepM)).First();
        }

        static void LogCrossArcDistanceBreakdown(
            string tag,
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            double chosenDistM)
        {
            if (!BendDimVerboseLog)
                return;

            GetParallelPlaneDistanceBreakdownM(
                outerFirst, secFace, axis,
                out var dPerp, out var dBend, out var dInPl, out var dVtx, out var dPick, out var parallel, out var angDeg);

            Console.WriteLine(
                $"[benddim 三级面距分解·{tag}] 外一级 {FormatOuterFirstFaceAreaMm2(outerFirst)} mm² ↔ 三级面 {FormatOuterFirstFaceAreaMm2(secFace)} mm²"
                + $" · 两面锐角 {angDeg:F2}° · 平行:{parallel}");
            Console.WriteLine(
                $"  ①法向距 dPerp = {dPerp * 1000:F2} mm（FaceToFace innerFirstToSecond=true；旧日志「面距 244.9」即此项）");
            Console.WriteLine(
                $"  ②沿折弯/测量方向间隙 dAlongBend = {dBend * 1000:F2} mm（TryParallelPlaneInPlaneSeparationM）");
            Console.WriteLine(
                $"  ③面内投影最大间隙 dInPlane = {dInPl * 1000:F2} mm（MaxInPlaneProjectionGapBetweenFacesM）");
            Console.WriteLine(
                $"  ④顶点最小 3D 距 dMinVtx = {dVtx * 1000:F2} mm（MinVertexSeparationBetweenFacesM）");
            Console.WriteLine(
                $"  ⑤Pick 合并 dPicked = {dPick * 1000:F2} mm（PickParallelPlaneFaceDistanceM，非 inner 法向）");
            Console.WriteLine(
                $"  → 本次标注采用面距 = {chosenDistM * 1000:F2} mm（优先 5～100 mm 台阶带，常见 ~20 mm）");

            if (sourceFirst != null)
            {
                GetParallelPlaneDistanceBreakdownM(
                    sourceFirst, secFace, axis,
                    out var sp, out var sb, out var si, out var sv, out var sk, out _, out _);
                Console.WriteLine(
                    $"  来源一级 {FormatOuterFirstFaceAreaMm2(sourceFirst)} mm²—二级：法向 {sp * 1000:F2} mm，沿折弯 {sb * 1000:F2} mm，面内 {si * 1000:F2} mm，顶点 {sv * 1000:F2} mm，Pick {sk * 1000:F2} mm");
            }
        }

        static bool TryResolveCrossArcStepDistance(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            out double distM,
            out bool parallelOk,
            out bool usedSourceStepDist)
        {
            usedSourceStepDist = false;
            double dPerpOnly = FaceToFaceDistance(outerFirst, secFace, axis, innerFirstToSecond: true);
            distM = ComputeCrossArcOuterToSecondaryDistanceM(outerFirst, secFace, sourceFirst, axis);
            parallelOk = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg);

            if (Math.Abs(distM - dPerpOnly) > 0.0005)
                usedSourceStepDist = true;

            return true;
        }

        static void CollectCrossArcSecondaryCandidatesOnNode(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref int diagSameSide,
            ref int diagInnerArcSubstitute,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            bool requireOppositeArcSource)
        {
            foreach (var item in secondaryFaces)
            {
                string srcTag = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace)
                    ? $"外一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}"
                    : $"一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}";
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                {
                    diagInnerArcSubstitute++;
                    continue;
                }

                string tertTag = IsSameFace(tertiaryFace, item.face)
                    ? FormatOuterFirstFaceAreaMm2(item.face)
                    : $"外一级代三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)}(原台阶{FormatOuterFirstFaceAreaMm2(item.face)})";
                TryCollectCrossBendSecondaryCandidate(
                    node, firstFace, tertiaryFace, null, axis,
                    $"{nodeCtx}·{tertTag}·来源{srcTag}",
                    nodeCtx, dimensionedPairs, reasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel,
                    ref diagNearestParallelDistMm, ref candidates,
                    item.sourceFirstFace, nodeCtx + "·三级台阶面",
                    requireOppositeArcSource, ref diagSameSide, item.bridgeArcFace);
            }
        }

        static void LogCrossArcNoCandidateDiagnostics(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            int diagScanned,
            int diagTooClose,
            int diagTooFar,
            int diagNotParallel,
            int diagSameSide,
            int diagInnerArcSubstitute,
            double? diagNearestParallelDistMm)
        {
            string nearPart = diagNearestParallelDistMm.HasValue
                ? $"，平行面距最近≈{diagNearestParallelDistMm.Value:F2} mm（相对板厚 {_crossBendTargetThicknessM * 1000:F2} mm）"
                : "";
            Console.WriteLine(
                $"[benddim 三级面无候选] {nodeCtx} · 外一级 {FormatOuterFirstFaceAreaMm2(firstFace)} mm² · 本折弯三级面扫描 {diagScanned} 个"
                + $" · 同侧来源:{diagSameSide} · 内弧改外一级失败:{diagInnerArcSubstitute}"
                + $" · 面距<{_crossBendStepMinDistM * 1000:F2}mm:{diagTooClose}"
                + $" · 不平行:{diagNotParallel}{nearPart}");
            int n = 0;
            foreach (var item in secondaryFaces)
            {
                if (n >= 12)
                    break;
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                    continue;
                if (!((Surface)tertiaryFace.GetSurface()).IsPlane())
                    continue;
                bool par = ArePlanesParallelWithinTolerance(firstFace, tertiaryFace, ParallelPlaneToleranceDeg);
                bool opp = IsCrossArcOppositeSecondarySource(firstFace, item.sourceFirstFace);
                string src = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace) ? "外" : "内";
                string arc = item.bridgeArcFace == null
                    ? "无圆弧"
                    : (IsBridgeArcOnInnerCylinder(node, item.bridgeArcFace) ? "内圆柱" : "外圆柱");
                GetParallelPlaneDistanceBreakdownM(
                    firstFace, tertiaryFace, axis,
                    out var dp, out var db, out var di, out var dv, out var dk, out _, out var ang);
                double dStepMm = ComputeCrossArcOuterToSecondaryDistanceM(
                    firstFace, tertiaryFace, item.sourceFirstFace, axis) * 1000;
                Console.WriteLine(
                    $"  [三级面诊断] 三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)} mm² · 传播面{FormatOuterFirstFaceAreaMm2(item.face)} · 二级弧{arc}"
                    + $" · 来源{src}一级 {FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)} mm²"
                    + $" · 锐角{ang:F1}° · ①法向{dp * 1000:F2} ②沿折弯{db * 1000:F2} ③面内{di * 1000:F2} ④顶点{dv * 1000:F2} ⑤Pick{dk * 1000:F2} →采用{dStepMm:F2}mm · 平行:{par} · 另一侧:{opp}");
                n++;
            }
        }

        /// <summary>图边共享外一级：引用相同或面积一致（钣金对称面可能不是同一 Face 对象）。</summary>
        static bool IsGraphConnectedOuterFirstFaceOnEdge(int nodeIndex, BendEdge ge, Face firstFace)
        {
            Face? connectedOnThis = ge.NodeA == nodeIndex ? ge.ConnectedFirstFaceA : ge.ConnectedFirstFaceB;
            if (connectedOnThis == null || firstFace == null)
                return false;
            if (IsSameFace(firstFace, connectedOnThis))
                return true;

            double a = firstFace.GetArea();
            double b = connectedOnThis.GetArea();
            double tol = Math.Max(a, b) * 1e-5;
            return Math.Abs(a - b) <= tol;
        }

        static bool IsSharedOuterFirstFaceOnAnyGraphEdge(
            int nodeIndex,
            List<BendEdge> graphEdges,
            Face firstFace,
            out BendEdge? matchedEdge)
        {
            matchedEdge = null;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA != nodeIndex && ge.NodeB != nodeIndex)
                    continue;
                if (!IsGraphConnectedOuterFirstFaceOnEdge(nodeIndex, ge, firstFace))
                    continue;
                matchedEdge = ge;
                return true;
            }

            return false;
        }

        /// <summary>尝试将一级—二级候选加入列表；返回 true 表示已加入。</summary>
        static bool TryCollectCrossBendSecondaryCandidate(
            BendNode node,
            Face firstFace,
            Face secFace,
            Face? connectedOnNeighbor,
            double[] axis,
            string candTag,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            Face sourceFirstFace,
            string neighborCtx,
            bool requireOppositeArcSource,
            ref int diagSameSide,
            Face? bridgeArcFace)
        {
            if (secFace == null || firstFace == null)
                return false;
            if (IsSameFace(secFace, firstFace))
                return false;
            if (connectedOnNeighbor != null && IsSameFace(secFace, connectedOnNeighbor))
                return false;
            if (FacesIntersect(firstFace, secFace))
                return false;
            if (!((Surface)secFace.GetSurface()).IsPlane())
                return false;

            diagScanned++;

            if (requireOppositeArcSource && !IsCrossArcOppositeSecondarySource(firstFace, sourceFirstFace))
            {
                diagSameSide++;
                return false;
            }

            var pairKey = GetFacePairKey(firstFace, secFace, CrossArcFirstSecondaryLevel);
            if (dimensionedPairs.Contains(pairKey))
            {
                Console.WriteLine(
                    $"跳过已标注组合（跨折弯）：本节点一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ {candTag} 二级 {secFace.GetArea() * 1000000:F2} mm^2");
                AddReason(reasonStats, "跨折弯_跳过已标注组合", nodeCtx);
                return false;
            }

            TryResolveCrossArcStepDistance(
                firstFace, secFace, sourceFirstFace, axis, out var dist, out var parallel, out var usedSourceStepDist);
            if (parallel)
            {
                double dMm = dist * 1000;
                if (diagNearestParallelDistMm == null || Math.Abs(dMm - 20) < Math.Abs(diagNearestParallelDistMm.Value - 20))
                    diagNearestParallelDistMm = dMm;
            }

            if (dist < _crossBendStepMinDistM)
            {
                diagTooClose++;
                return false;
            }

            if (!parallel)
            {
                diagNotParallel++;
                return false;
            }

            foreach (var existing in candidates)
            {
                if (IsSameFace(existing.secFace, secFace))
                    return false;
            }

            LogCrossArcDistanceBreakdown(
                $"{nodeCtx}·二级{FormatOuterFirstFaceAreaMm2(secFace)}", firstFace, secFace, sourceFirstFace, axis, dist);

            candidates.Add((secFace, CrossArcFirstSecondaryLevel, pairKey, dist, sourceFirstFace, neighborCtx));
            return true;
        }

        /// <summary>约 90° 一级—三级面：优先 5～100 mm 台阶面距（常见 ~20 mm），剔除仅因法向展开距过大而误入的候选。</summary>
        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterCrossArcSecondariesByStepBand(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            const double nominalStepM = 0.02;
            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < _crossBendStepMinDistM)
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return candidates.OrderBy(c => Math.Abs(c.dist - nominalStepM)).ToList();

            var inStepBand = parallel
                .Where(c => c.dist >= FaceDistStepPerpMinM && c.dist <= FaceDistStepPerpMaxM)
                .ToList();
            var pool = inStepBand.Count > 0 ? inStepBand : parallel.Where(c => c.dist < 0.15).ToList();
            if (pool.Count == 0)
                pool = parallel;

            var kept = pool
                .OrderBy(c => Math.Abs(c.dist - nominalStepM))
                .ThenByDescending(c => IsTypicalCrossArcStepSecondaryArea(c.secFace))
                .ThenByDescending(c => GetFaceAreaMm2(c.secFace))
                .ToList();
            int dropped = candidates.Count - kept.Count;
            if (dropped > 0 || inStepBand.Count > 0)
            {
                var best = kept[0];
                Console.WriteLine(
                    $"  [一级—三级面] 外一级面保留台阶带候选 {kept.Count} 组（{FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm，首选 {best.dist * 1000:F2} mm，剔除 {dropped} 组）");
            }

            return kept;
        }

        static int CompareCrossArcByStepDistance(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
        {
            const double nominalStepM = 0.02;
            bool aIn = a.dist >= FaceDistStepPerpMinM && a.dist <= FaceDistStepPerpMaxM;
            bool bIn = b.dist >= FaceDistStepPerpMinM && b.dist <= FaceDistStepPerpMaxM;
            if (aIn != bIn)
                return bIn.CompareTo(aIn);
            bool aTyp = IsTypicalCrossArcStepSecondaryArea(a.secFace);
            bool bTyp = IsTypicalCrossArcStepSecondaryArea(b.secFace);
            if (aTyp != bTyp)
                return bTyp.CompareTo(aTyp);
            int byStep = Math.Abs(a.dist - nominalStepM).CompareTo(Math.Abs(b.dist - nominalStepM));
            if (byStep != 0)
                return byStep;
            return GetFaceAreaMm2(b.secFace).CompareTo(GetFaceAreaMm2(a.secFace));
        }

        /// <summary>
        /// 两面间距（米）：平行面台阶用法向距；共面平行用法向面内区间与顶点最小距（536/350）。
        /// </summary>
        static double FaceToFaceDistance(Face faceA, Face faceB, double[]? bendAxis = null, bool innerFirstToSecond = false)
        {
            bool aPlane = ((Surface)faceA.GetSurface()).IsPlane();
            bool bPlane = ((Surface)faceB.GetSurface()).IsPlane();

            if (aPlane && bPlane)
            {
                double dPerp = double.NaN;
                if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                    TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                    dPerp = dBtoA;
                if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                    TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                    dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

                bool parallel = ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg);

                // 节点内外一级—二级：标注面距 = 两平行面法向间距（台阶），不用板长 536/568
                if (innerFirstToSecond && parallel && !double.IsNaN(dPerp))
                    return dPerp;

                double dIn = TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis);
                double dInPlane = parallel && dPerp < CoplanarPlanePerpTolM
                    ? MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB)
                    : 0;
                double dMinVtx = parallel && dPerp < CoplanarPlanePerpTolM
                    ? MinVertexSeparationBetweenFacesM(faceA, faceB)
                    : 0;

                return PickParallelPlaneFaceDistanceM(dPerp, dIn, dInPlane, dMinVtx, parallel);
            }

            var ra = GetFaceRepresentativePoint(faceA);
            var rb = GetFaceRepresentativePoint(faceB);
            if (ra == null || rb == null) return 0;
            return Distance3D(ra, rb);
        }

        /// <summary>
        /// 收集落在台阶带 5～100 mm 内的分解面距分量（法向/沿折弯/面内/顶点）。
        /// </summary>
        static void CollectStepBandFaceDistanceComponents(
            double dPerp,
            double dAlong,
            double dInPlane,
            double dMinVtx,
            List<double> dest)
        {
            if (IsStepBandDistanceM(dPerp)) dest.Add(dPerp);
            if (IsStepBandDistanceM(dAlong)) dest.Add(dAlong);
            if (IsStepBandDistanceM(dInPlane)) dest.Add(dInPlane);
            if (IsStepBandDistanceM(dMinVtx)) dest.Add(dMinVtx);
        }

        /// <summary>
        /// 节点间台阶面距：法向距很小时优先沿折弯/面内主台阶；否则在台阶带内取最接近 ~20 mm 者。
        /// </summary>
        static double SelectPreferredInterNodeStepDistanceM(
            double dPerp,
            double dAlong,
            double dInPlane,
            double dMinVtx,
            double dPicked)
        {
            const double nominalStepM = 0.02;

            static void AddSpan(double d, List<double> dest)
            {
                if (IsInterNodeSpanPreferDistanceM(d) || IsStepBandDistanceM(d))
                    dest.Add(d);
            }

            if (!double.IsNaN(dPerp) && dPerp < InterNodeSmallPerpMaxM)
            {
                // 法向 ~10 mm、顶点跨距 ~161 mm：标板长向跨距，勿用法向 10 mm
                if (dMinVtx >= InterNodeLargeVtxSpanMinM &&
                    dMinVtx <= InterNodeLargeVtxSpanMaxM &&
                    dMinVtx > dPerp + 0.005)
                    return dMinVtx;

                var span = new List<double>();
                AddSpan(dAlong, span);
                AddSpan(dInPlane, span);
                AddSpan(dMinVtx, span);
                AddSpan(dPicked, span);
                if (span.Count > 0)
                    return span.OrderBy(d => Math.Abs(d - nominalStepM)).First();
            }

            var inBand = new List<double>();
            CollectStepBandFaceDistanceComponents(dPerp, dAlong, dInPlane, dMinVtx, inBand);
            if (inBand.Count > 0)
                return inBand.OrderBy(d => Math.Abs(d - nominalStepM)).First();

            var preferSpan = new List<double>();
            AddSpan(dAlong, preferSpan);
            AddSpan(dInPlane, preferSpan);
            AddSpan(dMinVtx, preferSpan);
            if (preferSpan.Count > 0)
                return preferSpan.OrderBy(d => Math.Abs(d - nominalStepM)).First();

            if (!double.IsNaN(dPerp) && dPerp > FaceDistStepPerpMaxM)
            {
                double step = SelectCrossArcStepDistanceM(dPerp, dPicked, dAlong, dInPlane, dMinVtx);
                if (IsStepBandDistanceM(step) || IsInterNodeSpanPreferDistanceM(step))
                    return step;
            }

            return dPicked > 1e-9 ? dPicked : double.NaN;
        }

        /// <summary>
        /// 节点间平行外一级面：台阶带内优先最接近 ~20 mm 的分量；法向距 &gt;100 mm 时再按三级面规则选台阶。
        /// </summary>
        static double FaceToFaceDistanceInterNode(Face faceA, Face faceB, double[]? bendAxis)
        {
            GetParallelPlaneDistanceBreakdownM(
                faceA, faceB, bendAxis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out var dPicked, out var parallel, out _);

            if (!parallel)
                return FaceToFaceDistance(faceA, faceB, bendAxis);

            double chosen = SelectPreferredInterNodeStepDistanceM(dPerp, dAlong, dInPlane, dMinVtx, dPicked);
            if (!double.IsNaN(chosen) && chosen > 1e-9)
                return chosen;

            return FaceToFaceDistance(faceA, faceB, bendAxis);
        }

        /// <summary>
        /// 约 90° 节点内：对每个外圆柱一级面，只保留与其平行且面距落在「最近台阶」容差内的二级面，避免 178/277mm 远距误配对。
        /// </summary>
        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterInnerSecondaryCandidatesToNearestParallelStep(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < _crossBendStepMinDistM)
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();

            double minDist = parallel.Min(c => c.dist);
            double maxKeep = minDist + InnerSecondaryNearestStepSlackM;
            var kept = parallel.Where(c => c.dist <= maxKeep).ToList();
            if (kept.Count == 0)
                kept.Add(parallel.OrderBy(c => c.dist).First());

            int dropped = candidates.Count - kept.Count;
            if (dropped > 0)
            {
                Console.WriteLine(
                    $"  [跨折弯一级—二级] 外一级面仅保留最近平行台阶 {kept.Count} 组（最小面距 {minDist * 1000:F1} mm，容差 {InnerSecondaryNearestStepSlackM * 1000:F1} mm，剔除远距 {dropped} 组）");
            }

            return kept;
        }

        /// <summary>跨折弯一级—二级候选排序：近距优先。</summary>
        static int CompareCrossBendDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
            => a.dist.CompareTo(b.dist);

        /// <summary>节点内一级—二级候选排序：近距优先（一级面间已不在此列表，见 ProcessBendNode 独立阶段）。</summary>
        static int CompareNodeDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) b)
        {
            bool aFf = a.level == "一级面间";
            bool bFf = b.level == "一级面间";
            if (aFf != bFf)
                return aFf ? 1 : -1;
            // 节点内一级—二级：近距（台阶 20～40）优先，避免先试 245/568 的错误远距配对
            if (!aFf)
                return a.dist.CompareTo(b.dist);
            return a.dist.CompareTo(b.dist);
        }

        /// <summary>
        /// 外圆柱一级面是否与内圆柱相邻（与内圆柱共棱，但可能同时贴外圆柱，不能单独作为内弧一级面）。
        /// </summary>
        static bool IsInnerCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.InnerCylinderFace != null && FacesIntersect(firstLevelFace, node.InnerCylinderFace);

        static bool IsFaceAmongOuterFirstLevels(IReadOnlyList<Face> outerFirstLevelFaces, Face face)
        {
            if (face == null || outerFirstLevelFaces == null)
                return false;
            foreach (var f in outerFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 内弧一级面：优先取面积明显小于外一级面的法兰（边线折弯 1996 vs 2823）；
        /// 外一级列表若混入小面，用 Max 面积作阈值；再按面积分档取「面数≥2 的最小档」。
        /// </summary>
        static List<Face> BuildInnerArcFirstLevelFaceList(
            List<Face> allFirstLevelFaces,
            List<Face> outerFirstLevelFaces,
            List<Face> innerSourcedFirstLevelFaces)
        {
            var list = new List<Face>();
            void TryAdd(Face? f, bool skipOuterListCheck = false)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    return;
                if (!skipOuterListCheck && IsFaceAmongOuterFirstLevels(outerFirstLevelFaces, f))
                    return;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    return;
                list.Add(f);
            }

            var planes = allFirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList() ?? new List<Face>();

            // 阈值用外一级 Max（外列表若含 1996+2823，Min 会把 2823 也选进来）
            if (outerFirstLevelFaces.Count > 0 && planes.Count >= 2)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: true);
                }

                if (list.Count >= 2)
                    return list;
                list.Clear();
            }

            // 边线折弯：四个一级面两档面积（1996×2、2823×2）→ 取最小档且不少于 2 面
            if (planes.Count >= 2)
            {
                foreach (var g in planes
                             .GroupBy(f => Math.Round(f.GetArea() * 1000000, 0))
                             .OrderBy(x => x.Key))
                {
                    var faces = g.ToList();
                    if (faces.Count < 2)
                        continue;
                    list.Clear();
                    foreach (var f in faces)
                        TryAdd(f, skipOuterListCheck: true);
                    if (list.Count >= 2)
                        return list;
                }
                list.Clear();
            }

            foreach (var f in innerSourcedFirstLevelFaces)
                TryAdd(f);

            if (list.Count < 2 && outerFirstLevelFaces.Count > 0)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: true);
                }
            }

            return list;
        }

        /// <summary>是否为构建阶段认定的内弧一级面（<see cref="BendNode.InnerFirstLevelFaces"/>）。</summary>
        static bool IsInnerArcFirstLevelFace(
            BendNode node,
            Face firstLevelFace,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            if (node?.InnerFirstLevelFaces == null || firstLevelFace == null)
                return false;

            bool listed = false;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (IsSameFace(f, firstLevelFace) || FacesAreGeometricallySamePlane(f, firstLevelFace))
                {
                    listed = true;
                    break;
                }
            }

            if (!listed)
                return false;
            if (nodeIndex >= 0 && IsGraphConnectedFirstLevelFace(nodeIndex, firstLevelFace, graphEdges))
                return false;
            return true;
        }

        static List<Face> GetInnerArcFirstLevelFaces(
            BendNode node,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            var list = new List<Face>();
            if (node?.InnerFirstLevelFaces == null)
                return list;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (nodeIndex >= 0 && IsGraphConnectedFirstLevelFace(nodeIndex, f, graphEdges))
                    continue;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    continue;
                list.Add(f);
            }

            return list;
        }

        /// <summary>
        /// 节点内两内圆弧一级面间距：非平行面用顶点最小距/面内间隙，避免代表点 3D 弦长误筛或误校验。
        /// </summary>
        static double FaceToFaceDistanceForInnerInnerPair(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (faceA == null || faceB == null)
                return 0;

            if (ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return FaceToFaceDistance(faceA, faceB, bendAxis);

            double dMinVtx = MinVertexSeparationBetweenFacesM(faceA, faceB);
            double dInPlane = MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB);

            double dPerp = double.NaN;
            if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                dPerp = dBtoA;
            if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

            double dAlong = TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis);

            // 面内最大投影间隙可达 141mm+，非折弯开口标注距
            const double maxInPlaneOpeningM = 0.12;
            if (dInPlane > maxInPlaneOpeningM)
                dInPlane = 0;
            if (dAlong > maxInPlaneOpeningM)
                dAlong = 0;

            // 非平行（如边线折弯 2823↔1996）：顶点最小距常为共棱噪声(~0.37mm)，开口距取面内/沿折弯/法向较大者
            double alongOpening = Math.Max(dInPlane, dAlong);
            if (!double.IsNaN(dPerp) && dPerp > alongOpening && dPerp <= maxInPlaneOpeningM)
                alongOpening = dPerp;
            if (alongOpening > 0.005)
                return alongOpening;
            if (dMinVtx > 0.005)
                return dMinVtx;

            return FaceToFaceDistance(faceA, faceB, bendAxis);
        }

        /// <summary>
        /// 非平行一级面间：用候选棱中点 3D 距估期望面距（常见 25～55 mm），避免 141 mm 级面内跨距误校验。
        /// </summary>
        static bool TryEstimateInnerInnerEdgeEdgeDistanceM(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> edgesA,
            List<Edge> edgesB,
            out double distM)
        {
            distM = 0;
            var samples = new List<(double sep, double errToEdgeLen)>();

            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(ea, out _, out _, out var lenA))
                    continue;

                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var ma) || ma == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var mb) || mb == null)
                        continue;
                    if (!TryGetEdgeLineEndpointsModel(eb, out _, out _, out var lenB))
                        continue;

                    double sepMid = Distance3D(ma, mb);
                    double sepEdge = MinVertexSeparationBetweenEdgesM(ea, eb, out _, out _);
                    double sep = sepMid;
                    if (sepEdge > 1e-6 && (sepMid < 1e-6 || sepEdge < sepMid))
                        sep = sepEdge;
                    if (sep < 0.008 || sep > 0.2)
                        continue;

                    double refLen = Math.Min(lenA, lenB);
                    samples.Add((sep, Math.Abs(sep - refLen)));
                }
            }

            if (samples.Count == 0)
                return false;

            var inBand = samples
                .Where(s => s.sep >= 0.02 && s.sep <= 0.08)
                .OrderBy(s => s.errToEdgeLen)
                .ToList();
            if (inBand.Count > 0)
            {
                distM = inBand[0].sep;
                return true;
            }

            distM = samples.OrderBy(s => s.sep).First().sep;
            return true;
        }

        /// <summary>
        /// 非约 90° 节点内一级面间：两侧各一张一级面。边线折弯为图邻接大面(如 2823)+内法兰小面(如 1996)。
        /// </summary>
        static bool TryResolveInnerInnerFirstLevelPair(
            BendNode node,
            int nodeIndex,
            List<BendEdge>? graphEdges,
            out Face? faceLarge,
            out Face? faceSmall)
        {
            faceLarge = faceSmall = null;
            var planes = node.FirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList();
            if (planes == null || planes.Count < 2)
                return false;

            Face? MatchInPlanes(Face? refFace)
            {
                if (refFace == null)
                    return null;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, refFace) || FacesAreGeometricallySamePlane(f, refFace))
                        return f;
                }

                return null;
            }

            Face? graphConnected = null;
            if (graphEdges != null)
            {
                foreach (var ge in graphEdges)
                {
                    if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null)
                        graphConnected = ge.ConnectedFirstFaceA;
                    else if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null)
                        graphConnected = ge.ConnectedFirstFaceB;
                }
            }

            var largeFace = MatchInPlanes(graphConnected);
            if (largeFace != null)
            {
                double largeA = largeFace.GetArea();
                Face? bestSmall = null;
                double bestScore = double.MaxValue;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, largeFace) || FacesAreGeometricallySamePlane(f, largeFace))
                        continue;
                    if (f.GetArea() >= largeA * 0.92)
                        continue;

                    double d = FaceToFaceDistanceForInnerInnerPair(largeFace, f, node.Axis);
                    bool adjacent = FacesIntersect(largeFace, f);
                    double score = adjacent ? d : d + 0.5;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestSmall = f;
                    }
                }

                if (bestSmall != null)
                {
                    faceLarge = largeFace;
                    faceSmall = bestSmall;
                    return true;
                }
            }

            var byArea = planes.OrderBy(f => f.GetArea()).ToList();
            faceSmall = byArea[0];
            faceLarge = byArea[byArea.Count - 1];
            if (FacesAreGeometricallySamePlane(faceLarge, faceSmall))
            {
                if (byArea.Count < 2)
                    return false;
                faceLarge = byArea[byArea.Count - 1];
                faceSmall = byArea[byArea.Count - 2];
            }

            return faceLarge != null && faceSmall != null &&
                   !FacesAreGeometricallySamePlane(faceLarge, faceSmall);
        }

        static double GetInnerInnerPairMaxRepresentativeDistM(BendNode node)
        {
            double maxRepDist = InnerInnerPairDistFloorM;
            if (node.InnerCylinderFace != null &&
                TryGetCylinderData(node.InnerCylinderFace, out _, out _, out var innerRad) &&
                innerRad > 1e-9)
                maxRepDist = Math.Max(InnerInnerPairDistFloorM, innerRad * InnerInnerPairDistPerInnerRadius);
            return maxRepDist;
        }

        /// <summary>
        /// 若另一外圆柱一级面已与「来自不同内圆弧一级面」的二级面完成边—边一级—二级标注（且该二级面未再走内弧点路径），
        /// 则当前外一级面与对侧二级面不再走内弧中点—边，避免与对称侧已标尺寸重复。
        /// </summary>
        static bool ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
            BendNode node,
            Face currentOuterFirst,
            Face currentCandSourceInner,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            HashSet<string> dimensionedPairs)
        {
            if (node.InnerCylinderFace == null) return false;
            if (IsInnerCylinderAdjacentFirstLevel(node, currentOuterFirst)) return false;

            foreach (var fo in firstLevelFaces)
            {
                if (ReferenceEquals(fo, currentOuterFirst)) continue;
                if (IsInnerCylinderAdjacentFirstLevel(node, fo)) continue;

                foreach (var item in secondaryFaces)
                {
                    if (ReferenceEquals(item.sourceFirstFace, fo)) continue;

                    var pk = GetFacePairKey(fo, item.face, item.level);
                    if (!dimensionedPairs.Contains(pk)) continue;

                    var arcK = GetFacePairKey(node.InnerCylinderFace, item.face, InnerArcPointSecondaryDedupeLevel);
                    if (dimensionedPairs.Contains(arcK)) continue;

                    if (!ReferenceEquals(item.sourceFirstFace, currentCandSourceInner))
                        return true;
                }
            }

            return false;
        }

        static double[]? GetFaceRepresentativePoint(Face face)
        {
            if (TryGetFaceInteriorPoint(face, out var interior) && interior != null)
                return interior;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var v = (Vertex)e.GetStartVertex();
                if (v == null) continue;
                var pt = (double[])v.GetPoint();
                if (pt != null && pt.Length >= 3) return new[] { pt[0], pt[1], pt[2] };
            }

            return null;
        }

        static double Distance3D(double[] a, double[] b)
        {
            var dx = a[0] - b[0];
            var dy = a[1] - b[1];
            var dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>
        /// 从一级面邻接面解析三级平面；<paramref name="bridgeArcFace"/> 为路径上首个圆柱/圆弧（判定内外侧）。
        /// </summary>
        static bool TryResolvePlaneSecondaryFaceThroughCylinder(
            Face sourceFirstFace,
            Face? adjacentFace,
            double[] axis,
            out Face? resolvedPlane,
            out Face? bridgeArcFace,
            HashSet<Face>? visited = null)
        {
            resolvedPlane = null;
            bridgeArcFace = null;
            if (adjacentFace == null || adjacentFace == sourceFirstFace)
                return false;

            visited ??= new HashSet<Face>(new ReferenceEqualityComparer<Face>());
            if (!visited.Add(adjacentFace))
                return false;

            Surface surf;
            try
            {
                surf = (Surface)adjacentFace.GetSurface();
            }
            catch
            {
                return false;
            }

            if (surf.IsPlane())
            {
                resolvedPlane = adjacentFace;
                return true;
            }

            if (!surf.IsCylinder())
                return false;

            foreach (Edge e in (object[])adjacentFace.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine())
                    continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                if (!IsParallel(edgeDir, axis))
                    continue;

                foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                {
                    if (f == null || f == adjacentFace)
                        continue;
                    if (TryResolvePlaneSecondaryFaceThroughCylinder(
                            sourceFirstFace, f, axis, out var plane, out var bridge, visited))
                    {
                        resolvedPlane = plane;
                        bridgeArcFace = bridge ?? adjacentFace;
                        return true;
                    }
                }
            }

            return false;
        }

        static Face? ResolvePlaneSecondaryFaceThroughCylinder(
            Face sourceFirstFace,
            Face? adjacentFace,
            double[] axis,
            HashSet<Face>? visited = null) =>
            TryResolvePlaneSecondaryFaceThroughCylinder(
                sourceFirstFace, adjacentFace, axis, out var plane, out _, visited)
                ? plane
                : null;

        static int CollectFirstLevelFacesFromCylinder(Face cylFace, double[] axis, List<Face> firstLevelFaces, List<Face>? sourceFacesCollector = null)
        {
            int parallelCount = 0;
            foreach (Edge e in (object[])cylFace.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                if (!IsParallel(edgeDir, axis)) continue;

                parallelCount++;
                foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                {
                    if (f == cylFace) continue;
                    if (!firstLevelFaces.Contains(f))
                        firstLevelFaces.Add(f);

                    if (sourceFacesCollector != null && !sourceFacesCollector.Contains(f))
                        sourceFacesCollector.Add(f);
                }
            }
            return parallelCount;
        }

        static bool IsParallel(double[] a, double[] b)
        {
            double dot = Math.Abs(a[0] * b[0] + a[1] * b[1] + a[2] * b[2]);
            double ma = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            double mb = Math.Sqrt(b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
            return Math.Abs(dot - ma * mb) < 0.001;
        }

        /// <summary>直线棱方向是否与折弯圆柱轴线平行（此类棱不用于边—边/SelectByRay 标注）。</summary>
        static bool IsEdgeParallelToBendAxis(Edge? edge, double[]? axis)
        {
            if (edge == null || axis == null)
                return false;
            var c = (Curve)edge.GetCurve();
            if (c == null || !c.IsLine())
                return false;
            var lineParams = (double[])c.LineParams;
            var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
            return IsParallel(edgeDir, axis);
        }

        static List<Edge> FilterEdgesNotParallelToBendAxis(IEnumerable<Edge> edges, double[]? axis)
        {
            if (axis == null)
                return edges.Where(e => e != null).ToList();
            return edges.Where(e => e != null && !IsEdgeParallelToBendAxis(e, axis)).ToList();
        }

        /// <summary>
        /// 折弯主圆柱轴线是否垂直于当前工程图视图所在平面（与视线/投影方向平行）。
        /// 与 <see cref="GetPlacement"/> 一致：取 <see cref="View.ModelToViewTransform"/> 旋转子矩阵第三行作为视图平面法向在模型中的方向。
        /// </summary>
        static bool IsBendAxisNormalToDrawingViewPlane(double[] bendAxis, double[] modelToViewArrayData)
        {
            if (bendAxis == null || modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;
            var planeN = new[] { modelToViewArrayData[6], modelToViewArrayData[7], modelToViewArrayData[8] };
            if (NormalizeVector3(planeN) == null)
                return false;
            return IsParallel(bendAxis, planeN);
        }

        static bool TryGetDrawingViewPlaneUnitNormal(double[]? modelToViewArrayData, out double[]? unitNormal)
        {
            unitNormal = null;
            if (modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;
            unitNormal = NormalizeVector3(new[]
            {
                modelToViewArrayData[6],
                modelToViewArrayData[7],
                modelToViewArrayData[8]
            });
            return unitNormal != null;
        }

        static double EdgeDirectionAbsCosViewNormal(double[] edgeDir, double[]? viewPlaneUnitNormal)
        {
            if (viewPlaneUnitNormal == null) return 0.5;
            var u = NormalizeVector3(edgeDir);
            if (u == null) return 1.0;
            return Math.Abs(u[0] * viewPlaneUnitNormal[0] + u[1] * viewPlaneUnitNormal[1] + u[2] * viewPlaneUnitNormal[2]);
        }

        static double[]? TryGetViewPlaneNormal(double[]? xformData)
        {
            TryGetDrawingViewPlaneUnitNormal(xformData, out var n);
            return n;
        }

        static double[]? NormalizeVector3(double[] v)
        {
            double m = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (m < 1e-12) return null;
            return new[] { v[0] / m, v[1] / m, v[2] / m };
        }

        /// <summary>
        /// 两内圆弧一级面边—边专用：只保留与折弯轴线**明显不平行**的直棱，并按与轴线夹角从「更接近垂直」优先排序（再按长度），避免优先选沿折弯方向的长边。
        /// </summary>
        static List<Edge> GetEdgesForInnerInnerDimension(
            Face face,
            double[] axis,
            string faceLevel,
            ISldWorks swApp = null,
            View view = null)
        {
            var candidates = new List<(Edge edge, double len, double absCos, bool visible)>();
            var axisU = NormalizeVector3(axis);
            if (axisU == null)
                return GetEdgesForDimension(face, axis, faceLevel, false, swApp, view);

            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;
                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                var edgeU = NormalizeVector3(edgeDir);
                if (edgeU == null) continue;

                double absCos = Math.Abs(edgeU[0] * axisU[0] + edgeU[1] * axisU[1] + edgeU[2] * axisU[2]);
                if (absCos > InnerInnerEdgeMaxAbsCosAxis)
                    continue;

                c.GetEndParams(out var t0, out var t1, out _, out _);
                double len = Math.Abs(t1 - t0);
                if (len < InnerInnerMinEdgeLengthM)
                    continue;
                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                candidates.Add((e, len, absCos, vis));
            }

            if (rankByVisibility)
            {
                candidates.Sort((a, b) =>
                {
                    if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }
            else
            {
                candidates.Sort((a, b) =>
                {
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            foreach (var item in candidates)
                Console.WriteLine($"  {label}候选标注边(内一级面间·与轴非平行优先)，长度: {item.len * 1000:F2} mm");

            if (candidates.Count == 0)
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine()) continue;
                    c.GetEndParams(out var t0, out var t1, out _, out _);
                    double len = Math.Abs(t1 - t0);
                    if (len < InnerInnerMinEdgeLengthM)
                        continue;
                    bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                    candidates.Add((e, len, 1.0, vis));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) =>
                    {
                        if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                        return b.len.CompareTo(a.len);
                    });
                    Console.WriteLine($"  {label}与轴平行棱回退，共 {candidates.Count} 条");
                }
            }

            if (candidates.Count == 0)
                Console.WriteLine($"  {label}未找到与折弯轴线足够偏离的直边");

            return candidates.Select(x => x.edge).ToList();
        }

        static double PointToAxisDistance(double[] point, double[] axisCenter, double[] axisDir)
        {
            // 计算点到轴线的距离
            // 向量从轴线中心指向点
            double[] v = { point[0] - axisCenter[0], point[1] - axisCenter[1], point[2] - axisCenter[2] };
            
            // 投影到轴线方向
            double dot = v[0] * axisDir[0] + v[1] * axisDir[1] + v[2] * axisDir[2];
            double axisLen = Math.Sqrt(axisDir[0] * axisDir[0] + axisDir[1] * axisDir[1] + axisDir[2] * axisDir[2]);
            double proj = dot / axisLen;
            
            // 投影点
            double[] projPoint = {
                axisCenter[0] + proj * axisDir[0] / axisLen,
                axisCenter[1] + proj * axisDir[1] / axisLen,
                axisCenter[2] + proj * axisDir[2] / axisLen
            };
            
            // 距离
            double dx = point[0] - projPoint[0];
            double dy = point[1] - projPoint[1];
            double dz = point[2] - projPoint[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        static bool TryGetCylinderData(Face face, out double[] center, out double[] axis, out double radius)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;

            if (face == null) return false;

            var s = (Surface)face.GetSurface();
            if (s == null || !s.IsCylinder()) return false;

            var p = (double[])s.CylinderParams;
            if (p == null || p.Length < 7) return false;

            center = new[] { p[0], p[1], p[2] };
            axis = new[] { p[3], p[4], p[5] };
            radius = p[6];
            return true;
        }

        static void SaveBendGraphAsJson(List<BendNode> nodes, List<BendEdge> edges)
        {
            try
            {
                var dump = new BendGraphDump
                {
                    CreatedAt = DateTime.Now,
                    NodeCount = nodes.Count,
                    EdgeCount = edges.Count
                };

                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    var nodeObj = new
                    {
                        index = i,
                        featureName = n.BendFeature?.Name ?? "",
                        mainCylinderAreaMm2 = n.MainCylinderFace != null ? n.MainCylinderFace.GetArea() * 1000000 : 0,
                        innerRadiusMm = TryGetCylinderRadiusMm(n.InnerCylinderFace),
                        outerRadiusMm = TryGetCylinderRadiusMm(n.OuterCylinderFace),
                        firstLevelFaceAreasMm2 = n.FirstLevelFaces.Select(f => Math.Round(f.GetArea() * 1000000, 3)).ToList()
                    };
                    dump.Nodes.Add(nodeObj);
                }

                foreach (var e in edges)
                {
                    string nameA = e.NodeA >= 0 && e.NodeA < nodes.Count ? (nodes[e.NodeA].BendFeature?.Name ?? "") : "";
                    string nameB = e.NodeB >= 0 && e.NodeB < nodes.Count ? (nodes[e.NodeB].BendFeature?.Name ?? "") : "";
                    var edgeObj = new
                    {
                        nodeA = e.NodeA,
                        nodeB = e.NodeB,
                        featureNameA = nameA,
                        featureNameB = nameB,
                        connectedFaceAAreaMm2 = e.ConnectedFirstFaceA != null ? Math.Round(e.ConnectedFirstFaceA.GetArea() * 1000000, 3) : 0,
                        connectedFaceBAreaMm2 = e.ConnectedFirstFaceB != null ? Math.Round(e.ConnectedFirstFaceB.GetArea() * 1000000, 3) : 0
                    };
                    dump.Edges.Add(edgeObj);
                }

                // SolidWorks 宿主下勿用硬编码源码路径；与 new_drw 一致，写到当前程序集所在目录
                var outPath = Path.Combine(GetBendDimPluginDirectory(), "bend_graph.json");
                var json = JsonConvert.SerializeObject(dump, Formatting.Indented);
                File.WriteAllText(outPath, json);
                Console.WriteLine($"折弯图已保存: {outPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"保存折弯图JSON失败: {ex.Message}");
            }
        }

        static double TryGetCylinderRadiusMm(Face? face)
        {
            if (face == null) return 0;
            if (!TryGetCylinderData(face, out _, out _, out var radius)) return 0;
            return Math.Round(radius * 1000, 3);
        }

        static string GetPlacement(Face face, double[] xf)
        {
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return "none";
            var p = (double[])s.PlaneParams;
            double nx = Math.Abs(p[0]), ny = Math.Abs(p[1]), nz = Math.Abs(p[2]);

            if (nx > ny && nx > nz)
                return Math.Round(xf[0]) != 0 ? "h" : (Math.Round(xf[1]) != 0 ? "v" : "none");
            if (ny > nx && ny > nz)
                return Math.Round(xf[3]) != 0 ? "h" : (Math.Round(xf[4]) != 0 ? "v" : "none");
            if (nz > nx && nz > ny)
                return Math.Round(xf[6]) != 0 ? "h" : (Math.Round(xf[7]) != 0 ? "v" : "none");
            return "none";
        }

        /// <summary>棱是否为两面交界的公共直线棱。</summary>
        static bool EdgeIsSharedWithFace(Edge edge, Face otherFace)
        {
            if (edge == null || otherFace == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (adj != null && adj == otherFace)
                    return true;
            }

            return false;
        }

        /// <summary>棱若也贴在内弧一级面上，则从外一级标注候选中剔除（避免 28 mm 标到内侧）。</summary>
        static bool EdgeIsOnInnerArcFirstLevelFace(BendNode node, Edge edge)
        {
            if (node?.InnerFirstLevelFaces == null || edge == null)
                return false;
            foreach (var inner in node.InnerFirstLevelFaces)
            {
                if (EdgeIsAdjacentToFace(edge, inner))
                    return true;
            }

            return false;
        }

        static int PruneEdgesOnInnerArcFirstLevelFaces(BendNode node, Face hostFace, List<Edge> edges)
        {
            if (node == null || edges == null || hostFace == null ||
                !IsOuterCylinderFirstLevelFace(node, hostFace))
                return 0;

            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsOnInnerArcFirstLevelFace(node, edges[i]))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }

        /// <summary>从候选中移除与对侧面的公共棱，仅保留本面上非交界棱。</summary>
        static int PruneEdgesSharedWithOtherFace(List<Edge> edges, Face otherFace)
        {
            if (edges == null || otherFace == null) return 0;
            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsSharedWithFace(edges[i], otherFace))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }

        /// <summary>两平面相交的公共直线棱（一级面—二级面交界，不参与标注候选）。</summary>
        static List<Edge> CollectSharedLineEdgesBetweenFaces(Face faceA, Face faceB)
        {
            var list = new List<Edge>();
            var seen = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());
            if (faceA == null || faceB == null) return list;

            foreach (Edge e in (object[])faceA.GetEdges())
            {
                if (e == null) continue;
                var c = (Curve)e.GetCurve();
                if (c == null || !c.IsLine()) continue;
                foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                {
                    if (adj != null && adj == faceB && seen.Add(e))
                    {
                        list.Add(e);
                        break;
                    }
                }
            }

            return list;
        }

        static void LogExcludedSharedEdgesBetweenFaces(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> candidatesA,
            List<Edge> candidatesB)
        {
            int removedA = PruneEdgesSharedWithOtherFace(candidatesA, faceB);
            int removedB = PruneEdgesSharedWithOtherFace(candidatesB, faceA);
            var shared = CollectSharedLineEdgesBetweenFaces(faceA, faceB);
            if (shared.Count == 0 && removedA == 0 && removedB == 0)
                return;

            Console.WriteLine(
                $"  [一级—二级] 排除公共棱 {shared.Count} 条（仅用各面非交界棱；一级候选 -{removedA}，二级候选 -{removedB}）");
            foreach (var e in shared)
            {
                if (!TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var len)) continue;
                bool vis = FindVisibleEdge(swApp, view, e) != null;
                string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e) ? "·视图中为点(边线)" : "";
                if (TryGetEdgeProjectionLengths(swApp, view, e, out var lm, out var l2))
                {
                    Console.WriteLine(
                        $"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn} " +
                        $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm) " +
                        $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                        $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
                }
                else
                    Console.WriteLine($"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn}");
            }
        }

        /// <summary>
        /// 获取面上用于尺寸标注的直边候选。默认排除与折弯轴线平行的棱；传入 <paramref name="view"/> 时收集全部直线棱并按「能否匹配可见边」优先排序（适配展开图坐标与折叠 BREP 不一致）。
        /// </summary>
    }
}
