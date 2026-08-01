using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 配合模板与拓扑库已注册零件的关联：采集时写入注册信息，重建时按功能构件类型匹配组件。
    /// </summary>
    public static class MateAnnotationTopologyPart
    {
        /// <summary>远程拓扑库查询很慢；按路径缓存注册信息，避免每个配合实体重复打网。</summary>
        private static readonly ConcurrentDictionary<string, RegisteredTopologyPartInfo?> RegisteredPartInfoCache =
            new ConcurrentDictionary<string, RegisteredTopologyPartInfo?>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, List<(string PartName, string FilePath)>> FunctionalTypePathsCache =
            new ConcurrentDictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);

        public static void ClearRegistrationCaches()
        {
            RegisteredPartInfoCache.Clear();
            FunctionalTypePathsCache.Clear();
        }

        public static string NormalizePathKey(string path)
        {
            string normalized = TopologyDatabase.NormalizeTopologyFilePath(path);
            if (string.IsNullOrEmpty(normalized))
            {
                return "";
            }

            return normalized.Trim().ToLowerInvariant();
        }

        public static bool PathsEquivalent(string? pathA, string? pathB)
        {
            return TopologyDatabase.TopologyPathsEquivalent(pathA, pathB);
        }

        public static void EnrichSnapshotFromTopologyDb(AssemblyMateAnnotationSnapshot? snapshot)
        {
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
                    EnrichEntityFromTopologyDb(ent);
                }
            }
        }

        public static void EnrichEntityFromTopologyDb(MateEntityGeometryRecord ent)
        {
            if (ent == null)
            {
                return;
            }

            string path = ent.ComponentPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                ent.TopologyRegistered = false;
                return;
            }

            if (!TryGetRegisteredPartInfo(path, out RegisteredTopologyPartInfo info))
            {
                ent.TopologyRegistered = false;
                return;
            }

            ent.TopologyRegistered = true;
            if (!string.IsNullOrWhiteSpace(info.FunctionalComponentType))
            {
                ent.PartCategoryType = info.FunctionalComponentType;
            }

            if (ent.BboxLengthMm <= 0 && info.BboxLengthMm > 0)
            {
                ent.BboxLengthMm = info.BboxLengthMm;
                ent.BboxWidthMm = info.BboxWidthMm;
                ent.BboxHeightMm = info.BboxHeightMm;
            }
        }

        public static string ResolveTargetFunctionalType(MateEntityGeometryRecord ent)
        {
            if (ent == null)
            {
                return "";
            }

            string category = ent.PartCategoryType?.Trim() ?? "";
            if (!string.IsNullOrEmpty(category))
            {
                return category;
            }

            string path = ent.ComponentPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }

            return TryGetRegisteredPartInfo(path, out RegisteredTopologyPartInfo info)
                ? info.FunctionalComponentType?.Trim() ?? ""
                : "";
        }

        public static Component2? ResolveRegisteredComponent(
            List<Component2> components,
            MateEntityGeometryRecord ent,
            out string detail)
        {
            detail = "";
            if (ent == null)
            {
                detail = "实体记录为空";
                return null;
            }

            List<Component2> candidates = FilterCandidateComponents(components, ent, out string filterDetail);
            if (candidates.Count == 0)
            {
                detail = filterDetail;
                return null;
            }

            if (candidates.Count == 1)
            {
                detail = filterDetail;
                return candidates[0];
            }

            // 同名多实例：按特征树路径上的实例号对齐（如 前后支撑-2/方管-4 → 目标 -2/-4），
            // 避免两个相同子装配体被配到同一实例上。
            Component2? byInstance = PickByInstancePath(candidates, ent.ComponentName, out string instDetail);
            if (byInstance != null)
            {
                detail = $"{filterDetail} · {instDetail}";
                return byInstance;
            }

            if (ent.BboxLengthMm > 0)
            {
                Component2? byBbox = PickByBbox(candidates, ent.BboxLengthMm, ent.BboxWidthMm, ent.BboxHeightMm);
                if (byBbox != null)
                {
                    detail = $"{filterDetail} · 包围盒匹配";
                    return byBbox;
                }
            }

            detail = $"{filterDetail}，有 {candidates.Count} 个候选，将用点云/拓扑消歧";
            return null;
        }

        /// <summary>
        /// 重建时零件候选：优先拓扑库功能构件；否则用名称去英文/数字后的中文核心匹配。
        /// </summary>
        public static List<Component2> FilterCandidateComponents(
            IEnumerable<Component2> components,
            MateEntityGeometryRecord ent,
            out string detail)
        {
            detail = "";
            if (ent == null || components == null)
            {
                detail = "实体记录为空";
                return new List<Component2>();
            }

            string targetCategory = ResolveTargetFunctionalType(ent);
            if (!string.IsNullOrWhiteSpace(targetCategory))
            {
                List<Component2> byFunc = FilterByRegisteredFunctionalType(components, targetCategory);
                if (byFunc.Count > 0)
                {
                    detail = $"功能构件={targetCategory}";
                    return byFunc;
                }
            }

            return FilterByNormalizedComponentName(components, ent, out detail);
        }

        /// <summary>名称去掉 ASCII 字母、数字与标点后，按中文核心匹配装配体零件。</summary>
        public static List<Component2> FilterByNormalizedComponentName(
            IEnumerable<Component2> components,
            MateEntityGeometryRecord ent,
            out string detail)
        {
            detail = "";
            var result = new List<Component2>();
            if (ent == null || components == null)
            {
                detail = "实体记录为空";
                return result;
            }

            string sourceCore = NormalizePartNameCore(ent.ComponentName);
            if (string.IsNullOrEmpty(sourceCore))
            {
                string path = ent.ComponentPath?.Trim() ?? "";
                if (!string.IsNullOrEmpty(path))
                {
                    sourceCore = NormalizePartNameCore(Path.GetFileNameWithoutExtension(path));
                }
            }

            if (string.IsNullOrEmpty(sourceCore))
            {
                detail = "无可用零件名用于名称匹配（且未绑定功能构件）";
                return result;
            }

            const double threshold = 0.75;
            var scored = new List<(Component2 Comp, double Score)>();
            // 必须按特征树实例路径去重，不能按文件路径——同文件多实例（两个前后支撑）否则只剩一个。
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Component2 comp in components)
            {
                if (comp == null)
                {
                    continue;
                }

                string treePath = GetComponentTreePath(comp);
                string key = !string.IsNullOrEmpty(treePath)
                    ? treePath
                    : (comp.Name2?.Trim() ?? "");
                if (string.IsNullOrEmpty(key) || !seenKeys.Add(key))
                {
                    continue;
                }

                string compPath = SafeComponentPath(comp);
                string nameCore = NormalizePartNameCore(comp.Name2);
                string treeLeafCore = NormalizePartNameCore(GetPathLeaf(treePath));
                string pathCore = string.IsNullOrEmpty(compPath)
                    ? ""
                    : NormalizePartNameCore(Path.GetFileNameWithoutExtension(compPath));
                double score = Math.Max(
                    PaintedPartVectorDatabase.LiteralNameSimilarity(sourceCore, nameCore),
                    Math.Max(
                        PaintedPartVectorDatabase.LiteralNameSimilarity(sourceCore, treeLeafCore),
                        PaintedPartVectorDatabase.LiteralNameSimilarity(sourceCore, pathCore)));
                if (score >= threshold)
                {
                    scored.Add((comp, score));
                }
            }

            if (scored.Count == 0)
            {
                detail = $"名称核心「{sourceCore}」未匹配到装配体零件";
                return result;
            }

            double best = scored.Max(s => s.Score);
            foreach ((Component2 Comp, double Score) row in scored
                .Where(s => s.Score >= best - 1e-9)
                .OrderByDescending(s => s.Score))
            {
                result.Add(row.Comp);
            }

            detail = Math.Abs(best - 1.0) < 1e-9
                ? $"名称核心={sourceCore}"
                : $"名称核心={sourceCore}（相似度 {best:F2}）";
            return result;
        }

        /// <summary>去掉英文、数字、标点，保留中文核心（如「597.5装配中间方管-1」→「装配中间方管」）。</summary>
        public static string NormalizePartNameCore(string? rawName)
        {
            string leaf = rawName?.Trim() ?? "";
            if (leaf.Length == 0)
            {
                return "";
            }

            int slash = leaf.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < leaf.Length)
            {
                leaf = leaf.Substring(slash + 1).Trim();
            }

            int lt = leaf.IndexOf('<');
            if (lt > 0)
            {
                leaf = leaf.Substring(0, lt).Trim();
            }

            return PaintedPartVectorStore.NormalizeEmbeddingText(leaf);
        }

        public static List<Component2> FilterByRegisteredFunctionalType(
            IEnumerable<Component2> components,
            string targetCategory)
        {
            var result = new List<Component2>();
            if (components == null || string.IsNullOrWhiteSpace(targetCategory))
            {
                return result;
            }

            string target = targetCategory.Trim();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(Component2 comp)
            {
                string treePath = GetComponentTreePath(comp);
                string key = !string.IsNullOrEmpty(treePath)
                    ? treePath
                    : (comp.Name2?.Trim() ?? "");
                if (string.IsNullOrEmpty(key) || !seenKeys.Add(key))
                {
                    return;
                }

                result.Add(comp);
            }

            // 先按功能类型一次拉注册路径列表（有缓存），再与装配组件求交，避免对每个组件打远程库
            HashSet<string> registeredPathKeys = GetRegisteredPathKeysForFunctionalType(target);
            foreach (Component2 comp in components)
            {
                string compPath = SafeComponentPath(comp);
                if (string.IsNullOrEmpty(compPath))
                {
                    continue;
                }

                string key = NormalizePathKey(compPath);
                if (registeredPathKeys.Count > 0 && registeredPathKeys.Contains(key))
                {
                    TryAdd(comp);
                    continue;
                }

                // 列表未命中时再查单件缓存（兼容路径规范化差异）
                if (TryGetRegisteredPartInfo(compPath, out RegisteredTopologyPartInfo info))
                {
                    string functional = info.FunctionalComponentType?.Trim() ?? "";
                    if (string.Equals(functional, target, StringComparison.OrdinalIgnoreCase))
                    {
                        TryAdd(comp);
                    }
                }
            }

            return result;
        }

        private static HashSet<string> GetRegisteredPathKeysForFunctionalType(string functionalType)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string target = functionalType?.Trim() ?? "";
            if (string.IsNullOrEmpty(target))
            {
                return keys;
            }

            try
            {
                List<(string PartName, string FilePath)> rows = FunctionalTypePathsCache.GetOrAdd(
                    target,
                    type =>
                    {
                        TopologyLabeler.Initialize();
                        TopologyDatabase? db = TopologyLabeler.GetDatabase();
                        if (db == null)
                        {
                            return new List<(string, string)>();
                        }

                        return db.ListPartFilesByFunctionalComponent(type)
                            ?? new List<(string, string)>();
                    });

                foreach ((string _, string registeredPath) in rows)
                {
                    string key = NormalizePathKey(registeredPath);
                    if (!string.IsNullOrEmpty(key))
                    {
                        keys.Add(key);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationTopologyPart.GetRegisteredPathKeysForFunctionalType: {ex.Message}");
            }

            return keys;
        }

        /// <summary>点云预览：按模板实体的功能构件类型，收集当前装配体中已注册的同类零件（不看源模板零件文件名）。</summary>
        public static void CollectPreviewMatchedComponents(
            List<Component2> components,
            IEnumerable<MateEntityGeometryRecord> entities,
            Action<Component2> onMatch)
        {
            if (components == null || entities == null || onMatch == null)
            {
                return;
            }

            foreach (MateEntityGeometryRecord ent in entities)
            {
                if (ent == null)
                {
                    continue;
                }

                EnrichEntityFromTopologyDb(ent);

                string targetCategory = ResolveTargetFunctionalType(ent);
                if (string.IsNullOrWhiteSpace(targetCategory))
                {
                    continue;
                }

                foreach (Component2 comp in FilterByRegisteredFunctionalType(components, targetCategory))
                {
                    onMatch(comp);
                }
            }
        }

        /// <summary>零件在拓扑库中且已绑定功能构件类型（配合模板白点预览用）。</summary>
        public static bool TryGetFunctionallyRegisteredPartInfo(string partPath, out RegisteredTopologyPartInfo info)
        {
            if (!TryGetRegisteredPartInfo(partPath, out info))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(info.FunctionalComponentType))
            {
                info = new RegisteredTopologyPartInfo();
                return false;
            }

            return true;
        }

        public static bool TryGetRegisteredPartInfo(string partPath, out RegisteredTopologyPartInfo info)
        {
            info = new RegisteredTopologyPartInfo();
            string path = partPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            string cacheKey = NormalizePathKey(path);
            if (string.IsNullOrEmpty(cacheKey))
            {
                cacheKey = path;
            }

            if (RegisteredPartInfoCache.TryGetValue(cacheKey, out RegisteredTopologyPartInfo? cached))
            {
                if (cached == null || !cached.IsRegistered)
                {
                    return false;
                }

                info = CloneRegisteredInfo(cached);
                return true;
            }

            try
            {
                TopologyLabeler.Initialize();
                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
                    RegisteredPartInfoCache[cacheKey] = null;
                    return false;
                }

                string partName = Path.GetFileNameWithoutExtension(path);
                int? partId = db.TryGetPartIdByPathFlexible(path);
                if (partId == null)
                {
                    partId = db.TryGetPartIdByNameAndPath(partName, path);
                }

                if (partId == null)
                {
                    partId = db.TryGetPartIdByNameAndPath(Path.GetFileName(path), path);
                }

                if (partId == null)
                {
                    RegisteredPartInfoCache[cacheKey] = null;
                    return false;
                }

                var loaded = new RegisteredTopologyPartInfo
                {
                    IsRegistered = true,
                    PartPath = path,
                    PartName = partName,
                    FunctionalComponentType = db.TryGetUserFunctionalComponentType(partName, path) ?? "",
                    BaseProfileType = db.TryGetUserBaseProfileType(partName, path) ?? "",
                    BodyCount = db.TryCountBodiesForPart(partId.Value)
                };
                RegisteredPartInfoCache[cacheKey] = loaded;
                info = CloneRegisteredInfo(loaded);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationTopologyPart.TryGetRegisteredPartInfo: {ex.Message}");
                return false;
            }
        }

        private static RegisteredTopologyPartInfo CloneRegisteredInfo(RegisteredTopologyPartInfo src)
        {
            return new RegisteredTopologyPartInfo
            {
                IsRegistered = src.IsRegistered,
                PartPath = src.PartPath,
                PartName = src.PartName,
                FunctionalComponentType = src.FunctionalComponentType,
                BaseProfileType = src.BaseProfileType,
                BodyCount = src.BodyCount,
                BboxLengthMm = src.BboxLengthMm,
                BboxWidthMm = src.BboxWidthMm,
                BboxHeightMm = src.BboxHeightMm
            };
        }

        private static Component2? PickByBbox(
            List<Component2> candidates,
            double lengthMm,
            double widthMm,
            double heightMm)
        {
            Component2? best = null;
            double bestScore = double.MaxValue;
            foreach (Component2 comp in candidates)
            {
                ModelDoc2? partDoc = SafeGetModelDoc(comp);
                if (partDoc == null || !TryGetPartBoxMm(partDoc, out double l, out double w, out double h))
                {
                    continue;
                }

                double score = Math.Abs(l - lengthMm) + Math.Abs(w - widthMm) + Math.Abs(h - heightMm);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = comp;
                }
            }

            const double toleranceMm = 2.0;
            return bestScore <= toleranceMm ? best : null;
        }

        private static bool TryGetPartBoxMm(ModelDoc2 partDoc, out double lengthMm, out double widthMm, out double heightMm)
        {
            lengthMm = widthMm = heightMm = 0;
            if (partDoc is not PartDoc part)
            {
                return false;
            }

            try
            {
                object? boxObj = part.GetPartBox(true);
                if (boxObj is not double[] box || box.Length < 6)
                {
                    return false;
                }

                double dx = Math.Abs(box[3] - box[0]) * 1000.0;
                double dy = Math.Abs(box[4] - box[1]) * 1000.0;
                double dz = Math.Abs(box[5] - box[2]) * 1000.0;
                double[] dims = new[] { dx, dy, dz }.OrderByDescending(v => v).ToArray();
                lengthMm = dims[0];
                widthMm = dims[1];
                heightMm = dims[2];
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 特征树完整实例路径（父/子 Name2），用于区分同文件多开实例。
        /// 例：600无动力前后支撑h750-2/镜向40x60x588方管4-顶升-4
        /// </summary>
        public static string GetComponentTreePath(Component2? comp)
        {
            if (comp == null)
            {
                return "";
            }

            var segments = new List<string>();
            Component2? cursor = comp;
            int guard = 0;
            while (cursor != null && guard++ < 32)
            {
                string name = cursor.Name2?.Trim() ?? "";
                if (!string.IsNullOrEmpty(name))
                {
                    segments.Add(name);
                }

                Component2? parent = null;
                try { parent = cursor.GetParent() as Component2; }
                catch { parent = null; }
                cursor = parent;
            }

            segments.Reverse();
            return string.Join("/", segments);
        }

        public static string GetPathLeaf(string? treePath)
        {
            string path = treePath?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }

            int slash = path.LastIndexOf('/');
            return slash >= 0 && slash + 1 < path.Length
                ? path.Substring(slash + 1).Trim()
                : path;
        }

        /// <summary>从「xxx-2」或「asm-2/part-4」末段提取实例号；没有则 0。</summary>
        public static int ExtractTrailingInstanceIndex(string? nameOrPath)
        {
            string leaf = GetPathLeaf(nameOrPath);
            if (string.IsNullOrEmpty(leaf))
            {
                return 0;
            }

            int dash = leaf.LastIndexOf('-');
            if (dash < 0 || dash + 1 >= leaf.Length)
            {
                return 0;
            }

            string tail = leaf.Substring(dash + 1).Trim();
            return int.TryParse(tail, out int n) && n > 0 ? n : 0;
        }

        /// <summary>同名多实例时，按模板组件路径上的实例号挑选目标实例。</summary>
        private static Component2? PickByInstancePath(
            List<Component2> candidates,
            string? sourceComponentName,
            out string detail)
        {
            detail = "";
            if (candidates == null || candidates.Count == 0)
            {
                return null;
            }

            string sourcePath = sourceComponentName?.Trim() ?? "";
            int[] sourceInst = ExtractInstanceChain(sourcePath);
            if (sourceInst.Length == 0 || sourceInst.All(i => i <= 0))
            {
                detail = "模板无实例号";
                return null;
            }

            Component2? best = null;
            int bestScore = int.MinValue;
            int bestTie = int.MaxValue;

            foreach (Component2 comp in candidates)
            {
                string treePath = GetComponentTreePath(comp);
                int[] targetInst = ExtractInstanceChain(treePath);
                int score = ScoreInstanceChain(sourceInst, targetInst);
                int tie = targetInst.Length > 0 ? targetInst[targetInst.Length - 1] : 0;
                if (score > bestScore || (score == bestScore && tie < bestTie))
                {
                    bestScore = score;
                    bestTie = tie;
                    best = comp;
                }
            }

            if (best == null || bestScore <= 0)
            {
                // 回退：按实例号排序后，用模板末段实例号的名次映射到目标名次
                int sourceLeaf = sourceInst[sourceInst.Length - 1];
                var ordered = candidates
                    .Select(c => (Comp: c, Inst: ExtractTrailingInstanceIndex(GetComponentTreePath(c))))
                    .OrderBy(x => x.Inst)
                    .ThenBy(x => GetComponentTreePath(x.Comp), StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (ordered.Count == 0)
                {
                    detail = "实例映射无候选";
                    return null;
                }

                var sourceRanks = ordered.Select(x => x.Inst).Distinct().OrderBy(i => i).ToList();
                int rank = Math.Max(0, sourceRanks.IndexOf(sourceLeaf));
                if (rank < 0)
                {
                    rank = Math.Min(Math.Max(sourceLeaf - 1, 0), ordered.Count - 1);
                }
                else
                {
                    rank = Math.Min(rank, ordered.Count - 1);
                }

                best = ordered[rank].Comp;
                detail = $"实例名次映射 #{rank + 1}/{ordered.Count} ← 模板{sourcePath}";
                return best;
            }

            detail = $"实例路径对齐 {sourcePath} → {GetComponentTreePath(best)} (分={bestScore})";
            return best;
        }

        private static int[] ExtractInstanceChain(string? treePath)
        {
            string path = treePath?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                return Array.Empty<int>();
            }

            return path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(ExtractTrailingInstanceIndex)
                .ToArray();
        }

        private static int ScoreInstanceChain(int[] source, int[] target)
        {
            if (source.Length == 0 || target.Length == 0)
            {
                return 0;
            }

            int score = 0;
            // 从叶到根对齐比较
            int n = Math.Min(source.Length, target.Length);
            for (int i = 0; i < n; i++)
            {
                int s = source[source.Length - 1 - i];
                int t = target[target.Length - 1 - i];
                if (s > 0 && t > 0 && s == t)
                {
                    score += (i == 0 ? 10 : 20); // 父级实例权重更高（区分两个支撑）
                }
                else if (s > 0 && t > 0)
                {
                    score -= (i == 0 ? 3 : 8);
                }
            }

            return score;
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
    }

    public sealed class RegisteredTopologyPartInfo
    {
        public bool IsRegistered { get; set; }
        public string PartPath { get; set; } = "";
        public string PartName { get; set; } = "";
        public string FunctionalComponentType { get; set; } = "";
        public string BaseProfileType { get; set; } = "";
        public int BodyCount { get; set; }
        public double BboxLengthMm { get; set; }
        public double BboxWidthMm { get; set; }
        public double BboxHeightMm { get; set; }
    }
}
