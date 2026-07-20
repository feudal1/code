using System;
using System.IO;
using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;
namespace cad_tools
{
    public class open_cad_doc_by_name
    {
        static public bool run(string filePath)
        {
            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine("错误：无法连接或创建 AutoCAD 应用程序。");
                return false;
            }

            if (!File.Exists(filePath))
            {
                Console.WriteLine($"文件不存在：{filePath}");
                return false;
            }

            try
            {
                var doc = acadApp.Documents.Open(filePath, false, "");
                doc.Activate();
                Console.WriteLine($" 已打开：{filePath}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"打开失败：{ex.Message}");
                return false;
            }
        }
    }
}