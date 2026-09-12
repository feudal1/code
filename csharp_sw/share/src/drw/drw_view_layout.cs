using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 工程图多视图布局：读取 <see cref="View.GetOutline"/> 一次，纯数学计算比例与中心点，
    /// 再一次性写回（避免多次 EditRebuild3）。
    /// 超宽时改垂直堆叠；2×2 时 X 干涉双方沿 Y 轴对向错开。
    /// </summary>
    public static class drw_view_layout
    {
        const string ConfigFileName = "drw_view_layout.json";
        const double Mm = 0.001;
        const double Epsilon = 1e-6;

        const double DefaultSheetWidthM = 0.297;
        const double DefaultSheetHeightM = 0.210;

        enum LayoutMode
        {
            Grid2x2,
            ConstrainedGrid,
            /// <summary>newdrw：左列主视图+两展开纵向堆叠，右列平板型式。</summary>
            LeftStackRightFlat,
        }

        enum ViewMoveConstraint
        {
            None,
            LockX,
            LockY,
        }

        sealed class LayoutEntry
        {
            public LayoutEntry(View view, ViewLayoutSlot slot, RectM rect)
            {
                View = view;
                Slot = slot;
                Rect = rect;
            }

            public View View { get; }
            public ViewLayoutSlot Slot { get; }
            public RectM Rect { get; set; }
            public ViewMoveConstraint Constraint { get; set; }
            public LayoutEntry? Anchor { get; set; }
        }

        public enum ViewLayoutSlot
        {
            BottomLeft,
            BottomRight,
            TopLeft,
            TopRight,
        }

        /// <summary>工程图视图插入点（米），可直接传给 CreateDrawViewFromModelView3 / CreateUnfoldedViewAt3。</summary>
        public readonly struct ViewSlotPlacement
        {
            public ViewSlotPlacement(double x, double y)
            {
                X = x;
                Y = y;
            }

            public double X { get; }
            public double Y { get; }
        }

        /// <summary>基于探测视图外框算出的比例与插入点；先 plan 再按坐标创建，避免创建后大挪移。</summary>
        public sealed class ViewCreationPlan
        {
            public double ScaleDenominator { get; set; } = 1.0;
            public bool RequiresScaleChange { get; set; }
            public string ModeDescription { get; set; } = string.Empty;
            public Dictionary<ViewLayoutSlot, ViewSlotPlacement> Placements { get; } =
                new Dictionary<ViewLayoutSlot, ViewSlotPlacement>();
        }

        /// <summary>
        /// 读取已创建的探测视图外框，计算最终插入点与所需比例（不移动视图）。
        /// 若 <see cref="ViewCreationPlan.RequiresScaleChange"/> 为 true，调用方应先
        /// <see cref="TryApplyCreationPlanScale"/> 重建后再调用一次本方法。
        /// </summary>
        public static bool TryBuildCreationPlan(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<(View? view, ViewLayoutSlot slot)> probeViews,
            out ViewCreationPlan plan,
            out string? reason)
        {
            plan = new ViewCreationPlan();
            reason = null;
            if (drawingModel == null || drawingDoc == null || probeViews == null || probeViews.Count == 0)
            {
                reason = "参数无效。";
                return false;
            }

            var items = probeViews
                .Where(e => e.view != null)
                .Select(e => (view: e.view!, slot: e.slot))
                .ToList();
            if (items.Count == 0)
            {
                reason = "无有效探测视图。";
                return false;
            }

            if (!TryRunLayoutPlanning(
                    drawingModel,
                    drawingDoc,
                    items,
                    applyScale: false,
                    out List<LayoutEntry> layoutEntries,
                    out LayoutMode mode,
                    out double targetDenom,
                    out double currentDenom,
                    out RectM usable,
                    out string? planReason))
            {
                reason = planReason;
                return false;
            }

            plan.ScaleDenominator = SnapScaleDenominator(targetDenom);
            plan.RequiresScaleChange = RequiresMeaningfulScaleChange(currentDenom, plan.ScaleDenominator);
            plan.ModeDescription = DescribeMode(mode);

            if (!TryComputeSlotPlacements(layoutEntries, out Dictionary<ViewLayoutSlot, ViewSlotPlacement> placements, out reason))
            {
                return false;
            }

            foreach (var pair in placements)
            {
                plan.Placements[pair.Key] = pair.Value;
            }

            Console.WriteLine(
                $"[drw_layout] 创建计划：{plan.ModeDescription}，比例 {FormatScaleRatioLabel(targetDenom)}"
                + (plan.RequiresScaleChange ? $"（待从 {FormatScaleRatioLabel(currentDenom)} 缩放）" : "")
                + $"，{plan.Placements.Count} 个插入点已就绪。");
            return true;
        }

        /// <summary>
        /// 多实体「每实体一视图」：统一图纸比例，按网格落位（左对齐，避让保留区，不重叠）。
        /// </summary>
        public static bool TryLayoutIndependentViewGrid(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<View> views,
            out string? reason)
        {
            reason = null;
            if (drawingModel == null || drawingDoc == null || views == null || views.Count == 0)
            {
                reason = "参数无效。";
                return false;
            }

            DrwViewLayoutConfig config = LoadConfig();
            if (!TryGetSheetBounds(drawingDoc, config, out SheetBounds sheet))
            {
                reason = "无法读取图纸尺寸。";
                return false;
            }

            double gapM = config.MinGapMm * Mm;
            RectM usable = sheet.Usable;

            if (!TryGetSheetScaleDenominator(drawingDoc, out double currentDenom))
            {
                currentDenom = ScaleDecimalToDenominator(views[0].ScaleDecimal);
            }

            var entries = new List<LayoutEntry>(views.Count);
            foreach (View view in views)
            {
                if (!TryGetViewRect(view, out RectM rect))
                {
                    reason = $"视图 {view.Name} 无法读取外框。";
                    return false;
                }

                entries.Add(new LayoutEntry(view, ViewLayoutSlot.BottomLeft, rect));
            }

            if (!TryPickMaximumFitForIndependentGrid(
                    entries,
                    config,
                    gapM,
                    usable,
                    sheet,
                    currentDenom,
                    drawingDoc,
                    drawingModel,
                    views,
                    out double targetDenom,
                    out reason))
            {
                return false;
            }

            IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, targetDenom);
            if (!TryPlaceIndependentViewGrid(entries, gapM, usable, sheet, config, reserved))
            {
                reason = "多实体网格落位失败。";
                return false;
            }

            if (!ApplyPlannedPositions(entries, drawingModel, out reason))
            {
                return false;
            }

            drawingModel.EditRebuild3();
            Console.WriteLine(
                $"[drw_layout] 多实体独立视图：{views.Count} 个，比例 {FormatScaleRatioLabel(targetDenom)}，已网格落位。");
            return true;
        }

        static bool TryPickMaximumFitForIndependentGrid(
            List<LayoutEntry> layoutEntries,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            double currentDenom,
            DrawingDoc drawingDoc,
            ModelDoc2 drawingModel,
            IReadOnlyList<View> views,
            out double bestDenom,
            out string? reason)
        {
            bestDenom = currentDenom;
            reason = null;

            MeasureIndependentGridEnvelope(layoutEntries, gapM, out double gridW0, out double gridH0);
            IReadOnlyList<RectM> reservedForEstimate = BuildReservedZones(sheet, config, currentDenom);
            double edgeGapM = GetHorizontalEdgeGapM(config);
            double rowBottomMin = GetGridBottomBaseY(usable, reservedForEstimate, usable.XMin + edgeGapM, usable.XMax - edgeGapM, gapM);
            double availH = Math.Max(gapM, usable.YMax - edgeGapM - rowBottomMin);
            double availW = Math.Max(gapM, usable.XMax - usable.XMin - 2 * edgeGapM);
            double estimate = currentDenom * Math.Max(gridW0 / availW, gridH0 / availH);
            estimate = Math.Max(0.2, estimate * 1.02);

            double lo = 0.2;
            double hi = Math.Max(estimate, currentDenom);
            if (!TryTrialIndependentGridLayout(layoutEntries, currentDenom, hi, sheet, config, gapM, usable))
            {
                foreach (double denom in config.ScaleLadderDenominators.OrderBy(d => d).Where(d => d >= hi))
                {
                    if (TryTrialIndependentGridLayout(layoutEntries, currentDenom, denom, sheet, config, gapM, usable))
                    {
                        hi = denom;
                        break;
                    }
                }

                if (!TryTrialIndependentGridLayout(layoutEntries, currentDenom, hi, sheet, config, gapM, usable))
                {
                    reason = "[drw_layout] 多实体网格：所有 scaleLadderDenominators 均无法落位。";
                    return false;
                }
            }

            if (TryTrialIndependentGridLayout(layoutEntries, currentDenom, lo, sheet, config, gapM, usable))
            {
                bestDenom = lo;
                return true;
            }

            bestDenom = hi;
            for (int i = 0; i < 24 && hi - lo > 0.25; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (TryTrialIndependentGridLayout(layoutEntries, currentDenom, mid, sheet, config, gapM, usable))
                {
                    bestDenom = mid;
                    hi = mid;
                }
                else
                {
                    lo = mid;
                }
            }

            bestDenom = SnapScaleDenominator(bestDenom);
            if (!RequiresMeaningfulScaleChange(currentDenom, bestDenom))
            {
                return true;
            }

            if (!ApplySheetScale(drawingDoc, drawingModel, views.ToList(), bestDenom))
            {
                reason = "设置图纸比例失败。";
                return false;
            }

            if (!TryRebuildIndependentEntries(views, layoutEntries, out reason))
            {
                return false;
            }

            Console.WriteLine(
                $"[drw_layout] 多实体比例：{FormatScaleRatioLabel(currentDenom)} → {FormatScaleRatioLabel(bestDenom)}");
            return true;
        }

        static bool TryRebuildIndependentEntries(
            IReadOnlyList<View> views,
            List<LayoutEntry> layoutEntries,
            out string? reason)
        {
            reason = null;
            layoutEntries.Clear();
            foreach (View view in views)
            {
                if (!TryGetViewRect(view, out RectM rect))
                {
                    reason = $"缩放后无法读取视图 {view.Name} 外框。";
                    layoutEntries.Clear();
                    return false;
                }

                layoutEntries.Add(new LayoutEntry(view, ViewLayoutSlot.BottomLeft, rect));
            }

            return true;
        }

        static bool TryTrialIndependentGridLayout(
            IReadOnlyList<LayoutEntry> layoutEntries,
            double currentDenom,
            double trialDenom,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable)
        {
            IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, trialDenom);
            List<LayoutEntry> trial = BuildTrialLayoutEntries(layoutEntries, currentDenom, trialDenom);
            return TryPlaceIndependentViewGrid(trial, gapM, usable, sheet, config, reserved)
                   && ValidateLayoutEntriesNoOverlap(trial, gapM, usable, sheet, reserved, out _);
        }

        static void MeasureIndependentGridEnvelope(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            out double gridW,
            out double gridH)
        {
            int n = entries.Count;
            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n)));
            int rows = (int)Math.Ceiling(n / (double)cols);
            var colWidths = new double[cols];
            var rowHeights = new double[rows];

            for (int i = 0; i < n; i++)
            {
                int col = i % cols;
                int row = i / cols;
                colWidths[col] = Math.Max(colWidths[col], entries[i].Rect.Width);
                rowHeights[row] = Math.Max(rowHeights[row], entries[i].Rect.Height);
            }

            gridW = colWidths.Sum() + gapM * Math.Max(0, cols - 1);
            gridH = rowHeights.Sum() + gapM * Math.Max(0, rows - 1);
        }

        static bool TryPlaceIndependentViewGrid(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved)
        {
            int n = entries.Count;
            if (n == 0)
            {
                return false;
            }

            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n)));
            int rows = (int)Math.Ceiling(n / (double)cols);
            var colWidths = new double[cols];
            var rowHeights = new double[rows];

            for (int i = 0; i < n; i++)
            {
                int col = i % cols;
                int row = i / cols;
                colWidths[col] = Math.Max(colWidths[col], entries[i].Rect.Width);
                rowHeights[row] = Math.Max(rowHeights[row], entries[i].Rect.Height);
            }

            double gridW = colWidths.Sum() + gapM * Math.Max(0, cols - 1);
            double gridH = rowHeights.Sum() + gapM * Math.Max(0, rows - 1);
            double edgeGapM = GetHorizontalEdgeGapM(config);
            double blockLeft = usable.XMin + edgeGapM;
            double gridXMax = blockLeft + gridW;
            double rowBottomMin = GetGridBottomBaseY(usable, reserved, blockLeft, gridXMax, gapM);
            double rowBottomMax = usable.YMax - edgeGapM - gridH;
            double rowBottom = rowBottomMax >= rowBottomMin - Epsilon
                ? rowBottomMin + Math.Max(0, (rowBottomMax - rowBottomMin) * 0.5)
                : rowBottomMin;

            for (int col = 0; col < cols; col++)
            {
                double colLeft = blockLeft;
                for (int c = 0; c < col; c++)
                {
                    colLeft += colWidths[c] + gapM;
                }

                double cursorY = rowBottom;
                for (int row = 0; row < rows; row++)
                {
                    int idx = row * cols + col;
                    if (idx >= n)
                    {
                        break;
                    }

                    LayoutEntry entry = entries[idx];
                    double cx = colLeft + colWidths[col] * 0.5;
                    double cy = cursorY + rowHeights[row] * 0.5;
                    MoveEntryCenterTo(entry, cx, cy);
                    cursorY += rowHeights[row] + gapM;
                }
            }

            _ = sheet;
            return true;
        }

        static bool RequiresMeaningfulScaleChange(double currentDenom, double targetDenom)
        {
            if (Math.Abs(targetDenom - currentDenom) <= Epsilon)
            {
                return false;
            }

            double relative = Math.Abs(targetDenom - currentDenom) / Math.Max(currentDenom, 0.01);
            return relative > 0.008;
        }

        static double SnapScaleDenominator(double denom)
            => Math.Round(denom, 2, MidpointRounding.AwayFromZero);

        /// <summary>将计划中的比例写入图纸属性，并令全部视图 UseSheetScale=true。</summary>
        public static bool TryApplyCreationPlanScale(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<View> views,
            ViewCreationPlan plan,
            View referenceView)
        {
            _ = referenceView;
            if (drawingModel == null || drawingDoc == null || views == null || views.Count == 0)
            {
                return false;
            }

            if (!plan.RequiresScaleChange)
            {
                return true;
            }

            if (!ApplySheetScale(drawingDoc, drawingModel, views, plan.ScaleDenominator))
            {
                return false;
            }

            plan.RequiresScaleChange = false;
            return true;
        }

        /// <summary>新建子视图后调用：当前图纸全部视图跟随图纸比例。</summary>
        public static void TryEnsureViewsUseSheetScale(DrawingDoc drawingDoc, IReadOnlyList<View>? views = null)
        {
            TrySetAllViewsUseSheetScale(drawingDoc, views);
        }

        /// <summary>重建后按实际外框重新排布，并校验/消解包围盒干涉（平板型式可 XY 自由移动）。</summary>
        public static bool TryFinalizeDrawingViewLayout(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<(View? view, ViewLayoutSlot slot)> entries)
        {
            if (drawingModel == null || drawingDoc == null || entries == null || entries.Count == 0)
            {
                return false;
            }

            var items = entries
                .Where(e => e.view != null)
                .Select(e => (view: e.view!, slot: e.slot))
                .ToList();
            if (items.Count == 0)
            {
                return false;
            }

            DrwViewLayoutConfig config = LoadConfig();
            if (!TryGetSheetBounds(drawingDoc, config, out SheetBounds sheet))
            {
                Console.WriteLine("[drw_layout] 最终布局：无法读取图纸尺寸。");
                return false;
            }

            double gapM = config.MinGapMm * Mm;
            RectM usable = sheet.Usable;

            if (!TryBuildLayoutEntries(items, out List<LayoutEntry> layoutEntries, out string? reason))
            {
                Console.WriteLine($"[drw_layout] 最终布局：{reason}");
                return false;
            }

            if (UsesConstrainedGrid2x2Layout(layoutEntries))
            {
                if (!TryGetSheetScaleDenominator(drawingDoc, out double currentDenom))
                {
                    currentDenom = ScaleDecimalToDenominator(items[0].view.ScaleDecimal);
                }

                IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, currentDenom);

                if (ValidateLayoutEntriesNoOverlap(layoutEntries, gapM, usable, sheet, reserved, out _))
                {
                    Console.WriteLine("[drw_layout] 最终布局：创建计划落位已满足约束，跳过二次移动。");
                    return true;
                }

                bool placed = TryApplyFinalSheetMetalLayout(
                    items,
                    layoutEntries,
                    config,
                    gapM,
                    usable,
                    sheet,
                    reserved,
                    silent: false,
                    out reason);

                if (!placed)
                {
                    Console.WriteLine($"[drw_layout] 最终布局失败：{reason}，保留创建计划落位。");
                    TryRebuildLayoutEntries(items, layoutEntries, out _);
                    LogLayoutEntriesDetail("最终布局校验", layoutEntries, usable, config.MinGapMm, null);
                    ValidateLayout(
                        items.Select(i => i.view).ToList(),
                        gapM,
                        usable,
                        reserved,
                        requireUsableContainment: false,
                        out _,
                        out _);
                    return false;
                }

                Console.WriteLine(
                    $"[drw_layout] 最终布局：2×2 约束网格，比例 {FormatScaleRatioLabel(currentDenom)}。");

                if (!ApplyPlannedPositions(layoutEntries, drawingModel, out reason))
                {
                    Console.WriteLine($"[drw_layout] 最终布局写回失败：{reason}");
                    return false;
                }

                drawingModel.EditRebuild3();
                TryBuildLayoutEntries(items, out layoutEntries, out _);
            }
            else
            {
                if (!TryGetSheetScaleDenominator(drawingDoc, out double currentDenom))
                {
                    currentDenom = ScaleDecimalToDenominator(items[0].view.ScaleDecimal);
                }

                IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, currentDenom);
                ClearAllConstraints(layoutEntries);
                TryUniformGridLayout(layoutEntries, gapM, config.MaxGridGapMm, usable, sheet, config, reserved, silent: false);

                if (!ApplyPlannedPositions(layoutEntries, drawingModel, out reason))
                {
                    Console.WriteLine($"[drw_layout] 最终布局写回失败：{reason}");
                    return false;
                }

                drawingModel.EditRebuild3();

                if (!TryBuildLayoutEntries(items, out layoutEntries, out _))
                {
                    return false;
                }

                ClearAllConstraints(layoutEntries);
                TryResolveFlatPatternCollisions(layoutEntries, gapM, usable, reserved);

                if (!ApplyPlannedPositions(layoutEntries, drawingModel, out _))
                {
                    return false;
                }

                drawingModel.EditRebuild3();
                TryBuildLayoutEntries(items, out layoutEntries, out _);
            }

            if (!TryGetSheetScaleDenominator(drawingDoc, out double validateDenom))
            {
                validateDenom = ScaleDecimalToDenominator(items[0].view.ScaleDecimal);
            }

            IReadOnlyList<RectM> validateReserved = BuildReservedZones(sheet, config, validateDenom);
            bool valid = ValidateLayout(
                items.Select(i => i.view).ToList(),
                gapM,
                usable,
                validateReserved,
                requireUsableContainment: false,
                out string? validateReason,
                out bool withinUsable);

            if (!valid)
            {
                Console.WriteLine(
                    $"[drw_layout] 警告：最终布局仍有干涉 — {validateReason ?? SummarizeLayoutConflicts(layoutEntries, gapM, usable, sheet, validateReserved)}");
                return false;
            }

            if (!withinUsable)
            {
                Console.WriteLine("[drw_layout] 警告：部分视图外框略超出可绘区，但已互让无重叠。");
            }
            else
            {
                Console.WriteLine("[drw_layout] 最终布局校验通过：无包围盒干涉。");
            }

            return true;
        }

        [Obsolete("改用 TryEnsureViewsUseSheetScale：比例由图纸属性统一控制。")]
        public static void TrySyncViewScaleToReference(View view, View referenceView)
        {
            _ = referenceView;
            TrySetViewUseSheetScale(view);
        }

        /// <summary>仅移动平板型式，沿 X/Y 尝试错开与其它视图/保留区的包围盒重叠。</summary>
        static void TryResolveFlatPatternCollisions(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            IReadOnlyList<RectM> reserved)
        {
            LayoutEntry? flat = FindSlot(entries, ViewLayoutSlot.TopRight);
            if (flat == null)
            {
                return;
            }

            flat.Constraint = ViewMoveConstraint.None;
            flat.Anchor = null;

            for (int iter = 0; iter < 24; iter++)
            {
                bool moved = false;

                foreach (LayoutEntry other in entries)
                {
                    if (ReferenceEquals(other, flat) || !flat.Rect.Overlaps(other.Rect, gapM))
                    {
                        continue;
                    }

                    if (TryPickFlatShift(flat, other.Rect, gapM, usable, out double dx, out double dy))
                    {
                        flat.Rect = flat.Rect.Offset(dx, dy);
                        moved = true;
                        break;
                    }
                }

                if (!moved)
                {
                    foreach (RectM zone in reserved)
                    {
                        if (!flat.Rect.Overlaps(zone, gapM))
                        {
                            continue;
                        }

                        if (TryPickFlatShiftAgainstRect(flat.Rect, zone, gapM, usable, out double dx, out double dy))
                        {
                            flat.Rect = flat.Rect.Offset(dx, dy);
                            moved = true;
                            break;
                        }
                    }
                }

                if (!moved)
                {
                    break;
                }
            }
        }

        static bool TryPickFlatShift(
            LayoutEntry flat,
            RectM obstacle,
            double gapM,
            RectM usable,
            out double dx,
            out double dy)
        {
            if (TryPickFlatShiftAgainstRect(flat.Rect, obstacle, gapM, usable, out dx, out dy))
            {
                return true;
            }

            dx = dy = 0;
            return false;
        }

        static bool TryPickFlatShiftAgainstRect(
            RectM flatRect,
            RectM obstacle,
            double gapM,
            RectM usable,
            out double dx,
            out double dy)
        {
            dx = dy = 0;
            var candidates = new List<(double dx, double dy, double cost)>();

            void TryCandidate(double shiftX, double shiftY)
            {
                if (Math.Abs(shiftX) < Epsilon && Math.Abs(shiftY) < Epsilon)
                {
                    return;
                }

                RectM candidate = flatRect.Offset(shiftX, shiftY);
                if (!usable.Contains(candidate, Epsilon))
                {
                    return;
                }

                if (candidate.Overlaps(obstacle, gapM))
                {
                    return;
                }

                candidates.Add((shiftX, shiftY, Math.Abs(shiftX) + Math.Abs(shiftY)));
            }

            double shiftRight = obstacle.XMax + gapM - flatRect.XMin;
            double shiftLeft = flatRect.XMax + gapM - obstacle.XMin;
            TryCandidate(shiftRight, 0);
            TryCandidate(-shiftLeft, 0);

            double shiftUp = obstacle.YMax + gapM - flatRect.YMin;
            double shiftDown = flatRect.YMax + gapM - obstacle.YMin;
            TryCandidate(0, shiftUp);
            TryCandidate(0, -shiftDown);

            if (candidates.Count == 0)
            {
                return false;
            }

            (double bestDx, double bestDy, _) = candidates.OrderBy(c => c.cost).First();
            dx = bestDx;
            dy = bestDy;
            return true;
        }

        /// <summary>按计划的图纸插入点设置视图 Position（不重建）。</summary>
        public static bool TrySetViewPlacement(View view, ViewSlotPlacement placement)
        {
            if (view == null)
            {
                return false;
            }

            try
            {
                view.Position = new[] { placement.X, placement.Y };
                return true;
            }
            catch
            {
                return false;
            }
        }

        const double OutsideSheetRightTolM = 0.001;

        /// <summary>
        /// 视图外框是否整体位于图纸右边界之外（newdrw 在图纸右侧外创建的「下料展开」视图）。
        /// 标注、检查与平板型式视图计数应跳过此类视图，避免把图外下料视图误算进图内制造视图。
        /// </summary>
        public static bool IsViewOutsideSheetRight(View? view)
        {
            if (view == null)
            {
                return false;
            }

            try
            {
                if (view.Sheet is not Sheet sheet)
                {
                    return false;
                }

                double[]? props = sheet.GetProperties2() as double[];
                if (props == null || props.Length < 7 || props[5] <= 0)
                {
                    return false;
                }

                double sheetWidth = props[5];
                double[]? outline = view.GetOutline() as double[];
                if (outline == null || outline.Length < 4)
                {
                    return false;
                }

                return outline[0] >= sheetWidth - OutsideSheetRightTolM;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>对若干视图按槽位做 2×2 布局；返回是否成功互让（允许略超出可绘区，但不重叠）。</summary>
        public static bool TryArrangeGridViews(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<(View? view, ViewLayoutSlot slot)> entries)
        {
            if (drawingModel == null || drawingDoc == null || entries == null || entries.Count == 0)
            {
                return false;
            }

            var items = entries
                .Where(e => e.view != null)
                .Select(e => (view: e.view!, slot: e.slot))
                .ToList();
            if (items.Count == 0)
            {
                return false;
            }

            DrwViewLayoutConfig config = LoadConfig();
            if (!TryGetSheetBounds(drawingDoc, config, out SheetBounds sheet))
            {
                Console.WriteLine("[drw_layout] 无法读取图纸尺寸，跳过自动布局。");
                return false;
            }

            double gapM = config.MinGapMm * Mm;
            IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config);

            if (!TryRunLayoutPlanning(
                    drawingModel,
                    drawingDoc,
                    items,
                    applyScale: true,
                    out List<LayoutEntry> layoutEntries,
                    out LayoutMode mode,
                    out _,
                    out _,
                    out _,
                    out string? planReason))
            {
                Console.WriteLine($"[drw_layout] 警告：布局计算失败（{planReason}），回退统一网格最终布局。");
                return TryFinalizeDrawingViewLayout(drawingModel, drawingDoc, entries);
            }

            if (!ApplyPlannedPositions(layoutEntries, drawingModel, out string? applyReason))
            {
                Console.WriteLine($"[drw_layout] 警告：写回视图位置失败（{applyReason}）。");
                return false;
            }

            drawingModel.EditRebuild3();

            bool valid = ValidateLayout(
                items.Select(i => i.view).ToList(),
                gapM,
                sheet.Usable,
                reserved,
                requireUsableContainment: false,
                out string? validateReason,
                out bool withinUsable);

            if (!valid)
            {
                Console.WriteLine($"[drw_layout] 警告：排布后仍冲突（{validateReason}）。");
                return false;
            }

            if (!withinUsable)
            {
                Console.WriteLine("[drw_layout] 警告：部分视图外框略超出可绘区，但已互让无重叠。");
            }
            else
            {
                Console.WriteLine($"[drw_layout] 完成：{DescribeMode(mode)}，{layoutEntries.Count} 视图已就位。");
            }

            return true;
        }

        static bool TryRunLayoutPlanning(
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            bool applyScale,
            out List<LayoutEntry> layoutEntries,
            out LayoutMode mode,
            out double targetDenom,
            out double currentDenom,
            out RectM usable,
            out string? reason)
        {
            layoutEntries = new List<LayoutEntry>();
            mode = LayoutMode.ConstrainedGrid;
            targetDenom = currentDenom = 1.0;
            usable = default;
            reason = null;

            DrwViewLayoutConfig config = LoadConfig();
            if (!TryGetSheetBounds(drawingDoc, config, out SheetBounds sheet))
            {
                reason = "无法读取图纸尺寸。";
                return false;
            }

            usable = sheet.Usable;
            double gapM = config.MinGapMm * Mm;

            if (!TryGetSheetScaleDenominator(drawingDoc, out currentDenom))
            {
                View refView = items[0].view;
                currentDenom = ScaleDecimalToDenominator(refView.ScaleDecimal);
            }

            if (!TryBuildLayoutEntries(items, out layoutEntries, out reason))
            {
                return false;
            }

            mode = ChooseLayoutMode(layoutEntries, gapM, usable);
            Console.WriteLine($"[drw_layout] 当前图纸比例 {FormatScaleRatioLabel(currentDenom)}，开始固定锚点比例试算…");

            if (UsesConstrainedGrid2x2Layout(layoutEntries))
            {
                mode = LayoutMode.ConstrainedGrid;
                if (!TryPickScaleForConstrainedGridLayout(
                        layoutEntries,
                        items,
                        config,
                        gapM,
                        usable,
                        sheet,
                        currentDenom,
                        IsSheetMetalFourViewLayout(layoutEntries),
                        applyScale,
                        drawingDoc,
                        drawingModel,
                        out targetDenom,
                        out reason))
                {
                    return false;
                }
            }
            else if (!TryPickAndApplyFixedAnchorLayout(
                    layoutEntries,
                    items,
                    config,
                    gapM,
                    usable,
                    sheet,
                    currentDenom,
                    applyScale,
                    drawingDoc,
                    drawingModel,
                    out targetDenom,
                    out reason))
            {
                return false;
            }

            if (applyScale && Math.Abs(targetDenom - currentDenom) > Epsilon)
            {
                currentDenom = targetDenom;
            }

            IReadOnlyList<RectM> finalReserved = BuildReservedZones(sheet, config, targetDenom);
            if (!TryPreflightFixedAnchorLayout(
                    layoutEntries,
                    gapM,
                    usable,
                    sheet,
                    finalReserved,
                    config,
                    out string? preflightNote))
            {
                LogLayoutEntriesDetail("预检失败（最终）", layoutEntries, usable, config.MinGapMm, targetDenom);
                reason = preflightNote ?? "固定锚点预检失败。";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(preflightNote))
            {
                Console.WriteLine(preflightNote);
            }

            return true;
        }

        static bool TryPickAndApplyFixedAnchorLayout(
            List<LayoutEntry> layoutEntries,
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            double currentDenom,
            bool applyScale,
            DrawingDoc drawingDoc,
            ModelDoc2 drawingModel,
            out double targetDenom,
            out string? reason)
        {
            targetDenom = currentDenom;
            reason = null;

            var ladder = config.ScaleLadderDenominators.OrderBy(d => d).ToList();
            double? bestDenom = null;
            List<LayoutEntry>? bestTrial = null;

            foreach (double denom in ladder)
            {
                IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, denom);
                List<LayoutEntry> trial = BuildTrialLayoutEntries(layoutEntries, currentDenom, denom);

                if (!TryPlaceEntriesAtFixedAnchors(trial, config, gapM, usable, sheet, reserved, silent: true, out _))
                {
                    continue;
                }

                if (!TryPreflightFixedAnchorLayout(trial, gapM, usable, sheet, reserved, config, out _))
                {
                    Console.WriteLine(
                        $"[drw_layout] 比例试算 {FormatScaleRatioLabel(denom)}：仍冲突"
                        + $"（{SummarizeLayoutConflicts(trial, gapM, usable, sheet, reserved)}）");
                    continue;
                }

                bestDenom = denom;
                bestTrial = trial;
                break;
            }

            if (bestDenom == null || bestTrial == null)
            {
                LogLayoutEntriesDetail("全部比例试算失败", layoutEntries, usable, config.MinGapMm, currentDenom);
                reason = "[drw_layout] 固定锚点预检失败：所有 scaleLadderDenominators 均无法避免重叠/越界。"
                    + " 请增大 scaleLadderDenominators 或调整 reservedZonesMm。";
                return false;
            }

            targetDenom = bestDenom.Value;
            double scale = currentDenom / Math.Max(targetDenom, Epsilon);
            Console.WriteLine(
                $"[drw_layout] 比例试算选中 {FormatScaleRatioLabel(targetDenom)}"
                + $"（自 {FormatScaleRatioLabel(currentDenom)}，缩放×{scale:F3}，取最大可用比例）");

            IReadOnlyList<RectM> appliedReserved = BuildReservedZones(sheet, config, targetDenom);

            if (applyScale && Math.Abs(targetDenom - currentDenom) > Epsilon)
            {
                if (!ApplySheetScale(
                        drawingDoc,
                        drawingModel,
                        items.Select(i => i.view).ToList(),
                        targetDenom))
                {
                    reason = "设置图纸比例失败。";
                    return false;
                }

                if (!TryBuildLayoutEntries(items, out layoutEntries, out reason))
                {
                    reason = $"缩放后无法读取外框：{reason}";
                    return false;
                }

                Console.WriteLine(
                    $"[drw_layout] 图纸比例：{FormatScaleRatioLabel(currentDenom)} → {FormatScaleRatioLabel(targetDenom)}");
            }
            else
            {
                ApplySimulatedScale(layoutEntries, currentDenom, targetDenom);
            }

            if (!TryPlaceEntriesAtFixedAnchors(layoutEntries, config, gapM, usable, sheet, appliedReserved, silent: false, out reason))
            {
                return false;
            }

            return true;
        }

        static List<LayoutEntry> BuildTrialLayoutEntries(
            IReadOnlyList<LayoutEntry> source,
            double currentDenom,
            double targetDenom)
        {
            double scale = currentDenom / Math.Max(targetDenom, Epsilon);
            var trial = source
                .Select(entry => new LayoutEntry(
                    entry.View,
                    entry.Slot,
                    ScaleRectAboutCenter(entry.Rect, scale)))
                .ToList();
            AttachViewConstraints(trial);
            return trial;
        }

        static bool EntryWithinLayoutBounds(
            LayoutEntry entry,
            double gapM,
            RectM usable,
            SheetBounds sheet)
        {
            if (entry.Slot == ViewLayoutSlot.TopRight)
            {
                return FlatPatternWithinSheet(entry, gapM, usable, sheet);
            }

            return usable.Contains(entry.Rect, Epsilon);
        }

        static string SummarizeLayoutConflicts(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved)
        {
            var parts = new List<string>();
            foreach (LayoutEntry entry in entries)
            {
                if (!EntryWithinLayoutBounds(entry, gapM, usable, sheet))
                {
                    parts.Add($"{DescribeSlot(entry.Slot)} 超出可绘区");
                }

                foreach (RectM zone in reserved)
                {
                    if (entry.Rect.Overlaps(zone, gapM))
                    {
                        parts.Add($"{DescribeSlot(entry.Slot)} 与保留区重叠");
                    }
                }
            }

            for (int i = 0; i < entries.Count; i++)
            {
                for (int j = i + 1; j < entries.Count; j++)
                {
                    if (entries[i].Rect.Overlaps(entries[j].Rect, gapM))
                    {
                        parts.Add($"{DescribeSlot(entries[i].Slot)}↔{DescribeSlot(entries[j].Slot)} 间距不足");
                    }
                }
            }

            return parts.Count == 0 ? "未知" : string.Join("；", parts.Distinct());
        }

        static void LogLayoutEntriesDetail(
            string stage,
            IReadOnlyList<LayoutEntry> entries,
            RectM usable,
            double gapMm,
            double? scaleDenom)
        {
            string scalePart = scaleDenom.HasValue ? $"，比例 {FormatScaleRatioLabel(scaleDenom.Value)}" : string.Empty;
            Console.WriteLine($"[drw_layout] --- {stage}{scalePart} ---");
            if (usable.Width > Epsilon && usable.Height > Epsilon)
            {
                Console.WriteLine(
                    $"[drw_layout] 可绘区=({usable.XMin / Mm:F1},{usable.YMin / Mm:F1})"
                    + $"-({usable.XMax / Mm:F1},{usable.YMax / Mm:F1}) mm，最小间距 {gapMm:F0} mm");
            }

            foreach (LayoutEntry entry in entries.OrderBy(e => SlotPriority(e.Slot)))
            {
                string posText = TryGetViewPosition(entry.View, out double px, out double py)
                    ? $"Position=({px / Mm:F1},{py / Mm:F1}) mm，"
                    : string.Empty;

                Console.WriteLine(
                    $"[drw_layout] {DescribeSlot(entry.Slot)} [{entry.View.Name}] {posText}"
                    + $"中心=({entry.Rect.CenterX / Mm:F1},{entry.Rect.CenterY / Mm:F1}) mm，"
                    + $"外框=({entry.Rect.XMin / Mm:F1},{entry.Rect.YMin / Mm:F1})"
                    + $"-({entry.Rect.XMax / Mm:F1},{entry.Rect.YMax / Mm:F1}) mm，"
                    + $"尺寸={entry.Rect.Width / Mm:F1}×{entry.Rect.Height / Mm:F1} mm");
            }
        }

        /// <summary>打印当前图纸中各视图 Position 与外框（毫米），便于排查重叠/越界。</summary>
        public static void LogDrawingViewPositions(
            DrawingDoc drawingDoc,
            IReadOnlyList<(View? view, ViewLayoutSlot slot)> entries,
            string stage)
        {
            if (drawingDoc == null || entries == null || entries.Count == 0)
            {
                return;
            }

            DrwViewLayoutConfig config = LoadConfig();
            RectM usable = default;
            if (TryGetSheetBounds(drawingDoc, config, out SheetBounds sheet))
            {
                usable = sheet.Usable;
            }

            var items = entries
                .Where(e => e.view != null)
                .Select(e => (view: e.view!, slot: e.slot))
                .ToList();
            if (items.Count == 0)
            {
                return;
            }

            if (!TryBuildLayoutEntries(items, out List<LayoutEntry> layoutEntries, out _))
            {
                Console.WriteLine($"[drw_layout] {stage}：无法读取视图外框。");
                return;
            }

            LogLayoutEntriesDetail(stage, layoutEntries, usable, config.MinGapMm, null);
        }

        static bool TryComputeSlotPlacements(
            IReadOnlyList<LayoutEntry> entries,
            out Dictionary<ViewLayoutSlot, ViewSlotPlacement> placements,
            out string? reason)
        {
            reason = null;
            placements = new Dictionary<ViewLayoutSlot, ViewSlotPlacement>();
            foreach (LayoutEntry entry in entries.OrderBy(e => SlotPriority(e.Slot)))
            {
                if (!TryComputeTargetPosition(entry, placements, out double x, out double y))
                {
                    reason = $"视图 {entry.View.Name} 无法换算插入点。";
                    placements.Clear();
                    return false;
                }

                placements[entry.Slot] = new ViewSlotPlacement(x, y);
            }

            return true;
        }

        static bool TryComputeTargetPosition(
            LayoutEntry entry,
            IReadOnlyDictionary<ViewLayoutSlot, ViewSlotPlacement> resolved,
            out double x,
            out double y)
        {
            x = y = 0;
            if (!TryGetViewRect(entry.View, out RectM now)
                || !TryGetViewPosition(entry.View, out double px, out double py))
            {
                return false;
            }

            x = px + entry.Rect.XMin - now.XMin;
            y = py + entry.Rect.YMin - now.YMin;
            return true;
        }

        static string DescribeMode(LayoutMode mode)
            => mode switch
            {
                LayoutMode.LeftStackRightFlat => "左三右平板",
                LayoutMode.ConstrainedGrid => "约束 L 形网格",
                _ => "2×2 网格",
            };

        static bool IsSheetMetalFourViewLayout(IReadOnlyList<LayoutEntry> entries)
            => entries.Count >= 4
               && FindSlot(entries, ViewLayoutSlot.BottomLeft) != null
               && FindSlot(entries, ViewLayoutSlot.BottomRight) != null
               && FindSlot(entries, ViewLayoutSlot.TopLeft) != null
               && FindSlot(entries, ViewLayoutSlot.TopRight) != null;

        /// <summary>四视图钣金，或三视图展开约束（view2↔Y / view3↔X）——均走 2×2 约束网格布局。</summary>
        static bool UsesConstrainedGrid2x2Layout(IReadOnlyList<LayoutEntry> entries)
            => IsSheetMetalFourViewLayout(entries)
               || entries.Any(e => e.Constraint != ViewMoveConstraint.None);

        static void ClearAllConstraints(List<LayoutEntry> entries)
        {
            foreach (LayoutEntry entry in entries)
            {
                entry.Constraint = ViewMoveConstraint.None;
                entry.Anchor = null;
            }
        }

        static bool TryBuildLayoutEntries(
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            out List<LayoutEntry> entries,
            out string? reason)
        {
            reason = null;
            entries = new List<LayoutEntry>(items.Count);
            foreach (var item in items)
            {
                if (!TryGetViewRect(item.view, out RectM rect))
                {
                    reason = $"视图 {item.view.Name} 无法读取外框。";
                    entries.Clear();
                    return false;
                }

                entries.Add(new LayoutEntry(item.view, item.slot, rect));
            }

            AttachViewConstraints(entries);
            return true;
        }

        static void AttachViewConstraints(List<LayoutEntry> entries)
        {
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            LayoutEntry? unfold1 = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? unfold2 = FindSlot(entries, ViewLayoutSlot.TopLeft);

            if (main != null && unfold1 != null)
            {
                AttachConstraint(unfold1, main, main);
            }

            if (main != null && unfold2 != null)
            {
                AttachConstraint(unfold2, main, main);
                unfold2.Constraint = ViewMoveConstraint.LockX;
            }

            // 平板型式（view4）不锁 X/Y，落位后可沿两轴自由避让。
        }

        static LayoutEntry? FindSlot(IReadOnlyList<LayoutEntry> entries, ViewLayoutSlot slot)
            => entries.FirstOrDefault(e => e.Slot == slot);

        static LayoutEntry ResolveAnchorEntry(LayoutEntry child, LayoutEntry fallback, List<LayoutEntry> entries)
        {
            try
            {
                View? baseView = child.View.GetBaseView() as View;
                if (baseView != null)
                {
                    LayoutEntry? linked = entries.FirstOrDefault(e => ReferenceEquals(e.View, baseView));
                    if (linked != null)
                    {
                        return linked;
                    }
                }
            }
            catch
            {
                // ignore
            }

            return fallback;
        }

        static void AttachConstraint(LayoutEntry child, LayoutEntry anchor, LayoutEntry slotFallback)
        {
            child.Anchor = anchor;
            child.Constraint = DetectConstraint(child.View, anchor.View);
            if (child.Constraint == ViewMoveConstraint.None)
            {
                child.Constraint = InferConstraintFromSlot(child.Slot, slotFallback.Slot);
            }
        }

        static ViewMoveConstraint InferConstraintFromSlot(ViewLayoutSlot child, ViewLayoutSlot anchorSlot)
        {
            if (child == ViewLayoutSlot.BottomRight && anchorSlot == ViewLayoutSlot.BottomLeft)
            {
                return ViewMoveConstraint.LockY;
            }

            if (child == ViewLayoutSlot.TopLeft && anchorSlot == ViewLayoutSlot.BottomLeft)
            {
                return ViewMoveConstraint.LockX;
            }

            if (child == ViewLayoutSlot.TopRight)
            {
                return ViewMoveConstraint.LockX;
            }

            return ViewMoveConstraint.None;
        }

        static ViewMoveConstraint DetectConstraint(View view, View anchorView)
        {
            if (!TryGetViewPosition(view, out double vx, out double vy)
                || !TryGetViewPosition(anchorView, out double ax, out double ay))
            {
                return ViewMoveConstraint.None;
            }

            const double tol = 0.002;
            bool sameX = Math.Abs(vx - ax) < tol;
            bool sameY = Math.Abs(vy - ay) < tol;
            if (sameY && !sameX)
            {
                return ViewMoveConstraint.LockY;
            }

            if (sameX && !sameY)
            {
                return ViewMoveConstraint.LockX;
            }

            return ViewMoveConstraint.None;
        }

        static bool TryGetViewPosition(View view, out double x, out double y)
        {
            x = y = 0;
            double[]? pos = view.Position as double[];
            if (pos == null || pos.Length < 2)
            {
                return false;
            }

            x = pos[0];
            y = pos[1];
            return true;
        }

        static LayoutMode ChooseLayoutMode(IReadOnlyList<LayoutEntry> entries, double gapM, RectM usable)
        {
            if (IsSheetMetalFourViewLayout(entries))
            {
                Console.WriteLine("[drw_layout] 四视图钣金件，使用 2×2 约束网格（左上/左下/右下三视图 + 右上平板）。");
                return LayoutMode.ConstrainedGrid;
            }

            if (entries.Any(e => e.Constraint != ViewMoveConstraint.None))
            {
                Console.WriteLine("[drw_layout] 检测到展开视图约束（view2↔Y / view3↔X），使用约束 L 形网格。");
                return LayoutMode.ConstrainedGrid;
            }

            if (!TryMeasureGrid(entries, gapM, out double gridW, out double gridH))
            {
                return LayoutMode.ConstrainedGrid;
            }

            if (gridW > usable.Width + Epsilon || gridH > usable.Height + Epsilon)
            {
                Console.WriteLine(
                    $"[drw_layout] 网格 {gridW / Mm:F0}×{gridH / Mm:F0} mm 超出可绘区 "
                    + $"{usable.Width / Mm:F0}×{usable.Height / Mm:F0} mm，改用约束 L 形网格。");
                return LayoutMode.ConstrainedGrid;
            }

            return LayoutMode.Grid2x2;
        }

        static void ApplySimulatedScale(List<LayoutEntry> entries, double currentDenom, double targetDenom)
        {
            double scale = currentDenom / Math.Max(targetDenom, Epsilon);
            if (Math.Abs(scale - 1.0) <= Epsilon)
            {
                return;
            }

            foreach (LayoutEntry entry in entries)
            {
                entry.Rect = ScaleRectAboutCenter(entry.Rect, scale);
            }
        }

        static RectM ScaleRectAboutCenter(RectM rect, double scale)
        {
            if (Math.Abs(scale - 1.0) <= Epsilon)
            {
                return rect;
            }

            double cx = rect.CenterX;
            double cy = rect.CenterY;
            double halfW = rect.Width * scale * 0.5;
            double halfH = rect.Height * scale * 0.5;
            return new RectM(cx - halfW, cy - halfH, cx + halfW, cy + halfH);
        }

        /// <summary>
        /// newdrw 四视图：2×2 约束网格（主视图左下、展开右下/左上、平板右上）；避让保留区。
        /// </summary>
        static bool TryPlaceEntriesAtFixedAnchors(
            List<LayoutEntry> entries,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            bool silent,
            out string? reason)
        {
            if (UsesConstrainedGrid2x2Layout(entries))
            {
                return TryLayoutConstrainedGrid2x2(entries, gapM, usable, sheet, config, reserved, silent, out reason);
            }

            if (TryApplyGridAnchors(entries, gapM, usable, out reason))
            {
                return ValidateLayoutEntriesNoOverlap(entries, gapM, usable, sheet, reserved, out reason);
            }

            return false;
        }

        static bool TryPickScaleForConstrainedGridLayout(
            List<LayoutEntry> layoutEntries,
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            double currentDenom,
            bool sheetMetalFourView,
            bool applyScale,
            DrawingDoc drawingDoc,
            ModelDoc2 drawingModel,
            out double targetDenom,
            out string? reason)
        {
            targetDenom = currentDenom;
            reason = null;

            if (!TryPickMaximumFitDenominator(
                    layoutEntries,
                    config,
                    gapM,
                    usable,
                    sheet,
                    currentDenom,
                    sheetMetalFourView,
                    out double bestDenom,
                    out bool useLeftStack,
                    out string? pickReason))
            {
                reason = pickReason;
                return false;
            }

            targetDenom = bestDenom;
            double scale = currentDenom / Math.Max(targetDenom, Epsilon);
            Console.WriteLine(
                $"[drw_layout] {(useLeftStack ? "左三右平板" : "2×2 约束网格")}比例试算选中 {FormatScaleRatioLabel(targetDenom)}"
                + $"（自 {FormatScaleRatioLabel(currentDenom)}，缩放×{scale:F3}，取最大可用比例）");

            if (applyScale && Math.Abs(targetDenom - currentDenom) > Epsilon)
            {
                if (!ApplySheetScale(
                        drawingDoc,
                        drawingModel,
                        items.Select(i => i.view).ToList(),
                        targetDenom))
                {
                    reason = "设置图纸比例失败。";
                    return false;
                }

                if (!TryBuildLayoutEntries(items, out layoutEntries, out reason))
                {
                    reason = $"缩放后无法读取外框：{reason}";
                    return false;
                }

                Console.WriteLine(
                    $"[drw_layout] 图纸比例：{FormatScaleRatioLabel(currentDenom)} → {FormatScaleRatioLabel(targetDenom)}");
            }
            else
            {
                ApplySimulatedScale(layoutEntries, currentDenom, targetDenom);
            }

            IReadOnlyList<RectM> appliedReserved = BuildReservedZones(sheet, config, targetDenom);
            bool placed = TryLayoutConstrainedGrid2x2(layoutEntries, gapM, usable, sheet, config, appliedReserved, silent: false, out reason);
            return placed;
        }

        /// <summary>二分搜索最小比例分母（= 最大可用视图比例），四视图钣金仅 2×2（禁止左三右平板，避免 LockY/LockX 子视图重叠）。</summary>
        static bool TryPickMaximumFitDenominator(
            IReadOnlyList<LayoutEntry> layoutEntries,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            double currentDenom,
            bool sheetMetalFourView,
            out double bestDenom,
            out bool useLeftStack,
            out string? reason)
        {
            bestDenom = currentDenom;
            useLeftStack = false;
            reason = null;

            MeasureFourViewGrid2x2(layoutEntries, gapM, out double gridW0, out double gridH0);
            IReadOnlyList<RectM> reservedForEstimate = BuildReservedZones(sheet, config, currentDenom);
            double blockLeft = ComputeCenteredBlockLeft(gridW0, gapM, usable, sheet, config, reservedForEstimate);
            double gridXMax = blockLeft + gridW0;
            double rowBottomMin = GetGridBottomBaseY(usable, reservedForEstimate, blockLeft, gridXMax, gapM);
            double availH = Math.Max(gapM, usable.YMax - gapM - rowBottomMin);
            double availW = Math.Max(gapM, sheet.SheetWidth - 2 * gapM);
            double estimate = currentDenom * Math.Max(gridW0 / availW, gridH0 / availH);
            estimate = Math.Max(0.2, estimate * 1.02);

            double lo = 0.2;
            double hi = Math.Max(estimate, currentDenom);
            if (!TryTrialScaleLayout(layoutEntries, currentDenom, hi, sheet, config, gapM, usable, sheetMetalFourView, out _))
            {
                foreach (double denom in config.ScaleLadderDenominators.OrderBy(d => d).Where(d => d >= hi))
                {
                    if (TryTrialScaleLayout(layoutEntries, currentDenom, denom, sheet, config, gapM, usable, sheetMetalFourView, out _))
                    {
                        hi = denom;
                        break;
                    }
                }

                if (!TryTrialScaleLayout(layoutEntries, currentDenom, hi, sheet, config, gapM, usable, sheetMetalFourView, out _))
                {
                    LogLayoutEntriesDetail("2×2 约束网格全部比例试算失败", layoutEntries, usable, config.MinGapMm, currentDenom);
                    reason = "[drw_layout] 2×2 约束网格布局失败：所有 scaleLadderDenominators 均无法避免重叠/越界。"
                        + " 请增大 scaleLadderDenominators 或调整 reservedZonesMm。";
                    return false;
                }
            }

            if (TryTrialScaleLayout(layoutEntries, currentDenom, lo, sheet, config, gapM, usable, sheetMetalFourView, out bool loLeftStack))
            {
                bestDenom = lo;
                useLeftStack = loLeftStack;
                return true;
            }

            bestDenom = hi;
            useLeftStack = false;
            for (int i = 0; i < 24 && hi - lo > 0.25; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (TryTrialScaleLayout(layoutEntries, currentDenom, mid, sheet, config, gapM, usable, sheetMetalFourView, out bool midLeftStack))
                {
                    bestDenom = mid;
                    useLeftStack = midLeftStack;
                    hi = mid;
                }
                else
                {
                    lo = mid;
                }
            }

            return true;
        }

        static bool TryTrialScaleLayout(
            IReadOnlyList<LayoutEntry> layoutEntries,
            double currentDenom,
            double trialDenom,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            bool sheetMetalFourView,
            out bool useLeftStack)
        {
            useLeftStack = false;
            IReadOnlyList<RectM> reserved = BuildReservedZones(sheet, config, trialDenom);

            List<LayoutEntry> trial2x2 = BuildTrialLayoutEntries(layoutEntries, currentDenom, trialDenom);
            if (TryLayoutConstrainedGrid2x2(trial2x2, gapM, usable, sheet, config, reserved, silent: true, out _)
                && ValidateLayoutEntriesNoOverlap(trial2x2, gapM, usable, sheet, reserved, out _))
            {
                return true;
            }

            if (sheetMetalFourView)
            {
                return false;
            }

            List<LayoutEntry> trialStack = BuildTrialLayoutEntries(layoutEntries, currentDenom, trialDenom);
            if (TryLayoutLeftStackRightFlat(trialStack, gapM, usable, sheet, config, reserved, silent: true, out _)
                && ValidateLayoutEntriesNoOverlap(trialStack, gapM, usable, sheet, reserved, out _))
            {
                useLeftStack = true;
                return true;
            }

            return false;
        }

        static void MeasureFourViewGrid2x2(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            out double gridW,
            out double gridH)
        {
            MeasureFourViewLShapeEnvelope(entries, gapM, out gridW, out gridH);
        }

        /// <summary>L 形三视图 + 右侧平板列：宽=左 L + 平板，高=max(L 高, 平板高)。</summary>
        static void MeasureFourViewLShapeEnvelope(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            out double envelopeW,
            out double envelopeH)
        {
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            LayoutEntry? unfold1 = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? unfold2 = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? flat = FindSlot(entries, ViewLayoutSlot.TopRight);

            double leftColW = Math.Max(main?.Rect.Width ?? 0, unfold2?.Rect.Width ?? 0);
            double lShapeW = leftColW + (unfold1 != null && unfold1.Rect.Width > Epsilon ? gapM + unfold1.Rect.Width : 0);
            double lLeftStackH = (main?.Rect.Height ?? 0)
                + (unfold2 != null && unfold2.Rect.Height > Epsilon ? gapM + unfold2.Rect.Height : 0);
            double lShapeH = Math.Max(lLeftStackH, unfold1?.Rect.Height ?? 0);
            envelopeH = Math.Max(lShapeH, flat?.Rect.Height ?? 0);
            envelopeW = lShapeW + (flat != null && flat.Rect.Width > Epsilon ? gapM + flat.Rect.Width : 0);
        }

        /// <summary>
        /// 三视图 L 形（无平板）：按 drw_view_layout.json slotAnchorsMm 落位，避免小零件居中后左右留白过大。
        /// </summary>
        static bool TryLayoutConstrainedLGridAtSlotAnchors(
            LayoutEntry main,
            LayoutEntry? unfold1,
            LayoutEntry? unfold2,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved,
            bool silent,
            out string? reason)
        {
            reason = null;
            if (!TryGetSlotAnchorCenterM(config, ViewLayoutSlot.BottomLeft, out double mainCx, out double mainCy))
            {
                reason = "主视图锚点未配置。";
                return false;
            }

            MoveEntryCenterTo(main, mainCx, mainCy);

            if (unfold1 != null)
            {
                double cx = main.Rect.XMax + gapM + unfold1.Rect.Width * 0.5;
                if (TryGetSlotAnchorCenterM(config, ViewLayoutSlot.BottomRight, out double anchorCx, out _))
                {
                    cx = anchorCx;
                }

                MoveEntryCenterTo(unfold1, cx, main.Rect.CenterY);
            }

            if (unfold2 != null)
            {
                double cy = main.Rect.YMax + gapM + unfold2.Rect.Height * 0.5;
                if (TryGetSlotAnchorCenterM(config, ViewLayoutSlot.TopLeft, out _, out double anchorCy))
                {
                    cy = anchorCy;
                }

                MoveEntryCenterTo(unfold2, main.Rect.CenterX, cy);
            }

            var entries = new List<LayoutEntry> { main };
            if (unfold1 != null)
            {
                entries.Add(unfold1);
            }

            if (unfold2 != null)
            {
                entries.Add(unfold2);
            }

            if (!ValidateLayoutEntriesNoOverlap(entries, gapM, usable, sheet, reserved, out reason))
            {
                return false;
            }

            if (!silent)
            {
                Console.WriteLine(
                    $"[drw_layout] 约束 L 形网格（锚点落位）：主视图≈({main.Rect.CenterX / Mm:F0},{main.Rect.CenterY / Mm:F0}) mm"
                    + (unfold1 != null
                        ? $"，展开1≈({unfold1.Rect.CenterX / Mm:F0},{unfold1.Rect.CenterY / Mm:F0}) mm"
                        : string.Empty)
                    + (unfold2 != null
                        ? $"，展开2≈({unfold2.Rect.CenterX / Mm:F0},{unfold2.Rect.CenterY / Mm:F0}) mm"
                        : string.Empty)
                    + "。");
            }

            return true;
        }

        /// <summary>
        /// 2×2 约束网格：主视图左下，展开1右下，展开2左上；平板型式占右侧整列（与 L 同高区垂直居中）。
        /// 水平方向按 L+平板总宽居中，避免窄零件左右贴边时在中间留下过大空隙。
        /// </summary>
        static bool TryLayoutConstrainedGrid2x2(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved,
            bool silent,
            out string? reason)
        {
            reason = null;
            ClearAllConstraints(entries);

            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            if (main == null)
            {
                reason = "缺少主视图。";
                return false;
            }

            LayoutEntry? unfold1 = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? unfold2 = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? flat = FindSlot(entries, ViewLayoutSlot.TopRight);

            if (flat == null
                && TryLayoutConstrainedLGridAtSlotAnchors(
                    main,
                    unfold1,
                    unfold2,
                    gapM,
                    usable,
                    sheet,
                    config,
                    reserved,
                    silent,
                    out reason))
            {
                return true;
            }

            double leftColW = Math.Max(main.Rect.Width, unfold2?.Rect.Width ?? 0);
            double lShapeW = leftColW + (unfold1 != null ? gapM + unfold1.Rect.Width : 0);
            double lLeftStackH = main.Rect.Height + (unfold2 != null ? gapM + unfold2.Rect.Height : 0);
            double lShapeH = Math.Max(lLeftStackH, unfold1?.Rect.Height ?? 0);
            double envelopeH = flat != null ? Math.Max(lShapeH, flat.Rect.Height) : lShapeH;
            double flatW = flat?.Rect.Width ?? 0;

            double edgeGapM = GetHorizontalEdgeGapM(config);
            double totalW = flat != null ? lShapeW + gapM + flatW : lShapeW;
            double blockLeft = ComputeCenteredBlockLeft(totalW, edgeGapM, usable, sheet, config, reserved);
            double gridXMin = blockLeft;
            double gridXMax = blockLeft + totalW;
            double rowBottomMin = GetGridBottomBaseY(usable, reserved, gridXMin, gridXMax, gapM);
            double rowBottomMax = usable.YMax - gapM - envelopeH;
            double rowBottom = rowBottomMax >= rowBottomMin - Epsilon
                ? ComputeCenteredRowBottom(envelopeH, gapM, usable, sheet, reserved, gridXMin, gridXMax)
                : rowBottomMin;
            rowBottom = Math.Max(rowBottomMin, Math.Min(rowBottomMax, rowBottom));

            double lOffsetY = (envelopeH - lShapeH) * 0.5;
            double lBottom = rowBottom + lOffsetY;
            double bottomRowH = Math.Max(main.Rect.Height, unfold1?.Rect.Height ?? 0);

            double mainCx = blockLeft + leftColW * 0.5;
            double mainCy = lBottom + bottomRowH * 0.5;
            MoveEntryCenterTo(main, mainCx, mainCy);

            if (unfold2 != null)
            {
                double cy = main.Rect.YMax + gapM + unfold2.Rect.Height * 0.5;
                MoveEntryCenterTo(unfold2, mainCx, cy);
            }

            if (flat != null)
            {
                double flatCx = blockLeft + lShapeW + gapM + flat.Rect.Width * 0.5;
                double flatCy = rowBottom + envelopeH * 0.5;
                double bandBottom = GetColumnStackBottom(
                    usable,
                    reserved,
                    flatCx - flat.Rect.Width * 0.5,
                    flatCx + flat.Rect.Width * 0.5,
                    gapM);
                flatCy = Math.Max(flatCy, bandBottom + flat.Rect.Height * 0.5);
                flatCy = Math.Min(flatCy, usable.YMax - gapM - flat.Rect.Height * 0.5);
                MoveEntryCenterTo(flat, flatCx, flatCy);
                NudgeFlatPatternToFit(flat, entries, gapM, usable, sheet, reserved);
            }

            if (unfold1 != null)
            {
                double cx = blockLeft + leftColW + gapM + unfold1.Rect.Width * 0.5;
                if (flat != null)
                {
                    double cxMax = flat.Rect.XMin - gapM - unfold1.Rect.Width * 0.5;
                    if (cxMax < cx - Epsilon)
                    {
                        reason = "展开1 与平板之间宽度不足（请缩小比例）。";
                        return false;
                    }
                }

                MoveEntryCenterTo(unfold1, cx, mainCy);
            }

            if (!ValidateLayoutEntriesNoOverlap(entries, gapM, usable, sheet, reserved, out reason))
            {
                return false;
            }

            if (!silent)
            {
                string flatPos = flat != null
                    ? $"，平板型式中心≈({flat.Rect.CenterX / Mm:F0},{flat.Rect.CenterY / Mm:F0}) mm"
                    : string.Empty;
                double frameLeftMm = main.Rect.XMin / Mm;
                double frameRightMm = flat != null
                    ? (sheet.SheetWidth - flat.Rect.XMax) / Mm
                    : (sheet.SheetWidth - main.Rect.XMax) / Mm;
                double innerColGapMm = unfold1 != null
                    ? (unfold1.Rect.XMin - main.Rect.XMax) / Mm
                    : gapM / Mm;
                double lShapeRight = unfold1 != null
                    ? unfold1.Rect.XMax
                    : Math.Max(main.Rect.XMax, unfold2?.Rect.XMax ?? main.Rect.XMax);
                double lFlatGapMm = flat != null
                    ? (flat.Rect.XMin - lShapeRight) / Mm
                    : 0;
                double flatRightMm = flat != null ? flat.Rect.XMax / Mm : 0;
                double blockLeftMm = blockLeft / Mm;
                double totalWMm = totalW / Mm;
                Console.WriteLine(
                    $"[drw_layout] 2×2 约束网格（L+右平板，整块居中）：主视图≈({main.Rect.CenterX / Mm:F0},{main.Rect.CenterY / Mm:F0}) mm"
                    + flatPos
                    + $"；图幅宽≈{sheet.SheetWidth / Mm:F0} mm，块左≈{blockLeftMm:F1} mm，总宽≈{totalWMm:F1} mm，"
                    + $"图框左≈{frameLeftMm:F1} mm，L内列≈{innerColGapMm:F1} mm，"
                    + $"L—平板≈{lFlatGapMm:F1} mm，平板右缘≈{flatRightMm:F1} mm，图框右≈{frameRightMm:F1} mm。");
            }

            return true;
        }

        static void NudgeFlatPatternToFit(
            LayoutEntry flat,
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved)
        {
            var others = entries.Where(e => !ReferenceEquals(e, flat)).ToList();
            for (int attempt = 0; attempt < 24; attempt++)
            {
                if (FlatPatternWithinSheet(flat, gapM, usable, sheet)
                    && !OverlapsAnyReserved(flat, reserved, gapM)
                    && !OverlapsAnyEntry(flat, others, gapM))
                {
                    return;
                }

                double cx = flat.Rect.CenterX;
                double cy = flat.Rect.CenterY;
                if (cy > usable.YMin + gapM + flat.Rect.Height * 0.5 + Epsilon)
                {
                    cy -= gapM * 0.5;
                }
                else if (cx > sheet.SheetWidth - gapM - flat.Rect.Width * 0.5 + Epsilon)
                {
                    cx -= gapM;
                }
                else if (cx > usable.XMin + gapM + flat.Rect.Width * 0.5 + Epsilon)
                {
                    cx -= gapM;
                }
                else
                {
                    cy -= gapM * 0.5;
                }

                MoveEntryCenterTo(flat, cx, cy);
            }
        }

        static bool FlatPatternWithinSheet(LayoutEntry flat, double gapM, RectM usable, SheetBounds sheet)
        {
            return flat.Rect.XMin >= gapM - Epsilon
                && flat.Rect.XMax <= sheet.SheetWidth - gapM + Epsilon
                && flat.Rect.YMin >= usable.YMin + gapM - Epsilon
                && flat.Rect.YMax <= usable.YMax - gapM + Epsilon;
        }

        static bool TryLayoutLeftStackRightFlat(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved,
            bool silent,
            out string? reason)
        {
            reason = null;
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            if (main == null)
            {
                reason = "缺少主视图。";
                return false;
            }

            ClearAllConstraints(entries);

            LayoutEntry? unfold1 = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? unfold2 = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? flat = FindSlot(entries, ViewLayoutSlot.TopRight);

            var leftStack = new List<LayoutEntry> { main };
            if (unfold1 != null)
            {
                leftStack.Add(unfold1);
            }

            if (unfold2 != null)
            {
                leftStack.Add(unfold2);
            }

            double maxLeftW = leftStack.Max(e => e.Rect.Width);
            double leftStackH = leftStack.Sum(e => e.Rect.Height) + gapM * Math.Max(0, leftStack.Count - 1);
            double totalW = maxLeftW + (flat != null ? gapM + flat.Rect.Width : 0);
            double leftEdge = ComputeCenteredBlockLeft(totalW, gapM, usable, sheet, config, reserved);
            double columnCx = leftEdge + maxLeftW * 0.5;
            double columnXMax = leftEdge + maxLeftW;
            double stackBottom = ComputeCenteredRowBottom(leftStackH, gapM, usable, sheet, reserved, leftEdge, columnXMax);
            double cursorY = stackBottom;

            foreach (LayoutEntry entry in leftStack)
            {
                double cy = cursorY + entry.Rect.Height * 0.5;
                MoveEntryCenterTo(entry, columnCx, cy);
                cursorY += entry.Rect.Height + gapM;
            }

            if (flat != null)
            {
                PlaceFlatPatternRightColumn(flat, leftStack, maxLeftW, leftEdge, leftStackH, stackBottom, gapM, usable, sheet, reserved, config);
            }

            if (!ValidateLayoutEntriesNoOverlap(entries, gapM, usable, sheet, reserved, out reason))
            {
                return false;
            }

            if (!silent)
            {
                string flatPos = flat != null
                    ? $"，平板型式中心≈({flat.Rect.CenterX / Mm:F0},{flat.Rect.CenterY / Mm:F0}) mm"
                    : string.Empty;
                Console.WriteLine(
                    $"[drw_layout] 左三右平板：左列 {leftStack.Count} 视图自 ({leftEdge / Mm:F0},{stackBottom / Mm:F0}) mm 向上堆叠"
                    + $"，列宽≈{maxLeftW / Mm:F0} mm{flatPos}。");
            }

            return true;
        }

        static double GetColumnStackBottom(
            RectM usable,
            IReadOnlyList<RectM> reserved,
            double columnXMin,
            double columnXMax,
            double gapM)
        {
            double bottom = usable.YMin + gapM;
            foreach (RectM zone in reserved)
            {
                if (zone.XMax + gapM < columnXMin || zone.XMin - gapM > columnXMax)
                {
                    continue;
                }

                bottom = Math.Max(bottom, zone.YMax + gapM);
            }

            return bottom;
        }

        static void PlaceFlatPatternRightColumn(
            LayoutEntry flat,
            IReadOnlyList<LayoutEntry> leftStack,
            double maxLeftW,
            double leftEdge,
            double leftStackH,
            double stackBottom,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            DrwViewLayoutConfig config)
        {
            double leftColRight = leftEdge + maxLeftW;
            double minFlatCx = leftColRight + gapM + flat.Rect.Width * 0.5;
            double maxFlatCx = sheet.SheetWidth - gapM - flat.Rect.Width * 0.5;
            double flatCx = maxFlatCx >= minFlatCx ? maxFlatCx : minFlatCx;

            double bandBottom = GetColumnStackBottom(usable, reserved, flatCx - flat.Rect.Width * 0.5, flatCx + flat.Rect.Width * 0.5, gapM);
            double minFlatCy = bandBottom + flat.Rect.Height * 0.5;
            double maxFlatCy = usable.YMax - gapM - flat.Rect.Height * 0.5;
            double stackCenterY = stackBottom + leftStackH * 0.5;
            double flatCy = Math.Max(minFlatCy, Math.Min(maxFlatCy, stackCenterY));

            MoveEntryCenterTo(flat, flatCx, flatCy);

            for (int attempt = 0; attempt < 24; attempt++)
            {
                if (FlatPatternWithinSheet(flat, gapM, usable, sheet)
                    && !OverlapsAnyReserved(flat, reserved, gapM)
                    && !OverlapsAnyEntry(flat, leftStack, gapM))
                {
                    return;
                }

                if (flatCy > minFlatCy + Epsilon)
                {
                    flatCy -= gapM * 0.5;
                }
                else if (flatCx > minFlatCx + Epsilon)
                {
                    flatCx -= gapM;
                }
                else
                {
                    flatCy -= gapM * 0.5;
                }

                flatCy = Math.Max(minFlatCy, flatCy);
                flatCx = Math.Max(minFlatCx, flatCx);
                MoveEntryCenterTo(flat, flatCx, flatCy);
            }
        }

        static bool ValidateLayoutEntriesNoOverlap(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            out string? reason)
        {
            string conflicts = SummarizeLayoutConflicts(entries, gapM, usable, sheet, reserved);
            if (!string.Equals(conflicts, "未知", StringComparison.Ordinal))
            {
                reason = conflicts;
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// 左列三视图自 usable 左下角向上堆叠；平板型式靠 usable 右上角，冲突时向左下微调。
        /// </summary>
        static void TryCornerClusterLayout(
            List<LayoutEntry> entries,
            double minGapM,
            RectM usable,
            IReadOnlyList<RectM> reserved,
            bool silent)
        {
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            LayoutEntry? unfold1 = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? unfold2 = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? flat = FindSlot(entries, ViewLayoutSlot.TopRight);
            if (main == null)
            {
                return;
            }

            var leftStack = new List<LayoutEntry> { main };
            if (unfold1 != null)
            {
                leftStack.Add(unfold1);
            }

            if (unfold2 != null)
            {
                leftStack.Add(unfold2);
            }

            double leftEdge = usable.XMin + minGapM;
            double stackBottom = usable.YMin + minGapM;
            double cursorY = stackBottom;
            double maxLeftW = leftStack.Max(e => e.Rect.Width);
            // 左列统一中心 X，避免各视图宽度不同导致水平包围盒重叠
            double columnCx = leftEdge + maxLeftW * 0.5;

            foreach (LayoutEntry entry in leftStack)
            {
                double cy = cursorY + entry.Rect.Height * 0.5;
                MoveEntryCenterTo(entry, columnCx, cy);
                cursorY += entry.Rect.Height + minGapM;
            }

            if (flat != null)
            {
                PlaceFlatPatternTopRight(flat, leftStack, minGapM, usable, reserved);
            }

            if (!silent)
            {
                double leftBottomMm = stackBottom / Mm;
                LayoutEntry? flatEntry = flat;
                string flatPos = flatEntry != null
                    ? $"，平板型式右上≈({flatEntry.Rect.XMax / Mm:F0},{flatEntry.Rect.YMax / Mm:F0}) mm"
                    : string.Empty;
                Console.WriteLine(
                    $"[drw_layout] 角点布局：左列 {leftStack.Count} 视图自 ({leftEdge / Mm:F0},{leftBottomMm:F0}) mm 向上堆叠"
                    + $"，列宽≈{maxLeftW / Mm:F0} mm{flatPos}。");
            }
        }

        static void PlaceFlatPatternTopRight(
            LayoutEntry flat,
            IReadOnlyList<LayoutEntry> leftStack,
            double minGapM,
            RectM usable,
            IReadOnlyList<RectM> reserved)
        {
            double cx = usable.XMax - minGapM - flat.Rect.Width * 0.5;
            double cy = usable.YMax - minGapM - flat.Rect.Height * 0.5;
            MoveEntryCenterTo(flat, cx, cy);

            for (int attempt = 0; attempt < 16; attempt++)
            {
                if (usable.Contains(flat.Rect, Epsilon)
                    && !OverlapsAnyReserved(flat, reserved, minGapM)
                    && !OverlapsAnyEntry(flat, leftStack, minGapM))
                {
                    return;
                }

                cy -= flat.Rect.Height * 0.12 + minGapM;
                cx -= minGapM;
                MoveEntryCenterTo(flat, cx, cy);
            }
        }

        static bool OverlapsAnyReserved(LayoutEntry entry, IReadOnlyList<RectM> reserved, double gapM)
        {
            foreach (RectM zone in reserved)
            {
                if (entry.Rect.Overlaps(zone, gapM))
                {
                    return true;
                }
            }

            return false;
        }

        static bool OverlapsAnyEntry(LayoutEntry entry, IReadOnlyList<LayoutEntry> others, double gapM)
        {
            foreach (LayoutEntry other in others)
            {
                if (entry.Rect.Overlaps(other.Rect, gapM))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 2×2 网格（回退路径）：左/右/列间、下/上/行间使用相同间距 G（G 在 minGap～maxGridGap 内，整块居中）。
        /// </summary>
        static void TryUniformGridLayout(
            List<LayoutEntry> entries,
            double minGapM,
            double maxGridGapMm,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved,
            bool silent)
        {
            LayoutEntry? bottomLeft = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            LayoutEntry? bottomRight = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? topLeft = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? topRight = FindSlot(entries, ViewLayoutSlot.TopRight);
            if (bottomLeft == null)
            {
                return;
            }

            double maxGapM = Math.Max(minGapM, maxGridGapMm * Mm);
            double leftColW = Math.Max(bottomLeft.Rect.Width, topLeft?.Rect.Width ?? 0);
            double rightColW = Math.Max(bottomRight?.Rect.Width ?? 0, topRight?.Rect.Width ?? 0);
            double bottomRowH = Math.Max(bottomLeft.Rect.Height, bottomRight?.Rect.Height ?? 0);
            double topRowH = Math.Max(topLeft?.Rect.Height ?? 0, topRight?.Rect.Height ?? 0);

            double gapX = ComputeUniformGap(usable.Width, leftColW + rightColW, minGapM, maxGapM);
            double gapY = ComputeUniformGap(usable.Height, bottomRowH + topRowH, minGapM, maxGapM);

            double gridContentW = leftColW + gapX + rightColW;
            double gridContentH = bottomRowH + gapY + topRowH;
            double blockW = gridContentW + 2 * gapX;
            double blockLeft = ComputeCenteredBlockLeft(blockW, Math.Min(gapX, gapY), usable, sheet, config, reserved);
            blockLeft = Math.Max(usable.XMin + gapX, blockLeft);

            double gridXMin = blockLeft + gapX;
            double gridXMax = gridXMin + gridContentW;
            double rowBottom = ComputeCenteredRowBottom(gridContentH, Math.Min(gapX, gapY), usable, sheet, reserved, gridXMin, gridXMax);

            double leftCx = gridXMin + leftColW * 0.5;
            double rightCx = gridXMin + leftColW + gapX + rightColW * 0.5;
            double bottomCy = rowBottom + bottomRowH * 0.5;
            double topCy = rowBottom + bottomRowH + gapY + topRowH * 0.5;

            MoveEntryCenterTo(bottomLeft, leftCx, bottomCy);
            if (bottomRight != null)
            {
                MoveEntryCenterTo(bottomRight, rightCx, bottomCy);
            }

            if (topLeft != null)
            {
                MoveEntryCenterTo(topLeft, leftCx, topCy);
            }

            if (topRight != null)
            {
                MoveEntryCenterTo(topRight, rightCx, topCy);
            }

            if (topRight != null)
            {
                NudgeFlatPatternToFit(topRight, entries, Math.Min(gapX, gapY), usable, sheet, reserved);
            }

            if (!silent)
            {
                double edgeLeftMm = (leftCx - leftColW * 0.5 - usable.XMin) / Mm;
                double edgeRightMm = (usable.XMax - (rightCx + rightColW * 0.5)) / Mm;
                Console.WriteLine(
                    $"[drw_layout] 统一间距 G≈{gapX / Mm:F1} mm（列/行/边距相同，上限 {maxGridGapMm:F0} mm），"
                    + $"左留白≈{edgeLeftMm:F1} mm，列间≈{gapX / Mm:F1} mm，右留白≈{edgeRightMm:F1} mm。");
            }
        }

        static double ComputeUniformGap(double usableSpan, double contentSpan, double minGapM, double maxGapM)
        {
            if (usableSpan <= contentSpan + Epsilon)
            {
                return minGapM;
            }

            // 三块等宽/等高留白：左(下) + 中 + 右(上)
            double ideal = (usableSpan - contentSpan) / 3.0;
            return Math.Max(minGapM, Math.Min(maxGapM, ideal));
        }

        static void MoveEntryCenterTo(LayoutEntry entry, double targetCx, double targetCy)
        {
            entry.Rect = entry.Rect.Offset(targetCx - entry.Rect.CenterX, targetCy - entry.Rect.CenterY);
        }

        static void AvoidReservedForTopRow(
            List<LayoutEntry> entries,
            double gapM,
            IReadOnlyList<RectM> reserved,
            ref double topCy,
            double leftCx,
            double rightCx,
            LayoutEntry? topLeft,
            LayoutEntry? topRight)
        {
            if (topLeft == null && topRight == null)
            {
                return;
            }

            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (topLeft != null)
                {
                    MoveEntryCenterTo(topLeft, leftCx, topCy);
                }

                if (topRight != null)
                {
                    MoveEntryCenterTo(topRight, rightCx, topCy);
                }

                bool hitReserved = false;
                foreach (LayoutEntry entry in entries)
                {
                    if (entry.Slot != ViewLayoutSlot.TopLeft && entry.Slot != ViewLayoutSlot.TopRight)
                    {
                        continue;
                    }

                    foreach (RectM zone in reserved)
                    {
                        if (entry.Rect.Overlaps(zone, gapM))
                        {
                            hitReserved = true;
                            break;
                        }
                    }

                    if (hitReserved)
                    {
                        break;
                    }
                }

                if (!hitReserved)
                {
                    return;
                }

                double topH = Math.Max(topLeft?.Rect.Height ?? 0, topRight?.Rect.Height ?? 0);
                topCy -= topH * 0.25 + gapM;
            }
        }

        static void ApplyFixedAnchorConstraints(List<LayoutEntry> entries)
        {
            foreach (LayoutEntry entry in entries)
            {
                if (entry.Anchor == null || entry.Constraint == ViewMoveConstraint.None)
                {
                    continue;
                }

                if (entry.Constraint == ViewMoveConstraint.LockY)
                {
                    entry.Rect = entry.Rect.Offset(0, entry.Anchor.Rect.CenterY - entry.Rect.CenterY);
                }
                else if (entry.Constraint == ViewMoveConstraint.LockX)
                {
                    entry.Rect = entry.Rect.Offset(entry.Anchor.Rect.CenterX - entry.Rect.CenterX, 0);
                }
            }
        }

        static bool TryGetSlotAnchorCenterM(
            DrwViewLayoutConfig config,
            ViewLayoutSlot slot,
            out double xM,
            out double yM)
        {
            xM = yM = 0;
            PointMmJson? point = slot switch
            {
                ViewLayoutSlot.BottomLeft => config.SlotAnchorsMm.BottomLeft,
                ViewLayoutSlot.BottomRight => config.SlotAnchorsMm.BottomRight,
                ViewLayoutSlot.TopLeft => config.SlotAnchorsMm.TopLeft,
                ViewLayoutSlot.TopRight => config.SlotAnchorsMm.TopRight,
                _ => null,
            };

            if (point == null)
            {
                return false;
            }

            xM = point.X * Mm;
            yM = point.Y * Mm;
            return true;
        }

        static bool TryPreflightFixedAnchorLayout(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            DrwViewLayoutConfig config,
            out string? note)
        {
            note = null;
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            if (main == null)
            {
                note = "固定锚点预检：缺少主视图。";
                return false;
            }

            if (!TryGetSlotAnchorCenterM(config, ViewLayoutSlot.BottomLeft, out double anchorXm, out double anchorYm))
            {
                note = "固定锚点预检：主视图锚点未配置。";
                return false;
            }

            var conflicts = new List<string>();
            foreach (LayoutEntry entry in entries)
            {
                if (!EntryWithinLayoutBounds(entry, gapM, usable, sheet))
                {
                    conflicts.Add($"{DescribeSlot(entry.Slot)} 超出可绘区");
                }

                foreach (RectM zone in reserved)
                {
                    if (entry.Rect.Overlaps(zone, gapM))
                    {
                        conflicts.Add($"{DescribeSlot(entry.Slot)} 与保留区重叠");
                    }
                }
            }

            for (int i = 0; i < entries.Count; i++)
            {
                for (int j = i + 1; j < entries.Count; j++)
                {
                    if (entries[i].Rect.Overlaps(entries[j].Rect, gapM))
                    {
                        conflicts.Add(
                            $"{DescribeSlot(entries[i].Slot)} 与 {DescribeSlot(entries[j].Slot)} 间距不足");
                    }
                }
            }

            if (conflicts.Count > 0)
            {
                note = "[drw_layout] 固定锚点预检失败："
                    + string.Join("；", conflicts)
                    + "。请增大 scaleLadderDenominators 或调整 slotAnchorsMm。";
                return false;
            }

            note =
                $"[drw_layout] 固定锚点预检通过：主视图中心≈({anchorXm / Mm:F0},{anchorYm / Mm:F0}) mm，"
                + $"外框≈{main.Rect.Width / Mm:F0}×{main.Rect.Height / Mm:F0} mm，{entries.Count} 视图无干涉。";
            return true;
        }

        static string DescribeSlot(ViewLayoutSlot slot)
            => slot switch
            {
                ViewLayoutSlot.BottomLeft => "主视图",
                ViewLayoutSlot.BottomRight => "展开1",
                ViewLayoutSlot.TopLeft => "展开2",
                ViewLayoutSlot.TopRight => "平板型式",
                _ => slot.ToString(),
            };

        static RectM MoveRectToOrigin(RectM rect)
            => rect.Offset(-rect.XMin, -rect.YMin);

        static RectM PlaceRectRightOf(RectM parent, RectM child, double gapM)
            => child.Offset(parent.XMax + gapM - child.XMin, parent.CenterY - child.CenterY);

        static RectM PlaceRectAbove(RectM anchor, RectM child, double gapM)
            => child.Offset(anchor.XMin - child.XMin, anchor.YMax + gapM - child.YMin);

        static RectM UnionRects(IEnumerable<RectM> rects)
        {
            double xMin = double.PositiveInfinity;
            double yMin = double.PositiveInfinity;
            double xMax = double.NegativeInfinity;
            double yMax = double.NegativeInfinity;
            foreach (RectM rect in rects)
            {
                xMin = Math.Min(xMin, rect.XMin);
                yMin = Math.Min(yMin, rect.YMin);
                xMax = Math.Max(xMax, rect.XMax);
                yMax = Math.Max(yMax, rect.YMax);
            }

            return new RectM(xMin, yMin, xMax, yMax);
        }

        static double GetGridBottomBaseY(
            RectM usable,
            IReadOnlyList<RectM> reserved,
            double gridXMin,
            double gridXMax,
            double gapM)
        {
            double bottom = usable.YMin + gapM;
            foreach (RectM zone in reserved)
            {
                if (zone.XMax + gapM < gridXMin || zone.XMin - gapM > gridXMax)
                {
                    continue;
                }

                bottom = Math.Max(bottom, zone.YMax + gapM);
            }

            return bottom;
        }

        static bool TryGetTitleBlockZone(
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved,
            out RectM zone)
        {
            zone = default;
            int reservedIndex = 0;
            foreach (ReservedZoneMmJson cfgZone in config.ReservedZonesMm)
            {
                if (cfgZone.Width <= 0 || cfgZone.Height <= 0)
                {
                    continue;
                }

                if (reservedIndex >= reserved.Count)
                {
                    break;
                }

                RectM rect = reserved[reservedIndex++];
                if (string.Equals(cfgZone.Name, "titleBlock", StringComparison.OrdinalIgnoreCase))
                {
                    zone = rect;
                    return true;
                }
            }

            return false;
        }

        static double GetTitleBlockWidthM(DrwViewLayoutConfig config, IReadOnlyList<RectM> reserved)
        {
            if (TryGetTitleBlockZone(config, reserved, out RectM zone))
            {
                return zone.Width;
            }

            ReservedZoneMmJson? cfg = config.ReservedZonesMm.FirstOrDefault(z =>
                string.Equals(z.Name, "titleBlock", StringComparison.OrdinalIgnoreCase));
            return cfg != null && cfg.Width > 0 ? cfg.Width * Mm : 0;
        }

        static double GetHorizontalEdgeGapM(DrwViewLayoutConfig config)
        {
            double edgeMm = config.HorizontalEdgeGapMm > 0
                ? config.HorizontalEdgeGapMm
                : config.MinGapMm;
            return edgeMm * Mm;
        }

        /// <summary>
        /// 水平居中：在可绘区 X 跨度内居中（标题块仅通过保留区影响 Y，不压缩水平居中域）。
        /// </summary>
        static double ComputeCenteredBlockLeft(
            double contentWidth,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            DrwViewLayoutConfig config,
            IReadOnlyList<RectM> reserved)
        {
            _ = sheet;
            _ = reserved;
            _ = config;

            double layoutXMin = usable.XMin + gapM;
            double layoutXMax = usable.XMax - gapM;
            double layoutSpan = Math.Max(gapM, layoutXMax - layoutXMin);
            double blockLeft = layoutXMin + (layoutSpan - contentWidth) * 0.5;

            blockLeft = Math.Max(layoutXMin, blockLeft);
            if (blockLeft + contentWidth > layoutXMax)
            {
                blockLeft = Math.Max(layoutXMin, layoutXMax - contentWidth);
            }

            return blockLeft;
        }

        /// <summary>
        /// 垂直居中：全图框 Y 可用跨度（保留区之上）内居中，底边不低于与内容列相交的保留区。
        /// </summary>
        static double ComputeCenteredRowBottom(
            double contentHeight,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            double gridXMin,
            double gridXMax)
        {
            _ = sheet;
            double rowBottomMin = GetGridBottomBaseY(usable, reserved, gridXMin, gridXMax, gapM);
            double rowTopMax = usable.YMax - gapM - contentHeight;
            if (rowTopMax <= rowBottomMin + Epsilon)
            {
                return rowBottomMin;
            }

            return rowBottomMin + (rowTopMax - rowBottomMin) * 0.5;
        }

        /// <summary>创建计划已落定比例后，仅按实际外框重新居中排布（不再二次改比例）。</summary>
        static bool TryApplyFinalSheetMetalLayout(
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            List<LayoutEntry> layoutEntries,
            DrwViewLayoutConfig config,
            double gapM,
            RectM usable,
            SheetBounds sheet,
            IReadOnlyList<RectM> reserved,
            bool silent,
            out string? reason)
        {
            reason = null;
            if (TryLayoutConstrainedGrid2x2(layoutEntries, gapM, usable, sheet, config, reserved, silent, out reason))
            {
                return true;
            }

            // 约束网格失败时恢复当前实际外框，不回退统一网格（子视图投影会被拉乱导致重叠/出框）
            TryRebuildLayoutEntries(items, layoutEntries, out _);
            reason ??= "2×2 约束网格最终布局失败。";
            return false;
        }

        static bool TryRebuildLayoutEntries(
            IReadOnlyList<(View view, ViewLayoutSlot slot)> items,
            List<LayoutEntry> layoutEntries,
            out string? reason)
        {
            if (!TryBuildLayoutEntries(items, out List<LayoutEntry> rebuilt, out reason))
            {
                return false;
            }

            layoutEntries.Clear();
            layoutEntries.AddRange(rebuilt);
            return true;
        }

        static bool ApplyPlannedPositions(
            IReadOnlyList<LayoutEntry> entries,
            ModelDoc2? drawingModel,
            out string? reason)
        {
            reason = null;
            var order = entries
                .OrderBy(e => SlotPriority(e.Slot))
                .ToList();

            foreach (LayoutEntry entry in order)
            {
                if (!TryApplyEntryPlannedRect(entry))
                {
                    reason = $"视图 {entry.View.Name} 移动失败。";
                    return false;
                }

                if (drawingModel == null)
                {
                    continue;
                }

                // 投影子视图在父视图落位后须重建，否则 Position 写回会被 SW 约束拉偏（Y 反到图外）。
                bool rebuildAfter =
                    entry.Slot == ViewLayoutSlot.BottomLeft
                    || entry.Constraint != ViewMoveConstraint.None;
                if (rebuildAfter)
                {
                    drawingModel.EditRebuild3();
                    if (TryGetViewRect(entry.View, out RectM actual))
                    {
                        entry.Rect = actual;
                    }
                }
            }

            return true;
        }

        static bool TryApplyEntryPlannedRect(LayoutEntry entry)
        {
            if (!TryGetViewRect(entry.View, out RectM now)
                || !TryGetViewPosition(entry.View, out double px, out double py))
            {
                return false;
            }

            double nx = px + entry.Rect.CenterX - now.CenterX;
            double ny = py + entry.Rect.CenterY - now.CenterY;
            entry.View.Position = new[] { nx, ny };
            if (TryGetViewRect(entry.View, out RectM applied))
            {
                entry.Rect = applied;
            }

            return true;
        }

        static bool TryApplyGridAnchors(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            out string? reason)
        {
            reason = null;
            var slotSizes = new Dictionary<ViewLayoutSlot, (double w, double h)>();
            foreach (LayoutEntry entry in entries)
            {
                if (!slotSizes.TryGetValue(entry.Slot, out var size))
                {
                    slotSizes[entry.Slot] = (entry.Rect.Width, entry.Rect.Height);
                    continue;
                }

                slotSizes[entry.Slot] = (
                    Math.Max(size.w, entry.Rect.Width),
                    Math.Max(size.h, entry.Rect.Height));
            }

            if (!TryGetColumnRowSizes(slotSizes, out double colLeftW, out double colRightW, out double rowBottomH, out double rowTopH))
            {
                reason = "槽位不足以构成 2×2 网格。";
                return false;
            }

            double gridW = colLeftW + gapM + colRightW;
            double gridH = rowBottomH + gapM + rowTopH;
            double startX = usable.XMin + (usable.Width - gridW) * 0.5;
            double startY = usable.YMin + (usable.Height - gridH) * 0.5;

            foreach (LayoutEntry entry in entries)
            {
                if (!TryGetSlotCenter(
                        entry.Slot,
                        startX,
                        startY,
                        colLeftW,
                        colRightW,
                        rowBottomH,
                        rowTopH,
                        gapM,
                        out double targetCx,
                        out double targetCy))
                {
                    reason = $"未知槽位 {entry.Slot}。";
                    return false;
                }

                entry.Rect = entry.Rect.Offset(targetCx - entry.Rect.CenterX, targetCy - entry.Rect.CenterY);
            }

            return true;
        }

        /// <summary>成对消解：X 干涉时双方沿 Y 对向错开；Y 干涉时双方沿 X 对向错开。</summary>
        static void ResolvePairwiseCollisions(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            IReadOnlyList<RectM> reserved)
        {
            for (int iter = 0; iter < 32; iter++)
            {
                bool moved = false;
                for (int i = 0; i < entries.Count; i++)
                {
                    for (int j = i + 1; j < entries.Count; j++)
                    {
                        if (TrySeparatePairBilateral(entries[i], entries[j], gapM, usable))
                        {
                            moved = true;
                        }
                    }

                    foreach (RectM zone in reserved)
                    {
                        if (!entries[i].Rect.Overlaps(zone, gapM))
                        {
                            continue;
                        }

                        if (TrySeparateSingleFromObstacle(entries[i], zone, gapM, usable, out double dx, out double dy))
                        {
                            entries[i].Rect = entries[i].Rect.Offset(dx, dy);
                            moved = true;
                        }
                    }
                }

                if (!moved)
                {
                    break;
                }
            }
        }

        static void AvoidReservedZones(
            List<LayoutEntry> entries,
            double gapM,
            RectM usable,
            IReadOnlyList<RectM> reserved)
        {
            foreach (LayoutEntry entry in entries)
            {
                foreach (RectM zone in reserved)
                {
                    if (!entry.Rect.Overlaps(zone, gapM))
                    {
                        continue;
                    }

                    if (TrySeparateSingleFromObstacle(entry, zone, gapM, usable, out double dx, out double dy))
                    {
                        entry.Rect = entry.Rect.Offset(dx, dy);
                    }
                }
            }
        }

        static bool TrySeparatePairBilateral(
            LayoutEntry a,
            LayoutEntry b,
            double gapM,
            RectM usable)
        {
            if (!a.Rect.Overlaps(b.Rect, gapM))
            {
                return false;
            }

            a.Rect.GetOverlapAmount(b.Rect, out double xOverlap, out double yOverlap);
            if (xOverlap + Epsilon >= yOverlap)
            {
                return ApplyBilateralAxisShift(a, b, gapM, usable, vertical: true);
            }

            return ApplyBilateralAxisShift(a, b, gapM, usable, vertical: false);
        }

        static bool ApplyBilateralAxisShift(
            LayoutEntry a,
            LayoutEntry b,
            double gapM,
            RectM usable,
            bool vertical)
        {
            RectM ra = a.Rect;
            RectM rb = b.Rect;
            if (vertical)
            {
                double shiftUp = rb.YMax + gapM - ra.YMin;
                double shiftDown = rb.YMin - gapM - ra.YMax;
                if (!TryPickBilateralShift(ra, rb, shiftUp, shiftDown, usable, vertical: true, out double halfA, out double halfB))
                {
                    return false;
                }

                a.Rect = ra.Offset(0, halfA);
                b.Rect = rb.Offset(0, halfB);
                return true;
            }

            double shiftRight = rb.XMax + gapM - ra.XMin;
            double shiftLeft = rb.XMin - gapM - ra.XMax;
            if (!TryPickBilateralShift(ra, rb, shiftRight, shiftLeft, usable, vertical: false, out double halfAx, out double halfBx))
            {
                return false;
            }

            a.Rect = ra.Offset(halfAx, 0);
            b.Rect = rb.Offset(halfBx, 0);
            return true;
        }

        static bool TryPickBilateralShift(
            RectM a,
            RectM b,
            double primaryShift,
            double reverseShift,
            RectM usable,
            bool vertical,
            out double halfForA,
            out double halfForB)
        {
            halfForA = halfForB = 0;
            OrderPrimaryReverse(primaryShift, reverseShift, out double primary, out double reverse);

            if (TryBuildBilateralHalves(a, b, primary, vertical, out halfForA, out halfForB)
                && FitsBilateral(a, b, halfForA, halfForB, vertical, usable))
            {
                return true;
            }

            if (Math.Abs(reverse) > Epsilon
                && TryBuildBilateralHalves(a, b, reverse, vertical, out halfForA, out halfForB))
            {
                return true;
            }

            if (Math.Abs(primary) > Epsilon && TryBuildBilateralHalves(a, b, primary, vertical, out halfForA, out halfForB))
            {
                return true;
            }

            return false;
        }

        static bool TryBuildBilateralHalves(
            RectM a,
            RectM b,
            double totalShift,
            bool vertical,
            out double halfForA,
            out double halfForB)
        {
            halfForA = halfForB = 0;
            if (Math.Abs(totalShift) <= Epsilon)
            {
                return false;
            }

            double half = totalShift * 0.5;
            if (vertical)
            {
                if (a.CenterY <= b.CenterY)
                {
                    halfForA = -half;
                    halfForB = half;
                }
                else
                {
                    halfForA = half;
                    halfForB = -half;
                }
            }
            else if (a.CenterX <= b.CenterX)
            {
                halfForA = -half;
                halfForB = half;
            }
            else
            {
                halfForA = half;
                halfForB = -half;
            }

            return true;
        }

        static bool FitsBilateral(
            RectM a,
            RectM b,
            double halfForA,
            double halfForB,
            bool vertical,
            RectM usable)
        {
            RectM na = vertical ? a.Offset(0, halfForA) : a.Offset(halfForA, 0);
            RectM nb = vertical ? b.Offset(0, halfForB) : b.Offset(halfForB, 0);
            return usable.Contains(na, Epsilon) && usable.Contains(nb, Epsilon);
        }

        static bool TrySeparateSingleFromObstacle(
            LayoutEntry moving,
            RectM obstacle,
            double gapM,
            RectM usable,
            out double dx,
            out double dy)
        {
            dx = dy = 0;
            if (!moving.Rect.Overlaps(obstacle, gapM))
            {
                return false;
            }

            moving.Rect.GetOverlapAmount(obstacle, out double xOverlap, out double yOverlap);
            if (xOverlap + Epsilon >= yOverlap)
            {
                return TryPickAxisShift(moving.Rect, obstacle, gapM, usable, vertical: true, out dx, out dy);
            }

            return TryPickAxisShift(moving.Rect, obstacle, gapM, usable, vertical: false, out dx, out dy);
        }

        static bool TryPickAxisShift(
            RectM moving,
            RectM fixedRect,
            double gapM,
            RectM usable,
            bool vertical,
            out double dx,
            out double dy)
        {
            dx = dy = 0;
            if (vertical)
            {
                double shiftUp = fixedRect.YMax + gapM - moving.YMin;
                double shiftDown = fixedRect.YMin - gapM - moving.YMax;
                OrderPrimaryReverse(shiftUp, shiftDown, out double primary, out double reverse);
                return TryPickSignedShift(
                    moving,
                    usable,
                    primary,
                    reverse,
                    applyShift: (rect, shift) => rect.Offset(0, shift),
                    out dx,
                    out dy);
            }

            double shiftRight = fixedRect.XMax + gapM - moving.XMin;
            double shiftLeft = fixedRect.XMin - gapM - moving.XMax;
            OrderPrimaryReverse(shiftRight, shiftLeft, out double primaryX, out double reverseX);
            return TryPickSignedShift(
                moving,
                usable,
                primaryX,
                reverseX,
                applyShift: (rect, shift) => rect.Offset(shift, 0),
                out dx,
                out dy);
        }

        static void OrderPrimaryReverse(double a, double b, out double primary, out double reverse)
        {
            if (Math.Abs(a) <= Math.Abs(b))
            {
                primary = a;
                reverse = b;
                return;
            }

            primary = b;
            reverse = a;
        }

        static bool TryPickSignedShift(
            RectM moving,
            RectM usable,
            double primaryShift,
            double reverseShift,
            Func<RectM, double, RectM> applyShift,
            out double dx,
            out double dy)
        {
            dx = dy = 0;
            bool primaryValid = Math.Abs(primaryShift) > Epsilon;
            bool reverseValid = Math.Abs(reverseShift) > Epsilon;
            if (!primaryValid && !reverseValid)
            {
                return false;
            }

            if (primaryValid)
            {
                RectM primaryRect = applyShift(moving, primaryShift);
                if (usable.Contains(primaryRect, Epsilon))
                {
                    (dx, dy) = ShiftToDelta(moving, primaryRect);
                    return true;
                }

                if (reverseValid)
                {
                    RectM reverseRect = applyShift(moving, reverseShift);
                    (dx, dy) = ShiftToDelta(moving, reverseRect);
                    return true;
                }

                (dx, dy) = ShiftToDelta(moving, primaryRect);
                return true;
            }

            if (reverseValid)
            {
                RectM reverseRect = applyShift(moving, reverseShift);
                (dx, dy) = ShiftToDelta(moving, reverseRect);
                return true;
            }

            return false;
        }

        static (double dx, double dy) ShiftToDelta(RectM before, RectM after)
            => (after.CenterX - before.CenterX, after.CenterY - before.CenterY);

        static bool TryMeasureLayoutSize(
            IReadOnlyList<LayoutEntry> entries,
            LayoutMode mode,
            double gapM,
            out double width,
            out double height)
        {
            width = height = 0;
            if (entries.Count == 0)
            {
                return false;
            }

            if (mode == LayoutMode.ConstrainedGrid)
            {
                if (!TryMeasureConstrainedGrid(entries, gapM, out width, out height))
                {
                    return false;
                }

                return true;
            }

            return TryMeasureGrid(entries, gapM, out width, out height);
        }

        static bool TryMeasureConstrainedGrid(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            out double width,
            out double height)
        {
            width = height = 0;
            LayoutEntry? main = FindSlot(entries, ViewLayoutSlot.BottomLeft);
            if (main == null)
            {
                return false;
            }

            LayoutEntry? right = FindSlot(entries, ViewLayoutSlot.BottomRight);
            LayoutEntry? top = FindSlot(entries, ViewLayoutSlot.TopLeft);
            LayoutEntry? topRight = FindSlot(entries, ViewLayoutSlot.TopRight);

            double rowW = main.Rect.Width + (right != null ? gapM + right.Rect.Width : 0);
            double rowH = Math.Max(main.Rect.Height, right?.Rect.Height ?? 0);
            double leftColH = main.Rect.Height + (top != null ? gapM + top.Rect.Height : 0);
            double rightColH = (right?.Rect.Height ?? 0)
                + (topRight != null ? gapM + topRight.Rect.Height : 0);

            width = rowW;
            height = Math.Max(leftColH, rightColH);
            if (top != null)
            {
                width = Math.Max(width, top.Rect.Width);
            }

            if (topRight != null)
            {
                width = Math.Max(width, (right?.Rect.XMin ?? main.Rect.XMin) - main.Rect.XMin + topRight.Rect.Width);
            }

            return width > Epsilon && height > Epsilon;
        }

        static bool TryMeasureGrid(
            IReadOnlyList<LayoutEntry> entries,
            double gapM,
            out double gridW,
            out double gridH)
        {
            gridW = gridH = 0;
            var slotSizes = new Dictionary<ViewLayoutSlot, (double w, double h)>();
            foreach (LayoutEntry entry in entries)
            {
                if (!slotSizes.TryGetValue(entry.Slot, out var size))
                {
                    slotSizes[entry.Slot] = (entry.Rect.Width, entry.Rect.Height);
                    continue;
                }

                slotSizes[entry.Slot] = (
                    Math.Max(size.w, entry.Rect.Width),
                    Math.Max(size.h, entry.Rect.Height));
            }

            if (!TryGetColumnRowSizes(slotSizes, out double colLeftW, out double colRightW, out double rowBottomH, out double rowTopH))
            {
                return false;
            }

            gridW = colLeftW + gapM + colRightW;
            gridH = rowBottomH + gapM + rowTopH;
            return true;
        }

        static bool ValidateLayout(
            IReadOnlyList<View> views,
            double gapM,
            RectM usable,
            IReadOnlyList<RectM> reserved,
            bool requireUsableContainment,
            out string? reason,
            out bool withinUsable)
        {
            reason = null;
            withinUsable = true;
            var rects = new List<RectM>();
            foreach (View view in views)
            {
                if (!TryGetViewRect(view, out RectM rect))
                {
                    reason = $"视图 {view.Name} 外框无效。";
                    return false;
                }

                if (!usable.Contains(rect, Epsilon))
                {
                    withinUsable = false;
                    if (requireUsableContainment)
                    {
                        reason = $"视图 {view.Name} 超出可绘区。";
                        return false;
                    }
                }

                foreach (RectM zone in reserved)
                {
                    if (rect.Overlaps(zone, gapM))
                    {
                        reason = $"视图 {view.Name} 与保留区重叠。";
                        return false;
                    }
                }

                rects.Add(rect);
            }

            for (int i = 0; i < rects.Count; i++)
            {
                for (int j = i + 1; j < rects.Count; j++)
                {
                    if (rects[i].Overlaps(rects[j], gapM))
                    {
                        reason = $"视图 {views[i].Name} 与 {views[j].Name} 重叠。";
                        return false;
                    }
                }
            }

            return true;
        }

        static bool TryGetColumnRowSizes(
            Dictionary<ViewLayoutSlot, (double w, double h)> slotSizes,
            out double colLeftW,
            out double colRightW,
            out double rowBottomH,
            out double rowTopH)
        {
            colLeftW = colRightW = rowBottomH = rowTopH = 0;
            bool hasLeftCol = slotSizes.ContainsKey(ViewLayoutSlot.BottomLeft)
                || slotSizes.ContainsKey(ViewLayoutSlot.TopLeft);
            bool hasRightCol = slotSizes.ContainsKey(ViewLayoutSlot.BottomRight)
                || slotSizes.ContainsKey(ViewLayoutSlot.TopRight);
            bool hasBottomRow = slotSizes.ContainsKey(ViewLayoutSlot.BottomLeft)
                || slotSizes.ContainsKey(ViewLayoutSlot.BottomRight);
            bool hasTopRow = slotSizes.ContainsKey(ViewLayoutSlot.TopLeft)
                || slotSizes.ContainsKey(ViewLayoutSlot.TopRight);

            if (!hasLeftCol && !hasRightCol)
            {
                return false;
            }

            if (slotSizes.TryGetValue(ViewLayoutSlot.BottomLeft, out var bl))
            {
                colLeftW = Math.Max(colLeftW, bl.w);
                rowBottomH = Math.Max(rowBottomH, bl.h);
            }

            if (slotSizes.TryGetValue(ViewLayoutSlot.TopLeft, out var tl))
            {
                colLeftW = Math.Max(colLeftW, tl.w);
                rowTopH = Math.Max(rowTopH, tl.h);
            }

            if (slotSizes.TryGetValue(ViewLayoutSlot.BottomRight, out var br))
            {
                colRightW = Math.Max(colRightW, br.w);
                rowBottomH = Math.Max(rowBottomH, br.h);
            }

            if (slotSizes.TryGetValue(ViewLayoutSlot.TopRight, out var tr))
            {
                colRightW = Math.Max(colRightW, tr.w);
                rowTopH = Math.Max(rowTopH, tr.h);
            }

            if (!hasBottomRow)
            {
                rowBottomH = 0;
            }

            if (!hasTopRow)
            {
                rowTopH = 0;
            }

            if (!hasLeftCol)
            {
                colLeftW = 0;
            }

            if (!hasRightCol)
            {
                colRightW = 0;
            }

            return hasLeftCol || hasRightCol;
        }

        static bool TryGetSlotCenter(
            ViewLayoutSlot slot,
            double startX,
            double startY,
            double colLeftW,
            double colRightW,
            double rowBottomH,
            double rowTopH,
            double gapM,
            out double cx,
            out double cy)
        {
            cx = cy = 0;
            switch (slot)
            {
                case ViewLayoutSlot.BottomLeft:
                    cx = startX + colLeftW * 0.5;
                    cy = startY + rowBottomH * 0.5;
                    return true;
                case ViewLayoutSlot.BottomRight:
                    cx = startX + colLeftW + gapM + colRightW * 0.5;
                    cy = startY + rowBottomH * 0.5;
                    return true;
                case ViewLayoutSlot.TopLeft:
                    cx = startX + colLeftW * 0.5;
                    cy = startY + rowBottomH + gapM + rowTopH * 0.5;
                    return true;
                case ViewLayoutSlot.TopRight:
                    cx = startX + colLeftW + gapM + colRightW * 0.5;
                    cy = startY + rowBottomH + gapM + rowTopH * 0.5;
                    return true;
                default:
                    return false;
            }
        }

        static int SlotPriority(ViewLayoutSlot slot)
            => slot switch
            {
                ViewLayoutSlot.BottomLeft => 0,
                ViewLayoutSlot.BottomRight => 1,
                ViewLayoutSlot.TopLeft => 2,
                ViewLayoutSlot.TopRight => 3,
                _ => 99,
            };

        static bool ApplySheetScale(
            DrawingDoc drawingDoc,
            ModelDoc2 drawingModel,
            IReadOnlyList<View> views,
            double denominator)
        {
            if (!TrySetSheetScaleDenominator(drawingDoc, denominator, out string? reason))
            {
                Console.WriteLine($"[drw_layout] 设置图纸比例失败：{reason}");
                return false;
            }

            TrySetAllViewsUseSheetScale(drawingDoc, views);
            drawingModel.EditRebuild3();
            return true;
        }

        static bool TrySetSheetScaleDenominator(DrawingDoc drawingDoc, double denominator, out string? reason)
        {
            reason = null;
            try
            {
                Sheet? sheet = drawingDoc.GetCurrentSheet() as Sheet;
                if (sheet == null)
                {
                    reason = "无法获取当前图纸。";
                    return false;
                }

                double[]? props = sheet.GetProperties2() as double[];
                if (props == null || props.Length < 7)
                {
                    reason = "无法读取图纸属性。";
                    return false;
                }

                DenominatorToSheetScaleRatio(denominator, out double scale1, out double scale2);
                sheet.SetProperties2(
                    (int)props[0],
                    (int)props[1],
                    scale1,
                    scale2,
                    Math.Abs(props[4]) > Epsilon,
                    props[5],
                    props[6],
                    true);

                Console.WriteLine(
                    $"[drw_layout] 图纸比例 → {FormatScaleRatioLabel(denominator)}"
                    + $"（Scale1={scale1:G4}, Scale2={scale2:G4}）");
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        static bool TryGetSheetScaleDenominator(DrawingDoc drawingDoc, out double denominator)
        {
            denominator = 1.0;
            try
            {
                Sheet? sheet = drawingDoc.GetCurrentSheet() as Sheet;
                if (sheet == null)
                {
                    return false;
                }

                double[]? props = sheet.GetProperties2() as double[];
                if (props == null || props.Length < 4)
                {
                    return false;
                }

                double scale1 = props[2];
                double scale2 = props[3];
                if (scale1 <= 0 || scale2 <= 0)
                {
                    return false;
                }

                denominator = scale2 / scale1;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static void DenominatorToSheetScaleRatio(double denominator, out double scale1, out double scale2)
        {
            if (denominator <= 0 || Math.Abs(denominator - 1.0) < Epsilon)
            {
                scale1 = 1.0;
                scale2 = 1.0;
                return;
            }

            if (denominator >= 1.0)
            {
                scale1 = 1.0;
                scale2 = denominator;
                return;
            }

            scale1 = 1.0 / denominator;
            scale2 = 1.0;
        }

        static void TrySetAllViewsUseSheetScale(DrawingDoc drawingDoc, IReadOnlyList<View>? views)
        {
            var seen = new HashSet<View>();
            try
            {
                if (drawingDoc.GetCurrentSheet() is Sheet sheet
                    && sheet.GetViews() is object[] viewObjs)
                {
                    foreach (object obj in viewObjs)
                    {
                        if (obj is View view)
                        {
                            TrySetViewUseSheetScale(view);
                            seen.Add(view);
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            if (views == null)
            {
                return;
            }

            foreach (View view in views)
            {
                if (view != null && seen.Add(view))
                {
                    TrySetViewUseSheetScale(view);
                }
            }
        }

        static void TrySetViewUseSheetScale(View view)
        {
            try
            {
                view.UseSheetScale = 1;
            }
            catch
            {
                // ignore
            }
        }

        static double ScaleDecimalToDenominator(double scaleDecimal)
        {
            if (scaleDecimal <= 0)
            {
                return 1.0;
            }

            if (Math.Abs(scaleDecimal - 1.0) < Epsilon)
            {
                return 1.0;
            }

            return 1.0 / scaleDecimal;
        }

        /// <summary>比例阶梯分母 → 可读标签（0.5→2:1，2→1:2）。</summary>
        public static string FormatScaleRatioLabel(double denom)
        {
            if (denom <= 0)
            {
                return "?";
            }

            if (Math.Abs(denom - 1.0) < Epsilon)
            {
                return "1:1";
            }

            if (denom < 1.0)
            {
                return $"{(1.0 / denom):G0}:1";
            }

            return $"1:{denom:G0}";
        }

        static bool TryMoveViewCenter(View view, double targetCx, double targetCy)
        {
            if (!TryGetViewRect(view, out RectM rect))
            {
                return false;
            }

            double dx = targetCx - rect.CenterX;
            double dy = targetCy - rect.CenterY;
            if (Math.Abs(dx) < Epsilon && Math.Abs(dy) < Epsilon)
            {
                return true;
            }

            double[]? pos = view.Position as double[];
            if (pos == null || pos.Length < 2)
            {
                return false;
            }

            view.Position = new[] { pos[0] + dx, pos[1] + dy };
            return true;
        }

        static bool TryGetViewRect(View view, out RectM rect)
        {
            rect = default;
            try
            {
                double[]? outline = view.GetOutline() as double[];
                if (outline == null || outline.Length < 4)
                {
                    return false;
                }

                rect = RectM.FromOutline(outline);
                return rect.Width > Epsilon && rect.Height > Epsilon;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetSheetBounds(DrawingDoc drawingDoc, DrwViewLayoutConfig config, out SheetBounds bounds)
        {
            bounds = default;
            try
            {
                Sheet? sheet = drawingDoc.GetCurrentSheet() as Sheet;
                if (sheet == null)
                {
                    return false;
                }

                double[]? props = sheet.GetProperties2() as double[];
                double sheetW = DefaultSheetWidthM;
                double sheetH = DefaultSheetHeightM;
                if (props != null && props.Length >= 7 && props[5] > 0 && props[6] > 0)
                {
                    sheetW = props[5];
                    sheetH = props[6];
                }

                var margin = config.UsableMarginMm;
                double left = margin.Left * Mm;
                double right = margin.Right * Mm;
                double top = margin.Top * Mm;
                double bottom = margin.Bottom * Mm;

                var usable = new RectM(
                    left,
                    bottom,
                    sheetW - right,
                    sheetH - top);

                bounds = new SheetBounds(sheetW, sheetH, usable);
                return usable.Width > 0 && usable.Height > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[drw_layout] 读取图纸属性失败：{ex.Message}");
                return false;
            }
        }

        static IReadOnlyList<RectM> BuildReservedZones(SheetBounds sheet, DrwViewLayoutConfig config, double scaleDenom = 1.0)
        {
            var zones = new List<RectM>();
            foreach (ReservedZoneMmJson zone in config.ReservedZonesMm)
            {
                if (zone.Width <= 0 || zone.Height <= 0)
                {
                    continue;
                }

                double widthMm = zone.Width;
                double heightMm = zone.Height;
                if (string.Equals(zone.Name, "titleBlock", StringComparison.OrdinalIgnoreCase))
                {
                    // 小零件（比例分母小、视图大）→ 表格框预留略大；大零件缩放多 → 预留略小
                    if (scaleDenom >= 15.0)
                    {
                        widthMm *= 0.88;
                        heightMm *= 0.88;
                    }
                    else if (scaleDenom <= 5.0)
                    {
                        widthMm *= 1.1;
                        heightMm *= 1.12;
                    }
                }

                double xMin = zone.Left * Mm;
                double yMin = zone.Bottom * Mm;
                double xMax = xMin + widthMm * Mm;
                double yMax = yMin + heightMm * Mm;
                zones.Add(new RectM(xMin, yMin, xMax, yMax));
            }

            return zones;
        }

        static DrwViewLayoutConfig LoadConfig()
        {
            var config = CreateDefaultConfig();

            try
            {
                string? path = asm2bom.ResolvePluginOutputFilePath(ConfigFileName);
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return config;
                }

                string json = File.ReadAllText(path);
                DrwViewLayoutConfig? parsed = JsonConvert.DeserializeObject<DrwViewLayoutConfig>(json);
                if (parsed != null)
                {
                    parsed.Normalize();
                    config = parsed;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[drw_layout] 加载 {ConfigFileName} 失败：{ex.Message}，使用内置默认。");
            }

            return config;
        }

        static DrwViewLayoutConfig CreateDefaultConfig()
        {
            var config = new DrwViewLayoutConfig
            {
                ScaleLadderDenominators = new[] { 0.2, 0.5, 1.0, 2.0, 5.0, 8.0, 10.0, 12.0, 15.0, 18.0, 20.0, 25.0, 30.0, 40.0, 50.0, 75.0, 100.0 },
                MinGapMm = 15,
                HorizontalEdgeGapMm = 15,
                MaxGridGapMm = 30,
                UsableMarginMm = new MarginMmJson
                {
                    Left = 15,
                    Right = 25,
                    Top = 28,
                    Bottom = 20,
                },
                ReservedZonesMm = new[]
                {
                    new ReservedZoneMmJson
                    {
                        Name = "processFlowNote",
                        Left = 12,
                        Bottom = 18,
                        Width = 140,
                        Height = 32,
                    },
                    new ReservedZoneMmJson
                    {
                        Name = "titleBlock",
                        Left = 160,
                        Bottom = 5,
                        Width = 132,
                        Height = 54,
                    },
                },
            };
            config.Normalize();
            return config;
        }

        readonly struct RectM
        {
            public double XMin { get; }
            public double YMin { get; }
            public double XMax { get; }
            public double YMax { get; }

            public RectM(double xMin, double yMin, double xMax, double yMax)
            {
                XMin = Math.Min(xMin, xMax);
                YMin = Math.Min(yMin, yMax);
                XMax = Math.Max(xMin, xMax);
                YMax = Math.Max(yMin, yMax);
            }

            public double Width => XMax - XMin;
            public double Height => YMax - YMin;
            public double CenterX => (XMin + XMax) * 0.5;
            public double CenterY => (YMin + YMax) * 0.5;

            public static RectM FromOutline(double[] outline)
                => new(outline[0], outline[1], outline[2], outline[3]);

            public bool Contains(RectM inner, double tol)
                => inner.XMin >= XMin - tol
                   && inner.YMin >= YMin - tol
                   && inner.XMax <= XMax + tol
                   && inner.YMax <= YMax + tol;

            /// <summary>两矩形在各自膨胀 gap 后是否仍相交（恰好相距 gap 视为不重叠）。</summary>
            public bool Overlaps(RectM other, double gap)
                => !(XMax + gap <= other.XMin + Epsilon
                     || other.XMax + gap <= XMin + Epsilon
                     || YMax + gap <= other.YMin + Epsilon
                     || other.YMax + gap <= YMin + Epsilon);

            public void GetOverlapAmount(RectM other, out double xOverlap, out double yOverlap)
            {
                xOverlap = Math.Max(0, Math.Min(XMax, other.XMax) - Math.Max(XMin, other.XMin));
                yOverlap = Math.Max(0, Math.Min(YMax, other.YMax) - Math.Max(YMin, other.YMin));
            }

            public RectM Offset(double dx, double dy)
                => new(XMin + dx, YMin + dy, XMax + dx, YMax + dy);
        }

        readonly struct SheetBounds
        {
            public SheetBounds(double sheetWidth, double sheetHeight, RectM usable)
            {
                SheetWidth = sheetWidth;
                SheetHeight = sheetHeight;
                Usable = usable;
            }

            public double SheetWidth { get; }
            public double SheetHeight { get; }
            public RectM Usable { get; }
        }

        sealed class DrwViewLayoutConfig
        {
            [JsonProperty("scaleLadderDenominators")]
            public double[] ScaleLadderDenominators { get; set; } = { 0.2, 0.5, 1, 2, 5, 8, 10, 12, 15, 18, 20, 25, 30, 40, 50, 75, 100 };

            [JsonProperty("minGapMm")]
            public double MinGapMm { get; set; } = 12;

            /// <summary>可绘区左右边距（mm），小于 minGapMm；视图间距仍用 minGapMm。</summary>
            [JsonProperty("horizontalEdgeGapMm")]
            public double HorizontalEdgeGapMm { get; set; } = 11;

            [JsonProperty("maxGridGapMm")]
            public double MaxGridGapMm { get; set; } = 22;

            [JsonProperty("usableMarginMm")]
            public MarginMmJson UsableMarginMm { get; set; } = new();

            [JsonProperty("reservedZonesMm")]
            public ReservedZoneMmJson[] ReservedZonesMm { get; set; } = Array.Empty<ReservedZoneMmJson>();

            [JsonProperty("slotAnchorsMm")]
            public SlotAnchorsMmJson SlotAnchorsMm { get; set; } = new();

            public void Normalize()
            {
                ScaleLadderDenominators = ScaleLadderDenominators?
                    .Where(d => d > 0)
                    .Distinct()
                    .OrderBy(d => d)
                    .ToArray() ?? new[] { 0.2, 0.5, 1.0, 2.0, 5.0, 8.0, 10.0, 12.0, 15.0, 18.0, 20.0, 25.0, 30.0, 40.0, 50.0, 75.0, 100.0 };
                if (ScaleLadderDenominators.Length == 0)
                {
                    ScaleLadderDenominators = new[] { 0.2, 0.5, 1.0, 2.0, 5.0, 8.0, 10.0, 12.0, 15.0, 18.0, 20.0, 25.0, 30.0, 40.0, 50.0, 75.0, 100.0 };
                }

                if (MinGapMm < 0)
                {
                    MinGapMm = 12;
                }

                // 左右边距与视图间距统一，始终跟随 minGapMm
                HorizontalEdgeGapMm = MinGapMm;

                if (MaxGridGapMm < MinGapMm)
                {
                    MaxGridGapMm = Math.Max(MinGapMm, 22);
                }

                UsableMarginMm ??= new MarginMmJson();
                SlotAnchorsMm ??= new SlotAnchorsMmJson();
                SlotAnchorsMm.Normalize();
                ReservedZonesMm ??= Array.Empty<ReservedZoneMmJson>();
            }
        }

        sealed class SlotAnchorsMmJson
        {
            [JsonProperty("bottomLeft")] public PointMmJson BottomLeft { get; set; } = new() { X = 70, Y = 50 };
            [JsonProperty("bottomRight")] public PointMmJson BottomRight { get; set; } = new() { X = 175, Y = 50 };
            [JsonProperty("topLeft")] public PointMmJson TopLeft { get; set; } = new() { X = 70, Y = 110 };
            [JsonProperty("topRight")] public PointMmJson TopRight { get; set; } = new() { X = 175, Y = 110 };

            public void Normalize()
            {
                BottomLeft ??= new PointMmJson { X = 70, Y = 50 };
                BottomRight ??= new PointMmJson { X = 175, Y = 50 };
                TopLeft ??= new PointMmJson { X = 70, Y = 110 };
                TopRight ??= new PointMmJson { X = 175, Y = 110 };
            }
        }

        sealed class PointMmJson
        {
            [JsonProperty("x")] public double X { get; set; }
            [JsonProperty("y")] public double Y { get; set; }
        }

        sealed class MarginMmJson
        {
            [JsonProperty("left")] public double Left { get; set; } = 15;
            [JsonProperty("right")] public double Right { get; set; } = 25;
            [JsonProperty("top")] public double Top { get; set; } = 28;
            [JsonProperty("bottom")] public double Bottom { get; set; } = 20;
        }

        sealed class ReservedZoneMmJson
        {
            [JsonProperty("name")] public string? Name { get; set; }
            [JsonProperty("left")] public double Left { get; set; }
            [JsonProperty("bottom")] public double Bottom { get; set; }
            [JsonProperty("width")] public double Width { get; set; }
            [JsonProperty("height")] public double Height { get; set; }
        }
    }
}
