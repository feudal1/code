using System;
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
                Console.WriteLine($"目标装配体：选中的子装配体「{subLabel}」→ {subPath}");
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
            Console.WriteLine($"目标装配体：当前装配体 {activePath}");
            return true;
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
