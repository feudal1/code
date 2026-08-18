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
        // 业务面距/线—线禁止固定 mm 上限带；面距用同轴法向位置 |Δ坐标|，线—线用 ExpectedFaceDistM 容差。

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

        /// <summary>Esc / cancel_current_command：立即终止整个 benddim（向上抛 <see cref="OperationCanceledException"/>）。</summary>
        static void BendDimThrowIfCancelRequested(string phase)
        {
            if (!CommandCancelProbe.CancelRequested)
            {
                return;
            }

            Console.WriteLine($"[benddim] 用户请求中断，终止折弯标注（{phase}）");
            throw new OperationCanceledException($"用户取消（Esc）：{phase}");
        }

        /// <summary>约 90° 节点间外一级：禁止建草图点/草图双点/草图辅助线（允许棱 SelectByRay、边—边）。</summary>
        static bool BendDimLogTagForbidsInterNodeSketchPoints(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            (logTag.StartsWith("节点间", StringComparison.Ordinal) ||
             logTag.StartsWith("边—边回退·平行面点—点", StringComparison.Ordinal));
        public const bool BendDimDebugDrawSelectByRayPoints = false;
        /// <summary>非90° 角度锚点十字标记是否画到工程图视图（默认 false；点可视化改由 benddim_angle_leader_debug_*.svg 在 TS 页面展示）。</summary>
        public const bool BendDimDebugDrawAngleAnchorPoints = false;
        /// <summary>每次标注结束导出 SelectByRay 探针叠图到 bend_graph / 探针表（写 core slot；lightweightAutomation 仍跳过）。</summary>
        public const bool BendDimExportSelectByRayVisualization = true;
        /// <summary>棱在视图投影为线时优先 ModelToView 投影中点选点；否则 Select4 可见边。</summary>
        public const bool BendDimSelectByRayOnly = false;
        /// <summary>棱方向经 ModelToView 后在视图 XY 的最小占比；低于此视为投影为点（∥视图法向）。</summary>
        const double EdgeViewProjectionMinXYFraction = 0.02;
        const double EdgeViewProjectionMinSheetLenM = 1e-6;
        /// <summary>FindVisibleEdge 2D 匹配时，可见边与模型边 3D 中点最大允许偏差（对称件防镜像误配）。</summary>
        const double VisibleEdgeModelMidpointMaxSepM = 0.005;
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
            public int NodeIndex = -1;
            /// <summary>节点间图边上下文（如 #1:边线折弯10 ↔ #3:边线折弯12）；非空时探针只显示在图边上。</summary>
            public string EdgeCtx = "";
            public string LogTag = "";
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
        const double BendDimSelectByRayTolM = 1e-7;
        const double BendDimMeasureRelTol = 0.12;
        /// <summary>SelectByRay 建尺实测与法向面距校验容差（0.0001 mm）。</summary>
        const double BendDimMeasureMaxDeviationM = 1e-7;
        const double BendDimMeasureMaxDeviationRelative = 0.01;
        const double BendDimMeasureMaxDeviationLargeFloorM = 0.004;
        const double BendDimMeasureMaxDeviationSmallFloorM = 0.0005;
        const double BendDimVisibleEdgeFilterExpectedThresholdM = 0.025;
        /// <summary>线—线 / 轮廓锚：短于此的外环直棱直接忽略（倒角/孔边碎棱；≈板厚棱除外）。</summary>
        const double BendDimPairingMinEdgeLenM = 0.008;
        /// <summary>大跨距可见棱对：单棱短于此则不宜作轮廓锚（与配对下限一致）。</summary>
        const double BendDimVisibleEdgeMinLenForLargePairM = BendDimPairingMinEdgeLenM;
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
        /// <summary>碎面最小面积上限 mm²：实际阈值 = min(0.5×展开短边 mm, 此值)。</summary>
        const double BendDimMinFaceAreaCapMm2 = 15.0;
        /// <summary>本轮解析后的碎面最小面积（mm²）；未读到展开尺寸时用 <see cref="BendDimMinFaceAreaCapMm2"/>。</summary>
        static double _bendDimMinFaceAreaMm2 = BendDimMinFaceAreaCapMm2;
        /// <summary>线—线配对：线距差落在同一档（默认 1 mm）视为同样近，并列时取更长棱。</summary>
        const double BendDimLinePairSameNearTolM = 0.001;
        const int BendDimMaxPairingEdgesPerOrientationInterNode = 6;
        const int BendDimMaxPairingEdgesPerOrientationNodeInternal = 10;
        const double CrossArcTypicalStepSecondaryAreaLoMm2 = 20;

        const double CrossArcTypicalStepSecondaryAreaHiMm2 = 6000;
        /// <summary>外二级末端封盖小面（相对面积阈值，非零件尺寸）。</summary>
        const double CrossArcCompactEndCapSecondaryAreaMaxMm2 = 150;
        const double InnerArcToSecondaryPreferredAreaLoMm2 = 1500;

        const double InnerArcToSecondaryPreferredAreaHiMm2 = 4000;
        const double InnerInnerMinEdgeLengthM = 0.001;
        /// <summary>内一级面间角度：非直线棱（端部圆弧）图纸投影为直线轮廓的最大弦偏离（米）。</summary>
        const double InnerInnerArcProjectionMaxDevM = 0.0005;
        static double _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
        static double _crossBendTargetThicknessM = 0.0018;
        const double InnerSecondaryNearestStepSlackM = 0.003;
        const double InterNodeLargeSpanPreferDistM = 0.08;

        static HashSet<int>? _placedMeasureValueBuckets;
        static List<(double distM, double areaAMm2, double areaBMm2)>? _interNodeAttemptedMeasures;
        /// <summary>非90° 一级面间角度锚点调试：A板棱中点/B折边弧中点/C内弧中点（模型坐标）。</summary>
        static List<(double[] model, string tag)>? _bendDimAngleAnchorDebugPoints;

        sealed class BendDimAngleLeaderDebugEntry
        {
            public string NodeName = "";
            public double ExpectedDeg;
            public double Ax, Ay, Bx, By, Cx, Cy;
            public double Ox = double.NaN, Oy = double.NaN;
            public bool Degenerate;
            public double SepMm, ReachMm;
            public double Lx, Ly;
            public string LeaderMode = "";
        }

        /// <summary>非90° 角度放置诊断条目（标注阶段收集，可视化阶段写 SVG 并入库供 TS 展示）。</summary>
        static List<BendDimAngleLeaderDebugEntry>? _bendDimAngleLeaderDebugEntries;
        /// <summary>本轮标注实际调用 AddDimension2 的图纸放置点（米），供节点间 1:1 可视化叠画。</summary>
        static List<BendDimLeaderPlacementMark>? _bendDimLeaderPlacementMarks;

        sealed class BendDimLeaderPlacementMark
        {
            public double SheetX;
            public double SheetY;
            public double AnchorAX = double.NaN;
            public double AnchorAY = double.NaN;
            public double AnchorBX = double.NaN;
            public double AnchorBY = double.NaN;
            /// <summary>尺寸实测值（mm；角度尺寸为角度值）。</summary>
            public double MeasureMm = double.NaN;
            public string Label = "";
            public bool Kept;
            public bool UsedForVisualization;
        }
        /// <summary>节点间已成功标注的面 Face 对（HashCode 键），勿仅用面积对去重（对称件左右折弯面积相同）。</summary>
        static HashSet<string>? _interNodePlacedFacePairKeys;
        const string InterNodeOuterFirstFacePairLevel = "节点间外圆柱非连接一级面";
        /// <summary>同轴折弯轴一级—二级：两平面法向位置标签对已标则跳过（如 -1z@0.0↔1z@-40.0）。</summary>
        static HashSet<string>? _placedNodeInternalNormalPositionPairKeys;
        /// <summary>两折弯圆柱轴平行且共线时的最大线距（米）。</summary>
        const double CoaxialBendAxisMaxLineOffsetM = 0.001;
        static Dictionary<int, int>? _coaxialBendAxisGroupRepByNodeIndex;
        const string InnerArcPointSecondaryDedupeLevel = "内弧中点二级";
        const string InnerArcPointOuterTertiaryDedupeLevel = "内弧中点外三级";
        const string BendDimAttemptedPairSuffix = "|已尝试";

        const string FirstSecondaryFacePointDedupeLevel = "一级—二级面点";
        const double DimensionTextPerpBaseOffsetM = 0.015;
        const double DimensionTextPerpStaggerStepM = 0.002;
        /// <summary>PairNormalView 投到图纸 XY 的最小占比；低于此改走锚点连线法向。</summary>
        const double LeaderMeasureNormalMinInPlane = 0.15;

        /// <summary>尺寸文字垂直偏移：按测量法向+符号分桶累加，避免全视图统一叠加。</summary>
        struct BendDimPerpStaggerState
        {
            Dictionary<string, double>? _accumulatedByNormalSign;

            public double TakeOffsetAndStep(double normalX, double normalY, double sign)
            {
                _accumulatedByNormalSign ??= new Dictionary<string, double>();
                string key = QuantizeNormalSignKey(normalX, normalY, sign);
                if (!_accumulatedByNormalSign.TryGetValue(key, out double accumulated))
                {
                    accumulated = 0;
                }

                double off = DimensionTextPerpBaseOffsetM + accumulated;
                _accumulatedByNormalSign[key] = accumulated + DimensionTextPerpStaggerStepM;
                return off;
            }

            static string QuantizeNormalSignKey(double nx, double ny, double sign)
            {
                const double bucket = 0.05;
                int qx = (int)Math.Round(nx / bucket);
                int qy = (int)Math.Round(ny / bucket);
                int qs = sign >= 0 ? 1 : -1;
                return $"{qx}:{qy}:{qs}";
            }
        }

        /// <summary>
        /// 尺寸文字放置提示。偏移：两锚点中点 + 垂直于折弯面法向（近轴吸附 H/V）；符号按包围框外偏。
        /// </summary>
        sealed class BendDimLeaderHint
        {
            public Face? FaceA;
            public Face? FaceB;
            public BendNode? NodeA;
            public BendNode? NodeB;
            public double[]? RefModelPoint;
            public bool PreferPairNormalView = true;
            /// <summary>已弃用：符号改由包围框相对垂向决定。</summary>
            public bool OffsetTowardViewCenter;
            /// <summary>已弃用：符号改由包围框相对垂向决定。</summary>
            public bool UseSemanticOffsetSide;

            public static BendDimLeaderHint ForFaces(
                Face? faceA,
                Face? faceB,
                BendNode? nodeA = null,
                BendNode? nodeB = null,
                double[]? refModelPoint = null) =>
                new BendDimLeaderHint
                {
                    FaceA = faceA,
                    FaceB = faceB,
                    NodeA = nodeA,
                    NodeB = nodeB,
                    RefModelPoint = refModelPoint,
                    PreferPairNormalView = faceA != null && faceB != null,
                };

            public static BendDimLeaderHint ForArcToTarget(
                BendNode? node,
                double[] arcMidModel,
                Face? targetFace = null) =>
                new BendDimLeaderHint
                {
                    NodeA = node,
                    FaceB = targetFace,
                    RefModelPoint = arcMidModel,
                    PreferPairNormalView = false,
                };

            /// <summary>非约 90° 内弧—二级：弧中点→二级，参考点判侧偏移。</summary>
            public static BendDimLeaderHint ForNon90FirstSecondaryArcToTarget(
                BendNode? node,
                double[] arcMidModel,
                Face? targetFace = null) =>
                new BendDimLeaderHint
                {
                    NodeA = node,
                    FaceB = targetFace,
                    RefModelPoint = arcMidModel,
                    PreferPairNormalView = false,
                    UseSemanticOffsetSide = true,
                };
        }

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
            /// <summary>主法向位置标签（如 -1z@0.0）；节点内一二级按法向+面距与节点间占用对齐。</summary>
            public string NormalLabel = "";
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