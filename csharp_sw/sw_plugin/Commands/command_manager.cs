using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        private ICommandManager? iCmdMgr;

        /// <summary>
        /// 将 [Command(CommandSource.CommandBar)] 命令注册到 SolidWorks CommandManager 的 Ribbon/工具栏。
        /// 与现有命令注册表（function_adder.cs）共用，不重新实现命令扫描与 FunctionProxy。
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

                int mainCmdGroupID = 5001;

                // 仅把工具栏来源的命令挂到 CommandManager；右键菜单由 body_context_menu 单独注册。
                int[] mainItemIds = _commandRegistry
                    .Where(kvp =>
                    {
                        var attr = kvp.Value.GetCustomAttribute<CommandAttribute>();
                        return attr != null && attr.Source == CommandSource.CommandBar;
                    })
                    .Select(kvp => kvp.Key)
                    .ToArray();

                if (mainItemIds.Length == 0)
                {
                    Debug.WriteLine("[AddCommandMgr] 没有可注册到 CommandManager 的命令");
                    return;
                }

                int cmdGroupErr = 0;
                object? registryIDs = null;
                bool getDataResult = iCmdMgr.GetGroupDataFromRegistry(mainCmdGroupID, out registryIDs);

                // 强制忽略旧配置，确保每次都能重建 CommandTab
                bool ignorePrevious = true;

                var cmdGroup = iCmdMgr.CreateCommandGroup2(
                    mainCmdGroupID,
                    "插件工具",
                    "插件命令工具组",
                    "",
                    -1,
                    ignorePrevious,
                    ref cmdGroupErr);

                if (cmdGroup == null)
                {
                    Debug.WriteLine($"[AddCommandMgr] CreateCommandGroup2 失败，err={cmdGroupErr}");
                    return;
                }

                string[] icons = new string[6];
                for (int i = 0; i < 6; i++)
                {
                    icons[i] = "";
                }
                cmdGroup.IconList = icons;

                int menuToolbarOption = (int)(swCommandItemType_e.swMenuItem | swCommandItemType_e.swToolbarItem);

                foreach (var kvp in _commandRegistry)
                {
                    var cmdAttr = kvp.Value.GetCustomAttribute<CommandAttribute>();
                    if (cmdAttr == null || cmdAttr.Source != CommandSource.CommandBar)
                    {
                        continue;
                    }

                    string displayText = $"{cmdAttr.Id}.{cmdAttr.Name}";
                    int unusedIndex = cmdGroup.AddCommandItem2(
                        displayText,
                        -1,
                        cmdAttr.Tooltip,
                        cmdAttr.Name,
                        0,
                        $"FunctionProxy({cmdAttr.Id})",
                        $"EnableFunction({cmdAttr.Id})",
                        kvp.Key,
                        menuToolbarOption);

                    Debug.WriteLine($"[AddCommandMgr] 注册 {cmdAttr.Name}({cmdAttr.Id}) -> index={unusedIndex}");
                }

                cmdGroup.HasToolbar = true;
                cmdGroup.HasMenu = true;
                cmdGroup.Activate();

                var allDocTypes = new[]
                {
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swDocumentTypes_e.swDocDRAWING
                };

                foreach (var docType in allDocTypes)
                {
                    var commandsForDocType = _commandRegistry.Values
                        .Select(m => m.GetCustomAttribute<CommandAttribute>())
                        .Where(attr =>
                            attr != null &&
                            attr.Source == CommandSource.CommandBar &&
                            (attr.DocumentTypes.Contains(0) || attr.DocumentTypes.Contains(docType)))
                        .ToArray();

                    if (commandsForDocType.Length == 0)
                    {
                        continue;
                    }

                    var cmdTab = iCmdMgr.GetCommandTab(docType, "插件工具");
                    if (cmdTab != null)
                    {
                        iCmdMgr.RemoveCommandTab(cmdTab);
                        cmdTab = null;
                    }

                    cmdTab = iCmdMgr.AddCommandTab(docType, "插件工具");
                    if (cmdTab == null)
                    {
                        continue;
                    }

                    var cmdBox = cmdTab.AddCommandTabBox();
                    if (cmdBox == null)
                    {
                        continue;
                    }

                    var cmdIDs = new List<int>();
                    var showTextType = new List<int>();

                    foreach (var cmdAttr in commandsForDocType)
                    {
                        int cmdIndexInGroup = Array.IndexOf(mainItemIds, cmdAttr.Id);
                        if (cmdIndexInGroup < 0)
                        {
                            continue;
                        }

                        int commandId = cmdGroup.get_CommandID(cmdIndexInGroup);
                        cmdIDs.Add(commandId);
                        showTextType.Add((int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow);
                    }

                    if (cmdIDs.Count > 0)
                    {
                        cmdBox.AddCommands(cmdIDs.ToArray(), showTextType.ToArray());
                    }
                }
            }
            catch (Exception ex)
            {
                swApp?.SendMsgToUser($"注册 CommandManager 工具栏失败：{ex.Message}");
                Debug.WriteLine($"[AddCommandMgr] {ex}");
            }
        }

        private static bool CompareIDs(int[] ids1, int[] ids2)
        {
            if (ids1 == null || ids2 == null || ids1.Length != ids2.Length)
            {
                return false;
            }

            for (int i = 0; i < ids1.Length; i++)
            {
                if (ids1[i] != ids2[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
