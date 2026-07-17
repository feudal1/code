using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace tools;

/// <summary>
/// 隐藏装配体中非管件零件后，将整个装配体导出为单个 STEP（落在主装配体目录「方管」下）；
/// 可见管件组件实例名对齐为对应 .sldprt 文件名；隐藏与重命名导出后保留，不自动复原。
/// </summary>
public static class asm_pipe_assembly_step
{
    public static int run(SldWorks swApp, ModelDoc2 swModel)
    {
        if (swApp == null || swModel == null)
        {
            Console.WriteLine("错误：SolidWorks 或装配体未初始化。");
            return 0;
        }

        if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            Console.WriteLine("错误：当前文档不是装配体。");
            return 0;
        }

        string asmPath = swModel.GetPathName()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(asmPath))
        {
            Console.WriteLine("错误：装配体尚未保存，请先保存。");
            return 0;
        }

        if (!asm2bom.HasBomPartListForAssembly(swModel))
        {
            Console.WriteLine("当前装配体尚无 BOM 零件缓存，正在执行 asm2bom…");
            int bomResult = asm2bom.run(swApp, swModel, "零件", false).GetAwaiter().GetResult();
            if (bomResult != 0)
            {
                Console.WriteLine("错误：无法通过 asm2bom 生成零件清单。");
                return 0;
            }
        }

        List<BomPartExportInfo> bomParts = asm2bom.GetLastBomParts();
        if (bomParts.Count > 0 && bomParts.TrueForAll(p => p == null || string.IsNullOrWhiteSpace(p.Category)))
        {
            Console.WriteLine("BOM 缓存缺少「类别」，正在重新 asm2bom…");
            int bomRefresh = asm2bom.run(swApp, swModel, "零件", false).GetAwaiter().GetResult();
            if (bomRefresh == 0)
            {
                bomParts = asm2bom.GetLastBomParts();
            }
        }

        var pipeBomPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BomPartExportInfo bomPart in bomParts)
        {
            if (bomPart == null
                || !asm2bom.IsPipePartCategory(bomPart.Category)
                || string.IsNullOrWhiteSpace(bomPart.PartPath))
            {
                continue;
            }

            string normalized = NormalizePath(bomPart.PartPath);
            if (!string.IsNullOrEmpty(normalized))
            {
                pipeBomPaths.Add(normalized);
            }
        }

        var asmDoc = (AssemblyDoc)swModel;
        object[]? allComponents = asmDoc.GetComponents(false) as object[];
        if (allComponents == null || allComponents.Length == 0)
        {
            Console.WriteLine("错误：装配体中无组件。");
            return 0;
        }

        int hiddenCount = 0;
        int pipeVisibleCount = 0;
        var visiblePipeComponents = new List<(Component2 Comp, string CompPath)>();

        foreach (object compObj in allComponents)
        {
            if (compObj is not Component2 comp)
            {
                continue;
            }

            string? compPath = comp.GetPathName()?.Trim();
            if (string.IsNullOrEmpty(compPath)
                || !compPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                compPath = Path.GetFullPath(compPath);
            }
            catch
            {
                // 保留原路径
            }

            bool isPipe = pipeBomPaths.Contains(NormalizePath(compPath));
            int previousVisible;
            try
            {
                previousVisible = comp.Visible;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取组件可见性失败：{comp.Name2}，{ex.Message}");
                continue;
            }

            int targetVisible = isPipe
                ? (int)swComponentVisibilityState_e.swComponentVisible
                : (int)swComponentVisibilityState_e.swComponentHidden;

            if (previousVisible != targetVisible)
            {
                try
                {
                    comp.Visible = targetVisible;
                    if (isPipe)
                    {
                        pipeVisibleCount++;
                    }
                    else
                    {
                        hiddenCount++;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"设置组件可见性失败：{comp.Name2}，{ex.Message}");
                }
            }
            else if (isPipe)
            {
                pipeVisibleCount++;
            }

            if (isPipe && targetVisible == (int)swComponentVisibilityState_e.swComponentVisible)
            {
                visiblePipeComponents.Add((comp, compPath));
            }
        }

        if (pipeVisibleCount == 0)
        {
            Console.WriteLine("错误：装配体中未找到 BOM 类别为「管件」的零件，无法导出管件装配体 STEP。");
            return 0;
        }

        int renamedCount = AlignVisiblePipeComponentNamesForStepExport(visiblePipeComponents);

        try
        {
            swModel.GraphicsRedraw2();
        }
        catch
        {
            // 忽略重绘失败
        }

        string? asmDir = Path.GetDirectoryName(asmPath);
        if (string.IsNullOrWhiteSpace(asmDir))
        {
            Console.WriteLine("错误：无法解析装配体目录。");
            return 0;
        }

        string asmName = Path.GetFileNameWithoutExtension(asmPath);
        string outputDir = Path.Combine(asmDir, "方管");
        if (!Directory.Exists(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        string outputPath = Path.Combine(outputDir, $"{asmName}_管件装配.STEP");
        int saveResult = one2step.SaveStepAsAp214(swModel, outputPath, swApp);
        if (saveResult != 0 && !File.Exists(outputPath))
        {
            Console.WriteLine($"错误：管件装配体 STEP 导出失败（SaveAs 返回 {saveResult}）。");
            return 0;
        }

        Console.WriteLine(
            $"管件装配体 STEP 已导出：按 BOM 保留 {pipeVisibleCount} 个管件实例，隐藏 {hiddenCount} 个非管件实例，重命名 {renamedCount} 个管件节点为 .sldprt 文件名。输出：{outputPath}");
        return 1;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }

    private static int AlignVisiblePipeComponentNamesForStepExport(
        IReadOnlyList<(Component2 Comp, string CompPath)> visiblePipeComponents)
    {
        var baseNameUsage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int renamedCount = 0;

        foreach ((Component2 comp, string compPath) in visiblePipeComponents)
        {
            string baseName = Path.GetFileNameWithoutExtension(compPath);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                continue;
            }

            string targetLeafName = AllocateUniqueStepExportComponentLeafName(baseName, baseNameUsage);
            string currentName2 = comp.Name2?.Trim() ?? string.Empty;
            string currentLeaf = GetComponentNameLeaf(currentName2);
            if (string.Equals(currentLeaf, targetLeafName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string parentPrefix = GetComponentNameParentPrefix(currentName2);
            string targetName2 = string.IsNullOrEmpty(parentPrefix)
                ? targetLeafName
                : parentPrefix + "/" + targetLeafName;

            try
            {
                comp.Name2 = targetName2;
                renamedCount++;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"管件 STEP 组件重命名失败：{currentName2} -> {targetName2}，{ex.Message}");
            }
        }

        return renamedCount;
    }

    private static string AllocateUniqueStepExportComponentLeafName(string baseName, Dictionary<string, int> usage)
    {
        if (!usage.TryGetValue(baseName, out int count))
        {
            usage[baseName] = 1;
            return baseName;
        }

        count++;
        usage[baseName] = count;
        return baseName + "-" + count;
    }

    private static string GetComponentNameLeaf(string name2)
    {
        if (string.IsNullOrEmpty(name2))
        {
            return string.Empty;
        }

        int slashIndex = name2.LastIndexOf('/');
        return slashIndex >= 0 && slashIndex < name2.Length - 1
            ? name2.Substring(slashIndex + 1)
            : name2;
    }

    private static string GetComponentNameParentPrefix(string name2)
    {
        if (string.IsNullOrEmpty(name2))
        {
            return string.Empty;
        }

        int slashIndex = name2.LastIndexOf('/');
        return slashIndex > 0 ? name2.Substring(0, slashIndex) : string.Empty;
    }
}
