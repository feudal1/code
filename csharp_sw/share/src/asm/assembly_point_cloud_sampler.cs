using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class AssemblyComponentPointCloud
    {
        public string ComponentName { get; set; } = "";
        public string ComponentPath { get; set; } = "";
        public List<double[]> Points { get; set; } = new List<double[]>();
        public bool IsAnnotated { get; set; }
        /// <summary>已在拓扑库绑定功能构件类型（配合预览白点；不含仅有 WL 未绑类型的记录）。</summary>
        public bool TopologyRegistered { get; set; }
        /// <summary>拓扑库用户标注的功能构件类型（如 连接支架板）；同类型零件预览同色。</summary>
        public string FunctionalComponentType { get; set; } = "";
        /// <summary>零件坐标系下的包围盒最小角点 [x,y,z]（毫米，两位小数）。</summary>
        public double[]? PartBBoxMin { get; set; }
        /// <summary>零件坐标系下的包围盒最大角点 [x,y,z]（毫米，两位小数）。</summary>
        public double[]? PartBBoxMax { get; set; }
        /// <summary>装配体坐标系下的包围盒最小角点 [x,y,z]（毫米，两位小数）。</summary>
        public double[]? AssemblyBBoxMin { get; set; }
        /// <summary>装配体坐标系下的包围盒最大角点 [x,y,z]（毫米，两位小数）。</summary>
        public double[]? AssemblyBBoxMax { get; set; }
    }

    /// <summary>为配合标注页预览：采样装配体各零件组件在装配坐标下的点云。</summary>
    public static class AssemblyPointCloudSampler
    {
        private const int FaceGridSize = 3;
        private const int MaxPointsPerComponent = 480;
        /// <summary>不相关零件仅采样包围盒角点（8 点），显示为灰色。</summary>
        private const int BBoxMaxPoints = 8;

        /// <summary>记录已经打印过坐标系调试信息的组件，避免日志刷屏。</summary>
        private static readonly HashSet<string> _coordDebugPrintedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static List<AssemblyComponentPointCloud> SampleActiveAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            IReadOnlyCollection<string>? annotatedComponentPaths,
            IReadOnlyCollection<string>? annotatedComponentNames,
            out string? errorMessage)
        {
            errorMessage = null;
            var result = new List<AssemblyComponentPointCloud>();

            if (swApp == null || assemblyDoc == null)
            {
                errorMessage = "SolidWorks 或装配体未就绪";
                return result;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "当前活动文档不是装配体";
                return result;
            }

            var pathSet = new HashSet<string>(
                (annotatedComponentPaths ?? Array.Empty<string>())
                    .Select(NormalizePathKey)
                    .Where(s => !string.IsNullOrEmpty(s)),
                StringComparer.OrdinalIgnoreCase);

            var nameSet = new HashSet<string>(
                (annotatedComponentNames ?? Array.Empty<string>())
                    .Select(s => s?.Trim() ?? "")
                    .Where(s => !string.IsNullOrEmpty(s)),
                StringComparer.OrdinalIgnoreCase);

            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;

            // 仍须解析轻化子装配体以便 GetComponents(true) 能递归进入其内部。
            // 但对于不相关零件，仅采样包围盒角点（8 点灰色），不做全量面采样。
            ResolveLightweightSubAssemblies(asmDoc);

            var allComponents = new List<ComponentTraversal>();
            CollectAllPartComponents(asmDoc, allComponents);

            _coordDebugPrintedComponents.Clear();
            Console.WriteLine($"[PointCloudCoord] SampleActiveAssembly: assemblyPath={assemblyDoc.GetPathName()}, mathUtil={(mathUtil == null ? "null" : "ok")}, totalComponents={allComponents.Count}");

            int totalParts = allComponents.Count;
            int relevantFull = 0;
            int irrelevantBBox = 0;

            foreach (ComponentTraversal traversal in allComponents)
            {
                Component2 comp = traversal.Component;
                IReadOnlyList<Component2> transformChain = traversal.TransformChain;
                if (comp.IsSuppressed()) continue;

                string compPath = SafeComponentPath(comp);
                string compName = comp.Name2?.Trim() ?? "";

                bool mateMatched = IsComponentAnnotated(compPath, compName, pathSet, nameSet);
                bool topologyRegistered = false;
                string functionalType = "";
                if (!string.IsNullOrEmpty(compPath))
                {
                    topologyRegistered = MateAnnotationTopologyPart.TryGetFunctionallyRegisteredPartInfo(
                        compPath, out RegisteredTopologyPartInfo topoInfo);
                    if (topologyRegistered)
                        functionalType = topoInfo.FunctionalComponentType?.Trim() ?? "";
                }

                // 仅标注匹配或已绑定功能构件类型的零件做全量面采样；其余用包围盒（快速）
                bool isRelevant = mateMatched || !string.IsNullOrEmpty(functionalType);
                Console.WriteLine($"[PointCloudCoord] component={compName}, path={compPath}, mateMatched={mateMatched}, topologyRegistered={topologyRegistered}, functionalType={functionalType}, isRelevant={isRelevant}");

                // 相关零件需解析轻化做面采样；不相关零件也尽量解析以便取零件本地包围盒
                TryResolveLightweightComponent(comp);

                // 相关零件：全量面采样；不相关零件：零件本地包围盒 8 角点变换到装配系
                AssemblyComponentPointCloud cloud;
                if (isRelevant)
                {
                    ModelDoc2? partDoc = SafeGetModelDoc(comp);
                    if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        continue;
                    cloud = SampleComponentPointCloud(partDoc, comp, transformChain, mathUtil);
                }
                else
                {
                    cloud = SampleComponentBoundingBox(comp, transformChain, mathUtil);
                }

                if (cloud.Points.Count == 0) continue;

                if (isRelevant) relevantFull++; else irrelevantBBox++;

                cloud.ComponentName = compName;
                cloud.ComponentPath = compPath;
                cloud.IsAnnotated = mateMatched;
                cloud.TopologyRegistered = topologyRegistered;
                cloud.FunctionalComponentType = functionalType;
                result.Add(cloud);
            }

            if (result.Count > 0)
            {
                double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                foreach (var c in result)
                {
                    if (c.Points == null) continue;
                    foreach (var pt in c.Points)
                    {
                        if (pt == null || pt.Length < 3) continue;
                        minX = Math.Min(minX, pt[0]); minY = Math.Min(minY, pt[1]); minZ = Math.Min(minZ, pt[2]);
                        maxX = Math.Max(maxX, pt[0]); maxY = Math.Max(maxY, pt[1]); maxZ = Math.Max(maxZ, pt[2]);
                    }
                }
                // 整体点云范围不再打印到日志
            }

            if (result.Count == 0)
            {
                errorMessage = totalParts == 0
                    ? "装配体无组件"
                    : $"未能采样到任何零件点云（共 {totalParts} 零件）";
            }
            else
            {
                Debug.WriteLine($"[PointCloudSampler] 采样 {result.Count} 零件（全量面={relevantFull}，包围盒={irrelevantBBox}），共 {totalParts} 零件");
            }

            return result;
        }

        /// <summary>
        /// 仅解析轻化子装配体（.sldasm），使 GetComponents(true) 能递归进入其内部。
        /// 零件级轻化留给后续循环按需解析。
        /// </summary>
        private static void ResolveLightweightSubAssemblies(AssemblyDoc asmDoc)
        {
            try
            {
                object[]? raw = asmDoc.GetComponents(true) as object[];
                if (raw == null) return;
                foreach (object obj in raw)
                {
                    if (obj is not Component2 comp) continue;
                    try
                    {
                        int sup = comp.GetSuppression();
                        if (sup == (int)swComponentSuppressionState_e.swComponentLightweight)
                        {
                            string p = comp.GetPathName() ?? "";
                            if (IsSubAssemblyPath(p))
                            {
                                comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                                ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
                                if (md != null && md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                                    ResolveLightweightSubAssemblies((AssemblyDoc)md);
                            }
                        }
                        else
                        {
                            ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
                            if (md != null && md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                                ResolveLightweightSubAssemblies((AssemblyDoc)md);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"ResolveLightweightSubAssemblies: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ResolveLightweightSubAssemblies(top): {ex.Message}");
            }
        }

        /// <summary>
        /// 递归收集所有零件组件（子装配体已通过 ResolveLightweightSubAssemblies 解析）。
        /// </summary>
        private sealed class ComponentTraversal
        {
            public Component2 Component { get; }
            public IReadOnlyList<Component2> TransformChain { get; }

            public ComponentTraversal(Component2 component, IReadOnlyList<Component2> transformChain)
            {
                Component = component;
                TransformChain = transformChain;
            }
        }

        private static void CollectAllPartComponents(
            AssemblyDoc asmDoc,
            List<ComponentTraversal> result,
            IReadOnlyList<Component2>? parentTransformChain = null)
        {
            try
            {
                object[]? raw = asmDoc.GetComponents(true) as object[];
                if (raw == null) return;
                foreach (object obj in raw)
                {
                    if (obj is not Component2 comp) continue;
                    try
                    {
                        var transformChain = new List<Component2>(parentTransformChain ?? Array.Empty<Component2>());
                        transformChain.Add(comp);
                        ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
                        if (md == null) continue;
                        if (md.GetType() == (int)swDocumentTypes_e.swDocPART)
                            result.Add(new ComponentTraversal(comp, transformChain));
                        else if (md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                            CollectAllPartComponents((AssemblyDoc)md, result, transformChain);
                    }
                    catch { /* ignore */ }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CollectAllPartComponents: {ex.Message}");
            }
        }

        /// <summary>
        /// 通过文件扩展名判断路径是否指向子装配体（.sldasm）。
        /// </summary>
        private static bool IsSubAssemblyPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                string ext = Path.GetExtension(path);
                return string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".asm", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static void CollectAnnotatedComponentKeys(
            AssemblyMateAnnotationSnapshot snapshot,
            out HashSet<string> paths,
            out HashSet<string> names)
        {
            paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (snapshot?.Mates == null)
            {
                return;
            }

            foreach (RegisteredMateRecord mate in snapshot.Mates)
            {
                if (mate?.Entities == null)
                {
                    continue;
                }

                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    string path = ent.ComponentPath?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(path))
                    {
                        paths.Add(path);
                        string normalized = MateAnnotationTopologyPart.NormalizePathKey(path);
                        if (!string.IsNullOrEmpty(normalized))
                        {
                            paths.Add(normalized);
                        }
                    }

                    string name = ent.ComponentName?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }
            }
        }

        private static string NormalizePathKey(string path)
        {
            return MateAnnotationTopologyPart.NormalizePathKey(path);
        }

        private static bool IsComponentAnnotated(
            string compPath,
            string compName,
            HashSet<string> pathSet,
            HashSet<string> nameSet)
        {
            if (!string.IsNullOrEmpty(compPath))
            {
                string normalizedCompPath = NormalizePathKey(compPath);
                foreach (string p in pathSet)
                {
                    if (MateAnnotationTopologyPart.PathsEquivalent(compPath, p))
                    {
                        return true;
                    }

                    if (!string.IsNullOrEmpty(normalizedCompPath)
                        && string.Equals(normalizedCompPath, NormalizePathKey(p), StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            if (!string.IsNullOrEmpty(compPath))
            {
                string fileName = Path.GetFileName(compPath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    foreach (string p in pathSet)
                    {
                        if (string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(compName) && nameSet.Contains(compName))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(compName))
            {
                foreach (string n in nameSet)
                {
                    int slash = n.LastIndexOf('/');
                    string leaf = slash >= 0 ? n.Substring(slash + 1).Trim() : n;
                    if (string.Equals(leaf, compName, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static AssemblyComponentPointCloud SampleComponentPointCloud(
            ModelDoc2 partDoc,
            Component2 comp,
            IReadOnlyList<Component2> transformChain,
            MathUtility? mathUtil)
        {
            var cloud = new AssemblyComponentPointCloud
            {
                ComponentName = comp.Name2?.Trim() ?? "",
                ComponentPath = SafeComponentPath(comp)
            };
            PartDoc part = (PartDoc)partDoc;
            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodies == null)
            {
                return cloud;
            }

            try
            {
                Console.WriteLine($"[PointCloudCoord] Full sample for {comp.Name2}: bodies={bodies.Length}");
            }
            catch { }

            var points = new List<double[]>();
            bool reachedMax = false;
            foreach (object bodyObj in bodies)
            {
                if (reachedMax) break;
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                object[]? faces = body.GetFaces() as object[];
                if (faces == null)
                {
                    continue;
                }

                foreach (object fObj in faces)
                {
                    if (fObj is not Face2 face)
                    {
                        continue;
                    }

                    points.AddRange(SampleFacePointCloud(face, comp, transformChain, mathUtil));
                    if (points.Count >= MaxPointsPerComponent)
                    {
                        points = points.Take(MaxPointsPerComponent).ToList();
                        reachedMax = true;
                        break;
                    }
                }
            }

            cloud.Points = points;

            // 零件坐标系包围盒：PartDoc 实体并集 / GetPartBox（零件本地系，米→毫米）
            TryFillPartLocalBBox(cloud, partDoc, comp);

            // 装配体坐标系包围盒：已变换到装配系的点云 AABB
            ApplyAssemblyBBoxFromAsmPointsMm(cloud, points);

            return cloud;
        }

        /// <summary>
        /// 不相关零件：零件本地包围盒 8 角点沿组件变换链转换到根装配系；PartBBox 用零件本地系。
        /// 无法取得 PartDoc 时回退 Component2.GetBox（当前父装配 AABB），再应用上级变换；不填 PartBBox。
        /// </summary>
        private static AssemblyComponentPointCloud SampleComponentBoundingBox(
            Component2 comp,
            IReadOnlyList<Component2> transformChain,
            MathUtility? mathUtil)
        {
            var cloud = new AssemblyComponentPointCloud
            {
                ComponentName = comp.Name2?.Trim() ?? "",
                ComponentPath = SafeComponentPath(comp)
            };
            try
            {
                ModelDoc2? modelDoc = SafeGetModelDoc(comp);
                if (modelDoc != null
                    && modelDoc.GetType() == (int)swDocumentTypes_e.swDocPART
                    && TryGetPartLocalBoxMeters(modelDoc, comp, out double[] partBox))
                {
                    ApplyPartLocalBBoxMm(cloud, partBox);
                    List<double[]> asmPoints = TransformBoxCornersToAssemblyMm(partBox, transformChain, mathUtil);
                    cloud.Points = asmPoints;
                    ApplyAssemblyBBoxFromAsmPointsMm(cloud, asmPoints);
                    return cloud;
                }

                // 回退：GetBox 是当前组件父装配轴对齐框（米），只需应用上级装配体变换。
                object boxObj = comp.GetBox(false, false);
                if (boxObj is double[] asmBox && asmBox.Length >= 6)
                {
                    var asmPoints = new List<double[]>(8);
                    foreach (double[] c in MakeBoxCornersMeters(asmBox))
                    {
                        double[]? pt = TransformParentPointToRoot(c[0], c[1], c[2], transformChain, mathUtil);
                        if (pt != null) asmPoints.Add(pt);
                    }
                    cloud.Points = asmPoints;
                    ApplyAssemblyBBoxFromAsmPointsMm(cloud, asmPoints);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPointCloudSampler.SampleComponentBoundingBox: {ex.Message}");
            }
            return cloud;
        }

        private static void TryFillPartLocalBBox(
            AssemblyComponentPointCloud cloud,
            ModelDoc2 partDoc,
            Component2 comp)
        {
            if (!TryGetPartLocalBoxMeters(partDoc, comp, out double[] box))
            {
                return;
            }

            ApplyPartLocalBBoxMm(cloud, box);
        }

        private static bool TryGetPartLocalBoxMeters(ModelDoc2 modelDoc, Component2? comp, out double[] box6)
        {
            box6 = Array.Empty<double>();
            if (modelDoc is not PartDoc partDoc)
            {
                return false;
            }

            TryActivateComponentConfiguration(modelDoc, comp);
            return PartDimensionHelper.TryGetPartLocalBoxMeters(partDoc, out box6);
        }

        private static void TryActivateComponentConfiguration(ModelDoc2? doc, Component2? comp)
        {
            if (doc == null || comp == null)
            {
                return;
            }

            string cfg = comp.ReferencedConfiguration?.Trim() ?? "";
            if (string.IsNullOrEmpty(cfg))
            {
                return;
            }

            try
            {
                doc.ShowConfiguration2(cfg);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPointCloudSampler.ShowConfiguration2: {ex.Message}");
            }
        }

        private static void ApplyPartLocalBBoxMm(AssemblyComponentPointCloud cloud, double[] boxMeters)
        {
            cloud.PartBBoxMin = new[]
            {
                Math.Round(boxMeters[0] * 1000, 2),
                Math.Round(boxMeters[1] * 1000, 2),
                Math.Round(boxMeters[2] * 1000, 2)
            };
            cloud.PartBBoxMax = new[]
            {
                Math.Round(boxMeters[3] * 1000, 2),
                Math.Round(boxMeters[4] * 1000, 2),
                Math.Round(boxMeters[5] * 1000, 2)
            };
        }

        private static void ApplyAssemblyBBoxFromAsmPointsMm(
            AssemblyComponentPointCloud cloud,
            List<double[]> asmPointsMm)
        {
            if (asmPointsMm == null || asmPointsMm.Count == 0)
            {
                return;
            }

            cloud.AssemblyBBoxMin = new double[3];
            cloud.AssemblyBBoxMax = new double[3];
            for (int i = 0; i < 3; i++)
            {
                cloud.AssemblyBBoxMin[i] = Math.Round(asmPointsMm.Min(p => p[i]), 2);
                cloud.AssemblyBBoxMax[i] = Math.Round(asmPointsMm.Max(p => p[i]), 2);
            }
        }

        private static double[][] MakeBoxCornersMeters(double[] box)
        {
            return new[]
            {
                new[] { box[0], box[1], box[2] },
                new[] { box[3], box[1], box[2] },
                new[] { box[0], box[4], box[2] },
                new[] { box[3], box[4], box[2] },
                new[] { box[0], box[1], box[5] },
                new[] { box[3], box[1], box[5] },
                new[] { box[0], box[4], box[5] },
                new[] { box[3], box[4], box[5] },
            };
        }

        private static List<double[]> TransformBoxCornersToAssemblyMm(
            double[] partBoxMeters,
            IReadOnlyList<Component2> transformChain,
            MathUtility? mathUtil)
        {
            var asmPoints = new List<double[]>(8);
            foreach (double[] c in MakeBoxCornersMeters(partBoxMeters))
            {
                double[]? pt = TransformPartPointToAssembly(c[0], c[1], c[2], transformChain, mathUtil);
                if (pt != null)
                {
                    asmPoints.Add(pt);
                }
            }
            return asmPoints;
        }

        private static List<double[]> SampleFacePointCloud(
            Face2 face,
            Component2 comp,
            IReadOnlyList<Component2> transformChain,
            MathUtility? mathUtil)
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

                int grid = Math.Max(2, FaceGridSize);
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

                        double[]? asmPt = TransformPartPointToAssembly(eval[0], eval[1], eval[2], transformChain, mathUtil);
                        if (asmPt != null)
                        {
                            points.Add(asmPt);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPointCloudSampler.SampleFacePointCloud: {ex.Message}");
            }

            return points;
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
                Debug.WriteLine($"AssemblyPointCloudSampler.TryResolveLightweightComponent: {ex.Message}");
            }
        }

        // ResolveAllLightweightComponents / CollectAllComponents 已重构：
        // ResolveLightweightSubAssemblies 仅解析子装配体；零件级按需解析。
        // CollectAllPartComponents 收集所有零件。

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

        private static double[]? TransformPartPointToAssembly(
            double x,
            double y,
            double z,
            IReadOnlyList<Component2>? transformChain,
            MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                Debug.WriteLine($"[TransformPartPointToAssembly] mathUtil is null, returning raw coordinates");
                return new[] { Math.Round(x * 1000, 2), Math.Round(y * 1000, 2), Math.Round(z * 1000, 2) };
            }

            try
            {
                MathPoint? mp = mathUtil.CreatePoint(new[] { x, y, z }) as MathPoint;
                if (mp == null)
                {
                    return null;
                }

                MathTransform? lastXform = null;
                if (transformChain != null)
                {
                    // Transform2 is relative to the component's immediate parent.
                    // A part point starts in the leaf component, so apply the chain
                    // from the part upward to the top-level assembly.
                    for (int i = transformChain.Count - 1; i >= 0; i--)
                    {
                        Component2 chainComponent = transformChain[i];
                        MathTransform? xform = chainComponent.Transform2 as MathTransform;
                        if (xform == null)
                        {
                            Debug.WriteLine($"[TransformPartPointToAssembly] Transform2 is null for component {chainComponent.Name2}");
                            continue;
                        }

                        mp = mp.MultiplyTransform(xform) as MathPoint;
                        lastXform = xform;
                    }
                }

                double[] data = (double[])mp.ArrayData;
                if (data == null || data.Length < 3)
                {
                    return null;
                }

                Component2? comp = transformChain?.Count > 0 ? transformChain[transformChain.Count - 1] : null;
                string compKey = $"{comp?.Name2?.Trim() ?? "?"}|{comp?.GetPathName()?.Trim() ?? "?"}";
                if (!_coordDebugPrintedComponents.Contains(compKey))
                {
                    _coordDebugPrintedComponents.Add(compKey);
                    double[]? xformData = lastXform?.ArrayData as double[];
                    string xformStr;
                    if (xformData == null || xformData.Length < 16)
                    {
                        xformStr = "N/A";
                    }
                    else
                    {
                        xformStr = $"{xformData[0]:F2},{xformData[1]:F2},{xformData[2]:F2},{xformData[3]:F2},{xformData[4]:F2},{xformData[5]:F2},{xformData[6]:F2},{xformData[7]:F2},{xformData[8]:F2}|T=[{xformData[9]*1000:F2},{xformData[10]*1000:F2},{xformData[11]*1000:F2}] mm|{xformData[12]:F2},{xformData[13]:F2},{xformData[14]:F2},{xformData[15]:F2}";
                    }
                    int depth = transformChain?.Count ?? 0;
                    Console.WriteLine($"[PointCloudCoord] Transform for {compKey}: depth={depth}, input=[{x * 1000:F2},{y * 1000:F2},{z * 1000:F2}] mm, output=[{data[0] * 1000:F2},{data[1] * 1000:F2},{data[2] * 1000:F2}] mm, lastMatrix=[{xformStr}]");
                }

                return new[] { Math.Round(data[0] * 1000, 2), Math.Round(data[1] * 1000, 2), Math.Round(data[2] * 1000, 2) };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TransformPartPointToAssembly] Exception: {ex.Message}");
                return new[] { Math.Round(x * 1000, 2), Math.Round(y * 1000, 2), Math.Round(z * 1000, 2) };
            }
        }

        private static double[]? TransformParentPointToRoot(
            double x,
            double y,
            double z,
            IReadOnlyList<Component2> transformChain,
            MathUtility? mathUtil)
        {
            if (transformChain.Count <= 1)
            {
                return new[] { Math.Round(x * 1000, 2), Math.Round(y * 1000, 2), Math.Round(z * 1000, 2) };
            }

            return TransformPartPointToAssembly(
                x,
                y,
                z,
                transformChain.Take(transformChain.Count - 1).ToList(),
                mathUtil);
        }
    }
}
