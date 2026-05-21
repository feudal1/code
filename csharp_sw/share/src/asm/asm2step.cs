namespace tools;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
public class one2step
{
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

    static public int run(ModelDoc2 swModel, string? rootFolderName = null, string? squareTubeAssemblyParentDirectory = null)
    {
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
        clear_thread_hole_near_countersink.Run(swModel, partname, "one2step");

        var result=swModel.SaveAs3(outputPath, 0, 2);
                
        Console.WriteLine($"{result}，已导出 STEP 文件到：{outputPath}");
        return 1 ;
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