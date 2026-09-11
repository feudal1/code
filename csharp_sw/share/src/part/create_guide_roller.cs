using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>Editable nylon guide roller. API lengths are metres; request dimensions are millimetres.</summary>
    public static class CreateGuideRoller
    {
        public static JObject Create(SldWorks app, string path, JObject args)
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("documentPath 必须为 .SLDPRT");
            string stepPath = Path.ChangeExtension(path, ".step");
            if (File.Exists(path) || File.Exists(stepPath)) throw new IOException("目标文件已存在，不覆盖。");
            double od = Mm(args, "outerDiameterMm", 70), length = Mm(args, "lengthMm", 120);
            double bore = Mm(args, "boreDiameterMm", 27), seat = Mm(args, "seatDiameterMm", 47);
            double depth = Mm(args, "seatDepthMm", 14), radius = Mm(args, "edgeRadiusMm", 8);
            if (!(bore > 0 && bore < seat && seat < od && depth > 0 && length > 2 * depth
                && radius >= 0 && radius < (od - seat) / 2 && radius < length / 2))
                throw new ArgumentException("孔径、孔深或圆角组合不合法。");
            string template = args?["templatePath"]?.ToString();
            if (!File.Exists(template)) template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            if (!File.Exists(template)) template = app.GetDocumentTemplate((int)swDocumentTypes_e.swDocPART, "", 0, 0, 0);
            if (!File.Exists(template)) throw new IOException("未找到零件模板，请传 arguments.templatePath。");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            ModelDoc2 model = app.NewDocument(Path.GetFullPath(template), 0, 0, 0) as ModelDoc2;
            if (model == null) throw new InvalidOperationException("新建零件失败。");
            bool inputDim = app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            try
            {
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                var features = new List<Feature>();
                var dimensions = new List<Dimension>();
                Feature plane = model.FirstFeature() as Feature;
                while (plane != null && plane.GetTypeName2() != "RefPlane") plane = plane.GetNextFeature() as Feature;
                if (plane == null || !plane.Select2(false, 0)) throw new InvalidOperationException("未找到基准面。");
                model.SketchManager.InsertSketch(true);
                dimensions.Add(Circle(model, 0, 0, od, false));
                dimensions.Add(Circle(model, 0, 0, bore, false));
                model.ClearSelection2(true);
                model.SketchManager.InsertSketch(true);
                Feature blank = model.FeatureManager.FeatureExtrusion2(true, false, false, 0, 0, length, .001,
                    false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
                Require(blank, "圆环拉伸"); blank.Name = "滚轮_外径" + od * 1000 + "_通孔" + bore * 1000 + "_长" + length * 1000;
                features.Add(blank);
                foreach (double z in new[] { 0.0, length })
                {
                    Face2 face = EndFace(model, z);
                    model.ClearSelection2(true);
                    if (!((Entity)face).Select4(false, null)) throw new InvalidOperationException("选择端面失败。");
                    model.SketchManager.InsertSketch(true);
                    Sketch sketch = model.SketchManager.ActiveSketch;
                    MathPoint center = ((MathUtility)app.GetMathUtility()).CreatePoint(new double[] { 0, 0, z }) as MathPoint;
                    double[] local = (double[])((MathPoint)center.MultiplyTransform(sketch.ModelToSketchTransform)).ArrayData;
                    dimensions.Add(Circle(model, local[0], local[1], seat, true));
                    model.ClearSelection2(true);
                    model.SketchManager.InsertSketch(true);
                    Feature cut = model.FeatureManager.FeatureCut4(true, false, false, 0, 0, depth, .001,
                        false, false, false, false, 0, 0, false, false, false, false, false, true, true,
                        false, false, false, 0, 0, false, true);
                    Require(cut, "端面沉孔切除"); cut.Name = (z == 0 ? "A端" : "B端") + "_孔" + seat * 1000 + "_深" + depth * 1000;
                    features.Add(cut);
                }
                if (radius > 0)
                {
                    var edges = new List<object>();
                    foreach (Edge edge in (object[])Body(model).GetEdges())
                    {
                        Curve curve = edge.GetCurve() as Curve;
                        if (curve == null || !curve.IsCircle()) continue;
                        double[] c = (double[])curve.CircleParams;
                        if (Near(c[6], od / 2) && (Near(c[2], 0) || Near(c[2], length))) edges.Add(edge);
                    }
                    if (edges.Count != 2) throw new InvalidOperationException("未找到两条外圆端部边线。");
                    model.ClearSelection2(true);
                    var filletData = model.FeatureManager.CreateDefinition((int)swFeatureNameID_e.swFmFillet) as SimpleFilletFeatureData2;
                    if (filletData == null || !filletData.Initialize((int)swSimpleFilletType_e.swConstRadiusFillet))
                        throw new InvalidOperationException("初始化圆角失败。");
                    filletData.DefaultRadius = radius;
                    filletData.ConicTypeForCrossSectionProfile = (int)swFeatureFilletProfileType_e.swFeatureFilletCircular;
                    filletData.OverflowType = (int)swFilletOverFlowType_e.swFilletOverFlowType_Default;
                    SelectData selectData = ((SelectionMgr)model.SelectionManager).CreateSelectData();
                    selectData.Mark = 1;
                    foreach (Edge edge in edges)
                        if (!((Entity)edge).Select4(true, selectData)) throw new InvalidOperationException("选择圆角边失败。");
                    filletData.PropagateToTangentFaces = false;
                    Feature fillet = model.FeatureManager.CreateFeature(filletData) as Feature;
                    Require(fillet, "外缘圆角"); fillet.Name = "两端外缘_R" + radius * 1000;
                    var measuredFillet = fillet.GetDefinition() as SimpleFilletFeatureData2;
                    if (measuredFillet == null || !Near(measuredFillet.DefaultRadius, radius)) throw new InvalidOperationException("圆角半径检查失败。");
                    features.Add(fillet);
                }
                model.ClearSelection2(true);
                model.ForceRebuild3(false);
                foreach (Feature f in features)
                {
                    bool warning;
                    int code = f.GetErrorCode2(out warning);
                    if (code != 0) throw new InvalidOperationException(f.Name + " 重建错误 " + code);
                }
                Body2 body = Body(model);
                double[] extents = Extents(body);
                if (!Near(extents[3] - extents[0], od) || !Near(extents[4] - extents[1], od) || !Near(extents[5] - extents[2], length))
                    throw new InvalidOperationException("模型外形尺寸不符。");
                JArray cylinders = Cylinders(body);
                CheckCylinder(cylinders, bore, depth, length - depth);
                CheckCylinder(cylinders, seat, 0, depth);
                CheckCylinder(cylinders, seat, length - depth, length);
                var dimensionRows = new JArray();
                foreach (Dimension d in dimensions)
                    dimensionRows.Add(new JObject { ["name"] = d.FullName, ["valueMm"] = d.SystemValue * 1000,
                        ["minDeviationMm"] = d.Tolerance.GetMinValue() * 1000, ["maxDeviationMm"] = d.Tolerance.GetMaxValue() * 1000 });
                var props = model.Extension.CustomPropertyManager[""];
                Property(props, "名称", "导向滚轮小"); Property(props, "材料", "尼龙");
                Property(props, "材料规格", "尼龙 Φ" + od * 1000 + "X" + length * 1000); Property(props, "数量", "4");
                Property(props, "孔配合公差", "两端 Φ" + seat * 1000 + "：+0.030/+0.015 mm");
                Property(props, "建模说明", "图纸未注圆角半径，用户确认暂取 R" + radius * 1000 + " mm；尼龙具体牌号未指定。");
                model.MaterialPropertyValues = new double[] { .89, .87, .78, .5, .7, .22, .16, 0, 0 };
                model.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
                model.ViewZoomtofit2(); model.GraphicsRedraw2();
                Save(model, path); Save(model, stepPath);
                return new JObject { ["documentPath"] = path, ["stepPath"] = stepPath, ["solidBodies"] = 1,
                    ["outerDiameterMm"] = (extents[3] - extents[0]) * 1000, ["lengthMm"] = (extents[5] - extents[2]) * 1000,
                    ["edgeRadiusMm"] = radius * 1000, ["cylindricalFaces"] = cylinders, ["dimensions"] = dimensionRows,
                    ["features"] = new JArray(features.Select(f => f.Name)), ["material"] = "尼龙（具体牌号未指定）" };
            }
            finally { app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, inputDim); }
        }

        static double Mm(JObject args, string key, double value)
        {
            double n = args?[key]?.Value<double>() ?? value;
            if (double.IsInfinity(n) || double.IsNaN(n)) throw new ArgumentException(key);
            return n / 1000;
        }
        static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-7; }
        static void Require(Feature f, string name) { if (f == null) throw new InvalidOperationException(name + "失败。"); }
        static Body2 Body(ModelDoc2 model)
        {
            object[] bodies = ((PartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null || bodies.Length != 1) throw new InvalidOperationException("需要单一实体。");
            return (Body2)bodies[0];
        }
        static Dimension Circle(ModelDoc2 model, double x, double y, double diameter, bool tolerance)
        {
            SketchSegment circle = model.SketchManager.CreateCircleByRadius(x, y, 0, diameter / 2);
            if (circle == null || !circle.Select4(false, null)) throw new InvalidOperationException("圆草图创建失败。");
            DisplayDimension display = model.AddDiameterDimension2(x + diameter, y + diameter / 3, 0) as DisplayDimension;
            if (display == null) throw new InvalidOperationException("直径标注失败。");
            Dimension d = display.GetDimension2(0); d.SystemValue = diameter;
            if (tolerance)
            {
                d.Tolerance.Type = (int)swTolType_e.swTolBILAT;
                if (!d.Tolerance.SetValues(.000015, .000030) || !Near(d.Tolerance.GetMinValue(), .000015) || !Near(d.Tolerance.GetMaxValue(), .000030))
                    throw new InvalidOperationException("沉孔尺寸公差写入失败。");
            }
            model.ClearSelection2(true);
            return d;
        }
        static Face2 EndFace(ModelDoc2 model, double z)
        {
            var candidates = new List<Face2>();
            foreach (Face2 face in (object[])Body(model).GetFaces())
            {
                Surface surface = face.GetSurface() as Surface;
                if (surface == null || !surface.IsPlane()) continue;
                double[] box = (double[])face.GetBox();
                double[] normal = (double[])face.Normal;
                if (Near(box[2], z) && Near(box[5], z) && Near(Math.Abs(normal[2]), 1)) candidates.Add(face);
            }
            if (candidates.Count != 1) throw new InvalidOperationException("未能唯一识别轴向端面 z=" + z);
            return candidates[0];
        }
        static double[] Extents(Body2 body)
        {
            double x, y, z; var v = new double[6];
            body.GetExtremePoint(-1, 0, 0, out x, out y, out z); v[0] = x;
            body.GetExtremePoint(0, -1, 0, out x, out y, out z); v[1] = y;
            body.GetExtremePoint(0, 0, -1, out x, out y, out z); v[2] = z;
            body.GetExtremePoint(1, 0, 0, out x, out y, out z); v[3] = x;
            body.GetExtremePoint(0, 1, 0, out x, out y, out z); v[4] = y;
            body.GetExtremePoint(0, 0, 1, out x, out y, out z); v[5] = z;
            return v;
        }
        static JArray Cylinders(Body2 body)
        {
            var rows = new JArray();
            foreach (Face2 face in (object[])body.GetFaces())
            {
                Surface s = face.GetSurface() as Surface;
                if (s == null || !s.IsCylinder()) continue;
                double[] c = (double[])s.CylinderParams;
                if (!Near(c[0], 0) || !Near(c[1], 0) || !Near(Math.Abs(c[5]), 1)) throw new InvalidOperationException("圆柱面不同轴。");
                var zs = new List<double>();
                foreach (Edge edge in (object[])face.GetEdges())
                {
                    Curve curve = edge.GetCurve() as Curve;
                    if (curve != null && curve.IsCircle()) zs.Add(((double[])curve.CircleParams)[2]);
                }
                if (zs.Count < 2) throw new InvalidOperationException("无法测量圆柱面长度。");
                rows.Add(new JObject { ["diameterMm"] = c[6] * 2000, ["zMinMm"] = zs.Min() * 1000, ["zMaxMm"] = zs.Max() * 1000 });
            }
            return rows;
        }
        static void CheckCylinder(JArray rows, double d, double low, double high)
        {
            if (!rows.Any(r => Near(r["diameterMm"].Value<double>() / 1000, d)
                && Near(r["zMinMm"].Value<double>() / 1000, low) && Near(r["zMaxMm"].Value<double>() / 1000, high)))
                throw new InvalidOperationException("孔几何检查失败：直径=" + d * 1000 + "，区间=" + low * 1000 + "至" + high * 1000);
        }
        static void Property(CustomPropertyManager p, string name, string value)
        { p.Add3(name, (int)swCustomInfoType_e.swCustomInfoText, value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue); }
        static void Save(ModelDoc2 model, string path)
        {
            int e = 0, w = 0;
            if (!model.Extension.SaveAs(path, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref e, ref w) || e != 0)
                throw new IOException("保存失败：" + path + "，错误=" + e);
        }
    }
}
