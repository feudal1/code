using System;
using System.Collections.Generic;
using System.Diagnostics;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>new_drw 出图前：折弯半径大于 0.3 mm 时弹窗提示（不阻断出图）。</summary>
    public static class check_bend_radius_newdrw
    {
        public const double MaxAllowedBendRadiusMm = 0.3;
        const double RadiusCompareEpsilonMm = 1e-4;

        /// <summary>遍历零件 OneBend，半径 &gt; 0.3 mm 时弹窗。</summary>
        public static void runForPart(SldWorks swApp, ModelDoc2 partModel)
        {
            if (swApp == null || partModel == null
                || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return;
            }

            var violations = CollectOversizedBendRadiusLogs(partModel);
            if (violations.Count == 0)
            {
                return;
            }

            string preview = string.Join(
                "\n",
                violations.Count <= 8 ? violations : violations.GetRange(0, 8));
            if (violations.Count > 8)
            {
                preview += $"\n… 另有 {violations.Count - 8} 处";
            }

            string msg =
                $"以下折弯半径大于 {MaxAllowedBendRadiusMm:F1} mm，请核对：\n"
                + preview;
            Console.WriteLine($"[check_bend_radius_newdrw] {msg.Replace("\n", " | ")}");
            swApp.SendMsgToUser(msg);
        }

        static List<string> CollectOversizedBendRadiusLogs(ModelDoc2 partModel)
        {
            var violations = new List<string>();
            var seenBendKeys = new HashSet<string>(StringComparer.Ordinal);

            var partDoc = (PartDoc)partModel;
            object[]? bodyObjects = (object[]?)partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
            if (bodyObjects == null || bodyObjects.Length == 0)
            {
                return violations;
            }

            foreach (object bodyObject in bodyObjects)
            {
                if (bodyObject is not Body2 body || !TryGetBodySheetMetalInfo(body, out _))
                {
                    continue;
                }

                object[]? features = (object[]?)body.GetFeatures();
                if (features == null || features.Length == 0)
                {
                    continue;
                }

                string bodyName = body.Name ?? string.Empty;
                foreach (object featureObject in features)
                {
                    if (featureObject is not Feature swFeature)
                    {
                        continue;
                    }

                    ForEachLinearSubFeature(swFeature, swSubFeat =>
                    {
                        OneBendFeatureData? obDef;
                        try
                        {
                            obDef = swSubFeat.GetDefinition() as OneBendFeatureData;
                        }
                        catch
                        {
                            return;
                        }

                        if (obDef == null)
                        {
                            return;
                        }

                        string bendKey = $"{bodyName}\0{swFeature.Name ?? ""}\0{swSubFeat.Name ?? ""}";
                        if (!seenBendKeys.Add(bendKey))
                        {
                            return;
                        }

                        double bendRadiusMm = obDef.BendRadius * 1000.0;
                        if (bendRadiusMm <= MaxAllowedBendRadiusMm + RadiusCompareEpsilonMm)
                        {
                            return;
                        }

                        string featureNameLog = string.IsNullOrEmpty(bodyName)
                            ? $"{swFeature.Name}+{swSubFeat.Name}"
                            : $"{bodyName}+{swFeature.Name}+{swSubFeat.Name}";
                        violations.Add($"{featureNameLog}：R={Math.Round(bendRadiusMm, 2)} mm");
                    });
                }
            }

            return violations;
        }

        static bool TryGetBodySheetMetalInfo(Body2 body, out double thicknessMm)
        {
            thicknessMm = 0;
            object[]? features = (object[]?)body.GetFeatures();
            if (features == null)
            {
                return false;
            }

            foreach (object featureObject in features)
            {
                if (featureObject is not Feature feature)
                {
                    continue;
                }

                if (!string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (feature.GetDefinition() is not SheetMetalFeatureData smData || smData.Thickness <= 1e-12)
                {
                    return false;
                }

                thicknessMm = smData.Thickness * 1000.0;
                return true;
            }

            return false;
        }

        static void ForEachLinearSubFeature(Feature top, Action<Feature> onSub)
        {
            const int maxSteps = 100_000;
            int steps = 0;
            Feature? sub = (Feature?)top.GetFirstSubFeature();
            while (sub != null && steps < maxSteps)
            {
                steps++;
                onSub(sub);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }
    }
}
