using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图状态：与历史任务窗格同源逻辑，集中为无 UI 场景（桥接、工具栏）可调用。
    /// </summary>
    public sealed class PartDrawingRefreshOutcome
    {
        public bool Ok { get; set; }

        public string ErrorMessage { get; set; } = string.Empty;

        public string AssemblyPath { get; set; } = string.Empty;

        public List<PartStatusInfo> Parts { get; set; } = new List<PartStatusInfo>();

        public string WorkflowSummary { get; set; } = string.Empty;
    }

    public static class PartDrawingStatusService
    {
        /// <summary>
        /// 须在 SolidWorks COM/插件主线程调用：从装配体 BOM 采集，经工程图/STEP 等磁盘校验与流程 XML 同步后，写项目快照与 assistant JSON（不合并历史缓存）。
        /// 流程图见 <c>share/docs/refresh_model_flow.md</c>。
        /// </summary>
        /// <param name="runKFactorBatchCheck">为 true 时经 asm2do 逐件执行 K 因子检查并写入 <see cref="PartStatusInfo.CheckError"/>（与 asm2check 一致）；「刷新模型」应传 false。</param>
        /// <param name="generateThumbnails">为 true 时批量补缺失缩略图；批量导出工程图时应传 false。</param>
        /// <param name="skipConfigWrite">为 true 时跳过写入 work_projects.xml、项目快照 JSON、part_drawing_status_latest.json（仅做 BOM 采集 + 磁盘扫描，响应更快）。</param>
        public static PartDrawingRefreshOutcome RefreshFromAssemblyModel(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            bool runKFactorBatchCheck = false,
            bool generateThumbnails = true,
            bool skipConfigWrite = false,
            bool reuseProgressSession = false)
        {
            var outcome = new PartDrawingRefreshOutcome();
            if (swApp == null)
            {
                outcome.ErrorMessage = "SolidWorks 未连接";
                return outcome;
            }

            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                outcome.ErrorMessage = "当前文档不是装配体";
                return outcome;
            }

            string assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(assemblyPath))
            {
                outcome.ErrorMessage = "请先保存装配体文件，以便保存出图状态。";
                return outcome;
            }

            // 预选子装配体时 InsertBomTable3 会建子装配体 BOM；缩略图也会 Activate 其它文档
            PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);

            var refreshSessionSw = Stopwatch.StartNew();
            var runtimeTimings = new List<RefreshTimingRow>();
            try
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                PerfTimingLog.BeginSession("refresh_part_drawing_status", assemblyPath);
                if (!reuseProgressSession
                    && !RefreshPlanProgressStore.TryStart(assemblyPath, new List<string>()))
                {
                    outcome.ErrorMessage = "已有刷新任务正在运行";
                    return outcome;
                }
                RefreshPlanProgressStore.SetDynamicStageRunning("读取原始BOM", "从装配体 BOM 表提取原始行");
                var refreshSw = Stopwatch.StartNew();
                List<TaskPaneBomPartRow>? rows =
                    asm2bom.CollectPartRowsForTaskPaneAsync(
                        swApp,
                        assemblyModel,
                        CommandCancelManager.ThrowIfCancellationRequested,
                        onRawBomRows: rawRows =>
                        {
                            RefreshPlanProgressStore.SetTotalParts(rawRows.Count);
                            RefreshPlanProgressStore.SetRawParts(
                                rawRows.Select(r => new RefreshPlanPart
                                {
                                    PartName = r.PartName ?? string.Empty,
                                    PartPath = r.PartPath ?? string.Empty,
                                    Category = r.PartType ?? string.Empty,
                                }));
                            RefreshPlanProgressStore.SetDynamicStageDone("读取原始BOM", $"{rawRows.Count} 行");
                            RefreshPlanProgressStore.SetDynamicStageRunning("识别零件类别", "逐个计算零件类别与尺寸");
                        }).GetAwaiter().GetResult();
                refreshSw.Stop();
                CommandCancelManager.ThrowIfCancellationRequested();
                PerfTimingLog.WriteRow(
                    "refresh_bom_collect",
                    totalMs: refreshSw.ElapsedMilliseconds,
                    note: "CollectPartRowsForTaskPaneAsync");
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_bom_collect",
                    Ms = refreshSw.ElapsedMilliseconds,
                    QueueCount = rows?.Count,
                    Note = "CollectPartRowsForTaskPaneAsync",
                });
                if (rows == null)
                {
                    outcome.ErrorMessage = "采集 BOM 失败（返回为空）";
                    refreshSessionSw.Stop();
                    PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds, note: "BOM null");
                    if (!reuseProgressSession)
                    {
                        RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
                    }
                    return outcome;
                }

                var partInfoList = new List<PartStatusInfo>(rows.Count);

                var buildListSw = Stopwatch.StartNew();
                foreach (TaskPaneBomPartRow r in rows)
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    partInfoList.Add(
                        new PartStatusInfo(
                            r.PartName ?? string.Empty,
                            r.PartType ?? string.Empty,
                            r.Dimension ?? string.Empty,
                            r.IsDrawn ?? "未出图",
                            r.Quantity ?? string.Empty,
                            r.PartPath ?? string.Empty));
                }

                buildListSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_build_part_info_list",
                    totalMs: buildListSw.ElapsedMilliseconds,
                    queueCount: partInfoList.Count);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_build_part_info_list",
                    Ms = buildListSw.ElapsedMilliseconds,
                    QueueCount = partInfoList.Count,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "识别零件类别",
                    "CollectPartRowsForTaskPaneAsync",
                    $"{partInfoList.Count} 项",
                    refreshSw.ElapsedMilliseconds);
                RefreshPlanProgressStore.SetDynamicStageDone(
                    "识别零件类别",
                    $"{partInfoList.Count} 项（BOM 采集 {refreshSw.ElapsedMilliseconds}ms）");
                RefreshPlanProgressStore.SetParts(partInfoList);
                RefreshPlanProgressStore.SetDynamicStageRunning("扫描磁盘出图", "校验工程图/展开 DWG");

                // 刷新仅信任本次 BOM 采集 + 下方磁盘校验（工程图/STEP 等），不再合并项目库或旧的 assistant JSON，
                // 避免删图后仍被历史「已出图」抬回。
                string? asmDirForDwg = Path.GetDirectoryName(assemblyPath);
                if (string.IsNullOrWhiteSpace(asmDirForDwg))
                {
                    asmDirForDwg = null;
                }

                var expandDiskSw = Stopwatch.StartNew();
                PartDrawingExpandStatus.ApplyFromFlattenDwgDisk(partInfoList, asmDirForDwg, assemblyModel);
                expandDiskSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_expand_disk_scan",
                    totalMs: expandDiskSw.ElapsedMilliseconds,
                    queueCount: partInfoList.Count);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_expand_disk_scan",
                    Ms = expandDiskSw.ElapsedMilliseconds,
                    QueueCount = partInfoList.Count,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "扫描磁盘出图",
                    "ExpandDiskScan",
                    "",
                    expandDiskSw.ElapsedMilliseconds);

                var drwFileSw = Stopwatch.StartNew();
                PartDrawingDrwFileStatus.ApplyFromDisk(partInfoList);
                drwFileSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_drw_file_status",
                    totalMs: drwFileSw.ElapsedMilliseconds,
                    queueCount: partInfoList.Count);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_drw_file_status",
                    Ms = drwFileSw.ElapsedMilliseconds,
                    QueueCount = partInfoList.Count,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "扫描磁盘出图",
                    "DrwFileStatus",
                    "",
                    drwFileSw.ElapsedMilliseconds);

                var sanitizeSw = Stopwatch.StartNew();
                PartDrawingStatusSanitizer.ClampDrawnWhenSiblingEngineeringDrawingMissing(partInfoList, asmDirForDwg, swApp);
                sanitizeSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_sanitize_drawn_status",
                    totalMs: sanitizeSw.ElapsedMilliseconds,
                    queueCount: partInfoList.Count);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_sanitize_drawn_status",
                    Ms = sanitizeSw.ElapsedMilliseconds,
                    QueueCount = partInfoList.Count,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "扫描磁盘出图",
                    "SanitizeDrawn",
                    "",
                    sanitizeSw.ElapsedMilliseconds);
                RefreshPlanProgressStore.SetDynamicStageDone(
                    "扫描磁盘出图",
                    $"{partInfoList.Count} 项");
                RefreshPlanProgressStore.SetDynamicStageRunning("同步流程与快照", "写配置/快照/K 检查");

                if (runKFactorBatchCheck)
                {
                    var kCheckSw = Stopwatch.StartNew();
                    try
                    {
                        ApplyKCheckErrorsFromAsm2Do(swApp, assemblyModel, partInfoList);
                    }
                    catch (Exception kEx)
                    {
                        Debug.WriteLine($"PartDrawingStatusService: K 因子批量检查未完全执行: {kEx.Message}");
                    }
                    finally
                    {
                        kCheckSw.Stop();
                        PerfTimingLog.WriteRow(
                            "refresh_k_factor_check",
                            totalMs: kCheckSw.ElapsedMilliseconds,
                            queueCount: partInfoList.Count);
                        runtimeTimings.Add(new RefreshTimingRow
                        {
                            Stage = "refresh_k_factor_check",
                            Ms = kCheckSw.ElapsedMilliseconds,
                            QueueCount = partInfoList.Count,
                        });
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            "同步流程与快照",
                            "KFactorCheck",
                            "",
                            kCheckSw.ElapsedMilliseconds);
                    }
                }

                string workflowSummary;
                var configWriteSw = Stopwatch.StartNew();
                if (skipConfigWrite)
                {
                    workflowSummary = "（跳过写入配置）";
                }
                else
                {
                    workflowSummary = WorkflowProgressSync.RunAfterBomMerge(assemblyPath, partInfoList);

                    PartStatusProjectStore.MergePersistedMarks(assemblyPath, partInfoList);
                    PartStatusProjectStore.SaveSnapshot(assemblyPath, partInfoList);
                    PartDrawingStatusPublisher.WriteLatest(assemblyPath, partInfoList);
                }

                configWriteSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_config_write",
                    totalMs: configWriteSw.ElapsedMilliseconds,
                    queueCount: partInfoList.Count,
                    note: skipConfigWrite ? "skipped" : "workflow+marks+snapshot+latest");
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_config_write",
                    Ms = configWriteSw.ElapsedMilliseconds,
                    QueueCount = partInfoList.Count,
                    Note = skipConfigWrite ? "skipped" : "workflow+marks+snapshot+latest",
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "同步流程与快照",
                    "ConfigWrite",
                    skipConfigWrite ? "skipped" : "workflow+marks+snapshot+latest",
                    configWriteSw.ElapsedMilliseconds);
                RefreshPlanProgressStore.SetDynamicStageDone("同步流程与快照");
                RefreshPlanProgressStore.SetDynamicStageRunning("预热索引", "WarmIndex");

                var warmIndexSw = Stopwatch.StartNew();
                PartDrawingAssemblySelection.WarmIndex(swApp, assemblyModel);
                warmIndexSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_warm_index",
                    totalMs: warmIndexSw.ElapsedMilliseconds);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_warm_index",
                    Ms = warmIndexSw.ElapsedMilliseconds,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "预热索引",
                    "WarmIndex",
                    "",
                    warmIndexSw.ElapsedMilliseconds);
                RefreshPlanProgressStore.SetDynamicStageDone("预热索引", $"{warmIndexSw.ElapsedMilliseconds}ms");
                RefreshPlanProgressStore.SetDynamicStageRunning("记录刷新时间", "装配体刷新记录");

                var recordRefreshSw = Stopwatch.StartNew();
                AssemblyRefreshRecordRecorder.TryRecordFirstRefresh(swApp, assemblyModel, assemblyPath);
                recordRefreshSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_record_refresh",
                    totalMs: recordRefreshSw.ElapsedMilliseconds);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_record_refresh",
                    Ms = recordRefreshSw.ElapsedMilliseconds,
                });
                RefreshPlanProgressStore.AppendDynamicStageDetail(
                    "记录刷新时间",
                    "TryRecordFirstRefresh",
                    "",
                    recordRefreshSw.ElapsedMilliseconds);
                RefreshPlanProgressStore.SetDynamicStageDone("记录刷新时间", $"{recordRefreshSw.ElapsedMilliseconds}ms");

                if (generateThumbnails)
                {
                    RefreshPlanProgressStore.SetDynamicStageRunning("补全缺失缩略图", "扫描并生成缺失缩略图");
                    var thumbSw = Stopwatch.StartNew();
                    PartDrawingDimensionRecorder.MissingThumbnailsEnsureResult thumbResult = default;
                    try
                    {
                        thumbResult = PartDrawingDimensionRecorder.EnsureMissingThumbnails(
                            swApp,
                            partInfoList.Select(p => (p.PartPath, p.PartName, p.PartType)),
                            assemblyPath,
                            assemblyModel,
                            CommandCancelManager.ThrowIfCancellationRequested,
                            onProgress: (index, total, partName, phase) =>
                            {
                                RefreshPlanProgressStore.SetCurrentPartIndex(index, partName);
                                string phaseLabel = phase switch
                                {
                                    "generate" => "生成",
                                    "propagate" => "同名补全",
                                    "sync" => "同步统一库",
                                    _ => "扫描",
                                };
                                RefreshPlanProgressStore.SetDynamicStageMessage(
                                    "补全缺失缩略图",
                                    $"{phaseLabel} [{index}/{total}] {partName}");
                            });
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception thumbEx)
                    {
                        // 缩略图补全失败必须进运行日志（Console 会写入 plugin_runtime_log.txt），否则缩略图列悄悄空白难以排查。
                        Console.WriteLine($"[PartDrawingStatusService] 缺失缩略图补全未完全执行: {thumbEx}");
                        Debug.WriteLine($"PartDrawingStatusService: 缺失缩略图补全未完全执行: {thumbEx.Message}");
                    }

                    thumbSw.Stop();
                    string thumbNote = string.IsNullOrWhiteSpace(thumbResult.Summary)
                        ? $"generated={thumbResult.WrittenCount}"
                        : thumbResult.Summary;
                    PerfTimingLog.WriteRow(
                        "refresh_missing_thumbnails",
                        totalMs: thumbSw.ElapsedMilliseconds,
                        queueCount: partInfoList.Count,
                        note: thumbNote);
                    runtimeTimings.Add(new RefreshTimingRow
                    {
                        Stage = "refresh_missing_thumbnails",
                        Ms = thumbSw.ElapsedMilliseconds,
                        QueueCount = partInfoList.Count,
                        Note = thumbNote,
                    });
                    long ensureMs = Math.Max(0, thumbSw.ElapsedMilliseconds - thumbResult.UnifiedSyncMs);
                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                        "补全缺失缩略图",
                        "EnsureMissingThumbnails",
                        thumbNote,
                        ensureMs);
                    if (thumbResult.UnifiedSyncMs > 0)
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            "补全缺失缩略图",
                            "UpsertUnifiedThumbnails",
                            $"batch sync",
                            thumbResult.UnifiedSyncMs);
                    }

                    RefreshPlanProgressStore.SetDynamicStageDone(
                        "补全缺失缩略图",
                        $"{thumbNote}（{thumbSw.ElapsedMilliseconds}ms）");
                }
                else
                {
                    PerfTimingLog.WriteRow(
                        "refresh_missing_thumbnails",
                        totalMs: 0,
                        queueCount: partInfoList.Count,
                        note: "skipped");
                    runtimeTimings.Add(new RefreshTimingRow
                    {
                        Stage = "refresh_missing_thumbnails",
                        Ms = 0,
                        QueueCount = partInfoList.Count,
                        Note = "skipped",
                    });
                    RefreshPlanProgressStore.SetDynamicStageRunning("补全缺失缩略图", "已跳过");
                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                        "补全缺失缩略图",
                        "EnsureMissingThumbnails",
                        "skipped",
                        0);
                    RefreshPlanProgressStore.SetDynamicStageDone("补全缺失缩略图", "已跳过");
                }

                outcome.Ok = true;
                outcome.AssemblyPath = assemblyPath;
                outcome.Parts = partInfoList;
                outcome.WorkflowSummary = workflowSummary ?? string.Empty;
                refreshSessionSw.Stop();
                PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds);
                RefreshModelFlowDoc.WriteRuntimeTiming(
                    assemblyPath,
                    runtimeTimings,
                    refreshSessionSw.ElapsedMilliseconds);
                if (!reuseProgressSession)
                {
                    RefreshPlanProgressStore.Finish(true, "刷新完成");
                }
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
            catch (OperationCanceledException)
            {
                outcome.ErrorMessage = "任务已中止";
                refreshSessionSw.Stop();
                PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds, note: "cancelled");
                if (!reuseProgressSession)
                {
                    RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
                }
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusService.RefreshFromAssemblyModel: {ex}");
                outcome.ErrorMessage = $"采集或合并失败: {ex.Message}";
                refreshSessionSw.Stop();
                PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds, note: ex.Message);
                if (!reuseProgressSession)
                {
                    RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
                }
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
        }

        /// <summary>
        /// 清除零件出图状态：删除最新快照 JSON 与当前装配体的持久化项目（快照 / 已出图 / 标记），并清空绑定装配体。
        /// 清空绑定后「复制工程图到剪贴板」（copyfile）不再把 DWG 额外复制到订单（装配体）文件夹
        /// （见 function.TryMirrorExportedDrawingDwgsToBoundAssembly：「无出图状态装配体绑定，跳过装配体侧复制」）。
        /// </summary>
        /// <returns>被清除的装配体完整路径（可能为空）。</returns>
        public static string ClearDrawingStatus()
        {
            // 当前展示的装配体：最新快照 JSON 优先，其次绑定装配体
            string assemblyPath = "";
            if (PartDrawingStatusPublisher.TryReadLatestParts(out string jsonAsm, out _, out _)
                && !string.IsNullOrWhiteSpace(jsonAsm))
            {
                assemblyPath = jsonAsm.Trim();
            }

            if (string.IsNullOrEmpty(assemblyPath))
            {
                assemblyPath = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            PartStatusProjectStore.ClearProject(assemblyPath);
            PartDrawingStatusPublisher.ClearLatest();
            WorkProjectContext.ClearBoundAssembly();
            return assemblyPath;
        }

        /// <summary>
        /// 与菜单「装配体批量检查展开」(asm2check) 同源：经 asm2do 打开 BOM 中各零件并执行
        /// <see cref="checkk_factor.RunWithStats"/>（按 body 板厚；使用钣金默认时校验该 body 的 SheetMetal 默认系数），
        /// 将 K 因子错误摘要写入 PartStatusInfo.CheckError（按零件路径匹配多行 BOM）。
        /// </summary>
        private static void ApplyKCheckErrorsFromAsm2Do(SldWorks swApp, ModelDoc2 assemblyModel, List<PartStatusInfo> partInfoList)
        {
            if (swApp == null || assemblyModel == null || partInfoList == null || partInfoList.Count == 0)
            {
                return;
            }

            foreach (PartStatusInfo p in partInfoList)
            {
                if (p != null)
                {
                    p.CheckError = string.Empty;
                }
            }

            string[]? processed = asm2do.run(
                swApp,
                assemblyModel,
                (partDoc, app) =>
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    if (partDoc == null || app == null)
                    {
                        return 0;
                    }

                    var sink = new List<string>();
                    checkk_factor.CheckResult checkResult = checkk_factor.RunWithStats(app, partDoc, sink);
                    string openedPath = partDoc.GetPathName()?.Trim() ?? string.Empty;
                    string keyOpened = NormalizePartPathKey(openedPath);

                    if (checkResult.ErrorCount <= 0 || string.IsNullOrEmpty(keyOpened))
                    {
                        return 0;
                    }

                    string errorText;
                    if (sink.Count > 0)
                    {
                        const int maxLines = 4;
                        errorText = string.Join("；", sink.Take(maxLines));
                        if (sink.Count > maxLines)
                        {
                            errorText += $"（共{sink.Count}条）";
                        }
                    }
                    else
                    {
                        errorText = $"K因子检查共{checkResult.ErrorCount}处错误";
                    }

                    foreach (PartStatusInfo row in partInfoList)
                    {
                        if (row == null || string.IsNullOrWhiteSpace(row.PartPath))
                        {
                            continue;
                        }

                        if (string.Equals(NormalizePartPathKey(row.PartPath), keyOpened, StringComparison.OrdinalIgnoreCase))
                        {
                            row.CheckError = errorText;
                        }
                    }

                    return 0;
                },
                null);

            if (processed == null)
            {
                Debug.WriteLine("PartDrawingStatusService.ApplyKCheckErrorsFromAsm2Do: asm2do 返回 null，跳过写入检查错误");
            }
        }

        private static string NormalizePartPathKey(string? path)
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
}
