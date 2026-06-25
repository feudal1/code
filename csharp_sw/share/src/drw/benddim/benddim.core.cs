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
        // 设计约束见 AddBendDimensionsForViewCore 文档与 benddim_rule.md「设计约束」：
        // 业务面距/线—线禁止固定 mm 上限带；面距用 BREP Pick，线—线用 ExpectedFaceDistM 容差。

        const double RightAngleSkipToleranceDeg = 1.0;
        const double BendAngleNear90DegTolDeg = 10.0;
        const double ParallelPlaneToleranceDeg = 1.0;
        const double SketchPointPickSketchSpaceTolM = 0.005;
        const double SketchPointPickZSlackM = 0.025;
        const double BendDimInnerArcPointToPlaneFinalizeSlackM = 0.0012;
        const double VisibleEdgeEndpointTolM = 0.0008;
        const double VisibleEdgeColinearSubsetLineDistM = 0.0015;
        const double VisibleEdgeColinearSubsetAlongTolM = 0.004;
        const double VisibleEdgeColinearSubsetOverlapFloorM = 0.002;
        const double VisibleEdgeColinearSubsetOverlapFracLen = 0.004;
        const bool BendDimVerboseLog = false;
        const bool BendDimLogVisibleEdgesOnFindVisibleEdgeFail = BendDimVerboseLog;
        const int BendDimLogVisibleEdgesMaxLines = BendDimVerboseLog ? 150 : 20;
        const int BendDimLogVisibleEdgesMaxDumpsPerRun = 1;

        static int _bendDimVisibleEdgeFailDumpCount;
        static int _bendDimVisibleEdgeBriefFailCount;

        static void BendDimLogVerbose(string message)
        {
            if (BendDimVerboseLog)
                Console.WriteLine(message);
        }

        /// <summary>约 90° 节点间外一级：禁止建草图点/草图双点（允许线—线、棱 SelectByRay、边—边）。</summary>
        static bool BendDimLogTagForbidsInterNodeSketchPoints(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            (logTag.StartsWith("节点间", StringComparison.Ordinal) ||
             logTag.StartsWith("边—边回退·平行面点—点", StringComparison.Ordinal));
        public const bool BendDimDebugDrawSelectByRayPoints = false;
        public const bool BendDimDebugDrawNonParallelEdgeMidpoints = false;
        public const bool BendDimDebugDrawFaceEdgeMidpoints = false;

        const double BendDimDebugRayPointFailSketchOffsetM = 0.002;

        const double BendDimDebugFaceMidSketchCoincidentOffsetM = 0.001;
        const double BendDimDebugSharedEdgeSheetCoincidenceTolM = 0.0015;

        static readonly List<BendDimSelectByRayProbe> _selectByRayProbes = new List<BendDimSelectByRayProbe>();

        static readonly List<BendDimFaceEdgeMidpointProbe> _faceEdgeMidpointProbes =
            new List<BendDimFaceEdgeMidpointProbe>();

        static readonly HashSet<Edge> _nonParallelEdgeMidpointAnchorEdges = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());

        static readonly List<(double[] Model, string Label, string Context)> _nonParallelEdgeMidpointAnchors =
            new List<(double[] Model, string Label, string Context)>();

        sealed class BendDimFaceEdgeMidpointProbe
        {
            public int Index;
            public double[] Model = Array.Empty<double>();
            public double SheetX;
            public double SheetY;
            public string AnchorSource = "";
            public string NodeLabel = "";
            public string PairLabel = "";
            public string PointKind = "";
            public double EdgeLenMm;
            public double FaceDistMm;
        }

        static readonly HashSet<string> _faceEdgeMidpointDedupeKeys = new HashSet<string>();

        sealed class BendDimSelectByRayProbe
        {
            public int Index;
            public double[] Model = Array.Empty<double>();
            public double DocX;
            public double DocY;
            public double DocZ;
            public double SheetX;
            public double SheetY;
            public string RayTag = "";
            public bool SelectOk;
            public string Context = "";
        }
        const int BendDimVisibleEdgeBriefFailLogMax = 12;
        const short PolylineCrossHatchExclude = 1;

        static readonly Dictionary<Edge, Edge?> _visibleEdgeLookupCache = new Dictionary<Edge, Edge?>(new ReferenceEqualityComparer<Edge>());

        static View? _polylineCacheView;
        static List<PolylineSeg>? _polylineSegCache;
        static View? _polylineDisplayRestoreView;
        static int _polylineDisplayRestoreMode = -1;

        sealed class PolylineSeg
        {
            public Edge? DrawableEdge;
            public double[] SegStart = Array.Empty<double>();
            public double[] SegEnd = Array.Empty<double>();
            public double SegLen;
        }
        const double VisibleEdgeShortStubMaxLenM = 0.006;

        const double VisibleEdgeShortStubMidpointMaxM = 0.0028;
        const double VisibleEdgeShortStubLengthExtraM = 0.00035;
        const double VisibleEdgeBendChunkMaxLenM = 0.055;

        const double VisibleEdgeBendChunkLenTolFloorM = 0.0036;
        const double VisibleEdgeBendChunkLenTolPerLen = 0.20;
        const double VisibleEdgeBendChunkLineDistFloorM = 0.0045;
        const double VisibleEdgeBendChunkLineDistPerLen = 0.14;
        const double VisibleEdgeBendChunkMinAlignAbsCos = 0.96;
        const double VisibleEdgeLengthRelTol = 0.012;
        const double VisibleEdgeLengthAbsFloorM = 0.00025;
        const double InnerInnerPairDistFloorM = 0.018;
        const double InnerInnerPairDistPerInnerRadius = 70.0;
        const double InnerInnerEdgeMaxAbsCosAxis = 0.99;
        const double VisibleEdgeSheet2DEndpointTolM = 0.0015;
        const double VisibleEdgeSheet2DLenRelTol = 0.018;
        const double VisibleEdgeSheet2DLenAbsFloorM = 0.00035;
        const double VisibleEdgeEdgeOnSheetLenMaxM = 0.00035;
        const double VisibleEdgeEdgeOnModelLenMinM = 0.01;
        const double BendDimSelectByRayTolM = 0.0001;
        const double BendDimSelectByRayOriginZBiasM = 0.001;
        const double BendDimFaceRayNormalBiasM = 0.0005;
        const double BendDimMeasureRelTol = 0.12;
        const double BendDimMeasureMaxDeviationM = 0.0001;
        const double BendDimMeasureMaxDeviationRelative = 0.01;
        const double BendDimMeasureMaxDeviationLargeFloorM = 0.004;
        const double BendDimMeasureMaxDeviationSmallFloorM = 0.0005;
        const double BendDimVisibleEdgeFilterExpectedThresholdM = 0.025;
        const double BendDimVisibleEdgeMinLenForLargePairM = 0.008;
        const double BendDimVisibleEdgeMaxLenRatio = 2.2;
        const double BendDimVisiblePairFaceDistSlackFloorM = BendDimMeasureMaxDeviationM;
        const double BendDimEdgePairShortEdgeMidSepThresholdM = 0.05;

        const double BendDimEdgePairShortEdgeMaxLenVsMidSep = 0.12;
        const double BendDimDuplicateMeasureBucketM = 0.0005;
        /// <summary>内弧—外三级 SW 实测上限（100.2 mm 等略超 100 mm 台阶带仍合法）。</summary>
        const double InnerArcOuterTertiaryMeasureMaxM = 0.105;
        /// <summary>内弧—外三级实测相对 BREP 台阶距上限倍率（49.5→100.2 ≈ 2.02）。</summary>
        const double InnerArcOuterTertiaryStepRatioMax = 2.25;
        const double CrossBendStepMinDistMDefault = 0.001;
        /// <summary>面积小于此值的面不参与折弯标注（忽略几何碎面/倒角面）。</summary>
        const double BendDimMinFaceAreaMm2 = 5.0;
        /// <summary>线—线配对：短于此的外环直棱直接忽略（倒角/孔边碎棱）。</summary>
        const double BendDimPairingMinEdgeLenM = 0.003;
        const int BendDimMaxPairingEdgesPerOrientationInterNode = 6;
        const int BendDimMaxPairingEdgesPerOrientationNodeInternal = 10;
        const double CrossArcTypicalStepSecondaryAreaLoMm2 = 200;

        const double CrossArcTypicalStepSecondaryAreaHiMm2 = 6000;
        /// <summary>外二级末端封盖小面（相对面积阈值，非零件尺寸）。</summary>
        const double CrossArcCompactEndCapSecondaryAreaMaxMm2 = 150;
        /// <summary>内弧—二级：末端面面积须明显小于同节点最大二级面（传播链拓扑）。</summary>
        const double InnerArcTerminalSecondaryMaxAreaRatio = 0.05;
        const double InnerArcToSecondaryPreferredAreaLoMm2 = 1500;

        const double InnerArcToSecondaryPreferredAreaHiMm2 = 4000;
        const double InnerInnerMinEdgeLengthM = 0.001;
        static double _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
        static double _crossBendTargetThicknessM = 0.0018;
        const double InnerSecondaryNearestStepSlackM = 0.003;
        const double InterNodeLargeSpanPreferDistM = 0.08;

        static HashSet<int>? _placedMeasureValueBuckets;
        static List<(double distM, double areaAMm2, double areaBMm2)>? _interNodeAttemptedMeasures;
        /// <summary>节点间已成功标注的面 Face 对（HashCode 键），勿仅用面积对去重（对称件左右折弯面积相同）。</summary>
        static HashSet<string>? _interNodePlacedFacePairKeys;
        const string InterNodeOuterFirstFacePairLevel = "节点间外圆柱非连接一级面";
        /// <summary>节点内草图线—线：按面积对全局去重（Face 引用跨节点不同但几何相同）。</summary>
        static HashSet<string>? _placedNodeInternalLineLineAreaPairKeys;
        const string InnerArcPointSecondaryDedupeLevel = "内弧中点二级";
        const string InnerArcPointOuterTertiaryDedupeLevel = "内弧中点外三级";
        const string BendDimAttemptedPairSuffix = "|已尝试";

        const string FirstSecondaryFacePointDedupeLevel = "一级—二级面点";
        const double DimensionTextPerpBaseOffsetM = 0.003;
        const double DimensionTextPerpStaggerStepM = 0.0025;

        class BendNode
        {
            public Feature? BendFeature;
            public Face? MainCylinderFace;
            public Face? InnerCylinderFace;
            public Face? OuterCylinderFace;
            public double[]? Axis;
            public double[]? Center;
            public List<Face> FirstLevelFaces = new List<Face>();
            public List<Face> OuterFirstLevelFaces = new List<Face>();
            public List<Face> InnerFirstLevelFaces = new List<Face>();
            public List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> SecondaryFaces =
                new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            public double BendAngleDeg = double.NaN;
        }

        class BendEdge
        {
            public int NodeA;
            public int NodeB;
            public Face? ConnectedFirstFaceA;
            public Face? ConnectedFirstFaceB;
        }
        sealed class BendDimInterNodeFaceReservation
        {
            public int NodeIndex;
            public Face Face = null!;
            public int PartnerNodeIndex;
            public string EdgeCtx = "";
            public double DistM;
            public double AreaMm2;
        }

        sealed class BendDimNodeInternalLineLineContext
        {
            public BendNode? Node;
            public int NodeIndex;
            public Face? OuterFirstFace;
            public double[]? BendCenter;
            public double ExpectedFaceDistM = double.NaN;
            public Dictionary<int, HashSet<Face>>? InterNodeUsedOuterFirstByNode;
            public List<BendDimInterNodeFaceReservation>? InterNodeFaceReservations;
        }

        class BendGraphDump
        {
            public DateTime CreatedAt;
            public int NodeCount;
            public int EdgeCount;
            public List<object> Nodes = new List<object>();
            public List<object> Edges = new List<object>();
        }

    }
}