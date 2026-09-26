using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        // STEP carries analytic faces and topology. No mesh fitting and no XR/GLB exporter.
        private BridgeResponse ExportFeudal3dExactPart(BridgeRequest request) => RunOnMainThread(() =>
        {
            var app = GetSwApp();
            var original = app?.ActiveDoc as ModelDoc2;
            ModelDoc2 part = null;
            string originalConfiguration = null;
            try
            {
                string path = request.DocumentPath;
                string destination = Path.GetFullPath(request.DestinationPath);
                string configuration = (string)request.Arguments?["configuration"];
                if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return BridgeResponse.Fail("需要已有的 SLDPRT 零件路径");
                if (!destination.EndsWith(".step", StringComparison.OrdinalIgnoreCase) || File.Exists(destination)) return BridgeResponse.Fail("目标必须是尚不存在的 .step 文件");
                part = app.GetOpenDocumentByName(path) as ModelDoc2;
                if (part == null) return BridgeResponse.Fail("零件尚未在 SolidWorks 中解析，未导出");
                originalConfiguration = part.ConfigurationManager.ActiveConfiguration.Name;
                if (!string.IsNullOrEmpty(configuration) && configuration != originalConfiguration && !part.ShowConfiguration2(configuration)) return BridgeResponse.Fail("无法切换到组件引用配置");
                int activateError = 0;
                app.ActivateDoc3(part.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateError);
                part.ClearSelection2(true);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                int error = 0, warning = 0;
                bool ok = part.Extension.SaveAs(destination, 0, (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy, null, ref error, ref warning);
                if (!ok || !File.Exists(destination)) return BridgeResponse.Fail($"精确 STEP 导出失败：{error} / {warning}");
                var features = new JArray();
                for (var f = part.FirstFeature() as Feature; f != null; f = f.GetNextFeature() as Feature)
                {
                    var dimensions = new JArray();
                    for (var dd = f.GetFirstDisplayDimension() as DisplayDimension; dd != null; dd = f.GetNextDisplayDimension(dd) as DisplayDimension)
                    {
                        if (dd.GetDimension2(0) is Dimension dim) dimensions.Add(new JObject { ["name"] = dim.FullName, ["valueSI"] = dim.SystemValue });
                    }
                    features.Add(new JObject { ["name"] = f.Name, ["type"] = f.GetTypeName2(), ["suppressed"] = f.IsSuppressed(), ["dimensions"] = dimensions });
                }
                double volumeM3 = 0; int bodyCount = 0;
                foreach (var body in (((PartDoc)part).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[] ?? Array.Empty<object>()).OfType<Body2>())
                { bodyCount++; if (body.GetMassProperties(1) is double[] mass && mass.Length > 3) volumeM3 += mass[3]; }
                return new BridgeResponse { Success = true, Message = "精确零件已导出", Data = new JObject {
                    ["path"] = path, ["configuration"] = part.ConfigurationManager.ActiveConfiguration.Name, ["stepPath"] = destination,
                    ["sourceVolumeMm3"] = volumeM3 * 1e9, ["sourceSolidCount"] = bodyCount, ["sourceFeatures"] = features, ["exportWarning"] = warning } };
            }
            catch (Exception ex) { return BridgeResponse.Fail("精确零件导出失败：" + ex.Message); }
            finally
            {
                if (part != null && originalConfiguration != null && part.ConfigurationManager.ActiveConfiguration.Name != originalConfiguration) part.ShowConfiguration2(originalConfiguration);
                if (original != null) { int e = 0; app.ActivateDoc3(original.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref e); }
            }
        });

    }
}
