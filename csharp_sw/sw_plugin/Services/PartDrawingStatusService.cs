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
            bool skipConfigWrite = false)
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
                if (!RefreshPlanProgressStore.TryStart(assemblyPath, new List<string>()))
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
                    RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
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
                RefreshPlanProgressStore.SetStageDone("采集BOM");
                RefreshPlanProgressStore.SetParts(partInfoList);
                RefreshPlanProgressStore.SetStageRunning("扫描磁盘出图");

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
                RefreshPlanProgressStore.SetStageDone("扫描磁盘出图");
                RefreshPlanProgressStore.SetStageRunning("同步流程与快照");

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
                RefreshPlanProgressStore.SetStageDone("同步流程与快照");
                RefreshPlanProgressStore.SetStageRunning("预热索引");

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
                RefreshPlanProgressStore.SetStageDone("预热索引");
                RefreshPlanProgressStore.SetStageRunning("记录首次刷新");

                var recordRefreshSw = Stopwatch.StartNew();
                AssemblyRefreshRecordRecorder.TryRecordFirstRefresh(swApp, assemblyModel, assemblyPath);
                recordRefreshSw.Stop();
                PerfTimingLog.WriteRow(
                    "refresh_record_first_refresh",
                    totalMs: recordRefreshSw.ElapsedMilliseconds);
                runtimeTimings.Add(new RefreshTimingRow
                {
                    Stage = "refresh_record_first_refresh",
                    Ms = recordRefreshSw.ElapsedMilliseconds,
                });
                RefreshPlanProgressStore.SetStageDone("记录首次刷新");

                if (generateThumbnails)
                {
                    RefreshPlanProgressStore.SetStageRunning("补全缺失缩略图");
                    var thumbSw = Stopwatch.StartNew();
                    int thumbsGenerated = 0;
                    try
                    {
                        thumbsGenerated = PartDrawingDimensionRecorder.EnsureMissingThumbnails(
                            swApp,
                            partInfoList.Select(p => (p.PartPath, p.PartName, p.PartType)),
                            assemblyPath,
                            assemblyModel,
                            CommandCancelManager.ThrowIfCancellationRequested);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception thumbEx)
                    {
                        Debug.WriteLine($"PartDrawingStatusService: 缺失缩略图补全未完全执行: {thumbEx.Message}");
                    }

                    thumbSw.Stop();
                    PerfTimingLog.WriteRow(
                        "refresh_missing_thumbnails",
                        totalMs: thumbSw.ElapsedMilliseconds,
                        queueCount: partInfoList.Count,
                        note: $"generated={thumbsGenerated}");
                    runtimeTimings.Add(new RefreshTimingRow
                    {
                        Stage = "refresh_missing_thumbnails",
                        Ms = thumbSw.ElapsedMilliseconds,
                        QueueCount = partInfoList.Count,
                        Note = $"generated={thumbsGenerated}",
                    });
                    RefreshPlanProgressStore.SetStageDone("补全缺失缩略图", $"generated={thumbsGenerated}");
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
                    RefreshPlanProgressStore.SetStageDone("补全缺失缩略图", "已跳过");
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
                RefreshPlanProgressStore.Finish(true, "刷新完成");
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
            catch (OperationCanceledException)
            {
                outcome.ErrorMessage = "任务已中止";
                refreshSessionSw.Stop();
                PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds, note: "cancelled");
                RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusService.RefreshFromAssemblyModel: {ex}");
                outcome.ErrorMessage = $"采集或合并失败: {ex.Message}";
                refreshSessionSw.Stop();
                PerfTimingLog.EndSession("refresh_part_drawing_status", refreshSessionSw.ElapsedMilliseconds, note: ex.Message);
                RefreshPlanProgressStore.Finish(false, outcome.ErrorMessage);
                PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(swApp, assemblyModel);
                return outcome;
            }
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
