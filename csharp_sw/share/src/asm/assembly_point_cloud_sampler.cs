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
    }

    /// <summary>为配合标注页预览：采样装配体各零件组件在装配坐标下的点云。</summary>
    public static class AssemblyPointCloudSampler
    {
        private const int FaceGridSize = 3;
        private const int MaxPointsPerComponent = 480;
        /// <summary>不相关零件仅采样包围盒角点（8 点），显示为灰色。</summary>
        private const int BBoxMaxPoints = 8;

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

            var allComponents = new List<Component2>();
            CollectAllPartComponents(asmDoc, allComponents);

            int totalParts = allComponents.Count;
            int relevantFull = 0;
            int irrelevantBBox = 0;

            foreach (Component2 comp in allComponents)
            {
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

                // 仅相关零件需要解析轻化并取几何；不相关零件直接用 GetBox（不需解析）
                if (isRelevant)
                {
                    TryResolveLightweightComponent(comp);
                }

                // 相关零件：全量面采样；不相关零件：仅包围盒角点（快速，无需 ModelDoc）
                List<double[]> points;
                if (isRelevant)
                {
                    ModelDoc2? partDoc = SafeGetModelDoc(comp);
                    if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        continue;
                    points = SampleComponentPointCloud(partDoc, comp, mathUtil);
                }
                else
                {
                    points = SampleComponentBoundingBox(comp);
                }

                if (points.Count == 0) continue;

                if (isRelevant) relevantFull++; else irrelevantBBox++;

                result.Add(new AssemblyComponentPointCloud
                {
                    ComponentName = compName,
                    ComponentPath = compPath,
                    Points = points,
                    IsAnnotated = mateMatched,
                    TopologyRegistered = topologyRegistered,
                    FunctionalComponentType = functionalType
                });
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
        private static void CollectAllPartComponents(AssemblyDoc asmDoc, List<Component2> result)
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
                        ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
                        if (md == null) continue;
                        if (md.GetType() == (int)swDocumentTypes_e.swDocPART)
                            result.Add(comp);
                        else if (md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                            CollectAllPartComponents((AssemblyDoc)md, result);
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

        private static List<double[]> SampleComponentPointCloud(
            ModelDoc2 partDoc,
            Component2 comp,
            MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            PartDoc part = (PartDoc)partDoc;
            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodies == null)
            {
                return points;
            }

            foreach (object bodyObj in bodies)
            {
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

                    points.AddRange(SampleFacePointCloud(face, comp, mathUtil));
                    if (points.Count >= MaxPointsPerComponent)
                    {
                        return points.Take(MaxPointsPerComponent).ToList();
                    }
                }
            }

            return points;
        }

        /// <summary>
        /// 仅采样零件第一个实体包围盒的 8 个角点（快速，用于不相关零件灰色显示）。
        /// </summary>
        private static List<double[]> SampleComponentBoundingBox(Component2 comp)
        {
            var points = new List<double[]>();
            try
            {
                // 使用 Component2.GetBox 获取装配坐标下的包围盒（返回 double[6]: Xmin,Ymin,Zmin,Xmax,Ymax,Zmax，单位米）
                object boxObj = comp.GetBox(false, false);
                if (boxObj is double[] box && box.Length >= 6)
                {
                    double xmin = box[0] * 1000, ymin = box[1] * 1000, zmin = box[2] * 1000;
                    double xmax = box[3] * 1000, ymax = box[4] * 1000, zmax = box[5] * 1000;

                    double[][] corners = new[]
                    {
                        new[] { xmin, ymin, zmin },
                        new[] { xmax, ymin, zmin },
                        new[] { xmin, ymax, zmin },
                        new[] { xmax, ymax, zmin },
                        new[] { xmin, ymin, zmax },
                        new[] { xmax, ymin, zmax },
                        new[] { xmin, ymax, zmax },
                        new[] { xmax, ymax, zmax },
                    };

                    foreach (var c in corners)
                    {
                        points.Add(new[] { Math.Round(c[0], 3), Math.Round(c[1], 3), Math.Round(c[2], 3) });
                        if (points.Count >= BBoxMaxPoints) break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPointCloudSampler.SampleComponentBoundingBox: {ex.Message}");
            }
            return points;
        }

        private static List<double[]> SampleFacePointCloud(
            Face2 face,
            Component2 comp,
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
            Component2? comp,
            MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                Debug.WriteLine($"[TransformPartPointToAssembly] mathUtil is null, returning raw coordinates");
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
                    else
                    {
                        Debug.WriteLine($"[TransformPartPointToAssembly] Transform2 is null for component {comp.Name2}");
                    }
                }

                double[] data = (double[])mp.ArrayData;
                if (data == null || data.Length < 3)
                {
                    return null;
                }

                return new[] { Math.Round(data[0] * 1000, 3), Math.Round(data[1] * 1000, 3), Math.Round(data[2] * 1000, 3) };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TransformPartPointToAssembly] Exception: {ex.Message}");
                return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
            }
        }
    }
}
