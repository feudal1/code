namespace tools;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;

public class checkk_factor
{
    public class CheckResult
    {
        public int BendCount { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public bool IsSheetMetal { get; set; }
    }

    private static bool TryGetPoint75ThicknessSuggestion(double thicknessMm, out double suggestedThicknessMm)
    {
        // 按 0.01mm 精度处理，避免浮点误差导致的误报。
        double normalized = Math.Round(thicknessMm, 2);
        double nearestInteger = Math.Round(normalized, 0);
        if (Math.Abs(normalized - nearestInteger) > 0.05)
        {
            suggestedThicknessMm = 0;
            return false;
        }

        // 按工艺约束：整数板厚提示改为对应 .75 规格（如 3 -> 2.75）。
        suggestedThicknessMm = Math.Round(nearestInteger - 0.25, 2);
        return suggestedThicknessMm > 0;
    }


    /// <param name="quiet">为 true 时不向控制台输出（供 fix_bends_kcheck 等静默判断）。</param>
    /// <param name="kCheckErrorSink">非空时追加本条折弯的 K 检查错误说明（与输出窗口文案一致）。</param>
    public static bool Process_CustomBendAllowance(string modelname, CustomBendAllowance swCustBend, double BendRadius,
        string FeatureName, double thickness, double angle, bool quiet = false, List<string>? kCheckErrorSink = null)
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

        if (swCustBend == null)
        {
            Err($"k 因子错误，{modelname}+{FeatureName}，CustomBendAllowance 为空（API 未返回折弯系数）。");
            return true;
        }

        var debuct_factor = Math.Round(swCustBend.BendDeduction * 1000.0 , 2);
        var allow_factor = Math.Round( swCustBend.BendAllowance * 1000.0 , 2);
        double bendradius_limit = Type4BendTable.KcheckBendRadiusLimitMm;

        // 检查大半径折弯的 K 因子设置 (R>=2mm 时必须使用 Type=2 且 KFactor=0.5)
        if (BendRadius >= bendradius_limit)
        {
            bool isTypeInvalid = swCustBend.Type != 2;
            bool isKFactorInvalid = swCustBend.Type == 2 && swCustBend.KFactor != 0.5;
            
            if (isTypeInvalid || isKFactorInvalid)
            {
                string reason = isTypeInvalid ? "未使用 K 因子类型" : "K 因子不等于 0.5";
                Err($"k 因子错误，{modelname}+{FeatureName},原因:{reason},当前值：Type={swCustBend.Type}, K 因子={swCustBend.KFactor}");
                return true;
            }

            Debug.Print("      扣除倍数      = " + debuct_factor);
            Debug.Print("      补偿换扣除 = " + allow_factor);
            KcLog($"k因子正确,{modelname}+{FeatureName}");
            return false;
        }

        else if (Math.Abs(angle - 90) > Type4BendTable.KcheckAngle90TolDeg && Math.Abs(swCustBend.KFactor - 0.35) > 0.05)
        {
            Err($"非 90 度折弯，k 因子错误，{modelname}+{FeatureName},触发条件：角度≠90°且 K 因子≠0.35,当前值：角度={angle}°, K 因子={swCustBend.KFactor}");
            return true;
        }

        else if (swCustBend.Type == 4)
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
                    out var scaleOffTable17))
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=4 但无法加载扣除表 (请部署 type4_deduction_table.json 与 share.dll 同目录)。");
                return true;
            }

            if (Math.Abs(debuct_factor - expectDeduction) > tableTolMm)
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=4 折弯扣除与表不一致：最近表列板厚 {tableThickness:F2}mm 对应扣除≈{expectDeduction:F2}mm{(scaleOffTable17 ? "（板厚非表列：板厚×1.7）" : "")}，当前 {debuct_factor:F2}mm");
                return true;
            }

            Debug.Print("      扣除(期望)   = " + expectDeduction);
            KcLog($"k因子正确,{modelname}+{FeatureName}");
            return false;
        }


        else if (swCustBend.Type == 3)
        {
            // Type=3：补偿(mm)=2*板厚-表中扣除+2*半径，扣除按最近板厚取值。
            const double tableTolMm = 0.2;
            if (!Type4BendTable.TryGetKcheckExpectedBendDeductionMm(
                    thickness,
                    angle,
                    BendRadius,
                    out var tableThickness,
                    out var deductionUse,
                    out var scaleOffTable17))
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=3 但无法加载扣除表 (请部署 type4_deduction_table.json 与 share.dll 同目录)。");
                return true;
            }

            double expectAllow = 2.0 * thickness - deductionUse + 2.0 * BendRadius;
            if (Math.Abs(allow_factor - expectAllow) > tableTolMm)
            {
                Err(
                    $"k 因子错误，{modelname}+{FeatureName}，Type=3 补偿与公式不一致：最近表列板厚 {tableThickness:F2}mm，补偿≈2×{thickness:F2}-{deductionUse:F2}+2×{BendRadius:F2}={expectAllow:F2}mm{(scaleOffTable17 ? "（板厚非表列：扣除=板厚×1.7）" : "")}，当前 {allow_factor:F2}mm");
                return true;
            }

            Debug.Print("      扣除(期望)   = " + deductionUse);
            Debug.Print("      补偿(公式)  = " + expectAllow);
            KcLog($"k因子正确,{modelname}+{FeatureName}");
            return false;
        }
        else if (BendRadius < bendradius_limit && swCustBend.Type == 2 && Math.Abs(swCustBend.KFactor - 0.35) > 0.05)
        {
            Err($"k 因子错误，{modelname}+{FeatureName},触发条件：R<{BendRadius}mm 且 Type=2 且 K 因子超出范围 [0.3-0.4],当前值：{swCustBend.KFactor}");
            return true;
        }

        

     
        else
        {
            Debug.Print("      扣除倍数      = " + debuct_factor);
            Debug.Print("      补偿换扣除 = " + allow_factor);
        
            KcLog($"k因子正确,{modelname}+{FeatureName}");
            return false;
        }
    }

    public static void PrintBendDebug(CustomBendAllowance swCustBend, double thickness, double bendRadius, double angle)
    {
        void Line(string s)
        {
            Console.WriteLine(s);
            Debug.Print(s);
        }

        Line("      BendAllowance    = " + swCustBend.BendAllowance * 1000.0 + " mm");
        Line("      BendDeduction    = " + swCustBend.BendDeduction * 1000.0 + " mm");
        Line("      BendTableFile    = " + swCustBend.BendTableFile);
        Line("      KFactor          = " + swCustBend.KFactor);
        Line("      Type             = " + swCustBend.Type);
        Line("      thickness            = " + thickness);
        Line("      Radius = " + bendRadius + " mm");
        Line("      angle = " + angle + "°");
    }
  
    public static bool Process_OneBend(SldWorks swApp, ModelDoc2 swModel, Feature swFeat, double thickness, List<string>? kCheckErrorSink = null)
    {
        Debug.Print("    +" + swFeat.Name + " [" + swFeat.GetTypeName() + "]");

        OneBendFeatureData swOneBend = default(OneBendFeatureData);
        CustomBendAllowance swCustBend = default(CustomBendAllowance);

        swOneBend = (OneBendFeatureData)swFeat.GetDefinition();
        swCustBend = swOneBend.GetCustomBendAllowance(); 
        var angle=Math.Round(swOneBend.BendAngle* 180.0 / Math.PI,2);

        Console.WriteLine("    +" + swFeat.Name + " [" + swFeat.GetTypeName() + "]");
        Debug.Print("    +" + swFeat.Name + " [" + swFeat.GetTypeName() + "]");
        if (swCustBend != null)
        {
            PrintBendDebug(swCustBend, thickness, swOneBend.BendRadius * 1000.0, angle);
        }

        bool hasError = Process_CustomBendAllowance(
            swModel.GetTitle(),
            swCustBend,
            swOneBend.BendRadius * 1000.0,
            swFeat.Name,
            thickness,
            angle,
            quiet: false,
            kCheckErrorSink);
        return hasError;

    }


    static public CheckResult RunWithStats(SldWorks swApp, ModelDoc2 swModel, List<string>? errorMessageSink = null)
    {
        CheckResult result = new CheckResult();

        // 检查是否为零件文档
        if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            Console.WriteLine($"跳过非零件文档: {swModel.GetTitle()} (类型: {swModel.GetType()})");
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

        foreach (object bodyObject in bodyObjects)
        {
            Body2 body = (Body2)bodyObject;
            object[] features = (object[])body.GetFeatures();
            if (features == null || features.Length == 0)
            {
                continue;
            }

            double thickness = 0;
            bool isSheetMetalBody = false;
            foreach (object featureObject in features)
            {
                Feature feature = (Feature)featureObject;
                if (feature.GetTypeName2() == "SheetMetal")
                {
                    SheetMetalFeatureData swSheetMetalData = (SheetMetalFeatureData)feature.GetDefinition();
                    thickness = swSheetMetalData.Thickness * 1000;
                    isSheetMetalBody = true;
                    hasSheetMetalBody = true;
                    result.IsSheetMetal = true;
                    break;
                }
            }

            if (!isSheetMetalBody)
            {
                continue;
            }

            if (TryGetPoint75ThicknessSuggestion(thickness, out double suggestedThickness))
            {
                string reminder = $"板厚提醒：{modelName}+{body.Name} 当前板厚 {Math.Round(thickness, 2)}mm 为整数，建议改为对应 .75 板厚（建议 {suggestedThickness:F2}mm）。";
                Console.WriteLine(reminder);
                result.WarningCount++;
           
            }

            Debug.WriteLine($"开始检查钣金 body: {modelName}+{body.Name}, 厚度: {thickness}mm");

            foreach (object featureObject in features)
            {
                Feature swFeature = (Feature)featureObject;
                Feature swSubFeat = (Feature)swFeature.GetFirstSubFeature();
                while (swSubFeat != null)
                {
                    // 与 fix_bends_kcheck 一致：用 GetDefinition 是否为 OneBendFeatureData 识别折弯，不依赖类型名。
                    try
                    {
                        if (swSubFeat.GetDefinition() is not OneBendFeatureData)
                        {
                            swSubFeat = (Feature)swSubFeat.GetNextSubFeature();
                            continue;
                        }
                    }
                    catch
                    {
                        swSubFeat = (Feature)swSubFeat.GetNextSubFeature();
                        continue;
                    }

                    bendCount++;
                    try
                    {
                        bool hasError = Process_OneBend(swApp, swModel, swSubFeat, thickness, errorMessageSink);
                        if (hasError)
                        {
                            errorCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        errorCount++;
                        string exLine = $"检查折弯特征 '{swSubFeat.Name}' 时出错: {ex.Message}";
                        Console.WriteLine(exLine);
                        errorMessageSink?.Add(exLine);
                    }
                    
                    swSubFeat = (Feature)swSubFeat.GetNextSubFeature();
               
                }
            }
        }

        if (!hasSheetMetalBody)
        {
            Debug.WriteLine($"零件 '{modelName}' 不是钣金件，跳过检查");
            return result;
        }
        
        Debug.WriteLine($"零件 '{modelName}' 检查完成: 共 {bendCount} 个折弯特征, {errorCount} 个错误");
        result.BendCount = bendCount;
        result.ErrorCount = errorCount;
        return result;
    }

    static public int run(SldWorks swApp, ModelDoc2 swModel)
    {
        CheckResult result = RunWithStats(swApp, swModel);
        if (result.ErrorCount > 0 && swApp != null && swModel != null)
        {
            swApp.SendMsgToUser($"K因子检查发现 {result.ErrorCount} 个错误，请查看输出窗口详情。");
        }

        return result.BendCount;
    }
}

/// <summary>Type=4 板厚→扣除 (mm)，来自 type4_deduction_table.json；未命中时取最近板厚。</summary>
internal static class Type4BendTable
{
    /// <summary>与表列板厚视为一致的最大偏差 (mm)。</summary>
    public const double ThicknessOnTableTolMm = 0.05;

    /// <summary>与 <see cref="checkk_factor.Process_CustomBendAllowance"/> 中大半径分支阈值一致 (mm)。</summary>
    public const double KcheckBendRadiusLimitMm = 6.0;

    /// <summary>与 kcheck 中「约 90°」容差一致 (deg)。</summary>
    public const double KcheckAngle90TolDeg = 0.5;

    /// <summary>
    /// 先按零件板厚取最近表列；板厚非表列且约 90°、R&lt;6 时扣除用「零件板厚×1.7」mm，否则用表列扣除 (mm)。
    /// </summary>
    public static bool TryGetKcheckExpectedBendDeductionMm(
        double partThicknessMm,
        double angleDeg,
        double bendRadiusMm,
        out double nearestTableThicknessMm,
        out double expectedDeductionMm,
        out bool scaledOffTable17x)
    {
        nearestTableThicknessMm = 0;
        expectedDeductionMm = 0;
        scaledOffTable17x = false;
        if (!TryGetNearest(partThicknessMm, out nearestTableThicknessMm, out double baseDeductionMm))
        {
            return false;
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

    private static readonly object LoadLock = new();
    private static List<(double Thickness, double Deduction)>? _rows;
    private static bool _loadFailed;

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
                string? dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(dir))
                {
                    _loadFailed = true;
                    return false;
                }

                string path = Path.Combine(dir, "type4_deduction_table.json");
                if (!File.Exists(path))
                {
                    _loadFailed = true;
                    Debug.WriteLine($"Type4BendTable: 未找到 {path}");
                    return false;
                }

                string json = File.ReadAllText(path);
                var root = JsonConvert.DeserializeObject<Type4TableJson>(json);
                if (root?.Rows == null || root.Rows.Count == 0)
                {
                    _loadFailed = true;
                    return false;
                }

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
        [JsonProperty("rows")] public List<Type4RowJson>? Rows { get; set; }
    }

    private sealed class Type4RowJson
    {
        [JsonProperty("thicknessMm")] public double ThicknessMm { get; set; }
        [JsonProperty("deductionMm")] public double DeductionMm { get; set; }
    }
}