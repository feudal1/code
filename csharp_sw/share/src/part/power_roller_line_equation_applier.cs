using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools;

/// <summary>
/// 动力滚筒线整体改方程式：固定梁、链条护板（11 齿规则）+ 拉杆方管
/// （拉杆总长 = 设计总长 − (离边 + 中心距 + 81.25) × 2，离边来自 11 齿计算）。
/// </summary>
public static class PowerRollerLineEquationApplier
{
    /// <summary>拉杆端部固定扣减量 (mm)，参与 (离边 + 中心距 + 此项) × 2。</summary>
    public const double PullRodEndMarginMm = 81.25;

    public sealed class PartRoleSpec
    {
        public string Role { get; set; } = "";
        public string Keyword { get; set; } = "";
        public bool UsesFixedBeamRules { get; set; }
    }

    public static readonly IReadOnlyList<PartRoleSpec> DefaultPartRoles = new[]
    {
        new PartRoleSpec { Role = "fixedBeam", Keyword = "固定梁", UsesFixedBeamRules = true },
        new PartRoleSpec { Role = "chainGuard", Keyword = "链条护板", UsesFixedBeamRules = true },
        new PartRoleSpec { Role = "pullRod", Keyword = "拉杆方管", UsesFixedBeamRules = false },
    };

    public sealed class PartApplyResult
    {
        public string Role { get; set; } = "";
        public string Keyword { get; set; } = "";
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string PartPath { get; set; } = "";
        public string PartName { get; set; } = "";
        public double? PullRodLengthMm { get; set; }
        public FixedBeamMountHole.CalcResult? FixedBeamCalc { get; set; }
        public List<FixedBeamEquationApplier.EquationUpdateRow> Updates { get; } = new();
    }

    public sealed class BatchApplyResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public double DesignLengthMm { get; set; }
        public double CenterDistanceMm { get; set; }
        public double PullRodEdgeDistanceMm { get; set; }
        public double PullRodEndMarginMm { get; set; }
        public double PullRodEndDeductionMm { get; set; }
        public double PullRodLengthMm { get; set; }
        public List<PartApplyResult> Parts { get; } = new();
    }

    /// <summary>拉杆两端合计扣减：(离边 + 中心距 + 端部余量) × 2。</summary>
    public static double ComputePullRodEndDeductionMm(
        double edgeDistanceMm,
        double centerDistanceMm,
        double endMarginMm = PullRodEndMarginMm)
    {
        return (edgeDistanceMm + centerDistanceMm + endMarginMm) * 2;
    }

    /// <summary>拉杆总长 = 设计总长 − (离边 + 中心距 + 81.25) × 2。</summary>
    public static double ComputePullRodLengthMm(
        double designLengthMm,
        double edgeDistanceMm,
        double centerDistanceMm,
        double endMarginMm = PullRodEndMarginMm)
    {
        return designLengthMm - ComputePullRodEndDeductionMm(edgeDistanceMm, centerDistanceMm, endMarginMm);
    }

    /// <summary>
    /// 从装配体 BOM 按名称关键字定位唯一 .sldprt 路径。
    /// </summary>
    public static bool TryResolvePartPathFromAssembly(
        SldWorks swApp,
        ModelDoc2 assemblyModel,
        string partKeyword,
        out string partPath,
        out string? error)
    {
        return FixedBeamEquationApplier.TryResolvePartPathFromAssembly(
            swApp,
            assemblyModel,
            partKeyword,
            out partPath,
            out error);
    }

    public static BatchApplyResult ApplyToAssembly(
        SldWorks swApp,
        ModelDoc2 assemblyModel,
        double designLengthMm,
        double centerDistanceMm,
        string toothKey = FixedBeamEquationApplier.DefaultToothKey,
        double pullRodEndMarginMm = PullRodEndMarginMm,
        IReadOnlyList<PartRoleSpec>? partRoles = null)
    {
        var result = new BatchApplyResult
        {
            DesignLengthMm = designLengthMm,
            CenterDistanceMm = centerDistanceMm,
            PullRodEndMarginMm = pullRodEndMarginMm,
            AssemblyPath = assemblyModel?.GetPathName()?.Trim() ?? "",
        };

        if (swApp == null || assemblyModel == null)
        {
            result.Message = "SolidWorks 或装配体无效";
            return result;
        }

        if (assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            result.Message = "目标文档不是装配体";
            return result;
        }

        if (!FixedBeamMountHole.TryCalculate(
                designLengthMm,
                centerDistanceMm,
                out IReadOnlyList<FixedBeamMountHole.CalcResult> calcs,
                out string? calcErr))
        {
            result.Message = calcErr ?? "固定梁长度计算失败，无法推导拉杆离边";
            return result;
        }

        string tooth = string.IsNullOrWhiteSpace(toothKey) ? FixedBeamEquationApplier.DefaultToothKey : toothKey.Trim();
        FixedBeamMountHole.CalcResult? beamCalc = calcs.FirstOrDefault(c =>
            string.Equals(c.ToothKey, tooth, StringComparison.OrdinalIgnoreCase));
        if (beamCalc == null)
        {
            result.Message = $"未找到齿型 {tooth} 的计算结果，无法推导拉杆总长";
            return result;
        }

        result.PullRodEdgeDistanceMm = beamCalc.Value.EdgeDistanceMm;
        result.PullRodEndDeductionMm = ComputePullRodEndDeductionMm(
            result.PullRodEdgeDistanceMm,
            centerDistanceMm,
            pullRodEndMarginMm);
        result.PullRodLengthMm = ComputePullRodLengthMm(
            designLengthMm,
            result.PullRodEdgeDistanceMm,
            centerDistanceMm,
            pullRodEndMarginMm);

        IReadOnlyList<PartRoleSpec> roles = partRoles ?? DefaultPartRoles;
        string? activeDocPath = (swApp.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim();

        foreach (PartRoleSpec spec in roles)
        {
            PartApplyResult partResult = new PartApplyResult
            {
                Role = spec.Role,
                Keyword = spec.Keyword,
            };

            if (!TryResolvePartPathFromAssembly(swApp, assemblyModel, spec.Keyword, out string partPath, out string? findErr))
            {
                partResult.Message = findErr ?? $"未找到「{spec.Keyword}」零件";
                result.Parts.Add(partResult);
                continue;
            }

            partResult.PartPath = partPath;
            partResult.PartName = Path.GetFileNameWithoutExtension(partPath);

            if (!TryOpenPartSilent(swApp, partPath, out ModelDoc2? partDoc, out string? openErr))
            {
                partResult.Message = openErr ?? "打开零件失败";
                result.Parts.Add(partResult);
                continue;
            }

            if (spec.UsesFixedBeamRules)
            {
                FixedBeamEquationApplier.ApplyResult apply = FixedBeamEquationApplier.ApplyToPart(
                    swApp,
                    partDoc!,
                    designLengthMm,
                    centerDistanceMm,
                    toothKey);
                partResult.Success = apply.Success;
                partResult.Message = apply.Message;
                partResult.PartPath = apply.PartPath;
                partResult.PartName = apply.PartName;
                partResult.FixedBeamCalc = apply.Calc;
                partResult.Updates.AddRange(apply.Updates);
            }
            else
            {
                PartApplyResult pullRod = ApplyPullRodLengthToPart(
                    swApp,
                    partDoc!,
                    result.PullRodLengthMm,
                    designLengthMm,
                    result.PullRodEdgeDistanceMm,
                    centerDistanceMm,
                    pullRodEndMarginMm);
                partResult.Success = pullRod.Success;
                partResult.Message = pullRod.Message;
                partResult.PullRodLengthMm = pullRod.PullRodLengthMm;
                partResult.Updates.AddRange(pullRod.Updates);
            }

            result.Parts.Add(partResult);
        }

        RestoreActiveDocument(swApp, activeDocPath);

        int okCount = result.Parts.Count(p => p.Success);
        int total = result.Parts.Count;
        result.Success = okCount == total && total > 0;

        if (total == 0)
        {
            result.Message = "未配置任何零件角色";
            return result;
        }

        string deductionFormula =
            $"({FormatMm(result.PullRodEdgeDistanceMm)}+{FormatMm(centerDistanceMm)}+{FormatMm(pullRodEndMarginMm)})×2="
            + FormatMm(result.PullRodEndDeductionMm);

        if (result.Success)
        {
            result.Message =
                $"动力滚筒线已更新 {okCount}/{total}：设计 {FormatMm(designLengthMm)} mm，中心距 {FormatMm(centerDistanceMm)} mm，"
                + $"拉杆总长 {FormatMm(result.PullRodLengthMm)} mm（−{deductionFormula}）";
            return result;
        }

        var failed = result.Parts.Where(p => !p.Success).Select(p => $"{p.Keyword}: {p.Message}");
        result.Message =
            $"部分失败（{okCount}/{total} 成功）："
            + string.Join("；", failed);
        return result;
    }

    public static PartApplyResult ApplyPullRodLengthToPart(
        SldWorks swApp,
        ModelDoc2 partDoc,
        double pullRodLengthMm,
        double designLengthMm,
        double edgeDistanceMm,
        double centerDistanceMm,
        double endMarginMm = PullRodEndMarginMm)
    {
        double endDeduction = ComputePullRodEndDeductionMm(edgeDistanceMm, centerDistanceMm, endMarginMm);
        var result = new PartApplyResult
        {
            Role = "pullRod",
            Keyword = "拉杆方管",
            PullRodLengthMm = pullRodLengthMm,
        };

        if (swApp == null || partDoc == null)
        {
            result.Message = "SolidWorks 或零件无效";
            return result;
        }

        if (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            result.Message = "目标文档不是零件";
            return result;
        }

        result.PartPath = partDoc.GetPathName()?.Trim() ?? "";
        result.PartName = Path.GetFileNameWithoutExtension(
            string.IsNullOrEmpty(result.PartPath) ? partDoc.GetTitle() ?? "" : result.PartPath);

        var entries = EquationModifier.CollectEquationSnapshots(swApp, new List<ModelDoc2> { partDoc });
        if (entries.Count == 0)
        {
            result.Message = "零件没有全局变量方程式（需含「拉杆总长」）";
            return result;
        }

        EquationSnapshotEntry? target = entries.FirstOrDefault(e =>
            (e.VariableName ?? "").IndexOf("拉杆总长", StringComparison.OrdinalIgnoreCase) >= 0);
        if (target == null)
        {
            result.Message = "未找到「拉杆总长」方程式；已有变量："
                + string.Join("、", entries.Select(e => e.VariableName).Where(v => !string.IsNullOrWhiteSpace(v)));
            return result;
        }

        string oldValue = target.ValueExpression ?? "";
        string newValue = FormatPullRodLength(pullRodLengthMm, oldValue);
        result.Updates.Add(new FixedBeamEquationApplier.EquationUpdateRow
        {
            Role = "pullRodLength",
            VariableName = target.VariableName ?? "",
            OldValue = oldValue,
            NewValue = newValue,
        });

        target.ValueExpression = newValue;
        string applyMessage = EquationModifier.ApplyEquationSnapshots(
            swApp,
            new List<EquationSnapshotEntry> { target });
        bool ok = applyMessage.IndexOf("失败 0 条", StringComparison.OrdinalIgnoreCase) >= 0
            && System.Text.RegularExpressions.Regex.IsMatch(applyMessage, @"成功\s+[1-9]\d*\s*条");

        foreach (FixedBeamEquationApplier.EquationUpdateRow row in result.Updates)
        {
            row.Applied = ok;
        }

        result.Success = ok;
        string deductionText =
            $"({FormatMm(edgeDistanceMm)}+{FormatMm(centerDistanceMm)}+{FormatMm(endMarginMm)})×2={FormatMm(endDeduction)}";
        result.Message = ok
            ? $"已更新 {result.PartName}：拉杆总长 {oldValue} → {newValue} mm（设计 {FormatMm(designLengthMm)} − {deductionText}）（{applyMessage}）"
            : applyMessage;
        return result;
    }

    private static bool TryOpenPartSilent(
        SldWorks swApp,
        string rawPath,
        out ModelDoc2? partDoc,
        out string? error)
    {
        partDoc = null;
        error = null;

        string path;
        try
        {
            path = Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception ex)
        {
            error = $"路径无效: {ex.Message}";
            return false;
        }

        if (!File.Exists(path))
        {
            error = $"文件不存在: {path}";
            return false;
        }

        if (!path.EndsWith(".SLDPRT", StringComparison.OrdinalIgnoreCase))
        {
            error = "仅支持 .sldprt 零件";
            return false;
        }

        try
        {
            partDoc = swApp.GetOpenDocumentByName(path) as ModelDoc2;
            if (partDoc == null)
            {
                int openErrors = 0;
                int openWarnings = 0;
                partDoc = swApp.OpenDoc6(
                    path,
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref openErrors,
                    ref openWarnings) as ModelDoc2;
            }

            if (partDoc == null)
            {
                error = $"无法打开零件: {Path.GetFileName(path)}";
                return false;
            }

            swApp.ActivateDoc3(partDoc.GetTitle(), true, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, 0);
            return true;
        }
        catch (Exception ex)
        {
            error = $"打开零件失败: {ex.Message}";
            return false;
        }
    }

    private static void RestoreActiveDocument(SldWorks swApp, string? previousPath)
    {
        if (swApp == null || string.IsNullOrWhiteSpace(previousPath))
        {
            return;
        }

        try
        {
            ModelDoc2? doc = swApp.GetOpenDocumentByName(previousPath) as ModelDoc2;
            if (doc != null)
            {
                swApp.ActivateDoc3(doc.GetTitle(), true, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, 0);
            }
        }
        catch
        {
            // 恢复失败不影响主流程
        }
    }

    private static string FormatPullRodLength(double value, string? referenceExpression)
    {
        string reference = (referenceExpression ?? "").Trim();
        if (reference.IndexOf('.') >= 0)
        {
            int dot = reference.IndexOf('.');
            int decimals = reference.Length - dot - 1;
            if (decimals < 1)
            {
                decimals = 1;
            }

            if (decimals > 4)
            {
                decimals = 4;
            }

            return value.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        if (Math.Abs(value - Math.Round(value)) < 1e-9)
        {
            return ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string FormatMm(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 1e-9)
        {
            return Math.Round(value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
