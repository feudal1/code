using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>New editable hex/round shaft with two axial ISO tapped blind holes. Dimensions in mm.</summary>
    public static class CreateHexStepShaft
    {
        public static JObject Create(SldWorks app, string path, JObject args)
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(path), ".sldprt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("documentPath 必须是 .SLDPRT");
            if (File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".step")))
                throw new IOException("目标文件已存在，请指定新路径，避免覆盖。");
            double af = Number(args, "acrossFlatsMm", 24) / 1000;
            double hl = Number(args, "hexLengthMm", 95) / 1000;
            double rd = Number(args, "shaftDiameterMm", 20) / 1000;
            double rl = Number(args, "shaftLengthMm", 120) / 1000;
            if (af <= .016 || rd <= .016 || rd > af || hl < .04 || rl < .05)
                throw new ArgumentException("尺寸必须容纳 M12/M16 盲孔且圆轴直径不大于六角对边。");
            string template = args?["templatePath"]?.ToString();
            if (!File.Exists(template)) template = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            string assemblyLocation = typeof(CreateHexStepShaft).Assembly.Location;
            if (!File.Exists(template) && !string.IsNullOrWhiteSpace(assemblyLocation))
                template = Path.Combine(Path.GetDirectoryName(assemblyLocation), "gb_part.prtdot");
            if (!File.Exists(template)) template = app.GetDocumentTemplate((int)swDocumentTypes_e.swDocPART, "", 0, 0, 0);
            if (!File.Exists(template)) throw new IOException("未找到零件模板。");
            template = Path.GetFullPath(template);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var model = app.NewDocument(template, 0, 0, 0) as ModelDoc2;
            if (model == null) throw new InvalidOperationException("新建零件失败。");
            var features = new List<Feature>();
            Feature plane = model.FirstFeature() as Feature;
            while (plane != null && plane.GetTypeName2() != "RefPlane") plane = plane.GetNextFeature() as Feature;
            if (plane == null) throw new InvalidOperationException("模板缺少基准面。");
            model.ClearSelection2(true);
            plane.Select2(false, 0);
            model.SketchManager.InsertSketch(true);
            // Six explicitly sized edges, constrained fixed so the supplied profile cannot drift.
            double r = af / Math.Sqrt(3);
            for (int i = 0; i < 6; i++)
            {
                double a = i * Math.PI / 3, b = (i + 1) * Math.PI / 3;
                SketchSegment line = model.SketchManager.CreateLine(r * Math.Cos(a), r * Math.Sin(a), 0,
                    r * Math.Cos(b), r * Math.Sin(b), 0);
                if (line == null) throw new InvalidOperationException("六角草图创建失败。");
                line.Select4(false, null);
                model.SketchAddConstraints("sgFIXED");
            }
            model.ClearSelection2(true);
            model.SketchManager.InsertSketch(true);
            Feature hex = Extrude(model, hl, false);
            hex.Name = "六角_S" + (af * 1000) + "_长" + (hl * 1000);
            features.Add(hex);
            model.ClearSelection2(true);
            plane.Select2(false, 0);
            model.SketchManager.InsertSketch(true);
            SketchSegment circle = model.SketchManager.CreateCircleByRadius(0, 0, 0, rd / 2);
            if (circle == null) throw new InvalidOperationException("圆轴草图创建失败。");
            circle.Select4(false, null);
            bool inputOnCreate = app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            DisplayDimension display;
            try
            {
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                display = model.AddDiameterDimension2(rd, 0, 0) as DisplayDimension;
            }
            finally { app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, inputOnCreate); }
            if (display == null) throw new InvalidOperationException("圆轴直径标注失败。");
            Dimension dim = display.GetDimension2(0);
            dim.SystemValue = rd;
            dim.Tolerance.Type = (int)swTolType_e.swTolBILAT;
            if (!dim.Tolerance.SetValues(-0.00005, -0.00003))
                throw new InvalidOperationException("设置圆轴公差失败。");
            model.ClearSelection2(true);
            model.SketchManager.InsertSketch(true);
            Feature shaft = Extrude(model, rl, true);
            shaft.Name = "圆轴_直径" + (rd * 1000) + "_长" + (rl * 1000);
            features.Add(shaft);
            var holes = new JArray();
            features.Add(Tap(model, hl, -1, "M12x1.75", .0102, .024, .030, holes));
            features.Add(Tap(model, -rl, 1, "M16x2.0", .014, .032, .038, holes));
            model.ClearSelection2(true);
            model.ForceRebuild3(false);
            foreach (Feature feature in features)
            {
                bool warning;
                int code = feature.GetErrorCode2(out warning);
                if (code != 0) throw new InvalidOperationException(feature.Name + " 重建错误: " + code);
            }
            object[] bodies = ((PartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null || bodies.Length != 1) throw new InvalidOperationException("模型未形成单一实体。");
            Body2 body = (Body2)bodies[0];
            double x, y, zmax, zmin;
            body.GetExtremePoint(0, 0, 1, out x, out y, out zmax);
            body.GetExtremePoint(0, 0, -1, out x, out y, out zmin);
            if (Math.Abs(zmax - hl) > 1e-7 || Math.Abs(zmin + rl) > 1e-7)
                throw new InvalidOperationException("轴向尺寸或拉伸方向不符。");
            double ymax, ymin, unused;
            body.GetExtremePoint(0, 1, 0, out x, out ymax, out unused);
            body.GetExtremePoint(0, -1, 0, out x, out ymin, out unused);
            if (Math.Abs(ymax - ymin - af) > 1e-7) throw new InvalidOperationException("六角对边尺寸不符。");
            var props = model.Extension.CustomPropertyManager[""];
            Property(props, "名称", "滚轴固定轴2升高");
            Property(props, "材料规格", "六角柱" + af * 1000 + "X" + (hl + rl) * 1000);
            Property(props, "表面处理", "镀锌");
            Property(props, "数量", "2");
            Property(props, "圆轴公差", "上偏差 -0.03 mm；下偏差 -0.05 mm");
            Property(props, "建模说明", "未指定材料牌号；螺距按粗牙 M12x1.75/M16x2；螺纹深24/32；底孔深30/38及118度钻尖为建模假设；采用孔向导及装饰螺纹。");
            model.MaterialPropertyValues = new double[] { .72, .75, .79, .3, .7, .75, .45, 0, 0 };
            model.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
            model.ViewZoomtofit2();
            int errors = 0, warnings = 0;
            if (!model.Extension.SaveAs(path, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings) || errors != 0)
                throw new IOException("保存零件失败: " + errors);
            string step = Path.ChangeExtension(path, ".step");
            errors = warnings = 0;
            bool stepSaved = model.Extension.SaveAs(step, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings);
            return new JObject {
                ["documentPath"] = path, ["stepPath"] = stepSaved && errors == 0 ? step : "",
                ["solidBodies"] = bodies.Length, ["lengthMm"] = (zmax - zmin) * 1000,
                ["acrossFlatsMm"] = (ymax - ymin) * 1000, ["shaftDiameterMm"] = dim.SystemValue * 1000,
                ["holes"] = holes,
                ["features"] = new JArray(features.ConvertAll(f => f.Name)),
                ["shaftDiameterDimension"] = dim.FullName,
                ["threadRepresentation"] = "Hole Wizard with cosmetic threads",
                ["assumptions"] = "M12x1.75, M16x2; drill depths 30/38 mm; 118 degree drill points; material grade unspecified"
            };
        }

        static double Number(JObject args, string key, double fallback)
        {
            double v = args?[key]?.Value<double>() ?? fallback;
            if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) throw new ArgumentException(key + " 必须为正数。");
            return v;
        }
        static void Property(CustomPropertyManager manager, string key, string value)
        { manager.Add3(key, (int)swCustomInfoType_e.swCustomInfoText, value, (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue); }

        static Feature Extrude(ModelDoc2 model, double depth, bool reverse)
        {
            Feature f = model.FeatureManager.FeatureExtrusion2(true, false, reverse, 0, 0, depth, .001,
                false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
            if (f == null) throw new InvalidOperationException("凸台拉伸失败。");
            return f;
        }

        static Feature Tap(ModelDoc2 model, double z, double direction, string size, double drillDiameter, double threadDepth, double drillDepth, JArray holes)
        {
            model.ClearSelection2(true);
            if (!model.Extension.SelectByRay(0, 0, z - direction * .01, 0, 0, direction, .0001,
                (int)swSelectType_e.swSelFACES, false, 0, 0)) throw new InvalidOperationException("未选中螺纹孔端面: " + size);
            Feature hole = model.FeatureManager.HoleWizard5((int)swWzdGeneralHoleTypes_e.swWzdTap,
                (int)swWzdHoleStandards_e.swStandardISO, (int)swWzdHoleStandardFastenerTypes_e.swStandardISOTappedHole,
                size, 0, drillDiameter, drillDepth, -1, threadDepth, -1, -1, -1, -1, 118 * Math.PI / 180,
                (int)swWzdHoleCosmeticThreadTypes_e.swCosmeticThreadWithCallout, 0, -1, -1, -1, -1,
                "", false, true, true, false, false, false);
            if (hole == null) throw new InvalidOperationException("孔向导创建失败: " + size);
            hole.Name = size + "_螺纹深" + threadDepth * 1000;
            var def = hole.GetDefinition() as WizardHoleFeatureData2;
            if (def == null || Math.Abs(def.ThreadDepth - threadDepth) > 1e-7 || Math.Abs(def.TapDrillDepth - drillDepth) > 1e-7)
                throw new InvalidOperationException("孔向导实际孔深不匹配: " + size);
            if (Math.Abs(def.TapDrillDiameter - drillDiameter) > 1e-7)
                throw new InvalidOperationException("孔向导实际底孔直径不匹配: " + size);
            holes.Add(new JObject { ["size"] = size, ["threadDepthMm"] = def.ThreadDepth * 1000,
                ["drillDepthMm"] = def.TapDrillDepth * 1000, ["drillDiameterMm"] = def.TapDrillDiameter * 1000 });
            return hole;
        }
    }
}
