using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class DwgOutputPathSettings
    {
        public string OutputRootTemplate { get; set; } = "钣金";
        public string FallbackRootName { get; set; } = "钣金";
        public string LegacyTestRootFolder { get; set; } = "测试";
        public string WeldmentFolder { get; set; } = "焊接图";
        /// <summary>含焊接工艺的零件工程图 DWG 额外输出目录（位于「钣金」根目录下）。</summary>
        public string WeldingProcessFolder { get; set; } = "焊接";
        public string CncFolder { get; set; } = "CNC";
        public string EngineeringFolder { get; set; } = "工程图";
        public string SheetMetalFolder { get; set; } = "下料";
        /// <summary>展开下料子目录：板厚（mm）≥ <see cref="SheetMetalThickMinMm"/> 时使用。</summary>
        public string SheetMetalThickFolder { get; set; } = "厚下料";
        /// <summary>展开下料子目录：板厚（mm）&lt; <see cref="SheetMetalThickMinMm"/> 时使用。</summary>
        public string SheetMetalThinFolder { get; set; } = "薄下料";
        /// <summary>厚/薄分界（mm，含本值及以上为厚下料）。默认 2.5。</summary>
        public double SheetMetalThickMinMm { get; set; } = 2.5;
        public string SusThicknessPrefix { get; set; } = "sus";
    }

    public static class DwgOutputPaths
    {
        private static readonly object SyncLock = new object();
        private static DwgOutputPathSettings? _cached;

        public static DwgOutputPathSettings Get()
        {
            if (_cached != null)
            {
                return _cached;
            }

            lock (SyncLock)
            {
                if (_cached != null)
                {
                    return _cached;
                }

                _cached = LoadSettings();
                return _cached;
            }
        }

        /// <summary>
        /// 路径是否落在「散件」业务目录树下。散件零件的 DWG / 展开应留在零件旁，不要归集到所属装配体侧。
        /// </summary>
        public static bool IsSanjianScopedPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            return path.IndexOf("散件", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ResolveOutputRoot(string modelDirectory)
        {
            var settings = Get();
            string safeModelDir = (modelDirectory ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string currentFolder = Path.GetFileName(safeModelDir) ?? string.Empty;
            string template = settings.OutputRootTemplate ?? string.Empty;
            string rootName = template.Replace("{CurrentFolder}", currentFolder).Trim();
            if (string.IsNullOrWhiteSpace(rootName))
            {
                rootName = settings.FallbackRootName;
            }

            if (string.Equals(currentFolder, rootName, StringComparison.OrdinalIgnoreCase))
            {
                return safeModelDir;
            }

            return Path.Combine(safeModelDir, rootName);
        }

        /// <summary>
        /// 按实体导出展开 DWG 时使用的「钣金根」目录名：若输出根目录的最后一级文件夹名与 <paramref name="rootFolderName"/> 呈「{名}钣金」重复
        /// （例如 …\动力800x500x750\动力800x500x750钣金），则改为仅用 <see cref="DwgOutputPathSettings.FallbackRootName"/>（一般为「钣金」），避免多一层冗余。
        /// </summary>
        public static string GetEffectiveFlattenDwgRootFolderName(string? outputBaseDirectory, string rootFolderName)
        {
            var settings = Get();
            string fallback = string.IsNullOrWhiteSpace(settings.FallbackRootName) ? "钣金" : settings.FallbackRootName.Trim();

            if (string.IsNullOrWhiteSpace(rootFolderName))
            {
                return fallback;
            }

            string trimmedRoot = rootFolderName.Trim();
            if (string.IsNullOrWhiteSpace(outputBaseDirectory))
            {
                return trimmedRoot;
            }

            string baseTrim = outputBaseDirectory.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string leaf = Path.GetFileName(baseTrim);
            if (string.IsNullOrEmpty(leaf))
            {
                return trimmedRoot;
            }

            if (trimmedRoot.Equals(leaf + "钣金", StringComparison.OrdinalIgnoreCase))
            {
                return fallback;
            }

            return trimmedRoot;
        }

        public static string BuildMaterialThicknessFolderName(ModelDoc2 modelDoc, string thickness)
        {
            var settings = Get();
            if (modelDoc is not PartDoc partDoc)
            {
                return thickness;
            }

            try
            {
                string materialDb = string.Empty;
                string materialName = partDoc.GetMaterialPropertyName(out materialDb) ?? string.Empty;
                if (asm2bom.IsStainlessMaterial(materialName))
                {
                    return (settings.SusThicknessPrefix ?? "sus") + thickness;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取材质失败，按普通厚度目录处理: {ex.Message}");
            }

            return thickness;
        }

        /// <summary>按板厚（mm）返回展开下料「厚/薄」子文件夹名，与 <c>exportdwg2_body</c> 输出路径一致。</summary>
        public static string GetSheetMetalGaugeCategoryFolder(double thicknessMm)
        {
            var s = Get();
            double minMm = s.SheetMetalThickMinMm;
            if (double.IsNaN(minMm) || minMm < 0)
            {
                minMm = 2.5;
            }

            string thick = string.IsNullOrWhiteSpace(s.SheetMetalThickFolder) ? "厚下料" : s.SheetMetalThickFolder.Trim();
            string thin = string.IsNullOrWhiteSpace(s.SheetMetalThinFolder) ? "薄下料" : s.SheetMetalThinFolder.Trim();
            return thicknessMm + 1e-9 >= minMm ? thick : thin;
        }

        /// <summary>与 drw2dwg 一致：工程图转 DWG 时的输出目录（钣金零件不再使用「工程图\板厚」子目录）。</summary>
        /// <param name="drawingFileDirectory">工程图 .slddrw 所在目录（用于默认输出根）。</param>
        /// <param name="outputRootModelDirectoryOverride">非空时用该目录参与 <see cref="ResolveOutputRoot"/>（例如主装配体 .sldasm 所在文件夹），使 DWG 落在装配体侧「钣金\工程图」而非零件旁。</param>
        public static string ResolveDrawingDwgOutputDirectory(string drawingFileDirectory, ModelDoc2 referencedDocument, string? outputRootModelDirectoryOverride = null)
        {
            string rootModelDir = !string.IsNullOrWhiteSpace(outputRootModelDirectoryOverride)
                ? outputRootModelDirectoryOverride.Trim()
                : drawingFileDirectory;
            string outputRoot = ResolveOutputRoot(rootModelDir);
            var pathSettings = Get();
            if (referencedDocument.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return Path.Combine(outputRoot, pathSettings.WeldmentFolder);
            }

            double thickness = get_thickness.run(referencedDocument);
            if (thickness == 0)
            {
                return Path.Combine(outputRoot, pathSettings.CncFolder);
            }

            return Path.Combine(outputRoot, pathSettings.EngineeringFolder);
        }

        /// <summary>当前规则下工程图 DWG 的完整路径（不含兼容旧目录）。</summary>
        /// <param name="sheetNameSuffix">多图纸分别导出时在文件名后追加的 sheet 名称（会自动清理非法字符）。</param>
        public static string GetDrawingDwgFilePath(
            string drawingFullPath,
            ModelDoc2 referencedDocument,
            string? outputRootModelDirectoryOverride = null,
            string? sheetNameSuffix = null)
        {
            string? dir = Path.GetDirectoryName(drawingFullPath);
            if (string.IsNullOrEmpty(dir))
            {
                return string.Empty;
            }

            string folder = ResolveDrawingDwgOutputDirectory(dir, referencedDocument, outputRootModelDirectoryOverride);
            string baseName = SanitizeDwgOutputFileName(Path.GetFileNameWithoutExtension(drawingFullPath));
            if (!string.IsNullOrWhiteSpace(sheetNameSuffix))
            {
                baseName += "_" + SanitizeDrawingDwgFileNamePart(sheetNameSuffix);
            }

            return Path.Combine(folder, baseName + ".dwg");
        }

        /// <summary>
        /// 含焊接工艺的零件工程图 DWG 额外输出路径：位于 <see cref="ResolveOutputRoot"/> 的「钣金」根目录下（例如 …\钣金\焊接\xxx.dwg）。
        /// </summary>
        public static string GetWeldingProcessDrawingDwgFilePath(
            string drawingFullPath,
            string? outputRootModelDirectoryOverride = null,
            string? sheetNameSuffix = null)
        {
            string? dir = Path.GetDirectoryName(drawingFullPath);
            if (string.IsNullOrEmpty(dir))
            {
                return string.Empty;
            }

            string rootModelDir = !string.IsNullOrWhiteSpace(outputRootModelDirectoryOverride)
                ? outputRootModelDirectoryOverride.Trim()
                : dir;
            var pathSettings = Get();
            string folder = Path.Combine(
                ResolveOutputRoot(rootModelDir),
                string.IsNullOrWhiteSpace(pathSettings.WeldingProcessFolder)
                    ? "焊接"
                    : pathSettings.WeldingProcessFolder.Trim());
            string baseName = SanitizeDwgOutputFileName(Path.GetFileNameWithoutExtension(drawingFullPath));
            if (!string.IsNullOrWhiteSpace(sheetNameSuffix))
            {
                baseName += "_" + SanitizeDrawingDwgFileNamePart(sheetNameSuffix);
            }

            return Path.Combine(folder, baseName + ".dwg");
        }

        /// <summary>查找已存在的工程图 DWG：先试当前规则路径，再兼容旧版「工程图\板厚或 sus 前缀\」。</summary>
        public static bool TryResolveExistingDrawingDwgPath(
            string drawingFullPath,
            ModelDoc2 referencedDocument,
            out string dwgPath,
            string? outputRootModelDirectoryOverride = null,
            string? sheetNameSuffix = null)
        {
            dwgPath = GetDrawingDwgFilePath(
                drawingFullPath,
                referencedDocument,
                outputRootModelDirectoryOverride,
                sheetNameSuffix);
            if (!string.IsNullOrEmpty(dwgPath) && File.Exists(dwgPath))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(sheetNameSuffix))
            {
                string legacy = GetDrawingDwgFilePath(drawingFullPath, referencedDocument, outputRootModelDirectoryOverride);
                if (!string.IsNullOrEmpty(legacy) && File.Exists(legacy))
                {
                    dwgPath = legacy;
                    return true;
                }
            }

            // 已指定装配体输出根时，只认装配体侧 DWG，不再回退到零件目录下的「钣金\工程图」。
            if (!string.IsNullOrWhiteSpace(outputRootModelDirectoryOverride))
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(drawingFullPath);
            string baseName = Path.GetFileNameWithoutExtension(drawingFullPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
            {
                return false;
            }

            if (referencedDocument.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            if (get_thickness.run(referencedDocument) == 0)
            {
                return false;
            }

            var pathSettings = Get();
            string outputRoot = ResolveOutputRoot(dir);
            string engRoot = Path.Combine(outputRoot, pathSettings.EngineeringFolder);
            if (!Directory.Exists(engRoot))
            {
                return false;
            }

            try
            {
                foreach (string sub in Directory.GetDirectories(engRoot))
                {
                    string candidate = Path.Combine(sub, baseName + ".dwg");
                    if (File.Exists(candidate))
                    {
                        dwgPath = candidate;
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveExistingDrawingDwgPath 扫描旧目录失败: {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// 与 <see cref="drw2dwg"/> 导出位置一致：模型主文件名对应的工程图 DWG 是否已存在。
        /// 传入主装配体目录时只匹配装配体侧「钣金\工程图|CNC|焊接」等；未传入时才匹配零件旁旧路径。
        /// 不要求同目录 <c>.slddrw</c> 仍存在（DWG 列与 SLDDRW 列独立）。
        /// </summary>
        /// <param name="dwgOutputRootModelDirectoryOverride">与导出一致时传入主装配体目录，否则仅匹配零件旁旧路径。</param>
        public static bool ExportedDrawingDwgExists(string modelFullPath, ModelDoc2 modelDoc, string? dwgOutputRootModelDirectoryOverride = null)
        {
            if (string.IsNullOrWhiteSpace(modelFullPath) || modelDoc == null)
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(modelFullPath);
            string modelBase = Path.GetFileNameWithoutExtension(modelFullPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(modelBase))
            {
                return false;
            }

            // 仅用路径推算 DWG 文件名；不要求 .slddrw 仍在磁盘上
            string primaryDrw = Path.Combine(dir, modelBase + ".slddrw");

            if (TryResolveExistingDrawingDwgPath(primaryDrw, modelDoc, out string dwgPath, dwgOutputRootModelDirectoryOverride)
                && !string.IsNullOrEmpty(dwgPath)
                && File.Exists(dwgPath))
            {
                return true;
            }

            return AnySheetSuffixedDrawingDwgExists(primaryDrw, modelDoc, dwgOutputRootModelDirectoryOverride);
        }

        /// <summary>多图纸分别导出时，匹配「工程图名_sheet名.dwg」是否已存在。</summary>
        public static bool AnySheetSuffixedDrawingDwgExists(
            string drawingFullPath,
            ModelDoc2 referencedDocument,
            string? outputRootModelDirectoryOverride = null)
        {
            string? dir = Path.GetDirectoryName(drawingFullPath);
            string baseName = Path.GetFileNameWithoutExtension(drawingFullPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
            {
                return false;
            }

            string folder = ResolveDrawingDwgOutputDirectory(dir, referencedDocument, outputRootModelDirectoryOverride);
            return Directory.Exists(folder) && Directory.GetFiles(folder, baseName + "_*.dwg").Length > 0;
        }

        /// <summary>
        /// 不打开模型：仅在装配体侧「钣金\工程图|CNC|焊接」与「机加」下按零件主文件名查 DWG（零件出图状态 DWG 列权威扫描）。
        /// </summary>
        public static bool AssemblySideDrawingDwgExists(string modelFullPath, string assemblyDirectory)
        {
            if (string.IsNullOrWhiteSpace(modelFullPath) || string.IsNullOrWhiteSpace(assemblyDirectory))
            {
                return false;
            }

            string baseName = SanitizeDwgOutputFileName(Path.GetFileNameWithoutExtension(modelFullPath));
            if (string.IsNullOrEmpty(baseName))
            {
                return false;
            }

            string asmDir = assemblyDirectory.Trim();
            var settings = Get();
            string asmRoot = ResolveOutputRoot(asmDir);
            return DwgExistsInFolderTree(Path.Combine(asmRoot, settings.EngineeringFolder ?? "工程图"), baseName)
                || DwgExistsInFolderTree(Path.Combine(asmRoot, settings.CncFolder ?? "CNC"), baseName)
                || DwgExistsInFolderTree(
                    Path.Combine(
                        asmRoot,
                        string.IsNullOrWhiteSpace(settings.WeldingProcessFolder) ? "焊接" : settings.WeldingProcessFolder.Trim()),
                    baseName)
                || DwgExistsInFolderTree(Path.Combine(asmDir, "机加"), baseName);
        }

        private static bool DwgExistsInFolderTree(string folder, string baseName)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(baseName) || !Directory.Exists(folder))
            {
                return false;
            }

            try
            {
                if (File.Exists(Path.Combine(folder, baseName + ".dwg")))
                {
                    return true;
                }

                if (Directory.GetFiles(folder, baseName + "_*.dwg").Length > 0)
                {
                    return true;
                }

                foreach (string sub in Directory.GetDirectories(folder))
                {
                    if (File.Exists(Path.Combine(sub, baseName + ".dwg")))
                    {
                        return true;
                    }

                    if (Directory.GetFiles(sub, baseName + "_*.dwg").Length > 0)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DwgExistsInFolderTree({folder}): {ex.Message}");
            }

            return false;
        }

        public static string SanitizeDrawingDwgFileNamePart(string value)
        {
            string cleaned = (value ?? string.Empty).Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                cleaned = cleaned.Replace(invalid, '_');
            }

            return cleaned.Trim();
        }

        /// <summary>
        /// 清洗 DWG 输出文件名中的非法字符和 SolidWorks/SaveAs4 不友好的字符。
        /// 全角括号（）、〔〕、【】等替换为半角对应符；其余非法字符替换为下划线。
        /// </summary>
        public static string SanitizeDwgOutputFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }

            string cleaned = fileName.Trim();

            // 全角括号映射为半角（Path.GetInvalidFileNameChars 不含这些，但 SolidWorks SaveAs4 会报错"路径的形式不合法"）
            cleaned = cleaned.Replace('（', '(');
            cleaned = cleaned.Replace('）', ')');
            cleaned = cleaned.Replace('〔', '[');
            cleaned = cleaned.Replace('〕', ']');
            cleaned = cleaned.Replace('【', '[');
            cleaned = cleaned.Replace('】', ']');
            cleaned = cleaned.Replace('《', '<');
            cleaned = cleaned.Replace('》', '>');
            cleaned = cleaned.Replace('「', '[');
            cleaned = cleaned.Replace('」', ']');

            // 替换其余非法文件名字符
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                cleaned = cleaned.Replace(invalid, '_');
            }

            return cleaned.Trim();
        }

        private static DwgOutputPathSettings LoadSettings()
        {
            var defaults = new DwgOutputPathSettings();
            try
            {
                string? configPath = asm2bom.ResolvePluginOutputFilePath("dwg_output_paths.json");
                if (string.IsNullOrWhiteSpace(configPath))
                {
                    return defaults;
                }

                string json = File.ReadAllText(configPath);
                DwgOutputPathSettings? loaded = JsonConvert.DeserializeObject<DwgOutputPathSettings>(json);
                if (loaded == null)
                {
                    return defaults;
                }

                return MergeWithDefaults(loaded, defaults);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取 dwg_output_paths.json 失败，使用默认配置: {ex.Message}");
                return defaults;
            }
        }

        private static DwgOutputPathSettings MergeWithDefaults(DwgOutputPathSettings loaded, DwgOutputPathSettings defaults)
        {
            loaded.OutputRootTemplate = NormalizeOrDefault(loaded.OutputRootTemplate, defaults.OutputRootTemplate);
            loaded.FallbackRootName = NormalizeOrDefault(loaded.FallbackRootName, defaults.FallbackRootName);
            loaded.LegacyTestRootFolder = NormalizeOrDefault(loaded.LegacyTestRootFolder, defaults.LegacyTestRootFolder);
            loaded.WeldmentFolder = NormalizeOrDefault(loaded.WeldmentFolder, defaults.WeldmentFolder);
            loaded.WeldingProcessFolder = NormalizeOrDefault(loaded.WeldingProcessFolder, defaults.WeldingProcessFolder);
            loaded.CncFolder = NormalizeOrDefault(loaded.CncFolder, defaults.CncFolder);
            loaded.EngineeringFolder = NormalizeOrDefault(loaded.EngineeringFolder, defaults.EngineeringFolder);
            loaded.SheetMetalFolder = NormalizeOrDefault(loaded.SheetMetalFolder, defaults.SheetMetalFolder);
            loaded.SheetMetalThickFolder = NormalizeOrDefault(loaded.SheetMetalThickFolder, defaults.SheetMetalThickFolder);
            loaded.SheetMetalThinFolder = NormalizeOrDefault(loaded.SheetMetalThinFolder, defaults.SheetMetalThinFolder);
            if (double.IsNaN(loaded.SheetMetalThickMinMm) || loaded.SheetMetalThickMinMm <= 0)
            {
                loaded.SheetMetalThickMinMm = defaults.SheetMetalThickMinMm;
            }

            loaded.SusThicknessPrefix = NormalizeOrDefault(loaded.SusThicknessPrefix, defaults.SusThicknessPrefix);
            return loaded;
        }

        private static string NormalizeOrDefault(string? value, string fallback)
        {
            string cleaned = (value ?? string.Empty).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }
    }
}
