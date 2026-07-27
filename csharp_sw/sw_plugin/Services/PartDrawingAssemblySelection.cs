using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图 BOM 名称 ↔ 装配体组件选中（Electron 桥接与任务窗格共用）。
    /// </summary>
    public static class PartDrawingAssemblySelection
    {
        private static readonly object IndexLock = new object();
        private static readonly Dictionary<string, AssemblySelectionIndex> IndexByAssemblyPath =
            new Dictionary<string, AssemblySelectionIndex>(StringComparer.OrdinalIgnoreCase);

        private sealed class AssemblySelectionIndex
        {
            public Dictionary<string, string> BomKeyToComponentName2 { get; } =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, string> PartPathToComponentName2 { get; } =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>刷新 BOM / 出图状态后预热索引，避免点行时首次 <c>GetComponents(true)</c>。</summary>
        public static void WarmIndex(SldWorks app, ModelDoc2 assemblyModel)
        {
            if (app == null || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return;
            }

            string asmPath = assemblyModel.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(asmPath))
            {
                return;
            }

            try
            {
                BuildIndex((AssemblyDoc)assemblyModel, asmPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.WarmIndex: {ex.Message}");
            }
        }

        public static void InvalidateIndex(string? assemblyFullPath = null)
        {
            lock (IndexLock)
            {
                if (string.IsNullOrWhiteSpace(assemblyFullPath))
                {
                    IndexByAssemblyPath.Clear();
                    return;
                }

                IndexByAssemblyPath.Remove(assemblyFullPath.Trim());
            }
        }

        /// <summary>
        /// 在活动装配体（或由 <paramref name="preferredAssemblyFullPath"/> 指定的已打开装配体）中选中与 BOM 名称匹配的组件。
        /// </summary>
        public static bool TrySelectByBomPartName(
            SldWorks app,
            string? preferredAssemblyFullPath,
            string rawBomPartName,
            string? preferredPartFullPath,
            out string message)
        {
            message = "";
            if (app == null)
            {
                message = "SolidWorks 未连接";
                return false;
            }

            string bomKey = NormalizeBomPartNameForMatch(rawBomPartName);
            if (string.IsNullOrEmpty(bomKey))
            {
                message = "零件名称为空";
                return false;
            }

            string partPathHint = preferredPartFullPath?.Trim() ?? "";

            ModelDoc2? swModel = TryResolveAssemblyModel(
                app,
                preferredAssemblyFullPath,
                activateIfNeeded: true,
                out string resolveErr);
            if (swModel == null)
            {
                message = resolveErr;
                return false;
            }

            try
            {
                if (TrySelectUsingIndexOrFastPaths(swModel, bomKey, partPathHint, out message))
                {
                    return true;
                }

                if (TryEnsureAssemblyActive(app, swModel, preferredAssemblyFullPath)
                    && TrySelectUsingIndexOrFastPaths(swModel, bomKey, partPathHint, out message))
                {
                    return true;
                }

                message = $"装配体中未找到与 BOM「{bomKey}」匹配的零件实例（请确认 BOM 零件名称与文件名一致）";
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection: {ex}");
                message = ex.Message;
                return false;
            }
        }

        private static bool TrySelectUsingIndexOrFastPaths(
            ModelDoc2 swModel,
            string bomKey,
            string partPathHint,
            out string message)
        {
            message = "";
            AssemblyDoc swAssembly = (AssemblyDoc)swModel;
            string asmPath = swModel.GetPathName()?.Trim() ?? "";

            if (!string.IsNullOrEmpty(asmPath))
            {
                AssemblySelectionIndex index = GetOrBuildIndex(swAssembly, asmPath);
                if (!string.IsNullOrEmpty(partPathHint)
                    && index.PartPathToComponentName2.TryGetValue(partPathHint, out string? byPathName)
                    && TrySelectByComponentName2(swModel, swAssembly, byPathName, bomKey, out message))
                {
                    return true;
                }

                if (index.BomKeyToComponentName2.TryGetValue(bomKey, out string? byBomName)
                    && TrySelectByComponentName2(swModel, swAssembly, byBomName, bomKey, out message))
                {
                    return true;
                }
            }

            if (TrySelectViaGetComponentByName(swModel, swAssembly, bomKey, out message))
            {
                return true;
            }

            return TrySelectViaTopLevelScan(swModel, swAssembly, bomKey, partPathHint, out message);
        }

        private static AssemblySelectionIndex GetOrBuildIndex(AssemblyDoc swAssembly, string asmPath)
        {
            lock (IndexLock)
            {
                if (IndexByAssemblyPath.TryGetValue(asmPath, out AssemblySelectionIndex? cached))
                {
                    return cached;
                }
            }

            return BuildIndex(swAssembly, asmPath);
        }

        private static AssemblySelectionIndex BuildIndex(AssemblyDoc swAssembly, string asmPath)
        {
            var index = new AssemblySelectionIndex();
            var buildSw = Stopwatch.StartNew();

            try
            {
                object[]? components = swAssembly.GetComponents(true) as object[];
                if (components != null)
                {
                    foreach (object compObj in components)
                    {
                        var component = compObj as Component2;
                        if (component == null)
                        {
                            continue;
                        }

                        string name2 = component.Name2?.Trim() ?? "";
                        if (string.IsNullOrEmpty(name2))
                        {
                            continue;
                        }

                        string normalizedName = NormalizeComponentName(name2);
                        if (!string.IsNullOrEmpty(normalizedName))
                        {
                            index.BomKeyToComponentName2[normalizedName] = name2;
                        }

                        try
                        {
                            string path = component.GetPathName()?.Trim() ?? "";
                            if (!string.IsNullOrEmpty(path))
                            {
                                index.PartPathToComponentName2[path] = name2;
                                string stem = Path.GetFileNameWithoutExtension(path);
                                if (!string.IsNullOrEmpty(stem))
                                {
                                    index.BomKeyToComponentName2[stem] = name2;
                                }
                            }
                        }
                        catch
                        {
                            // 虚拟件等可能无路径
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.BuildIndex: {ex.Message}");
            }

            buildSw.Stop();
            Debug.WriteLine(
                $"PartDrawingAssemblySelection: 索引 {Path.GetFileName(asmPath)} "
                + $"bom={index.BomKeyToComponentName2.Count} path={index.PartPathToComponentName2.Count} "
                + $"(+{buildSw.ElapsedMilliseconds}ms)");

            lock (IndexLock)
            {
                IndexByAssemblyPath[asmPath] = index;
            }

            return index;
        }

        private static bool TrySelectByComponentName2(
            ModelDoc2 swModel,
            AssemblyDoc swAssembly,
            string componentName2,
            string displayLabel,
            out string message)
        {
            message = "";
            if (string.IsNullOrWhiteSpace(componentName2))
            {
                return false;
            }

            try
            {
                var component = swAssembly.GetComponentByName(componentName2) as Component2;
                if (component != null)
                {
                    return TrySelectComponent(swModel, component, displayLabel, out message);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.TrySelectByComponentName2: {ex.Message}");
            }

            return false;
        }

        private static bool TrySelectViaGetComponentByName(
            ModelDoc2 swModel,
            AssemblyDoc swAssembly,
            string bomKey,
            out string message)
        {
            message = "";
            string[] candidates =
            {
                bomKey,
                bomKey + "-1",
                bomKey + "-2",
            };

            foreach (string candidate in candidates)
            {
                try
                {
                    var byExact = swAssembly.GetComponentByName(candidate) as Component2;
                    if (byExact != null && TrySelectComponent(swModel, byExact, bomKey, out message))
                    {
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingAssemblySelection.GetComponentByName: {ex.Message}");
                }
            }

            return false;
        }

        /// <summary>仅顶层扫描（不调用 <c>GetComponents(true)</c>）。</summary>
        private static bool TrySelectViaTopLevelScan(
            ModelDoc2 swModel,
            AssemblyDoc swAssembly,
            string bomKey,
            string partPathHint,
            out string message)
        {
            message = "";
            object[]? components = swAssembly.GetComponents(false) as object[];
            if (components == null || components.Length == 0)
            {
                message = "装配体中没有可枚举的组件";
                return false;
            }

            foreach (object compObj in components)
            {
                var component = compObj as Component2;
                if (component == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(partPathHint) && ComponentPathMatches(component, partPathHint))
                {
                    return TrySelectComponent(swModel, component, bomKey, out message);
                }

                if (ComponentMatchesBomPartKey(component, bomKey))
                {
                    return TrySelectComponent(swModel, component, bomKey, out message);
                }
            }

            return false;
        }

        private static bool TrySelectComponent(
            ModelDoc2 swModel,
            Component2 component,
            string displayLabel,
            out string message)
        {
            swModel.ClearSelection2(true);
            bool selOk = component.Select4(false, null, false);
            if (!selOk)
            {
                component.Select(false);
            }

            message = $"已选中：{displayLabel}";
            return true;
        }

        private static bool TryEnsureAssemblyActive(
            SldWorks app,
            ModelDoc2 assemblyModel,
            string? preferredAssemblyFullPath)
        {
            if (app == null || assemblyModel == null)
            {
                return false;
            }

            string bound = preferredAssemblyFullPath?.Trim() ?? assemblyModel.GetPathName()?.Trim() ?? "";
            ModelDoc2? active = (ModelDoc2)app.ActiveDoc;
            string activePath = active?.GetPathName()?.Trim() ?? "";
            if (!string.IsNullOrEmpty(bound)
                && string.Equals(activePath, bound, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (active != null
                && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                && string.IsNullOrEmpty(bound))
            {
                return true;
            }

            try
            {
                int err = 0;
                string title = assemblyModel.GetTitle() ?? "";
                if (string.IsNullOrEmpty(title))
                {
                    return false;
                }

                app.ActivateDoc3(
                    title,
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref err);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.TryEnsureAssemblyActive: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 刷新模型 / 缩略图等会 Activate 零件或子装配体：结束后把活动文档切回目标装配体并清选。
        /// </summary>
        public static void EnsureAssemblyActiveAfterRefresh(SldWorks? app, ModelDoc2? assemblyModel)
        {
            if (app == null || assemblyModel == null)
            {
                return;
            }

            try
            {
                string path = assemblyModel.GetPathName()?.Trim() ?? "";
                TryEnsureAssemblyActive(app, assemblyModel, string.IsNullOrEmpty(path) ? null : path);
                assemblyModel.ClearSelection2(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh: {ex.Message}");
            }
        }

        private static bool ComponentPathMatches(Component2 component, string partPathHint)
        {
            if (component == null || string.IsNullOrWhiteSpace(partPathHint))
            {
                return false;
            }

            try
            {
                string path = component.GetPathName()?.Trim() ?? "";
                return !string.IsNullOrEmpty(path)
                    && string.Equals(path, partPathHint, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 解析已打开的装配体：优先 <paramref name="preferredAssemblyFullPath"/>，否则当前活动装配体。
        /// </summary>
        public static ModelDoc2? TryResolveOpenAssembly(
            SldWorks app,
            string? preferredAssemblyFullPath,
            out string error)
        {
            return TryResolveAssemblyModel(app, preferredAssemblyFullPath, activateIfNeeded: true, out error);
        }

        /// <summary>
        /// 装配体批量命令（asm2newdrw 等）：绑定路径 → 出图缓存 JSON → 已打开装配体，并激活。
        /// </summary>
        public static ModelDoc2? TryResolveAssemblyForBulkCommand(
            SldWorks app,
            string? preferredAssemblyFullPath,
            out string error)
        {
            string hint = preferredAssemblyFullPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(hint))
            {
                hint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            if (string.IsNullOrEmpty(hint)
                && PartDrawingStatusPublisher.TryReadLatestParts(out string cachedAsm, out _, out _))
            {
                hint = cachedAsm?.Trim() ?? "";
            }

            return TryResolveAssemblyForRefresh(
                app,
                string.IsNullOrEmpty(hint) ? null : hint,
                out error);
        }

        /// <summary>
        /// 刷新 BOM / 出图状态：优先当前活动装配体窗口；勿因旧绑定/页面缓存路径把上一级总装拽回子装配体。
        /// 活动文档不是装配体时，再回退 preferred → 绑定 → 静默打开磁盘文件。
        /// </summary>
        public static ModelDoc2? TryResolveAssemblyForRefresh(
            SldWorks app,
            string? preferredAssemblyFullPath,
            out string error)
        {
            error = "";
            if (app == null)
            {
                error = "SolidWorks 未连接";
                return null;
            }

            // 用户已打开更大一级装配体时：必须以当前活动窗口为准，不能 Activate 上次刷新的子装配体
            ModelDoc2? active = app.ActiveDoc as ModelDoc2;
            if (active != null && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return active;
            }

            string hint = preferredAssemblyFullPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(hint))
            {
                hint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            ModelDoc2? open = TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(hint) ? null : hint,
                out error);
            if (open != null)
            {
                return open;
            }

            if (!string.IsNullOrEmpty(hint)
                && hint.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                && File.Exists(hint))
            {
                ModelDoc2? opened = TryOpenAssemblySilent(app, hint, out string openErr);
                if (opened != null)
                {
                    error = "";
                    return opened;
                }

                error = string.IsNullOrEmpty(openErr)
                    ? $"无法打开装配体：{hint}"
                    : openErr;
                return null;
            }

            if (string.IsNullOrEmpty(hint))
            {
                open = TryResolveOpenAssembly(app, null, out error);
                if (open != null)
                {
                    return open;
                }

                error = "没有打开的文档；请在 SolidWorks 中打开已保存的装配体，或在页面已有装配体路径时重试。";
            }

            return null;
        }

        private static ModelDoc2? TryOpenAssemblySilent(SldWorks app, string assemblyFullPath, out string error)
        {
            error = "";
            string fullPath = Path.GetFullPath(assemblyFullPath.Trim());
            if (!File.Exists(fullPath))
            {
                error = "装配体文件不存在";
                return null;
            }

            try
            {
                ModelDoc2? existing = FindOpenAssemblyByPath(app, fullPath);
                if (existing != null)
                {
                    TryEnsureAssemblyActive(app, existing, fullPath);
                    return existing;
                }

                int openErrors = 0;
                int openWarnings = 0;
                ModelDoc2? opened = app.OpenDoc6(
                        fullPath,
                        (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "",
                        ref openErrors,
                        ref openWarnings)
                    as ModelDoc2;
                if (opened == null)
                {
                    error = $"打开装配体失败 errors={openErrors}, warnings={openWarnings}";
                    return null;
                }

                TryEnsureAssemblyActive(app, opened, fullPath);
                return opened;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.TryOpenAssemblySilent: {ex.Message}");
                error = $"打开装配体失败: {ex.Message}";
                return null;
            }
        }

        private static ModelDoc2? FindOpenAssemblyByPath(SldWorks app, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            try
            {
                object[] docs = (object[])app.GetDocuments();
                if (docs == null)
                {
                    return null;
                }

                foreach (object d in docs)
                {
                    var md = d as ModelDoc2;
                    if (md == null || md.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        continue;
                    }

                    string p = md.GetPathName()?.Trim() ?? "";
                    if (string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return md;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection.FindOpenAssemblyByPath: {ex.Message}");
            }

            return null;
        }

        private static ModelDoc2? TryResolveAssemblyModel(
            SldWorks app,
            string? preferredAssemblyFullPath,
            bool activateIfNeeded,
            out string error)
        {
            error = "";
            string bound = preferredAssemblyFullPath?.Trim() ?? "";

            if (!string.IsNullOrEmpty(bound))
            {
                ModelDoc2? active = (ModelDoc2)app.ActiveDoc;
                if (active != null && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    string activePath = active.GetPathName()?.Trim() ?? "";
                    if (string.Equals(activePath, bound, StringComparison.OrdinalIgnoreCase))
                    {
                        return active;
                    }
                }

                ModelDoc2? boundAsm = FindOpenAssemblyByPath(app, bound);
                if (boundAsm != null)
                {
                    if (activateIfNeeded)
                    {
                        string activePath = active?.GetPathName()?.Trim() ?? "";
                        if (!string.Equals(activePath, bound, StringComparison.OrdinalIgnoreCase))
                        {
                            TryEnsureAssemblyActive(app, boundAsm, bound);
                        }
                    }

                    return boundAsm;
                }
            }

            ModelDoc2? cur = (ModelDoc2)app.ActiveDoc;
            if (cur != null && cur.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return cur;
            }

            error = string.IsNullOrEmpty(bound)
                ? "当前活动文档不是装配体；请先打开对应的装配体，或在桥接请求中传入 assemblyPath。"
                : $"未在 SolidWorks 中打开路径为「{bound}」的装配体，且当前活动文档也不是装配体。";
            return null;
        }

        private static bool ComponentMatchesBomPartKey(Component2 component, string bomKey)
        {
            if (component == null || string.IsNullOrEmpty(bomKey))
            {
                return false;
            }

            string normalizedName2 = NormalizeComponentName(component.Name2 ?? "");
            if (string.Equals(normalizedName2, bomKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                string path = component.GetPathName();
                if (!string.IsNullOrWhiteSpace(path))
                {
                    string fileStem = Path.GetFileNameWithoutExtension(path);
                    if (string.Equals(fileStem, bomKey, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 虚拟件等可能无路径
            }

            return false;
        }

        private static string NormalizeBomPartNameForMatch(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string s = raw.Trim();
            int sep = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
            if (sep >= 0 && sep < s.Length - 1)
            {
                s = s.Substring(sep + 1);
            }

            if (s.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                || s.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                s = Path.GetFileNameWithoutExtension(s);
            }

            return s.Trim();
        }

        private static string NormalizeComponentName(string componentName)
        {
            if (string.IsNullOrWhiteSpace(componentName))
            {
                return string.Empty;
            }

            int slashIndex = componentName.LastIndexOf('/');
            if (slashIndex >= 0 && slashIndex < componentName.Length - 1)
            {
                componentName = componentName.Substring(slashIndex + 1);
            }

            int lastDashIndex = componentName.LastIndexOf('-');
            if (lastDashIndex > 0 && lastDashIndex < componentName.Length - 1)
            {
                string suffix = componentName.Substring(lastDashIndex + 1);
                if (int.TryParse(suffix, out _))
                {
                    componentName = componentName.Substring(0, lastDashIndex);
                }
            }

            return componentName.Trim();
        }
    }
}
