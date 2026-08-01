using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>配合实体的几何记录：面用 WL 拓扑，其余实体用装配坐标点云。</summary>
    public sealed class MateEntityGeometryRecord
    {
        public string ComponentName { get; set; } = "";
        public string ComponentPath { get; set; } = "";
        public string EntityType { get; set; } = "";
        /// <summary><c>topology</c> 或 <c>pointcloud</c></summary>
        public string RecordMode { get; set; } = "";

        public string BodyName { get; set; } = "";
        /// <summary>构图时的面节点 Id；未采集拓扑时为 -1。</summary>
        public int FaceIndex { get; set; } = -1;
        public string FaceType { get; set; } = "";
        public string WlLabel { get; set; } = "";
        /// <summary>标注时 WL 迭代轮次（用于重建时保持一致）。</summary>
        public int WlIterations { get; set; } = 1;
        public double Area { get; set; }

        /// <summary>
        /// 零件文档内实体的 Persistent Reference（Base64）。
        /// 同文件且面未因拓扑分裂失效时，恢复可 O(1) 定位，无需建图。
        /// </summary>
        public string PersistReferenceBase64 { get; set; } = "";

        /// <summary>点云坐标（毫米），每项为 [x,y,z]。<c>part</c> 为零件坐标，<c>assembly</c> 为装配坐标（旧版）。</summary>
        public List<double[]> Points { get; set; } = new List<double[]>();
        /// <summary><c>part</c>（默认）或 <c>assembly</c>（旧标注，随装配移动而失效）</summary>
        public string PointCoordinateSpace { get; set; } = "part";

        /// <summary>拓扑库「零件类别」绑定（如 直滚筒固定梁-短）。</summary>
        public string PartCategoryType { get; set; } = "";
        public bool TopologyRegistered { get; set; }
        public double BboxLengthMm { get; set; }
        public double BboxWidthMm { get; set; }
        public double BboxHeightMm { get; set; }
    }

    public sealed class RegisteredMateRecord
    {
        public string MateName { get; set; } = "";
        public string MateType { get; set; } = "";
        public string Alignment { get; set; } = "";
        public double? MateValue { get; set; }
        public string MateValueUnit { get; set; } = "";
        public DateTime RegisteredAt { get; set; } = DateTime.UtcNow;
        public List<MateEntityGeometryRecord> Entities { get; set; } = new List<MateEntityGeometryRecord>();
    }

    public sealed class AssemblyMateAnnotationSnapshot
    {
        public string TemplateId { get; set; } = "";
        public string TemplateName { get; set; } = "";
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public long UpdatedAt { get; set; }
        public List<RegisteredMateRecord> Mates { get; set; } = new List<RegisteredMateRecord>();
    }

    public sealed class MateAnnotationTemplateSummary
    {
        public string Id { get; set; } = "";
        public string TemplateName { get; set; } = "";
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public long UpdatedAt { get; set; }
        public int MateCount { get; set; }
    }

    /// <summary>
    /// 从装配体采集配合方式模板：记录两侧物体与配合面（面→WL 拓扑，其它→点云），供其它装配体按相似点云重建。
    /// </summary>
    public static class MateAnnotationRecorder
    {
        private const int TopologyFaceCountThreshold = 64;
        private const int PointCloudGridSize = 4;
        private const int MaxWlIterations = 3;

        public static AssemblyMateAnnotationSnapshot? RegisterSelectedMates(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            out string? errorMessage)
        {
            errorMessage = null;
            if (swApp == null || assemblyDoc == null)
            {
                errorMessage = "SolidWorks 或装配体文档未就绪";
                return null;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "本命令仅在装配体窗口中可用";
                return null;
            }

            string asmPath = assemblyDoc.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(asmPath))
            {
                errorMessage = "装配体尚未保存，请先保存后再标注配合";
                return null;
            }

            if (!TryCollectTargetMates(assemblyDoc, out List<(Feature Feat, Mate2 Mate)> targets, out errorMessage))
            {
                return null;
            }

            var snapshot = new AssemblyMateAnnotationSnapshot
            {
                AssemblyName = Path.GetFileNameWithoutExtension(asmPath),
                AssemblyPath = asmPath,
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;

            foreach ((Feature feat, Mate2 mate) in targets)
            {
                RegisteredMateRecord record = BuildMateRecord(feat, mate, mathUtil);
                if (!IsMateRecordUsable(record, out string skipReason))
                {
                    Console.WriteLine($"[MateAnnotationRecorder] 跳过 {record.MateName}: {skipReason}");
                    continue;
                }

                snapshot.Mates.Add(record);
            }

            if (snapshot.Mates.Count == 0)
            {
                errorMessage = "未能为所选配合采集到有效的物体/面几何信息";
                return null;
            }

            return snapshot;
        }

        private static bool TryCollectTargetMates(
            ModelDoc2 assemblyDoc,
            out List<(Feature Feat, Mate2 Mate)> targets,
            out string? errorMessage)
        {
            targets = new List<(Feature, Mate2)>();
            errorMessage = null;

            var selMgr = assemblyDoc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                errorMessage = "无法读取当前选择";
                return false;
            }

            int count = selMgr.GetSelectedObjectCount2(-1);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 1; i <= count; i++)
            {
                object? sel = selMgr.GetSelectedObject6(i, -1);
                if (sel is Feature feat && feat.GetSpecificFeature2() is Mate2 mate)
                {
                    string name = feat.Name?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(name) && seen.Add(name))
                    {
                        targets.Add((feat, mate));
                    }
                }
            }

            if (targets.Count > 0)
            {
                return true;
            }

            if (count > 0)
            {
                errorMessage = "选中项中未找到配合特征，请在特征树中选中一个或多个 Mate 配合";
                return false;
            }

            // 无选中：采集根装配体特征树中全部配合（含子特征，不含打开子装配体内部配合）
            CollectAllRootMates(assemblyDoc, targets, seen);
            if (targets.Count > 0)
            {
                return true;
            }

            errorMessage = "装配体中未找到配合特征；请先建立配合，或在特征树中选中要标注的 Mate";
            return false;
        }

        /// <summary>
        /// 遍历根装配体特征树，收集全部 <see cref="Mate2"/>（含「配合」文件夹下子特征）。
        /// </summary>
        private static void CollectAllRootMates(
            ModelDoc2 assemblyDoc,
            List<(Feature Feat, Mate2 Mate)> targets,
            HashSet<string> seen)
        {
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; }
            catch { feat = null; }

            while (feat != null)
            {
                TryAddMateFeature(feat, targets, seen);
                CollectMateSubFeatures(feat, targets, seen);

                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; }
                catch { next = null; }
                feat = next;
            }
        }

        private static void CollectMateSubFeatures(
            Feature parent,
            List<(Feature Feat, Mate2 Mate)> targets,
            HashSet<string> seen)
        {
            Feature? sub = null;
            try { sub = parent.GetFirstSubFeature() as Feature; }
            catch { sub = null; }

            while (sub != null)
            {
                TryAddMateFeature(sub, targets, seen);
                CollectMateSubFeatures(sub, targets, seen);

                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; }
                catch { next = null; }
                sub = next;
            }
        }

        private static void TryAddMateFeature(
            Feature feat,
            List<(Feature Feat, Mate2 Mate)> targets,
            HashSet<string> seen)
        {
            try
            {
                if (feat.GetSpecificFeature2() is not Mate2 mate)
                {
                    return;
                }

                string name = feat.Name?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                {
                    return;
                }

                try
                {
                    if (feat.IsSuppressed())
                    {
                        return;
                    }
                }
                catch
                {
                    // ignore suppress query failures
                }

                targets.Add((feat, mate));
            }
            catch
            {
                // skip unreadable features
            }
        }

        private static RegisteredMateRecord BuildMateRecord(Feature feat, Mate2 mate, MathUtility? mathUtil)
        {
            string mateType = "";
            try { mateType = ((swMateType_e)mate.Type).ToString(); } catch { mateType = ""; }

            string alignment = "";
            try { alignment = ((swMateAlign_e)mate.Alignment).ToString(); } catch { alignment = ""; }

            var record = new RegisteredMateRecord
            {
                MateName = feat.Name?.Trim() ?? "",
                MateType = mateType,
                Alignment = alignment,
                RegisteredAt = DateTime.UtcNow
            };

            TryReadMateValue(mate, record);

            int entityCount;
            try { entityCount = mate.GetMateEntityCount(); }
            catch { return record; }

            for (int i = 0; i < entityCount; i++)
            {
                MateEntity2? entity = null;
                try { entity = mate.MateEntity(i) as MateEntity2; }
                catch { continue; }

                if (entity == null)
                {
                    continue;
                }

                MateEntityGeometryRecord? geo = CaptureEntityGeometry(entity, mathUtil);
                if (geo == null || !HasUsableGeometry(geo))
                {
                    string compHint = "";
                    try { compHint = (entity.ReferenceComponent as Component2)?.Name2?.Trim() ?? ""; }
                    catch { compHint = ""; }

                    Console.WriteLine(
                        $"[MateAnnotationRecorder] {record.MateName} 实体[{i}] 无可用几何" +
                        (string.IsNullOrEmpty(compHint) ? "" : $"（{compHint}）") +
                        "，已忽略该侧");
                    continue;
                }

                MateAnnotationTopologyPart.EnrichEntityFromTopologyDb(geo);
                record.Entities.Add(geo);
            }

            return record;
        }

        /// <summary>
        /// 两侧（或全部）实体均需可定位：点云 / Persist / 拓扑 WL，否则恢复必失败。
        /// </summary>
        private static bool IsMateRecordUsable(RegisteredMateRecord record, out string reason)
        {
            reason = "";
            if (record?.Entities == null || record.Entities.Count == 0)
            {
                reason = "未采集到任何实体几何";
                return false;
            }

            if (record.Entities.Count < 2)
            {
                reason = $"仅 {record.Entities.Count} 侧有几何（需要至少 2 侧）";
                return false;
            }

            for (int i = 0; i < record.Entities.Count; i++)
            {
                if (!HasUsableGeometry(record.Entities[i]))
                {
                    string name = record.Entities[i]?.ComponentName ?? "";
                    reason = $"实体[{i}] 无点云/拓扑/Persist" +
                             (string.IsNullOrEmpty(name) ? "" : $"（{name}）");
                    return false;
                }
            }

            return true;
        }

        private static bool HasUsableGeometry(MateEntityGeometryRecord? ent)
        {
            if (ent == null)
            {
                return false;
            }

            if ((ent.Points?.Count ?? 0) > 0)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(ent.PersistReferenceBase64))
            {
                return true;
            }

            if (string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase)
                && ent.FaceIndex >= 0
                && (!string.IsNullOrWhiteSpace(ent.WlLabel) || !string.IsNullOrWhiteSpace(ent.FaceType)))
            {
                return true;
            }

            return false;
        }

        private static void TryReadMateValue(Mate2 mate, RegisteredMateRecord record)
        {
            try
            {
                int type = mate.Type;
                if (type == (int)swMateType_e.swMateDISTANCE)
                {
                    record.MateValue = mate.MaximumVariation * 1000.0;
                    record.MateValueUnit = "mm";
                    return;
                }

                if (type == (int)swMateType_e.swMateANGLE)
                {
                    record.MateValue = mate.MaximumVariation * 180.0 / Math.PI;
                    record.MateValueUnit = "deg";
                }
            }
            catch
            {
                // no numeric value
            }
        }

        private static MateEntityGeometryRecord? CaptureEntityGeometry(MateEntity2 entity, MathUtility? mathUtil)
        {
            Component2? comp = null;
            try { comp = entity.ReferenceComponent as Component2; }
            catch { comp = null; }

            string entityType = "";
            try { entityType = ((swSelectType_e)entity.ReferenceType).ToString(); }
            catch { entityType = ""; }

            string compName = comp?.Name2?.Trim() ?? "";
            string compPath = comp?.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(compPath) && comp != null)
            {
                compPath = SafeGetModelDoc(comp)?.GetPathName()?.Trim() ?? "";
            }

            object? reference = null;
            try { reference = entity.Reference; }
            catch { reference = null; }

            // MateEntity.ReferenceType 常误报 VERTEX/DATUMPLANE，以实际 Reference 为准
            if (reference is Face2 face)
            {
                return CaptureFaceGeometry(face, comp, compName, compPath, swSelectType_e.swSelFACES.ToString(), mathUtil);
            }

            if (reference is Edge edge)
            {
                return CaptureEdgePointCloud(edge, comp, compName, compPath, swSelectType_e.swSelEDGES.ToString(), mathUtil);
            }

            if (reference is Vertex vertex)
            {
                return CaptureVertexPointCloud(vertex, comp, compName, compPath, swSelectType_e.swSelVERTICES.ToString(), mathUtil);
            }

            // Reference 为空（常见 swSelNOTHING）时不要写入空点云壳子
            if (reference == null)
            {
                Console.WriteLine(
                    $"[MateAnnotationRecorder] 实体 Reference 为空 type={entityType} comp={compName}");
                return null;
            }

            return CaptureGenericPointCloud(reference, comp, compName, compPath, entityType, mathUtil);
        }

        private static MateEntityGeometryRecord? CaptureFaceGeometry(
            Face2 face,
            Component2? comp,
            string compName,
            string compPath,
            string entityType,
            MathUtility? mathUtil)
        {
            Body2? body = null;
            try { body = face.GetBody() as Body2; }
            catch { body = null; }

            int faceCount = CountBodyFaces(body);
            bool useTopology = faceCount > 0 && faceCount <= TopologyFaceCountThreshold;

            if (useTopology && TryCaptureFaceTopology(face, body, comp, out string bodyName, out int faceIndex, out string faceType, out string wlLabel, out int wlIterations, out double area))
            {
                var topo = new MateEntityGeometryRecord
                {
                    ComponentName = compName,
                    ComponentPath = compPath,
                    EntityType = entityType,
                    RecordMode = "topology",
                    BodyName = bodyName,
                    FaceIndex = faceIndex,
                    FaceType = faceType,
                    WlLabel = wlLabel,
                    WlIterations = wlIterations,
                    Area = area,
                    PointCoordinateSpace = "part",
                    Points = SampleFacePointCloud(face, comp, mathUtil)
                };
                AttachPersistReference(topo, comp, face);
                return topo;
            }

            List<double[]> points = SampleFacePointCloud(face, comp, mathUtil);
            if (points.Count == 0)
            {
                Console.WriteLine($"[MateAnnotationRecorder] 面点云采样为空 comp={compName}");
                return null;
            }

            var cloud = new MateEntityGeometryRecord
            {
                ComponentName = compName,
                ComponentPath = compPath,
                EntityType = entityType,
                RecordMode = "pointcloud",
                PointCoordinateSpace = "part",
                BodyName = body?.Name ?? "",
                FaceIndex = -1,
                FaceType = SafeFaceType(face),
                Area = SafeFaceArea(face),
                Points = points
            };
            AttachPersistReference(cloud, comp, face);
            return cloud;
        }

        private static bool TryCaptureFaceTopology(
            Face2 face,
            Body2? body,
            Component2? comp,
            out string bodyName,
            out int faceIndex,
            out string faceType,
            out string wlLabel,
            out int wlIterations,
            out double area)
        {
            bodyName = body?.Name ?? "";
            faceIndex = -1;
            faceType = SafeFaceType(face);
            wlLabel = faceType;
            wlIterations = 1;
            area = SafeFaceArea(face);

            ModelDoc2? partDoc = comp != null ? SafeGetModelDoc(comp) : null;
            if (partDoc == null || body == null)
            {
                return false;
            }

            try
            {
                List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                BodyGraph? targetGraph = null;
                foreach (BodyGraph graph in graphs)
                {
                    if (string.Equals(graph.BodyName, body.Name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(graph.FullBodyName, body.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        targetGraph = graph;
                        break;
                    }
                }

                if (targetGraph == null)
                {
                    return false;
                }

                FaceNode? targetNode = null;
                for (int iter = 1; iter <= MaxWlIterations; iter++)
                {
                    WLGraphKernel.PerformWLIterations(targetGraph, iter);
                    targetNode = null;
                    foreach (FaceNode node in targetGraph.Nodes)
                    {
                        if (ReferenceEquals(node.FaceObject, face))
                        {
                            targetNode = node;
                            break;
                        }
                    }

                    if (targetNode == null)
                    {
                        return false;
                    }

                    wlIterations = iter;
                    string currentLabel = string.IsNullOrWhiteSpace(targetNode.CurrentLabel) ? targetNode.FaceType : targetNode.CurrentLabel;
                    wlLabel = currentLabel;
                    int sameLabelCount = targetGraph.Nodes.Count(n =>
                        string.Equals(n.CurrentLabel, currentLabel, StringComparison.OrdinalIgnoreCase));
                    if (sameLabelCount == 1)
                    {
                        break;
                    }
                }

                if (targetNode == null)
                {
                    return false;
                }

                faceIndex = targetNode.Id;
                faceType = targetNode.FaceType;
                area = targetNode.Area;
                bodyName = targetGraph.BodyName;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryCaptureFaceTopology: {ex.Message}");
            }

            return false;
        }

        private static MateEntityGeometryRecord? CaptureEdgePointCloud(
            Edge edge,
            Component2? comp,
            string compName,
            string compPath,
            string entityType,
            MathUtility? mathUtil)
        {
            List<double[]> points = SampleEdgePointCloud(edge, comp, mathUtil);
            if (points.Count == 0)
            {
                Console.WriteLine($"[MateAnnotationRecorder] 边点云采样为空 comp={compName}");
                return null;
            }

            var record = new MateEntityGeometryRecord
            {
                ComponentName = compName,
                ComponentPath = compPath,
                EntityType = entityType,
                RecordMode = "pointcloud",
                PointCoordinateSpace = "part",
                FaceIndex = -1,
                Points = points
            };
            AttachPersistReference(record, comp, edge);
            return record;
        }

        private static MateEntityGeometryRecord? CaptureVertexPointCloud(
            Vertex vertex,
            Component2? comp,
            string compName,
            string compPath,
            string entityType,
            MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            double[]? pt = SafeVertexPoint(vertex, comp, mathUtil);
            if (pt != null)
            {
                points.Add(pt);
            }

            if (points.Count == 0)
            {
                Console.WriteLine($"[MateAnnotationRecorder] 顶点采样为空 comp={compName}");
                return null;
            }

            var record = new MateEntityGeometryRecord
            {
                ComponentName = compName,
                ComponentPath = compPath,
                EntityType = entityType,
                RecordMode = "pointcloud",
                PointCoordinateSpace = "part",
                FaceIndex = -1,
                Points = points
            };
            AttachPersistReference(record, comp, vertex);
            return record;
        }

        private static MateEntityGeometryRecord? CaptureGenericPointCloud(
            object? reference,
            Component2? comp,
            string compName,
            string compPath,
            string entityType,
            MathUtility? mathUtil)
        {
            if (reference == null)
            {
                return null;
            }

            var points = new List<double[]>();
            if (reference is Face2 face)
            {
                points = SampleFacePointCloud(face, comp, mathUtil);
            }
            else if (reference is Edge edge)
            {
                points = SampleEdgePointCloud(edge, comp, mathUtil);
            }
            else if (reference is Vertex vertex)
            {
                double[]? pt = SafeVertexPoint(vertex, comp, mathUtil);
                if (pt != null)
                {
                    points.Add(pt);
                }
            }
            else
            {
                Console.WriteLine(
                    $"[MateAnnotationRecorder] 未支持的 Reference 类型 type={entityType} comp={compName} clr={reference.GetType().Name}");
                return null;
            }

            if (points.Count == 0)
            {
                Console.WriteLine(
                    $"[MateAnnotationRecorder] 点云采样为空 type={entityType} comp={compName}");
                return null;
            }

            var record = new MateEntityGeometryRecord
            {
                ComponentName = compName,
                ComponentPath = compPath,
                EntityType = entityType,
                RecordMode = "pointcloud",
                PointCoordinateSpace = "part",
                FaceIndex = -1,
                Points = points
            };
            AttachPersistReference(record, comp, reference);
            return record;
        }

        private static void AttachPersistReference(MateEntityGeometryRecord record, Component2? comp, object entity)
        {
            if (record == null || entity == null)
            {
                return;
            }

            ModelDoc2? partDoc = comp != null ? SafeGetModelDoc(comp) : null;
            record.PersistReferenceBase64 = CapturePersistReferenceBase64(partDoc, entity);
        }

        private static string CapturePersistReferenceBase64(ModelDoc2? partDoc, object entity)
        {
            if (partDoc?.Extension == null || entity == null)
            {
                return "";
            }

            try
            {
                object? persist = partDoc.Extension.GetPersistReference3(entity);
                byte[]? bytes = persist as byte[];
                if (bytes == null && persist is Array arr && arr.Length > 0)
                {
                    bytes = new byte[arr.Length];
                    for (int i = 0; i < arr.Length; i++)
                    {
                        bytes[i] = Convert.ToByte(arr.GetValue(i));
                    }
                }

                if (bytes == null || bytes.Length < 8)
                {
                    return "";
                }

                return Convert.ToBase64String(bytes);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CapturePersistReferenceBase64: {ex.Message}");
                return "";
            }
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

                double uMin = uv[0];
                double uMax = uv[1];
                double vMin = uv[2];
                double vMax = uv[3];
                int grid = Math.Max(2, PointCloudGridSize);

                for (int iu = 0; iu < grid; iu++)
                {
                    double u = grid == 1 ? uMin : uMin + (uMax - uMin) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        double v = grid == 1 ? vMin : vMin + (vMax - vMin) * iv / (grid - 1);
                        double[] eval = (double[])surf.Evaluate(u, v, 0, 0);
                        if (eval == null || eval.Length < 3)
                        {
                            continue;
                        }

                        points.Add(PartPointToMm(eval[0], eval[1], eval[2]));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleFacePointCloud: {ex.Message}");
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

                    points.Add(PartPointToMm(eval[0], eval[1], eval[2]));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SampleEdgePointCloud: {ex.Message}");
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

                return PartPointToMm(pt[0], pt[1], pt[2]);
            }
            catch
            {
                return null;
            }
        }

        private static double[] PartPointToMm(double x, double y, double z)
        {
            return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
        }

        private static int CountBodyFaces(Body2? body)
        {
            if (body == null)
            {
                return 0;
            }

            try
            {
                object[]? faces = body.GetFaces() as object[];
                return faces?.Length ?? 0;
            }
            catch
            {
                return 0;
            }
        }

        private static string SafeFaceType(Face2 face)
        {
            try
            {
                Surface surf = (Surface)face.GetSurface();
                if (surf == null)
                {
                    return "";
                }

                if (surf.IsPlane())
                {
                    return "Plane";
                }

                if (surf.IsCylinder())
                {
                    return "Cylinder";
                }

                if (surf.IsCone())
                {
                    return "Cone";
                }

                if (surf.IsSphere())
                {
                    return "Sphere";
                }

                if (surf.IsTorus())
                {
                    return "Torus";
                }

                return "Surface";
            }
            catch
            {
                return "";
            }
        }

        private static double SafeFaceArea(Face2 face)
        {
            try
            {
                return Math.Round(face.GetArea() * 1_000_000, 2);
            }
            catch
            {
                return 0;
            }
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

        public static string FormatSummary(AssemblyMateAnnotationSnapshot snapshot)
        {
            var lines = new List<string>
            {
                $"模板：{snapshot.TemplateName}",
                $"来源装配体：{snapshot.AssemblyName}",
                $"本次采集配合：{snapshot.Mates.Count} 个"
            };

            foreach (RegisteredMateRecord mate in snapshot.Mates)
            {
                string valueText = mate.MateValue.HasValue
                    ? $" {mate.MateValue:0.###}{mate.MateValueUnit}"
                    : "";
                lines.Add($"- {mate.MateName} [{mate.MateType}]{valueText}");
                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    string persist = string.IsNullOrWhiteSpace(ent.PersistReferenceBase64) ? "" : " +Persist";
                    string mode = ent.RecordMode == "topology"
                        ? $"拓扑 WL={ent.WlLabel} 面#{ent.FaceIndex}{persist}"
                        : $"点云 {ent.Points.Count} 点{persist}";
                    lines.Add($"    · {ent.ComponentName} ({ent.EntityType}) → {mode}");
                }
            }

            return string.Join(System.Environment.NewLine, lines);
        }

        public static string ToJson(AssemblyMateAnnotationSnapshot snapshot)
        {
            return JsonConvert.SerializeObject(snapshot, Formatting.Indented);
        }
    }
}
