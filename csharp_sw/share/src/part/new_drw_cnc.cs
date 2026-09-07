using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public class New_drw_cnc
    {
        static public void run(SldWorks swApp, ModelDoc2 swModel, string? assemblyPath = null)
        {
            try
            {
                var partdoc = swModel;
                string fullpath = swModel.GetPathName()?.Trim() ?? "";
                string docTitle = swModel.GetTitle()?.Trim() ?? "当前文档";
                if (string.IsNullOrWhiteSpace(fullpath))
                {
                    string unsavedMsg = $"文档「{docTitle}」尚未保存到磁盘，请先保存后再创建工程图。";
                    Console.WriteLine($"错误：{unsavedMsg}");
                    try { swApp.SendMsgToUser(unsavedMsg); } catch { }
                    return;
                }

                if (!File.Exists(fullpath))
                {
                    string missingMsg = $"文档文件不存在：{fullpath}，请先保存后再创建工程图。";
                    Console.WriteLine($"错误：{missingMsg}");
                    try { swApp.SendMsgToUser(missingMsg); } catch { }
                    return;
                }

                int docType = swModel.GetType();
                asm2bom.BomPartCategoryResolution? bomCat = null;
                if (docType == (int)swDocumentTypes_e.swDocPART)
                {
                    bomCat = asm2bom.ComputeBomStylePartCategory(
                        partdoc, null, allowMaterialPropertyWrite: false,
                        Path.GetFileNameWithoutExtension(fullpath));
                }
                
                // 与零件/装配体同目录、同主文件名，扩展名为 .slddrw（勿用 Replace 改扩展名：装配体会变成 .drw，大小写路径会错）
                string drwpath;
                if (docType == (int)swDocumentTypes_e.swDocPART || docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    try
                    {
                        drwpath = Path.ChangeExtension(fullpath, ".slddrw") ?? "";
                    }
                    catch (Exception pathEx)
                    {
                        string invalidPathMsg = $"无法解析文档路径「{fullpath}」：{pathEx.Message}，请先保存后再创建工程图。";
                        Console.WriteLine($"错误：{invalidPathMsg}");
                        try { swApp.SendMsgToUser(invalidPathMsg); } catch { }
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(drwpath))
                    {
                        string invalidDrwMsg = $"无法确定工程图保存路径（文档：{docTitle}），请先保存后再创建工程图。";
                        Console.WriteLine($"错误：{invalidDrwMsg}");
                        try { swApp.SendMsgToUser(invalidDrwMsg); } catch { }
                        return;
                    }
                }
                else
                {
                    Console.WriteLine($"不支持的文档类型：{docType}");
                    return;
                }
                 
                 // 检查工程图文件是否已存在
                 if (File.Exists(drwpath))
                 {
                     Console.WriteLine($"工程图已存在，直接打开：{drwpath}");
                  swApp.OpenDoc(drwpath, (int)swDocumentTypes_e.swDocDRAWING);
                     var existingDrawing = (ModelDoc2)swApp.ActiveDoc;
                 if (docType == (int)swDocumentTypes_e.swDocPART && existingDrawing != null)
                 {
                     PartCustomProperties.SyncMaterialSpecificationToDrawing(partdoc, existingDrawing);
                     // 数量查最近 BOM 缓存写入工程图文档（不写零件文档），保持 $PRP:"数量" 注释最新
                     PartCustomProperties.SyncQuantityToDrawing(partdoc, existingDrawing);
                     PartCustomProperties.TrySavePartSilent(existingDrawing, out _);
                 }
                     if (bomCat != null)
                     {
                         PartDrawingDimensionRecorder.Record(swApp, partdoc, bomCat.Value, drwpath, "new_drw_cnc", assemblyPath);
                     }
                  return;
                 }
                string? templatePath = asm2bom.ResolveDrawingTemplatePath("space");
                if (string.IsNullOrWhiteSpace(templatePath))
                {
                    string templateMsg = "找不到工程图模板 space.DRWDOT（插件 core slot 目录不完整或未热重载成功），请重新执行 reload-sw-plugin。";
                    Console.WriteLine($"错误：{templateMsg}");
                    try { swApp.SendMsgToUser(templateMsg); } catch { }
                    return;
                }

              swApp.NewDocument(templatePath, 0, 0, 0);
               
               swModel = (ModelDoc2)swApp.ActiveDoc;
               swModel.Extension.SetUserPreferenceInteger((int)swUserPreferenceIntegerValue_e.swDetailingLinearDimPrecision,
                   (int)swUserPreferenceOption_e.swDetailingDimension, 1);
                  if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    Console.WriteLine("错误：无法创建工程图");
                    return;
                }
                else
                {
                 
                    
                        DrawingDoc drawingDoc = (DrawingDoc)swModel;
                      
                  
                drawingDoc.GenerateViewPaletteViews(fullpath);

                var view1 = New_drw.CreateLargestAreaModelView(swModel, drawingDoc, fullpath, 0.08, 0.10);
                if (view1 == null)
                {
                    Console.WriteLine("自动选主视图失败，回退到 *上视/*Top");
                    view1 = drawingDoc.CreateDrawViewFromModelView3(fullpath, "*上视", 0.08, 0.10, 0);
                    if (view1 == null) view1 = drawingDoc.CreateDrawViewFromModelView3(fullpath, "*Top", 0.08, 0.10, 0);
                }
                if (view1 == null)
                {
                    Console.WriteLine("主视图创建失败，终止当前工程图流程");
                    return;
                }

                // NotAligned=true：坐标落位，避免进入鼠标放置（与钣金 newdrw 一致）
                New_drw.EnsureSilentDrawingAutomation(swApp);
                swModel.Extension.SelectByID2(view1.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                var view2 = drawingDoc.CreateUnfoldedViewAt3(0.20, 0.10, 0, true);
                swModel.Extension.SelectByID2(view1.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                var view3 = drawingDoc.CreateUnfoldedViewAt3(0.08, 0.15, 0, true);

                drw_view_layout.TryArrangeGridViews(
                    swModel,
                    drawingDoc,
                    new (SolidWorks.Interop.sldworks.View?, drw_view_layout.ViewLayoutSlot)[]
                    {
                        (view1, drw_view_layout.ViewLayoutSlot.BottomLeft),
                        (view2, drw_view_layout.ViewLayoutSlot.BottomRight),
                        (view3, drw_view_layout.ViewLayoutSlot.TopLeft),
                    });

               swModel.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDisplaySketches, false);
              // swModel.Extension.SelectByID2(view1.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            
                     var boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowWidth, 0,
                    0.002);
            boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowHeight,
                    0, 0.0005);
            boolstatus =
                swModel.Extension.SetUserPreferenceDouble((int)swUserPreferenceDoubleValue_e.swDetailingArrowLength,
                    0, 0.0031);
           
                          swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swDxfOutputFonts, 1);
                swApp.SetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swDxfVersion, (int)swDxfFormat_e.swDxfFormat_R12);
                Console.WriteLine("swDxfVersion:R12");
                   swModel.Extension.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDetailingAutoInsertCenterMarksForHoles,
                    0, false);
            boolstatus =
                swModel.Extension.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swDetailingAutoInsertDowelSymbols,
                    0, false);

                // 为各视图设置虚线（隐藏线）显示模式
                New_drw.ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view1, "主视图");
                New_drw.ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view2, "展开视图1");
                New_drw.ApplyDrawingViewDisplaySettings(swModel, drawingDoc, view3, "展开视图2");

               swModel.EditRebuild3();

              if (docType == (int)swDocumentTypes_e.swDocPART)
              {
                  PartCustomProperties.SyncMaterialSpecificationToDrawing(partdoc, swModel);
                  PartCustomProperties.SyncPartCustomPropertiesToDrawing(partdoc, swModel, assemblyPath);
              }

              InsertBottomLeftPropertyNote(swModel, drawingDoc);
              if (docType == (int)swDocumentTypes_e.swDocPART)
              {
                  CncLabeledFaceDimension.Annotate(swApp, partdoc, swModel, drawingDoc, view1, view2, view3);
              }

              swModel.EditRebuild3();
              swModel.SaveAs3(drwpath, 0, 0);
  Console.WriteLine($"成功，已创建工程图{drwpath}");
              if (bomCat != null)
              {
                  PartDrawingDimensionRecorder.Record(swApp, partdoc, bomCat.Value, drwpath, "new_drw_cnc", assemblyPath);
              }

                }
            
            
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine("提示：请确保 SolidWorks 正在运行。");
            }
        }

        static void InsertBottomLeftPropertyNote(ModelDoc2 drawingDoc, DrawingDoc drawing)
        {
            if (drawingDoc == null || drawing == null)
                return;

            try
            {
                drawing.ActivateSheet(string.Empty);
                drawing.ActivateView(string.Empty);
            }
            catch { }

            drawingDoc.ClearSelection2(true);

            char q = (char)34;
            string noteText =
                "名称：$PRPSHEET:" + q + "SW-File Name" + q + (char)10 +
                "材料规格：$PRP:" + q + "材料规格" + q + (char)10 +
                "表面处理：$PRP:" + q + "表面处理" + q + (char)10 +
                "数量：$PRP:" + q + "数量" + q;

            object? noteObj = drawingDoc.InsertNote(noteText);
            if (noteObj is not Note note)
            {
                Console.WriteLine("[new_drw_cnc] 左下角注释插入失败");
                return;
            }

            if (note.GetAnnotation() is Annotation annotation)
            {
                try
                {
                    annotation.SetLeader3(
                        (int)swLeaderStyle_e.swNO_LEADER,
                        0,
                        true,
                        false,
                        false,
                        false);
                }
                catch { }

                try
                {
                    annotation.SetPosition(0.015, 0.050, 0.0);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[new_drw_cnc] 设置注释位置失败：{ex.Message}");
                }

                try
                {
                    TextFormat? tf = annotation.GetTextFormat(0) as TextFormat;
                    if (tf != null)
                    {
                        tf.TypeFaceName = "宋体";
                        tf.CharHeight = 0.0045;
                        tf.CharHeightInPts = (int)Math.Round(0.0045 * 1000.0 / 25.4 * 72.0);
                        annotation.SetTextFormat(0, false, tf);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[new_drw_cnc] 设置注释字体失败：{ex.Message}");
                }
            }
        }
    }
}
