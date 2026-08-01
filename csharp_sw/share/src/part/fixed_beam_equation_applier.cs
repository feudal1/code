using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools;

/// <summary>
/// 固定梁零件应用：优先按尺寸名（总长、离边、孔数、中心距）写入；若无则回退全局变量方程式。
/// </summary>
public static class FixedBeamEquationApplier
{
    public const string DefaultPartKeyword = "固定梁";
    public const string DefaultToothKey = "11";

    /// <summary>默认同时匹配固定梁与链条护板（二者尺寸规则相同）。</summary>
    public static readonly string[] DefaultPartKeywords = { "固定梁", "链条护板" };

    /// <summary>前端识别此短语后打开 AI 尺寸映射。</summary>
    public const string NeedsDimensionMappingMarker = "缺少尺寸映射";

    private static readonly (string Key, string[] Keywords)[] Targets =
    {
        ("totalLength", new[] { "总长", "全长", "总长度" }),
        ("edgeDistance", new[] { "离边" }),
        ("holeCount", new[] { "孔数" }),
        ("centerDistance", new[] { "中心距" }),
    };

    /// <summary>
    /// 解析零件名过滤关键字：空 /「全部」→ 固定梁+链条护板（供下拉候选）；
    /// 显式「固定梁」或「链条护板」只匹配对应一类；支持逗号分隔。
    /// </summary>
    public static string[] ResolvePartKeywords(string? partKeyword)
    {
        string raw = (partKeyword ?? "").Trim();
        if (string.IsNullOrEmpty(raw)
            || string.Equals(raw, "*", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "全部", StringComparison.OrdinalIgnoreCase))
        {
            return DefaultPartKeywords.ToArray();
        }

        string[] parts = raw
            .Split(new[] { ',', '，', ';', '；', '|', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return parts.Length > 0 ? parts : DefaultPartKeywords.ToArray();
    }

    public static bool NameMatchesPartKeywords(string? nameOrPath, string? partKeyword)
    {
        return NameMatchesPartKeywords(nameOrPath, ResolvePartKeywords(partKeyword));
    }

    public static bool NameMatchesPartKeywords(string? nameOrPath, IReadOnlyList<string> keywords)
    {
        string text = nameOrPath ?? "";
        if (string.IsNullOrEmpty(text) || keywords == null || keywords.Count == 0)
        {
            return false;
        }

        foreach (string keyword in keywords)
        {
            if (!string.IsNullOrEmpty(keyword)
                && text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    public static string FormatPartKeywords(string? partKeyword)
    {
        return string.Join("/", ResolvePartKeywords(partKeyword));
    }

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
        /// <summary>尺寸名与方程式均未齐备，需前端打开 AI 映射。</summary>
        public bool NeedsDimensionMapping { get; set; }
        /// <summary>dimension / equation。</summary>
        public string ApplyMode { get; set; } = "";
    }

    private sealed class NamedDimension
    {
        public string Name { get; set; } = "";
        public string FullName { get; set; } = "";
        public Dimension Dim { get; set; } = null!;
        public int DimensionType { get; set; }
        public double ValueMm { get; set; }
        public bool IsCount => DimensionType == 13;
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

        string[] keywords = ResolvePartKeywords(partKeyword);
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
            if (NameMatchesPartKeywords(name, keywords) || NameMatchesPartKeywords(path, keywords))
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
    /// 从装配体 BOM 中按名称关键字定位唯一固定梁/链条护板零件路径（须 .sldprt）。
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
        string keywordLabel = FormatPartKeywords(partKeyword);

        if (hits.Count == 0)
        {
            error = $"装配体中未找到名称含「{keywordLabel}」的零件";
            return false;
        }

        if (hits.Count > 1)
        {
            error =
                $"找到 {hits.Count} 个名称含「{keywordLabel}」的零件，请指定 documentPath 或更精确的 keyword/partName："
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

        List<NamedDimension> dims = CollectNamedDimensions(partDoc);
        var equationEntries = EquationModifier.CollectEquationSnapshots(swApp, new List<ModelDoc2> { partDoc });

        double centerDistance = ResolveCenterDistanceMm(
            centerDistanceMm,
            dims,
            equationEntries);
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
        var numericValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["totalLength"] = calc.Value.ActualLengthMm,
            ["edgeDistance"] = calc.Value.EdgeDistanceMm,
            ["holeCount"] = FixedBeamMountHole.ComputeHoleCount(calc.Value.SegmentCount),
            ["centerDistance"] = centerDistance,
        };

        // 1) 优先按尺寸名写入（同名/同关键字多个尺寸一并改）
        if (TryResolveDimensionTargets(dims, out Dictionary<string, List<NamedDimension>> dimTargets, out _))
        {
            return ApplyByDimensions(partDoc, result, dimTargets, numericValues, calc.Value);
        }

        // 2) 回退：全局变量方程式（同名变量多个一并改）
        if (equationEntries.Count > 0
            && TryResolveEquationTargets(equationEntries, out Dictionary<string, List<EquationSnapshotEntry>> eqTargets, out _))
        {
            return ApplyByEquations(swApp, result, eqTargets, numericValues, calc.Value);
        }

        // 3) 两者都不齐 → 交给前端 AI 映射
        var missingLabels = Targets.Select(t => t.Keywords[0]).ToList();
        string dimNames = string.Join("、",
            dims.Select(d => d.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase));
        string eqNames = string.Join("、",
            equationEntries.Select(e => e.VariableName).Where(v => !string.IsNullOrWhiteSpace(v)));

        result.NeedsDimensionMapping = true;
        result.Message =
            $"{NeedsDimensionMappingMarker}：零件尺寸名或方程式需含 总长、离边、孔数、中心距。"
            + "请用 AI 尺寸映射选择后应用。"
            + (string.IsNullOrEmpty(dimNames) ? " 当前无可用尺寸名。" : $" 已有尺寸名：{dimNames}。")
            + (string.IsNullOrEmpty(eqNames) ? " 当前无全局变量方程式。" : $" 已有方程式：{eqNames}。")
            + $" 缺少：{string.Join("、", missingLabels)}。";
        return result;
    }

    private static ApplyResult ApplyByDimensions(
        ModelDoc2 partDoc,
        ApplyResult result,
        Dictionary<string, List<NamedDimension>> targets,
        Dictionary<string, double> numericValues,
        FixedBeamMountHole.CalcResult calc)
    {
        result.ApplyMode = "dimension";
        var failures = new List<string>();

        foreach ((string role, string[] _) in Targets)
        {
            List<NamedDimension> dimsForRole = targets[role];
            double newValue = numericValues[role];

            foreach (NamedDimension dim in dimsForRole)
            {
                string oldText = dim.IsCount
                    ? ((int)Math.Round(dim.ValueMm)).ToString(CultureInfo.InvariantCulture)
                    : FormatMm(dim.ValueMm);
                string newText = dim.IsCount
                    ? ((int)Math.Round(newValue)).ToString(CultureInfo.InvariantCulture)
                    : FormatMm(newValue);

                result.Updates.Add(new EquationUpdateRow
                {
                    Role = role,
                    VariableName = dim.FullName,
                    OldValue = oldText,
                    NewValue = newText,
                });

                double valueForSw = dim.IsCount ? newValue : newValue / 1000.0;
                int setCode = dim.Dim.SetSystemValue3(valueForSw, 0, null);
                EquationUpdateRow updateRow = result.Updates[result.Updates.Count - 1];
                if (setCode != 0)
                {
                    failures.Add($"{dim.FullName} 写入失败(码 {setCode})");
                    continue;
                }

                updateRow.Applied = true;
            }
        }

        bool ok = failures.Count == 0 && result.Updates.Count > 0 && result.Updates.All(u => u.Applied);
        if (ok)
        {
            partDoc.EditRebuild3();
        }

        result.Success = ok;
        result.Message = ok
            ? $"已按尺寸名更新 {result.PartName}：{calc.ToothLabel} {calc.Formula}，孔数 {FixedBeamMountHole.ComputeHoleCount(calc.SegmentCount)}，离边 {FormatMm(calc.EdgeDistanceMm)} mm（共 {result.Updates.Count} 个尺寸）"
            : "按尺寸名写入失败：" + string.Join("；", failures);
        return result;
    }

    private static ApplyResult ApplyByEquations(
        SldWorks swApp,
        ApplyResult result,
        Dictionary<string, List<EquationSnapshotEntry>> targets,
        Dictionary<string, double> numericValues,
        FixedBeamMountHole.CalcResult calc)
    {
        result.ApplyMode = "equation";
        var snapshots = new List<EquationSnapshotEntry>();
        foreach ((string role, string[] _) in Targets)
        {
            List<EquationSnapshotEntry> entriesForRole = targets[role];
            foreach (EquationSnapshotEntry entry in entriesForRole)
            {
                string oldValue = entry.ValueExpression ?? "";
                string newValue = FormatEquationValue(numericValues[role], oldValue);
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
        }

        string applyMessage = EquationModifier.ApplyEquationSnapshots(swApp, snapshots);
        bool ok = applyMessage.IndexOf("失败 0 条", StringComparison.OrdinalIgnoreCase) >= 0
            && System.Text.RegularExpressions.Regex.IsMatch(applyMessage, @"成功\s+[1-9]\d*\s*条");

        foreach (EquationUpdateRow row in result.Updates)
        {
            row.Applied = ok;
        }

        result.Success = ok;
        result.Message = ok
            ? $"已按方程式更新 {result.PartName}：{calc.ToothLabel} {calc.Formula}，孔数 {FixedBeamMountHole.ComputeHoleCount(calc.SegmentCount)}，离边 {FormatMm(calc.EdgeDistanceMm)} mm（{applyMessage}）"
            : applyMessage;
        return result;
    }

    private static double ResolveCenterDistanceMm(
        double? centerDistanceMm,
        List<NamedDimension> dims,
        IList<EquationSnapshotEntry> equationEntries)
    {
        if (centerDistanceMm.HasValue && centerDistanceMm.Value > 0)
        {
            return centerDistanceMm.Value;
        }

        if (TryFindDimension(dims, new[] { "中心距" }, out NamedDimension? centerDim)
            && centerDim != null
            && centerDim.ValueMm > 0)
        {
            return centerDim.ValueMm;
        }

        if (equationEntries.Count > 0
            && TryFindEquation(equationEntries, new[] { "中心距" }, out EquationSnapshotEntry? eq)
            && eq != null
            && TryReadNumericEquation(eq, out double fromEq)
            && fromEq > 0)
        {
            return fromEq;
        }

        return FixedBeamMountHole.DefaultCenterDistanceMm;
    }

    private static List<NamedDimension> CollectNamedDimensions(ModelDoc2 partDoc)
    {
        var list = new List<NamedDimension>();
        Feature? feat = partDoc.FirstFeature() as Feature;
        while (feat != null)
        {
            CollectDimensionsFromFeature(feat, list);
            feat = feat.GetNextFeature() as Feature;
        }

        return list;
    }

    private static void CollectDimensionsFromFeature(Feature feat, List<NamedDimension> list)
    {
        object? dispDimObj = feat.GetFirstDisplayDimension();
        while (dispDimObj != null)
        {
            DisplayDimension? dispDim = dispDimObj as DisplayDimension;
            if (dispDim != null)
            {
                Dimension? dim = dispDim.GetDimension() as Dimension;
                if (dim != null)
                {
                    string fullName = dim.FullName?.Trim() ?? "";
                    string name = dim.Name?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(fullName))
                    {
                        int dimType = dispDim.Type2;
                        double sys = dim.SystemValue;
                        double mm = dimType == 13 ? sys : sys * 1000.0;
                        list.Add(new NamedDimension
                        {
                            Name = name,
                            FullName = fullName,
                            Dim = dim,
                            DimensionType = dimType,
                            ValueMm = Math.Round(mm, 4),
                        });
                    }
                }
            }

            dispDimObj = feat.GetNextDisplayDimension(dispDim);
        }

        Feature? subFeat = feat.GetFirstSubFeature() as Feature;
        while (subFeat != null)
        {
            CollectDimensionsFromFeature(subFeat, list);
            subFeat = subFeat.GetNextSubFeature() as Feature;
        }
    }

    private static bool TryResolveDimensionTargets(
        IList<NamedDimension> dims,
        out Dictionary<string, List<NamedDimension>> targets,
        out string? error)
    {
        targets = new Dictionary<string, List<NamedDimension>>(StringComparer.OrdinalIgnoreCase);
        error = null;
        var missing = new List<string>();

        foreach ((string role, string[] keywords) in Targets)
        {
            List<NamedDimension> hits = FindAllDimensions(dims, keywords);
            if (hits.Count == 0)
            {
                missing.Add(string.Join("/", keywords));
                continue;
            }

            targets[role] = hits;
        }

        if (missing.Count > 0)
        {
            error = "缺少尺寸名：" + string.Join("、", missing);
            return false;
        }

        return true;
    }

    /// <summary>
    /// 查找匹配关键字的全部尺寸：优先同名精确匹配（多个「孔数」一并返回），否则返回名称包含关键字的全部命中。
    /// </summary>
    private static List<NamedDimension> FindAllDimensions(
        IList<NamedDimension> dims,
        string[] keywords)
    {
        foreach (string keyword in keywords)
        {
            var exact = dims
                .Where(d => string.Equals(d.Name?.Trim(), keyword, StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (exact.Count > 0)
            {
                return exact;
            }

            var contains = dims
                .Where(d => (d.Name ?? "").IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                .GroupBy(d => d.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (contains.Count > 0)
            {
                return contains;
            }
        }

        return new List<NamedDimension>();
    }

    private static bool TryFindDimension(
        IList<NamedDimension> dims,
        string[] keywords,
        out NamedDimension? found)
    {
        List<NamedDimension> hits = FindAllDimensions(dims, keywords);
        found = hits.Count > 0 ? hits[0] : null;
        return found != null;
    }

    private static bool TryResolveEquationTargets(
        IList<EquationSnapshotEntry> entries,
        out Dictionary<string, List<EquationSnapshotEntry>> targets,
        out string? error)
    {
        targets = new Dictionary<string, List<EquationSnapshotEntry>>(StringComparer.OrdinalIgnoreCase);
        error = null;
        var missing = new List<string>();

        foreach ((string role, string[] keywords) in Targets)
        {
            List<EquationSnapshotEntry> hits = FindAllEquations(entries, keywords);
            if (hits.Count == 0)
            {
                missing.Add(string.Join("/", keywords));
                continue;
            }

            targets[role] = hits;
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

    /// <summary>
    /// 查找匹配关键字的全部方程式变量：优先精确同名，否则名称包含关键字的全部命中。
    /// </summary>
    private static List<EquationSnapshotEntry> FindAllEquations(
        IList<EquationSnapshotEntry> entries,
        string[] keywords)
    {
        foreach (string keyword in keywords)
        {
            var exact = entries
                .Where(e => string.Equals(e.VariableName?.Trim(), keyword, StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => e.EquationIndex)
                .Select(g => g.First())
                .ToList();
            if (exact.Count > 0)
            {
                return exact;
            }

            var contains = entries
                .Where(e => (e.VariableName ?? "").IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                .GroupBy(e => e.EquationIndex)
                .Select(g => g.First())
                .ToList();
            if (contains.Count > 0)
            {
                return contains;
            }
        }

        return new List<EquationSnapshotEntry>();
    }

    private static bool TryFindEquation(
        IList<EquationSnapshotEntry> entries,
        string[] keywords,
        out EquationSnapshotEntry? found)
    {
        List<EquationSnapshotEntry> hits = FindAllEquations(entries, keywords);
        found = hits.Count > 0 ? hits[0] : null;
        return found != null;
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
