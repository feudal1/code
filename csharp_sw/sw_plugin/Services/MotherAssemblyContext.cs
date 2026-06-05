using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图状态流程下的一次性「母装配体」：由 <see cref="PartDrawingExportOutputScope"/> 进入时绑定，
    /// 离开作用域即清除；不再经 <c>asm2bom.run</c> 写入会话缓存。
    /// </summary>
    public static class MotherAssemblyContext
    {
        private static readonly object Sync = new object();

        [ThreadStatic]
        private static int _scopeNestDepth;

        [ThreadStatic]
        private static string? _scopedMotherAssemblyFullPath;

        /// <summary>当前作用域内绑定的已保存装配体完整路径；无作用域时为空。</summary>
        public static string ScopedMotherAssemblyFullPath
        {
            get => _scopedMotherAssemblyFullPath?.Trim() ?? string.Empty;
        }

        /// <summary>进入母装配体作用域；<paramref name="assemblyFullPath"/> 为已保存 .sldasm 时写入，嵌套调用仅在尚未绑定时写入。</summary>
        public static IDisposable EnterScope(string? assemblyFullPath)
        {
            _scopeNestDepth++;
            TryBindScopedAssemblyPath(assemblyFullPath);
            return new ScopeDisposable();
        }

        /// <summary>从已保存装配体模型绑定母装配体路径。</summary>
        public static IDisposable EnterScope(ModelDoc2? assemblyModel)
        {
            if (assemblyModel != null && assemblyModel.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return EnterScope(assemblyModel.GetPathName());
            }

            return EnterScope((string?)null);
        }

        /// <summary>若存在有效的作用域记录则返回其所在目录，否则返回 null。</summary>
        public static string? TryGetScopedMotherAssemblyDirectory()
        {
            string p = ScopedMotherAssemblyFullPath;
            if (string.IsNullOrEmpty(p) || !File.Exists(p))
            {
                return null;
            }

            string? dir = Path.GetDirectoryName(p);
            return string.IsNullOrEmpty(dir) ? null : dir;
        }

        /// <summary>
        /// 追加可能存放「母装配体侧」产出（如展开 DWG）的基目录：
        /// 作用域内母装配体 → 工作项目绑定装配体 → <paramref name="hintAssembly"/> 为已保存装配体则取其目录。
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

            tryAdd(TryGetScopedMotherAssemblyDirectory());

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

        private static void TryBindScopedAssemblyPath(string? path)
        {
            if (!string.IsNullOrEmpty(_scopedMotherAssemblyFullPath))
            {
                return;
            }

            string p = path?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(p)
                || !p.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(p))
            {
                return;
            }

            lock (Sync)
            {
                if (string.IsNullOrEmpty(_scopedMotherAssemblyFullPath))
                {
                    _scopedMotherAssemblyFullPath = p;
                    Debug.WriteLine($"[MotherAssembly] 作用域已绑定: {p}");
                }
            }
        }

        private sealed class ScopeDisposable : IDisposable
        {
            public void Dispose()
            {
                if (_scopeNestDepth > 0)
                {
                    _scopeNestDepth--;
                }

                if (_scopeNestDepth == 0)
                {
                    _scopedMotherAssemblyFullPath = null;
                }
            }
        }
    }
}
