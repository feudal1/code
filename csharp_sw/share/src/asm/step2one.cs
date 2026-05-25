namespace tools;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Diagnostics;

public static class step2one
{
    /// <summary>
    /// STEP 所在目录下「sldprt」子文件夹内的 SLDPRT 路径（与所选 STEP 批量导入命令一致）。
    /// </summary>
    public static string? GetSldprtOutputPathInSldprtSubfolder(string? stepFullPath)
    {
        if (string.IsNullOrWhiteSpace(stepFullPath) || !IsStepFilePath(stepFullPath))
        {
            return null;
        }

        string fullPath = stepFullPath.Trim();
        string? currentDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(currentDirectory))
        {
            return null;
        }

        string partname = Path.GetFileNameWithoutExtension(fullPath);
        return Path.Combine(currentDirectory, "sldprt", $"{partname}.sldprt");
    }

    /// <summary>
    /// 打开 STEP 并另存为所在目录下「sldprt」子文件夹内的 SLDPRT。
    /// </summary>
    public static int RunFromStepPath(SldWorks swApp, string stepFullPath)
    {
        if (swApp == null)
        {
            Console.WriteLine("错误：SolidWorks 未初始化。");
            return 0;
        }

        string? outputPath = GetSldprtOutputPathInSldprtSubfolder(stepFullPath);
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            Console.WriteLine("错误：无法解析 SLDPRT 输出路径。");
            return 0;
        }

        string? outputDirectory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            Console.WriteLine("错误：无法解析 SLDPRT 输出目录。");
            return 0;
        }

        if (!Directory.Exists(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        string stepPath = Path.GetFullPath(stepFullPath);
        if (!File.Exists(stepPath))
        {
            Console.WriteLine($"错误：STEP 文件不存在：{stepPath}");
            return 0;
        }

        ModelDoc2? partDoc = swApp.GetOpenDocumentByName(stepPath) as ModelDoc2;
        bool openedHere = false;
        if (partDoc == null)
        {
            if (!TryOpenStepFile(swApp, stepPath, out partDoc, out string? openError))
            {
                Console.WriteLine($"错误：无法打开 STEP 文件：{stepPath}（{openError}）");
                return 0;
            }

            openedHere = true;
        }

        if (!TrySaveImportedDocAsSldprt(partDoc, outputPath, out string? saveError, out int saveCode))
        {
            Console.WriteLine($"错误：STEP 已打开但另存 SLDPRT 失败：{outputPath}（{saveError}，code={saveCode}）");
            if (openedHere)
            {
                string closeHintPath = partDoc.GetPathName()?.Trim();
                if (string.IsNullOrEmpty(closeHintPath))
                {
                    closeHintPath = stepPath;
                }

                fast_document_close.CloseWithoutSave(swApp, partDoc, closeHintPath);
            }

            return 0;
        }

        Console.WriteLine($"{saveCode}，已导出 SLDPRT 文件到：{outputPath}");

        if (openedHere)
        {
            string closeHintPath = partDoc.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(closeHintPath))
            {
                closeHintPath = outputPath;
            }

            fast_document_close.CloseWithoutSave(swApp, partDoc, closeHintPath);
        }

        return 1;
    }

    private static bool TryOpenStepFile(
        SldWorks swApp,
        string stepFullPath,
        out ModelDoc2? partDoc,
        out string? errorMessage)
    {
        partDoc = null;
        errorMessage = null;

        bool had3DInterconnectPref = TryGet3DInterconnectEnabled(swApp, out bool prev3DInterconnect);
        if (had3DInterconnectPref)
        {
            TrySet3DInterconnectEnabled(swApp, false);
        }

        try
        {
            // 官方示例：GetImportFileData 须传入 STEP 完整路径，而非 "step" 字符串。
            try
            {
                object? importData = swApp.GetImportFileData(stepFullPath);
                if (importData is ImportStepData stepImportData)
                {
                    stepImportData.MapConfigurationData = true;
                    int loadErrors = 0;
                    partDoc = swApp.LoadFile4(stepFullPath, "r", stepImportData, ref loadErrors) as ModelDoc2;
                    if (partDoc != null)
                    {
                        return true;
                    }

                    errorMessage = $"LoadFile4 失败，errors={loadErrors}";
                    Debug.WriteLine($"LoadFile4 STEP 失败: {stepFullPath}, errors={loadErrors}");
                }
                else if (importData != null)
                {
                    int loadErrors = 0;
                    partDoc = swApp.LoadFile4(stepFullPath, "r", importData, ref loadErrors) as ModelDoc2;
                    if (partDoc != null)
                    {
                        return true;
                    }

                    errorMessage = $"LoadFile4 失败（非 ImportStepData），errors={loadErrors}";
                }
                else
                {
                    errorMessage = "GetImportFileData 返回空";
                }
            }
            catch (Exception ex)
            {
                errorMessage = $"LoadFile4 异常: {ex.Message}";
                Debug.WriteLine($"LoadFile4 STEP 异常: {stepFullPath}, {ex.Message}");
            }

            int openErrors = 0;
            int openWarnings = 0;
            partDoc = swApp.OpenDoc6(
                stepFullPath,
                (int)swDocumentTypes_e.swDocPART,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                "",
                ref openErrors,
                ref openWarnings) as ModelDoc2;

            if (partDoc != null)
            {
                errorMessage = null;
                return true;
            }

            string fallback = $"OpenDoc6 失败，errors={openErrors}, warnings={openWarnings}";
            errorMessage = string.IsNullOrEmpty(errorMessage) ? fallback : $"{errorMessage}; {fallback}";
            return false;
        }
        finally
        {
            if (had3DInterconnectPref)
            {
                TrySet3DInterconnectEnabled(swApp, prev3DInterconnect);
            }
        }
    }

    private static bool TrySaveImportedDocAsSldprt(
        ModelDoc2 partDoc,
        string outputPath,
        out string? errorMessage,
        out int saveCode)
    {
        errorMessage = null;
        saveCode = 0;

        TryBreak3DInterconnectLinks(partDoc);

        int saveErrors = 0;
        int saveWarnings = 0;
        bool saveOk = partDoc.Extension.SaveAs(
            outputPath,
            (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
            (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
            null,
            ref saveErrors,
            ref saveWarnings);

        saveCode = saveErrors;
        if (saveOk && saveErrors == 0 && File.Exists(outputPath))
        {
            return true;
        }

        if (File.Exists(outputPath))
        {
            return true;
        }

        saveCode = partDoc.SaveAs3(
            outputPath,
            0,
            (int)swSaveAsOptions_e.swSaveAsOptions_Silent);

        if (File.Exists(outputPath))
        {
            return true;
        }

        errorMessage =
            $"Extension.SaveAs 返回 {saveOk}, errors={saveErrors}, warnings={saveWarnings}; SaveAs3={saveCode}（32=格式不可用，多为 3D Interconnect 链接文档）";
        return false;
    }

    private static void TryBreak3DInterconnectLinks(ModelDoc2 doc)
    {
        Feature? feat = doc.FirstFeature() as Feature;
        while (feat != null)
        {
            try
            {
                if (feat.Is3DInterconnectFeature)
                {
                    feat.BreakLink(false, false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"BreakLink 失败: {feat.Name}, {ex.Message}");
            }

            feat = feat.GetNextFeature() as Feature;
        }
    }

    private static bool TryGet3DInterconnectEnabled(SldWorks swApp, out bool enabled)
    {
        enabled = false;
        try
        {
            enabled = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"读取 3D Interconnect 首选项失败: {ex.Message}");
            return false;
        }
    }

    private static void TrySet3DInterconnectEnabled(SldWorks swApp, bool enabled)
    {
        try
        {
            swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swMultiCAD_Enable3DInterconnect, enabled);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"设置 3D Interconnect 首选项失败: {ex.Message}");
        }
    }

    public static bool IsStepFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string ext = Path.GetExtension(path);
        return ext.Equals(".step", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".stp", StringComparison.OrdinalIgnoreCase);
    }
}
