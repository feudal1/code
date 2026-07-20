using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools;

/// <summary>
/// 固定梁零件方程式：总长、离边、孔数、中心距（默认 11 齿计算规则）。
/// </summary>
public static class FixedBeamEquationApplier
{
    public const string DefaultPartKeyword = "固定梁";
    public const string DefaultToothKey = "11";

    private static readonly (string Key, string[] Keywords)[] EquationTargets =
    {
        ("totalLength", new[] { "总长", "全长", "总长度" }),
        ("edgeDistance", new[] { "离边" }),
        ("holeCount", new[] { "孔数" }),
        ("centerDistance", new[] { "中心距" }),
    };

    public sealed class EquationUpdateRow
    {
        public string Role { get; set; } = "";
        public string VariableName { get; set; } = "";
        public string OldValue { get; set; } = "";
        public string NewValue { get; set; } = "";
        public bool Applied { get; set; }
    }

    public sealed class ApplyResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string PartPath { get; set; } = "";
        public string PartName { get; set; } = "";
        public double DesignLengthMm { get; set; }
        public double CenterDistanceMm { get; set; }
        public FixedBeamMountHole.CalcResult? Calc { get; set; }
        public List<EquationUpdateRow> Updates { get; } = new();
    }

    /// <summary>
    /// 从装配体 BOM 中按名称关键字列出所有匹配的 .sldprt 路径（去重排序）。
    /// </summary>
    public static List<string> ListCandidatePartPathsFromAssembly(
        SldWorks swApp,
        ModelDoc2 assemblyModel,
        string partKeyword)
    {
        var result = new List<string>();
        if (swApp == null || assemblyModel == null)
        {
            return result;
        }

        string keyword = string.IsNullOrWhiteSpace(partKeyword) ? DefaultPartKeyword : partKeyword.Trim();
        var assy = (AssemblyDoc)assemblyModel;
        object[] comps = (object[])assy.GetComponents(false) ?? Array.Empty<object>();
        var hits = new List<string>();

        foreach (object obj in comps)
        {
            if (obj is not Component2 comp)
            {
                continue;
            }

            string path = comp.GetPathName() ?? "";
            if (string.IsNullOrEmpty(path)
                || !path.EndsWith(".SLDPRT", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = comp.Name2 ?? Path.GetFileNameWithoutExtension(path);
            if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
                || path.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                hits.Add(path);
            }
        }

        return hits
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 从装配体 BOM 中按名称关键字定位唯一固定梁零件路径（须 .sldprt）。
    /// </summary>
    public static bool TryResolvePartPathFromAssembly(
        SldWorks swApp,
        ModelDoc2 assemblyModel,
        string partKeyword,
        out string partPath,
        out string? error)
    {
        partPath = "";
        error = null;

        if (swApp == null || assemblyModel == null)
        {
            error = "SolidWorks 或装配体无效";
            return false;
        }

        List<string> hits = ListCandidatePartPathsFromAssembly(swApp, assemblyModel, partKeyword);
        string keyword = string.IsNullOrWhiteSpace(partKeyword) ? DefaultPartKeyword : partKeyword.Trim();

        if (hits.Count == 0)
        {
            error = $"装配体中未找到名称含「{keyword}」的零件";
            return false;
        }

        if (hits.Count > 1)
        {
            error =
                $"找到 {hits.Count} 个名称含「{keyword}」的零件，请指定 documentPath 或更精确的 keyword/partName："
                + string.Join("；", hits.Select(Path.GetFileNameWithoutExtension));
            return false;
        }

        partPath = hits[0];
        return true;
    }

    public static ApplyResult ApplyToPart(
        SldWorks swApp,
        ModelDoc2 partDoc,
        double designLengthMm,
        double? centerDistanceMm,
        string toothKey = DefaultToothKey)
    {
        var result = new ApplyResult { DesignLengthMm = designLengthMm };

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
            result.Message = "零件没有全局变量方程式（需含 总长、离边、孔数、中心距）";
            return result;
        }

        if (!TryResolveEquationTargets(entries, out var targets, out string? resolveErr))
        {
            result.Message = resolveErr ?? "未能定位固定梁方程式";
            return result;
        }

        double centerDistance;
        if (centerDistanceMm.HasValue)
        {
            centerDistance = centerDistanceMm.Value;
        }
        else if (TryReadNumericEquation(targets["centerDistance"], out double fromEq))
        {
            centerDistance = fromEq;
        }
        else
        {
            centerDistance = FixedBeamMountHole.DefaultCenterDistanceMm;
        }

        result.CenterDistanceMm = centerDistance;

        if (!FixedBeamMountHole.TryCalculate(
                designLengthMm,
                centerDistance,
                out IReadOnlyList<FixedBeamMountHole.CalcResult> calcs,
                out string? calcErr))
        {
            result.Message = calcErr ?? "固定梁长度计算失败";
            return result;
        }

        string tooth = string.IsNullOrWhiteSpace(toothKey) ? DefaultToothKey : toothKey.Trim();
        FixedBeamMountHole.CalcResult? calc = calcs.FirstOrDefault(c =>
            string.Equals(c.ToothKey, tooth, StringComparison.OrdinalIgnoreCase));
        if (calc == null)
        {
            result.Message = $"未找到齿型 {tooth} 的计算结果";
            return result;
        }

        result.Calc = calc;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["totalLength"] = FormatEquationValue(calc.Value.ActualLengthMm, targets["totalLength"].ValueExpression),
            ["edgeDistance"] = FormatEquationValue(calc.Value.EdgeDistanceMm, targets["edgeDistance"].ValueExpression),
            ["holeCount"] = FormatEquationValue(
                FixedBeamMountHole.ComputeHoleCount(calc.Value.SegmentCount),
                targets["holeCount"].ValueExpression),
            ["centerDistance"] = FormatEquationValue(centerDistance, targets["centerDistance"].ValueExpression),
        };

        var snapshots = new List<EquationSnapshotEntry>();
        foreach ((string role, string[] _) in EquationTargets)
        {
            EquationSnapshotEntry entry = targets[role];
            string oldValue = entry.ValueExpression ?? "";
            string newValue = values[role];
            result.Updates.Add(new EquationUpdateRow
            {
                Role = role,
                VariableName = entry.VariableName ?? "",
                OldValue = oldValue,
                NewValue = newValue,
            });

            snapshots.Add(new EquationSnapshotEntry
            {
                PartStorageKey = entry.PartStorageKey,
                PartDisplayLabel = entry.PartDisplayLabel,
                EquationIndex = entry.EquationIndex,
                VariableName = entry.VariableName,
                ValueExpression = newValue,
            });
        }

        string applyMessage = EquationModifier.ApplyEquationSnapshots(swApp, snapshots);
        bool ok = applyMessage.IndexOf("失败 0 条", StringComparison.OrdinalIgnoreCase) >= 0
            && System.Text.RegularExpressions.Regex.IsMatch(applyMessage, @"成功\s+[1-9]\d*\s*条");

        foreach (EquationUpdateRow row in result.Updates)
        {
            row.Applied = ok;
        }

        result.Success = ok;
        FixedBeamMountHole.CalcResult c = calc.Value;
        result.Message = ok
            ? $"已更新 {result.PartName}：11齿 {c.Formula}，孔数 {FixedBeamMountHole.ComputeHoleCount(c.SegmentCount)}，离边 {FormatMm(c.EdgeDistanceMm)} mm（{applyMessage}）"
            : applyMessage;

        return result;
    }

    private static bool TryResolveEquationTargets(
        IList<EquationSnapshotEntry> entries,
        out Dictionary<string, EquationSnapshotEntry> targets,
        out string? error)
    {
        targets = new Dictionary<string, EquationSnapshotEntry>(StringComparer.OrdinalIgnoreCase);
        error = null;
        var missing = new List<string>();

        foreach ((string role, string[] keywords) in EquationTargets)
        {
            if (!TryFindEquation(entries, keywords, out EquationSnapshotEntry? hit))
            {
                missing.Add(string.Join("/", keywords));
                continue;
            }

            targets[role] = hit!;
        }

        if (missing.Count > 0)
        {
            error = "缺少方程式变量：" + string.Join("、", missing)
                + "。已有变量："
                + string.Join("、", entries.Select(e => e.VariableName).Where(v => !string.IsNullOrWhiteSpace(v)));
            return false;
        }

        return true;
    }

    private static bool TryFindEquation(
        IList<EquationSnapshotEntry> entries,
        string[] keywords,
        out EquationSnapshotEntry? found)
    {
        found = null;
        foreach (string keyword in keywords)
        {
            var hits = entries
                .Where(e => (e.VariableName ?? "").IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (hits.Count == 1)
            {
                found = hits[0];
                return true;
            }

            if (hits.Count > 1)
            {
                var exact = hits.FirstOrDefault(e =>
                    string.Equals(e.VariableName?.Trim(), keyword, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    found = exact;
                    return true;
                }

                found = hits.OrderBy(h => (h.VariableName ?? "").Length).First();
                return true;
            }
        }

        return false;
    }

    private static bool TryReadNumericEquation(EquationSnapshotEntry entry, out double value)
    {
        value = 0;
        string raw = (entry.ValueExpression ?? "").Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private static string FormatEquationValue(double value, string? referenceExpression)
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
