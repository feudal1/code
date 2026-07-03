using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        static void ExitDrawingSketchIfActive(ModelDoc2 swModel)
        {
            try
            {
                BendDimExitSketchEditPreservingSelection(swModel, null, 0, out _);
                try
                {
                    swModel.ClearSelection2(true);
                }
                catch
                {
                    // ignored
                }
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// 退出草图编辑态但不主动 ClearSelection；工程图视图 InsertSketch(false) 后 ActiveSketch 仍可能非空，不代表仍在编辑。
        /// </summary>
        static bool BendDimExitSketchEditPreservingSelection(
            ModelDoc2 swModel,
            View? view,
            int minSelectedCount,
            out string failReason)
        {
            failReason = "";
            try
            {
                swModel.SketchManager.AddToDB = false;
            }
            catch
            {
                // ignored
            }

            if (view != null)
                BendDimActivateDrawingView(swModel, view);

            int selBefore = 0;
            try
            {
                selBefore = ((SelectionMgr)swModel.SelectionManager).GetSelectedObjectCount2(-1);
            }
            catch
            {
                // ignored
            }

            for (int i = 0; i < 8; i++)
            {
                try
                {
                    if (swModel.SketchManager.ActiveSketch == null)
                        break;
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    break;
                }
            }

            if (minSelectedCount <= 0)
                return true;

            int selAfter = 0;
            try
            {
                selAfter = ((SelectionMgr)swModel.SelectionManager).GetSelectedObjectCount2(-1);
            }
            catch
            {
                // ignored
            }

            if (selAfter < minSelectedCount && selBefore >= minSelectedCount)
            {
                failReason = $"退出草图后选择丢失({selAfter}<{minSelectedCount})";
                return false;
            }

            return true;
        }

        /// <summary>视图已有草图时用 AddToDB 建点/线，避免无谓 InsertSketch(true) 残留编辑态。</summary>
        static bool BendDimEnsureViewSketchReady(
            ModelDoc2 swModel,
            View view,
            out Sketch? vSketch,
            out bool enteredEdit,
            out string failReason)
        {
            vSketch = null;
            enteredEdit = false;
            failReason = "";
            if (string.IsNullOrEmpty(view.Name) ||
                !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
            {
                failReason = "无法选中工程图视图以插入草图";
                return false;
            }

            vSketch = view.GetSketch() as Sketch;
            if (vSketch != null)
                return true;

            swModel.SketchManager.InsertSketch(true);
            enteredEdit = true;
            vSketch = view.GetSketch() as Sketch;
            if (vSketch == null)
            {
                failReason = "无法创建或取得视图草图";
                return false;
            }

            return true;
        }

        static void BendDimFinishViewSketchEntityCreate(ModelDoc2 swModel, View view, bool enteredEdit)
        {
            try
            {
                swModel.SketchManager.AddToDB = false;
            }
            catch
            {
                // ignored
            }

            if (enteredEdit)
            {
                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }
            }
            else
            {
                BendDimExitSketchEditPreservingSelection(swModel, view, 0, out _);
            }
        }

        static void BendDimActivateDrawingView(ModelDoc2 swModel, View view)
        {
            try
            {
                if (view == null || string.IsNullOrEmpty(view.Name))
                    return;
                if (swModel is DrawingDoc drawingDoc)
                    drawingDoc.ActivateView(view.Name);
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>AddDimension2 前须已退出草图编辑；工程图 ActiveSketch 非空不等于仍在编辑态。</summary>
        static bool EnsureExitedSketchForAddDimension(
            ModelDoc2 swModel,
            out string failReason,
            View? view = null,
            int minSelectedCount = 0)
        {
            failReason = "";
            BendDimExitSketchEditPreservingSelection(swModel, view, minSelectedCount, out failReason);
            return string.IsNullOrEmpty(failReason);
        }

        static List<SketchPoint> CollectSketchPointsFromSketch(Sketch sketch)
        {
            var list = new List<SketchPoint>();
            if (sketch == null) return list;
            try
            {
                object? raw = null;
                try
                {
                    raw = sketch.GetSketchPoints();
                }
                catch
                {
                    // ignored
                }

                if (raw == null)
                {
                    try
                    {
                        raw = sketch.GetSketchPoints2();
                    }
                    catch
                    {
                        // ignored — 当前互操作无带参数的 GetSketchPoints2 重载
                    }
                }

                if (raw is object[] arr)
                {
                    foreach (var o in arr)
                    {
                        if (o == null) continue;
                        if (o is SketchPoint sp)
                        {
                            list.Add(sp);
                            continue;
                        }

                        try
                        {
                            list.Add((SketchPoint)o);
                        }
                        catch
                        {
                            // ignored — 部分 SW 版本返回非 SketchPoint 的 dispatch
                        }
                    }
                }
                else if (raw is SketchPoint single)
                {
                    list.Add(single);
                }
            }
            catch
            {
                // ignored
            }

            return list;
        }

        static SketchPoint? TryCoerceCreatePointResultToSketchPoint(object? createPointReturn)
        {
            if (createPointReturn == null) return null;
            if (createPointReturn is SketchPoint sp) return sp;
            try
            {
                return (SketchPoint)createPointReturn;
            }
            catch
            {
                return null;
            }
        }
        static SketchPoint? ResolveCreatedSketchPointWhileSketchActive(
            Sketch? activeSketch,
            HashSet<string> fingerprintsBefore,
            double[] sketchLocalUsedAtCreate,
            object? createPointReturn,
            SketchPoint? exclude,
            double sketchSpaceTolM)
        {
            var fromApi = TryCoerceCreatePointResultToSketchPoint(createPointReturn);
            if (fromApi != null)
                return fromApi;

            if (activeSketch == null)
                return null;

            var picked = PickSketchPointNearestCreatedLocal(
                activeSketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: true);
            if (picked != null)
                return picked;

            return PickSketchPointNearestCreatedLocal(
                activeSketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: false);
        }

        static string SketchPointFingerprint(SketchPoint sp)
        {
            return $"{Math.Round(sp.X, 9)}|{Math.Round(sp.Y, 9)}|{Math.Round(sp.Z, 9)}";
        }

        static HashSet<string> GetSketchPointFingerprints(Sketch? sketch)
        {
            var hs = new HashSet<string>();
            if (sketch == null) return hs;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                try
                {
                    hs.Add(SketchPointFingerprint(sp));
                }
                catch
                {
                    // ignored
                }
            }

            return hs;
        }
        static bool TrySketchLocalToModelPoint(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            double[] sketchLocal3,
            out double[]? model3)
        {
            model3 = null;
            try
            {
                var math = swApp.IGetMathUtility();
                var mp = (MathPoint)math.CreatePoint(sketchLocal3);
                var skInv = ((MathTransform)sketch.ModelToSketchTransform).Inverse();
                mp = (MathPoint)mp.MultiplyTransform(skInv);
                var viewInv = ((MathTransform)view.ModelToViewTransform).Inverse();
                mp = (MathPoint)mp.MultiplyTransform(viewInv);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3) return false;
                model3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }
        static SketchPoint? PickSketchPointForModelTarget(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double modelMatchTolM,
            bool newPointsOnly)
        {
            SketchPoint? best = null;
            double bestErr = double.MaxValue;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                if (exclude != null && ReferenceEquals(sp, exclude)) continue;
                try
                {
                    string fp = SketchPointFingerprint(sp);
                    if (newPointsOnly && fingerprintsBeforeCreate.Contains(fp))
                        continue;

                    if (!TrySketchLocalToModelPoint(swApp, view, sketch, new[] { sp.X, sp.Y, sp.Z }, out var pm) ||
                        pm == null)
                        continue;

                    double err = Distance3D(pm, modelTarget);
                    if (err < bestErr && err <= modelMatchTolM)
                    {
                        bestErr = err;
                        best = sp;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return best;
        }

        static SketchPoint? PickSketchPointForModelTargetWithFallback(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double modelMatchTolM)
        {
            var p = PickSketchPointForModelTarget(
                swApp, view, sketch, fingerprintsBeforeCreate, modelTarget, exclude, modelMatchTolM, newPointsOnly: true);
            if (p != null) return p;
            return PickSketchPointForModelTarget(
                swApp, view, sketch, fingerprintsBeforeCreate, modelTarget, exclude, modelMatchTolM, newPointsOnly: false);
        }
        static SketchPoint? PickSketchPointNearestCreatedLocal(
            Sketch sketch,
            HashSet<string> fingerprintsBeforeCreate,
            double[] sketchTarget3,
            SketchPoint? exclude,
            double absTolM,
            bool newPointsOnly)
        {
            SketchPoint? best = null;
            double bestD2 = double.MaxValue;
            double tol2 = absTolM * absTolM;
            foreach (var sp in CollectSketchPointsFromSketch(sketch))
            {
                if (exclude != null && ReferenceEquals(sp, exclude)) continue;
                try
                {
                    string fp = SketchPointFingerprint(sp);
                    if (newPointsOnly && fingerprintsBeforeCreate.Contains(fp))
                        continue;

                    double dx = sp.X - sketchTarget3[0];
                    double dy = sp.Y - sketchTarget3[1];
                    double dz = sp.Z - sketchTarget3[2];
                    double d2 = dx * dx + dy * dy + dz * dz;
                    double d2xy = dx * dx + dy * dy;
                    bool ok3 = d2 <= tol2;
                    bool okPlanar = d2xy <= tol2 && Math.Abs(dz) <= SketchPointPickZSlackM;
                    if (!ok3 && !okPlanar)
                        continue;

                    double score = ok3 ? d2 : d2xy;
                    if (score < bestD2)
                    {
                        bestD2 = score;
                        best = sp;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return best;
        }
        static SketchPoint? ResolveSketchPointAfterCreate(
            ISldWorks swApp,
            View view,
            Sketch sketch,
            HashSet<string> fingerprintsBefore,
            double[] sketchLocalUsedAtCreate,
            double[] modelTarget,
            SketchPoint? exclude,
            double sketchSpaceTolM,
            double modelMatchTolM)
        {
            var bySketch = PickSketchPointNearestCreatedLocal(
                sketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: true);
            if (bySketch != null)
                return bySketch;

            var byModel = PickSketchPointForModelTargetWithFallback(
                swApp, view, sketch, fingerprintsBefore, modelTarget, exclude, modelMatchTolM);
            if (byModel != null)
                return byModel;

            return PickSketchPointNearestCreatedLocal(
                sketch, fingerprintsBefore, sketchLocalUsedAtCreate, exclude, sketchSpaceTolM, newPointsOnly: false);
        }
        static void SelectSketchPointInView(SketchPoint sp, bool append, SelectData selData)
        {
            sp.Select4(append, selData);
        }

        static void SelectSketchLineInView(SketchLine line, bool append, SelectData selData)
        {
            ((SketchSegment)line).Select4(append, selData);
        }

        /// <summary>标完尺寸后清理辅助草图线：未参与线—线尺寸的删除；参与尺寸的设为构造线（避免删引用导致尺寸丢失）。</summary>
        static void BendDimCleanupAuxiliarySketchLinesAfterDimension(
            ModelDoc2 swModel,
            View view,
            IReadOnlyList<SketchLine?> createdLines,
            params SketchLine?[] dimensionReferenceLines)
        {
            if (createdLines == null || createdLines.Count == 0)
                return;

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            var dimRefs = new HashSet<SketchLine>(
                dimensionReferenceLines.Where(l => l != null)!,
                new ReferenceEqualityComparer<SketchLine>());

            SelectData? selData = null;
            try
            {
                selData = ((SelectionMgr)swModel.SelectionManager).CreateSelectData();
                selData.View = view;
            }
            catch
            {
                // ignored
            }

            foreach (var line in createdLines)
            {
                if (line == null)
                    continue;

                try
                {
                    var seg = (SketchSegment)line;
                    if (dimRefs.Contains(line))
                    {
                        seg.ConstructionGeometry = true;
                        continue;
                    }

                    if (selData == null)
                        continue;

                    seg.Select4(false, selData);
                    swModel.EditDelete();
                }
                catch
                {
                    // ignored — 清理失败不影响主流程
                }
            }

            swModel.ClearSelection2(true);
        }

        static void BendDimTryDeleteAuxiliarySketchLine(ModelDoc2 swModel, View view, SketchLine? line)
        {
            if (line == null)
                return;

            BendDimCleanupAuxiliarySketchLinesAfterDimension(swModel, view, new[] { line });
        }

        /// <summary>将两面候选棱全部画入视图草图（不建尺寸），便于对照 ∥/⊥ 折弯轴线。</summary>
        static bool TryDrawFaceEdgeLinesToViewSketch(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            out int drawnCount,
            out string failReason)
        {
            drawnCount = 0;
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                swModel.SketchManager.InsertSketch(true);
                swModel.SketchManager.AddToDB = true;

                foreach (var info in linesA.Concat(linesB))
                {
                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, info.P0, out var sk0, out _) ||
                        !TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, info.P1, out var sk1, out _))
                        continue;

                    if (swModel.SketchManager.CreateLine(
                            sk0[0], sk0[1], sk0[2], sk1[0], sk1[1], sk1[2]) is SketchLine)
                        drawnCount++;
                }

                swModel.SketchManager.AddToDB = false;
                swModel.SketchManager.InsertSketch(false);
                return drawnCount > 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>棱端点投草图失败时：在最近顶点处沿棱方向画短线再标线—线距。</summary>
        static bool TryCreateParallelLineDimensionAtEdgeVertexAnchors(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            FaceEdgeLineInfo pickA,
            FaceEdgeLineInfo pickB,
            double[]? anchorA,
            double[]? anchorB,
            double[]? bendAxis,
            double lineSepM,
            double finalizeExpectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool registerUniqueMeasure)
        {
            failReason = "";
            if (anchorA == null || anchorB == null || bendAxis == null)
                return false;

            double[]? lineDir = null;
            if (pickA.ParallelToBendAxis && pickB.ParallelToBendAxis &&
                TryNormalize3(Subtract3(pickA.P1, pickA.P0), out lineDir))
            {
                // ∥ 折弯轴棱：沿棱方向画短线
            }
            else if (TryNormalize3(bendAxis, out lineDir))
            {
                // ignored
            }

            if (lineDir == null)
                return false;

            if (TryCreateParallelSketchLinesAtTwoModelPointsAndDimension(
                    swApp, swModel, view, anchorA, anchorB, lineDir, lineSepM, finalizeExpectedDistM,
                    ref textStaggerM, out failReason, logTag, registerUniqueMeasure, bendAxis,
                    nodeInternalLineEdgeLenA: pickA.LenM, nodeInternalLineEdgeLenB: pickB.LenM))
            {
                Console.WriteLine($"  [线—线·顶点锚回退] 线距≈{lineSepM * 1000:F1}mm");
                return true;
            }

            return false;
        }

        /// <summary>两面候选棱均画入视图草图，再选两根平行线标线距。</summary>
        static bool TryCreateFaceEdgeLinesSketchAndBetweenLinesDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            FaceEdgeLineInfo pickA,
            FaceEdgeLineInfo pickB,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool registerUniqueMeasure = true,
            double[]? bendAxis = null,
            double finalizeExpectedDistM = 0,
            BendDimLeaderHint? leaderHint = null)
        {
            failReason = "";
            double swLineDist = MinVertexSeparationBetweenEdgesM(pickA.Edge, pickB.Edge, out var anchorA, out var anchorB);
            if (swLineDist <= 1e-9)
                swLineDist = Distance3D(pickA.Midpoint, pickB.Midpoint);

            // 台阶带 + 长⊥/短⊥：在最近顶点处画 ∥折弯轴短线，避免工程图沿全长 ⊥ 棱误量
            if (IsStepBandMismatchedEdgeLinePair(pickA, pickB, expectedDistM) &&
                anchorA != null && anchorB != null)
            {
                double[]? lineDir = null;
                var shortPick = pickA.LenM <= pickB.LenM ? pickA : pickB;
                if (TryNormalize3(Subtract3(shortPick.P1, shortPick.P0), out lineDir) && lineDir != null)
                {
                    // 沿短台阶棱方向（通常 ∥ 折弯轴）
                }
                else if (bendAxis != null &&
                         TryNormalize3(bendAxis, out lineDir) &&
                         lineDir != null)
                {
                    // ignored
                }

                if (lineDir != null &&
                    TryCreateParallelSketchLinesAtTwoModelPointsAndDimension(
                        swApp, swModel, view, anchorA, anchorB, lineDir, swLineDist, finalizeExpectedDistM,
                        ref textStaggerM, out failReason, logTag, registerUniqueMeasure, bendAxis,
                        nodeInternalLineEdgeLenA: pickA.LenM,
                        nodeInternalLineEdgeLenB: pickB.LenM))
                {
                    Console.WriteLine(
                        $"  [线—线·台阶顶点锚] A L={pickA.LenM * 1000:F1}mm ↔ B L={pickB.LenM * 1000:F1}mm · 线距≈{swLineDist * 1000:F1}mm");
                    return true;
                }
            }

            ExitDrawingSketchIfActive(swModel);
            BendDimActivateDrawingView(swModel, view);
            swModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)swModel.SelectionManager;
            SketchLine? sketchLineA = null;
            SketchLine? sketchLineB = null;
            var createdLines = new List<SketchLine>();
            bool dimensionOk = false;

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                swModel.SketchManager.InsertSketch(true);
                swModel.SketchManager.AddToDB = true;

                foreach (var info in new[] { pickA, pickB })
                {
                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, info.P0, out var sk0, out _) ||
                        !TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, info.P1, out var sk1, out _))
                        continue;

                    object? ret = swModel.SketchManager.CreateLine(
                        sk0[0], sk0[1], sk0[2], sk1[0], sk1[1], sk1[2]);
                    if (ret is not SketchLine skLine)
                        continue;

                    createdLines.Add(skLine);
                    if (ReferenceEquals(info.Edge, pickA.Edge))
                        sketchLineA = skLine;
                    else if (ReferenceEquals(info.Edge, pickB.Edge))
                        sketchLineB = skLine;
                }

                swModel.SketchManager.AddToDB = false;
                swModel.SketchManager.InsertSketch(false);

                if (sketchLineA == null || sketchLineB == null)
                {
                    if (TryCreateParallelLineDimensionAtEdgeVertexAnchors(
                            swApp, swModel, view, pickA, pickB, anchorA, anchorB, bendAxis, swLineDist,
                            finalizeExpectedDistM, ref textStaggerM, out failReason, logTag, registerUniqueMeasure))
                    {
                        dimensionOk = true;
                        return true;
                    }

                    failReason = string.IsNullOrEmpty(failReason) ? "草图中未找到选用线段" : failReason;
                    return false;
                }

                swModel.ClearSelection2(true);
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchLineInView(sketchLineA, false, selData);
                SelectSketchLineInView(sketchLineB, true, selData);

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pickA.Midpoint, pickB.Midpoint, ref textStaggerM, out var x, out var y,
                        leaderHint))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                if (!EnsureExitedSketchForAddDimension(swModel, out failReason, view, minSelectedCount: 2))
                    return false;

                if (selMgr.GetSelectedObjectCount2(-1) < 2)
                {
                    failReason = "草图线段未选中(Select4)";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空(线—线)";
                    return false;
                }

                if (!FinalizeCreatedDimension(
                        swModel, added, finalizeExpectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: swLineDist,
                        registerUniqueMeasure: registerUniqueMeasure,
                        nodeInternalLineEdgeLenA: pickA.LenM,
                        nodeInternalLineEdgeLenB: pickB.LenM))
                    return false;

                dimensionOk = true;
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                if (createdLines.Count > 0)
                {
                    BendDimCleanupAuxiliarySketchLinesAfterDimension(
                        swModel, view, createdLines,
                        dimensionOk ? sketchLineA : null,
                        dimensionOk ? sketchLineB : null);
                }

                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>两模型点处各画一根平行短线（不建草图点），再标线—线距。</summary>
        static bool TryCreateParallelSketchLinesAtTwoModelPointsAndDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] pointA,
            double[] pointB,
            double[] lineDirUnit,
            double anchorSepM,
            double finalizeExpectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool registerUniqueMeasure,
            double[]? bendAxis,
            double nodeInternalLineEdgeLenA = 0,
            double nodeInternalLineEdgeLenB = 0)
        {
            failReason = "";
            const double halfLenM = 0.025;
            var a0 = pointA;
            var a1 = new[]
            {
                pointA[0] - lineDirUnit[0] * halfLenM,
                pointA[1] - lineDirUnit[1] * halfLenM,
                pointA[2] - lineDirUnit[2] * halfLenM
            };
            var b0 = pointB;
            var b1 = new[]
            {
                pointB[0] - lineDirUnit[0] * halfLenM,
                pointB[1] - lineDirUnit[1] * halfLenM,
                pointB[2] - lineDirUnit[2] * halfLenM
            };

            ExitDrawingSketchIfActive(swModel);
            BendDimActivateDrawingView(swModel, view);
            swModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)swModel.SelectionManager;
            SketchLine? sketchLineA = null;
            SketchLine? sketchLineB = null;
            var createdLines = new List<SketchLine>();
            bool dimensionOk = false;

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                swModel.SketchManager.InsertSketch(true);
                swModel.SketchManager.AddToDB = true;

                foreach (var (p0, p1, isA) in new (double[] p0, double[] p1, bool isA)[]
                         { (a0, a1, true), (b0, b1, false) })
                {
                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, p0, out var sk0, out var tf0))
                    {
                        BendDimLogSketchCreatePointFailure(
                            logTag + (isA ? "·顶点锚A0" : "·顶点锚B0"), view, p0, null, tf0 ?? "");
                        continue;
                    }

                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, p1, out var sk1, out var tf1))
                    {
                        BendDimLogSketchCreatePointFailure(
                            logTag + (isA ? "·顶点锚A1" : "·顶点锚B1"), view, p1, null, tf1 ?? "");
                        continue;
                    }
                    object? ret = swModel.SketchManager.CreateLine(
                        sk0[0], sk0[1], sk0[2], sk1[0], sk1[1], sk1[2]);
                    if (ret is SketchLine skLine)
                    {
                        createdLines.Add(skLine);
                        if (isA) sketchLineA = skLine;
                        else sketchLineB = skLine;
                    }
                }

                swModel.SketchManager.AddToDB = false;
                swModel.SketchManager.InsertSketch(false);

                if (sketchLineA == null || sketchLineB == null)
                {
                    failReason = "顶点锚草图线创建失败";
                    return false;
                }

                swModel.ClearSelection2(true);
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchLineInView(sketchLineA, false, selData);
                SelectSketchLineInView(sketchLineB, true, selData);

                var midA = new[]
                {
                    (a0[0] + a1[0]) * 0.5,
                    (a0[1] + a1[1]) * 0.5,
                    (a0[2] + a1[2]) * 0.5
                };
                var midB = new[]
                {
                    (b0[0] + b1[0]) * 0.5,
                    (b0[1] + b1[1]) * 0.5,
                    (b0[2] + b1[2]) * 0.5
                };

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                if (!EnsureExitedSketchForAddDimension(swModel, out failReason, view, minSelectedCount: 2))
                    return false;

                if (selMgr.GetSelectedObjectCount2(-1) < 2)
                {
                    failReason = "草图线段未选中(Select4)";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空(顶点锚线—线)";
                    return false;
                }

                _ = bendAxis;
                if (!FinalizeCreatedDimension(
                        swModel, added, finalizeExpectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSepM,
                        registerUniqueMeasure: registerUniqueMeasure,
                        nodeInternalLineEdgeLenA: nodeInternalLineEdgeLenA,
                        nodeInternalLineEdgeLenB: nodeInternalLineEdgeLenB))
                    return false;

                dimensionOk = true;
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                if (createdLines.Count > 0)
                {
                    BendDimCleanupAuxiliarySketchLinesAfterDimension(
                        swModel, view, createdLines,
                        dimensionOk ? sketchLineA : null,
                        dimensionOk ? sketchLineB : null);
                }

                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TryCreateTwoSketchPointsThenPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelA,
            double[] modelB,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            double? finalizeExpectedDistM = null,
            string logTag = "内弧草图双点",
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            BendDimActivateDrawingView(swModel, view);
            swModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)swModel.SelectionManager;

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                if (!BendDimEnsureViewSketchReady(swModel, view, out var vSketch, out var enteredEdit, out failReason) ||
                    vSketch == null)
                    return false;

                var fingerprintsBefore = GetSketchPointFingerprints(vSketch);
                Sketch? activeSk = enteredEdit ? swModel.SketchManager.ActiveSketch as Sketch : null;

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelA, out var skA, out var tfA))
                {
                    failReason = "点A模型到草图坐标失败(" + (tfA ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure("节点间/双点·点A变换", view, modelA, null, tfA ?? "");
                    return false;
                }

                swModel.SketchManager.AddToDB = true;
                object? retA = swModel.SketchManager.CreatePoint(skA[0], skA[1], skA[2]);
                if (retA == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint_A失败";
                    BendDimLogSketchCreatePointFailure(
                        "节点间/双点·CreatePoint_A",
                        view, modelA, skA, "SketchManager.CreatePoint 返回 null（草图可能未进入编辑/坐标越界/互操作状态异常）");
                    return false;
                }

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelB, out var skB, out var tfB))
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "点B模型到草图坐标失败(" + (tfB ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure("节点间/双点·点B变换", view, modelB, null, tfB ?? "");
                    return false;
                }

                object? retB = swModel.SketchManager.CreatePoint(skB[0], skB[1], skB[2]);
                if (retB == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint_B失败";
                    BendDimLogSketchCreatePointFailure(
                        "节点间/双点·CreatePoint_B",
                        view, modelB, skB, "SketchManager.CreatePoint 返回 null");
                    return false;
                }

                swModel.SketchManager.AddToDB = false;

                if (activeSk == null && enteredEdit)
                {
                    try
                    {
                        activeSk = swModel.SketchManager.ActiveSketch as Sketch;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                SketchPoint? spA = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skA, retA, null, SketchPointPickSketchSpaceTolM);
                SketchPoint? spB = spA != null
                    ? ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, spA, SketchPointPickSketchSpaceTolM)
                    : ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, null, SketchPointPickSketchSpaceTolM);

                BendDimFinishViewSketchEntityCreate(swModel, view, enteredEdit);

                vSketch = view.GetSketch() as Sketch;
                if (vSketch == null)
                {
                    failReason = "退出草图后无法取视图草图";
                    return false;
                }

                const double modelPickTolM = 0.006;
                if (spA == null)
                {
                    spA = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skA, modelA, null,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (spB == null)
                {
                    spB = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skB, modelB, spA,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (spA == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] 双点距·点A 未匹配 · 视图「{view.Name}」 · 模型mm({modelA[0] * 1000:F3},{modelA[1] * 1000:F3},{modelA[2] * 1000:F3}) · 草图局部({skA[0]:G9},{skA[1]:G9},{skA[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点A(草图坐标/模型校验)";
                    return false;
                }

                if (spB == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] 双点距·点B 未匹配 · 视图「{view.Name}」 · 模型mm({modelB[0] * 1000:F3},{modelB[1] * 1000:F3},{modelB[2] * 1000:F3}) · 草图局部({skB[0]:G9},{skB[1]:G9},{skB[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点B(草图坐标/模型校验)";
                    return false;
                }

                swModel.ClearSelection2(true);
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchPointInView(spA, false, selData);
                SelectSketchPointInView(spB, true, selData);

                double sketchSepM = DistanceSketchPlane2D(skA, skB);
                double modelSepM = Distance3D(modelA, modelB);
                // 无显式期望时（如节点间内弧中点双点）：工程图实测为草图平面距，非 3D 模型距
                double expectedDistM = finalizeExpectedDistM ?? sketchSepM;
                double anchorSepM = finalizeExpectedDistM.HasValue ? modelSepM : sketchSepM;
                if (!finalizeExpectedDistM.HasValue && modelSepM > 1e-6 &&
                    Math.Abs(modelSepM - sketchSepM) > GetDimensionMatchSlackM(modelSepM))
                {
                    Console.WriteLine(
                        $"  [草图双点] 3D距{modelSepM * 1000:F1}mm · 草图平面距{sketchSepM * 1000:F1}mm（校验采用后者）");
                }
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, modelA, modelB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                if (!EnsureExitedSketchForAddDimension(swModel, out failReason, view, minSelectedCount: 2))
                    return false;

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    SelectSketchPointInView(spB, false, selData);
                    SelectSketchPointInView(spA, true, selData);
                    if (!EnsureExitedSketchForAddDimension(swModel, out failReason, view, minSelectedCount: 2))
                        return false;
                    added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                }

                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空";
                    return false;
                }

                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSepM,
                        registerUniqueMeasure: registerUniqueMeasure))
                {
                    if (string.IsNullOrEmpty(failReason))
                        failReason = "AddDimension2返回空";
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>视图草图建线段，选头尾端点建尺寸（与双点同效，便于 SW 拾取方向）。</summary>
        static bool TryCreateSketchLineThenDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelA,
            double[] modelB,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            double? finalizeExpectedDistM = null,
            string logTag = "草图线段",
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)swModel.SelectionManager;
            SketchLine? auxiliaryLine = null;

            try
            {
                if (string.IsNullOrEmpty(view.Name) ||
                    !swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0))
                {
                    failReason = "无法选中工程图视图以插入草图";
                    return false;
                }

                swModel.SketchManager.InsertSketch(true);

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelA, out var skA, out var tfA))
                {
                    failReason = "端点A模型到草图坐标失败(" + (tfA ?? "?") + ")";
                    return false;
                }

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelB, out var skB, out var tfB))
                {
                    failReason = "端点B模型到草图坐标失败(" + (tfB ?? "?") + ")";
                    return false;
                }

                swModel.SketchManager.AddToDB = true;
                object? retLine = swModel.SketchManager.CreateLine(
                    skA[0], skA[1], skA[2], skB[0], skB[1], skB[2]);
                swModel.SketchManager.AddToDB = false;

                SketchPoint? spA = null;
                SketchPoint? spB = null;
                if (retLine is SketchLine line)
                {
                    auxiliaryLine = line;
                    try
                    {
                        spA = line.GetStartPoint2() as SketchPoint;
                        spB = line.GetEndPoint2() as SketchPoint;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                swModel.SketchManager.InsertSketch(false);

                if (spA == null || spB == null)
                {
                    failReason = "CreateLine后无法取线段端点";
                    return false;
                }

                swModel.ClearSelection2(true);
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchPointInView(spA, false, selData);
                SelectSketchPointInView(spB, true, selData);

                double endpointSepM = Distance3D(modelA, modelB);
                double expectedDistM = finalizeExpectedDistM ?? endpointSepM;
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, modelA, modelB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空";
                    return false;
                }

                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: endpointSepM,
                        registerUniqueMeasure: registerUniqueMeasure))
                    return false;

                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                if (auxiliaryLine != null)
                    BendDimTryDeleteAuxiliarySketchLine(swModel, view, auxiliaryLine);

                ExitDrawingSketchIfActive(swModel);
            }
        }

        static List<Edge> CollectOuterFirstParallelFaceNonParallelEdges(
            BendNode node,
            Face hostOuterFirst,
            double[]? bendAxis,
            ISldWorks swApp,
            View view,
            bool allowEdgeOnInView,
            bool includeParallelSiblingOuterFirstFaces = true)
        {
            var list = new List<Edge>();
            var seen = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());

            void AddFromFace(Face? f)
            {
                if (f == null || hostOuterFirst == null)
                    return;
                if (!ArePlanesParallelWithinTolerance(f, hostOuterFirst, ParallelPlaneToleranceDeg))
                    return;
                foreach (var e in GetEdgesForDimension(
                             f, bendAxis, "", false, swApp, view, allowEdgeOnInView, logCandidates: false))
                {
                    if (e != null && seen.Add(e))
                        list.Add(e);
                }
            }

            AddFromFace(hostOuterFirst);
            if (includeParallelSiblingOuterFirstFaces && node.OuterFirstLevelFaces != null)
            {
                foreach (var f in node.OuterFirstLevelFaces)
                    AddFromFace(f);
            }

            PruneEdgesOnInnerArcFirstLevelFaces(node, hostOuterFirst, list);
            return list;
        }
        static void CollectInterNodeNonParallelEdgeCandidates(
            Face hostFace,
            BendNode? bendNode,
            double[]? bendAxis,
            IEnumerable<Face>? spanAugmentFaces,
            List<Edge> into,
            ISldWorks swApp,
            View view,
            bool allowEdgeOnInView)
        {
            var seen = new HashSet<Edge>(into);

            void AddFromFace(Face? f)
            {
                if (f == null)
                    return;
                foreach (var e in GetEdgesForDimension(
                             f, bendAxis, "", allowParallelEdges: false, swApp, view, allowEdgeOnInView,
                             logCandidates: false))
                {
                    if (e != null && seen.Add(e))
                        into.Add(e);
                }
            }

            AddFromFace(hostFace);
            if (bendNode?.OuterFirstLevelFaces != null)
            {
                foreach (var f in bendNode.OuterFirstLevelFaces)
                {
                    if (f == null || ReferenceEquals(f, hostFace))
                        continue;
                    if (!ArePlanesParallelWithinTolerance(f, hostFace, ParallelPlaneToleranceDeg))
                        continue;
                    AddFromFace(f);
                }
            }

            if (spanAugmentFaces == null)
                return;
            foreach (var f in spanAugmentFaces)
            {
                if (f == null || ReferenceEquals(f, hostFace))
                    continue;
                if (!ArePlanesParallelWithinTolerance(f, hostFace, ParallelPlaneToleranceDeg))
                    continue;
                AddFromFace(f);
            }
        }
        /// <summary>约 90° 节点间外一级：草图线—线（不建草图点）。</summary>
        static bool TryAddInterNodeOuterFirstSketchLineLineDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            double[]? bendCenterA = null,
            double[]? bendCenterB = null)
        {
            failReason = "";
            if (bendAxis == null)
            {
                failReason = "无折弯轴";
                return false;
            }

            double[]? interRef = null;
            if (bendCenterA != null && bendCenterB != null)
            {
                interRef = new[]
                {
                    (bendCenterA[0] + bendCenterB[0]) * 0.5,
                    (bendCenterA[1] + bendCenterB[1]) * 0.5,
                    (bendCenterA[2] + bendCenterB[2]) * 0.5,
                };
            }

            var interNodeLeaderHint = BendDimLeaderHint.ForFaces(faceA, faceB, refModelPoint: interRef);

            var linesA = CollectFaceLineEdgesForPairing(faceA, bendAxis, bendCenterA, interNode: true);
            var linesB = CollectFaceLineEdgesForPairing(faceB, bendAxis, bendCenterB, interNode: true);
            LogStepBandFaceEdgeLinesTable(faceA, faceB, linesA, linesB);

            var pool = EnumerateCrossFaceParallelLinePairs(linesA, linesB, nodeInternalSameBend: false);
            if (expectedDistM > 1e-6)
            {
                double slack = GetNodeInternalSpanStepLineMatchSlackM(expectedDistM, expectedDistM);
                pool = pool
                    .Where(p => Math.Abs(p.sep - expectedDistM) <= slack)
                    .OrderBy(p => Math.Abs(p.sep - expectedDistM))
                    .ThenBy(p => p.tier)
                    .ToList();
            }
            else
            {
                pool = pool.OrderBy(p => p.tier).ThenBy(p => p.sep).ToList();
            }

            if (pool.Count == 0)
            {
                if (expectedDistM > 1e-6)
                {
                    double dVtx = MinVertexSeparationBetweenFacesM(faceA, faceB, out var va, out var vb);
                    double vtxSlack = GetNodeInternalSpanStepLineMatchSlackM(expectedDistM, expectedDistM);
                    if (va != null && vb != null && dVtx > 1e-6 &&
                        Math.Abs(dVtx - expectedDistM) <= vtxSlack &&
                        TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var lineDir) && lineDir != null &&
                        TryCreateParallelSketchLinesAtTwoModelPointsAndDimension(
                            swApp, swModel, view, va, vb, lineDir, dVtx, expectedDistM, ref textStaggerM,
                            out failReason, "节点间·外一级顶点锚草图线—线",
                            registerUniqueMeasure: !skipGlobalMeasureDedup, bendAxis: bendAxis))
                    {
                        Console.WriteLine(
                            $"  [节点间·外一级顶点锚草图线—线] 成功 · 面距≈{expectedDistM * 1000:F1}mm · 顶点3D≈{dVtx * 1000:F1}mm");
                        return true;
                    }
                }

                failReason = expectedDistM > 1e-6
                    ? $"无平行棱对与面距{expectedDistM * 1000:F1}mm匹配"
                    : "无平行棱对";
                return false;
            }

            BendDimLogVerbose(
                $"  [线—线] 节点间平行棱对 {pool.Count} 组（匹配面距≈{expectedDistM * 1000:F1}mm）");

            string? lastFail = null;
            for (int i = 0; i < pool.Count; i++)
            {
                var (pickA, pickB, lineSepM, tier) = pool[i];
                string tierTag = tier switch { 0 => "∥↔∥", 1 => "⊥↔⊥", _ => "混" };
                BendDimLogVerbose(
                    $"  [线—线尝试#{i + 1}/{pool.Count}] {tierTag} · 两线距≈{lineSepM * 1000:F1}mm");

                if (TryCreateFaceEdgeLinesSketchAndBetweenLinesDimension(
                        swApp, swModel, view, linesA, linesB, pickA, pickB, lineSepM,
                        ref textStaggerM, out var attemptFail,
                        logTag: "节点间·外一级草图线—线",
                        registerUniqueMeasure: !skipGlobalMeasureDedup,
                        bendAxis: bendAxis,
                        finalizeExpectedDistM: expectedDistM,
                        leaderHint: interNodeLeaderHint))
                {
                    BendDimLogVerbose(
                        $"  [节点间·外一级草图线—线] 成功 · 面距≈{expectedDistM * 1000:F1}mm · 线距≈{lineSepM * 1000:F1}mm");
                    return true;
                }

                lastFail = attemptFail;
                if (!string.IsNullOrEmpty(attemptFail))
                    BendDimLogVerbose($"  [线—线尝试#{i + 1}] 失败: {attemptFail}");
            }

            failReason = lastFail ?? "草图线—线均未成功";
            return false;
        }

        static string GetInnerArcSecondaryAttemptKey(Face? innerCylinderFace, Face? secondaryFace) =>
            innerCylinderFace != null && secondaryFace != null
                ? GetFacePairKey(innerCylinderFace, secondaryFace, InnerArcPointSecondaryDedupeLevel) + BendDimAttemptedPairSuffix
                : "";

        static string GetFirstSecondaryFacePointAttemptKey(Face firstFace, Face secFace) =>
            GetFacePairKey(firstFace, secFace, FirstSecondaryFacePointDedupeLevel) + BendDimAttemptedPairSuffix;
        static bool TryFindEdgeOnFaceNearModelPoint(
            Face face,
            double[] target,
            double[]? bendAxis,
            out Edge? edge,
            bool includeParallelToBendAxis = false,
            double maxDistM = 0.003)
        {
            edge = null;
            if (face == null || target == null || target.Length < 3)
                return false;

            double best = double.MaxValue;
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (e == null)
                    continue;
                if (!includeParallelToBendAxis && bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis))
                    continue;
                if (!EdgeIsAdjacentToFace(e, face))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out _))
                    continue;
                double d = MinDistancePointToSegment(target, p0, p1);
                if (d < best)
                {
                    best = d;
                    edge = e;
                }
            }

            return edge != null && best <= maxDistM;
        }

        static bool TryFindEdgeOnFaceNearestToModelPoint(
            Face face,
            double[] target,
            double[]? bendAxis,
            out Edge? edge,
            out double[]? edgeMid)
        {
            edgeMid = null;
            if (TryFindEdgeOnFaceNearModelPoint(face, target, bendAxis, out edge, false, 0.05))
            {
                if (edge != null && TryGetEdgeMidpointModel(edge, out edgeMid))
                    return true;
            }

            edge = null;
            return false;
        }
        static bool TryAddDimensionViaRankedMidpointEdgePairs(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            List<Edge> edgeCandidatesA,
            Face faceB,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag = "棱中点—棱",
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null)
        {
            failReason = "";
            bool interNodeDirect = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            var rankedPairs = new List<(Edge ea, Edge eb, double midSep, double sepErr)>();
            double slack = expectedDistM > 1e-6
                ? (interNodeDirect ? GetSelectByRayFaceDistanceSlackM() : GetDimensionMatchSlackM(expectedDistM))
                : BendDimMeasureMaxDeviationM;

            foreach (var ea in edgeCandidatesA)
            {
                if (ea == null || !EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in edgeCandidatesB)
                {
                    if (eb == null || !EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    double midSep = 0;
                    if (!TryGetEdgeMidpointSeparationM(
                            ea, eb, swApp, view, out _, out _, out midSep, faceA, faceB, bendAxis, expectedDistM))
                    {
                        if (!interNodeDirect)
                            continue;
                    }

                    double sepErr = Math.Abs(midSep - expectedDistM);
                    if (interNodeDirect && expectedDistM > 1e-6 && sepErr > slack)
                        continue;
                    rankedPairs.Add((ea, eb, midSep, sepErr));
                }
            }

            if (rankedPairs.Count == 0)
            {
                failReason = "无棱中点配对";
                return false;
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            string? lastFail = null;
            int attempts = 0;
            foreach (var (ea, eb, midSep, sepErr) in rankedPairs)
            {
                if (!interNodeDirect && expectedDistM > 1e-6 && sepErr > slack * 4 && attempts > 12)
                    break;
                attempts++;
                if (TryAddDimensionBetweenEdgesOnFaces(
                        swApp, swModel, view, faceA, ea, faceB, eb, expectedDistM, ref textStaggerM, out var oneFail,
                        logTag, skipGlobalMeasureDedup, bendAxis))
                {
                    Console.WriteLine(
                        $"  [{logTag}] 配对成功（{rankedPairs.Count} 组候选，棱中点距≈{midSep * 1000:F1}mm，面距≈{expectedDistM * 1000:F1}mm）");
                    failReason = "";
                    return true;
                }

                lastFail = oneFail;
            }

            failReason = lastFail ?? "棱中点—棱均未成功";
            return false;
        }
        static bool TryAddDimensionViaNearestEdgesToAnchorPoints(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double[] anchorA,
            double[] anchorB,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            string logTag = "拾取点邻棱—棱",
            double[]? bendAxis = null)
        {
            failReason = "";
            var candA = GetEdgesForDimension(faceA, bendAxis, "", false, swApp, view);
            var candB = GetEdgesForDimension(faceB, bendAxis, "", false, swApp, view);
            PruneEdgesSharedWithOtherFace(candA, faceB);
            PruneEdgesSharedWithOtherFace(candB, faceA);
            if (candA.Count == 0 || candB.Count == 0)
            {
                failReason = "拾取点邻棱未找到";
                return false;
            }

            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, candA, faceB, candB, expectedDistM, ref textStaggerM, out failReason,
                logTag, skipGlobalMeasureDedup, bendAxis);
        }
        static bool TryAddInterNodeDimensionViaVertexAnchors(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> edgeCandidatesA,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            failReason = "";
            if (!TryGetParallelPlaneDimensionAnchorPoints(
                    faceA, faceB, expectedDistM, bendAxis, out var va, out var vb, swApp, view) ||
                va == null || vb == null)
            {
                failReason = "⊥折弯轴棱中点拾取无效";
                return false;
            }

            if (!AreModelPointsPlausibleForHiddenFallback(
                    va, vb, expectedDistM, out var anchorSep, swApp, view, faceA, faceB, bendAxis,
                    interNodePair: true))
            {
                failReason = $"棱中点距{anchorSep * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM,
                ref textStaggerM, out failReason, "节点间·⊥棱中点邻棱", skipGlobalMeasureDedup, bendAxis);
        }
        static bool TryAddInterNodeDimensionViaRankedEdgeMidpoints(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            List<Edge> edgeCandidatesA,
            Face faceB,
            List<Edge> edgeCandidatesB,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            return TryAddDimensionViaRankedMidpointEdgePairs(
                swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM,
                ref textStaggerM, out failReason, "节点间·非平行棱中点SelectByRay", skipGlobalMeasureDedup, bendAxis);
        }
        static bool TryPickBestNonParallelEdgeMidpointPair(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            out Edge? edgeA,
            out Edge? edgeB,
            out double[]? pointOnA,
            out double[]? pointOnB)
        {
            edgeA = edgeB = null;
            pointOnA = pointOnB = null;
            if (bendAxis == null)
                return false;

            var edgesA = GetEdgesForDimension(faceA, bendAxis, "", false, swApp, view, true, false);
            var edgesB = GetEdgesForDimension(faceB, bendAxis, "", false, swApp, view, true, false);
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, edgesA, bendAxis);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, edgesB, bendAxis);
            if (orderedA.Count == 0 || orderedB.Count == 0)
                return false;

            double slack = GetSelectByRayFaceDistanceSlackM();
            double bestErr = double.MaxValue;
            Edge? bestEa = null;
            Edge? bestEb = null;
            double[]? bestA = null;
            double[]? bestB = null;

            foreach (var ea in orderedA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midA) || midA == null)
                    continue;
                foreach (var eb in orderedB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midB) || midB == null)
                        continue;

                    double sepM = Distance3D(midA, midB);
                    if (!TryGetEdgeMidpointSeparationM(
                            ea, eb, swApp, view, out _, out _, out sepM, faceA, faceB, bendAxis, expectedDistM))
                        sepM = Distance3D(midA, midB);

                    if (expectedDistM <= 1e-6)
                    {
                        edgeA = ea;
                        edgeB = eb;
                        pointOnA = midA;
                        pointOnB = midB;
                        return true;
                    }

                    double err = Math.Abs(sepM - expectedDistM);
                    if (err > slack)
                        continue;
                    if (err < bestErr)
                    {
                        bestErr = err;
                        bestEa = ea;
                        bestEb = eb;
                        bestA = midA;
                        bestB = midB;
                    }
                }
            }

            if (bestEa == null || bestEb == null || bestA == null || bestB == null)
                return false;

            edgeA = bestEa;
            edgeB = bestEb;
            pointOnA = bestA;
            pointOnB = bestB;
            return true;
        }

        static bool TryGetParallelPlaneAnchorPointsFromNonParallelEdgeMidpoints(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            out double[]? pointOnA,
            out double[]? pointOnB) =>
            TryPickBestNonParallelEdgeMidpointPair(
                swApp, view, faceA, faceB, expectedDistM, bendAxis,
                out _, out _, out pointOnA, out pointOnB);

        static bool TryAddParallelPlanePointToPointByEdgeMidpointSelectByRay(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool skipGlobalMeasureDedup = false)
        {
            failReason = "";
            if (!TryPickBestNonParallelEdgeMidpointPair(
                    swApp, view, faceA, faceB, expectedDistM, bendAxis,
                    out var edgeA, out var edgeB, out var midA, out var midB) ||
                edgeA == null || edgeB == null || midA == null || midB == null)
            {
                failReason = "无⊥折弯轴棱中点对可SelectByRay";
                return false;
            }

            double anchorSep = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, midA, midB, faceA, faceB, bendAxis, expectedDistM);
            bool interNodePair = BendDimLogTagForbidsInterNodeSketchPoints(logTag);
            if (expectedDistM > 1e-6 &&
                !AreModelPointsPlausibleForHiddenFallback(
                    midA, midB, expectedDistM, out _, swApp, view, faceA, faceB, bendAxis, interNodePair))
            {
                failReason = $"棱中点距{anchorSep * 1000:F1}mm与期望面距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, faceA, edgeA, false, out failReason, bendAxis))
                    return false;

                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, faceB, edgeB, true, out failReason, bendAxis))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y,
                        BendDimLeaderHint.ForFaces(faceA, faceB)))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSep,
                        registerUniqueMeasure: !skipGlobalMeasureDedup))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                swModel.ClearSelection2(true);
                Console.WriteLine(
                    $"  [{logTag}] 已用⊥棱中点SelectByRay两点（面距≈{expectedDistM * 1000:F1}mm，棱中点距≈{anchorSep * 1000:F1}mm）");
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        /// <summary>
        /// 台阶带锚点：从二级面沿腿长方向回退 expectedDist，再落回外一级面。
        /// 勿从外一级面中心正向偏移（易沿零件全长误量 55～101 mm）。
        /// </summary>
        static bool TryPlaceStepBandAnchorFromLegDirection(
            Face outerFirst,
            Face secFace,
            double expectedDistM,
            double[] bendAxis,
            out double[]? pointOnOuter,
            out double[]? pointOnSec)
        {
            pointOnOuter = pointOnSec = null;
            if (expectedDistM <= 1e-6)
                return false;

            double vtxSep = MinVertexSeparationBetweenFacesM(
                outerFirst, secFace, out var nearOuter, out var nearSec);
            if (nearSec != null)
                pointOnSec = (double[])nearSec.Clone();
            else if (!TryGetFaceInteriorPoint(secFace, out pointOnSec) || pointOnSec == null)
                return false;

            double[]? legDir = null;
            if (vtxSep > 1e-6 && nearOuter != null && nearSec != null &&
                TryNormalize3(Subtract3(nearSec, nearOuter), out legDir))
            {
                // 沿外一级—二级最近顶点方向（腿长）
            }
            else if (!TryGetBendMeasureDirectionInPlane(outerFirst, bendAxis, out legDir) || legDir == null)
            {
                if (!TryGetFaceInteriorPoint(outerFirst, out var cOuter) || cOuter == null ||
                    !TryNormalize3(Subtract3(pointOnSec, cOuter), out legDir))
                    return false;
            }
            else if (nearOuter != null)
            {
                double along = Dot3(Subtract3(pointOnSec, nearOuter), legDir);
                if (along < 0)
                    legDir = new[] { -legDir[0], -legDir[1], -legDir[2] };
            }
            else if (TryGetFaceInteriorPoint(outerFirst, out var probeA) && probeA != null)
            {
                double along = Dot3(Subtract3(pointOnSec, probeA), legDir);
                if (along < 0)
                    legDir = new[] { -legDir[0], -legDir[1], -legDir[2] };
            }

            var paGuess = new[]
            {
                pointOnSec[0] - legDir[0] * expectedDistM,
                pointOnSec[1] - legDir[1] * expectedDistM,
                pointOnSec[2] - legDir[2] * expectedDistM
            };
            if (!TrySnapModelPointOntoFacePlane(outerFirst, paGuess, out pointOnOuter) || pointOnOuter == null)
                pointOnOuter = paGuess;

            double sep = Distance3D(pointOnOuter, pointOnSec);
            double slack = GetDimensionMatchSlackM(expectedDistM);
            return Math.Abs(sep - expectedDistM) <= slack;
        }

        static bool TryPlaceStepBandAnchorViaGuideFace(
            Face outerFirst,
            Face secFace,
            Face guideFace,
            double expectedDistM,
            out double[]? pointOnOuter,
            out double[]? pointOnSec)
        {
            pointOnOuter = pointOnSec = null;
            if (guideFace == null || expectedDistM <= 1e-6 ||
                !ArePlanesParallelWithinTolerance(guideFace, secFace, ParallelPlaneToleranceDeg))
                return false;

            if (!TryGetFaceInteriorPoint(guideFace, out var onGuide) || onGuide == null)
                return false;
            if (!TryOrientPlaneNormalTowardFace(guideFace, secFace, out var n))
                return false;

            pointOnSec = new[]
            {
                onGuide[0] + n[0] * expectedDistM,
                onGuide[1] + n[1] * expectedDistM,
                onGuide[2] + n[2] * expectedDistM
            };
            if (!TrySnapModelPointOntoFacePlane(secFace, pointOnSec, out var snappedSec) || snappedSec == null)
                snappedSec = pointOnSec;
            pointOnSec = snappedSec;

            if (!TrySnapModelPointOntoFacePlane(outerFirst, onGuide, out pointOnOuter) || pointOnOuter == null)
                pointOnOuter = onGuide;

            double sep = Distance3D(pointOnOuter, pointOnSec);
            double slack = GetDimensionMatchSlackM(expectedDistM);
            return Math.Abs(sep - expectedDistM) <= slack;
        }

        static bool TryPlaceStepBandAnchorOnOppositeFace(
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[] bendAxis,
            out double[]? pointOnA,
            out double[]? pointOnB,
            Face? guideFace = null)
        {
            pointOnA = pointOnB = null;
            if (expectedDistM <= 1e-6)
                return false;

            if (IsCompactEndCapSecondaryFace(faceB) &&
                TryPlaceStepBandAnchorFromLegDirection(
                    faceA, faceB, expectedDistM, bendAxis, out pointOnA, out pointOnB))
                return true;

            if (guideFace != null && guideFace != faceA &&
                TryPlaceStepBandAnchorViaGuideFace(
                    faceA, faceB, guideFace, expectedDistM, out pointOnA, out pointOnB))
                return true;

            if (TryPlaceStepBandAnchorFromLegDirection(
                    faceA, faceB, expectedDistM, bendAxis, out pointOnA, out pointOnB))
                return true;

            if (!TryGetFaceInteriorPoint(faceA, out pointOnA) || pointOnA == null ||
                !TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) || dimDir == null)
                return false;

            if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null)
            {
                double along = (probeB[0] - pointOnA[0]) * dimDir[0] +
                               (probeB[1] - pointOnA[1]) * dimDir[1] +
                               (probeB[2] - pointOnA[2]) * dimDir[2];
                if (along < 0)
                    dimDir = new[] { -dimDir[0], -dimDir[1], -dimDir[2] };
            }

            var pbGuess = new[]
            {
                pointOnA[0] + dimDir[0] * expectedDistM,
                pointOnA[1] + dimDir[1] * expectedDistM,
                pointOnA[2] + dimDir[2] * expectedDistM
            };
            if (TrySnapModelPointOntoFacePlane(faceB, pbGuess, out var snapped) && snapped != null)
                pointOnB = snapped;
            else
                pointOnB = pbGuess;

            double sep = Distance3D(pointOnA, pointOnB);
            double slack = GetDimensionMatchSlackM(expectedDistM);
            return Math.Abs(sep - expectedDistM) <= slack;
        }

        static bool TryGetParallelPlaneDimensionAnchorPoints(
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            out double[]? pointOnA,
            out double[]? pointOnB,
            ISldWorks? swApp = null,
            View? view = null,
            Face? guideFace = null)
        {
            pointOnA = pointOnB = null;
            bool parallel = ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg);
            bool compactEndCap = IsCompactEndCapSecondaryFace(faceB);
            bool stepBandExpected = expectedDistM >= FaceDistStepPerpMinM;

            // 台阶带锚点仍走平行面/面点路径（节点间等）；节点内一级—二级改走纯线—线
            if (!parallel)
                return false;

            if (bendAxis != null && swApp != null && view != null && !compactEndCap &&
                TryGetParallelPlaneAnchorPointsFromNonParallelEdgeMidpoints(
                    swApp, view, faceA, faceB, expectedDistM, bendAxis, out pointOnA, out pointOnB) &&
                pointOnA != null && pointOnB != null)
                return true;

            if (!TryGetFaceInteriorPoint(faceA, out pointOnA) || pointOnA == null)
                return false;
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return false;

            if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null)
            {
                double dot = (probeB[0] - pointOnA[0]) * nx + (probeB[1] - pointOnA[1]) * ny +
                             (probeB[2] - pointOnA[2]) * nz;
                if (dot < 0)
                {
                    nx = -nx;
                    ny = -ny;
                    nz = -nz;
                }
            }

            double slack = expectedDistM > 1e-6 ? GetDimensionMatchSlackM(expectedDistM) : BendDimMeasureMaxDeviationM;
            double vtxSlack = Math.Max(slack, 0.002);

            // 有折弯轴时画点须用 ⊥ 圆柱轴棱中点，勿用两面顶点最小距（常为板角端点）
            if (bendAxis == null)
            {
                double dVtx = MinVertexSeparationBetweenFacesM(faceA, faceB, out var vtxA, out var vtxB);
                if (expectedDistM > 1e-6 && vtxA != null && vtxB != null && dVtx > 1e-9 &&
                    Math.Abs(dVtx - expectedDistM) <= vtxSlack)
                {
                    pointOnA = vtxA;
                    pointOnB = vtxB;
                    return true;
                }
            }

            if (TryPointToPlaneDistanceM(faceB, pointOnA, out var dPerp) && dPerp > 1e-9)
            {
                double offsetM = dPerp;
                if (expectedDistM > 1e-6)
                {
                    if (Math.Abs(dPerp - expectedDistM) <= slack)
                        offsetM = dPerp;
                    else if (expectedDistM >= _crossBendStepMinDistM &&
                             Math.Abs(dPerp - expectedDistM) > slack)
                        offsetM = 0;
                    else if (IsStepBandDistanceM(expectedDistM))
                        offsetM = expectedDistM;
                    else
                        offsetM = 0;
                }

                if (offsetM > 1e-9)
                {
                    pointOnB = new[]
                    {
                        pointOnA[0] + nx * offsetM,
                        pointOnA[1] + ny * offsetM,
                        pointOnA[2] + nz * offsetM
                    };
                    return true;
                }
            }

            if (expectedDistM > 1e-6 && bendAxis != null &&
                TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) && dimDir != null)
            {
                if (probeB != null)
                {
                    double along = (probeB[0] - pointOnA[0]) * dimDir[0] +
                                   (probeB[1] - pointOnA[1]) * dimDir[1] +
                                   (probeB[2] - pointOnA[2]) * dimDir[2];
                    if (along < 0)
                        dimDir = new[] { -dimDir[0], -dimDir[1], -dimDir[2] };
                }

                var pbGuess = new[]
                {
                    pointOnA[0] + dimDir[0] * expectedDistM,
                    pointOnA[1] + dimDir[1] * expectedDistM,
                    pointOnA[2] + dimDir[2] * expectedDistM
                };
                if (TrySnapModelPointOntoFacePlane(faceB, pbGuess, out var snapped) && snapped != null)
                    pointOnB = snapped;
                else
                    pointOnB = pbGuess;
                return true;
            }

            if (TryPointToPlaneDistanceM(faceB, pointOnA, out dPerp) && dPerp > 1e-9)
            {
                pointOnB = new[]
                {
                    pointOnA[0] + nx * dPerp,
                    pointOnA[1] + ny * dPerp,
                    pointOnA[2] + nz * dPerp
                };
                return true;
            }

            return false;
        }

        /// <summary>约 90° 节点内一级—二级：仅两面平行棱草图线—线，不算法向期望距、不标同面棱长。</summary>
        static bool TryAddCrossFaceSketchLineLineDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup,
            string logTag,
            BendDimNodeInternalLineLineContext? nodeInternalCtx = null)
        {
            failReason = "";
            BendDimThrowIfCancelRequested("草图线—线");
            if (bendAxis == null)
            {
                failReason = "无折弯轴";
                return false;
            }

            var outerFirst = nodeInternalCtx?.OuterFirstFace ?? faceA;
            int nodeIndex = nodeInternalCtx?.NodeIndex ?? -1;
            var leaderHint = BendDimLeaderHint.ForFaces(faceA, faceB, nodeInternalCtx?.Node);
            if (nodeInternalCtx != null &&
                IsNodeInternalNormalPositionPairPlaced(nodeIndex, outerFirst, faceB))
            {
                failReason = "同法向位置面在同轴折弯已标注";
                return false;
            }

            if (nodeInternalCtx != null)
            {
                double gateDist = !double.IsNaN(nodeInternalCtx.ExpectedFaceDistM) &&
                                  nodeInternalCtx.ExpectedFaceDistM > 1e-6
                    ? nodeInternalCtx.ExpectedFaceDistM
                    : 0;
                if (gateDist > 1e-6 &&
                    ShouldSkipNodeInternalShorterThanInterNodeReservation(
                        nodeIndex, outerFirst, gateDist,
                        nodeInternalCtx.InterNodeUsedOuterFirstByNode,
                        nodeInternalCtx.InterNodeFaceReservations, faceB))
                {
                    failReason = DescribeInterNodeReservationSkipReason(
                        nodeIndex, outerFirst, gateDist, nodeInternalCtx.InterNodeFaceReservations, faceB)
                        ?? "节点间占用面距内";
                    return false;
                }
            }

            var linesA = CollectFaceLineEdgesForPairing(
                faceA, bendAxis, nodeInternalCtx?.BendCenter, interNode: false);
            var linesB = CollectFaceLineEdgesForPairing(
                faceB, bendAxis, nodeInternalCtx?.BendCenter, interNode: false);
            if (nodeInternalCtx?.Node != null)
            {
                var bendNode = nodeInternalCtx.Node;
                linesA = linesA
                    .Where(l => l.Edge == null ||
                                !ShouldExcludeInnerArcEdgeFromHostFace(bendNode, faceA, l.Edge))
                    .ToList();
                linesB = linesB
                    .Where(l => l.Edge == null ||
                                !ShouldExcludeInnerArcEdgeFromHostFace(bendNode, faceB, l.Edge))
                    .ToList();
            }
            LogStepBandFaceEdgeLinesTable(faceA, faceB, linesA, linesB);

            if (linesA.Count == 0 && linesB.Count == 0)
            {
                failReason = "外一级/二级面上无直棱";
                return false;
            }

            double expectedFaceDistM = nodeInternalCtx?.ExpectedFaceDistM ?? double.NaN;
            var pairs = EnumerateCrossFaceParallelLinePairs(
                linesA, linesB, nodeInternalCtx != null, expectedFaceDistM);

            if (pairs.Count == 0 && nodeInternalCtx != null &&
                !double.IsNaN(expectedFaceDistM) && expectedFaceDistM > 1e-6)
            {
                Console.WriteLine(
                    $"  [线—线] BREP 面距 {expectedFaceDistM * 1000:F1} mm 无匹配棱对，回退按实际平行棱线距选对");
                pairs = EnumerateCrossFaceParallelLinePairs(
                    linesA, linesB, nodeInternalSameBend: true, expectedFaceDistM: double.NaN);
            }

            if (nodeInternalCtx != null && pairs.Count > 0)
            {
                pairs = pairs
                    .Where(p => !ShouldSkipNodeInternalSketchLineLineDimension(
                        outerFirst, faceB, p.sep, nodeInternalCtx))
                    .ToList();
                pairs = SortNodeInternalLineLinePairs(pairs);
            }

            if (pairs.Count == 0)
            {
                LogCrossFaceParallelLinePairDiagnostics(
                    linesA, linesB, expectedFaceDistM);
                if (TryDrawFaceEdgeLinesToViewSketch(swApp, swModel, view, linesA, linesB, out var drawn, out var drawFail))
                    Console.WriteLine($"  [线—线] 无可用平行棱对，已将 {drawn} 条棱线画入草图（含全部 ∥折弯轴棱）");
                else if (!string.IsNullOrEmpty(drawFail))
                    Console.WriteLine($"  [线—线] 画棱入草图失败：{drawFail}");
                failReason = pairs.Count == 0 &&
                             nodeInternalCtx != null &&
                             IsNodeInternalNormalPositionPairPlaced(nodeIndex, outerFirst, faceB)
                    ? "同法向位置面在同轴折弯已标注"
                    : "两面无平行棱对可标线—线";
                return false;
            }

            BendDimLogVerbose(
                $"  [线—线] 平行棱对 {pairs.Count} 组（优先 ⊥↔⊥，有 ExpectedFaceDistM 时按面距容差匹配）");

            string? lastFail = null;
            for (int i = 0; i < pairs.Count; i++)
            {
                var (pickA, pickB, lineSepM, tier) = pairs[i];
                string tierTag = tier switch { 0 => "∥↔∥", 1 => "⊥↔⊥", _ => "混" };
                BendDimLogVerbose(
                    $"  [线—线尝试#{i + 1}/{pairs.Count}] {tierTag} · 两线距≈{lineSepM * 1000:F1}mm");

                if (TryCreateFaceEdgeLinesSketchAndBetweenLinesDimension(
                        swApp, swModel, view, linesA, linesB, pickA, pickB, lineSepM,
                        ref textStaggerM, out var attemptFail, logTag: logTag,
                        registerUniqueMeasure: !skipGlobalMeasureDedup, bendAxis: bendAxis,
                        leaderHint: leaderHint))
                {
                    RecordNodeInternalNormalPositionPair(nodeIndex, outerFirst, faceB);
                    LogStepBandFaceEdgeLinesTable(faceA, faceB, linesA, linesB, pickA, pickB, lineSepM);
                    BendDimLogVerbose(
                        $"  [{logTag}] 草图线—线（A L={pickA.LenM * 1000:F1}mm ↔ B L={pickB.LenM * 1000:F1}mm · 两线距≈{lineSepM * 1000:F1}mm）");
                    return true;
                }

                string? edgeRayFail = null;
                if (pickA.Edge != null && pickB.Edge != null &&
                    TryAddExplicitEdgeLineLineDimension(
                        swApp, swModel, view, faceA, pickA.Edge, faceB, pickB.Edge, lineSepM,
                        ref textStaggerM, out edgeRayFail, logTag,
                        skipGlobalMeasureDedup: skipGlobalMeasureDedup, bendAxis: bendAxis,
                        nodeIndex: nodeInternalCtx?.NodeIndex ?? -1))
                {
                    RecordNodeInternalNormalPositionPair(nodeIndex, outerFirst, faceB);
                    LogStepBandFaceEdgeLinesTable(faceA, faceB, linesA, linesB, pickA, pickB, lineSepM);
                    return true;
                }

                lastFail = !string.IsNullOrEmpty(edgeRayFail) ? edgeRayFail : attemptFail;
                if (!string.IsNullOrEmpty(lastFail))
                    BendDimLogVerbose($"  [线—线尝试#{i + 1}] 失败: {lastFail}");
            }

            string? rayFail = null;
            // SelectByRay 回退始终用 BREP 面距校验（0.1 mm）；勿把首个平行棱线距（如 536 mm）当作期望
            double rayExpectedM = expectedFaceDistM;

            if (nodeInternalCtx != null && bendAxis != null &&
                !double.IsNaN(rayExpectedM) && rayExpectedM > 1e-6 &&
                TryNodeInternalFirstSecondarySelectByRayFallback(
                    swApp, swModel, view, faceA, faceB, linesA, linesB, rayExpectedM, bendAxis,
                    ref textStaggerM, out rayFail, skipGlobalMeasureDedup, logTag))
            {
                RecordNodeInternalNormalPositionPair(nodeIndex, outerFirst, faceB);
                Console.WriteLine(
                    $"  [{logTag}] 草图线—线失败后已用 SelectByRay（面距≈{rayExpectedM * 1000:F1}mm）");
                return true;
            }

            failReason = !string.IsNullOrEmpty(rayFail) ? rayFail : (lastFail ?? "全部平行棱对建尺失败");
            return false;
        }

        static bool TryNodeInternalFirstSecondarySelectByRayFallback(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            IReadOnlyList<FaceEdgeLineInfo> linesA,
            IReadOnlyList<FaceEdgeLineInfo> linesB,
            double expectedFaceDistM,
            double[] bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup,
            string logTag)
        {
            failReason = "";
            var edgesA = linesA.Where(l => l.Edge != null).Select(l => l.Edge).Distinct().ToList();
            var edgesB = linesB.Where(l => l.Edge != null).Select(l => l.Edge).Distinct().ToList();

            // 优先外一级⊥棱中点（如实测 40 mm）；BREP 内一级面距（≈37 mm）的 ParallelPlane 拾取易误标
            if (edgesA.Count > 0 && edgesB.Count > 0 &&
                TryAddHiddenEdgesMidpointsPointToPointDimension(
                    swApp, swModel, view, faceA, edgesA, faceB, edgesB, expectedFaceDistM,
                    ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxis,
                    allowParallelPlaneFallback: true, logTag: logTag + "·棱中点SelectByRay"))
                return true;

            if (TryAddParallelPlanePointToPointByEdgeMidpointSelectByRay(
                    swApp, swModel, view, faceA, faceB, expectedFaceDistM, bendAxis, ref textStaggerM,
                    out failReason, logTag + "·⊥棱SelectByRay", skipGlobalMeasureDedup))
                return true;

            return false;
        }

        /// <summary>台阶带一级—二级：两面棱线全画入草图，标两根平行线之间的线距（无期望面距）。</summary>
        static bool TryAddStepBandSketchPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup,
            string logTag,
            Face? guideFace = null)
        {
            _ = expectedDistM;
            _ = guideFace;
            return TryAddCrossFaceSketchLineLineDimension(
                swApp, swModel, view, faceA, faceB, bendAxis, ref textStaggerM,
                out failReason, skipGlobalMeasureDedup, logTag);
        }

        static bool TryAddParallelPlaneFacePointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            string logTag = "平行面约束点—点",
            double[]? bendAxis = null,
            bool tryEdgeMidpointsFirst = true,
            bool allowNeighborEdgeFallback = true,
            Face? guideFace = null)
        {
            failReason = "";
            // tryEdgeMidpointsFirst：由边—边主路径调用；节点间/回退路径应传 false，直接面点 SelectByRay
            if (!tryEdgeMidpointsFirst)
                allowNeighborEdgeFallback = false;

            if (!TryGetParallelPlaneDimensionAnchorPoints(
                    faceA, faceB, expectedDistM, bendAxis, out var pa, out var pb, swApp, view, guideFace) ||
                pa == null || pb == null)
            {
                failReason = "平行面拾取点无效(⊥折弯轴棱中点)";
                return false;
            }

            double anchorSep = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, pa, pb, faceA, faceB, bendAxis, expectedDistM);
            BendDimLogVerbose(
                $"  [平行面⊥棱中点] A({pa[0] * 1000:F1},{pa[1] * 1000:F1},{pa[2] * 1000:F1}) → B({pb[0] * 1000:F1},{pb[1] * 1000:F1},{pb[2] * 1000:F1}) · 沿测量方向{anchorSep * 1000:F2}mm · 期望{expectedDistM * 1000:F2}mm");

            // 一级—二级：不用草图双点（易沿面法向偏）；走 SelectByRay / 邻棱 / 线—线
            bool nodeInternalStep = logTag.StartsWith("一级—二级", StringComparison.Ordinal);
            bool interNodePair = BendDimLogTagForbidsInterNodeSketchPoints(logTag);
            // 约 90° 节点间（含边—边回退）：不建草图点/双点，走线—线 / SelectByRay / 边—边
            bool preferSketch = bendAxis != null && IsStepBandDistanceM(expectedDistM) &&
                                !tryEdgeMidpointsFirst && !nodeInternalStep && !interNodePair;
            if (expectedDistM > 1e-6 &&
                !AreModelPointsPlausibleForHiddenFallback(
                    pa, pb, expectedDistM, out _, swApp, view, faceA, faceB, bendAxis, interNodePair) &&
                !preferSketch)
            {
                failReason = $"拾取点距{anchorSep * 1000:F1}mm与期望面距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            if (tryEdgeMidpointsFirst &&
                TryAddDimensionViaNearestEdgesToAnchorPoints(
                    swApp, swModel, view, faceA, faceB, pa, pb, expectedDistM, ref textStaggerM, out failReason,
                    skipGlobalMeasureDedup, logTag + "·邻棱", bendAxis))
            {
                Console.WriteLine($"  [{logTag}] 已用拾取点邻棱中点边—边（面距≈{expectedDistM * 1000:F1}mm）");
                return true;
            }

            string? skFail = null;
            if (preferSketch &&
                TryCreateTwoSketchPointsThenPointToPointDimension(
                    swApp, swModel, view, pa, pb, ref textStaggerM, out skFail,
                    finalizeExpectedDistM: expectedDistM, logTag: logTag + "·草图双点",
                    registerUniqueMeasure: !skipGlobalMeasureDedup))
            {
                Console.WriteLine($"  [{logTag}] 已用草图双点（面距≈{expectedDistM * 1000:F1}mm）");
                return true;
            }

            // ⊥折弯轴棱中点 + SelectByRay 选两点（勿建草图点，避免视图出现斜向参照线）
            if (!tryEdgeMidpointsFirst && bendAxis != null &&
                TryAddParallelPlanePointToPointByEdgeMidpointSelectByRay(
                    swApp, swModel, view, faceA, faceB, expectedDistM, bendAxis, ref textStaggerM, out failReason,
                    logTag, skipGlobalMeasureDedup))
                return true;

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pa, faceA, false, out failReason))
                {
                    if (preferSketch &&
                        TryCreateTwoSketchPointsThenPointToPointDimension(
                            swApp, swModel, view, pa, pb, ref textStaggerM, out skFail,
                            finalizeExpectedDistM: expectedDistM, logTag: logTag + "·面点SelectByRay失败后草图双点",
                            registerUniqueMeasure: !skipGlobalMeasureDedup))
                    {
                        Console.WriteLine($"  [{logTag}] 面点SelectByRay失败，已用草图双点");
                        return true;
                    }

                    return false;
                }

                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pb, faceB, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    if (preferSketch &&
                        TryCreateTwoSketchPointsThenPointToPointDimension(
                            swApp, swModel, view, pa, pb, ref textStaggerM, out skFail,
                            finalizeExpectedDistM: expectedDistM, logTag: logTag + "·面点SelectByRay失败后草图双点",
                            registerUniqueMeasure: !skipGlobalMeasureDedup))
                    {
                        Console.WriteLine($"  [{logTag}] 面点SelectByRay失败，已用草图双点");
                        return true;
                    }

                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y,
                        BendDimLeaderHint.ForFaces(faceA, faceB)))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!FinalizeCreatedDimension(
                        swModel, added, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSep,
                        registerUniqueMeasure: !skipGlobalMeasureDedup))
                {
                    swModel.ClearSelection2(true);
                    if (allowNeighborEdgeFallback &&
                        TryAddDimensionViaNearestEdgesToAnchorPoints(
                            swApp, swModel, view, faceA, faceB, pa, pb, expectedDistM, ref textStaggerM,
                            out failReason, skipGlobalMeasureDedup, logTag + "·面点失败回退邻棱", bendAxis))
                    {
                        Console.WriteLine($"  [{logTag}] 面点测量异常，已回退拾取点邻棱边—边");
                        return true;
                    }

                    if (preferSketch &&
                        TryCreateTwoSketchPointsThenPointToPointDimension(
                            swApp, swModel, view, pa, pb, ref textStaggerM, out skFail,
                            finalizeExpectedDistM: expectedDistM, logTag: logTag + "·面点失败后草图双点",
                            registerUniqueMeasure: !skipGlobalMeasureDedup))
                    {
                        Console.WriteLine($"  [{logTag}] 面点Finalize失败后已用草图双点");
                        return true;
                    }

                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
        static bool TryAddFirstSecondaryFacePointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face firstFace,
            Face secFace,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason)
        {
            failReason = "";
            double[]? pa;
            double[]? pb;
            if (ArePlanesParallelWithinTolerance(firstFace, secFace, ParallelPlaneToleranceDeg) &&
                TryGetParallelPlaneDimensionAnchorPoints(
                    firstFace, secFace, expectedDistM, null, out pa, out pb, swApp, view) &&
                pa != null && pb != null)
            {
                // 平行面：用法向拾取点对
            }
            else
            {
                pa = GetFaceRepresentativePoint(firstFace);
                pb = GetFaceRepresentativePoint(secFace);
            }

            if (pa == null || pb == null)
            {
                failReason = "面代表点无效";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pa, firstFace, false, out failReason))
                    return false;

                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pb, secFace, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y,
                        BendDimLeaderHint.ForFaces(firstFace, secFace)))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    failReason = "AddDimension2返回空";
                    return false;
                }

                bool ok = FinalizeCreatedDimension(
                    swModel, added, expectedDistM, "一级—二级面点", x, y, out failReason);
                swModel.ClearSelection2(true);
                return ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face firstFace,
            Face secFace,
            string pairKey,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            out string? failReason)
        {
            failReason = null;
            var attemptKey = GetFirstSecondaryFacePointAttemptKey(firstFace, secFace);
            if (dimensionedPairs.Contains(attemptKey))
            {
                failReason = "面点标注本命令已尝试过";
                return false;
            }

            if (TryAddFirstSecondaryFacePointToPointDimension(
                    swApp, swModel, view, firstFace, secFace, expectedDistM, ref textStaggerM, out var oneFail))
            {
                dimensionedPairs.Add(pairKey);
                dimensionedPairs.Add(attemptKey);
                dimensionedPairs.Add(GetFacePairKey(firstFace, secFace, FirstSecondaryFacePointDedupeLevel));
                return true;
            }

            dimensionedPairs.Add(attemptKey);
            failReason = oneFail;
            return false;
        }
        static bool TryNodeInnerFirstSecondaryInnerArcPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            int nodeIndex,
            Face firstFace,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) cand,
            List<Edge> edgeCandidates2,
            double[] xformData,
            ref BendDimPerpStaggerState textStaggerM,
            HashSet<string> dimensionedPairs,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            out string failDetail)
        {
            failDetail = "";
            if (BendNodeIsAbout90Degrees(node))
            {
                failDetail = "折弯角约90°不使用内弧中心标注";
                return false;
            }

            if (node.InnerCylinderFace != null)
            {
                var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, cand.secFace);
                if (!string.IsNullOrEmpty(arcAttemptKey) && dimensionedPairs.Contains(arcAttemptKey))
                {
                    failDetail = "内弧点二级本命令已尝试过";
                    return false;
                }

                var innerArcSecKey = GetFacePairKey(
                    node.InnerCylinderFace, cand.secFace, InnerArcPointSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(innerArcSecKey))
                {
                    failDetail = "内弧中点二级已标注";
                    return false;
                }
            }

            Edge visEdge2 = null;
            Edge modelEdge2Fallback = null;
            if (BendDimSelectByRayOnly)
            {
                foreach (var e2 in edgeCandidates2)
                {
                    if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                        continue;
                    if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e2, allowEdgeOnInView: true))
                        continue;
                    modelEdge2Fallback = e2;
                    break;
                }
            }
            else
            {
                foreach (var e2 in edgeCandidates2)
                {
                    if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                        continue;
                    visEdge2 = FindVisibleEdge(swApp, view, e2);
                    if (visEdge2 != null)
                    {
                        modelEdge2Fallback = e2;
                        break;
                    }
                }

                if (visEdge2 == null)
                {
                    foreach (var e2 in edgeCandidates2)
                    {
                        if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                            continue;
                        if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e2, allowEdgeOnInView: true))
                            continue;
                        modelEdge2Fallback = e2;
                        break;
                    }
                }
            }

            if (visEdge2 == null && modelEdge2Fallback == null)
            {
                failDetail = "二级无非边线棱可配内弧点";
                return false;
            }

            if (ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
                    node, firstFace, cand.sourceFirstFace, firstLevelFaces, secondaryFaces, dimensionedPairs))
            {
                failDetail = "镜像侧已边边一级二级跳过内弧对侧二级";
                return false;
            }

            bool ok = TryAddInnerArcCenterPointToSecondaryEdgeDimension(
                swApp, swModel, view, node, nodeIndex,
                firstFace, cand.secFace, visEdge2, modelEdge2Fallback, xformData, ref textStaggerM, out failDetail);

            if (node.InnerCylinderFace != null)
            {
                var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, cand.secFace);
                if (!string.IsNullOrEmpty(arcAttemptKey))
                    dimensionedPairs.Add(arcAttemptKey);
            }

            if (!ok)
                return false;

            dimensionedPairs.Add(cand.pairKey);
            if (node.InnerCylinderFace != null)
                dimensionedPairs.Add(GetFacePairKey(
                    node.InnerCylinderFace, cand.secFace, InnerArcPointSecondaryDedupeLevel));
            return true;
        }
        static bool TryAddSketchPointToVisibleEdgeDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hiddenFace,
            Edge? hiddenModelEdge,
            double[] modelAnchor,
            Face visibleFace,
            Edge? visibleDrawingEdge,
            Edge? visibleFaceModelEdge,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag = "面约束点—边",
            SketchPoint? anchorSketchPoint = null,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxisForMeasure = null,
            bool euclideanAnchorSeparation = false)
        {
            failReason = "";
            if (hiddenFace == null || visibleFace == null ||
                (visibleDrawingEdge == null && visibleFaceModelEdge == null))
            {
                failReason = "参数无效";
                return false;
            }

            if (modelAnchor == null || modelAnchor.Length < 3)
            {
                failReason = "锚点无效";
                return false;
            }

            double[]? visMid = null;
            if (visibleDrawingEdge != null)
            {
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, visibleDrawingEdge, out visMid) || visMid == null)
                {
                    failReason = "可见边锚点无效";
                    return false;
                }
            }
            else if (!TryGetEdgeDrawingAnchorModel(swApp, view, visibleFaceModelEdge, out visMid) || visMid == null)
            {
                failReason = "边线棱锚点无效";
                return false;
            }

            var leaderA = modelAnchor;
            if (hiddenModelEdge != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, hiddenModelEdge, out var hiddenMid) &&
                hiddenMid != null)
                leaderA = hiddenMid;

            Face? mFaceA = measureFaceA ?? hiddenFace;
            Face? mFaceB = measureFaceB ?? visibleFace;
            bool interNodeDirect = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            double anchorSepM = euclideanAnchorSeparation
                ? Distance3D(leaderA, visMid)
                : GetAnchorSeparationForFaceDistanceCheck(
                    swApp, view, leaderA, visMid, mFaceA, mFaceB, bendAxisForMeasure, expectedDistM);
            if (interNodeDirect &&
                expectedDistM > 1e-6 &&
                !IsSelectByRayFaceDistanceMatch(anchorSepM, expectedDistM))
            {
                failReason =
                    $"锚点距{anchorSepM * 1000:F1}mm与期望面距{expectedDistM * 1000:F1}mm不符(限{GetSelectByRayFaceDistanceSlackM() * 1000:F1}mm)";
                return false;
            }

            if (!interNodeDirect &&
                !AreModelPointsPlausibleForHiddenFallback(
                    leaderA, visMid, expectedDistM, out anchorSepM, swApp, view,
                    euclideanAnchorSeparation ? null : mFaceA,
                    euclideanAnchorSeparation ? null : mFaceB,
                    bendAxisForMeasure))
            {
                failReason = $"锚点距{anchorSepM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            if (!interNodeDirect &&
                visibleDrawingEdge != null &&
                anchorSepM > BendDimEdgePairShortEdgeMidSepThresholdM &&
                TryGetEdgeLineEndpointsModel(visibleDrawingEdge, out _, out _, out var visLen) &&
                visLen < anchorSepM * BendDimEdgePairShortEdgeMaxLenVsMidSep)
            {
                failReason =
                    $"可见棱过短(L={visLen * 1000:F1}mm)相对锚点距{anchorSepM * 1000:F1}mm，不宜标两面间距";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                bool okHidden;
                if (hiddenModelEdge != null)
                    okHidden = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, hiddenFace, hiddenModelEdge, false, out failReason);
                else if (anchorSketchPoint != null)
                    okHidden = TrySelectSketchPointInView(swModel, view, anchorSketchPoint, false, out failReason);
                else
                    okHidden = TrySelectModelPointOnFaceByRay(
                        swModel, swApp, view, modelAnchor, hiddenFace, false, out failReason);
                if (!okHidden)
                    return false;

                bool okVisible;
                if (visibleFaceModelEdge != null)
                    okVisible = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, visibleFace, visibleFaceModelEdge, true, out failReason);
                else if (visibleDrawingEdge != null)
                    okVisible = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, visibleFace, visibleDrawingEdge, true, out failReason);
                else
                    okVisible = false;
                if (!okVisible)
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, leaderA, visMid, ref textStaggerM, out var x, out var y,
                        BendDimLeaderHint.ForFaces(measureFaceA ?? hiddenFace, measureFaceB ?? visibleFace)))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? addedDimension = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!FinalizeCreatedDimension(
                        swModel, addedDimension, expectedDistM, logTag, x, y, out failReason,
                        anchorSeparationM: anchorSepM))
                {
                    swModel.ClearSelection2(true);
                    if (string.IsNullOrEmpty(failReason))
                        failReason = "AddDimension2返回空";
                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
        static bool TryAddInnerArcCenterPointToSecondaryEdgeDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            int nodeIndex,
            Face placementFirstFace,
            Face secondaryFace,
            Edge? visEdge2,
            Edge? modelEdge2OnSecondary,
            double[] xformData,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason)
        {
            failReason = "";
            if (node.InnerCylinderFace == null)
            {
                failReason = "无内圆柱面";
                return false;
            }

            if (BendNodeIsAbout90Degrees(node))
            {
                failReason = "折弯角约90°跳过内弧草图点路径";
                return false;
            }

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var modelCenter) || modelCenter == null)
            {
                failReason = "内弧中点计算失败";
                return false;
            }

            if (GetPlacement(placementFirstFace, xformData) == "none")
            {
                failReason = "放置方向无效";
                return false;
            }

            if (!TryCreateSketchPointAtModelInView(
                    swApp, swModel, view, modelCenter, "内弧中点—二级边", out var arcSketchPoint, out failReason) ||
                arcSketchPoint == null)
                return false;

            double expectedDistM = FaceToFaceDistance(node.InnerCylinderFace, secondaryFace, node.Axis);
            return TryAddSketchPointToVisibleEdgeDimension(
                swApp, swModel, view,
                node.InnerCylinderFace, null, modelCenter,
                secondaryFace, visEdge2, modelEdge2OnSecondary,
                expectedDistM,
                ref textStaggerM, out failReason,
                logTag: "内弧草图点—二级边",
                anchorSketchPoint: arcSketchPoint);
        }

        static bool TryAddInterNodeOuterFirstDimensionAtDistance(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face face1,
            Face face2,
            double faceDistM,
            double[]? axis,
            List<Edge> edgeCandidates1,
            List<Edge> edgeCandidates2,
            bool allowEdgeOnInView,
            IEnumerable<Face>? coplanarSpanAugmentFaces,
            bool skipGlobalMeasureDedup,
            string dbgCtx,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            double[]? bendCenterA = null,
            double[]? bendCenterB = null)
        {
            failReason = "";

            if (TryAddInterNodeOuterFirstSketchLineLineDimension(
                    swApp, swModel, view, face1, face2, faceDistM, axis, ref textStaggerM, out failReason,
                    skipGlobalMeasureDedup, bendCenterA, bendCenterB))
                return true;

            if (faceDistM >= InterNodeLargeVtxSpanMinM &&
                ArePlanesParallelWithinTolerance(face1, face2, ParallelPlaneToleranceDeg) &&
                axis != null &&
                TryAddParallelPlanePointToPointByEdgeMidpointSelectByRay(
                    swApp, swModel, view, face1, face2, faceDistM, axis, ref textStaggerM, out failReason,
                    "节点间·大跨距⊥棱SelectByRay", skipGlobalMeasureDedup))
                return true;

            if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                    swApp, swModel, view, face1, edgeCandidates1, face2, edgeCandidates2, faceDistM,
                    ref textStaggerM, out failReason, skipGlobalMeasureDedup, axis,
                    allowParallelPlaneFallback: false,
                    logTag: "节点间·外一级⊥棱中点SelectByRay"))
                return true;

            if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                    swApp, swModel, view, face1, face2,
                    edgeCandidates1, edgeCandidates2, ref textStaggerM, out failReason, out _,
                    allowEdgeOnInView: allowEdgeOnInView,
                    bendAxisForFaceDist: axis,
                    coplanarSpanAugmentFaces: coplanarSpanAugmentFaces,
                    skipGlobalMeasureDedup: skipGlobalMeasureDedup,
                    interNodeOuterFirstPair: true))
                return true;

            if (TryAddInterNodeDimensionViaRankedEdgeMidpoints(
                    swApp, swModel, view, face1, edgeCandidates1, face2, edgeCandidates2, faceDistM, axis,
                    ref textStaggerM, out failReason, skipGlobalMeasureDedup))
                return true;

            if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
                failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
            else if (string.IsNullOrEmpty(failReason))
                failReason = "非平行棱中点SelectByRay均未成功(约90°节点间不建草图点)";

            return false;
        }

        static bool TryAddDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            Face face1,
            Face face2,
            double[] axis,
            string level,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            out double placedDistM,
            bool allowEdgeOnInView = false,
            IEnumerable<Face> coplanarSpanAugmentFaces = null,
            bool skipGlobalMeasureDedup = false,
            BendNode? bendNodeA = null,
            BendNode? bendNodeB = null,
            string? interNodeDebugCtx = null,
            int interNodeNodeIndexA = -1,
            int interNodeNodeIndexB = -1)
        {
            failReason = "";
            placedDistM = 0;
            ExitDrawingSketchIfActive(swModel);

            string placement = GetPlacement(face1, xformData);
            if (placement == "none")
            {
                failReason = "放置方向无效";
                return false;
            }

            if (!ArePlanesParallelWithinTolerance(face1, face2, ParallelPlaneToleranceDeg))
            {
                failReason = "两面非法向平行";
                return false;
            }

            if (IsAbout90DegreesBetweenPlanes(face1, face2, RightAngleSkipToleranceDeg))
            {
                failReason = "两面夹角约90°不标注";
                return false;
            }

            double faceDistM = FaceToFaceDistanceInterNode(face1, face2, axis);
            bool interNodeOuterFirst = bendNodeA != null && bendNodeB != null;
            var edgeCandidates1 = new List<Edge>();
            var edgeCandidates2 = new List<Edge>();
            double[]? axisB = bendNodeB?.Axis ?? axis;
            if (interNodeOuterFirst)
            {
                if (bendNodeA != null)
                    edgeCandidates1.AddRange(CollectOuterFirstParallelFaceNonParallelEdges(
                        bendNodeA, face1, bendNodeA.Axis, swApp, view, allowEdgeOnInView));
                else
                    edgeCandidates1.AddRange(GetEdgesForDimension(
                        face1, axis, "一级面", false, swApp, view, allowEdgeOnInView));

                if (bendNodeB != null)
                    edgeCandidates2.AddRange(CollectOuterFirstParallelFaceNonParallelEdges(
                        bendNodeB, face2, axisB, swApp, view, allowEdgeOnInView));
                else
                    edgeCandidates2.AddRange(GetEdgesForDimension(
                        face2, axisB, level, false, swApp, view, allowEdgeOnInView));

                if (coplanarSpanAugmentFaces != null)
                {
                    CollectInterNodeNonParallelEdgeCandidates(
                        face1, bendNodeA, axis, coplanarSpanAugmentFaces, edgeCandidates1, swApp, view, allowEdgeOnInView);
                    CollectInterNodeNonParallelEdgeCandidates(
                        face2, bendNodeB, axisB, coplanarSpanAugmentFaces, edgeCandidates2, swApp, view, allowEdgeOnInView);
                }
            }
            else
            {
                edgeCandidates1.AddRange(
                    GetEdgesForDimension(face1, axis, "一级面", false, swApp, view, allowEdgeOnInView));
                edgeCandidates2.AddRange(
                    GetEdgesForDimension(face2, axis, level, false, swApp, view, allowEdgeOnInView));
            }

            if (bendNodeA != null)
                PruneEdgesOnInnerArcFirstLevelFaces(bendNodeA, face1, edgeCandidates1);
            if (bendNodeB != null)
                PruneEdgesOnInnerArcFirstLevelFaces(bendNodeB, face2, edgeCandidates2);
            // 节点间两外一级通常不共面邻接：勿按「邻面」整面剔除，否则 B 侧 ⊥ 短棱全无（如 659 上 L19）

            // 节点间：须用与圆柱轴不平行的棱中点 SelectByRay（勿顶点/草图点，尺寸才不平行）
            if (interNodeOuterFirst)
            {
                using (BendDimSelectByRayVisualScope.Push(-1, interNodeDebugCtx ?? "", $"节点间·{level}"))
                {
                string dbgCtx = interNodeDebugCtx ?? "外一级";
                _interNodeDedupeFaceContext = (face1, face2);
                try
                {
                    var distTryOrder = CollectInterNodeDistanceTryOrderM(face1, face2, axis);
                    if (distTryOrder.Count == 0)
                        distTryOrder.Add(faceDistM);

                    string? lastFail = null;
                    for (int distIdx = 0; distIdx < distTryOrder.Count; distIdx++)
                    {
                        double tryDistM = distTryOrder[distIdx];
                        if (distIdx > 0)
                        {
                            Console.WriteLine(
                                $"  [节点间面距重试] {dbgCtx} · 上一距 {distTryOrder[distIdx - 1] * 1000:F1}mm 未成功"
                                + $"（{lastFail}），改试 {tryDistM * 1000:F1}mm");
                        }

                        BendDimRecordInterNodeNonParallelEdgeMidpoints(
                            swApp, view, bendNodeA, bendNodeB, interNodeNodeIndexA, interNodeNodeIndexB, tryDistM, dbgCtx,
                            edgeCandidates1, edgeCandidates2);

                        BendDimLogVerbose(
                            $"  [节点间棱] {dbgCtx} · 非平行候选 A={edgeCandidates1.Count} B={edgeCandidates2.Count} · 面距{tryDistM * 1000:F2}mm");

                        if (TryAddInterNodeOuterFirstDimensionAtDistance(
                                swApp, swModel, view, face1, face2, tryDistM, axis,
                                edgeCandidates1, edgeCandidates2, allowEdgeOnInView, coplanarSpanAugmentFaces,
                                skipGlobalMeasureDedup, dbgCtx, ref textStaggerM, out failReason,
                                bendNodeA?.Center, bendNodeB?.Center))
                        {
                            placedDistM = tryDistM;
                            return true;
                        }

                        lastFail = failReason;
                    }

                    failReason = lastFail ?? "节点间各面距候选均未成功";
                    return false;
                }
                finally
                {
                    _interNodeDedupeFaceContext = null;
                }
                }
            }

            if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
            {
                failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
                return false;
            }

            if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                    swApp, swModel, view, face1, face2,
                    edgeCandidates1, edgeCandidates2, ref textStaggerM, out failReason, out _,
                    allowEdgeOnInView: allowEdgeOnInView,
                    bendAxisForFaceDist: axis,
                    coplanarSpanAugmentFaces: coplanarSpanAugmentFaces,
                    skipGlobalMeasureDedup: skipGlobalMeasureDedup,
                    interNodeOuterFirstPair: false))
                return true;

            return false;
        }

    }
}