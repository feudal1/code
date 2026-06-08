using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>配合实体解析结果（零件文档上下文中的几何 + 所属组件）。</summary>
    public sealed class MateEntityResolveResult
    {
        public Component2? Component { get; set; }
        public object? PartEntity { get; set; }
        public string Method { get; set; } = "";
        public double Score { get; set; }
        public string Detail { get; set; } = "";
    }

    public sealed class MateRestoreItemResult
    {
        public string MateName { get; set; } = "";
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public List<MateEntityResolveResult> Entities { get; set; } = new List<MateEntityResolveResult>();
    }

    public sealed class MateRestoreSummary
    {
        public int Attempted { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public List<MateRestoreItemResult> Items { get; set; } = new List<MateRestoreItemResult>();
    }

    /// <summary>
    /// 从配合标注 JSON 重建装配配合：零件路径/点云定位组件，WL 拓扑或点云定位面/边/点。
    /// </summary>
    public static class MateAnnotationRestorer
    {
        private const double AreaToleranceMm2 = 5.0;
        private const double PointCloudAcceptScoreMm2 = 400.0;
        private const int PointCloudGridSize = 4;

        public static MateRestoreSummary RestoreForAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            AssemblyMateAnnotationSnapshot snapshot,
            IReadOnlyList<string>? mateNamesFilter,
            out string? errorMessage)
        {
            errorMessage = null;
            var summary = new MateRestoreSummary();

            if (swApp == null || assemblyDoc == null)
            {
                errorMessage = "SolidWorks 或装配体文档未就绪";
                return summary;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "本命令仅在装配体窗口中可用";
                return summary;
            }

            if (snapshot?.Mates == null || snapshot.Mates.Count == 0)
            {
                errorMessage = "配合标注快照为空";
                return summary;
            }

            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            List<Component2> components = CollectLoadedComponents(asmDoc);

            if (components.Count == 0)
            {
                errorMessage = "装配体中无已加载零件组件（请先解除轻化或打开零件）";
                return summary;
            }

            IEnumerable<RegisteredMateRecord> mates = snapshot.Mates;
            if (mateNamesFilter != null && mateNamesFilter.Count > 0)
            {
                var filterSet = new HashSet<string>(mateNamesFilter, StringComparer.OrdinalIgnoreCase);
                mates = mates.Where(m => filterSet.Contains(m.MateName?.Trim() ?? ""));
            }

            foreach (RegisteredMateRecord mate in mates)
            {
                if (mate == null || string.IsNullOrWhiteSpace(mate.MateName))
                {
                    continue;
                }

                summary.Attempted++;
                var item = new MateRestoreItemResult { MateName = mate.MateName.Trim() };

                if (mate.Entities == null || mate.Entities.Count < 2)
                {
                    item.Message = "标注实体不足 2 个，无法创建配合";
                    summary.Items.Add(item);
                    summary.Failed++;
                    continue;
                }

                var resolved = new List<(Component2 Comp, object PartEntity, MateEntityResolveResult Meta)>();
                bool entityFailed = false;

                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    MateEntityResolveResult resolve = ResolveEntity(components, ent, mathUtil);
                    item.Entities.Add(resolve);
                    if (resolve.Component == null || resolve.PartEntity == null)
                    {
                        item.Message = $"无法定位实体：{ent.ComponentName} ({ent.RecordMode})";
                        entityFailed = true;
                        break;
                    }

                    resolved.Add((resolve.Component, resolve.PartEntity, resolve));
                }

                if (entityFailed)
                {
                    summary.Items.Add(item);
                    summary.Failed++;
                    continue;
                }

                if (TryCreateMate(swApp, assemblyDoc, asmDoc, mate, resolved, out string? mateErr))
                {
                    item.Success = true;
                    item.Message = "已创建配合";
                    summary.Succeeded++;
                }
                else
                {
                    item.Message = mateErr ?? "AddMate 失败";
                    summary.Failed++;
                }

                summary.Items.Add(item);
            }

            if (summary.Attempted == 0)
            {
                errorMessage = "没有可重建的配合（筛选后为空）";
            }

            return summary;
        }

        public static string FormatSummary(MateRestoreSummary summary)
        {
            var lines = new List<string>
            {
                $"配合重建：尝试 {summary.Attempted}，成功 {summary.Succeeded}，失败 {summary.Failed}"
            };

            foreach (MateRestoreItemResult item in summary.Items)
            {
                string flag = item.Success ? "✓" : "×";
                lines.Add($"{flag} {item.MateName} — {item.Message}");
                foreach (MateEntityResolveResult ent in item.Entities)
                {
                    string comp = ent.Component?.Name2?.Trim() ?? "?";
                    lines.Add($"    · {comp} ← {ent.Method} ({ent.Detail})");
                }
            }

            return string.Join(System.Environment.NewLine, lines);
        }

        private static List<Component2> CollectLoadedComponents(AssemblyDoc asmDoc)
        {
            var result = new List<Component2>();

            object[]? raw = asmDoc.GetComponents(false) as object[];
            if (raw == null)
            {
                return result;
            }

            foreach (object obj in raw)
            {
                if (obj is not Component2 comp)
                {
                    continue;
                }

                if (comp.IsSuppressed())
                {
                    continue;
                }

                TryResolveLightweightComponent(comp);

                try
                {
                    if (comp.GetModelDoc2() == null)
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }

                result.Add(comp);
            }

            return result;
        }

        private static void TryResolveLightweightComponent(Component2? component)
        {
            if (component == null)
            {
                return;
            }

            try
            {
                int sup = component.GetSuppression();
                if (sup == (int)swComponentSuppressionState_e.swComponentLightweight)
                {
                    component.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationRestorer.TryResolveLightweightComponent: {ex.Message}");
            }
        }

        private static MateEntityResolveResult ResolveEntity(
            List<Component2> components,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil)
        {
            Component2? comp = ResolveComponent(components, ent);

            if (comp != null && string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase))
            {
                if (TryResolveTopologyFace(comp, ent, out Face2? face, out string detail))
                {
                    return new MateEntityResolveResult
                    {
                        Component = comp,
                        PartEntity = face,
                        Method = "topology",
                        Detail = detail
                    };
                }
            }

            if (TryResolveByPointCloud(comp, components, ent, mathUtil, out Component2? bestComp, out object? bestEnt, out double score, out string pcDetail))
            {
                return new MateEntityResolveResult
                {
                    Component = bestComp,
                    PartEntity = bestEnt,
                    Method = "pointcloud",
                    Score = score,
                    Detail = pcDetail
                };
            }

            if (comp != null && string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase))
            {
                return new MateEntityResolveResult
                {
                    Component = comp,
                    Method = "failed",
                    Detail = "拓扑未命中且点云未匹配"
                };
            }

            return new MateEntityResolveResult
            {
                Method = "failed",
                Detail = comp == null ? "未匹配到组件（路径/名称/点云均失败）" : "点云未匹配到几何"
            };
        }

        private static Component2? ResolveComponent(List<Component2> components, MateEntityGeometryRecord ent)
        {
            string path = ent.ComponentPath?.Trim() ?? "";
            if (!string.IsNullOrEmpty(path))
            {
                Component2? byPath = components.FirstOrDefault(c =>
                    string.Equals(SafeComponentPath(c), path, StringComparison.OrdinalIgnoreCase));
                if (byPath != null)
                {
                    return byPath;
                }

                string fileName = Path.GetFileName(path);
                if (!string.IsNullOrEmpty(fileName))
                {
                    Component2? byFile = components.FirstOrDefault(c =>
                        string.Equals(Path.GetFileName(SafeComponentPath(c)), fileName, StringComparison.OrdinalIgnoreCase));
                    if (byFile != null)
                    {
                        return byFile;
                    }
                }
            }

            string compName = ent.ComponentName?.Trim() ?? "";
            if (!string.IsNullOrEmpty(compName))
            {
                Component2? byName = components.FirstOrDefault(c =>
                    string.Equals(c.Name2?.Trim(), compName, StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    return byName;
                }
            }

            return null;
        }

        private static string SafeComponentPath(Component2 comp)
        {
            try
            {
                string p = comp.GetPathName()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(p))
                {
                    return p;
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                return (comp.GetModelDoc2() as ModelDoc2)?.GetPathName()?.Trim() ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static bool TryResolveTopologyFace(
            Component2 comp,
            MateEntityGeometryRecord ent,
            out Face2? face,
            out string detail)
        {
            face = null;
            detail = "";
            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc == null)
            {
                detail = "零件未加载";
                return false;
            }

            string targetBody = ent.BodyName?.Trim() ?? "";
            string targetWl = ent.WlLabel?.Trim() ?? "";
            int faceIndexHint = ent.FaceIndex;
            double areaHint = ent.Area;

            try
            {
                List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                FaceNode? bestNode = null;
                double bestAreaDiff = double.MaxValue;

                foreach (BodyGraph graph in graphs)
                {
                    if (!string.IsNullOrEmpty(targetBody)
                        && !string.Equals(graph.BodyName, targetBody, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(graph.FullBodyName, targetBody, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    WLGraphKernel.PerformWLIterations(graph, 1);

                    foreach (FaceNode node in graph.Nodes)
                    {
                        if (faceIndexHint >= 0 && node.Id == faceIndexHint)
                        {
                            if (areaHint <= 0 || Math.Abs(node.Area - areaHint) <= AreaToleranceMm2)
                            {
                                face = node.FaceObject;
                                detail = $"面#{node.Id} WL={node.CurrentLabel}";
                                return true;
                            }
                        }

                        bool wlMatch = !string.IsNullOrEmpty(targetWl)
                            && (string.Equals(node.CurrentLabel, targetWl, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(node.FaceType, targetWl, StringComparison.OrdinalIgnoreCase));
                        if (!wlMatch)
                        {
                            continue;
                        }

                        double areaDiff = areaHint > 0 ? Math.Abs(node.Area - areaHint) : 0;
                        if (areaDiff < bestAreaDiff)
                        {
                            bestAreaDiff = areaDiff;
                            bestNode = node;
                        }
                    }
                }

                if (bestNode != null && (areaHint <= 0 || bestAreaDiff <= AreaToleranceMm2))
                {
                    face = bestNode.FaceObject;
                    detail = $"WL={bestNode.CurrentLabel} 面#{bestNode.Id}";
                    return true;
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }

            detail = $"未找到 WL={targetWl} 面#{faceIndexHint}";
            return false;
        }

        private static bool TryResolveByPointCloud(
            Component2? preferredComp,
            List<Component2> components,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil,
            out Component2? bestComp,
            out object? bestEntity,
            out double bestScore,
            out string detail)
        {
            bestComp = null;
            bestEntity = null;
            bestScore = double.MaxValue;
            detail = "";

            List<double[]> stored = ent.Points ?? new List<double[]>();
            if (stored.Count == 0)
            {
                detail = "无点云数据";
                return false;
            }

            IEnumerable<Component2> searchComps = preferredComp != null
                ? new[] { preferredComp }.Concat(components.Where(c => c != preferredComp))
                : components;

            string entityType = ent.EntityType?.Trim() ?? "";

            foreach (Component2 comp in searchComps)
            {
                foreach ((object entity, List<double[]> cloud) in EnumerateEntityPointClouds(comp, entityType, mathUtil))
                {
                    double score = ScorePointCloud(stored, cloud);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestComp = comp;
                        bestEntity = entity;
                    }
                }
            }

            if (bestEntity == null || bestScore > PointCloudAcceptScoreMm2)
            {
                detail = bestEntity == null
                    ? "未采样到候选几何"
                    : $"最近距离过大 ({Math.Sqrt(bestScore):F1} mm)";
                return false;
            }

            detail = $"均方距 {Math.Sqrt(bestScore):F2} mm → {DescribeEntity(bestEntity)}";
            return true;
        }

        private static IEnumerable<(object Entity, List<double[]> Cloud)> EnumerateEntityPointClouds(
            Component2 comp,
            string entityTypeHint,
            MathUtility? mathUtil)
        {
            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc == null)
            {
                yield break;
            }

            bool wantFace = string.IsNullOrEmpty(entityTypeHint)
                || entityTypeHint.IndexOf("FACE", StringComparison.OrdinalIgnoreCase) >= 0;
            bool wantEdge = string.IsNullOrEmpty(entityTypeHint)
                || entityTypeHint.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) >= 0;
            bool wantVertex = string.IsNullOrEmpty(entityTypeHint)
                || entityTypeHint.IndexOf("VERTEX", StringComparison.OrdinalIgnoreCase) >= 0;

            if (partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                PartDoc part = (PartDoc)partDoc;
                object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
                if (bodies == null)
                {
                    yield break;
                }

                foreach (object bodyObj in bodies)
                {
                    if (bodyObj is not Body2 body)
                    {
                        continue;
                    }

                    if (wantFace)
                    {
                        object[]? faces = body.GetFaces() as object[];
                        if (faces != null)
                        {
                            foreach (object fObj in faces)
                            {
                                if (fObj is Face2 face)
                                {
                                    List<double[]> cloud = SampleFacePointCloud(face, comp, mathUtil);
                                    if (cloud.Count > 0)
                                    {
                                        yield return (face, cloud);
                                    }
                                }
                            }
                        }
                    }

                    if (wantEdge)
                    {
                        object[]? edges = body.GetEdges() as object[];
                        if (edges != null)
                        {
                            foreach (object eObj in edges)
                            {
                                if (eObj is Edge edge)
                                {
                                    List<double[]> cloud = SampleEdgePointCloud(edge, comp, mathUtil);
                                    if (cloud.Count > 0)
                                    {
                                        yield return (edge, cloud);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (wantVertex)
            {
                // 顶点从边端点采样
                if (partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    PartDoc part = (PartDoc)partDoc;
                    object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
                    if (bodies != null)
                    {
                        foreach (object bodyObj in bodies)
                        {
                            if (bodyObj is not Body2 body)
                            {
                                continue;
                            }

                            object[]? verts = body.GetVertices() as object[];
                            if (verts == null)
                            {
                                continue;
                            }

                            foreach (object vObj in verts)
                            {
                                if (vObj is Vertex vertex)
                                {
                                    double[]? pt = SafeVertexPoint(vertex, comp, mathUtil);
                                    if (pt != null)
                                    {
                                        yield return (vertex, new List<double[]> { pt });
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private static double ScorePointCloud(List<double[]> stored, List<double[]> candidate)
        {
            if (stored.Count == 0 || candidate.Count == 0)
            {
                return double.MaxValue;
            }

            double sum = 0;
            foreach (double[] p in stored)
            {
                if (p == null || p.Length < 3)
                {
                    continue;
                }

                double minD = double.MaxValue;
                foreach (double[] q in candidate)
                {
                    if (q == null || q.Length < 3)
                    {
                        continue;
                    }

                    double dx = p[0] - q[0];
                    double dy = p[1] - q[1];
                    double dz = p[2] - q[2];
                    minD = Math.Min(minD, dx * dx + dy * dy + dz * dz);
                }

                if (minD < double.MaxValue)
                {
                    sum += minD;
                }
            }

            return sum / stored.Count;
        }

        private static bool TryCreateMate(
            SldWorks swApp,
            ModelDoc2 asmModel,
            AssemblyDoc asmDoc,
            RegisteredMateRecord mate,
            List<(Component2 Comp, object PartEntity, MateEntityResolveResult Meta)> entities,
            out string? error)
        {
            error = null;
            SelectionMgr? selMgr = asmModel.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                error = "无法获取 SelectionMgr";
                return false;
            }

            asmModel.ClearSelection2(true);

            int mark = 1;
            foreach ((Component2 comp, object partEntity, _) in entities)
            {
                object? asmEntity = null;
                try
                {
                    asmEntity = comp.GetCorresponding((Entity)partEntity);
                }
                catch (Exception ex)
                {
                    error = $"GetCorresponding 失败：{ex.Message}";
                    return false;
                }

                if (asmEntity == null)
                {
                    error = "GetCorresponding 返回空";
                    return false;
                }

                SelectData? selData = null;
                try
                {
                    selData = selMgr.CreateSelectData();
                    selData.Mark = mark;
                }
                catch
                {
                    selData = null;
                }

                bool selected;
                try
                {
                    selected = ((Entity)asmEntity).Select4(mark > 1, selData);
                }
                catch (Exception ex)
                {
                    error = $"Select4 失败：{ex.Message}";
                    return false;
                }

                if (!selected)
                {
                    error = "Select4 未选中实体";
                    return false;
                }

                mark++;
            }

            if (!TryParseMateType(mate.MateType, out int mateType))
            {
                mateType = (int)swMateType_e.swMateCOINCIDENT;
            }

            if (!TryParseMateAlign(mate.Alignment, out int align))
            {
                align = (int)swMateAlign_e.swMateAlignALIGNED;
            }

            double distM = 0;
            double angleRad = 0;
            if (mateType == (int)swMateType_e.swMateDISTANCE && mate.MateValue.HasValue)
            {
                distM = mate.MateValue.Value / 1000.0;
            }
            else if (mateType == (int)swMateType_e.swMateANGLE && mate.MateValue.HasValue)
            {
                angleRad = mate.MateValue.Value * Math.PI / 180.0;
            }

            Feature? mateFeat = null;
            int mateErr = 0;
            try
            {
                mateFeat = asmDoc.AddMate5(
                    mateType,
                    align,
                    false,
                    distM,
                    0,
                    0,
                    0,
                    0,
                    angleRad,
                    0,
                    0,
                    false,
                    false,
                    0,
                    out mateErr) as Feature;
            }
            catch (Exception ex)
            {
                error = $"AddMate5 异常：{ex.Message}";
                asmModel.ClearSelection2(true);
                return false;
            }

            asmModel.ClearSelection2(true);

            if (mateFeat == null || mateErr != 0)
            {
                error = $"AddMate5 失败 ErrorStatus={mateErr}";
                return false;
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(mate.MateName))
                {
                    mateFeat.Name = mate.MateName.Trim();
                }
            }
            catch
            {
                // 名称冲突时保留 SW 自动命名
            }

            try
            {
                asmModel.EditRebuild3();
            }
            catch
            {
                // ignore
            }

            return true;
        }

        private static bool TryParseMateType(string raw, out int mateType)
        {
            mateType = (int)swMateType_e.swMateCOINCIDENT;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string key = raw.Trim();
            if (key.StartsWith("swMate", StringComparison.OrdinalIgnoreCase))
            {
                key = key.Substring(2);
            }

            try
            {
                if (Enum.TryParse("swMate" + key, true, out swMateType_e parsed)
                    || Enum.TryParse(key, true, out parsed))
                {
                    mateType = (int)parsed;
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static bool TryParseMateAlign(string raw, out int align)
        {
            align = (int)swMateAlign_e.swMateAlignALIGNED;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            try
            {
                if (Enum.TryParse(raw.Trim(), true, out swMateAlign_e parsed))
                {
                    align = (int)parsed;
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static string DescribeEntity(object entity)
        {
            if (entity is Face2)
            {
                return "面";
            }

            if (entity is Edge)
            {
                return "边";
            }

            if (entity is Vertex)
            {
                return "顶点";
            }

            return entity.GetType().Name;
        }

        private static ModelDoc2? SafeGetModelDoc(Component2 comp)
        {
            try
            {
                if (comp.IsLoaded())
                {
                    return comp.GetModelDoc2() as ModelDoc2;
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static List<double[]> SampleFacePointCloud(Face2 face, Component2? comp, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            try
            {
                double[] uv = (double[])face.GetUVBounds();
                if (uv == null || uv.Length < 4)
                {
                    return points;
                }

                Surface surf = (Surface)face.GetSurface();
                if (surf == null)
                {
                    return points;
                }

                int grid = Math.Max(2, PointCloudGridSize);
                for (int iu = 0; iu < grid; iu++)
                {
                    double u = grid == 1 ? uv[0] : uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        double v = grid == 1 ? uv[2] : uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                        double[] eval = (double[])surf.Evaluate(u, v, 0, 0);
                        if (eval == null || eval.Length < 3)
                        {
                            continue;
                        }

                        double[]? asmPt = TransformPartPointToAssembly(eval[0], eval[1], eval[2], comp, mathUtil);
                        if (asmPt != null)
                        {
                            points.Add(asmPt);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationRestorer.SampleFacePointCloud: {ex.Message}");
            }

            return points;
        }

        private static List<double[]> SampleEdgePointCloud(Edge edge, Component2? comp, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            try
            {
                Curve? curve = edge.GetCurve() as Curve;
                if (curve == null)
                {
                    return points;
                }

                double start = 0;
                double end = 1;
                try
                {
                    double[] bounds = (double[])edge.GetCurveParams2();
                    if (bounds != null && bounds.Length >= 2)
                    {
                        start = bounds[0];
                        end = bounds[1];
                    }
                }
                catch
                {
                    // use 0..1
                }

                const int samples = 8;
                for (int i = 0; i < samples; i++)
                {
                    double t = samples == 1 ? start : start + (end - start) * i / (samples - 1);
                    object? ev = curve.Evaluate(t);
                    double[]? eval = ev as double[];
                    if (eval == null || eval.Length < 3)
                    {
                        continue;
                    }

                    double[]? asmPt = TransformPartPointToAssembly(eval[0], eval[1], eval[2], comp, mathUtil);
                    if (asmPt != null)
                    {
                        points.Add(asmPt);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationRestorer.SampleEdgePointCloud: {ex.Message}");
            }

            return points;
        }

        private static double[]? SafeVertexPoint(Vertex vertex, Component2? comp, MathUtility? mathUtil)
        {
            try
            {
                double[] pt = (double[])vertex.GetPoint();
                if (pt == null || pt.Length < 3)
                {
                    return null;
                }

                return TransformPartPointToAssembly(pt[0], pt[1], pt[2], comp, mathUtil);
            }
            catch
            {
                return null;
            }
        }

        private static double[]? TransformPartPointToAssembly(
            double x,
            double y,
            double z,
            Component2? comp,
            MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
            }

            try
            {
                MathPoint? mp = mathUtil.CreatePoint(new[] { x, y, z }) as MathPoint;
                if (mp == null)
                {
                    return null;
                }

                if (comp != null)
                {
                    MathTransform? xform = comp.Transform2 as MathTransform;
                    if (xform != null)
                    {
                        mp = mp.MultiplyTransform(xform) as MathPoint;
                    }
                }

                double[] data = (double[])mp.ArrayData;
                if (data == null || data.Length < 3)
                {
                    return null;
                }

                return new[] { Math.Round(data[0] * 1000, 3), Math.Round(data[1] * 1000, 3), Math.Round(data[2] * 1000, 3) };
            }
            catch
            {
                return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
            }
        }
    }
}
