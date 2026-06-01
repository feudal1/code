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
    /// <summary>
    /// 折弯标注（partial 分文件，逻辑不变）：
    /// benddim.cs 常量/类型/入口；build 节点拓扑；geometry 面距；dimension 建尺/SelectByRay；
    /// process 节点内/节点间流程；rules 三级面与配对规则；visible 可见边/Polylines7。
    /// </summary>
    public partial class benddim
    {
        /// <summary>两面为平面且夹角在此范围内（相对 90°）则不创建该尺寸。</summary>
        const double RightAngleSkipToleranceDeg = 1.0;

        /// <summary>从 OneBend 读出的折弯角在此范围内（相对 90°）时，走 90° 标注策略（禁止内弧中心类标注）。</summary>
        const double BendAngleNear90DegTolDeg = 10.0;

        /// <summary>除「节点内一级面间」外，其余标注要求两面法向平行（锐角 ≤ 本值视为平行）。</summary>
        const double ParallelPlaneToleranceDeg = 1.0;

        /// <summary>退出草图后按「创建时草图坐标」匹配新建 SketchPoint 的容差（米）。仅用模型逆变换时易与视图缩放不一致导致误拒。</summary>
        const double SketchPointPickSketchSpaceTolM = 0.005;

        /// <summary>工程图视图草图常为平面：Z 与目标偏差在此内仍视为同一点（米）。</summary>
        const double SketchPointPickZSlackM = 0.025;

        /// <summary>内弧草图点—面：展开图 SW 实测与 BREP 法向距允许偏差（米），如 47.3 vs 48.0。</summary>
        const double BendDimInnerArcPointToPlaneFinalizeSlackM = 0.0012;

        /// <summary>FindVisibleEdge 专用：模型空间端点容差（米），约 0.8mm。</summary>
        const double VisibleEdgeEndpointTolM = 0.0008;

        /// <summary>共线子段回退：可见边到模型边所在直线的最大距离（米），略放宽以适配展开图。</summary>
        const double VisibleEdgeColinearSubsetLineDistM = 0.0015;

        /// <summary>共线子段回退：沿模型边方向的端点外扩（米）。</summary>
        const double VisibleEdgeColinearSubsetAlongTolM = 0.004;

        /// <summary>共线子段回退：与模型边重叠长度下限 = max(本值米, 模型边长×比例)。</summary>
        const double VisibleEdgeColinearSubsetOverlapFloorM = 0.002;
        const double VisibleEdgeColinearSubsetOverlapFracLen = 0.004;

        /// <summary>为 true 时输出候选边清单、面距分解、可见边整表等调试日志；默认仅保留配对成败摘要与原因统计。</summary>
        const bool BendDimVerboseLog = false;

        /// <summary>为 true 时：FindVisibleEdge 严格匹配与共线子段均失败则打印当前视图可见边清单（便于对照模型边）。</summary>
        const bool BendDimLogVisibleEdgesOnFindVisibleEdgeFail = BendDimVerboseLog;

        /// <summary>单次失败时最多列出多少条可见边（按长度降序）；超出部分只报总数。</summary>
        const int BendDimLogVisibleEdgesMaxLines = BendDimVerboseLog ? 150 : 20;

        /// <summary>一次标注流程内最多打印几份完整「可见边清单」（同一视图内容相同，默认只打 1 份）。</summary>
        const int BendDimLogVisibleEdgesMaxDumpsPerRun = 1;

        static int _bendDimVisibleEdgeFailDumpCount;
        static int _bendDimVisibleEdgeBriefFailCount;

        static void BendDimLogVerbose(string message)
        {
            if (BendDimVerboseLog)
                Console.WriteLine(message);
        }

        /// <summary>为 true 时：记录每次 SelectByRay 尝试的图纸/模型坐标，命令结束在视图草图上建点。</summary>
        public const bool BendDimDebugDrawSelectByRayPoints = false;

        /// <summary>为 true 时：仅在视图草图标记与折弯轴不平行的棱中点（SelectByRay 锚点），不标顶点/平行棱/试射点。</summary>
        public const bool BendDimDebugDrawNonParallelEdgeMidpoints = true;

        /// <summary>为 true 时：各折弯节点「一级—二级」及节点间配对面上的非公共棱中点投影到视图草图（仅调试；会进入视图草图建点）。</summary>
        public const bool BendDimDebugDrawFaceEdgeMidpoints = false;

        const double BendDimDebugRayPointFailSketchOffsetM = 0.002;

        const double BendDimDebugFaceMidSketchCoincidentOffsetM = 0.001;

        /// <summary>边线棱图纸锚点与公共棱图纸锚点距离低于本值则视为同轮廓点，调试不建点。</summary>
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

        /// <summary>「未匹配（略）」摘要日志上限，避免选边排序时刷屏。</summary>
        const int BendDimVisibleEdgeBriefFailLogMax = 12;

        /// <summary>GetPolylines7：1 = 排除剖面线（swCrossHatchFilter_e）。</summary>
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

        /// <summary>短直棱（≤本值米）：展开图与 BREP 可有微小错层，用「等长+同向+中点近」匹配可见边。</summary>
        const double VisibleEdgeShortStubMaxLenM = 0.006;

        const double VisibleEdgeShortStubMidpointMaxM = 0.0028;
        const double VisibleEdgeShortStubLengthExtraM = 0.00035;

        /// <summary>折弯区短直棱（6～本值 mm）：BREP 与展开图棱长可差数毫米，用「同向+线距+放宽长度」匹配（如模型 ~21 mm 与可见 22.94、23.94）。</summary>
        const double VisibleEdgeBendChunkMaxLenM = 0.055;

        const double VisibleEdgeBendChunkLenTolFloorM = 0.0036;
        const double VisibleEdgeBendChunkLenTolPerLen = 0.20;
        const double VisibleEdgeBendChunkLineDistFloorM = 0.0045;
        const double VisibleEdgeBendChunkLineDistPerLen = 0.14;
        const double VisibleEdgeBendChunkMinAlignAbsCos = 0.96;

        /// <summary>可见边与模型边长度差：相对模型边长的最大比例。</summary>
        const double VisibleEdgeLengthRelTol = 0.012;

        /// <summary>长度差绝对下限（米），避免极短边上相对容差过大。</summary>
        const double VisibleEdgeLengthAbsFloorM = 0.00025;

        /// <summary>节点内「一级面间」用代表点距离筛候选：超过 max(地板, 内圆柱半径×系数) 不加入，避免大内面与远处小内面误配。</summary>
        const double InnerInnerPairDistFloorM = 0.018;
        const double InnerInnerPairDistPerInnerRadius = 70.0;

        /// <summary>两内圆弧一级面边—边：棱方向与折弯轴线方向余弦绝对值超过本值则视为过近轴线（近似平行），不参与候选。</summary>
        const double InnerInnerEdgeMaxAbsCosAxis = 0.99;

        /// <summary>展开图：模型边与可见边在图纸 XY 上匹配时的端点容差（米）。</summary>
        const double VisibleEdgeSheet2DEndpointTolM = 0.0015;

        /// <summary>展开图：图纸 XY 上边长相对容差。</summary>
        const double VisibleEdgeSheet2DLenRelTol = 0.018;

        /// <summary>展开图：图纸 XY 上边长绝对容差下限（米）。</summary>
        const double VisibleEdgeSheet2DLenAbsFloorM = 0.00035;

        /// <summary>模型棱在图纸 XY 投影长度低于本值且 3D 棱长足够 → 视图中退化为点/边线（与视线平行）。</summary>
        const double VisibleEdgeEdgeOnSheetLenMaxM = 0.00035;

        /// <summary>判定「视图中为点」时模型空间棱长下限（米）。</summary>
        const double VisibleEdgeEdgeOnModelLenMinM = 0.01;

        /// <summary>工程图 Extension.SelectByRay 拾取容差（米），与手工宏 0.0001 一致。</summary>
        const double BendDimSelectByRayTolM = 0.0001;

        /// <summary>SelectByRay 备选：变换后 Z 微移（主路径为 Z=0，见 old.cs 宏）。</summary>
        const double BendDimSelectByRayOriginZBiasM = 0.001;

        /// <summary>沿目标面法向偏移（仅非边线棱的最后手段，避免把拾取点推离轮廓）。</summary>
        const double BendDimFaceRayNormalBiasM = 0.0005;

        /// <summary>可见边评分排序用相对权重（不参与建尺是否保留）。</summary>
        const double BendDimMeasureRelTol = 0.12;

        /// <summary>建尺校验：SystemValue、锚点距、两面距、棱中点距与面距 — 最大允许偏差（米），0.1mm。</summary>
        const double BendDimMeasureMaxDeviationM = 0.0001;

        /// <summary>大尺寸相对容差（如 536 mm 与 SW 实测 532.4 mm）。</summary>
        const double BendDimMeasureMaxDeviationRelative = 0.01;

        /// <summary>参考距 &gt;200 mm 时绝对容差下限（米），避免 0.1 mm 误删平行边尺寸。</summary>
        const double BendDimMeasureMaxDeviationLargeFloorM = 0.004;

        /// <summary>参考距 &lt;50 mm 时绝对容差下限（米）；SW 显示值常比 BREP 面距/顶点距少 0.2～0.3 mm（如 23.35→23.1）。</summary>
        const double BendDimMeasureMaxDeviationSmallFloorM = 0.0005;

        /// <summary>期望距离超过本值（米）时启用「短边/长边」过滤。</summary>
        const double BendDimVisibleEdgeFilterExpectedThresholdM = 0.025;

        /// <summary>期望距离较大时，可见边 3D 长度下限（米），排除 2.5mm 厚度边等。</summary>
        const double BendDimVisibleEdgeMinLenForLargePairM = 0.008;

        /// <summary>可见边 3D 长度不得超过期望距离的该倍数（排除 600mm 边标 186mm 距）。</summary>
        const double BendDimVisibleEdgeMaxLenRatio = 2.2;

        /// <summary>可见边—边：两棱中点沿测量方向距与两面几何面距允许偏差（米），与 <see cref="BendDimMeasureMaxDeviationM"/> 一致。</summary>
        const double BendDimVisiblePairFaceDistSlackFloorM = BendDimMeasureMaxDeviationM;

        /// <summary>中点距超过本值且两棱均明显短于中点距时，视为缘边误配（如 35mm 棱标 532mm 间距）。</summary>
        const double BendDimEdgePairShortEdgeMidSepThresholdM = 0.05;

        const double BendDimEdgePairShortEdgeMaxLenVsMidSep = 0.12;

        /// <summary>同一次命令内按测量值去重（0.5mm 分桶），避免节点内+节点间各标一个相同数值。</summary>
        const double BendDimDuplicateMeasureBucketM = 0.0005;

        /// <summary>
        /// 跨折弯一级—二级：台阶面距下限默认值（米）；实际运行时用板厚推导（1.8mm 板不能被 2mm 下限挡掉）。
        /// </summary>
        const double CrossBendStepMinDistMDefault = 0.001;

        /// <summary>三级台阶面典型面积（mm²），如 ~330 / ~2500 / ~2681。</summary>
        const double CrossArcTypicalStepSecondaryAreaLoMm2 = 200;

        const double CrossArcTypicalStepSecondaryAreaHiMm2 = 6000;

        /// <summary>内弧点—二级面优先台阶面积（mm²），如 ~2681。</summary>
        const double InnerArcToSecondaryPreferredAreaLoMm2 = 1500;

        const double InnerArcToSecondaryPreferredAreaHiMm2 = 4000;

        /// <summary>内弧一级面间角度标注：忽略短于此长度的直边（米），避免 0.01 mm 退化棱量出 16° 等误角。</summary>
        const double InnerInnerMinEdgeLengthM = 0.001;

        /// <summary>本命令跨折弯台阶面距下限（米），由 <see cref="ResolveCrossBendStepMinDistM"/> 按板厚设置。</summary>
        static double _crossBendStepMinDistM = CrossBendStepMinDistMDefault;

        /// <summary>本命令板厚（米），用于一级—三级面按板厚选台阶面距。</summary>
        static double _crossBendTargetThicknessM = 0.0018;

        /// <summary>
        /// 节点内一级—二级：同一外一级面下，仅保留与该一级面平行且面距落在「最近台阶层」的二级面（容差带，非按边长截断）。
        /// </summary>
        const double InnerSecondaryNearestStepSlackM = 0.003;

        /// <summary>节点间大跨度面距（米）：候选按面距从大到小尝试，优先 536 等顶边而非先标 40。</summary>
        const double InterNodeLargeSpanPreferDistM = 0.08;

        static HashSet<int>? _placedMeasureValueBuckets;

        /// <summary>本命令已尝试的节点间外一级—外一级面距（成功或失败），避免节点内三级面重复标同一跨距。</summary>
        static List<(double distM, double areaAMm2, double areaBMm2)>? _interNodeAttemptedMeasures;

        /// <summary>内弧中点草图点 + 某二级面：与面无序对无关，同一节点上同一二级面只标一次，避免与一级—二级内弧路径重复。</summary>
        const string InnerArcPointSecondaryDedupeLevel = "内弧中点二级";

        /// <summary>内弧点—二级边或面点路径已尝试过（含失败），避免同一组合重复 AddDimension2。</summary>
        const string BendDimAttemptedPairSuffix = "|已尝试";

        const string FirstSecondaryFacePointDedupeLevel = "一级—二级面点";

        /// <summary>尺寸文字相对两被标边中点连线的法向偏移起点（米），略离开几何。</summary>
        const double DimensionTextPerpBaseOffsetM = 0.003;

        /// <summary>多道尺寸沿法向递增错开（米），减轻文字重叠。</summary>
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
            /// <summary>内圆柱扫出且非外圆柱一级面（用于内弧一级面间标注）。</summary>
            public List<Face> InnerFirstLevelFaces = new List<Face>();
            /// <summary>三级作二级入库；<c>bridgeArcFace</c> 为路径上二级圆柱/圆弧面（判定三级台阶内外侧）。</summary>
            public List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> SecondaryFaces =
                new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            /// <summary>OneBend 折弯角（度），与 <see cref="OneBendFeatureData.BendAngle"/> 一致；未读到时为 NaN。</summary>
            public double BendAngleDeg = double.NaN;
        }

        class BendEdge
        {
            public int NodeA;
            public int NodeB;
            public Face? ConnectedFirstFaceA;
            public Face? ConnectedFirstFaceB;
        }

        /// <summary>节点间外一级—外一级成功后，记录「哪个折弯节点」占用了哪张外一级面（仅本节点内跨折弯一级—二级时检查）。</summary>
        sealed class BendDimInterNodeFaceReservation
        {
            public int NodeIndex;
            public Face Face = null!;
            public int PartnerNodeIndex;
            public string EdgeCtx = "";
            public double DistM;
            public double AreaMm2;
        }

        class BendGraphDump
        {
            public DateTime CreatedAt;
            public int NodeCount;
            public int EdgeCount;
            public List<object> Nodes = new List<object>();
            public List<object> Edges = new List<object>();
        }

        public static void AddBendDimensions(ISldWorks swApp)
        {
            bool restoreInputDimValOnCreate = false;
            bool prevInputDimValOnCreate = false;
            ModelDoc2? swModel = null;
            View? debugView = null;
            try
            {
                swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel == null) { Console.WriteLine("没有活动文档"); return; }

                var swSelMgr = (SelectionMgr)swModel.SelectionManager;
                if (swSelMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
                { Console.WriteLine("请先选择一个视图"); return; }

                debugView = (View)swSelMgr.GetSelectedObject(1);
                if (!TryResolvePartModelForBendDim(debugView, out var partModel, out var viewScopeComponent, out var resolveFail))
                {
                    Console.WriteLine(resolveFail);
                    return;
                }

                if (!TryGetPartDocFromModel(partModel, out var partDoc))
                {
                    Console.WriteLine("无法将引用模型作为零件文档访问（GetBodies2）");
                    return;
                }

                ResetBendDimVisibleEdgeDebugDumpCount();
                ResetBendDimSelectByRayDebug();
                ResetBendDimNonParallelEdgeMidpointDebug();
                ResetBendDimFaceEdgeMidpointDebug();
                _placedMeasureValueBuckets = new HashSet<int>();
                _interNodeAttemptedMeasures = new List<(double distM, double areaAMm2, double areaBMm2)>();
                PrepareViewPolylineCacheForBendDim(debugView);
                ApplyGlobalAnnotationTextHeight(partModel);
                ResolveCrossBendStepMinDistM(partModel);

                prevInputDimValOnCreate = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
                swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                restoreInputDimValOnCreate = true;

                swApp.CommandInProgress = true;

                var xformData = (double[])debugView.ModelToViewTransform.ArrayData;

                ExitDrawingSketchIfActive(swModel);

                int count = 0;
                int totalDimensions = 0;
                double textStaggerM = 0;
                var reasonStats = new Dictionary<string, int>();
                
                // 全局已标注面组合集合，用于跨折弯去重
                var dimensionedPairs = new HashSet<string>();
                // 节点间成功标注：按折弯节点记录本节点被占用的外一级面（不阻塞其它折弯上的同名面积面）
                var interNodeUsedOuterFirstByNode = new Dictionary<int, HashSet<Face>>();
                var interNodeFaceReservations = new List<BendDimInterNodeFaceReservation>();
                var bendNodes = new List<BendNode>();

                using (ActivateViewReferencedPartConfiguration(partModel, debugView, viewScopeComponent))
                {
                // 遍历 Body 的特征找折弯（须与工程图视图同一引用配置，否则展开图坐标对不上）
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    foreach (Feature feat in (object[])body.GetFeatures())
                    {
                        var subFeat = (Feature)feat.GetFirstSubFeature();
                        while (subFeat != null)
                        {
                            if (IsLinearSheetMetalBendSubFeature(subFeat))
                            {
                                Console.WriteLine("找到折弯特征" + subFeat.Name);
                                try
                                {
                                    var node = BuildBendNode(subFeat);
                                    if (node != null)
                                    {
                                        bendNodes.Add(node);
                                        if (node.SecondaryFaces.Count == 0)
                                            AddReason(reasonStats, "节点构建_无可用二级面", subFeat.Name);
                                    }
                                    else
                                    {
                                        Console.WriteLine($"折弯特征 {subFeat.Name} 未构建出有效节点，已跳过");
                                        AddReason(reasonStats, "节点构建失败", subFeat.Name);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Console.WriteLine($"折弯特征 {subFeat.Name} 处理失败，已跳过: {ex.Message}");
                                    AddReason(reasonStats, "节点构建异常", subFeat.Name);
                                }
                            }

                            subFeat = (Feature)subFeat.GetNextSubFeature();
                        }
                    }
                }

                var graphEdges = BuildBendEdges(bendNodes);
                Console.WriteLine($"折弯图构建完成：节点={bendNodes.Count}，边={graphEdges.Count}");
                SaveBendGraphAsJson(bendNodes, graphEdges);

                if (BendDimDebugDrawFaceEdgeMidpoints)
                    BendDimCollectFaceEdgeMidpointsDebug(swApp, debugView, xformData, bendNodes, graphEdges);

                // 优先节点间（约 90° 外圆柱一级面—一级面）；占用按折弯节点记账，仅阻塞本节点内跨折弯一级—二级
                totalDimensions += ProcessGraphEdges(
                    swApp, swModel, debugView, xformData, bendNodes, graphEdges, ref textStaggerM,
                    dimensionedPairs, interNodeUsedOuterFirstByNode, interNodeFaceReservations, reasonStats);
                PrintInterNodeOuterFirstReservationsSummary(interNodeFaceReservations, bendNodes);

                for (int nodeIndex = 0; nodeIndex < bendNodes.Count; nodeIndex++)
                {
                    var node = bendNodes[nodeIndex];
                    try
                    {
                        int dimCount = ProcessBendNode(
                            swApp, swModel, debugView, xformData, bendNodes, graphEdges, node, nodeIndex,
                            ref textStaggerM, dimensionedPairs, interNodeUsedOuterFirstByNode,
                            interNodeFaceReservations, reasonStats);
                        totalDimensions += dimCount;
                        if (dimCount > 0)
                            count++;
                    }
                    catch (Exception ex)
                    {
                        string nodeName = node.BendFeature?.Name ?? "未知折弯";
                        Console.WriteLine($"折弯节点 {nodeName} 标注失败，已跳过: {ex.Message}");
                        AddReason(reasonStats, "节点内处理异常", FormatBendNodeContext(node, nodeIndex));
                    }
                }

                var graphArcMidKeys = new HashSet<string>();
                totalDimensions += ProcessGraphEdgesInnerArcMidpointDimensions(
                    swApp, swModel, debugView, xformData, bendNodes, graphEdges,
                    ref textStaggerM, graphArcMidKeys, reasonStats);

                totalDimensions += ProcessGraphEdgesMixedInnerArcToOuterFirst(
                    swApp, swModel, debugView, xformData, bendNodes, graphEdges,
                    ref textStaggerM, dimensionedPairs, interNodeUsedOuterFirstByNode,
                    interNodeFaceReservations, reasonStats);

                Console.WriteLine($"标注完成，共 {totalDimensions} 个尺寸，涉及 {count}/{bendNodes.Count} 个折弯节点");
                PrintReasonStats(reasonStats);
                } // ActivateViewReferencedPartConfiguration

            }
            catch (Exception ex)
            {
                Console.WriteLine($"错误: {ex.Message}");
            }
            finally
            {
                if (BendDimDebugDrawFaceEdgeMidpoints && swModel != null && debugView != null)
                    BendDimFlushFaceEdgeMidpointDebugMarkers(swApp, swModel, debugView);

                if (BendDimDebugDrawSelectByRayPoints && swModel != null && debugView != null)
                    BendDimFlushSelectByRayDebugMarkers(swApp, swModel, debugView);

                if (BendDimDebugDrawNonParallelEdgeMidpoints && swModel != null && debugView != null)
                    BendDimFlushNonParallelEdgeMidpointMarkers(swApp, swModel, debugView);

                if (swModel != null)
                    ExitDrawingSketchIfActive(swModel);

                RestoreViewPolylineDisplayModeIfNeeded();
                ClearViewPolylineCache();

                if (restoreInputDimValOnCreate)
                {
                    try
                    {
                        swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, prevInputDimValOnCreate);
                    }
                    catch
                    {
                        // ignored
                    }
                }

                try
                {
                    swApp.CommandInProgress = false;
                }
                catch
                {
                    // ignored
                }
            }
        }

        static List<BendEdge> BuildBendEdges(List<BendNode> nodes)
        {
            var edges = new List<BendEdge>();
            for (int i = 0; i < nodes.Count; i++)
            {
                var axisI = nodes[i].Axis;
                if (axisI == null) continue;

                for (int j = i + 1; j < nodes.Count; j++)
                {
                    var axisJ = nodes[j].Axis;
                    if (axisJ == null) continue;

                    // 除共享一级面外，两折弯的轴线（与一级面上折弯对应平行边同向）须互相平行
                    if (!IsParallel(axisI, axisJ)) continue;

                    Face? connectedA = null;
                    Face? connectedB = null;
                    foreach (var fa in nodes[i].FirstLevelFaces)
                    {
                        foreach (var fb in nodes[j].FirstLevelFaces)
                        {
                            if (!IsSameFace(fa, fb)) continue;
                            connectedA = fa;
                            connectedB = fb;
                            break;
                        }
                        if (connectedA != null) break;
                    }
                    if (connectedA == null || connectedB == null) continue;

                    edges.Add(new BendEdge
                    {
                        NodeA = i,
                        NodeB = j,
                        ConnectedFirstFaceA = connectedA,
                        ConnectedFirstFaceB = connectedB
                    });
                }
            }
            return edges;
        }
    }
}
