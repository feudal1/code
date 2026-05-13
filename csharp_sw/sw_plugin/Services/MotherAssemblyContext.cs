using System;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 通过 SolidWorks <c>DocumentLoadNotify2</c> 记录「最近一次加载的装配体」完整路径，供「打开母装配体文件夹」等使用。
    /// </summary>
    public static class MotherAssemblyContext
    {
        private static readonly object Sync = new object();
        private static string _lastLoadedAssemblyFullPath = string.Empty;

        /// <summary>最近一次在会话中加载的、已保存到磁盘的装配体 .sldasm 完整路径；可能为空。</summary>
        public static string LastLoadedAssemblyFullPath
        {
            get
            {
                lock (Sync)
                {
                    return _lastLoadedAssemblyFullPath ?? string.Empty;
                }
            }
        }

        /// <summary>插件连接或需要同步时：若当前活动文档为已保存装配体，则写入记录（避免仅依赖加载事件）。</summary>
        public static void SeedFromActiveDocument(SldWorks? app)
        {
            if (app == null)
            {
                return;
            }

            try
            {
                var model = app.IActiveDoc2 as ModelDoc2;
                TryStoreAssemblyPath(model?.GetPathName());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MotherAssemblyContext.SeedFromActiveDocument: {ex.Message}");
            }
        }

        /// <summary>由 <c>DocumentLoadNotify2</c> 回调：SolidWorks 互操作签名为 <c>(string docTitle, string docPath)</c>，无单独的 docType 参数。</summary>
        public static void RecordFromDocumentLoadNotify(SldWorks? app, string docTitle, string docPath)
        {
            string pathCandidate = (docPath ?? string.Empty).Trim();
            if (TryStoreAssemblyPath(pathCandidate))
            {
                return;
            }

            string title = (docTitle ?? string.Empty).Trim();
            if (!string.Equals(pathCandidate, title, StringComparison.OrdinalIgnoreCase)
                && TryStoreAssemblyPath(title))
            {
                return;
            }

            if (app == null || string.IsNullOrEmpty(title))
            {
                return;
            }

            try
            {
                var opened = app.GetOpenDocumentByName(title) as ModelDoc2;
                if (opened != null && opened.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    TryStoreAssemblyPath(opened.GetPathName());
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MotherAssemblyContext.RecordFromDocumentLoadNotify GetOpenDocumentByName: {ex.Message}");
            }
        }

        /// <summary>若存在有效记录则返回其所在目录，否则返回 null。</summary>
        public static string? TryGetLastLoadedAssemblyDirectory()
        {
            lock (Sync)
            {
                string p = _lastLoadedAssemblyFullPath?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(p) || !File.Exists(p))
                {
                    return null;
                }

                string? dir = Path.GetDirectoryName(p);
                return string.IsNullOrEmpty(dir) ? null : dir;
            }
        }

        private static bool TryStoreAssemblyPath(string? path)
        {
            string p = path?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(p)
                || !p.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(p))
            {
                return false;
            }

            lock (Sync)
            {
                _lastLoadedAssemblyFullPath = p;
            }

            Debug.WriteLine($"[MotherAssembly] 已记录装配体: {p}");
            return true;
        }
    }
}
