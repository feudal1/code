using Autodesk.AutoCAD.Interop;
using Autodesk.AutoCAD.Interop.Common;
using System;
using System.IO;

namespace cad_tools
{
    public class close_cad_doc
    {
        /// <summary>关闭指定路径的 DWG（若已打开）；无路径则关闭活动文档。</summary>
        static public bool run(string? documentPath = null)
        {
            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine("错误：无法连接到 AutoCAD 应用程序。");
                return false;
            }

            if (string.IsNullOrWhiteSpace(documentPath))
            {
                try
                {
                    acadApp.ActiveDocument?.Close(false);
                    return true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"关闭活动 CAD 文档失败：{ex.Message}");
                    return false;
                }
            }

            string target;
            try
            {
                target = Path.GetFullPath(documentPath.Trim());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"CAD 关闭路径无效：{ex.Message}");
                return false;
            }

            int closed = 0;
            for (int i = acadApp.Documents.Count; i >= 1; i--)
            {
                try
                {
                    AcadDocument doc = acadApp.Documents.Item(i);
                    string docPath = ResolveDocumentFullPath(doc);
                    if (string.IsNullOrEmpty(docPath))
                    {
                        continue;
                    }

                    if (!string.Equals(docPath, target, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    doc.Close(false);
                    closed++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"关闭 CAD 文档失败：{ex.Message}");
                }
            }

            Console.WriteLine(closed > 0
                ? $"已关闭 CAD 文档：{Path.GetFileName(target)}"
                : $"无已打开的 CAD 文档：{Path.GetFileName(target)}");
            return true;
        }

        private static string ResolveDocumentFullPath(AcadDocument doc)
        {
            try
            {
                string fullName = doc.FullName?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(fullName) && File.Exists(fullName))
                {
                    return Path.GetFullPath(fullName);
                }
            }
            catch
            {
                // 忽略
            }

            try
            {
                string name = doc.Name?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(name) && File.Exists(name))
                {
                    return Path.GetFullPath(name);
                }
            }
            catch
            {
                // 忽略
            }

            return string.Empty;
        }
    }
}
