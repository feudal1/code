using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class MateEntityInfo
    {
        public string ComponentName { get; set; } = "";
        public string ComponentPath { get; set; } = "";
        public string EntityType { get; set; } = "";
    }

    public sealed class AssemblyMateDetail
    {
        public string Name { get; set; } = "";
        public string MateType { get; set; } = "";
        public bool Suppressed { get; set; }
        public bool Flipped { get; set; }
        public int ErrorCode { get; set; }
        public string Alignment { get; set; } = "";
        public double? MateValue { get; set; }
        public string MateValueUnit { get; set; } = "";
        public List<MateEntityInfo> Entities { get; set; } = new List<MateEntityInfo>();
        public List<string> RelatedComponents { get; set; } = new List<string>();
    }

    public sealed class SelectionMateGroup
    {
        public string SelectionName { get; set; } = "";
        public string SelectionPath { get; set; } = "";
        public string DocumentType { get; set; } = "";
        public int ComponentId { get; set; }
        public int ComponentsInScope { get; set; }
        public List<AssemblyMateDetail> Mates { get; set; } = new List<AssemblyMateDetail>();
    }

    public sealed class AssemblyMateRecord
    {
        public string AssemblyName { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public DateTime CollectedAt { get; set; } = DateTime.UtcNow;
        public List<SelectionMateGroup> Selections { get; set; } = new List<SelectionMateGroup>();
        public int UniqueMateCount { get; set; }
    }

    internal sealed class MateDetailInternal
    {
        public AssemblyMateDetail Detail { get; set; } = new AssemblyMateDetail();
        public HashSet<string> ComponentIds { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 收集装配体中选中零件或子装配体相关的配合（Mate）信息。
    /// </summary>
    public static class GetSelectedAssemblyInfo
    {
        public static AssemblyMateRecord? Collect(
            ModelDoc2 activeDoc,
            out string? errorMessage)
        {
            errorMessage = null;
            if (!TryEnsureAssemblyDoc(activeDoc, out errorMessage))
            {
                return null;
            }

            if (!TryCollectSelectedComponents(activeDoc, out List<Component2> selectedRoots, out errorMessage))
            {
                return null;
            }

            return CollectForRoots(activeDoc, selectedRoots, out errorMessage);
        }

        /// <summary>按顶层组件 GetID 最大者视为最近插入，收集其（含子件）相关配合。</summary>
        public static AssemblyMateRecord? CollectLatestInserted(
            ModelDoc2 activeDoc,
            int takeCount,
            out string? errorMessage)
        {
            errorMessage = null;
            if (!TryEnsureAssemblyDoc(activeDoc, out errorMessage))
            {
                return null;
            }

            int take = takeCount < 1 ? 1 : takeCount;
            List<Component2> roots = GetLatestInsertedTopLevelComponents(activeDoc, take);
            if (roots.Count == 0)
            {
                errorMessage = "装配体没有顶层零件";
                return null;
            }

            return CollectForRoots(activeDoc, roots, out errorMessage);
        }

        public static List<AssemblyMateDetail> ListAllMateDetails(ModelDoc2 assemblyDoc)
        {
            if (assemblyDoc == null || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return new List<AssemblyMateDetail>();
            }

            return CollectAllAssemblyMates(assemblyDoc).Select(m => m.Detail).ToList();
        }

        public static List<Component2> GetLatestInsertedTopLevelComponents(ModelDoc2 assemblyDoc, int takeCount)
        {
            var result = new List<Component2>();
            if (assemblyDoc == null || takeCount < 1)
            {
                return result;
            }

            if (assemblyDoc is not AssemblyDoc asm)
            {
                return result;
            }

            object[]? raw = null;
            try { raw = asm.GetComponents(true) as object[]; }
            catch { raw = null; }

            if (raw == null || raw.Length == 0)
            {
                return result;
            }

            var ranked = new List<(Component2 Comp, int Id)>();
            foreach (object obj in raw)
            {
                if (obj is not Component2 comp)
                {
                    continue;
                }

                ranked.Add((comp, SafeComponentKey(comp)));
            }

            return ranked
                .OrderByDescending(x => x.Id)
                .Take(takeCount)
                .Select(x => x.Comp)
                .ToList();
        }

        private static bool TryEnsureAssemblyDoc(ModelDoc2 activeDoc, out string? errorMessage)
        {
            errorMessage = null;
            if (activeDoc == null)
            {
                errorMessage = "没有打开的活动文档";
                return false;
            }

            if (activeDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "本命令仅在装配体窗口中可用，请打开装配体";
                return false;
            }

            return true;
        }

        private static AssemblyMateRecord? CollectForRoots(
            ModelDoc2 activeDoc,
            IReadOnlyList<Component2> selectedRoots,
            out string? errorMessage)
        {
            errorMessage = null;
            string asmPath = activeDoc.GetPathName()?.Trim() ?? string.Empty;
            var record = new AssemblyMateRecord
            {
                AssemblyName = string.IsNullOrWhiteSpace(asmPath)
                    ? activeDoc.GetTitle() ?? ""
                    : Path.GetFileNameWithoutExtension(asmPath),
                AssemblyPath = asmPath,
                CollectedAt = DateTime.UtcNow
            };

            List<MateDetailInternal> allMates = CollectAllAssemblyMates(activeDoc);
            var globalSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Component2 root in selectedRoots)
            {
                if (root == null)
                {
                    continue;
                }

                var scopeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var scopeComponents = new List<Component2>();
                ExpandComponentScope(root, scopeIds, scopeComponents);

                var groupMates = new List<AssemblyMateDetail>();
                var localSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (MateDetailInternal mate in allMates)
                {
                    if (!mate.ComponentIds.Overlaps(scopeIds))
                    {
                        continue;
                    }

                    if (!localSeen.Add(mate.Detail.Name))
                    {
                        continue;
                    }

                    groupMates.Add(mate.Detail);
                    globalSeen.Add(mate.Detail.Name);
                }

                string path = root.GetPathName()?.Trim() ?? string.Empty;
                ModelDoc2? model = SafeGetModelDoc(root);
                if (string.IsNullOrEmpty(path) && model != null)
                {
                    path = model.GetPathName()?.Trim() ?? string.Empty;
                }

                record.Selections.Add(new SelectionMateGroup
                {
                    SelectionName = root.Name2?.Trim() ?? "",
                    SelectionPath = path,
                    DocumentType = ResolveDocumentType(root, model, path),
                    ComponentId = SafeComponentKey(root),
                    ComponentsInScope = scopeComponents.Count,
                    Mates = groupMates
                });
            }

            if (record.Selections.Count == 0)
            {
                errorMessage = "未能解析任何组件的配合信息";
                return null;
            }

            record.UniqueMateCount = globalSeen.Count;
            return record;
        }

        private static List<MateDetailInternal> CollectAllAssemblyMates(ModelDoc2 assemblyDoc)
        {
            var mates = new List<MateDetailInternal>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Feature? feat = assemblyDoc.FirstFeature() as Feature;
            while (feat != null)
            {
                TryAddMateDetail(feat, mates, seen);
                Feature? sub = feat.GetFirstSubFeature() as Feature;
                if (sub != null)
                {
                    WalkSubFeatures(sub, mates, seen);
                }

                feat = feat.GetNextFeature() as Feature;
            }

            return mates;
        }

        private static void WalkSubFeatures(Feature feat, List<MateDetailInternal> mates, HashSet<string> seen)
        {
            Feature? f = feat;
            while (f != null)
            {
                TryAddMateDetail(f, mates, seen);
                Feature? sub = f.GetFirstSubFeature() as Feature;
                if (sub != null)
                {
                    WalkSubFeatures(sub, mates, seen);
                }

                f = f.GetNextSubFeature() as Feature;
            }
        }

        private static void TryAddMateDetail(Feature feat, List<MateDetailInternal> mates, HashSet<string> seen)
        {
            try
            {
                if (feat.GetSpecificFeature2() is not Mate2 mate)
                {
                    return;
                }

                string name = feat.Name?.Trim() ?? "";
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                {
                    return;
                }

                mates.Add(BuildMateDetail(feat, mate));
            }
            catch
            {
                // ignore non-mate features
            }
        }

        private static MateDetailInternal BuildMateDetail(Feature feat, Mate2 mate)
        {
            string mateType = "";
            try
            {
                mateType = ((swMateType_e)mate.Type).ToString();
            }
            catch
            {
                mateType = "";
            }

            string alignment = "";
            try
            {
                alignment = ((swMateAlign_e)mate.Alignment).ToString();
            }
            catch
            {
                alignment = "";
            }

            bool flipped = false;
            try { flipped = mate.Flipped; } catch { flipped = false; }

            int errCode = 0;
            try { errCode = feat.GetErrorCode2(out _); } catch { errCode = 0; }

            var detail = new AssemblyMateDetail
            {
                Name = feat.Name?.Trim() ?? "",
                MateType = mateType,
                Suppressed = SafeIsFeatureSuppressed(feat),
                Flipped = flipped,
                ErrorCode = errCode,
                Alignment = alignment
            };

            var componentIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TryReadMateValue(mate, detail);
            ReadMateEntities(mate, detail, componentIds);

            detail.RelatedComponents = detail.Entities
                .Select(e => e.ComponentName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new MateDetailInternal
            {
                Detail = detail,
                ComponentIds = componentIds
            };
        }

        private static void TryReadMateValue(Mate2 mate, AssemblyMateDetail detail)
        {
            try
            {
                int type = mate.Type;
                if (type == (int)swMateType_e.swMateDISTANCE)
                {
                    detail.MateValue = mate.MaximumVariation * 1000.0;
                    detail.MateValueUnit = "mm";
                    return;
                }

                if (type == (int)swMateType_e.swMateANGLE)
                {
                    detail.MateValue = mate.MaximumVariation * 180.0 / Math.PI;
                    detail.MateValueUnit = "deg";
                }
            }
            catch
            {
                // no numeric value for this mate type
            }
        }

        private static void ReadMateEntities(
            Mate2 mate,
            AssemblyMateDetail detail,
            HashSet<string> componentIds)
        {
            int count;
            try
            {
                count = mate.GetMateEntityCount();
            }
            catch
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                MateEntity2? entity = null;
                try
                {
                    entity = mate.MateEntity(i) as MateEntity2;
                }
                catch
                {
                    continue;
                }

                if (entity == null)
                {
                    continue;
                }

                Component2? comp = null;
                try
                {
                    comp = entity.ReferenceComponent as Component2;
                }
                catch
                {
                    comp = null;
                }

                if (comp != null)
                {
                    componentIds.Add(SafeComponentInstanceKey(comp));
                }

                string entityType = "";
                try
                {
                    entityType = ((swSelectType_e)entity.ReferenceType).ToString();
                }
                catch
                {
                    entityType = "";
                }

                string compName = comp?.Name2?.Trim() ?? "";
                string compPath = comp?.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrEmpty(compPath) && comp != null)
                {
                    ModelDoc2? model = SafeGetModelDoc(comp);
                    compPath = model?.GetPathName()?.Trim() ?? "";
                }

                detail.Entities.Add(new MateEntityInfo
                {
                    ComponentName = compName,
                    ComponentPath = compPath,
                    EntityType = entityType
                });
            }
        }

        private static bool TryCollectSelectedComponents(
            ModelDoc2 assemblyDoc,
            out List<Component2> components,
            out string? errorMessage)
        {
            components = new List<Component2>();
            errorMessage = null;

            var selMgr = assemblyDoc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                errorMessage = "无法读取当前选择";
                return false;
            }

            int count = selMgr.GetSelectedObjectCount2(-1);
            if (count <= 0)
            {
                errorMessage = "请先在装配体中选中零件或子装配体（面/实体/组件均可）";
                return false;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i <= count; i++)
            {
                Component2? comp = selMgr.GetSelectedObjectsComponent3(i, -1) as Component2;
                if (comp == null)
                {
                    object? selectedObj = selMgr.GetSelectedObject6(i, -1);
                    comp = selectedObj as Component2;
                }

                if (comp == null)
                {
                    continue;
                }

                string key = SafeComponentInstanceKey(comp);
                if (seen.Add(key))
                {
                    components.Add(comp);
                }
            }

            if (components.Count == 0)
            {
                errorMessage = "选中项中未找到零件或子装配体组件，请选中组件或零件上的面/实体";
                return false;
            }

            return true;
        }

        private static void ExpandComponentScope(
            Component2 root,
            HashSet<string> scopeIds,
            List<Component2> scopeComponents)
        {
            if (!scopeIds.Add(SafeComponentInstanceKey(root)))
            {
                return;
            }

            scopeComponents.Add(root);

            if (!IsAssemblyComponent(root))
            {
                return;
            }

            object[]? children = null;
            try
            {
                children = root.GetChildren() as object[];
            }
            catch
            {
                return;
            }

            if (children == null)
            {
                return;
            }

            foreach (object childObj in children)
            {
                if (childObj is Component2 child)
                {
                    ExpandComponentScope(child, scopeIds, scopeComponents);
                }
            }
        }

        private static string ResolveDocumentType(Component2 comp, ModelDoc2? model, string path)
        {
            if (model != null)
            {
                return model.GetType() switch
                {
                    (int)swDocumentTypes_e.swDocASSEMBLY => "Assembly",
                    (int)swDocumentTypes_e.swDocPART => "Part",
                    _ => "Unknown"
                };
            }

            if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return "Assembly";
            }

            if (path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                return "Part";
            }

            return IsAssemblyComponent(comp) ? "Assembly" : "Part";
        }

        private static bool IsAssemblyComponent(Component2 comp)
        {
            string path = comp.GetPathName()?.Trim() ?? string.Empty;
            if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                ModelDoc2? model = comp.GetModelDoc2() as ModelDoc2;
                if (model != null)
                {
                    return model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
                }
            }
            catch
            {
                // ignore
            }

            object[]? children = null;
            try
            {
                children = comp.GetChildren() as object[];
            }
            catch
            {
                return false;
            }

            return children != null && children.Length > 0;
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

        private static string SafeComponentInstanceKey(Component2 comp)
        {
            if (comp == null)
            {
                return "";
            }

            try
            {
                string name = comp.Name2?.Trim() ?? "";
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
            catch
            {
                // fall through
            }

            return "id:" + SafeComponentKey(comp).ToString();
        }

        private static int SafeComponentKey(Component2 comp)
        {
            try
            {
                return comp.GetID();
            }
            catch
            {
                return comp.GetHashCode();
            }
        }

        private static bool SafeIsFeatureSuppressed(Feature feat)
        {
            try { return feat.IsSuppressed(); } catch { return false; }
        }

        public static string FormatSummary(AssemblyMateRecord record)
        {
            var lines = new List<string>
            {
                $"装配体：{record.AssemblyName}",
                $"选中项：{record.Selections.Count} 个，去重配合：{record.UniqueMateCount} 个"
            };

            int idx = 0;
            foreach (SelectionMateGroup group in record.Selections)
            {
                idx++;
                lines.Add(
                    $"{idx}. [{group.DocumentType}] {group.SelectionName} | 范围内组件={group.ComponentsInScope} | 配合={group.Mates.Count}");
                int show = Math.Min(group.Mates.Count, 6);
                for (int i = 0; i < show; i++)
                {
                    AssemblyMateDetail mate = group.Mates[i];
                    string valueText = mate.MateValue.HasValue
                        ? $" {mate.MateValue:0.###}{mate.MateValueUnit}"
                        : "";
                    string errText = mate.ErrorCode != 0 ? $" ERR={mate.ErrorCode}" : "";
                    lines.Add(
                        $"   - {mate.Name} [{mate.MateType}]{valueText}{errText} | {string.Join(" ↔ ", mate.RelatedComponents)}");
                }

                if (group.Mates.Count > show)
                {
                    lines.Add($"   ... 另有 {group.Mates.Count - show} 个配合");
                }
            }

            lines.Add("完整配合 JSON 已写入插件 Console 日志。");
            return string.Join(System.Environment.NewLine, lines);
        }

        public static string ToJson(AssemblyMateRecord record)
        {
            return JsonConvert.SerializeObject(record, Formatting.Indented);
        }
    }
}
