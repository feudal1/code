using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;
using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading;

namespace cad_tools
{
    public class draw_divider
    {
        private const string MergeLabelStyleName = "MergeDwgLabel";
        private static AcadDocument? _mergeCanvasDoc;
        private static Document? _mergeManagedDoc;

        /// <summary>
        /// 合并流程始终在空白新图上绘制，避免附着到用户已打开的图纸导致 SaveAs 失败。
        /// </summary>
        internal static AcadDocument? EnsureMergeCanvas(AcadApplication acadApp)
        {
            _mergeCanvasDoc = null;
            _mergeManagedDoc = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    _mergeCanvasDoc = acadApp.Documents.Add("");
                    try
                    {
                        _mergeCanvasDoc.Activate();
                    }
                    catch
                    {
                        // 部分环境下 Activate 可能失败，但新建文档仍可用
                    }

                    Thread.Sleep(50);
                    BindManagedDocumentFromCom(_mergeCanvasDoc);
                    if (_mergeManagedDoc != null)
                    {
                        merge_dwg.ResetDestEntityCount();
                        merge_dwg.SyncDestEntityCount(_mergeManagedDoc.Database);
                        Console.WriteLine($"合并画布已绑定：COM={_mergeCanvasDoc.Name}, NET={_mergeManagedDoc.Name}");
                    }
                    else
                    {
                        Console.WriteLine("警告：合并画布 COM 已创建，但未能绑定 .NET 文档。");
                    }

                    return _mergeCanvasDoc;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"创建合并用新文档失败（尝试 {attempt + 1}/3）：{ex.Message}");
                    if (attempt < 2)
                    {
                        Thread.Sleep(300);
                    }
                }
            }

            Console.WriteLine("警告：无法创建合并用新文档，将回退到活动文档（文件夹标签可能乱码）。");
            _mergeCanvasDoc = acadApp.ActiveDocument;
            BindManagedDocumentFromCom(_mergeCanvasDoc);
            return _mergeCanvasDoc;
        }

        internal static Document? GetMergeManagedDocument(AcadApplication? acadApp)
        {
            if (_mergeManagedDoc != null)
            {
                try
                {
                    _ = _mergeManagedDoc.Name;
                    return _mergeManagedDoc;
                }
                catch
                {
                    _mergeManagedDoc = null;
                }
            }

            if (_mergeCanvasDoc != null)
            {
                BindManagedDocumentFromCom(_mergeCanvasDoc);
            }

            return _mergeManagedDoc;
        }

        internal static void BindManagedDocumentFromCom(AcadDocument? comDoc)
        {
            if (comDoc == null)
            {
                return;
            }

            try
            {
                comDoc.Activate();
            }
            catch
            {
                // ignore
            }

            Thread.Sleep(20);

            Document? active = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (active != null && string.Equals(active.Name, comDoc.Name, StringComparison.OrdinalIgnoreCase))
            {
                _mergeManagedDoc = active;
                return;
            }

            foreach (Document doc in Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager)
            {
                if (string.Equals(doc.Name, comDoc.Name, StringComparison.OrdinalIgnoreCase))
                {
                    _mergeManagedDoc = doc;
                    return;
                }
            }
        }

        internal static AcadDocument? GetMergeCanvas(AcadApplication acadApp)
        {
            if (_mergeCanvasDoc != null)
            {
                try
                {
                    _ = _mergeCanvasDoc.Name;
                    return _mergeCanvasDoc;
                }
                catch
                {
                    _mergeCanvasDoc = null;
                }
            }

            return acadApp.ActiveDocument;
        }

        /// <summary>另存合并结果后关闭临时合并画布，避免钣金流程在 CAD 中残留空白图。</summary>
        private static void CloseMergeCanvas()
        {
            if (_mergeCanvasDoc == null)
            {
                return;
            }

            try
            {
                _mergeCanvasDoc.Close(false);
                Console.WriteLine("已关闭合并用临时 CAD 文档。");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"关闭合并用文档失败：{ex.Message}");
            }
            finally
            {
                _mergeCanvasDoc = null;
                _mergeManagedDoc = null;
            }
        }

        private static void EnsureMergeLabelTextStyleNet(Document doc, Transaction tr)
        {
            TextStyleTable styles = (TextStyleTable)tr.GetObject(doc.Database.TextStyleTableId, OpenMode.ForRead);
            TextStyleTableRecord style;
            if (styles.Has(MergeLabelStyleName))
            {
                style = (TextStyleTableRecord)tr.GetObject(styles[MergeLabelStyleName], OpenMode.ForWrite);
            }
            else
            {
                styles.UpgradeOpen();
                style = new TextStyleTableRecord { Name = MergeLabelStyleName };
                styles.Add(style);
                tr.AddNewlyCreatedDBObject(style, true);
            }

            try
            {
                style.FileName = "SimSun.ttf";
            }
            catch
            {
                try
                {
                    style.FileName = "gbcbig.shx";
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"设置合并标签中文字体失败：{ex.Message}");
                }
            }
        }

        static private bool ShouldSkipDwgFile(string dwgPath, string? excludeDwgPath)
        {
            if (string.IsNullOrWhiteSpace(excludeDwgPath))
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(dwgPath),
                    Path.GetFullPath(excludeDwgPath.Trim()),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 在指定位置写入文字
        /// </summary>
        /// <param name="text">要写入的文字</param>
        /// <param name="insertionPoint">插入点坐标 [x, y, z]</param>
        /// <param name="height">文字高度</param>
        static private void add_text(string text, double[] insertionPoint, double height)
        {
            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine("错误：无法连接到 AutoCAD 应用程序。");
                return;
            }

            Document? doc = GetMergeManagedDocument(acadApp);
            if (doc == null)
            {
                EnsureMergeCanvas(acadApp);
                doc = GetMergeManagedDocument(acadApp);
            }

            if (doc == null)
            {
                Console.WriteLine("添加文字失败：无合并用 .NET 文档。");
                return;
            }

            try
            {
                using DocumentLock docLock = doc.LockDocument();
                using Transaction tr = doc.Database.TransactionManager.StartTransaction();
                EnsureMergeLabelTextStyleNet(doc, tr);

                BlockTable bt = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                TextStyleTable styles = (TextStyleTable)tr.GetObject(doc.Database.TextStyleTableId, OpenMode.ForRead);

                DBText label = new DBText
                {
                    Position = new Point3d(insertionPoint[0], insertionPoint[1], insertionPoint.Length > 2 ? insertionPoint[2] : 0.0),
                    Height = height,
                    TextString = text,
                    TextStyleId = styles[MergeLabelStyleName],
                };
                ms.AppendEntity(label);
                tr.AddNewlyCreatedDBObject(label, true);
                tr.Commit();
                merge_dwg.SyncDestEntityCount(doc.Database);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"添加文字失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 递归处理文件夹（支持多层嵌套子文件夹）
        /// </summary>
        /// <param name="folderPath">文件夹路径</param>
        /// <param name="currentX">当前 X 起始位置</param>
        /// <param name="currentY">当前 Y 起始位置</param>
        /// <param name="partSpacing">零件间距</param>
        /// <param name="folderSpacing">文件夹间距</param>
        /// <param name="textHeight">文字高度</param>
        /// <param name="textOffsetY">文字 Y 偏移</param>
        /// <returns>返回占用区域的右上角坐标 [maxX, maxY]</returns>
        static private double[] process_folder_recursive(
            string folderPath,
            double currentX,
            double currentY,
            double partSpacing,
            double folderSpacing,
            double textHeight,
            double textOffsetY,
            string? excludeDwgPath = null)
        {
            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine($"错误：无法获取 AutoCAD 实例，跳过文件夹 {folderPath}");
                return new double[] { currentX, currentY };
            }

            AcadDocument? mergeDoc = GetMergeCanvas(acadApp);
            if (mergeDoc == null)
            {
                Console.WriteLine($"警告：当前没有合并用 AutoCAD 文档，尝试创建新文档...");
                mergeDoc = EnsureMergeCanvas(acadApp);
                if (mergeDoc == null)
                {
                    Console.WriteLine($"创建新文档失败，跳过文件夹 {folderPath}");
                    return new double[] { currentX, currentY };
                }
            }

            double folderStartY = currentY;
            double folderCurrentMaxX = currentX;
            double folderCurrentMaxY = currentY;
            
     
            // 2. 递归处理所有子文件夹（X 方向排列）
            var subDirectories = Directory.GetDirectories(folderPath);
            foreach (var subDir in subDirectories)
            {
                Console.WriteLine($"\n>> 进入子文件夹：{Path.GetFileName(subDir)}");
                
                var result = process_folder_recursive(
                    subDir,
                    currentX,      // 从当前 X 位置开始
                    folderStartY,  // 每个子文件夹都从相同的 Y 起始位置开始
                    partSpacing,
                    folderSpacing,
                    textHeight,
                    textOffsetY,
                    excludeDwgPath);
                
                if (result[0] > folderCurrentMaxX)
                {
                    folderCurrentMaxX = result[0];
                }
                if (result[1] > folderCurrentMaxY)
                {
                    folderCurrentMaxY = result[1];
                }
                
                // 下一个子文件夹从当前最大 X + 间距开始
                currentX = folderCurrentMaxX + folderSpacing;
            }
            
            // 1. 先处理当前文件夹中的 DWG 文件（Y 方向排列）
            var dwgFiles = Directory.GetFiles(folderPath, "*.dwg")
                .Where(f => !ShouldSkipDwgFile(f, excludeDwgPath))
                .ToArray();
            if (dwgFiles.Length > 0)
            {
                Console.WriteLine($"\n处理文件夹：{Path.GetFileName(folderPath)} 中的 {dwgFiles.Length} 个 DWG 文件");
                
                double dwgCurrentY = currentY;
                double dwgCurrentMaxX = currentX;
                
                foreach (var dwgFile in dwgFiles)
                {
                    Console.WriteLine($"  插入文件：{Path.GetFileName(dwgFile)}, 位置=({currentX:F2}, {dwgCurrentY:F2})");
                    var maxPoint = merge_dwg.run(dwgFile, currentX, dwgCurrentY, true, mergeDoc);
                    
                    if (maxPoint != null)
                    {
                        double partMaxX = maxPoint[0];
                        double partMaxY = maxPoint[1];
                        
                        if (partMaxX > dwgCurrentMaxX)
                        {
                            dwgCurrentMaxX = partMaxX;
                        }
                        if (partMaxY > folderCurrentMaxY)
                        {
                            folderCurrentMaxY = partMaxY;
                        }
                        
                        dwgCurrentY = partMaxY + partSpacing;
                    }
                }
                
                if (dwgCurrentMaxX > folderCurrentMaxX)
                {
                    folderCurrentMaxX = dwgCurrentMaxX;
                }
                
                // 在 DWG 内容左侧写入文件夹名称（仅当有 DWG 文件时）
                double textX = currentX + textOffsetY;
                double textY = currentY;
                add_text(Path.GetFileName(folderPath), new double[] { textX, textY, 0.0 }, textHeight);
                
                Console.WriteLine($"已绘制文件夹 {Path.GetFileName(folderPath)} 的 DWG 区域：X({currentX:F2} 到 {dwgCurrentMaxX:F2}), Y({currentY:F2} 到 {folderCurrentMaxY:F2})");
                
                currentX = dwgCurrentMaxX + folderSpacing;
            }

            return new double[] { folderCurrentMaxX, folderCurrentMaxY };
        }

        /// <summary>
        /// 处理文件夹遍历并为每个文件夹的 DWG 文件绘制边界框（支持多层嵌套子文件夹）
        /// </summary>
        /// <param name="folderPath">可选的文件夹路径，如果不提供则弹出选择对话框</param>
        /// <param name="outputPath">非空时将合并结果另存为该 DWG 绝对路径</param>
        /// <param name="keepOpen">true 时保存后重新打开合并文档并保持打开（不关闭）</param>
        /// <returns>成功时返回 outputPath（若提供）或 null</returns>
        static public string? process_subfolders_with_divider(string? folderPath = null, string? outputPath = null, bool keepOpen = false)
        {
            string? selectedFolder = folderPath;
            
            // 如果没有提供路径，则需要用户选择
            if (string.IsNullOrEmpty(selectedFolder))
            {
                // 在非 STA 线程上创建新线程来执行 UI 操作
                if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                {
                    var tcs = new System.Threading.Tasks.TaskCompletionSource<string?>();
                    var thread = new Thread(() =>
                    {
                        try { tcs.SetResult(FolderPicker.SelectFolder()); }
                        catch (Exception ex) { tcs.SetException(ex); }
                    });
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    
                    selectedFolder = tcs.Task.Result;
                }
                else
                {
                    // 直接在当前 STA 线程执行
                    selectedFolder = FolderPicker.SelectFolder();
                }
                
                if (string.IsNullOrEmpty(selectedFolder))
                {
                    Console.WriteLine("未选择文件夹，操作取消。");
                    return null;
                }
            }
            
            return ProcessFolderLogic(selectedFolder, outputPath, keepOpen);
        }

        /// <summary>
        /// 实际的文件夹处理逻辑
        /// </summary>
        static private string? ProcessFolderLogic(string selectedFolder, string? outputPath, bool keepOpen = false)
        {
            double partSpacing = 15.0;
            double folderSpacing = 100.0;
            double textHeight = 15;
            double textOffsetY = -30.0;
            
            Console.WriteLine($"\n开始处理文件夹：{selectedFolder}");
            Console.WriteLine($"参数设置：零件间距={partSpacing}, 文件夹间距={folderSpacing}, 文字高度={textHeight}");

            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                throw new InvalidOperationException("无法连接 AutoCAD，mergedwg 中止。");
            }

            if (EnsureMergeCanvas(acadApp) == null)
            {
                throw new InvalidOperationException("无法创建合并用空白 AutoCAD 文档。");
            }

            Document? managedDoc = GetMergeManagedDocument(acadApp);
            object? previousRegenMode = null;
            if (managedDoc != null)
            {
                try
                {
                    previousRegenMode = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("REGENMODE");
                    Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("REGENMODE", 0);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"警告：无法关闭 REGENMODE，合并可能较慢：{ex.Message}");
                }

                try
                {
                    managedDoc.Database.DisableUndoRecording(true);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"警告：无法关闭撤销记录：{ex.Message}");
                }
            }

            double[] result;
            try
            {
                result = process_folder_recursive(
                    selectedFolder,
                    0.0, 0.0,
                    partSpacing,
                    folderSpacing,
                    textHeight,
                    textOffsetY,
                    outputPath);
            }
            finally
            {
                if (managedDoc != null)
                {
                    try
                    {
                        managedDoc.Database.DisableUndoRecording(false);
                    }
                    catch
                    {
                        // ignore
                    }
                }

                if (previousRegenMode != null)
                {
                    try
                    {
                        Autodesk.AutoCAD.ApplicationServices.Application.SetSystemVariable("REGENMODE", previousRegenMode);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            Console.WriteLine($"\n所有处理完成！总占用区域：X(0 到 {result[0]:F2}), Y(0 到 {result[1]:F2})");

            int entityCount = managedDoc != null
                ? merge_dwg.CountModelSpaceEntities(managedDoc.Database)
                : 0;
            Console.WriteLine($"合并后模型空间实体数：{entityCount}");
            if (entityCount <= 1)
            {
                Console.WriteLine("警告：合并图几乎为空，请检查是否写入了错误的 CAD 文档。");
            }

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                if (managedDoc != null)
                {
                    // 多次 Insert 后内存库会残留符号表/图形缓存碎片；另存并重开与手动操作效果一致。
                    string refreshDir = Path.Combine(Path.GetTempPath(), "cad_mergedwg");
                    Directory.CreateDirectory(refreshDir);
                    string refreshPath = Path.Combine(refreshDir, $"merge_{DateTime.Now:yyyyMMdd_HHmmss}.dwg");
                    RefreshMergeCanvasBySaveReopen(acadApp, managedDoc, refreshPath);
                    managedDoc = GetMergeManagedDocument(acadApp);
                }

                ZoomMergeCanvasToExtents(acadApp);
                return null;
            }

            string targetPath = outputPath.Trim();
            string? targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            if (managedDoc == null)
            {
                throw new InvalidOperationException("合并完成但无 .NET 合并文档，无法另存为 DWG。");
            }

            using (DocumentLock saveLock = managedDoc.LockDocument())
            {
                managedDoc.Database.SaveAs(targetPath, DwgVersion.Current);
            }

            Console.WriteLine($"已另存合并 DWG: {targetPath}");

            if (keepOpen)
            {
                // 保存后重新打开合并文档，保持打开状态供用户查看
                CloseMergeCanvas();
                _mergeCanvasDoc = acadApp.Documents.Open(targetPath, false);
                try
                {
                    _mergeCanvasDoc.Activate();
                }
                catch
                {
                    // ignore
                }
                BindManagedDocumentFromCom(_mergeCanvasDoc);
                if (_mergeManagedDoc != null)
                {
                    merge_dwg.SyncDestEntityCount(_mergeManagedDoc.Database);
                }
                ZoomMergeCanvasToExtents(acadApp);
                Console.WriteLine($"已重新打开合并文档并保持打开：{targetPath}");
            }
            else
            {
                CloseMergeCanvas();
            }
            return targetPath;
        }

        /// <summary>
        /// 另存并重新打开合并画布，清除 Insert 累积的内存碎片（与用户手动另存为后重开效果相同）。
        /// </summary>
        private static void RefreshMergeCanvasBySaveReopen(AcadApplication acadApp, Document managedDoc, string savedPath)
        {
            using (DocumentLock saveLock = managedDoc.LockDocument())
            {
                managedDoc.Database.SaveAs(savedPath, DwgVersion.Current);
            }

            CloseMergeCanvas();

            _mergeCanvasDoc = acadApp.Documents.Open(savedPath, false);
            try
            {
                _mergeCanvasDoc.Activate();
            }
            catch
            {
                // ignore
            }

            BindManagedDocumentFromCom(_mergeCanvasDoc);
            if (_mergeManagedDoc != null)
            {
                merge_dwg.SyncDestEntityCount(_mergeManagedDoc.Database);
            }

            Console.WriteLine($"已刷新合并文档（另存重开）：{savedPath}");
        }

        private static void ZoomMergeCanvasToExtents(AcadApplication acadApp)
        {
            Document? doc = GetMergeManagedDocument(acadApp);
            if (doc == null)
            {
                return;
            }

            try
            {
                using DocumentLock docLock = doc.LockDocument();
                Editor ed = doc.Editor;

                if (merge_dwg.TryGetFullModelSpaceExtents(doc.Database, out Extents3d extents))
                {
                    ed.Command("_ZOOM", "_W", extents.MinPoint, extents.MaxPoint);
                    Console.WriteLine("已缩放至合并图全图范围。");
                }
                else
                {
                    ed.Command("_ZOOM", "_E");
                    Console.WriteLine("已执行 ZOOM E（无边界回退）。");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"缩放全图失败：{ex.Message}");
            }
        }

       
    }
}