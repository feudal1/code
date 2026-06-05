using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.AiBridge
{
    /// <summary>
    /// 仅面向 AI 桥（list_tools / call_tool）的装配体上下文查询，与 UI 命令解耦。
    /// </summary>
    internal static class AiActiveAssemblyContext
    {
        /// <summary>
        /// 当前活动文档为已保存装配体时返回磁盘完整路径；否则返回错误信息。
        /// </summary>
        internal static bool TryGetActiveSavedAssemblyPath(
            SldWorks? swApp,
            out string fullPath,
            out string errorMessage)
        {
            fullPath = "";
            errorMessage = "";

            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            ModelDoc2 doc = (ModelDoc2)swApp.ActiveDoc;
            if (doc == null)
            {
                errorMessage = "没有打开的文档";
                return false;
            }

            if (doc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "当前活动文档不是装配体";
                return false;
            }

            string p = doc.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(p))
            {
                errorMessage = "请先保存装配体文件（未保存文档无磁盘路径）";
                return false;
            }

            fullPath = p;
            return true;
        }

        /// <summary>
        /// 从已保存路径推导装配体「文件名」（含扩展名），供 AI 直接展示。
        /// </summary>
        internal static string AssemblyFileNameFromPath(string fullPath)
        {
            return Path.GetFileName(fullPath.Trim());
        }
    }
}
