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
        "固定梁：节距 = 中心距（默认 95 mm，可传 centerDistanceMm），实际长度 = n×中心距 + 总离边，总离边 = 2×单边离边。"
        + "11 齿总离边 65–中心距（单边离边 32.5–中心距/2）；14 齿总离边 75–中心距（单边离边 37.5–中心距/2）。"
        + "设计长与最近 n×中心距 之差若小于最小总离边，在「上抬 n×中心距+最小总离边」与「下取 (n-1)×中心距+最大总离边」中取更接近设计值；"
        + "若差值大于最大总离边则取 n×中心距+最大总离边；否则取 n×中心距+差值。";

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
            string reason,
            IReadOnlyList<double> mountScrewPositionsMm,
            string mountScrewReason)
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
            MountScrewPositionsMm = mountScrewPositionsMm;
            MountScrewCount = mountScrewPositionsMm.Count;
            MountScrewReason = mountScrewReason;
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
        public IReadOnlyList<double> MountScrewPositionsMm { get; }
        public int MountScrewCount { get; }
        public string MountScrewReason { get; }
    }

    /// <summary>默认中心距 95 mm 下的齿型范围（11 齿总离边 65–95、14 齿总离边 75–95）。</summary>
    public static IReadOnlyList<ToothProfile> Profiles { get; } =
        GetProfiles(DefaultCenterDistanceMm);

    public static IReadOnlyList<ToothProfile> GetProfiles(double centerDistanceMm)
    {
        return ProfileDefs
            .Select(d => new ToothProfile(d.Key, d.Label, d.MinAdjustmentMm, Math.Max(centerDistanceMm, d.MinAdjustmentMm)))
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

        var profiles = GetProfiles(centerDistanceMm);
        var list = new List<CalcResult>(profiles.Count);
        foreach (var profile in profiles)
        {
            // 当前中心距小于该齿型最小调整量时，该齿型无有效调整范围
            if (profile.MaxAdjustmentMm + 1e-9 < profile.MinAdjustmentMm)
            {
                continue;
            }

            list.Add(CalculateForProfile(designLengthMm, centerDistanceMm, profile));
        }

        if (list.Count == 0)
        {
            error =
                $"中心距 {FormatMm(centerDistanceMm)} mm 小于所有齿型的最小调整量，没有可计算的齿型";
            return false;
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
        var (mountScrewPositions, mountScrewReason) =
            ComputeMountScrewPositions(profile.Key, actualLengthMm, edgeDistanceMm, centerDistanceMm, segmentCount);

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
            reason,
            mountScrewPositions,
            mountScrewReason);
    }

    /// <summary>
    /// 计算安装螺丝位置列表：尽可能多的螺丝，所有位置均按距梁左边输出。
    /// 每颗螺丝距梁端 ≥200 mm，相邻螺丝间距 200–400 mm，且距滚筒孔中心 ≥35 mm。
    /// 在最多颗数的前提下，位置尽量均匀分布。
    /// </summary>
    private static (IReadOnlyList<double> positions, string reason) ComputeMountScrewPositions(
        string toothKey,
        double actualLengthMm,
        double edgeDistanceMm,
        double centerDistanceMm,
        int segmentCount)
    {
        const double rollerHoleClearanceMm = 35.0;
        const double minSpacingMm = 250.0;
        const double maxSpacingMm = 500.0;
        const double edgeLimitMm = 100.0; // 螺丝离边上限，遇滚筒孔时可放到 hole±35
        const double edgeClearanceMm = 20.0; // 两端最近螺丝距边最小距离

        // 滚筒孔中心位置：edge + i * 中心距，共 segmentCount + 1 个
        double[] rollerHoles = Enumerable.Range(0, segmentCount + 1)
            .Select(i => edgeDistanceMm + i * centerDistanceMm)
            .ToArray();

        int maxT = (int)Math.Round(actualLengthMm);
        int minS = (int)minSpacingMm;
        int maxS = (int)maxSpacingMm;

        // 按滚筒孔间隙判断位置是否可用；同时保证两端距边 ≥ edgeClearanceMm
        bool IsClearOfHoles(int t)
        {
            if (t < edgeClearanceMm - 1e-9 || t + edgeClearanceMm > actualLengthMm + 1e-9) return false;
            foreach (double h in rollerHoles)
            {
                if (Math.Abs(t - h) < rollerHoleClearanceMm - 1e-9) return false;
            }
            return true;
        }

        var valid = new bool[maxT + 1];
        for (int t = 0; t <= maxT; t++)
        {
            valid[t] = IsClearOfHoles(t);
        }

        // 两端目标位置：优先离边 ≤ edgeLimit，若滚筒孔更近则取 hole±35
        double firstTarget = rollerHoles[0] - rollerHoleClearanceMm;
        if (firstTarget < edgeClearanceMm) firstTarget = edgeClearanceMm;
        if (firstTarget > edgeLimitMm) firstTarget = edgeLimitMm;

        double lastTarget = rollerHoles[rollerHoles.Length - 1] + rollerHoleClearanceMm;
        if (lastTarget > actualLengthMm - edgeClearanceMm) lastTarget = actualLengthMm - edgeClearanceMm;
        if (lastTarget < actualLengthMm - edgeLimitMm) lastTarget = actualLengthMm - edgeLimitMm;

        if (lastTarget - firstTarget < minS)
        {
            return (Array.Empty<double>(), "梁长或滚筒孔分布无法放置两颗及以上满足条件的螺丝");
        }

        // 第一遍 DP：求全梁范围内最多可放几颗
        var maxCount = new int[maxT + 1];
        for (int t = 0; t <= maxT; t++)
        {
            maxCount[t] = valid[t] ? 1 : 0;
        }

        int bestN = 0;
        for (int p = 0; p <= maxT; p++)
        {
            if (!valid[p]) continue;
            int start = Math.Max(0, p - maxS);
            int end = Math.Min(maxT, p - minS);
            for (int q = start; q <= end; q++)
            {
                if (maxCount[q] + 1 > maxCount[p])
                {
                    maxCount[p] = maxCount[q] + 1;
                }
            }
            if (maxCount[p] > bestN)
            {
                bestN = maxCount[p];
            }
        }

        if (bestN < 2)
        {
            return (Array.Empty<double>(), "梁长或滚筒孔分布无法放置两颗及以上满足条件的螺丝");
        }

        // 第二遍 DP：从 bestN 往下，找与 firstTarget..lastTarget 均匀分布最接近的序列
        for (int n = bestN; n >= 2; n--)
        {
            double span = lastTarget - firstTarget;
            double[] ideal = new double[n];
            for (int i = 0; i < n; i++)
            {
                ideal[i] = firstTarget + i * span / (n - 1);
            }

            var score = new double[n, maxT + 1];
            var prev = new int[n, maxT + 1];
            for (int i = 0; i < n; i++)
            {
                for (int t = 0; t <= maxT; t++)
                {
                    score[i, t] = double.MaxValue;
                    prev[i, t] = -1;
                }
            }

            for (int p = 0; p <= maxT; p++)
            {
                if (valid[p]) score[0, p] = Math.Pow(p - ideal[0], 2);
            }

            for (int i = 1; i < n; i++)
            {
                for (int p = 0; p <= maxT; p++)
                {
                    if (!valid[p]) continue;
                    double best = double.MaxValue;
                    int bestQ = -1;
                    int start = Math.Max(0, p - maxS);
                    int end = Math.Min(maxT, p - minS);
                    for (int q = start; q <= end; q++)
                    {
                        if (score[i - 1, q] >= best) continue;
                        double candidate = score[i - 1, q] + Math.Pow(p - ideal[i], 2);
                        if (candidate < best)
                        {
                            best = candidate;
                            bestQ = q;
                        }
                    }
                    if (bestQ >= 0)
                    {
                        score[i, p] = best;
                        prev[i, p] = bestQ;
                    }
                }
            }

            int scoringBestLast = -1;
            double bestTotal = double.MaxValue;
            for (int p = 0; p <= maxT; p++)
            {
                if (score[n - 1, p] < bestTotal)
                {
                    bestTotal = score[n - 1, p];
                    scoringBestLast = p;
                }
            }

            if (scoringBestLast < 0) continue;

            var positions = new int[n];
            int current = scoringBestLast;
            for (int i = n - 1; i >= 0; i--)
            {
                positions[i] = current;
                current = prev[i, current];
            }

            double[] result = positions.Select(p => (double)p).ToArray();
            string reason = $"共 {n} 颗安装螺丝，位置（距左边）{string.Join("、", result.Select(p => $"{FormatMm(p)} mm"))}；相邻间距 {minS}–{maxS} mm、距滚筒孔 ≥{rollerHoleClearanceMm} mm、两端尽量 ≤{edgeLimitMm} mm（遇滚筒孔时取 hole±{rollerHoleClearanceMm}）、两端距边 ≥{edgeClearanceMm} mm";
            return (result, reason);
        }

        return (Array.Empty<double>(), "未找到满足约束的螺丝位置序列");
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
