using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using SolidWorksAddinStudy.Services;
using System;
using System.Collections.Generic;
using tools;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        [SolidWorksAddinStudy.Command(2029, "板厚线圆角r3", "零件中长度等于板厚的直线边倒圆角 r3（特征）", "fillet_thickness_lines_r3", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = false, Source = CommandSource.ContextMenu, ShowOnBlankSelection = true)]
        private void FilletThicknessLinesR3()
        {
            try
            {
                StartCancelableCommand();
                if (swApp == null)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：SolidWorks 未初始化");
                    return;
                }

                var swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel == null)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：请先打开零件文档");
                    return;
                }

                if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：当前文档不是零件");
                    return;
                }

                double thicknessMm = get_thickness.run(swModel);
                if (thicknessMm <= 1e-9)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：无法取得板厚，请检查钣金或自定义属性「板厚」");
                    return;
                }

                double thicknessM = thicknessMm / 1000.0;
                const double radiusM = 0.003; // r3

                bool AllEdgesOfFaceAreLines(Face2 face)
                {
                    object edgesObj = face.GetEdges();
                    if (!(edgesObj is object[] faceEdges))
                        return false;
                    foreach (object edgeObj in faceEdges)
                    {
                        if (!(edgeObj is Edge e))
                            continue;
                        ICurve c = e.GetCurve() as ICurve;
                        if (c == null || !c.IsLine())
                            return false;
                    }
                    return true;
                }

                PluginRuntimeLog.WriteLine($"板厚线圆角r3：板厚={thicknessMm:F2}mm，开始扫描零件实体边");

                var partDoc = (PartDoc)swModel;
                object bodiesObj = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, true);
                if (!(bodiesObj is object[] bodies) || bodies.Length == 0)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：零件中没有实体");
                    return;
                }

                var matchedEdges = new List<Edge>();
                foreach (object bodyObj in bodies)
                {
                    if (!(bodyObj is Body2 body))
                        continue;

                    object edgesObj = body.GetEdges();
                    if (!(edgesObj is object[] edges))
                        continue;

                    foreach (object edgeObj in edges)
                    {
                        string PointStr(double[] p) => p?.Length >= 3 ? $"({p[0] * 1000:F3},{p[1] * 1000:F3},{p[2] * 1000:F3})" : "(?,?)";

                        if (!(edgeObj is Edge edge))
                        {
                            PluginRuntimeLog.WriteLine("板厚线圆角r3：对象不是 Edge，跳过");
                            continue;
                        }

                        ICurve curve = edge.GetCurve() as ICurve;
                        if (curve == null)
                        {
                            PluginRuntimeLog.WriteLine("板厚线圆角r3：无法取得曲线，跳过");
                            continue;
                        }

                        if (!curve.IsLine())
                        {
                            PluginRuntimeLog.WriteLine("板厚线圆角r3：不是直线，跳过");
                            continue;
                        }

                        double startParam = 0, endParam = 0;
                        bool closed = false, periodic = false;
                        if (!curve.GetEndParams(out startParam, out endParam, out closed, out periodic))
                        {
                            PluginRuntimeLog.WriteLine("板厚线圆角r3：无法取得端点参数，跳过");
                            continue;
                        }

                        double lenM;
                        try
                        {
                            lenM = curve.GetLength(startParam, endParam);
                        }
                        catch
                        {
                            PluginRuntimeLog.WriteLine("板厚线圆角r3：无法计算长度，跳过");
                            continue;
                        }

                        double midParam = startParam + (endParam - startParam) * 0.5;
                        object evalObj = curve.Evaluate(midParam);
                        double[] pt = evalObj as double[];
                        string pointStr = PointStr(pt);

                        double lenMm = lenM * 1000.0;
                        if (Math.Round(lenMm, 2) != thicknessMm)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：长度 {lenMm:F3}mm 不等于板厚 {thicknessMm:F2}mm，跳过 {pointStr}");
                            continue;
                        }

                        // 相邻两面必须都是平面且互相垂直
                        object adjFacesObj = edge.GetTwoAdjacentFaces2();
                        if (!(adjFacesObj is object[] adjFaces) || adjFaces.Length != 2)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面数量 {((adjFacesObj as object[])?.Length ?? 1)} 不等于2，跳过 {pointStr}");
                            continue;
                        }
                        if (!(adjFaces[0] is Face2 f0) || !(adjFaces[1] is Face2 f1))
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面类型错误，跳过 {pointStr}");
                            continue;
                        }
                        Surface s0 = f0.GetSurface() as Surface;
                        Surface s1 = f1.GetSurface() as Surface;
                        if (s0 == null || s1 == null)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面无法取得 Surface，跳过 {pointStr}");
                            continue;
                        }
                        if (!s0.IsPlane() || !s1.IsPlane())
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面不全是平面（s0.Plane={s0.IsPlane()}, s1.Plane={s1.IsPlane()}），跳过 {pointStr}");
                            continue;
                        }

                        double area0 = f0.GetArea();
                        double area1 = f1.GetArea();
                        double area0Mm2 = area0 * 1e6;
                        double area1Mm2 = area1 * 1e6;
                        if (area0Mm2 <= 10.0 || area1Mm2 <= 10.0)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面面积不足 10mm²（a0={area0Mm2:F2}, a1={area1Mm2:F2}），跳过 {pointStr}");
                            continue;
                        }

                        if (!AllEdgesOfFaceAreLines(f0) || !AllEdgesOfFaceAreLines(f1))
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面的边存在非直线，跳过 {pointStr}");
                            continue;
                        }
                        if (!(f0.Normal is double[] n0) || !(f1.Normal is double[] n1) || n0.Length < 3 || n1.Length < 3)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：无法取得相邻面法向量，跳过 {pointStr}");
                            continue;
                        }
                        double dot = n0[0] * n1[0] + n0[1] * n1[1] + n0[2] * n1[2];
                        if (Math.Abs(dot) > 0.05)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：相邻面不垂直（dot={dot:F3}），跳过 {pointStr}");
                            continue;
                        }

                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：匹配到板厚边，长度 {lenMm:F3}mm，坐标 {pointStr}");
                        matchedEdges.Add(edge);
                    }
                }

                PluginRuntimeLog.WriteLine($"板厚线圆角r3：找到 {matchedEdges.Count} 条长度≈{thicknessMm:F2}mm 的直线边");

                if (matchedEdges.Count == 0)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：没有匹配到需要倒圆角的边");
                    return;
                }

                SelectData selData = ((SelectionMgr)swModel.SelectionManager).CreateSelectData() as SelectData;
                if (selData != null)
                    selData.Mark = 1;

                var edgesByBody = new Dictionary<string, List<Edge>>();
                foreach (Edge edge in matchedEdges)
                {
                    Body2 body = edge.GetBody() as Body2;
                    string bodyName = body?.Name ?? $"Unnamed_{edgesByBody.Count}";
                    if (!edgesByBody.TryGetValue(bodyName, out var list))
                    {
                        list = new List<Edge>();
                        edgesByBody[bodyName] = list;
                    }
                    list.Add(edge);
                }

                int createdCount = 0;
                foreach (var kvp in edgesByBody)
                {
                    swModel.ClearSelection2(true);
                    foreach (Edge edge in kvp.Value)
                    {
                        try
                        {
                            ((IEntity)edge).Select4(true, selData);
                        }
                        catch (Exception ex)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：选择边失败：{ex.Message}");
                        }
                    }

                    int selectedCount = ((SelectionMgr)swModel.SelectionManager).GetSelectedObjectCount2(-1);
                    if (selectedCount == 0)
                        continue;

                    bool batchOk = false;
                    try
                    {
                        int filletOptions = (int)swFeatureFilletOptions_e.swFeatureFilletUniformRadius;
                        object result = swModel.FeatureManager.FeatureFillet3(
                            filletOptions,
                            radiusM,
                            radiusM,
                            0.0,
                            (int)swFeatureFilletType_e.swFeatureFilletType_Simple,
                            (int)swFilletOverFlowType_e.swFilletOverFlowType_Default,
                            (int)swFeatureFilletProfileType_e.swFeatureFilletCircular,
                            null, null, null, null, null, null, null);
                        if (result != null)
                        {
                            batchOk = true;
                            createdCount++;
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {kvp.Key} 的 {selectedCount} 条边合并创建为 1 个倒圆角特征");
                        }
                        else
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {kvp.Key} 批量倒圆角失败（返回 null），准备逐条回退");
                        }
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {kvp.Key} 批量倒圆角失败：{ex.Message}，准备逐条回退");
                    }

                    if (!batchOk)
                    {
                        int fallbackCount = 0;
                        foreach (Edge edge in kvp.Value)
                        {
                            try
                            {
                                swModel.ClearSelection2(true);
                                if (!((IEntity)edge).Select4(true, selData))
                                    continue;
                                int filletOptions = (int)swFeatureFilletOptions_e.swFeatureFilletUniformRadius;
                                object result = swModel.FeatureManager.FeatureFillet3(
                                    filletOptions,
                                    radiusM,
                                    radiusM,
                                    0.0,
                                    (int)swFeatureFilletType_e.swFeatureFilletType_Simple,
                                    (int)swFilletOverFlowType_e.swFilletOverFlowType_Default,
                                    (int)swFeatureFilletProfileType_e.swFeatureFilletCircular,
                                    null, null, null, null, null, null, null);
                                if (result != null)
                                    fallbackCount++;
                            }
                            catch (Exception ex2)
                            {
                                PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {kvp.Key} 逐条回退失败：{ex2.Message}");
                            }
                        }
                        createdCount += fallbackCount;
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {kvp.Key} 逐条回退创建 {fallbackCount} 个倒圆角特征");
                    }
                }

                PluginRuntimeLog.WriteLine($"板厚线圆角r3：共创建 {createdCount} 个倒圆角特征（{matchedEdges.Count} 条边）");
            }
            catch (OperationCanceledException)
            {
                PluginRuntimeLog.WriteLine("板厚线圆角r3：命令已中止");
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine($"板厚线圆角r3：失败：{ex.Message}");
            }
        }
    }
}
