using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        private ICommandManager? iCmdMgr;

        // 换 ID 避开 SW 对旧 CommandGroup 标题/按钮名的注册表缓存
        private const int PluginToolsCommandGroupId = 5002;
        private const int LegacyPluginToolsCommandGroupId = 5001;
        private const string PluginRibbonTabTitle = "插件";
        private const string LegacyPluginToolsTabTitle = "插件工具";
        private const int PartDrawingStatusCommandId = 1080;
        private const int OpenPluginToolsCommandId = 1081;

        /// <summary>Ribbon「插件」页签上的固定按钮（名称必须互不相同）。</summary>
        private static readonly (int Id, string Name, string Tooltip)[] RibbonMenuCommands =
        {
            (PartDrawingStatusCommandId, "零件出图状态", "打开零件出图状态窗口（筛选 / 刷新 / 选中 / 标记 / SLDDRW）"),
            (OpenPluginToolsCommandId, "命令列表", "打开插件命令列表（筛选 / 执行）"),
        };

        /// <summary>
        /// 在 Ribbon / 菜单注册「零件出图状态」「命令列表」按钮。
        /// </summary>
        private void AddCommandMgr()
        {
            try
            {
                if (swApp == null)
                {
                    Debug.WriteLine("[AddCommandMgr] SolidWorks 未初始化");
                    return;
                }

                iCmdMgr = swApp.GetCommandManager(addinCookieID);
                if (iCmdMgr == null)
                {
                    Debug.WriteLine("[AddCommandMgr] 无法获取 ICommandManager");
                    return;
                }

                RemovePluginToolsCommandMgr();

                int cmdGroupErr = 0;
                var cmdGroup = iCmdMgr.CreateCommandGroup2(
                    PluginToolsCommandGroupId,
                    PluginRibbonTabTitle,
                    "插件命令",
                    "",
                    -1,
                    true,
                    ref cmdGroupErr);

                if (cmdGroup == null)
                {
                    Debug.WriteLine($"[AddCommandMgr] CreateCommandGroup2 失败，err={cmdGroupErr}");
                    return;
                }

                TryApplyCommandGroupIcons(cmdGroup);

                int menuToolbarOption = (int)(swCommandItemType_e.swMenuItem | swCommandItemType_e.swToolbarItem);
                var itemIndexes = new List<int>(RibbonMenuCommands.Length);

                for (int i = 0; i < RibbonMenuCommands.Length; i++)
                {
                    var cmd = RibbonMenuCommands[i];
                    int itemIndex = cmdGroup.AddCommandItem2(
                        cmd.Name,
                        -1,
                        cmd.Tooltip,
                        cmd.Name,
                        0,
                        $"FunctionProxy({cmd.Id})",
                        $"EnableFunction({cmd.Id})",
                        cmd.Id,
                        menuToolbarOption);
                    itemIndexes.Add(itemIndex);
                    Debug.WriteLine($"[AddCommandMgr] 注册「{cmd.Name}」({cmd.Id}) -> index={itemIndex}");
                }

                cmdGroup.HasToolbar = true;
                cmdGroup.HasMenu = true;
                cmdGroup.Activate();

                var allDocTypes = new[]
                {
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swDocumentTypes_e.swDocDRAWING,
                };

                foreach (int docType in allDocTypes)
                {
                    // 1080 仅装配体；1081 全文档类型。
                    var indexesForDoc = new List<int>();
                    for (int i = 0; i < RibbonMenuCommands.Length; i++)
                    {
                        int id = RibbonMenuCommands[i].Id;
                        if (id == PartDrawingStatusCommandId
                            && docType != (int)swDocumentTypes_e.swDocASSEMBLY)
                        {
                            continue;
                        }

                        indexesForDoc.Add(i);
                    }

                    if (indexesForDoc.Count == 0)
                    {
                        continue;
                    }

                    CommandTab? cmdTab = iCmdMgr.GetCommandTab(docType, PluginRibbonTabTitle);
                    if (cmdTab != null)
                    {
                        iCmdMgr.RemoveCommandTab(cmdTab);
                        cmdTab = null;
                    }

                    cmdTab = iCmdMgr.AddCommandTab(docType, PluginRibbonTabTitle);
                    if (cmdTab == null)
                    {
                        Debug.WriteLine($"[AddCommandMgr] AddCommandTab 失败 docType={docType}");
                        continue;
                    }

                    CommandTabBox? cmdBox = cmdTab.AddCommandTabBox();
                    if (cmdBox == null)
                    {
                        continue;
                    }

                    var cmdIDs = new List<int>();
                    var showText = new List<int>();
                    foreach (int orderIndex in indexesForDoc)
                    {
                        int swIndex = itemIndexes[orderIndex];
                        if (swIndex < 0)
                        {
                            swIndex = orderIndex;
                        }

                        cmdIDs.Add(cmdGroup.get_CommandID(swIndex));
                        showText.Add((int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow);
                    }

                    cmdBox.AddCommands(cmdIDs.ToArray(), showText.ToArray());
                }

                Debug.WriteLine("[AddCommandMgr] Ribbon「插件」页签已注册：零件出图状态 / 命令列表");
            }
            catch (Exception ex)
            {
                swApp?.SendMsgToUser($"注册插件 Ribbon 按钮失败：{ex.Message}");
                Debug.WriteLine($"[AddCommandMgr] {ex}");
            }
        }

        /// <summary>移除 CommandManager 注册的「插件」Ribbon/菜单组（含旧版「插件工具」残留）。</summary>
        private void RemovePluginToolsCommandMgr()
        {
            try
            {
                if (swApp == null)
                {
                    return;
                }

                iCmdMgr = swApp.GetCommandManager(addinCookieID);
                if (iCmdMgr == null)
                {
                    return;
                }

                var docTypes = new[]
                {
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swDocumentTypes_e.swDocDRAWING,
                };

                // 「调试工具」是旧版调试构建遗留的 CommandManager 页签（当前源码已无此页签，
                // 但 SW 会把历史页签缓存在 HKCU\...\CommandManager\*Context\TabN 并随插件加载恢复）。
                string[] tabTitles = { PluginRibbonTabTitle, LegacyPluginToolsTabTitle, "调试工具" };
                foreach (int docType in docTypes)
                {
                    foreach (string tabTitle in tabTitles)
                    {
                        try
                        {
                            CommandTab? tab = iCmdMgr.GetCommandTab(docType, tabTitle);
                            if (tab != null)
                            {
                                iCmdMgr.RemoveCommandTab(tab);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[RemovePluginTools] RemoveCommandTab({docType},{tabTitle}): {ex.Message}");
                        }
                    }
                }

                foreach (int groupId in new[] { PluginToolsCommandGroupId, LegacyPluginToolsCommandGroupId })
                {
                    try
                    {
                        iCmdMgr.RemoveCommandGroup2(groupId, true);
                    }
                    catch
                    {
                        try
                        {
                            iCmdMgr.RemoveCommandGroup(groupId);
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[RemovePluginTools] RemoveCommandGroup({groupId}): {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RemovePluginTools] {ex.Message}");
            }
        }

        private static void TryApplyCommandGroupIcons(CommandGroup cmdGroup)
        {
            try
            {
                string? dir = GetDisplayPluginDirectory();
                if (string.IsNullOrEmpty(dir))
                {
                    return;
                }

                string welcome = Path.Combine(dir, "welcome.png");
                if (!File.Exists(welcome))
                {
                    return;
                }

                string[] icons = new string[6];
                for (int i = 0; i < icons.Length; i++)
                {
                    icons[i] = welcome;
                }

                cmdGroup.IconList = icons;
                cmdGroup.MainIconList = icons;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AddCommandMgr] 图标：{ex.Message}");
            }
        }
    }
}
