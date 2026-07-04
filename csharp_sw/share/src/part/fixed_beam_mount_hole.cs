using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace tools;

/// <summary>
/// 固定梁长度：节距 = 中心距，实际长度 = n×中心距 + 调整量（在齿型对应范围内）；离边距离 = 调整量 ÷ 2。
/// </summary>
public static class FixedBeamMountHole
{
    public const double DefaultCenterDistanceMm = 95.0;

    /// <summary>默认中心距（节距），与 <see cref="DefaultCenterDistanceMm"/> 相同。</summary>
    public const double PitchSpacingMm = DefaultCenterDistanceMm;

    public const string Description =
        "固定梁：节距 = 中心距（默认 95 mm，可传 centerDistanceMm），实际长度 = n×中心距 + 调整量，离边距离 = 调整量 ÷ 2。"
        + "11 齿调整量 65–中心距；14 齿 75–中心距（如中心距 120 → 11 齿 65–120、14 齿 75–120）。"
        + "设计长与最近 n×中心距 之差若小于最小调整量，在「上抬 n×中心距+最小调整」与「下取 (n-1)×中心距+最大调整」中取更接近设计值；"
        + "若差值大于最大调整量则取 n×中心距+最大调整；否则取 n×中心距+差值。";

    private static readonly (string Key, string Label, double MinAdjustmentMm)[] ProfileDefs =
    {
        ("11", "11齿", 65),
        ("14", "14齿", 75),
    };

    public readonly struct ToothProfile
    {
        public ToothProfile(string key, string label, double minAdjustmentMm, double maxAdjustmentMm)
        {
            Key = key;
            Label = label;
            MinAdjustmentMm = minAdjustmentMm;
            MaxAdjustmentMm = maxAdjustmentMm;
        }

        public string Key { get; }
        public string Label { get; }
        public double MinAdjustmentMm { get; }
        public double MaxAdjustmentMm { get; }
    }

    public readonly struct CalcResult
    {
        public CalcResult(
            string toothKey,
            string toothLabel,
            double minAdjustmentMm,
            double maxAdjustmentMm,
            string adjustmentRangeText,
            double designRangeMinMm,
            double designRangeMaxMm,
            string designRangeText,
            int segmentCount,
            double adjustmentMm,
            double actualLengthMm,
            double edgeDistanceMm,
            string formula,
            double deltaFromDesignMm,
            string reason)
        {
            ToothKey = toothKey;
            ToothLabel = toothLabel;
            MinAdjustmentMm = minAdjustmentMm;
            MaxAdjustmentMm = maxAdjustmentMm;
            AdjustmentRangeText = adjustmentRangeText;
            DesignRangeMinMm = designRangeMinMm;
            DesignRangeMaxMm = designRangeMaxMm;
            DesignRangeText = designRangeText;
            SegmentCount = segmentCount;
            AdjustmentMm = adjustmentMm;
            ActualLengthMm = actualLengthMm;
            EdgeDistanceMm = edgeDistanceMm;
            Formula = formula;
            DeltaFromDesignMm = deltaFromDesignMm;
            Reason = reason;
        }

        public string ToothKey { get; }
        public string ToothLabel { get; }
        public double MinAdjustmentMm { get; }
        public double MaxAdjustmentMm { get; }
        /// <summary>齿型调整量范围文本，如 65–120。</summary>
        public string AdjustmentRangeText { get; }
        /// <summary>当前段数 n 下，设计长度可直接取 diff 的范围下限 (n×中心距+最小调整)。</summary>
        public double DesignRangeMinMm { get; }
        /// <summary>当前段数 n 下，设计长度可直接取 diff 的范围上限 (n×中心距+最大调整)。</summary>
        public double DesignRangeMaxMm { get; }
        /// <summary>本段设计范围文本，如 2705–2760。</summary>
        public string DesignRangeText { get; }
        /// <summary>公式中 n×中心距 的 n（段数）。</summary>
        public int SegmentCount { get; }
        public double AdjustmentMm { get; }
        public double ActualLengthMm { get; }
        /// <summary>离边距离 (mm) = 调整量 ÷ 2。</summary>
        public double EdgeDistanceMm { get; }
        public string Formula { get; }
        public double DeltaFromDesignMm { get; }
        public string Reason { get; }
    }

    /// <summary>默认中心距 95 mm 下的齿型范围（11 齿 65–95、14 齿 75–95）。</summary>
    public static IReadOnlyList<ToothProfile> Profiles { get; } =
        GetProfiles(DefaultCenterDistanceMm);

    public static IReadOnlyList<ToothProfile> GetProfiles(double centerDistanceMm)
    {
        return ProfileDefs
            .Select(d => new ToothProfile(d.Key, d.Label, d.MinAdjustmentMm, centerDistanceMm))
            .ToArray();
    }

    public static bool TryCalculate(double designLengthMm, out IReadOnlyList<CalcResult> results, out string? error)
    {
        return TryCalculate(designLengthMm, DefaultCenterDistanceMm, out results, out error);
    }

    public static bool TryCalculate(
        double designLengthMm,
        double centerDistanceMm,
        out IReadOnlyList<CalcResult> results,
        out string? error)
    {
        results = Array.Empty<CalcResult>();
        error = null;

        if (double.IsNaN(designLengthMm) || double.IsInfinity(designLengthMm))
        {
            error = "designLengthMm 无效";
            return false;
        }

        if (designLengthMm <= 0)
        {
            error = "designLengthMm 须大于 0";
            return false;
        }

        if (double.IsNaN(centerDistanceMm) || double.IsInfinity(centerDistanceMm) || centerDistanceMm <= 0)
        {
            error = "centerDistanceMm 须大于 0";
            return false;
        }

        double minRequiredCenterDistance = ProfileDefs.Max(d => d.MinAdjustmentMm);
        if (centerDistanceMm + 1e-9 < minRequiredCenterDistance)
        {
            error =
                $"centerDistanceMm 须 >= {FormatMm(minRequiredCenterDistance)} mm（14 齿最小调整量 75 mm）";
            return false;
        }

        var list = new List<CalcResult>(ProfileDefs.Length);
        foreach ((string key, string label, double minAdjustmentMm) in ProfileDefs)
        {
            var profile = new ToothProfile(key, label, minAdjustmentMm, centerDistanceMm);
            list.Add(CalculateForProfile(designLengthMm, centerDistanceMm, profile));
        }

        results = list;
        return true;
    }

    private static CalcResult CalculateForProfile(
        double designLengthMm,
        double centerDistanceMm,
        ToothProfile profile)
    {
        string pitchText = FormatMm(centerDistanceMm);
        int floorSegmentCount = (int)Math.Floor(designLengthMm / centerDistanceMm);
        if (floorSegmentCount < 1)
        {
            floorSegmentCount = 1;
        }

        double baseMm = floorSegmentCount * centerDistanceMm;
        double diff = designLengthMm - baseMm;

        int segmentCount;
        double adjustmentMm;
        string reason;

        if (diff >= profile.MinAdjustmentMm - 1e-9 && diff <= profile.MaxAdjustmentMm + 1e-9)
        {
            segmentCount = floorSegmentCount;
            adjustmentMm = diff;
            reason =
                $"差值 {FormatMm(diff)} mm 在 {profile.Label} 调整范围 {FormatMm(profile.MinAdjustmentMm)}–{FormatMm(profile.MaxAdjustmentMm)} mm 内";
        }
        else if (diff < profile.MinAdjustmentMm - 1e-9)
        {
            double candidateUp = baseMm + profile.MinAdjustmentMm;
            double candidateDown = floorSegmentCount > 1
                ? (floorSegmentCount - 1) * centerDistanceMm + profile.MaxAdjustmentMm
                : double.NaN;

            if (double.IsNaN(candidateDown)
                || Math.Abs(designLengthMm - candidateUp) <= Math.Abs(designLengthMm - candidateDown) + 1e-9)
            {
                segmentCount = floorSegmentCount;
                adjustmentMm = profile.MinAdjustmentMm;
                reason =
                    $"差值 {FormatMm(diff)} mm 小于 {profile.Label} 最小调整 {FormatMm(profile.MinAdjustmentMm)} mm，取 n×{pitchText}+最小调整";
            }
            else
            {
                segmentCount = floorSegmentCount - 1;
                adjustmentMm = profile.MaxAdjustmentMm;
                reason =
                    $"差值 {FormatMm(diff)} mm 小于 {profile.Label} 最小调整 {FormatMm(profile.MinAdjustmentMm)} mm，取 (n-1)×{pitchText}+最大调整";
            }
        }
        else
        {
            segmentCount = floorSegmentCount;
            adjustmentMm = profile.MaxAdjustmentMm;
            reason =
                $"差值 {FormatMm(diff)} mm 大于 {profile.Label} 最大调整 {FormatMm(profile.MaxAdjustmentMm)} mm，取 n×{pitchText}+最大调整";
        }

        double actualLengthMm = segmentCount * centerDistanceMm + adjustmentMm;
        double edgeDistanceMm = adjustmentMm / 2.0;
        string formula = BuildFormula(centerDistanceMm, segmentCount, adjustmentMm, actualLengthMm);
        double deltaFromDesign = actualLengthMm - designLengthMm;
        string adjustmentRangeText = BuildRangeText(profile.MinAdjustmentMm, profile.MaxAdjustmentMm);
        double designRangeMinMm = segmentCount * centerDistanceMm + profile.MinAdjustmentMm;
        double designRangeMaxMm = segmentCount * centerDistanceMm + profile.MaxAdjustmentMm;
        string designRangeText = BuildRangeText(designRangeMinMm, designRangeMaxMm);

        return new CalcResult(
            profile.Key,
            profile.Label,
            profile.MinAdjustmentMm,
            profile.MaxAdjustmentMm,
            adjustmentRangeText,
            designRangeMinMm,
            designRangeMaxMm,
            designRangeText,
            segmentCount,
            adjustmentMm,
            actualLengthMm,
            edgeDistanceMm,
            formula,
            deltaFromDesign,
            reason);
    }

    public static string BuildAdjustmentRangeText(double minAdjustmentMm, double maxAdjustmentMm)
    {
        return BuildRangeText(minAdjustmentMm, maxAdjustmentMm);
    }

    public static string BuildDesignRangeText(int segmentCount, double centerDistanceMm, double minAdjustmentMm, double maxAdjustmentMm)
    {
        return BuildRangeText(
            segmentCount * centerDistanceMm + minAdjustmentMm,
            segmentCount * centerDistanceMm + maxAdjustmentMm);
    }

    private static string BuildRangeText(double minMm, double maxMm)
    {
        return $"{FormatMm(minMm)}–{FormatMm(maxMm)}";
    }

    private static string BuildFormula(
        double centerDistanceMm,
        int segmentCount,
        double adjustmentMm,
        double actualLengthMm)
    {
        string pitchText = FormatMm(centerDistanceMm);
        string adjText = FormatMm(adjustmentMm);
        string lenText = FormatMm(actualLengthMm);
        if (Math.Abs(adjustmentMm) < 1e-9)
        {
            return $"{pitchText}×{segmentCount}={lenText}";
        }

        return $"{pitchText}×{segmentCount}+{adjText}={lenText}";
    }

    private static string FormatMm(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 1e-9)
        {
            return Math.Round(value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>孔数 = 公式「n×中心距+调整」中 n + 1（如 19×95+80 → 孔数 20）。</summary>
    public static int ComputeHoleCount(int segmentCount)
    {
        return segmentCount + 1;
    }
}
