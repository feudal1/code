using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 采样当前装配体配合实体点云，供 TS 页面着色预览（不改 SolidWorks 显示颜色）。
    /// </summary>
    public static class VisualizeMateFacesService
    {
        public sealed class LoopRow
        {
            public bool IsOuter { get; set; } = true;
            public List<double[]> Points { get; set; } = new List<double[]>();
        }

        public sealed class FaceRow
        {
            public string MateName { get; set; } = "";
            public string MateType { get; set; } = "";
            public string ComponentName { get; set; } = "";
            public string ComponentPath { get; set; } = "";
            public string EntityType { get; set; } = "";
            public string ColorHex { get; set; } = "";
            public int PointCount { get; set; }
            public List<double[]> Points { get; set; } = new List<double[]>();
            public List<double[]> MeshVertices { get; set; } = new List<double[]>();
            public List<int> MeshIndices { get; set; } = new List<int>();
            public List<LoopRow> Loops { get; set; } = new List<LoopRow>();
        }

        public sealed class ComponentCloud
        {
            public string ComponentName { get; set; } = "";
            public string ComponentPath { get; set; } = "";
            /// <summary>供网页 Three.js 直接加载的零件局部坐标 GLB 缓存。</summary>
            public string GlbPath { get; set; } = "";
            public List<double[]> Points { get; set; } = new List<double[]>();
            public List<List<double[]>> BodyPointGroups { get; set; } = new List<List<double[]>>();
            public List<double[]> MeshVertices { get; set; } = new List<double[]>();
            public List<int> MeshIndices { get; set; } = new List<int>();
            public int BodyCount { get; set; }
            public List<string> BodyNames { get; set; } = new List<string>();
            public long SamplingMilliseconds { get; set; }
            public long BodySamplingMilliseconds { get; set; }
            public long SlowestBodyMilliseconds { get; set; }
            public string SlowestBodyName { get; set; } = "";
            public int BodiesWithPoints { get; set; }
            public int BodiesWithoutPoints { get; set; }
            public List<string> BodiesWithoutPointNames { get; set; } = new List<string>();
        }

        public sealed class MatePreview
        {
            public string MateName { get; set; } = "";
            public string MateType { get; set; } = "";
            public List<string> ComponentNames { get; set; } = new List<string>();
            public string HighlightedComponent { get; set; } = "";
            public string ScreenshotPath { get; set; } = "";
        }

        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string DocumentPath { get; set; } = "";
            public string Source { get; set; } = "";
            public string HistoryId { get; set; } = "";
            public string PreviewPng { get; set; } = "";
            public string NativePreviewPng { get; set; } = "";
            public List<MatePreview> MatePreviews { get; set; } = new List<MatePreview>();
            public List<MateFaceVisualHistoryStore.PartPng> PartPngs { get; set; } =
                new List<MateFaceVisualHistoryStore.PartPng>();
            public List<FaceRow> Rows { get; set; } = new List<FaceRow>();
            public List<ComponentCloud> BackgroundClouds { get; set; } = new List<ComponentCloud>();
        }

        private static readonly string[] Palette =
        {
            "#2563eb",
            "#ea580c",
            "#16a34a",
            "#9333ea",
            "#dc2626",
            "#0891b2",
            "#ca8a04",
            "#db2777",
        };

        public static Result TryVisualize(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source = "visualize_mate_faces")
        {
            var result = new Result();
            if (swApp == null || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                result.Message = "请先打开装配体";
                return result;
            }

            string kw = (keyword ?? "").Trim();
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents =
                CollectMateEntities(assemblyModel, kw);
            if (ents.Count == 0)
            {
                result.Message = string.IsNullOrEmpty(kw)
                    ? "当前装配体没有可采样的配合实体"
                    : $"没有找到名称含「{kw}」的配合实体";
                return result;
            }

            return BuildAndSave(swApp, assemblyModel, kw, source, ents);
        }

        /// <summary>
        /// 对即将 AddMate 的实体采样并写入历史（用于错层前核对拟用面）。
        /// </summary>
        public static Result TryVisualizeEntities(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents)
        {
            var result = new Result();
            if (swApp == null || assemblyModel == null || ents == null || ents.Count == 0)
            {
                result.Message = "没有可预览的配合实体";
                return result;
            }

            return BuildAndSave(swApp, assemblyModel, keyword ?? "", source ?? "preview", ents);
        }

        public sealed class PlannedMateVisualResult
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public List<string> PlanLines { get; } = new List<string>();
            public Result? Visual { get; set; }
        }

        /// <summary>一条现有配合映射到目标实例后的完整信息（类型/对齐/反转沿用源配合，可直接 AddMate5）。</summary>
        public sealed class PlannedMateGroup
        {
            public string MateName { get; set; } = "";
            public int MateType { get; set; }
            public int Alignment { get; set; }
            public bool Flipped { get; set; }
            public List<(Component2 Comp, object Reference, int RefType)> Entities { get; } = new();
        }

        /// <summary>
        /// 配合前拟用面预览：取现有配合的引用实体，把零件实例映射到目标实例
        /// （如 11齿26节-21→11齿26节-22、滚筒17→滚筒16），采样「现在补这条配合会用哪些面」。
        /// 不修改任何配合、不插入零件。
        /// </summary>
        public static PlannedMateVisualResult TryVisualizePlannedMates(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            IReadOnlyList<string> mateNames,
            IReadOnlyDictionary<string, string>? replacements,
            string keyword)
        {
            var result = new PlannedMateVisualResult();
            if (!TryResolvePlannedMates(swApp, assemblyModel, mateNames, replacements, result.PlanLines, out List<PlannedMateGroup> groups, out string error))
            {
                result.Message = error;
                return result;
            }

            var mapped = groups
                .SelectMany(g => g.Entities.Select(e => (g.MateName, g.MateType, e.Comp, e.Reference, e.RefType)))
                .ToList();
            result.Visual = TryVisualizeEntities(swApp, assemblyModel, keyword, "planned_mate", mapped);
            result.Success = result.Visual.Success;
            result.Message = $"拟用面 {mapped.Count} 个（{string.Join("；", result.PlanLines.Take(6))}）"
                + (result.Visual.Success ? "" : "；" + result.Visual.Message);
            return result;
        }

        /// <summary>
        /// 把 mateNames 指定的现有配合按 replacements 映射到目标实例，输出可直接
        /// 建配合/采样的 PlannedMateGroup。不修改任何配合、不插入零件。
        /// </summary>
        public static bool TryResolvePlannedMates(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            IReadOnlyList<string> mateNames,
            IReadOnlyDictionary<string, string>? replacements,
            List<string> planLines,
            out List<PlannedMateGroup> groups,
            out string error)
        {
            groups = new List<PlannedMateGroup>();
            error = "";
            if (assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                error = "请先打开装配体";
                return false;
            }

            var byShortName = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            if (assemblyModel is AssemblyDoc assemblyDoc)
            {
                // GetComponents(false) 才包含子装配内层零件（滚筒在 台面-1 子装配里）。
                object? raw = null;
                try { raw = assemblyDoc.GetComponents(false); } catch { raw = null; }
                if (CoerceObjectArray(raw) is object[] comps)
                {
                    foreach (object item in comps)
                    {
                        if (item is Component2 comp)
                        {
                            string key = ShortName(comp);
                            if (key.Length > 0 && !byShortName.ContainsKey(key))
                            {
                                byShortName[key] = comp;
                            }
                        }
                    }
                }
            }

            var wanted = new HashSet<string>(
                (mateNames ?? Array.Empty<string>()).Select(n => n.Trim()).Where(n => n.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            var mateProps = CollectMateProps(assemblyModel);

            var mateGroups = CollectMateEntities(assemblyModel, "")
                .GroupBy(e => e.MateName, StringComparer.OrdinalIgnoreCase)
                .Where(g => wanted.Count == 0 || wanted.Contains(g.Key));
            foreach (var group in mateGroups)
            {
                var planned = new PlannedMateGroup { MateName = group.Key };
                if (mateProps.TryGetValue(group.Key, out (int Type, int Alignment, bool Flipped) props))
                {
                    planned.MateType = props.Type;
                    planned.Alignment = props.Alignment;
                    planned.Flipped = props.Flipped;
                }

                // 第一遍：按 replacements 把每个配合实体映射到目标实例（可带 @同向 / @就近 旗标）。
                var entries = new List<((string MateName, int MateType, Component2 Comp, object Reference, int RefType) Entity, Component2 Dst, object Target, bool Nearest, string Line)>();
                foreach (var entity in group)
                {
                    if (planned.MateType == 0)
                    {
                        planned.MateType = entity.MateType;
                    }

                    string srcShort = ShortName(entity.Comp);
                    string dstName = srcShort;
                    bool oppositeEnd = false;
                    bool twinNear = false;
                    bool nearest = false;
                    if (replacements != null
                        && replacements.TryGetValue(srcShort, out string? replaced)
                        && !string.IsNullOrWhiteSpace(replaced))
                    {
                        // 值支持「组件短名@旗标」：@同向=双塔同向最远端面；@同向近=双塔同向最近端面
                        //（第二塔朝向第一塔的那张）；@就近=贴配对面的就近平行面。
                        string value = replaced.Trim();
                        int at = value.IndexOf('@');
                        if (at >= 0)
                        {
                            string flag = value.Substring(at + 1).Trim();
                            oppositeEnd = flag is "对侧" or "同向" or "第二塔" or "twin" or "opposite" or "oppositeEnd"
                                or "同向近" or "twinNear";
                            twinNear = flag is "同向近" or "twinNear";
                            nearest = flag is "就近" or "nearest";
                            value = value.Substring(0, at).Trim();
                        }
                        dstName = value;
                    }

                    if (string.Equals(dstName, srcShort, StringComparison.OrdinalIgnoreCase) && !oppositeEnd && !nearest)
                    {
                        entries.Add((entity, entity.Comp, entity.Reference, false, $"{MateTypeName(entity.MateType)} {entity.MateName}: {srcShort}（不变）"));
                        continue;
                    }

                    if (!byShortName.TryGetValue(dstName, out Component2? dst) || dst == null)
                    {
                        planLines.Add($"{MateTypeName(entity.MateType)} {entity.MateName}: 找不到目标组件「{dstName}」，跳过");
                        continue;
                    }

                    object? targetEntity = null;
                    try { targetEntity = dst.GetCorresponding(entity.Reference); }
                    catch { targetEntity = null; }
                    if (targetEntity == null)
                    {
                        planLines.Add($"{MateTypeName(entity.MateType)} {entity.MateName}: {srcShort} → {dstName} 实体映射失败，跳过");
                        continue;
                    }

                    if (oppositeEnd && targetEntity is Face2 mappedFace)
                    {
                        Face2? twin = FindTwinTowerFace(dst, mappedFace, twinNear, out double twinDistanceMm, out bool sameFacing);
                        if (twin != null)
                        {
                            targetEntity = twin;
                            string nearLabel = twinNear ? "同向最近" : "同向最远";
                            entries.Add((entity, dst, twin, false, $"{MateTypeName(entity.MateType)} {entity.MateName}: {srcShort} → {dstName}（双塔{(sameFacing ? nearLabel : "反向")}端面，轴向 {twinDistanceMm:F1}mm）"));
                            continue;
                        }

                        planLines.Add($"{MateTypeName(entity.MateType)} {entity.MateName}: {srcShort} → {dstName}（未找到双塔另一端面，回退同侧面）");
                    }

                    entries.Add((entity, dst, targetEntity, nearest, $"{MateTypeName(entity.MateType)} {entity.MateName}: {srcShort} → {dstName}"));
                }

                // 第二遍（可选旗标 @就近）：把面换成「与同配合另一张目标面平行、面积与原映射面
                // 相当、平面距离最近」的替代面。注意比较前都要变换到装配坐标系——不同零件的
                // 三角网各自在零件局部坐标里，直接点积没有意义。
                for (int i = 0; i < entries.Count; i++)
                {
                    if (!entries[i].Nearest || entries[i].Target is not Face2 areaRefFace)
                    {
                        continue;
                    }

                    var planeRef = entries
                        .Where((e, j) => j != i && !e.Nearest && e.Target is Face2)
                        .Select(e => (Comp: e.Dst, Face: (Face2)e.Target))
                        .FirstOrDefault();
                    if (planeRef.Face == null)
                    {
                        continue;
                    }

                    if (PickNearestParallelFace(swApp, entries[i].Dst, planeRef.Comp, planeRef.Face, areaRefFace, out double gapMm) is Face2 nearestFace)
                    {
                        entries[i] = (entries[i].Entity, entries[i].Dst, nearestFace, false,
                            $"{entries[i].Line}（就近平行面，距端面 {gapMm:F1}mm）");
                    }
                }

                foreach (var entry in entries)
                {
                    planLines.Add(entry.Line);
                    planned.Entities.Add((entry.Dst, entry.Target, entry.Entity.RefType));
                }

                if (planned.Entities.Count > 0)
                {
                    groups.Add(planned);
                }
            }

            if (groups.Count == 0)
            {
                error = wanted.Count == 0
                    ? "当前装配体没有可采样的配合实体"
                    : $"没有找到名称为 {string.Join("、", wanted)} 的配合实体";
                return false;
            }

            return true;
        }

        /// <summary>特征树里每条配合的 类型/对齐/反转，AddMate5 时沿用源配合。</summary>
        private static Dictionary<string, (int Type, int Alignment, bool Flipped)> CollectMateProps(ModelDoc2 assemblyDoc)
        {
            var props = new Dictionary<string, (int Type, int Alignment, bool Flipped)>(StringComparer.OrdinalIgnoreCase);
            void Walk(Feature? feat)
            {
                while (feat != null)
                {
                    try
                    {
                        if (feat.GetSpecificFeature2() is Mate2 mate)
                        {
                            string name = feat.Name?.Trim() ?? "";
                            if (name.Length > 0 && !props.ContainsKey(name))
                            {
                                int type = 0, alignment = 0;
                                bool flipped = false;
                                try { type = mate.Type; } catch { }
                                try { alignment = mate.Alignment; } catch { }
                                try { flipped = mate.Flipped; } catch { }
                                props[name] = (type, alignment, flipped);
                            }
                        }
                    }
                    catch { }

                    Feature? sub = null;
                    try { sub = feat.GetFirstSubFeature() as Feature; } catch { sub = null; }
                    Walk(sub);
                    Feature? next = null;
                    try { next = feat.GetNextFeature() as Feature; } catch { next = null; }
                    feat = next;
                }
            }

            try { Walk(assemblyDoc.FirstFeature() as Feature); } catch { }
            return props;
        }

        /// <summary>用三角网拟合平面面片：返回单位法线（指向面外）、重心、面积（米制）。</summary>
        private static bool TryFacePlane(Face2 face, out double[] normal, out double[] centroid, out double area)
        {
            normal = new[] { 0.0, 0.0, 1.0 };
            centroid = new[] { 0.0, 0.0, 0.0 };
            area = 0;
            var verts = new List<double[]>();
            var idx = new List<int>();
            SampleFaceTessellationLocal(face, verts, idx, 150);
            if (verts.Count < 3 || idx.Count < 9)
            {
                return false;
            }

            foreach (double[] v in verts)
            {
                for (int i = 0; i < 3; i++) centroid[i] += v[i] / verts.Count;
            }

            double best = 0;
            int triCount = idx.Count / 3;
            for (int t = 0; t < triCount; t++)
            {
                double[] va = verts[idx[t * 3]];
                double[] vb = verts[idx[t * 3 + 1]];
                double[] vc = verts[idx[t * 3 + 2]];
                double ux = vb[0] - va[0], uy = vb[1] - va[1], uz = vb[2] - va[2];
                double wx = vc[0] - va[0], wy = vc[1] - va[1], wz = vc[2] - va[2];
                double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                area += len / 2;
                if (len > best)
                {
                    best = len;
                    normal = new[] { nx / len, ny / len, nz / len };
                }
            }

            if (best <= 0)
            {
                return false;
            }

            // 面上所有点到拟合平面的距离都应接近 0（平面面片）；曲面（圆柱/齿面）直接排除。
            const double planarTol = 1e-4; // 0.1mm
            foreach (double[] v in verts)
            {
                double d = (v[0] - centroid[0]) * normal[0] + (v[1] - centroid[1]) * normal[1] + (v[2] - centroid[2]) * normal[2];
                if (Math.Abs(d) > planarTol)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 双塔滚筒配第二层链轮：在平行、面积相近的平面端面里，优先取与参考面同方向的候选
        ///（nearMode=true 取最近=第二塔朝向第一塔的那张；false 取最远），没有同向候选时退回全部平行面。
        /// </summary>
        private static Face2? FindTwinTowerFace(Component2 dst, Face2 referenceFace, bool nearMode, out double distanceMm, out bool sameFacing)
        {
            distanceMm = 0;
            sameFacing = false;
            if (!TryFacePlane(referenceFace, out double[] nRef, out double[] cRef, out double areaRef))
            {
                return null;
            }

            Face2? bestSame = null;
            double bestSameDist = nearMode ? double.MaxValue : 0;
            Face2? bestAny = null;
            double bestAnyDist = nearMode ? double.MaxValue : 0;
            foreach (Face2 face in EnumerateComponentFaces(dst))
            {
                if (!TryFacePlane(face, out double[] n, out double[] c, out double area))
                {
                    continue;
                }

                double dot = n[0] * nRef[0] + n[1] * nRef[1] + n[2] * nRef[2];
                if (Math.Abs(dot) < 0.99)
                {
                    continue;
                }

                if (area < areaRef * 0.35 || area > areaRef * 2.8)
                {
                    continue;
                }

                double d = (c[0] - cRef[0]) * nRef[0] + (c[1] - cRef[1]) * nRef[1] + (c[2] - cRef[2]) * nRef[2];
                if (Math.Abs(d) < 1.5e-3) // 参考面自身（<1.5mm 视为同平面）
                {
                    continue;
                }

                bool better = nearMode
                    ? Math.Abs(d) < bestAnyDist
                    : Math.Abs(d) > bestAnyDist;
                if (better)
                {
                    bestAnyDist = Math.Abs(d);
                    bestAny = face;
                }

                bool betterSame = dot > 0
                    && (nearMode ? Math.Abs(d) < bestSameDist : Math.Abs(d) > bestSameDist);
                if (betterSame)
                {
                    bestSameDist = Math.Abs(d);
                    bestSame = face;
                }
            }

            if (bestSame != null)
            {
                distanceMm = bestSameDist * 1000;
                sameFacing = true;
                return bestSame;
            }

            if (bestAny != null)
            {
                distanceMm = bestAnyDist * 1000;
                sameFacing = false;
                return bestAny;
            }

            return null;
        }

        /// <summary>
        /// （旗标 @就近）把拓扑映射面换成与端面平行、面积相当、平面距离最近的替代面。
        /// 不同零件的三角网各在零件局部坐标里，法向/重心先经 GetTotalTransform 变换到装配坐标再比较。
        /// </summary>
        private static Face2? PickNearestParallelFace(
            SldWorks swApp,
            Component2 dst,
            Component2 planeRefComp,
            Face2 planeRefFace,
            Face2 areaRefFace,
            out double gapMm)
        {
            gapMm = 0;
            MathUtility? mathUtil = null;
            try { mathUtil = swApp?.GetMathUtility() as MathUtility; } catch { mathUtil = null; }
            if (!TryFacePlaneInAssembly(planeRefComp, planeRefFace, mathUtil, out double[] nRef, out double[] cRef, out _)
                || !TryFacePlaneInAssembly(dst, areaRefFace, mathUtil, out _, out _, out double areaRef))
            {
                return null;
            }

            Face2? best = null;
            double bestPlaneDist = double.MaxValue;
            double bestCentroidDist = double.MaxValue;
            foreach (Face2 face in EnumerateComponentFaces(dst))
            {
                if (!TryFacePlaneInAssembly(dst, face, mathUtil, out double[] n, out double[] c, out double area))
                {
                    continue;
                }

                double dot = n[0] * nRef[0] + n[1] * nRef[1] + n[2] * nRef[2];
                if (Math.Abs(dot) < 0.99)
                {
                    continue;
                }

                if (area < areaRef * 0.35 || area > areaRef * 2.8)
                {
                    continue;
                }

                double dx = c[0] - cRef[0], dy = c[1] - cRef[1], dz = c[2] - cRef[2];
                double planeDist = Math.Abs(dx * nRef[0] + dy * nRef[1] + dz * nRef[2]);
                double centroidDist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (planeDist < bestPlaneDist - 1e-6
                    || (Math.Abs(planeDist - bestPlaneDist) <= 1e-6 && centroidDist < bestCentroidDist))
                {
                    bestPlaneDist = planeDist;
                    bestCentroidDist = centroidDist;
                    best = face;
                }
            }

            if (best != null)
            {
                gapMm = bestPlaneDist * 1000;
            }

            return best;
        }

        /// <summary>TryFacePlane 后把法向/重心变换到根装配坐标（法向用原点差分消平移；长度 mm）。</summary>
        private static bool TryFacePlaneInAssembly(
            Component2 comp,
            Face2 face,
            MathUtility? mathUtil,
            out double[] normal,
            out double[] centroid,
            out double area)
        {
            normal = new[] { 0.0, 0.0, 1.0 };
            centroid = new[] { 0.0, 0.0, 0.0 };
            area = 0;
            if (!TryFacePlane(face, out double[] nLocal, out double[] cLocal, out area) || comp == null)
            {
                return false;
            }

            double[] origin = ToAssemblyMm(0, 0, 0, comp, mathUtil);
            double[] nEnd = ToAssemblyMm(nLocal[0], nLocal[1], nLocal[2], comp, mathUtil);
            normal = new[] { nEnd[0] - origin[0], nEnd[1] - origin[1], nEnd[2] - origin[2] };
            double len = Math.Sqrt(normal[0] * normal[0] + normal[1] * normal[1] + normal[2] * normal[2]);
            if (len < 1e-12)
            {
                return false;
            }

            normal = new[] { normal[0] / len, normal[1] / len, normal[2] / len };
            centroid = ToAssemblyMm(cLocal[0], cLocal[1], cLocal[2], comp, mathUtil);
            return true;
        }

        private static IEnumerable<Face2> EnumerateComponentFaces(Component2 comp)
        {
            var seen = new HashSet<Face2>();
            foreach (int bodyType in new[] { (int)swBodyType_e.swAllBodies, (int)swBodyType_e.swSolidBody })
            {
                object? raw = null;
                try { raw = comp.GetBodies3(bodyType, out _); } catch { raw = null; }
                if (CoerceObjectArray(raw) is not object[] bodies)
                {
                    continue;
                }

                foreach (object item in bodies)
                {
                    if (item is not Body2 body)
                    {
                        continue;
                    }

                    object[]? faces = null;
                    try { faces = body.GetFaces() as object[]; } catch { faces = null; }
                    foreach (object faceObj in faces ?? Array.Empty<object>())
                    {
                        if (faceObj is Face2 face && seen.Add(face))
                        {
                            yield return face;
                        }
                    }
                }
            }
        }

        private static Result BuildAndSave(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword,
            string source,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents)
        {
            var result = new Result();
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            result.DocumentPath = assemblyModel.GetPathName()?.Trim() ?? "";
            result.Source = (source ?? "").Trim();
            var colorByComp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var seenComp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string mateName, int mateType, Component2 comp, object reference, int refType) in ents)
            {
                string shortName = ShortName(comp);
                colorByComp.TryGetValue(shortName, out int colorIdx);
                string hex = Palette[colorIdx % Palette.Length];
                colorByComp[shortName] = colorIdx + 1;
                Face2? face = reference as Face2;
                if (face == null && reference != null)
                {
                    try { face = comp.GetCorresponding(reference) as Face2; } catch { face = null; }
                }

                List<double[]> meshVertices = new List<double[]>();
                List<int> meshIndices = new List<int>();
                List<LoopRow> loops = new List<LoopRow>();
                // GLB 以零件局部坐标显示，覆盖层也必须保持同一坐标系。不能再把
                // 配合面转换到装配坐标，否则同一零件视图会发生整体偏移。
                if (face != null)
                {
                    SampleFaceTessellationLocal(face, meshVertices, meshIndices, 1200);
                    loops = SampleFaceLoopsLocal(face);
                }
                List<double[]> points = meshVertices.Count > 0
                    ? Subsample(meshVertices, 480)
                    : new List<double[]>();

                result.Rows.Add(new FaceRow
                {
                    MateName = mateName,
                    MateType = MateTypeName(mateType),
                    ComponentName = shortName,
                    ComponentPath = SafePath(comp),
                    EntityType = face != null ? "面" : DescribeEntity(reference, refType),
                    ColorHex = hex,
                    Points = points,
                    PointCount = points.Count,
                    MeshVertices = meshVertices,
                    MeshIndices = meshIndices,
                    Loops = loops
                });

                string key = NameKey(comp);
                if (seenComp.Add(key))
                {
                    // 整件曲面点云既慢又无法可靠复原链节外形；底图改用 SW 原生视图截图。
                }
            }

            result.Success = result.Rows.Count > 0;
            result.Message =
                $"已采样 {result.Rows.Count} 个配合实体、{result.BackgroundClouds.Count} 个零件外形（面片体用三角网格，不改 SW 颜色）";
            string bodySummary = string.Join("；", result.BackgroundClouds
                .Select(c => $"{c.ComponentName}: {c.BodyCount} body [{string.Join(", ", c.BodyNames.Take(6))}]")
                .Take(6));
            if (!string.IsNullOrEmpty(bodySummary))
            {
                result.Message += "；实体枚举 " + bodySummary;
            }
            string timingSummary = string.Join("；", result.BackgroundClouds
                .Select(c => $"{c.ComponentName}: 总{c.SamplingMilliseconds}ms/body {c.BodySamplingMilliseconds}ms/最慢 {c.SlowestBodyMilliseconds}ms {c.SlowestBodyName}")
                .Take(6));
            if (!string.IsNullOrEmpty(timingSummary))
            {
                result.Message += "；采样耗时 " + timingSummary;
            }
            string coverageSummary = string.Join("；", result.BackgroundClouds
                .Select(c => $"{c.ComponentName}: {c.BodiesWithPoints}/{c.BodyCount} body 有点，缺 {c.BodiesWithoutPoints} [{string.Join(", ", c.BodiesWithoutPointNames.Take(4))}]")
                .Take(6));
            if (!string.IsNullOrEmpty(coverageSummary))
            {
                result.Message += "；快速采样覆盖 " + coverageSummary;
            }
            if (!result.Success)
            {
                result.Message = "采样结果为空";
                return result;
            }

            ExportComponentGlbs(swApp, assemblyModel, ents, result);
            // 配合面单独 SaveAs 在某些面片装配中会阻塞 SW；底图先同步返回，
            // 面覆盖层改由后续独立任务生成，避免“采样”按钮卡死。
            // BackgroundClouds 为空时 Message 里没有"；"，IndexOf 会返回 -1，
            // 直接 Substring 会抛 StartIndex 异常导致整个采样失败。
            string detail = result.Message.IndexOf("；", StringComparison.Ordinal) is int keep and >= 0
                ? result.Message.Substring(keep)
                : "";
            result.Message = $"已读取 {result.Rows.Count} 个配合实体、{result.BackgroundClouds.Count} 个 GLB 零件外形" + detail;

            MateFaceVisualHistoryStore.Record? saved =
                MateFaceVisualHistoryStore.TrySave(result, keyword, result.Source);
            if (saved != null)
            {
                result.HistoryId = saved.Id;
                result.PreviewPng = saved.PreviewPng;
                result.PartPngs = saved.PartPngs ?? new List<MateFaceVisualHistoryStore.PartPng>();
                result.Message += $"；已存历史 {saved.Id}（{result.PartPngs.Count} 个零件）";
            }

            return result;
        }

        public static string ProbeFullComponentStl(SldWorks swApp, ModelDoc2 assemblyModel, string keyword)
        {
            if (assemblyModel is not AssemblyDoc) return "请先打开装配体";
            return ProbeFullComponentStl(swApp, assemblyModel, CollectMateEntities(assemblyModel, keyword), keyword);
        }

        /// <summary>独立生成每个配合实体的 SW 原生选中截图；不导出 STL、不扫描 Body。</summary>
        public static Result CaptureMateViews(SldWorks swApp, ModelDoc2 assemblyModel, string keyword)
        {
            var result = new Result { DocumentPath = assemblyModel.GetPathName() ?? "", Source = "mate_face_views" };
            var ents = CollectMateEntities(assemblyModel, keyword ?? "");
            if (ents.Count == 0) { result.Message = "没有找到配合实体"; return result; }
            CaptureSelectedMateFaces(swApp, assemblyModel, ents, result);
            result.Success = result.MatePreviews.Count > 0;
            result.Message = result.Success ? $"已生成 {result.MatePreviews.Count} 张配合面图" : "未能生成配合面图";
            return result;
        }

        private static void ExportComponentGlbs(SldWorks app, ModelDoc2 assembly, List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents, Result result)
        {
            foreach (Component2 comp in ents.Select(e => e.Comp).Where(c => c != null)
                .GroupBy(NameKey).Select(g => g.First()))
            {
                ModelDoc2? part = null; try { part = comp.GetModelDoc2() as ModelDoc2; } catch { }
                if (part == null) continue;
                string sourcePath = SafePath(comp);
                long version = 0; try { if (File.Exists(sourcePath)) version = File.GetLastWriteTimeUtc(sourcePath).Ticks; } catch { }
                // 2025 XR 导出实际仍按 SolidWorks「Use Draco」偏好执行，这里关不掉；
                // 网页端已内置 Draco 解码器可正常渲染。单独的 plain 前缀用于让旧缓存失效。
                string path = Path.Combine(MateFaceVisualHistoryStore.Root,
                    $"glb_plain_{SafeFileName(ShortName(comp))}_{version:x}.glb");
                var timer = Stopwatch.StartNew();
                try
                {
                    Directory.CreateDirectory(MateFaceVisualHistoryStore.Root);
                    if (!File.Exists(path))
                    {
                        int activate = 0;
                        app.ActivateDoc3(part.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activate);
                        int errors = 0, warnings = 0;
                        if (!part.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                            (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings)) continue;
                    }
                    if (File.Exists(path))
                        result.BackgroundClouds.Add(new ComponentCloud { ComponentName = ShortName(comp), ComponentPath = sourcePath, GlbPath = path, SamplingMilliseconds = timer.ElapsedMilliseconds });
                }
                catch { }
            }
            try { int ignored = 0; app.ActivateDoc3(assembly.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ignored); } catch { }
        }

        private static bool TryReadBinaryStl(string path, out List<double[]> vertices, out List<int> indices)
        {
            vertices = new List<double[]>(); indices = new List<int>();
            try
            {
                using var stream = File.OpenRead(path); using var reader = new BinaryReader(stream);
                if (stream.Length < 84) return false; reader.ReadBytes(80); uint triangles = reader.ReadUInt32();
                var map = new Dictionary<string, int>();
                // Canvas 预览不需要 5 万个三角形；否则 JSON 回传会超过 20MB，
                // Electron 会长时间白屏。均匀抽取仍保留整条链的完整外形。
                uint stride = Math.Max(1u, (uint)Math.Ceiling(triangles / 12000d));
                for (uint i = 0; i < triangles; i++)
                {
                    reader.ReadBytes(12);
                    bool keep = i % stride == 0;
                    for (int p = 0; p < 3; p++)
                    {
                        float x = reader.ReadSingle(), y = reader.ReadSingle(), z = reader.ReadSingle();
                        if (!keep) continue;
                        string key = x.ToString("R", CultureInfo.InvariantCulture) + "," + y.ToString("R", CultureInfo.InvariantCulture) + "," + z.ToString("R", CultureInfo.InvariantCulture);
                        if (!map.TryGetValue(key, out int index)) { index = vertices.Count; map[key] = index; vertices.Add(new[] { (double)x, (double)y, (double)z }); }
                        indices.Add(index);
                    }
                    reader.ReadUInt16();
                }
                return indices.Count > 0;
            }
            catch { vertices.Clear(); indices.Clear(); return false; }
        }

        // 性能探针：整件只交给 SW 原生 STL 导出一次。后续正式预览将读取这个三角网格，
        // 不再对 197 个 Body 逐个 COM 采样。
        private static string ProbeFullComponentStl(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents,
            string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return "";
            var target = ents.FirstOrDefault(e => ShortName(e.Comp)
                .IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);
            if (target.Comp == null) return "";
            ModelDoc2? partModel = null;
            try { partModel = target.Comp.GetModelDoc2() as ModelDoc2; } catch { }
            if (partModel == null) return "";

            string outputPath = Path.Combine(MateFaceVisualHistoryStore.Root,
                "mesh_probe_" + DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + ".stl");
            var timer = Stopwatch.StartNew();
            try
            {
                int activateErrors = 0;
                swApp.ActivateDoc3(partModel.GetTitle(), false,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateErrors);
                partModel.ClearSelection2(true);
                int saveErrors = 0, saveWarnings = 0;
                bool saved = partModel.Extension.SaveAs(outputPath,
                    (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    null, ref saveErrors, ref saveWarnings);
                timer.Stop();
                if (!saved || !File.Exists(outputPath))
                    return $"整件 STL 测试失败 {timer.ElapsedMilliseconds}ms（err={saveErrors} warn={saveWarnings}）";
                long bytes = new FileInfo(outputPath).Length;
                uint triangles = ReadBinaryStlTriangleCount(outputPath);
                return $"整件 STL {timer.ElapsedMilliseconds}ms，{bytes / 1024d / 1024d:F1}MB，{triangles:N0} 三角形";
            }
            catch (Exception ex)
            {
                timer.Stop();
                return $"整件 STL 测试异常 {timer.ElapsedMilliseconds}ms：{ex.Message}";
            }
            finally
            {
                try
                {
                    int ignored = 0;
                    swApp.ActivateDoc3(assemblyModel.GetTitle(), false,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref ignored);
                }
                catch { }
            }
        }

        private static uint ReadBinaryStlTriangleCount(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length < 84) return 0;
                stream.Position = 80;
                using var reader = new BinaryReader(stream);
                return reader.ReadUInt32();
            }
            catch { return 0; }
        }

        private static void CaptureSelectedMateFaces(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)> ents,
            Result result)
        {
            try
            {
                AssemblyDoc? assembly = assemblyModel as AssemblyDoc;
                if (assembly == null) return;
                // 原生截图不再切换可见性/外观：这些 UI 状态操作会阻塞面片装配。
                object[] components = Array.Empty<object>();
                foreach (var group in ents.GroupBy(e => new { e.MateName, e.MateType }))
                {
                    List<string> pairNames = group.Select(e => ShortName(e.Comp))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    foreach (var byComponent in group.GroupBy(e => ShortName(e.Comp), StringComparer.OrdinalIgnoreCase))
                    {
                        var first = byComponent.First();
                        var originalVisibility = new List<(Component2 Component, int Visibility)>();
                        Face2? highlightedFace = null;
                        object? originalMaterial = null;
                        bool materialOverridden = false;
                        try
                        {
                            // 必须在装配体上下文选择 MateEntity2.Reference，才能得到 SW 的完整面高亮。
                            // 截图时只显示当前组件，避免其余零件遮住选中的配合面。
                            foreach (object item in components)
                            {
                                if (item is not Component2 component) continue;
                                int visibility = component.Visible;
                                originalVisibility.Add((component, visibility));
                                if (!string.Equals(component.Name2, first.Comp.Name2, StringComparison.OrdinalIgnoreCase))
                                    component.Visible = (int)swComponentVisibilityState_e.swComponentHidden;
                            }
                            assemblyModel.ClearSelection2(true);
                            Entity? entity = first.Reference as Entity;
                            SelectionMgr? selectionManager = null;
                            SelectData? selectionData = null;
                            try
                            {
                                selectionManager = assemblyModel.SelectionManager as SelectionMgr;
                                selectionData = selectionManager?.CreateSelectData();
                                if (selectionData != null) selectionData.Mark = 1;
                            }
                            catch { }
                            if (entity == null || !entity.Select4(false, selectionData)) continue;
                            int selectedType = 0;
                            try
                            {
                                int selectedCount = selectionManager?.GetSelectedObjectCount2(-1) ?? 0;
                                selectedType = selectedCount > 0 ? selectionManager!.GetSelectedObjectType3(selectedCount, -1) : 0;
                            }
                            catch { }
                            // 不把边/点的选择伪装成“配合面预览”。
                            if (selectedType != (int)swSelectType_e.swSelFACES) continue;
                            highlightedFace = null;
                            if (highlightedFace != null)
                            {
                                // 面片模型的默认选择效果仅显示边界；截图期间显式着色，
                                // 让用户能看到“是哪一张面”，随后在 finally 中无损还原。
                                originalMaterial = highlightedFace.MaterialPropertyValues;
                                highlightedFace.SetMaterialPropertyValues2(new double[]
                                {
                                    0.10, 0.75, 1.00, // RGB
                                    0.30, 0.80, 0.30, 0.25, 0.00, 0.10
                                }, 1, null); // swThisConfiguration
                                materialOverridden = true;
                            }
                            assemblyModel.GraphicsRedraw2();
                            string pngPath = Path.Combine(MateFaceVisualHistoryStore.Root, "native_" + Guid.NewGuid().ToString("N") + ".png");
                            CaptureActiveViewService.Result shot = CaptureActiveViewService.TryCapture(swApp, pngPath);
                            if (!shot.Success) continue;
                            result.MatePreviews.Add(new MatePreview
                            {
                                MateName = group.Key.MateName,
                                MateType = MateTypeName(group.Key.MateType),
                                ComponentNames = pairNames,
                                HighlightedComponent = byComponent.Key,
                                ScreenshotPath = shot.ScreenshotPath
                            });
                        }
                        catch
                        {
                            // 选中或截图失败时继续下一个配合实体。
                        }
                        finally
                        {
                            assemblyModel.ClearSelection2(true);
                            if (materialOverridden && highlightedFace != null)
                            {
                                try
                                {
                                    if (originalMaterial == null) highlightedFace.RemoveMaterialProperty2(1, null);
                                    else highlightedFace.SetMaterialPropertyValues2(originalMaterial, 1, null);
                                }
                                catch { }
                            }
                            foreach ((Component2 component, int visibility) in originalVisibility)
                            {
                                try { component.Visible = visibility; } catch { }
                            }
                            try { assemblyModel.GraphicsRedraw2(); } catch { }
                        }
                    }
                }
            }
            catch
            {
                // 截图失败不影响配合面实体读取；保留选中状态给用户核对。
            }
        }

        private static List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)>
            CollectMateEntities(ModelDoc2 assemblyDoc, string keyword)
        {
            var result = new List<(string, int, Component2, object, int)>();
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; } catch { feat = null; }
            while (feat != null)
            {
                CollectMateRecursive(feat, keyword, result);
                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; } catch { next = null; }
                feat = next;
            }

            return result;
        }

        private static void CollectMateRecursive(
            Feature feat,
            string keyword,
            List<(string, int, Component2, object, int)> result)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2 mate)
                {
                    ReadMateEntities(feat, mate, keyword, result);
                }
            }
            catch
            {
                // skip
            }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; } catch { sub = null; }
            while (sub != null)
            {
                CollectMateRecursive(sub, keyword, result);
                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; } catch { next = null; }
                sub = next;
            }
        }

        private static void ReadMateEntities(
            Feature feat,
            Mate2 mate,
            string keyword,
            List<(string, int, Component2, object, int)> result)
        {
            int count;
            try { count = mate.GetMateEntityCount(); } catch { return; }

            var ents = new List<(Component2 Comp, object Reference, int RefType)>();
            bool keywordHit = string.IsNullOrEmpty(keyword);
            for (int i = 0; i < count; i++)
            {
                MateEntity2? entity = null;
                try { entity = mate.MateEntity(i) as MateEntity2; } catch { continue; }
                if (entity == null) continue;
                Component2? comp = null;
                object? reference = null;
                int refType = 0;
                try { comp = entity.ReferenceComponent as Component2; } catch { }
                try { reference = entity.Reference; } catch { }
                try { refType = entity.ReferenceType; } catch { }
                if (comp == null || reference == null) continue;
                string name = comp.Name2?.Trim() ?? "";
                if (!string.IsNullOrEmpty(keyword)
                    && name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    keywordHit = true;
                }

                ents.Add((comp, reference, refType));
            }

            if (!keywordHit || ents.Count == 0)
            {
                return;
            }

            int mateType = 0;
            try { mateType = mate.Type; } catch { }
            string mateName = feat.Name?.Trim() ?? "";
            foreach ((Component2 comp, object reference, int refType) in ents)
            {
                result.Add((mateName, mateType, comp, reference, refType));
            }
        }

        private static List<double[]> SampleEntity(
            object reference,
            Face2? face,
            Component2 comp,
            MathUtility? mathUtil)
        {
            if (face != null)
            {
                return SampleFace(face, comp, mathUtil);
            }

            if (reference is Vertex v)
            {
                if (TryVertexPoint(v, comp, mathUtil, out double[] p))
                {
                    return new List<double[]> { p };
                }
            }

            if (reference is Edge edge)
            {
                return SampleEdge(edge, comp, mathUtil);
            }

            return new List<double[]>();
        }

        private static List<double[]> Subsample(List<double[]> source, int max)
        {
            var points = new List<double[]>();
            if (source == null || source.Count == 0 || max <= 0)
            {
                return points;
            }

            int step = Math.Max(1, source.Count / max);
            for (int i = 0; i < source.Count && points.Count < max; i += step)
            {
                points.Add(source[i]);
            }

            return points;
        }

        private static void SampleFaceTessellation(
            Face2 face,
            Component2 comp,
            MathUtility? mathUtil,
            List<double[]> vertices,
            List<int> indices,
            int maxTris = 220)
        {
            if (maxTris < 4)
            {
                maxTris = 4;
            }

            try
            {
                object? raw;
                try { raw = face.GetTessTriangles(true); }
                catch { raw = face.GetTessTriangles(false); }

                List<double> coords = FlattenNumbers(raw);
                if (coords.Count < 9)
                {
                    return;
                }

                int triCount = coords.Count / 9;
                int stride = triCount > maxTris
                    ? (int)Math.Ceiling(triCount / (double)maxTris)
                    : 1;
                var map = new Dictionary<string, int>();
                for (int t = 0; t < triCount; t += stride)
                {
                    int baseIdx = t * 9;
                    var triVerts = new int[3];
                    for (int k = 0; k < 3; k++)
                    {
                        double[] mm = ToAssemblyMm(
                            coords[baseIdx + k * 3],
                            coords[baseIdx + k * 3 + 1],
                            coords[baseIdx + k * 3 + 2],
                            comp,
                            mathUtil);
                        string key =
                            $"{Math.Round(mm[0], 1)}|{Math.Round(mm[1], 1)}|{Math.Round(mm[2], 1)}";
                        if (!map.TryGetValue(key, out int vi))
                        {
                            vi = vertices.Count;
                            map[key] = vi;
                            vertices.Add(new[]
                            {
                                Math.Round(mm[0], 2),
                                Math.Round(mm[1], 2),
                                Math.Round(mm[2], 2)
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
                }
            }
            catch
            {
                // ignore
            }
        }

        private static List<LoopRow> SampleFaceLoops(Face2 face, Component2 comp, MathUtility? mathUtil)
        {
            var result = new List<LoopRow>();
            try
            {
                object[]? loops = face.GetLoops() as object[];
                if (loops != null)
                {
                    foreach (object loopObj in loops)
                    {
                        if (loopObj is not Loop2 loop)
                        {
                            continue;
                        }

                        bool isOuter = true;
                        try { isOuter = loop.IsOuter(); } catch { }
                        object[]? edges = loop.GetEdges() as object[];
                        var poly = new List<double[]>();
                        if (edges != null)
                        {
                            foreach (object edgeObj in edges)
                            {
                                if (edgeObj is Edge edge)
                                {
                                    AppendPolyline(poly, SampleEdge(edge, comp, mathUtil));
                                }
                            }
                        }

                        if (poly.Count >= 2)
                        {
                            result.Add(new LoopRow { IsOuter = isOuter, Points = poly });
                        }
                    }
                }

                if (result.Count > 0)
                {
                    return result;
                }

                object[]? faceEdges = face.GetEdges() as object[];
                if (faceEdges == null)
                {
                    return result;
                }

                var fallback = new List<double[]>();
                foreach (object edgeObj in faceEdges)
                {
                    if (edgeObj is Edge edge)
                    {
                        AppendPolyline(fallback, SampleEdge(edge, comp, mathUtil));
                    }
                }

                if (fallback.Count >= 2)
                {
                    result.Add(new LoopRow { IsOuter = true, Points = fallback });
                }
            }
            catch
            {
                // ignore
            }

            return result;
        }

        private static void AppendPolyline(List<double[]> poly, List<double[]> pts)
        {
            if (pts == null || pts.Count == 0)
            {
                return;
            }

            if (poly.Count == 0)
            {
                poly.AddRange(pts);
                return;
            }

            double[] last = poly[poly.Count - 1];
            double[] first = pts[0];
            if (Math.Abs(last[0] - first[0]) < 0.15
                && Math.Abs(last[1] - first[1]) < 0.15
                && Math.Abs(last[2] - first[2]) < 0.15)
            {
                poly.AddRange(pts.Skip(1));
            }
            else
            {
                poly.AddRange(pts);
            }
        }

        private static List<double> FlattenNumbers(object? raw)
        {
            var list = new List<double>();
            switch (raw)
            {
                case float[] f:
                    foreach (float v in f) list.Add(v);
                    break;
                case double[] d:
                    foreach (double v in d) list.Add(v);
                    break;
                case object[] arr:
                    foreach (object item in arr)
                    {
                        list.AddRange(FlattenNumbers(item));
                    }

                    break;
                case Array sysArr:
                    for (int i = 0; i < sysArr.Length; i++)
                    {
                        object? item = sysArr.GetValue(i);
                        if (item == null) continue;
                        if (item is float f) list.Add(f);
                        else if (item is double d) list.Add(d);
                        else if (item is int n) list.Add(n);
                        else list.AddRange(FlattenNumbers(item));
                    }

                    break;
            }

            return list;
        }

        private static List<double[]> SampleFace(Face2 face, Component2 comp, MathUtility? mathUtil)
        {
            var points = new List<double[]>();
            try
            {
                double[]? uv = face.GetUVBounds() as double[];
                Surface? surf = face.GetSurface() as Surface;
                if (surf == null || uv == null || uv.Length < 4)
                {
                    return points;
                }

                const int grid = 7;
                for (int iu = 0; iu < grid; iu++)
                {
                    double u = uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                    for (int iv = 0; iv < grid; iv++)
                    {
                        double v = uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                        double[]? eval = surf.Evaluate(u, v, 0, 0) as double[];
                        if (eval == null || eval.Length < 3)
                        {
                            continue;
                        }

                        points.Add(ToAssemblyMm(eval[0], eval[1], eval[2], comp, mathUtil));
                    }
                }
            }
            catch
            {
                // ignore
            }

            return points;
        }

        private static List<double[]> SampleEdge(Edge edge, Component2 comp, MathUtility? mathUtil)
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
                    // 0..1
                }

                const int samples = 10;
                for (int i = 0; i < samples; i++)
                {
                    double t = start + (end - start) * i / (samples - 1);
                    if (curve.Evaluate(t) is not double[] eval || eval.Length < 3)
                    {
                        continue;
                    }

                    points.Add(ToAssemblyMm(eval[0], eval[1], eval[2], comp, mathUtil));
                }
            }
            catch
            {
                // ignore
            }

            return points;
        }

        private static bool TryVertexPoint(Vertex v, Component2 comp, MathUtility? mathUtil, out double[] pt)
        {
            pt = new double[3];
            try
            {
                double[] raw = (double[])v.GetPoint();
                if (raw == null || raw.Length < 3)
                {
                    return false;
                }

                pt = ToAssemblyMm(raw[0], raw[1], raw[2], comp, mathUtil);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double[] ToAssemblyMm(
            double x,
            double y,
            double z,
            Component2? comp,
            MathUtility? mathUtil)
        {
            if (mathUtil == null || comp == null)
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }

            try
            {
                if (mathUtil.CreatePoint(new[] { x, y, z }) is not MathPoint mp)
                {
                    return new[] { x * 1000, y * 1000, z * 1000 };
                }

                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf != null)
                {
                    mp = mp.MultiplyTransform(xf) as MathPoint ?? mp;
                }

                double[] data = (double[])mp.ArrayData;
                return new[] { data[0] * 1000, data[1] * 1000, data[2] * 1000 };
            }
            catch
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }
        }

        private static ComponentCloud SampleComponentBody(Component2 root, MathUtility? mathUtil)
        {
            var cloud = new ComponentCloud();
            var totalWatch = Stopwatch.StartNew();
            var comps = new List<Component2> { root };
            object[]? children = CoerceObjectArray(SafeGet(() => root.GetChildren()));
            if (children != null)
            {
                foreach (object c in children)
                {
                    if (c is Component2 child)
                    {
                        comps.Add(child);
                    }
                }
            }

            // 大型面片组件优先取 SW 已用于显示的组件级三角缓存：一次调用覆盖整件，
            // 比逐个 surface body 取 box/三角面快得多，且轮廓与当前 SW 视图一致。
            List<Body2> rootBodies = CollectBodies(root);
            if (rootBodies.Count >= 20 && TryAppendComponentDisplayMesh(root, mathUtil, cloud))
            {
                return FinishDisplayMeshCloud(cloud, rootBodies, totalWatch);
            }

            foreach (Component2 comp in comps)
            {
                List<Body2> bodies = CollectBodies(comp);
                bool fastSurfaceMode = bodies.Count >= 20;
                foreach (Body2 body in bodies)
                {
                    cloud.BodyCount++;
                    string bodyName;
                    try { bodyName = body.Name?.Trim() ?? ""; } catch { bodyName = ""; }
                    cloud.BodyNames.Add(string.IsNullOrEmpty(bodyName)
                        ? $"<未命名#{cloud.BodyCount}>"
                        : bodyName);
                    var bodyWatch = Stopwatch.StartNew();
                    // body 自己独立采样；不能把全局已写入的三角数传进来，
                    // 否则第一个链节会耗尽后续 196 个面片实体的预算。
                    if (fastSurfaceMode)
                    {
                        int pointStart = cloud.Points.Count;
                        int added = AppendBodyFastPoints(body, comp, mathUtil, cloud);
                        if (added > 0)
                        {
                            cloud.BodyPointGroups.Add(cloud.Points.Skip(pointStart).ToList());
                            cloud.BodiesWithPoints++;
                        }
                        else
                        {
                            cloud.BodiesWithoutPoints++;
                            cloud.BodiesWithoutPointNames.Add(cloud.BodyNames[cloud.BodyNames.Count - 1]);
                        }
                    }
                    else
                    {
                        var bodyCloud = new ComponentCloud();
                        AppendBodyGeometry(body, comp, mathUtil, bodyCloud);
                        AppendCloudLimited(bodyCloud, cloud, 6000);
                    }
                    bodyWatch.Stop();
                    cloud.BodySamplingMilliseconds += bodyWatch.ElapsedMilliseconds;
                    if (bodyWatch.ElapsedMilliseconds > cloud.SlowestBodyMilliseconds)
                    {
                        cloud.SlowestBodyMilliseconds = bodyWatch.ElapsedMilliseconds;
                        cloud.SlowestBodyName = cloud.BodyNames[cloud.BodyNames.Count - 1];
                    }
                    if (cloud.MeshIndices.Count >= 18000)
                    {
                        break;
                    }
                }
            }

            if (cloud.Points.Count == 0 && cloud.MeshVertices.Count > 0)
            {
                cloud.Points = Subsample(cloud.MeshVertices, 480);
            }
            totalWatch.Stop();
            cloud.SamplingMilliseconds = totalWatch.ElapsedMilliseconds;

            return cloud;
        }

        /// <summary>提取 Face2 的零件局部坐标三角网，叠加到同一零件 GLB 上。</summary>
        private static void SampleFaceTessellationLocal(
            Face2 face, List<double[]> vertices, List<int> indices, int maxTris)
        {
            try
            {
                object? raw;
                try { raw = face.GetTessTriangles(true); }
                catch { raw = face.GetTessTriangles(false); }
                List<double> coords = FlattenNumbers(raw);
                int triCount = coords.Count / 9;
                if (triCount == 0) return;
                int stride = Math.Max(1, (int)Math.Ceiling(triCount / (double)Math.Max(4, maxTris)));
                var map = new Dictionary<string, int>();
                for (int t = 0; t < triCount; t += stride)
                {
                    int offset = t * 9;
                    var tri = new int[3];
                    for (int k = 0; k < 3; k++)
                    {
                        // SolidWorks API 几何为米；GLB/glTF 也以米为单位。
                        double x = coords[offset + k * 3], y = coords[offset + k * 3 + 1], z = coords[offset + k * 3 + 2];
                        string key = $"{Math.Round(x, 7)}|{Math.Round(y, 7)}|{Math.Round(z, 7)}";
                        if (!map.TryGetValue(key, out int vi))
                        {
                            vi = vertices.Count; map[key] = vi;
                            vertices.Add(new[] { x, y, z });
                        }
                        tri[k] = vi;
                    }
                    if (tri[0] != tri[1] && tri[1] != tri[2] && tri[0] != tri[2]) indices.AddRange(tri);
                }
            }
            catch { }
        }

        private static List<LoopRow> SampleFaceLoopsLocal(Face2 face)
        {
            // 覆盖网格已经足以精确选择；局部边界采样留空，避免大面片逐边 COM 调用。
            return new List<LoopRow>();
        }

        private static string SafeFileName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            string result = new string((name ?? "part").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
            return string.IsNullOrEmpty(result) ? "part" : result.Length > 64 ? result.Substring(0, 64) : result;
        }

        private static ComponentCloud FinishDisplayMeshCloud(
            ComponentCloud cloud,
            List<Body2> bodies,
            Stopwatch totalWatch)
        {
            cloud.BodyCount = bodies.Count;
            foreach (Body2 body in bodies)
            {
                string bodyName;
                try { bodyName = body.Name?.Trim() ?? ""; } catch { bodyName = ""; }
                cloud.BodyNames.Add(string.IsNullOrEmpty(bodyName)
                    ? $"<未命名#{cloud.BodyNames.Count + 1}>"
                    : bodyName);
            }
            cloud.BodiesWithPoints = bodies.Count;
            totalWatch.Stop();
            cloud.SamplingMilliseconds = totalWatch.ElapsedMilliseconds;
            cloud.BodySamplingMilliseconds = cloud.SamplingMilliseconds;
            return cloud;
        }

        private static bool TryAppendComponentDisplayMesh(
            Component2 comp,
            MathUtility? mathUtil,
            ComponentCloud cloud)
        {
            object? raw = null;
            try { raw = comp.GetTessTriangles(true); }
            catch { return false; }

            List<double> coords = FlattenNumbers(raw);
            if (coords.Count < 9) return false;

            int triCount = coords.Count / 9;
            const int maxTris = 6000;
            int stride = triCount > maxTris
                ? (int)Math.Ceiling(triCount / (double)maxTris)
                : 1;
            var verts = new List<double[]>();
            var indices = new List<int>();
            var map = new Dictionary<string, int>();
            for (int t = 0; t < triCount; t += stride)
            {
                int baseIdx = t * 9;
                int[] tri = new int[3];
                for (int k = 0; k < 3; k++)
                {
                    double[] mm = ToAssemblyMm(
                        coords[baseIdx + k * 3], coords[baseIdx + k * 3 + 1], coords[baseIdx + k * 3 + 2],
                        comp, mathUtil);
                    string key = $"{Math.Round(mm[0], 1)}|{Math.Round(mm[1], 1)}|{Math.Round(mm[2], 1)}";
                    if (!map.TryGetValue(key, out int vi))
                    {
                        vi = verts.Count;
                        map[key] = vi;
                        verts.Add(new[] { Math.Round(mm[0], 2), Math.Round(mm[1], 2), Math.Round(mm[2], 2) });
                    }
                    tri[k] = vi;
                }
                if (tri[0] != tri[1] && tri[1] != tri[2] && tri[0] != tri[2])
                {
                    indices.AddRange(tri);
                }
            }

            if (indices.Count < 3) return false;
            AppendTessellationToCloud(verts, indices, cloud, 480);
            return cloud.MeshIndices.Count >= 3;
        }

        private static void AppendCloudLimited(ComponentCloud source, ComponentCloud target, int maxTriangles)
        {
            int remaining = maxTriangles - target.MeshIndices.Count / 3;
            if (remaining <= 0 || source.MeshIndices.Count < 3 || source.MeshVertices.Count == 0)
            {
                return;
            }

            int takeIndices = Math.Min(source.MeshIndices.Count / 3, remaining) * 3;
            int baseIndex = target.MeshVertices.Count;
            // 每个 body 的三角网索引独立，直接追加顶点并整体平移索引。
            target.MeshVertices.AddRange(source.MeshVertices);
            for (int i = 0; i < takeIndices; i++)
            {
                target.MeshIndices.Add(baseIndex + source.MeshIndices[i]);
            }
            target.Points.AddRange(Subsample(source.MeshVertices, 8));
        }

        private static int AppendBodyFastPoints(Body2 body, Component2 comp, MathUtility? mathUtil, ComponentCloud cloud)
        {
            int before = cloud.Points.Count;
            try
            {
                object[]? vertices = CoerceObjectArray(SafeGet(() => body.GetVertices()));
                if (vertices == null || vertices.Length == 0)
                {
                    // 无显式顶点的曲面：仅尝试首个面的边界，避免对每个导入面片
                    // 遍历所有 edge 造成数十秒的 COM 调用开销。
                    Face2? face = null;
                    try { face = body.GetFirstFace() as Face2; } catch { face = null; }
                    object[]? edges = face == null ? null : CoerceObjectArray(SafeGet(() => face.GetEdges()));
                    if (edges != null)
                    {
                        foreach (object item in edges.Take(12))
                        {
                            if (item is not Edge edge) continue;
                            try
                            {
                                if (edge.GetStartVertex() is Vertex start && TryVertexPoint(start, comp, mathUtil, out double[] sp)) cloud.Points.Add(sp);
                                if (edge.GetEndVertex() is Vertex end && TryVertexPoint(end, comp, mathUtil, out double[] ep)) cloud.Points.Add(ep);
                                if (cloud.Points.Count == before)
                                {
                                    cloud.Points.AddRange(Subsample(SampleEdge(edge, comp, mathUtil), 4));
                                }
                            }
                            catch { }
                        }
                    }
                    // 某些导入的 sheet body 既不返回顶点、面，也不返回可评估边界。
                    // GetBodyBox 是内核直接提供的轻量查询，用 8 个角点确保每个实体都
                    // 对总轮廓有贡献；仅用于快速预览，不替代精细三角网格。
                    if (cloud.Points.Count == before)
                    {
                        double[]? box = SafeGet(() => body.GetBodyBox()) as double[];
                        if (box != null && box.Length >= 6)
                        {
                            for (int xi = 0; xi < 2; xi++)
                            for (int yi = 0; yi < 2; yi++)
                            for (int zi = 0; zi < 2; zi++)
                            {
                                cloud.Points.Add(ToAssemblyMm(
                                    box[xi == 0 ? 0 : 3],
                                    box[yi == 0 ? 1 : 4],
                                    box[zi == 0 ? 2 : 5], comp, mathUtil));
                            }
                        }
                    }
                    return cloud.Points.Count - before;
                }
                int step = Math.Max(1, vertices.Length / 8);
                for (int i = 0; i < vertices.Length; i += step)
                {
                    if (vertices[i] is Vertex vertex
                        && TryVertexPoint(vertex, comp, mathUtil, out double[] point))
                    {
                        cloud.Points.Add(point);
                    }
                }
            }
            catch
            {
                // 单个异常 body 不影响整条链的定位轮廓。
            }
            return cloud.Points.Count - before;
        }

        private static object? SafeGet(Func<object?> getter)
        {
            try { return getter(); }
            catch { return null; }
        }

        private static object[]? CoerceObjectArray(object? raw)
        {
            if (raw == null)
            {
                return null;
            }

            if (raw is object[] arr)
            {
                return arr;
            }

            if (raw is Array sysArr)
            {
                var list = new object[sysArr.Length];
                for (int i = 0; i < sysArr.Length; i++)
                {
                    list[i] = sysArr.GetValue(i)!;
                }

                return list;
            }

            return new[] { raw };
        }

        private static List<Body2> CollectBodies(Component2 comp)
        {
            var bodies = new List<Body2>();
            var bodyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void TryAddRaw(object? raw)
            {
                object[]? items = CoerceObjectArray(raw);
                if (items == null)
                {
                    return;
                }

                foreach (object item in items)
                {
                    if (item is not Body2 body)
                    {
                        continue;
                    }

                    string key;
                    try { key = body.Name?.Trim() ?? ""; } catch { key = ""; }
                    if (string.IsNullOrEmpty(key))
                    {
                        key = "ref:" + bodies.Count.ToString(CultureInfo.InvariantCulture);
                    }
                    if (!bodyKeys.Add(key))
                    {
                        continue;
                    }

                    bodies.Add(body);
                }
            }

            void TryAdd(int bodyType)
            {
                object? raw = null;
                try { raw = comp.GetBodies3(bodyType, out _); }
                catch { raw = null; }
                TryAddRaw(raw);
            }

            try
            {
                if (comp.GetModelDoc2() is PartDoc part)
                {
                    // 汇总 SLDPRT 内所有面片实体；链条会拆成数百个 body，不能拿到第一个就返回。
                    TryAddRaw(part.GetBodies2((int)swBodyType_e.swAllBodies, false));
                    TryAddRaw(part.GetBodies2((int)swBodyType_e.swSolidBody, false));
                    TryAddRaw(part.GetBodies2((int)swBodyType_e.swSheetBody, false));
                }
            }
            catch
            {
                // ignore
            }

            // 继续合并装配上下文；有些图形体只在这里暴露子 body。
            TryAdd((int)swBodyType_e.swAllBodies);
            TryAdd((int)swBodyType_e.swSolidBody);
            TryAdd((int)swBodyType_e.swSheetBody);
            TryAdd(4); // swGeneralBody（部分 interop 无此枚举名）

            return bodies;
        }

        private static IEnumerable<Face2> EnumerateBodyFaces(Body2 body)
        {
            object[]? faces = CoerceObjectArray(SafeGet(() => body.GetFaces()));
            if (faces != null && faces.Length > 0)
            {
                foreach (object fObj in faces)
                {
                    if (fObj is Face2 face)
                    {
                        yield return face;
                    }
                }

                yield break;
            }

            Face2? cursor = null;
            try { cursor = body.GetFirstFace() as Face2; }
            catch { cursor = null; }

            int guard = 0;
            while (cursor != null && guard++ < 20000)
            {
                yield return cursor;
                Face2? next = null;
                try { next = cursor.GetNextFace() as Face2; }
                catch { next = null; }
                cursor = next;
            }
        }

        private static void AppendTessellationToCloud(
            List<double[]> verts,
            List<int> idx,
            ComponentCloud cloud,
            int pointBudget)
        {
            if (verts.Count == 0 || idx.Count < 3)
            {
                return;
            }

            int baseIndex = cloud.MeshVertices.Count;
            cloud.MeshVertices.AddRange(verts);
            foreach (int i in idx)
            {
                cloud.MeshIndices.Add(baseIndex + i);
            }

            cloud.Points.AddRange(Subsample(verts, pointBudget));
        }

        private static void AppendBodyGeometry(
            Body2 body,
            Component2 comp,
            MathUtility? mathUtil,
            ComponentCloud cloud)
        {
            // 对大型面片优先取 body 级显示三角网：一次 COM 调用即可得到完整轮廓。
            // 不要逐 face 取网格，链条这样的多面片件会显著卡住 SW 主线程。
            int meshCountBefore = cloud.MeshVertices.Count;
            TryAppendBodyTessellation(body, comp, mathUtil, cloud);
            if (cloud.MeshVertices.Count > meshCountBefore)
            {
                return;
            }

            List<Face2> faces = EnumerateBodyFaces(body).ToList();
            if (faces.Count > 0)
            {
                // body 网格不可用时的保守回退，防止异常面片无限占用 SW 主线程。
                const int maxTrianglesPerComponent = 600;
                int faceStep = Math.Max(1, faces.Count / Math.Max(1, maxTrianglesPerComponent / 4));
                for (int i = 0; i < faces.Count; i += faceStep)
                {
                    int remainingTris = (maxTrianglesPerComponent - cloud.MeshIndices.Count) / 3;
                    if (remainingTris < 4)
                    {
                        return;
                    }

                    int remainingFaces = Math.Max(1, (faces.Count - i + faceStep - 1) / faceStep);
                    int perFace = Math.Min(32, Math.Max(4, remainingTris / remainingFaces));
                    var verts = new List<double[]>();
                    var idx = new List<int>();
                    SampleFaceTessellation(faces[i], comp, mathUtil, verts, idx, perFace);
                    AppendTessellationToCloud(verts, idx, cloud, 8);
                }

                if (cloud.MeshVertices.Count > 0)
                {
                    return;
                }
            }

            object[]? vertsObj = CoerceObjectArray(SafeGet(() => body.GetVertices()));
            if (vertsObj == null)
            {
                return;
            }

            int step = vertsObj.Length > 400 ? Math.Max(1, vertsObj.Length / 400) : 1;
            for (int i = 0; i < vertsObj.Length; i += step)
            {
                if (vertsObj[i] is not Vertex v)
                {
                    continue;
                }

                if (TryVertexPoint(v, comp, mathUtil, out double[] p))
                {
                    cloud.Points.Add(p);
                }
            }
        }

        private static void TryAppendBodyTessellation(
            Body2 body,
            Component2 comp,
            MathUtility? mathUtil,
            ComponentCloud cloud)
        {
            object? raw = null;
            try
            {
                dynamic d = body;
                try { raw = d.GetTessTriangles(false); }
                catch { raw = d.GetTessTriangles(true); }
            }
            catch
            {
                raw = null;
            }

            List<double> coords = FlattenNumbers(raw);
            if (coords.Count < 9)
            {
                return;
            }

            int triCount = coords.Count / 9;
            const int maxTris = 3000;
            int stride = triCount > maxTris
                ? (int)Math.Ceiling(triCount / (double)maxTris)
                : 1;
            var verts = new List<double[]>();
            var idx = new List<int>();
            var map = new Dictionary<string, int>();
            for (int t = 0; t < triCount; t += stride)
            {
                int baseIdx = t * 9;
                var triVerts = new int[3];
                for (int k = 0; k < 3; k++)
                {
                    double[] mm = ToAssemblyMm(
                        coords[baseIdx + k * 3],
                        coords[baseIdx + k * 3 + 1],
                        coords[baseIdx + k * 3 + 2],
                        comp,
                        mathUtil);
                    string key =
                        $"{Math.Round(mm[0], 1)}|{Math.Round(mm[1], 1)}|{Math.Round(mm[2], 1)}";
                    if (!map.TryGetValue(key, out int vi))
                    {
                        vi = verts.Count;
                        map[key] = vi;
                        verts.Add(new[]
                        {
                            Math.Round(mm[0], 2),
                            Math.Round(mm[1], 2),
                            Math.Round(mm[2], 2)
                        });
                    }

                    triVerts[k] = vi;
                }

                if (triVerts[0] == triVerts[1] || triVerts[1] == triVerts[2] || triVerts[0] == triVerts[2])
                {
                    continue;
                }

                idx.Add(triVerts[0]);
                idx.Add(triVerts[1]);
                idx.Add(triVerts[2]);
            }

            AppendTessellationToCloud(verts, idx, cloud, 480);
        }

        private static string NameKey(Component2 comp)
        {
            try
            {
                string n = comp.Name2?.Trim() ?? "";
                if (n.Length > 0) return n;
            }
            catch { }

            try { return "id:" + comp.GetID(); } catch { return ""; }
        }

        private static string DescribeEntity(object reference, int refType)
        {
            if (reference is Face2) return "面";
            if (reference is Edge) return "边";
            if (reference is Vertex) return "顶点";
            try
            {
                return ((swSelectType_e)refType).ToString();
            }
            catch
            {
                return "实体";
            }
        }

        private static string MateTypeName(int mateType)
        {
            try
            {
                return ((swMateType_e)mateType).ToString().Replace("swMate", "");
            }
            catch
            {
                return mateType.ToString(CultureInfo.InvariantCulture);
            }
        }

        private static string ShortName(Component2 comp)
        {
            string n = comp.Name2?.Trim() ?? "";
            int slash = n.LastIndexOf('/');
            return slash >= 0 && slash < n.Length - 1 ? n.Substring(slash + 1) : n;
        }

        private static string SafePath(Component2 comp)
        {
            try { return comp.GetPathName()?.Trim() ?? ""; } catch { return ""; }
        }
    }
}
