using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using System;
using System.Diagnostics;
using SolidWorks.Interop.swconst;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using tools;
namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 图形区右键菜单：零件/装配体选中面/实体/组件，或工程图选中视图/空白处；亦可由 TS 经 HTTP 桥按名称或 ID 调用。
    /// </summary>
  public partial class AddinStudy 
{

      public string copyfile()
      {
          return ExecuteContextMenuCommand("copyfile");
      }

      public string dimension_bends()
      {
          return ExecuteContextMenuCommand("dimension_bends");
      }

      public string dimension_selected_view_overall_size()
      {
          return ExecuteContextMenuCommand("dimension_selected_view_overall_size");
      }

      public string new_drw_menu()
      {
          return ExecuteContextMenuCommand("new_drw_menu");
      }

      /// <summary>旧键名兼容，同 <see cref="new_drw_menu"/>。</summary>
      public string new_drawing_from_part()
      {
          return ExecuteContextMenuCommand("new_drw_menu");
      }

      public string new_drw_cnc_menu()
      {
          return ExecuteContextMenuCommand("new_drw_cnc_menu");
      }

      [SolidWorksAddinStudy.Command(2001, "实体新建工程图", "从装配体选中组件打开零件并创建工程图（钣金流程；右键与工具栏 newdrw 区分键名）", "new_drw_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private void NewDrwFromContextMenu()
      {
          CreateDrawingFromSelectedPartWithLegacyFlow();
      }

      [SolidWorksAddinStudy.Command(2006, "新建工程图(新流程)", "为当前零件/装配体创建工程图并添加视图", "new_drw_cnc_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, Source = CommandSource.ContextMenu)]
      private void NewDrwCncFromContextMenu()
      {
          CreateDrawingFromSelectedPartWithNewFlow();
      }

      /// <summary>
      /// 按当前选中解析目标零件（面/实体/组件），与工具栏 newdrw / new_drw_cnc 区分的是此处必须能落到具体零件文档。
      /// </summary>
      private bool TryGetTargetPartFromContextSelection(out ModelDoc2 targetPart)
      {
          targetPart = null;
          if (swApp == null)
          {
              Debug.WriteLine("SolidWorks 未初始化");
              return false;
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个文档");
              return false;
          }

          var selectedParts = CollectSelectedPartDocuments(activeModel);
          if (selectedParts.Count == 0)
          {
              swApp.SendMsgToUser("请先在零件或装配体中选中一个对象（面/实体/组件）");
              return false;
          }

          targetPart = selectedParts[0];
          if (string.IsNullOrWhiteSpace(targetPart.GetPathName()))
          {
              swApp.SendMsgToUser("选中的零件尚未保存，请先保存零件");
              targetPart = null;
              return false;
          }

          return true;
      }

      /// <summary>
      /// 供 HTTP 命令桥：解析拓扑查询的目标零件。活动文档为已保存零件时直接使用；装配体中须选中目标上的对象。
      /// </summary>
      internal bool TryResolveTopologyQueryTargetPart(out ModelDoc2 targetPart, out string errorMessage)
      {
          return TryResolveTopologyQueryTargetPart(out targetPart, out _, out errorMessage);
      }

      /// <summary>
      /// 与两参数重载 <c>TryResolveTopologyQueryTargetPart</c> 相同，额外返回装配体中选区对应的 <see cref="Component2"/>（用于与 BOM 一致的「组合件」判定）；单独打开零件文档时为 null。
      /// </summary>
      internal bool TryResolveTopologyQueryTargetPart(out ModelDoc2 targetPart, out Component2? assemblyContextComponent, out string errorMessage)
      {
          targetPart = null;
          assemblyContextComponent = null;
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              errorMessage = "没有打开的文档";
              return false;
          }

          if (activeModel.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              if (string.IsNullOrWhiteSpace(activeModel.GetPathName()))
              {
                  errorMessage = "当前零件尚未保存";
                  return false;
              }

              targetPart = activeModel;
              assemblyContextComponent = null;
              return true;
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              errorMessage = "请在装配体中选中目标零件上的对象（面/实体/组件），或打开已保存的零件文档";
              return false;
          }

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n <= 0)
          {
              errorMessage = "请在装配体中选中目标零件上的对象（面/实体/组件），或打开已保存的零件文档";
              return false;
          }

          for (int i = 1; i <= n; i++)
          {
              object selObj = swSelMgr.GetSelectedObject6(i, -1);
              var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
              if (comp == null && selObj is Component2 directComp)
              {
                  comp = directComp;
              }

              if (comp != null)
              {
                  ModelDoc2? partModelFromComp = EnsurePartDocVisibleFromComponent(swApp, comp);
                  if (partModelFromComp != null && !string.IsNullOrWhiteSpace(partModelFromComp.GetPathName()))
                  {
                      targetPart = partModelFromComp;
                      assemblyContextComponent = comp;
                      return true;
                  }

                  continue;
              }

              IBody2 body = null;
              if (selObj is Face2 face)
              {
                  body = (IBody2)face.GetBody();
              }
              else if (selObj is IBody2 b)
              {
                  body = b;
              }

              if (body == null)
              {
                  continue;
              }

              comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
              if (comp == null)
              {
                  continue;
              }

              ModelDoc2? partModel = EnsurePartDocVisibleFromComponent(swApp, comp);
              if (partModel != null && !string.IsNullOrWhiteSpace(partModel.GetPathName()))
              {
                  targetPart = partModel;
                  assemblyContextComponent = comp;
                  return true;
              }
          }

          errorMessage = "请在装配体中选中目标零件上的对象（面/实体/组件），或打开已保存的零件文档";
          return false;
      }

      /// <summary>从组件取零件文档（必要时静默打开），与多选收集逻辑一致。</summary>
      private static ModelDoc2? EnsurePartDocVisibleFromComponent(SldWorks? swApp, Component2 comp)
      {
          if (comp == null)
          {
              return null;
          }

          ModelDoc2? partDoc = comp.GetModelDoc2() as ModelDoc2;
          if (partDoc == null)
          {
              string path = comp.GetPathName();
              if (!string.IsNullOrEmpty(path) && swApp != null)
              {
                  try
                  {
                      int errors = 0;
                      int warnings = 0;
                      partDoc = swApp.OpenDoc6(
                          path,
                          (int)swDocumentTypes_e.swDocPART,
                          (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                          "",
                          ref errors,
                          ref warnings) as ModelDoc2;
                  }
                  catch (Exception ex)
                  {
                      Debug.WriteLine($"打开零件文档失败: {path}, {ex.Message}");
                  }
              }
          }

          if (partDoc == null)
          {
              return null;
          }

          try
          {
              partDoc.Visible = true;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"设置零件可见失败: {partDoc.GetTitle()}, {ex.Message}");
          }

          return partDoc.Visible ? partDoc : null;
      }

      private void CreateDrawingFromSelectedPartWithLegacyFlow()
      {
          try
          {
              if (!TryGetTargetPartFromContextSelection(out var targetPart))
                  return;

              add_name2info.run(targetPart);
              New_drw.run(swApp, targetPart);
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键新建工程图(New_drw)失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键新建工程图失败：{ex.Message}");
          }
      }

      private void CreateDrawingFromSelectedPartWithNewFlow()
      {
          try
          {
              if (!TryGetTargetPartFromContextSelection(out var targetPart))
                  return;

              New_drw_cnc.run(swApp, targetPart);
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键新建工程图(new_drw_cnc)失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键新建工程图失败：{ex.Message}");
          }
      }

      public string export_selected_to_step()
      {
          return ExecuteContextMenuCommand("export_selected_to_step");
      }

      public string exportdwg_menu()
      {
          return ExecuteContextMenuCommand("exportdwg_menu");
      }

      [SolidWorksAddinStudy.Command(2003, "实体导出STEP", "导出当前选中实体为STEP", "export_selected_to_step", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ExportSelectedToStepCore()
      {
          try
          {
              Debug.WriteLine("开始导出STEP");
              if (swApp == null)
              {
                  Debug.WriteLine("SolidWorks 未初始化");
                  return "SolidWorks 未初始化";
              }

              var acswModel = (ModelDoc2)swApp.ActiveDoc;
              if (acswModel == null)
              {
                  Debug.WriteLine("没有打开的文档");
                  swApp.SendMsgToUser("请先打开一个文档");
                  return "没有打开的文档";
              }

              if (!TryGetTargetPartFromContextSelection(out var swModel) || swModel == null)
              {
                  Debug.WriteLine("未选中可解析的零件对象");
                  swApp.SendMsgToUser("请先选中一个对象（面/实体/组件）");
                  return "未选中有效对象";
              }

              string fullPath = swModel.GetPathName();
              if (string.IsNullOrEmpty(fullPath))
              {
                  Debug.WriteLine("文档尚未保存");
                  swApp.SendMsgToUser("请先保存文档");
                  return "文档尚未保存";
              }

              string partname = Path.GetFileNameWithoutExtension(fullPath);
              string? currentDirectory = Path.GetDirectoryName(fullPath);
              
              string outputPath = Path.Combine(currentDirectory, "step", $"{partname}.STEP");
              string outputDirectory = Path.GetDirectoryName(outputPath);
              
              if (!Directory.Exists(outputDirectory))
              {
                  Directory.CreateDirectory(outputDirectory);
              }

              // 导出前清空选择集，避免零件文档中“按当前选中面”仅导出局部几何
              swModel.ClearSelection2(true);
              clear_thread_hole_near_countersink.Run(swModel, partname, "body_context_menu");
              int result = one2step.SaveStepAsAp214(swModel, outputPath, swApp);
              
              Debug.WriteLine($"STEP导出结果: {result}, 路径: {outputPath}");
              swApp.SendMsgToUser($"STEP文件已导出到: {outputPath}");
              return $"STEP文件已导出: {outputPath}";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"导出STEP失败：{ex.Message}");
              swApp?.SendMsgToUser($"导出STEP失败：{ex.Message}");
              return $"导出STEP失败：{ex.Message}";
          }
      }

      [SolidWorksAddinStudy.Command(2013, "导出展开", "导出展开 DWG 并复制到剪贴板（可在资源管理器中粘贴；同工具栏命令 1002）", "exportdwg_menu", (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ExportDwgFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个零件文档");
              return "没有打开的文档";
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocPART)
          {
              swApp.SendMsgToUser("请在零件文档中使用「导出展开」");
              return "文档类型不支持";
          }

          if (!TryExecuteCommandById(1002, out string errorMessage))
          {
              Debug.WriteLine($"导出展开失败：{errorMessage}");
              swApp.SendMsgToUser($"导出展开失败：{errorMessage}");
              return errorMessage;
          }

          return "ok";
      }

      public string check_k_factor()
      {
          return ExecuteContextMenuCommand("check_k_factor");
      }

      public string fix_bends_kcheck_menu()
      {
          return ExecuteContextMenuCommand("fix_bends_kcheck_menu");
      }

      [SolidWorksAddinStudy.Command(2008, "实体修正折弯K", "默认可按板厚折弯扣除(Type4)，并按 K 检查规则修正折弯（按 body）", "fix_bends_kcheck_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string FixBendsKcheckFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              if (!TryGetTargetPartFromContextSelection(out var swModel) || swModel == null)
              {
                  Console.WriteLine("请先选中一个对象（面/实体/组件）");
                  return "未选中有效对象";
              }

              if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
              {
                  return "请在零件文档中使用";
              }

              var stats = fix_bends_kcheck.Run(swApp, swModel);
              return stats.Errors > 0
                  ? $"修正完成但有 {stats.Errors} 处失败，见输出窗口"
                  : $"修正完成：钣金默认 {stats.SheetMetalFeaturesUpdated}，折弯 {stats.BendsUpdated}";
          }
          catch (Exception ex)
          {
              Console.WriteLine($"fix_bends_kcheck: 失败 — {ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2004, "实体检查K因子", "检查当前选中实体的K因子", "check_k_factor", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string CheckKFactorCore()
      {
          try
          {
              Debug.WriteLine("开始检查K因子");
              if (swApp == null)
              {
                  Debug.WriteLine("SolidWorks 未初始化");
                  return "SolidWorks 未初始化";
              }

              var acswModel = (ModelDoc2)swApp.ActiveDoc;
              if (acswModel == null)
              {
                  Debug.WriteLine("没有打开的文档");
                  Console.WriteLine("请先打开一个零件文档");
                  return "没有打开的文档";
              }

              if (!TryGetTargetPartFromContextSelection(out var swModel) || swModel == null)
              {
                  Debug.WriteLine("未选中可解析的零件对象");
                  Console.WriteLine("请先选中一个对象（面/实体/组件）");
                  return "未选中有效对象";
              }

              // 检查是否为零件文档
              if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
              {
                  Debug.WriteLine("当前文档不是零件");
                  Console.WriteLine("请在零件文档中使用此功能");
                  return "请在零件文档中使用此功能";
              }

              checkk_factor.run(swApp, swModel);
              
              Debug.WriteLine("K因子检查完成");
            
              return "K因子检查完成";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"K因子检查失败：{ex.Message}");
              swApp?.SendMsgToUser($"K因子检查失败：{ex.Message}");
              return $"K因子检查失败：{ex.Message}";
          }
      }

      public string modify_equations()
      {
          return ExecuteContextMenuCommand("modify_equations");
      }

      public string mark_square_tube()
      {
          return ExecuteContextMenuCommand("mark_square_tube");
      }

      public string mark_part_for_deletion()
      {
          return ExecuteContextMenuCommand("mark_part_for_deletion");
      }

      public string mark_painted_part_menu()
      {
          return ExecuteContextMenuCommand("mark_painted_part_menu");
      }

      public string delete_painted_part_menu()
      {
          return ExecuteContextMenuCommand("delete_painted_part_menu");
      }

      public string query_current_part_category_type()
      {
          return ExecuteContextMenuCommand("query_current_part_category_type");
      }

      public string copy_current_sldprt_menu()
      {
          return ExecuteContextMenuCommand("copy_current_sldprt_menu");
      }

      /// <summary>
      /// 将当前右键选中解析到的零件写入拓扑库，并对每个 body 添加一条用户标注。
      /// </summary>
      private bool TryAddTopologyUserLabelsForContextPart(
          string labelCategory,
          string labelValue,
          string labelNote,
          out int labeledCount,
          out string displayPartName,
          out string labeledPartFullPath,
          out string errorMessage)
      {
          labeledCount = 0;
          displayPartName = null;
          labeledPartFullPath = null;
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          ModelDoc2 activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个文档");
              errorMessage = "没有打开的文档";
              return false;
          }

          if (!TryGetTargetPartFromContextSelection(out var targetPart) || targetPart == null)
          {
              swApp.SendMsgToUser("请先选中一个对象（面/实体/组件）");
              errorMessage = "未选中有效对象";
              return false;
          }

          if (targetPart.GetType() != (int)swDocumentTypes_e.swDocPART)
          {
              swApp.SendMsgToUser("请选择零件对象");
              errorMessage = "目标不是零件文档";
              return false;
          }

          string partPath = targetPart.GetPathName();
          if (string.IsNullOrWhiteSpace(partPath))
          {
              swApp.SendMsgToUser("选中的零件尚未保存，请先保存零件");
              errorMessage = "零件未保存";
              return false;
          }

          var graphs = FaceGraphBuilder.BuildGraphs(targetPart);
          if (graphs == null || graphs.Count == 0)
          {
              swApp.SendMsgToUser("无法构建零件拓扑图，标注失败");
              errorMessage = "构建拓扑图失败";
              return false;
          }

          TopologyLabeler.Initialize();
          TopologyDatabase? db = TopologyLabeler.GetDatabase();
          if (db == null)
          {
              swApp.SendMsgToUser("拓扑数据库未初始化，标注失败");
              errorMessage = "拓扑数据库未初始化";
              return false;
          }

          string partName = targetPart.GetTitle();
          List<int> bodyIds = db.UpsertPartWithBodies(partName, partPath, graphs);
          foreach (int bodyId in bodyIds)
          {
              db.AddLabel(bodyId, labelCategory, labelValue, 1.0, labelNote);
              labeledCount++;
          }

          labeledPartFullPath = partPath;
          displayPartName = Path.GetFileNameWithoutExtension(partPath);
          return true;
      }

      /// <summary>
      /// 从拓扑库删除当前右键选中解析到的零件记录（含 bodies、WL、标注等，外键级联）。
      /// </summary>
      private bool TryDeleteTopologyPartDataForContextPart(out string displayPartName, out string errorMessage)
      {
          displayPartName = null;
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          ModelDoc2 activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个文档");
              errorMessage = "没有打开的文档";
              return false;
          }

          if (!TryGetTargetPartFromContextSelection(out var targetPart) || targetPart == null)
          {
              swApp.SendMsgToUser("请先选中一个对象（面/实体/组件）");
              errorMessage = "未选中有效对象";
              return false;
          }

          if (targetPart.GetType() != (int)swDocumentTypes_e.swDocPART)
          {
              swApp.SendMsgToUser("请选择零件对象");
              errorMessage = "目标不是零件文档";
              return false;
          }

          string partPath = targetPart.GetPathName();
          if (string.IsNullOrWhiteSpace(partPath))
          {
              swApp.SendMsgToUser("选中的零件尚未保存，请先保存零件");
              errorMessage = "零件未保存";
              return false;
          }

          TopologyLabeler.Initialize();
          TopologyDatabase? db = TopologyLabeler.GetDatabase();
          if (db == null)
          {
              swApp.SendMsgToUser("拓扑数据库未初始化，删除失败");
              errorMessage = "拓扑数据库未初始化";
              return false;
          }

          int? partId = db.TryGetPartIdByNameAndPath(targetPart.GetTitle(), partPath);
          if (partId == null)
          {
              swApp.SendMsgToUser("拓扑库中无该零件记录");
              errorMessage = "拓扑库中无该零件记录";
              return false;
          }

          db.DeletePartData(partId.Value);
          displayPartName = Path.GetFileNameWithoutExtension(partPath);
          return true;
      }

      /// <summary>
      /// 右键菜单：解析当前或选中组件对应的已保存 .sldprt / .sldasm 路径，不打开目标文档。
      /// </summary>
      private bool TryResolveSldprtPathFromContextSelection(out string filePath, out string errorMessage)
      {
          filePath = string.Empty;
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个文档");
              errorMessage = "没有打开的文档";
              return false;
          }

          if (activeModel.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              filePath = activeModel.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(filePath))
              {
                  swApp.SendMsgToUser("当前零件尚未保存，请先保存");
                  errorMessage = "零件未保存";
                  return false;
              }

              if (!filePath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
              {
                  swApp.SendMsgToUser("当前文档不是 .sldprt 零件");
                  errorMessage = "不是零件文件";
                  return false;
              }

              return true;
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              swApp.SendMsgToUser("请在零件或装配体中选中目标零件/子装配体（面/实体/组件）");
              errorMessage = "文档类型不支持";
              return false;
          }

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n <= 0)
          {
              swApp.SendMsgToUser("请先在装配体中选中目标零件或子装配体（面/实体/组件）");
              errorMessage = "未选中有效对象";
              return false;
          }

          for (int i = 1; i <= n; i++)
          {
              object selObj = swSelMgr.GetSelectedObject6(i, -1);
              var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
              if (comp == null && selObj is Component2 directComp)
              {
                  comp = directComp;
              }

              if (comp == null)
              {
                  IBody2 body = null;
                  if (selObj is Face2 face)
                  {
                      body = (IBody2)face.GetBody();
                  }
                  else if (selObj is IBody2 b)
                  {
                      body = b;
                  }

                  if (body != null)
                  {
                      comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
                  }
              }

              if (comp != null && TryResolveSldprtPathFromComponent(comp, out filePath))
              {
                  return true;
              }
          }

          swApp.SendMsgToUser("请选中已保存的零件(.sldprt)或子装配体(.sldasm)组件");
          errorMessage = "未能从选中项解析到 .sldprt / .sldasm 路径";
          return false;
      }

      private static bool TryResolveSldprtPathFromComponent(Component2 comp, out string filePath)
      {
          filePath = string.Empty;
          if (comp == null)
          {
              return false;
          }

          filePath = comp.GetPathName()?.Trim() ?? string.Empty;
          if (string.IsNullOrEmpty(filePath))
          {
              var loaded = comp.GetModelDoc2() as ModelDoc2;
              filePath = loaded?.GetPathName()?.Trim() ?? string.Empty;
          }

          if (string.IsNullOrEmpty(filePath))
          {
              return false;
          }

          return filePath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
              || filePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
      }

      /// <summary>选中 .sldasm 时，优先使用同目录同名 .sldprt；不存在则导出后再复制。</summary>
      private bool TryEnsureSldprtPathForCopy(string resolvedPath, out string sldprtPath, out string errorMessage)
      {
          sldprtPath = resolvedPath?.Trim() ?? string.Empty;
          errorMessage = null;

          if (string.IsNullOrEmpty(sldprtPath))
          {
              errorMessage = "路径为空";
              return false;
          }

          if (sldprtPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
          {
              return true;
          }

          if (!sldprtPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
          {
              errorMessage = "不是 .sldprt 或 .sldasm 文件";
              swApp?.SendMsgToUser(errorMessage);
              return false;
          }

          string asmPath = sldprtPath;
          string dir = Path.GetDirectoryName(asmPath) ?? string.Empty;
          if (string.IsNullOrEmpty(dir))
          {
              errorMessage = "无法解析子装配体所在目录";
              swApp?.SendMsgToUser(errorMessage);
              return false;
          }

          string baseName = Path.GetFileNameWithoutExtension(asmPath) ?? string.Empty;
          if (string.IsNullOrEmpty(baseName))
          {
              errorMessage = "无法解析子装配体文件名";
              swApp?.SendMsgToUser(errorMessage);
              return false;
          }

          string candidate = Path.Combine(dir, baseName + ".sldprt");
          if (File.Exists(candidate))
          {
              sldprtPath = candidate;
              return true;
          }

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          if (!TryExportSldasmToSldprtInFolder(swApp, asmPath, dir, out string? exportErr))
          {
              errorMessage = exportErr ?? "子装配体导出 SLDPRT 失败";
              swApp.SendMsgToUser(errorMessage);
              return false;
          }

          if (!File.Exists(candidate))
          {
              errorMessage = $"导出后未找到 SLDPRT: {candidate}";
              swApp.SendMsgToUser(errorMessage);
              return false;
          }

          sldprtPath = candidate;
          return true;
      }

      [SolidWorksAddinStudy.Command(2012, "复制当前sldprt", "将当前或选中组件的 sldprt 文件路径放入剪贴板（选中子装配体时先导出或复用同名 SLDPRT）", "copy_current_sldprt_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string CopyCurrentSldprtFromContextMenu()
      {
          try
          {
              StartCancelableCommand();
              if (!TryResolveSldprtPathFromContextSelection(out string sourcePath, out string err))
              {
                  if (!string.IsNullOrEmpty(err))
                  {
                      Debug.WriteLine($"复制当前sldprt失败：{err}");
                  }

                  return err ?? "复制失败";
              }

              if (!File.Exists(sourcePath))
              {
                  string msg = $"源文件不存在: {sourcePath}";
                  swApp?.SendMsgToUser(msg);
                  return msg;
              }

              if (!TryEnsureSldprtPathForCopy(sourcePath, out string sldprtPath, out string ensureErr))
              {
                  if (!string.IsNullOrEmpty(ensureErr))
                  {
                      Debug.WriteLine($"复制当前sldprt失败：{ensureErr}");
                  }

                  return ensureErr ?? "复制失败";
              }

              string resultMsg = null;
              CopySldprtAsDuplicateToClipboard(sldprtPath, msg =>
              {
                  resultMsg = msg;
                  swApp?.SendMsgToUser(msg);
              });
              return resultMsg ?? "复制失败";
          }
          catch (OperationCanceledException)
          {
              swApp?.SendMsgToUser("命令已中止");
              return "命令已中止";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键复制当前sldprt失败：{ex.Message}");
              swApp?.SendMsgToUser($"复制当前sldprt失败：{ex.Message}");
              return $"复制当前sldprt失败：{ex.Message}";
          }
      }

      /// <summary>
      /// 右键菜单：从选中组件读取磁盘路径与文档名，不打开目标 sldprt/sldasm。
      /// </summary>
      private bool TryResolvePaintTargetPathFromContextSelection(out string filePath, out string errorMessage)
      {
          filePath = string.Empty;
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个文档");
              errorMessage = "没有打开的文档";
              return false;
          }

          if (activeModel.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              filePath = activeModel.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(filePath))
              {
                  swApp.SendMsgToUser("当前零件尚未保存，请先保存");
                  errorMessage = "零件未保存";
                  return false;
              }

              return true;
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              swApp.SendMsgToUser("请在零件或装配体中选中目标组件（面/实体/组件）");
              errorMessage = "文档类型不支持";
              return false;
          }

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n <= 0)
          {
              swApp.SendMsgToUser("请先在装配体中选中目标零件或子装配体（面/实体/组件）");
              errorMessage = "未选中有效对象";
              return false;
          }

          for (int i = 1; i <= n; i++)
          {
              object selObj = swSelMgr.GetSelectedObject6(i, -1);
              var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
              if (comp == null && selObj is Component2 directComp)
              {
                  comp = directComp;
              }

              if (comp == null)
              {
                  IBody2 body = null;
                  if (selObj is Face2 face)
                  {
                      body = (IBody2)face.GetBody();
                  }
                  else if (selObj is IBody2 b)
                  {
                      body = b;
                  }

                  if (body != null)
                  {
                      comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
                  }
              }

              if (comp != null && TryResolvePaintTargetPathFromComponent(comp, out filePath))
              {
                  return true;
              }
          }

          swApp.SendMsgToUser("请选中已保存的零件或子装配体组件");
          errorMessage = "未能从选中项解析到 .sldprt / .sldasm 路径";
          return false;
      }

      /// <summary>仅从组件引用读取路径（Component2.GetPathName），不 OpenDoc。</summary>
      private static bool TryResolvePaintTargetPathFromComponent(Component2 comp, out string filePath)
      {
          filePath = string.Empty;
          if (comp == null)
          {
              return false;
          }

          filePath = comp.GetPathName()?.Trim() ?? string.Empty;
          if (string.IsNullOrEmpty(filePath))
          {
              var loaded = comp.GetModelDoc2() as ModelDoc2;
              filePath = loaded?.GetPathName()?.Trim() ?? string.Empty;
          }

          if (string.IsNullOrEmpty(filePath))
          {
              return false;
          }

          return filePath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
              || filePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
      }

      private bool TryMarkPaintedPartForContextSelection(out string message)
      {
          message = string.Empty;
          if (!TryResolvePaintTargetPathFromContextSelection(out string filePath, out string err))
          {
              message = err ?? "标注失败";
              return false;
          }

          PaintedPartVectorStore.Initialize();
          return PaintedPartVectorStore.TryMarkByFilePath(filePath, out message);
      }

      private bool TryDeletePaintedPartForContextSelection(out string message)
      {
          message = string.Empty;
          if (!TryResolvePaintTargetPathFromContextSelection(out string filePath, out string err))
          {
              message = err ?? "删除失败";
              return false;
          }

          PaintedPartVectorStore.Initialize();
          return PaintedPartVectorStore.TryDeleteByFilePath(filePath, out message);
      }

      [SolidWorksAddinStudy.Command(2002, "标注为喷漆件", "按选中组件路径与文档名写入喷漆件向量库（不打开目标文档）", "mark_painted_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkPaintedPartMenuCore()
      {
          try
          {
              if (!TryMarkPaintedPartForContextSelection(out string msg))
              {
                  swApp?.SendMsgToUser(msg);
                  return msg;
              }

              Debug.WriteLine(msg);
              swApp?.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键标注喷漆件失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键标注喷漆件失败：{ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2011, "删除喷漆件标注", "按选中组件路径从喷漆件向量库删除记录（不打开目标文档）", "delete_painted_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string DeletePaintedPartMenuCore()
      {
          try
          {
              if (!TryDeletePaintedPartForContextSelection(out string msg))
              {
                  swApp?.SendMsgToUser(msg);
                  return msg;
              }

              Debug.WriteLine(msg);
              swApp?.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键删除喷漆件标注失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键删除喷漆件标注失败：{ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2007, "标注为方管", "将当前选中对象对应零件标注为方管（用于拓扑识别）", "mark_square_tube", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkSquareTubeCore()
      {
          try
          {
              if (!TryAddTopologyUserLabelsForContextPart("零件类别", "方管", "右键手工标注", out int labeledCount, out string displayName, out string labeledFullPath, out string err))
              {
                  return err;
              }

              string msg = $"已标注方管: {displayName}，Body 数={labeledCount}";
              Debug.WriteLine(msg);

              // 与「修改方程式」一致：在标注流程内已解析到的零件路径关闭文档，勿再次读选择集（BuildGraphs 等会清空选择）。
              if (!string.IsNullOrWhiteSpace(labeledFullPath))
              {
                  try
                  {
                      swApp.CloseDoc(labeledFullPath);
                  }
                  catch (Exception closeEx)
                  {
                      Debug.WriteLine($"标注方管后关闭零件文档失败：{closeEx.Message}");
                  }
              }

              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键标注方管失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键标注方管失败：{ex.Message}");
              return $"右键标注方管失败：{ex.Message}";
          }
      }

      /// <summary>
      /// 与 HTTP 桥 <c>QueryCurrentPartCategoryTypeBridge</c> 同源逻辑；注册后可通过 <c>list_commands</c> / <c>execute_command</c>（commandName=<c>query_current_part_category_type</c>）执行。返回与 BOM「类别」列一致的分类及可选拓扑库用户标注。
      /// </summary>
      [SolidWorksAddinStudy.Command(2010, "查询零件类别", "与 BOM「类别」列一致（钣金件/管件/其他等）；并提示拓扑库用户标注。零件窗口用活动文档，装配体须选中零件上的对象", "query_current_part_category_type", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string QueryCurrentPartCategoryTypeCommand()
      {
          try
          {
              var r = QueryCurrentPartCategoryTypeBridge();
              if (!r.Success)
              {
                  swApp?.SendMsgToUser(r.Message ?? "查询失败");
                  return r.Message ?? "查询失败";
              }

              string bomCat = string.IsNullOrEmpty(r.PartCategoryType) ? "(空)" : r.PartCategoryType!;
              string dim = string.IsNullOrEmpty(r.BomPartDimensionDisplay) ? "" : $"规格: {r.BomPartDimensionDisplay}；";
              string topo = string.IsNullOrEmpty(r.TopologyAnnotatedPartCategory)
                  ? ""
                  : $"拓扑库标注: {r.TopologyAnnotatedPartCategory}；";
              string reg = r.TopologyPartRegistered == true ? "已建档" : "未建档";
              string name = r.ResolvedPartName ?? "";
              string msg = $"{dim}BOM类别: {bomCat}；{topo}拓扑库: {reg}；{name}";
              Debug.WriteLine(msg);
              swApp?.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"查询零件类别失败：{ex.Message}");
              swApp?.SendMsgToUser($"查询失败：{ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2009, "从拓扑库删除零件", "删除拓扑库中当前零件及其 bodies、WL 结果与用户标注（级联）", "mark_part_for_deletion", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkPartForDeletionCore()
      {
          try
          {
              if (!TryDeleteTopologyPartDataForContextPart(out string displayName, out string err))
              {
                  return err;
              }

              string msg = $"已从拓扑库删除: {displayName}";
              Debug.WriteLine(msg);
              swApp.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键从拓扑库删除失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键从拓扑库删除失败：{ex.Message}");
              return $"右键从拓扑库删除失败：{ex.Message}";
          }
      }

      [SolidWorksAddinStudy.Command(2005, "实体修改方程式", "修改当前选中对象相关零件的方程式", "modify_equations", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ModifyEquationsCore()
      {
          try
          {
              Debug.WriteLine("开始修改方程式");
              if (swApp == null)
              {
                  Debug.WriteLine("SolidWorks 未初始化");
                  return "SolidWorks 未初始化";
              }

              var acswModel = (ModelDoc2)swApp.ActiveDoc;
              if (acswModel == null)
              {
                  Debug.WriteLine("没有打开的文档");
                  swApp.SendMsgToUser("请先打开一个文档");
                  return "没有打开的文档";
              }

              var parts = CollectSelectedPartDocuments(acswModel);
              if (parts.Count == 0)
              {
                  Debug.WriteLine("未选中有效对象或无法解析为零件");
                  swApp.SendMsgToUser("请在零件或装配体中选中一个或多个对象（面/实体/组件等，装配体中需能解析到零件文档）");
                  return "未选中实体";
              }

              Debug.WriteLine($"目标零件数: {parts.Count}");
              return EquationModifier.ModifyEquationsForParts(swApp, parts);
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"修改方程式失败：{ex.Message}");
              swApp?.SendMsgToUser($"修改方程式失败：{ex.Message}");
              return $"修改方程式失败：{ex.Message}";
          }
      }

      private string ExecuteContextMenuCommand(string commandName)
      {
          try
          {
              bool ok = ExecuteCommandByName(commandName, CommandSource.ContextMenu);
              if (!ok)
              {
                  string msg = $"未找到右键命令: {commandName}";
                  Debug.WriteLine(msg);
                  swApp?.SendMsgToUser(msg);
                  return msg;
              }
              return "ok";
          }
          catch (Exception ex)
          {
              string msg = $"右键命令执行失败: {commandName}, {ex.Message}";
              Debug.WriteLine(msg);
              swApp?.SendMsgToUser(msg);
              return msg;
          }
      }

      /// <summary>
          /// 从当前多选对象中收集不重复的零件文档（支持面、实体、组件等）。
      /// </summary>
      private static List<ModelDoc2> CollectSelectedPartDocuments(ModelDoc2 activeDoc)
      {
          var result = new List<ModelDoc2>();
          var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
          var swApp = AddinStudy.GetSwApp();

          void TryAdd(ModelDoc2? partDoc)
          {
              if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
              {
                  return;
              }

              string key = partDoc.GetPathName();
              if (string.IsNullOrEmpty(key))
              {
                  key = partDoc.GetTitle();
              }

              if (seen.Add(key))
              {
                  result.Add(partDoc);
              }
          }

          ModelDoc2? EnsurePartDocVisible(Component2 comp)
          {
              return EnsurePartDocVisibleFromComponent(swApp, comp);
          }

          var swSelMgr = (SelectionMgr)activeDoc.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n <= 0)
          {
              return result;
          }

          if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              bool anySelection = false;
              for (int i = 1; i <= n; i++)
              {
                  object selObj = swSelMgr.GetSelectedObject6(i, -1);
                  if (selObj != null)
                  {
                      anySelection = true;
                      break;
                  }
              }

              if (anySelection)
              {
                  TryAdd(activeDoc);
              }

              return result;
          }

          if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              for (int i = 1; i <= n; i++)
              {
                  object selObj = swSelMgr.GetSelectedObject6(i, -1);
                  var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
                  if (comp == null && selObj is Component2 directComp)
                  {
                      comp = directComp;
                  }

                  // 优先按组件解析（支持装配体树/组件选择，不限于面）
                  if (comp != null)
                  {
                      var partModelFromComp = EnsurePartDocVisible(comp);
                      TryAdd(partModelFromComp);
                      continue;
                  }

                  IBody2 body = null;
                  if (selObj is Face2 face)
                  {
                      body = (IBody2)face.GetBody();
                  }
                  else if (selObj is IBody2 b)
                  {
                      body = b;
                  }

                  if (body == null)
                  {
                      continue;
                  }

                  comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
                  var partModel = comp == null ? null : EnsurePartDocVisible(comp);
                  TryAdd(partModel);
              }
          }

          return result;
      }

       public (ModelDoc2,IBody2) get_select_body(ModelDoc2 swModel)
       {
           try
           {
               var swSelMgr = (SelectionMgr)swModel.SelectionManager;
               
               // 检查是否有选中对象
               if (swSelMgr.GetSelectedObjectCount2(-1) <= 0)
               {
                   Debug.WriteLine("没有选中任何对象");
                   return (null, null);
               }
               
               var selObj = swSelMgr.GetSelectedObject6(1, -1);
               if (selObj == null)
               {
                   Debug.WriteLine("无法获取选中对象");
                   return (null, null);
               }
               
               Face2 face = null;
               IBody2 body = null;
               
               // 尝试从选中的对象获取面和实体
               if (selObj is Face2)
               {
                   face = (Face2)selObj;
                   body = (IBody2)face.GetBody();
               }
               else if (selObj is IBody2)
               {
                   body = (IBody2)selObj;
               }
               else
               {
                   Debug.WriteLine($"选中的对象类型不支持: {selObj.GetType().Name}");
                   return (null, null);
               }
               
               if (body == null)
               {
                   Debug.WriteLine("无法获取实体对象");
                   return (null, null);
               }
               
               // 如果是装配体，需要获取零件文档
               if (swModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
               {
                   var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(1, -1);
                   if (comp != null)
                   {
                       var partModel = (ModelDoc2)comp.GetModelDoc2();
                       if (partModel != null)
                       {
                           Console.WriteLine($"从装配体获取零件文档: {partModel.GetTitle()}");
                           return (partModel, body);
                       }
                   }
                   Console.WriteLine("无法从装配体获取零件文档");
                   return (null, null);
               }

               Console.WriteLine(body.Name);
               return (swModel, body);
           }
           catch (Exception ex)
           {
               Debug.WriteLine($"get_select_body 错误: {ex.Message}");
               return (null, null);
           }
       }

        /// <summary>
        /// 注册所有 <see cref="CommandSource.ContextMenu"/> 命令到 SW 图形区右键菜单。
        /// </summary>
        public void PopupMenuInitialize()
        {
            try
            {
                if (swApp == null)
                {
                    Debug.WriteLine("SolidWorks 未初始化");
                    return;
                }

                var type = GetType();
                var contextMenuMethods = _commandRegistry.Values
                    .Select(method => new { Method = method, Attr = method.GetCustomAttribute<CommandAttribute>() })
                    .Where(x => x.Attr != null && x.Attr.Source == CommandSource.ContextMenu)
                    .OrderBy(x => x.Attr!.Id)
                    .ToList();

                foreach (var entry in contextMenuMethods)
                {
                    var attr = entry.Attr!;
                    var method = entry.Method;

                    if (type.GetMethod(attr.LocalizedName, BindingFlags.Public | BindingFlags.Instance) == null)
                    {
                        Debug.WriteLine($"[实体右键菜单] 跳过 {attr.LocalizedName}：无 public 回调方法");
                        continue;
                    }

                    int[] docTypes = attr.DocumentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
                    int[] partAsmDocTypes = docTypes
                        .Where(t => t != (int)swDocumentTypes_e.swDocDRAWING)
                        .ToArray();
                    if (partAsmDocTypes.Length > 0)
                    {
                        RegisterContextMenuForCommonSelections(attr.Name, attr.LocalizedName, partAsmDocTypes);
                    }

                    if (docTypes.Contains((int)swDocumentTypes_e.swDocDRAWING))
                    {
                        RegisterDrawingContextMenu(attr.Name, attr.LocalizedName);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[实体右键菜单] 初始化失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 工程图图形区右键：选中视图或任意空白/对象（selectType -1）。
        /// </summary>
        private void RegisterDrawingContextMenu(string menuText, string callbackName)
        {
            int docType = (int)swDocumentTypes_e.swDocDRAWING;
            int[] selectTypes =
            {
                (int)swSelectType_e.swSelDRAWINGVIEWS,
                -1,
            };

            foreach (int selectType in selectTypes)
            {
                swApp.AddMenuPopupItem2(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
            }
        }

        private void RegisterContextMenuForCommonSelections(string menuText, string callbackName, int[] documentTypes)
        {
            int[] docTypes = documentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
            if (docTypes.Length == 0)
            {
                docTypes = new[]
                {
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                };
            }

            int[] selectTypes =
            {
                (int)swSelectType_e.swSelFACES,
                (int)swSelectType_e.swSelSOLIDBODIES,
                (int)swSelectType_e.swSelCOMPONENTS,
            };

            foreach (int docType in docTypes)
            {
                foreach (int selectType in selectTypes)
                {
                    swApp.AddMenuPopupItem2(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
                }
            }
        }

    }
}