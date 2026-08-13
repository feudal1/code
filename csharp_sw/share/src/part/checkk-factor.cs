namespace tools;
using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;

public class checkk_factor
{
    /// <summary>非 90° 折弯要求的 K 因子（须精确等于该值，见 <see cref="IsNon90KFactorExact"/>）。</summary>
    public const double KcheckNon90RequiredK = 0.35;

    /// <summary>判断 K 是否等于 <see cref="KcheckNon90RequiredK"/>（仅容差 COM 双精度误差，不接受 0.3 等近似值）。</summary>
    public static bool IsNon90KFactorExact(double kFactor) =>
        Math.Abs(kFactor - KcheckNon90RequiredK) <= 1e-4;

    public class CheckResult
    {
        public int BendCount { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public bool IsSheetMetal { get; set; }
    }

    /// <summary>一次性从 COM 读出折弯系数，避免多次属性访问触发 RCW/ObjectDisposedException。</summary>
    private readonly struct BendAllowanceSnapshot
    {
        public BendAllowanceSnapshot(
            int type,
            double kFactor,
            double bendDeductionMm,
            double bendAllowanceMm,
            string bendTableFile)
        {
            Type = type;
            KFactor = kFactor;
            BendDeductionMm = bendDeductionMm;
            BendAllowanceMm = bendAllowanceMm;
            BendTableFile = bendTableFile;
        }

        public int Type { get; }
        public double KFactor { get; }
        public double BendDeductionMm { get; }
        public double BendAllowanceMm { get; }
        public string BendTableFile { get; }

        public static BendAllowanceSnapshot? TryFrom(CustomBendAllowance? cba)
        {
            if (cba == null)
            {
                return null;
            }

            try
            {
                return new BendAllowanceSnapshot(
                    cba.Type,
                    cba.KFactor,
                    Math.Round(cba.BendDeduction * 1000.0, 2),
                    Math.Round(cba.BendAllowance * 1000.0, 2),
                    cba.BendTableFile ?? string.Empty);
            }
            catch (Exception ex) when (ex is ObjectDisposedException || ex is System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }
    }

    private static bool IsNearIntegerThicknessMm(double thicknessMm)
    {
        double normalized = Math.Round(thicknessMm, 2);
        double nearestInteger = Math.Round(normalized, 0);
        return Math.Abs(normalized - nearestInteger) <= Type4BendTable.ThicknessOnTableTolMm;
    }

    /// <summary>铁料现货板厚（mm）；铁无整数板（含 5），与整数厚弹窗建议一致。</summary>
    private static readonly double[] IronStockThicknessMm =
    {
        1.2, 1.4, 1.8, 2.75, 3.75, 4.75,
    };

    private static bool TryGetNonStainlessPlateThicknessSuggestion(
        double thicknessMm,
        out double suggestedThicknessMm)
    {
        suggestedThicknessMm = 0;
        if (!IsNearIntegerThicknessMm(thicknessMm))
        {
            return false;
        }

        double normalized = Math.Round(thicknessMm, 2);
        double nearestInteger = Math.Round(normalized, 0);
        if (nearestInteger > 5)
        {
            // 5.0→4.75 是当前铁料规则的上限；不能把 10mm 按“整数-0.25”伪造为 9.75mm 现货。
            return false;
        }

        if (Type4BendTable.TryGetSpccIntegerMappedTableThickness(normalized, out suggestedThicknessMm))
        {
            return suggestedThicknessMm > 0;
        }

        // 1→1.2；其余整数（含 5→4.75）按 .75 规格；铁料无整数现货。
        int integerMm = (int)Math.Round(nearestInteger);
        if (integerMm == 1)
        {
            suggestedThicknessMm = 1.2;
            return true;
        }

        suggestedThicknessMm = Math.Round(nearestInteger - 0.25, 2);
        return suggestedThicknessMm > 0;
    }

    /// <summary>取距当前板厚最近的铁现货规格（优先 SPCC 整数映射，否则现货表最近邻）。</summary>
    public static bool TryGetNearestIronStockThicknessMm(double thicknessMm, out double suggestedThicknessMm)
    {
        suggestedThicknessMm = 0;
        if (thicknessMm <= 1e-9)
        {
            return false;
        }

        if (TryGetNonStainlessPlateThicknessSuggestion(thicknessMm, out suggestedThicknessMm))
        {
            return true;
        }

        double normalized = Math.Round(thicknessMm, 2);
        if (normalized > 5.5)
        {
            return false;
        }

        if (Math.Abs(normalized - 1.0) <= Type4BendTable.ThicknessOnTableTolMm)
        {
            suggestedThicknessMm = 1.2;
            return true;
        }

        double best = 0;
        double bestDist = double.MaxValue;
        foreach (double stock in IronStockThicknessMm)
        {
            double d = Math.Abs(stock - normalized);
            if (d < bestDist - 1e-9 || (Math.Abs(d - bestDist) < 1e-9 && stock < best))
            {
                bestDist = d;
                best = stock;
            }
        }

        if (best <= 1e-9)
        {
            return false;
        }

        suggestedThicknessMm = best;
        return true;
    }

    private static bool TryGetPoint75ThicknessSuggestion(
        double thicknessMm,
        ModelDoc2? modelForMaterial,
        out double suggestedThicknessMm)
    {
        suggestedThicknessMm = 0;
        // 仅 SPCC/冷轧铁料提示改 .75 规格；不锈钢等保持整数板厚（如 3.0→扣除 5.2）。
        if (!Type4BendTable.IsSpccColdRolledMaterial(modelForMaterial))
        {
            return false;
        }

        return TryGetNonStainlessPlateThicknessSuggestion(thicknessMm, out suggestedThicknessMm);
    }

    /// <summary>非不锈钢钣金整数板厚（无对应现货规格）时返回 true，供 new_drw 弹窗。</summary>
    public static bool TryGetNonStainlessIntegerPlateThicknessIssue(
        ModelDoc2? swModel,
        double thicknessMm,
        out string alertMessage)
        => TryGetNonStainlessIntegerPlateThicknessIssue(swModel, thicknessMm, out alertMessage, out _);

    /// <summary>非不锈钢钣金无对应铁现货板厚时返回 true，并给出最近铁现货建议厚度。</summary>
    public static bool TryGetNonStainlessIntegerPlateThicknessIssue(
        ModelDoc2? swModel,
        double thicknessMm,
        out string alertMessage,
        out double suggestedIronThicknessMm,
        string? bodyMaterialText = null)
    {
        alertMessage = "";
        suggestedIronThicknessMm = 0;
        if (swModel == null || thicknessMm <= 1e-9)
        {
            return false;
        }

        // 设计树材料未设时 Kind=Unknown；new_drw 之后仍会写 SPPC+板厚。
        // 1.0/1.5 非整数，不能依赖 IsSpccColdRolledMaterial（只认设计树），否则会漏弹。
        bool hasBodyMaterial = !string.IsNullOrWhiteSpace(bodyMaterialText);
        bool isStainless = hasBodyMaterial
            ? asm2bom.IsStainlessMaterial(bodyMaterialText!)
            : Type4BendTable.GetMaterialKcheckInfo(swModel).Kind == Type4BendTable.MaterialKcheckKind.Stainless
                || asm2bom.IsStainlessMaterial(PartCustomProperties.ReadMaterialCustomProperty(swModel));
        if (isStainless)
        {
            return false;
        }

        double normalized = Math.Round(thicknessMm, 2);

        if (Math.Abs(normalized - 1.5) <= Type4BendTable.ThicknessOnTableTolMm)
        {
            TryGetNearestIronStockThicknessMm(normalized, out suggestedIronThicknessMm);
            alertMessage =
                $"没有这个板厚：当前 {normalized:F2}mm 无对应 SPCC/SPPC 现货规格"
                + (suggestedIronThicknessMm > 0 ? $"（建议铁 {suggestedIronThicknessMm:F2}mm）" : "。");
            return true;
        }

        if (normalized > 5.5)
        {
            return false;
        }

        if (Math.Abs(normalized - 1.0) <= Type4BendTable.ThicknessOnTableTolMm)
        {
            suggestedIronThicknessMm = 1.2;
            alertMessage =
                $"SPCC板厚检查：当前 {normalized:F2}mm 没有现货，现货有 1.2mm 的板，没有 1.0mm 的板。";
            return true;
        }

        if (!TryGetNonStainlessPlateThicknessSuggestion(thicknessMm, out suggestedIronThicknessMm))
        {
            return false;
        }

        alertMessage =
            $"没有这个板厚：当前 {normalized:F2}mm 为整数规格，请确认材质是不是不锈钢"
            + $"（或改为铁 {suggestedIronThicknessMm:F2}mm）。";
        return true;
    }

    private readonly struct NewDrwPlateThicknessIssue
    {
        public NewDrwPlateThicknessIssue(
            string alertMessage,
            double currentThicknessMm,
            double suggestedIronThicknessMm,
            string bodyLabel,
            Body2? body,
            Feature? sheetMetalFeature)
        {
            AlertMessage = alertMessage;
            CurrentThicknessMm = currentThicknessMm;
            SuggestedIronThicknessMm = suggestedIronThicknessMm;
            BodyLabel = bodyLabel ?? string.Empty;
            Body = body;
            SheetMetalFeature = sheetMetalFeature;
        }

        public string AlertMessage { get; }
        public double CurrentThicknessMm { get; }
        public double SuggestedIronThicknessMm { get; }
        public string BodyLabel { get; }
        public Body2? Body { get; }
        public Feature? SheetMetalFeature { get; }
    }

    private static List<NewDrwPlateThicknessIssue> CollectNewDrwPlateThicknessIssues(
        ModelDoc2? swModel,
        string? bodyName = null,
        IReadOnlyList<string>? bodyNames = null,
        string? bodyKeyword = null,
        IReadOnlyDictionary<string, string>? bodyMaterialDisplays = null)
    {
        var issues = new List<NewDrwPlateThicknessIssue>();
        if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            return issues;
        }

        var seenAlerts = new HashSet<string>(StringComparer.Ordinal);
        var requestedBodyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(bodyName))
        {
            requestedBodyNames.Add(bodyName.Trim());
        }

        if (bodyNames != null)
        {
            foreach (string name in bodyNames)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    requestedBodyNames.Add(name.Trim());
                }
            }
        }

        string keyword = bodyKeyword?.Trim() ?? string.Empty;
        bool hasBodyFilter = requestedBodyNames.Count > 0 || keyword.Length > 0;
        var partdoc = (PartDoc)swModel;
        object[]? bodyObjects = (object[]?)partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
        IReadOnlyDictionary<string, string> resolvedBodyMaterialDisplays = bodyMaterialDisplays
            ?? (bodyObjects != null && (bodyObjects.Length > 1 || hasBodyFilter)
                ? asm2bom.ResolvePerBodyMaterialDisplay(swModel)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        if (bodyObjects != null)
        {
            for (int bodyIndex = 0; bodyIndex < bodyObjects.Length; bodyIndex++)
            {
                object bodyObject = bodyObjects[bodyIndex];
                if (bodyObject is not Body2 body)
                {
                    continue;
                }

                string currentBodyName = body.Name?.Trim() ?? string.Empty;
                if (hasBodyFilter
                    && ((requestedBodyNames.Count > 0 && !requestedBodyNames.Contains(currentBodyName))
                        || (requestedBodyNames.Count == 0
                            && (keyword.Length == 0
                                || currentBodyName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0))))
                {
                    continue;
                }

                if (!TryGetBodySheetMetalInfo(body, out double thicknessMm, out Feature? sheetMetalFeature))
                {
                    continue;
                }

                resolvedBodyMaterialDisplays.TryGetValue(currentBodyName, out string? bodyMaterialText);
                if (!TryGetNonStainlessIntegerPlateThicknessIssue(
                        swModel,
                        thicknessMm,
                        out string alertMessage,
                        out double suggestedIronThicknessMm,
                        bodyMaterialText))
                {
                    continue;
                }

                string currentBodyLabel = multi_body_drawing_views.GetBodyLabel(body, bodyIndex);
                string keyed = string.IsNullOrEmpty(currentBodyLabel) ? alertMessage : $"{currentBodyLabel}：{alertMessage}";
                if (!seenAlerts.Add(keyed))
                {
                    continue;
                }

                issues.Add(new NewDrwPlateThicknessIssue(
                    keyed,
                    Math.Round(thicknessMm, 2),
                    suggestedIronThicknessMm,
                    string.IsNullOrWhiteSpace(currentBodyLabel)
                        ? $"实体{bodyIndex + 1}"
                        : currentBodyLabel,
                    body,
                    sheetMetalFeature));
            }
        }

        if (issues.Count == 0 && !hasBodyFilter)
        {
            double thicknessMm = get_thickness.run(swModel);
            if (TryGetNonStainlessIntegerPlateThicknessIssue(
                    swModel,
                    thicknessMm,
                    out string alertMessage,
                    out double suggestedIronThicknessMm))
            {
                Feature? smFeat = FindFirstSheetMetalFeature(swModel);
                issues.Add(new NewDrwPlateThicknessIssue(
                    alertMessage,
                    Math.Round(thicknessMm, 2),
                    suggestedIronThicknessMm,
                    bodyLabel: "实体1",
                    body: null,
                    sheetMetalFeature: smFeat));
            }
        }

        return issues;
    }

    private static Feature? FindFirstSheetMetalFeature(ModelDoc2 swModel)
    {
        Feature? feat = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (feat != null && steps < 100_000)
        {
            steps++;
            if (string.Equals(feat.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
            {
                return feat;
            }

            feat = (Feature?)feat.GetNextFeature();
        }

        return null;
    }

    /// <summary>收集 new_drw 出图前的板厚/材质现货规格告警（无问题则返回空）。</summary>
    public static IReadOnlyList<string> CollectNewDrwPlateThicknessAlerts(
        ModelDoc2? swModel,
        string? bodyName = null,
        IReadOnlyList<string>? bodyNames = null,
        string? bodyKeyword = null,
        IReadOnlyDictionary<string, string>? bodyMaterialDisplays = null)
    {
        List<NewDrwPlateThicknessIssue> issues = CollectNewDrwPlateThicknessIssues(
            swModel,
            bodyName,
            bodyNames,
            bodyKeyword,
            bodyMaterialDisplays);
        if (issues.Count == 0)
        {
            return Array.Empty<string>();
        }

        return issues.Select(i => i.AlertMessage).ToArray();
    }

    /// <summary>new_drw 出图前：非不锈钢钣金遇无现货板厚时，让用户选改不锈钢或改最近铁板厚。true=已处理可继续，false=停止。</summary>
    public static bool ConfirmNonStainlessIntegerPlateThicknessForNewDrw(SldWorks swApp, ModelDoc2 swModel)
        => ConfirmNonStainlessIntegerPlateThicknessForNewDrw(swApp, swModel, out _);

    /// <summary>new_drw 出图前：非不锈钢钣金遇无现货板厚时，让用户选改不锈钢或改最近铁板厚。true=已处理可继续，false=停止。</summary>
    public static bool ConfirmNonStainlessIntegerPlateThicknessForNewDrw(
        SldWorks swApp,
        ModelDoc2 swModel,
        out string? blockedReason)
        => ConfirmNonStainlessIntegerPlateThicknessForNewDrw(
            swApp,
            swModel,
            null,
            null,
            null,
            null,
            out _,
            out blockedReason);

    /// <summary>只检查指定实体；多实体 newdrw 不得因为另一实体的板厚告警修改当前实体。</summary>
    public static bool ConfirmNonStainlessIntegerPlateThicknessForNewDrw(
        SldWorks swApp,
        ModelDoc2 swModel,
        string? bodyName,
        IReadOnlyList<string>? bodyNames,
        string? bodyKeyword,
        IReadOnlyDictionary<string, string>? bodyMaterialDisplays,
        out bool modelChanged,
        out string? blockedReason)
    {
        blockedReason = null;
        modelChanged = false;
        if (swApp == null || swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            return true;
        }

        List<NewDrwPlateThicknessIssue> issues = CollectNewDrwPlateThicknessIssues(
            swModel,
            bodyName,
            bodyNames,
            bodyKeyword,
            bodyMaterialDisplays);
        if (issues.Count == 0)
        {
            return true;
        }

        var suggestions = issues
            .Where(i => i.SuggestedIronThicknessMm > 1e-9)
            .Select(i => Math.Round(i.SuggestedIronThicknessMm, 2))
            .Distinct()
            .OrderBy(v => v)
            .ToList();
        string ironButtonText = suggestions.Count == 1
            ? $"改为铁 {suggestions[0]:F2}mm"
            : suggestions.Count > 1
                ? "改为铁现货板厚"
                : "改为铁板厚";

        string popupText = string.Join("\n", issues.Select(i => i.AlertMessage))
            + "\n\n请选择：改为不锈钢，或把板厚改成最近的铁现货规格。";
        Console.WriteLine("new_drw 板厚提醒：" + popupText);

        // 桥接抑制弹窗时默认停止，避免 TS 静默跳过或擅自改材质/板厚。
        bool? choice = BridgeAutomationContext.AskUserTwoButtonChoiceOrCancel(
            swApp,
            popupText,
            "改为不锈钢",
            ironButtonText,
            defaultWhenSuppressed: null,
            treatCloseAsFalse: false);

        if (choice == null)
        {
            blockedReason = string.Join("\n", issues.Select(i => i.AlertMessage))
                + "\n（未选择改材质/板厚，已停止出图）";
            Console.WriteLine("new_drw：用户取消板厚/材质选择，停止出图。");
            return false;
        }

        if (choice == true)
        {
            if (!TryApplyStainlessMaterialForNewDrw(swApp, swModel, out string? applyError))
            {
                blockedReason = "改为不锈钢失败：" + (applyError ?? "未知错误");
                Console.WriteLine("new_drw：" + blockedReason);
                return false;
            }

            Console.WriteLine("new_drw：已将材质改为不锈钢，继续出图。");
            modelChanged = true;
            return true;
        }

        if (suggestions.Count == 0)
        {
            blockedReason = string.Join("\n", issues.Select(i => i.AlertMessage))
                + "\n（无法计算最近铁现货板厚）";
            return false;
        }

        if (!TryApplyIronStockThicknessForNewDrw(swApp, swModel, issues, out string? thicknessError))
        {
            blockedReason = "改为铁板厚失败：" + (thicknessError ?? "未知错误");
            Console.WriteLine("new_drw：" + blockedReason);
            return false;
        }

        Console.WriteLine("new_drw：已将板厚改为铁现货规格，继续出图。");
        modelChanged = true;
        return true;
    }

    private static bool TryApplyStainlessMaterialForNewDrw(
        SldWorks swApp,
        ModelDoc2 swModel,
        out string? errorMessage)
    {
        if (!PartCustomProperties.TrySetMaterial(
                swApp,
                swModel,
                "201",
                out _,
                out _,
                out errorMessage))
        {
            return false;
        }

        BomCategoryCache.InvalidatePart(swModel.GetPathName());

        try
        {
            string partName = Path.GetFileNameWithoutExtension(swModel.GetPathName() ?? string.Empty);
            asm2bom.ComputeBomStylePartCategory(
                swModel,
                null,
                allowMaterialPropertyWrite: false,
                partName,
                allowTopologyVectorLookup: false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"new_drw：改不锈钢后回写材料属性失败：{ex.Message}");
        }

        PartCustomProperties.TrySavePartSilent(swModel, out _);
        return true;
    }

    private static bool TryApplyIronStockThicknessForNewDrw(
        SldWorks swApp,
        ModelDoc2 swModel,
        IReadOnlyList<NewDrwPlateThicknessIssue> issues,
        out string? errorMessage)
    {
        errorMessage = null;
        int updated = 0;
        int baseFlangeUpdated = 0;
        var appliedFeatureKeys = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<(string BodyLabel, Body2? Body, Feature Feat, double CurrentMm, double TargetMm)>();

        // 板厚修改严格绑定到产生告警的 body。不能再因为建议厚度相同而把零件内其它实体全部改掉。
        foreach (NewDrwPlateThicknessIssue issue in issues)
        {
            if (issue.SuggestedIronThicknessMm <= 1e-9)
            {
                continue;
            }

            Feature? smFeat = issue.SheetMetalFeature;
            if (smFeat == null && issue.Body != null)
            {
                smFeat = FindBodySheetMetalFeature(issue.Body);
            }

            if (smFeat == null && issue.Body == null)
            {
                smFeat = FindFirstSheetMetalFeature(swModel);
            }

            if (smFeat == null)
            {
                continue;
            }

            string featKey = SafeFeatureKey(smFeat);
            if (!appliedFeatureKeys.Add(featKey))
            {
                continue;
            }

            targets.Add((
                issue.BodyLabel,
                issue.Body,
                smFeat,
                issue.CurrentThicknessMm,
                Math.Round(issue.SuggestedIronThicknessMm, 2)));
        }

        if (targets.Count == 0)
        {
            errorMessage = "未找到钣金特征，无法改板厚";
            return false;
        }

        foreach ((string bodyLabel, Body2? body, Feature smFeat, double _, double targetMm) in targets)
        {
            int bodyBaseFlangeUpdated = TrySetBaseFlangeThicknessForBody(
                swModel,
                body,
                targetMm,
                bodyLabel,
                out string? baseFlangeLog);
            baseFlangeUpdated += bodyBaseFlangeUpdated;
            if (!string.IsNullOrWhiteSpace(baseFlangeLog))
            {
                Console.WriteLine(baseFlangeLog);
            }

            if (!TrySetSheetMetalThicknessMm(swModel, smFeat, targetMm, out string? setError))
            {
                errorMessage = setError ?? $"设置板厚 {targetMm:F2}mm 失败";
                return false;
            }

            updated++;
            Console.WriteLine(
                $"new_drw：实体「{bodyLabel}」钣金「{smFeat.Name}」板厚 → {targetMm:F2} mm（仅修改当前实体）");
        }

        try
        {
            swModel.ForceRebuild3(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"new_drw：改板厚后重建失败：{ex.Message}");
        }

        // 重建后逐实体校验；失败重试时仍只触碰该实体的基体法兰。
        foreach ((string bodyLabel, Body2? body, Feature smFeat, double _, double targetMm) in targets)
        {
            if (!TryReadSheetMetalFeatureThicknessMm(smFeat, out double actualMm)
                || Math.Abs(actualMm - targetMm) > 0.05)
            {
                TrySetBaseFlangeThicknessForBody(swModel, body, targetMm, bodyLabel, out _);
                TrySetSheetMetalThicknessMm(swModel, smFeat, targetMm, out _);
                try { swModel.ForceRebuild3(false); } catch { /* ignore */ }

                if (!TryReadSheetMetalFeatureThicknessMm(smFeat, out actualMm)
                    || Math.Abs(actualMm - targetMm) > 0.05)
                {
                    LogSheetMetalThicknessDrivers(swModel);
                    errorMessage =
                        $"改板厚后重建校验失败：实体「{bodyLabel}」钣金「{smFeat.Name}」现为 {(TryReadSheetMetalFeatureThicknessMm(smFeat, out double left) ? left.ToString("F2") : "?")}mm，期望 {targetMm:F2}mm"
                        + "（请确认该实体的基体法兰是否同步）";
                    return false;
                }
            }

            Console.WriteLine(
                $"new_drw：实体「{bodyLabel}」钣金「{smFeat.Name}」重建后板厚={actualMm:F2} mm（已校验）");
        }

        if (updated == 0 && baseFlangeUpdated == 0)
        {
            errorMessage = "没有可修改的钣金/基体法兰板厚";
            return false;
        }

        try
        {
            fix_bends_kcheck.Run(swApp, swModel, verboseLog: false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"new_drw：改板厚后 K 修正失败：{ex.Message}");
        }

        BomCategoryCache.InvalidatePart(swModel.GetPathName());
        Console.WriteLine("new_drw：改板厚完成，仅更新告警实体的板厚，不写入共享材料属性。");

        PartCustomProperties.TrySavePartSilent(swModel, out _);
        return true;
    }

    private static Feature? FindBodySheetMetalFeature(Body2 body)
    {
        try
        {
            if (body.GetFeatures() is not object[] features)
            {
                return null;
            }

            foreach (object featureObject in features)
            {
                if (featureObject is Feature feature
                    && string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return feature;
                }
            }
        }
        catch
        {
            // ignored
        }

        return null;
    }

    private static string SafeFeatureKey(Feature feature)
    {
        try
        {
            return feature.GetID().ToString() + "@" + (feature.Name ?? string.Empty);
        }
        catch
        {
            return (feature.Name ?? string.Empty) + "@" + feature.GetHashCode();
        }
    }

    private static int TrySetBaseFlangeThicknessForBody(
        ModelDoc2 swModel,
        Body2? body,
        double thicknessMm,
        string bodyLabel,
        out string? logMessage)
    {
        logMessage = null;
        if (body == null)
        {
            // 只有无法关联实体的单实体兼容回退才允许扫全局；多实体告警均带 Body。
            return TrySetAllBaseFlangeThicknessMm(swModel, thicknessMm, out logMessage);
        }

        try
        {
            if (body.GetFeatures() is not object[] features)
            {
                return 0;
            }

            int updated = 0;
            var names = new List<string>();
            foreach (object featureObject in features)
            {
                if (featureObject is not Feature feature
                    || !BaseFlangeTypeNames.Contains(feature.GetTypeName2() ?? string.Empty))
                {
                    continue;
                }

                if (!TrySetBaseFlangeThicknessMm(swModel, feature, thicknessMm, out string? error))
                {
                    if (!string.IsNullOrWhiteSpace(error))
                    {
                        Console.WriteLine($"new_drw：实体「{bodyLabel}」基体法兰「{feature.Name}」改板厚失败：{error}");
                    }
                    continue;
                }

                updated++;
                names.Add(feature.Name ?? "?");
            }

            if (updated > 0)
            {
                logMessage = $"new_drw：实体「{body.Name}」已改基体法兰板厚→{Math.Round(thicknessMm, 2):F2}mm：{string.Join("、", names)}";
            }

            return updated;
        }
        catch (Exception ex)
        {
            logMessage = $"new_drw：实体「{bodyLabel}」基体法兰扫描失败：{ex.Message}";
            return 0;
        }
    }

    private static IEnumerable<Feature> EnumerateSheetMetalFeatures(ModelDoc2 swModel)
    {
        Feature? feat = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (feat != null && steps < 100_000)
        {
            steps++;
            if (string.Equals(feat.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
            {
                yield return feat;
            }

            feat = (Feature?)feat.GetNextFeature();
        }
    }

    private static readonly HashSet<string> BaseFlangeTypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "BaseFlange",
        "SMBaseFlange",
        "BaseFlangeFeature",
    };

    /// <summary>
    /// 改零件内全部基体法兰板厚。多实体钣金常见「基体法兰控厚、钣金特征只是镜像」，
    /// 只改钣金时 Rebuild 会弹回旧板厚。
    /// </summary>
    private static int TrySetAllBaseFlangeThicknessMm(
        ModelDoc2 swModel,
        double thicknessMm,
        out string? logMessage)
    {
        logMessage = null;
        double targetMm = Math.Round(thicknessMm, 2);
        int updated = 0;
        var names = new List<string>();

        foreach (Feature feat in EnumerateFeaturesByTypeNames(swModel, BaseFlangeTypeNames))
        {
            if (!TrySetBaseFlangeThicknessMm(swModel, feat, targetMm, out string? err))
            {
                if (!string.IsNullOrWhiteSpace(err))
                {
                    Console.WriteLine($"new_drw：基体法兰「{feat.Name}」改板厚失败：{err}");
                }

                continue;
            }

            updated++;
            names.Add(feat.Name ?? "?");
        }

        if (updated > 0)
        {
            logMessage = $"new_drw：已改基体法兰板厚→{targetMm:F2}mm：{string.Join("、", names)}";
        }
        else if (names.Count == 0)
        {
            // 扫描一下是否根本没有基体法兰，便于对照日志
            int any = 0;
            foreach (Feature _ in EnumerateFeaturesByTypeNames(swModel, BaseFlangeTypeNames))
            {
                any++;
            }

            if (any == 0)
            {
                logMessage = "new_drw：零件无基体法兰特征，仅改钣金特征板厚";
            }
        }

        return updated;
    }

    private static bool TrySetBaseFlangeThicknessMm(
        ModelDoc2 swModel,
        Feature feat,
        double thicknessMm,
        out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (feat.GetDefinition() is not BaseFlangeFeatureData data)
            {
                errorMessage = "定义不是 BaseFlangeFeatureData";
                return false;
            }

            bool accessed = false;
            try { accessed = data.AccessSelections(swModel, null); } catch { /* ignore */ }

            try { data.UseGaugeTable = false; } catch { /* ignore */ }
            try { data.OverrideThickness = true; } catch { /* ignore */ }
            data.Thickness = thicknessMm / 1000.0;

            if (!feat.ModifyDefinition(data, swModel, null))
            {
                try { data.ReleaseSelectionAccess(); } catch { /* ignore */ }
                errorMessage = "ModifyDefinition 失败";
                return false;
            }

            if (!accessed)
            {
                Console.WriteLine($"new_drw：基体法兰「{feat.Name}」AccessSelections=false，已仍提交 Thickness");
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static IEnumerable<Feature> EnumerateFeaturesByTypeNames(
        ModelDoc2 swModel,
        HashSet<string> typeNames)
    {
        Feature? feat = (Feature?)swModel.FirstFeature();
        int steps = 0;
        while (feat != null && steps < 100_000)
        {
            steps++;
            string typeName = feat.GetTypeName2() ?? string.Empty;
            if (typeNames.Contains(typeName))
            {
                yield return feat;
            }

            // 子特征也扫（基体法兰有时挂在实体文件夹下）
            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            int subSteps = 0;
            while (sub != null && subSteps < 10_000)
            {
                subSteps++;
                string subType = sub.GetTypeName2() ?? string.Empty;
                if (typeNames.Contains(subType))
                {
                    yield return sub;
                }

                sub = (Feature?)sub.GetNextSubFeature();
            }

            feat = (Feature?)feat.GetNextFeature();
        }
    }

    private static bool TrySetSheetMetalThicknessMm(
        ModelDoc2 swModel,
        Feature smFeat,
        double thicknessMm,
        out string? errorMessage)
    {
        errorMessage = null;
        double targetMm = Math.Round(thicknessMm, 2);
        if (targetMm <= 0.1)
        {
            errorMessage = "目标板厚无效";
            return false;
        }

        try
        {
            if (smFeat.GetDefinition() is not SheetMetalFeatureData data)
            {
                errorMessage = $"钣金特征「{smFeat.Name}」无法读取定义";
                return false;
            }

            bool accessed = false;
            try
            {
                accessed = data.AccessSelections(swModel, null);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"new_drw：钣金「{smFeat.Name}」AccessSelections 异常：{ex.Message}");
            }

            if (!accessed)
            {
                Console.WriteLine($"new_drw：钣金「{smFeat.Name}」AccessSelections 返回 false，仍尝试改板厚");
            }

            try { data.SetUseGaugeTable(false, string.Empty); } catch { /* ignore */ }
            try { data.SetOverrideDefaultParameter2(1, true); } catch { /* ignore */ }

            data.Thickness = targetMm / 1000.0;

            if (Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    targetMm,
                    90.0,
                    1.0,
                    out _,
                    out double deductionMm,
                    out _,
                    out _,
                    swModel))
            {
                CustomBendAllowance? cba = data.GetCustomBendAllowance();
                if (cba != null)
                {
                    cba.Type = 4;
                    cba.BendDeduction = deductionMm / 1000.0;
                    data.SetCustomBendAllowance(cba);
                }
            }

            if (!smFeat.ModifyDefinition(data, swModel, null))
            {
                try { data.ReleaseSelectionAccess(); } catch { /* ignore */ }
                errorMessage = $"钣金特征「{smFeat.Name}」ModifyDefinition 失败";
                return false;
            }

            // 只改特征 Thickness，不改任何标注/草图尺寸
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool TryReadSheetMetalFeatureThicknessMm(Feature smFeat, out double thicknessMm)
    {
        thicknessMm = 0;
        try
        {
            if (smFeat?.GetDefinition() is not SheetMetalFeatureData data || data.Thickness <= 1e-12)
            {
                return false;
            }

            thicknessMm = Math.Round(data.Thickness * 1000.0, 2);
            return thicknessMm > 0.1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>校验失败时打印钣金/基体法兰板厚，便于对照谁在把板厚弹回（只读，不改尺寸）。</summary>
    private static void LogSheetMetalThicknessDrivers(ModelDoc2 swModel)
    {
        try
        {
            Console.WriteLine("new_drw：板厚驱动诊断 ———");
            Feature? feat = (Feature?)swModel.FirstFeature();
            int steps = 0;
            while (feat != null && steps < 100_000)
            {
                steps++;
                string typeName = feat.GetTypeName2() ?? "";
                if (string.Equals(typeName, "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    TryReadSheetMetalFeatureThicknessMm(feat, out double t);
                    Console.WriteLine($"  SheetMetal「{feat.Name}」Thickness={t:F2}mm");
                }
                else if (BaseFlangeTypeNames.Contains(typeName))
                {
                    double t = 0;
                    try
                    {
                        if (feat.GetDefinition() is BaseFlangeFeatureData bf && bf.Thickness > 1e-12)
                        {
                            t = Math.Round(bf.Thickness * 1000.0, 2);
                        }
                    }
                    catch
                    {
                        // ignore
                    }

                    Console.WriteLine($"  BaseFlange「{feat.Name}」type={typeName} Thickness={t:F2}mm");
                }

                feat = (Feature?)feat.GetNextFeature();
            }

            Console.WriteLine("new_drw：板厚驱动诊断 ——— 结束");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"new_drw：板厚驱动诊断失败：{ex.Message}");
        }
    }

    /// <param name="quiet">为 true 时不向控制台输出（供 fix_bends_kcheck 等静默判断）。</param>
    /// <param name="kCheckErrorSink">非空时追加本条折弯的 K 检查错误说明（与输出窗口文案一致）。</param>
    /// <param name="modelForMaterial">非空时用于识别 SPCC/冷轧材料，以应用整数板厚查表映射。</param>
    public static bool Process_CustomBendAllowance(string modelname, CustomBendAllowance swCustBend, double BendRadius,
        string FeatureName, double thickness, double angle, bool quiet = false, List<string>? kCheckErrorSink = null,
        ModelDoc2? modelForMaterial = null)
    {
        BendAllowanceSnapshot? snap = BendAllowanceSnapshot.TryFrom(swCustBend);
        return Process_CustomBendAllowance(
            modelname,
            snap,
            BendRadius,
            FeatureName,
            thickness,
            angle,
            quiet,
            kCheckErrorSink,
            modelForMaterial);
    }

    private static bool Process_CustomBendAllowance(
        string modelname,
        BendAllowanceSnapshot? snap,
        double BendRadius,
        string FeatureName,
        double thickness,
        double angle,
        bool quiet = false,
        List<string>? kCheckErrorSink = null,
        ModelDoc2? modelForMaterial = null)
    {
        void KcLog(string line)
        {
            if (!quiet)
            {
                Console.WriteLine(line);
            }
        }

        void Err(string line)
        {
            KcLog(line);
            kCheckErrorSink?.Add(line);
        }

        if (snap == null)
        {
            Err($"k 因子错误，{modelname}+{FeatureName}，CustomBendAllowance 为空或 COM 引用已失效。");
            return true;
        }

        var debuct_factor = snap.Value.BendDeductionMm;
        var allow_factor = snap.Value.BendAllowanceMm;
        double bendradius_limit = Type4BendTable.KcheckBendRadiusLimitMm;

        // 检查大半径折弯的 K 因子设置 (R>=2mm 时必须使用 Type=2 且 KFactor=0.5)
        if (BendRadius >= bendradius_limit)
        {
            bool isTypeInvalid = snap.Value.Type != 2;
            bool isKFactorInvalid = snap.Value.Type == 2 && snap.Value.KFactor != 0.5;
            
            if (isTypeInvalid || isKFactorInvalid)
            {
                string reason = isTypeInvalid ? "未使用 K 因子类型" : "K 因子不等于 0.5";
                Err($"k 因子错误，{modelname}+{FeatureName},原因:{reason},当前值：Type={snap.Value.Type}, K 因子={snap.Value.KFactor}");
                return true;
            }

            KcDetailLog(quiet, "      扣除倍数      = " + debuct_factor);
            KcDetailLog(quiet, "      补偿换扣除 = " + allow_factor);
            KcSuccessLog(quiet, $"k因子正确,{modelname}+{FeatureName}");
            return false;
        }

        else if (Math.Abs(angle - 90) > Type4BendTable.KcheckAngle90TolDeg && !IsNon90KFactorExact(snap.Value.KFactor))
        {
            Err($"非 90 度折弯，k 因子错误，{modelname}+{FeatureName},触发条件：角度≠90°且 K 因子必须等于 {KcheckNon90RequiredK},当前值：角度={angle}°, K 因子={snap.Value.KFactor}");
            return true;
        }

        else if (snap.Value.Type == 4)
        {
            // Type=4：仅按表校验“折弯扣除”(BendDeduction)，未命中板厚时取最近板厚。
            // 板厚未落在表列上时：约 90° 且 R<6 对扣除用「板厚×1.7」mm（非 90°、大半径等仍用最近表列扣除）。
            const double tableTolMm = 0.2;
            if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    thickness,
                    angle,
                    BendRadius,
                    out var tableThickness,
                    out var expectDeduction,
                    out var scaleOffTable17,
                    out var spccIntegerMap,
                    modelForMaterial))
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=4 但无法加载扣除表 (请部署 type4_deduction_table.json 与 share.dll 同目录)。");
                return true;
            }

            if (Math.Abs(debuct_factor - expectDeduction) > tableTolMm)
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=4 折弯扣除与表不一致：最近表列板厚 {tableThickness:F2}mm 对应扣除≈{expectDeduction:F2}mm{FormatDeductionRuleNote(thickness, tableThickness, scaleOffTable17, spccIntegerMap)}（{Type4BendTable.DescribeMaterialForKcheck(modelForMaterial)}），当前 {debuct_factor:F2}mm");
                return true;
            }

            KcDetailLog(quiet, "      材料识别       = " + Type4BendTable.DescribeMaterialForKcheck(modelForMaterial));
            KcDetailLog(quiet, "      扣除(期望)   = " + expectDeduction);
            KcSuccessLog(quiet, $"k因子正确,{modelname}+{FeatureName}");
            return false;
        }


        else if (snap.Value.Type == 3)
        {
            // Type=3：补偿(mm)=2*板厚-表中扣除+2*半径，扣除按最近板厚取值。
            const double tableTolMm = 0.2;
            if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    thickness,
                    angle,
                    BendRadius,
                    out var tableThickness,
                    out var deductionUse,
                    out var scaleOffTable17,
                    out var spccIntegerMap,
                    modelForMaterial))
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=3 但无法加载扣除表 (请部署 type4_deduction_table.json 与 share.dll 同目录)。");
                return true;
            }

            double expectAllow = 2.0 * thickness - deductionUse + 2.0 * BendRadius;
            if (Math.Abs(allow_factor - expectAllow) > tableTolMm)
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=3 补偿与公式不一致：最近表列板厚 {tableThickness:F2}mm，补偿≈2×{thickness:F2}-{deductionUse:F2}+2×{BendRadius:F2}={expectAllow:F2}mm{FormatDeductionRuleNote(thickness, tableThickness, scaleOffTable17, spccIntegerMap)}，当前 {allow_factor:F2}mm");
                return true;
            }

            KcDetailLog(quiet, "      扣除(期望)   = " + deductionUse);
            KcDetailLog(quiet, "      补偿(公式)  = " + expectAllow);
            KcSuccessLog(quiet, $"k因子正确,{modelname}+{FeatureName}");
            return false;
        }
        else if (BendRadius < bendradius_limit && snap.Value.Type == 2 && Math.Abs(snap.Value.KFactor - 0.35) > 0.05)
        {
            Err($"k 因子错误，{modelname}+{FeatureName},触发条件：R<{BendRadius}mm 且 Type=2 且 K 因子超出范围 [0.3-0.4],当前值：{snap.Value.KFactor}");
            return true;
        }

        

     
        else
        {
            KcDetailLog(quiet, "      扣除倍数      = " + debuct_factor);
            KcDetailLog(quiet, "      补偿换扣除 = " + allow_factor);
        
            KcSuccessLog(quiet, $"k因子正确,{modelname}+{FeatureName}");
            return false;
        }
    }

    const bool KcheckVerboseLog = false;

    private static void KcDetailLog(bool quiet, string line)
    {
        if (!quiet && KcheckVerboseLog)
        {
            Console.WriteLine(line);
        }
    }

    private static void KcSuccessLog(bool quiet, string line)
    {
        if (!quiet && KcheckVerboseLog)
        {
            Console.WriteLine(line);
        }
    }

    private static string FormatDeductionRuleNote(
        double partThicknessMm,
        double tableThicknessMm,
        bool scaleOffTable17,
        bool spccIntegerMap)
    {
        if (spccIntegerMap)
        {
            return $"（SPCC 整数板厚 {partThicknessMm:F2}mm：查 {tableThicknessMm:F2}mm 表列）";
        }

        return scaleOffTable17 ? "（板厚非表列：板厚×1.7）" : string.Empty;
    }

    public static void PrintBendDebug(CustomBendAllowance swCustBend, double thickness, double bendRadius, double angle)
    {
        BendAllowanceSnapshot? snap = BendAllowanceSnapshot.TryFrom(swCustBend);
        if (snap == null)
        {
            Console.WriteLine("      (折弯系数 COM 引用已失效，跳过明细)");
            return;
        }

        PrintBendDebug(snap.Value, thickness, bendRadius, angle, useDefaultBendAllowance: false);
    }

    private static void PrintBendDebug(
        BendAllowanceSnapshot snap,
        double thickness,
        double bendRadius,
        double angle,
        bool useDefaultBendAllowance)
    {
        if (!KcheckVerboseLog)
        {
            return;
        }

        Console.WriteLine("      BendAllowance    = " + snap.BendAllowanceMm + " mm");
        Console.WriteLine("      BendDeduction    = " + snap.BendDeductionMm + " mm");
        Console.WriteLine("      BendTableFile    = " + snap.BendTableFile);
        Console.WriteLine("      KFactor          = " + snap.KFactor);
        Console.WriteLine("      Type             = " + snap.Type);
        Console.WriteLine("      UseDefault       = " + useDefaultBendAllowance);
        Console.WriteLine("      thickness            = " + thickness);
        Console.WriteLine("      Radius = " + bendRadius + " mm");
        Console.WriteLine("      angle = " + angle + "°");
    }
  
    private static bool TryGetBodySheetMetalInfo(
        Body2 body,
        out double thicknessMm,
        out Feature? sheetMetalFeature)
    {
        thicknessMm = 0;
        sheetMetalFeature = null;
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

            if (feature.GetDefinition() is not SheetMetalFeatureData smData || smData.Thickness <= 1e-12)
            {
                return false;
            }

            thicknessMm = smData.Thickness * 1000.0;
            sheetMetalFeature = feature;
            return true;
        }

        return false;
    }

    private static void ForEachLinearSubFeature(Feature top, Action<Feature> onSub)
    {
        const int maxSteps = 100_000;
        int steps = 0;
        Feature? sub = (Feature?)top.GetFirstSubFeature();
        while (sub != null && steps < maxSteps)
        {
            steps++;
            onSub(sub);
            sub = (Feature?)sub.GetNextSubFeature();
        }
    }

    /// <summary>
    /// 检查单处折弯；始终从 OneBend 读取折弯系数（与 fix_bends_kcheck 探测一致），避免误读 body SheetMetal 默认而漏掉自定义 4.6 等。
    /// </summary>
    public static bool Process_OneBend(
        ModelDoc2 swModel,
        Feature swFeat,
        double thicknessMm,
        Feature? bodySheetMetalFeature,
        string featureNameLog,
        List<string>? kCheckErrorSink = null)
    {
        OneBendFeatureData swOneBend = (OneBendFeatureData)swFeat.GetDefinition();
        double angle = Math.Round(swOneBend.BendAngle * 180.0 / Math.PI, 2);
        double bendRadiusMm = swOneBend.BendRadius * 1000.0;
        bool useDefault = swOneBend.UseDefaultBendAllowance;
        CustomBendAllowance? swCustBend = swOneBend.GetCustomBendAllowance();

        BendAllowanceSnapshot? snap = BendAllowanceSnapshot.TryFrom(swCustBend);
        if (KcheckVerboseLog)
        {
            Console.WriteLine("    +" + featureNameLog);
            if (snap != null)
            {
                PrintBendDebug(snap.Value, thicknessMm, bendRadiusMm, angle, useDefault);
            }
        }

        return Process_CustomBendAllowance(
            swModel.GetTitle(),
            snap,
            bendRadiusMm,
            featureNameLog,
            thicknessMm,
            angle,
            quiet: false,
            kCheckErrorSink,
            swModel);
    }


    static public CheckResult RunWithStats(
        SldWorks swApp,
        ModelDoc2 swModel,
        List<string>? errorMessageSink = null,
        bool quiet = false)
    {
        CheckResult result = new CheckResult();

        // 检查是否为零件文档
        if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            if (!quiet)
            {
                Console.WriteLine($"跳过非零件文档: {swModel.GetTitle()} (类型: {swModel.GetType()})");
            }

            return result;
        }
        
        var partdoc = (PartDoc)swModel;
        string modelName = swModel.GetTitle();

        // 按 Body 遍历：先取实体 body，再在 body 内遍历特征（与 exportdwg2_body / benddim 一致）
        object[] bodyObjects = (object[])partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
        if (bodyObjects == null || bodyObjects.Length == 0)
        {
            Debug.WriteLine($"零件 '{modelName}' 没有可检查的实体 body");
            return result;
        }

        bool hasSheetMetalBody = false;
        int bendCount = 0;
        int errorCount = 0;
        bool materialKcheckLogged = false;
        var seenBendKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (object bodyObject in bodyObjects)
        {
            if (bodyObject is not Body2 body)
            {
                continue;
            }

            if (!TryGetBodySheetMetalInfo(body, out double thicknessMm, out Feature? bodySheetMetalFeature))
            {
                continue;
            }

            hasSheetMetalBody = true;
            result.IsSheetMetal = true;

            if (!materialKcheckLogged)
            {
                if (!quiet)
                {
                    Console.WriteLine("K因子检查材料识别：" + Type4BendTable.DescribeMaterialForKcheck(swModel));
                }

                materialKcheckLogged = true;
            }

            if (TryGetPoint75ThicknessSuggestion(thicknessMm, swModel, out _))
            {
                string reminder =
                    $"板厚提醒：{modelName}+{body.Name} 当前板厚 {Math.Round(thicknessMm, 2)}mm 为整数，请确认材质是不是不锈钢。";
                if (!quiet)
                {
                    Console.WriteLine(reminder);
                }

                result.WarningCount++;
            }

            Debug.WriteLine($"开始检查钣金 body: {modelName}+{body.Name}, 厚度: {thicknessMm}mm");

            object[]? features = (object[]?)body.GetFeatures();
            if (features == null || features.Length == 0)
            {
                continue;
            }

            string bodyName = body.Name ?? string.Empty;
            foreach (object featureObject in features)
            {
                if (featureObject is not Feature swFeature)
                {
                    continue;
                }

                ForEachLinearSubFeature(swFeature, swSubFeat =>
                {
                    try
                    {
                        if (swSubFeat.GetDefinition() is not OneBendFeatureData)
                        {
                            return;
                        }
                    }
                    catch
                    {
                        return;
                    }

                    string bendKey = $"{bodyName}\0{swFeature.Name ?? ""}\0{swSubFeat.Name ?? ""}";
                    if (!seenBendKeys.Add(bendKey))
                    {
                        return;
                    }

                    bendCount++;
                    string featureNameLog = string.IsNullOrEmpty(bodyName)
                        ? $"{swFeature.Name}+{swSubFeat.Name}"
                        : $"{bodyName}+{swFeature.Name}+{swSubFeat.Name}";
                    try
                    {
                        bool hasError = Process_OneBend(
                            swModel,
                            swSubFeat,
                            thicknessMm,
                            bodySheetMetalFeature,
                            featureNameLog,
                            errorMessageSink);
                        if (hasError)
                        {
                            errorCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        errorCount++;
                        string exLine = $"检查折弯特征 '{featureNameLog}' 时出错: {ex.Message}";
                        Console.WriteLine(exLine);
                        errorMessageSink?.Add(exLine);
                    }
                });
            }
        }

        if (!hasSheetMetalBody)
        {
            Debug.WriteLine($"零件 '{modelName}' 不是钣金件，跳过检查");
            return result;
        }

        if (!quiet && !KcheckVerboseLog && bendCount > 0)
        {
            Console.WriteLine(
                $"K因子检查完成：{modelName} 共 {bendCount} 处折弯，错误 {errorCount} 处");
        }
        
        Debug.WriteLine($"零件 '{modelName}' 检查完成: 共 {bendCount} 个折弯特征, {errorCount} 个错误");
        result.BendCount = bendCount;
        result.ErrorCount = errorCount;
        return result;
    }

    /// <summary>统计零件钣金 OneBend 折弯数（与 K 检查枚举一致，不执行 K 校验）。</summary>
    public static int CountSheetMetalBends(ModelDoc2? swModel)
    {
        if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            return 0;
        }

        var partdoc = (PartDoc)swModel;
        object[]? bodyObjects = partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
        if (bodyObjects == null || bodyObjects.Length == 0)
        {
            return 0;
        }

        int bendCount = 0;
        foreach (object bodyObject in bodyObjects)
        {
            if (bodyObject is Body2 body)
            {
                bendCount += CountSheetMetalBendsOnBody(body);
            }
        }

        return bendCount;
    }

    /// <summary>统计指定 solid body 的 OneBend 折弯数（多实体零件平板型式检查用）。</summary>
    public static int CountSheetMetalBendsForBody(ModelDoc2? swModel, string bodyName)
    {
        if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART
            || string.IsNullOrWhiteSpace(bodyName))
        {
            return CountSheetMetalBends(swModel);
        }

        var partdoc = (PartDoc)swModel;
        string target = bodyName.Trim();
        object[]? bodyObjects = partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
        if (bodyObjects == null)
        {
            return 0;
        }

        foreach (object bodyObject in bodyObjects)
        {
            if (bodyObject is not Body2 body)
            {
                continue;
            }

            if (!string.Equals(body.Name?.Trim(), target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return CountSheetMetalBendsOnBody(body);
        }

        return 0;
    }

    static int CountSheetMetalBendsOnBody(Body2 body)
    {
        if (!TryGetBodySheetMetalInfo(body, out _, out _))
        {
            return 0;
        }

        object[]? features = body.GetFeatures() as object[];
        if (features == null)
        {
            return 0;
        }

        int bendCount = 0;
        var seenBendKeys = new HashSet<string>(StringComparer.Ordinal);
        string bodyName = body.Name ?? string.Empty;
        foreach (object featureObject in features)
        {
            if (featureObject is not Feature swFeature)
            {
                continue;
            }

            ForEachLinearSubFeature(swFeature, swSubFeat =>
            {
                try
                {
                    if (swSubFeat.GetDefinition() is not OneBendFeatureData)
                    {
                        return;
                    }
                }
                catch
                {
                    return;
                }

                string bendKey = $"{bodyName}\0{swFeature.Name ?? ""}\0{swSubFeat.Name ?? ""}";
                if (seenBendKeys.Add(bendKey))
                {
                    bendCount++;
                }
            });
        }

        return bendCount;
    }

    static public int run(SldWorks swApp, ModelDoc2 swModel, bool quiet = false)
    {
        CheckResult result = RunWithStats(swApp, swModel, quiet: quiet);
        if (result.ErrorCount > 0 && swApp != null && swModel != null)
        {
            BridgeAutomationContext.NotifyUserAutoClose(
                swApp,
                $"K因子检查发现 {result.ErrorCount} 个错误，请查看输出窗口详情。");
        }

        return result.BendCount;
    }
}

/// <summary>Type=4 板厚→扣除 (mm)，来自 type4_deduction_table.json；未命中时取最近板厚。</summary>
internal static class Type4BendTable
{
    internal enum MaterialKcheckKind
    {
        Unknown,
        SpccColdRolled,
        Stainless,
    }

    internal readonly struct MaterialKcheckInfo
    {
        public MaterialKcheckInfo(string swMaterialName, MaterialKcheckKind kind)
        {
            SwMaterialName = swMaterialName;
            Kind = kind;
        }

        public string SwMaterialName { get; }
        public MaterialKcheckKind Kind { get; }
    }

    /// <summary>读取 K 检查用的材料判定（仅设计树材料库 GetMaterialPropertyName2，不读自定义属性）。</summary>
    public static MaterialKcheckInfo GetMaterialKcheckInfo(ModelDoc2? model)
    {
        if (model == null || model.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            return new MaterialKcheckInfo(string.Empty, MaterialKcheckKind.Unknown);
        }

        if (!TryGetDesignTreeMaterialText((PartDoc)model, out string swCombined, out string materialName, out string materialDb))
        {
            return new MaterialKcheckInfo(string.Empty, MaterialKcheckKind.Unknown);
        }

        if (MaterialTextIsStainless($"{materialName} {materialDb}"))
        {
            return new MaterialKcheckInfo(swCombined, MaterialKcheckKind.Stainless);
        }

        if (MaterialTextIsSpccColdRolled($"{materialName} {materialDb}"))
        {
            return new MaterialKcheckInfo(swCombined, MaterialKcheckKind.SpccColdRolled);
        }

        return new MaterialKcheckInfo(swCombined, MaterialKcheckKind.Unknown);
    }

    /// <summary>设计树右键「编辑材料」对应的材料名称与库名。</summary>
    private static bool TryGetDesignTreeMaterialText(
        PartDoc part,
        out string combinedText,
        out string materialName,
        out string materialDb)
    {
        combinedText = string.Empty;
        materialName = string.Empty;
        materialDb = string.Empty;

        ModelDoc2 model = (ModelDoc2)part;
        string config = "Default";
        try
        {
            config = model.ConfigurationManager?.ActiveConfiguration?.Name ?? "Default";
        }
        catch
        {
            // 部分 COM 状态下 ActiveConfiguration 不可用，回退 Default。
        }

        materialName = part.GetMaterialPropertyName2(config, out materialDb) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(materialName)
            && !string.Equals(config, "Default", StringComparison.OrdinalIgnoreCase))
        {
            materialName = part.GetMaterialPropertyName2("Default", out materialDb) ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(materialName))
        {
            return false;
        }

        combinedText = string.IsNullOrWhiteSpace(materialDb)
            ? materialName
            : $"{materialName} ({materialDb})";
        return true;
    }

    public static string DescribeMaterialForKcheck(ModelDoc2? model)
    {
        MaterialKcheckInfo info = GetMaterialKcheckInfo(model);
        string swText = string.IsNullOrEmpty(info.SwMaterialName) ? "(未指定)" : info.SwMaterialName;
        string kindText = info.Kind switch
        {
            MaterialKcheckKind.SpccColdRolled => "SPCC/冷轧铁",
            MaterialKcheckKind.Stainless => "不锈钢",
            _ => "未识别",
        };
        return $"设计树材料={swText}，判定={kindText}";
    }

    /// <summary>与表列板厚视为一致的最大偏差 (mm)。</summary>
    public const double ThicknessOnTableTolMm = 0.05;

    /// <summary>与 <see cref="checkk_factor.Process_CustomBendAllowance"/> 中大半径分支阈值一致 (mm)。</summary>
    public const double KcheckBendRadiusLimitMm = 6.0;

    /// <summary>与 kcheck 中「约 90°」容差一致 (deg)。</summary>
    public const double KcheckAngle90TolDeg = 0.5;

    /// <summary>
    /// 先按零件板厚取最近表列；SPCC 整数板厚 2/3/4 查 1.8/2.75/3.75 表列；
    /// 其余板厚非表列且约 90°、R&lt;6 时扣除用「零件板厚×1.7」mm，否则用表列扣除 (mm)。
    /// </summary>
    public static bool TryGetKcheckExpectedBendDeductionMm(
        double partThicknessMm,
        double angleDeg,
        double bendRadiusMm,
        out double nearestTableThicknessMm,
        out double expectedDeductionMm,
        out bool scaledOffTable17x,
        out bool spccIntegerTableMap,
        ModelDoc2? modelForMaterial = null)
    {
        nearestTableThicknessMm = 0;
        expectedDeductionMm = 0;
        scaledOffTable17x = false;
        spccIntegerTableMap = false;
        if (!TryGetNearest(partThicknessMm, out nearestTableThicknessMm, out double baseDeductionMm))
        {
            return false;
        }

        if (IsSpccColdRolledMaterial(modelForMaterial)
            && bendRadiusMm < KcheckBendRadiusLimitMm
            && Math.Abs(angleDeg - 90.0) <= KcheckAngle90TolDeg
            && TryGetSpccIntegerMappedTableThickness(partThicknessMm, out double mappedTableThicknessMm)
            && TryGetDeductionForTableThickness(mappedTableThicknessMm, out double mappedDeductionMm))
        {
            nearestTableThicknessMm = mappedTableThicknessMm;
            expectedDeductionMm = mappedDeductionMm;
            spccIntegerTableMap = true;
            return true;
        }

        expectedDeductionMm = DeductionMmAfterOffTable17xRule(
            partThicknessMm,
            angleDeg,
            bendRadiusMm,
            KcheckBendRadiusLimitMm,
            KcheckAngle90TolDeg,
            baseDeductionMm);
        scaledOffTable17x = !IsThicknessOnTable(partThicknessMm)
            && bendRadiusMm < KcheckBendRadiusLimitMm
            && Math.Abs(angleDeg - 90.0) <= KcheckAngle90TolDeg;
        return true;
    }

    /// <summary>SPCC/冷轧整数板厚 → 查表规格 (mm)：2→1.8，3→2.75，4→3.75，5→4.75。</summary>
    public static bool TryGetSpccIntegerMappedTableThickness(double partThicknessMm, out double tableThicknessMm)
    {
        tableThicknessMm = 0;
        double normalized = Math.Round(partThicknessMm, 2);
        double nearestInteger = Math.Round(normalized, 0);
        if (Math.Abs(normalized - nearestInteger) > 0.05)
        {
            return false;
        }

        switch ((int)Math.Round(nearestInteger))
        {
            case 2:
                tableThicknessMm = 1.8;
                return true;
            case 3:
                tableThicknessMm = 2.75;
                return true;
            case 4:
                tableThicknessMm = 3.75;
                return true;
            case 5:
                tableThicknessMm = 4.75;
                return true;
            default:
                return false;
        }
    }

    /// <summary>材料为 SPCC/SPPC/冷轧（非不锈钢）时返回 true。</summary>
    public static bool IsSpccColdRolledMaterial(ModelDoc2? model) =>
        GetMaterialKcheckInfo(model).Kind == MaterialKcheckKind.SpccColdRolled;

    private static bool MaterialTextIsSpccColdRolled(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = text.Trim().ToLowerInvariant();
        return normalized.Contains("spcc")
            || normalized.Contains("sppc")
            || normalized.Contains("冷轧")
            || normalized.Contains("cold rolled")
            || normalized.Contains("cold-rolled");
    }

    private static bool MaterialTextIsStainless(string text)
    {
        return asm2bom.IsStainlessMaterial(text);
    }

    public static bool TryGetDeductionForTableThickness(double tableThicknessMm, out double deductionMm)
    {
        deductionMm = 0;
        if (!EnsureLoaded() || _rows == null || _rows.Count == 0)
        {
            return false;
        }

        foreach (var row in _rows)
        {
            if (Math.Abs(row.Thickness - tableThicknessMm) <= ThicknessOnTableTolMm)
            {
                deductionMm = row.Deduction;
                return true;
            }
        }

        return false;
    }

    private static readonly object LoadLock = new();
    private static List<(double Thickness, double Deduction)>? _rows;
    private static string? _description;
    private static bool _loadFailed;

    /// <summary>返回已加载的全部表行（板厚 mm → 扣除 mm）。</summary>
    public static bool TryGetAllRows(out IReadOnlyList<(double ThicknessMm, double DeductionMm)> rows)
    {
        rows = Array.Empty<(double, double)>();
        if (!EnsureLoaded() || _rows == null || _rows.Count == 0)
        {
            return false;
        }

        rows = _rows.Select(r => (r.Thickness, r.Deduction)).ToList();
        return true;
    }

    /// <summary>扣除表说明（来自 JSON description 字段）。</summary>
    public static string GetTableDescription() => _description ?? string.Empty;

    /// <summary>零件板厚是否落在表的某一行的板厚上（非「仅最近邻」）。</summary>
    public static bool IsThicknessOnTable(double thicknessMm)
    {
        if (!EnsureLoaded() || _rows == null || _rows.Count == 0)
        {
            return false;
        }

        foreach (var row in _rows)
        {
            if (Math.Abs(row.Thickness - thicknessMm) <= ThicknessOnTableTolMm)
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryGetNearest(double thicknessMm, out double tableThicknessMm, out double deductionMm)
    {
        tableThicknessMm = 0;
        deductionMm = 0;
        if (!EnsureLoaded() || _rows == null || _rows.Count == 0)
        {
            return false;
        }

        double bestDist = double.MaxValue;
        foreach (var row in _rows)
        {
            double d = Math.Abs(row.Thickness - thicknessMm);
            if (d < bestDist - 1e-9 || (Math.Abs(d - bestDist) < 1e-9 && row.Thickness < tableThicknessMm))
            {
                bestDist = d;
                tableThicknessMm = row.Thickness;
                deductionMm = row.Deduction;
            }
        }

        return true;
    }

    /// <summary>
    /// 板厚未落在表列、且为约 90° 小半径折弯时，扣除取「板厚×1.7」mm；大半径或非 90° 或板厚在表上则返回最近邻表列扣除。
    /// </summary>
    public static double DeductionMmAfterOffTable17xRule(
        double thicknessMm,
        double angleDeg,
        double bendRadiusMm,
        double bendRadiusLimitMm,
        double angle90TolDeg,
        double deductionMmFromNearestRow)
    {
        if (bendRadiusMm >= bendRadiusLimitMm || Math.Abs(angleDeg - 90.0) > angle90TolDeg
            || IsThicknessOnTable(thicknessMm))
        {
            return deductionMmFromNearestRow;
        }

        return thicknessMm * 1.7;
    }

    private static bool EnsureLoaded()
    {
        lock (LoadLock)
        {
            if (_rows != null)
            {
                return true;
            }

            if (_loadFailed)
            {
                return false;
            }

            try
            {
                string? path = asm2bom.ResolvePluginOutputFilePath("type4_deduction_table.json");
                if (string.IsNullOrEmpty(path))
                {
                    _loadFailed = true;
                    Debug.WriteLine("Type4BendTable: 未找到 type4_deduction_table.json（插件 core slot 未解析或文件缺失）");
                    return false;
                }

                string json = File.ReadAllText(path);
                var root = JsonConvert.DeserializeObject<Type4TableJson>(json);
                if (root?.Rows == null || root.Rows.Count == 0)
                {
                    _loadFailed = true;
                    return false;
                }

                _description = root.Description ?? string.Empty;
                _rows = root.Rows
                    .Select(r => (r.ThicknessMm, r.DeductionMm))
                    .OrderBy(t => t.ThicknessMm)
                    .ToList();
                return true;
            }
            catch (Exception ex)
            {
                _loadFailed = true;
                Debug.WriteLine("Type4BendTable 加载失败: " + ex.Message);
                return false;
            }
        }
    }

    private sealed class Type4TableJson
    {
        [JsonProperty("description")] public string? Description { get; set; }
        [JsonProperty("rows")] public List<Type4RowJson>? Rows { get; set; }
    }

    private sealed class Type4RowJson
    {
        [JsonProperty("thicknessMm")] public double ThicknessMm { get; set; }
        [JsonProperty("deductionMm")] public double DeductionMm { get; set; }
    }
}