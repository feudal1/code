using System;
using System.Collections.Generic;
using System.Globalization;

namespace tools;

/// <summary>
/// 固定梁长度：节距 95 mm，实际长度 = n×95 + 调整量（在齿型对应范围内）；离边距离 = 调整量 ÷ 2。
/// </summary>
public static class FixedBeamMountHole
{
    public const double PitchSpacingMm = 95.0;

    public const string Description =
        "固定梁：节距 95 mm，实际长度 = n×95 + 调整量，离边距离 = 调整量 ÷ 2。"
        + "11 齿调整量 65–95 mm；14 齿 75–95 mm。"
        + "设计长与最近 n×95 之差若小于最小调整量，在「上抬 n×95+最小调整」与「下取 (n-1)×95+最大调整」中取更接近设计值；"
        + "若差值大于最大调整量则取 n×95+最大调整；否则取 n×95+差值。";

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
        /// <summary>公式中 n×95 的 n（段数）。</summary>
        public int SegmentCount { get; }
        public double AdjustmentMm { get; }
        public double ActualLengthMm { get; }
        /// <summary>离边距离 (mm) = 调整量 ÷ 2。</summary>
        public double EdgeDistanceMm { get; }
        public string Formula { get; }
        public double DeltaFromDesignMm { get; }
        public string Reason { get; }
    }

    public static IReadOnlyList<ToothProfile> Profiles { get; } = new[]
    {
        new ToothProfile("11", "11齿", 65, 95),
        new ToothProfile("14", "14齿", 75, 95),
    };

    public static bool TryCalculate(double designLengthMm, out IReadOnlyList<CalcResult> results, out string? error)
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

        var list = new List<CalcResult>(Profiles.Count);
        foreach (ToothProfile profile in Profiles)
        {
            list.Add(CalculateForProfile(designLengthMm, profile));
        }

        results = list;
        return true;
    }

    private static CalcResult CalculateForProfile(double designLengthMm, ToothProfile profile)
    {
        int floorSegmentCount = (int)Math.Floor(designLengthMm / PitchSpacingMm);
        if (floorSegmentCount < 1)
        {
            floorSegmentCount = 1;
        }

        double baseMm = floorSegmentCount * PitchSpacingMm;
        double diff = designLengthMm - baseMm;

        int segmentCount;
        double adjustmentMm;
        string reason;

        if (diff >= profile.MinAdjustmentMm - 1e-9 && diff <= profile.MaxAdjustmentMm + 1e-9)
        {
            segmentCount = floorSegmentCount;
            adjustmentMm = diff;
            reason = $"差值 {FormatMm(diff)} mm 在 {profile.Label} 调整范围 {FormatMm(profile.MinAdjustmentMm)}–{FormatMm(profile.MaxAdjustmentMm)} mm 内";
        }
        else if (diff < profile.MinAdjustmentMm - 1e-9)
        {
            double candidateUp = baseMm + profile.MinAdjustmentMm;
            double candidateDown = floorSegmentCount > 1
                ? (floorSegmentCount - 1) * PitchSpacingMm + profile.MaxAdjustmentMm
                : double.NaN;

            if (double.IsNaN(candidateDown)
                || Math.Abs(designLengthMm - candidateUp) <= Math.Abs(designLengthMm - candidateDown) + 1e-9)
            {
                segmentCount = floorSegmentCount;
                adjustmentMm = profile.MinAdjustmentMm;
                reason =
                    $"差值 {FormatMm(diff)} mm 小于 {profile.Label} 最小调整 {FormatMm(profile.MinAdjustmentMm)} mm，取 n×95+最小调整";
            }
            else
            {
                segmentCount = floorSegmentCount - 1;
                adjustmentMm = profile.MaxAdjustmentMm;
                reason =
                    $"差值 {FormatMm(diff)} mm 小于 {profile.Label} 最小调整 {FormatMm(profile.MinAdjustmentMm)} mm，取 (n-1)×95+最大调整";
            }
        }
        else
        {
            segmentCount = floorSegmentCount;
            adjustmentMm = profile.MaxAdjustmentMm;
            reason =
                $"差值 {FormatMm(diff)} mm 大于 {profile.Label} 最大调整 {FormatMm(profile.MaxAdjustmentMm)} mm，取 n×95+最大调整";
        }

        double actualLengthMm = segmentCount * PitchSpacingMm + adjustmentMm;
        double edgeDistanceMm = adjustmentMm / 2.0;
        string formula = BuildFormula(segmentCount, adjustmentMm, actualLengthMm);
        double deltaFromDesign = actualLengthMm - designLengthMm;

        return new CalcResult(
            profile.Key,
            profile.Label,
            profile.MinAdjustmentMm,
            profile.MaxAdjustmentMm,
            segmentCount,
            adjustmentMm,
            actualLengthMm,
            edgeDistanceMm,
            formula,
            deltaFromDesign,
            reason);
    }

    private static string BuildFormula(int segmentCount, double adjustmentMm, double actualLengthMm)
    {
        string adjText = FormatMm(adjustmentMm);
        string lenText = FormatMm(actualLengthMm);
        if (Math.Abs(adjustmentMm) < 1e-9)
        {
            return $"{FormatMm(PitchSpacingMm)}×{segmentCount}={lenText}";
        }

        return $"{FormatMm(PitchSpacingMm)}×{segmentCount}+{adjText}={lenText}";
    }

    private static string FormatMm(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 1e-9)
        {
            return Math.Round(value).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
