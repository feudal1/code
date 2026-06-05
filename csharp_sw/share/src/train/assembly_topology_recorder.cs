using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>装配体中单个面的 WL 拓扑信息（WL 迭代后的标签）。</summary>
    public sealed class WlTopologyFaceInfo
    {
        public string BodyName { get; set; } = "";
        public string FullBodyName { get; set; } = "";
        public int FaceIndex { get; set; }
        public string FaceType { get; set; } = "";
        public double Area { get; set; }
        public string WlLabel { get; set; } = "";
    }

    /// <summary>装配体中单个零件的 WL 拓扑面集合。</summary>
    public sealed class AssemblyPartTopologyInfo
    {
        public string PartName { get; set; } = "";
        public string FilePath { get; set; } = "";
        public List<WlTopologyFaceInfo> WlFaces { get; set; } = new List<WlTopologyFaceInfo>();
    }

    /// <summary>一次装配体拓扑采集的完整结果。</summary>
    public sealed class AssemblyTopologyRecord
    {
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
        /// <summary>装配体内去重后的零件显示名（无扩展名）。</summary>
        public List<string> PartNames { get; set; } = new List<string>();
        public List<AssemblyPartTopologyInfo> Parts { get; set; } = new List<AssemblyPartTopologyInfo>();
        public int WlIterationCount { get; set; }

        public int TotalFaceCount => Parts.Sum(p => p.WlFaces.Count);
    }

    /// <summary>
    /// 从 SolidWorks 装配体收集零件名称与各零件 WL 拓扑面。
    /// </summary>
    public static class AssemblyTopologyRecorder
    {
        public static AssemblyTopologyRecord? CollectFromAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            int wlIterations = 1,
            TopologyDatabase? database = null)
        {
            if (swApp == null || assemblyModel == null)
            {
                Console.WriteLine("× 错误：未提供 SolidWorks 应用或装配体文档");
                return null;
            }

            if (assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                Console.WriteLine("× 错误：当前文档不是装配体");
                return null;
            }

            string assemblyPath = assemblyModel.GetPathName() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath))
            {
                Console.WriteLine("× 错误：装配体尚未保存，请先保存后再记录");
                return null;
            }

            string assemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
            var record = new AssemblyTopologyRecord
            {
                AssemblyName = assemblyName,
                AssemblyPath = assemblyPath,
                RecordedAt = DateTime.UtcNow,
                WlIterationCount = Math.Max(0, wlIterations)
            };

            Console.WriteLine($"\n=== 采集装配体拓扑：{assemblyName} ===");

            List<ModelDoc2> partDocs = EquationModifier.CollectDistinctPartDocsFromAssembly(swApp, assemblyModel);
            if (partDocs.Count == 0)
            {
                Console.WriteLine("× 装配体中未找到已加载的 .sldprt 零件");
                return record;
            }

            Console.WriteLine($"找到 {partDocs.Count} 个不重复零件");

            var partNameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModelDoc2 partDoc in partDocs)
            {
                string partPath = partDoc.GetPathName() ?? string.Empty;
                string partTitle = partDoc.GetTitle() ?? string.Empty;
                string partName = string.IsNullOrWhiteSpace(partPath)
                    ? Path.GetFileNameWithoutExtension(partTitle)
                    : Path.GetFileNameWithoutExtension(partPath);

                if (string.IsNullOrWhiteSpace(partName))
                {
                    continue;
                }

                partNameSet.Add(partName);

                var partInfo = new AssemblyPartTopologyInfo
                {
                    PartName = partName,
                    FilePath = partPath
                };

                List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                if (graphs.Count == 0)
                {
                    Console.WriteLine($"○ 跳过（无实体）：{partName}");
                    record.Parts.Add(partInfo);
                    continue;
                }

                foreach (BodyGraph graph in graphs)
                {
                    WLGraphKernel.PerformWLIterations(graph, wlIterations);
                    partInfo.WlFaces.AddRange(ExtractWlFaces(graph));
                }

                if (database != null && !string.IsNullOrWhiteSpace(partPath) && graphs.Count > 0)
                {
                    database.UpsertPartWithBodies(partName, partPath, graphs);
                }

                Console.WriteLine($"✓ {partName}: {graphs.Count} 个 body, {partInfo.WlFaces.Count} 个 WL 面");
                record.Parts.Add(partInfo);
            }

            record.PartNames = partNameSet.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            Console.WriteLine($"=== 采集完成：{record.PartNames.Count} 个零件名, {record.TotalFaceCount} 个 WL 面 ===\n");
            return record;
        }

        private static List<WlTopologyFaceInfo> ExtractWlFaces(BodyGraph graph)
        {
            var faces = new List<WlTopologyFaceInfo>(graph.Nodes.Count);
            foreach (FaceNode node in graph.Nodes)
            {
                faces.Add(new WlTopologyFaceInfo
                {
                    BodyName = graph.BodyName,
                    FullBodyName = graph.FullBodyName,
                    FaceIndex = node.Id,
                    FaceType = node.FaceType,
                    Area = node.Area,
                    WlLabel = string.IsNullOrWhiteSpace(node.CurrentLabel) ? node.FaceType : node.CurrentLabel
                });
            }

            return faces;
        }
    }
}
