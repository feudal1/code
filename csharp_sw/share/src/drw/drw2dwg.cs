using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public class drw2dwg
    {
        /// <summary>最近一次 <see cref="run"/> 成功导出的全部 DWG 路径（多图纸时有多条，含焊接副本）。</summary>
        public static IReadOnlyList<string> LastExportedPaths { get; private set; } = Array.Empty<string>();

        /// <summary>最近一次 <see cref="run"/> 成功导出的主工程图 DWG 路径（不含焊接副本，用于剪贴板）。</summary>
        public static IReadOnlyList<string> LastExportedPrimaryPaths { get; private set; } = Array.Empty<string>();

        /// <param name="dwgOutputRootModelDirectoryOverride">非空时 DWG 写到该目录下的「钣金\工程图」等（与主装配体 .sldasm 同文件夹）；空则按工程图 .slddrw 所在目录解析。</param>
        /// <param name="selectedSheetNames">非空时只导出这些 sheet；空则导出全部。</param>
        static public string run(ModelDoc2 swModel, SldWorks swApp, string? dwgOutputRootModelDirectoryOverride = null, IReadOnlyList<string>? selectedSheetNames = null)
        {
            LastExportedPaths = Array.Empty<string>();
            LastExportedPrimaryPaths = Array.Empty<string>();
            if (swApp == null)
            {
                Console.WriteLine("错误：SolidWorks 应用对象为空。");
                return string.Empty;
            }

            string fullpath = swModel.GetPathName();

            string? directory = Path.GetDirectoryName(fullpath);
            if (string.IsNullOrEmpty(directory))
            {
                Console.WriteLine("错误：无法获取文件所在目录。");
                return string.Empty;
            }
            Debug.WriteLine($"正在转换Drw为DWG。{fullpath}");
            // 设置自定义映射文件（须从 core slot 解析，热重载后 Assembly.Location 为空）
            string? mapFilePath = asm2bom.ResolveDxfMappingFilePath();
            if (!string.IsNullOrWhiteSpace(mapFilePath) && File.Exists(mapFilePath))
            {
                Debug.WriteLine($"已设置自定义映射文件。{mapFilePath}");
                swApp.SetUserPreferenceStringListValue(
                    (int)swUserPreferenceStringListValue_e.swDxfMappingFiles,
                    mapFilePath);
            }
            else
            {
                Debug.WriteLine($"错误：无法找到自定义映射文件。{mapFilePath ?? "(插件 core slot 未解析)"}");
            }

            var drawingDoc = (DrawingDoc)swModel;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            if (sheetNames == null || sheetNames.Length == 0)
            {
                Console.WriteLine("错误：工程图没有图纸页。");
                return string.Empty;
            }

            string originalSheetName = drawingDoc.IGetCurrentSheet()?.GetName()?.Trim() ?? string.Empty;
            bool exportEachSheetSeparately = sheetNames.Length > 1;

            if (panel_bend_dim_check.TryGetPanelBendDimShangError(swModel, out string panelBendDimError))
            {
                panel_bend_dim_check.ReportError(swApp, panelBendDimError);
                return string.Empty;
            }

            if (panel_bend_dim_check.TryGetSheetMetalViewCountMismatchError(swModel, out string viewCountError))
            {
                panel_bend_dim_check.ReportError(swApp, viewCountError);
            }

            swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swDxfOutputNoScale, 1);
            // 合并钣金工程图导出的 DWG 必须使用 R2000，避免旧版 CAD/其他软件无法打开。
            swApp.SetUserPreferenceIntegerValue(
                (int)swUserPreferenceIntegerValue_e.swDxfVersion,
                (int)swDxfFormat_e.swDxfFormat_R2000);
            if (exportEachSheetSeparately)
            {
                swApp.SetUserPreferenceIntegerValue(
                    (int)swUserPreferenceIntegerValue_e.swDxfMultiSheetOption,
                    (int)swDxfMultisheet_e.swDxfActiveSheetOnly);
            }

            var exportedPaths = new List<string>(sheetNames.Length);
            var exportedPrimaryPaths = new List<string>(sheetNames.Length);
            string? preferredReturnPath = null;

            foreach (object sheetObj in sheetNames)
            {
                string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(sheetName))
                {
                    continue;
                }

                if (selectedSheetNames != null && selectedSheetNames.Count > 0
                    && !selectedSheetNames.Contains(sheetName, StringComparer.Ordinal))
                {
                    continue;
                }

                drawingDoc.ActivateSheet(sheetName);
                if (!TryGetReferencedDocumentFromCurrentSheet(drawingDoc, out ModelDoc2 partDoc))
                {
                    Console.WriteLine($"错误：图纸「{sheetName}」视图不足或未找到引用模型，跳过。");
                    if (exportEachSheetSeparately)
                    {
                        RestoreActiveSheet(drawingDoc, originalSheetName);
                        return string.Empty;
                    }

                    continue;
                }

                string? sheetSuffix = exportEachSheetSeparately ? sheetName : null;
                Debug.WriteLine($"{partDoc.GetPathName()}, ref type:{partDoc.GetType()}, sheet:{sheetName}");
                string dwgFileName = DwgOutputPaths.GetDrawingDwgFilePath(
                    fullpath,
                    partDoc,
                    dwgOutputRootModelDirectoryOverride,
                    sheetSuffix);
                if (!TrySaveActiveSheetAsDwg(swModel, dwgFileName, out string saveError))
                {
                    Console.WriteLine(saveError);
                    RestoreActiveSheet(drawingDoc, originalSheetName);
                    return string.Empty;
                }

                exportedPaths.Add(dwgFileName);
                exportedPrimaryPaths.Add(dwgFileName);
                if (partDoc.GetType() == (int)swDocumentTypes_e.swDocPART
                    && drawing_process_flow.HasWeldingProcessStep(swApp, partDoc, swModel)
                    && TryCopyToWeldingProcessFolder(
                        dwgFileName,
                        fullpath,
                        dwgOutputRootModelDirectoryOverride,
                        sheetSuffix,
                        out string weldingCopyPath))
                {
                    exportedPaths.Add(weldingCopyPath);
                }

                if (sheetName.Equals(originalSheetName, StringComparison.Ordinal))
                {
                    preferredReturnPath = dwgFileName;
                }
            }

            RestoreActiveSheet(drawingDoc, originalSheetName);

            if (exportedPaths.Count == 0)
            {
                Console.WriteLine("错误：未导出任何 DWG。");
                return string.Empty;
            }

            LastExportedPaths = exportedPaths;
            LastExportedPrimaryPaths = exportedPrimaryPaths;
            string returnPath = preferredReturnPath ?? exportedPaths[exportedPaths.Count - 1];
            if (exportEachSheetSeparately)
            {
                Console.WriteLine($"已导出 {exportedPaths.Count} 个工程图 DWG（多图纸分别导出）。");
            }

            return returnPath;
        }

        static bool TryGetReferencedDocumentFromCurrentSheet(DrawingDoc drawingDoc, out ModelDoc2 referencedDocument)
        {
            referencedDocument = null;
            if (drawingDoc.IGetCurrentSheet() is not Sheet swSheet)
            {
                return false;
            }

            object[]? swViews = swSheet.GetViews() as object[];
            if (swViews == null || swViews.Length < 2)
            {
                return false;
            }

            for (int viewIndex = 1; viewIndex < swViews.Length; viewIndex++)
            {
                if (swViews[viewIndex] is SolidWorks.Interop.sldworks.View view
                    && view.ReferencedDocument is ModelDoc2 refDoc)
                {
                    referencedDocument = refDoc;
                    return true;
                }
            }

            return false;
        }

        static void RestoreActiveSheet(DrawingDoc drawingDoc, string originalSheetName)
        {
            if (string.IsNullOrWhiteSpace(originalSheetName))
            {
                return;
            }

            try
            {
                drawingDoc.ActivateSheet(originalSheetName);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"drw2dwg: 恢复活动图纸失败: {ex.Message}");
            }
        }

        static bool TrySaveActiveSheetAsDwg(ModelDoc2 swModel, string dwgFileName, out string errorMessage)
        {
            errorMessage = string.Empty;
            string? outputfile = Path.GetDirectoryName(dwgFileName);
            if (!string.IsNullOrEmpty(outputfile) && !Directory.Exists(outputfile))
            {
                Directory.CreateDirectory(outputfile);
            }

            DateTime? previousWriteUtc = null;
            if (File.Exists(dwgFileName))
            {
                try
                {
                    previousWriteUtc = File.GetLastWriteTimeUtc(dwgFileName);
                    File.Delete(dwgFileName);
                }
                catch (IOException ex)
                {
                    Debug.WriteLine(
                        $"drw2dwg: 无法删除已有 DWG（可能被 CAD 占用），将尝试覆盖: {dwgFileName} — {ex.Message}");
                }
            }

            int errors = 0;
            int warnings = 0;
            bool result = swModel.SaveAs4(
                dwgFileName,
                (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                ref errors,
                ref warnings);

            if (!result)
            {
                errorMessage =
                    $"错误：工程图导出 DWG 失败（SaveAs4=false，errors={errors}，warnings={warnings}）: {dwgFileName}";
                return false;
            }

            if (!File.Exists(dwgFileName))
            {
                errorMessage = $"错误：导出后未找到 DWG 文件: {dwgFileName}";
                return false;
            }

            if (previousWriteUtc.HasValue)
            {
                DateTime afterWriteUtc = File.GetLastWriteTimeUtc(dwgFileName);
                if (afterWriteUtc <= previousWriteUtc.Value.AddSeconds(1))
                {
                    errorMessage =
                        $"错误：DWG 未更新（文件可能被占用）。请关闭已打开该 DWG 的程序后重试: {dwgFileName}";
                    return false;
                }
            }

            Console.WriteLine($"已导出工程图 DWG: {dwgFileName}");
            return true;
        }

        static bool TryCopyToWeldingProcessFolder(
            string sourceDwgPath,
            string drawingFullPath,
            string? outputRootModelDirectoryOverride,
            string? sheetNameSuffix,
            out string weldingDwgPath)
        {
            weldingDwgPath = DwgOutputPaths.GetWeldingProcessDrawingDwgFilePath(
                drawingFullPath,
                outputRootModelDirectoryOverride,
                sheetNameSuffix);
            if (string.IsNullOrWhiteSpace(weldingDwgPath))
            {
                return false;
            }

            if (string.Equals(
                    Path.GetFullPath(sourceDwgPath),
                    Path.GetFullPath(weldingDwgPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                string? outputDir = Path.GetDirectoryName(weldingDwgPath);
                if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
                {
                    Directory.CreateDirectory(outputDir);
                }

                File.Copy(sourceDwgPath, weldingDwgPath, overwrite: true);
                Console.WriteLine($"已额外复制到焊接目录: {weldingDwgPath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：复制到焊接目录失败: {weldingDwgPath} — {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 从当前图纸活动页、与 <see cref="run"/> 相同的第二个视图读取引用模型的路径，返回其主文件名（无扩展名）。
        /// BOM「零件名称」通常与该名一致；工程图 .slddrw 文件名可能与之不同。
        /// </summary>
        public static bool TryGetReferencedModelBaseName(ModelDoc2 swModel, out string baseName)
        {
            baseName = string.Empty;
            try
            {
                var drawingDoc = (DrawingDoc)swModel;
                var swSheet = drawingDoc.IGetCurrentSheet() as Sheet;
                if (swSheet == null)
                {
                    return false;
                }

                var swViews = swSheet.GetViews() as object[];
                if (swViews == null || swViews.Length < 2)
                {
                    return false;
                }

                var baseView = swViews[1] as View;
                var refDoc = baseView?.ReferencedDocument;
                if (refDoc == null)
                {
                    return false;
                }

                string path = refDoc.GetPathName();
                if (string.IsNullOrWhiteSpace(path))
                {
                    return false;
                }

                baseName = Path.GetFileNameWithoutExtension(path.Trim());
                return baseName.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>按当前规则及旧版「工程图\板厚」目录查找已存在的 DWG（不导出）。</summary>
        public static bool TryFindExistingDwgFile(ModelDoc2 swModel, out string dwgPath, string? dwgOutputRootModelDirectoryOverride = null)
        {
            dwgPath = string.Empty;
            string fullpath = swModel.GetPathName();
            string? directory = Path.GetDirectoryName(fullpath);
            if (string.IsNullOrEmpty(directory))
            {
                return false;
            }

            var drawingDoc = (DrawingDoc)swModel;
            var swSheet = drawingDoc.IGetCurrentSheet() as Sheet;
            if (swSheet == null)
            {
                return false;
            }

            var swViews = swSheet.GetViews() as object[];
            if (swViews == null || swViews.Length < 2)
            {
                return false;
            }

            var baseView = swViews[1] as SolidWorks.Interop.sldworks.View;
            var refDoc = baseView?.ReferencedDocument;
            if (refDoc == null)
            {
                return false;
            }

            string? sheetSuffix = null;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            if (sheetNames != null && sheetNames.Length > 1)
            {
                sheetSuffix = swSheet.GetName()?.Trim();
            }

            return DwgOutputPaths.TryResolveExistingDrawingDwgPath(
                fullpath,
                refDoc,
                out dwgPath,
                dwgOutputRootModelDirectoryOverride,
                sheetSuffix);
        }

        /// <summary>查找工程图对应的全部已存在 DWG（多图纸时返回各 sheet 后缀文件）。</summary>
        public static bool TryFindAllExistingDwgFiles(
            ModelDoc2 swModel,
            out IReadOnlyList<string> dwgPaths,
            string? dwgOutputRootModelDirectoryOverride = null)
        {
            dwgPaths = Array.Empty<string>();
            string fullpath = swModel?.GetPathName() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(fullpath))
            {
                return false;
            }

            var drawingDoc = (DrawingDoc)swModel;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            if (sheetNames == null || sheetNames.Length <= 1)
            {
                if (!TryFindExistingDwgFile(swModel, out string singlePath, dwgOutputRootModelDirectoryOverride)
                    || string.IsNullOrWhiteSpace(singlePath))
                {
                    return false;
                }

                dwgPaths = new[] { singlePath };
                return true;
            }

            string originalSheetName = drawingDoc.IGetCurrentSheet()?.GetName()?.Trim() ?? string.Empty;
            var found = new List<string>(sheetNames.Length);
            foreach (object sheetObj in sheetNames)
            {
                string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(sheetName))
                {
                    continue;
                }

                drawingDoc.ActivateSheet(sheetName);
                if (!TryGetReferencedDocumentFromCurrentSheet(drawingDoc, out ModelDoc2 refDoc))
                {
                    continue;
                }

                if (DwgOutputPaths.TryResolveExistingDrawingDwgPath(
                        fullpath,
                        refDoc,
                        out string sheetPath,
                        dwgOutputRootModelDirectoryOverride,
                        sheetName)
                    && !string.IsNullOrWhiteSpace(sheetPath))
                {
                    found.Add(sheetPath);
                }
            }

            RestoreActiveSheet(drawingDoc, originalSheetName);
            if (found.Count == 0)
            {
                return false;
            }

            dwgPaths = found;
            return true;
        }

        /// <summary>
        /// 与 <see cref="run"/> 相同的视图链读取当前工程图主视图所引用的模型文档（零件或装配体）。
        /// </summary>
        public static bool TryGetReferencedDocument(ModelDoc2 drawingModel, out ModelDoc2 referencedDocument)
        {
            referencedDocument = null;
            try
            {
                if (drawingModel == null
                    || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    return false;
                }

                var drawingDoc = (DrawingDoc)drawingModel;
                object[]? sheets = drawingDoc.GetSheetNames() as object[];
                if (sheets == null)
                {
                    return false;
                }

                foreach (object sheetObj in sheets)
                {
                    string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(sheetName))
                    {
                        continue;
                    }

                    drawingDoc.ActivateSheet(sheetName);
                    if (drawingDoc.IGetCurrentSheet() is not Sheet sheet)
                    {
                        continue;
                    }

                    object[]? views = sheet.GetViews() as object[];
                    if (views == null || views.Length < 2)
                    {
                        continue;
                    }

                    for (int viewIndex = 1; viewIndex < views.Length; viewIndex++)
                    {
                        if (views[viewIndex] is not SolidWorks.Interop.sldworks.View view)
                        {
                            continue;
                        }

                        if (view.ReferencedDocument is ModelDoc2 refDoc)
                        {
                            referencedDocument = refDoc;
                            return true;
                        }
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetReferencedDocument: {ex.Message}");
                return false;
            }
        }
    }
}