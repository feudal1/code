using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.Services;

namespace tools
{
    /// <summary>
    /// Feudal3D 模型 → SolidWorks 零件：按特征列表逐个「建基准面 → 草图 → 凸台拉伸」。
    /// 支持 box / extrudeRect / extrudeCircle / extrudePolygon，坐标 mm；
    /// Feudal3D 世界 y 向上，与 SolidWorks 默认模板一致。基准面用点+法线固定创建，
    /// 轮廓按 ModelToSketchTransform 变换进草图坐标，不依赖基准面自身轴系。
    /// </summary>
    public static class Feudal3dBuildModel
    {
        public static JObject Create(SldWorks app, string path, JObject args)
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("documentPath 必须是 .SLDPRT");
            if (File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".step")))
                throw new IOException("目标文件已存在，请指定新路径，避免覆盖。");
            var features = args?["features"] as JArray;
            if (features == null || features.Count == 0)
                throw new ArgumentException("features 不能为空（Feudal3D 特征列表）。");
            var mathUtil = app.GetMathUtility() as MathUtility;
            if (mathUtil == null) throw new InvalidOperationException("MathUtility 不可用。");

            string template = args?["templatePath"]?.ToString() ?? string.Empty;
            string assemblyLocation = string.Empty;
            try { assemblyLocation = typeof(Feudal3dBuildModel).Assembly.Location ?? string.Empty; } catch { }
            if (!File.Exists(template)) template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart) ?? string.Empty;
            var tried = new List<string> { "templatePath=" + template };
            if (!File.Exists(template) && !string.IsNullOrWhiteSpace(assemblyLocation))
            {
                // 程序集同目录（slot 部署时 gb_part.prtdot 与 dll 同级），再向上找两级
                var dir = Path.GetDirectoryName(assemblyLocation);
                for (int i = 0; i < 4 && !string.IsNullOrWhiteSpace(dir); i++)
                {
                    var cand = Path.Combine(dir, "gb_part.prtdot");
                    tried.Add(cand);
                    if (File.Exists(cand)) { template = cand; break; }
                    var parent = Directory.GetParent(dir);
                    dir = parent?.FullName;
                }
            }
            if (!File.Exists(template))
            {
                // SW 模板文件位置首选项目录（可能多路径，; 分隔）
                var locPref = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swFileLocationsDocumentTemplates) ?? string.Empty;
                foreach (var part in locPref.Split(';', ','))
                {
                    if (string.IsNullOrWhiteSpace(part)) continue;
                    var cand = Path.Combine(part.Trim(), "gb_part.prtdot");
                    tried.Add(cand);
                    if (File.Exists(cand)) { template = cand; break; }
                }
            }
            if (!File.Exists(template)) template = app.GetDocumentTemplate((int)swDocumentTypes_e.swDocPART, "", 0, 0, 0) ?? string.Empty;
            if (!File.Exists(template))
                throw new IOException(
                    "未找到零件模板。assemblyLocation=" + assemblyLocation + "；尝试过: " + string.Join(" | ", tried));
            template = Path.GetFullPath(template);
            PluginRuntimeLog.WriteLine("[feudal3d] 模板=" + template);
            Directory.CreateDirectory(Path.GetDirectoryName(path));

            var model = app.NewDocument(template, 0, 0, 0) as ModelDoc2;
            if (model == null) throw new InvalidOperationException("新建零件失败。");
            PluginRuntimeLog.WriteLine("[feudal3d] 新零件已创建");

            var built = new List<string>();
            var pendingFillets = new List<FilletJob>();
            try
            {
                foreach (var item in features.OfType<JObject>())
                {
                    string type = item["type"]?.ToString() ?? string.Empty;
                    string name = item["name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) name = "特征" + (built.Count + 1);

                    double[] planeOrigin, planeNormal, planeAx;
                    List<double[]> poly = null;       // 世界坐标轮廓（依次连线，闭合）
                    List<double[]> innerPoly = null;  // 空心管内腔轮廓（与 poly 同一草图，嵌套环拉伸成孔）
                    JArray derivedInnerFillets = null; // 空心管按外角派生的内角圆角（半径 = 外角 − 壁厚）
                    double[] circleCenter = null;     // 圆形轮廓的圆心（世界）
                    double circleRadiusMm = 0;
                    double depthMm;
                    bool outward = item["outward"]?.Value<bool>() ?? true;

                    if (string.Equals(type, "box", StringComparison.OrdinalIgnoreCase))
                    {
                        // 基体长方体：pos = 最小角，size = 三向尺寸；草图面 = 底面（法线 +Y）
                        double[] pos = Doubles(item, "pos");
                        double[] size = Doubles(item, "size");
                        if (pos == null || size == null || pos.Length != 3 || size.Length != 3)
                            throw new ArgumentException(name + ": box 需要 pos[3] 与 size[3]。");
                        if (size[0] <= 0 || size[1] <= 0 || size[2] <= 0)
                            throw new ArgumentException(name + ": box 尺寸必须为正。");
                        planeOrigin = pos;
                        planeNormal = new[] { 0.0, 1.0, 0.0 };
                        planeAx = new[] { 1.0, 0.0, 0.0 };
                        poly = new List<double[]>
                        {
                            new[] { pos[0], pos[1], pos[2] },
                            new[] { pos[0] + size[0], pos[1], pos[2] },
                            new[] { pos[0] + size[0], pos[1], pos[2] + size[2] },
                            new[] { pos[0], pos[1], pos[2] + size[2] },
                        };
                        depthMm = size[1];
                        outward = true;
                    }
                    else
                    {
                        // 拉伸特征：草图面 o/n/ax + 平面内轮廓
                        planeOrigin = Doubles(item, "o");
                        planeNormal = Doubles(item, "n");
                        planeAx = Doubles(item, "ax");
                        if (planeOrigin == null || planeNormal == null || planeAx == null
                            || planeOrigin.Length != 3 || planeNormal.Length != 3 || planeAx.Length != 3)
                            throw new ArgumentException(name + ": 需要 o[3] n[3] ax[3]（草图面原点/法线/x 轴）。");
                        double[] ay = Cross(planeNormal, planeAx);
                        if (Norm(planeNormal) < 1e-9 || Norm(ay) < 1e-9)
                            throw new ArgumentException(name + ": n 与 ax 不合法或共线。");
                        planeNormal = Unit(planeNormal);
                        planeAx = Unit(planeAx);
                        ay = Unit(ay);

                        var sk = item["sketch"];
                        string skKind = sk?["kind"]?.ToString();
                        if (string.Equals(type, "extrudeRect", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(skKind, "rect", StringComparison.OrdinalIgnoreCase))
                        {
                            double cx = Num(item, "cx") ?? Num(sk, "cx") ?? 0;
                            double cy = Num(item, "cy") ?? Num(sk, "cy") ?? 0;
                            double w = Num(item, "w") ?? Num(sk, "width") ?? 0;
                            double h = Num(item, "h") ?? Num(sk, "height") ?? 0;
                            if (w <= 0 || h <= 0) throw new ArgumentException(name + ": 矩形 w/h 必须为正。");
                            var c = Add(planeOrigin, Add(Scale(planeAx, cx), Scale(ay, cy)));
                            var ux = Scale(planeAx, w / 2);
                            var uy = Scale(ay, h / 2);
                            poly = new List<double[]>
                            {
                                Add(Add(c, ux), uy),
                                Sub(Add(c, ux), uy),
                                Sub(Sub(c, ux), uy),
                                Add(Sub(c, ux), uy),
                            };
                        }
                        else if (string.Equals(type, "extrudeCircle", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(skKind, "circle", StringComparison.OrdinalIgnoreCase))
                        {
                            double cx = Num(item, "cx") ?? Num(sk, "cx") ?? 0;
                            double cy = Num(item, "cy") ?? Num(sk, "cy") ?? 0;
                            double dia = Num(item, "dia") ?? Num(sk, "diameter") ?? 0;
                            if (dia <= 0) throw new ArgumentException(name + ": 圆直径必须为正。");
                            circleCenter = Add(planeOrigin, Add(Scale(planeAx, cx), Scale(ay, cy)));
                            circleRadiusMm = dia / 2;
                        }
                        else if (string.Equals(type, "extrudeRectTube", StringComparison.OrdinalIgnoreCase))
                        {
                            // 空心方管：外矩形 + 内腔矩形嵌套两环同一草图一次凸台拉伸（内环成孔），壁厚均匀；
                            // 外角圆角 fillets[{u,v,radius}]，内角圆角自动派生 = 外角半径 − 壁厚（转角壁厚不变）
                            double cx = Num(item, "cx") ?? 0;
                            double cy = Num(item, "cy") ?? 0;
                            double w = Num(item, "w") ?? 0;
                            double h = Num(item, "h") ?? 0;
                            double wall = Num(item, "wall") ?? 0;
                            if (w <= 0 || h <= 0) throw new ArgumentException(name + ": 矩形 w/h 必须为正。");
                            if (wall <= 0 || w - 2 * wall < 0.05 || h - 2 * wall < 0.05)
                                throw new ArgumentException(name + ": wall 壁厚不合法（需 0 < wall 且内腔两边 > 0.05mm）。");
                            var c = Add(planeOrigin, Add(Scale(planeAx, cx), Scale(ay, cy)));
                            poly = RectPoints(c, planeAx, ay, w / 2, h / 2);
                            innerPoly = RectPoints(c, planeAx, ay, w / 2 - wall, h / 2 - wall);
                            var specs = item["fillets"] as JArray;
                            if (specs != null && specs.Count > 0)
                            {
                                double maxR = Math.Min(w, h) / 2;
                                derivedInnerFillets = new JArray();
                                foreach (var spec in specs.OfType<JObject>())
                                {
                                    double? r = Num(spec, "radius");
                                    if (r == null || r <= 0)
                                        throw new ArgumentException(name + ": fillets 项需要 radius>0。");
                                    if (r.Value > maxR)
                                        throw new ArgumentException(name + ": 圆角半径 " + r.Value + " 超过边线可容纳的 " + Math.Round(maxR, 2) + "。");
                                    if (r.Value - wall < 0.05)
                                        throw new ArgumentException(name + ": 外角圆角半径必须大于壁厚 " + wall + "（内角半径 = 外角 − 壁厚）。");
                                    double u = Num(spec, "u") ?? 0;
                                    double v = Num(spec, "v") ?? 0;
                                    derivedInnerFillets.Add(new JObject
                                    {
                                        ["u"] = cx + Math.Sign(u - cx) * (w / 2 - wall),
                                        ["v"] = cy + Math.Sign(v - cy) * (h / 2 - wall),
                                        ["radius"] = Math.Round(r.Value - wall, 4),
                                    });
                                }
                            }
                        }
                        else if (string.Equals(type, "extrudePolygon", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(skKind, "polygon", StringComparison.OrdinalIgnoreCase))
                        {
                            var pts = (sk?["points"] ?? item["pts"]) as JArray;
                            if (pts == null || pts.Count < 3)
                                throw new ArgumentException(name + ": 多边形至少 3 个点。");
                            poly = new List<double[]>();
                            foreach (var p in pts.OfType<JArray>())
                            {
                                if (p.Count < 2) throw new ArgumentException(name + ": 多边形点需要 [u,v]。");
                                poly.Add(Add(planeOrigin, Add(Scale(planeAx, p[0].Value<double>()), Scale(ay, p[1].Value<double>()))));
                            }
                        }
                        else
                        {
                            throw new ArgumentException(name + ": 不支持的特征类型 " + type);
                        }

                        depthMm = Num(item, "depth") ?? 0;
                        if (depthMm <= 0) throw new ArgumentException(name + ": 拉伸深度必须为正。");
                    }

                    var filletSpecs = item["fillets"] as JArray;
                    if (filletSpecs != null && filletSpecs.Count > 0)
                    {
                        if (derivedInnerFillets != null)
                        {
                            // 空心管：内角圆角已按「外角半径 − 壁厚」派生，与外角同一草图面，同一批倒
                            var merged = new JArray();
                            foreach (var s in filletSpecs) merged.Add(s);
                            foreach (var s in derivedInnerFillets) merged.Add(s);
                            filletSpecs = merged;
                        }
                        pendingFillets.Add(
                            new FilletJob(name, filletSpecs,
                                (double[])planeOrigin.Clone(), (double[])planeNormal.Clone(), (double[])planeAx.Clone()));
                    }

                    BuildOne(model, mathUtil, name, planeOrigin, planeNormal, planeAx, poly, circleCenter, circleRadiusMm, depthMm, outward, innerPoly);
                    built.Add(name);
                }

                model.ClearSelection2(true);
                model.ForceRebuild3(false);

                // 圆角特征：角点(u,v)换算世界坐标 → 找平行于拉伸方向的竖直边线 → 按半径分组建等半径圆角
                // （SimpleFilletFeatureData2 + Mark=1 选边，与 create_guide_roller 同一已验证口径）
                var filletFeats = new List<string>();
                foreach (var job in pendingFillets)
                {
                    double[] ay = Cross(job.Normal, job.Ax);
                    var radiusGroups = new SortedDictionary<double, List<Edge>>();
                    for (int i = 0; i < job.Specs.Count; i++)
                    {
                        var spec = job.Specs[i] as JObject;
                        if (spec == null) throw new ArgumentException(job.HostName + ": fillets 项必须是对象。");
                        double? u = Num(spec, "u");
                        double? v = Num(spec, "v");
                        double? r = Num(spec, "radius");
                        if (u == null || v == null || r == null || r <= 0)
                            throw new ArgumentException(job.HostName + ": fillets 项需要 u/v/radius（radius>0，mm）。");
                        double[] pMm =
                        {
                            job.Origin[0] + u.Value * job.Ax[0] + v.Value * ay[0],
                            job.Origin[1] + u.Value * job.Ax[1] + v.Value * ay[1],
                            job.Origin[2] + u.Value * job.Ax[2] + v.Value * ay[2],
                        };
                        Edge? edge = FindVerticalEdge(model, pMm, job.Normal);
                        if (edge == null)
                            throw new InvalidOperationException(
                                job.HostName + ": 未找到待倒圆角的竖直边线（u=" + Math.Round(u.Value, 2)
                                + ", v=" + Math.Round(v.Value, 2) + ", r=" + Math.Round(r.Value, 2) + "）。");
                        if (!radiusGroups.TryGetValue(r.Value, out var edges))
                        {
                            edges = new List<Edge>();
                            radiusGroups.Add(r.Value, edges);
                        }
                        edges.Add(edge);
                    }
                    foreach (var group in radiusGroups)
                    {
                        double radiusMm = group.Key / 1000.0;
                        model.ClearSelection2(true);
                        var filletData = model.FeatureManager.CreateDefinition((int)swFeatureNameID_e.swFmFillet) as SimpleFilletFeatureData2;
                        if (filletData == null || !filletData.Initialize((int)swSimpleFilletType_e.swConstRadiusFillet))
                            throw new InvalidOperationException(job.HostName + ": 初始化圆角失败。");
                        filletData.DefaultRadius = radiusMm;
                        filletData.ConicTypeForCrossSectionProfile = (int)swFeatureFilletProfileType_e.swFeatureFilletCircular;
                        filletData.OverflowType = (int)swFilletOverFlowType_e.swFilletOverFlowType_Default;
                        filletData.PropagateToTangentFaces = false;
                        var selectData = ((SelectionMgr)model.SelectionManager).CreateSelectData();
                        selectData.Mark = 1;
                        foreach (var edge in group.Value)
                            if (!((Entity)edge).Select4(true, selectData))
                                throw new InvalidOperationException(job.HostName + ": 选择圆角边线失败。");
                        var ff = model.FeatureManager.CreateFeature(filletData) as Feature;
                        if (ff == null)
                            throw new InvalidOperationException(job.HostName + ": 圆角特征创建失败（r=" + group.Key + "，" + group.Value.Count + " 条边）。");
                        ff.Name = job.HostName + "_圆角" + (filletFeats.Count + 1);
                        filletFeats.Add(ff.Name);
                        PluginRuntimeLog.WriteLine("[feudal3d] " + ff.Name + " r=" + group.Key + " edges=" + group.Value.Count);
                    }
                }
                if (filletFeats.Count > 0)
                {
                    model.ClearSelection2(true);
                    model.ForceRebuild3(false);
                }

                foreach (var featObj in IterateFeatures(model))
                {
                    if (built.All(b => !string.Equals(b, featObj.Name, StringComparison.Ordinal))
                        && filletFeats.All(b => !string.Equals(b, featObj.Name, StringComparison.Ordinal))) continue;
                    bool warning;
                    int code = featObj.GetErrorCode2(out warning);
                    if (code != 0) throw new InvalidOperationException(featObj.Name + " 重建错误: " + code);
                }

                var bodies = ((PartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                int bodyCount = bodies?.Length ?? 0;
                if (bodyCount == 0) throw new InvalidOperationException("模型没有实体。");
                var bbox = MeasureBBox(bodies);
                var bboxArr = new[]
                {
                    bbox[0] * 1000, bbox[1] * 1000, bbox[2] * 1000,
                    bbox[3] * 1000, bbox[4] * 1000, bbox[5] * 1000,
                };
                var expected = args?["expectedBBoxMm"] as JArray;
                string check = "未提供期望包围盒，跳过核对";
                if (expected != null && expected.Count == 6)
                {
                    var exp = expected.Select(v => v.Value<double>()).ToArray();
                    double tol = 0.3;
                    double diff = 0;
                    for (int i = 0; i < 6; i++) diff = Math.Max(diff, Math.Abs(bboxArr[i] - exp[i]));
                    check = diff <= tol
                        ? "包围盒核对通过（最大偏差 " + Math.Round(diff, 3) + " mm）"
                        : throw new InvalidOperationException(
                            "包围盒核对失败：期望 (" + string.Join(",", exp.Select(v => Math.Round(v, 2))) + ") "
                            + "实际 (" + string.Join(",", bboxArr.Select(v => Math.Round(v, 2))) + ")，最大偏差 " + Math.Round(diff, 3) + " mm");
                }

                model.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
                model.ViewZoomtofit2();
                int errors = 0, warnings = 0;
                if (!model.Extension.SaveAs(path, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings) || errors != 0)
                    throw new IOException("保存零件失败: " + errors);
                string step = Path.ChangeExtension(path, ".step");
                errors = warnings = 0;
                bool stepSaved = model.Extension.SaveAs(step, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings);
                return new JObject
                {
                    ["documentPath"] = path,
                    ["stepPath"] = stepSaved && errors == 0 ? step : "",
                    ["solidBodies"] = bodyCount,
                    ["bboxMm"] = new JArray(bboxArr.Select(v => Math.Round(v, 3))),
                    ["check"] = check,
                    ["features"] = new JArray(built),
                    ["fillets"] = new JArray(filletFeats),
                };
            }
            catch
            {
                // 失败保留新建文档供检查（与 create_hex_step_shaft 口径一致）
                throw;
            }
        }

        /// <summary>矩形轮廓四角（世界坐标），顺序：+u+v → +u−v → −u−v → −u+v（与 extrudeRect 一致）</summary>
        private static List<double[]> RectPoints(double[] c, double[] ax, double[] ay, double halfU, double halfV)
        {
            var ux = Scale(ax, halfU);
            var uy = Scale(ay, halfV);
            return new List<double[]>
            {
                Add(Add(c, ux), uy),
                Sub(Add(c, ux), uy),
                Sub(Sub(c, ux), uy),
                Add(Sub(c, ux), uy),
            };
        }

        /// <summary>
        /// 建基准面 → 草图轮廓 → 沿面法线方向凸台拉伸。
        /// 基准面 = 选中法线轴匹配的标准基准面（模板顺序：0=前视±Z 1=上视±Y 2=右视±X，
        /// 打开空草图读 ModelToSketchTransform 实测法线验证）后 CreatePlaneAtOffset3 偏移生成。
        /// innerPoly 非空时画成同一草图的嵌套内环（拉伸成孔，用于空心方管）。
        /// </summary>
        private static void BuildOne(
            ModelDoc2 model, MathUtility mathUtil, string name,
            double[] origin, double[] normal, double[] ax,
            List<double[]> poly, double[] circleCenter, double circleRadiusMm,
            double depthMm, bool outward, List<double[]> innerPoly = null)
        {
            normal = Unit(normal);
            bool wantX = Math.Abs(normal[0]) > 0.99;
            bool wantY = Math.Abs(normal[1]) > 0.99;
            bool wantZ = Math.Abs(normal[2]) > 0.99;
            if (!wantX && !wantY && !wantZ)
                throw new InvalidOperationException(name + ": 面法线不是轴对齐（只支持 ±X/±Y/±Z）；Feudal3D 生成面均为轴对齐。");
            var sketchMgr = model.SketchManager;
            var refPlanes = IterateFeatures(model)
                .Where(f => string.Equals(f.GetTypeName2(), "RefPlane", StringComparison.OrdinalIgnoreCase))
                .Take(3)
                .ToList();
            if (refPlanes.Count < 3) throw new InvalidOperationException(name + ": 模板缺少标准基准面。");
            int wantIndex = wantY ? 1 : wantZ ? 0 : 2;

            Feature basePlane = null;
            double[] baseNormal = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                int idx = (wantIndex + attempt) % 3;
                var cand = refPlanes[idx];
                model.ClearSelection2(true);
                cand.Select2(false, 0);
                sketchMgr.InsertSketch(true);
                var sketch = sketchMgr.ActiveSketch as Sketch;
                var toSketch0 = sketch?.ModelToSketchTransform as MathTransform;
                if (toSketch0 != null)
                {
                    var inv0 = toSketch0.Inverse();
                    var zv0 = mathUtil.CreateVector(new[] { 0.0, 0.0, 1.0 }) as MathVector;
                    zv0 = zv0.MultiplyTransform(inv0) as MathVector;
                    var dn = (double[])zv0.ArrayData;
                    var bn = Unit(dn);
                    sketchMgr.InsertSketch(true); // 退出空草图
                    double axisDot = Math.Abs(bn[0] * normal[0] + bn[1] * normal[1] + bn[2] * normal[2]);
                    if (axisDot > 0.99)
                    {
                        basePlane = cand;
                        baseNormal = bn;
                        break;
                    }
                }
                else
                {
                    sketchMgr.InsertSketch(true);
                }
            }
            if (basePlane == null || baseNormal == null)
                throw new InvalidOperationException(name + ": 未找到法线匹配的标准基准面。");

            // 沿标准面法线偏移到目标草图面（偏移≈0 时直接用标准基准面，避免 0 距离偏移面）
            double d0 = origin[0] * baseNormal[0] + origin[1] * baseNormal[1] + origin[2] * baseNormal[2];
            PluginRuntimeLog.WriteLine("[feudal3d] " + name + " 偏移基准面 d0=" + Math.Round(d0, 3));
            Feature planeFeat;
            if (Math.Abs(d0) < 1e-6)
            {
                planeFeat = basePlane;
            }
            else
            {
                model.ClearSelection2(true);
                basePlane.Select2(false, 0);
                planeFeat = model.CreatePlaneAtOffset3(Math.Abs(d0) / 1000.0, d0 < 0, true) as Feature;
                if (planeFeat == null) throw new InvalidOperationException(name + ": 创建偏移基准面失败。");
                planeFeat.Name = name + "_面";
            }

            model.ClearSelection2(true);
            planeFeat.Select2(false, 0);
            sketchMgr.InsertSketch(true);
            PluginRuntimeLog.WriteLine("[feudal3d] " + name + " 草图已开，轮廓 " + (circleCenter != null ? "圆 r=" + circleRadiusMm : (poly?.Count ?? 0) + " 点"));
            var activeSketch = sketchMgr.ActiveSketch as Sketch;
            var toSketch = activeSketch?.ModelToSketchTransform as MathTransform;
            if (toSketch == null) throw new InvalidOperationException(name + ": 无法获取模型→草图变换。");

            if (circleCenter != null)
            {
                double[] c = ToSketch(mathUtil, toSketch, circleCenter);
                if (sketchMgr.CreateCircleByRadius(c[0], c[1], 0, circleRadiusMm / 1000.0) == null)
                    throw new InvalidOperationException(name + ": 圆草图创建失败。");
            }
            else
            {
                if (poly == null || poly.Count < 3) throw new InvalidOperationException(name + ": 轮廓点不足。");
                var skPts = poly.Select(p => ToSketch(mathUtil, toSketch, p)).ToList();
                for (int i = 0; i < skPts.Count; i++)
                {
                    var a = skPts[i];
                    var b = skPts[(i + 1) % skPts.Count];
                    if (sketchMgr.CreateLine(a[0], a[1], 0, b[0], b[1], 0) == null)
                        throw new InvalidOperationException(name + ": 轮廓线创建失败。");
                }
                if (innerPoly != null && innerPoly.Count >= 3)
                {
                    // 内腔嵌套环：凸台拉伸时内环成孔（空心管）
                    var skInner = innerPoly.Select(p => ToSketch(mathUtil, toSketch, p)).ToList();
                    for (int i = 0; i < skInner.Count; i++)
                    {
                        var a = skInner[i];
                        var b = skInner[(i + 1) % skInner.Count];
                        if (sketchMgr.CreateLine(a[0], a[1], 0, b[0], b[1], 0) == null)
                            throw new InvalidOperationException(name + ": 内腔轮廓线创建失败。");
                    }
                }
            }
            sketchMgr.InsertSketch(true);

            // 拉伸方向：把草图面法线换回世界坐标，与期望方向点乘定 Flip
            var toModel = toSketch.Inverse();
            var zv = mathUtil.CreateVector(new[] { 0.0, 0.0, 1.0 }) as MathVector;
            zv = zv.MultiplyTransform(toModel) as MathVector;
            double[] nsw = (double[])zv.ArrayData;
            double s = outward ? 1 : -1;
            double dot = nsw[0] * normal[0] * s + nsw[1] * normal[1] * s + nsw[2] * normal[2] * s;
            bool flip = dot < 0;

            Feature f = model.FeatureManager.FeatureExtrusion2(true, false, flip, 0, 0, depthMm / 1000.0, .001,
                false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
            if (f == null) throw new InvalidOperationException(name + ": 凸台拉伸失败。");
            f.Name = name;
            PluginRuntimeLog.WriteLine("[feudal3d] " + name + " 拉伸完成 flip=" + flip);
        }

        /// <summary>待应用的圆角：宿主特征草图面 + fillets 参数（u/v 为草图平面内角点坐标，mm）</summary>
        private sealed class FilletJob
        {
            public FilletJob(string hostName, JArray specs, double[] origin, double[] normal, double[] ax)
            {
                HostName = hostName;
                Specs = specs;
                Origin = origin;
                Normal = normal;
                Ax = ax;
            }

            public string HostName { get; }
            public JArray Specs { get; }
            public double[] Origin { get; }
            public double[] Normal { get; }
            public double[] Ax { get; }
        }

        /// <summary>
        /// 在实体中找经过点 pMm（mm）且平行于拉伸方向（normal 轴）的直线边。
        /// 边中点去掉轴向分量后的垂直距离 &lt; 0.5mm 视为命中（坐标两端圆整到 0.1mm）。
        /// </summary>
        private static Edge? FindVerticalEdge(ModelDoc2 model, double[] pMm, double[] normal)
        {
            double[] p = { pMm[0] / 1000.0, pMm[1] / 1000.0, pMm[2] / 1000.0 };
            var bodies = ((PartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null) return null;
            foreach (var b in bodies.OfType<Body2>())
            {
                var edges = b.GetEdges() as object[];
                if (edges == null) continue;
                foreach (var e in edges.OfType<Edge>())
                {
                    var curve = e.GetCurve() as Curve;
                    if (curve == null || !curve.IsLine()) continue;
                    var v0 = e.GetStartVertex() as Vertex;
                    var v1 = e.GetEndVertex() as Vertex;
                    if (v0 == null || v1 == null) continue;
                    var p0 = v0.GetPoint() as double[];
                    var p1 = v1.GetPoint() as double[];
                    if (p0 == null || p1 == null || p0.Length < 3 || p1.Length < 3) continue;
                    double dx = p1[0] - p0[0], dy = p1[1] - p0[1], dz = p1[2] - p0[2];
                    double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (len < 1e-9) continue;
                    dx /= len; dy /= len; dz /= len;
                    if (Math.Abs(dx * normal[0] + dy * normal[1] + dz * normal[2]) < 0.99) continue;
                    double mx = (p0[0] + p1[0]) / 2 - p[0];
                    double my = (p0[1] + p1[1]) / 2 - p[1];
                    double mz = (p0[2] + p1[2]) / 2 - p[2];
                    double along = mx * dx + my * dy + mz * dz;
                    double perpSq = mx * mx + my * my + mz * mz - along * along;
                    double perp = perpSq > 0 ? Math.Sqrt(perpSq) : 0;
                    if (perp < 0.0005) return e;
                }
            }
            return null;
        }

        private static double[] ToSketch(MathUtility mathUtil, MathTransform toSketch, double[] pMm)
        {
            var mp = mathUtil.CreatePoint(new[] { pMm[0] / 1000.0, pMm[1] / 1000.0, pMm[2] / 1000.0 }) as MathPoint;
            mp = mp.MultiplyTransform(toSketch) as MathPoint;
            double[] d = (double[])mp.ArrayData;
            return new[] { d[0], d[1] };
        }

        private static IEnumerable<Feature> IterateFeatures(ModelDoc2 model)
        {
            var f = model.FirstFeature() as Feature;
            while (f != null)
            {
                yield return f;
                f = f.GetNextFeature() as Feature;
            }
        }

        /// <summary>逐实体 GetExtremePoint 取 ±X/±Y/±Z 包围盒（米）。</summary>
        private static double[] MeasureBBox(object[] bodies)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (var b in bodies.OfType<Body2>())
            {
                double x, y, z;
                b.GetExtremePoint(-1, 0, 0, out x, out y, out z); minX = Math.Min(minX, x);
                b.GetExtremePoint(1, 0, 0, out x, out y, out z); maxX = Math.Max(maxX, x);
                b.GetExtremePoint(0, -1, 0, out x, out y, out z); minY = Math.Min(minY, y);
                b.GetExtremePoint(0, 1, 0, out x, out y, out z); maxY = Math.Max(maxY, y);
                b.GetExtremePoint(0, 0, -1, out x, out y, out z); minZ = Math.Min(minZ, z);
                b.GetExtremePoint(0, 0, 1, out x, out y, out z); maxZ = Math.Max(maxZ, z);
            }
            return new[] { minX, minY, minZ, maxX, maxY, maxZ };
        }

        private static double[] Doubles(JToken obj, string key)
        {
            var arr = obj?[key] as JArray;
            if (arr == null) return null;
            return arr.Select(v => v.Value<double>()).ToArray();
        }

        private static double? Num(JToken obj, string key)
        {
            var t = obj?[key];
            if (t == null) return null;
            var v = t.Value<double?>();
            return v.HasValue ? v : null;
        }

        private static double Num(JToken obj, string key, double fallback) => Num(obj, key) ?? fallback;

        private static double[] Cross(double[] a, double[] b) => new[]
        {
            a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0],
        };

        private static double Norm(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

        private static double[] Unit(double[] v)
        {
            double n = Norm(v);
            return new[] { v[0] / n, v[1] / n, v[2] / n };
        }

        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };

        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };

        private static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
    }
}
