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
            var totalSw = Stopwatch.StartNew();
            long topologyMs = 0;
            long faceMs = 0;
            long bboxMs = 0;
            string slowestName = "";
            long slowestMs = 0;

            bool prevCmdInProgress = false;
            try
            {
                prevCmdInProgress = swApp.CommandInProgress;
                swApp.CommandInProgress = true;
            }
            catch { /* 旧版 API */ }

            try
            {
                // 沿 GetChildren 遇轻化子装配再解析即可，不必先 GetComponents(true) 全树展开。
                var collectSw = Stopwatch.StartNew();
                var allComponents = new List<ComponentTraversal>();
                CollectAllPartComponents(asmDoc, allComponents);
                collectSw.Stop();

                int totalParts = allComponents.Count;
                int relevantFull = 0;
                int irrelevantBBox = 0;

                foreach (ComponentTraversal traversal in allComponents)
                {
                    var oneSw = Stopwatch.StartNew();
                    Component2 comp = traversal.Component;
                    IReadOnlyList<Component2> transformChain = traversal.TransformChain;
                    if (IsFullySuppressed(comp)) continue;

                    string compPath = SafeComponentPath(comp);
                    string compName = comp.Name2?.Trim() ?? "";

                    bool mateMatched = IsComponentAnnotated(compPath, compName, pathSet, nameSet);
                    bool topologyRegistered = false;
                    string functionalType = "";
                    if (!string.IsNullOrEmpty(compPath))
                    {
                        var topoSw = Stopwatch.StartNew();
                        topologyRegistered = MateAnnotationTopologyPart.TryGetFunctionallyRegisteredPartInfo(
                            compPath, out RegisteredTopologyPartInfo topoInfo);
                        topologyMs += topoSw.ElapsedMilliseconds;
                        if (topologyRegistered)
                            functionalType = topoInfo.FunctionalComponentType?.Trim() ?? "";
                    }

                    bool isRelevant = mateMatched || !string.IsNullOrEmpty(functionalType);
                    TryResolveLightweightComponent(comp);

                    MathTransform? cachedXform = GetComponentTotalTransform(transformChain);

                    AssemblyComponentPointCloud cloud;
                    if (isRelevant)
                    {
                        ModelDoc2? partDoc = SafeGetModelDoc(comp);
                        if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                            continue;
                        var faceSw = Stopwatch.StartNew();
                        cloud = SampleComponentPointCloud(partDoc, cachedXform, mathUtil);
                        faceMs += faceSw.ElapsedMilliseconds;
                    }
                    else
                    {
                        var boxSw = Stopwatch.StartNew();
                        cloud = SampleComponentBoundingBox(comp, transformChain, cachedXform, mathUtil);
                        bboxMs += boxSw.ElapsedMilliseconds;
                    }

                    if (cloud.Points.Count == 0) continue;

                    if (isRelevant) relevantFull++; else irrelevantBBox++;

                    cloud.ComponentName = compName;
                    cloud.ComponentPath = compPath;
                    cloud.IsAnnotated = mateMatched;
                    cloud.TopologyRegistered = topologyRegistered;
                    cloud.FunctionalComponentType = functionalType;
                    result.Add(cloud);

                    oneSw.Stop();
                    if (oneSw.ElapsedMilliseconds > slowestMs)
                    {
                        slowestMs = oneSw.ElapsedMilliseconds;
                        slowestName = compName;
                    }
                }

                totalSw.Stop();
                LastTimingText =
                    $"收集{collectSw.ElapsedMilliseconds}ms 拓扑库{topologyMs}ms 面采样{faceMs}ms({relevantFull}件) 包围盒{bboxMs}ms({irrelevantBBox}件) 合计{totalSw.ElapsedMilliseconds}ms" +
                    (string.IsNullOrEmpty(slowestName) ? "" : $" 最慢{slowestMs}ms={slowestName}");
                Console.WriteLine($"[PointCloudSampler] {LastTimingText}；输出 {result.Count}/{totalParts} 零件");

                if (result.Count == 0)
                {
                    errorMessage = totalParts == 0
                        ? "装配体无组件"
                        : $"未能采样到任何零件点云（共 {totalParts} 零件）";
                }

                return result;
            }
            finally
            {
                try { swApp.CommandInProgress = prevCmdInProgress; } catch { /* ignore */ }
            }
        }

        public static string LastTimingText { get; private set; } = "";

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
        /// 从根装配顶层实例沿 <c>GetChildren</c> 往下走，始终用装配树里的 Component2
        ///（可用 GetTotalTransform 变到根坐标）。
        /// 不要对子装配体文档再 GetComponents：那是子装配自己的实例，会和根树重复，
        /// 而且变换停在子装配原点，点云叠出鬼影。
        /// 根上 GetComponents(true) 进不了未完全展开的轻化子装配，只靠它会只剩顶层零件。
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
            List<ComponentTraversal> result)
        {
            try
            {
                object[]? top = asmDoc.GetComponents(false) as object[];
                if (top == null) return;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (object obj in top)
                {
                    if (obj is Component2 comp)
                        CollectPartComponentRecursive(comp, result, seen, 0);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CollectAllPartComponents: {ex.Message}");
            }
        }

        private static void CollectPartComponentRecursive(
            Component2 comp,
            List<ComponentTraversal> result,
            HashSet<string> seen,
            int depth)
        {
            if (comp == null || depth > 64) return;
            try
            {
                if (IsFullySuppressed(comp)) return;

                TryResolveLightweightComponent(comp);

                if (IsAssemblyInstance(comp))
                {
                    object[]? children = null;
                    try
                    {
                        children = comp.GetChildren() as object[];
                    }
                    catch
                    {
                        children = null;
                    }

                    if (children == null || children.Length == 0)
                    {
                        TryResolveLightweightComponent(comp);
                        try
                        {
                            children = comp.GetChildren() as object[];
                        }
                        catch
                        {
                            children = null;
                        }
                    }

                    if (children == null) return;
                    foreach (object childObj in children)
                    {
                        if (childObj is Component2 child)
                            CollectPartComponentRecursive(child, result, seen, depth + 1);
                    }
                    return;
                }

                string key = comp.Name2?.Trim() ?? "";
                if (string.IsNullOrEmpty(key))
                    key = $"{SafeComponentPath(comp)}\0{seen.Count}";
                if (!seen.Add(key)) return;

                result.Add(new ComponentTraversal(comp, BuildRootTransformChain(comp)));
            }
            catch
            {
                /* ignore one bad component */
            }
        }

        private static bool IsAssemblyInstance(Component2 comp)
        {
            string path = SafeComponentPath(comp);
            if (IsSubAssemblyPath(path)) return true;
            try
            {
                ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
                if (md != null)
                    return md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            }
            catch
            {
                /* path already checked */
            }
            return false;
        }

        private static bool IsFullySuppressed(Component2 comp)
        {
            try
            {
                int state = comp.GetSuppression();
                if (state == (int)swComponentSuppressionState_e.swComponentLightweight
                    || state == (int)swComponentSuppressionState_e.swComponentFullyResolved)
                {
                    return false;
                }
            }
            catch
            {
                /* fall through */
            }

            try
            {
                return comp.IsSuppressed();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>叶零件 → 根装配：GetParent 链，根侧在前、零件在后。</summary>
        private static List<Component2> BuildRootTransformChain(Component2 leaf)
        {
            var stack = new List<Component2>();
            Component2? cur = leaf;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                stack.Add(cur);
                try
                {
                    cur = cur.GetParent() as Component2;
                }
                catch
                {
                    break;
                }
            }
            stack.Reverse();
            return stack;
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
            MathTransform? cachedXform,
            MathUtility? mathUtil)
        {
            var cloud = new AssemblyComponentPointCloud();
            PartDoc part = (PartDoc)partDoc;
            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodies == null)
            {
                return cloud;
            }

            var localPoints = new List<double[]>();
            bool reachedMax = false;
            foreach (object bodyObj in bodies)
            {
                if (reachedMax) break;
                if (bodyObj is not Body2 body) continue;
                object[]? faces = body.GetFaces() as object[];
                if (faces == null) continue;
                foreach (object fObj in faces)
                {
                    if (fObj is not Face2 face) continue;
                    SampleFaceLocalPoints(face, localPoints, MaxPointsPerComponent);
                    if (localPoints.Count >= MaxPointsPerComponent)
                    {
                        if (localPoints.Count > MaxPointsPerComponent)
                            localPoints.RemoveRange(MaxPointsPerComponent, localPoints.Count - MaxPointsPerComponent);
                        reachedMax = true;
                        break;
                    }
                }
            }

            ApplyPartLocalBBoxFromLocalMeters(cloud, localPoints);
            var asmPoints = new List<double[]>(localPoints.Count);
            foreach (double[] p in localPoints)
            {
                double[]? asm = TransformLocalMetersToAssemblyMm(p[0], p[1], p[2], cachedXform, mathUtil);
                if (asm != null) asmPoints.Add(asm);
            }
            cloud.Points = asmPoints;
            ApplyAssemblyBBoxFromAsmPointsMm(cloud, asmPoints);
            return cloud;
        }

        /// <summary>
        /// 不相关零件：零件本地包围盒 8 角点 × 叶组件 GetTotalTransform，与面采样同一套根装配坐标。
        /// 不要用 Component2.GetBox 再乘父变换——GetBox 是父装配 AABB，嵌套件会停在子装配坐标系里。
        /// </summary>
        private static AssemblyComponentPointCloud SampleComponentBoundingBox(
            Component2 comp,
            IReadOnlyList<Component2> transformChain,
            MathTransform? cachedXform,
            MathUtility? mathUtil)
        {
            var cloud = new AssemblyComponentPointCloud();
            try
            {
                ModelDoc2? modelDoc = SafeGetModelDoc(comp);
                if (modelDoc != null
                    && modelDoc.GetType() == (int)swDocumentTypes_e.swDocPART
                    && PartDimensionHelper.TryGetPartLocalBoxMeters((PartDoc)modelDoc, out double[] partBox))
                {
                    ApplyPartLocalBBoxMm(cloud, partBox);
                    var asmPoints = new List<double[]>(8);
                    foreach (double[] c in MakeBoxCornersMeters(partBox))
                    {
                        double[]? pt = TransformLocalMetersToAssemblyMm(c[0], c[1], c[2], cachedXform, mathUtil);
                        if (pt != null) asmPoints.Add(pt);
                    }
                    cloud.Points = asmPoints;
                    ApplyAssemblyBBoxFromAsmPointsMm(cloud, asmPoints);
                    return cloud;
                }

                // 无 PartDoc 时：根装配树取出的 GetBox 按活动装配（根）AABB 使用，不再乘父变换。
                object boxObj = comp.GetBox(false, false);
                if (boxObj is double[] rootBox && rootBox.Length >= 6)
                {
                    MathTransform? parentXform = null;
                    if (transformChain != null && transformChain.Count > 1)
                    {
                        try
                        {
                            parentXform = transformChain[transformChain.Count - 2].GetTotalTransform(false) as MathTransform;
                        }
                        catch { parentXform = null; }
                    }
                    var asmPoints = new List<double[]>(8);
                    foreach (double[] c in MakeBoxCornersMeters(rootBox))
                    {
                        double[]? pt = TransformLocalMetersToAssemblyMm(c[0], c[1], c[2], parentXform, mathUtil);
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

        private static void ApplyPartLocalBBoxFromLocalMeters(AssemblyComponentPointCloud cloud, List<double[]> localMeters)
        {
            if (localMeters == null || localMeters.Count == 0) return;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            foreach (double[] p in localMeters)
            {
                if (p == null || p.Length < 3) continue;
                minX = Math.Min(minX, p[0]); minY = Math.Min(minY, p[1]); minZ = Math.Min(minZ, p[2]);
                maxX = Math.Max(maxX, p[0]); maxY = Math.Max(maxY, p[1]); maxZ = Math.Max(maxZ, p[2]);
            }
            if (minX == double.MaxValue) return;
            ApplyPartLocalBBoxMm(cloud, new[] { minX, minY, minZ, maxX, maxY, maxZ });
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

        private static void SampleFaceLocalPoints(Face2 face, List<double[]> localMeters, int maxPoints)
        {
            try
            {
                double[] uv = (double[])face.GetUVBounds();
                if (uv == null || uv.Length < 4) return;
                Surface surf = (Surface)face.GetSurface();
                if (surf == null) return;
                int grid = Math.Max(2, FaceGridSize);
                for (int iu = 0; iu < grid; iu++)
                {
                    double u = grid == 1 ? uv[0] : uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        if (localMeters.Count >= maxPoints) return;
                        double v = grid == 1 ? uv[2] : uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                        double[] eval = (double[])surf.Evaluate(u, v, 0, 0);
                        if (eval == null || eval.Length < 3) continue;
                        localMeters.Add(new[] { eval[0], eval[1], eval[2] });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPointCloudSampler.SampleFaceLocalPoints: {ex.Message}");
            }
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
                return comp.GetModelDoc2() as ModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        private static MathTransform? GetComponentTotalTransform(IReadOnlyList<Component2>? chain)
        {
            if (chain == null || chain.Count == 0) return null;
            Component2 leaf = chain[chain.Count - 1];
            try
            {
                return leaf.GetTotalTransform(false) as MathTransform;
            }
            catch
            {
                return null;
            }
        }

        private static double[]? TransformLocalMetersToAssemblyMm(
            double x,
            double y,
            double z,
            MathTransform? cachedXform,
            MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                return new[] { Math.Round(x * 1000, 2), Math.Round(y * 1000, 2), Math.Round(z * 1000, 2) };
            }

            try
            {
                MathPoint? mp = mathUtil.CreatePoint(new[] { x, y, z }) as MathPoint;
                if (mp == null) return null;
                if (cachedXform != null)
                {
                    mp = mp.MultiplyTransform(cachedXform) as MathPoint;
                    if (mp == null) return null;
                }
                double[] data = (double[])mp.ArrayData;
                if (data == null || data.Length < 3) return null;
                return new[] { Math.Round(data[0] * 1000, 2), Math.Round(data[1] * 1000, 2), Math.Round(data[2] * 1000, 2) };
            }
            catch
            {
                return new[] { Math.Round(x * 1000, 2), Math.Round(y * 1000, 2), Math.Round(z * 1000, 2) };
            }
        }
    }
}
