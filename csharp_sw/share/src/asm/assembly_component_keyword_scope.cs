using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 装配体组件树关键字解析：keyword 可为零件名或子装配体名（与 <see cref="AssemblyFaceSemanticsScanner"/> 同源）。
    /// </summary>
    public static class AssemblyComponentKeywordScope
    {
        /// <summary>keyword 可为零件名或子装配体名；显式 <paramref name="explicitScope"/> 优先。</summary>
        public static void ResolveKeywordFilter(
            object[] raw,
            string keyword,
            string explicitScope,
            out string scopeKeyword,
            out string partKeyword,
            out string filterMode,
            out List<string> scopePrefixes)
        {
            scopeKeyword = explicitScope?.Trim() ?? "";
            partKeyword = keyword?.Trim() ?? "";
            filterMode = "";
            scopePrefixes = new List<string>();

            if (!string.IsNullOrEmpty(scopeKeyword))
            {
                filterMode = "subassembly";
                scopePrefixes = BuildScopePrefixesForKeyword(raw, scopeKeyword);
                return;
            }

            if (string.IsNullOrEmpty(partKeyword))
            {
                return;
            }

            bool subassemblyHit = false;
            bool partHit = false;
            foreach (object obj in raw)
            {
                if (obj is not Component2 comp || comp.IsSuppressed())
                {
                    continue;
                }

                string path = SafeComponentPath(comp);
                if (IsSubassemblyPath(path) && SubassemblyOwnNameMatches(comp, path, partKeyword))
                {
                    subassemblyHit = true;
                }

                if (PartOwnNameMatches(comp, path, partKeyword))
                {
                    partHit = true;
                }
            }

            if (subassemblyHit && partHit)
            {
                scopeKeyword = partKeyword;
                filterMode = "both";
                scopePrefixes = BuildScopePrefixesForKeyword(raw, scopeKeyword);
                return;
            }

            if (subassemblyHit)
            {
                scopeKeyword = partKeyword;
                partKeyword = "";
                filterMode = "subassembly";
                scopePrefixes = BuildScopePrefixesForKeyword(raw, scopeKeyword);
                return;
            }

            if (partHit)
            {
                filterMode = "part";
                return;
            }

            scopePrefixes = BuildScopePrefixesForKeyword(raw, partKeyword);
            if (scopePrefixes.Count > 0)
            {
                scopeKeyword = partKeyword;
                partKeyword = "";
                filterMode = "subassembly";
            }
        }

        public static List<string> BuildScopePrefixesForKeyword(object[] raw, string keyword)
        {
            var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object obj in raw)
            {
                if (obj is not Component2 comp || comp.IsSuppressed())
                {
                    continue;
                }

                string path = SafeComponentPath(comp);
                string instancePath = BuildComponentInstancePath(comp);
                if (IsSubassemblyPath(path) && SubassemblyOwnNameMatches(comp, path, keyword))
                {
                    prefixes.Add(instancePath.TrimEnd('/') + "/");
                }

                string[] segments = instancePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var built = new List<string>(segments.Length);
                foreach (string segment in segments)
                {
                    built.Add(segment);
                    if (NameContainsKeyword(segment, keyword))
                    {
                        prefixes.Add(string.Join("/", built) + "/");
                    }
                }
            }

            return new List<string>(prefixes);
        }

        public static bool InstancePathInScope(string instancePath, IReadOnlyList<string> scopePrefixes)
        {
            foreach (string prefix in scopePrefixes)
            {
                string exact = prefix.TrimEnd('/');
                if (instancePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(instancePath, exact, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsSubassemblyPath(string path) =>
            !string.IsNullOrEmpty(path)
            && path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);

        public static bool IsPartPath(string path) =>
            string.IsNullOrEmpty(path)
            || path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);

        public static bool SubassemblyOwnNameMatches(Component2 comp, string path, string keyword)
        {
            string fileName = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(fileName) && NameContainsKeyword(fileName, keyword))
            {
                return true;
            }

            return NameContainsKeyword(GetComponentLeafName(comp), keyword);
        }

        public static bool PartOwnNameMatches(Component2 comp, string path, string keyword)
        {
            if (!IsPartPath(path))
            {
                return false;
            }

            string fileName = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrEmpty(fileName) && NameContainsKeyword(fileName, keyword))
            {
                return true;
            }

            return NameContainsKeyword(GetComponentLeafName(comp), keyword);
        }

        public static string GetComponentLeafName(Component2 comp)
        {
            string name = comp.Name2?.Trim() ?? "";
            int slash = name.LastIndexOf('/');
            if (slash >= 0)
            {
                name = name.Substring(slash + 1);
            }

            return name;
        }

        public static bool NameContainsKeyword(string name, string keyword)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(keyword))
            {
                return false;
            }

            if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            int dash = name.LastIndexOf('-');
            if (dash > 0 && int.TryParse(name.Substring(dash + 1), out _))
            {
                string baseName = name.Substring(0, dash);
                return baseName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return false;
        }

        public static string BuildComponentInstancePath(Component2 comp)
        {
            var parts = new List<string>();
            Component2? cur = comp;
            while (cur != null)
            {
                parts.Insert(0, cur.Name2?.Trim() ?? "");
                try
                {
                    cur = cur.GetParent() as Component2;
                }
                catch
                {
                    break;
                }
            }

            return string.Join("/", parts);
        }

        public static string SafeComponentPath(Component2 comp)
        {
            try
            {
                string p = comp.GetPathName()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(p))
                {
                    return p;
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                return (comp.GetModelDoc2() as ModelDoc2)?.GetPathName()?.Trim() ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>从装配体组件树采集名称含 <paramref name="keyword"/> 的子装配体磁盘路径（去重；不含 BOM 扁平零件）。</summary>
        public static List<string> CollectMatchingSubassemblyPaths(ModelDoc2 assemblyModel, string keyword)
        {
            var paths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string kw = keyword?.Trim() ?? string.Empty;
            if (assemblyModel == null || kw.Length == 0)
            {
                return paths;
            }

            if (assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return paths;
            }

            var asmDoc = (AssemblyDoc)assemblyModel;
            object[] rawComponents = (asmDoc.GetComponents(false) as object[]) ?? Array.Empty<object>();
            foreach (object obj in rawComponents)
            {
                if (obj is not Component2 comp || comp.IsSuppressed())
                {
                    continue;
                }

                string path = SafeComponentPath(comp);
                if (!IsSubassemblyPath(path) || !SubassemblyOwnNameMatches(comp, path, kw))
                {
                    continue;
                }

                if (seen.Add(path))
                {
                    paths.Add(path);
                }
            }

            return paths;
        }
    }
}
