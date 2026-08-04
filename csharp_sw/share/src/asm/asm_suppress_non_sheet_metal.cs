using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy;
using SolidWorksAddinStudy.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace tools;

/// <summary>
/// 先另存为「原名钣金总成」（不改动原装配体），再在新装配体中：
/// 从母级到子级解散子装配体（名称含「焊接」且无用户类别标注的不解散；
/// 已标注机加/管件/外购/其他等非钣金的装配体也不解散，整件待删），
/// 再删除非钣金组件（用户「零件类别」等标注优先于 BOM 钣金推断与名称「焊接」）。
/// 类别来源与「刷新模型」同源：内存 BOM 缓存 → 出图状态 JSON → CollectPartRowsForTaskPaneAsync（不写数量自定义属性）。
/// </summary>
public static class asm_suppress_non_sheet_metal
{
    private const string SheetMetalAssemblySuffix = "钣金总成";
    private const int MaxDissolveIterations = 500;

    public static int run(SldWorks swApp, ModelDoc2 swModel)
    {
        if (swApp == null || swModel == null)
        {
            Console.WriteLine("错误：SolidWorks 或装配体未初始化。");
            return 0;
        }

        if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            Console.WriteLine("错误：当前文档不是装配体。");
            return 0;
        }

        string asmPath = swModel.GetPathName()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(asmPath))
        {
            Console.WriteLine("错误：装配体尚未保存，请先保存。");
            return 0;
        }

        if (!TryResolveSheetMetalPartPaths(swApp, swModel, asmPath, out HashSet<string> sheetMetalBomPaths))
        {
            Console.WriteLine("错误：无法取得钣金零件清单（请先对装配体执行「刷新模型」，或确认 BOM 可采集）。");
            return 0;
        }

        // 先另存，后续解散/删除只发生在新装配体，与原装配体无关
        if (!TrySaveAsSheetMetalAssembly(swApp, ref swModel, asmPath, out string savedPath))
        {
            Console.WriteLine("错误：另存钣金总成失败，未对原装配体做任何解散/删除。");
            return 0;
        }

        var annotationCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        if (!TryDissolveSubAssembliesParentToChild(
                swModel,
                annotationCache,
                out int dissolvedCount,
                out int weldmentSkippedCount,
                out int annotatedUnitSkippedCount))
        {
            Console.WriteLine("警告：解散子装配体未完全成功，请查看上方日志。");
        }

        if (!TryDeleteNonSheetMetalParts(swModel, sheetMetalBomPaths, annotationCache, out int deletedCount))
        {
            return 0;
        }

        TrySaveDocument(swModel);

        Console.WriteLine(
            $"钣金总成流程完成：另存 {savedPath}，解散子装配体 {dissolvedCount} 个，"
            + $"名称焊接保留 {weldmentSkippedCount} 个，标注非钣金整件跳过解散 {annotatedUnitSkippedCount} 个，"
            + $"删除非钣金 {deletedCount} 个。");

        return 1;
    }

    /// <summary>
    /// 删除非钣金组件（钣金保留；名称焊接且无标注的祖先装配体内零件不删）。
    /// 用户类别标注优先于 BOM 钣金推断：机加/管件/外购/其他等 → 删；钣金标注 → 留；顶层非钣金标注装配体整件删。
    /// </summary>
    private static bool TryDeleteNonSheetMetalParts(
        ModelDoc2 swModel,
        HashSet<string> sheetMetalBomPaths,
        Dictionary<string, string?> annotationCache,
        out int deletedCount)
    {
        deletedCount = 0;
        var asmDoc = (AssemblyDoc)swModel;
        object[]? allComponents = asmDoc.GetComponents(false) as object[];
        if (allComponents == null || allComponents.Length == 0)
        {
            Console.WriteLine("错误：装配体中无组件。");
            return false;
        }

        var toDelete = new List<Component2>();
        int sheetMetalKeptCount = 0;
        int weldmentSkippedCount = 0;
        int nestedSkippedCount = 0;
        int annotationOverrideCount = 0;
        int failedCount = 0;

        foreach (object compObj in allComponents)
        {
            if (compObj is not Component2 comp)
            {
                continue;
            }

            string? compPath = comp.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(compPath))
            {
                continue;
            }

            bool isPart = compPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            bool isAsm = compPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isAsm)
            {
                continue;
            }

            try
            {
                compPath = Path.GetFullPath(compPath);
            }
            catch
            {
                // 保留原路径
            }

            Component2? parent = null;
            try
            {
                parent = comp.GetParent() as Component2;
            }
            catch
            {
                parent = null;
            }

            if (IsUnderProtectedWeldmentAssembly(comp, annotationCache))
            {
                weldmentSkippedCount++;
                continue;
            }

            // 仍挂在未解散子装配体下：不能删（会写回共享子装配体文件）
            if (parent != null)
            {
                nestedSkippedCount++;
                continue;
            }

            bool hasAnnotation = TryGetUserCategoryAnnotation(comp, compPath, annotationCache, out string annotatedCategory);
            if (hasAnnotation)
            {
                if (asm2bom.IsSheetMetalBomCategory(annotatedCategory))
                {
                    sheetMetalKeptCount++;
                    continue;
                }

                annotationOverrideCount++;
                toDelete.Add(comp);
                continue;
            }

            if (isAsm)
            {
                // 无标注的顶层装配体：名称焊接的已在解散阶段保留；其它应已被解散
                continue;
            }

            if (sheetMetalBomPaths.Contains(NormalizePath(compPath)))
            {
                sheetMetalKeptCount++;
                continue;
            }

            toDelete.Add(comp);
        }

        Console.WriteLine(
            $"非钣金删除候选：{toDelete.Count}（保留钣金 {sheetMetalKeptCount}，焊接保护跳过 {weldmentSkippedCount}，"
            + $"未解散嵌套跳过 {nestedSkippedCount}，标注覆盖 {annotationOverrideCount}）。");

        if (toDelete.Count == 0)
        {
            return sheetMetalKeptCount > 0 || weldmentSkippedCount > 0 || nestedSkippedCount > 0;
        }

        foreach (Component2 comp in toDelete)
        {
            string displayName = comp.Name2 ?? comp.GetPathName() ?? "?";
            try
            {
                if (!TryDeleteTopLevelComponent(swModel, asmDoc, comp, displayName))
                {
                    failedCount++;
                    Console.WriteLine($"删除失败：{displayName}");
                    continue;
                }

                deletedCount++;
                Console.WriteLine($"已删除：{displayName}");
            }
            catch (Exception ex)
            {
                failedCount++;
                Console.WriteLine($"删除异常：{displayName}，{ex.Message}");
            }
        }

        try
        {
            swModel.GraphicsRedraw2();
        }
        catch
        {
            // 忽略重绘失败
        }

        Console.WriteLine(
            $"非钣金删除完成：删除 {deletedCount} 个，保留钣金 {sheetMetalKeptCount} 个，"
            + $"焊接保护跳过 {weldmentSkippedCount} 个，未解散嵌套跳过 {nestedSkippedCount} 个，失败 {failedCount} 个"
            + $"（钣金路径 {sheetMetalBomPaths.Count}）。");

        return deletedCount > 0 || sheetMetalKeptCount > 0 || weldmentSkippedCount > 0;
    }

    /// <summary>
    /// 选中顶层组件并删除：先解固定 → SelectByID2/Select4 → AssemblyDoc.DeleteSelections。
    /// </summary>
    private static bool TryDeleteTopLevelComponent(
        ModelDoc2 swModel,
        AssemblyDoc asmDoc,
        Component2 comp,
        string displayName)
    {
        swModel.ClearSelection2(true);

        try
        {
            if (comp.IsFixed())
            {
                if (!TrySelectComponent(swModel, comp, append: false))
                {
                    Console.WriteLine($"删除跳过（无法选中以解固定）：{displayName}");
                    return false;
                }

                asmDoc.UnfixComponent();
                swModel.ClearSelection2(true);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"解固定警告：{displayName}，{ex.Message}");
        }

        if (!TrySelectComponent(swModel, comp, append: false))
        {
            Console.WriteLine($"删除跳过（无法选中）：{displayName}");
            return false;
        }

        // 装配体专用删除 API（比 Extension.DeleteSelection2 / EditDelete 更可靠）
        bool deleted = false;
        try
        {
            deleted = asmDoc.DeleteSelections((int)swAssemblyDeleteOptions_e.swDelete_SelectedComponents);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"DeleteSelections 异常：{displayName}，{ex.Message}");
        }

        if (!deleted)
        {
            // 回退：重新选中后 DeleteSelection2(0) / EditDelete
            swModel.ClearSelection2(true);
            if (!TrySelectComponent(swModel, comp, append: false))
            {
                return false;
            }

            try
            {
                deleted = swModel.Extension.DeleteSelection2(0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"DeleteSelection2 异常：{displayName}，{ex.Message}");
            }
        }

        if (!deleted)
        {
            try
            {
                swModel.ClearSelection2(true);
                if (!TrySelectComponent(swModel, comp, append: false))
                {
                    return false;
                }

                swModel.EditDelete();
                // EditDelete 无返回值：用「是否仍能选中」粗测
                swModel.ClearSelection2(true);
                deleted = !TrySelectComponent(swModel, comp, append: false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"EditDelete 异常：{displayName}，{ex.Message}");
                return false;
            }
        }

        return deleted;
    }

    private static bool TrySelectComponent(ModelDoc2 swModel, Component2 comp, bool append)
    {
        try
        {
            string? selId = comp.GetSelectByIDString();
            if (!string.IsNullOrWhiteSpace(selId)
                && swModel.Extension.SelectByID2(
                    selId,
                    "COMPONENT",
                    0,
                    0,
                    0,
                    append,
                    0,
                    null,
                    0))
            {
                return true;
            }
        }
        catch
        {
            // fall through
        }

        try
        {
            if (comp.Select4(append, null, false))
            {
                return true;
            }
        }
        catch
        {
            // fall through
        }

        try
        {
            return comp.Select2(append, 0);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 另存为同目录「原文件名 + 钣金总成.sldasm」。若当前已是钣金总成则跳过另存。
    /// 成功后 <paramref name="swModel"/> 指向另存后的活动文档。
    /// </summary>
    private static bool TrySaveAsSheetMetalAssembly(
        SldWorks swApp,
        ref ModelDoc2 swModel,
        string sourceAsmPath,
        out string savedPath)
    {
        savedPath = string.Empty;
        string? dir = Path.GetDirectoryName(sourceAsmPath);
        string baseName = Path.GetFileNameWithoutExtension(sourceAsmPath) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(baseName))
        {
            Console.WriteLine("错误：无法解析装配体路径以另存钣金总成。");
            return false;
        }

        if (baseName.EndsWith(SheetMetalAssemblySuffix, StringComparison.Ordinal))
        {
            savedPath = sourceAsmPath;
            Console.WriteLine($"当前已是钣金总成，跳过另存：{savedPath}");
            return true;
        }

        savedPath = Path.Combine(dir, baseName + SheetMetalAssemblySuffix + ".sldasm");
        int saveErrors = 0;
        int saveWarnings = 0;
        bool saveOk;
        try
        {
            saveOk = swModel.Extension.SaveAs(
                savedPath,
                (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                null,
                ref saveErrors,
                ref saveWarnings);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"错误：另存钣金总成异常：{ex.Message}");
            return false;
        }

        ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
        if (active != null
            && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            swModel = active;
        }

        string activePath = swModel.GetPathName()?.Trim() ?? string.Empty;
        bool pathOk = string.Equals(NormalizePath(activePath), NormalizePath(savedPath), StringComparison.OrdinalIgnoreCase)
            || File.Exists(savedPath);

        if (!saveOk || saveErrors != 0 || !pathOk)
        {
            Console.WriteLine(
                $"错误：另存失败 saveOk={saveOk} errors={saveErrors} warnings={saveWarnings} target={savedPath}");
            return false;
        }

        Console.WriteLine($"已另存钣金总成：{savedPath}");
        return true;
    }

    /// <summary>
    /// 反复解散顶层子装配体（母→子）。
    /// 跳过：① 名称含「焊接」且无用户类别标注；② 用户标注为非钣金（整件待删，不解散）。
    /// </summary>
    private static bool TryDissolveSubAssembliesParentToChild(
        ModelDoc2 swModel,
        Dictionary<string, string?> annotationCache,
        out int dissolvedCount,
        out int weldmentSkippedCount,
        out int annotatedUnitSkippedCount)
    {
        dissolvedCount = 0;
        weldmentSkippedCount = 0;
        annotatedUnitSkippedCount = 0;
        var asmDoc = (AssemblyDoc)swModel;
        var failedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedWeldmentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedAnnotatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            asmDoc.ResolveAllLightWeightComponents(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ResolveAllLightWeightComponents：{ex.Message}");
        }

        for (int i = 0; i < MaxDissolveIterations; i++)
        {
            if (!TryFindNextTopLevelDissolvable(
                    asmDoc,
                    annotationCache,
                    failedKeys,
                    reportedWeldmentKeys,
                    reportedAnnotatedKeys,
                    out Component2? target,
                    out int newlySeenWeldments,
                    out int newlySeenAnnotated))
            {
                weldmentSkippedCount += newlySeenWeldments;
                annotatedUnitSkippedCount += newlySeenAnnotated;
                break;
            }

            weldmentSkippedCount += newlySeenWeldments;
            annotatedUnitSkippedCount += newlySeenAnnotated;
            string key = BuildComponentKey(target!);
            string displayName = target!.Name2 ?? key;

            try
            {
                swModel.ClearSelection2(true);
                bool selected = target.Select4(false, null, false);
                if (!selected)
                {
                    selected = target.Select(false);
                }

                if (!selected)
                {
                    Console.WriteLine($"解散跳过（无法选中）：{displayName}");
                    failedKeys.Add(key);
                    continue;
                }

                if (!asmDoc.DissolveSubAssembly())
                {
                    Console.WriteLine($"解散失败：{displayName}");
                    failedKeys.Add(key);
                    continue;
                }

                dissolvedCount++;
                Console.WriteLine($"已解散子装配体：{displayName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"解散异常：{displayName}，{ex.Message}");
                failedKeys.Add(key);
            }
        }

        try
        {
            swModel.GraphicsRedraw2();
        }
        catch
        {
            // ignore
        }

        Console.WriteLine(
            $"解散子装配体完成：成功 {dissolvedCount}，名称焊接保留 {weldmentSkippedCount}，"
            + $"标注非钣金整件保留待删 {annotatedUnitSkippedCount}，失败跳过 {failedKeys.Count}。");

        return failedKeys.Count == 0;
    }

    private static bool TryFindNextTopLevelDissolvable(
        AssemblyDoc asmDoc,
        Dictionary<string, string?> annotationCache,
        HashSet<string> failedKeys,
        HashSet<string> reportedWeldmentKeys,
        HashSet<string> reportedAnnotatedKeys,
        out Component2? target,
        out int newlySeenWeldments,
        out int newlySeenAnnotated)
    {
        target = null;
        newlySeenWeldments = 0;
        newlySeenAnnotated = 0;
        object[]? topLevel = asmDoc.GetComponents(true) as object[];
        if (topLevel == null || topLevel.Length == 0)
        {
            return false;
        }

        foreach (object obj in topLevel)
        {
            if (obj is not Component2 comp)
            {
                continue;
            }

            try
            {
                if (comp.IsSuppressed())
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            if (!IsAssemblyComponent(comp))
            {
                continue;
            }

            string key = BuildComponentKey(comp);
            string path = string.Empty;
            try
            {
                path = comp.GetPathName()?.Trim() ?? string.Empty;
            }
            catch
            {
                // ignore
            }

            // 用户标注非钣金：不解散，留给删除阶段整件删除（标注优先于名称「焊接」）
            if (TryGetUserCategoryAnnotation(comp, path, annotationCache, out string annotated)
                && !asm2bom.IsSheetMetalBomCategory(annotated))
            {
                if (reportedAnnotatedKeys.Add(key))
                {
                    newlySeenAnnotated++;
                    Console.WriteLine($"保留标注非钣金子装配体（不解散，待整件删除）[{annotated}]：{comp.Name2}");
                }

                continue;
            }

            // 名称焊接且无标注（或标注为钣金仍按名称保护？——有钣金标注则继续解散以摊平钣金）
            // 仅当「无用户标注」时名称焊接才保护
            if (!TryGetUserCategoryAnnotation(comp, path, annotationCache, out _)
                && IsWeldmentNamedByNameOnly(comp))
            {
                if (reportedWeldmentKeys.Add(key))
                {
                    newlySeenWeldments++;
                    Console.WriteLine($"保留焊接子装配体（不解散）：{comp.Name2}");
                }

                continue;
            }

            if (failedKeys.Contains(key))
            {
                continue;
            }

            target = comp;
            return true;
        }

        return false;
    }

    private static void TrySaveDocument(ModelDoc2 swModel)
    {
        try
        {
            int errors = 0;
            int warnings = 0;
            bool ok = swModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            Console.WriteLine(ok
                ? $"已保存钣金总成：{swModel.GetPathName()}"
                : $"警告：保存钣金总成失败 errors={errors} warnings={warnings}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"警告：保存钣金总成异常：{ex.Message}");
        }
    }

    /// <summary>是否位于「名称焊接且无用户标注」的祖先装配体之下（有标注则标注优先，不保护）。</summary>
    private static bool IsUnderProtectedWeldmentAssembly(
        Component2 partComp,
        Dictionary<string, string?> annotationCache)
    {
        Component2? cur = null;
        try
        {
            cur = partComp.GetParent() as Component2;
        }
        catch
        {
            return false;
        }

        while (cur != null)
        {
            if (IsAssemblyComponent(cur) && IsProtectedWeldmentAssembly(cur, annotationCache))
            {
                return true;
            }

            try
            {
                cur = cur.GetParent() as Component2;
            }
            catch
            {
                break;
            }
        }

        return false;
    }

    /// <summary>名称含焊接，且无用户类别标注 → 按焊接件保护。</summary>
    private static bool IsProtectedWeldmentAssembly(
        Component2 comp,
        Dictionary<string, string?> annotationCache)
    {
        if (!IsWeldmentNamedByNameOnly(comp))
        {
            return false;
        }

        string path = string.Empty;
        try
        {
            path = comp.GetPathName()?.Trim() ?? string.Empty;
        }
        catch
        {
            // ignore
        }

        // 有任意用户类别标注 → 标注优先，不再按名称焊接保护
        if (TryGetUserCategoryAnnotation(comp, path, annotationCache, out _))
        {
            return false;
        }

        return true;
    }

    private static bool IsWeldmentNamedByNameOnly(Component2 comp)
    {
        foreach (string candidate in EnumerateAssemblyNameCandidates(comp))
        {
            if (asm2bom.IsWeldmentAssemblyName(candidate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 读取用户类别标注（文档属性 / 向量库），带路径缓存。
    /// cache 值：null=已查无标注；非空=BOM 标准类别。
    /// </summary>
    private static bool TryGetUserCategoryAnnotation(
        Component2 comp,
        string? filePath,
        Dictionary<string, string?> annotationCache,
        out string bomCategory)
    {
        bomCategory = string.Empty;
        string path = filePath?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(path))
        {
            try
            {
                path = comp.GetPathName()?.Trim() ?? string.Empty;
            }
            catch
            {
                path = string.Empty;
            }
        }

        string cacheKey = string.IsNullOrEmpty(path) ? BuildComponentKey(comp) : NormalizePath(path);
        if (annotationCache.TryGetValue(cacheKey, out string? cached))
        {
            if (string.IsNullOrEmpty(cached))
            {
                return false;
            }

            bomCategory = cached;
            return true;
        }

        ModelDoc2? doc = null;
        try
        {
            doc = comp.GetModelDoc2() as ModelDoc2;
        }
        catch
        {
            doc = null;
        }

        if (asm2bom.TryResolveUserBomCategoryAnnotation(doc, path, out string resolved)
            && !string.IsNullOrWhiteSpace(resolved))
        {
            bomCategory = resolved.Trim();
            annotationCache[cacheKey] = bomCategory;
            return true;
        }

        annotationCache[cacheKey] = null;
        return false;
    }

    private static IEnumerable<string> EnumerateAssemblyNameCandidates(Component2 component)
    {
        var candidates = new List<string>();
        if (component == null)
        {
            return candidates;
        }

        try
        {
            string? name2 = component.Name2;
            if (!string.IsNullOrWhiteSpace(name2))
            {
                string cleanName = name2;
                int slashIdx = cleanName.LastIndexOf('/');
                if (slashIdx >= 0 && slashIdx < cleanName.Length - 1)
                {
                    cleanName = cleanName.Substring(slashIdx + 1);
                }

                int bracketIdx = cleanName.IndexOf('@');
                if (bracketIdx < 0)
                {
                    bracketIdx = cleanName.IndexOf('[');
                }

                if (bracketIdx > 0)
                {
                    cleanName = cleanName.Substring(0, bracketIdx);
                }

                // Name2 常见「名称-实例号」
                int dash = cleanName.LastIndexOf('-');
                if (dash > 0
                    && dash < cleanName.Length - 1
                    && int.TryParse(cleanName.Substring(dash + 1), out _))
                {
                    cleanName = cleanName.Substring(0, dash);
                }

                cleanName = cleanName.Trim();
                if (cleanName.Length > 0)
                {
                    candidates.Add(cleanName);
                }
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            string? path = component.GetPathName()?.Trim();
            if (!string.IsNullOrWhiteSpace(path))
            {
                string baseName = Path.GetFileNameWithoutExtension(path);
                if (!string.IsNullOrWhiteSpace(baseName))
                {
                    candidates.Add(baseName.Trim());
                }
            }
        }
        catch
        {
            // ignore
        }

        return candidates;
    }

    private static bool IsAssemblyComponent(Component2 comp)
    {
        try
        {
            string? path = comp.GetPathName()?.Trim();
            if (!string.IsNullOrEmpty(path))
            {
                return path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // fall through
        }

        try
        {
            if (comp.GetModelDoc2() is ModelDoc2 model)
            {
                return model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            }
        }
        catch
        {
            // fall through
        }

        try
        {
            object[]? children = comp.GetChildren() as object[];
            return children != null && children.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildComponentKey(Component2 comp)
    {
        string name = comp.Name2?.Trim() ?? string.Empty;
        string path = string.Empty;
        try
        {
            path = comp.GetPathName()?.Trim() ?? string.Empty;
        }
        catch
        {
            // ignore
        }

        return string.IsNullOrEmpty(path) ? name : path + "|" + name;
    }

    /// <summary>
    /// 解析钣金零件路径集合。优先内存 BOM / 刷新模型 JSON，必要时再 CollectPartRowsForTaskPaneAsync（不写零件自定义属性）。
    /// </summary>
    private static bool TryResolveSheetMetalPartPaths(
        SldWorks swApp,
        ModelDoc2 swModel,
        string asmPath,
        out HashSet<string> sheetMetalPaths)
    {
        sheetMetalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (TryBuildSheetMetalPathsFromBomCache(swModel, out sheetMetalPaths))
        {
            Console.WriteLine($"类别来源：内存 BOM 缓存，钣金路径 {sheetMetalPaths.Count}。");
            return true;
        }

        if (TryBuildSheetMetalPathsFromDrawingStatusJson(asmPath, out sheetMetalPaths))
        {
            Console.WriteLine($"类别来源：刷新模型出图状态 JSON，钣金路径 {sheetMetalPaths.Count}。");
            return true;
        }

        Console.WriteLine("无可用类别缓存，按「刷新模型」同源采集 BOM（不写数量自定义属性）…");
        List<TaskPaneBomPartRow>? rows =
            asm2bom.CollectPartRowsForTaskPaneAsync(swApp, swModel).GetAwaiter().GetResult();
        if (rows == null)
        {
            return false;
        }

        if (TryBuildSheetMetalPathsFromBomCache(swModel, out sheetMetalPaths)
            || TryBuildSheetMetalPathsFromTaskPaneRows(rows, out sheetMetalPaths))
        {
            Console.WriteLine($"类别来源：CollectPartRowsForTaskPaneAsync，钣金路径 {sheetMetalPaths.Count}。");
            return true;
        }

        return false;
    }

    private static bool TryBuildSheetMetalPathsFromBomCache(
        ModelDoc2 swModel,
        out HashSet<string> sheetMetalPaths)
    {
        sheetMetalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!asm2bom.HasBomPartListForAssembly(swModel))
        {
            return false;
        }

        List<BomPartExportInfo> bomParts = asm2bom.GetLastBomParts();
        if (bomParts.Count == 0
            || bomParts.TrueForAll(p => p == null || string.IsNullOrWhiteSpace(p.Category)))
        {
            return false;
        }

        foreach (BomPartExportInfo bomPart in bomParts)
        {
            if (bomPart == null
                || !asm2bom.IsSheetMetalBomCategory(bomPart.Category)
                || string.IsNullOrWhiteSpace(bomPart.PartPath))
            {
                continue;
            }

            string normalized = NormalizePath(bomPart.PartPath);
            if (!string.IsNullOrEmpty(normalized))
            {
                sheetMetalPaths.Add(normalized);
            }
        }

        return true;
    }

    private static bool TryBuildSheetMetalPathsFromDrawingStatusJson(
        string asmPath,
        out HashSet<string> sheetMetalPaths)
    {
        sheetMetalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!PartDrawingStatusPublisher.TryReadLatestParts(
                    out string statusAsmPath,
                    out _,
                    out List<PartStatusInfo> parts)
                || parts == null
                || parts.Count == 0)
            {
                return false;
            }

            if (!string.Equals(NormalizePath(statusAsmPath), NormalizePath(asmPath), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool anyCategory = false;
            foreach (PartStatusInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(part.PartType))
                {
                    anyCategory = true;
                }

                if (!asm2bom.IsSheetMetalBomCategory(part.PartType)
                    || string.IsNullOrWhiteSpace(part.PartPath))
                {
                    continue;
                }

                string normalized = NormalizePath(part.PartPath);
                if (!string.IsNullOrEmpty(normalized))
                {
                    sheetMetalPaths.Add(normalized);
                }
            }

            return anyCategory;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取出图状态 JSON 失败：{ex.Message}");
            return false;
        }
    }

    private static bool TryBuildSheetMetalPathsFromTaskPaneRows(
        IReadOnlyList<TaskPaneBomPartRow> rows,
        out HashSet<string> sheetMetalPaths)
    {
        sheetMetalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool anyCategory = false;
        foreach (TaskPaneBomPartRow row in rows)
        {
            if (row == null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.PartType))
            {
                anyCategory = true;
            }

            if (!asm2bom.IsSheetMetalBomCategory(row.PartType)
                || string.IsNullOrWhiteSpace(row.PartPath))
            {
                continue;
            }

            string normalized = NormalizePath(row.PartPath);
            if (!string.IsNullOrEmpty(normalized))
            {
                sheetMetalPaths.Add(normalized);
            }
        }

        return anyCategory;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }
}
