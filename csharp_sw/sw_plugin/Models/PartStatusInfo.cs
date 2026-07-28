using System;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 零件状态信息类
    /// </summary>
    public class PartStatusInfo
    {
        /// <summary>
        /// 零件名称
        /// </summary>
        public string PartName { get; set; }
        
        /// <summary>
        /// 零件类型
        /// </summary>
        public string PartType { get; set; }
        
        /// <summary>
        /// 出图状态页尺寸列：钣金件为展开尺寸，其它类别为规格尺寸。
        /// </summary>
        public string Dimension { get; set; }
        
        /// <summary>
        /// DWG 出图状态（界面列名「DWG」；JSON 字段仍为 engineeringDrawing / IsDrawn；取值：已出图/未出图）。
        /// 刷新时按装配体文件夹下 DWG 扫描，不认零件目录下的 DWG。
        /// </summary>
        public string IsDrawn { get; set; }

        /// <summary>
        /// 与零件同目录的 <c>.slddrw</c> 是否存在（界面列「SLDDRW」；取值：有SLDDRW / 无SLDDRW）。
        /// </summary>
        public string HasSlddrw { get; set; }

        /// <summary>
        /// 是否已导出展开 DWG（与 <c>exportdwg</c> 输出目录「钣金」或「{文件夹名}钣金」下「下料」一致；兼容旧版「展开」「{文件夹名}展开」）。
        /// </summary>
        public string Expanded { get; set; }
        
        /// <summary>
        /// 数量
        /// </summary>
        public string Quantity { get; set; }

        /// <summary>零件文件完整路径（BOM 采集时填充，供方管 STEP 等推断）。</summary>
        public string PartPath { get; set; }

        /// <summary>装配体刷新时经 asm2do + K 因子展开检查得到的错误摘要；无错误为空字符串。</summary>
        public string CheckError { get; set; }

        /// <summary>用户手动标记（零件出图状态页「标记」列；按装配体持久化）。</summary>
        public bool Marked { get; set; }
        
        /// <summary>
        /// 构造函数
        /// </summary>
        public PartStatusInfo()
        {
            PartName = string.Empty;
            PartType = string.Empty;
            Dimension = string.Empty;
            IsDrawn = "未出图"; // 默认值为未出图
            HasSlddrw = "无SLDDRW";
            Expanded = "未展开";
            Quantity = string.Empty;
            PartPath = string.Empty;
            CheckError = string.Empty;
        }
        
        /// <summary>
        /// 带参数的构造函数
        /// </summary>
        public PartStatusInfo(string partName, string partType, string dimension, string isDrawn, string quantity, string partPath = "", string expanded = "未展开", string checkError = "", string hasSlddrw = "无SLDDRW")
        {
            PartName = partName;
            PartType = partType;
            Dimension = dimension;
            IsDrawn = isDrawn;
            Quantity = quantity;
            PartPath = partPath ?? string.Empty;
            HasSlddrw = string.IsNullOrWhiteSpace(hasSlddrw) ? "无SLDDRW" : hasSlddrw;
            Expanded = string.IsNullOrWhiteSpace(expanded) ? "未展开" : expanded;
            CheckError = checkError ?? string.Empty;
        }
    }
}