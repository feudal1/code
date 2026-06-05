using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 焊接图：总装配体视图 + 顶层 BOM；各一级子装配体视图 + 各自顶层 BOM（不展开二级）。
    /// </summary>
    public class Asm_weld_drw
    {
        private const int TopLevelBomType = (int)swBomType_e.swBomType_TopLevelOnly;

        // A4 横向图纸约 297×210 mm；坐标为视图中心（米）
        private const double MainViewX = 0.23;
        private const double MainViewY = 0.18;
        private const double SubViewX = 0.09;
        private const double SubViewStartY = 0.18;
        private const double SubViewRowStepY = 0.055;
        private const double BomOffsetXScale = 0.0505;
        private const double BomOffsetYScale = 0.045;
        // A4 横向 297×210 mm；TopRight 锚点时 X/Y 为表格右上角落点（图纸坐标，米）
        private const double MainBomSheetAnchorX = 0.285;
        private const double MainBomSheetAnchorY = 0.200;

        public static void run(SldWorks swApp, ModelDoc2 swModel)
        {
            try
            {
                if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    Console.WriteLine("错误：当前文档不是装配体");
                    return;
                }

                string asmPath = swModel.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(asmPath) || !File.Exists(asmPath))
                {
                    Console.WriteLine("错误：装配体尚未保存到磁盘，请先保存。");
                    return;
                }

                string drwPath = BuildWeldDrawingPath(asmPath);
                if (File.Exists(drwPath))
                {
                    Console.WriteLine($"焊接图已存在，直接打开：{drwPath}");
                    swApp.OpenDoc(drwPath, (int)swDocumentTypes_e.swDocDRAWING);
                    return;
                }

                string? dllDir = Path.GetDirectoryName(typeof(Asm_weld_drw).Assembly.Location);
                if (string.IsNullOrEmpty(dllDir))
                {
                    dllDir = AppContext.BaseDirectory;
                }

                string templatePath = Path.Combine(dllDir, "my_a4.drwdot");
                if (!File.Exists(templatePath))
                {
                    templatePath = Path.Combine(dllDir, "my_a4.DRWDOT");
                }

                if (!File.Exists(templatePath))
                {
                    Console.WriteLine($"错误：未找到工程图模板 {templatePath}");
                    return;
                }

                swApp.NewDocument(templatePath, 0, 0, 0);
                ModelDoc2 drwModel = (ModelDoc2)swApp.ActiveDoc;
                if (drwModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                {
                    Console.WriteLine("错误：无法创建工程图");
                    return;
                }

                DrawingDoc drawingDoc = (DrawingDoc)drwModel;
                drawingDoc.GenerateViewPaletteViews(asmPath);

                View? mainView = CreateDimetricView(drawingDoc, asmPath, MainViewX, MainViewY);
                if (mainView == null)
                {
                    Console.WriteLine("错误：无法创建总装配体斜二测视图");
                    return;
                }

                string mainConfig = swApp.GetActiveConfigurationName(asmPath);
                InsertTopLevelBomForView(
                    drwModel,
                    drawingDoc,
                    mainView,
                    mainConfig,
                    (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight,
                    MainBomSheetAnchorX,
                    MainBomSheetAnchorY);

                List<SubAssemblyViewTarget> subTargets = CollectUniqueTopLevelSubAssemblies((AssemblyDoc)swModel);
                for (int i = 0; i < subTargets.Count; i++)
                {
                    SubAssemblyViewTarget target = subTargets[i];
                    double y = SubViewStartY - i * SubViewRowStepY;
                    View? subView = CreateDimetricView(drawingDoc, target.ModelPath, SubViewX, y);
                    if (subView == null)
                    {
                        Console.WriteLine($"警告：子装配体视图创建失败：{target.ModelPath}");
                        continue;
                    }

                    string subConfig = !string.IsNullOrWhiteSpace(target.Configuration)
                        ? target.Configuration
                        : swApp.GetActiveConfigurationName(target.ModelPath);
                    InsertTopLevelBomForView(drwModel, drawingDoc, subView, subConfig);
                    Console.WriteLine($"已添加子装配体视图与顶层 BOM：{Path.GetFileName(target.ModelPath)}");
                }

                if (subTargets.Count == 0)
                {
                    Console.WriteLine("提示：当前装配体无一级子装配体，仅生成总装配体视图与顶层 BOM。");
                }

                drwModel.Extension.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swDetailingAutoInsertCenterMarksForHoles, 0, false);
                drwModel.Extension.SetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swDetailingAutoInsertDowelSymbols, 0, false);

                drwModel.EditRebuild3();
                drawingDoc.ActivateSheet("图纸 1");
                swApp.SetUserPreferenceIntegerValue(
                    (int)swUserPreferenceIntegerValue_e.swDxfVersion, (int)swDxfFormat_e.swDxfFormat_R2000);

                drwModel.SaveAs3(drwPath, 0, 0);
                Console.WriteLine($"成功，已创建焊接图：{drwPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine("提示：请确保 SolidWorks 正在运行。");
            }
        }

        private static string BuildWeldDrawingPath(string assemblyPath)
        {
            string? dir = Path.GetDirectoryName(assemblyPath);
            string baseName = Path.GetFileNameWithoutExtension(assemblyPath);
            string fileName = baseName + ".slddrw";
            return string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
        }

        /// <summary>斜二测（Dimetric）视角；依次尝试中文/英文模型视图名。</summary>
        private static View? CreateDimetricView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            string[] viewNames =
            {
                "*斜二测",
                "*斜二测视",
                "*Dimetric",
            };

            foreach (string viewName in viewNames)
            {
                View? view = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (view != null)
                {
                    Console.WriteLine($"已创建斜二测视图（{viewName}）");
                    return view;
                }
            }

            Console.WriteLine("警告：斜二测视图创建失败，已尝试：*斜二测 / *斜二测视 / *Dimetric");
            return null;
        }

        private static void InsertTopLevelBomForView(
            ModelDoc2 drwModel,
            DrawingDoc drawingDoc,
            View view,
            string configuration,
            int bomAnchorType = (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomLeft,
            double? bomAnchorX = null,
            double? bomAnchorY = null)
        {
            string? bomTemplatePath = asm2bom.ResolveBomTableTemplatePath();
            if (string.IsNullOrEmpty(bomTemplatePath))
            {
                Console.WriteLine("警告：未找到 bom-standard.sldbomtbt，跳过 BOM 插入");
                return;
            }

            drwModel.ClearSelection2(true);
            drwModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            drawingDoc.ActivateView(view.Name);

            IView? activeView = (IView)drawingDoc.ActiveDrawingView;
            if (activeView == null)
            {
                Console.WriteLine($"警告：无法激活视图 {view.Name}，跳过 BOM");
                return;
            }

            double scaleRatio = (double)activeView.ScaleDecimal;
            double bomX = bomAnchorX ?? BomOffsetXScale * scaleRatio;
            double bomY = bomAnchorY ?? BomOffsetYScale * scaleRatio;
            BomTableAnnotation? bomTable = activeView.InsertBomTable4(
                false,
                bomX,
                bomY,
                bomAnchorType,
                TopLevelBomType,
                configuration,
                bomTemplatePath,
                false,
                1,
                false);

            if (bomTable == null)
            {
                Console.WriteLine($"警告：视图 {view.Name} 的顶层 BOM 插入失败");
                return;
            }

            asm2bom.TryDeleteBomDescriptionColumn((TableAnnotation)bomTable, drwModel);
            TryAutoBalloonFileName(drawingDoc, drwModel, view);
        }

        /// <summary>对当前视图执行自动球标，球标文字为零件/装配体文件名（无扩展名）。需已插入 BOM。</summary>
        private static void TryAutoBalloonFileName(DrawingDoc drawingDoc, ModelDoc2 drwModel, View view)
        {
            try
            {
                drwModel.ClearSelection2(true);
                drwModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                drawingDoc.ActivateView(view.Name);

                AutoBalloonOptions options = drawingDoc.CreateAutoBalloonOptions();
                options.Layout = (int)swBalloonLayoutType_e.swDetailingBalloonLayout_Square;
                options.ReverseDirection = false;
                options.IgnoreMultiple = true;
                options.InsertMagneticLine = true;
                options.LeaderAttachmentToFaces = false;
                options.Style = (int)swBalloonStyle_e.swBS_None;
                options.Size = (int)swBalloonFit_e.swBF_Tightest;
                options.UpperTextContent = (int)swBalloonTextContent_e.swBalloonTextFileName;
                options.UpperText = string.Empty;
                options.LowerTextContent = (int)swBalloonTextContent_e.swBalloonTextCustom;
                options.LowerText = string.Empty;
                options.Layername = "-None-";
                options.ItemNumberStart = 1;
                options.ItemNumberIncrement = 1;
                options.ItemOrder = (int)swBalloonItemNumbersOrder_e.swBalloonItemNumbers_DoNotChangeItemNumbers;
                options.EditBalloons = false;
                options.EditBalloonOption = (int)swEditBalloonOption_e.swEditBalloonOption_Resequence;

                object? notes = drawingDoc.AutoBalloon5(options);
                int count = notes is object[] noteArr ? noteArr.Length : 0;
                if (count > 0)
                {
                    Console.WriteLine($"视图 {view.Name}：已自动球标 {count} 个（FileName）");
                }
                else
                {
                    Console.WriteLine(
                        $"视图 {view.Name}：未添加球标（可能已有球标、轻量零部件或未解析组件）");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：视图 {view.Name} 自动球标失败：{ex.Message}");
            }
        }

        /// <summary>根装配体下仅第一级子装配体，按文件路径去重（多实例共用一个视图）。</summary>
        private static List<SubAssemblyViewTarget> CollectUniqueTopLevelSubAssemblies(AssemblyDoc swAssembly)
        {
            var result = new List<SubAssemblyViewTarget>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            object[]? topComponents = swAssembly.GetComponents(true) as object[];
            if (topComponents == null)
            {
                return result;
            }

            var topSubAssemblies = new List<Component2>();
            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 comp && IsSubAssemblyComponent(comp))
                {
                    topSubAssemblies.Add(comp);
                }
            }

            if (topSubAssemblies.Count > 1)
            {
                topSubAssemblies.Reverse();
            }

            foreach (Component2 comp in topSubAssemblies)
            {
                string path = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(path))
                {
                    ModelDoc2? doc = comp.GetModelDoc2() as ModelDoc2;
                    path = doc?.GetPathName()?.Trim() ?? string.Empty;
                }

                if (string.IsNullOrEmpty(path) || !path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(path);
                }
                catch
                {
                    fullPath = path;
                }

                if (!seenPaths.Add(fullPath))
                {
                    continue;
                }

                result.Add(new SubAssemblyViewTarget(
                    fullPath,
                    comp.ReferencedConfiguration ?? string.Empty));
            }

            return result;
        }

        private static bool IsSubAssemblyComponent(Component2 component)
        {
            string path = component.GetPathName()?.Trim() ?? string.Empty;
            if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            return doc?.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
        }

        private readonly struct SubAssemblyViewTarget
        {
            public string ModelPath { get; }
            public string Configuration { get; }

            public SubAssemblyViewTarget(string modelPath, string configuration)
            {
                ModelPath = modelPath;
                Configuration = configuration ?? string.Empty;
            }
        }
    }
}
