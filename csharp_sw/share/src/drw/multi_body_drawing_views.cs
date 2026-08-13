using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 多实体零件：每个钣金 solid body 各占一张图纸，每张图纸内为完整钣金三视图 + 展开 + 平板型式。
    /// </summary>
    public static class multi_body_drawing_views
    {
        private const string DefaultSheetFormatBaseName = "all_space_a4";

        public sealed class MultiBodySheetResult
        {
            public string SheetName { get; set; } = string.Empty;
            public string BodyLabel { get; set; } = string.Empty;
            public string? FlatPatternConfiguration { get; set; }
            public View? MainView { get; set; }
            public View? Unfold1 { get; set; }
            public View? Unfold2 { get; set; }
            public View? FlatPattern { get; set; }
        }

        public static IReadOnlyList<Body2> EnumSolidBodies(ModelDoc2 partModel)
        {
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return Array.Empty<Body2>();
            }

            object[]? raw = ((PartDoc)partModel).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (raw == null || raw.Length == 0)
            {
                return Array.Empty<Body2>();
            }

            return raw.OfType<Body2>().ToList();
        }

        /// <summary>实体特征树中是否含 SheetMetal（与 BOM/展开导出判定一致）。</summary>
        public static bool IsSheetMetalBody(Body2? body)
        {
            if (body == null)
            {
                return false;
            }

            object[]? features = body.GetFeatures() as object[];
            if (features == null || features.Length == 0)
            {
                return false;
            }

            foreach (object featureObject in features)
            {
                if (featureObject is Feature feature
                    && string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>读取实体自身钣金特征的实时板厚（mm），不使用可能滞后的切割清单值。</summary>
        public static bool TryGetSheetMetalThicknessMm(Body2? body, out double thicknessMm)
        {
            thicknessMm = 0;
            if (body == null)
            {
                return false;
            }

            try
            {
                if (body.GetFeatures() is not object[] features)
                {
                    return false;
                }

                foreach (object featureObject in features)
                {
                    if (featureObject is not Feature feature
                        || !string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase)
                        || feature.GetDefinition() is not SheetMetalFeatureData data
                        || data.Thickness <= 1e-12)
                    {
                        continue;
                    }

                    thicknessMm = Math.Round(data.Thickness * 1000.0, 2);
                    return thicknessMm > 0.1;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetSheetMetalThicknessMm: {ex.Message}");
            }

            return false;
        }

        /// <summary>仅保留含钣金特征的实体。</summary>
        public static IReadOnlyList<Body2> FilterSheetMetalBodies(IReadOnlyList<Body2> bodies)
        {
            if (bodies == null || bodies.Count == 0)
            {
                return Array.Empty<Body2>();
            }

            var sheetMetal = new List<Body2>();
            for (int i = 0; i < bodies.Count; i++)
            {
                Body2 body = bodies[i];
                if (IsSheetMetalBody(body))
                {
                    sheetMetal.Add(body);
                }
            }

            return sheetMetal;
        }

        /// <summary>
        /// 按名称/关键字过滤实体；未指定 filter 时返回全部。
        /// </summary>
        public static IReadOnlyList<Body2> FilterBodies(
            IReadOnlyList<Body2> allBodies,
            string? bodyName = null,
            IReadOnlyList<string>? bodyNames = null,
            string? keyword = null)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(bodyName))
            {
                keys.Add(bodyName.Trim());
            }

            if (bodyNames != null)
            {
                foreach (string name in bodyNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        keys.Add(name.Trim());
                    }
                }
            }

            string? kw = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
            if (keys.Count == 0 && string.IsNullOrEmpty(kw))
            {
                return allBodies;
            }

            var filtered = new List<Body2>();
            for (int i = 0; i < allBodies.Count; i++)
            {
                Body2 body = allBodies[i];
                string label = GetBodyLabel(body, i);
                if (keys.Count > 0)
                {
                    if (keys.Contains(label))
                    {
                        filtered.Add(body);
                    }

                    continue;
                }

                if (!string.IsNullOrEmpty(kw)
                    && label.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    filtered.Add(body);
                }
            }

            return filtered;
        }

        /// <summary>从已有工程图的当前图纸视图反查该 sheet 对应的实体名。</summary>
        public static string? TryGetBodyNameForSheet(
            DrawingDoc drawingDoc,
            string sheetName,
            ModelDoc2 partModel)
        {
            if (drawingDoc == null || string.IsNullOrWhiteSpace(sheetName) || partModel == null)
            {
                return null;
            }

            try
            {
                if (!drawingDoc.ActivateSheet(sheetName.Trim())
                    || drawingDoc.IGetCurrentSheet() is not Sheet sheet
                    || sheet.GetViews() is not object[] views)
                {
                    return null;
                }

                for (int i = 1; i < views.Length; i++)
                {
                    if (views[i] is not View view)
                    {
                        continue;
                    }

                    if (TryGetSingleViewBodyName(view, out string bodyName))
                    {
                        return bodyName;
                    }

                    string configName = view.ReferencedConfiguration?.Trim() ?? string.Empty;
                    if (multi_body_sheet_metal_state.TryGetBodyNameForFlatPatternConfiguration(
                            partModel,
                            configName,
                            out string flatBodyName))
                    {
                        return flatBodyName;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetBodyNameForSheet({sheetName}): {ex.Message}");
            }

            return null;
        }

        /// <summary>已有多实体工程图中逐 sheet 调用回调，避免调用方重复处理图纸遍历。</summary>
        public static void ForEachDrawingSheet(
            DrawingDoc drawingDoc,
            Action<string> action)
        {
            if (drawingDoc == null || action == null)
            {
                return;
            }

            try
            {
                if (drawingDoc.GetSheetNames() is not object[] sheetNames)
                {
                    return;
                }

                foreach (object sheetObject in sheetNames)
                {
                    string name = sheetObject?.ToString()?.Trim() ?? string.Empty;
                    if (name.Length > 0)
                    {
                        action(name);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ForEachDrawingSheet: {ex.Message}");
            }
        }

        /// <summary>
        /// 每个实体一张图纸，图纸内走与单实体相同的 L 形布局计划。
        /// </summary>
        public static bool TryCreateFullViewsPerSheet(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string partPath,
            ModelDoc2 partModel,
            IReadOnlyList<Body2> bodies,
            out List<MultiBodySheetResult> sheetResults,
            out string? reason)
        {
            sheetResults = new List<MultiBodySheetResult>();
            reason = null;
            if (swApp == null || drawingModel == null || drawingDoc == null || partModel == null
                || bodies == null || bodies.Count == 0)
            {
                reason = "参数无效。";
                return false;
            }

            string originalSheetName = GetCurrentSheetName(drawingDoc);
            var addedSheetNames = new List<string>();
            var usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(originalSheetName))
            {
                usedSheetNames.Add(originalSheetName);
            }

            var usedPaletteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<string> modelViewNames = EnumPartModelViewNames(partModel);
            string fallbackOrientation = ResolveBestModelViewOrientation(
                drawingModel, drawingDoc, partPath, partModel, bodies[0], 0.02, 0.02);

            Console.WriteLine(
                $"[multi_body_drw] {bodies.Count} 个实体 → 各 1 张图纸（三视图+展开+平板），模型视图 {modelViewNames.Count} 个。");

            multi_body_sheet_metal_state.ClearBodyFlatPatternCaches();
            multi_body_sheet_metal_state.BuildBodyFlatPatternFeatureMap(partModel);

            try
            {
                for (int i = 0; i < bodies.Count; i++)
                {
                    Stopwatch bodySw = Stopwatch.StartNew();
                    Body2 body = bodies[i];
                    string bodyLabel = GetBodyLabel(body, i);
                    string targetSheetName;

                    if (i == 0)
                    {
                        targetSheetName = originalSheetName;
                        if (string.IsNullOrWhiteSpace(targetSheetName))
                        {
                            reason = "无法读取首张图纸名称。";
                            return false;
                        }

                        drawingDoc.ActivateSheet(targetSheetName);
                    }
                    else
                    {
                        targetSheetName = BuildUniqueSheetName(bodyLabel, i, usedSheetNames);
                        if (!TryAddSheetWithFormat(drawingDoc, drawingModel, targetSheetName, out reason))
                        {
                            RollbackMultiBodyAttempt(drawingModel, drawingDoc, originalSheetName, addedSheetNames);
                            sheetResults.Clear();
                            return false;
                        }

                        addedSheetNames.Add(targetSheetName);
                    }

                    DeleteAllViewsOnCurrentSheet(drawingModel, drawingDoc);

                    if (!multi_body_sheet_metal_state.PreparePartForBodyDrawing(partModel, bodyLabel))
                    {
                        reason = $"实体「{bodyLabel}」在折叠状态下不可用。";
                        RollbackMultiBodyAttempt(drawingModel, drawingDoc, originalSheetName, addedSheetNames);
                        sheetResults.Clear();
                        return false;
                    }

                    if (!TryCreateBodySheetMetalViewsOnActiveSheet(
                            swApp,
                            drawingModel,
                            drawingDoc,
                            partPath,
                            partModel,
                            bodyLabel,
                            modelViewNames,
                            usedPaletteNames,
                            fallbackOrientation,
                            out View? view1,
                            out View? view2,
                            out View? view3,
                            out View? view4,
                            out reason))
                    {
                        RollbackMultiBodyAttempt(drawingModel, drawingDoc, originalSheetName, addedSheetNames);
                        sheetResults.Clear();
                        return false;
                    }

                    sheetResults.Add(new MultiBodySheetResult
                    {
                        SheetName = targetSheetName,
                        BodyLabel = bodyLabel,
                        FlatPatternConfiguration =
                            multi_body_sheet_metal_state.GetFlatPatternConfigurationForBody(bodyLabel),
                        MainView = view1,
                        Unfold1 = view2,
                        Unfold2 = view3,
                        FlatPattern = view4,
                    });

                    Console.WriteLine(
                        $"[multi_body_drw] 图纸「{targetSheetName}」← 实体「{bodyLabel}」，"
                        + $"主={view1?.Name} 展1={view2?.Name ?? "无"} 展2={view3?.Name ?? "无"} 平板={view4?.Name ?? "无"}"
                        + $"，实体视图创建耗时={bodySw.ElapsedMilliseconds}ms");
                }

                if (sheetResults.Count > 0)
                {
                    drawingDoc.ActivateSheet(sheetResults[0].SheetName);
                    foreach (MultiBodySheetResult sheet in sheetResults)
                    {
                        if (string.IsNullOrWhiteSpace(sheet.BodyLabel))
                        {
                            continue;
                        }

                        drawingDoc.ActivateSheet(sheet.SheetName);
                        multi_body_sheet_metal_state.TryActivateBodyFlatPatternConfiguration(
                            swApp, partModel, sheet.BodyLabel, out _, drawingModel);
                    }
                }

                drawingModel.EditRebuild3();
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                RollbackMultiBodyAttempt(drawingModel, drawingDoc, originalSheetName, addedSheetNames);
                sheetResults.Clear();
                return false;
            }
        }

        /// <summary>
        /// 多实体钣金：创建展开/平板视图前须在零件中选中目标实体（SW API 要求）。
        /// 须短暂激活零件文档才能选中；<paramref name="restoreActiveDoc"/> 指定切回工程图后再限定主视图 Bodies。
        /// </summary>
        public static bool TrySelectPartSolidBody(
            SldWorks? swApp,
            ModelDoc2 partModel,
            string bodyName,
            ModelDoc2? restoreActiveDoc = null)
        {
            if (partModel == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return false;
            }

            multi_body_sheet_metal_state.PreparePartForBodyDrawing(partModel, bodyName);
            Body2? body = FindSolidBodyByNameInternal(partModel, bodyName);
            if (body == null)
            {
                Console.WriteLine($"[multi_body_drw] 零件中未找到实体「{bodyName}」供选择");
                return false;
            }

            ModelDoc2? prevActive = swApp?.ActiveDoc as ModelDoc2;
            ModelDoc2? restoreTarget = restoreActiveDoc ?? prevActive;
            bool needPartActivate = swApp != null && !ReferenceEquals(swApp.ActiveDoc, partModel);
            try
            {
                if (needPartActivate)
                {
                    swApp!.ActivateDoc3(
                        partModel.GetTitle(),
                        false,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                        0);
                }

                partModel.ClearSelection2(true);
                bool selected = body.Select2(false, null);
                return selected;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[multi_body_drw] 选中实体「{bodyName}」失败：{ex.Message}");
                return false;
            }
            finally
            {
                if (needPartActivate
                    && restoreTarget != null
                    && !ReferenceEquals(restoreTarget, partModel))
                {
                    try
                    {
                        swApp!.ActivateDoc3(
                            restoreTarget.GetTitle(),
                            false,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            0);
                    }
                    catch
                    {
                        // 忽略恢复失败
                    }
                }
            }
        }

        public static void PrepareParentViewForUnfold(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partModel,
            View parentView,
            string bodyLabel)
        {
            TryScopeViewToBody(drawingModel, drawingDoc, parentView, bodyLabel);
            TrySelectPartSolidBody(swApp, partModel, bodyLabel, drawingModel);
            TryScopeViewToBody(drawingModel, drawingDoc, parentView, bodyLabel);
            drawingModel.Extension.SelectByID2(parentView.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
        }

        /// <summary>创建平板型式（钣金视图）前：仅展开当前实体的 FlatPattern。</summary>
        public static void PrepareParentViewForFlatPattern(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partModel,
            View parentView,
            string bodyLabel)
        {
            multi_body_sheet_metal_state.TryActivateBodyFlatPatternConfiguration(
                swApp, partModel, bodyLabel, out _, drawingModel);
            TrySelectPartSolidBody(swApp, partModel, bodyLabel, drawingModel);
            drawingModel.Extension.SelectByID2(parentView.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
        }

        public static bool TrySetViewFlatPatternConfiguration(View? view, string? flatConfigName, string bodyLabel)
        {
            if (view == null || string.IsNullOrWhiteSpace(flatConfigName))
            {
                return false;
            }

            try
            {
                view.ReferencedConfiguration = flatConfigName.Trim();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[multi_body_drw] {view.Name} 设置引用配置失败：{ex.Message}");
                return false;
            }
        }

        public static void RescopeViewsToBody(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string bodyName,
            params View?[] views)
        {
            ScopeAllViewsToBody(drawingModel, drawingDoc, bodyName, views);
        }

        static bool TryCreateBodySheetMetalViewsOnActiveSheet(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string partPath,
            ModelDoc2 partModel,
            string bodyLabel,
            IReadOnlyList<string> modelViewNames,
            ISet<string> usedPaletteNames,
            string fallbackOrientation,
            out View? view1,
            out View? view2,
            out View? view3,
            out View? view4,
            out string? reason)
        {
            view1 = view2 = view3 = view4 = null;
            reason = null;

            const double probeX = 0.02;
            const double probeY = 0.02;
            const double probeStep = 0.03;

            view1 = TryCreateBodyScopedView(
                drawingModel,
                drawingDoc,
                partModel,
                partPath,
                bodyLabel,
                modelViewNames,
                usedPaletteNames,
                fallbackOrientation,
                probeX,
                probeY,
                out string? createNote);

            if (view1 == null)
            {
                reason = $"实体「{bodyLabel}」主视图创建失败{createNote}。";
                return false;
            }

            if (!EnsureViewShowsBody(drawingModel, drawingDoc, view1, bodyLabel))
            {
                reason = $"实体「{bodyLabel}」主视图无法限定为单实体。";
                DeleteDrawingView(drawingModel, view1);
                view1 = null;
                return false;
            }

            ApplyDrawingViewDisplaySettings(drawingModel, drawingDoc, view1, bodyLabel);

            view2 = TryCreateUnfoldedViewForBody(
                swApp, drawingModel, drawingDoc, partModel, view1, bodyLabel, probeX + probeStep, probeY);
            view3 = TryCreateUnfoldedViewForBody(
                swApp, drawingModel, drawingDoc, partModel, view1, bodyLabel, probeX, probeY + probeStep);
            view4 = TryCreateFlatPatternViewForBody(
                swApp, drawingModel, drawingDoc, partModel, partPath, view1, bodyLabel,
                probeX + probeStep, probeY + probeStep);

            if (view2 == null && view3 == null)
            {
                Console.WriteLine($"[multi_body_drw] 实体「{bodyLabel}」展开视图创建失败（已选实体+主视图）");
            }

            if (!New_drw.TryRecreateSheetMetalViewsAtPlannedLayout(
                    swApp,
                    drawingModel,
                    drawingDoc,
                    partModel,
                    partPath,
                    ref view1,
                    ref view2,
                    ref view3,
                    ref view4,
                    bodyLabel))
            {
                Console.WriteLine($"[multi_body_drw] 实体「{bodyLabel}」创建计划失败，回退网格布局。");
                var failedEntries = new (View?, drw_view_layout.ViewLayoutSlot)[]
                {
                    (view1, drw_view_layout.ViewLayoutSlot.BottomLeft),
                    (view2, drw_view_layout.ViewLayoutSlot.BottomRight),
                    (view3, drw_view_layout.ViewLayoutSlot.TopLeft),
                    (view4, drw_view_layout.ViewLayoutSlot.TopRight),
                };
                drw_view_layout.TryArrangeGridViews(drawingModel, drawingDoc, failedEntries);
                view2 = failedEntries[1].Item1;
                view3 = failedEntries[2].Item1;
                view4 = failedEntries[3].Item1;
            }

            if (view1 == null)
            {
                reason = $"实体「{bodyLabel}」布局后缺少主视图。";
                DeleteViews(drawingModel, new[] { view1, view2, view3, view4 }.Where(v => v != null).Cast<View>().ToList());
                view1 = view2 = view3 = view4 = null;
                return false;
            }

            ScopeAllViewsToBody(drawingModel, drawingDoc, bodyLabel, view1, view2, view3, view4);
            return true;
        }

        static View? TryCreateUnfoldedViewForBody(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partModel,
            View parentView,
            string bodyLabel,
            double x,
            double y)
        {
            PrepareParentViewForUnfold(swApp, drawingModel, drawingDoc, partModel, parentView, bodyLabel);
            New_drw.EnsureSilentDrawingAutomation(swApp);
            // NotAligned=true：坐标落位，避免鼠标放置
            View? unfold = drawingDoc.CreateUnfoldedViewAt3(x, y, 0, true);
            if (unfold == null)
            {
                return null;
            }

            drawingModel.EditRebuild3();
            if (!EnsureViewShowsBody(drawingModel, drawingDoc, unfold, bodyLabel))
            {
                Console.WriteLine(
                    $"[multi_body_drw] 展开视图 {unfold.Name} 未限定实体「{bodyLabel}」，已删除");
                DeleteDrawingView(drawingModel, unfold);
                return null;
            }

            ApplyDrawingViewDisplaySettings(drawingModel, drawingDoc, unfold, $"{bodyLabel}/展开");
            return unfold;
        }

        /// <summary>
        /// 多实体平板型式：先在零件中选实体，再 CreateFlatPatternViewFromModelView3 或调色板 Flat Pattern。
        /// SW API 无 SetOrientationName；等价于属性面板勾选「平板型式」须通过上述创建方式实现。
        /// </summary>
        static View? TryCreateFlatPatternViewForBody(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partModel,
            string partPath,
            View parentView,
            string bodyLabel,
            double x,
            double y)
        {
            PrepareParentViewForFlatPattern(swApp, drawingModel, drawingDoc, partModel, parentView, bodyLabel);
            string? bodyFlatCfg = multi_body_sheet_metal_state.GetFlatPatternConfigurationForBody(bodyLabel);

            foreach (string paletteName in new[]
                     {
                         bodyLabel,
                         "Flat Pattern",
                         "平板型式",
                         "*Flat Pattern",
                         "(A) Flat Pattern",
                         "(A) 平板型式",
                     })
            {
                try
                {
                    View? paletteView = drawingDoc.DropDrawingViewFromPalette2(paletteName, x, y, 0);
                    if (paletteView == null)
                    {
                        continue;
                    }

                    drawingModel.EditRebuild3();
                    if (EnsureViewShowsBody(drawingModel, drawingDoc, paletteView, bodyLabel))
                    {
                        ApplyDrawingViewDisplaySettings(drawingModel, drawingDoc, paletteView, $"{bodyLabel}/平板");
                        TrySetViewFlatPatternConfiguration(paletteView, bodyFlatCfg, bodyLabel);
                        return paletteView;
                    }

                    DeleteDrawingView(drawingModel, paletteView);
                }
                catch
                {
                    // 调色板无此名称
                }
            }

            TrySelectPartSolidBody(swApp, partModel, bodyLabel, drawingModel);
            drawingModel.Extension.SelectByID2(parentView.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
            View? flat = drawingDoc.CreateFlatPatternViewFromModelView3(
                partPath, string.Empty, x, y, 0, false, false);
            if (flat == null)
            {
                return null;
            }

            TryScopeViewToBody(drawingModel, drawingDoc, flat, bodyLabel);
            TrySetViewFlatPatternConfiguration(flat, bodyFlatCfg, bodyLabel);
            ApplyDrawingViewDisplaySettings(drawingModel, drawingDoc, flat, $"{bodyLabel}/平板");
            return flat;
        }

        public static bool TryScopeViewToBody(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View? view,
            string bodyName)
        {
            if (view == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return false;
            }

            return TryAssignSingleBody(drawingModel, drawingDoc, view, bodyName);
        }

        static void ScopeAllViewsToBody(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string bodyName,
            params View?[] views)
        {
            foreach (View? view in views)
            {
                if (view == null)
                {
                    continue;
                }

                if (view.GetBodiesCount() != 1)
                {
                    TryScopeViewToBody(drawingModel, drawingDoc, view, bodyName);
                }
            }

            drawingModel.EditRebuild3();
        }

        static bool EnsureViewShowsBody(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            string bodyLabel)
        {
            if (TryGetSingleViewBodyName(view, out string shownName)
                && string.Equals(shownName, bodyLabel, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return TryScopeViewToBody(drawingModel, drawingDoc, view, bodyLabel)
                && TryGetSingleViewBodyName(view, out shownName)
                && string.Equals(shownName, bodyLabel, StringComparison.OrdinalIgnoreCase);
        }

        static string GetCurrentSheetName(DrawingDoc drawingDoc)
        {
            try
            {
                return drawingDoc.IGetCurrentSheet()?.GetName()?.Trim() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        static string BuildUniqueSheetName(string bodyLabel, int index, ISet<string> usedNames)
        {
            string baseName = SanitizeSheetName(bodyLabel);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = $"实体{index + 1}";
            }

            string candidate = baseName;
            int suffix = 2;
            while (usedNames.Contains(candidate))
            {
                candidate = $"{baseName}_{suffix++}";
            }

            usedNames.Add(candidate);
            return candidate;
        }

        static string SanitizeSheetName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            char[] invalid = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            string trimmed = raw.Trim();
            foreach (char ch in invalid)
            {
                trimmed = trimmed.Replace(ch, '_');
            }

            return trimmed.Length > 31 ? trimmed.Substring(0, 31) : trimmed;
        }

        static bool TryAddSheetWithFormat(
            DrawingDoc drawingDoc,
            ModelDoc2 drawingModel,
            string newSheetName,
            out string? reason)
        {
            reason = null;
            Sheet? refSheet = drawingDoc.GetCurrentSheet() as Sheet;
            if (refSheet == null)
            {
                reason = "无法读取参考图纸属性。";
                return false;
            }

            double[]? props = refSheet.GetProperties() as double[];
            int paperSize = props != null && props.Length > 0
                ? (int)props[0]
                : (int)swDwgPaperSizes_e.swDwgPaperA4size;
            double scale1 = props != null && props.Length > 2 ? props[2] : 1.0;
            double scale2 = props != null && props.Length > 3 ? props[3] : 1.0;
            double width = props != null && props.Length > 4 ? props[4] : 0.0;
            double height = props != null && props.Length > 5 ? props[5] : 0.0;

            string? sheetFormatPath = asm2bom.ResolveSheetFormatPath(DefaultSheetFormatBaseName);
            if (string.IsNullOrWhiteSpace(sheetFormatPath))
            {
                sheetFormatPath = refSheet.GetTemplateName()?.Trim() ?? string.Empty;
            }

            int templateIn = !string.IsNullOrWhiteSpace(sheetFormatPath)
                ? (int)swDwgTemplates_e.swDwgTemplateCustom
                : props != null && props.Length > 1
                    ? (int)props[1]
                    : (int)swDwgTemplates_e.swDwgTemplateCustom;

            bool ok;
            try
            {
                ok = drawingDoc.NewSheet4(
                    newSheetName,
                    paperSize,
                    templateIn,
                    scale1,
                    scale2,
                    true,
                    sheetFormatPath,
                    width,
                    height,
                    string.Empty,
                    0.5,
                    0.5,
                    0.5,
                    0.5,
                    0,
                    0);
            }
            catch (Exception ex)
            {
                reason = $"NewSheet4({newSheetName}) 异常：{ex.Message}";
                return false;
            }

            if (!ok)
            {
                reason = $"NewSheet4({newSheetName}) 失败。";
                return false;
            }

            drawingDoc.ActivateSheet(newSheetName);
            drawingModel.ForceRebuild3(true);
            Console.WriteLine(
                $"[multi_body_drw] 已新建图纸「{newSheetName}」，格式={sheetFormatPath ?? "(继承)"}");
            return true;
        }

        static void DeleteAllViewsOnCurrentSheet(ModelDoc2 drawingModel, DrawingDoc drawingDoc)
        {
            Sheet? sheet = drawingDoc.GetCurrentSheet() as Sheet;
            if (sheet == null)
            {
                return;
            }

            object[]? views = sheet.GetViews() as object[];
            if (views == null || views.Length <= 1)
            {
                return;
            }

            for (int i = views.Length - 1; i >= 1; i--)
            {
                if (views[i] is View view)
                {
                    DeleteDrawingView(drawingModel, view);
                }
            }
        }

        static void TryDeleteDrawingSheet(ModelDoc2 drawingModel, DrawingDoc drawingDoc, string sheetName)
        {
            try
            {
                drawingDoc.ActivateSheet(sheetName);
                if (drawingModel.Extension.SelectByID2(sheetName, "SHEET", 0, 0, 0, false, 0, null, 0))
                {
                    drawingModel.EditDelete();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[multi_body_drw] 删除图纸「{sheetName}」失败：{ex.Message}");
            }
        }

        static void RollbackMultiBodyAttempt(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string originalSheetName,
            IReadOnlyList<string> addedSheetNames)
        {
            foreach (string sheetName in addedSheetNames)
            {
                try
                {
                    drawingDoc.ActivateSheet(sheetName);
                    DeleteAllViewsOnCurrentSheet(drawingModel, drawingDoc);
                    TryDeleteDrawingSheet(drawingModel, drawingDoc, sheetName);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[multi_body_drw] 回滚删除图纸「{sheetName}」失败：{ex.Message}");
                }
            }

            if (!string.IsNullOrWhiteSpace(originalSheetName))
            {
                try
                {
                    drawingDoc.ActivateSheet(originalSheetName);
                    DeleteAllViewsOnCurrentSheet(drawingModel, drawingDoc);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[multi_body_drw] 回滚清空首张图纸失败：{ex.Message}");
                }
            }

            drawingModel.EditRebuild3();
        }

        static View? TryCreateBodyScopedView(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            ModelDoc2 partModel,
            string partPath,
            string bodyName,
            IReadOnlyList<string> modelViewNames,
            ISet<string> usedPaletteNames,
            string fallbackOrientation,
            double x,
            double y,
            out string? note)
        {
            note = null;

            foreach (string candidate in BuildBodyViewNameCandidates(bodyName, modelViewNames))
            {
                if (usedPaletteNames.Contains(candidate))
                {
                    continue;
                }

                try
                {
                    View? paletteView = drawingDoc.DropDrawingViewFromPalette2(candidate, x, y, 0);
                    if (paletteView == null)
                    {
                        continue;
                    }

                    drawingModel.EditRebuild3();
                    if (TryGetSingleViewBodyName(paletteView, out string shown)
                        && string.Equals(shown, bodyName, StringComparison.OrdinalIgnoreCase))
                    {
                        usedPaletteNames.Add(candidate);
                        note = $"（调色板 {candidate}）";
                        return paletteView;
                    }

                    DeleteDrawingView(drawingModel, paletteView);
                }
                catch
                {
                    // 调色板无此名称，继续
                }
            }

            foreach (string candidate in BuildBodyViewNameCandidates(bodyName, modelViewNames))
            {
                View? modelView = drawingDoc.CreateDrawViewFromModelView3(partPath, candidate, x, y, 0);
                if (modelView == null)
                {
                    continue;
                }

                drawingModel.EditRebuild3();
                if (TryAssignSingleBody(drawingModel, drawingDoc, modelView, bodyName))
                {
                    note = $"（模型视图 {candidate} + Bodies）";
                    return modelView;
                }

                DeleteDrawingView(drawingModel, modelView);
            }

            View? generic = drawingDoc.CreateDrawViewFromModelView3(partPath, fallbackOrientation, x, y, 0);
            if (generic != null && TryAssignSingleBody(drawingModel, drawingDoc, generic, bodyName))
            {
                note = $"（通用方向 {fallbackOrientation} + Bodies）";
                return generic;
            }

            if (generic != null)
            {
                DeleteDrawingView(drawingModel, generic);
            }

            return null;
        }

        static IEnumerable<string> BuildBodyViewNameCandidates(string bodyName, IReadOnlyList<string> modelViewNames)
        {
            foreach (string name in new[] { "*前视", "*Front", "*上视", "*Top", "*右视", "*Right" })
            {
                yield return name;
            }
        }

        static IReadOnlyList<string> EnumPartModelViewNames(ModelDoc2 partModel)
        {
            try
            {
                if (partModel.GetModelViewNames() is object[] raw)
                {
                    return raw
                        .OfType<string>()
                        .Select(n => n.Trim())
                        .Where(n => n.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[multi_body_drw] GetModelViewNames 失败：{ex.Message}");
            }

            return Array.Empty<string>();
        }

        static bool TryGetSingleViewBodyName(View view, out string bodyName)
        {
            bodyName = string.Empty;
            try
            {
                if (view.GetBodiesCount() != 1)
                {
                    return false;
                }

                if (view.Bodies is not object[] arr || arr.Length != 1 || arr[0] is not Body2 body)
                {
                    return false;
                }

                bodyName = GetBodyLabel(body, 0);
                return !string.IsNullOrWhiteSpace(bodyName);
            }
            catch
            {
                return false;
            }
        }

        static string ResolveBestModelViewOrientation(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            string partPath,
            ModelDoc2 partModel,
            Body2 sampleBody,
            double x,
            double y)
        {
            string bodyName = GetBodyLabel(sampleBody, 0);
            var candidateNames = new[] { "*前视", "*Front", "*上视", "*Top", "*右视", "*Right" };

            string? bestName = null;
            double bestArea = -1.0;
            View? probeView = null;

            foreach (string viewName in candidateNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                View? trial = drawingDoc.CreateDrawViewFromModelView3(partPath, viewName, x, y, 0);
                if (trial == null)
                {
                    continue;
                }

                TryAssignSingleBody(drawingModel, drawingDoc, trial, bodyName);
                drawingModel.EditRebuild3();

                double area = GetViewOutlineArea(trial);
                if (area > bestArea)
                {
                    if (probeView != null)
                    {
                        DeleteDrawingView(drawingModel, probeView);
                    }

                    probeView = trial;
                    bestArea = area;
                    bestName = viewName;
                }
                else
                {
                    DeleteDrawingView(drawingModel, trial);
                }
            }

            if (probeView != null)
            {
                DeleteDrawingView(drawingModel, probeView);
            }

            return bestName ?? "*上视";
        }

        static bool TryAssignSingleBody(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            string bodyName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(bodyName))
                {
                    return false;
                }

                ModelDoc2? refModel = view.ReferencedDocument as ModelDoc2;
                if (refModel == null)
                {
                    Console.WriteLine($"[multi_body_drw] {view.Name} 无 ReferencedDocument");
                    return false;
                }

                multi_body_sheet_metal_state.PreparePartForBodyDrawing(refModel, bodyName);

                Body2? refBody = FindSolidBodyByNameInternal(refModel, bodyName);
                if (refBody == null)
                {
                    Console.WriteLine($"[multi_body_drw] 引用零件中未找到实体「{bodyName}」");
                    return false;
                }

                drawingDoc.ActivateView(view.Name);
                drawingModel.ClearSelection2(true);

                int beforeCount = view.GetBodiesCount();
                var wrapper = new DispatchWrapper[] { new DispatchWrapper(refBody) };
                view.Bodies = wrapper;

                drawingModel.EditRebuild3();
                int afterCount = view.GetBodiesCount();

                if (afterCount != 1)
                {
                    Console.WriteLine(
                        $"[multi_body_drw] {view.Name} Bodies {beforeCount}->{afterCount}（期望 1），实体={bodyName}");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[multi_body_drw] view.Bodies 失败（{bodyName}）：{ex.Message}");
                return false;
            }
        }

        public static Body2? FindSolidBodyByName(ModelDoc2 refModel, string bodyName)
        {
            return FindSolidBodyByNameInternal(refModel, bodyName);
        }

        static Body2? FindSolidBodyByNameInternal(ModelDoc2 refModel, string bodyName)
        {
            if (refModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return null;
            }

            string target = bodyName.Trim();
            var part = (PartDoc)refModel;

            foreach (bool visibleOnly in new[] { true, false })
            {
                object[]? raw = part.GetBodies2((int)swBodyType_e.swSolidBody, visibleOnly) as object[];
                if (raw == null)
                {
                    continue;
                }

                for (int i = 0; i < raw.Length; i++)
                {
                    if (raw[i] is Body2 body
                        && string.Equals(GetBodyLabel(body, i), target, StringComparison.OrdinalIgnoreCase))
                    {
                        return body;
                    }
                }
            }

            return null;
        }

        public static string GetBodyLabel(Body2 body, int index)
        {
            string name = body.Name?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }

            try
            {
                if (body.GetFeatures() is object[] features)
                {
                    for (int i = features.Length - 1; i >= 0; i--)
                    {
                        if (features[i] is Feature feature
                            && string.Equals(feature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(feature.Name))
                        {
                            return feature.Name.Trim();
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return $"实体{index + 1}";
        }

        static double GetViewOutlineArea(View view)
        {
            try
            {
                double[]? outline = view.GetOutline() as double[];
                if (outline == null || outline.Length < 4)
                {
                    return 0.0;
                }

                double width = Math.Abs(outline[2] - outline[0]);
                double height = Math.Abs(outline[3] - outline[1]);
                return width * height;
            }
            catch
            {
                return 0.0;
            }
        }

        static void ApplyDrawingViewDisplaySettings(
            ModelDoc2 swModel,
            DrawingDoc drawingDoc,
            View view,
            string logTag)
        {
            try
            {
                drawingDoc.ActivateView(view.Name);
                swModel.ClearSelection2(true);

                int modeBefore = view.GetDisplayMode();
                if (modeBefore != 3)
                {
                    view.SetDisplayMode3(false, (int)swDisplayMode_e.swFACETED_HIDDEN_GREYED, false, true);
                }

                view.ResetSketchVisibility();
                Console.WriteLine(
                    $"[{logTag}] 视图 {view.Name}：DisplayMode {modeBefore}->{view.GetDisplayMode()}，已 ResetSketchVisibility");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{logTag}] 视图 {view.Name} 显示设置失败：{ex.Message}");
            }
        }

        static void DeleteViews(ModelDoc2 drawingModel, IReadOnlyList<View> views)
        {
            foreach (View view in views)
            {
                DeleteDrawingView(drawingModel, view);
            }
        }

        static void DeleteDrawingView(ModelDoc2 swModel, View view)
        {
            try
            {
                if (swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    swModel.EditDelete();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[multi_body_drw] 删除视图[{view.Name}]失败：{ex.Message}");
            }
        }
    }
}
