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
    /// 相邻螺丝间距 250–500 mm，以梁中心左右对称；两端最近螺丝距梁端 20–100 mm，距滚筒孔中心 ≥35 mm。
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
        const double edgeClearanceMm = 20.0; // 两端最近螺丝距边最小距离
        const double edgeLimitMm = 100.0;    // 两端最近螺丝距边最大距离（严格小于）

        // 滚筒孔中心位置：edge + i * 中心距，共 segmentCount + 1 个
        double[] rollerHoles = Enumerable.Range(0, segmentCount + 1)
            .Select(i => edgeDistanceMm + i * centerDistanceMm)
            .ToArray();

        int L = (int)Math.Round(actualLengthMm);
        int minS = (int)minSpacingMm;
        int maxS = (int)maxSpacingMm;

        bool IsValid(int t)
        {
            if (t < edgeClearanceMm - 1e-9 || t + edgeClearanceMm > actualLengthMm + 1e-9) return false;
            foreach (double h in rollerHoles)
            {
                if (Math.Abs(t - h) < rollerHoleClearanceMm - 1e-9) return false;
            }
            return true;
        }

        // 枚举右半区候选点；左半区由镜像 L - t 自动生成，保证以梁中心对称
        int startT = (int)Math.Ceiling(L / 2.0);
        int endT = L - (int)Math.Ceiling(edgeClearanceMm - 1e-9);
        var rightCandidates = new List<int>();
        for (int t = startT; t <= endT; t++)
        {
            if (IsValid(t) && IsValid(L - t))
                rightCandidates.Add(t);
        }

        int m = rightCandidates.Count;
        if (m == 0)
        {
            return (Array.Empty<double>(), "梁长或滚筒孔分布无法放置满足条件的螺丝");
        }

        var dp = new int[m];
        var prev = new int[m];
        for (int i = 0; i < m; i++)
        {
            prev[i] = -1;
            int t = rightCandidates[i];
            if (2 * t == L)
            {
                dp[i] = 1; // 中心单颗
            }
            else
            {
                int crossSpacing = 2 * t - L;
                dp[i] = crossSpacing >= minS && crossSpacing <= maxS ? 2 : 0;
            }
        }

        for (int j = 0; j < m; j++)
        {
            for (int i = 0; i < j; i++)
            {
                if (dp[i] <= 0) continue;
                int spacing = rightCandidates[j] - rightCandidates[i];
                if (spacing >= minS && spacing <= maxS && dp[i] + 2 > dp[j])
                {
                    dp[j] = dp[i] + 2;
                    prev[j] = i;
                }
            }
        }

        // 选择颗数最多且两端最近螺丝距边 < edgeLimit 的方案
        int bestN = 0;
        int bestIdx = -1;
        for (int j = 0; j < m; j++)
        {
            int t = rightCandidates[j];
            double edgeDist = actualLengthMm - t; // 与 L - t 相近，取右端距离
            if (edgeDist >= edgeClearanceMm - 1e-9 && edgeDist < edgeLimitMm - 1e-9 && dp[j] > bestN)
            {
                bestN = dp[j];
                bestIdx = j;
            }
        }

        if (bestN < 2)
        {
            return (Array.Empty<double>(), "梁长或滚筒孔分布无法放置两颗及以上满足条件的螺丝");
        }

        var rightSeq = new List<int>();
        int cur = bestIdx;
        while (cur >= 0)
        {
            rightSeq.Insert(0, rightCandidates[cur]);
            cur = prev[cur];
        }

        var positions = new List<double>();
        bool hasCenter = rightSeq.Count > 0 && 2 * rightSeq[0] == L;
        if (hasCenter)
        {
            for (int i = rightSeq.Count - 1; i > 0; i--)
                positions.Add(L - rightSeq[i]);
            positions.Add(rightSeq[0]); // 中心
            for (int i = 1; i < rightSeq.Count; i++)
                positions.Add(rightSeq[i]);
        }
        else
        {
            for (int i = rightSeq.Count - 1; i >= 0; i--)
                positions.Add(L - rightSeq[i]);
            for (int i = 0; i < rightSeq.Count; i++)
                positions.Add(rightSeq[i]);
        }

        string reason = $"共 {positions.Count} 颗安装螺丝，位置（距左边）{string.Join("、", positions.Select(p => $"{FormatMm(p)} mm"))}；相邻间距 {minS}–{maxS} mm、以梁中心对称、距滚筒孔 ≥{rollerHoleClearanceMm} mm、距两端 {edgeClearanceMm}–{edgeLimitMm} mm";
        return (positions.ToArray(), reason);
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
