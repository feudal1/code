using System;
using System.Collections.Generic;
using System.Diagnostics;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 选中面上最短两条直线边：沿边可取一段参考线段（≤10mm）；再在每条边上以边为「宽」边、
    /// 垂直于边朝另一边的方向画 10×3 mm 矩形（CreateLine）。较高边一侧矩形朝「远离另一边」外扩（向上），较低边朝相反方向（向下）。
    /// 矩形贴底边的对侧两角（外侧）做直线倒角（沿两邻边各截一段，非圆角），尺寸见 <see cref="ChamferAlongEdgeMm"/>。
    /// 上侧与下侧矩形分两个独立草图绘制（同一面各 InsertSketch 一次）。
    /// 草图坐标与 ModelToSketchTransform 一致时为米：<see cref="SketchManager.CreateLine"/> 优先用米，×1000 仅作备用。
    /// </summary>
    public static class face_shortest_edges_rectangles
    {
        const string LogPrefix = "[face_shortest_edge_rects]";
        const double SegmentLengthMm = 10.0;
        const double RectWidthMm = 10.0;
        const double RectLengthMm = 3.0;
        /// <summary>外侧两角直线倒角：沿每条邻边从角点向内的截距（mm）。过大会按边长自动缩小；≤0 则画直角矩形。</summary>
        const double ChamferAlongEdgeMm = 1.1;

        static void Log(string message)
        {
            string line = $"{LogPrefix} {message}";
            Console.WriteLine(line);
            Debug.WriteLine(line);
        }

        public static void run(ISldWorks swApp, ModelDoc2 swModel)
        {
            Log("开始：最短两边→分两个草图：各 1 条参考线段 + 1 个 10×3mm 矩形（Console→plugin_runtime_log.txt）");

            if (swApp == null || swModel == null)
            {
                Log("中止：swApp 或 swModel 为空");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                Log("中止：当前不是零件文档");
                swApp.SendMsgToUser("请在零件文档中使用本命令。");
                return;
            }

            var selMgr = (SelectionMgr)swModel.SelectionManager;
            if (selMgr == null)
            {
                Log("中止：SelectionMgr 为空");
                swApp.SendMsgToUser("无法获取选择管理器。");
                return;
            }

            Face2? targetFace = null;
            int n = selMgr.GetSelectedObjectCount();
            for (int i = 1; i <= n; i++)
            {
                int t = selMgr.GetSelectedObjectType3(i, -1);
                if (t == (int)swSelectType_e.swSelFACES)
                {
                    targetFace = (Face2)selMgr.GetSelectedObject6(i, -1);
                    break;
                }
            }

            if (targetFace == null)
            {
                Log($"中止：选中项中无面（当前共 {n} 个选中对象）");
                swApp.SendMsgToUser("请先选中一个面。");
                return;
            }

            object[]? edgeObjs;
            try
            {
                edgeObjs = (object[])targetFace.GetEdges();
            }
            catch (Exception ex)
            {
                Log($"GetEdges 异常: {ex.Message}");
                swApp.SendMsgToUser($"无法读取面的边: {ex.Message}");
                return;
            }

            if (edgeObjs == null || edgeObjs.Length < 2)
            {
                Log($"中止：面上边数不足");
                swApp.SendMsgToUser("该面上的边少于 2 条，无法继续。");
                return;
            }

            var edgesWithLen = new List<(Edge edge, double len)>();
            foreach (object o in edgeObjs)
            {
                if (o is not Edge e)
                    continue;
                double len = GetEdgeLengthMeters(e);
                edgesWithLen.Add((e, len));
            }

            if (edgesWithLen.Count < 2)
            {
                Log("中止：未能得到至少 2 条有效边");
                swApp.SendMsgToUser("未能解析该面上的边。");
                return;
            }

            edgesWithLen.Sort((a, b) => a.len.CompareTo(b.len));
            Edge edgeA = edgesWithLen[0].edge;
            Edge edgeB = edgesWithLen[1].edge;
            if (ReferenceEquals(edgeA, edgeB))
            {
                Log("中止：最短两条边引用相同");
                swApp.SendMsgToUser("无法找到两条不同的最短边。");
                return;
            }

            if (!TryGetEdgeVerticesModel(edgeA, out double[]? v0a, out double[]? v1a) ||
                !TryGetEdgeVerticesModel(edgeB, out double[]? v0b, out double[]? v1b))
            {
                Log("中止：无法取得边的两端点（顶点）");
                swApp.SendMsgToUser("无法取得最短两边的端点。");
                return;
            }

            double segM = SegmentLengthMm / 1000.0;
            if (!TryGetCenteredChordSegmentModel(v0a, v1a, segM, out double[]? segA0, out double[]? segA1) ||
                !TryGetCenteredChordSegmentModel(v0b, v1b, segM, out double[]? segB0, out double[]? segB1))
            {
                Log("中止：线段端点计算失败（边可能退化）");
                swApp.SendMsgToUser("无法计算边上的线段端点。");
                return;
            }

            Log(
                $"最短两边长度(m) L1={edgesWithLen[0].len:G9} L2={edgesWithLen[1].len:G9} | " +
                $"参考线段≤{SegmentLengthMm}mm | " +
                $"边A模型 {Vec3Fmt(segA0)} — {Vec3Fmt(segA1)} | 边B {Vec3Fmt(segB0)} — {Vec3Fmt(segB1)}");

            var faceEnt = (Entity)targetFace;

            string modeUpper = "";
            string modeLower = "";
            bool drewUpper = TryDrawHalfSketch(
                swApp, swModel, faceEnt, segA0, segA1, segB0, segB1,
                upperHalf: true, out modeUpper);
            bool drewLower = TryDrawHalfSketch(
                swApp, swModel, faceEnt, segA0, segA1, segB0, segB1,
                upperHalf: false, out modeLower);

            if (drewUpper || drewLower)
            {
                Log(
                    $"完成：{(drewUpper ? $"上侧草图（{modeUpper}）" : "上侧草图失败")} | " +
                    $"{(drewLower ? $"下侧草图（{modeLower}）" : "下侧草图失败")}");
                swApp.SendMsgToUser(
                    $"已在同一面上分两个草图绘制矩形（各含一条参考线段）。上侧：{(drewUpper ? modeUpper : "未完成")}；下侧：{(drewLower ? modeLower : "未完成")}。[face_shortest_edge_rects]");
            }
            else
            {
                Log("两个草图均未成功绘制");
                swApp.SendMsgToUser("绘制失败：两个草图均未完成，详见插件日志。[face_shortest_edge_rects]");
            }
        }

        /// <summary>在同一面上打开新草图，只画上侧或下侧一条参考线 + 一个矩形。</summary>
        static bool TryDrawHalfSketch(
            ISldWorks swApp,
            ModelDoc2 swModel,
            Entity faceEnt,
            double[] segA0,
            double[] segA1,
            double[] segB0,
            double[] segB1,
            bool upperHalf,
            out string modeUsed)
        {
            modeUsed = "";
            string tag = upperHalf ? "上侧矩形草图" : "下侧矩形草图";

            swModel.ClearSelection2(true);
            if (!faceEnt.Select4(false, null))
            {
                Log($"{tag}：Select4 面失败");
                return false;
            }

            try
            {
                swModel.SketchManager.InsertSketch(true);
            }
            catch (Exception ex)
            {
                Log($"{tag}：InsertSketch 异常: {ex.Message}");
                return false;
            }

            if (swModel.SketchManager.ActiveSketch == null)
            {
                Log($"{tag}：InsertSketch 后 ActiveSketch 为空");
                return false;
            }

            var math = swApp.IGetMathUtility();
            if (math == null)
            {
                Log($"{tag}：MathUtility 为空");
                try { swModel.SketchManager.InsertSketch(false); } catch { /* ignore */ }
                return false;
            }

            if (!TryComputeSketchRects(
                    math, swModel, segA0, segA1, segB0, segB1,
                    out double[] skA0, out double[] skA1, out double[] skB0, out double[] skB1,
                    out double[] upper0, out double[] upper1, out double[] lower0, out double[] lower1,
                    out double[] u0, out double[] u1, out double[] u2, out double[] u3,
                    out double[] l0, out double[] l1, out double[] l2, out double[] l3,
                    out bool aIsHigher))
            {
                Log($"{tag}：ModelToSketchTransform 或矩形几何失败");
                try { swModel.SketchManager.InsertSketch(false); } catch { /* ignore */ }
                return false;
            }

            Log(
                $"{tag}：参考线A {Vec3Fmt(skA0)} → {Vec3Fmt(skA1)} | 线B {Vec3Fmt(skB0)} → {Vec3Fmt(skB1)} | " +
                $"分层 上边={(aIsHigher ? "边A" : "边B")}");

            double[] r0 = upperHalf ? upper0 : lower0;
            double[] r1 = upperHalf ? upper1 : lower1;
            double[] q0 = upperHalf ? u0 : l0;
            double[] q1 = upperHalf ? u1 : l1;
            double[] q2 = upperHalf ? u2 : l2;
            double[] q3 = upperHalf ? u3 : l3;

            bool ok = false;
            try
            {
                if (TryDrawSingleSketchGeometry(swModel, r0, r1, q0, q1, q2, q3, drawRefSegment: true, out string mode))
                {
                    modeUsed = mode;
                    ok = true;
                }
                else
                    Log($"{tag}：CreateLine 全部策略失败");
            }
            catch (Exception ex)
            {
                Log($"{tag}：CreateLine 异常: {ex.Message}");
            }
            finally
            {
                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch (Exception ex)
                {
                    Log($"{tag}：InsertSketch(false) 异常: {ex.Message}");
                }
            }

            return ok;
        }

        /// <summary>当前激活草图下，将模型线段变为草图坐标并计算上下矩形四角。</summary>
        static bool TryComputeSketchRects(
            MathUtility math,
            ModelDoc2 swModel,
            double[] segA0,
            double[] segA1,
            double[] segB0,
            double[] segB1,
            out double[] skA0,
            out double[] skA1,
            out double[] skB0,
            out double[] skB1,
            out double[] upper0,
            out double[] upper1,
            out double[] lower0,
            out double[] lower1,
            out double[] u0,
            out double[] u1,
            out double[] u2,
            out double[] u3,
            out double[] l0,
            out double[] l1,
            out double[] l2,
            out double[] l3,
            out bool aIsHigher)
        {
            skA0 = skA1 = skB0 = skB1 = Array.Empty<double>();
            upper0 = upper1 = lower0 = lower1 = Array.Empty<double>();
            u0 = u1 = u2 = u3 = l0 = l1 = l2 = l3 = Array.Empty<double>();
            aIsHigher = false;

            TryModelPointToActiveSketch(math, swModel, segA0, out skA0);
            TryModelPointToActiveSketch(math, swModel, segA1, out skA1);
            TryModelPointToActiveSketch(math, swModel, segB0, out skB0);
            TryModelPointToActiveSketch(math, swModel, segB1, out skB1);

            if (skA0.Length < 3 || skA1.Length < 3 || skB0.Length < 3 || skB1.Length < 3)
                return false;

            double[] midA = Mid3(skA0, skA1);
            double[] midB = Mid3(skB0, skB1);
            aIsHigher = midA[1] > midB[1]
                || (Math.Abs(midA[1] - midB[1]) < 1e-12 && midA[0] >= midB[0]);
            upper0 = aIsHigher ? skA0 : skB0;
            upper1 = aIsHigher ? skA1 : skB1;
            lower0 = aIsHigher ? skB0 : skA0;
            lower1 = aIsHigher ? skB1 : skA1;
            double[] midU = Mid3(upper0, upper1);
            double[] midL = Mid3(lower0, lower1);
            double[] nSep = Sub3(midU, midL);
            double lenSep = Len3(nSep);
            double[] nUp;
            if (lenSep < 1e-12)
                nUp = new double[] { 0, 1, 0 };
            else
                nUp = Scale3(nSep, 1.0 / lenSep);

            double h = RectLengthMm / 1000.0;
            double[] tU = Normalize3(Sub3(upper1, upper0));
            if (Len3(tU) < 1e-12)
                return false;

            BuildInPlanePerpToward(nUp, tU, towardPositiveNUp: true, out double[] perpUp);
            BuildInPlanePerpToward(nUp, tU, towardPositiveNUp: false, out double[] perpDn);

            CornersRect(upper0, upper1, perpUp, h, out u0, out u1, out u2, out u3);
            CornersRect(lower0, lower1, perpDn, h, out l0, out l1, out l2, out l3);
            return true;
        }

        /// <summary>一条参考线 + 一个矩形（底边 + 外侧两角直线倒角，共 6 段）；CreateLine 先试米，再试×1000。</summary>
        static bool TryDrawSingleSketchGeometry(
            ModelDoc2 swModel,
            double[] ref0,
            double[] ref1,
            double[] c0,
            double[] c1,
            double[] c2,
            double[] c3,
            bool drawRefSegment,
            out string modeUsed)
        {
            modeUsed = "";
            (bool meters, bool addDb)[] attempts =
            {
                (true, false),
                (true, true),
                (false, false),
                (false, true),
            };
            foreach (var a in attempts)
            {
                if (TryDrawRectOnce(swModel, ref0, ref1, c0, c1, c2, c3, drawRefSegment, a.meters, a.addDb))
                {
                    modeUsed =
                        $"CreateLine {(a.meters ? "米" : "×1000mm")} AddToDB={a.addDb}" +
                        (drawRefSegment ? " +参考线段" : "");
                    return true;
                }
            }

            return false;
        }

        static bool TryDrawRectOnce(
            ModelDoc2 swModel,
            double[] ra0,
            double[] ra1,
            double[] c0,
            double[] c1,
            double[] c2,
            double[] c3,
            bool drawRefSegment,
            bool sketchMeters,
            bool addToDb)
        {
            try
            {
                swModel.SketchManager.AddToDB = addToDb;
                double[] P(double[] p) => sketchMeters ? p : Scale3(p, 1000.0);

                bool Line(double[] a, double[] b)
                {
                    double[] pa = P(a), pb = P(b);
                    object? o = swModel.SketchManager.CreateLine(pa[0], pa[1], pa[2], pb[0], pb[1], pb[2]);
                    return o != null;
                }

                if (drawRefSegment)
                {
                    if (!Line(ra0, ra1))
                        return false;
                }

                double chamferM = ChamferAlongEdgeMm / 1000.0;
                if (!TryBuildRectSketchSegments(c0, c1, c2, c3, chamferM, out var segs))
                    return false;
                foreach (var (pa, pb) in segs)
                {
                    if (!Line(pa, pb))
                        return false;
                }

                return true;
            }
            finally
            {
                try { swModel.SketchManager.AddToDB = false; } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// c0–c1 为贴参考边的底边；仅在远离底边的两角 c2、c3 做直线倒角。
        /// 返回闭合轮廓的线段列表（顺序连接）。
        /// </summary>
        static bool TryBuildRectSketchSegments(
            double[] c0,
            double[] c1,
            double[] c2,
            double[] c3,
            double chamferAlongEdgeM,
            out List<(double[] p0, double[] p1)> segments)
        {
            segments = new List<(double[], double[])>();
            if (chamferAlongEdgeM <= 1e-15)
            {
                segments.Add((c0, c1));
                segments.Add((c1, c2));
                segments.Add((c2, c3));
                segments.Add((c3, c0));
                return true;
            }

            double len12 = Len3(Sub3(c2, c1));
            double len23 = Len3(Sub3(c3, c2));
            double len30 = Len3(Sub3(c0, c3));
            if (len12 < 1e-15 || len23 < 1e-15 || len30 < 1e-15)
                return false;

            double d2 = Math.Min(chamferAlongEdgeM, Math.Min(len12, len23) * 0.499);
            double d3 = Math.Min(chamferAlongEdgeM, Math.Min(len23, len30) * 0.499);
            const double eps = 1e-11;
            if (d2 + d3 > len23 - eps)
            {
                double s = (len23 - eps) / (d2 + d3);
                d2 *= s;
                d3 *= s;
            }

            if (d2 < 1e-12 || d3 < 1e-12)
            {
                segments.Add((c0, c1));
                segments.Add((c1, c2));
                segments.Add((c2, c3));
                segments.Add((c3, c0));
                return true;
            }

            // c2：沿 c1→c2、c2→c3 各截 d2
            double[] u21 = Normalize3(Sub3(c1, c2));
            double[] u23 = Normalize3(Sub3(c3, c2));
            double[] p2a = Add3(c2, Scale3(u21, d2));
            double[] p2b = Add3(c2, Scale3(u23, d2));
            // c3：沿 c2→c3、c3→c0 各截 d3
            double[] u32 = Normalize3(Sub3(c2, c3));
            double[] u30 = Normalize3(Sub3(c0, c3));
            double[] p3a = Add3(c3, Scale3(u32, d3));
            double[] p3b = Add3(c3, Scale3(u30, d3));

            segments.Add((c0, c1));
            segments.Add((c1, p2a));
            segments.Add((p2a, p2b));
            segments.Add((p2b, p3a));
            segments.Add((p3a, p3b));
            segments.Add((p3b, c0));

            Log(
                $"外侧直线倒角（草图米）：沿边截距 C2={d2 * 1000:G4}mm C3={d3 * 1000:G4}mm | " +
                $"顶边可用长={len23 * 1000:G4}mm");
            return true;
        }

        static void CornersRect(double[] e0, double[] e1, double[] perp, double h, out double[] c0, out double[] c1, out double[] c2, out double[] c3)
        {
            double[] o = Scale3(perp, h);
            c0 = e0;
            c1 = e1;
            c2 = Add3(e1, o);
            c3 = Add3(e0, o);
        }

        /// <summary>在草图平面内、垂直于边切向 t，取指向 ±n_up 一侧的单位法向。</summary>
        static void BuildInPlanePerpToward(double[] nUp, double[] t, bool towardPositiveNUp, out double[] perp)
        {
            double dt = Dot3(nUp, t);
            double[] proj =
            {
                nUp[0] - dt * t[0],
                nUp[1] - dt * t[1],
                nUp[2] - dt * t[2],
            };
            double len = Len3(proj);
            if (len < 1e-12)
                proj = new double[] { -t[1], t[0], 0 };
            len = Len3(proj);
            if (len < 1e-12)
            {
                perp = new double[] { 0, 0, 1 };
                len = 1;
            }
            perp = Scale3(proj, 1.0 / len);
            double dn = Dot3(perp, nUp);
            if (towardPositiveNUp && dn < 0 || !towardPositiveNUp && dn > 0)
                perp = Scale3(perp, -1.0);
        }

        static double[] Mid3(double[] a, double[] b) =>
            new[]
            {
                (a[0] + b[0]) * 0.5,
                (a[1] + b[1]) * 0.5,
                (a[2] + b[2]) * 0.5,
            };

        static double[] Sub3(double[] a, double[] b) =>
            new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };

        static double[] Add3(double[] a, double[] b) =>
            new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };

        static double[] Scale3(double[] a, double s) =>
            new[] { a[0] * s, a[1] * s, a[2] * s };

        static double Dot3(double[] a, double[] b) =>
            a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        static double Len3(double[] v) =>
            Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

        static double[] Normalize3(double[] v)
        {
            double L = Len3(v);
            if (L < 1e-15)
                return new double[] { 1, 0, 0 };
            return Scale3(v, 1.0 / L);
        }

        static string Vec3Fmt(double[] v) =>
            v == null || v.Length < 3 ? "?" : $"({v[0]:G9},{v[1]:G9},{v[2]:G9})";

        static bool TryGetCenteredChordSegmentModel(
            double[] p0,
            double[] p1,
            double segmentLengthM,
            out double[]? a,
            out double[]? b)
        {
            a = b = null;
            double dx = p1[0] - p0[0], dy = p1[1] - p0[1], dz = p1[2] - p0[2];
            double L = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (L < 1e-15)
                return false;
            dx /= L;
            dy /= L;
            dz /= L;
            double mx = (p0[0] + p1[0]) * 0.5;
            double my = (p0[1] + p1[1]) * 0.5;
            double mz = (p0[2] + p1[2]) * 0.5;

            if (L <= segmentLengthM + 1e-12)
            {
                a = new[] { p0[0], p0[1], p0[2] };
                b = new[] { p1[0], p1[1], p1[2] };
                return true;
            }

            double h = segmentLengthM * 0.5;
            a = new[] { mx - dx * h, my - dy * h, mz - dz * h };
            b = new[] { mx + dx * h, my + dy * h, mz + dz * h };
            return true;
        }

        static bool TryGetEdgeVerticesModel(Edge edge, out double[]? p0, out double[]? p1)
        {
            p0 = p1 = null;
            try
            {
                var v1 = edge.GetStartVertex() as Vertex;
                var v2 = edge.GetEndVertex() as Vertex;
                if (v1 == null || v2 == null)
                    return false;
                p0 = (double[])v1.GetPoint();
                p1 = (double[])v2.GetPoint();
                return p0 != null && p1 != null && p0.Length >= 3 && p1.Length >= 3;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetEdgeVerticesModel: {ex.Message}");
                return false;
            }
        }

        static double GetEdgeLengthMeters(Edge edge)
        {
            try
            {
                var v1 = edge.GetStartVertex() as Vertex;
                var v2 = edge.GetEndVertex() as Vertex;
                if (v1 != null && v2 != null)
                {
                    var p1 = (double[])v1.GetPoint();
                    var p2 = (double[])v2.GetPoint();
                    double dx = p2[0] - p1[0], dy = p2[1] - p1[1], dz = p2[2] - p1[2];
                    return Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }

                var c = (Curve)edge.GetCurve();
                if (c == null)
                    return double.MaxValue;

                if (c.IsCircle())
                {
                    c.GetEndParams(out double t0, out double t1, out _, out _);
                    var cp = (double[])c.CircleParams;
                    if (cp != null && cp.Length > 6)
                        return Math.Abs(t1 - t0) * cp[6];
                }

                c.GetEndParams(out double a0, out double a1, out _, out _);
                if (TryCurveEvaluatePoint3D(c, a0, out var pt0) &&
                    TryCurveEvaluatePoint3D(c, a1, out var pt1))
                {
                    double dx = pt1[0] - pt0[0], dy = pt1[1] - pt0[1], dz = pt1[2] - pt0[2];
                    return Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"GetEdgeLengthMeters: {ex.Message}");
            }

            return double.MaxValue;
        }

        static bool TryModelPointToActiveSketch(
            MathUtility math,
            ModelDoc2 swModel,
            double[] model3,
            out double[] sketch3)
        {
            sketch3 = Array.Empty<double>();
            try
            {
                var sk = (Sketch)swModel.SketchManager.ActiveSketch;
                var mt = (MathTransform)sk.ModelToSketchTransform;
                if (mt == null)
                    return false;

                var mp = (MathPoint)math.CreatePoint(model3);
                mp = (MathPoint)mp.MultiplyTransform(mt);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                    return false;
                sketch3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryModelPointToActiveSketch: {ex.Message}");
                return false;
            }
        }

        static bool TryCurveEvaluatePoint3D(Curve curve, double t, out double[]? pt)
        {
            pt = null;
            try
            {
                object ev = curve.Evaluate(t);
                if (ev is double[] da && da.Length >= 3)
                {
                    pt = new[] { da[0], da[1], da[2] };
                    return true;
                }

                if (ev is object[] oa && oa.Length >= 3 &&
                    TryCoerceToDouble(oa[0], out var x) &&
                    TryCoerceToDouble(oa[1], out var y) &&
                    TryCoerceToDouble(oa[2], out var z))
                {
                    pt = new[] { x, y, z };
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryCurveEvaluatePoint3D: {ex.Message}");
            }

            return false;
        }

        static bool TryCoerceToDouble(object? o, out double v)
        {
            v = 0;
            if (o == null) return false;
            switch (o)
            {
                case double d:
                    v = d;
                    return true;
                case float f:
                    v = f;
                    return true;
                case int i:
                    v = i;
                    return true;
                default:
                    return double.TryParse(o.ToString(), out v);
            }
        }
    }
}
