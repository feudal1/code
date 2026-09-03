using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    public partial class AddinStudy
    {
        /// <summary>
        /// 删除当前草图中参考几何已不存在的「过时标注」：
        /// 灰色悬空尺寸（参考点/线被删掉后残留的尺寸）+ 悬空几何关系。
        /// </summary>
        [SolidWorksAddinStudy.Command(2037, "删除过时标注", "删除当前草图中参考几何已不存在的悬空尺寸和几何关系", "delete_dangling_annotations",
            (int)swDocumentTypes_e.swDocPART, ShowOutputWindow = false, Source = CommandSource.ContextMenu)]
        private void DeleteDanglingSketchAnnotations()
        {
            try
            {
                if (swApp == null)
                {
                    PluginRuntimeLog.WriteLine("删除过时标注：SolidWorks 未初始化");
                    return;
                }

                var swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel == null)
                {
                    PluginRuntimeLog.WriteLine("删除过时标注：请先打开零件文档");
                    return;
                }

                if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    PluginRuntimeLog.WriteLine("删除过时标注：当前文档不是零件");
                    return;
                }

                Sketch activeSketch = swModel.SketchManager.ActiveSketch;
                if (activeSketch == null)
                {
                    PluginRuntimeLog.WriteLine("删除过时标注：当前没有进入草图编辑状态");
                    swApp.SendMsgToUser("请先进入草图编辑状态，再执行「删除过时标注」");
                    return;
                }

                // 1) 悬空几何关系：GetEntities 为空或含 null 项 = 参考几何已丢失
                var relMgr = activeSketch.RelationManager;
                var danglingRelations = new List<SketchRelation>();
                try
                {
                    int relCount = relMgr.GetRelationsCount(0);
                    if (relCount > 0 && relMgr.GetRelations(0) is object[] relations)
                    {
                        foreach (object relObj in relations)
                        {
                            if (relObj is SketchRelation relation && IsDanglingSketchRelation(relation))
                                danglingRelations.Add(relation);
                        }
                    }
                }
                catch (Exception ex)
                {
                    PluginRuntimeLog.WriteLine($"删除过时标注：读取几何关系失败：{ex.Message}");
                }

                int deletedRelations = 0;
                foreach (SketchRelation relation in danglingRelations)
                {
                    try
                    {
                        if (relMgr.DeleteRelation(relation))
                            deletedRelations++;
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"删除过时标注：删除几何关系失败：{ex.Message}");
                    }
                }

                // 2) 悬空尺寸：尺寸挂在草图特征上，Annotation.IsDangling() = 灰色过时标注
                var danglingAnnotations = new List<Annotation>();
                Feature sketchFeature = FindSketchFeature(swModel, activeSketch);
                if (sketchFeature != null)
                {
                    object dimObj = sketchFeature.GetFirstDisplayDimension();
                    while (dimObj != null)
                    {
                        if (dimObj is DisplayDimension dispDim
                            && dispDim.GetAnnotation() is Annotation annotation
                            && IsDanglingAnnotation(annotation))
                        {
                            danglingAnnotations.Add(annotation);
                        }

                        dimObj = sketchFeature.GetNextDisplayDimension(dimObj);
                    }
                }
                else
                {
                    PluginRuntimeLog.WriteLine("删除过时标注：未找到活动草图对应的特征，跳过尺寸检查");
                }

                SelectData selData = ((SelectionMgr)swModel.SelectionManager).CreateSelectData() as SelectData;
                int deletedDims = 0;
                foreach (Annotation annotation in danglingAnnotations)
                {
                    try
                    {
                        swModel.ClearSelection2(true);
                        if (!annotation.Select3(false, selData))
                        {
                            PluginRuntimeLog.WriteLine("删除过时标注：选中悬空尺寸失败，跳过");
                            continue;
                        }

                        swModel.EditDelete();
                        if (((SelectionMgr)swModel.SelectionManager).GetSelectedObjectCount2(-1) == 0)
                            deletedDims++;
                        else
                            PluginRuntimeLog.WriteLine("删除过时标注：删除尺寸后仍有选中项，未计入");
                    }
                    catch (Exception ex)
                    {
                        PluginRuntimeLog.WriteLine($"删除过时标注：删除尺寸失败：{ex.Message}");
                    }
                }

                swModel.ClearSelection2(true);
                swModel.GraphicsRedraw2();

                PluginRuntimeLog.WriteLine($"删除过时标注：完成，删除悬空尺寸 {deletedDims} 个、悬空几何关系 {deletedRelations} 个");
                swApp.SendMsgToUser(
                    deletedDims == 0 && deletedRelations == 0
                        ? "当前草图没有过时标注（悬空尺寸 / 几何关系）"
                        : $"已删除过时标注：悬空尺寸 {deletedDims} 个，悬空几何关系 {deletedRelations} 个");
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.WriteLine($"删除过时标注：失败：{ex.Message}");
                swApp?.SendMsgToUser($"删除过时标注失败：{ex.Message}");
            }
        }

        private static bool IsDanglingSketchRelation(SketchRelation relation)
        {
            try
            {
                if (relation.GetEntitiesCount() <= 0)
                    return true;

                if (!(relation.GetEntities() is object[] entities))
                    return true;

                foreach (object entity in entities)
                {
                    if (entity == null)
                        return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                // 判定不了就保守保留，避免误删有效关系
                PluginRuntimeLog.WriteLine($"删除过时标注：判断几何关系状态失败，保留：{ex.Message}");
                return false;
            }
        }

        private static bool IsDanglingAnnotation(Annotation annotation)
        {
            try
            {
                return annotation.IsDangling();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>遍历特征树，按 COM 对象身份找到活动草图对应的特征（尺寸挂在特征上）。</summary>
        private static Feature FindSketchFeature(ModelDoc2 swModel, Sketch activeSketch)
        {
            Feature feat = (Feature)swModel.FirstFeature();
            while (feat != null)
            {
                if (feat.GetSpecificFeature2() is Sketch sketch && IsSameComObject(sketch, activeSketch))
                    return feat;

                feat = (Feature)feat.GetNextFeature();
            }

            return null;
        }

        private static bool IsSameComObject(object a, object b)
        {
            IntPtr pa = IntPtr.Zero;
            IntPtr pb = IntPtr.Zero;
            try
            {
                pa = Marshal.GetIUnknownForObject(a);
                pb = Marshal.GetIUnknownForObject(b);
                return pa == pb;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (pa != IntPtr.Zero) Marshal.Release(pa);
                if (pb != IntPtr.Zero) Marshal.Release(pb);
            }
        }
    }
}
