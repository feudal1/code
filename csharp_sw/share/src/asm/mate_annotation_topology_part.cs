using System;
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
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Component2 comp in components)
            {
                if (comp == null)
                {
                    continue;
                }

                string compPath = SafeComponentPath(comp);
                string key = !string.IsNullOrEmpty(compPath)
                    ? compPath
                    : comp.Name2?.Trim() ?? "";
                if (string.IsNullOrEmpty(key) || !seenKeys.Add(key))
                {
                    continue;
                }

                string nameCore = NormalizePartNameCore(comp.Name2);
                string pathCore = string.IsNullOrEmpty(compPath)
                    ? ""
                    : NormalizePartNameCore(Path.GetFileNameWithoutExtension(compPath));
                double score = Math.Max(
                    PaintedPartVectorDatabase.LiteralNameSimilarity(sourceCore, nameCore),
                    PaintedPartVectorDatabase.LiteralNameSimilarity(sourceCore, pathCore));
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
                string compPath = SafeComponentPath(comp);
                string key = !string.IsNullOrEmpty(compPath)
                    ? compPath
                    : comp.Name2?.Trim() ?? "";
                if (string.IsNullOrEmpty(key) || !seenKeys.Add(key))
                {
                    return;
                }

                result.Add(comp);
            }

            foreach (Component2 comp in components)
            {
                string compPath = SafeComponentPath(comp);
                if (string.IsNullOrEmpty(compPath))
                {
                    continue;
                }

                if (!TryGetRegisteredPartInfo(compPath, out RegisteredTopologyPartInfo info))
                {
                    continue;
                }

                string functional = info.FunctionalComponentType?.Trim() ?? "";
                if (string.Equals(functional, target, StringComparison.OrdinalIgnoreCase))
                {
                    TryAdd(comp);
                }
            }

            try
            {
                TopologyLabeler.Initialize();
                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db != null)
                {
                    foreach ((string _, string registeredPath) in db.ListPartFilesByFunctionalComponent(target))
                    {
                        foreach (Component2 comp in components)
                        {
                            string compPath = SafeComponentPath(comp);
                            if (string.IsNullOrEmpty(compPath))
                            {
                                continue;
                            }

                            if (PathsEquivalent(compPath, registeredPath))
                            {
                                TryAdd(comp);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationTopologyPart.FilterByRegisteredFunctionalType: {ex.Message}");
            }

            return result;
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

            try
            {
                TopologyLabeler.Initialize();
                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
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
                    return false;
                }

                info.IsRegistered = true;
                info.PartPath = path;
                info.PartName = partName;
                info.FunctionalComponentType = db.TryGetUserFunctionalComponentType(partName, path) ?? "";
                info.BaseProfileType = db.TryGetUserBaseProfileType(partName, path) ?? "";
                info.BodyCount = db.TryCountBodiesForPart(partId.Value);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationTopologyPart.TryGetRegisteredPartInfo: {ex.Message}");
                return false;
            }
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
