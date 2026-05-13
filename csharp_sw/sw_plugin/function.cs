using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using System;
using System.IO;
using System.Runtime.InteropServices;
using tools;
using cad_tools;
using System.Diagnostics;
using SolidWorks.Interop.swconst;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.Threading.Tasks;
using System.Text;

using System.Linq;
using SolidWorksAddinStudy.Services;

   namespace SolidWorksAddinStudy
{
   
    public partial class AddinStudy 
{

    [SolidWorksAddinStudy.Command(1001, "导出展开", "装配体每个零件批量展开", "asm2export", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void Asm2export()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }
           
            string assemblyPath = swModel.GetPathName();
            if (string.IsNullOrWhiteSpace(assemblyPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存，请先保存装配体");
                return;
            }
            string assemblyDirectory = Path.GetDirectoryName(assemblyPath) ?? string.Empty;
            string folderName = Path.GetFileName(assemblyDirectory);
            string outputRootName = string.IsNullOrWhiteSpace(folderName) ? "钣金" : $"{folderName}钣金";

            asm2do.run(swApp, swModel, (model, app) => {
                checkk_factor.run(app,model);
                return exportdwg2_body.run(model, outputRootName);
            });


           
         
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图转换失败：{ex.Message}");
            swApp?.SendMsgToUser($"工程图转换失败：{ex.Message}");
        }
    }
    [SolidWorksAddinStudy.Command(1002, "导出展开", "导出展开", "exportdwg", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void exportdwg()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }
            string modelPath = swModel.GetPathName();
            string modelDirectory = Path.GetDirectoryName(modelPath) ?? string.Empty;
            string folderName = Path.GetFileName(modelDirectory);
            string outputRootName = string.IsNullOrWhiteSpace(folderName) ? "钣金" : $"{folderName}钣金";

            checkk_factor.run(swApp,swModel);
            exportdwg2_body.run(swModel, outputRootName);






        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图转换失败：{ex.Message}");
            swApp?.SendMsgToUser($"工程图转换失败：{ex.Message}");
        }
    }

    /// <summary>已绑定工作项目主装配体时返回其所在文件夹，供工程图 DWG 与 BOM 校验统一落在装配体侧「钣金\工程图」；未绑定时返回 null。</summary>
    private static string? GetDrawingDwgOutputRootDirectoryOverrideFromWorkContext()
    {
        string bound = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(bound))
        {
            return null;
        }

        string? dir = Path.GetDirectoryName(bound);
        return string.IsNullOrEmpty(dir) ? null : dir;
    }

    /// <summary>母装配体所在目录：优先「会话内最近一次加载的装配体」（<see cref="MotherAssemblyContext"/>）；其次工作项目绑定；最后当前活动文档为已保存装配体。</summary>
    private static string? TryGetMotherAssemblyFolderPath(ModelDoc2? activeDoc)
    {
        string? fromSession = MotherAssemblyContext.TryGetLastLoadedAssemblyDirectory();
        if (!string.IsNullOrEmpty(fromSession) && Directory.Exists(fromSession))
        {
            return fromSession;
        }

        string bound = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(bound)
            && File.Exists(bound)
            && bound.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
        {
            string? d = Path.GetDirectoryName(bound);
            return string.IsNullOrEmpty(d) ? null : d;
        }

        if (activeDoc != null && activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            string p = activeDoc.GetPathName()?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(p) && File.Exists(p))
            {
                string? d = Path.GetDirectoryName(p);
                return string.IsNullOrEmpty(d) ? null : d;
            }
        }

        return null;
    }

    [SolidWorksAddinStudy.Command(1003, "工程图转DWG", "将当前工程图导出为 DWG（仅导出，不打开 CAD）", "drw2dwg", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void Drw2Dwg()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }

            string filePath = swModel.GetPathName();
            if (string.IsNullOrEmpty(filePath))
            {
                swApp.SendMsgToUser("当前文档尚未保存，请先保存文档");
                return;
            }

            if (!filePath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase))
            {
                swApp.SendMsgToUser("当前文档不是工程图（SLDDRW）");
                return;
            }
        
            string? dwgRootOverride = GetDrawingDwgOutputRootDirectoryOverrideFromWorkContext();
            string exportedDwgPath = drw2dwg.run(swModel, swApp, dwgRootOverride);
            if (!string.IsNullOrEmpty(exportedDwgPath) && File.Exists(exportedDwgPath))
            {
                Console.WriteLine($"已导出 DWG:\n{exportedDwgPath}");
                UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);
            }
            else if (drw2dwg.TryFindExistingDwgFile(swModel, out string existingDwgPath, dwgRootOverride)
                     && !string.IsNullOrEmpty(existingDwgPath)
                     && File.Exists(existingDwgPath))
            {
                UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);
                swApp.SendMsgToUser($"使用已有 DWG:\n{existingDwgPath}");
            }
            else
            {
                swApp.SendMsgToUser("导出 DWG 失败");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图转 DWG 失败：{ex.Message}");
            swApp?.SendMsgToUser($"工程图转 DWG 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1004, "新建工程图", "为当前零件创建工程图并添加视图", "newdrw", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void NewDrw()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个零件文档");
                return;
            }

            // 添加名称到自定义信息
            add_name2info.run(swModel);

            // 新建工程图前先执行 K 因子检查
            var checkResult = checkk_factor.RunWithStats(swApp, swModel);
            if (checkResult.ErrorCount > 0)
            {
                swApp.SendMsgToUser2(
                    $"K因子检查发现 {checkResult.ErrorCount} 个错误，请先处理后再出图。",
                    (int)swMessageBoxIcon_e.swMbWarning,
                    (int)swMessageBoxBtn_e.swMbOk);
                return;
            }

            // 创建新工程图
            New_drw.run(swApp, swModel);
            
            Debug.WriteLine("工程图已创建");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"创建工程图失败：{ex.Message}");
            swApp?.SendMsgToUser($"创建工程图失败：{ex.Message}");
        }
    }
    [SolidWorksAddinStudy.Command(1005, "新建工程图", "为当前零件/装配体创建工程图并添加视图", "new_drw_cnc", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY)]
    private void NewDrwCnc()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个零件或装配体文档");
                return;
            }

      
            
            // 创建新工程图
            New_drw_cnc.run(swApp, swModel);
            
            Debug.WriteLine("工程图已创建");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"创建工程图失败：{ex.Message}");
            swApp?.SendMsgToUser($"创建工程图失败：{ex.Message}");
        }
    }
    


       
    [SolidWorksAddinStudy.Command(1006, "打开 DWG工程图", "打开 DWG工程图", "opendwg", (int)swDocumentTypes_e.swDocDRAWING)]
    private void Opendwg()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }
           
            // opendwg 内会先 drw2dwg 再选择 CAD/CAXA 打开
            opendwg.run(swModel, swApp, GetDrawingDwgOutputRootDirectoryOverrideFromWorkContext());
            UpdatePartDrawnStatusFromDrawing(swModel, GetDrawingDwgOutputRootDirectoryOverrideFromWorkContext());
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图dwg打开失败：{ex.Message}");
            swApp?.SendMsgToUser($"工程图dwg打开失败：{ex.Message}");
        }
    }
    [SolidWorksAddinStudy.Command(1008, "新建装配体工程图", "为当前装配体创建工程图并添加视图和 BOM 表", "asmnewdrw", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmNewDrw()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }
           
            // 创建新装配体工程图
            Asm_new_drw.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体工程图创建失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体工程图创建失败：{ex.Message}");
        }
    }
    [SolidWorksAddinStudy.Command(1009, "装配体批量检查展开", "检查装配体中所有零件的展开情况", "asm2check", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void Asm2check()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;

            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            int checkedCount = 0;
            int errorCount = 0;
            int warningCount = 0;

            Console.WriteLine("\n=== 装配体批量检查展开（经 asm2do + BOM 清单，与任务窗格无关）===");
            swApp.CommandInProgress = true;

            try
            {
                string[] processed = asm2do.run(swApp, swModel, (partDoc, app) =>
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    var checkResult = checkk_factor.RunWithStats(app, partDoc);
                    if (checkResult.IsSheetMetal)
                    {
                        checkedCount++;
                    }

                    errorCount += checkResult.ErrorCount;
                    warningCount += checkResult.WarningCount;
                    return 0;
                }, null);

                if (processed == null)
                {
                    swApp.SendMsgToUser("检查失败：无法生成 BOM 零件清单（请先保存装配体，或查看输出窗口）。");
                    return;
                }

                if (processed.Length == 0)
                {
                    swApp.SendMsgToUser("BOM 清单中未找到需要检查的零件。");
                    return;
                }

                Console.WriteLine($"\n=== 检查完成 ===");
                Console.WriteLine($"共检查 {checkedCount} 个钣金件，{errorCount} 个错误，{warningCount} 个提醒");
                swApp.SendMsgToUser($"检查完成：钣金件 {checkedCount} 个，错误 {errorCount}，提醒 {warningCount}。");
            }
            finally
            {
                swApp.CommandInProgress = false;
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体检查展开失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体检查展开失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1010, "检查K因子", "检查当前零件的K因子设置是否正确", "checkkfactor", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void CheckKFactor()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个零件文档");
                return;
            }
            
            checkk_factor.run(swApp, swModel);
            
            Debug.WriteLine("K因子检查完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"K因子检查失败：{ex.Message}");
            swApp?.SendMsgToUser($"K因子检查失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1026, "修正折弯K", "钣金默认可按板厚设为折弯扣除(Type4)，并按 K 检查规则更新各折弯（按 body）", "fix_bends_kcheck", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void FixBendsKcheck()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                Console.WriteLine("fix_bends_kcheck: 请先打开一个零件文档");
                return;
            }

            var stats = fix_bends_kcheck.Run(swApp, swModel);
            if (stats.Errors > 0)
            {
                Console.WriteLine(
                    $"fix_bends_kcheck: 完成但有 {stats.Errors} 处失败（详情见上文 Console 输出）。");
            }
            else
            {
                Console.WriteLine(
                    $"fix_bends_kcheck: 完成，钣金默认更新 {stats.SheetMetalFeaturesUpdated}，折弯更新 {stats.BendsUpdated}。");
            }

            Debug.WriteLine("修正折弯K 完成");
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("fix_bends_kcheck: 命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"修正折弯K 失败：{ex.Message}");
            Console.WriteLine($"fix_bends_kcheck: 失败 — {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1033, "面上最短边线段", "选中面：取直线边≥20mm 中最短两边，沿边绘约10mm线段（边更短则全长）", "face_shortest_edge_rects", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void FaceShortestEdgeRectsOnSketch()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开零件文档");
                return;
            }

            face_shortest_edges_rectangles.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"面上最短边线段失败：{ex.Message}");
            swApp?.SendMsgToUser($"面上最短边线段失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1034, "面上最短边线段（装配）", "装配体中选面：直线边≥20mm 中最短两边，同零件版命令", "face_shortest_edge_rects_asm", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void FaceShortestEdgeRectsFromAssembly()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            face_shortest_edges_rectangles.run_from_assembly(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"面上最短边线段（装配）失败：{ex.Message}");
            swApp?.SendMsgToUser($"面上最短边线段（装配）失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1011, "导出BOM（装配体）", "导出装配体层级BOM到Excel（仅装配体项）", "export_bom_assembly", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void Asm2bom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }
           
            await asm2bom.run(swApp, swModel, "装配体");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1012, "导出BOM（零件）", "导出装配体中的全部零件BOM到Excel", "export_bom_parts", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void Part2bom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个零件文档");
                return;
            }
           
            await asm2bom.run(swApp, swModel, "零件");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"零件 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"零件 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1021, "导出BOM（方管）", "仅导出装配体中的管件BOM到Excel", "export_bom_tube", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void Tube2bom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;

            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            await asm2bom.run(swApp, swModel, "管件");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"方管 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"方管 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1022, "导出BOM（钣金）", "仅导出装配体中的钣金件BOM到Excel", "export_bom_sheet", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void SheetMetal2bom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;

            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            await asm2bom.run(swApp, swModel, "钣金件");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"钣金 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"钣金 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1036, "生成BOM缩略图", "按上次 BOM 清单向「(缩略图)」导出缺失的 PNG；已有文件跳过。无缓存请先导出 BOM", "export_bom_thumbnails", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ExportBomThumbnailsOnly()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (asm2bom.TryExportBomThumbnailsFromCachedBom(swApp, swModel, overwriteExisting: false, out string? err))
            {
                swApp.SendMsgToUser("已处理 BOM 缩略图（仅补充缺失；详见输出窗口）。导出 Excel 前可先执行本命令，再导出 BOM。");
            }
            else
            {
                swApp.SendMsgToUser(err ?? "生成 BOM 缩略图失败。");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"生成 BOM 缩略图失败：{ex.Message}");
            swApp?.SendMsgToUser($"生成 BOM 缩略图失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1037, "强制重新生成BOM缩略图", "按上次 BOM 清单覆盖「(缩略图)」下全部 PNG。无缓存请先导出 BOM", "force_regenerate_bom_thumbnails", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ForceRegenerateBomThumbnailsOnly()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (asm2bom.TryExportBomThumbnailsFromCachedBom(swApp, swModel, overwriteExisting: true, out string? err))
            {
                swApp.SendMsgToUser("已强制重新生成「(缩略图)」目录下全部 PNG，详见输出窗口。");
            }
            else
            {
                swApp.SendMsgToUser(err ?? "强制重新生成 BOM 缩略图失败。");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"强制重新生成 BOM 缩略图失败：{ex.Message}");
            swApp?.SendMsgToUser($"强制重新生成 BOM 缩略图失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1013, "导出STEP（全部零件）", "将装配体中的全部零件批量导出为STEP", "export_step_all_parts", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmBatchStep()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }
           
            string? asmParentDir = Path.GetDirectoryName(swModel.GetPathName());
            asm2do.run(swApp, swModel, (model, app) =>
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                return one2step.run(model, null, asmParentDir);
            });
            
            Debug.WriteLine("装配体零件 STEP 导出完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体 STEP 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体 STEP 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1020, "导出STEP（方管）", "仅导出装配体中名称包含“方管”的零件为STEP", "export_step_square_tube", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmSquareTubeStep()
    {
       
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }
            
         
            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }
           
            // 使用过滤器只处理包含"方管"的零件
            string[] filterKeywords = new string[] { "方管" };
            string? asmParentDir = Path.GetDirectoryName(swModel.GetPathName());
            asm2do.run(swApp, swModel, (model, app) =>
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                return one2step.run(model, null, asmParentDir);
            }, filterKeywords);
            
            Debug.WriteLine("方管件 STEP 导出完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"方管 STEP 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"方管 STEP 导出失败：{ex.Message}");
        }
       
    }


    [SolidWorksAddinStudy.Command(1019, "工程图转DWG（全部DRW）", "按零件同名SLDDRW直接打开并批量转DWG（不再打开零件）", "asm_all_drw2dwg", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmAllDrw2Dwg()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            if (string.IsNullOrWhiteSpace(swModel.GetPathName()))
            {
                swApp.SendMsgToUser("当前装配体尚未保存，请先保存装配体");
                return;
            }

            if (!asm2bom.HasBomPartListForAssembly(swModel))
            {
                int bomResult = asm2bom.run(swApp, swModel, "零件", false).GetAwaiter().GetResult();
                if (bomResult != 0)
                {
                    swApp.SendMsgToUser("无法生成当前装配体的零件 BOM 缓存，终止批量转 DWG");
                    return;
                }
            }

            List<BomPartExportInfo> bomParts = asm2bom.GetLastBomParts();
            if (bomParts == null || bomParts.Count == 0)
            {
                swApp.SendMsgToUser("BOM缓存为空，未找到可处理零件");
                return;
            }

            string? assemblyDirForDwg = Path.GetDirectoryName(swModel.GetPathName());
            if (string.IsNullOrWhiteSpace(assemblyDirForDwg))
            {
                assemblyDirForDwg = null;
            }

            int successCount = 0;
            int missingDrwCount = 0;
            int failedCount = 0;
            HashSet<string> processedDrwPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var bomPart in bomParts)
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                string rawPartPath = bomPart?.PartPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawPartPath))
                {
                    failedCount++;
                    continue;
                }

                string partPath = NormalizePartPath(rawPartPath);
                string drwPath = Path.ChangeExtension(partPath, ".slddrw");
                if (string.IsNullOrWhiteSpace(drwPath) || !processedDrwPaths.Add(drwPath))
                {
                    continue;
                }

                if (!File.Exists(drwPath))
                {
                    missingDrwCount++;
                    Debug.WriteLine($"未找到工程图: {drwPath}");
                    continue;
                }

                int openErrors = 0;
                int openWarnings = 0;
                ModelDoc2 drwModel = swApp.OpenDoc6(
                    drwPath,
                    (int)swDocumentTypes_e.swDocDRAWING,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref openErrors,
                    ref openWarnings) as ModelDoc2;

                if (drwModel == null)
                {
                    failedCount++;
                    Debug.WriteLine($"打开工程图失败: {drwPath}, errors={openErrors}, warnings={openWarnings}");
                    continue;
                }

                try
                {
                    drw2dwg.run(drwModel, swApp, assemblyDirForDwg);
                    successCount++;
                    UpdatePartDrawnStatusFromDrawing(drwModel, assemblyDirForDwg);
                }
                catch (Exception ex)
                {
                    failedCount++;
                    Debug.WriteLine($"转换失败: {drwPath}, {ex.Message}");
                }
                finally
                {
                    swApp.CloseDoc(drwModel.GetTitle());
                }
            }

            string resultMessage = $"批量完成：成功 {successCount}，缺少工程图 {missingDrwCount}，失败 {failedCount}";
            swApp.SendMsgToUser(resultMessage);
            Debug.WriteLine(resultMessage);

            if (successCount > 0)
            {
                try
                {
                    PartDrawingRefreshOutcome refreshed = PartDrawingStatusService.RefreshFromAssemblyModel(swApp, swModel);
                    if (refreshed.Ok)
                    {
                        Debug.WriteLine($"批量转 DWG 后已刷新零件出图状态（{refreshed.Parts?.Count ?? 0} 行）");
                    }
                }
                catch (Exception rex)
                {
                    Debug.WriteLine($"批量转 DWG 后刷新出图状态失败: {rex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体批量 DRW 转 DWG 失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体批量 DRW 转 DWG 失败：{ex.Message}");
        }
    }

    private static string NormalizePartPath(string pathName)
    {
        if (string.IsNullOrWhiteSpace(pathName))
        {
            return string.Empty;
        }

        string originalPath = pathName.Trim().Replace(@"\\", "/");
        if (File.Exists(originalPath))
        {
            return originalPath;
        }

        string fileName = Path.GetFileName(originalPath);
        string directory = Path.GetDirectoryName(originalPath);
        string fileNameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);

        int lastDashIndex = fileNameWithoutExt.LastIndexOf('-');
        if (lastDashIndex > 0 && lastDashIndex < fileNameWithoutExt.Length - 1)
        {
            string suffix = fileNameWithoutExt.Substring(lastDashIndex + 1);
            if (int.TryParse(suffix, out _))
            {
                string compatName = fileNameWithoutExt.Substring(0, lastDashIndex) + extension;
                string compatPath = Path.Combine(directory ?? string.Empty, compatName).Replace(@"\\", "/");
                if (File.Exists(compatPath))
                {
                    return compatPath;
                }
            }
        }

        return originalPath;
    }


  
    [SolidWorksAddinStudy.Command(1015, "复制DWG文件到剪贴板", "将当前文档对应的DWG文件路径复制到剪贴板", "copyfile", 0, ShowOutputWindow = true)]
    private void CopyFileToClipboard()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Console.WriteLine("SolidWorks 未初始化");
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Console.WriteLine("没有打开的文档");
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个文档");
                return;
            }

            string filePath = swModel.GetPathName();
            
            if (string.IsNullOrEmpty(filePath))
            {
                Console.WriteLine("当前文档尚未保存，请先保存文档");
                swApp.SendMsgToUser("当前文档尚未保存，请先保存文档");
                return;
            }

            // 如果是DRW文件，直接导出DWG
            if (filePath.ToLower().EndsWith(".slddrw"))
            {
                Console.WriteLine($"检测到DRW文件: {filePath}");
                try
                {
                    Console.WriteLine($"正在导出DWG...");
                    string? dwgRootOverride = GetDrawingDwgOutputRootDirectoryOverrideFromWorkContext();
                    string exportedDwgPath = drw2dwg.run(swModel, swApp, dwgRootOverride);
                    if (!string.IsNullOrEmpty(exportedDwgPath) && File.Exists(exportedDwgPath))
                    {
                        filePath = exportedDwgPath;
                        Console.WriteLine($"导出DWG成功: {filePath}");
                        UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);
                    }
                    else if (drw2dwg.TryFindExistingDwgFile(swModel, out string existingDwgPath, dwgRootOverride)
                             && !string.IsNullOrEmpty(existingDwgPath)
                             && File.Exists(existingDwgPath))
                    {
                        filePath = existingDwgPath;
                        Console.WriteLine($"导出未生成文件，使用已有 DWG: {filePath}");
                        UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);
                    }
                    else
                    {
                        Console.WriteLine($"导出DWG失败");
                        swApp.SendMsgToUser("导出DWG文件失败");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"导出DWG异常: {ex.Message}");
                    swApp.SendMsgToUser($"导出DWG文件失败: {ex.Message}");
                    return;
                }
            }
            if (filePath.ToLower().EndsWith(".sldprt") || filePath.ToLower().EndsWith(".prt"))
            {
                string partname = Path.GetFileNameWithoutExtension(filePath);
                string? currentDirectory = Path.GetDirectoryName(filePath);
                filePath = Path.Combine(currentDirectory, "step", $"{partname}.STEP");
            }
   

            if (!File.Exists(filePath))
            {
                Console.WriteLine($"DWG文件不存在: {filePath}");
                swApp.SendMsgToUser($"DWG文件不存在: {filePath}");
                return;
            }

            // 清空剪贴板
            System.Windows.Forms.Clipboard.Clear();
            Console.WriteLine("已清空剪贴板");
            Debug.WriteLine("已清空剪贴板");

            System.Collections.Specialized.StringCollection fileList = new System.Collections.Specialized.StringCollection();
            fileList.Add(filePath);
            
            System.Windows.Forms.Clipboard.SetFileDropList(fileList);
            
            string okMsg =
                $"已将文件复制到剪贴板: {Path.GetFileName(filePath)}\n完整路径: {filePath}";
            Console.WriteLine(okMsg);
            Debug.WriteLine($"DWG文件已复制到剪贴板: {filePath}");
            swApp.SendMsgToUser($"已将DWG文件复制到剪贴板:\n{Path.GetFileName(filePath)}");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"复制文件到剪贴板失败: {ex.Message}");
            Debug.WriteLine($"复制文件到剪贴板失败: {ex.Message}");
            swApp?.SendMsgToUser($"复制文件到剪贴板失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1017, "复制当前零件", "复制当前sldprt为新文件", "copy_current_sldprt", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void CopyCurrentSldprt()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开一个零件文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                swApp.SendMsgToUser("当前文档不是零件文档");
                return;
            }

            string sourcePath = swModel.GetPathName();
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                swApp.SendMsgToUser("当前零件尚未保存，请先保存后再复制");
                return;
            }

            if (!File.Exists(sourcePath))
            {
                swApp.SendMsgToUser($"源文件不存在: {sourcePath}");
                return;
            }

            string targetPath = BuildUniquePartCopyPath(sourcePath);
            File.Copy(sourcePath, targetPath, false);

            string targetName = Path.GetFileName(targetPath);
            swApp.SendMsgToUser($"复制完成: {targetName}");
            Debug.WriteLine($"已复制零件: {sourcePath} -> {targetPath}");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"复制当前零件失败: {ex.Message}");
            swApp?.SendMsgToUser($"复制当前零件失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1032, "零件生成装配体", "多实体则拆分为多个零件文件后，新建装配体并插入；单实体则插入当前零件", "part_to_new_assembly", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void PartToNewAssembly()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开一个零件文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                swApp.SendMsgToUser("当前文档不是零件文档");
                return;
            }

            string sourcePath = swModel.GetPathName();
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                swApp.SendMsgToUser("当前零件尚未保存或文件不存在，请先保存零件。");
                return;
            }

            int saveErrors = 0;
            int saveWarnings = 0;
            swModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref saveErrors, ref saveWarnings);

            List<string> partPaths = Create_new_assembly.SplitBodiesToPartFiles(swApp, swModel);
            if (partPaths == null || partPaths.Count == 0)
            {
                string detail = Create_new_assembly.LastSplitErrorSummary;
                swApp.SendMsgToUser(string.IsNullOrWhiteSpace(detail)
                    ? "未能得到可插入的零件文件列表。"
                    : detail);
                return;
            }

            string initialDir = Path.GetDirectoryName(sourcePath) ?? string.Empty;
            string defaultAsmName = Path.GetFileNameWithoutExtension(sourcePath) + ".sldasm";
            string assemblyPath;
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "保存新装配体";
                dlg.Filter = "SolidWorks 装配体 (*.sldasm)|*.sldasm|所有文件 (*.*)|*.*";
                dlg.DefaultExt = "sldasm";
                dlg.AddExtension = true;
                dlg.OverwritePrompt = true;
                dlg.FileName = defaultAsmName;
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                {
                    dlg.InitialDirectory = initialDir;
                }

                if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    return;
                }

                assemblyPath = dlg.FileName.Trim();
            }

            if (!assemblyPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                assemblyPath += ".sldasm";
            }

            int rc = Create_new_assembly.run(swApp, assemblyPath, partPaths);
            switch (rc)
            {
                case Create_new_assembly.Ok:
                    Debug.WriteLine($"已生成装配体: {assemblyPath}");
                    swApp.SendMsgToUser($"已生成装配体:\n{assemblyPath}");
                    int openErrors = 0;
                    int openWarnings = 0;
                    swApp.OpenDoc6(
                        assemblyPath,
                        (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "",
                        ref openErrors,
                        ref openWarnings);
                    break;
                case Create_new_assembly.ErrTemplate:
                    swApp.SendMsgToUser("未找到装配体模板（.asmdot），请检查 SOLIDWORKS 模板路径。");
                    break;
                case Create_new_assembly.ErrCreateDoc:
                    swApp.SendMsgToUser("无法新建装配体文档。");
                    break;
                case Create_new_assembly.ErrSave:
                    swApp.SendMsgToUser($"无法保存装配体到:\n{assemblyPath}");
                    break;
                case Create_new_assembly.ErrInsert:
                default:
                    swApp.SendMsgToUser("生成装配体失败：未能插入零件或参数无效。");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"零件生成装配体失败: {ex.Message}");
            swApp?.SendMsgToUser($"零件生成装配体失败: {ex.Message}");
        }
    }

    private string BuildUniquePartCopyPath(string sourcePath)
    {
        string directory = Path.GetDirectoryName(sourcePath) ?? string.Empty;
        string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(sourcePath);
        string extension = Path.GetExtension(sourcePath);

        string candidate = Path.Combine(directory, $"{fileNameWithoutExtension}_副本{extension}");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        int index = 2;
        while (true)
        {
            CommandCancelManager.ThrowIfCancellationRequested();
            candidate = Path.Combine(directory, $"{fileNameWithoutExtension}_副本{index}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            index++;
        }
    }

    [SolidWorksAddinStudy.Command(1018, "名称尺寸匹配替换", "检查名称尺寸与GetBox尺寸并自动替换", "check_name_size_match", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void CheckAssemblyNameSizeMatch()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            Console.WriteLine("=== 名称尺寸匹配/替换开始 ===");
            var result = NameSizeMatchService.Run(swModel);
            Console.WriteLine($"=== 完成: 识别 {result.ParsedCount} 个, 不匹配 {result.MismatchCount} 个, 已替换 {result.ReplacedCount} 个, 替换失败 {result.ReplaceFailCount} 个 ===");
            swModel.EditRebuild3();
            swApp.SendMsgToUser($"名称尺寸匹配完成：识别{result.ParsedCount}，不匹配{result.MismatchCount}，已替换{result.ReplacedCount}，失败{result.ReplaceFailCount}");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"名称尺寸匹配检查失败: {ex.Message}");
            swApp?.SendMsgToUser($"名称尺寸匹配检查失败: {ex.Message}");
        }
    }



    [SolidWorksAddinStudy.Command(1016, "标折弯尺寸", "自动标注选中视图的折弯尺寸", "dimension_bends", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void DimensionBends()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }

            // 调用 benddim 标折弯尺寸
            benddim.AddBendDimensions(swApp);
            
            Debug.WriteLine("折弯尺寸标注完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"AddBendDimensions failed: {ex.Message}");
            swApp?.SendMsgToUser($"AddBendDimensions failed: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1031, "螺纹孔视图标注", "选中视图：列举零件特征类型或标注螺纹孔直径（见 threadhol_dim 开关）", "dimension_thread_holes", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void DimensionThreadHoles()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开工程图");
                return;
            }

            threadhol_dim.DimensionSelectedViewThreadHoles(swApp);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DimensionThreadHoles failed: {ex.Message}");
            swApp?.SendMsgToUser($"螺纹孔标注失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1023, "选中视图注解字号", "仅修改选中视图注解文字大小", "set_selected_view_note_size", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void SetSelectedViewNoteSize()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }

            // 只处理当前选中视图里的注解，按 0.85m 设置
            selected_view_note_text_size.run(swApp, swModel, 0.85);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"设置选中视图注解字号失败: {ex.Message}");
            swApp?.SendMsgToUser($"设置选中视图注解字号失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1024, "关闭并删除工程图", "关闭当前工程图并删除对应drw文件", "close_delete_drw", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void CloseDeleteDrw()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }

            close_delete_drw.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"关闭并删除工程图失败: {ex.Message}");
            swApp?.SendMsgToUser($"关闭并删除工程图失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1025, "导出选中子装配体为SLDPRT", "将当前装配体中选中的子装配体导出为SLDPRT", "export_selected_subasm_sldprt", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ExportSelectedSubAssemblyToSldprt()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            var control = AddinStudy.GetEquationModelTaskPaneControl();
            if (control == null)
            {
                swApp.SendMsgToUser("机型管理任务窗格未初始化");
                return;
            }

            bool ok = control.TryExportSelectedSubAssemblyToSldprt(out string message);
            if (!ok && !string.IsNullOrWhiteSpace(message))
            {
                swApp.SendMsgToUser(message);
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"导出选中子装配体为SLDPRT失败: {ex.Message}");
            swApp?.SendMsgToUser($"导出选中子装配体为SLDPRT失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1027, "上次导出机型SLDPRT→剪贴板", "将最近一次「导出选中子装配体为SLDPRT」生成的文件复制到剪贴板（可在资源管理器中粘贴）", "copy_last_exported_subasm_sldprt", 0, ShowOutputWindow = true)]
    private void CopyLastExportedSubAsmSldprt()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            string? sourcePath = LastExportedSubAsmSldprtPath;
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                swApp.SendMsgToUser("尚未记录导出的 SLDPRT，请先在装配体中执行「导出选中子装配体为SLDPRT」并成功保存。");
                return;
            }

            if (!File.Exists(sourcePath))
            {
                swApp.SendMsgToUser($"记录的文件已不存在，请重新导出：\n{sourcePath}");
                return;
            }

            Clipboard.Clear();
            var fileList = new System.Collections.Specialized.StringCollection();
            fileList.Add(sourcePath);
            Clipboard.SetFileDropList(fileList);

            swApp.SendMsgToUser($"已复制到剪贴板:\n{Path.GetFileName(sourcePath)}");
            Debug.WriteLine($"上次导出机型 SLDPRT 已放入剪贴板: {sourcePath}");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"复制上次导出的机型 SLDPRT 到剪贴板失败: {ex.Message}");
            swApp?.SendMsgToUser($"复制到剪贴板失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 装配体出图流程：与 HTTP 桥 <c>refresh_part_drawing_status</c> 同源（<see cref="PartDrawingStatusService"/>），不依赖任务窗格。
    /// </summary>
    [SolidWorksAddinStudy.Command(1028, "刷新模型", "刷新 BOM 出图状态、方管 STEP 判定并同步装配体日志目录流程 XML", "refresh_model_and_workflow", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false)]
    private void ToolbarRefreshPartDrawingStatus()
    {
        try
        {
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("没有打开的文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            PartDrawingRefreshOutcome outcome = PartDrawingStatusService.RefreshFromAssemblyModel(swApp, swModel);
            if (!outcome.Ok)
            {
                swApp.SendMsgToUser(outcome.ErrorMessage);
                return;
            }

            PartStatusControl? control = AddinStudy.GetTaskPaneControl();
            control?.ApplyExternalRefresh(outcome.AssemblyPath, outcome.Parts, persistToDisk: false);

            string tip = string.IsNullOrEmpty(outcome.WorkflowSummary)
                ? $"已刷新 {outcome.Parts.Count} 条零件出图状态。"
                : $"已刷新 {outcome.Parts.Count} 条；{outcome.WorkflowSummary}";
            swApp.SendMsgToUser(tip);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ToolbarRefreshPartDrawingStatus: {ex.Message}");
            swApp?.SendMsgToUser($"刷新零件出图状态失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1029, "DWG归集到所选文件夹根", "选择文件夹：将子目录中的 DWG 移到该文件夹根（同名自动改名），并删除空子文件夹", "gather_dwg_to_folder_root", 0, ShowOutputWindow = true)]
    private void GatherDwgToSelectedFolderRoot()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            string? root = FolderPicker.SelectFolder();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                return;
            }

            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int moved = 0;
            int alreadyAtRoot = 0;
            int failed = 0;

            string[] dwgPaths = Directory.GetFiles(root, "*.dwg", SearchOption.AllDirectories);
            foreach (string filePath in dwgPaths)
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                string? dir = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }

                string fullDir = Path.GetFullPath(dir);
                if (string.Equals(fullDir, root, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyAtRoot++;
                    continue;
                }

                if (!File.Exists(filePath))
                {
                    continue;
                }

                string targetName = Path.GetFileName(filePath);
                string destPath = MakeUniqueFilePathInDirectory(root, targetName);
                try
                {
                    File.Move(filePath, destPath);
                    moved++;
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.WriteLine($"DWG 移动失败: {filePath} -> {destPath}, {ex.Message}");
                }
            }

            DeleteEmptySubdirectoriesOnly(root);

            string msg =
                $"DWG 归集完成：已移动 {moved} 个，根目录已有 {alreadyAtRoot} 个，失败 {failed} 个。";
            swApp.SendMsgToUser(msg);
            Debug.WriteLine(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DWG 归集失败：{ex.Message}");
            swApp?.SendMsgToUser($"DWG 归集失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1030, "保存并关闭文档", "保存当前文档到磁盘后关闭", "save_close_active_doc", 0, ShowOutputWindow = false)]
    private void SaveCloseActiveDoc()
    {
        try
        {
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("没有打开的文档");
                return;
            }

            string path = swModel.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(path))
            {
                swApp.SendMsgToUser("当前文档尚未保存到磁盘，请先「另存为」后再使用本命令。");
                return;
            }

            int errors = 0;
            int warnings = 0;
            if (!swModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings))
            {
                swApp.SendMsgToUser($"保存失败（errors={errors}, warnings={warnings}），未关闭文档。");
                return;
            }

            path = swModel.GetPathName()?.Trim() ?? path;
            swApp.CloseDoc(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"保存并关闭文档失败: {ex.Message}");
            swApp?.SendMsgToUser($"保存并关闭文档失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1035, "删除报错配合", "重建装配体后删除特征树中带重建错误的配合（GetErrorCode2≠0）", "delete_broken_mates", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void DeleteBrokenMates()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            int deleted = tools.delete_broken_mates.Run(swModel);
            string msg = deleted == 0
                ? "未发现带重建错误的配合（请先查看特征树是否确有报错配合）。"
                : $"已删除 {deleted} 个报错配合。";
            swApp.SendMsgToUser(msg);
            Debug.WriteLine(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"删除报错配合失败：{ex.Message}");
            swApp?.SendMsgToUser($"删除报错配合失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1038, "打开母装配体文件夹", "打开本会话内最近一次加载的装配体所在目录（DocumentLoadNotify2）；无记录时回退工作项目绑定或当前已保存装配体", "open_mother_assembly_folder", 0, ShowOutputWindow = false)]
    private void OpenMotherAssemblyFolder()
    {
        try
        {
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
            string? folder = TryGetMotherAssemblyFolderPath(active);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                swApp.SendMsgToUser(
                    "无法定位母装配体文件夹：本会话尚未加载过已保存的装配体（.sldasm），且未绑定工作项目装配体、当前活动文档也不是已保存装配体。请先打开主装配体文件。");
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
            Debug.WriteLine($"已打开母装配体文件夹: {folder}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开母装配体文件夹失败: {ex.Message}");
            swApp?.SendMsgToUser($"打开文件夹失败: {ex.Message}");
        }
    }

    private static string MakeUniqueFilePathInDirectory(string directory, string fileName)
    {
        string destPath = Path.Combine(directory, fileName);
        if (!File.Exists(destPath))
        {
            return destPath;
        }

        string nameNoExt = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(directory, $"{nameNoExt}_{i}{ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// 自下而上删除 <paramref name="root"/> 下的空子目录（不删除 root 本身）。
    /// </summary>
    private static void DeleteEmptySubdirectoriesOnly(string root)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static d => d.Length))
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    continue;
                }

                Directory.Delete(dir, recursive: false);
            }
            catch
            {
                // 只读或占用时跳过
            }
        }
    }

    /// <summary>
    /// 工程图转 DWG 成功后：用 SLDDRW 主文件名 + 图纸主视图引用模型主文件名（无扩展名）在
    /// <c>part_drawing_status_latest.json</c> 中标「已出图」，并让桥接 <c>partDrawingMarkDrawnHints</c> 与 TS 表格匹配。
    /// BOM「零件名称」常与引用零件文件名一致，与工程图文件名可能不同。
    /// </summary>
    /// <param name="dwgAssemblyOutputRootOverride">与本次 <c>drw2dwg.run</c> 使用的输出根一致时传入，用于 JSON 磁盘校验（批量转 DWG 传当前装配体目录）。</param>
    private void UpdatePartDrawnStatusFromDrawing(ModelDoc2 drawingModel, string? dwgAssemblyOutputRootOverride = null)
    {
        try
        {
            string drwPath = drawingModel?.GetPathName();
            if (string.IsNullOrWhiteSpace(drwPath))
            {
                return;
            }

            var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string drawingBase = Path.GetFileNameWithoutExtension(drwPath.Trim());
            if (!string.IsNullOrWhiteSpace(drawingBase))
            {
                hints.Add(drawingBase.Trim());
            }

            if (drw2dwg.TryGetReferencedModelBaseName(drawingModel, out string refModelBase)
                && !string.IsNullOrWhiteSpace(refModelBase))
            {
                hints.Add(refModelBase.Trim());
            }

            if (hints.Count == 0)
            {
                return;
            }

            List<string> hintList = hints.ToList();
            if (drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refDoc))
            {
                PartDrawingStatusPublisher.ApplyDrawnFromReferencedModelDisk(refDoc, hintList, dwgAssemblyOutputRootOverride);
            }

            PartDrawingStatusPublisher.EnqueueDwgExportPartNameHints(hintList);
            PartDrawingStatusPublisher.ApplyDrawnAfterDwgExport(hintList);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"更新出图状态 JSON 失败: {ex.Message}");
        }
    }

    private void StartCancelableCommand()
    {
        CommandCancelManager.Reset();
        CommandCancelManager.ThrowIfCancellationRequested();
    }


}}