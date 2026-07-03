using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static partial class threadhol_dim
    {
        const string FlatPatternConfigMarker = "SM-FLAT-PATTERN";

        static bool IsFlatPatternSheetMetalConfigurationName(string cfgName)
            => !string.IsNullOrWhiteSpace(cfgName)
               && cfgName.IndexOf(FlatPatternConfigMarker, StringComparison.OrdinalIgnoreCase) >= 0;

        static bool ViewNeedsFlatPatternConfiguration(View view)
        {
            if (TryIsFlatPatternDrawingView(view))
                return true;

            try
            {
                var baseView = view.GetBaseView() as View;
                if (baseView != null && !TryIsFlatPatternDrawingView(baseView))
                    return true;
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static string ResolveViewReferencedConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent)
        {
            string refCfg = "";
            try
            {
                refCfg = (scopeComponent?.ReferencedConfiguration ?? view.ReferencedConfiguration ?? "").Trim();
            }
            catch
            {
                refCfg = "";
            }

            if (!ViewNeedsFlatPatternConfiguration(view))
                return refCfg;

            string? scopeBody = GetFlatPatternScopeBodyName();
            if (!string.IsNullOrWhiteSpace(scopeBody))
            {
                string? scopedCfg = multi_body_sheet_metal_state.GetFlatPatternConfigurationForBody(scopeBody);
                if (!string.IsNullOrEmpty(scopedCfg))
                {
                    ThdLogVerbose(
                        $"[threadhol_dim] 多实体 scope「{scopeBody.Trim()}」使用展开配置「{scopedCfg}」");
                    return scopedCfg;
                }
            }

            if (IsFlatPatternSheetMetalConfigurationName(refCfg))
                return refCfg;

            string hint = refCfg;
            if (string.IsNullOrEmpty(hint))
            {
                try
                {
                    hint = partModel.ConfigurationManager?.ActiveConfiguration?.Name?.Trim() ?? "";
                }
                catch
                {
                    hint = "";
                }
            }

            string? flatCfg = TryFindFlatPatternConfigurationName(partModel, hint);
            if (!string.IsNullOrEmpty(flatCfg))
            {
                ThdLogVerbose(
                    $"[threadhol_dim] 视图引用配置「{(string.IsNullOrEmpty(refCfg) ? hint : refCfg)}」"
                    + $"非展开配置，改用「{flatCfg}」读取孔/螺纹几何");
                return flatCfg;
            }

            if (string.IsNullOrEmpty(refCfg))
            {
                ThdLogVerbose("[threadhol_dim] 视图未指定引用配置，使用零件当前活动配置");
                return hint;
            }

            return refCfg;
        }

        static string? TryFindFlatPatternConfigurationName(ModelDoc2 partModel, string foldedCfgHint)
        {
            var names = EnumerateConfigurationNames(partModel);
            if (names.Count == 0)
                return null;

            foldedCfgHint = (foldedCfgHint ?? "").Trim();
            string? bestPrefixed = null;
            var flatConfigs = new List<string>();
            foreach (string name in names)
            {
                if (!IsFlatPatternSheetMetalConfigurationName(name))
                    continue;

                flatConfigs.Add(name);
                if (!string.IsNullOrEmpty(foldedCfgHint)
                    && name.StartsWith(foldedCfgHint, StringComparison.OrdinalIgnoreCase)
                    && (bestPrefixed == null
                        || string.Compare(name, bestPrefixed, StringComparison.OrdinalIgnoreCase) < 0))
                {
                    bestPrefixed = name;
                }
            }

            if (bestPrefixed != null)
                return bestPrefixed;

            if (flatConfigs.Count == 0)
                return null;

            flatConfigs.Sort(StringComparer.OrdinalIgnoreCase);
            return flatConfigs[0];
        }

        static List<string> EnumerateConfigurationNames(ModelDoc2 partModel)
        {
            var list = new List<string>();
            try
            {
                object[]? names = partModel.GetConfigurationNames() as object[];
                if (names == null)
                    return list;

                foreach (object obj in names)
                {
                    string name = obj?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(name))
                        list.Add(name);
                }
            }
            catch
            {
                // ignored
            }

            return list;
        }

        static bool TryIsFlatPatternDrawingView(View view)
        {
            try
            {
                return view.IsFlatPatternView();
            }
            catch
            {
                // 旧版 Interop 无 IsFlatPatternView 时回退方向名
            }

            string orientation = view.GetOrientationName()?.Trim() ?? string.Empty;
            if (orientation.Equals("平板型式", StringComparison.Ordinal))
                return true;

            return orientation.Equals("Flat pattern", StringComparison.OrdinalIgnoreCase);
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

        static bool ConfigurationNameExists(ModelDoc2 partModel, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            foreach (string n in EnumerateConfigurationNames(partModel))
            {
                if (string.Equals(n, name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>由展开配置名反推折叠配置（如 默认SM-FLAT-PATTERN → 默认）。</summary>
        static string? TryFindFoldedConfigurationName(ModelDoc2 partModel, string? flatOrRefCfg)
        {
            flatOrRefCfg = (flatOrRefCfg ?? "").Trim();
            if (string.IsNullOrEmpty(flatOrRefCfg))
                return null;

            if (!IsFlatPatternSheetMetalConfigurationName(flatOrRefCfg))
                return flatOrRefCfg;

            int idx = flatOrRefCfg.IndexOf(FlatPatternConfigMarker, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                string prefix = flatOrRefCfg.Substring(0, idx).TrimEnd('-', ' ', '_');
                if (ConfigurationNameExists(partModel, prefix))
                    return prefix;
            }

            string? best = null;
            foreach (string name in EnumerateConfigurationNames(partModel))
            {
                if (IsFlatPatternSheetMetalConfigurationName(name))
                    continue;
                if (flatOrRefCfg.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                    && (best == null || name.Length > best.Length))
                {
                    best = name;
                }
            }

            return best;
        }

        static IDisposable ActivateViewReferencedPartConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent)
            => ActivatePartConfiguration(
                partModel,
                ResolveViewReferencedConfiguration(partModel, view, scopeComponent));

        static IDisposable ActivatePartConfiguration(ModelDoc2 partModel, string targetConfigName)
            => new PartConfigurationScope(partModel, targetConfigName);

        sealed class PartConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public PartConfigurationScope(ModelDoc2 partModel, string targetConfigName)
            {
                _model = partModel;
                _restoreName = "";
                _switched = false;
                targetConfigName = (targetConfigName ?? "").Trim();
                try
                {
                    _restoreName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                if (string.IsNullOrEmpty(targetConfigName))
                    return;

                if (string.Equals(_restoreName, targetConfigName, StringComparison.OrdinalIgnoreCase))
                    return;

                try
                {
                    ThdLogVerbose(
                        $"[threadhol_dim] 切换零件到配置「{targetConfigName}」（原「{_restoreName}」）");
                    partModel.ShowConfiguration2(targetConfigName);
                    _switched = true;
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[threadhol_dim] 切换配置失败: {ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed || !_switched || string.IsNullOrEmpty(_restoreName))
                    return;

                _disposed = true;
                try
                {
                    _model.ShowConfiguration2(_restoreName);
                    _model.EditRebuild3();
                    ThdLogVerbose($"[threadhol_dim] 已恢复零件配置「{_restoreName}」");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[threadhol_dim] 恢复配置失败: {ex.Message}");
                }
            }
        }

        sealed class ViewReferencedConfigurationScope : IDisposable
        {
            readonly PartConfigurationScope _inner;

            public ViewReferencedConfigurationScope(ModelDoc2 partModel, View view, Component2? scopeComponent)
            {
                string refCfg = ResolveViewReferencedConfiguration(partModel, view, scopeComponent);
                if (string.IsNullOrEmpty(refCfg))
                {
                    _inner = new PartConfigurationScope(partModel, "");
                    return;
                }

                try
                {
                    string active = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                    if (string.Equals(active, refCfg, StringComparison.OrdinalIgnoreCase))
                        Console.WriteLine($"[threadhol_dim] 零件已处于视图引用配置「{refCfg}」");
                }
                catch
                {
                    // ignored
                }

                _inner = new PartConfigurationScope(partModel, refCfg);
            }

            public void Dispose() => _inner.Dispose();
        }
    }
}
