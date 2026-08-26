using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 装配体 Pack and Go（打包）到指定文件夹（供 HTTP / Cursor 桥接、工具栏与右键菜单）。
    /// </summary>
    public static class AssemblyPackAndGoService
    {
        /// <summary>
        /// 与 SW 界面「展平到最少文件夹」一致：装配体目录内保留相对子目录；
        /// 装配体目录外的引用仅保留源路径最后一级文件夹名。
        /// </summary>
        private static string ResolveMinimalFolderSavePath(
            string sourceFullPath,
            string assemblyDirectory,
            string destinationRoot)
        {
            string fileName = Path.GetFileName(sourceFullPath);
            if (string.IsNullOrEmpty(fileName))
            {
                return Path.Combine(destinationRoot, sourceFullPath);
            }

            string? sourceDir = Path.GetDirectoryName(sourceFullPath);
            if (string.IsNullOrEmpty(sourceDir))
            {
                return Path.Combine(destinationRoot, fileName);
            }

            sourceDir = Path.GetFullPath(sourceDir);
            string relativePart;
            if (sourceDir.StartsWith(assemblyDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sourceDir, assemblyDirectory, StringComparison.OrdinalIgnoreCase))
            {
                relativePart = string.Equals(sourceDir, assemblyDirectory, StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : sourceDir.Substring(assemblyDirectory.Length + 1);
            }
            else
            {
                relativePart = Path.GetFileName(sourceDir) ?? string.Empty;
            }

            return string.IsNullOrEmpty(relativePart)
                ? Path.Combine(destinationRoot, fileName)
                : Path.Combine(destinationRoot, relativePart, fileName);
        }

        private static bool TryApplyMinimalFolderSavePaths(
            PackAndGo packAndGo,
            string assemblyPath,
            string destinationRoot,
            out string errorMessage)
        {
            errorMessage = string.Empty;

            if (!packAndGo.GetDocumentNames(out object sourceNamesObj) || sourceNamesObj == null)
            {
                errorMessage = "GetDocumentNames 失败";
                return false;
            }

            string[]? sourceNames = CoerceStringArray(sourceNamesObj);
            if (sourceNames == null || sourceNames.Length == 0)
            {
                errorMessage = "Pack and Go 文件列表为空";
                return false;
            }

            string asmDir = Path.GetFullPath(Path.GetDirectoryName(assemblyPath) ?? string.Empty)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string destRoot = destinationRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            var saveToNames = new string[sourceNames.Length];
            for (int i = 0; i < sourceNames.Length; i++)
            {
                saveToNames[i] = ResolveMinimalFolderSavePath(sourceNames[i], asmDir, destRoot);
                string? dir = Path.GetDirectoryName(saveToNames[i]);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }

            if (!packAndGo.SetDocumentSaveToNames(saveToNames))
            {
                errorMessage = "SetDocumentSaveToNames 失败";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 与 SW 界面「保存到单一文件夹」一致：全部文件落到目标根目录；重名时加父文件夹前缀。
        /// </summary>
        private static bool TryApplySingleFolderSavePaths(
            PackAndGo packAndGo,
            string destinationRoot,
            out string errorMessage)
        {
            errorMessage = string.Empty;

            object namesObj = null!;
            if (packAndGo.GetDocumentSaveToNames(out namesObj, out _) && namesObj != null)
            {
                // 优先用 SetSaveToName 之后的保存路径，避免 GetDocumentNames 只解出装配体自身。
            }
            else if (!packAndGo.GetDocumentNames(out namesObj) || namesObj == null)
            {
                errorMessage = "GetDocumentNames 失败";
                return false;
            }

            string[]? sourceNames = CoerceStringArray(namesObj);
            if (sourceNames == null || sourceNames.Length == 0)
            {
                errorMessage = "Pack and Go 文件列表为空";
                return false;
            }

            string destRoot = destinationRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(destRoot);

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var saveToNames = new string[sourceNames.Length];
            for (int i = 0; i < sourceNames.Length; i++)
            {
                string fileName = Path.GetFileName(sourceNames[i]);
                if (string.IsNullOrEmpty(fileName))
                {
                    fileName = $"file_{i}";
                }

                string candidate = fileName;
                if (!usedNames.Add(candidate))
                {
                    string parentName = Path.GetFileName(Path.GetDirectoryName(sourceNames[i]) ?? string.Empty);
                    if (string.IsNullOrEmpty(parentName))
                    {
                        parentName = "dup";
                    }

                    candidate = parentName + "_" + fileName;
                    int n = 2;
                    while (!usedNames.Add(candidate))
                    {
                        candidate = $"{parentName}_{n}_{fileName}";
                        n++;
                    }
                }

                saveToNames[i] = Path.Combine(destRoot, candidate);
            }

            if (!packAndGo.SetDocumentSaveToNames(saveToNames))
            {
                errorMessage = "SetDocumentSaveToNames 失败";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 当前装配体所在目录下、以装配体文件名（不含扩展名）命名的子文件夹。
        /// </summary>
        public static bool TryBuildSiblingNamedFolder(
            string assemblyPath,
            out string destinationFolder,
            out string errorMessage)
        {
            destinationFolder = string.Empty;
            errorMessage = string.Empty;

            assemblyPath = (assemblyPath ?? string.Empty).Trim();
            if (assemblyPath.Length == 0 || !File.Exists(assemblyPath))
            {
                errorMessage = "请先保存装配体文件";
                return false;
            }

            string? asmDir = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrEmpty(asmDir) || !Directory.Exists(asmDir))
            {
                errorMessage = "无法解析装配体所在文件夹";
                return false;
            }

            string name = Path.GetFileNameWithoutExtension(assemblyPath) ?? string.Empty;
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            name = name.Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(name))
            {
                errorMessage = "装配体文件名无效，无法创建打包文件夹";
                return false;
            }

            destinationFolder = Path.Combine(asmDir, name);
            if (File.Exists(destinationFolder) && !Directory.Exists(destinationFolder))
            {
                errorMessage = $"目标路径已存在且不是文件夹：{destinationFolder}";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 在装配体同级创建同名文件夹，并以单一文件夹模式 Pack and Go。
        /// </summary>
        public static bool TryPackToSiblingNamedFolder(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            out int fileCount,
            out string resolvedDestination,
            out string errorMessage)
        {
            fileCount = 0;
            resolvedDestination = string.Empty;
            errorMessage = string.Empty;

            if (assemblyModel == null)
            {
                errorMessage = "目标文档不是装配体";
                return false;
            }

            string asmPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (!TryBuildSiblingNamedFolder(asmPath, out string dest, out errorMessage))
            {
                return false;
            }

            return TryPack(
                swApp,
                assemblyModel,
                dest,
                out fileCount,
                out resolvedDestination,
                out errorMessage,
                flattenToSingleFolder: true);
        }

        /// <summary>装配体同级、随出图流程生成的输出目录名。</summary>
        public static readonly string[] SiblingOutputFolderNames = { "钣金", "方管" };

        /// <summary>打包模型（同名子文件夹 + 单一文件夹 Pack and Go，可选复制钣金/方管）的结果。</summary>
        public sealed class PackModelOperationResult
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string AssemblyPath { get; set; } = "";
            public string DestinationFolder { get; set; } = "";
            public int FileCount { get; set; }
            public IReadOnlyList<string> CopiedFolders { get; set; } = Array.Empty<string>();
            public IReadOnlyList<string> MissingFolders { get; set; } = Array.Empty<string>();
            public IReadOnlyList<string> CopyErrors { get; set; } = Array.Empty<string>();
            public string ZipPath { get; set; } = "";
            public string ZipError { get; set; } = "";
        }

        /// <summary>
        /// 在装配体同级创建同名文件夹并 Pack and Go；可选复制「钣金」「方管」。
        /// 缺其中一个目录仍视为打包成功。过程写入插件日志库（<c>plugin_logs.db</c>）。
        /// </summary>
        public static PackModelOperationResult ExecutePackModel(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            bool copySheetAndTubeFolders,
            bool compressToZip = false)
        {
            string asmPath = assemblyModel?.GetPathName()?.Trim() ?? string.Empty;
            PluginRuntimeLog.BeginEntry("SolidWorks", "打包模型", asmPath);
            bool ok = false;
            try
            {
                PluginRuntimeLog.WriteLine(
                    "[pack_model] 开始；装配体=" + asmPath
                    + "；复制钣金/方管=" + (copySheetAndTubeFolders ? "是" : "否")
                    + "；压缩zip=" + (compressToZip ? "是" : "否"));

                if (swApp == null)
                {
                    PluginRuntimeLog.WriteLine("[pack_model] 失败：SolidWorks 未连接");
                    return FailPack("SolidWorks 未连接", asmPath);
                }

                if (!TryPackToSiblingNamedFolder(
                        swApp,
                        assemblyModel,
                        out int fileCount,
                        out string resolvedDestination,
                        out string packErr))
                {
                    PluginRuntimeLog.WriteLine("[pack_model] Pack and Go 失败：" + packErr);
                    return FailPack(packErr, asmPath);
                }

                string destDisplay = resolvedDestination.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                PluginRuntimeLog.WriteLine(
                    "[pack_model] Pack and Go 完成；文件数=" + fileCount + "；目标=" + destDisplay);

                var copied = new List<string>();
                var missing = new List<string>();
                var copyErrors = new List<string>();
                string message = $"已打包 {fileCount} 个文件到 {destDisplay}";

                if (copySheetAndTubeFolders)
                {
                    CopySiblingOutputFolders(
                        asmPath,
                        resolvedDestination,
                        copied,
                        missing,
                        copyErrors);
                    string copySummary = BuildCopySummary(copied, missing, copyErrors);
                    if (!string.IsNullOrWhiteSpace(copySummary))
                    {
                        message += "；" + copySummary;
                    }

                    PluginRuntimeLog.WriteLine("[pack_model] 复制结果：" + copySummary);
                    if (missing.Count > 0)
                    {
                        PluginRuntimeLog.WriteLine(
                            "[pack_model] 缺少文件夹（已跳过复制，模型仍已打包）："
                            + string.Join("、", missing));
                    }

                    if (copyErrors.Count > 0)
                    {
                        PluginRuntimeLog.WriteLine(
                            "[pack_model] 复制出错（模型仍已打包）：" + string.Join("；", copyErrors));
                    }
                }

                string zipPath = string.Empty;
                string zipError = string.Empty;
                if (compressToZip)
                {
                    if (TryZipPackedFolder(destDisplay, out zipPath, out zipError))
                    {
                        message += "；已压缩 " + zipPath;
                        PluginRuntimeLog.WriteLine("[pack_model] 已压缩：" + zipPath);
                    }
                    else
                    {
                        PluginRuntimeLog.WriteLine("[pack_model] 压缩 zip 失败：" + zipError);
                        message += "；压缩 zip 失败：" + zipError;
                    }
                }

                ok = true;
                PluginRuntimeLog.WriteLine("[pack_model] 完成");
                return new PackModelOperationResult
                {
                    Success = true,
                    Message = message,
                    AssemblyPath = asmPath,
                    DestinationFolder = resolvedDestination,
                    FileCount = fileCount,
                    CopiedFolders = copied,
                    MissingFolders = missing,
                    CopyErrors = copyErrors,
                    ZipPath = zipPath,
                    ZipError = zipError
                };
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine("[pack_model] 异常：" + ex);
                return FailPack(ex.Message, asmPath);
            }
            finally
            {
                PluginRuntimeLog.EndEntry(ok);
            }
        }

        public static string FormatMissingFoldersNotice(IReadOnlyList<string> missingFolders)
        {
            if (missingFolders == null || missingFolders.Count == 0)
            {
                return string.Empty;
            }

            var names = new List<string>(missingFolders.Count);
            foreach (string n in missingFolders)
            {
                if (!string.IsNullOrWhiteSpace(n))
                {
                    names.Add("「" + n.Trim() + "」");
                }
            }

            if (names.Count == 0)
            {
                return string.Empty;
            }

            return "装配体目录下没有" + string.Join("、", names) + "文件夹，已跳过复制；模型仍已打包。";
        }

        private static PackModelOperationResult FailPack(string message, string assemblyPath)
        {
            return new PackModelOperationResult
            {
                Success = false,
                Message = string.IsNullOrWhiteSpace(message) ? "打包模型失败" : message,
                AssemblyPath = assemblyPath ?? string.Empty
            };
        }

        /// <summary>
        /// 把装配体所在目录下的「钣金」「方管」文件夹复制到打包目标目录内（保留子目录结构）。
        /// 源目录不存在则记入 <paramref name="missingFolders"/> 并跳过，不视为失败。
        /// 单个目录复制异常记入 <paramref name="copyErrors"/>，不影响其它目录。
        /// </summary>
        public static bool TryCopySiblingOutputFolders(
            string assemblyPath,
            string destinationFolder,
            out int copiedFolderCount,
            out string copySummary,
            out string errorMessage)
        {
            var copied = new List<string>();
            var missing = new List<string>();
            var copyErrors = new List<string>();
            bool ok = CopySiblingOutputFolders(
                assemblyPath,
                destinationFolder,
                copied,
                missing,
                copyErrors);
            copiedFolderCount = copied.Count;
            copySummary = BuildCopySummary(copied, missing, copyErrors);
            errorMessage = ok || copyErrors.Count == 0
                ? string.Empty
                : string.Join("；", copyErrors);
            if (!ok && string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = "复制钣金/方管失败";
            }

            return ok;
        }

        private static bool CopySiblingOutputFolders(
            string assemblyPath,
            string destinationFolder,
            List<string> copied,
            List<string> missing,
            List<string> copyErrors)
        {
            assemblyPath = (assemblyPath ?? string.Empty).Trim();
            destinationFolder = (destinationFolder ?? string.Empty).Trim();
            if (assemblyPath.Length == 0 || destinationFolder.Length == 0)
            {
                copyErrors.Add("装配体路径或目标文件夹为空");
                PluginRuntimeLog.WriteLine("[pack_model] 复制失败：装配体路径或目标文件夹为空");
                return false;
            }

            string? asmDir = Path.GetDirectoryName(assemblyPath);
            if (string.IsNullOrEmpty(asmDir) || !Directory.Exists(asmDir))
            {
                copyErrors.Add("无法解析装配体所在文件夹");
                PluginRuntimeLog.WriteLine("[pack_model] 复制失败：无法解析装配体所在文件夹");
                return false;
            }

            string destRoot;
            try
            {
                destRoot = Path.GetFullPath(destinationFolder)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                Directory.CreateDirectory(destRoot);
            }
            catch (Exception ex)
            {
                copyErrors.Add("无法创建打包目标文件夹：" + ex.Message);
                PluginRuntimeLog.WriteLine("[pack_model] 复制失败：无法创建目标文件夹 " + ex.Message);
                return false;
            }

            PluginRuntimeLog.WriteLine("[pack_model] 装配体目录=" + asmDir + "；复制目标=" + destRoot);
            foreach (string folderName in SiblingOutputFolderNames)
            {
                string sourceDir = Path.Combine(asmDir, folderName);
                if (!Directory.Exists(sourceDir))
                {
                    missing.Add(folderName);
                    PluginRuntimeLog.WriteLine("[pack_model] 未找到文件夹「" + folderName + "」：" + sourceDir);
                    continue;
                }

                try
                {
                    string sourceFull = Path.GetFullPath(sourceDir)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.Equals(sourceFull, destRoot, StringComparison.OrdinalIgnoreCase)
                        || destRoot.StartsWith(sourceFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        copyErrors.Add(folderName + "：目标在源目录内，已跳过");
                        PluginRuntimeLog.WriteLine("[pack_model] 跳过「" + folderName + "」（目标在源目录内）");
                        continue;
                    }

                    CopyDirectoryRecursive(sourceFull, Path.Combine(destRoot, folderName));
                    copied.Add(folderName);
                    PluginRuntimeLog.WriteLine("[pack_model] 已复制「" + folderName + "」");
                }
                catch (Exception ex)
                {
                    copyErrors.Add(folderName + "：" + ex.Message);
                    PluginRuntimeLog.WriteLine("[pack_model] 复制「" + folderName + "」失败：" + ex.Message);
                }
            }

            return true;
        }

        private static string BuildCopySummary(
            List<string> copied,
            List<string> missing,
            List<string> copyErrors)
        {
            var parts = new List<string>();
            if (copied.Count > 0)
            {
                parts.Add("已复制 " + string.Join("、", copied));
            }

            if (missing.Count > 0)
            {
                parts.Add("未找到 " + string.Join("、", missing));
            }

            if (copyErrors.Count > 0)
            {
                parts.Add("复制出错 " + string.Join("；", copyErrors));
            }

            return parts.Count == 0 ? "钣金、方管目录均不存在" : string.Join("；", parts);
        }

        /// <summary>
        /// 把打包目录压成同名 zip，放在装配体目录下（与打包子文件夹并列）。
        /// </summary>
        public static bool TryZipPackedFolder(
            string destinationFolder,
            out string zipPath,
            out string errorMessage)
        {
            zipPath = string.Empty;
            errorMessage = string.Empty;
            string destRoot = (destinationFolder ?? string.Empty).Trim()
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (destRoot.Length == 0 || !Directory.Exists(destRoot))
            {
                errorMessage = "打包目录不存在，无法压缩";
                return false;
            }

            string? parent = Path.GetDirectoryName(destRoot);
            string name = Path.GetFileName(destRoot);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
            {
                errorMessage = "无法确定 zip 保存路径";
                return false;
            }

            zipPath = Path.Combine(parent, name + ".zip");
            try
            {
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }

                ZipFile.CreateFromDirectory(
                    destRoot,
                    zipPath,
                    CompressionLevel.Optimal,
                    includeBaseDirectory: true);
                if (!File.Exists(zipPath))
                {
                    errorMessage = "zip 未生成";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, overwrite: true);
            }

            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
            }
        }

        private static void PackLog(string message)
        {
            PluginRuntimeLog.WriteLine("[pack] " + message);
        }

        private static string[]? CoerceStringArray(object? value)
        {
            switch (value)
            {
                case string[] names:
                    return names;
                case object[] objs:
                    {
                        var names = new string[objs.Length];
                        for (int i = 0; i < objs.Length; i++)
                        {
                            names[i] = objs[i]?.ToString() ?? string.Empty;
                        }

                        return names;
                    }
                case string one:
                    return new[] { one };
                default:
                    return null;
            }
        }

        private static int[] CoerceIntArray(object? value)
        {
            switch (value)
            {
                case int[] ints:
                    return ints;
                case short[] shorts:
                    {
                        var ints = new int[shorts.Length];
                        for (int i = 0; i < shorts.Length; i++)
                        {
                            ints[i] = shorts[i];
                        }

                        return ints;
                    }
                case object[] objs:
                    {
                        var ints = new int[objs.Length];
                        for (int i = 0; i < objs.Length; i++)
                        {
                            try
                            {
                                ints[i] = Convert.ToInt32(objs[i]);
                            }
                            catch
                            {
                                ints[i] = (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_SaveError;
                            }
                        }

                        return ints;
                    }
                case int one:
                    return new[] { one };
                default:
                    return Array.Empty<int>();
            }
        }

        private static string FormatPackAndGoStatus(int status)
        {
            return status switch
            {
                (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_Succeed => "成功",
                (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_UserInputNotCorrect => "参数不正确(1)",
                (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_FileAlreadyExist => "目标文件已存在(2)",
                (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_SaveToEmpty => "待保存文件为空(3)",
                (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_SaveError => "保存错误(4)",
                _ => "未知状态(" + status + ")"
            };
        }

        private static bool IsPathInsideDirectory(string path, string directory)
        {
            string fullPath = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullDir = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(fullPath, fullDir, StringComparison.OrdinalIgnoreCase)
                || fullPath.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyDirectoryContents(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
            }

            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (Exception ex)
            {
                PackLog("清理临时目录失败：" + ex.Message);
            }
        }

        public static bool TryPack(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string destinationFolder,
            out int fileCount,
            out string resolvedDestination,
            out string errorMessage,
            bool flattenToSingleFolder = false)
        {
            fileCount = 0;
            resolvedDestination = string.Empty;
            errorMessage = string.Empty;

            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "目标文档不是装配体";
                return false;
            }

            string asmPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (asmPath.Length == 0 || !File.Exists(asmPath))
            {
                errorMessage = "请先保存装配体文件";
                return false;
            }

            string dest = (destinationFolder ?? string.Empty).Trim();
            if (dest.Length == 0)
            {
                errorMessage = "destinationPath 不能为空";
                return false;
            }

            string? stagingFolder = null;
            try
            {
                resolvedDestination = Path.GetFullPath(dest);
                Directory.CreateDirectory(resolvedDestination);
                string destRoot = resolvedDestination.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                if (!resolvedDestination.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                {
                    resolvedDestination += Path.DirectorySeparatorChar;
                }

                string activePath = ((ModelDoc2)swApp.ActiveDoc)?.GetPathName()?.Trim() ?? string.Empty;
                if (!string.Equals(activePath, asmPath, StringComparison.OrdinalIgnoreCase))
                {
                    int err = 0;
                    string title = assemblyModel.GetTitle() ?? string.Empty;
                    if (title.Length > 0)
                    {
                        swApp.ActivateDoc3(
                            title,
                            true,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref err);
                    }

                    assemblyModel = (ModelDoc2)swApp.ActiveDoc;
                    if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        errorMessage = "重新激活目标装配体失败";
                        return false;
                    }
                }

                try
                {
                    int saveErr = 0;
                    int saveWarn = 0;
                    assemblyModel.Save3(
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                        ref saveErr,
                        ref saveWarn);
                    PackLog("Save3 silent errors=" + saveErr + " warnings=" + saveWarn);
                }
                catch (Exception ex)
                {
                    PackLog("Save3 跳过：" + ex.Message);
                }

                try
                {
                    if (assemblyModel is AssemblyDoc assemblyDoc)
                    {
                        assemblyDoc.ResolveAllLightWeightComponents(true);
                    }
                }
                catch (Exception ex)
                {
                    PackLog("ResolveAllLightWeightComponents 跳过：" + ex.Message);
                }

                string asmDir = Path.GetFullPath(Path.GetDirectoryName(asmPath) ?? string.Empty)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string packDest = resolvedDestination;
                if (IsPathInsideDirectory(destRoot, asmDir))
                {
                    stagingFolder = Path.Combine(
                        Path.GetTempPath(),
                        "sw_pack_model_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stagingFolder);
                    packDest = stagingFolder;
                    if (!packDest.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    {
                        packDest += Path.DirectorySeparatorChar;
                    }

                    PackLog("目标在装配体目录内，先打包到临时目录：" + stagingFolder);
                }

                var ext = (ModelDocExtension)assemblyModel.Extension;
                var packAndGo = (PackAndGo)ext.GetPackAndGo();
                if (packAndGo == null)
                {
                    errorMessage = "无法获取 PackAndGo 对象";
                    return false;
                }

                packAndGo.IncludeDrawings = true;
                packAndGo.IncludeToolboxComponents = false;
                packAndGo.IncludeSuppressed = true;
                packAndGo.IncludeSimulationResults = false;

                fileCount = packAndGo.GetDocumentNamesCount();
                PackLog("GetDocumentNamesCount=" + fileCount);
                if (packAndGo.GetDocumentNames(out object sourceNamesObj) && sourceNamesObj != null)
                {
                    string[]? listed = CoerceStringArray(sourceNamesObj);
                    PackLog("GetDocumentNames 类型=" + sourceNamesObj.GetType().FullName
                        + " 条数=" + (listed?.Length.ToString() ?? "null"));
                    if (listed != null)
                    {
                        int show = listed.Length < 30 ? listed.Length : 30;
                        for (int i = 0; i < show; i++)
                        {
                            PackLog("  源[" + i + "] " + listed[i]);
                        }

                        if (listed.Length > show)
                        {
                            PackLog("  …共 " + listed.Length + " 个文件");
                        }

                        if (fileCount <= 0)
                        {
                            fileCount = listed.Length;
                        }
                    }
                }

                if (fileCount <= 0)
                {
                    errorMessage = "Pack and Go 没有可打包的文件";
                    return false;
                }

                packAndGo.FlattenToSingleFolder = flattenToSingleFolder;
                bool setSaveOk = packAndGo.SetSaveToName(true, packDest);
                if (!setSaveOk)
                {
                    try
                    {
                        setSaveOk = packAndGo.SetSaveToName2(true, packDest);
                    }
                    catch (Exception ex)
                    {
                        PackLog("SetSaveToName2 异常：" + ex.Message);
                    }
                }

                if (!setSaveOk)
                {
                    errorMessage = "SetSaveToName 失败：" + packDest;
                    PackLog(errorMessage);
                    return false;
                }

                PackLog("SetSaveToName 成功：" + packDest + " flatten=" + flattenToSingleFolder);

                // 单一文件夹模式交给 SW FlattenToSingleFolder + SetSaveToName，
                // 再改 SetDocumentSaveToNames 容易把列表截成装配体自身（1/1 失败）。
                if (!flattenToSingleFolder)
                {
                    if (!TryApplyMinimalFolderSavePaths(packAndGo, asmPath, packDest, out errorMessage))
                    {
                        PackLog(errorMessage);
                        return false;
                    }
                }

                packAndGo.FlattenToSingleFolder = flattenToSingleFolder;

                object statusObj = ext.SavePackAndGo(packAndGo);
                int[] statuses = CoerceIntArray(statusObj);
                PackLog("SavePackAndGo 返回类型=" + (statusObj?.GetType().FullName ?? "null")
                    + " 状态数=" + statuses.Length);

                int failed = 0;
                int alreadyExist = 0;
                for (int i = 0; i < statuses.Length; i++)
                {
                    int s = statuses[i];
                    string text = FormatPackAndGoStatus(s);
                    PackLog("  状态[" + i + "] " + text);
                    if (s == (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_FileAlreadyExist)
                    {
                        alreadyExist++;
                    }
                    else if (s != (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_Succeed)
                    {
                        failed++;
                    }
                }

                string packedRoot = (stagingFolder ?? destRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                int packedFiles = 0;
                try
                {
                    if (Directory.Exists(packedRoot))
                    {
                        packedFiles = Directory.GetFiles(packedRoot, "*", SearchOption.AllDirectories).Length;
                    }
                }
                catch
                {
                    packedFiles = 0;
                }

                PackLog("打包目录实际文件数=" + packedFiles + " 失败状态=" + failed
                    + " 已存在=" + alreadyExist);

                bool packOk = failed == 0;
                if (!packOk && packedFiles > 0 && failed == statuses.Length && alreadyExist == 0)
                {
                    // 状态数组经常短于文件数；只要磁盘上已写出文件就视为成功。
                    packOk = true;
                    PackLog("状态码失败但临时/目标目录已有文件，按成功继续");
                }

                if (!packOk && packedFiles == 0)
                {
                    string firstFail = statuses.Length > 0
                        ? FormatPackAndGoStatus(statuses[0])
                        : "无状态返回";
                    errorMessage = "Pack and Go 失败：" + firstFail
                        + "（" + failed + "/" + Math.Max(statuses.Length, 1) + "）";
                    PackLog(errorMessage);
                    return false;
                }

                if (stagingFolder != null)
                {
                    PackLog("从临时目录复制到：" + destRoot);
                    CopyDirectoryContents(stagingFolder, destRoot);
                }

                fileCount = packedFiles > 0 ? packedFiles : fileCount;
                return true;
            }
            catch (Exception ex)
            {
                PackLog("TryPack 异常：" + ex);
                errorMessage = ex.Message;
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(stagingFolder))
                {
                    TryDeleteDirectory(stagingFolder);
                }
            }
        }
    }
}
