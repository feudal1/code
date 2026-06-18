using System;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 装配体 Pack and Go（打包）到指定文件夹（供 HTTP / Cursor 桥接与工具栏命令）。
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

            if (sourceNamesObj is not string[] sourceNames || sourceNames.Length == 0)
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

        public static bool TryPack(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string destinationFolder,
            out int fileCount,
            out string resolvedDestination,
            out string errorMessage)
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

            try
            {
                resolvedDestination = Path.GetFullPath(dest);
                Directory.CreateDirectory(resolvedDestination);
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

                bool prevCommandInProgress = swApp.CommandInProgress;
                swApp.CommandInProgress = true;
                try
                {
                    var ext = (ModelDocExtension)assemblyModel.Extension;
                    var packAndGo = (PackAndGo)ext.GetPackAndGo();
                    if (packAndGo == null)
                    {
                        errorMessage = "无法获取 PackAndGo 对象";
                        return false;
                    }

                    packAndGo.IncludeDrawings = true;
                    packAndGo.FlattenToSingleFolder = false;
                    packAndGo.IncludeToolboxComponents = false;
                    packAndGo.IncludeSuppressed = false;
                    packAndGo.IncludeSimulationResults = false;

                    fileCount = packAndGo.GetDocumentNamesCount();
                    if (fileCount <= 0)
                    {
                        errorMessage = "Pack and Go 没有可打包的文件";
                        return false;
                    }

                    if (!packAndGo.SetSaveToName(true, resolvedDestination))
                    {
                        errorMessage = "SetSaveToName 失败";
                        return false;
                    }

                    if (!TryApplyMinimalFolderSavePaths(packAndGo, asmPath, resolvedDestination, out errorMessage))
                    {
                        return false;
                    }

                    object statusObj = ext.SavePackAndGo(packAndGo);
                    if (statusObj is int[] statuses && statuses.Length > 0)
                    {
                        int failed = 0;
                        foreach (int s in statuses)
                        {
                            if (s != (int)swPackAndGoSaveStatus_e.swPackAndGoSaveStatus_Succeed)
                            {
                                failed++;
                            }
                        }

                        if (failed > 0)
                        {
                            errorMessage = $"Pack and Go 完成但有 {failed}/{statuses.Length} 个文件失败";
                            return false;
                        }
                    }

                    return true;
                }
                finally
                {
                    swApp.CommandInProgress = prevCommandInProgress;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyPackAndGoService.TryPack: {ex}");
                errorMessage = ex.Message;
                return false;
            }
        }
    }
}
