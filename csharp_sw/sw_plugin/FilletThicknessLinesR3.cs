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
                // 焊接缝：两条板厚边端点距离 < 0.5mm（且非共点拐角）则两边都不倒圆角
                const double weldEndpointTolMm = 0.5;
                const double sameCornerTolMm = 0.01; // 共点/共拐角（浮点与 COM 顶点）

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

                string PointStr(double[] p) =>
                    p?.Length >= 3 ? $"({p[0] * 1000:F3},{p[1] * 1000:F3},{p[2] * 1000:F3})" : "(?,?)";

                bool TryGetEdgeEndpoints(Edge edge, out double[] p0, out double[] p1, out Vertex v0, out Vertex v1)
                {
                    p0 = null;
                    p1 = null;
                    v0 = edge.GetStartVertex() as Vertex;
                    v1 = edge.GetEndVertex() as Vertex;
                    if (v0 != null)
                        p0 = v0.GetPoint() as double[];
                    if (v1 != null)
                        p1 = v1.GetPoint() as double[];
                    if (p0 != null && p0.Length >= 3 && p1 != null && p1.Length >= 3)
                        return true;

                    // 顶点不可用时用曲线端点兜底
                    ICurve curve = edge.GetCurve() as ICurve;
                    if (curve == null)
                        return false;
                    double startParam = 0, endParam = 0;
                    bool closed = false, periodic = false;
                    if (!curve.GetEndParams(out startParam, out endParam, out closed, out periodic))
                        return false;
                    p0 = curve.Evaluate(startParam) as double[];
                    p1 = curve.Evaluate(endParam) as double[];
                    return p0 != null && p0.Length >= 3 && p1 != null && p1.Length >= 3;
                }

                double DistMm(double[] a, double[] b)
                {
                    double dx = a[0] - b[0];
                    double dy = a[1] - b[1];
                    double dz = a[2] - b[2];
                    return Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000.0;
                }

                string AdjacentFaceAreasStr(Edge edge)
                {
                    try
                    {
                        object adjacentObj = edge.GetTwoAdjacentFaces2();
                        if (!(adjacentObj is object[] adjacentFaces) || adjacentFaces.Length == 0)
                            return "?";

                        var areas = new List<double>();
                        foreach (object faceObj in adjacentFaces)
                        {
                            if (faceObj is Face2 face)
                                areas.Add(face.GetArea() * 1e6);
                        }
                        areas.Sort();
                        return string.Join("/", areas.ConvertAll(area => area.ToString("F2"))) + "mm²";
                    }
                    catch (Exception ex)
                    {
                        return $"读取失败({ex.Message})";
                    }
                }

                bool IsSameCorner(
                    double[] a0, double[] a1, Vertex va0, Vertex va1,
                    double[] b0, double[] b1, Vertex vb0, Vertex vb1)
                {
                    // 共拓扑顶点 = 正常拐角相连，不是焊接缝
                    if (va0 != null && (ReferenceEquals(va0, vb0) || ReferenceEquals(va0, vb1)))
                        return true;
                    if (va1 != null && (ReferenceEquals(va1, vb0) || ReferenceEquals(va1, vb1)))
                        return true;
                    // COM RCW 可能不是同一引用：端点距离极小也视为共拐角
                    double minDistMm = Math.Min(
                        Math.Min(DistMm(a0, b0), DistMm(a0, b1)),
                        Math.Min(DistMm(a1, b0), DistMm(a1, b1)));
                    return minDistMm < sameCornerTolMm;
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
                var matchedEndpoints = new List<(double[] P0, double[] P1, Vertex V0, Vertex V1)>();
                var matchedBodyIndexes = new List<int>();
                var bodyNames = new Dictionary<int, string>();
                for (int bodyIndex = 0; bodyIndex < bodies.Length; bodyIndex++)
                {
                    object bodyObj = bodies[bodyIndex];
                    if (!(bodyObj is Body2 body))
                        continue;

                    bodyNames[bodyIndex] = string.IsNullOrWhiteSpace(body.Name)
                        ? $"实体{bodyIndex + 1}"
                        : body.Name;

                    object edgesObj = body.GetEdges();
                    if (!(edgesObj is object[] edges))
                        continue;

                    foreach (object edgeObj in edges)
                    {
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

                        if (!TryGetEdgeEndpoints(edge, out double[] ep0, out double[] ep1, out Vertex ev0, out Vertex ev1))
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：无法取得端点坐标，跳过 {pointStr}");
                            continue;
                        }

                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：匹配到板厚边，长度 {lenMm:F3}mm，坐标 {pointStr}");
                        matchedEdges.Add(edge);
                        matchedEndpoints.Add((ep0, ep1, ev0, ev1));
                        matchedBodyIndexes.Add(bodyIndex);
                    }
                }

                PluginRuntimeLog.WriteLine($"板厚线圆角r3：找到 {matchedEdges.Count} 条长度≈{thicknessMm:F2}mm 的直线边");

                // 焊接缝过滤：两条板厚边若端点距离 < 0.5mm 且非共点拐角，两边都不倒圆角
                if (matchedEdges.Count >= 2)
                {
                    var skipWeld = new bool[matchedEdges.Count];
                    for (int i = 0; i < matchedEdges.Count; i++)
                    {
                        for (int j = i + 1; j < matchedEdges.Count; j++)
                        {
                            var a = matchedEndpoints[i];
                            var b = matchedEndpoints[j];
                            if (IsSameCorner(a.P0, a.P1, a.V0, a.V1, b.P0, b.P1, b.V0, b.V1))
                                continue;

                            double minDistMm = Math.Min(
                                Math.Min(DistMm(a.P0, b.P0), DistMm(a.P0, b.P1)),
                                Math.Min(DistMm(a.P1, b.P0), DistMm(a.P1, b.P1)));
                            if (minDistMm < weldEndpointTolMm)
                            {
                                skipWeld[i] = true;
                                skipWeld[j] = true;
                                PluginRuntimeLog.WriteLine(
                                    $"板厚线圆角r3：焊接缝跳过（端点距 {minDistMm:F3}mm < {weldEndpointTolMm}mm）：" +
                                    $"{PointStr(a.P0)}/{PointStr(a.P1)} [邻面面积 {AdjacentFaceAreasStr(matchedEdges[i])}] 与 " +
                                    $"{PointStr(b.P0)}/{PointStr(b.P1)} [邻面面积 {AdjacentFaceAreasStr(matchedEdges[j])}]");
                            }
                        }
                    }

                    var filteredEdges = new List<Edge>();
                    var filteredBodyIndexes = new List<int>();
                    for (int i = 0; i < matchedEdges.Count; i++)
                    {
                        if (!skipWeld[i])
                        {
                            filteredEdges.Add(matchedEdges[i]);
                            filteredBodyIndexes.Add(matchedBodyIndexes[i]);
                        }
                    }
                    int skipped = matchedEdges.Count - filteredEdges.Count;
                    if (skipped > 0)
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：因焊接缝跳过 {skipped} 条边，剩余 {filteredEdges.Count} 条倒圆角");
                    matchedEdges = filteredEdges;
                    matchedBodyIndexes = filteredBodyIndexes;
                }

                if (matchedEdges.Count == 0)
                {
                    PluginRuntimeLog.WriteLine("板厚线圆角r3：没有匹配到需要倒圆角的边");
                    return;
                }

                SelectData selData = ((SelectionMgr)swModel.SelectionManager).CreateSelectData() as SelectData;
                if (selData != null)
                    selData.Mark = 1;

                byte[] GetPersistReference(Edge edge)
                {
                    try
                    {
                        object persist = swModel.Extension.GetPersistReference3(edge);
                        if (persist is byte[] bytes)
                            return bytes;
                        if (persist is Array arr && arr.Length > 0)
                        {
                            var converted = new byte[arr.Length];
                            for (int i = 0; i < arr.Length; i++)
                                converted[i] = Convert.ToByte(arr.GetValue(i));
                            return converted;
                        }
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：保存边引用失败：{ex.Message}");
                    }
                    return null;
                }

                Edge ResolveEdge(Edge original, byte[] persistReference)
                {
                    if (persistReference != null)
                    {
                        try
                        {
                            int errorCode = 0;
                            object resolved = swModel.Extension.GetObjectByPersistReference3(persistReference, out errorCode);
                            if (resolved is Edge edge)
                                return edge;
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：恢复边引用失败，错误码 {errorCode}");
                        }
                        catch (Exception ex)
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：恢复边引用异常：{ex.Message}");
                        }
                    }
                    return original;
                }

                // 必须按 GetBodies2 返回的实体身份分组，不能用实体名或 Edge.GetBody() 合并。
                // 同时保存持久引用：前一个实体生成圆角并重建后，再恢复下一个实体的有效边对象。
                var edgesByBody = new Dictionary<int, List<(Edge Edge, byte[] PersistReference)>>();
                for (int i = 0; i < matchedEdges.Count; i++)
                {
                    int bodyIndex = matchedBodyIndexes[i];
                    if (!edgesByBody.TryGetValue(bodyIndex, out var list))
                    {
                        list = new List<(Edge Edge, byte[] PersistReference)>();
                        edgesByBody[bodyIndex] = list;
                    }
                    Edge edge = matchedEdges[i];
                    list.Add((edge, GetPersistReference(edge)));
                }

                int createdCount = 0;
                foreach (var kvp in edgesByBody)
                {
                    string bodyName = bodyNames.TryGetValue(kvp.Key, out string name)
                        ? name
                        : $"实体{kvp.Key + 1}";
                    swModel.ClearSelection2(true);
                    foreach (var edgeRef in kvp.Value)
                    {
                        try
                        {
                            Edge edge = ResolveEdge(edgeRef.Edge, edgeRef.PersistReference);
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
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {bodyName} 的 {selectedCount} 条边合并创建为 1 个倒圆角特征");
                        }
                        else
                        {
                            PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {bodyName} 批量倒圆角失败（返回 null），准备逐条回退");
                        }
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {bodyName} 批量倒圆角失败：{ex.Message}，准备逐条回退");
                    }

                    if (!batchOk)
                    {
                        int fallbackCount = 0;
                        foreach (var edgeRef in kvp.Value)
                        {
                            try
                            {
                                swModel.ClearSelection2(true);
                                Edge edge = ResolveEdge(edgeRef.Edge, edgeRef.PersistReference);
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
                                PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {bodyName} 逐条回退失败：{ex2.Message}");
                            }
                        }
                        createdCount += fallbackCount;
                        PluginRuntimeLog.WriteLine($"板厚线圆角r3：实体 {bodyName} 逐条回退创建 {fallbackCount} 个倒圆角特征");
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
