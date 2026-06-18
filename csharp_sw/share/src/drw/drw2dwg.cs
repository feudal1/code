using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public class drw2dwg
    {
        /// <param name="dwgOutputRootModelDirectoryOverride">非空时 DWG 写到该目录下的「钣金\工程图」等（与主装配体 .sldasm 同文件夹）；空则按工程图 .slddrw 所在目录解析。</param>
        static public string run(ModelDoc2 swModel, SldWorks swApp, string? dwgOutputRootModelDirectoryOverride = null)
        {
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
            // 设置自定义映射文件
            if (swApp != null)
            {
                string pluginDir = Path.GetDirectoryName(typeof(drw2dwg).Assembly.Location);
              
                string mapFilePath = Path.Combine(@"C:\Users\Administrator\", "dwgmaping");
              
                if (File.Exists(mapFilePath))
                {
                    Debug.WriteLine($"已设置自定义映射文件。{mapFilePath}");
                    swApp.SetUserPreferenceStringListValue(
                        (int)swUserPreferenceStringListValue_e.swDxfMappingFiles, 
                        mapFilePath);
                    
                  
                }
                else
                {
                    Debug.WriteLine($"错误：无法找到自定义映射文件。{mapFilePath}");

                }
            }

    

          
           var drawingDoc = (DrawingDoc)swModel;
        // if(File.Exists(slddrt))
        // {
        //     bool status = drawingDoc.SetupSheet5("图纸1", 12, 12, 1, 2, true, slddrt, 0.297, 0.21, "默认", true);
        //    Console.WriteLine($"SetupSheet5 status: {status}");
        // }
        
            var swSheet = drawingDoc.IGetCurrentSheet() as Sheet;
            if (swSheet == null)
            {
                Console.WriteLine("错误：当前工程图没有活动图纸。");
                return string.Empty;
            }

            var swViews = swSheet.GetViews() as object[];
            if (swViews == null || swViews.Length < 2)
            {
                Console.WriteLine("错误：当前图纸视图不足，无法识别引用模型。");
                return string.Empty;
            }

            var baseView = swViews[1] as SolidWorks.Interop.sldworks.View;
            var partDoc = baseView?.ReferencedDocument;
            if (partDoc == null)
            {
                Console.WriteLine("错误：当前工程图未找到引用模型。");
                return string.Empty;
            }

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
            
            Debug.WriteLine($"{partDoc.GetPathName()}, ref type:{partDoc.GetType()}");
            string dwgFileName = DwgOutputPaths.GetDrawingDwgFilePath(fullpath, partDoc, dwgOutputRootModelDirectoryOverride);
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

            int errors = 0, warnings = 0;
            bool result = swModel.SaveAs4(
                dwgFileName,
                (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                ref errors,
                ref warnings);

            if (!result)
            {
                Console.WriteLine(
                    $"错误：工程图导出 DWG 失败（SaveAs4=false，errors={errors}，warnings={warnings}）: {dwgFileName}");
                return string.Empty;
            }

            if (!File.Exists(dwgFileName))
            {
                Console.WriteLine($"错误：导出后未找到 DWG 文件: {dwgFileName}");
                return string.Empty;
            }

            if (previousWriteUtc.HasValue)
            {
                DateTime afterWriteUtc = File.GetLastWriteTimeUtc(dwgFileName);
                if (afterWriteUtc <= previousWriteUtc.Value.AddSeconds(1))
                {
                    Console.WriteLine(
                        $"错误：DWG 未更新（文件可能被占用）。请关闭已打开该 DWG 的程序后重试: {dwgFileName}");
                    return string.Empty;
                }
            }

            Console.WriteLine($"已导出工程图 DWG: {dwgFileName}");
            return dwgFileName;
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

            return DwgOutputPaths.TryResolveExistingDrawingDwgPath(fullpath, refDoc, out dwgPath, dwgOutputRootModelDirectoryOverride);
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