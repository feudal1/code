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
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }
           
            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存或磁盘上找不到文件，请先保存装配体后再批量导出展开。");
                return;
            }

            bool useAssemblyOutput = PartDrawingExportOutputScope.UseAssemblyOutputRoot;
            string? sharedOutputBase = null;
            string sharedOutputRootName = "钣金";

            if (useAssemblyOutput)
            {
                // 零件出图状态页批量：落在当前执行命令的已保存装配体目录。
                sharedOutputBase = TryGetAssemblyFolderPath(swModel);
                if (string.IsNullOrEmpty(sharedOutputBase))
                {
                    swApp.SendMsgToUser(
                        "无法定位装配体目录：请在已保存的装配体上执行批量导出展开。终止批量导出展开。");
                    return;
                }

                string folderName = Path.GetFileName(
                    sharedOutputBase.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                sharedOutputRootName = string.IsNullOrWhiteSpace(folderName) ? "钣金" : $"{folderName}钣金";
            }

            string assemblyPathForLog = assemblyPath;
            PerfTimingLog.BeginSession("asm2export", assemblyPathForLog);
            var asmExportSw = Stopwatch.StartNew();
            asm2do.run(
                swApp,
                swModel,
                (model, app) =>
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    string partTitle = model.GetTitle() ?? Path.GetFileNameWithoutExtension(model.GetPathName() ?? "");
                    var kSw = Stopwatch.StartNew();
                    checkk_factor.run(app, model);
                    kSw.Stop();
                    // 批量一键导出仅写 DWG，不在此改折弯/写回零件，避免关文档时 Save+Close 各约 5～10s。
                    long fixMs = 0;
                    var dwgSw = Stopwatch.StartNew();
                    int exported;
                    string partPath = model.GetPathName()?.Trim() ?? string.Empty;
                    // 散件目录零件：即使出图状态页批量展开，也落在零件旁，不进母装配体
                    if (useAssemblyOutput && !DwgOutputPaths.IsSanjianScopedPath(partPath))
                    {
                        exported = exportdwg2_body.run(model, sharedOutputRootName, sharedOutputBase);
                    }
                    else
                    {
                        string partDir = Path.GetDirectoryName(partPath) ?? string.Empty;
                        string partFolder = Path.GetFileName(
                            partDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        string partRootName = string.IsNullOrWhiteSpace(partFolder) ? "钣金" : $"{partFolder}钣金";
                        exported = exportdwg2_body.run(model, partRootName, null);
                    }

                    dwgSw.Stop();
                    PerfTimingLog.WriteRow(
                        "asm2export_callback",
                        partTitle,
                        kcheckMs: kSw.ElapsedMilliseconds,
                        fixBendsMs: fixMs,
                        exportMs: dwgSw.ElapsedMilliseconds,
                        exported: exported);
                    Console.WriteLine(
                        $"[批量导出] {partTitle} K检查={kSw.ElapsedMilliseconds}ms DWG导出={dwgSw.ElapsedMilliseconds}ms 已导出{exported}个");
                    return exported;
                },
                sheetMetalPartsOnly: true,
                discardPartFileChangesOnClose: true,
                sheetMetalExpandExportOnly: true);
            asm2do.NotifySkippedExpandErrorsIfAny(swApp);
            asmExportSw.Stop();
            PerfTimingLog.EndSession("asm2export", asmExportSw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体批量导出展开失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体批量导出展开失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1047, "选中零件导出展开→剪贴板", "装配体中选中零件：导出展开 DWG 并复制到剪贴板（可在资源管理器中粘贴）", "asm_export_selected_expand_clipboard", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmExportSelectedExpandToClipboard()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 asmModel = (ModelDoc2)swApp.ActiveDoc;
            if (asmModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            if (asmModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            string asmPath = asmModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(asmPath) || !File.Exists(asmPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存或磁盘上找不到文件，请先保存装配体。");
                return;
            }

            if (!TryResolveTopologyQueryTargetPart(out ModelDoc2 targetPart, out _, out string? resolveError))
            {
                swApp.SendMsgToUser(resolveError ?? "请在装配体中选中目标零件（面/实体/组件）。");
                return;
            }

            string partPath = NormalizePartPath(targetPart.GetPathName());
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
            {
                swApp.SendMsgToUser("选中的零件尚未保存到磁盘，请先保存零件。");
                return;
            }

            string partBaseName = Path.GetFileNameWithoutExtension(partPath);
            string? outputBaseOverride;
            string baseDirForNaming;
            if (DwgOutputPaths.IsSanjianScopedPath(partPath))
            {
                // 散件零件：展开留在零件目录，不进当前装配体文件夹
                outputBaseOverride = null;
                baseDirForNaming = Path.GetDirectoryName(partPath) ?? string.Empty;
            }
            else
            {
                outputBaseOverride = Path.GetDirectoryName(asmPath);
                baseDirForNaming = outputBaseOverride ?? string.Empty;
                if (PartDrawingExportOutputScope.UseAssemblyOutputRoot)
                {
                    string? assemblyDir = TryGetAssemblyFolderPath(asmModel);
                    if (!string.IsNullOrEmpty(assemblyDir))
                    {
                        baseDirForNaming = assemblyDir;
                        outputBaseOverride = assemblyDir;
                    }
                }
            }

            string folderName = Path.GetFileName(
                baseDirForNaming.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string outputRootName = string.IsNullOrWhiteSpace(folderName) ? "钣金" : $"{folderName}钣金";

            int totalExported = 0;
            string? clipboardError = null;
            asm2do.run(
                swApp,
                asmModel,
                (model, app) =>
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    string openedPath = NormalizePartPath(model.GetPathName());
                    if (!string.Equals(openedPath, partPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return 0;
                    }

                    checkk_factor.run(app, model);
                    fix_bends_kcheck.Run(app, model);
                    int exported = exportdwg2_body.run(model, outputRootName, outputBaseOverride);
                    if (exported > 0)
                    {
                        totalExported += exported;
                        if (!TryCopyFilePathsToClipboard(exportdwg2_body.LastExportedPaths, out clipboardError))
                        {
                            Debug.WriteLine($"复制展开 DWG 到剪贴板失败: {clipboardError}");
                        }
                    }

                    return exported;
                },
                new[] { partBaseName },
                sheetMetalPartsOnly: false,
                discardPartFileChangesOnClose: true);

            if (totalExported <= 0)
            {
                swApp.SendMsgToUser(
                    $"未导出展开 DWG（零件：{partBaseName}）。请确认已选中钣金件并查看输出窗口。");
                return;
            }

            if (!string.IsNullOrEmpty(clipboardError))
            {
                swApp.SendMsgToUser(AppendPanelBrightFaceReminder(
                    $"已导出 {totalExported} 个展开 DWG，但复制到剪贴板失败：{clipboardError}",
                    targetPart));
                return;
            }

            var names = exportdwg2_body.LastExportedPaths
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n));
            swApp.SendMsgToUser(AppendPanelBrightFaceReminder(
                $"已导出 {totalExported} 个展开 DWG 并复制到剪贴板:\n{string.Join("\n", names)}",
                targetPart));
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"选中零件导出展开到剪贴板失败：{ex.Message}");
            swApp?.SendMsgToUser($"选中零件导出展开到剪贴板失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1002, "导出展开", "导出展开 DWG 并复制到剪贴板（可在资源管理器中粘贴）", "exportdwg", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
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
                BridgeAutomationContext.NotifyUser(swApp, "请先打开一个工程图文档");
                return;
            }

            string modelPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            {
                BridgeAutomationContext.NotifyUser(swApp, "当前零件尚未保存到磁盘，请先保存后再执行「导出展开」。未保存时调用导出容易使 SolidWorks 异常退出。");
                return;
            }

            string modelDirectory = Path.GetDirectoryName(modelPath) ?? string.Empty;
            string baseDirForNaming = modelDirectory;
            string? outputBaseOverride = null;
            // 散件目录零件：展开 DWG 留在零件旁，不归集到母装配体
            if (PartDrawingExportOutputScope.UseAssemblyOutputRoot
                && !DwgOutputPaths.IsSanjianScopedPath(modelPath))
            {
                string? assemblyDir = TryGetAssemblyFolderPath(swModel);
                if (!string.IsNullOrEmpty(assemblyDir))
                {
                    baseDirForNaming = assemblyDir;
                    outputBaseOverride = assemblyDir;
                }
            }

            string folderName = Path.GetFileName(baseDirForNaming.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string outputRootName = string.IsNullOrWhiteSpace(folderName) ? "钣金" : $"{folderName}钣金";

            checkk_factor.run(swApp, swModel);
            fix_bends_kcheck.Run(swApp, swModel);
            int exportedCount = exportdwg2_body.run(swModel, outputRootName, outputBaseOverride);

            if (exportedCount <= 0)
            {
                if (PartDrawingExportOutputScope.UseAssemblyOutputRoot && outputBaseOverride == null)
                {
                    BridgeAutomationContext.NotifyUser(swApp,
                        "未绑定装配体。展开 DWG 的输出根为当前零件所在目录，但本次未成功导出任何实体（请查看输出窗口或确认钣金展开）。");
                }

                return;
            }

            string? motherAsmNote = null;
            if (PartDrawingExportOutputScope.UseAssemblyOutputRoot && outputBaseOverride == null)
            {
                motherAsmNote =
                    $"未绑定装配体（请在零件出图状态页对已保存装配体执行批量导出）。本次已导出到当前零件目录下的「{outputRootName}\\…」路径。";
            }

            if (!TryCopyFilePathsToClipboard(exportdwg2_body.LastExportedPaths, out string? clipboardError))
            {
                string msg = AppendPanelBrightFaceReminder(
                    $"已导出 {exportedCount} 个展开 DWG，但复制到剪贴板失败：{clipboardError}",
                    swModel);
                if (!string.IsNullOrEmpty(motherAsmNote))
                {
                    msg += "\n\n" + motherAsmNote;
                }

                BridgeAutomationContext.NotifyUser(swApp, msg);
                return;
            }

            var names = exportdwg2_body.LastExportedPaths
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n));
            {
                string msg = AppendPanelBrightFaceReminder(
                    $"已导出 {exportedCount} 个展开 DWG 并复制到剪贴板:\n{string.Join("\n", names)}",
                    swModel);
                if (!string.IsNullOrEmpty(motherAsmNote))
                {
                    msg += "\n\n" + motherAsmNote;
                }

                BridgeAutomationContext.NotifyUser(swApp, msg);
            }
        }
        catch (OperationCanceledException)
        {
            BridgeAutomationContext.NotifyUser(swApp, "命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图转换失败：{ex.Message}");
            BridgeAutomationContext.NotifyUser(swApp, $"工程图转换失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 工程图转 DWG 的输出根：零件出图状态流程下优先装配体目录；
    /// 否则若有「所属装配体」索引则落到装配体侧；否则为引用模型（零件）已保存路径所在目录。
    /// 散件目录下的零件始终落在零件旁，不归集到母装配体。
    /// 引用模型未保存时返回 null，沿用工程图文件所在目录。
    /// </summary>
    /// <param name="noScopedAssembly">出图状态流程下未解析到装配体时为 true，供 UI 提示用户。</param>
    /// <param name="askBeforeAssemblyCopy">
    /// 为 true 时（单张 drw2dwg / 打开工程图），若「所属装配体」解析会令 DWG 落到母装配体文件夹，
    /// 先弹窗询问是否复制到母装配体文件夹；选「保留在零件旁」则改为用零件目录。
    /// 批量流程（asm_all_drw2dwg / part_drawing_bulk_drw2dwg 等）不传此参数，不弹窗。
    /// </param>
    private static string? ResolveDrawingDwgOutputRootDirectoryOverride(
        ModelDoc2 drawingModel,
        out bool noScopedAssembly,
        bool askBeforeAssemblyCopy = false)
    {
        noScopedAssembly = false;
        string drawingPath = drawingModel?.GetPathName()?.Trim() ?? string.Empty;
        Debug.WriteLine($"ResolveDrawingDwgOutputRoot: drawingPath={drawingPath}");
        Console.WriteLine($"[DWG输出根] 工程图: {drawingPath}");

        string? refPartPath = null;
        string? refPartDir = null;
        if (drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 refDocEarly))
        {
            refPartPath = refDocEarly.GetPathName()?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(refPartPath) && File.Exists(refPartPath))
            {
                refPartDir = Path.GetDirectoryName(refPartPath);
            }
        }

        // 散件：始终用零件目录，不归集到母装配体 / 出图状态绑定装配体
        if (DwgOutputPaths.IsSanjianScopedPath(drawingPath)
            || DwgOutputPaths.IsSanjianScopedPath(refPartPath))
        {
            if (!string.IsNullOrEmpty(refPartDir))
            {
                Debug.WriteLine($"ResolveDrawingDwgOutputRoot: 散件目录，使用零件目录 {refPartDir}");
                Console.WriteLine($"[DWG输出根] 散件目录零件，使用零件目录: {refPartDir}");
                return refPartDir;
            }

            string? drawingDir = Path.GetDirectoryName(drawingPath);
            if (!string.IsNullOrEmpty(drawingDir))
            {
                Debug.WriteLine($"ResolveDrawingDwgOutputRoot: 散件目录，使用工程图目录 {drawingDir}");
                Console.WriteLine($"[DWG输出根] 散件目录零件，使用工程图目录: {drawingDir}");
                return drawingDir;
            }
        }

        if (PartDrawingExportOutputScope.UseAssemblyOutputRoot)
        {
            Debug.WriteLine("ResolveDrawingDwgOutputRoot: 尝试作用域装配体目录");
            string? assemblyOutputDir = TryGetAssemblyFolderPath(drawingModel);
            if (!string.IsNullOrEmpty(assemblyOutputDir))
            {
                Debug.WriteLine($"ResolveDrawingDwgOutputRoot: 使用作用域装配体目录 {assemblyOutputDir}");
                Console.WriteLine($"[DWG输出根] 使用作用域装配体目录: {assemblyOutputDir}");
                return assemblyOutputDir;
            }

            noScopedAssembly = true;
            Debug.WriteLine("ResolveDrawingDwgOutputRoot: 作用域装配体目录未解析到");
            Console.WriteLine("[DWG输出根] 作用域装配体目录未解析到");
        }

        if (PartAssemblyMembershipResolver.TryResolveAssemblyDirectoryForDrawing(drawingModel, out string? membershipAssemblyDir)
            && !string.IsNullOrEmpty(membershipAssemblyDir))
        {
            if (askBeforeAssemblyCopy)
            {
                bool copyToAssembly = BridgeAutomationContext.AskUserTwoButtonChoice(
                    GetSwApp(),
                    "该零件属于母装配体，DWG 将输出到母装配体文件夹。\n\n是否复制到母装配体文件夹？\n\n[是] 复制到母装配体文件夹（按所属装配体归集）\n[否] 保留在零件旁（不归集）",
                    "复制到母装配体",
                    "保留在零件旁",
                    defaultWhenSuppressed: true);
                if (!copyToAssembly)
                {
                    Console.WriteLine("[DWG输出根] 用户选择保留在零件旁，不使用母装配体目录");
                    Debug.WriteLine("ResolveDrawingDwgOutputRoot: 用户选择保留在零件旁");
                    if (!string.IsNullOrEmpty(refPartDir))
                    {
                        return refPartDir;
                    }

                    string? drawingDir = Path.GetDirectoryName(drawingPath);
                    if (!string.IsNullOrEmpty(drawingDir))
                    {
                        return drawingDir;
                    }

                    return null;
                }
            }

            Debug.WriteLine($"ResolveDrawingDwgOutputRoot: 使用所属装配体目录 {membershipAssemblyDir}");
            Console.WriteLine($"[DWG输出根] 使用所属装配体目录: {membershipAssemblyDir}");
            return membershipAssemblyDir;
        }

        if (!string.IsNullOrEmpty(refPartDir))
        {
            Debug.WriteLine($"ResolveDrawingDwgOutputRoot: 使用引用模型目录 {refPartDir}");
            Console.WriteLine($"[DWG输出根] 使用引用模型目录: {refPartDir}");
            return refPartDir;
        }

        if (refPartPath == null)
        {
            Debug.WriteLine("ResolveDrawingDwgOutputRoot: 未解析到引用模型");
            Console.WriteLine("[DWG输出根] 未解析到引用模型");
        }

        Debug.WriteLine("ResolveDrawingDwgOutputRoot: 无可用输出根覆盖，使用工程图所在目录");
        Console.WriteLine("[DWG输出根] 无可用输出根覆盖，使用工程图所在目录");
        return null;
    }

    /// <summary>在消息末尾追加面板件亮面提醒（名称含「面板」时）。</summary>
    private static string AppendPanelBrightFaceReminder(string message, ModelDoc2 partModel)
    {
        string reminder = panel_bend_dim_check.TryGetPanelBrightFaceExportReminder(partModel);
        if (string.IsNullOrEmpty(reminder))
        {
            return message;
        }

        return message + "\n\n" + reminder;
    }

    /// <summary>装配体所在目录：零件出图状态作用域内绑定的装配体 → 工作项目绑定 → <paramref name="activeDoc"/> 为已保存装配体。</summary>
    private static string? TryGetAssemblyFolderPath(ModelDoc2? activeDoc)
    {
        var candidates = new List<string>();
        AssemblyOutputContext.CollectAssemblySideCandidateBaseDirectories(activeDoc, candidates);
        foreach (string dir in candidates)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                return dir;
            }
        }

        return null;
    }

    /// <summary>多图纸工程图导出 DWG 时，弹出 sheet 选择并决定「导出」或「导出+复制到剪贴板」。</summary>
    /// <returns>null 表示取消；否则返回选中的 sheet 名称与是否复制到剪贴板。</returns>
    private static (IReadOnlyList<string> selectedSheets, bool copyToClipboard)? PromptDrawingSheetSelection(IReadOnlyList<string> sheetNames)
    {
        if (sheetNames == null || sheetNames.Count == 0)
        {
            return null;
        }

        if (sheetNames.Count == 1)
        {
            return (new[] { sheetNames[0] }, false);
        }

        using (var form = new Form())
        {
            form.Text = "选择要导出的工程图纸";
            form.Width = 420;
            form.Height = 480;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.Padding = new Padding(10);

            var listBox = new CheckedListBox
            {
                Dock = DockStyle.Fill,
                CheckOnClick = true,
                SelectionMode = SelectionMode.One
            };
            foreach (string sheetName in sheetNames)
            {
                listBox.Items.Add(sheetName, true);
            }

            var buttonPanel = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 8, 0, 0) };
            var allButton = new Button { Text = "全部", Width = 70 };
            var exportButton = new Button { Text = "导出", Width = 70, DialogResult = DialogResult.OK };
            var copyButton = new Button { Text = "复制到剪贴板", Width = 100, DialogResult = DialogResult.Yes };
            var cancelButton = new Button { Text = "取消", Width = 70, DialogResult = DialogResult.Cancel };

            allButton.Click += (s, e) =>
            {
                for (int i = 0; i < listBox.Items.Count; i++)
                {
                    listBox.SetItemChecked(i, true);
                }
            };

            int x = 0;
            allButton.Location = new Point(x, 5);
            x += allButton.Width + 8;
            exportButton.Location = new Point(x, 5);
            x += exportButton.Width + 8;
            copyButton.Location = new Point(x, 5);
            x += copyButton.Width + 8;
            cancelButton.Location = new Point(x, 5);

            buttonPanel.Controls.AddRange(new Control[] { allButton, exportButton, copyButton, cancelButton });

            form.Controls.Add(listBox);
            form.Controls.Add(buttonPanel);

            form.CancelButton = cancelButton;
            form.AcceptButton = exportButton;

            DialogResult result = form.ShowDialog();
            if (result == DialogResult.Cancel)
            {
                return null;
            }

            var selected = listBox.CheckedItems.Cast<string>().ToList();
            if (selected.Count == 0)
            {
                return null;
            }

            return (selected, result == DialogResult.Yes);
        }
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
                BridgeAutomationContext.NotifyUser(swApp, "请先打开一个工程图文档");
                return;
            }

            string filePath = swModel.GetPathName();
            if (string.IsNullOrEmpty(filePath))
            {
                BridgeAutomationContext.NotifyUser(swApp, "当前文档尚未保存，请先保存文档");
                return;
            }

            if (!filePath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase))
            {
                BridgeAutomationContext.NotifyUser(swApp, "当前文档不是工程图（SLDDRW）");
                return;
            }
        
            string? dwgRootOverride = ResolveDrawingDwgOutputRootDirectoryOverride(swModel, out bool noScopedAssembly, askBeforeAssemblyCopy: true);

            var drawingDoc = (DrawingDoc)swModel;
            object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
            var sheetList = new List<string>();
            if (sheetNames != null)
            {
                foreach (object sheetObj in sheetNames)
                {
                    string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(sheetName))
                    {
                        sheetList.Add(sheetName);
                    }
                }
            }

            var selection = PromptDrawingSheetSelection(sheetList);
            if (!selection.HasValue)
            {
                return;
            }

            string exportedDwgPath = drw2dwg.run(swModel, swApp, dwgRootOverride, selection.Value.selectedSheets);
            if (!string.IsNullOrEmpty(exportedDwgPath) && File.Exists(exportedDwgPath))
            {
                Console.WriteLine($"已导出 DWG:\n{exportedDwgPath}");
                UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);

                if (selection.Value.copyToClipboard && drw2dwg.LastExportedPrimaryPaths.Count > 0)
                {
                    if (!TryCopyFilePathsToClipboard(drw2dwg.LastExportedPrimaryPaths, out string? clipboardError))
                    {
                        BridgeAutomationContext.NotifyUser(swApp, $"已导出 DWG，但复制到剪贴板失败：{clipboardError}");
                        return;
                    }

                    var names = drw2dwg.LastExportedPrimaryPaths
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrEmpty(n));
                    BridgeAutomationContext.NotifyUser(swApp, $"已导出 {drw2dwg.LastExportedPrimaryPaths.Count} 个 DWG 并复制到剪贴板:\n{string.Join("\n", names)}");
                    return;
                }

                if (PartDrawingExportOutputScope.UseAssemblyOutputRoot && noScopedAssembly)
                {
                    BridgeAutomationContext.NotifyUser(swApp,
                        "未绑定装配体（请在零件出图状态页对已保存装配体执行导出）。DWG 已导出到引用模型所在目录下的「钣金」相关子目录中。\n"
                        + exportedDwgPath);
                }
            }
            else if (drw2dwg.TryFindExistingDwgFile(swModel, out string existingDwgPath, dwgRootOverride)
                     && !string.IsNullOrEmpty(existingDwgPath)
                     && File.Exists(existingDwgPath))
            {
                UpdatePartDrawnStatusFromDrawing(swModel, dwgRootOverride);
                if (PartDrawingExportOutputScope.UseAssemblyOutputRoot && noScopedAssembly)
                {
                    BridgeAutomationContext.NotifyUser(swApp,
                        "未绑定装配体。已使用引用模型所在目录下的已有 DWG。\n"
                        + existingDwgPath);
                }
                else
                {
                    BridgeAutomationContext.NotifyUser(swApp, $"使用已有 DWG:\n{existingDwgPath}");
                }
            }
            else
            {
                BridgeAutomationContext.NotifyUser(swApp, "导出 DWG 失败");
            }
        }
        catch (OperationCanceledException)
        {
            BridgeAutomationContext.NotifyUser(swApp, "命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"工程图转 DWG 失败：{ex.Message}");
            BridgeAutomationContext.NotifyUser(swApp, $"工程图转 DWG 失败：{ex.Message}");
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
                BridgeAutomationContext.NotifyUser(swApp, "请先打开一个零件文档");
                return;
            }

            string partPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
            {
                BridgeAutomationContext.NotifyUser(swApp, "当前零件尚未保存到磁盘，请先保存后再创建工程图。");
                return;
            }

            // 添加名称到自定义信息
            add_name2info.run(swModel);

            // 创建新工程图（K 检查与修正折弯 K 在 New_drw.run 内，无论工程图是否已存在均会执行）
            New_drw.run(swApp, swModel);
            PartDrawingStatusSync.AfterHasSlddrwCreated(partPath);
            PartDrawingStatusSync.AfterDrawingCheckIssue(partPath, New_drw.LastCheckErrorForStatus);
            
            Debug.WriteLine("工程图已创建");
        }
        catch (OperationCanceledException)
        {
            BridgeAutomationContext.NotifyUser(swApp, "命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"创建工程图失败：{ex.Message}");
            BridgeAutomationContext.NotifyUser(swApp, $"创建工程图失败：{ex.Message}");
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

            string partPath = swModel.GetPathName()?.Trim() ?? string.Empty;
      
            
            // 创建新工程图
            New_drw_cnc.run(swApp, swModel);
            if (!string.IsNullOrWhiteSpace(partPath))
            {
                PartDrawingStatusSync.AfterHasSlddrwCreated(partPath);
            }
            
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
    


       
    [SolidWorksAddinStudy.Command(1006, "打开 DWG工程图", "打开 DWG工程图", "opendwg", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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
            string? dwgRootForOpen = ResolveDrawingDwgOutputRootDirectoryOverride(swModel, out _, askBeforeAssemblyCopy: true);
            tools.opendwg.run(swModel, swApp, dwgRootForOpen);
            UpdatePartDrawnStatusFromDrawing(swModel, dwgRootForOpen);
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
    [SolidWorksAddinStudy.Command(2038, "打开DWG保存位置", "在资源管理器中打开当前工程图 DWG 的保存目录并定位文件（未导出时打开预期目录）", "open_dwg_folder_menu", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
    private void OpenDwgFolder()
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
                swApp.SendMsgToUser("请先打开一个工程图文档");
                return;
            }

            string drwPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(drwPath) || !drwPath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase))
            {
                swApp.SendMsgToUser("请先保存当前工程图，再打开 DWG 保存位置");
                return;
            }

            // 与单张 drw2dwg / opendwg 相同的输出根解析（含所属装配体归集询问），保证打开的就是 DWG 实际落盘目录
            string? dwgRootOverride = ResolveDrawingDwgOutputRootDirectoryOverride(swModel, out _, askBeforeAssemblyCopy: true);

            if (drw2dwg.TryFindAllExistingDwgFiles(swModel, out IReadOnlyList<string> dwgPaths, dwgRootOverride)
                && dwgPaths.Count > 0)
            {
                OpenExplorerSelectingPath(dwgPaths[0]);
                return;
            }

            // 尚未导出：打开按当前规则的预期输出目录
            string? expectedDir = null;
            if (drw2dwg.TryGetReferencedDocument(swModel, out ModelDoc2 refDoc))
            {
                string expectedDwgPath = DwgOutputPaths.GetDrawingDwgFilePath(drwPath, refDoc, dwgRootOverride);
                if (!string.IsNullOrEmpty(expectedDwgPath))
                {
                    expectedDir = Path.GetDirectoryName(expectedDwgPath);
                }
            }

            if (string.IsNullOrEmpty(expectedDir))
            {
                expectedDir = Path.GetDirectoryName(drwPath);
            }

            if (string.IsNullOrEmpty(expectedDir) || !Directory.Exists(expectedDir))
            {
                swApp.SendMsgToUser($"尚未导出 DWG，且预期保存目录不存在：\n{expectedDir ?? "(无法解析)"}");
                return;
            }

            OpenExplorerSelectingPath(expectedDir);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开 DWG 保存位置失败：{ex.Message}");
            swApp?.SendMsgToUser($"打开 DWG 保存位置失败：{ex.Message}");
        }
    }

    /// <summary>资源管理器打开路径：文件则定位到该文件，目录则直接打开。</summary>
    private void OpenExplorerSelectingPath(string path)
    {
        bool isFile = File.Exists(path);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = isFile ? $"/select,\"{path}\"" : $"\"{path}\"",
            UseShellExecute = true
        });
    }
    [SolidWorksAddinStudy.Command(1008, "新建装配体工程图", "为当前装配体创建工程图并添加视图和 BOM 表；选中子装配体时对该子装配体出图", "asmnewdrw", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

    [SolidWorksAddinStudy.Command(1054, "生成焊接图", "新建焊接图：总装配体+顶层BOM，各一级子装配体+各自顶层BOM（不展开二级）", "asm_weld_drw", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmWeldDrw()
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

            Asm_weld_drw.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"焊接图创建失败：{ex.Message}");
            swApp?.SendMsgToUser($"焊接图创建失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1059, "标注配合", "选中配合则采集所选；无选中则采集根装配体全部配合。面→WL 拓扑，边/点→零件坐标系点云；可在其它装配体按拓扑/点云复用", "register_mate_annotation", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void RegisterMateAnnotationCommand()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = swApp.ActiveDoc as ModelDoc2;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            AssemblyMateAnnotationSnapshot? snapshot = MateAnnotationRecorder.RegisterSelectedMates(
                swApp,
                swModel,
                out string? errorMessage);
            if (snapshot == null)
            {
                swApp.SendMsgToUser(errorMessage ?? "标注配合失败");
                return;
            }

            MateAnnotationPublisher.MergeAndWrite(
                snapshot,
                MateAnnotationTemplateScope.CurrentTemplateId);
            string summary = MateAnnotationRecorder.FormatSummary(snapshot);
            string json = MateAnnotationRecorder.ToJson(snapshot);
            Debug.WriteLine(summary);
            Debug.WriteLine(json);
            Console.WriteLine(summary);
            Console.WriteLine(json);
            swApp.SendMsgToUser(summary);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"标注配合失败：{ex.Message}");
            swApp?.SendMsgToUser($"标注配合失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1062, "重建配合", "按配合模板在当前装配体重建：零件优先功能构件，其次名称去英文数字核心；面用 WL 拓扑，边/点用点云定位后 AddMate", "restore_mate_annotations", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void RestoreMateAnnotationsCommand()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = swApp.ActiveDoc as ModelDoc2;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            string asmPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(asmPath))
            {
                swApp.SendMsgToUser("装配体尚未保存，请先保存后再重建配合");
                return;
            }

            string? templateId = MateAnnotationTemplateScope.CurrentTemplateId;
            if (!MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot)
                && !MateAnnotationPublisher.TryReadSelected(out snapshot))
            {
                swApp.SendMsgToUser("未找到配合方式模板，请先在源装配体中执行「标注配合」或新建模板");
                return;
            }

            MateRestoreSummary restoreSummary = MateAnnotationRestorer.RestoreForAssembly(
                swApp,
                swModel,
                snapshot,
                mateNamesFilter: MateAnnotationTemplateScope.CurrentMateNamesFilter,
                out string? restoreError);

            string text = MateAnnotationRestorer.FormatSummary(restoreSummary);
            string sourcePath = snapshot.AssemblyPath?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(sourcePath)
                && !string.Equals(sourcePath, asmPath, StringComparison.OrdinalIgnoreCase))
            {
                string prefix =
                    $"配合模板：{snapshot.TemplateName}\r\n" +
                    $"模板来源：{snapshot.AssemblyName}\r\n" +
                    $"当前目标装配：{System.IO.Path.GetFileNameWithoutExtension(asmPath)}\r\n\r\n";
                text = prefix + text;
            }
            else if (!string.IsNullOrWhiteSpace(snapshot.TemplateName))
            {
                text = $"配合模板：{snapshot.TemplateName}\r\n\r\n" + text;
            }

            Debug.WriteLine(text);
            Console.WriteLine(text);

            if (!string.IsNullOrWhiteSpace(restoreError) && restoreSummary.Attempted == 0)
            {
                BridgeAutomationContext.NotifyUser(swApp, restoreError);
                return;
            }

            // 成功不弹 SW 模态框（配合模板页由 TS 气泡提示）。失败仍提示。
            if (restoreSummary.Failed > 0)
            {
                BridgeAutomationContext.NotifyUser(swApp, text);
            }
        }
        catch (OperationCanceledException)
        {
            BridgeAutomationContext.NotifyUser(swApp, "命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"重建配合失败：{ex.Message}");
            BridgeAutomationContext.NotifyUser(swApp, $"重建配合失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1056, "获取选中配合信息", "装配体中选中零件或子装配体：采集相关 Mate 配合（类型、距离/角度、对齐、实体、报错等）并输出 JSON", "get_selected_mate_info", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void GetSelectedAssemblyInfoCommand()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = swApp.ActiveDoc as ModelDoc2;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开装配体文档");
                return;
            }

            AssemblyMateRecord? record = GetSelectedAssemblyInfo.Collect(swModel, out string? errorMessage);
            if (record == null)
            {
                swApp.SendMsgToUser(errorMessage ?? "获取配合信息失败");
                return;
            }

            string json = GetSelectedAssemblyInfo.ToJson(record);
            string summary = GetSelectedAssemblyInfo.FormatSummary(record);
            Debug.WriteLine(summary);
            Debug.WriteLine(json);
            Console.WriteLine(summary);
            Console.WriteLine(json);
            swApp.SendMsgToUser(summary);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"获取选中配合信息失败：{ex.Message}");
            swApp?.SendMsgToUser($"获取选中配合信息失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1055, "记录装配体拓扑", "采集装配体内零件名称与各零件 WL 拓扑面，写入拓扑库", "record_assembly_topology", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void RecordAssemblyTopology()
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

            TopologyLabeler.Initialize();
            AssemblyTopologyRecord? record = TopologyLabeler.RecordAssemblyTopology(
                swApp,
                swModel,
                wlIterations: 1,
                persistToDatabase: true);

            if (record == null)
            {
                swApp.SendMsgToUser("装配体拓扑记录失败：请确认装配体已保存且含有已加载的零件");
                return;
            }

            string partList = record.PartNames.Count > 0
                ? string.Join("、", record.PartNames.Take(8))
                : "（无）";
            if (record.PartNames.Count > 8)
            {
                partList += $" 等共 {record.PartNames.Count} 个";
            }

            string msg =
                $"已记录装配体「{record.AssemblyName}」：{record.PartNames.Count} 个零件，{record.TotalFaceCount} 个 WL 面。" +
                System.Environment.NewLine +
                $"零件：{partList}";
            Debug.WriteLine(msg);
            swApp.SendMsgToUser(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"记录装配体拓扑失败：{ex.Message}");
            swApp?.SendMsgToUser($"记录装配体拓扑失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1080, "零件出图状态", "打开零件出图状态窗口（筛选 / 刷新 / 选中 / 标记 / SLDDRW）", "part_drawing_status", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false)]
    private void ShowPartDrawingStatusWindow()
    {
        try
        {
            PartDrawingStatusForm.ShowOrActivate();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开零件出图状态失败：{ex.Message}");
            swApp?.SendMsgToUser($"打开零件出图状态失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1081, "插件工具", "打开插件工具命令列表（筛选 / 执行）", "open_plugin_tools", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false)]
    private void ShowPluginToolsWindow()
    {
        try
        {
            PluginCommandsForm.ShowOrActivate();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开插件工具失败：{ex.Message}");
            swApp?.SendMsgToUser($"打开插件工具失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1009, "装配体批量检查展开", "与零件出图状态同源：刷新 BOM 并按 body 板厚做 K 因子检查，错误写入「错误」列", "asm2check", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);

            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser(
                    string.IsNullOrEmpty(resolveErr)
                        ? "请先打开一个装配体文档"
                        : resolveErr);
                return;
            }

            swApp.CommandInProgress = true;
            try
            {
                Console.WriteLine("\n=== 装配体批量检查展开（与「刷新零件出图状态」同源，K 因子错误见 assistant 表格「错误」列）===");
                PartDrawingRefreshOutcome outcome = PartDrawingStatusService.RefreshFromAssemblyModel(
                    swApp,
                    swModel,
                    runKFactorBatchCheck: true);
                if (!outcome.Ok)
                {
                    swApp.SendMsgToUser(outcome.ErrorMessage ?? "刷新零件出图状态失败");
                    return;
                }

                int rowCount = outcome.Parts?.Count ?? 0;
                int errRows = outcome.Parts?.Count(p => !string.IsNullOrWhiteSpace(p?.CheckError)) ?? 0;
                string tail = string.IsNullOrEmpty(outcome.WorkflowSummary) ? "" : $" {outcome.WorkflowSummary}";
                swApp.SendMsgToUser(
                    errRows > 0
                        ? $"已刷新 {rowCount} 条零件出图状态；其中 {errRows} 行存在 K 因子检查错误（见「零件出图状态」错误列与输出窗口）。{tail}"
                        : $"已刷新 {rowCount} 条零件出图状态；K 因子检查未发现错误。{tail}");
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

    private sealed class AssemblyFixBendsResult
    {
        public int PartsTouched { get; set; }
        public int SheetMetalUpdated { get; set; }
        public int BendsUpdated { get; set; }
        public int ErrorParts { get; set; }
    }

    /// <summary>装配体钣金件批量修正折弯 K（与 <see cref="Asm2FixBends"/> / asm2fix_bends 同源）。</summary>
    private AssemblyFixBendsResult RunAssemblyFixBendsCore(ModelDoc2 swModel)
    {
        var result = new AssemblyFixBendsResult();
        if (swApp == null)
        {
            return result;
        }

        Console.WriteLine("\n=== 装配体批量修正折弯K（按 body 板厚，写回各零件）===");
        asm2do.run(
            swApp,
            swModel,
            (model, app) =>
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                fix_bends_kcheck.FixStats stats = fix_bends_kcheck.Run(app, model);
                if (stats.SheetMetalFeaturesUpdated > 0 || stats.BendsUpdated > 0)
                {
                    result.PartsTouched++;
                }

                if (stats.Errors > 0)
                {
                    result.ErrorParts++;
                }

                result.SheetMetalUpdated += stats.SheetMetalFeaturesUpdated;
                result.BendsUpdated += stats.BendsUpdated;
                return stats.SheetMetalFeaturesUpdated + stats.BendsUpdated;
            },
            sheetMetalPartsOnly: true,
            discardPartFileChangesOnClose: false);

        return result;
    }

    [SolidWorksAddinStudy.Command(1046, "装配体批量修正折弯K", "与零件「修正折弯K」同源：按 body 板厚修正钣金默认与各折弯，写回各零件", "asm2fix_bends", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void Asm2FixBends()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null)
            {
                swApp.SendMsgToUser(
                    string.IsNullOrEmpty(resolveErr)
                        ? "请先打开装配体文档"
                        : resolveErr);
                return;
            }

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                swApp.SendMsgToUser("请先保存装配体后再批量修正折弯。");
                return;
            }

            swApp.CommandInProgress = true;
            try
            {
                AssemblyFixBendsResult fixResult = RunAssemblyFixBendsCore(swModel);
                swApp.SendMsgToUser(
                    fixResult.ErrorParts > 0
                        ? $"批量修正完成：处理 {fixResult.PartsTouched} 个零件，钣金默认 {fixResult.SheetMetalUpdated}、折弯 {fixResult.BendsUpdated}；{fixResult.ErrorParts} 个零件存在失败项（见输出窗口）。"
                        : $"批量修正完成：处理 {fixResult.PartsTouched} 个零件，钣金默认 {fixResult.SheetMetalUpdated}、折弯 {fixResult.BendsUpdated}。");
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
            Debug.WriteLine($"装配体批量修正折弯K失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体批量修正折弯K失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1067, "装配体批量新建工程图", "对 BOM 中每个钣金件执行 newdrw（含已有 SLDDRW；同工具栏 1004）", "asm2newdrw", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void Asm2NewDrw()
    {
        bool planStarted = false;
        // 批量中的逐件报错（抑制弹窗收集 + 中止原因），结束后统一弹窗汇总
        var batchIssues = new List<(string Part, string Issue)>();
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null)
            {
                swApp.SendMsgToUser(
                    string.IsNullOrEmpty(resolveErr)
                        ? "请先打开装配体文档"
                        : resolveErr);
                return;
            }

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                swApp.SendMsgToUser("请先保存装配体后再批量新建工程图。");
                return;
            }

            // 先通知 TS 打开进度弹窗，再写入 plan 进度（与刷新模型同源）
            SwToolbarEnqueueClient.TryEnqueue("asm2newdrw");
            if (!RefreshPlanProgressStore.TryStart(assemblyPath, new List<string>()))
            {
                swApp.SendMsgToUser("已有进度任务正在运行，请稍后再试批量 newdrw。");
                return;
            }

            planStarted = true;
            RefreshPlanProgressStore.SetDynamicStageRunning("筛选钣金队列", "从 BOM 缓存筛选钣金件");

            Console.WriteLine("\n=== 装配体批量新建工程图（钣金件 newdrw）===");
            PerfTimingLog.BeginSession("asm2newdrw", assemblyPath);
            var batchSw = Stopwatch.StartNew();
            string[]? processed;
            // 批量期间抑制所有提示弹窗（含各检查库与 New_drw 内部提示），逐件报错收集到 batchIssues，
            // 避免逐件弹窗打断批量；结束后统一弹窗汇总
            using (BridgeAutomationContext.EnterSuppressUserDialogs())
            {
                processed = asm2do.run(
                    swApp,
                    swModel,
                    (model, app) =>
                    {
                        CommandCancelManager.ThrowIfCancellationRequested();
                        string partPath = model.GetPathName()?.Trim() ?? string.Empty;
                        string stageKey = asm2do.CurrentProgressStageKey
                            ?? $"newdrw：{(string.IsNullOrWhiteSpace(partPath) ? (model.GetTitle() ?? "零件") : Path.GetFileNameWithoutExtension(partPath))}";

                        // 每次批量 newdrw 都打开零件并刷新一次，即使同名工程图已经存在；
                        // 已有图的分支只同步属性/各 sheet 信息表，不重建视图。
                        // 细分耗时由 New_drw.run 写入本 stageKey（KCheck/CreateProbeViews/BendDim/SaveAs 等）
                        var prepSw = Stopwatch.StartNew();
                        add_name2info.run(model);
                        prepSw.Stop();
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            stageKey, "AddName2Info", "", prepSw.ElapsedMilliseconds);

                        New_drw.run(app ?? swApp, model, assemblyPath);

                        var closeDrwSw = Stopwatch.StartNew();
                        CloseOpenDrawingForPart(app ?? swApp, partPath);
                        closeDrwSw.Stop();
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            stageKey, "CloseDrawing", "", closeDrwSw.ElapsedMilliseconds);

                        string? checkErr = New_drw.LastCheckErrorForStatus;
                        string? abortReason = New_drw.LastAbortReason;
                        string? drwPath = PartDrawingDimensionRecorder.FindExistingDrawingPath(partPath, assemblyPath)
                            ?? Path.ChangeExtension(partPath, ".slddrw");
                        // 无论工程图是否落盘，都刷新一次有/无 SLDDRW 状态。
                        PartDrawingStatusSync.AfterHasSlddrwCreated(partPath, assemblyPath);
                        // 中止原因也写入零件列表「错误」列，便于定位对应零件
                        PartDrawingStatusSync.AfterDrawingCheckIssue(
                            partPath,
                            string.IsNullOrWhiteSpace(checkErr) && !string.IsNullOrWhiteSpace(abortReason)
                                ? "已中止：" + abortReason!.Trim()
                                : checkErr,
                            assemblyPath);
                        CollectNewDrwBatchIssues(batchIssues, partPath, model);
                        return !string.IsNullOrEmpty(drwPath) && File.Exists(drwPath) ? 1 : 0;
                    },
                    sheetMetalPartsOnly: true,
                    discardPartFileChangesOnClose: false,
                    skipPartsWithExistingDrawing: false,
                    progressStagePrefix: "newdrw：",
                    shouldSkipBeforeOpen: null);
            }
            batchSw.Stop();
            PerfTimingLog.EndSession("asm2newdrw", batchSw.ElapsedMilliseconds);

            int count = processed?.Length ?? 0;
            int issuePartCount = CountNewDrwBatchIssueParts(batchIssues);
            string doneMsg = issuePartCount > 0
                ? $"批量新建工程图完成：共处理 {count} 个钣金件，其中 {issuePartCount} 个零件存在报错"
                : $"批量新建工程图完成：共处理 {count} 个钣金件";
            RefreshPlanProgressStore.Finish(true, doneMsg);
            planStarted = false;
            BridgeAutomationContext.NotifyUser(
                swApp,
                BuildNewDrwBatchFinalMessage(doneMsg, batchIssues, "（详见输出窗口与进度弹窗）"));
        }
        catch (OperationCanceledException)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, "命令已中止");
                planStarted = false;
            }

            BridgeAutomationContext.NotifyUser(
                swApp,
                batchIssues.Count > 0
                    ? $"批量 newdrw 已中止；中止前已有 {CountNewDrwBatchIssueParts(batchIssues)} 个零件存在报错，可在出图状态「零件列表」查看对应报错。"
                    : "命令已中止");
        }
        catch (Exception ex)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, ex.Message);
                planStarted = false;
            }

            Debug.WriteLine($"装配体批量新建工程图失败：{ex.Message}");
            BridgeAutomationContext.NotifyUser(
                swApp,
                batchIssues.Count > 0
                    ? $"装配体批量新建工程图失败：{ex.Message}\n中止前已有 {CountNewDrwBatchIssueParts(batchIssues)} 个零件存在报错，可在出图状态「零件列表」查看对应报错。"
                    : $"装配体批量新建工程图失败：{ex.Message}");
        }
        finally
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, "批量 newdrw 异常结束");
            }
        }
    }

    /// <summary>
    /// 批量 newdrw：把当前零件在抑制弹窗期间收集到的提示与中止原因归档到 <paramref name="batchIssues"/>，
    /// 供结束时统一弹窗汇总（不再逐件弹窗打断批量）。
    /// </summary>
    private static void CollectNewDrwBatchIssues(
        List<(string Part, string Issue)> batchIssues,
        string partPath,
        ModelDoc2 model)
    {
        string partName = Path.GetFileNameWithoutExtension(partPath)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(partName))
        {
            partName = model?.GetTitle()?.Trim() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(partName))
        {
            partName = "未知零件";
        }

        string? abortReason = New_drw.LastAbortReason?.Trim();
        foreach (string raw in BridgeAutomationContext.TakePendingUserMessages())
        {
            string message = NormalizeNewDrwBatchIssueMessage(raw);
            if (message.Length == 0)
            {
                continue;
            }

            // 中止提示（尺寸变更遗留等）已由「已中止：…」完整承载，跳过避免重复
            if (!string.IsNullOrEmpty(abortReason)
                && (abortReason.IndexOf(message, StringComparison.Ordinal) >= 0
                    || message.IndexOf(abortReason, StringComparison.Ordinal) >= 0))
            {
                continue;
            }

            batchIssues.Add((partName, message));
        }

        if (!string.IsNullOrWhiteSpace(abortReason))
        {
            batchIssues.Add((partName, "已中止：" + abortReason));
        }
    }

    /// <summary>去掉抑制弹窗时自动附加的「桥接抑制弹窗：…」说明后缀，批量汇总只保留原始提示。</summary>
    private static string NormalizeNewDrwBatchIssueMessage(string message)
    {
        string text = (message ?? string.Empty).Replace("\r", string.Empty).Trim();
        int marker = text.IndexOf("\n（桥接抑制弹窗：", StringComparison.Ordinal);
        if (marker >= 0)
        {
            text = text.Substring(0, marker).TrimEnd();
        }

        return text;
    }

    private static int CountNewDrwBatchIssueParts(List<(string Part, string Issue)> batchIssues)
    {
        var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string part, _) in batchIssues)
        {
            parts.Add(part);
        }

        return parts.Count;
    }

    /// <summary>批量 newdrw 结束提示：无报错沿用原完成文案；有报错按零件列出（截断）并提示到零件列表查看。</summary>
    private static string BuildNewDrwBatchFinalMessage(
        string doneMsg,
        List<(string Part, string Issue)> batchIssues,
        string noIssueSuffix)
    {
        if (batchIssues.Count == 0)
        {
            return $"{doneMsg}{noIssueSuffix}";
        }

        const int maxPartLines = 15;
        const int maxIssueChars = 160;
        var issuesByPart = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var orderedParts = new List<string>();
        foreach ((string part, string issue) in batchIssues)
        {
            if (!issuesByPart.TryGetValue(part, out List<string> list))
            {
                list = new List<string>();
                issuesByPart[part] = list;
                orderedParts.Add(part);
            }

            string normalized = issue.Length > maxIssueChars
                ? issue.Substring(0, maxIssueChars) + "…"
                : issue;
            if (!list.Contains(normalized))
            {
                list.Add(normalized);
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine(doneMsg + "：");
        int shown = Math.Min(orderedParts.Count, maxPartLines);
        for (int i = 0; i < shown; i++)
        {
            string part = orderedParts[i];
            sb.AppendLine($"· {part}：{string.Join("；", issuesByPart[part])}");
        }

        if (orderedParts.Count > shown)
        {
            sb.AppendLine($"· ……等共 {orderedParts.Count} 个零件存在报错");
        }

        sb.Append("可在出图状态「零件列表」查看对应零件的报错。");
        return sb.ToString();
    }

    /// <summary>批量 newdrw 后关闭仍打开的同名 SLDDRW，便于 asm2do 继续关闭零件。</summary>
    private static void CloseOpenDrawingForPart(SldWorks swApp, string partPath)
    {
        if (swApp == null || string.IsNullOrWhiteSpace(partPath))
        {
            return;
        }

        try
        {
            var active = (ModelDoc2)swApp.ActiveDoc;
            if (active != null && active.GetType() == (int)swDocumentTypes_e.swDocDRAWING)
            {
                swApp.CloseDoc(active.GetTitle());
                return;
            }

            string drwPath = Path.ChangeExtension(partPath, ".slddrw");
            if (string.IsNullOrEmpty(drwPath))
            {
                return;
            }

            ModelDoc2? drwDoc = swApp.GetOpenDocumentByName(drwPath) as ModelDoc2;
            if (drwDoc == null)
            {
                drwDoc = swApp.GetOpenDocumentByName(Path.GetFileName(drwPath)) as ModelDoc2;
            }

            if (drwDoc != null)
            {
                swApp.CloseDoc(drwDoc.GetTitle());
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CloseOpenDrawingForPart: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1065, "批量设材质SUS201", "将装配体 BOM 清单中全部子零件的材质设为 sus201", "asm_set_material_sus201", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmSetAllPartMaterialSus201()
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

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                swApp.SendMsgToUser("请先保存装配体后再批量设置材质。");
                return;
            }

            _cachedSus201MaterialDatabase = null;
            int partsUpdated = 0;
            int partsSkipped = 0;
            int partsFailed = 0;

            swApp.CommandInProgress = true;
            try
            {
                Console.WriteLine("\n=== 装配体批量设材质 sus201（写回各零件）===");
                asm2do.run(
                    swApp,
                    swModel,
                    (model, app) =>
                    {
                        CommandCancelManager.ThrowIfCancellationRequested();
                        if (IsPartMaterialAlreadySus201(model))
                        {
                            partsSkipped++;
                            return 0;
                        }

                        if (!TrySetPartMaterialToSus201(app ?? swApp, model, out string? errorMessage))
                        {
                            partsFailed++;
                            string partLabel = model.GetTitle() ?? Path.GetFileNameWithoutExtension(model.GetPathName() ?? "");
                            Console.WriteLine($"设置材质失败: {partLabel} — {errorMessage ?? "未知错误"}");
                            return 0;
                        }

                        int saveErrors = 0;
                        int saveWarnings = 0;
                        model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref saveErrors, ref saveWarnings);
                        if (saveErrors != 0)
                        {
                            partsFailed++;
                            string partLabel = model.GetTitle() ?? Path.GetFileNameWithoutExtension(model.GetPathName() ?? "");
                            Console.WriteLine($"保存零件失败: {partLabel}，errors={saveErrors}, warnings={saveWarnings}");
                            return 0;
                        }

                        partsUpdated++;
                        return 1;
                    },
                    discardPartFileChangesOnClose: false);

                swApp.SendMsgToUser(
                    partsFailed > 0
                        ? $"批量设材质完成：已更新 {partsUpdated} 个零件，跳过 {partsSkipped} 个（已是 sus201），{partsFailed} 个失败（见输出窗口）。"
                        : $"批量设材质完成：已更新 {partsUpdated} 个零件，跳过 {partsSkipped} 个（已是 sus201）。");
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
            Debug.WriteLine($"装配体批量设材质 sus201 失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体批量设材质 sus201 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1066, "打包装配体", "Pack and Go：包括工程图，展平到最少文件夹", "asm_pack_and_go", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmPackAndGo()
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

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                swApp.SendMsgToUser("请先保存装配体后再打包。");
                return;
            }

            string defaultFolder = Path.GetDirectoryName(assemblyPath) ?? string.Empty;
            string selectedFolder = defaultFolder;
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择 Pack and Go 目标文件夹";
                dialog.ShowNewFolderButton = true;
                if (!string.IsNullOrWhiteSpace(defaultFolder) && Directory.Exists(defaultFolder))
                {
                    dialog.SelectedPath = defaultFolder;
                }

                if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    return;
                }

                selectedFolder = dialog.SelectedPath;
            }

            if (!AssemblyPackAndGoService.TryPack(
                    swApp,
                    swModel,
                    selectedFolder,
                    out int fileCount,
                    out string resolvedDestination,
                    out string packErr))
            {
                swApp.SendMsgToUser($"打包装配体失败：{packErr}");
                return;
            }

            string msg = $"已打包 {fileCount} 个文件到：{resolvedDestination}";
            Console.WriteLine(msg);
            swApp.SendMsgToUser(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打包装配体失败：{ex.Message}");
            swApp?.SendMsgToUser($"打包装配体失败：{ex.Message}");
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

    [SolidWorksAddinStudy.Command(1041, "测试GetPartBox", "当前零件：弹窗显示 GetPartBox(true/false)、PartDimensionHelper 与各实体 GetBodyBox（毫米）；同时写入调试/控制台", "debug_get_part_box", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private void DebugGetPartBox()
    {
        var sb = new StringBuilder(1024);

        void Append(string s)
        {
            sb.AppendLine(s);
            Debug.WriteLine(s);
            Console.WriteLine(s);
        }

        static string FmtMmFromUserBox(double[] box, double scaleToMm)
        {
            if (box == null || box.Length < 6)
            {
                return "(无效)";
            }

            double dx = Math.Abs(box[3] - box[0]) * scaleToMm;
            double dy = Math.Abs(box[4] - box[1]) * scaleToMm;
            double dz = Math.Abs(box[5] - box[2]) * scaleToMm;
            return $"dx={dx:F3} dy={dy:F3} dz={dz:F3} mm | min=({box[0]:G9},{box[1]:G9},{box[2]:G9}) max=({box[3]:G9},{box[4]:G9},{box[5]:G9})";
        }

        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                swApp.SendMsgToUser("请先打开一个零件（.sldprt）再运行本命令。");
                return;
            }

            var part = (PartDoc)swModel;
            string title = swModel.GetTitle() ?? "";
            string path = swModel.GetPathName() ?? "";
            string cfg = "";
            try
            {
                cfg = swModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
            }
            catch
            {
                cfg = "";
            }

            Append("========== GetPartBox / GetBodyBox ==========");
            Append($"文档: {title}");
            Append($"路径: {path}");
            Append($"活动配置: {cfg}");
            Append("");

            object boxUserObj = part.GetPartBox(true);
            double[] boxUser = boxUserObj as double[];
            Append("GetPartBox(true)，×1000→mm:");
            Append("  " + FmtMmFromUserBox(boxUser ?? Array.Empty<double>(), 1000.0));

            object boxSysObj = part.GetPartBox(false);
            double[] boxSys = boxSysObj as double[];
            Append("GetPartBox(false)，轴向跨度（系统/模型单位，多为 mm 时勿再×1000）:");
            Append("  " + FmtMmFromUserBox(boxSys ?? Array.Empty<double>(), 1.0));
            Append("");

            var pd = PartDimensionHelper.GetPartDimensions(part);
            Append($"PartDimensionHelper（mm，实体并集优先）: L={pd.length}  W={pd.width}  H={pd.height}");
            Append("");

            object bodiesObj = part.GetBodies2((int)swBodyType_e.swSolidBody, false);
            object[] bodies = bodiesObj as object[] ?? Array.Empty<object>();
            Append($"实体数: {bodies.Length}");
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i] is not Body2 body)
                {
                    Append($"  [{i}] (非 Body2)");
                    continue;
                }

                try
                {
                    object bbObj = body.GetBodyBox();
                    double[] bb = bbObj as double[];
                    Append($"  [{i}] GetBodyBox:");
                    Append("      " + FmtMmFromUserBox(bb ?? Array.Empty<double>(), 1000.0));
                }
                catch (Exception ex)
                {
                    Append($"  [{i}] GetBodyBox 异常: {ex.Message}");
                }
            }

            Append("");
            Append("========== 结束 ==========");

            MessageBox.Show(
                sb.ToString(),
                "GetPartBox 测试",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"测试GetPartBox 失败：{ex.Message}");
            Console.WriteLine($"测试GetPartBox 失败：{ex.Message}");
            swApp?.SendMsgToUser($"测试GetPartBox 失败：{ex.Message}");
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

    [SolidWorksAddinStudy.Command(1033, "面上最短边线段", "选中面：取直线边≥20mm 中最短两边，沿边绘约10mm线段（边更短则全长）", "face_shortest_edge_rects", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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


    [SolidWorksAddinStudy.Command(1069, "选中边inter/outer", "选中边：以面积较大相邻面的 Loop2.IsOuter 判断 outer 或 inter", "get_selected_edge_bend_role", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void GetSelectedEdgeBendRoleCommand()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = swApp.ActiveDoc as ModelDoc2;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开零件或装配体文档");
                return;
            }

            int docType = swModel.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("本命令仅在零件或装配体窗口中可用");
                return;
            }

            if (!SelectedEdgeBendRoleReader.TryAnalyzeFromSelection(swModel, out var report, out var error))
            {
                swApp.SendMsgToUser(error ?? "无法分析选中边");
                return;
            }

            foreach (string line in report.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                Debug.WriteLine(line);
                Console.WriteLine(line);
            }

            swApp.SendMsgToUser(report);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"选中边 inter/outer 失败：{ex.Message}");
            swApp?.SendMsgToUser($"选中边 inter/outer 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1068, "选中面法向", "读取当前选择集中各面的法向、主方向轴、面积与参考点", "get_selected_face_normals", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void GetSelectedFaceNormalsCommand()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = swApp.ActiveDoc as ModelDoc2;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开零件或装配体文档");
                return;
            }

            int docType = swModel.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("本命令仅在零件或装配体窗口中可用");
                return;
            }

            var rows = SelectedFaceNormalReader.Collect(swApp, swModel);
            if (rows.Count == 0)
            {
                swApp.SendMsgToUser("请先在图形区选中一个或多个面");
                return;
            }

            string summary = SelectedFaceNormalReader.FormatSummary(rows);
            Debug.WriteLine(summary);
            Console.WriteLine(summary);
            swApp.SendMsgToUser(summary);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"选中面法向失败：{ex.Message}");
            swApp?.SendMsgToUser($"选中面法向失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1011, "导出BOM（装配体）", "导出装配体层级BOM到Excel（仅装配体项）；写表前自动在 data 目录补充缺失 PNG再嵌入首列", "export_bom_assembly", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

    [SolidWorksAddinStudy.Command(1012, "导出BOM（零件）", "导出装配体中的全部零件BOM到Excel；写表前自动在 data 目录补充缺失 PNG再嵌入首列", "export_bom_parts", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

    [SolidWorksAddinStudy.Command(1021, "导出BOM（方管）", "按 SolidWorks BOM 表导出管件，不递归装配树；整机分组同样读取缩进 BOM；写表前自动补齐缺失缩略图", "export_bom_tube", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void Tube2bom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            // 桥接/菜单调用时活动窗口可能停在零件或工程图：优先按绑定/缓存路径解析装配体并激活
            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                string msg = swModel == null
                    ? (string.IsNullOrEmpty(resolveErr) ? "请先打开一个装配体文档" : resolveErr)
                    : "当前文档不是装配体，无法导出方管 BOM";
                Console.WriteLine(msg);
                BridgeAutomationContext.NotifyUser(swApp, msg);
                return;
            }

            // 同步等待导出结束：桥接响应需携带真实成败，且抑制弹窗期间的用户提示要进本次响应
            int bomResult = asm2bom.run(swApp, swModel, "管件").GetAwaiter().GetResult();
            if (bomResult != 0)
            {
                BridgeAutomationContext.NotifyUser(swApp, "方管 BOM 导出未完成，请查看插件输出窗口");
            }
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

    [SolidWorksAddinStudy.Command(1061, "导出BOM（机加）", "仅导出装配体中的机加件BOM到Excel；写表前自动在 data 目录补充缺失 PNG再嵌入首列", "export_bom_machining", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void Machining2bom()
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

            await asm2bom.run(swApp, swModel, "机加件");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"机加 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"机加 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1077, "导出BOM（外购）", "按 SolidWorks BOM 表导出外购件（零件标注外购件，或名称/文档属性含外购的子装配体整行）；输出「外购\\装配体名_外购.xlsx」；写表前自动补齐缺失缩略图", "export_bom_purchased", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void Purchased2bom()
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

            await asm2bom.run(swApp, swModel, "外购件");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"外购 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"外购 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1022, "导出BOM（钣金重量喷漆面积）", "仅导出装配体中的钣金件BOM到Excel（一行/零件），含材质/总重量/总喷涂面积列，底部合计行计算喷漆面积合计（m²）与总重量合计（kg）；文件名为「装配体名_重量喷漆面积BOM.xlsx」；缩略图优先从 part_drawing_dimensions 库嵌入，其次 data 目录已有 PNG", "export_bom_sheet_drawing", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void SheetMetalDrawing2bom()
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

            await asm2bom.run(swApp, swModel, "钣金重量喷漆面积BOM");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"钣金重量喷漆面积 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"钣金重量喷漆面积 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1045, "导出喷漆bom", "按 SolidWorks 缩进 BOM 表筛选喷漆件，不递归装配树；钣金非不锈钢默认纳入，整件喷漆装配体与名称带「焊接」的装配体保留一行并跳过子项；名称同时含「不锈钢」与「焊接」的不入表且不展开子项；输出「钣金\\装配体名_喷漆.xlsx」；缺失缩略图优先 Shell thumbcache，失败再 SaveBMP", "export_bom_assembly_hierarchical", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmHierarchicalBom()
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
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体，无法导出层级 BOM");
                return;
            }

            if (string.IsNullOrEmpty(swModel.GetPathName()))
            {
                swApp.SendMsgToUser("装配体尚未保存，请先保存后再导出层级 BOM");
                return;
            }

            Console.WriteLine("=== 开始导出装配体层级 BOM（1045）===");
            int rc = asm2bom.run(swApp, swModel, "装配体层级表").GetAwaiter().GetResult();
            if (rc != 0)
            {
                swApp.SendMsgToUser("装配体层级 BOM 导出未完成，请查看插件输出窗口中的错误信息");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"装配体层级 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"装配体层级 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1084, "备料BOM（喷漆版）", "按导出喷漆bom的代码重新收集喷漆件，并在末尾追加手动备料清单中的「备料数」列；输出「钣金\\装配体名_备料BOM（喷漆版）.xlsx」", "export_bom_assembly_hierarchical_material_prep", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void PaintMaterialPrepBom()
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
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体，无法导出喷漆备料 BOM");
                return;
            }

            if (string.IsNullOrEmpty(swModel.GetPathName()))
            {
                swApp.SendMsgToUser("装配体尚未保存，请先保存后再导出喷漆备料 BOM");
                return;
            }

            Console.WriteLine("=== 开始导出备料 BOM（喷漆版，1084）===");
            int rc = asm2bom.run(swApp, swModel, "喷漆备料BOM").GetAwaiter().GetResult();
            if (rc != 0)
            {
                swApp.SendMsgToUser("喷漆备料 BOM 导出未完成，请查看插件输出窗口中的错误信息");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"喷漆备料 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"喷漆备料 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1063, "导出零件BOM（喷漆单位）", "按 SolidWorks 缩进 BOM 表收集，不递归装配树；全部零件纳入（含未标注喷漆件）；向量库标注的喷漆装配体只出装配体一行；子装配体标注「整机」时按整机分段写出；缺失缩略图自动补齐；输出「钣金\\装配体名_零件BOM.xlsx」", "export_bom_paint_unit_parts", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void PaintUnitPartBom()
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
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体，无法导出零件 BOM");
                return;
            }

            if (string.IsNullOrEmpty(swModel.GetPathName()))
            {
                swApp.SendMsgToUser("装配体尚未保存，请先保存后再导出零件 BOM");
                return;
            }

            Console.WriteLine("=== 开始导出零件 BOM（喷漆单位，1063）===");
            int rc = asm2bom.run(swApp, swModel, "喷漆单位零件BOM").GetAwaiter().GetResult();
            if (rc != 0)
            {
                swApp.SendMsgToUser("零件 BOM 导出未完成，请查看插件输出窗口中的错误信息");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"零件 BOM（喷漆单位）导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"零件 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1082, "导出备料BOM", "复用零件 BOM 的收集、分段与缩略图逻辑，并从手动备料清单追加「备料数量」列；输出「钣金\\装配体名_备料BOM.xlsx」", "export_material_prep_bom", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void MaterialPrepPartBom()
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
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体，无法导出备料 BOM");
                return;
            }

            if (string.IsNullOrEmpty(swModel.GetPathName()))
            {
                swApp.SendMsgToUser("装配体尚未保存，请先保存后再导出备料 BOM");
                return;
            }

            Console.WriteLine("=== 开始导出备料 BOM（零件 BOM + 备料数量，1082）===");
            int rc = asm2bom.run(swApp, swModel, "备料零件BOM").GetAwaiter().GetResult();
            if (rc != 0)
            {
                swApp.SendMsgToUser("备料 BOM 导出未完成，请查看插件输出窗口中的错误信息");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"备料 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"备料 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1086, "导出备料为0零件BOM", "仅导出手动备料数量为0的零件 BOM，并添加备料数量列", "export_material_prep_zero_bom", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void MaterialPrepZeroPartBom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null) return;
            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            int rc = asm2bom.run(swApp, swModel, "备料为0零件BOM").GetAwaiter().GetResult();
            if (rc != 0) swApp.SendMsgToUser("备料为0的零件 BOM 导出未完成，请查看插件输出窗口");
        }
        catch (OperationCanceledException) { swApp?.SendMsgToUser("命令已中止"); }
        catch (Exception ex) { swApp?.SendMsgToUser($"导出备料为0的零件 BOM 失败：{ex.Message}"); }
    }

    [SolidWorksAddinStudy.Command(1087, "导出备料为0喷漆BOM", "仅导出手动备料数量为0的喷漆 BOM，并添加备料数量列", "export_paint_material_prep_zero_bom", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void PaintMaterialPrepZeroBom()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null) return;
            ModelDoc2 swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("请先打开一个装配体文档");
                return;
            }

            int rc = asm2bom.run(swApp, swModel, "喷漆备料为0BOM").GetAwaiter().GetResult();
            if (rc != 0) swApp.SendMsgToUser("备料为0的喷漆 BOM 导出未完成，请查看插件输出窗口");
        }
        catch (OperationCanceledException) { swApp?.SendMsgToUser("命令已中止"); }
        catch (Exception ex) { swApp?.SendMsgToUser($"导出备料为0的喷漆 BOM 失败：{ex.Message}"); }
    }

    [SolidWorksAddinStudy.Command(1044, "导出BOM（钣金下料）", "仅导出装配体中的钣金件BOM到Excel（一行/实体，多实体零件拆行），文件名为「装配体名_下料.xlsx」；写表前自动在 data 目录补充缺失 PNG再嵌入首列", "export_bom_sheet_blanking", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void SheetMetalBlanking2bom()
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

            await asm2bom.run(swApp, swModel, "钣金件下料");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"钣金下料 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"钣金下料 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1078, "导出BOM（钣金报价）", "按钣金下料同源收集（一行/实体），写出对齐「生产记录」列：日期/零件名/长宽厚/材质/重量/单价/原材费用/数量/总价；输出「钣金\\装配体名_钣金报价.xlsx」", "export_bom_sheet_quote", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void SheetMetalQuote2bom()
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

            await asm2bom.run(swApp, swModel, "钣金件报价");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"钣金报价 BOM 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"钣金报价 BOM 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1036, "生成BOM缩略图", "按上次 BOM 清单从 part_drawing_dimensions 库向 E:\\my_data\\bom_thumbnails 写出缺失 PNG（已有跳过，不 SaveBMP）；导出 BOM 写 Excel 时已自动执行同源补图。无缓存请先导出 BOM", "export_bom_thumbnails", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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
                swApp.SendMsgToUser("已处理 BOM 缩略图（从库写出缺失 PNG 到 data 目录；详见输出窗口）。导出 BOM 写 Excel 时已直接从库嵌入，不再预先批量写 PNG。");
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

    [SolidWorksAddinStudy.Command(1037, "强制重写BOM缩略图", "按上次 BOM 清单从 part_drawing_dimensions 库覆盖写出 E:\\my_data\\bom_thumbnails 下全部 PNG（不 SaveBMP）。无缓存请先导出 BOM", "force_regenerate_bom_thumbnails", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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
                swApp.SendMsgToUser("已从库强制覆盖写出 data 目录下全部 BOM 缩略图 PNG，详见输出窗口。");
            }
            else
            {
                swApp.SendMsgToUser(err ?? "从库强制写出 BOM 缩略图失败。");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"从库强制写出 BOM 缩略图失败：{ex.Message}");
            swApp?.SendMsgToUser($"从库强制写出 BOM 缩略图失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1013, "导出STEP（全部零件）", "将装配体中的全部零件批量导出为 STEP", "export_step_all_parts", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

            one2step.ClearLastExportedPaths();
            string? asmParentDir = Path.GetDirectoryName(swModel.GetPathName());
            asm2do.run(swApp, swModel, (model, app) =>
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                return one2step.run(model, null, asmParentDir, app);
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

    [SolidWorksAddinStudy.Command(1020, "导出STEP（方管）", "按 BOM 缓存筛选管件并逐件导出 STEP，不用装配树补扫；进度显示已迁移到 TS 前端；生成 #BatchImportNestPart 导入 BOM（数量在 Excel C 列）", "export_step_square_tube", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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


            // 桥接/菜单调用时活动窗口可能停在零件或工程图：优先按绑定/缓存路径解析装配体并激活
            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                string msg = swModel == null
                    ? (string.IsNullOrEmpty(resolveErr) ? "请先打开一个装配体文档" : resolveErr)
                    : "当前文档不是装配体，无法导出方管 STEP";
                Console.WriteLine(msg);
                BridgeAutomationContext.NotifyUser(swApp, msg);
                return;
            }

            one2step.ClearLastExportedPaths();
            PipeStepExportService.ExportOutcome outcome = PipeStepExportService.ExportFromAssembly(swApp, swModel);
            if (outcome.StepPartCount == 0)
            {
                BridgeAutomationContext.NotifyUser(swApp, "装配体中没有名称含「方管」的零件，未导出 STEP");
            }
            if (!string.IsNullOrWhiteSpace(outcome.ImportBomExcelPath))
            {
                Debug.WriteLine($"管件导入 BOM：{outcome.ImportBomExcelPath}");
            }
            else if (!string.IsNullOrWhiteSpace(outcome.ImportBomError))
            {
                Debug.WriteLine($"管件导入 BOM 未生成：{outcome.ImportBomError}");
            }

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

    [SolidWorksAddinStudy.Command(1085, "导出0备料方管BOM+STEP", "仅导出手动备料数量为0的方管 BOM 与 STEP", "export_tube_bom_step_prep_zero", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AsmSquareTubeBomStepPrepZero()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null) return;

            // 桥接/菜单调用时活动窗口可能停在零件或工程图：优先按绑定/缓存路径解析装配体并激活
            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                string msg = swModel == null
                    ? (string.IsNullOrEmpty(resolveErr) ? "请先打开一个装配体文档" : resolveErr)
                    : "当前文档不是装配体，无法导出0备料方管 BOM+STEP";
                Console.WriteLine(msg);
                BridgeAutomationContext.NotifyUser(swApp, msg);
                return;
            }

            int bomResult = asm2bom.run(swApp, swModel, "管件", materialPrepZeroOnly: true).GetAwaiter().GetResult();
            if (bomResult != 0)
            {
                BridgeAutomationContext.NotifyUser(swApp, "0备料方管 BOM 导出未完成，请查看插件输出窗口");
                return;
            }

            one2step.ClearLastExportedPaths();
            PipeStepExportService.ExportOutcome outcome = PipeStepExportService.ExportFromAssembly(
                swApp, swModel, materialPrepZeroOnly: true);
            if (!string.IsNullOrWhiteSpace(outcome.ImportBomError))
            {
                Debug.WriteLine($"0备料方管导入 BOM 未生成：{outcome.ImportBomError}");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"导出0备料方管 BOM+STEP 失败：{ex.Message}");
            swApp?.SendMsgToUser($"导出0备料方管 BOM+STEP 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1076, "分析第一个零件耗时", "对当前装配体第一个可用零件执行 Open/ClearThreadHole/SaveStep/Close 并输出各阶段耗时（测试用）", "analyze_first_part_timing", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void AnalyzeFirstPartTimingCommand()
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

            string report = PipeStepExportService.AnalyzeFirstPartTiming(swApp, swModel);
            Debug.WriteLine(report);
            swApp.SendMsgToUser(report);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"分析第一个零件耗时失败：{ex.Message}");
            swApp?.SendMsgToUser($"分析第一个零件耗时失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1064, "导出管件装配体STEP", "隐藏装配体中非管件零件，将整个装配体导出为单个 STEP（输出在「方管」目录）并复制到剪贴板", "export_pipe_assembly_step", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ExportPipeAssemblyStep()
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

            one2step.ClearLastExportedPaths();
            int result = asm_pipe_assembly_step.run(swApp, swModel);
            if (result == 0)
            {
                swApp.SendMsgToUser("管件装配体 STEP 导出失败，请查看插件输出窗口。");
                return;
            }

            NotifyStepExportedToClipboard();
            Debug.WriteLine("管件装配体 STEP 导出完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"管件装配体 STEP 导出失败：{ex.Message}");
            swApp?.SendMsgToUser($"管件装配体 STEP 导出失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1079, "生成钣金总成", "另存「原名钣金总成」后，仅在新装配体中：从母到子解散子装配体（名称含「焊接」且无用户类别标注的不解散；已标注机加/管件/外购/其他等非钣金的装配体整件待删不解散），再删除非钣金组件（用户零件类别标注优先于 BOM 钣金推断与名称焊接）。原装配体不变", "suppress_non_sheet_metal", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void SuppressNonSheetMetal()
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

            int result = asm_suppress_non_sheet_metal.run(swApp, swModel);
            if (result == 0)
            {
                swApp.SendMsgToUser("生成钣金总成失败，请查看插件输出窗口。");
                return;
            }

            string savedPath = ((ModelDoc2)swApp.ActiveDoc)?.GetPathName()?.Trim() ?? string.Empty;
            string tip = string.IsNullOrEmpty(savedPath)
                ? "已另存钣金总成并完成解散/删除非钣金（详见输出窗口）。"
                : $"已生成钣金总成（解散后删除非钣金）：\n{savedPath}";
            swApp.SendMsgToUser(tip);
            Debug.WriteLine("生成钣金总成完成");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"生成钣金总成失败：{ex.Message}");
            swApp?.SendMsgToUser($"生成钣金总成失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1052, "导出STEP（所选SLDPRT）", "选择多个 .sldprt 批量导出 STEP 到各零件目录下「{文件夹名}step」", "export_step_selected_sldprt", 0, ShowOutputWindow = true)]
    private void ExportSelectedSldprtBatchStep()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            one2step.ClearLastExportedPaths();
            string[] selectedPaths;
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导出 STEP 的零件（.sldprt）";
                dlg.Filter = "SolidWorks 零件 (*.sldprt)|*.sldprt|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                selectedPaths = dlg.FileNames;
            }

            string[] partPaths = selectedPaths
                .Where(p => !string.IsNullOrWhiteSpace(p)
                            && p.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                            && File.Exists(p))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (partPaths.Length == 0)
            {
                swApp.SendMsgToUser("未选择有效的 .sldprt 文件。");
                return;
            }

            int exported = 0;
            int failed = 0;
            bool prevCommandInProgress = swApp.CommandInProgress;
            swApp.CommandInProgress = true;
            try
            {
                foreach (string partPath in partPaths)
                {
                    CommandCancelManager.ThrowIfCancellationRequested();

                    ModelDoc2? partDoc = swApp.GetOpenDocumentByName(partPath) as ModelDoc2;
                    bool openedHere = false;
                    if (partDoc == null)
                    {
                        int openErrors = 0;
                        int openWarnings = 0;
                        partDoc = swApp.OpenDoc6(
                            partPath,
                            (int)swDocumentTypes_e.swDocPART,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                            "",
                            ref openErrors,
                            ref openWarnings) as ModelDoc2;
                        openedHere = partDoc != null;
                        if (partDoc == null)
                        {
                            failed++;
                            Debug.WriteLine($"打开零件失败: {partPath}, errors={openErrors}, warnings={openWarnings}");
                            continue;
                        }
                    }

                    int rc = one2step.RunToFolderNameStepSubfolder(partDoc, swApp);
                    if (rc > 0)
                    {
                        exported++;
                    }
                    else
                    {
                        failed++;
                    }

                    if (openedHere)
                    {
                        fast_document_close.CloseWithoutSave(swApp, partDoc, partPath);
                    }
                }
            }
            finally
            {
                swApp.CommandInProgress = prevCommandInProgress;
            }

            if (exported > 0)
            {
                string msg = $"STEP 导出完成：成功 {exported} 个，失败 {failed} 个。";
                swApp.SendMsgToUser(msg);
                Debug.WriteLine(msg);
            }
            else
            {
                string msg = $"STEP 导出完成：成功 {exported} 个，失败 {failed} 个。";
                swApp.SendMsgToUser(msg);
                Debug.WriteLine(msg);
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"所选 SLDPRT 批量导出 STEP 失败：{ex.Message}");
            swApp?.SendMsgToUser($"所选 SLDPRT 批量导出 STEP 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1053, "导出SLDPRT（所选STEP）", "选择多个 STEP 文件批量导入并另存为 SLDPRT，输出到各 STEP 所在目录下「sldprt」子文件夹", "export_sldprt_selected_step", 0, ShowOutputWindow = true)]
    private void ImportSelectedStepBatchSldprt()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            string[] selectedPaths;
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择要导入为 SLDPRT 的 STEP 文件";
                dlg.Filter = "STEP 文件 (*.step;*.stp)|*.step;*.stp|所有文件 (*.*)|*.*";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                selectedPaths = dlg.FileNames;
            }

            string[] stepPaths = selectedPaths
                .Where(p => !string.IsNullOrWhiteSpace(p)
                            && step2one.IsStepFilePath(p)
                            && File.Exists(p))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (stepPaths.Length == 0)
            {
                swApp.SendMsgToUser("未选择有效的 STEP 文件（.step / .stp）。");
                return;
            }

            int exported = 0;
            int failed = 0;
            bool prevCommandInProgress = swApp.CommandInProgress;
            swApp.CommandInProgress = true;
            try
            {
                foreach (string stepPath in stepPaths)
                {
                    CommandCancelManager.ThrowIfCancellationRequested();

                    int rc = step2one.RunFromStepPath(swApp, stepPath);
                    if (rc > 0)
                    {
                        exported++;
                    }
                    else
                    {
                        failed++;
                    }
                }
            }
            finally
            {
                swApp.CommandInProgress = prevCommandInProgress;
            }

            string msg = $"SLDPRT 导入完成：成功 {exported} 个，失败 {failed} 个。";
            swApp.SendMsgToUser(msg);
            Debug.WriteLine(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"所选 STEP 批量导入 SLDPRT 失败：{ex.Message}");
            swApp?.SendMsgToUser($"所选 STEP 批量导入 SLDPRT 失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1057, "批量导出SLDASM为SLDPRT", "弹窗拖入多个 .sldasm，逐个另存为 .sldprt 到指定文件夹", "export_dropped_sldasm_sldprt", 0, ShowOutputWindow = true)]
    private void ExportDroppedSldasmBatchToSldprt()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            IReadOnlyList<string> asmPaths;
            string outputDir;
            using (var form = new BatchExportSldasmToSldprtForm())
            {
                if (form.ShowDialog() != DialogResult.OK)
                {
                    return;
                }

                asmPaths = form.SelectedAssemblyPaths;
                outputDir = form.OutputDirectory;
            }

            if (asmPaths.Count == 0)
            {
                swApp.SendMsgToUser("未选择有效的 .sldasm 文件。");
                return;
            }

            Directory.CreateDirectory(outputDir);
            string? prevActiveTitle = (swApp.ActiveDoc as ModelDoc2)?.GetTitle();

            int ok = 0;
            int fail = 0;
            bool prevCommandInProgress = swApp.CommandInProgress;
            swApp.CommandInProgress = true;
            try
            {
                foreach (string asmPath in asmPaths)
                {
                    CommandCancelManager.ThrowIfCancellationRequested();

                    if (TryExportSldasmToSldprtInFolder(swApp, asmPath, outputDir, out string? errorMessage))
                    {
                        ok++;
                        Debug.WriteLine($"[SLDASM→SLDPRT] 已导出 {asmPath}");
                    }
                    else
                    {
                        fail++;
                        Debug.WriteLine($"[SLDASM→SLDPRT] 失败 {asmPath}: {errorMessage}");
                    }
                }
            }
            finally
            {
                swApp.CommandInProgress = prevCommandInProgress;
                if (!string.IsNullOrWhiteSpace(prevActiveTitle))
                {
                    int reActErr = 0;
                    swApp.ActivateDoc3(
                        prevActiveTitle,
                        true,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                        ref reActErr);
                }
            }

            string msg = $"SLDASM 批量导出 SLDPRT 完成。\n输出目录：{outputDir}\n成功 {ok} 个，失败 {fail} 个。";
            swApp.SendMsgToUser(msg);
            Debug.WriteLine(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"批量导出 SLDASM 为 SLDPRT 失败：{ex.Message}");
            swApp?.SendMsgToUser($"批量导出 SLDASM 为 SLDPRT 失败：{ex.Message}");
        }
    }

    private sealed class AssemblyBomDrw2DwgResult
    {
        public bool Completed;
        public int SuccessCount;
        public int MissingDrwCount;
        public int FailedCount;
        public string Message = string.Empty;
    }

    /// <summary>
    /// 与 <see cref="AsmAllDrw2Dwg"/> 同源：按 BOM 零件路径打开同名 SLDDRW 并 <c>drw2dwg.run</c>；是否在装配体侧落盘由是否处于 <see cref="PartDrawingExportOutputScope"/> 决定。
    /// </summary>
    /// <param name="reportPlanProgress">为 true 时写入刷新计划进度 JSON（供前端耗时弹窗）。</param>
    /// <param name="refreshPartDrawingStatusAfter">为 false 时跳过结束后的全量刷新（避免覆盖进度弹窗数据）。</param>
    /// <param name="sheetMetalDrawingsOnly">为 true 时仅处理 BOM 类别为钣金件（含展开错误）的工程图。</param>
    /// <param name="forceBomRefresh">为 true 时按「导出零件 BOM」同源逻辑重新生成当前装配体零件 BOM 缓存，避免沿用旧缓存导致钣金队列为 0。</param>
    /// <param name="materialPrepZeroOnly">为 true 时仅处理手动备料数量为 0 的钣金工程图；未建手动备料记录按 0 处理。</param>
    private AssemblyBomDrw2DwgResult RunAssemblyBomAllDrwToDwgCore(
        ModelDoc2 swModel,
        bool reportPlanProgress = false,
        bool refreshPartDrawingStatusAfter = true,
        bool sheetMetalDrawingsOnly = false,
        bool forceBomRefresh = false,
        bool materialPrepZeroOnly = false)
    {
        var outcome = new AssemblyBomDrw2DwgResult();
        if (swApp == null)
        {
            outcome.Message = "SolidWorks 未初始化";
            return outcome;
        }

        if (reportPlanProgress)
        {
            RefreshPlanProgressStore.SetDynamicStageRunning(
                "读取BOM工程图队列",
                sheetMetalDrawingsOnly
                    ? "直接刷新模型并筛选钣金件同名 SLDDRW"
                    : "从 BOM 缓存筛选同名 SLDDRW");
        }

        List<BomPartExportInfo> bomParts;
        Dictionary<string, int> partPathQuantityMap;
        if (sheetMetalDrawingsOnly)
        {
            PartDrawingRefreshOutcome refreshOutcome = PartDrawingStatusService.RefreshFromAssemblyModel(
                swApp,
                swModel,
                runKFactorBatchCheck: false,
                generateThumbnails: false,
                reuseProgressSession: true);
            if (!refreshOutcome.Ok)
            {
                outcome.Message = string.IsNullOrWhiteSpace(refreshOutcome.ErrorMessage)
                    ? "刷新模型失败，终止批量转 DWG"
                    : $"刷新模型失败，终止批量转 DWG：{refreshOutcome.ErrorMessage}";
                swApp.SendMsgToUser(outcome.Message);
                if (reportPlanProgress)
                {
                    RefreshPlanProgressStore.SetStageError("读取BOM工程图队列", outcome.Message);
                }

                return outcome;
            }

            bomParts = new List<BomPartExportInfo>();
            partPathQuantityMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (PartStatusInfo refreshedPart in refreshOutcome.Parts ?? new List<PartStatusInfo>())
            {
                string partPath = NormalizePartPath(refreshedPart?.PartPath ?? string.Empty);
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    continue;
                }

                if (!int.TryParse((refreshedPart?.Quantity ?? string.Empty).Trim(), out int quantity)
                    || quantity <= 0)
                {
                    quantity = 1;
                }

                var bomPart = new BomPartExportInfo
                {
                    PartName = refreshedPart?.PartName ?? Path.GetFileNameWithoutExtension(partPath),
                    PartPath = partPath,
                    Category = refreshedPart?.PartType ?? string.Empty,
                    Quantity = quantity,
                };
                bomParts.Add(bomPart);

                string quantityKey;
                try
                {
                    quantityKey = Path.GetFullPath(partPath);
                }
                catch
                {
                    quantityKey = partPath;
                }

                if (partPathQuantityMap.TryGetValue(quantityKey, out int existingQuantity))
                {
                    partPathQuantityMap[quantityKey] = existingQuantity + quantity;
                }
                else
                {
                    partPathQuantityMap[quantityKey] = quantity;
                }
            }
        }
        else
        {
            if (forceBomRefresh || !asm2bom.HasBomPartListForAssembly(swModel))
            {
                string refreshReason = forceBomRefresh
                    ? "按导出零件 BOM 同源逻辑刷新当前装配体零件清单"
                    : "当前装配体尚无可用 BOM 零件缓存";
                Console.WriteLine($"{refreshReason}，正在执行 asm2bom…");
                if (reportPlanProgress)
                {
                    RefreshPlanProgressStore.SetDynamicStageMessage("读取BOM工程图队列", refreshReason);
                }

                int bomResult = asm2bom.run(
                    swApp,
                    swModel,
                    "零件",
                    false,
                    shouldCancel: CommandCancelManager.ThrowIfCancellationRequested).GetAwaiter().GetResult();
                if (bomResult != 0)
                {
                    outcome.Message = "无法生成当前装配体的零件 BOM 缓存，终止批量转 DWG";
                    swApp.SendMsgToUser(outcome.Message);
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.SetStageError("读取BOM工程图队列", outcome.Message);
                    }

                    return outcome;
                }
            }

            bomParts = asm2bom.GetLastBomParts();
            if (bomParts == null || bomParts.Count == 0)
            {
                outcome.Message = "BOM缓存为空，未找到可处理零件";
                swApp.SendMsgToUser(outcome.Message);
                if (reportPlanProgress)
                {
                    RefreshPlanProgressStore.SetStageError("读取BOM工程图队列", outcome.Message);
                }

                return outcome;
            }

            partPathQuantityMap = asm2bom.BuildPartPathQuantityMap();
        }

        if (materialPrepZeroOnly)
        {
            IReadOnlyDictionary<string, int> prepQuantities = asm2bom.LoadManualMaterialPrepQuantities();
            int beforeCount = bomParts.Count;
            bomParts = bomParts
                .Where(part =>
                {
                    string key = asm2bom.NormalizeMaterialPrepPartName(part?.PartName);
                    return !prepQuantities.TryGetValue(key, out int quantity) || quantity == 0;
                })
                .ToList();
            Console.WriteLine($"[备料为0工程图] 按手动备料数量筛选：{beforeCount} → {bomParts.Count} 个零件");
        }

        int successCount = 0;
        int missingDrwCount = 0;
        int failedCount = 0;
        int skippedNonSheetMetal = 0;
        HashSet<string> processedDrwPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;

        var queueParts = new List<RefreshPlanPart>();
        foreach (var bomPart in bomParts)
        {
            string rawPartPath = bomPart?.PartPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawPartPath))
            {
                continue;
            }

            if (sheetMetalDrawingsOnly && !asm2bom.IsSheetMetalBomCategory(bomPart?.Category))
            {
                skippedNonSheetMetal++;
                continue;
            }

            string partPath = NormalizePartPath(rawPartPath);
            string drwPath = Path.ChangeExtension(partPath, ".slddrw");
            if (string.IsNullOrWhiteSpace(drwPath) || !processedDrwPaths.Add(drwPath))
            {
                continue;
            }

            string partName = bomPart?.PartName;
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = Path.GetFileNameWithoutExtension(partPath);
            }

            queueParts.Add(new RefreshPlanPart
            {
                PartName = partName ?? string.Empty,
                PartPath = partPath,
                Category = bomPart?.Category ?? string.Empty,
            });
        }

        processedDrwPaths.Clear();
        if (reportPlanProgress)
        {
            RefreshPlanProgressStore.SetTotalParts(queueParts.Count);
            RefreshPlanProgressStore.SetRawParts(queueParts);
            string queueDone = sheetMetalDrawingsOnly
                ? $"{queueParts.Count} 张钣金工程图待处理"
                : $"{queueParts.Count} 张工程图待处理";
            RefreshPlanProgressStore.SetDynamicStageDone("读取BOM工程图队列", queueDone);
        }

        bool prevCommandInProgress = swApp.CommandInProgress;
        swApp.CommandInProgress = true;
        int processedIndex = 0;
        try
        {
            foreach (var bomPart in bomParts)
            {
                CommandCancelManager.ThrowIfCancellationRequested();
                string rawPartPath = bomPart?.PartPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawPartPath))
                {
                    failedCount++;
                    continue;
                }

                if (sheetMetalDrawingsOnly && !asm2bom.IsSheetMetalBomCategory(bomPart?.Category))
                {
                    continue;
                }

                string partPath = NormalizePartPath(rawPartPath);
                string drwPath = Path.ChangeExtension(partPath, ".slddrw");
                if (string.IsNullOrWhiteSpace(drwPath) || !processedDrwPaths.Add(drwPath))
                {
                    continue;
                }

                string partName = bomPart?.PartName;
                if (string.IsNullOrWhiteSpace(partName))
                {
                    partName = Path.GetFileNameWithoutExtension(partPath);
                }

                processedIndex++;
                string stageKey = $"drw2dwg：{partName}";
                if (reportPlanProgress)
                {
                    RefreshPlanProgressStore.SetCurrentPartIndex(processedIndex, partName ?? string.Empty);
                    RefreshPlanProgressStore.SetDynamicStageRunning(stageKey, "打开工程图");
                }

                CommandCancelManager.ThrowIfCancellationRequested();

                if (!File.Exists(drwPath))
                {
                    missingDrwCount++;
                    Debug.WriteLine($"未找到工程图: {drwPath}");
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "SkipMissingDrw", drwPath, 0);
                        RefreshPlanProgressStore.SetDynamicStageDone(stageKey, "缺少工程图");
                    }

                    continue;
                }

                CommandCancelManager.ThrowIfCancellationRequested();

                var partSw = Stopwatch.StartNew();
                int openErrors = 0;
                int openWarnings = 0;
                var openSw = Stopwatch.StartNew();
                ModelDoc2 drwModel = swApp.OpenDoc6(
                    drwPath,
                    (int)swDocumentTypes_e.swDocDRAWING,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref openErrors,
                    ref openWarnings) as ModelDoc2;
                openSw.Stop();
                CommandCancelManager.ThrowIfCancellationRequested();
                if (reportPlanProgress)
                {
                    RefreshPlanProgressStore.AppendDynamicStageDetail(
                        stageKey,
                        "OpenDoc",
                        drwModel != null ? "" : $"errors={openErrors}, warnings={openWarnings}",
                        openSw.ElapsedMilliseconds);
                }

                if (drwModel == null)
                {
                    failedCount++;
                    Debug.WriteLine($"打开工程图失败: {drwPath}, errors={openErrors}, warnings={openWarnings}");
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.SetStageError(stageKey, $"无法打开 errors={openErrors}");
                    }

                    continue;
                }

                bool stageFailed = false;
                try
                {
                    string qtyKey;
                    try
                    {
                        qtyKey = Path.GetFullPath(partPath);
                    }
                    catch
                    {
                        qtyKey = partPath;
                    }

                    int quantity = partPathQuantityMap.TryGetValue(qtyKey, out int mappedQty)
                        ? mappedQty
                        : (bomPart?.Quantity > 0 ? bomPart.Quantity : 1);
                    PartCustomProperties.SyncDrawingCustomPropertiesForBatchExport(
                        drwModel, assemblyPath, quantity);
                    // 与单文档「drw2dwg」一致：优先装配体目录，否则引用模型（零件）已保存路径所在目录；勿固定用当前装配体文件夹，否则会与在零件侧导出路径不一致。
                    string? dwgRootOverride = ResolveDrawingDwgOutputRootDirectoryOverride(drwModel, out _);
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.SetDynamicStageMessage(stageKey, "导出 DWG");
                    }

                    var exportSw = Stopwatch.StartNew();
                    drw2dwg.run(drwModel, swApp, dwgRootOverride);
                    exportSw.Stop();
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            stageKey,
                            "drw2dwg",
                            "",
                            exportSw.ElapsedMilliseconds);
                    }

                    successCount++;
                    UpdatePartDrawnStatusFromDrawing(drwModel, dwgRootOverride);
                }
                catch (Exception ex)
                {
                    stageFailed = true;
                    failedCount++;
                    Debug.WriteLine($"转换失败: {drwPath}, {ex.Message}");
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.SetStageError(stageKey, ex.Message);
                    }
                }
                finally
                {
                    var closeSw = Stopwatch.StartNew();
                    swApp.CloseDoc(drwModel.GetTitle());
                    closeSw.Stop();
                    if (reportPlanProgress)
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(
                            stageKey,
                            "CloseDoc",
                            "",
                            closeSw.ElapsedMilliseconds);
                        if (!stageFailed)
                        {
                            RefreshPlanProgressStore.SetDynamicStageDone(
                                stageKey,
                                $"总 {partSw.ElapsedMilliseconds}ms");
                        }
                    }
                }
            }
        }
        finally
        {
            swApp.CommandInProgress = prevCommandInProgress;
        }

        string scopeLabel = materialPrepZeroOnly
            ? "备料为0的钣金工程图"
            : sheetMetalDrawingsOnly ? "钣金工程图" : "工程图";
        string skipMsg = sheetMetalDrawingsOnly && skippedNonSheetMetal > 0
            ? $"，跳过非钣金 {skippedNonSheetMetal}"
            : "";
        string resultMessage =
            $"批量完成（{scopeLabel}）：成功 {successCount}，缺少工程图 {missingDrwCount}，失败 {failedCount}{skipMsg}";
        outcome.Completed = true;
        outcome.SuccessCount = successCount;
        outcome.MissingDrwCount = missingDrwCount;
        outcome.FailedCount = failedCount;
        outcome.Message = resultMessage;
        bool allSheetMetalDrawingsExported =
            sheetMetalDrawingsOnly
            && queueParts.Count > 0
            && successCount == queueParts.Count
            && missingDrwCount == 0
            && failedCount == 0;
        if (!allSheetMetalDrawingsExported)
        {
            swApp.SendMsgToUser(resultMessage);
        }
        Debug.WriteLine(resultMessage);

        if (refreshPartDrawingStatusAfter && successCount > 0)
        {
            try
            {
                PartDrawingRefreshOutcome refreshed = PartDrawingStatusService.RefreshFromAssemblyModel(
                    swApp,
                    swModel,
                    runKFactorBatchCheck: false,
                    generateThumbnails: false);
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

        return outcome;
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

            RunAssemblyBomAllDrwToDwgCore(swModel);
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

    /// <summary>
    /// 零件出图状态流程：仅按 BOM 钣金件打开同名 SLDDRW 转 DWG，固定归集到装配体侧钣金目录（与 Electron「导出全部钣金工程图」一致）。
    /// 不再前置批量修正折弯K；需要时请单独执行 asm2fix_bends。
    /// </summary>
    [SolidWorksAddinStudy.Command(1043, "导出全部钣金工程图", "仅 BOM 钣金件：打开同名 SLDDRW 转 DWG，输出落在装配体侧钣金目录（不含展开下料）", "part_drawing_bulk_drw2dwg", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void PartDrawingBulkDrw2Dwg()
    {
        bool planStarted = false;
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null)
            {
                Debug.WriteLine("没有打开的文档");
                swApp.SendMsgToUser(
                    string.IsNullOrEmpty(resolveErr)
                        ? "请先打开一个装配体文档"
                        : resolveErr);
                return;
            }

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存，请先保存装配体");
                return;
            }

            SwToolbarEnqueueClient.TryEnqueue("part_drawing_bulk_drw2dwg");
            if (!RefreshPlanProgressStore.TryStart(assemblyPath, new List<string>()))
            {
                swApp.SendMsgToUser("已有进度任务正在运行，请稍后再试导出钣金工程图。");
                return;
            }

            planStarted = true;
            swApp.CommandInProgress = true;
            try
            {
                AssemblyBomDrw2DwgResult exportResult;
                using (PartDrawingExportOutputScope.Enter(assemblyPath))
                {
                    exportResult = RunAssemblyBomAllDrwToDwgCore(
                        swModel,
                        reportPlanProgress: true,
                        refreshPartDrawingStatusAfter: false,
                        sheetMetalDrawingsOnly: true);
                }

                RefreshPlanProgressStore.Finish(exportResult.Completed, exportResult.Message);
                planStarted = false;
            }
            finally
            {
                swApp.CommandInProgress = false;
            }
        }
        catch (OperationCanceledException)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, "命令已中止");
                planStarted = false;
            }

            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, ex.Message);
                planStarted = false;
            }

            Debug.WriteLine($"导出全部钣金工程图失败：{ex.Message}");
            swApp?.SendMsgToUser($"导出全部钣金工程图失败：{ex.Message}");
        }
        finally
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, "导出全部钣金工程图异常结束");
            }

            EndCancelableCommand();
        }
    }

    /// <summary>仅导出 BOM 钣金件中手动备料数量为 0 的同名工程图。</summary>
    [SolidWorksAddinStudy.Command(1083, "导出0备料钣金工程图", "仅导出手动备料数量为0的 BOM 钣金件同名 SLDDRW，输出到装配体侧钣金目录", "part_drawing_bulk_drw2dwg_prep_zero", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void PartDrawingBulkDrw2DwgPrepZero()
    {
        bool planStarted = false;
        try
        {
            StartCancelableCommand();
            if (swApp == null) return;

            ModelDoc2? swModel = PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                swApp, null, out string resolveErr);
            if (swModel == null)
            {
                swApp.SendMsgToUser(string.IsNullOrEmpty(resolveErr) ? "请先打开一个装配体文档" : resolveErr);
                return;
            }

            string assemblyPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(assemblyPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存，请先保存装配体");
                return;
            }

            SwToolbarEnqueueClient.TryEnqueue("part_drawing_bulk_drw2dwg_prep_zero");
            if (!RefreshPlanProgressStore.TryStart(assemblyPath, new List<string>()))
            {
                swApp.SendMsgToUser("已有进度任务正在运行，请稍后再试导出0备料钣金工程图。");
                return;
            }

            planStarted = true;
            swApp.CommandInProgress = true;
            try
            {
                AssemblyBomDrw2DwgResult exportResult;
                using (PartDrawingExportOutputScope.Enter(assemblyPath))
                {
                    exportResult = RunAssemblyBomAllDrwToDwgCore(
                        swModel,
                        reportPlanProgress: true,
                        refreshPartDrawingStatusAfter: false,
                        sheetMetalDrawingsOnly: true,
                        materialPrepZeroOnly: true);
                }

                RefreshPlanProgressStore.Finish(exportResult.Completed, exportResult.Message);
                planStarted = false;
            }
            finally
            {
                swApp.CommandInProgress = false;
            }
        }
        catch (OperationCanceledException)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, "命令已中止");
                planStarted = false;
            }
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            if (planStarted)
            {
                RefreshPlanProgressStore.Finish(false, ex.Message);
                planStarted = false;
            }
            Debug.WriteLine($"导出0备料钣金工程图失败：{ex.Message}");
            swApp?.SendMsgToUser($"导出0备料钣金工程图失败：{ex.Message}");
        }
        finally
        {
            if (planStarted) RefreshPlanProgressStore.Finish(false, "导出0备料钣金工程图异常结束");
            EndCancelableCommand();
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

    private void NotifyStepExportedToClipboard(string? prefixMessage = null)
    {
        IReadOnlyList<string> paths = one2step.LastExportedPaths;
        if (paths.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(prefixMessage))
            {
                swApp?.SendMsgToUser(prefixMessage);
            }

            return;
        }

        if (!TryCopyFilePathsToClipboard(paths, out string? clipboardError))
        {
            string msg = string.IsNullOrWhiteSpace(prefixMessage)
                ? $"已导出 {paths.Count} 个 STEP，但复制到剪贴板失败：{clipboardError}"
                : $"{prefixMessage}，但复制到剪贴板失败：{clipboardError}";
            swApp?.SendMsgToUser(msg);
            return;
        }

        var names = paths
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n));
        string successMsg = string.IsNullOrWhiteSpace(prefixMessage)
            ? $"已导出 {paths.Count} 个 STEP 并复制到剪贴板:\n{string.Join("\n", names)}"
            : $"{prefixMessage}，已复制到剪贴板:\n{string.Join("\n", names)}";
        swApp?.SendMsgToUser(successMsg);
    }

    private static bool TryCopyFilePathsToClipboard(IReadOnlyList<string> paths, out string? errorMessage)
    {
        errorMessage = null;
        var existing = new List<string>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string p = path.Trim();
            if (File.Exists(p))
            {
                existing.Add(p);
            }
        }

        if (existing.Count == 0)
        {
            errorMessage = "未找到已导出的文件";
            return false;
        }

        try
        {
            Clipboard.Clear();
            var fileList = new System.Collections.Specialized.StringCollection();
            foreach (string p in existing)
            {
                fileList.Add(p);
            }

            Clipboard.SetFileDropList(fileList);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 右键 copyfile：导出后额外把 DWG（含焊接副本）复制到当前出图状态绑定装配体的「钣金\工程图|CNC|焊接…」目录。
    /// 若本次导出根已是该装配体目录则跳过；散件目录零件不复制到母装配体。
    /// 返回装配体目录（供出图状态磁盘校验）；无绑定时为 null。
    /// </summary>
    private static string? TryMirrorExportedDrawingDwgsToBoundAssembly(
        string? exportOutputRootOverride,
        out IReadOnlyList<string> mirroredPaths,
        bool askBeforeCopy = false)
    {
        mirroredPaths = Array.Empty<string>();
        // 散件：导出根或源 DWG 在散件树下时，不额外复制到母装配体
        if (DwgOutputPaths.IsSanjianScopedPath(exportOutputRootOverride)
            || drw2dwg.LastExportedPaths.Any(DwgOutputPaths.IsSanjianScopedPath))
        {
            Debug.WriteLine("[copyfile] 散件目录零件，跳过装配体侧复制");
            Console.WriteLine("[copyfile] 散件目录零件，跳过装配体侧复制");
            return null;
        }

        string? assemblyDir = TryGetAssemblyFolderPath(null);
        if (string.IsNullOrEmpty(assemblyDir))
        {
            Debug.WriteLine("[copyfile] 无出图状态装配体绑定，跳过装配体侧复制");
            Console.WriteLine("[copyfile] 无出图状态装配体绑定，跳过装配体侧复制");
            return null;
        }

        string assemblyOutputRoot = DwgOutputPaths.ResolveOutputRoot(assemblyDir);
        if (!string.IsNullOrWhiteSpace(exportOutputRootOverride))
        {
            string exportOutputRoot = DwgOutputPaths.ResolveOutputRoot(exportOutputRootOverride.Trim());
            if (AreSameDirectoryPath(exportOutputRoot, assemblyOutputRoot))
            {
                Debug.WriteLine($"[copyfile] 导出已在出图状态装配体目录，无需再复制: {assemblyDir}");
                Console.WriteLine($"[copyfile] 导出已在出图状态装配体目录，无需再复制: {assemblyDir}");
                return assemblyDir;
            }
        }

        IReadOnlyList<string> sources = drw2dwg.LastExportedPaths;
        if (sources.Count == 0)
        {
            return assemblyDir;
        }

        if (askBeforeCopy)
        {
            bool copyToAssembly = BridgeAutomationContext.AskUserTwoButtonChoice(
                GetSwApp(),
                $"是否复制 DWG 到母装配体文件夹？\n\n出图状态绑定装配体：{assemblyDir}\n\n[是] 复制到母装配体文件夹（{DwgOutputPaths.ResolveOutputRoot(assemblyDir)} 下对应子目录）\n[否] 保留在零件旁（不复制到母装配体）",
                "复制到母装配体",
                "保留在零件旁",
                defaultWhenSuppressed: true);
            if (!copyToAssembly)
            {
                Console.WriteLine($"[copyfile] 用户选择保留在零件旁，不复制到出图状态装配体: {assemblyDir}");
                Debug.WriteLine("[copyfile] 用户选择保留在零件旁，跳过装配体侧复制");
                return null;
            }
        }

        var copied = new List<string>();
        foreach (string sourcePath in sources)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                continue;
            }

            string? sourceDir = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrEmpty(sourceDir))
            {
                continue;
            }

            string leafFolder = Path.GetFileName(
                sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(leafFolder))
            {
                continue;
            }

            string destDir = Path.Combine(assemblyOutputRoot, leafFolder);
            string destPath = Path.Combine(destDir, Path.GetFileName(sourcePath));
            if (AreSameFilePath(sourcePath, destPath))
            {
                continue;
            }

            try
            {
                if (!Directory.Exists(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                File.Copy(sourcePath, destPath, overwrite: true);
                copied.Add(destPath);
                Debug.WriteLine($"[copyfile] 已额外复制到出图状态装配体: {destPath}");
                Console.WriteLine($"已额外复制到出图状态装配体钣金目录: {destPath}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[copyfile] 复制到出图状态装配体失败: {destPath} — {ex.Message}");
                Console.WriteLine($"警告：复制到出图状态装配体失败: {destPath} — {ex.Message}");
            }
        }

        mirroredPaths = copied;
        return assemblyDir;
    }

    private static bool AreSameDirectoryPath(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        try
        {
            string na = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string nb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool AreSameFilePath(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }


  
    [SolidWorksAddinStudy.Command(1015, "复制工程图到剪贴板", "将当前工程图导出为 DWG 并复制到剪贴板；同时复制一份到当前出图状态装配体的钣金目录", "copyfile", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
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
                return;
            }

            string filePath = swModel.GetPathName();
            
            if (string.IsNullOrEmpty(filePath))
            {
                Console.WriteLine("当前文档尚未保存，请先保存文档");
                Debug.WriteLine("当前文档尚未保存，请先保存文档");
                return;
            }

            // 如果是DRW文件，直接导出DWG
            if (filePath.ToLower().EndsWith(".slddrw"))
            {
                Console.WriteLine($"检测到DRW文件: {filePath}");
                Debug.WriteLine($"copyfile: 检测到DRW文件 {filePath}");
                try
                {
                    string? dwgRootOverride = ResolveDrawingDwgOutputRootDirectoryOverride(swModel, out _, askBeforeAssemblyCopy: true);
                    Debug.WriteLine($"copyfile: dwgRootOverride={dwgRootOverride ?? "(null)"}");
                    Console.WriteLine($"[copyfile] DWG输出根覆盖: {dwgRootOverride ?? "(无)"}");

                    var drawingDoc = (DrawingDoc)swModel;
                    object[]? sheetNames = drawingDoc.GetSheetNames() as object[];
                    var sheetList = new List<string>();
                    if (sheetNames != null)
                    {
                        foreach (object sheetObj in sheetNames)
                        {
                            string sheetName = sheetObj?.ToString()?.Trim() ?? string.Empty;
                            if (!string.IsNullOrEmpty(sheetName))
                            {
                                sheetList.Add(sheetName);
                            }
                        }
                    }

                    var selection = PromptDrawingSheetSelection(sheetList);
                    if (!selection.HasValue)
                    {
                        return;
                    }

                    Console.WriteLine($"正在导出DWG...");
                    string exportedDwgPath = drw2dwg.run(swModel, swApp, dwgRootOverride, selection.Value.selectedSheets);
                    Debug.WriteLine($"copyfile: drw2dwg.run 返回 {exportedDwgPath}");
                    Console.WriteLine($"[copyfile] drw2dwg.run 返回: {exportedDwgPath}");
                    // 复制本次导出的主工程图 DWG（用户选中的 sheet，不含焊接副本）
                    IReadOnlyList<string> dwgPathsToCopy = drw2dwg.LastExportedPrimaryPaths;
                    if (dwgPathsToCopy.Count == 0 && !string.IsNullOrWhiteSpace(exportedDwgPath))
                    {
                        dwgPathsToCopy = new[] { exportedDwgPath };
                        Debug.WriteLine($"copyfile: 使用 drw2dwg.run 返回值 {exportedDwgPath}");
                        Console.WriteLine($"[copyfile] 使用导出返回值: {exportedDwgPath}");
                    }
                    else if (dwgPathsToCopy.Count == 0)
                    {
                        Debug.WriteLine("copyfile: 未找到已存在 DWG，且 drw2dwg.run 返回空");
                        Console.WriteLine("[copyfile] 未找到已存在 DWG，且 drw2dwg.run 返回空");
                    }
                    else
                    {
                        Debug.WriteLine($"copyfile: 使用 drw2dwg.LastExportedPrimaryPaths {dwgPathsToCopy.Count} 个 DWG: {string.Join(";", dwgPathsToCopy)}");
                        Console.WriteLine($"[copyfile] 使用导出结果 {dwgPathsToCopy.Count} 个: {string.Join(";", dwgPathsToCopy)}");
                    }

                    if (dwgPathsToCopy.Count > 0)
                    {
                        string? assemblyStatusRoot = TryMirrorExportedDrawingDwgsToBoundAssembly(
                            dwgRootOverride,
                            out IReadOnlyList<string> mirroredAssemblyPaths,
                            askBeforeCopy: true);
                        UpdatePartDrawnStatusFromDrawing(swModel, assemblyStatusRoot ?? dwgRootOverride);
                        if (!TryCopyFilePathsToClipboard(dwgPathsToCopy, out string? clipboardError))
                        {
                            string copyFailHint = string.IsNullOrWhiteSpace(clipboardError)
                                ? "复制 DWG 到剪贴板失败。"
                                : $"复制 DWG 到剪贴板失败：{clipboardError}";
                            Console.WriteLine(copyFailHint);
                            Debug.WriteLine(copyFailHint);
                            swApp?.SendMsgToUser(copyFailHint);
                            return;
                        }

                        var names = dwgPathsToCopy
                            .Select(Path.GetFileName)
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .ToList();
                        string drwOkMsg = dwgPathsToCopy.Count == 1
                            ? $"已将文件复制到剪贴板: {names[0]}\n完整路径: {dwgPathsToCopy[0]}"
                            : $"已将 {dwgPathsToCopy.Count} 个 DWG 复制到剪贴板:\n{string.Join("\n", names)}";
                        if (mirroredAssemblyPaths.Count > 0)
                        {
                            drwOkMsg += "\n另已复制到出图状态装配体钣金目录:\n"
                                + string.Join("\n", mirroredAssemblyPaths);
                        }

                        Console.WriteLine(drwOkMsg);
                        Debug.WriteLine(drwOkMsg);
                        return;
                    }

                    const string failHint =
                        "导出 DWG 失败或未更新（常见原因：目标 DWG 已在 CAD 中打开被占用）。请关闭占用程序后重试 copyfile。";
                    Console.WriteLine(failHint);
                    Debug.WriteLine(failHint);
                    if (!string.IsNullOrEmpty(exportedDwgPath))
                    {
                        Debug.WriteLine($"drw2dwg.run 返回: {exportedDwgPath}");
                    }

                    swApp?.SendMsgToUser(failHint);
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"导出DWG异常: {ex.Message}");
                    Debug.WriteLine($"导出DWG文件失败: {ex.Message}");
                    swApp?.SendMsgToUser($"导出 DWG 失败：{ex.Message}");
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
                Debug.WriteLine($"DWG文件不存在: {filePath}");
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
        }
        catch (OperationCanceledException)
        {
            Debug.WriteLine("copyfile 命令已中止");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"复制文件到剪贴板失败: {ex.Message}");
            Debug.WriteLine($"复制文件到剪贴板失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1017, "复制当前零件", "将当前零件文件路径复制到剪贴板（不创建副本）", "copy_current_sldprt", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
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

            // 直接复制当前文件路径到剪贴板，不创建副本
            if (TryCopyFilePathsToClipboard(new[] { sourcePath }, out string? clipboardError))
            {
                string fileName = Path.GetFileName(sourcePath);
                swApp.SendMsgToUser($"已复制到剪贴板: {fileName}");
                Debug.WriteLine($"复制零件路径到剪贴板: {sourcePath}");
            }
            else
            {
                swApp.SendMsgToUser($"复制到剪贴板失败: {clipboardError}");
                Debug.WriteLine($"复制零件路径到剪贴板失败: {clipboardError}");
            }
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

    /// <summary>复制 sldprt 为同目录 *_副本 文件，并将新文件路径放入剪贴板（可在资源管理器中粘贴）。</summary>
    private void CopySldprtAsDuplicateToClipboard(string sourcePath, Action<string> notifyUser)
    {
        string targetPath = BuildUniquePartCopyPath(sourcePath);
        File.Copy(sourcePath, targetPath, false);

        string targetName = Path.GetFileName(targetPath);
        if (!TryCopyFilePathsToClipboard(new[] { targetPath }, out string? clipboardError))
        {
            string msg = $"已复制: {targetName}，但复制到剪贴板失败：{clipboardError}";
            notifyUser(msg);
            Debug.WriteLine($"已复制零件: {sourcePath} -> {targetPath}；剪贴板失败: {clipboardError}");
            return;
        }

        string okMsg = $"已复制并放入剪贴板: {targetName}";
        notifyUser(okMsg);
        Debug.WriteLine($"已复制零件: {sourcePath} -> {targetPath}，已复制到剪贴板");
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
            var tubeResult = NameSizeMatchService.ApplyWeldedSquareTubeLengthRule(swModel);
            Console.WriteLine($"=== 焊接方管长规则: 匹配 {tubeResult.Matched} 个, 已修改 {tubeResult.Changed} 个, 跳过 {tubeResult.Skipped} 个 ===");
            swModel.EditRebuild3();
            swApp.SendMsgToUser($"名称尺寸匹配完成：识别{result.ParsedCount}，不匹配{result.MismatchCount}，已替换{result.ReplacedCount}，失败{result.ReplaceFailCount}；焊接方管长：匹配{tubeResult.Matched}，修改{tubeResult.Changed}，跳过{tubeResult.Skipped}");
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



    [SolidWorksAddinStudy.Command(1016, "标折弯尺寸", "自动标注选中视图的折弯尺寸", "dimension_bends", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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

            // SW 命令回调可能仍落在旧 core；与右键 ExecuteRegisteredMethod 一致，先热重载并转发到活动 core。
            if (PluginHotReload.TryReloadIfStaleHost(this, out _, out string reloadMsg, out bool reloadOk))
            {
                if (!reloadOk)
                {
                    swApp.SendMsgToUser(reloadMsg);
                    return;
                }

                if (PluginHotReload.TryExecuteCommandOnActiveCore("标折弯尺寸", out string? forwardErr) ||
                    PluginHotReload.TryExecuteCommandOnActiveCore("dimension_bends", out forwardErr))
                {
                    return;
                }

                swApp.SendMsgToUser(
                    "插件已热重载，但当前菜单仍指向旧 core。\n请再点一次「标折弯尺寸」。" +
                    (string.IsNullOrWhiteSpace(forwardErr) ? "" : "\n" + forwardErr) +
                    (string.IsNullOrWhiteSpace(reloadMsg) ? "" : "\n" + reloadMsg));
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
        finally
        {
            EndCancelableCommand();
        }
    }

    [SolidWorksAddinStudy.Command(1040, "选中视图标总长宽", "在工程图中选中一个视图后，为该视图可见几何包络添加水平与竖直总体尺寸", "dimension_selected_view_overall_size", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
    private void DimensionSelectedViewOverallSize()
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

            var adder = new AddSizeDimensionForDrawing(swApp, swModel);
            if (!adder.TryAutoAddSizeForSelection(out string err))
            {
                if (!string.IsNullOrEmpty(err))
                    swApp.SendMsgToUser(err);
                else if (!string.IsNullOrEmpty(adder.strError))
                    swApp.SendMsgToUser(adder.strError);
                else
                    swApp.SendMsgToUser("标注未完成。");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DimensionSelectedViewOverallSize failed: {ex.Message}");
            swApp?.SendMsgToUser($"选中视图标总长宽失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1031, "螺纹孔视图标注", "选中视图或视图中零件/面/边：列举螺纹相关特征与面数，或标注孔直径；孔向导名称含 M 规格时可改写尺寸显示（OnlyPrintFeatureTypeNames、ReplaceHoleWizardDiameterTextWithThreadLabel）", "dimension_thread_holes", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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

            // 每次命令执行强制出尺寸，避免加载旧 DLL 时 threadhol_dim 静态字段仍为 true
            threadhol_dim.OnlyPrintFeatureTypeNames = false;
            threadhol_dim.DimensionThreadHolesFromDrawingSelection(swApp);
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

    [SolidWorksAddinStudy.Command(1071, "生成工艺流程", "按零件特征与喷漆标注更新零件/工程图「工艺流程」自定义属性（与 newdrw 同源；注释文本仅 newdrw 首次出图插入）", "apply_process_flow", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
    private void ApplyProcessFlow()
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
                BridgeAutomationContext.NotifyUser(swApp, "请先打开零件或工程图文档");
                return;
            }

            drawing_process_flow.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            BridgeAutomationContext.NotifyUser(swApp, "命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ApplyProcessFlow failed: {ex.Message}");
            BridgeAutomationContext.NotifyUser(swApp, $"生成工艺流程失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1070, "攻牙孔规格圆弧", "选中视图或视图中零件：在攻牙孔位置绘制规格直径圆弧（M4→Ø4 mm）；已有圆弧数等于实际螺纹数则跳过", "draw_tap_hole_spec_arcs", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
    private void DrawTapHoleSpecArcs()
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

            threadhol_dim.DrawTapHoleSpecDiameterArcsFromDrawingSelection(swApp);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DrawTapHoleSpecArcs failed: {ex.Message}");
            swApp?.SendMsgToUser($"攻牙孔规格圆弧失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1060, "选中视图折弯线端点检查", "选中视图：折弯线端点须被零件可见几何线穿过，否则弹窗提示", "check_selected_view_bend_line_endpoint", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
    private void CheckSelectedViewBendLineEndpoint()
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
                swApp.SendMsgToUser("请先打开工程图文档");
                return;
            }

            selected_view_bend_line_endpoint_check.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"选中视图折弯线端点检查失败：{ex.Message}");
            swApp?.SendMsgToUser($"选中视图折弯线端点检查失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1058, "选中视图圆弧折弯距检查", "选中视图：圆心到折弯距离须>2×板厚+圆半径，不足弹窗提示会拉孔", "check_selected_view_arc_bend_clearance", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
    private void CheckSelectedViewArcBendClearance()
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
                swApp.SendMsgToUser("请先打开工程图文档");
                return;
            }

            selected_view_arc_bend_clearance.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"选中视图圆弧折弯距检查失败：{ex.Message}");
            swApp?.SendMsgToUser($"选中视图圆弧折弯距检查失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1023, "选中视图折弯注释字号", "仅修改选中视图中带上/下折弯注释的字号（纸面固定2mm，自动按视图比例补偿）", "set_selected_view_bend_note_size", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true)]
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

            selected_view_note_text_size.run(swApp, swModel);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"设置选中视图折弯注释字号失败: {ex.Message}");
            swApp?.SendMsgToUser($"设置选中视图折弯注释字号失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1072, "上传标注到零件修改库", "将当前选中的尺寸标注（零件名 + 尺寸值）写入 E:\\my_data\\part_modifications.db", "upload_part_modification_dimension", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
    private string UploadPartModificationDimension()
    {
        try
        {
            if (swApp == null)
            {
                return "SolidWorks 未初始化";
            }

            ModelDoc2? swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null)
            {
                swApp.SendMsgToUser("请先打开零件或工程图，并选中一个尺寸标注");
                return "没有打开的文档";
            }

            if (!PartModificationRecorder.TryRecordFromSelectedAnnotation(
                    swModel,
                    "context_menu_annotation",
                    out string msg))
            {
                swApp.SendMsgToUser(msg);
                return msg;
            }

            Debug.WriteLine(msg);
            swApp.SendMsgToUser(msg);
            return msg;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"上传标注到零件修改库失败: {ex.Message}");
            swApp?.SendMsgToUser($"上传标注到零件修改库失败: {ex.Message}");
            return ex.Message;
        }
    }

    [SolidWorksAddinStudy.Command(1073, "检查尺寸变更遗留", "按尺寸变更规则库扫描当前零件拓扑圆直径，若仍含旧值则弹窗提示", "check_dimension_changes", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private string CheckDimensionChangesCommand()
    {
        try
        {
            if (swApp == null)
            {
                return "SolidWorks 未初始化";
            }

            ModelDoc2? swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                string msg = "请先打开一个零件文档";
                swApp.SendMsgToUser(msg);
                return msg;
            }

            var hits = PartDimensionChangeChecker.CheckPart(swModel);
            if (hits.Count == 0)
            {
                string ok = $"零件「{swModel.GetTitle()}」未检测到尺寸变更遗留";
                swApp.SendMsgToUser(ok);
                return ok;
            }

            PartDimensionChangeChecker.RunAndNotify(swApp, swModel);
            return PartDimensionChangeChecker.FormatHitsMessage(swModel.GetTitle() ?? "当前零件", hits);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"检查尺寸变更遗留失败: {ex.Message}");
            swApp?.SendMsgToUser($"检查尺寸变更遗留失败: {ex.Message}");
            return ex.Message;
        }
    }

    [SolidWorksAddinStudy.Command(1074, "查看缩略图", "查询选中零件在数据库中的缩略图并显示；没有则提示「没有缩略图」", "show_part_thumbnail", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ShowPartThumbnail()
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
                swApp.SendMsgToUser("请先打开零件或装配体文档");
                return;
            }

            int docType = swModel.GetType();
            string partPath;
            string partName;

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                // 当前文档就是零件
                partPath = swModel.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
                {
                    swApp.SendMsgToUser("当前零件尚未保存到磁盘");
                    return;
                }
                partName = Path.GetFileNameWithoutExtension(partPath);
            }
            else if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                // 装配体：取选中的组件
                if (!TryResolveTopologyQueryTargetPart(out ModelDoc2 targetPart, out _, out string? resolveError))
                {
                    swApp.SendMsgToUser(resolveError ?? "请在装配体中选中目标零件（面/实体/组件）");
                    return;
                }
                partPath = targetPart.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
                {
                    swApp.SendMsgToUser("选中的零件尚未保存到磁盘");
                    return;
                }
                partName = Path.GetFileNameWithoutExtension(partPath);
            }
            else
            {
                swApp.SendMsgToUser("本命令仅在零件或装配体窗口中可用");
                return;
            }

            var db = new PartDrawingDimensionDatabase();
            byte[]? png = db.QueryThumbnailForDisplay(partPath, out bool hasThumbnail);

            if (!hasThumbnail || png == null || png.Length == 0)
            {
                swApp.SendMsgToUser($"零件「{partName}」在数据库中没有缩略图");
                return;
            }

            // 将缩略图保存为临时文件并用默认图片查看器打开
            string tempFile = Path.Combine(Path.GetTempPath(), $"sw_thumbnail_{partName}_{DateTime.Now:yyyyMMddHHmmss}.png");
            File.WriteAllBytes(tempFile, png);
            try
            {
                Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
                swApp.SendMsgToUser($"零件「{partName}」缩略图已打开 ({png.Length} bytes)");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"打开缩略图文件失败: {ex.Message}");
                swApp.SendMsgToUser($"缩略图已保存到 {tempFile}，但无法自动打开: {ex.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"查看缩略图失败：{ex.Message}");
            swApp?.SendMsgToUser($"查看缩略图失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1075, "检查边线法兰位置", "检查当前零件所有边线法兰的法兰位置是否为包板厚；全部包板厚则可直接改板厚，否则列出未包板厚的法兰", "check_edge_flange_position", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true)]
    private string CheckEdgeFlangePositionCommand()
    {
        try
        {
            if (swApp == null)
            {
                return "SolidWorks 未初始化";
            }

            ModelDoc2? swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                string msg = "请先打开一个零件文档";
                swApp.SendMsgToUser(msg);
                return msg;
            }

            var result = tools.EdgeFlangePositionChecker.CheckAllEdgeFlanges(swModel);
            string message = result.FormatMessage();
            swApp.SendMsgToUser(message);
            return message;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"检查边线法兰位置失败：{ex.Message}");
            swApp?.SendMsgToUser($"检查边线法兰位置失败：{ex.Message}");
            return ex.Message;
        }
    }

    [SolidWorksAddinStudy.Command(1024, "关闭并删除工程图", "关闭当前工程图并删除对应drw文件", "close_delete_drw", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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

            tools.close_delete_drw.run(swApp, swModel);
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

    [SolidWorksAddinStudy.Command(1042, "BOM子装配体导出为SLDPRT", "与「导出BOM（装配体）」同源刷新清单（不写 Excel），将 BOM 中全部子装配体另存为零件到装配体目录下「模型」文件夹", "export_bom_subassemblies_sldprt", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private async void ExportBomSubAssembliesToSldprtInModelsFolder()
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
                swApp.SendMsgToUser("请先打开并激活一个已保存的装配体文档。");
                return;
            }

            string motherAsmPath = swModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(motherAsmPath) || !File.Exists(motherAsmPath))
            {
                swApp.SendMsgToUser("当前装配体尚未保存或磁盘上找不到文件，请先保存后再执行本命令。");
                return;
            }

            CommandCancelManager.ThrowIfCancellationRequested();

            int bomRc = await asm2bom.run(
                swApp,
                swModel,
                "装配体",
                exportExcel: false,
                taskPaneCollectionMode: false,
                writePartCustomPropertiesInTaskPaneMode: false,
                embedThumbnailsInExcel: false);
            if (bomRc != 0)
            {
                swApp.SendMsgToUser("刷新装配体 BOM 清单失败（与「导出BOM（装配体）」同源），请查看输出窗口或先保存装配体重试。");
                return;
            }

            List<BomPartExportInfo> bomRows = asm2bom.GetLastBomParts();
            if (bomRows == null || bomRows.Count == 0)
            {
                swApp.SendMsgToUser("BOM 中未找到子装配体项（清单为空）。");
                return;
            }

            string? motherDir = Path.GetDirectoryName(motherAsmPath);
            if (string.IsNullOrEmpty(motherDir))
            {
                swApp.SendMsgToUser("无法解析装配体所在目录。");
                return;
            }

            string outDir = Path.Combine(motherDir, "模型");
            Directory.CreateDirectory(outDir);

            var pathToComp = BuildSubassemblyPathToComponentMap((AssemblyDoc)swModel);
            var distinctAsmPaths = new List<string>();
            var seenPath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (BomPartExportInfo row in bomRows)
            {
                string p = row.PartPath?.Trim() ?? string.Empty;
                if (!p.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) || !File.Exists(p))
                {
                    continue;
                }

                if (string.Equals(p, motherAsmPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (seenPath.Add(p))
                {
                    distinctAsmPaths.Add(p);
                }
            }

            if (distinctAsmPaths.Count == 0)
            {
                swApp.SendMsgToUser("BOM 清单中无已保存路径的子装配体文件（已排除顶层装配体自身）。");
                return;
            }

            string motherTitle = swModel.GetTitle();
            int ok = 0;
            int fail = 0;
            foreach (string subAsmPath in distinctAsmPaths)
            {
                CommandCancelManager.ThrowIfCancellationRequested();

                string baseName = Path.GetFileNameWithoutExtension(subAsmPath);
                if (string.IsNullOrWhiteSpace(baseName))
                {
                    Debug.WriteLine($"[BOM→SLDPRT] 跳过无效文件名: {subAsmPath}");
                    fail++;
                    continue;
                }

                string safeBase = SanitizeFileNameForDisk(baseName);
                string targetPath = Path.Combine(outDir, safeBase + ".sldprt");

                ModelDoc2? asmDoc = TryGetAssemblyModelDocForBomSldprtExport(swApp, pathToComp, subAsmPath);
                if (asmDoc == null)
                {
                    Debug.WriteLine($"[BOM→SLDPRT] 无法打开子装配体: {subAsmPath}");
                    fail++;
                    continue;
                }

                int activateErrors = 0;
                swApp.ActivateDoc3(
                    asmDoc.GetTitle(),
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref activateErrors);

                asmDoc.ClearSelection2(true);
                int saveErrors = 0;
                int saveWarnings = 0;
                bool saveOk = asmDoc.Extension.SaveAs(
                    targetPath,
                    (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    null,
                    ref saveErrors,
                    ref saveWarnings);
                bool exists = File.Exists(targetPath);
                long size = exists ? new FileInfo(targetPath).Length : 0;
                if (!saveOk || saveErrors != 0 || !exists || size <= 0)
                {
                    Debug.WriteLine($"[BOM→SLDPRT] 失败 {subAsmPath} → {targetPath} saveOk={saveOk} err={saveErrors} warn={saveWarnings}");
                    fail++;
                    continue;
                }

                Debug.WriteLine($"[BOM→SLDPRT] 已导出 {targetPath}");
                ok++;
            }

            int reActErr = 0;
            swApp.ActivateDoc3(
                motherTitle,
                true,
                (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                ref reActErr);

            swApp.SendMsgToUser(
                $"BOM 子装配体导出完成。\n输出目录：{outDir}\n成功 {ok} 个，失败 {fail} 个（详见调试输出）。");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"BOM 子装配体导出为 SLDPRT 失败：{ex.Message}");
            swApp?.SendMsgToUser($"BOM 子装配体导出为 SLDPRT 失败：{ex.Message}");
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
    [SolidWorksAddinStudy.Command(1028, "刷新模型", "刷新 BOM 出图状态并同步 AppData 流程 XML（管件 STEP 请用「导出STEP（方管）」）", "refresh_model_and_workflow", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false)]
    private void ToolbarRefreshPartDrawingStatus()
    {
        var cmdSw = Stopwatch.StartNew();
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2 swModel = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                swApp,
                null,
                out string resolveErr);
            if (swModel == null)
            {
                swApp.SendMsgToUser(
                    string.IsNullOrEmpty(resolveErr)
                        ? "没有打开的文档"
                        : resolveErr);
                return;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                swApp.SendMsgToUser("当前文档不是装配体");
                return;
            }

            // 先通知 TS 端打开进度弹窗（工具栏队列），再执行实际刷新
            SwToolbarEnqueueClient.TryEnqueue("refresh_model_and_workflow");

            PartDrawingRefreshOutcome outcome = PartDrawingStatusService.RefreshFromAssemblyModel(swApp, swModel);
            cmdSw.Stop();
            if (!outcome.Ok)
            {
                swApp.SendMsgToUser(outcome.ErrorMessage);
                return;
            }

            string tip = string.IsNullOrEmpty(outcome.WorkflowSummary)
                ? $"已刷新 {outcome.Parts.Count} 条零件出图状态（{cmdSw.ElapsedMilliseconds}ms）。"
                : $"已刷新 {outcome.Parts.Count} 条；{outcome.WorkflowSummary}（{cmdSw.ElapsedMilliseconds}ms）。";
            swApp.SendMsgToUser(tip);
            Debug.WriteLine($"ToolbarRefreshPartDrawingStatus: 总耗时 {cmdSw.ElapsedMilliseconds}ms");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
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

    [SolidWorksAddinStudy.Command(1049, "添加喷漆信息", "写入喷漆件向量库（含喷漆颜色，不改零件属性）", "mark_painted_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void MarkPaintedPart()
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
                swApp.SendMsgToUser("请先打开一个零件或装配体文档");
                return;
            }

            PaintedPartVectorStore.Initialize();
            if (!PaintedPartMarkHelper.TryMarkDocumentWithPaintColorPrompt(swApp, swModel, out string msg))
            {
                if (!string.Equals(msg, "已取消", StringComparison.Ordinal))
                {
                    swApp.SendMsgToUser(msg);
                }

                return;
            }

            Debug.WriteLine(msg);
            swApp.SendMsgToUser(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"标注喷漆件失败：{ex.Message}");
            swApp?.SendMsgToUser($"标注喷漆件失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1050, "查询喷漆件标注", "按文档名在喷漆件向量库中检索（语义相似或名称匹配）", "query_painted_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void QueryPaintedPart()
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
                swApp.SendMsgToUser("请先打开一个零件或装配体文档");
                return;
            }

            string filePath = swModel.GetPathName()?.Trim() ?? string.Empty;
            string queryName = string.IsNullOrEmpty(filePath)
                ? swModel.GetTitle()
                : Path.GetFileNameWithoutExtension(filePath);

            PaintedPartVectorStore.Initialize();

            if (!string.IsNullOrEmpty(filePath)
                && PaintedPartVectorStore.TryIsPaintedPart(filePath, out bool isPainted)
                && isPainted)
            {
                string exactMsg = $"当前文档已在喷漆件库中：{queryName}";
                Debug.WriteLine(exactMsg);
                swApp.SendMsgToUser(exactMsg);
                return;
            }

            var hits = PaintedPartVectorStore.SearchSimilar(queryName, topK: 8);
            if (hits.Count == 0)
            {
                swApp.SendMsgToUser($"喷漆件库中未找到与「{queryName}」相近的记录");
                return;
            }

            var lines = new List<string> { $"查询「{queryName}」相似喷漆件（共 {hits.Count} 条）：" };
            int i = 0;
            foreach (var (docName, path, docType, score) in hits)
            {
                i++;
                lines.Add($"{i}. {docName} [{docType}] 相似度={score.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}");
                lines.Add($"   {path}");
            }

            string msg = string.Join(System.Environment.NewLine, lines);
            Debug.WriteLine(msg);
            swApp.SendMsgToUser(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"查询喷漆件失败：{ex.Message}");
            swApp?.SendMsgToUser($"查询喷漆件失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1051, "清除喷漆信息", "从喷漆件向量库删除记录（与右键「喷漆」菜单同源）", "delete_painted_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void DeletePaintedPart()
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
                swApp.SendMsgToUser("请先打开一个零件或装配体文档");
                return;
            }

            PaintedPartVectorStore.Initialize();
            if (!PaintedPartVectorStore.TryDeleteDocumentPaintedPart(swModel, out string msg))
            {
                swApp.SendMsgToUser(msg);
                return;
            }

            Debug.WriteLine(msg);
            swApp.SendMsgToUser(msg);
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"删除喷漆件标注失败：{ex.Message}");
            swApp?.SendMsgToUser($"删除喷漆件标注失败：{ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1035, "删除报错配合", "重建装配体后删除根装配体及子装配体中带重建错误的配合（GetErrorCode2≠0）", "delete_broken_mates", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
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

            int deleted = tools.delete_broken_mates.Run(swApp, swModel);
            string msg = deleted == 0
                ? "未发现带重建错误的配合（请先查看特征树是否确有报错配合）。详细扫描日志见插件输出窗口。"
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

    /// <summary>在资源管理器中打开装配体所在目录（原命令 1038；可由后续桥接等调用）。</summary>
    public static void OpenAssemblyFolderFromUi(SldWorks? swApp)
    {
        try
        {
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
            string? folder = TryGetAssemblyFolderPath(active);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                swApp.SendMsgToUser(
                    "无法定位装配体文件夹：请打开已保存的装配体，或在零件出图状态页执行相关命令后再试。");
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
            Debug.WriteLine($"已打开装配体文件夹: {folder}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开装配体文件夹失败: {ex.Message}");
            swApp?.SendMsgToUser($"打开文件夹失败: {ex.Message}");
        }
    }

    [SolidWorksAddinStudy.Command(1039, "列出零件特征", "输出特征树中每项的名称与 API 类型名（GetTypeName2）；装配体中须选中目标零件上的对象", "list_part_features", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true)]
    private void ListPartFeaturesNamesAndTypes()
    {
        try
        {
            StartCancelableCommand();
            if (swApp == null)
            {
                Debug.WriteLine("SolidWorks 未初始化");
                return;
            }

            ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
            if (active == null)
            {
                swApp.SendMsgToUser("请先打开零件或装配体文档");
                return;
            }

            List<ModelDoc2> targets = new List<ModelDoc2>();
            if (active.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                targets.Add(active);
            }
            else if (active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                targets = CollectSelectedPartDocuments(active);
                if (targets.Count == 0)
                {
                    swApp.SendMsgToUser("装配体中请在要列举特征的零件上选中面、实体或组件。");
                    return;
                }

                if (targets.Count > 1)
                {
                    swApp.SendMsgToUser("请只选中一个零件（当前解析到多个零件文档）。");
                    return;
                }
            }
            else
            {
                swApp.SendMsgToUser("本命令仅在零件或装配体窗口中可用。");
                return;
            }

            var sb = new StringBuilder();
            foreach (ModelDoc2 part in targets)
            {
                string label = part.GetPathName();
                if (string.IsNullOrWhiteSpace(label))
                {
                    label = part.GetTitle();
                }

                sb.AppendLine($"=== 零件: {label} ===");
                AppendPartFeatureTreeToStringBuilder(part, sb);
                sb.AppendLine();
            }

            string text = sb.ToString();
            Debug.WriteLine(text);
            Console.WriteLine(text);
            swApp.SendMsgToUser("特征列表已写入调试输出与插件 Console 日志（见 TS 插件日志或 AppData 下 plugin_runtime_log.txt）。");
        }
        catch (OperationCanceledException)
        {
            swApp?.SendMsgToUser("命令已中止");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"列出零件特征失败：{ex.Message}");
            swApp?.SendMsgToUser($"列出零件特征失败：{ex.Message}");
        }
    }

    private static void AppendPartFeatureTreeToStringBuilder(ModelDoc2 partDoc, StringBuilder sb)
    {
        Feature? f = partDoc.FirstFeature() as Feature;
        while (f != null)
        {
            AppendFeatureAndSubFeatures(f, sb, 0);
            f = f.GetNextFeature() as Feature;
        }
    }

    private static void AppendFeatureAndSubFeatures(Feature feat, StringBuilder sb, int depth)
    {
        string indent = new string(' ', depth * 2);
        string name = feat.Name?.Trim() ?? "(无名)";
        string typeName;
        try
        {
            typeName = feat.GetTypeName2()?.Trim() ?? "";
        }
        catch
        {
            typeName = "(GetTypeName2 失败)";
        }

        if (string.IsNullOrEmpty(typeName))
        {
            typeName = "(空类型)";
        }

        sb.AppendLine($"{indent}{name} | {typeName}");

        Feature? sub = feat.GetFirstSubFeature() as Feature;
        while (sub != null)
        {
            AppendFeatureAndSubFeatures(sub, sb, depth + 1);
            sub = sub.GetNextSubFeature() as Feature;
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
        CommandCancelManager.ArmCancelListening();
        CommandCancelManager.ThrowIfCancellationRequested();
    }

    private void EndCancelableCommand()
    {
        CommandCancelManager.DisarmCancelListening();
    }

    /// <summary>子装配体磁盘路径 → 组件（用于优先 <see cref="Component2.GetModelDoc2"/>，避免重复静默打开）。</summary>
    private static Dictionary<string, Component2> BuildSubassemblyPathToComponentMap(AssemblyDoc asmDoc)
    {
        var map = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
        object[]? comps = asmDoc.GetComponents(false) as object[];
        if (comps == null)
        {
            return map;
        }

        foreach (object obj in comps)
        {
            if (obj is not Component2 comp)
            {
                continue;
            }

            string p = comp.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(p) || !p.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!map.ContainsKey(p))
            {
                map[p] = comp;
            }
        }

        return map;
    }

    private static bool TryExportSldasmToSldprtInFolder(
        SldWorks app,
        string asmPath,
        string outputDir,
        out string? errorMessage)
    {
        errorMessage = null;
        asmPath = asmPath.Trim();
        if (string.IsNullOrWhiteSpace(asmPath) || !File.Exists(asmPath))
        {
            errorMessage = "装配体文件不存在";
            return false;
        }

        if (!asmPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "不是 .sldasm 文件";
            return false;
        }

        string baseName = Path.GetFileNameWithoutExtension(asmPath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            errorMessage = "无法解析文件名";
            return false;
        }

        string safeBase = SanitizeFileNameForDisk(baseName);
        string targetPath = Path.Combine(outputDir, safeBase + ".sldprt");

        string fullAsmPath = Path.GetFullPath(asmPath);
        ModelDoc2? asmDoc = app.GetOpenDocumentByName(fullAsmPath) as ModelDoc2;
        bool openedHere = false;
        if (asmDoc == null)
        {
            int openErrors = 0;
            int openWarnings = 0;
            asmDoc = app.OpenDoc6(
                    fullAsmPath,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref openErrors,
                    ref openWarnings)
                as ModelDoc2;
            openedHere = asmDoc != null;
            if (asmDoc == null)
            {
                errorMessage = $"打开失败 errors={openErrors}, warnings={openWarnings}";
                return false;
            }
        }

        int activateErrors = 0;
        app.ActivateDoc3(
            asmDoc.GetTitle(),
            true,
            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
            ref activateErrors);

        asmDoc.ClearSelection2(true);
        int saveErrors = 0;
        int saveWarnings = 0;
        bool saveOk = asmDoc.Extension.SaveAs(
            targetPath,
            (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
            (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
            null,
            ref saveErrors,
            ref saveWarnings);
        bool exists = File.Exists(targetPath);
        long size = exists ? new FileInfo(targetPath).Length : 0;

        if (openedHere)
        {
            fast_document_close.CloseWithoutSave(app, asmDoc, fullAsmPath);
        }

        if (!saveOk || saveErrors != 0 || !exists || size <= 0)
        {
            errorMessage = $"SaveAs 失败 saveOk={saveOk}, errors={saveErrors}, warnings={saveWarnings}";
            return false;
        }

        LastExportedSubAsmSldprtPath = targetPath;
        return true;
    }

    private static ModelDoc2? TryGetAssemblyModelDocForBomSldprtExport(
        SldWorks app,
        Dictionary<string, Component2> pathToComp,
        string subAsmFullPath)
    {
        if (pathToComp.TryGetValue(subAsmFullPath, out Component2? comp))
        {
            ModelDoc2? fromComp = comp.GetModelDoc2() as ModelDoc2;
            if (fromComp != null)
            {
                return fromComp;
            }
        }

        if (!File.Exists(subAsmFullPath))
        {
            return null;
        }

        int errors = 0;
        int warnings = 0;
        return app.OpenDoc6(
                subAsmFullPath,
                (int)swDocumentTypes_e.swDocASSEMBLY,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                "",
                ref errors,
                ref warnings)
            as ModelDoc2;
    }

    private static string SanitizeFileNameForDisk(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string result = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            result = result.Replace(c, '_');
        }

        return result;
    }

    private const string Sus201MaterialName = "sus201";

    private static readonly string[] Sus201MaterialNameCandidates =
    {
        Sus201MaterialName,
        "SUS201",
        "SUS 201",
    };

    private static string? _cachedSus201MaterialDatabase;

    private static bool IsPartMaterialAlreadySus201(ModelDoc2 partDoc)
    {
        if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            return false;
        }

        var part = (PartDoc)partDoc;
        foreach (string configName in GetPartConfigurationNames(partDoc))
        {
            string materialName = part.GetMaterialPropertyName2(configName, out _) ?? string.Empty;
            if (!IsSus201MaterialName(materialName))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSus201MaterialName(string materialName)
    {
        if (string.IsNullOrWhiteSpace(materialName))
        {
            return false;
        }

        string normalized = materialName.Trim().Replace(" ", string.Empty);
        return normalized.Equals("sus201", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TrySetPartMaterialToSus201(SldWorks swApp, ModelDoc2 partDoc, out string? errorMessage)
    {
        errorMessage = null;
        if (swApp == null)
        {
            errorMessage = "SolidWorks 未初始化";
            return false;
        }

        if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
        {
            errorMessage = "不是零件文档";
            return false;
        }

        var part = (PartDoc)partDoc;
        string[] configNames = GetPartConfigurationNames(partDoc);
        foreach (string configName in configNames)
        {
            if (!TryApplySus201Material(swApp, part, configName, out string? configError))
            {
                errorMessage = $"配置「{configName}」: {configError ?? "无法应用 sus201"}";
                return false;
            }
        }

        return true;
    }

    private static string[] GetPartConfigurationNames(ModelDoc2 partDoc)
    {
        object[]? namesObj = partDoc.GetConfigurationNames() as object[];
        if (namesObj == null || namesObj.Length == 0)
        {
            return new[] { "Default" };
        }

        return namesObj
            .Select(static o => o?.ToString()?.Trim() ?? string.Empty)
            .Where(static n => n.Length > 0)
            .ToArray();
    }

    private static bool TryApplySus201Material(
        SldWorks swApp,
        PartDoc part,
        string configName,
        out string? errorMessage)
    {
        errorMessage = null;
        var databasesToTry = BuildSus201MaterialDatabaseCandidates(swApp, part);

        foreach (string materialName in Sus201MaterialNameCandidates)
        {
            foreach (string database in databasesToTry)
            {
                try
                {
                    part.SetMaterialPropertyName2(configName, database, materialName);
                    string appliedName = part.GetMaterialPropertyName2(configName, out string appliedDb) ?? string.Empty;
                    if (IsSus201MaterialName(appliedName))
                    {
                        if (!string.IsNullOrWhiteSpace(appliedDb))
                        {
                            _cachedSus201MaterialDatabase = appliedDb.Trim();
                        }
                        else if (!string.IsNullOrWhiteSpace(database))
                        {
                            _cachedSus201MaterialDatabase = database.Trim();
                        }

                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"SetMaterialPropertyName2 失败 config={configName} db={database} mat={materialName}: {ex.Message}");
                }
            }
        }

        errorMessage = "未在已注册材质库中找到 sus201，请确认材质库路径与材质名称。";
        return false;
    }

    private static List<string> BuildSus201MaterialDatabaseCandidates(SldWorks swApp, PartDoc part)
    {
        var databases = new List<string>();

        void AddDatabase(string? database)
        {
            string trimmed = database?.Trim() ?? string.Empty;
            if (databases.Exists(d => string.Equals(d, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            databases.Add(trimmed);
        }

        AddDatabase(_cachedSus201MaterialDatabase);
        part.GetMaterialPropertyName2("Default", out string existingDb);
        AddDatabase(existingDb);

        object[]? registeredDbs = swApp.GetMaterialDatabases() as object[];
        if (registeredDbs != null)
        {
            foreach (object dbObj in registeredDbs)
            {
                AddDatabase(dbObj?.ToString());
            }
        }

        AddDatabase("solidworks materials.sldmat");
        AddDatabase(string.Empty);
        return databases;
    }


}}
