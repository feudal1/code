using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Diagnostics;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// SolidWorks 顶部菜单栏（AddMenuItem2）：将工具栏命令（CommandBar 来源）注册为原生菜单项。
    /// 与 PopupMenuInitialize 的图形区右键菜单区分；工具栏按钮仍由 TS/Electron 经 HTTP 桥调用。
    /// </summary>
    public partial class AddinStudy
    {
        /// <summary>顶部菜单项配置：(本地化命令名, 顶部菜单分组, 菜单显示名, 命令 ID, 文档类型)。</summary>
        private static readonly (string CommandName, string TopMenu, string ItemText, int CommandId, int DocType)[] TopMenuBarItems =
        {
            ("export_bom_tube", "插件", "导出BOM（方管）", 1021, (int)swDocumentTypes_e.swDocASSEMBLY),
            ("export_bom_purchased", "插件", "导出BOM（外购）", 1077, (int)swDocumentTypes_e.swDocASSEMBLY),
        };

        /// <summary>热重载时 SW 不会自动移除旧项，需循环 Remove 清掉历次重复注册。</summary>
        private const int MaxTopMenuDuplicateRemovals = 16;

        /// <summary>
        /// 在 SolidWorks 顶部菜单栏注册插件菜单项。ConnectToSW 与热重载再次进入时调用；
        /// 调用前先 TopMenuCleanup 清掉 SW 残留的历次菜单项。
        /// </summary>
        public void TopMenuInitialize()
        {
            try
            {
                if (swApp == null)
                {
                    Debug.WriteLine("SolidWorks 未初始化");
                    return;
                }

                TopMenuCleanup();

                foreach (var entry in TopMenuBarItems)
                {
                    string menuItem = $"{entry.TopMenu}@{entry.ItemText}";
                    string callback = $"FunctionProxy({entry.CommandId})";
                    bool ok = swApp.AddMenuItem2(
                        entry.DocType,
                        addinCookieID,
                        menuItem,
                        -1,
                        callback,
                        "",
                        entry.ItemText);
                    Debug.WriteLine($"[顶部菜单] 注册 {menuItem}（callback={callback}, docType={entry.DocType}）-> {ok}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[顶部菜单] 初始化失败：{ex.Message}");
            }
        }

        /// <summary>移除已注册的 SolidWorks 顶部菜单项（Disconnect 与再次 Initialize 前调用）。</summary>
        public void TopMenuCleanup()
        {
            try
            {
                if (swApp == null)
                {
                    return;
                }

                foreach (var entry in TopMenuBarItems)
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
