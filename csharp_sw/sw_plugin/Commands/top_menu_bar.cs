using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Diagnostics;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 旧版 AddMenuItem2 顶部菜单清理（已改用 CommandManager Ribbon 单按钮）。
    /// </summary>
    public partial class AddinStudy
    {
        /// <summary>仅用于清理历史 AddMenuItem2 残留（不再注册）。</summary>
        private static readonly (string TopMenu, string ItemText, int CommandId, int DocType)[] LegacyTopMenuBarItems =
        {
            ("插件", "插件工具", 1081, (int)swDocumentTypes_e.swDocPART),
            ("插件", "插件工具", 1081, (int)swDocumentTypes_e.swDocASSEMBLY),
            ("插件", "插件工具", 1081, (int)swDocumentTypes_e.swDocDRAWING),
            ("插件", "导出BOM（方管）", 1021, (int)swDocumentTypes_e.swDocASSEMBLY),
            ("插件", "导出BOM（外购）", 1077, (int)swDocumentTypes_e.swDocASSEMBLY),
        };

        private const int MaxTopMenuDuplicateRemovals = 16;

        /// <summary>不再注册 AddMenuItem2；仅清理历史残留。真正入口见 <see cref="AddCommandMgr"/>。</summary>
        public void TopMenuInitialize()
        {
            TopMenuCleanup();
            Debug.WriteLine("[顶部菜单] AddMenuItem2 已停用；请用 Ribbon「插件工具」页签");
        }

        /// <summary>移除历史 AddMenuItem2 菜单项。</summary>
        public void TopMenuCleanup()
        {
            try
            {
                if (swApp == null)
                {
                    return;
                }

                foreach (var entry in LegacyTopMenuBarItems)
                {
                    string menuItem = $"{entry.TopMenu}@{entry.ItemText}";
                    string callback = $"FunctionProxy({entry.CommandId})";
                    for (int i = 0; i < MaxTopMenuDuplicateRemovals; i++)
                    {
                        if (!swApp.RemoveMenu(entry.DocType, menuItem, callback))
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[顶部菜单] 清理失败：{ex.Message}");
            }
        }
    }
}
