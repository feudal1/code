using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 按拟用面预览解析出的映射，真正补上配合（如给 11齿26节-22 补 重合）。
    /// 类型/对齐/反转沿用源配合；建完重建并保存装配体。
    /// </summary>
    public static class AddPlannedMateService
    {
        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string AddedMateName { get; set; } = "";
            public List<string> MateResults { get; set; } = new List<string>();
            public List<string> PlanLines { get; set; } = new List<string>();
        }

        public static Result Add(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            IReadOnlyList<string> mateNames,
            IReadOnlyDictionary<string, string>? replacements)
        {
            var result = new Result();
            if (!VisualizeMateFacesService.TryResolvePlannedMates(
                    swApp, assemblyModel, mateNames, replacements, result.PlanLines,
                    out List<VisualizeMateFacesService.PlannedMateGroup> groups, out string error))
            {
                result.Message = error;
                return result;
            }

            if (assemblyModel is not AssemblyDoc asmDoc)
            {
                result.Message = "请先打开装配体";
                return result;
            }

            SelectionMgr? selMgr = null;
            try { selMgr = assemblyModel.SelectionManager as SelectionMgr; } catch { selMgr = null; }
            if (selMgr == null)
            {
                result.Message = "无 SelectionMgr";
                return result;
            }

            foreach (var group in groups)
            {
                if (group.Entities.Count < 2)
                {
                    result.MateResults.Add($"SKIP {group.MateName}: 实体不足 2 个");
                    continue;
                }

                assemblyModel.ClearSelection2(true);
                bool selectedAll = true;
                string failMsg = "";
                int mark = 1;
                var names = new List<string>();
                foreach ((Component2 comp, object reference, int _) in group.Entities)
                {
                    SelectData? selData = null;
                    try
                    {
                        selData = selMgr.CreateSelectData();
                        selData.Mark = mark;
                    }
                    catch { selData = null; }

                    bool selected;
                    try
                    {
                        selected = ((Entity)reference).Select4(mark > 1, selData);
                    }
                    catch (Exception ex)
                    {
                        selected = false;
                        failMsg = $"Select4 异常：{ex.Message}";
                    }

                    if (!selected)
                    {
                        selectedAll = false;
                        failMsg = string.IsNullOrEmpty(failMsg)
                            ? $"未选中 {ShortName(comp)} 上的拟用实体"
                            : failMsg;
                        break;
                    }

                    names.Add(ShortName(comp));
                    mark++;
                }

                if (!selectedAll)
                {
                    assemblyModel.ClearSelection2(true);
                    result.MateResults.Add($"FAIL {group.MateName}: {failMsg}");
                    continue;
                }

                Feature? mateFeat = null;
                int mateErr = 0;
                try
                {
                    mateFeat = asmDoc.AddMate5(
                        group.MateType,
                        group.Alignment,
                        group.Flipped,
                        0,
                        0,
                        0,
                        0,
                        0,
                        0,
                        0,
                        0,
                        false,
                        false,
                        0,
                        out mateErr) as Feature;
                }
                catch (Exception ex)
                {
                    result.MateResults.Add($"FAIL {group.MateName}: AddMate5 异常 {ex.Message}");
                    assemblyModel.ClearSelection2(true);
                    continue;
                }

                assemblyModel.ClearSelection2(true);
                if (mateFeat == null)
                {
                    result.MateResults.Add($"FAIL {group.MateName}: AddMate5 失败 ErrorStatus={mateErr}");
                    continue;
                }

                string addedName = "";
                try { addedName = mateFeat.Name?.Trim() ?? ""; } catch { addedName = ""; }
                result.AddedMateName = addedName;
                result.MateResults.Add($"OK {group.MateName} → {addedName}（{string.Join(" + ", names)}）");
            }

            try { assemblyModel.EditRebuild3(); } catch { }
            try
            {
                int errors = 0;
                int warnings = 0;
                assemblyModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            }
            catch { }

            int okCount = result.MateResults.Count(m => m.StartsWith("OK", StringComparison.Ordinal));
            result.Success = okCount > 0;
            result.Message = (okCount > 0
                    ? $"已补配合 {okCount} 条（{string.Join("；", result.MateResults)}），已重建保存"
                    : $"补配合失败（{string.Join("；", result.MateResults)}）")
                + (result.PlanLines.Count > 0 ? $"；映射：{string.Join("；", result.PlanLines.Take(4))}" : "");
            return result;
        }

        private static string ShortName(Component2 comp)
        {
            string n = comp.Name2?.Trim() ?? "";
            int slash = n.LastIndexOf('/');
            return slash >= 0 && slash < n.Length - 1 ? n.Substring(slash + 1) : n;
        }
    }
}
