using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools;

/// <summary>
/// 链传动装配体方程式：电机垂直距、中心距。
/// 与固定梁不同，目标是 .sldasm 装配体而非 .sldprt 零件。
/// </summary>
public static class ChainTransmissionEquationApplier
{
    public const string DefaultAssemblyKeyword = "传动";

    private static readonly (string Key, string[] Keywords)[] EquationTargets =
    {
        ("motorVerticalDistance", new[] { "电机垂直距" }),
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
        public string AssemblyPath { get; set; } = "";
        public string AssemblyName { get; set; } = "";
        public double MotorVerticalDistanceMm { get; set; }
        public double CenterDistanceMm { get; set; }
        public List<EquationUpdateRow> Updates { get; } = new();
    }

    /// <summary>
    /// 从装配体 BOM 中按名称关键字定位唯一 .sldasm 路径。
    /// </summary>
    public static bool TryResolveAssemblyPathFromParent(
        SldWorks swApp,
        ModelDoc2 parentAssemblyModel,
        string assemblyKeyword,
        out string assemblyPath,
        out string? error)
    {
        assemblyPath = "";
        error = null;

        if (swApp == null || parentAssemblyModel == null)
        {
            error = "SolidWorks 或父装配体无效";
            return false;
        }

        if (parentAssemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            error = "父文档不是装配体";
            return false;
        }

        string keyword = string.IsNullOrWhiteSpace(assemblyKeyword)
            ? DefaultAssemblyKeyword
            : assemblyKeyword.Trim();

        var assy = (AssemblyDoc)parentAssemblyModel;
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
                || !path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase))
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

        hits = hits
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (hits.Count == 0)
        {
            error = $"装配体中未找到名称含「{keyword}」的子装配体";
            return false;
        }

        if (hits.Count > 1)
        {
            error =
                $"找到 {hits.Count} 个名称含「{keyword}」的子装配体，请指定 documentPath："
                + string.Join("；", hits.Select(Path.GetFileNameWithoutExtension));
            return false;
        }

        assemblyPath = hits[0];
        return true;
    }

    public static ApplyResult ApplyToAssembly(
        SldWorks swApp,
        ModelDoc2 assemblyDoc,
        double motorVerticalDistanceMm,
        double centerDistanceMm)
    {
        var result = new ApplyResult
        {
            MotorVerticalDistanceMm = motorVerticalDistanceMm,
            CenterDistanceMm = centerDistanceMm,
        };

        if (swApp == null || assemblyDoc == null)
        {
            result.Message = "SolidWorks 或装配体无效";
            return result;
        }

        if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            result.Message = "目标文档不是装配体";
            return result;
        }

        result.AssemblyPath = assemblyDoc.GetPathName()?.Trim() ?? "";
        result.AssemblyName = Path.GetFileNameWithoutExtension(
            string.IsNullOrEmpty(result.AssemblyPath)
                ? assemblyDoc.GetTitle() ?? ""
                : result.AssemblyPath);

        var entries = EquationModifier.CollectEquationSnapshots(
            swApp,
            new List<ModelDoc2> { assemblyDoc });

        if (entries.Count == 0)
        {
            result.Message = "装配体没有全局变量方程式（需含 电机垂直距、中心距）";
            return result;
        }

        if (!TryResolveEquationTargets(entries, out var targets, out string? resolveErr))
        {
            result.Message = resolveErr ?? "未能定位链传动方程式";
            return result;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["motorVerticalDistance"] = FormatEquationValue(
                motorVerticalDistanceMm,
                targets["motorVerticalDistance"].ValueExpression),
            ["centerDistance"] = FormatEquationValue(
                centerDistanceMm,
                targets["centerDistance"].ValueExpression),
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
        result.Message = ok
            ? $"已更新 {result.AssemblyName}：电机垂直距 {FormatMm(motorVerticalDistanceMm)} mm，中心距 {FormatMm(centerDistanceMm)} mm（{applyMessage}）"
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
