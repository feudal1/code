using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;

namespace tools
{
    public partial class benddim
    {
        /// <summary>平面面在模型/工程图视图中的法向与缩略信息。</summary>
        sealed class BendDimFaceViewFrame
        {
            public double AreaMm2;
            public double[] NormalModel = Array.Empty<double>();
            public double[] NormalView = Array.Empty<double>();
            public double Foreshorten;
            public bool IsEdgeOnInView;
        }

        /// <summary>两平行面配对的测量向量分解（配对法向 + 顶点向量投影）。</summary>
        sealed class BendDimFacePairMeasure
        {
            public double[] PairNormalModel = Array.Empty<double>();
            public double[] PairNormalView = Array.Empty<double>();
            public double DPerp;
            public double DMinVtx;
            public double DVtxOnPairNormal;
            public double DOblique;
            public double Foreshorten;
            public bool PreferPairNormalOverObliqueVtx;
        }

        static double[]? _bendDimModelToViewXform;
        static Dictionary<int, BendDimFaceViewFrame>? _faceViewFrames;
        static HashSet<string>? _placedInterNodeMeasureKeys;
        static (Face FaceA, Face FaceB)? _interNodeDedupeFaceContext;

        static void ResetBendDimFaceViewState(double[]? modelToViewXform)
        {
            _bendDimModelToViewXform = modelToViewXform;
            _faceViewFrames = new Dictionary<int, BendDimFaceViewFrame>();
            _placedInterNodeMeasureKeys = new HashSet<string>();
            _interNodeDedupeFaceContext = null;
        }

        static int GetFaceViewFrameKey(Face face)
        {
            if (face == null)
                return 0;
            return unchecked(face.GetHashCode() ^ (int)Math.Round(GetFaceAreaMm2(face)));
        }

        static double GetNormalForeshortenInView(double[] pairNormalModel, double[]? modelToViewXform)
        {
            if (pairNormalModel == null || pairNormalModel.Length < 3)
                return 0;
            if (!TryTransformModelDirectionToViewSpace(pairNormalModel, modelToViewXform ?? Array.Empty<double>(), out var nView))
                return 0;

            double len = Math.Sqrt(nView[0] * nView[0] + nView[1] * nView[1] + nView[2] * nView[2]);
            if (len < 1e-12)
                return 1;

            return Math.Abs(nView[2]) / len;
        }

        static bool TryBuildFaceViewFrame(Face face, out BendDimFaceViewFrame frame)
        {
            frame = new BendDimFaceViewFrame();
            if (face == null || !TryGetPlaneUnitNormal(face, out var nx, out var ny, out var nz))
                return false;

            frame.AreaMm2 = GetFaceAreaMm2(face);
            frame.NormalModel = new[] { nx, ny, nz };
            if (TryTransformModelDirectionToViewSpace(
                    frame.NormalModel, _bendDimModelToViewXform ?? Array.Empty<double>(), out var nView))
                frame.NormalView = nView;
            else
                frame.NormalView = Array.Empty<double>();

            frame.Foreshorten = GetNormalForeshortenInView(frame.NormalModel, _bendDimModelToViewXform);
            frame.IsEdgeOnInView = frame.Foreshorten > 0.999;
            return true;
        }

        static BendDimFaceViewFrame? GetOrCreateFaceViewFrame(Face face)
        {
            if (face == null)
                return null;
            _faceViewFrames ??= new Dictionary<int, BendDimFaceViewFrame>();
            int key = GetFaceViewFrameKey(face);
            if (_faceViewFrames.TryGetValue(key, out var cached))
                return cached;
            if (!TryBuildFaceViewFrame(face, out var frame))
                return null;
            _faceViewFrames[key] = frame;
            return frame;
        }

        static void PopulateBendNodesFaceViewFrames(IEnumerable<BendNode> nodes)
        {
            if (nodes == null)
                return;

            foreach (var node in nodes)
            {
                if (node == null)
                    continue;
                foreach (var f in node.FirstLevelFaces)
                    GetOrCreateFaceViewFrame(f);
                foreach (var f in node.OuterFirstLevelFaces)
                    GetOrCreateFaceViewFrame(f);
                foreach (var f in node.InnerFirstLevelFaces)
                    GetOrCreateFaceViewFrame(f);
                foreach (var item in node.SecondaryFaces)
                    GetOrCreateFaceViewFrame(item.face);
            }
        }

        static bool TryComputeFacePairParallelMeasure(
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            out BendDimFacePairMeasure measure)
        {
            measure = new BendDimFacePairMeasure();
            if (faceA == null || faceB == null)
                return false;

            GetParallelPlaneDistanceBreakdownM(
                faceA, faceB, bendAxis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out _, out var parallel, out _);
            if (!parallel)
                return false;

            if (!TryOrientPlaneNormalTowardFace(faceA, faceB, out var pairN))
                return false;

            measure.PairNormalModel = pairN;
            if (TryTransformModelDirectionToViewSpace(
                    pairN, _bendDimModelToViewXform ?? Array.Empty<double>(), out var pairView))
                measure.PairNormalView = pairView;

            measure.DPerp = dPerp;
            measure.DMinVtx = dMinVtx;
            measure.Foreshorten = GetNormalForeshortenInView(pairN, _bendDimModelToViewXform);
            measure.DVtxOnPairNormal = dPerp;

            if (MinVertexSeparationBetweenFacesM(faceA, faceB, out var onA, out var onB) > 1e-9 &&
                onA != null && onB != null)
            {
                measure.DVtxOnPairNormal = Math.Abs(Dot3(Subtract3(onB, onA), pairN));
                double obliqueSq = dMinVtx * dMinVtx - measure.DVtxOnPairNormal * measure.DVtxOnPairNormal;
                measure.DOblique = obliqueSq > 1e-12 ? Math.Sqrt(obliqueSq) : 0;
            }

            measure.PreferPairNormalOverObliqueVtx = ShouldPreferPairNormalOverObliqueVertexSpan(
                faceA, faceB, dPerp, dMinVtx, dAlong, dInPlane, measure.DOblique, measure.Foreshorten,
                measure.DVtxOnPairNormal);
            return true;
        }

        static bool ShouldPreferPairNormalOverObliqueVertexSpan(
            Face faceA,
            Face faceB,
            double dPerp,
            double dMinVtx,
            double dAlong,
            double dInPlane,
            double dOblique,
            double foreshorten,
            double dVtxOnPairNormal)
        {
            if (faceA == null || faceB == null || double.IsNaN(dPerp) || dPerp < _crossBendStepMinDistM)
                return false;

            // dPerp 为跨弧大跨距、配对法向投影为台阶深（如 133 mm vs 16 mm）：采台阶深
            if (dVtxOnPairNormal >= _crossBendStepMinDistM &&
                IsStepBandDistanceM(dVtxOnPairNormal) &&
                dPerp > dVtxOnPairNormal + 0.005 &&
                (dPerp >= InterNodeSpanPreferMinM || dPerp > dVtxOnPairNormal * 3.0) &&
                dAlong < 0.005 && dInPlane < 0.005)
                return true;

            if (dMinVtx <= dPerp + 0.005)
                return false;
            if (dOblique < 0.003)
                return false;

            // 板长向大跨距：顶点跨距沿折弯/面内可测时仍标腿长
            if (dMinVtx >= InterNodeLargeVtxSpanMinM &&
                (dAlong >= InterNodeSpanPreferMinM || dInPlane >= InterNodeSpanPreferMinM))
                return false;

            if (dVtxOnPairNormal < _crossBendStepMinDistM)
                return false;

            // 配对法向在视图里可标（edge-on），或斜距纯法向台阶（沿折弯/面内≈0）
            return foreshorten > 0.999 || (dAlong < 0.005 && dInPlane < 0.005);
        }

        static bool ShouldPreferPairNormalOverObliqueVertexSpan(
            Face faceA,
            Face faceB,
            double dPerp,
            double dMinVtx,
            double dAlong,
            double dInPlane,
            out double dOnPairNormal)
        {
            dOnPairNormal = double.NaN;
            if (!TryComputeFacePairParallelMeasure(faceA, faceB, null, out var m))
                return false;
            dOnPairNormal = m.DVtxOnPairNormal;
            return m.PreferPairNormalOverObliqueVtx;
        }

        static double SelectPreferredInterNodeStepDistanceM(
            Face? faceA,
            Face? faceB,
            double[]? bendAxis,
            double dPerp,
            double dAlong,
            double dInPlane,
            double dMinVtx,
            double dPicked)
        {
            if (faceA != null && faceB != null &&
                TryComputeFacePairParallelMeasure(faceA, faceB, bendAxis, out var pair) &&
                pair.PreferPairNormalOverObliqueVtx &&
                !double.IsNaN(pair.DVtxOnPairNormal) &&
                pair.DVtxOnPairNormal >= _crossBendStepMinDistM)
            {
                return pair.DVtxOnPairNormal;
            }

            return SelectPreferredInterNodeStepDistanceM(dPerp, dAlong, dInPlane, dMinVtx, dPicked);
        }

        static string FormatFacePairProjectionLog(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (!TryComputeFacePairParallelMeasure(faceA, faceB, bendAxis, out var m))
                return "";

            return $" · 配对法向投影{m.DVtxOnPairNormal * 1000:F1} 斜距{m.DOblique * 1000:F1} 视图缩略{m.Foreshorten:F3}"
                   + (m.PreferPairNormalOverObliqueVtx ? " · 采用配对法向" : "");
        }

        static string GetInterNodeMeasureDedupeKey(double areaAMm2, double areaBMm2, double measuredM) =>
            $"{GetSortedAreaPairKeyMm2(areaAMm2, areaBMm2)}|{GetMeasureValueBucket(measuredM)}";

        static bool IsInterNodeMeasureValueOccupied(Face? faceA, Face? faceB, double faceDistM)
        {
            if (faceA == null || faceB == null)
                return IsMeasureValueBucketOccupied(faceDistM);

            _placedInterNodeMeasureKeys ??= new HashSet<string>();
            string key = GetInterNodeMeasureDedupeKey(GetFaceAreaMm2(faceA), GetFaceAreaMm2(faceB), faceDistM);
            return _placedInterNodeMeasureKeys.Contains(key);
        }

        static bool TryRegisterUniqueInterNodeMeasureValue(
            double areaAMm2,
            double areaBMm2,
            double measuredM,
            out string failReason)
        {
            failReason = "";
            _placedInterNodeMeasureKeys ??= new HashSet<string>();
            string key = GetInterNodeMeasureDedupeKey(areaAMm2, areaBMm2, measuredM);
            if (_placedInterNodeMeasureKeys.Add(key))
                return true;

            failReason = $"测量值{measuredM * 1000:F1}mm与本命令已建尺寸重复";
            return false;
        }

        static bool TryRegisterUniqueMeasureForContext(double measuredM, out string failReason)
        {
            if (_interNodeDedupeFaceContext is { FaceA: { } fa, FaceB: { } fb })
                return TryRegisterUniqueInterNodeMeasureValue(
                    GetFaceAreaMm2(fa), GetFaceAreaMm2(fb), measuredM, out failReason);

            return TryRegisterUniqueMeasureValue(measuredM, out failReason);
        }

        static bool IsMeasureValueOccupiedForContext(double faceDistM)
        {
            if (_interNodeDedupeFaceContext is { FaceA: { } fa, FaceB: { } fb })
                return IsInterNodeMeasureValueOccupied(fa, fb, faceDistM);
            return IsMeasureValueBucketOccupied(faceDistM);
        }

        static object? ToFaceViewJson(Face? face)
        {
            var frame = face == null ? null : GetOrCreateFaceViewFrame(face);
            if (frame == null)
                return null;

            return new
            {
                areaMm2 = Math.Round(frame.AreaMm2, 2),
                normalModel = frame.NormalModel.Length >= 3
                    ? new[] { Math.Round(frame.NormalModel[0], 4), Math.Round(frame.NormalModel[1], 4), Math.Round(frame.NormalModel[2], 4) }
                    : Array.Empty<double>(),
                normalView = frame.NormalView.Length >= 3
                    ? new[] { Math.Round(frame.NormalView[0], 4), Math.Round(frame.NormalView[1], 4), Math.Round(frame.NormalView[2], 4) }
                    : Array.Empty<double>(),
                foreshorten = Math.Round(frame.Foreshorten, 4),
                edgeOnInView = frame.IsEdgeOnInView
            };
        }
    }
}
