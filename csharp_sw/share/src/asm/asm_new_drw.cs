using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 装配体工程图（1008）：三视图 + 自定义零件表 + 自动球标。
    /// 默认对当前装配体出图；在装配体中选中子装配体时对该子装配体出图。
    /// 装配体（活动配置）有爆炸视图时，三视图按爆炸状态显示，右下角加爆炸等轴侧；
    /// 三视图与等轴侧统一按包络尺寸计算缩小比例（三视图同比例对齐，等轴侧缩进预留框）。
    /// 与焊接图（1054）不同：1054 为总装配体主视图 + 各一级子装配体子视图。
    /// </summary>
    public class Asm_new_drw
    {
        // A4 横向约 297×210 mm；视图中心坐标（米），偏右避开左侧 BOM
        private const double MainViewX = 0.155;
        private const double MainViewY = 0.135;
        private const double TopViewX = 0.155;
        private const double TopViewY = 0.060;
        private const double RightViewX = 0.255;
        private const double RightViewY = 0.135;

        // 右下角爆炸等轴侧：A4 右下角信息表锚在 (0.292, 0.005)、实测表顶约 0.034；
        // 目标框下缘抬到 0.041 避开信息表，包络超出目标框时自适应等比缩小（只缩小不放大）
        private const double ExplodedIsoViewX = 0.243;
        private const double ExplodedIsoViewY = 0.063;
        private const double ExplodedIsoMaxWidth = 0.095;
        private const double ExplodedIsoMaxHeight = 0.044;

        static public void run(SldWorks swApp, ModelDoc2 swModel, string? belongingAssemblyPathOverride = null)
        {
            try
            {
                if (!asm_drawing_target.TryResolve(swApp, swModel, out var target, out string? resolveError))
                {
                    Console.WriteLine($"错误：{resolveError}");
                    if (!string.IsNullOrWhiteSpace(resolveError))
                    {
                        try { swApp.SendMsgToUser(resolveError); } catch { }
                    }

                    return;
                }

                string asmPath = target.AsmPath;
                ModelDoc2 asmDoc = target.AsmDoc;
                string? belongingAssemblyPath = belongingAssemblyPathOverride;
                if (string.IsNullOrWhiteSpace(belongingAssemblyPath))
                {
                    belongingAssemblyPath = string.IsNullOrWhiteSpace(target.BelongingAssemblyPath)
                        ? null
                        : target.BelongingAssemblyPath;
                }

                string drwpath = Path.ChangeExtension(asmPath, ".slddrw");

                if (File.Exists(drwpath))
                {
                    Console.WriteLine($"工程图已存在，直接打开：{drwpath}");
                    swApp.OpenDoc(drwpath, (int)swDocumentTypes_e.swDocDRAWING);
                    var existingDrawing = (ModelDoc2)swApp.ActiveDoc;
                    if (existingDrawing != null)
                    {
                        SyncAssemblyInfoPropertiesToDrawing(
                            existingDrawing, asmPath, belongingAssemblyPath, target.Quantity);
                        drawing_process_flow.ApplyPaintColorToAssemblyDrawing(
                            asmDoc, existingDrawing, insertDrawingNote: false);
                        // 已有工程图：只同步属性，不插右下角信息表（仅新建时加表）
                        try { existingDrawing.EditRebuild3(); } catch { /* ignore */ }
                    }

                    return;
                }

                string? templatePath = asm2bom.ResolveDrawingTemplatePath("all_space_a4");
                if (string.IsNullOrWhiteSpace(templatePath))
                {
                    Console.WriteLine("错误：找不到工程图模板 all_space_a4.DRWDOT，请重新执行 reload-sw-plugin。");
                    return;
                }

                swApp.NewDocument(templatePath, 0, 0, 0);
                swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    Console.WriteLine("错误：无法创建工程图");
                    return;
                }

                DrawingDoc drawingDoc = (DrawingDoc)swModel;

                drawingDoc.GenerateViewPaletteViews(asmPath);

                // 装配体定义了爆炸视图（爆炸特征）时，三视图都按爆炸状态显示
                bool showExploded = asm_drawing_views.HasExplodedView(asmDoc);

                View? mainView = asm_drawing_views.CreateAssemblyFrontView(
                    drawingDoc, asmPath, MainViewX, MainViewY, showExploded);
                if (mainView == null)
                {
                    Console.WriteLine("错误：无法为总装配体创建 *等轴侧 主视图，工程图未保存");
                    return;
                }

                View? topView = asm_drawing_views.CreateAssemblyTopView(
                    drawingDoc, asmPath, TopViewX, TopViewY, showExploded);
                View? rightView = asm_drawing_views.CreateAssemblyRightView(
                    drawingDoc, asmPath, RightViewX, RightViewY, showExploded);
                if (showExploded)
                {
                    // 爆炸布局：三视图保持图纸比例（不套 1.5 倍），按包络统一缩放并左对齐排布；
                    // 返回右下角真实空档（避开右视/俯视/信息表），爆炸等轴侧放大到撑满空档
                    (double cx, double cy, double w, double h)? isoBox = asm_drawing_views.FitAssemblyViewsToSheet(
                        swModel, mainView, topView, rightView);
                    double isoCx = isoBox?.cx ?? ExplodedIsoViewX;
                    double isoCy = isoBox?.cy ?? ExplodedIsoViewY;
                    double isoW = isoBox?.w ?? ExplodedIsoMaxWidth;
                    double isoH = isoBox?.h ?? ExplodedIsoMaxHeight;
                    asm_drawing_views.CreateExplodedIsometricView(
                        drawingDoc, asmPath, isoCx, isoCy, isoW, isoH);
                }
                else
                {
                    asm_drawing_views.ApplyDocumentScaleMultiplier(mainView);
                    if (topView != null)
                    {
                        asm_drawing_views.ApplyDocumentScaleMultiplier(topView);
                    }
                    if (rightView != null)
                    {
                        asm_drawing_views.ApplyDocumentScaleMultiplier(rightView);
                    }
                }
                drawingDoc.ActivateView(mainView.Name);
                swModel.ClearSelection2(true);
                swModel.EditRebuild3();

                assembly_drawing_parts_table.Apply(swModel, (AssemblyDoc)asmDoc);
                asm_auto_balloon.TryAutoBalloonFileName(drawingDoc, swModel, mainView);

                swModel.Extension.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swDetailingAutoInsertCenterMarksForHoles, 0, false);
                swModel.Extension.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swDetailingAutoInsertDowelSymbols, 0, false);

                swModel.EditRebuild3();
                drawingDoc.ActivateSheet("图纸 1");
                drawing_process_flow.ApplyPaintColorToAssemblyDrawing(asmDoc, swModel);
                SyncAssemblyInfoPropertiesToDrawing(swModel, asmPath, belongingAssemblyPath, target.Quantity);
                drawing_part_info_table.ApplyAssemblyInfoToDrawing(swModel);

                swApp.SetUserPreferenceIntegerValue(
                    (int)swUserPreferenceIntegerValue_e.swDxfVersion, (int)swDxfFormat_e.swDxfFormat_R2000);
                Console.WriteLine("swDxfVersion:R2000");

                swModel.SaveAs3(drwpath, 0, 0);
                Console.WriteLine($"成功，已创建装配体工程图：{drwpath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine("提示：请确保 SolidWorks 正在运行。");
            }
        }

        /// <summary>
        /// 写入工程图文档属性「所属装配体」「名称」「数量」，供信息表 <c>$PRP</c> 链接（非 $PRPSHEET）。
        /// </summary>
        private static void SyncAssemblyInfoPropertiesToDrawing(
            ModelDoc2 drawingDoc,
            string asmPath,
            string? belongingAssemblyPath,
            int quantity)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            PartCustomProperties.SyncBelongingAssemblyToDrawing(drawingDoc, belongingAssemblyPath);

            string asmName = Path.GetFileNameWithoutExtension(asmPath)?.Trim() ?? string.Empty;
            if (asmName.Length > 0)
            {
                if (!PartCustomProperties.TryWriteCustomInfoText(
                        drawingDoc,
                        PartCustomProperties.PartNamePropertyName,
                        asmName,
                        out string? nameErr))
                {
                    Console.WriteLine($"警告：写入工程图名称属性失败：{nameErr}");
                }
                else
                {
                    Console.WriteLine($"已写入工程图名称属性：{asmName}");
                }
            }

            string quantityValue = quantity > 0
                ? quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "1";
            if (!PartCustomProperties.TryWriteCustomInfoText(
                    drawingDoc,
                    PartCustomProperties.QuantityPropertyName,
                    quantityValue,
                    out string? qtyErr))
            {
                Console.WriteLine($"警告：写入工程图数量属性失败：{qtyErr}");
            }
            else
            {
                Console.WriteLine($"已写入工程图数量属性：{quantityValue}");
            }
        }
    }
}
