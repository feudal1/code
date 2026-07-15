//https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IFlatPatternFeatureData_members.html
//https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.IFeature~GetTypeName.html
//https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.ISheetMetalFeatureData_members.html
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
namespace tools
{
    public class exportdwg2_body
    {
        private static string? directory = "";
        private static string outputRootFolderName = "钣金";
        private  static string fullPath = "";
        private static string partname = "";
        private  static double[] dataAlignment=new double[12];
        /// <summary>钣金展开 ExportToDWG 选项：几何体(1) + 成型工具(64)；有「打标」草图时再叠加 IncludeSketches(8)。</summary>
        private const int SheetMetalExportOptions = 1 + 64;
        private  static int options;
        private static int successcount = 0;
        private static readonly List<string> _lastExportedPaths = new List<string>();

        /// <summary>最近一次 <see cref="run"/> 成功写出的展开 DWG 完整路径（按导出顺序）。</summary>
        public static IReadOnlyList<string> LastExportedPaths => _lastExportedPaths;
        
        
                private static bool BodyHasSheetMetalFeature(object[] features)
                {
                    foreach (object fobj in features)
                    {
                        if (fobj is Feature cand
                            && string.Equals(cand.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }

                    return false;
                }

                static public void exportfeature(int bodyIndex, ModelDoc2 swModel)
                {
                    Body2? body = TryGetSolidBodyAt(swModel, bodyIndex);
                    if (body == null)
                    {
                        return;
                    }

                    object[]? features = body.GetFeatures() as object[];
                    if (features == null || features.Length == 0)
                    {
                        return;
                    }

                    if (!BodyHasSheetMetalFeature(features))
                    {
                        return;
                    }

                    var lastFeature = (Feature)features[features.Length - 1];
                    if (!string.Equals(lastFeature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    string flatPatternName = lastFeature.Name ?? string.Empty;
                    string nameSuffix = string.IsNullOrWhiteSpace(body.Name) ? flatPatternName : body.Name;
                    ExportFlatPattern(swModel, bodyIndex, flatPatternName, features, nameSuffix);
                }

                private static Body2? TryGetSolidBodyAt(ModelDoc2 swModel, int bodyIndex)
                {
                    if (bodyIndex < 0)
                    {
                        return null;
                    }

                    var bodys = ((PartDoc)swModel).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                    if (bodys == null || bodyIndex >= bodys.Length)
                    {
                        return null;
                    }

                    return bodys[bodyIndex] as Body2;
                }

                /// <summary>在实体特征树或零件顶层特征树中按名称查找平板型式特征。</summary>
                private static Feature? FindFlatPatternFeature(ModelDoc2 swModel, int bodyIndex, string featureName)
                {
                    Body2? body = TryGetSolidBodyAt(swModel, bodyIndex);
                    if (body != null)
                    {
                        object[]? bodyFeatures = body.GetFeatures() as object[];
                        if (bodyFeatures != null)
                        {
                            for (int i = bodyFeatures.Length - 1; i >= 0; i--)
                            {
                                if (bodyFeatures[i] is not Feature cand)
                                {
                                    continue;
                                }

                                if (!string.Equals(cand.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }

                                if (string.IsNullOrEmpty(featureName)
                                    || string.Equals(cand.Name, featureName, StringComparison.Ordinal))
                                {
                                    return cand;
                                }
                            }
                        }
                    }

                    Feature? top = (Feature?)swModel.FirstFeature();
                    while (top != null)
                    {
                        if (string.Equals(top.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase)
                            && (string.IsNullOrEmpty(featureName)
                                || string.Equals(top.Name, featureName, StringComparison.Ordinal)))
                        {
                            return top;
                        }

                        top = (Feature?)top.GetNextFeature();
                    }

                    return null;
                }

                private static bool IsFlatPatternSuppressed(Feature feat)
                {
                    try
                    {
                        return feat.IsSuppressed();
                    }
                    catch
                    {
                        return false;
                    }
                }

                /// <summary>遍历零件顶层与各实体特征树中的全部 FlatPattern（按特征名去重）。</summary>
                private static IEnumerable<Feature> EnumerateAllFlatPatternFeatures(ModelDoc2 swModel)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    Feature? top = (Feature?)swModel.FirstFeature();
                    while (top != null)
                    {
                        if (string.Equals(top.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                        {
                            string key = top.Name ?? string.Empty;
                            if (seen.Add(key))
                            {
                                yield return top;
                            }
                        }

                        top = (Feature?)top.GetNextFeature();
                    }

                    var bodys = ((PartDoc)swModel).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                    if (bodys == null)
                    {
                        yield break;
                    }

                    foreach (object bodyObj in bodys)
                    {
                        if (bodyObj is not Body2 body)
                        {
                            continue;
                        }

                        if (body.GetFeatures() is not object[] bodyFeatures)
                        {
                            continue;
                        }

                        foreach (object fo in bodyFeatures)
                        {
                            if (fo is not Feature cand)
                            {
                                continue;
                            }

                            if (!string.Equals(cand.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string key = cand.Name ?? string.Empty;
                            if (seen.Add(key))
                            {
                                yield return cand;
                            }
                        }
                    }
                }

                /// <summary>抑制单个 FlatPattern；SetSuppression 无效时回退 SelectByID2 + EditSuppress2。</summary>
                private static bool TrySuppressFlatPatternFeature(ModelDoc2 swModel, Feature feat)
                {
                    if (feat == null)
                    {
                        return false;
                    }

                    string featName = feat.Name ?? string.Empty;
                    try
                    {
                        if (IsFlatPatternSuppressed(feat))
                        {
                            return true;
                        }

                        feat.SetSuppression((int)swFeatureSuppressionAction_e.swSuppressFeature);
                        if (IsFlatPatternSuppressed(feat))
                        {
                            return true;
                        }

                        if (!string.IsNullOrEmpty(featName))
                        {
                            swModel.ClearSelection2(true);
                            bool selected = swModel.Extension.SelectByID2(
                                featName,
                                "BODYFEATURE",
                                0,
                                0,
                                0,
                                false,
                                0,
                                null,
                                0);
                            if (selected)
                            {
                                swModel.EditSuppress2();
                            }
                        }

                        return IsFlatPatternSuppressed(feat);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(
                            $"exportdwg2_body: FlatPattern「{featName}」抑制失败: {ex.Message}");
                        return false;
                    }
                }

                /// <summary>导出结束后压回全部仍处于展开状态的 FlatPattern，并重建模型。</summary>
                private static void SuppressAllFlatPatternFeatures(ModelDoc2 swModel, string? label)
                {
                    int suppressed = 0;
                    int failed = 0;
                    foreach (Feature feat in EnumerateAllFlatPatternFeatures(swModel))
                    {
                        if (IsFlatPatternSuppressed(feat))
                        {
                            continue;
                        }

                        if (TrySuppressFlatPatternFeature(swModel, feat))
                        {
                            suppressed++;
                        }
                        else
                        {
                            failed++;
                        }
                    }

                    if (suppressed == 0 && failed == 0)
                    {
                        return;
                    }

                    try
                    {
                        swModel.EditRebuild3();
                    }
                    catch (Exception exRebuild)
                    {
                        Debug.WriteLine($"exportdwg2_body: 折叠后 EditRebuild3 失败: {exRebuild.Message}");
                    }

                    try
                    {
                        swModel.ClearSelection2(true);
                    }
                    catch
                    {
                    }

                    string partLabel = string.IsNullOrWhiteSpace(label) ? partname : label.Trim();
                    Console.WriteLine(
                        $"exportdwg2_body: 「{partLabel}」导出后折叠 FlatPattern：成功 {suppressed}，失败 {failed}");
                }

                /// <summary>按实体特征或零件级特征树导出单个平板型式；<paramref name="featureScope"/> 非空时用于解析板厚。</summary>
                private static void ExportFlatPattern(
                    ModelDoc2 swModel,
                    int bodyIndex,
                    string flatPatternFeatureName,
                    object[]? featureScope,
                    string nameSuffix)
                {
                    string thickness = ResolveThicknessMm(swModel, featureScope);
                    if (thickness == "无")
                    {
                        Console.WriteLine(
                            $"exportdwg2_body: 「{partname}_{nameSuffix}」无法解析板厚（无 SheetMetal 且 get_thickness 为 0），跳过。");
                        return;
                    }

                    var pathSettings = DwgOutputPaths.Get();
                    string materialThickness = DwgOutputPaths.BuildMaterialThicknessFolderName(swModel, thickness);
                    double thicknessMmForGauge = ResolveThicknessMmNumeric(swModel, thickness);
                    string gaugeFolder = DwgOutputPaths.GetSheetMetalGaugeCategoryFolder(thicknessMmForGauge);
                    string rootSeg = DwgOutputPaths.GetEffectiveFlattenDwgRootFolderName(directory, outputRootFolderName);
                    string outputfile = Path.Combine(
                        directory ?? string.Empty,
                        rootSeg,
                        pathSettings.SheetMetalFolder,
                        gaugeFolder,
                        materialThickness);
                    if (!Directory.Exists(outputfile))
                    {
                        Directory.CreateDirectory(outputfile);
                    }

                    string dwgFileName = Path.Combine(outputfile, partname + "_" + nameSuffix + ".dwg");
                    bool flatPatternWasUnsuppressed = false;
                    try
                    {
                        Feature? flatPatternFeature = FindFlatPatternFeature(swModel, bodyIndex, flatPatternFeatureName);
                        if (flatPatternFeature == null)
                        {
                            Console.WriteLine(
                                $"exportdwg2_body: 「{partname}_{nameSuffix}」未找到平板型式特征「{flatPatternFeatureName}」，跳过。");
                            return;
                        }

                        flatPatternFeature.SetSuppression((int)swFeatureSuppressionAction_e.swUnSuppressFeature);
                        flatPatternWasUnsuppressed = true;

                        // 展开会触发重建；须在抑制解除后重新取特征与 FixedFace，否则易出现 RPC_E_DISCONNECTED。
                        flatPatternFeature = FindFlatPatternFeature(swModel, bodyIndex, flatPatternFeatureName);
                        if (flatPatternFeature == null)
                        {
                            Console.WriteLine(
                                $"exportdwg2_body: 「{partname}_{nameSuffix}」展开后无法重新定位平板型式特征，跳过。");
                            return;
                        }

                        ModelDocExtension swModelDocExt = (ModelDocExtension)swModel.Extension;
                        int nbrWhatsWrong = swModelDocExt.GetWhatsWrongCount();
                        if (nbrWhatsWrong > 0)
                        {
                            Console.WriteLine($"展开后模型存在 {nbrWhatsWrong} 个错误 ，{swModel.GetTitle()}");
                            for (int i = 0; i < nbrWhatsWrong; i++)
                            {
                                object feature = null;
                                object errorCode = null;
                                object description = null;
                                swModelDocExt.GetWhatsWrong(out feature, out errorCode, out description);
                                Console.WriteLine($"  错误 {i + 1}: {description}");
                            }
                        }

                        swModel.ClearSelection2(true);
                        if (!flatPatternFeature.Select2(false, -1))
                        {
                            Console.WriteLine(
                                $"exportdwg2_body: 「{partname}_{nameSuffix}」无法选中平板型式「{flatPatternFeatureName}」，跳过。");
                            return;
                        }

                        var partForExport = (PartDoc)swModel;
                        bool success = partForExport.ExportToDWG(
                            dwgFileName,
                            fullPath,
                            (int)swExportToDWG_e.swExportToDWG_ExportSheetMetal,
                            true,
                            dataAlignment,
                            false,
                            false,
                            options,
                            null);
                        if (success)
                        {
                            successcount++;
                            _lastExportedPaths.Add(dwgFileName);
                            Console.WriteLine($"展开已保存: {dwgFileName}");
                        }
                        else
                        {
                            Console.WriteLine($"展开导出失败: {dwgFileName}");
                        }
                    }
                    finally
                    {
                        if (flatPatternWasUnsuppressed)
                        {
                            Feature? flatToSuppress = FindFlatPatternFeature(
                                swModel,
                                bodyIndex,
                                flatPatternFeatureName);
                            if (flatToSuppress == null)
                            {
                                Console.WriteLine(
                                    $"exportdwg2_body: 「{partname}_{nameSuffix}」导出后无法定位 FlatPattern「{flatPatternFeatureName}」以折叠，将在 run 结束时重试。");
                            }
                            else if (!TrySuppressFlatPatternFeature(swModel, flatToSuppress))
                            {
                                Console.WriteLine(
                                    $"exportdwg2_body: 「{partname}_{nameSuffix}」FlatPattern「{flatPatternFeatureName}」折叠失败，将在 run 结束时重试。");
                            }

                            try
                            {
                                swModel.ClearSelection2(true);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                private static string ResolveThicknessMm(ModelDoc2 swModel, object[]? featureScope)
                {
                    if (featureScope != null)
                    {
                        foreach (object fobj in featureScope)
                        {
                            if (fobj is not Feature cand)
                            {
                                continue;
                            }

                            if (!string.Equals(cand.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            if (cand.GetDefinition() is SheetMetalFeatureData smData && smData.Thickness > 1e-12)
                            {
                                return Math.Round(smData.Thickness * 1000.0, 2).ToString(CultureInfo.InvariantCulture);
                            }
                        }
                    }

                    double tMm = get_thickness.run(swModel);
                    if (tMm > 1e-9)
                    {
                        return tMm.ToString("F2", CultureInfo.InvariantCulture);
                    }

                    return "无";
                }

                private static double ResolveThicknessMmNumeric(ModelDoc2 swModel, string thicknessMmString)
                {
                    if (double.TryParse(thicknessMmString, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    {
                        return v;
                    }

                    if (double.TryParse(thicknessMmString, NumberStyles.Float, CultureInfo.CurrentCulture, out v))
                    {
                        return v;
                    }

                    return get_thickness.run(swModel);
                }

        /// <param name="outputBaseDirectoryOverride">
        /// 非空时作为「{rootFolderName}\{下料}\…」前的根目录（例如主装配体 .sldasm 所在文件夹），与装配体批量导出 STEP 传入装配体目录一致；
        /// 为空时仍用零件文件所在目录（单零件独立工作目录时兼容旧版）。
        /// </param>
        static public int run(ModelDoc2 swModel, string? rootFolderName = null, string? outputBaseDirectoryOverride = null)
        {
            var totalSw = Stopwatch.StartNew();
            var prepSw = new Stopwatch();
            var exportLoopSw = new Stopwatch();
            var cleanupSw = new Stopwatch();
            bool shouldFoldFlatPatternsAfterExport = false;
            int prepChanged = 0;
            try
            {
                successcount = 0;
                _lastExportedPaths.Clear();
                fullPath = swModel.GetPathName();
                partname = Path.GetFileNameWithoutExtension(fullPath);

                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    Console.WriteLine("错误：文档尚未保存或磁盘上找不到文件，请先保存零件后再导出展开 DWG（未保存时 ExportToDWG 可能导致 SolidWorks 崩溃）。");
                    return 0;
                }

                string? partDir = Path.GetDirectoryName(fullPath);
                string? overrideBase = outputBaseDirectoryOverride?.Trim();
                directory = !string.IsNullOrEmpty(overrideBase) ? overrideBase : partDir;
                if (string.IsNullOrEmpty(directory))
                {
                    Console.WriteLine("错误：无法获取输出根目录。");
                    return 0;
                }
                outputRootFolderName = BuildOutputRootFolderName(rootFolderName, directory);
                var pathSettingsForLog = DwgOutputPaths.Get();
                string rootSegForLog = DwgOutputPaths.GetEffectiveFlattenDwgRootFolderName(directory, outputRootFolderName);
                string flattenBaseDir = Path.Combine(
                    directory ?? string.Empty,
                    rootSegForLog,
                    pathSettingsForLog.SheetMetalFolder);
                Console.WriteLine($"exportdwg2_body: 「{partname}」展开输出目录: {flattenBaseDir}");

                dataAlignment[0] = 0.0;
                dataAlignment[1] = 0.0;
                dataAlignment[2] = 0.0;
                dataAlignment[3] = 1.0;
                dataAlignment[4] = 0.0;
                dataAlignment[5] = 0.0;
                dataAlignment[6] = 0.0;
                dataAlignment[7] = 1.0;
                dataAlignment[8] = 0.0;
                dataAlignment[9] = 1.0;
                dataAlignment[10] = 0.0;
                dataAlignment[11] = 0.0;
                options = SheetMetalExportOptions;
                if (flat_pattern_export_sketch_filter.HasMarkingSketch(swModel))
                {
                    options |= flat_pattern_export_sketch_filter.IncludeSketchesExportOption;
                    Console.WriteLine(
                        $"exportdwg2_body: 「{partname}」含「打标」草图，ExportToDWG 启用 IncludeSketches");
                }

                var partdoc = (PartDoc)swModel;
                var bodysInitial = partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (bodysInitial == null || bodysInitial.Length == 0)
                {
                    Console.WriteLine("错误：未找到实体几何体，无法按实体导出展开。");
                    return successcount;
                }

                bool hasSheetMetalBody = false;
                foreach (object bodyObj in bodysInitial)
                {
                    if (bodyObj is not Body2 body)
                    {
                        continue;
                    }

                    object[]? bodyFeats = body.GetFeatures() as object[];
                    if (bodyFeats != null && bodyFeats.Length > 0 && BodyHasSheetMetalFeature(bodyFeats))
                    {
                        hasSheetMetalBody = true;
                        break;
                    }
                }

                if (!hasSheetMetalBody)
                {
                    Console.WriteLine($"exportdwg2_body: {partname} 非钣金件，跳过展开导出。");
                    return 0;
                }

                prepSw.Start();
                prepChanged += clear_thread_hole_near_countersink.Run(swModel, partname, "exportdwg2_body");
                prepChanged += compress_chamfer_features.Run(swModel, partname, "exportdwg2_body");
                prepChanged += flat_pattern_export_sketch_filter.Run(swModel, partname, "exportdwg2_body");
                shouldFoldFlatPatternsAfterExport = true;
                prepSw.Stop();

                // 每导出一个实体后模型会重建；勿复用首次 GetBodies2 的 Body2 引用，否则易出现 RPC_E_DISCONNECTED。
                exportLoopSw.Start();
                int bodyCount = bodysInitial.Length;
                for (int bi = 0; bi < bodyCount; bi++)
                {
                    try
                    {
                        var bodysFresh = partdoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                        if (bodysFresh == null || bi >= bodysFresh.Length)
                        {
                            Console.WriteLine($"exportdwg2_body: 重建后实体数量变化，已导出 {bi}/{bodyCount}，停止后续实体。");
                            break;
                        }

                        var bodySw = Stopwatch.StartNew();
                        exportfeature(bi, swModel);
                        bodySw.Stop();
                        if (bodySw.ElapsedMilliseconds > 200)
                        {
                            Console.WriteLine($"  [{bi+1}/{bodyCount}] 实体导出耗时 {bodySw.ElapsedMilliseconds}ms");
                        }
                    }
                    catch (Exception exBody)
                    {
                        Console.WriteLine($"exportdwg2_body: 第 {bi + 1}/{bodyCount} 个实体导出异常: {exBody.Message}");
                    }
                }
                exportLoopSw.Stop();

                if (successcount == 0)
                {
                    Console.WriteLine($"exportdwg2_body: {partname} 钣金件未导出任何 DWG（共 {bodyCount} 个实体）。");
                }
                else if (_lastExportedPaths.Count > 0)
                {
                    Console.WriteLine($"exportdwg2_body: 「{partname}」共导出 {successcount} 个展开 DWG");
                    foreach (string savedPath in _lastExportedPaths)
                    {
                        Console.WriteLine($"  → {savedPath}");
                    }

                    string panelReminder = panel_bend_dim_check.TryGetPanelBrightFaceExportReminder(swModel);
                    if (!string.IsNullOrEmpty(panelReminder))
                    {
                        Console.WriteLine($"exportdwg2_body: {panelReminder}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误: {ex.Message}");
                Console.WriteLine("提示：请确保 SolidWorks 正在运行。");
            }
            finally
            {
                cleanupSw.Start();
                if (shouldFoldFlatPatternsAfterExport)
                {
                    SuppressAllFlatPatternFeatures(swModel, partname);
                }
                cleanupSw.Stop();
            }

            if (prepChanged > 0)
            {
                TrySavePartAfterExportPrep(swModel, partname);
            }

            totalSw.Stop();
            if (exportLoopSw.ElapsedMilliseconds > 0)
            {
                Console.WriteLine(
                    $"exportdwg2_body: 「{partname}」耗时 prep={prepSw.ElapsedMilliseconds}ms loop={exportLoopSw.ElapsedMilliseconds}ms cleanup={cleanupSw.ElapsedMilliseconds}ms total={totalSw.ElapsedMilliseconds}ms");
            }

            return successcount;
        }

        private static void TrySavePartAfterExportPrep(ModelDoc2 swModel, string? partLabel)
        {
            string path = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Console.WriteLine(
                    $"exportdwg2_body: 「{partLabel ?? swModel.GetTitle()}」导出前置修改未写盘（零件未保存到磁盘）。");
                return;
            }

            if (PartCustomProperties.TrySavePartSilent(swModel, out string? warn))
            {
                Console.WriteLine($"exportdwg2_body: 「{partLabel ?? Path.GetFileNameWithoutExtension(path)}」导出前置修改已保存");
                if (!string.IsNullOrEmpty(warn))
                {
                    Console.WriteLine($"exportdwg2_body: 保存警告 — {warn}");
                }
            }
            else
            {
                Console.WriteLine($"exportdwg2_body: 保存失败 — {warn ?? "未知错误"}");
            }
        }

        private static string BuildOutputRootFolderName(string? rootFolderName, string? currentDirectory)
        {
            if (!string.IsNullOrWhiteSpace(rootFolderName))
            {
                string result = rootFolderName.Trim();
                foreach (char c in Path.GetInvalidFileNameChars())
                {
                    result = result.Replace(c, '_');
                }

                return string.IsNullOrWhiteSpace(result) ? "钣金" : result;
            }
            string rootPath = DwgOutputPaths.ResolveOutputRoot(currentDirectory ?? string.Empty);
            string resolved = Path.GetFileName(rootPath);
            return string.IsNullOrWhiteSpace(resolved) ? DwgOutputPaths.Get().FallbackRootName : resolved;
        }
    }
}