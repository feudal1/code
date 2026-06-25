using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Interop;
using System;
using System.Collections.Specialized;
using System.IO;
using System.Windows.Forms;

namespace cad_tools
{
    /// <summary>
    /// 保存当前 CAD 图纸并将磁盘文件路径放入 Windows 剪贴板（资源管理器可粘贴）。
    /// </summary>
    public static class copy_file_to_clipboard
    {
        public sealed class Result
        {
            public bool Success { get; init; }
            public string? FilePath { get; init; }
            public string? ErrorMessage { get; init; }
        }

        public static Result Run()
        {
            Document? doc = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return Fail("没有活动的文档");
            }

            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            AcadDocument? acadDoc = acadApp?.ActiveDocument;
            if (acadDoc == null)
            {
                return Fail("无法获取当前 AutoCAD 文档");
            }

            try
            {
                // Database.SaveAs(同名路径) 会对已打开图纸触发 eFilerError；COM Save 与手动保存一致。
                acadDoc.Save();
            }
            catch (Exception ex)
            {
                return Fail($"保存文档失败: {ex.Message}");
            }

            string filePath = ResolveSavedFilePath(acadDoc, doc);
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return Fail("当前文档尚未保存到磁盘，请先指定保存路径");
            }

            if (!File.Exists(filePath))
            {
                return Fail($"文件不存在: {filePath}");
            }

            try
            {
                Clipboard.Clear();
                var fileList = new StringCollection { filePath };
                Clipboard.SetFileDropList(fileList);
                return new Result { Success = true, FilePath = filePath };
            }
            catch (Exception ex)
            {
                return Fail($"复制到剪贴板失败: {ex.Message}");
            }
        }

        private static string ResolveSavedFilePath(AcadDocument acadDoc, Document doc)
        {
            try
            {
                string fullName = acadDoc.FullName?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(fullName) && Path.IsPathRooted(fullName))
                {
                    return Path.GetFullPath(fullName);
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                string name = acadDoc.Name?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(name) && Path.IsPathRooted(name))
                {
                    return Path.GetFullPath(name);
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                string filename = doc.Database.Filename?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(filename) && Path.IsPathRooted(filename))
                {
                    return Path.GetFullPath(filename);
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                string docName = doc.Name?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(docName) && Path.IsPathRooted(docName))
                {
                    return Path.GetFullPath(docName);
                }
            }
            catch
            {
                // ignore
            }

            return string.Empty;
        }

        private static Result Fail(string message) =>
            new Result { Success = false, ErrorMessage = message };
    }
}
