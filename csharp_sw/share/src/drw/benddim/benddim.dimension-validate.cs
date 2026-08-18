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
            double leaderSheetY = double.NaN,
            double anchorAX = double.NaN,
            double anchorAY = double.NaN,
            double anchorBX = double.NaN,
            double anchorBY = double.NaN)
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

                NoteBendDimLeaderPlacement(
                    leaderSheetX, leaderSheetY, context, kept: true,
                    measureMm: !double.IsNaN(systemMm) ? systemMm : valuePropMm,
                    anchorAX: anchorAX, anchorAY: anchorAY,
                    anchorBX: anchorBX, anchorBY: anchorBY);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[benddim 已建尺寸] {context} · 读取尺寸内容失败: {ex.Message}");
            }
        }

        static void NoteBendDimLeaderPlacement(
            double leaderSheetX,
            double leaderSheetY,
            string context,
            bool kept,
            double measureMm = double.NaN,
            string? failReason = null,
            double anchorAX = double.NaN,
            double anchorAY = double.NaN,
            double anchorBX = double.NaN,
            double anchorBY = double.NaN)
        {
            if (double.IsNaN(leaderSheetX) || double.IsNaN(leaderSheetY))
                return;

            _bendDimLeaderPlacementMarks ??= new List<BendDimLeaderPlacementMark>();
            string brief = (context ?? "").Trim();
            if (brief.Length > 28)
                brief = brief.Substring(0, 28) + "…";
            string label = kept
                ? (!double.IsNaN(measureMm) ? $"放✓{measureMm:F0}" : "放✓")
                : (!string.IsNullOrWhiteSpace(failReason)
                    ? $"放×{failReason.Trim()}"
                    : "放×");
            if (label.Length > 22)
                label = label.Substring(0, 22) + "…";
            _bendDimLeaderPlacementMarks.Add(new BendDimLeaderPlacementMark
            {
                SheetX = leaderSheetX,
                SheetY = leaderSheetY,
                AnchorAX = anchorAX,
                AnchorAY = anchorAY,
                AnchorBX = anchorBX,
                AnchorBY = anchorBY,
                MeasureMm = measureMm,
                Label = string.IsNullOrEmpty(brief) ? label : $"{label}:{brief}",
                Kept = kept,
            });
        }

        static void AttachLastBendDimLeaderAnchors(
            double anchorAX, double anchorAY, double anchorBX, double anchorBY)
        {
            if (_bendDimLeaderPlacementMarks == null || _bendDimLeaderPlacementMarks.Count == 0)
                return;
            var mark = _bendDimLeaderPlacementMarks[_bendDimLeaderPlacementMarks.Count - 1];
            mark.AnchorAX = anchorAX;
            mark.AnchorAY = anchorAY;
            mark.AnchorBX = anchorBX;
            mark.AnchorBY = anchorBY;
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

        /// <summary>SelectByRay 建尺：实测须与法向位置面距一致，容差 0.0001 mm（勿用相对容差）。</summary>
        static double GetSelectByRayFaceDistanceSlackM() => BendDimMeasureMaxDeviationM;

        static bool IsSelectByRayFaceDistanceMatch(double measuredM, double expectedM)
        {
            if (expectedM <= 1e-6 || double.IsNaN(measuredM) || measuredM <= 0)
                return true;
            return Math.Abs(measuredM - expectedM) <= GetSelectByRayFaceDistanceSlackM();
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

            if (interNodePair)
            {
                double d3 = Distance3D(pointA, pointB);
                separationM = d3;
                return IsSelectByRayFaceDistanceMatch(d3, faceDistM);
            }

            double slack = GetDimensionMatchSlackM(faceDistM);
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

            return false;
        }

        /// <summary>约 90° 非平行一级—二级：无法向位置面距时不参与硬校验。</summary>
        static double GetNodeInternalBrepGateDistM(Face outerFirst, Face secFace, double brepCandDistM)
        {
            if (TryGetFacePairNormalAxisPositionDistanceM(outerFirst, secFace, out var d))
                return d;
            return 0;
        }

        /// <summary>节点内一级—二级标注期望距：同轴平行面用法向位置坐标差。</summary>
        static double GetNodeInternalAnnotationDistM(
            Face outerFirst,
            Face secFace,
            double brepCandDistM,
            double[]? axis)
        {
            if (TryGetFacePairNormalAxisPositionDistanceM(outerFirst, secFace, out var d))
                return d;
            return 0;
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

        /// <summary>同轴折弯轴：两平面主法向位置标签对（排序后）+ 折弯轴同轴组；无法解析法向位置时不参与去重。</summary>
        static string? TryGetNodeInternalNormalPositionPairKey(int nodeIndex, Face faceA, Face faceB)
        {
            if (nodeIndex < 0 || faceA == null || faceB == null)
                return null;
            string la = FormatFaceNormalAxisPositionLabel(faceA);
            string lb = FormatFaceNormalAxisPositionLabel(faceB);
            if (string.IsNullOrEmpty(la) || string.IsNullOrEmpty(lb))
                return null;
            if (string.Compare(la, lb, StringComparison.Ordinal) > 0)
                (la, lb) = (lb, la);
            int axisGroupRep = GetCoaxialBendAxisGroupRep(nodeIndex);
            return $"{axisGroupRep}|{la}|{lb}";
        }

        static bool IsNodeInternalNormalPositionPairPlaced(int nodeIndex, Face faceA, Face faceB)
        {
            string? key = TryGetNodeInternalNormalPositionPairKey(nodeIndex, faceA, faceB);
            return key != null &&
                   _placedNodeInternalNormalPositionPairKeys != null &&
                   _placedNodeInternalNormalPositionPairKeys.Contains(key);
        }

        static void RecordNodeInternalNormalPositionPair(int nodeIndex, Face faceA, Face faceB)
        {
            string? key = TryGetNodeInternalNormalPositionPairKey(nodeIndex, faceA, faceB);
            if (key == null)
                return;
            _placedNodeInternalNormalPositionPairKeys ??= new HashSet<string>();
            _placedNodeInternalNormalPositionPairKeys.Add(key);
        }

        /// <summary>节点内草图线—线：同轴折弯上同法向位置对已标，或法向轴与节点间占用一致（x/y/z 不分 ±）且面距≤节点间面距则跳过。</summary>
        static bool ShouldSkipNodeInternalSketchLineLineDimension(
            Face outerFirstFace,
            Face secondaryFace,
            double lineSepM,
            BendDimNodeInternalLineLineContext? ctx)
        {
            int nodeIndex = ctx?.NodeIndex ?? -1;
            if (IsNodeInternalNormalPositionPairPlaced(nodeIndex, outerFirstFace, secondaryFace))
                return true;

            if (ctx == null)
                return false;

            double faceDist = !double.IsNaN(ctx.ExpectedFaceDistM) && ctx.ExpectedFaceDistM > 1e-6
                ? ctx.ExpectedFaceDistM
                : lineSepM;
            return ShouldSkipNodeInternalShorterThanInterNodeReservation(
                nodeIndex, outerFirstFace, faceDist,
                ctx.InterNodeUsedOuterFirstByNode, ctx.InterNodeFaceReservations, secondaryFace);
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
        /// <summary>节点间 SelectByRay/棱中点直接建尺：实测须与 BREP 面距一致（0.0001 mm）；边—边可见、草图线—线走各自校验。</summary>
        static bool BendDimIsInterNodeDirectPlaceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间·", StringComparison.Ordinal) &&
            logTag.IndexOf("边—边", StringComparison.Ordinal) < 0 &&
            logTag.IndexOf("可见", StringComparison.Ordinal) < 0 &&
            logTag.IndexOf("线—线", StringComparison.Ordinal) < 0;

        /// <summary>凡 SelectByRay 建尺：实测须与传入的 BREP 期望面距一致（0.0001 mm），勿用棱线距/锚点距放宽。</summary>
        static bool BendDimIsSelectByRayStrictFaceDistanceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.IndexOf("SelectByRay", StringComparison.Ordinal) >= 0;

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
            double nodeInternalLineEdgeLenB = 0,
            double anchorAX = double.NaN,
            double anchorAY = double.NaN,
            double anchorBX = double.NaN,
            double anchorBY = double.NaN)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                NoteBendDimLeaderPlacement(
                    leaderSheetX, leaderSheetY, logTag, kept: false, failReason: failReason);
                return false;
            }

            bool kept = FinalizeCreatedDimensionCore(
                drawingDoc, added, expectedDistM, logTag, leaderSheetX, leaderSheetY,
                out failReason, anchorSeparationM, registerUniqueMeasure,
                nodeInternalLineEdgeLenA, nodeInternalLineEdgeLenB);
            if (!kept)
            {
                NoteBendDimLeaderPlacement(
                    leaderSheetX, leaderSheetY, logTag, kept: false, failReason: failReason);
            }
            else if (_bendDimLeaderPlacementMarks != null && _bendDimLeaderPlacementMarks.Count > 0)
            {
                var mark = _bendDimLeaderPlacementMarks[_bendDimLeaderPlacementMarks.Count - 1];
                mark.AnchorAX = anchorAX;
                mark.AnchorAY = anchorAY;
                mark.AnchorBX = anchorBX;
                mark.AnchorBY = anchorBY;
            }

            return kept;
        }

        static bool FinalizeCreatedDimensionCore(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedDistM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            double anchorSeparationM,
            bool registerUniqueMeasure,
            double nodeInternalLineEdgeLenA,
            double nodeInternalLineEdgeLenB)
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
                BendDimLogVerbose(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (BendDimIsSelectByRayStrictFaceDistanceLogTag(logTag))
            {
                if (expectedDistM > 1e-5 &&
                    TryGetDisplayDimensionSystemValueM(added, out var rayMeasuredM) &&
                    !IsSelectByRayFaceDistanceMatch(rayMeasuredM, expectedDistM))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason =
                        $"测量{rayMeasuredM * 1000:F1}mm与两面距{expectedDistM * 1000:F1}mm不符(限{GetSelectByRayFaceDistanceSlackM() * 1000:F1}mm)";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure &&
                    TryGetDisplayDimensionSystemValueM(added, out var rayMeasuredM2))
                {
                    if (BendDimIsInterNodeDirectPlaceLogTag(logTag))
                    {
                        if (!TryRegisterUniqueMeasureForContext(rayMeasuredM2, out failReason))
                        {
                            bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                            Console.WriteLine(
                                $"[benddim {logTag}] 已丢弃: {failReason}" +
                                (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                            return false;
                        }
                    }
                    else if (!TryRegisterUniqueMeasureValue(rayMeasuredM2, out failReason))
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

                // 有明确期望面距时，必须匹配期望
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