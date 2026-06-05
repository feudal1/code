using System;
using System.IO;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>取消孔向导螺纹孔的「近端沉孔」选项（修改会保留在零件中）。</summary>
    public static class clear_thread_hole_near_countersink
    {
        private const int MaxFeatureWalkSteps = 50_000;

        private static readonly Regex ThreadCalloutInFeatureName = new(
            @"\b(M\s*[\d.]+(?:\s*[x×]\s*[\d.]+)?)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// 遍历零件特征树，对螺纹孔向导取消近端沉孔。
        /// </summary>
        /// <param name="logPrefix">日志前缀，如 exportdwg2_body、one2step。</param>
        /// <returns>成功取消的数量。</returns>
        public static int Run(ModelDoc2 swModel, string? logLabel = null, string? logPrefix = null)
        {
            if (swModel == null)
            {
                return 0;
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return 0;
            }

            string label = logLabel ?? string.Empty;
            if (string.IsNullOrWhiteSpace(label))
            {
                string path = swModel.GetPathName();
                label = string.IsNullOrWhiteSpace(path)
                    ? (swModel.GetTitle() ?? "零件")
                    : Path.GetFileNameWithoutExtension(path);
            }

            string prefix = string.IsNullOrWhiteSpace(logPrefix) ? "clear_thread_hole_near_countersink" : logPrefix.Trim();
            int cleared = 0;
            WalkPartFeatures(
                swModel,
                feat =>
                {
                    if (!IsHoleWizardFeature(feat))
                    {
                        return;
                    }

                    if (TryClearNearSideCountersink(swModel, feat, prefix))
                    {
                        cleared++;
                    }
                });

            if (cleared > 0)
            {
                Console.WriteLine($"{prefix}: 「{label}」已取消 {cleared} 个螺纹孔的近端沉孔");
            }

            return cleared;
        }

        private static bool IsHoleWizardFeature(Feature feat)
        {
            string tn = feat.GetTypeName2() ?? string.Empty;
            return string.Equals(tn, "HoleWzd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tn, "AdvHole", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tn, "AdvancedHole", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsThreadedHoleWizardFeature(Feature feat, WizardHoleFeatureData2 data)
        {
            string name = feat.Name ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(name) && ThreadCalloutInFeatureName.IsMatch(name))
            {
                return true;
            }

            try
            {
                if (data.TapDrillDepth > 1e-12
                    || data.ThreadDepth > 1e-12
                    || data.ThruTapDrillDepth > 1e-12
                    || data.TapDrillDiameter > 1e-12
                    || data.ThruTapDrillDiameter > 1e-12)
                {
                    return true;
                }
            }
            catch
            {
            }

            return false;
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

        private static bool TryClearNearSideCountersink(ModelDoc2 swModel, Feature feat, string logPrefix)
        {
            if (feat.GetDefinition() is not WizardHoleFeatureData2 data)
            {
                return false;
            }

            if (!IsThreadedHoleWizardFeature(feat, data))
            {
                return false;
            }

            try
            {
                if (!data.NearSideCounterSink)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            bool accessed = false;
            try
            {
                try
                {
                    accessed = data.AccessSelections(swModel, null);
                }
                catch
                {
                }

                data.NearSideCounterSink = false;
                bool ok = feat.ModifyDefinition(data, swModel, null);
                if (!ok)
                {
                    Console.WriteLine(
                        $"{logPrefix}: 孔特征「{feat.Name}」ModifyDefinition(NearSideCounterSink=false) 失败");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{logPrefix}: 孔特征「{feat.Name}」近端沉孔设置失败: {ex.Message}");
                return false;
            }
            finally
            {
                if (accessed)
                {
                    try
                    {
                        data.ReleaseSelectionAccess();
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
