using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 由 <see cref="tools.asm2bom.run"/> 在每次 BOM 导出开始时写入「母装配体」完整路径，供「打开母装配体文件夹」等使用。
    /// </summary>
    public static class MotherAssemblyContext
    {
        private static readonly object Sync = new object();
        private static string _lastLoadedAssemblyFullPath = string.Empty;

        /// <summary>最近一次经 <c>asm2bom.run</c> 记录的、已保存到磁盘的装配体 .sldasm 完整路径；可能为空。</summary>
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

        /// <summary>在 <c>asm2bom.run</c> 已确认当前文档为已保存装配体后调用。</summary>
        public static void SetFromAsm2BomRun(ModelDoc2? assemblyModel)
        {
            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return;
            }

            TryStoreAssemblyPath(assemblyModel.GetPathName());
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

        /// <summary>
        /// 按与 <c>exportdwg</c> / 打开母装配体文件夹相同的优先级，追加可能存放「母装配体侧」产出（如展开 DWG）的基目录：
        /// 会话 BOM 母装配体 → 工作项目绑定装配体 → <paramref name="hintAssembly"/> 为已保存装配体则取其目录。
        /// 已存在（忽略大小写）的项不会重复追加。
        /// </summary>
        public static void CollectMotherSideCandidateBaseDirectories(ModelDoc2? hintAssembly, IList<string> destination)
        {
            if (destination == null)
            {
                return;
            }

            void tryAdd(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    return;
                }

                string t = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                foreach (string existing in destination)
                {
                    if (existing.Equals(t, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                destination.Add(t);
            }

            tryAdd(TryGetLastLoadedAssemblyDirectory());

            string bound = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(bound)
                && File.Exists(bound)
                && bound.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                tryAdd(Path.GetDirectoryName(bound));
            }

            if (hintAssembly != null && hintAssembly.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                string p = hintAssembly.GetPathName()?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    tryAdd(Path.GetDirectoryName(p));
                }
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
