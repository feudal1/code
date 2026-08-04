using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// CommandBar 命令列表数据源；打开 UI 见 <see cref="PluginCommandsForm"/>。
    /// Ribbon 单按钮注册见 <c>AddCommandMgr</c>。
    /// </summary>
    public partial class AddinStudy
    {
        /// <summary>供弹窗列出的 CommandBar 命令行。</summary>
        internal readonly struct CommandBarCommandRow
        {
            public int Id { get; }
            public string Name { get; }
            public string LocalizedName { get; }
            public string Tooltip { get; }

            public CommandBarCommandRow(int id, string name, string localizedName, string tooltip)
            {
                Id = id;
                Name = name ?? "";
                LocalizedName = localizedName ?? "";
                Tooltip = tooltip ?? "";
            }
        }

        /// <summary>收集 Source=CommandBar 的命令；排除已挂到 Ribbon 的入口命令（1080/1081）。</summary>
        internal static List<CommandBarCommandRow> GetCommandBarCommandRows()
        {
            var ribbonEntryIds = new HashSet<int> { 1080, 1081 };
            return _commandRegistry
                .Select(kvp =>
                {
                    var attr = kvp.Value.GetCustomAttribute<CommandAttribute>();
                    if (attr == null || attr.Source != CommandSource.CommandBar)
                    {
                        return (CommandBarCommandRow?)null;
                    }

                    if (ribbonEntryIds.Contains(attr.Id))
                    {
                        return (CommandBarCommandRow?)null;
                    }

                    return new CommandBarCommandRow(
                        attr.Id,
                        attr.Name ?? "",
                        attr.LocalizedName ?? "",
                        attr.Tooltip ?? "");
                })
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .GroupBy(x => x.Id)
                .Select(g => g.First())
                .OrderBy(x => x.Id)
                .ToList();
        }

        /// <summary>
        /// 打开「插件工具」弹窗（桥接 <c>open_plugin_tools</c> / 兼容旧名 <c>ensure_plugin_tools_task_pane</c>）。
        /// </summary>
        public bool EnsurePluginCommandsTaskPane(out string message)
        {
            return OpenPluginToolsDialog(out message);
        }

        /// <summary>打开或激活「插件工具」命令筛选弹窗。</summary>
        public bool OpenPluginToolsDialog(out string message)
        {
            try
            {
                PluginCommandsForm.ShowOrActivate();
                message = "已打开「插件工具」弹窗";
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                Debug.WriteLine($"[PluginTools] 打开弹窗失败：{ex}");
                return false;
            }
        }

        /// <summary>热重载/卸载时清理 Ribbon 按钮残留。</summary>
        private void CleanupPluginCommandsTaskPane()
        {
            RemovePluginToolsCommandMgr();
        }
    }
}
