using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy;
using SolidWorksAddinStudy.Services;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public class New_drw
    {
        private const string BendNoteFontName = "宋体";
        /// <summary>newdrw 新建工程图模板（全空 A4，无预置表格框）。</summary>
        private const string NewDrawingTemplateBaseName = "all_space_a4";

        /// <summary>最近一次 <see cref="run"/> 的质检摘要；供出图状态页展示（CheckError），null 表示无问题。</summary>
        public static string? LastCheckErrorForStatus { get; private set; }

        /// <summary>板厚对不上时写入出图状态的前缀；前端据此用蓝底展示。</summary>
        public const string PlateThicknessMismatchStatusPrefix = "板厚对不上";

        /// <summary>最近一次 <see cref="run"/> 因板厚/材质等前置检查中止时的原因；null 表示未中止或已正常完成。</summary>
        public static string? LastAbortReason { get; private set; }

        /// <summary>批量进度阶段键（asm2do 宿主）；单件无进度窗时为 null。</summary>
        static string? ProgressStageKey => asm2do.CurrentProgressStageKey;

        /// <summary>是否处于 asm2do 批量出图（如 asm2newdrw）。</summary>
        static bool IsBatchNewDrw => !string.IsNullOrWhiteSpace(ProgressStageKey);

        static void AppendCheckErrorForStatus(string? error)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                return;
            }

            string text = error.Trim();
            if (string.IsNullOrWhiteSpace(LastCheckErrorForStatus))
            {
                LastCheckErrorForStatus = text;
                return;
            }

            if (LastCheckErrorForStatus.IndexOf(text, StringComparison.Ordinal) >= 0)
            {
                return;
            }

            LastCheckErrorForStatus = LastCheckErrorForStatus.TrimEnd() + "\n" + text;
        }

        static void MarkProgress(string method, long elapsedMs, string message = "")
        {
            string? stageKey = ProgressStageKey;
            if (string.IsNullOrWhiteSpace(stageKey) || string.IsNullOrWhiteSpace(method))
            {
                return;
            }

            RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, method, message ?? "", elapsedMs);
        }

        /// <summary>弹窗/API 后可能被 SW 改回；创建视图前必须再压制交互，否则 CreateUnfoldedViewAt3 会进入鼠标落点。</summary>
        internal static void EnsureSilentDrawingAutomation(SldWorks? swApp)
        {
            if (swApp == null)
            {
                return;
            }

            swApp.CommandInProgress = true;
            swApp.UserControl = false;
        }

        static bool SelectParentDrawingView(ModelDoc2 swModel, View? parent)
        {
            if (swModel == null || parent == null || string.IsNullOrWhiteSpace(parent.Name))
            {
                return false;
            }

            try
            {
                swModel.ClearSelection2(true);
                return swModel.Extension.SelectByID2(parent.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>在指定坐标创建展开视图（NotAligned=true，禁止鼠标放置）。</summary>
        static View? CreateUnfoldedViewSilent(
            SldWorks swApp,
            ModelDoc2 swModel,
            DrawingDoc drawingDoc,
            View parent,
            double x,
            double y,
            string label)
        {
            EnsureSilentDrawingAutomation(swApp);
            if (!SelectParentDrawingView(swModel, parent))
            {
                Console.WriteLine($"[newdrw] {label}：未能选中父视图「{parent?.Name}」，仍尝试坐标落位");
            }

            // NotAligned=true：按 X/Y 落位；false 时 SW 常进入对齐/鼠标放置交互
            View? view = drawingDoc.CreateUnfoldedViewAt3(x, y, 0, true);
            if (view == null)
            {
                Console.WriteLine($"[newdrw] {label}：CreateUnfoldedViewAt3 返回 null");
            }

            return view;
        }

        static public void run(
            SldWorks swApp,
            ModelDoc2 swModel,
            string? assemblyPath = null,
            string? bodyName = null,
            IReadOnlyList<string>? bodyNames = null,
            string? bodyKeyword = null)
        {
            LastCheckErrorForStatus = null;
            LastAbortReason = null;
            // 强制忽略传入的装配体上下文，避免在零件出图时误用装配体路径
            if (!string.IsNullOrWhiteSpace(assemblyPath))
            {
                Console.WriteLine($"[New_drw] 忽略传入的装配体上下文: {assemblyPath}");
            }
            assemblyPath = string.Empty;
            ModelDoc2 partdoc = swModel;
            string? originalConfigurationName = partdoc.ConfigurationManager?.ActiveConfiguration?.Name?.Trim();
            bool prevCommandInProgress = swApp?.CommandInProgress ?? false;
            bool prevUserControl = swApp?.UserControl ?? true;
            if (swApp != null)
            {
                swApp.CommandInProgress = true;
                swApp.UserControl = false;
            }

            try
            {
                // 每次 newdrw 都执行一次切割清单刷新；已有工程图也必须更新实体板厚属性。
                var phaseSw = Stopwatch.StartNew();
                // 出图前始终执行 K 检查并修正折弯 K（与 exportdwg 一致；无论工程图是否已存在）
                checkk_factor.run(swApp, swModel, quiet: true);
                fix_bends_kcheck.Run(swApp, swModel, verboseLog: false);
                MarkProgress("KCheck", phaseSw.ElapsedMilliseconds);

                phaseSw.Restart();
                // 1058 圆弧折弯距：出图前对零件模型执行一次（仅违规弹窗）
                bool mayPullHole = selected_view_arc_bend_clearance.runForPart(swApp, swModel);
                MarkProgress("ArcBendClearance", phaseSw.ElapsedMilliseconds);

                phaseSw.Restart();
                // 尺寸变更记录库：匹配功能构件/零件名后检查拓扑圆直径是否仍残留旧值，
                // 若存在则让用户选择「修改」或「继续出图」。
                if (!PartDimensionChangeChecker.CheckAndConfirmForNewDrw(swApp, swModel, out string? dimensionChangeReason))
                {
                    MarkProgress("DimensionChangeConfirm", phaseSw.ElapsedMilliseconds, "abort");
                    LastAbortReason = string.IsNullOrWhiteSpace(dimensionChangeReason)
                        ? "检测到尺寸变更遗留，已停止出图"
                        : dimensionChangeReason;
                    return;
                }

                MarkProgress("DimensionChangeConfirm", phaseSw.ElapsedMilliseconds);

                partdoc = swModel;
                string fullpath = swModel.GetPathName()?.Trim() ?? "";
                string partTitle = partdoc.GetTitle()?.Trim() ?? "当前零件";
                if (string.IsNullOrWhiteSpace(fullpath))
                {
                    string unsavedMsg = $"零件「{partTitle}」尚未保存到磁盘，请先保存后再创建工程图。";
                    Console.WriteLine($"错误：{unsavedMsg}");
                    BridgeAutomationContext.NotifyUser(swApp, unsavedMsg);
                    return;
                }

                if (!File.Exists(fullpath))
                {
                    string missingMsg = $"零件文件不存在：{fullpath}，请先保存零件后再创建工程图。";
                    Console.WriteLine($"错误：{missingMsg}");
                    BridgeAutomationContext.NotifyUser(swApp, missingMsg);
                    return;
                }

                using IDisposable cutListRefreshScope = CutListProperties.BeginRefreshOnce(partdoc);
                string partname = Path.GetFileNameWithoutExtension(fullpath);
                if (string.IsNullOrWhiteSpace(partname))
                {
                    partname = partTitle;
                }

                phaseSw.Restart();
                // 数量优先取「刷新模型」出图状态 / 最近 BOM 缓存，避免零件自定义属性里的陈旧合计（如左右件加总成 4）。
                int partQuantity = ResolvePartQuantityForDrawing(swModel, partname, fullpath, out string qtySource);
                string? mirrorNote = DetectMirrorPartNote(partname, fullpath, partQuantity);
                if (!string.IsNullOrWhiteSpace(mirrorNote))
                {
                    Console.WriteLine(
                        $"[newdrw] 检测到镜像零件，将在信息表上方插入文本注释：{mirrorNote}（数量={partQuantity}，来源={qtySource}）");
                }

                clear_thread_hole_near_countersink.Run(swModel, partname, "new_drw");
                MarkProgress("PrepPart", phaseSw.ElapsedMilliseconds, qtySource);

                // 出图不走拓扑向量（Ollama 慢）；类别优先取「刷新模型」JSON PartType
                string? categoryHint = null;
                if (TryGetPartTypeFromDrawingStatus(partname, fullpath, out string statusPartType))
                {
                    categoryHint = statusPartType;
                    Console.WriteLine($"[newdrw] 类别取自刷新模型 JSON：{statusPartType}");
                }

                IReadOnlyList<Body2> allSolidBodies = multi_body_drawing_views.EnumSolidBodies(partdoc);
                IReadOnlyList<Body2> targetSolidBodies = multi_body_drawing_views.FilterBodies(
                    allSolidBodies,
                    bodyName,
                    bodyNames,
                    bodyKeyword);
                bool explicitBodyFilter = !string.IsNullOrWhiteSpace(bodyName)
                    || !string.IsNullOrWhiteSpace(bodyKeyword)
                    || (bodyNames != null && bodyNames.Count > 0);
                if (explicitBodyFilter && targetSolidBodies.Count == 0)
                {
                    string filterHint = !string.IsNullOrWhiteSpace(bodyName)
                        ? bodyName!.Trim()
                        : bodyKeyword?.Trim() ?? string.Join(",", bodyNames ?? Array.Empty<string>());
                    Console.WriteLine($"[newdrw] 未找到匹配实体「{filterHint}」，终止出图。");
                    BridgeAutomationContext.NotifyUser(swApp, $"未找到匹配实体「{filterHint}」，请检查实体名称。");
                    return;
                }

                IReadOnlyDictionary<string, string> bodyMaterialDisplays = allSolidBodies.Count > 1 || explicitBodyFilter
                    ? asm2bom.ResolvePerBodyMaterialDisplay(partdoc)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                phaseSw.Restart();
                EnsureSilentDrawingAutomation(swApp);
                bool bodyMaterialOrThicknessChanged = false;
                // 批量：板厚对不上不中止，继续出图，错误写入出图状态（蓝底）。
                // 单件：弹窗让用户选「改为不锈钢」或「改为最近铁现货板厚」，应用后继续出图。
                // 材料属性须在弹窗改板厚之后再写，否则右下角信息表会仍是旧的 SPPC 2。
                if (IsBatchNewDrw)
                {
                    IReadOnlyList<string> plateAlerts = checkk_factor.CollectNewDrwPlateThicknessAlerts(
                        partdoc,
                        bodyName,
                        bodyNames,
                        bodyKeyword,
                        bodyMaterialDisplays);
                    if (plateAlerts.Count > 0)
                    {
                        string alertText = string.Join("\n", plateAlerts);
                        AppendCheckErrorForStatus(PlateThicknessMismatchStatusPrefix + "\n" + alertText);
                        Console.WriteLine(
                            $"[newdrw] 批量：板厚对不上，继续出图并写入出图状态：{alertText}");
                        MarkProgress("PlateThicknessConfirm", phaseSw.ElapsedMilliseconds, "continue with status");
                    }
                    else
                    {
                        MarkProgress("PlateThicknessConfirm", phaseSw.ElapsedMilliseconds);
                    }
                }
                else if (!checkk_factor.ConfirmNonStainlessIntegerPlateThicknessForNewDrw(
                        swApp,
                        partdoc,
                        bodyName,
                        bodyNames,
                        bodyKeyword,
                        bodyMaterialDisplays,
                        out bodyMaterialOrThicknessChanged,
                        out string? plateThicknessBlockedReason))
                {
                    MarkProgress("PlateThicknessConfirm", phaseSw.ElapsedMilliseconds, "abort");
                    LastAbortReason = string.IsNullOrWhiteSpace(plateThicknessBlockedReason)
                        ? "板厚/材质检查未通过，已停止出图"
                        : plateThicknessBlockedReason;
                    return;
                }
                else
                {
                    MarkProgress("PlateThicknessConfirm", phaseSw.ElapsedMilliseconds);
                }

                if (bodyMaterialOrThicknessChanged)
                {
                    // ForceRebuild3 会让之前缓存的 Body2 RCW 失效；必须重新取 body，不能继续用改厚前的列表。
                    allSolidBodies = multi_body_drawing_views.EnumSolidBodies(partdoc);
                    targetSolidBodies = multi_body_drawing_views.FilterBodies(
                        allSolidBodies,
                        bodyName,
                        bodyNames,
                        bodyKeyword);
                    if (explicitBodyFilter && targetSolidBodies.Count == 0)
                    {
                        string filterHint = !string.IsNullOrWhiteSpace(bodyName)
                            ? bodyName!.Trim()
                            : bodyKeyword?.Trim() ?? string.Join(",", bodyNames ?? Array.Empty<string>());
                        LastAbortReason = $"板厚修改后未找到实体「{filterHint}」，已停止出图";
                        Console.WriteLine($"[newdrw] {LastAbortReason}");
                        BridgeAutomationContext.NotifyUser(swApp, LastAbortReason);
                        return;
                    }

                    if (allSolidBodies.Count > 1 || explicitBodyFilter)
                    {
                        bodyMaterialDisplays = asm2bom.ResolvePerBodyMaterialDisplay(partdoc);
                    }
                }

                // 与 BOM 同口径识别钣金厚度/类别；allowMaterialPropertyWrite=false，不向零件写「材料」属性
                // （出图属性一律写工程图；明细由 ComputeBomStylePartCategory 写入宿主阶段，此处不再包一层以免双计）
                var bomCat = asm2bom.ComputeBomStylePartCategory(
                    partdoc,
                    null,
                    allowMaterialPropertyWrite: false,
                    partname,
                    allowTopologyVectorLookup: false,
                    preferredCategoryHint: categoryHint);

                EnsureSilentDrawingAutomation(swApp);

                // 检查展开尺寸是否超过对应板厚的现货板材规格
                phaseSw.Restart();
                string? plateSizeError = CheckSheetMetalPlateSize(partdoc);
                if (!string.IsNullOrWhiteSpace(plateSizeError))
                {
                    AppendCheckErrorForStatus(plateSizeError);
                    BridgeAutomationContext.NotifyUser(swApp, $"展开尺寸检查：{plateSizeError}");
                }

                MarkProgress("PlateSizeCheck", phaseSw.ElapsedMilliseconds, plateSizeError ?? "");
                EnsureSilentDrawingAutomation(swApp);

                string drwpath;
                try
                {
                    // 装配体上下文时，工程图生成在装配体文件夹
                    drwpath = PartDrawingDimensionRecorder.ResolveDrawingPathWithContext(fullpath, assemblyPath) 
                        ?? Path.ChangeExtension(fullpath, ".slddrw") ?? "";
                }
                catch (Exception pathEx)
                {
                    string invalidPathMsg = $"无法解析零件路径「{fullpath}」：{pathEx.Message}，请先保存零件后再创建工程图。";
                    Console.WriteLine($"错误：{invalidPathMsg}");
                    BridgeAutomationContext.NotifyUser(swApp, invalidPathMsg);
                    return;
                }

                if (string.IsNullOrWhiteSpace(drwpath))
                {
                    string invalidDrwMsg = $"无法确定工程图保存路径（零件：{partTitle}），请先保存零件后再创建工程图。";
                    Console.WriteLine($"错误：{invalidDrwMsg}");
                    BridgeAutomationContext.NotifyUser(swApp, invalidDrwMsg);
                    return;
                }
                 
                 // 检查工程图文件是否已存在
                 if (File.Exists(drwpath))
                 {
                     phaseSw.Restart();
                     Console.WriteLine($"工程图已存在，直接打开：{drwpath}");
                     swApp.OpenDoc(drwpath, (int)swDocumentTypes_e.swDocDRAWING);
                     var existingDrawing = (ModelDoc2)swApp.ActiveDoc;
                     FixPanelBendDimIfNeeded(swApp, existingDrawing);
                     // 已有工程图：不跑 1016/1040 等标注，仅做检查与记录
                     // 1060 折弯线端点检查：对已有工程图内全部平板型式视图各执行一次
                     if (existingDrawing != null)
                     {
                         selected_view_bend_line_endpoint_check.runForDrawingSheetMetalViews(
                             swApp, existingDrawing, appendAbortHint: false);
                         flat_pattern_bend_count_check.WarnIfDrawingFlatPatternBendAnnotationsShort(
                             swApp, partdoc, existingDrawing);
                     }

                     ReportPanelBendDimCheck(swApp, existingDrawing);
                     if (mayPullHole)
                     {
                         selected_view_arc_bend_clearance.InsertPullHoleDrawingNote(swApp, existingDrawing);
                     }
                     // 图纸右侧外「下料展开」视图：缺失时按各 sheet 平板型式补建（幂等）
                     AddMissingOutsideFlatViewsToExistingDrawing(swApp, existingDrawing, partdoc);
                     drawing_process_flow.ApplyToDrawing(swApp, partdoc, existingDrawing, assemblyPath, insertDrawingNotes: false);
                     IReadOnlyList<Body2> existingSheetMetalBodies = multi_body_drawing_views.FilterSheetMetalBodies(
                         targetSolidBodies);
                     if (allSolidBodies.Count > 1 || explicitBodyFilter)
                     {
                         multi_body_sheet_metal_state.ClearBodyFlatPatternCaches();
                     }

                     // 重跑已有工程图：板厚弹窗可能已改材质/厚度，重新解析最新材质，右下角信息表不能停留旧值。
                     // 出图属性一律写工程图文档，不再写零件。
                     string existingDrwMaterial = asm2bom.ResolveNewDrwMaterialDisplay(partdoc);
                     if (allSolidBodies.Count > 1 || explicitBodyFilter)
                     {
                         Dictionary<string, string> existingBodyThicknessProperties = RefreshPerBodyDrawingProperties(
                             existingDrawing, partdoc, existingSheetMetalBodies, bodyMaterialDisplays);
                         RefreshExistingDrawingInfoTables(
                             existingDrawing,
                             partdoc,
                             existingBodyThicknessProperties,
                             mirrorNote,
                             skipSheetsWithManagedTable: true);
                     }
                     else
                     {
                         // 单实体：材质经 SyncPartCustomPropertiesToDrawing 写入工程图「材料」，信息表「材质」列 $PRP 链接读取

                         // 重跑已有工程图：sheet 上已有受管信息表则跳过重建（避免重复插表），
                         // 各列都是 $PRP 链接，工程图属性刷新后自动更新；
                         // 仅表格被删或旧字面表（非受管）时才补建。
                         // 旧表「材质」列原为 $PRPSHEET（读零件），需就地改写为 $PRP，零件属性已不再刷新。
                         if (existingDrawing is DrawingDoc existingDrwDoc)
                         {
                             multi_body_drawing_views.ForEachDrawingSheet(existingDrwDoc, sheetName =>
                             {
                                 existingDrwDoc.ActivateSheet(sheetName);
                                 if (drawing_part_info_table.CurrentSheetHasManagedTable(existingDrawing))
                                 {
                                     int pruned = drawing_part_info_table.PruneDuplicateManagedTables(existingDrawing);
                                     if (pruned > 0)
                                     {
                                         Console.WriteLine($"newdrw 已有工程图：sheet「{sheetName}」清理重复信息表 {pruned} 张");
                                     }

                                     drawing_part_info_table.RewriteManagedTableMaterialLinkToDrawing(existingDrawing);
                                     return;
                                 }

                                 drawing_part_info_table.ApplyToDrawing(existingDrawing, mirrorNote: mirrorNote);
                             });
                         }
                     }

                     PartCustomProperties.SyncPartCustomPropertiesToDrawing(
                         partdoc,
                         existingDrawing,
                         assemblyPath,
                         existingDrwMaterial,
                         partQuantity);
                     // 已有工程图：同步实体属性并重建右下角信息表，不重建视图。
                     try { existingDrawing.EditRebuild3(); } catch { /* ignore */ }
                     PartCustomProperties.TrySavePartSilent(existingDrawing, out string? drwPropSaveWarn);
                     PartCustomProperties.TrySavePartSilent(partdoc, out string? partSaveWarn);
                     if (!string.IsNullOrWhiteSpace(partSaveWarn))
                     {
                         Console.WriteLine($"newdrw 零件修改已保存: {partSaveWarn}");
                     }
                     if (!string.IsNullOrWhiteSpace(drwPropSaveWarn))
                     {
                         Console.WriteLine($"工程图属性同步后保存: {drwPropSaveWarn}");
                     }
                     PartDrawingDimensionRecorder.Record(swApp, partdoc, bomCat, drwpath, "new_drw", assemblyPath);
                     // 出图后记录工程图尺寸公差（独立库 drawing_tolerances.db；失败不影响出图）
                     DrawingToleranceScanner.RecordDrawingTolerances(existingDrawing, assemblyPath, "new_drw");
                     MarkProgress("OpenExistingDrw", phaseSw.ElapsedMilliseconds);
                     return;
                 }
                 
                string? templatePath = asm2bom.ResolveDrawingTemplatePath(NewDrawingTemplateBaseName);
                if (string.IsNullOrWhiteSpace(templatePath))
                {
                    string templateMsg = $"找不到工程图模板 {NewDrawingTemplateBaseName}.DRWDOT（插件 core slot 目录不完整或未热重载成功），请重新执行 reload-sw-plugin。";
                    Console.WriteLine($"错误：{templateMsg}");
                    BridgeAutomationContext.NotifyUser(swApp, templateMsg);
                    return;
                }

                phaseSw.Restart();
                EnsureSilentDrawingAutomation(swApp);
                swApp.NewDocument(templatePath, 0, 0, 0);
               
               swModel = (ModelDoc2)swApp.ActiveDoc;
               swModel.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingLinearDimPrecision,
                   (int)swUserPreferenceOption_e.swDetailingDimension, 1);
                  if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    Console.WriteLine("错误：无法创建工程图");
                    MarkProgress("NewDocument", phaseSw.ElapsedMilliseconds, "fail");
                    return;
                }
                else
                {
                    ApplyDrawingDocumentFont(swModel, BendNoteFontName);
                    if (flat_pattern_export_sketch_filter.HasMarkingSketch(partdoc))
                    {
                        EnableDrawingDocumentShowSketches(swModel);
                    }
                    else
                    {
                        Console.WriteLine("零件无「打标」草图特征，跳过工程图显示草图设置");
                    }
         
                    
                        DrawingDoc drawingDoc = (DrawingDoc)swModel;
                      

                drawingDoc.GenerateViewPaletteViews(fullpath);
                MarkProgress("NewDocument", phaseSw.ElapsedMilliseconds);

               bool useMultiBodyLayout = false;
               int skippedNonSheetMetalBodyCount = 0;
               var multiBodySheetResults = new List<multi_body_drawing_views.MultiBodySheetResult>();

               if (explicitBodyFilter || allSolidBodies.Count > 1)
               {
                   // 多实体只出钣金实体；非钣金实体跳过，出图完成后提示数量
                   IReadOnlyList<Body2> sheetMetalBodies =
                       FilterNewDrwSheetMetalBodies(targetSolidBodies);
                   skippedNonSheetMetalBodyCount = targetSolidBodies.Count - sheetMetalBodies.Count;
                   if (skippedNonSheetMetalBodyCount > 0)
                   {
                       Console.WriteLine(
                           $"[newdrw] 跳过 {skippedNonSheetMetalBodyCount} 个不符合钣金出图条件的实体，仅对 {sheetMetalBodies.Count} 个实体出图。");
                   }

                   targetSolidBodies = sheetMetalBodies;
                   if (targetSolidBodies.Count == 0)
                   {
                       string noSmMsg = explicitBodyFilter
                           ? $"匹配实体均非钣金或板厚超过 {asm2bom.MachiningDefaultMinPlateThicknessMm:F1}mm，无法生成钣金工程图。"
                           : $"多实体零件中无符合钣金出图条件的实体（非钣金或板厚超过 {asm2bom.MachiningDefaultMinPlateThicknessMm:F1}mm）。";
                       Console.WriteLine($"[newdrw] {noSmMsg}");
                       BridgeAutomationContext.NotifyUser(swApp, noSmMsg);
                       return;
                   }

                   phaseSw.Restart();
                   EnsureSilentDrawingAutomation(swApp);
                   if (multi_body_drawing_views.TryCreateFullViewsPerSheet(
                           swApp,
                           swModel,
                           drawingDoc,
                           fullpath,
                           partdoc,
                           targetSolidBodies,
                           out multiBodySheetResults,
                           out string? multiBodyReason))
                   {
                       useMultiBodyLayout = true;
                       Console.WriteLine(
                           $"[newdrw] 多实体模式：{targetSolidBodies.Count} 个钣金实体各 1 张图纸（三视图+展开+平板）。");
                       MarkProgress("CreateMultiBodyViews", phaseSw.ElapsedMilliseconds, $"{targetSolidBodies.Count} sheet-metal bodies");
                   }
                   else
                   {
                       MarkProgress("CreateMultiBodyViews", phaseSw.ElapsedMilliseconds, multiBodyReason ?? "fail");
                       Console.WriteLine(
                           $"[newdrw] 多实体出图失败：{multiBodyReason}，终止出图（不回退单实体，避免污染工程图）。");
                       BridgeAutomationContext.NotifyUser(
                           swApp,
                           $"多实体出图失败：{multiBodyReason}\n请检查各实体 FlatPattern 与零件保存状态后重试。");

                       return;
                   }
               }

               View? view1 = null;
               View? view2 = null;
               View? view3 = null;
               View? view4 = null;

               if (!useMultiBodyLayout)
               {
               const double probeX = 0.02;
               const double probeY = 0.02;
               const double probeStep = 0.03;

               phaseSw.Restart();
               EnsureSilentDrawingAutomation(swApp);
               view1 = CreateLargestAreaModelView(swModel, drawingDoc, fullpath, probeX, probeY);
                if (view1 == null)
                {
                    Console.WriteLine("自动选主视图失败，回退到 *上视/*Top");
                    view1 = drawingDoc.CreateDrawViewFromModelView3(fullpath, "*上视", probeX, probeY, 0);
                    if (view1 == null) view1 = drawingDoc.CreateDrawViewFromModelView3(fullpath, "*Top", probeX, probeY, 0);
                }
                if (view1 == null)
                {
                    Console.WriteLine("主视图创建失败，终止当前工程图流程");
                    MarkProgress("CreateProbeViews", phaseSw.ElapsedMilliseconds, "main view fail");
                    return;
                }

                view2 = CreateUnfoldedViewSilent(
                    swApp, swModel, drawingDoc, view1, probeX + probeStep, probeY, "探测展开1");
                view3 = CreateUnfoldedViewSilent(
                    swApp, swModel, drawingDoc, view1, probeX, probeY + probeStep, "探测展开2");

               ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view1, "主视图");
               ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view2, "展开视图1");
               ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view3, "展开视图2");

               EnsureSilentDrawingAutomation(swApp);
               SelectParentDrawingView(swModel, view1);
              view4 = drawingDoc.CreateFlatPatternViewFromModelView3(
                  partdoc.GetPathName(), "", probeX + probeStep, probeY + probeStep, 0, false, false);
              Console.WriteLine(view4 == null ? "view4 创建失败" : $"view4 创建成功，名称：{view4.Name}");

              if (view4 != null)
              {
                  ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view4, "平板型式");
                  drawingDoc.ActivateView(view4.Name);
                  swModel.ClearSelection2(true);
                  FixFlatPatternViewOrientationIfNeeded(swApp, swModel, partdoc);
              }

              MarkProgress("CreateProbeViews", phaseSw.ElapsedMilliseconds);

              phaseSw.Restart();
              EnsureSilentDrawingAutomation(swApp);
              if (!TryRecreateSheetMetalViewsAtPlannedLayout(
                      swApp,
                      swModel,
                      drawingDoc,
                      partdoc,
                      fullpath,
                      ref view1,
                      ref view2,
                      ref view3,
                      ref view4))
              {
                  Console.WriteLine("[newdrw] 创建计划失败，回退到创建后移动布局。");
                  var failedEntries = new (View?, drw_view_layout.ViewLayoutSlot)[]
                  {
                      (view1, drw_view_layout.ViewLayoutSlot.BottomLeft),
                      (view2, drw_view_layout.ViewLayoutSlot.BottomRight),
                      (view3, drw_view_layout.ViewLayoutSlot.TopLeft),
                      (view4, drw_view_layout.ViewLayoutSlot.TopRight),
                  };
                  drw_view_layout.LogDrawingViewPositions(drawingDoc, failedEntries, "创建计划失败（当前）");
                  drw_view_layout.TryArrangeGridViews(
                      swModel,
                      drawingDoc,
                      failedEntries);
                  drw_view_layout.LogDrawingViewPositions(drawingDoc, failedEntries, "回退布局后");
                  MarkProgress("LayoutViews", phaseSw.ElapsedMilliseconds, "fallback arrange");
              }
              else
              {
                  MarkProgress("LayoutViews", phaseSw.ElapsedMilliseconds, "planned");
              }
              }

              if (!useMultiBodyLayout && view4 != null)
              {
                  phaseSw.Restart();
                  EnsureSilentDrawingAutomation(swApp);
                  CreateCleanFlatPatternOutsideSheet(
                      swApp,
                      swModel,
                      drawingDoc,
                      partdoc,
                      fullpath,
                      view4,
                      scopeBodyName: null);
                  MarkProgress("OutsideFlatView", phaseSw.ElapsedMilliseconds);
              }

              if (!useMultiBodyLayout)
              {
              phaseSw.Restart();
              FixPanelBendDimIfNeeded(swApp, swModel);

              if (view4 != null)
              {
                  drawingDoc.ActivateView(view4.Name);
                  swModel.ClearSelection2(true);
                  threadhol_dim.OnlyPrintFeatureTypeNames = false;
                  // 1031 内含攻牙时先跑 1070（规格圆弧）再标注孔直径
                  threadhol_dim.DimensionThreadHolesForDrawingView(swApp, view4);
                  selected_view_note_text_size.runForView(swApp, swModel, view4);
                  flat_pattern_bend_count_check.WarnIfFlatPatternViewBendAnnotationsShort(
                      swApp, partdoc, view4);
              }

              MarkProgress("ThreadHoleDim", phaseSw.ElapsedMilliseconds);

              // 1016 折弯尺寸：主视图 + 两个展开视图（中断时跳过剩余折弯标注，继续总长宽/保存）
              phaseSw.Restart();
              bool skipRemainingBendDim = false;
              RunUnfoldViewBendDimOrOverallSize(swApp, swModel, view1, "主视图", ref skipRemainingBendDim);
              RunUnfoldViewBendDimOrOverallSize(swApp, swModel, view2, "展开视图1", ref skipRemainingBendDim);
              RunUnfoldViewBendDimOrOverallSize(swApp, swModel, view3, "展开视图2", ref skipRemainingBendDim);

              if (skipRemainingBendDim)
              {
                  CommandCancelProbe.ConsumeSoftSkip("newdrw 折弯尺寸");
              }

              MarkProgress("BendDim", phaseSw.ElapsedMilliseconds, skipRemainingBendDim ? "partial skip" : "");
              }

              if (!useMultiBodyLayout)
              {
              phaseSw.Restart();
              // 1040 总长宽：平板型式
              if (view4 != null)
                  AddSizeDimensionForDrawing.runForView(swApp, swModel, view4);

              MarkProgress("OverallSize", phaseSw.ElapsedMilliseconds);

              // 1060 折弯线端点检查：未通过仍继续保存，并在出图状态页标红
              phaseSw.Restart();
              if (!selected_view_bend_line_endpoint_check.runForDrawingSheetMetalViews(
                      swApp, swModel, appendAbortHint: false))
              {
                  string bendLineErr = selected_view_bend_line_endpoint_check.LastFailureSummary
                      ?? "折弯线端点检查未通过";
                  AppendCheckErrorForStatus(bendLineErr);
                  Console.WriteLine(
                      $"[newdrw] {bendLineErr}；继续写入工艺流程/信息栏并保存。");
              }

              MarkProgress("BendLineCheck", phaseSw.ElapsedMilliseconds, LastCheckErrorForStatus ?? "");
              }
              else
              {
                  phaseSw.Restart();
                  FixPanelBendDimIfNeeded(swApp, swModel);
                  bool skipRemainingBendDim = false;
                  foreach (var sheetResult in multiBodySheetResults)
                  {
                      drawingDoc.ActivateSheet(sheetResult.SheetName);
                      multi_body_sheet_metal_state.TryActivateBodyFlatPatternConfiguration(
                          swApp, partdoc, sheetResult.BodyLabel, out _, swModel);

                      if (sheetResult.FlatPattern != null)
                      {
                          drawingDoc.ActivateView(sheetResult.FlatPattern.Name);
                          swModel.ClearSelection2(true);
                          threadhol_dim.OnlyPrintFeatureTypeNames = false;
                          threadhol_dim.DimensionThreadHolesForDrawingView(
                              swApp, sheetResult.FlatPattern, scopeBodyName: sheetResult.BodyLabel);
                          selected_view_note_text_size.runForView(swApp, swModel, sheetResult.FlatPattern);
                          flat_pattern_bend_count_check.WarnIfFlatPatternViewBendAnnotationsShort(
                              swApp, partdoc, sheetResult.FlatPattern, scopeBodyName: sheetResult.BodyLabel);
                      }

                      RunUnfoldViewBendDimOrOverallSize(
                          swApp, swModel, sheetResult.Unfold1, $"多实体「{sheetResult.BodyLabel}」展开1", ref skipRemainingBendDim);
                      RunUnfoldViewBendDimOrOverallSize(
                          swApp, swModel, sheetResult.Unfold2, $"多实体「{sheetResult.BodyLabel}」展开2", ref skipRemainingBendDim);

                      if (sheetResult.FlatPattern != null)
                      {
                          AddSizeDimensionForDrawing.runForView(swApp, swModel, sheetResult.FlatPattern);
                          multi_body_sheet_metal_state.PreparePartForBodyDrawing(partModel: partdoc, sheetResult.BodyLabel);
                          swModel.EditRebuild3();
                      }

                      if (sheetResult.FlatPattern != null)
                      {
                          // 多实体：每张图纸也在右侧外补一个无标注的下料展开视图
                          CreateCleanFlatPatternOutsideSheet(
                              swApp,
                              swModel,
                              drawingDoc,
                              partdoc,
                              fullpath,
                              sheetResult.FlatPattern,
                              scopeBodyName: sheetResult.BodyLabel);
                      }
                  }

                  if (skipRemainingBendDim)
                  {
                      CommandCancelProbe.ConsumeSoftSkip("newdrw 折弯尺寸");
                  }

                  if (!selected_view_bend_line_endpoint_check.runForDrawingSheetMetalViews(
                          swApp, swModel, appendAbortHint: false))
                  {
                      string bendLineErr = selected_view_bend_line_endpoint_check.LastFailureSummary
                          ?? "折弯线端点检查未通过";
                      AppendCheckErrorForStatus(bendLineErr);
                      Console.WriteLine(
                          $"[newdrw] {bendLineErr}；继续写入工艺流程/信息栏并保存。");
                  }

                  MarkProgress("AnnotateMultiBody", phaseSw.ElapsedMilliseconds);
              }

              phaseSw.Restart();
              var boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowWidth, 0,
                    0.002);
            boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowHeight,
                    0, 0.0005);
            boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowLength,
                    0, 0.0031);
            boolstatus =
                swModel.Extension.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDetailingAutoInsertCenterMarksForHoles,
                    0, false);
            boolstatus =
                swModel.Extension.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDetailingAutoInsertDowelSymbols,
                    0, false);
           swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swDxfVersion, (int)swDxfFormat_e.swDxfFormat_R2000);
              Console.WriteLine("swDxfVersion:R2000");
               swModel.EditRebuild3();
              // 材质：解析后经 SyncPartCustomPropertiesToDrawing 写入工程图「材料」等属性，
              // 信息表各列 $PRP 链接读取；零件文档不写出图属性
              string newDrwMaterial = asm2bom.ResolveNewDrwMaterialDisplay(partdoc);
              PartCustomProperties.SyncPartCustomPropertiesToDrawing(
                  partdoc,
                  swModel,
                  assemblyPath,
                  newDrwMaterial,
                  partQuantity);

              if (useMultiBodyLayout)
              {
                  string partBaseName = PartCustomProperties.ReadPartNameCustomProperty(partdoc);
                  if (string.IsNullOrWhiteSpace(partBaseName))
                  {
                      partBaseName = partname;
                  }

                  // 多实体：每个实体都刷新一次独立的材料/板厚属性（写工程图文档）；信息表按实体属性名链接。
                  Dictionary<string, string> perBodyThicknessProperties =
                      RefreshPerBodyDrawingProperties(swModel, partdoc, targetSolidBodies, bodyMaterialDisplays);

                  foreach (var sheetResult in multiBodySheetResults)
                  {
                      drawingDoc.ActivateSheet(sheetResult.SheetName);
                      drawing_process_flow.ApplyToDrawing(swApp, partdoc, swModel, assemblyPath, insertDrawingNotes: true);
                      string sheetPartName = $"{partBaseName}-{sheetResult.BodyLabel}";
                      perBodyThicknessProperties.TryGetValue(
                          sheetResult.BodyLabel ?? string.Empty,
                          out string? sheetThicknessProperty);
                      drawing_part_info_table.ApplyToDrawing(
                          swModel,
                          sheetPartName,
                          materialPropertyNameOverride: sheetThicknessProperty,
                          mirrorNote: mirrorNote);
                      if (sheetResult.FlatPattern != null)
                      {
                          selected_view_note_text_size.runForView(swApp, swModel, sheetResult.FlatPattern);
                      }
                  }
              }
              else
              {
                  // 单实体：材质已由 SyncPartCustomPropertiesToDrawing 写入工程图「材料」，信息表 $PRP 链接读取
                  drawing_process_flow.ApplyToDrawing(swApp, partdoc, swModel, assemblyPath, insertDrawingNotes: true);
                  drawing_part_info_table.ApplyToDrawing(swModel, mirrorNote: mirrorNote);
                  if (view4 != null)
                  {
                      selected_view_note_text_size.runForView(swApp, swModel, view4);
                  }
              }

              if (mayPullHole)
              {
                  selected_view_arc_bend_clearance.InsertPullHoleDrawingNote(swApp, swModel);
              }

              MarkProgress("ProcessFlowInfo", phaseSw.ElapsedMilliseconds);

              phaseSw.Restart();
              swModel.SaveAs3(drwpath, 0, 0);
              PartCustomProperties.TrySavePartSilent(partdoc, out string? partSaveWarn);
              if (!string.IsNullOrWhiteSpace(partSaveWarn))
              {
                  Console.WriteLine($"newdrw 零件修改已保存: {partSaveWarn}");
              }
  Console.WriteLine($"成功，已创建工程图{drwpath}");
              PartDrawingDimensionRecorder.Record(swApp, partdoc, bomCat, drwpath, "new_drw", assemblyPath);
              // 出图后记录工程图尺寸公差（独立库 drawing_tolerances.db；失败不影响出图）
              DrawingToleranceScanner.RecordDrawingTolerances(swModel, assemblyPath, "new_drw");
              ReportPanelBendDimCheck(swApp, swModel);
              MarkProgress("SaveAs", phaseSw.ElapsedMilliseconds);

              if (skippedNonSheetMetalBodyCount > 0)
              {
                  string skipMsg =
                      $"出图完成：有 {skippedNonSheetMetalBodyCount} 个非钣金实体未出图。";
                  Console.WriteLine($"[newdrw] {skipMsg}");
                  BridgeAutomationContext.NotifyUser(swApp, skipMsg);
              }

                }
            
            
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine(ex.StackTrace);
                string hint = ex.Message.IndexOf("路径", StringComparison.Ordinal) >= 0
                    ? $"请检查零件是否已保存、工程图模板 {NewDrawingTemplateBaseName}.DRWDOT 是否在插件 core slot 目录中。"
                    : "请确保 SolidWorks 正在运行。";
                Console.WriteLine($"提示：{hint}");
                BridgeAutomationContext.NotifyUser(swApp, $"创建工程图失败：{ex.Message}\n{hint}");
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(originalConfigurationName) && partdoc != null)
                {
                    try
                    {
                        partdoc.ShowConfiguration2(originalConfigurationName);
                        partdoc.EditRebuild3();
                        Console.WriteLine($"[newdrw] 已恢复零件配置「{originalConfigurationName}」");
                    }
                    catch
                    {
                        // ignored
                    }
                }

                if (swApp != null)
                {
                    swApp.CommandInProgress = prevCommandInProgress;
                    swApp.UserControl = prevUserControl;
                }
            }
        }

        /// <summary>
        /// 刷新多实体出图使用的实体专属属性。属性写在工程图文档级，名称按实体区分，
        /// 这样已有/新建工程图的每个 sheet 都能通过明确的 $PRP 属性读取自己的板厚。
        /// 零件文档（partdoc）只读：解析各实体材质与实时板厚，不向零件写任何属性。
        /// </summary>
        static Dictionary<string, string> RefreshPerBodyDrawingProperties(
            ModelDoc2? drawingDoc,
            ModelDoc2 partdoc,
            IReadOnlyList<Body2> bodies,
            IReadOnlyDictionary<string, string>? materialByBody = null)
        {
            var propertyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (drawingDoc == null || partdoc == null || bodies == null || bodies.Count == 0)
            {
                return propertyNames;
            }

            IReadOnlyDictionary<string, string> resolvedMaterialByBody = materialByBody
                ?? asm2bom.ResolvePerBodyMaterialDisplay(partdoc);
            string fallbackMaterial = string.Empty;
            for (int bodyIndex = 0; bodyIndex < bodies.Count; bodyIndex++)
            {
                Body2 body = bodies[bodyIndex];
                string bodyLabel = multi_body_drawing_views.GetBodyLabel(body, bodyIndex);

                string material = resolvedMaterialByBody.TryGetValue(bodyLabel, out string? resolved)
                    ? resolved?.Trim() ?? string.Empty
                    : string.Empty;
                double thicknessMm = multi_body_drawing_views.TryGetSheetMetalThicknessMm(
                    body,
                    out double liveThickness)
                    ? liveThickness
                    : 0;
                if (material.Length == 0 && fallbackMaterial.Length == 0)
                {
                    fallbackMaterial = asm2bom.ResolveNewDrwMaterialDisplay(partdoc);
                    material = fallbackMaterial;
                }
                else if (material.Length == 0)
                {
                    material = fallbackMaterial;
                }

                if (material.Length == 0 && thicknessMm > 0.1)
                {
                    material = $"铁 {thicknessMm.ToString("F2", CultureInfo.InvariantCulture)}";
                }
                else if (material.Length > 0 && thicknessMm > 0.1)
                {
                    // ResolvePerBodyMaterialDisplay 可能在弹窗改厚前生成；这里以当前实体特征厚度覆盖旧数字。
                    string kind = asm2bom.IsStainlessMaterial(material) ? "不锈钢" : "铁";
                    material = $"{kind} {thicknessMm.ToString("F2", CultureInfo.InvariantCulture)}";
                }

                string materialPropertyName = PartCustomProperties.GetBodyMaterialPropertyName(bodyLabel);
                string thicknessPropertyName = PartCustomProperties.GetBodyThicknessPropertyName(bodyLabel);
                if (material.Length > 0)
                {
                    PartCustomProperties.TryWriteCustomInfoText(
                        drawingDoc,
                        materialPropertyName,
                        material,
                        out string? materialError);
                    if (!string.IsNullOrWhiteSpace(materialError))
                    {
                        Console.WriteLine($"[newdrw] 实体「{bodyLabel}」材质属性写入工程图失败：{materialError}");
                    }
                }

                // 右下角「材质」行直接链接实体专属板厚属性；值保留材质前缀+实时板厚，便于人工查看。
                string thicknessValue = material.Length > 0
                    ? material
                    : thicknessMm.ToString("F2", CultureInfo.InvariantCulture);
                PartCustomProperties.TryWriteCustomInfoText(
                    drawingDoc,
                    thicknessPropertyName,
                    thicknessValue,
                    out string? thicknessError);
                if (!string.IsNullOrWhiteSpace(thicknessError))
                {
                    Console.WriteLine($"[newdrw] 实体「{bodyLabel}」板厚属性写入工程图失败：{thicknessError}");
                }

                propertyNames[bodyLabel] = thicknessPropertyName;
            }

            return propertyNames;
        }

        static void RefreshExistingDrawingInfoTables(
            ModelDoc2 drawingDoc,
            ModelDoc2 partdoc,
            IReadOnlyDictionary<string, string> bodyThicknessProperties,
            string? mirrorNote,
            bool skipSheetsWithManagedTable = false)
        {
            if (drawingDoc is not DrawingDoc drawing
                || bodyThicknessProperties == null
                || bodyThicknessProperties.Count == 0)
            {
                return;
            }

            multi_body_drawing_views.ForEachDrawingSheet(drawing, sheetName =>
            {
                string? bodyName = multi_body_drawing_views.TryGetBodyNameForSheet(
                    drawing,
                    sheetName,
                    partdoc);
                if (string.IsNullOrWhiteSpace(bodyName)
                    || !bodyThicknessProperties.TryGetValue(bodyName, out string? propertyName))
                {
                    return;
                }

                drawing.ActivateSheet(sheetName);
                if (skipSheetsWithManagedTable
                    && drawing_part_info_table.CurrentSheetHasManagedTable(drawingDoc))
                {
                    int pruned = drawing_part_info_table.PruneDuplicateManagedTables(drawingDoc);
                    if (pruned > 0)
                    {
                        Console.WriteLine($"newdrw 已有工程图：sheet「{sheetName}」清理重复信息表 {pruned} 张");
                    }

                    // 旧表「材质」列原为 $PRPSHEET（读零件），就地改写为 $PRP（读工程图属性）
                    drawing_part_info_table.RewriteManagedTableMaterialLinkToDrawing(drawingDoc, propertyName);
                    return;
                }

                string basePartName = PartCustomProperties.ReadPartNameCustomProperty(partdoc);
                if (basePartName.Length == 0)
                {
                    basePartName = partdoc.GetTitle()?.Trim() ?? "零件";
                }

                string partName = $"{basePartName}-{bodyName}";
                drawing_part_info_table.ApplyToDrawing(
                    drawingDoc,
                    partName,
                    materialPropertyNameOverride: propertyName,
                    mirrorNote: mirrorNote);
            });
        }

        /// <summary>
        /// 独立方法：为零件工程图添加/重建右下角零件信息表（newdrw「添加表格」步骤同口径，可脱离 newdrw 单独调用；
        /// 供桥接 add_part_drawing_info_table 使用）。不重建视图、不重跑标注。
        /// 多实体：刷新实体专属材质/板厚属性后按 sheet↔实体匹配，用「零件名-实体名」+ 实体专属板厚属性生成；
        /// 单实体：材质等出图属性同步到工程图文档后逐 sheet 按默认 $PRP 链接生成；
        /// 镜像零件在表上方插独立大字注释。完成后静默保存零件与工程图。
        /// </summary>
        /// <returns>null=成功；否则为失败原因文本。</returns>
        public static string? AddDrawingInfoTables(
            SldWorks swApp,
            ModelDoc2 partdoc,
            ModelDoc2 drawingModel,
            string? assemblyPath = null)
        {
            if (swApp == null || partdoc == null || drawingModel == null
                || partdoc.GetType() != (int)swDocumentTypes_e.swDocPART
                || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return "需要零件与工程图文档（partdoc/drawingModel）";
            }

            string fullpath = partdoc.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(fullpath))
            {
                return "零件尚未保存，请先保存零件后再添加信息表。";
            }

            bool prevCommandInProgress = swApp.CommandInProgress;
            bool prevUserControl = swApp.UserControl;
            try
            {
                EnsureSilentDrawingAutomation(swApp);

                string partname = Path.GetFileNameWithoutExtension(fullpath);
                if (string.IsNullOrWhiteSpace(partname))
                {
                    partname = partdoc.GetTitle()?.Trim() ?? "零件";
                }

                // 数量/镜像备注与 newdrw 同源：刷新模型出图状态 → 最近 BOM 缓存 → 零件自定义属性
                int partQuantity = ResolvePartQuantityForDrawing(partdoc, partname, fullpath, out string qtySource);
                string? mirrorNote = DetectMirrorPartNote(partname, fullpath, partQuantity);
                Console.WriteLine(
                    $"[newdrw-add-table] 数量={partQuantity}（{qtySource}），镜像备注={(string.IsNullOrWhiteSpace(mirrorNote) ? "无" : mirrorNote)}");

                IReadOnlyList<Body2> allSolidBodies = multi_body_drawing_views.EnumSolidBodies(partdoc);
                if (allSolidBodies.Count > 1)
                {
                    // 多实体：每个实体刷新一次独立的材料/板厚属性（写工程图文档）；信息表按 sheet↔实体匹配链接
                    IReadOnlyList<Body2> sheetMetalBodies =
                        multi_body_drawing_views.FilterSheetMetalBodies(allSolidBodies);
                    if (sheetMetalBodies.Count == 0)
                    {
                        return "多实体零件中未找到钣金实体，无法生成钣金信息表。";
                    }

                    multi_body_sheet_metal_state.ClearBodyFlatPatternCaches();
                    Dictionary<string, string> perBodyThicknessProperties = RefreshPerBodyDrawingProperties(
                        drawingModel,
                        partdoc,
                        sheetMetalBodies,
                        asm2bom.ResolvePerBodyMaterialDisplay(partdoc));
                    RefreshExistingDrawingInfoTables(drawingModel, partdoc, perBodyThicknessProperties, mirrorNote);
                }
                else
                {
                    // 单实体：材质等出图属性写入工程图文档（不写零件），信息表各列 $PRP 链接读取
                    string material = asm2bom.ResolveNewDrwMaterialDisplay(partdoc);
                    PartCustomProperties.SyncPartCustomPropertiesToDrawing(
                        partdoc,
                        drawingModel,
                        assemblyPath,
                        string.IsNullOrWhiteSpace(material) ? null : material,
                        partQuantity);

                    var drawingDoc = (DrawingDoc)drawingModel;
                    multi_body_drawing_views.ForEachDrawingSheet(drawingDoc, sheetName =>
                    {
                        drawingDoc.ActivateSheet(sheetName);
                        drawing_part_info_table.ApplyToDrawing(drawingModel, mirrorNote: mirrorNote);
                    });
                }

                try { drawingModel.EditRebuild3(); } catch { /* ignore */ }
                PartCustomProperties.TrySavePartSilent(partdoc, out string? partSaveWarn);
                PartCustomProperties.TrySavePartSilent(drawingModel, out string? drwSaveWarn);
                if (!string.IsNullOrWhiteSpace(partSaveWarn))
                {
                    Console.WriteLine($"[newdrw-add-table] 零件保存提示：{partSaveWarn}");
                }
                if (!string.IsNullOrWhiteSpace(drwSaveWarn))
                {
                    Console.WriteLine($"[newdrw-add-table] 工程图保存提示：{drwSaveWarn}");
                }

                Console.WriteLine(
                    $"[newdrw-add-table] 信息表已生成：{Path.GetFileName(drawingModel.GetPathName()?.Trim() ?? string.Empty)}");
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw-add-table] 添加信息表失败：{ex.Message}");
                return ex.Message;
            }
            finally
            {
                swApp.CommandInProgress = prevCommandInProgress;
                swApp.UserControl = prevUserControl;
            }
        }

        static IReadOnlyList<Body2> FilterNewDrwSheetMetalBodies(IReadOnlyList<Body2> bodies)
        {
            if (bodies == null || bodies.Count == 0)
            {
                return Array.Empty<Body2>();
            }

            var result = new List<Body2>();
            for (int i = 0; i < bodies.Count; i++)
            {
                Body2 body = bodies[i];
                if (!multi_body_drawing_views.IsSheetMetalBody(body))
                {
                    continue;
                }

                if (multi_body_drawing_views.TryGetSheetMetalThicknessMm(body, out double thicknessMm)
                    && asm2bom.IsMachiningByDefaultPlateThickness(thicknessMm))
                {
                    Console.WriteLine(
                        $"[newdrw] 跳过实体「{multi_body_drawing_views.GetBodyLabel(body, i)}」：实时板厚 {thicknessMm:F2}mm > {asm2bom.MachiningDefaultMinPlateThicknessMm:F1}mm，按机加件处理，不生成钣金展开图。");
                    continue;
                }

                result.Add(body);
            }

            return result;
        }

        /// <summary>仅新建工程图流程：打标基准面与 FixedFace2 不一致时 FlipView 平板型式视图。</summary>
        static void FixFlatPatternViewOrientationIfNeeded(
            SldWorks swApp,
            ModelDoc2? drawingModel,
            ModelDoc2 partModel)
        {
            if (drawingModel == null)
            {
                return;
            }

            int flipped = flat_pattern_marking_view_flip.TryFixFlatPatternViewsForMarkingSketch(
                swApp, drawingModel, partModel);
            if (flipped > 0)
            {
                Console.WriteLine(
                    $"打标草图基准面与固定面不一致：已自动 FlipView 翻转 {flipped} 个平板型式视图");
            }
        }

        /// <summary>图纸外「下料展开」视图与图纸右边界的间距（米）。</summary>
        internal const double OutsideFlatViewRightGapM = 0.02;

        /// <summary>
        /// 在图纸右侧外创建一个干净的钣金展开视图（下料用）：
        /// 不标任何尺寸（总长宽/折弯/螺纹都不标）、创建时隐藏折弯线、尽力隐藏装饰螺纹线，
        /// 方向与图内平板型式保持一致。只加一个图外视图，不影响图内制造视图与零件。
        /// </summary>
        static View? CreateCleanFlatPatternOutsideSheet(
            SldWorks swApp,
            ModelDoc2 swModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partdoc,
            string partPath,
            View parentFlatView,
            string? scopeBodyName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(partPath) || parentFlatView == null)
                {
                    return null;
                }

                ActivateSheetOfView(drawingDoc, parentFlatView);
                if (!TryGetSheetSizeM(drawingDoc, out double sheetW, out double sheetH))
                {
                    // 读取失败按 A4 横向兜底
                    sheetW = 0.297;
                    sheetH = 0.210;
                }

                double x = sheetW + OutsideFlatViewRightGapM;
                double y = sheetH * 0.5;

                EnsureSilentDrawingAutomation(swApp);
                if (!string.IsNullOrWhiteSpace(scopeBodyName))
                {
                    multi_body_drawing_views.PrepareParentViewForFlatPattern(
                        swApp, swModel, drawingDoc, partdoc, parentFlatView, scopeBodyName);
                    EnsureSilentDrawingAutomation(swApp);
                }
                else
                {
                    SelectParentDrawingView(swModel, parentFlatView);
                }

                // NotAligned=true 按坐标落位（图纸外无需对齐）；HideBendLines=true 隐藏折弯线
                View? view = drawingDoc.CreateFlatPatternViewFromModelView3(
                    partPath, "", x, y, 0, true, true);
                swModel.ClearSelection2(true);
                if (view == null)
                {
                    Console.WriteLine("[newdrw] 图纸外下料展开视图创建失败（CreateFlatPatternViewFromModelView3 返回 null）");
                    return null;
                }

                if (!string.IsNullOrWhiteSpace(scopeBodyName))
                {
                    multi_body_drawing_views.TryScopeViewToBody(swModel, drawingDoc, view, scopeBodyName);
                    string? flatCfg = multi_body_sheet_metal_state.GetFlatPatternConfigurationForBody(scopeBodyName);
                    multi_body_drawing_views.TrySetViewFlatPatternConfiguration(view, flatCfg, scopeBodyName);
                }

                swModel.EditRebuild3();
                TryCopyFlipView(parentFlatView, view);
                try { view.UseSheetScale = 1; } catch { /* ignore */ }
                ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view, "图纸外下料展开");
                TryPlaceViewOutsideSheetRight(swModel, view, sheetW, sheetH, OutsideFlatViewRightGapM);

                // 螺纹线尽力隐藏（仅该视图显示，HideCosmeticThread；失败不影响出图）
                try
                {
                    threadhol_dim.HideCosmeticThreadsInDrawingView(
                        swModel, drawingDoc, view, (PartDoc)partdoc, restrictComp: null);
                }
                catch (Exception threadEx)
                {
                    Console.WriteLine($"[newdrw] 图纸外展开视图隐藏螺纹线失败：{threadEx.Message}");
                }

                swModel.EditRebuild3();
                Console.WriteLine(
                    $"[newdrw] 已在图纸右侧外创建下料展开视图「{view.Name}」（不标尺寸/隐藏折弯线与螺纹线）");
                return view;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 图纸外下料展开视图创建失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 已有工程图重跑：各 sheet 若缺图纸外「下料展开」视图则按该 sheet 的平板型式补建（幂等，已有则跳过）。
        /// 非钣金工程图无平板型式视图，天然跳过。
        /// </summary>
        static void AddMissingOutsideFlatViewsToExistingDrawing(
            SldWorks swApp,
            ModelDoc2? drawingModel,
            ModelDoc2 partdoc)
        {
            if (drawingModel == null || partdoc == null
                || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            string partPath = partdoc.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return;
            }

            var drawingDoc = (DrawingDoc)drawingModel;
            try
            {
                if (drawingDoc.GetSheetNames() is not object[] sheetNames)
                {
                    return;
                }

                foreach (object sheetNameObj in sheetNames)
                {
                    string sheetName = sheetNameObj?.ToString()?.Trim() ?? string.Empty;
                    if (sheetName.Length == 0)
                    {
                        continue;
                    }

                    drawingDoc.ActivateSheet(sheetName);
                    if (drawingDoc.GetCurrentSheet() is not Sheet sheet
                        || sheet.GetViews() is not object[] sheetViews)
                    {
                        continue;
                    }

                    View? inSheetFlat = null;
                    bool hasOutsideFlat = false;
                    for (int viewIndex = 1; viewIndex < sheetViews.Length; viewIndex++)
                    {
                        if (sheetViews[viewIndex] is not View view)
                        {
                            continue;
                        }

                        bool isFlat = TryIsFlatPatternDrawingView(view);
                        if (drw_view_layout.IsViewOutsideSheetRight(view))
                        {
                            hasOutsideFlat |= isFlat;
                        }
                        else if (isFlat && inSheetFlat == null)
                        {
                            inSheetFlat = view;
                        }
                    }

                    if (inSheetFlat == null || hasOutsideFlat)
                    {
                        continue;
                    }

                    Console.WriteLine($"[newdrw] 已有工程图 sheet「{sheetName}」缺图纸外下料展开视图，补建");
                    EnsureSilentDrawingAutomation(swApp);
                    string? scopeBodyName = multi_body_drawing_views.TryGetBodyNameForSheet(
                        drawingDoc, sheetName, partdoc);
                    CreateCleanFlatPatternOutsideSheet(
                        swApp, drawingModel, drawingDoc, partdoc, partPath, inSheetFlat, scopeBodyName);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 补建图纸外下料展开视图失败：{ex.Message}");
            }
        }

        static bool TryIsFlatPatternDrawingView(View view)
        {
            try
            {
                return view.IsFlatPatternView();
            }
            catch
            {
                // 旧版 Interop 无 IsFlatPatternView 时回退方向名
            }

            string orientation = view.GetOrientationName()?.Trim() ?? string.Empty;
            return orientation.Equals("平板型式", StringComparison.Ordinal)
                   || orientation.Equals("Flat pattern", StringComparison.OrdinalIgnoreCase);
        }

        static void ActivateSheetOfView(DrawingDoc drawingDoc, View view)
        {
            try
            {
                if (view.Sheet is Sheet sheet)
                {
                    string sheetName = sheet.GetName();
                    if (!string.IsNullOrWhiteSpace(sheetName))
                    {
                        drawingDoc.ActivateSheet(sheetName);
                    }
                }
            }
            catch
            {
                // ignored
            }
        }

        static bool TryGetSheetSizeM(DrawingDoc drawingDoc, out double sheetWidthM, out double sheetHeightM)
        {
            sheetWidthM = 0;
            sheetHeightM = 0;
            try
            {
                if (drawingDoc.GetCurrentSheet() is not Sheet sheet)
                {
                    return false;
                }

                double[]? props = sheet.GetProperties2() as double[];
                if (props == null || props.Length < 7 || props[5] <= 0 || props[6] <= 0)
                {
                    return false;
                }

                sheetWidthM = props[5];
                sheetHeightM = props[6];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static void TryCopyFlipView(View source, View target)
        {
            try
            {
                bool flip = source.FlipView;
                if (flip != target.FlipView)
                {
                    target.FlipView = flip;
                    Console.WriteLine($"[newdrw] 下料展开视图 FlipView 同步为 {flip}（与图内平板型式一致）");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 同步 FlipView 失败：{ex.Message}");
            }
        }

        /// <summary>平移视图：左缘 = 图纸右边界 + 间隙，垂直居中于图纸高度。</summary>
        static void TryPlaceViewOutsideSheetRight(
            ModelDoc2 swModel,
            View view,
            double sheetWidthM,
            double sheetHeightM,
            double gapM)
        {
            try
            {
                if (view.GetOutline() is not double[] outline || outline.Length < 4
                    || view.Position is not double[] pos || pos.Length < 2)
                {
                    return;
                }

                double targetXMin = sheetWidthM + gapM;
                double targetCenterY = sheetHeightM * 0.5;
                double nowCenterY = (outline[1] + outline[3]) * 0.5;
                double nx = pos[0] + (targetXMin - outline[0]);
                double ny = pos[1] + (targetCenterY - nowCenterY);
                if (Math.Abs(nx - pos[0]) < 1e-9 && Math.Abs(ny - pos[1]) < 1e-9)
                {
                    return;
                }

                view.Position = new double[] { nx, ny };
                swModel.EditRebuild3();
                if (view.GetOutline() is double[] after && after.Length >= 4)
                {
                    Console.WriteLine(
                        $"[newdrw] 下料展开视图落位：左缘 {after[0] * 1000:F1} mm（图纸右缘 {sheetWidthM * 1000:F0} mm 之外），垂直居中");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 下料展开视图平移失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 探测视图外框 → 按 drw_view_layout.json 固定锚点预检干涉并选比例 → 删除子视图并在最终坐标重建。
        /// 主视图落位前已完成固定锚点预检（见 drw_view_layout TryPreflightFixedAnchorLayout）。
        /// </summary>
        internal static bool TryRecreateSheetMetalViewsAtPlannedLayout(
            SldWorks swApp,
            ModelDoc2 swModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partdoc,
            string partPath,
            ref View view1,
            ref View? view2,
            ref View? view3,
            ref View? view4,
            string? scopeBodyName = null)
        {
            var probeEntries = new (View?, drw_view_layout.ViewLayoutSlot)[]
            {
                (view1, drw_view_layout.ViewLayoutSlot.BottomLeft),
                (view2, drw_view_layout.ViewLayoutSlot.BottomRight),
                (view3, drw_view_layout.ViewLayoutSlot.TopLeft),
                (view4, drw_view_layout.ViewLayoutSlot.TopRight),
            };

            if (!drw_view_layout.TryBuildCreationPlan(swModel, drawingDoc, probeEntries, out var plan, out string? reason))
            {
                Console.WriteLine($"[newdrw] 创建计划失败：{reason}");
                return false;
            }

            var probeViews = probeEntries.Where(e => e.Item1 != null).Select(e => e.Item1!).ToList();
            for (int scalePass = 0; scalePass < 8 && plan.RequiresScaleChange; scalePass++)
            {
                drw_view_layout.TryApplyCreationPlanScale(swModel, drawingDoc, probeViews, plan, view1);
                swModel.EditRebuild3();
                if (!drw_view_layout.TryBuildCreationPlan(swModel, drawingDoc, probeEntries, out plan, out reason))
                {
                    Console.WriteLine($"[newdrw] 缩放后创建计划失败：{reason}");
                    return false;
                }
            }

            if (plan.RequiresScaleChange)
            {
                Console.WriteLine("[newdrw] 警告：创建计划比例仍未收敛，继续按当前计划落位。");
            }

            if (!TryGetPlanPlacement(plan, drw_view_layout.ViewLayoutSlot.BottomLeft, out var mainPlace))
            {
                Console.WriteLine("[newdrw] 创建计划缺少主视图插入点。");
                return false;
            }

            drw_view_layout.TrySetViewPlacement(view1, mainPlace);

            if (view2 != null) DeleteDrawingView(swModel, view2);
            if (view3 != null) DeleteDrawingView(swModel, view3);
            if (view4 != null) DeleteDrawingView(swModel, view4);
            view2 = view3 = view4 = null;

            if (!TryGetPlanPlacement(plan, drw_view_layout.ViewLayoutSlot.BottomRight, out var unfold1Place))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scopeBodyName))
            {
                multi_body_drawing_views.PrepareParentViewForUnfold(
                    swApp, swModel, drawingDoc, partdoc, view1, scopeBodyName);
                EnsureSilentDrawingAutomation(swApp);
                view2 = drawingDoc.CreateUnfoldedViewAt3(unfold1Place.X, unfold1Place.Y, 0, true);
            }
            else
            {
                view2 = CreateUnfoldedViewSilent(
                    swApp, swModel, drawingDoc, view1, unfold1Place.X, unfold1Place.Y, "计划展开1");
            }

            multi_body_drawing_views.TryScopeViewToBody(swModel, drawingDoc, view2, scopeBodyName);
            ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view2, "展开视图1");

            if (TryGetPlanPlacement(plan, drw_view_layout.ViewLayoutSlot.TopLeft, out var unfold2Place))
            {
                if (!string.IsNullOrWhiteSpace(scopeBodyName))
                {
                    multi_body_drawing_views.PrepareParentViewForUnfold(
                        swApp, swModel, drawingDoc, partdoc, view1, scopeBodyName);
                    EnsureSilentDrawingAutomation(swApp);
                    view3 = drawingDoc.CreateUnfoldedViewAt3(unfold2Place.X, unfold2Place.Y, 0, true);
                }
                else
                {
                    view3 = CreateUnfoldedViewSilent(
                        swApp, swModel, drawingDoc, view1, unfold2Place.X, unfold2Place.Y, "计划展开2");
                }

                multi_body_drawing_views.TryScopeViewToBody(swModel, drawingDoc, view3, scopeBodyName);
                if (!string.IsNullOrWhiteSpace(scopeBodyName)
                    && view3 != null
                    && view3.GetBodiesCount() != 1)
                {
                    Console.WriteLine(
                        $"[newdrw] 展开视图2 {view3.Name} Bodies={view3.GetBodiesCount()}，重试限定实体「{scopeBodyName}」");
                    multi_body_drawing_views.TryScopeViewToBody(swModel, drawingDoc, view3, scopeBodyName);
                    swModel.EditRebuild3();
                }

                ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view3, "展开视图2");
            }

            if (TryGetPlanPlacement(plan, drw_view_layout.ViewLayoutSlot.TopRight, out var flatPlace))
            {
                EnsureSilentDrawingAutomation(swApp);
                if (!string.IsNullOrWhiteSpace(scopeBodyName))
                {
                    multi_body_drawing_views.PrepareParentViewForFlatPattern(
                        swApp, swModel, drawingDoc, partdoc, view1, scopeBodyName);
                    view4 = drawingDoc.CreateFlatPatternViewFromModelView3(
                        partPath, string.Empty, flatPlace.X, flatPlace.Y, 0, false, false);
                }
                else
                {
                    SelectParentDrawingView(swModel, view1);
                    view4 = drawingDoc.CreateFlatPatternViewFromModelView3(
                        partPath, "", flatPlace.X, flatPlace.Y, 0, false, false);
                }

                if (view4 != null)
                {
                    multi_body_drawing_views.TryScopeViewToBody(swModel, drawingDoc, view4, scopeBodyName);
                    string? flatCfg = multi_body_sheet_metal_state.GetFlatPatternConfigurationForBody(scopeBodyName);
                    multi_body_drawing_views.TrySetViewFlatPatternConfiguration(view4, flatCfg, scopeBodyName ?? "");
                    ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view4, "平板型式");
                    swModel.EditRebuild3();
                    FixFlatPatternViewOrientationIfNeeded(swApp, swModel, partdoc);
                }
            }

            drw_view_layout.TryEnsureViewsUseSheetScale(
                drawingDoc,
                new List<View> { view1, view2!, view3!, view4! }.Where(v => v != null).ToList());
            swModel.EditRebuild3();

            var finalEntries = new (View?, drw_view_layout.ViewLayoutSlot)[]
            {
                (view1, drw_view_layout.ViewLayoutSlot.BottomLeft),
                (view2, drw_view_layout.ViewLayoutSlot.BottomRight),
                (view3, drw_view_layout.ViewLayoutSlot.TopLeft),
                (view4, drw_view_layout.ViewLayoutSlot.TopRight),
            };
            drw_view_layout.TryFinalizeDrawingViewLayout(swModel, drawingDoc, finalEntries);

            string multiBodyNote = !string.IsNullOrWhiteSpace(scopeBodyName)
                ? $"多实体「{scopeBodyName}」展开1/2保持折叠，钣金视图已按实体 FlatPattern 重建；"
                : string.Empty;
            Console.WriteLine(
                $"[newdrw] {multiBodyNote}已按创建计划就位（{plan.ModeDescription}，比例 "
                + $"{drw_view_layout.FormatScaleRatioLabel(plan.ScaleDenominator)}），标注前不再移动视图。");
            return view2 != null;
        }

        static bool TryGetPlanPlacement(
            drw_view_layout.ViewCreationPlan plan,
            drw_view_layout.ViewLayoutSlot slot,
            out drw_view_layout.ViewSlotPlacement placement)
        {
            placement = default;
            if (!plan.Placements.TryGetValue(slot, out drw_view_layout.ViewSlotPlacement found))
            {
                return false;
            }

            placement = found;
            return true;
        }

        /// <summary>展开视图：先 1016 折弯尺寸；若一个都没标出来则 1040 总长宽。</summary>
        static void RunUnfoldViewBendDimOrOverallSize(
            SldWorks swApp, ModelDoc2 swModel, View? view, string viewLabel, ref bool skipRemainingBendDim)
        {
            if (view == null)
                return;

            if (skipRemainingBendDim)
            {
                Console.WriteLine($"[newdrw] 已跳过{viewLabel}折弯尺寸标注");
                return;
            }

            if (CommandCancelProbe.CancelRequested)
            {
                skipRemainingBendDim = true;
                Console.WriteLine($"[newdrw] 已请求中断，跳过{viewLabel}折弯尺寸标注");
                return;
            }

            string viewName = TryGetViewName(view);
            try
            {
                int dimCount = benddim.runForView(swApp, swModel, view, lightweightAutomation: true);
                if (dimCount == 0)
                {
                    Console.WriteLine($"[newdrw] {viewLabel}未标出折弯尺寸，改标总长宽");
                    View? freshView = TryFindDrawingViewByName(swModel, viewName) ?? view;
                    AddSizeDimensionForDrawing.runForView(swApp, swModel, freshView);
                }
            }
            catch (OperationCanceledException)
            {
                skipRemainingBendDim = true;
                Console.WriteLine("[newdrw] 折弯尺寸已中止");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] {viewLabel}折弯尺寸异常：{ex.Message}");
                try
                {
                    View? freshView = TryFindDrawingViewByName(swModel, viewName);
                    if (freshView != null)
                    {
                        Console.WriteLine($"[newdrw] {viewLabel}改标总长宽（已刷新视图引用）");
                        AddSizeDimensionForDrawing.runForView(swApp, swModel, freshView);
                    }
                }
                catch (Exception fallbackEx)
                {
                    Console.WriteLine($"[newdrw] {viewLabel}总长宽回退失败：{fallbackEx.Message}");
                }
            }
        }

        static string TryGetViewName(View view)
        {
            try
            {
                return view.Name ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        static View? TryFindDrawingViewByName(ModelDoc2 drawingModel, string viewName)
        {
            if (drawingModel == null || string.IsNullOrWhiteSpace(viewName))
            {
                return null;
            }

            if (drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return null;
            }

            var drawingDoc = (DrawingDoc)drawingModel;
            View? sheetView = drawingDoc.GetFirstView() as View;
            View? view = sheetView?.GetNextView() as View;
            while (view != null)
            {
                try
                {
                    if (string.Equals(view.Name, viewName, StringComparison.Ordinal))
                    {
                        return view;
                    }
                }
                catch
                {
                    // 视图 COM 已失效，继续遍历
                }

                view = view.GetNextView() as View;
            }

            return null;
        }

        static void FixPanelBendDimIfNeeded(SldWorks swApp, ModelDoc2? drawingModel)
        {
            if (drawingModel == null)
            {
                return;
            }

            int flipped = panel_bend_dim_check.TryFixPanelBendShangByFlippingViews(swApp, drawingModel);
            if (flipped > 0)
            {
                Console.WriteLine($"面板/翻板折弯含「上」：已自动翻转 {flipped} 个工程图视图");
            }
        }

        static void ReportPanelBendDimCheck(SldWorks swApp, ModelDoc2? drawingModel)
        {
            if (drawingModel == null)
            {
                return;
            }

            if (panel_bend_dim_check.TryGetPanelBendDimShangError(drawingModel, out string errorMessage))
            {
                panel_bend_dim_check.ReportError(swApp, errorMessage);
            }
        }

        /// <summary>
        /// 仅修改指定视图中注解的文字高度，不影响全局文档偏好。
        /// </summary>
        private static void SetViewTextCharHeight(ModelDoc2 swModel, View? swView, double charHeight)
        {
            if (swView == null)
            {
                Console.WriteLine("SetViewTextCharHeight 终止：视图为空");
                return;
            }

            object[]? annotations = swView.GetAnnotations() as object[];
            if (annotations == null || annotations.Length == 0)
            {
                Console.WriteLine($"视图[{swView.Name}]没有可处理的注解");
                return;
            }

            Console.WriteLine($"开始处理视图[{swView.Name}]注解，数量：{annotations.Length}，目标字高：{charHeight}");
            int successCount = 0;
            int skipCount = 0;
            int failCount = 0;

            foreach (object item in annotations)
            {
                if (item == null)
                {
                    skipCount++;
                    continue;
                }
                Annotation? annotation = item as Annotation;
                if (annotation == null)
                {
                    skipCount++;
                    continue;
                }

                try
                {
                    int annotationType = annotation.GetType();
                    string annotationTypeName = Enum.GetName(typeof(swAnnotationType_e), annotationType) ?? $"Unknown({annotationType})";
                    string annotationName = annotation.GetName();
                    string annotationText = GetAnnotationText(annotation);
                    Console.WriteLine($"注解信息 => 名称:[{annotationName}] 类型:[{annotationTypeName}] 文本:[{annotationText}]");

                    TextFormat? textFormat = annotation.GetTextFormat(0) as TextFormat;
                    if (textFormat == null)
                    {
                        skipCount++;
                        Console.WriteLine($"跳过注解[{annotation.GetName()}]：无法获取 TextFormat");
                        continue;
                    }

                    double oldHeight = textFormat.CharHeight;
                    int oldHeightPts = textFormat.CharHeightInPts;
                    string oldFontName = textFormat.TypeFaceName;
                    int targetPts = (int)Math.Round(charHeight * 1000.0 / 25.4 * 72.0); // 米 -> pt

                    textFormat.CharHeight = charHeight;
                    textFormat.CharHeightInPts = targetPts;
                    textFormat.TypeFaceName = BendNoteFontName;

                    bool useDocBefore = annotation.GetUseDocTextFormat(0);

                    // 严格按 API 说明：先 useDoc=true 且 TextFormat=null，再切回 useDoc=false
                    bool setDocOn = annotation.ISetTextFormat(0, true, null);
                    if (!setDocOn)
                    {
                        setDocOn = annotation.SetTextFormat(-1, true, null);
                    }

                    bool rewriteNoteOk = false;
                    if (annotationType == (int)swAnnotationType_e.swNote)
                    {
                        Note? note = annotation.GetSpecificAnnotation() as Note;
                        if (note != null)
                        {
                            string noteText = note.GetText() ?? string.Empty;
                            rewriteNoteOk = note.SetText(noteText);
                        }
                    }

                    bool setAllOk = annotation.ISetTextFormat(0, false, textFormat);
                    if (!setAllOk)
                    {
                        setAllOk = annotation.SetTextFormat(-1, false, textFormat);
                    }

                    bool setFirstOk = annotation.SetTextFormat(0, false, textFormat);
                    bool setOk = setAllOk || setFirstOk;
                    bool useDocAfter = annotation.GetUseDocTextFormat(0);
                    Console.WriteLine(
                        $"SetTextFormat结果[{annotationTypeName}]：useDoc[{useDocBefore}->{useDocAfter}] doc=true[{setDocOn}] -> doc=false[-1:{setAllOk},0:{setFirstOk}] rewriteNote[{rewriteNoteOk}]，字体：{oldFontName}->{BendNoteFontName}");

                    if (annotationType == (int)swAnnotationType_e.swDisplayDimension)
                    {
                        DisplayDimension? displayDimension = annotation.GetSpecificAnnotation() as DisplayDimension;
                        if (displayDimension != null)
                        {
                            // 关闭尺寸引出线“使用文档设置”，避免仍然继承文档线型
                            bool setExtLineStyleOk = displayDimension.SetLineFontExtensionStyle(false, 0);
                            Console.WriteLine($"DisplayDimension 引出线样式设置：useDoc=false, style=0, 结果={setExtLineStyleOk}");
                        }
                    }

                    Console.WriteLine(
                        $"应用字高[{annotationName}] SetTextFormat={setOk}, CharHeight:{oldHeight:F6}->{charHeight:F6}, CharHeightInPts:{oldHeightPts}->{targetPts}");
                    successCount++;
                }
                catch (Exception ex)
                {
                    failCount++;
                    Console.WriteLine($"设置视图注解文字高度失败：{ex.Message}");
                }
            }

            Console.WriteLine($"视图[{swView.Name}]文字高度处理完成：成功 {successCount}，跳过 {skipCount}，失败 {failCount}");
        }

        /// <summary>
        /// 尽可能提取注解文本，便于在输出窗排查目标注解。
        /// </summary>
        private static string GetAnnotationText(Annotation annotation)
        {
            if (annotation == null) return "<null>";

            try
            {
                int annotationType = annotation.GetType();
                if (annotationType == (int)swAnnotationType_e.swDisplayDimension)
                {
                    DisplayDimension? displayDimension = annotation.GetSpecificAnnotation() as DisplayDimension;
                    if (displayDimension == null) return "<displayDimension:null>";

                    string prefix = displayDimension.GetText((int)swDimensionTextParts_e.swDimensionTextPrefix) ?? "";
                    string calloutAbove = displayDimension.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove) ?? "";
                    string calloutBelow = displayDimension.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow) ?? "";
                    string suffix = displayDimension.GetText((int)swDimensionTextParts_e.swDimensionTextSuffix) ?? "";

                    string dimText = $"{prefix} {calloutAbove} {calloutBelow} {suffix}".Trim();
                    return string.IsNullOrWhiteSpace(dimText) ? "<displayDimension:empty>" : dimText;
                }

                Note? note = annotation.GetSpecificAnnotation() as Note;
                if (note != null)
                {
                    string noteText = note.GetText() ?? "";
                    return string.IsNullOrWhiteSpace(noteText) ? "<note:empty>" : noteText;
                }

                return "<该类型暂不支持直接读取文本>";
            }
            catch (Exception ex)
            {
                return $"<读取文本失败:{ex.Message}>";
            }
        }

        private static void ApplyDrawingDocumentFont(ModelDoc2 swModel, string fontName)
        {
            try
            {
                TextFormat? noteFormat = swModel.GetUserPreferenceTextFormat((int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat) as TextFormat;
                if (noteFormat != null)
                {
                    noteFormat.TypeFaceName = fontName;
                    bool noteOk = swModel.SetUserPreferenceTextFormat((int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat, noteFormat);
                    Console.WriteLine($"文档Note字体设置：{fontName}，结果={noteOk}");
                }

                TextFormat? dimFormat = swModel.GetUserPreferenceTextFormat((int)swUserPreferenceTextFormat_e.swDetailingDimensionTextFormat) as TextFormat;
                if (dimFormat != null)
                {
                    dimFormat.TypeFaceName = fontName;
                    bool dimOk = swModel.SetUserPreferenceTextFormat((int)swUserPreferenceTextFormat_e.swDetailingDimensionTextFormat, dimFormat);
                    Console.WriteLine($"文档Dimension字体设置：{fontName}，结果={dimOk}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"设置文档字体失败：{ex.Message}");
            }
        }

        /// <summary>工程图文档级：显示草图（与零件中可见草图一致，供各视图 ResetSketchVisibility 同步）。</summary>
        private static void EnableDrawingDocumentShowSketches(ModelDoc2 drwModel)
        {
            try
            {
                bool docToggle = drwModel.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDisplaySketches, true);
                bool extToggle = drwModel.Extension.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swDisplaySketches, 0, true);
                Console.WriteLine($"工程图文档显示草图：SetUserPreferenceToggle={docToggle}, Extension={extToggle}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"工程图文档显示草图设置失败：{ex.Message}");
            }
        }

        /// <summary>为单个工程图视图设置隐藏线可见（HLV）显示模式，并重置草图可见性以反映模型。</summary>
        internal static void ApplyDrawingViewDisplaySettings(
            ModelDoc2 drwModel,
            DrawingDoc drawingDoc,
            View? view,
            string logTag)
        {
            if (view == null)
            {
                return;
            }

            try
            {
                drawingDoc.ActivateView(view.Name);
                drwModel.ClearSelection2(true);
                drwModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);

                int modeBefore = view.GetDisplayMode();
                if (modeBefore != 3)
                {
                    view.SetDisplayMode3(false, (int)swDisplayMode_e.swFACETED_HIDDEN_GREYED, false, true);
                }

                view.ResetSketchVisibility();
                Console.WriteLine(
                    $"[{logTag}] 视图 {view.Name}：DisplayMode {modeBefore}->{view.GetDisplayMode()}，已 ResetSketchVisibility");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{logTag}] 视图 {view.Name} 显示设置失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 在若干候选方向中创建并比较视图外框面积，保留面积最大的视图作为主视图。
        /// 机加工程图 <see cref="New_drw_cnc"/> 与钣金共用同一套主视图选取逻辑。
        /// </summary>
        internal static View? CreateLargestAreaModelView(ModelDoc2 swModel, DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            // 常规只在三个主方向中选主视图，兼顾速度与稳定性
            string[] candidateNames = new[]
            {
                "*前视", "*Front",
                "*上视", "*Top",
                "*右视", "*Right"
            }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            View? bestView = null;
            double bestArea = -1.0;

            foreach (string viewName in candidateNames)
            {
                View? currentView = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (currentView == null) continue;

                double currentArea = GetViewOutlineArea(currentView);
                Console.WriteLine($"候选视图[{viewName}] 面积={currentArea:F6}");

                if (currentArea > bestArea)
                {
                    if (bestView != null)
                    {
                        DeleteDrawingView(swModel, bestView);
                    }
                    bestView = currentView;
                    bestArea = currentArea;
                }
                else
                {
                    DeleteDrawingView(swModel, currentView);
                }
            }

            if (bestView != null)
            {
                Console.WriteLine($"主视图选择结果：{bestView.Name}，面积={bestArea:F6}");
            }

            return bestView;
        }

        private static double GetViewOutlineArea(View view)
        {
            try
            {
                double[]? outline = view.GetOutline() as double[];
                if (outline == null || outline.Length < 4) return 0.0;

                double width = Math.Abs(outline[2] - outline[0]);
                double height = Math.Abs(outline[3] - outline[1]);
                return width * height;
            }
            catch
            {
                return 0.0;
            }
        }

        private static void DeleteDrawingView(ModelDoc2 swModel, View view)
        {
            try
            {
                bool selected = swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                if (selected)
                {
                    swModel.EditDelete();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"删除视图[{view.Name}]失败：{ex.Message}");
            }
        }

        static readonly string[] MirrorPartPrefixes = { "镜像", "镜向" };

        /// <summary>
        /// 现货板材规格：厚 x 宽 x 长（单位 mm）。
        /// </summary>
        static readonly (double Thickness, double Width, double Length)[] StandardPlateSizes = new (double Thickness, double Width, double Length)[]
        {
            (1.2, 1500.0, 2500.0),
            (1.4, 1250.0, 2500.0),
            (1.8, 1250.0, 3000.0),
            (2.75, 1250.0, 3000.0),
            (3.75, 1250.0, 3000.0),
            (4.75, 1530.0, 3000.0),
            // 不锈钢可保留整数 5；铁料现货为 4.75（见 checkk_factor.IronStockThicknessMm）
            (5.0, 1530.0, 3000.0),
        };

        const double PlateThicknessTolerance = 0.05;

        /// <summary>
        /// 检查钣金件切割清单的展开边界框是否超过对应板厚的现货板材规格。
        /// 返回 null 表示无问题；否则返回可直接写入出图状态 CheckError 的说明文本。
        /// </summary>
        static string? CheckSheetMetalPlateSize(ModelDoc2 partdoc)
        {
            if (partdoc == null || partdoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return null;
            }

            Feature? feat = (Feature?)partdoc.FirstFeature();
            while (feat != null)
            {
                if (string.Equals(feat.GetTypeName2(), "SolidBodyFolder", StringComparison.OrdinalIgnoreCase))
                {
                    BodyFolder? bodyFolder = feat.GetSpecificFeature2() as BodyFolder;
                    CutListProperties.PrepareCutListFolder(bodyFolder);

                    var errors = new List<string>();
                    Feature? sub = (Feature?)feat.GetFirstSubFeature();
                    while (sub != null)
                    {
                        if (CutListProperties.TryReadItemMeasurements(sub.CustomPropertyManager, out CutListItemMeasurements meas)
                            && meas.IsSheetMetal
                            && meas.BoundingBoxLength > 0
                            && meas.BoundingBoxWidth > 0)
                        {
                            string? err = CheckSinglePlateSize(sub.Name, meas);
                            if (!string.IsNullOrWhiteSpace(err))
                            {
                                errors.Add(err);
                            }
                        }

                        sub = (Feature?)sub.GetNextSubFeature();
                    }

                    return errors.Count > 0 ? string.Join("；", errors) : null;
                }

                feat = (Feature?)feat.GetNextFeature();
            }

            return null;
        }

        static string? CheckSinglePlateSize(string? cutListName, CutListItemMeasurements meas)
        {
            double t = meas.SheetMetalThickness;
            double len = meas.BoundingBoxLength;
            double wid = meas.BoundingBoxWidth;
            (double Thickness, double Width, double Length) stock = default;
            bool found = false;
            foreach (var s in StandardPlateSizes)
            {
                if (Math.Abs(t - s.Thickness) <= PlateThicknessTolerance)
                {
                    stock = s;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return null;
            }

            bool fits = (len <= stock.Width && wid <= stock.Length)
                     || (len <= stock.Length && wid <= stock.Width);
            if (fits)
            {
                return null;
            }

            string name = string.IsNullOrWhiteSpace(cutListName) ? "钣金展开" : cutListName.Trim();
            return $"{name} 展开尺寸 {len:F1}x{wid:F1} 超过 {t:F2}mm 板材 {stock.Width:F0}x{stock.Length:F0}";
        }

        /// <summary>
        /// 解析零件件数：刷新模型 JSON → 最近 BOM 缓存 → 零件自定义属性。
        /// 不按路径累加多实体行，避免 2+2=4。
        /// </summary>
        static int ResolvePartQuantityForDrawing(
            ModelDoc2 partDoc,
            string partname,
            string fullpath,
            out string source)
        {
            if (TryGetQuantityFromDrawingStatus(partname, fullpath, out int statusQty))
            {
                source = "刷新模型出图状态";
                return statusQty;
            }

            if (TryGetQuantityFromLastBom(partname, fullpath, out int bomQty))
            {
                source = "最近BOM缓存";
                return bomQty;
            }

            int propQty = PartCustomProperties.ReadQuantityCustomProperty(partDoc);
            source = "零件自定义属性";
            return propQty < 1 ? 1 : propQty;
        }

        static bool TryGetQuantityFromDrawingStatus(string partname, string fullpath, out int quantity)
        {
            quantity = 0;
            if (!TryFindDrawingStatusPart(partname, fullpath, out PartStatusInfo? hit) || hit == null)
            {
                return false;
            }

            if (!int.TryParse((hit.Quantity ?? string.Empty).Trim(), out int qty) || qty < 1)
            {
                return false;
            }

            quantity = qty;
            return true;
        }

        /// <summary>从刷新模型出图状态 JSON 读取零件类别（PartType）。</summary>
        static bool TryGetPartTypeFromDrawingStatus(string partname, string fullpath, out string partType)
        {
            partType = "";
            if (!TryFindDrawingStatusPart(partname, fullpath, out PartStatusInfo? hit) || hit == null)
            {
                return false;
            }

            string t = hit.PartType?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(t))
            {
                return false;
            }

            partType = t;
            return true;
        }

        static bool TryFindDrawingStatusPart(string partname, string fullpath, out PartStatusInfo? hit)
        {
            hit = null;
            try
            {
                if (!PartDrawingStatusPublisher.TryReadLatestParts(out _, out _, out List<PartStatusInfo> parts)
                    || parts == null
                    || parts.Count == 0)
                {
                    return false;
                }

                string pathKey = NormalizePathKey(fullpath);
                PartStatusInfo? byPath = null;
                PartStatusInfo? byName = null;
                foreach (PartStatusInfo p in parts)
                {
                    if (p == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(pathKey)
                        && string.Equals(NormalizePathKey(p.PartPath), pathKey, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(p.PartName?.Trim(), partname, StringComparison.OrdinalIgnoreCase))
                        {
                            byPath = p;
                            break;
                        }

                        byPath ??= p;
                    }

                    if (byName == null
                        && string.Equals(p.PartName?.Trim(), partname, StringComparison.OrdinalIgnoreCase))
                    {
                        byName = p;
                    }
                }

                hit = byPath ?? byName;
                return hit != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 读出图状态失败：{ex.Message}");
                return false;
            }
        }

        static bool TryGetQuantityFromLastBom(string partname, string fullpath, out int quantity)
        {
            quantity = 0;
            try
            {
                List<BomPartExportInfo> bomParts = asm2bom.GetLastBomParts();
                if (bomParts == null || bomParts.Count == 0)
                {
                    return false;
                }

                string pathKey = NormalizePathKey(fullpath);
                BomPartExportInfo? byPath = null;
                BomPartExportInfo? byName = null;
                foreach (BomPartExportInfo p in bomParts)
                {
                    if (p == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(pathKey)
                        && string.Equals(NormalizePathKey(p.PartPath), pathKey, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(p.PartName?.Trim(), partname, StringComparison.OrdinalIgnoreCase))
                        {
                            byPath = p;
                            break;
                        }

                        byPath ??= p;
                    }

                    if (byName == null
                        && string.Equals(p.PartName?.Trim(), partname, StringComparison.OrdinalIgnoreCase))
                    {
                        byName = p;
                    }
                }

                BomPartExportInfo? hit = byPath ?? byName;
                if (hit == null || hit.Quantity < 1)
                {
                    return false;
                }

                quantity = hit.Quantity;
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 读BOM缓存数量失败：{ex.Message}");
                return false;
            }
        }

        static string NormalizePathKey(string? path)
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

        /// <summary>
        /// 检查零件所在目录是否存在以“镜像”或“镜向”开头、
        /// 去掉前缀后与本零件名相同的 .sldprt 文件。
        /// 若存在则返回「镜像各N件」，N 与信息表「数量」同源（优先刷新模型）。
        /// </summary>
        static string? DetectMirrorPartNote(string partname, string fullpath, int quantity = 1)
        {
            if (string.IsNullOrWhiteSpace(fullpath) || string.IsNullOrWhiteSpace(partname))
            {
                return null;
            }

            string? dir = Path.GetDirectoryName(fullpath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                return null;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.sldprt"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    foreach (string prefix in MirrorPartPrefixes)
                    {
                        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(name.Substring(prefix.Length), partname, StringComparison.OrdinalIgnoreCase))
                        {
                            return FormatMirrorEachNote(quantity);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[newdrw] 检测镜像零件失败：{ex.Message}");
            }

            return null;
        }

        /// <summary>数量 2 →「镜像各二件」；&lt;1 按 1 处理。</summary>
        static string FormatMirrorEachNote(int quantity)
        {
            int qty = quantity < 1 ? 1 : quantity;
            return $"镜像各{ToChineseCount(qty)}件";
        }

        static string ToChineseCount(int n)
        {
            if (n <= 0)
            {
                return "一";
            }

            string[] digits = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九" };
            if (n < 10)
            {
                return digits[n];
            }

            if (n == 10)
            {
                return "十";
            }

            if (n < 20)
            {
                return "十" + digits[n % 10];
            }

            if (n < 100)
            {
                int tens = n / 10;
                int ones = n % 10;
                return ones == 0
                    ? digits[tens] + "十"
                    : digits[tens] + "十" + digits[ones];
            }

            // 百件及以上少见，退回阿拉伯数字避免误读
            return n.ToString();
        }

    }
}