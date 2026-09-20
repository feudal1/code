using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.AiBridge;
using SolidWorksAddinStudy.Services;
using tools;

namespace SolidWorksAddinStudy
{
    internal sealed class BridgeRequest
    {
        [JsonProperty("action")]
        public string Action { get; set; } = "";

        [JsonProperty("actionName")]
        public string ActionName { get; set; } = "";

        [JsonProperty("commandName")]
        public string CommandName { get; set; } = "";

        [JsonProperty("variantName")]
        public string VariantName { get; set; } = "";

        [JsonProperty("argument")]
        public string Argument { get; set; } = "";

        [JsonProperty("keyword")]
        public string Keyword { get; set; } = "";

        /// <summary><c>copy_mated_component_adjacent</c>：携带预览返回的装配计划 ID 表示确认执行。</summary>
        [JsonProperty("copyPlanId", NullValueHandling = NullValueHandling.Ignore)]
        public string? CopyPlanId { get; set; }

        [JsonProperty("equationVariable")]
        public string EquationVariable { get; set; } = "";

        [JsonProperty("equationValue")]
        public string EquationValue { get; set; } = "";

        /// <summary><c>apply_part_equation</c>：在现有方程值基础上加减（毫米）；与 equationValue 二选一。</summary>
        [JsonProperty("equationDelta")]
        public double? EquationDelta { get; set; }

        [JsonProperty("applyNow")]
        public bool ApplyNow { get; set; } = true;

        /// <summary>完整 work_projects.xml 文本（与 <see cref="WorkProjectStore"/> 序列化格式一致）。</summary>
        [JsonProperty("workProjectsXml")]
        public string WorkProjectsXml { get; set; } = "";

        [JsonProperty("boundAssemblyPath")]
        public string BoundAssemblyPath { get; set; } = "";

        /// <summary>选零件用（<c>select_part_drawing_row</c>），与 BOM 零件名称列一致（与插件导出表中表示零件名的列相同）。</summary>
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        /// <summary><c>export_selected_material_bom</c>：限定导出的 BOM 零件名。</summary>
        [JsonProperty("selectedPartNames")]
        public List<string> SelectedPartNames { get; set; } = new List<string>();

        /// <summary><c>refresh_part_bom_unit_rows</c>：false 时跳过缺失缩略图补齐（前端渲染后另发 ensure_part_bom_missing_thumbnails 后台补图）。缺省 true。</summary>
        [JsonProperty("ensureThumbnails", NullValueHandling = NullValueHandling.Ignore)]
        public bool? EnsureThumbnails { get; set; }

        /// <summary><c>export_selected_material_bom</c>：sheet / tube，可同时传两个。</summary>
        [JsonProperty("bomKinds")]
        public List<string> BomKinds { get; set; } = new List<string>();

        /// <summary><c>set_part_category_override</c>：目标 BOM 类别（钣金件/管件/机加件/外购件/组合件/其他；空串 = 清除覆盖恢复自动识别）。</summary>
        [JsonProperty("category")]
        public string Category { get; set; } = "";

        /// <summary><c>run_part_drawing_newdrw</c>：多实体零件仅对指定 solid body 出图（实体名，如 圆角7）。</summary>
        [JsonProperty("bodyName")]
        public string BodyName { get; set; } = "";

        /// <summary>多实体过滤关键字（实体名包含匹配）；与 bodyName 二选一。</summary>
        [JsonProperty("bodyKeyword")]
        public string BodyKeyword { get; set; } = "";

        /// <summary><c>set_part_drawing_mark</c>：true 标记 / false 取消标记。</summary>
        [JsonProperty("marked")]
        public bool? Marked { get; set; }

        /// <summary>选零件用：若提供则优先激活该已打开装配体；缺省则使用当前活动装配体。</summary>
        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        /// <summary>删除配合标注（<c>delete_mate_annotations</c>）时要移除的配合名列表。</summary>
        [JsonProperty("mateNames")]
        public List<string> MateNames { get; set; } = new List<string>();

        /// <summary><c>export_dimension_visual</c>：要可视化的尺寸列表（全名 + 标签 + 颜色）。</summary>
        [JsonProperty("dimensions", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeDimensionVisualItem>? DimensionVisualItems { get; set; }

        /// <summary><c>visualize_planned_mate_faces</c>：源组件短名 → 目标组件短名，把配合引用实体映射到目标实例（配合前拟用面预览）。</summary>
        [JsonProperty("replacements", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string>? Replacements { get; set; }

        /// <summary>配合模板 id（选择/读取/标注/重建/删除）。</summary>
        [JsonProperty("templateId")]
        public string TemplateId { get; set; } = "";

        /// <summary><c>sample_assembly_mate_point_cloud_preview</c>：true 时不返回点坐标，只返回各零件点数/包围盒（给 Agent 检查用）。</summary>
        [JsonProperty("summaryOnly")]
        public bool SummaryOnly { get; set; }

        /// <summary><c>list_assembly_mates</c>：true 时 assemblyMateRows 只含最近插入顶层零件相关配合。</summary>
        [JsonProperty("latestInserted")]
        public bool LatestInserted { get; set; }

        /// <summary>配合模板显示名（新建/重命名）。</summary>
        [JsonProperty("templateName")]
        public string TemplateName { get; set; } = "";

        /// <summary>拓扑库「功能构件」绑定名（如 直滚筒固定梁-短）。</summary>
        [JsonProperty("partCategoryType")]
        public string PartCategoryType { get; set; } = "";

        /// <summary>基础型材：方管 / 钣金件 / 机加件。</summary>
        [JsonProperty("baseProfileType")]
        public string BaseProfileType { get; set; } = "";

        /// <summary>拓扑注册/查询用零件完整路径。</summary>
        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        /// <summary><c>insert_assembly_component</c>：待插入的 .sldprt / .sldasm 完整路径（与 partPath、argument 同义）。</summary>
        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        /// <summary>MCP 风格 <c>call_tool</c> 的工具名（与 <see cref="BridgeMcpToolInfo.Name"/> 一致）。</summary>
        [JsonProperty("toolName")]
        public string ToolName { get; set; } = "";

        [JsonProperty("arguments", NullValueHandling = NullValueHandling.Ignore)]
        public JObject? Arguments { get; set; }

        /// <summary>
        /// 为 true 时 <c>exportdwg</c> / <c>drw2dwg</c> / <c>asm2export</c> / <c>asm_all_drw2dwg</c> / <c>part_drawing_bulk_drw2dwg</c> 等将 DWG 落在装配体侧（零件出图状态页批量操作；<c>part_drawing_bulk_drw2dwg</c> 命令本身已内置装配体侧输出）。
        /// </summary>
        [JsonProperty("useAssemblyDwgOutput")]
        public bool UseAssemblyDwgOutput { get; set; }

        /// <summary><c>read_part_drawing_dimensions</c>：返回条数上限（默认 500，最大 5000）。</summary>
        [JsonProperty("limit")]
        public int? Limit { get; set; }

        /// <summary><c>read_part_drawing_dimensions</c>：模糊搜索关键字。</summary>
        [JsonProperty("search")]
        public string Search { get; set; } = "";

        /// <summary>与 <see cref="Search"/> 同义，兼容旧客户端。</summary>
        [JsonProperty("query")]
        public string Query { get; set; } = "";

        /// <summary><c>export_part_drawing_dimensions_bom_excel</c>：输出 .xlsx 完整路径。</summary>
        [JsonProperty("excelPath")]
        public string ExcelPath { get; set; } = "";

        /// <summary><c>export_assembly_refresh_records_excel</c>：输出 .xlsx 完整路径（与 excelPath 同义）。</summary>
        [JsonProperty("assemblyRefreshRecordExcelPath")]
        public string AssemblyRefreshRecordExcelPath { get; set; } = "";

        /// <summary><c>update_part_drawing_dimension_quantity</c>：出图尺寸记录 id。</summary>
        [JsonProperty("recordId")]
        public long? RecordId { get; set; }

        /// <summary><c>update_part_drawing_dimension_quantity</c>：数量（至少 1）。</summary>
        [JsonProperty("quantity")]
        public int? Quantity { get; set; }

        /// <summary><c>update_part_drawing_dimension_is_cut</c>：是否已切割。</summary>
        [JsonProperty("isCut")]
        public bool? IsCut { get; set; }

        /// <summary><c>set_part_material</c>：材质规格（如 201、SUS201、SUS 2.00、SPPC 3.00；可带前缀「材料」）。</summary>
        [JsonProperty("material")]
        public string Material { get; set; } = "";

        /// <summary><c>pack_assembly</c>：Pack and Go 目标文件夹完整路径；<c>capture_active_view</c>：可选 PNG 输出路径（缺省 E:\my_data\sw_screenshots\active_view.png）。</summary>
        [JsonProperty("destinationPath")]
        public string DestinationPath { get; set; } = "";

        /// <summary><c>pack_model</c>：为 true 时把装配体目录下「钣金」「方管」文件夹复制进打包子文件夹。</summary>
        [JsonProperty("copySheetAndTubeFolders")]
        public bool? CopySheetAndTubeFolders { get; set; }

        /// <summary><c>pack_model</c>：为 true 时把打包子文件夹压缩成同名 zip（与打包文件夹并列）。</summary>
        [JsonProperty("compressToZip")]
        public bool? CompressToZip { get; set; }

        /// <summary><c>open_document</c>：待打开的 .sldprt / .sldasm / .slddrw 完整路径（与 partPath、componentPath、argument 同义）。</summary>
        [JsonProperty("documentPath")]
        public string DocumentPath { get; set; } = "";

        /// <summary><c>close_documents</c>：待关闭的 SW 文档完整路径列表（.sldprt / .sldasm / .slddrw）。</summary>
        [JsonProperty("documentPaths")]
        public List<string>? DocumentPaths { get; set; }

        /// <summary>
        /// AI / HTTP 桥自动执行命令时为 true：检查仍写 Console，但不弹 SolidWorks 模态框（避免阻塞 8789 响应）。
        /// 与 <see cref="AllowSolidWorksDialogs"/> 二选一；未显式允许 SW 弹窗时 HTTP 桥默认抑制。
        /// </summary>
        [JsonProperty("suppressUserDialogs")]
        public bool SuppressUserDialogs { get; set; }

        /// <summary>
        /// 为 true 时允许 SolidWorks 模态框（FolderBrowser、SendMsgToUser 等）。HTTP 桥默认 false。
        /// </summary>
        [JsonProperty("allowSolidWorksDialogs")]
        public bool AllowSolidWorksDialogs { get; set; }

        /// <summary><c>list_assembly_face_semantics</c>：为 true 时包含内表面/孔壁。</summary>
        [JsonProperty("includeInternal")]
        public bool IncludeInternal { get; set; }

        /// <summary><c>list_assembly_face_semantics</c>：面积下限 mm²（默认 5）。</summary>
        [JsonProperty("minAreaMm2")]
        public double? MinAreaMm2 { get; set; }

        /// <summary><c>list_assembly_face_semantics</c>：仅扫描实例路径含该关键字的子装配体下零件（如 593.5装配中间杆）。</summary>
        [JsonProperty("scopeComponentKeyword")]
        public string ScopeComponentKeyword { get; set; } = "";

        /// <summary><c>mark_painted_part</c> / <c>mark_painted_parts_batch</c>：喷漆颜色（如 RAL7001灰色、7001、喷漆7001）。</summary>
        [JsonProperty("paintColor")]
        public string PaintColor { get; set; } = "";

        /// <summary><c>mark_painted_parts_batch</c>：仅标注 .sldasm（默认 true）。</summary>
        [JsonProperty("onlySubAssemblies")]
        public bool? OnlySubAssemblies { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：查询板厚 (mm)；省略则返回完整扣除表。</summary>
        [JsonProperty("thicknessMm")]
        public double? ThicknessMm { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：设计长度 (mm)，如 2700、2000。</summary>
        [JsonProperty("designLengthMm")]
        public double? DesignLengthMm { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：链轮中心距/节距 (mm)，默认 95；如 120 → 11 齿总离边 65–120（单边离边 32.5–60）、14 齿总离边 75–120（单边离边 37.5–60）。</summary>
        [JsonProperty("centerDistanceMm")]
        public double? CenterDistanceMm { get; set; }

        /// <summary><c>create_drum_surface_part_and_insert</c>：两头模拟模板装配体路径。</summary>
        [JsonProperty("templateAssemblyPath")]
        public string TemplateAssemblyPath { get; set; } = "";

        /// <summary><c>create_drum_surface_part_and_insert</c>：齿轮类型（11 或 14）。</summary>
        [JsonProperty("teeth")]
        public int? Teeth { get; set; }

        /// <summary><c>create_drum_surface_part_and_insert</c>：链条节数。</summary>
        [JsonProperty("links")]
        public int? Links { get; set; }

        /// <summary><c>create_drum_surface_part_and_insert</c>：导入目标当前装配体路径。</summary>
        [JsonProperty("activeAssemblyPath")]
        public string ActiveAssemblyPath { get; set; } = "";

        /// <summary><c>apply_fixed_beam_equations</c>：齿型，默认 11。</summary>
        [JsonProperty("toothKey")]
        public string ToothKey { get; set; } = "";

        /// <summary><c>apply_power_roller_line_equations</c>：拉杆端部余量 (mm)，参与 (离边+中心距+此项)×2，默认 81.25。</summary>
        [JsonProperty("pullRodEndMarginMm")]
        public double? PullRodEndMarginMm { get; set; }

        /// <summary><c>apply_chain_transmission_equations</c>：电机垂直距 (mm)，写入装配体方程式「电机垂直距」。</summary>
        [JsonProperty("motorVerticalDistanceMm")]
        public double? MotorVerticalDistanceMm { get; set; }

        /// <summary><c>add_dimension_change_record</c>：特征说明（如 滚筒固定孔）。</summary>
        [JsonProperty("featureDescription")]
        public string FeatureDescription { get; set; } = "";

        /// <summary><c>add_dimension_change_record</c>：旧尺寸 (mm)。</summary>
        [JsonProperty("oldValueMm")]
        public double? OldValueMm { get; set; }

        /// <summary><c>add_dimension_change_record</c>：新尺寸 (mm)。</summary>
        [JsonProperty("newValueMm")]
        public double? NewValueMm { get; set; }

       /// <summary><c>add_dimension_change_record</c>：匹配类型（functional_component_contains / part_name_contains / functional_component_exact）。</summary>
        [JsonProperty("matchType")]
        public string MatchType { get; set; } = "";

        /// <summary><c>ai_create_equation</c>：方程式变量名。</summary>
        [JsonProperty("variableName")]
        public string VariableName { get; set; } = "";

        /// <summary><c>ai_create_equation</c>：表达式（如 100、A+B、"D1@Sketch1"）。</summary>
        [JsonProperty("expression")]
        public string Expression { get; set; } = "";

        /// <summary><c>ai_link_dimension_to_equation</c>：尺寸全名（如 D1@Sketch1）。</summary>
        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        /// <summary><c>label_part_face</c>：构图时的面节点 Id。</summary>
        [JsonProperty("faceIndex")]
        public int? FaceIndex { get; set; }

        /// <summary><c>label_part_face</c>：面名称（如 轴承孔面）。</summary>
        [JsonProperty("faceLabel")]
        public string FaceLabel { get; set; } = "";

        /// <summary><c>set_part_face_category_tolerance</c>：上偏差（mm，有符号，通常为正）。</summary>
        [JsonProperty("upperDev")]
        public double? UpperDev { get; set; }

        /// <summary><c>set_part_face_category_tolerance</c>：下偏差（mm，有符号，通常为负）。</summary>
        [JsonProperty("lowerDev")]
        public double? LowerDev { get; set; }

        /// <summary>兼容旧客户端：若未传 upperDev/lowerDev，则从该文本解析（如 ±0.05、+0.1/-0.05）。</summary>
        [JsonProperty("toleranceText")]
        public string ToleranceText { get; set; } = "";
    }

    internal sealed class BridgeResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; } = "";

        [JsonProperty("commands", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeCommandInfo>? Commands { get; set; }

        [JsonProperty("actions", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeActionInfo>? Actions { get; set; }

        [JsonProperty("equations", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeEquationInfo>? Equations { get; set; }

        [JsonProperty("workProjectsXml", NullValueHandling = NullValueHandling.Ignore)]
        public string? WorkProjectsXml { get; set; }

        [JsonProperty("progress", NullValueHandling = NullValueHandling.Ignore)]
        public RefreshPlanProgress? Progress { get; set; }

        [JsonProperty("boundAssemblyPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? BoundAssemblyPath { get; set; }

        /// <summary>当前刷新的装配体完整路径（<c>refresh_part_drawing_status</c>）。</summary>
        [JsonProperty("assemblyPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyPath { get; set; }

        /// <summary><c>export_assembly_glb</c>：整机 GLB 缓存路径（网页端 3D 点选用）。</summary>
        [JsonProperty("assemblyGlbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyGlbPath { get; set; }

        /// <summary><c>export_assembly_glb</c>：装配树全量组件行，供网页端把 GLB 节点映射回 BOM 行。</summary>
        [JsonProperty("assemblyGlbComponentRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyGlbComponentRow>? AssemblyGlbComponentRows { get; set; }

        /// <summary><c>export_dimension_visual</c>：模型 GLB 缓存路径（尺寸标注几何与其同一模型坐标系）。</summary>
        [JsonProperty("dimensionVisualGlbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? DimensionVisualGlbPath { get; set; }

        /// <summary><c>export_dimension_visual</c>：逐尺寸可视化几何行（画线/画点/画区域）。</summary>
        [JsonProperty("dimensionVisualRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeDimensionVisualRow>? DimensionVisualRows { get; set; }

        /// <summary>当前活动装配体文件名（含扩展名，<c>ai_get_active_assembly_name</c>）。</summary>
        [JsonProperty("assemblyName", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyName { get; set; }

        /// <summary>零件出图状态行（<c>refresh_part_drawing_status</c>）。</summary>
        [JsonProperty("partDrawingRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartDrawingRow>? PartDrawingRows { get; set; }

        /// <summary>零件 BOM（喷漆单位）粒度明细行（<c>refresh_part_bom_unit_rows</c>）。</summary>
        [JsonProperty("partBomUnitRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartBomUnitRow>? PartBomUnitRows { get; set; }

        /// <summary>零件数量与数量来源（<c>calculate_part_quantity</c>，与刷新模型 BOM 同源算法）。</summary>
        [JsonProperty("partQuantity", NullValueHandling = NullValueHandling.Ignore)]
        public BridgePartQuantityInfo? PartQuantity { get; set; }

        /// <summary>零件类别人工覆盖行（<c>list_part_category_overrides</c>）。</summary>
        [JsonProperty("partCategoryOverrides", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartCategoryOverrideRow>? PartCategoryOverrides { get; set; }

        /// <summary>工程图尺寸公差记录行（<c>scan_drawing_tolerances</c> / <c>list_drawing_tolerances</c>）。</summary>
        [JsonProperty("drawingToleranceRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeDrawingToleranceRow>? DrawingToleranceRows { get; set; }

        /// <summary><c>scan/list_drawing_tolerances</c>：公差库 SQLite 路径。</summary>
        [JsonProperty("drawingToleranceDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? DrawingToleranceDbPath { get; set; }

        /// <summary><c>query_plugin_logs</c>：插件日志库记录（%AppData%\SolidWorksAddinStudy\plugin_logs.db）。</summary>
        [JsonProperty("pluginLogRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePluginLogRow>? PluginLogRows { get; set; }

        /// <summary><c>query_plugin_logs</c>：插件日志 SQLite 路径。</summary>
        [JsonProperty("pluginLogDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginLogDbPath { get; set; }

        /// <summary><c>list_assembly_part_file_paths</c>：装配体 BOM 各零件的 SLDPRT/SLDASM 与同级 SLDDRW 磁盘路径。</summary>
        [JsonProperty("assemblyPartFileRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyPartFileRow>? AssemblyPartFileRows { get; set; }

        /// <summary><c>mark_painted_part</c> / <c>mark_painted_parts_batch</c>：喷漆标注结果行。</summary>
        [JsonProperty("paintedPartRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePaintedPartRow>? PaintedPartRows { get; set; }

        /// <summary>仅读缓存 <c>part_drawing_status_latest.json</c> 时的更新时间（毫秒时间戳）。</summary>
        [JsonProperty("partDrawingSnapshotUpdatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? PartDrawingSnapshotUpdatedAt { get; set; }

        /// <summary>工程图转 DWG 等成功后：与当前 SLDDRW 主文件名（无扩展名）一致或宽松匹配 BOM 零件名，供 TS 直接标「已出图」。</summary>
        [JsonProperty("partDrawingMarkDrawnHints", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? PartDrawingMarkDrawnHints { get; set; }

        /// <summary>当前活动已保存零件/装配/工程图路径（<c>get_active_document_path</c>）。</summary>
        [JsonProperty("activeDocumentPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ActiveDocumentPath { get; set; }

        /// <summary>小写扩展名：<c>.sldprt</c> / <c>.sldasm</c> / <c>.slddrw</c>。</summary>
        [JsonProperty("activeDocumentExtension", NullValueHandling = NullValueHandling.Ignore)]
        public string? ActiveDocumentExtension { get; set; }

        /// <summary>文件名（含扩展名）。</summary>
        [JsonProperty("activeDocumentFileName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ActiveDocumentFileName { get; set; }

        /// <summary><c>close_documents</c>：已成功关闭的文档完整路径。</summary>
        [JsonProperty("closedDocumentPaths", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? ClosedDocumentPaths { get; set; }

        /// <summary>链传动计算结果（<c>chain_transmission_calculate</c>）。</summary>
        [JsonProperty("data", NullValueHandling = NullValueHandling.Ignore)]
        public JObject? Data { get; set; }

        /// <summary>与 BOM「类别」列一致：钣金件、钣金件展开错误、管件、机加件、组合件、其他（<c>query_current_part_category_type</c>）。</summary>
        [JsonProperty("partCategoryType", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartCategoryType { get; set; }

        /// <summary>拓扑库用户标注的「零件类别」（如方管）；无标注时省略。兼容：现为功能构件名。</summary>
        [JsonProperty("topologyAnnotatedPartCategory", NullValueHandling = NullValueHandling.Ignore)]
        public string? TopologyAnnotatedPartCategory { get; set; }

        /// <summary>拓扑库「功能构件」标注（如 支撑板）。</summary>
        [JsonProperty("topologyFunctionalComponentType", NullValueHandling = NullValueHandling.Ignore)]
        public string? TopologyFunctionalComponentType { get; set; }

        /// <summary>拓扑库「基础型材」标注（方管/钣金件/机加件）。</summary>
        [JsonProperty("topologyBaseProfileType", NullValueHandling = NullValueHandling.Ignore)]
        public string? TopologyBaseProfileType { get; set; }

        /// <summary>UI 展示尺寸：钣金为展开尺寸，其它为规格尺寸。</summary>
        [JsonProperty("bomPartDimensionDisplay", NullValueHandling = NullValueHandling.Ignore)]
        public string? BomPartDimensionDisplay { get; set; }

        /// <summary>零件类别向量库中最高相似名称。</summary>
        [JsonProperty("partCategoryVectorBestMatch", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartCategoryVectorBestMatch { get; set; }

        /// <summary>零件类别向量库中最高相似度分数。</summary>
        [JsonProperty("partCategoryVectorScore", NullValueHandling = NullValueHandling.Ignore)]
        public double? PartCategoryVectorScore { get; set; }

        /// <summary>解析到的零件是否已在拓扑库中有记录。</summary>
        [JsonProperty("topologyPartRegistered", NullValueHandling = NullValueHandling.Ignore)]
        public bool? TopologyPartRegistered { get; set; }

        /// <summary>解析到的目标零件完整路径。</summary>
        [JsonProperty("resolvedPartPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ResolvedPartPath { get; set; }

        /// <summary>解析到的零件文件名（无扩展名）。</summary>
        [JsonProperty("resolvedPartName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ResolvedPartName { get; set; }

        /// <summary>多实体零件时解析到的目标实体名（Body.Name）。</summary>
        [JsonProperty("resolvedBodyName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ResolvedBodyName { get; set; }

        /// <summary><c>insert_assembly_component</c>：插入后特征树中的组件实例名。</summary>
        [JsonProperty("insertedComponentName", NullValueHandling = NullValueHandling.Ignore)]
        public string? InsertedComponentName { get; set; }

        /// <summary><c>insert_assembly_component</c>：已插入的零件/子装配体磁盘路径。</summary>
        [JsonProperty("insertedComponentPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? InsertedComponentPath { get; set; }

        /// <summary><c>copy_mated_component_adjacent</c>：预览返回的装配计划 ID；
        /// 携带本字段表示人工确认，按缓存计划执行装配（一次性）。</summary>
        [JsonProperty("copyPlanId", NullValueHandling = NullValueHandling.Ignore)]
        public string? CopyPlanId { get; set; }

        /// <summary><c>copy_mated_component_adjacent</c>：预览阶段为 true，
        /// 调用方必须核对拟安装面后携带 copyPlanId 再调一次。</summary>
        [JsonProperty("needsConfirmation", NullValueHandling = NullValueHandling.Ignore)]
        public bool? NeedsConfirmation { get; set; }

        /// <summary><c>copy_mated_component_adjacent</c>：装配计划逐行说明（插入位置、每个配合的拟用面）。</summary>
        [JsonProperty("assemblyPlanLines", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? AssemblyPlanLines { get; set; }

        /// <summary><c>pack_assembly</c>：实际写入的 Pack and Go 目标文件夹。</summary>
        [JsonProperty("packAndGoDestinationPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PackAndGoDestinationPath { get; set; }

        /// <summary><c>pack_assembly</c>：打包文件数量。</summary>
        [JsonProperty("packAndGoFileCount", NullValueHandling = NullValueHandling.Ignore)]
        public int? PackAndGoFileCount { get; set; }

        /// <summary><c>pack_model</c>：已复制进打包目录的同级输出文件夹名（钣金/方管）。</summary>
        [JsonProperty("copiedOutputFolders", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? CopiedOutputFolders { get; set; }

        /// <summary><c>pack_model</c>：装配体同级缺失、已跳过复制的输出文件夹名。</summary>
        [JsonProperty("missingOutputFolders", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? MissingOutputFolders { get; set; }

        /// <summary><c>pack_model</c>：打包后生成的 zip 完整路径。</summary>
        [JsonProperty("zipPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ZipPath { get; set; }

        /// <summary><c>capture_active_view</c>：当前图形窗口 PNG 完整路径（不改视角）。</summary>
        [JsonProperty("screenshotPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ScreenshotPath { get; set; }

        /// <summary>小型原生预览图的 data URL，供 http 页面显示本地 SW 截图。</summary>
        [JsonProperty("screenshotDataUrl", NullValueHandling = NullValueHandling.Ignore)]
        public string? ScreenshotDataUrl { get; set; }

        /// <summary><c>visualize_mate_faces</c>：配合实体点云 + 着色信息。</summary>
        [JsonProperty("mateFaceVisualRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateFaceVisualRow>? MateFaceVisualRows { get; set; }

        [JsonProperty("mateFaceVisualPreviews", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateFacePreviewRow>? MateFaceVisualPreviews { get; set; }

        /// <summary>本次写入的配合面历史 id（<c>E:\my_data\mate_face_visuals</c>）。</summary>
        [JsonProperty("mateFaceVisualHistoryId", NullValueHandling = NullValueHandling.Ignore)]
        public string? MateFaceVisualHistoryId { get; set; }

        /// <summary>按零件各一张预览 PNG（配合面核对按零件查看）。</summary>
        [JsonProperty("mateFaceVisualPartPngs", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateFaceVisualPartPngRow>? MateFaceVisualPartPngs { get; set; }

        /// <summary><c>list_mate_face_visuals</c>：配合面核对历史摘要（不含点云）。</summary>
        [JsonProperty("mateFaceVisualHistoryRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateFaceVisualHistoryRow>? MateFaceVisualHistoryRows { get; set; }

        /// <summary>已注册配合行（<c>read_mate_annotations_latest</c>）。</summary>
        [JsonProperty("registeredMateRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeRegisteredMateRow>? RegisteredMateRows { get; set; }

        /// <summary>配合标注 JSON 的 updatedAt（毫秒）。</summary>
        [JsonProperty("mateAnnotationSnapshotUpdatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? MateAnnotationSnapshotUpdatedAt { get; set; }

        /// <summary>当前选中的配合模板 id。</summary>
        [JsonProperty("selectedTemplateId", NullValueHandling = NullValueHandling.Ignore)]
        public string? SelectedTemplateId { get; set; }

        /// <summary>配合模板列表摘要。</summary>
        [JsonProperty("mateTemplateRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateTemplateRow>? MateTemplateRows { get; set; }

        /// <summary>当前配合模板 id。</summary>
        [JsonProperty("templateId", NullValueHandling = NullValueHandling.Ignore)]
        public string? TemplateId { get; set; }

        /// <summary>当前配合模板名称。</summary>
        [JsonProperty("templateName", NullValueHandling = NullValueHandling.Ignore)]
        public string? TemplateName { get; set; }

        [JsonProperty("topologyPartCategoryTypes", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? TopologyPartCategoryTypes { get; set; }

        [JsonProperty("topologyPartCategorySummaries", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeTopologyPartCategoryRow>? TopologyPartCategorySummaries { get; set; }

        [JsonProperty("topologyPartRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeTopologyPartRow>? TopologyPartRows { get; set; }

        [JsonProperty("topologyRegisteredParts", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeTopologyRegisteredPartRow>? TopologyRegisteredParts { get; set; }

        [JsonProperty("topologyTrainingExportPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? TopologyTrainingExportPath { get; set; }

        /// <summary>装配体各零件点云（<c>sample_assembly_mate_point_cloud_preview</c>）。</summary>
        [JsonProperty("assemblyComponentPointClouds", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyComponentPointCloudRow>? AssemblyComponentPointClouds { get; set; }

        /// <summary>当前零件各面点云（<c>sample_part_face_point_cloud</c>）。</summary>
        [JsonProperty("partFaceCloudRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartFaceCloudRow>? PartFaceCloudRows { get; set; }

        /// <summary>面名称补全词表（<c>sample_part_face_point_cloud</c> / <c>list_part_face_label_catalog</c>）。</summary>
        [JsonProperty("partFaceLabelVocabulary", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? PartFaceLabelVocabulary { get; set; }

        /// <summary>面名称类别及公差（<c>list_part_face_label_catalog</c>）。</summary>
        [JsonProperty("partFaceCategoryRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartFaceCategoryRow>? PartFaceCategoryRows { get; set; }

        /// <summary>已标注面名称的零件（下拉）。</summary>
        [JsonProperty("partFaceLabeledParts", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartFaceLabeledPartRow>? PartFaceLabeledParts { get; set; }

        /// <summary>装配体各零件面语义（<c>list_assembly_face_semantics</c>）。</summary>
        [JsonProperty("assemblyFaceComponents", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyFaceComponentRow>? AssemblyFaceComponents { get; set; }

        /// <summary><c>list_assembly_mates</c>：当前装配体特征树中的配合。</summary>
        [JsonProperty("assemblyMateRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyMateRow>? AssemblyMateRows { get; set; }

        /// <summary><c>list_assembly_mates</c>：按组件 ID 最近插入的顶层零件及其相关配合。</summary>
        [JsonProperty("latestInsertedMateGroups", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeLatestInsertedMateGroupRow>? LatestInsertedMateGroups { get; set; }

        /// <summary><c>list_assembly_face_semantics</c>：返回的面总数。</summary>
        [JsonProperty("assemblyFaceCount", NullValueHandling = NullValueHandling.Ignore)]
        public int? AssemblyFaceCount { get; set; }

        /// <summary><c>get_selected_face_normals</c>：当前选择集中各面的法向信息。</summary>
        [JsonProperty("selectedFaceNormals", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeSelectedFaceNormalRow>? SelectedFaceNormals { get; set; }

        /// <summary>BOM 导出历史行（<c>read_bom_export_history_latest</c>）。</summary>
        [JsonProperty("bomExportHistoryEntries", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeBomExportHistoryEntry>? BomExportHistoryEntries { get; set; }

        /// <summary>BOM 导出历史 JSON 的 updatedAt（毫秒）。</summary>
        [JsonProperty("bomExportHistoryUpdatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? BomExportHistoryUpdatedAt { get; set; }

        /// <summary>出图尺寸历史行（<c>read_part_drawing_dimensions</c>）。</summary>
        [JsonProperty("partDrawingDimensionRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartDrawingDimensionRow>? PartDrawingDimensionRows { get; set; }

        /// <summary><c>read_part_drawing_dimensions</c>：数据库路径。</summary>
        [JsonProperty("partDrawingDimensionDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartDrawingDimensionDbPath { get; set; }

        /// <summary>零件所属装配体索引行（<c>lookup_part_assembly_membership</c>）。</summary>
        [JsonProperty("partAssemblyMembershipRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartAssemblyMembershipRow>? PartAssemblyMembershipRows { get; set; }

        /// <summary><c>lookup_part_assembly_membership</c>：SQLite 路径。</summary>
        [JsonProperty("partAssemblyMembershipDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartAssemblyMembershipDbPath { get; set; }

        /// <summary><c>export_part_drawing_dimensions_bom_excel</c>：已写入的 Excel 路径。</summary>
        [JsonProperty("partDrawingDimensionExportPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartDrawingDimensionExportPath { get; set; }

        /// <summary><c>read_part_drawing_dimension_thumbnail</c>：PNG Base64。</summary>
        [JsonProperty("partDrawingDimensionThumbnailBase64", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartDrawingDimensionThumbnailBase64 { get; set; }

        /// <summary><c>export_assembly_refresh_records_excel</c>：已写入的 Excel 路径。</summary>
        [JsonProperty("assemblyRefreshRecordExportPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyRefreshRecordExportPath { get; set; }

        /// <summary><c>read/export_assembly_refresh_records</c>：SQLite 路径。</summary>
        [JsonProperty("assemblyRefreshRecordDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyRefreshRecordDbPath { get; set; }

        [JsonProperty("tools", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMcpToolInfo>? Tools { get; set; }

        /// <summary>抑制 SW 弹窗期间收集的用户提示，供 TS/Electron 展示（不阻塞 SolidWorks 进程）。</summary>
        [JsonProperty("userMessages", NullValueHandling = NullValueHandling.Ignore)]
        public List<string>? UserMessages { get; set; }

        /// <summary><c>get_plugin_host_info</c>：Loader / legacy-single-dll。</summary>
        [JsonProperty("pluginHostMode", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginHostMode { get; set; }

        /// <summary><c>get_plugin_host_info</c>：当前业务 DLL 程序集版本（InformationalVersion 优先）。</summary>
        [JsonProperty("pluginVersion", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginVersion { get; set; }

        /// <summary><c>get_plugin_host_info</c>：Loader 壳 DLL 路径。</summary>
        [JsonProperty("pluginLoaderPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginLoaderPath { get; set; }

        /// <summary><c>get_plugin_host_info</c>：当前加载的业务 sw_plugin.dll 路径。</summary>
        [JsonProperty("pluginCorePath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginCorePath { get; set; }

        /// <summary><c>get_plugin_host_info</c>：Loader 壳 DLL 最后写入时间。</summary>
        [JsonProperty("pluginLoaderBuildTime", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginLoaderBuildTime { get; set; }

        /// <summary><c>get_plugin_host_info</c>：业务 DLL 最后写入时间。</summary>
        [JsonProperty("pluginCoreBuildTime", NullValueHandling = NullValueHandling.Ignore)]
        public string? PluginCoreBuildTime { get; set; }

        /// <summary><c>get_drawing_view_model_to_view_matrix</c>：视图名称。</summary>
        [JsonProperty("viewName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ViewName { get; set; }

        /// <summary><c>get_drawing_view_model_to_view_matrix</c>：视图方向名。</summary>
        [JsonProperty("viewOrientation", NullValueHandling = NullValueHandling.Ignore)]
        public string? ViewOrientation { get; set; }

        /// <summary><c>get_drawing_view_model_to_view_matrix</c>：ModelToViewTransform.ArrayData（16 元）。</summary>
        [JsonProperty("viewTransformArrayData", NullValueHandling = NullValueHandling.Ignore)]
        public List<double>? ViewTransformArrayData { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：Type=4 扣除表说明。</summary>
        [JsonProperty("type4DeductionTableDescription", NullValueHandling = NullValueHandling.Ignore)]
        public string? Type4DeductionTableDescription { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：完整表行或查询上下文。</summary>
        [JsonProperty("type4DeductionRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeType4DeductionRow>? Type4DeductionRows { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：请求的板厚 (mm)。</summary>
        [JsonProperty("queryThicknessMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? QueryThicknessMm { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：命中的表列板厚 (mm)。</summary>
        [JsonProperty("type4TableThicknessMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? Type4TableThicknessMm { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：扣除值 (mm)。</summary>
        [JsonProperty("type4DeductionMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? Type4DeductionMm { get; set; }

        /// <summary><c>lookup_type4_deduction</c>：请求板厚是否落在表列上（非仅最近邻）。</summary>
        [JsonProperty("type4ThicknessOnTable", NullValueHandling = NullValueHandling.Ignore)]
        public bool? Type4ThicknessOnTable { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：规则说明。</summary>
        [JsonProperty("fixedBeamMountHoleDescription", NullValueHandling = NullValueHandling.Ignore)]
        public string? FixedBeamMountHoleDescription { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：请求的设计长度 (mm)。</summary>
        [JsonProperty("queryDesignLengthMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? QueryDesignLengthMm { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：请求的中心距/节距 (mm)。</summary>
        [JsonProperty("queryCenterDistanceMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? QueryCenterDistanceMm { get; set; }

        /// <summary><c>calc_fixed_beam_mount_hole_length</c>：11 齿 / 14 齿计算结果。</summary>
        [JsonProperty("fixedBeamMountHoleRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeFixedBeamMountHoleRow>? FixedBeamMountHoleRows { get; set; }

        /// <summary><c>apply_fixed_beam_equations</c>：写入的方程式变更。</summary>
        [JsonProperty("fixedBeamEquationUpdates", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeFixedBeamEquationUpdateRow>? FixedBeamEquationUpdates { get; set; }

        /// <summary><c>apply_fixed_beam_equations</c>：4 个尺寸（总长/离边/孔数/中心距）缺任意一个，需前端打开 AI 尺寸映射。</summary>
        [JsonProperty("needsDimensionMapping", NullValueHandling = NullValueHandling.Ignore)]
        public bool? NeedsDimensionMapping { get; set; }

        /// <summary><c>apply_fixed_beam_equations</c>：实际写入方式 dimension（不回退方程式）。</summary>
        [JsonProperty("fixedBeamApplyMode", NullValueHandling = NullValueHandling.Ignore)]
        public string? FixedBeamApplyMode { get; set; }

        /// <summary><c>apply_power_roller_line_equations</c>：计算后的拉杆总长 (mm)。</summary>
        [JsonProperty("pullRodLengthMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? PullRodLengthMm { get; set; }

        /// <summary><c>apply_power_roller_line_equations</c>：拉杆计算用的离边 (mm)。</summary>
        [JsonProperty("pullRodEdgeDistanceMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? PullRodEdgeDistanceMm { get; set; }

        /// <summary><c>apply_power_roller_line_equations</c>：拉杆两端合计扣减 (离边+中心距+81.25)×2 (mm)。</summary>
        [JsonProperty("pullRodEndDeductionMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? PullRodEndDeductionMm { get; set; }

        /// <summary><c>apply_power_roller_line_equations</c>：各零件更新结果。</summary>
        [JsonProperty("powerRollerLinePartRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePowerRollerLinePartResultRow>? PowerRollerLinePartRows { get; set; }

        /// <summary><c>apply_chain_transmission_equations</c>：写入的链传动方程式变更。</summary>
        [JsonProperty("chainTransmissionEquationUpdates", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeChainTransmissionEquationUpdateRow>? ChainTransmissionEquationUpdates { get; set; }

        /// <summary><c>list_dimension_change_records</c>：尺寸变更规则列表。</summary>
        [JsonProperty("dimensionChangeRecords", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeDimensionChangeRecordRow>? DimensionChangeRecords { get; set; }

        /// <summary><c>check_dimension_changes</c>：当前零件命中的遗留旧尺寸。</summary>
        [JsonProperty("dimensionChangeHits", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeDimensionChangeHitRow>? DimensionChangeHits { get; set; }

        /// <summary><c>ai_read_all_feature_dimensions</c>：所有特征尺寸列表。</summary>
        [JsonProperty("featureDimensions", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeFeatureDimensionRow>? FeatureDimensions { get; set; }

        /// <summary><c>ai_read_all_feature_dimensions</c>：尺寸总数。</summary>
        [JsonProperty("featureDimensionCount", NullValueHandling = NullValueHandling.Ignore)]
        public int? FeatureDimensionCount { get; set; }

        /// <summary><c>ai_create_equation</c> / <c>ai_link_dimension_to_equation</c>：创建/关联后的方程式索引。</summary>
        [JsonProperty("equationIndex", NullValueHandling = NullValueHandling.Ignore)]
        public int? EquationIndex { get; set; }

        /// <summary><c>ai_list_dimension_equation_links</c>：尺寸-方程式关联记忆列表。</summary>
        [JsonProperty("equationLinks", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeEquationLinkRow>? EquationLinks { get; set; }

        /// <summary><c>ai_list_dimension_equation_links</c>：SQLite 数据库路径。</summary>
        [JsonProperty("equationLinkDbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? EquationLinkDbPath { get; set; }

        public static BridgeResponse Ok(string message)
        {
            return new BridgeResponse { Success = true, Message = message };
        }

        public static BridgeResponse Fail(string message)
        {
            return new BridgeResponse { Success = false, Message = message };
        }
    }

    internal sealed class BridgeCommandInfo
    {
        [JsonProperty("id")]
        public int Id { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("localizedName")]
        public string LocalizedName { get; set; } = "";

        [JsonProperty("tooltip")]
        public string Tooltip { get; set; } = "";
    }

    internal sealed class BridgeActionInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("description")]
        public string Description { get; set; } = "";
    }

    internal sealed class BridgeEquationInfo
    {
        [JsonProperty("part")]
        public string Part { get; set; } = "";

        [JsonProperty("index")]
        public int Index { get; set; }

        [JsonProperty("variable")]
        public string Variable { get; set; } = "";

        [JsonProperty("value")]
        public string Value { get; set; } = "";
    }

    /// <summary><c>ai_read_all_feature_dimensions</c>：单条特征尺寸信息。</summary>
    internal sealed class BridgeFeatureDimensionRow
    {
        [JsonProperty("featureName")]
        public string FeatureName { get; set; } = "";

        [JsonProperty("featureTypeName")]
        public string FeatureTypeName { get; set; } = "";

        [JsonProperty("dimensionName")]
        public string DimensionName { get; set; } = "";

        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        [JsonProperty("valueMm")]
        public double ValueMm { get; set; }

        [JsonProperty("valueType")]
        public string ValueType { get; set; } = "";

        [JsonProperty("dimensionType")]
        public int DimensionType { get; set; }

        /// <summary>该尺寸已关联的全局变量名（来自记忆库，空表示未关联）。</summary>
        [JsonProperty("linkedVariableName", NullValueHandling = NullValueHandling.Ignore)]
        public string? LinkedVariableName { get; set; }
    }

    /// <summary><c>ai_list_dimension_equation_links</c>：单条尺寸-方程式关联记忆。</summary>
    internal sealed class BridgeEquationLinkRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("featureName")]
        public string FeatureName { get; set; } = "";

        [JsonProperty("featureTypeName")]
        public string FeatureTypeName { get; set; } = "";

        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        [JsonProperty("dimensionName")]
        public string DimensionName { get; set; } = "";

        [JsonProperty("dimensionValueMm")]
        public double DimensionValueMm { get; set; }

        [JsonProperty("dimensionType")]
        public string DimensionType { get; set; } = "";

        [JsonProperty("variableName")]
        public string VariableName { get; set; } = "";

        [JsonProperty("equationExpression")]
        public string EquationExpression { get; set; } = "";

        [JsonProperty("equationIndex")]
        public int EquationIndex { get; set; }

        [JsonProperty("createdAt")]
        public string CreatedAt { get; set; } = "";

        [JsonProperty("updatedAt")]
        public string UpdatedAt { get; set; } = "";
    }

    internal sealed class BridgePartDrawingRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partType")]
        public string PartType { get; set; } = "";

        [JsonProperty("dimension")]
        public string Dimension { get; set; } = "";

        [JsonProperty("engineeringDrawing")]
        public string EngineeringDrawing { get; set; } = "";

        [JsonProperty("hasSlddrw")]
        public string HasSlddrw { get; set; } = "";

        [JsonProperty("expanded")]
        public string Expanded { get; set; } = "";

        [JsonProperty("quantity")]
        public string Quantity { get; set; } = "";

        [JsonProperty("checkError", NullValueHandling = NullValueHandling.Ignore)]
        public string CheckError { get; set; } = "";

        [JsonProperty("partPath", NullValueHandling = NullValueHandling.Ignore)]
        public string PartPath { get; set; } = "";

        [JsonProperty("drawingPath", NullValueHandling = NullValueHandling.Ignore)]
        public string DrawingPath { get; set; } = "";

        [JsonProperty("marked", NullValueHandling = NullValueHandling.Ignore)]
        public bool Marked { get; set; }
    }

    /// <summary><c>refresh_part_bom_unit_rows</c>：零件 BOM（喷漆单位）粒度明细行，焊接/喷漆装配体整件一行。</summary>
    internal sealed class BridgePartBomUnitRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("quantity")]
        public int Quantity { get; set; }

        [JsonProperty("dimension")]
        public string Dimension { get; set; } = "";

        [JsonProperty("categoryGroup")]
        public string CategoryGroup { get; set; } = "";

        [JsonProperty("paintStatus")]
        public string PaintStatus { get; set; } = "";

        [JsonProperty("paintColor")]
        public string PaintColor { get; set; } = "";

        [JsonProperty("sectionName")]
        public string SectionName { get; set; } = "";

        [JsonProperty("childCount")]
        public int ChildCount { get; set; }

        [JsonProperty("partPath", NullValueHandling = NullValueHandling.Ignore)]
        public string PartPath { get; set; } = "";
    }

    /// <summary><c>calculate_part_quantity</c>：零件数量计算结果（与刷新模型 BOM「数量」列同源算法）。</summary>
    internal sealed class BridgePartQuantityInfo
    {
        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("keyword")]
        public string Keyword { get; set; } = "";

        /// <summary>true=按零件号精确同名匹配；false=包含匹配（未命中精确名时回退）。</summary>
        [JsonProperty("exactMatch")]
        public bool ExactMatch { get; set; }

        /// <summary>合计数量 = Σ 各来源行数量（刷新模型 BOM「数量」列口径）。</summary>
        [JsonProperty("totalQuantity")]
        public int TotalQuantity { get; set; }

        /// <summary>数量来源行：每条 BOM 行的数量与装配树实例明细。</summary>
        [JsonProperty("sources")]
        public List<BridgePartQuantitySourceRow> Sources { get; set; } = new List<BridgePartQuantitySourceRow>();
    }

    /// <summary><c>calculate_part_quantity</c>：单条数量来源行（一条 BOM 行 + 装配树实例父链）。</summary>
    internal sealed class BridgePartQuantitySourceRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partPath", NullValueHandling = NullValueHandling.Ignore)]
        public string PartPath { get; set; } = "";

        [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
        public string Category { get; set; } = "";

        [JsonProperty("dimension", NullValueHandling = NullValueHandling.Ignore)]
        public string Dimension { get; set; } = "";

        /// <summary>该 BOM 行「数量」列读数（与刷新模型同源；文本非正整数时记 0）。</summary>
        [JsonProperty("quantity")]
        public int Quantity { get; set; }

        /// <summary>该行数量文本原样（便于人工核对 BOM 表）。</summary>
        [JsonProperty("quantityText")]
        public string QuantityText { get; set; } = "";

        /// <summary>未压缩实例完整路径（父链/实例号，如 顶层装配-1/子装配-2/零件-3）。</summary>
        [JsonProperty("liveInstancePaths")]
        public List<string> LiveInstancePaths { get; set; } = new List<string>();

        /// <summary>被压缩（含父级压缩）的实例完整路径；BOM「数量」列不含这些。</summary>
        [JsonProperty("suppressedInstancePaths")]
        public List<string> SuppressedInstancePaths { get; set; } = new List<string>();
    }

    /// <summary><c>list_part_category_overrides</c>：零件类别人工覆盖行（bom_workflow.db）。</summary>
    internal sealed class BridgePartCategoryOverrideRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partPath", NullValueHandling = NullValueHandling.Ignore)]
        public string PartPath { get; set; } = "";

        [JsonProperty("category")]
        public string Category { get; set; } = "";

        [JsonProperty("updatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public string UpdatedAt { get; set; } = "";
    }

    internal sealed class BridgeDrawingToleranceRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartPath { get; set; }

        [JsonProperty("drwPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? DrwPath { get; set; }

        [JsonProperty("assemblyPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyPath { get; set; }

        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        [JsonProperty("dimensionValue", NullValueHandling = NullValueHandling.Ignore)]
        public double? DimensionValue { get; set; }

        [JsonProperty("isAngular", NullValueHandling = NullValueHandling.Ignore)]
        public bool IsAngular { get; set; }

        [JsonProperty("toleranceType")]
        public string ToleranceType { get; set; } = "";

        [JsonProperty("upperDev", NullValueHandling = NullValueHandling.Ignore)]
        public double? UpperDev { get; set; }

        [JsonProperty("lowerDev", NullValueHandling = NullValueHandling.Ignore)]
        public double? LowerDev { get; set; }

        [JsonProperty("limitText", NullValueHandling = NullValueHandling.Ignore)]
        public string LimitText { get; set; } = "";

        [JsonProperty("fitText", NullValueHandling = NullValueHandling.Ignore)]
        public string FitText { get; set; } = "";

        [JsonProperty("toleranceText")]
        public string ToleranceText { get; set; } = "";

        [JsonProperty("source", NullValueHandling = NullValueHandling.Ignore)]
        public string Source { get; set; } = "";

        [JsonProperty("updatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public string UpdatedAt { get; set; } = "";
    }

    internal sealed class BridgePluginLogRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("timestamp")]
        public long Timestamp { get; set; }

        [JsonProperty("year")]
        public int Year { get; set; }

        [JsonProperty("month")]
        public int Month { get; set; }

        [JsonProperty("day")]
        public int Day { get; set; }

        [JsonProperty("localDate")]
        public string LocalDate { get; set; } = "";

        [JsonProperty("plugin")]
        public string Plugin { get; set; } = "";

        [JsonProperty("title")]
        public string Title { get; set; } = "";

        [JsonProperty("callerFolder", NullValueHandling = NullValueHandling.Ignore)]
        public string CallerFolder { get; set; } = "";

        [JsonProperty("content", NullValueHandling = NullValueHandling.Ignore)]
        public string? Content { get; set; }

        [JsonProperty("contentLength")]
        public int ContentLength { get; set; }

        [JsonProperty("truncated", NullValueHandling = NullValueHandling.Ignore)]
        public bool? Truncated { get; set; }
    }

    internal sealed class BridgeAssemblyPartFileRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partType")]
        public string PartType { get; set; } = "";

        [JsonProperty("quantity")]
        public string Quantity { get; set; } = "";

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        [JsonProperty("drawingPath")]
        public string DrawingPath { get; set; } = "";

        [JsonProperty("hasDrawing")]
        public bool HasDrawing { get; set; }
    }

    internal sealed class BridgePaintedPartRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("documentPath")]
        public string DocumentPath { get; set; } = "";

        [JsonProperty("partType")]
        public string PartType { get; set; } = "";

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; } = "";

        [JsonProperty("isPainted")]
        public bool IsPainted { get; set; }

        [JsonProperty("paintColor")]
        public string PaintColor { get; set; } = "";

        [JsonProperty("similarityScore")]
        public double SimilarityScore { get; set; }
    }

    internal sealed class BridgeRegisteredMateEntityRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("entityType")]
        public string EntityType { get; set; } = "";

        [JsonProperty("recordMode")]
        public string RecordMode { get; set; } = "";

        [JsonProperty("bodyName")]
        public string BodyName { get; set; } = "";

        [JsonProperty("faceIndex")]
        public int FaceIndex { get; set; }

        [JsonProperty("faceType")]
        public string FaceType { get; set; } = "";

        [JsonProperty("wlLabel")]
        public string WlLabel { get; set; } = "";

        [JsonProperty("wlIterations")]
        public int WlIterations { get; set; } = 1;

        [JsonProperty("area")]
        public double Area { get; set; }

        [JsonProperty("pointCount")]
        public int PointCount { get; set; }

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();

        [JsonProperty("partCategoryType")]
        public string PartCategoryType { get; set; } = "";

        [JsonProperty("topologyRegistered")]
        public bool TopologyRegistered { get; set; }

        [JsonProperty("bboxLengthMm")]
        public double BboxLengthMm { get; set; }

        [JsonProperty("bboxWidthMm")]
        public double BboxWidthMm { get; set; }

        [JsonProperty("bboxHeightMm")]
        public double BboxHeightMm { get; set; }
    }

    internal sealed class BridgeAssemblyComponentPointCloudRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("glbPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? GlbPath { get; set; }

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();

        [JsonProperty("bodyPointGroups", NullValueHandling = NullValueHandling.Ignore)]
        public List<List<double[]>>? BodyPointGroups { get; set; }

        [JsonProperty("pointCount")]
        public int PointCount { get; set; }

        [JsonProperty("isAnnotated")]
        public bool IsAnnotated { get; set; }

        [JsonProperty("topologyRegistered")]
        public bool TopologyRegistered { get; set; }

        [JsonProperty("partCategoryType")]
        public string PartCategoryType { get; set; } = "";

        [JsonProperty("partBBoxMin", NullValueHandling = NullValueHandling.Ignore)]
        public List<double>? PartBBoxMin { get; set; }

        [JsonProperty("partBBoxMax", NullValueHandling = NullValueHandling.Ignore)]
        public List<double>? PartBBoxMax { get; set; }

        [JsonProperty("assemblyBBoxMin", NullValueHandling = NullValueHandling.Ignore)]
        public List<double>? AssemblyBBoxMin { get; set; }

        [JsonProperty("assemblyBBoxMax", NullValueHandling = NullValueHandling.Ignore)]
        public List<double>? AssemblyBBoxMax { get; set; }

        [JsonProperty("meshVertices", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]>? MeshVertices { get; set; }

        [JsonProperty("meshIndices", NullValueHandling = NullValueHandling.Ignore)]
        public List<int>? MeshIndices { get; set; }
    }

    /// <summary><c>export_assembly_glb</c>：装配树组件行（componentName 为 Name2，嵌套时形如 顶层-1/子装-2/子件-3）。</summary>
    internal sealed class BridgeAssemblyGlbComponentRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("isSubAssembly")]
        public bool IsSubAssembly { get; set; }
    }

    /// <summary><c>export_dimension_visual</c>：要可视化的尺寸（请求行）。</summary>
    internal sealed class BridgeDimensionVisualItem
    {
        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        /// <summary>显示标签（如 中心距），缺省用尺寸全名。</summary>
        [JsonProperty("label", NullValueHandling = NullValueHandling.Ignore)]
        public string? Label { get; set; }

        /// <summary>画线/区域颜色（#rrggbb），缺省由前端分配。</summary>
        [JsonProperty("colorHex", NullValueHandling = NullValueHandling.Ignore)]
        public string? ColorHex { get; set; }
    }

    /// <summary><c>export_dimension_visual</c>：单个尺寸的可视化几何行（模型空间，单位米，与 GLB 同坐标系）。</summary>
    internal sealed class BridgeDimensionVisualRow
    {
        [JsonProperty("dimensionFullName")]
        public string DimensionFullName { get; set; } = "";

        [JsonProperty("label")]
        public string Label { get; set; } = "";

        [JsonProperty("colorHex")]
        public string ColorHex { get; set; } = "";

        [JsonProperty("valueText")]
        public string ValueText { get; set; } = "";

        [JsonProperty("featureName")]
        public string FeatureName { get; set; } = "";

        /// <summary>几何来源：displayData / refPoints / seedFaces / none（可带 +seedFaces 后缀）。</summary>
        [JsonProperty("matchLevel")]
        public string MatchLevel { get; set; } = "";

        /// <summary>lines / points / region / none（主画法提示，前端按字段各自绘制）。</summary>
        [JsonProperty("geometryType")]
        public string GeometryType { get; set; } = "none";

        /// <summary>尺寸标注线段（每条 [x1,y1,z1,x2,y2,z2]）。</summary>
        [JsonProperty("lines", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]>? Lines { get; set; }

        /// <summary>箭头/参照点（每项 [x,y,z]）。</summary>
        [JsonProperty("points", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]>? Points { get; set; }

        /// <summary>标注文字锚点 [x,y,z]。</summary>
        [JsonProperty("labelAnchor", NullValueHandling = NullValueHandling.Ignore)]
        public double[]? LabelAnchor { get; set; }

        /// <summary>区域三角网顶点（阵列种子面，如孔阵列）。</summary>
        [JsonProperty("regionVertices", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]>? RegionVertices { get; set; }

        [JsonProperty("regionIndices", NullValueHandling = NullValueHandling.Ignore)]
        public List<int>? RegionIndices { get; set; }

        /// <summary>该尺寸收集失败时的原因（不影响其他尺寸）。</summary>
        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
        public string? Error { get; set; }
    }

    internal sealed class BridgePartFaceCloudRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        [JsonProperty("bodyName")]
        public string BodyName { get; set; } = "";

        [JsonProperty("bodyFullName")]
        public string BodyFullName { get; set; } = "";

        [JsonProperty("faceIndex")]
        public int FaceIndex { get; set; }

        [JsonProperty("faceType")]
        public string FaceType { get; set; } = "";

        [JsonProperty("areaMm2")]
        public double AreaMm2 { get; set; }

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();

        [JsonProperty("pointCount")]
        public int PointCount { get; set; }

        [JsonProperty("loops", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartFaceLoopRow>? Loops { get; set; }

        [JsonProperty("meshVertices", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]>? MeshVertices { get; set; }

        [JsonProperty("meshIndices", NullValueHandling = NullValueHandling.Ignore)]
        public List<int>? MeshIndices { get; set; }

        [JsonProperty("faceLabel")]
        public string FaceLabel { get; set; } = "";

        [JsonProperty("predictedFaceLabel", NullValueHandling = NullValueHandling.Ignore)]
        public string? PredictedFaceLabel { get; set; }

        [JsonProperty("predictedSimilarity", NullValueHandling = NullValueHandling.Ignore)]
        public double? PredictedSimilarity { get; set; }

        [JsonProperty("predictedFromPartName", NullValueHandling = NullValueHandling.Ignore)]
        public string? PredictedFromPartName { get; set; }
    }

    internal sealed class BridgePartFaceLoopRow
    {
        [JsonProperty("isOuter")]
        public bool IsOuter { get; set; } = true;

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();
    }

    internal sealed class BridgePartFaceLabeledPartRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("filePath")]
        public string FilePath { get; set; } = "";

        [JsonProperty("labeledCount")]
        public int LabeledCount { get; set; }
    }

    internal sealed class BridgePartFaceCategoryRow
    {
        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("toleranceUpper")]
        public double? ToleranceUpper { get; set; }

        [JsonProperty("toleranceLower")]
        public double? ToleranceLower { get; set; }

        [JsonProperty("toleranceText")]
        public string ToleranceText { get; set; } = "";
    }

    internal sealed class BridgeAssemblyFaceSemanticRow
    {
        [JsonProperty("bodyIndex")]
        public int BodyIndex { get; set; }

        [JsonProperty("faceIndex")]
        public int FaceIndex { get; set; }

        [JsonProperty("surfaceType")]
        public string SurfaceType { get; set; } = "";

        [JsonProperty("areaMm2")]
        public double AreaMm2 { get; set; }

        [JsonProperty("dominantNormalAxis", NullValueHandling = NullValueHandling.Ignore)]
        public string? DominantNormalAxis { get; set; }

        [JsonProperty("guessedRole", NullValueHandling = NullValueHandling.Ignore)]
        public string? GuessedRole { get; set; }

        [JsonProperty("innerLoopCount", NullValueHandling = NullValueHandling.Ignore)]
        public int? InnerLoopCount { get; set; }
    }

    internal sealed class BridgeSelectedFaceNormalRow
    {
        [JsonProperty("selectionIndex")]
        public int SelectionIndex { get; set; }

        [JsonProperty("surfaceType")]
        public string SurfaceType { get; set; } = "";

        [JsonProperty("areaMm2")]
        public double AreaMm2 { get; set; }

        [JsonProperty("normalModel")]
        public double[] NormalModel { get; set; } = Array.Empty<double>();

        [JsonProperty("normalAssembly")]
        public double[] NormalAssembly { get; set; } = Array.Empty<double>();

        [JsonProperty("dominantNormalAxis", NullValueHandling = NullValueHandling.Ignore)]
        public string? DominantNormalAxis { get; set; }

        [JsonProperty("pointOnFaceModelMm", NullValueHandling = NullValueHandling.Ignore)]
        public double[]? PointOnFaceModelMm { get; set; }

        [JsonProperty("pointOnFaceAssemblyMm", NullValueHandling = NullValueHandling.Ignore)]
        public double[]? PointOnFaceAssemblyMm { get; set; }

        [JsonProperty("componentName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ComponentName { get; set; }

        [JsonProperty("componentPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ComponentPath { get; set; }
    }

    internal sealed class BridgeAssemblyFaceComponentRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("componentInstancePath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ComponentInstancePath { get; set; }

        [JsonProperty("partCategoryType")]
        public string PartCategoryType { get; set; } = "";

        [JsonProperty("functionalComponentType")]
        public string FunctionalComponentType { get; set; } = "";

        /// <summary>各 guessedRole 面数汇总（精简模式始终返回）。</summary>
        [JsonProperty("faceRoleSummary", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, int>? FaceRoleSummary { get; set; }

        [JsonProperty("faces")]
        public List<BridgeAssemblyFaceSemanticRow> Faces { get; set; } = new List<BridgeAssemblyFaceSemanticRow>();
    }

    internal sealed class BridgeBomExportHistoryEntry
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("exportedAt")]
        public long ExportedAt { get; set; }

        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("exportType")]
        public string ExportType { get; set; } = "";

        [JsonProperty("excelPath")]
        public string ExcelPath { get; set; } = "";

        [JsonProperty("success")]
        public bool Success { get; set; } = true;
    }

    internal sealed class BridgeType4DeductionRow
    {
        [JsonProperty("thicknessMm")]
        public double ThicknessMm { get; set; }

        [JsonProperty("deductionMm")]
        public double DeductionMm { get; set; }
    }

    internal sealed class BridgeFixedBeamMountHoleRow
    {
        [JsonProperty("toothKey")]
        public string ToothKey { get; set; } = "";

        [JsonProperty("toothLabel")]
        public string ToothLabel { get; set; } = "";

        [JsonProperty("minAdjustmentMm")]
        public double MinAdjustmentMm { get; set; }

        [JsonProperty("maxAdjustmentMm")]
        public double MaxAdjustmentMm { get; set; }

        [JsonProperty("adjustmentRangeText")]
        public string AdjustmentRangeText { get; set; } = "";

        [JsonProperty("designRangeMinMm")]
        public double DesignRangeMinMm { get; set; }

        [JsonProperty("designRangeMaxMm")]
        public double DesignRangeMaxMm { get; set; }

        [JsonProperty("designRangeText")]
        public string DesignRangeText { get; set; } = "";

        [JsonProperty("segmentCount")]
        public int SegmentCount { get; set; }

        [JsonProperty("pitchSpacingMm")]
        public double PitchSpacingMm { get; set; }

        [JsonProperty("adjustmentMm")]
        public double AdjustmentMm { get; set; }

        [JsonProperty("actualLengthMm")]
        public double ActualLengthMm { get; set; }

        [JsonProperty("edgeDistanceMm")]
        public double EdgeDistanceMm { get; set; }

        [JsonProperty("formula")]
        public string Formula { get; set; } = "";

        [JsonProperty("deltaFromDesignMm")]
        public double DeltaFromDesignMm { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; } = "";

        [JsonProperty("mountScrewCount")]
        public int MountScrewCount { get; set; }

        [JsonProperty("mountScrewPositionsMm")]
        public List<double> MountScrewPositionsMm { get; set; } = new List<double>();

        [JsonProperty("mountScrewReason")]
        public string MountScrewReason { get; set; } = "";
    }

    internal sealed class BridgeFixedBeamEquationUpdateRow
    {
        [JsonProperty("role")]
        public string Role { get; set; } = "";

        [JsonProperty("variableName")]
        public string VariableName { get; set; } = "";

        [JsonProperty("oldValue")]
        public string OldValue { get; set; } = "";

        [JsonProperty("newValue")]
        public string NewValue { get; set; } = "";

        [JsonProperty("applied")]
        public bool Applied { get; set; }
    }

    internal sealed class BridgeChainTransmissionEquationUpdateRow
    {
        [JsonProperty("role")]
        public string Role { get; set; } = "";

        [JsonProperty("variableName")]
        public string VariableName { get; set; } = "";

        [JsonProperty("oldValue")]
        public string OldValue { get; set; } = "";

        [JsonProperty("newValue")]
        public string NewValue { get; set; } = "";

        [JsonProperty("applied")]
        public bool Applied { get; set; }
    }

    internal sealed class BridgePowerRollerLinePartResultRow
    {
        [JsonProperty("role")]
        public string Role { get; set; } = "";

        [JsonProperty("keyword")]
        public string Keyword { get; set; } = "";

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; } = "";

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("pullRodLengthMm", NullValueHandling = NullValueHandling.Ignore)]
        public double? PullRodLengthMm { get; set; }

        [JsonProperty("equationUpdates", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeFixedBeamEquationUpdateRow>? EquationUpdates { get; set; }

        [JsonProperty("fixedBeamCalc", NullValueHandling = NullValueHandling.Ignore)]
        public BridgeFixedBeamMountHoleRow? FixedBeamCalc { get; set; }
    }

    internal sealed class BridgeDimensionChangeRecordRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("matchKey")]
        public string MatchKey { get; set; } = "";

        [JsonProperty("matchType")]
        public string MatchType { get; set; } = "";

        [JsonProperty("featureDescription")]
        public string FeatureDescription { get; set; } = "";

        [JsonProperty("geometryType")]
        public string GeometryType { get; set; } = "";

        [JsonProperty("oldValueMm")]
        public double OldValueMm { get; set; }

        [JsonProperty("newValueMm")]
        public double NewValueMm { get; set; }

        [JsonProperty("toleranceMm")]
        public double ToleranceMm { get; set; }

        [JsonProperty("note")]
        public string? Note { get; set; }

        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonProperty("createdAt")]
        public string? CreatedAt { get; set; }

        [JsonProperty("updatedAt")]
        public string? UpdatedAt { get; set; }
    }

    internal sealed class BridgeDimensionChangeHitRow
    {
        [JsonProperty("recordId")]
        public long RecordId { get; set; }

        [JsonProperty("matchKey")]
        public string MatchKey { get; set; } = "";

        [JsonProperty("featureDescription")]
        public string FeatureDescription { get; set; } = "";

        [JsonProperty("oldValueMm")]
        public double OldValueMm { get; set; }

        [JsonProperty("newValueMm")]
        public double NewValueMm { get; set; }

        [JsonProperty("foundDiametersMm")]
        public List<double> FoundDiametersMm { get; set; } = new();
    }

    internal sealed class BridgePartDrawingDimensionRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("filePath")]
        public string FilePath { get; set; } = "";

        [JsonProperty("partPath")]
        public string? PartPath { get; set; }

        [JsonProperty("drwPath")]
        public string? DrwPath { get; set; }

        [JsonProperty("category")]
        public string Category { get; set; } = "";

        [JsonProperty("specDimension")]
        public string SpecDimension { get; set; } = "";

        [JsonProperty("unfoldedDimension")]
        public string UnfoldedDimension { get; set; } = "";

        [JsonProperty("surfaceArea")]
        public int? SurfaceArea { get; set; }

        [JsonProperty("thicknessMm")]
        public double? ThicknessMm { get; set; }

        [JsonProperty("isStainless")]
        public bool IsStainless { get; set; }

        [JsonProperty("materialDisplay")]
        public string MaterialDisplay { get; set; } = "";

        [JsonProperty("massKg")]
        public string MassKg { get; set; } = "";

        [JsonProperty("source")]
        public string Source { get; set; } = "";

        [JsonProperty("createdAt")]
        public string CreatedAt { get; set; } = "";

        [JsonProperty("quantity")]
        public int Quantity { get; set; } = 1;

        [JsonProperty("isCut")]
        public bool IsCut { get; set; }

        [JsonProperty("assemblyPath")]
        public string? AssemblyPath { get; set; }

        [JsonProperty("hasThumbnail")]
        public bool HasThumbnail { get; set; }

        [JsonProperty("isPainted")]
        public bool IsPainted { get; set; }

        [JsonProperty("paintColor")]
        public string PaintColor { get; set; } = "";
    }

    internal sealed class BridgePartAssemblyMembershipRow
    {
        [JsonProperty("id")]
        public long Id { get; set; }

        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = "";

        [JsonProperty("drwPath")]
        public string? DrwPath { get; set; }

        [JsonProperty("assemblyName")]
        public string AssemblyName { get; set; } = "";

        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("updatedAt")]
        public string UpdatedAt { get; set; } = "";
    }

    internal sealed class BridgeTopologyPartCategoryRow
    {
        [JsonProperty("categoryName")]
        public string CategoryName { get; set; } = "";

        [JsonProperty("samplePartName")]
        public string SamplePartName { get; set; } = "";

        [JsonProperty("baseProfile")]
        public string BaseProfile { get; set; } = "";

        [JsonProperty("thumbnailBase64")]
        public string? ThumbnailBase64 { get; set; }
    }

    internal sealed class BridgeTopologyRegisteredPartRow
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = "";

        [JsonProperty("filePath")]
        public string FilePath { get; set; } = "";

        [JsonProperty("functionalComponentType")]
        public string FunctionalComponentType { get; set; } = "";

        [JsonProperty("baseProfileType")]
        public string BaseProfileType { get; set; } = "";
    }

    internal sealed class BridgeTopologyPartRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("partCategoryType")]
        public string PartCategoryType { get; set; } = "";

        [JsonProperty("baseProfileType")]
        public string BaseProfileType { get; set; } = "";

        [JsonProperty("topologyRegistered")]
        public bool TopologyRegistered { get; set; }

        [JsonProperty("topologyPartRegistered")]
        public bool TopologyPartRegistered { get; set; }

        [JsonProperty("bboxLengthMm")]
        public double BboxLengthMm { get; set; }

        [JsonProperty("bboxWidthMm")]
        public double BboxWidthMm { get; set; }

        [JsonProperty("bboxHeightMm")]
        public double BboxHeightMm { get; set; }
    }

    internal sealed class BridgeMateTemplateRow
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("templateName")]
        public string TemplateName { get; set; } = "";

        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("assemblyName")]
        public string AssemblyName { get; set; } = "";

        [JsonProperty("updatedAt")]
        public long UpdatedAt { get; set; }

        [JsonProperty("mateCount")]
        public int MateCount { get; set; }
    }

    internal sealed class BridgeRegisteredMateRow
    {
        [JsonProperty("mateName")]
        public string MateName { get; set; } = "";

        [JsonProperty("mateType")]
        public string MateType { get; set; } = "";

        [JsonProperty("alignment")]
        public string Alignment { get; set; } = "";

        [JsonProperty("mateValue")]
        public double? MateValue { get; set; }

        [JsonProperty("mateValueUnit")]
        public string MateValueUnit { get; set; } = "";

        [JsonProperty("registeredAt")]
        public string RegisteredAt { get; set; } = "";

        [JsonProperty("entities")]
        public List<BridgeRegisteredMateEntityRow> Entities { get; set; } = new List<BridgeRegisteredMateEntityRow>();
    }

    internal sealed class BridgeMateEntityBriefRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("entityType")]
        public string EntityType { get; set; } = "";
    }

    internal sealed class BridgeMateFaceVisualRow
    {
        [JsonProperty("mateName")]
        public string MateName { get; set; } = "";

        [JsonProperty("mateType")]
        public string MateType { get; set; } = "";

        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("entityType")]
        public string EntityType { get; set; } = "";

        [JsonProperty("colorHex")]
        public string ColorHex { get; set; } = "";

        [JsonProperty("colored")]
        public bool Colored { get; set; }

        [JsonProperty("pointCount")]
        public int PointCount { get; set; }

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();

        [JsonProperty("meshVertices", NullValueHandling = NullValueHandling.Ignore)]
        public List<double[]> MeshVertices { get; set; } = new List<double[]>();

        [JsonProperty("meshIndices", NullValueHandling = NullValueHandling.Ignore)]
        public List<int> MeshIndices { get; set; } = new List<int>();

        [JsonProperty("loops", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMateFaceLoopRow> Loops { get; set; } = new List<BridgeMateFaceLoopRow>();
    }

    internal sealed class BridgeMateFacePreviewRow
    {
        [JsonProperty("mateName")] public string MateName { get; set; } = "";
        [JsonProperty("mateType")] public string MateType { get; set; } = "";
        [JsonProperty("componentNames")] public List<string> ComponentNames { get; set; } = new List<string>();
        [JsonProperty("highlightedComponent")] public string HighlightedComponent { get; set; } = "";
        [JsonProperty("screenshotDataUrl")] public string ScreenshotDataUrl { get; set; } = "";
    }

    internal sealed class BridgeMateFaceLoopRow
    {
        [JsonProperty("isOuter")]
        public bool IsOuter { get; set; } = true;

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();
    }

    internal sealed class BridgeMateFaceVisualHistoryRow
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("createdAt")]
        public string CreatedAt { get; set; } = "";

        [JsonProperty("source")]
        public string Source { get; set; } = "";

        [JsonProperty("keyword")]
        public string Keyword { get; set; } = "";

        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("previewPng")]
        public string PreviewPng { get; set; } = "";

        [JsonProperty("entityCount")]
        public int EntityCount { get; set; }

        [JsonProperty("summary")]
        public string Summary { get; set; } = "";

        [JsonProperty("partPngs")]
        public List<BridgeMateFaceVisualPartPngRow> PartPngs { get; set; } = new List<BridgeMateFaceVisualPartPngRow>();
    }

    internal sealed class BridgeMateFaceVisualPartPngRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("previewPng")]
        public string PreviewPng { get; set; } = "";

        [JsonProperty("faceCount")]
        public int FaceCount { get; set; }
    }

    internal sealed class BridgeAssemblyMateRow
    {
        [JsonProperty("mateName")]
        public string MateName { get; set; } = "";

        [JsonProperty("mateType")]
        public string MateType { get; set; } = "";

        [JsonProperty("alignment")]
        public string Alignment { get; set; } = "";

        [JsonProperty("suppressed")]
        public bool Suppressed { get; set; }

        [JsonProperty("flipped")]
        public bool Flipped { get; set; }

        [JsonProperty("errorCode")]
        public int ErrorCode { get; set; }

        [JsonProperty("isError")]
        public bool IsError { get; set; }

        [JsonProperty("mateValue", NullValueHandling = NullValueHandling.Ignore)]
        public double? MateValue { get; set; }

        [JsonProperty("mateValueUnit", NullValueHandling = NullValueHandling.Ignore)]
        public string? MateValueUnit { get; set; }

        [JsonProperty("componentNames")]
        public List<string> ComponentNames { get; set; } = new List<string>();

        [JsonProperty("entities")]
        public List<BridgeMateEntityBriefRow> Entities { get; set; } = new List<BridgeMateEntityBriefRow>();
    }

    internal sealed class BridgeLatestInsertedMateGroupRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("documentType")]
        public string DocumentType { get; set; } = "";

        [JsonProperty("componentId")]
        public int ComponentId { get; set; }

        [JsonProperty("componentsInScope")]
        public int ComponentsInScope { get; set; }

        [JsonProperty("mates")]
        public List<BridgeAssemblyMateRow> Mates { get; set; } = new List<BridgeAssemblyMateRow>();
    }

    /// <summary>与 MCP tools/list 类似的元数据（供 TS / AI 发现能力）。</summary>
    internal sealed class BridgeMcpToolInfo
    {
        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("description")]
        public string Description { get; set; } = "";

        [JsonProperty("inputSchema")]
        public JObject InputSchema { get; set; } = new JObject();
    }

    public partial class AddinStudy
    {
        private static CommandBridgeHttpServer? _commandBridgeHttpServer;

        /// <summary>当前 HTTP 桥请求是否应抑制 SolidWorks 模态框（跨线程传递到 STA 主线程）。</summary>
        private static readonly AsyncLocal<bool> BridgeSuppressUserDialogsScope = new();

        private static void ApplyBridgeDialogPolicy(BridgeRequest? request)
        {
            if (request == null)
            {
                BridgeSuppressUserDialogsScope.Value = true;
                return;
            }

            request.SuppressUserDialogs = !request.AllowSolidWorksDialogs;
            BridgeSuppressUserDialogsScope.Value = request.SuppressUserDialogs;
        }

        private static void AttachSuppressedUserMessages(BridgeResponse? response)
        {
            if (response == null || !BridgeSuppressUserDialogsScope.Value)
            {
                return;
            }

            IReadOnlyList<string> pending = BridgeAutomationContext.TakePendingUserMessages();
            if (pending.Count == 0)
            {
                return;
            }

            response.UserMessages = new List<string>(pending);
        }

        private static BridgeResponse ExecuteWithBridgeSuppress(Func<BridgeResponse> action)
        {
            if (!BridgeSuppressUserDialogsScope.Value)
            {
                return action();
            }

            using (BridgeAutomationContext.EnterSuppressUserDialogs())
            {
                BridgeResponse response = action();
                AttachSuppressedUserMessages(response);
                return response;
            }
        }

        private void StartCommandBridgeServer()
        {
            try
            {
                ForceStopCommandBridgeServer();

                int port = 8789;
                string? portEnv = global::System.Environment.GetEnvironmentVariable("MY_C_SW_BRIDGE_HTTP_PORT");
                if (!string.IsNullOrWhiteSpace(portEnv)
                    && int.TryParse(portEnv.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)
                    && p > 0
                    && p <= 65535)
                {
                    port = p;
                }

                _commandBridgeHttpServer = new CommandBridgeHttpServer(port, HandleBridgeRequest);
                _commandBridgeHttpServer.Start();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"命令桥接 HTTP 启动失败: {ex.Message}");
            }
        }

        private void StopCommandBridgeServer() => ForceStopCommandBridgeServer();

        /// <summary>热重载后停止 HTTP 桥（Loader 通过反射调用，避免旧 slot 占用 8789）。</summary>
        public static void ForceStopCommandBridgeServer()
        {
            try
            {
                _commandBridgeHttpServer?.Dispose();
                _commandBridgeHttpServer = null;
                Debug.WriteLine("命令桥接 HTTP 已停止");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"命令桥接停止失败: {ex.Message}");
            }
        }

        /// <summary>Loader / reload_plugin 后确保当前 core 实例监听 8789。</summary>
        public static void EnsureCommandBridgeRunning()
        {
            Current?.StartCommandBridgeServer();
        }

        private BridgeResponse HandleBridgeRequest(BridgeRequest request)
        {
            bool prevSuppressScope = BridgeSuppressUserDialogsScope.Value;
            ApplyBridgeDialogPolicy(request);
            try
            {
                return HandleBridgeRequestImpl(request);
            }
            finally
            {
                BridgeSuppressUserDialogsScope.Value = prevSuppressScope;
            }
        }

        private BridgeResponse HandleBridgeRequestImpl(BridgeRequest request)
        {
            string rawAction = request?.Action?.Trim() ?? "";
            if (string.Equals(rawAction, "refresh_part_drawing_status", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "refresh_model_and_workflow", StringComparison.OrdinalIgnoreCase))
            {
                return RefreshPartDrawingStatusBridge(request);
            }

            if (string.Equals(rawAction, "refresh_part_bom_unit_rows", StringComparison.OrdinalIgnoreCase))
            {
                return RefreshPartBomUnitRowsBridge(request);
            }

            if (string.Equals(rawAction, "calculate_part_quantity", StringComparison.OrdinalIgnoreCase))
            {
                return CalculatePartQuantityBridge(request);
            }

            if (string.Equals(rawAction, "ensure_part_bom_missing_thumbnails", StringComparison.OrdinalIgnoreCase))
            {
                return EnsurePartBomMissingThumbnailsBridge(request);
            }

            if (string.Equals(rawAction, "set_part_category_override", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartCategoryOverrideBridge(request);
            }

            if (string.Equals(rawAction, "list_part_category_overrides", StringComparison.OrdinalIgnoreCase))
            {
                return ListPartCategoryOverridesBridge();
            }

            if (string.Equals(rawAction, "read_part_drawing_status_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingStatusLatestBridge();
            }

            if (string.Equals(rawAction, "read_refresh_plan_progress", StringComparison.OrdinalIgnoreCase))
            {
                return ReadRefreshPlanProgressBridge();
            }

            if (string.Equals(rawAction, "lookup_type4_deduction", StringComparison.OrdinalIgnoreCase))
            {
                return LookupType4DeductionBridge(request);
            }

            if (string.Equals(rawAction, "calc_fixed_beam_mount_hole_length", StringComparison.OrdinalIgnoreCase))
            {
                return CalcFixedBeamMountHoleLengthBridge(request);
            }

            if (string.Equals(rawAction, "copy_sketch_entities_by_screw_positions", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CopySketchEntitiesByScrewPositionsBridge(request));
            }

            if (string.Equals(rawAction, "apply_fixed_beam_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyFixedBeamEquationsBridge(request));
            }

            if (string.Equals(rawAction, "apply_power_roller_line_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyPowerRollerLineEquationsBridge(request));
            }

            if (string.Equals(rawAction, "apply_chain_transmission_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyChainTransmissionEquationsBridge(request));
            }

            if (string.Equals(rawAction, "create_drum_surface_part_and_insert", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CreateDrumSurfacePartAndInsertBridge(request));
            }

            if (string.Equals(rawAction, "ai_read_all_feature_dimensions", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AiReadAllFeatureDimensionsBridge(request));
            }

            if (string.Equals(rawAction, "list_dimension_change_records", StringComparison.OrdinalIgnoreCase))
            {
                return ListDimensionChangeRecordsBridge(request);
            }

            if (string.Equals(rawAction, "add_dimension_change_record", StringComparison.OrdinalIgnoreCase))
            {
                return AddDimensionChangeRecordBridge(request);
            }

            if (string.Equals(rawAction, "check_dimension_changes", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CheckDimensionChangesBridge(request));
            }

            if (string.Equals(rawAction, "get_selected_face_normals", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => GetSelectedFaceNormalsBridge());
            }

            if (string.Equals(rawAction, "list_assembly_part_file_paths", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ListAssemblyPartFilePathsBridge(request));
            }

            if (string.Equals(rawAction, "capture_feudal3d_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return CaptureFeudal3dAssemblyBridge();
            }

            if (string.Equals(rawAction, "export_feudal3d_exact_part", StringComparison.OrdinalIgnoreCase))
                return ExportFeudal3dExactPart(request);

            if (string.Equals(rawAction, "capture_feudal3d_sheet_part", StringComparison.OrdinalIgnoreCase))
                return CaptureFeudal3dSheetPart(request);

            if (string.Equals(rawAction, "capture_feudal3d_structure", StringComparison.OrdinalIgnoreCase))
                return CaptureFeudal3dAssemblyBridge(true);

            if (string.Equals(rawAction, "export_assembly_glb", StringComparison.OrdinalIgnoreCase))
            {
                return ExportAssemblyGlbBridge(request);
            }

            if (string.Equals(rawAction, "sync_whole_machine_part_bom", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SyncWholeMachinePartBomBridge(request));
            }

            if (string.Equals(rawAction, "mark_painted_part", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => MarkPaintedPartBridge(request));
            }

            if (string.Equals(rawAction, "mark_painted_parts_batch", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => MarkPaintedPartsBatchBridge(request));
            }

            if (string.Equals(rawAction, "assembly_part_by_name", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AssemblyPartByNameBridge(request));
            }

            if (string.Equals(rawAction, "test_vector_similarity", StringComparison.OrdinalIgnoreCase))
            {
                return TestVectorSimilarityBridge(request);
            }

            if (string.Equals(rawAction, "list_assembly_face_semantics", StringComparison.OrdinalIgnoreCase))
            {
                string kw = (request?.Keyword ?? request?.Search ?? request?.Query ?? string.Empty).Trim();
                PluginRuntimeLog.WriteLine($"[桥接] list_assembly_face_semantics 排队主线程 keyword=\"{kw}\"");
                return RunOnMainThread(() => ListAssemblyFaceSemanticsBridge(request));
            }

            if (string.Equals(rawAction, "create_guide_roller", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => CreateGuideRollerBridge(request));

            if (string.Equals(rawAction, "create_hex_step_shaft", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => CreateHexStepShaftBridge(request));

            if (string.Equals(rawAction, "feudal3d_build_model", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => Feudal3dBuildModelBridge(request));

            if (string.Equals(rawAction, "create_empty_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CreateEmptyAssemblyBridge(request));
            }

            if (string.Equals(rawAction, "insert_assembly_component", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => InsertAssemblyComponentBridge(request));
            }

            if (string.Equals(rawAction, "copy_mated_component_adjacent", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CopyMatedComponentAdjacentBridge(request));
            }

            if (string.Equals(rawAction, "stagger_chain_to_lower_sprocket", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => StaggerChainToLowerSprocketBridge(request));
            }

            if (string.Equals(rawAction, "capture_active_view", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "screenshot_active_view", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CaptureActiveViewBridge(request));
            }

            if (string.Equals(rawAction, "visualize_mate_faces", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => VisualizeMateFacesBridge(request));
            }

            if (string.Equals(rawAction, "visualize_planned_mate_faces", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => VisualizePlannedMateFacesBridge(request));
            }

            if (string.Equals(rawAction, "add_planned_mate", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AddPlannedMateBridge(request));
            }

            if (string.Equals(rawAction, "delete_mate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "delete_mates", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => DeleteMateBridge(request));
            }

            if (string.Equals(rawAction, "capture_mate_face_views", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CaptureMateFaceViewsBridge(request));
            }

            if (string.Equals(rawAction, "list_mate_face_visuals", StringComparison.OrdinalIgnoreCase))
            {
                return ListMateFaceVisualsBridge(request);
            }

            if (string.Equals(rawAction, "read_mate_face_visual", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateFaceVisualBridge(request);
            }

            if (string.Equals(rawAction, "pack_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => PackAssemblyBridge(request));
            }

            if (string.Equals(rawAction, "pack_model", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => PackModelBridge(request));
            }

            if (string.Equals(rawAction, "read_mate_annotations_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateAnnotationsLatestBridge(request);
            }

            if (string.Equals(rawAction, "list_mate_annotation_templates", StringComparison.OrdinalIgnoreCase))
            {
                return ListMateAnnotationTemplatesBridge();
            }

            if (string.Equals(rawAction, "select_mate_annotation_template", StringComparison.OrdinalIgnoreCase))
            {
                return SelectMateAnnotationTemplateBridge(request);
            }

            if (string.Equals(rawAction, "rename_mate_annotation_template", StringComparison.OrdinalIgnoreCase))
            {
                return RenameMateAnnotationTemplateBridge(request);
            }

            if (string.Equals(rawAction, "create_mate_annotation_template", StringComparison.OrdinalIgnoreCase))
            {
                return CreateMateAnnotationTemplateBridge(request);
            }

            if (string.Equals(rawAction, "delete_mate_annotation_template", StringComparison.OrdinalIgnoreCase))
            {
                return DeleteMateAnnotationTemplateBridge(request);
            }

            if (string.Equals(rawAction, "list_topology_part_categories", StringComparison.OrdinalIgnoreCase))
            {
                return ListTopologyPartCategoriesBridge();
            }

            if (string.Equals(rawAction, "list_topology_registered_parts", StringComparison.OrdinalIgnoreCase))
            {
                return ListTopologyRegisteredPartsBridge();
            }

            if (string.Equals(rawAction, "list_mate_template_part_topology", StringComparison.OrdinalIgnoreCase))
            {
                return ListMateTemplatePartTopologyBridge(request);
            }

            if (string.Equals(rawAction, "lookup_part_topology", StringComparison.OrdinalIgnoreCase))
            {
                return LookupPartTopologyBridge(request);
            }

            if (string.Equals(rawAction, "sample_part_face_point_cloud", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SamplePartFacePointCloudBridge(request));
            }

            if (string.Equals(rawAction, "label_part_face", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => LabelPartFaceBridge(request));
            }

            if (string.Equals(rawAction, "clear_part_face_label", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ClearPartFaceLabelBridge(request));
            }

            if (string.Equals(rawAction, "list_part_face_label_catalog", StringComparison.OrdinalIgnoreCase))
            {
                return ListPartFaceLabelCatalogBridge();
            }

            if (string.Equals(rawAction, "add_part_face_label_category", StringComparison.OrdinalIgnoreCase))
            {
                return AddPartFaceLabelCategoryBridge(request);
            }

            if (string.Equals(rawAction, "delete_part_face_label_category", StringComparison.OrdinalIgnoreCase))
            {
                return DeletePartFaceLabelCategoryBridge(request);
            }

            if (string.Equals(rawAction, "set_part_face_category_tolerance", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartFaceCategoryToleranceBridge(request);
            }

            if (string.Equals(rawAction, "register_part_to_topology", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RegisterPartToTopologyBridge(request));
            }

            if (string.Equals(rawAction, "bind_part_category", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => BindPartCategoryBridge(request));
            }

            if (string.Equals(rawAction, "register_mate_template_parts_to_topology", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RegisterMateTemplatePartsToTopologyBridge(request));
            }

            if (string.Equals(rawAction, "export_topology_training_dataset", StringComparison.OrdinalIgnoreCase))
            {
                return ExportTopologyTrainingDatasetBridge();
            }

            if (string.Equals(rawAction, "delete_mate_annotations", StringComparison.OrdinalIgnoreCase))
            {
                return DeleteMateAnnotationsBridge(request);
            }

            if (string.Equals(rawAction, "register_mate_annotations", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "register_all_mate_annotations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RegisterMateAnnotationsBridge(request));
            }

            if (string.Equals(rawAction, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RestoreMateAnnotationsBridge(request));
            }

            if (string.Equals(rawAction, "list_assembly_mates", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ListAssemblyMatesBridge(request));
            }

            if (string.Equals(rawAction, "sample_assembly_mate_point_cloud_preview", StringComparison.OrdinalIgnoreCase))
            {
                if (_pointCloudSamplingInProgress)
                {
                    return BridgeResponse.Fail("点云采样正在执行中，请勿重复触发");
                }

                _pointCloudSamplingInProgress = true;
                try
                {
                    return RunOnMainThread(() => SampleAssemblyMatePointCloudPreviewBridge(request));
                }
                finally
                {
                    _pointCloudSamplingInProgress = false;
                }
            }

            if (string.Equals(rawAction, "read_bom_export_history_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadBomExportHistoryLatestBridge();
            }

            if (string.Equals(rawAction, "read_part_drawing_dimensions", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingDimensionsBridge(request);
            }

            if (string.Equals(rawAction, "lookup_part_assembly_membership", StringComparison.OrdinalIgnoreCase))
            {
                return LookupPartAssemblyMembershipBridge(request);
            }

            if (string.Equals(rawAction, "export_part_drawing_dimensions_bom_excel", StringComparison.OrdinalIgnoreCase))
            {
                return ExportPartDrawingDimensionsBomExcelBridge(request);
            }

            if (string.Equals(rawAction, "update_part_drawing_dimension_quantity", StringComparison.OrdinalIgnoreCase))
            {
                return UpdatePartDrawingDimensionQuantityBridge(request);
            }

            if (string.Equals(rawAction, "update_part_drawing_dimension_is_cut", StringComparison.OrdinalIgnoreCase))
            {
                return UpdatePartDrawingDimensionIsCutBridge(request);
            }

            if (string.Equals(rawAction, "read_part_drawing_dimension_thumbnail", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingDimensionThumbnailBridge(request);
            }

            if (string.Equals(rawAction, "export_assembly_refresh_records_excel", StringComparison.OrdinalIgnoreCase))
            {
                return ExportAssemblyRefreshRecordsExcelBridge(request);
            }

            if (string.Equals(rawAction, "select_part_drawing_row", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SelectPartDrawingRowBridge(request));
            }

            if (string.Equals(rawAction, "run_part_drawing_newdrw", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RunPartDrawingNewDrwBridge(request));
            }

            if (string.Equals(rawAction, "add_part_drawing_info_table", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AddPartDrawingInfoTableBridge(request));
            }

            if (string.Equals(rawAction, "set_part_drawing_mark", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartDrawingMarkBridge(request);
            }

            if (string.Equals(rawAction, "clear_part_drawing_status", StringComparison.OrdinalIgnoreCase))
            {
                return ClearPartDrawingStatusBridge();
            }

            if (string.Equals(rawAction, "scan_drawing_tolerances", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ScanDrawingTolerancesBridge(request));
            }

            if (string.Equals(rawAction, "list_drawing_tolerances", StringComparison.OrdinalIgnoreCase))
            {
                return ListDrawingTolerancesBridge(request);
            }

            if (string.Equals(rawAction, "query_plugin_logs", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "list_plugin_logs", StringComparison.OrdinalIgnoreCase))
            {
                return QueryPluginLogsBridge(request);
            }

            if (string.Equals(rawAction, "ping", StringComparison.OrdinalIgnoreCase))
            {
                return BridgeResponse.Ok("pong");
            }

            if (string.Equals(rawAction, "cancel_current_command", StringComparison.OrdinalIgnoreCase))
            {
                return CancelCurrentCommandBridge();
            }

            if (string.Equals(rawAction, "list_commands", StringComparison.OrdinalIgnoreCase))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    Commands = GetBridgeCommandsSnapshot()
                };
            }

            if (string.Equals(rawAction, "list_actions", StringComparison.OrdinalIgnoreCase))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    Actions = GetBridgeActionsSnapshot()
                };
            }

            if (string.Equals(rawAction, "list_tools", StringComparison.OrdinalIgnoreCase))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    Tools = GetMcpToolsSnapshot()
                };
            }

            return RunOnMainThread(() => HandleBridgeRequestCore(request));
        }

        /// <summary>
        /// 仅读取 %AppData%\SolidWorksAddinStudy\part_drawing_status_latest.json，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse ReadPartDrawingStatusLatestBridge()
        {
            if (!PartDrawingStatusPublisher.TryReadLatestParts(out string asm, out long updatedAt, out List<PartStatusInfo> parts))
            {
                return BridgeResponse.Fail("尚无零件出图缓存 JSON，请先在装配体上执行刷新（refresh_part_drawing_status）。");
            }

            List<BridgePartDrawingRow> bridgeRows = parts.Select(ToBridgePartDrawingRow).ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                AssemblyPath = asm,
                PartDrawingRows = bridgeRows,
                PartDrawingSnapshotUpdatedAt = updatedAt
            };
        }

        /// <summary>
        /// 仅读取 %AppData%\SolidWorksAddinStudy\refresh_plan_progress.json，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse ReadRefreshPlanProgressBridge()
        {
            RefreshPlanProgress? progress = RefreshPlanProgressStore.ReadLatest();
            if (progress == null)
            {
                return new BridgeResponse { Success = true, Message = "尚无刷新计划进度", Progress = null };
            }
            return new BridgeResponse { Success = true, Message = "ok", Progress = progress };
        }

        private static BridgePartDrawingRow ToBridgePartDrawingRow(PartStatusInfo p)
        {
            return new BridgePartDrawingRow
            {
                PartName = p.PartName ?? "",
                PartType = p.PartType ?? "",
                Dimension = p.Dimension ?? "",
                EngineeringDrawing = p.IsDrawn ?? "",
                HasSlddrw = p.HasSlddrw ?? "无SLDDRW",
                Expanded = p.Expanded ?? "",
                Quantity = p.Quantity ?? "",
                CheckError = p.CheckError ?? "",
                PartPath = p.PartPath ?? "",
                DrawingPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(p.PartPath),
                Marked = p.Marked
            };
        }

        /// <summary>零件出图状态页：标记或取消标记单个零件（写项目库与 assistant JSON）。</summary>
        private static BridgeResponse SetPartDrawingMarkBridge(BridgeRequest? request)
        {
            string partName = (request?.PartName ?? request?.Argument ?? string.Empty).Trim();
            string asmPath = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
            string partPath = (request?.PartPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(partName))
            {
                return BridgeResponse.Fail("partName 不能为空（可用字段 partName 或 argument）");
            }

            if (request == null || !request.Marked.HasValue)
            {
                return BridgeResponse.Fail("marked 不能为空（true 标记 / false 取消）");
            }

            bool marked = request.Marked.Value;
            if (string.IsNullOrEmpty(asmPath)
                && !PartDrawingStatusPublisher.TryReadLatestParts(out asmPath, out _, out _))
            {
                return BridgeResponse.Fail("assemblyPath 为空且尚无出图缓存 JSON");
            }

            PartStatusProjectStore.SavePartMark(asmPath, partName, partPath, marked);
            if (!PartDrawingStatusPublisher.TryApplyPartMarked(
                    asmPath,
                    partName,
                    partPath,
                    marked,
                    out long updatedAt,
                    out List<PartStatusInfo> parts))
            {
                return BridgeResponse.Fail("更新出图状态缓存失败，请先执行 refresh_part_drawing_status");
            }

            return new BridgeResponse
            {
                Success = true,
                Message = marked ? $"已标记：{partName}" : $"已取消标记：{partName}",
                AssemblyPath = asmPath,
                PartDrawingRows = parts.Select(ToBridgePartDrawingRow).ToList(),
                PartDrawingSnapshotUpdatedAt = updatedAt
            };
        }

        /// <summary>
        /// 零件出图状态页：清除出图状态（删最新快照 JSON 与当前装配体持久化项目、清空绑定装配体）。
        /// 清空绑定后 copyfile（复制工程图到剪贴板）不再把 DWG 额外复制到订单（装配体）文件夹。
        /// </summary>
        private static BridgeResponse ClearPartDrawingStatusBridge()
        {
            string cleared = PartDrawingStatusService.ClearDrawingStatus();
            string head = string.IsNullOrEmpty(cleared)
                ? "已清除出图状态（原无装配体记录）"
                : $"已清除出图状态：{cleared}";
            return BridgeResponse.Ok(head + "；已解除装配体绑定，之后复制工程图不再额外复制到订单文件夹。");
        }

        /// <summary>
        /// 扫描工程图尺寸公差并写入 drawing_tolerances.db（整图替换）。
        /// 目标：当前活动工程图，或 request.DocumentPath / argument 指定的 .slddrw（静默打开，扫完关闭）。
        /// </summary>
        private BridgeResponse ScanDrawingTolerancesBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string drwPath = (
                request?.DocumentPath
                ?? request?.Argument
                ?? string.Empty).Trim();
            string asmPath = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();

            ModelDoc2? drawingModel = null;
            bool openedHere = false;
            try
            {
                if (drwPath.Length > 0)
                {
                    ModelDoc2? active = app.IActiveDoc2;
                    string activePath = active?.GetPathName()?.Trim() ?? string.Empty;
                    if (active != null
                        && active.GetType() == (int)swDocumentTypes_e.swDocDRAWING
                        && string.Equals(activePath, drwPath, StringComparison.OrdinalIgnoreCase))
                    {
                        drawingModel = active;
                    }
                    else
                    {
                        int errors = 0;
                        int warnings = 0;
                        ModelDoc2? opened = app.OpenDoc6(
                            drwPath,
                            (int)swDocumentTypes_e.swDocDRAWING,
                            (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                            string.Empty,
                            ref errors,
                            ref warnings) as ModelDoc2;
                        if (opened == null)
                        {
                            return BridgeResponse.Fail($"打开工程图失败：{drwPath}（errors={errors}）");
                        }

                        drawingModel = opened;
                        openedHere = true;
                    }
                }
                else
                {
                    ModelDoc2? active = app.IActiveDoc2;
                    if (active == null || active.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                    {
                        return BridgeResponse.Fail("当前没有打开的工程图（请先打开 .slddrw，或传 documentPath 指定工程图）");
                    }

                    drawingModel = active;
                }

                int count = DrawingToleranceScanner.RecordDrawingTolerances(
                    drawingModel,
                    string.IsNullOrEmpty(asmPath) ? null : asmPath,
                    "bridge_scan");
                string scannedPath = drawingModel.GetPathName()?.Trim() ?? string.Empty;
                List<DrawingToleranceRecord> rows = scannedPath.Length > 0
                    ? new DrawingToleranceDatabase().ListRecords(drwPath: scannedPath, limit: 5000)
                    : new List<DrawingToleranceRecord>();

                return new BridgeResponse
                {
                    Success = true,
                    Message = count > 0
                        ? $"已记录 {count} 个带公差的尺寸"
                        : "该工程图没有带公差的尺寸",
                    DrawingToleranceRows = rows.Select(ToBridgeDrawingToleranceRow).ToList(),
                    DrawingToleranceDbPath = DrawingToleranceDatabase.DefaultDbPath
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"扫描公差失败: {ex.Message}");
            }
            finally
            {
                if (openedHere && drawingModel != null)
                {
                    try
                    {
                        app.CloseDoc(drawingModel.GetTitle() ?? string.Empty);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
        }

        /// <summary>读取 drawing_tolerances.db 公差记录（search 模糊 / partName / drwPath 过滤）。</summary>
        private static BridgeResponse ListDrawingTolerancesBridge(BridgeRequest? request)
        {
            string search = (
                request?.Search
                ?? request?.Query
                ?? request?.Keyword
                ?? string.Empty).Trim();
            string partName = (request?.PartName ?? string.Empty).Trim();
            string drwPath = (
                request?.DocumentPath
                ?? string.Empty).Trim();
            int limit = request?.Limit ?? 500;
            try
            {
                List<DrawingToleranceRecord> rows =
                    new DrawingToleranceDatabase().ListRecords(search, partName, drwPath, limit);
                return new BridgeResponse
                {
                    Success = true,
                    Message = rows.Count > 0 ? $"共 {rows.Count} 条公差记录" : "暂无公差记录",
                    DrawingToleranceRows = rows.Select(ToBridgeDrawingToleranceRow).ToList(),
                    DrawingToleranceDbPath = DrawingToleranceDatabase.DefaultDbPath
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取公差记录失败: {ex.Message}");
            }
        }

        private static BridgeDrawingToleranceRow ToBridgeDrawingToleranceRow(DrawingToleranceRecord r)
        {
            return new BridgeDrawingToleranceRow
            {
                Id = r.Id,
                PartName = r.PartName ?? string.Empty,
                PartPath = r.PartPath,
                DrwPath = r.DrwPath,
                AssemblyPath = r.AssemblyPath,
                DimensionFullName = r.DimensionFullName ?? string.Empty,
                DimensionValue = r.DimensionValue,
                IsAngular = r.IsAngular,
                ToleranceType = r.ToleranceType ?? string.Empty,
                UpperDev = r.UpperDev,
                LowerDev = r.LowerDev,
                LimitText = r.LimitText ?? string.Empty,
                FitText = r.FitText ?? string.Empty,
                ToleranceText = r.ToleranceText ?? string.Empty,
                Source = r.Source ?? string.Empty,
                UpdatedAt = r.UpdatedAt ?? string.Empty,
            };
        }

        private const int PluginLogContentMaxChars = 16384;

        /// <summary>
        /// 查询 %AppData%\SolidWorksAddinStudy\plugin_logs.db（不访问 SolidWorks）。
        /// keyword/search 模糊匹配行字段（plugin/title/callerFolder/local_date），不搜正文；recordId 取单条全文；summaryOnly 只返回标题与长度。
        /// </summary>
        private static BridgeResponse QueryPluginLogsBridge(BridgeRequest? request)
        {
            string search = CoalesceArg(
                request?.Search,
                request?.Query,
                request?.Keyword);
            int limit = request?.Limit ?? 30;
            bool summaryOnly = request?.SummaryOnly ?? false;
            long? recordId = request?.RecordId;
            if (recordId.HasValue && recordId.Value > 0)
            {
                summaryOnly = false;
                limit = Math.Max(limit, 1);
                search = "";
            }

            try
            {
                List<PluginLogDatabase.PluginLogRecord> records =
                    PluginLogDatabase.Query(limit, search, recordId);
                var rows = new List<BridgePluginLogRow>(records.Count);
                foreach (PluginLogDatabase.PluginLogRecord r in records)
                {
                    string content = r.Content ?? string.Empty;
                    bool truncated = false;
                    string? payload = null;
                    if (!summaryOnly)
                    {
                        if (content.Length > PluginLogContentMaxChars)
                        {
                            payload = content.Substring(0, PluginLogContentMaxChars)
                                + $"\n…(已截断，原文 {content.Length} 字符；传 recordId={r.Id} 可再查)";
                            truncated = true;
                        }
                        else
                        {
                            payload = content;
                        }
                    }

                    rows.Add(new BridgePluginLogRow
                    {
                        Id = r.Id,
                        Timestamp = r.TimestampMs,
                        Year = r.Year,
                        Month = r.Month,
                        Day = r.Day,
                        LocalDate = r.LocalDate ?? string.Empty,
                        Plugin = r.Plugin ?? string.Empty,
                        Title = r.Title ?? string.Empty,
                        CallerFolder = r.CallerFolder ?? string.Empty,
                        Content = payload,
                        ContentLength = content.Length,
                        Truncated = truncated ? true : null,
                    });
                }

                string msg = rows.Count > 0
                    ? $"共 {rows.Count} 条插件日志"
                    : "暂无插件日志";
                if (!string.IsNullOrEmpty(search))
                {
                    msg += $"（keyword={search}）";
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = msg,
                    PluginLogRows = rows,
                    PluginLogDbPath = PluginLogDatabase.DatabasePath
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取插件日志失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 从已打开装配体 BOM 列出各零件 <c>.sldprt</c>/<c>.sldasm</c> 与同级 <c>.slddrw</c> 完整路径（供 Cursor / AI 复制或归档）。
        /// </summary>
        private BridgeResponse ListAssemblyPartFilePathsBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            string keyword = (
                request?.Keyword
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();

            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            if (!AssemblyPartPathService.TryCollectFromAssembly(
                    app,
                    assemblyModel,
                    string.IsNullOrEmpty(keyword) ? null : keyword,
                    out string assemblyPath,
                    out List<AssemblyPartFileInfo> rows,
                    out string collectErr))
            {
                return BridgeResponse.Fail(collectErr);
            }

            var bridgeRows = rows
                .Select(r => new BridgeAssemblyPartFileRow
                {
                    PartName = r.PartName ?? "",
                    PartType = r.PartType ?? "",
                    Quantity = r.Quantity ?? "",
                    PartPath = r.PartPath ?? "",
                    DrawingPath = r.DrawingPath ?? "",
                    HasDrawing = r.HasDrawing
                })
                .ToList();

            string msg = string.IsNullOrEmpty(keyword)
                ? $"已列出 {bridgeRows.Count} 个零件/子装配体文件路径"
                : $"已列出 {bridgeRows.Count} 个匹配「{keyword}」的零件/子装配体文件路径";

            return new BridgeResponse
            {
                Success = true,
                Message = msg,
                AssemblyPath = assemblyPath,
                AssemblyPartFileRows = bridgeRows
            };
        }

        private BridgeResponse SyncWholeMachinePartBomBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? request?.DocumentPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            if (!asm2bom.TrySyncPaintUnitPartBomToWorkflowDb(app, assemblyModel, out string syncMsg))
            {
                return BridgeResponse.Fail(string.IsNullOrWhiteSpace(syncMsg) ? "同步整机 BOM 失败" : syncMsg);
            }

            return new BridgeResponse
            {
                Success = true,
                Message = syncMsg,
                AssemblyPath = assemblyModel.GetPathName()
            };
        }

        private BridgeResponse MarkPaintedPartBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string documentPath = ResolvePaintDocumentPathFromRequest(request);
            string paintColor = (request?.PaintColor ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(documentPath))
            {
                return BridgeResponse.Fail("documentPath / partPath 不能为空");
            }

            if (!PaintedPartBridgeService.TryMarkDocument(
                    app,
                    documentPath,
                    paintColor,
                    out PaintedPartBridgeMarkResult markResult,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "标注喷漆件失败");
            }

            var row = ToBridgePaintedPartRow(markResult);
            return new BridgeResponse
            {
                Success = markResult.Success,
                Message = markResult.Message,
                PaintedPartRows = new List<BridgePaintedPartRow> { row }
            };
        }

        private BridgeResponse MarkPaintedPartsBatchBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            string keyword = (
                request?.Keyword
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();
            string paintColor = (request?.PaintColor ?? string.Empty).Trim();
            bool onlySubAssemblies = request?.OnlySubAssemblies ?? true;

            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            List<string>? explicitPaths = request?.DocumentPaths?
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToList();

            if (!PaintedPartBridgeService.TryMarkAssemblyTargets(
                    app,
                    assemblyModel,
                    keyword,
                    paintColor,
                    onlySubAssemblies,
                    explicitPaths,
                    out string assemblyPath,
                    out List<PaintedPartBridgeMarkResult> results,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "批量标注喷漆件失败");
            }

            var rows = results.Select(ToBridgePaintedPartRow).ToList();
            int ok = rows.Count(r => r.Success);
            int fail = rows.Count - ok;
            string msg = fail == 0
                ? $"已标注 {ok} 个喷漆件（颜色 {PaintedPartMarkHelper.NormalizePaintColorInput(paintColor)}）"
                : $"喷漆标注完成：成功 {ok}，失败 {fail}（颜色 {PaintedPartMarkHelper.NormalizePaintColorInput(paintColor)}）";

            return new BridgeResponse
            {
                Success = ok > 0,
                Message = msg,
                AssemblyPath = assemblyPath,
                PaintedPartRows = rows
            };
        }

        /// <summary>
        /// 按装配体 BOM 零件名称查询或标注喷漆件：无 <c>paintColor</c> 时只查询；有 <c>paintColor</c> 时写入向量库（含喷漆颜色，不改 SW 文档属性）。
        /// </summary>
        private BridgeResponse AssemblyPartByNameBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            string partName = (
                request?.PartName
                ?? request?.Keyword
                ?? request?.Search
                ?? request?.Query
                ?? request?.Argument
                ?? string.Empty).Trim();
            string paintColor = (request?.PaintColor ?? string.Empty).Trim();
            bool onlySubAssemblies = request?.OnlySubAssemblies ?? false;

            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            bool isMark = paintColor.Length > 0;
            if (isMark)
            {
                if (!PaintedPartBridgeService.TryMarkByPartName(
                        app,
                        assemblyModel,
                        partName,
                        paintColor,
                        onlySubAssemblies,
                        out string assemblyPath,
                        out List<PaintedPartBridgeMarkResult> markResults,
                        out string? markErr))
                {
                    return BridgeResponse.Fail(markErr ?? "按名称标注喷漆件失败");
                }

                var rows = markResults.Select(ToBridgePaintedPartRow).ToList();
                int ok = rows.Count(r => r.Success);
                int fail = rows.Count - ok;
                string msg = fail == 0
                    ? $"已按名称「{partName}」标注 {ok} 个喷漆件（颜色 {PaintedPartMarkHelper.NormalizePaintColorInput(paintColor)}）"
                    : $"按名称「{partName}」喷漆标注完成：成功 {ok}，失败 {fail}（颜色 {PaintedPartMarkHelper.NormalizePaintColorInput(paintColor)}）";

                return new BridgeResponse
                {
                    Success = ok > 0,
                    Message = msg,
                    AssemblyPath = assemblyPath,
                    PaintedPartRows = rows
                };
            }

            if (!PaintedPartBridgeService.TryQueryByPartName(
                    app,
                    assemblyModel,
                    partName,
                    onlySubAssemblies,
                    out string queryAssemblyPath,
                    out List<PaintedPartBridgeMarkResult> queryResults,
                    out string? queryErr))
            {
                return BridgeResponse.Fail(queryErr ?? "按名称查询零件失败");
            }

            var queryRows = queryResults.Select(ToBridgePaintedPartRow).ToList();
            return new BridgeResponse
            {
                Success = true,
                Message = $"已按名称「{partName}」查询到 {queryRows.Count} 个零件/子装配体",
                AssemblyPath = queryAssemblyPath,
                PaintedPartRows = queryRows
            };
        }

        private static string ResolvePaintDocumentPathFromRequest(BridgeRequest? request)
        {
            foreach (string candidate in new[]
            {
                request?.DocumentPath ?? string.Empty,
                request?.PartPath ?? string.Empty,
                request?.ComponentPath ?? string.Empty,
                request?.Argument ?? string.Empty
            })
            {
                string path = candidate.Trim();
                if (path.Length > 0)
                {
                    return path;
                }
            }

            return string.Empty;
        }

        private static BridgePaintedPartRow ToBridgePaintedPartRow(PaintedPartBridgeMarkResult result)
        {
            return new BridgePaintedPartRow
            {
                PartName = result.PartName ?? string.Empty,
                DocumentPath = result.DocumentPath ?? string.Empty,
                PartType = result.PartType ?? string.Empty,
                Success = result.Success,
                Message = result.Message ?? string.Empty,
                IsPainted = result.IsPainted,
                PaintColor = result.PaintColor ?? string.Empty,
                SimilarityScore = result.SimilarityScore
            };
        }

        /// <summary>
        /// 调试：计算两段文本在去数字/ASCII字母/标点归一化后的向量相似度。
        /// 参数 arguments.text1、arguments.text2；返回 data.score、normalized1、normalized2、error、dimension。
        /// </summary>
        private BridgeResponse TestVectorSimilarityBridge(BridgeRequest request)
        {
            string text1 = (request?.Arguments?["text1"]?.ToString() ?? string.Empty).Trim();
            string text2 = (request?.Arguments?["text2"]?.ToString() ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text1) || string.IsNullOrEmpty(text2))
            {
                return BridgeResponse.Fail("arguments.text1 和 arguments.text2 不能为空");
            }

            var result = PaintedPartVectorStore.ComputeEmbeddingSimilarity(text1, text2);
            var data = new JObject
            {
                ["score"] = result.Score,
                ["normalized1"] = result.Normalized1,
                ["normalized2"] = result.Normalized2,
                ["error"] = result.Error ?? "",
                ["dimension"] = result.Score > 0 ? 0 : 0
            };
            return new BridgeResponse
            {
                Success = true,
                Message = $"相似度 {result.Score:F4}",
                Data = data
            };
        }

        /// <summary>
        /// 扫描装配体各零件面：装配坐标系下的面积、法向、边属性与配合面角色猜测（默认忽略内表面）。
        /// </summary>
        private BridgeResponse ListAssemblyFaceSemanticsBridge(BridgeRequest request)
        {
            var bridgeSw = Stopwatch.StartNew();
            PluginRuntimeLog.WriteLine("[桥接] list_assembly_face_semantics 主线程开始执行");

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();

            var resolveAsmSw = Stopwatch.StartNew();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            PluginRuntimeLog.WriteLine(
                $"[桥接] list_assembly_face_semantics 解析装配体 (+{resolveAsmSw.ElapsedMilliseconds}ms) ok={assemblyModel != null}");
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            string keyword = (
                request?.Keyword
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();
            string scopeKeyword = (request?.ScopeComponentKeyword ?? string.Empty).Trim();
            double minArea = request?.MinAreaMm2 ?? 5.0;

            var options = new AssemblyFaceSemanticsOptions
            {
                Keyword = keyword,
                ScopeComponentKeyword = scopeKeyword,
                IncludeInternal = request?.IncludeInternal ?? false,
                MateCandidatesOnly = true,
                MinAreaMm2 = minArea,
                IncludeEdgeDetails = false,
                Log = PluginRuntimeLog.WriteLine,
                HeartbeatIntervalMs = 60_000
            };

            PluginRuntimeLog.WriteLine(
                $"[桥接] list_assembly_face_semantics Collect 开始 keyword=\"{keyword}\" scope=\"{scopeKeyword}\" (+{bridgeSw.ElapsedMilliseconds}ms)");

            var collectSw = Stopwatch.StartNew();
            List<AssemblyComponentFaceSemantics> components = AssemblyFaceSemanticsScanner.Collect(
                app,
                assemblyModel,
                options,
                out string? collectErr);
            PluginRuntimeLog.WriteLine(
                $"[桥接] list_assembly_face_semantics Collect 结束 count={components.Count} (+{collectSw.ElapsedMilliseconds}ms, 累计 {bridgeSw.ElapsedMilliseconds}ms)");

            if (components.Count == 0)
            {
                return BridgeResponse.Fail(collectErr ?? "未能扫描到装配体面");
            }

            string assemblyPath = assemblyModel.GetPathName()?.Trim() ?? "";
            var mapSw = Stopwatch.StartNew();
            var bridgeRows = components
                .Select(MapAssemblyFaceComponentRow)
                .ToList();
            PluginRuntimeLog.WriteLine(
                $"[桥接] list_assembly_face_semantics MapRows (+{mapSw.ElapsedMilliseconds}ms)");

            int faceCount = bridgeRows.Sum(r => r.Faces?.Count ?? 0);
            string effectiveScope = (options.ResolvedScopeKeyword ?? scopeKeyword).Trim();
            string mode = options.ResolvedKeywordMode ?? "";
            string msg = mode == "part"
                ? $"已扫描零件「{keyword}」共 {bridgeRows.Count} 个实例、{faceCount} 个面"
                : !string.IsNullOrEmpty(effectiveScope)
                    ? $"已扫描子装配体「{effectiveScope}」下 {bridgeRows.Count} 个零件、共 {faceCount} 个面"
                    : string.IsNullOrEmpty(keyword)
                        ? $"已扫描 {bridgeRows.Count} 个零件、共 {faceCount} 个面"
                        : $"已扫描 {bridgeRows.Count} 个匹配零件、共 {faceCount} 个面";

            string doneLine = $"[桥接] list_assembly_face_semantics 完成: {msg} (+{bridgeSw.ElapsedMilliseconds}ms)";
            PluginRuntimeLog.WriteLine(doneLine);

            return new BridgeResponse
            {
                Success = true,
                Message = msg,
                AssemblyPath = assemblyPath,
                AssemblyFaceComponents = bridgeRows,
                AssemblyFaceCount = faceCount
            };
        }

        private static BridgeAssemblyFaceComponentRow MapAssemblyFaceComponentRow(
            AssemblyComponentFaceSemantics component)
        {
            var mateFaces = (component.Faces ?? new List<AssemblyFaceSemantic>())
                .Where(f => f.IsMateCandidate)
                .ToList();
            var roleSummary = mateFaces
                .GroupBy(f => string.IsNullOrWhiteSpace(f.GuessedRole) ? "未知" : f.GuessedRole.Trim())
                .ToDictionary(g => g.Key, g => g.Count());

            return new BridgeAssemblyFaceComponentRow
            {
                ComponentName = component.ComponentName ?? "",
                ComponentPath = component.ComponentPath ?? "",
                PartCategoryType = component.PartCategoryType ?? "",
                FunctionalComponentType = component.FunctionalComponentType ?? "",
                FaceRoleSummary = roleSummary,
                Faces = mateFaces.Select(MapAssemblyFaceSemanticRow).ToList()
            };
        }

        private static BridgeAssemblyFaceSemanticRow MapAssemblyFaceSemanticRow(AssemblyFaceSemantic face)
        {
            return new BridgeAssemblyFaceSemanticRow
            {
                BodyIndex = face.BodyIndex,
                FaceIndex = face.FaceIndex,
                SurfaceType = face.SurfaceType ?? "",
                AreaMm2 = Math.Round(face.AreaMm2, 1),
                DominantNormalAxis = face.DominantNormalAxis ?? "",
                GuessedRole = face.GuessedRole ?? "",
                InnerLoopCount = face.InnerLoopCount > 0 ? face.InnerLoopCount : null
            };
        }

        /// <summary>
        /// 仅读取 %AppData%\SolidWorksAddinStudy\assembly_mate_annotations.json，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse ReadMateAnnotationsLatestBridge(BridgeRequest? request = null)
        {
            string? templateId = request?.TemplateId?.Trim();
            AssemblyMateAnnotationSnapshot snapshot = new AssemblyMateAnnotationSnapshot();
            bool ok = !string.IsNullOrWhiteSpace(templateId)
                ? MateAnnotationPublisher.TryReadById(templateId, out snapshot)
                : MateAnnotationPublisher.TryReadSelected(out snapshot);
            if (!ok)
            {
                return BridgeResponse.Fail("尚无配合模板，请先在源装配体特征树选中 Mate 并执行「标注配合」。");
            }

            return BuildMateAnnotationBridgeResponse(snapshot);
        }

        /// <summary>
        /// 静默采集配合到模板：有选中则采所选，无选中则采根装配体全部配合（面→WL，边/点→点云）。不弹 SendMsgToUser。
        /// </summary>
        private BridgeResponse RegisterMateAnnotationsBridge(BridgeRequest request)
        {
            PluginRuntimeLog.BeginEntry("SolidWorks", "register_mate_annotation");
            bool ok = false;
            try
            {
                SldWorks? swApp = GetSwApp();
                if (swApp == null)
                {
                    return BridgeResponse.Fail("SolidWorks 未连接");
                }

                string asmHint = (
                    request?.AssemblyPath
                    ?? request?.BoundAssemblyPath
                    ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(asmHint) && File.Exists(asmHint))
                {
                    BridgeResponse openResp = OpenDocumentBridgeCore(asmHint);
                    if (!openResp.Success)
                    {
                        return openResp;
                    }
                }

                if (swApp.ActiveDoc is not ModelDoc2 model
                    || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    return BridgeResponse.Fail("请先打开已保存的装配体");
                }

                string? templateId = request?.TemplateId?.Trim();
                if (!string.IsNullOrWhiteSpace(templateId))
                {
                    MateAnnotationPublisher.TrySelectTemplate(templateId, out _);
                }
                else
                {
                    templateId = MateAnnotationPublisher.GetSelectedTemplateId();
                }

                AssemblyMateAnnotationSnapshot? snapshot = MateAnnotationRecorder.RegisterSelectedMates(
                    swApp,
                    model,
                    out string? errorMessage);
                if (snapshot == null)
                {
                    return BridgeResponse.Fail(errorMessage ?? "标注配合失败");
                }

                string writtenId = MateAnnotationPublisher.MergeAndWrite(snapshot, templateId);
                if (!MateAnnotationPublisher.TryReadById(writtenId, out AssemblyMateAnnotationSnapshot stored)
                    && !MateAnnotationPublisher.TryReadSelected(out stored))
                {
                    stored = snapshot;
                    stored.TemplateId = writtenId;
                }

                BridgeResponse response = BuildMateAnnotationBridgeResponse(stored);
                response.Message = MateAnnotationRecorder.FormatSummary(stored).Replace("\r\n", "；").Replace("\n", "；");
                response.SelectedTemplateId = writtenId;
                response.TemplateId = writtenId;
                ok = true;
                return response;
            }
            finally
            {
                PluginRuntimeLog.EndEntry(ok);
            }
        }

        /// <summary>
        /// 静默按模板重建配合（面→WL，边/点→点云）。不弹 SendMsgToUser。
        /// </summary>
        private BridgeResponse RestoreMateAnnotationsBridge(BridgeRequest request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            CommandCancelManager.ArmCancelListening();

            try
            {
                string asmHint = (
                    request?.AssemblyPath
                    ?? request?.BoundAssemblyPath
                    ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(asmHint) && File.Exists(asmHint))
                {
                    BridgeResponse openResp = OpenDocumentBridgeCore(asmHint);
                    if (!openResp.Success)
                    {
                        return openResp;
                    }
                }

                if (swApp.ActiveDoc is not ModelDoc2 model
                    || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    return BridgeResponse.Fail("请先打开已保存的装配体");
                }

                string asmPath = model.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(asmPath))
                {
                    return BridgeResponse.Fail("装配体尚未保存，请先保存后再重建配合");
                }

                string? templateId = request?.TemplateId?.Trim();
                if (!string.IsNullOrWhiteSpace(templateId))
                {
                    MateAnnotationPublisher.TrySelectTemplate(templateId, out _);
                }

                if (!MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot)
                    && !MateAnnotationPublisher.TryReadSelected(out snapshot))
                {
                    return BridgeResponse.Fail("未找到配合方式模板，请先执行 register_mate_annotations");
                }

                IReadOnlyList<string>? mateNamesFilter = null;
                List<string> filterNames = ResolveMateNamesFromRequest(request);
                if (filterNames.Count > 0)
                {
                    mateNamesFilter = filterNames;
                }

                MateRestoreSummary restoreSummary = MateAnnotationRestorer.RestoreForAssembly(
                    swApp,
                    model,
                    snapshot,
                    mateNamesFilter,
                    out string? restoreError);

                if (!string.IsNullOrWhiteSpace(restoreError) && restoreSummary.Attempted == 0)
                {
                    return BridgeResponse.Fail(restoreError);
                }

                if (!string.IsNullOrWhiteSpace(restoreError)
                    && restoreError.IndexOf("中止", StringComparison.Ordinal) >= 0)
                {
                    BridgeResponse cancelled = BuildMateAnnotationBridgeResponse(snapshot);
                    cancelled.Success = false;
                    cancelled.Message = MateAnnotationRestorer.FormatSummary(restoreSummary)
                        .Replace("\r\n", "；")
                        .Replace("\n", "；");
                    cancelled.AssemblyPath = asmPath;
                    return cancelled;
                }

                BridgeResponse response = BuildMateAnnotationBridgeResponse(snapshot);
                response.Success = restoreSummary.Failed == 0 && restoreSummary.Succeeded > 0;
                if (!response.Success && restoreSummary.Succeeded > 0)
                {
                    // 部分成功仍视为可继续；前端看 message
                    response.Success = true;
                }

                response.Message = MateAnnotationRestorer.FormatSummary(restoreSummary)
                    .Replace("\r\n", "；")
                    .Replace("\n", "；");
                if (restoreSummary.Succeeded == 0 && restoreSummary.Attempted > 0)
                {
                    response.Success = false;
                }

                response.AssemblyPath = asmPath;
                string restoreKw = (request?.Keyword ?? request?.PartName ?? string.Empty).Trim();
                if (response.Success && restoreKw.Length > 0)
                {
                    AttachMateFaceVisual(response, swApp, model, restoreKw, "restore_mate");
                }

                return response;
            }
            finally
            {
                CommandCancelManager.DisarmCancelListening();
            }
        }

        private BridgeResponse ListAssemblyMatesBridge(BridgeRequest request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(asmHint) && File.Exists(asmHint))
            {
                BridgeResponse openResp = OpenDocumentBridgeCore(asmHint);
                if (!openResp.Success)
                {
                    return openResp;
                }
            }

            if (swApp.ActiveDoc is not ModelDoc2 model
                || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请先打开已保存的装配体");
            }

            string asmPath = model.GetPathName()?.Trim() ?? string.Empty;
            List<AssemblyMateDetail> allDetails = GetSelectedAssemblyInfo.ListAllMateDetails(model);
            var rows = allDetails.Select(ToBridgeAssemblyMateRow).ToList();

            int takeLatest = request?.Limit is int lim && lim > 0 ? Math.Min(lim, 20) : 3;
            AssemblyMateRecord? latest = GetSelectedAssemblyInfo.CollectLatestInserted(
                model,
                takeLatest,
                out string? latestErr);
            var latestGroups = new List<BridgeLatestInsertedMateGroupRow>();
            if (latest?.Selections != null)
            {
                foreach (SelectionMateGroup group in latest.Selections)
                {
                    latestGroups.Add(new BridgeLatestInsertedMateGroupRow
                    {
                        ComponentName = group.SelectionName ?? "",
                        ComponentPath = group.SelectionPath ?? "",
                        DocumentType = group.DocumentType ?? "",
                        ComponentId = group.ComponentId,
                        ComponentsInScope = group.ComponentsInScope,
                        Mates = (group.Mates ?? new List<AssemblyMateDetail>())
                            .Select(ToBridgeAssemblyMateRow)
                            .ToList()
                    });
                }
            }

            bool latestOnly = request?.LatestInserted == true;
            List<BridgeAssemblyMateRow> responseRows = rows;
            if (latestOnly)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                responseRows = new List<BridgeAssemblyMateRow>();
                foreach (BridgeLatestInsertedMateGroupRow group in latestGroups)
                {
                    foreach (BridgeAssemblyMateRow mate in group.Mates)
                    {
                        if (seen.Add(mate.MateName))
                        {
                            responseRows.Add(mate);
                        }
                    }
                }
            }

            int parallelCount = responseRows.Count(r =>
                r.MateType.IndexOf("PARALLEL", StringComparison.OrdinalIgnoreCase) >= 0
                || r.MateName.IndexOf("平行", StringComparison.OrdinalIgnoreCase) >= 0);

            string latestSummary = latestGroups.Count == 0
                ? (string.IsNullOrWhiteSpace(latestErr) ? "未识别最近插入零件" : latestErr)
                : string.Join("；", latestGroups.Select(g =>
                    $"{g.ComponentName}（ID {g.ComponentId}，配合 {g.Mates.Count} 个）"));

            string message = latestOnly
                ? $"最近插入 {latestGroups.Count} 个顶层件相关配合 {responseRows.Count} 个：{latestSummary}"
                : $"装配体配合 {rows.Count} 个（其中平行相关 {parallelCount} 个）；最近插入：{latestSummary}";

            List<string> selectNames = ResolveMateNamesFromRequest(request);
            if (selectNames.Count > 0)
            {
                var selected = new List<string>();
                var selectErrors = new List<string>();
                foreach (string name in selectNames)
                {
                    if (MateAnnotationRestorer.TrySelectMateByName(model, name, out string? selErr))
                    {
                        selected.Add(name);
                    }
                    else if (!string.IsNullOrWhiteSpace(selErr))
                    {
                        selectErrors.Add(selErr);
                    }
                }

                if (selected.Count > 0)
                {
                    message += $"；已选中：{string.Join("、", selected)}";
                }

                if (selectErrors.Count > 0)
                {
                    message += $"；选中失败：{string.Join("；", selectErrors)}";
                }
            }

            return new BridgeResponse
            {
                Success = true,
                Message = message,
                AssemblyPath = asmPath,
                AssemblyMateRows = responseRows,
                LatestInsertedMateGroups = latestGroups
            };
        }

        private static BridgeAssemblyMateRow ToBridgeAssemblyMateRow(AssemblyMateDetail d)
        {
            return new BridgeAssemblyMateRow
            {
                MateName = d.Name ?? "",
                MateType = d.MateType ?? "",
                Alignment = d.Alignment ?? "",
                Suppressed = d.Suppressed,
                Flipped = d.Flipped,
                ErrorCode = d.ErrorCode,
                IsError = d.ErrorCode != 0,
                MateValue = d.MateValue,
                MateValueUnit = string.IsNullOrWhiteSpace(d.MateValueUnit) ? null : d.MateValueUnit,
                ComponentNames = d.RelatedComponents ?? new List<string>(),
                Entities = (d.Entities ?? new List<MateEntityInfo>())
                    .Select(e => new BridgeMateEntityBriefRow
                    {
                        ComponentName = e.ComponentName ?? "",
                        ComponentPath = e.ComponentPath ?? "",
                        EntityType = e.EntityType ?? ""
                    })
                    .ToList()
            };
        }

        /// <summary>
        /// 从 %AppData%\SolidWorksAddinStudy\assembly_mate_annotations.json 删除配合标注，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse DeleteMateAnnotationsBridge(BridgeRequest request)
        {
            List<string> mateNames = ResolveMateNamesFromRequest(request);
            if (mateNames.Count == 0)
            {
                return BridgeResponse.Fail("mateNames 不能为空");
            }

            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = null;
            }

            if (!MateAnnotationPublisher.TryDeleteMates(templateId, mateNames, out int removed, out string? error))
            {
                return BridgeResponse.Fail(error ?? "删除配合标注失败");
            }

            if (MateAnnotationPublisher.TryReadSelected(out AssemblyMateAnnotationSnapshot snapshot))
            {
                BridgeResponse response = BuildMateAnnotationBridgeResponse(snapshot);
                response.Message = $"已删除 {removed} 个配合";
                return response;
            }

            return BridgeResponse.Ok($"已删除 {removed} 个配合");
        }

        private static BridgeResponse ListMateAnnotationTemplatesBridge()
        {
            List<MateAnnotationTemplateSummary> templates = MateAnnotationPublisher.ListTemplateSummaries();
            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                SelectedTemplateId = MateAnnotationPublisher.GetSelectedTemplateId(),
                MateTemplateRows = templates
                    .Select(t => new BridgeMateTemplateRow
                    {
                        Id = t.Id ?? "",
                        TemplateName = t.TemplateName ?? "",
                        AssemblyPath = t.AssemblyPath ?? "",
                        AssemblyName = t.AssemblyName ?? "",
                        UpdatedAt = t.UpdatedAt,
                        MateCount = t.MateCount
                    })
                    .ToList()
            };
        }

        private static BridgeResponse SelectMateAnnotationTemplateBridge(BridgeRequest request)
        {
            string templateId = request?.TemplateId?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return BridgeResponse.Fail("templateId 不能为空");
            }

            if (!MateAnnotationPublisher.TrySelectTemplate(templateId, out string? error))
            {
                return BridgeResponse.Fail(error ?? "选择模板失败");
            }

            if (!MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "已选择模板",
                    SelectedTemplateId = templateId
                };
            }

            BridgeResponse response = BuildMateAnnotationBridgeResponse(snapshot);
            response.Message = "已选择模板";
            return response;
        }

        private static BridgeResponse RenameMateAnnotationTemplateBridge(BridgeRequest request)
        {
            string templateId = request?.TemplateId?.Trim() ?? "";
            string templateName = request?.TemplateName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return BridgeResponse.Fail("templateId 不能为空");
            }

            if (!MateAnnotationPublisher.TryRenameTemplate(templateId, templateName, out string? error))
            {
                return BridgeResponse.Fail(error ?? "重命名模板失败");
            }

            if (MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot))
            {
                BridgeResponse response = BuildMateAnnotationBridgeResponse(snapshot);
                response.Message = "已重命名模板";
                return response;
            }

            return BridgeResponse.Ok("已重命名模板");
        }

        private static BridgeResponse CreateMateAnnotationTemplateBridge(BridgeRequest request)
        {
            string templateName = request?.TemplateName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateName))
            {
                return BridgeResponse.Fail("templateName 不能为空");
            }

            if (!MateAnnotationPublisher.TryCreateTemplate(templateName, out string templateId, out string? error))
            {
                return BridgeResponse.Fail(error ?? "新建模板失败");
            }

            return new BridgeResponse
            {
                Success = true,
                Message = "已新建模板",
                TemplateId = templateId,
                TemplateName = templateName,
                SelectedTemplateId = templateId,
                MateTemplateRows = MateAnnotationPublisher.ListTemplateSummaries()
                    .Select(t => new BridgeMateTemplateRow
                    {
                        Id = t.Id ?? "",
                        TemplateName = t.TemplateName ?? "",
                        AssemblyPath = t.AssemblyPath ?? "",
                        AssemblyName = t.AssemblyName ?? "",
                        UpdatedAt = t.UpdatedAt,
                        MateCount = t.MateCount
                    })
                    .ToList()
            };
        }

        private static BridgeResponse DeleteMateAnnotationTemplateBridge(BridgeRequest request)
        {
            string templateId = request?.TemplateId?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return BridgeResponse.Fail("templateId 不能为空");
            }

            if (!MateAnnotationPublisher.TryDeleteTemplate(templateId, out string? error))
            {
                return BridgeResponse.Fail(error ?? "删除模板失败");
            }

            List<MateAnnotationTemplateSummary> templates = MateAnnotationPublisher.ListTemplateSummaries();
            var response = new BridgeResponse
            {
                Success = true,
                Message = "已删除模板",
                SelectedTemplateId = MateAnnotationPublisher.GetSelectedTemplateId(),
                MateTemplateRows = templates
                    .Select(t => new BridgeMateTemplateRow
                    {
                        Id = t.Id ?? "",
                        TemplateName = t.TemplateName ?? "",
                        AssemblyPath = t.AssemblyPath ?? "",
                        AssemblyName = t.AssemblyName ?? "",
                        UpdatedAt = t.UpdatedAt,
                        MateCount = t.MateCount
                    })
                    .ToList()
            };

            if (MateAnnotationPublisher.TryReadSelected(out AssemblyMateAnnotationSnapshot snapshot))
            {
                BridgeResponse detail = BuildMateAnnotationBridgeResponse(snapshot);
                response.RegisteredMateRows = detail.RegisteredMateRows;
                response.AssemblyPath = detail.AssemblyPath;
                response.MateAnnotationSnapshotUpdatedAt = detail.MateAnnotationSnapshotUpdatedAt;
                response.TemplateId = detail.TemplateId;
                response.TemplateName = detail.TemplateName;
            }

            return response;
        }

        private static BridgeResponse ListTopologyPartCategoriesBridge()
        {
            List<TopologyPartCategorySummary> summaries = TopologyPartRegistrationService.ListPartCategorySummaries();
            List<string> categories = summaries.Select(s => s.CategoryName).ToList();
            var rows = summaries.Select(ToBridgeTopologyPartCategoryRow).ToList();
            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                TopologyPartCategoryTypes = categories,
                TopologyPartCategorySummaries = rows
            };
        }

        private static BridgeResponse ListTopologyRegisteredPartsBridge()
        {
            List<TopologyRegisteredPartSummary> parts = TopologyPartRegistrationService.ListRegisteredParts();
            var rows = parts
                .Select(p => new BridgeTopologyRegisteredPartRow
                {
                    PartName = p.PartName ?? "",
                    FilePath = p.FilePath ?? "",
                    FunctionalComponentType = p.FunctionalComponentType ?? "",
                    BaseProfileType = p.BaseProfileType ?? ""
                })
                .ToList();
            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                TopologyRegisteredParts = rows
            };
        }

        private static BridgeTopologyPartCategoryRow ToBridgeTopologyPartCategoryRow(TopologyPartCategorySummary summary)
        {
            string? base64 = null;
            if (summary.ThumbnailPng != null && summary.ThumbnailPng.Length > 0)
            {
                base64 = Convert.ToBase64String(summary.ThumbnailPng);
            }

            return new BridgeTopologyPartCategoryRow
            {
                CategoryName = summary.CategoryName,
                SamplePartName = summary.SamplePartName,
                BaseProfile = summary.BaseProfile ?? "",
                ThumbnailBase64 = base64
            };
        }

        private static BridgeResponse ListMateTemplatePartTopologyBridge(BridgeRequest request)
        {
            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = MateAnnotationPublisher.GetSelectedTemplateId();
            }

            if (string.IsNullOrWhiteSpace(templateId))
            {
                return BridgeResponse.Fail("templateId 不能为空");
            }

            if (!MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot))
            {
                return BridgeResponse.Fail("未找到配合模板");
            }

            List<BridgeTopologyPartRow> rows = BuildTemplatePartTopologyRows(snapshot);
            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                TemplateId = templateId,
                TopologyPartRows = rows
            };
        }

        private static BridgeResponse LookupPartTopologyBridge(BridgeRequest request)
        {
            string partPath = ResolvePartPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return BridgeResponse.Fail("partPath 不能为空");
            }

            if (!TopologyPartRegistrationService.TryLookupPart(partPath, out PartTopologyRegistrationResult lookup))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "未在拓扑库",
                    TopologyPartRows = new List<BridgeTopologyPartRow>
                    {
                        new BridgeTopologyPartRow
                        {
                            ComponentPath = partPath,
                            TopologyPartRegistered = false
                        }
                    }
                };
            }

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                TopologyPartRows = new List<BridgeTopologyPartRow>
                {
                    new BridgeTopologyPartRow
                    {
                        ComponentPath = lookup.PartPath,
                        ComponentName = lookup.PartName,
                        PartCategoryType = lookup.PartCategoryType ?? "",
                        TopologyPartRegistered = true,
                        TopologyRegistered = true
                    }
                }
            };
        }

        private BridgeResponse SamplePartFacePointCloudBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string documentPath = ResolvePartDocumentPathFromRequest(request);
            if (!PartFaceAnnotationService.TrySampleCurrentPart(
                    app,
                    documentPath,
                    out PartFaceSampleResult sampled,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "采样零件面点云失败");
            }

            return new BridgeResponse
            {
                Success = true,
                Message =
                    $"{sampled.PartName}：{sampled.Faces.Count} 个面，已标注 {sampled.LabeledCount}，拓扑召回 {sampled.PredictedCount}",
                ResolvedPartPath = sampled.PartPath,
                ResolvedPartName = sampled.PartName,
                PartFaceCloudRows = sampled.Faces.Select(ToBridgePartFaceCloudRow).ToList(),
                PartFaceLabelVocabulary = sampled.LabelVocabulary,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(sampled.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(sampled.LabeledParts)
            };
        }

        private BridgeResponse LabelPartFaceBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (request == null || !request.FaceIndex.HasValue)
            {
                return BridgeResponse.Fail("faceIndex 不能为空");
            }

            string faceLabel = (request.FaceLabel ?? request.Argument ?? string.Empty).Trim();
            string documentPath = ResolvePartDocumentPathFromRequest(request);
            string bodyName = (request.BodyName ?? string.Empty).Trim();
            if (!PartFaceAnnotationService.TryLabelFace(
                    app,
                    documentPath,
                    bodyName,
                    request.FaceIndex.Value,
                    faceLabel,
                    out PartFaceCloudRow? labeled,
                    out string? error)
                || labeled == null)
            {
                return BridgeResponse.Fail(error ?? "标注面失败");
            }

            if (!PartFaceAnnotationService.TryGetLabelCatalog(out PartFaceLabelCatalog afterLabel, out _))
            {
                afterLabel = new PartFaceLabelCatalog();
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已标注 {labeled.BodyName} 面 {labeled.FaceIndex} 为「{labeled.FaceLabel}」",
                ResolvedPartPath = labeled.PartPath,
                ResolvedPartName = labeled.PartName,
                PartFaceCloudRows = new List<BridgePartFaceCloudRow> { ToBridgePartFaceCloudRow(labeled) },
                PartFaceLabelVocabulary = afterLabel.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(afterLabel.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(afterLabel.LabeledParts)
            };
        }

        private BridgeResponse ClearPartFaceLabelBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (request == null || !request.FaceIndex.HasValue)
            {
                return BridgeResponse.Fail("faceIndex 不能为空");
            }

            string documentPath = ResolvePartDocumentPathFromRequest(request);
            string bodyName = (request.BodyName ?? string.Empty).Trim();
            if (!PartFaceAnnotationService.TryClearFaceLabel(
                    app,
                    documentPath,
                    bodyName,
                    request.FaceIndex.Value,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "清除面标注失败");
            }

            if (!PartFaceAnnotationService.TryGetLabelCatalog(out PartFaceLabelCatalog afterClear, out _))
            {
                afterClear = new PartFaceLabelCatalog();
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已清除面 {request.FaceIndex.Value} 的名称标注",
                PartFaceLabelVocabulary = afterClear.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(afterClear.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(afterClear.LabeledParts)
            };
        }

        private static BridgeResponse ListPartFaceLabelCatalogBridge()
        {
            if (!PartFaceAnnotationService.TryGetLabelCatalog(out PartFaceLabelCatalog catalog, out string? error))
            {
                return BridgeResponse.Fail(error ?? "读取面名称类别失败");
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"{catalog.Categories.Count} 个面名称类别，{catalog.LabeledParts.Count} 个已标注零件",
                PartFaceLabelVocabulary = catalog.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
            };
        }

        private static BridgeResponse SetPartFaceCategoryToleranceBridge(BridgeRequest? request)
        {
            string name = (request?.FaceLabel ?? request?.Argument ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return BridgeResponse.Fail("faceLabel 不能为空");
            }

            if (!TryResolveFaceCategoryTolerance(request, out double? upper, out double? lower, out string? parseError))
            {
                return BridgeResponse.Fail(parseError ?? "公差无法解析");
            }

            if (!PartFaceAnnotationService.TrySetFaceNameCategoryTolerance(
                    name,
                    upper,
                    lower,
                    out PartFaceLabelCatalog catalog,
                    out string? error))
            {
                return new BridgeResponse
                {
                    Success = false,
                    Message = error ?? "设置类别公差失败",
                    PartFaceLabelVocabulary = catalog.Categories,
                    PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                    PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
                };
            }

            string shown = FaceCategoryTolerance.HasLimits(upper, lower)
                ? FaceCategoryTolerance.Format(upper, lower)
                : "（无）";
            return new BridgeResponse
            {
                Success = true,
                Message = $"已设置「{name}」公差为 {shown}",
                PartFaceLabelVocabulary = catalog.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
            };
        }

        static bool TryResolveFaceCategoryTolerance(
            BridgeRequest? request,
            out double? upper,
            out double? lower,
            out string? errorMessage)
        {
            upper = request?.UpperDev;
            lower = request?.LowerDev;
            errorMessage = null;
            if (upper.HasValue || lower.HasValue)
            {
                return true;
            }

            string text = (request?.ToleranceText ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            if (FaceCategoryTolerance.TryParse(text, out upper, out lower))
            {
                return true;
            }

            errorMessage = "公差请填上偏差、下偏差（mm），例如 +0.05 与 -0.05";
            return false;
        }

        private static BridgeResponse AddPartFaceLabelCategoryBridge(BridgeRequest? request)
        {
            string name = (request?.FaceLabel ?? request?.Argument ?? string.Empty).Trim();
            if (!PartFaceAnnotationService.TryAddFaceNameCategory(name, out PartFaceLabelCatalog catalog, out string? error))
            {
                return new BridgeResponse
                {
                    Success = false,
                    Message = error ?? "增加面名称类别失败",
                    PartFaceLabelVocabulary = catalog.Categories,
                    PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                    PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
                };
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已增加面名称类别「{name}」",
                PartFaceLabelVocabulary = catalog.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
            };
        }

        private static BridgeResponse DeletePartFaceLabelCategoryBridge(BridgeRequest? request)
        {
            string name = (request?.FaceLabel ?? request?.Argument ?? string.Empty).Trim();
            if (!PartFaceAnnotationService.TryDeleteFaceNameCategory(
                    name,
                    out PartFaceLabelCatalog catalog,
                    out int deleted,
                    out string? error))
            {
                return new BridgeResponse
                {
                    Success = false,
                    Message = error ?? "删除面名称类别失败",
                    PartFaceLabelVocabulary = catalog.Categories,
                    PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                    PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
                };
            }

            return new BridgeResponse
            {
                Success = true,
                Message = deleted > 0
                    ? $"已删除类别「{name}」，并清除 {deleted} 条面标注"
                    : $"已删除类别「{name}」",
                PartFaceLabelVocabulary = catalog.Categories,
                PartFaceCategoryRows = ToBridgePartFaceCategoryRows(catalog.CategoryRows),
                PartFaceLabeledParts = ToBridgePartFaceLabeledParts(catalog.LabeledParts)
            };
        }

        private static List<BridgePartFaceCategoryRow> ToBridgePartFaceCategoryRows(
            IEnumerable<TopologyFaceNameCategoryRow>? rows)
        {
            return (rows ?? Array.Empty<TopologyFaceNameCategoryRow>())
                .Select(r => new BridgePartFaceCategoryRow
                {
                    Name = r.Name ?? "",
                    ToleranceUpper = r.ToleranceUpper,
                    ToleranceLower = r.ToleranceLower,
                    ToleranceText = r.ToleranceText ?? ""
                })
                .ToList();
        }

        private static List<BridgePartFaceLabeledPartRow> ToBridgePartFaceLabeledParts(
            IEnumerable<TopologyFaceLabeledPartSummary>? rows)
        {
            return (rows ?? Array.Empty<TopologyFaceLabeledPartSummary>())
                .Select(p => new BridgePartFaceLabeledPartRow
                {
                    PartName = p.PartName ?? "",
                    FilePath = p.FilePath ?? "",
                    LabeledCount = p.LabeledCount
                })
                .ToList();
        }

        private static BridgePartFaceCloudRow ToBridgePartFaceCloudRow(PartFaceCloudRow row)
        {
            return new BridgePartFaceCloudRow
            {
                PartName = row.PartName ?? "",
                PartPath = row.PartPath ?? "",
                BodyName = row.BodyName ?? "",
                BodyFullName = row.BodyFullName ?? "",
                FaceIndex = row.FaceIndex,
                FaceType = row.FaceType ?? "",
                AreaMm2 = row.AreaMm2,
                Points = row.Points ?? new List<double[]>(),
                PointCount = row.Points?.Count ?? 0,
                Loops = (row.Loops ?? new List<PartFaceLoopRow>())
                    .Where(l => l.Points != null && l.Points.Count >= 2)
                    .Select(l => new BridgePartFaceLoopRow
                    {
                        IsOuter = l.IsOuter,
                        Points = l.Points
                    })
                    .ToList(),
                MeshVertices = row.MeshVertices != null && row.MeshVertices.Count > 0 ? row.MeshVertices : null,
                MeshIndices = row.MeshIndices != null && row.MeshIndices.Count >= 3 ? row.MeshIndices : null,
                FaceLabel = row.FaceLabel ?? "",
                PredictedFaceLabel = string.IsNullOrWhiteSpace(row.PredictedFaceLabel) ? null : row.PredictedFaceLabel,
                PredictedSimilarity = row.PredictedSimilarity > 0 ? row.PredictedSimilarity : null,
                PredictedFromPartName = string.IsNullOrWhiteSpace(row.PredictedFromPartName) ? null : row.PredictedFromPartName
            };
        }

        private BridgeResponse RegisterPartToTopologyBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string partPath = ResolvePartPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return BridgeResponse.Fail("partPath 不能为空");
            }

            string? category = request?.PartCategoryType?.Trim();
            if (string.IsNullOrWhiteSpace(category))
            {
                category = null;
            }

            string? baseProfile = request?.BaseProfileType?.Trim();
            if (string.IsNullOrWhiteSpace(baseProfile))
            {
                baseProfile = null;
            }

            if (!TopologyPartRegistrationService.TryRegisterPartByPath(
                    app,
                    partPath,
                    category,
                    baseProfile,
                    "配合模板页注册",
                    out PartTopologyRegistrationResult reg,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "注册拓扑失败");
            }

            MaybeUpdateTemplateBinding(request, reg);

            return new BridgeResponse
            {
                Success = true,
                Message = reg.Message,
                TopologyPartRows = new List<BridgeTopologyPartRow>
                {
                    ToBridgeTopologyPartRow(reg)
                }
            };
        }

        private BridgeResponse BindPartCategoryBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string partPath = ResolvePartPathFromRequest(request);
            string category = request?.PartCategoryType?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return BridgeResponse.Fail("partPath 不能为空");
            }

            if (string.IsNullOrWhiteSpace(category))
            {
                return BridgeResponse.Fail("partCategoryType 不能为空");
            }

            string? baseProfile = request?.BaseProfileType?.Trim();
            if (string.IsNullOrWhiteSpace(baseProfile))
            {
                baseProfile = null;
            }

            if (!TopologyPartRegistrationService.TryRegisterPartByPath(
                    app,
                    partPath,
                    category,
                    baseProfile,
                    "配合模板页绑定功能构件",
                    out PartTopologyRegistrationResult reg,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "绑定零件类别失败");
            }

            MaybeUpdateTemplateBinding(request, reg);

            if (MateAnnotationPublisher.TryReadById(
                    request?.TemplateId?.Trim() ?? MateAnnotationPublisher.GetSelectedTemplateId() ?? "",
                    out AssemblyMateAnnotationSnapshot snapshot))
            {
                BridgeResponse detail = BuildMateAnnotationBridgeResponse(snapshot);
                detail.Message = reg.Message;
                detail.TopologyPartRows = new List<BridgeTopologyPartRow> { ToBridgeTopologyPartRow(reg) };
                return detail;
            }

            return new BridgeResponse
            {
                Success = true,
                Message = reg.Message,
                TopologyPartRows = new List<BridgeTopologyPartRow> { ToBridgeTopologyPartRow(reg) }
            };
        }

        private BridgeResponse RegisterMateTemplatePartsToTopologyBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = MateAnnotationPublisher.GetSelectedTemplateId();
            }

            if (string.IsNullOrWhiteSpace(templateId))
            {
                return BridgeResponse.Fail("templateId 不能为空");
            }

            List<string> paths = MateAnnotationPublisher.CollectUniqueComponentPaths(templateId);
            if (paths.Count == 0)
            {
                return BridgeResponse.Fail("当前模板没有可注册的零件路径");
            }

            var rows = new List<BridgeTopologyPartRow>();
            int okCount = 0;
            foreach (string path in paths)
            {
                if (!TopologyPartRegistrationService.TryRegisterPartByPath(
                        app,
                        path,
                        null,
                        "配合模板页批量注册",
                        out PartTopologyRegistrationResult reg,
                        out string? error))
                {
                    rows.Add(new BridgeTopologyPartRow
                    {
                        ComponentPath = path,
                        PartCategoryType = "",
                        TopologyPartRegistered = false
                    });
                    continue;
                }

                MateAnnotationPublisher.TryUpdateTemplatePartBinding(
                    templateId,
                    path,
                    reg.PartCategoryType,
                    true,
                    reg.BboxLengthMm,
                    reg.BboxWidthMm,
                    reg.BboxHeightMm,
                    out _,
                    out _);
                rows.Add(ToBridgeTopologyPartRow(reg));
                okCount++;
            }

            BridgeResponse response = MateAnnotationPublisher.TryReadById(templateId, out AssemblyMateAnnotationSnapshot snapshot)
                ? BuildMateAnnotationBridgeResponse(snapshot)
                : new BridgeResponse { Success = true };
            response.Message = $"已注册 {okCount}/{paths.Count} 个零件到拓扑库";
            response.TopologyPartRows = rows;
            return response;
        }

        private static BridgeResponse ExportTopologyTrainingDatasetBridge()
        {
            try
            {
                TopologyLabeler.Initialize();
                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
                    return BridgeResponse.Fail("拓扑数据库未初始化");
                }

                string json = db.ExportLabeledPartsTrainingJson();
                string exportDir = Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "SolidWorksAddinStudy");
                Directory.CreateDirectory(exportDir);
                string exportPath = Path.Combine(exportDir, "topology_training_export.json");
                File.WriteAllText(exportPath, json, Encoding.UTF8);

                return new BridgeResponse
                {
                    Success = true,
                    Message = $"已导出 {exportPath}",
                    TopologyTrainingExportPath = exportPath
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"导出训练集失败：{ex.Message}");
            }
        }

        private static string ResolvePartPathFromRequest(BridgeRequest? request)
        {
            string partPath = request?.PartPath?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(partPath))
            {
                partPath = request?.AssemblyPath?.Trim() ?? "";
            }

            return partPath;
        }

        private static void MaybeUpdateTemplateBinding(BridgeRequest? request, PartTopologyRegistrationResult reg)
        {
            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = MateAnnotationPublisher.GetSelectedTemplateId();
            }

            if (string.IsNullOrWhiteSpace(templateId) || string.IsNullOrWhiteSpace(reg.PartPath))
            {
                return;
            }

            MateAnnotationPublisher.TryUpdateTemplatePartBinding(
                templateId,
                reg.PartPath,
                reg.PartCategoryType,
                true,
                reg.BboxLengthMm,
                reg.BboxWidthMm,
                reg.BboxHeightMm,
                out _,
                out _);
        }

        private static BridgeTopologyPartRow ToBridgeTopologyPartRow(PartTopologyRegistrationResult reg)
        {
            return new BridgeTopologyPartRow
            {
                ComponentPath = reg.PartPath,
                ComponentName = reg.PartName,
                PartCategoryType = reg.PartCategoryType ?? reg.FunctionalComponentType ?? "",
                BaseProfileType = reg.BaseProfileType ?? "",
                TopologyRegistered = true,
                TopologyPartRegistered = true,
                BboxLengthMm = reg.BboxLengthMm,
                BboxWidthMm = reg.BboxWidthMm,
                BboxHeightMm = reg.BboxHeightMm
            };
        }

        private static List<BridgeTopologyPartRow> BuildTemplatePartTopologyRows(AssemblyMateAnnotationSnapshot snapshot)
        {
            var map = new Dictionary<string, BridgeTopologyPartRow>(StringComparer.OrdinalIgnoreCase);
            foreach (RegisteredMateRecord mate in snapshot.Mates ?? new List<RegisteredMateRecord>())
            {
                foreach (MateEntityGeometryRecord ent in mate.Entities ?? new List<MateEntityGeometryRecord>())
                {
                    string path = ent.ComponentPath?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    if (!map.TryGetValue(path, out BridgeTopologyPartRow? row))
                    {
                        row = new BridgeTopologyPartRow
                        {
                            ComponentPath = path,
                            ComponentName = ent.ComponentName ?? Path.GetFileNameWithoutExtension(path)
                        };
                        map[path] = row;
                    }

                    if (!string.IsNullOrWhiteSpace(ent.PartCategoryType))
                    {
                        row.PartCategoryType = ent.PartCategoryType;
                    }

                    if (ent.TopologyRegistered)
                    {
                        row.TopologyRegistered = true;
                    }

                    if (ent.BboxLengthMm > 0)
                    {
                        row.BboxLengthMm = ent.BboxLengthMm;
                        row.BboxWidthMm = ent.BboxWidthMm;
                        row.BboxHeightMm = ent.BboxHeightMm;
                    }
                }
            }

            foreach (BridgeTopologyPartRow row in map.Values)
            {
                if (TopologyPartRegistrationService.TryLookupPart(row.ComponentPath, out PartTopologyRegistrationResult lookup))
                {
                    row.TopologyPartRegistered = true;
                    if (string.IsNullOrWhiteSpace(row.PartCategoryType))
                    {
                        row.PartCategoryType = lookup.PartCategoryType ?? "";
                    }

                    if (string.IsNullOrWhiteSpace(row.BaseProfileType))
                    {
                        row.BaseProfileType = lookup.BaseProfileType ?? "";
                    }
                }
            }

            return map.Values.OrderBy(r => r.ComponentName).ToList();
        }

        private static List<string> ResolveMateNamesFromRequest(BridgeRequest request)
        {
            var names = new List<string>();
            if (request.MateNames != null)
            {
                foreach (string name in request.MateNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name.Trim());
                    }
                }
            }

            if (names.Count == 0 && request.Arguments != null)
            {
                if (request.Arguments["mateNames"] is JArray arr)
                {
                    foreach (JToken token in arr)
                    {
                        string? s = token?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(s))
                        {
                            names.Add(s);
                        }
                    }
                }
            }

            return names;
        }

        /// <summary>点云采样互斥：同一时刻只允许一个采样请求执行，其余立即返回。</summary>
        private static volatile bool _pointCloudSamplingInProgress;

        /// <summary>重置点云采样互斥锁（用于卡住时手动重置）。</summary>
        private static BridgeResponse ResetPointCloudSamplingLockBridge()
        {
            _pointCloudSamplingInProgress = false;
            return BridgeResponse.Ok("点云采样锁已重置");
        }

        private static BridgeResponse SampleAssemblyMatePointCloudPreviewBridge(BridgeRequest? request = null)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            ModelDoc2? doc = app.ActiveDoc as ModelDoc2;
            if (doc == null)
            {
                return BridgeResponse.Fail("没有打开的活动文档");
            }

            if (doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请在装配体窗口中刷新点云预览");
            }

            string asmPath = doc.GetPathName()?.Trim() ?? string.Empty;
            var prepSw = Stopwatch.StartNew();
            AssemblyMateAnnotationSnapshot snapshot = new AssemblyMateAnnotationSnapshot();
            string? templateId = request?.TemplateId?.Trim();
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                MateAnnotationPublisher.TryReadById(templateId, out snapshot);
            }
            else if (!string.IsNullOrEmpty(asmPath))
            {
                MateAnnotationPublisher.TryReadForAssembly(asmPath, out snapshot);
            }

            if (snapshot.Mates == null || snapshot.Mates.Count == 0)
            {
                MateAnnotationPublisher.TryReadSelected(out snapshot);
            }

            MateAnnotationTopologyPart.EnrichSnapshotFromTopologyDb(snapshot);

            AssemblyPointCloudSampler.CollectAnnotatedComponentKeys(
                snapshot,
                out HashSet<string> mateMatchedPaths,
                out HashSet<string> mateMatchedNames);
            prepSw.Stop();
            // 预览高亮用模板路径/名称即可。CollectMateTemplateMatchedComponentKeys 会按恢复配合
            // 再解析每个实体（建图/采面），和后面的点云预览重复，大装配体可占一两分钟。

            // Debug: 收集匹配集合信息
            var allDebugLines = new List<string>
            {
                $"[Match] 标注模板零件数: {mateMatchedPaths.Count}, 标注模板名称数: {mateMatchedNames.Count}",
                $"[Timing] 读模板/拓扑 {prepSw.ElapsedMilliseconds}ms"
            };
            if (mateMatchedPaths.Count <= 10)
            {
                foreach (var p in mateMatchedPaths)
                    allDebugLines.Add($"[Match] 模板路径: {p}");
            }
            if (mateMatchedNames.Count <= 10)
            {
                foreach (var n in mateMatchedNames)
                    allDebugLines.Add($"[Match] 模板名称: {n}");
            }

            List<AssemblyComponentPointCloud> clouds = AssemblyPointCloudSampler.SampleActiveAssembly(
                app,
                doc,
                mateMatchedPaths,
                mateMatchedNames,
                out string? sampleError);

            // Debug: 统计并打印每个零件的状态（无论 clouds 是否为空都打印）
            int unregisteredCount = 0;
            int registeredOnlyCount = 0;
            int annotatedCount = 0;
            foreach (var c in clouds)
            {
                string status = c.IsAnnotated ? "标注" : (c.TopologyRegistered ? "已注册" : "未注册");
                allDebugLines.Add($"[PointCloud] {c.ComponentName}: {status}, 点数={c.Points?.Count ?? 0}");
                if (!c.IsAnnotated && !c.TopologyRegistered) unregisteredCount++;
                else if (!c.IsAnnotated && c.TopologyRegistered) registeredOnlyCount++;
                else if (c.IsAnnotated) annotatedCount++;
            }
            string summary = $"[PointCloud] 汇总: 共{clouds.Count}个零件, 标注={annotatedCount}, 已注册={registeredOnlyCount}, 未注册={unregisteredCount}";
            allDebugLines.Add(summary);
            Console.WriteLine(summary); // 同时打印到插件控制台

            // 写入调试文件（无论是否为空都写）
            try
            {
                string logPath = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "SolidWorksAddinStudy", "point_cloud_debug.txt");
                System.IO.File.WriteAllLines(logPath, allDebugLines);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to write point cloud debug log: {ex.Message}");
            }

            if (clouds.Count == 0)
            {
                return BridgeResponse.Fail(sampleError ?? "未能采样装配体点云");
            }

            List<BridgeAssemblyComponentPointCloudRow> rows = clouds
                .Select(c =>
                {
                    List<double[]> pts = c.Points ?? new List<double[]>();
                    return new BridgeAssemblyComponentPointCloudRow
                    {
                        ComponentName = c.ComponentName ?? "",
                        ComponentPath = c.ComponentPath ?? "",
                        Points = request?.SummaryOnly == true ? new List<double[]>() : pts,
                        PointCount = pts.Count,
                        IsAnnotated = c.IsAnnotated,
                        TopologyRegistered = c.TopologyRegistered,
                        PartCategoryType = c.FunctionalComponentType ?? "",
                        PartBBoxMin = c.PartBBoxMin?.ToList(),
                        PartBBoxMax = c.PartBBoxMax?.ToList(),
                        AssemblyBBoxMin = c.AssemblyBBoxMin?.ToList(),
                        AssemblyBBoxMax = c.AssemblyBBoxMax?.ToList()
                    };
                })
                .ToList();

            int fullFace = rows.Count(r => r.PointCount > 8);
            int bboxOnly = rows.Count - fullFace;
            int nested = rows.Count(r => (r.ComponentName ?? "").IndexOf('/') >= 0);
            string cloudSummary =
                $"采样 {rows.Count} 零件（全量面={fullFace}，包围盒={bboxOnly}，嵌套={nested}），共 {rows.Sum(r => r.PointCount)} 点" +
                $"；耗时 准备{prepSw.ElapsedMilliseconds}ms {AssemblyPointCloudSampler.LastTimingText}";

            return new BridgeResponse
            {
                Success = true,
                Message = cloudSummary,
                AssemblyPath = asmPath,
                AssemblyComponentPointClouds = rows
            };
        }

        /// <summary>
        /// 仅读取 %AppData%\SolidWorksAddinStudy\bom_export_history_latest.json，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse ReadBomExportHistoryLatestBridge()
        {
            if (!BomExportHistoryPublisher.TryReadLatest(out BomExportHistoryFileDto dto))
            {
                return BridgeResponse.Fail("尚无 BOM 导出历史，请先在 SolidWorks 中执行导出 BOM 命令。");
            }

            List<BridgeBomExportHistoryEntry> rows = (dto.Entries ?? new List<BomExportHistoryEntryDto>())
                .Select(e => new BridgeBomExportHistoryEntry
                {
                    Id = e.Id ?? "",
                    ExportedAt = e.ExportedAt,
                    AssemblyPath = e.AssemblyPath ?? "",
                    ExportType = e.ExportType ?? "",
                    ExcelPath = e.ExcelPath ?? "",
                    Success = e.Success
                })
                .ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                BomExportHistoryEntries = rows,
                BomExportHistoryUpdatedAt = dto.UpdatedAt
            };
        }

        /// <summary>
        /// “自选下料”弹窗入口：复用 asm2bom 的钣金下料 / 方管 / 喷漆 BOM 规则，
        /// 仅在原始 BOM 行上额外叠加零件名白名单；方管导出会先把选中的焊接整体展开为其内部管件。
        /// </summary>
        private static BridgeResponse ExportSelectedMaterialBomBridge(BridgeRequest? request)
        {
            List<string> selectedNames = (request?.SelectedPartNames ?? new List<string>())
                .Select(asm2bom.NormalizeMaterialPrepPartName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (selectedNames.Count == 0)
            {
                return BridgeResponse.Fail("请至少选择一个零件。");
            }

            HashSet<string> kinds = (request?.BomKinds ?? new List<string>())
                .Select(kind => (kind ?? string.Empty).Trim().ToLowerInvariant())
                .Where(kind => kind == "sheet" || kind == "tube" || kind == "paint")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (kinds.Count == 0)
            {
                return BridgeResponse.Fail("请选择导出钣金下料 BOM、方管 BOM、喷漆 BOM，或组合导出。");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            // 活动窗口可能停在零件/工程图：优先按绑定/请求路径解析装配体
            string asmHint = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
            if (app.ActiveDoc is not ModelDoc2 activeModel
                || activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? asmHint;
            }
            ModelDoc2? resolved = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (resolved == null || resolved.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail(
                    string.IsNullOrEmpty(resolveErr) ? "请先在 SolidWorks 中打开已保存的装配体。" : resolveErr);
            }
            ModelDoc2 model = resolved;

            var completed = new List<string>();
            int expandedTubeCount = 0;
            try
            {
                if (kinds.Contains("sheet"))
                {
                    int sheetResult = asm2bom.run(
                        app,
                        model,
                        "钣金件下料",
                        selectedPartNames: selectedNames).GetAwaiter().GetResult();
                    if (sheetResult != 0)
                    {
                        return BridgeResponse.Fail("自选钣金下料 BOM 导出未完成，请查看插件输出窗口。");
                    }
                    completed.Add("钣金下料 BOM");
                }

                if (kinds.Contains("tube"))
                {
                    // 方管多在焊接整体内部：先把选中的装配体展开为其内部管件名，再并入白名单。
                    // 轻化组件 GetModelDoc2 为 null 会拿不到子装配体/类别，展开前先整体还原为完全解析。
                    asm2bom.RestoreLightweightComponentsBeforeBomExport(model);
                    var expandedTubes = asm2bom.ExpandTubePartNamesUnderSelectedAssemblies(model, selectedNames);
                    List<string> tubeNames = expandedTubes.Count > 0
                        ? selectedNames.Concat(expandedTubes).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                        : selectedNames;
                    expandedTubeCount = expandedTubes.Count;

                    int tubeResult = asm2bom.run(
                        app,
                        model,
                        "管件",
                        selectedPartNames: tubeNames).GetAwaiter().GetResult();
                    if (tubeResult != 0)
                    {
                        string prefix = completed.Count > 0 ? $"{string.Join("、", completed)}已完成；" : string.Empty;
                        return BridgeResponse.Fail(prefix + "自选方管 BOM 导出未完成，请查看插件输出窗口。");
                    }
                    completed.Add("方管 BOM");
                }

                if (kinds.Contains("paint"))
                {
                    // 喷漆 BOM 与零件 BOM 同粒度（焊接/喷漆装配体整件一行），白名单直接按行名筛选；写 _自选喷漆.xlsx，不登记整机工作流
                    int paintResult = asm2bom.run(
                        app,
                        model,
                        "喷漆单位零件BOM",
                        selectedPartNames: selectedNames).GetAwaiter().GetResult();
                    if (paintResult != 0)
                    {
                        string prefix = completed.Count > 0 ? $"{string.Join("、", completed)}已完成；" : string.Empty;
                        return BridgeResponse.Fail(prefix + "自选喷漆 BOM 导出未完成，请查看插件输出窗口。");
                    }
                    completed.Add("喷漆 BOM");
                }

                string message = $"已按选择的 {selectedNames.Count} 个零件导出{string.Join("、", completed)}。";
                if (expandedTubeCount > 0)
                {
                    message += $"（已从选中的焊接整体展开出 {expandedTubeCount} 个方管）";
                }
                return BridgeResponse.Ok(message);
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"自选下料导出失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 查 Type=4 板厚→扣除表（type4_deduction_table.json）；不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse LookupType4DeductionBridge(BridgeRequest? request)
        {
            if (!Type4BendTable.TryGetAllRows(out IReadOnlyList<(double ThicknessMm, double DeductionMm)> allRows)
                || allRows.Count == 0)
            {
                return BridgeResponse.Fail("无法加载 type4_deduction_table.json（插件 core slot 未解析或文件缺失）");
            }

            var tableRows = allRows
                .Select(r => new BridgeType4DeductionRow
                {
                    ThicknessMm = r.ThicknessMm,
                    DeductionMm = r.DeductionMm
                })
                .ToList();

            string description = Type4BendTable.GetTableDescription();
            double? queryThickness = ResolveType4QueryThicknessMm(request);

            if (!queryThickness.HasValue)
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok（完整 Type=4 扣除表）",
                    Type4DeductionTableDescription = description,
                    Type4DeductionRows = tableRows
                };
            }

            double thicknessMm = queryThickness.Value;
            var response = new BridgeResponse
            {
                Success = true,
                QueryThicknessMm = thicknessMm,
                Type4DeductionTableDescription = description,
                Type4DeductionRows = tableRows
            };

            if (Type4BendTable.TryGetDeductionForTableThickness(thicknessMm, out double exactDeduction))
            {
                response.Type4TableThicknessMm = thicknessMm;
                response.Type4DeductionMm = exactDeduction;
                response.Type4ThicknessOnTable = true;
                response.Message = $"板厚 {thicknessMm} mm 在表列上，扣除 {exactDeduction} mm";
                return response;
            }

            if (!Type4BendTable.TryGetNearest(thicknessMm, out double nearestTableMm, out double nearestDeduction))
            {
                return BridgeResponse.Fail("扣除表查询失败");
            }

            response.Type4TableThicknessMm = nearestTableMm;
            response.Type4DeductionMm = nearestDeduction;
            response.Type4ThicknessOnTable = false;
            response.Message =
                $"板厚 {thicknessMm} mm 不在表列，最近邻表列 {nearestTableMm} mm → 扣除 {nearestDeduction} mm";
            return response;
        }

        /// <summary>
        /// 固定梁实际长度（节距=中心距，默认 95 mm；11 齿 / 14 齿；离边=调整量÷2）；不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse CalcFixedBeamMountHoleLengthBridge(BridgeRequest? request)
        {
            string description = FixedBeamMountHole.Description;
            double centerDistanceMm = ResolveFixedBeamCenterDistanceMm(request);
            double? queryDesignLength = ResolveFixedBeamDesignLengthMm(request);

            if (!queryDesignLength.HasValue)
            {
                var profileRows = FixedBeamMountHole.GetProfiles(centerDistanceMm)
                    .Select(p => new BridgeFixedBeamMountHoleRow
                    {
                        ToothKey = p.Key,
                        ToothLabel = p.Label,
                        MinAdjustmentMm = p.MinAdjustmentMm,
                        MaxAdjustmentMm = p.MaxAdjustmentMm,
                        AdjustmentRangeText = FixedBeamMountHole.BuildAdjustmentRangeText(
                            p.MinAdjustmentMm,
                            p.MaxAdjustmentMm),
                        PitchSpacingMm = centerDistanceMm
                    })
                    .ToList();

                string profileSummary = string.Join(
                    "；",
                    profileRows.Select(r => $"{r.ToothLabel} 调整范围 {r.AdjustmentRangeText} mm"));

                return new BridgeResponse
                {
                    Success = true,
                    Message =
                        $"ok（固定梁规则；中心距 {centerDistanceMm} mm；{profileSummary}；请传 designLengthMm 如 2700）",
                    FixedBeamMountHoleDescription = description,
                    QueryCenterDistanceMm = centerDistanceMm,
                    FixedBeamMountHoleRows = profileRows
                };
            }

            double designLengthMm = queryDesignLength.Value;
            if (!FixedBeamMountHole.TryCalculate(
                    designLengthMm,
                    centerDistanceMm,
                    out IReadOnlyList<FixedBeamMountHole.CalcResult> results,
                    out string? error))
            {
                return BridgeResponse.Fail(error ?? "固定梁长度计算失败");
            }

            var rows = results
                .Select(r => new BridgeFixedBeamMountHoleRow
                {
                    ToothKey = r.ToothKey,
                    ToothLabel = r.ToothLabel,
                    MinAdjustmentMm = r.MinAdjustmentMm,
                    MaxAdjustmentMm = r.MaxAdjustmentMm,
                    AdjustmentRangeText = r.AdjustmentRangeText,
                    DesignRangeMinMm = r.DesignRangeMinMm,
                    DesignRangeMaxMm = r.DesignRangeMaxMm,
                    DesignRangeText = r.DesignRangeText,
                    SegmentCount = r.SegmentCount,
                    PitchSpacingMm = centerDistanceMm,
                    AdjustmentMm = r.AdjustmentMm,
                    ActualLengthMm = r.ActualLengthMm,
                    EdgeDistanceMm = r.EdgeDistanceMm,
                    Formula = r.Formula,
                    DeltaFromDesignMm = r.DeltaFromDesignMm,
                    Reason = r.Reason,
                    MountScrewCount = r.MountScrewCount,
                    MountScrewPositionsMm = new List<double>(r.MountScrewPositionsMm),
                    MountScrewReason = r.MountScrewReason
                })
                .ToList();

            string summary = string.Join(
                "；",
                rows.Select(r =>
                    $"{r.ToothLabel} 调整 {r.AdjustmentRangeText} mm，本段设计 {r.DesignRangeText} mm → {r.Formula}，离边 {r.EdgeDistanceMm.ToString("0.##", CultureInfo.InvariantCulture)} mm"));

            return new BridgeResponse
            {
                Success = true,
                Message = $"中心距 {centerDistanceMm} mm，设计 {designLengthMm} mm → {summary}",
                FixedBeamMountHoleDescription = description,
                QueryDesignLengthMm = designLengthMm,
                QueryCenterDistanceMm = centerDistanceMm,
                FixedBeamMountHoleRows = rows
            };
        }

        /// <summary>
        /// 按 11 齿规则计算并写入固定梁：按尺寸名（总长/离边/孔数/中心距）写入；
        /// 缺任意一个尺寸 → 不执行任何尺寸值修改，报错并提示 AI 映射（不回退方程式）。
        /// </summary>
        private BridgeResponse ApplyFixedBeamEquationsBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            double? designLength = ResolveFixedBeamDesignLengthMm(request);
            if (!designLength.HasValue)
            {
                return BridgeResponse.Fail("请传 designLengthMm（设计长度 mm）");
            }

            double? centerDistance = request?.CenterDistanceMm;
            if (!centerDistance.HasValue)
            {
                JObject? args = request?.Arguments;
                if (args?["centerDistanceMm"] != null
                    && double.TryParse(
                        args["centerDistanceMm"]!.ToString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double fromArgs))
                {
                    centerDistance = fromArgs;
                }
            }

            string toothKey = (request?.ToothKey ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(toothKey))
            {
                toothKey = FixedBeamEquationApplier.DefaultToothKey;
            }

            ModelDoc2? partDoc = null;
            string? partPath = null;
            string documentPath = ResolvePartDocumentPathFromRequest(request).Trim();
            if (!string.IsNullOrWhiteSpace(documentPath))
            {
                BridgeResponse openResp = OpenDocumentBridgeCore(documentPath);
                if (!openResp.Success)
                {
                    return openResp;
                }

                partDoc = swApp.ActiveDoc as ModelDoc2;
            }
            else
            {
                string asmHint = (
                    request?.AssemblyPath
                    ?? request?.BoundAssemblyPath
                    ?? string.Empty).Trim();
                string partKeyword = (
                    request?.PartName
                    ?? request?.Keyword
                    ?? request?.Search
                    ?? request?.Query
                    ?? string.Empty).Trim();
                // 空关键字 → 固定梁 + 链条护板候选；一次只应用到选中的 documentPath / 唯一命中
                string[] partKeywords = FixedBeamEquationApplier.ResolvePartKeywords(partKeyword);
                string keywordLabel = FixedBeamEquationApplier.FormatPartKeywords(partKeyword);

                ModelDoc2? activeDoc = swApp.ActiveDoc as ModelDoc2;
                if (activeDoc != null)
                {
                    if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                    {
                        string activeName = activeDoc.GetPathName()?.Trim()
                            ?? activeDoc.GetTitle()?.Trim()
                            ?? "";
                        string activeBaseName = Path.GetFileNameWithoutExtension(activeName);
                        bool activeMatches = FixedBeamEquationApplier.NameMatchesPartKeywords(activeName, partKeywords)
                            || FixedBeamEquationApplier.NameMatchesPartKeywords(activeBaseName, partKeywords)
                            || partKeywords.Any(k =>
                                !string.IsNullOrEmpty(activeBaseName)
                                && k.IndexOf(activeBaseName, StringComparison.OrdinalIgnoreCase) >= 0);
                        if (activeMatches)
                        {
                            partDoc = activeDoc;
                            partPath = partDoc.GetPathName()?.Trim() ?? partDoc.GetTitle()?.Trim() ?? "";
                        }
                    }
                    else if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                        && string.IsNullOrEmpty(asmHint))
                    {
                        asmHint = activeDoc.GetPathName()?.Trim() ?? "";
                    }
                }

                if (partDoc == null)
                {
                    ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                        swApp,
                        string.IsNullOrEmpty(asmHint) ? null : asmHint,
                        out string resolveErr);
                    if (assemblyModel == null)
                    {
                        return BridgeResponse.Fail(
                            resolveErr + "；或传 documentPath 指定固定梁/链条护板零件");
                    }

                    List<string> candidates = FixedBeamEquationApplier.ListCandidatePartPathsFromAssembly(
                        swApp,
                        assemblyModel,
                        partKeyword);
                    if (candidates.Count == 0)
                    {
                        return BridgeResponse.Fail($"装配体中未找到名称含「{keywordLabel}」的零件");
                    }

                    if (candidates.Count == 1)
                    {
                        partPath = candidates[0];
                        BridgeResponse openResp = OpenDocumentBridgeCore(partPath);
                        if (!openResp.Success)
                        {
                            return openResp;
                        }

                        partDoc = swApp.ActiveDoc as ModelDoc2;
                    }
                    else
                    {
                        var candidateData = new JObject
                        {
                            ["fixedBeamPartCandidates"] = JArray.FromObject(
                                candidates.Select(p => new { path = p, name = Path.GetFileNameWithoutExtension(p) }).ToList())
                        };
                        return new BridgeResponse
                        {
                            Success = false,
                            Message =
                                $"找到 {candidates.Count} 个固定梁/链条护板零件，请选择并重新请求 documentPath："
                                + string.Join("；", candidates.Select(Path.GetFileNameWithoutExtension)),
                            Data = candidateData
                        };
                    }
                }
            }

            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return BridgeResponse.Fail("未能定位到有效的固定梁/链条护板零件");
            }

            FixedBeamEquationApplier.ApplyResult applyResult = FixedBeamEquationApplier.ApplyToPart(
                swApp,
                partDoc,
                designLength.Value,
                centerDistance,
                toothKey);

            var updateRows = applyResult.Updates
                .Select(u => new BridgeFixedBeamEquationUpdateRow
                {
                    Role = u.Role,
                    VariableName = u.VariableName,
                    OldValue = u.OldValue,
                    NewValue = u.NewValue,
                    Applied = u.Applied
                })
                .ToList();

            List<BridgeFixedBeamMountHoleRow>? calcRows = null;
            if (applyResult.Calc.HasValue)
            {
                FixedBeamMountHole.CalcResult c = applyResult.Calc.Value;
                calcRows = new List<BridgeFixedBeamMountHoleRow>
                {
                    new BridgeFixedBeamMountHoleRow
                    {
                        ToothKey = c.ToothKey,
                        ToothLabel = c.ToothLabel,
                        MinAdjustmentMm = c.MinAdjustmentMm,
                        MaxAdjustmentMm = c.MaxAdjustmentMm,
                        AdjustmentRangeText = c.AdjustmentRangeText,
                        DesignRangeMinMm = c.DesignRangeMinMm,
                        DesignRangeMaxMm = c.DesignRangeMaxMm,
                        DesignRangeText = c.DesignRangeText,
                        SegmentCount = c.SegmentCount,
                        PitchSpacingMm = applyResult.CenterDistanceMm,
                        AdjustmentMm = c.AdjustmentMm,
                        ActualLengthMm = c.ActualLengthMm,
                        EdgeDistanceMm = c.EdgeDistanceMm,
                        Formula = c.Formula,
                        DeltaFromDesignMm = c.DeltaFromDesignMm,
                        Reason = c.Reason,
                        MountScrewCount = c.MountScrewCount,
                        MountScrewPositionsMm = new List<double>(c.MountScrewPositionsMm),
                        MountScrewReason = c.MountScrewReason
                    }
                };
            }

            return new BridgeResponse
            {
                Success = applyResult.Success,
                Message = applyResult.Message,
                ResolvedPartPath = applyResult.PartPath,
                ResolvedPartName = applyResult.PartName,
                QueryDesignLengthMm = designLength,
                QueryCenterDistanceMm = applyResult.CenterDistanceMm,
                FixedBeamMountHoleRows = calcRows,
                FixedBeamEquationUpdates = updateRows,
                NeedsDimensionMapping = applyResult.NeedsDimensionMapping ? true : null,
                FixedBeamApplyMode = string.IsNullOrEmpty(applyResult.ApplyMode) ? null : applyResult.ApplyMode
            };
        }

        private BridgeResponse ApplyPowerRollerLineEquationsBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            double? designLength = ResolveFixedBeamDesignLengthMm(request);
            if (!designLength.HasValue)
            {
                return BridgeResponse.Fail("请传 designLengthMm（设计总长 mm）");
            }

            double? centerDistance = request?.CenterDistanceMm;
            if (!centerDistance.HasValue)
            {
                JObject? args = request?.Arguments;
                if (args?["centerDistanceMm"] != null
                    && double.TryParse(
                        args["centerDistanceMm"]!.ToString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double fromArgs))
                {
                    centerDistance = fromArgs;
                }
            }

            if (!centerDistance.HasValue)
            {
                return BridgeResponse.Fail("请传 centerDistanceMm（链轮中心距 mm）");
            }

            string toothKey = (request?.ToothKey ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(toothKey))
            {
                toothKey = FixedBeamEquationApplier.DefaultToothKey;
            }

            double pullRodEndMargin = request?.PullRodEndMarginMm ?? PowerRollerLineEquationApplier.PullRodEndMarginMm;
            if (!request?.PullRodEndMarginMm.HasValue == true)
            {
                JObject? args = request?.Arguments;
                if (args?["pullRodEndMarginMm"] != null
                    && double.TryParse(
                        args["pullRodEndMarginMm"]!.ToString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double fromArgs))
                {
                    pullRodEndMargin = fromArgs;
                }
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();

            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                swApp,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr + "；请先打开动力滚筒线装配体");
            }

            PowerRollerLineEquationApplier.BatchApplyResult batch = PowerRollerLineEquationApplier.ApplyToAssembly(
                swApp,
                assemblyModel,
                designLength.Value,
                centerDistance.Value,
                toothKey,
                pullRodEndMargin);

            var partRows = batch.Parts
                .Select(p =>
                {
                    BridgeFixedBeamMountHoleRow? calcRow = null;
                    if (p.FixedBeamCalc.HasValue)
                    {
                        FixedBeamMountHole.CalcResult c = p.FixedBeamCalc.Value;
                        calcRow = new BridgeFixedBeamMountHoleRow
                        {
                            ToothKey = c.ToothKey,
                            ToothLabel = c.ToothLabel,
                            MinAdjustmentMm = c.MinAdjustmentMm,
                            MaxAdjustmentMm = c.MaxAdjustmentMm,
                            AdjustmentRangeText = c.AdjustmentRangeText,
                            DesignRangeMinMm = c.DesignRangeMinMm,
                            DesignRangeMaxMm = c.DesignRangeMaxMm,
                            DesignRangeText = c.DesignRangeText,
                            SegmentCount = c.SegmentCount,
                            PitchSpacingMm = batch.CenterDistanceMm,
                            AdjustmentMm = c.AdjustmentMm,
                            ActualLengthMm = c.ActualLengthMm,
                            EdgeDistanceMm = c.EdgeDistanceMm,
                            Formula = c.Formula,
                            DeltaFromDesignMm = c.DeltaFromDesignMm,
                            Reason = c.Reason,
                            MountScrewCount = c.MountScrewCount,
                            MountScrewPositionsMm = new List<double>(c.MountScrewPositionsMm),
                            MountScrewReason = c.MountScrewReason
                        };
                    }

                    return new BridgePowerRollerLinePartResultRow
                    {
                        Role = p.Role,
                        Keyword = p.Keyword,
                        Success = p.Success,
                        Message = p.Message,
                        PartPath = p.PartPath,
                        PartName = p.PartName,
                        PullRodLengthMm = p.PullRodLengthMm,
                        FixedBeamCalc = calcRow,
                        EquationUpdates = p.Updates
                            .Select(u => new BridgeFixedBeamEquationUpdateRow
                            {
                                Role = u.Role,
                                VariableName = u.VariableName,
                                OldValue = u.OldValue,
                                NewValue = u.NewValue,
                                Applied = u.Applied
                            })
                            .ToList()
                    };
                })
                .ToList();

            return new BridgeResponse
            {
                Success = batch.Success,
                Message = batch.Message,
                AssemblyPath = batch.AssemblyPath,
                QueryDesignLengthMm = designLength,
                QueryCenterDistanceMm = batch.CenterDistanceMm,
                PullRodLengthMm = batch.PullRodLengthMm,
                PullRodEdgeDistanceMm = batch.PullRodEdgeDistanceMm,
                PullRodEndDeductionMm = batch.PullRodEndDeductionMm,
                PowerRollerLinePartRows = partRows
            };
        }

        private BridgeResponse ApplyChainTransmissionEquationsBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            double? motorVertical = request?.MotorVerticalDistanceMm;
            if (!motorVertical.HasValue)
            {
                JObject? args = request?.Arguments;
                if (args?["motorVerticalDistanceMm"] != null
                    && double.TryParse(
                        args["motorVerticalDistanceMm"]!.ToString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double fromArgs))
                {
                    motorVertical = fromArgs;
                }
            }

            if (!motorVertical.HasValue)
            {
                return BridgeResponse.Fail("请传 motorVerticalDistanceMm（电机垂直距 mm）");
            }

            double? centerDistance = request?.CenterDistanceMm;
            if (!centerDistance.HasValue)
            {
                JObject? args = request?.Arguments;
                if (args?["centerDistanceMm"] != null
                    && double.TryParse(
                        args["centerDistanceMm"]!.ToString(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out double fromArgs))
                {
                    centerDistance = fromArgs;
                }
            }

            if (!centerDistance.HasValue)
            {
                return BridgeResponse.Fail("请传 centerDistanceMm（中心距 mm）");
            }

            // 定位链传动装配体：优先 documentPath，其次活动文档，最后从父装配体搜索
            string docPath = ResolvePartDocumentPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(docPath))
            {
                // 尝试活动文档
                ModelDoc2? activeDoc = swApp.ActiveDoc as ModelDoc2;
                if (activeDoc != null
                    && activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    string activePath = activeDoc.GetPathName()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(activePath))
                    {
                        docPath = activePath;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(docPath))
            {
                // 从父装配体搜索子装配体
                string asmHint = (
                    request?.AssemblyPath
                    ?? request?.BoundAssemblyPath
                    ?? string.Empty).Trim();
                string subKeyword = (
                    request?.Keyword
                    ?? request?.PartName
                    ?? ChainTransmissionEquationApplier.DefaultAssemblyKeyword).Trim();

                ModelDoc2? parentAssembly = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                    swApp,
                    string.IsNullOrEmpty(asmHint) ? null : asmHint,
                    out string resolveErr);
                if (parentAssembly == null)
                {
                    return BridgeResponse.Fail(
                        resolveErr + "；或传 documentPath 指定链传动装配体路径");
                }

                if (!ChainTransmissionEquationApplier.TryResolveAssemblyPathFromParent(
                        swApp,
                        parentAssembly,
                        subKeyword,
                        out docPath,
                        out string? findErr))
                {
                    return BridgeResponse.Fail(findErr ?? "未找到链传动子装配体");
                }
            }

            BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
            if (!openResp.Success)
            {
                return openResp;
            }

            ModelDoc2? asmDoc = swApp.ActiveDoc as ModelDoc2;
            if (asmDoc == null || asmDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("打开后活动文档不是装配体");
            }

            ChainTransmissionEquationApplier.ApplyResult applyResult =
                ChainTransmissionEquationApplier.ApplyToAssembly(
                    swApp,
                    asmDoc,
                    motorVertical.Value,
                    centerDistance.Value);

            var updateRows = applyResult.Updates
                .Select(u => new BridgeChainTransmissionEquationUpdateRow
                {
                    Role = u.Role,
                    VariableName = u.VariableName,
                    OldValue = u.OldValue,
                    NewValue = u.NewValue,
                    Applied = u.Applied
                })
                .ToList();

            return new BridgeResponse
            {
                Success = applyResult.Success,
                Message = applyResult.Message,
                ResolvedPartPath = applyResult.AssemblyPath,
                ResolvedPartName = applyResult.AssemblyName,
                QueryCenterDistanceMm = applyResult.CenterDistanceMm,
                ChainTransmissionEquationUpdates = updateRows
            };
        }

        private static BridgeResponse ListDimensionChangeRecordsBridge(BridgeRequest? request)
        {
            int limit = request?.Limit ?? 500;
            string search = (request?.Search ?? request?.Query ?? request?.Keyword ?? string.Empty).Trim();
            var db = PartDimensionChangeChecker.GetDatabase();
            var rows = db.QueryRecent(limit, search)
                .Select(ToBridgeDimensionChangeRecordRow)
                .ToList();
            return new BridgeResponse
            {
                Success = true,
                Message = $"共 {rows.Count} 条尺寸变更规则",
                DimensionChangeRecords = rows
            };
        }

        private static BridgeResponse AddDimensionChangeRecordBridge(BridgeRequest? request)
        {
            string matchKey = (request?.Keyword ?? request?.PartCategoryType ?? request?.Argument ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(matchKey))
            {
                return BridgeResponse.Fail("请提供 matchKey（keyword / partCategoryType / argument），如 固定梁");
            }

            if (!request?.OldValueMm.HasValue == true || !request.NewValueMm.HasValue)
            {
                return BridgeResponse.Fail("请提供 oldValueMm 与 newValueMm（毫米）");
            }

            string featureDescription = (request.FeatureDescription ?? string.Empty).Trim();
            string matchType = string.IsNullOrWhiteSpace(request.MatchType)
                ? PartDimensionChangeMatchTypes.FunctionalComponentContains
                : request.MatchType.Trim();

            var db = PartDimensionChangeChecker.GetDatabase();
            long id = db.Insert(new PartDimensionChangeRecord
            {
                MatchKey = matchKey,
                MatchType = matchType,
                FeatureDescription = featureDescription,
                GeometryType = PartDimensionChangeGeometryTypes.CircleDiameter,
                OldValueMm = request.OldValueMm.Value,
                NewValueMm = request.NewValueMm.Value,
                Note = request.Argument,
                Enabled = true,
            });
            if (id <= 0)
            {
                return BridgeResponse.Fail("写入尺寸变更记录失败");
            }

            string desc = string.IsNullOrWhiteSpace(featureDescription) ? matchKey : $"{matchKey} / {featureDescription}";
            return new BridgeResponse
            {
                Success = true,
                Message = $"已写入尺寸变更规则 #{id}：{desc}，Ø{request.OldValueMm:0.##} → Ø{request.NewValueMm:0.##} mm"
            };
        }

        private BridgeResponse CheckDimensionChangesBridge(BridgeRequest? request)
        {
            ModelDoc2? model = ResolvePartDocForDimensionChangeCheck(request);
            if (model == null)
            {
                return BridgeResponse.Fail("请打开零件，或传 documentPath / partPath 指定零件");
            }

            var hits = PartDimensionChangeChecker.CheckPart(model);
            string partName = Path.GetFileNameWithoutExtension(model.GetPathName() ?? "") ?? model.GetTitle() ?? "当前零件";
            if (hits.Count == 0)
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = $"零件「{partName}」未检测到尺寸变更遗留",
                    DimensionChangeHits = new List<BridgeDimensionChangeHitRow>()
                };
            }

            if (!BridgeAutomationContext.SuppressUserDialogs)
            {
                PartDimensionChangeChecker.RunAndNotify(GetSwApp(), model);
            }

            var rows = hits.Select(ToBridgeDimensionChangeHitRow).ToList();
            return new BridgeResponse
            {
                Success = true,
                Message = PartDimensionChangeChecker.FormatHitsMessage(partName, hits),
                DimensionChangeHits = rows
            };
        }

        private ModelDoc2? ResolvePartDocForDimensionChangeCheck(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return null;
            }

            string? path = (request?.DocumentPath ?? request?.PartPath ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(path))
            {
                try
                {
                    path = Path.GetFullPath(path);
                }
                catch
                {
                    return null;
                }

                return TryGetOpenDocumentByFullPath(swApp, path);
            }

            ModelDoc2? active = swApp.ActiveDoc as ModelDoc2;
            if (active?.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                return active;
            }

            return null;
        }

        private static BridgeDimensionChangeRecordRow ToBridgeDimensionChangeRecordRow(PartDimensionChangeRecord record)
        {
            return new BridgeDimensionChangeRecordRow
            {
                Id = record.Id,
                MatchKey = record.MatchKey,
                MatchType = record.MatchType,
                FeatureDescription = record.FeatureDescription,
                GeometryType = record.GeometryType,
                OldValueMm = record.OldValueMm,
                NewValueMm = record.NewValueMm,
                ToleranceMm = record.ToleranceMm,
                Note = record.Note,
                Enabled = record.Enabled,
                CreatedAt = record.CreatedAt,
                UpdatedAt = record.UpdatedAt,
            };
        }

        private static BridgeDimensionChangeHitRow ToBridgeDimensionChangeHitRow(PartDimensionChangeHit hit)
        {
            return new BridgeDimensionChangeHitRow
            {
                RecordId = hit.Record.Id,
                MatchKey = hit.Record.MatchKey,
                FeatureDescription = hit.Record.FeatureDescription,
                OldValueMm = hit.Record.OldValueMm,
                NewValueMm = hit.Record.NewValueMm,
                FoundDiametersMm = hit.FoundOldDiametersMm.ToList(),
            };
        }

        private static double ResolveFixedBeamCenterDistanceMm(BridgeRequest? request)
        {
            if (request?.CenterDistanceMm.HasValue == true)
            {
                return request.CenterDistanceMm.Value;
            }

            JObject? args = request?.Arguments;
            if (args?["centerDistanceMm"] != null
                && double.TryParse(
                    args["centerDistanceMm"]!.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double fromArgs))
            {
                return fromArgs;
            }

            if (args?["pitchSpacingMm"] != null
                && double.TryParse(
                    args["pitchSpacingMm"]!.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double fromPitch))
            {
                return fromPitch;
            }

            return FixedBeamMountHole.DefaultCenterDistanceMm;
        }

        private static double? ResolveFixedBeamDesignLengthMm(BridgeRequest? request)
        {
            if (request?.DesignLengthMm.HasValue == true)
            {
                return request.DesignLengthMm.Value;
            }

            JObject? args = request?.Arguments;
            if (args?["designLengthMm"] != null
                && double.TryParse(
                    args["designLengthMm"]!.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double fromArgs))
            {
                return fromArgs;
            }

            string raw = (
                request?.Argument
                ?? request?.Keyword
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double invariant))
            {
                return invariant;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out double localized))
            {
                return localized;
            }

            return null;
        }

        private static double? ResolveType4QueryThicknessMm(BridgeRequest? request)
        {
            if (request?.ThicknessMm.HasValue == true)
            {
                return request.ThicknessMm.Value;
            }

            JObject? args = request?.Arguments;
            if (args?["thicknessMm"] != null
                && double.TryParse(
                    args["thicknessMm"]!.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double fromArgs))
            {
                return fromArgs;
            }

            string raw = (
                request?.Argument
                ?? request?.Keyword
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double invariant))
            {
                return invariant;
            }

            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out double localized))
            {
                return localized;
            }

            return null;
        }

        /// <summary>
        /// 读取 <c>E:\my_data\part_drawing_dimensions.db</c> 出图尺寸历史，不访问 SolidWorks 文档。
        /// </summary>
        private static BridgeResponse ReadPartDrawingDimensionsBridge(BridgeRequest? request)
        {
            try
            {
                int limit = 500;
                if (request != null && request.Limit.HasValue)
                {
                    limit = request.Limit.Value;
                }

                string search = (request?.Search ?? request?.Query ?? string.Empty).Trim();
                var db = new PartDrawingDimensionDatabase();
                List<BridgePartDrawingDimensionRow> rows = db.QueryRecent(limit, search)
                    .Select(r => new BridgePartDrawingDimensionRow
                    {
                        Id = r.Id,
                        PartName = r.PartName ?? "",
                        FilePath = r.FilePath ?? "",
                        PartPath = r.PartPath,
                        DrwPath = r.DrwPath,
                        Category = r.Category ?? "",
                        SpecDimension = r.SpecDimension ?? "",
                        UnfoldedDimension = r.UnfoldedDimension ?? "",
                        SurfaceArea = r.SurfaceArea,
                        ThicknessMm = r.ThicknessMm,
                        IsStainless = r.IsStainless,
                        MaterialDisplay = r.MaterialDisplay ?? "",
                        MassKg = PartDrawingDimensionDatabase.FormatMassDisplay(r),
                        Source = r.Source ?? "",
                        CreatedAt = r.CreatedAt ?? "",
                        Quantity = r.Quantity < 1 ? 1 : r.Quantity,
                        IsCut = r.IsCut,
                        AssemblyPath = r.AssemblyPath,
                        HasThumbnail = r.HasThumbnail,
                        IsPainted = r.IsPainted,
                        PaintColor = r.PaintColor ?? "",
                    })
                    .ToList();

                return new BridgeResponse
                {
                    Success = true,
                    Message = rows.Count > 0 ? $"共 {rows.Count} 条" : "尚无出图尺寸记录",
                    PartDrawingDimensionRows = rows,
                    PartDrawingDimensionDbPath = PartDrawingDimensionDatabase.DefaultDbPath,
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取出图尺寸记录失败: {ex.Message}");
            }
        }

        private static BridgeResponse LookupPartAssemblyMembershipBridge(BridgeRequest? request)
        {
            try
            {
                int limit = 500;
                if (request != null && request.Limit.HasValue)
                {
                    limit = request.Limit.Value;
                }

                string search = (
                    request?.Search
                    ?? request?.Query
                    ?? request?.Keyword
                    ?? request?.PartPath
                    ?? request?.PartName
                    ?? string.Empty).Trim();
                var db = PartAssemblyMembershipDatabase.Shared;
                List<BridgePartAssemblyMembershipRow> rows = db.Query(search, limit)
                    .Select(r => new BridgePartAssemblyMembershipRow
                    {
                        Id = r.Id,
                        PartName = r.PartName ?? "",
                        PartPath = r.PartPath ?? "",
                        DrwPath = r.DrwPath,
                        AssemblyName = r.AssemblyName ?? "",
                        AssemblyPath = r.AssemblyPath ?? "",
                        UpdatedAt = r.UpdatedAt ?? "",
                    })
                    .ToList();

                return new BridgeResponse
                {
                    Success = true,
                    Message = rows.Count > 0 ? $"共 {rows.Count} 条" : "尚无零件所属装配体记录",
                    PartAssemblyMembershipRows = rows,
                    PartAssemblyMembershipDbPath = PartAssemblyMembershipDatabase.DefaultDbPath,
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"查询零件所属装配体失败: {ex.Message}");
            }
        }

        private static BridgeResponse UpdatePartDrawingDimensionQuantityBridge(BridgeRequest? request)
        {
            long id = request?.RecordId ?? 0;
            if (id <= 0)
            {
                return BridgeResponse.Fail("recordId 无效");
            }

            int quantity = request?.Quantity ?? 1;
            var db = new PartDrawingDimensionDatabase();
            if (!db.UpdateQuantity(id, quantity))
            {
                return BridgeResponse.Fail($"未找到 id={id} 的出图尺寸记录");
            }

            int safeQty = quantity < 1 ? 1 : quantity;
            return new BridgeResponse
            {
                Success = true,
                Message = $"已更新 #{id} 数量为 {safeQty}",
                PartDrawingDimensionDbPath = PartDrawingDimensionDatabase.DefaultDbPath,
            };
        }

        private static BridgeResponse UpdatePartDrawingDimensionIsCutBridge(BridgeRequest? request)
        {
            long id = request?.RecordId ?? 0;
            if (id <= 0)
            {
                return BridgeResponse.Fail("recordId 无效");
            }

            if (!request!.IsCut.HasValue)
            {
                return BridgeResponse.Fail("isCut 不能为空");
            }

            bool isCut = request.IsCut.Value;
            var db = new PartDrawingDimensionDatabase();
            if (!db.UpdateIsCut(id, isCut))
            {
                return BridgeResponse.Fail($"未找到 id={id} 的出图尺寸记录");
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已更新 #{id} 是否已切割为 {(isCut ? "是" : "否")}",
                PartDrawingDimensionDbPath = PartDrawingDimensionDatabase.DefaultDbPath,
            };
        }

        private static BridgeResponse ReadPartDrawingDimensionThumbnailBridge(BridgeRequest? request)
        {
            long id = request?.RecordId ?? 0;
            if (id <= 0)
            {
                return BridgeResponse.Fail("recordId 无效");
            }

            try
            {
                var db = new PartDrawingDimensionDatabase();
                byte[]? png = db.TryGetThumbnailPngById(id);
                if (png == null || png.Length == 0)
                {
                    return BridgeResponse.Fail($"id={id} 无缩略图");
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    PartDrawingDimensionThumbnailBase64 = Convert.ToBase64String(png),
                    PartDrawingDimensionDbPath = PartDrawingDimensionDatabase.DefaultDbPath,
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取缩略图失败: {ex.Message}");
            }
        }

        private static string ResolvePartDocumentPathFromRequest(BridgeRequest? request)
        {
            return (
                request?.DocumentPath
                ?? request?.PartPath
                ?? request?.ComponentPath
                ?? request?.Argument
                ?? string.Empty).Trim();
        }

        private BridgeResponse SetPartMaterialBridge(BridgeRequest? request)
        {
            string rawPath = ResolvePartDocumentPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return BridgeResponse.Fail("documentPath 不能为空");
            }

            string material = (request?.Material ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(material))
            {
                return BridgeResponse.Fail("material 不能为空（如 201、SUS201、SUS 2.00）");
            }

            BridgeResponse openResp = OpenDocumentBridgeCore(rawPath);
            if (!openResp.Success)
            {
                return openResp;
            }

            SldWorks? swApp = GetSwApp();
            ModelDoc2? partDoc = swApp?.ActiveDoc as ModelDoc2;
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return BridgeResponse.Fail("打开后活动文档不是零件");
            }

            if (!PartCustomProperties.TrySetMaterial(
                    swApp,
                    partDoc,
                    material,
                    out string appliedMaterial,
                    out bool designTreeApplied,
                    out string? setErr))
            {
                return BridgeResponse.Fail(setErr ?? "设置材质失败");
            }

            PartCustomProperties.TrySavePartSilent(partDoc, out string? saveWarning);
            string partPath = partDoc.GetPathName()?.Trim() ?? rawPath;
            string mode = designTreeApplied ? "设计树 sus201 + 自定义属性" : "自定义属性";
            string msg = $"已设置材质（{mode}）: {appliedMaterial}";
            if (!string.IsNullOrWhiteSpace(saveWarning))
            {
                msg += $"（{saveWarning}）";
            }

            return new BridgeResponse
            {
                Success = true,
                Message = msg,
                ResolvedPartPath = partPath,
                ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
            };
        }

        private BridgeResponse SetPartQuantityBridge(BridgeRequest? request)
        {
            string rawPath = ResolvePartDocumentPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return BridgeResponse.Fail("documentPath 不能为空");
            }

            if (!request?.Quantity.HasValue ?? true)
            {
                return BridgeResponse.Fail("quantity 不能为空（至少 1）");
            }

            BridgeResponse openResp = OpenDocumentBridgeCore(rawPath);
            if (!openResp.Success)
            {
                return openResp;
            }

            ModelDoc2? partDoc = GetSwApp()?.ActiveDoc as ModelDoc2;
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return BridgeResponse.Fail("打开后活动文档不是零件");
            }

            if (!PartCustomProperties.TrySetQuantity(
                    partDoc,
                    request!.Quantity!.Value,
                    out int appliedQty,
                    out string? setErr))
            {
                return BridgeResponse.Fail(setErr ?? "设置数量失败");
            }

            PartCustomProperties.TrySavePartSilent(partDoc, out string? saveWarning);
            string partPath = partDoc.GetPathName()?.Trim() ?? rawPath;
            string msg = $"已设置数量自定义属性: {appliedQty}";
            if (!string.IsNullOrWhiteSpace(saveWarning))
            {
                msg += $"（{saveWarning}）";
            }

            return new BridgeResponse
            {
                Success = true,
                Message = msg,
                ResolvedPartPath = partPath,
                ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
            };
        }

        /// <summary>
        /// 复制当前草图中选中的线段到每个螺丝位置。最后一个选中对象为方向线（ISketchLine），其余为要复制的线段。
        /// </summary>
        private BridgeResponse CopySketchEntitiesByScrewPositionsBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            JObject? args = request?.Arguments;
            JArray? positionsArray = args?["mountScrewPositionsMm"] as JArray;
            if (positionsArray == null || positionsArray.Count == 0)
            {
                return BridgeResponse.Fail("未传入 mountScrewPositionsMm（螺丝位置数组）");
            }

            double[] positions = positionsArray
                .Select(t => (double)t)
                .OrderBy(p => p)
                .ToArray();

            ModelDoc2? modelDoc = swApp.ActiveDoc as ModelDoc2;
            if (modelDoc == null)
            {
                return BridgeResponse.Fail("当前无活动文档");
            }

            SelectionMgr? selMgr = modelDoc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                return BridgeResponse.Fail("无法获取选择管理器");
            }

            int count = selMgr.GetSelectedObjectCount2(-1);
            if (count < 1)
            {
                return BridgeResponse.Fail("请至少选择一条要复制的草图线段");
            }

            string? direction = args?["direction"]?.ToString()?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(direction))
            {
                return BridgeResponse.Fail("未传入 direction（如 X+、X-、Y+、Y-、Z+、Z-）");
            }

            double ux, uy, uz;
            switch (direction)
            {
                case "X+": ux = 1.0; uy = 0.0; uz = 0.0; break;
                case "X-": ux = -1.0; uy = 0.0; uz = 0.0; break;
                case "Y+": ux = 0.0; uy = 1.0; uz = 0.0; break;
                case "Y-": ux = 0.0; uy = -1.0; uz = 0.0; break;
                case "Z+": ux = 0.0; uy = 0.0; uz = 1.0; break;
                case "Z-": ux = 0.0; uy = 0.0; uz = -1.0; break;
                default:
                    return BridgeResponse.Fail("direction 必须是 X+、X-、Y+、Y-、Z+、Z- 之一");
            }

            double[]? GetCoords(object? pointObj)
            {
                if (pointObj is ISketchPoint p)
                    return new[] { p.X, p.Y, p.Z };
                if (pointObj is double[] arr && arr.Length >= 3)
                    return new[] { arr[0], arr[1], arr[2] };
                return null;
            }

            var sourceShapes = new List<(bool isArc, double[] anchor, double[] p1, double[] p2, double[]? p3, short dir, bool construction)>();
            for (int i = 1; i <= count; i++)
            {
                object? obj = selMgr.GetSelectedObject6(i, -1);
                if (!(obj is ISketchSegment segment))
                {
                    continue;
                }

                bool construction = segment.ConstructionGeometry;
                if (obj is ISketchLine line)
                {
                    double[]? sArr = GetCoords(line.GetStartPoint());
                    double[]? eArr = GetCoords(line.GetEndPoint());
                    if (sArr == null || eArr == null)
                        continue;
                    sourceShapes.Add((false, sArr, sArr, eArr, null, 0, construction));
                }
                else if (obj is ISketchArc arc)
                {
                    double[]? cArr = GetCoords(arc.GetCenterPoint());
                    double[]? sArr = GetCoords(arc.GetStartPoint());
                    double[]? eArr = GetCoords(arc.GetEndPoint());
                    if (cArr == null || sArr == null || eArr == null)
                        continue;
                    short dir = 1;
                    sourceShapes.Add((true, sArr, cArr, sArr, eArr, dir, construction));
                }
            }

            if (sourceShapes.Count == 0)
            {
                return BridgeResponse.Fail("未选择要复制的草图线段或圆弧（ISketchSegment）");
            }

            double[] anchor = sourceShapes[0].anchor;
            double s0 = anchor[0] * ux + anchor[1] * uy + anchor[2] * uz;

            SketchManager skMgr = modelDoc.SketchManager;
            if (skMgr.ActiveSketch == null)
            {
                return BridgeResponse.Fail("当前没有进入草图编辑状态，请先双击草图进入编辑");
            }

            // SolidWorks API 坐标/长度为米；前端螺丝位置为 mm
            const double MmToM = 0.001;
            int created = 0;
            foreach (double pMm in positions)
            {
                double pM = pMm * MmToM;
                double delta = pM - s0;
                if (Math.Abs(delta) < 1e-6)
                {
                    continue;
                }

                foreach (var shape in sourceShapes)
                {
                    object? seg;
                    if (shape.isArc)
                    {
                        double[] c = shape.p1;
                        double[] s = shape.p2;
                        double[]? e = shape.p3;
                        if (e == null) continue;
                        seg = skMgr.CreateArc(
                            c[0] + delta * ux, c[1] + delta * uy, c[2] + delta * uz,
                            s[0] + delta * ux, s[1] + delta * uy, s[2] + delta * uz,
                            e[0] + delta * ux, e[1] + delta * uy, e[2] + delta * uz,
                            shape.dir);
                    }
                    else
                    {
                        double[] s = shape.p1;
                        double[] e = shape.p2;
                        seg = skMgr.CreateLine(
                            s[0] + delta * ux, s[1] + delta * uy, s[2] + delta * uz,
                            e[0] + delta * ux, e[1] + delta * uy, e[2] + delta * uz);
                    }

                    if (seg is ISketchSegment newSeg)
                    {
                        newSeg.ConstructionGeometry = shape.construction;
                        created++;
                    }
                }
            }

            if (created == 0)
            {
                return BridgeResponse.Fail("未能在草图中创建任何线段/圆弧");
            }

            int segCount = sourceShapes.Count;
            return BridgeResponse.Ok($"已按 {positions.Length} 个螺丝位置、方向 {direction} 复制 {segCount} 个草图实体，新建 {created} 个");
        }

        private BridgeResponse GetSelectedFaceNormalsBridge()
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            ModelDoc2? doc = app.ActiveDoc as ModelDoc2;
            if (doc == null)
            {
                return BridgeResponse.Fail("没有活动文档");
            }

            int docType = doc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请在零件或装配体文档中选中面后再调用");
            }

            var snaps = SelectedFaceNormalReader.Collect(app, doc);
            if (snaps.Count == 0)
            {
                return BridgeResponse.Fail("当前选择集中没有面，请先在图形区选中一个或多个面");
            }

            var rows = snaps.Select(s => new BridgeSelectedFaceNormalRow
            {
                SelectionIndex = s.SelectionIndex,
                SurfaceType = s.SurfaceType,
                AreaMm2 = s.AreaMm2,
                NormalModel = s.NormalModel,
                NormalAssembly = s.NormalAssembly,
                DominantNormalAxis = s.DominantNormalAxis,
                PointOnFaceModelMm = s.PointOnFaceModelMm,
                PointOnFaceAssemblyMm = s.PointOnFaceAssemblyMm,
                ComponentName = s.ComponentName,
                ComponentPath = s.ComponentPath
            }).ToList();

            string docPath = doc.GetPathName()?.Trim() ?? "";
            return new BridgeResponse
            {
                Success = true,
                Message = $"已读取 {rows.Count} 个选中面的法向",
                ActiveDocumentPath = string.IsNullOrEmpty(docPath) ? null : docPath,
                SelectedFaceNormals = rows
            };
        }

        private BridgeResponse ListPartEquationsBridge(BridgeRequest? request)
        {
            string rawPath = ResolvePartDocumentPathFromRequest(request);
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                // 自动取当前活动文档
                rawPath = (GetSwApp()?.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    return BridgeResponse.Fail("documentPath 不能为空，且当前无活动文档");
                }
            }

            BridgeResponse openResp = OpenDocumentBridgeCore(rawPath);
            if (!openResp.Success)
            {
                return openResp;
            }

            ModelDoc2? partDoc = GetSwApp()?.ActiveDoc as ModelDoc2;
            if (partDoc == null
                || (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART
                    && partDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY))
            {
                return BridgeResponse.Fail("打开后活动文档不是零件或装配体");
            }

            string keyword = (request?.Keyword ?? request?.Argument ?? string.Empty).Trim();
            var snaps = EquationModifier.ListPartEquationSnapshots(partDoc, keyword);
            var data = snaps.Select(e => new BridgeEquationInfo
            {
                Part = e.PartDisplayLabel ?? Path.GetFileNameWithoutExtension(rawPath),
                Index = e.EquationIndex + 1,
                Variable = e.VariableName ?? "",
                Value = e.ValueExpression ?? ""
            }).ToList();

            string partPath = partDoc.GetPathName()?.Trim() ?? rawPath;
            return new BridgeResponse
            {
                Success = true,
                Message = $"已列出 {data.Count} 条方程式",
                Equations = data,
                ResolvedPartPath = partPath,
                ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
            };
        }

        private BridgeResponse ApplyPartEquationBridge(BridgeRequest? request)
        {
            string rawPath = ResolvePartDocumentPathFromRequest(request);
            bool rawPathWasAuto = false;
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                // 自动取当前活动文档
                rawPath = (GetSwApp()?.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    return BridgeResponse.Fail("documentPath 不能为空，且当前无活动文档");
                }
                rawPathWasAuto = true;
            }

            string variableName = (request?.EquationVariable ?? string.Empty).Trim();
            string keyword = (request?.Keyword ?? string.Empty).Trim();
            string newValue = (request?.EquationValue ?? string.Empty).Trim();
            double? delta = request?.EquationDelta;
            if (string.IsNullOrWhiteSpace(newValue) && !delta.HasValue)
            {
                ParseEquationArgument(request?.Argument ?? string.Empty, out string parsedVar, out string parsedVal);
                if (string.IsNullOrWhiteSpace(variableName))
                {
                    variableName = parsedVar;
                }

                if (string.IsNullOrWhiteSpace(newValue))
                {
                    newValue = parsedVal;
                }
            }

            if (string.IsNullOrWhiteSpace(newValue) && !delta.HasValue)
            {
                return BridgeResponse.Fail("equationValue 与 equationDelta 至少提供一个");
            }

            SldWorks? swApp = GetSwApp();
            string? activeDocPath = (swApp?.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim();
            BridgeResponse openResp;
            if (rawPathWasAuto && !string.IsNullOrWhiteSpace(activeDocPath)
                && string.Equals(Path.GetFullPath(rawPath).TrimEnd('\\'), Path.GetFullPath(activeDocPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                // 自动获取且就是当前活动文档，无需重新打开
                openResp = BridgeResponse.Ok("已是当前活动文档");
            }
            else
            {
                openResp = OpenDocumentBridgeCore(rawPath);
            }
            if (!openResp.Success)
            {
                return openResp;
            }

            ModelDoc2? partDoc = swApp?.ActiveDoc as ModelDoc2;
            if (partDoc == null
                || (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART
                    && partDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY))
            {
                return BridgeResponse.Fail("打开后活动文档不是零件或装配体");
            }

            string applyMessage = EquationModifier.ApplyPartEquationFromBridge(
                swApp,
                partDoc,
                variableName,
                keyword,
                string.IsNullOrWhiteSpace(newValue) ? null : newValue,
                delta,
                out string appliedVariable,
                out string oldValue,
                out string appliedNewValue);

            bool ok = System.Text.RegularExpressions.Regex.IsMatch(applyMessage, @"成功\s+[1-9]\d*\s*条")
                && applyMessage.IndexOf("失败 0 条", StringComparison.OrdinalIgnoreCase) >= 0;

            string partPath = partDoc.GetPathName()?.Trim() ?? rawPath;
            string msg = ok
                ? $"已改方程式：{appliedVariable} = {oldValue} → {appliedNewValue}（{applyMessage}）"
                : applyMessage;

            // 恢复原活动文档
            if (rawPathWasAuto && !string.IsNullOrWhiteSpace(activeDocPath) && activeDocPath != partPath)
            {
                try
                {
                    ModelDoc2? prevDoc = swApp?.GetOpenDocumentByName(activeDocPath) as ModelDoc2;
                    if (prevDoc != null)
                    {
                        swApp?.ActivateDoc3(prevDoc.GetTitle(), true, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, 0);
                    }
                }
                catch { /* 恢复失败不阻塞 */ }
            }

            return new BridgeResponse
            {
                Success = ok,
                Message = msg,
                ResolvedPartPath = partPath,
                ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
                Equations = new List<BridgeEquationInfo>
                {
                    new BridgeEquationInfo
                    {
                        Part = Path.GetFileNameWithoutExtension(partPath),
                        Variable = appliedVariable,
                        Value = appliedNewValue
                    }
                }
            };
        }

        private BridgeResponse ReloadPluginBridge()
        {
            return RunOnMainThread(() =>
            {
                ForceStopCommandBridgeServer();
                bool ok = PluginHotReload.TryRequestHotReload(out string message);
                try
                {
                    EnsureCommandBridgeRunning();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"reload 后恢复 HTTP 桥失败: {ex.Message}");
                    if (!ok)
                    {
                        StartCommandBridgeServer();
                    }
                }

                // 任务窗格由 Connect 里 BeginInvoke 重建；此处勿再同步 CreateTaskpaneView2（易与 DeleteView 死锁）。
                return ok ? BridgeResponse.Ok(message) : BridgeResponse.Fail(message);
            });
        }

        /// <summary>打开「插件工具」命令筛选弹窗（兼容旧 action 名 ensure_plugin_tools_task_pane）。</summary>
        private BridgeResponse EnsurePluginToolsTaskPaneBridge()
        {
            AddinStudy? core = AddinStudy.Current;
            if (core == null)
            {
                return BridgeResponse.Fail("插件未连接");
            }

            try
            {
                var ctx = AddinStudy.GetMainSynchronizationContext();
                if (ctx != null)
                {
                    ctx.Post(
                        _ =>
                        {
                            try
                            {
                                if (ReferenceEquals(AddinStudy.Current, core))
                                {
                                    core.OpenPluginToolsDialog(out string _);
                                }
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[open_plugin_tools] {ex.Message}");
                            }
                        },
                        null);
                    return BridgeResponse.Ok("已调度打开「插件工具」弹窗");
                }

                return RunOnMainThread(() =>
                    core.OpenPluginToolsDialog(out string message)
                        ? BridgeResponse.Ok(message)
                        : BridgeResponse.Fail(message));
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        private BridgeResponse EditAssemblyComponentBridge(BridgeRequest? request)
        {
            string asmPath = (request?.AssemblyPath ?? request?.DocumentPath ?? request?.Argument ?? string.Empty).Trim();
            string partHint = (request?.PartName ?? request?.Keyword ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(asmPath))
            {
                asmPath = (GetSwApp()?.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim() ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(partHint))
            {
                return BridgeResponse.Fail("partName（零件名关键字）不能为空");
            }

            if (!File.Exists(asmPath))
            {
                return BridgeResponse.Fail($"装配体文件不存在: {asmPath}");
            }

            BridgeResponse openResp = OpenDocumentBridgeCore(asmPath);
            if (!openResp.Success)
            {
                return openResp;
            }

            ModelDoc2? asmModel = GetSwApp()?.ActiveDoc as ModelDoc2;
            if (asmModel == null || asmModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("打开后活动文档不是装配体");
            }

            bool enterEdit = true;
            var r = EditAssemblyComponent.Run(GetSwApp(), asmModel, partHint, enterEdit);
            return new BridgeResponse
            {
                Success = r.Success,
                Message = r.Message,
                ResolvedPartPath = r.ComponentPath,
                ResolvedPartName = r.ComponentName,
                ActiveDocumentPath = r.ActiveDocPath,
            };
        }

        private static BridgeResponse GetPluginHostInfoBridge()
        {
            PluginHotReload.TryGetHostInfo(out string loaderPath, out string? corePath, out string mode);
            string coreStamp = PluginHotReload.FormatBuildStamp(corePath);
            string loaderStamp = PluginHotReload.FormatBuildStamp(loaderPath);
            string pluginVersion = PluginHotReload.FormatInformationalVersion(typeof(AddinStudy).Assembly);
            return new BridgeResponse
            {
                Success = true,
                Message = $"host={mode}; loader={loaderStamp}; core={coreStamp}; version={pluginVersion}",
                PluginHostMode = mode,
                PluginVersion = pluginVersion,
                PluginLoaderPath = loaderPath,
                PluginCorePath = corePath,
                PluginLoaderBuildTime = loaderStamp,
                PluginCoreBuildTime = coreStamp,
            };
        }

        // ───────────────────── AI 方程式能力 Bridge 方法 ─────────────────────

        /// <summary>
        /// 【AiBridge】读取当前活动零件/装配体所有特征的所有尺寸。
        /// </summary>
        private BridgeResponse AiReadAllFeatureDimensionsBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
                return BridgeResponse.Fail("SolidWorks 未连接");

            // 可选打开指定文档
            string docPath = ResolvePartDocumentPathFromRequest(request);
            if (!string.IsNullOrWhiteSpace(docPath))
            {
                BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
                if (!openResp.Success)
                    return openResp;
            }

            ModelDoc2? doc = swApp.ActiveDoc as ModelDoc2;
            if (doc == null)
                return BridgeResponse.Fail("没有打开的文档");

            int docType = doc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("当前活动文档不是零件或装配体");
            }

            var rows = AiEquationService.ReadAllFeatureDimensions(doc);
            var data = rows.Select(r => new BridgeFeatureDimensionRow
            {
                FeatureName = r.FeatureName,
                FeatureTypeName = r.FeatureTypeName,
                DimensionName = r.DimensionName,
                DimensionFullName = r.DimensionFullName,
                ValueMm = r.ValueMm,
                ValueType = r.ValueType,
                DimensionType = r.DimensionType,
                LinkedVariableName = string.IsNullOrEmpty(r.LinkedVariableName) ? null : r.LinkedVariableName
            }).ToList();

            string partPath = doc.GetPathName()?.Trim() ?? "";
            return new BridgeResponse
            {
                Success = true,
                Message = $"已读取 {data.Count} 条特征尺寸",
                FeatureDimensions = data,
                FeatureDimensionCount = data.Count,
                ResolvedPartPath = partPath,
                ResolvedPartName = string.IsNullOrEmpty(partPath) ? "" : Path.GetFileNameWithoutExtension(partPath),
            };
        }

        /// <summary>
        /// 【AiBridge】创建全局变量方程式（弹出 MessageBox 请求用户确认）。
        /// </summary>
        private BridgeResponse AiCreateEquationBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
                return BridgeResponse.Fail("SolidWorks 未连接");

            string docPath = ResolvePartDocumentPathFromRequest(request);
            if (!string.IsNullOrWhiteSpace(docPath))
            {
                BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
                if (!openResp.Success)
                    return openResp;
            }

            ModelDoc2? doc = swApp.ActiveDoc as ModelDoc2;
            if (doc == null)
                return BridgeResponse.Fail("没有打开的文档");

            int docType = doc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("当前活动文档不是零件或装配体");
            }

            string variableName = (request?.VariableName ?? string.Empty).Trim();
            string expression = (request?.Expression ?? string.Empty).Trim();
            bool applyNow = request?.ApplyNow ?? true;

            if (string.IsNullOrWhiteSpace(variableName))
                return BridgeResponse.Fail("variableName 不能为空");
            if (string.IsNullOrWhiteSpace(expression))
                return BridgeResponse.Fail("expression 不能为空");

            var (ok, message, eqIndex) = AiEquationService.CreateEquation(
                doc, variableName, expression, applyNow);

            if (!ok)
                return BridgeResponse.Fail(message);

            return new BridgeResponse
            {
                Success = true,
                Message = message,
                EquationIndex = eqIndex
            };
        }

        /// <summary>
        /// 【AiBridge】将尺寸关联到全局变量（弹出 MessageBox 请求用户确认）。
        /// </summary>
        private BridgeResponse AiLinkDimensionToEquationBridge(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
                return BridgeResponse.Fail("SolidWorks 未连接");

            string docPath = ResolvePartDocumentPathFromRequest(request);
            if (!string.IsNullOrWhiteSpace(docPath))
            {
                BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
                if (!openResp.Success)
                    return openResp;
            }

            ModelDoc2? doc = swApp.ActiveDoc as ModelDoc2;
            if (doc == null)
                return BridgeResponse.Fail("没有打开的文档");

            int docType = doc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocPART
                && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("当前活动文档不是零件或装配体");
            }

           string dimensionFullName = (request?.DimensionFullName ?? string.Empty).Trim();
            string variableName = (request?.VariableName ?? string.Empty).Trim();
            bool applyNow = request?.ApplyNow ?? true;

            // 读取 skipConfirmation 参数（跳过 MessageBox 确认）
            bool confirm = true;
            if (request?.Arguments?["skipConfirmation"] != null
                && bool.TryParse(request.Arguments["skipConfirmation"]!.ToString(), out bool parsedSkip)
                && parsedSkip)
            {
                confirm = false;
            }

            if (string.IsNullOrWhiteSpace(dimensionFullName))
                return BridgeResponse.Fail("dimensionFullName 不能为空");
            if (string.IsNullOrWhiteSpace(variableName))
                return BridgeResponse.Fail("variableName 不能为空");

            var (ok, message, eqIndex) = AiEquationService.LinkDimensionToEquation(
                doc, dimensionFullName, variableName, applyNow, confirm);

            if (!ok)
                return BridgeResponse.Fail(message);

            return new BridgeResponse
            {
                Success = true,
                Message = message,
                EquationIndex = eqIndex
            };
        }

        /// <summary>
        /// 【AiBridge】查询尺寸-方程式关联记忆库。
        /// </summary>
        private BridgeResponse AiListDimensionEquationLinksBridge(BridgeRequest? request)
        {
            try
            {
                string search = (request?.Search ?? request?.Query ?? request?.Keyword ?? string.Empty).Trim();
                string partPath = (request?.PartPath ?? request?.DocumentPath ?? string.Empty).Trim();
                int limit = request?.Limit ?? 500;

                var db = new tools.AiEquationLinkDatabase();
                List<AiEquationLinkRecord> records;

                if (!string.IsNullOrEmpty(partPath))
                {
                    records = db.QueryByPartPath(partPath);
                }
                else
                {
                    records = db.QueryRecent(limit, string.IsNullOrEmpty(search) ? null : search);
                }

                var data = records.Select(r => new BridgeEquationLinkRow
                {
                    Id = r.Id,
                    PartPath = r.PartPath,
                    PartName = r.PartName,
                    FeatureName = r.FeatureName,
                    FeatureTypeName = r.FeatureTypeName,
                    DimensionFullName = r.DimensionFullName,
                    DimensionName = r.DimensionName,
                    DimensionValueMm = r.DimensionValueMm,
                    DimensionType = r.DimensionType,
                    VariableName = r.VariableName,
                    EquationExpression = r.EquationExpression,
                    EquationIndex = r.EquationIndex,
                    CreatedAt = r.CreatedAt,
                    UpdatedAt = r.UpdatedAt
                }).ToList();

                return new BridgeResponse
                {
                    Success = true,
                    Message = $"已查询 {data.Count} 条关联记忆",
                    EquationLinks = data,
                    EquationLinkDbPath = tools.AiEquationLinkDatabase.DefaultDbPath
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"查询关联记忆失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 重命名尺寸（修改显示名称）。
        /// </summary>
        private BridgeResponse RenameDimensionBridge(BridgeRequest? request)
        {
            try
            {
                string docPath = (request?.DocumentPath ?? request?.PartPath ?? string.Empty).Trim();
                string dimFullName = (request?.DimensionFullName ?? request?.VariableName ?? string.Empty).Trim();
                string newName = (request?.VariableName ?? string.Empty).Trim();
                bool applyNow = request?.ApplyNow ?? true;

                // 特殊处理：dimensionFullName 可能在 VariableName 字段里（因为上面 case 里复用）
                if (string.IsNullOrEmpty(dimFullName))
                    dimFullName = request?.Arguments?["dimensionFullName"]?.ToString() ?? "";
                if (!string.IsNullOrEmpty(request?.Arguments?["newName"]?.ToString()))
                    newName = request?.Arguments?["newName"]?.ToString() ?? newName;

                if (string.IsNullOrEmpty(dimFullName))
                    return BridgeResponse.Fail("dimensionFullName 不能为空");
                if (string.IsNullOrEmpty(newName))
                    return BridgeResponse.Fail("newName 不能为空");

                // 获取模型文档
                SldWorks? swApp = GetSwApp();
                ModelDoc2? swModel = null;
                if (!string.IsNullOrEmpty(docPath))
                {
                    swModel = swApp?.GetOpenDocumentByName(docPath) as ModelDoc2;
                }
                if (swModel == null)
                {
                    swModel = swApp?.ActiveDoc as ModelDoc2;
                }

                if (swModel == null)
                    return BridgeResponse.Fail("无法获取活动文档或打开指定文档");

                var (ok, message, resultName) = AiEquationService.RenameDimension(swModel, dimFullName, newName, applyNow);
                return new BridgeResponse
                {
                    Success = ok,
                    Message = message,
                    ResolvedPartPath = swModel.GetPathName(),
                    ResolvedPartName = Path.GetFileNameWithoutExtension(swModel.GetPathName() ?? "")
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"重命名尺寸失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 列出当前活动文档中匹配的固定梁/链条护板零件（装配体取 BOM，零件取自身）。
        /// </summary>
        private BridgeResponse ListFixedBeamPartsBridge(BridgeRequest? request)
        {
            try
            {
                string keyword = CoalesceArg(
                    request?.Keyword,
                    request?.Argument).Trim();
                // 空关键字 → 固定梁 + 链条护板（供下拉选一个）
                string keywordLabel = FixedBeamEquationApplier.FormatPartKeywords(keyword);

                SldWorks? swApp = GetSwApp();
                ModelDoc2? active = swApp?.ActiveDoc as ModelDoc2;
                if (active == null)
                    return BridgeResponse.Fail("当前没有活动文档");

                var candidates = new List<string>();
                int docType = active.GetType();
                if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    candidates = FixedBeamEquationApplier.ListCandidatePartPathsFromAssembly(swApp!, active, keyword);
                }
                else if (docType == (int)swDocumentTypes_e.swDocPART)
                {
                    string path = active.GetPathName() ?? "";
                    string? fileName = Path.GetFileNameWithoutExtension(path);
                    if (!string.IsNullOrEmpty(path)
                        && (FixedBeamEquationApplier.NameMatchesPartKeywords(fileName, keyword)
                            || FixedBeamEquationApplier.NameMatchesPartKeywords(path, keyword)))
                    {
                        candidates.Add(path);
                    }
                }

                var rows = candidates
                    .Select(p => new { path = p, name = Path.GetFileNameWithoutExtension(p) })
                    .ToList();
                var data = new JObject();
                data["fixedBeamPartCandidates"] = JArray.FromObject(rows);
                return new BridgeResponse
                {
                    Success = true,
                    Message = candidates.Count > 0
                        ? $"找到 {candidates.Count} 个固定梁/链条护板候选（关键字 {keywordLabel}）"
                        : $"未找到匹配的固定梁/链条护板（关键字 {keywordLabel}）",
                    Data = data,
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"列出固定梁/链条护板失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 设置尺寸值。
        /// </summary>
        private BridgeResponse SetDimensionValueBridge(BridgeRequest? request)
        {
            try
            {
                string docPath = (request?.DocumentPath ?? request?.PartPath ?? string.Empty).Trim();
                string dimFullName = (request?.DimensionFullName ?? string.Empty).Trim();
                double valueMm = request?.DesignLengthMm ?? 0;
                bool applyNow = request?.ApplyNow ?? true;

                // 从 arguments 读取
                if (request?.Arguments?["valueMm"] != null
                    && double.TryParse(request.Arguments["valueMm"]!.ToString(), out double parsedValue))
                {
                    valueMm = parsedValue;
                }
                if (string.IsNullOrEmpty(dimFullName))
                    dimFullName = request?.Arguments?["dimensionFullName"]?.ToString() ?? "";
                if (request?.Arguments?["dimension"] != null)
                    dimFullName = request.Arguments["dimension"]!.ToString();

                if (string.IsNullOrEmpty(dimFullName))
                    return BridgeResponse.Fail("dimensionFullName 不能为空");
                if (valueMm <= 0)
                    return BridgeResponse.Fail("valueMm 必须大于 0");

                // 获取模型文档
                SldWorks? swApp = GetSwApp();
                ModelDoc2? swModel = null;
                if (!string.IsNullOrEmpty(docPath))
                {
                    swModel = swApp?.GetOpenDocumentByName(docPath) as ModelDoc2;
                }
                if (swModel == null)
                {
                    swModel = swApp?.ActiveDoc as ModelDoc2;
                }

                if (swModel == null)
                    return BridgeResponse.Fail("无法获取活动文档或打开指定文档");

                var (ok, message, resultName) = AiEquationService.SetDimensionValue(swModel, dimFullName, valueMm, applyNow);
                return new BridgeResponse
                {
                    Success = ok,
                    Message = message,
                    ResolvedPartPath = swModel.GetPathName(),
                    ResolvedPartName = Path.GetFileNameWithoutExtension(swModel.GetPathName() ?? "")
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"设置尺寸值失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 【AiBridge】在图形区定位尺寸：选中并缩放到该尺寸（草图未显示时进入草图编辑），并截图回传。
        /// </summary>
        private BridgeResponse ShowDimensionBridge(BridgeRequest? request)
        {
            try
            {
                SldWorks? swApp = GetSwApp();
                if (swApp == null)
                    return BridgeResponse.Fail("SolidWorks 未连接");

                string docPath = ResolvePartDocumentPathFromRequest(request);
                if (!string.IsNullOrWhiteSpace(docPath))
                {
                    BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
                    if (!openResp.Success)
                        return openResp;
                }

                if (swApp.ActiveDoc is not ModelDoc2 doc)
                    return BridgeResponse.Fail("没有打开的文档");
                int docType = doc.GetType();
                if (docType != (int)swDocumentTypes_e.swDocPART
                    && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    return BridgeResponse.Fail("当前活动文档不是零件或装配体");
                }

                string dimFullName = (request?.DimensionFullName ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(dimFullName))
                    dimFullName = request?.Arguments?["dimensionFullName"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(dimFullName))
                    return BridgeResponse.Fail("dimensionFullName 不能为空");

                AiEquationService.AiShowDimensionResult shown =
                    AiEquationService.ShowDimension(doc, dimFullName);
                if (!shown.Ok)
                    return BridgeResponse.Fail(shown.Message);

                var resp = new BridgeResponse
                {
                    Success = true,
                    Message = shown.Message,
                    ResolvedPartPath = doc.GetPathName()?.Trim() ?? "",
                    ResolvedPartName = Path.GetFileNameWithoutExtension(doc.GetPathName() ?? "")
                };

                // 定位后截图回传（前端直接回显，调用日志也可入档）
                string dest = (request?.DestinationPath ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(dest))
                {
                    dest = Path.Combine(
                        @"E:\my_data\sw_screenshots",
                        $"dimension_locate_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                }
                CaptureActiveViewService.Result shot = CaptureActiveViewService.TryCapture(swApp, dest);
                if (shot.Success && !string.IsNullOrEmpty(shot.ScreenshotPath))
                {
                    resp.ScreenshotPath = shot.ScreenshotPath;
                    resp.ScreenshotDataUrl = TryReadPngDataUrl(shot.ScreenshotPath);
                }

                var data = new JObject
                {
                    ["matchLevel"] = shown.MatchLevel,
                    ["featureName"] = shown.FeatureName,
                    ["featureTypeName"] = shown.FeatureTypeName,
                    ["dimensionName"] = shown.DimensionName,
                    ["dimensionFullName"] = shown.DimensionFullName,
                    ["valueText"] = shown.ValueText,
                    ["refPointBox"] = shown.RefPointBox
                };
                resp.Data = data;
                return resp;
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"定位尺寸失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 【AiBridge】尺寸可视化：把当前零件/装配体导出成 GLB（按修改时间缓存），
        /// 并逐尺寸提取标注几何（标注线/参照点/阵列种子面区域，模型空间米），
        /// 前端在 GLB 上画线/画区域显示 AI 预测的尺寸。只读，不改模型。
        /// </summary>
        private BridgeResponse ExportDimensionVisualBridge(BridgeRequest? request)
        {
            return RunOnMainThread(() =>
            {
                try
                {
                    SldWorks? swApp = GetSwApp();
                    if (swApp == null)
                        return BridgeResponse.Fail("SolidWorks 未连接");

                    string docPath = ResolvePartDocumentPathFromRequest(request);
                    if (!string.IsNullOrWhiteSpace(docPath))
                    {
                        BridgeResponse openResp = OpenDocumentBridgeCore(docPath);
                        if (!openResp.Success)
                            return openResp;
                    }

                    if (swApp.ActiveDoc is not ModelDoc2 doc)
                        return BridgeResponse.Fail("没有打开的文档");
                    int docType = doc.GetType();
                    if (docType != (int)swDocumentTypes_e.swDocPART
                        && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        return BridgeResponse.Fail("当前活动文档不是零件或装配体");
                    }

                    List<BridgeDimensionVisualItem>? items = request?.DimensionVisualItems;
                    if (items == null || items.Count == 0)
                    {
                        // 兼容单尺寸调用：dimensions 缺省时退回 dimensionFullName
                        string single = (request?.DimensionFullName ?? request?.Arguments?["dimensionFullName"]?.ToString() ?? "").Trim();
                        if (string.IsNullOrEmpty(single))
                            return BridgeResponse.Fail("dimensions 不能为空（至少一个尺寸）");
                        items = new List<BridgeDimensionVisualItem>
                        {
                            new BridgeDimensionVisualItem { DimensionFullName = single }
                        };
                    }

                    // 模型 GLB：与 export_assembly_glb 同一套原生 SaveAs 缓存策略，零件/装配体通用
                    string modelPath = doc.GetPathName()?.Trim() ?? "";
                    long version = 0;
                    try
                    {
                        if (File.Exists(modelPath)) version = File.GetLastWriteTimeUtc(modelPath).Ticks;
                    }
                    catch { }

                    string root = Path.Combine(
                        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                        "SolidWorksAddinStudy",
                        "dimension_visual_glb");
                    Directory.CreateDirectory(root);
                    string baseName = SafeAssemblyGlbFileName(Path.GetFileNameWithoutExtension(
                        string.IsNullOrEmpty(modelPath) ? "未命名" : modelPath));
                    string glbPath = Path.Combine(root, $"{baseName}_{version:x}.glb");

                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    bool fromCache = File.Exists(glbPath);
                    if (!fromCache)
                    {
                        try
                        {
                            string prefix = baseName + "_";
                            foreach (string stale in Directory.GetFiles(root, prefix + "*.glb"))
                            {
                                if (!string.Equals(stale, glbPath, StringComparison.OrdinalIgnoreCase))
                                {
                                    File.Delete(stale);
                                }
                            }
                        }
                        catch { }

                        int errors = 0, warnings = 0;
                        bool saved = doc.Extension.SaveAs(
                            glbPath,
                            (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                            (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                            null,
                            ref errors,
                            ref warnings);
                        if (!saved || !File.Exists(glbPath))
                        {
                            return BridgeResponse.Fail($"模型 GLB 导出失败（err={errors} warn={warnings}）");
                        }
                    }
                    timer.Stop();

                    var rows = new List<BridgeDimensionVisualRow>();
                    foreach (BridgeDimensionVisualItem? item in items)
                    {
                        string fullName = item?.DimensionFullName?.Trim() ?? "";
                        var row = new BridgeDimensionVisualRow
                        {
                            DimensionFullName = fullName,
                            Label = string.IsNullOrWhiteSpace(item?.Label) ? fullName : item!.Label!.Trim(),
                            ColorHex = string.IsNullOrWhiteSpace(item?.ColorHex) ? "#2563eb" : item!.ColorHex!.Trim(),
                        };
                        if (string.IsNullOrEmpty(fullName))
                        {
                            row.Error = "dimensionFullName 为空";
                            rows.Add(row);
                            continue;
                        }

                        AiEquationService.AiDimensionVisualResult vis =
                            AiEquationService.CollectDimensionVisual(doc, fullName);
                        row.ValueText = vis.ValueText;
                        row.FeatureName = vis.FeatureName;
                        row.MatchLevel = vis.MatchLevel == "" ? "none" : vis.MatchLevel;
                        row.GeometryType = vis.GeometryType;
                        if (vis.Lines.Count > 0) row.Lines = vis.Lines;
                        if (vis.Points.Count > 0) row.Points = vis.Points;
                        if (vis.LabelAnchor != null) row.LabelAnchor = vis.LabelAnchor;
                        if (vis.RegionIndices.Count >= 3)
                        {
                            row.RegionVertices = vis.RegionVertices;
                            row.RegionIndices = vis.RegionIndices;
                        }
                        if (!vis.Ok) row.Error = vis.Message;
                        rows.Add(row);
                    }

                    int drawn = rows.Count(r => r.Lines != null || r.Points != null || r.RegionVertices != null);
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = fromCache
                            ? $"模型 GLB 走缓存；{drawn}/{rows.Count} 个尺寸已提取标注几何（{timer.ElapsedMilliseconds}ms）"
                            : $"已导出模型 GLB 并提取 {drawn}/{rows.Count} 个尺寸的标注几何（{timer.ElapsedMilliseconds}ms）",
                        ResolvedPartPath = modelPath,
                        ResolvedPartName = Path.GetFileNameWithoutExtension(modelPath),
                        DimensionVisualGlbPath = glbPath,
                        DimensionVisualRows = rows,
                    };
                }
                catch (Exception ex)
                {
                    return BridgeResponse.Fail($"尺寸可视化失败：{ex.Message}");
                }
            });
        }

        /// <summary>读取工程图视图 ModelToViewTransform（与 benddim 相同 ArrayData 布局）。</summary>
        private BridgeResponse GetDrawingViewModelToViewMatrixBridge(BridgeRequest? request)
        {
            return RunOnMainThread(() => GetDrawingViewModelToViewMatrixBridgeCore(request));
        }

        private BridgeResponse GetDrawingViewModelToViewMatrixBridgeCore(BridgeRequest? request)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            ModelDoc2? doc = swApp.ActiveDoc as ModelDoc2;
            if (doc == null || doc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return BridgeResponse.Fail("当前活动文档不是工程图");
            }

            var drawingDoc = (DrawingDoc)doc;
            var sheet = (Sheet)drawingDoc.GetCurrentSheet();
            if (sheet == null)
            {
                return BridgeResponse.Fail("无法获取当前图纸");
            }

            object[]? views = (object[])sheet.GetViews();
            if (views == null || views.Length == 0)
            {
                return BridgeResponse.Fail("当前图纸无视图");
            }

            string keyword = (
                request?.Keyword
                ?? request?.Argument
                ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(keyword))
            {
                keyword = "15";
            }

            var names = new List<string>();
            SolidWorks.Interop.sldworks.View? matched = null;
            foreach (object obj in views)
            {
                if (obj is not SolidWorks.Interop.sldworks.View view)
                {
                    continue;
                }

                string name = view.GetName2() ?? string.Empty;
                names.Add(name);
                if (matched == null && name.Contains(keyword))
                {
                    matched = view;
                }
            }

            if (matched == null)
            {
                return BridgeResponse.Fail(
                    $"未找到名称含「{keyword}」的视图；当前图纸视图: {string.Join(" | ", names)}");
            }

            var xform = (MathTransform)matched.ModelToViewTransform;
            if (xform == null)
            {
                return BridgeResponse.Fail("ModelToViewTransform 为空");
            }

            var arr = (double[])xform.ArrayData;
            if (arr == null || arr.Length < 16)
            {
                return BridgeResponse.Fail($"ArrayData 长度异常: {arr?.Length ?? 0}");
            }

            var data = arr.Take(16).Select(v => Math.Round(v, 9)).ToList();
            string orientation = matched.GetOrientationName() ?? string.Empty;
            string matrixText =
                $"| {data[0]:G9} {data[1]:G9} {data[2]:G9} {data[13]:G9} |\r\n" +
                $"| {data[3]:G9} {data[4]:G9} {data[5]:G9} {data[14]:G9} |\r\n" +
                $"| {data[6]:G9} {data[7]:G9} {data[8]:G9} {data[15]:G9} |\r\n" +
                $"| {data[9]:G9} {data[10]:G9} {data[11]:G9} {data[12]:G9} |";

            return new BridgeResponse
            {
                Success = true,
                Message = matrixText,
                ViewName = matched.GetName2(),
                ViewOrientation = orientation,
                ViewTransformArrayData = data,
            };
        }

        private static BridgeResponse ExportPartDrawingDimensionsBomExcelBridge(BridgeRequest? request)
        {
            string excelPath = (request?.ExcelPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(excelPath))
            {
                return BridgeResponse.Fail("excelPath 不能为空");
            }

            int limit = 5000;
            if (request != null && request.Limit.HasValue)
            {
                limit = request.Limit.Value;
            }

            string search = (request?.Search ?? request?.Query ?? string.Empty).Trim();
            if (!PartDrawingDimensionExcelExporter.TryExportBomExcel(
                    excelPath,
                    out string? failureReason,
                    dbPath: null,
                    search: search,
                    limit: limit))
            {
                return BridgeResponse.Fail(failureReason ?? "导出 Excel 失败");
            }

            string normalized = Path.GetFullPath(
                string.Equals(Path.GetExtension(excelPath), ".xlsx", StringComparison.OrdinalIgnoreCase)
                    ? excelPath
                    : Path.ChangeExtension(excelPath, ".xlsx"));

            return new BridgeResponse
            {
                Success = true,
                Message = $"已导出 BOM Excel：{normalized}",
                PartDrawingDimensionExportPath = normalized,
                PartDrawingDimensionDbPath = PartDrawingDimensionDatabase.DefaultDbPath,
            };
        }

        private static BridgeResponse ExportAssemblyRefreshRecordsExcelBridge(BridgeRequest? request)
        {
            string excelPath = (request?.ExcelPath ?? request?.AssemblyRefreshRecordExcelPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(excelPath))
            {
                return BridgeResponse.Fail("excelPath 不能为空");
            }

            int limit = 5000;
            if (request != null && request.Limit.HasValue)
            {
                limit = request.Limit.Value;
            }

            string search = (request?.Search ?? request?.Query ?? string.Empty).Trim();
            if (!AssemblyRefreshRecordExcelExporter.TryExportExcel(
                    excelPath,
                    out string? failureReason,
                    dbPath: null,
                    search: search,
                    limit: limit))
            {
                return BridgeResponse.Fail(failureReason ?? "导出 Excel 失败");
            }

            string normalized = Path.GetFullPath(
                string.Equals(Path.GetExtension(excelPath), ".xlsx", StringComparison.OrdinalIgnoreCase)
                    ? excelPath
                    : Path.ChangeExtension(excelPath, ".xlsx"));

            return new BridgeResponse
            {
                Success = true,
                Message = $"已导出装配体刷新记录 Excel：{normalized}",
                AssemblyRefreshRecordExportPath = normalized,
                AssemblyRefreshRecordDbPath = AssemblyRefreshRecordDatabase.DefaultDbPath,
            };
        }

        private static BridgeResponse BuildMateAnnotationBridgeResponse(AssemblyMateAnnotationSnapshot snapshot)
        {
            List<BridgeRegisteredMateRow> rows = snapshot.Mates
                .Select(m => new BridgeRegisteredMateRow
                {
                    MateName = m.MateName ?? "",
                    MateType = m.MateType ?? "",
                    Alignment = m.Alignment ?? "",
                    MateValue = m.MateValue,
                    MateValueUnit = m.MateValueUnit ?? "",
                    RegisteredAt = m.RegisteredAt.ToUniversalTime().ToString("o"),
                    Entities = m.Entities?.Select(e => new BridgeRegisteredMateEntityRow
                    {
                        ComponentName = e.ComponentName ?? "",
                        ComponentPath = e.ComponentPath ?? "",
                        EntityType = e.EntityType ?? "",
                        RecordMode = e.RecordMode ?? "",
                        BodyName = e.BodyName ?? "",
                        FaceIndex = e.FaceIndex,
                        FaceType = e.FaceType ?? "",
                        WlLabel = e.WlLabel ?? "",
                        WlIterations = e.WlIterations > 0 ? e.WlIterations : 1,
                        Area = e.Area,
                        PointCount = e.Points?.Count ?? 0,
                        Points = e.Points ?? new List<double[]>(),
                        PartCategoryType = e.PartCategoryType ?? "",
                        TopologyRegistered = e.TopologyRegistered,
                        BboxLengthMm = e.BboxLengthMm,
                        BboxWidthMm = e.BboxWidthMm,
                        BboxHeightMm = e.BboxHeightMm
                    }).ToList() ?? new List<BridgeRegisteredMateEntityRow>()
                })
                .ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                AssemblyPath = snapshot.AssemblyPath,
                TemplateId = snapshot.TemplateId,
                TemplateName = snapshot.TemplateName,
                RegisteredMateRows = rows,
                MateAnnotationSnapshotUpdatedAt = snapshot.UpdatedAt,
                SelectedTemplateId = MateAnnotationPublisher.GetSelectedTemplateId()
            };
        }

        /// <summary>请求中止当前可取消命令（与 Esc / <see cref="CommandCancelManager"/> 同源）。</summary>
        private static BridgeResponse CancelCurrentCommandBridge()
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            CommandCancelManager.RequestCancel(app, force: true);
            // 立即结束进度 JSON，避免前端卡在「正在取消 / 正在等待本次刷新进度」；命令侧仍会协作式中止。
            bool finishedPlan = RefreshPlanProgressStore.TryFinishAsCancelled("命令已中止");
            string msg = finishedPlan
                ? "已请求中止当前任务，并结束进度窗口"
                : "已请求中止当前任务";
            return BridgeResponse.Ok(msg);
        }

        /// <summary>
        /// 在 SolidWorks STA 主线程上调用 <see cref="PartDrawingStatusService"/>；持久化不依赖任务窗格。
        /// </summary>
        private BridgeResponse RefreshPartDrawingStatusBridge(BridgeRequest? request = null)
        {
            return RunOnMainThread(() =>
            {
                try
                {
                    CommandCancelManager.Reset();
                    SldWorks? app = GetSwApp();
                    if (app == null)
                    {
                        return BridgeResponse.Fail("SolidWorks 未连接");
                    }

                    // 仅作回退提示：TryResolveAssemblyForRefresh 会优先当前活动装配体窗口
                    string asmHint = (
                        request?.AssemblyPath
                        ?? request?.BoundAssemblyPath
                        ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(asmHint))
                    {
                        asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
                    }
                    if (string.IsNullOrEmpty(asmHint)
                        && PartDrawingStatusPublisher.TryReadLatestParts(out string cachedAsm, out _, out _))
                    {
                        asmHint = cachedAsm?.Trim() ?? "";
                    }

                    ModelDoc2? doc = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                        app,
                        string.IsNullOrEmpty(asmHint) ? null : asmHint,
                        out string resolveErr);
                    if (doc == null)
                    {
                        return BridgeResponse.Fail(
                            string.IsNullOrEmpty(resolveErr)
                                ? "没有打开的文档"
                                : resolveErr);
                    }

                    // 读取 skipConfigWrite 参数（跳过写入配置以加速刷新）
                    bool skipConfigWrite = false;
                    if (request?.Arguments?["skipConfigWrite"] != null
                        && bool.TryParse(request.Arguments["skipConfigWrite"]!.ToString(), out bool parsedSkipCfg)
                        && parsedSkipCfg)
                    {
                        skipConfigWrite = true;
                    }

                    PartDrawingRefreshOutcome outcome = PartDrawingStatusService.RefreshFromAssemblyModel(
                        app, doc, skipConfigWrite: skipConfigWrite);
                    if (!outcome.Ok)
                    {
                        return BridgeResponse.Fail(outcome.ErrorMessage);
                    }

                    var bridgeRows = outcome.Parts.Select(ToBridgePartDrawingRow).ToList();

                    string msg = $"已刷新 {bridgeRows.Count} 条零件出图状态";
                    if (!string.IsNullOrEmpty(outcome.WorkflowSummary))
                    {
                        msg += $"；{outcome.WorkflowSummary}";
                    }

                    return new BridgeResponse
                    {
                        Success = true,
                        Message = msg,
                        AssemblyPath = outcome.AssemblyPath,
                        PartDrawingRows = bridgeRows
                    };
                }
                catch (OperationCanceledException)
                {
                    return BridgeResponse.Fail("任务已中止");
                }
            });
        }

        /// <summary>
        /// 自选下料页「刷新零件 BOM」：按喷漆单位零件BOM（命令 1063）同源粒度采集明细——
        /// 焊接/喷漆装配体整件一行、子件不展开；顺带补缺失缩略图。
        /// 不写 Excel、不写 bom_workflow.db、不写出图状态缓存（与 refresh_part_drawing_status 职责分离）。
        /// </summary>
        private BridgeResponse RefreshPartBomUnitRowsBridge(BridgeRequest? request)
        {
            return RunOnMainThread(() =>
            {
                try
                {
                    CommandCancelManager.Reset();
                    SldWorks? app = GetSwApp();
                    if (app == null)
                    {
                        return BridgeResponse.Fail("SolidWorks 未连接");
                    }

                    string asmHint = (
                        request?.AssemblyPath
                        ?? request?.BoundAssemblyPath
                        ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(asmHint))
                    {
                        asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
                    }

                    ModelDoc2? doc = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                        app,
                        string.IsNullOrEmpty(asmHint) ? null : asmHint,
                        out string resolveErr);
                    if (doc == null)
                    {
                        return BridgeResponse.Fail(
                            string.IsNullOrEmpty(resolveErr) ? "没有打开的文档" : resolveErr);
                    }

                    if (!asm2bom.TryCollectPaintUnitPartBomRowsForBridge(
                            app,
                            doc,
                            out List<asm2bom.PaintUnitBomUnitRowInfo> rows,
                            out string collectErr))
                    {
                        return BridgeResponse.Fail(collectErr);
                    }

                    // 缩略图补齐默认做；前端「快速刷新」传 ensureThumbnails=false，
                    // 渲染后另发 ensure_part_bom_missing_thumbnails 后台补图（新生成缩略图要开零件 SaveBMP，很慢）。
                    bool ensureThumbnails = request?.EnsureThumbnails ?? true;

                    PerfTimingLog.BeginSession("refresh_part_bom_unit_rows", doc.GetPathName()?.Trim() ?? "");
                    var collectSw = System.Diagnostics.Stopwatch.StartNew();
                    string assemblyPath = doc.GetPathName()?.Trim() ?? "";

                    string message;
                    if (ensureThumbnails)
                    {
                        // 列表缩略图依赖统一缩略图库；此处顺带补缺失缩略图（候选含装配树全量，覆盖未入 BOM 行的子件）。
                        var thumbnailCandidates = new List<(string PartPath, string PartName, string Category)>();
                        thumbnailCandidates.AddRange(rows.Select(r => (r.PartPath, r.PartName, r.CategoryGroup)));
                        thumbnailCandidates.AddRange(asm2bom.CollectAllPartThumbnailCandidatesFromAssembly(doc, app));
                        PartDrawingDimensionRecorder.MissingThumbnailsEnsureResult thumbResult =
                            PartDrawingDimensionRecorder.EnsureMissingThumbnails(
                                app,
                                thumbnailCandidates,
                                assemblyPath,
                                doc,
                                CommandCancelManager.ThrowIfCancellationRequested);
                        message = $"已按零件 BOM 粒度刷新 {rows.Count} 行；缩略图：{thumbResult.Summary}";
                    }
                    else
                    {
                        message = $"已按零件 BOM 粒度刷新 {rows.Count} 行（焊接/喷漆装配体整件一行）";
                    }
                    collectSw.Stop();
                    PerfTimingLog.WriteRow(
                        "refresh_part_bom_unit_rows",
                        totalMs: collectSw.ElapsedMilliseconds,
                        note: $"rows={rows.Count}, ensureThumbnails={ensureThumbnails}");

                    return new BridgeResponse
                    {
                        Success = true,
                        Message = message,
                        AssemblyPath = assemblyPath,
                        PartBomUnitRows = rows.Select(ToBridgePartBomUnitRow).ToList(),
                    };
                }
                catch (OperationCanceledException)
                {
                    return BridgeResponse.Fail("任务已中止");
                }
            });
        }

        /// <summary>
        /// <c>calculate_part_quantity</c>：计算零件数量（与「刷新模型」BOM「数量」列同源算法，复用
        /// CollectPartRowsForTaskPaneAsync），并返回数量来源 —— 逐行 BOM 数量 + 装配树实例父链
        /// （压缩实例单列），用于核对「BOM 数量与实际件数不一致」（如 BOM 6 实际 4）。
        /// </summary>
        private BridgeResponse CalculatePartQuantityBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            // 请求字段缺省是 ""（非 null），?? 链会漏：改为取第一个非空白值
            string keyword = new[]
                {
                    request?.PartName,
                    request?.Keyword,
                    request?.Search,
                    request?.Query,
                    request?.Argument,
                    request?.Arguments?["partName"]?.ToString(),
                    request?.Arguments?["keyword"]?.ToString(),
                }
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;
            if (keyword.Length == 0)
            {
                return BridgeResponse.Fail("partName / keyword 不能为空");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(asmHint))
            {
                asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            // 与刷新模型同一装配体解析路径：优先当前活动装配体窗口，再回退绑定/缓存
            ModelDoc2? doc = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (doc == null)
            {
                return BridgeResponse.Fail(
                    string.IsNullOrEmpty(resolveErr) ? "没有打开的文档" : resolveErr);
            }

            // BOM 表插入须在活动装配体上执行（同刷新模型 EnsureAssemblyActiveAfterRefresh 前置）
            PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(app, doc);

            if (!asm2bom.TryCalculatePartQuantityLikeRefreshModel(
                    app,
                    doc,
                    keyword,
                    out asm2bom.PartQuantityCalcResult calc,
                    out string calcErr))
            {
                return BridgeResponse.Fail(calcErr);
            }

            PartDrawingAssemblySelection.EnsureAssemblyActiveAfterRefresh(app, doc);

            int liveTotal = calc.Sources.Sum(s => s.LiveInstancePaths.Count);
            int suppressedTotal = calc.Sources.Sum(s => s.SuppressedInstancePaths.Count);
            string matchNote = calc.ExactMatch ? "精确同名" : "包含匹配";
            string message =
                $"零件「{calc.Keyword}」BOM 数量合计 {calc.TotalQuantity}"
                + $"（刷新模型同源；{calc.Sources.Count} 行来源、{matchNote}；"
                + $"装配树未压缩实例 {liveTotal} 处 / 压缩 {suppressedTotal} 处）";

            return new BridgeResponse
            {
                Success = true,
                Message = message,
                AssemblyPath = calc.AssemblyPath,
                PartQuantity = new BridgePartQuantityInfo
                {
                    AssemblyPath = calc.AssemblyPath,
                    Keyword = calc.Keyword,
                    ExactMatch = calc.ExactMatch,
                    TotalQuantity = calc.TotalQuantity,
                    Sources = calc.Sources.Select(s => new BridgePartQuantitySourceRow
                    {
                        PartName = s.PartName,
                        PartPath = s.PartPath,
                        Category = s.Category,
                        Dimension = s.Dimension,
                        Quantity = s.Quantity,
                        QuantityText = s.QuantityText,
                        LiveInstancePaths = new List<string>(s.LiveInstancePaths),
                        SuppressedInstancePaths = new List<string>(s.SuppressedInstancePaths),
                    }).ToList(),
                },
            };
        }

        /// <summary>
        /// 自选下料页快速刷新后的后台补图：只扫装配树收集缩略图候选并补缺失（不插 BOM 表、不采明细行）。
        /// 响应慢没关系——前端在渲染行之后才发这个 action，完成后按「新生成>0」重试此前失败的缩略图。
        /// </summary>
        private BridgeResponse EnsurePartBomMissingThumbnailsBridge(BridgeRequest? request)
        {
            return RunOnMainThread(() =>
            {
                try
                {
                    CommandCancelManager.Reset();
                    SldWorks? app = GetSwApp();
                    if (app == null)
                    {
                        return BridgeResponse.Fail("SolidWorks 未连接");
                    }

                    string asmHint = (
                        request?.AssemblyPath
                        ?? request?.BoundAssemblyPath
                        ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(asmHint))
                    {
                        asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
                    }

                    ModelDoc2? doc = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                        app,
                        string.IsNullOrEmpty(asmHint) ? null : asmHint,
                        out string resolveErr);
                    if (doc == null)
                    {
                        return BridgeResponse.Fail(
                            string.IsNullOrEmpty(resolveErr) ? "没有打开的文档" : resolveErr);
                    }

                    string assemblyPath = doc.GetPathName()?.Trim() ?? "";
                    var candidates = asm2bom.CollectAllPartThumbnailCandidatesFromAssembly(doc, app);
                    PartDrawingDimensionRecorder.MissingThumbnailsEnsureResult thumbResult =
                        PartDrawingDimensionRecorder.EnsureMissingThumbnails(
                            app,
                            candidates,
                            assemblyPath,
                            doc,
                            CommandCancelManager.ThrowIfCancellationRequested);

                    return new BridgeResponse
                    {
                        Success = true,
                        Message = $"缩略图：{thumbResult.Summary}",
                        AssemblyPath = assemblyPath,
                    };
                }
                catch (OperationCanceledException)
                {
                    return BridgeResponse.Fail("任务已中止");
                }
            });
        }

        private static BridgePartBomUnitRow ToBridgePartBomUnitRow(asm2bom.PaintUnitBomUnitRowInfo r)
        {
            return new BridgePartBomUnitRow
            {
                PartName = r.PartName,
                Quantity = r.Quantity,
                Dimension = r.Dimension,
                CategoryGroup = r.CategoryGroup,
                PaintStatus = r.PaintStatus,
                PaintColor = r.PaintColor,
                SectionName = r.SectionName,
                ChildCount = r.ChildCount,
                PartPath = r.PartPath,
            };
        }

        /// <summary><c>export_assembly_glb</c>：装配体整机型 GLB（SolidWorks 原生 SaveAs，Draco 压缩，节点=组件）。
        /// 缓存在 %AppData%\SolidWorksAddinStudy\assembly_glb，按装配体文件修改时间失效；自选下料页网页端 3D 点选零件用。</summary>
        private BridgeResponse ExportAssemblyGlbBridge(BridgeRequest? request)
        {
            return RunOnMainThread(() =>
            {
                try
                {
                    SldWorks? app = GetSwApp();
                    if (app == null)
                    {
                        return BridgeResponse.Fail("SolidWorks 未连接");
                    }

                    string asmHint = (
                        request?.AssemblyPath
                        ?? request?.BoundAssemblyPath
                        ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(asmHint))
                    {
                        asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
                    }

                    ModelDoc2? doc = PartDrawingAssemblySelection.TryResolveAssemblyForRefresh(
                        app,
                        string.IsNullOrEmpty(asmHint) ? null : asmHint,
                        out string resolveErr);
                    if (doc == null)
                    {
                        return BridgeResponse.Fail(
                            string.IsNullOrEmpty(resolveErr) ? "没有打开的装配体" : resolveErr);
                    }
                    if (doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        return BridgeResponse.Fail("活动文档不是装配体，无法导出整机 GLB");
                    }

                    string assemblyPath = doc.GetPathName()?.Trim() ?? "";
                    long version = 0;
                    try
                    {
                        if (File.Exists(assemblyPath)) version = File.GetLastWriteTimeUtc(assemblyPath).Ticks;
                    }
                    catch { }

                    string root = Path.Combine(
                        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                        "SolidWorksAddinStudy",
                        "assembly_glb");
                    Directory.CreateDirectory(root);
                    string baseName = SafeAssemblyGlbFileName(Path.GetFileNameWithoutExtension(assemblyPath));
                    string path = Path.Combine(root, $"{baseName}_{version:x}.glb");

                    var timer = Stopwatch.StartNew();
                    bool fromCache = File.Exists(path);
                    if (!fromCache)
                    {
                        try
                        {
                            string prefix = baseName + "_";
                            foreach (string stale in Directory.GetFiles(root, prefix + "*.glb"))
                            {
                                if (!string.Equals(stale, path, StringComparison.OrdinalIgnoreCase))
                                {
                                    File.Delete(stale);
                                }
                            }
                        }
                        catch { }

                        int errors = 0, warnings = 0;
                        bool saved = doc.Extension.SaveAs(
                            path,
                            (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                            (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                            null,
                            ref errors,
                            ref warnings);
                        if (!saved || !File.Exists(path))
                        {
                            return BridgeResponse.Fail($"装配体 GLB 导出失败（err={errors} warn={warnings}）");
                        }
                    }
                    timer.Stop();

                    // 装配树全量组件（含嵌套）：网页端把 GLB 节点名映射回 BOM 行时对照用
                    var componentRows = new List<BridgeAssemblyGlbComponentRow>();
                    if (doc is AssemblyDoc asmDoc)
                    {
                        try
                        {
                            // GetComponents(false)=整棵装配树；true 只返回顶层
                            object? comps = asmDoc.GetComponents(false);
                            if (comps is object[] list)
                            {
                                foreach (object item in list)
                                {
                                    if (item is not Component2 comp) continue;
                                    bool isSubAssembly = false;
                                    try
                                    {
                                        isSubAssembly = comp.GetModelDoc2() is ModelDoc2 subDoc
                                            && subDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
                                    }
                                    catch { }
                                    componentRows.Add(new BridgeAssemblyGlbComponentRow
                                    {
                                        ComponentName = comp.Name2?.Trim() ?? "",
                                        ComponentPath = comp.GetPathName()?.Trim() ?? "",
                                        IsSubAssembly = isSubAssembly,
                                    });
                                }
                            }
                        }
                        catch { }
                    }

                    return new BridgeResponse
                    {
                        Success = true,
                        Message = fromCache
                            ? "装配体 GLB 已有缓存，直接复用"
                            : $"已导出装配体 GLB（{componentRows.Count} 个组件，{timer.ElapsedMilliseconds}ms）",
                        AssemblyPath = assemblyPath,
                        AssemblyGlbPath = path,
                        AssemblyGlbComponentRows = componentRows,
                    };
                }
                catch (Exception ex)
                {
                    return BridgeResponse.Fail($"装配体 GLB 导出失败：{ex.Message}");
                }
            });
        }

        private static string SafeAssemblyGlbFileName(string name)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            string result = new string((name ?? "assembly").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
            if (string.IsNullOrEmpty(result)) return "assembly";
            return result.Length > 64 ? result.Substring(0, 64) : result;
        }

        /// <summary>允许人工改写的 BOM 类别（与自动识别产出的 BOM「类别」口径一致）。</summary>
        private static readonly string[] AllowedPartCategoryOverrides =
        {
            "钣金件", "管件", "机加件", "外购件", "组合件", "其他",
        };

        /// <summary><c>set_part_category_override</c>：写入/清除零件类别人工覆盖（bom_workflow.db），不依赖 SolidWorks 文档。</summary>
        private static BridgeResponse SetPartCategoryOverrideBridge(BridgeRequest? request)
        {
            string partName = asm2bom.NormalizeMaterialPrepPartName(request?.PartName);
            if (string.IsNullOrEmpty(partName))
            {
                return BridgeResponse.Fail("partName 不能为空");
            }

            string category = (request?.Category ?? "").Trim();
            if (category.Length > 0
                && !AllowedPartCategoryOverrides.Contains(category, StringComparer.OrdinalIgnoreCase))
            {
                return BridgeResponse.Fail($"不支持的类别「{category}」，可选：{string.Join("、", AllowedPartCategoryOverrides)}（空串清除覆盖）");
            }

            try
            {
                var db = new BomWorkflowDatabase();
                bool ok = db.SetPartCategoryOverride(partName, request?.PartPath ?? "", category);
                // 同进程采集/导出热路径的 3 秒缓存立即失效，保证下一次刷新即生效
                BomWorkflowDatabase.InvalidatePartCategoryOverrideCache();
                if (!ok)
                {
                    return BridgeResponse.Fail("类别覆盖写入失败");
                }

                string message = string.IsNullOrEmpty(category)
                    ? $"已清除 {partName} 的类别覆盖，恢复自动识别"
                    : $"已把 {partName} 类别改为「{category}」，已同步到数据库";
                return new BridgeResponse { Success = true, Message = message };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"类别覆盖写入失败：{ex.Message}");
            }
        }

        /// <summary><c>list_part_category_overrides</c>：读取全部零件类别人工覆盖。</summary>
        private static BridgeResponse ListPartCategoryOverridesBridge()
        {
            try
            {
                List<BomWorkflowPartCategoryOverrideRecord> rows = new BomWorkflowDatabase().ListPartCategoryOverrides();
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    PartCategoryOverrides = rows.Select(r => new BridgePartCategoryOverrideRow
                    {
                        PartName = r.PartName,
                        PartPath = r.PartPath,
                        Category = r.Category,
                        UpdatedAt = r.UpdatedAt,
                    }).ToList(),
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取类别覆盖失败：{ex.Message}");
            }
        }

        /// <summary>Electron「零件出图状态」点行：在装配体中选中对应组件。</summary>
        private BridgeResponse SelectPartDrawingRowBridge(BridgeRequest request)
        {
            string partName = (request?.PartName ?? request?.Argument ?? string.Empty).Trim();
            string asmPath = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
            string partPath = (request?.PartPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(partName))
            {
                return BridgeResponse.Fail("partName 不能为空（可用字段 partName 或 argument）");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string? preferred = string.IsNullOrEmpty(asmPath) ? null : asmPath;
            string? partPathHint = string.IsNullOrEmpty(partPath) ? null : partPath;
            if (PartDrawingAssemblySelection.TrySelectByBomPartName(
                    app,
                    preferred,
                    partName,
                    partPathHint,
                    out string message))
            {
                return BridgeResponse.Ok(message);
            }

            return BridgeResponse.Fail(message);
        }

        /// <summary>零件出图状态页：执行 newdrw（与工具栏命令 1004 一致的路径，不强制重新打开文档）。</summary>
        private BridgeResponse RunPartDrawingNewDrwBridge(BridgeRequest request)
        {
            string partPath = (request?.PartPath ?? request?.DocumentPath ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(partPath))
            {
                return BridgeResponse.Fail("partPath 不能为空");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            ModelDoc2? activeDoc = app.ActiveDoc as ModelDoc2;
            string? activeDocPath = activeDoc?.GetPathName()?.Trim();

            // 复用已打开的零件（与右键 newdrw 一致），路径不匹配时才静默打开
            ModelDoc2? partDoc;
            if (activeDoc != null && activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART
                && string.Equals(activeDocPath, partPath, StringComparison.OrdinalIgnoreCase))
            {
                partDoc = activeDoc;
            }
            else
            {
                // 路径不一致才打开，与右键 newdrw 保持一致
                BridgeResponse openResp = OpenDocumentBridgeCore(partPath);
                if (!openResp.Success)
                {
                    return openResp;
                }
                partDoc = app.ActiveDoc as ModelDoc2;
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return BridgeResponse.Fail("打开后活动文档不是零件");
                }
            }

            string assemblyPath = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
            string? assemblyPathHint = string.IsNullOrEmpty(assemblyPath) ? null : assemblyPath;
            try
            {
                add_name2info.run(partDoc);
                string? bodyName = string.IsNullOrWhiteSpace(request?.BodyName) ? null : request.BodyName.Trim();
                string? bodyKeyword = string.IsNullOrWhiteSpace(request?.BodyKeyword)
                    ? (string.IsNullOrWhiteSpace(request?.Keyword) ? null : request.Keyword.Trim())
                    : request.BodyKeyword.Trim();
                New_drw.run(app, partDoc, assemblyPathHint, bodyName: bodyName, bodyKeyword: bodyKeyword);

                string resolvedPartPath = partDoc.GetPathName()?.Trim() ?? partPath;
                // 即使 newdrw 因前置检查中止，也刷新一次有/无 SLDDRW 状态和检查摘要。
                PartDrawingStatusSync.AfterHasSlddrwCreated(resolvedPartPath, assemblyPathHint);
                PartDrawingStatusSync.AfterDrawingCheckIssue(
                    resolvedPartPath,
                    New_drw.LastCheckErrorForStatus,
                    assemblyPathHint);
                if (!string.IsNullOrWhiteSpace(New_drw.LastAbortReason))
                {
                    return BridgeResponse.Fail(New_drw.LastAbortReason);
                }

                string partLabel = Path.GetFileNameWithoutExtension(resolvedPartPath);
                return BridgeResponse.Ok($"newdrw 完成：{partLabel}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RunPartDrawingNewDrwBridge: {ex}");
                return BridgeResponse.Fail($"newdrw 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// <c>add_part_drawing_info_table</c>：独立调用 newdrw「添加表格」——为零件工程图添加/重建右下角零件信息表
        /// （不重建视图、不重跑标注；多实体逐 sheet、单实体默认链接，镜像备注同步插入）。
        /// 活动文档为工程图时直接反查引用零件；否则按 partPath 打开零件并定位其 SLDDRW。
        /// </summary>
        private BridgeResponse AddPartDrawingInfoTableBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string partPath = (request?.PartPath ?? request?.DocumentPath ?? string.Empty).Trim();
            string assemblyPath = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
            string? assemblyPathHint = string.IsNullOrEmpty(assemblyPath) ? null : assemblyPath;

            ModelDoc2? activeDoc = app.ActiveDoc as ModelDoc2;
            string? activeDocPath = activeDoc?.GetPathName()?.Trim();

            try
            {
                ModelDoc2? partDoc;
                ModelDoc2? drawingModel;
                if (activeDoc != null
                    && activeDoc.GetType() == (int)swDocumentTypes_e.swDocDRAWING
                    && string.IsNullOrEmpty(partPath))
                {
                    // 活动工程图：直接反查引用零件
                    drawingModel = activeDoc;
                    if (!drw2dwg.TryGetReferencedDocument(activeDoc, out ModelDoc2 refDoc) || refDoc == null)
                    {
                        return BridgeResponse.Fail("无法从当前工程图解析引用零件，请传 partPath 后重试");
                    }

                    partDoc = refDoc;
                }
                else
                {
                    if (string.IsNullOrEmpty(partPath))
                    {
                        return BridgeResponse.Fail("partPath 不能为空（或把目标工程图设为活动文档）");
                    }

                    // 复用已打开的零件（与 run_part_drawing_newdrw 一致），路径不匹配时才静默打开
                    if (activeDoc != null
                        && activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART
                        && string.Equals(activeDocPath, partPath, StringComparison.OrdinalIgnoreCase))
                    {
                        partDoc = activeDoc;
                    }
                    else
                    {
                        BridgeResponse openResp = OpenDocumentBridgeCore(partPath);
                        if (!openResp.Success)
                        {
                            return openResp;
                        }

                        partDoc = app.ActiveDoc as ModelDoc2;
                        if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        {
                            return BridgeResponse.Fail("打开后活动文档不是零件");
                        }
                    }

                    string resolvedPartPath = partDoc.GetPathName()?.Trim() ?? partPath;
                    string? drwPath = PartDrawingDimensionRecorder.ResolveDrawingPathWithContext(
                        resolvedPartPath,
                        assemblyPathHint);
                    if (string.IsNullOrWhiteSpace(drwPath) || !File.Exists(drwPath))
                    {
                        return BridgeResponse.Fail($"工程图不存在：{drwPath}，请先执行 run_part_drawing_newdrw 出图。");
                    }

                    if (activeDoc != null
                        && activeDoc.GetType() == (int)swDocumentTypes_e.swDocDRAWING
                        && string.Equals(activeDocPath, drwPath, StringComparison.OrdinalIgnoreCase))
                    {
                        drawingModel = activeDoc;
                    }
                    else
                    {
                        app.OpenDoc(drwPath, (int)swDocumentTypes_e.swDocDRAWING);
                        drawingModel = app.ActiveDoc as ModelDoc2;
                        if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
                        {
                            return BridgeResponse.Fail("打开后活动文档不是工程图");
                        }
                    }
                }

                string? error = New_drw.AddDrawingInfoTables(app, partDoc, drawingModel, assemblyPathHint);
                if (!string.IsNullOrWhiteSpace(error))
                {
                    return BridgeResponse.Fail($"添加信息表失败：{error}");
                }

                string partLabel = Path.GetFileNameWithoutExtension(partDoc.GetPathName()?.Trim() ?? partPath);
                return BridgeResponse.Ok($"信息表已生成：{partLabel}（{drawingModel.GetPathName()?.Trim()}）");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AddPartDrawingInfoTableBridge: {ex}");
                return BridgeResponse.Fail($"添加信息表失败: {ex.Message}");
            }
        }

        private BridgeResponse CreateGuideRollerBridge(BridgeRequest request)
        {
            var app = GetSwApp();
            if (app == null) return BridgeResponse.Fail("SolidWorks 未连接");
            if (request.Arguments?["inspectConnection"]?.Value<bool>() == true)
                return new BridgeResponse { Success = true, Message = "SolidWorks连接诊断", Data = new JObject {
                    ["processId"] = app.GetProcessID(), ["frameHwnd"] = ((Frame)app.Frame()).GetHWndx64(),
                    ["documentCount"] = app.GetDocumentCount(), ["revision"] = app.RevisionNumber(),
                    ["activeTitle"] = (app.IActiveDoc2 as ModelDoc2)?.GetTitle() ?? "" } };
            string path = request.DocumentPath;
            if (string.IsNullOrWhiteSpace(path)) path = request.Arguments?["documentPath"]?.ToString();
            if (string.IsNullOrWhiteSpace(path)) return BridgeResponse.Fail("documentPath 不能为空");
            try
            {
                var data = tools.CreateGuideRoller.Create(app, path, request.Arguments);
                return new BridgeResponse { Success = true, Message = "导向滚轮已建立、核对并保存", Data = data,
                    ActiveDocumentPath = data["documentPath"]?.ToString(), ActiveDocumentExtension = ".sldprt",
                    ActiveDocumentFileName = Path.GetFileName(path) };
            }
            catch (Exception ex) { return BridgeResponse.Fail("导向滚轮建模失败: " + ex); }
        }

        /// <summary>新建六角阶梯轴及两端 ISO 盲螺纹孔。</summary>
        private BridgeResponse CreateHexStepShaftBridge(BridgeRequest request)
        {
            var app = GetSwApp();
            if (app == null) return BridgeResponse.Fail("SolidWorks 未连接");
            string path = request.DocumentPath;
            if (string.IsNullOrWhiteSpace(path)) path = request.Arguments?["documentPath"]?.ToString();
            if (string.IsNullOrWhiteSpace(path)) return BridgeResponse.Fail("documentPath 不能为空");
            try
            {
                var data = tools.CreateHexStepShaft.Create(app, path, request.Arguments);
                return new BridgeResponse { Success = true, Message = "六角阶梯轴及两端螺纹孔已建立并保存", Data = data,
                    ActiveDocumentPath = data["documentPath"]?.ToString(), ActiveDocumentExtension = ".sldprt",
                    ActiveDocumentFileName = Path.GetFileName(path) };
            }
            catch (Exception ex) { return BridgeResponse.Fail("建模失败（保留当前新零件供检查）: " + ex.Message); }
        }

        /// <summary>Feudal3D 特征列表 → 新建零件（基准面+草图+凸台拉伸）。</summary>
        private BridgeResponse Feudal3dBuildModelBridge(BridgeRequest request)
        {
            var app = GetSwApp();
            if (app == null) return BridgeResponse.Fail("SolidWorks 未连接");
            string path = request.DocumentPath;
            if (string.IsNullOrWhiteSpace(path)) path = request.Arguments?["documentPath"]?.ToString();
            if (string.IsNullOrWhiteSpace(path)) return BridgeResponse.Fail("documentPath 不能为空（新零件保存路径）");
            try
            {
                var data = tools.Feudal3dBuildModel.Create(app, path, request.Arguments);
                return new BridgeResponse
                {
                    Success = true,
                    Message = "Feudal3D 模型已在 SolidWorks 生成并保存；" + (data["check"]?.ToString() ?? ""),
                    Data = data,
                    ActiveDocumentPath = data["documentPath"]?.ToString(),
                    ActiveDocumentExtension = ".sldprt",
                    ActiveDocumentFileName = Path.GetFileName(path)
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail("Feudal3D 建模失败（保留当前新零件供检查）: " + ex.Message);
            }
        }

        /// <summary>
        /// Feudal3D 装配 → SolidWorks：按特征列表逐零件建模后组装成装配体。
        /// 参数（arguments）：
        ///   assemblyPath — 新装配体保存路径（.sldasm）
        ///   components — JArray，每项 { id, parentId, partPath, features: Feudal3dFeature[], transformSI: [16] }
        ///   mates — JArray，每项 { name, type, alignment, entities: [{ componentId, type, parametersSI }] }
        /// 流程：1) 为每个非装配组件调用 Feudal3dBuildModel 生成 .sldprt；
        ///       2) 新建空装配体；3) 逐个插入零件并应用变换；4) 添加配合。
        /// </summary>
        private BridgeResponse Feudal3dBuildAssemblyBridge(BridgeRequest request)
        {
            var args = request.Arguments as JObject;
            if (args == null)
                return BridgeResponse.Fail("feudal3d_build_assembly 需要 arguments 参数（含 components / assemblyPath）");

            string assemblyPath = (args["assemblyPath"] ?? args["assemblyPath"] ?? args["path"])?.ToString()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(assemblyPath))
                return BridgeResponse.Fail("assemblyPath 不能为空（新装配体保存路径）");

            var components = args["components"] as JArray;
            if (components == null || components.Count == 0)
                return BridgeResponse.Fail("components 不能为空");

            var mates = args["mates"] as JArray ?? new JArray();
            var warnings = new JArray();
            var builtParts = new List<(string componentId, string partPath, string insertedName, JToken transformSI)>();
            var skipped = new List<string>();

            try
            {
                var swApp = GetSwApp();
                if (swApp == null)
                    return BridgeResponse.Fail("SolidWorks 未连接");

                // 1. 为每个非装配组件建零件
                PluginRuntimeLog.WriteLine($"[feudal3d_build_assembly] 收到 {components.Count} 个组件");
                foreach (var c in components.OfType<JObject>())
                {
                    string compId = c["id"]?.ToString() ?? "";
                    bool isAssembly = c["assembly"]?.Value<bool>() ?? false;
                    var feats = c["features"] as JArray;
                    string partPath = (c["partPath"] ?? c["documentPath"])?.ToString() ?? "";
                    PluginRuntimeLog.WriteLine($"[feudal3d_build_assembly] 组件 {compId}: isAssembly={isAssembly}, featsCount={feats?.Count ?? 0}, partPath={partPath}");

                    if (isAssembly)
                    {
                        skipped.Add(compId + "（子装配，暂不支持）");
                        continue;
                    }
                    if (feats == null || feats.Count == 0)
                    {
                        skipped.Add(compId + "（无特征）");
                        continue;
                    }
                    if (string.IsNullOrEmpty(partPath))
                    {
                        skipped.Add(compId + "（缺少 partPath）");
                        continue;
                    }

                    try
                    {
                        var partArgs = new JObject { ["features"] = feats };
                        if (c["expectedBBoxMm"] != null) partArgs["expectedBBoxMm"] = c["expectedBBoxMm"];
                        PluginRuntimeLog.WriteLine($"[feudal3d_build_assembly] 组件 {compId} 调用 Feudal3dBuildModel.Create: partPath={partPath}, feats={feats.Count}");
                        var partData = tools.Feudal3dBuildModel.Create(swApp, partPath, partArgs);
                        PluginRuntimeLog.WriteLine($"[feudal3d_build_assembly] 组件 {compId} 建模成功: {partData["documentPath"]}");
                        builtParts.Add((compId, partPath, partData["documentPath"]?.ToString() ?? "", c["transformSI"]));
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"[feudal3d_build_assembly] 组件 {compId} 建模异常: {ex.Message}");
                        warnings.Add($"{compId} 建模失败: {ex.Message}");
                    }
                }

                if (builtParts.Count == 0)
                    return BridgeResponse.Fail("没有可建模的零件（全部跳过或失败）");

                // 2. 新建空装配体
                int rc = Create_new_assembly.CreateEmpty(swApp, assemblyPath);
                if (rc != Create_new_assembly.Ok)
                    return BridgeResponse.Fail($"新建装配体失败: {Create_new_assembly.LastCreateEmptyError}");

                string activeAsmPath = Create_new_assembly.LastCreatedAssemblyPath;
                if (string.IsNullOrEmpty(activeAsmPath))
                {
                    var activeDoc = swApp.ActiveDoc as ModelDoc2;
                    activeAsmPath = activeDoc?.GetPathName()?.Trim() ?? assemblyPath;
                }

                // 3. 逐个插入零件
                var insertedMap = new Dictionary<string, string>(); // componentId -> insertedName
                foreach (var (compId, partPath, docPath, transform) in builtParts)
                {
                    var subReq = new BridgeRequest
                    {
                        ComponentPath = docPath,
                        AssemblyPath = activeAsmPath
                    };
                    var insert = InsertAssemblyComponentBridge(subReq);
                    if (!insert.Success)
                    {
                        warnings.Add($"{compId} 插入失败: {insert.Message}");
                        continue;
                    }
                    insertedMap[compId] = insert.InsertedComponentName ?? "";
                }

                // 4. 返回结果
                return new BridgeResponse
                {
                    Success = true,
                    Message = $"Feudal3D 装配已生成：{builtParts.Count} 个零件，{insertedMap.Count} 个已插入，{skipped.Count} 个跳过",
                    AssemblyPath = activeAsmPath,
                    ActiveDocumentPath = activeAsmPath,
                    ActiveDocumentExtension = ".sldasm",
                    ActiveDocumentFileName = Path.GetFileName(activeAsmPath),
                    Data = new JObject
                    {
                        ["assemblyPath"] = activeAsmPath,
                        ["builtCount"] = builtParts.Count,
                        ["insertedCount"] = insertedMap.Count,
                        ["skipped"] = new JArray(skipped),
                        ["warnings"] = warnings,
                        ["insertedMap"] = JObject.FromObject(insertedMap),
                    }
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail("Feudal3D 装配生成失败: " + ex.Message);
            }
        }

        /// <summary>按模板新建空装配体并保存到 documentPath。</summary>
        private BridgeResponse CreateEmptyAssemblyBridge(BridgeRequest request)
        {
            string documentPath = (
                request?.DocumentPath
                ?? request?.AssemblyPath
                ?? request?.Argument
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(documentPath))
            {
                return BridgeResponse.Fail("documentPath 不能为空（新建空装配体的保存路径）");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            int rc = Create_new_assembly.CreateEmpty(app, documentPath);
            switch (rc)
            {
                case Create_new_assembly.Ok:
                {
                    string activePath = Create_new_assembly.LastCreatedAssemblyPath;
                    if (string.IsNullOrWhiteSpace(activePath))
                    {
                        ModelDoc2? active = app.ActiveDoc as ModelDoc2;
                        activePath = active?.GetPathName()?.Trim() ?? documentPath;
                    }
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = $"已新建空装配体：{Path.GetFileName(activePath)}",
                        AssemblyPath = activePath,
                        ActiveDocumentPath = activePath,
                        ActiveDocumentExtension = ".sldasm",
                        ActiveDocumentFileName = Path.GetFileName(activePath)
                    };
                }
                case Create_new_assembly.ErrTemplate:
                    return BridgeResponse.Fail("未找到装配体模板（gb_assembly.asmdot / SOLIDWORKS templates）");
                case Create_new_assembly.ErrSave:
                    return BridgeResponse.Fail(
                        $"无法保存装配体：{documentPath}；{Create_new_assembly.LastCreateEmptyError}");
                default:
                    return BridgeResponse.Fail(
                        $"新建空装配体失败；{Create_new_assembly.LastCreateEmptyError}");
            }
        }

        /// <summary>向已打开装配体插入 .sldprt 或 .sldasm（默认插入到原点）。</summary>
        private BridgeResponse InsertAssemblyComponentBridge(BridgeRequest request)
        {
            string componentPath = (
                request?.ComponentPath
                ?? request?.PartPath
                ?? request?.Argument
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(componentPath))
            {
                return BridgeResponse.Fail("componentPath 不能为空（可用字段 componentPath、partPath 或 argument）");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            if (!AssemblyInsertComponentService.TryInsert(
                    app,
                    assemblyModel,
                    componentPath,
                    0,
                    0,
                    0,
                    out string insertedName,
                    out string insertedPath,
                    out string insertErr))
            {
                return BridgeResponse.Fail(insertErr);
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已插入：{insertedName}",
                AssemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty,
                InsertedComponentName = insertedName,
                InsertedComponentPath = insertedPath
            };
        }

        private BridgeResponse CopyMatedComponentAdjacentBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            string keyword = (
                request?.Keyword
                ?? request?.PartName
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                keyword = "11齿26节";
            }

            // 阶段二：携带 planId = 人工已核对拟安装面，按缓存计划一次性执行。
            string? planId = request?.CopyPlanId?.Trim();
            if (!string.IsNullOrEmpty(planId))
            {
                CopyMatedComponentAdjacentService.Result copy =
                    CopyMatedComponentAdjacentService.ExecuteFromPlan(app, assemblyModel, planId);
                if (!copy.Success)
                {
                    return BridgeResponse.Fail(copy.Message);
                }

                var done = new BridgeResponse
                {
                    Success = true,
                    Message = copy.Message,
                    AssemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty,
                    InsertedComponentName = copy.InsertedComponentName,
                    InsertedComponentPath = copy.AdjacentComponentName
                };
                AttachMateFaceVisual(done, app, assemblyModel, copy.InsertedComponentName, "copy_mated");
                return done;
            }

            // 阶段一：只解析并预览「拟安装面」，绝不插入/改配合；
            // 调用方核对后携带 copyPlanId 重新调用本接口才真正装配。
            CopyMatedComponentAdjacentService.PreviewResult preview =
                CopyMatedComponentAdjacentService.Preview(app, assemblyModel, keyword);
            if (!preview.Success)
            {
                return BridgeResponse.Fail(preview.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = preview.Message,
                AssemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty,
                CopyPlanId = preview.PlanId,
                NeedsConfirmation = true,
                AssemblyPlanLines = preview.PlanLines,
                ScreenshotDataUrl = string.IsNullOrWhiteSpace(preview.ScreenshotDataUrl)
                    ? null
                    : preview.ScreenshotDataUrl
            };
            if (preview.Visualize != null && preview.Visualize.Success)
            {
                FillMateFaceVisual(resp, preview.Visualize);
            }
            return resp;
        }

        private BridgeResponse StaggerChainToLowerSprocketBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            string keyword = (
                request?.Keyword
                ?? request?.PartName
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();

            StaggerChainToLowerSprocketService.Result stagger =
                StaggerChainToLowerSprocketService.TryStagger(app, assemblyModel, keyword);
            if (!stagger.Success)
            {
                return BridgeResponse.Fail(stagger.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = stagger.Message,
                AssemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty,
                InsertedComponentName = stagger.ComponentName
            };
            AttachMateFaceVisual(resp, app, assemblyModel, stagger.ComponentName, "stagger_after");
            return resp;
        }

        private BridgeResponse CaptureActiveViewBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string dest = (
                request?.DestinationPath
                ?? request?.Argument
                ?? string.Empty).Trim();
            CaptureActiveViewService.Result shot = CaptureActiveViewService.TryCapture(app, dest);
            if (!shot.Success)
            {
                return BridgeResponse.Fail(shot.Message);
            }

            return new BridgeResponse
            {
                Success = true,
                Message = shot.Message,
                AssemblyPath = shot.DocumentPath,
                ScreenshotPath = shot.ScreenshotPath
            };
        }

        private BridgeResponse VisualizeMateFacesBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (app.ActiveDoc is not ModelDoc2 model
                || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请先打开装配体");
            }

            string keyword = (
                request?.Keyword
                ?? request?.PartName
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();

            VisualizeMateFacesService.Result vis =
                VisualizeMateFacesService.TryVisualize(app, model, keyword, "visualize_mate_faces");
            if (!vis.Success)
            {
                return BridgeResponse.Fail(vis.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = vis.Message,
                AssemblyPath = vis.DocumentPath
            };
            FillMateFaceVisual(resp, vis);
            return resp;
        }

        private static List<string> ResolvePlannedMateNames(BridgeRequest? request)
        {
            return ResolveMateNamesFromRequest(request);
        }

        private static Dictionary<string, string> ParsePlannedMateReplacements(BridgeRequest? request)
        {
            var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in request?.Replacements
                ?? Enumerable.Empty<KeyValuePair<string, string>>())
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                {
                    replacements[kv.Key.Trim()] = kv.Value.Trim();
                }
            }
            if (replacements.Count == 0 && request?.Arguments?["replacements"] is JObject obj)
            {
                foreach (KeyValuePair<string, JToken?> kv in obj)
                {
                    string? value = kv.Value?.ToString();
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(value))
                    {
                        replacements[kv.Key.Trim()] = value.Trim();
                    }
                }
            }
            return replacements;
        }

        private BridgeResponse VisualizePlannedMateFacesBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (app.ActiveDoc is not ModelDoc2 model
                || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请先打开装配体");
            }

            List<string> mateNames = ResolvePlannedMateNames(request);
            var replacements = ParsePlannedMateReplacements(request);
            if (mateNames.Count == 0)
            {
                return BridgeResponse.Fail("mateNames 不能为空：请指定要预览的配合名，如 重合158");
            }
            if (replacements.Count == 0)
            {
                return BridgeResponse.Fail("replacements 不能为空：请给源组件短名→目标组件短名映射，如 {\"11齿26节-21\":\"11齿26节-22\"}");
            }

            string keyword = (
                request?.Keyword
                ?? request?.PartName
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();

            VisualizeMateFacesService.PlannedMateVisualResult planned =
                VisualizeMateFacesService.TryVisualizePlannedMates(app, model, mateNames, replacements, keyword);
            if (!planned.Success || planned.Visual == null)
            {
                return BridgeResponse.Fail(planned.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = planned.Message,
                AssemblyPath = planned.Visual.DocumentPath,
                AssemblyPlanLines = planned.PlanLines
            };
            FillMateFaceVisual(resp, planned.Visual);
            return resp;
        }

        private BridgeResponse AddPlannedMateBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (app.ActiveDoc is not ModelDoc2 model
                || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请先打开装配体");
            }

            List<string> mateNames = ResolvePlannedMateNames(request);
            var replacements = ParsePlannedMateReplacements(request);
            if (mateNames.Count == 0)
            {
                return BridgeResponse.Fail("mateNames 不能为空：请指定源配合名，如 重合158");
            }
            if (replacements.Count == 0)
            {
                return BridgeResponse.Fail("replacements 不能为空：请给源组件短名→目标组件短名映射，如 {\"11齿26节-21\":\"11齿26节-22\",\"滚筒08A-1-双塔-17\":\"滚筒08A-1-双塔-16@同向\"}");
            }

            AddPlannedMateService.Result added =
                AddPlannedMateService.Add(app, model, mateNames, replacements);
            if (!added.Success)
            {
                return BridgeResponse.Fail(added.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = added.Message,
                AssemblyPath = model.GetPathName()?.Trim() ?? string.Empty,
                AssemblyPlanLines = added.MateResults
            };

            string keyword = (
                request?.Keyword
                ?? request?.PartName
                ?? request?.Search
                ?? request?.Query
                ?? string.Empty).Trim();
            if (keyword.Length > 0)
            {
                // 与 copy_mated / stagger 一致：成功后自动采样一条配合面历史（source=add_planned_mate）。
                AttachMateFaceVisual(resp, app, model, keyword, "add_planned_mate");
            }
            return resp;
        }

        private BridgeResponse DeleteMateBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            if (app.ActiveDoc is not ModelDoc2 model
                || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return BridgeResponse.Fail("请先打开装配体");
            }

            List<string> mateNames = ResolveMateNamesFromRequest(request);
            if (mateNames.Count == 0)
            {
                return BridgeResponse.Fail("mateNames 不能为空：请指定要删除的配合名，如 重合159");
            }

            var results = new List<string>();
            int deleted = 0;
            foreach (string name in mateNames)
            {
                bool ok = false;
                try { ok = MateAnnotationRestorer.TryDeleteMateFeatureByName(model, name); }
                catch { ok = false; }
                results.Add(ok ? $"OK 已删除 {name}" : $"删除失败/未找到 {name}");
                if (ok) deleted++;
            }

            if (deleted > 0)
            {
                try { model.EditRebuild3(); } catch { }
                try
                {
                    int errors = 0;
                    int warnings = 0;
                    model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
                }
                catch { }
            }

            return new BridgeResponse
            {
                Success = deleted > 0,
                Message = $"已删除 {deleted}/{mateNames.Count} 条配合：{string.Join("；", results)}",
                AssemblyPath = model.GetPathName()?.Trim() ?? string.Empty,
                AssemblyPlanLines = results
            };
        }

        private BridgeResponse CaptureMateFaceViewsBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null) return BridgeResponse.Fail("SolidWorks 未连接");
            if (app.ActiveDoc is not ModelDoc2 model || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                return BridgeResponse.Fail("请先打开装配体");
            string keyword = (request?.Keyword ?? request?.PartName ?? request?.Search ?? request?.Query ?? "").Trim();
            VisualizeMateFacesService.Result views = VisualizeMateFacesService.CaptureMateViews(app, model, keyword);
            if (!views.Success) return BridgeResponse.Fail(views.Message);
            var response = new BridgeResponse { Success = true, Message = views.Message, AssemblyPath = views.DocumentPath };
            FillMateFaceVisual(response, views);
            return response;
        }

        private BridgeResponse ProbeMateMeshExportBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null) return BridgeResponse.Fail("SolidWorks 未连接");
            if (app.ActiveDoc is not ModelDoc2 model || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                return BridgeResponse.Fail("请先打开装配体");
            string keyword = (request?.Keyword ?? request?.PartName ?? request?.Search ?? request?.Query ?? "").Trim();
            string message = VisualizeMateFacesService.ProbeFullComponentStl(app, model, keyword);
            bool failed = message.IndexOf("失败", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("异常", StringComparison.OrdinalIgnoreCase) >= 0;
            return failed
                ? BridgeResponse.Fail(message)
                : new BridgeResponse { Success = true, Message = message, AssemblyPath = model.GetPathName() ?? "" };
        }

        private static void FillMateFaceVisual(BridgeResponse resp, VisualizeMateFacesService.Result vis)
        {
            if (resp == null || vis == null || !vis.Success)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(vis.PreviewPng))
            {
                resp.ScreenshotPath = vis.PreviewPng;
                try
                {
                    if (File.Exists(vis.PreviewPng) && new FileInfo(vis.PreviewPng).Length <= 4 * 1024 * 1024)
                    {
                        resp.ScreenshotDataUrl = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(vis.PreviewPng));
                    }
                }
                catch { /* 截图路径仍可供桌面端读取 */ }
            }

            if (!string.IsNullOrWhiteSpace(vis.HistoryId))
            {
                resp.MateFaceVisualHistoryId = vis.HistoryId;
            }

            if (vis.PartPngs != null && vis.PartPngs.Count > 0)
            {
                resp.MateFaceVisualPartPngs = vis.PartPngs.Select(p => new BridgeMateFaceVisualPartPngRow
                {
                    ComponentName = p.ComponentName,
                    PreviewPng = p.PreviewPng,
                    FaceCount = p.FaceCount
                }).ToList();
            }

            resp.MateFaceVisualRows = vis.Rows.Select(r => new BridgeMateFaceVisualRow
            {
                MateName = r.MateName,
                MateType = r.MateType,
                ComponentName = r.ComponentName,
                ComponentPath = r.ComponentPath,
                EntityType = r.EntityType,
                ColorHex = r.ColorHex,
                Colored = false,
                PointCount = r.PointCount,
                Points = r.Points ?? new List<double[]>(),
                MeshVertices = r.MeshVertices ?? new List<double[]>(),
                MeshIndices = r.MeshIndices ?? new List<int>(),
                Loops = (r.Loops ?? new List<VisualizeMateFacesService.LoopRow>())
                    .Select(l => new BridgeMateFaceLoopRow
                    {
                        IsOuter = l.IsOuter,
                        Points = l.Points ?? new List<double[]>()
                    }).ToList()
            }).ToList();
            resp.MateFaceVisualPreviews = (vis.MatePreviews ?? new List<VisualizeMateFacesService.MatePreview>())
                .Select(p => new BridgeMateFacePreviewRow
                {
                    MateName = p.MateName,
                    MateType = p.MateType,
                    ComponentNames = p.ComponentNames ?? new List<string>(),
                    HighlightedComponent = p.HighlightedComponent,
                    ScreenshotDataUrl = TryReadPngDataUrl(p.ScreenshotPath)
                })
                .Where(p => !string.IsNullOrEmpty(p.ScreenshotDataUrl))
                .ToList();
            resp.AssemblyComponentPointClouds = vis.BackgroundClouds.Select(c => new BridgeAssemblyComponentPointCloudRow
            {
                ComponentName = c.ComponentName,
                ComponentPath = c.ComponentPath,
                GlbPath = string.IsNullOrWhiteSpace(c.GlbPath) ? null : c.GlbPath,
                Points = c.Points ?? new List<double[]>(),
                BodyPointGroups = c.BodyPointGroups != null && c.BodyPointGroups.Count > 0
                    ? c.BodyPointGroups
                    : null,
                PointCount = c.Points?.Count ?? 0,
                IsAnnotated = false,
                MeshVertices = c.MeshVertices != null && c.MeshVertices.Count > 0 ? c.MeshVertices : null,
                MeshIndices = c.MeshIndices != null && c.MeshIndices.Count >= 3 ? c.MeshIndices : null
            }).ToList();
        }

        private static string TryReadPngDataUrl(string path)
        {
            try
            {
                return File.Exists(path) && new FileInfo(path).Length <= 4 * 1024 * 1024
                    ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(path))
                    : "";
            }
            catch { return ""; }
        }

        private static void AttachMateFaceVisual(
            BridgeResponse resp,
            SldWorks app,
            ModelDoc2 model,
            string keyword,
            string source)
        {
            if (resp == null || app == null || model == null || string.IsNullOrWhiteSpace(keyword))
            {
                return;
            }

            try
            {
                VisualizeMateFacesService.Result vis =
                    VisualizeMateFacesService.TryVisualize(app, model, keyword, source);
                if (!vis.Success)
                {
                    return;
                }

                FillMateFaceVisual(resp, vis);
                if (!string.IsNullOrWhiteSpace(vis.HistoryId))
                {
                    resp.Message = (resp.Message ?? "").TrimEnd('。', '；')
                        + "；已存配合面历史 " + vis.HistoryId;
                }
            }
            catch
            {
                // 历史失败不阻断配合
            }
        }

        private static BridgeResponse ListMateFaceVisualsBridge(BridgeRequest? request)
        {
            string kw = (request?.Keyword ?? request?.Search ?? request?.Query ?? string.Empty).Trim();
            int limit = request?.Limit ?? 40;
            List<MateFaceVisualHistoryStore.Record> rows = MateFaceVisualHistoryStore.List(kw, limit);
            return new BridgeResponse
            {
                Success = true,
                Message = rows.Count == 0 ? "还没有配合面历史" : $"配合面历史 {rows.Count} 条",
                MateFaceVisualHistoryRows = rows.Select(r => new BridgeMateFaceVisualHistoryRow
                {
                    Id = r.Id,
                    CreatedAt = r.CreatedAt,
                    Source = r.Source,
                    Keyword = r.Keyword,
                    AssemblyPath = r.AssemblyPath,
                    PreviewPng = r.PreviewPng,
                    EntityCount = r.EntityCount,
                    Summary = r.Summary,
                    PartPngs = (r.PartPngs ?? new List<MateFaceVisualHistoryStore.PartPng>())
                        .Select(p => new BridgeMateFaceVisualPartPngRow
                        {
                            ComponentName = p.ComponentName,
                            PreviewPng = p.PreviewPng,
                            FaceCount = p.FaceCount
                        }).ToList()
                }).ToList()
            };
        }

        private static BridgeResponse ReadMateFaceVisualBridge(BridgeRequest? request)
        {
            string id = (
                request?.Argument
                ?? request?.Keyword
                ?? request?.Query
                ?? string.Empty).Trim();
            if (!MateFaceVisualHistoryStore.TryLoad(id, out VisualizeMateFacesService.Result vis, out _))
            {
                return BridgeResponse.Fail(vis.Message);
            }

            var resp = new BridgeResponse
            {
                Success = true,
                Message = vis.Message,
                AssemblyPath = vis.DocumentPath
            };
            FillMateFaceVisual(resp, vis);
            return resp;
        }

        private BridgeResponse PackAssemblyBridge(BridgeRequest? request)
        {
            string destinationPath = (
                request?.DestinationPath
                ?? request?.Argument
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(destinationPath))
            {
                return BridgeResponse.Fail("destinationPath 不能为空（可用字段 destinationPath 或 argument）");
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                return BridgeResponse.Fail(resolveErr);
            }

            if (!AssemblyPackAndGoService.TryPack(
                    app,
                    assemblyModel,
                    destinationPath,
                    out int fileCount,
                    out string resolvedDestination,
                    out string packErr))
            {
                return BridgeResponse.Fail(packErr);
            }

            return new BridgeResponse
            {
                Success = true,
                Message = $"已打包 {fileCount} 个文件到 {resolvedDestination}",
                AssemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty,
                PackAndGoDestinationPath = resolvedDestination,
                PackAndGoFileCount = fileCount
            };
        }

        /// <summary>
        /// 在当前装配体所在目录创建同名子文件夹，单一文件夹模式 Pack and Go；
        /// 可选复制同级「钣金」「方管」目录。缺其中一个目录仍打包成功。
        /// </summary>
        private BridgeResponse PackModelBridge(BridgeRequest? request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                PluginRuntimeLog.BeginEntry("SolidWorks", "打包模型");
                try
                {
                    PluginRuntimeLog.WriteLine("[pack_model] 失败：SolidWorks 未连接");
                }
                finally
                {
                    PluginRuntimeLog.EndEntry(false);
                }

                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            ModelDoc2? assemblyModel = PartDrawingAssemblySelection.TryResolveOpenAssembly(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out string resolveErr);
            if (assemblyModel == null)
            {
                PluginRuntimeLog.BeginEntry("SolidWorks", "打包模型", asmHint);
                try
                {
                    PluginRuntimeLog.WriteLine("[pack_model] 无法解析装配体：" + resolveErr);
                }
                finally
                {
                    PluginRuntimeLog.EndEntry(false);
                }

                return BridgeResponse.Fail(resolveErr);
            }

            AssemblyPackAndGoService.PackModelOperationResult result =
                AssemblyPackAndGoService.ExecutePackModel(
                    app,
                    assemblyModel,
                    request?.CopySheetAndTubeFolders == true,
                    request?.CompressToZip == true);

            if (!result.Success)
            {
                BridgeAutomationContext.NotifyUser(app, "打包模型失败：" + result.Message);
                return BridgeResponse.Fail(result.Message);
            }

            string missingNotice = AssemblyPackAndGoService.FormatMissingFoldersNotice(result.MissingFolders);
            if (!string.IsNullOrEmpty(missingNotice))
            {
                BridgeAutomationContext.NotifyUser(app, missingNotice);
            }
            else if (result.CopyErrors.Count > 0)
            {
                BridgeAutomationContext.NotifyUser(
                    app,
                    "模型已打包。复制钣金/方管时出错：" + string.Join("；", result.CopyErrors));
            }

            if (!string.IsNullOrWhiteSpace(result.ZipError))
            {
                BridgeAutomationContext.NotifyUser(app, "模型已打包，但压缩 zip 失败：" + result.ZipError);
            }

            return new BridgeResponse
            {
                Success = true,
                Message = result.Message,
                AssemblyPath = result.AssemblyPath,
                PackAndGoDestinationPath = result.DestinationFolder,
                PackAndGoFileCount = result.FileCount,
                CopiedOutputFolders = result.CopiedFolders.Count > 0
                    ? new List<string>(result.CopiedFolders)
                    : null,
                MissingOutputFolders = result.MissingFolders.Count > 0
                    ? new List<string>(result.MissingFolders)
                    : null,
                ZipPath = string.IsNullOrWhiteSpace(result.ZipPath) ? null : result.ZipPath
            };
        }

        /// <summary>当前 SolidWorks 活动文档若为已保存装配体，返回其完整路径（响应 assemblyPath）。</summary>
        private BridgeResponse GetActiveAssemblyPathBridge()
        {
            try
            {
                if (!AiActiveAssemblyContext.TryGetActiveSavedAssemblyPath(GetSwApp(), out string p, out string err))
                {
                    return BridgeResponse.Fail(err);
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    AssemblyPath = p
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        /// <summary>AI 专用：返回当前活动已保存装配体的显示用文件名与完整路径（响应 assemblyName、assemblyPath）。</summary>
        private BridgeResponse GetActiveAssemblyNameBridge()
        {
            try
            {
                if (!AiActiveAssemblyContext.TryGetActiveSavedAssemblyPath(GetSwApp(), out string p, out string err))
                {
                    return BridgeResponse.Fail(err);
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    AssemblyPath = p,
                    AssemblyName = AiActiveAssemblyContext.AssemblyFileNameFromPath(p)
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        /// <summary>当前活动文档为已保存的零件、装配或工程图时返回路径与扩展名。</summary>
        private BridgeResponse GetActiveDocumentPathBridge()
        {
            try
            {
                if (!AiActiveDocumentContext.TryGetActiveSavedSwModelPath(
                        GetSwApp(),
                        out string p,
                        out string ext,
                        out string err))
                {
                    return BridgeResponse.Fail(err);
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    ActiveDocumentPath = p,
                    ActiveDocumentExtension = ext,
                    ActiveDocumentFileName = Path.GetFileName(p)
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        /// <summary>
        /// 用两头模拟装配体生成指定齿数/节数的 SLDPRT，并插入调用前的当前装配体。
        /// 已存在同名文件时直接复用，不改写模板或旧文件。
        /// </summary>
        private BridgeResponse CreateDrumSurfacePartAndInsertBridge(BridgeRequest request)
        {
            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string templatePath = (request.TemplateAssemblyPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
            {
                return BridgeResponse.Fail($"两头模拟模板不存在：{templatePath}");
            }

            int teeth = request.Teeth ?? 0;
            int links = request.Links ?? 0;
            if (teeth != 11 && teeth != 14)
            {
                return BridgeResponse.Fail("teeth 必须是 11 或 14");
            }
            if (links <= 0)
            {
                return BridgeResponse.Fail("links 必须是正整数");
            }
            if (!request.CenterDistanceMm.HasValue || request.CenterDistanceMm.Value <= 0)
            {
                return BridgeResponse.Fail("centerDistanceMm 必须是正数");
            }

            string activeAssemblyPath = (request.ActiveAssemblyPath ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(activeAssemblyPath))
            {
                ModelDoc2? activeDoc = app.ActiveDoc as ModelDoc2;
                if (activeDoc != null
                    && activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    activeAssemblyPath = activeDoc.GetPathName()?.Trim() ?? string.Empty;
                }
            }
            if (string.IsNullOrWhiteSpace(activeAssemblyPath) || !File.Exists(activeAssemblyPath))
            {
                return BridgeResponse.Fail("请先打开并保存当前目标装配体");
            }

            string? outputDir = Path.GetDirectoryName(templatePath);
            if (string.IsNullOrWhiteSpace(outputDir))
            {
                return BridgeResponse.Fail("无法解析模板所在文件夹");
            }
            string outputPath = Path.Combine(outputDir, $"{teeth}齿{links}节.SLDPRT");
            bool reused = File.Exists(outputPath);

            if (!reused)
            {
                BridgeResponse openTemplate = OpenDocumentBridgeCore(templatePath);
                if (!openTemplate.Success)
                {
                    return openTemplate;
                }

                ModelDoc2? templateDoc = app.ActiveDoc as ModelDoc2;
                if (templateDoc == null
                    || templateDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    return BridgeResponse.Fail("模板打开后不是装配体");
                }

                double centerDistanceMm = request.CenterDistanceMm.Value;
                List<AiFeatureDimensionRow> dimensions = AiEquationService.ReadAllFeatureDimensions(templateDoc);
                var centerDimension = dimensions
                    .FirstOrDefault(row => string.Equals(row.DimensionName, "中心距", StringComparison.OrdinalIgnoreCase));
                if (centerDimension == null)
                {
                    return BridgeResponse.Fail("模板装配体中未找到尺寸名称「中心距」");
                }

                var dimensionResult = AiEquationService.SetDimensionValue(
                    templateDoc,
                    centerDimension.DimensionFullName,
                    centerDistanceMm,
                    applyNow: false);
                if (!dimensionResult.ok)
                {
                    return BridgeResponse.Fail($"修改模板尺寸「中心距」失败：{dimensionResult.message}");
                }

                var linksDimension = dimensions
                    .FirstOrDefault(row => string.Equals(row.DimensionName, "节数", StringComparison.OrdinalIgnoreCase));
                if (linksDimension == null)
                {
                    // 兼容当前模板尚未重命名的链阵列节数尺寸：链阵列1 的 D1 是阵列数量。
                    linksDimension = dimensions.FirstOrDefault(row =>
                        row.FeatureName.IndexOf("链阵列", StringComparison.OrdinalIgnoreCase) >= 0
                        && string.Equals(row.DimensionName, "D1", StringComparison.OrdinalIgnoreCase)
                        && row.DimensionType == 13);
                }
                if (linksDimension == null)
                {
                    return BridgeResponse.Fail("模板装配体中未找到尺寸名称「节数」");
                }

                var linksResult = AiEquationService.SetDimensionValue(
                    templateDoc,
                    linksDimension.DimensionFullName,
                    links,
                    applyNow: false);
                if (!linksResult.ok)
                {
                    return BridgeResponse.Fail($"修改模板尺寸「节数」失败：{linksResult.message}");
                }

                templateDoc.EditRebuild3();
                templateDoc.ClearSelection2(true);
                app.SetUserPreferenceIntegerValue(
                    (int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions,
                    (int)swSaveAsmAsPartOptions_e.swSaveAsmAsPart_ExteriorFaces);
                int saveErrors = 0;
                int saveWarnings = 0;
                bool saveOk = templateDoc.Extension.SaveAs(
                    outputPath,
                    (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                    null,
                    ref saveErrors,
                    ref saveWarnings);
                if (!saveOk || saveErrors != 0 || !File.Exists(outputPath) || new FileInfo(outputPath).Length <= 0)
                {
                    return BridgeResponse.Fail($"导出 SLDPRT 失败：saveOk={saveOk}，错误={saveErrors}，警告={saveWarnings}");
                }

                string templateTitle = templateDoc.GetTitle()?.Trim() ?? Path.GetFileName(templatePath);
                app.CloseDoc(templateTitle);
            }

            BridgeResponse openAssembly = OpenDocumentBridgeCore(activeAssemblyPath);
            if (!openAssembly.Success)
            {
                return openAssembly;
            }
            BridgeResponse insert = InsertAssemblyComponentBridge(new BridgeRequest
            {
                ComponentPath = outputPath,
                AssemblyPath = activeAssemblyPath
            });
            if (!insert.Success)
            {
                return BridgeResponse.Fail($"SLDPRT 已生成但导入当前装配体失败：{insert.Message}");
            }

            return new BridgeResponse
            {
                Success = true,
                Message = reused
                    ? $"已复用并导入：{outputPath}（中心距参数弧长 {request.CenterDistanceMm.Value.ToString("0.0", CultureInfo.InvariantCulture)} mm）"
                    : $"已按中心距参数弧长 {request.CenterDistanceMm.Value.ToString("0.0", CultureInfo.InvariantCulture)} mm 导出并导入：{outputPath}",
                ResolvedPartPath = outputPath,
                InsertedComponentName = insert.InsertedComponentName,
                InsertedComponentPath = outputPath,
                AssemblyPath = activeAssemblyPath
            };
        }

        /// <summary>
        /// 打开磁盘上的 SolidWorks 文档并激活（供 AI / HTTP 桥：<c>open_document</c>）。
        /// </summary>
        private BridgeResponse OpenDocumentBridge(BridgeRequest request)
        {
            string path = (
                request.DocumentPath
                ?? request.PartPath
                ?? request.ComponentPath
                ?? request.Argument
                ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return BridgeResponse.Fail("documentPath 不能为空");
            }

            return RunOnMainThread(() => OpenDocumentBridgeCore(path));
        }

        private BridgeResponse OpenDocumentBridgeCore(string rawPath)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            string path;
            try
            {
                path = Path.GetFullPath(rawPath.Trim());
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"路径无效: {ex.Message}");
            }

            if (!File.Exists(path))
            {
                return BridgeResponse.Fail($"文件不存在: {path}");
            }

            string ext = Path.GetExtension(path);
            int docType;
            if (ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                docType = (int)swDocumentTypes_e.swDocPART;
            }
            else if (ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                docType = (int)swDocumentTypes_e.swDocASSEMBLY;
            }
            else if (ext.Equals(".slddrw", StringComparison.OrdinalIgnoreCase))
            {
                docType = (int)swDocumentTypes_e.swDocDRAWING;
            }
            else
            {
                return BridgeResponse.Fail("仅支持 .sldprt / .sldasm / .slddrw");
            }

            try
            {
                ModelDoc2? existing = swApp.GetOpenDocumentByName(path) as ModelDoc2;
                if (existing == null)
                {
                    int openErrors = 0;
                    int openWarnings = 0;
                    existing = swApp.OpenDoc6(
                        path,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref openErrors,
                        ref openWarnings) as ModelDoc2;
                    if (existing == null)
                    {
                        return BridgeResponse.Fail(
                            $"无法打开文档（errors={openErrors}, warnings={openWarnings}）: {path}");
                    }
                }

                string title = existing.GetTitle() ?? string.Empty;
                if (title.Length > 0)
                {
                    int activateErr = 0;
                    swApp.ActivateDoc3(
                        title,
                        true,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                        ref activateErr);
                }

                string activePath = existing.GetPathName()?.Trim() ?? path;
                string activeExt = Path.GetExtension(activePath).ToLowerInvariant();
                return new BridgeResponse
                {
                    Success = true,
                    Message = $"已打开并激活: {Path.GetFileName(activePath)}",
                    ActiveDocumentPath = activePath,
                    ActiveDocumentExtension = activeExt,
                    ActiveDocumentFileName = Path.GetFileName(activePath)
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        /// <summary>
        /// 按路径关闭已打开的 SolidWorks 文档（不保存；供钣金流程等批处理结束后清理窗口）。
        /// </summary>
        private BridgeResponse CloseDocumentsBridge(BridgeRequest request)
        {
            var paths = CollectDocumentPathsForClose(request);
            if (paths.Count == 0)
            {
                return BridgeResponse.Fail("documentPaths 不能为空");
            }

            return RunOnMainThread(() => CloseDocumentsBridgeCore(paths));
        }

        private static List<string> CollectDocumentPathsForClose(BridgeRequest request)
        {
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string? raw)
            {
                string t = (raw ?? string.Empty).Trim();
                if (t.Length == 0)
                {
                    return;
                }

                try
                {
                    t = Path.GetFullPath(t);
                }
                catch
                {
                    // 保留原路径
                }

                if (seen.Add(t))
                {
                    paths.Add(t);
                }
            }

            if (request.DocumentPaths != null)
            {
                foreach (string p in request.DocumentPaths)
                {
                    Add(p);
                }
            }

            Add(request.DocumentPath);
            Add(request.PartPath);
            Add(request.ComponentPath);
            Add(request.Argument);

            static int ClosePriority(string path)
            {
                string ext = Path.GetExtension(path);
                if (ext.Equals(".slddrw", StringComparison.OrdinalIgnoreCase))
                {
                    return 0;
                }

                if (ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    return 1;
                }

                if (ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    return 2;
                }

                return 3;
            }

            paths.Sort((a, b) => ClosePriority(a).CompareTo(ClosePriority(b)));
            return paths;
        }

        private BridgeResponse CloseDocumentsBridgeCore(IReadOnlyList<string> paths)
        {
            SldWorks? swApp = GetSwApp();
            if (swApp == null)
            {
                return BridgeResponse.Fail("SolidWorks 未连接");
            }

            var closed = new List<string>();
            var skipped = new List<string>();

            foreach (string rawPath in paths)
            {
                string path = rawPath.Trim();
                if (path.Length == 0)
                {
                    continue;
                }

                try
                {
                    path = Path.GetFullPath(path);
                }
                catch
                {
                    skipped.Add(rawPath);
                    continue;
                }

                ModelDoc2? doc = TryGetOpenDocumentByFullPath(swApp, path);
                if (doc == null)
                {
                    skipped.Add(path);
                    continue;
                }

                try
                {
                    fast_document_close.CloseWithoutSave(swApp, doc, path);
                    if (TryGetOpenDocumentByFullPath(swApp, path) == null)
                    {
                        closed.Add(path);
                    }
                    else
                    {
                        skipped.Add(path);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"CloseDocumentsBridgeCore({path}): {ex.Message}");
                    skipped.Add(path);
                }
            }

            string msg = closed.Count > 0
                ? $"已关闭 {closed.Count} 个 SW 文档"
                : "无已打开的 SW 文档需关闭";
            if (skipped.Count > 0)
            {
                msg += $"（跳过 {skipped.Count} 个）";
            }

            return new BridgeResponse
            {
                Success = true,
                Message = msg,
                ClosedDocumentPaths = closed.Count > 0 ? closed : null,
            };
        }

        private static ModelDoc2? TryGetOpenDocumentByFullPath(SldWorks swApp, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            string path = fullPath.Trim();
            ModelDoc2? doc = swApp.GetOpenDocumentByName(path) as ModelDoc2;
            if (doc != null && PathsEqual(doc.GetPathName(), path))
            {
                return doc;
            }

            string fileName = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(fileName))
            {
                doc = swApp.GetOpenDocumentByName(fileName) as ModelDoc2;
                if (doc != null && PathsEqual(doc.GetPathName(), path))
                {
                    return doc;
                }
            }

            return null;
        }

        private static bool PathsEqual(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(a.Trim()),
                    Path.GetFullPath(b.Trim()),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// 查询当前解析到的零件在 BOM 逻辑下的「类别」（与 <c>asm2bom</c> 表列一致），并附带拓扑库用户「零件类别」标注（若有）。活动文档为零件时直接用该零件；装配体中须在选中目标上的对象。
        /// </summary>
        private BridgeResponse QueryCurrentPartCategoryTypeBridge()
        {
            try
            {
                if (!TryResolveTopologyQueryTargetPart(out ModelDoc2 part, out Component2? bomComponent, out string resolveErr))
                {
                    return BridgeResponse.Fail(resolveErr);
                }

                string partPath = part.GetPathName();
                string partTitle = part.GetTitle();

                ModelDoc2 activeModel = (ModelDoc2)swApp!.ActiveDoc;
                string? entityCategory = null;
                string? resolvedBodyName = null;
                // 多实体才按实体推断；单实体用零件级 BOM（含向量强制外购件），避免实体默认「其他」盖掉标注
                bool multiBody = asm2bom.CountSolidBodies(part) > 1;
                if (multiBody
                    && TryResolveTopologyTargetBodyName(activeModel, part, out string? bodyName, out _)
                    && !string.IsNullOrEmpty(bodyName))
                {
                    resolvedBodyName = bodyName;
                    entityCategory = asm2bom.ComputeBomStyleEntityCategory(part, bomComponent, bodyName);
                }
                else if (TryResolveTopologyTargetBodyName(activeModel, part, out string? singleBodyName, out _)
                    && !string.IsNullOrEmpty(singleBodyName))
                {
                    resolvedBodyName = singleBodyName;
                }

                asm2bom.BomPartCategoryResolution bomCat = asm2bom.ComputeBomStylePartCategory(
                    part,
                    bomComponent,
                    allowMaterialPropertyWrite: false,
                    logPartName: string.IsNullOrWhiteSpace(partPath) ? null : Path.GetFileNameWithoutExtension(partPath));

                // 零件级 BOM（向量/文档强制外购件等）优先；实体默认「其他」不得覆盖
                string displayCategory = bomCat.Category ?? "";
                if (string.IsNullOrWhiteSpace(displayCategory))
                {
                    displayCategory = entityCategory ?? "";
                }
                else if (!string.IsNullOrWhiteSpace(entityCategory)
                    && !string.Equals(entityCategory, "其他", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(displayCategory, "其他", StringComparison.OrdinalIgnoreCase))
                {
                    displayCategory = entityCategory;
                }

                TopologyPartVectorStore.Initialize();
                string queryText = Path.GetFileNameWithoutExtension(partPath) ?? partTitle;
                var matches = TopologyPartVectorStore.SearchSimilar(queryText, topK: 5);
                var top = matches.OrderByDescending(m => m.Score).FirstOrDefault();
                string? vectorBestMatch = null;
                double? vectorScore = null;
                if (!string.IsNullOrWhiteSpace(top.DocumentName))
                {
                    Console.WriteLine($"[QueryCategory最近似] {partTitle} 最近似: {top.DocumentName} type={top.DocType} score={top.Score:F3} label={top.LabelValue ?? top.LabelCategory}");
                    if (top.Score >= 0.8)
                    {
                        vectorBestMatch = top.DocumentName;
                        vectorScore = top.Score;
                        // 若零件级仍是空/其他，用向量标签补全显示类别
                        string rawLabel = !string.IsNullOrWhiteSpace(top.LabelValue) ? top.LabelValue : top.LabelCategory;
                        if (!string.IsNullOrWhiteSpace(rawLabel)
                            && (string.IsNullOrWhiteSpace(displayCategory)
                                || string.Equals(displayCategory, "其他", StringComparison.OrdinalIgnoreCase)))
                        {
                            string mapped = TopologyPartTaxonomy.TryMapBomCategoryToBaseProfile(rawLabel)
                                ?? (TopologyPartTaxonomy.IsBaseProfile(rawLabel)
                                    ? TopologyPartTaxonomy.NormalizeBaseProfile(rawLabel)
                                    : rawLabel.Trim());
                            if (!string.IsNullOrWhiteSpace(mapped)
                                && !string.Equals(mapped, "其他", StringComparison.OrdinalIgnoreCase))
                            {
                                // 方管 → 管件（与 BOM 列一致）
                                if (string.Equals(mapped, "方管", StringComparison.OrdinalIgnoreCase))
                                {
                                    mapped = "管件";
                                }

                                displayCategory = mapped;
                            }
                        }
                    }
                }
                else
                {
                    Console.WriteLine($"[QueryCategory向量] {partTitle} 未找到任何相似记录");
                }

                bool registered = false;
                string? functional = null;
                string? baseProfile = null;

                var resp = new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    TopologyPartRegistered = registered,
                    ResolvedPartPath = partPath,
                    ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
                    PartCategoryType = string.IsNullOrEmpty(displayCategory) ? null : displayCategory,
                    BomPartDimensionDisplay = asm2bom.ResolveBomPartDimensionForUiDisplayOrNull(bomCat),
                    PartCategoryVectorBestMatch = vectorBestMatch,
                    PartCategoryVectorScore = vectorScore,
                };
                if (!string.IsNullOrEmpty(resolvedBodyName))
                {
                    resp.ResolvedBodyName = resolvedBodyName;
                }

                if (!string.IsNullOrEmpty(functional))
                {
                    resp.TopologyFunctionalComponentType = functional;
                    resp.TopologyAnnotatedPartCategory = functional;
                }

                if (!string.IsNullOrEmpty(baseProfile))
                {
                    resp.TopologyBaseProfileType = baseProfile;
                }

                // 与「标注为方管」一致：成功后关闭目标零件文档（已解析的完整路径），不关装配体。
                if (swApp != null && !string.IsNullOrWhiteSpace(partPath))
                {
                    try
                    {
                        swApp.CloseDoc(partPath);
                    }
                    catch (Exception closeEx)
                    {
                        Debug.WriteLine($"查询零件类别后关闭零件文档失败：{closeEx.Message}");
                    }
                }

                return resp;
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail(ex.Message);
            }
        }

        private static void AttachConsumedDwgMarkHintsIfAny(BridgeResponse response)
        {
            if (response == null || !response.Success)
            {
                return;
            }

            List<string> hints = PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
            if (hints.Count > 0)
            {
                response.PartDrawingMarkDrawnHints = hints;
            }
        }

        private static bool IsDwgExportStatusBridgeCommandName(string commandName)
        {
            string n = (commandName ?? string.Empty).Trim().ToLowerInvariant();
            return n == "drw2dwg" || n == "opendwg" || n == "asm_all_drw2dwg" || n == "part_drawing_bulk_drw2dwg" || n == "part_drawing_bulk_drw2dwg_prep_zero";
        }

        private static bool IsDwgExportStatusBridgeCommandId(int commandId)
        {
            return commandId == 1003 || commandId == 1006 || commandId == 1019 || commandId == 1043 || commandId == 1083;
        }

        private static string? TryGetActiveSavedAssemblyFullPath()
        {
            SldWorks? app = GetSwApp();
            if (app?.ActiveDoc is not ModelDoc2 doc
                || doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return null;
            }

            string path = doc.GetPathName()?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(path) || !File.Exists(path) ? null : path;
        }

        private bool ExecuteCommandWithOptionalAssemblyOutput(BridgeRequest request, string commandName)
        {
            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = null;
            }
            else
            {
                MateAnnotationPublisher.TrySelectTemplate(templateId, out _);
            }

            TryPrepareAssemblyBeforeRegisteredCommand(request, commandName);

            // new_drw_menu 命令：确保零件处于非平板型配置（桥调用时零件可能已打开且处于平板型配置）
            if (string.Equals(commandName, "new_drw_menu", StringComparison.OrdinalIgnoreCase))
            {
                EnsureTargetPartInDefaultNonFlatPatternConfig();
            }

            IReadOnlyList<string>? mateNamesFilter = null;
            if (string.Equals(commandName, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase)
                && request?.MateNames != null
                && request.MateNames.Count > 0)
            {
                mateNamesFilter = request.MateNames;
            }

            if (request.UseAssemblyDwgOutput)
            {
                using (PartDrawingExportOutputScope.Enter(TryGetAssemblyFullPathForBridge(request)))
                using (MateAnnotationTemplateScope.Enter(templateId, mateNamesFilter))
                {
                    return ExecuteCommandByName(commandName);
                }
            }

            using (MateAnnotationTemplateScope.Enter(templateId, mateNamesFilter))
            {
                return ExecuteCommandByName(commandName);
            }
        }

        private static string? TryGetAssemblyFullPathForBridge(BridgeRequest? request)
        {
            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(asmHint))
            {
                asmHint = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            if (!string.IsNullOrEmpty(asmHint) && File.Exists(asmHint))
            {
                return asmHint;
            }

            return TryGetActiveSavedAssemblyFullPath();
        }

        private void TryPrepareAssemblyBeforeRegisteredCommand(BridgeRequest? request, string commandName)
        {
            if (!IsAssemblyOnlyRegisteredCommand(commandName))
            {
                return;
            }

            SldWorks? app = GetSwApp();
            if (app == null)
            {
                return;
            }

            string asmHint = (
                request?.AssemblyPath
                ?? request?.BoundAssemblyPath
                ?? string.Empty).Trim();
            PartDrawingAssemblySelection.TryResolveAssemblyForBulkCommand(
                app,
                string.IsNullOrEmpty(asmHint) ? null : asmHint,
                out _);
        }

        /// <summary>确保目标零件处于非平板型配置（避免 benddim 每次都要切换配置）。</summary>
        private void EnsureTargetPartInDefaultNonFlatPatternConfig()
        {
            var app = GetSwApp();
            if (app == null) return;

            var activeModel = (ModelDoc2)app.ActiveDoc;
            if (activeModel == null) return;

            ModelDoc2 targetPart = null;

            // 零件模式直接使用活动文档
            if (activeModel.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                targetPart = activeModel;
            }
            // 装配体模式从选中组件解析
            else if (activeModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                var selMgr = (SelectionMgr)activeModel.SelectionManager;
                int n = selMgr.GetSelectedObjectCount2(-1);
                if (n > 0)
                {
                    for (int i = 1; i <= n; i++)
                    {
                        var comp = (Component2)selMgr.GetSelectedObjectsComponent3(i, -1);
                        if (comp != null)
                        {
                            targetPart = comp.GetModelDoc2() as ModelDoc2;
                            if (targetPart != null) break;
                        }
                    }
                }
            }

            if (targetPart == null) return;

            string[] configNames = targetPart.GetConfigurationNames() as string[] ?? Array.Empty<string>();
            string current = app.GetActiveConfigurationName(targetPart.GetPathName() ?? "") ?? "";

            // 已是"默认"或非平板型配置，无需切换
            if (!current.EndsWith("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase)) return;

            // 找到第一个非平板型配置
            foreach (var cfg in configNames)
            {
                if (!cfg.EndsWith("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[CommandBridgeServer] 零件「{targetPart.GetTitle()}」当前配置={current}，切换到={cfg}");
                    try
                    {
                        targetPart.ShowConfiguration2(cfg);
                        targetPart.EditRebuild3();
                    }
                    catch { }
                    return;
                }
            }
            Console.WriteLine($"[CommandBridgeServer] 零件「{targetPart.GetTitle()}」仅有平板型配置，跳过");
        }

        private bool IsAssemblyOnlyRegisteredCommand(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                return false;
            }

            MethodInfo? method = _commandRegistry.Values.FirstOrDefault(m =>
            {
                var attr = m.GetCustomAttribute<CommandAttribute>();
                return attr != null
                    && (string.Equals(attr.LocalizedName, commandName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(attr.Name, commandName, StringComparison.OrdinalIgnoreCase));
            });
            if (method == null)
            {
                return false;
            }

            var cmdAttr = method.GetCustomAttribute<CommandAttribute>();
            int[]? types = cmdAttr?.DocumentTypes;
            if (types == null || types.Length == 0 || types.Contains(0))
            {
                return false;
            }

            return types.Contains((int)swDocumentTypes_e.swDocASSEMBLY)
                && !types.Contains((int)swDocumentTypes_e.swDocPART)
                && !types.Contains((int)swDocumentTypes_e.swDocDRAWING);
        }

        private bool TryExecuteCommandByIdWithOptionalAssemblyOutput(
            BridgeRequest request,
            int commandId,
            out string errorMessage)
        {
            string? templateId = request?.TemplateId?.Trim();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                templateId = null;
            }
            else
            {
                MateAnnotationPublisher.TrySelectTemplate(templateId, out _);
            }

            string? localizedName = null;
            if (_commandRegistry.TryGetValue(commandId, out MethodInfo? method))
            {
                localizedName = method.GetCustomAttribute<CommandAttribute>()?.LocalizedName;
                if (!string.IsNullOrWhiteSpace(localizedName))
                {
                    TryPrepareAssemblyBeforeRegisteredCommand(request, localizedName);
                }
            }

            IReadOnlyList<string>? mateNamesFilter = null;
            if (string.Equals(localizedName, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase)
                && request?.MateNames != null
                && request.MateNames.Count > 0)
            {
                mateNamesFilter = request.MateNames;
            }

            if (request.UseAssemblyDwgOutput)
            {
                using (PartDrawingExportOutputScope.Enter(TryGetAssemblyFullPathForBridge(request)))
                using (MateAnnotationTemplateScope.Enter(templateId, mateNamesFilter))
                {
                    return TryExecuteCommandById(commandId, out errorMessage);
                }
            }

            using (MateAnnotationTemplateScope.Enter(templateId, mateNamesFilter))
            {
                return TryExecuteCommandById(commandId, out errorMessage);
            }
        }

        private BridgeResponse HandleBridgeRequestCore(BridgeRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Action))
            {
                return BridgeResponse.Fail("请求缺少 action");
            }

            string action = request.Action.Trim().ToLowerInvariant();
            switch (action)
            {
                case "ping":
                    return BridgeResponse.Ok("pong");
                case "log":
                    {
                        string logMsg = (request?.Argument ?? request?.Arguments?["message"]?.ToString() ?? "").Trim();
                        if (!string.IsNullOrEmpty(logMsg))
                        {
                            PluginRuntimeLog.WriteLine($"[前端日志] {logMsg}");
                        }
                        return BridgeResponse.Ok("logged");
                    }
                case "list_fixed_beam_parts":
                    return ListFixedBeamPartsBridge(request);
                case "set_dimension_value":
                    return RunOnMainThread(() => SetDimensionValueBridge(request));
                case "rename_dimension":
                    return RunOnMainThread(() => RenameDimensionBridge(request));
                case "locate_dimension":
                case "show_dimension":
                    return RunOnMainThread(() => ShowDimensionBridge(request));
                case "export_dimension_visual":
                    return RunOnMainThread(() => ExportDimensionVisualBridge(request));
                case "cancel_current_command":
                    return CancelCurrentCommandBridge();
                case "export_selected_material_bom":
                    return RunOnMainThread(() => ExportSelectedMaterialBomBridge(request));
                case "list_commands":
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = "ok",
                        Commands = GetBridgeCommandsSnapshot()
                    };
                case "list_actions":
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = "ok",
                        Actions = GetBridgeActionsSnapshot()
                    };
                case "execute_command":
                    if (string.IsNullOrWhiteSpace(request.CommandName))
                    {
                        return BridgeResponse.Fail("commandName 不能为空");
                    }

                    string cmdLine = request.CommandName.Trim();
                    if (string.Equals(cmdLine, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase))
                    {
                        return RestoreMateAnnotationsBridge(request);
                    }

                    if (IsDwgExportStatusBridgeCommandName(cmdLine))
                    {
                        PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
                    }

                    bool ok = ExecuteCommandWithOptionalAssemblyOutput(request, cmdLine);
                    if (!ok)
                    {
                        return BridgeResponse.Fail($"未找到命令: {request.CommandName}");
                    }

                    BridgeResponse okResp = BridgeResponse.Ok($"已执行命令: {request.CommandName}");
                    if (IsDwgExportStatusBridgeCommandName(cmdLine))
                    {
                        AttachConsumedDwgMarkHintsIfAny(okResp);
                    }

                    return okResp;
                case "create_variant":
                    {
                        if (string.IsNullOrWhiteSpace(request.VariantName))
                        {
                            return BridgeResponse.Fail("variantName 不能为空");
                        }

                        var control = GetEquationModelTaskPaneControl();
                        if (control == null)
                        {
                            return BridgeResponse.Fail("机型方程式控件未初始化");
                        }

                        bool createOk = control.TryCreateVariantFromAi(request.VariantName.Trim(), out string createMessage);
                        return createOk ? BridgeResponse.Ok(createMessage) : BridgeResponse.Fail(createMessage);
                    }
                case "capture_assembly_equations":
                    {
                        var control = GetEquationModelTaskPaneControl();
                        if (control == null)
                        {
                            return BridgeResponse.Fail("机型方程式控件未初始化");
                        }

                        bool captureOk = control.TryCaptureAssemblyEquationsFromAi(out string captureMessage);
                        return captureOk ? BridgeResponse.Ok(captureMessage) : BridgeResponse.Fail(captureMessage);
                    }
                case "invoke_action":
                    return InvokeAction(request);
                case "list_current_variant_equations":
                    return ListCurrentVariantEquations(request.Keyword);
                case "update_current_variant_equation":
                    return UpdateCurrentVariantEquation(request);
                case "get_work_projects_xml":
                    return GetWorkProjectsXmlBridge();
                case "set_work_projects_xml":
                    return SetWorkProjectsXmlBridge(request);
                case "get_bound_assembly":
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = "ok",
                        BoundAssemblyPath = WorkProjectContext.BoundAssemblyFullPath
                    };
                case "get_active_assembly_path":
                    return GetActiveAssemblyPathBridge();
                case "ai_get_active_assembly_name":
                    return GetActiveAssemblyNameBridge();
                case "get_active_document_path":
                    return GetActiveDocumentPathBridge();
                case "open_document":
                    return OpenDocumentBridge(request);
                case "close_documents":
                    return CloseDocumentsBridge(request);
                case "query_current_part_category_type":
                    return QueryCurrentPartCategoryTypeBridge();
                case "set_bound_assembly":
                    return SetBoundAssemblyBridge(request);
                case "refresh_part_drawing_status":
                case "refresh_model_and_workflow":
                    return RefreshPartDrawingStatusBridge(request);
                case "refresh_part_bom_unit_rows":
                    return RefreshPartBomUnitRowsBridge(request);
                case "calculate_part_quantity":
                    return CalculatePartQuantityBridge(request);
                case "ensure_part_bom_missing_thumbnails":
                    return EnsurePartBomMissingThumbnailsBridge(request);
                case "set_part_category_override":
                    return SetPartCategoryOverrideBridge(request);
                case "list_part_category_overrides":
                    return ListPartCategoryOverridesBridge();
                case "read_part_drawing_status_latest":
                    return ReadPartDrawingStatusLatestBridge();
                case "read_refresh_plan_progress":
                    return ReadRefreshPlanProgressBridge();
                case "lookup_type4_deduction":
                    return LookupType4DeductionBridge(request);
                case "calc_fixed_beam_mount_hole_length":
                    return CalcFixedBeamMountHoleLengthBridge(request);
                case "apply_fixed_beam_equations":
                    return RunOnMainThread(() => ApplyFixedBeamEquationsBridge(request));
                case "apply_power_roller_line_equations":
                    return RunOnMainThread(() => ApplyPowerRollerLineEquationsBridge(request));
                case "apply_chain_transmission_equations":
                    return RunOnMainThread(() => ApplyChainTransmissionEquationsBridge(request));
                case "list_dimension_change_records":
                    return ListDimensionChangeRecordsBridge(request);
                case "add_dimension_change_record":
                    return AddDimensionChangeRecordBridge(request);
                case "check_dimension_changes":
                    return RunOnMainThread(() => CheckDimensionChangesBridge(request));
                case "read_mate_annotations_latest":
                    return ReadMateAnnotationsLatestBridge(request);
                case "list_mate_annotation_templates":
                    return ListMateAnnotationTemplatesBridge();
                case "select_mate_annotation_template":
                    return SelectMateAnnotationTemplateBridge(request);
                case "rename_mate_annotation_template":
                    return RenameMateAnnotationTemplateBridge(request);
                case "create_mate_annotation_template":
                    return CreateMateAnnotationTemplateBridge(request);
                case "delete_mate_annotation_template":
                    return DeleteMateAnnotationTemplateBridge(request);
                case "list_topology_part_categories":
                    return ListTopologyPartCategoriesBridge();
                case "list_topology_registered_parts":
                    return ListTopologyRegisteredPartsBridge();
                case "list_mate_template_part_topology":
                    return ListMateTemplatePartTopologyBridge(request);
                case "lookup_part_topology":
                    return LookupPartTopologyBridge(request);
                case "sample_part_face_point_cloud":
                    return RunOnMainThread(() => SamplePartFacePointCloudBridge(request));
                case "label_part_face":
                    return RunOnMainThread(() => LabelPartFaceBridge(request));
                case "clear_part_face_label":
                    return RunOnMainThread(() => ClearPartFaceLabelBridge(request));
                case "list_part_face_label_catalog":
                    return ListPartFaceLabelCatalogBridge();
                case "add_part_face_label_category":
                    return AddPartFaceLabelCategoryBridge(request);
                case "delete_part_face_label_category":
                    return DeletePartFaceLabelCategoryBridge(request);
                case "set_part_face_category_tolerance":
                    return SetPartFaceCategoryToleranceBridge(request);
                case "register_part_to_topology":
                    return RunOnMainThread(() => RegisterPartToTopologyBridge(request));
                case "bind_part_category":
                    return RunOnMainThread(() => BindPartCategoryBridge(request));
                case "register_mate_template_parts_to_topology":
                    return RunOnMainThread(() => RegisterMateTemplatePartsToTopologyBridge(request));
                case "export_topology_training_dataset":
                    return ExportTopologyTrainingDatasetBridge();
                case "delete_mate_annotations":
                    return DeleteMateAnnotationsBridge(request);
                case "register_mate_annotations":
                case "register_all_mate_annotations":
                    return RunOnMainThread(() => RegisterMateAnnotationsBridge(request));
                case "restore_mate_annotations":
                    return RunOnMainThread(() => RestoreMateAnnotationsBridge(request));
                case "list_assembly_mates":
                    return RunOnMainThread(() => ListAssemblyMatesBridge(request));
                case "sample_assembly_mate_point_cloud_preview":
                    if (_pointCloudSamplingInProgress)
                    {
                        return BridgeResponse.Fail("点云采样正在执行中，请勿重复触发");
                    }

                    _pointCloudSamplingInProgress = true;
                    try
                    {
                        return RunOnMainThread(() => SampleAssemblyMatePointCloudPreviewBridge(request));
                    }
                    finally
                    {
                        _pointCloudSamplingInProgress = false;
                    }
                case "reset_point_cloud_sampling_lock":
                    return ResetPointCloudSamplingLockBridge();
                case "read_bom_export_history_latest":
                    return ReadBomExportHistoryLatestBridge();
                case "read_part_drawing_dimensions":
                    return ReadPartDrawingDimensionsBridge(request);
                case "lookup_part_assembly_membership":
                    return LookupPartAssemblyMembershipBridge(request);
                case "export_part_drawing_dimensions_bom_excel":
                    return ExportPartDrawingDimensionsBomExcelBridge(request);
                case "update_part_drawing_dimension_quantity":
                    return UpdatePartDrawingDimensionQuantityBridge(request);
                case "update_part_drawing_dimension_is_cut":
                    return UpdatePartDrawingDimensionIsCutBridge(request);
                case "read_part_drawing_dimension_thumbnail":
                    return ReadPartDrawingDimensionThumbnailBridge(request);
                case "set_part_material":
                    return SetPartMaterialBridge(request);
                case "set_part_quantity":
                    return SetPartQuantityBridge(request);
                case "list_part_equations":
                    return ListPartEquationsBridge(request);
                case "get_selected_face_normals":
                    return GetSelectedFaceNormalsBridge();
                case "apply_part_equation":
                    return ApplyPartEquationBridge(request);
                case "reload_plugin":
                    return ReloadPluginBridge();
                case "ensure_plugin_tools_task_pane":
                case "open_plugin_tools":
                    return EnsurePluginToolsTaskPaneBridge();
                case "get_plugin_host_info":
                    return GetPluginHostInfoBridge();
                case "get_drawing_view_model_to_view_matrix":
                    return GetDrawingViewModelToViewMatrixBridge(request);
                case "export_assembly_refresh_records_excel":
                    return ExportAssemblyRefreshRecordsExcelBridge(request);
                case "select_part_drawing_row":
                    return SelectPartDrawingRowBridge(request);
                case "run_part_drawing_newdrw":
                    return RunOnMainThread(() => RunPartDrawingNewDrwBridge(request));
                case "add_part_drawing_info_table":
                    return RunOnMainThread(() => AddPartDrawingInfoTableBridge(request));
                case "set_part_drawing_mark":
                    return SetPartDrawingMarkBridge(request);
                case "clear_part_drawing_status":
                    return ClearPartDrawingStatusBridge();
                case "scan_drawing_tolerances":
                    return RunOnMainThread(() => ScanDrawingTolerancesBridge(request));
                case "list_drawing_tolerances":
                    return ListDrawingTolerancesBridge(request);
                case "query_plugin_logs":
                case "list_plugin_logs":
                    return QueryPluginLogsBridge(request);
                case "create_guide_roller":
                    return RunOnMainThread(() => CreateGuideRollerBridge(request));
                case "create_hex_step_shaft":
                    return RunOnMainThread(() => CreateHexStepShaftBridge(request));
                case "feudal3d_build_model":
                    return RunOnMainThread(() => Feudal3dBuildModelBridge(request));
                case "create_empty_assembly":
                    return RunOnMainThread(() => CreateEmptyAssemblyBridge(request));
                case "insert_assembly_component":
                    return InsertAssemblyComponentBridge(request);
                case "copy_mated_component_adjacent":
                    return RunOnMainThread(() => CopyMatedComponentAdjacentBridge(request));
                case "stagger_chain_to_lower_sprocket":
                    return RunOnMainThread(() => StaggerChainToLowerSprocketBridge(request));
                case "capture_active_view":
                case "screenshot_active_view":
                    return RunOnMainThread(() => CaptureActiveViewBridge(request));
                case "visualize_mate_faces":
                    return RunOnMainThread(() => VisualizeMateFacesBridge(request));
                case "visualize_planned_mate_faces":
                    return RunOnMainThread(() => VisualizePlannedMateFacesBridge(request));
                case "add_planned_mate":
                    return RunOnMainThread(() => AddPlannedMateBridge(request));
                case "delete_mate":
                case "delete_mates":
                    return RunOnMainThread(() => DeleteMateBridge(request));
                case "capture_mate_face_views":
                    return RunOnMainThread(() => CaptureMateFaceViewsBridge(request));
                case "probe_mate_mesh_export":
                    return RunOnMainThread(() => ProbeMateMeshExportBridge(request));
                case "list_mate_face_visuals":
                    return ListMateFaceVisualsBridge(request);
                case "read_mate_face_visual":
                    return ReadMateFaceVisualBridge(request);
                case "pack_assembly":
                    return RunOnMainThread(() => PackAssemblyBridge(request));
                case "pack_model":
                    return RunOnMainThread(() => PackModelBridge(request));
                case "edit_assembly_component":
                    return EditAssemblyComponentBridge(request);
                case "feudal3d_build_assembly":
                    return RunOnMainThread(() => Feudal3dBuildAssemblyBridge(request));
                case "list_tools":
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = "ok",
                        Tools = GetMcpToolsSnapshot()
                    };
                case "call_tool":
                    return CallToolBridge(request);
                case "calculate_drum_vertical_motor_h":
                    return CalculateDrumVerticalMotorHBridge(request);
                case "calculate_chain_transmission":
                    return CalculateChainTransmissionBridge(request);
                default:
                    return BridgeResponse.Fail($"未知 action: {request.Action}");
            }
        }

        private BridgeResponse InvokeAction(BridgeRequest request)
        {
            string actionName = (request.ActionName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(actionName))
            {
                return BridgeResponse.Fail("actionName 不能为空");
            }

            // 优先处理机型 / 流程等结构化动作
            if (string.Equals(actionName, "create_variant", StringComparison.OrdinalIgnoreCase))
            {
                var control = GetEquationModelTaskPaneControl();
                if (control == null)
                {
                    return BridgeResponse.Fail("机型方程式控件未初始化");
                }

                string variantName = (request.Argument ?? request.VariantName ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(variantName))
                {
                    return BridgeResponse.Fail("create_variant 需要机型名称参数");
                }

                bool ok = control.TryCreateVariantFromAi(variantName, out string msg);
                return ok ? BridgeResponse.Ok(msg) : BridgeResponse.Fail(msg);
            }

            if (string.Equals(actionName, "capture_assembly_equations", StringComparison.OrdinalIgnoreCase))
            {
                var control = GetEquationModelTaskPaneControl();
                if (control == null)
                {
                    return BridgeResponse.Fail("机型方程式控件未初始化");
                }

                bool ok = control.TryCaptureAssemblyEquationsFromAi(out string msg);
                return ok ? BridgeResponse.Ok(msg) : BridgeResponse.Fail(msg);
            }

            if (string.Equals(actionName, "list_current_variant_equations", StringComparison.OrdinalIgnoreCase))
            {
                string keyword = (request.Argument ?? request.Keyword ?? string.Empty).Trim();
                return ListCurrentVariantEquations(keyword);
            }

            if (string.Equals(actionName, "update_current_variant_equation", StringComparison.OrdinalIgnoreCase))
            {
                return UpdateCurrentVariantEquation(request);
            }

            if (string.Equals(actionName, "get_work_projects_xml", StringComparison.OrdinalIgnoreCase))
            {
                return GetWorkProjectsXmlBridge();
            }

            if (string.Equals(actionName, "set_work_projects_xml", StringComparison.OrdinalIgnoreCase))
            {
                return SetWorkProjectsXmlBridge(request);
            }

            if (string.Equals(actionName, "get_bound_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    BoundAssemblyPath = WorkProjectContext.BoundAssemblyFullPath
                };
            }

            if (string.Equals(actionName, "get_active_assembly_path", StringComparison.OrdinalIgnoreCase))
            {
                return GetActiveAssemblyPathBridge();
            }

            if (string.Equals(actionName, "ai_get_active_assembly_name", StringComparison.OrdinalIgnoreCase))
            {
                return GetActiveAssemblyNameBridge();
            }

            if (string.Equals(actionName, "get_active_document_path", StringComparison.OrdinalIgnoreCase))
            {
                return GetActiveDocumentPathBridge();
            }

            if (string.Equals(actionName, "open_document", StringComparison.OrdinalIgnoreCase))
            {
                return OpenDocumentBridge(request);
            }

            if (string.Equals(actionName, "close_documents", StringComparison.OrdinalIgnoreCase))
            {
                return CloseDocumentsBridge(request);
            }

            if (string.Equals(actionName, "set_bound_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return SetBoundAssemblyBridge(request);
            }

            if (string.Equals(actionName, "refresh_part_drawing_status", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "refresh_model_and_workflow", StringComparison.OrdinalIgnoreCase))
            {
                return RefreshPartDrawingStatusBridge(request);
            }

            if (string.Equals(actionName, "calculate_part_quantity", StringComparison.OrdinalIgnoreCase))
            {
                return CalculatePartQuantityBridge(request);
            }

            if (string.Equals(actionName, "read_part_drawing_status_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingStatusLatestBridge();
            }

            if (string.Equals(actionName, "lookup_type4_deduction", StringComparison.OrdinalIgnoreCase))
            {
                return LookupType4DeductionBridge(request);
            }

            if (string.Equals(actionName, "calc_fixed_beam_mount_hole_length", StringComparison.OrdinalIgnoreCase))
            {
                return CalcFixedBeamMountHoleLengthBridge(request);
            }

            if (string.Equals(actionName, "apply_fixed_beam_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyFixedBeamEquationsBridge(request));
            }

            if (string.Equals(actionName, "apply_power_roller_line_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyPowerRollerLineEquationsBridge(request));
            }

            if (string.Equals(actionName, "apply_chain_transmission_equations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ApplyChainTransmissionEquationsBridge(request));
            }

            if (string.Equals(actionName, "list_dimension_change_records", StringComparison.OrdinalIgnoreCase))
            {
                return ListDimensionChangeRecordsBridge(request);
            }

            if (string.Equals(actionName, "add_dimension_change_record", StringComparison.OrdinalIgnoreCase))
            {
                return AddDimensionChangeRecordBridge(request);
            }

            if (string.Equals(actionName, "check_dimension_changes", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CheckDimensionChangesBridge(request));
            }

            if (string.Equals(actionName, "list_assembly_part_file_paths", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ListAssemblyPartFilePathsBridge(request));
            }

            if (string.Equals(actionName, "capture_feudal3d_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return CaptureFeudal3dAssemblyBridge();
            }

            if (string.Equals(actionName, "export_feudal3d_exact_part", StringComparison.OrdinalIgnoreCase))
                return ExportFeudal3dExactPart(request);

            if (string.Equals(actionName, "capture_feudal3d_sheet_part", StringComparison.OrdinalIgnoreCase))
                return CaptureFeudal3dSheetPart(request);

            if (string.Equals(actionName, "capture_feudal3d_structure", StringComparison.OrdinalIgnoreCase))
                return CaptureFeudal3dAssemblyBridge(true);

            if (string.Equals(actionName, "export_assembly_glb", StringComparison.OrdinalIgnoreCase))
            {
                return ExportAssemblyGlbBridge(request);
            }

            if (string.Equals(actionName, "list_assembly_mates", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ListAssemblyMatesBridge(request));
            }

            if (string.Equals(actionName, "sync_whole_machine_part_bom", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SyncWholeMachinePartBomBridge(request));
            }

            if (string.Equals(actionName, "mark_painted_part", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => MarkPaintedPartBridge(request));
            }

            if (string.Equals(actionName, "mark_painted_parts_batch", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => MarkPaintedPartsBatchBridge(request));
            }

            if (string.Equals(actionName, "assembly_part_by_name", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AssemblyPartByNameBridge(request));
            }

            if (string.Equals(actionName, "list_assembly_face_semantics", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ListAssemblyFaceSemanticsBridge(request));
            }

            if (string.Equals(actionName, "sample_part_face_point_cloud", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SamplePartFacePointCloudBridge(request));
            }

            if (string.Equals(actionName, "label_part_face", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => LabelPartFaceBridge(request));
            }

            if (string.Equals(actionName, "clear_part_face_label", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ClearPartFaceLabelBridge(request));
            }

            if (string.Equals(actionName, "list_part_face_label_catalog", StringComparison.OrdinalIgnoreCase))
            {
                return ListPartFaceLabelCatalogBridge();
            }

            if (string.Equals(actionName, "add_part_face_label_category", StringComparison.OrdinalIgnoreCase))
            {
                return AddPartFaceLabelCategoryBridge(request);
            }

            if (string.Equals(actionName, "delete_part_face_label_category", StringComparison.OrdinalIgnoreCase))
            {
                return DeletePartFaceLabelCategoryBridge(request);
            }

            if (string.Equals(actionName, "set_part_face_category_tolerance", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartFaceCategoryToleranceBridge(request);
            }

            if (string.Equals(actionName, "create_guide_roller", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => CreateGuideRollerBridge(request));

            if (string.Equals(actionName, "create_hex_step_shaft", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => CreateHexStepShaftBridge(request));

            if (string.Equals(actionName, "feudal3d_build_model", StringComparison.OrdinalIgnoreCase))
                return RunOnMainThread(() => Feudal3dBuildModelBridge(request));

            if (string.Equals(actionName, "create_empty_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CreateEmptyAssemblyBridge(request));
            }

            if (string.Equals(actionName, "insert_assembly_component", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => InsertAssemblyComponentBridge(request));
            }

            if (string.Equals(actionName, "copy_mated_component_adjacent", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CopyMatedComponentAdjacentBridge(request));
            }

            if (string.Equals(actionName, "stagger_chain_to_lower_sprocket", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => StaggerChainToLowerSprocketBridge(request));
            }

            if (string.Equals(actionName, "capture_active_view", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "screenshot_active_view", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => CaptureActiveViewBridge(request));
            }

            if (string.Equals(actionName, "visualize_mate_faces", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => VisualizeMateFacesBridge(request));
            }

            if (string.Equals(actionName, "visualize_planned_mate_faces", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => VisualizePlannedMateFacesBridge(request));
            }

            if (string.Equals(actionName, "add_planned_mate", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => AddPlannedMateBridge(request));
            }

            if (string.Equals(actionName, "delete_mate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "delete_mates", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => DeleteMateBridge(request));
            }

            if (string.Equals(actionName, "list_mate_face_visuals", StringComparison.OrdinalIgnoreCase))
            {
                return ListMateFaceVisualsBridge(request);
            }

            if (string.Equals(actionName, "read_mate_face_visual", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateFaceVisualBridge(request);
            }

            if (string.Equals(actionName, "pack_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => PackAssemblyBridge(request));
            }

            if (string.Equals(actionName, "pack_model", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => PackModelBridge(request));
            }

            if (string.Equals(actionName, "read_mate_annotations_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateAnnotationsLatestBridge(request);
            }

            if (string.Equals(actionName, "register_mate_annotations", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "register_all_mate_annotations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RegisterMateAnnotationsBridge(request));
            }

            if (string.Equals(actionName, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => RestoreMateAnnotationsBridge(request));
            }

            if (string.Equals(actionName, "list_mate_annotation_templates", StringComparison.OrdinalIgnoreCase))
            {
                return ListMateAnnotationTemplatesBridge();
            }

            if (string.Equals(actionName, "read_bom_export_history_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadBomExportHistoryLatestBridge();
            }

            if (string.Equals(actionName, "read_part_drawing_dimensions", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingDimensionsBridge(request);
            }

            if (string.Equals(actionName, "lookup_part_assembly_membership", StringComparison.OrdinalIgnoreCase))
            {
                return LookupPartAssemblyMembershipBridge(request);
            }

            if (string.Equals(actionName, "export_part_drawing_dimensions_bom_excel", StringComparison.OrdinalIgnoreCase))
            {
                return ExportPartDrawingDimensionsBomExcelBridge(request);
            }

            if (string.Equals(actionName, "update_part_drawing_dimension_quantity", StringComparison.OrdinalIgnoreCase))
            {
                return UpdatePartDrawingDimensionQuantityBridge(request);
            }

            if (string.Equals(actionName, "update_part_drawing_dimension_is_cut", StringComparison.OrdinalIgnoreCase))
            {
                return UpdatePartDrawingDimensionIsCutBridge(request);
            }

            if (string.Equals(actionName, "read_part_drawing_dimension_thumbnail", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingDimensionThumbnailBridge(request);
            }

            if (string.Equals(actionName, "edit_assembly_component", StringComparison.OrdinalIgnoreCase))
            {
                return EditAssemblyComponentBridge(request);
            }

            if (string.Equals(actionName, "set_part_material", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartMaterialBridge(request);
            }

            if (string.Equals(actionName, "set_part_quantity", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartQuantityBridge(request);
            }

            if (string.Equals(actionName, "list_part_equations", StringComparison.OrdinalIgnoreCase))
            {
                return ListPartEquationsBridge(request);
            }

            if (string.Equals(actionName, "get_selected_face_normals", StringComparison.OrdinalIgnoreCase))
            {
                return GetSelectedFaceNormalsBridge();
            }

            if (string.Equals(actionName, "apply_part_equation", StringComparison.OrdinalIgnoreCase))
            {
                return ApplyPartEquationBridge(request);
            }

            if (string.Equals(actionName, "reload_plugin", StringComparison.OrdinalIgnoreCase))
            {
                return ReloadPluginBridge();
            }

            if (string.Equals(actionName, "ensure_plugin_tools_task_pane", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "open_plugin_tools", StringComparison.OrdinalIgnoreCase))
            {
                return EnsurePluginToolsTaskPaneBridge();
            }

            if (string.Equals(actionName, "get_plugin_host_info", StringComparison.OrdinalIgnoreCase))
            {
                return GetPluginHostInfoBridge();
            }

            if (string.Equals(actionName, "export_assembly_refresh_records_excel", StringComparison.OrdinalIgnoreCase))
            {
                return ExportAssemblyRefreshRecordsExcelBridge(request);
            }

            if (string.Equals(actionName, "select_part_drawing_row", StringComparison.OrdinalIgnoreCase))
            {
                string pn = (request.Argument ?? request.PartName ?? string.Empty).Trim();
                string pp = (request.PartPath ?? string.Empty).Trim();
                var sub = new BridgeRequest
                {
                    PartName = pn,
                    PartPath = pp,
                    AssemblyPath = request.AssemblyPath,
                    BoundAssemblyPath = request.BoundAssemblyPath
                };
                return SelectPartDrawingRowBridge(sub);
            }

            if (string.Equals(actionName, "run_part_drawing_newdrw", StringComparison.OrdinalIgnoreCase))
            {
                string pp = (request.PartPath ?? request.DocumentPath ?? string.Empty).Trim();
                var sub = new BridgeRequest
                {
                    PartName = request.PartName,
                    PartPath = pp,
                    DocumentPath = pp,
                    AssemblyPath = request.AssemblyPath,
                    BoundAssemblyPath = request.BoundAssemblyPath
                };
                return RunOnMainThread(() => RunPartDrawingNewDrwBridge(sub));
            }

            if (string.Equals(actionName, "set_part_drawing_mark", StringComparison.OrdinalIgnoreCase))
            {
                return SetPartDrawingMarkBridge(request);
            }

            if (string.Equals(actionName, "clear_part_drawing_status", StringComparison.OrdinalIgnoreCase))
            {
                return ClearPartDrawingStatusBridge();
            }

            if (string.Equals(actionName, "scan_drawing_tolerances", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => ScanDrawingTolerancesBridge(request));
            }

            if (string.Equals(actionName, "list_drawing_tolerances", StringComparison.OrdinalIgnoreCase))
            {
                return ListDrawingTolerancesBridge(request);
            }

            if (string.Equals(actionName, "query_plugin_logs", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "list_plugin_logs", StringComparison.OrdinalIgnoreCase))
            {
                return QueryPluginLogsBridge(request);
            }

            if (string.Equals(actionName, "list_tools", StringComparison.OrdinalIgnoreCase))
            {
                return new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    Tools = GetMcpToolsSnapshot()
                };
            }

            if (string.Equals(actionName, "call_tool", StringComparison.OrdinalIgnoreCase))
            {
                return BridgeResponse.Fail("call_tool 请使用 action=call_tool，并设置 toolName、arguments（invoke_action 无法携带完整参数）");
            }

            // 回退：把 actionName 当作命令名执行（支持 Name / LocalizedName）
            if (IsDwgExportStatusBridgeCommandName(actionName))
            {
                PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
            }

            bool commandOk = ExecuteCommandWithOptionalAssemblyOutput(request, actionName);
            if (commandOk)
            {
                BridgeResponse okResp = BridgeResponse.Ok($"已执行命令: {actionName}");
                if (IsDwgExportStatusBridgeCommandName(actionName))
                {
                    AttachConsumedDwgMarkHintsIfAny(okResp);
                }

                return okResp;
            }

            return BridgeResponse.Fail($"未找到可执行动作: {actionName}");
        }

        private List<BridgeCommandInfo> GetBridgeCommandsSnapshot()
        {
            return _commandRegistry.Values
                .Select(method =>
                {
                    var attr = method.GetCustomAttribute<CommandAttribute>();
                    if (attr == null)
                    {
                        return null;
                    }

                    return new BridgeCommandInfo
                    {
                        Id = attr.Id,
                        Name = attr.Name ?? string.Empty,
                        LocalizedName = attr.LocalizedName ?? string.Empty,
                        Tooltip = attr.Tooltip ?? string.Empty
                    };
                })
                .Where(x => x != null)
                .GroupBy(x => x!.Id)
                .Select(g => g.First()!)
                .OrderBy(x => x.Id)
                .ToList();
        }

        private List<BridgeActionInfo> GetBridgeActionsSnapshot()
        {
            var result = new List<BridgeActionInfo>
            {
                new BridgeActionInfo
                {
                    Name = "create_variant",
                    Description = "新建机型（参数: argument=机型名称）"
                },
                new BridgeActionInfo
                {
                    Name = "capture_assembly_equations",
                    Description = "从装配体采集方程式到当前机型"
                },
                new BridgeActionInfo
                {
                    Name = "list_current_variant_equations",
                    Description = "查看当前机型方程式（可选参数: argument=关键词）"
                },
                new BridgeActionInfo
                {
                    Name = "update_current_variant_equation",
                    Description = "更新当前机型方程值（参数: equationVariable, equationValue, applyNow）"
                },
                new BridgeActionInfo
                {
                    Name = "get_work_projects_xml",
                    Description = "读取插件本地 work_projects.xml（响应字段 workProjectsXml）"
                },
                new BridgeActionInfo
                {
                    Name = "set_work_projects_xml",
                    Description = "写入 work_projects.xml（参数: workProjectsXml）"
                },
                new BridgeActionInfo
                {
                    Name = "get_bound_assembly",
                    Description = "读取当前绑定装配体路径（响应 boundAssemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "get_active_assembly_path",
                    Description = "读取 SolidWorks 当前活动已保存装配体路径（响应 assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "ai_get_active_assembly_name",
                    Description = "（AI 专用）当前活动已保存装配体文件名与路径（响应 assemblyName、assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "get_active_document_path",
                    Description = "当前活动已保存零件/装配/工程图路径（响应 activeDocumentPath、activeDocumentExtension、activeDocumentFileName）"
                },
                new BridgeActionInfo
                {
                    Name = "open_document",
                    Description = "打开磁盘上的 .sldprt / .sldasm / .slddrw 并激活（参数 documentPath 或 partPath）"
                },
                new BridgeActionInfo
                {
                    Name = "create_drum_surface_part_and_insert",
                    Description = "按模板两头模拟装配体修改中心距并导出 11齿/14齿+节数命名的 SLDPRT；同名文件直接复用，再插入当前装配体"
                },
                new BridgeActionInfo
                {
                    Name = "set_bound_assembly",
                    Description = "设置绑定装配体（参数: boundAssemblyPath 或 argument，空则清空）"
                },
                new BridgeActionInfo
                {
                    Name = "cancel_current_command",
                    Description = "请求中止当前可取消的 SolidWorks 批量命令（与 Esc 同源；刷新模型、批量导出等）"
                },
                new BridgeActionInfo
                {
                    Name = "refresh_part_drawing_status",
                    Description = "优先当前活动装配体窗口刷新出图状态（不会因旧绑定子装配体拽回上一级）；无活动装配体时回退绑定/缓存路径。传 skipConfigWrite=true 跳过写配置"
                },
                new BridgeActionInfo
                {
                    Name = "refresh_model_and_workflow",
                    Description = "与 refresh_part_drawing_status 相同：优先当前活动装配体刷新并写 work_projects.xml。传 skipConfigWrite=true 跳过写配置"
                },
                new BridgeActionInfo
                {
                    Name = "read_part_drawing_status_latest",
                    Description = "仅读 %AppData% 下 part_drawing_status_latest.json（不访问 SolidWorks；响应当前列表与时间戳）"
                },
                new BridgeActionInfo
                {
                    Name = "read_refresh_plan_progress",
                    Description = "仅读 %AppData% 下 refresh_plan_progress.json（刷新模型进度窗口轮询用）"
                },
                new BridgeActionInfo
                {
                    Name = "list_assembly_part_file_paths",
                    Description = "从已打开装配体 BOM 列出各零件 SLDPRT/SLDASM 与同级 SLDDRW 完整路径（可选 assemblyPath、keyword 过滤零件名）"
                },
                new BridgeActionInfo
                {
                    Name = "capture_feudal3d_structure",
                    Description = "仅读取当前装配层级、组件位姿及配合引用，不进行几何导出"
                },
                new BridgeActionInfo
                {
                    Name = "export_feudal3d_exact_part",
                    Description = "导出已加载零件的精确 STEP 与原始特征尺寸；documentPath、destinationPath、arguments.configuration；不覆盖源文件"
                },
                new BridgeActionInfo
                {
                    Name = "capture_feudal3d_sheet_part",
                    Description = "把已解析的钣金零件反推成 feudal3d 钣金定义（基体法兰轮廓+边线法兰树，mm 零件空间，与前端 Feudal3dDocument.sheet 同构）；documentPath、可选 arguments.configuration；纯几何测量（板厚/折弯角/半径/长度），孔与成形特征不复刻"
                },
                new BridgeActionInfo
                {
                    Name = "capture_feudal3d_assembly",
                    Description = "读取活动装配配置的完整组件层级、变换、配合引用及新导出的几何，返回 Feudal3D 装配快照"
                },
                new BridgeActionInfo
                {
                    Name = "export_assembly_glb",
                    Description = "把装配体用 SolidWorks 原生 SaveAs 导出整机型 GLB 并按修改时间缓存（响应 assemblyGlbPath / assemblyPath / assemblyGlbComponentRows 组件清单；自选下料页网页端 3D 点选用）"
                },
                new BridgeActionInfo
                {
                    Name = "sync_whole_machine_part_bom",
                    Description = "从当前已打开装配体收集已标注整机的零件 BOM，写入备料计算库（不导出 Excel；可选 assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "mark_painted_part",
                    Description = "标注单个零件/子装配体为喷漆件：写入向量库 paint_color（documentPath；paintColor 如 RAL7001灰色、7001、喷漆7001；不改 SW 文档属性）"
                },
                new BridgeActionInfo
                {
                    Name = "mark_painted_parts_batch",
                    Description = "批量标注喷漆件：按 keyword 过滤装配体 BOM 中的子装配体（默认 onlySubAssemblies=true）；或 documentPaths 显式列表；paintColor 必填"
                },
                new BridgeActionInfo
                {
                    Name = "assembly_part_by_name",
                    Description = "按装配体 BOM 零件名称查询或标注喷漆件：partName/keyword 必填；无 paintColor 时只查向量库；有 paintColor 时写入库内 paint_color；onlySubAssemblies 默认 false"
                },
                new BridgeActionInfo
                {
                    Name = "calculate_part_quantity",
                    Description = "计算零件数量（与刷新模型 BOM「数量」列同源算法）：partName/keyword 必填；响应 partQuantity.totalQuantity 与 sources[]（逐行 BOM 数量 + 装配树实例父链、压缩实例单列），用于核对 BOM 数量与实际件数差异"
                },
                new BridgeActionInfo
                {
                    Name = "test_vector_similarity",
                    Description = "调试向量相似度：arguments.text1、arguments.text2；返回 data.score、normalized1、normalized2、error"
                },
                new BridgeActionInfo
                {
                    Name = "list_assembly_face_semantics",
                    Description = "扫描装配体各零件配合候选面（faceRoleSummary + guessedRole/面索引；keyword 可为零件名或子装配体名如 593.5装配中间杆；亦可显式 scopeComponentKeyword）"
                },
                new BridgeActionInfo
                {
                    Name = "sample_part_face_point_cloud",
                    Description = "采样当前零件（或装配体选中零件）各面三角网格与边环，并匹配已标注面拓扑；响应 partFaceCloudRows（meshVertices/meshIndices/loops）。可选 documentPath"
                },
                new BridgeActionInfo
                {
                    Name = "label_part_face",
                    Description = "把选中面名称写入 topology_labels.db（faceIndex + faceLabel 如 轴承孔面；可选 bodyName、documentPath）"
                },
                new BridgeActionInfo
                {
                    Name = "clear_part_face_label",
                    Description = "清除指定面的名称标注（faceIndex；可选 bodyName、documentPath）"
                },
                new BridgeActionInfo
                {
                    Name = "list_part_face_label_catalog",
                    Description = "列出面名称类别（默认含轴承孔面/普通孔面/配合面/轴承轴面/外攻牙面/内攻牙面及各类公差）和已标注零件；响应 partFaceLabelVocabulary、partFaceCategoryRows、partFaceLabeledParts"
                },
                new BridgeActionInfo
                {
                    Name = "add_part_face_label_category",
                    Description = "增加面名称类别（faceLabel，如 安装面）"
                },
                new BridgeActionInfo
                {
                    Name = "delete_part_face_label_category",
                    Description = "删除面名称类别并清除所有该名称的面标注（faceLabel）"
                },
                new BridgeActionInfo
                {
                    Name = "set_part_face_category_tolerance",
                    Description = "为面名称类别设置上下偏差（faceLabel + upperDev/lowerDev，单位 mm；两边空则清除）。new_drw_cnc 标注该类面时写入工程图尺寸上下公差"
                },
                new BridgeActionInfo
                {
                    Name = "select_part_drawing_row",
                    Description = "在装配体中选中 BOM 行对应零件（参数: partName；可选 assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "run_part_drawing_newdrw",
                    Description = "零件出图状态页：静默打开零件并执行 newdrw（参数: partPath；可选 assemblyPath、partName）"
                },
                new BridgeActionInfo
                {
                    Name = "add_part_drawing_info_table",
                    Description = "为零件工程图添加/重建右下角零件信息表（newdrw「添加表格」同口径，不重建视图/标注；参数: partPath；可选 assemblyPath；活动文档为目标工程图时可省略 partPath）"
                },
                new BridgeActionInfo
                {
                    Name = "set_part_drawing_mark",
                    Description = "标记或取消标记零件出图状态行（参数: partName、marked；可选 assemblyPath、partPath）"
                },
                new BridgeActionInfo
                {
                    Name = "clear_part_drawing_status",
                    Description = "清除零件出图状态：删除最新快照 JSON 与当前装配体持久化项目、清空绑定装配体；之后复制工程图到剪贴板不再把 DWG 额外复制到订单（装配体）文件夹"
                },
                new BridgeActionInfo
                {
                    Name = "scan_drawing_tolerances",
                    Description = "扫描工程图尺寸公差写入 drawing_tolerances.db（整图替换）：当前活动 .slddrw，或传 documentPath 指定工程图静默扫描；可选 assemblyPath 记录所属装配体"
                },
                new BridgeActionInfo
                {
                    Name = "list_drawing_tolerances",
                    Description = "读取 drawing_tolerances.db 公差记录（search 模糊匹配零件名/公差文本/尺寸名；可选 partName、documentPath 精确过滤；limit 默认 500）"
                },
                new BridgeActionInfo
                {
                    Name = "query_plugin_logs",
                    Description = "查询插件日志库 plugin_logs.db（标注配合等过程日志不进 AI 对话窗口，用本动作查）。keyword/search 匹配行字段 plugin/title/callerFolder/日期，不搜正文；recordId 取单条；summaryOnly=true 只返回标题；limit 默认 30。别名 list_plugin_logs"
                },
                new BridgeActionInfo
                {
                    Name = "create_guide_roller",
                    Description = "新建尼龙导向滚轮：默认外径70/长120/通孔27/两端沉孔47深14/R8；documentPath必填；arguments可传templatePath及各毫米参数；公差+0.030/+0.015；核对单实体与同轴孔后保存SLDPRT/STEP，不覆盖文件"
                },
                new BridgeActionInfo
                {
                    Name = "create_hex_step_shaft",
                    Description = "新建六角阶梯轴及 M12/M16 盲螺纹孔并保存（documentPath 必填；arguments 可设 acrossFlatsMm/hexLengthMm/shaftDiameterMm/shaftLengthMm，默认24/95/20/120；不覆盖文件）"
                },
                new BridgeActionInfo
                {
                    Name = "create_empty_assembly",
                    Description = "新建空装配体并保存（参数: documentPath 保存完整路径）"
                },
                new BridgeActionInfo
                {
                    Name = "insert_assembly_component",
                    Description = "向已打开装配体插入零件或子装配体（参数: componentPath；可选 assemblyPath；默认插入到原点）"
                },
                new BridgeActionInfo
                {
                    Name = "copy_mated_component_adjacent",
                    Description = "按当前视图向右，把已配合零件（如短链条）复制到相邻同型号零件并重建同样配合（参数: keyword 如 11齿26节）"
                },
                new BridgeActionInfo
                {
                    Name = "stagger_chain_to_lower_sprocket",
                    Description = "把短链条从双塔上层链轮改到底层（替换重合顶点后重建配合；keyword 默认最近插入的 11齿26节）"
                },
                new BridgeActionInfo
                {
                    Name = "capture_active_view",
                    Description = "截取当前图形窗口 PNG（不改视角；可选 destinationPath；响应 screenshotPath；别名 screenshot_active_view）"
                },
                new BridgeActionInfo
                {
                    Name = "visualize_mate_faces",
                    Description = "采样配合实体点云并写入历史 PNG（不改 SW 颜色；keyword 过滤；响应 mateFaceVisualRows / screenshotPath）。加配合前应先看面。"
                },
                new BridgeActionInfo
                {
                    Name = "visualize_planned_mate_faces",
                    Description = "配合前拟用面预览：取 mateNames 指定的现有配合，按 replacements（源组件短名→目标组件短名）把引用实体映射到目标实例后采样 GLB+点云（不新增/修改配合；可选 keyword 作历史索引；响应 mateFaceVisualRows / assemblyPlanLines / mateFaceVisualHistoryId）"
                },
                new BridgeActionInfo
                {
                    Name = "add_planned_mate",
                    Description = "按拟用面映射真正补配合：解析 mateNames+replacements 后 AddMate5（类型/对齐/反转沿用源配合），建完重建并保存装配体；可选 keyword 自动采样配合面历史（source=add_planned_mate）。先 visualize_planned_mate_faces 核对再用"
                },
                new BridgeActionInfo
                {
                    Name = "delete_mate",
                    Description = "按 mateNames 删除装配体特征树配合并重建保存（别名 delete_mates），用于撤销 add_planned_mate"
                },
                new BridgeActionInfo
                {
                    Name = "list_mate_face_visuals",
                    Description = "列出配合面核对历史（E:\\my_data\\mate_face_visuals；可选 keyword；响应 mateFaceVisualHistoryRows）"
                },
                new BridgeActionInfo
                {
                    Name = "read_mate_face_visual",
                    Description = "按 id 读取一条配合面历史点云（参数 argument 或 keyword 为历史 id）"
                },
                new BridgeActionInfo
                {
                    Name = "pack_assembly",
                    Description = "Pack and Go 打包当前装配体（包括工程图、展平到最少文件夹；参数: destinationPath；可选 assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "pack_model",
                    Description = "在当前装配体目录下创建同名子文件夹，单一文件夹模式 Pack and Go；copySheetAndTubeFolders=true 时复制同级钣金/方管；compressToZip=true 时再压成同名 zip（缺目录仍打包并提示；过程写入插件日志）"
                },
                new BridgeActionInfo
                {
                    Name = "register_mate_annotations",
                    Description = "静默采集配合到模板：有选中采所选，无选中采根装配体全部；面→WL 拓扑，边/点→点云（可选 templateId、assemblyPath；别名 register_all_mate_annotations）"
                },
                new BridgeActionInfo
                {
                    Name = "restore_mate_annotations",
                    Description = "静默按配合模板重建：零件名核心匹配；面用 WL，边/点用点云后 AddMate（可选 templateId、assemblyPath、mateNames）"
                },
                new BridgeActionInfo
                {
                    Name = "list_assembly_mates",
                    Description = "列出当前装配体特征树配合（assemblyMateRows 含零件名/实体；latestInsertedMateGroups 为按组件 ID 最近插入的顶层件及其配合；latestInserted=true 只返回后者；可选 limit、mateNames 选中高亮）"
                },
                new BridgeActionInfo
                {
                    Name = "sample_assembly_mate_point_cloud_preview",
                    Description = "采样当前装配体各零件点云（响应 assemblyComponentPointClouds；summaryOnly=true 只返回点数/包围盒不传坐标）"
                },
                new BridgeActionInfo
                {
                    Name = "read_part_drawing_dimensions",
                    Description = "读取出图尺寸历史 SQLite（可选 search 模糊搜零件名/材质；响应 partDrawingDimensionRows 含 materialDisplay、isStainless、thicknessMm）"
                },
                new BridgeActionInfo
                {
                    Name = "lookup_part_assembly_membership",
                    Description = "查询零件所属装配体索引 SQLite（可选 search/partPath/partName 模糊搜；响应 partAssemblyMembershipRows 含 assemblyPath）"
                },
                new BridgeActionInfo
                {
                    Name = "set_part_material",
                    Description = "打开 .sldprt 并设置材质：201/SUS201 写设计树 sus201 并同步「材料」属性；其它文本直接写「材料」（参数 documentPath、material）"
                },
                new BridgeActionInfo
                {
                    Name = "set_part_quantity",
                    Description = "打开 .sldprt 并写入自定义属性「数量」（参数 documentPath、quantity，至少 1）"
                },
                new BridgeActionInfo
                {
                    Name = "list_part_equations",
                    Description = "打开 .sldprt 并列出全局变量方程式（参数 documentPath；可选 keyword 过滤变量名/值）"
                },
                new BridgeActionInfo
                {
                    Name = "get_selected_face_normals",
                    Description = "读取当前活动零件/装配体选择集中各面的法向、主方向轴、面积与参考点（需先在 SW 中选中面）"
                },
                new BridgeActionInfo
                {
                    Name = "apply_part_equation",
                    Description = "打开 .sldprt 并改全局变量方程式（documentPath；equationVariable/keyword 定位；equationValue 或 equationDelta 二选一；自动同步零件/装配体名中的长度数字）"
                },
                new BridgeActionInfo
                {
                    Name = "lookup_type4_deduction",
                    Description = "查 Type=4 板厚→扣除表 type4_deduction_table.json（参数 thicknessMm，如 2.75→4.6；省略则返回完整表；不访问 SolidWorks）"
                },
                new BridgeActionInfo
                {
                    Name = "calc_fixed_beam_mount_hole_length",
                    Description = "固定梁实际长度：中心距默认 95 mm（centerDistanceMm）；11 齿总离边 65–中心距（单边离边 32.5–中心距/2）、14 齿总离边 75–中心距（单边离边 37.5–中心距/2）；总离边=2×单边离边（designLengthMm；不访问 SolidWorks）"
                },
                new BridgeActionInfo
                {
                    Name = "apply_fixed_beam_equations",
                    Description = "固定梁写入：优先按尺寸名；keyword 空则下列出固定梁与链条护板供选择（一次应用一个）"
                },
                new BridgeActionInfo
                {
                    Name = "apply_power_roller_line_equations",
                    Description = "动力滚筒线整体改方程式：固定梁+链条护板（11齿规则）+拉杆方管（总长−(离边+中心距+81.25)×2）；designLengthMm+centerDistanceMm 必填"
                },
                new BridgeActionInfo
                {
                    Name = "apply_chain_transmission_equations",
                    Description = "链传动装配体写 SW 方程式：电机垂直距/中心距；motorVerticalDistanceMm+centerDistanceMm 必填"
                },
                new BridgeActionInfo
                {
                    Name = "list_dimension_change_records",
                    Description = "列出模型尺寸变更规则库（可选 search/limit；库路径 E:\\my_data\\part_dimension_changes.db）"
                },
                new BridgeActionInfo
                {
                    Name = "add_dimension_change_record",
                    Description = "新增尺寸变更规则：keyword=匹配键（如 固定梁）；oldValueMm/newValueMm；featureDescription（如 滚筒固定孔）；matchType 可选"
                },
                new BridgeActionInfo
                {
                    Name = "check_dimension_changes",
                    Description = "检查当前零件拓扑是否仍含旧直径圆（匹配功能构件/零件名；命中则弹窗；响应 dimensionChangeHits）"
                },
                new BridgeActionInfo
                {
                    Name = "reload_plugin",
                    Description = "热重载业务 sw_plugin.dll（需 Loader 壳；deploy 新 slot 后调用）"
                },
                new BridgeActionInfo
                {
                    Name = "open_plugin_tools",
                    Description = "打开「插件工具」命令筛选弹窗（兼容旧名 ensure_plugin_tools_task_pane）"
                },
                new BridgeActionInfo
                {
                    Name = "ensure_plugin_tools_task_pane",
                    Description = "兼容别名：同 open_plugin_tools，打开「插件工具」弹窗"
                },
                new BridgeActionInfo
                {
                    Name = "get_plugin_host_info",
                    Description = "返回 Loader/业务 DLL 路径与构建时间戳"
                },
                new BridgeActionInfo
                {
                    Name = "list_tools",
                    Description = "MCP 风格：列出全部可调用工具（含 sw_cmd_{id} 与流程/机型工具）"
                },
                new BridgeActionInfo
                {
                    Name = "call_tool",
                    Description = "请改用 action=call_tool + toolName + arguments（JSON 对象）"
                },
                new BridgeActionInfo
                {
                    Name = "calculate_chain_transmission",
                    Description = "计算链传动齿轮位置（参数: pitchCircleDiameterMm=节圆直径mm, toothCount=齿数, centerDistanceMm=中心距mm, rangeStartMm=起始距离mm, rangeEndMm=结束距离mm；默认45.16/11/120/80/150）"
                }
            };

            var commandActions = _commandRegistry.Values
                .Select(method => method.GetCustomAttribute<CommandAttribute>())
                .Where(attr => attr != null)
                .Select(attr => new BridgeActionInfo
                {
                    Name = attr!.LocalizedName ?? attr.Name ?? string.Empty,
                    Description = attr.Tooltip ?? "执行插件命令"
                })
                .Where(x => !string.IsNullOrWhiteSpace(x.Name))
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First());

            result.AddRange(commandActions);
            return result;
        }

        private BridgeResponse ListCurrentVariantEquations(string keyword)
        {
            var control = GetEquationModelTaskPaneControl();
            if (control == null)
            {
                return BridgeResponse.Fail("机型方程式控件未初始化");
            }

            bool ok = control.TryGetCurrentVariantEquationsFromAi(keyword, out var equations, out string message);
            if (!ok)
            {
                return BridgeResponse.Fail(message);
            }

            var data = equations.Select(e => new BridgeEquationInfo
            {
                Part = e.PartDisplayLabel ?? "",
                Index = e.EquationIndex + 1,
                Variable = e.VariableName ?? "",
                Value = e.ValueExpression ?? ""
            }).ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = message,
                Equations = data
            };
        }

        private BridgeResponse UpdateCurrentVariantEquation(BridgeRequest request)
        {
            var control = GetEquationModelTaskPaneControl();
            if (control == null)
            {
                return BridgeResponse.Fail("机型方程式控件未初始化");
            }

            string variableName = (request.EquationVariable ?? string.Empty).Trim();
            string newValue = (request.EquationValue ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(variableName) && !string.IsNullOrWhiteSpace(request.Argument))
            {
                ParseEquationArgument(request.Argument, out variableName, out newValue);
            }

            if (string.IsNullOrWhiteSpace(variableName))
            {
                return BridgeResponse.Fail("equationVariable 不能为空");
            }

            if (string.IsNullOrWhiteSpace(newValue))
            {
                return BridgeResponse.Fail("equationValue 不能为空");
            }

            bool ok = control.TryUpdateCurrentVariantEquationFromAi(variableName, newValue, request.ApplyNow, out string message);
            return ok ? BridgeResponse.Ok(message) : BridgeResponse.Fail(message);
        }

        private static JObject McpObjectSchema(string description, params (string prop, string type, string propDesc)[] props)
        {
            var properties = new JObject();
            foreach (var (prop, type, propDesc) in props)
            {
                var p = new JObject { ["type"] = type };
                if (!string.IsNullOrEmpty(propDesc))
                {
                    p["description"] = propDesc;
                }

                properties[prop] = p;
            }

            var root = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (!string.IsNullOrEmpty(description))
            {
                root["description"] = description;
            }

            return root;
        }

        private static JObject McpNoArgsSchema(string description)
        {
            var root = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject()
            };
            if (!string.IsNullOrEmpty(description))
            {
                root["description"] = description;
            }

            return root;
        }

        private List<BridgeMcpToolInfo> GetMcpToolsSnapshot()
        {
            var tools = new List<BridgeMcpToolInfo>();
            foreach (var kv in _commandRegistry.OrderBy(x => x.Key))
            {
                var attr = kv.Value.GetCustomAttribute<CommandAttribute>();
                if (attr == null)
                {
                    continue;
                }

                tools.Add(
                    new BridgeMcpToolInfo
                    {
                        Name = $"sw_cmd_{attr.Id}",
                        Description =
                            $"[Command {attr.Id}] {attr.LocalizedName} / {attr.Name} — {attr.Tooltip}",
                        InputSchema = McpNoArgsSchema("无参数；依赖 SolidWorks 当前文档。")
                    });
            }

            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_work_projects_xml",
                    Description = "读取本地 work_projects.xml",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_work_projects_xml",
                    Description = "写入 work_projects.xml",
                    InputSchema = McpObjectSchema(
                        "arguments.workProjectsXml 必填",
                        ("workProjectsXml", "string", "完整 XML 文本"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_bound_assembly",
                    Description = "读取 WorkProjectContext 绑定装配体路径",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_active_assembly_path",
                    Description = "读取当前活动文档若为已保存装配体则返回其完整路径（响应 assemblyPath）",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ai_get_active_assembly_name",
                    Description = "【AiBridge】读取当前活动已保存装配体显示名（文件名，响应 assemblyName）及完整路径（assemblyPath）",
                    InputSchema = McpNoArgsSchema("无参数；与 get_active_assembly_path 并存，多返回 assemblyName。")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_active_document_path",
                    Description = "读取当前活动已保存的零件/装配/工程图完整路径（activeDocumentPath）与扩展名（.sldprt/.sldasm/.slddrw）",
                    InputSchema = McpNoArgsSchema("无参数；需对应类型文档已保存。")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "open_document",
                    Description = "打开磁盘上的 .sldprt / .sldasm / .slddrw 并激活为当前文档",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath 必填",
                        ("documentPath", "string", "完整路径"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_bound_assembly",
                    Description = "设置绑定装配体（空字符串清除）",
                    InputSchema = McpObjectSchema(
                        "arguments.boundAssemblyPath 可选",
                        ("boundAssemblyPath", "string", "完整路径"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "create_variant",
                    Description = "新建机型变体",
                    InputSchema = McpObjectSchema(
                        "arguments.variantName 必填",
                        ("variantName", "string", "机型名称"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "capture_assembly_equations",
                    Description = "从当前装配体采集方程式到当前机型",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_current_variant_equations",
                    Description = "列出当前机型方程式",
                    InputSchema = McpObjectSchema(
                        "arguments.keyword 可选",
                        ("keyword", "string", "过滤关键词"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "update_current_variant_equation",
                    Description = "更新当前机型某条方程式",
                    InputSchema = McpObjectSchema(
                        "arguments.equationVariable / equationValue 必填",
                        ("equationVariable", "string", "变量名"),
                        ("equationValue", "string", "新值表达式"),
                        ("applyNow", "boolean", "是否立即应用到模型"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "refresh_part_drawing_status",
                    Description = "优先当前活动装配体窗口刷新出图状态（不会因旧绑定子装配体拽回上一级）；无活动装配体时回退绑定/缓存。传 skipConfigWrite=true 跳过写配置",
                    InputSchema = McpNoArgsSchema("skipConfigWrite: bool = false 跳过写入 work_projects.xml 等项目文件")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "refresh_model_and_workflow",
                    Description = "与 refresh_part_drawing_status 相同：优先当前活动装配体刷新并更新 work_projects.xml。传 skipConfigWrite=true 跳过所有配置写入",
                    InputSchema = McpNoArgsSchema("skipConfigWrite: bool = false 跳过写入配置")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "calculate_part_quantity",
                    Description = "计算零件数量（与刷新模型 BOM「数量」列同源算法），返回 totalQuantity 与数量来源 sources[]（逐行 BOM 数量、装配树实例父链、压缩实例单列）；用于核对 BOM 数量与实际件数差异",
                    InputSchema = McpObjectSchema(
                        "arguments.partName / keyword 必填（零件号，先精确同名、未命中退回包含匹配）；assemblyPath 可选",
                        ("partName", "string", "零件号或包含关键字"),
                        ("assemblyPath", "string", "可选：目标装配体路径，缺省用当前活动装配体"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "read_part_drawing_status_latest",
                    Description = "只读 part_drawing_status_latest.json，不打开 SolidWorks",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "read_refresh_plan_progress",
                    Description = "读取刷新模型 plan 窗口进度 JSON，不打开 SolidWorks",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "read_part_drawing_dimensions",
                    Description = "读取出图尺寸历史（E:\\my_data\\part_drawing_dimensions.db）；含材质 materialDisplay、板厚 thicknessMm、isStainless。整数板厚弹窗时可 search 类似零件名判断是否不锈钢。",
                    InputSchema = McpObjectSchema(
                        "arguments.search 可选（零件名/材质关键字）；limit 默认 500",
                        ("search", "string", "模糊搜索零件名、材质、路径等"),
                        ("limit", "integer", "返回条数上限，默认 500"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "lookup_part_assembly_membership",
                    Description = "查询零件所属装配体索引（E:\\my_data\\part_assembly_membership.db）；drw2dwg 按「所属装配体」落盘时解析 assemblyPath。",
                    InputSchema = McpObjectSchema(
                        "arguments.search 可选（零件名/路径/装配体名）；limit 默认 500",
                        ("search", "string", "模糊搜索零件名、零件路径、工程图路径、装配体名或装配体路径"),
                        ("limit", "integer", "返回条数上限，默认 500"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_part_material",
                    Description = "打开零件并设置材质：201/SUS201 应用设计树 sus201 并同步「材料」自定义属性；其它如 SUS 2.00 直接写「材料」",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath、material 必填",
                        ("documentPath", "string", "零件 .sldprt 完整路径"),
                        ("material", "string", "201、SUS201、SUS 2.00、SPPC 3.00 等"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_part_quantity",
                    Description = "打开零件并写入自定义属性「数量」（BOM/出图尺寸记录同源）",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath、quantity 必填",
                        ("documentPath", "string", "零件 .sldprt 完整路径"),
                        ("quantity", "integer", "件数，至少 1"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_part_equations",
                    Description = "打开零件并列出全局变量方程式（不含尺寸方程）",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath 必填；keyword 可选",
                        ("documentPath", "string", "零件 .sldprt 完整路径"),
                        ("keyword", "string", "过滤变量名或方程右侧值"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_selected_face_normals",
                    Description = "读取当前活动文档选择集中各面的法向、主方向轴与参考点（需先在 SW 中选中面）",
                    InputSchema = McpObjectSchema("无参数；使用当前活动零件或装配体与现有选择集")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "apply_part_equation",
                    Description = "打开零件并修改全局变量方程式；可写绝对值或 delta；未指定变量时尝试用文件名前缀数值匹配",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath 必填；equationValue 或 equationDelta 二选一",
                        ("documentPath", "string", "零件 .sldprt 完整路径"),
                        ("equationVariable", "string", "变量名（可选，支持模糊）"),
                        ("keyword", "string", "变量名/值过滤（可选）"),
                        ("equationValue", "string", "新值表达式，如 593.5"),
                        ("equationDelta", "number", "在现有值上加减，如 -4"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "lookup_type4_deduction",
                    Description = "查 Type=4 钣金折弯扣除表（type4_deduction_table.json）；如板厚 2.75 mm 对应扣除 4.6 mm",
                    InputSchema = McpObjectSchema(
                        "arguments.thicknessMm 可选；省略则返回完整表",
                        ("thicknessMm", "number", "板厚 mm，如 2.75、3、1.8"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "calc_fixed_beam_mount_hole_length",
                    Description = "固定梁实际长度：中心距默认 95 mm；11 齿总离边 65–中心距（单边离边 32.5–中心距/2）、14 齿总离边 75–中心距（单边离边 37.5–中心距/2）；总离边=2×单边离边；如中心距 120、设计 2700",
                    InputSchema = McpObjectSchema(
                        "arguments.designLengthMm 必填（查询时）；centerDistanceMm 可选",
                        ("designLengthMm", "number", "设计长度 mm，如 2700、2000"),
                        ("centerDistanceMm", "number", "链轮中心距/节距 mm，默认 95；如 120"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "apply_fixed_beam_equations",
                    Description = "固定梁写入：优先按尺寸名 总长/离边/孔数/中心距，否则回退方程式；均缺返回 needsDimensionMapping；11 齿规则；孔数=段数+1",
                    InputSchema = McpObjectSchema(
                        "arguments.designLengthMm 必填；documentPath 或 keyword(固定梁) 定位零件",
                        ("designLengthMm", "number", "设计长度 mm"),
                        ("centerDistanceMm", "number", "中心距 mm；省略则读尺寸名/方程式「中心距」"),
                        ("documentPath", "string", "固定梁/链条护板 .sldprt 路径"),
                        ("keyword", "string", "零件名过滤；空=下列出固定梁与链条护板；可只填其一"),
                        ("assemblyPath", "string", "装配体路径（可选）"),
                        ("toothKey", "string", "齿型，默认 11"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "apply_power_roller_line_equations",
                    Description = "动力滚筒线整体改 SW 方程式：固定梁+链条护板（11齿）+拉杆方管（总长−(离边+中心距+81.25)×2）",
                    InputSchema = McpObjectSchema(
                        "arguments.designLengthMm、centerDistanceMm 必填；assemblyPath 可选",
                        ("designLengthMm", "number", "设计总长 mm"),
                        ("centerDistanceMm", "number", "链轮中心距 mm"),
                        ("assemblyPath", "string", "装配体路径（可选，默认当前活动装配体）"),
                        ("toothKey", "string", "齿型，默认 11"),
                        ("pullRodEndMarginMm", "number", "拉杆端部余量，默认 81.25"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "apply_chain_transmission_equations",
                    Description = "链传动装配体写 SW 方程式：电机垂直距/中心距",
                    InputSchema = McpObjectSchema(
                        "arguments.motorVerticalDistanceMm+centerDistanceMm 必填；documentPath 或 assemblyPath 定位装配体",
                        ("motorVerticalDistanceMm", "number", "电机垂直距 mm"),
                        ("centerDistanceMm", "number", "中心距 mm"),
                        ("documentPath", "string", "链传动 .sldasm 路径"),
                        ("assemblyPath", "string", "父装配体路径（可选，用于搜索子装配体）"),
                        ("keyword", "string", "子装配体名关键字，默认 传动"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_dimension_change_records",
                    Description = "列出模型尺寸变更规则（功能构件/零件名 → 旧直径应改为新直径）",
                    InputSchema = McpObjectSchema(
                        "arguments.search / limit 可选",
                        ("search", "string", "模糊搜索匹配键或特征说明"),
                        ("limit", "integer", "条数上限，默认 500"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "add_dimension_change_record",
                    Description = "新增尺寸变更规则：下次匹配零件时检查拓扑圆直径是否仍为旧值",
                    InputSchema = McpObjectSchema(
                        "arguments.keyword、oldValueMm、newValueMm 必填",
                        ("keyword", "string", "匹配键，如 固定梁"),
                        ("featureDescription", "string", "特征说明，如 滚筒固定孔"),
                        ("oldValueMm", "number", "旧直径 mm"),
                        ("newValueMm", "number", "新直径 mm"),
                        ("matchType", "string", "functional_component_contains（默认）/ part_name_contains / functional_component_exact"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "check_dimension_changes",
                    Description = "检查当前零件拓扑是否仍含旧直径圆孔并弹窗提示",
                    InputSchema = McpObjectSchema(
                        "无参数则检查当前活动零件；或 arguments.documentPath",
                        ("documentPath", "string", "已打开的零件完整路径"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "reload_plugin",
                    Description = "热重载 core 目录中新 slot 的业务 sw_plugin.dll（Loader 壳模式）",
                    InputSchema = McpObjectSchema("无参数；请先 deploy 新 slot 到 core/")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "open_plugin_tools",
                    Description = "打开「插件工具」命令筛选弹窗（兼容旧名 ensure_plugin_tools_task_pane）",
                    InputSchema = McpObjectSchema("无参数")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ensure_plugin_tools_task_pane",
                    Description = "兼容别名：同 open_plugin_tools，打开「插件工具」弹窗",
                    InputSchema = McpObjectSchema("无参数")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "get_plugin_host_info",
                    Description = "查询 Loader 与当前加载的业务 DLL 构建时间",
                    InputSchema = McpObjectSchema("无参数")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_assembly_part_file_paths",
                    Description = "列出装配体 BOM 各零件的 SLDPRT/SLDASM 与同级 SLDDRW 磁盘完整路径",
                    InputSchema = McpObjectSchema(
                        "arguments.assemblyPath / keyword 可选",
                        ("assemblyPath", "string", "已保存且已在 SW 中打开的装配体完整路径"),
                        ("keyword", "string", "零件名过滤子串，如 链条护板"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_assembly_mates",
                    Description = "列出装配体配合；含零件名。latestInsertedMateGroups 为最近插入顶层件及其配合",
                    InputSchema = McpObjectSchema(
                        "无参数列出全部；latestInserted 只返回最近插入相关；limit 控制最近件数",
                        ("assemblyPath", "string", "已保存且已在 SW 中打开的装配体完整路径"),
                        ("latestInserted", "boolean", "true 时 assemblyMateRows 只含最近插入顶层件相关配合"),
                        ("limit", "integer", "最近插入顶层件数，默认 3"),
                        ("mateNames", "array", "要在特征树中选中高亮的配合名"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "sync_whole_machine_part_bom",
                    Description = "从当前装配体收集已标注整机的零件 BOM 写入备料计算库（不导出 Excel）",
                    InputSchema = McpObjectSchema(
                        "arguments.assemblyPath 可选",
                        ("assemblyPath", "string", "已保存且已在 SW 中打开的装配体完整路径"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "mark_painted_part",
                    Description = "标注单个零件或子装配体为喷漆件（向量库 + paint_color；不弹窗、不改 SW 文档属性）",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath、paintColor 必填",
                        ("documentPath", "string", ".sldprt 或 .sldasm 完整路径"),
                        ("paintColor", "string", "RAL7001灰色、7001、喷漆7001 等"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "mark_painted_parts_batch",
                    Description = "批量标注喷漆件：按名称关键字过滤子装配体（默认 onlySubAssemblies=true）或 documentPaths 显式列表",
                    InputSchema = McpObjectSchema(
                        "arguments.paintColor 必填；keyword 或 documentPaths 二选一",
                        ("assemblyPath", "string", "已打开装配体完整路径（缺省当前活动装配体）"),
                        ("keyword", "string", "名称子串过滤，如 焊接"),
                        ("paintColor", "string", "RAL7001灰色、7001、喷漆7001 等"),
                        ("onlySubAssemblies", "boolean", "仅 .sldasm，默认 true"),
                        ("documentPaths", "array", "显式 .sldprt/.sldasm 路径列表（与 keyword 二选一）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "assembly_part_by_name",
                    Description = "按装配体 BOM 零件名称查询或标注喷漆件：无 paintColor 只查询；有 paintColor 则标注",
                    InputSchema = McpObjectSchema(
                        "arguments.partName 或 keyword 必填；paintColor 可选",
                        ("assemblyPath", "string", "已打开装配体完整路径（缺省当前活动装配体）"),
                        ("partName", "string", "BOM 零件名称子串，如 链条护板"),
                        ("keyword", "string", "同 partName"),
                        ("paintColor", "string", "标注时必填：RAL7001灰色、7001、喷漆7001 等"),
                        ("onlySubAssemblies", "boolean", "仅匹配子装配体，默认 false"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_assembly_face_semantics",
                    Description = "扫描装配体各零件配合候选面（faceRoleSummary + guessedRole/面索引）",
                    InputSchema = McpObjectSchema(
                        "仅返回配合候选面；过滤后再解析轻化零件",
                        ("assemblyPath", "string", "已保存且已在 SW 中打开的装配体完整路径"),
                        ("keyword", "string", "零件名或子装配体名过滤，如 593.5装配中间方管 / 593.5装配中间杆"),
                        ("scopeComponentKeyword", "string", "仅扫描该子装配体实例路径下的零件，如 593.5装配中间杆"),
                        ("includeInternal", "boolean", "是否包含内表面/孔壁，默认 false"),
                        ("minAreaMm2", "number", "面积下限 mm²，默认 5"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "sample_part_face_point_cloud",
                    Description = "采样当前零件或装配体选中零件的各面三角网格与边环，并按 WL 拓扑召回已标注面名称",
                    InputSchema = McpObjectSchema(
                        "无路径时用当前零件，或装配体中选中的零件",
                        ("documentPath", "string", "零件 .sldprt 完整路径（可选）"),
                        ("partPath", "string", "同 documentPath"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "label_part_face",
                    Description = "将面名称写入拓扑库 face_user_labels（下次同类拓扑可召回）",
                    InputSchema = McpObjectSchema(
                        "arguments.faceIndex、faceLabel 必填",
                        ("faceIndex", "number", "构图面节点 Id"),
                        ("faceLabel", "string", "面名称，如 轴承孔面"),
                        ("bodyName", "string", "实体名（多实体时建议传）"),
                        ("documentPath", "string", "零件路径，缺省当前零件"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "clear_part_face_label",
                    Description = "清除指定面的名称标注",
                    InputSchema = McpObjectSchema(
                        "arguments.faceIndex 必填",
                        ("faceIndex", "number", "构图面节点 Id"),
                        ("bodyName", "string", "实体名（可选）"),
                        ("documentPath", "string", "零件路径（可选）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_part_face_label_catalog",
                    Description = "列出面名称类别和已标注过面的零件",
                    InputSchema = McpObjectSchema("无参数")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "add_part_face_label_category",
                    Description = "增加面名称类别",
                    InputSchema = McpObjectSchema(
                        "arguments.faceLabel 必填",
                        ("faceLabel", "string", "新类别名，如 安装面"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "delete_part_face_label_category",
                    Description = "删除面名称类别，并删除所有使用该名称的面标注",
                    InputSchema = McpObjectSchema(
                        "arguments.faceLabel 必填",
                        ("faceLabel", "string", "要删除的类别名"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_part_face_category_tolerance",
                    Description = "为面名称类别设置上下偏差（new_drw_cnc 标注该类面时写入工程图尺寸上下公差）",
                    InputSchema = McpObjectSchema(
                        "arguments.faceLabel 必填；upperDev/lowerDev 为 mm 有符号偏差，均空则清除",
                        ("faceLabel", "string", "面名称类别，如 轴承孔面"),
                        ("upperDev", "number", "上偏差 mm，如 0.05"),
                        ("lowerDev", "number", "下偏差 mm，如 -0.05"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "select_part_drawing_row",
                    Description = "在已打开装配体中选中与 BOM 名称匹配的零件实例（Electron 零件出图表联动）",
                    InputSchema = McpObjectSchema(
                        "arguments.partName 必填；assemblyPath 可选（与刷新快照一致）",
                        ("partName", "string", "BOM 零件名称列文本"),
                        ("assemblyPath", "string", "已保存装配体完整路径（若当前活动文档不是该装配体则用于切换）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "run_part_drawing_newdrw",
                    Description = "零件出图状态页：静默打开零件并执行 newdrw（CommandInProgress，精简日志）",
                    InputSchema = McpObjectSchema(
                        "arguments.partPath 必填；assemblyPath 可选",
                        ("partPath", "string", "零件 .sldprt 完整路径"),
                        ("assemblyPath", "string", "出图时所属装配体完整路径（工艺流程/属性同步）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "add_part_drawing_info_table",
                    Description = "为零件工程图添加/重建右下角零件信息表（newdrw「添加表格」同口径，不重建视图/标注）",
                    InputSchema = McpObjectSchema(
                        "arguments.partPath 必填（活动文档已是目标工程图时可省略）；assemblyPath 可选",
                        ("partPath", "string", "零件 .sldprt 完整路径"),
                        ("assemblyPath", "string", "出图时所属装配体完整路径（解析 SLDDRW 上下文）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_part_drawing_mark",
                    Description = "标记或取消标记零件出图状态行（按装配体持久化）",
                    InputSchema = McpObjectSchema(
                        "arguments.partName、marked 必填；assemblyPath、partPath 可选",
                        ("partName", "string", "BOM 零件名称"),
                        ("marked", "boolean", "true 标记 / false 取消"),
                        ("assemblyPath", "string", "装配体完整路径（缺省读最新快照）"),
                        ("partPath", "string", "零件完整路径（优先匹配）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "clear_part_drawing_status",
                    Description = "清除零件出图状态（删最新快照 JSON 与当前装配体持久化项目、清空绑定装配体；copyfile 不再镜像 DWG 到订单文件夹）",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "scan_drawing_tolerances",
                    Description = "扫描工程图尺寸公差写入 drawing_tolerances.db（整图替换）：当前活动 .slddrw，或 documentPath 指定工程图静默扫描",
                    InputSchema = McpObjectSchema(
                        "无参数扫描当前活动工程图；documentPath 可指定 .slddrw 完整路径",
                        ("documentPath", "string", "工程图 .slddrw 完整路径（可选，缺省当前活动工程图）"),
                        ("assemblyPath", "string", "所属装配体完整路径（可选，记录上下文）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_drawing_tolerances",
                    Description = "读取 drawing_tolerances.db 公差记录（search 模糊匹配；partName/documentPath 精确过滤）",
                    InputSchema = McpObjectSchema(
                        "search 可选；partName、documentPath 可选；limit 默认 500",
                        ("search", "string", "模糊搜索零件名、公差文本或尺寸全名"),
                        ("partName", "string", "按零件名精确过滤"),
                        ("documentPath", "string", "按工程图完整路径过滤"),
                        ("limit", "integer", "返回条数上限，默认 500"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "query_plugin_logs",
                    Description = "查询插件日志库 plugin_logs.db（register_mate_annotation 等过程日志不进对话窗口，用本工具查）。keyword 匹配行字段（标题/插件/调用文件夹），不搜正文",
                    InputSchema = McpObjectSchema(
                        "无参数返回最近日志摘要；keyword 搜行字段；recordId 取单条全文",
                        ("keyword", "string", "模糊匹配 plugin/title/callerFolder/日期，如 register_mate_annotation"),
                        ("search", "string", "与 keyword 同义"),
                        ("recordId", "integer", "按 id 取单条"),
                        ("limit", "integer", "返回条数上限，默认 30"),
                        ("summaryOnly", "boolean", "true 时不返回 content，只返回标题与长度"))
                });
            tools.Add(new BridgeMcpToolInfo {
                Name = "create_guide_roller",
                Description = "新建尼龙导向滚轮，带通孔、两端公差沉孔及外缘圆角，核对几何后保存SLDPRT/STEP",
                InputSchema = McpObjectSchema("documentPath 必填；其余尺寸单位mm",
                    ("documentPath", "string", "新零件路径 .SLDPRT"), ("templatePath", "string", "零件模板 .prtdot"),
                    ("outerDiameterMm", "number", "外径，默认70"), ("lengthMm", "number", "总长，默认120"),
                    ("boreDiameterMm", "number", "通孔直径，默认27"), ("seatDiameterMm", "number", "两端沉孔直径，默认47"),
                    ("seatDepthMm", "number", "单端沉孔深，默认14"), ("edgeRadiusMm", "number", "外缘圆角R，默认8，0不倒圆"))
            });
            tools.Add(new BridgeMcpToolInfo {
                Name = "create_hex_step_shaft",
                Description = "新建单实体六角阶梯轴，ISO M12/M16 盲螺纹孔，保存 SLDPRT/STEP，不覆盖已有文件",
                InputSchema = McpObjectSchema("documentPath 必填；几何参数默认24/95/20/120 mm",
                    ("documentPath", "string", "新零件保存路径 .SLDPRT"),
                    ("templatePath", "string", "可选零件模板路径 .prtdot"),
                    ("acrossFlatsMm", "number", "六角对边 mm"), ("hexLengthMm", "number", "六角长度 mm"),
                    ("shaftDiameterMm", "number", "轴径 mm"), ("shaftLengthMm", "number", "圆轴长度 mm"))
            });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "create_empty_assembly",
                    Description = "新建空装配体并保存到指定路径",
                    InputSchema = McpObjectSchema(
                        "arguments.documentPath 必填",
                        ("documentPath", "string", "新建空装配体保存完整路径（.SLDASM）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "insert_assembly_component",
                    Description = "向已打开装配体插入 .sldprt 或 .sldasm（默认原点；插入后自动保存装配体）",
                    InputSchema = McpObjectSchema(
                        "arguments.componentPath 必填；assemblyPath 可选",
                        ("componentPath", "string", "待插入零件或子装配体完整路径"),
                        ("assemblyPath", "string", "目标装配体完整路径（缺省为当前活动装配体）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "copy_mated_component_adjacent",
                    Description = "按当前视图向右，把已配合零件复制到相邻同型号零件并重建同样配合",
                    InputSchema = McpObjectSchema(
                        "arguments.keyword 如 11齿26节；缺省也按 11齿26节",
                        ("keyword", "string", "源零件名关键字，如 11齿26节"),
                        ("assemblyPath", "string", "目标装配体完整路径（缺省当前活动装配体）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "stagger_chain_to_lower_sprocket",
                    Description = "把短链条从双塔上层链轮改到底层并重建配合",
                    InputSchema = McpObjectSchema(
                        "keyword 默认最近插入的 11齿26节",
                        ("keyword", "string", "链条零件名关键字，如 11齿26节-22"),
                        ("assemblyPath", "string", "目标装配体完整路径（缺省当前活动装配体）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "capture_active_view",
                    Description = "截取当前图形窗口 PNG（不改视角），供 Agent 查看装配现状",
                    InputSchema = McpObjectSchema(
                        "无必填；destinationPath 可选 PNG 路径",
                        ("destinationPath", "string", "输出 PNG 完整路径或文件夹（缺省 E:\\my_data\\sw_screenshots\\active_view.png）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "visualize_mate_faces",
                    Description = "采样配合实体点云并写入历史 PNG（不改 SW 颜色）。加配合前先看面是否正确。",
                    InputSchema = McpObjectSchema(
                        "keyword 过滤配合零件名",
                        ("keyword", "string", "零件名关键字，如 11齿26节-22；空则全部配合"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "visualize_planned_mate_faces",
                    Description = "配合前拟用面预览：把现有配合的引用实体映射到目标实例后采样（GLB+点云），不新增/修改配合",
                    InputSchema = McpObjectSchema(
                        "arguments.mateNames 必填（如 [\"重合158\"]）；arguments.replacements 必填（源组件短名→目标组件短名）；keyword 可选",
                        ("mateNames", "array", "要预览的配合名列表，如 [\"重合158\"]"),
                        ("replacements", "object", "源组件短名→目标组件短名，如 {\"11齿26节-21\":\"11齿26节-22\",\"滚筒08A-1-双塔-17\":\"滚筒08A-1-双塔-16@同向\"}"),
                        ("keyword", "string", "历史索引关键字，如 11齿26节-22"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "add_planned_mate",
                    Description = "按拟用面映射真正补配合（AddMate5 沿用源配合类型/对齐，建完重建保存）",
                    InputSchema = McpObjectSchema(
                        "arguments.mateNames 与 replacements 必填；先 visualize_planned_mate_faces 核对再用",
                        ("mateNames", "array", "源配合名列表，如 [\"重合158\"]"),
                        ("replacements", "object", "源组件短名→目标组件短名（可带 @同向/@同向近 旗标）"),
                        ("keyword", "string", "成功后自动采样配合面历史的索引关键字，如 11齿26节-22"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "delete_mate",
                    Description = "按 mateNames 删除装配体配合并重建保存",
                    InputSchema = McpObjectSchema(
                        "arguments.mateNames 必填",
                        ("mateNames", "array", "要删除的配合名列表，如 [\"重合159\"]"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "list_mate_face_visuals",
                    Description = "列出配合面核对历史（点云 PNG 摘要）",
                    InputSchema = McpObjectSchema(
                        "可选 keyword 过滤",
                        ("keyword", "string", "零件名或来源关键字"),
                        ("limit", "integer", "条数，默认 40"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "read_mate_face_visual",
                    Description = "按历史 id 读取配合面点云",
                    InputSchema = McpObjectSchema(
                        "argument 或 keyword 为历史 id",
                        ("argument", "string", "历史 id，如 20260828120000000"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "pack_assembly",
                    Description = "Pack and Go 打包装配体（包括工程图、展平到最少文件夹）",
                    InputSchema = McpObjectSchema(
                        "arguments.destinationPath 必填；assemblyPath 可选",
                        ("destinationPath", "string", "目标文件夹完整路径"),
                        ("assemblyPath", "string", "已打开装配体完整路径（缺省为当前活动装配体）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "pack_model",
                    Description = "在当前装配体所在目录创建同名子文件夹，单一文件夹模式 Pack and Go；可选复制同级钣金/方管；compressToZip 时再压成同名 zip（缺其中一个目录仍打包并提示；过程写入插件日志）",
                    InputSchema = McpObjectSchema(
                        "无必填；copySheetAndTubeFolders、compressToZip 可选",
                        ("assemblyPath", "string", "已打开装配体完整路径（缺省为当前活动装配体）"),
                        ("copySheetAndTubeFolders", "boolean", "true 时把装配体目录下钣金、方管文件夹复制进打包子文件夹"),
                        ("compressToZip", "boolean", "true 时把打包子文件夹压缩成同名 zip，与打包文件夹并列"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ai_read_all_feature_dimensions",
                    Description = "【AiBridge】读取当前活动零件/装配体所有特征的所有尺寸（遍历特征树+子特征，收集 DisplayDimension）",
                    InputSchema = McpObjectSchema(
                        "无参数时读当前活动文档；可选 documentPath 打开指定零件/装配体",
                        ("documentPath", "string", "零件 .sldprt 或装配体 .sldasm 完整路径（可选，缺省当前活动文档）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ai_create_equation",
                    Description = "【AiBridge】创建全局变量方程式（弹出 MessageBox 请求用户确认）",
                    InputSchema = McpObjectSchema(
                        "arguments.variableName 和 expression 必填；会弹出确认框",
                        ("variableName", "string", "全局变量名，如 总长"),
                        ("expression", "string", "表达式，如 100、A+B、\"D1@Sketch1\""),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"),
                        ("applyNow", "boolean", "是否立即重建，默认 true"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ai_link_dimension_to_equation",
                    Description = "【AiBridge】将尺寸关联到全局变量（尺寸驱动方程 \"D1@Sketch1\" = 变量名，弹出 MessageBox 请求用户确认）",
                    InputSchema = McpObjectSchema(
                        "arguments.dimensionFullName 和 variableName 必填；会弹出确认框",
                        ("dimensionFullName", "string", "尺寸全名，如 D1@Sketch1"),
                        ("variableName", "string", "已存在的全局变量名"),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"),
                        ("applyNow", "boolean", "是否立即重建，默认 true"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "ai_list_dimension_equation_links",
                    Description = "【AiBridge】查询尺寸-方程式关联记忆库（E:\\my_data\\ai_equation_links.db）：哪个零件的哪个特征的什么尺寸被和什么变量关联了",
                    InputSchema = McpObjectSchema(
                        "无参数时返回全部；可选 search 模糊搜索、partPath 按零件路径筛选",
                        ("search", "string", "模糊搜索零件名/特征名/尺寸名/变量名"),
                        ("partPath", "string", "按零件完整路径筛选"),
                        ("limit", "integer", "返回条数上限，默认 500"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "rename_dimension",
                    Description = "【AiBridge】重命名尺寸的显示名称（标注名称）",
                    InputSchema = McpObjectSchema(
                        "dimensionFullName 和 newName 必填",
                        ("dimensionFullName", "string", "尺寸全名，如 D3@草图1"),
                        ("newName", "string", "新的显示名称，如 离边"),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"),
                        ("applyNow", "boolean", "是否立即重建，默认 true"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "set_dimension_value",
                    Description = "【AiBridge】修改尺寸的值（单位：毫米）",
                    InputSchema = McpObjectSchema(
                        "dimensionFullName 和 valueMm 必填",
                        ("dimensionFullName", "string", "尺寸全名，如 D3@草图1"),
                        ("valueMm", "number", "新的尺寸值，单位毫米，如 42.5"),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"),
                        ("applyNow", "boolean", "是否立即重建，默认 true"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "locate_dimension",
                    Description = "【AiBridge】在图形区定位尺寸：选中该尺寸并缩放到选区（草图未显示时自动进入所属草图编辑），截图回传（screenshotPath/screenshotDataUrl）",
                    InputSchema = McpObjectSchema(
                        "dimensionFullName 必填",
                        ("dimensionFullName", "string", "尺寸全名，如 D3@草图1"),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"),
                        ("destinationPath", "string", "定位截图 PNG 输出路径（可选，缺省 E:\\my_data\\sw_screenshots\\dimension_locate_时间戳.png）"))
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "export_dimension_visual",
                    Description = "【AiBridge】尺寸可视化：导出当前模型 GLB（按修改时间缓存）并逐尺寸提取标注几何（标注线/参照点/阵列种子面区域，模型空间米），前端在 GLB 上画线/画区域显示 AI 预测的尺寸",
                    InputSchema = McpObjectSchema(
                        "dimensions 必填（至少一个尺寸）",
                        ("dimensions", "array", "尺寸列表，每项 {dimensionFullName, label, colorHex}，label/colorHex 可选"),
                        ("documentPath", "string", "零件/装配体路径（可选，缺省当前活动文档）"))
                });
            return tools;
        }

        /// <summary>call_tool 成功时记入本机 drain 队列（仅刷新/批量出图等前端侧效；不再写入 AI 对话）。</summary>
        private static BridgeResponse WithSwChatToolLog(string toolName, BridgeResponse response)
        {
            if (response != null && response.Success)
            {
                string t = (toolName ?? string.Empty).Trim();
                if (t.Length > 0)
                {
                    CommandBridgeHttpServer.EnqueueToolbarName(t);
                }
            }

            return response;
        }

        /// <summary>
        /// 返回第一个非空白字符串；用于 <c>call_tool</c> 中从 request 顶层属性
        /// 与 <c>arguments</c> JSON 字段之间做回退（string 属性默认 "" 而非 null，
        /// <c>??</c> 运算符无法正确回退）。
        /// </summary>
        private static string CoalesceArg(params string?[] values)
        {
            foreach (string? v in values)
            {
                if (!string.IsNullOrWhiteSpace(v))
                    return v.Trim();
            }
            return string.Empty;
        }

        private BridgeResponse CallToolBridge(BridgeRequest request)
        {
            string name = (request.ToolName ?? string.Empty).Trim();
            JObject? args = request.Arguments;
            if (string.IsNullOrEmpty(name))
            {
                return BridgeResponse.Fail("call_tool 需要 toolName");
            }

            if (name.Length > 7
                && name.StartsWith("sw_cmd_", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.Substring("sw_cmd_".Length), out int cmdId))
            {
                if (_commandRegistry.TryGetValue(cmdId, out MethodInfo? restoreCmdMethod))
                {
                    string? restoreLocalized = restoreCmdMethod.GetCustomAttribute<CommandAttribute>()?.LocalizedName;
                    if (string.Equals(restoreLocalized, "restore_mate_annotations", StringComparison.OrdinalIgnoreCase))
                    {
                        return WithSwChatToolLog(name, RestoreMateAnnotationsBridge(request));
                    }
                }

                if (IsDwgExportStatusBridgeCommandId(cmdId))
                {
                    PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
                }

                if (!TryExecuteCommandByIdWithOptionalAssemblyOutput(request, cmdId, out string err))
                {
                    return BridgeResponse.Fail(err);
                }

                BridgeResponse toolOk = BridgeResponse.Ok($"已执行 {name}");
                if (IsDwgExportStatusBridgeCommandId(cmdId))
                {
                    AttachConsumedDwgMarkHintsIfAny(toolOk);
                }

                return WithSwChatToolLog(name, toolOk);
            }

            string lower = name.ToLowerInvariant();
            switch (lower)
            {
                case "get_work_projects_xml":
                    return WithSwChatToolLog(name, GetWorkProjectsXmlBridge());
                case "set_work_projects_xml":
                {
                    string xml = (request.WorkProjectsXml ?? args?["workProjectsXml"]?.ToString() ?? string.Empty).Trim();
                    var sub = new BridgeRequest { WorkProjectsXml = xml };
                    return WithSwChatToolLog(name, SetWorkProjectsXmlBridge(sub));
                }
                case "get_bound_assembly":
                    return WithSwChatToolLog(
                        name,
                        new BridgeResponse
                        {
                            Success = true,
                            Message = "ok",
                            BoundAssemblyPath = WorkProjectContext.BoundAssemblyFullPath
                        });
                case "get_active_assembly_path":
                    return WithSwChatToolLog(name, GetActiveAssemblyPathBridge());
                case "ai_get_active_assembly_name":
                    return WithSwChatToolLog(name, GetActiveAssemblyNameBridge());
                case "get_active_document_path":
                    return WithSwChatToolLog(name, GetActiveDocumentPathBridge());
                case "open_document":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath };
                    return WithSwChatToolLog(name, OpenDocumentBridge(sub));
                }
                case "set_bound_assembly":
                {
                    string path = (
                        request.BoundAssemblyPath
                        ?? args?["boundAssemblyPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { BoundAssemblyPath = path };
                    return WithSwChatToolLog(name, SetBoundAssemblyBridge(sub));
                }
                case "create_variant":
                {
                    string vn = (
                        request.VariantName
                        ?? args?["variantName"]?.ToString()
                        ?? args?["name"]?.ToString()
                        ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(vn))
                    {
                        return BridgeResponse.Fail("variantName 不能为空");
                    }

                    var control = GetEquationModelTaskPaneControl();
                    if (control == null)
                    {
                        return BridgeResponse.Fail("机型方程式控件未初始化");
                    }

                    bool createOk = control.TryCreateVariantFromAi(vn, out string createMessage);
                    return WithSwChatToolLog(
                        name,
                        createOk ? BridgeResponse.Ok(createMessage) : BridgeResponse.Fail(createMessage));
                }
                case "capture_assembly_equations":
                {
                    var control = GetEquationModelTaskPaneControl();
                    if (control == null)
                    {
                        return BridgeResponse.Fail("机型方程式控件未初始化");
                    }

                    bool captureOk = control.TryCaptureAssemblyEquationsFromAi(out string captureMessage);
                    return WithSwChatToolLog(
                        name,
                        captureOk ? BridgeResponse.Ok(captureMessage) : BridgeResponse.Fail(captureMessage));
                }
                case "list_current_variant_equations":
                {
                    string kw = (request.Keyword ?? args?["keyword"]?.ToString() ?? string.Empty).Trim();
                    return WithSwChatToolLog(name, ListCurrentVariantEquations(kw));
                }
                case "update_current_variant_equation":
                {
                    string variable = (
                        request.EquationVariable
                        ?? args?["equationVariable"]?.ToString()
                        ?? string.Empty).Trim();
                    string value = (
                        request.EquationValue
                        ?? args?["equationValue"]?.ToString()
                        ?? string.Empty).Trim();
                    bool apply = request.ApplyNow;
                    if (args?["applyNow"] != null && bool.TryParse(args["applyNow"]!.ToString(), out bool ap))
                    {
                        apply = ap;
                    }

                    var sub = new BridgeRequest
                    {
                        EquationVariable = variable,
                        EquationValue = value,
                        Argument = request.Argument,
                        ApplyNow = apply
                    };
                    return WithSwChatToolLog(name, UpdateCurrentVariantEquation(sub));
                }
                case "refresh_part_drawing_status":
                case "refresh_model_and_workflow":
                    return WithSwChatToolLog(name, RefreshPartDrawingStatusBridge(request));
                case "calculate_part_quantity":
                {
                    string kw = new[]
                        {
                            request.PartName,
                            request.Keyword,
                            request.Search,
                            request.Query,
                            args?["partName"]?.ToString(),
                            args?["keyword"]?.ToString(),
                        }
                        .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;
                    var sub = new BridgeRequest { PartName = kw, Keyword = kw };
                    string asmPath = new[]
                        {
                            request.AssemblyPath,
                            request.BoundAssemblyPath,
                            args?["assemblyPath"]?.ToString(),
                        }
                        .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? string.Empty;
                    if (asmPath.Length > 0)
                    {
                        sub.AssemblyPath = asmPath;
                    }

                    return WithSwChatToolLog(name, CalculatePartQuantityBridge(sub));
                }
                case "read_part_drawing_status_latest":
                    return WithSwChatToolLog(name, ReadPartDrawingStatusLatestBridge());
                case "read_refresh_plan_progress":
                    return WithSwChatToolLog(name, ReadRefreshPlanProgressBridge());
                case "read_part_drawing_dimensions":
                {
                    string kw = (
                        request.Search
                        ?? request.Query
                        ?? request.Keyword
                        ?? args?["search"]?.ToString()
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    int limit = 500;
                    if (request.Limit.HasValue)
                    {
                        limit = request.Limit.Value;
                    }
                    else if (args?["limit"] != null && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    var sub = new BridgeRequest { Search = kw, Query = kw, Limit = limit };
                    return WithSwChatToolLog(name, ReadPartDrawingDimensionsBridge(sub));
                }
                case "lookup_part_assembly_membership":
                {
                    string kw = (
                        request.Search
                        ?? request.Query
                        ?? request.Keyword
                        ?? request.PartPath
                        ?? request.PartName
                        ?? args?["search"]?.ToString()
                        ?? args?["keyword"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? args?["partName"]?.ToString()
                        ?? string.Empty).Trim();
                    int limit = 500;
                    if (request.Limit.HasValue)
                    {
                        limit = request.Limit.Value;
                    }
                    else if (args?["limit"] != null && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    var sub = new BridgeRequest
                    {
                        Search = kw,
                        Query = kw,
                        Keyword = kw,
                        PartPath = kw,
                        Limit = limit
                    };
                    return WithSwChatToolLog(name, LookupPartAssemblyMembershipBridge(sub));
                }
                case "list_assembly_part_file_paths":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string kw = (
                        request.Keyword
                        ?? request.Search
                        ?? request.Query
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        Keyword = kw,
                        Search = kw,
                        Query = kw
                    };
                    return WithSwChatToolLog(name, ListAssemblyPartFilePathsBridge(sub));
                }
                case "list_assembly_mates":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    bool latestInserted = request.LatestInserted;
                    if (!latestInserted && args?["latestInserted"] != null
                        && bool.TryParse(args["latestInserted"]!.ToString(), out bool parsedLatest))
                    {
                        latestInserted = parsedLatest;
                    }

                    int? limit = request.Limit;
                    if (!limit.HasValue && args?["limit"] != null
                        && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        LatestInserted = latestInserted,
                        Limit = limit,
                        MateNames = request.MateNames,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ListAssemblyMatesBridge(sub)));
                }
                case "sync_whole_machine_part_bom":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? args?["documentPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { AssemblyPath = ap };
                    return WithSwChatToolLog(name, SyncWholeMachinePartBomBridge(sub));
                }
                case "mark_painted_part":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string paintColor = (
                        request.PaintColor
                        ?? args?["paintColor"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        PartPath = docPath,
                        PaintColor = paintColor
                    };
                    return WithSwChatToolLog(name, MarkPaintedPartBridge(sub));
                }
                case "mark_painted_parts_batch":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string kw = (
                        request.Keyword
                        ?? request.Search
                        ?? request.Query
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    string paintColor = (
                        request.PaintColor
                        ?? args?["paintColor"]?.ToString()
                        ?? string.Empty).Trim();
                    bool? onlySub = request.OnlySubAssemblies;
                    if (args?["onlySubAssemblies"] != null
                        && bool.TryParse(args["onlySubAssemblies"]!.ToString(), out bool parsedOnlySub))
                    {
                        onlySub = parsedOnlySub;
                    }

                    List<string>? docPaths = null;
                    if (request.DocumentPaths != null && request.DocumentPaths.Count > 0)
                    {
                        docPaths = request.DocumentPaths;
                    }
                    else if (args?["documentPaths"] is JArray arr)
                    {
                        docPaths = arr
                            .Select(t => t?.ToString()?.Trim() ?? string.Empty)
                            .Where(p => p.Length > 0)
                            .ToList();
                    }

                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        Keyword = kw,
                        Search = kw,
                        Query = kw,
                        PaintColor = paintColor,
                        OnlySubAssemblies = onlySub,
                        DocumentPaths = docPaths
                    };
                    return WithSwChatToolLog(name, MarkPaintedPartsBatchBridge(sub));
                }
                case "assembly_part_by_name":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string partName = (
                        request.PartName
                        ?? request.Keyword
                        ?? request.Search
                        ?? request.Query
                        ?? args?["partName"]?.ToString()
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    string paintColor = (
                        request.PaintColor
                        ?? args?["paintColor"]?.ToString()
                        ?? string.Empty).Trim();
                    bool? onlySub = request.OnlySubAssemblies;
                    if (args?["onlySubAssemblies"] != null
                        && bool.TryParse(args["onlySubAssemblies"]!.ToString(), out bool parsedOnlySub))
                    {
                        onlySub = parsedOnlySub;
                    }

                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        PartName = partName,
                        Keyword = partName,
                        Search = partName,
                        Query = partName,
                        PaintColor = paintColor,
                        OnlySubAssemblies = onlySub
                    };
                    return WithSwChatToolLog(name, AssemblyPartByNameBridge(sub));
                }
                case "list_assembly_face_semantics":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string kw = (
                        request.Keyword
                        ?? request.Search
                        ?? request.Query
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    string scopeKw = (
                        request.ScopeComponentKeyword
                        ?? args?["scopeComponentKeyword"]?.ToString()
                        ?? string.Empty).Trim();
                    bool includeInternal = request.IncludeInternal;
                    if (args?["includeInternal"] != null
                        && bool.TryParse(args["includeInternal"]!.ToString(), out bool parsedIncludeInternal))
                    {
                        includeInternal = parsedIncludeInternal;
                    }

                    double? minArea = request.MinAreaMm2;
                    if (!minArea.HasValue && args?["minAreaMm2"] != null
                        && double.TryParse(args["minAreaMm2"]!.ToString(), out double parsedMinArea))
                    {
                        minArea = parsedMinArea;
                    }

                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        Keyword = kw,
                        Search = kw,
                        Query = kw,
                        ScopeComponentKeyword = scopeKw,
                        IncludeInternal = includeInternal,
                        MinAreaMm2 = minArea
                    };
                    return WithSwChatToolLog(name, ListAssemblyFaceSemanticsBridge(sub));
                }
                case "sample_part_face_point_cloud":
                {
                    string doc = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = doc, PartPath = doc };
                    return WithSwChatToolLog(name, SamplePartFacePointCloudBridge(sub));
                }
                case "label_part_face":
                {
                    string doc = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string bodyName = (
                        request.BodyName
                        ?? args?["bodyName"]?.ToString()
                        ?? string.Empty).Trim();
                    string faceLabel = (
                        request.FaceLabel
                        ?? args?["faceLabel"]?.ToString()
                        ?? args?["label"]?.ToString()
                        ?? string.Empty).Trim();
                    int? faceIndex = request.FaceIndex ?? TryGetInt(args?["faceIndex"]);
                    var sub = new BridgeRequest
                    {
                        DocumentPath = doc,
                        PartPath = doc,
                        BodyName = bodyName,
                        FaceLabel = faceLabel,
                        FaceIndex = faceIndex
                    };
                    return WithSwChatToolLog(name, LabelPartFaceBridge(sub));
                }
                case "clear_part_face_label":
                {
                    string doc = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string bodyName = (
                        request.BodyName
                        ?? args?["bodyName"]?.ToString()
                        ?? string.Empty).Trim();
                    int? faceIndex = request.FaceIndex ?? TryGetInt(args?["faceIndex"]);
                    var sub = new BridgeRequest
                    {
                        DocumentPath = doc,
                        PartPath = doc,
                        BodyName = bodyName,
                        FaceIndex = faceIndex
                    };
                    return WithSwChatToolLog(name, ClearPartFaceLabelBridge(sub));
                }
                case "list_part_face_label_catalog":
                    return WithSwChatToolLog(name, ListPartFaceLabelCatalogBridge());
                case "add_part_face_label_category":
                {
                    string faceLabel = (
                        request.FaceLabel
                        ?? args?["faceLabel"]?.ToString()
                        ?? args?["label"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { FaceLabel = faceLabel };
                    return WithSwChatToolLog(name, AddPartFaceLabelCategoryBridge(sub));
                }
                case "delete_part_face_label_category":
                {
                    string faceLabel = (
                        request.FaceLabel
                        ?? args?["faceLabel"]?.ToString()
                        ?? args?["label"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { FaceLabel = faceLabel };
                    return WithSwChatToolLog(name, DeletePartFaceLabelCategoryBridge(sub));
                }
                case "set_part_face_category_tolerance":
                {
                    string faceLabel = (
                        request.FaceLabel
                        ?? args?["faceLabel"]?.ToString()
                        ?? args?["label"]?.ToString()
                        ?? string.Empty).Trim();
                    string tol = (
                        request.ToleranceText
                        ?? args?["toleranceText"]?.ToString()
                        ?? args?["tolerance"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest
                    {
                        FaceLabel = faceLabel,
                        UpperDev = request.UpperDev
                            ?? TryGetDouble(args?["upperDev"])
                            ?? TryGetDouble(args?["toleranceUpper"]),
                        LowerDev = request.LowerDev
                            ?? TryGetDouble(args?["lowerDev"])
                            ?? TryGetDouble(args?["toleranceLower"]),
                        ToleranceText = tol
                    };
                    return WithSwChatToolLog(name, SetPartFaceCategoryToleranceBridge(sub));
                }
                case "select_part_drawing_row":
                {
                    string pn = (
                        request.PartName
                        ?? args?["partName"]?.ToString()
                        ?? args?["name"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string pp = (
                        request.PartPath
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { PartName = pn, PartPath = pp, AssemblyPath = ap };
                    return WithSwChatToolLog(name, SelectPartDrawingRowBridge(sub));
                }
                case "run_part_drawing_newdrw":
                {
                    string pp = (
                        request.PartPath
                        ?? request.DocumentPath
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest
                    {
                        PartName = request.PartName ?? args?["partName"]?.ToString() ?? string.Empty,
                        PartPath = pp,
                        DocumentPath = pp,
                        AssemblyPath = ap
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => RunPartDrawingNewDrwBridge(sub)));
                }
                case "add_part_drawing_info_table":
                {
                    string pp = (
                        request.PartPath
                        ?? request.DocumentPath
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest
                    {
                        PartPath = pp,
                        DocumentPath = pp,
                        AssemblyPath = ap
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => AddPartDrawingInfoTableBridge(sub)));
                }
                case "set_part_drawing_mark":
                {
                    string pn = (
                        request.PartName
                        ?? args?["partName"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string pp = (
                        request.PartPath
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    bool? marked = request.Marked;
                    if (!marked.HasValue && args?["marked"] != null
                        && bool.TryParse(args["marked"]!.ToString(), out bool parsedMarked))
                    {
                        marked = parsedMarked;
                    }

                    var sub = new BridgeRequest
                    {
                        PartName = pn,
                        PartPath = pp,
                        AssemblyPath = ap,
                        Marked = marked
                    };
                    return WithSwChatToolLog(name, SetPartDrawingMarkBridge(sub));
                }
                case "clear_part_drawing_status":
                    return WithSwChatToolLog(name, ClearPartDrawingStatusBridge());
                case "scan_drawing_tolerances":
                    return WithSwChatToolLog(name, RunOnMainThread(() => ScanDrawingTolerancesBridge(request)));
                case "list_drawing_tolerances":
                    return WithSwChatToolLog(name, ListDrawingTolerancesBridge(request));
                case "query_plugin_logs":
                case "list_plugin_logs":
                {
                    string kw = CoalesceArg(
                        request.Keyword,
                        request.Search,
                        request.Query,
                        args?["keyword"]?.ToString(),
                        args?["search"]?.ToString(),
                        args?["query"]?.ToString());
                    int? limit = request.Limit;
                    if (!limit.HasValue && args?["limit"] != null
                        && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    long? recordId = request.RecordId;
                    if (!recordId.HasValue && args?["recordId"] != null
                        && long.TryParse(args["recordId"]!.ToString(), out long parsedId))
                    {
                        recordId = parsedId;
                    }

                    bool summaryOnly = request.SummaryOnly;
                    if (!summaryOnly && args?["summaryOnly"] != null
                        && bool.TryParse(args["summaryOnly"]!.ToString(), out bool parsedSummary))
                    {
                        summaryOnly = parsedSummary;
                    }

                    var sub = new BridgeRequest
                    {
                        Keyword = kw,
                        Search = kw,
                        Limit = limit,
                        RecordId = recordId,
                        SummaryOnly = summaryOnly
                    };
                    return QueryPluginLogsBridge(sub);
                }
                case "create_guide_roller":
                    return RunOnMainThread(() => CreateGuideRollerBridge(request));
                case "create_hex_step_shaft":
                    return RunOnMainThread(() => CreateHexStepShaftBridge(request));
                case "feudal3d_build_model":
                    return RunOnMainThread(() => Feudal3dBuildModelBridge(request));
                case "create_empty_assembly":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.AssemblyPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["assemblyPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath };
                    return WithSwChatToolLog(name, RunOnMainThread(() => CreateEmptyAssemblyBridge(sub)));
                }
                case "insert_assembly_component":
                {
                    string cp = (
                        request.ComponentPath
                        ?? request.PartPath
                        ?? args?["componentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { ComponentPath = cp, AssemblyPath = ap };
                    return WithSwChatToolLog(name, InsertAssemblyComponentBridge(sub));
                }
                case "copy_mated_component_adjacent":
                {
                    string kw = CoalesceArg(
                        request.Keyword,
                        request.PartName,
                        request.Search,
                        request.Query,
                        args?["keyword"]?.ToString(),
                        args?["partName"]?.ToString());
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { Keyword = kw, AssemblyPath = ap };
                    return WithSwChatToolLog(name, RunOnMainThread(() => CopyMatedComponentAdjacentBridge(sub)));
                }
                case "stagger_chain_to_lower_sprocket":
                {
                    string kw = CoalesceArg(
                        request.Keyword,
                        request.PartName,
                        request.Search,
                        request.Query,
                        args?["keyword"]?.ToString(),
                        args?["partName"]?.ToString());
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { Keyword = kw, AssemblyPath = ap };
                    return WithSwChatToolLog(name, RunOnMainThread(() => StaggerChainToLowerSprocketBridge(sub)));
                }
                case "capture_active_view":
                case "screenshot_active_view":
                {
                    string dp = (
                        request.DestinationPath
                        ?? args?["destinationPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DestinationPath = dp };
                    return WithSwChatToolLog(name, RunOnMainThread(() => CaptureActiveViewBridge(sub)));
                }
                case "visualize_mate_faces":
                {
                    string kw = CoalesceArg(
                        request.Keyword,
                        request.PartName,
                        request.Search,
                        request.Query,
                        args?["keyword"]?.ToString(),
                        args?["partName"]?.ToString());
                    string dp = (
                        request.DestinationPath
                        ?? args?["destinationPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { Keyword = kw, DestinationPath = dp };
                    return WithSwChatToolLog(name, RunOnMainThread(() => VisualizeMateFacesBridge(sub)));
                }
                case "list_mate_face_visuals":
                {
                    string kw = CoalesceArg(
                        request.Keyword,
                        request.Search,
                        request.Query,
                        args?["keyword"]?.ToString());
                    var sub = new BridgeRequest { Keyword = kw, Limit = request.Limit };
                    if (args?["limit"] != null && int.TryParse(args["limit"]!.ToString(), out int lim))
                    {
                        sub.Limit = lim;
                    }

                    return WithSwChatToolLog(name, ListMateFaceVisualsBridge(sub));
                }
                case "read_mate_face_visual":
                {
                    string id = CoalesceArg(
                        request.Argument,
                        request.Keyword,
                        request.Query,
                        args?["argument"]?.ToString(),
                        args?["id"]?.ToString(),
                        args?["keyword"]?.ToString());
                    var sub = new BridgeRequest { Argument = id, Keyword = id };
                    return WithSwChatToolLog(name, ReadMateFaceVisualBridge(sub));
                }
                case "pack_assembly":
                {
                    string dp = (
                        request.DestinationPath
                        ?? args?["destinationPath"]?.ToString()
                        ?? args?["outputPath"]?.ToString()
                        ?? args?["path"]?.ToString()
                        ?? string.Empty).Trim();
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DestinationPath = dp, AssemblyPath = ap };
                    return WithSwChatToolLog(name, PackAssemblyBridge(sub));
                }
                case "pack_model":
                {
                    string ap = (
                        request.AssemblyPath
                        ?? args?["assemblyPath"]?.ToString()
                        ?? string.Empty).Trim();
                    bool? copyFolders = request.CopySheetAndTubeFolders;
                    if (!copyFolders.HasValue && args != null)
                    {
                        JToken? copyTok = args["copySheetAndTubeFolders"];
                        if (copyTok != null && copyTok.Type != JTokenType.Null)
                        {
                            if (copyTok.Type == JTokenType.Boolean)
                            {
                                copyFolders = copyTok.Value<bool>();
                            }
                            else if (bool.TryParse(copyTok.ToString(), out bool parsed))
                            {
                                copyFolders = parsed;
                            }
                        }
                    }

                    bool? compressToZip = request.CompressToZip;
                    if (!compressToZip.HasValue && args != null)
                    {
                        JToken? zipTok = args["compressToZip"];
                        if (zipTok != null && zipTok.Type != JTokenType.Null)
                        {
                            if (zipTok.Type == JTokenType.Boolean)
                            {
                                compressToZip = zipTok.Value<bool>();
                            }
                            else if (bool.TryParse(zipTok.ToString(), out bool parsedZip))
                            {
                                compressToZip = parsedZip;
                            }
                        }
                    }

                    var sub = new BridgeRequest
                    {
                        AssemblyPath = ap,
                        CopySheetAndTubeFolders = copyFolders,
                        CompressToZip = compressToZip
                    };
                    return WithSwChatToolLog(name, PackModelBridge(sub));
                }
                case "query_current_part_category_type":
                    return WithSwChatToolLog(name, QueryCurrentPartCategoryTypeBridge());
                case "set_part_material":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string material = (
                        request.Material
                        ?? args?["material"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath, Material = material };
                    return WithSwChatToolLog(name, SetPartMaterialBridge(sub));
                }
                case "set_part_quantity":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    int? qty = request.Quantity;
                    if (!qty.HasValue && args?["quantity"] != null
                        && int.TryParse(args["quantity"]!.ToString(), out int parsedQty))
                    {
                        qty = parsedQty;
                    }

                    var sub = new BridgeRequest { DocumentPath = docPath, Quantity = qty };
                    return WithSwChatToolLog(name, SetPartQuantityBridge(sub));
                }
                case "list_part_equations":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string kw = (
                        request.Keyword
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath, Keyword = kw };
                    return WithSwChatToolLog(name, ListPartEquationsBridge(sub));
                }
                case "get_selected_face_normals":
                    return WithSwChatToolLog(name, GetSelectedFaceNormalsBridge());
                case "apply_part_equation":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    string eqVar = (
                        request.EquationVariable
                        ?? args?["equationVariable"]?.ToString()
                        ?? string.Empty).Trim();
                    string eqVal = (
                        request.EquationValue
                        ?? args?["equationValue"]?.ToString()
                        ?? string.Empty).Trim();
                    string kw = (
                        request.Keyword
                        ?? args?["keyword"]?.ToString()
                        ?? string.Empty).Trim();
                    double? delta = request.EquationDelta;
                    if (!delta.HasValue && args?["equationDelta"] != null
                        && double.TryParse(args["equationDelta"]!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedDelta))
                    {
                        delta = parsedDelta;
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        EquationVariable = eqVar,
                        EquationValue = eqVal,
                        Keyword = kw,
                        EquationDelta = delta
                    };
                    return WithSwChatToolLog(name, ApplyPartEquationBridge(sub));
                }
                case "lookup_type4_deduction":
                {
                    double? thickness = request.ThicknessMm;
                    if (!thickness.HasValue && args?["thicknessMm"] != null
                        && double.TryParse(
                            args["thicknessMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedThickness))
                    {
                        thickness = parsedThickness;
                    }

                    var sub = new BridgeRequest { ThicknessMm = thickness, Arguments = args };
                    return WithSwChatToolLog(name, LookupType4DeductionBridge(sub));
                }
                case "calc_fixed_beam_mount_hole_length":
                {
                    double? designLength = request.DesignLengthMm;
                    if (!designLength.HasValue && args?["designLengthMm"] != null
                        && double.TryParse(
                            args["designLengthMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedDesignLength))
                    {
                        designLength = parsedDesignLength;
                    }

                    var sub = new BridgeRequest { DesignLengthMm = designLength, Arguments = args };
                    return WithSwChatToolLog(name, CalcFixedBeamMountHoleLengthBridge(sub));
                }
                case "apply_fixed_beam_equations":
                {
                    double? designLength = request.DesignLengthMm;
                    if (!designLength.HasValue && args?["designLengthMm"] != null
                        && double.TryParse(
                            args["designLengthMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedDesignLength))
                    {
                        designLength = parsedDesignLength;
                    }

                    double? centerDistance = request.CenterDistanceMm;
                    if (!centerDistance.HasValue && args?["centerDistanceMm"] != null
                        && double.TryParse(
                            args["centerDistanceMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedCenter))
                    {
                        centerDistance = parsedCenter;
                    }

                    var sub = new BridgeRequest
                    {
                        DesignLengthMm = designLength,
                        CenterDistanceMm = centerDistance,
                        DocumentPath = request.DocumentPath,
                        PartPath = request.PartPath,
                        ComponentPath = request.ComponentPath,
                        AssemblyPath = request.AssemblyPath,
                        BoundAssemblyPath = request.BoundAssemblyPath,
                        Keyword = request.Keyword,
                        PartName = request.PartName,
                        ToothKey = request.ToothKey,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ApplyFixedBeamEquationsBridge(sub)));
                }
                case "apply_power_roller_line_equations":
                {
                    double? designLength = request.DesignLengthMm;
                    if (!designLength.HasValue && args?["designLengthMm"] != null
                        && double.TryParse(
                            args["designLengthMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedDesignLength))
                    {
                        designLength = parsedDesignLength;
                    }

                    double? centerDistance = request.CenterDistanceMm;
                    if (!centerDistance.HasValue && args?["centerDistanceMm"] != null
                        && double.TryParse(
                            args["centerDistanceMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedCenter))
                    {
                        centerDistance = parsedCenter;
                    }

                    double? pullRodEndMargin = request.PullRodEndMarginMm;
                    if (!pullRodEndMargin.HasValue && args?["pullRodEndMarginMm"] != null
                        && double.TryParse(
                            args["pullRodEndMarginMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedMargin))
                    {
                        pullRodEndMargin = parsedMargin;
                    }

                    var sub = new BridgeRequest
                    {
                        DesignLengthMm = designLength,
                        CenterDistanceMm = centerDistance,
                        PullRodEndMarginMm = pullRodEndMargin,
                        AssemblyPath = request.AssemblyPath,
                        BoundAssemblyPath = request.BoundAssemblyPath,
                        ToothKey = request.ToothKey,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ApplyPowerRollerLineEquationsBridge(sub)));
                }
                case "apply_chain_transmission_equations":
                {
                    double? motorVertical = request.MotorVerticalDistanceMm;
                    if (!motorVertical.HasValue && args?["motorVerticalDistanceMm"] != null
                        && double.TryParse(
                            args["motorVerticalDistanceMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedMotorVertical))
                    {
                        motorVertical = parsedMotorVertical;
                    }

                    double? centerDistance = request.CenterDistanceMm;
                    if (!centerDistance.HasValue && args?["centerDistanceMm"] != null
                        && double.TryParse(
                            args["centerDistanceMm"]!.ToString(),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double parsedCenter))
                    {
                        centerDistance = parsedCenter;
                    }

                    var sub = new BridgeRequest
                    {
                        MotorVerticalDistanceMm = motorVertical,
                        CenterDistanceMm = centerDistance,
                        DocumentPath = request.DocumentPath,
                        PartPath = request.PartPath,
                        ComponentPath = request.ComponentPath,
                        AssemblyPath = request.AssemblyPath,
                        BoundAssemblyPath = request.BoundAssemblyPath,
                        Keyword = request.Keyword,
                        PartName = request.PartName,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ApplyChainTransmissionEquationsBridge(sub)));
                }
                case "list_dimension_change_records":
                {
                    int? limit = request.Limit;
                    if (!limit.HasValue && args?["limit"] != null
                        && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    string search = (request.Search ?? request.Query ?? request.Keyword ?? args?["search"]?.ToString() ?? string.Empty).Trim();
                    var sub = new BridgeRequest { Limit = limit, Search = search, Arguments = args };
                    return WithSwChatToolLog(name, ListDimensionChangeRecordsBridge(sub));
                }
                case "add_dimension_change_record":
                {
                    double? oldMm = request.OldValueMm;
                    double? newMm = request.NewValueMm;
                    if (!oldMm.HasValue && args?["oldValueMm"] != null
                        && double.TryParse(args["oldValueMm"]!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedOld))
                    {
                        oldMm = parsedOld;
                    }

                    if (!newMm.HasValue && args?["newValueMm"] != null
                        && double.TryParse(args["newValueMm"]!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNew))
                    {
                        newMm = parsedNew;
                    }

                    var sub = new BridgeRequest
                    {
                        Keyword = request.Keyword ?? args?["keyword"]?.ToString() ?? request.PartCategoryType,
                        FeatureDescription = request.FeatureDescription ?? args?["featureDescription"]?.ToString() ?? string.Empty,
                        MatchType = request.MatchType ?? args?["matchType"]?.ToString() ?? string.Empty,
                        OldValueMm = oldMm,
                        NewValueMm = newMm,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, AddDimensionChangeRecordBridge(sub));
                }
                case "check_dimension_changes":
                {
                    string docPath = (request.DocumentPath ?? request.PartPath ?? args?["documentPath"]?.ToString() ?? args?["partPath"]?.ToString() ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath, Arguments = args };
                    return WithSwChatToolLog(name, RunOnMainThread(() => CheckDimensionChangesBridge(sub)));
                }
                case "reload_plugin":
                    return WithSwChatToolLog(name, ReloadPluginBridge());
                case "ensure_plugin_tools_task_pane":
                case "open_plugin_tools":
                    return WithSwChatToolLog(name, EnsurePluginToolsTaskPaneBridge());
                case "cancel_current_command":
                    return WithSwChatToolLog(name, CancelCurrentCommandBridge());
                case "get_plugin_host_info":
                    return WithSwChatToolLog(name, GetPluginHostInfoBridge());
                case "ai_read_all_feature_dimensions":
                {
                    string docPath = (
                        request.DocumentPath
                        ?? request.PartPath
                        ?? args?["documentPath"]?.ToString()
                        ?? args?["partPath"]?.ToString()
                        ?? string.Empty).Trim();
                    var sub = new BridgeRequest { DocumentPath = docPath, Arguments = args };
                    return WithSwChatToolLog(name, RunOnMainThread(() => AiReadAllFeatureDimensionsBridge(sub)));
                }
                case "ai_create_equation":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());
                    string varName = CoalesceArg(
                        request.VariableName,
                        args?["variableName"]?.ToString());
                    string expr = CoalesceArg(
                        request.Expression,
                        args?["expression"]?.ToString());
                    bool apply = request.ApplyNow;
                    if (args?["applyNow"] != null
                        && bool.TryParse(args["applyNow"]!.ToString(), out bool parsedApply))
                    {
                        apply = parsedApply;
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        VariableName = varName,
                        Expression = expr,
                        ApplyNow = apply,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => AiCreateEquationBridge(sub)));
                }
                case "ai_link_dimension_to_equation":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());
                    string dimFullName = CoalesceArg(
                        request.DimensionFullName,
                        args?["dimensionFullName"]?.ToString());
                    string varName = CoalesceArg(
                        request.VariableName,
                        args?["variableName"]?.ToString());
                    bool apply = request.ApplyNow;
                    if (args?["applyNow"] != null
                        && bool.TryParse(args["applyNow"]!.ToString(), out bool parsedApply))
                    {
                        apply = parsedApply;
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        DimensionFullName = dimFullName,
                        VariableName = varName,
                        ApplyNow = apply,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => AiLinkDimensionToEquationBridge(sub)));
                }
                case "ai_list_dimension_equation_links":
                {
                    string search = (
                        request.Search
                        ?? request.Query
                        ?? request.Keyword
                        ?? args?["search"]?.ToString()
                        ?? string.Empty).Trim();
                    string partPath = (
                        request.PartPath
                        ?? request.DocumentPath
                        ?? args?["partPath"]?.ToString()
                        ?? args?["documentPath"]?.ToString()
                        ?? string.Empty).Trim();
                    int limit = request.Limit ?? 500;
                    if (args?["limit"] != null
                        && int.TryParse(args["limit"]!.ToString(), out int parsedLimit))
                    {
                        limit = parsedLimit;
                    }

                    var sub = new BridgeRequest
                    {
                        Search = search,
                        PartPath = partPath,
                        Limit = limit,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, AiListDimensionEquationLinksBridge(sub));
                }
                case "rename_dimension":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());
                    string dimFullName = CoalesceArg(
                        request.DimensionFullName,
                        args?["dimensionFullName"]?.ToString(),
                        args?["dimension"]?.ToString());
                    string newName = CoalesceArg(
                        request.VariableName,
                        args?["newName"]?.ToString(),
                        args?["name"]?.ToString());
                    bool apply = request.ApplyNow;
                    if (args?["applyNow"] != null
                        && bool.TryParse(args["applyNow"]!.ToString(), out bool parsedApply))
                    {
                        apply = parsedApply;
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        DimensionFullName = dimFullName,
                        VariableName = newName,
                        ApplyNow = apply,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => RenameDimensionBridge(sub)));
                }
                case "set_dimension_value":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());
                    string dimFullName = CoalesceArg(
                        request.DimensionFullName,
                        args?["dimensionFullName"]?.ToString(),
                        args?["dimension"]?.ToString());
                    double valueMm = request.DesignLengthMm ?? 0;
                    if (args?["valueMm"] != null
                        && double.TryParse(args["valueMm"]!.ToString(), out double parsedValue))
                    {
                        valueMm = parsedValue;
                    }
                    bool apply = request.ApplyNow;
                    if (args?["applyNow"] != null
                        && bool.TryParse(args["applyNow"]!.ToString(), out bool parsedApply))
                    {
                        apply = parsedApply;
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        DimensionFullName = dimFullName,
                        DesignLengthMm = valueMm,
                        ApplyNow = apply,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => SetDimensionValueBridge(sub)));
                }
                case "locate_dimension":
                case "show_dimension":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());
                    string dimFullName = CoalesceArg(
                        request.DimensionFullName,
                        args?["dimensionFullName"]?.ToString(),
                        args?["dimension"]?.ToString());
                    string dest = CoalesceArg(
                        request.DestinationPath,
                        args?["destinationPath"]?.ToString());

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        DimensionFullName = dimFullName,
                        DestinationPath = dest,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ShowDimensionBridge(sub)));
                }
                case "export_dimension_visual":
                {
                    string docPath = CoalesceArg(
                        request.DocumentPath,
                        request.PartPath,
                        args?["documentPath"]?.ToString(),
                        args?["partPath"]?.ToString());

                    var items = new List<BridgeDimensionVisualItem>();
                    object? rawItems = args?["dimensions"] ?? args?["dimensionFullNames"];
                    if (rawItems is System.Collections.IEnumerable enumerable
                        && rawItems is not string)
                    {
                        foreach (object entry in enumerable)
                        {
                            if (entry is JObject jo)
                            {
                                items.Add(new BridgeDimensionVisualItem
                                {
                                    DimensionFullName = jo["dimensionFullName"]?.ToString() ?? jo["fullName"]?.ToString() ?? "",
                                    Label = jo["label"]?.ToString(),
                                    ColorHex = jo["colorHex"]?.ToString(),
                                });
                            }
                            else if (entry is string s)
                            {
                                items.Add(new BridgeDimensionVisualItem { DimensionFullName = s });
                            }
                        }
                    }
                    else if (args?["dimensionFullName"] != null)
                    {
                        items.Add(new BridgeDimensionVisualItem
                        {
                            DimensionFullName = args["dimensionFullName"]!.ToString()
                        });
                    }

                    var sub = new BridgeRequest
                    {
                        DocumentPath = docPath,
                        DimensionVisualItems = items,
                        Arguments = args
                    };
                    return WithSwChatToolLog(name, RunOnMainThread(() => ExportDimensionVisualBridge(sub)));
                }
            }

            if (ExecuteCommandWithOptionalAssemblyOutput(request, name))
            {
                return BridgeResponse.Ok($"已执行命令: {name}");
            }

            return BridgeResponse.Fail($"未知 tool: {name}");
        }

        private BridgeResponse GetWorkProjectsXmlBridge()
        {
            try
            {
                string boundAsm = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
                if (!string.IsNullOrEmpty(boundAsm)
                    && WorkProjectStorePaths.TryResolveExistingWorkProjectsXmlPathForAssembly(
                        boundAsm,
                        out string resolved,
                        out bool fromLegacyAdjacent))
                {
                    string xml = File.ReadAllText(resolved, Encoding.UTF8);
                    string msg = fromLegacyAdjacent
                        ? "ok（旧版装配体旁「日志」，下次写入将迁移至 AppData）"
                        : "ok";
                    return new BridgeResponse { Success = true, Message = msg, WorkProjectsXml = xml };
                }

                string legacy = WorkProjectStorePaths.LegacyWorkProjectsXmlPath;
                if (File.Exists(legacy))
                {
                    string xml = File.ReadAllText(legacy, Encoding.UTF8);
                    return new BridgeResponse { Success = true, Message = "ok（旧版 AppData 根目录，将迁移至按装配体哈希存储）", WorkProjectsXml = xml };
                }

                return new BridgeResponse
                {
                    Success = true,
                    Message = string.IsNullOrEmpty(boundAsm)
                        ? "本地尚无 work_projects.xml（请先绑定已保存的装配体）"
                        : "AppData 下尚无该装配体的 work_projects.xml",
                    WorkProjectsXml = ""
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"读取工作项目 XML 失败: {ex.Message}");
            }
        }

        private BridgeResponse SetWorkProjectsXmlBridge(BridgeRequest request)
        {
            string xml = (request.WorkProjectsXml ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(xml))
            {
                return BridgeResponse.Fail("workProjectsXml 不能为空");
            }

            WorkProjectStore? parsedStore;
            try
            {
                var serializer = new XmlSerializer(typeof(WorkProjectStore));
                using var reader = new StringReader(xml);
                if (serializer.Deserialize(reader) is not WorkProjectStore store || store.Projects == null)
                {
                    return BridgeResponse.Fail("XML 反序列化结果无效");
                }

                parsedStore = store;
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"XML 格式无效: {ex.Message}");
            }

            string asmPath = ExtractAssemblyPathFromStore(parsedStore);
            if (string.IsNullOrEmpty(asmPath))
            {
                asmPath = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            }

            if (string.IsNullOrEmpty(asmPath))
            {
                return BridgeResponse.Fail("未指定装配体路径，无法写入 AppData 流程缓存（请在流程中填写「项目装配体」路径）");
            }

            if (!WorkProjectStorePaths.TryGetWorkProjectsXmlPathForAssembly(asmPath, out string targetPath))
            {
                return BridgeResponse.Fail("装配体路径无效，无法生成 AppData 下的流程保存路径");
            }

            try
            {
                string? logDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }

                File.WriteAllText(
                    targetPath,
                    xml,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                WorkProjectContext.SetBoundAssembly(asmPath);
                return BridgeResponse.Ok($"已写入 {targetPath}");
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"写入失败: {ex.Message}");
            }
        }

        private static string ExtractAssemblyPathFromStore(WorkProjectStore store)
        {
            if (store.Projects == null)
            {
                return "";
            }

            foreach (WorkProjectItem item in store.Projects)
            {
                string p = item.ProjectAssemblyPath?.Trim() ?? "";
                if (!string.IsNullOrEmpty(p))
                {
                    return p;
                }
            }

            return "";
        }

        private static BridgeResponse SetBoundAssemblyBridge(BridgeRequest request)
        {
            string path = (request.BoundAssemblyPath ?? request.Argument ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(path))
            {
                WorkProjectContext.ClearBoundAssembly();
                return BridgeResponse.Ok("已清空绑定装配体");
            }

            WorkProjectContext.SetBoundAssembly(path);
            return BridgeResponse.Ok("已设置绑定装配体");
        }

        private static void ParseEquationArgument(string argument, out string variableName, out string value)
        {
            variableName = "";
            value = "";
            string text = (argument ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            int idx = text.IndexOf('=');
            if (idx <= 0 || idx >= text.Length - 1)
            {
                return;
            }

            variableName = text.Substring(0, idx).Trim();
            value = text.Substring(idx + 1).Trim();
        }

        /// <summary>
        /// 将桥接命令封送到 SolidWorks/WinForms 的 STA 主上下文。
        /// 使用 <see cref="SynchronizationContext.Send"/>（等价于控件线程上的同步 Invoke），避免 Post+Wait 与消息泵错位；
        /// 长耗时 COM 仍可能阻塞该线程，见 asm2bom 任务窗格模式下的消息泵送。
        /// </summary>
        private BridgeResponse RunOnMainThread(Func<BridgeResponse> action)
        {
            Form? host = pluginControlHostForm;
            if (host != null && !host.IsDisposed)
            {
                if (!host.InvokeRequired)
                {
                    return ExecuteWithBridgeSuppress(action);
                }

                BridgeResponse? result = null;
                Exception? dispatchException = null;
                try
                {
                    host.Invoke(new Action(() =>
                    {
                        try
                        {
                            result = ExecuteWithBridgeSuppress(action);
                        }
                        catch (Exception ex)
                        {
                            dispatchException = ex;
                        }
                    }));
                }
                catch (Exception ex)
                {
                    return BridgeResponse.Fail(ex.Message);
                }

                if (dispatchException != null)
                {
                    return BridgeResponse.Fail(dispatchException.Message);
                }

                return result ?? BridgeResponse.Fail("未知错误");
            }

            var mainContext = GetMainSynchronizationContext();
            if (mainContext == null || SynchronizationContext.Current == mainContext)
            {
                return ExecuteWithBridgeSuppress(action);
            }

            BridgeResponse? ctxResult = null;
            Exception? ctxDispatchException = null;

            mainContext.Send(
                _ =>
                {
                    try
                    {
                        ctxResult = ExecuteWithBridgeSuppress(action);
                    }
                    catch (Exception ex)
                    {
                        ctxDispatchException = ex;
                    }
                },
                null);

            if (ctxDispatchException != null)
            {
                return BridgeResponse.Fail(ctxDispatchException.Message);
            }

            return ctxResult ?? BridgeResponse.Fail("未知错误");
        }

        /// <summary>
        /// 计算链传动齿轮位置（AI调用）。
        /// </summary>
        private static BridgeResponse CalculateChainTransmissionBridge(BridgeRequest? request)
        {
            try
            {
                // 解析请求参数
                JObject? args = request?.Arguments;
                if (args == null)
                {
                    return BridgeResponse.Fail("请提供 arguments 参数");
                }

                // 执行计算
                JObject result = Services.ChainTransmissionService.CalculateFromRequest(args);

                // 返回结果
                return new BridgeResponse
                {
                    Success = (bool)(result["success"] ?? false),
                    Message = (string)(result["message"] ?? ""),
                    Data = result
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"链传动计算失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 滚筒垂直电机位置 h 计算：直接调用仓库 calc_vertical_general.py。
        /// </summary>
        private static BridgeResponse CalculateDrumVerticalMotorHBridge(BridgeRequest? request)
        {
            try
            {
                JObject? args = request?.Arguments;
                if (args == null)
                {
                    return BridgeResponse.Fail("请提供 arguments 参数");
                }

                double? a = TryGetDouble(args["centerDistanceMm"]) ?? TryGetDouble(args["a"]);
                int? teeth = TryGetInt(args["teeth"]) ?? TryGetInt(args["z"]) ?? TryGetInt(args["齿数"]);
                int? links = TryGetInt(args["links"]) ?? TryGetInt(args["n"]) ?? TryGetInt(args["节数"]);
                double? pitch = TryGetDouble(args["pitchMm"]) ?? TryGetDouble(args["pitch"]) ?? TryGetDouble(args["p"]);

                if (!a.HasValue || a.Value <= 0)
                    return BridgeResponse.Fail("中心距 centerDistanceMm 必须为正数");
                if (!teeth.HasValue || teeth.Value <= 0)
                    return BridgeResponse.Fail("齿数 teeth 必须为正整数");
                if (!links.HasValue || links.Value <= 0)
                    return BridgeResponse.Fail("节数 links 必须为正整数");
                double pitchValue = (pitch.HasValue && pitch.Value > 0) ? pitch.Value : 12.7;

                string? scriptPath = FindCalcVerticalGeneralScriptPath();
                if (string.IsNullOrWhiteSpace(scriptPath))
                    return BridgeResponse.Fail("未找到仓库脚本 calc_vertical_general.py");

                var sb = new StringBuilder();
                sb.Append('"').Append(scriptPath).Append("\" --a ")
                  .Append(a.Value.ToString(CultureInfo.InvariantCulture))
                  .Append(" --teeth ").Append(teeth.Value)
                  .Append(" --links ").Append(links.Value)
                  .Append(" --pitch ").Append(pitchValue.ToString(CultureInfo.InvariantCulture))
                  .Append(" --json");
                string scriptArgs = sb.ToString();

                var psi = new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = scriptArgs,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                using var process = Process.Start(psi);
                if (process == null)
                    return BridgeResponse.Fail("无法启动 Python 进程");

                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                JObject? result = null;
                try
                {
                    result = JObject.Parse(output);
                }
                catch
                {
                    return BridgeResponse.Fail(
                        $"calc_vertical_general.py 输出不是有效 JSON。exit={process.ExitCode}, stderr={error.Trim()}, stdout={output.Trim()}");
                }

                bool ok = (bool)(result["ok"] ?? false);
                string message = (string?)(result["reason"] ?? result["message"] ?? "") ?? "";
                return new BridgeResponse
                {
                    Success = ok,
                    Message = message,
                    Data = result
                };
            }
            catch (Exception ex)
            {
                return BridgeResponse.Fail($"滚筒垂直电机位置 h 计算失败: {ex.Message}");
            }
        }

        private static string? FindCalcVerticalGeneralScriptPath()
        {
            // 1. 优先从嵌入资源释放到临时目录（保证随 dll 分发，不用依赖外部文件）
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("calc_vertical_general.py");
                if (stream != null)
                {
                    string tempDir = Path.Combine(Path.GetTempPath(), "SolidWorksAddinStudy");
                    Directory.CreateDirectory(tempDir);
                    string tempPath = Path.Combine(tempDir, "calc_vertical_general.py");
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                    {
                        stream.CopyTo(fs);
                    }
                    if (File.Exists(tempPath))
                        return tempPath;
                }
            }
            catch { }

            // 2. core/active.txt 指向的最新 slot
            if (PluginHotReload.TryGetActiveSlotDirectory(out string activeDir))
            {
                string candidate = Path.Combine(activeDir, "calc_vertical_general.py");
                if (File.Exists(candidate))
                    return candidate;
            }

            // 2. 当前运行实例的 slot
            string? instanceDir = AddinStudy.Current?.InstanceSlotDirectory;
            if (!string.IsNullOrWhiteSpace(instanceDir))
            {
                string candidate = Path.Combine(instanceDir, "calc_vertical_general.py");
                if (File.Exists(candidate))
                    return candidate;
            }

            // 3. 常规 fallback
            foreach (string root in new[] { Assembly.GetExecutingAssembly().Location, AppDomain.CurrentDomain.BaseDirectory })
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;

                string? baseDir = File.Exists(root) ? Path.GetDirectoryName(root) : root;
                if (string.IsNullOrWhiteSpace(baseDir))
                    continue;

                string sideBySide = Path.Combine(baseDir, "calc_vertical_general.py");
                if (File.Exists(sideBySide))
                    return sideBySide;

                var dir = new DirectoryInfo(baseDir);
                while (dir != null)
                {
                    foreach (string candidate in new[]
                    {
                        Path.Combine(dir.FullName, "share", "tools", "calc_vertical_general.py"),
                        Path.Combine(dir.FullName, "csharp_sw", "share", "tools", "calc_vertical_general.py"),
                    })
                    {
                        if (File.Exists(candidate))
                            return candidate;
                    }
                    dir = dir.Parent;
                }
            }
            return null;
        }

        private static double? TryGetDouble(JToken? token)
        {
            string? s = token?.ToString();
            if (string.IsNullOrWhiteSpace(s))
                return null;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return v;
            return null;
        }

        private static int? TryGetInt(JToken? token)
        {
            string? s = token?.ToString();
            if (string.IsNullOrWhiteSpace(s))
                return null;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                return v;
            return null;
        }
    }
}
