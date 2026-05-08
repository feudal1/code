//https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.ITableAnnotation_members.html
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace tools
{
    public class BomPartExportInfo
    {
        public string PartName { get; set; } = string.Empty;
        public string PartPath { get; set; } = string.Empty;
    }

    /// <summary>任务窗格零件列表行（与装配体 BOM 导出逻辑同源，但不经过 asm2bom 的缓存与任务窗格回调）。</summary>
    public class TaskPaneBomPartRow
    {
        public string PartName { get; set; } = string.Empty;
        public string PartType { get; set; } = string.Empty;
        public string Dimension { get; set; } = string.Empty;
        public string IsDrawn { get; set; } = "未出图";
        public string Quantity { get; set; } = string.Empty;
        /// <summary>零件文档完整路径（用于方管 STEP 路径推断等）。</summary>
        public string PartPath { get; set; } = string.Empty;
    }

    public class asm2bom
    {
        private static readonly object _bomCacheLock = new object();
        private static readonly object _topologyMatchLock = new object();
        private static readonly object _topologyResultCacheLock = new object();
        private static readonly Dictionary<string, bool> _tubeTopologyMatchCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        /// <summary>任务窗格专用采集模式结束时，由 <see cref="CollectPartRowsForTaskPaneAsync"/> 读取。</summary>
        private static List<TaskPaneBomPartRow>? _lastTaskPaneCollection;

        private static List<BomPartExportInfo> _lastBomParts = new List<BomPartExportInfo>();
        private static bool _hasGeneratedPartList = false;
        /// <summary>最近一次写入 <see cref="_lastBomParts"/> 的装配体完整路径（任务窗格采集模式不会更新此项）。</summary>
        private static string? _lastBomAssemblyFullPath;

        /// <summary>
        /// 删「说明」等列后，在零件号后依次插入 4 列；标准模板「数量」列保留在表最右侧。列索引由 <see cref="ResolveBomColumnIndicesFromTitles"/> 按标题解析。
        /// </summary>
        private const int BomColPartName = 0;
        /// <summary>无「单套数量」列时，数量读写在标准「数量」列，删说明/项目号并插入 4 列后典型为索引 5。</summary>
        private const int BomColQty = 5;
        private const int BomColDimension = 1;
        private const int BomColCategory = 2;
        private const int BomColDrawn = 3;

        /// <summary>横向扫描 BOM 表列标题时的上限（SolidWorks 返回无效列索引时会抛异常，用 continue 跳过而非 break）。</summary>
        private const int BomTableMaxColumnScan = 64;

        /// <summary>BOM 数据列索引（按 <see cref="GetColumnTitle2"/> 解析）；与删「说明」后插入列逻辑无关的模板可在前面增加「文档预览」「项目号」等列。</summary>
        private readonly struct BomColumnIndices
        {
            public readonly int PartName;
            /// <summary>数量读写的列（标准「数量」列，与插入的「规格尺寸」等并列时由标题解析）。</summary>
            public readonly int Qty;
            /// <summary>第二处「数量」列（极少见）；无「单套数量」时一般为 -1。</summary>
            public readonly int QtyFallbackRead;
            public readonly int Dimension;
            public readonly int Category;
            public readonly int Drawn;
            /// <summary>解析到「规格尺寸」列标题时为 true；未找到则不写入尺寸以免写到错误列。</summary>
            public readonly bool HasDimensionColumn;

            public BomColumnIndices(int partName, int qty, int qtyFallbackRead, int dimension, int category, int drawn, bool hasDimensionColumn)
            {
                PartName = partName;
                Qty = qty;
                QtyFallbackRead = qtyFallbackRead;
                Dimension = dimension;
                Category = category;
                Drawn = drawn;
                HasDimensionColumn = hasDimensionColumn;
            }
        }

        private static bool IsBomPartNameColumnTitle(string n)
        {
            return string.Equals(n, "零件号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NUMBER", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NO", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NO.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "零件名称", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "名称", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "NAME", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>按标题未认出零件名列时：跳过数量类与插件固定列，取第一个疑似零件名称列（隐藏列后勿默认用索引 0）。</summary>
        private static int GuessBomPartNameColumnIndexFromTitles(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (string.IsNullOrEmpty(n))
                    {
                        continue;
                    }

                    if (IsBomTotalQtyColumnTitle(n) || IsBomQtyPerSetColumnTitle(n))
                    {
                        continue;
                    }

                    if (string.Equals(n, "规格尺寸", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "类别", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "是否出图", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "总数", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return c;
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>「单套数量」——常与装配/BOM 规则联动，部分模板由「数量」派生。</summary>
        private static bool IsBomQtyPerSetColumnTitle(string n)
        {
            return string.Equals(n, "单套数量", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>标准模板「数量」列标题（不含「总数」）。未插入「单套数量」时即数量主列。</summary>
        private static bool IsBomTotalQtyColumnTitle(string n)
        {
            if (string.Equals(n, "总数", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.Equals(n, "数量", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "QUANTITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "QTY", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 数量主列索引：若存在「单套数量」列则优先；否则使用标准「数量」列。
        /// </summary>
        private static int ResolveQtyPrimaryColumnIndex(int colQtyPerSet, int colQuantity)
        {
            if (colQtyPerSet >= 0)
            {
                return colQtyPerSet;
            }

            if (colQuantity >= 0)
            {
                return colQuantity;
            }

            return BomColQty;
        }

        /// <summary>根据列标题解析零件名、数量、规格尺寸、类别、是否出图列索引；解析不到的项沿用删列后的默认索引。</summary>
        private static BomColumnIndices ResolveBomColumnIndicesFromTitles(TableAnnotation table)
        {
            int part = BomColPartName;
            int qty = BomColQty;
            int dim = BomColDimension;
            int cat = BomColCategory;
            int drawn = BomColDrawn;

            int foundPart = -1;
            int foundQtyPerSet = -1;
            int foundQuantity = -1;
            int foundDim = -1;
            int foundCat = -1;
            int foundDrawn = -1;

            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (string.IsNullOrEmpty(n))
                    {
                        continue;
                    }

                    if (foundPart < 0 && IsBomPartNameColumnTitle(n))
                    {
                        foundPart = c;
                    }

                    if (foundQtyPerSet < 0 && IsBomQtyPerSetColumnTitle(n))
                    {
                        foundQtyPerSet = c;
                    }

                    if (foundQuantity < 0 && IsBomTotalQtyColumnTitle(n))
                    {
                        foundQuantity = c;
                    }

                    if (foundDim < 0 && string.Equals(n, "规格尺寸", StringComparison.OrdinalIgnoreCase))
                    {
                        foundDim = c;
                    }

                    if (foundCat < 0 && string.Equals(n, "类别", StringComparison.OrdinalIgnoreCase))
                    {
                        foundCat = c;
                    }

                    if (foundDrawn < 0 && string.Equals(n, "是否出图", StringComparison.OrdinalIgnoreCase))
                    {
                        foundDrawn = c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            if (foundPart >= 0)
            {
                part = foundPart;
            }
            else
            {
                int guessed = GuessBomPartNameColumnIndexFromTitles(table);
                if (guessed >= 0)
                {
                    part = guessed;
                }
            }

            // 列错乱时「模板数量」可能与零件名列索引冲突，禁止把同一列既当零件名又当数量回退。
            if (foundQuantity >= 0 && foundQuantity == part)
            {
                foundQuantity = -1;
            }

            if (foundQtyPerSet >= 0 || foundQuantity >= 0)
            {
                qty = ResolveQtyPrimaryColumnIndex(foundQtyPerSet, foundQuantity);
            }

            int qtyFallbackRead = -1;
            if (foundQuantity >= 0 && foundQuantity != qty && foundQuantity != part)
            {
                qtyFallbackRead = foundQuantity;
            }

            bool hasDim = foundDim >= 0;
            if (hasDim)
            {
                dim = foundDim;
            }

            if (foundCat >= 0)
            {
                cat = foundCat;
            }

            if (foundDrawn >= 0)
            {
                drawn = foundDrawn;
            }

            Console.WriteLine($"BOM 列索引（0 起始，按列标题解析）: 零件号={part}, 数量列={qty}{(qtyFallbackRead >= 0 ? $", 数量读数回退列={qtyFallbackRead}" : "")}, 规格尺寸={(hasDim ? dim.ToString() : "未找到")}, 类别={cat}, 是否出图={drawn}");
            return new BomColumnIndices(part, qty, qtyFallbackRead, dim, cat, drawn, hasDim);
        }

        public static bool HasGeneratedPartList()
        {
            lock (_bomCacheLock)
            {
                return _hasGeneratedPartList;
            }
        }

        /// <summary>
        /// 全局 BOM 零件缓存是否存在且对应指定的装配体文档（用于 asm2do / 批量命令，避免沿用上一次的装配体清单）。
        /// </summary>
        public static bool HasBomPartListForAssembly(ModelDoc2? swModel)
        {
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            string path = swModel.GetPathName();
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            lock (_bomCacheLock)
            {
                if (!_hasGeneratedPartList || string.IsNullOrWhiteSpace(_lastBomAssemblyFullPath))
                {
                    return false;
                }

                return string.Equals(_lastBomAssemblyFullPath, path.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        public static List<BomPartExportInfo> GetLastBomParts()
        {
            lock (_bomCacheLock)
            {
                return new List<BomPartExportInfo>(_lastBomParts);
            }
        }

        private static void SetLastBomParts(List<BomPartExportInfo> parts, string assemblyFullPath)
        {
            lock (_bomCacheLock)
            {
                _lastBomParts = parts ?? new List<BomPartExportInfo>();
                _hasGeneratedPartList = true;
                _lastBomAssemblyFullPath = string.IsNullOrWhiteSpace(assemblyFullPath)
                    ? null
                    : assemblyFullPath.Trim();
            }
        }

        public static void ResetPartListCache()
        {
            lock (_bomCacheLock)
            {
                _lastBomParts = new List<BomPartExportInfo>();
                _hasGeneratedPartList = false;
                _lastBomAssemblyFullPath = null;
            }
        }

        /// <summary>
        /// 宿主已建立 WinForms 消息循环时泵送消息，减轻 STA 长时间不处理队列导致的 ContextSwitchDeadlock (MDA) 与 COM 封送超时。
        /// </summary>
        private static void PumpStaMessagesIfHosted()
        {
            try
            {
                if (Application.MessageLoop)
                {
                    Application.DoEvents();
                }
            }
            catch
            {
                // 忽略：非 GUI 宿主或 MessageLoop 不可用
            }
        }
        
        /// <summary>
        /// 运行BOM导出
        /// </summary>
        /// <param name="swApp">SolidWorks应用</param>
        /// <param name="swModel">模型文档</param>
        /// <param name="pardoc">导出类型：钣金件/管件/装配体/零件</param>
        /// <param name="exportExcel">是否导出并打开Excel（默认true）</param>
        static public async Task<int> run(
            SldWorks swApp,
            ModelDoc2 swModel,
            string pardoc,
            bool exportExcel = true,
            bool taskPaneCollectionMode = false,
            bool writePartCustomPropertiesInTaskPaneMode = false)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                swApp.CommandInProgress = true;
                if (!taskPaneCollectionMode)
                {
                    ResetPartListCache();
                }
                var bomPartsForExport = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
                Console.WriteLine("=== 开始BOM导出 ===");
                // 确保是装配体
                if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    Console.WriteLine("错误：当前文档不是装配体。");
                    return -1;
                }
                string fullPath = swModel.GetPathName();

                if (string.IsNullOrEmpty(fullPath))
                {
                    Console.WriteLine("错误：文档尚未保存，请先保存文件。");
                    return -1;
                }
                string assemblyDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;
                string assemblyFolderName = Path.GetFileName(assemblyDirectory);

                string exportType = string.IsNullOrWhiteSpace(pardoc) ? "零件" : pardoc.Trim();
                bool isAssemblyMode = string.Equals(exportType, "装配体", StringComparison.OrdinalIgnoreCase);
                bool filterSheetMetal = string.Equals(exportType, "钣金件", StringComparison.OrdinalIgnoreCase);
                bool filterTube = string.Equals(exportType, "管件", StringComparison.OrdinalIgnoreCase);
                bool filterPart = string.Equals(exportType, "零件", StringComparison.OrdinalIgnoreCase);
                bool isValidType = isAssemblyMode || filterSheetMetal || filterTube || filterPart;
                if (!isValidType)
                {
                    Console.WriteLine($"错误：不支持的导出类型 '{exportType}'，仅支持：钣金件/管件/装配体/零件");
                    return -1;
                }

                // 钣金 BOM 与方管 BOM 的产出目录、DWG 预扫根目录与各自分类一致
                string outputRootName;
                if (filterSheetMetal)
                {
                    outputRootName = string.IsNullOrWhiteSpace(assemblyFolderName) ? "钣金" : $"{assemblyFolderName}钣金";
                }
                else if (filterTube)
                {
                    outputRootName = string.IsNullOrWhiteSpace(assemblyFolderName) ? "方管" : $"{assemblyFolderName}方管";
                }
                else
                {
                    outputRootName = string.IsNullOrWhiteSpace(assemblyFolderName) ? "钣金" : $"{assemblyFolderName}钣金";
                }

                var drawingSearchRoots = new List<string>();
                string currentDrawingRoot = Path.Combine(assemblyDirectory, outputRootName);
                drawingSearchRoots.Add(currentDrawingRoot);

                ModelDocExtension swModelDocExt = (ModelDocExtension)swModel.Extension;
                BomTableAnnotation swBOMAnnotation;
                TableAnnotation swTableAnnotation;
                string tableTemplate;
                int bomType;

                // 使用默认的 BOM 模板路径
                tableTemplate = "C:\\Program Files\\SOLIDWORKS Corp\\SOLIDWORKS\\lang\\chinese-simplified\\bom-standard.sldbomtbt";
                
                string Configuration = swApp.GetActiveConfigurationName(swModel.GetPathName());
                List<string> suspectedUnconvertedSheetMetalParts = new List<string>();
                int materialPropWriteCount = 0;
                int quantityPropWriteCount = 0;

                // 根据导出类型选择 BOM 类型
                bool DetailedCutList=false;
                if (isAssemblyMode)
                {
                    bomType = (int)swBomType_e.swBomType_Indented;  // 顶层装配体 BOM（包含子装配体）
                }
                else
                {
                    bomType = (int)swBomType_e.swBomType_PartsOnly;  // 仅零件式 BOM
                }
              
                swBOMAnnotation = (BomTableAnnotation)swModelDocExt.InsertBomTable3(
                    tableTemplate, 
                    1260, 
                    556, 
                    bomType, 
                    Configuration, 
                    true, 
                    (int)swNumberingType_e.swNumberingType_Detailed, 
                    DetailedCutList
                );

                if (swBOMAnnotation == null)
                {
                    Console.WriteLine("错误：无法插入 BOM 表。");
                    return -1;
                }

                PumpStaMessagesIfHosted();

                // 获取 BOM 表注释信息
                swTableAnnotation = (TableAnnotation)swBOMAnnotation;
                var swBOMAnnotation2 = swBOMAnnotation;
                TryDeleteBomDescriptionColumn(swTableAnnotation, swModel);
                // 标准模板每次插入都会带「项目号」；仅删「说明」不会去掉该项，故紧跟删除项目号列。
                TryDeleteBomItemNumberColumn(swTableAnnotation, swModel);
                // 在零件号列后依次插入自定义列；不再插入「单套数量」，数量直接使用 SolidWorks 模板自带的「数量」列（位于最右侧）。
                const int afterPart = 1;
                swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart, "规格尺寸", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 1, "类别", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 2, "是否出图", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 3, "总数", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                PumpStaMessagesIfHosted();

                BomColumnIndices bomCols = ResolveBomColumnIndicesFromTitles(swTableAnnotation);
                var count = swTableAnnotation.RowCount;
   
                // 获取零件文档 - 使用 GetComponents 方法遍历所有组件来查找
                AssemblyDoc swAssembly = (AssemblyDoc)swModel;
                Component2 targetComponent = null;
                                
                // 获取所有组件
                object[] allComponents = (object[])swAssembly.GetComponents(false);
                
                // 创建字典用于累加每个零件的数量
                Dictionary<string, int> partCountDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                
                // 优化：预先构建组件名称到组件的映射字典，避免每次都遍历所有组件
                Console.WriteLine($"正在构建组件索引，共 {allComponents.Length} 个组件...");
                Dictionary<string, Component2> componentMap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
                int componentLoopIndex = 0;
                foreach (object compObj in allComponents)
                {
                    componentLoopIndex++;
                    if ((componentLoopIndex & 511) == 0)
                    {
                        PumpStaMessagesIfHosted();
                    }

                    Component2 component = (Component2)compObj;
                    string componentName = component.Name2;
                    
                    // 去掉"/"号及之前的文字，只保留后面的部分
                    int slashIndex = componentName.LastIndexOf('/');
                    if (slashIndex >= 0 && slashIndex < componentName.Length - 1)
                    {
                        componentName = componentName.Substring(slashIndex + 1);
                    }
                    
                    // 去掉末尾的"-数字"部分（例如："零件名-1" -> "零件名"）
                    int lastDashIndex = componentName.LastIndexOf('-');
                    if (lastDashIndex > 0 && lastDashIndex < componentName.Length - 1)
                    {
                        string suffix = componentName.Substring(lastDashIndex + 1);
                        // 检查后缀是否为纯数字
                        if (int.TryParse(suffix, out _))
                        {
                            componentName = componentName.Substring(0, lastDashIndex);
                        }
                    }
                    
                    // 存储到字典中（如果已存在，保留第一个）
                    if (!componentMap.ContainsKey(componentName))
                    {
                        componentMap[componentName] = component;
                    }
                }
                Console.WriteLine($"组件索引构建完成，共 {componentMap.Count} 个唯一组件，耗时: {stopwatch.ElapsedMilliseconds}ms");

                // 优化1: 预先扫描DWG文件，构建快速查找字典
                Console.WriteLine("正在预扫描DWG文件...");
                Dictionary<string, bool> dwgFileCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (string searchRoot in drawingSearchRoots)
                {
                    if (!Directory.Exists(searchRoot))
                    {
                        continue;
                    }

                    int dwgFoundInRoot = 0;
                    foreach (string dwgFile in Directory.EnumerateFiles(searchRoot, "*.dwg", SearchOption.AllDirectories))
                    {
                        dwgFoundInRoot++;
                        if ((dwgFoundInRoot & 511) == 0)
                        {
                            PumpStaMessagesIfHosted();
                        }

                        string fileNameWithoutExt = Path.GetFileNameWithoutExtension(dwgFile);
                        // 存储原始名称和清理后的名称
                        dwgFileCache[fileNameWithoutExt] = true;
                        
                        // 也存储清理后的版本（去除空格、连字符等）
                        string cleanName = fileNameWithoutExt.Replace(" ", "").Replace("-", "").Replace("_", "");
                        dwgFileCache[cleanName] = true;
                    }
                    Console.WriteLine($"预扫描目录: {searchRoot}，新增 {dwgFoundInRoot} 个DWG文件，耗时: {stopwatch.ElapsedMilliseconds}ms");
                }
                Console.WriteLine($"预扫描结束，DWG索引共 {dwgFileCache.Count} 条，耗时: {stopwatch.ElapsedMilliseconds}ms");
                
                // 正向遍历BOM表行
                int currentRowCount = count;
                int asmfactor = 1;
                PumpStaMessagesIfHosted();
                for (int i = 1; i <= currentRowCount; i++)
                {
                    if ((i & 7) == 0)
                    {
                        PumpStaMessagesIfHosted();
                    }

                    var cellText = swTableAnnotation.get_Text(i, bomCols.PartName);
                    if (cellText == null)
                    {
                        Console.WriteLine($"警告：第 {i} 行列索引 {bomCols.PartName}（0 起始，零件名）单元格为空，跳过。");
                        continue;
                    }
                    var partname = cellText.Trim();
                    if (IsLikelyBomHeaderTitleCell(partname))
                    {
                        continue;
                    }

                    swTableAnnotation.set_Text(i, bomCols.PartName, partname.Replace("=", ""));
                    Debug.WriteLine($"partname:{partname}");


                    
                    // 优化2: 使用缓存的DWG文件字典快速查找
                    bool dwgExists = false;
                    if (dwgFileCache.ContainsKey(partname))
                    {
                        dwgExists = true;
                    }
                    else
                    {
                        // 尝试清理后的名称匹配
                        string cleanPartName = partname.Replace(" ", "").Replace("-", "").Replace("_", "");
                        dwgExists = dwgFileCache.ContainsKey(cleanPartName);
                    }
                    
         
                        if (dwgExists)
                        {
                            swTableAnnotation.set_Text(i, bomCols.Drawn, "已出图");
                        }
                        // 数量：写入标准「数量」列（解析得到的 qty）；若另有第二数量列则回退读数
                        string itemCountText = swTableAnnotation.get_Text(i, bomCols.Qty)?.Trim() ?? "";
                        if (string.IsNullOrEmpty(itemCountText) && bomCols.QtyFallbackRead >= 0)
                        {
                            itemCountText = swTableAnnotation.get_Text(i, bomCols.QtyFallbackRead)?.Trim() ?? "";
                        }

                        int itemcount = 0;
                        if (!string.IsNullOrEmpty(itemCountText))
                        {
                            if (!int.TryParse(itemCountText, out itemcount))
                            {
                                Console.WriteLine($"警告：{partname}第 {i} 行数量列'{itemCountText}' 无法转换为整数，使用默认值 0。");
                                itemcount = 0;
                            }
                        }
                        else
                        {
                            Console.WriteLine($"警告：第 {i} 行数量列及回退列为空，使用默认值 0。");
                        }
                 
    
     
                    
                            try
                            {
                                // 优化：直接从字典中查找组件，而不是遍历所有组件
                                if (!componentMap.TryGetValue(partname, out Component2? foundComponent))
                                {
                                    Console.WriteLine($"警告：未找到组件 '{partname}'，直接删除该行。");
                                    bool deleted = swTableAnnotation.DeleteRow2(i, false);
                                    Console.WriteLine($"删除未匹配组件行: row={i}, part={partname}, result={deleted}");
                                    currentRowCount--;
                                    i--;
                                    continue;
                                }

                                targetComponent = foundComponent;
                                ModelDoc2 partDoc = (ModelDoc2)targetComponent.GetModelDoc2();
                                int rowDocType = partDoc?.GetType() ?? -1;

                                // 预扫 DWG 仅在装配体侧「outputRootName」目录下，与 drw2dwg 写入的「模型目录\钣金\…」常不一致；此处按 DwgOutputPaths 再判一次
                                if (!dwgExists && partDoc != null)
                                {
                                    try
                                    {
                                        string modelPath = partDoc.GetPathName();
                                        if (!string.IsNullOrEmpty(modelPath)
                                            && DwgOutputPaths.ExportedDrawingDwgExists(modelPath, partDoc))
                                        {
                                            dwgExists = true;
                                            swTableAnnotation.set_Text(i, bomCols.Drawn, "已出图");
                                        }
                                    }
                                    catch (Exception dwgEx)
                                    {
                                        Debug.WriteLine($"DWG 路径校验({partname}): {dwgEx.Message}");
                                    }
                                }

                                // 装配体模式时，只保留该行对应组件文档类型为装配体的行
                                if (isAssemblyMode && rowDocType != (int)swDocumentTypes_e.swDocASSEMBLY)
                                {
                                    bool deleted = swTableAnnotation.DeleteRow2(i, false);
                                    Console.WriteLine($"删除非装配体行: row={i}, part={partname}, docType={rowDocType}, result={deleted}");
                                    currentRowCount--;
                                    i--;
                                    continue;
                                }

                                if (partDoc != null && partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                                {
                                    string partPath = partDoc.GetPathName();
                                    if (!string.IsNullOrEmpty(partPath))
                                    {
                                        if (!bomPartsForExport.ContainsKey(partPath))
                                        {
                                            bomPartsForExport[partPath] = new BomPartExportInfo
                                            {
                                                PartName = partname,
                                                PartPath = partPath
                                            };
                                        }
                                    }

                                    PartDoc part = (PartDoc)partDoc;
                                    
                                    // 优化3: 批量获取自定义属性，减少COM调用次数
                                    Feature swFeature = (Feature)part.FirstFeature();
                                    bool isSheetMetal = false;
                                    double thickness = 0;
                                    double boundingBoxLength = 0;
                                    double boundingBoxWidth = 0;
                                    
                                    // 先尝试从切割清单直接获取属性
                                    Feature cutListFolder = null;
                                    while (swFeature != null)
                                    {
                                        if (swFeature.GetTypeName2() == "SolidBodyFolder")
                                        {
                                            cutListFolder = swFeature;
                                            break;
                                        }
                                        swFeature = (Feature)swFeature.GetNextFeature();
                                    }
                                    
                                    if (cutListFolder != null)
                                    {
                                        BodyFolder swBodyFolder = (BodyFolder)cutListFolder.GetSpecificFeature2();
                                        swBodyFolder.SetAutomaticCutList(true);
                                        swBodyFolder.SetAutomaticUpdate(true);
                                        
                                        Feature subfeat = (Feature)cutListFolder.GetFirstSubFeature();
                                        
                                        while (subfeat != null)
                                        {
                                            IBodyFolder solidBodyFolder = (IBodyFolder)subfeat.GetSpecificFeature2();
                                            
                                            var manger = subfeat.CustomPropertyManager;
                                            object vPropNames = null;
                                            object vPropTypes = null;
                                            object vPropValues = null;
                                            object resolved = null;
                                            object linkProp = null;
                                            
                                            manger.GetAll3(ref vPropNames, ref vPropTypes, ref vPropValues, ref resolved, ref linkProp);
                                            
                                            if (vPropValues != null && vPropNames != null)
                                            {
                                                string[] propValues = (string[])vPropValues;
                                                string[] propNames = (string[])vPropNames;
                                                
                                                for (int j = 0; j < propNames.Length; j++)
                                                {
                                                    if ((propNames[j] == "边界框长度" || propNames[j] == "Bounding Box Length") && 
                                                        double.TryParse(propValues[j], out double length))
                                                    {
                                                        boundingBoxLength = length;
                                                    }
                                                    if ((propNames[j] == "边界框宽度" || propNames[j] == "Bounding Box Width") && 
                                                        double.TryParse(propValues[j], out double width))
                                                    {
                                                        boundingBoxWidth = width;
                                                    }
                                                    if ((propNames[j] == "钣金厚度" || propNames[j] == "Thickness") && 
                                                        double.TryParse(propValues[j], out double thicknessValue))
                                                    {
                                                        thickness = thicknessValue;
                                                        if (thicknessValue > 0.1) 
                                                        {
                                                            isSheetMetal = true;
                                                            
                                                            string material = "SPPC " + thickness.ToString("F2");
                                                            string materialdataname = "";
                                                            string materialConfig = targetComponent.ReferencedConfiguration;
                                                            if (string.IsNullOrWhiteSpace(materialConfig))
                                                            {
                                                                materialConfig = "Default";
                                                            }
                                                            string materialname = part.GetMaterialPropertyName2(materialConfig, out materialdataname) ?? string.Empty;
                                                            if (string.IsNullOrWhiteSpace(materialname) && !string.Equals(materialConfig, "Default", StringComparison.OrdinalIgnoreCase))
                                                            {
                                                                materialname = part.GetMaterialPropertyName2("Default", out materialdataname) ?? string.Empty;
                                                            }
                                                            if (IsStainlessMaterial(materialname) || IsStainlessMaterial(materialdataname))
                                                            {
                                                                material = "SUS " + thickness.ToString("F2");
                                                            }
                                                          if (!taskPaneCollectionMode || writePartCustomPropertiesInTaskPaneMode)
                                                            {
                                                                partDoc.DeleteCustomInfo2("", "材料");
                                                                bool materialResult = partDoc.AddCustomInfo2("材料", (int)swCustomInfoType_e.swCustomInfoText, material);
                                                                if (materialResult)
                                                                {
                                                                    materialPropWriteCount++;
                                                                }
                                                                Console.WriteLine($"添加材料自定义信息结果: {materialResult},partname:{partname},material:{material}");
                                                            }
                                                        }
                                                    }
                                                }
                                            }
                                            
                                            subfeat = (Feature)subfeat.GetNextSubFeature();
                                        }
                                    }
                                    
                                    string dimensionStr = "";
                                    string categoryStr = ""; // 类别：钣金件/管件/其他
                                    
                                    if (isSheetMetal && boundingBoxLength > 0 && boundingBoxWidth > 0)
                                    {
                                        // 使用切割清单中的边界框尺寸作为下料尺寸
                                        double maxLength = Math.Max(boundingBoxLength, boundingBoxWidth);
                                        double minLength = Math.Min(boundingBoxLength, boundingBoxWidth);
                                        // 将尺寸放入数组并排序
                                        double[] dimensions = new double[] { maxLength, minLength, thickness };
                                        Array.Sort(dimensions);
                                        dimensionStr = $"{FormatDimension(dimensions[0])}x{FormatDimension(dimensions[1])}x{FormatDimension(dimensions[2])}";
                                    categoryStr = "钣金件";
                                        
                                        Debug.WriteLine($"钣金件 '{partname}' 下料尺寸: {dimensionStr}, 类别: {categoryStr}");
                                    }
                                    else if (isSheetMetal)
                                    {
                                        // 如果没有找到切割清单信息，使用普通边界框
                                        var dimensions = PartDimensionHelper.GetPartDimensions(part);
                                        dimensionStr = $"000";
                                        categoryStr = "钣金件展开错误";
                                    }
                                    else
                                    {
                                        double minDimensionMm = double.MaxValue;

                                        // 非钣金件统一使用零件文档尺寸计算，避免 GetBox 受全局坐标方向影响
                                        var dimensions = PartDimensionHelper.GetPartDimensions(part);

                                        // 将尺寸放入数组并排序
                                        double[] dims = new double[] { dimensions.length, dimensions.width, dimensions.height };
                                        Array.Sort(dims);
                                        minDimensionMm = dims[0];
                                        dimensionStr = $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";

                                        bool isTubePart = IsTubePart(partDoc);
                                        if (isTubePart)
                                        {
                                            categoryStr = "管件";
                                            Console.WriteLine($"管件 '{partname}' 尺寸: {dimensionStr}");
                                        }
                                        else
                                        {
                                            // 检查是否有子组件，判断是否为子装配体
                                            object[] children = (object[])targetComponent.GetChildren();
                                            if (children != null && children.Length > 0)
                                            {
                                                categoryStr = "组合件";
                                                Console.WriteLine($"组合件 '{partname}' 尺寸: {dimensionStr}");
                                            }
                                            else
                                            {
                                                categoryStr = "其他";
                                            }
                                        }

                                        // 钣金BOM模式下，非钣金件若最小尺寸<10mm，提示可能存在未转换的钣金件
                                        if (filterSheetMetal && categoryStr != "钣金件" && minDimensionMm < 10)
                                        {
                                            string suspect = $"{partname}({FormatDimension(minDimensionMm)}mm)";
                                            if (!suspectedUnconvertedSheetMetalParts.Contains(suspect))
                                            {
                                                suspectedUnconvertedSheetMetalParts.Add(suspect);
                                            }
                                        }
                                    }
                                    
                                    // 过滤模式：只保留匹配类型
                                    bool shouldKeepRow = true;
                                    if (filterSheetMetal)
                                    {
                                        shouldKeepRow = categoryStr == "钣金件";
                                    }
                                    else if (filterTube)
                                    {
                                        shouldKeepRow = categoryStr == "管件";
                                    }

                                    if (!shouldKeepRow)
                                    {
                                        bool deleted = swTableAnnotation.DeleteRow2(i, false);
                                        Console.WriteLine($"删除不匹配类型行: row={i}, part={partname}, category={categoryStr}, target={exportType}, result={deleted}");
                                        currentRowCount--;
                                        i--;
                                        continue;
                                    }

                                    // 优化4: 批量设置表格文本，减少COM调用
                                    List<(int row, int col, string text)> pendingUpdates = new List<(int, int, string)>();
                                    
                                    if (bomCols.HasDimensionColumn)
                                    {
                                        pendingUpdates.Add((i, bomCols.Dimension, dimensionStr));
                                    }

                                    pendingUpdates.Add((i, bomCols.Category, categoryStr));
                                
                                    itemcount = itemcount*asmfactor;
                                    pendingUpdates.Add((i, bomCols.Qty, itemcount.ToString()));
                                    
                                    if (!taskPaneCollectionMode || writePartCustomPropertiesInTaskPaneMode)
                                    {
                                        partDoc.DeleteCustomInfo2("", "数量");
                                        // 使用字典中累加后的数量值
                                        int accumulatedCount = partCountDict.ContainsKey(partname) ? partCountDict[partname] : itemcount;
                                        bool result = partDoc.AddCustomInfo2("数量", (int)swCustomInfoType_e.swCustomInfoText, accumulatedCount.ToString());
                                        if (result)
                                        {
                                            quantityPropWriteCount++;
                                        }
                                        Console.WriteLine($"添加数量自定义信息结果: {result},partcount:{accumulatedCount},partname:{partname}");
                                    }
                                    
                                    // 批量应用表格更新
                                    foreach (var update in pendingUpdates)
                                    {
                                        swTableAnnotation.set_Text(update.row, update.col, update.text);
                                    }
                                }
                                
                                
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"获取管件 '{partname}' 尺寸时出错: {ex.Message}");
                            }
                    
                    
                       
                    
                            // 累加零件数量到字典
                            if (!partCountDict.ContainsKey(partname))
                            {
                                partCountDict[partname] = 0;
                            }
                            partCountDict[partname] += itemcount;
                    }
                  
            
                

               
                
                string asmBase = Path.GetFileNameWithoutExtension(fullPath) ?? "assembly";
                string excelFileName = asmBase + ".xlsx";
                if (filterPart) excelFileName = asmBase + "_part.xlsx";
                if (filterSheetMetal) excelFileName = asmBase + "_钣金.xlsx";
                if (filterTube) excelFileName = asmBase + "_方管.xlsx";
                if (isAssemblyMode) excelFileName = asmBase + "_asm.xlsx";

                string bomExcelDir = assemblyDirectory;
                if (filterSheetMetal || filterTube)
                {
                    bomExcelDir = Path.Combine(assemblyDirectory, outputRootName);
                    Directory.CreateDirectory(bomExcelDir);
                }
                string excelpath = Path.Combine(bomExcelDir, excelFileName);

                // 只在需要导出Excel时保存
                if (exportExcel)
                {
                    swBOMAnnotation.SaveAsExcel(excelpath, false, true);
                }
            
            swBOMAnnotation=swBOMAnnotation2;

                if (taskPaneCollectionMode)
                {
                    _lastTaskPaneCollection = ExtractTaskPaneRowsFromBomTable(swTableAnnotation);
                    AttachPartPathsToTaskPaneRows(_lastTaskPaneCollection, bomPartsForExport);
                }
                else
                {
                    _lastTaskPaneCollection = null;
                }

                // 同步保存 BOM 零件清单（供 asm2do 等流程复用，避免重复扫描/重复建表）
                if (!taskPaneCollectionMode)
                {
                    SetLastBomParts(new List<BomPartExportInfo>(bomPartsForExport.Values), fullPath);
                }
                
                // 只在需要时启动 Excel 文件
                if (exportExcel)
                {
                    ProcessStartInfo startInfo = new ProcessStartInfo(excelpath)
                    {
                        UseShellExecute = true
                    };
                    Process.Start(startInfo);
                }

                if (filterSheetMetal && suspectedUnconvertedSheetMetalParts.Count > 0)
                {
                    string preview = string.Join("，", suspectedUnconvertedSheetMetalParts.GetRange(0, Math.Min(8, suspectedUnconvertedSheetMetalParts.Count)));
                    string tip = $"检测到{suspectedUnconvertedSheetMetalParts.Count}个非钣金件最小尺寸小于10mm，可能有未转化的钣金件。\n示例：{preview}";
                    swApp.SendMsgToUser2(tip, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                }
                
                Console.WriteLine($"\n=== BOM导出完成 ===");
                Console.WriteLine($"属性写入统计: 材料 {materialPropWriteCount} 项, 数量 {quantityPropWriteCount} 项");
                Console.WriteLine($"总耗时: {stopwatch.ElapsedMilliseconds}ms ({stopwatch.Elapsed.TotalSeconds:F2}秒)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine(ex.StackTrace);
                return -1;
            }
            finally
            {
                swApp.CommandInProgress = false;
            }
        }

        /// <summary>
        /// 格式化尺寸值，如果能取整则返回整数形式，否则保留一位小数
        /// </summary>
        /// <param name="value">尺寸值</param>
        /// <returns>格式化后的字符串</returns>
        static private string FormatDimension(double value)
        {
            if (Math.Abs(value - Math.Round(value)) < 1e-9)
            {
                return ((int)Math.Round(value)).ToString();
            }
            else
            {
                return value.ToString("F1");
            }
        }

        static private bool IsStainlessMaterial(string materialText)
        {
            if (string.IsNullOrWhiteSpace(materialText))
            {
                return false;
            }

            string normalized = materialText.Trim().ToLowerInvariant();
            return normalized.Contains("不锈钢")
                || normalized.Contains("sus")
                || normalized.Contains("stainless");
        }

        static private bool IsTubePart(ModelDoc2 partDoc)
        {
            if (partDoc != null)
            {
                // 仅通过拓扑匹配识别“拉伸建模的方管/管件”。
                if (IsTubePartByTopology(partDoc))
                {
                    return true;
                }
            }

            return false;
        }

        static private bool IsTubePartByTopology(ModelDoc2 partDoc)
        {
            try
            {
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return false;
                }

                string cacheKey = BuildTopologyCacheKey(partDoc);
                if (!string.IsNullOrWhiteSpace(cacheKey))
                {
                    lock (_topologyResultCacheLock)
                    {
                        if (_tubeTopologyMatchCache.TryGetValue(cacheKey, out bool cachedResult))
                        {
                            return cachedResult;
                        }
                    }
                }

                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
                    return false;
                }

                List<BodyGraph> graphs;
                lock (_topologyMatchLock)
                {
                    graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                }

                if (graphs == null || graphs.Count == 0)
                {
                    return false;
                }

                const double exactMatchThreshold = 0.999999;
                bool matched = false;
                foreach (var graph in graphs)
                {
                    List<Dictionary<string, int>> wlFreq;
                    lock (_topologyMatchLock)
                    {
                        wlFreq = WLGraphKernel.PerformWLIterations(graph, iterations: 1);
                    }

                    if (wlFreq == null || wlFreq.Count == 0)
                    {
                        continue;
                    }

                    var querySw = Stopwatch.StartNew();
                    var matches = db.FindBodiesByWLTags(
                        wlFreq,
                        topK: 5,
                        minSimilarity: exactMatchThreshold,
                        labelValueKeyword: "方管");
                    querySw.Stop();
                    Console.WriteLine($"[性能] 方管拓扑查询耗时: {querySw.ElapsedMilliseconds}ms, part={partDoc.GetTitle()}, body={graph.FullBodyName}");
                    foreach (var match in matches)
                    {
                        if (match.Similarity < exactMatchThreshold)
                        {
                            continue;
                        }

                        string labelValue = match.LabelValue?.Trim() ?? string.Empty;
                        if (labelValue.Contains("方管") || labelValue.Contains("管件"))
                        {
                            Console.WriteLine($"拓扑识别管件命中: part={partDoc.GetTitle()}, body={graph.FullBodyName}, label={labelValue}, sim={match.Similarity:F6}");
                            matched = true;
                            break;
                        }
                    }

                    if (matched)
                    {
                        break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(cacheKey))
                {
                    lock (_topologyResultCacheLock)
                    {
                        _tubeTopologyMatchCache[cacheKey] = matched;
                    }
                }

                return matched;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"拓扑识别管件失败: {ex.Message}");
            }

            return false;
        }

        static private string BuildTopologyCacheKey(ModelDoc2 partDoc)
        {
            string path = partDoc.GetPathName();
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (File.Exists(path))
                {
                    DateTime lastWrite = File.GetLastWriteTimeUtc(path);
                    return $"{path}|{lastWrite.Ticks}";
                }
                return $"{path}|nosave";
            }

            string title = partDoc.GetTitle() ?? string.Empty;
            return string.IsNullOrWhiteSpace(title) ? string.Empty : $"title:{title}";
        }

        private static string NormalizeBomColumnTitleForMatch(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            bool inTag = false;
            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (ch == '<')
                {
                    inTag = true;
                }
                else if (ch == '>')
                {
                    inTag = false;
                }
                else if (!inTag)
                {
                    sb.Append(ch);
                }
            }

            string s = sb.ToString();
            s = s.Replace('\u00A0', ' ').Replace('\u3000', ' ');
            while (s.Contains("  "))
            {
                s = s.Replace("  ", " ");
            }

            return s.Trim();
        }

        /// <summary>仅匹配「说明」列标题（英文 DESCRIPTION），不误认「名称」「零件号」等。</summary>
        private static bool IsDescriptionColumnTitleNormalized(string normalizedTitle)
        {
            if (string.IsNullOrEmpty(normalizedTitle))
            {
                return false;
            }

            string t = normalizedTitle.Trim();
            if (string.Equals(t, "名称", StringComparison.Ordinal))
            {
                return false;
            }

            return string.Equals(t, "说明", StringComparison.Ordinal)
                || string.Equals(t, "DESCRIPTION", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>装配体 BOM 模板自带的「项目号 / ITEM NO」列（非零件号）。</summary>
        private static bool IsItemNumberColumnTitleNormalized(string normalizedTitle)
        {
            if (string.IsNullOrEmpty(normalizedTitle))
            {
                return false;
            }

            string t = normalizedTitle.Trim();
            return string.Equals(t, "项目号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NO.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NO", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NUMBER", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>查找标题为「项目号」等序号列（0 起始）；找不到返回 -1。</summary>
        private static int FindItemNumberColumnIndex0Based(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (IsItemNumberColumnTitleNormalized(n))
                    {
                        return c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>按列标题删除「项目号」列；每次插入 BOM 都会从模板带出该列，故需在导出流程中显式删除。</summary>
        public static bool TryDeleteBomItemNumberColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            int idx = FindItemNumberColumnIndex0Based(swTableAnnotation);
            if (idx < 0)
            {
                Console.WriteLine("提示：未找到标题为「项目号」的列，跳过删列。");
                return false;
            }

            string title = swTableAnnotation.GetColumnTitle2(idx, false) ?? "";
            LogBomTableAllColumns(swTableAnnotation, "删「项目号」列前");
            bool ok = swTableAnnotation.DeleteColumn2(idx, false);
            // 不 EditRebuild3：避免重建后模板「数量」列再次出现。
            PumpStaMessagesIfHosted();
            Console.WriteLine($"删「项目号」列: index={idx}, title={title}, result={ok}");
            LogBomTableAllColumns(swTableAnnotation, "删「项目号」列后");
            return ok;
        }

        /// <summary>调试：打印 BOM 列（删列时对照）。默认只列「有标题 / Hidden / 宽度≠0 / 读取出错」的索引；末尾一行汇总「索引→规范化标题」。</summary>
        private static void LogBomTableAllColumns(TableAnnotation table, string phaseNote)
        {
            Console.WriteLine($"--- BOM 列 [{phaseNote}]（扫描 0..{BomTableMaxColumnScan - 1}，空占位槽不逐行打印）---");
            var summaryPairs = new List<string>();
            int placeholderSlots = 0;

            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false) ?? "";
                    bool hidden = false;
                    try
                    {
                        hidden = table.ColumnHidden[c];
                    }
                    catch
                    {
                    }

                    double w = 0;
                    bool gotW = false;
                    try
                    {
                        w = table.GetColumnWidth(c);
                        gotW = true;
                    }
                    catch
                    {
                    }

                    bool hasTitle = !string.IsNullOrWhiteSpace(raw);
                    bool wideEnough = gotW && Math.Abs(w) > 1e-15;
                    bool interesting = hasTitle || hidden || wideEnough;

                    if (hasTitle)
                    {
                        string n = NormalizeBomColumnTitleForMatch(raw);
                        summaryPairs.Add($"{c}→{(string.IsNullOrEmpty(n) ? "?" : n)}");
                    }

                    if (!interesting)
                    {
                        placeholderSlots++;
                        continue;
                    }

                    string norm = hasTitle ? NormalizeBomColumnTitleForMatch(raw) : "";
                    string titleDisp = hasTitle ? raw.Replace("\r", " ").Replace("\n", " ") : "(无标题)";
                    string normDisp = string.IsNullOrEmpty(norm) ? "-" : norm;
                    string widthStr = gotW ? w.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
                    Console.WriteLine($"  [{c,2}] title={titleDisp} norm=<{normDisp}> Hidden={hidden} Width={widthStr}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{c,2}] 读取失败: {ex.Message}");
                }
            }

            if (summaryPairs.Count > 0)
            {
                Console.WriteLine($"  索引→norm标题: {string.Join(", ", summaryPairs)}");
            }

            if (placeholderSlots > 0)
            {
                Console.WriteLine($"  （省略 {placeholderSlots} 个占位索引：无标题且宽度为 0）");
            }

            Console.WriteLine("--- BOM 列 结束 ---");
        }

        /// <summary>历史 API：曾尝试删除/抑制模板「数量」列；当前流程保留该列并直接写入件数，此方法恒为 no-op。</summary>
        public static bool TryDeleteBomSwDefaultQuantityColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            return false;
        }

        /// <summary>查找标题为「说明」的列（0 起始）；找不到返回 -1。</summary>
        private static int FindDescriptionColumnIndex0Based(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (IsDescriptionColumnTitleNormalized(n))
                    {
                        return c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>按列标题删除「说明」列；不误删「名称」。无「说明」列则跳过。</summary>
        public static bool TryDeleteBomDescriptionColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            int idx = FindDescriptionColumnIndex0Based(swTableAnnotation);
            if (idx < 0)
            {
                Console.WriteLine("提示：未找到标题为「说明」的列，跳过删列（保留名称等列）。");
                return false;
            }

            string title = swTableAnnotation.GetColumnTitle2(idx, false) ?? "";
            LogBomTableAllColumns(swTableAnnotation, "删「说明」列前");
            bool ok = swTableAnnotation.DeleteColumn2(idx, false);
            // 不 EditRebuild3：整模重建会把标准 BOM 模板「数量」列再次对齐出来。
            PumpStaMessagesIfHosted();
            Console.WriteLine($"删「说明」列: index={idx}, title={title}, result={ok}");
            LogBomTableAllColumns(swTableAnnotation, "删「说明」列后");
            return ok;
        }

        static bool IsLikelyBomHeaderTitleCell(string partColumnText)
        {
            if (string.IsNullOrWhiteSpace(partColumnText))
            {
                return false;
            }

            string t = partColumnText.Trim();
            return string.Equals(t, "零件号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "PART NUMBER", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "零件名称", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>从 BOM 表提取任务窗格用零件行（不触发任务窗格 UI）。</summary>
        static private List<TaskPaneBomPartRow> ExtractTaskPaneRowsFromBomTable(TableAnnotation swTableAnnotation)
        {
            var rows = new List<TaskPaneBomPartRow>();
            try
            {
                BomColumnIndices cols = ResolveBomColumnIndicesFromTitles(swTableAnnotation);
                int rowCount = swTableAnnotation.RowCount;
                for (int i = 1; i < rowCount; i++)
                {
                    string partName = swTableAnnotation.get_Text(i, cols.PartName)?.Trim() ?? "";
                    if (IsLikelyBomHeaderTitleCell(partName))
                    {
                        continue;
                    }

                    string quantity = swTableAnnotation.get_Text(i, cols.Qty)?.Trim() ?? "";
                    if (string.IsNullOrEmpty(quantity) && cols.QtyFallbackRead >= 0)
                    {
                        quantity = swTableAnnotation.get_Text(i, cols.QtyFallbackRead)?.Trim() ?? "";
                    }
                    string dimension = cols.HasDimensionColumn
                        ? (swTableAnnotation.get_Text(i, cols.Dimension)?.Trim() ?? "")
                        : string.Empty;
                    string partType = swTableAnnotation.get_Text(i, cols.Category)?.Trim() ?? "";
                    string isDrawn = swTableAnnotation.get_Text(i, cols.Drawn)?.Trim() ?? "未出图";

                    if (!string.IsNullOrEmpty(partName))
                    {
                        rows.Add(new TaskPaneBomPartRow
                        {
                            PartName = partName,
                            PartType = partType,
                            Dimension = dimension,
                            IsDrawn = isDrawn,
                            Quantity = quantity
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ExtractTaskPaneRowsFromBomTable: {ex.Message}");
            }

            return rows;
        }

        private static void AttachPartPathsToTaskPaneRows(
            List<TaskPaneBomPartRow>? rows,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            if (rows == null || rows.Count == 0 || bomPartsForExport == null || bomPartsForExport.Count == 0)
            {
                return;
            }

            foreach (TaskPaneBomPartRow row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.PartName))
                {
                    continue;
                }

                foreach (BomPartExportInfo info in bomPartsForExport.Values)
                {
                    if (info != null
                        && string.Equals(info.PartName, row.PartName, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(info.PartPath))
                    {
                        row.PartPath = info.PartPath.Trim();
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// 仅为任务窗格采集「零件」式 BOM 行：不刷新 <see cref="GetLastBomParts"/> 缓存、不写零件自定义属性、不回调任务窗格。
        /// </summary>
        public static async Task<List<TaskPaneBomPartRow>?> CollectPartRowsForTaskPaneAsync(SldWorks swApp, ModelDoc2 swModel)
        {
            _lastTaskPaneCollection = null;
            int code = await run(
                swApp,
                swModel,
                "零件",
                false,
                taskPaneCollectionMode: true,
                writePartCustomPropertiesInTaskPaneMode: true);
            if (code != 0)
            {
                return null;
            }

            return _lastTaskPaneCollection ?? new List<TaskPaneBomPartRow>();
        }
    }
}