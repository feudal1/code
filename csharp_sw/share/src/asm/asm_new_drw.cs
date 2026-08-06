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
    /// 装配体工程图（1008）：*等轴侧 主视图 + 缩进 BOM + 自动球标。
    /// 默认对当前装配体出图；在装配体中选中子装配体时对该子装配体出图。
    /// 与焊接图（1054）不同：1054 为总装配体主视图 + 各一级子装配体子视图。
    /// </summary>
    public class Asm_new_drw
    {
        // A4 横向约 297×210 mm；视图中心坐标（米），偏右避开左侧 BOM
        private const double MainViewX = 0.23;
        private const double MainViewY = 0.18;
        // BottomLeft 锚点；图纸坐标（米），不随视图比例倍数变化
        private const double BomAnchorX = 0.0505;
        private const double BomAnchorY = 0.045;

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

                View? mainView = asm_drawing_views.CreateAssemblyMainView(
                    drawingDoc, asmPath, MainViewX, MainViewY);
                if (mainView == null)
                {
                    Console.WriteLine("错误：无法为总装配体创建 *等轴侧 主视图，工程图未保存");
                    return;
                }

                asm_drawing_views.ApplyDocumentScaleMultiplier(mainView);
                drawingDoc.ActivateView(mainView.Name);
                swModel.ClearSelection2(true);
                swModel.EditRebuild3();

                string configuration = target.Configuration;
                string? bomTemplatePath = asm2bom.ResolveBomTableTemplatePath();
                if (string.IsNullOrEmpty(bomTemplatePath))
                {
                    Console.WriteLine("警告：未在插件输出目录找到 bom-standard.sldbomtbt，跳过 BOM 表插入");
                }
                else
                {
                    BomTableAnnotation bomTable = mainView.InsertBomTable4(
                        false,
                        BomAnchorX,
                        BomAnchorY,
                        (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomLeft,
                        (int)swBomType_e.swBomType_Indented,
                        configuration,
                        bomTemplatePath,
                        false,
                        1,
                        false);

                    if (bomTable == null)
                    {
                        Console.WriteLine("警告：BOM 表插入失败");
                    }
                    else
                    {
                        var bomTbl = (TableAnnotation)bomTable;
                        asm2bom.TryDeleteBomDescriptionColumn(bomTbl, swModel);
                        asm_auto_balloon.TryAutoBalloonFileName(drawingDoc, swModel, mainView);
                    }
                }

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
