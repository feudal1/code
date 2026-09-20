using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        // capture_feudal3d_sheet_part：把 SW 钣金零件反推成 feudal3d 钣金定义
        //（基体法兰轮廓 + 边线法兰树，全部 mm、零件模型空间），格式与前端 Feudal3dDocument.sheet 同构，
        // 前端 installSheetPart / buildSheetGeometry 可直接消费。
        // 纯几何测量路线：面按「基体平行大面 → 壁面聚类 → 折弯内圆柱面切差」分类，
        // 不依赖 EdgeFlange 特征 API（D7 尺寸名/顺序不稳定，板厚在 SheetMetal 特征上无显示尺寸）。
        // 壁面内/外表面先验不可知：每个聚类按 4 个框架假设尝试，由折弯匹配消解。
        // 折弯区域坐标系公式与 src/feudal3dSheet.ts buildRegions 逐行同源（outerOnBend/bendFrame/outward2）。
        private BridgeResponse CaptureFeudal3dSheetPart(BridgeRequest request) => RunOnMainThread(() =>
        {
            try
            {
                var app = GetSwApp();
                if (app == null) return BridgeResponse.Fail("无法连接 SolidWorks");
                string path = (request.DocumentPath ?? "").Replace('/', System.IO.Path.DirectorySeparatorChar);
                if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(path))
                    return BridgeResponse.Fail("需要已有的 SLDPRT 零件路径");
                var part = app.GetOpenDocumentByName(path) as ModelDoc2;
                if (part == null) return BridgeResponse.Fail("零件尚未在 SolidWorks 中解析，请先打开引用它的装配体");
                string originalConfig = part.ConfigurationManager.ActiveConfiguration.Name;
                string configuration = (string)request.Arguments?["configuration"];
                var warnings = new List<string>();
                var diag = new JObject();
                JObject? sheet = null;
                try
                {
                    if (!string.IsNullOrEmpty(configuration) && configuration != originalConfig && !part.ShowConfiguration2(configuration))
                        return BridgeResponse.Fail("无法切换到指定配置");
                    sheet = ExtractSheetPart((PartDoc)part, warnings, diag);
                }
                finally
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(configuration) && part.ConfigurationManager.ActiveConfiguration.Name != originalConfig)
                            part.ShowConfiguration2(originalConfig);
                    }
                    catch { }
                }
                var data = new JObject
                {
                    ["path"] = path,
                    ["configuration"] = part.ConfigurationManager.ActiveConfiguration.Name,
                    ["sheet"] = sheet,
                    ["diagnostics"] = diag,
                    ["warnings"] = new JArray(warnings.Take(12)),
                };
                return new BridgeResponse
                {
                    Success = true,
                    Message = sheet == null ? "未复刻为钣金：" + (warnings.Count > 0 ? warnings[0] : "无钣金定义") : "钣金定义已读取",
                    Data = data,
                };
            }
            catch (Exception ex)
            {
                var frames = (ex.StackTrace ?? "").Split('\n').Take(4);
                return BridgeResponse.Fail("钣金读取失败：" + ex.Message + " @ " + string.Join(" | ", frames));
            }
        });

        private static JObject? ExtractSheetPart(PartDoc part, List<string> warnings, JObject diag)
        {
            // ---- 1. 确认是钣金件：特征树里有 SheetMetal / SMBaseFlange；顺路找基体法兰草图 ----
            bool isSheet = false;
            ISketch? baseSketch = null;
            Feature? pendingSketchFeature = null;
            int suppressedEdgeFlanges = 0;
            var seenFeatures = new HashSet<string>();
            for (var f = part.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
            {
                string typeName = f.GetTypeName2() ?? "";
                if (!seenFeatures.Add(typeName + "|" + f.Name)) continue;
                if (typeName == "SheetMetal") isSheet = true;
                if (typeName == "ProfileFeature" && baseSketch == null) pendingSketchFeature = f;
                if (typeName == "SMBaseFlange" && pendingSketchFeature != null)
                {
                    baseSketch = pendingSketchFeature.GetSpecificFeature2() as ISketch;
                    diag["baseSketchFeature"] = pendingSketchFeature.Name;
                    diag["baseSketchNull"] = baseSketch == null;
                }
                if (typeName == "EdgeFlange" && f.IsSuppressed()) suppressedEdgeFlanges++;
            }
            diag["isSheetMetal"] = isSheet;
            if (!isSheet && baseSketch == null) { warnings.Add("特征树无 SheetMetal/SMBaseFlange，不是钣金件"); return null; }

            // ---- 2. 单实体检查 + 全面清单 ----
            var bodies = (part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[] ?? Array.Empty<object>()).OfType<Body2>().ToList();
            diag["solidBodies"] = bodies.Count;
            if (bodies.Count == 0) { warnings.Add("无固体实体"); return null; }
            if (bodies.Count > 1) warnings.Add($"实体数 {bodies.Count} > 1，仅按最大实体反推");
            var body = bodies.OrderByDescending(BodyFaceArea).First();
            var faces = (body.GetFaces() as object[] ?? Array.Empty<object>()).OfType<Face2>().ToList();
            diag["faces"] = faces.Count;

            var infos = new List<FaceInfo>();
            for (int i = 0; i < faces.Count; i++)
            {
                var info = BuildFaceInfo(faces[i], i, warnings);
                if (info != null) infos.Add(info);
            }

            // ---- 3. 基体草图 → 轮廓 + 草图平面（mm） ----
            if (baseSketch == null) { warnings.Add("未找到基体法兰草图（SMBaseFlange 前无 ProfileFeature）"); return null; }
            if (!TryReadSketch(baseSketch, diag, out var contour, out var planeOrigin, out var planeX, out var planeY, out var planeN, out int loopCount, warnings))
                return null;
            diag["sketchLoops"] = loopCount;
            if (loopCount > 1) warnings.Add($"基体草图有 {loopCount} 个环，仅取最大外环（内环开槽未复刻）");
            warnings.Add("钣金上的孔/成形/切除特征未复刻（feudal3d 钣金模型暂无开孔）");

            // ---- 4. 板厚：与草图平面平行的大面积面，最小正间隙 ----
            var parallel = infos.Where(fi => fi.IsPlane && Math.Abs(Dot(fi.PlaneN!, planeN)) > 0.995).ToList();
            if (parallel.Count < 2) { warnings.Add("平行面不足，无法测板厚"); return null; }
            double maxParallelArea = parallel.Max(fi => fi.AreaMm2);
            var big = parallel.Where(fi => fi.AreaMm2 >= maxParallelArea * 0.3)
                .Select(fi => Dot(fi.SamplePoint!, planeN)).OrderBy(v => v).ToList();
            double thickness = double.NaN;
            double bottomOffset = big.First(), topOffset = big.Last();
            for (int i = 1; i < big.Count; i++)
            {
                double gap = big[i] - big[i - 1];
                if (gap > 0.05 && (double.IsNaN(thickness) || gap < thickness)) thickness = gap;
            }
            if (double.IsNaN(thickness) || thickness < 0.2 || thickness > 30) { warnings.Add($"板厚测量异常：{thickness:0.00}"); return null; }
            double thickTol = Math.Max(0.15, thickness * 0.12);
            diag["thicknessMm"] = Math.Round(thickness, 3);

            // ---- 5. 材料方向 dir：草图平面是板材内表面，材料长出的一侧 ----
            double sketchOffset = Dot(planeOrigin, planeN);
            int dir = 1;
            double relBottom = bottomOffset - sketchOffset;
            double relTop = topOffset - sketchOffset;
            if (Math.Abs(relBottom) < Math.Max(0.3, thickness * 0.25)) dir = 1;
            else if (Math.Abs(relTop) < Math.Max(0.3, thickness * 0.25)) dir = -1;
            else
            {
                dir = Math.Abs(relBottom) <= Math.Abs(relTop) ? 1 : -1;
                planeOrigin = Add(planeOrigin, Scale(planeN, dir == 1 ? relBottom : relTop));
                warnings.Add("基体草图似在中面，平面已平移到材料底面");
            }
            diag["dir"] = dir;

            // ---- 5.5 基体平面上的共面延伸（「改直」压平的边线法兰变成平板）：轮廓边外扩到共面材料范围 ----
            var sketchContour = contour;
            var baseShrink = Enumerable.Range(0, contour.Count).Select(_ => 0.0).ToList();
            {
                double coplanarTol = 3; // 允许「改直」法兰轻微未压平（~4°），但不能把邻近特征的面当共面
                var coplanarVerts = new List<double[]>();
                foreach (var fi in infos.Where(fi => fi.IsPlane))
                {
                    double offF = Dot(fi.SamplePoint!, planeN);
                    if (Math.Abs(offF - topOffset) > coplanarTol && Math.Abs(offF - bottomOffset) > coplanarTol) continue;
                    coplanarVerts.AddRange(fi.SamplePoints);
                }
                if (coplanarVerts.Count > 0)
                {
                    bool expanded = false;
                    int count = contour.Count;
                    for (int i = 0; i < count; i++)
                    {
                        var a2 = contour[i];
                        var b2 = contour[(i + 1) % count];
                        double area2x = 0;
                        for (int k = 0; k < count; k++)
                        {
                            var p = contour[k];
                            var q = contour[(k + 1) % count];
                            area2x += p[0] * q[1] - q[0] * p[1];
                        }
                        bool ccw2 = area2x >= 0;
                        double ex = b2[0] - a2[0], ey = b2[1] - a2[1];
                        var o2 = ccw2 ? new[] { ey, -ex } : new[] { -ey, ex };
                        double ol = Math.Sqrt(o2[0] * o2[0] + o2[1] * o2[1]);
                        var o = new[] { o2[0] / ol, o2[1] / ol };
                        double d0 = o[0] * a2[0] + o[1] * a2[1];
                        double excess = 0;
                        foreach (var v in coplanarVerts)
                        {
                            double du = o[0] * v[0] + o[1] * v[1] - d0;
                            if (du > excess) excess = du;
                        }
                        if (excess > 2)
                        {
                            baseShrink[i] = -excess; // 负内缩 = 外扩
                            expanded = true;
                            double worst = 0; double[]? wv = null;
                            foreach (var v in coplanarVerts)
                            {
                                double du = o[0] * v[0] + o[1] * v[1] - d0;
                                if (du > worst) { worst = du; wv = v; }
                            }
                            diag["tabExpand" + i] = new JObject { ["excess"] = Math.Round(excess, 2), ["v"] = wv == null ? null : new JArray(wv.Select(x => Math.Round(x, 2))) };
                        }
                    }
                    if (expanded)
                    {
                        contour = OffsetConvexContour(contour, baseShrink);
                        warnings.Add("基体轮廓已按共面延伸（压平法兰/翻边）外扩");
                    }
                }
            }

            // ---- 6. 壁面聚类：非基面平行面 + 有 ≈板厚平行姊妹面，按平面分组 + 共边连通 ----
            // （与基面平行的水平法兰板/阵列卷曲等多级链暂不展开，解析不全的零件整体回落原表示）
            var twins = new List<FaceInfo>();
            foreach (var fi in infos.Where(fi => fi.IsPlane && Math.Abs(Dot(fi.PlaneN!, planeN)) <= 0.95))
            {
                double off = Dot(fi.SamplePoint!, fi.PlaneN!);
                bool hasTwin = infos.Any(oj => oj != fi && oj.IsPlane
                    && Math.Abs(Dot(oj.PlaneN!, fi.PlaneN!)) > 0.995
                    && Math.Abs(Math.Abs(Dot(oj.SamplePoint!, fi.PlaneN!) - off) - thickness) < thickTol
                    && oj.AreaMm2 >= fi.AreaMm2 * 0.3 && oj.AreaMm2 <= fi.AreaMm2 * 3);
                if (hasTwin) twins.Add(fi);
            }
            diag["wallCandidateFaces"] = twins.Count;
            var groups = new Dictionary<string, List<FaceInfo>>();
            foreach (var fi in twins)
            {
                var n = fi.PlaneN!;
                double off = Dot(fi.SamplePoint!, n);
                if (off < 0) { n = Scale(n, -1); off = -off; }
                fi.CanonN = n;
                fi.CanonOff = off;
                string key = Key(n) + "@" + Math.Round(off, 1);
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<FaceInfo>();
                list.Add(fi);
            }
            var clusters = new List<WallCluster>();
            foreach (var list in groups.Values)
            {
                var union = Enumerable.Range(0, list.Count).ToArray();
                int Find(int x) => union[x] == x ? x : union[x] = Find(union[x]);
                var inGroup = new Dictionary<object, int>();
                for (int i = 0; i < list.Count; i++) inGroup[faces[list[i].Index]] = i;
                foreach (var fi in list)
                {
                    try
                    {
                        if (faces[fi.Index].GetEdges() is not object[] edges) continue;
                        foreach (var e in edges.OfType<Edge>())
                        {
                            if (e.GetTwoAdjacentFaces2() is not object[] pair || pair.Length < 2) continue;
                            int a = inGroup.TryGetValue(pair[0], out var ia) ? ia : -1;
                            int b = inGroup.TryGetValue(pair[1], out var ib) ? ib : -1;
                            if (a >= 0 && b >= 0) union[Find(a)] = Find(b);
                        }
                    }
                    catch { }
                }
                var byRoot = new Dictionary<int, List<FaceInfo>>();
                for (int i = 0; i < list.Count; i++)
                {
                    int r = Find(i);
                    if (!byRoot.TryGetValue(r, out var l)) byRoot[r] = l = new List<FaceInfo>();
                    l.Add(list[i]);
                }
                foreach (var l in byRoot.Values)
                {
                    double area = l.Sum(x => x.AreaMm2);
                    if (area < thickness * thickness * 12) continue; // 倒角/工艺小面
                    clusters.Add(new WallCluster
                    {
                        CanonN = l[0].CanonN!,
                        CanonOff = l[0].CanonOff,
                        Points = l.SelectMany(x => x.SamplePoints).ToList(),
                    });
                }
            }
            diag["wallClusters"] = clusters.Count;

            // ---- 7. 折弯圆柱面 → 轴线（端点/内半径，mm） ----
            // 内外折弯弧同轴成对（半径差 ≈ 板厚）；内弧半径常 <0.2 被面过滤掉，只能由外弧半径 − 板厚还原
            var cylinders = new List<BendInfo>();
            foreach (var fi in infos.Where(fi => !fi.IsPlane && fi.RadiusMm is > 0.05 and < 40))
            {
                if (fi.AxisExtent == null || fi.AxisPointMm == null) continue;
                cylinders.Add(new BendInfo { P0 = fi.AxisPointMm, Radius = fi.RadiusMm!.Value, End1 = fi.AxisExtent[0], End2 = fi.AxisExtent[1] });
            }
            var bends = new List<BendInfo>();
            foreach (var c in cylinders)
            {
                var axisDir = Norm(Sub(c.End1, c.End2));
                if (Len(axisDir) < 0.5) continue;
                bool hasLarger = false, hasSmaller = false;
                foreach (var o in cylinders)
                {
                    if (ReferenceEquals(o, c) || o.Radius == c.Radius) continue;
                    var oDir = Norm(Sub(o.End1, o.End2));
                    if (Math.Abs(Dot(axisDir, oDir)) < 0.995) continue;
                    // 同轴线：轴点到对方轴线的距离
                    var rel = Sub(c.P0, o.P0);
                    double offAxis = Len(Sub(rel, Scale(oDir, Dot(rel, oDir))));
                    if (offAxis > 0.4) continue;
                    if (o.Radius > c.Radius && Math.Abs((o.Radius - c.Radius) - thickness) <= 0.4) hasLarger = true;
                    if (o.Radius < c.Radius && Math.Abs((c.Radius - o.Radius) - thickness) <= 0.4) hasSmaller = true;
                }
                if (hasSmaller) continue; // c 是外弧：与内弧同轴冗余，丢弃
                double rInner = hasLarger ? c.Radius : (c.Radius - thickness > 0.05 ? c.Radius - thickness : c.Radius);
                bends.Add(new BendInfo { P0 = c.P0, Radius = rInner, End1 = c.End1, End2 = c.End2 });
            }
            diag["bendFaces"] = cylinders.Count;
            diag["bendAxes"] = bends.Count;

            // ---- 8. 区域坐标系跟踪（与 feudal3dSheet.ts buildRegions 同源）→ 解析 parentId/edgeIndex/reverse ----
            var regions = new List<RegionFrame>
            {
                new RegionFrame
                {
                    Id = 0, ParentId = -1, EdgeIndex = -1,
                    Origin = planeOrigin, X = planeX, Y = planeY,
                    N = Scale(planeN, dir),
                    Contour = contour,
                    BaseContour = sketchContour,
                    Shrink = baseShrink,
                }
            };
            var flanges = new JArray();
            int nextId = 2;
            var usedBends = new HashSet<int>();
            var usedClusters = new HashSet<int>();

            var tries = new List<JObject>();
            bool TryPlace(int bi, int ci)
            {
                var bend = bends[bi];
                var cluster = clusters[ci];
                var axisDir = Norm(Sub(bend.End1, bend.End2));
                if (Len(axisDir) < 0.5) return false;
                // 壁面框架假设：自家面可能是内或外表面、材料沿 ±CanonN
                var frames = new List<(double[] n, double innerOff)>
                {
                    (cluster.CanonN, cluster.CanonOff),
                    (cluster.CanonN, cluster.CanonOff - thickness),
                    (Scale(cluster.CanonN, -1), -cluster.CanonOff),
                    (Scale(cluster.CanonN, -1), -cluster.CanonOff - thickness),
                };
                foreach (var (wallN, wallInnerOff) in frames)
                {
                    // 折弯内圆柱切于壁面：轴到内表面距离 ≈ r（从内表面折）或 r+T（从外表面折）
                    if (Math.Abs(Dot(axisDir, wallN)) > 0.05) continue;
                    if (!TangentToPlane(bend.P0, wallN, wallInnerOff, bend.Radius, thickness)) continue;
                    RegionFrame? parent = null;
                    int edgeIndex = -1;
                    bool reverse = false;
                    foreach (var reg in regions)
                    {
                        var rel = Sub(bend.P0, reg.Origin);
                        double side = Dot(rel, reg.N);
                        if (tries.Count < 14)
                            tries.Add(new JObject
                            {
                                ["bend"] = bi, ["cluster"] = ci, ["reg"] = reg.Id,
                                ["r"] = Math.Round(bend.Radius, 2),
                                ["side"] = Math.Round(side, 2),
                                ["axDotN"] = Math.Round(Math.Abs(Dot(axisDir, reg.N)), 3),
                                ["dR"] = Math.Round(Math.Abs(Math.Abs(side) - bend.Radius), 2),
                                ["dRT"] = Math.Round(Math.Abs(Math.Abs(side) - bend.Radius - thickness), 2),
                                ["uv1"] = string.Join(",", Array.ConvertAll(WorldToUV(reg, bend.End1), v => Math.Round(v, 1))),
                                ["uv2"] = string.Join(",", Array.ConvertAll(WorldToUV(reg, bend.End2), v => Math.Round(v, 1))),
                                ["edge"] = MatchContourEdge(reg, WorldToUV(reg, bend.End1), WorldToUV(reg, bend.End2), bend.Radius + thickness + 0.6),
                            });
                        if (Math.Abs(side) < 0.05) continue; // 轴不能躺在区域平面里
                        if (Math.Abs(Dot(axisDir, reg.N)) > 0.05) continue; // 轴平行于区域平面
                        // 轴到区域平面距离 ≈ r（反向法兰，从外表面折）或 r+T（正向，从内表面折）
                        double abs = Math.Abs(side);
                        if (!(Math.Abs(abs - bend.Radius) < 0.35 || Math.Abs(abs - bend.Radius - thickness) < 0.35)) continue;
                        var uv1 = WorldToUV(reg, bend.End1);
                        var uv2 = WorldToUV(reg, bend.End2);
                        // SW 草图边是外延轮廓，折弯轴在内侧 r+T 处，容差放足
                        int j = MatchContourEdge(reg, uv1, uv2, bend.Radius + thickness + 0.6);
                        if (j < 0) continue;
                        parent = reg;
                        edgeIndex = j;
                        reverse = side < 0; // 折弯中心在材料背面 = 反向法兰
                        break;
                    }
                    if (parent == null) continue;
                    // 轴向范围要与壁面面片重叠
                    double s0 = Dot(bend.End1, axisDir), s1 = Dot(bend.End2, axisDir);
                    double lo = Math.Min(s0, s1), hi = Math.Max(s0, s1);
                    double margin = (hi - lo) * 0.05 + 1.0;
                    int inside = cluster.Points.Count(p => Dot(p, axisDir) >= lo - margin && Dot(p, axisDir) <= hi + margin);
                    if (inside < 3) continue;
                    double angleDeg = Math.Acos(Clamp(Dot(parent.N, wallN), -1, 1)) * 180 / Math.PI;
                    var u = Sub(parent.N, Scale(axisDir, Dot(parent.N, axisDir)));
                    if (Len(u) < 1e-6) u = Sub(wallN, Scale(axisDir, Dot(wallN, axisDir)));
                    u = Norm(u);
                    double maxPlus = cluster.Points.Max(p => Dot(Sub(p, bend.P0), u));
                    double maxMinus = -cluster.Points.Min(p => Dot(Sub(p, bend.P0), u));
                    double length = Math.Max(maxPlus, maxMinus);
                    if (length < 0.5 || length > 2000) continue;
                    // SW 草图边是外延轮廓；feudal3d 轮廓边 = 折弯切线（内缩 r+T）。放置前内缩父区域该边
                    int jn = ((edgeIndex % parent.BaseContour.Count) + parent.BaseContour.Count) % parent.BaseContour.Count;
                    parent.Shrink[jn] = Math.Max(parent.Shrink[jn], bend.Radius + thickness);
                    parent.Contour = OffsetConvexContour(parent.BaseContour, parent.Shrink);
                    var fl = AddFlange(regions, parent, edgeIndex, length, angleDeg, bend.Radius, reverse, thickness, nextId);
                    regions.Add(fl);
                    flanges.Add(new JObject
                    {
                        ["id"] = nextId,
                        ["name"] = $"边线法兰{flanges.Count + 1}",
                        ["parentId"] = parent.Id,
                        ["edgeIndex"] = edgeIndex,
                        ["length"] = Math.Round(length, 3),
                        ["angleDeg"] = Math.Round(angleDeg, 2),
                        ["radius"] = Math.Round(bend.Radius, 3),
                        ["reverse"] = reverse,
                    });
                    usedBends.Add(bi);
                    usedClusters.Add(ci);
                    nextId++;
                    return true;
                }
                return false;
            }

            /** 剩余聚类是否已被已放置法兰的区域覆盖（同一壁面被切口分成多块；聚类可能是内或外表面，且壁面包过角 r+T） */
            bool ExplainedByPlacedRegion(int ci)
            {
                var cluster = clusters[ci];
                double band = thickness + 0.7;
                foreach (var reg in regions)
                {
                    if (reg.Id == 0) continue;
                    double off = Dot(reg.Origin, reg.N);
                    var pts = cluster.Points;
                    int onPlane = pts.Count(p => Math.Abs(Dot(p, reg.N) - off) < 0.4
                        || Math.Abs(Math.Abs(Dot(p, reg.N) - off) - thickness) < 0.7);
                    if (onPlane < pts.Count * 0.5) continue;
                    int inCt = 0;
                    foreach (var p in pts)
                    {
                        var rel = Sub(p, reg.Origin);
                        var uv = new[] { Dot(rel, reg.X), Dot(rel, reg.Y) };
                        if (NearContour(reg.Contour, uv, band)) inCt++;
                    }
                    if (inCt >= pts.Count * 0.5) return true;
                }
                return false;
            }

            static bool NearContour(List<double[]> pts, double[] p, double margin)
            {
                if (InContour(pts, p)) return true;
                int count = pts.Count;
                for (int i = 0; i < count; i++)
                {
                    if (DistToSegment(p, pts[i], pts[(i + 1) % count]) < margin) return true;
                }
                return false;
            }

            bool progress = true;
            while (progress)
            {
                progress = false;
                for (int bi = 0; bi < bends.Count && !progress; bi++)
                {
                    if (usedBends.Contains(bi)) continue;
                    for (int ci = 0; ci < clusters.Count && !progress; ci++)
                    {
                        if (usedClusters.Contains(ci)) continue;
                        progress = TryPlace(bi, ci);
                    }
                }
            }
            // 同一法兰壁被切口分成多块：剩余聚类若被已放置区域覆盖则豁免
            foreach (var ci in Enumerable.Range(0, clusters.Count))
            {
                if (!usedClusters.Contains(ci) && ExplainedByPlacedRegion(ci)) usedClusters.Add(ci);
            }

            static bool InContour(List<double[]> pts, double[] p)
            {
                bool inside = false;
                int count = pts.Count;
                for (int i = 0, j = count - 1; i < count; j = i++)
                {
                    var pi = pts[i];
                    var pj = pts[j];
                    if ((pi[1] > p[1]) != (pj[1] > p[1])
                        && p[0] < (pj[0] - pi[0]) * (p[1] - pi[1]) / (pj[1] - pi[1]) + pi[0])
                        inside = !inside;
                }
                return inside;
            }

            static bool TangentToPlane(double[] p0, double[] n, double planeOff, double radius, double thickness)
            {
                double dist = Math.Abs(Math.Abs(Dot(p0, n) - planeOff) - radius);
                double dist2 = Math.Abs(Math.Abs(Dot(p0, n) - planeOff) - radius - thickness);
                return dist < 0.35 || dist2 < 0.35;
            }

            diag["flanges"] = flanges.Count;
            diag["unmatchedClusters"] = clusters.Count - usedClusters.Count;
            diag["unmatchedBends"] = bends.Count - usedBends.Count;
            diag["placedRegions"] = new JArray(regions.Select(r => new JObject
            {
                ["id"] = r.Id, ["parentId"] = r.ParentId, ["edgeIndex"] = r.EdgeIndex,
                ["origin"] = new JArray(r.Origin.Select(v => Math.Round(v, 2))),
                ["n"] = new JArray(r.N.Select(v => Math.Round(v, 3))),
                ["x"] = new JArray(r.X.Select(v => Math.Round(v, 3))),
                ["contourW"] = r.Contour.Count > 2 ? Math.Round(r.Contour[2][0], 2) : 0,
                ["contourL"] = r.Contour.Count > 2 ? Math.Round(r.Contour[2][1], 2) : 0,
            }));

            // 原始测量导出（mm）：供外部脚本离线消解几何约定、对照网格验证
            diag["raw"] = new JObject
            {
                ["thickness"] = Math.Round(thickness, 3),
                ["dir"] = dir,
                ["plane"] = new JObject
                {
                    ["origin"] = new JArray(planeOrigin.Select(v => Math.Round(v, 4))),
                    ["x"] = new JArray(planeX.Select(v => Math.Round(v, 6))),
                    ["y"] = new JArray(planeY.Select(v => Math.Round(v, 6))),
                    ["n"] = new JArray(planeN.Select(v => Math.Round(v, 6))),
                },
                ["contour"] = new JArray(contour.Select(p => new JArray(Math.Round(p[0], 3), Math.Round(p[1], 3)))),
                ["bottomOffsetMm"] = Math.Round(bottomOffset, 3),
                ["topOffsetMm"] = Math.Round(topOffset, 3),
                ["sketchOffsetMm"] = Math.Round(sketchOffset, 3),
                ["bends"] = new JArray(bends.Take(40).Select(b => new JObject
                {
                    ["r"] = Math.Round(b.Radius, 3),
                    ["p0"] = new JArray(b.P0.Select(v => Math.Round(v, 3))),
                    ["e1"] = new JArray(b.End1.Select(v => Math.Round(v, 3))),
                    ["e2"] = new JArray(b.End2.Select(v => Math.Round(v, 3))),
                })),
                ["clusters"] = new JArray(clusters.Take(40).Select(c => new JObject
                {
                    ["n"] = new JArray(c.CanonN.Select(v => Math.Round(v, 4))),
                    ["off"] = Math.Round(c.CanonOff, 3),
                    ["ptCount"] = c.Points.Count,
                })),
            };
            if (clusters.Count > usedClusters.Count)
            {
                warnings.Add($"{clusters.Count - usedClusters.Count} 个折弯壁无法解析（阵列/曲线/斜折弯超界），零件整体不按钣金复刻");
                return null;
            }
            if (flanges.Count == 0 && suppressedEdgeFlanges > 0)
                warnings.Add($"有 {suppressedEdgeFlanges} 个压缩的边线法兰，按当前配置为平板");

            AssignSwOuterLengths(part, flanges);

            return new JObject
            {
                ["thickness"] = Math.Round(thickness, 3),
                ["kFactor"] = 0.5,
                ["plane"] = new JObject
                {
                    ["origin"] = new JArray(planeOrigin.Select(v => Math.Round(v, 4))),
                    ["x"] = new JArray(planeX.Select(v => Math.Round(v, 6))),
                    ["y"] = new JArray(planeY.Select(v => Math.Round(v, 6))),
                    ["n"] = new JArray(planeN.Select(v => Math.Round(v, 6))),
                },
                ["dir"] = dir,
                ["contour"] = new JArray(regions[0].Contour.Select(p => new JArray(Math.Round(p[0], 4), Math.Round(p[1], 4)))),
                ["flanges"] = flanges,
                ["source"] = "sw-sheetmetal-geometry",
            };
        }

        /** 边线法兰显示尺寸里的直线长（米→mm），按特征顺序；同一特征多条边共用一个外尺寸。 */
        private static List<double> ReadEdgeFlangeOuterLengthsMm(PartDoc part)
        {
            var list = new List<double>();
            for (var f = part.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
            {
                if ((f.GetTypeName2() ?? "") != "EdgeFlange" || f.IsSuppressed()) continue;
                double best = 0;
                object? dimObj = f.GetFirstDisplayDimension();
                while (dimObj != null)
                {
                    if (dimObj is DisplayDimension dd && dd.Type2 == (int)swDimensionType_e.swLinearDimension)
                    {
                        var dim = dd.GetDimension() as Dimension;
                        double si = 0;
                        try { si = dim?.SystemValue ?? 0; } catch { }
                        if (si >= 0.001 && si < 0.12 && si > best) best = si;
                    }
                    dimObj = f.GetNextDisplayDimension(dimObj);
                }
                if (best > 0) list.Add(Math.Round(best * 1000, 3));
            }
            return list;
        }

        /** 几何法兰按角度分段，依次贴上 SW 边线法兰外尺寸（如 40/15 → 两道 90° / 两道压边）。 */
        private static void AssignSwOuterLengths(PartDoc part, JArray flanges)
        {
            var swLens = ReadEdgeFlangeOuterLengthsMm(part);
            if (swLens.Count == 0 || flanges.Count == 0) return;
            var runs = new List<List<JObject>>();
            List<JObject>? cur = null;
            double lastAng = double.NaN;
            foreach (var token in flanges)
            {
                if (token is not JObject fl) continue;
                double ang = fl.Value<double?>("angleDeg") ?? 0;
                if (cur == null || Math.Abs(ang - lastAng) > 8)
                {
                    cur = new List<JObject>();
                    runs.Add(cur);
                }
                cur.Add(fl);
                lastAng = ang;
            }
            int n = Math.Min(runs.Count, swLens.Count);
            for (int i = 0; i < n; i++)
            {
                foreach (var fl in runs[i]) fl["outerLength"] = swLens[i];
            }
        }

        // ---------- 几何小工具（double[3] 一律 mm 或单位方向；与 feudal3dSheet.ts 同源口径） ----------
        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        private static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
        private static double Len(double[] a) => Math.Sqrt(Dot(a, a));
        private static double[] Norm(double[] a) { var l = Len(a); return l < 1e-12 ? new[] { 0.0, 0.0, 0.0 } : Scale(a, 1 / l); }
        private static double Clamp(double v, double lo, double hi) => Math.Min(hi, Math.Max(lo, v));
        private static string Key(double[] n) => $"{Math.Round(n[0], 3)},{Math.Round(n[1], 3)},{Math.Round(n[2], 3)}";

        private static double[] WorldToUV(RegionFrame reg, double[] p)
        {
            var rel = Sub(p, reg.Origin);
            return new[] { Dot(rel, reg.X), Dot(rel, reg.Y) };
        }

        /** 轴线两端点投影后落在父区域轮廓的哪条边上（两端都要贴上；tol = 距边线容差） */
        private static int MatchContourEdge(RegionFrame reg, double[] uv1, double[] uv2, double tol)
        {
            var pts = reg.Contour;
            int count = pts.Count;
            for (int i = 0; i < count; i++)
            {
                if (DistToSegment(uv1, pts[i], pts[(i + 1) % count]) < tol
                    && DistToSegment(uv2, pts[i], pts[(i + 1) % count]) < tol)
                    return i;
            }
            return -1;
        }

        /** 凸多边形按每条边的内缩量重算轮廓（feudal3d 轮廓边 = 折弯切线） */
        private static List<double[]> OffsetConvexContour(List<double[]> baseContour, List<double> shrink)
        {
            int n = baseContour.Count;
            double area2 = 0;
            for (int k = 0; k < n; k++)
            {
                var p = baseContour[k];
                var q = baseContour[(k + 1) % n];
                area2 += p[0] * q[1] - q[0] * p[1];
            }
            bool ccw = area2 >= 0;
            var norms = new List<double[]>(n);
            var offs = new List<double>(n);
            for (int k = 0; k < n; k++)
            {
                var p = baseContour[k];
                var q = baseContour[(k + 1) % n];
                if (p.Length < 2 || q.Length < 2)
                    Services.PluginRuntimeLog.WriteLine($"[feudal3d-sheet] 轮廓点维度异常 p={p.Length} q={q.Length} n={n}");
                double ex = q[0] - p[0], ey = q[1] - p[1];
                var o = ccw ? new[] { ey, -ex } : new[] { -ey, ex };
                double l = Math.Sqrt(o[0] * o[0] + o[1] * o[1]);
                if (l < 1e-9) { norms.Add(new[] { 0.0, 1.0 }); offs.Add(0); continue; }
                norms.Add(new[] { o[0] / l, o[1] / l });
                offs.Add(norms[k][0] * p[0] + norms[k][1] * p[1]);
            }
            var result = new List<double[]>(n);
            for (int k = 0; k < n; k++)
            {
                int prev = (k - 1 + n) % n;
                var o1 = norms[prev];
                var o2 = norms[k];
                double b1 = offs[prev] - (prev < shrink.Count ? shrink[prev] : 0);
                double b2 = offs[k] - (k < shrink.Count ? shrink[k] : 0);
                double det = o1[0] * o2[1] - o1[1] * o2[0];
                if (Math.Abs(det) < 1e-9) { result.Add(baseContour[k]); continue; }
                result.Add(new[] { (b1 * o2[1] - o1[1] * b2) / det, (o1[0] * b2 - b1 * o2[0]) / det });
            }
            return result;
        }

        private static double DistToSegment(double[] p, double[] a, double[] b)
        {
            double abx = b[0] - a[0], aby = b[1] - a[1];
            double len2 = abx * abx + aby * aby;
            if (len2 < 1e-9) return Math.Sqrt((p[0] - a[0]) * (p[0] - a[0]) + (p[1] - a[1]) * (p[1] - a[1]));
            double t = Clamp(((p[0] - a[0]) * abx + (p[1] - a[1]) * aby) / len2, 0, 1);
            double dx = p[0] - (a[0] + t * abx), dy = p[1] - (a[1] + t * aby);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /** 在父区域上添加法兰并返回子区域坐标系（与 buildRegions / flangeEdgeSpan 逐行同源） */
        private static RegionFrame AddFlange(List<RegionFrame> regions, RegionFrame parent, int edgeIndex, double length, double angleDeg, double radius, bool reverse, double thickness, int id)
        {
            var pts = parent.Contour;
            int count = pts.Count;
            int i = ((edgeIndex % count) + count) % count;
            var a2 = pts[i];
            var b2 = pts[(i + 1) % count];
            var A3 = Add(parent.Origin, Add(Scale(parent.X, a2[0]), Scale(parent.Y, a2[1])));
            var B3 = Add(parent.Origin, Add(Scale(parent.X, b2[0]), Scale(parent.Y, b2[1])));
            var edge = Norm(Sub(B3, A3));
            double rawWidth = Len(Sub(B3, A3));
            var occupied = new HashSet<int>();
            foreach (var other in regions.Where(r => r.ParentId == parent.Id))
                occupied.Add(((other.EdgeIndex % count) + count) % count);
            double relief = Math.Min(rawWidth * 0.25, Math.Max(thickness, 0.2));
            double spanStart = occupied.Contains((i - 1 + count) % count) ? relief : 0;
            double spanEnd = occupied.Contains((i + 1) % count) ? relief : 0;
            double spanWidth = spanStart + spanEnd < rawWidth - 1e-4 ? rawWidth - spanStart - spanEnd : rawWidth;
            // outward2
            double area2 = 0;
            for (int k = 0; k < count; k++)
            {
                var p = pts[k];
                var q = pts[(k + 1) % count];
                area2 += p[0] * q[1] - q[0] * p[1];
            }
            bool ccw = area2 >= 0;
            double ex = b2[0] - a2[0], ey = b2[1] - a2[1];
            var out2 = ccw ? new[] { ey, -ex } : new[] { -ey, ex };
            var outLen = Math.Sqrt(out2[0] * out2[0] + out2[1] * out2[1]);
            var Out = Add(Scale(parent.X, out2[0] / outLen), Scale(parent.Y, out2[1] / outLen));
            var n0 = Scale(parent.N, reverse ? -1 : 1);
            var bendStart = Add(A3, Add(Scale(edge, spanStart), Scale(parent.N, reverse ? thickness : 0)));
            double R = Math.Max(0.2, radius);
            double T = Math.Max(0.2, thickness);
            double alpha = Clamp(angleDeg, 0.5, 179.5) * Math.PI / 180;
            // outerOnBend + bendFrame（同源）
            var origin = Add(bendStart, Add(Scale(n0, (R + T) * (1 - Math.Cos(alpha))), Scale(Out, (R + T) * Math.Sin(alpha))));
            var yDir = Norm(Add(Scale(n0, Math.Sin(alpha)), Scale(Out, Math.Cos(alpha))));
            var nDir = Norm(Add(Scale(n0, Math.Cos(alpha)), Scale(Out, -Math.Sin(alpha))));
            return new RegionFrame
            {
                Id = id,
                ParentId = parent.Id,
                EdgeIndex = i,
                Origin = origin,
                X = edge,
                Y = yDir,
                N = nDir,
                Contour = new List<double[]> { new[] { 0.0, 0.0 }, new[] { spanWidth, 0.0 }, new[] { spanWidth, Math.Max(1, length) }, new[] { 0.0, Math.Max(1, length) } },
                BaseContour = new List<double[]> { new[] { 0.0, 0.0 }, new[] { spanWidth, 0.0 }, new[] { spanWidth, Math.Max(1, length) }, new[] { 0.0, Math.Max(1, length) } },
                Shrink = new List<double> { 0, 0, 0, 0 },
            };
        }

        private static double BodyFaceArea(Body2 body)
        {
            double sum = 0;
            foreach (var f in (body.GetFaces() as object[] ?? Array.Empty<object>()).OfType<Face2>())
            {
                try { sum += f.GetArea(); } catch { }
            }
            return sum;
        }

        // ---------- 数据结构 ----------
        private class FaceInfo
        {
            public int Index;
            public bool IsPlane;
            public double[]? PlaneN;       // 单位法向
            public double? RadiusMm;
            public double AreaMm2;
            public double[]? SamplePoint;  // 面上一点（mm；圆柱面 = 轴上中点）
            public double[]? AxisPointMm;  // 圆柱轴上一点（mm）
            public double[][]? AxisExtent; // 圆柱面沿轴两端点（mm）
            public List<double[]> SamplePoints = new(); // UV 网格采样点（mm）
            public double[]? CanonN;
            public double CanonOff;
        }

        private class WallCluster
        {
            public double[] CanonN = { 0, 0, 1 }; // 平面规范法向（偏移为正的一侧）
            public double CanonOff;               // 平面偏移（沿 CanonN，mm）
            public List<double[]> Points = new(); // 面片采样点（mm）
        }

        private class BendInfo
        {
            public double[] P0 = { 0, 0, 0 }; // 轴上一点（mm）
            public double Radius;
            public double[] End1 = { 0, 0, 0 };
            public double[] End2 = { 0, 0, 0 };
        }

        private class RegionFrame
        {
            public int Id;
            public int ParentId;
            public int EdgeIndex;
            public double[] Origin = { 0, 0, 0 };
            public double[] X = { 1, 0, 0 };
            public double[] Y = { 0, 1, 0 };
            public double[] N = { 0, 0, 1 };
            public List<double[]> Contour = new();
            public List<double[]> BaseContour = new(); // 原始（未内缩）轮廓，匹配用
            public List<double> Shrink = new();        // 每条边内缩量（法兰边 = r+T）
        }

        private static FaceInfo? BuildFaceInfo(Face2 face, int index, List<string> warnings)
        {
            try
            {
                if (face.GetSurface() is not Surface surf) return null;
                var info = new FaceInfo { Index = index };
                try { info.AreaMm2 = face.GetArea() * 1e6; } catch { }
                // 采样面点：只取面片边界边的顶点（UV 网格与曲线参数化都会越界产生幻影点）
                var pts = new List<double[]>();
                try
                {
                    foreach (var e in (face.GetEdges() as object[] ?? Array.Empty<object>()).OfType<Edge>())
                    {
                        foreach (var v in new object?[] { e.GetStartVertex(), e.GetEndVertex() })
                        {
                            if (v is Vertex vt && vt.GetPoint() is double[] eval && eval.Length >= 3)
                                pts.Add(new[] { eval[0] * 1000, eval[1] * 1000, eval[2] * 1000 });
                        }
                    }
                }
                catch { }
                // 边界顶点不足（如完整圆柱）时退回 UV 网格
                if (pts.Count < 2)
                {
                    try
                    {
                        if (face.GetUVBounds() is double[] uvb && uvb.Length >= 4)
                        {
                            const int grid = 5;
                            for (int iu = 0; iu < grid; iu++)
                            {
                                double u = uvb[0] + (uvb[1] - uvb[0]) * iu / (grid - 1);
                                for (int iv = 0; iv < grid; iv++)
                                {
                                    double v = uvb[2] + (uvb[3] - uvb[2]) * iv / (grid - 1);
                                    if (surf.Evaluate(u, v, 0, 0) is double[] eval && eval.Length >= 3)
                                        pts.Add(new[] { eval[0] * 1000, eval[1] * 1000, eval[2] * 1000 });
                                }
                            }
                        }
                    }
                    catch { }
                }
                if (pts.Count == 0) return null;
                info.SamplePoints = pts;
                info.SamplePoint = pts[pts.Count / 2];
                if (surf.IsPlane())
                {
                    if (surf.PlaneParams is not double[] pp || pp.Length < 3) return null;
                    info.IsPlane = true;
                    info.PlaneN = Norm(new[] { pp[0], pp[1], pp[2] });
                }
                else if (surf.IsCylinder())
                {
                    if (surf.CylinderParams is not double[] cp || cp.Length < 7) return null;
                    info.AxisPointMm = new[] { cp[0] * 1000, cp[1] * 1000, cp[2] * 1000 };
                    var axisN = Norm(new[] { cp[3], cp[4], cp[5] });
                    info.RadiusMm = cp[6] * 1000.0;
                    double lo = double.MaxValue, hi = double.MinValue;
                    foreach (var p in pts)
                    {
                        double s = Dot(Sub(p, info.AxisPointMm), axisN);
                        lo = Math.Min(lo, s);
                        hi = Math.Max(hi, s);
                    }
                    if (hi - lo < 1e-3) return null;
                    info.AxisExtent = new[]
                    {
                        Add(info.AxisPointMm, Scale(axisN, lo)),
                        Add(info.AxisPointMm, Scale(axisN, hi)),
                    };
                    info.SamplePoint = info.AxisPointMm;
                }
                else return null;
                return info;
            }
            catch (Exception ex)
            {
                warnings.Add($"面 {index} 信息读取失败: {ex.Message}");
                return null;
            }
        }

        private static bool TryReadSketch(ISketch sketch, JObject diag, out List<double[]> contour, out double[] origin, out double[] xAxis, out double[] yAxis, out double[] normal, out int loopCount, List<string> warnings)
        {
            contour = new List<double[]>();
            origin = new[] { 0.0, 0.0, 0.0 };
            xAxis = new[] { 1.0, 0.0, 0.0 };
            yAxis = new[] { 0.0, 1.0, 0.0 };
            normal = new[] { 0.0, 0.0, 1.0 };
            loopCount = 0;
            try
            {
                // IMathTransform 没有 TransformPoint：按 ArrayData 手算逆变换。
                // ArrayData 布局（见 Feudal3dAssemblyGeometry.MatrixOf 实测）：R[r][c] = a[c*3+r]，平移 = a[9..11]。
                // ModelToSketchTransform：p_sketch = R·p_model + t → p_model = Rᵀ·(p_sketch − t)
                if (sketch.ModelToSketchTransform?.ArrayData is not double[] a || a.Length < 12)
                {
                    warnings.Add("草图无 ModelToSketchTransform/ArrayData");
                    return false;
                }
                double[] Apply(double[] p)
                {
                    double x = p[0] - a[9], y = p[1] - a[10], z = p[2] - a[11];
                    // Rᵀ：R 的行 = 列向量 → p_model[i] = Σ R[r][i]·(p−t)[r] = Σ a[c*3+i]·(p−t)[c]
                    return new[]
                    {
                        (a[0] * x + a[3] * y + a[6] * z) * 1000,
                        (a[1] * x + a[4] * y + a[7] * z) * 1000,
                        (a[2] * x + a[5] * y + a[8] * z) * 1000,
                    };
                }
                origin = Apply(new[] { 0.0, 0.0, 0.0 });
                xAxis = Norm(Sub(Apply(new[] { 1.0, 0.0, 0.0 }), origin));
                yAxis = Norm(Sub(Apply(new[] { 0.0, 1.0, 0.0 }), origin));
                normal = Norm(Sub(Apply(new[] { 0.0, 0.0, 1.0 }), origin));

                var segs = new List<(double[] a, double[] b, bool isArc, double[]? c, double r)>();
                if (sketch.GetSketchSegments() is object[] segments)
                {
                    // 接口转换（is ISketchLine）在本宿主下会因 COM QI 失败，改走 IDispatch 晚绑定
                    foreach (var obj in segments)
                    {
                        try
                        {
                            dynamic seg = obj;
                            int t = (int)seg.GetType();
                            if (t == 0)
                            {
                                // swSketchSegments_e.swSketchLine
                                dynamic sp = seg.GetStartPoint();
                                dynamic ep = seg.GetEndPoint();
                                segs.Add((new[] { (double)sp.X * 1000, (double)sp.Y * 1000 }, new[] { (double)ep.X * 1000, (double)ep.Y * 1000 }, false, null, 0));
                            }
                            else if (t == 1)
                            {
                                // swSketchSegments_e.swSketchArc
                                dynamic sp = seg.GetStartPoint();
                                dynamic ep = seg.GetEndPoint();
                                dynamic cp = seg.GetCenterPoint();
                                var sa = new[] { (double)sp.X * 1000, (double)sp.Y * 1000 };
                                var sc = new[] { (double)cp.X * 1000, (double)cp.Y * 1000 };
                                double r = Math.Sqrt((sa[0] - sc[0]) * (sa[0] - sc[0]) + (sa[1] - sc[1]) * (sa[1] - sc[1]));
                                segs.Add((sa, new[] { (double)ep.X * 1000, (double)ep.Y * 1000 }, true, sc, r));
                            }
                            else diag["segTypeUnknown" + segs.Count] = t;
                        }
                        catch (Exception ex) { diag["segDynError" + segs.Count] = ex.Message; }
                    }
                    diag["segObjects"] = segments.Length;
                    diag["segParsed"] = segs.Count;
                }
                else
                {
                    diag["segObjects"] = -1;
                    diag["segType"] = sketch.GetSketchSegments()?.GetType().FullName ?? "null";
                }
                // 备选：原生数组（IGetLines2 / IGetArcs）
                int lineCount = 0;
                try { lineCount = sketch.GetLineCount2(0); } catch { }
                int arcCount = 0;
                try { arcCount = sketch.GetArcCount(); } catch { }
                diag["lineCount2"] = lineCount;
                diag["arcCount"] = arcCount;
                if (segs.Count == 0 && lineCount > 0)
                {
                    try
                    {
                        var raw = sketch.GetLines2(0) as double[] ?? Array.Empty<double>();
                        diag["rawLineDoubles"] = raw.Length;
                        diag["rawLineAll"] = new JArray(raw.Select(v => Math.Round(v, 4)));
                        int per = raw.Length / lineCount;
                        // 实测 SW2025：per=12，前 6 个是元数据，后 6 个 = 起点终点 xyz（米）；per=6/9 时整段即坐标
                        int coordOff = per == 12 ? 6 : 0;
                        if (per == 6 || per == 9 || per == 12)
                        {
                            for (int i = 0; i < lineCount; i++)
                            {
                                double x1 = raw[i * per + coordOff] * 1000, y1 = raw[i * per + coordOff + 1] * 1000;
                                double x2 = raw[i * per + coordOff + 3] * 1000, y2 = raw[i * per + coordOff + 4] * 1000;
                                segs.Add((new[] { x1, y1 }, new[] { x2, y2 }, false, null, 0));
                            }
                        }
                    }
                    catch (Exception ex) { diag["rawLineError"] = ex.Message; }
                }
                if (segs.Count == 0 && arcCount > 0)
                {
                    try
                    {
                        var raw = sketch.GetArcs() as double[] ?? Array.Empty<double>();
                        diag["rawArcDoubles"] = raw.Length;
                        diag["rawArcHead"] = new JArray(raw.Take(22).Select(v => Math.Round(v, 5)));
                        int per = raw.Length / arcCount;
                        if (per is 6 or 7 or 10 or 11)
                        {
                            for (int i = 0; i < arcCount; i++)
                            {
                                double[] f = new double[per];
                                Array.Copy(raw, i * per, f, 0, per);
                                double cx = f[0] * 1000, cy = f[1] * 1000;
                                double radius, sa, ea;
                                if (per >= 10)
                                {
                                    radius = f[6] * 1000; sa = f[7]; ea = f[8];
                                }
                                else
                                {
                                    radius = f[2] * 1000; sa = f[3]; ea = f[4];
                                }
                                double sense = f[per - 1];
                                // start/end 角 → 端点；sense 决定劣/优弧
                                double ax2 = cx + radius * Math.Cos(sa), ay2 = cy + radius * Math.Sin(sa);
                                double bx2 = cx + radius * Math.Cos(ea), by2 = cy + radius * Math.Sin(ea);
                                // 统一转成「a→b + 圆心」表示，方向放到离散时按 sense
                                segs.Add((new[] { ax2, ay2 }, new[] { bx2, by2 }, true, new[] { cx, cy }, radius));
                                diag["arcSense" + i] = sense;
                            }
                        }
                    }
                    catch (Exception ex) { diag["rawArcError"] = ex.Message; }
                }
                if (segs.Count == 0) { warnings.Add("基体草图无线段"); return false; }

                // 端点焊接（0.02mm 栅格）→ 链 → 环
                var keyOf = new Dictionary<string, int>();
                int NodeOf(double[] p)
                {
                    string k = $"{Math.Round(p[0] * 50)},{Math.Round(p[1] * 50)}";
                    if (!keyOf.TryGetValue(k, out var id)) keyOf[k] = id = keyOf.Count;
                    return id;
                }
                var edges = segs.Select(s => (n1: NodeOf(s.a), n2: NodeOf(s.b), s)).ToList();
                var adj = new Dictionary<int, List<int>>();
                for (int i = 0; i < edges.Count; i++)
                {
                    if (!adj.TryGetValue(edges[i].n1, out var l1)) adj[edges[i].n1] = l1 = new List<int>();
                    l1.Add(i);
                    if (!adj.TryGetValue(edges[i].n2, out var l2)) adj[edges[i].n2] = l2 = new List<int>();
                    l2.Add(i);
                }
                var used = new HashSet<int>();
                var loops = new List<List<double[]>>();
                for (int seed = 0; seed < edges.Count; seed++)
                {
                    if (used.Contains(seed)) continue;
                    var loop = new List<double[]>();
                    int cur = seed, curNode = edges[seed].n1;
                    while (cur >= 0 && !used.Contains(cur))
                    {
                        used.Add(cur);
                        var (n1, n2, s) = edges[cur];
                        double[] startPt, endPt;
                        if (n1 == curNode) { startPt = s.a; endPt = s.b; curNode = n2; }
                        else { startPt = s.b; endPt = s.a; curNode = n1; }
                        if (s.isArc && s.c != null) loop.AddRange(DiscretizeArc(startPt, endPt, s.c, s.r));
                        else loop.Add(startPt);
                        int next = -1;
                        if (adj.TryGetValue(curNode, out var cand))
                            foreach (var c2 in cand)
                                if (!used.Contains(c2)) { next = c2; break; }
                        cur = next;
                    }
                    if (loop.Count >= 3) loops.Add(loop);
                }
                loopCount = loops.Count;
                if (loops.Count == 0) { warnings.Add("草图未焊接出环"); return false; }
                double bestArea = 0;
                var best = loops[0];
                foreach (var loop in loops)
                {
                    double a2 = 0;
                    for (int k = 0; k < loop.Count; k++)
                    {
                        var p = loop[k];
                        var q = loop[(k + 1) % loop.Count];
                        a2 += p[0] * q[1] - q[0] * p[1];
                    }
                    if (Math.Abs(a2) > Math.Abs(bestArea)) { bestArea = a2; best = loop; }
                }
                contour = best;
                return true;
            }
            catch (Exception ex)
            {
                warnings.Add("草图读取失败: " + ex.Message);
                return false;
            }
        }

        /** 圆弧 → 折线（12° 一段，劣弧方向） */
        private static List<double[]> DiscretizeArc(double[] a, double[] b, double[] c, double r)
        {
            var pts = new List<double[]> { a };
            if (r < 1e-6) { pts.Add(b); return pts; }
            double a0 = Math.Atan2(a[1] - c[1], a[0] - c[0]);
            double a1 = Math.Atan2(b[1] - c[1], b[0] - c[0]);
            double sweep = a1 - a0;
            while (sweep > Math.PI) sweep -= 2 * Math.PI;
            while (sweep < -Math.PI) sweep += 2 * Math.PI;
            int steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 12)));
            for (int i = 1; i < steps; i++)
            {
                double t = a0 + sweep * i / steps;
                pts.Add(new[] { c[0] + r * Math.Cos(t), c[1] + r * Math.Sin(t) });
            }
            pts.Add(b);
            return pts;
        }
    }
}
