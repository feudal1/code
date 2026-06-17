using System;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 零件出图 BOM 名称 ↔ 装配体组件选中（Electron 桥接与任务窗格共用）。
    /// </summary>
    public static class PartDrawingAssemblySelection
    {
        /// <summary>
        /// 在活动装配体（或由 <paramref name="preferredAssemblyFullPath"/> 指定的已打开装配体）中选中与 BOM 名称匹配的组件。
        /// </summary>
        /// <param name="preferredAssemblyFullPath">页面快照里的装配体路径；可为空则仅用当前活动装配体。</param>
        public static bool TrySelectByBomPartName(
            SldWorks app,
            string? preferredAssemblyFullPath,
            string rawBomPartName,
            out string message)
        {
            message = "";
            if (app == null)
            {
                message = "SolidWorks 未连接";
                return false;
            }

            string bomKey = NormalizeBomPartNameForMatch(rawBomPartName);
            if (string.IsNullOrEmpty(bomKey))
            {
                message = "零件名称为空";
                return false;
            }

            ModelDoc2? swModel = TryResolveAssemblyModel(app, preferredAssemblyFullPath, out string resolveErr);
            if (swModel == null)
            {
                message = resolveErr;
                return false;
            }

            try
            {
                AssemblyDoc swAssembly = (AssemblyDoc)swModel;
                object[] components = (object[])swAssembly.GetComponents(false);
                if (components == null || components.Length == 0)
                {
                    message = "装配体中没有可枚举的组件";
                    return false;
                }

                foreach (object compObj in components)
                {
                    var component = (Component2)compObj;
                    if (!ComponentMatchesBomPartKey(component, bomKey))
                    {
                        continue;
                    }

                    swModel.ClearSelection2(true);
                    bool selOk = component.Select4(false, null, false);
                    if (!selOk)
                    {
                        component.Select(false);
                    }

                    swModel.ViewZoomtofit2();
                    message = $"已选中：{bomKey}";
                    return true;
                }

                message = $"装配体中未找到与 BOM「{bomKey}」匹配的零件实例（请确认 BOM 零件名称与文件名一致）";
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingAssemblySelection: {ex}");
                message = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 解析已打开的装配体：优先 <paramref name="preferredAssemblyFullPath"/>，否则当前活动装配体。
        /// </summary>
        public static ModelDoc2? TryResolveOpenAssembly(
            SldWorks app,
            string? preferredAssemblyFullPath,
            out string error)
        {
            return TryResolveAssemblyModel(app, preferredAssemblyFullPath, out error);
        }

        private static ModelDoc2? TryResolveAssemblyModel(SldWorks app, string? preferredAssemblyFullPath, out string error)
        {
            error = "";
            string bound = preferredAssemblyFullPath?.Trim() ?? "";

            ModelDoc2? FindOpenAssemblyByPath(string fullPath)
            {
                if (string.IsNullOrWhiteSpace(fullPath))
                {
                    return null;
                }

                try
                {
                    object[] docs = (object[])app.GetDocuments();
                    if (docs == null)
                    {
                        return null;
                    }

                    foreach (object d in docs)
                    {
                        var md = d as ModelDoc2;
                        if (md == null || md.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                        {
                            continue;
                        }

                        string p = md.GetPathName()?.Trim() ?? "";
                        if (string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase))
                        {
                            return md;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"TryResolveAssemblyModel: {ex.Message}");
                }

                return null;
            }

            if (!string.IsNullOrEmpty(bound))
            {
                ModelDoc2? boundAsm = FindOpenAssemblyByPath(bound);
                if (boundAsm != null)
                {
                    ModelDoc2? active = (ModelDoc2)app.ActiveDoc;
                    string activePath = active?.GetPathName()?.Trim() ?? "";
                    if (!string.Equals(activePath, bound, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            int err = 0;
                            string title = boundAsm.GetTitle() ?? "";
                            if (!string.IsNullOrEmpty(title))
                            {
                                app.ActivateDoc3(
                                    title,
                                    true,
                                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                                    ref err);
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"激活绑定装配体失败: {ex.Message}");
                        }
                    }

                    return boundAsm;
                }

                // 路径对应文档未打开时，与旧任务窗格一致：回退为当前活动装配体
            }

            ModelDoc2? cur = (ModelDoc2)app.ActiveDoc;
            if (cur != null && cur.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return cur;
            }

            error = string.IsNullOrEmpty(bound)
                ? "当前活动文档不是装配体；请先打开对应的装配体，或在桥接请求中传入 assemblyPath。"
                : $"未在 SolidWorks 中打开路径为「{bound}」的装配体，且当前活动文档也不是装配体。";
            return null;
        }

        private static bool ComponentMatchesBomPartKey(Component2 component, string bomKey)
        {
            if (component == null || string.IsNullOrEmpty(bomKey))
            {
                return false;
            }

            string normalizedName2 = NormalizeComponentName(component.Name2 ?? "");
            if (string.Equals(normalizedName2, bomKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                string path = component.GetPathName();
                if (!string.IsNullOrWhiteSpace(path))
                {
                    string fileStem = Path.GetFileNameWithoutExtension(path);
                    if (string.Equals(fileStem, bomKey, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 虚拟件等可能无路径
            }

            return false;
        }

        private static string NormalizeBomPartNameForMatch(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string s = raw.Trim();
            int sep = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
            if (sep >= 0 && sep < s.Length - 1)
            {
                s = s.Substring(sep + 1);
            }

            if (s.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                || s.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                s = Path.GetFileNameWithoutExtension(s);
            }

            return s.Trim();
        }

        private static string NormalizeComponentName(string componentName)
        {
            if (string.IsNullOrWhiteSpace(componentName))
            {
                return string.Empty;
            }

            int slashIndex = componentName.LastIndexOf('/');
            if (slashIndex >= 0 && slashIndex < componentName.Length - 1)
            {
                componentName = componentName.Substring(slashIndex + 1);
            }

            int lastDashIndex = componentName.LastIndexOf('-');
            if (lastDashIndex > 0 && lastDashIndex < componentName.Length - 1)
            {
                string suffix = componentName.Substring(lastDashIndex + 1);
                if (int.TryParse(suffix, out _))
                {
                    componentName = componentName.Substring(0, lastDashIndex);
                }
            }

            return componentName.Trim();
        }
    }
}
