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
            if (string.IsNullOrWhiteSpace(path))
            {
                return "";
            }

            string trimmed = path.Trim();
            try
            {
                if (File.Exists(trimmed))
                {
                    return Path.GetFullPath(trimmed).Trim().ToLowerInvariant();
                }
            }
            catch
            {
                // ignore
            }

            return trimmed.Replace('/', '\\').Trim().ToLowerInvariant();
        }

        public static bool PathsEquivalent(string? pathA, string? pathB)
        {
            string a = NormalizePathKey(pathA ?? "");
            string b = NormalizePathKey(pathB ?? "");
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }

            if (string.Equals(a, b, StringComparison.Ordinal))
            {
                return true;
            }

            string fileA = Path.GetFileName(a);
            string fileB = Path.GetFileName(b);
            return !string.IsNullOrEmpty(fileA)
                && string.Equals(fileA, fileB, StringComparison.OrdinalIgnoreCase);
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

            string targetCategory = ResolveTargetFunctionalType(ent);
            if (string.IsNullOrWhiteSpace(targetCategory))
            {
                detail = "零件未注册或未绑定功能构件";
                return null;
            }

            List<Component2> candidates = FilterByRegisteredFunctionalType(components, targetCategory);
            if (candidates.Count == 0)
            {
                detail = $"装配体中未找到已注册的功能构件「{targetCategory}」";
                return null;
            }

            if (candidates.Count == 1)
            {
                detail = $"功能构件={targetCategory}";
                return candidates[0];
            }

            string templatePath = ent.ComponentPath?.Trim() ?? "";
            if (!string.IsNullOrEmpty(templatePath))
            {
                string templateFile = Path.GetFileName(templatePath);
                if (!string.IsNullOrEmpty(templateFile))
                {
                    Component2? byFile = candidates.FirstOrDefault(c =>
                        string.Equals(Path.GetFileName(SafeComponentPath(c)), templateFile, StringComparison.OrdinalIgnoreCase));
                    if (byFile != null)
                    {
                        detail = $"功能构件={targetCategory} · 同名零件";
                        return byFile;
                    }
                }
            }

            if (ent.BboxLengthMm > 0)
            {
                Component2? byBbox = PickByBbox(candidates, ent.BboxLengthMm, ent.BboxWidthMm, ent.BboxHeightMm);
                if (byBbox != null)
                {
                    detail = $"功能构件={targetCategory} · 包围盒匹配";
                    return byBbox;
                }
            }

            string compName = ent.ComponentName?.Trim() ?? "";
            if (!string.IsNullOrEmpty(compName))
            {
                Component2? byName = candidates.FirstOrDefault(c =>
                    string.Equals(c.Name2?.Trim(), compName, StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    detail = $"功能构件={targetCategory} · 组件名匹配";
                    return byName;
                }
            }

            detail = $"功能构件「{targetCategory}」在装配体中有 {candidates.Count} 个已注册实例，无法唯一确定";
            return null;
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
                    result.Add(comp);
                }
            }

            return result;
        }

        /// <summary>点云预览：收集模板在当前装配体中可能命中的已注册零件（按功能构件类型 + 路径/文件名）。</summary>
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
                if (!string.IsNullOrWhiteSpace(targetCategory))
                {
                    foreach (Component2 comp in FilterByRegisteredFunctionalType(components, targetCategory))
                    {
                        onMatch(comp);
                    }
                }

                string templatePath = ent.ComponentPath?.Trim() ?? "";
                if (string.IsNullOrEmpty(templatePath))
                {
                    continue;
                }

                string templateFile = Path.GetFileName(templatePath);
                foreach (Component2 comp in components)
                {
                    string compPath = SafeComponentPath(comp);
                    if (string.IsNullOrEmpty(compPath))
                    {
                        continue;
                    }

                    if (!PathsEquivalent(templatePath, compPath)
                        && (string.IsNullOrEmpty(templateFile)
                            || !string.Equals(Path.GetFileName(compPath), templateFile, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (TryGetRegisteredPartInfo(compPath, out _))
                    {
                        onMatch(comp);
                    }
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
