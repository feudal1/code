namespace cad_plugin;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;
using cad_tools;
using CadContracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/// <summary>
/// CAD 业务核心：由 cad_loader 壳 Load(byte[]) 加载（热重载），实现 ICadPluginCore。
/// 原先的 [CommandMethod] 命令与 HTTP 命令桥逻辑全部收敛到这里：
///  - 交互式命令（HELLO / MERGEDWG / COPYFILE / ADD_CNC_TEXT / WL_*）→ RunInteractiveCommand
///  - HTTP 桥动作（hello / mergedwg / copyfile / open_dwg / close_dwg / read_selected_geometry_complete）→ ExecuteBridgeAction
/// </summary>
public sealed class PluginCore : ICadPluginCore
{
    public static PluginCore? Current { get; private set; }

    private static readonly CADWLRecommendationSettings DefaultRecommendationSettings = new CADWLRecommendationSettings();

    private string _coreDirectory = "";

    public string CoreName => "cad_plugin";

    public string Version =>
        typeof(PluginCore).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

    public string CoreDirectory => _coreDirectory;

    public void Initialize(string coreDirectory)
    {
        _coreDirectory = coreDirectory ?? string.Empty;
        Current = this;
        try
        {
            // 热重载时 loader 可能仍钉着旧版 cad_contracts；属性不存在则跳过。
            typeof(CadLog).GetProperty("TryGetActiveDocumentPath")
                ?.SetValue(null, (Func<string?>)TryGetActiveDocumentPath);
        }
        catch
        {
            // ignore
        }
        CadLog.Trace($"核心已初始化: cad_plugin v{Version} @ {_coreDirectory}");
        try
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        }
        catch
        {
            // 部分宿主环境不允许改控制台编码
        }
    }

    public void Terminate()
    {
        CadLog.Trace("核心已终止");
        if (Current == this)
        {
            Current = null;
        }
    }

    private static string? TryGetActiveDocumentPath()
    {
        try
        {
            return Application.DocumentManager?.MdiActiveDocument?.Name;
        }
        catch
        {
            return null;
        }
    }

    public void RunInteractiveCommand(string commandName)
    {
        CadLog.Trace($"[Core] 交互命令: {commandName}");
        switch (commandName.Trim().ToUpperInvariant())
        {
            case "HELLO":
                HelloCommand();
                break;
            case "MERGEDWG":
                DrawDividerCommand();
                break;
            case "COPYFILE":
                CopyCurrentFileToClipboard();
                break;
            case "ADD_CNC_TEXT":
                AddCncDrawingText();
                break;
            case "WL_LEARN_CURRENT":
                LearnCurrentDrawing();
                break;
            case "WL_RECOMMEND_CURRENT":
                RecommendCurrentDrawing();
                break;
            case "WL_APPLY_SUGGESTIONS":
                ApplyCurrentSuggestions();
                break;
            case "WL_EVAL_CURRENT":
                EvaluateCurrentRecommendations();
                break;
            case "OBB_ANNOTATE":
                ObbAnnotateCommand();
                break;
            default:
                ActiveEditor?.WriteMessage($"\n未知命令: {commandName}\n");
                break;
        }
    }

    /// <summary>
    /// 执行 HTTP 命令桥动作。argsJson 为请求体中除 action 外的其余字段的 JSON。
    /// 必须在 AutoCAD 主线程调用（loader 负责调度）。
    /// </summary>
    public string ExecuteBridgeAction(string action, string argsJson)
    {
        string key = (action ?? string.Empty).Trim().ToLowerInvariant();
        try
        {
            if (key.Equals("hello", StringComparison.Ordinal))
            {
                ActiveEditor?.WriteMessage("\nHello from CAD Plugin (HTTP bridge)!\n");
                return Ok("HELLO 已执行");
            }

            if (key.Equals("list_commands", StringComparison.Ordinal))
            {
                // 核心热重载扩展的桥命令列表（壳 list_commands 会合并展示）。
                // 仅构造静态 JSON、不访问 CAD 对象，可在桥线程安全调用。
                return new JObject
                {
                    ["success"] = true,
                    ["commands"] = new JArray
                    {
                        new JObject
                        {
                            ["id"] = 1009,
                            ["name"] = "obb_annotate",
                            ["localizedName"] = "OBB_ANNOTATE",
                            ["tooltip"] = "为选中对象绘制最小面积 OBB 包围框并标注长宽（绿色，obb 图层；尺寸复制到剪贴板）",
                        },
                    },
                }.ToString(Formatting.None);
            }

            if (key.Equals("mergedwg", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                string folderPath = Str(args, "folderPath");
                string outputPath = Str(args, "outputPath");
                bool keepOpen = Bool(args, "keepOpen");
                try
                {
                    string? savedPath = draw_divider.process_subfolders_with_divider(
                        string.IsNullOrEmpty(folderPath) ? null : folderPath,
                        string.IsNullOrEmpty(outputPath) ? null : outputPath,
                        keepOpen);
                    if (!string.IsNullOrEmpty(savedPath))
                    {
                        return new JObject
                        {
                            ["success"] = true,
                            ["message"] = $"mergedwg 已保存: {savedPath}",
                            ["outputPath"] = savedPath,
                        }.ToString(Formatting.None);
                    }

                    return Ok(string.IsNullOrEmpty(folderPath)
                        ? "mergedwg 已执行（用户选择目录）"
                        : $"mergedwg 已处理: {folderPath}");
                }
                catch (Exception ex)
                {
                    return Fail(ex.Message);
                }
            }

            if (key.Equals("copyfile", StringComparison.Ordinal))
            {
                copy_file_to_clipboard.Result result = copy_file_to_clipboard.Run();
                if (result.Success)
                {
                    return Ok($"已复制到剪贴板: {Path.GetFileName(result.FilePath)}");
                }

                return Fail(result.ErrorMessage ?? "copyfile 失败");
            }

            if (key.Equals("open_dwg", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                string documentPath = Str(args, "documentPath");
                if (string.IsNullOrEmpty(documentPath))
                {
                    return Fail("open_dwg 需要 documentPath");
                }

                return ExecuteOpenDwg(documentPath);
            }

            if (key.Equals("close_dwg", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                string documentPath = Str(args, "documentPath");
                try
                {
                    bool ok = close_cad_doc.run(string.IsNullOrEmpty(documentPath) ? null : documentPath);
                    return ok
                        ? Ok(string.IsNullOrEmpty(documentPath)
                            ? "已关闭活动 CAD 文档"
                            : $"close_dwg 已处理: {Path.GetFileName(documentPath)}")
                        : Fail("close_dwg 失败");
                }
                catch (Exception ex)
                {
                    return Fail(ex.Message);
                }
            }

            if (key.Equals("convert_dwg_version", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                return ExecuteConvertDwgVersion(args);
            }

            if (key.Equals("read_selected_geometry_complete", StringComparison.Ordinal))
            {
                return BuildReadSelectedGeometryResult();
            }

            if (key.Equals("obb_annotate", StringComparison.Ordinal))
            {
                return ExecuteObbAnnotateBridge();
            }

            if (key.Equals("read_model_geometry", StringComparison.Ordinal))
            {
                return ExecuteReadModelGeometryBridge();
            }

            if (key.Equals("refresh_dimension_tolerance", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                return ExecuteRefreshDimensionTolerance(args);
            }

            if (key.Equals("apply_pattern_annotations", StringComparison.Ordinal))
            {
                JObject args = ParseArgs(argsJson);
                return ExecuteApplyPatternAnnotations(args);
            }

            return Fail($"未找到桥动作: {action}");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"[Core] 动作 {action} 执行异常: {ex.Message}");
            return Fail($"动作 {action} 执行异常: {ex.Message}");
        }
    }

    #region 命令实现（原 CadCommands.cs）

    private static Editor? ActiveEditor => Application.DocumentManager?.MdiActiveDocument?.Editor;

    private void HelloCommand()
    {
        ActiveEditor?.WriteMessage("\nHello from CAD Plugin!\n");
    }

    private void DrawDividerCommand()
    {
        draw_divider.process_subfolders_with_divider();
    }

    private void CopyCurrentFileToClipboard()
    {
        Editor? editor = ActiveEditor;
        try
        {
            editor?.WriteMessage("\n正在保存当前文档并复制到剪贴板...\n");
            copy_file_to_clipboard.Result result = copy_file_to_clipboard.Run();
            if (result.Success)
            {
                editor?.WriteMessage($"\n已将文件复制到剪贴板: {Path.GetFileName(result.FilePath)}\n");
                editor?.WriteMessage($"完整路径: {result.FilePath}\n");
                return;
            }

            editor?.WriteMessage($"\n{result.ErrorMessage}\n");
        }
        catch (System.Exception ex)
        {
            editor?.WriteMessage($"\n复制文件到剪贴板时出错: {ex.Message}\n");
        }
    }

    private void LearnCurrentDrawing()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var ed = doc?.Editor;
        try
        {
            var acadDoc = GetActiveAcadDocument();
            if (acadDoc == null)
            {
                ed?.WriteMessage("\n错误：无法获取当前AutoCAD文档。\n");
                return;
            }

            var selectedEntities = doc == null ? new List<AcadEntity>() : GetSelectedAcadEntities(doc, acadDoc);
            var graphName = Path.GetFileNameWithoutExtension(acadDoc.FullName);
            var graph = selectedEntities.Count > 0
                ? CADGraphEdgeBuilder.BuildGraphFromEntities(acadDoc, selectedEntities, $"{graphName}_selected")
                : CADGraphEdgeBuilder.BuildGraphFromDocument(acadDoc, graphName);
            var wlFrequencies = CADWLGraphKernel.PerformWLIterations(graph, iterations: 3);

            var db = new CADDimensionDatabase();
            int graphId = db.UpsertCADGraphWithWL(graph, wlFrequencies);

            var rules = selectedEntities.Count > 0
                ? CADDimensionExtractor.ExtractRulesFromEntities(selectedEntities)
                : CADDimensionExtractor.ExtractRulesFromDocument(acadDoc);
            int savedRules = CADDimensionExtractor.SaveExtractedRules(db, graphId, rules);

            string scope = selectedEntities.Count > 0 ? $"选择集({selectedEntities.Count})" : "整图";
            ed?.WriteMessage($"\nWL学习完成[{scope}]：图节点 {graph.Nodes.Count}，提取标注规则 {savedRules} 条。\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\nWL学习失败：{ex.Message}\n");
        }
    }

    private void RecommendCurrentDrawing()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var ed = doc?.Editor;
        try
        {
            var acadDoc = GetActiveAcadDocument();
            if (acadDoc == null)
            {
                ed?.WriteMessage("\n错误：无法获取当前AutoCAD文档。\n");
                return;
            }

            var selectedEntities = doc == null ? new List<AcadEntity>() : GetSelectedAcadEntities(doc, acadDoc);
            var graph = selectedEntities.Count > 0
                ? CADGraphEdgeBuilder.BuildGraphFromEntities(acadDoc, selectedEntities, "CurrentDrawing_selected")
                : CADGraphEdgeBuilder.BuildGraphFromDocument(acadDoc, "CurrentDrawing");
            var wlFrequencies = CADWLGraphKernel.PerformWLIterations(graph, iterations: 3);

            var db = new CADDimensionDatabase();
            int sampleCount = db.GetAnnotatedGraphCount();
            if (sampleCount < DefaultRecommendationSettings.MinDistinctGraphs)
            {
                ed?.WriteMessage($"\n样本不足：当前仅 {sampleCount} 个已标注图，至少需要 {DefaultRecommendationSettings.MinDistinctGraphs} 个。\n");
                return;
            }

            var recommendations = CADWLRecommendationPolicy.Recommend(db, wlFrequencies, DefaultRecommendationSettings);
            if (recommendations.Count == 0)
            {
                ed?.WriteMessage("\n未找到满足阈值的推荐规则。\n");
                return;
            }

            ed?.WriteMessage($"\n推荐结果（Top {Math.Min(5, recommendations.Count)}）：\n");
            for (int i = 0; i < Math.Min(5, recommendations.Count); i++)
            {
                var r = recommendations[i];
                ed?.WriteMessage(
                    $"#{i + 1} 来源:{r.SourceGraph} 规则:{r.RuleName} 类型:{r.RuleType} 值:{r.DimensionValue} 相似度:{r.Similarity:F3} 置信度:{r.Confidence:F2}\n");
            }

            var eval = CADWLEvaluator.EvaluateHistoricalHitRate(recommendations);
            string scope = selectedEntities.Count > 0 ? $"选择集({selectedEntities.Count})" : "整图";
            ed?.WriteMessage($"评估代理指标[{scope}] Top1={eval.Top1:F3}, Top3={eval.Top3:F3}\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\n推荐失败：{ex.Message}\n");
        }
    }

    private void ApplyCurrentSuggestions()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var ed = doc?.Editor;
        if (doc == null)
        {
            return;
        }

        try
        {
            var acadDoc = GetActiveAcadDocument();
            if (acadDoc == null)
            {
                ed?.WriteMessage("\n错误：无法获取当前AutoCAD文档。\n");
                return;
            }

            var selectedEntities = GetSelectedAcadEntities(doc, acadDoc);
            var graph = selectedEntities.Count > 0
                ? CADGraphEdgeBuilder.BuildGraphFromEntities(acadDoc, selectedEntities, "CurrentDrawing_selected")
                : CADGraphEdgeBuilder.BuildGraphFromDocument(acadDoc, "CurrentDrawing");
            var wlFrequencies = CADWLGraphKernel.PerformWLIterations(graph, iterations: 3);
            var db = new CADDimensionDatabase();
            var recommendations = CADWLRecommendationPolicy.Recommend(db, wlFrequencies, DefaultRecommendationSettings);

            if (!CADWLRecommendationPolicy.CanAutoApply(recommendations, DefaultRecommendationSettings))
            {
                ed?.WriteMessage($"\n最高相似度不足 {DefaultRecommendationSettings.AutoApplySimilarity:F2}，仅展示建议不自动应用。\n");
                return;
            }

            var prompt = new PromptKeywordOptions("\n检测到高置信建议，是否写入注释摘要？")
            {
                AllowNone = false
            };
            prompt.Keywords.Add("Yes");
            prompt.Keywords.Add("No");
            prompt.Keywords.Default = "No";
            var result = ed?.GetKeywords(prompt);
            if (result == null || result.StringResult != "Yes")
            {
                ed?.WriteMessage("\n已取消应用。\n");
                return;
            }

            string annotationSummary = BuildSuggestionSummary(recommendations);
            InsertSummaryMText(doc, annotationSummary);
            ed?.WriteMessage("\n已将推荐摘要写入图纸（MText），可基于摘要执行人工确认标注。\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\n应用建议失败：{ex.Message}\n");
        }
    }

    private void EvaluateCurrentRecommendations()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var ed = doc?.Editor;
        try
        {
            var acadDoc = GetActiveAcadDocument();
            if (acadDoc == null)
            {
                ed?.WriteMessage("\n错误：无法获取当前AutoCAD文档。\n");
                return;
            }

            var selectedEntities = doc == null ? new List<AcadEntity>() : GetSelectedAcadEntities(doc, acadDoc);
            var graph = selectedEntities.Count > 0
                ? CADGraphEdgeBuilder.BuildGraphFromEntities(acadDoc, selectedEntities, "CurrentDrawing_selected")
                : CADGraphEdgeBuilder.BuildGraphFromDocument(acadDoc, "CurrentDrawing");
            var wlFrequencies = CADWLGraphKernel.PerformWLIterations(graph, iterations: 3);
            var db = new CADDimensionDatabase();
            var recommendations = CADWLRecommendationPolicy.Recommend(db, wlFrequencies, DefaultRecommendationSettings);
            var metrics = CADWLEvaluator.EvaluateHistoricalHitRate(recommendations);
            string scope = selectedEntities.Count > 0 ? $"选择集({selectedEntities.Count})" : "整图";
            ed?.WriteMessage($"\n当前图推荐评估[{scope}]：Top1={metrics.Top1:F3}, Top3={metrics.Top3:F3}, 候选数={recommendations.Count}\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\n评估失败：{ex.Message}\n");
        }
    }

    private void AddCncDrawingText()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        var ed = doc?.Editor;
        if (doc == null)
        {
            return;
        }

        try
        {
            ed?.WriteMessage("\n请输入CNC图纸信息：\n");

            var nameOpt = new PromptStringOptions("\n名称：");
            var nameResult = ed?.GetString(nameOpt);
            if (nameResult == null || nameResult.Status != PromptStatus.OK)
            {
                ed?.WriteMessage("\n操作取消。\n");
                return;
            }

            var materialOpt = new PromptStringOptions("\n材料规格：");
            var materialResult = ed?.GetString(materialOpt);
            if (materialResult == null || materialResult.Status != PromptStatus.OK)
            {
                ed?.WriteMessage("\n操作取消。\n");
                return;
            }

            var surfaceOpt = new PromptStringOptions("\n表面处理：");
            var surfaceResult = ed?.GetString(surfaceOpt);
            if (surfaceResult == null || surfaceResult.Status != PromptStatus.OK)
            {
                ed?.WriteMessage("\n操作取消。\n");
                return;
            }

            var quantityOpt = new PromptStringOptions("\n数量：");
            var quantityResult = ed?.GetString(quantityOpt);
            if (quantityResult == null || quantityResult.Status != PromptStatus.OK)
            {
                ed?.WriteMessage("\n操作取消。\n");
                return;
            }

            InsertCncTextBlock(doc, nameResult.StringResult, materialResult.StringResult, surfaceResult.StringResult, quantityResult.StringResult);
            ed?.WriteMessage("\nCNC图纸信息已添加到左下角。\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\n添加CNC文字失败：{ex.Message}\n");
        }
    }

    private void ObbAnnotateCommand()
    {
        var ed = ActiveEditor;
        try
        {
            var result = obb_annotation.Run(interactive: true);
            ed?.WriteMessage($"\n{result.Message}\n");
        }
        catch (System.Exception ex)
        {
            ed?.WriteMessage($"\nOBB标注失败: {ex.Message}\n");
        }
    }

    private static string ExecuteObbAnnotateBridge()
    {
        try
        {
            var result = obb_annotation.Run(interactive: false);
            return new JObject
            {
                ["success"] = result.Success,
                ["message"] = result.Message ?? (result.Success ? "OBB 标注已绘制" : "OBB 标注失败"),
                ["width"] = result.Width,
                ["height"] = result.Height,
                ["area"] = result.Area,
                ["angle"] = result.Angle,
                ["dimensions"] = result.Dimensions ?? "",
                ["corners"] = result.Corners == null
                    ? new JArray()
                    : new JArray(result.Corners.Select(c => new JArray(c.X, c.Y))),
            }.ToString(Formatting.None);
        }
        catch (Exception ex)
        {
            return Fail($"OBB 标注异常: {ex.Message}");
        }
    }

    private static AcadDocument? GetActiveAcadDocument()
    {
        var acadApp = CadConnect.GetOrCreateInstance();
        return acadApp?.ActiveDocument;
    }

    private static List<AcadEntity> GetSelectedAcadEntities(Document doc, AcadDocument acadDoc)
    {
        var result = new List<AcadEntity>();
        var selection = doc.Editor.SelectImplied();
        if (selection.Status != PromptStatus.OK || selection.Value == null)
        {
            return result;
        }

        var selectedHandles = new HashSet<string>(
            selection.Value.GetObjectIds().Select(id => id.Handle.ToString().ToUpperInvariant()));
        if (selectedHandles.Count == 0)
        {
            return result;
        }

        foreach (AcadEntity entity in acadDoc.ModelSpace)
        {
            string handle = TryGetEntityHandle(entity);
            if (!string.IsNullOrEmpty(handle) && selectedHandles.Contains(handle))
            {
                result.Add(entity);
            }
        }

        return result;
    }

    private static string TryGetEntityHandle(AcadEntity entity)
    {
        try
        {
            return (entity.Handle ?? string.Empty).ToUpperInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string BuildSuggestionSummary(
        List<(string RuleName, string DimensionValue, string DimensionType, double Similarity, double Confidence, string AnnotationStyle, string RuleType, string SourceGraph)> recommendations)
    {
        var lines = new List<string> { "WL Suggestions" };
        for (int i = 0; i < Math.Min(5, recommendations.Count); i++)
        {
            var r = recommendations[i];
            lines.Add($"{i + 1}. {r.RuleType}:{r.DimensionValue} sim={r.Similarity:F3} src={r.SourceGraph}");
        }
        return string.Join("\\P", lines);
    }

    private static void InsertSummaryMText(Document doc, string text)
    {
        var db = doc.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

            var mtext = new MText
            {
                Contents = text,
                Location = new Autodesk.AutoCAD.Geometry.Point3d(0, 0, 0),
                TextHeight = 2.5
            };
            modelSpace.AppendEntity(mtext);
            tr.AddNewlyCreatedDBObject(mtext, true);
            tr.Commit();
        }
    }

    private static void InsertCncTextBlock(Document doc, string name, string material, string surface, string quantity)
    {
        var db = doc.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

            // Get drawing extents to find bottom-left corner
            var extents = new Extents3d();
            bool hasExtents = false;

            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            var btr = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

            foreach (ObjectId objId in btr)
            {
                var ent = tr.GetObject(objId, OpenMode.ForRead) as Entity;
                if (ent != null)
                {
                    try
                    {
                        Extents3d entExt = ent.GeometricExtents;
                        if (!hasExtents)
                        {
                            extents = entExt;
                            hasExtents = true;
                        }
                        else
                        {
                            extents.AddExtents(entExt);
                        }
                    }
                    catch
                    {
                        // Some entities may not have geometric extents
                    }
                }
            }

            // Calculate bottom-left position with some margin
            double baseX = hasExtents ? extents.MinPoint.X + 10.0 : 10.0;
            double baseY = hasExtents ? extents.MinPoint.Y + 10.0 : 10.0;
            double textHeight = 3.0;
            double lineSpacing = 5.0;

            // Ensure text style supports Chinese characters
            EnsureChineseTextStyle(db, tr);

            // Create text lines
            var textLines = new[]
            {
                $"名称：{name}",
                $"材料规格：{material}",
                $"表面处理：{surface}",
                $"数量：{quantity}"
            };

            var styleTable = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            ObjectId styleId = styleTable.Has("CNC_Text_Style") ? styleTable["CNC_Text_Style"] : db.Textstyle;

            for (int i = 0; i < textLines.Length; i++)
            {
                var dbText = new DBText
                {
                    Position = new Point3d(baseX, baseY + i * lineSpacing, 0),
                    Height = textHeight,
                    TextString = textLines[i],
                    TextStyleId = styleId
                };
                modelSpace.AppendEntity(dbText);
                tr.AddNewlyCreatedDBObject(dbText, true);
            }

            tr.Commit();
        }
    }

    private static void EnsureChineseTextStyle(Database db, Transaction tr)
    {
        var styleTable = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);

        if (!styleTable.Has("CNC_Text_Style"))
        {
            styleTable.UpgradeOpen();
            var style = new TextStyleTableRecord { Name = "CNC_Text_Style" };

            // Try to use Chinese font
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
                catch
                {
                    // Fallback to default
                    style.FileName = "txt.shx";
                }
            }

            styleTable.Add(style);
            tr.AddNewlyCreatedDBObject(style, true);
        }
    }

    #endregion

    #region 桥动作实现（原 CadCommandBridge.cs 的核心逻辑）

    private sealed class GeometryRecord
    {
        public string Type { get; init; } = "";
        public double Length { get; init; }
        public double Radius { get; init; }
        public Point3d Start { get; init; }
        public Point3d End { get; init; }
        public Point3d Center { get; init; }
        public double StartAngle { get; init; }
        public double EndAngle { get; init; }
        /// <summary>continuous / dashed / center。攻牙剖视虚线与中心线必须与实线区分。</summary>
        public string LineStyle { get; init; } = "continuous";
        public JObject Json { get; init; } = new();
    }

    private sealed class AnnotationRecord
    {
        public string Id { get; init; } = "";
        public string Text { get; set; } = "";
        public double Measurement { get; init; }
        public bool HasTolerance { get; set; }
        public double UpperLimit { get; set; }
        public double LowerLimit { get; set; }
        public string ToleranceText { get; set; } = "";
        public string StyleName { get; init; } = "";
        public string DimTolFlags { get; init; } = "";
        public string ComTolFlags { get; init; } = "";
        public string TextOverride { get; init; } = "";
        public string EntityType { get; init; } = "";
        /// <summary>原生尺寸的真实测量语义；按原标注类型保存，禁止回忆时凭几何猜测。</summary>
        public string MeasurementKind { get; init; } = "";
        /// <summary>尺寸类型（几何推导专用）：length/radius/diameter/distance/span/angle/sum/thread/threadDepth；空=来自图纸标注。</summary>
        public string Kind { get; init; } = "";
        /// <summary>推导组是否折叠了图纸已有标注（继承其文字/公差）——对应图面真实存在的尺寸，应用时不应重复创建。</summary>
        public bool InheritedFromDimension { get; set; }
        public List<Point3d> DefPoints { get; init; } = new();
        public Point3d? DimLinePoint { get; init; }
        public double? DimRotation { get; init; }
        public List<string> GeometryIds { get; } = new();
    }

    private static string BuildReadSelectedGeometryResult()
    {
        Document? doc = Application.DocumentManager?.MdiActiveDocument;
        Editor? editor = doc?.Editor;
        if (doc == null || editor == null)
        {
            return Fail("AutoCAD 没有活动图纸");
        }

        // 读取顺序：① 当前预选集（pickfirst）→ ② 上一选集（Previous；命令经
        // SendStringToExecute 启动时 pickfirst 可能不会传给命令，Previous 仍保留
        // 用户最近一次选择）→ ③ 两者皆无时才在图面提示选取。
        string source = "当前选集";
        PromptSelectionResult? selection = SafeSelect(() => editor.SelectImplied());
        if (!HasSelection(selection))
        {
            selection = SafeSelect(() => editor.SelectPrevious());
            source = "上一选集";
        }

        if (!HasSelection(selection))
        {
            selection = SafeSelect(() => editor.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = "\n选择要读取的线条和对应标注: ",
            }));
            source = "本次选取";
        }

        if (!HasSelection(selection))
        {
            return Fail("未选择对象。");
        }

        var geometries = new List<GeometryRecord>();
        var annotations = new List<AnnotationRecord>();
        Database db = doc.Database;
        var skipped = new List<string>();
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            foreach (ObjectId objectId in selection!.Value.GetObjectIds())
            {
                if (!objectId.IsValid || objectId.IsErased)
                {
                    continue;
                }

                string handle = objectId.Handle.ToString().ToUpperInvariant();
                Entity? entity = OpenEntityForRead(tr, objectId, out string? openError);
                if (entity == null)
                {
                    skipped.Add($"#{handle} 打开失败: {openError ?? "非图元对象"}");
                    continue;
                }

                try
                {
                    string lineStyle = ResolveLineStyle(tr, entity);
                    if (entity is Line line)
                    {
                        AddLineGeometry(geometries, handle, line.StartPoint, line.EndPoint, lineStyle);
                    }
                    else if (entity is Arc arc)
                    {
                        AddArcGeometry(geometries, handle, arc, lineStyle);
                    }
                    else if (entity is Circle circle)
                    {
                        AddCircleGeometry(geometries, handle, circle, lineStyle);
                    }
                    else if (entity is Polyline polyline)
                    {
                        AddPolylineGeometry(geometries, handle, polyline, lineStyle);
                    }
                    else if (entity is Dimension dimension)
                    {
                        ReadDimensionRecord(tr, dimension, handle, annotations, skipped);
                    }
                    else
                    {
                        skipped.Add($"#{handle} 暂不支持: {entity.GetType().Name}");
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add($"#{handle} 读取异常: {ex.Message}");
                }
            }

            tr.Commit();
        }

        CadLog.Trace($"[ReadGeometry] source={source}, selectedCount={selection.Value.Count}, " +
            $"geometryCount={geometries.Count}, rawDimensionCount={annotations.Count}, skippedCount={skipped.Count}");
        foreach (GeometryRecord geometry in geometries)
        {
            string handle = geometry.Json["id"]?.ToString() ?? "?";
            CadLog.Trace($"[ReadGeometry] geometry handle={handle}, type={geometry.Type}, lineStyle={geometry.LineStyle}, length={geometry.Length:0.######}, " +
                $"radius={geometry.Radius:0.######}, start={geometry.Start}, end={geometry.End}, center={geometry.Center}");
        }
        foreach (AnnotationRecord annotation in annotations)
        {
            CadLog.Trace($"[ReadGeometry] rawDimension id={annotation.Id}, entityType={annotation.EntityType}, " +
                $"text={annotation.Text}, measurement={annotation.Measurement:0.######}, " +
                $"defPoints={FormatPointList(annotation.DefPoints)}, dimLinePoint={(annotation.DimLinePoint?.ToString() ?? "<null>")}, " +
                $"rotation={(annotation.DimRotation?.ToString("0.######", CultureInfo.InvariantCulture) ?? "<null>")}, " +
                $"tolerance={(annotation.HasTolerance ? $"upper={annotation.UpperLimit:0.######},lower={annotation.LowerLimit:0.######},text={annotation.ToleranceText}" : "<none>")}");
        }

        // 拓扑化记录：选中线条/圆弧构成连接图，用 WL 颜色细化计算结构签名
        // （与尺度、旋转、平移无关）；拓扑相同的图形得到相同签名。
        // 中心线 / 图框边不进签名；攻牙剖视只取螺纹虚线+底孔+钻尖核心。
        List<GeometryRecord> topologyGeometries = SelectTopologyGeometries(geometries);
        PatternTopologyResult topology = BuildPatternTopology(topologyGeometries);
        CadLog.Trace($"[ReadGeometry] topology signature={topology.Signature}, eps={topology.Eps:0.######}, topologyNodes={topologyGeometries.Count}/{geometries.Count}, nodes=" +
            string.Join("; ", topology.Nodes.Select(n => $"{n.Id}:{n.Type}:{n.LineStyle}:len={n.Length:0.######}:degree={n.Degree}:wl={n.WlColor}")));

        // 标注 ↔ 线条关联（以标注为主：一个标注可对应一个或多个线条）
        // 容差按图纸坐标量级自适应，避免大图幅下固定绝对容差导致关联失败
        double maxCoord = ComputeMaxCoordinate(geometries);
        double assocTol = Math.Max(0.02, maxCoord * 1e-6);
        double chainTol = Math.Max(0.05, assocTol * 2.0);
        double bridgeTol = Math.Max(chainTol * 2.0, maxCoord * 1e-5);
        foreach (AnnotationRecord annotation in annotations)
        {
            annotation.GeometryIds.AddRange(AssociateGeometryForAnnotation(
                annotation.Measurement, geometries, assocTol, chainTol, bridgeTol, maxCoord,
                annotation.DefPoints, annotation.DimRotation));
            CadLog.Trace($"[ReadGeometry] association dimension={annotation.Id} text={annotation.Text} -> " +
                $"[{string.Join(",", annotation.GeometryIds)}]");
        }

        // 靠"自己的图像"：仅从选中几何自身推导候选尺寸（不依赖已有尺寸对象）。
        // 已有标注（若存在且几何/测量匹配）折叠其自定义文字与公差到对应推导组——
        // 识别靠几何，但"公差是要标注的"，从已有标注继承可省去手工重填；
        // 图纸没有标注时（如本次：4 个几何、0 个标注）推导组即完整候选集。
        var derivedAnnotations = DeriveAnnotationsFromGeometry(topologyGeometries, maxCoord, assocTol);
        int derivedCount = 0;
        if (derivedAnnotations.Count > 0)
        {
            CadLog.Trace($"[ReadGeometry] derived candidates count={derivedAnnotations.Count}: " +
                string.Join("; ", derivedAnnotations.Select(a => $"{a.Kind}:{a.Measurement:0.######}->[{string.Join(",", a.GeometryIds)}]")));
            foreach (AnnotationRecord derived in derivedAnnotations)
            {
                AnnotationRecord? folded = null;
                foreach (AnnotationRecord existing in annotations)
                {
                    if (ShouldFoldDerivedAnnotation(existing, derived, assocTol))
                    {
                        folded = existing;
                        break;
                    }
                }

                if (folded != null)
                {
                    // 继承已有标注的自定义文字与公差（识别不依赖它，但标注内容保留）。
                    // 标记"图面已有真实尺寸"：前端"应用识别图案"时不重复创建。
                    derived.InheritedFromDimension = true;
                    if (!string.IsNullOrEmpty(folded.Text))
                    {
                        derived.Text = folded.Text;
                    }

                    derived.HasTolerance = folded.HasTolerance;
                    derived.UpperLimit = folded.UpperLimit;
                    derived.LowerLimit = folded.LowerLimit;
                    derived.ToleranceText = folded.ToleranceText;
                    annotations.Remove(folded);
                }

                annotations.Add(derived);
                derivedCount++;
            }
        }

        // items 为每个线条补上关联标注（一个标注可对应多个线条；单关联时保留旧字段 annotation）
        var items = new JArray();
        foreach (GeometryRecord geometry in geometries)
        {
            JObject item = (JObject)geometry.Json.DeepClone();
            string handle = geometry.Json["id"]?.ToString() ?? "";
            var attached = annotations
                .Where(a => a.GeometryIds.Contains(handle))
                .ToList();
            if (attached.Count == 1)
            {
                item["annotation"] = attached[0].Text;
            }

            if (attached.Count > 0)
            {
                var attachedJson = new JArray();
                foreach (AnnotationRecord annotation in attached)
                {
                    attachedJson.Add(new JObject
                    {
                        ["id"] = annotation.Id,
                        ["text"] = annotation.Text,
                        ["measurement"] = annotation.Measurement,
                        ["hasTolerance"] = annotation.HasTolerance,
                        ["toleranceText"] = annotation.ToleranceText,
                    });
                }

                item["annotations"] = attachedJson;
            }

            items.Add(item);
        }

        var annotationsJson = new JArray();
        double specPtTol = Math.Max(0.05, assocTol * 2.0);
        foreach (AnnotationRecord annotation in annotations)
        {
            // 相对锚点描述：每个定义点相对于所属图元的位置（与图纸坐标无关，供"应用"重算）
            var anchorSpecs = new JArray();
            foreach (Point3d dp in annotation.DefPoints)
            {
                int idx = FindGeometryAtPoint(dp, geometries, specPtTol, annotation.DimRotation);
                if (idx < 0)
                {
                    // 半径标注的圆心端：圆心不在圆弧"身上"，按圆心命中（仅圆/圆弧）
                    idx = FindCenterAtPoint(dp, geometries, specPtTol);
                }

                if (idx < 0)
                {
                    continue;
                }

                GeometryRecord g = geometries[idx];
                string nodeId = g.Json["id"]?.ToString() ?? "";
                if (g.Type == "line")
                {
                    anchorSpecs.Add(new JObject
                    {
                        ["nodeId"] = nodeId,
                        ["kind"] = "line",
                        ["param"] = ProjectParamOnSegment(dp, g.Start, g.End),
                    });
                }
                else if (g.Type == "arc" || g.Type == "circle")
                {
                    if (Distance3(dp, g.Center) <= specPtTol)
                    {
                        // 圆心端：应用时取当前图元圆心
                        anchorSpecs.Add(new JObject
                        {
                            ["nodeId"] = nodeId,
                            ["kind"] = "center",
                            ["param"] = 0,
                        });
                    }
                    else
                    {
                        double ang = Math.Atan2(dp.Y - g.Center.Y, dp.X - g.Center.X);
                        // 绝对 WCS 方位角：前端应用时须叠加图案转角，否则旋转 90° 后仍钉在原象限（如右侧）。
                        anchorSpecs.Add(new JObject
                        {
                            ["nodeId"] = nodeId,
                            ["kind"] = "arc",
                            ["param"] = ang,
                        });
                    }
                }
            }

            // 尺寸线位置点相对测量段的编码（沿向/法向，按段长归一）
            JObject? dimLineSpec = null;
            if (annotation.DimLinePoint is Point3d dlp && annotation.DefPoints.Count >= 2)
            {
                Point3d p0 = annotation.DefPoints[0];
                Point3d p1 = annotation.DefPoints[1];
                double dx = p1.X - p0.X;
                double dy = p1.Y - p0.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-9)
                {
                    double ux = dx / len;
                    double uy = dy / len;
                    double nx = -uy;
                    double ny = ux;
                    double along = ((dlp.X - p0.X) * ux + (dlp.Y - p0.Y) * uy) / len;
                    double normal = ((dlp.X - p0.X) * nx + (dlp.Y - p0.Y) * ny) / len;
                    dimLineSpec = new JObject { ["along"] = along, ["normal"] = normal };
                }
            }

            // 旋转角相对测量段方向（应用时按当前段方向重算，随图纸旋转自适应）
            double? rotationDelta = null;
            if (annotation.DimRotation is double rot && annotation.DefPoints.Count >= 2)
            {
                Point3d p0 = annotation.DefPoints[0];
                Point3d p1 = annotation.DefPoints[1];
                rotationDelta = rot - Math.Atan2(p1.Y - p0.Y, p1.X - p0.X);
            }

            annotationsJson.Add(new JObject
            {
                ["id"] = annotation.Id,
                ["text"] = annotation.Text,
                ["measurement"] = annotation.Measurement,
                ["hasTolerance"] = annotation.HasTolerance,
                ["toleranceUpper"] = annotation.UpperLimit,
                ["toleranceLower"] = annotation.LowerLimit,
                ["toleranceText"] = annotation.ToleranceText,
                ["geometryIds"] = new JArray(annotation.GeometryIds),
                // 诊断字段：定位"没读到公差"时显示样式/覆盖与 COM 有效值
                ["dimStyle"] = annotation.StyleName,
                ["dimTolFlags"] = annotation.DimTolFlags,
                ["dimComFlags"] = annotation.ComTolFlags,
                ["dimTextOverride"] = annotation.TextOverride,
                ["dimEntityType"] = annotation.EntityType,
                ["measurementKind"] = annotation.MeasurementKind,
                // 几何推导类型（length/radius/diameter/distance/span/angle/sum/thread/threadDepth）；空=图纸原有标注。
                // 折叠了已有标注的推导组按"本次尺寸"处理（图面已有真实尺寸，应用时跳过创建）
                ["kind"] = annotation.Kind,
                ["source"] = annotation.Kind.Length > 0 && !annotation.InheritedFromDimension ? "derived" : "dimension",
                ["dimDefPoints"] = new JArray(annotation.DefPoints.Select(p => new JArray(p.X, p.Y, p.Z))),
                ["dimLinePoint"] = annotation.DimLinePoint is Point3d dlp2 ? new JArray(dlp2.X, dlp2.Y, dlp2.Z) : null,
                ["dimRotation"] = annotation.DimRotation,
                // 相对锚点（与坐标无关）
                ["anchorSpecs"] = anchorSpecs,
                ["dimLineSpec"] = dimLineSpec,
                ["rotationDelta"] = rotationDelta,
            });
        }

        var patternNodesJson = BuildPatternNodesJson(topology);

        // 有标注子图：只取"真实标注"（图纸原有标注 + 继承了标注的推导组）引用的线条/圆弧，
        // 在子图自身拓扑上重算签名——没标的图元不进图案（记录只保留真实标注，推导候选不记录）。
        PatternTopologyResult? annotatedTopology = null;
        var annotatedIds = new HashSet<string>(
            annotations
                .Where(a => a.Kind.Length == 0 || a.InheritedFromDimension || IsTapHoleKind(a.Kind))
                .SelectMany(a => a.GeometryIds),
            StringComparer.OrdinalIgnoreCase);
        if (annotatedIds.Count > 0)
        {
            var subGeometries = SelectTopologyGeometries(geometries
                .Where(g => annotatedIds.Contains(g.Json["id"]?.ToString() ?? ""))
                .ToList());
            if (subGeometries.Count > 0 && subGeometries.Count < geometries.Count)
            {
                annotatedTopology = BuildPatternTopology(subGeometries);
            }
        }

        var payload = new JObject
        {
            ["items"] = items,
            ["annotations"] = annotationsJson,
            ["pattern"] = new JObject
            {
                ["signature"] = topology.Signature,
                ["nodes"] = patternNodesJson,
                ["annotatedSignature"] = annotatedTopology?.Signature,
                ["annotatedNodes"] = annotatedTopology != null ? BuildPatternNodesJson(annotatedTopology) : null,
                ["edges"] = BuildPatternEdgesJson(topology),
                ["annotatedEdges"] = annotatedTopology != null ? BuildPatternEdgesJson(annotatedTopology) : null,
            },
            ["count"] = geometries.Count,
            ["topologyCount"] = topologyGeometries.Count,
            ["ignoredCount"] = Math.Max(0, geometries.Count - topologyGeometries.Count),
            ["annotationCount"] = annotations.Count,
            ["selectionSource"] = source,
            ["skipped"] = new JArray(skipped),
        };
        string output = "GEOMETRY_JSON:" + payload.ToString(Formatting.None);
        // 调试：把最近一次读取的完整载荷落盘，便于离线分析配对/可视化问题
        try
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "mycad-last-geometry.json");
            File.WriteAllText(dumpPath, payload.ToString(Formatting.Indented));
        }
        catch
        {
            // 落盘失败不影响主流程
        }
        string skipNote = skipped.Count > 0 ? $"，跳过 {skipped.Count} 个无法读取的图元" : "";
        int ignoredCount = Math.Max(0, geometries.Count - topologyGeometries.Count);
        string dropNote = ignoredCount > 0 ? $"，拓扑已剔除 {ignoredCount} 条多余线段" : "";
        int toleranceCount = annotations.Count(
            a => a.HasTolerance || a.ToleranceText.Length > 0);
        string tolNote = toleranceCount > 0 ? $"；其中 {toleranceCount} 个尺寸带公差" : "";
        string derivedNote = derivedCount > 0 ? $"；其中 {derivedCount} 个由几何推导" : "";
        return new JObject
        {
            ["success"] = true,
            ["message"] = $"已读取 {geometries.Count} 个几何、{annotations.Count} 个尺寸标注（来源：{source}{derivedNote}{dropNote}{skipNote}{tolNote}）",
            ["output"] = output,
        }.ToString(Formatting.None);
    }

    /// <summary>
    /// 应用识别图案：在当前图纸按前端给定的锚点（已从记录变换到当前坐标系）创建尺寸标注，
    /// 还原标注文字与公差。锚点来自记录的定义点（尺寸界线原点/捕捉点）。
    /// 请求：{ groups: [ { text, measurement, hasTolerance, toleranceUpper, toleranceLower,
    ///   entityType, defPoints: [[x,y,z],[x,y,z]], dimLinePoint, dimRotation } ] }
    /// </summary>
    private static string ExecuteApplyPatternAnnotations(JObject args)
    {
        Document? doc = Application.DocumentManager?.MdiActiveDocument;
        if (doc == null)
        {
            return Fail("AutoCAD 没有活动图纸");
        }

        Database db = doc.Database;
        var groups = args["groups"] as JArray;
        if (groups == null)
        {
            // 兼容经 execute_command 的 documentPath 携带请求体（避免 loader 重建/重启 AutoCAD）
            string? docPath = args["documentPath"]?.ToString();
            if (!string.IsNullOrWhiteSpace(docPath))
            {
                try
                {
                    JObject parsed = JObject.Parse(docPath);
                    groups = parsed["groups"] as JArray;
                }
                catch
                {
                    groups = null;
                }
            }
        }

        if (groups == null || groups.Count == 0)
        {
            return Fail("没有可应用的标注组");
        }

        var created = new List<string>();
        var failed = new List<string>();
        // HTTP/Idle 桥是在 AutoCAD 命令上下文之外执行的；写模型空间前必须显式锁定当前文档，
        // 否则 Transaction 在 AppendEntity 时会抛 eLockViolation。
        using DocumentLock documentLock = doc.LockDocument();
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            BlockTable? bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
            BlockTableRecord? ms = bt != null
                ? tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite) as BlockTableRecord
                : null;
            if (ms == null)
            {
                return Fail("无法打开模型空间");
            }

            foreach (JObject g in groups.OfType<JObject>())
            {
                try
                {
                    string text = g["text"]?.ToString() ?? "";
                    bool textOverride = g["textOverride"]?.Type == JTokenType.Boolean
                        && (bool)g["textOverride"]!;
                    bool hasTolerance = g["hasTolerance"]?.Type == JTokenType.Boolean
                        && (bool)g["hasTolerance"]!;
                    double upper = Num(g, "toleranceUpper");
                    double lower = Num(g, "toleranceLower");
                    string entityType = g["entityType"]?.ToString() ?? "";
                    double? rotation = g["dimRotation"]?.Type is JTokenType.Float or JTokenType.Integer
                        ? g["dimRotation"]!.Value<double>()
                        : (double?)null;
                    List<Point3d> defPoints = ReadPointArray(g["defPoints"] as JArray);
                    if (defPoints.Count < 2)
                    {
                        failed.Add($"{text}(缺少定义点)");
                        continue;
                    }

                    Point3d? dimLinePoint = ReadPoint(g["dimLinePoint"] as JArray);
                    CadLog.Trace($"[PatternApply] 请求组 text={text}, measurement={Num(g, "measurement"):0.###}, entityType={entityType}, " +
                        $"defPoints={FormatPointList(defPoints)}, dimLinePoint={(dimLinePoint?.ToString() ?? "<null>")}, " +
                        $"rotation={(rotation?.ToString("0.######", CultureInfo.InvariantCulture) ?? "<null>")}, " +
                        $"tolerance={(hasTolerance ? $"upper={upper:0.######}, lower={lower:0.######}" : "<none>")}");
                    Point3d fallbackDlp = new Point3d(
                        (defPoints[0].X + defPoints[1].X) / 2.0,
                        (defPoints[0].Y + defPoints[1].Y) / 2.0,
                        0.0);

                    Dimension dim;
                    switch (entityType)
                    {
                        case "RotatedDimension" when rotation.HasValue:
                        {
                            var ld = new RotatedDimension();
                            ld.XLine1Point = defPoints[0];
                            ld.XLine2Point = defPoints[1];
                            ld.Rotation = rotation.Value;
                            ld.DimLinePoint = dimLinePoint ?? fallbackDlp;
                            dim = ld;
                            break;
                        }
                        case "DiametricDimension":
                        {
                            var dd = new DiametricDimension();
                            // 圆心由两端点中点确定（直径线两端即弦点）
                            dd.ChordPoint = defPoints[0];
                            dd.FarChordPoint = defPoints[1];
                            dim = dd;
                            break;
                        }
                        case "RadialDimension":
                        {
                            var rd = new RadialDimension();
                            rd.Center = defPoints[0];
                            rd.ChordPoint = defPoints[1];
                            dim = rd;
                            break;
                        }
                        case "AngularDimension" when defPoints.Count >= 3:
                        {
                            // 定义点：[顶点, 射线1上一点, 射线2上一点]；尺寸线点=弧点。
                            // 本 acdbmgd 版本的角度标注类为 Point3AngularDimension（3 点角度）。
                            var ad = new Point3AngularDimension();
                            ad.CenterPoint = defPoints[0];
                            ad.XLine1Point = defPoints[1];
                            ad.XLine2Point = defPoints[2];
                            ad.ArcPoint = dimLinePoint ?? new Point3d(
                                (defPoints[1].X + defPoints[2].X) / 2.0,
                                (defPoints[1].Y + defPoints[2].Y) / 2.0,
                                0.0);
                            dim = ad;
                            break;
                        }
                        default: // AlignedDimension / 未知类型
                        {
                            var ad = new AlignedDimension();
                            ad.XLine1Point = defPoints[0];
                            ad.XLine2Point = defPoints[1];
                            ad.DimLinePoint = dimLinePoint ?? fallbackDlp;
                            dim = ad;
                            break;
                        }
                    }

                    // 普通尺寸不覆盖文字，让 AutoCAD 按定义点显示测量值。
                    // 攻牙规格（M12 / 2-M8×1.25）必须写回文字覆盖，否则会变成光秃的 12；
                    // textOverride=true 允许任意文字覆盖（如 S24 / %%c20 带公差直径）。
                    if (textOverride || LooksLikeThreadCallout(text))
                    {
                        dim.DimensionText = text;
                    }

                    dim.Color = Color.FromColorIndex(ColorMethod.ByAci, 3); // ACI 3 = 绿色

                    ms.AppendEntity(dim);
                    tr.AddNewlyCreatedDBObject(dim, true);
                    if (hasTolerance && (Math.Abs(upper) > 1e-15 || Math.Abs(lower) > 1e-15))
                    {
                        ApplyToleranceViaCom(dim, upper, lower);
                    }

                    string createdHandle = dim.ObjectId.Handle.ToString().ToUpperInvariant();
                    created.Add(createdHandle);
                    CadLog.Trace($"[PatternApply] 创建成功 handle={createdHandle}, actualMeasurement={dim.Measurement:0.######}");
                }
                catch (Exception ex)
                {
                    string failedText = g["text"]?.ToString() ?? "?";
                    failed.Add($"{failedText}({ex.Message})");
                    CadLog.Trace($"[PatternApply] 创建失败 text={failedText}, exception={ex}");
                }
            }

            tr.Commit();
        }

        string failNote = failed.Count > 0 ? $"，失败 {failed.Count}: {string.Join("; ", failed)}" : "";
        return Ok($"已在 CAD 创建 {created.Count} 个标注{failNote}");
    }

    /// <summary>读取活动图纸模型空间全部图元（线/圆弧/圆/多段线/尺寸），无需用户选集。</summary>
    private static string ExecuteReadModelGeometryBridge()
    {
        Document? doc = Application.DocumentManager?.MdiActiveDocument;
        if (doc == null)
        {
            return Fail("AutoCAD 没有活动图纸");
        }

        Database db = doc.Database;
        var geometries = new List<GeometryRecord>();
        var annotations = new List<AnnotationRecord>();
        var skipped = new List<string>();
        using (doc.LockDocument())
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            BlockTable? bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
            BlockTableRecord? ms = bt != null
                ? tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead) as BlockTableRecord
                : null;
            if (ms == null)
            {
                return Fail("无法打开模型空间");
            }

            foreach (ObjectId objectId in ms)
            {
                if (!objectId.IsValid || objectId.IsErased)
                {
                    continue;
                }

                if (tr.GetObject(objectId, OpenMode.ForRead) is not Entity entity)
                {
                    continue;
                }

                string handle = objectId.Handle.ToString().ToUpperInvariant();
                try
                {
                    string lineStyle = ResolveLineStyle(tr, entity);
                    switch (entity)
                    {
                        case Line line:
                            AddLineGeometry(geometries, handle, line.StartPoint, line.EndPoint, lineStyle);
                            break;
                        case Arc arc:
                            AddArcGeometry(geometries, handle, arc, lineStyle);
                            break;
                        case Circle circle:
                            AddCircleGeometry(geometries, handle, circle, lineStyle);
                            break;
                        case Polyline polyline:
                            AddPolylineGeometry(geometries, handle, polyline, lineStyle);
                            break;
                        case Dimension dimension:
                            ReadDimensionRecord(tr, dimension, handle, annotations, skipped);
                            break;
                        default:
                            skipped.Add($"#{handle} {entity.GetType().Name}");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add($"#{handle} 读取异常: {ex.Message}");
                }
            }

            tr.Commit();
        }

        var annotationJson = new JArray(annotations.Select(a => new JObject
        {
            ["id"] = a.Id,
            ["text"] = a.Text,
            ["measurement"] = a.Measurement,
            ["entityType"] = a.EntityType,
            ["measurementKind"] = a.MeasurementKind,
            ["hasTolerance"] = a.HasTolerance,
            ["toleranceUpper"] = a.UpperLimit,
            ["toleranceLower"] = a.LowerLimit,
            ["toleranceText"] = a.ToleranceText,
        }));
        return new JObject
        {
            ["success"] = true,
            ["message"] = $"已读取 {geometries.Count} 个图元, {annotations.Count} 个尺寸, 跳过 {skipped.Count} 个对象",
            ["count"] = geometries.Count,
            ["geometries"] = new JArray(geometries.Select(g => g.Json)),
            ["dimensions"] = annotationJson,
            ["skipped"] = new JArray(skipped),
        }.ToString(Formatting.None);
    }

    /// <summary>经 COM 为尺寸应用公差（自动生成匿名样式覆盖，与属性面板一致）。</summary>
    private static void ApplyToleranceViaCom(Dimension dimension, double upper, double lower)
    {
        try
        {
            // 先写入 AcDbDimension 原生属性，确保图形数据库和重生成后仍保留公差。
            dimension.Dimtol = true;
            dimension.Dimtp = upper;
            dimension.Dimtm = lower;
            // 公差尾零抑制：0.100 → 0.1，0.000 → 0。
            dimension.Dimtzin |= 8;
            CadLog.Trace($"[PatternApply] 原生公差已写入 handle={dimension.ObjectId.Handle}, upper={upper:0.######}, lower={lower:0.######}");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"[PatternApply] 原生公差写入失败 handle={dimension.ObjectId.Handle}: {ex.Message}");
        }

        try
        {
            object? com = dimension.AcadObject;
            if (com == null)
            {
                return;
            }

            Type t = com.GetType();
            // acTolSymmetrical=1（±x，upper=-lower）/ acTolDeviation=2（+上/-下）
            int display = Math.Abs(upper + lower) <= 1e-12 && Math.Abs(upper) > 1e-15 ? 1 : 2;
            t.InvokeMember("ToleranceDisplay", BindingFlags.SetProperty, null, com, new object[] { display });
            t.InvokeMember("ToleranceUpperLimit", BindingFlags.SetProperty, null, com, new object[] { upper });
            t.InvokeMember("ToleranceLowerLimit", BindingFlags.SetProperty, null, com, new object[] { lower });
            CadLog.Trace($"[PatternApply] COM 公差已写入 handle={dimension.ObjectId.Handle}");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"[PatternApply] COM 公差写入失败 handle={dimension.ObjectId.Handle}: {ex.Message}");
        }

        // 必须在所有写入完成后重算尺寸块：否则匿名块仍是公差前内容，REGEN 也不显示公差。
        RecomputeDimensionBlockQuietly(dimension);
    }

    /// <summary>重算尺寸渲染块（公差/文字写入后调用），失败仅记日志。</summary>
    private static void RecomputeDimensionBlockQuietly(Dimension dimension)
    {
        try
        {
            dimension.Dimtol = true;
            dimension.Dimtzin |= 8;
            dimension.RecomputeDimensionBlock(true);
            dimension.Draw();
            CadLog.Trace($"[PatternApply] 尺寸块已重算 handle={dimension.ObjectId.Handle}, tol={dimension.Dimtol}, tp={dimension.Dimtp:0.######}, tm={dimension.Dimtm:0.######}");
        }
        catch (Exception ex)
        {
            CadLog.Trace($"[PatternApply] 尺寸块重算失败 handle={dimension.ObjectId.Handle}: {ex.Message}");
        }
    }

    /// <summary>对已创建的尺寸重新应用公差并重算渲染块。参数：handles[]、toleranceUpper、toleranceLower。</summary>
    private static string ExecuteRefreshDimensionTolerance(JObject args)
    {
        Document? doc = Application.DocumentManager?.MdiActiveDocument;
        if (doc == null)
        {
            return Fail("AutoCAD 没有活动图纸");
        }

        var handles = (args["handles"] as JArray)?.Select(h => h?.ToString() ?? "").Where(s => s.Length > 0).ToList();
        double upper = Num(args, "toleranceUpper");
        double lower = Num(args, "toleranceLower");
        if (handles == null || handles.Count == 0)
        {
            // 兼容旧 loader：execute_command 只透传 documentPath 字段，载荷为整段请求 JSON。
            string? payload = args["documentPath"]?.ToString();
            if (!string.IsNullOrWhiteSpace(payload))
            {
                try
                {
                    JObject parsed = JObject.Parse(payload);
                    handles = (parsed["handles"] as JArray)?.Select(h => h?.ToString() ?? "").Where(s => s.Length > 0).ToList();
                    upper = Num(parsed, "toleranceUpper");
                    lower = Num(parsed, "toleranceLower");
                }
                catch
                {
                    // documentPath 不是 JSON 时按无载荷处理
                }
            }
        }

        if (handles == null || handles.Count == 0)
        {
            return Fail("handles 不能为空");
        }

        if (Math.Abs(upper) <= 1e-15 && Math.Abs(lower) <= 1e-15)
        {
            return Fail("toleranceUpper/toleranceLower 不能同时为 0");
        }

        Database db = doc.Database;
        var refreshed = new List<string>();
        var failed = new List<string>();
        using (doc.LockDocument())
        using (Transaction tr = db.TransactionManager.StartTransaction())
        {
            BlockTable? bt = tr.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
            BlockTableRecord? ms = bt != null
                ? tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite) as BlockTableRecord
                : null;
            if (ms == null)
            {
                return Fail("无法打开模型空间");
            }

            foreach (string handleText in handles)
            {
                try
                {
                    if (!TryOpenDimensionByHandle(tr, db, handleText, out Dimension? dimension) || dimension == null)
                    {
                        failed.Add($"{handleText}(未找到或不是尺寸)");
                        continue;
                    }

                    dimension.UpgradeOpen();
                    ApplyToleranceViaCom(dimension, upper, lower);
                    // COM 写入可能把 tm 写回带符号负值；最终以原生幅值覆写后再重算，
                    // 保证匿名块按 上=upper / 下=-|lower| 渲染。
                    dimension.Dimtol = true;
                    dimension.Dimtp = upper;
                    dimension.Dimtm = Math.Abs(lower);
                    dimension.Dimtzin |= 8;
                    dimension.Dimtfac = 1.0;   // 公差文字高度系数：样式为 0 时公差零高度不可见
                    dimension.RecomputeDimensionBlock(true);
                    dimension.Draw();
                    CadLog.Trace($"[PatternApply] 公差覆写完成 handle={dimension.ObjectId.Handle}, tol={dimension.Dimtol}, tp={dimension.Dimtp:0.######}, tm={dimension.Dimtm:0.######}, tfac={dimension.Dimtfac:0.######}, tzin={dimension.Dimtzin}");
                    refreshed.Add(dimension.ObjectId.Handle.ToString().ToUpperInvariant());
                }
                catch (Exception ex)
                {
                    failed.Add($"{handleText}({ex.Message})");
                }
            }

            tr.Commit();
        }

        string failNote = failed.Count > 0 ? $"，失败 {failed.Count}: {string.Join("; ", failed)}" : "";
        return Ok($"已刷新 {refreshed.Count} 个尺寸公差{failNote}");
    }

    private static bool TryOpenDimensionByHandle(Transaction tr, Database db, string handleText, out Dimension? dimension)
    {
        dimension = null;
        try
        {
            long handleValue = Convert.ToInt64(handleText.Trim().TrimStart('#'), 16);
            Handle handle = new Handle(handleValue);
            ObjectId id = db.GetObjectId(false, handle, 0);
            if (!id.IsValid)
            {
                return false;
            }

            dimension = tr.GetObject(id, OpenMode.ForWrite) as Dimension;
            return dimension != null;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatPointList(IReadOnlyList<Point3d> points)
    {
        if (points.Count == 0) return "<empty>";
        return string.Join("; ", points.Select(p =>
            $"({p.X.ToString("0.######", CultureInfo.InvariantCulture)},{p.Y.ToString("0.######", CultureInfo.InvariantCulture)},{p.Z.ToString("0.######", CultureInfo.InvariantCulture)})"));
    }

    private static double Num(JObject o, string key)
    {
        JToken? v = o[key];
        if (v?.Type is JTokenType.Float or JTokenType.Integer)
        {
            return v.Value<double>();
        }

        return 0.0;
    }

    private static List<Point3d> ReadPointArray(JArray? arr)
    {
        var list = new List<Point3d>();
        if (arr == null)
        {
            return list;
        }

        foreach (JToken item in arr)
        {
            Point3d? p = ReadPoint(item as JArray);
            if (p.HasValue)
            {
                list.Add(p.Value);
            }
        }

        return list;
    }

    private static Point3d? ReadPoint(JArray? arr)
    {
        if (arr == null || arr.Count < 2)
        {
            return null;
        }

        double x = arr[0]?.Type is JTokenType.Float or JTokenType.Integer ? arr[0]!.Value<double>() : 0.0;
        double y = arr[1]?.Type is JTokenType.Float or JTokenType.Integer ? arr[1]!.Value<double>() : 0.0;
        double z = arr.Count > 2 && arr[2]?.Type is JTokenType.Float or JTokenType.Integer ? arr[2]!.Value<double>() : 0.0;
        return new Point3d(x, y, z);
    }

    private static PromptSelectionResult? SafeSelect(Func<PromptSelectionResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool HasSelection(PromptSelectionResult? result)
    {
        return result != null && result.Status == PromptStatus.OK && result.Value != null && result.Value.Count > 0;
    }

    /// <summary>
    /// 以读模式打开实体；若对象已被本事务以写模式打开（AutoCAD 对尺寸求值等），
    /// 回退为写模式复用同一对象，避免 eNotOpenForWrite。
    /// </summary>
    private static Entity? OpenEntityForRead(Transaction tr, ObjectId objectId, out string? error)
    {
        error = null;
        try
        {
            return tr.GetObject(objectId, OpenMode.ForRead) as Entity;
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
            when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NotOpenForWrite)
        {
            try
            {
                return tr.GetObject(objectId, OpenMode.ForWrite) as Entity;
            }
            catch (Exception ex2)
            {
                error = ex2.Message;
                return null;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool LooksLikeThreadCallout(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return Regex.IsMatch(text.Trim(), @"^\s*\d*\s*-?\s*M\d", RegexOptions.IgnoreCase);
    }

    private static bool IsTapHoleKind(string kind)
    {
        return string.Equals(kind, "thread", StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, "threadDepth", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameGeometryIds(AnnotationRecord a, AnnotationRecord b)
    {
        if (a.GeometryIds.Count != b.GeometryIds.Count)
        {
            return false;
        }

        return a.GeometryIds.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(b.GeometryIds.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    private static bool ShouldFoldDerivedAnnotation(AnnotationRecord existing, AnnotationRecord derived, double assocTol)
    {
        if (Math.Abs(existing.Measurement - derived.Measurement) > Math.Max(assocTol, 0.05))
        {
            return false;
        }

        if (SameGeometryIds(existing, derived))
        {
            return true;
        }

        if (IsTapHoleKind(derived.Kind) && LooksLikeThreadCallout(existing.Text))
        {
            return true;
        }

        if (string.Equals(derived.Kind, "threadDepth", StringComparison.OrdinalIgnoreCase)
            && existing.GeometryIds.Any(id => derived.GeometryIds.Contains(id, StringComparer.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static string ResolveLineStyle(Transaction tr, Entity entity)
    {
        string name = entity.Linetype ?? "";
        if (string.IsNullOrWhiteSpace(name)
            || name.Equals("ByLayer", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ByBlock", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (tr.GetObject(entity.LayerId, OpenMode.ForRead) is LayerTableRecord layer
                    && tr.GetObject(layer.LinetypeObjectId, OpenMode.ForRead) is LinetypeTableRecord lt)
                {
                    name = lt.Name ?? "";
                }
            }
            catch
            {
                // 图层线型解析失败时按 Continuous 处理
            }
        }

        string upper = (name ?? "").ToUpperInvariant();
        short colorIndex = 7;
        try
        {
            Color color = entity.Color;
            if (color.ColorMethod == ColorMethod.ByLayer
                && tr.GetObject(entity.LayerId, OpenMode.ForRead) is LayerTableRecord layer)
            {
                colorIndex = layer.Color.ColorIndex;
            }
            else
            {
                colorIndex = color.ColorIndex;
            }
        }
        catch
        {
            // ignore
        }

        bool centerName = upper.Contains("CENTER") || upper.Contains("DASHDOT")
            || upper.Contains("ISO04") || upper.Contains("ISO08");
        // 中心线常见：CENTER 线型，或红色点划线。不要把红色虚线螺纹当成中心线。
        if (centerName || (colorIndex == 1 && (upper.Contains("CENTER") || upper.Contains("DASHDOT"))))
        {
            return "center";
        }

        if (upper.Contains("DASH") || upper.Contains("HIDDEN") || upper.Contains("PHANTOM")
            || upper.Contains("DIVIDE") || upper.Contains("ISO02") || upper.Contains("ISO03")
            || upper.Contains("ISO05") || upper.Contains("ISO07"))
        {
            return "dashed";
        }

        return "continuous";
    }

    private static JObject LineJson(string id, double length, Point3d start, Point3d end, string lineStyle)
    {
        return new JObject
        {
            ["id"] = id,
            ["type"] = "line",
            ["length"] = length,
            ["lineStyle"] = lineStyle,
            ["start"] = new JArray(start.X, start.Y, start.Z),
            ["end"] = new JArray(end.X, end.Y, end.Z),
        };
    }

    private static void AddLineGeometry(
        List<GeometryRecord> geometries,
        string id,
        Point3d start,
        Point3d end,
        string lineStyle)
    {
        double length = start.DistanceTo(end);
        if (length < 1e-9)
        {
            return;
        }

        geometries.Add(new GeometryRecord
        {
            Type = "line",
            Length = length,
            Radius = 0,
            Start = start,
            End = end,
            LineStyle = lineStyle,
            Json = LineJson(id, length, start, end, lineStyle),
        });
    }

    private static void AddArcGeometry(List<GeometryRecord> geometries, string id, Arc arc, string lineStyle)
    {
        double sweep = arc.EndAngle - arc.StartAngle;
        while (sweep < 0.0)
        {
            sweep += Math.PI * 2.0;
        }

        double length = Math.Abs(sweep) * arc.Radius;
        geometries.Add(new GeometryRecord
        {
            Type = "arc",
            Length = length,
            Radius = arc.Radius,
            Start = arc.StartPoint,
            End = arc.EndPoint,
            Center = arc.Center,
            StartAngle = arc.StartAngle,
            EndAngle = arc.EndAngle,
            LineStyle = lineStyle,
            Json = new JObject
            {
                ["id"] = id,
                ["type"] = "arc",
                ["length"] = length,
                ["lineStyle"] = lineStyle,
                ["radius"] = arc.Radius,
                ["center"] = new JArray(arc.Center.X, arc.Center.Y, arc.Center.Z),
                ["start"] = new JArray(arc.StartPoint.X, arc.StartPoint.Y, arc.StartPoint.Z),
                ["end"] = new JArray(arc.EndPoint.X, arc.EndPoint.Y, arc.EndPoint.Z),
                ["startAngle"] = arc.StartAngle,
                ["endAngle"] = arc.EndAngle,
            },
        });
    }

    private static void AddCircleGeometry(List<GeometryRecord> geometries, string id, Circle circle, string lineStyle)
    {
        double circumference = 2.0 * Math.PI * circle.Radius;
        geometries.Add(new GeometryRecord
        {
            Type = "circle",
            Length = circumference,
            Radius = circle.Radius,
            Start = circle.Center,
            End = circle.Center,
            Center = circle.Center,
            LineStyle = lineStyle,
            Json = new JObject
            {
                ["id"] = id,
                ["type"] = "circle",
                ["length"] = circumference,
                ["lineStyle"] = lineStyle,
                ["radius"] = circle.Radius,
                ["center"] = new JArray(circle.Center.X, circle.Center.Y, circle.Center.Z),
            },
        });
    }

    private static void AddPolylineGeometry(
        List<GeometryRecord> geometries,
        string handle,
        Polyline polyline,
        string lineStyle)
    {
        int n = polyline.NumberOfVertices;
        if (n < 2)
        {
            return;
        }

        int segs = polyline.Closed ? n : n - 1;
        for (int i = 0; i < segs; i++)
        {
            Point3d p0 = polyline.GetPoint3dAt(i);
            Point3d p1 = polyline.GetPoint3dAt((i + 1) % n);
            double bulge = polyline.GetBulgeAt(i);
            string id = segs == 1 ? handle : handle + ":" + i.ToString(CultureInfo.InvariantCulture);
            if (Math.Abs(bulge) < 1e-9)
            {
                AddLineGeometry(geometries, id, p0, p1, lineStyle);
                continue;
            }

            // bulge = tan(sweep/4)；正值逆时针
            double sweep = 4.0 * Math.Atan(bulge);
            double chord = p0.DistanceTo(p1);
            if (chord < 1e-9 || Math.Abs(sweep) < 1e-9)
            {
                AddLineGeometry(geometries, id, p0, p1, lineStyle);
                continue;
            }

            double radius = Math.Abs(chord / (2.0 * Math.Sin(sweep / 2.0)));
            double mx = (p0.X + p1.X) / 2.0;
            double my = (p0.Y + p1.Y) / 2.0;
            double dx = (p1.X - p0.X) / chord;
            double dy = (p1.Y - p0.Y) / chord;
            double nx = -dy;
            double ny = dx;
            double offset = Math.Cos(sweep / 2.0) * radius * Math.Sign(sweep);
            var center = new Point3d(mx - nx * offset, my - ny * offset, p0.Z);
            double startAng = Math.Atan2(p0.Y - center.Y, p0.X - center.X);
            double endAng = Math.Atan2(p1.Y - center.Y, p1.X - center.X);
            double length = Math.Abs(sweep) * radius;
            geometries.Add(new GeometryRecord
            {
                Type = "arc",
                Length = length,
                Radius = radius,
                Start = p0,
                End = p1,
                Center = center,
                StartAngle = startAng,
                EndAngle = endAng,
                LineStyle = lineStyle,
                Json = new JObject
                {
                    ["id"] = id,
                    ["type"] = "arc",
                    ["length"] = length,
                    ["lineStyle"] = lineStyle,
                    ["radius"] = radius,
                    ["center"] = new JArray(center.X, center.Y, center.Z),
                    ["start"] = new JArray(p0.X, p0.Y, p0.Z),
                    ["end"] = new JArray(p1.X, p1.Y, p1.Z),
                    ["startAngle"] = startAng,
                    ["endAngle"] = endAng,
                },
            });
        }
    }

    /// <summary>
    /// 拓扑只用结构图元：丢掉中心线/孤立长线；攻牙剖视只保留螺纹+底孔+钻尖。
    /// </summary>
    private static List<GeometryRecord> SelectTopologyGeometries(List<GeometryRecord> geometries)
    {
        var kept = DropExtraLines(geometries, out List<string> dropped);
        if (dropped.Count > 0)
        {
            CadLog.Trace($"[ReadGeometry] dropped extra lines: {string.Join(",", dropped)}");
        }

        if (kept.Count == 0)
        {
            return geometries;
        }

        double eps = ComputeEndpointTolerance(kept);
        List<int>? core = FindTapHoleCoreIndices(kept, eps);
        if (core != null && core.Count >= 4)
        {
            CadLog.Trace($"[ReadGeometry] tap-hole core kept {core.Count}/{kept.Count}: [" +
                string.Join(",", core.Select(i => kept[i].Json["id"])) + "]");
            return core.Select(i => kept[i]).ToList();
        }

        return kept;
    }

    /// <summary>
    /// 丢掉不参与主体结构的线段：中心线、端点不挨着别人的孤立线、长度远超中位数的图框/中心线。
    /// </summary>
    private static List<GeometryRecord> DropExtraLines(List<GeometryRecord> geometries, out List<string> dropped)
    {
        dropped = new List<string>();
        if (geometries.Count <= 1)
        {
            return geometries.ToList();
        }

        double eps = ComputeEndpointTolerance(geometries);
        int n = geometries.Count;
        var coincidentDeg = new int[n];
        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                if (!EndpointsTouch(geometries[i], geometries[j], eps))
                {
                    continue;
                }

                coincidentDeg[i]++;
                coincidentDeg[j]++;
            }
        }

        var lineLengths = geometries.Where(g => g.Type == "line" && g.Length > 1e-9)
            .Select(g => g.Length).OrderBy(x => x).ToList();
        double median = lineLengths.Count == 0
            ? 0
            : lineLengths[lineLengths.Count / 2];
        bool hasCluster = coincidentDeg.Any(d => d >= 1);

        var kept = new List<GeometryRecord>();
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            string id = g.Json["id"]?.ToString() ?? "?";
            bool isolated = hasCluster && coincidentDeg[i] == 0;
            bool longOutlier = g.Type == "line" && median > 1e-9 && g.Length > median * 4.0 && coincidentDeg[i] <= 1;
            if (g.LineStyle == "center" || isolated || longOutlier)
            {
                dropped.Add($"{id}({g.LineStyle},deg={coincidentDeg[i]},len={g.Length:0.##})");
                continue;
            }

            kept.Add(g);
        }

        return kept.Count > 0 ? kept : geometries.ToList();
    }

    /// <summary>
    /// 攻牙剖视核心：钻尖 V（约 118°）+ 两条底孔壁 + 外侧两条螺纹虚线 + 两端封口横线。
    /// 钻尖端点常同时连着底孔壁和封口横线，必须成对找平行墙，不能各取最近一条。
    /// </summary>
    private static List<int>? FindTapHoleCoreIndices(List<GeometryRecord> geometries, double eps)
    {
        int n = geometries.Count;
        var vees = new List<(int A, int B, Point3d Apex)>();
        for (int i = 0; i < n; i++)
        {
            if (geometries[i].Type != "line" || geometries[i].LineStyle == "center")
            {
                continue;
            }

            for (int j = i + 1; j < n; j++)
            {
                if (geometries[j].Type != "line" || geometries[j].LineStyle == "center")
                {
                    continue;
                }

                Point3d? shared = FindSharedEndpoint(geometries[i], geometries[j], eps);
                if (!shared.HasValue)
                {
                    continue;
                }

                Point3d pi = OtherEndpoint(geometries[i], shared.Value);
                Point3d pj = OtherEndpoint(geometries[j], shared.Value);
                double d1x = pi.X - shared.Value.X;
                double d1y = pi.Y - shared.Value.Y;
                double d2x = pj.X - shared.Value.X;
                double d2y = pj.Y - shared.Value.Y;
                double l1 = Math.Sqrt(d1x * d1x + d1y * d1y);
                double l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
                if (l1 < 1e-9 || l2 < 1e-9)
                {
                    continue;
                }

                double cos = (d1x * d2x + d1y * d2y) / (l1 * l2);
                cos = Math.Max(-1.0, Math.Min(1.0, cos));
                double deg = Math.Acos(cos) * 180.0 / Math.PI;
                if (deg < 100.0 || deg > 140.0)
                {
                    continue;
                }

                vees.Add((i, j, shared.Value));
            }
        }

        if (vees.Count == 0)
        {
            return null;
        }

        foreach ((int va, int vb, Point3d apex) in vees)
        {
            Point3d endA = OtherEndpoint(geometries[va], apex);
            Point3d endB = OtherEndpoint(geometries[vb], apex);
            var candA = LinesAtPoint(endA, geometries, eps, va, vb);
            var candB = LinesAtPoint(endB, geometries, eps, va, vb);
            int solidA = -1;
            int solidB = -1;
            double bestWallLen = -1;
            foreach (int a in candA)
            {
                foreach (int b in candB)
                {
                    if (a == b || geometries[a].Type != "line" || geometries[b].Type != "line")
                    {
                        continue;
                    }

                    double? gap = ParallelLineDistance(
                        geometries[a], geometries[b],
                        Math.Max(geometries[a].Length, geometries[b].Length));
                    if (!gap.HasValue || gap.Value < 1e-6)
                    {
                        continue;
                    }

                    double wallLen = geometries[a].Length + geometries[b].Length;
                    if (wallLen > bestWallLen)
                    {
                        bestWallLen = wallLen;
                        solidA = a;
                        solidB = b;
                    }
                }
            }

            if (solidA < 0 || solidB < 0)
            {
                continue;
            }

            double wallMax = Math.Max(geometries[solidA].Length, geometries[solidB].Length);
            var core = new HashSet<int> { va, vb, solidA, solidB };
            var threadCands = new List<int>();
            for (int k = 0; k < n; k++)
            {
                if (core.Contains(k) || geometries[k].Type != "line" || geometries[k].LineStyle == "center")
                {
                    continue;
                }

                if (geometries[k].Length > wallMax * 1.2)
                {
                    continue;
                }

                bool parallelWall = ParallelLineDistance(
                    geometries[k], geometries[solidA], Math.Max(geometries[k].Length, geometries[solidA].Length)).HasValue
                    || ParallelLineDistance(
                        geometries[k], geometries[solidB], Math.Max(geometries[k].Length, geometries[solidB].Length)).HasValue;
                if (!parallelWall)
                {
                    continue;
                }

                threadCands.Add(k);
            }

            threadCands.Sort((a, b) => geometries[b].Length.CompareTo(geometries[a].Length));
            int d0 = -1;
            int d1 = -1;
            for (int t = 0; t < threadCands.Count; t++)
            {
                for (int u = t + 1; u < threadCands.Count; u++)
                {
                    int ia = threadCands[t];
                    int ib = threadCands[u];
                    if (Math.Abs(geometries[ia].Length - geometries[ib].Length) > Math.Max(0.2, geometries[ia].Length * 0.08))
                    {
                        continue;
                    }

                    double? gap = ParallelLineDistance(
                        geometries[ia], geometries[ib],
                        Math.Max(geometries[ia].Length, geometries[ib].Length));
                    if (!gap.HasValue || gap.Value < 1e-6)
                    {
                        continue;
                    }

                    d0 = ia;
                    d1 = ib;
                    break;
                }

                if (d0 >= 0)
                {
                    break;
                }
            }

            if (d0 >= 0 && d1 >= 0)
            {
                core.Add(d0);
                core.Add(d1);
            }
            else
            {
                foreach (int d in threadCands)
                {
                    core.Add(d);
                }
            }

            for (int k = 0; k < n; k++)
            {
                if (core.Contains(k) || geometries[k].Type != "line" || geometries[k].LineStyle == "center")
                {
                    continue;
                }

                bool parallelWall = ParallelLineDistance(
                    geometries[k], geometries[solidA], Math.Max(geometries[k].Length, geometries[solidA].Length)).HasValue;
                if (parallelWall)
                {
                    continue;
                }

                int hits = core.Count(c => EndpointsTouch(geometries[k], geometries[c], eps));
                bool touchesVee = EndpointsTouch(geometries[k], geometries[va], eps)
                    || EndpointsTouch(geometries[k], geometries[vb], eps);
                // 两端封口：底孔封口常连 V+两墙（hits>=2）；螺纹开口横线往往只接到一条虚线
                // （另一条没选上），必须 hits>=1 且与墙垂直才收进来。
                bool perpWall = LinesArePerpendicular(geometries[k], geometries[solidA]);
                if (hits >= 2 || (hits >= 1 && perpWall && !touchesVee))
                {
                    core.Add(k);
                }
            }

            return core.ToList();
        }

        return null;
    }

    private static List<int> LinesAtPoint(Point3d p, List<GeometryRecord> geometries, double eps, params int[] except)
    {
        var skip = new HashSet<int>(except);
        var found = new List<int>();
        for (int i = 0; i < geometries.Count; i++)
        {
            if (skip.Contains(i) || geometries[i].Type != "line")
            {
                continue;
            }

            if (GeometryPointDistance(p, geometries[i]) <= eps)
            {
                found.Add(i);
            }
        }

        return found;
    }

    private delegate void DerivedAdd(
        string kind,
        double measurement,
        IReadOnlyList<int> indices,
        List<Point3d> defPoints,
        Point3d? dimLinePoint,
        double? dimRotation,
        string? textOverride);

    private static void DeriveTapHoleAnnotations(
        List<GeometryRecord> geometries,
        List<int> core,
        DerivedAdd add)
    {
        double eps = ComputeEndpointTolerance(core.Select(i => geometries[i]).ToList());
        int va = -1;
        int vb = -1;
        Point3d apex = default;
        foreach (int i in core)
        {
            if (geometries[i].Type != "line")
            {
                continue;
            }

            foreach (int j in core)
            {
                if (j <= i || geometries[j].Type != "line")
                {
                    continue;
                }

                Point3d? shared = FindSharedEndpoint(geometries[i], geometries[j], eps);
                if (!shared.HasValue)
                {
                    continue;
                }

                Point3d pi = OtherEndpoint(geometries[i], shared.Value);
                Point3d pj = OtherEndpoint(geometries[j], shared.Value);
                double l1 = geometries[i].Length;
                double l2 = geometries[j].Length;
                if (l1 < 1e-9 || l2 < 1e-9)
                {
                    continue;
                }

                double d1x = pi.X - shared.Value.X;
                double d1y = pi.Y - shared.Value.Y;
                double d2x = pj.X - shared.Value.X;
                double d2y = pj.Y - shared.Value.Y;
                double cos = (d1x * d2x + d1y * d2y) / (l1 * l2);
                cos = Math.Max(-1.0, Math.Min(1.0, cos));
                double deg = Math.Acos(cos) * 180.0 / Math.PI;
                if (deg < 100.0 || deg > 140.0)
                {
                    continue;
                }

                va = i;
                vb = j;
                apex = shared.Value;
                break;
            }

            if (va >= 0)
            {
                break;
            }
        }

        bool TouchesVee(int idx)
        {
            if (va < 0)
            {
                return false;
            }

            return FindSharedEndpoint(geometries[idx], geometries[va], eps).HasValue
                || FindSharedEndpoint(geometries[idx], geometries[vb], eps).HasValue;
        }

        var wallPairs = new List<(int A, int B, double Dist, double Len)>();
        var threadPairs = new List<(int A, int B, double Dist, double Len)>();
        for (int pi = 0; pi < core.Count; pi++)
        {
            for (int pj = pi + 1; pj < core.Count; pj++)
            {
                int ia = core[pi];
                int ib = core[pj];
                if (geometries[ia].Type != "line" || geometries[ib].Type != "line")
                {
                    continue;
                }

                if (ia == va || ia == vb || ib == va || ib == vb)
                {
                    continue;
                }

                if (Math.Abs(geometries[ia].Length - geometries[ib].Length) > Math.Max(0.2, geometries[ia].Length * 0.08))
                {
                    continue;
                }

                double? dist = ParallelLineDistance(
                    geometries[ia], geometries[ib],
                    Math.Max(geometries[ia].Length, geometries[ib].Length));
                if (!dist.HasValue || dist.Value < 1e-6)
                {
                    continue;
                }

                bool touches = TouchesVee(ia) || TouchesVee(ib);
                if (touches)
                {
                    wallPairs.Add((ia, ib, dist.Value, geometries[ia].Length));
                }
                else
                {
                    threadPairs.Add((ia, ib, dist.Value, geometries[ia].Length));
                }
            }
        }

        (int A, int B, double Dist, double Len)? wallPair = wallPairs
            .OrderByDescending(p => p.Len)
            .Select(p => ((int A, int B, double Dist, double Len)?)p)
            .FirstOrDefault();
        (int A, int B, double Dist, double Len)? threadPair = threadPairs
            .OrderByDescending(p => p.Dist)
            .Select(p => ((int A, int B, double Dist, double Len)?)p)
            .FirstOrDefault();

        var threadLines = new List<int>();
        if (threadPair.HasValue)
        {
            threadLines.Add(threadPair.Value.A);
            threadLines.Add(threadPair.Value.B);
        }
        else if (wallPair.HasValue)
        {
            int wa = wallPair.Value.A;
            foreach (int idx in core)
            {
                if (idx == va || idx == vb || idx == wa || idx == wallPair.Value.B)
                {
                    continue;
                }

                if (geometries[idx].Type != "line" || TouchesVee(idx))
                {
                    continue;
                }

                double? gap = ParallelLineDistance(
                    geometries[idx], geometries[wa],
                    Math.Max(geometries[idx].Length, geometries[wa].Length));
                if (gap.HasValue)
                {
                    threadLines.Add(idx);
                }
            }
        }

        int? openBar = null;
        if (wallPair.HasValue)
        {
            double bestBar = -1;
            foreach (int idx in core)
            {
                if (idx == va || idx == vb || geometries[idx].Type != "line" || TouchesVee(idx))
                {
                    continue;
                }

                if (!LinesArePerpendicular(geometries[idx], geometries[wallPair.Value.A]))
                {
                    continue;
                }

                if (geometries[idx].Length > bestBar)
                {
                    bestBar = geometries[idx].Length;
                    openBar = idx;
                }
            }
        }

        double major;
        double depth;
        var majorIds = new List<int>();
        var majorPts = new List<Point3d>();
        int depthId;
        if (threadPair.HasValue)
        {
            major = threadPair.Value.Dist;
            depth = threadPair.Value.Len;
            majorIds.Add(threadPair.Value.A);
            majorIds.Add(threadPair.Value.B);
            GeometryRecord ta = geometries[threadPair.Value.A];
            GeometryRecord tb = geometries[threadPair.Value.B];
            majorPts.Add(FartherEndpoint(ta, apex));
            majorPts.Add(FartherEndpoint(tb, apex));
            depthId = threadPair.Value.A;
        }
        else if (openBar.HasValue && threadLines.Count > 0)
        {
            GeometryRecord bar = geometries[openBar.Value];
            major = bar.Length;
            depth = threadLines.Max(i => geometries[i].Length);
            depthId = threadLines.OrderByDescending(i => geometries[i].Length).First();
            majorIds.Add(openBar.Value);
            majorPts.Add(bar.Start);
            majorPts.Add(bar.End);
        }
        else if (wallPair.HasValue && threadLines.Count > 0)
        {
            int wa = wallPair.Value.A;
            int wb = wallPair.Value.B;
            int th = threadLines.OrderByDescending(i => geometries[i].Length).First();
            double? dA = ParallelLineDistance(geometries[th], geometries[wa], geometries[th].Length);
            double? dB = ParallelLineDistance(geometries[th], geometries[wb], geometries[th].Length);
            if (!dA.HasValue || !dB.HasValue)
            {
                CadLog.Trace("[ReadGeometry] tap-hole: cannot infer major from single thread offset");
                return;
            }

            double offset = Math.Min(dA.Value, dB.Value);
            major = wallPair.Value.Dist + 2.0 * offset;
            depth = geometries[th].Length;
            depthId = th;
            GeometryRecord thread = geometries[th];
            Point3d far = FartherEndpoint(thread, apex);
            Point3d projA = ProjectPointOnSegment(far, geometries[wa].Start, geometries[wa].End);
            Point3d projB = ProjectPointOnSegment(far, geometries[wb].Start, geometries[wb].End);
            var mid = new Point3d((projA.X + projB.X) / 2.0, (projA.Y + projB.Y) / 2.0, 0.0);
            var other = new Point3d(2.0 * mid.X - far.X, 2.0 * mid.Y - far.Y, 0.0);
            majorIds.Add(th);
            majorPts.Add(far);
            majorPts.Add(other);
        }
        else
        {
            CadLog.Trace("[ReadGeometry] tap-hole: missing thread dashes (will not label tap-drill walls as thread) " +
                $"walls={wallPairs.Count} threadPairs={threadPairs.Count} threadLines={threadLines.Count} openBar={(openBar.HasValue ? geometries[openBar.Value].Json["id"] : "none")}");
            return;
        }

        CadLog.Trace($"[ReadGeometry] tap-hole chosen major={major:0.###} depth={depth:0.###} " +
            $"ids=[{string.Join(",", majorIds.Select(i => geometries[i].Json["id"]))}] " +
            $"depthId={geometries[depthId].Json["id"]} openBar={(openBar.HasValue ? geometries[openBar.Value].Json["id"] : "none")} " +
            $"threadPair={(threadPair.HasValue ? "yes" : "no")} wallPair={(wallPair.HasValue ? "yes" : "no")}");

        var majorMid = new Point3d((majorPts[0].X + majorPts[1].X) / 2.0, (majorPts[0].Y + majorPts[1].Y) / 2.0, 0.0);
        double push = Math.Max(2.5, major * 0.35);
        double ox = 0.0;
        double oy = 0.0;
        if (va >= 0)
        {
            double vx = majorMid.X - apex.X;
            double vy = majorMid.Y - apex.Y;
            double vl = Math.Sqrt(vx * vx + vy * vy);
            if (vl > 1e-9)
            {
                ox = vx / vl * push;
                oy = vy / vl * push;
            }
        }
        else
        {
            double mx = majorPts[1].X - majorPts[0].X;
            double my = majorPts[1].Y - majorPts[0].Y;
            double ml = Math.Sqrt(mx * mx + my * my);
            if (ml > 1e-9)
            {
                ox = -my / ml * push;
                oy = mx / ml * push;
            }
        }

        var dlp = new Point3d(majorMid.X + ox, majorMid.Y + oy, 0.0);
        double ang = Math.Atan2(majorPts[1].Y - majorPts[0].Y, majorPts[1].X - majorPts[0].X);
        add("thread", major, majorIds, majorPts, dlp, ang, FormatThreadMajorText(major));

        GeometryRecord depthLine = geometries[depthId];
        double len = depthLine.Length;
        double ldx = depthLine.End.X - depthLine.Start.X;
        double ldy = depthLine.End.Y - depthLine.Start.Y;
        double lang = Math.Atan2(ldy, ldx);
        double off = Math.Max(2.0, len * 0.25);
        var depthDlp = new Point3d(
            (depthLine.Start.X + depthLine.End.X) / 2.0 + (ldy / len) * off,
            (depthLine.Start.Y + depthLine.End.Y) / 2.0 + (-ldx / len) * off,
            0.0);
        add("threadDepth", len, new[] { depthId }, new List<Point3d> { depthLine.Start, depthLine.End }, depthDlp, lang, FormatDerived(len));
    }

    private static string FormatThreadMajorText(double diameter)
    {
        double rounded = Math.Round(diameter);
        if (rounded >= 1.0 && rounded <= 64.0 && Math.Abs(diameter - rounded) <= 0.15)
        {
            return "M" + rounded.ToString("0", CultureInfo.InvariantCulture);
        }

        return FormatDerived(diameter);
    }

    private static bool LinesArePerpendicular(GeometryRecord a, GeometryRecord b)
    {
        if (!TryLineDirection(a, out double ax, out double ay) || !TryLineDirection(b, out double bx, out double by))
        {
            return false;
        }

        return Math.Abs(ax * bx + ay * by) < 0.15;
    }

    private static Point3d FartherEndpoint(GeometryRecord g, Point3d from)
    {
        return Distance3(g.Start, from) >= Distance3(g.End, from) ? g.Start : g.End;
    }

    /// <summary>
    /// 读取尺寸记录。部分尺寸实体（如关联标注）在求值完成前访问 Measurement
    /// 可能抛出 eNotOpenForWrite —— 升级为写模式重试一次，读取后降级。
    /// 同时读取公差（样式 DIMTOL/DIMLIM/DIMTP/DIMTM + 单尺寸覆盖 + 覆盖文字解析）。
    /// </summary>
    private static void ReadDimensionRecord(
        Transaction tr,
        Dimension dimension,
        string handle,
        List<AnnotationRecord> annotations,
        List<string> skipped)
    {
        double measurement;
        string text;
        var tol = new DimensionToleranceInfo();
        var defPoints = new List<Point3d>();
        Point3d? dimLinePoint = null;
        double? dimRotation = null;
        try
        {
            measurement = dimension.Measurement;
            text = dimension.DimensionText?.Trim() ?? string.Empty;
            ReadDimensionTolerance(tr, dimension, tol);
            ExtractDimensionDefPoints(dimension, defPoints, out dimLinePoint, out dimRotation);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
            when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NotOpenForWrite)
        {
            try
            {
                dimension.UpgradeOpen();
                measurement = dimension.Measurement;
                text = dimension.DimensionText?.Trim() ?? string.Empty;
                ReadDimensionTolerance(tr, dimension, tol);
                ExtractDimensionDefPoints(dimension, defPoints, out dimLinePoint, out dimRotation);
                dimension.DowngradeOpen();
            }
            catch (Exception ex2)
            {
                skipped.Add($"#{handle} 尺寸读取失败: {ex2.Message}");
                return;
            }
        }

        string toleranceText = FormatToleranceText(tol.HasTolerance, tol.UpperLimit, tol.LowerLimit, text);
        annotations.Add(new AnnotationRecord
        {
            Id = handle,
            Measurement = measurement,
            Text = string.IsNullOrEmpty(text)
                ? measurement.ToString("0.######", CultureInfo.InvariantCulture)
                : text,
            HasTolerance = tol.HasTolerance || toleranceText.Length > 0,
            UpperLimit = tol.UpperLimit,
            LowerLimit = tol.LowerLimit,
            ToleranceText = toleranceText,
            StyleName = tol.StyleName,
            DimTolFlags = tol.StyleFlags,
            ComTolFlags = tol.ComFlags,
            TextOverride = text,
            EntityType = dimension.GetType().Name,
            MeasurementKind = dimension.GetType().Name switch
            {
                "ArcDimension" => "arcLength",
                "DiametricDimension" => "diameter",
                "RadialDimension" => "radius",
                _ => "",
            },
            DefPoints = defPoints,
            DimLinePoint = dimLinePoint,
            DimRotation = dimRotation,
        });
    }

    /// <summary>
    /// 提取尺寸定义点（AutoCAD 捕捉点）用于精确配对与可视化：
    /// 对齐/线性尺寸取两条尺寸界线原点（XLine1/XLine2）与尺寸线位置点（DimLinePoint）；
    /// 直径标注取直径线两端（ChordPoint/FarChordPoint，都在圆上）与尺寸线位置点；
    /// 半径标注取圆心与弧上点（Center/ChordPoint）。
    /// 圆象限点捕捉的那一端恰好落在圆上，直线↔圆象限点距离标注由此可配对；
    /// DimLinePoint 供前端把尺寸线画在 AutoCAD 实际位置。
    /// 关联标注的定义点访问可能抛 eNotOpenForWrite，由调用方升级写模式重试；
    /// 其余异常在此吞掉（定义点仅为配对/可视化增强，失败不影响主流程）。
    /// </summary>
    private static void ExtractDimensionDefPoints(
        Dimension dimension,
        List<Point3d> points,
        out Point3d? dimLinePoint,
        out double? rotation)
    {
        dimLinePoint = null;
        rotation = null;
        try
        {
            switch (dimension)
            {
                case AlignedDimension aligned:
                    points.Add(aligned.XLine1Point);
                    points.Add(aligned.XLine2Point);
                    dimLinePoint = aligned.DimLinePoint;
                    break;
                case RotatedDimension linear:
                    points.Add(linear.XLine1Point);
                    points.Add(linear.XLine2Point);
                    dimLinePoint = linear.DimLinePoint;
                    rotation = linear.Rotation;
                    break;
                case DiametricDimension diametric:
                    points.Add(diametric.ChordPoint);
                    points.Add(diametric.FarChordPoint);
                    break;
                case RadialDimension radial:
                    points.Add(radial.Center);
                    points.Add(radial.ChordPoint);
                    break;
            }
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
            when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NotOpenForWrite)
        {
            throw;
        }
        catch
        {
            // 其他异常忽略：定义点仅用于配对/可视化增强
        }
    }

    /// <summary>尺寸公差读取结果 + 诊断字段（样式名 / 样式标志 / COM 标志）。</summary>
    private sealed class DimensionToleranceInfo
    {
        public bool HasTolerance;
        public double UpperLimit;
        public double LowerLimit;
        public string StyleName = "";
        public string StyleFlags = "";
        public string ComFlags = "";
    }

    /// <summary>
    /// 读取尺寸公差（有效值）：
    ///  ① 优先 COM（dimension.AcadObject 的 ToleranceDisplay / ToleranceUpperLimit /
    ///     ToleranceLowerLimit），与属性面板一致，天然包含"单尺寸覆盖标注样式"产生的
    ///     匿名样式覆盖（ToleranceDisplay 为 acTolSymmetrical=1 / Deviation=2 / Limits=3）；
    ///  ② 回退：实体引用样式的 DIMTOL / DIMLIM / DIMTP / DIMTM。单尺寸覆盖时实体直接引用
    ///     匿名样式，同样能读到覆盖值；DIMLIM（极限标注）此前未识别，一并纳入。
    /// </summary>
    private static void ReadDimensionTolerance(
        Transaction tr,
        Dimension dimension,
        DimensionToleranceInfo info)
    {
        bool styleTol = false;
        bool styleLim = false;
        double styleTp = 0.0;
        double styleTm = 0.0;
        try
        {
            if (dimension.DimensionStyle.IsValid)
            {
                var style = tr.GetObject(dimension.DimensionStyle, OpenMode.ForRead) as DimStyleTableRecord;
                if (style != null)
                {
                    info.StyleName = style.Name ?? "";
                    styleTol = style.Dimtol;
                    styleLim = style.Dimlim;
                    styleTp = style.Dimtp;
                    styleTm = style.Dimtm;
                    info.StyleFlags =
                        $"tol={(styleTol ? 1 : 0)} lim={(styleLim ? 1 : 0)} "
                        + $"tp={styleTp.ToString("0.####", CultureInfo.InvariantCulture)} "
                        + $"tm={styleTm.ToString("0.####", CultureInfo.InvariantCulture)}";
                }
            }
        }
        catch
        {
            // 样式读取失败时仅丢失样式途径，不中断尺寸读取
        }

        int comDisplay = 0;
        double comUpper = 0.0;
        double comLower = 0.0;
        if (TryReadComTolerance(dimension, out comDisplay, out comUpper, out comLower))
        {
            info.ComFlags =
                $"display={comDisplay} "
                + $"upper={comUpper.ToString("0.####", CultureInfo.InvariantCulture)} "
                + $"lower={comLower.ToString("0.####", CultureInfo.InvariantCulture)}";
        }
        else
        {
            info.ComFlags = "unavailable";
        }

        // acTolNone=0 / Symmetrical=1 / Deviation=2 / Limits=3 / Basic=4
        bool comHas = comDisplay is 1 or 2 or 3;
        bool styleHas = styleTol || styleLim;
        info.HasTolerance = comHas || styleHas;
        if (comHas)
        {
            info.UpperLimit = comUpper;
            info.LowerLimit = comLower;
        }
        else if (styleHas)
        {
            info.UpperLimit = styleTp;
            info.LowerLimit = styleTm;
        }

        // 规范化：上偏差 ≥ 下偏差（兼容 COM / DIMTP-DIMTM 正负约定差异），与显示文本一致
        if (info.HasTolerance && info.LowerLimit > info.UpperLimit)
        {
            (info.UpperLimit, info.LowerLimit) = (info.LowerLimit, info.UpperLimit);
        }
    }

    /// <summary>经 COM 读取尺寸有效公差（含单尺寸覆盖）；失败返回 false。</summary>
    private static bool TryReadComTolerance(
        Dimension dimension,
        out int display,
        out double upper,
        out double lower)
    {
        display = 0;
        upper = 0.0;
        lower = 0.0;
        try
        {
            object? com = dimension.AcadObject;
            if (com == null)
            {
                return false;
            }

            Type t = com.GetType();
            object? d = t.InvokeMember(
                "ToleranceDisplay",
                BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.Public,
                null, com, null);
            if (d == null)
            {
                return false;
            }

            object? u = t.InvokeMember(
                "ToleranceUpperLimit",
                BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.Public,
                null, com, null);
            object? l = t.InvokeMember(
                "ToleranceLowerLimit",
                BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.Public,
                null, com, null);
            display = Convert.ToInt32(d, CultureInfo.InvariantCulture);
            upper = u != null ? Convert.ToDouble(u, CultureInfo.InvariantCulture) : 0.0;
            lower = l != null ? Convert.ToDouble(l, CultureInfo.InvariantCulture) : 0.0;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 生成公差显示文本：优先用有效公差值（对称 → ±x，否则 +上/-下）。
    /// 上/下偏差对按"较大者在上、较小者在下"规范化，兼容 COM 与 DIMTP/DIMTM 的
    /// 正负约定差异（实测 COM 可能返回 upper=-0.03、lower=+0.05，等价于 +0.05/-0.03）。
    /// 无有效公差时尝试从覆盖文字里解析（如 "100±0.05"、"100+0.1^-0.2"、"100+0.1/-0.2"）。
    /// </summary>
    private static string FormatToleranceText(
        bool hasTolerance,
        double upperLimit,
        double lowerLimit,
        string dimensionText)
    {
        if (hasTolerance)
        {
            double up = upperLimit;
            double down = lowerLimit;
            if (down > up)
            {
                (up, down) = (down, up);
            }

            if (Math.Abs(up + down) <= 1e-12 && Math.Abs(up) > 1e-15)
            {
                return "±" + FormatToleranceValue(Math.Abs(up));
            }

            return FormatToleranceValue(up, true)
                + "/" + FormatToleranceValue(down, true);
        }

        return TryExtractToleranceFromText(dimensionText, out string extracted)
            ? extracted
            : string.Empty;
    }

    private static string FormatToleranceValue(double value, bool withSign = false)
    {
        string body = Math.Abs(value).ToString("0.######", CultureInfo.InvariantCulture);
        if (!withSign)
        {
            return body;
        }

        return value < 0 ? "-" + body : "+" + body;
    }

    /// <summary>从尺寸文字覆盖里解析公差写法：±x、+上/-下、+上^-下、+/-x、
    /// AutoCAD 控制码 %%p（±）、MTEXT 堆叠 {\S+0.1^-0.05;} / {\S+0.1/-0.05;}（可被 {\H…;} 包裹）。</summary>
    private static bool TryExtractToleranceFromText(string text, out string toleranceText)
    {
        toleranceText = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = text.Replace("%%p", "±").Replace("%%P", "±");

        // MTEXT 堆叠：{\S+0.1^-0.05;}（AutoCAD 多行文字堆叠的公差写法）
        Match stacked = Regex.Match(normalized, @"\{\\S([^;{}]*)\}");
        if (stacked.Success)
        {
            string body = stacked.Groups[1].Value.Trim();
            Match parts = Regex.Match(
                body,
                @"^\s*([+\-＋－]?[0-9]+(?:\.[0-9]+)?)\s*(?:\^|/)\s*([+\-＋－]?[0-9]+(?:\.[0-9]+)?)\s*$");
            if (parts.Success)
            {
                toleranceText = NormalizeSign(parts.Groups[1].Value)
                    + "/" + NormalizeSign(parts.Groups[2].Value);
                return true;
            }
        }

        Match match = Regex.Match(normalized, @"[±＋]([0-9]+(?:\.[0-9]+)?)");
        if (match.Success)
        {
            toleranceText = "±" + match.Groups[1].Value;
            return true;
        }

        match = Regex.Match(
            normalized,
            @"([+\-＋－][0-9]+(?:\.[0-9]+)?)(?:\^|/)([+\-＋－][0-9]+(?:\.[0-9]+)?)");
        if (match.Success)
        {
            toleranceText = NormalizeSign(match.Groups[1].Value)
                + "/" + NormalizeSign(match.Groups[2].Value);
            return true;
        }

        match = Regex.Match(normalized, @"[+\-＋－]/[+\-＋－]?[0-9]+(?:\.[0-9]+)?");
        if (match.Success)
        {
            toleranceText = match.Value;
            return true;
        }

        return false;
    }

    private static string NormalizeSign(string value)
    {
        return value.Replace('＋', '+').Replace('－', '-');
    }

    // ---------- 拓扑图案 + 标注关联 ----------

    private sealed class PatternNodeInfo
    {
        public int SourceIndex { get; init; }
        public string Id { get; init; } = "";
        public string Type { get; init; } = "";
        public double Length { get; init; }
        public int Degree { get; init; }
        public string WlColor { get; init; } = "";
        public string LineStyle { get; init; } = "continuous";
    }

    private sealed class PatternEdgeInfo
    {
        public int A { get; init; }
        public int B { get; init; }
        public int AEnd { get; init; } = -1;
        public int BEnd { get; init; } = -1;
        public string Relation { get; init; } = "coincident";
    }

    private sealed class PatternTopologyResult
    {
        public string Signature { get; set; } = "";
        public double Eps { get; init; }
        public List<PatternNodeInfo> Nodes { get; } = new();
        public List<HashSet<int>> Adjacency { get; } = new();
        public List<PatternEdgeInfo> Edges { get; } = new();
    }

    private static JArray BuildPatternNodesJson(PatternTopologyResult topology)
    {
        var arr = new JArray();
        foreach (PatternNodeInfo node in topology.Nodes)
        {
            arr.Add(new JObject
            {
                ["id"] = node.Id,
                ["type"] = node.Type,
                ["length"] = node.Length,
                ["degree"] = node.Degree,
                ["wlColor"] = node.WlColor,
                ["lineStyle"] = node.LineStyle,
            });
        }

        return arr;
    }

    private static JArray BuildPatternEdgesJson(PatternTopologyResult topology)
    {
        var arr = new JArray();
        foreach (PatternEdgeInfo edge in topology.Edges)
        {
            PatternNodeInfo a = topology.Nodes.First(node => node.SourceIndex == edge.A);
            PatternNodeInfo b = topology.Nodes.First(node => node.SourceIndex == edge.B);
            arr.Add(new JObject
            {
                ["a"] = a.Id,
                ["b"] = b.Id,
                ["aEnd"] = edge.AEnd,
                ["bEnd"] = edge.BEnd,
                ["relation"] = edge.Relation,
            });
        }
        return arr;
    }

    /// <summary>
    /// 由选中几何构建拓扑图案：端点邻接图 + WL 颜色细化（3 轮），
    /// 输出与尺度/旋转/平移无关的结构签名。
    /// </summary>
    private static PatternTopologyResult BuildPatternTopology(List<GeometryRecord> geometries)
    {
        var result = new PatternTopologyResult
        {
            Eps = ComputeEndpointTolerance(geometries),
        };

        int n = geometries.Count;
        for (int i = 0; i < n; i++)
        {
            result.Adjacency.Add(new HashSet<int>());
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                bool touches = EndpointsTouch(geometries[i], geometries[j], result.Eps);
                string? relation = touches ? "coincident" : GeometryRelation(geometries[i], geometries[j], result.Eps);
                if (relation != null)
                {
                    if (touches)
                    {
                        result.Adjacency[i].Add(j);
                        result.Adjacency[j].Add(i);
                    }
                    int aEnd = touches ? EndpointIndexAtConnection(geometries[i], geometries[j], result.Eps) : -1;
                    int bEnd = touches ? EndpointIndexAtConnection(geometries[j], geometries[i], result.Eps) : -1;
                    result.Edges.Add(new PatternEdgeInfo { A = i, B = j, AEnd = aEnd, BEnd = bEnd, Relation = relation });
                }
            }
        }

        // WL 颜色细化：初始色 = 类型（line/arc/circle），每轮按自身+邻接色多重集重新着色
        var colors = new string[n];
        for (int i = 0; i < n; i++)
        {
            colors[i] = geometries[i].Type switch
            {
                "arc" => "A",
                "circle" => "C",
                _ => geometries[i].LineStyle switch
                {
                    "dashed" => "D",
                    "center" => "K",
                    _ => "L",
                },
            };
        }

        for (int iter = 0; iter < 3; iter++)
        {
            var next = new string[n];
            for (int i = 0; i < n; i++)
            {
                var neighborColors = new List<string>(result.Adjacency[i].Count);
                foreach (int j in result.Adjacency[i])
                {
                    neighborColors.Add(colors[j]);
                }

                neighborColors.Sort(StringComparer.Ordinal);
                string key = "S:" + colors[i] + "|" + string.Join(",", neighborColors);
                next[i] = "W" + iter + ":" + StableHashHex(key);
            }

            colors = next;
        }

        for (int i = 0; i < n; i++)
        {
            result.Nodes.Add(new PatternNodeInfo
            {
                SourceIndex = i,
                Id = geometries[i].Json["id"]?.ToString() ?? "",
                Type = geometries[i].Type,
                Length = geometries[i].Length,
                Degree = result.Adjacency[i].Count,
                WlColor = colors[i],
                LineStyle = geometries[i].LineStyle,
            });
        }

        // 规范序：颜色 → 度 → 类型 → 长度（长度仅作确定性排序，不进入签名）
        result.Nodes.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.WlColor, b.WlColor);
            if (c != 0)
            {
                return c;
            }

            c = a.Degree.CompareTo(b.Degree);
            if (c != 0)
            {
                return c;
            }

            c = string.CompareOrdinal(a.Type, b.Type);
            if (c != 0)
            {
                return c;
            }

            return a.Length.CompareTo(b.Length);
        });

        // 结构签名 = 节点多重集 + 连接边多重集（含连接端点角色）。
        // 坐标、长度和绝对方向均不进入签名，因此整体旋转不会改变签名。
        var encodings = new List<string>(result.Nodes.Count);
        foreach (PatternNodeInfo node in result.Nodes)
        {
            encodings.Add(node.Type.Substring(0, 1) + node.WlColor + ":" + node.Degree);
        }

        encodings.Sort(StringComparer.Ordinal);
        var edgeEncodings = new List<string>(result.Edges.Count);
        foreach (PatternEdgeInfo edge in result.Edges)
        {
            PatternNodeInfo a = result.Nodes.First(node => node.SourceIndex == edge.A);
            PatternNodeInfo b = result.Nodes.First(node => node.SourceIndex == edge.B);
            string left = $"{a.Type.Substring(0, 1)}{a.WlColor}:{a.Degree}:{edge.AEnd}";
            string right = $"{b.Type.Substring(0, 1)}{b.WlColor}:{b.Degree}:{edge.BEnd}";
            edgeEncodings.Add(string.CompareOrdinal(left, right) <= 0
                ? $"{edge.Relation}:{left}>{right}"
                : $"{edge.Relation}:{right}>{left}");
        }
        edgeEncodings.Sort(StringComparer.Ordinal);
        result.Signature = "n" + n + "|" + string.Join("|", encodings)
            + "|e" + result.Edges.Count + (edgeEncodings.Count > 0 ? "|" + string.Join("|", edgeEncodings) : "");
        return result;
    }

    private static int EndpointIndexAtConnection(GeometryRecord a, GeometryRecord b, double eps)
    {
        double start = GeometryPointDistance(a.Start, b);
        double end = GeometryPointDistance(a.End, b);
        return start <= end && start <= eps ? 0 : 1;
    }

    private static string? GeometryRelation(GeometryRecord a, GeometryRecord b, double eps)
    {
        if (a.Type != "line" || b.Type != "line") return null;
        double? distance = ParallelLineDistance(a, b, Math.Max(a.Length, b.Length));
        if (!distance.HasValue) return null;
        return distance.Value <= eps ? "collinear" : "parallel";
    }

    private static double ComputeMaxCoordinate(List<GeometryRecord> geometries)
    {
        double maxCoord = 1.0;
        foreach (GeometryRecord g in geometries)
        {
            if (g.Type == "circle")
            {
                // 整圆：计入中心 ± 半径（Start/End 均为中心）
                maxCoord = Math.Max(maxCoord, Math.Max(Math.Abs(g.Start.X), Math.Abs(g.Start.Y)) + g.Radius);
                continue;
            }

            maxCoord = Math.Max(maxCoord, Math.Max(Math.Abs(g.Start.X), Math.Abs(g.Start.Y)));
            maxCoord = Math.Max(maxCoord, Math.Max(Math.Abs(g.End.X), Math.Abs(g.End.Y)));
        }

        return maxCoord;
    }

    private static double ComputeEndpointTolerance(List<GeometryRecord> geometries)
    {
        return Math.Max(1e-3, ComputeMaxCoordinate(geometries) * 1e-6);
    }

    private static bool EndpointsTouch(GeometryRecord a, GeometryRecord b, double eps)
    {
        return Distance3(a.Start, b.Start) <= eps
            || Distance3(a.Start, b.End) <= eps
            || Distance3(a.End, b.Start) <= eps
            || Distance3(a.End, b.End) <= eps;
    }

    private static double Distance3(Point3d a, Point3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// 计算一个标注对应的线条（0..n 个）：
    ///  ⑧ 定义点优先：尺寸界线原点（捕捉点）两端都落在图元上时直接采用
    ///  ① 单线条/圆弧/圆：长度、半径、直径、弧长
    ///  ② 链：端点路径的总长 / 首尾外形跨度 ≈ 测量值（允许跨过 ≤ bridgeTol 的间隙）
    ///  ③ 平行双线：两平行线段间距 ≈ 测量值（宽度/厚度标注）
    ///  ④ 平行边组：两侧各由多条共线线段组成的边，组间距 ≈ 测量值
    ///  ⑤ 端点跨度对：任意两条线段/圆弧的最远或最近端点距 ≈ 测量值（跨断口的总长标注）
    ///  ⑥ 共线组跨度：同一支撑线上多段线段整体跨度 ≈ 测量值
    /// 取偏差最小的候选（偏差相同时取段数少的）。
    /// </summary>
    private static List<string> AssociateGeometryForAnnotation(
        double measurement,
        List<GeometryRecord> geometries,
        double tol,
        double chainTol,
        double bridgeTol,
        double maxCoord,
        IReadOnlyList<Point3d> defPoints,
        double? dimRotation)
    {
        int n = geometries.Count;
        if (n == 0)
        {
            return new List<string>();
        }

        // ⑧ 定义点优先匹配：尺寸界线原点（AutoCAD 捕捉点）定位图元——
        //   阶段 1：求每个定义点的候选图元集合（原始距离，同距只偏好圆）；
        //          若某个图元出现在所有点的候选集中（长度/直径标注两端都在同一图元）→ 直接采用；
        //   阶段 2：逐点带方向偏好（拐角共享点选择与测量方向垂直的线），取去重集合
        //          （不同图元各含一端，如"直线↔圆象限点距离标注"）。
        if (defPoints.Count >= 2)
        {
            double ptTol = Math.Max(0.05, tol * 2.0);
            var candidateSets = new List<HashSet<int>>();
            bool anyEmpty = false;
            foreach (Point3d p in defPoints)
            {
                var set = new HashSet<int>();
                for (int i = 0; i < n; i++)
                {
                    if (GeometryPointDistance(p, geometries[i]) <= ptTol)
                    {
                        set.Add(i);
                    }
                }

                if (set.Count == 0)
                {
                    anyEmpty = true;
                }

                candidateSets.Add(set);
            }

            if (!anyEmpty)
            {
                for (int i = 0; i < n; i++)
                {
                    bool all = true;
                    foreach (HashSet<int> set in candidateSets)
                    {
                        if (!set.Contains(i))
                        {
                            all = false;
                            break;
                        }
                    }

                    if (all)
                    {
                        return new List<string> { geometries[i].Json["id"]?.ToString() ?? "" };
                    }
                }
            }

            var matched = new List<string>();
            var seen = new HashSet<int>();
            foreach (Point3d p in defPoints)
            {
                int idx = FindGeometryAtPoint(p, geometries, ptTol, dimRotation);
                if (idx >= 0 && seen.Add(idx))
                {
                    matched.Add(geometries[idx].Json["id"]?.ToString() ?? "");
                }
            }

            if (matched.Count >= 2)
            {
                return matched;
            }
        }

        int bestCount = int.MaxValue;
        double bestDelta = double.MaxValue;
        var bestIds = new List<int>();

        void Consider(int count, double delta, List<int> ids)
        {
            if (delta < bestDelta - 1e-12
                || (Math.Abs(delta - bestDelta) <= 1e-12 && count < bestCount))
            {
                bestDelta = delta;
                bestCount = count;
                bestIds = new List<int>(ids);
            }
        }

        // ① 单线条 / 圆弧 / 圆（圆按半径、直径、周长匹配）
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            double delta = Math.Abs(measurement - g.Length);
            if (delta <= tol)
            {
                Consider(1, delta, new List<int> { i });
            }

            if ((g.Type == "arc" || g.Type == "circle") && g.Radius > 0)
            {
                double dRad = Math.Abs(measurement - g.Radius);
                if (dRad <= tol)
                {
                    Consider(1, dRad, new List<int> { i });
                }

                double dDia = Math.Abs(measurement - 2.0 * g.Radius);
                if (dDia <= tol)
                {
                    Consider(1, dDia, new List<int> { i });
                }
            }
        }

        // ③ 平行双线
        if (n <= 400)
        {
            for (int i = 0; i < n; i++)
            {
                if (geometries[i].Type != "line")
                {
                    continue;
                }

                for (int j = i + 1; j < n; j++)
                {
                    if (geometries[j].Type != "line")
                    {
                        continue;
                    }

                    double? dist = ParallelLineDistance(
                        geometries[i], geometries[j],
                        Math.Max(geometries[i].Length, geometries[j].Length));
                    if (dist.HasValue)
                    {
                        double delta = Math.Abs(dist.Value - measurement);
                        if (delta <= tol)
                        {
                            Consider(2, delta, new List<int> { i, j });
                        }
                    }
                }
            }
        }

        // ⑦ 直线↔圆弧/圆最近距离（"直线到圆象限点/最近点距离标注"的兜底；
        // 尺寸定义点配对失败时也能命中）
        if (n <= 200)
        {
            for (int i = 0; i < n; i++)
            {
                if (geometries[i].Type != "line")
                {
                    continue;
                }

                for (int j = 0; j < n; j++)
                {
                    if (i == j)
                    {
                        continue;
                    }

                    GeometryRecord c = geometries[j];
                    if (c.Type != "arc" && c.Type != "circle")
                    {
                        continue;
                    }

                    double? dist = LineToArcDistance(geometries[i], c);
                    if (!dist.HasValue)
                    {
                        continue;
                    }

                    double delta = Math.Abs(dist.Value - measurement);
                    if (delta <= tol)
                    {
                        Consider(2, delta, new List<int> { i, j });
                    }
                }
            }
        }

        // ④ 平行边组 + ⑥ 共线组跨度
        List<CollinearGroup> groups = BuildCollinearGroups(geometries, maxCoord);
        if (groups.Count >= 2)
        {
            for (int a = 0; a < groups.Count; a++)
            {
                for (int b = a + 1; b < groups.Count; b++)
                {
                    CollinearGroup ga = groups[a];
                    CollinearGroup gb = groups[b];
                    double dot = ga.Ux * gb.Ux + ga.Uy * gb.Uy;
                    if (dot < 0.999999)
                    {
                        continue;
                    }

                    // 允许两侧沿投影方向错开不超过任一边自身跨度（阶梯形/断开的边也按间距关联）
                    double overlap = Math.Min(ga.MaxT, gb.MaxT) - Math.Max(ga.MinT, gb.MinT);
                    double spanA = ga.MaxT - ga.MinT;
                    double spanB = gb.MaxT - gb.MinT;
                    if (overlap < -Math.Max(spanA, spanB))
                    {
                        continue;
                    }

                    double dist = Math.Abs(ga.Offset - gb.Offset);
                    double delta = Math.Abs(dist - measurement);
                    if (delta <= tol)
                    {
                        var ids = new List<int>(ga.Indices);
                        ids.AddRange(gb.Indices);
                        Consider(ids.Count, delta, ids);
                    }
                }
            }
        }

        foreach (CollinearGroup group in groups)
        {
            if (group.Indices.Count < 2)
            {
                continue;
            }

            double span = group.MaxT - group.MinT;
            if (span <= 0)
            {
                continue;
            }

            double delta = Math.Abs(span - measurement);
            if (delta <= tol)
            {
                Consider(group.Indices.Count, delta, group.Indices);
            }
        }

        // ⑤ 端点跨度对：任意两条线段/圆弧的最远 / 最近端点距
        if (n <= 400)
        {
            for (int i = 0; i < n; i++)
            {
                GeometryRecord gi = geometries[i];
                for (int j = i + 1; j < n; j++)
                {
                    GeometryRecord gj = geometries[j];
                    double minD = double.MaxValue;
                    double maxD = 0.0;
                    foreach (Point3d pa in GetEndpoints(gi))
                    {
                        foreach (Point3d pb in GetEndpoints(gj))
                        {
                            double d = Distance3(pa, pb);
                            if (d < minD)
                            {
                                minD = d;
                            }

                            if (d > maxD)
                            {
                                maxD = d;
                            }
                        }
                    }

                    double dMin = Math.Abs(minD - measurement);
                    if (dMin <= tol)
                    {
                        Consider(2, dMin, new List<int> { i, j });
                    }

                    double dMax = Math.Abs(maxD - measurement);
                    if (dMax <= tol)
                    {
                        Consider(2, dMax, new List<int> { i, j });
                    }
                }
            }
        }

        // ② 链（最多 8 段；总长或首尾外形跨度 ≈ 测量值，允许跨过 ≤ bridgeTol 的间隙）。
        // 已有 1..2 段且偏差≈0 的匹配时，链不可能更优（链最少 2 段，偏差相同时取段数少者），跳过以省时。
        if (bestDelta > 1e-9 || bestCount > 2)
        {
            const int maxChain = 8;
            if (n <= 200)
            {
                int visits = 0;
                var visited = new bool[n];
                var path = new List<int>();

                void DfsChain(int node, double sum, Point3d firstEntry, Point3d currentExit)
                {
                    if (++visits > 30000)
                    {
                        return;
                    }

                    visited[node] = true;
                    path.Add(node);

                    if (path.Count >= 2)
                    {
                        double dSum = Math.Abs(sum - measurement);
                        if (dSum <= chainTol)
                        {
                            Consider(path.Count, dSum, path);
                        }

                        double span = Distance3(firstEntry, currentExit);
                        double dSpan = Math.Abs(span - measurement);
                        if (dSpan <= chainTol)
                        {
                            Consider(path.Count, dSpan, path);
                        }
                    }

                    if (path.Count < maxChain)
                    {
                        for (int next = 0; next < n; next++)
                        {
                            if (visited[next])
                            {
                                continue;
                            }

                            Point3d nextEntry = ClosestEndpoint(geometries[next], currentExit);
                            if (Distance3(nextEntry, currentExit) > bridgeTol)
                            {
                                continue;
                            }

                            Point3d nextExit = OtherEndpoint(geometries[next], nextEntry);
                            DfsChain(next, sum + geometries[next].Length, firstEntry, nextExit);
                        }
                    }

                    path.RemoveAt(path.Count - 1);
                    visited[node] = false;
                }

                for (int start = 0; start < n && visits < 30000; start++)
                {
                    GeometryRecord g0 = geometries[start];
                    DfsChain(start, g0.Length, g0.Start, g0.End);
                }
            }
        }

        var handles = new List<string>(bestIds.Count);
        foreach (int i in bestIds)
        {
            handles.Add(geometries[i].Json["id"]?.ToString() ?? "");
        }

        return handles;
    }

    /// <summary>
    /// 靠"自己的图像"：仅从选中几何自身推导候选尺寸（不读取已有尺寸对象）。
    /// 规则：
    ///   单线 → 长度（length）；圆弧 → 半径（radius）；整圆 → 直径（diameter）；
    ///   平行双线 → 间距（distance）；共线组 → 跨度（span）；
    ///   端点相连的线段对 → 夹角（angle，15°..165°）；
    ///   折线链（转向 &lt; 90° 的端点连通链，仅取两端都无法再延伸的最大链）→ 总长（sum）。
    /// 每个推导组带 Kind，应用时由前端按当前几何重算数值（记录只存拓扑+文字+公差）。
    /// </summary>
    private static List<AnnotationRecord> DeriveAnnotationsFromGeometry(
        List<GeometryRecord> geometries,
        double maxCoord,
        double tol)
    {
        var derived = new List<AnnotationRecord>();
        int n = geometries.Count;
        if (n == 0)
        {
            return derived;
        }

        double eps = ComputeEndpointTolerance(geometries);

        List<int>? tapCore = FindTapHoleCoreIndices(geometries, eps);
        if (tapCore != null && tapCore.Count >= 4)
        {
            CadLog.Trace($"[ReadGeometry] tap-hole core indices=[{string.Join(",", tapCore.Select(i => geometries[i].Json["id"]))}]");
            DeriveTapHoleAnnotations(geometries, tapCore, Add);
            return derived;
        }

        void Add(
            string kind,
            double measurement,
            IReadOnlyList<int> indices,
            List<Point3d> defPoints,
            Point3d? dimLinePoint,
            double? dimRotation,
            string? textOverride = null)
        {
            if (indices.Count == 0 || defPoints.Count < 2)
            {
                return;
            }

            var ids = indices.Select(i => geometries[i].Json["id"]?.ToString() ?? "").ToList();
            string text = !string.IsNullOrEmpty(textOverride)
                ? textOverride!
                : kind switch
                {
                    "radius" => "R" + FormatDerived(measurement),
                    "diameter" => "φ" + FormatDerived(measurement),
                    "thread" => FormatThreadMajorText(measurement),
                    "angle" => FormatDerived(measurement) + "°",
                    _ => FormatDerived(measurement),
                };
            var record = new AnnotationRecord
            {
                Id = "derived:" + kind + ":" + string.Join("+", ids),
                Text = text,
                Measurement = measurement,
                Kind = kind,
                EntityType = kind switch
                {
                    "radius" => "RadialDimension",
                    "diameter" => "DiametricDimension",
                    "angle" => "AngularDimension",
                    _ => "AlignedDimension",
                },
                DefPoints = defPoints,
                DimLinePoint = dimLinePoint,
                DimRotation = dimRotation,
            };
            record.GeometryIds.AddRange(ids);
            derived.Add(record);
        }

        // ① 单线长度
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            if (g.Type != "line" || g.Length < 1e-9 || g.LineStyle == "center")
            {
                continue;
            }

            double len = g.Length;
            double dx = g.End.X - g.Start.X;
            double dy = g.End.Y - g.Start.Y;
            double ang = Math.Atan2(dy, dx);
            // 尺寸线偏移侧：取顺时针法线（线段的对向侧），偏移取长度的 25%
            // （有界，前端显示会再拉回）。这样斜线由左下指向右上时，
            // 长度标注落在右下侧，而不是跑到左上侧。
            double off = Math.Max(2.0, len * 0.25);
            double nx = dy / len;
            double ny = -dx / len;
            var dlp = new Point3d(
                (g.Start.X + g.End.X) / 2.0 + nx * off,
                (g.Start.Y + g.End.Y) / 2.0 + ny * off,
                0.0);
            Add("length", len, new[] { i }, new List<Point3d> { g.Start, g.End }, dlp, ang);
        }

        // ② 圆弧半径 / 整圆直径
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            if (g.Radius <= 1e-9)
            {
                continue;
            }

            if (g.Type == "arc")
            {
                double sweep = g.EndAngle - g.StartAngle;
                while (sweep < 0.0)
                {
                    sweep += Math.PI * 2.0;
                }

                double mid = g.StartAngle + sweep / 2.0;
                var onArc = new Point3d(
                    g.Center.X + g.Radius * Math.Cos(mid),
                    g.Center.Y + g.Radius * Math.Sin(mid),
                    0.0);
                // 尺寸线点：半径线延伸出圆弧一小段（穿过圆弧的半径标注）
                var dlp = new Point3d(
                    g.Center.X + g.Radius * 1.35 * Math.Cos(mid),
                    g.Center.Y + g.Radius * 1.35 * Math.Sin(mid),
                    0.0);
                Add("radius", g.Radius, new[] { i }, new List<Point3d> { g.Center, onArc }, dlp, null);
            }
            else if (g.Type == "circle")
            {
                var p0 = new Point3d(g.Center.X + g.Radius, g.Center.Y, 0.0);
                var p1 = new Point3d(g.Center.X - g.Radius, g.Center.Y, 0.0);
                Add("diameter", 2.0 * g.Radius, new[] { i }, new List<Point3d> { p0, p1 }, g.Center, null);
            }
        }

        // ③ 平行双线间距：同一方向族里只取相邻对（攻牙剖视有多条平行线，全对会炸出一堆间距）
        if (n <= 400)
        {
            var lineIdx = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (geometries[i].Type == "line" && geometries[i].LineStyle != "center")
                {
                    lineIdx.Add(i);
                }
            }

            var usedPair = new HashSet<string>(StringComparer.Ordinal);
            foreach (int i in lineIdx)
            {
                if (!TryLineDirection(geometries[i], out double ux, out double uy))
                {
                    continue;
                }

                var family = new List<(int Index, double Offset)>();
                foreach (int j in lineIdx)
                {
                    if (!TryLineDirection(geometries[j], out double vx, out double vy))
                    {
                        continue;
                    }

                    if (Math.Abs(ux * vx + uy * vy) < 0.999)
                    {
                        continue;
                    }

                    double? dist = ParallelLineDistance(
                        geometries[i], geometries[j],
                        Math.Max(geometries[i].Length, geometries[j].Length));
                    if (!dist.HasValue && i != j)
                    {
                        continue;
                    }

                    double offset = (geometries[j].Start.X - geometries[i].Start.X) * (-uy)
                        + (geometries[j].Start.Y - geometries[i].Start.Y) * ux;
                    family.Add((j, offset));
                }

                family.Sort((a, b) => a.Offset.CompareTo(b.Offset));
                for (int k = 0; k + 1 < family.Count; k++)
                {
                    int ia = family[k].Index;
                    int ib = family[k + 1].Index;
                    if (ia == ib)
                    {
                        continue;
                    }

                    string key = ia < ib ? ia + "+" + ib : ib + "+" + ia;
                    if (!usedPair.Add(key))
                    {
                        continue;
                    }

                    GeometryRecord a = geometries[ia];
                    GeometryRecord b = geometries[ib];
                    double? dist = ParallelLineDistance(a, b, Math.Max(a.Length, b.Length));
                    if (!dist.HasValue || dist.Value < 1e-9)
                    {
                        continue;
                    }

                    var ma = new Point3d((a.Start.X + a.End.X) / 2.0, (a.Start.Y + a.End.Y) / 2.0, 0.0);
                    var mb = new Point3d((b.Start.X + b.End.X) / 2.0, (b.Start.Y + b.End.Y) / 2.0, 0.0);
                    Point3d pa = ProjectPointOnSegment(ma, b.Start, b.End);
                    Point3d pb = ProjectPointOnSegment(mb, a.Start, a.End);
                    var dlp = new Point3d((pa.X + pb.X) / 2.0, (pa.Y + pb.Y) / 2.0, 0.0);
                    double ang = Math.Atan2(a.End.Y - a.Start.Y, a.End.X - a.Start.X);
                    Add("distance", dist.Value, new[] { ia, ib }, new List<Point3d> { pb, pa }, dlp, ang);
                }
            }
        }

        // ④ 共线组跨度（同一支撑线上多段线段整体长度）
        List<CollinearGroup> collinearGroups = BuildCollinearGroups(geometries, maxCoord);
        foreach (CollinearGroup group in collinearGroups)
        {
            if (group.Indices.Count < 2)
            {
                continue;
            }

            double span = group.MaxT - group.MinT;
            if (span <= 1e-9)
            {
                continue;
            }

            double ux = group.Ux;
            double uy = group.Uy;
            double off = group.Offset;
            // 支撑线上 (t, offset) 反解 WCS：x = t*ux - off*uy；y = t*uy + off*ux
            var p0 = new Point3d(group.MinT * ux - off * uy, group.MinT * uy + off * ux, 0.0);
            var p1 = new Point3d(group.MaxT * ux - off * uy, group.MaxT * uy + off * ux, 0.0);
            var dlp = new Point3d((p0.X + p1.X) / 2.0, (p0.Y + p1.Y) / 2.0, 0.0);
            Add("span", span, group.Indices, new List<Point3d> { p0, p1 }, dlp, Math.Atan2(uy, ux));
        }

        // ⑤ 端点相连线段对夹角（15°..165°）
        if (n <= 400)
        {
            for (int i = 0; i < n; i++)
            {
                if (geometries[i].Type != "line" || geometries[i].LineStyle == "center")
                {
                    continue;
                }

                for (int j = i + 1; j < n; j++)
                {
                    if (geometries[j].Type != "line" || geometries[j].LineStyle == "center")
                    {
                        continue;
                    }

                    Point3d? shared = FindSharedEndpoint(geometries[i], geometries[j], eps);
                    if (!shared.HasValue)
                    {
                        continue;
                    }

                    Point3d pi = OtherEndpoint(geometries[i], shared.Value);
                    Point3d pj = OtherEndpoint(geometries[j], shared.Value);
                    double d1x = pi.X - shared.Value.X;
                    double d1y = pi.Y - shared.Value.Y;
                    double d2x = pj.X - shared.Value.X;
                    double d2y = pj.Y - shared.Value.Y;
                    double l1 = Math.Sqrt(d1x * d1x + d1y * d1y);
                    double l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
                    if (l1 < 1e-9 || l2 < 1e-9)
                    {
                        continue;
                    }

                    double cos = (d1x * d2x + d1y * d2y) / (l1 * l2);
                    cos = Math.Max(-1.0, Math.Min(1.0, cos));
                    double deg = Math.Acos(cos) * 180.0 / Math.PI;
                    if (deg < 15.0 || deg > 165.0)
                    {
                        continue;
                    }

                    // 定义点：顶点 + 两条射线上距顶点 0.5 处的点；尺寸线点取角平分方向
                    var ray1 = new Point3d(shared.Value.X + d1x * 0.5, shared.Value.Y + d1y * 0.5, 0.0);
                    var ray2 = new Point3d(shared.Value.X + d2x * 0.5, shared.Value.Y + d2y * 0.5, 0.0);
                    double midAng = (Math.Atan2(d1y, d1x) + Math.Atan2(d2y, d2x)) / 2.0;
                    var dlp = new Point3d(
                        shared.Value.X + 0.5 * Math.Cos(midAng),
                        shared.Value.Y + 0.5 * Math.Sin(midAng),
                        0.0);
                    Add("angle", deg, new[] { i, j }, new List<Point3d> { shared.Value, ray1, ray2 }, dlp, null);
                }
            }
        }

        // ⑥ 折线链总长（转向 < 90° 的端点连通链；至少 2 段、确有弯折、两端都无法延伸的最大链）
        if (n <= 200)
        {
            var seenChains = new HashSet<string>();
            for (int start = 0; start < n; start++)
            {
                GeometryRecord s0 = geometries[start];
                if (s0.Type != "line")
                {
                    continue;
                }

                foreach (Point3d firstTip in GetEndpoints(s0))
                {
                    var chain = new List<int> { start };
                    Point3d tail = OtherEndpoint(s0, firstTip);
                    double maxTurn = 0.0;
                    int guard = 0;
                    while (chain.Count < 6 && guard++ < 64)
                    {
                        GeometryRecord last = geometries[chain[chain.Count - 1]];
                        if (!TryLineDirection(last, out double lux, out double luy))
                        {
                            break;
                        }

                        int bestNext = -1;
                        double bestDev = double.MaxValue;
                        for (int k = 0; k < n; k++)
                        {
                            if (chain.Contains(k) || geometries[k].Type != "line")
                            {
                                continue;
                            }

                            GeometryRecord cand = geometries[k];
                            if (Distance3(cand.Start, tail) > eps && Distance3(cand.End, tail) > eps)
                            {
                                continue;
                            }

                            if (!TryLineDirection(cand, out double cux, out double cuy))
                            {
                                continue;
                            }

                            double dot = Math.Abs(lux * cux + luy * cuy);
                            dot = Math.Max(-1.0, Math.Min(1.0, dot));
                            double dev = Math.Acos(dot) * 180.0 / Math.PI;
                            if (dev < bestDev)
                            {
                                bestDev = dev;
                                bestNext = k;
                            }
                        }

                        if (bestNext < 0 || bestDev >= 90.0)
                        {
                            break;
                        }

                        maxTurn = Math.Max(maxTurn, bestDev);
                        chain.Add(bestNext);
                        tail = OtherEndpoint(geometries[bestNext], tail);
                    }

                    if (chain.Count < 2 || maxTurn < 5.0)
                    {
                        // 至少 2 段且确有弯折（纯共线链由"跨度"覆盖，避免重复）
                        continue;
                    }

                    // 最大性：链两端都无法再延伸才保留
                    GeometryRecord first = geometries[chain[0]];
                    GeometryRecord lastLine = geometries[chain[chain.Count - 1]];
                    if (ChainExtendableAt(firstTip, first, geometries, chain, eps)
                        || ChainExtendableAt(tail, lastLine, geometries, chain, eps))
                    {
                        continue;
                    }

                    var key = string.Join("+", chain.OrderBy(x => x));
                    if (!seenChains.Add(key))
                    {
                        continue;
                    }

                    double sum = chain.Sum(idx => geometries[idx].Length);
                    double cdx = tail.X - firstTip.X;
                    double cdy = tail.Y - firstTip.Y;
                    double clen = Math.Sqrt(cdx * cdx + cdy * cdy);
                    double cAng = clen > 1e-12 ? Math.Atan2(cdy, cdx) : Math.Atan2(firstTip.Y - tail.Y, firstTip.X - tail.X);
                    double cOff = Math.Max(2.0, clen * 0.25);
                    double cnx = clen > 1e-12 ? -cdy / clen : 1.0;
                    double cny = clen > 1e-12 ? cdx / clen : 0.0;
                    var cdlp = new Point3d(
                        (firstTip.X + tail.X) / 2.0 + cnx * cOff,
                        (firstTip.Y + tail.Y) / 2.0 + cny * cOff,
                        0.0);
                    Add("sum", sum, chain, new List<Point3d> { firstTip, tail }, cdlp, cAng);
                }
            }
        }

        return derived;
    }

    /// <summary>链的指定自由端是否还能接上一条转向 &lt; 90° 的线段（用于"最大链"判定）。</summary>
    private static bool ChainExtendableAt(
        Point3d freeEnd,
        GeometryRecord line,
        List<GeometryRecord> geometries,
        List<int> chain,
        double eps)
    {
        if (!TryLineDirection(line, out double lux, out double luy))
        {
            return false;
        }

        for (int k = 0; k < geometries.Count; k++)
        {
            if (chain.Contains(k) || geometries[k].Type != "line")
            {
                continue;
            }

            GeometryRecord cand = geometries[k];
            if (Distance3(cand.Start, freeEnd) > eps && Distance3(cand.End, freeEnd) > eps)
            {
                continue;
            }

            if (!TryLineDirection(cand, out double cux, out double cuy))
            {
                continue;
            }

            double dot = Math.Abs(lux * cux + luy * cuy);
            dot = Math.Max(-1.0, Math.Min(1.0, dot));
            if (Math.Acos(dot) * 180.0 / Math.PI < 90.0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>线段单位方向；长度为零返回 false。</summary>
    private static bool TryLineDirection(GeometryRecord g, out double ux, out double uy)
    {
        double dx = g.End.X - g.Start.X;
        double dy = g.End.Y - g.Start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-12)
        {
            ux = 1.0;
            uy = 0.0;
            return false;
        }

        ux = dx / len;
        uy = dy / len;
        return true;
    }

    /// <summary>两条线段是否共享端点（容差 eps），返回共享点。</summary>
    private static Point3d? FindSharedEndpoint(GeometryRecord a, GeometryRecord b, double eps)
    {
        Point3d[] ea = GetEndpoints(a);
        Point3d[] eb = GetEndpoints(b);
        foreach (Point3d pa in ea)
        {
            foreach (Point3d pb in eb)
            {
                if (Distance3(pa, pb) <= eps)
                {
                    return pa;
                }
            }
        }

        return null;
    }

    /// <summary>点在线段上的最近点（垂足，越界则取端点）。</summary>
    private static Point3d ProjectPointOnSegment(Point3d p, Point3d a, Point3d b)
    {
        double abx = b.X - a.X;
        double aby = b.Y - a.Y;
        double abz = b.Z - a.Z;
        double len2 = abx * abx + aby * aby + abz * abz;
        if (len2 <= 1e-18)
        {
            return a;
        }

        double t = ((p.X - a.X) * abx + (p.Y - a.Y) * aby + (p.Z - a.Z) * abz) / len2;
        t = Math.Max(0.0, Math.Min(1.0, t));
        return new Point3d(a.X + t * abx, a.Y + t * aby, a.Z + t * abz);
    }

    /// <summary>找到距离给定点最近的圆/圆弧圆心（半径标注的圆心端定位；同距偏好圆）。</summary>
    private static int FindCenterAtPoint(Point3d p, List<GeometryRecord> geometries, double ptTol)
    {
        int best = -1;
        double bestD = ptTol;
        for (int i = 0; i < geometries.Count; i++)
        {
            GeometryRecord g = geometries[i];
            if (g.Type != "arc" && g.Type != "circle")
            {
                continue;
            }

            double d = Distance3(p, g.Center);
            if (d < bestD - 1e-12)
            {
                bestD = d;
                best = i;
            }
            else if (Math.Abs(d - bestD) <= 1e-12
                && g.Type == "circle" && (best < 0 || geometries[best].Type != "circle"))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>尺寸数值显示格式：最多 3 位小数，去尾零。</summary>
    private static string FormatDerived(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 点 p 到图元 g 的距离（用于定义点配对候选判断）：
    /// 直线 → 点到线段距离；圆弧 → 点在弧身上则圆心距差、否则取距端点距离；
    /// 整圆 → |圆心距 - 半径|；其他类型 → 无穷大。
    /// </summary>
    private static double GeometryPointDistance(Point3d p, GeometryRecord g)
    {
        if (g.Type == "circle")
        {
            return Math.Abs(Distance3(p, g.Center) - g.Radius);
        }

        if (g.Type == "arc")
        {
            double dr = Math.Abs(Distance3(p, g.Center) - g.Radius);
            if (IsAngleOnArc(p, g))
            {
                return dr; // 象限点/弧身捕捉
            }

            return Math.Min(Distance3(p, g.Start), Distance3(p, g.End)); // 端点捕捉
        }

        if (g.Type == "line")
        {
            return DistancePointToSegment(p, g.Start, g.End);
        }

        return double.MaxValue;
    }

    /// <summary>
    /// 找到包含给定点的图元（用于尺寸定义点配对，同距时偏好圆，
    /// 其次优先"与测量方向垂直"的线段——拐角共享点选择测量相关的边，
    /// 如水平距离标注取竖墙、垂直距离标注取横线）。
    /// 返回索引，无匹配返回 -1。
    /// </summary>
    private static int FindGeometryAtPoint(
        Point3d p,
        List<GeometryRecord> geometries,
        double ptTol,
        double? dimRotation)
    {
        int best = -1;
        double bestD = ptTol;
        for (int i = 0; i < geometries.Count; i++)
        {
            GeometryRecord g = geometries[i];
            double d = GeometryPointDistance(p, g);
            if (d > bestD)
            {
                continue;
            }

            if (d < bestD - 1e-12)
            {
                bestD = d;
                best = i;
            }
            else if (Math.Abs(d - bestD) <= 1e-12)
            {
                if (g.Type == "circle" && (best < 0 || geometries[best].Type != "circle"))
                {
                    // 同距优先圆
                    best = i;
                }
                else if (g.Type == "line" && best >= 0 && geometries[best].Type == "line"
                    && dimRotation.HasValue)
                {
                    // 同距线段：优先与测量方向垂直者（|dot| 更小）
                    double ux = Math.Cos(dimRotation.Value);
                    double uy = Math.Sin(dimRotation.Value);
                    double curDot = Math.Abs(DirectionDot(geometries[best], ux, uy));
                    double newDot = Math.Abs(DirectionDot(g, ux, uy));
                    if (newDot < curDot)
                    {
                        best = i;
                    }
                }
            }
        }

        return best;
    }

    /// <summary>线段单位方向与给定方向的点积。</summary>
    private static double DirectionDot(GeometryRecord line, double ux, double uy)
    {
        double dx = line.End.X - line.Start.X;
        double dy = line.End.Y - line.Start.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-12)
        {
            return 1.0;
        }

        return (dx / len) * ux + (dy / len) * uy;
    }

    /// <summary>点是否落在圆弧的圆心角范围内（近似整圆时恒真）。</summary>
    private static bool IsAngleOnArc(Point3d p, GeometryRecord g)
    {
        double sweep = g.EndAngle - g.StartAngle;
        while (sweep < 0.0)
        {
            sweep += Math.PI * 2.0;
        }

        if (sweep >= Math.PI * 2.0 - 1e-9)
        {
            return true;
        }

        double ang = Math.Atan2(p.Y - g.Center.Y, p.X - g.Center.X);
        double rel = ang - g.StartAngle;
        while (rel < 0.0)
        {
            rel += Math.PI * 2.0;
        }

        return rel <= sweep + 1e-6;
    }

    private static double DistancePointToSegment(Point3d p, Point3d a, Point3d b)
    {
        double abx = b.X - a.X;
        double aby = b.Y - a.Y;
        double abz = b.Z - a.Z;
        double len2 = abx * abx + aby * aby + abz * abz;
        if (len2 <= 1e-18)
        {
            return Distance3(p, a);
        }

        double t = ((p.X - a.X) * abx + (p.Y - a.Y) * aby + (p.Z - a.Z) * abz) / len2;
        t = Math.Max(0.0, Math.Min(1.0, t));
        double qx = a.X + t * abx;
        double qy = a.Y + t * aby;
        double qz = a.Z + t * abz;
        double dx = p.X - qx;
        double dy = p.Y - qy;
        double dz = p.Z - qz;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>点在线段上的投影参数 t（0..1），用于"锚点相对图元"描述。</summary>
    private static double ProjectParamOnSegment(Point3d p, Point3d a, Point3d b)
    {
        double abx = b.X - a.X;
        double aby = b.Y - a.Y;
        double abz = b.Z - a.Z;
        double len2 = abx * abx + aby * aby + abz * abz;
        if (len2 <= 1e-18)
        {
            return 0.0;
        }

        double t = ((p.X - a.X) * abx + (p.Y - a.Y) * aby + (p.Z - a.Z) * abz) / len2;
        return Math.Max(0.0, Math.Min(1.0, t));
    }

    /// <summary>
    /// 直线到圆弧/整圆的最近距离（"直线↔圆象限点距离标注"的几何量）：
    /// 垂足在圆弧角范围内 → max(0, 圆心到线段距离 - 半径)；否则最近点在弧端点。
    /// </summary>
    private static double? LineToArcDistance(GeometryRecord line, GeometryRecord arc)
    {
        double dCenter = DistancePointToSegment(arc.Center, line.Start, line.End);
        double dCircle = Math.Max(0.0, dCenter - arc.Radius);
        if (arc.Type == "circle")
        {
            return dCircle;
        }

        // 过圆心向直线作垂线，垂足在圆上对应的角
        double abx = line.End.X - line.Start.X;
        double aby = line.End.Y - line.Start.Y;
        double len2 = abx * abx + aby * aby;
        if (len2 <= 1e-18)
        {
            return dCircle;
        }

        double t = ((arc.Center.X - line.Start.X) * abx + (arc.Center.Y - line.Start.Y) * aby) / len2;
        if (t < 0.0 || t > 1.0)
        {
            // 垂足不在线段上：最近点取弧端点
            return Math.Min(
                DistancePointToSegment(arc.Start, line.Start, line.End),
                DistancePointToSegment(arc.End, line.Start, line.End));
        }

        double footX = line.Start.X + t * abx;
        double footY = line.Start.Y + t * aby;
        double ang = Math.Atan2(footY - arc.Center.Y, footX - arc.Center.X);
        double sweep = arc.EndAngle - arc.StartAngle;
        while (sweep < 0.0)
        {
            sweep += Math.PI * 2.0;
        }

        double rel = ang - arc.StartAngle;
        while (rel < 0.0)
        {
            rel += Math.PI * 2.0;
        }

        if (sweep >= Math.PI * 2.0 - 1e-9 || rel <= sweep + 1e-6)
        {
            return dCircle;
        }

        return Math.Min(
            DistancePointToSegment(arc.Start, line.Start, line.End),
            DistancePointToSegment(arc.End, line.Start, line.End));
    }

    private static Point3d ClosestEndpoint(GeometryRecord g, Point3d p)
    {
        return Distance3(g.Start, p) <= Distance3(g.End, p) ? g.Start : g.End;
    }

    private static Point3d OtherEndpoint(GeometryRecord g, Point3d p)
    {
        return Distance3(g.Start, p) <= Distance3(g.End, p) ? g.End : g.Start;
    }

    private static Point3d[] GetEndpoints(GeometryRecord g)
    {
        return new[] { g.Start, g.End };
    }

    /// <summary>同一支撑线上的线段归为一组（用于平行边间距 / 共线组跨度匹配）。</summary>
    private sealed class CollinearGroup
    {
        public double Ux;
        public double Uy;
        public double Offset;
        public double MinT = double.MaxValue;
        public double MaxT = double.MinValue;
        public List<int> Indices = new();
    }

    /// <summary>
    /// 把方向一致且落在同一直线（偏移差 ≤ 容差）的线段归组；
    /// 返回组列表，携带规范方向 (Ux,Uy)、支撑线偏移 Offset 与投影范围 [MinT,MaxT]。
    /// </summary>
    private static List<CollinearGroup> BuildCollinearGroups(
        List<GeometryRecord> geometries,
        double maxCoord)
    {
        int n = geometries.Count;
        var parent = new int[n];
        for (int i = 0; i < n; i++)
        {
            parent[i] = i;
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        var lineIndices = new List<int>();
        var dirs = new List<(double Ux, double Uy, double Offset, double T0, double T1)>();
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            if (g.Type != "line")
            {
                continue;
            }

            double dx = g.End.X - g.Start.X;
            double dy = g.End.Y - g.Start.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12)
            {
                continue;
            }

            double ux = dx / len;
            double uy = dy / len;
            if (ux < 0.0 || (Math.Abs(ux) < 1e-12 && uy < 0.0))
            {
                ux = -ux;
                uy = -uy;
            }

            double offset = ux * g.Start.Y - uy * g.Start.X;
            double t0 = g.Start.X * ux + g.Start.Y * uy;
            double t1 = g.End.X * ux + g.End.Y * uy;
            lineIndices.Add(i);
            dirs.Add((ux, uy, offset, Math.Min(t0, t1), Math.Max(t0, t1)));
        }

        double offTol = Math.Max(1e-4, maxCoord * 1e-7);
        for (int a = 0; a < dirs.Count; a++)
        {
            for (int b = a + 1; b < dirs.Count; b++)
            {
                (double uxa, double uya, double offa, _, _) = dirs[a];
                (double uxb, double uyb, double offb, _, _) = dirs[b];
                double dot = uxa * uxb + uya * uyb;
                if (dot > 0.999999 && Math.Abs(offa - offb) <= offTol)
                {
                    int ra = Find(lineIndices[a]);
                    int rb = Find(lineIndices[b]);
                    if (ra != rb)
                    {
                        parent[ra] = rb;
                    }
                }
            }
        }

        var groupsByRoot = new Dictionary<int, CollinearGroup>();
        for (int a = 0; a < dirs.Count; a++)
        {
            int root = Find(lineIndices[a]);
            if (!groupsByRoot.TryGetValue(root, out CollinearGroup? group))
            {
                group = new CollinearGroup
                {
                    Ux = dirs[a].Ux,
                    Uy = dirs[a].Uy,
                    Offset = dirs[a].Offset,
                };
                groupsByRoot[root] = group;
            }

            group.Indices.Add(lineIndices[a]);
            group.MinT = Math.Min(group.MinT, dirs[a].T0);
            group.MaxT = Math.Max(group.MaxT, dirs[a].T1);
        }

        return groupsByRoot.Values.ToList();
    }

    /// <summary>平行线段的垂直间距；不平行或投影重叠小于 -gapAllowance（允许错开）返回 null。</summary>
    private static double? ParallelLineDistance(GeometryRecord a, GeometryRecord b, double gapAllowance)
    {
        double ax = a.End.X - a.Start.X;
        double ay = a.End.Y - a.Start.Y;
        double bx = b.End.X - b.Start.X;
        double by = b.End.Y - b.Start.Y;
        double la = Math.Sqrt(ax * ax + ay * ay);
        double lb = Math.Sqrt(bx * bx + by * by);
        if (la < 1e-12 || lb < 1e-12)
        {
            return null;
        }

        ax /= la;
        ay /= la;
        bx /= lb;
        by /= lb;

        double dot = ax * bx + ay * by;
        if (Math.Abs(dot) < 0.999)
        {
            return null;
        }

        double cross = (b.Start.X - a.Start.X) * ay - (b.Start.Y - a.Start.Y) * ax;
        double dist = Math.Abs(cross);

        double[] projA = ProjectInterval(a, ax, ay);
        double[] projB = ProjectInterval(b, ax, ay);
        double overlap = Math.Min(projA[1], projB[1]) - Math.Max(projA[0], projB[0]);
        if (overlap < -gapAllowance)
        {
            return null;
        }

        return dist;
    }

    private static double[] ProjectInterval(GeometryRecord g, double ux, double uy)
    {
        double t1 = g.Start.X * ux + g.Start.Y * uy;
        double t2 = g.End.X * ux + g.End.Y * uy;
        return new[] { Math.Min(t1, t2), Math.Max(t1, t2) };
    }

    /// <summary>FNV-1a 64 确定性哈希（十六进制），跨进程稳定。</summary>
    private static string StableHashHex(string text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in text)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        return hash.ToString("x16");
    }

    private static string ExecuteOpenDwg(string rawPath)
    {
        string path;
        try
        {
            path = Path.GetFullPath(rawPath.Trim());
        }
        catch (Exception ex)
        {
            return Fail($"路径无效: {ex.Message}");
        }

        if (!File.Exists(path))
        {
            return Fail($"文件不存在: {path}");
        }

        if (!path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("open_dwg 仅支持 .dwg");
        }

        bool ok = open_cad_doc_by_name.run(path);
        return ok
            ? new JObject
            {
                ["success"] = true,
                ["message"] = $"已打开: {Path.GetFileName(path)}",
                ["activeDocumentPath"] = path,
            }.ToString(Formatting.None)
            : Fail($"打开失败: {path}");
    }

    /// <summary>读取源 DWG 并另存为指定旧版本，不改写当前打开图纸。</summary>
    private static string ExecuteConvertDwgVersion(JObject args)
    {
        string sourceRaw = Str(args, "documentPath");
        if (string.IsNullOrWhiteSpace(sourceRaw)) sourceRaw = Str(args, "sourcePath");
        if (string.IsNullOrWhiteSpace(sourceRaw)) return Fail("convert_dwg_version 需要 documentPath/sourcePath");

        string sourcePath;
        try { sourcePath = Path.GetFullPath(sourceRaw.Trim()); }
        catch (Exception ex) { return Fail($"源文件路径无效: {ex.Message}"); }
        if (!File.Exists(sourcePath)) return Fail($"源文件不存在: {sourcePath}");
        if (!sourcePath.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) return Fail("convert_dwg_version 仅支持 .dwg");

        string versionText = Str(args, "targetVersion");
        if (string.IsNullOrWhiteSpace(versionText)) versionText = "2018";
        if (!TryParseDwgVersion(versionText, out DwgVersion targetVersion, out string normalizedVersion))
        {
            return Fail("当前 AutoCAD API 不支持该目标版本。可选：2000、2007、2010、2013、2018、2021");
        }

        string outputRaw = Str(args, "outputPath");
        string outputPath;
        try
        {
            outputPath = string.IsNullOrWhiteSpace(outputRaw)
                ? Path.Combine(Path.GetDirectoryName(sourcePath) ?? "", $"{Path.GetFileNameWithoutExtension(sourcePath)}_R{normalizedVersion}.dwg")
                : Path.GetFullPath(outputRaw.Trim());
        }
        catch (Exception ex) { return Fail($"输出路径无效: {ex.Message}"); }
        if (!outputPath.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) outputPath += ".dwg";
        if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase)) return Fail("为避免覆盖源图，输出路径必须与源文件不同");

        try
        {
            string? outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);
            if (File.Exists(outputPath)) return Fail($"输出文件已存在，为避免覆盖: {outputPath}");
            using Database database = new Database(false, true);
            database.ReadDwgFile(sourcePath, FileShare.Read, true, "");
            database.SaveAs(outputPath, targetVersion);
            return new JObject
            {
                ["success"] = true,
                ["message"] = $"DWG 已转换为 {normalizedVersion} 版: {outputPath}",
                ["sourcePath"] = sourcePath,
                ["outputPath"] = outputPath,
                ["targetVersion"] = normalizedVersion,
            }.ToString(Formatting.None);
        }
        catch (Exception ex) { return Fail($"DWG 转换失败: {ex.Message}"); }
    }

    private static bool TryParseDwgVersion(string raw, out DwgVersion version, out string normalized)
    {
        string key = raw.Trim().ToUpperInvariant().Replace("AUTOCAD", "").Replace("ACAD", "");
        key = key.Replace("年", "").Replace("版", "").Replace("R", "").Trim();
        switch (key)
        {
            case "2000": version = DwgVersion.AC1015; normalized = "2000"; return true;
            case "2007": version = DwgVersion.AC1021; normalized = "2007"; return true;
            case "2010": version = DwgVersion.AC1024; normalized = "2010"; return true;
            case "2013": version = DwgVersion.AC1027; normalized = "2013"; return true;
            case "2018": version = DwgVersion.AC1032; normalized = "2018"; return true;
            // AutoCAD 2018–2023 使用 AC1032；当前引用的 AutoCAD API 不含 AC1036。
            case "2021": version = DwgVersion.AC1032; normalized = "2021"; return true;
            default: version = DwgVersion.Current; normalized = ""; return false;
        }
    }

    private static JObject ParseArgs(string argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
        {
            return new JObject();
        }

        try
        {
            return JObject.Parse(argsJson);
        }
        catch
        {
            return new JObject();
        }
    }

    private static string Str(JObject args, string key) =>
        args[key]?.ToString() ?? string.Empty;

    private static bool Bool(JObject args, string key) =>
        args[key]?.Type == JTokenType.Boolean && (bool)args[key]!;

    private static string Ok(string message)
    {
        return new JObject
        {
            ["success"] = true,
            ["message"] = message ?? "ok",
        }.ToString(Formatting.None);
    }

    private static string Fail(string message)
    {
        return new JObject
        {
            ["success"] = false,
            ["message"] = message ?? "失败",
        }.ToString(Formatting.None);
    }

    #endregion
}
