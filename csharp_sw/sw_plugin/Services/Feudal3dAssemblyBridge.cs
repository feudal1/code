using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        // A fresh snapshot of the active configuration.
        // 装配复刻走「特征素材」路线：层级/配合/变换 + 每零件轻量网格与解析圆柱面（mm），
        // 由前端 feudal3d 用自身特征几何绘制（可编辑）。不再导出 GLB ——
        // SolidWorks 2025 原生 SaveAs GLB 导出器同会话第二次导出会在 ucrtbase 崩溃（BEX64）。
        private BridgeResponse CaptureFeudal3dAssemblyBridge(bool metadataOnly = false) => RunOnMainThread(() =>
        {
            try
            {
                var app = GetSwApp();
                if (app?.ActiveDoc is not ModelDoc2 doc || doc is not AssemblyDoc)
                    return BridgeResponse.Fail("请先激活需要复现的装配体");
                var warnings = new JArray();
                var components = new JArray();
                var mates = new JArray();
                Configuration cfg = doc.ConfigurationManager.ActiveConfiguration;
                Component2 root = cfg.GetRootComponent3(true) as Component2;
                if (root == null) return BridgeResponse.Fail("无法读取活动配置的装配树");
                void ReadMates(ModelDoc2 owner, string scope, Feature first)
                {
                    var seen = new HashSet<string>();
                    void Visit(Feature f)
                    {
                        if (f == null || !seen.Add(f.Name + "|" + f.GetTypeName2())) return;
                        if (f.GetSpecificFeature2() is Mate2 mate)
                        {
                            var entities = new JArray();
                            var row = new JObject { ["id"] = scope + "/@mate/" + f.Name, ["scope"] = scope,
                                ["name"] = f.Name, ["type"] = ((swMateType_e)mate.Type).ToString(),
                                ["alignment"] = ((swMateAlign_e)mate.Alignment).ToString(),
                                ["suppressed"] = f.IsSuppressed(), ["entities"] = entities };
                            row["errorCode"] = f.GetErrorCode2(out _);
                            try { row["flipped"] = mate.Flipped; row["maximumVariationSI"] = mate.MaximumVariation;
                                row["minimumVariationSI"] = mate.MinimumVariation; } catch (Exception ex) { warnings.Add(row["id"] + ": " + ex.Message); }
                            try { var dd = f.GetFirstDisplayDimension() as DisplayDimension;
                                if (dd?.GetDimension2(0) is Dimension dim) row["dimensionSI"] = dim.SystemValue; } catch { }
                            for (int i = 0; i < mate.GetMateEntityCount(); i++)
                            {
                                try
                                {
                                    var e = mate.MateEntity(i) as MateEntity2;
                                    var c = e.ReferenceComponent as Component2;
                                    string n = c?.Name2 ?? "";
                                    if (c?.IsRoot() == true || n == root.Name2) n = "";
                                    else if (scope != "" && n != "" && n != scope && !n.StartsWith(scope + "/", StringComparison.Ordinal)) n = scope + "/" + n;
                                    object reference = e.Reference;
                                    var er = new JObject { ["componentId"] = n, ["reportedType"] = e.ReferenceType,
                                        ["type"] = reference is Face2 ? "face" : reference is Edge ? "edge" : reference is Vertex ? "vertex" : "reference" };
                                    try { er["parametersSI"] = JArray.FromObject((Array)e.EntityParams); } catch (Exception ex) { warnings.Add(row["id"] + " entity parameters: " + ex.Message); }
                                    if (reference != null)
                                    {
                                        // 不再调用 GetPersistReference3：批量调用偶发把 SW 主线程挂死，且本快照用不到
                                        if (reference is Face2 face)
                                        {
                                            var surf = face.GetSurface() as Surface;
                                            er["surfaceType"] = surf.Identity();
                                            if (surf.IsPlane()) er["surfaceParametersSI"] = JArray.FromObject(surf.PlaneParams);
                                            else if (surf.IsCylinder()) er["surfaceParametersSI"] = JArray.FromObject(surf.CylinderParams);
                                            else if (surf.IsCone()) er["surfaceParametersSI"] = JArray.FromObject(surf.ConeParams);
                                            else if (surf.IsSphere()) er["surfaceParametersSI"] = JArray.FromObject(surf.SphereParams);
                                            er["areaM2"] = face.GetArea();
                                        }
                                    }
                                    else er["referenceUnavailable"] = true;
                                    entities.Add(er);
                                }
                                catch (Exception ex) { warnings.Add(row["id"] + " entity " + i + ": " + ex.Message); }
                            }
                            mates.Add(row);
                        }
                        for (var child = f.GetFirstSubFeature() as Feature; child != null; child = child.GetNextSubFeature() as Feature) Visit(child);
                    }
                    for (var f = first; f != null; f = f.GetNextFeature() as Feature) Visit(f);
                }
                ReadMates(doc, "", doc.FirstFeature() as Feature);

                // 每个唯一（文档+配置）提取一份特征素材：粗网格（体素反推盒）+ 解析圆柱面（精确圆柱/孔）
                const double coarseToleranceM = 0.00002; // 0.02 mm，保留孔、薄壁和圆角边界
                var parts = new JObject();
                var docKeyOfComponent = new Dictionary<string, string>();
                int walked = 0;
                void Walk(Component2 parent, string parentId)
                {
                    foreach (var c in (parent.GetChildren() as object[] ?? Array.Empty<object>()).OfType<Component2>())
                    {
                        walked++;
                        if (walked % 20 == 0)
                            PluginRuntimeLog.WriteLine($"[feudal3d] 装配遍历 {walked} …");
                        string id = c.Name2;
                        var model = c.GetModelDoc2() as ModelDoc2;
                        bool assembly = model?.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY || (c.GetPathName() ?? "").EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                        var row = new JObject { ["id"] = id, ["parentId"] = parentId, ["name"] = id.Split('/').Last(),
                            ["path"] = c.GetPathName(), ["configuration"] = c.ReferencedConfiguration,
                            ["assembly"] = assembly, ["suppressed"] = c.IsSuppressed(), ["hidden"] = c.IsHidden(false),
                            ["fixed"] = c.IsFixed() };
                        try { if (c.GetTotalTransform(false) is MathTransform tr) row["transformSI"] = JArray.FromObject(tr.ArrayData); } catch (Exception ex) { warnings.Add(id + ": " + ex.Message); }
                        components.Add(row);
                        if (!c.IsSuppressed())
                        {
                            if (assembly && model != null) ReadMates(model, id, c.FirstFeature() as Feature);
                            if (assembly) Walk(c, id);
                            if (model == null) warnings.Add(id + ": 组件未解析，配合可能不完整");
                            else if (!assembly && !metadataOnly)
                            {
                                string docKey = (c.GetPathName() ?? "?") + "|" + c.ReferencedConfiguration;
                                docKeyOfComponent[id] = docKey;
                                if (!parts.ContainsKey(docKey))
                                {
                                    PluginRuntimeLog.WriteLine($"[feudal3d] 零件素材 {Path.GetFileName(c.GetPathName() ?? "?")} …");
                                    var bodyWarnings = new List<string>();
                                    var meshes = new List<Feudal3dAssemblyGeometry.BodyMesh>();
                                    var cylinders = new JArray();
                                    int bodyCount = 0;
                                    try
                                    {
                                        foreach (var b in (c.GetBodies2((int)swBodyType_e.swAllBodies) as object[] ?? Array.Empty<object>()).OfType<Body2>())
                                        {
                                            bodyCount++;
                                            if (Feudal3dAssemblyGeometry.TryTessellateBody(b, coarseToleranceM, bodyWarnings, out var bm))
                                                meshes.Add(bm);
                                            var cyl = Feudal3dAssemblyGeometry.AnalyzeCylinders(b);
                                            foreach (var r in (JArray)cyl["cylinders"]) cylinders.Add(r);
                                        }
                                    }
                                    catch (Exception ex) { bodyWarnings.Add(id + " 体遍历: " + ex.Message); }
                                    var partRow = new JObject { ["bodies"] = bodyCount,
                                        ["chordToleranceMm"] = coarseToleranceM * 1000 };
                                    if (meshes.Count > 1) partRow["bodyMeshes"] = new JArray(meshes.Select(m => Feudal3dAssemblyGeometry.QuantizeMesh(new[] { m }, 0.001)));
                                    if (meshes.Count > 0)
                                    {
                                        var q = Feudal3dAssemblyGeometry.QuantizeMesh(meshes, 0.001);
                                        if (q != null) partRow["mesh"] = q;
                                    }
                                    if (cylinders.Count > 0) partRow["cylinders"] = cylinders;
                                    foreach (var w in bodyWarnings.Take(3)) warnings.Add(w);
                                    parts[docKey] = partRow;
                                }
                            }
                        }
                    }
                }
                Walk(root, "");

                var componentIds = new HashSet<string>(components.Select(c => (string)c["id"]));
                foreach (var m in mates)
                    foreach (var e in (JArray)m["entities"])
                        if (!string.IsNullOrEmpty((string)e["componentId"]) && !componentIds.Contains((string)e["componentId"]))
                            warnings.Add((string)m["id"] + ": 配合组件引用未出现在装配树：" + (string)e["componentId"]);

                var dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "SolidWorksAddinStudy", "feudal3d", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));
                Directory.CreateDirectory(dir);
                var data = new JObject { ["format"] = "feudal3d-assembly-2", ["sourcePath"] = doc.GetPathName(),
                    ["name"] = doc.GetTitle(), ["configuration"] = cfg.Name, ["capturedAt"] = DateTime.UtcNow.ToString("o"),
                    ["components"] = components, ["mates"] = mates, ["warnings"] = warnings,
                    ["parts"] = parts,
                    ["units"] = "mm（变换矩阵平移为米，前端×1000）",
                    ["constraintMode"] = "captured-references",
                    ["snapshotPath"] = Path.Combine(dir, "assembly.f3d.json") };
                File.WriteAllText((string)data["snapshotPath"], data.ToString(Newtonsoft.Json.Formatting.None));
                return new BridgeResponse { Success = true, Message = $"已读取 {components.Count} 个组件、{mates.Count} 条配合、{parts.Count} 个零件素材", Data = data };
            }
            catch (Exception ex) { return BridgeResponse.Fail("Feudal3D 装配读取失败：" + ex.Message); }
        });
    }
}
