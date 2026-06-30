using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>解析 1008 装配体工程图的目标装配体：无选区用活动文档；选中子装配体则对其出图。</summary>
    public static class asm_drawing_target
    {
        public sealed class AssemblyDrawingTarget
        {
            public ModelDoc2 AsmDoc { get; set; } = null!;
            public string AsmPath { get; set; } = string.Empty;
            public string Configuration { get; set; } = string.Empty;
            public bool FromSelectedSubAssembly { get; set; }

            /// <summary>写入工程图「所属装配体」：在已打开装配体树中向上解析到的顶层装配体路径。</summary>
            public string BelongingAssemblyPath { get; set; } = string.Empty;
        }

        /// <summary>当前活动、已保存装配体文档的完整路径；非装配体或未保存时返回 null。</summary>
        public static string? TryGetActiveSavedAssemblyPath(ModelDoc2? assemblyDoc)
        {
            if (assemblyDoc == null || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return null;
            }

            string path = assemblyDoc.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }

        public static bool TryResolve(
            SldWorks swApp,
            ModelDoc2 activeAssembly,
            out AssemblyDrawingTarget target,
            out string? errorMessage)
        {
            target = null!;
            errorMessage = null;

            if (swApp == null || activeAssembly == null)
            {
                errorMessage = "SolidWorks 或活动装配体为空";
                return false;
            }

            if (activeAssembly.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "当前文档不是装配体";
                return false;
            }

            if (TryResolveSelectedSubAssembly(
                    swApp,
                    activeAssembly,
                    out ModelDoc2? subDoc,
                    out string? subPath,
                    out string? subConfig,
                    out string? subLabel,
                    out errorMessage))
            {
                target = new AssemblyDrawingTarget
                {
                    AsmDoc = subDoc!,
                    AsmPath = subPath!,
                    Configuration = subConfig!,
                    FromSelectedSubAssembly = true,
                };
                target.BelongingAssemblyPath = TryResolveBelongingAssemblyPath(
                        swApp, activeAssembly, target)
                    ?? string.Empty;
                Console.WriteLine($"目标装配体：选中的子装配体「{subLabel}」→ {subPath}");
                if (!string.IsNullOrWhiteSpace(target.BelongingAssemblyPath))
                {
                    Console.WriteLine($"所属装配体（顶层）：{target.BelongingAssemblyPath}");
                }

                return true;
            }

            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                return false;
            }

            string activePath = activeAssembly.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(activePath) || !File.Exists(activePath))
            {
                errorMessage = "装配体尚未保存到磁盘，请先保存。";
                return false;
            }

            target = new AssemblyDrawingTarget
            {
                AsmDoc = activeAssembly,
                AsmPath = activePath,
                Configuration = swApp.GetActiveConfigurationName(activePath) ?? string.Empty,
                FromSelectedSubAssembly = false,
            };
            target.BelongingAssemblyPath = TryResolveBelongingAssemblyPath(
                    swApp, activeAssembly, target)
                ?? activePath;
            Console.WriteLine($"目标装配体：当前装配体 {activePath}");
            if (!string.IsNullOrWhiteSpace(target.BelongingAssemblyPath)
                && !PathsEqual(target.BelongingAssemblyPath, activePath))
            {
                Console.WriteLine($"所属装配体（顶层）：{target.BelongingAssemblyPath}");
            }

            return true;
        }

        /// <summary>
        /// 1008 工程图「所属装配体」：从当前活动装配体文档出发，在已打开装配体中向上找到顶层（可能跨多级）。
        /// 不读缓存；若更高层装配体未打开，则停在当前能解析到的最高层。
        /// </summary>
        public static string? TryResolveBelongingAssemblyPath(
            SldWorks swApp,
            ModelDoc2 activeAssembly,
            AssemblyDrawingTarget target)
        {
            string? startPath = TryGetActiveSavedAssemblyPath(activeAssembly);
            if (string.IsNullOrWhiteSpace(startPath))
            {
                startPath = TryNormalizeExistingAssemblyPath(target.AsmPath);
            }

            if (string.IsNullOrWhiteSpace(startPath))
            {
                return null;
            }

            return TryResolveTopmostOpenAssemblyPath(swApp, startPath);
        }

        static string? TryResolveTopmostOpenAssemblyPath(SldWorks swApp, string startAssemblyPath)
        {
            string? start = TryNormalizeExistingAssemblyPath(startAssemblyPath);
            if (swApp == null || start == null)
            {
                return start;
            }

            Dictionary<string, string> parentByChild = BuildDirectParentMapAmongOpenAssemblies(swApp);
            string? current = start;
            string? top = start;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (current != null && visited.Add(current))
            {
                top = current;
                if (!parentByChild.TryGetValue(current, out string? parentPath))
                {
                    break;
                }

                current = TryNormalizeExistingAssemblyPath(parentPath);
            }

            return top;
        }

        static Dictionary<string, string> BuildDirectParentMapAmongOpenAssemblies(SldWorks swApp)
        {
            var parentByChild = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (swApp == null)
            {
                return parentByChild;
            }

            List<(ModelDoc2 Doc, string Path)> openAssemblies = CollectOpenSavedAssemblies(swApp);
            var openPathSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((ModelDoc2 _, string path) in openAssemblies)
            {
                openPathSet.Add(path);
            }

            foreach ((ModelDoc2 assemblyDoc, string parentPath) in openAssemblies)
            {
                object[]? comps = GetTopLevelComponents((AssemblyDoc)assemblyDoc);
                if (comps == null)
                {
                    continue;
                }

                foreach (object compObj in comps)
                {
                    if (compObj is not Component2 comp || !IsSubAssemblyComponent(comp))
                    {
                        continue;
                    }

                    string? childPath = TryNormalizeExistingAssemblyPath(ResolveComponentAssemblyPath(comp));
                    if (childPath == null || !openPathSet.Contains(childPath))
                    {
                        continue;
                    }

                    if (!parentByChild.ContainsKey(childPath))
                    {
                        parentByChild[childPath] = parentPath;
                    }
                }
            }

            return parentByChild;
        }

        static List<(ModelDoc2 Doc, string Path)> CollectOpenSavedAssemblies(SldWorks swApp)
        {
            var result = new List<(ModelDoc2, string)>();
            if (swApp?.GetDocuments() is not object[] docs)
            {
                return result;
            }

            foreach (object docObj in docs)
            {
                if (docObj is not ModelDoc2 assemblyDoc
                    || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    continue;
                }

                string? path = TryNormalizeExistingAssemblyPath(assemblyDoc.GetPathName());
                if (path != null)
                {
                    result.Add((assemblyDoc, path));
                }
            }

            return result;
        }

        static string? TryNormalizeExistingAssemblyPath(string? assemblyPath)
        {
            string trimmed = assemblyPath?.Trim() ?? string.Empty;
            if (trimmed.Length == 0 || !File.Exists(trimmed))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return trimmed;
            }
        }

        static object[]? GetTopLevelComponents(AssemblyDoc assemblyDoc)
        {
            try
            {
                return assemblyDoc.GetComponents(true) as object[];
            }
            catch
            {
                return null;
            }
        }

        static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(left.Trim()),
                    Path.GetFullPath(right.Trim()),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        static bool TryResolveSelectedSubAssembly(
            SldWorks swApp,
            ModelDoc2 parentAssembly,
            out ModelDoc2? asmDoc,
            out string? asmPath,
            out string? configuration,
            out string? label,
            out string? errorMessage)
        {
            asmDoc = null;
            asmPath = null;
            configuration = null;
            label = null;
            errorMessage = null;

            Component2? component = TryGetSelectedSubAssemblyComponent(parentAssembly);
            if (component == null)
            {
                return false;
            }

            asmPath = ResolveComponentAssemblyPath(component);
            if (string.IsNullOrWhiteSpace(asmPath)
                || !asmPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "选中的组件不是已保存的子装配体，请选中 .sldasm 子装配体。";
                return false;
            }

            if (!File.Exists(asmPath))
            {
                errorMessage = $"选中的子装配体尚未保存到磁盘：{asmPath}";
                return false;
            }

            label = component.Name2?.Trim();
            if (string.IsNullOrWhiteSpace(label))
            {
                label = Path.GetFileNameWithoutExtension(asmPath);
            }

            configuration = component.ReferencedConfiguration?.Trim() ?? string.Empty;
            if (configuration.Length == 0)
            {
                configuration = swApp.GetActiveConfigurationName(asmPath) ?? string.Empty;
            }

            asmDoc = component.GetModelDoc2() as ModelDoc2;
            if (asmDoc == null)
            {
                asmDoc = TryOpenAssemblySilent(swApp, asmPath);
            }

            if (asmDoc == null)
            {
                errorMessage = $"无法加载选中的子装配体：{Path.GetFileName(asmPath)}";
                return false;
            }

            return true;
        }

        static Component2? TryGetSelectedSubAssemblyComponent(ModelDoc2 assemblyDoc)
        {
            var selMgr = assemblyDoc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                return null;
            }

            int count = selMgr.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= count; i++)
            {
                var comp = selMgr.GetSelectedObjectsComponent3(i, -1) as Component2;
                if (comp == null)
                {
                    object? selectedObj = selMgr.GetSelectedObject6(i, -1);
                    comp = selectedObj as Component2;
                }

                if (comp == null || !IsSubAssemblyComponent(comp))
                {
                    continue;
                }

                return comp;
            }

            return null;
        }

        static bool IsSubAssemblyComponent(Component2 component)
        {
            ModelDoc2? model = component.GetModelDoc2() as ModelDoc2;
            if (model != null && model.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return true;
            }

            string compPath = component.GetPathName()?.Trim() ?? string.Empty;
            return compPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
        }

        static string ResolveComponentAssemblyPath(Component2 component)
        {
            string path = component.GetPathName()?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            ModelDoc2? model = component.GetModelDoc2() as ModelDoc2;
            return model?.GetPathName()?.Trim() ?? string.Empty;
        }

        static ModelDoc2? TryOpenAssemblySilent(SldWorks swApp, string asmPath)
        {
            try
            {
                string fullPath = Path.GetFullPath(asmPath.Trim());
                ModelDoc2? openDoc = swApp.GetOpenDocumentByName(fullPath) as ModelDoc2;
                if (openDoc != null)
                {
                    return openDoc;
                }

                int errors = 0;
                int warnings = 0;
                return swApp.OpenDoc6(
                    fullPath,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref errors,
                    ref warnings) as ModelDoc2;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"打开子装配体失败 {asmPath}: {ex.Message}");
                return null;
            }
        }
    }
}
