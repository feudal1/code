using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.AiBridge
{
    /// <summary>
    /// 查询当前活动 SolidWorks 文档（零件 / 装配 / 工程图）的已保存磁盘路径。
    /// </summary>
    internal static class AiActiveDocumentContext
    {
        internal static bool TryGetActiveSavedSwModelPath(
            SldWorks? swApp,
            out string fullPath,
            out string extensionLower,
            out string errorMessage)
        {
            fullPath = "";
            extensionLower = "";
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

            string ext;
            switch (doc.GetType())
            {
                case (int)swDocumentTypes_e.swDocPART:
                    ext = ".sldprt";
                    break;
                case (int)swDocumentTypes_e.swDocASSEMBLY:
                    ext = ".sldasm";
                    break;
                case (int)swDocumentTypes_e.swDocDRAWING:
                    ext = ".slddrw";
                    break;
                default:
                    errorMessage = "当前活动文档不是零件、装配体或工程图";
                    return false;
            }

            string p = doc.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(p))
            {
                errorMessage = "请先保存文档（未保存文档无磁盘路径）";
                return false;
            }

            fullPath = p;
            extensionLower = ext;
            return true;
        }
    }
}
