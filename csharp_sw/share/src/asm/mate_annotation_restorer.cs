using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>配合实体解析结果（零件文档上下文中的几何 + 所属组件）。</summary>
    public sealed class MateEntityResolveResult
    {
        public Component2? Component { get; set; }
        public object? PartEntity { get; set; }
        public string Method { get; set; } = "";
        public double Score { get; set; }
        public string Detail { get; set; } = "";
    }

    public sealed class MateRestoreItemResult
    {
        public string MateName { get; set; } = "";
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public List<MateEntityResolveResult> Entities { get; set; } = new List<MateEntityResolveResult>();
    }

    public sealed class MateRestoreSummary
    {
        public int Attempted { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public List<MateRestoreItemResult> Items { get; set; } = new List<MateRestoreItemResult>();
    }

    public sealed class AssemblyMateListItem
    {
        public string Name { get; set; } = "";
        public string MateType { get; set; } = "";
        public string Alignment { get; set; } = "";
        public bool Suppressed { get; set; }
        public int ErrorCode { get; set; }
        public bool IsError { get; set; }
    }

    /// <summary>
    /// 从配合模板在当前装配体中重建配合：点云/WL 拓扑匹配相似零件与面（不要求与来源装配体同文档）。
    /// </summary>
    public static class MateAnnotationRestorer
    {
        private const double AreaToleranceMm2 = 5.0;
        private const double PointCloudAcceptScoreMm2 = 400.0;
        private const int PointCloudGridSize = 4;

        /// <summary>单次 restore 会话：零件路径 → BodyGraph / 面点云缓存，避免同零件重复采样。</summary>
        private sealed class CachedFaceSample
        {
            public Face2 Face { get; set; } = null!;
            public double AreaMm2 { get; set; }
            public string FaceType { get; set; } = "";
            public string BodyName { get; set; } = "";
            /// <summary>面中心（零件坐标 mm），建索引时采一次，用于排序/预筛。</summary>
            public double[]? CentroidPartLocal { get; set; }
            /// <summary>null=尚未采样；空列表=采样失败。</summary>
            public List<double[]>? CloudPartLocal { get; set; }
        }

        private sealed class RestoreSession
        {
            public Dictionary<string, List<BodyGraph>> GraphsByPartPath { get; } =
                new Dictionary<string, List<BodyGraph>>(StringComparer.OrdinalIgnoreCase);

            /// <summary>零件文件路径 → 全部面点云（零件坐标系）；同文件多实例共享。</summary>
            public Dictionary<string, List<CachedFaceSample>> FaceSamplesByPartPath { get; } =
                new Dictionary<string, List<CachedFaceSample>>(StringComparer.OrdinalIgnoreCase);

            public int GraphBuildCount { get; set; }
            public int GraphCacheHits { get; set; }
            public int FaceSampleBuildCount { get; set; }
            public int FaceSampleCacheHits { get; set; }
        }

        public static MateRestoreSummary RestoreForAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            AssemblyMateAnnotationSnapshot snapshot,
            IReadOnlyList<string>? mateNamesFilter,
            out string? errorMessage)
        {
            errorMessage = null;
            var summary = new MateRestoreSummary();

            if (swApp == null || assemblyDoc == null)
            {
                errorMessage = "SolidWorks 或装配体文档未就绪";
                return summary;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "本命令仅在装配体窗口中可用";
                return summary;
            }

            if (snapshot?.Mates == null || snapshot.Mates.Count == 0)
            {
                errorMessage = "配合标注快照为空";
                return summary;
            }

            var totalSw = Stopwatch.StartNew();
            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            var session = new RestoreSession();

            var swCollect = Stopwatch.StartNew();
            List<Component2> components = CollectLoadedComponents(asmDoc);
            swCollect.Stop();
            Console.WriteLine(
                $"[MateAnnotationRestorer] 计时 收集组件={swCollect.ElapsedMilliseconds}ms 数量={components.Count}");

            if (components.Count == 0)
            {
                errorMessage = "装配体中无已加载零件组件（请先解除轻化或打开零件）";
                return summary;
            }

            IEnumerable<RegisteredMateRecord> mates = snapshot.Mates;
            if (mateNamesFilter != null && mateNamesFilter.Count > 0)
            {
                var filterSet = new HashSet<string>(mateNamesFilter, StringComparer.OrdinalIgnoreCase);
                mates = mates.Where(m => filterSet.Contains(m.MateName?.Trim() ?? ""));
            }

            var swExisting = Stopwatch.StartNew();
            HashSet<string> existingMateNames = CollectExistingMateNames(assemblyDoc);
            swExisting.Stop();
            Console.WriteLine(
                $"[MateAnnotationRestorer] 计时 已有配合扫描={swExisting.ElapsedMilliseconds}ms 数量={existingMateNames.Count}");

            long resolveTotalMs = 0;
            long createTotalMs = 0;
            long topologyResolveMs = 0;
            long pointcloudResolveMs = 0;
            long persistResolveMs = 0;
            long faceIndexResolveMs = 0;

            foreach (RegisteredMateRecord mate in mates)
            {
                if (CommandCancelProbe.CancelRequested)
                {
                    errorMessage = "用户中止了重建配合";
                    Console.WriteLine($"[MateAnnotationRestorer] 已中止，完成 {summary.Succeeded}/{summary.Attempted}");
                    break;
                }

                if (mate == null || string.IsNullOrWhiteSpace(mate.MateName))
                {
                    continue;
                }

                string mateName = mate.MateName.Trim();
                summary.Attempted++;
                var item = new MateRestoreItemResult { MateName = mateName };
                var swMate = Stopwatch.StartNew();

                if (existingMateNames.Contains(mateName))
                {
                    // 指定了 mateNames 筛选时：视为要重建，先删同名再创建
                    bool forceReplace = mateNamesFilter != null && mateNamesFilter.Count > 0;
                    if (forceReplace && TryDeleteMateFeatureByName(assemblyDoc, mateName))
                    {
                        existingMateNames.Remove(mateName);
                        Console.WriteLine($"[MateAnnotationRestorer] 已删除同名配合以便重建：{mateName}");
                    }
                    else if (!forceReplace)
                    {
                        item.Success = true;
                        item.Message = "装配体已有同名配合，跳过";
                        summary.Succeeded++;
                        summary.Items.Add(item);
                        Console.WriteLine($"[MateAnnotationRestorer] 跳过已有：{mateName}");
                        continue;
                    }
                    else
                    {
                        item.Message = $"装配体已有同名配合「{mateName}」且删除失败，无法重建";
                        summary.Items.Add(item);
                        summary.Failed++;
                        continue;
                    }
                }

                if (mate.Entities == null || mate.Entities.Count < 2)
                {
                    item.Message = "标注实体不足 2 个，无法创建配合";
                    summary.Items.Add(item);
                    summary.Failed++;
                    continue;
                }

                Console.WriteLine($"[MateAnnotationRestorer] 重建 {summary.Attempted}/{snapshot.Mates.Count}: {mateName} [{mate.MateType}]");

                var resolved = new List<(Component2 Comp, object PartEntity, MateEntityResolveResult Meta)>();
                bool entityFailed = false;
                long mateResolveMs = 0;

                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    if (CommandCancelProbe.CancelRequested)
                    {
                        entityFailed = true;
                        item.Message = "用户中止";
                        break;
                    }

                    var swResolve = Stopwatch.StartNew();
                    MateEntityResolveResult resolve = ResolveEntity(session, components, ent, mathUtil);
                    swResolve.Stop();
                    mateResolveMs += swResolve.ElapsedMilliseconds;
                    resolveTotalMs += swResolve.ElapsedMilliseconds;
                    if (string.Equals(resolve.Method, "persist", StringComparison.OrdinalIgnoreCase))
                    {
                        persistResolveMs += swResolve.ElapsedMilliseconds;
                    }
                    else if (string.Equals(resolve.Method, "faceindex", StringComparison.OrdinalIgnoreCase))
                    {
                        faceIndexResolveMs += swResolve.ElapsedMilliseconds;
                    }
                    else if (string.Equals(resolve.Method, "topology", StringComparison.OrdinalIgnoreCase)
                        || (resolve.Detail?.IndexOf("拓扑", StringComparison.Ordinal) >= 0))
                    {
                        topologyResolveMs += swResolve.ElapsedMilliseconds;
                    }
                    else if (string.Equals(resolve.Method, "pointcloud", StringComparison.OrdinalIgnoreCase))
                    {
                        pointcloudResolveMs += swResolve.ElapsedMilliseconds;
                    }

                    Console.WriteLine(
                        $"[MateAnnotationRestorer]   定位 {ent.ComponentName} mode={ent.RecordMode} → {resolve.Method} {swResolve.ElapsedMilliseconds}ms ({resolve.Detail})");

                    item.Entities.Add(resolve);
                    if (resolve.Component == null || resolve.PartEntity == null)
                    {
                        item.Message = $"无法定位实体：{ent.ComponentName} ({ent.RecordMode})";
                        entityFailed = true;
                        break;
                    }

                    resolved.Add((resolve.Component, resolve.PartEntity, resolve));
                }

                if (entityFailed)
                {
                    summary.Items.Add(item);
                    summary.Failed++;
                    Console.WriteLine(
                        $"[MateAnnotationRestorer] × {mateName}: {item.Message}（定位合计 {mateResolveMs}ms）");
                    continue;
                }

                var swCreate = Stopwatch.StartNew();
                bool created = TryCreateMate(swApp, assemblyDoc, asmDoc, mate, resolved, out string? mateErr);
                swCreate.Stop();
                createTotalMs += swCreate.ElapsedMilliseconds;
                swMate.Stop();

                if (created)
                {
                    item.Success = true;
                    item.Message = "已创建配合";
                    summary.Succeeded++;
                    existingMateNames.Add(mateName);
                    Console.WriteLine(
                        $"[MateAnnotationRestorer] ✓ {mateName} 定位={mateResolveMs}ms 创建={swCreate.ElapsedMilliseconds}ms 合计={swMate.ElapsedMilliseconds}ms");
                }
                else
                {
                    item.Message = mateErr ?? "AddMate 失败";
                    summary.Failed++;
                    Console.WriteLine(
                        $"[MateAnnotationRestorer] × {mateName}: {item.Message}（定位={mateResolveMs}ms 创建={swCreate.ElapsedMilliseconds}ms）");
                }

                summary.Items.Add(item);
            }

            if (summary.Succeeded > 0)
            {
                try { assemblyDoc.EditRebuild3(); }
                catch { /* ignore */ }
            }

            totalSw.Stop();
            Console.WriteLine(
                $"[MateAnnotationRestorer] 计时汇总 总={totalSw.ElapsedMilliseconds}ms " +
                $"定位合计={resolveTotalMs}ms（persist≈{persistResolveMs}ms faceIndex≈{faceIndexResolveMs}ms " +
                $"拓扑≈{topologyResolveMs}ms 点云≈{pointcloudResolveMs}ms；" +
                $"建图={session.GraphBuildCount} 图缓存={session.GraphCacheHits} " +
                $"面采样={session.FaceSampleBuildCount} 面缓存命中={session.FaceSampleCacheHits}） " +
                $"创建合计={createTotalMs}ms 成功={summary.Succeeded} 失败={summary.Failed}");

            if (summary.Attempted == 0)
            {
                errorMessage = "没有可重建的配合（筛选后为空）";
            }

            return summary;
        }

        public static string FormatSummary(MateRestoreSummary summary)
        {
            var lines = new List<string>
            {
                $"配合重建：尝试 {summary.Attempted}，成功 {summary.Succeeded}，失败 {summary.Failed}"
            };

            foreach (MateRestoreItemResult item in summary.Items)
            {
                string flag = item.Success ? "✓" : "×";
                lines.Add($"{flag} {item.MateName} — {item.Message}");
                foreach (MateEntityResolveResult ent in item.Entities)
                {
                    string comp = ent.Component?.Name2?.Trim() ?? "?";
                    lines.Add($"    · {comp} ← {ent.Method} ({ent.Detail})");
                }
            }

            return string.Join(System.Environment.NewLine, lines);
        }

        /// <summary>
        /// 收集配合模板在当前装配体中命中的零件（仅 Mate 记录匹配，不含「仅拓扑注册」）。
        /// </summary>
        public static void CollectMateTemplateMatchedComponentKeys(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            AssemblyMateAnnotationSnapshot snapshot,
            out HashSet<string> paths,
            out HashSet<string> names)
        {
            paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matePaths = paths;
            var mateNames = names;

            if (swApp == null || assemblyDoc == null || snapshot?.Mates == null || snapshot.Mates.Count == 0)
            {
                return;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return;
            }

            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            List<Component2> components = CollectLoadedComponents(asmDoc);
            if (components.Count == 0)
            {
                return;
            }

            MateAnnotationTopologyPart.EnrichSnapshotFromTopologyDb(snapshot);
            var session = new RestoreSession();

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allEntities = snapshot.Mates
                .Where(m => m?.Entities != null)
                .SelectMany(m => m.Entities!)
                .ToList();

            MateAnnotationTopologyPart.CollectPreviewMatchedComponents(
                components,
                allEntities,
                comp => TryAddMatchedComponentKey(comp, matePaths, mateNames, seenKeys));

            foreach (RegisteredMateRecord mate in snapshot.Mates)
            {
                if (mate?.Entities == null)
                {
                    continue;
                }

                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    MateEntityResolveResult resolve = ResolveEntity(session, components, ent, mathUtil);
                    if (resolve.Component == null)
                    {
                        continue;
                    }

                    TryAddMatchedComponentKey(resolve.Component, matePaths, mateNames, seenKeys);
                }
            }
        }

        /// <summary>
        /// 在当前装配体中按与重建配合相同的逻辑解析模板实体，收集将命中的零件路径/名称（供点云预览高亮）。
        /// </summary>
        public static void CollectMatchedComponentKeys(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            AssemblyMateAnnotationSnapshot snapshot,
            out HashSet<string> paths,
            out HashSet<string> names)
        {
            paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matchedPaths = paths;
            var matchedNames = names;

            if (swApp == null || assemblyDoc == null || snapshot?.Mates == null || snapshot.Mates.Count == 0)
            {
                return;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return;
            }

            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            List<Component2> components = CollectLoadedComponents(asmDoc);
            if (components.Count == 0)
            {
                return;
            }

            MateAnnotationTopologyPart.EnrichSnapshotFromTopologyDb(snapshot);
            var session = new RestoreSession();

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var allEntities = snapshot.Mates
                .Where(m => m?.Entities != null)
                .SelectMany(m => m.Entities!)
                .ToList();

            MateAnnotationTopologyPart.CollectPreviewMatchedComponents(
                components,
                allEntities,
                comp => TryAddMatchedComponentKey(comp, matchedPaths, matchedNames, seenKeys));

            foreach (RegisteredMateRecord mate in snapshot.Mates)
            {
                if (mate?.Entities == null)
                {
                    continue;
                }

                foreach (MateEntityGeometryRecord ent in mate.Entities)
                {
                    MateEntityResolveResult resolve = ResolveEntity(session, components, ent, mathUtil);
                    Component2? comp = resolve.Component;
                    if (comp == null)
                    {
                        continue;
                    }

                    TryAddMatchedComponentKey(comp, matchedPaths, matchedNames, seenKeys);
                }
            }
        }

        private static void TryAddMatchedComponentKey(
            Component2 comp,
            HashSet<string> paths,
            HashSet<string> names,
            HashSet<string> seenKeys)
        {
            string path = SafeComponentPath(comp);
            string name = comp.Name2?.Trim() ?? "";
            string dedupeKey = !string.IsNullOrEmpty(path) ? path : name;
            if (string.IsNullOrEmpty(dedupeKey) || !seenKeys.Add(dedupeKey))
            {
                return;
            }

            if (!string.IsNullOrEmpty(path))
            {
                paths.Add(path);
            }

            if (!string.IsNullOrEmpty(name))
            {
                names.Add(name);
            }
        }

        private static List<Component2> CollectLoadedComponents(AssemblyDoc asmDoc)
        {
            var result = new List<Component2>();

            object[]? raw = asmDoc.GetComponents(false) as object[];
            if (raw == null)
            {
                return result;
            }

            foreach (object obj in raw)
            {
                if (obj is not Component2 comp)
                {
                    continue;
                }

                if (comp.IsSuppressed())
                {
                    continue;
                }

                TryResolveLightweightComponent(comp);

                try
                {
                    if (comp.GetModelDoc2() == null)
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }

                result.Add(comp);
            }

            return result;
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
                Debug.WriteLine($"MateAnnotationRestorer.TryResolveLightweightComponent: {ex.Message}");
            }
        }

        private static MateEntityResolveResult ResolveEntity(
            RestoreSession session,
            List<Component2> components,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil)
        {
            Component2? comp = ResolveComponent(components, ent);
            if (comp == null)
            {
                List<Component2> candidatePool = MateAnnotationTopologyPart.FilterCandidateComponents(
                    components,
                    ent,
                    out string filterDetail);
                if (candidatePool.Count > 0
                    && (ent.Points?.Count ?? 0) > 0
                    && TryResolveByPointCloud(session, null, components, ent, mathUtil, out Component2? pcComp, out object? pcEnt, out double pcScore, out string disambigDetail))
                {
                    return new MateEntityResolveResult
                    {
                        Component = pcComp,
                        PartEntity = pcEnt,
                        Method = "pointcloud",
                        Score = pcScore,
                        Detail = $"{filterDetail} · 点云消歧 · {disambigDetail}"
                    };
                }

                string detail = candidatePool.Count > 0
                    ? $"{filterDetail}，有 {candidatePool.Count} 个候选，点云未能定位几何"
                    : filterDetail;
                return new MateEntityResolveResult
                {
                    Method = "failed",
                    Detail = detail
                };
            }

            // 1) Persist ID：同文件未裂面时 O(1)
            if (TryResolveByPersistReference(comp, ent, mathUtil, out object? persistEnt, out string persistDetail))
            {
                return new MateEntityResolveResult
                {
                    Component = comp,
                    PartEntity = persistEnt,
                    Method = "persist",
                    Detail = persistDetail
                };
            }

            // 2) FaceIndex + BodyName（用缓存图，跳过 WL）
            if (TryResolveByFaceIndex(session, comp, ent, mathUtil, out Face2? indexFace, out string indexDetail))
            {
                return new MateEntityResolveResult
                {
                    Component = comp,
                    PartEntity = indexFace,
                    Method = "faceindex",
                    Detail = indexDetail
                };
            }

            // 3) 拓扑 WL（图缓存）
            if (string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase))
            {
                if (TryResolveTopologyFace(session, comp, ent, mathUtil, out Face2? face, out string detail))
                {
                    return new MateEntityResolveResult
                    {
                        Component = comp,
                        PartEntity = face,
                        Method = "topology",
                        Detail = detail
                    };
                }
            }

            // 4) 点云
            string pointCloudFailDetail = "";
            if (TryResolveByPointCloud(session, comp, components, ent, mathUtil, out Component2? bestComp, out object? bestEnt, out double score, out string pcDetail))
            {
                return new MateEntityResolveResult
                {
                    Component = bestComp,
                    PartEntity = bestEnt,
                    Method = "pointcloud",
                    Score = score,
                    Detail = pcDetail
                };
            }

            pointCloudFailDetail = pcDetail;

            // 5) 点云回退拓扑：仅当有强 WL 标签（旧逻辑 FaceIndex>=0/Area>0 几乎恒真，会误触发全量建图）
            Component2? topologyComp = bestComp ?? comp;
            if (topologyComp != null
                && HasStrongTopologyHints(ent)
                && TryResolveTopologyFace(session, topologyComp, ent, mathUtil, out Face2? topoFace, out string topoDetail))
            {
                return new MateEntityResolveResult
                {
                    Component = topologyComp,
                    PartEntity = topoFace,
                    Method = "topology",
                    Detail = $"点云回退拓扑 · {topoDetail}"
                };
            }

            if (string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase))
            {
                return new MateEntityResolveResult
                {
                    Component = comp,
                    Method = "failed",
                    Detail = string.IsNullOrWhiteSpace(pointCloudFailDetail)
                        ? "拓扑未命中且点云未匹配"
                        : $"拓扑未命中；点云：{pointCloudFailDetail}"
                };
            }

            return new MateEntityResolveResult
            {
                Component = comp,
                Method = "failed",
                Detail = string.IsNullOrWhiteSpace(pointCloudFailDetail)
                    ? "点云未匹配到几何"
                    : $"点云未匹配到几何：{pointCloudFailDetail}"
            };
        }

        private static Component2? ResolveComponent(List<Component2> components, MateEntityGeometryRecord ent)
        {
            return MateAnnotationTopologyPart.ResolveRegisteredComponent(components, ent, out _);
        }

        /// <summary>仅当有可用 WL 标签时才允许「点云失败 → 拓扑回退」。</summary>
        private static bool HasStrongTopologyHints(MateEntityGeometryRecord ent)
        {
            return !string.IsNullOrWhiteSpace(ent.WlLabel)
                && ent.WlLabel.Trim().Length >= 2;
        }

        private static bool TryResolveByPersistReference(
            Component2 comp,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil,
            out object? entity,
            out string detail)
        {
            entity = null;
            detail = "";
            string b64 = ent.PersistReferenceBase64?.Trim() ?? "";
            if (b64.Length < 8)
            {
                return false;
            }

            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc?.Extension == null)
            {
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(b64);
            }
            catch
            {
                return false;
            }

            if (bytes.Length < 8)
            {
                return false;
            }

            try
            {
                int err = 0;
                object? obj = partDoc.Extension.GetObjectByPersistReference3(bytes, out err);
                if (obj == null)
                {
                    detail = $"PersistRef 无效 err={err}";
                    return false;
                }

                if (!ValidateResolvedEntity(obj, ent, comp, mathUtil, out string validateDetail))
                {
                    detail = $"PersistRef 校验失败：{validateDetail}";
                    return false;
                }

                entity = obj;
                detail = validateDetail;
                return true;
            }
            catch (Exception ex)
            {
                detail = $"PersistRef 异常：{ex.Message}";
                return false;
            }
        }

        private static bool TryResolveByFaceIndex(
            RestoreSession session,
            Component2 comp,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil,
            out Face2? face,
            out string detail)
        {
            face = null;
            detail = "";
            if (ent.FaceIndex < 0)
            {
                return false;
            }

            // 旧点云模板常带 FaceIndex=0（默认值），不可靠；仅 topology / 有 WL 时启用
            bool topologyMode = string.Equals(ent.RecordMode, "topology", StringComparison.OrdinalIgnoreCase);
            if (!topologyMode && string.IsNullOrWhiteSpace(ent.WlLabel))
            {
                return false;
            }

            string targetBody = ent.BodyName?.Trim() ?? "";
            if (string.IsNullOrEmpty(targetBody) && string.IsNullOrWhiteSpace(ent.WlLabel))
            {
                return false;
            }

            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc == null)
            {
                return false;
            }

            try
            {
                List<BodyGraph> graphs = GetOrBuildGraphs(session, partDoc, SafeComponentPath(comp));
                BodyGraph? graph = null;
                if (!string.IsNullOrEmpty(targetBody))
                {
                    foreach (BodyGraph g in graphs)
                    {
                        if (string.Equals(g.BodyName, targetBody, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(g.FullBodyName, targetBody, StringComparison.OrdinalIgnoreCase))
                        {
                            graph = g;
                            break;
                        }
                    }
                }
                else
                {
                    foreach (BodyGraph g in graphs)
                    {
                        if (ent.FaceIndex >= g.Nodes.Count)
                        {
                            continue;
                        }

                        FaceNode candidate = g.Nodes[ent.FaceIndex];
                        if (ent.Area > 0 && Math.Abs(candidate.Area - ent.Area) > AreaToleranceMm2)
                        {
                            continue;
                        }

                        graph = g;
                        break;
                    }
                }

                if (graph == null || ent.FaceIndex >= graph.Nodes.Count)
                {
                    return false;
                }

                FaceNode node = graph.Nodes[ent.FaceIndex];
                if (node?.FaceObject == null)
                {
                    return false;
                }

                if (ent.Area > 0 && Math.Abs(node.Area - ent.Area) > AreaToleranceMm2)
                {
                    detail = $"FaceIndex#{ent.FaceIndex} 面积不符 {node.Area:0.##}≠{ent.Area:0.##}";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(ent.FaceType)
                    && !FaceTypesCompatible(node.FaceType, ent.FaceType))
                {
                    detail = $"FaceIndex#{ent.FaceIndex} 面类型不符";
                    return false;
                }

                List<double[]> storedPoints = ent.Points ?? new List<double[]>();
                if (storedPoints.Count > 0)
                {
                    List<double[]> cloud = SampleFacePointCloud(node.FaceObject, comp, mathUtil, partLocal: true);
                    double pcScore = ScorePointCloud(storedPoints, cloud);
                    if (pcScore > PointCloudAcceptScoreMm2)
                    {
                        detail = $"FaceIndex#{ent.FaceIndex} 点云距过大 {Math.Sqrt(pcScore):F1}mm";
                        return false;
                    }

                    face = node.FaceObject;
                    detail = $"FaceIndex#{ent.FaceIndex} body={graph.BodyName} 距={Math.Sqrt(pcScore):F2}mm";
                    return true;
                }

                face = node.FaceObject;
                detail = $"FaceIndex#{ent.FaceIndex} body={graph.BodyName} 面积={node.Area:0.##}";
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static bool ValidateResolvedEntity(
            object entity,
            MateEntityGeometryRecord ent,
            Component2 comp,
            MathUtility? mathUtil,
            out string detail)
        {
            detail = "";
            if (entity is Face2 face)
            {
                double area = 0;
                try { area = face.GetArea() * 1.0e6; } catch { area = 0; }
                if (ent.Area > 0 && area > 0 && Math.Abs(area - ent.Area) > Math.Max(AreaToleranceMm2, ent.Area * 0.2))
                {
                    detail = $"面积不符 {area:0.##}≠{ent.Area:0.##}";
                    return false;
                }

                List<double[]> stored = ent.Points ?? new List<double[]>();
                if (stored.Count > 0)
                {
                    List<double[]> cloud = SampleFacePointCloud(face, comp, mathUtil, partLocal: true);
                    double score = ScorePointCloud(stored, cloud);
                    if (score > PointCloudAcceptScoreMm2)
                    {
                        detail = $"点云距过大 {Math.Sqrt(score):F1}mm";
                        return false;
                    }

                    detail = $"PersistRef→面 距={Math.Sqrt(score):F2}mm";
                    return true;
                }

                detail = $"PersistRef→面 面积={area:0.##}";
                return true;
            }

            if (entity is Edge || entity is Vertex)
            {
                detail = $"PersistRef→{entity.GetType().Name}";
                return true;
            }

            detail = $"PersistRef→{entity.GetType().Name}";
            return true;
        }

        private static List<BodyGraph> GetOrBuildGraphs(RestoreSession session, ModelDoc2 partDoc, string partPath)
        {
            string key = !string.IsNullOrWhiteSpace(partPath)
                ? partPath.Trim()
                : (partDoc.GetPathName()?.Trim() ?? "");
            if (string.IsNullOrEmpty(key))
            {
                key = $"doc:{RuntimeHelpers.GetHashCode(partDoc)}";
            }

            if (session.GraphsByPartPath.TryGetValue(key, out List<BodyGraph>? cached) && cached != null)
            {
                session.GraphCacheHits++;
                return cached;
            }

            List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);
            session.GraphsByPartPath[key] = graphs;
            session.GraphBuildCount++;
            return graphs;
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

        private static bool TryResolveTopologyFace(
            RestoreSession session,
            Component2 comp,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil,
            out Face2? face,
            out string detail)
        {
            face = null;
            detail = "";
            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc == null)
            {
                detail = "零件未加载";
                return false;
            }

            string targetBody = ent.BodyName?.Trim() ?? "";
            string targetWl = ent.WlLabel?.Trim() ?? "";
            double areaHint = ent.Area;
            int wlIterations = ent.WlIterations > 0 ? ent.WlIterations : 1;
            List<double[]> storedPoints = ent.Points ?? new List<double[]>();

            try
            {
                List<BodyGraph> graphs = GetOrBuildGraphs(session, partDoc, SafeComponentPath(comp));
                var targetGraphs = graphs.Where(graph =>
                {
                    if (string.IsNullOrEmpty(targetBody))
                    {
                        return true;
                    }

                    return string.Equals(graph.BodyName, targetBody, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(graph.FullBodyName, targetBody, StringComparison.OrdinalIgnoreCase);
                }).ToList();

                if (targetGraphs.Count == 0)
                {
                    targetGraphs = graphs;
                }

                foreach (BodyGraph graph in targetGraphs)
                {
                    WLGraphKernel.PerformWLIterations(graph, wlIterations);
                }

                var topologyCandidates = new List<FaceNode>();
                var areaCandidates = new List<FaceNode>();

                foreach (BodyGraph graph in targetGraphs)
                {
                    foreach (FaceNode node in graph.Nodes)
                    {
                        if (areaHint > 0 && Math.Abs(node.Area - areaHint) > AreaToleranceMm2)
                        {
                            continue;
                        }

                        areaCandidates.Add(node);

                        if (!string.IsNullOrEmpty(targetWl) && !WlLabelMatches(node, targetWl))
                        {
                            continue;
                        }

                        topologyCandidates.Add(node);
                    }
                }

                if (storedPoints.Count > 0)
                {
                    var searchPool = topologyCandidates.Count > 0
                        ? topologyCandidates
                        : areaCandidates;

                    if (searchPool.Count == 0)
                    {
                        detail = $"点云搜索无候选面 WL={targetWl} 面积≈{areaHint:0.##}";
                        return false;
                    }

                    FaceNode? bestNode = null;
                    double bestPcScore = double.MaxValue;
                    foreach (FaceNode node in searchPool)
                    {
                        List<double[]> cloud = SampleFacePointCloud(node.FaceObject, comp, mathUtil, partLocal: true);
                        double pcScore = ScorePointCloud(storedPoints, cloud);
                        if (pcScore < bestPcScore)
                        {
                            bestPcScore = pcScore;
                            bestNode = node;
                        }
                    }

                    if (bestNode == null)
                    {
                        detail = "点云未匹配到候选面";
                        return false;
                    }

                    face = bestNode.FaceObject;
                    string via = topologyCandidates.Count > 0 ? "拓扑+点云" : "面积+点云";
                    detail = $"{via} WL={bestNode.CurrentLabel} 面#{bestNode.Id} 距={Math.Sqrt(bestPcScore):F2}mm";
                    return true;
                }

                if (topologyCandidates.Count == 1)
                {
                    FaceNode chosen = topologyCandidates[0];
                    face = chosen.FaceObject;
                    detail = $"WL={chosen.CurrentLabel} 面#{chosen.Id} 面积={chosen.Area:0.##}";
                    return true;
                }

                if (topologyCandidates.Count == 0)
                {
                    detail = $"未找到 WL={targetWl} 面积≈{areaHint:0.##}（无点云无法消歧）";
                    return false;
                }

                detail = $"WL={targetWl} 有 {topologyCandidates.Count} 个候选面歧义，请重新标注以带点云";
                return false;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static bool WlLabelMatches(FaceNode node, string targetWl)
        {
            return string.Equals(node.CurrentLabel, targetWl, StringComparison.OrdinalIgnoreCase)
                || string.Equals(node.FaceType, targetWl, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>近乎完美匹配即可提前结束扫描（mm²）。</summary>
        private const double PointCloudPerfectScoreMm2 = 1e-6;

        private static bool TryResolveByPointCloud(
            RestoreSession session,
            Component2? preferredComp,
            List<Component2> components,
            MateEntityGeometryRecord ent,
            MathUtility? mathUtil,
            out Component2? bestComp,
            out object? bestEntity,
            out double bestScore,
            out string detail)
        {
            bestComp = null;
            bestEntity = null;
            bestScore = double.MaxValue;
            detail = "";

            List<double[]> stored = ent.Points ?? new List<double[]>();
            if (stored.Count == 0)
            {
                detail = "无点云数据（标注时未采到几何，请删除该配合后重新 register）";
                return false;
            }

            bool partLocal = !string.Equals(
                string.IsNullOrWhiteSpace(ent.PointCoordinateSpace) ? "part" : ent.PointCoordinateSpace.Trim(),
                "assembly",
                StringComparison.OrdinalIgnoreCase);

            // 已解析到具体组件时只扫它，避免再 FilterCandidate（远程拓扑库）拖慢点云
            var searchComps = new List<Component2>();
            string filterDetail = "";
            bool partIdentifiedByPreferred = preferredComp != null;
            if (preferredComp != null)
            {
                searchComps.Add(preferredComp);
                filterDetail = "已定位组件";
            }
            else
            {
                List<Component2> registeredPool = MateAnnotationTopologyPart.FilterCandidateComponents(
                    components,
                    ent,
                    out filterDetail);
                if (registeredPool.Count == 0)
                {
                    detail = filterDetail;
                    return false;
                }

                searchComps.AddRange(registeredPool);
                partIdentifiedByPreferred = registeredPool.Count == 1;
            }

            Component2? localBestComp = null;
            object? localBestEntity = null;
            double localBestScore = double.MaxValue;
            int sampled = 0;
            int compsFailedDoc = 0;
            int bodiesSeen = 0;
            int facesSeen = 0;
            string enumDiag = "";

            bool ScanOnce(bool ignoreAreaHint)
            {
                bool perfect = false;
                foreach (Component2 comp in searchComps)
                {
                    TryResolveLightweightComponent(comp);
                    foreach ((object entity, List<double[]> cloud, int bodyCount, int faceCount, string oneDiag) in
                             EnumerateEntityPointCloudsLazy(
                                 session, comp, ent, mathUtil, partLocal, ignoreAreaHint))
                    {
                        bodiesSeen = Math.Max(bodiesSeen, bodyCount);
                        facesSeen = Math.Max(facesSeen, faceCount);
                        if (string.IsNullOrEmpty(enumDiag) && !string.IsNullOrEmpty(oneDiag))
                        {
                            enumDiag = oneDiag;
                        }

                        if (cloud.Count == 0)
                        {
                            continue;
                        }

                        sampled++;
                        double score = ScorePointCloud(stored, cloud);
                        if (score < localBestScore)
                        {
                            localBestScore = score;
                            localBestComp = comp;
                            localBestEntity = entity;
                        }

                        if (localBestScore <= PointCloudPerfectScoreMm2)
                        {
                            perfect = true;
                            return true;
                        }
                    }

                    if (SafeGetModelDoc(comp) == null)
                    {
                        compsFailedDoc++;
                    }

                    if (localBestEntity != null && preferredComp != null)
                    {
                        return true;
                    }
                }

                return perfect || localBestEntity != null;
            }

            bool perfectHit = ScanOnce(ignoreAreaHint: false);
            if (perfectHit && localBestEntity != null && localBestScore <= PointCloudPerfectScoreMm2)
            {
                bestComp = localBestComp;
                bestEntity = localBestEntity;
                bestScore = localBestScore;
                detail = $"均方距 {Math.Sqrt(bestScore):F2} mm → {DescribeEntity(bestEntity)}";
                return true;
            }

            // 方程式改尺寸后面面积偏移大：放宽面积再扫一次
            if (localBestEntity == null && ent.Area > 0)
            {
                ScanOnce(ignoreAreaHint: true);
                if (localBestEntity != null)
                {
                    bestComp = localBestComp;
                    bestEntity = localBestEntity;
                    bestScore = localBestScore;
                    detail = $"均方距 {Math.Sqrt(bestScore):F2} mm（放宽面积）→ {DescribeEntity(bestEntity)}";
                    if (!partIdentifiedByPreferred && bestScore > PointCloudAcceptScoreMm2)
                    {
                        detail = $"最近距离过大 ({Math.Sqrt(bestScore):F1} mm)";
                        return false;
                    }

                    return true;
                }
            }

            if (localBestEntity == null)
            {
                detail = sampled == 0
                    ? $"未采样到候选几何（零件={searchComps.Count} 未加载={compsFailedDoc} body={bodiesSeen} face={facesSeen} type={ent.EntityType} area={ent.Area:0.##} {enumDiag}）"
                    : $"候选已扫但无一有效点云（sampled={sampled} body={bodiesSeen} face={facesSeen}）";
                return false;
            }

            bestComp = localBestComp;
            bestEntity = localBestEntity;
            bestScore = localBestScore;

            if (!partIdentifiedByPreferred && bestScore > PointCloudAcceptScoreMm2)
            {
                detail = $"最近距离过大 ({Math.Sqrt(bestScore):F1} mm)";
                return false;
            }

            detail = $"均方距 {Math.Sqrt(bestScore):F2} mm → {DescribeEntity(bestEntity)}";
            return true;
        }

        private static string FaceSampleCacheKey(Component2 comp, bool partLocal)
        {
            // 零件坐标系采样可按文件路径共享；装配坐标系必须按实例名区分
            if (partLocal)
            {
                string path = SafeComponentPath(comp);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return "part|" + path;
                }
            }

            string name = comp.Name2?.Trim() ?? "";
            return "inst|" + (string.IsNullOrEmpty(name) ? Guid.NewGuid().ToString("N") : name);
        }

        private static List<CachedFaceSample> GetOrBuildFaceSamples(
            RestoreSession session,
            Component2 comp,
            bool partLocal)
        {
            string key = FaceSampleCacheKey(comp, partLocal);
            if (session.FaceSamplesByPartPath.TryGetValue(key, out List<CachedFaceSample>? cached)
                && cached != null)
            {
                session.FaceSampleCacheHits++;
                return cached;
            }

            // 只建面索引（面积/类型），点云按需采样，避免首击就扫完全部 UV
            var samples = new List<CachedFaceSample>();
            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc != null && partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                PartDoc part = (PartDoc)partDoc;
                object[]? bodies = CoerceObjectArray(part.GetBodies2((int)swBodyType_e.swSolidBody, false));
                if (bodies == null || bodies.Length == 0)
                {
                    bodies = CoerceObjectArray(part.GetBodies2((int)swBodyType_e.swAllBodies, false));
                }

                if (bodies != null)
                {
                    foreach (object bodyObj in bodies)
                    {
                        if (bodyObj is not Body2 body)
                        {
                            continue;
                        }

                        string bodyName = "";
                        try { bodyName = body.Name?.Trim() ?? ""; }
                        catch { bodyName = ""; }

                        foreach (Face2 face in EnumerateBodyFaces(body))
                        {
                            double area = 0;
                            try { area = face.GetArea() * 1.0e6; }
                            catch { area = 0; }

                            double[]? centroid = null;
                            try
                            {
                                Surface? surf = face.GetSurface() as Surface;
                                double[]? uv = face.GetUVBounds() as double[];
                                double[]? mid = TrySampleFaceCenterPoint(face, surf, uv);
                                if (mid != null && mid.Length >= 3)
                                {
                                    centroid = ToStoredPoint(mid[0], mid[1], mid[2], comp, null, partLocal);
                                }
                            }
                            catch
                            {
                                centroid = null;
                            }

                            samples.Add(new CachedFaceSample
                            {
                                Face = face,
                                AreaMm2 = area,
                                FaceType = SafeDescribeFaceType(face),
                                BodyName = bodyName,
                                CentroidPartLocal = centroid,
                                CloudPartLocal = null
                            });
                        }
                    }
                }
            }

            session.FaceSamplesByPartPath[key] = samples;
            session.FaceSampleBuildCount++;
            return samples;
        }

        private static List<double[]> EnsureFaceCloudSampled(
            CachedFaceSample sample,
            Component2 comp,
            MathUtility? mathUtil,
            bool partLocal)
        {
            if (sample.CloudPartLocal != null)
            {
                return sample.CloudPartLocal;
            }

            List<double[]> cloud = SampleFacePointCloud(sample.Face, comp, mathUtil, partLocal);
            sample.CloudPartLocal = cloud;
            return cloud;
        }

        private static IEnumerable<(object Entity, List<double[]> Cloud, int BodyCount, int FaceCount, string Diag)>
            EnumerateEntityPointCloudsLazy(
                RestoreSession session,
                Component2 comp,
                MateEntityGeometryRecord ent,
                MathUtility? mathUtil,
                bool partLocal,
                bool ignoreAreaHint)
        {
            ModelDoc2? partDoc = SafeGetModelDoc(comp);
            if (partDoc == null)
            {
                yield return (null!, new List<double[]>(), 0, 0, "partDoc=null");
                yield break;
            }

            string entityTypeHint = ent.EntityType?.Trim() ?? "";
            int storedPointCount = ent.Points?.Count ?? 0;
            bool hasFaceHints = !string.IsNullOrWhiteSpace(ent.BodyName)
                || ent.Area > 0
                || !string.IsNullOrWhiteSpace(ent.FaceType)
                || storedPointCount > 1;

            bool typeVertex = entityTypeHint.IndexOf("VERTEX", StringComparison.OrdinalIgnoreCase) >= 0;
            bool typeEdge = entityTypeHint.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) >= 0;
            bool typeFace = entityTypeHint.IndexOf("FACE", StringComparison.OrdinalIgnoreCase) >= 0;
            bool typeDatum = entityTypeHint.IndexOf("DATUM", StringComparison.OrdinalIgnoreCase) >= 0
                || (entityTypeHint.IndexOf("PLANE", StringComparison.OrdinalIgnoreCase) >= 0 && !typeFace);

            // 单点且无面提示 → 按顶点快路径（不扫面 UV）
            bool vertexLike = typeVertex
                || (storedPointCount == 1 && !typeFace && !typeEdge && !typeDatum && !hasFaceHints);

            bool wantFace = !vertexLike
                && (typeFace
                    || typeDatum
                    || hasFaceHints
                    || (string.IsNullOrEmpty(entityTypeHint) && storedPointCount > 1));
            bool wantEdge = !vertexLike
                && (typeEdge
                    || (string.IsNullOrEmpty(entityTypeHint) && !hasFaceHints && !typeVertex));
            bool wantVertex = vertexLike
                || (typeVertex && !hasFaceHints)
                || (string.IsNullOrEmpty(entityTypeHint) && storedPointCount <= 1 && !hasFaceHints);

            int docType = -1;
            try { docType = partDoc.GetType(); }
            catch { docType = -1; }

            if (docType < 0)
            {
                yield return (null!, new List<double[]>(), 0, 0, "GetType失败");
                yield break;
            }

            if (docType != (int)swDocumentTypes_e.swDocPART)
            {
                yield return (null!, new List<double[]>(), 0, 0, $"docType={docType}");
                yield break;
            }

            double areaHint = ignoreAreaHint ? 0 : ent.Area;
            double areaTol = areaHint > 0 ? Math.Max(AreaToleranceMm2, areaHint * 0.25) : 0;
            string targetBody = ent.BodyName?.Trim() ?? "";
            int areaFiltered = 0;
            int yielded = 0;
            int bodyCount = 0;
            int faceCount = 0;

            if (wantFace)
            {
                List<CachedFaceSample> samples = GetOrBuildFaceSamples(session, comp, partLocal);
                bodyCount = 1;
                faceCount = samples.Count;
                double[]? storedCentroid = ComputePointCloudCentroid(ent.Points);
                // 质心预筛：距存储点云质心过远的面跳过全量 UV（accept≈20mm → 预筛 80mm）
                double centroidRejectMm2 = PointCloudAcceptScoreMm2 * 16.0;

                List<CachedFaceSample> ordered = samples
                    .Select(s =>
                    {
                        double areaDelta = areaHint > 0 && s.AreaMm2 > 0
                            ? Math.Abs(s.AreaMm2 - areaHint)
                            : 0;
                        int bodyRank = 1;
                        if (!string.IsNullOrEmpty(targetBody)
                            && (string.Equals(s.BodyName, targetBody, StringComparison.OrdinalIgnoreCase)
                                || (!string.IsNullOrEmpty(s.BodyName)
                                    && (targetBody.IndexOf(s.BodyName, StringComparison.OrdinalIgnoreCase) >= 0
                                        || s.BodyName.IndexOf(targetBody, StringComparison.OrdinalIgnoreCase) >= 0))))
                        {
                            bodyRank = 0;
                        }

                        double centroidDist = storedCentroid != null && s.CentroidPartLocal != null
                            ? Dist2(storedCentroid, s.CentroidPartLocal)
                            : double.MaxValue;
                        return (Sample: s, BodyRank: bodyRank, AreaDelta: areaDelta, CentroidDist: centroidDist);
                    })
                    .OrderBy(x => x.BodyRank)
                    .ThenBy(x => x.CentroidDist)
                    .ThenBy(x => x.AreaDelta)
                    .Select(x => x.Sample)
                    .ToList();

                foreach (CachedFaceSample sample in ordered)
                {
                    if (areaHint > 0
                        && sample.AreaMm2 > 0
                        && Math.Abs(sample.AreaMm2 - areaHint) > areaTol)
                    {
                        areaFiltered++;
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(ent.FaceType)
                        && !FaceTypesCompatible(sample.FaceType, ent.FaceType))
                    {
                        continue;
                    }

                    if (storedCentroid != null
                        && sample.CentroidPartLocal != null
                        && Dist2(storedCentroid, sample.CentroidPartLocal) > centroidRejectMm2)
                    {
                        continue;
                    }

                    List<double[]> cloud = EnsureFaceCloudSampled(sample, comp, mathUtil, partLocal);
                    if (cloud.Count == 0)
                    {
                        continue;
                    }

                    yielded++;
                    yield return (sample.Face, cloud, bodyCount, faceCount, "");
                }
            }

            if (wantEdge || wantVertex)
            {
                PartDoc part = (PartDoc)partDoc;
                object[]? bodies = CoerceObjectArray(part.GetBodies2((int)swBodyType_e.swSolidBody, false));
                if (bodies == null || bodies.Length == 0)
                {
                    bodies = CoerceObjectArray(part.GetBodies2((int)swBodyType_e.swAllBodies, false));
                }

                if (bodies != null)
                {
                    bodyCount = Math.Max(bodyCount, bodies.Length);
                    foreach (object bodyObj in bodies)
                    {
                        if (bodyObj is not Body2 body)
                        {
                            continue;
                        }

                        if (wantEdge)
                        {
                            object[]? edges = CoerceObjectArray(body.GetEdges());
                            if (edges != null)
                            {
                                foreach (object eObj in edges)
                                {
                                    if (eObj is Edge edge)
                                    {
                                        List<double[]> cloud = SampleEdgePointCloud(edge, comp, mathUtil, partLocal);
                                        if (cloud.Count > 0)
                                        {
                                            yielded++;
                                            yield return (edge, cloud, bodyCount, faceCount, "");
                                        }
                                    }
                                }
                            }
                        }

                        if (wantVertex)
                        {
                            object[]? verts = CoerceObjectArray(body.GetVertices());
                            if (verts != null)
                            {
                                foreach (object vObj in verts)
                                {
                                    if (vObj is Vertex vertex)
                                    {
                                        double[]? pt = SafeVertexPoint(vertex, comp, mathUtil, partLocal);
                                        if (pt != null)
                                        {
                                            yielded++;
                                            yield return (vertex, new List<double[]> { pt }, bodyCount, faceCount, "");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (yielded == 0)
            {
                yield return (null!, new List<double[]>(), bodyCount, faceCount,
                    $"wantFace={wantFace} areaFiltered={areaFiltered}");
            }
        }

        private static IEnumerable<Face2> EnumerateBodyFaces(Body2 body)
        {
            object[]? faces = CoerceObjectArray(body.GetFaces());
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

            // GetFaces 空时回退 GetFirstFace 链
            Face2? cursor = null;
            try { cursor = body.GetFirstFace() as Face2; }
            catch { cursor = null; }

            int guard = 0;
            while (cursor != null && guard++ < 10000)
            {
                yield return cursor;
                Face2? next = null;
                try { next = cursor.GetNextFace() as Face2; }
                catch { next = null; }
                cursor = next;
            }
        }

        private static bool FaceTypesCompatible(string actual, string expected)
        {
            if (string.IsNullOrWhiteSpace(expected))
            {
                return true;
            }

            if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // FaceGraphBuilder 用中文，点云标注用英文
            string a = actual.Trim();
            string e = expected.Trim();
            if ((a == "平面" || a.Equals("Plane", StringComparison.OrdinalIgnoreCase))
                && (e == "平面" || e.Equals("Plane", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if ((a == "圆柱面" || a.Equals("Cylinder", StringComparison.OrdinalIgnoreCase))
                && (e == "圆柱面" || e.Equals("Cylinder", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return false;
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

        private static string SafeDescribeFaceType(Face2 face)
        {
            try
            {
                Surface? surf = face.GetSurface() as Surface;
                if (surf == null)
                {
                    return "";
                }

                if (surf.IsPlane()) return "Plane";
                if (surf.IsCylinder()) return "Cylinder";
                if (surf.IsCone()) return "Cone";
                if (surf.IsSphere()) return "Sphere";
                if (surf.IsTorus()) return "Torus";
                return "Other";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>在特征树中选中指定名称的配合（便于核对）。</summary>
        public static bool TrySelectMateByName(ModelDoc2 assemblyDoc, string mateName, out string? error)
        {
            error = null;
            if (assemblyDoc == null || string.IsNullOrWhiteSpace(mateName))
            {
                error = "装配体或配合名为空";
                return false;
            }

            Feature? feat = FindMateFeatureByName(assemblyDoc, mateName.Trim());
            if (feat == null)
            {
                error = $"未找到配合「{mateName.Trim()}」";
                return false;
            }

            try
            {
                assemblyDoc.ClearSelection2(true);
                if (!feat.Select2(true, 0))
                {
                    error = "Select2 失败";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>列出当前装配体根级配合组中的全部配合（含类型/抑制/错误码）。</summary>
        public static List<AssemblyMateListItem> ListAssemblyMates(ModelDoc2 assemblyDoc)
        {
            var result = new List<AssemblyMateListItem>();
            if (assemblyDoc == null || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return result;
            }

            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; }
            catch { feat = null; }

            while (feat != null)
            {
                CollectAssemblyMateItemsRecursive(feat, result);
                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; }
                catch { next = null; }
                feat = next;
            }

            return result;
        }

        private static void CollectAssemblyMateItemsRecursive(Feature feat, List<AssemblyMateListItem> result)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2 mate)
                {
                    int err = 0;
                    try { err = feat.GetErrorCode2(out _); }
                    catch { err = 0; }

                    bool suppressed = false;
                    try { suppressed = feat.IsSuppressed(); }
                    catch { suppressed = false; }

                    string typeName = "";
                    try { typeName = ((swMateType_e)mate.Type).ToString(); }
                    catch { typeName = mate.Type.ToString(); }

                    string alignName = "";
                    try { alignName = ((swMateAlign_e)mate.Alignment).ToString(); }
                    catch { alignName = mate.Alignment.ToString(); }

                    result.Add(new AssemblyMateListItem
                    {
                        Name = feat.Name?.Trim() ?? "",
                        MateType = typeName,
                        Alignment = alignName,
                        Suppressed = suppressed,
                        ErrorCode = err,
                        IsError = err != 0
                    });
                }
            }
            catch
            {
                // ignore
            }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; }
            catch { sub = null; }

            while (sub != null)
            {
                CollectAssemblyMateItemsRecursive(sub, result);
                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; }
                catch { next = null; }
                sub = next;
            }
        }

        private static HashSet<string> CollectExistingMateNames(ModelDoc2 assemblyDoc)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AssemblyMateListItem item in ListAssemblyMates(assemblyDoc))
            {
                if (!string.IsNullOrWhiteSpace(item.Name))
                {
                    names.Add(item.Name);
                }
            }

            return names;
        }

        /// <summary>按特征名删除装配体中的配合（用于指定 mateNames 强制重建）。</summary>
        private static bool TryDeleteMateFeatureByName(ModelDoc2 assemblyDoc, string mateName)
        {
            if (assemblyDoc == null || string.IsNullOrWhiteSpace(mateName))
            {
                return false;
            }

            Feature? feat = FindMateFeatureByName(assemblyDoc, mateName.Trim());
            if (feat == null)
            {
                return false;
            }

            try
            {
                assemblyDoc.ClearSelection2(true);
                if (!feat.Select2(false, 0))
                {
                    return false;
                }

                assemblyDoc.EditDelete();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MateAnnotationRestorer] 删除配合「{mateName}」失败：{ex.Message}");
                return false;
            }
        }

        private static Feature? FindMateFeatureByName(ModelDoc2 assemblyDoc, string mateName)
        {
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; }
            catch { feat = null; }

            while (feat != null)
            {
                Feature? found = FindMateFeatureByNameRecursive(feat, mateName);
                if (found != null)
                {
                    return found;
                }

                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; }
                catch { next = null; }
                feat = next;
            }

            return null;
        }

        private static Feature? FindMateFeatureByNameRecursive(Feature feat, string mateName)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2
                    && string.Equals(feat.Name?.Trim(), mateName, StringComparison.OrdinalIgnoreCase))
                {
                    return feat;
                }
            }
            catch
            {
                // ignore
            }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; }
            catch { sub = null; }

            while (sub != null)
            {
                Feature? found = FindMateFeatureByNameRecursive(sub, mateName);
                if (found != null)
                {
                    return found;
                }

                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; }
                catch { next = null; }
                sub = next;
            }

            return null;
        }

        private static double ScorePointCloud(List<double[]> stored, List<double[]> candidate)
        {
            if (stored.Count == 0 || candidate.Count == 0)
            {
                return double.MaxValue;
            }

            double sum = 0;
            int counted = 0;
            foreach (double[] p in stored)
            {
                if (p == null || p.Length < 3)
                {
                    continue;
                }

                double minD = double.MaxValue;
                foreach (double[] q in candidate)
                {
                    if (q == null || q.Length < 3)
                    {
                        continue;
                    }

                    minD = Math.Min(minD, Dist2(p, q));
                }

                if (minD < double.MaxValue)
                {
                    sum += minD;
                    counted++;
                }
            }

            return counted > 0 ? sum / counted : double.MaxValue;
        }

        private static double[]? ComputePointCloudCentroid(List<double[]>? points)
        {
            if (points == null || points.Count == 0)
            {
                return null;
            }

            double sx = 0, sy = 0, sz = 0;
            int n = 0;
            foreach (double[] p in points)
            {
                if (p == null || p.Length < 3)
                {
                    continue;
                }

                sx += p[0];
                sy += p[1];
                sz += p[2];
                n++;
            }

            return n == 0 ? null : new[] { sx / n, sy / n, sz / n };
        }

        private static double Dist2(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return dx * dx + dy * dy + dz * dz;
        }

        private static bool TryCreateMate(
            SldWorks swApp,
            ModelDoc2 asmModel,
            AssemblyDoc asmDoc,
            RegisteredMateRecord mate,
            List<(Component2 Comp, object PartEntity, MateEntityResolveResult Meta)> entities,
            out string? error)
        {
            error = null;
            SelectionMgr? selMgr = asmModel.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                error = "无法获取 SelectionMgr";
                return false;
            }

            if (!TryParseMateType(mate.MateType, out int mateType))
            {
                mateType = (int)swMateType_e.swMateCOINCIDENT;
            }

            if (!TryParseMateAlign(mate.Alignment, out int align))
            {
                align = (int)swMateAlign_e.swMateAlignALIGNED;
            }

            // 槽口配合：两侧均用 Mark=1（与 AddMate5 文档一致）；其它配合用递增 mark
            bool slotMate = mateType == (int)swMateType_e.swMateSLOT;
            asmModel.ClearSelection2(true);

            int mark = 1;
            var asmEntities = new List<object>();
            foreach ((Component2 comp, object partEntity, _) in entities)
            {
                object? asmEntity = null;
                try
                {
                    asmEntity = comp.GetCorresponding((Entity)partEntity);
                }
                catch (Exception ex)
                {
                    error = $"GetCorresponding 失败：{ex.Message}";
                    return false;
                }

                if (asmEntity == null)
                {
                    error = "GetCorresponding 返回空";
                    return false;
                }

                asmEntities.Add(asmEntity);

                SelectData? selData = null;
                try
                {
                    selData = selMgr.CreateSelectData();
                    selData.Mark = slotMate ? 1 : mark;
                }
                catch
                {
                    selData = null;
                }

                bool selected;
                try
                {
                    selected = ((Entity)asmEntity).Select4(mark > 1, selData);
                }
                catch (Exception ex)
                {
                    error = $"Select4 失败：{ex.Message}";
                    return false;
                }

                if (!selected)
                {
                    error = "Select4 未选中实体";
                    return false;
                }

                mark++;
            }

            Feature? mateFeat = null;
            // 槽口等机械配合优先 CreateMate + SlotMateFeatureData
            if (slotMate)
            {
                Console.WriteLine("[MateAnnotationRestorer] 使用 CreateMate(SLOT/槽中心)");
                if (!TryCreateSlotMate(asmDoc, asmModel, selMgr, align, asmEntities, out mateFeat, out error))
                {
                    asmModel.ClearSelection2(true);
                    return false;
                }
            }
            else
            {
                Console.WriteLine($"[MateAnnotationRestorer] 使用 AddMate5 type={(swMateType_e)mateType}");
                double distM = 0;
                double angleRad = 0;
                if (mateType == (int)swMateType_e.swMateDISTANCE && mate.MateValue.HasValue)
                {
                    distM = mate.MateValue.Value / 1000.0;
                }
                else if (mateType == (int)swMateType_e.swMateANGLE && mate.MateValue.HasValue)
                {
                    angleRad = mate.MateValue.Value * Math.PI / 180.0;
                }

                int mateErr = 0;
                try
                {
                    mateFeat = asmDoc.AddMate5(
                        mateType,
                        align,
                        false,
                        distM,
                        0,
                        0,
                        0,
                        0,
                        angleRad,
                        0,
                        0,
                        false,
                        false,
                        0,
                        out mateErr) as Feature;
                }
                catch (Exception ex)
                {
                    error = $"AddMate5 异常：{ex.Message}";
                    asmModel.ClearSelection2(true);
                    return false;
                }

                if (mateFeat == null)
                {
                    error = $"AddMate5 失败 ErrorStatus={mateErr} ({FormatAddMateError(mateErr)})";
                    asmModel.ClearSelection2(true);
                    return false;
                }
            }

            asmModel.ClearSelection2(true);

            try
            {
                if (!string.IsNullOrWhiteSpace(mate.MateName))
                {
                    mateFeat.Name = mate.MateName.Trim();
                }
            }
            catch
            {
                // 名称冲突时保留 SW 自动命名
            }

            // 重建放到整批配合结束后一次性 EditRebuild3，避免每条配合都全装重建
            return true;
        }

        /// <summary>
        /// 槽口配合（含槽中心）：CreateMate(SLOT) → 对调实体 → AddMate5 → 同心回退。
        /// </summary>
        private static bool TryCreateSlotMate(
            AssemblyDoc asmDoc,
            ModelDoc2 asmModel,
            SelectionMgr selMgr,
            int align,
            List<object> asmEntities,
            out Feature? mateFeat,
            out string? error)
        {
            mateFeat = null;
            error = null;

            object? e1 = asmEntities.Count > 0 ? asmEntities[0] : null;
            object? e2 = asmEntities.Count > 1 ? asmEntities[1] : null;
            if (e1 == null || e2 == null)
            {
                try
                {
                    e1 ??= selMgr.GetSelectedObject6(1, -1);
                    e2 ??= selMgr.GetSelectedObject6(2, -1);
                }
                catch (Exception ex)
                {
                    error = $"读取槽口选中实体失败：{ex.Message}";
                    return false;
                }
            }

            if (e1 == null || e2 == null)
            {
                error = "槽口配合需要选中 2 个实体（槽侧 + 拉铆螺母侧）";
                return false;
            }

            Console.WriteLine(
                $"[MateAnnotationRestorer] 槽口实体类型：{DescribeEntity(e1)} + {DescribeEntity(e2)}");

            int[] constraints =
            {
                (int)swSlotMateConstraintOptions_e.swSlotMateConstraintOption_Centered,
                (int)swSlotMateConstraintOptions_e.swSlotMateConstraintOption_Free
            };

            object[][] orders =
            {
                new[] { e1, e2 },
                new[] { e2, e1 }
            };

            foreach (object[] order in orders)
            {
                foreach (int constraint in constraints)
                {
                    if (TryCreateSlotMateOnce(asmDoc, order, align, constraint, out mateFeat))
                    {
                        return true;
                    }
                }
            }

            // 部分版本仍可用 AddMate5(SLOT)
            try
            {
                ReselectMateEntities(asmModel, selMgr, e1, e2, markBothOne: true);
                int mateErr = 0;
                mateFeat = asmDoc.AddMate5(
                    (int)swMateType_e.swMateSLOT,
                    align,
                    false,
                    0, 0, 0, 0, 0, 0, 0, 0,
                    false,
                    false,
                    0,
                    out mateErr) as Feature;
                if (mateFeat != null)
                {
                    Console.WriteLine($"[MateAnnotationRestorer] 槽口 AddMate5 成功 err={mateErr}");
                    return true;
                }

                Console.WriteLine($"[MateAnnotationRestorer] 槽口 AddMate5 失败 err={mateErr} ({FormatAddMateError(mateErr)})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MateAnnotationRestorer] 槽口 AddMate5 异常：{ex.Message}");
            }

            // 最后回退同心（螺栓/拉铆在槽内仍可大致定位；失去沿槽滑动自由度）
            if (IsCylinderEntity(e1) && IsCylinderEntity(e2))
            {
                try
                {
                    ReselectMateEntities(asmModel, selMgr, e1, e2, markBothOne: false);
                    int mateErr = 0;
                    mateFeat = asmDoc.AddMate5(
                        (int)swMateType_e.swMateCONCENTRIC,
                        align,
                        false,
                        0, 0, 0, 0, 0, 0, 0, 0,
                        false,
                        false,
                        0,
                        out mateErr) as Feature;
                    if (mateFeat != null)
                    {
                        Console.WriteLine("[MateAnnotationRestorer] 槽口回退为同心配合");
                        error = null;
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MateAnnotationRestorer] 槽口同心回退异常：{ex.Message}");
                }
            }

            error = "CreateMate(SLOT)/AddMate5/同心均未建成（请确认槽面与圆柱面）";
            return false;
        }

        private static bool TryCreateSlotMateOnce(
            AssemblyDoc asmDoc,
            object[] entities,
            int align,
            int constraint,
            out Feature? mateFeat)
        {
            mateFeat = null;
            object? mateDataObj;
            try
            {
                mateDataObj = asmDoc.CreateMateData((int)swMateType_e.swMateSLOT);
            }
            catch
            {
                return false;
            }

            if (mateDataObj is not SlotMateFeatureData slotData)
            {
                return false;
            }

            try
            {
                // COM 数组：部分 SW 版本需要 DispatchWrapper
                slotData.EntitiesToMate = new object[]
                {
                    new System.Runtime.InteropServices.DispatchWrapper(entities[0]),
                    new System.Runtime.InteropServices.DispatchWrapper(entities[1])
                };
                slotData.MateAlignment = align;
                slotData.Constraint = constraint;
                slotData.FlipDirection = align == (int)swMateAlign_e.swMateAlignANTI_ALIGNED;
                mateFeat = asmDoc.CreateMate(slotData) as Feature;
            }
            catch
            {
                mateFeat = null;
            }

            if (mateFeat != null)
            {
                return true;
            }

            // 再试裸 object[]（无 DispatchWrapper）
            try
            {
                mateDataObj = asmDoc.CreateMateData((int)swMateType_e.swMateSLOT);
                if (mateDataObj is SlotMateFeatureData slotData2)
                {
                    slotData2.EntitiesToMate = entities;
                    slotData2.MateAlignment = align;
                    slotData2.Constraint = constraint;
                    slotData2.FlipDirection = align == (int)swMateAlign_e.swMateAlignANTI_ALIGNED;
                    mateFeat = asmDoc.CreateMate(slotData2) as Feature;
                }
            }
            catch
            {
                mateFeat = null;
            }

            return mateFeat != null;
        }

        private static void ReselectMateEntities(
            ModelDoc2 asmModel,
            SelectionMgr selMgr,
            object e1,
            object e2,
            bool markBothOne)
        {
            asmModel.ClearSelection2(true);
            for (int i = 0; i < 2; i++)
            {
                object ent = i == 0 ? e1 : e2;
                SelectData? selData = null;
                try
                {
                    selData = selMgr.CreateSelectData();
                    selData.Mark = markBothOne ? 1 : (i + 1);
                }
                catch
                {
                    selData = null;
                }

                try
                {
                    ((Entity)ent).Select4(i > 0, selData);
                }
                catch
                {
                    // ignore
                }
            }
        }

        private static bool IsCylinderEntity(object entity)
        {
            try
            {
                if (entity is Face2 face)
                {
                    Surface? surf = face.GetSurface() as Surface;
                    return surf != null && surf.IsCylinder();
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        /// <summary>
        /// SolidWorks AddMate5 的 ErrorStatus：1 = NoError（成功），0 = 未知错误，其余为具体失败原因。
        /// </summary>
        private static string FormatAddMateError(int mateErr)
        {
            try
            {
                if (Enum.IsDefined(typeof(swAddMateError_e), mateErr))
                {
                    return ((swAddMateError_e)mateErr).ToString();
                }
            }
            catch
            {
                // ignore
            }

            return "未知";
        }

        private static bool TryParseMateType(string raw, out int mateType)
        {
            mateType = (int)swMateType_e.swMateCOINCIDENT;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string key = raw.Trim();
            try
            {
                // 模板存的是完整枚举名 swMateSLOT / swMateCOINCIDENT
                if (Enum.TryParse(key, ignoreCase: true, out swMateType_e parsed)
                    && Enum.IsDefined(typeof(swMateType_e), parsed))
                {
                    mateType = (int)parsed;
                    return true;
                }

                // 兼容短名：SLOT / COINCIDENT
                if (!key.StartsWith("swMate", StringComparison.OrdinalIgnoreCase)
                    && Enum.TryParse("swMate" + key, ignoreCase: true, out parsed)
                    && Enum.IsDefined(typeof(swMateType_e), parsed))
                {
                    mateType = (int)parsed;
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static bool TryParseMateAlign(string raw, out int align)
        {
            align = (int)swMateAlign_e.swMateAlignALIGNED;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            try
            {
                if (Enum.TryParse(raw.Trim(), true, out swMateAlign_e parsed))
                {
                    align = (int)parsed;
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static string DescribeEntity(object entity)
        {
            if (entity is Face2)
            {
                return "面";
            }

            if (entity is Edge)
            {
                return "边";
            }

            if (entity is Vertex)
            {
                return "顶点";
            }

            return entity.GetType().Name;
        }

        private static ModelDoc2? SafeGetModelDoc(Component2 comp)
        {
            try
            {
                if (comp.IsLoaded())
                {
                    ModelDoc2? loaded = comp.GetModelDoc2() as ModelDoc2;
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                return comp.GetModelDoc2() as ModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        private static List<double[]> SampleFacePointCloud(Face2 face, Component2? comp, MathUtility? mathUtil, bool partLocal)
        {
            var points = new List<double[]>();
            try
            {
                Surface? surf = face.GetSurface() as Surface;
                double[]? uv = null;
                try { uv = face.GetUVBounds() as double[]; }
                catch { uv = null; }

                if (surf != null && uv != null && uv.Length >= 4)
                {
                    int grid = Math.Max(2, PointCloudGridSize);
                    for (int iu = 0; iu < grid; iu++)
                    {
                        double u = grid == 1 ? uv[0] : uv[0] + (uv[1] - uv[0]) * iu / (grid - 1);
                        for (int iv = 0; iv < grid; iv++)
                        {
                            double v = grid == 1 ? uv[2] : uv[2] + (uv[3] - uv[2]) * iv / (grid - 1);
                            double[]? eval = null;
                            try { eval = surf.Evaluate(u, v, 0, 0) as double[]; }
                            catch { eval = null; }
                            if (eval == null || eval.Length < 3)
                            {
                                continue;
                            }

                            double[]? pt = ToStoredPoint(eval[0], eval[1], eval[2], comp, mathUtil, partLocal);
                            if (pt != null)
                            {
                                points.Add(pt);
                            }
                        }
                    }
                }

                // UV 采样失败时：用面中心最近点兜底（管件/切除面常见）
                if (points.Count == 0)
                {
                    double[]? mid = TrySampleFaceCenterPoint(face, surf, uv);
                    if (mid != null)
                    {
                        double[]? pt = ToStoredPoint(mid[0], mid[1], mid[2], comp, mathUtil, partLocal);
                        if (pt != null)
                        {
                            points.Add(pt);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationRestorer.SampleFacePointCloud: {ex.Message}");
            }

            return points;
        }

        private static double[]? TrySampleFaceCenterPoint(Face2 face, Surface? surf, double[]? uv)
        {
            try
            {
                if (surf != null && uv != null && uv.Length >= 4)
                {
                    double u = 0.5 * (uv[0] + uv[1]);
                    double v = 0.5 * (uv[2] + uv[3]);
                    double[]? eval = surf.Evaluate(u, v, 0, 0) as double[];
                    if (eval != null && eval.Length >= 3)
                    {
                        object? closest = face.GetClosestPointOn(eval[0], eval[1], eval[2]);
                        double[]? cp = closest as double[];
                        if (cp != null && cp.Length >= 3)
                        {
                            return new[] { cp[0], cp[1], cp[2] };
                        }

                        return new[] { eval[0], eval[1], eval[2] };
                    }
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                // 任意参数点
                double[]? eval = surf?.Evaluate(0, 0, 0, 0) as double[];
                if (eval != null && eval.Length >= 3)
                {
                    object? closest = face.GetClosestPointOn(eval[0], eval[1], eval[2]);
                    double[]? cp = closest as double[];
                    if (cp != null && cp.Length >= 3)
                    {
                        return new[] { cp[0], cp[1], cp[2] };
                    }
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static List<double[]> SampleEdgePointCloud(Edge edge, Component2? comp, MathUtility? mathUtil, bool partLocal)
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

                    double[]? pt = ToStoredPoint(eval[0], eval[1], eval[2], comp, mathUtil, partLocal);
                    if (pt != null)
                    {
                        points.Add(pt);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationRestorer.SampleEdgePointCloud: {ex.Message}");
            }

            return points;
        }

        private static double[]? SafeVertexPoint(Vertex vertex, Component2? comp, MathUtility? mathUtil, bool partLocal)
        {
            try
            {
                double[] pt = (double[])vertex.GetPoint();
                if (pt == null || pt.Length < 3)
                {
                    return null;
                }

                return ToStoredPoint(pt[0], pt[1], pt[2], comp, mathUtil, partLocal);
            }
            catch
            {
                return null;
            }
        }

        private static double[]? ToStoredPoint(
            double x,
            double y,
            double z,
            Component2? comp,
            MathUtility? mathUtil,
            bool partLocal)
        {
            if (partLocal)
            {
                return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
            }

            return TransformPartPointToAssembly(x, y, z, comp, mathUtil);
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
                    // Transform2 is relative to the component's immediate parent.
                    // Point-cloud matching is performed in the active/root assembly
                    // context, so nested components must include the full hierarchy.
                    MathTransform? xform = comp.GetTotalTransform(false) as MathTransform;
                    if (xform == null)
                    {
                        // Keep compatibility with older SolidWorks/API states where
                        // GetTotalTransform may temporarily return null.
                        xform = comp.Transform2 as MathTransform;
                    }
                    if (xform != null)
                    {
                        mp = mp.MultiplyTransform(xform) as MathPoint;
                    }
                }

                double[] data = (double[])mp.ArrayData;
                if (data == null || data.Length < 3)
                {
                    return null;
                }

                return new[] { Math.Round(data[0] * 1000, 3), Math.Round(data[1] * 1000, 3), Math.Round(data[2] * 1000, 3) };
            }
            catch
            {
                return new[] { Math.Round(x * 1000, 3), Math.Round(y * 1000, 3), Math.Round(z * 1000, 3) };
            }
        }
    }
}
