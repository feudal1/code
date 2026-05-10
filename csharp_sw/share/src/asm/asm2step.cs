namespace tools;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
public class one2step
{
    /// <summary>
    /// 与 <see cref="run"/> 中 SaveAs 目标一致：名称含「方管」的零件为同目录下「方管」内的 .STEP；否则为「{文件夹名}钣金」内。
    /// </summary>
    public static string? GetExpectedStepOutputPath(string? partFullPath, string? rootFolderName = null)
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

        bool isSquareTube = partname.Contains("方管");
        string effectiveRootName = rootFolderName;
        if (string.IsNullOrWhiteSpace(effectiveRootName))
        {
            effectiveRootName = Path.GetFileName(currentDirectory);
        }

        string safeRootName = SanitizeFolderName(effectiveRootName ?? string.Empty);
        // 与「导出 BOM（方管）」一致：方管件落在零件所在目录下的「方管」文件夹，不再使用「{文件夹名}方管」
        string targetFolderName = isSquareTube ? "方管" : $"{safeRootName}钣金";
        return Path.Combine(currentDirectory, targetFolderName, $"{partname}.STEP");
    }

    static public int run(ModelDoc2 swModel, string? rootFolderName = null)
    {
        string fullPath = swModel.GetPathName();
        
        if (string.IsNullOrEmpty(fullPath))
        {
            Console.WriteLine("错误：文档尚未保存，请先保存文件。");
            return 0;
        }

        string? outputPath = GetExpectedStepOutputPath(fullPath, rootFolderName);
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