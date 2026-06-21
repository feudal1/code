using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;
using System;
using System.IO;
using System.Windows.Forms;
using System.Threading;

namespace cad_tools
{
    public class draw_divider
    {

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
            
            // 确保有活动文档
            if (acadApp.ActiveDocument == null)
            {
                Console.WriteLine("警告：当前没有活动的 AutoCAD 文档，尝试创建新文档...");
                try
                {
                    // 如果没有活动文档，创建一个新文档
                    acadApp.Documents.Add("");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"创建新文档失败：{ex.Message}");
                    return;
                }
            }

            try
            {
                var textEntity = acadApp.ActiveDocument.ModelSpace.AddText(
                    text,
                    insertionPoint,
                    height
                );
                textEntity.Alignment = AcAlignment.acAlignmentLeft;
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
            double textOffsetY)
        {
            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine($"错误：无法获取 AutoCAD 实例，跳过文件夹 {folderPath}");
                return new double[] { currentX, currentY };
            }
            
            // 确保有活动文档
            if (acadApp.ActiveDocument == null)
            {
                Console.WriteLine($"警告：当前没有活动的 AutoCAD 文档，尝试创建新文档...");
                try
                {
                    acadApp.Documents.Add("");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"创建新文档失败：{ex.Message}，跳过文件夹 {folderPath}");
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
                    textOffsetY);
                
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
            var dwgFiles = Directory.GetFiles(folderPath, "*.dwg");
            if (dwgFiles.Length > 0)
            {
                Console.WriteLine($"\n处理文件夹：{Path.GetFileName(folderPath)} 中的 {dwgFiles.Length} 个 DWG 文件");
                
                double dwgCurrentY = currentY;
                double dwgCurrentMaxX = currentX;
                
                foreach (var dwgFile in dwgFiles)
                {
                    Console.WriteLine($"  插入文件：{Path.GetFileName(dwgFile)}, 位置=({currentX:F2}, {dwgCurrentY:F2})");
                    var maxPoint = merge_dwg.run(dwgFile, currentX, dwgCurrentY, true);
                    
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
        /// <returns>成功时返回 outputPath（若提供）或 null</returns>
        static public string? process_subfolders_with_divider(string? folderPath = null, string? outputPath = null)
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
            
            return ProcessFolderLogic(selectedFolder, outputPath);
        }

        /// <summary>
        /// 实际的文件夹处理逻辑
        /// </summary>
        static private string? ProcessFolderLogic(string selectedFolder, string? outputPath)
        {
            double partSpacing = 15.0;
            double folderSpacing = 100.0;
            double textHeight = 15;
            double textOffsetY = -30.0;
            
            Console.WriteLine($"\n开始处理文件夹：{selectedFolder}");
            Console.WriteLine($"参数设置：零件间距={partSpacing}, 文件夹间距={folderSpacing}, 文字高度={textHeight}");
            
            var result = process_folder_recursive(
                selectedFolder,
                0.0, 0.0,
                partSpacing,
                folderSpacing,
                textHeight,
                textOffsetY);
            
            Console.WriteLine($"\n所有处理完成！总占用区域：X(0 到 {result[0]:F2}), Y(0 到 {result[1]:F2})");

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                return null;
            }

            string targetPath = outputPath.Trim();
            string? targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            AcadDocument? acadDoc = acadApp?.ActiveDocument;
            if (acadDoc == null)
            {
                throw new InvalidOperationException("合并完成但无活动 AutoCAD 文档，无法另存为 DWG。");
            }

            acadDoc.SaveAs(targetPath, AcSaveAsType.ac2000_dwg);
            Console.WriteLine($"已另存合并 DWG: {targetPath}");
            return targetPath;
        }

       
    }
}