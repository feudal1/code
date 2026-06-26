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
        static (Face FaceA, Face FaceB)? _interNodeDedupeFaceContext;

        static void ResetBendDimFaceViewState(double[]? modelToViewXform)
        {
            _bendDimModelToViewXform = modelToViewXform;
            _faceViewFrames = new Dictionary<int, BendDimFaceViewFrame>();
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

            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;

            if (!TryGetFacePairNormalAxisPositionDistanceM(faceA, faceB, out var dNorm))
                return false;

            if (!TryOrientPlaneNormalTowardFace(faceA, faceB, out var pairN))
                return false;

            measure.PairNormalModel = pairN;
            if (TryTransformModelDirectionToViewSpace(
                    pairN, _bendDimModelToViewXform ?? Array.Empty<double>(), out var pairView))
                measure.PairNormalView = pairView;

            measure.DPerp = dNorm;
            measure.DMinVtx = dNorm;
            measure.DVtxOnPairNormal = dNorm;
            measure.DOblique = 0;
            measure.Foreshorten = GetNormalForeshortenInView(pairN, _bendDimModelToViewXform);
            measure.PreferPairNormalOverObliqueVtx = false;
            return true;
        }

        static string FormatFacePairProjectionLog(
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            BendNode? nodeA = null,
            BendNode? nodeB = null)
        {
            if (!TryGetFacePairNormalAxisPositionDistanceM(faceA, faceB, out var d))
                return "";

            string la = FormatFaceArcMidRelativeLabel(nodeA, faceA);
            if (string.IsNullOrEmpty(la))
                la = FormatFaceNormalAxisPositionLabel(faceA);
            string lb = FormatFaceArcMidRelativeLabel(nodeB, faceB);
            if (string.IsNullOrEmpty(lb))
                lb = FormatFaceNormalAxisPositionLabel(faceB);
            return $" · 弧相对 {la}↔{lb} 面距{d * 1000:F1}mm";
        }

        static bool IsInterNodeMeasureValueOccupied(Face? faceA, Face? faceB, double faceDistM)
        {
            if (faceA == null || faceB == null)
                return false;
            return IsFacePairUsedInInterNodeMeasure(faceA, faceB);
        }

        static bool TryRegisterUniqueInterNodeMeasureValue(
            double areaAMm2,
            double areaBMm2,
            double measuredM,
            out string failReason)
        {
            failReason = "";
            if (_interNodeDedupeFaceContext is { FaceA: { } fa, FaceB: { } fb })
            {
                if (IsFacePairUsedInInterNodeMeasure(fa, fb))
                {
                    failReason = "该对面已在节点间标注";
                    return false;
                }

                RecordInterNodePlacedFacePair(fa, fb);
                return true;
            }

            return true;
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
                return IsFacePairUsedInInterNodeMeasure(fa, fb);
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
