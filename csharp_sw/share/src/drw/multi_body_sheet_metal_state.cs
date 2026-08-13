using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 多实体钣金出图：按实体隔离 FlatPattern 抑制状态，避免多个展开体同时激活污染工程图视图。
    /// </summary>
    public static class multi_body_sheet_metal_state
    {
        static readonly Dictionary<string, string> s_bodyToFlatPatternConfig =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static readonly Dictionary<string, string> s_bodyToFlatPatternFeatureName =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string s_preparedPartPath = string.Empty;
        static bool s_allFlatPatternsSuppressed;

        public static void ClearBodyFlatPatternCaches()
        {
            s_bodyToFlatPatternConfig.Clear();
            s_bodyToFlatPatternFeatureName.Clear();
            s_preparedPartPath = string.Empty;
            s_allFlatPatternsSuppressed = false;
        }

        public static string? GetFlatPatternConfigurationForBody(string bodyName)
        {
            if (string.IsNullOrWhiteSpace(bodyName))
            {
                return null;
            }

            s_bodyToFlatPatternConfig.TryGetValue(bodyName.Trim(), out string? cfg);
            return cfg;
        }

        /// <summary>由平板型式引用配置反查实体名（多实体工程图 Bodies=0 时）。</summary>
        public static bool TryGetBodyNameForFlatPatternConfiguration(
            ModelDoc2 partModel,
            string? flatPatternConfigName,
            out string bodyName)
        {
            bodyName = string.Empty;
            string cfg = flatPatternConfigName?.Trim() ?? string.Empty;
            if (cfg.Length == 0)
            {
                return false;
            }

            foreach (var kv in s_bodyToFlatPatternConfig)
            {
                if (string.Equals(kv.Value, cfg, StringComparison.OrdinalIgnoreCase))
                {
                    bodyName = kv.Key;
                    return true;
                }
            }

            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            BuildBodyFlatPatternFeatureMap(partModel);
            IReadOnlyList<Body2> bodies = multi_body_drawing_views.EnumSolidBodies(partModel);
            for (int bodyIndex = 0; bodyIndex < bodies.Count; bodyIndex++)
            {
                Body2 body = bodies[bodyIndex];
                string label = multi_body_drawing_views.GetBodyLabel(body, bodyIndex);
                if (string.IsNullOrEmpty(label))
                {
                    continue;
                }

                if (s_bodyToFlatPatternConfig.TryGetValue(label, out string? mappedCfg)
                    && string.Equals(mappedCfg, cfg, StringComparison.OrdinalIgnoreCase))
                {
                    bodyName = label;
                    return true;
                }

                string? fpName = GetFlatPatternFeatureNameForBody(label);
                if (string.IsNullOrEmpty(fpName))
                {
                    Feature? fp = FindFlatPatternFeatureForBody(partModel, label);
                    fpName = fp?.Name?.Trim();
                    if (!string.IsNullOrEmpty(fpName))
                    {
                        s_bodyToFlatPatternFeatureName[label] = fpName;
                    }
                }

                string? bodyCfg = DiscoverFlatPatternConfigurationForBody(partModel, fpName);
                if (!string.IsNullOrEmpty(bodyCfg))
                {
                    s_bodyToFlatPatternConfig[label] = bodyCfg;
                }

                if (string.Equals(bodyCfg, cfg, StringComparison.OrdinalIgnoreCase))
                {
                    bodyName = label;
                    return true;
                }
            }

            return false;
        }

        public static string? GetFlatPatternFeatureNameForBody(string bodyName)
        {
            if (string.IsNullOrWhiteSpace(bodyName))
            {
                return null;
            }

            s_bodyToFlatPatternFeatureName.TryGetValue(bodyName.Trim(), out string? featName);
            return featName;
        }

        /// <summary>折叠状态下建立实体 → FlatPattern 特征名映射，供展开配置与攻牙 scope 匹配。</summary>
        public static void BuildBodyFlatPatternFeatureMap(ModelDoc2 partModel)
        {
            s_bodyToFlatPatternFeatureName.Clear();
            if (partModel == null)
            {
                return;
            }

            string partKey = GetPartCacheKey(partModel);
            bool switchedToFolded = EnsureFoldedConfiguration(partModel);
            bool samePreparedPart = string.Equals(s_preparedPartPath, partKey, StringComparison.OrdinalIgnoreCase);
            if (!samePreparedPart || !s_allFlatPatternsSuppressed)
            {
                TrySuppressAllFlatPatterns(partModel, rebuild: !switchedToFolded);
                s_preparedPartPath = partKey;
                s_allFlatPatternsSuppressed = true;
            }

            IReadOnlyList<Body2> bodies = multi_body_drawing_views.EnumSolidBodies(partModel);
            for (int bodyIndex = 0; bodyIndex < bodies.Count; bodyIndex++)
            {
                Body2 body = bodies[bodyIndex];
                string label = multi_body_drawing_views.GetBodyLabel(body, bodyIndex);
                if (string.IsNullOrEmpty(label))
                {
                    continue;
                }

                Feature? fp = FindFlatPatternFeatureForBody(partModel, label);
                if (fp == null || string.IsNullOrWhiteSpace(fp.Name))
                {
                    continue;
                }

                s_bodyToFlatPatternFeatureName[label] = fp.Name.Trim();
            }
        }

        /// <summary>
        /// 展开当前实体的 FlatPattern 并切换到该实体对应的 SM-FLAT-PATTERN 配置（与 SW 手动出图一致）。
        /// </summary>
        public static bool TryActivateBodyFlatPatternConfiguration(
            SldWorks? swApp,
            ModelDoc2 partModel,
            string bodyName,
            out string? flatPatternConfigName,
            ModelDoc2? restoreActiveDoc = null)
        {
            flatPatternConfigName = null;
            if (partModel == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return false;
            }

            string bodyTrim = bodyName.Trim();
            if (s_bodyToFlatPatternConfig.TryGetValue(bodyTrim, out string? cached))
            {
                flatPatternConfigName = cached;
                if (!string.Equals(GetActiveConfigurationName(partModel), cached, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        partModel.ShowConfiguration2(cached);
                        partModel.EditRebuild3();
                        s_allFlatPatternsSuppressed = false;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                return true;
            }

            if (!TryIsolateBodyFlatPattern(swApp, partModel, bodyTrim, restoreActiveDoc))
            {
                return false;
            }

            string? targetFpName = GetFlatPatternFeatureNameForBody(bodyTrim);
            if (string.IsNullOrEmpty(targetFpName))
            {
                Feature? targetFp = FindFlatPatternFeatureForBody(partModel, bodyTrim);
                targetFpName = targetFp?.Name?.Trim();
                if (!string.IsNullOrEmpty(targetFpName))
                {
                    s_bodyToFlatPatternFeatureName[bodyTrim] = targetFpName;
                }
            }

            flatPatternConfigName = DiscoverFlatPatternConfigurationForBody(partModel, targetFpName);
            if (string.IsNullOrEmpty(flatPatternConfigName))
            {
                return true;
            }

            s_bodyToFlatPatternConfig[bodyTrim] = flatPatternConfigName;
            try
            {
                partModel.ShowConfiguration2(flatPatternConfigName);
                partModel.EditRebuild3();
            }
            catch
            {
                // ignored
            }

            return true;
        }

        static string? DiscoverFlatPatternConfigurationForBody(
            ModelDoc2 partModel,
            string? targetFlatPatternFeatureName)
        {
            if (string.IsNullOrWhiteSpace(targetFlatPatternFeatureName))
            {
                return null;
            }

            string targetName = targetFlatPatternFeatureName.Trim();
            try
            {
                object[]? names = partModel.GetConfigurationNames() as object[];
                if (names == null)
                {
                    return null;
                }

                var flatConfigs = new List<string>();
                foreach (object obj in names)
                {
                    string cfgName = obj?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(cfgName)
                        || cfgName.IndexOf("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    flatConfigs.Add(cfgName);
                }

                flatConfigs.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string cfgName in flatConfigs)
                {
                    try
                    {
                        partModel.ShowConfiguration2(cfgName);
                        partModel.EditRebuild3();
                        Feature? feat = TryFindFeatureByName(partModel, targetName);
                        if (feat != null
                            && string.Equals(feat.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase)
                            && !IsFlatPatternSuppressed(feat))
                        {
                            return cfgName;
                        }
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
            catch
            {
                // ignored
            }

            return null;
        }

        /// <summary>每张 sheet 创建前：切回折叠配置并抑制全部 FlatPattern，保证各 solid body 可被选中和引用。</summary>
        public static bool PreparePartForBodyDrawing(ModelDoc2 partModel, string? bodyName = null)
        {
            if (partModel == null)
            {
                return false;
            }

            string partKey = GetPartCacheKey(partModel);
            bool switchedToFolded = EnsureFoldedConfiguration(partModel);
            bool samePreparedPart = string.Equals(s_preparedPartPath, partKey, StringComparison.OrdinalIgnoreCase);
            if (!samePreparedPart || !s_allFlatPatternsSuppressed)
            {
                TrySuppressAllFlatPatterns(partModel, rebuild: !switchedToFolded);
                s_preparedPartPath = partKey;
                s_allFlatPatternsSuppressed = true;
            }

            if (string.IsNullOrWhiteSpace(bodyName))
            {
                return true;
            }

            Body2? body = multi_body_drawing_views.FindSolidBodyByName(partModel, bodyName.Trim());
            if (body != null)
            {
                return true;
            }

            Console.WriteLine(
                $"[multi_body_drw] 折叠状态下未找到实体「{bodyName.Trim()}」，"
                + "请确认该实体的 FlatPattern 可恢复。");
            return false;
        }

        public static void EnsureFlatenedPartConfiguration(ModelDoc2 partModel)
            => EnsureFoldedConfiguration(partModel);

        public static bool TryIsolateBodyFlatPattern(
            SldWorks? swApp,
            ModelDoc2 partModel,
            string bodyName,
            ModelDoc2? restoreActiveDoc = null)
        {
            if (partModel == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return false;
            }

            string bodyNameTrim = bodyName.Trim();
            EnsureFoldedConfiguration(partModel);

            Feature? target = FindFlatPatternFeatureForBody(partModel, bodyNameTrim);
            if (target == null)
            {
                Console.WriteLine(
                    $"[multi_body_drw] 未找到实体「{bodyNameTrim}」FlatPattern，"
                    + "跳过抑制其它展开体（避免全部折叠）");
                return false;
            }

            int suppressedOthers = 0;
            bool targetActive = TryUnsuppressFlatPatternFeature(target);
            s_allFlatPatternsSuppressed = false;

            foreach (Feature feat in EnumerateAllFlatPatternFeatures(partModel))
            {
                if (ReferenceEquals(feat, target))
                {
                    continue;
                }

                if (TrySuppressFlatPatternFeature(partModel, feat))
                {
                    suppressedOthers++;
                }
            }

            multi_body_drawing_views.TrySelectPartSolidBody(swApp, partModel, bodyNameTrim, restoreActiveDoc);

            try
            {
                partModel.EditRebuild3();
            }
            catch
            {
                // ignored
            }

            return targetActive || !IsFlatPatternSuppressed(target);
        }

        public static void TrySuppressAllFlatPatterns(
            ModelDoc2 partModel,
            string? logLabel = null,
            bool rebuild = true)
        {
            if (partModel == null)
            {
                return;
            }

            int suppressed = 0;
            foreach (Feature feat in EnumerateAllFlatPatternFeatures(partModel))
            {
                if (TrySuppressFlatPatternFeature(partModel, feat))
                {
                    suppressed++;
                }
            }

            if (suppressed == 0 || !rebuild)
            {
                return;
            }

            try
            {
                partModel.EditRebuild3();
            }
            catch
            {
                // ignored
            }
        }

        public static Feature? FindFlatPatternFeatureForBody(ModelDoc2 partModel, string bodyName)
        {
            if (partModel == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return null;
            }

            string targetName = bodyName.Trim();
            Body2? body = multi_body_drawing_views.FindSolidBodyByName(partModel, targetName);
            Feature? fromBody = TryGetFlatPatternFeatureFromBody(body);
            if (fromBody != null)
            {
                return fromBody;
            }

            if (partModel is PartDoc part)
            {
                foreach (bool visibleOnly in new[] { true, false })
                {
                    object[]? raw = part.GetBodies2((int)swBodyType_e.swSolidBody, visibleOnly) as object[];
                    if (raw == null)
                    {
                        continue;
                    }

                    foreach (object bodyObj in raw)
                    {
                        if (bodyObj is not Body2 candidate)
                        {
                            continue;
                        }

                        if (!BodyNameMatches(candidate, targetName))
                        {
                            continue;
                        }

                        fromBody = TryGetFlatPatternFeatureFromBody(candidate);
                        if (fromBody != null)
                        {
                            return fromBody;
                        }
                    }
                }
            }

            foreach (Feature flatPattern in EnumerateAllFlatPatternFeatures(partModel))
            {
                if (partModel is not PartDoc partDoc)
                {
                    continue;
                }

                object[]? bodys = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (bodys == null)
                {
                    continue;
                }

                foreach (object bodyObj in bodys)
                {
                    if (bodyObj is not Body2 linkedBody || !BodyNameMatches(linkedBody, targetName))
                    {
                        continue;
                    }

                    if (BodyFeaturesContain(linkedBody, flatPattern))
                    {
                        return flatPattern;
                    }
                }
            }

            return null;
        }

        static Feature? TryGetFlatPatternFeatureFromBody(Body2? body)
        {
            if (body?.GetFeatures() is not object[] bodyFeatures)
            {
                return null;
            }

            for (int i = bodyFeatures.Length - 1; i >= 0; i--)
            {
                if (bodyFeatures[i] is Feature feat
                    && string.Equals(feat.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    return feat;
                }
            }

            return null;
        }

        static bool BodyNameMatches(Body2 body, string targetName)
        {
            try
            {
                return string.Equals(body.Name?.Trim(), targetName, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        static bool BodyFeaturesContain(Body2 body, Feature feature)
        {
            if (body.GetFeatures() is not object[] bodyFeatures)
            {
                return false;
            }

            foreach (object fo in bodyFeatures)
            {
                if (fo is Feature feat && ReferenceEquals(feat, feature))
                {
                    return true;
                }
            }

            return false;
        }

        static FoldedConfigurationScope ActivateFoldedConfigurationScope(ModelDoc2 partModel)
            => new FoldedConfigurationScope(partModel);

        static bool EnsureFoldedConfiguration(ModelDoc2 partModel)
        {
            string folded = ResolveFoldedConfigurationName(partModel);
            if (string.IsNullOrEmpty(folded))
            {
                return false;
            }

            string active = GetActiveConfigurationName(partModel);
            if (string.Equals(active, folded, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            try
            {
                partModel.ShowConfiguration2(folded);
                partModel.EditRebuild3();
                return true;
            }
            catch
            {
                // ignored
                return false;
            }
        }

        sealed class FoldedConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public FoldedConfigurationScope(ModelDoc2 partModel)
            {
                _model = partModel;
                _restoreName = GetActiveConfigurationName(partModel);
                string folded = ResolveFoldedConfigurationName(partModel);
                if (string.IsNullOrEmpty(folded)
                    || string.Equals(_restoreName, folded, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                try
                {
                    _model.ShowConfiguration2(folded);
                    _model.EditRebuild3();
                    _switched = true;
                }
                catch
                {
                    // ignored
                }
            }

            public void Dispose()
            {
                if (_disposed || !_switched || string.IsNullOrEmpty(_restoreName))
                {
                    return;
                }

                _disposed = true;
                try
                {
                    _model.ShowConfiguration2(_restoreName);
                    _model.EditRebuild3();
                }
                catch
                {
                    // ignored
                }
            }
        }

        static string GetPartCacheKey(ModelDoc2 partModel)
        {
            try
            {
                string path = partModel.GetPathName()?.Trim() ?? string.Empty;
                if (path.Length > 0)
                {
                    return path;
                }
            }
            catch
            {
                // ignored
            }

            return partModel.GetTitle()?.Trim() ?? string.Empty;
        }

        static string GetActiveConfigurationName(ModelDoc2 partModel)
        {
            try
            {
                return partModel.ConfigurationManager?.ActiveConfiguration?.Name?.Trim() ?? "";
            }
            catch
            {
                return "";
            }
        }

        static string ResolveFoldedConfigurationName(ModelDoc2 partModel)
        {
            string active = GetActiveConfigurationName(partModel);
            if (!string.IsNullOrEmpty(active)
                && active.IndexOf("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return active;
            }

            try
            {
                object[]? names = partModel.GetConfigurationNames() as object[];
                if (names == null)
                {
                    return active;
                }

                string? preferred = null;
                string? fallback = null;
                foreach (object obj in names)
                {
                    string name = obj?.ToString()?.Trim() ?? "";
                    if (string.IsNullOrEmpty(name)
                        || name.IndexOf("SM-FLAT-PATTERN", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    if (name.Equals("默认", StringComparison.OrdinalIgnoreCase))
                    {
                        preferred = name;
                        break;
                    }

                    fallback ??= name;
                }

                return preferred ?? fallback ?? active;
            }
            catch
            {
                return active;
            }
        }

        static Feature? TryFindFeatureByName(ModelDoc2 partModel, string featureName)
        {
            if (string.IsNullOrWhiteSpace(featureName))
            {
                return null;
            }

            string target = featureName.Trim();
            Feature? top = (Feature?)partModel.FirstFeature();
            while (top != null)
            {
                if (string.Equals(top.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    return top;
                }

                top = (Feature?)top.GetNextFeature();
            }

            foreach (Feature flatPattern in EnumerateAllFlatPatternFeatures(partModel))
            {
                if (string.Equals(flatPattern.Name, target, StringComparison.OrdinalIgnoreCase))
                {
                    return flatPattern;
                }
            }

            return null;
        }

        static IEnumerable<Feature> EnumerateAllFlatPatternFeatures(ModelDoc2 partModel)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Feature? top = (Feature?)partModel.FirstFeature();
            while (top != null)
            {
                if (string.Equals(top.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    string key = top.Name ?? string.Empty;
                    if (seen.Add(key))
                    {
                        yield return top;
                    }
                }

                top = (Feature?)top.GetNextFeature();
            }

            if (partModel is PartDoc part)
            {
                object[]? bodys = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (bodys == null)
                {
                    yield break;
                }

                foreach (object bodyObj in bodys)
                {
                    if (bodyObj is not Body2 body || body.GetFeatures() is not object[] bodyFeatures)
                    {
                        continue;
                    }

                    foreach (object fo in bodyFeatures)
                    {
                        if (fo is not Feature cand
                            || !string.Equals(cand.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string key = cand.Name ?? string.Empty;
                        if (seen.Add(key))
                        {
                            yield return cand;
                        }
                    }
                }
            }
        }

        static bool IsFlatPatternSuppressed(Feature feat)
        {
            try
            {
                return feat.IsSuppressed();
            }
            catch
            {
                return false;
            }
        }

        static bool TrySuppressFlatPatternFeature(ModelDoc2 partModel, Feature feat)
        {
            if (feat == null || IsFlatPatternSuppressed(feat))
            {
                return IsFlatPatternSuppressed(feat);
            }

            try
            {
                feat.SetSuppression((int)swFeatureSuppressionAction_e.swSuppressFeature);
                if (IsFlatPatternSuppressed(feat))
                {
                    return true;
                }

                string featName = feat.Name ?? string.Empty;
                if (!string.IsNullOrEmpty(featName))
                {
                    partModel.ClearSelection2(true);
                    if (partModel.Extension.SelectByID2(featName, "BODYFEATURE", 0, 0, 0, false, 0, null, 0))
                    {
                        partModel.EditSuppress2();
                    }
                }

                return IsFlatPatternSuppressed(feat);
            }
            catch
            {
                return false;
            }
        }

        static bool TryUnsuppressFlatPatternFeature(Feature feat)
        {
            if (feat == null || !IsFlatPatternSuppressed(feat))
            {
                return !IsFlatPatternSuppressed(feat);
            }

            try
            {
                feat.SetSuppression((int)swFeatureSuppressionAction_e.swUnSuppressFeature);
                return !IsFlatPatternSuppressed(feat);
            }
            catch
            {
                return false;
            }
        }
    }
}
