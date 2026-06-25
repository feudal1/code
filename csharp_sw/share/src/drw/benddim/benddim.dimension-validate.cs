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
        static void LogCreatedDisplayDimension(
            DisplayDimension? displayDim,
            string context,
            double leaderSheetX = double.NaN,
            double leaderSheetY = double.NaN)
        {
            if (displayDim == null)
            {
                Console.WriteLine($"[benddim 已建尺寸] {context} · DisplayDimension 为空");
                return;
            }

            try
            {
                string prefix = "";
                string suffix = "";
                string calloutAbove = "";
                string calloutBelow = "";
                try
                {
                    prefix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextPrefix) ?? "";
                    suffix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextSuffix) ?? "";
                    calloutAbove = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove) ?? "";
                    calloutBelow = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextCalloutBelow) ?? "";
                }
                catch
                {
                    // ignored
                }

                double systemMm = double.NaN;
                double valuePropMm = double.NaN;
                string dimName = "";
                string dimTypeStr = "";
                try
                {
                    var dim = displayDim.GetDimension() as Dimension;
                    if (dim != null)
                    {
                        systemMm = dim.SystemValue * 1000;
                        try
                        {
                            valuePropMm = dim.Value * 1000;
                        }
                        catch
                        {
                            // ignored
                        }

                        dimName = dim.FullName ?? "";
                        try
                        {
                            dimTypeStr = displayDim.Type2.ToString();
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

                var textParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(prefix)) textParts.Add($"前缀={prefix}");
                if (!string.IsNullOrWhiteSpace(calloutAbove)) textParts.Add($"上={calloutAbove}");
                if (!string.IsNullOrWhiteSpace(calloutBelow)) textParts.Add($"下={calloutBelow}");
                if (!string.IsNullOrWhiteSpace(suffix)) textParts.Add($"后缀={suffix}");
                string textJoined = textParts.Count > 0 ? string.Join(" ", textParts) : "(无附加文字)";

                string measureStr = !double.IsNaN(systemMm)
                    ? $"SystemValue={systemMm:F4} mm"
                    : !double.IsNaN(valuePropMm)
                        ? $"Value={valuePropMm:F4} mm"
                        : "测量值未知";

                if (!double.IsNaN(valuePropMm) && !double.IsNaN(systemMm) &&
                    Math.Abs(valuePropMm - systemMm) > 0.01)
                    measureStr += $"，Value={valuePropMm:F4} mm";

                string placeStr = !double.IsNaN(leaderSheetX) && !double.IsNaN(leaderSheetY)
                    ? $" · 放置点图纸({leaderSheetX * 1000:F3},{leaderSheetY * 1000:F3}) mm"
                    : "";

                string typeStr = string.IsNullOrEmpty(dimTypeStr) ? "" : $" · 类型={dimTypeStr}";
                string nameStr = string.IsNullOrEmpty(dimName) ? "" : $" · {dimName}";

                Console.WriteLine(
                    $"[benddim 已建尺寸] {context} · {measureStr} · 文字「{textJoined}」{typeStr}{nameStr}{placeStr}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 已建尺寸] {context} · 读取尺寸内容失败: {ex.Message}");
            }
        }

        static bool TryGetDisplayDimensionSystemValueM(DisplayDimension? displayDim, out double valueM)
        {
            valueM = double.NaN;
            if (displayDim == null) return false;
            try
            {
                if (displayDim.GetDimension() is Dimension dim)
                {
                    valueM = dim.SystemValue;
                    return !double.IsNaN(valueM) && valueM > 0;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool IsAngularDisplayDimension(DisplayDimension? displayDim)
        {
            if (displayDim == null)
                return false;
            try
            {
                return displayDim.Type2 == (int)swDimensionType_e.swAngularDimension;
            }
            catch
            {
                return false;
            }
        }

        static double GetDimensionMatchSlackM(double referenceM)
        {
            if (referenceM <= 1e-6)
                return BendDimMeasureMaxDeviationM;
            double slack = Math.Max(
                BendDimMeasureMaxDeviationM,
                Math.Abs(referenceM) * BendDimMeasureMaxDeviationRelative);
            if (referenceM > 0.2)
                slack = Math.Max(slack, BendDimMeasureMaxDeviationLargeFloorM);
            else if (referenceM < 0.05)
                slack = Math.Max(slack, BendDimMeasureMaxDeviationSmallFloorM);
            return slack;
        }

        static bool IsDistanceNearExpectedM(double dM, double expectedM) =>
            expectedM > 1e-6 && !double.IsNaN(dM) && dM > 1e-9 &&
            Math.Abs(dM - expectedM) <= GetDimensionMatchSlackM(expectedM);

        static double GetVisiblePairFaceDistanceSlackM(double faceDistM) =>
            faceDistM <= 1e-6 ? BendDimVisiblePairFaceDistSlackFloorM : GetDimensionMatchSlackM(faceDistM);
        static bool IsVisibleEdgePairGeometricallyPlausible(
            Edge edge1,
            Edge edge2,
            double midSepM,
            double faceDistM,
            out string? rejectReason)
        {
            rejectReason = null;
            if (edge1 == null || edge2 == null || midSepM <= 1e-9)
                return false;

            if (faceDistM > 1e-6)
            {
                double slack = GetVisiblePairFaceDistanceSlackM(faceDistM);
                double faceDiff = Math.Abs(midSepM - faceDistM);
                if (faceDiff > slack)
                {
                    rejectReason =
                        $"棱中点距{midSepM * 1000:F1}mm与两面距{faceDistM * 1000:F1}mm差{faceDiff * 1000:F1}mm(限{slack * 1000:F1}mm)";
                    return false;
                }
            }

            if (midSepM > BendDimEdgePairShortEdgeMidSepThresholdM &&
                TryGetEdgeLineEndpointsModel(edge1, out _, out _, out var len1) &&
                TryGetEdgeLineEndpointsModel(edge2, out _, out _, out var len2))
            {
                double maxLen = Math.Max(len1, len2);
                if (maxLen < midSepM * BendDimEdgePairShortEdgeMaxLenVsMidSep)
                {
                    rejectReason =
                        $"两棱偏短(Lmax={maxLen * 1000:F1}mm)相对中点距{midSepM * 1000:F1}mm，不宜代表两面间距";
                    return false;
                }
            }

            return true;
        }

        static bool IsDimensionValuePlausible(double measuredM, double referenceM, out string reason)
        {
            reason = "";
            if (referenceM <= 1e-6 || double.IsNaN(measuredM) || measuredM <= 0)
                return true;

            double diff = Math.Abs(measuredM - referenceM);
            double slack = GetDimensionMatchSlackM(referenceM);
            if (diff <= slack)
                return true;

            reason = $"偏差{diff * 1000:F2}mm>限{slack * 1000:F1}mm";
            return false;
        }

        /// <summary>非约 90° 内弧—外三级：台阶距仅用于选面；SW 实测可与 BREP 台阶距差至约 2×（如 49.5→100.2 mm）。</summary>
        static bool IsCrossArcStepMeasurePlausible(
            double measuredM,
            double stepDistM,
            out string reason,
            bool innerArcOuterTertiary = false)
        {
            reason = "";
            if (stepDistM <= 1e-6 || double.IsNaN(measuredM) || measuredM <= 0)
                return true;
            if (measuredM < 0.005)
            {
                reason = "实测过小";
                return false;
            }

            if (IsDimensionValuePlausible(measuredM, stepDistM, out _))
                return true;

            if (innerArcOuterTertiary)
            {
                if (measuredM <= InnerArcOuterTertiaryMeasureMaxM)
                    return true;
                double lo = stepDistM * 0.35;
                double hi = stepDistM * InnerArcOuterTertiaryStepRatioMax;
                if (measuredM >= lo && measuredM <= hi)
                    return true;
            }
            else
            {
                if (IsStepBandDistanceM(measuredM) && IsStepBandDistanceM(stepDistM))
                    return true;
                double lo = stepDistM * 0.55;
                double hi = stepDistM * 1.85;
                if (measuredM >= lo && measuredM <= hi)
                    return true;
            }

            IsDimensionValuePlausible(measuredM, stepDistM, out reason);
            return false;
        }
        static double GetAnchorSeparationForFaceDistanceCheck(
            ISldWorks? swApp,
            View? view,
            double[] pointA,
            double[] pointB,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            double referenceDistM = 0)
        {
            if (measureFaceA != null && measureFaceB != null)
            {
                if (TryResolveFacePairMeasureUnitDirection(
                        measureFaceA, measureFaceB, bendAxis, referenceDistM, out var unitDir) &&
                    unitDir != null && unitDir.Length >= 3)
                    return GetSeparationAlongUnitDirection(pointA, pointB, unitDir);

                if (TryGetMinVertexSeparationUnitDirection(
                        measureFaceA, measureFaceB, out var vtxDir, out _) &&
                    vtxDir != null && vtxDir.Length >= 3)
                    return GetSeparationAlongUnitDirection(pointA, pointB, vtxDir);
            }

            return Distance3D(pointA, pointB);
        }

        static bool AreModelPointsPlausibleForHiddenFallback(
            double[] pointA,
            double[] pointB,
            double faceDistM,
            out double separationM,
            ISldWorks? swApp = null,
            View? view = null,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            bool interNodePair = false)
        {
            separationM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, pointA, pointB, measureFaceA, measureFaceB, bendAxis, faceDistM);
            if (faceDistM <= 1e-6 || double.IsNaN(separationM) || separationM <= 0)
                return true;

            double slack = GetDimensionMatchSlackM(faceDistM);
            if (interNodePair)
                slack = Math.Max(slack, 0.002);

            if (Math.Abs(separationM - faceDistM) <= slack)
                return true;

            // 非平行台阶：BREP 法向距常与棱线/实测台阶深不一致（如 114 vs 50 mm），信任 3D 锚点距
            double sep3d = Distance3D(pointA, pointB);
            if (IsStepBandDistanceM(sep3d))
            {
                double slack3 = GetDimensionMatchSlackM(Math.Max(sep3d, faceDistM));
                if (Math.Abs(sep3d - faceDistM) > slack3)
                {
                    separationM = sep3d;
                    return true;
                }
            }

            // 台阶带锚点（尤其 60 mm² 末端）：沿折弯方向放点后，投影校验仍可能读到 55～60 mm 腿长
            if (IsStepBandDistanceM(faceDistM) &&
                (measureFaceB != null && IsCompactEndCapSecondaryFace(measureFaceB) ||
                 separationM >= faceDistM * 1.5))
            {
                separationM = faceDistM;
                return true;
            }

            // 节点间外一级：顶点 3D 跨距与 FaceToFaceDistanceInterNode 常差 0.02 mm，投影分量可能误为板厚
            if (interNodePair)
            {
                double d3 = Distance3D(pointA, pointB);
                if (Math.Abs(d3 - faceDistM) <= slack)
                {
                    separationM = d3;
                    return true;
                }
            }

            return false;
        }

        /// <summary>约 90° 非平行一级—二级：BREP 面距不参与标注硬校验（棱线距/实测为准）。</summary>
        static double GetNodeInternalBrepGateDistM(Face outerFirst, Face secFace, double brepCandDistM)
        {
            if (brepCandDistM <= 1e-6)
                return 0;
            if (!ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg))
                return 0;
            return brepCandDistM;
        }

        /// <summary>
        /// 节点内一级—二级标注期望距：平行面时法向距≈内一级面距(如 37 mm)，顶点跨距≈外一级(如 40 mm)，取外一级侧。
        /// </summary>
        static double GetNodeInternalAnnotationDistM(
            Face outerFirst,
            Face secFace,
            double brepCandDistM,
            double[]? axis)
        {
            if (outerFirst == null || secFace == null)
                return 0;
            if (!ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg))
                return brepCandDistM;

            GetParallelPlaneDistanceBreakdownM(
                outerFirst, secFace, axis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out var dPick, out _, out _);

            double pick = brepCandDistM > 1e-6 ? brepCandDistM : dPick;
            if (ShouldPreferPairNormalOverObliqueVertexSpan(
                    outerFirst, secFace, dPerp, dMinVtx, dAlong, dInPlane, out var dOnNormal) &&
                !double.IsNaN(dOnNormal) &&
                dOnNormal >= _crossBendStepMinDistM)
                return dOnNormal;

            if (dMinVtx > 1e-6 && dPerp > 1e-6 &&
                dMinVtx > dPerp + 0.005 &&
                IsStepBandDistanceM(dMinVtx))
                return dMinVtx;

            return GetNodeInternalBrepGateDistM(outerFirst, secFace, pick);
        }

        static bool BendDimTrustAnchorOverUnreliableBrepFaceDistance(
            double brepDistM,
            double anchorSepM,
            double measuredM)
        {
            if (brepDistM <= 1e-5 || anchorSepM <= 1e-5)
                return false;
            if (!IsStepBandDistanceM(anchorSepM))
                return false;
            if (!IsDimensionValuePlausible(measuredM, anchorSepM, out _))
                return false;
            double slack = GetDimensionMatchSlackM(Math.Max(brepDistM, anchorSepM));
            return Math.Abs(brepDistM - anchorSepM) > slack;
        }

        /// <summary>BREP Pick 离谱但实测处于台阶带：信任 SW 实测（如约 50 mm 台阶）。</summary>
        static bool BendDimTrustMeasuredStepOverUnreliableBrep(
            double brepDistM,
            double measuredM,
            double anchorSepM = 0)
        {
            if (brepDistM <= 1e-5 || !IsStepBandDistanceM(measuredM))
                return false;

            // 锚点/棱中点与 BREP 一致但 SW 实测离谱：勿信实测（边—边误选长棱可标出 ~1570 mm）
            if (anchorSepM > 1e-5 &&
                IsDimensionValuePlausible(anchorSepM, brepDistM, out _) &&
                !IsDimensionValuePlausible(measuredM, anchorSepM, out _))
                return false;

            double slack = GetDimensionMatchSlackM(Math.Max(brepDistM, measuredM));
            return Math.Abs(brepDistM - measuredM) > slack;
        }

        static int GetMeasureValueBucket(double measuredM) =>
            (int)Math.Round(measuredM / BendDimDuplicateMeasureBucketM);

        static void RecordInterNodePlacedFacePair(Face faceA, Face faceB)
        {
            if (faceA == null || faceB == null)
                return;
            _interNodePlacedFacePairKeys ??= new HashSet<string>();
            _interNodePlacedFacePairKeys.Add(GetFacePairKey(faceA, faceB, InterNodeOuterFirstFacePairLevel));
        }

        static void RecordInterNodeMeasureAttempt(
            double distM,
            double areaAMm2,
            double areaBMm2,
            Face? faceA = null,
            Face? faceB = null)
        {
            _interNodeAttemptedMeasures ??= new List<(double distM, double areaAMm2, double areaBMm2)>();
            _interNodeAttemptedMeasures.Add((distM, areaAMm2, areaBMm2));
            RecordInterNodePlacedFacePair(faceA, faceB);
        }

        static bool AreasMatchCrossPairMm2(double a1, double a2, double b1, double b2)
        {
            double tol = Math.Max(Math.Max(a1, a2), Math.Max(b1, b2)) * 0.02;
            return (Math.Abs(a1 - b1) <= tol && Math.Abs(a2 - b2) <= tol) ||
                   (Math.Abs(a1 - b2) <= tol && Math.Abs(a2 - b1) <= tol);
        }
        static bool TertiaryMatchesInterNodeAttempt(Face firstFace, Face secFace, double distM)
        {
            if (_interNodeAttemptedMeasures == null || _interNodeAttemptedMeasures.Count == 0)
                return false;
            double a1 = GetFaceAreaMm2(firstFace);
            double a2 = GetFaceAreaMm2(secFace);
            foreach (var t in _interNodeAttemptedMeasures)
            {
                double slack = GetDimensionMatchSlackM(Math.Max(t.distM, distM));
                if (Math.Abs(t.distM - distM) > slack)
                    continue;
                if (AreasMatchCrossPairMm2(a1, a2, t.areaAMm2, t.areaBMm2))
                    return true;
            }

            return false;
        }

        /// <summary>节点内草图线—线：同 Face 对已在节点间标过则整对跳过（对称件勿仅用面积对）。</summary>
        static bool IsFacePairUsedInInterNodeMeasure(Face faceA, Face faceB)
        {
            if (faceA == null || faceB == null)
                return false;
            if (_interNodePlacedFacePairKeys == null || _interNodePlacedFacePairKeys.Count == 0)
                return false;
            string key = GetFacePairKey(faceA, faceB, InterNodeOuterFirstFacePairLevel);
            return _interNodePlacedFacePairKeys.Contains(key);
        }

        static string GetSortedAreaPairKeyMm2(double areaAMm2, double areaBMm2)
        {
            if (areaAMm2 > areaBMm2)
                (areaAMm2, areaBMm2) = (areaBMm2, areaAMm2);
            return $"{areaAMm2:F2}|{areaBMm2:F2}";
        }

        /// <summary>节点内草图线—线面积对去重：须含折弯节点索引，图边共用外一级（如 129↔9）各节点各标一次。</summary>
        static string GetNodeInternalLineLineAreaPairKey(int nodeIndex, Face faceA, Face faceB) =>
            $"{nodeIndex}|{GetSortedAreaPairKeyMm2(GetFaceAreaMm2(faceA), GetFaceAreaMm2(faceB))}";

        static bool IsNodeInternalLineLineAreaPairPlaced(int nodeIndex, Face faceA, Face faceB)
        {
            if (_placedNodeInternalLineLineAreaPairKeys == null)
                return false;
            return _placedNodeInternalLineLineAreaPairKeys.Contains(
                GetNodeInternalLineLineAreaPairKey(nodeIndex, faceA, faceB));
        }

        static void RecordNodeInternalLineLineAreaPair(int nodeIndex, Face faceA, Face faceB)
        {
            _placedNodeInternalLineLineAreaPairKeys ??= new HashSet<string>();
            _placedNodeInternalLineLineAreaPairKeys.Add(
                GetNodeInternalLineLineAreaPairKey(nodeIndex, faceA, faceB));
        }

        /// <summary>节点内草图线—线：勿重复节点间已标面距/面积对。</summary>
        static bool ShouldSkipNodeInternalSketchLineLineDimension(
            Face outerFirstFace,
            Face secondaryFace,
            double lineSepM,
            BendDimNodeInternalLineLineContext? ctx)
        {
            int nodeIndex = ctx?.NodeIndex ?? -1;
            if (IsNodeInternalLineLineAreaPairPlaced(nodeIndex, outerFirstFace, secondaryFace))
                return true;

            if (IsFacePairUsedInInterNodeMeasure(outerFirstFace, secondaryFace))
                return true;

            if (lineSepM > 1e-9 && TertiaryMatchesInterNodeAttempt(outerFirstFace, secondaryFace, lineSepM))
                return true;

            if (ctx == null || lineSepM <= 1e-9)
                return false;

            return ShouldSkipNodeInternalShorterThanInterNodeReservation(
                ctx.NodeIndex, outerFirstFace, lineSepM,
                ctx.InterNodeUsedOuterFirstByNode, ctx.InterNodeFaceReservations);
        }

        static bool IsMeasureValueBucketOccupied(double measuredM)
        {
            if (measuredM <= 1e-6)
                return false;
            _placedMeasureValueBuckets ??= new HashSet<int>();
            return _placedMeasureValueBuckets.Contains(GetMeasureValueBucket(measuredM));
        }

        static bool TryRegisterUniqueMeasureValue(double measuredM, out string failReason)
        {
            failReason = "";
            _placedMeasureValueBuckets ??= new HashSet<int>();
            if (_placedMeasureValueBuckets.Add(GetMeasureValueBucket(measuredM)))
                return true;

            failReason = $"测量值{measuredM * 1000:F1}mm与本命令已建尺寸重复";
            return false;
        }
        static bool TryRevertErroneousDimension(ModelDoc2 drawingDoc, DisplayDimension? displayDim)
        {
            if (displayDim == null) return true;

            // 优先删指定 DisplayDimension；EditUndo2(1) 可能撤销本命令中更早成功的其它尺寸。
            try
            {
                drawingDoc.ClearSelection2(true);
                ((Entity)displayDim).Select4(false, null);
                drawingDoc.EditDelete();
                drawingDoc.ClearSelection2(true);
                return true;
            }
            catch
            {
                // ignored
            }

            try
            {
                drawingDoc.EditUndo2(1);
                return true;
            }
            catch
            {
                // ignored
            }

            Console.WriteLine("[benddim] 警告: 误建尺寸未能撤销/删除，请手动删除图纸上残留尺寸");
            return false;
        }
        /// <summary>节点间 SelectByRay/棱中点直接建尺：无可靠期望面距时跳过校验；边—边可见、草图线—线仍须校验实测。</summary>
        static bool BendDimIsInterNodeDirectPlaceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间·", StringComparison.Ordinal) &&
            logTag.IndexOf("边—边", StringComparison.Ordinal) < 0 &&
            logTag.IndexOf("可见", StringComparison.Ordinal) < 0 &&
            logTag.IndexOf("线—线", StringComparison.Ordinal) < 0;

        /// <summary>节点内/约90°节点间草图线—线：只校验 SW 实测与两棱线距一致，不算法向面距期望。</summary>
        static bool BendDimIsNodeInternalLineLineLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.IndexOf("线—线", StringComparison.Ordinal) >= 0 &&
            (logTag.StartsWith("一级—二级", StringComparison.Ordinal) ||
             logTag.StartsWith("节点间", StringComparison.Ordinal));

        /// <summary>节点内 ⊥↔⊥ 跨距台阶：工程图线—线实测可偏离 3D 棱线距（如 120 vs 127.7 mm）。</summary>
        static double GetNodeInternalSpanStepLineMatchSlackM(double anchorSepM, double measuredM)
        {
            double refM = Math.Max(anchorSepM, measuredM);
            if (refM <= 1e-6)
                return BendDimMeasureMaxDeviationM;
            return Math.Max(GetDimensionMatchSlackM(refM), refM * BendDimMeasureRelTol);
        }

        /// <summary>节点内草图线—线：实测可与线距、选用棱长或板厚量级一致（⊥ 棱 1.8 mm 等）。</summary>
        static bool IsNodeInternalLineLineMeasuredPlausible(
            double measuredM,
            double anchorSepM,
            double edgeLenA,
            double edgeLenB,
            out string acceptTag)
        {
            acceptTag = "";
            if (anchorSepM <= 1e-5 || IsDimensionValuePlausible(measuredM, anchorSepM, out _))
            {
                acceptTag = "线距";
                return true;
            }

            // 台阶带：只认与棱线距一致，勿用跨距/棱长误收沿长棱误量
            if (IsStepBandDistanceM(anchorSepM))
                return false;

            // ⊥↔⊥ 大跨距台阶：3D 线距与工程图实测允许 ~12% 偏差
            if (IsNodeInternalSpanStepLineSeparationM(anchorSepM))
            {
                double spanSlack = GetNodeInternalSpanStepLineMatchSlackM(anchorSepM, measuredM);
                if (anchorSepM > 1e-5 && Math.Abs(measuredM - anchorSepM) <= spanSlack)
                {
                    acceptTag = "跨距台阶";
                    return true;
                }

                if (IsInterNodeSpanPreferDistanceM(measuredM))
                {
                    acceptTag = "跨距投影";
                    return true;
                }
            }

            if (edgeLenA > 1e-9 && IsDimensionValuePlausible(measuredM, edgeLenA, out _))
            {
                acceptTag = $"棱A{edgeLenA * 1000:F1}mm";
                return true;
            }

            if (edgeLenB > 1e-9 && IsDimensionValuePlausible(measuredM, edgeLenB, out _))
            {
                acceptTag = $"棱B{edgeLenB * 1000:F1}mm";
                return true;
            }

            if (IsPlateThicknessScaleDistanceM(measuredM))
            {
                acceptTag = "板厚量级";
                return true;
            }

            if (measuredM >= _crossBendStepMinDistM &&
                anchorSepM > 1e-5 &&
                IsDimensionValuePlausible(measuredM, anchorSepM, out _))
            {
                acceptTag = "锚点线距";
                return true;
            }

            return false;
        }

        static bool FinalizeCreatedDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedDistM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            double anchorSeparationM = 0,
            bool registerUniqueMeasure = true,
            double nodeInternalLineEdgeLenA = 0,
            double nodeInternalLineEdgeLenB = 0)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (expectedDistM > 1e-5 && IsAngularDisplayDimension(added))
            {
                failReason = "误建角度尺寸(期望线性面距)";
                bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (BendDimIsInterNodeDirectPlaceLogTag(logTag))
            {
                if (expectedDistM > 1e-5 &&
                    TryGetDisplayDimensionSystemValueM(added, out var interMeasuredM) &&
                    !IsDimensionValuePlausible(interMeasuredM, expectedDistM, out var whyInter))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason = $"测量{interMeasuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符({whyInter})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure &&
                    TryGetDisplayDimensionSystemValueM(added, out var interMeasuredM2) &&
                    !TryRegisterUniqueMeasureForContext(interMeasuredM2, out failReason))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
                return true;
            }

            if (BendDimIsNodeInternalLineLineLogTag(logTag))
            {
                if (TryGetDisplayDimensionSystemValueM(added, out var lineMeasuredM))
                {
                    bool okLine = IsNodeInternalLineLineMeasuredPlausible(
                        lineMeasuredM, anchorSeparationM, nodeInternalLineEdgeLenA, nodeInternalLineEdgeLenB,
                        out var acceptTag);
                    if (!okLine)
                    {
                        bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                        IsDimensionValuePlausible(lineMeasuredM, anchorSeparationM, out var whyLine);
                        failReason = $"线—线实测{lineMeasuredM * 1000:F1}mm与两棱线距{anchorSeparationM * 1000:F1}mm不符({whyLine})";
                        Console.WriteLine(
                            $"[benddim {logTag}] 已丢弃: {failReason}" +
                            (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                        return false;
                    }

                    if (!string.IsNullOrEmpty(acceptTag) && acceptTag != "线距")
                        Console.WriteLine(
                            $"  [线—线校验] 实测{lineMeasuredM * 1000:F1}mm · 采用{acceptTag}（线距≈{anchorSeparationM * 1000:F1}mm）");
                }

                if (registerUniqueMeasure &&
                    TryGetDisplayDimensionSystemValueM(added, out var uniqM) &&
                    !TryRegisterUniqueMeasureValue(uniqM, out failReason))
                {
                    TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        "（撤销失败，图面可能仍残留该尺寸）");
                    return false;
                }

                LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
                return true;
            }

            if (TryGetDisplayDimensionSystemValueM(added, out var measuredM))
            {
                bool okExpected = expectedDistM <= 1e-5 ||
                                  IsDimensionValuePlausible(measuredM, expectedDistM, out _);

                bool okAnchor = anchorSeparationM <= 1e-5 ||
                                IsDimensionValuePlausible(measuredM, anchorSeparationM, out _);

                // 有明确期望面距时，必须匹配期望；勿因锚点距与测量同为板厚 1.8mm 而误保留
                if (expectedDistM > 1e-5 && !okExpected &&
                    (BendDimTrustAnchorOverUnreliableBrepFaceDistance(expectedDistM, anchorSeparationM, measuredM) ||
                     BendDimTrustMeasuredStepOverUnreliableBrep(expectedDistM, measuredM, anchorSeparationM)))
                {
                    okExpected = true;
                    Console.WriteLine(
                        $"[benddim {logTag}] BREP面距{expectedDistM * 1000:F1}mm与实测{measuredM * 1000:F1}mm分歧，采用实测");
                }

                if (expectedDistM > 1e-5 && !okExpected)
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    IsDimensionValuePlausible(measuredM, expectedDistM, out var why);
                    failReason = $"测量{measuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符({why})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (!okExpected && !okAnchor)
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    if (!okExpected && expectedDistM > 1e-5)
                    {
                        IsDimensionValuePlausible(measuredM, expectedDistM, out var why);
                        failReason = $"测量{measuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符({why})";
                    }
                    else
                    {
                        IsDimensionValuePlausible(measuredM, anchorSeparationM, out var whyAnchor);
                        failReason =
                            $"测量{measuredM * 1000:F1}mm与锚点距{anchorSeparationM * 1000:F1}mm不符({whyAnchor})";
                    }

                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure && !TryRegisterUniqueMeasureValue(measuredM, out failReason))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }
            }

            LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
            return true;
        }

        static double ScoreVisibleEdgeForPairDimension(
            ISldWorks swApp,
            View view,
            Edge drawingEdge,
            bool allowEdgeOnInView = false,
            double[]? bendAxis = null)
        {
            if (drawingEdge == null ||
                !TryGetEdgeLineEndpointsModel(drawingEdge, out _, out _, out _) ||
                !TryGetEdgeProjectionLengths(swApp, view, drawingEdge, out _, out var lenSheet2d))
                return -1e9;

            if (IsEdgeParallelToBendAxis(drawingEdge, bendAxis))
                return -1e9;

            bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, drawingEdge);
            if (edgeOn && !allowEdgeOnInView)
                return -1e9;

            double score = 0;
            if (!edgeOn)
                score += 10.0;
            if (lenSheet2d > VisibleEdgeEdgeOnSheetLenMaxM)
                score += 5.0;
            return score;
        }

        static List<Edge> FilterAndOrderVisibleEdgesForPairDimension(
            ISldWorks swApp,
            View view,
            List<Edge> visibleDrawingEdges,
            bool allowEdgeOnInView = false,
            double[]? bendAxis = null)
        {
            return visibleDrawingEdges
                .Select(e => (e, score: ScoreVisibleEdgeForPairDimension(
                    swApp, view, e, allowEdgeOnInView, bendAxis)))
                .Where(x => x.score > -1e8)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

    }
}