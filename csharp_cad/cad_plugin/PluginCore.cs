namespace cad_plugin;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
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

            if (key.Equals("read_selected_geometry_complete", StringComparison.Ordinal))
            {
                return BuildReadSelectedGeometryResult();
            }

            if (key.Equals("obb_annotate", StringComparison.Ordinal))
            {
                return ExecuteObbAnnotateBridge();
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
        public JObject Json { get; init; } = new();
    }

    private sealed class AnnotationRecord
    {
        public string Id { get; init; } = "";
        public string Text { get; init; } = "";
        public double Measurement { get; init; }
        public bool HasTolerance { get; init; }
        public double UpperLimit { get; init; }
        public double LowerLimit { get; init; }
        public string ToleranceText { get; init; } = "";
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
                    if (entity is Line line)
                    {
                        Point3d start = line.StartPoint;
                        Point3d end = line.EndPoint;
                        double length = start.DistanceTo(end);
                        geometries.Add(new GeometryRecord
                        {
                            Type = "line",
                            Length = length,
                            Radius = 0,
                            Start = start,
                            End = end,
                            Json = new JObject
                            {
                                ["id"] = handle,
                                ["type"] = "line",
                                ["length"] = length,
                                ["start"] = new JArray(start.X, start.Y, start.Z),
                                ["end"] = new JArray(end.X, end.Y, end.Z),
                            },
                        });
                    }
                    else if (entity is Arc arc)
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
                            Json = new JObject
                            {
                                ["id"] = handle,
                                ["type"] = "arc",
                                ["length"] = length,
                                ["radius"] = arc.Radius,
                                ["center"] = new JArray(arc.Center.X, arc.Center.Y, arc.Center.Z),
                                ["startAngle"] = arc.StartAngle,
                                ["endAngle"] = arc.EndAngle,
                            },
                        });
                    }
                    else if (entity is Dimension dimension)
                    {
                        ReadDimensionRecord(tr, dimension, handle, annotations, skipped);
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add($"#{handle} 读取异常: {ex.Message}");
                }
            }

            tr.Commit();
        }

        // 拓扑化记录：选中线条/圆弧构成连接图，用 WL 颜色细化计算结构签名
        // （与尺度、旋转、平移无关）；拓扑相同的图形得到相同签名。
        PatternTopologyResult topology = BuildPatternTopology(geometries);

        // 标注 ↔ 线条关联（以标注为主：一个标注可对应一个或多个线条）
        // 容差按图纸坐标量级自适应，避免大图幅下固定绝对容差导致关联失败
        double maxCoord = ComputeMaxCoordinate(geometries);
        double assocTol = Math.Max(0.02, maxCoord * 1e-6);
        double chainTol = Math.Max(0.05, assocTol * 2.0);
        double bridgeTol = Math.Max(chainTol * 2.0, maxCoord * 1e-5);
        foreach (AnnotationRecord annotation in annotations)
        {
            annotation.GeometryIds.AddRange(AssociateGeometryForAnnotation(
                annotation.Measurement, geometries, assocTol, chainTol, bridgeTol, maxCoord));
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
        foreach (AnnotationRecord annotation in annotations)
        {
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
            });
        }

        var patternNodesJson = new JArray();
        foreach (PatternNodeInfo node in topology.Nodes)
        {
            patternNodesJson.Add(new JObject
            {
                ["id"] = node.Id,
                ["type"] = node.Type,
                ["length"] = node.Length,
                ["degree"] = node.Degree,
                ["wlColor"] = node.WlColor,
            });
        }

        var payload = new JObject
        {
            ["items"] = items,
            ["annotations"] = annotationsJson,
            ["pattern"] = new JObject
            {
                ["signature"] = topology.Signature,
                ["nodes"] = patternNodesJson,
            },
            ["count"] = geometries.Count,
            ["annotationCount"] = annotations.Count,
            ["selectionSource"] = source,
            ["skipped"] = new JArray(skipped),
        };
        string output = "GEOMETRY_JSON:" + payload.ToString(Formatting.None);
        string skipNote = skipped.Count > 0 ? $"，跳过 {skipped.Count} 个无法读取的图元" : "";
        return new JObject
        {
            ["success"] = true,
            ["message"] = $"已读取 {geometries.Count} 个几何、{annotations.Count} 个尺寸标注（来源：{source}{skipNote}）",
            ["output"] = output,
        }.ToString(Formatting.None);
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

    /// <summary>
    /// 读取尺寸记录。部分尺寸实体（如关联标注）在求值完成前访问 Measurement
    /// 可能抛出 eNotOpenForWrite —— 升级为写模式重试一次，读取后降级。
    /// 同时读取公差（尺寸所用标注样式的 DIMTOL/DIMTP/DIMTM；覆盖文字中直接写出的 ±/± 偏差也会解析）。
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
        bool hasTolerance = false;
        double upperLimit = 0.0;
        double lowerLimit = 0.0;
        try
        {
            measurement = dimension.Measurement;
            text = dimension.DimensionText?.Trim() ?? string.Empty;
            ReadDimensionTolerance(tr, dimension, out hasTolerance, out upperLimit, out lowerLimit);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
            when (ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.NotOpenForWrite)
        {
            try
            {
                dimension.UpgradeOpen();
                measurement = dimension.Measurement;
                text = dimension.DimensionText?.Trim() ?? string.Empty;
                ReadDimensionTolerance(tr, dimension, out hasTolerance, out upperLimit, out lowerLimit);
                dimension.DowngradeOpen();
            }
            catch (Exception ex2)
            {
                skipped.Add($"#{handle} 尺寸读取失败: {ex2.Message}");
                return;
            }
        }

        string toleranceText = FormatToleranceText(hasTolerance, upperLimit, lowerLimit, text);
        annotations.Add(new AnnotationRecord
        {
            Id = handle,
            Measurement = measurement,
            Text = string.IsNullOrEmpty(text)
                ? measurement.ToString("0.######", CultureInfo.InvariantCulture)
                : text,
            HasTolerance = hasTolerance || toleranceText.Length > 0,
            UpperLimit = upperLimit,
            LowerLimit = lowerLimit,
            ToleranceText = toleranceText,
        });
    }

    /// <summary>
    /// 读取尺寸公差：所引用的 acdbmgd 版本没有 DimensionTolerance API，
    /// 从尺寸所用标注样式的 DIMTOL（是否显示公差）/ DIMTP（上偏差）/ DIMTM（下偏差，按惯例存负数）读取。
    /// </summary>
    private static void ReadDimensionTolerance(
        Transaction tr,
        Dimension dimension,
        out bool hasTolerance,
        out double upperLimit,
        out double lowerLimit)
    {
        hasTolerance = false;
        upperLimit = 0.0;
        lowerLimit = 0.0;
        try
        {
            if (!dimension.DimensionStyle.IsValid)
            {
                return;
            }

            var style = tr.GetObject(dimension.DimensionStyle, OpenMode.ForRead) as DimStyleTableRecord;
            if (style == null)
            {
                return;
            }

            hasTolerance = style.Dimtol;
            upperLimit = style.Dimtp;
            lowerLimit = style.Dimtm;
        }
        catch
        {
            // 样式读取失败时视为无公差，不中断尺寸读取
        }
    }

    /// <summary>
    /// 生成公差显示文本：优先用样式公差（对称 → ±x，否则 +上/-下），
    /// 无样式公差时尝试从覆盖文字里解析（如 "100±0.05"、"100+0.1^-0.2"、"100+0.1/-0.2"）。
    /// </summary>
    private static string FormatToleranceText(
        bool hasTolerance,
        double upperLimit,
        double lowerLimit,
        string dimensionText)
    {
        if (hasTolerance)
        {
            if (Math.Abs(upperLimit + lowerLimit) <= 1e-12 && Math.Abs(upperLimit) > 1e-15)
            {
                return "±" + FormatToleranceValue(Math.Abs(upperLimit));
            }

            return FormatToleranceValue(upperLimit, true)
                + "/-" + FormatToleranceValue(Math.Abs(lowerLimit));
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

    /// <summary>从尺寸文字覆盖里解析公差写法：±x、+上/-下、+上^-下、+/-x。</summary>
    private static bool TryExtractToleranceFromText(string text, out string toleranceText)
    {
        toleranceText = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match match = Regex.Match(text, @"[±＋]([0-9]+(?:\.[0-9]+)?)");
        if (match.Success)
        {
            toleranceText = "±" + match.Groups[1].Value;
            return true;
        }

        match = Regex.Match(
            text,
            @"([+\-＋－][0-9]+(?:\.[0-9]+)?)(?:\^|/)([+\-＋－][0-9]+(?:\.[0-9]+)?)");
        if (match.Success)
        {
            toleranceText = NormalizeSign(match.Groups[1].Value)
                + "/" + NormalizeSign(match.Groups[2].Value);
            return true;
        }

        match = Regex.Match(text, @"[+\-＋－]/[+\-＋－]?[0-9]+(?:\.[0-9]+)?");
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
        public string Id { get; init; } = "";
        public string Type { get; init; } = "";
        public double Length { get; init; }
        public int Degree { get; init; }
        public string WlColor { get; init; } = "";
    }

    private sealed class PatternTopologyResult
    {
        public string Signature { get; set; } = "";
        public double Eps { get; init; }
        public List<PatternNodeInfo> Nodes { get; } = new();
        public List<HashSet<int>> Adjacency { get; } = new();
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
                if (EndpointsTouch(geometries[i], geometries[j], result.Eps))
                {
                    result.Adjacency[i].Add(j);
                    result.Adjacency[j].Add(i);
                }
            }
        }

        // WL 颜色细化：初始色 = 类型（line/arc），每轮按自身+邻接色多重集重新着色
        var colors = new string[n];
        for (int i = 0; i < n; i++)
        {
            colors[i] = geometries[i].Type == "arc" ? "A" : "L";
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
                Id = geometries[i].Json["id"]?.ToString() ?? "",
                Type = geometries[i].Type,
                Length = geometries[i].Length,
                Degree = result.Adjacency[i].Count,
                WlColor = colors[i],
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

        // 结构签名 = 节点多重集（类型+WL颜色+度），不含长度 → 相同拓扑即同签名
        var encodings = new List<string>(result.Nodes.Count);
        foreach (PatternNodeInfo node in result.Nodes)
        {
            encodings.Add(node.Type.Substring(0, 1) + node.WlColor + ":" + node.Degree);
        }

        encodings.Sort(StringComparer.Ordinal);
        result.Signature = "n" + n + "|" + string.Join("|", encodings);
        return result;
    }

    private static double ComputeMaxCoordinate(List<GeometryRecord> geometries)
    {
        double maxCoord = 1.0;
        foreach (GeometryRecord g in geometries)
        {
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
    ///  ① 单线条/圆弧：长度、半径、直径、弧长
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
        double maxCoord)
    {
        int n = geometries.Count;
        if (n == 0)
        {
            return new List<string>();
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

        // ① 单线条 / 圆弧
        for (int i = 0; i < n; i++)
        {
            GeometryRecord g = geometries[i];
            double delta = Math.Abs(measurement - g.Length);
            if (delta <= tol)
            {
                Consider(1, delta, new List<int> { i });
            }

            if (g.Type == "arc" && g.Radius > 0)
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
