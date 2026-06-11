using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>导出展开前抑制（压缩）倒角特征，避免展开/ExportToDWG 失败；导出结束后可恢复。</summary>
    public static class compress_chamfer_features
    {
        private const int MaxFeatureWalkSteps = 50_000;

        private static readonly List<int> SuppressedFeatureIds = new List<int>();

        /// <summary>
        /// 遍历零件特征树与实体特征，抑制未抑制的倒角特征。
        /// </summary>
        /// <param name="logPrefix">日志前缀，如 exportdwg2_body。</param>
        /// <returns>本次新抑制的倒角特征数量。</returns>
        public static int Run(ModelDoc2 swModel, string? logLabel = null, string? logPrefix = null)
        {
            SuppressedFeatureIds.Clear();
            if (swModel == null)
            {
                return 0;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return 0;
            }

            string label = ResolveLogLabel(swModel, logLabel);
            string prefix = string.IsNullOrWhiteSpace(logPrefix) ? "compress_chamfer_features" : logPrefix.Trim();
            int suppressed = 0;
            WalkPartFeatures(swModel, feat =>
            {
                if (TrySuppressChamferFeature(feat))
                {
                    suppressed++;
                }
            });

            WalkBodyFeatures(swModel, feat =>
            {
                if (TrySuppressChamferFeature(feat))
                {
                    suppressed++;
                }
            });

            if (suppressed > 0)
            {
                Console.WriteLine($"{prefix}: 「{label}」已抑制 {suppressed} 个倒角特征（导出展开前置）");
            }

            return suppressed;
        }

        /// <summary>恢复由 <see cref="Run"/> 抑制的倒角特征。</summary>
        public static int Restore(ModelDoc2 swModel, string? logPrefix = null)
        {
            if (swModel == null || SuppressedFeatureIds.Count == 0)
            {
                SuppressedFeatureIds.Clear();
                return 0;
            }

            string prefix = string.IsNullOrWhiteSpace(logPrefix) ? "compress_chamfer_features" : logPrefix.Trim();
            var idSet = new HashSet<int>(SuppressedFeatureIds);
            int restored = 0;
            WalkPartFeatures(swModel, feat => restored += TryRestoreTrackedFeature(feat, idSet));
            WalkBodyFeatures(swModel, feat => restored += TryRestoreTrackedFeature(feat, idSet));

            if (restored > 0)
            {
                Console.WriteLine($"{prefix}: 已恢复 {restored} 个倒角特征抑制状态");
            }

            SuppressedFeatureIds.Clear();
            return restored;
        }

        private static string ResolveLogLabel(ModelDoc2 swModel, string? logLabel)
        {
            if (!string.IsNullOrWhiteSpace(logLabel))
            {
                return logLabel.Trim();
            }

            string path = swModel.GetPathName();
            return string.IsNullOrWhiteSpace(path)
                ? (swModel.GetTitle() ?? "零件")
                : Path.GetFileNameWithoutExtension(path);
        }

        private static bool IsChamferFeature(Feature feat)
        {
            string type2 = feat.GetTypeName2() ?? string.Empty;
            if (string.Equals(type2, "Chamfer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                string type1 = feat.GetTypeName() ?? string.Empty;
                return string.Equals(type1, "Chamfer", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool TrySuppressChamferFeature(Feature feat)
        {
            if (!IsChamferFeature(feat))
            {
                return false;
            }

            try
            {
                if (feat.IsSuppressed())
                {
                    return false;
                }
            }
            catch
            {
            }

            int featureId;
            try
            {
                featureId = feat.GetID();
            }
            catch
            {
                return false;
            }

            try
            {
                feat.SetSuppression((int)swFeatureSuppressionAction_e.swSuppressFeature);
                SuppressedFeatureIds.Add(featureId);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"compress_chamfer_features: 倒角特征「{feat.Name}」抑制失败: {ex.Message}");
                return false;
            }
        }

        private static int TryRestoreTrackedFeature(Feature feat, HashSet<int> idSet)
        {
            int featureId;
            try
            {
                featureId = feat.GetID();
            }
            catch
            {
                return 0;
            }

            if (!idSet.Contains(featureId))
            {
                return 0;
            }

            try
            {
                if (!feat.IsSuppressed())
                {
                    return 0;
                }

                feat.SetSuppression((int)swFeatureSuppressionAction_e.swUnSuppressFeature);
                return 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"compress_chamfer_features: 倒角特征「{feat.Name}」恢复失败: {ex.Message}");
                return 0;
            }
        }

        private static void WalkFeatureAndSubs(Feature feat, Action<Feature> visit, ref int steps)
        {
            if (feat == null || steps >= MaxFeatureWalkSteps)
            {
                return;
            }

            steps++;
            visit(feat);
            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxFeatureWalkSteps)
            {
                WalkFeatureAndSubs(sub, visit, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        private static void WalkPartFeatures(ModelDoc2 swModel, Action<Feature> visit)
        {
            int steps = 0;
            Feature? f = (Feature?)swModel.FirstFeature();
            while (f != null && steps < MaxFeatureWalkSteps)
            {
                WalkFeatureAndSubs(f, visit, ref steps);
                f = (Feature?)f.GetNextFeature();
            }
        }

        private static void WalkBodyFeatures(ModelDoc2 swModel, Action<Feature> visit)
        {
            if (swModel is not PartDoc partDoc)
            {
                return;
            }

            object[]? bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null)
            {
                return;
            }

            foreach (object bodyObj in bodies)
            {
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                if (body.GetFeatures() is not object[] features)
                {
                    continue;
                }

                foreach (object fo in features)
                {
                    if (fo is Feature feat)
                    {
                        visit(feat);
                    }
                }
            }
        }
    }
}
