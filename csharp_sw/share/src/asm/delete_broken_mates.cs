using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 遍历装配体特征树，删除配合特征（<see cref="Mate2"/>）且 <see cref="Feature.GetErrorCode2"/> 非零的配合（特征树中带重建错误的配合）。
    /// </summary>
    public static class delete_broken_mates
    {
        public static int Run(ModelDoc2 swModel)
        {
            if (swModel == null)
            {
                return 0;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return 0;
            }

            swModel.EditRebuild3();

            var toDelete = new List<Feature>();
            Feature root = (Feature)swModel.FirstFeature();
            CollectBrokenMatesRecursive(root, toDelete);

            swModel.ClearSelection2(true);
            int deleted = 0;
            foreach (Feature feat in toDelete)
            {
                try
                {
                    if (feat == null)
                    {
                        continue;
                    }

                    string featName = feat.Name ?? "";
                    swModel.ClearSelection2(true);
                    bool sel = feat.Select2(false, 0);
                    if (!sel)
                    {
                        Console.WriteLine($"无法选中配合特征，跳过: {featName}");
                        continue;
                    }

                    swModel.EditDelete();
                    deleted++;
                    Console.WriteLine($"已删除配合: {featName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"删除配合失败: {ex.Message}");
                }
                finally
                {
                    swModel.ClearSelection2(true);
                }
            }

            return deleted;
        }

        private static void CollectBrokenMatesRecursive(Feature feat, List<Feature> acc)
        {
            Feature f = feat;
            while (f != null)
            {
                TryAddBrokenMate(f, acc);
                Feature sub = (Feature)f.GetFirstSubFeature();
                if (sub != null)
                {
                    CollectBrokenMatesRecursive(sub, acc);
                }

                f = (Feature)f.GetNextFeature();
            }
        }

        private static void TryAddBrokenMate(Feature feat, List<Feature> acc)
        {
            try
            {
                if (feat.IsSuppressed())
                {
                    return;
                }

                object spec = feat.GetSpecificFeature2();
                if (spec is Mate2)
                {
                    int errCode = feat.GetErrorCode2(out _);
                    if (errCode != 0)
                    {
                        acc.Add(feat);
                    }
                }
            }
            catch
            {
                // 非配合特征或 COM 异常：忽略
            }
        }
    }
}
