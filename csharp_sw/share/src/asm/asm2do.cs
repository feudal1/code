using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.Services;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace tools
{
    public class asm2do
    {
        static private Dictionary<string, int> docnameCount = new Dictionary<string, int>();
        static private Dictionary<string, int> dwgExportCount = new Dictionary<string, int>();
        static private readonly List<string> LastSkippedExpandErrorPartNamesInternal = new List<string>();
        static private readonly object _swApiLock = new object();

        /// <summary>最近一次 <see cref="run"/> 中因 BOM「钣金件展开错误」跳过批量展开导出的零件名（去重保序）。</summary>
        public static IReadOnlyList<string> LastSkippedExpandErrorPartNames => LastSkippedExpandErrorPartNamesInternal;

        /// <summary>当前正在处理零件的进度阶段键（供 action 回调追加耗时明细）。</summary>
        public static string? CurrentProgressStageKey { get; private set; }

        public delegate int SolidWorksAction( ModelDoc2 swModel,SldWorks swApp=null);

        static public string[]? run(
            SldWorks swApp,
            ModelDoc2 swModel,
            SolidWorksAction action,
            string[] filterKeywords = null,
            bool sheetMetalPartsOnly = false,
            bool discardPartFileChangesOnClose = false,
            bool pipePartsOnly = false,
            bool sheetMetalExpandExportOnly = false,
            bool skipPartsWithExistingDrawing = false,
            Action<int, int, string>? progressCallback = null,
            string? progressStagePrefix = null,
            // 在 OpenDoc 之前跳过（如未修改且已有工程图），避免无意义开关文档。
            Func<string, string, bool>? shouldSkipBeforeOpen = null)
        {
            try
            {
                // 清空上次的统计结果
                docnameCount.Clear();
                dwgExportCount.Clear();
                LastSkippedExpandErrorPartNamesInternal.Clear();
                bool reportPlan = !string.IsNullOrWhiteSpace(progressStagePrefix);
                string stagePrefix = progressStagePrefix ?? string.Empty;

                if (swModel == null)
                {
                    Console.WriteLine("错误：没有打开任何文档。");
                    return null;
                }

                // 确保是装配体
                if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    Console.WriteLine("错误：当前文档不是装配体。");
                    return null;
                }

                Console.WriteLine("=== 从当前装配体 BOM 清单获取零件信息（缓存按装配体路径匹配）===");

                if (!asm2bom.HasBomPartListForAssembly(swModel))
                {
                    Console.WriteLine("当前装配体尚无 BOM 零件缓存或已切换装配体，正在执行 asm2bom 生成清单...");
                    int bomResult = asm2bom.run(swApp, swModel, "零件", false).GetAwaiter().GetResult();
                    if (bomResult != 0)
                    {
                        Console.WriteLine("错误：无法通过 asm2bom 生成零件清单。");
                        return null;
                    }
                }

                List<BomPartExportInfo> bomParts = asm2bom.GetLastBomParts();
                if ((sheetMetalPartsOnly || pipePartsOnly)
                    && bomParts.Count > 0
                    && bomParts.TrueForAll(p => p == null || string.IsNullOrWhiteSpace(p.Category)))
                {
                    Console.WriteLine("BOM 缓存缺少「类别」，正在重新 asm2bom 以支持按类别筛选…");
                    int bomRefresh = asm2bom.run(swApp, swModel, "零件", false).GetAwaiter().GetResult();
                    if (bomRefresh == 0)
                    {
                        bomParts = asm2bom.GetLastBomParts();
                    }
                }

                Console.WriteLine($"BOM缓存共 {bomParts.Count} 个零件");

                var pathToBomCategory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (BomPartExportInfo bomPart in bomParts)
                {
                    if (bomPart == null || string.IsNullOrWhiteSpace(bomPart.PartPath))
                    {
                        continue;
                    }

                    string catPath = ResolvePartPath(bomPart.PartPath);
                    if (string.IsNullOrEmpty(catPath))
                    {
                        continue;
                    }

                    string cat = bomPart.Category?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(cat))
                    {
                        pathToBomCategory[catPath] = cat;
                    }
                }

                int skippedFromBomCategory = 0;
                int skippedExistingDrawing = 0;
                int skippedSuppressed = 0;
                string? assemblyTitleForClose = swModel.GetTitle();
                // 存储需要处理的零件信息：零件路径 -> 零件名称
                Dictionary<string, string> partsToProcess = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (BomPartExportInfo bomPart in bomParts)
                {
                    if (bomPart == null || string.IsNullOrEmpty(bomPart.PartPath))
                    {
                        continue;
                    }

                    string partName = bomPart.PartName ?? Path.GetFileNameWithoutExtension(bomPart.PartPath);
                    if (string.IsNullOrEmpty(partName))
                    {
                        partName = Path.GetFileNameWithoutExtension(bomPart.PartPath);
                    }

                    // 如果有关键字筛选，检查是否匹配
                    if (filterKeywords != null && filterKeywords.Length > 0)
                    {
                        bool shouldProcess = false;
                        foreach (string keyword in filterKeywords)
                        {
                            if (!string.IsNullOrEmpty(keyword) && partName.Contains(keyword))
                            {
                                shouldProcess = true;
                                break;
                            }
                        }

                        if (!shouldProcess)
                        {
                            continue;
                        }
                    }

                    string resolvedPath = ResolvePartPath(bomPart.PartPath);
                    if (string.IsNullOrEmpty(resolvedPath))
                    {
                        continue;
                    }

                    if (sheetMetalPartsOnly
                        && pathToBomCategory.TryGetValue(resolvedPath, out string bomCachedCategory)
                        && !ShouldQueueSheetMetalPart(
                            bomCachedCategory,
                            sheetMetalExpandExportOnly,
                            partName,
                            out bool skippedExpandErrorFromCache))
                    {
                        skippedFromBomCategory++;
                        PerfTimingLog.WriteRow(
                            "part_skip_bom_cache",
                            partName,
                            totalMs: 0,
                            note: skippedExpandErrorFromCache
                                ? $"BOM缓存跳过 钣金件展开错误 category={bomCachedCategory}"
                                : $"BOM缓存跳过 category={bomCachedCategory}");
                        continue;
                    }

                    if (pipePartsOnly
                        && pathToBomCategory.TryGetValue(resolvedPath, out string bomCachedPipeCategory)
                        && !asm2bom.IsPipePartCategory(bomCachedPipeCategory))
                    {
                        skippedFromBomCategory++;
                        PerfTimingLog.WriteRow(
                            "part_skip_bom_cache",
                            partName,
                            totalMs: 0,
                            note: $"BOM缓存跳过 category={bomCachedPipeCategory}");
                        continue;
                    }

                    if (skipPartsWithExistingDrawing)
                    {
                        string existingDrwPath = Path.ChangeExtension(resolvedPath, ".slddrw");
                        if (!string.IsNullOrEmpty(existingDrwPath) && File.Exists(existingDrwPath))
                        {
                            skippedExistingDrawing++;
                            PerfTimingLog.WriteRow(
                                "part_skip_existing_drw",
                                partName,
                                totalMs: 0,
                                note: $"已有工程图 {existingDrwPath}");
                            continue;
                        }
                    }

                    if (partsToProcess.TryGetValue(resolvedPath, out string? alreadyQueuedName))
                    {
                        if (!string.Equals(alreadyQueuedName, partName, StringComparison.OrdinalIgnoreCase))
                        {
                            Console.WriteLine($"提示：同一零件文件将只导出一次 STEP，已排队「{alreadyQueuedName}」，跳过同名重复项「{partName}」（路径：{resolvedPath}）");
                        }

                        continue;
                    }

                    partsToProcess[resolvedPath] = partName;
                    Debug.WriteLine($"[BOM缓存] 找到零件: {partName}, 路径: {resolvedPath}");
                }
                
                if (skippedFromBomCategory > 0)
                {
                    Console.WriteLine($"BOM 类别缓存已跳过 {skippedFromBomCategory} 个非钣金件（未 OpenDoc）");
                }

                if (skippedExistingDrawing > 0)
                {
                    Console.WriteLine($"已有 SLDDRW 跳过 {skippedExistingDrawing} 个零件（未 OpenDoc）");
                }

                if (skippedSuppressed > 0)
                {
                    Console.WriteLine($"压缩（抑制）组件跳过 {skippedSuppressed} 个零件（未 OpenDoc）");
                }

                Console.WriteLine($"筛选后共需处理 {partsToProcess.Count} 个零件");

                if (reportPlan)
                {
                    RefreshPlanProgressStore.SetTotalParts(partsToProcess.Count);
                    RefreshPlanProgressStore.SetRawParts(
                        partsToProcess.Select(kvp =>
                        {
                            pathToBomCategory.TryGetValue(kvp.Key, out string? cat);
                            return new RefreshPlanPart
                            {
                                PartName = kvp.Value ?? string.Empty,
                                PartPath = kvp.Key ?? string.Empty,
                                Category = cat ?? string.Empty,
                            };
                        }));
                    RefreshPlanProgressStore.SetDynamicStageDone(
                        "筛选钣金队列",
                        $"{partsToProcess.Count} 件待处理");
                }
                
                if (partsToProcess.Count == 0)
                {
                    Console.WriteLine("没有找到需要处理的零件。");
                    return new string[0];
                }
                
                int processedCount = 0;
                int totalCount = partsToProcess.Count;
                int bomQueueTotal = totalCount + skippedFromBomCategory + skippedExistingDrawing + skippedSuppressed;
                var batchSw = Stopwatch.StartNew();
                long totalOpenMs = 0;
                long totalCategoryMs = 0;
                long totalActionMs = 0;
                long totalCloseMs = 0;
                long totalReloadMs = 0;
                long totalActivateMs = 0;
                long totalCloseDocMs = 0;
                int sheetMetalProcessed = 0;
                int skippedNonSheetMetal = skippedFromBomCategory + skippedExistingDrawing + skippedSuppressed;
                bool useFastDiscardClose = discardPartFileChangesOnClose;
                var pendingCloses = new List<PendingPartClose>();

                bool prevCommandInProgress = swApp.CommandInProgress;
                swApp.CommandInProgress = true;
                bool prevUserControl = swApp.UserControl;
                if (useFastDiscardClose)
                {
                    swApp.UserControl = false;
                    Console.WriteLine("快速关闭：每件导出后先 Reload 再 CloseDoc（免逐件激活装配体，避免脏文档慢关）。");
                }

                try
                {
                // 处理每个零件
                foreach (var kvp in partsToProcess)
                {
                    string partPath = kvp.Key;
                    string partName = kvp.Value;
                    string stageKey = reportPlan ? $"{stagePrefix}{partName}" : string.Empty;
                    
                    processedCount++;
                    Console.WriteLine($"[{processedCount}/{totalCount}] 正在处理: {partName}");
                    try
                    {
                        // 进度窗回调（零件清单来自 BOM，不遍历特征树）：当前第几件/总件数/零件名。
                        progressCallback?.Invoke(processedCount, totalCount, partName);
                    }
                    catch (Exception progressEx)
                    {
                        Debug.WriteLine($"asm2do progressCallback: {progressEx.Message}");
                    }

                    if (reportPlan)
                    {
                        RefreshPlanProgressStore.SetCurrentPartIndex(processedCount, partName);
                        RefreshPlanProgressStore.SetDynamicStageRunning(stageKey, "打开零件");
                    }

                    if (shouldSkipBeforeOpen != null)
                    {
                        bool skipOpen = false;
                        try
                        {
                            skipOpen = shouldSkipBeforeOpen(partPath, partName);
                        }
                        catch (Exception skipEx)
                        {
                            Debug.WriteLine($"asm2do shouldSkipBeforeOpen: {skipEx.Message}");
                        }

                        if (skipOpen)
                        {
                            if (reportPlan)
                            {
                                RefreshPlanProgressStore.AppendDynamicStageDetail(
                                    stageKey,
                                    "SkipUnmodified",
                                    "OpenDoc 前跳过",
                                    0);
                                RefreshPlanProgressStore.SetDynamicStageDone(stageKey, "跳过（未打开）");
                            }

                            if (!docnameCount.ContainsKey(partPath))
                            {
                                docnameCount[partPath] = 0;
                            }

                            docnameCount[partPath]++;
                            Console.WriteLine($"[{processedCount}/{totalCount}] {partName}: OpenDoc 前跳过");
                            continue;
                        }
                    }

                    var partSw = Stopwatch.StartNew();
                    
                    // 打开零件文档
                    int openErrors = 0;
                    int openWarnings = 0;
                    var openSw = Stopwatch.StartNew();
                    ModelDoc2 partDoc = (ModelDoc2)swApp.OpenDoc6(
                        partPath, 
                        (int)swDocumentTypes_e.swDocPART, 
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent, 
                        "", 
                        ref openErrors, 
                        ref openWarnings
                    );
                    openSw.Stop();
                    totalOpenMs += openSw.ElapsedMilliseconds;
                    if (reportPlan)
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            stageKey,
                            "OpenDoc",
                            partDoc != null ? "" : $"errors={openErrors}, warnings={openWarnings}",
                            openSw.ElapsedMilliseconds);
                    }
                    
                    if (partDoc != null)
                    {
                        // ExportToDWG 需要文档可见；仅在 FastClosePartDocument 关闭前再隐藏。
                        try
                        {
                            partDoc.Visible = true;
                        }
                        catch
                        {
                            // 忽略
                        }

                        if (sheetMetalPartsOnly
                            && (!pathToBomCategory.TryGetValue(partPath, out string cachedCat)
                                || string.IsNullOrEmpty(cachedCat)))
                        {
                            var catSw = Stopwatch.StartNew();
                            string category = asm2bom.ComputeBomStylePartCategory(partDoc, null, false, partName).Category;
                            catSw.Stop();
                            totalCategoryMs += catSw.ElapsedMilliseconds;
                            if (!ShouldQueueSheetMetalPart(
                                    category,
                                    sheetMetalExpandExportOnly,
                                    partName,
                                    out bool skippedExpandErrorLive))
                            {
                                skippedNonSheetMetal++;
                                Console.WriteLine(
                                    skippedExpandErrorLive
                                        ? $"[{processedCount}/{totalCount}] 跳过钣金件展开错误: {partName}（现场分类 {category}） 耗时 {partSw.ElapsedMilliseconds}ms"
                                        : $"[{processedCount}/{totalCount}] 跳过非钣金件: {partName}（无 BOM 类别缓存，现场分类 {category}） 耗时 {partSw.ElapsedMilliseconds}ms");
                                if (reportPlan)
                                {
                                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                                        stageKey,
                                        "CategoryCheck",
                                        category,
                                        catSw.ElapsedMilliseconds);
                                }
                                PartCloseTiming skipCloseTiming = ClosePartAfterProcessing(
                                    swApp,
                                    partDoc,
                                    partPath,
                                    assemblyTitleForClose,
                                    discardPartFileChangesOnClose);
                                AccumulateCloseTiming(
                                    skipCloseTiming,
                                    ref totalCloseMs,
                                    ref totalReloadMs,
                                    ref totalActivateMs,
                                    ref totalCloseDocMs);
                                if (reportPlan)
                                {
                                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                                        stageKey,
                                        "Close",
                                        FormatCloseNote(skipCloseTiming, category),
                                        skipCloseTiming.TotalMs);
                                    RefreshPlanProgressStore.SetDynamicStageDone(
                                        stageKey,
                                        skippedExpandErrorLive ? "跳过：钣金件展开错误" : "跳过：非钣金件");
                                }
                                string skipCloseNote = FormatCloseNote(skipCloseTiming, category);
                                PerfTimingLog.WriteRow(
                                    "part_skip",
                                    partName,
                                    openMs: openSw.ElapsedMilliseconds,
                                    categoryMs: catSw.ElapsedMilliseconds,
                                    closeMs: skipCloseTiming.TotalMs,
                                    reloadMs: skipCloseTiming.ReloadMs,
                                    activateMs: skipCloseTiming.ActivateMs,
                                    closeDocMs: skipCloseTiming.CloseDocMs,
                                    totalMs: partSw.ElapsedMilliseconds,
                                    note: skipCloseNote);

                                continue;
                            }
                        }

                        if (pipePartsOnly
                            && (!pathToBomCategory.TryGetValue(partPath, out string cachedPipeCat)
                                || string.IsNullOrEmpty(cachedPipeCat)))
                        {
                            var catSw = Stopwatch.StartNew();
                            string category = asm2bom.ComputeBomStylePartCategory(partDoc, null, false, partName).Category;
                            catSw.Stop();
                            totalCategoryMs += catSw.ElapsedMilliseconds;
                            if (!asm2bom.IsPipePartCategory(category))
                            {
                                skippedNonSheetMetal++;
                                Console.WriteLine(
                                    $"[{processedCount}/{totalCount}] 跳过非管件: {partName}（无 BOM 类别缓存，现场分类 {category}） 耗时 {partSw.ElapsedMilliseconds}ms");
                                if (reportPlan)
                                {
                                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                                        stageKey,
                                        "CategoryCheck",
                                        category,
                                        catSw.ElapsedMilliseconds);
                                }
                                PartCloseTiming skipCloseTiming = ClosePartAfterProcessing(
                                    swApp,
                                    partDoc,
                                    partPath,
                                    assemblyTitleForClose,
                                    discardPartFileChangesOnClose);
                                AccumulateCloseTiming(
                                    skipCloseTiming,
                                    ref totalCloseMs,
                                    ref totalReloadMs,
                                    ref totalActivateMs,
                                    ref totalCloseDocMs);
                                if (reportPlan)
                                {
                                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                                        stageKey,
                                        "Close",
                                        FormatCloseNote(skipCloseTiming, category),
                                        skipCloseTiming.TotalMs);
                                    RefreshPlanProgressStore.SetDynamicStageDone(stageKey, "跳过：非管件");
                                }
                                string skipCloseNote = FormatCloseNote(skipCloseTiming, category);
                                PerfTimingLog.WriteRow(
                                    "part_skip",
                                    partName,
                                    openMs: openSw.ElapsedMilliseconds,
                                    categoryMs: catSw.ElapsedMilliseconds,
                                    closeMs: skipCloseTiming.TotalMs,
                                    reloadMs: skipCloseTiming.ReloadMs,
                                    activateMs: skipCloseTiming.ActivateMs,
                                    closeDocMs: skipCloseTiming.CloseDocMs,
                                    totalMs: partSw.ElapsedMilliseconds,
                                    note: skipCloseNote);

                                continue;
                            }
                        }

                        sheetMetalProcessed++;
                        if (reportPlan)
                        {
                            RefreshPlanProgressStore.SetDynamicStageMessage(stageKey, "执行操作");
                        }
                        // 执行操作
                        var actionSw = Stopwatch.StartNew();
                        CurrentProgressStageKey = reportPlan ? stageKey : null;
                        int exportedCount;
                        try
                        {
                            exportedCount = action.Invoke(partDoc, swApp);
                        }
                        finally
                        {
                            CurrentProgressStageKey = null;
                        }
                        actionSw.Stop();
                        totalActionMs += actionSw.ElapsedMilliseconds;

                        if (exportedCount > 0)
                        {
                            Console.WriteLine(
                                $"[{processedCount}/{totalCount}] {partName}: 已导出 {exportedCount} 个展开 DWG");
                            foreach (string savedPath in exportdwg2_body.LastExportedPaths)
                            {
                                Console.WriteLine($"  保存位置: {savedPath}");
                            }
                        }
                        else if (sheetMetalPartsOnly)
                        {
                            Console.WriteLine(
                                $"[{processedCount}/{totalCount}] {partName}: 未导出展开 DWG（请查看上方 exportdwg2_body 日志）");
                        }
                        
                        // 记录统计信息
                        if (!docnameCount.ContainsKey(partPath))
                        {
                            docnameCount[partPath] = 0;
                        }
                        docnameCount[partPath]++;
                        
                        if (!dwgExportCount.ContainsKey(partPath))
                        {
                            dwgExportCount[partPath] = 0;
                        }
                        dwgExportCount[partPath] = exportedCount;
                        
                        PartCloseTiming closeTiming = ClosePartAfterProcessing(
                            swApp,
                            partDoc,
                            partPath,
                            assemblyTitleForClose,
                            discardPartFileChangesOnClose);
                        AccumulateCloseTiming(
                            closeTiming,
                            ref totalCloseMs,
                            ref totalReloadMs,
                            ref totalActivateMs,
                            ref totalCloseDocMs);
                        if (reportPlan)
                        {
                            RefreshPlanProgressStore.AppendDynamicStageDetail(
                                stageKey,
                                "Close",
                                FormatCloseNote(closeTiming, $"[{processedCount}/{totalCount}]"),
                                closeTiming.TotalMs);
                            RefreshPlanProgressStore.SetDynamicStageDone(
                                stageKey,
                                $"总 {partSw.ElapsedMilliseconds}ms · open={openSw.ElapsedMilliseconds} action={actionSw.ElapsedMilliseconds} close={closeTiming.TotalMs}");
                        }

                        PerfTimingLog.WriteRow(
                            "part",
                            partName,
                            openMs: openSw.ElapsedMilliseconds,
                            actionMs: actionSw.ElapsedMilliseconds,
                            closeMs: closeTiming.TotalMs,
                            reloadMs: closeTiming.ReloadMs,
                            activateMs: closeTiming.ActivateMs,
                            closeDocMs: closeTiming.CloseDocMs,
                            totalMs: partSw.ElapsedMilliseconds,
                            exported: exportedCount,
                            note: FormatCloseNote(closeTiming, $"[{processedCount}/{totalCount}]"));
                        string closeLabel = closeTiming.UsedReload
                            ? $"close(r={closeTiming.ReloadMs}ms+doc={closeTiming.CloseDocMs}ms)"
                            : $"close={closeTiming.TotalMs}ms";
                        Console.WriteLine(
                            $"[{processedCount}/{totalCount}] {partName} 耗时 {partSw.ElapsedMilliseconds}ms (open={openSw.ElapsedMilliseconds}ms action={actionSw.ElapsedMilliseconds}ms {closeLabel}) exp={exportedCount} "
                            + $"进度: {(processedCount * 100.0 / totalCount):F1}%");
                    }
                    else
                    {
                        Console.WriteLine($"警告：无法打开零件 {partName}，路径: {partPath}，errors={openErrors}, warnings={openWarnings}");
                        if (reportPlan)
                        {
                            RefreshPlanProgressStore.SetStageError(stageKey, $"无法打开 errors={openErrors}");
                        }
                    }
                }

                if (pendingCloses.Count > 0)
                {
                    FlushPendingPartCloses(
                        swApp,
                        pendingCloses,
                        assemblyTitleForClose,
                        discardPartFileChangesOnClose,
                        ref totalCloseMs,
                        ref totalReloadMs,
                        ref totalActivateMs,
                        ref totalCloseDocMs);
                }

                batchSw.Stop();
                string summaryNote = useFastDiscardClose
                    ? $"打开队列={totalCount} close=immediate_fast"
                    : $"打开队列={totalCount}";
                PerfTimingLog.WriteRow(
                    "asm2do_summary",
                    totalMs: batchSw.ElapsedMilliseconds,
                    openMs: totalOpenMs,
                    categoryMs: totalCategoryMs,
                    actionMs: totalActionMs,
                    closeMs: totalCloseMs,
                    reloadMs: totalReloadMs,
                    activateMs: totalActivateMs,
                    closeDocMs: totalCloseDocMs,
                    queueCount: bomQueueTotal,
                    sheetMetalCount: sheetMetalProcessed,
                    skippedCount: skippedNonSheetMetal,
                    note: summaryNote);

                Console.WriteLine("\n========== 零件统计信息 ==========");
                foreach (var kvp in docnameCount.OrderBy(x => x.Key))
                {
                    string partName = Path.GetFileName(kvp.Key);
                    int refCount = kvp.Value;
                    int exportCount = dwgExportCount.ContainsKey(kvp.Key) ? dwgExportCount[kvp.Key] : 0;
                    Console.WriteLine($"{partName}: 引用 {refCount} 次，导出 {exportCount} 个文件");
                }
                Console.WriteLine($"\n总计：{docnameCount.Count} 个零件，共导出 {dwgExportCount.Values.Sum()} 个文件");
                Console.WriteLine("---------- 批量耗时汇总 ----------");
                Console.WriteLine($"  打开: {totalOpenMs}ms  分类检查: {totalCategoryMs}ms  Action: {totalActionMs}ms");
                Console.WriteLine($"  关闭合计: {totalCloseMs}ms  (Reload={totalReloadMs}ms Activate={totalActivateMs}ms CloseDoc={totalCloseDocMs}ms)");
                Console.WriteLine($"  批处理总耗时: {batchSw.ElapsedMilliseconds}ms");
                Console.WriteLine("====================================\n");

                List<string> resultList = new List<string>(docnameCount.Keys);
                return resultList.ToArray();
                }
                finally
                {
                    if (pendingCloses.Count > 0)
                    {
                        try
                        {
                            Console.WriteLine($"批量关闭（finally）：剩余 {pendingCloses.Count} 个零件文档…");
                            FlushPendingPartCloses(
                                swApp,
                                pendingCloses,
                                assemblyTitleForClose,
                                discardPartFileChangesOnClose,
                                ref totalCloseMs,
                                ref totalReloadMs,
                                ref totalActivateMs,
                                ref totalCloseDocMs);
                        }
                        catch (Exception flushEx)
                        {
                            Debug.WriteLine($"FlushPendingPartCloses (finally): {flushEx.Message}");
                        }
                    }

                    if (useFastDiscardClose)
                    {
                        swApp.UserControl = prevUserControl;
                    }

                    swApp.CommandInProgress = prevCommandInProgress;
                }

            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }

            return null;
        }

        /// <summary>批量展开导出仅含「钣金件」；K 检查等含「钣金件展开错误」。</summary>
        private static bool ShouldQueueSheetMetalPart(
            string? category,
            bool sheetMetalExpandExportOnly,
            string partName,
            out bool skippedAsExpandError)
        {
            skippedAsExpandError = false;
            string cat = (category ?? string.Empty).Trim();
            if (sheetMetalExpandExportOnly)
            {
                if (asm2bom.IsSheetMetalExpandErrorCategory(cat))
                {
                    skippedAsExpandError = true;
                    RecordSkippedExpandErrorPart(partName);
                    return false;
                }

                return asm2bom.IsSheetMetalExpandCategory(cat);
            }

            return asm2bom.IsSheetMetalBomCategory(cat);
        }

        private static void RecordSkippedExpandErrorPart(string partName)
        {
            string t = (partName ?? string.Empty).Trim();
            if (t.Length == 0)
            {
                return;
            }

            if (!LastSkippedExpandErrorPartNamesInternal.Contains(t, StringComparer.OrdinalIgnoreCase))
            {
                LastSkippedExpandErrorPartNamesInternal.Add(t);
            }
        }

        /// <summary>批量展开导出结束后弹窗：列出因「钣金件展开错误」跳过的零件。</summary>
        public static void NotifySkippedExpandErrorsIfAny(SldWorks? swApp)
        {
            if (swApp == null || LastSkippedExpandErrorPartNamesInternal.Count == 0)
            {
                return;
            }

            const int maxShow = 8;
            var names = LastSkippedExpandErrorPartNamesInternal;
            string preview = string.Join("、", names.Take(maxShow));
            if (names.Count > maxShow)
            {
                preview += $" 等共 {names.Count} 个";
            }

            swApp.SendMsgToUser(
                $"以下 {names.Count} 个零件 BOM 类别为「钣金件展开错误」，已跳过批量展开导出，请先修正展开后再导出：\n{preview}");
        }

        private struct PartCloseTiming
        {
            public long ReloadMs;
            public long ActivateMs;
            public long CloseDocMs;
            public bool UsedReload;
            public long TotalMs => ReloadMs + ActivateMs + CloseDocMs;
        }

        private sealed class PendingPartClose
        {
            public PendingPartClose(ModelDoc2 doc, string path, string partName)
            {
                Doc = doc;
                Path = path;
                PartName = partName;
            }

            public ModelDoc2 Doc { get; }
            public string Path { get; }
            public string PartName { get; }
        }

        private static void AccumulateCloseTiming(
            PartCloseTiming timing,
            ref long totalCloseMs,
            ref long totalReloadMs,
            ref long totalActivateMs,
            ref long totalCloseDocMs)
        {
            totalCloseMs += timing.TotalMs;
            totalReloadMs += timing.ReloadMs;
            totalActivateMs += timing.ActivateMs;
            totalCloseDocMs += timing.CloseDocMs;
        }

        private static string FormatCloseNote(PartCloseTiming timing, string suffix)
        {
            string mode = timing.UsedReload ? "reload_then_close" : "direct_close";
            return string.IsNullOrEmpty(suffix) ? mode : $"{suffix} {mode}";
        }

        /// <summary>
        /// 单件处理结束后的关闭：批量展开先短 Reload 再 CloseDoc（脏文档直接关会 ~5s）；其它命令保持原逻辑。
        /// </summary>
        private static PartCloseTiming ClosePartAfterProcessing(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string partPath,
            string? assemblyTitle,
            bool discardPartFileChangesOnClose)
        {
            if (discardPartFileChangesOnClose)
            {
                return FastClosePartDocument(
                    swApp,
                    partDoc,
                    partPath,
                    assemblyTitle,
                    discardPartFileChangesOnClose: true,
                    activateAssemblyBeforeClose: false,
                    tryCloseWithoutReloadFirst: false);
            }

            return FastClosePartDocument(
                swApp,
                partDoc,
                partPath,
                assemblyTitle,
                discardPartFileChangesOnClose: false,
                activateAssemblyBeforeClose: true,
                tryCloseWithoutReloadFirst: false);
        }

        private static void HidePartDocument(ModelDoc2 partDoc)
        {
            try
            {
                partDoc.Visible = false;
            }
            catch
            {
                // 忽略
            }
        }

        /// <summary>
        /// 循环结束后批量关闭：装配体只激活一次；每件先 Reload 再 CloseDoc。
        /// </summary>
        private static void FlushPendingPartCloses(
            SldWorks swApp,
            List<PendingPartClose> pending,
            string? assemblyTitle,
            bool discardPartFileChangesOnClose,
            ref long totalCloseMs,
            ref long totalReloadMs,
            ref long totalActivateMs,
            ref long totalCloseDocMs)
        {
            if (swApp == null || pending == null || pending.Count == 0)
            {
                return;
            }

            int count = pending.Count;
            var batchCloseSw = Stopwatch.StartNew();
            bool prevUserControl = swApp.UserControl;
            swApp.UserControl = false;
            long batchActivateMs = 0;
            long batchReloadMs = 0;
            long batchCloseDocMs = 0;
            int directCloseCount = 0;
            int reloadFallbackCount = 0;

            try
            {
                batchActivateMs = ActivateAssemblyDocument(swApp, assemblyTitle);
                PumpStaMessagesIfHosted();

                foreach (PendingPartClose item in pending)
                {
                    PartCloseTiming timing = FastClosePartDocument(
                        swApp,
                        item.Doc,
                        item.Path,
                        assemblyTitle,
                        discardPartFileChangesOnClose,
                        activateAssemblyBeforeClose: false,
                        tryCloseWithoutReloadFirst: false);
                    AccumulateCloseTiming(
                        timing,
                        ref totalCloseMs,
                        ref totalReloadMs,
                        ref totalActivateMs,
                        ref totalCloseDocMs);
                    batchReloadMs += timing.ReloadMs;
                    batchCloseDocMs += timing.CloseDocMs;

                    if (timing.UsedReload)
                    {
                        reloadFallbackCount++;
                    }
                    else
                    {
                        directCloseCount++;
                    }

                    string closeNote = timing.UsedReload ? "reload_then_close" : "direct_close";
                    PerfTimingLog.WriteRow(
                        "part_close",
                        item.PartName,
                        closeMs: timing.TotalMs,
                        reloadMs: timing.ReloadMs,
                        activateMs: timing.ActivateMs,
                        closeDocMs: timing.CloseDocMs,
                        note: closeNote);
                }
            }
            finally
            {
                swApp.UserControl = prevUserControl;
                pending.Clear();
            }

            batchCloseSw.Stop();
            Console.WriteLine(
                $"批量关闭完成：{count} 个零件，direct={directCloseCount} reload_fallback={reloadFallbackCount}，耗时 {batchCloseSw.ElapsedMilliseconds}ms");
            PerfTimingLog.WriteRow(
                "batch_close",
                closeMs: batchCloseSw.ElapsedMilliseconds,
                activateMs: batchActivateMs,
                reloadMs: batchReloadMs,
                closeDocMs: batchCloseDocMs,
                note: $"count={count} direct={directCloseCount} reload_then_close={reloadFallbackCount}");
        }

        /// <summary>
        /// 批量循环内关闭零件：隐藏窗口、可选切回装配体后 CloseDoc。
        /// <paramref name="tryCloseWithoutReloadFirst"/> 为 true 时先 ClearSaveFlag + CloseDoc（脏钣金件常 ~5s），失败再 Reload；批量展开应传 false，始终先 Reload。
        /// </summary>
        private static PartCloseTiming FastClosePartDocument(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string partPath,
            string? assemblyTitle,
            bool discardPartFileChangesOnClose,
            bool activateAssemblyBeforeClose = true,
            bool tryCloseWithoutReloadFirst = false)
        {
            var timing = new PartCloseTiming();
            if (swApp == null || partDoc == null)
            {
                return timing;
            }

            HidePartDocument(partDoc);

            string closeKey = ResolveCloseDocumentKey(partDoc, partPath);
            bool skipReloadThisPass = discardPartFileChangesOnClose && tryCloseWithoutReloadFirst;

            if (discardPartFileChangesOnClose && !skipReloadThisPass)
            {
                timing.ReloadMs = TryDiscardPartChangesFromDisk(partDoc, partPath);
                timing.UsedReload = true;
            }
            else if (skipReloadThisPass)
            {
                TryClearSaveFlag(partDoc);
                timing.ActivateMs += ActivateDocument(swApp, closeKey);
            }

            if (activateAssemblyBeforeClose)
            {
                timing.ActivateMs = ActivateAssemblyDocument(swApp, assemblyTitle);
            }

            PumpStaMessagesIfHosted();

            timing.CloseDocMs += InvokeCloseDocument(swApp, closeKey, partPath);
            PumpStaMessagesIfHosted();

            if (skipReloadThisPass && IsDocumentStillOpen(swApp, partDoc, closeKey, partPath))
            {
                timing.ReloadMs += TryDiscardPartChangesFromDisk(partDoc, partPath);
                timing.UsedReload = true;
                PumpStaMessagesIfHosted();
                timing.CloseDocMs += InvokeCloseDocument(swApp, closeKey, partPath);
            }

            return timing;
        }

        private static long ActivateAssemblyDocument(SldWorks swApp, string? assemblyTitle) =>
            ActivateDocument(swApp, assemblyTitle);

        private static long ActivateDocument(SldWorks swApp, string? documentTitle)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(documentTitle))
            {
                return 0;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                int actErr = 0;
                swApp.ActivateDoc3(
                    documentTitle.Trim(),
                    false,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref actErr);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ActivateDocument({documentTitle}): {ex.Message}");
            }

            sw.Stop();
            return sw.ElapsedMilliseconds;
        }

        private static string ResolveCloseDocumentKey(ModelDoc2 partDoc, string partPath)
        {
            string closeKey = partDoc.GetTitle()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(closeKey))
            {
                closeKey = partPath?.Trim() ?? string.Empty;
            }

            return closeKey;
        }

        private static long InvokeCloseDocument(SldWorks swApp, string closeKey, string partPath)
        {
            var sw = Stopwatch.StartNew();
            if (swApp == null || string.IsNullOrEmpty(closeKey))
            {
                sw.Stop();
                return sw.ElapsedMilliseconds;
            }

            try
            {
                swApp.CloseDoc(closeKey);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"InvokeCloseDocument CloseDoc({closeKey}): {ex.Message}");
                if (!string.IsNullOrEmpty(partPath)
                    && !string.Equals(closeKey, partPath, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        swApp.CloseDoc(partPath);
                    }
                    catch
                    {
                        // 忽略
                    }
                }
            }

            sw.Stop();
            return sw.ElapsedMilliseconds;
        }

        private static bool IsDocumentStillOpen(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string closeKey,
            string partPath)
        {
            if (swApp == null || partDoc == null)
            {
                return false;
            }

            if (IsSameOpenDocument(TryGetOpenDocument(swApp, closeKey), partDoc))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(partPath)
                && !string.Equals(closeKey, partPath, StringComparison.OrdinalIgnoreCase)
                && IsSameOpenDocument(TryGetOpenDocument(swApp, partPath), partDoc))
            {
                return true;
            }

            return false;
        }

        private static bool IsSameOpenDocument(ModelDoc2? candidate, ModelDoc2 partDoc)
        {
            if (candidate == null)
            {
                return false;
            }

            try
            {
                return ReferenceEquals(candidate, partDoc);
            }
            catch
            {
                string a = candidate.GetTitle()?.Trim() ?? string.Empty;
                string b = partDoc.GetTitle()?.Trim() ?? string.Empty;
                return !string.IsNullOrEmpty(a)
                    && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static ModelDoc2? TryGetOpenDocument(SldWorks swApp, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            try
            {
                return swApp.GetOpenDocumentByName(name.Trim()) as ModelDoc2;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Interop 版本差异：尝试清除“已修改”标记，便于 CommandInProgress 下直接 CloseDoc。</summary>
        private static void TryClearSaveFlag(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.InvokeMethod;
            try
            {
                MethodInfo? setSaveFlag = ((object)partDoc).GetType().GetMethod(
                    "SetSaveFlag",
                    flags,
                    null,
                    new[] { typeof(bool) },
                    null);
                setSaveFlag?.Invoke(partDoc, new object[] { false });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryClearSaveFlag: {ex.Message}");
            }
        }

        /// <summary>关闭前从磁盘重载，丢弃展开/折弯修正等未保存修改，使 CloseDoc 无需写盘。</summary>
        private static long TryDiscardPartChangesFromDisk(ModelDoc2 partDoc, string partPath)
        {
            var sw = Stopwatch.StartNew();
            string path = partPath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                path = partDoc.GetPathName()?.Trim() ?? string.Empty;
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                sw.Stop();
                return sw.ElapsedMilliseconds;
            }

            string cfg = string.Empty;
            try
            {
                ConfigurationManager? cm = partDoc.ConfigurationManager;
                Configuration? active = cm?.ActiveConfiguration;
                cfg = active?.Name ?? string.Empty;
            }
            catch
            {
                // 忽略
            }

            if (TryInvokeReloadOrReplace(partDoc, path, cfg))
            {
                sw.Stop();
                return sw.ElapsedMilliseconds;
            }

            try
            {
                object? ext = partDoc.Extension;
                if (ext != null && TryInvokeReloadOrReplace(ext, path, cfg))
                {
                    sw.Stop();
                    return sw.ElapsedMilliseconds;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryDiscardPartChangesFromDisk Extension: {ex.Message}");
            }

            Debug.WriteLine($"TryDiscardPartChangesFromDisk: 未找到可用的 ReloadOrReplace ({path})");
            sw.Stop();
            return sw.ElapsedMilliseconds;
        }

        /// <summary>Interop 版本差异大，按参数个数尝试 ReloadOrReplace。</summary>
        private static bool TryInvokeReloadOrReplace(object target, string path, string configurationName)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.InvokeMethod;
            foreach (MethodInfo method in target.GetType().GetMethods(flags))
            {
                if (!string.Equals(method.Name, "ReloadOrReplace", StringComparison.Ordinal))
                {
                    continue;
                }

                ParameterInfo[] ps = method.GetParameters();
                object?[]? args = BuildReloadOrReplaceArguments(ps, path, configurationName);
                if (args == null)
                {
                    continue;
                }

                try
                {
                    object? result = method.Invoke(target, args);
                    if (result is bool ok && !ok)
                    {
                        Debug.WriteLine("TryInvokeReloadOrReplace: ReloadOrReplace 返回 false");
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"TryInvokeReloadOrReplace({ps.Length} args): {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            return false;
        }

        private static object?[]? BuildReloadOrReplaceArguments(
            ParameterInfo[] parameters,
            string path,
            string configurationName)
        {
            if (parameters.Length == 0)
            {
                return Array.Empty<object?>();
            }

            if (parameters.Length == 1)
            {
                return new object?[] { path };
            }

            if (parameters.Length == 2)
            {
                return new object?[] { path, configurationName };
            }

            if (parameters.Length == 3)
            {
                return new object?[] { path, configurationName, true };
            }

            if (parameters.Length == 4)
            {
                return new object?[] { path, configurationName, true, 0 };
            }

            if (parameters.Length == 5)
            {
                return new object?[] { path, configurationName, true, 0, false };
            }

            return null;
        }

        private static void PumpStaMessagesIfHosted()
        {
            try
            {
                if (Application.MessageLoop)
                {
                    Application.DoEvents();
                }
            }
            catch
            {
                // 忽略
            }
        }

        /// <summary>
        /// 清理文件路径：去掉末尾的"-数字"后缀
        /// </summary>
        static private string ResolvePartPath(string pathName)
        {
            if (string.IsNullOrWhiteSpace(pathName))
            {
                return string.Empty;
            }

            string originalPath = pathName.Trim().Replace(@"\\", "/");
            if (File.Exists(originalPath))
            {
                return originalPath;
            }

            // 兼容历史逻辑：仅在原始路径不存在时，尝试去掉末尾 "-数字" 后缀
            string fileName = Path.GetFileName(originalPath);
            string directory = Path.GetDirectoryName(originalPath);
            string fileNameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);

            int lastDashIndex = fileNameWithoutExt.LastIndexOf('-');
            if (lastDashIndex > 0 && lastDashIndex < fileNameWithoutExt.Length - 1)
            {
                string suffix = fileNameWithoutExt.Substring(lastDashIndex + 1);
                if (int.TryParse(suffix, out _))
                {
                    string compatName = fileNameWithoutExt.Substring(0, lastDashIndex) + extension;
                    string compatPath = Path.Combine(directory ?? string.Empty, compatName).Replace(@"\\", "/");
                    if (File.Exists(compatPath))
                    {
                        return compatPath;
                    }
                }
            }

            // 文件都不存在时，返回原始路径，便于上层输出准确错误定位
            return originalPath;
        }
        
        /// <summary>
        /// 根据零件名称查找对应的组件
        /// </summary>
        static private Component2 FindComponentByName(AssemblyDoc swAssembly, string partName)
        {
            object[] allComponents = (object[])swAssembly.GetComponents(false);
            
            foreach (object compObj in allComponents)
            {
                Component2 component = (Component2)compObj;
                string componentName = component.Name2;
                
                // 去掉"/"号及之前的文字
                int slashIndex = componentName.LastIndexOf('/');
                if (slashIndex >= 0 && slashIndex < componentName.Length - 1)
                {
                    componentName = componentName.Substring(slashIndex + 1);
                }
                
                // 去掉末尾的"-数字"部分
                int lastDashIndex = componentName.LastIndexOf('-');
                if (lastDashIndex > 0 && lastDashIndex < componentName.Length - 1)
                {
                    string suffix = componentName.Substring(lastDashIndex + 1);
                    if (int.TryParse(suffix, out _))
                    {
                        componentName = componentName.Substring(0, lastDashIndex);
                    }
                }
                
                // 比较名称
                if (componentName.Equals(partName, StringComparison.OrdinalIgnoreCase))
                {
                    return component;
                }
            }
            
            return null;
        }
    }
}

