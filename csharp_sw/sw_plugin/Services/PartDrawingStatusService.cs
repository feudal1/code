using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        /// </summary>
        public static PartDrawingRefreshOutcome RefreshFromAssemblyModel(SldWorks swApp, ModelDoc2 assemblyModel)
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

            try
            {
                List<TaskPaneBomPartRow>? rows =
                    asm2bom.CollectPartRowsForTaskPaneAsync(swApp, assemblyModel).GetAwaiter().GetResult();
                if (rows == null)
                {
                    outcome.ErrorMessage = "采集 BOM 失败（返回为空）";
                    return outcome;
                }

                var partInfoList = new List<PartStatusInfo>(rows.Count);

                foreach (TaskPaneBomPartRow r in rows)
                {
                    partInfoList.Add(
                        new PartStatusInfo(
                            r.PartName ?? string.Empty,
                            r.PartType ?? string.Empty,
                            r.Dimension ?? string.Empty,
                            r.IsDrawn ?? "未出图",
                            r.Quantity ?? string.Empty,
                            r.PartPath ?? string.Empty));
                }

                // 刷新仅信任本次 BOM 采集 + 下方磁盘校验（工程图/STEP 等），不再合并项目库或旧的 assistant JSON，
                // 避免删图后仍被历史「已出图」抬回。
                string? asmDirForDwg = Path.GetDirectoryName(assemblyPath);
                if (string.IsNullOrWhiteSpace(asmDirForDwg))
                {
                    asmDirForDwg = null;
                }

                PartDrawingStatusSanitizer.ClampDrawnWhenSiblingEngineeringDrawingMissing(partInfoList, asmDirForDwg, swApp);
                string workflowSummary = WorkflowProgressSync.RunAfterBomMerge(assemblyPath, partInfoList);

                PartStatusProjectStore.SaveSnapshot(assemblyPath, partInfoList);
                PartDrawingStatusPublisher.WriteLatest(assemblyPath, partInfoList);

                outcome.Ok = true;
                outcome.AssemblyPath = assemblyPath;
                outcome.Parts = partInfoList;
                outcome.WorkflowSummary = workflowSummary ?? string.Empty;
                return outcome;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusService.RefreshFromAssemblyModel: {ex}");
                outcome.ErrorMessage = $"采集或合并失败: {ex.Message}";
                return outcome;
            }
        }

    }
}
