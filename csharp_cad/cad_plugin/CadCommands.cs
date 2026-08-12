namespace cad_plugin;

using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using cad_tools;
using System.IO;
using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;

public partial class CadPluginCommands
{
    private static readonly CADWLRecommendationSettings DefaultRecommendationSettings = new CADWLRecommendationSettings();

    [CommandMethod("READ_SELECTED_GEOMETRY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void ReadSelectedGeometryCommand()
    {
        CadCommandBridge.CompleteReadSelectedGeometryCommand();
    }

    [CommandMethod("HELLO")]

    public void HelloCommand()
    {
        Editor ed = Application.DocumentManager.MdiActiveDocument.Editor;
        ed.WriteMessage("\nHello from CAD Plugin!\n");
    }

    [CommandMethod("mergedwg")]
    public void DrawDividerCommand()
    {
        draw_divider.process_subfolders_with_divider();
    }
    
    [CommandMethod("COPYFILE")]
    public void CopyCurrentFileToClipboard()
    {
        Editor? editor = Application.DocumentManager.MdiActiveDocument?.Editor;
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

    [CommandMethod("WL_LEARN_CURRENT")]
    public void LearnCurrentDrawing()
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

    [CommandMethod("WL_RECOMMEND_CURRENT")]
    public void RecommendCurrentDrawing()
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

    [CommandMethod("WL_APPLY_SUGGESTIONS")]
    public void ApplyCurrentSuggestions()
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

    [CommandMethod("WL_EVAL_CURRENT")]
    public void EvaluateCurrentRecommendations()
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

    [CommandMethod("ADD_CNC_TEXT")]
    public void AddCncDrawingText()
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
}