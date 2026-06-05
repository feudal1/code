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
                            dimTypeStr = dim.GetType().ToString();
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

        static int GetMeasureValueBucket(double measuredM) =>
            (int)Math.Round(measuredM / BendDimDuplicateMeasureBucketM);

        static void RecordInterNodeMeasureAttempt(double distM, double areaAMm2, double areaBMm2)
        {
            _interNodeAttemptedMeasures ??= new List<(double distM, double areaAMm2, double areaBMm2)>();
            _interNodeAttemptedMeasures.Add((distM, areaAMm2, areaBMm2));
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

        /// <summary>节点内草图线—线：面积对已在节点间标过则整对跳过（不要求线距与 BREP 面距一致）。</summary>
        static bool IsFacePairUsedInInterNodeMeasure(Face faceA, Face faceB)
        {
            if (_interNodeAttemptedMeasures == null || _interNodeAttemptedMeasures.Count == 0)
                return false;
            double a1 = GetFaceAreaMm2(faceA);
            double a2 = GetFaceAreaMm2(faceB);
            foreach (var t in _interNodeAttemptedMeasures)
            {
                if (AreasMatchCrossPairMm2(a1, a2, t.areaAMm2, t.areaBMm2))
                    return true;
            }

            return false;
        }

        static string GetSortedAreaPairKeyMm2(double areaAMm2, double areaBMm2)
        {
            if (areaAMm2 > areaBMm2)
                (areaAMm2, areaBMm2) = (areaBMm2, areaAMm2);
            return $"{areaAMm2:F2}|{areaBMm2:F2}";
        }

        static bool IsNodeInternalLineLineAreaPairPlaced(Face faceA, Face faceB)
        {
            if (_placedNodeInternalLineLineAreaPairKeys == null)
                return false;
            return _placedNodeInternalLineLineAreaPairKeys.Contains(
                GetSortedAreaPairKeyMm2(GetFaceAreaMm2(faceA), GetFaceAreaMm2(faceB)));
        }

        static void RecordNodeInternalLineLineAreaPair(Face faceA, Face faceB)
        {
            _placedNodeInternalLineLineAreaPairKeys ??= new HashSet<string>();
            _placedNodeInternalLineLineAreaPairKeys.Add(
                GetSortedAreaPairKeyMm2(GetFaceAreaMm2(faceA), GetFaceAreaMm2(faceB)));
        }

        /// <summary>节点内草图线—线：勿重复节点间已标面距/面积对。</summary>
        static bool ShouldSkipNodeInternalSketchLineLineDimension(
            Face outerFirstFace,
            Face secondaryFace,
            double lineSepM,
            BendDimNodeInternalLineLineContext? ctx)
        {
            if (IsNodeInternalLineLineAreaPairPlaced(outerFirstFace, secondaryFace))
                return true;

            if (IsFacePairUsedInInterNodeMeasure(outerFirstFace, secondaryFace))
                return true;

            if (lineSepM > 1e-9 && TertiaryMatchesInterNodeAttempt(outerFirstFace, secondaryFace, lineSepM))
                return true;

            if (ctx == null)
                return false;

            var byNode = ctx.InterNodeUsedOuterFirstByNode;
            var reservations = ctx.InterNodeFaceReservations;
            if (byNode != null &&
                reservations != null &&
                IsOuterFirstFaceUsedInInterNodeOnBend(byNode, ctx.NodeIndex, outerFirstFace))
            {
                foreach (var res in reservations)
                {
                    if (res.NodeIndex != ctx.NodeIndex || !IsSameFace(res.Face, outerFirstFace))
                        continue;
                    if (lineSepM <= 1e-9)
                        continue;
                    double slack = GetDimensionMatchSlackM(Math.Max(res.DistM, lineSepM));
                    if (Math.Abs(res.DistM - lineSepM) <= slack)
                        return true;
                }
            }

            return false;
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

            try
            {
                drawingDoc.EditUndo2(1);
                return true;
            }
            catch
            {
                // ignored
            }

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

            Console.WriteLine("[benddim] 警告: 误建尺寸未能撤销/删除，请手动删除图纸上残留尺寸");
            return false;
        }
        /// <summary>节点间建尺 logTag（仍须校验实测与期望面距；内弧中心草图点等非此列）。</summary>
        static bool BendDimIsInterNodeDirectPlaceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间·", StringComparison.Ordinal);

        /// <summary>
        /// 节点间 90° 平行面距：面点 SelectByRay 建尺，不建棱中点/面间草图点。
        /// 非 90° 内弧中心仍走 <see cref="TryCreateSketchPointAtModelInView"/> / 内弧草图双点。
        /// </summary>
        static bool BendDimIsInterNodeParallelFaceNoSketchLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间·平行面", StringComparison.Ordinal);

        /// <summary>节点内草图线—线：只校验 SW 实测与两棱线距一致，不算法向面距期望。</summary>
        static bool BendDimIsNodeInternalLineLineLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("一级—二级", StringComparison.Ordinal) &&
            logTag.IndexOf("线—线", StringComparison.Ordinal) >= 0;

        static bool FinalizeCreatedDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedDistM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            double anchorSeparationM = 0,
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (BendDimIsInterNodeDirectPlaceLogTag(logTag))
            {
                if (TryGetDisplayDimensionSystemValueM(added, out var interMeasuredM))
                {
                    if (expectedDistM > 1e-5 &&
                        !IsDimensionValuePlausible(interMeasuredM, expectedDistM, out _))
                    {
                        bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                        IsDimensionValuePlausible(interMeasuredM, expectedDistM, out var why);
                        failReason =
                            $"测量{interMeasuredM * 1000:F1}mm与节点间面距{expectedDistM * 1000:F1}mm不符({why})";
                        Console.WriteLine(
                            $"[benddim {logTag}] 已丢弃: {failReason}" +
                            (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                        return false;
                    }

                    if (registerUniqueMeasure &&
                        !TryRegisterUniqueMeasureValue(interMeasuredM, out failReason))
                    {
                        TryRevertErroneousDimension(drawingDoc, added);
                        Console.WriteLine(
                            $"[benddim {logTag}] 已丢弃: {failReason}" +
                            "（撤销失败，图面可能仍残留该尺寸）");
                        return false;
                    }
                }

                LogCreatedDisplayDimension(added, logTag, leaderSheetX, leaderSheetY);
                return true;
            }

            if (BendDimIsNodeInternalLineLineLogTag(logTag))
            {
                if (TryGetDisplayDimensionSystemValueM(added, out var lineMeasuredM))
                {
                    if (IsNodeInternalLegSpanLineSeparationM(lineMeasuredM))
                    {
                        bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                        failReason = $"线—线实测{lineMeasuredM * 1000:F1}mm为腿长/跨距(≥{NodeInternalLinePairLegSpanMinM * 1000:F0}mm)";
                        Console.WriteLine(
                            $"[benddim {logTag}] 已丢弃: {failReason}" +
                            (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                        return false;
                    }

                    bool okLine = anchorSeparationM <= 1e-5 ||
                                  IsDimensionValuePlausible(lineMeasuredM, anchorSeparationM, out _);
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
            double expectedDistM,
            bool allowEdgeOnInView = false,
            bool isStepOrCrossBendPair = false,
            bool preferSpanEdge = false,
            double[]? bendAxis = null)
        {
            if (drawingEdge == null ||
                !TryGetEdgeLineEndpointsModel(drawingEdge, out _, out _, out var len3) ||
                !TryGetEdgeProjectionLengths(swApp, view, drawingEdge, out _, out var lenSheet2d))
                return -1e9;

            if (IsEdgeParallelToBendAxis(drawingEdge, bendAxis))
                return -1e9;

            bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, drawingEdge);
            if (edgeOn && !allowEdgeOnInView)
                return -1e9;

            double score = edgeOn
                ? Math.Min(len3 * 500.0, 40.0)
                : Math.Min(lenSheet2d * 500.0, 40.0);
            if (preferSpanEdge && expectedDistM > 1e-6)
            {
                if (len3 < expectedDistM * 0.35)
                    return -1e9;
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 80.0;
            }
            else if (expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM && !isStepOrCrossBendPair)
            {
                if (len3 < BendDimVisibleEdgeMinLenForLargePairM)
                    return -1e9;
                if (len3 > expectedDistM * BendDimVisibleEdgeMaxLenRatio)
                    score -= 120.0;
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 60.0;
            }
            else if (isStepOrCrossBendPair && expectedDistM > 1e-6)
            {
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 40.0;
            }

            return score;
        }

        static List<Edge> FilterAndOrderVisibleEdgesForPairDimension(
            ISldWorks swApp,
            View view,
            List<Edge> visibleDrawingEdges,
            double expectedDistM,
            bool allowEdgeOnInView = false,
            bool isStepOrCrossBendPair = false,
            bool preferSpanEdge = false,
            double[]? bendAxis = null)
        {
            return visibleDrawingEdges
                .Select(e => (e, score: ScoreVisibleEdgeForPairDimension(
                    swApp, view, e, expectedDistM, allowEdgeOnInView, isStepOrCrossBendPair, preferSpanEdge, bendAxis)))
                .Where(x => x.score > -1e8)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

    }
}