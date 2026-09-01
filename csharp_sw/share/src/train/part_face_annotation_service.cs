using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class PartFaceCloudRow
    {
        public string PartName { get; set; } = "";
        public string PartPath { get; set; } = "";
        public string BodyName { get; set; } = "";
        public string BodyFullName { get; set; } = "";
        public int FaceIndex { get; set; }
        public string FaceType { get; set; } = "";
        public double AreaMm2 { get; set; }
        public List<double[]> Points { get; set; } = new List<double[]>();
        /// <summary>面边界环（外环 + 孔），零件坐标 mm。</summary>
        public List<PartFaceLoopRow> Loops { get; set; } = new List<PartFaceLoopRow>();
        /// <summary>三角网格顶点（零件坐标 mm），配合 MeshIndices。</summary>
        public List<double[]> MeshVertices { get; set; } = new List<double[]>();
        /// <summary>三角形下标，每 3 个一组。</summary>
        public List<int> MeshIndices { get; set; } = new List<int>();
        public string FaceLabel { get; set; } = "";
        public string PredictedFaceLabel { get; set; } = "";
        public double PredictedSimilarity { get; set; }
        public string PredictedFromPartName { get; set; } = "";
        public int DbFaceId { get; set; }
    }

    public sealed class PartFaceLoopRow
    {
        public bool IsOuter { get; set; } = true;
        public List<double[]> Points { get; set; } = new List<double[]>();
    }

    public sealed class PartFaceSampleResult
    {
        public string PartName { get; set; } = "";
        public string PartPath { get; set; } = "";
        public List<PartFaceCloudRow> Faces { get; set; } = new List<PartFaceCloudRow>();
        public List<string> LabelVocabulary { get; set; } = new List<string>();
        public List<TopologyFaceNameCategoryRow> CategoryRows { get; set; } = new List<TopologyFaceNameCategoryRow>();
        public List<TopologyFaceLabeledPartSummary> LabeledParts { get; set; } = new List<TopologyFaceLabeledPartSummary>();
        public int LabeledCount { get; set; }
        public int PredictedCount { get; set; }
    }

    public sealed class PartFaceLabelCatalog
    {
        public List<string> Categories { get; set; } = new List<string>();
        public List<TopologyFaceNameCategoryRow> CategoryRows { get; set; } = new List<TopologyFaceNameCategoryRow>();
        public List<TopologyFaceLabeledPartSummary> LabeledParts { get; set; } = new List<TopologyFaceLabeledPartSummary>();
    }

    /// <summary>
    /// 当前零件（或装配体选中零件）按面采样点云，并把面名称写到 topology_labels.db。
    /// 面指纹用 body 图 WL 后该节点及其邻居的标签频率，供下次同类拓扑召回。
    /// </summary>
    public static class PartFaceAnnotationService
    {
        public const int WlIterations = 1;
        private const int FaceGridSize = 5;
        private const int MaxPointsPerFace = 36;
        // 标注页用 three.js 把网格渲染成实体，按 stride 抽稀会让圆柱面千疮百孔；
        // 上限只用来防病态大零件撑爆 JSON 响应，正常面取全量细分。
        private const int MaxTrianglesPerFace = 24000;
        private const int MaxTrianglesPerPart = 300000;
        private const int MaxLoopPointsPerFace = 480;
        private const double PredictMinSimilarity = 0.72;

        public static readonly string[] DefaultFaceNameCategories = TopologyPartTaxonomy.DefaultFaceNameCategories;

        public static bool TrySampleCurrentPart(
            SldWorks swApp,
            string? documentPath,
            out PartFaceSampleResult result,
            out string? errorMessage)
        {
            result = new PartFaceSampleResult();
            errorMessage = null;

            if (!TryResolvePartDocument(swApp, documentPath, out ModelDoc2? partDoc, out string partPath, out errorMessage)
                || partDoc == null)
            {
                return false;
            }

            return TrySamplePartDocument(partDoc, partPath, persistPartTopology: true, out result, out errorMessage);
        }

        public static bool TryLabelFace(
            SldWorks swApp,
            string? documentPath,
            string? bodyName,
            int faceIndex,
            string faceLabel,
            out PartFaceCloudRow? labeled,
            out string? errorMessage)
        {
            labeled = null;
            errorMessage = null;
            string value = faceLabel?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(value))
            {
                errorMessage = "faceLabel 不能为空";
                return false;
            }

            if (faceIndex < 0)
            {
                errorMessage = "faceIndex 无效";
                return false;
            }

            if (!TryResolvePartDocument(swApp, documentPath, out ModelDoc2? partDoc, out string partPath, out errorMessage)
                || partDoc == null)
            {
                return false;
            }

            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            List<string> allowed = db.ListFaceNameCategories();
            if (!allowed.Any(n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase)))
            {
                errorMessage = $"「{value}」不在面名称类别中，请先增加该类别";
                return false;
            }

            List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
            if (graphs.Count == 0)
            {
                errorMessage = "未能构建零件拓扑图";
                return false;
            }

            string partName = Path.GetFileNameWithoutExtension(partPath);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = Path.GetFileNameWithoutExtension(partDoc.GetTitle() ?? "") ?? "";
            }

            List<int> bodyIds = db.UpsertPartWithBodies(partName, partPath, graphs);
            if (bodyIds.Count != graphs.Count)
            {
                errorMessage = "拓扑库写入零件实体失败";
                return false;
            }

            int targetGraph = FindGraphIndex(graphs, bodyName, faceIndex);
            if (targetGraph < 0)
            {
                errorMessage = string.IsNullOrWhiteSpace(bodyName)
                    ? $"未找到 faceIndex={faceIndex} 的面"
                    : $"未找到实体「{bodyName}」上 faceIndex={faceIndex} 的面";
                return false;
            }

            BodyGraph graph = graphs[targetGraph];
            FaceNode node = graph.Nodes[faceIndex];
            int bodyId = bodyIds[targetGraph];
            int dbFaceId = db.GetOrCreateFace(bodyId, node.Id);
            List<Dictionary<string, int>> wlFreqs = BuildFaceWlFrequencies(graph, node);
            for (int iter = 0; iter < wlFreqs.Count; iter++)
            {
                db.SaveFaceWLResult(dbFaceId, iter, wlFreqs[iter]);
            }

            db.AddFaceLabel(
                dbFaceId,
                TopologyPartTaxonomy.FaceNameLabelKey,
                value,
                1.0,
                "零件面标注页");

            var points = new List<double[]>();
            SampleFacePointsMm(node.FaceObject, points, MaxPointsPerFace);
            labeled = new PartFaceCloudRow
            {
                PartName = partName,
                PartPath = partPath,
                BodyName = graph.BodyName ?? "",
                BodyFullName = graph.FullBodyName ?? "",
                FaceIndex = node.Id,
                FaceType = node.FaceType ?? "",
                AreaMm2 = node.Area,
                Points = points,
                FaceLabel = value,
                DbFaceId = dbFaceId
            };
            return true;
        }

        public static bool TryClearFaceLabel(
            SldWorks swApp,
            string? documentPath,
            string? bodyName,
            int faceIndex,
            out string? errorMessage)
        {
            errorMessage = null;
            if (!TryResolvePartDocument(swApp, documentPath, out ModelDoc2? partDoc, out string partPath, out errorMessage)
                || partDoc == null)
            {
                return false;
            }

            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            string partName = Path.GetFileNameWithoutExtension(partPath);
            List<TopologyFaceLabelRow> rows = db.ListFaceLabelsForPart(partName, partPath);
            TopologyFaceLabelRow? hit = rows.FirstOrDefault(r =>
                r.FaceIndex == faceIndex
                && (string.IsNullOrWhiteSpace(bodyName)
                    || BodyNameMatches(r.BodyName, bodyName))
                && string.Equals(r.LabelCategory, TopologyPartTaxonomy.FaceNameLabelKey, StringComparison.OrdinalIgnoreCase));

            if (hit == null)
            {
                errorMessage = "该面没有已保存的名称标注";
                return false;
            }

            db.DeleteFaceLabel(hit.FaceId, TopologyPartTaxonomy.FaceNameLabelKey);
            return true;
        }

        private static bool TrySamplePartDocument(
            ModelDoc2 partDoc,
            string partPath,
            bool persistPartTopology,
            out PartFaceSampleResult result,
            out string? errorMessage)
        {
            result = new PartFaceSampleResult();
            errorMessage = null;

            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
            if (graphs.Count == 0)
            {
                errorMessage = "未能构建零件拓扑图（无实体）";
                return false;
            }

            string partName = Path.GetFileNameWithoutExtension(partPath);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = Path.GetFileNameWithoutExtension(partDoc.GetTitle() ?? "") ?? "";
            }

            if (persistPartTopology)
            {
                db.UpsertPartWithBodies(partName, partPath, graphs);
            }
            else
            {
                foreach (BodyGraph graph in graphs)
                {
                    WLGraphKernel.PerformWLIterations(graph, WlIterations);
                }
            }

            List<TopologyFaceLabelRow> existing = db.ListFaceLabelsForPart(partName, partPath)
                .Where(r => string.Equals(r.LabelCategory, TopologyPartTaxonomy.FaceNameLabelKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            HashSet<string> allowedLabels = new HashSet<string>(
                db.ListFaceNameCategories(),
                StringComparer.OrdinalIgnoreCase);

            var faces = new List<PartFaceCloudRow>();
            int labeledCount = 0;
            int predictedCount = 0;
            int partTriangleBudget = MaxTrianglesPerPart;

            foreach (BodyGraph graph in graphs)
            {
                foreach (FaceNode node in graph.Nodes)
                {
                    SampleFaceGeometry(
                        node.FaceObject,
                        out List<double[]> points,
                        out List<PartFaceLoopRow> loops,
                        out List<double[]> meshVertices,
                        out List<int> meshIndices,
                        ref partTriangleBudget);
                    if (points.Count == 0 && loops.Count == 0 && meshVertices.Count == 0)
                    {
                        continue;
                    }

                    TopologyFaceLabelRow? stored = existing.FirstOrDefault(r =>
                        r.FaceIndex == node.Id && BodyNameMatches(r.BodyName, graph.BodyName, graph.FullBodyName));

                    var row = new PartFaceCloudRow
                    {
                        PartName = partName,
                        PartPath = partPath,
                        BodyName = graph.BodyName ?? "",
                        BodyFullName = graph.FullBodyName ?? "",
                        FaceIndex = node.Id,
                        FaceType = node.FaceType ?? "",
                        AreaMm2 = node.Area,
                        Points = points,
                        Loops = loops,
                        MeshVertices = meshVertices,
                        MeshIndices = meshIndices,
                        FaceLabel = stored?.LabelValue?.Trim() ?? "",
                        DbFaceId = stored?.FaceId ?? 0
                    };

                    if (!string.IsNullOrWhiteSpace(row.FaceLabel))
                    {
                        labeledCount++;
                    }
                    else
                    {
                        List<Dictionary<string, int>> wlFreqs = BuildFaceWlFrequencies(graph, node);
                        var matches = db.FindFacesByWLTags(wlFreqs, topK: 3, minSimilarity: PredictMinSimilarity);
                        var best = matches
                            .Where(m => string.Equals(m.LabelCategory, TopologyPartTaxonomy.FaceNameLabelKey, StringComparison.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(m.LabelValue)
                                && allowedLabels.Contains(m.LabelValue.Trim()))
                            .OrderByDescending(m => m.Similarity)
                            .FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(best.LabelValue))
                        {
                            row.PredictedFaceLabel = best.LabelValue.Trim();
                            row.PredictedSimilarity = Math.Round(best.Similarity, 3);
                            row.PredictedFromPartName = best.PartName ?? "";
                            predictedCount++;
                        }
                    }

                    faces.Add(row);
                }
            }

            if (faces.Count == 0)
            {
                errorMessage = "未能采样到任何面点云";
                return false;
            }

            result.PartName = partName;
            result.PartPath = partPath;
            result.Faces = faces;
            result.LabeledCount = labeledCount;
            result.PredictedCount = predictedCount;
            result.LabelVocabulary = db.ListFaceNameCategories();
            result.CategoryRows = db.ListFaceNameCategoryRows();
            result.LabeledParts = db.ListPartsWithFaceNameLabels();
            return true;
        }

        public static bool TryGetLabelCatalog(out PartFaceLabelCatalog catalog, out string? errorMessage)
        {
            catalog = new PartFaceLabelCatalog();
            errorMessage = null;
            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            FillCatalog(catalog, db);
            return true;
        }

        public static bool TrySetFaceNameCategoryTolerance(
            string name,
            double? upperMm,
            double? lowerMm,
            out PartFaceLabelCatalog catalog,
            out string? errorMessage)
        {
            catalog = new PartFaceLabelCatalog();
            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            if (!db.TrySetFaceNameCategoryTolerance(name, upperMm, lowerMm, out errorMessage))
            {
                FillCatalog(catalog, db);
                return false;
            }

            FillCatalog(catalog, db);
            return true;
        }

        public static bool TryAddFaceNameCategory(string name, out PartFaceLabelCatalog catalog, out string? errorMessage)
        {
            catalog = new PartFaceLabelCatalog();
            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            if (!db.TryAddFaceNameCategory(name, out errorMessage))
            {
                FillCatalog(catalog, db);
                return false;
            }

            FillCatalog(catalog, db);
            return true;
        }

        public static bool TryDeleteFaceNameCategory(
            string name,
            out PartFaceLabelCatalog catalog,
            out int deletedLabelCount,
            out string? errorMessage)
        {
            catalog = new PartFaceLabelCatalog();
            deletedLabelCount = 0;
            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                errorMessage = "拓扑库未初始化";
                return false;
            }

            if (!db.TryDeleteFaceNameCategory(name, out deletedLabelCount, out errorMessage))
            {
                FillCatalog(catalog, db);
                return false;
            }

            FillCatalog(catalog, db);
            return true;
        }

        private static void FillCatalog(PartFaceLabelCatalog catalog, TopologyDatabase db)
        {
            catalog.CategoryRows = db.ListFaceNameCategoryRows();
            catalog.Categories = catalog.CategoryRows.Select(r => r.Name).ToList();
            catalog.LabeledParts = db.ListPartsWithFaceNameLabels();
        }

        public static List<Dictionary<string, int>> BuildFaceWlFrequencies(BodyGraph graph, FaceNode node)
        {
            var initial = new Dictionary<string, int>(StringComparer.Ordinal);
            AddCount(initial, "t:" + (node.FaceType ?? ""));
            foreach (int nid in node.NeighborIds)
            {
                if (nid >= 0 && nid < graph.Nodes.Count)
                {
                    AddCount(initial, "nt:" + (graph.Nodes[nid].FaceType ?? ""));
                }
            }

            var last = new Dictionary<string, int>(StringComparer.Ordinal);
            AddCount(last, "s:" + (node.CurrentLabel ?? node.FaceType ?? ""));
            foreach (int nid in node.NeighborIds)
            {
                if (nid >= 0 && nid < graph.Nodes.Count)
                {
                    AddCount(last, "n:" + (graph.Nodes[nid].CurrentLabel ?? graph.Nodes[nid].FaceType ?? ""));
                }
            }

            return new List<Dictionary<string, int>> { initial, last };
        }

        private static void AddCount(Dictionary<string, int> freq, string key)
        {
            if (string.IsNullOrWhiteSpace(key) || key.EndsWith(":"))
            {
                return;
            }

            if (!freq.ContainsKey(key))
            {
                freq[key] = 0;
            }

            freq[key]++;
        }

        private static int FindGraphIndex(List<BodyGraph> graphs, string? bodyName, int faceIndex)
        {
            for (int i = 0; i < graphs.Count; i++)
            {
                BodyGraph graph = graphs[i];
                if (faceIndex < 0 || faceIndex >= graph.Nodes.Count)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(bodyName)
                    || BodyNameMatches(graph.BodyName, bodyName)
                    || BodyNameMatches(graph.FullBodyName, bodyName))
                {
                    return i;
                }
            }

            if (string.IsNullOrWhiteSpace(bodyName))
            {
                return -1;
            }

            for (int i = 0; i < graphs.Count; i++)
            {
                if (faceIndex >= 0 && faceIndex < graphs[i].Nodes.Count)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool BodyNameMatches(string? stored, params string?[] candidates)
        {
            string a = stored?.Trim() ?? "";
            if (string.IsNullOrEmpty(a))
            {
                return false;
            }

            foreach (string? candidate in candidates)
            {
                string b = candidate?.Trim() ?? "";
                if (string.IsNullOrEmpty(b))
                {
                    continue;
                }

                if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (a.EndsWith("+" + b, StringComparison.OrdinalIgnoreCase)
                    || b.EndsWith("+" + a, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryResolvePartDocument(
            SldWorks? swApp,
            string? documentPath,
            out ModelDoc2? partDoc,
            out string partPath,
            out string? errorMessage)
        {
            partDoc = null;
            partPath = "";
            errorMessage = null;

            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            string requested = documentPath?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(requested))
            {
                partDoc = FindOpenPartDoc(swApp, requested);
                if (partDoc == null && File.Exists(requested))
                {
                    int errors = 0;
                    int warnings = 0;
                    partDoc = swApp.OpenDoc6(
                        requested,
                        (int)swDocumentTypes_e.swDocPART,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "",
                        ref errors,
                        ref warnings) as ModelDoc2;
                }

                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    errorMessage = $"无法打开零件：{requested}";
                    return false;
                }

                partPath = partDoc.GetPathName()?.Trim() ?? requested;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    errorMessage = "零件尚未保存，请先保存后再标注面";
                    return false;
                }

                return true;
            }

            ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
            if (active == null)
            {
                errorMessage = "当前没有活动文档。请打开零件，或在装配体中选中零件";
                return false;
            }

            if (active.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                partPath = active.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    errorMessage = "零件尚未保存，请先保存后再标注面";
                    return false;
                }

                partDoc = active;
                return true;
            }

            if (active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                if (TryResolveSelectedComponentPart(swApp, active, out partDoc, out partPath, out errorMessage))
                {
                    return true;
                }

                errorMessage = errorMessage
                    ?? "装配体中请选中目标零件（面/实体/组件），或传 documentPath 指定零件";
                return false;
            }

            errorMessage = "请打开零件文档，或在装配体中选中零件";
            return false;
        }

        private static bool TryResolveSelectedComponentPart(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            out ModelDoc2? partDoc,
            out string partPath,
            out string? errorMessage)
        {
            partDoc = null;
            partPath = "";
            errorMessage = null;
            var selMgr = assemblyDoc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                errorMessage = "无法读取装配体选择集";
                return false;
            }

            int n = selMgr.GetSelectedObjectCount2(-1);
            if (n <= 0)
            {
                errorMessage = "请在装配体中选中目标零件上的对象（面/实体/组件）";
                return false;
            }

            for (int i = 1; i <= n; i++)
            {
                object selObj = selMgr.GetSelectedObject6(i, -1);
                var comp = selMgr.GetSelectedObjectsComponent3(i, -1) as Component2;
                if (comp == null && selObj is Component2 direct)
                {
                    comp = direct;
                }

                if (comp == null)
                {
                    continue;
                }

                ModelDoc2? fromComp = comp.GetModelDoc2() as ModelDoc2;
                if (fromComp == null)
                {
                    string compPath = comp.GetPathName()?.Trim() ?? "";
                    if (!string.IsNullOrWhiteSpace(compPath) && File.Exists(compPath))
                    {
                        fromComp = FindOpenPartDoc(swApp, compPath);
                    }
                }

                if (fromComp == null || fromComp.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    continue;
                }

                partPath = fromComp.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    continue;
                }

                partDoc = fromComp;
                return true;
            }

            errorMessage = "选中对象未能解析到已保存的零件文档";
            return false;
        }

        private static ModelDoc2? FindOpenPartDoc(SldWorks swApp, string partPath)
        {
            try
            {
                ModelDoc2? doc = swApp.GetOpenDocumentByName(partPath) as ModelDoc2;
                if (doc != null && doc.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    return doc;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"FindOpenPartDoc: {ex.Message}");
            }

            return null;
        }

        private static void SampleFaceGeometry(
            Face2? face,
            out List<double[]> pointsMm,
            out List<PartFaceLoopRow> loops,
            out List<double[]> meshVertices,
            out List<int> meshIndices,
            ref int partTriangleBudget)
        {
            pointsMm = new List<double[]>();
            loops = new List<PartFaceLoopRow>();
            meshVertices = new List<double[]>();
            meshIndices = new List<int>();
            if (face == null)
            {
                return;
            }

            loops = SampleFaceLoops(face);
            SampleFaceTessellation(face, meshVertices, meshIndices, ref partTriangleBudget);
            if (meshVertices.Count == 0)
            {
                SampleFacePointsMm(face, pointsMm, MaxPointsPerFace);
            }
            else
            {
                int step = Math.Max(1, meshVertices.Count / MaxPointsPerFace);
                for (int i = 0; i < meshVertices.Count && pointsMm.Count < MaxPointsPerFace; i += step)
                {
                    pointsMm.Add(meshVertices[i]);
                }
            }

            if (pointsMm.Count == 0)
            {
                foreach (PartFaceLoopRow loop in loops)
                {
                    foreach (double[] p in loop.Points)
                    {
                        pointsMm.Add(p);
                        if (pointsMm.Count >= MaxPointsPerFace)
                        {
                            return;
                        }
                    }
                }
            }
        }

        private static List<PartFaceLoopRow> SampleFaceLoops(Face2 face)
        {
            var result = new List<PartFaceLoopRow>();
            int budget = MaxLoopPointsPerFace;
            try
            {
                object[]? loops = face.GetLoops() as object[];
                if (loops != null && loops.Length > 0)
                {
                    foreach (object loopObj in loops)
                    {
                        if (budget <= 8)
                        {
                            break;
                        }

                        if (loopObj is not Loop2 loop)
                        {
                            continue;
                        }

                        bool isOuter = true;
                        try
                        {
                            isOuter = loop.IsOuter();
                        }
                        catch
                        {
                            // ignore
                        }

                        List<double[]> poly = SampleLoopPolyline(loop, ref budget);
                        if (poly.Count >= 2)
                        {
                            result.Add(new PartFaceLoopRow { IsOuter = isOuter, Points = poly });
                        }
                    }
                }

                if (result.Count > 0)
                {
                    return result;
                }

                object[]? edges = face.GetEdges() as object[];
                if (edges == null)
                {
                    return result;
                }

                var fallback = new List<double[]>();
                foreach (object edgeObj in edges)
                {
                    if (budget <= 2)
                    {
                        break;
                    }

                    if (edgeObj is not Edge edge)
                    {
                        continue;
                    }

                    List<double[]> pts = SampleEdgePolyline(edge, ref budget);
                    if (pts.Count == 0)
                    {
                        continue;
                    }

                    if (fallback.Count > 0 && NearlySame(fallback[fallback.Count - 1], pts[0]))
                    {
                        fallback.AddRange(pts.Skip(1));
                    }
                    else
                    {
                        fallback.AddRange(pts);
                    }
                }

                if (fallback.Count >= 2)
                {
                    result.Add(new PartFaceLoopRow { IsOuter = true, Points = fallback });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleFaceLoops: {ex.Message}");
            }

            return result;
        }

        private static List<double[]> SampleLoopPolyline(Loop2 loop, ref int budget)
        {
            var poly = new List<double[]>();
            try
            {
                CoEdge? first = loop.GetFirstCoEdge() as CoEdge;
                int edgeCount = 0;
                try
                {
                    edgeCount = loop.GetEdgeCount();
                }
                catch
                {
                    edgeCount = 0;
                }

                if (first != null && edgeCount > 0)
                {
                    CoEdge? cur = first;
                    for (int i = 0; i < edgeCount && cur != null && budget > 2; i++)
                    {
                        Edge? edge = cur.GetEdge() as Edge;
                        if (edge != null)
                        {
                            List<double[]> pts = SampleEdgePolyline(edge, ref budget);
                            bool sameSense = true;
                            try
                            {
                                sameSense = cur.GetSense();
                            }
                            catch
                            {
                                // keep edge direction
                            }

                            if (!sameSense)
                            {
                                pts.Reverse();
                            }

                            AppendPolyline(poly, pts);
                        }

                        cur = cur.GetNext() as CoEdge;
                    }

                    if (poly.Count >= 2)
                    {
                        return poly;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleLoopPolyline coedge: {ex.Message}");
            }

            object[]? edges = loop.GetEdges() as object[];
            if (edges == null)
            {
                return poly;
            }

            foreach (object edgeObj in edges)
            {
                if (budget <= 2)
                {
                    break;
                }

                if (edgeObj is not Edge edge)
                {
                    continue;
                }

                AppendPolyline(poly, SampleEdgePolyline(edge, ref budget));
            }

            return poly;
        }

        private static void AppendPolyline(List<double[]> poly, List<double[]> pts)
        {
            if (pts.Count == 0)
            {
                return;
            }

            if (poly.Count == 0)
            {
                poly.AddRange(pts);
                return;
            }

            if (NearlySame(poly[poly.Count - 1], pts[0]))
            {
                poly.AddRange(pts.Skip(1));
                return;
            }

            if (NearlySame(poly[poly.Count - 1], pts[pts.Count - 1]))
            {
                pts.Reverse();
                poly.AddRange(pts.Skip(1));
                return;
            }

            poly.AddRange(pts);
        }

        private static List<double[]> SampleEdgePolyline(Edge edge, ref int budget)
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
                    if (bounds != null && bounds.Length >= 8)
                    {
                        start = bounds[6];
                        end = bounds[7];
                    }
                    else if (bounds != null && bounds.Length >= 2)
                    {
                        start = bounds[0];
                        end = bounds[1];
                    }
                }
                catch
                {
                    try
                    {
                        bool closed = false;
                        bool periodic = false;
                        curve.GetEndParams(out start, out end, out closed, out periodic);
                    }
                    catch
                    {
                        // 0..1
                    }
                }

                int samples = 8;
                try
                {
                    if (curve.IsCircle())
                    {
                        samples = 24;
                    }
                    else if (curve.IsLine())
                    {
                        samples = 2;
                    }
                    else if (curve.IsEllipse())
                    {
                        samples = 20;
                    }
                }
                catch
                {
                    samples = 10;
                }

                samples = Math.Min(samples, Math.Max(2, budget));
                for (int i = 0; i < samples; i++)
                {
                    double t = samples == 1 ? start : start + (end - start) * i / (samples - 1);
                    double[]? eval = curve.Evaluate(t) as double[];
                    if (eval == null || eval.Length < 3)
                    {
                        continue;
                    }

                    points.Add(ToMm(eval[0], eval[1], eval[2]));
                    budget--;
                    if (budget <= 0)
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleEdgePolyline: {ex.Message}");
            }

            return points;
        }

        private static void SampleFaceTessellation(
            Face2 face,
            List<double[]> vertices,
            List<int> indices,
            ref int partTriangleBudget)
        {
            try
            {
                object? raw;
                try
                {
                    raw = face.GetTessTriangles(true);
                }
                catch
                {
                    raw = face.GetTessTriangles(false);
                }

                List<double> coords = FlattenNumbers(raw);
                if (coords.Count < 9)
                {
                    return;
                }

                int triCount = coords.Count / 9;
                if (triCount > partTriangleBudget)
                {
                    // 剩余零件预算装不下整面：整面跳过网格（采样点兜底），不发半抽稀的破面。
                    return;
                }

                int stride = triCount > MaxTrianglesPerFace
                    ? (int)Math.Ceiling(triCount / (double)MaxTrianglesPerFace)
                    : 1;

                var map = new Dictionary<string, int>();
                int takenTriangles = 0;
                for (int t = 0; t < triCount; t += stride)
                {
                    int baseIdx = t * 9;
                    var triVerts = new int[3];
                    for (int k = 0; k < 3; k++)
                    {
                        double x = coords[baseIdx + k * 3] * 1000.0;
                        double y = coords[baseIdx + k * 3 + 1] * 1000.0;
                        double z = coords[baseIdx + k * 3 + 2] * 1000.0;
                        string key = $"{Math.Round(x, 1)}|{Math.Round(y, 1)}|{Math.Round(z, 1)}";
                        if (!map.TryGetValue(key, out int vi))
                        {
                            vi = vertices.Count;
                            map[key] = vi;
                            vertices.Add(new[]
                            {
                                Math.Round(x, 2),
                                Math.Round(y, 2),
                                Math.Round(z, 2)
                            });
                        }

                        triVerts[k] = vi;
                    }

                    if (triVerts[0] == triVerts[1] || triVerts[1] == triVerts[2] || triVerts[0] == triVerts[2])
                    {
                        continue;
                    }

                    indices.Add(triVerts[0]);
                    indices.Add(triVerts[1]);
                    indices.Add(triVerts[2]);
                    takenTriangles++;
                }

                partTriangleBudget -= takenTriangles;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleFaceTessellation: {ex.Message}");
            }
        }

        private static List<double> FlattenNumbers(object? raw)
        {
            var list = new List<double>();
            switch (raw)
            {
                case float[] f:
                    foreach (float v in f)
                    {
                        list.Add(v);
                    }

                    break;
                case double[] d:
                    list.AddRange(d);
                    break;
                case object[] o:
                    foreach (object item in o)
                    {
                        if (item is float fv)
                        {
                            list.Add(fv);
                        }
                        else if (item is double dv)
                        {
                            list.Add(dv);
                        }
                        else if (item is IConvertible conv)
                        {
                            list.Add(conv.ToDouble(null));
                        }
                    }

                    break;
            }

            return list;
        }

        private static double[] ToMm(double x, double y, double z)
        {
            return new[]
            {
                Math.Round(x * 1000.0, 2),
                Math.Round(y * 1000.0, 2),
                Math.Round(z * 1000.0, 2)
            };
        }

        private static bool NearlySame(double[] a, double[] b)
        {
            if (a == null || b == null || a.Length < 3 || b.Length < 3)
            {
                return false;
            }

            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return dx * dx + dy * dy + dz * dz < 0.04;
        }

        private static void SampleFacePointsMm(Face2? face, List<double[]> pointsMm, int maxPoints)
        {
            if (face == null)
            {
                return;
            }

            try
            {
                double[] uv = (double[])face.GetUVBounds();
                if (uv == null || uv.Length < 4)
                {
                    return;
                }

                Surface surf = (Surface)face.GetSurface();
                if (surf == null)
                {
                    return;
                }

                int grid = Math.Max(2, FaceGridSize);
                for (int iu = 0; iu < grid; iu++)
                {
                    double u = grid == 1 ? uv[0] : uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        if (pointsMm.Count >= maxPoints)
                        {
                            return;
                        }

                        double v = grid == 1 ? uv[2] : uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                        double[] eval = (double[])surf.Evaluate(u, v, 0, 0);
                        if (eval == null || eval.Length < 3)
                        {
                            continue;
                        }

                        pointsMm.Add(new[]
                        {
                            Math.Round(eval[0] * 1000.0, 2),
                            Math.Round(eval[1] * 1000.0, 2),
                            Math.Round(eval[2] * 1000.0, 2)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartFaceAnnotationService.SampleFacePointsMm: {ex.Message}");
            }
        }
    }
}
