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
using System.Text.RegularExpressions;
using System.Windows.Forms;
using tools;
using SolidWorksAddinStudy.Services;
using SolidWorksAddinStudy.UI;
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

      public string opendwg()
      {
          return ExecuteContextMenuCommand("opendwg");
      }

      public string close_delete_drw()
      {
          return ExecuteContextMenuCommand("close_delete_drw");
      }

      public string open_dwg_folder_menu()
      {
          return ExecuteContextMenuCommand("open_dwg_folder_menu");
      }

      public string dimension_bends()
      {
          return ExecuteContextMenuCommand("dimension_bends");
      }

      public string dimension_selected_view_overall_size()
      {
          return ExecuteContextMenuCommand("dimension_selected_view_overall_size");
      }

      public string dimension_thread_holes()
      {
          return ExecuteContextMenuCommand("dimension_thread_holes");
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

      public string asmnewdrw_menu()
      {
          return ExecuteContextMenuCommand("asmnewdrw_menu");
      }

      public string export_drw_to_pdf()
      {
          return ExecuteContextMenuCommand("export_drw_to_pdf");
      }

      public string add_drw_info_table()
      {
          return ExecuteContextMenuCommand("add_drw_info_table");
      }

      [SolidWorksAddinStudy.Command(2001, "实体新建工程图", "从装配体选中组件打开零件并创建工程图（钣金流程；右键 newdrw）", "new_drw_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private void NewDrwFromContextMenu()
      {
          CreateDrawingFromSelectedPartWithLegacyFlow();
      }

      [SolidWorksAddinStudy.Command(2006, "新建cnc图纸", "为当前零件/装配体创建工程图并添加视图", "new_drw_cnc_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, Source = CommandSource.ContextMenu)]
      private void NewDrwCncFromContextMenu()
      {
          CreateDrawingFromSelectedPartWithNewFlow();
      }

      [SolidWorksAddinStudy.Command(2019, "新建装配体工程图", "为当前装配体创建工程图并添加视图和 BOM 表；选中子装配体时对该子装配体出图（同工具栏命令 1008）", "asmnewdrw_menu", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu, ShowOnBlankSelection = true)]
      private string AsmNewDrwFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null)
          {
              swApp.SendMsgToUser("请先打开一个装配体文档");
              return "没有打开的文档";
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              swApp.SendMsgToUser("请在装配体文档中使用「新建装配体工程图」");
              return "文档类型不支持";
          }

          if (!TryExecuteCommandById(1008, out string errorMessage))
          {
              Debug.WriteLine($"新建装配体工程图失败：{errorMessage}");
              swApp.SendMsgToUser($"新建装配体工程图失败：{errorMessage}");
              return errorMessage;
          }

          return "ok";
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

          // new_drw_menu（2001）只收集零件/组件，绝不涉及装配体本身
          var selectedParts = CollectSelectedPartDocumentsExcludingAssembly(activeModel);
          if (selectedParts.Count == 0)
          {
              // 零件模式下没选中对象时，直接用零件自身
              if (activeModel.GetType() == (int)swDocumentTypes_e.swDocPART)
              {
                  targetPart = activeModel;
              }
              else
              {
                  swApp.SendMsgToUser("请先在零件或装配体中选中一个组件");
                  return false;
              }
          }
          else
          {
              targetPart = selectedParts[0];
          }

          if (string.IsNullOrWhiteSpace(targetPart.GetPathName()))
          {
              swApp.SendMsgToUser("选中的零件尚未保存，请先保存零件");
              targetPart = null;
              return false;
          }

          // 确保零件处于非平板型配置（TS调用时零件可能已打开且处于平板型配置）
          EnsurePartInDefaultNonFlatPatternConfig(targetPart);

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
                  int docType = path.EndsWith(".SLDASM", StringComparison.OrdinalIgnoreCase)
                      ? (int)swDocumentTypes_e.swDocASSEMBLY
                      : (int)swDocumentTypes_e.swDocPART;
                  try
                  {
                      int errors = 0;
                      int warnings = 0;
                      partDoc = swApp.OpenDoc6(
                          path,
                          docType,
                          (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                          "",
                          ref errors,
                          ref warnings) as ModelDoc2;
                  }
                  catch (Exception ex)
                  {
                      Debug.WriteLine($"打开文档失败: {path}, {ex.Message}");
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

      private string? TryGetActiveAssemblyPathForRecording()
      {
          if (swApp == null)
          {
              return null;
          }

          var activeModel = (ModelDoc2)swApp.ActiveDoc;
          if (activeModel == null || activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              return null;
          }

          string path = activeModel.GetPathName()?.Trim() ?? "";
          if (string.IsNullOrWhiteSpace(path))
          {
              return null;
          }

          try
          {
              return File.Exists(path) ? Path.GetFullPath(path) : path;
          }
          catch
          {
              return path;
          }
      }

      private string? TryGetSelectedSolidBodyName(ModelDoc2 partModel)
      {
          try
          {
              var (_, body) = get_select_body(partModel);
              string? name = body?.Name?.Trim();
              return string.IsNullOrWhiteSpace(name) ? null : name;
          }
          catch
          {
              return null;
          }
      }

      private void CreateDrawingFromSelectedPartWithLegacyFlow()
      {
          var sw = System.Diagnostics.Stopwatch.StartNew();
          try
          {
              // 须在打开/激活零件文档之前读取，否则 ActiveDoc 已变为零件
              string? assemblyPath = TryGetActiveAssemblyPathForRecording();

              if (!TryGetTargetPartFromContextSelection(out var targetPart))
                  return;

              // 确保零件处于非平板型配置，避免视图引用平板型配置导致 benddim 每次都要切配置
              EnsurePartInDefaultNonFlatPatternConfig(targetPart);

              add_name2info.run(targetPart);
              string? selectedBodyName = TryGetSelectedSolidBodyName(targetPart);
              New_drw.run(swApp, targetPart, bodyName: selectedBodyName);
              sw.Stop();
              Console.WriteLine($"[CreateDrawingFromSelectedPartWithLegacyFlow] 完成，零件={targetPart.GetTitle()}，耗时={sw.ElapsedMilliseconds}ms");
              PartDrawingStatusSync.AfterHasSlddrwCreated(
                  targetPart.GetPathName()?.Trim() ?? string.Empty,
                  null);
              PartDrawingStatusSync.AfterDrawingCheckIssue(
                  targetPart.GetPathName()?.Trim() ?? string.Empty,
                  New_drw.LastCheckErrorForStatus,
                  null);
          }
          catch (Exception ex)
          {
              sw.Stop();
              Debug.WriteLine($"右键新建工程图(New_drw)失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键新建工程图失败：{ex.Message}");
          }
      }

      /// <summary>如果零件是钣金且当前处于平板型配置，切到第一个非平板型配置（避免 benddim 每次都要切换配置）。</summary>
      private static void EnsurePartInDefaultNonFlatPatternConfig(ModelDoc2 partModel)
      {
          if (partModel == null) return;
          if (partModel.GetType() != (int)swDocumentTypes_e.swDocPART) return;

          string[] configNames = partModel.GetConfigurationNames() as string[] ?? Array.Empty<string>();
          string current = swApp?.GetActiveConfigurationName(partModel.GetPathName() ?? "") ?? "";

          // 已是"默认"或非平板型配置，无需切换
          if (!current.EndsWith("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase)) return;

          // 找到第一个非平板型配置
          foreach (var cfg in configNames)
          {
              if (!cfg.EndsWith("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase))
              {
                  Console.WriteLine($"[CreateDrawingFromSelectedPartWithLegacyFlow] 零件「{partModel.GetTitle()}」当前配置={current}，切换到={cfg}");
                  try
                  {
                      partModel.ShowConfiguration2(cfg);
                      partModel.EditRebuild3();
                  }
                  catch { }
                  return;
              }
          }
          Console.WriteLine($"[CreateDrawingFromSelectedPartWithLegacyFlow] 零件「{partModel.GetTitle()}」仅有平板型配置，跳过");
      }

      private void CreateDrawingFromSelectedPartWithNewFlow()
      {
          try
          {
              // 不传入装配体上下文，避免在创建零件工程图时被装配体路径影响
              string? assemblyPath = TryGetActiveAssemblyPathForRecording();
              if (!TryGetTargetPartFromContextSelection(out var targetPart))
                  return;

              New_drw_cnc.run(swApp, targetPart);
              PartDrawingStatusSync.AfterHasSlddrwCreated(
                  targetPart.GetPathName()?.Trim() ?? string.Empty,
                  assemblyPath);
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

      [SolidWorksAddinStudy.Command(2003, "实体导出STEP", "导出当前选中实体为 STEP 并复制到剪贴板（可在资源管理器中粘贴）", "export_selected_to_step", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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
              if (string.IsNullOrWhiteSpace(currentDirectory))
              {
                  throw new InvalidOperationException("无法获取零件所在目录");
              }

              string outputPath = one2step.ShouldUsePipeStepOutputFolder(fullPath)
                  ? one2step.GetExpectedStepOutputPath(fullPath)
                      ?? throw new InvalidOperationException("无法获取方管 STEP 输出路径")
                  : Path.Combine(currentDirectory, "step", $"{partname}.STEP");
              string? outputDirectory = Path.GetDirectoryName(outputPath);
              
              if (string.IsNullOrWhiteSpace(outputDirectory))
              {
                  throw new InvalidOperationException("无法获取 STEP 输出目录");
              }

              if (!Directory.Exists(outputDirectory))
              {
                  Directory.CreateDirectory(outputDirectory);
              }

              // 导出前清空选择集，避免零件文档中“按当前选中面”仅导出局部几何
              swModel.ClearSelection2(true);
              clear_thread_hole_near_countersink.Run(swModel, partname, "body_context_menu");
              one2step.ClearLastExportedPaths();
              int result = one2step.SaveStepAsAp214(swModel, outputPath, swApp);
              
              Debug.WriteLine($"STEP导出结果: {result}, 路径: {outputPath}");
              if (one2step.LastExportedPaths.Count > 0)
              {
                  NotifyStepExportedToClipboard();
                  return $"STEP文件已导出并复制到剪贴板: {outputPath}";
              }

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

      public string face_shortest_edge_rects()
      {
          return ExecuteContextMenuCommand("face_shortest_edge_rects");
      }

      public string create_square_tube_slot()
      {
          return CreateSquareTubeSlotFromContextMenu();
      }

      public string fillet_thickness_lines_r3()
      {
          return ExecuteContextMenuCommand("fillet_thickness_lines_r3");
      }

      public string delete_dangling_annotations()
      {
          return ExecuteContextMenuCommand("delete_dangling_annotations");
      }

      public string mark_square_tube()
      {
          return MarkPartCategoryWithValue("方管");
      }

      public string mark_machining_part()
      {
          return MarkPartCategoryWithValue("机加件");
      }

      public string mark_other_part()
      {
          return MarkPartCategoryWithValue("其他");
      }

      public string mark_purchased_part()
      {
          return MarkPartCategoryWithValue("外购件");
      }

      public string mark_whole_machine_assembly()
      {
          return MarkWholeMachineAssemblyFromContextMenu();
      }

      public string mark_assembly_unit()
      {
          return MarkAssemblyUnitFromContextMenu();
      }

      public string clear_assembly_unit()
      {
          return ClearAssemblyUnitFromContextMenu();
      }

      public string append_assembly_quantity()
      {
          return AppendAssemblyQuantityFromContextMenu();
      }

      public string mark_part_category()
      {
          return ExecuteContextMenuCommand("mark_part_category");
      }

      public string register_topology_part_menu()
      {
          return ExecuteContextMenuCommand("register_topology_part_menu");
      }

      public string delete_part_category_label()
      {
          return ExecuteContextMenuCommand("delete_part_category_label");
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

      public string query_painted_part_menu()
      {
          return ExecuteContextMenuCommand("query_painted_part_menu");
      }

      public string calculate_part_quantity_menu()
      {
          return ExecuteContextMenuCommand("calculate_part_quantity_menu");
      }

      public string query_current_part_category_type()
      {
          return ExecuteContextMenuCommand("query_current_part_category_type");
      }

      public string copy_current_sldprt_menu()
      {
          return ExecuteContextMenuCommand("copy_current_sldprt_menu");
      }

      public string open_part_folder_menu()
      {
          return ExecuteContextMenuCommand("open_part_folder_menu");
      }

      public string open_plugin_log_menu()
      {
          return ExecuteContextMenuCommand("open_plugin_log_menu");
      }

      [SolidWorksAddinStudy.Command(2026, "打开插件日志", "用记事本打开 plugin_runtime_log.txt（Console 镜像日志）", "open_plugin_log_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false, Source = CommandSource.ContextMenu, ShowOnBlankSelection = true)]
      private string OpenPluginLogFromContextMenu()
      {
          try
          {
              string logPath = SolidWorksAddinStudy.Services.PluginRuntimeLog.LogFilePath;
              if (!File.Exists(logPath))
              {
                  swApp?.SendMsgToUser("插件日志文件尚不存在，可能插件刚启动还未写入。路径：" + logPath);
                  return "日志不存在: " + logPath;
              }

              Process.Start(new ProcessStartInfo
              {
                  FileName = "notepad.exe",
                  Arguments = $"\"{logPath}\"",
                  UseShellExecute = true
              });
              Debug.WriteLine($"已打开插件日志: {logPath}");
              return "ok";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"打开插件日志失败: {ex.Message}");
              swApp?.SendMsgToUser($"打开插件日志失败: {ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2027, "导出工程图PDF", "将当前工程图导出为 PDF 并复制到剪贴板", "export_drw_to_pdf", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
      private string ExportDrwToPdfFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              var swModel = (ModelDoc2)swApp.ActiveDoc;
              if (swModel == null)
              {
                  swApp.SendMsgToUser("请先打开一个工程图文档");
                  return "没有打开的文档";
              }

              string drwPath = swModel.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(drwPath) || !drwPath.EndsWith(".slddrw", StringComparison.OrdinalIgnoreCase) || !File.Exists(drwPath))
              {
                  swApp.SendMsgToUser("请保存当前工程图后再导出");
                  return "无效的工程图路径";
              }

              string pdfPath = Path.Combine(
                  Path.GetDirectoryName(drwPath) ?? string.Empty,
                  Path.GetFileNameWithoutExtension(drwPath) + ".pdf");

              int saveErrors = 0;
              int saveWarnings = 0;
              bool saveOk = swModel.Extension.SaveAs(
                  pdfPath,
                  (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                  (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                  null,
                  ref saveErrors,
                  ref saveWarnings);

              if (!saveOk || saveErrors != 0 || !File.Exists(pdfPath))
              {
                  string msg = $"导出 PDF 失败: saveOk={saveOk}, errors={saveErrors}, warnings={saveWarnings}";
                  swApp.SendMsgToUser(msg);
                  return msg;
              }

              if (!TryCopyFilePathsToClipboard(new[] { pdfPath }, out string? clipboardError))
              {
                  string msg = $"PDF 已导出到 {pdfPath}，但复制到剪贴板失败: {clipboardError}";
                  swApp.SendMsgToUser(msg);
                  return msg;
              }

              string fileName = Path.GetFileName(pdfPath);
              swApp.SendMsgToUser($"已导出并复制到剪贴板: {fileName}");
              return "ok";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"导出工程图 PDF 失败: {ex.Message}");
              swApp?.SendMsgToUser($"导出工程图 PDF 失败: {ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2039, "添加信息表", "为当前工程图添加/重建右下角零件信息表（newdrw「添加表格」同口径，不重建视图/标注）", "add_drw_info_table", (int)swDocumentTypes_e.swDocDRAWING, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
      private string AddDrwInfoTableFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              var drawingModel = (ModelDoc2)swApp.ActiveDoc;
              if (drawingModel == null || drawingModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
              {
                  swApp.SendMsgToUser("请先打开一个工程图文档");
                  return "没有打开的工程图";
              }

              string drwPath = drawingModel.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(drwPath) || !File.Exists(drwPath))
              {
                  swApp.SendMsgToUser("请先保存当前工程图再添加信息表");
                  return "工程图未保存";
              }

              if (!drw2dwg.TryGetReferencedDocument(drawingModel, out ModelDoc2 partDoc) || partDoc == null)
              {
                  swApp.SendMsgToUser("无法从当前工程图解析引用零件（空图纸或无模型视图）");
                  return "解析引用零件失败";
              }

              string? error = New_drw.AddDrawingInfoTables(swApp, partDoc, drawingModel, null);
              if (!string.IsNullOrWhiteSpace(error))
              {
                  swApp.SendMsgToUser($"添加信息表失败：{error}");
                  return error;
              }

              return "ok";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"添加信息表右键命令失败: {ex.Message}");
              swApp?.SendMsgToUser($"添加信息表失败: {ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2040, "计算零件数量", "数选中零件/子装配体在装配体中的数量（刷新模型 BOM「数量」列同源算法），并列出数量来源（实例父链、压缩实例单列）", "calculate_part_quantity_menu", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string CalculatePartQuantityFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              var activeModel = (ModelDoc2)swApp.ActiveDoc;
              if (activeModel == null)
              {
                  swApp.SendMsgToUser("请先打开装配体文档");
                  return "没有打开的文档";
              }

              if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
              {
                  swApp.SendMsgToUser("请在装配体中选中零件/子装配体后使用");
                  return "当前文档不是装配体";
              }

              if (string.IsNullOrEmpty(activeModel.GetPathName()?.Trim()))
              {
                  swApp.SendMsgToUser("请先保存装配体文件");
                  return "装配体未保存";
              }

              // 右键时 SW 会临时选中目标组件；取第一个选中组件的叶子名作为 BOM 匹配关键字
              var selMgr = (SelectionMgr)activeModel.SelectionManager;
              int count = selMgr.GetSelectedObjectCount2(-1);
              string keyword = string.Empty;
              for (int i = 1; i <= count && keyword.Length == 0; i++)
              {
                  var comp = selMgr.GetSelectedObjectsComponent3(i, -1)
                      ?? selMgr.GetSelectedObject6(i, -1) as Component2;
                  keyword = comp == null ? string.Empty : GetComponentBaseName(comp).Trim();
              }

              if (keyword.Length == 0)
              {
                  swApp.SendMsgToUser("请先选中零件/子装配体（面/实体/组件）");
                  return "未选中有效组件";
              }

              // 快路径：读最近一次「刷新模型」的项目快照（不重建 BOM，秒级）；无快照才实时采集
              string assemblyPath = activeModel.GetPathName()?.Trim() ?? "";
              var snapshotRows = new List<TaskPaneBomPartRow>();
              foreach (PartStatusInfo p in PartStatusProjectStore.LoadSnapshot(assemblyPath))
              {
                  if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                  {
                      continue;
                  }

                  snapshotRows.Add(new TaskPaneBomPartRow
                  {
                      PartName = p.PartName ?? string.Empty,
                      PartType = p.PartType ?? string.Empty,
                      Dimension = p.Dimension ?? string.Empty,
                      Quantity = p.Quantity ?? string.Empty,
                      PartPath = p.PartPath ?? string.Empty,
                  });
              }

              bool calcOk;
              string calcErr;
              asm2bom.PartQuantityCalcResult calc;
              if (snapshotRows.Count > 0)
              {
                  calcOk = asm2bom.TryBuildPartQuantityFromBomRows(
                      activeModel,
                      assemblyPath,
                      keyword,
                      snapshotRows,
                      out calc,
                      out calcErr,
                      "snapshot");
              }
              else
              {
                  calcOk = asm2bom.TryCalculatePartQuantityLikeRefreshModel(
                      swApp,
                      activeModel,
                      keyword,
                      out calc,
                      out calcErr);
              }

              if (!calcOk)
              {
                  swApp.SendMsgToUser(calcErr);
                  return calcErr;
              }

              string text = BuildPartQuantitySourceText(calc);
              swApp.SendMsgToUser2(
                  text,
                  (int)swMessageBoxIcon_e.swMbInformation,
                  (int)swMessageBoxBtn_e.swMbOk);
              return text;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键计算零件数量失败：{ex.Message}");
              swApp?.SendMsgToUser($"计算零件数量失败：{ex.Message}");
              return ex.Message;
          }
      }

      /// <summary>计算零件数量结果的弹窗/输出文本（含数量来源明细；实例过多时截断）。</summary>
      private static string BuildPartQuantitySourceText(asm2bom.PartQuantityCalcResult calc)
      {
          var sb = new System.Text.StringBuilder();
          int liveTotal = calc.Sources.Sum(s => s.LiveInstancePaths.Count);
          int suppressedTotal = calc.Sources.Sum(s => s.SuppressedInstancePaths.Count);
          string rowSourceText = calc.RowSource == "snapshot"
              ? "数量取自最近一次刷新模型快照；若刚改过模型请先刷新"
              : "已实时重建 BOM";
          sb.AppendLine($"「{calc.Keyword}」BOM 数量合计 {calc.TotalQuantity}（刷新模型同源，{(calc.ExactMatch ? "精确同名" : "包含匹配")}）");
          sb.AppendLine($"来源 {calc.Sources.Count} 行 · 装配树未压缩实例 {liveTotal} 处 · 压缩 {suppressedTotal} 处（{rowSourceText}）");
          const int maxInstancesPerSource = 40;
          for (int i = 0; i < calc.Sources.Count; i++)
          {
              var s = calc.Sources[i];
              sb.AppendLine();
              sb.AppendLine($"[{i + 1}] {s.PartName} × {s.QuantityText}（{s.Category}；{s.Dimension}）");
              if (!string.IsNullOrWhiteSpace(s.PartPath))
              {
                  sb.AppendLine($"    {s.PartPath}");
              }

              if (s.LiveInstancePaths.Count == 0)
              {
                  sb.AppendLine("    （装配树未找到未压缩实例，数量可能来自整机放大）");
                  continue;
              }

              sb.AppendLine($"    来源实例 {s.LiveInstancePaths.Count} 处：");
              for (int j = 0; j < s.LiveInstancePaths.Count; j++)
              {
                  if (j >= maxInstancesPerSource)
                  {
                      sb.AppendLine($"    ……其余 {s.LiveInstancePaths.Count - maxInstancesPerSource} 处略（可走桥接 calculate_part_quantity 看全量）");
                      break;
                  }

                  sb.AppendLine($"    {j + 1}. {s.LiveInstancePaths[j]}");
              }

              if (s.SuppressedInstancePaths.Count > 0)
              {
                  sb.AppendLine($"    压缩实例 {s.SuppressedInstancePaths.Count} 处（不计入 BOM 数量）");
              }
          }

          return sb.ToString();
      }

      [SolidWorksAddinStudy.Command(2022, "打开零件文件夹", "在资源管理器中打开当前或选中零件/子装配体所在目录并定位对应文件", "open_part_folder_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false, Source = CommandSource.ContextMenu, ShowOnBlankSelection = true)]
      private string OpenPartFolderFromContextMenu()
      {
          if (!TryResolveDocFolderPathFromContextSelection(out string filePath, out string err))
          {
              return err ?? "失败";
          }

          string folder = Path.GetDirectoryName(filePath) ?? string.Empty;
          if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
          {
              swApp?.SendMsgToUser("无法定位文档所在文件夹");
              return "无法定位文件夹";
          }

          try
          {
              Process.Start(new ProcessStartInfo
              {
                  FileName = "explorer.exe",
                  Arguments = $"/select,\"{filePath}\"",
                  UseShellExecute = true
              });
              Debug.WriteLine($"已打开文档文件夹并定位文件: {filePath}");
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"打开文档文件夹失败: {ex.Message}");
              swApp?.SendMsgToUser($"打开文件夹失败: {ex.Message}");
              return ex.Message;
          }

          return "ok";
      }

      /// <summary>
      /// 右键菜单：解析当前或选中组件对应的已保存 .sldprt / .sldasm 路径，不打开目标文档；由资源管理器定位该文件。
      /// 装配体中无选中时回退到当前装配体文件所在目录。
      /// </summary>
      private bool TryResolveDocFolderPathFromContextSelection(out string filePath, out string errorMessage)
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
              swApp.SendMsgToUser("请在零件或装配体中使用此命令");
              errorMessage = "文档类型不支持";
              return false;
          }

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n > 0)
          {
              return TryResolvePaintTargetPathFromContextSelection(out filePath, out errorMessage);
          }

          filePath = activeModel.GetPathName()?.Trim() ?? string.Empty;
          if (string.IsNullOrEmpty(filePath))
          {
              swApp.SendMsgToUser("当前装配体尚未保存，请先保存");
              errorMessage = "装配体未保存";
              return false;
          }

          if (!filePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
          {
              swApp.SendMsgToUser("当前文档不是已保存的装配体");
              errorMessage = "不是装配体文件";
              return false;
          }

          return true;
      }

      /// <summary>
      /// 多实体零件须选中面/实体；单实体时自动取唯一 body 名。
      /// </summary>
      private bool TryResolveTopologyTargetBodyName(
          ModelDoc2 activeModel,
          ModelDoc2 targetPart,
          out string? bodyName,
          out string? errorMessage)
      {
          bodyName = null;
          errorMessage = null;

          if (targetPart == null)
          {
              errorMessage = "目标零件为空";
              return false;
          }

          var (_, selectedBody) = get_select_body(activeModel);
          if (selectedBody != null)
          {
              bodyName = selectedBody.Name?.Trim();
              if (!string.IsNullOrEmpty(bodyName))
              {
                  return true;
              }
          }

          if (asm2bom.CountSolidBodies(targetPart) > 1)
          {
              errorMessage = "多实体零件请选中具体实体（面）后再操作拓扑库";
              swApp?.SendMsgToUser(errorMessage);
              return false;
          }

          bodyName = asm2bom.TryGetSingleSolidBodyName(targetPart);
          return !string.IsNullOrEmpty(bodyName);
      }

      /// <summary>
      /// 将当前右键选中解析到的零件写入拓扑库，并对目标 body 添加用户标注（多实体时仅标注选中实体）。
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

          // 零件类别以「名称向量库 + 文档属性」为主；有实体才尝试写拓扑面标签，没有则不建图
          int solidBodyCount = asm2bom.CountSolidBodies(targetPart);
          string? targetBodyName = null;

          if (string.Equals(labelCategory, TopologyPartTaxonomy.LegacyPartCategoryLabelKey, StringComparison.Ordinal)
              && solidBodyCount <= 1)
          {
              asm2bom.TryWritePartDocumentCategoryCustomProperty(targetPart, labelValue);
              TrySavePartDocumentSilent(targetPart);
          }

          string vectorCategory = TopologyPartTaxonomy.IsBaseProfile(TopologyPartTaxonomy.NormalizeBaseProfile(labelValue))
              ? TopologyPartTaxonomy.BaseProfileLabelKey
              : labelCategory;
          string vectorValue = TopologyPartTaxonomy.NormalizeBaseProfile(labelValue);
          if (string.IsNullOrWhiteSpace(vectorValue))
          {
              vectorValue = labelValue?.Trim() ?? string.Empty;
          }

          if (!TopologyPartVectorStore.TryMarkByFilePath(partPath, vectorCategory, vectorValue, out string vectorMsg))
          {
              string detail = string.IsNullOrWhiteSpace(vectorMsg) ? "未知错误" : vectorMsg;
              errorMessage = $"名称标注失败：{detail}";
              swApp.SendMsgToUser(errorMessage);
              return false;
          }

          Console.WriteLine(vectorMsg);
          labeledCount = 1;

          // 有实体时附加写面标签；无实体/建图失败则跳过，不影响名称标注成功
          if (solidBodyCount > 0)
          {
              if (solidBodyCount > 1)
              {
                  if (TryResolveTopologyTargetBodyName(activeModel, targetPart, out targetBodyName, out _)
                      && !string.IsNullOrEmpty(targetBodyName))
                  {
                      TryAddFaceLabelsForGraphs(targetPart, partPath, targetBodyName, labelCategory, labelValue, labelNote, ref labeledCount);
                  }
                  else
                  {
                      Console.WriteLine("[零件类别标注] 多实体未点选具体 body，已完成名称标注，跳过面标签");
                  }
              }
              else
              {
                  TryResolveTopologyTargetBodyName(activeModel, targetPart, out targetBodyName, out _);
                  TryAddFaceLabelsForGraphs(targetPart, partPath, targetBodyName, labelCategory, labelValue, labelNote, ref labeledCount);
              }
          }
          else
          {
              Console.WriteLine($"[零件类别标注] 无实体，跳过拓扑建图，仅名称标注: {Path.GetFileNameWithoutExtension(partPath)}");
          }

          labeledPartFullPath = partPath;
          displayPartName = Path.GetFileNameWithoutExtension(partPath);
          if (!string.IsNullOrEmpty(targetBodyName) && solidBodyCount > 1)
          {
              displayPartName += $" · {targetBodyName}";
          }

          return true;
      }

      /// <summary>有实体时尝试写拓扑面标签；建图失败则静默跳过。</summary>
      private void TryAddFaceLabelsForGraphs(
          ModelDoc2 targetPart,
          string partPath,
          string? targetBodyName,
          string labelCategory,
          string labelValue,
          string labelNote,
          ref int labeledCount)
      {
          try
          {
              var allGraphs = FaceGraphBuilder.BuildGraphs(targetPart);
              if (allGraphs == null || allGraphs.Count == 0)
              {
                  Console.WriteLine("[零件类别标注] 建图结果为空，跳过面标签");
                  return;
              }

              List<BodyGraph> graphs = allGraphs;
              if (!string.IsNullOrEmpty(targetBodyName))
              {
                  graphs = allGraphs.Where(g =>
                          string.Equals(g.BodyName?.Trim(), targetBodyName, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(g.FullBodyName?.Trim(), targetBodyName, StringComparison.OrdinalIgnoreCase))
                      .ToList();
                  if (graphs.Count == 0)
                  {
                      Console.WriteLine($"[零件类别标注] 未找到实体「{targetBodyName}」拓扑图，跳过面标签");
                      return;
                  }
              }

              TopologyLabeler.Initialize();
              TopologyDatabase? db = TopologyLabeler.GetDatabase();
              if (db == null)
              {
                  Console.WriteLine("[零件类别标注] 拓扑数据库未初始化，跳过面标签");
                  return;
              }

              string partName = targetPart.GetTitle();
              List<int> bodyIds = db.UpsertPartWithBodies(partName, partPath, graphs);
              int faceLabeled = 0;
              foreach (int bodyId in bodyIds)
              {
                  string normalized = TopologyPartTaxonomy.NormalizeBaseProfile(labelValue);
                  if (TopologyPartTaxonomy.IsBaseProfile(normalized))
                  {
                      db.AddLabel(bodyId, TopologyPartTaxonomy.BaseProfileLabelKey, normalized, 1.0, labelNote);
                  }

                  db.AddLabel(bodyId, labelCategory, normalized, 1.0, labelNote);
                  faceLabeled++;
              }

              if (faceLabeled > 0)
              {
                  labeledCount = faceLabeled;
              }
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"[零件类别标注] 面标签跳过：{ex.Message}");
          }
      }

      private static void TrySavePartDocumentSilent(ModelDoc2 partDoc)
      {
          if (partDoc == null)
          {
              return;
          }

          try
          {
              int errors = 0;
              int warnings = 0;
              partDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"保存零件文档失败：{ex.Message}");
          }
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
              swApp.SendMsgToUser("请在零件或装配体中选中目标零件（面/实体/组件）");
              errorMessage = "文档类型不支持";
              return false;
          }

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);
          if (n <= 0)
          {
              swApp.SendMsgToUser("请先在装配体中选中目标零件（面/实体/组件）");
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

              if (comp != null && TryResolveSldprtPathFromComponent(comp, out filePath))
              {
                  return true;
              }
          }

          swApp.SendMsgToUser("请选中已保存的零件或装配体组件");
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

          return !string.IsNullOrEmpty(filePath)
              && (filePath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                  || filePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase));
      }

      private static string DescribeSaveErrors(int errors)
      {
          if (errors == 0)
          {
              return "None";
          }

          var names = new List<string>();
          foreach (swFileSaveError_e value in Enum.GetValues(typeof(swFileSaveError_e)))
          {
              int flag = (int)value;
              if (flag != 0 && (errors & flag) == flag)
              {
                  names.Add($"{value}({flag})");
              }
          }

          return names.Count > 0 ? string.Join(" | ", names) : "Unknown";
      }

      private static bool CanWriteToDirectory(string directory)
      {
          if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
          {
              return false;
          }

          string probePath = Path.Combine(directory, $".sw_plugin_write_probe_{Guid.NewGuid():N}.tmp");
          try
          {
              using (FileStream stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
              {
                  stream.WriteByte(0);
              }

              return true;
          }
          catch (Exception ex)
          {
              PluginRuntimeLog.WriteLine($"[装配体面片导出] 目录写入探测失败: directory={directory}, error={ex.Message}");
              return false;
          }
          finally
          {
              try
              {
                  if (File.Exists(probePath))
                  {
                      File.Delete(probePath);
                  }
              }
              catch (Exception ex)
              {
                  PluginRuntimeLog.WriteLine($"[装配体面片导出] 删除目录写入探测文件失败: path={probePath}, error={ex.Message}");
              }
          }
      }

      private bool TryExportAssemblyAsExteriorFacePart(string assemblyPath, out string partPath, out string errorMessage)
      {
          partPath = string.Empty;
          errorMessage = string.Empty;
          ModelDoc2? assemblyModel = null;
          bool openedHere = false;

          try
          {
              assemblyModel = swApp?.GetOpenDocumentByName(assemblyPath) as ModelDoc2;
              if (assemblyModel == null && swApp != null)
              {
                  int errors = 0;
                  int warnings = 0;
                  assemblyModel = swApp.OpenDoc6(
                      assemblyPath,
                      (int)swDocumentTypes_e.swDocASSEMBLY,
                      (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                      "",
                      ref errors,
                      ref warnings) as ModelDoc2;
                  openedHere = assemblyModel != null;
                  if (assemblyModel == null)
                  {
                      errorMessage = $"无法打开装配体进行面片导出: errors={errors}, warnings={warnings}";
                      return false;
                  }
              }

              if (assemblyModel == null)
              {
                  errorMessage = "无法获取装配体文档";
                  return false;
              }

              int activateErrors = 0;
              string assemblyTitle = assemblyModel.GetTitle()?.Trim() ?? string.Empty;
              string activeTitleBeforeSave = (swApp?.ActiveDoc as ModelDoc2)?.GetTitle()?.Trim() ?? string.Empty;
              bool activated = swApp != null && !string.IsNullOrWhiteSpace(assemblyTitle)
                  && swApp.ActivateDoc3(
                      assemblyTitle,
                      true,
                      (int)swRebuildOnActivation_e.swRebuildActiveDoc,
                      ref activateErrors) != null;
              bool rebuildOk = assemblyModel.EditRebuild3();
              PluginRuntimeLog.WriteLine(
                  $"[装配体面片导出] 激活/重建: title={assemblyTitle}, activeBefore={activeTitleBeforeSave}, " +
                  $"activated={activated}, activateErrors={activateErrors}, rebuildOk={rebuildOk}");

              partPath = Path.Combine(
                  Path.GetDirectoryName(assemblyPath) ?? string.Empty,
                  $"{Path.GetFileNameWithoutExtension(assemblyPath)}_面片.SLDPRT");
              if (string.IsNullOrWhiteSpace(partPath))
              {
                  errorMessage = "无法生成面片 SLDPRT 输出路径";
                  return false;
              }

              // 保存装配体为零件时明确选择“外部面片”，避免生成完整 BREP 实体，降低复制文件的体积。
              int exteriorFacesOption = (int)swSaveAsmAsPartOptions_e.swSaveAsmAsPart_ExteriorFaces;
              swApp!.SetUserPreferenceIntegerValue(
                  (int)swUserPreferenceIntegerValue_e.swSaveAssemblyAsPartOptions,
                  exteriorFacesOption);

              string sourcePath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
              string outputDirectory = Path.GetDirectoryName(partPath) ?? string.Empty;
              bool targetExistsBeforeSave = File.Exists(partPath);
              bool sourceExists = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath);
              bool sourceReadOnly = sourceExists && (File.GetAttributes(sourcePath) & FileAttributes.ReadOnly) != 0;
              bool outputDirectoryExists = Directory.Exists(outputDirectory);
              PluginRuntimeLog.WriteLine(
                  $"[装配体面片导出] SaveAs前: " +
                  $"source={sourcePath}, sourceExists={sourceExists}, sourceReadOnly={sourceReadOnly}, " +
                  $"sourceTitle={assemblyModel.GetTitle()}, sourceType={assemblyModel.GetType()}, " +
                  $"target={partPath}, targetExists={targetExistsBeforeSave}, " +
                  $"targetDirExists={outputDirectoryExists}, targetDirWritable={CanWriteToDirectory(outputDirectory)}, " +
                  $"savePartOption={exteriorFacesOption}, openedHere={openedHere}");

              int saveErrors = 0;
              int saveWarnings = 0;
              bool saveOk = assemblyModel.Extension.SaveAs(
                  partPath,
                  (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                  (int)swSaveAsOptions_e.swSaveAsOptions_Silent,
                  null,
                  ref saveErrors,
                  ref saveWarnings);
              bool targetExistsAfterSave = File.Exists(partPath);
              long targetSize = targetExistsAfterSave ? new FileInfo(partPath).Length : 0;
              PluginRuntimeLog.WriteLine(
                  $"[装配体面片导出] SaveAs后: saveOk={saveOk}, errors={saveErrors} ({DescribeSaveErrors(saveErrors)}), " +
                  $"warnings={saveWarnings}, targetExists={targetExistsAfterSave}, targetSize={targetSize}, " +
                  $"target={partPath}");

              if (!saveOk || saveErrors != 0 || !targetExistsAfterSave || targetSize <= 0)
              {
                  errorMessage = $"装配体面片 SLDPRT 导出失败: saveOk={saveOk}, errors={saveErrors} ({DescribeSaveErrors(saveErrors)}), warnings={saveWarnings}, targetExists={targetExistsAfterSave}, targetSize={targetSize}";
                  PluginRuntimeLog.WriteLine($"[装配体面片导出] 失败详情: {errorMessage}; source={sourcePath}; target={partPath}; targetExistsBeforeSave={targetExistsBeforeSave}; sourceReadOnly={sourceReadOnly}; targetDirWritable={CanWriteToDirectory(outputDirectory)}");
                  return false;
              }

              return true;
          }
          catch (Exception ex)
          {
              errorMessage = $"装配体面片 SLDPRT 导出失败: {ex.Message}";
              PluginRuntimeLog.WriteLine(errorMessage);
              return false;
          }
          finally
          {
              if (openedHere && assemblyModel != null && swApp != null)
              {
                  try
                  {
                      swApp.CloseDoc(assemblyModel.GetTitle());
                  }
                  catch (Exception ex)
                  {
                      Debug.WriteLine($"关闭临时打开的装配体失败: {ex.Message}");
                  }
              }
          }
      }

      [SolidWorksAddinStudy.Command(2012, "复制当前sldprt", "零件直接复制路径；装配体按外部面片导出为轻量 SLDPRT 后复制到剪贴板", "copy_current_sldprt_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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

              string clipboardPath = sourcePath;
              if (sourcePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
              {
                  if (!TryExportAssemblyAsExteriorFacePart(sourcePath, out clipboardPath, out string exportError))
                  {
                      swApp?.SendMsgToUser(exportError);
                      return exportError;
                  }
              }

              if (TryCopyFilePathsToClipboard(new[] { clipboardPath }, out string? clipboardError))
              {
                  string fileName = Path.GetFileName(clipboardPath);
                  string message = sourcePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                      ? $"装配体已按外部面片导出为轻量 SLDPRT 并复制到剪贴板: {fileName}"
                      : $"已复制到剪贴板: {fileName}";
                  swApp?.SendMsgToUser(message);
                  Debug.WriteLine($"复制零件文件到剪贴板: {clipboardPath}");
                  return message;
              }
              else
              {
                  swApp?.SendMsgToUser($"复制到剪贴板失败: {clipboardError}");
                  return $"复制失败: {clipboardError}";
              }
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
              return $"复制当前sldprt失败: {ex.Message}";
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
          if (swApp == null)
          {
              message = "SolidWorks 未初始化";
              return false;
          }

          return PaintedPartMarkHelper.TryMarkWithPaintColorPrompt(swApp, filePath, out message);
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

      private bool TryQueryPaintedPartForContextSelection(out string message)
      {
          message = string.Empty;
          if (!TryResolvePaintTargetPathFromContextSelection(out string filePath, out string err))
          {
              message = err ?? "查询失败";
              return false;
          }

          if (swApp == null)
          {
              message = "SolidWorks 未初始化";
              return false;
          }

          return PaintedPartMarkHelper.TryQueryPaintInfo(swApp, filePath, out message);
      }

      [SolidWorksAddinStudy.Command(2002, "添加喷漆信息", "写入喷漆件向量库并设置文档「喷漆颜色」（不打开目标文档、不注册拓扑）", "mark_painted_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkPaintedPartMenuCore()
      {
          try
          {
              if (!TryMarkPaintedPartForContextSelection(out string msg))
              {
                  if (!string.Equals(msg, "已取消", StringComparison.Ordinal))
                  {
                      swApp?.SendMsgToUser(msg);
                  }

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

      [SolidWorksAddinStudy.Command(2023, "查询喷漆信息", "查询选中零件/子装配体的喷漆件库标注与文档「喷漆颜色」（不打开目标文档）", "query_painted_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string QueryPaintedPartMenuCore()
      {
          try
          {
              if (!TryQueryPaintedPartForContextSelection(out string msg))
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
              Debug.WriteLine($"右键查询喷漆信息失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键查询喷漆信息失败：{ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2011, "清除喷漆信息", "从喷漆件向量库删除记录并清除文档「喷漆颜色」（不打开目标文档）", "delete_painted_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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

      [SolidWorksAddinStudy.Command(2015, "注册拓扑零件", "将当前选中零件注册到拓扑库（基础型材/功能构件）；喷漆请用「喷漆 → 添加喷漆信息」", "register_topology_part_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string RegisterTopologyPartFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              ModelDoc2 activeModel = (ModelDoc2)swApp.ActiveDoc;
              if (activeModel == null)
              {
                  swApp.SendMsgToUser("请先打开一个文档");
                  return "没有打开的文档";
              }

              if (TryResolvePaintTargetPathFromContextSelection(out string paintTargetPath, out string paintPathErr)
                  && paintTargetPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
              {
                  const string asmMsg = "注册拓扑仅适用于零件；子装配体请使用「喷漆 → 添加喷漆信息」";
                  swApp.SendMsgToUser(asmMsg);
                  return asmMsg;
              }

              if (!TryGetTargetPartFromContextSelection(out var targetPart) || targetPart == null)
              {
                  swApp.SendMsgToUser(string.IsNullOrWhiteSpace(paintPathErr)
                      ? "请先选中一个对象（面/实体/组件）"
                      : paintPathErr);
                  return string.IsNullOrWhiteSpace(paintPathErr) ? "未选中有效对象" : paintPathErr;
              }

              if (targetPart.GetType() != (int)swDocumentTypes_e.swDocPART)
              {
                  swApp.SendMsgToUser("请选择零件对象");
                  return "目标不是零件文档";
              }

              string partPath = targetPart.GetPathName();
              if (string.IsNullOrWhiteSpace(partPath))
              {
                  swApp.SendMsgToUser("选中的零件尚未保存，请先保存零件");
                  return "零件未保存";
              }

              string displayName = Path.GetFileNameWithoutExtension(partPath);
              Component2? contextComponent = null;
              if (activeModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
              {
                  TryResolveTopologyQueryTargetPart(out _, out contextComponent, out _);
              }

              if (!TryResolveTopologyTargetBodyName(activeModel, targetPart, out string? targetBodyName, out string? bodyResolveErr))
              {
                  swApp.SendMsgToUser(bodyResolveErr ?? "未能解析目标实体");
                  return bodyResolveErr ?? "未能解析目标实体";
              }

              string? inferredBase = TopologyPartRegistrationService.TryInferBaseProfileFromBody(
                  swApp,
                  targetPart,
                  contextComponent,
                  targetBodyName!);
              if (string.IsNullOrWhiteSpace(inferredBase))
              {
                  inferredBase = TopologyPartRegistrationService.TryInferBaseProfileFromPart(swApp, targetPart);
              }

              var categories = TopologyPartRegistrationService.ListPartCategorySummaries();
              string dialogTitle = asm2bom.CountSolidBodies(targetPart) > 1
                  ? $"{displayName} · {targetBodyName}"
                  : displayName;

              string? selectedFunctional;
              string selectedBaseProfile;
              using (var dialog = new TopologyPartPickerDialog(dialogTitle, inferredBase, categories))
              {
                  if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedFunctionalComponent))
                  {
                      return "已取消";
                  }

                  selectedFunctional = dialog.SelectedFunctionalComponent.Trim();
                  selectedBaseProfile = dialog.SelectedBaseProfile;
              }

              if (!TopologyPartRegistrationService.TryRegisterContextPartWithCategory(
                      swApp,
                      targetPart,
                      selectedFunctional,
                      selectedBaseProfile,
                      "右键注册拓扑零件",
                      targetBodyName,
                      contextComponent,
                      out PartTopologyRegistrationResult reg,
                      out string? err))
              {
                  swApp.SendMsgToUser(err ?? "注册拓扑零件失败");
                  return err ?? "注册拓扑零件失败";
              }

              string result = reg.Message;
              string labelValue = !string.IsNullOrWhiteSpace(selectedBaseProfile) ? selectedBaseProfile : selectedFunctional;
              string vectorMsg = string.Empty;
              if (!string.IsNullOrWhiteSpace(labelValue)
                  && TopologyPartVectorStore.TryMarkByFilePath(partPath, "基础型材", labelValue, out vectorMsg))
              {
                  result += System.Environment.NewLine + vectorMsg;
              }
              else
              {
                  result += System.Environment.NewLine + (string.IsNullOrWhiteSpace(vectorMsg) ? "向量库写入失败或无需写入" : $"向量库写入失败：{vectorMsg}");
              }
              Console.WriteLine(result);
              Debug.WriteLine(result);
              swApp.SendMsgToUser(result);
              return result;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键注册拓扑零件失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键注册拓扑零件失败：{ex.Message}");
              return $"右键注册拓扑零件失败：{ex.Message}";
          }
      }

      [SolidWorksAddinStudy.Command(2007, "标注零件类别", "将当前选中零件标注为方管/机加件/其他/外购件（写入拓扑库「零件类别」）", "mark_part_category", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkPartCategoryCore()
      {
          try
          {
              if (!TryPromptPartCategoryLabelValue(out string labelValue))
              {
                  return "已取消";
              }

              return MarkPartCategoryWithValue(labelValue);
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键标注零件类别失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键标注零件类别失败：{ex.Message}");
              return $"右键标注零件类别失败：{ex.Message}";
          }
      }

      [SolidWorksAddinStudy.Command(2016, "标注为其他", "将当前选中零件标注为其他（写入拓扑库「零件类别」与 BOM 文档属性）", "mark_other_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkOtherPartFromContextMenu()
      {
          return MarkPartCategoryWithValue("其他");
      }

      [SolidWorksAddinStudy.Command(2017, "标注为外购件", "将当前选中零件/子装配体标注为外购件（零件写入拓扑库与文档属性；装配体写入文档属性，零件 BOM 单独一行、不开子表）", "mark_purchased_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkPurchasedPartFromContextMenu()
      {
          return MarkPartCategoryWithValue("外购件");
      }

      [SolidWorksAddinStudy.Command(2024, "标注为整机", "将当前选中的零件/子装配体标注为整机（写入文档属性「装配体类型」，并直接写入备料计算）", "mark_whole_machine_assembly", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkWholeMachineAssemblyFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!TryResolvePaintTargetPathFromContextSelection(out string asmPath, out string err))
          {
              swApp.SendMsgToUser(err ?? "请先选中一个对象");
              return err ?? "未选中目标文档";
          }

          if (!asm2bom.TryMarkWholeMachineAssemblyByPath(swApp, asmPath, out string displayName))
          {
              string fail = string.IsNullOrWhiteSpace(displayName) ? "写入整机标注失败" : displayName;
              swApp.SendMsgToUser(fail);
              return fail;
          }

          string kind = asmPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) ? "零件" : "装配体";
          string result = $"已标注整机: {displayName}（{kind}文档属性）";
          if (asm2bom.TrySyncMarkedWholeMachineToWorkflowDb(swApp, asmPath, out string syncMsg)
              && !string.IsNullOrWhiteSpace(syncMsg))
          {
              result = $"{result}；{syncMsg}";
          }
          else if (!string.IsNullOrWhiteSpace(syncMsg))
          {
              result = $"{result}；备料计算未写入：{syncMsg}";
          }

          Console.WriteLine("[整机标注] " + result);
          Debug.WriteLine(result);
          swApp.SendMsgToUser(result);
          return result;
      }

      public string clear_whole_machine_assembly()
      {
          return ClearWholeMachineAssemblyFromContextMenu();
      }

      [SolidWorksAddinStudy.Command(2025, "清除整机标注", "清除当前选中的零件/子装配体的「装配体类型」整机标注（文档属性）", "clear_whole_machine_assembly", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ClearWholeMachineAssemblyFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!TryResolvePaintTargetPathFromContextSelection(out string targetPath, out string err))
          {
              swApp.SendMsgToUser(err ?? "请先选中一个对象");
              return err ?? "未选中目标文档";
          }

          if (!asm2bom.TryClearWholeMachineAssemblyMarkByPath(swApp, targetPath, out string displayName))
          {
              string fail = string.IsNullOrWhiteSpace(displayName) ? "清除整机标注失败" : displayName;
              swApp.SendMsgToUser(fail);
              return fail;
          }

          string kind = targetPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) ? "零件" : "装配体";
          string result = $"已清除整机标注: {displayName}（{kind}文档属性）";
          Debug.WriteLine(result);
          swApp.SendMsgToUser(result);
          return result;
      }

      [SolidWorksAddinStudy.Command(2031, "标注为装配体", "将当前选中的子装配体标注为装配体（写入文档属性「装配体类型」=装配体；零件 BOM 单独一行、不展开子件、不显示子链接）", "mark_assembly_unit", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkAssemblyUnitFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!TryResolvePaintTargetPathFromContextSelection(out string asmPath, out string err))
          {
              swApp.SendMsgToUser(err ?? "请先选中一个子装配体");
              return err ?? "未选中目标文档";
          }

          if (!asm2bom.TryMarkAssemblyUnitByPath(swApp, asmPath, out string displayName))
          {
              string fail = string.IsNullOrWhiteSpace(displayName) ? "写入装配体标注失败" : displayName;
              swApp.SendMsgToUser(fail);
              return fail;
          }

          string result = $"已标注为装配体: {displayName}（文档属性「装配体类型」；零件 BOM 单独一行、无子链接）";
          Debug.WriteLine(result);
          swApp.SendMsgToUser(result);
          return result;
      }

      [SolidWorksAddinStudy.Command(2032, "清除装配体标注", "清除当前选中子装配体的「装配体类型」=装配体标注（文档属性）", "clear_assembly_unit", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ClearAssemblyUnitFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!TryResolvePaintTargetPathFromContextSelection(out string targetPath, out string err))
          {
              swApp.SendMsgToUser(err ?? "请先选中一个子装配体");
              return err ?? "未选中目标文档";
          }

          if (!asm2bom.TryClearAssemblyUnitMarkByPath(swApp, targetPath, out string displayName))
          {
              string fail = string.IsNullOrWhiteSpace(displayName) ? "清除装配体标注失败" : displayName;
              swApp.SendMsgToUser(fail);
              return fail;
          }

          string result = $"已清除装配体标注: {displayName}";
          Debug.WriteLine(result);
          swApp.SendMsgToUser(result);
          return result;
      }

      [SolidWorksAddinStudy.Command(2018, "标注为方管", "将当前选中零件标注为方管（写入拓扑库「零件类别」与 BOM 文档属性）", "mark_square_tube", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkSquareTubeFromContextMenu()
      {
          return MarkPartCategoryWithValue("方管");
      }

      [SolidWorksAddinStudy.Command(2020, "标注为机加", "将当前选中零件标注为机加件（写入拓扑库「零件类别」与 BOM 文档属性）", "mark_machining_part", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string MarkMachiningPartFromContextMenu()
      {
          return MarkPartCategoryWithValue("机加件");
      }

      private static bool TryPromptAssemblyQuantity(out int quantity)
      {
          quantity = 0;
          using var form = new Form
          {
              Text = "增加装配体数量",
              Width = 360,
              Height = 155,
              FormBorderStyle = FormBorderStyle.FixedDialog,
              StartPosition = FormStartPosition.CenterScreen,
              MaximizeBox = false,
              MinimizeBox = false,
              ShowInTaskbar = false,
          };

          var label = new Label
          {
              Text = "请输入总数量 n：",
              Left = 16,
              Top = 18,
              Width = 125,
              Height = 24,
          };
          var input = new TextBox
          {
              Left = 145,
              Top = 15,
              Width = 175,
              Height = 24,
              Text = "1",
          };
          var okButton = new Button
          {
              Text = "确定",
              DialogResult = DialogResult.OK,
              Left = 145,
              Top = 62,
              Width = 82,
          };
          var cancelButton = new Button
          {
              Text = "取消",
              DialogResult = DialogResult.Cancel,
              Left = 238,
              Top = 62,
              Width = 82,
          };

          form.Controls.Add(label);
          form.Controls.Add(input);
          form.Controls.Add(okButton);
          form.Controls.Add(cancelButton);
          form.AcceptButton = okButton;
          form.CancelButton = cancelButton;
          form.Shown += (_, __) =>
          {
              input.Focus();
              input.SelectAll();
          };

          if (form.ShowDialog() != DialogResult.OK
              || !int.TryParse(input.Text.Trim(), out int parsedQuantity)
              || parsedQuantity < 1)
          {
              if (form.DialogResult == DialogResult.OK)
              {
                  MessageBox.Show("数量必须是大于 0 的整数。", "输入无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
              }

              return false;
          }

          quantity = parsedQuantity;
          return true;
      }

      [SolidWorksAddinStudy.Command(2034, "增加装配体数量", "弹窗输入数量 n，将选中子装配体磁盘文件重命名为「原名(总共下n台per).sldasm」并同步引用（BOM 整机套数按 n 放大）", "append_assembly_quantity", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string AppendAssemblyQuantityFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          var activeAssembly = (ModelDoc2)swApp.ActiveDoc;
          if (activeAssembly == null || activeAssembly.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              const string message = "请在装配体中选中一个子装配体";
              swApp.SendMsgToUser(message);
              return message;
          }

          string activePath = activeAssembly.GetPathName()?.Trim() ?? string.Empty;
          if (string.IsNullOrWhiteSpace(activePath) || !File.Exists(activePath))
          {
              const string message = "当前装配体尚未保存，请先保存";
              swApp.SendMsgToUser(message);
              return message;
          }

          var selectionManager = (SelectionMgr)activeAssembly.SelectionManager;
          Component2 selectedComponent = null;
          int selectedCount = selectionManager.GetSelectedObjectCount2(-1);
          for (int i = 1; i <= selectedCount; i++)
          {
              selectedComponent = selectionManager.GetSelectedObjectsComponent3(i, -1) as Component2
                  ?? selectionManager.GetSelectedObject6(i, -1) as Component2;
              if (selectedComponent == null)
              {
                  continue;
              }

              ModelDoc2 componentModel = selectedComponent.GetModelDoc2() as ModelDoc2;
              string componentPath = selectedComponent.GetPathName()?.Trim() ?? string.Empty;
              if ((componentModel != null && componentModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                  || componentPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
              {
                  break;
              }

              selectedComponent = null;
          }

          if (selectedComponent == null)
          {
              const string message = "请选中一个已保存的 .sldasm 子装配体";
              swApp.SendMsgToUser(message);
              return message;
          }

          string subAssemblyPath = selectedComponent.GetPathName()?.Trim() ?? string.Empty;
          if (string.IsNullOrWhiteSpace(subAssemblyPath)
              || !subAssemblyPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
              || !File.Exists(subAssemblyPath))
          {
              const string message = "选中的子装配体尚未保存到磁盘";
              swApp.SendMsgToUser(message);
              return message;
          }

          if (!TryPromptAssemblyQuantity(out int quantity))
          {
              return "已取消";
          }

          try
          {
              int n = Math.Max(1, quantity);
              string directory = Path.GetDirectoryName(subAssemblyPath) ?? string.Empty;
              string oldStem = Path.GetFileNameWithoutExtension(subAssemblyPath) ?? string.Empty;
              if (string.IsNullOrWhiteSpace(oldStem))
              {
                  const string message = "无法解析子装配体文件名";
                  swApp.SendMsgToUser(message);
                  return message;
              }

              string baseStem = StripAssemblyQuantityMagicSuffix(oldStem);
              if (string.IsNullOrWhiteSpace(baseStem))
              {
                  baseStem = oldStem;
              }

              string newStem = $"{baseStem}(总共下{n}台per)";
              if (string.Equals(newStem, oldStem, StringComparison.OrdinalIgnoreCase))
              {
                  string unchanged = $"子装配体名称已是「{oldStem}」，无需修改";
                  swApp.SendMsgToUser(unchanged);
                  return unchanged;
              }

              string newAsmPath = Path.Combine(directory, newStem + ".sldasm");
              if (File.Exists(newAsmPath))
              {
                  string conflict = $"目标文件名已存在：{newStem}.sldasm";
                  swApp.SendMsgToUser(conflict);
                  return conflict;
              }

              // RenameDocument 只改内存名，必须带 SaveReferenced 保存后磁盘文件名才会真正改掉；
              // 重命名需在子装配体「直接所属」装配体上选中该组件后调用。
              ModelDoc2 owningAssembly = TryGetOwningAssemblyDoc(selectedComponent, activeAssembly);
              if (owningAssembly == null)
              {
                  const string message = "无法定位子装配体直接所属装配体";
                  swApp.SendMsgToUser(message);
                  return message;
              }

              if (!TryRenameComponentFileInOwningAssembly(
                      swApp,
                      owningAssembly,
                      selectedComponent,
                      newStem,
                      out string renameErrorInfo))
              {
                  string fail = $"重命名子装配体文件失败：{renameErrorInfo}";
                  swApp.SendMsgToUser(fail);
                  return fail;
              }

              if (!TrySaveAssemblyWithRenamedReferences(owningAssembly, out string saveInfo))
              {
                  string saveFail = $"名称已修改为「{newStem}」，但保存装配体失败（{saveInfo}）";
                  swApp.SendMsgToUser(saveFail);
                  return saveFail;
              }

              // 同名工程图（原名.slddrw）一并改名，保证出图状态按同名匹配仍能对上；
              // 若工程图已在 SW 中打开，则由 RenameDocument/SaveReferenced 自动更新其引用，磁盘文件跳过改名。
              bool drawingRenamed = false;
              string oldDrwPath = Path.Combine(directory, oldStem + ".slddrw");
              string newDrwPath = Path.Combine(directory, newStem + ".slddrw");
              if (File.Exists(oldDrwPath)
                  && !File.Exists(newDrwPath)
                  && !IsDrawingOpenInSw(oldDrwPath))
              {
                  try
                  {
                      File.Move(oldDrwPath, newDrwPath);
                      drawingRenamed = true;
                  }
                  catch (Exception ex)
                  {
                      Debug.WriteLine($"增加装配体数量：工程图改名失败 {oldDrwPath} -> {newDrwPath}：{ex.Message}");
                  }
              }

              bool diskOk = File.Exists(newAsmPath);
              string result = diskOk
                  ? $"已将子装配体文件重命名为：{newStem}.sldasm（BOM 数量按 {n} 台放大）" + (drawingRenamed ? "；同名工程图已一并改名" : string.Empty)
                  : $"已重命名子装配体（内存名「{newStem}」），但磁盘文件名尚未落盘，请保存装配体后确认：{newStem}.sldasm";
              Debug.WriteLine(result);
              swApp.SendMsgToUser(result);
              return result;
          }
          catch (Exception ex)
          {
              string message = $"增加装配体数量失败：{ex.Message}";
              Debug.WriteLine(message);
              swApp.SendMsgToUser(message);
              return message;
          }
      }

      /// <summary>去掉名称末尾的数量魔术串 <c>(总共下N台per)</c> / <c>(总共N台per)</c>（半角/全角括号均可、括号可有可无）。</summary>
      private static readonly Regex AssemblyQuantityMagicSuffixRegex = new Regex(
          @"(?:[\(（]\s*)?总共\s*下?\s*\d+\s*台\s*per\s*(?:[\)）])?\s*$",
          RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

      private static string StripAssemblyQuantityMagicSuffix(string name)
      {
          if (string.IsNullOrWhiteSpace(name))
          {
              return string.Empty;
          }

          return AssemblyQuantityMagicSuffixRegex.Replace(name.Trim(), string.Empty).Trim();
      }

      /// <summary>组件直接所属装配体文档（RenameDocument / SaveReferenced 的目标；无父级则回退活动装配体）。</summary>
      private static ModelDoc2 TryGetOwningAssemblyDoc(Component2 component, ModelDoc2 fallback)
      {
          if (component == null)
          {
              return fallback;
          }

          try
          {
              Component2 parent = component.GetParent();
              if (parent != null)
              {
                  ModelDoc2 parentDoc = parent.GetModelDoc2() as ModelDoc2;
                  if (parentDoc != null)
                  {
                      return parentDoc;
                  }
              }
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"TryGetOwningAssemblyDoc: {ex.Message}");
          }

          return fallback;
      }

      /// <summary>
      /// 在组件直接所属装配体中重命名组件引用的磁盘文件（内存态）。
      /// RenameDocument 会同步更新当前会话中所有打开文档的引用；落盘需随后调用 <see cref="TrySaveAssemblyWithRenamedReferences"/>。
      /// </summary>
      private static bool TryRenameComponentFileInOwningAssembly(
          SldWorks swApp,
          ModelDoc2 owningAssembly,
          Component2 component,
          string renameTarget,
          out string errorInfo)
      {
          errorInfo = string.Empty;
          if (swApp == null || owningAssembly == null || component == null || string.IsNullOrWhiteSpace(renameTarget))
          {
              errorInfo = "参数为空";
              return false;
          }

          ModelDoc2 activeBefore = swApp.ActiveDoc as ModelDoc2;
          int activateErrors = 0;
          try
          {
              string title = owningAssembly.GetTitle() ?? string.Empty;
              if (title.Length > 0)
              {
                  swApp.ActivateDoc3(
                      title,
                      true,
                      (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                      ref activateErrors);
              }

              owningAssembly.ClearSelection2(true);

              // RenameDocument 只认官方选中方式（SelectByID2 组件）；Component2.Select4 会被判 InvalidSelection
              if (!RenameDocumentService.TryRenameComponentInAssembly(swApp, owningAssembly, component, renameTarget, out string renameFail, out _))
              {
                  errorInfo = renameFail;
                  return false;
              }

              return true;
          }
          catch (Exception ex)
          {
              errorInfo = ex.Message;
              return false;
          }
          finally
          {
              RestoreActiveDocument(swApp, activeBefore);
          }
      }

      /// <summary>RenameDocument 后必须带 <see cref="swSaveAsOptions_e.swSaveAsOptions_SaveReferenced"/> 保存装配体，磁盘文件名才会真正改掉。</summary>
      private static bool TrySaveAssemblyWithRenamedReferences(ModelDoc2 assemblyDoc, out string errorInfo)
      {
          errorInfo = string.Empty;
          if (assemblyDoc == null || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              errorInfo = "目标文档不是装配体";
              return false;
          }

          try
          {
              int errors = 0;
              int warnings = 0;
              int opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                  | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced
                  | (int)swSaveAsOptions_e.swSaveAsOptions_AvoidRebuildOnSave;
              bool ok = assemblyDoc.Save3(opts, ref errors, ref warnings);

              // 若仍报「需要保存引用」，再显式带 SaveReferenced 重试一次（兼容部分版本先 Silent 失败的情况）
              if (!ok
                  || (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) != 0)
              {
                  errors = 0;
                  warnings = 0;
                  opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                      | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced;
                  ok = assemblyDoc.Save3(opts, ref errors, ref warnings);
              }

              if (ok && (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) == 0)
              {
                  return true;
              }

              errorInfo = $"Save3(SaveReferenced) errors={errors}, warnings={warnings}";
              return false;
          }
          catch (Exception ex)
          {
              errorInfo = ex.Message;
              return false;
          }
      }

      private static void RestoreActiveDocument(SldWorks swApp, ModelDoc2 activeBefore)
      {
          if (activeBefore == null || swApp == null)
          {
              return;
          }

          try
          {
              int restoreErr = 0;
              swApp.ActivateDoc3(
                  activeBefore.GetTitle() ?? "",
                  true,
                  (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                  ref restoreErr);
          }
          catch (Exception exRestore)
          {
              Debug.WriteLine($"恢复活动文档失败: {exRestore.Message}");
          }
      }

      private bool IsDrawingOpenInSw(string drwPath)
      {
          if (swApp == null || string.IsNullOrWhiteSpace(drwPath))
          {
              return false;
          }

          try
          {
              return swApp.GetOpenDocumentByName(drwPath) is ModelDoc2;
          }
          catch
          {
              return false;
          }
      }

      [SolidWorksAddinStudy.Command(2021, "方管插槽", "选中两个方管实体：求结合面，投影插入管端面外轮廓并按壁厚切除", "create_square_tube_slot", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string CreateSquareTubeSlotFromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          var activeDoc = (ModelDoc2)swApp.ActiveDoc;
          if (activeDoc == null)
          {
              swApp.SendMsgToUser("请先打开零件或装配体文档");
              return "没有打开的文档";
          }

          try
          {
              bool ok = square_tube_slot.run(swApp, activeDoc);
              return ok ? "ok" : "方管插槽失败";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"方管插槽失败：{ex.Message}");
              swApp.SendMsgToUser($"方管插槽失败：{ex.Message}");
              return ex.Message;
          }
      }

      [SolidWorksAddinStudy.Command(2030, "方管工艺槽2", "零件模式全自动：找到方管两端端面，各画半剖分矩形草图并偏移切除，再加长第一个凸台拉伸14mm", "create_square_tube_slot2", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string CreateSquareTubeSlot2FromContextMenu()
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!TryGetTargetPartFromContextSelection(out ModelDoc2 targetPart))
          {
              return "未能解析目标零件";
          }

          try
          {
              bool ok = square_tube_slot.run2(swApp, targetPart);
              return ok ? "ok" : "方管工艺槽2失败";
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"方管工艺槽2失败：{ex.Message}");
              swApp.SendMsgToUser($"方管工艺槽2失败：{ex.Message}");
              return ex.Message;
          }
      }

      private static readonly string[] MarkPartCategoryAllowedValues = { "方管", "机加件", "其他", "外购件" };

      private static bool IsAllowedMarkPartCategory(string? value)
      {
          if (string.IsNullOrWhiteSpace(value))
          {
              return false;
          }

          string trimmed = value.Trim();
          return MarkPartCategoryAllowedValues.Any(
              allowed => string.Equals(trimmed, allowed, StringComparison.OrdinalIgnoreCase));
      }

      private string MarkPartCategoryWithValue(string labelValue)
      {
          if (string.IsNullOrWhiteSpace(labelValue))
          {
              return "未指定零件类别";
          }

          string normalized = labelValue.Trim();
          if (string.Equals(normalized, "其它", StringComparison.OrdinalIgnoreCase))
          {
              normalized = "其他";
          }

          if (!IsAllowedMarkPartCategory(normalized))
          {
              string msg = $"不支持的零件类别: {normalized}（仅支持 {string.Join(" / ", MarkPartCategoryAllowedValues)}）";
              swApp?.SendMsgToUser(msg);
              return msg;
          }

          if (TryResolvePaintTargetPathFromContextSelection(out string targetPath, out _)
              && targetPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
          {
              return MarkAssemblyCategoryWithValue(targetPath, normalized);
          }

          if (!TryAddTopologyUserLabelsForContextPart("零件类别", normalized, "右键手工标注", out int labeledCount, out string displayName, out string labeledFullPath, out string err))
          {
              return err;
          }

          string result = $"已标注{normalized}: {displayName}";
          Debug.WriteLine(result);

          string? activeAssemblyPath = TryGetActiveAssemblyPathForRecording();
          PartDrawingStatusSync.AfterPartTypeMarked(
              labeledFullPath,
              displayName,
              normalized,
              activeAssemblyPath);

          if (!string.IsNullOrWhiteSpace(labeledFullPath))
          {
              try
              {
                  swApp.CloseDoc(labeledFullPath);
              }
              catch (Exception closeEx)
              {
                  Debug.WriteLine($"标注{normalized}后关闭零件文档失败：{closeEx.Message}");
              }
          }

          swApp?.SendMsgToUser(result);
          return result;
      }

      private string MarkAssemblyCategoryWithValue(string asmFilePath, string labelValue)
      {
          if (swApp == null)
          {
              return "SolidWorks 未初始化";
          }

          if (!asm2bom.TryWriteDocumentCategoryCustomPropertyByPath(swApp, asmFilePath, labelValue, out string displayName))
          {
              string err = string.IsNullOrWhiteSpace(displayName) ? "写入装配体文档属性失败" : displayName;
              swApp.SendMsgToUser(err);
              return err;
          }

          string vectorCategory = TopologyPartTaxonomy.IsBaseProfile(TopologyPartTaxonomy.NormalizeBaseProfile(labelValue))
              ? TopologyPartTaxonomy.BaseProfileLabelKey
              : TopologyPartTaxonomy.LegacyPartCategoryLabelKey;
          string vectorValue = TopologyPartTaxonomy.NormalizeBaseProfile(labelValue);
          if (string.IsNullOrWhiteSpace(vectorValue))
          {
              vectorValue = labelValue?.Trim() ?? string.Empty;
          }

          if (TopologyPartVectorStore.TryMarkByFilePath(asmFilePath, vectorCategory, vectorValue, out string vectorMsg))
          {
              Console.WriteLine(vectorMsg);
          }
          else
          {
              Console.WriteLine($"装配体向量库写入失败：{(string.IsNullOrWhiteSpace(vectorMsg) ? "未知错误" : vectorMsg)}");
          }

          string result = $"已标注{labelValue}: {displayName}（装配体文档属性 + 向量库）";
          Debug.WriteLine(result);
          swApp.SendMsgToUser(result);
          return result;
      }

      private static bool TryPromptPartCategoryLabelValue(out string labelValue)
      {
          labelValue = string.Empty;
          string? selected = null;

          using var form = new Form
          {
              Text = "标注零件类别",
              Width = 300,
              Height = 190,
              FormBorderStyle = FormBorderStyle.FixedDialog,
              StartPosition = FormStartPosition.CenterScreen,
              MaximizeBox = false,
              MinimizeBox = false,
          };

          var label = new Label
          {
              Text = "请选择要写入拓扑库的「零件类别」：",
              Left = 16,
              Top = 16,
              Width = 260,
              Height = 24,
          };

          string[] options = MarkPartCategoryAllowedValues;
          int buttonWidth = 120;
          int buttonHeight = 32;
          int leftCol = 16;
          int rightCol = 152;
          int topRow = 52;
          int bottomRow = 92;

          for (int i = 0; i < options.Length; i++)
          {
              string option = options[i];
              var btn = new Button
              {
                  Text = option,
                  Left = (i % 2 == 0) ? leftCol : rightCol,
                  Top = (i < 2) ? topRow : bottomRow,
                  Width = buttonWidth,
                  Height = buttonHeight,
              };
              btn.Click += (_, __) =>
              {
                  selected = option;
                  form.Close();
              };
              form.Controls.Add(btn);
          }

          form.Controls.Add(label);
          form.ShowDialog();

          if (string.IsNullOrWhiteSpace(selected))
          {
              return false;
          }

          labelValue = selected;
          return true;
      }

      [SolidWorksAddinStudy.Command(2014, "删除零件类别标注", "清除拓扑库中当前零件的「零件类别」标注（方管/机加件/其他/外购件）", "delete_part_category_label", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string DeletePartCategoryLabelCore()
      {
          try
          {
              if (!TryClearTopologyPartCategoryForContextPart(out string displayName, out int clearedCount, out string err))
              {
                  return err;
              }

              string msg = clearedCount > 0
                  ? $"已删除零件类别标注: {displayName}（{clearedCount} 条）"
                  : $"拓扑库中无零件类别标注: {displayName}";
              Debug.WriteLine(msg);
              swApp?.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键删除零件类别标注失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键删除零件类别标注失败：{ex.Message}");
              return $"右键删除零件类别标注失败：{ex.Message}";
          }
      }

      private bool TryClearTopologyPartCategoryForContextPart(out string displayPartName, out int clearedCount, out string errorMessage)
      {
          clearedCount = 0;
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
              if (TryResolvePaintTargetPathFromContextSelection(out string asmPath, out _)
                  && asmPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
              {
                  return TryClearAssemblyCategoryDocumentProperty(asmPath, out displayPartName, out clearedCount, out errorMessage);
              }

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

          string partName = targetPart.GetTitle();
          if (!TryResolveTopologyTargetBodyName(activeModel, targetPart, out string? targetBodyName, out string? bodyResolveErr))
          {
              errorMessage = bodyResolveErr ?? "未能解析目标实体";
              return false;
          }

          if (!string.IsNullOrEmpty(targetBodyName) && asm2bom.CountSolidBodies(targetPart) > 1)
          {
              clearedCount = db.ClearUserPartCategoryLabelsForBody(partName, partPath, targetBodyName);
          }
          else
          {
              clearedCount = db.ClearUserPartCategoryLabels(partName, partPath);
              asm2bom.TryClearPartDocumentCategoryCustomProperties(targetPart);
              TrySavePartDocumentSilent(targetPart);
              if (TopologyPartVectorStore.TryDeleteByFilePath(partPath, out string vectorDelMsg))
              {
                  Console.WriteLine(vectorDelMsg);
              }
          }

          displayPartName = Path.GetFileNameWithoutExtension(partPath);
          if (!string.IsNullOrEmpty(targetBodyName) && asm2bom.CountSolidBodies(targetPart) > 1)
          {
              displayPartName += $" · {targetBodyName}";
          }

          return true;
      }

      private bool TryClearAssemblyCategoryDocumentProperty(
          string asmFilePath,
          out string displayPartName,
          out int clearedCount,
          out string errorMessage)
      {
          clearedCount = 0;
          displayPartName = Path.GetFileNameWithoutExtension(asmFilePath);
          errorMessage = null;

          if (swApp == null)
          {
              errorMessage = "SolidWorks 未初始化";
              return false;
          }

          bool openedHere = false;
          ModelDoc2? asmDoc = null;
          try
          {
              asmDoc = swApp.GetOpenDocumentByName(asmFilePath) as ModelDoc2;
              if (asmDoc == null)
              {
                  string fileName = Path.GetFileName(asmFilePath);
                  if (!string.IsNullOrEmpty(fileName))
                  {
                      asmDoc = swApp.GetOpenDocumentByName(fileName) as ModelDoc2;
                  }
              }

              if (asmDoc == null)
              {
                  int errors = 0;
                  int warnings = 0;
                  asmDoc = swApp.OpenDoc6(
                      asmFilePath,
                      (int)swDocumentTypes_e.swDocASSEMBLY,
                      (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                      string.Empty,
                      ref errors,
                      ref warnings) as ModelDoc2;
                  openedHere = asmDoc != null;
              }

              if (asmDoc == null)
              {
                  errorMessage = "无法打开装配体文档";
                  return false;
              }

              foreach (string key in new[] { "文档类别", "零件类别", "类别" })
              {
                  try
                  {
                      string raw = asmDoc.GetCustomInfoValue("", key)?.Trim() ?? string.Empty;
                      if (!string.IsNullOrEmpty(raw))
                      {
                          asmDoc.DeleteCustomInfo2("", key);
                          clearedCount++;
                      }
                  }
                  catch (Exception ex)
                  {
                      Debug.WriteLine($"清除装配体自定义属性 {key} 失败: {ex.Message}");
                  }
              }

              if (clearedCount > 0)
              {
                  TrySavePartDocumentSilent(asmDoc);
              }

              return true;
          }
          catch (Exception ex)
          {
              errorMessage = $"清除装配体类别标注失败: {ex.Message}";
              return false;
          }
          finally
          {
              if (openedHere && asmDoc != null)
              {
                  try
                  {
                      swApp.CloseDoc(asmDoc.GetTitle());
                  }
                  catch (Exception closeEx)
                  {
                      Debug.WriteLine($"关闭临时打开的装配体失败：{closeEx.Message}");
                  }
              }
          }
      }

      /// <summary>
      /// 与 HTTP 桥 <c>QueryCurrentPartCategoryTypeBridge</c> 同源逻辑；注册后可通过 <c>list_commands</c> / <c>execute_command</c>（commandName=<c>query_current_part_category_type</c>）执行。返回与 BOM「类别」列一致的分类及可选拓扑库用户标注。
      /// </summary>
      [SolidWorksAddinStudy.Command(2010, "查询零件类别", "与 BOM「类别」列一致（钣金件/管件/机加件/其他等）；并提示拓扑库用户标注。零件窗口用活动文档，装配体须选中零件上的对象", "query_current_part_category_type", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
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
              string dimLabel = asm2bom.IsSheetMetalBomCategory(r.PartCategoryType) ? "展开" : "规格";
              string dim = string.IsNullOrEmpty(r.BomPartDimensionDisplay) ? "" : $"{dimLabel}: {r.BomPartDimensionDisplay}；";
              string topo = string.IsNullOrEmpty(r.TopologyAnnotatedPartCategory)
                  ? ""
                  : $"拓扑库标注: {r.TopologyAnnotatedPartCategory}；";
              string reg = r.TopologyPartRegistered == true ? "已建档" : "未建档";
              string name = r.ResolvedPartName ?? "";
              string bodyHint = string.IsNullOrEmpty(r.ResolvedBodyName) ? "" : $"实体={r.ResolvedBodyName}；";
              string vectorHint = r.PartCategoryVectorScore.HasValue
                  ? $"向量: {r.PartCategoryVectorBestMatch ?? ""}({r.PartCategoryVectorScore:F3})；"
                  : "";
              string msg = $"{bodyHint}{dim}BOM类别: {bomCat}；{vectorHint}{topo}拓扑库: {reg}；{name}";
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

      [SolidWorksAddinStudy.Command(2005, "实体修改零件尺寸", "独立新零件/装配体并按新尺寸命名、切换装配体引用后修改尺寸（原文件不变）", "modify_equations", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string ModifyEquationsCore()
      {
          try
          {
              Debug.WriteLine("开始修改零件尺寸");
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
                  swApp.SendMsgToUser("请在零件或装配体中选中一个或多个对象（面/实体/组件等），或在装配体中直接右键以修改装配体尺寸");
                  return "未选中实体";
              }

              Debug.WriteLine($"目标零件数: {parts.Count}");
              var sourcePaths = parts.Select(p => p.GetPathName()?.Trim() ?? string.Empty).ToList();

              // 修改只落在独立新文件上：选中零件→另存独立新零件，选中装配体→另存独立新装配体，原文件不改动
              if (!IndependentDocumentCopyService.TryMakeIndependentCopies(swApp, parts, out List<ModelDoc2> independentDocs, out List<string> createdPaths, out List<string> copyErrors))
              {
                  string copyFail = "独立新文件失败，未做任何修改：" + string.Join("；", copyErrors);
                  Debug.WriteLine(copyFail);
                  swApp.SendMsgToUser(copyFail);
                  return copyFail;
              }

              string result = EquationModifier.ModifyDimensionsForParts(swApp, independentDocs, out bool anyApplied);
              string copyNames = string.Join("、", createdPaths.Select(Path.GetFileName));
              if (!anyApplied)
              {
                  // 取消或未应用任何修改：删掉独立副本，不留垃圾文件
                  IndependentDocumentCopyService.TryRemoveCopies(swApp, independentDocs, createdPaths, out List<string> removeWarnings);
                  string notApplied = result
                      + (removeWarnings.Count > 0
                          ? $"；独立新文件删除失败（请手动删除）：{copyNames}"
                          : "，已删除独立新文件");
                  Debug.WriteLine(notApplied);
                  swApp.SendMsgToUser(notApplied);
                  return notApplied;
              }

              // 按改动后的尺寸给副本起正式名（名称最大数换成新包围盒最大边；无法自动命名时弹窗必填，取消则中止并清理临时文件）
              if (!IndependentDocumentCopyService.TryRenameCopiesToSizeMatchedNames(
                      swApp, independentDocs, sourcePaths, createdPaths,
                      out List<string> renameNotices, out List<string> renameWarnings, out string nameCancelMessage))
              {
                  IndependentDocumentCopyService.TryRemoveCopies(swApp, independentDocs, createdPaths, out List<string> cancelRemoveWarnings);
                  string canceled = nameCancelMessage
                      + (cancelRemoveWarnings.Count > 0
                          ? "；临时文件删除失败（请手动删除）：" + string.Join("、", createdPaths.Select(Path.GetFileName))
                          : "，已删除临时新文件（原文件未修改）");
                  Debug.WriteLine(canceled);
                  swApp.SendMsgToUser(canceled);
                  return canceled;
              }

              if (!IndependentDocumentCopyService.TrySaveCopies(independentDocs, out List<string> saveErrors))
              {
                  string saveFail = $"尺寸已改到独立新文件 {string.Join("、", createdPaths.Select(Path.GetFileName))}，但保存失败：{string.Join("；", saveErrors)}";
                  Debug.WriteLine(saveFail);
                  swApp.SendMsgToUser(saveFail);
                  return saveFail;
              }

              bool allAssembly = independentDocs.All(d => d.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY);
              bool anyAssembly = independentDocs.Any(d => d.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY);
              string docNoun = allAssembly ? "装配体" : (anyAssembly ? "零件/装配体" : "零件");

              // 使独立收尾：把已打开装配体对原文件的引用切到新文件，装配体里看到的就是改过尺寸的新零件
              IndependentDocumentCopyService.TrySwitchReferencesToCopies(
                  swApp, sourcePaths, createdPaths,
                  out List<string> switchedAssemblies, out List<string> referenceWarnings);

              IndependentDocumentCopyService.TryActivateFirstCopy(swApp, independentDocs);
              string done = $"已独立新{docNoun}并完成尺寸修改（原文件未修改）：{string.Join("、", createdPaths)}";
              if (renameNotices.Count > 0)
              {
                  done += "；改名：" + string.Join("、", renameNotices);
              }

              if (renameWarnings.Count > 0)
              {
                  done += "；改名警告：" + string.Join("；", renameWarnings);
              }

              if (switchedAssemblies.Count > 0)
              {
                  done += "；装配体引用已切换：" + string.Join("、", switchedAssemblies);
              }

              if (referenceWarnings.Count > 0)
              {
                  done += "；引用切换警告：" + string.Join("；", referenceWarnings);
              }

              AiOperationBrief.Log($"改尺寸前独立：{done}");
              Debug.WriteLine(done);
              swApp.SendMsgToUser(done);
              return done;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"修改零件尺寸失败：{ex.Message}");
              swApp?.SendMsgToUser($"修改零件尺寸失败：{ex.Message}");
              return $"修改零件尺寸失败：{ex.Message}";
          }
      }

      private string ExecuteContextMenuCommand(string commandName)
      {
          try
          {
              if (PluginHotReload.TryReloadIfStaleHost(this, out _, out string reloadMsg, out bool reloadOk))
              {
                  if (!reloadOk)
                  {
                      Debug.WriteLine($"[实体右键菜单] {reloadMsg}");
                      swApp?.SendMsgToUser(reloadMsg);
                      return reloadMsg;
                  }

                  if (PluginHotReload.TryExecuteCommandOnActiveCore(commandName, out string? forwardErr))
                  {
                      return "ok";
                  }

                  string forwardFail = forwardErr ?? reloadMsg ?? "热重载后命令转发失败";
                  Debug.WriteLine($"[实体右键菜单] {forwardFail}");
                  swApp?.SendMsgToUser(forwardFail);
                  return forwardFail;
              }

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

          void TryAdd(ModelDoc2? doc)
          {
              if (doc == null)
              {
                  return;
              }

              int t = doc.GetType();
              if (t != (int)swDocumentTypes_e.swDocPART && t != (int)swDocumentTypes_e.swDocASSEMBLY)
              {
                  return;
              }

              string key = doc.GetPathName();
              if (string.IsNullOrEmpty(key))
              {
                  key = doc.GetTitle();
              }

              if (seen.Add(key))
              {
                  result.Add(doc);
              }
          }

          ModelDoc2? EnsurePartDocVisible(Component2 comp)
          {
              return EnsurePartDocVisibleFromComponent(swApp, comp);
          }

          var swSelMgr = (SelectionMgr)activeDoc.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);

          if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              if (n <= 0)
              {
                  return result;
              }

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
              // 装配体模式下，先收集选中组件的零件，再收集选中面/实体的零件，最后才加装配体兜底
              if (n > 0)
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

              // 没有选中任何组件/面时才加装配体自身（以支持修改装配体方程式）
              if (result.Count == 0)
              {
                  TryAdd(activeDoc);
              }
          }

          return result;
      }

      /// <summary>
      /// 从当前选中收集零件文档（绝不包含装配体本身），用于 new_drw_menu（2001）。
      /// </summary>
      private static List<ModelDoc2> CollectSelectedPartDocumentsExcludingAssembly(ModelDoc2 activeDoc)
      {
          var result = new List<ModelDoc2>();
          var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
          var swApp = AddinStudy.GetSwApp();

          void TryAdd(ModelDoc2? doc)
          {
              if (doc == null) return;
              if (doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY) return; // 排除装配体自身
              string key = doc.GetPathName();
              if (string.IsNullOrEmpty(key)) key = doc.GetTitle();
              if (seen.Add(key)) result.Add(doc);
          }

          ModelDoc2? EnsurePartDocVisible(Component2 comp)
          {
              return EnsurePartDocVisibleFromComponent(swApp, comp);
          }

          var swSelMgr = (SelectionMgr)activeDoc.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);

          if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
          {
              // 零件模式：选中面/实体时用零件自身
              if (n <= 0) return result;
              TryAdd(activeDoc);
              return result;
          }

          if (activeDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              // 装配体模式：只收集选中组件的零件，绝不加装配体自身
              if (n <= 0) return result;
              for (int i = 1; i <= n; i++)
              {
                  object selObj = swSelMgr.GetSelectedObject6(i, -1);
                  var comp = (Component2)swSelMgr.GetSelectedObjectsComponent3(i, -1);
                  if (comp == null && selObj is Component2 directComp) comp = directComp;

                  if (comp != null)
                  {
                      var partModelFromComp = EnsurePartDocVisible(comp);
                      TryAdd(partModelFromComp);
                      continue;
                  }

                  IBody2 body = null;
                  if (selObj is Face2 face) body = (IBody2)face.GetBody();
                  else if (selObj is IBody2 b) body = b;

                  if (body == null) continue;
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
        /// 右键菜单分组与排序（LocalizedName → 子菜单名 / 组序 / 组内序）。
        /// PopupItemName 用 <c>组名@显示名</c> 折叠为子菜单；组名为空则顶层显示。
        /// </summary>
        /// <summary>
        /// 必须显式选中对象才有意义的右键项：零件空白处也不注册。
        /// </summary>
        private static readonly HashSet<string> ContextMenuRequiresExplicitSelection =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "face_shortest_edge_rects",
                "create_square_tube_slot",
            };

        /// <summary>额外在特征树选中特征（swSelBODYFEATURES）时也注册右键的命令，如「重命名文件」改当前零件。</summary>
        private static readonly HashSet<string> ContextMenuFeatureSelectionCommands =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "rename_document_menu",
            };

        private static readonly Dictionary<string, (string Group, int GroupOrder, int ItemOrder)> ContextMenuPlacements =
            new Dictionary<string, (string Group, int GroupOrder, int ItemOrder)>(StringComparer.OrdinalIgnoreCase)
            {
                // 常用：顶层单独一行（组名为空）
                ["new_drw_menu"] = ("", 0, 0),
                ["copyfile"] = ("", 0, 1),
                ["calculate_part_quantity_menu"] = ("", 0, 2),

                ["register_topology_part_menu"] = ("拓扑库", 1, 0),
                ["query_current_part_category_type"] = ("拓扑库", 1, 1),
                ["mark_part_category"] = ("拓扑库", 1, 2),
                ["mark_square_tube"] = ("拓扑库", 1, 3),
                ["mark_machining_part"] = ("拓扑库", 1, 4),
                ["delete_part_category_label"] = ("拓扑库", 1, 5),
                ["mark_other_part"] = ("拓扑库", 1, 6),
                ["mark_purchased_part"] = ("拓扑库", 1, 7),
                ["mark_whole_machine_assembly"] = ("拓扑库", 1, 8),
                ["clear_whole_machine_assembly"] = ("拓扑库", 1, 9),
                ["mark_assembly_unit"] = ("拓扑库", 1, 10),
                ["clear_assembly_unit"] = ("拓扑库", 1, 11),
                ["mark_part_for_deletion"] = ("拓扑库", 1, 12),
                ["generate_part_thumbnail"] = ("拓扑库", 1, 13),
                ["delete_public_thumbnail"] = ("拓扑库", 1, 14),
                ["modify_part_stock"] = ("拓扑库", 1, 15),

                ["mark_painted_part_menu"] = ("喷漆", 2, 0),
                ["query_painted_part_menu"] = ("喷漆", 2, 1),
                ["delete_painted_part_menu"] = ("喷漆", 2, 2),

                ["new_drw_cnc_menu"] = ("工程图", 3, 0),
                ["asmnewdrw_menu"] = ("工程图", 3, 1),

                ["export_selected_to_step"] = ("导出", 4, 0),
                ["exportdwg_menu"] = ("导出", 4, 1),
                ["copy_current_sldprt_menu"] = ("导出", 4, 2),
                ["open_part_folder_menu"] = ("导出", 4, 3),
                ["open_plugin_log_menu"] = ("导出", 4, 4),
                ["export_drw_to_pdf"] = ("导出", 4, 5),

                ["check_k_factor"] = ("钣金", 5, 0),
                ["fix_bends_kcheck_menu"] = ("钣金", 5, 1),

                ["modify_equations"] = ("编辑", 6, 0),
                ["face_shortest_edge_rects"] = ("编辑", 6, 1),
                ["create_square_tube_slot"] = ("编辑", 6, 2),
                ["append_assembly_quantity"] = ("编辑", 6, 3),
                ["rename_document_menu"] = ("编辑", 6, 4),
                ["fillet_thickness_lines_r3"] = ("编辑", 6, 99),
                ["delete_dangling_annotations"] = ("草图", 7, 0),

                ["opendwg"] = ("工程图", 10, 0),
                ["close_delete_drw"] = ("工程图", 10, 1),
                ["open_dwg_folder_menu"] = ("工程图", 10, 2),
                ["add_drw_info_table"] = ("工程图", 10, 3),
                ["dimension_bends"] = ("标注", 11, 0),
                ["dimension_selected_view_overall_size"] = ("标注", 11, 1),
                ["dimension_thread_holes"] = ("标注", 11, 2),
                ["upload_part_modification_dimension"] = ("标注", 11, 3),
                ["check_selected_view_bend_line_endpoint"] = ("检查", 12, 0),
                ["check_selected_view_arc_bend_clearance"] = ("检查", 12, 1),
            };

        private static int GetContextMenuSortOrder(string localizedName, int commandId)
        {
            if (ContextMenuPlacements.TryGetValue(localizedName, out var placement))
                return placement.GroupOrder * 100 + placement.ItemOrder;
            return 90000 + commandId;
        }

        private static string BuildContextMenuPopupText(string displayName, string localizedName)
        {
            if (!ContextMenuPlacements.TryGetValue(localizedName, out var placement)
                || string.IsNullOrEmpty(placement.Group))
            {
                return displayName;
            }

            return $"{placement.Group}@{displayName}";
        }

        /// <summary>热重载时 SW 不会自动移除旧项，需循环 Remove 清掉历次重复注册。</summary>
        private const int MaxContextMenuDuplicateRemovals = 64;

        /// <summary>须在选中尺寸标注（swSelDIMENSIONS）时出现的右键项。</summary>
        private static readonly HashSet<string> ContextMenuDimensionSelectionCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "upload_part_modification_dimension",
        };

        /// <summary>须在选中草图对象（线段/点）时出现的右键项。</summary>
        private static readonly HashSet<string> ContextMenuSketchSelectionCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "fillet_thickness_lines_r3",
            "delete_dangling_annotations",
        };

        /// <summary>
        /// 移除已注册的图形区右键菜单项（Disconnect 与再次 Initialize 前调用）。
        /// </summary>
        public void PopupMenuCleanup()
        {
            try
            {
                if (swApp == null)
                {
                    return;
                }

                foreach (var entry in GetContextMenuCommandEntries())
                {
                    var attr = entry.Attr!;
                    string popupText = BuildContextMenuPopupText(attr.Name, attr.LocalizedName);
                    int[] docTypes = attr.DocumentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
                    int[] partAsmDocTypes = docTypes
                        .Where(t => t != (int)swDocumentTypes_e.swDocDRAWING)
                        .ToArray();
                    if (partAsmDocTypes.Length > 0)
                    {
                        UnregisterContextMenuForCommonSelections(popupText, attr.LocalizedName, partAsmDocTypes, attr.ShowOnBlankSelection);
                    }

                    if (docTypes.Contains((int)swDocumentTypes_e.swDocDRAWING))
                    {
                        UnregisterDrawingContextMenu(popupText, attr.LocalizedName);
                    }

                    if (ContextMenuDimensionSelectionCommands.Contains(attr.LocalizedName))
                    {
                        UnregisterDimensionContextMenu(popupText, attr.LocalizedName, docTypes);
                    }

                    if (ContextMenuSketchSelectionCommands.Contains(attr.LocalizedName))
                    {
                        UnregisterSketchContextMenu(popupText, attr.LocalizedName, partAsmDocTypes);
                    }
                }

                // 热重载：清理更名/改组前的旧右键文案，避免残留重复项
                UnregisterDrawingContextMenu("工程图@复制DWG文件到剪贴板", "copyfile");
                UnregisterDrawingContextMenu("复制DWG文件到剪贴板", "copyfile");
                UnregisterDrawingContextMenu("工程图@复制工程图到剪贴板", "copyfile");
                UnregisterContextMenuForCommonSelections(
                    "导出@打包模型",
                    "pack_model_menu",
                    new[] { (int)swDocumentTypes_e.swDocASSEMBLY },
                    showOnBlankSelection: true);
                UnregisterContextMenuForCommonSelections(
                    "打包模型",
                    "pack_model_menu",
                    new[] { (int)swDocumentTypes_e.swDocASSEMBLY },
                    showOnBlankSelection: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[实体右键菜单] 清理失败：{ex.Message}");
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

                PopupMenuCleanup();

                foreach (var entry in GetContextMenuCommandEntries())
                {
                    var attr = entry.Attr!;
                    string popupText = BuildContextMenuPopupText(attr.Name, attr.LocalizedName);
                    int[] docTypes = attr.DocumentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
                    int[] partAsmDocTypes = docTypes
                        .Where(t => t != (int)swDocumentTypes_e.swDocDRAWING)
                        .ToArray();
                    if (partAsmDocTypes.Length > 0)
                    {
                        RegisterContextMenuForCommonSelections(popupText, attr.LocalizedName, partAsmDocTypes, attr.ShowOnBlankSelection);
                    }

                    if (docTypes.Contains((int)swDocumentTypes_e.swDocDRAWING))
                    {
                        RegisterDrawingContextMenu(popupText, attr.LocalizedName);
                    }

                    if (ContextMenuDimensionSelectionCommands.Contains(attr.LocalizedName))
                    {
                        RegisterDimensionContextMenu(popupText, attr.LocalizedName, docTypes);
                    }

                    if (ContextMenuSketchSelectionCommands.Contains(attr.LocalizedName))
                    {
                        RegisterSketchContextMenu(popupText, attr.LocalizedName, partAsmDocTypes);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[实体右键菜单] 初始化失败：{ex.Message}");
            }
        }

        private List<(MethodInfo Method, CommandAttribute Attr)> GetContextMenuCommandEntries()
        {
            var type = GetType();
            return _commandRegistry.Values
                .Select(method => (Method: method, Attr: method.GetCustomAttribute<CommandAttribute>()))
                .Where(x => x.Attr != null && x.Attr.Source == CommandSource.ContextMenu)
                .Where(x => type.GetMethod(x.Attr!.LocalizedName, BindingFlags.Public | BindingFlags.Instance) != null)
                .OrderBy(x => GetContextMenuSortOrder(x.Attr!.LocalizedName, x.Attr!.Id))
                .Select(x => (x.Method, x.Attr!))
                .ToList();
        }

        private void RemoveContextMenuPopupItems(int docType, int selectType, string menuText, string callbackName)
        {
            for (int i = 0; i < MaxContextMenuDuplicateRemovals; i++)
            {
                if (!swApp!.RemoveMenuPopupItem2(docType, addinCookieID, selectType, menuText, callbackName, "", "", ""))
                {
                    break;
                }
            }
        }

        /// <summary>
        /// 图形区空白/无选中时的右键 SelectType。
        /// 注意：不要用 -1（那是 SelectionMgr 的 Mark，不是 swSelectType）。
        /// Adze 等现成插件对空白画布用 swSelNOTHING；swSelEMPTYSPACE 为图形区空白专用。
        /// </summary>
        private static readonly int[] ContextMenuBlankSelectTypes =
        {
            (int)swSelectType_e.swSelNOTHING,
            (int)swSelectType_e.swSelEMPTYSPACE,
        };

        /// <summary>
        /// 工程图图形区右键：选中视图、图纸，或空白处。
        /// </summary>
        private void RegisterDrawingContextMenu(string menuText, string callbackName)
        {
            int docType = (int)swDocumentTypes_e.swDocDRAWING;
            var selectTypes = new List<int>
            {
                (int)swSelectType_e.swSelDRAWINGVIEWS,
                (int)swSelectType_e.swSelSHEETS,
            };
            selectTypes.AddRange(ContextMenuBlankSelectTypes);

            foreach (int selectType in selectTypes.Distinct())
            {
                swApp.AddMenuPopupItem3(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
            }
        }

        private void UnregisterDrawingContextMenu(string menuText, string callbackName)
        {
            int docType = (int)swDocumentTypes_e.swDocDRAWING;
            var selectTypes = new List<int>
            {
                (int)swSelectType_e.swSelDRAWINGVIEWS,
                (int)swSelectType_e.swSelSHEETS,
                -1, // 历史误用的 Mark，热重载时清掉
            };
            selectTypes.AddRange(ContextMenuBlankSelectTypes);

            foreach (int selectType in selectTypes.Distinct())
            {
                RemoveContextMenuPopupItems(docType, selectType, menuText, callbackName);
            }
        }

        /// <summary>零件 / 工程图：选中尺寸标注（swSelDIMENSIONS）时右键。</summary>
        private void RegisterDimensionContextMenu(string menuText, string callbackName, int[] documentTypes)
        {
            int[] docTypes = documentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
            int[] selectTypes =
            {
                (int)swSelectType_e.swSelDIMENSIONS,
            };

            foreach (int docType in docTypes)
            {
                foreach (int selectType in selectTypes)
                {
                    swApp!.AddMenuPopupItem3(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
                }
            }
        }

        private void UnregisterDimensionContextMenu(string menuText, string callbackName, int[] documentTypes)
        {
            int[] docTypes = documentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
            int[] selectTypes =
            {
                (int)swSelectType_e.swSelDIMENSIONS,
            };

            foreach (int docType in docTypes)
            {
                foreach (int selectType in selectTypes)
                {
                    RemoveContextMenuPopupItems(docType, selectType, menuText, callbackName);
                }
            }
        }

        private void RegisterContextMenuForCommonSelections(
            string menuText,
            string callbackName,
            int[] documentTypes,
            bool showOnBlankSelection = false)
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
                    swApp.AddMenuPopupItem3(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
                }

                if (ContextMenuFeatureSelectionCommands.Contains(callbackName))
                {
                    // 特征树右键也注册（swSelBODYFEATURES 为通用特征类型；如「重命名文件」在特征树上改当前零件）
                    swApp.AddMenuPopupItem3(docType, addinCookieID, (int)swSelectType_e.swSelBODYFEATURES, menuText, callbackName, "", "", "");
                }

                if (ShouldRegisterContextMenuOnBlank(docType, callbackName, showOnBlankSelection))
                {
                    foreach (int blankSelectType in ContextMenuBlankSelectTypes)
                    {
                        swApp.AddMenuPopupItem3(docType, addinCookieID, blankSelectType, menuText, callbackName, "", "", "");
                    }
                }
            }
        }

        /// <summary>
        /// 空白处是否注册：零件下默认注册（无选中回退当前零件）；装配体仅 <see cref="CommandAttribute.ShowOnBlankSelection"/>。
        /// SelectType 须为 <see cref="swSelectType_e.swSelNOTHING"/> / <see cref="swSelectType_e.swSelEMPTYSPACE"/>，不能用 -1。
        /// </summary>
        private static bool ShouldRegisterContextMenuOnBlank(
            int docType,
            string callbackName,
            bool showOnBlankSelection)
        {
            if (ContextMenuRequiresExplicitSelection.Contains(callbackName))
            {
                return false;
            }

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                return true;
            }

            return showOnBlankSelection;
        }

        /// <summary>零件 / 装配体：选中线段、点等草图对象时右键。</summary>
        private void RegisterSketchContextMenu(string menuText, string callbackName, int[] documentTypes)
        {
            int[] docTypes = documentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
            int[] selectTypes =
            {
                (int)swSelectType_e.swSelSKETCHSEGS,
                (int)swSelectType_e.swSelSKETCHPOINTS,
            };

            foreach (int docType in docTypes)
            {
                foreach (int selectType in selectTypes)
                {
                    swApp!.AddMenuPopupItem3(docType, addinCookieID, selectType, menuText, callbackName, "", "", "");
                }
            }
        }

        private void UnregisterSketchContextMenu(string menuText, string callbackName, int[] documentTypes)
        {
            int[] docTypes = documentTypes?.Where(t => t > 0).Distinct().ToArray() ?? Array.Empty<int>();
            int[] selectTypes =
            {
                (int)swSelectType_e.swSelSKETCHSEGS,
                (int)swSelectType_e.swSelSKETCHPOINTS,
            };

            foreach (int docType in docTypes)
            {
                foreach (int selectType in selectTypes)
                {
                    RemoveContextMenuPopupItems(docType, selectType, menuText, callbackName);
                }
            }
        }

        private void UnregisterContextMenuForCommonSelections(
            string menuText,
            string callbackName,
            int[] documentTypes,
            bool showOnBlankSelection = false)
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
                    RemoveContextMenuPopupItems(docType, selectType, menuText, callbackName);
                }

                if (ContextMenuFeatureSelectionCommands.Contains(callbackName))
                {
                    // 与注册侧的特征树项对称，热重载时一并清掉
                    RemoveContextMenuPopupItems(docType, (int)swSelectType_e.swSelBODYFEATURES, menuText, callbackName);
                }

                // 热重载清理：空白处（正确类型 + 历史误用的 -1）
                foreach (int blankSelectType in ContextMenuBlankSelectTypes)
                {
                    RemoveContextMenuPopupItems(docType, blankSelectType, menuText, callbackName);
                }

                RemoveContextMenuPopupItems(docType, -1, menuText, callbackName);
            }
        }

      public string generate_part_thumbnail()
      {
          return ExecuteContextMenuCommand("generate_part_thumbnail");
      }

      [SolidWorksAddinStudy.Command(2033, "生成缩略图", "等轴测居中 SaveBMP 截图并上传到缩略图数据库（part_thumbnails；单独给当前选中零件/子装配体）", "generate_part_thumbnail", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = true, Source = CommandSource.ContextMenu)]
      private string GeneratePartThumbnailFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              if (!TryResolvePaintTargetPathFromContextSelection(out string fullPath, out string err))
              {
                  Debug.WriteLine(err ?? "未选中可解析的零件/子装配体");
                  swApp.SendMsgToUser(err ?? "请先选中一个零件或子装配体（面/实体/组件）");
                  return err ?? "未选中有效对象";
              }

              string? entityName = null;
              string? referencedConfig = null;
              try
              {
                  var activeModel = (ModelDoc2)swApp.ActiveDoc;
                  if (activeModel != null
                      && activeModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                  {
                      var selMgr = (SelectionMgr)activeModel.SelectionManager;
                      int n = selMgr.GetSelectedObjectCount2(-1);
                      for (int i = 1; i <= n; i++)
                      {
                          var comp = selMgr.GetSelectedObjectsComponent3(i, -1) as Component2;
                          if (comp == null && selMgr.GetSelectedObject6(i, -1) is Component2 direct)
                          {
                              comp = direct;
                          }

                          if (comp == null)
                          {
                              continue;
                          }

                          string? cfg = comp.ReferencedConfiguration;
                          if (!string.IsNullOrWhiteSpace(cfg))
                          {
                              referencedConfig = cfg.Trim();
                          }

                          break;
                      }
                  }

                  if (fullPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                      && TryGetTargetPartFromContextSelection(out var targetPart)
                      && targetPart != null)
                  {
                      entityName = TryGetSelectedSolidBodyName(targetPart);
                  }
              }
              catch (Exception ex)
              {
                  Debug.WriteLine($"解析缩略图配置/实体名失败（可忽略）: {ex.Message}");
              }

              if (!asm2bom.TryGenerateAndUpsertThumbnailViaSaveBmp(
                      swApp,
                      fullPath,
                      out string msg,
                      referencedConfig,
                      entityName))
              {
                  swApp.SendMsgToUser(msg);
                  return msg;
              }

              Debug.WriteLine(msg);
              swApp.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"右键生成缩略图失败：{ex.Message}");
              swApp?.SendMsgToUser($"右键生成缩略图失败：{ex.Message}");
              return $"右键生成缩略图失败：{ex.Message}";
          }
      }

      public string delete_public_thumbnail()
      {
          return ExecuteContextMenuCommand("delete_public_thumbnail");
      }

      [SolidWorksAddinStudy.Command(2028, "删除公网缩略图", "删除所选零件/子装配体在公网数据库中的缩略图缓存", "delete_public_thumbnail", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
      private string DeleteSelectedPartPublicThumbnailFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              // 与喷漆/装配体标注同源：支持选中零件或子装配体（勿用仅零件的 TryGetTargetPart…）
              if (!TryResolvePaintTargetPathFromContextSelection(out string fullPath, out string err))
              {
                  Debug.WriteLine(err ?? "未选中可解析的零件/子装配体");
                  swApp.SendMsgToUser(err ?? "请先选中一个零件或子装配体（面/实体/组件）");
                  return err ?? "未选中有效对象";
              }

              if (string.IsNullOrEmpty(fullPath))
              {
                  Debug.WriteLine("文档尚未保存");
                  swApp.SendMsgToUser("请先保存文档");
                  return "文档尚未保存";
              }

              string partName = Path.GetFileNameWithoutExtension(fullPath);
              string kind = fullPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) ? "装配体" : "零件";
              int deleted = PartThumbnailStore.Shared.DeletePublicThumbnail(partName, fullPath);
              string msg = deleted > 0
                  ? $"已删除 {deleted} 条公网缩略图记录（{kind}：{partName}）"
                  : $"未找到公网缩略图记录（{kind}：{partName}）";
              Debug.WriteLine(msg);
              swApp.SendMsgToUser(msg);
              return msg;
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"删除公网缩略图失败：{ex.Message}");
              swApp?.SendMsgToUser($"删除公网缩略图失败：{ex.Message}");
              return $"删除公网缩略图失败：{ex.Message}";
          }
      }

      public string modify_part_stock()
      {
          return ExecuteContextMenuCommand("modify_part_stock");
      }

      [SolidWorksAddinStudy.Command(2035, "修改零件库存数量", "修改当前选中零件的库存数量（写入公网 part_inventory 表，按 partName+partType 联合主键，零件/装配体右键都可用）", "modify_part_stock", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
      private string ModifyPartStockFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              if (!TryGetTargetPartFromContextSelection(out var targetPart) || targetPart == null)
              {
                  Debug.WriteLine("未选中可解析的零件对象");
                  swApp.SendMsgToUser("请先选中一个对象（面/实体/组件）");
                  return "未选中有效对象";
              }

              string fullPath = targetPart.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(fullPath))
              {
                  Debug.WriteLine("文档尚未保存");
                  swApp.SendMsgToUser("请先保存文档");
                  return "文档尚未保存";
              }

              string partName = Path.GetFileNameWithoutExtension(fullPath);
              string defaultPartType = ReadDefaultPartTypeFromDoc(targetPart);
              string normalizedDefaultType = PartStockService.NormalizePartType(defaultPartType);

              int currentStock = 0;
              string currentNote = string.Empty;
              bool hasRemote = PartStockService.TryGetStock(partName, normalizedDefaultType, out int remoteStock, out string? remoteNote);
              if (hasRemote)
              {
                  currentStock = remoteStock;
                  currentNote = remoteNote ?? string.Empty;
              }

              if (!TryPromptPartStock(
                      partName,
                      fullPath,
                      defaultPartType,
                      currentStock,
                      currentNote,
                      hasRemote,
                      out int newStock,
                      out string newPartType,
                      out string newNote,
                      out bool cancelled))
              {
                  if (cancelled)
                  {
                      swApp?.SendMsgToUser("已取消修改库存数量");
                      return "已取消";
                  }

                  swApp?.SendMsgToUser("库存数量输入无效，未修改");
                  return "输入无效";
              }

              string finalPartType = PartStockService.NormalizePartType(newPartType);
              string finalNote = (newNote ?? string.Empty).Trim();

              if (hasRemote
                  && newStock == currentStock
                  && string.Equals(finalPartType, normalizedDefaultType, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(finalNote, currentNote ?? string.Empty, StringComparison.Ordinal))
              {
                  string noChange = $"库存数量未变更：{partName}（{finalPartType}）= {newStock}";
                  Debug.WriteLine(noChange);
                  swApp?.SendMsgToUser(noChange);
                  return noChange;
              }

              if (!PartStockService.TrySetStock(
                      partName,
                      finalPartType,
                      newStock,
                      finalNote,
                      out string? stockErr))
              {
                  string fail = $"写入公网库存失败：{stockErr}";
                  Debug.WriteLine(fail);
                  swApp?.SendMsgToUser(fail);
                  return fail;
              }

              string ok = $"已更新库存数量：{partName}（{finalPartType}）{currentStock} → {newStock}（公网）";
              Debug.WriteLine(ok);
              swApp?.SendMsgToUser(ok);
              return ok;
          }
          catch (Exception ex)
          {
              string err = $"修改零件库存数量失败：{ex.Message}";
              Debug.WriteLine(err);
              swApp?.SendMsgToUser(err);
              return err;
          }
      }

      private static readonly string[] PartStockPartTypeCandidates =
      {
          "文档类别",
          "零件类别",
          "类别",
      };

      private static string ReadDefaultPartTypeFromDoc(ModelDoc2 partDoc)
      {
          if (partDoc == null)
          {
              return "其他";
          }

          foreach (string scope in new[] { string.Empty, "Default" })
          {
              foreach (string key in PartStockPartTypeCandidates)
              {
                  try
                  {
                      string raw = partDoc.GetCustomInfoValue(scope, key)?.Trim() ?? string.Empty;
                      if (!string.IsNullOrEmpty(raw))
                      {
                          return raw;
                      }
                  }
                  catch
                  {
                      // ignore
                  }
              }
          }

          return "其他";
      }

      private static bool TryPromptPartStock(
          string partName,
          string partPath,
          string defaultPartType,
          int currentStock,
          string currentNote,
          bool hasRemote,
          out int newStock,
          out string newPartType,
          out string newNote,
          out bool cancelled)
      {
          newStock = 0;
          newPartType = string.Empty;
          newNote = string.Empty;
          cancelled = false;

          using var form = new Form
          {
              Text = "修改零件库存数量",
              Size = new System.Drawing.Size(560, 280),
              StartPosition = FormStartPosition.CenterScreen,
              FormBorderStyle = FormBorderStyle.FixedDialog,
              MaximizeBox = false,
              MinimizeBox = false,
          };

          var docLabel = new Label
          {
              Text = $"零件：{partName}",
              Left = 12,
              Top = 12,
              Width = 520,
              Font = new System.Drawing.Font(System.Drawing.SystemFonts.MessageBoxFont ?? System.Drawing.SystemFonts.DefaultFont, System.Drawing.FontStyle.Bold),
          };
          form.Controls.Add(docLabel);

          var pathLabel = new Label
          {
              Text = $"路径：{partPath}",
              Left = 12,
              Top = 34,
              Width = 520,
              AutoEllipsis = true,
          };
          form.Controls.Add(pathLabel);

          var currentLabel = new Label
          {
              Text = hasRemote
                  ? $"公网当前库存：{currentStock}（备注：{(string.IsNullOrEmpty(currentNote) ? "—" : currentNote)}）"
                  : "公网无该零件（按 partName + partType 联合主键）记录",
              Left = 12,
              Top = 58,
              Width = 520,
          };
          form.Controls.Add(currentLabel);

          var typeLabel = new Label
          {
              Text = "零件类型：",
              Left = 12,
              Top = 92,
              Width = 90,
          };
          form.Controls.Add(typeLabel);

          var typeBox = new ComboBox
          {
              Left = 110,
              Top = 88,
              Width = 200,
              DropDownStyle = ComboBoxStyle.DropDown,
          };
          typeBox.Items.AddRange(PartStockService.KnownPartTypes);
          string trimmedDefault = (defaultPartType ?? string.Empty).Trim();
          if (string.IsNullOrEmpty(trimmedDefault))
          {
              trimmedDefault = "其他";
          }

          int defaultIdx = typeBox.Items.IndexOf(trimmedDefault);
          if (defaultIdx < 0)
          {
              typeBox.Items.Add(trimmedDefault);
              defaultIdx = typeBox.Items.IndexOf(trimmedDefault);
          }

          typeBox.SelectedIndex = defaultIdx >= 0 ? defaultIdx : 0;
          form.Controls.Add(typeBox);

          var qtyLabel = new Label
          {
              Text = "新库存数量：",
              Left = 320,
              Top = 92,
              Width = 100,
          };
          form.Controls.Add(qtyLabel);

          var qtyBox = new NumericUpDown
          {
              Left = 420,
              Top = 88,
              Width = 120,
              Minimum = 0,
              Maximum = 999999,
              Value = currentStock < 0 ? 0 : (currentStock > 999999 ? 999999 : currentStock),
          };
          form.Controls.Add(qtyBox);

          var noteLabel = new Label
          {
              Text = "备注：",
              Left = 12,
              Top = 128,
              Width = 60,
          };
          form.Controls.Add(noteLabel);

          var noteBox = new TextBox
          {
              Left = 80,
              Top = 124,
              Width = 460,
              Text = currentNote ?? string.Empty,
          };
          form.Controls.Add(noteBox);

          var okButton = new Button
          {
              Text = "确定",
              Left = 360,
              Top = 188,
              Width = 80,
              Height = 32,
              DialogResult = DialogResult.OK,
          };

          var cancelButton = new Button
          {
              Text = "取消",
              Left = 450,
              Top = 188,
              Width = 80,
              Height = 32,
              DialogResult = DialogResult.Cancel,
          };

          form.Controls.Add(okButton);
          form.Controls.Add(cancelButton);
          form.AcceptButton = okButton;
          form.CancelButton = cancelButton;

          DialogResult result = form.ShowDialog();
          if (result != DialogResult.OK)
          {
              cancelled = true;
              return false;
          }

          newStock = (int)qtyBox.Value;
          if (newStock < 0)
          {
              newStock = 0;
          }

          newPartType = (typeBox.SelectedItem?.ToString() ?? trimmedDefault).Trim();
          if (string.IsNullOrEmpty(newPartType))
          {
              newPartType = "其他";
          }

          newNote = noteBox.Text ?? string.Empty;
          return true;
      }

      public string rename_document_menu()
      {
          return ExecuteContextMenuCommand("rename_document_menu");
      }

      [SolidWorksAddinStudy.Command(2036, "重命名文件", "重命名当前/选中的零件或子装配体文件（RenameDocument）：零件文档改当前零件；装配体编辑零件状态下改正在编辑的零件；选中组件改该组件；空白处右键改装配体自身；引用它的已打开装配体会同步保存；未保存文档不可改名", "rename_document_menu", (int)swDocumentTypes_e.swDocPART, (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false, ShowOnBlankSelection = true, Source = CommandSource.ContextMenu)]
      private string RenameDocumentFromContextMenu()
      {
          try
          {
              if (swApp == null)
              {
                  return "SolidWorks 未初始化";
              }

              var activeModel = (ModelDoc2)swApp.ActiveDoc;
              if (activeModel == null)
              {
                  swApp.SendMsgToUser("请先打开一个文档");
                  return "没有打开的文档";
              }

              if (!TryResolveRenameTargetFromContextSelection(out var targetDoc, out _, out string resolveErr))
              {
                  swApp.SendMsgToUser(resolveErr ?? "未能解析重命名目标");
                  return resolveErr ?? "未能解析重命名目标";
              }

              string oldPath = targetDoc.GetPathName()?.Trim() ?? string.Empty;
              int docType = targetDoc.GetType();
              string targetLabel = (docType == (int)swDocumentTypes_e.swDocASSEMBLY ? "装配体：" : "零件：")
                  + Path.GetFileNameWithoutExtension(oldPath);

              if (!RenameDocumentService.TryPromptNewName(oldPath, targetLabel, out string newName, out bool cancelled))
              {
                  if (cancelled)
                  {
                      return "已取消";
                  }

                  swApp.SendMsgToUser("新名称为空，未改名");
                  return "新名称为空";
              }

              if (!RenameDocumentService.TryRename(swApp, targetDoc, newName, out string oldPathOut, out string newPath, out string renameError))
              {
                  string fail = $"重命名失败：{renameError}";
                  Debug.WriteLine(fail);
                  swApp.SendMsgToUser(fail);
                  return fail;
              }

              string okMsg = $"已重命名：{Path.GetFileName(oldPathOut)} → {Path.GetFileName(newPath)}";
              Debug.WriteLine(okMsg);
              swApp.SendMsgToUser(okMsg);
              return okMsg;
          }
          catch (Exception ex)
          {
              string err = $"重命名文件失败：{ex.Message}";
              Debug.WriteLine(err);
              swApp?.SendMsgToUser(err);
              return err;
          }
      }

      /// <summary>
      /// 右键重命名目标：零件文档取自身；装配体「编辑零件」状态取正在编辑的零件；
      /// 装配体中选中组件取该组件文档（零件或子装配体），无选中取装配体自身。
      /// </summary>
      private bool TryResolveRenameTargetFromContextSelection(
          out ModelDoc2 targetDoc,
          out Component2? contextComponent,
          out string errorMessage)
      {
          targetDoc = null;
          contextComponent = null;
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
              string partPath = activeModel.GetPathName()?.Trim() ?? string.Empty;
              if (string.IsNullOrEmpty(partPath))
              {
                  swApp.SendMsgToUser("当前零件尚未保存，请先保存");
                  errorMessage = "零件未保存";
                  return false;
              }

              targetDoc = activeModel;
              return true;
          }

          if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
          {
              swApp.SendMsgToUser("请在零件或装配体中使用「重命名文件」");
              errorMessage = "文档类型不支持";
              return false;
          }

          string activePath = activeModel.GetPathName()?.Trim() ?? string.Empty;

          var swSelMgr = (SelectionMgr)activeModel.SelectionManager;
          int n = swSelMgr.GetSelectedObjectCount2(-1);

          // 「编辑零件」状态下：没点中其它组件时（空白/特征右键），改名目标取正在编辑的当前零件
          bool hasEditTarget = TryResolveInContextEditTarget(activeModel, activePath, out Component2? editComp, out ModelDoc2 editTargetDoc);

          if (n > 0)
          {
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

                  if (comp == null)
                  {
                      continue;
                  }

                  var compDoc = EnsurePartDocVisibleFromComponent(swApp, comp);
                  string compPath = compDoc?.GetPathName()?.Trim() ?? string.Empty;
                  if (compDoc == null || string.IsNullOrEmpty(compPath))
                  {
                      continue;
                  }

                  // 装配体自身镜像/递归引用组件跳过，避免把活动装配体当成改名目标
                  if (string.Equals(compPath, activePath, StringComparison.OrdinalIgnoreCase))
                  {
                      continue;
                  }

                  targetDoc = compDoc;
                  contextComponent = comp;
                  return true;
              }

              // 选中了面/特征等非组件对象且正在编辑零件：改正在编辑的零件
              if (hasEditTarget)
              {
                  targetDoc = editTargetDoc;
                  contextComponent = editComp;
                  return true;
              }

              swApp.SendMsgToUser("请选中要改名的零件或子装配体组件（须已保存）");
              errorMessage = "未选中可重命名的组件";
              return false;
          }

          if (hasEditTarget)
          {
              targetDoc = editTargetDoc;
              contextComponent = editComp;
              return true;
          }

          if (string.IsNullOrEmpty(activePath))
          {
              swApp.SendMsgToUser("当前装配体尚未保存，请先保存");
              errorMessage = "装配体未保存";
              return false;
          }

          if (!activePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
          {
              swApp.SendMsgToUser("当前文档不是已保存的装配体");
              errorMessage = "不是装配体文件";
              return false;
          }

          targetDoc = activeModel;
          return true;
      }

      /// <summary>
      /// 「编辑零件」状态下解析正在编辑的零件为改名目标；
      /// 未处于编辑状态、文档不可用或编辑的是装配体自身时返回 false（回落选中/空白逻辑）。
      /// </summary>
      private bool TryResolveInContextEditTarget(
          ModelDoc2 assemblyDoc,
          string activePath,
          out Component2? editComponent,
          out ModelDoc2 targetDoc)
      {
          targetDoc = null!;
          editComponent = null;
          try
          {
              editComponent = ((AssemblyDoc)assemblyDoc).GetEditTargetComponent();
          }
          catch (Exception ex)
          {
              Debug.WriteLine($"[重命名文件] GetEditTargetComponent 失败: {ex.Message}");
          }

          if (editComponent == null)
          {
              return false;
          }

          var editDoc = EnsurePartDocVisibleFromComponent(swApp, editComponent);
          string editDocPath = editDoc?.GetPathName()?.Trim() ?? string.Empty;
          if (editDoc == null
              || string.IsNullOrEmpty(editDocPath)
              || string.Equals(editDocPath, activePath, StringComparison.OrdinalIgnoreCase))
          {
              Debug.WriteLine("[重命名文件] 编辑目标不可用，回落按选中/空白逻辑处理");
              return false;
          }

          targetDoc = editDoc;
          return true;
      }

    }
}
