using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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

        [JsonProperty("equationVariable")]
        public string EquationVariable { get; set; } = "";

        [JsonProperty("equationValue")]
        public string EquationValue { get; set; } = "";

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

        /// <summary>选零件用：若提供则优先激活该已打开装配体；缺省则使用当前活动装配体。</summary>
        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        /// <summary>MCP 风格 <c>call_tool</c> 的工具名（与 <see cref="BridgeMcpToolInfo.Name"/> 一致）。</summary>
        [JsonProperty("toolName")]
        public string ToolName { get; set; } = "";

        [JsonProperty("arguments", NullValueHandling = NullValueHandling.Ignore)]
        public JObject? Arguments { get; set; }

        /// <summary>
        /// 为 true 时 <c>exportdwg</c> / <c>drw2dwg</c> / <c>asm2export</c> / <c>asm_all_drw2dwg</c> / <c>part_drawing_bulk_drw2dwg</c> 等将 DWG 落在母装配体侧（零件出图状态页批量操作；<c>part_drawing_bulk_drw2dwg</c> 命令本身已内置母装配体侧输出）。
        /// </summary>
        [JsonProperty("useMotherAssemblyDwgOutput")]
        public bool UseMotherAssemblyDwgOutput { get; set; }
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

        [JsonProperty("boundAssemblyPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? BoundAssemblyPath { get; set; }

        /// <summary>当前刷新的装配体完整路径（<c>refresh_part_drawing_status</c>）。</summary>
        [JsonProperty("assemblyPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyPath { get; set; }

        /// <summary>当前活动装配体文件名（含扩展名，<c>ai_get_active_assembly_name</c>）。</summary>
        [JsonProperty("assemblyName", NullValueHandling = NullValueHandling.Ignore)]
        public string? AssemblyName { get; set; }

        /// <summary>零件出图状态行（<c>refresh_part_drawing_status</c>）。</summary>
        [JsonProperty("partDrawingRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgePartDrawingRow>? PartDrawingRows { get; set; }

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

        /// <summary>与 BOM「类别」列一致：钣金件、钣金件展开错误、管件、机加件、组合件、其他（<c>query_current_part_category_type</c>）。</summary>
        [JsonProperty("partCategoryType", NullValueHandling = NullValueHandling.Ignore)]
        public string? PartCategoryType { get; set; }

        /// <summary>拓扑库用户标注的「零件类别」（如方管）；无标注时省略。</summary>
        [JsonProperty("topologyAnnotatedPartCategory", NullValueHandling = NullValueHandling.Ignore)]
        public string? TopologyAnnotatedPartCategory { get; set; }

        /// <summary>与 BOM「规格尺寸」列同源字符串（便于对照为何判为钣金/其他）。</summary>
        [JsonProperty("bomPartDimensionDisplay", NullValueHandling = NullValueHandling.Ignore)]
        public string? BomPartDimensionDisplay { get; set; }

        /// <summary>解析到的零件是否已在拓扑库中有记录。</summary>
        [JsonProperty("topologyPartRegistered", NullValueHandling = NullValueHandling.Ignore)]
        public bool? TopologyPartRegistered { get; set; }

        /// <summary>解析到的目标零件完整路径。</summary>
        [JsonProperty("resolvedPartPath", NullValueHandling = NullValueHandling.Ignore)]
        public string? ResolvedPartPath { get; set; }

        /// <summary>解析到的零件文件名（无扩展名）。</summary>
        [JsonProperty("resolvedPartName", NullValueHandling = NullValueHandling.Ignore)]
        public string? ResolvedPartName { get; set; }

        /// <summary>已注册配合行（<c>read_mate_annotations_latest</c>）。</summary>
        [JsonProperty("registeredMateRows", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeRegisteredMateRow>? RegisteredMateRows { get; set; }

        /// <summary>配合标注 JSON 的 updatedAt（毫秒）。</summary>
        [JsonProperty("mateAnnotationSnapshotUpdatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? MateAnnotationSnapshotUpdatedAt { get; set; }

        /// <summary>装配体各零件点云（<c>sample_assembly_mate_point_cloud_preview</c>）。</summary>
        [JsonProperty("assemblyComponentPointClouds", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeAssemblyComponentPointCloudRow>? AssemblyComponentPointClouds { get; set; }

        /// <summary>BOM 导出历史行（<c>read_bom_export_history_latest</c>）。</summary>
        [JsonProperty("bomExportHistoryEntries", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeBomExportHistoryEntry>? BomExportHistoryEntries { get; set; }

        /// <summary>BOM 导出历史 JSON 的 updatedAt（毫秒）。</summary>
        [JsonProperty("bomExportHistoryUpdatedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? BomExportHistoryUpdatedAt { get; set; }

        [JsonProperty("tools", NullValueHandling = NullValueHandling.Ignore)]
        public List<BridgeMcpToolInfo>? Tools { get; set; }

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

        [JsonProperty("area")]
        public double Area { get; set; }

        [JsonProperty("pointCount")]
        public int PointCount { get; set; }

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();
    }

    internal sealed class BridgeAssemblyComponentPointCloudRow
    {
        [JsonProperty("componentName")]
        public string ComponentName { get; set; } = "";

        [JsonProperty("componentPath")]
        public string ComponentPath { get; set; } = "";

        [JsonProperty("points")]
        public List<double[]> Points { get; set; } = new List<double[]>();

        [JsonProperty("isAnnotated")]
        public bool IsAnnotated { get; set; }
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

        private void StartCommandBridgeServer()
        {
            try
            {
                if (_commandBridgeHttpServer != null)
                {
                    return;
                }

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

        private void StopCommandBridgeServer()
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

        private BridgeResponse HandleBridgeRequest(BridgeRequest request)
        {
            string rawAction = request?.Action?.Trim() ?? "";
            if (string.Equals(rawAction, "refresh_part_drawing_status", StringComparison.OrdinalIgnoreCase)
                || string.Equals(rawAction, "refresh_model_and_workflow", StringComparison.OrdinalIgnoreCase))
            {
                return RefreshPartDrawingStatusBridge();
            }

            if (string.Equals(rawAction, "read_part_drawing_status_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingStatusLatestBridge();
            }

            if (string.Equals(rawAction, "read_mate_annotations_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateAnnotationsLatestBridge();
            }

            if (string.Equals(rawAction, "sample_assembly_mate_point_cloud_preview", StringComparison.OrdinalIgnoreCase))
            {
                return RunOnMainThread(() => SampleAssemblyMatePointCloudPreviewBridge());
            }

            if (string.Equals(rawAction, "read_bom_export_history_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadBomExportHistoryLatestBridge();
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

            List<BridgePartDrawingRow> bridgeRows = parts
                .Select(p => new BridgePartDrawingRow
                {
                    PartName = p.PartName ?? "",
                    PartType = p.PartType ?? "",
                    Dimension = p.Dimension ?? "",
                    EngineeringDrawing = p.IsDrawn ?? "",
                    HasSlddrw = p.HasSlddrw ?? "无SLDDRW",
                    Expanded = p.Expanded ?? "",
                    Quantity = p.Quantity ?? "",
                    CheckError = p.CheckError ?? ""
                })
                .ToList();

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
        /// 仅读取 %AppData%\SolidWorksAddinStudy\assembly_mate_annotations.json，不访问 SolidWorks。
        /// </summary>
        private static BridgeResponse ReadMateAnnotationsLatestBridge()
        {
            if (!MateAnnotationPublisher.TryReadLatest(out AssemblyMateAnnotationSnapshot snapshot))
            {
                return BridgeResponse.Fail("尚无配合标注缓存，请先在装配体特征树选中 Mate 并执行「标注配合」。");
            }

            return BuildMateAnnotationBridgeResponse(snapshot);
        }

        private static BridgeResponse SampleAssemblyMatePointCloudPreviewBridge()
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
            AssemblyMateAnnotationSnapshot snapshot = new AssemblyMateAnnotationSnapshot();
            if (!string.IsNullOrEmpty(asmPath))
            {
                MateAnnotationPublisher.TryReadForAssembly(asmPath, out snapshot);
            }

            if (snapshot.Mates == null || snapshot.Mates.Count == 0)
            {
                MateAnnotationPublisher.TryReadLatest(out snapshot);
            }

            AssemblyPointCloudSampler.CollectAnnotatedComponentKeys(
                snapshot,
                out HashSet<string> annotatedPaths,
                out HashSet<string> annotatedNames);

            List<AssemblyComponentPointCloud> clouds = AssemblyPointCloudSampler.SampleActiveAssembly(
                app,
                doc,
                annotatedPaths,
                annotatedNames,
                out string? sampleError);

            if (clouds.Count == 0)
            {
                return BridgeResponse.Fail(sampleError ?? "未能采样装配体点云");
            }

            List<BridgeAssemblyComponentPointCloudRow> rows = clouds
                .Select(c => new BridgeAssemblyComponentPointCloudRow
                {
                    ComponentName = c.ComponentName ?? "",
                    ComponentPath = c.ComponentPath ?? "",
                    Points = c.Points ?? new List<double[]>(),
                    IsAnnotated = c.IsAnnotated
                })
                .ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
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
                        Area = e.Area,
                        PointCount = e.Points?.Count ?? 0,
                        Points = e.Points ?? new List<double[]>()
                    }).ToList() ?? new List<BridgeRegisteredMateEntityRow>()
                })
                .ToList();

            return new BridgeResponse
            {
                Success = true,
                Message = "ok",
                AssemblyPath = snapshot.AssemblyPath,
                RegisteredMateRows = rows,
                MateAnnotationSnapshotUpdatedAt = snapshot.UpdatedAt
            };
        }

        /// <summary>
        /// 在 SolidWorks STA 主线程上调用 <see cref="PartDrawingStatusService"/>；持久化不依赖任务窗格。
        /// </summary>
        private BridgeResponse RefreshPartDrawingStatusBridge()
        {
            var mainContext = GetMainSynchronizationContext();
            if (mainContext == null)
            {
                return BridgeResponse.Fail("主线程上下文未初始化");
            }

            PartDrawingRefreshOutcome? outcome = null;
            Exception? dispatchEx = null;

            mainContext.Send(
                _ =>
                {
                    try
                    {
                        SldWorks? app = GetSwApp();
                        if (app == null)
                        {
                            outcome = new PartDrawingRefreshOutcome { ErrorMessage = "SolidWorks 未连接" };
                            return;
                        }

                        ModelDoc2 doc = (ModelDoc2)app.ActiveDoc;
                        if (doc == null)
                        {
                            outcome = new PartDrawingRefreshOutcome { ErrorMessage = "没有打开的文档" };
                            return;
                        }

                        outcome = PartDrawingStatusService.RefreshFromAssemblyModel(app, doc);
                    }
                    catch (Exception ex)
                    {
                        dispatchEx = ex;
                    }
                },
                null);

            if (dispatchEx != null)
            {
                return BridgeResponse.Fail($"刷新失败: {dispatchEx.Message}");
            }

            if (outcome == null)
            {
                return BridgeResponse.Fail("刷新失败：无结果");
            }

            if (!outcome.Ok)
            {
                return BridgeResponse.Fail(outcome.ErrorMessage);
            }

            var bridgeRows = outcome.Parts
                .Select(p => new BridgePartDrawingRow
                {
                    PartName = p.PartName ?? "",
                    PartType = p.PartType ?? "",
                    Dimension = p.Dimension ?? "",
                    EngineeringDrawing = p.IsDrawn ?? "",
                    HasSlddrw = p.HasSlddrw ?? "无SLDDRW",
                    Expanded = p.Expanded ?? "",
                    Quantity = p.Quantity ?? "",
                    CheckError = p.CheckError ?? ""
                })
                .ToList();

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

        /// <summary>Electron「零件出图状态」点行：在装配体中选中对应组件。</summary>
        private BridgeResponse SelectPartDrawingRowBridge(BridgeRequest request)
        {
            string partName = (request?.PartName ?? request?.Argument ?? string.Empty).Trim();
            string asmPath = (request?.AssemblyPath ?? request?.BoundAssemblyPath ?? string.Empty).Trim();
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
            if (PartDrawingAssemblySelection.TrySelectByBomPartName(app, preferred, partName, out string message))
            {
                return BridgeResponse.Ok(message);
            }

            return BridgeResponse.Fail(message);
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

                asm2bom.BomPartCategoryResolution bomCat = asm2bom.ComputeBomStylePartCategory(
                    part,
                    bomComponent,
                    allowMaterialPropertyWrite: false,
                    logPartName: string.IsNullOrWhiteSpace(partPath) ? null : Path.GetFileNameWithoutExtension(partPath));

                TopologyLabeler.Initialize();
                TopologyDatabase? db = TopologyLabeler.GetDatabase();

                bool registered = db != null && db.TryGetPartIdByNameAndPath(partTitle, partPath) != null;
                string? topologyUserCategory = db?.TryGetUserPartCategoryType(partTitle, partPath);

                var resp = new BridgeResponse
                {
                    Success = true,
                    Message = "ok",
                    TopologyPartRegistered = registered,
                    ResolvedPartPath = partPath,
                    ResolvedPartName = Path.GetFileNameWithoutExtension(partPath),
                    PartCategoryType = string.IsNullOrEmpty(bomCat.Category) ? null : bomCat.Category,
                    BomPartDimensionDisplay = string.IsNullOrEmpty(bomCat.DimensionDisplay) ? null : bomCat.DimensionDisplay,
                };
                if (!string.IsNullOrEmpty(topologyUserCategory))
                {
                    resp.TopologyAnnotatedPartCategory = topologyUserCategory;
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
            return n == "drw2dwg" || n == "opendwg" || n == "asm_all_drw2dwg" || n == "part_drawing_bulk_drw2dwg";
        }

        private static bool IsDwgExportStatusBridgeCommandId(int commandId)
        {
            return commandId == 1003 || commandId == 1006 || commandId == 1019 || commandId == 1043;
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

        private bool ExecuteCommandWithOptionalMotherAssemblyOutput(BridgeRequest request, string commandName)
        {
            if (request.UseMotherAssemblyDwgOutput)
            {
                using (PartDrawingExportOutputScope.Enter(TryGetActiveSavedAssemblyFullPath()))
                {
                    return ExecuteCommandByName(commandName);
                }
            }

            return ExecuteCommandByName(commandName);
        }

        private bool TryExecuteCommandByIdWithOptionalMotherAssemblyOutput(
            BridgeRequest request,
            int commandId,
            out string errorMessage)
        {
            if (request.UseMotherAssemblyDwgOutput)
            {
                using (PartDrawingExportOutputScope.Enter(TryGetActiveSavedAssemblyFullPath()))
                {
                    return TryExecuteCommandById(commandId, out errorMessage);
                }
            }

            return TryExecuteCommandById(commandId, out errorMessage);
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
                    if (IsDwgExportStatusBridgeCommandName(cmdLine))
                    {
                        PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
                    }

                    bool ok = ExecuteCommandWithOptionalMotherAssemblyOutput(request, cmdLine);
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
                case "query_current_part_category_type":
                    return QueryCurrentPartCategoryTypeBridge();
                case "set_bound_assembly":
                    return SetBoundAssemblyBridge(request);
                case "refresh_part_drawing_status":
                case "refresh_model_and_workflow":
                    return RefreshPartDrawingStatusBridge();
                case "read_part_drawing_status_latest":
                    return ReadPartDrawingStatusLatestBridge();
                case "read_mate_annotations_latest":
                    return ReadMateAnnotationsLatestBridge();
                case "sample_assembly_mate_point_cloud_preview":
                    return SampleAssemblyMatePointCloudPreviewBridge();
                case "read_bom_export_history_latest":
                    return ReadBomExportHistoryLatestBridge();
                case "select_part_drawing_row":
                    return SelectPartDrawingRowBridge(request);
                case "list_tools":
                    return new BridgeResponse
                    {
                        Success = true,
                        Message = "ok",
                        Tools = GetMcpToolsSnapshot()
                    };
                case "call_tool":
                    return CallToolBridge(request);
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

            if (string.Equals(actionName, "set_bound_assembly", StringComparison.OrdinalIgnoreCase))
            {
                return SetBoundAssemblyBridge(request);
            }

            if (string.Equals(actionName, "refresh_part_drawing_status", StringComparison.OrdinalIgnoreCase)
                || string.Equals(actionName, "refresh_model_and_workflow", StringComparison.OrdinalIgnoreCase))
            {
                return RefreshPartDrawingStatusBridge();
            }

            if (string.Equals(actionName, "read_part_drawing_status_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPartDrawingStatusLatestBridge();
            }

            if (string.Equals(actionName, "read_mate_annotations_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadMateAnnotationsLatestBridge();
            }

            if (string.Equals(actionName, "read_bom_export_history_latest", StringComparison.OrdinalIgnoreCase))
            {
                return ReadBomExportHistoryLatestBridge();
            }

            if (string.Equals(actionName, "select_part_drawing_row", StringComparison.OrdinalIgnoreCase))
            {
                string pn = (request.Argument ?? request.PartName ?? string.Empty).Trim();
                var sub = new BridgeRequest { PartName = pn, AssemblyPath = request.AssemblyPath, BoundAssemblyPath = request.BoundAssemblyPath };
                return SelectPartDrawingRowBridge(sub);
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

            bool commandOk = ExecuteCommandWithOptionalMotherAssemblyOutput(request, actionName);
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
                    Name = "set_bound_assembly",
                    Description = "设置绑定装配体（参数: boundAssemblyPath 或 argument，空则清空）"
                },
                new BridgeActionInfo
                {
                    Name = "refresh_part_drawing_status",
                    Description = "从当前装配体 BOM 刷新零件出图状态，并同步钣金/管件流程（方管按 STEP）"
                },
                new BridgeActionInfo
                {
                    Name = "refresh_model_and_workflow",
                    Description = "与 refresh_part_drawing_status 相同：刷新出图状态并写流程 work_projects.xml"
                },
                new BridgeActionInfo
                {
                    Name = "read_part_drawing_status_latest",
                    Description = "仅读 %AppData% 下 part_drawing_status_latest.json（不访问 SolidWorks；响应当前列表与时间戳）"
                },
                new BridgeActionInfo
                {
                    Name = "select_part_drawing_row",
                    Description = "在装配体中选中 BOM 行对应零件（参数: partName；可选 assemblyPath）"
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
                    Description = "从当前装配体 BOM 刷新零件出图状态，并同步钣金/管件流程（方管按 STEP 文件）",
                    InputSchema = McpNoArgsSchema("")
                });
            tools.Add(
                new BridgeMcpToolInfo
                {
                    Name = "refresh_model_and_workflow",
                    Description = "与 refresh_part_drawing_status 相同：刷新出图并更新 AppData 中 work_projects.xml",
                    InputSchema = McpNoArgsSchema("")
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
                    Name = "select_part_drawing_row",
                    Description = "在已打开装配体中选中与 BOM 名称匹配的零件实例（Electron 零件出图表联动）",
                    InputSchema = McpObjectSchema(
                        "arguments.partName 必填；assemblyPath 可选（与刷新快照一致）",
                        ("partName", "string", "BOM 零件名称列文本"),
                        ("assemblyPath", "string", "已保存装配体完整路径（若当前活动文档不是该装配体则用于切换）"))
                });
            return tools;
        }

        /// <summary>call_tool 成功时记入本机 drain 队列，供 Electron 对话区显示 <c>[SolidWorks 插件] …</c>（与工具栏一致）。</summary>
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
                if (IsDwgExportStatusBridgeCommandId(cmdId))
                {
                    PartDrawingStatusPublisher.ConsumePendingDwgExportPartNameHints();
                }

                if (!TryExecuteCommandByIdWithOptionalMotherAssemblyOutput(request, cmdId, out string err))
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
                    return WithSwChatToolLog(name, RefreshPartDrawingStatusBridge());
                case "read_part_drawing_status_latest":
                    return WithSwChatToolLog(name, ReadPartDrawingStatusLatestBridge());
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
                    var sub = new BridgeRequest { PartName = pn, AssemblyPath = ap };
                    return WithSwChatToolLog(name, SelectPartDrawingRowBridge(sub));
                }
                case "query_current_part_category_type":
                    return WithSwChatToolLog(name, QueryCurrentPartCategoryTypeBridge());
            }

            if (ExecuteCommandWithOptionalMotherAssemblyOutput(request, name))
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
            var mainContext = GetMainSynchronizationContext();
            if (mainContext == null || SynchronizationContext.Current == mainContext)
            {
                return action();
            }

            BridgeResponse? result = null;
            Exception? dispatchException = null;

            mainContext.Send(
                _ =>
                {
                    try
                    {
                        result = action();
                    }
                    catch (Exception ex)
                    {
                        dispatchException = ex;
                    }
                },
                null);

            if (dispatchException != null)
            {
                return BridgeResponse.Fail(dispatchException.Message);
            }

            return result ?? BridgeResponse.Fail("未知错误");
        }
    }
}
