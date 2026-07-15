namespace tools;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
public class one2step
{
    /// <summary>STEP AP214（见 swUserPreferenceIntegerValue_e.swStepAP）。</summary>
    private const int StepAp214 = 214;

    private static readonly List<string> _lastExportedPaths = new List<string>();

    /// <summary>最近一次 STEP 导出成功写出的完整路径（按导出顺序，去重）。</summary>
    public static IReadOnlyList<string> LastExportedPaths => _lastExportedPaths;

    public static void ClearLastExportedPaths() => _lastExportedPaths.Clear();

    private static void RecordExportedStepPath(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        string p = outputPath.Trim();
        if (!File.Exists(p))
        {
            return;
        }

        if (_lastExportedPaths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _lastExportedPaths.Add(p);
    }

    /// <summary>
    /// BOM「类别」为管件，或文件名含「方管」时，STEP 落在主装配体目录下「方管」子文件夹（见 <paramref name="squareTubeAssemblyParentDirectory"/>）；否则为零件目录下「{文件夹名}钣金」。
    /// </summary>
    public static bool ShouldUsePipeStepOutputFolder(string? partFullPath)
    {
        if (string.IsNullOrWhiteSpace(partFullPath))
        {
            return false;
        }

        string partname = Path.GetFileNameWithoutExtension(partFullPath.Trim());
        if (!string.IsNullOrEmpty(partname) && partname.Contains("方管"))
        {
            return true;
        }

        return asm2bom.TryGetCachedBomCategoryForPartPath(partFullPath, out string cat)
               && asm2bom.IsPipePartCategory(cat);
    }

    /// <summary>
    /// 与 <see cref="run"/> 中 SaveAs 目标一致：管件（见 <see cref="ShouldUsePipeStepOutputFolder"/>）为「方管」子文件夹内 .STEP；否则为「{文件夹名}钣金」内（相对零件所在目录）。
    /// </summary>
    /// <param name="squareTubeAssemblyParentDirectory">主装配体 .sldasm 所在目录（不要含「方管」）。从装配体批量导出时传入，则方管 STEP 落在该目录下「方管」；为空则方管 STEP 仍在零件文件所在目录下「方管」（兼容旧版）。</param>
    public static string? GetExpectedStepOutputPath(string? partFullPath, string? rootFolderName = null, string? squareTubeAssemblyParentDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(partFullPath))
        {
            return null;
        }

        string fullPath = partFullPath.Trim();
        string partname = Path.GetFileNameWithoutExtension(fullPath);
        string? currentDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(currentDirectory))
        {
            return null;
        }

        bool isSquareTube = ShouldUsePipeStepOutputFolder(fullPath);
        string effectiveRootName = rootFolderName;
        if (string.IsNullOrWhiteSpace(effectiveRootName))
        {
            effectiveRootName = Path.GetFileName(currentDirectory);
        }

        string safeRootName = SanitizeFolderName(effectiveRootName ?? string.Empty);
        if (isSquareTube)
        {
            string baseDir = !string.IsNullOrWhiteSpace(squareTubeAssemblyParentDirectory)
                ? squareTubeAssemblyParentDirectory.Trim()
                : currentDirectory;
            return Path.Combine(baseDir, "方管", $"{partname}.STEP");
        }

        string targetFolderName = $"{safeRootName}钣金";
        return Path.Combine(currentDirectory, targetFolderName, $"{partname}.STEP");
    }

    /// <summary>
    /// BOM 管件或名称含「方管」：优先主装配体目录下「方管」内 .STEP，其次零件目录下「方管」（旧路径）。用于出图判定。</summary>
    public static bool TryGetExistingSquareTubeStepPath(string? partFullPath, string? squareTubeAssemblyParentDirectory, out string? existingPath)
    {
        existingPath = null;
        if (string.IsNullOrWhiteSpace(partFullPath))
        {
            return false;
        }

        if (!ShouldUsePipeStepOutputFolder(partFullPath))
        {
            return false;
        }

        string partname = Path.GetFileNameWithoutExtension(partFullPath.Trim());

        string fileName = $"{partname}.STEP";
        if (!string.IsNullOrWhiteSpace(squareTubeAssemblyParentDirectory))
        {
            string underAsm = Path.Combine(squareTubeAssemblyParentDirectory.Trim(), "方管", fileName);
            if (File.Exists(underAsm))
            {
                existingPath = underAsm;
                return true;
            }
        }

        string? partDir = Path.GetDirectoryName(partFullPath.Trim());
        if (!string.IsNullOrWhiteSpace(partDir))
        {
            string underPart = Path.Combine(partDir, "方管", fileName);
            if (File.Exists(underPart))
            {
                existingPath = underPart;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 零件所在目录下「{文件夹名}step」子文件夹内的 STEP 路径（与所选 SLDPRT 批量导出命令一致）。
    /// </summary>
    public static string? GetStepOutputPathInFolderNameStepSubfolder(string? partFullPath)
    {
        if (string.IsNullOrWhiteSpace(partFullPath))
        {
            return null;
        }

        string fullPath = partFullPath.Trim();
        string partname = Path.GetFileNameWithoutExtension(fullPath);
        string? currentDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(currentDirectory))
        {
            return null;
        }

        string folderName = SanitizeFolderName(Path.GetFileName(currentDirectory));
        string targetFolderName = $"{folderName}step";
        return Path.Combine(currentDirectory, targetFolderName, $"{partname}.STEP");
    }

    /// <summary>
    /// 导出 STEP 到零件目录下「{文件夹名}step」子文件夹（AP214）。
    /// </summary>
    public static int RunToFolderNameStepSubfolder(ModelDoc2 swModel, SldWorks? swApp = null)
    {
        string fullPath = swModel.GetPathName();

        if (string.IsNullOrEmpty(fullPath))
        {
            Console.WriteLine("错误：文档尚未保存，请先保存文件。");
            return 0;
        }

        string? outputPath = GetStepOutputPathInFolderNameStepSubfolder(fullPath);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            Console.WriteLine("错误：无法获取文件所在目录。");
            return 0;
        }

        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            Console.WriteLine("错误：无法解析 STEP 输出目录。");
            return 0;
        }

        if (!Directory.Exists(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        string partname = Path.GetFileNameWithoutExtension(fullPath);
        clear_thread_hole_near_countersink.Run(swModel, partname, "one2step");

        int result = SaveStepFile(swModel, outputPath, swApp);

        Console.WriteLine($"{result}，已导出 STEP AP214 文件到：{outputPath}");
        return 1;
    }

    static public int run(ModelDoc2 swModel, string? rootFolderName = null, string? squareTubeAssemblyParentDirectory = null, SldWorks? swApp = null)
    {
        var stepSw = Stopwatch.StartNew();
        string fullPath = swModel.GetPathName();
        
        if (string.IsNullOrEmpty(fullPath))
        {
            Console.WriteLine("错误：文档尚未保存，请先保存文件。");
            return 0;
        }

        string? outputPath = GetExpectedStepOutputPath(fullPath, rootFolderName, squareTubeAssemblyParentDirectory);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            Console.WriteLine("错误：无法获取文件所在目录。");
            return 0;
        }
        
        string outputDirectory = Path.GetDirectoryName(outputPath);
        if (!Directory.Exists(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        string partname = Path.GetFileNameWithoutExtension(fullPath);
        var clearSw = Stopwatch.StartNew();
        clear_thread_hole_near_countersink.Run(swModel, partname, "one2step");
        clearSw.Stop();

        var saveSw = Stopwatch.StartNew();
        int result = SaveStepFile(swModel, outputPath, swApp);
        saveSw.Stop();

        stepSw.Stop();
        Console.WriteLine($"{result}，已导出 STEP AP214 文件到：{outputPath} (clear={clearSw.ElapsedMilliseconds}ms save={saveSw.ElapsedMilliseconds}ms total={stepSw.ElapsedMilliseconds}ms)");
        return 1;
    }

    /// <summary>
    /// 以 STEP AP214 另存（swStepAP=214），供插件内其它导出入口复用。
    /// </summary>
    public static int SaveStepAsAp214(ModelDoc2 swModel, string outputPath, SldWorks? swApp) =>
        SaveStepFile(swModel, outputPath, swApp);

    /// <summary>
    /// 导出前将系统选项 STEP 版本设为 AP214（swStepAP）、启用导出外观（swStepExportAppearances）、关闭配置数据导出（避免配置名拼入 STEP 节点名），导出后恢复原值。
    /// </summary>
    private static int SaveStepFile(ModelDoc2 swModel, string outputPath, SldWorks? swApp)
    {
        bool stepApApplied = TryApplyStepAp214ExportPreference(swApp, out int previousStepAp);
        bool appearancesApplied = TryApplyStepExportAppearancesPreference(swApp, out bool previousExportAppearances);
        bool configurationDataApplied = TryApplyStepExportConfigurationDataPreference(swApp, out bool previousExportConfigurationData);
        try
        {
            int result = swModel.SaveAs3(outputPath, 0, 2);
            if (File.Exists(outputPath))
            {
                RecordExportedStepPath(outputPath);
            }

            return result;
        }
        finally
        {
            TryRestoreStepApPreference(swApp, previousStepAp, stepApApplied);
            TryRestoreStepExportAppearancesPreference(swApp, previousExportAppearances, appearancesApplied);
            TryRestoreStepExportConfigurationDataPreference(swApp, previousExportConfigurationData, configurationDataApplied);
        }
    }

    private static bool TryApplyStepAp214ExportPreference(SldWorks? swApp, out int previousStepAp)
    {
        previousStepAp = 0;
        if (swApp == null)
        {
            return false;
        }

        try
        {
            previousStepAp = swApp.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swStepAP);
            swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swStepAP, StepAp214);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"设置 STEP AP214 导出选项失败：{ex.Message}");
            return false;
        }
    }

    private static void TryRestoreStepApPreference(SldWorks? swApp, int previousStepAp, bool wasApplied)
    {
        if (!wasApplied || swApp == null)
        {
            return;
        }

        try
        {
            swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swStepAP, previousStepAp);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"恢复 STEP 版本选项失败：{ex.Message}");
        }
    }

    private static bool TryApplyStepExportAppearancesPreference(SldWorks? swApp, out bool previousExportAppearances)
    {
        previousExportAppearances = false;
        if (swApp == null)
        {
            return false;
        }

        try
        {
            previousExportAppearances = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportAppearances);
            swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportAppearances, true);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"设置 STEP 导出外观选项失败：{ex.Message}");
            return false;
        }
    }

    private static void TryRestoreStepExportAppearancesPreference(SldWorks? swApp, bool previousExportAppearances, bool wasApplied)
    {
        if (!wasApplied || swApp == null)
        {
            return;
        }

        try
        {
            swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportAppearances, previousExportAppearances);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"恢复 STEP 导出外观选项失败：{ex.Message}");
        }
    }

    private static bool TryApplyStepExportConfigurationDataPreference(SldWorks? swApp, out bool previousExportConfigurationData)
    {
        previousExportConfigurationData = false;
        if (swApp == null)
        {
            return false;
        }

        try
        {
            previousExportConfigurationData = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportConfigurationData);
            swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportConfigurationData, false);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"设置 STEP 不导出配置数据选项失败：{ex.Message}");
            return false;
        }
    }

    private static void TryRestoreStepExportConfigurationDataPreference(SldWorks? swApp, bool previousExportConfigurationData, bool wasApplied)
    {
        if (!wasApplied || swApp == null)
        {
            return;
        }

        try
        {
            swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swStepExportConfigurationData, previousExportConfigurationData);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"恢复 STEP 配置数据导出选项失败：{ex.Message}");
        }
    }

    static private string SanitizeFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "导出";
        }

        string result = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            result = result.Replace(c, '_');
        }

        return string.IsNullOrWhiteSpace(result) ? "导出" : result;
    }
  
  
}