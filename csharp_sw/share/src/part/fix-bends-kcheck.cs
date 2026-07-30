namespace tools;

using System;
using System.IO;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Diagnostics;

/// <summary>
/// 钣金特征统一按板厚写入 Type4 折弯扣除（表 type4_deduction_table.json，关闭折弯表并 SetOverrideDefaultParameter2）。
/// 折弯：仅当静默 K 检查报错才处理——使用钣金默认且为约 90°、R&lt;6 时按 <see cref="checkk_factor.Process_CustomBendAllowance"/> 等价分支改钣金特征；
/// 使用默认但非 90°（或 R≥6）：全局钣金默认无法与 90°Type4 等混用，改为对该子折弯（OneBend）取消默认并按 kcheck 写回。
/// 未使用默认时按是否约 90° 分支：非 90°/大半径走 kcheck，约 90° 自定义走 Type4/Type3/Type2 与 checkk_factor 一致。
/// </summary>
public static class fix_bends_kcheck
{
    private const double BendRadiusLimitMm = Type4BendTable.KcheckBendRadiusLimitMm;
    private const double Angle90TolDeg = Type4BendTable.KcheckAngle90TolDeg;
    private static bool s_verboseLog = true;

    private static void Vlog(string message)
    {
        if (s_verboseLog)
        {
            Console.WriteLine(message);
        }
    }

    /// <summary>
    /// 子折弯勾选「使用钣金默认」时，若错误来自非 90° 的 K 规则或 R≥6 的大半径规则，只改钣金特征会把整件默认改成 Type2，
    /// 与仍需 Type4 扣除的 90° 折弯冲突；此时应对该折弯单独取消默认并按 kcheck 写回。
    /// </summary>
    private static bool PreferPerBendKcheckOverSheetMetalDefault(
        bool useDefaultBendAllowance,
        double angleDeg,
        double bendRadiusMm) =>
        useDefaultBendAllowance
        && (bendRadiusMm >= BendRadiusLimitMm || Math.Abs(angleDeg - 90.0) > Angle90TolDeg);
    /// <summary>防止异常特征链或失效 COM 引用导致 GetNextSubFeature 死循环。</summary>
    private const int MaxSubFeatureWalkSteps = 100_000;

    private abstract class KcheckFixJob
    {
    }

    private sealed class SmDefaultInsteadJob : KcheckFixJob
    {
        /// <summary>勿存 <see cref="CustomBendAllowance"/> COM 引用：队列中其它任务 ModifyDefinition 后 RCW 可能失效导致 NRE。</summary>
        public SmDefaultInsteadJob(
            string sheetMetalFeatureName,
            string topFeatureName,
            string bendNameLog,
            double thicknessMm,
            double angleDeg,
            double bendRadiusMm,
            int cbaType,
            double cbaKFactor,
            double cbaBendDeduction,
            double cbaBendAllowance)
        {
            SheetMetalFeatureName = sheetMetalFeatureName;
            TopFeatureName = topFeatureName;
            BendNameLog = bendNameLog;
            ThicknessMm = thicknessMm;
            AngleDeg = angleDeg;
            BendRadiusMm = bendRadiusMm;
            CbaType = cbaType;
            CbaKFactor = cbaKFactor;
            CbaBendDeduction = cbaBendDeduction;
            CbaBendAllowance = cbaBendAllowance;
        }

        public string SheetMetalFeatureName { get; }
        public string TopFeatureName { get; }
        public string BendNameLog { get; }
        public double ThicknessMm { get; }
        public double AngleDeg { get; }
        public double BendRadiusMm { get; }
        public int CbaType { get; }
        public double CbaKFactor { get; }
        public double CbaBendDeduction { get; }
        public double CbaBendAllowance { get; }
    }

    private sealed class OneBendJob : KcheckFixJob
    {
        public OneBendJob(
            string topFeatureName,
            string bendNameLog,
            double thicknessMm,
            bool forceKFactor035 = false)
        {
            TopFeatureName = topFeatureName;
            BendNameLog = bendNameLog;
            ThicknessMm = thicknessMm;
            ForceKFactor035 = forceKFactor035;
        }

        public string TopFeatureName { get; }
        public string BendNameLog { get; }
        public double ThicknessMm { get; }
        /// <summary>SM3dBend（绘制的折弯）下 OneBend：强制 Type2 K=0.35，不走 Type4 扣除。</summary>
        public bool ForceKFactor035 { get; }
    }

    /// <summary>UI「绘制的折弯」类型名；常不出现在 body.GetFeatures()，需走特征树。</summary>
    private static bool IsSm3dBendOwnerType(string? typeName) =>
        string.Equals(typeName, "SM3dBend", StringComparison.OrdinalIgnoreCase);

    private static bool NeedsSm3dBendK035(OneBendFeatureData obDef, CustomBendAllowance cba) =>
        obDef.UseDefaultBendAllowance
        || cba.Type != 2
        || !checkk_factor.IsNon90KFactorExact(cba.KFactor);

    /// <summary>仅一层 GetFirstSubFeature 链（与 <see cref="checkk_factor.RunWithStats"/> 相同），不递归子特征的子特征。</summary>
    private static void ForEachLinearSubFeature(Feature top, Action<Feature> onSub)
    {
        int steps = 0;
        Feature? sub = (Feature?)top.GetFirstSubFeature();
        while (sub != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            Vlog($"fix_bends_kcheck: [探测] 父={top.Name ?? "?"} 子={sub.Name ?? "?"} Type={sub.GetTypeName2() ?? "?"} IsOneBend={FeatureDefinesOneBendData(sub)}");
            onSub(sub);
            sub = (Feature?)sub.GetNextSubFeature();
        }
    }

    private static string MakeBendCollectKey(string bodyName, Feature topOwner, Feature bendFeat) =>
        $"{bodyName}\0{topOwner.Name ?? ""}\0{bendFeat.Name ?? ""}";

    private static bool TryGetBodySheetMetalInfo(Body2 body, out double thicknessMm, out string sheetMetalFeatureName)
    {
        thicknessMm = 0;
        sheetMetalFeatureName = string.Empty;
        object[]? features = (object[]?)body.GetFeatures();
        if (features == null)
        {
            return false;
        }

        foreach (object featureObject in features)
        {
            if (featureObject is not Feature feature)
            {
                continue;
            }

            if (!string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryGetSheetMetalThicknessMm(feature, out thicknessMm))
            {
                return false;
            }

            sheetMetalFeatureName = feature.Name ?? feature.GetTypeName2() ?? "SheetMetal";
            return true;
        }

        return false;
    }

    private static Feature? FindSheetMetalOnBody(Body2 body, string sheetMetalFeatureName)
    {
        object[]? features = (object[]?)body.GetFeatures();
        if (features == null)
        {
            return null;
        }

        foreach (object featureObject in features)
        {
            if (featureObject is not Feature feature)
            {
                continue;
            }

            if (!string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrEmpty(sheetMetalFeatureName)
                || string.Equals(feature.Name, sheetMetalFeatureName, StringComparison.Ordinal))
            {
                return feature;
            }
        }

        return null;
    }

    /// <summary>单元素数组，供 lambda 内累加探测次数（不能用 ref 参数）。</summary>
    private static void TryEnqueueKcheckJobFromSubBend(
        ModelDoc2 swModel,
        string modelName,
        double thicknessMm,
        string sheetMetalFeatureName,
        FixStats stats,
        List<KcheckFixJob> jobs,
        int[] bendsProbedBox,
        Feature topOwner,
        Feature bendFeat)
    {
        try
        {
            if (bendFeat.GetDefinition() is not OneBendFeatureData obDef)
            {
                return;
            }

            double angleDegProbe = Math.Round(obDef.BendAngle * 180.0 / Math.PI, 2);
            double bendRadiusMmProbe = obDef.BendRadius * 1000.0;
            bool useDefaultProbe = obDef.UseDefaultBendAllowance;
            CustomBendAllowance cbaProbe = obDef.GetCustomBendAllowance();
            if (cbaProbe == null)
            {
                stats.Errors++;
                Console.WriteLine(
                    $"fix_bends_kcheck: 错误 折弯子特征 GetCustomBendAllowance 为空，跳过 ({bendFeat.Name ?? "?"} [{bendFeat.GetTypeName2()}])");
                return;
            }

            bendsProbedBox[0]++;

            if (IsSm3dBendOwnerType(topOwner.GetTypeName2()))
            {
                if (!NeedsSm3dBendK035(obDef, cbaProbe))
                {
                    stats.BendsSkipped++;
                    return;
                }

                jobs.Add(new OneBendJob(
                    topOwner.Name ?? string.Empty,
                    bendFeat.Name ?? string.Empty,
                    thicknessMm,
                    forceKFactor035: true));
                return;
            }

            bool hasKcheckErr = checkk_factor.Process_CustomBendAllowance(
                modelName,
                cbaProbe,
                bendRadiusMmProbe,
                bendFeat.Name ?? string.Empty,
                thicknessMm,
                angleDegProbe,
                quiet: true,
                modelForMaterial: swModel);

            if (!hasKcheckErr)
            {
                stats.BendsSkipped++;
                return;
            }

            if (useDefaultProbe
                && !PreferPerBendKcheckOverSheetMetalDefault(useDefaultProbe, angleDegProbe, bendRadiusMmProbe))
            {
                jobs.Add(new SmDefaultInsteadJob(
                    sheetMetalFeatureName,
                    topOwner.Name ?? string.Empty,
                    bendFeat.Name ?? string.Empty,
                    thicknessMm,
                    angleDegProbe,
                    bendRadiusMmProbe,
                    cbaProbe.Type,
                    cbaProbe.KFactor,
                    cbaProbe.BendDeduction,
                    cbaProbe.BendAllowance));
                // 勾选「使用钣金默认」时 OneBend 仍可能缓存旧扣除值（如 4.6），仅改 SheetMetal 不会刷新子折弯。
                jobs.Add(new OneBendJob(
                    topOwner.Name ?? string.Empty,
                    bendFeat.Name ?? string.Empty,
                    thicknessMm));
            }
            else
            {
                jobs.Add(new OneBendJob(
                    topOwner.Name ?? string.Empty,
                    bendFeat.Name ?? string.Empty,
                    thicknessMm));
            }
        }
        catch (Exception ex)
        {
            stats.Errors++;
            Console.WriteLine($"fix_bends_kcheck: 折弯 '{bendFeat?.Name ?? "?"}' 失败: {ex.Message}");
        }
    }

    /// <summary>与 <see cref="checkk_factor.RunWithStats"/> 相同：按 Body 取特征及其 SheetMetal 板厚，在其一层子链上用 <see cref="OneBendFeatureData"/> 识别折弯。</summary>
    private static void CollectKcheckJobsLikeCheck(
        ModelDoc2 swModel,
        string modelName,
        FixStats stats,
        List<KcheckFixJob> jobs,
        int[] bendsProbedBox)
    {
        var partdoc = (PartDoc)swModel;
        object[]? bodyObjects = (object[]?)partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
        if (bodyObjects == null || bodyObjects.Length == 0)
        {
            return;
        }

        var seenBendKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (object bodyObject in bodyObjects)
        {
            if (bodyObject is not Body2 body)
            {
                continue;
            }

            if (!TryGetBodySheetMetalInfo(body, out double thicknessMm, out string sheetMetalFeatureName))
            {
                continue;
            }

            object[]? features = (object[]?)body.GetFeatures();
            if (features == null || features.Length == 0)
            {
                continue;
            }

            string bodyName = body.Name ?? string.Empty;
            Vlog($"fix_bends_kcheck: [收集] body={bodyName} 顶层特征数={features.Length}");
            foreach (object featureObject in features)
            {
                if (featureObject is not Feature swFeature)
                {
                    continue;
                }

                ForEachLinearSubFeature(swFeature, sub =>
                {
                    string key = MakeBendCollectKey(bodyName, swFeature, sub);
                    if (!seenBendKeys.Add(key))
                    {
                        return;
                    }

                    TryEnqueueKcheckJobFromSubBend(
                        swModel,
                        modelName,
                        thicknessMm,
                        sheetMetalFeatureName,
                        stats,
                        jobs,
                        bendsProbedBox,
                        swFeature,
                        sub);
                });
            }
        }

        // SM3dBend 往往不在 body.GetFeatures() 内，从其下 OneBend 强制 K=0.35。
        CollectSm3dBendK035Jobs(swModel, stats, jobs, bendsProbedBox, seenBendKeys);
    }

    /// <summary>特征树扫描 SM3dBend，子 OneBend 入队强制 Type2 K=0.35。</summary>
    private static void CollectSm3dBendK035Jobs(
        ModelDoc2 swModel,
        FixStats stats,
        List<KcheckFixJob> jobs,
        int[] bendsProbedBox,
        HashSet<string> seenBendKeys)
    {
        if (!TryGetAnySheetMetalThicknessMm(swModel, out double thicknessMm))
        {
            return;
        }

        Feature? feat = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (feat != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            if (IsSm3dBendOwnerType(feat.GetTypeName2()))
            {
                Feature owner = feat;
                ForEachLinearSubFeature(owner, sub =>
                {
                    try
                    {
                        if (sub.GetDefinition() is not OneBendFeatureData obDef)
                        {
                            return;
                        }

                        CustomBendAllowance? cba = obDef.GetCustomBendAllowance();
                        if (cba == null)
                        {
                            stats.Errors++;
                            Console.WriteLine(
                                $"fix_bends_kcheck: 错误 SM3dBend 子折弯 GetCustomBendAllowance 为空 ({owner.Name}+{sub.Name})");
                            return;
                        }

                        string key = MakeBendCollectKey("SM3dBend", owner, sub);
                        if (!seenBendKeys.Add(key))
                        {
                            return;
                        }

                        bendsProbedBox[0]++;
                        if (!NeedsSm3dBendK035(obDef, cba))
                        {
                            stats.BendsSkipped++;
                            return;
                        }

                        jobs.Add(new OneBendJob(
                            owner.Name ?? string.Empty,
                            sub.Name ?? string.Empty,
                            thicknessMm,
                            forceKFactor035: true));
                    }
                    catch (Exception ex)
                    {
                        stats.Errors++;
                        Console.WriteLine($"fix_bends_kcheck: SM3dBend 子折弯 '{sub?.Name ?? "?"}' 失败: {ex.Message}");
                    }
                });
            }

            feat = (Feature?)feat.GetNextFeature();
        }
    }

    private static bool TryGetAnySheetMetalThicknessMm(ModelDoc2 swModel, out double thicknessMm)
    {
        thicknessMm = 0;
        var partdoc = (PartDoc)swModel;
        object[]? bodyObjects = (object[]?)partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
        if (bodyObjects != null)
        {
            foreach (object bodyObject in bodyObjects)
            {
                if (bodyObject is Body2 body
                    && TryGetBodySheetMetalInfo(body, out thicknessMm, out _))
                {
                    return true;
                }
            }
        }

        Feature? f = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (f != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            if (string.Equals(f.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase)
                && TryGetSheetMetalThicknessMm(f, out thicknessMm))
            {
                return true;
            }

            f = (Feature?)f.GetNextFeature();
        }

        return false;
    }

    /// <summary>执行阶段：先在父特征一层子链按名称找折弯，否则在父特征子树中递归查找。</summary>
    private static Feature? FindBendSubForOneBendJob(ModelDoc2 swModel, string topFeatureName, string bendNameLog)
    {
        Feature? top = FindFeatureInPartTreeByName(swModel, topFeatureName);
        if (top == null)
        {
            return null;
        }

        Feature? found = null;
        ForEachLinearSubFeature(top, sub =>
        {
            if (found != null)
            {
                return;
            }

            if (!string.Equals(sub.Name, bendNameLog, StringComparison.Ordinal))
            {
                return;
            }

            if (FeatureDefinesOneBendData(sub))
            {
                found = sub;
            }
        });

        return found ?? FindOneBendInTopSubtree(top, bendNameLog);
    }

    public sealed class FixStats
    {
        public int SheetMetalFeaturesUpdated { get; set; }
        public int BendsUpdated { get; set; }
        public int BendsSkipped { get; set; }
        public int Errors { get; set; }
    }

    /// <summary>修正当前零件：钣金默认仍扫顶层 SheetMetal；折弯 K 检查与 <see cref="checkk_factor.RunWithStats"/> 一致——按 Body 特征在其一层子链上用 <see cref="OneBendFeatureData"/> 识别折弯，不限制父特征类型名。</summary>
    public static FixStats Run(SldWorks? swApp, ModelDoc2? swModel, bool verboseLog = true)
    {
        bool prevVerboseLog = s_verboseLog;
        s_verboseLog = verboseLog;
        try
        {
            return RunCore(swApp, swModel);
        }
        finally
        {
            s_verboseLog = prevVerboseLog;
        }
    }

    private static FixStats RunCore(SldWorks? swApp, ModelDoc2? swModel)
    {
        var stats = new FixStats();
        if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            Vlog("fix_bends_kcheck: 跳过非零件文档");
            return stats;
        }

        string modelName = swModel.GetTitle();

        Feature? firstSheetMetal = null;
        Feature? f = (Feature?)swModel.FirstFeature();
        int topSteps = 0;
        while (f != null && topSteps < MaxSubFeatureWalkSteps)
        {
            topSteps++;
            if (f.GetTypeName2() == "SheetMetal" && firstSheetMetal == null)
            {
                firstSheetMetal = f;
            }

            f = (Feature?)f.GetNextFeature();
        }

        if (firstSheetMetal == null)
        {
            return stats;
        }

        string smKey = firstSheetMetal.Name ?? firstSheetMetal.GetTypeName2();
        if (!TryGetSheetMetalThicknessMm(firstSheetMetal, out double thicknessMm))
        {
            stats.Errors++;
            Console.WriteLine($"fix_bends_kcheck: 无法读取钣金厚度（{modelName}+{smKey}），中止。");
            return stats;
        }

        var sheetMetalSeen = new HashSet<string>(StringComparer.Ordinal);
        f = (Feature?)swModel.FirstFeature();
        topSteps = 0;
        while (f != null && topSteps < MaxSubFeatureWalkSteps)
        {
            topSteps++;
            if (f.GetTypeName2() == "SheetMetal")
            {
                string key = f.Name ?? f.GetTypeName2();
                if (sheetMetalSeen.Add(key))
                {
                    if (!TryGetSheetMetalThicknessMm(f, out double th))
                    {
                        stats.Errors++;
                        Console.WriteLine($"fix_bends_kcheck: 跳过钣金特征（无法读厚度）: {modelName}+{key}");
                        continue;
                    }

                    if (TryUpdateSheetMetalDefault(swModel, f, th, out double dedMm, out double tabThMm, null, null))
                    {
                        stats.SheetMetalFeaturesUpdated++;
                        Vlog(
                            $"fix_bends_kcheck: 已更新钣金默认 Type4 折弯扣除≈{dedMm:F2}mm（表列板厚≈{tabThMm:F2}mm，零件≈{Math.Round(th, 2)}mm） ({modelName}+{key})");
                    }
                }
            }

            f = (Feature?)f.GetNextFeature();
        }

        // 多实体零件：body 特征树上的 SheetMetal 默认也需按各自板厚更新（零件级循环可能未覆盖）。
        object[]? bodyObjectsForSm = (object[]?)((PartDoc)swModel).GetBodies2((int)swBodyType_e.swSolidBody, false);
        if (bodyObjectsForSm != null)
        {
            foreach (object bodyObject in bodyObjectsForSm)
            {
                if (bodyObject is not Body2 bodyForSm)
                {
                    continue;
                }

                if (!TryGetBodySheetMetalInfo(bodyForSm, out double bodyThMm, out string bodySmName))
                {
                    continue;
                }

                Feature? smOnBody = FindSheetMetalOnBody(bodyForSm, bodySmName);
                if (smOnBody == null)
                {
                    continue;
                }

                string bodySmKey = $"{bodyForSm.Name ?? ""}|{smOnBody.Name ?? bodySmName}";
                if (!sheetMetalSeen.Add(bodySmKey))
                {
                    continue;
                }

                if (TryUpdateSheetMetalDefault(swModel, smOnBody, bodyThMm, out double dedBodyMm, out double tabBodyMm, null, null))
                {
                    stats.SheetMetalFeaturesUpdated++;
                    Vlog(
                        $"fix_bends_kcheck: 已更新 body 钣金默认 Type4 折弯扣除≈{dedBodyMm:F2}mm（表列板厚≈{tabBodyMm:F2}mm，body≈{Math.Round(bodyThMm, 2)}mm） ({modelName}+{bodyForSm.Name}+{smOnBody.Name})");
                }
            }
        }

        // 先只读收集任务再逐项修改：与 checkk_factor 相同——按 Body 板厚 + 一层子链上的 OneBendFeatureData。
        var jobs = new List<KcheckFixJob>();
        int[] bendsProbedBox = new int[1];
        CollectKcheckJobsLikeCheck(swModel, modelName, stats, jobs, bendsProbedBox);
        int bendsProbed = bendsProbedBox[0];

        Vlog(
            $"fix_bends_kcheck: 按 K 检查路径共探测 {bendsProbed} 处折弯（Body 特征一层子链上的 OneBendFeatureData），静默 K 通过跳过 {stats.BendsSkipped}，入队待写回 {jobs.Count}。");

        foreach (KcheckFixJob job in jobs)
        {
            try
            {
                if (job is SmDefaultInsteadJob smj)
                {
                    Vlog($"fix_bends_kcheck: [执行] SmDefaultInsteadJob sm={smj.SheetMetalFeatureName} bend={smj.BendNameLog}");
                    Feature? smLive = FindSheetMetalInPart(swModel, smj.SheetMetalFeatureName);
                    if (smLive == null)
                    {
                        stats.Errors++;
                        Console.WriteLine(
                            $"fix_bends_kcheck: 执行阶段找不到钣金特征 ({smj.SheetMetalFeatureName})，跳过 {smj.BendNameLog}。");
                        continue;
                    }

                    if (!TryGetSheetMetalThicknessMm(smLive, out double thicknessLiveMm))
                    {
                        thicknessLiveMm = smj.ThicknessMm;
                    }

                    Vlog(
                        $"fix_bends_kcheck: {smj.BendNameLog} 使用钣金默认且 K 检查不通过 → 修正钣金「{smLive.Name}」（板厚≈{Math.Round(thicknessLiveMm, 2)}mm；子折弯将另入队显式写回自定义折弯扣除）");
                    if (TryFixSheetMetalInsteadOfOneBend(
                            swModel,
                            smLive,
                            thicknessLiveMm,
                            smj.AngleDeg,
                            smj.BendRadiusMm,
                            smj.CbaType,
                            smj.CbaKFactor,
                            smj.CbaBendDeduction,
                            smj.CbaBendAllowance))
                    {
                        stats.SheetMetalFeaturesUpdated++;
                        Vlog(
                            $"fix_bends_kcheck: 已按 kcheck 修正钣金默认 ({modelName}+{smLive.Name})，触发检查的子折弯 {smj.TopFeatureName}+{smj.BendNameLog}");
                    }
                    else
                    {
                        stats.Errors++;
                        Console.WriteLine(
                            $"fix_bends_kcheck: 错误 按 kcheck 修正钣金默认失败 ({modelName}+{smLive.Name})，触发子折弯 {smj.TopFeatureName}+{smj.BendNameLog}。");
                    }
                }
                else if (job is OneBendJob ob)
                {
                    Vlog($"fix_bends_kcheck: [执行] OneBendJob top={ob.TopFeatureName} bend={ob.BendNameLog} forceK035={ob.ForceKFactor035}");
                    Feature? bendLive = FindBendSubForOneBendJob(swModel, ob.TopFeatureName, ob.BendNameLog);
                    if (bendLive == null)
                    {
                        stats.Errors++;
                        Console.WriteLine(
                            $"fix_bends_kcheck: 执行阶段找不到折弯 ({ob.TopFeatureName} / {ob.BendNameLog})，可能已改名或重建。");
                    }
                    else if (TryUpdateOneBend(
                                 swModel,
                                 bendLive,
                                 ob.ThicknessMm,
                                 out bool changedBend,
                                 ob.ForceKFactor035))
                    {
                        if (changedBend)
                        {
                            stats.BendsUpdated++;
                            Vlog(
                                $"fix_bends_kcheck: 已更新折弯 {modelName}+{ob.TopFeatureName}+{ob.BendNameLog}");
                        }
                        else
                        {
                            stats.BendsSkipped++;
                        }
                    }
                    else
                    {
                        stats.Errors++;
                        Console.WriteLine(
                            $"fix_bends_kcheck: 错误 折弯 kcheck 写回失败 ({modelName}+{ob.TopFeatureName}+{ob.BendNameLog})。");
                    }
                }
            }
            catch (Exception ex)
            {
                stats.Errors++;
                Console.WriteLine($"fix_bends_kcheck: 执行任务时异常（已跳过该条）: {ex.Message}");
            }
        }

        try
        {
            swModel.EditRebuild3();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"fix_bends_kcheck: 错误 EditRebuild3: {ex.Message}");
        }

        Vlog(
            $"fix_bends_kcheck 完成: 钣金默认更新 {stats.SheetMetalFeaturesUpdated}, 折弯更新 {stats.BendsUpdated}, 跳过 {stats.BendsSkipped}, 错误 {stats.Errors}");
        TrySavePartAfterKcheckChanges(swModel, stats);
        return stats;
    }

    private static void TrySavePartAfterKcheckChanges(ModelDoc2 swModel, FixStats stats)
    {
        if (stats.SheetMetalFeaturesUpdated <= 0 && stats.BendsUpdated <= 0)
        {
            return;
        }

        string path = swModel.GetPathName()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Console.WriteLine("fix_bends_kcheck: 零件有 K 因子修改但未保存到磁盘，请先保存零件文件。");
            return;
        }

        if (PartCustomProperties.TrySavePartSilent(swModel, out string? warn))
        {
            Vlog($"fix_bends_kcheck: 已保存零件 {Path.GetFileName(path)}");
            if (!string.IsNullOrEmpty(warn))
            {
                Console.WriteLine($"fix_bends_kcheck: 保存警告 — {warn}");
            }
        }
        else
        {
            Console.WriteLine($"fix_bends_kcheck: 保存失败 — {warn ?? "未知错误"}");
        }
    }

    /// <summary>不依赖类型名字符串：子折弯定义可为 <see cref="OneBendFeatureData"/>。</summary>
    private static bool FeatureDefinesOneBendData(Feature feat)
    {
        if (feat == null)
        {
            return false;
        }

        try
        {
            return feat.GetDefinition() is OneBendFeatureData;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 沿 FeatureManager 顺序遍历零件顶层链（FirstFeature / GetNextFeature），按名称匹配 SheetMetal；未命中名称时返回第一个 SheetMetal。
    /// </summary>
    private static Feature? FindSheetMetalInPart(ModelDoc2 swModel, string smKey)
    {
        Feature? feat = (Feature?)swModel.FirstFeature();
        Feature? firstSm = null;
        int steps = 0;
        while (feat != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            if (feat.GetTypeName2() == "SheetMetal")
            {
                firstSm ??= feat;
                string key = feat.Name ?? feat.GetTypeName2();
                if (string.Equals(key, smKey, StringComparison.Ordinal))
                {
                    return feat;
                }
            }

            feat = (Feature?)feat.GetNextFeature();
        }

        return firstSm;
    }

    private static bool TryGetSheetMetalThicknessMm(Feature smFeat, out double thicknessMm)
    {
        thicknessMm = 0;
        if (smFeat == null)
        {
            return false;
        }

        var smData = smFeat.GetDefinition() as SheetMetalFeatureData;
        if (smData == null)
        {
            Console.WriteLine(
                $"fix_bends_kcheck: SheetMetal GetDefinition 为空或非 SheetMetalFeatureData ({smFeat.Name ?? "?"})");
            return false;
        }

        thicknessMm = smData.Thickness * 1000.0;
        return true;
    }

    /// <summary>与车间用「特征读取」一致：关闭折弯表并强制使用当前自定义折弯扣除/K 设置。</summary>
    private static void ApplySheetMetalPersistFlags(SheetMetalFeatureData data)
    {
        try
        {
            data.SetUseGaugeTable(false, string.Empty);
        }
        catch
        {
        }

        try
        {
            data.SetOverrideDefaultParameter2(1, true);
        }
        catch
        {
        }
    }

    /// <summary>在零件特征树（FirstFeature / GetNextFeature 及子特征）中按名称查找特征。</summary>
    private static Feature? FindFeatureInPartTreeByName(ModelDoc2 swModel, string featureName)
    {
        Feature? feat = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (feat != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            Feature? found = FindFeatureInSubtreeByName(feat, featureName, ref steps);
            if (found != null)
            {
                return found;
            }

            feat = (Feature?)feat.GetNextFeature();
        }

        return null;
    }

    private static Feature? FindFeatureInSubtreeByName(Feature root, string featureName, ref int steps)
    {
        if (string.Equals(root.Name, featureName, StringComparison.Ordinal))
        {
            return root;
        }

        Feature? ch = (Feature?)root.GetFirstSubFeature();
        while (ch != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            Feature? found = FindFeatureInSubtreeByName(ch, featureName, ref steps);
            if (found != null)
            {
                return found;
            }

            ch = (Feature?)ch.GetNextSubFeature();
        }

        return null;
    }

    /// <summary>在顶层特征的子树中按名称递归查找折弯特征（定义须为 <see cref="OneBendFeatureData"/>）。</summary>
    private static Feature? FindOneBendInTopSubtree(Feature top, string bendName)
    {
        int steps = 0;
        return FindOneBendInSubtreeRecursive(top, bendName, ref steps);
    }

    private static Feature? FindOneBendInSubtreeRecursive(Feature parent, string bendName, ref int steps)
    {
        Feature? ch = (Feature?)parent.GetFirstSubFeature();
        while (ch != null && steps < MaxSubFeatureWalkSteps)
        {
            steps++;
            if (FeatureDefinesOneBendData(ch)
                && string.Equals(ch.Name, bendName, StringComparison.Ordinal))
            {
                return ch;
            }

            Feature? nested = null;
            if (!string.Equals(ch.GetTypeName2(), "FlatPattern", StringComparison.Ordinal))
            {
                nested = FindOneBendInSubtreeRecursive(ch, bendName, ref steps);
            }

            if (nested != null)
            {
                return nested;
            }

            ch = (Feature?)ch.GetNextSubFeature();
        }

        return null;
    }

    /// <param name="angleDegFor17">与 <paramref name="bendRadiusMmFor17"/> 用于与 <see cref="checkk_factor.Process_CustomBendAllowance"/> 相同的「最近表列 + 板厚非表列时扣除=板厚×1.7」；均为 null 时假定约 90°、R=1mm，与走钣金默认纠错的典型小半径折弯同源。</param>
    private static bool TryUpdateSheetMetalDefault(
        ModelDoc2 swModel,
        Feature smFeat,
        double thicknessMm,
        out double deductionMmLogged,
        out double tableThicknessMmLogged,
        double? angleDegFor17 = null,
        double? bendRadiusMmFor17 = null)
    {
        deductionMmLogged = 0;
        tableThicknessMmLogged = 0;
        try
        {
            double angleUse = angleDegFor17 ?? 90.0;
            double radiusUse = bendRadiusMmFor17 ?? 1.0;
            if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    thicknessMm,
                    angleUse,
                    radiusUse,
                    out double tableThicknessMm,
                    out double deductionMm,
                    out _,
                    out _,
                    swModel))
            {
                Console.WriteLine(
                    $"fix_bends_kcheck: 无法按板厚设置默认折弯扣除（缺少 type4_deduction_table.json 或表为空），跳过钣金特征 ({smFeat.Name})");
                return false;
            }

            deductionMmLogged = deductionMm;
            tableThicknessMmLogged = tableThicknessMm;

            SheetMetalFeatureData? data = (SheetMetalFeatureData)smFeat.GetDefinition();
            if (data == null)
            {
                return false;
            }

            ApplySheetMetalPersistFlags(data);
            CustomBendAllowance cba = data.GetCustomBendAllowance();
            if (cba == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal GetCustomBendAllowance 为空 ({smFeat.Name})");
                return false;
            }

            cba.Type = 4;
            cba.BendDeduction = deductionMm / 1000.0;
            data.SetCustomBendAllowance(cba);
            bool ok = smFeat.ModifyDefinition(data, swModel, null);
            if (!ok)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal ModifyDefinition 失败 ({smFeat.Name})");
            }

            return ok;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"fix_bends_kcheck: 更新钣金特征失败 ({smFeat.Name}): {ex.Message}");
            return false;
        }
    }

    /// <summary>子折弯勾选了「使用钣金默认」且仍报 K 检查错误时，先改钣金默认；同批还会对 OneBend 取消默认并显式写回（见入队逻辑）。</summary>
    /// <param name="cbaType">入队时从子折弯 <see cref="CustomBendAllowance"/> 拷贝的 Type，勿在执行阶段再读 COM 引用。</param>
    private static bool TryFixSheetMetalInsteadOfOneBend(
        ModelDoc2 swModel,
        Feature smFeat,
        double thicknessMm,
        double angleDeg,
        double bendRadiusMm,
        int cbaType,
        double cbaKFactor,
        double cbaBendDeduction,
        double cbaBendAllowance)
    {
        const double tableTolMm = 0.2;
        var debuctFactorMm = Math.Round(cbaBendDeduction * 1000.0, 2);
        var allowFactorMm = Math.Round(cbaBendAllowance * 1000.0, 2);

        if (bendRadiusMm >= BendRadiusLimitMm)
        {
            return TryUpdateSheetMetalType2K(swModel, smFeat, 0.5);
        }

        if (Math.Abs(angleDeg - 90.0) > Angle90TolDeg && !checkk_factor.IsNon90KFactorExact(cbaKFactor))
        {
            return TryUpdateSheetMetalType2K(swModel, smFeat, checkk_factor.KcheckNon90RequiredK);
        }

        if (cbaType == 4)
        {
            return TryUpdateSheetMetalDefault(swModel, smFeat, thicknessMm, out _, out _, angleDeg, bendRadiusMm);
        }

        if (cbaType == 3)
        {
            if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    thicknessMm,
                    angleDeg,
                    bendRadiusMm,
                    out _,
                    out double deduction,
                    out _,
                    out _,
                    swModel))
            {
                return TryUpdateSheetMetalDefault(swModel, smFeat, thicknessMm, out _, out _, angleDeg, bendRadiusMm);
            }

            double expectAllowMm = 2.0 * thicknessMm - deduction + 2.0 * bendRadiusMm;
            if (Math.Abs(allowFactorMm - expectAllowMm) > tableTolMm)
            {
                return TryUpdateSheetMetalType3Allowance(swModel, smFeat, thicknessMm, bendRadiusMm, deduction);
            }

            return TryUpdateSheetMetalDefault(swModel, smFeat, thicknessMm, out _, out _, angleDeg, bendRadiusMm);
        }

        if (bendRadiusMm < BendRadiusLimitMm && cbaType == 2 && Math.Abs(cbaKFactor - 0.35) > 0.05)
        {
            return TryUpdateSheetMetalType2K(swModel, smFeat, 0.35);
        }

        return TryUpdateSheetMetalDefault(swModel, smFeat, thicknessMm, out _, out _, angleDeg, bendRadiusMm);
    }

    private static bool TryUpdateSheetMetalType2K(ModelDoc2 swModel, Feature smFeat, double kFactor)
    {
        try
        {
            SheetMetalFeatureData? data = (SheetMetalFeatureData)smFeat.GetDefinition();
            if (data == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal GetDefinition 为空 ({smFeat.Name})，Type2 K");
                return false;
            }

            ApplySheetMetalPersistFlags(data);
            CustomBendAllowance cba = data.GetCustomBendAllowance();
            if (cba == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal GetCustomBendAllowance 为空 ({smFeat.Name})，Type2 K");
                return false;
            }

            cba.Type = 2;
            cba.KFactor = kFactor;
            data.SetCustomBendAllowance(cba);
            bool okType2 = smFeat.ModifyDefinition(data, swModel, null);
            if (!okType2)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal ModifyDefinition 失败 ({smFeat.Name})，Type2 K={kFactor}");
            }

            return okType2;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"fix_bends_kcheck: 钣金 Type2 K 更新失败 ({smFeat.Name}): {ex.Message}");
            return false;
        }
    }

    /// <param name="deductionMm">表中扣除值（mm）。</param>
    private static bool TryUpdateSheetMetalType3Allowance(
        ModelDoc2 swModel,
        Feature smFeat,
        double thicknessMm,
        double bendRadiusMm,
        double deductionMm)
    {
        try
        {
            SheetMetalFeatureData? data = (SheetMetalFeatureData)smFeat.GetDefinition();
            if (data == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal GetDefinition 为空 ({smFeat.Name})，Type3");
                return false;
            }

            ApplySheetMetalPersistFlags(data);
            double tM = thicknessMm / 1000.0;
            double rM = bendRadiusMm / 1000.0;
            double dedM = deductionMm / 1000.0;
            CustomBendAllowance cba = data.GetCustomBendAllowance();
            if (cba == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal GetCustomBendAllowance 为空 ({smFeat.Name})，Type3");
                return false;
            }

            cba.Type = 3;
            cba.BendAllowance = 2.0 * tM - dedM + 2.0 * rM;
            data.SetCustomBendAllowance(cba);
            bool okType3 = smFeat.ModifyDefinition(data, swModel, null);
            if (!okType3)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 SheetMetal ModifyDefinition 失败 ({smFeat.Name})，Type3");
            }

            return okType3;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"fix_bends_kcheck: 钣金 Type3 更新失败 ({smFeat.Name}): {ex.Message}");
            return false;
        }
    }

    /// <summary>按约 90°/非 90° 对已有自定义折弯系数结构体套用 kcheck 修正规则（与 <see cref="checkk_factor.Process_CustomBendAllowance"/> 一致）。</summary>
    private static void ApplyKcheckBendRulesToCba(
        CustomBendAllowance cba,
        double angleDeg,
        double bendRadiusMm,
        double thicknessMm,
        ModelDoc2 swModel)
    {
        if (Math.Abs(angleDeg - 90.0) > Angle90TolDeg)
        {
            ApplyNon90OrLargeRadius(cba, bendRadiusMm);
        }
        else
        {
            ApplyKcheckForCustom90(cba, thicknessMm, bendRadiusMm, angleDeg, swModel);
        }
    }

    /// <remarks>SheetMetal / OneBend 均直接 GetCustomBendAllowance + ModifyDefinition，无需 AccessSelections。</remarks>
    private static bool TryUpdateOneBend(
        ModelDoc2 swModel,
        Feature bendFeat,
        double thicknessMm,
        out bool changed,
        bool forceKFactor035 = false)
    {
        changed = false;
        try
        {
            OneBendFeatureData? def = (OneBendFeatureData)bendFeat.GetDefinition();
            if (def == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 OneBend GetDefinition 为空 ({bendFeat.Name})");
                return false;
            }

            double angleDeg = Math.Round(def.BendAngle * 180.0 / Math.PI, 2);
            double bendRadiusMm = def.BendRadius * 1000.0;
            bool useDefault = def.UseDefaultBendAllowance;

            CustomBendAllowance? cba = def.GetCustomBendAllowance();
            if (cba == null)
            {
                Console.WriteLine($"fix_bends_kcheck: 错误 OneBend GetCustomBendAllowance 为空 ({bendFeat.Name})");
                return false;
            }

            var before = (cba.Type, cba.KFactor, cba.BendDeduction, cba.BendAllowance, useDefault);
            if (forceKFactor035)
            {
                ApplySm3dBendK035(cba);
            }
            else
            {
                ApplyKcheckBendRulesToCba(cba, angleDeg, bendRadiusMm, thicknessMm, swModel);
            }

            var desired = (cba.Type, cba.KFactor, cba.BendDeduction, cba.BendAllowance, false);
            changed = before != desired;
            Vlog($"fix_bends_kcheck: [写回] {bendFeat.Name} before=({before.Type},{before.KFactor:F3},{before.BendDeduction*1000:F2}mm,{before.BendAllowance*1000:F2}mm,default={before.Item5}) desired=({desired.Type},{desired.KFactor:F3},{desired.BendDeduction*1000:F2}mm,{desired.BendAllowance*1000:F2}mm) changed={changed}");
            if (!changed)
            {
                Vlog($"fix_bends_kcheck: [跳过] {bendFeat.Name} before==desired，无变化");
                return true;
            }

            def.UseDefaultBendAllowance = false;
            def.SetCustomBendAllowance(cba);
            bool ok = bendFeat.ModifyDefinition(def, swModel, null);
            if (!ok)
            {
                try
                {
                    swModel.ClearSelection2(true);
                }
                catch
                {
                }

                ok = TryModifyOneBendAfterRefresh(swModel, bendFeat, angleDeg, bendRadiusMm, thicknessMm, forceKFactor035);
            }

            if (!ok)
            {
                Console.WriteLine($"fix_bends_kcheck: OneBend ModifyDefinition 失败 ({bendFeat.Name})");
            }
            else
            {
                Console.WriteLine(
                    forceKFactor035
                        ? $"fix_bends_kcheck: OneBend 写回 Type=2 K={checkk_factor.KcheckNon90RequiredK} ({bendFeat.Name})"
                        : $"fix_bends_kcheck: OneBend 写回 Type={cba.Type} 扣除={Math.Round(cba.BendDeduction * 1000.0, 2)}mm ({bendFeat.Name})");
            }

            return ok;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"fix_bends_kcheck: ModifyDefinition 失败 ({bendFeat.Name}): {ex.Message}");
            return false;
        }
        finally
        {
            try
            {
                swModel.ClearSelection2(true);
            }
            catch
            {
            }
        }
    }

    private static bool TryModifyOneBendAfterRefresh(
        ModelDoc2 swModel,
        Feature bendFeat,
        double angleDeg,
        double bendRadiusMm,
        double thicknessMm,
        bool forceKFactor035 = false)
    {
        OneBendFeatureData? def = (OneBendFeatureData)bendFeat.GetDefinition();
        if (def == null)
        {
            return false;
        }

        CustomBendAllowance? cba = def.GetCustomBendAllowance();
        if (cba == null)
        {
            return false;
        }

        if (forceKFactor035)
        {
            ApplySm3dBendK035(cba);
        }
        else
        {
            ApplyKcheckBendRulesToCba(cba, angleDeg, bendRadiusMm, thicknessMm, swModel);
        }

        def.UseDefaultBendAllowance = false;
        def.SetCustomBendAllowance(cba);
        return bendFeat.ModifyDefinition(def, swModel, null);
    }

    /// <summary>SM3dBend 下 OneBend：固定 Type2 K=0.35。</summary>
    private static void ApplySm3dBendK035(CustomBendAllowance cba)
    {
        cba.Type = 2;
        cba.KFactor = checkk_factor.KcheckNon90RequiredK;
    }

    /// <summary>与 check 顺序一致：R≥6 → 0.5K；否则非 90° → 0.35K。</summary>
    private static void ApplyNon90OrLargeRadius(CustomBendAllowance cba, double bendRadiusMm)
    {
        if (bendRadiusMm >= BendRadiusLimitMm)
        {
            cba.Type = 2;
            cba.KFactor = 0.5;
            return;
        }

        cba.Type = 2;
        cba.KFactor = checkk_factor.KcheckNon90RequiredK;
    }

    /// <summary>约 90° 且已自定义：按原 Type 与板厚套用 kcheck。</summary>
    private static void ApplyKcheckForCustom90(
        CustomBendAllowance cba,
        double thicknessMm,
        double bendRadiusMm,
        double angleDeg,
        ModelDoc2 swModel)
    {
        if (bendRadiusMm >= BendRadiusLimitMm)
        {
            cba.Type = 2;
            cba.KFactor = 0.5;
            return;
        }

        // 约 90°、R<6：统一写 Type=4 折弯扣除（仅写 BendDeduction，勿写 BendAllowance，否则 SW 会切成 Type=3 折弯补偿）
        TryApplyType4DeductionToCba(cba, thicknessMm, angleDeg, bendRadiusMm, swModel);
    }

    private static bool TryApplyType4DeductionToCba(
        CustomBendAllowance cba,
        double thicknessMm,
        double angleDeg,
        double bendRadiusMm,
        ModelDoc2 swModel)
    {
        if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                thicknessMm,
                angleDeg,
                bendRadiusMm,
                out _,
                out double deductionMm,
                out _,
                out _,
                swModel))
        {
            return false;
        }

        cba.Type = 4;
        cba.BendDeduction = deductionMm / 1000.0;
        // Type=4 只写 BendDeduction；若同时赋值 BendAllowance，SolidWorks 会显示为 Type=3 折弯补偿。
        try
        {
            cba.BendTableFile = string.Empty;
        }
        catch
        {
            // 部分版本 CustomBendAllowance 无 BendTableFile 写权限，忽略。
        }

        return true;
    }
}
