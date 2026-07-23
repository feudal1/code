using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        [SolidWorksAddinStudy.Command(3001, "删除毛刷组合体200重合76", "在活动装配体中查找并删除毛刷组合体200组件的重合76配合", "delete_brush_mate200", (int)swDocumentTypes_e.swDocASSEMBLY, ShowOutputWindow = false, Source = CommandSource.CommandBar)]
        private string DeleteBrushAssemblyMate200Core()
        {
            try
            {
                if (swApp == null)
                    return "SolidWorks 未初始化";

                ModelDoc2 activeModel = (ModelDoc2)swApp.ActiveDoc;
                if (activeModel == null)
                {
                    swApp.SendMsgToUser("请先打开装配体文档");
                    return "没有打开的文档";
                }

                if (activeModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    swApp.SendMsgToUser("请在装配体窗口中使用");
                    return "当前文档不是装配体";
                }

                const string componentBaseName = "毛刷组合体200";
                const string mateName = "重合76";

                Feature? topMate = FindTopLevelMateByNameAndComponent(activeModel, mateName, componentBaseName);
                if (topMate != null)
                {
                    if (DeleteFeature(activeModel, topMate))
                    {
                        activeModel.EditRebuild3();
                        string msg = $"已删除装配体中的 {mateName}";
                        swApp.SendMsgToUser(msg);
                        return msg;
                    }
                    return "删除配合失败";
                }

                Component2? comp = FindComponentByBaseName((AssemblyDoc)activeModel, componentBaseName);
                if (comp == null)
                {
                    string err = $"未找到组件 {componentBaseName}";
                    swApp.SendMsgToUser(err);
                    return err;
                }

                if (TryDeleteMateInsideComponent(comp, mateName, out string message))
                {
                    activeModel.EditRebuild3();
                    swApp.SendMsgToUser(message);
                    return message;
                }

                string fail = $"未找到 {componentBaseName} 的 {mateName} 配合";
                swApp.SendMsgToUser(fail);
                return fail;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"删除毛刷组合体200重合76失败：{ex.Message}");
                swApp?.SendMsgToUser($"删除失败：{ex.Message}");
                return ex.Message;
            }
        }

        private static Feature? FindTopLevelMateByNameAndComponent(ModelDoc2 asmDoc, string mateName, string componentBaseName)
        {
            Feature? fallback = null;
            foreach (Feature feat in EnumerateAllFeatures(asmDoc))
            {
                try
                {
                    if (!string.Equals(feat.Name?.Trim(), mateName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (feat.GetSpecificFeature2() is not Mate2 mate)
                        continue;

                    fallback = feat;
                    int count = mate.GetMateEntityCount();
                    for (int i = 0; i < count; i++)
                    {
                        if (mate.MateEntity(i) is not MateEntity2 entity)
                            continue;
                        if (entity.ReferenceComponent is not Component2 comp)
                            continue;
                        if (string.Equals(GetComponentBaseName(comp), componentBaseName, StringComparison.OrdinalIgnoreCase))
                            return feat;
                    }
                }
                catch { }
            }
            return fallback;
        }

        private static Component2? FindComponentByBaseName(AssemblyDoc asmDoc, string baseName)
        {
            object[]? raw = asmDoc.GetComponents(true) as object[];
            if (raw != null)
            {
                Component2? found = FindComponentByBaseNameRecursive(raw.OfType<Component2>(), baseName);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static Component2? FindComponentByBaseNameRecursive(IEnumerable<Component2> components, string baseName)
        {
            foreach (Component2 comp in components)
            {
                if (comp == null)
                    continue;
                try
                {
                    if (comp.IsSuppressed())
                        continue;
                }
                catch { }
                if (string.Equals(GetComponentBaseName(comp), baseName, StringComparison.OrdinalIgnoreCase))
                    return comp;
            }

            foreach (Component2 comp in components)
            {
                if (comp == null)
                    continue;
                try
                {
                    if (comp.IsSuppressed())
                        continue;
                }
                catch { }
                if (!IsSubassemblyComponent(comp))
                    continue;
                object[]? children = comp.GetChildren() as object[];
                if (children == null)
                    continue;
                Component2? found = FindComponentByBaseNameRecursive(children.OfType<Component2>(), baseName);
                if (found != null)
                    return found;
            }

            return null;
        }

        private static bool IsSubassemblyComponent(Component2 comp)
        {
            string path = comp.GetPathName()?.Trim() ?? "";
            if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                return true;
            ModelDoc2? md = comp.GetModelDoc2() as ModelDoc2;
            if (md != null)
                return md.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
            return false;
        }

        private static bool TryDeleteMateInsideComponent(Component2 comp, string mateName, out string message)
        {
            message = "";
            ModelDoc2? compDoc = null;
            bool weOpened = false;
            string? originalTitle = null;
            try
            {
                compDoc = EnsureComponentModelDoc(comp, ref weOpened);
                if (compDoc == null)
                {
                    message = "无法获取组件模型文档";
                    return false;
                }

                Feature? mateFeat = FindMateByName(compDoc, mateName);
                if (mateFeat == null)
                {
                    message = $"在组件 {GetComponentBaseName(comp)} 中未找到 {mateName}";
                    return false;
                }

                originalTitle = (swApp.ActiveDoc as ModelDoc2)?.GetTitle();
                string compTitle = compDoc.GetTitle()?.Trim() ?? "";
                if (!string.IsNullOrEmpty(compTitle))
                {
                    int err = 0;
                    swApp.ActivateDoc3(compTitle, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
                }

                if (!DeleteFeature(compDoc, mateFeat))
                {
                    message = "删除组件内部配合失败";
                    return false;
                }

                message = $"已删除组件 {GetComponentBaseName(comp)} 内部的 {mateName}";
                return true;
            }
            finally
            {
                if (!string.IsNullOrEmpty(originalTitle))
                {
                    try
                    {
                        int err = 0;
                        swApp.ActivateDoc3(originalTitle, false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref err);
                    }
                    catch { }
                }

                if (weOpened && compDoc != null)
                {
                    try { swApp.CloseDoc(compDoc.GetTitle()); } catch { }
                }
                else if (compDoc != null)
                {
                    try { compDoc.Visible = false; } catch { }
                }
            }
        }

        private static ModelDoc2? EnsureComponentModelDoc(Component2 comp, ref bool weOpened)
        {
            ModelDoc2? doc = comp.GetModelDoc2() as ModelDoc2;
            if (doc != null)
                return doc;

            try
            {
                if (comp.GetSuppression() == (int)swComponentSuppressionState_e.swComponentLightweight)
                    comp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            }
            catch { }

            doc = comp.GetModelDoc2() as ModelDoc2;
            if (doc != null)
                return doc;

            string path = comp.GetPathName()?.Trim() ?? "";
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                int errors = 0;
                int warnings = 0;
                doc = swApp.OpenDoc6(
                    path,
                    (int)swDocumentTypes_e.swDocASSEMBLY,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    "",
                    ref errors,
                    ref warnings) as ModelDoc2;
                if (doc != null)
                    weOpened = true;
            }
            return doc;
        }

        private static Feature? FindMateByName(ModelDoc2 doc, string mateName)
        {
            foreach (Feature feat in EnumerateAllFeatures(doc))
            {
                try
                {
                    if (string.Equals(feat.Name?.Trim(), mateName, StringComparison.OrdinalIgnoreCase)
                        && feat.GetSpecificFeature2() is Mate2)
                    {
                        return feat;
                    }
                }
                catch { }
            }
            return null;
        }

        private static IEnumerable<Feature> EnumerateAllFeatures(ModelDoc2 doc)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Feature? f = doc.FirstFeature() as Feature;
            while (f != null)
            {
                if (seen.Add(f.Name ?? ""))
                {
                    yield return f;
                    foreach (Feature sub in EnumerateSubFeatures(f, seen))
                        yield return sub;
                }
                f = f.GetNextFeature() as Feature;
            }
        }

        private static IEnumerable<Feature> EnumerateSubFeatures(Feature parent, HashSet<string> seen)
        {
            Feature? sub = parent.GetFirstSubFeature() as Feature;
            while (sub != null)
            {
                if (seen.Add(sub.Name ?? ""))
                {
                    yield return sub;
                    foreach (Feature child in EnumerateSubFeatures(sub, seen))
                        yield return child;
                }
                sub = sub.GetNextSubFeature() as Feature;
            }
        }

        private static string GetComponentBaseName(Component2 comp)
        {
            string name = comp.Name2?.Trim() ?? "";
            int slash = name.LastIndexOf('/');
            if (slash >= 0)
                name = name.Substring(slash + 1);

            if (string.IsNullOrEmpty(name))
                return name;

            // <n>
            int lt = name.LastIndexOf('<');
            int gt = name.LastIndexOf('>');
            if (lt >= 0 && gt > lt && gt == name.Length - 1)
            {
                string between = name.Substring(lt + 1, gt - lt - 1);
                if (between.All(char.IsDigit))
                    return name.Substring(0, lt);
            }

            // (n)
            int lp = name.LastIndexOf('(');
            int rp = name.LastIndexOf(')');
            if (lp >= 0 && rp > lp && rp == name.Length - 1)
            {
                string between = name.Substring(lp + 1, rp - lp - 1);
                if (between.All(char.IsDigit))
                    return name.Substring(0, lp).TrimEnd();
            }

            // -N / :N / space+N
            int sep = name.LastIndexOfAny(new[] { '-', ':', ' ' });
            if (sep > 0)
            {
                string suffix = name.Substring(sep + 1).TrimStart();
                if (suffix.All(char.IsDigit))
                    return name.Substring(0, sep).TrimEnd();
            }

            return name;
        }

        private static bool DeleteFeature(ModelDoc2 doc, Feature feat)
        {
            try
            {
                doc.ClearSelection2(true);
                if (!feat.Select2(false, 0))
                {
                    Debug.WriteLine("DeleteFeature: 无法选中特征");
                    return false;
                }
                doc.EditDelete();
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DeleteFeature 失败: {ex.Message}");
                return false;
            }
            finally
            {
                doc.ClearSelection2(true);
            }
        }
    }
}
