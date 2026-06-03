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
                try
                {
                    swModel.SketchManager.AddToDB = false;
                }
                catch
                {
                    // ignored
                }

                // 非 90° 走「视图草图建点」路径时，若未完全退出编辑草图或 AddToDB 残留为 true，后续边到边 AddDimension2 会全部失败
                for (int i = 0; i < 6; i++)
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
        static bool TryCreateTwoSketchPointsThenPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelA,
            double[] modelB,
            ref double textStaggerM,
            out string failReason,
            double? finalizeExpectedDistM = null,
            string logTag = "内弧草图双点",
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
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

                var fingerprintsBefore = GetSketchPointFingerprints((Sketch)view.GetSketch());
                swModel.SketchManager.InsertSketch(true);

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

                Sketch? activeSk = null;
                try
                {
                    activeSk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                SketchPoint? spA = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skA, retA, null, SketchPointPickSketchSpaceTolM);
                SketchPoint? spB = spA != null
                    ? ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, spA, SketchPointPickSketchSpaceTolM)
                    : ResolveCreatedSketchPointWhileSketchActive(
                        activeSk, fingerprintsBefore, skB, retB, null, SketchPointPickSketchSpaceTolM);

                swModel.SketchManager.InsertSketch(false);

                var vSketch = (Sketch)view.GetSketch();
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

                double expectedDistM = finalizeExpectedDistM ?? Distance3D(modelA, modelB);
                double anchorSepM = Distance3D(modelA, modelB);
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, modelA, modelB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    SelectSketchPointInView(spB, false, selData);
                    SelectSketchPointInView(spA, true, selData);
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
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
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
        static bool TryAddInterNodeOuterFirstVertexSketchDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false)
        {
            failReason = "";
            double dVtx = MinVertexSeparationBetweenFacesM(faceA, faceB, out var va, out var vb);
            if (va == null || vb == null || dVtx < 1e-6)
            {
                failReason = "外一级顶点对无效";
                return false;
            }

            double slack = Math.Max(GetDimensionMatchSlackM(expectedDistM), 0.002);
            if (expectedDistM > 1e-6 && Math.Abs(dVtx - expectedDistM) > slack)
            {
                failReason =
                    $"顶点距{dVtx * 1000:F2}mm与面距{expectedDistM * 1000:F2}mm不符";
                return false;
            }

            if (!TryCreateTwoSketchPointsThenPointToPointDimension(
                    swApp, swModel, view, va, vb, ref textStaggerM, out failReason,
                    finalizeExpectedDistM: expectedDistM,
                    logTag: "节点间·外一级顶点草图双点",
                    registerUniqueMeasure: !skipGlobalMeasureDedup))
                return false;

            Console.WriteLine(
                $"  [节点间·外一级顶点草图双点] 成功 · 面距≈{expectedDistM * 1000:F1}mm · 顶点3D≈{dVtx * 1000:F1}mm");
            return true;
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
            ref double textStaggerM,
            out string failReason,
            string logTag = "棱中点—棱",
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null)
        {
            failReason = "";
            bool interNodeDirect = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            var rankedPairs = new List<(Edge ea, Edge eb, double midSep, double sepErr)>();
            double slack = expectedDistM > 1e-6 ? GetDimensionMatchSlackM(expectedDistM) : BendDimMeasureMaxDeviationM;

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

                    double sepErr = interNodeDirect ? 0 : Math.Abs(midSep - expectedDistM);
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
            ref double textStaggerM,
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
            ref double textStaggerM,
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
            ref double textStaggerM,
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
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, edgesA, expectedDistM, bendAxis);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, edgesB, expectedDistM, bendAxis);
            if (orderedA.Count == 0 || orderedB.Count == 0)
                return false;

            double slack = expectedDistM > 1e-6 ? GetDimensionMatchSlackM(expectedDistM) : BendDimMeasureMaxDeviationM;
            double pairSlack = expectedDistM >= InterNodeLargeVtxSpanMinM
                ? Math.Max(slack, 0.015)
                : slack;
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
                    if (err > pairSlack)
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
            ref double textStaggerM,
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
            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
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
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y))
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
            catch (Exception ex)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TryGetParallelPlaneDimensionAnchorPoints(
            Face faceA,
            Face faceB,
            double expectedDistM,
            double[]? bendAxis,
            out double[]? pointOnA,
            out double[]? pointOnB,
            ISldWorks? swApp = null,
            View? view = null)
        {
            pointOnA = pointOnB = null;
            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;

            if (bendAxis != null && swApp != null && view != null &&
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

            if (TryPointToPlaneDistanceM(faceB, pointOnA, out var dPerp) && dPerp > 1e-9 &&
                (expectedDistM <= 1e-6 || Math.Abs(dPerp - expectedDistM) <= slack))
            {
                pointOnB = new[]
                {
                    pointOnA[0] + nx * dPerp,
                    pointOnA[1] + ny * dPerp,
                    pointOnA[2] + nz * dPerp
                };
                return true;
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
        static bool TryAddParallelPlaneFacePointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            string logTag = "平行面约束点—点",
            double[]? bendAxis = null,
            bool tryEdgeMidpointsFirst = true,
            bool allowNeighborEdgeFallback = true)
        {
            failReason = "";
            // tryEdgeMidpointsFirst：由边—边主路径调用；节点间/回退路径应传 false，直接面点 SelectByRay
            if (!tryEdgeMidpointsFirst)
                allowNeighborEdgeFallback = false;

            if (!TryGetParallelPlaneDimensionAnchorPoints(
                    faceA, faceB, expectedDistM, bendAxis, out var pa, out var pb, swApp, view) ||
                pa == null || pb == null)
            {
                failReason = "平行面拾取点无效(⊥折弯轴棱中点)";
                return false;
            }

            double anchorSep = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, pa, pb, faceA, faceB, bendAxis, expectedDistM);
            BendDimLogVerbose(
                $"  [平行面⊥棱中点] A({pa[0] * 1000:F1},{pa[1] * 1000:F1},{pa[2] * 1000:F1}) → B({pb[0] * 1000:F1},{pb[1] * 1000:F1},{pb[2] * 1000:F1}) · 沿测量方向{anchorSep * 1000:F2}mm · 期望{expectedDistM * 1000:F2}mm");

            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
            if (expectedDistM > 1e-6 &&
                !AreModelPointsPlausibleForHiddenFallback(
                    pa, pb, expectedDistM, out _, swApp, view, faceA, faceB, bendAxis, interNodePair))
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
                    return false;

                if (!TrySelectModelPointOnFaceByRay(swModel, swApp, view, pb, faceB, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y))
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

                    return false;
                }

                swModel.ClearSelection2(true);
                return true;
            }
            catch (Exception ex)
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
            ref double textStaggerM,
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
                        swApp, view, pa, pb, ref textStaggerM, out var x, out var y))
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
            catch (Exception ex)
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
            ref double textStaggerM,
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
            ref double textStaggerM,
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
            ref double textStaggerM,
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
                if (visibleDrawingEdge != null)
                    okVisible = TrySelectDrawingEdgeInView(swModel, view, visibleDrawingEdge, true, out failReason);
                else
                    okVisible = TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, visibleFace, visibleFaceModelEdge, true, out failReason);
                if (!okVisible)
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, leaderA, visMid, ref textStaggerM, out var x, out var y))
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
            catch (Exception ex)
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
            ref double textStaggerM,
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

        static bool TryAddDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            Face face1,
            Face face2,
            double[] axis,
            string level,
            ref double textStaggerM,
            out string failReason,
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
                string dbgCtx = interNodeDebugCtx ?? "外一级";
                BendDimRecordInterNodeNonParallelEdgeMidpoints(
                    swApp, view, bendNodeA, bendNodeB, interNodeNodeIndexA, interNodeNodeIndexB, faceDistM, dbgCtx,
                    edgeCandidates1, edgeCandidates2);

                Console.WriteLine(
                    $"  [节点间棱] {dbgCtx} · 非平行候选 A={edgeCandidates1.Count} B={edgeCandidates2.Count} · 面距{faceDistM * 1000:F2}mm");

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

                string planePtFail = "";
                if (ArePlanesParallelWithinTolerance(face1, face2, ParallelPlaneToleranceDeg) &&
                    TryAddParallelPlaneFacePointToPointDimension(
                        swApp, swModel, view, face1, face2, faceDistM, ref textStaggerM, out planePtFail,
                        skipGlobalMeasureDedup, "节点间·平行面点—点", axis, tryEdgeMidpointsFirst: false,
                        allowNeighborEdgeFallback: false))
                    return true;

                if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
                    failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
                else
                    failReason = !string.IsNullOrEmpty(planePtFail)
                        ? planePtFail
                        : (failReason.Length > 0 ? failReason : "非平行棱中点SelectByRay均未成功");

                return false;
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