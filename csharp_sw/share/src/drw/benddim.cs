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
    public class benddim
    {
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
        const double CrossArcTypicalStepSecondaryAreaLoMm2 = 200;

        const double CrossArcTypicalStepSecondaryAreaHiMm2 = 6000;
        const double InnerArcToSecondaryPreferredAreaLoMm2 = 1500;

        const double InnerArcToSecondaryPreferredAreaHiMm2 = 4000;
        const double InnerInnerMinEdgeLengthM = 0.001;
        static double _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
        static double _crossBendTargetThicknessM = 0.0018;
        const double InnerSecondaryNearestStepSlackM = 0.003;
        const double InterNodeLargeSpanPreferDistM = 0.08;

        static HashSet<int>? _placedMeasureValueBuckets;
        static List<(double distM, double areaAMm2, double areaBMm2)>? _interNodeAttemptedMeasures;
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
static bool FeatureDefinesOneBendData(Feature feat)
        {
            try
            {
                return feat.GetDefinition() is OneBendFeatureData;
            }
            catch
            {
                return false;
            }
        }

        static bool IsLinearSheetMetalBendSubFeature(Feature subFeat) =>
            string.Equals(subFeat.GetTypeName(), "OneBend", StringComparison.Ordinal)
            || string.Equals(subFeat.GetTypeName2() ?? "", "OneBend", StringComparison.Ordinal)
            || FeatureDefinesOneBendData(subFeat);

        static bool TryReadOneBendAngleDegrees(Feature bendFeat, out double bendAngleDeg)
        {
            bendAngleDeg = double.NaN;
            try
            {
                if (bendFeat.GetDefinition() is OneBendFeatureData ob)
                {
                    bendAngleDeg = ob.BendAngle * 180.0 / Math.PI;
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }
        static IEnumerable<Face> EnumerateFeatureFaces(Feature feat)
        {
            if (feat == null) yield break;
            object raw;
            try
            {
                raw = feat.GetFaces();
            }
            catch
            {
                yield break;
            }

            if (raw == null) yield break;
            if (raw is object[] arr)
            {
                foreach (var o in arr)
                {
                    if (o is Face f) yield return f;
                }

                yield break;
            }

            if (raw is Face one) yield return one;
        }
        static bool BendNodeIsAbout90Degrees(BendNode node)
        {
            if (double.IsNaN(node.BendAngleDeg)) return false;
            return Math.Abs(node.BendAngleDeg - 90.0) <= BendAngleNear90DegTolDeg;
        }
        static bool BendNodeAllowsInnerArcCenterSketchDimensions(BendNode node)
            => !BendNodeIsAbout90Degrees(node);

        static void LogBendAngleDimensionPolicy(Feature bendFeat, BendNode node)
        {
            double angDeg = node.BendAngleDeg;
            if (double.IsNaN(angDeg)) return;

            if (Math.Abs(angDeg - 90.0) <= BendAngleNear90DegTolDeg)
            {
                Console.WriteLine(
                    $"折弯「{bendFeat.Name}」角度≈90°（{angDeg:F1}°，容差±{BendAngleNear90DegTolDeg:F0}°）：本折弯二级面不标；外圆柱一级面—另一侧三级台阶面边—边（台阶面距约 5～100 mm）；节点间外圆柱非连接一级面边—边；不使用内弧中心标注");
                return;
            }

            Console.WriteLine(
                $"折弯「{bendFeat.Name}」非约90°（{angDeg:F1}°）：节点内两内一级面间标角度；内弧草图点—二级面；内弧草图点—外三级面；节点间双侧非约90°草图双点；与约90°邻接时草图点—邻折弯非共边一级面");
        }

        static BendNode? BuildBendNode(Feature bendFeat)
        {
            var node = new BendNode { BendFeature = bendFeat };

            if (TryReadOneBendAngleDegrees(bendFeat, out var angDeg))
                node.BendAngleDeg = angDeg;

            // 1. 找最大圆柱面（节点主圆柱）
            Face cylFace = null;
            double[] axis = null;
            double[] center = null;
            double maxArea = 0;

            foreach (Face f in EnumerateFeatureFaces(bendFeat))
            {
                if (!TryGetCylinderData(f, out var ctr, out var ax, out _)) continue;

                double area = f.GetArea();
                if (area > maxArea)
                {
                    maxArea = area;
                    axis = ax;
                    center = ctr;
                    cylFace = f;
                }
            }
            if (cylFace == null) return null;
            Console.WriteLine("最大圆柱面面积: " + maxArea * 1000000 + " mm^2");
            node.MainCylinderFace = cylFace;
            node.Axis = axis;
            node.Center = center;

            if (!double.IsNaN(node.BendAngleDeg))
                LogBendAngleDimensionPolicy(bendFeat, node);

            // 1.1 当前折弯通常有一对内/外圆柱面：半径小的是内圆柱，半径大的是外圆柱
            Face bendInnerCylinderFace = null;
            Face bendOuterCylinderFace = null;
            double minRadius = double.MaxValue;
            double maxRadius = double.MinValue;
            foreach (Face f in EnumerateFeatureFaces(bendFeat))
            {
                if (!TryGetCylinderData(f, out _, out var cylAxis, out var radius)) continue;
                if (!IsParallel(cylAxis, axis)) continue;

                if (radius < minRadius)
                {
                    minRadius = radius;
                    bendInnerCylinderFace = f;
                }

                if (radius > maxRadius)
                {
                    maxRadius = radius;
                    bendOuterCylinderFace = f;
                }
            }
            if (bendInnerCylinderFace != null && bendOuterCylinderFace != null && bendInnerCylinderFace != bendOuterCylinderFace)
                Console.WriteLine($"识别到折弯内外圆柱面：R内={minRadius * 1000:F2} mm, R外={maxRadius * 1000:F2} mm");
            node.InnerCylinderFace = bendInnerCylinderFace;
            node.OuterCylinderFace = bendOuterCylinderFace;

            // 2/3. 从外圆柱和内圆柱都收集一级面（每个节点应包含两侧共4个一级面）
            var firstLevelFaces = new List<Face>();
            int parallelEdgeCount = 0;
            var outerFirstLevelFaces = new List<Face>();
            var innerSourcedFirstLevelFaces = new List<Face>();
            if (bendOuterCylinderFace != null)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(bendOuterCylinderFace, axis, firstLevelFaces, outerFirstLevelFaces);
            if (bendInnerCylinderFace != null && bendInnerCylinderFace != bendOuterCylinderFace)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(
                    bendInnerCylinderFace, axis, firstLevelFaces, innerSourcedFirstLevelFaces);

            var innerArcFirstLevelFaces = BuildInnerArcFirstLevelFaceList(
                firstLevelFaces, outerFirstLevelFaces, innerSourcedFirstLevelFaces);

            Console.WriteLine("找到 " + parallelEdgeCount + " 条与轴线平行的边");
            if (firstLevelFaces.Count == 0) return null;
            Console.WriteLine("找到 " + firstLevelFaces.Count + " 个下一级面");
            Console.WriteLine("其中外圆柱来源一级面: " + outerFirstLevelFaces.Count + " 个");
            var innerArcAreaMm2 = innerArcFirstLevelFaces.Count > 0
                ? string.Join(", ", innerArcFirstLevelFaces.Select(f => $"{f.GetArea() * 1000000:F2}"))
                : "(无)";
            Console.WriteLine(
                $"其中内圆柱扫出一级面: {innerSourcedFirstLevelFaces.Count} 个，内弧一级面(剔除外一级): {innerArcFirstLevelFaces.Count} 个（面积 mm²: {innerArcAreaMm2}）");
            node.FirstLevelFaces = firstLevelFaces;
            node.OuterFirstLevelFaces = outerFirstLevelFaces;
            node.InnerFirstLevelFaces = innerArcFirstLevelFaces;

            // 4. 二级面：外圆柱一级面上与折弯轴平行的直线棱 → 邻面；遇圆柱/圆弧面则沿同向棱继续传递到下一平面（三级面当作二级面）
            var secondLevelPairs = new List<(Face sourceFirstFace, Face secondFace, Face? bridgeArcFace)>();
            int secondLevelParallelEdgeCount = 0;
            int secondLevelPropagatedThroughCylinder = 0;

            void TryAddSecondLevelPair(Face sourceFirstFace, Face adjacentFace)
            {
                if (!TryResolvePlaneSecondaryFaceThroughCylinder(
                        sourceFirstFace, adjacentFace, axis, out var resolved, out var bridgeArc) ||
                    resolved == null)
                    return;

                if (secondLevelPairs.Any(x =>
                        IsSameFace(x.secondFace, resolved) ||
                        FacesAreGeometricallySamePlane(x.secondFace, resolved)))
                    return;

                if (bridgeArc != null)
                    secondLevelPropagatedThroughCylinder++;

                if (!secondLevelPairs.Any(x =>
                        x.sourceFirstFace == sourceFirstFace &&
                        (IsSameFace(x.secondFace, resolved) ||
                         FacesAreGeometricallySamePlane(x.secondFace, resolved))))
                    secondLevelPairs.Add((sourceFirstFace, resolved, bridgeArc));
            }

            foreach (var face in outerFirstLevelFaces)
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine()) continue;

                    var lineParams = (double[])c.LineParams;
                    var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                    if (!IsParallel(edgeDir, axis))
                        continue;

                    secondLevelParallelEdgeCount++;
                    foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                        TryAddSecondLevelPair(face, f);
                }
            }

            if (secondLevelParallelEdgeCount > 0)
                Console.WriteLine("外圆柱一级面上找到 " + secondLevelParallelEdgeCount + " 条与轴线平行的边（用于引出二级面）");
            if (secondLevelPropagatedThroughCylinder > 0)
                Console.WriteLine("其中经圆柱/圆弧面传递到下一平面（三级作二级）: " + secondLevelPropagatedThroughCylinder + " 次");
            if (secondLevelPairs.Count == 0)
            {
                Console.WriteLine("未找到可用二级面：保留折弯节点，仅参与跨节点处理");
            }
            else
                Console.WriteLine("找到 " + secondLevelPairs.Count + " 个二级面（仅外圆柱一级面引出，面去重）");

            // 5. 二级面列表：同一平面只保留一条（面配对去重，不区分来源一级面重复）
            var secondaryFaces = new List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)>();
            foreach (var pair in secondLevelPairs)
            {
                var sourceFirstFace = pair.sourceFirstFace;
                var face = pair.secondFace;
                if (secondaryFaces.Any(x =>
                        IsSameFace(x.face, face) || FacesAreGeometricallySamePlane(x.face, face)))
                    continue;
                secondaryFaces.Add((face, "二级面", sourceFirstFace, pair.bridgeArcFace));
            }
            node.SecondaryFaces = secondaryFaces;

            return node;
        }

        static string FormatBendNodeContext(BendNode node, int nodeIndex)
        {
            var name = node.BendFeature?.Name;
            return string.IsNullOrEmpty(name) ? $"#{nodeIndex}" : $"#{nodeIndex} {name}";
        }

        static string FormatGraphEdgeContext(List<BendNode> nodes, BendEdge edge)
        {
            string nameA = nodes[edge.NodeA].BendFeature?.Name ?? "?";
            string nameB = nodes[edge.NodeB].BendFeature?.Name ?? "?";
            return $"#{edge.NodeA}:{nameA} ↔ #{edge.NodeB}:{nameB}";
        }

        static string FormatOuterFirstFaceAreaMm2(Face face) =>
            face == null ? "?" : $"{face.GetArea() * 1000000:F2}";

        static double GetFaceAreaMm2(Face face) => face == null ? 0 : face.GetArea() * 1000000;
        static double ResolveInnerInnerDisplayAngleDeg(double bendAngleDeg)
        {
            if (double.IsNaN(bendAngleDeg) || bendAngleDeg <= 0)
                return bendAngleDeg;
            return bendAngleDeg < 90.0 ? 180.0 - bendAngleDeg : bendAngleDeg;
        }

        static bool IsPlateThicknessScaleDistanceM(double dM) =>
            dM >= _crossBendTargetThicknessM * 0.45 && dM <= _crossBendTargetThicknessM * 2.5;

        /// <summary>内弧—二级斜棱开口：法向距须明显大于板厚/贴弧距离，且二级面不与内圆柱面相交。</summary>
        static bool IsViableInnerArcToSecondarySlantOpening(BendNode node, Face secFace, double arcPlaneDistM)
        {
            if (secFace == null || arcPlaneDistM < FaceDistStepPerpMinM)
                return false;
            if (IsPlateThicknessScaleDistanceM(arcPlaneDistM))
                return false;
            if (node.InnerCylinderFace != null && FacesIntersect(secFace, node.InnerCylinderFace))
                return false;
            return true;
        }

        static bool IsTypicalCrossArcStepSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= CrossArcTypicalStepSecondaryAreaLoMm2 && a <= CrossArcTypicalStepSecondaryAreaHiMm2;
        }

        static bool IsPreferredInnerArcToSecondaryArea(Face secFace)
        {
            if (secFace == null) return false;
            double a = GetFaceAreaMm2(secFace);
            return a >= InnerArcToSecondaryPreferredAreaLoMm2 && a <= InnerArcToSecondaryPreferredAreaHiMm2;
        }

        static int CompareSecondaryFaceForInnerArcPoint(
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) a,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) b)
        {
            bool aPref = IsPreferredInnerArcToSecondaryArea(a.face);
            bool bPref = IsPreferredInnerArcToSecondaryArea(b.face);
            if (aPref != bPref)
                return bPref.CompareTo(aPref);
            bool aTyp = IsTypicalCrossArcStepSecondaryArea(a.face);
            bool bTyp = IsTypicalCrossArcStepSecondaryArea(b.face);
            if (aTyp != bTyp)
                return bTyp.CompareTo(aTyp);
            return GetFaceAreaMm2(b.face).CompareTo(GetFaceAreaMm2(a.face));
        }

        /// <summary>内弧—二级面：优先非法向台阶带(5～100mm)的二级面，以便拾到 ~33mm 斜棱开口而非 ~49mm 法向距。</summary>
        static int CompareSecondaryFaceForInnerArcSlantOpening(
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) a,
            (Face face, string level, Face sourceFirstFace, Face? bridgeArcFace) b,
            double[] arcModelM)
        {
            bool aStep = TryPointToPlaneDistanceM(a.face, arcModelM, out var da) && IsStepBandDistanceM(da);
            bool bStep = TryPointToPlaneDistanceM(b.face, arcModelM, out var db) && IsStepBandDistanceM(db);
            if (aStep != bStep)
                return aStep.CompareTo(bStep);
            return CompareSecondaryFaceForInnerArcPoint(a, b);
        }

        static HashSet<Face> GetOrCreateInterNodeUsedFacesForNode(
            Dictionary<int, HashSet<Face>> byNode,
            int nodeIndex)
        {
            if (!byNode.TryGetValue(nodeIndex, out var set))
            {
                set = new HashSet<Face>(new ReferenceEqualityComparer<Face>());
                byNode[nodeIndex] = set;
            }

            return set;
        }

        static void RecordInterNodeOuterFirstFaceUsed(
            Dictionary<int, HashSet<Face>> byNode,
            List<BendDimInterNodeFaceReservation> reservations,
            List<BendNode> nodes,
            int nodeIndex,
            Face face,
            int partnerNodeIndex,
            BendEdge edge,
            double distM)
        {
            if (face == null) return;
            GetOrCreateInterNodeUsedFacesForNode(byNode, nodeIndex).Add(face);
            string edgeCtx = FormatGraphEdgeContext(nodes, edge);
            double areaMm2 = face.GetArea() * 1000000;
            reservations.Add(new BendDimInterNodeFaceReservation
            {
                NodeIndex = nodeIndex,
                Face = face,
                PartnerNodeIndex = partnerNodeIndex,
                EdgeCtx = edgeCtx,
                DistM = distM,
                AreaMm2 = areaMm2
            });
            Console.WriteLine(
                $"[benddim 节点间占用] {FormatBendNodeContext(nodes[nodeIndex], nodeIndex)} · 外一级面 {areaMm2:F2} mm² · 节点间 {edgeCtx} · 面距 {distM * 1000:F2} mm · 对面 {FormatBendNodeContext(nodes[partnerNodeIndex], partnerNodeIndex)}");
        }

        static bool IsOuterFirstFaceUsedInInterNodeOnBend(
            Dictionary<int, HashSet<Face>> byNode,
            int nodeIndex,
            Face face) =>
            byNode.TryGetValue(nodeIndex, out var set) && set.Contains(face);

        static string? DescribeInterNodeReservationOnBend(
            List<BendDimInterNodeFaceReservation> reservations,
            int nodeIndex,
            Face face)
        {
            foreach (var r in reservations)
            {
                if (r.NodeIndex != nodeIndex || !IsSameFace(r.Face, face))
                    continue;
                return $"节点间 {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，占用面 {r.AreaMm2:F2} mm²，对面 #{r.PartnerNodeIndex}";
            }

            return null;
        }

        static void PrintInterNodeOuterFirstReservationsSummary(
            List<BendDimInterNodeFaceReservation> reservations,
            List<BendNode> nodes)
        {
            if (reservations.Count == 0)
            {
                Console.WriteLine("[benddim 节点间占用] 本命令无节点间外一级面占用记录");
                return;
            }

            Console.WriteLine($"[benddim 节点间占用] 汇总（共 {reservations.Count} 条，按折弯节点分组；仅阻塞本节点内跨折弯一级—二级）：");
            foreach (var g in reservations.GroupBy(r => r.NodeIndex).OrderBy(x => x.Key))
            {
                var node = nodes[g.Key];
                Console.WriteLine($"  {FormatBendNodeContext(node, g.Key)}：");
                foreach (var r in g)
                    Console.WriteLine(
                        $"    外一级 {r.AreaMm2:F2} mm² ← {r.EdgeCtx}，面距 {r.DistM * 1000:F2} mm，对面 #{r.PartnerNodeIndex} {nodes[r.PartnerNodeIndex].BendFeature?.Name ?? "?"}");
            }
        }
static double AcuteAngleBetweenPlanesDegrees(double[] n1, double[] n2)
        {
            double dot = n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2];
            dot = Math.Max(-1, Math.Min(1, dot));
            double ang = Math.Acos(dot) * 180 / Math.PI;
            return ang > 90 ? 180 - ang : ang;
        }

        static bool TryGetPlaneUnitNormal(Face face, out double nx, out double ny, out double nz)
        {
            nx = ny = nz = 0;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            double len = Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
            if (len < 1e-12) return false;
            nx = p[0] / len;
            ny = p[1] / len;
            nz = p[2] / len;
            return true;
        }
        static bool TryGetPointOnPlane(Face face, out double[]? point)
        {
            point = null;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            if (p == null || p.Length < 4) return false;
            double len2 = p[0] * p[0] + p[1] * p[1] + p[2] * p[2];
            if (len2 < 1e-24) return false;
            double root = p[3];
            point = new[] { p[0] * root / len2, p[1] * root / len2, p[2] * root / len2 };
            return true;
        }
        static bool TryGetFaceInteriorPoint(Face face, out double[]? point)
        {
            point = null;
            if (face == null)
                return false;

            double sx = 0, sy = 0, sz = 0;
            int n = 0;
            var seen = new HashSet<string>();
            foreach (Edge e in (object[])face.GetEdges())
            {
                foreach (var vObj in new object[] { e.GetStartVertex(), e.GetEndVertex() })
                {
                    if (vObj is not Vertex v)
                        continue;
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3)
                        continue;
                    string key = $"{p[0]:F6}|{p[1]:F6}|{p[2]:F6}";
                    if (!seen.Add(key))
                        continue;
                    sx += p[0];
                    sy += p[1];
                    sz += p[2];
                    n++;
                }
            }

            if (n > 0)
            {
                point = new[] { sx / n, sy / n, sz / n };
                return true;
            }

            return TryGetPointOnPlane(face, out point);
        }
        const double CoplanarPlanePerpTolM = 0.002;
        const double FaceDistPreferInPlaneOverPerpMarginM = 0.02;
        const double FaceDistStepPerpMinM = 0.005;
        const double FaceDistStepPerpMaxM = 0.10;
        const double InterNodeSmallPerpMaxM = 0.015;
        const double InterNodeSpanPreferMinM = 0.035;
        const double InterNodeSpanPreferMaxM = 0.120;
        const double InterNodeLargeVtxSpanMinM = 0.080;
        const double InterNodeLargeVtxSpanMaxM = 0.250;
        static bool TryPointToPlaneDistanceM(Face planeFace, double[] point, out double distM)
        {
            distM = 0;
            var s = (Surface)planeFace.GetSurface();
            if (!s.IsPlane()) return false;
            var p = (double[])s.PlaneParams;
            if (p == null || p.Length < 4 || point == null || point.Length < 3) return false;
            double len = Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
            if (len < 1e-12) return false;
            distM = Math.Abs((p[0] * point[0] + p[1] * point[1] + p[2] * point[2] - p[3]) / len);
            return true;
        }
        static bool TryGetBendMeasureDirectionInPlane(Face face, double[] bendAxis, out double[]? dir)
        {
            dir = null;
            if (bendAxis == null || !TryGetPlaneUnitNormal(face, out var nx, out var ny, out var nz))
                return false;

            double cx = ny * bendAxis[2] - nz * bendAxis[1];
            double cy = nz * bendAxis[0] - nx * bendAxis[2];
            double cz = nx * bendAxis[1] - ny * bendAxis[0];
            double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (len < 1e-9)
                return false;

            dir = new[] { cx / len, cy / len, cz / len };
            return true;
        }

        static void AccumulateFaceProjectionIntervalOnDirection(
            Face face,
            double[] dir,
            ref double minT,
            ref double maxT)
        {
            foreach (Edge e in (object[])face.GetEdges())
            {
                foreach (var vObj in new object[] { e.GetStartVertex(), e.GetEndVertex() })
                {
                    if (vObj is not Vertex v) continue;
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3) continue;
                    double t = p[0] * dir[0] + p[1] * dir[1] + p[2] * dir[2];
                    if (t < minT) minT = t;
                    if (t > maxT) maxT = t;
                }
            }
        }
        static double IntervalGapAlongDirection(Face faceA, Face faceB, double[] dir)
        {
            double minA = double.MaxValue, maxA = double.MinValue;
            double minB = double.MaxValue, maxB = double.MinValue;
            AccumulateFaceProjectionIntervalOnDirection(faceA, dir, ref minA, ref maxA);
            AccumulateFaceProjectionIntervalOnDirection(faceB, dir, ref minB, ref maxB);
            if (minA > maxA || minB > maxB)
                return 0;

            if (maxA < minB - 1e-9)
                return minB - maxA;
            if (maxB < minA - 1e-9)
                return minA - maxB;
            return 0;
        }

        static double TryParallelPlaneInPlaneSeparationM(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (bendAxis == null ||
                !ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return 0;

            double best = 0;
            if (TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) && dimDir != null)
                best = Math.Max(best, IntervalGapAlongDirection(faceA, faceB, dimDir));

            double axLen = Math.Sqrt(
                bendAxis[0] * bendAxis[0] + bendAxis[1] * bendAxis[1] + bendAxis[2] * bendAxis[2]);
            if (axLen > 1e-9)
            {
                var axUnit = new[]
                {
                    bendAxis[0] / axLen,
                    bendAxis[1] / axLen,
                    bendAxis[2] / axLen
                };
                best = Math.Max(best, IntervalGapAlongDirection(faceA, faceB, axUnit));
            }

            return best;
        }
        static double MinVertexSeparationBetweenFacesM(Face faceA, Face faceB) =>
            MinVertexSeparationBetweenFacesM(faceA, faceB, out _, out _);

        static double MinVertexSeparationBetweenFacesM(
            Face faceA,
            Face faceB,
            out double[]? bestOnA,
            out double[]? bestOnB)
        {
            bestOnA = bestOnB = null;
            double min = double.MaxValue;
            foreach (Edge ea in (object[])faceA.GetEdges())
            {
                foreach (Edge eb in (object[])faceB.GetEdges())
                {
                    if (!TryGetEdgeLineEndpointsModel(ea, out var pa0, out var pa1, out _) ||
                        !TryGetEdgeLineEndpointsModel(eb, out var pb0, out var pb1, out _))
                        continue;
                    foreach (var pa in new[] { pa0, pa1 })
                    {
                        foreach (var pb in new[] { pb0, pb1 })
                        {
                            double d = Distance3D(pa, pb);
                            if (d < min)
                            {
                                min = d;
                                bestOnA = pa;
                                bestOnB = pb;
                            }
                        }
                    }
                }
            }

            return min >= double.MaxValue * 0.5 ? 0 : min;
        }
        static bool TryGetMinVertexSeparationUnitDirection(
            Face faceA,
            Face faceB,
            out double[]? unitDir,
            out double separationM)
        {
            unitDir = null;
            separationM = MinVertexSeparationBetweenFacesM(faceA, faceB, out var onA, out var onB);
            if (separationM <= 1e-9 || onA == null || onB == null)
                return false;
            return TryNormalize3(Subtract3(onA, onB), out unitDir);
        }
        static double MinVertexSeparationBetweenEdgesM(
            Edge edgeA,
            Edge edgeB,
            out double[]? bestOnA,
            out double[]? bestOnB)
        {
            bestOnA = bestOnB = null;
            if (!TryGetEdgeLineEndpointsModel(edgeA, out var pa0, out var pa1, out _) ||
                !TryGetEdgeLineEndpointsModel(edgeB, out var pb0, out var pb1, out _))
                return 0;

            double min = double.MaxValue;
            foreach (var pa in new[] { pa0, pa1 })
            {
                foreach (var pb in new[] { pb0, pb1 })
                {
                    double d = Distance3D(pa, pb);
                    if (d < min)
                    {
                        min = d;
                        bestOnA = pa;
                        bestOnB = pb;
                    }
                }
            }

            return min >= double.MaxValue * 0.5 ? 0 : min;
        }

        static double Dot3(double[] a, double[] b) =>
            a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        static double[] Subtract3(double[] a, double[] b) =>
            new[] { b[0] - a[0], b[1] - a[1], b[2] - a[2] };

        static bool TryNormalize3(double[] v, out double[] unit)
        {
            unit = v;
            if (v == null || v.Length < 3)
                return false;
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12)
                return false;
            unit = new[] { v[0] / len, v[1] / len, v[2] / len };
            return true;
        }
        static double GetSeparationAlongUnitDirection(double[] pointA, double[] pointB, double[] unitDir) =>
            Math.Abs(Dot3(Subtract3(pointA, pointB), unitDir));
        static bool TryOrientPlaneNormalTowardFace(Face faceA, Face faceB, out double[] unitNormal)
        {
            unitNormal = Array.Empty<double>();
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return false;

            if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null &&
                TryGetFaceInteriorPoint(faceA, out var probeA) && probeA != null)
            {
                double dot = (probeB[0] - probeA[0]) * nx + (probeB[1] - probeA[1]) * ny +
                             (probeB[2] - probeA[2]) * nz;
                if (dot < 0)
                {
                    nx = -nx;
                    ny = -ny;
                    nz = -nz;
                }
            }

            unitNormal = new[] { nx, ny, nz };
            return true;
        }
        static bool TryResolveFacePairMeasureUnitDirection(
            Face faceA,
            Face faceB,
            double[]? bendAxis,
            double referenceDistM,
            out double[]? unitDir)
        {
            unitDir = null;
            if (faceA == null || faceB == null)
                return false;

            GetParallelPlaneDistanceBreakdownM(
                faceA, faceB, bendAxis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out var dPicked, out var parallel, out _);

            if (!parallel)
                return false;

            if (!TryOrientPlaneNormalTowardFace(faceA, faceB, out var normal))
                return false;

            double refD = referenceDistM > 1e-9 ? referenceDistM : dPicked;
            double slack = refD > 1e-6 ? GetDimensionMatchSlackM(refD) : 1e-4;
            if (refD >= 0.015)
                slack = Math.Max(slack, 0.002);

            bool Matches(double d) => !double.IsNaN(d) && d > 1e-9 && Math.Abs(d - refD) <= slack;

            double dInBend = bendAxis != null ? TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis) : 0;

            // 节点间 ~30 mm：ref 与顶点跨距一致时沿顶点方向量，勿落回面内 2 mm 导致拾取校验失败
            if (Matches(dMinVtx) &&
                TryGetMinVertexSeparationUnitDirection(faceA, faceB, out var vtxDir, out _) &&
                vtxDir != null)
            {
                unitDir = vtxDir;
                return true;
            }

            // 与节点间面距一致：先匹配沿折弯/面内分量，再匹配法向（避免 ref=50 却用法向校 101 mm）
            if (Matches(dAlong) && bendAxis != null && TryNormalize3(bendAxis, out var axDir))
            {
                unitDir = axDir;
                return true;
            }

            if (bendAxis != null &&
                TryGetBendMeasureDirectionInPlane(faceA, bendAxis, out var dimDir) &&
                dimDir != null &&
                Matches(dInBend) &&
                TryNormalize3(dimDir, out var bendInPlaneDir))
            {
                if (TryGetFaceInteriorPoint(faceB, out var probeB) && probeB != null &&
                    TryGetFaceInteriorPoint(faceA, out var probeA) && probeA != null)
                {
                    double along = Dot3(Subtract3(probeA, probeB), bendInPlaneDir);
                    if (along < 0)
                        bendInPlaneDir = new[] { -bendInPlaneDir[0], -bendInPlaneDir[1], -bendInPlaneDir[2] };
                }

                unitDir = bendInPlaneDir;
                return true;
            }

            if (Matches(dInPlane) &&
                MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out var inPlaneDir) > 1e-9 &&
                inPlaneDir != null && TryNormalize3(inPlaneDir, out var ipDir))
            {
                unitDir = ipDir;
                return true;
            }

            if (Matches(dPerp))
            {
                unitDir = normal;
                return true;
            }

            if (Matches(dPicked))
            {
                if (IsStepBandDistanceM(dPerp) || (!double.IsNaN(dPerp) && dPerp > 1e-9 &&
                    (double.IsNaN(dAlong) || dPerp >= dAlong) &&
                    (dInPlane < 1e-9 || dPerp >= dInPlane)))
                {
                    unitDir = normal;
                    return true;
                }

                double span = Math.Max(dAlong, Math.Max(dInPlane, dMinVtx));
                if (Math.Abs(span - refD) <= slack)
                {
                    if (dAlong >= dInPlane - 1e-9 && dAlong >= dMinVtx - 1e-9 &&
                        bendAxis != null && TryNormalize3(bendAxis, out axDir))
                    {
                        unitDir = axDir;
                        return true;
                    }

                    if (dInPlane > 1e-9 &&
                        MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out inPlaneDir) > 1e-9 &&
                        inPlaneDir != null && TryNormalize3(inPlaneDir, out ipDir))
                    {
                        unitDir = ipDir;
                        return true;
                    }
                }
            }

            unitDir = normal;
            return true;
        }
        static bool TryGetEdgeMidpointSeparationM(
            Edge edgeA,
            Edge edgeB,
            ISldWorks? swApp,
            View? view,
            out double[]? midA,
            out double[]? midB,
            out double separationM,
            Face? measureFaceA = null,
            Face? measureFaceB = null,
            double[]? bendAxis = null,
            double referenceDistM = 0)
        {
            midA = midB = null;
            separationM = 0;
            if (swApp != null && view != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, edgeA, out midA) && midA != null &&
                TryGetEdgeDrawingAnchorModel(swApp, view, edgeB, out midB) && midB != null)
            {
                separationM = GetAnchorSeparationForFaceDistanceCheck(
                    swApp, view, midA, midB, measureFaceA, measureFaceB, bendAxis, referenceDistM);
                return separationM > 1e-9;
            }

            if (!TryGetEdgeMidpointModel(edgeA, out midA) || midA == null ||
                !TryGetEdgeMidpointModel(edgeB, out midB) || midB == null)
                return false;
            separationM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, midA, midB, measureFaceA, measureFaceB, bendAxis, referenceDistM);
            return separationM > 1e-9;
        }

        static double MinDistancePointToSegment(double[] p, double[] a, double[] b)
        {
            var ab = new[] { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
            double ab2 = ab[0] * ab[0] + ab[1] * ab[1] + ab[2] * ab[2];
            if (ab2 < 1e-18)
                return Distance3D(p, a);
            double t = ((p[0] - a[0]) * ab[0] + (p[1] - a[1]) * ab[1] + (p[2] - a[2]) * ab[2]) / ab2;
            t = Math.Max(0, Math.Min(1, t));
            var q = new[] { a[0] + ab[0] * t, a[1] + ab[1] * t, a[2] + ab[2] * t };
            return Distance3D(p, q);
        }
        static bool TrySnapModelPointOntoFacePlane(Face face, double[] pointIn, out double[]? onPlane)
        {
            onPlane = null;
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane() || pointIn == null || pointIn.Length < 3)
                return false;
            var pl = (double[])s.PlaneParams;
            if (pl == null || pl.Length < 4)
                return false;
            double len = Math.Sqrt(pl[0] * pl[0] + pl[1] * pl[1] + pl[2] * pl[2]);
            if (len < 1e-12)
                return false;
            double signedDist = (pl[0] * pointIn[0] + pl[1] * pointIn[1] + pl[2] * pointIn[2] - pl[3]) / len;
            onPlane = new[]
            {
                pointIn[0] - pl[0] / len * signedDist,
                pointIn[1] - pl[1] / len * signedDist,
                pointIn[2] - pl[2] / len * signedDist
            };
            return true;
        }
        static bool IsModelPointOnTargetPlane(Face face, double[] point, double maxDistM = 0.0002)
        {
            if (face == null || point == null || point.Length < 3)
                return false;
            if (!TryPointToPlaneDistanceM(face, point, out var d))
                return false;
            return d <= maxDistM;
        }
        static double MaxInPlaneProjectionGapBetweenFacesM(Face faceA, Face faceB) =>
            MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB, out _);

        static double MaxInPlaneProjectionGapBetweenFacesM(
            Face faceA,
            Face faceB,
            out double[]? gapUnitDir)
        {
            gapUnitDir = null;
            if (!TryGetPlaneUnitNormal(faceA, out var nx, out var ny, out var nz))
                return 0;

            // u = n × Z
            double ux = ny;
            double uy = -nx;
            double uz = 0;
            double uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            if (uLen < 1e-9)
            {
                ux = 0;
                uy = nz;
                uz = -ny;
                uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            }

            if (uLen < 1e-9)
                return 0;

            ux /= uLen;
            uy /= uLen;
            uz /= uLen;

            double vx = ny * uz - nz * uy;
            double vy = nz * ux - nx * uz;
            double vz = nx * uy - ny * ux;
            double vLen = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (vLen < 1e-9)
            {
                gapUnitDir = new[] { ux, uy, uz };
                return IntervalGapAlongDirection(faceA, faceB, gapUnitDir);
            }

            vx /= vLen;
            vy /= vLen;
            vz /= vLen;

            double gu = IntervalGapAlongDirection(faceA, faceB, new[] { ux, uy, uz });
            double gv = IntervalGapAlongDirection(faceA, faceB, new[] { vx, vy, vz });
            if (gu >= gv)
            {
                gapUnitDir = new[] { ux, uy, uz };
                return gu;
            }

            gapUnitDir = new[] { vx, vy, vz };
            return gv;
        }
        static double PickParallelPlaneFaceDistanceM(
            double dPerp,
            double dInBend,
            double dInPlaneGap,
            double dMinVertex,
            bool parallel)
        {
            // 外圆柱一级面—二级面台阶（约 20～40 mm）：法向距即标注面距，勿用面内 568 斜距
            if (!double.IsNaN(dPerp) &&
                dPerp >= FaceDistStepPerpMinM &&
                dPerp <= FaceDistStepPerpMaxM)
                return dPerp;

            double dSpan = Math.Max(dInBend, dInPlaneGap);
            if (parallel && dPerp < CoplanarPlanePerpTolM && dMinVertex > dSpan + 1e-9)
                dSpan = dMinVertex;

            if (!double.IsNaN(dPerp))
            {
                if (dPerp < CoplanarPlanePerpTolM && dSpan > dPerp + 1e-9)
                    return dSpan;

                if (dSpan > dPerp + FaceDistPreferInPlaneOverPerpMarginM)
                    return dSpan;

                return Math.Max(dPerp, dSpan);
            }

            return dSpan;
        }
        static bool IsAbout90DegreesBetweenPlanes(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return Math.Abs(acute - 90) <= tolDeg;
        }
        static bool ArePlanesParallelWithinTolerance(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return acute <= tolDeg;
        }
        static bool TryGetEdgeProjectionLengths(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double lenModelM,
            out double lenSheet2dM)
        {
            lenModelM = lenSheet2dM = 0;
            if (!TryGetEdgeLineEndpointsModel(edge, out var p0, out var p1, out lenModelM))
                return false;
            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;
            lenSheet2dM = Distance2D(x0, y0, x1, y1);
            return true;
        }
        static bool IsEdgeEdgeOnInDrawingView(ISldWorks swApp, View view, Edge edge)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var len3, out var len2))
                return false;
            return len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
        }
        static bool TryGetEdgeDrawingAnchorForView(
            ISldWorks swApp,
            View view,
            Edge edge,
            out double[] modelAnchor,
            out double sheetX,
            out double sheetY,
            out string anchorSource)
        {
            modelAnchor = Array.Empty<double>();
            sheetX = sheetY = double.NaN;
            anchorSource = "";
            if (!TryGetEdgeLineEndpointsModel(edge, out var p0, out var p1, out _))
                return false;

            if (!TryModelPointToSheetXY(swApp, view, p0, out var x0, out var y0) ||
                !TryModelPointToSheetXY(swApp, view, p1, out var x1, out var y1))
                return false;

            sheetX = (x0 + x1) * 0.5;
            sheetY = (y0 + y1) * 0.5;
            modelAnchor = new[]
            {
                (p0[0] + p1[0]) * 0.5,
                (p0[1] + p1[1]) * 0.5,
                (p0[2] + p1[2]) * 0.5
            };

            if (IsEdgeEdgeOnInDrawingView(swApp, view, edge))
            {
                double sheetSpanMm = Distance2D(x0, y0, x1, y1) * 1000.0;
                anchorSource = $"边线棱·端点投影中点(图纸Δ{sheetSpanMm:F2}mm)";
                return true;
            }

            anchorSource = "3D棱中点";
            return true;
        }
        static bool TryGetEdgeDrawingAnchorModel(
            ISldWorks? swApp,
            View? view,
            Edge edge,
            out double[]? anchor)
        {
            anchor = null;
            if (swApp != null && view != null &&
                TryGetEdgeDrawingAnchorForView(swApp, view, edge, out var a, out _, out _, out _))
            {
                anchor = a;
                return true;
            }

            return TryGetEdgeMidpointModel(edge, out anchor);
        }
        static bool IsEdgeUsableForDrawingDimensionAnchor(
            ISldWorks swApp, View view, Edge edge, bool allowEdgeOnInView = false)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var lenModelM, out var lenSheet2d))
                return false;
            if (lenSheet2d > VisibleEdgeEdgeOnSheetLenMaxM)
                return true;
            if (!allowEdgeOnInView || lenModelM < 1e-6)
                return false;
            if (IsEdgeEdgeOnInDrawingView(swApp, view, edge))
                return true;
            return swApp != null && view != null && FindVisibleEdge(swApp, view, edge) != null;
        }

        static void PruneEdgeOnEdgesFromList(ISldWorks swApp, View view, List<Edge> edges, bool allowEdgeOnInView = false)
        {
            if (allowEdgeOnInView)
                return;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, edges[i]))
                    edges.RemoveAt(i);
            }
        }
        static bool TryModelPointToDrawingDocSpace(
            ISldWorks swApp, View view, double[] model3, out double docX, out double docY, out double docZ)
        {
            docX = docY = docZ = 0;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null) return false;
                var mp = (MathPoint)math.CreatePoint(model3);
                if (mp == null) return false;
                var modelToSheet = (MathTransform)view.ModelToViewTransform;
                if (modelToSheet == null) return false;
                mp = (MathPoint)mp.MultiplyTransform(modelToSheet);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3) return false;
                docX = arr[0];
                docY = arr[1];
                docZ = arr[2];
                return true;
            }
            catch
            {
                return false;
            }
        }
        static bool TryModelPointToSheetXY(ISldWorks swApp, View view, double[] model3, out double sheetX, out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out sheetX, out sheetY, out _))
                return false;
            return true;
        }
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
                if (IsStepBandDistanceM(measuredM))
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
        /// <summary>节点间 SelectByRay/棱中点直接建尺（跳过期望校验）；草图点—面路径（如节点间内弧点—非共边面）不在此列。</summary>
        static bool BendDimIsInterNodeDirectPlaceLogTag(string logTag) =>
            !string.IsNullOrEmpty(logTag) &&
            logTag.StartsWith("节点间·", StringComparison.Ordinal);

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
                if (registerUniqueMeasure &&
                    TryGetDisplayDimensionSystemValueM(added, out var interMeasuredM) &&
                    !TryRegisterUniqueMeasureValue(interMeasuredM, out failReason))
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

        static void ResetBendDimSelectByRayDebug()
        {
            _selectByRayProbes.Clear();
        }

        static void ResetBendDimNonParallelEdgeMidpointDebug()
        {
            _nonParallelEdgeMidpointAnchorEdges.Clear();
            _nonParallelEdgeMidpointAnchors.Clear();
        }

        static void ResetBendDimFaceEdgeMidpointDebug()
        {
            _faceEdgeMidpointProbes.Clear();
            _faceEdgeMidpointDedupeKeys.Clear();
        }

        static bool BendDimTryRecordFaceEdgeMidpointDeduped(
            ISldWorks swApp,
            View view,
            double[] modelMid,
            string dedupeScope,
            string nodeLabel,
            string pairLabel,
            string pointKind,
            double edgeLenM,
            double faceDistM,
            double sheetX = double.NaN,
            double sheetY = double.NaN,
            string anchorSource = "")
        {
            if (!BendDimDebugDrawFaceEdgeMidpoints || modelMid == null || modelMid.Length < 3)
                return false;

            string dedupeKey =
                $"{dedupeScope}|{modelMid[0]:F6}|{modelMid[1]:F6}|{modelMid[2]:F6}";
            if (!_faceEdgeMidpointDedupeKeys.Add(dedupeKey))
                return false;

            if (double.IsNaN(sheetX) || double.IsNaN(sheetY))
            {
                if (!TryModelPointToSheetXY(swApp, view, modelMid, out sheetX, out sheetY))
                {
                    sheetX = double.NaN;
                    sheetY = double.NaN;
                }
            }

            _faceEdgeMidpointProbes.Add(new BendDimFaceEdgeMidpointProbe
            {
                Index = _faceEdgeMidpointProbes.Count + 1,
                Model = new[] { modelMid[0], modelMid[1], modelMid[2] },
                SheetX = sheetX,
                SheetY = sheetY,
                AnchorSource = anchorSource ?? "",
                NodeLabel = nodeLabel ?? "",
                PairLabel = pairLabel ?? "",
                PointKind = pointKind ?? "",
                EdgeLenMm = edgeLenM * 1000.0,
                FaceDistMm = faceDistM * 1000.0
            });
            return true;
        }

        static List<(double sheetX, double sheetY, double lenMm)> BuildSharedEdgeSheetAnchors(
            ISldWorks swApp,
            View view,
            Face outerFirstFace,
            Face secondaryFace)
        {
            var list = new List<(double, double, double)>();
            foreach (var se in CollectSharedLineEdgesBetweenFaces(outerFirstFace, secondaryFace))
            {
                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, se, out _, out var sx, out var sy, out _))
                    continue;
                if (double.IsNaN(sx) || double.IsNaN(sy))
                    continue;
                list.Add((sx, sy, GetEdgeLengthModel(se) * 1000.0));
            }

            return list;
        }

        static bool SheetAnchorNearSharedEdge(
            double sheetX,
            double sheetY,
            List<(double sheetX, double sheetY, double lenMm)> sharedAnchors,
            out double nearestSharedLenMm)
        {
            nearestSharedLenMm = 0;
            if (sharedAnchors == null || sharedAnchors.Count == 0)
                return false;

            double best = double.MaxValue;
            foreach (var s in sharedAnchors)
            {
                double d = Distance2D(sheetX, sheetY, s.sheetX, s.sheetY);
                if (d < best)
                {
                    best = d;
                    nearestSharedLenMm = s.lenMm;
                }
            }

            return best <= BendDimDebugSharedEdgeSheetCoincidenceTolM;
        }
        static void BendDimCollectOuterFirstLevelNonSharedMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] axis,
            BendNode node,
            int nodeIndex,
            Face outerFirstFace,
            Face secondaryFace,
            string secondaryLevel)
        {
            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            double faceDistM = FaceToFaceDistance(outerFirstFace, secondaryFace, node.Axis, innerFirstToSecond: true);
            string pairLabel = $"节点内·{secondaryLevel}·面距{faceDistM * 1000:F0}mm";
            string dedupeScope = $"{nodeLabel}|{pairLabel}|一级非公共棱";

            var edges = GetEdgesForDimension(
                outerFirstFace, axis, "一级面", false, swApp, view, allowEdgeOnInView: true, logCandidates: false);
            int pruned = PruneEdgesSharedWithOtherFace(edges, secondaryFace);
            var sharedSheet = BuildSharedEdgeSheetAnchors(swApp, view, outerFirstFace, secondaryFace);

            if (BendDimDebugDrawFaceEdgeMidpoints)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · {pairLabel} · 一级面非公共棱 {edges.Count} 条（已剔除公共 {pruned} 条，公共棱图纸锚点 {sharedSheet.Count} 个）");
                foreach (var se in CollectSharedLineEdgesBetweenFaces(outerFirstFace, secondaryFace))
                {
                    if (!TryGetEdgeLineEndpointsModel(se, out var p0, out var p1, out var len)) continue;
                    TryGetEdgeProjectionLengths(swApp, view, se, out _, out var l2);
                    TryGetEdgeDrawingAnchorForView(
                        swApp, view, se, out _, out var sx, out var sy, out _);
                    string sheet = double.IsNaN(sx)
                        ? "—"
                        : $"图纸XY({sx * 1000:F2},{sy * 1000:F2})";
                    Console.WriteLine(
                        $"    公共棱 L={len * 1000:F1}mm 投影≈{l2 * 1000:F2}mm {sheet} " +
                        $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                        $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
                }
            }

            int skippedCoincident = 0;
            foreach (var e in edges)
            {
                if (EdgeIsSharedWithFace(e, secondaryFace))
                    continue;

                if (!TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                    continue;

                bool edgeOn = len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
                bool visibleOnSheet = len2 > VisibleEdgeEdgeOnSheetLenMaxM;
                if (!edgeOn && !visibleOnSheet)
                    continue;

                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, e, out var anchor, out var sheetX, out var sheetY, out var anchorSrc))
                    continue;

                string kind = visibleOnSheet ? "外一级·非公共·可见棱" : "外一级·非公共·边线棱";
                if (!visibleOnSheet &&
                    SheetAnchorNearSharedEdge(sheetX, sheetY, sharedSheet, out var nearSharedLen))
                {
                    skippedCoincident++;
                    if (BendDimDebugDrawFaceEdgeMidpoints)
                    {
                        Console.WriteLine(
                            $"    跳过边线棱(与公共棱图纸同点，Δ≤{BendDimDebugSharedEdgeSheetCoincidenceTolM * 1000:F1}mm) " +
                            $"L={len3 * 1000:F1}mm 近公共L≈{nearSharedLen:F1}mm 图纸XY({sheetX * 1000:F2},{sheetY * 1000:F2})");
                    }

                    continue;
                }

                BendDimTryRecordFaceEdgeMidpointDeduped(
                    swApp, view, anchor, dedupeScope, nodeLabel, pairLabel,
                    kind, len3, faceDistM, sheetX, sheetY, anchorSrc);
            }

            if (BendDimDebugDrawFaceEdgeMidpoints && skippedCoincident > 0)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · 已跳过 {skippedCoincident} 条边线棱（图纸位置与公共棱重合，请对照「外一级·非公共·可见棱」草图点）");
            }
        }
        static void BendDimCollectSecondaryFaceNonSharedMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] axis,
            BendNode node,
            int nodeIndex,
            Face outerFirstFace,
            Face secondaryFace,
            string secondaryLevel)
        {
            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            double faceDistM = FaceToFaceDistance(outerFirstFace, secondaryFace, node.Axis, innerFirstToSecond: true);
            string pairLabel = $"节点内·{secondaryLevel}·面距{faceDistM * 1000:F0}mm";
            string dedupeScope = $"{nodeLabel}|{pairLabel}|二级非公共棱";

            var edges = GetEdgesForDimension(
                secondaryFace, axis, secondaryLevel, false, swApp, view, allowEdgeOnInView: true, logCandidates: false);
            int pruned = PruneEdgesSharedWithOtherFace(edges, outerFirstFace);

            if (BendDimDebugDrawFaceEdgeMidpoints)
            {
                Console.WriteLine(
                    $"  [棱中点调试] {nodeLabel} · {pairLabel} · 二级面非公共棱 {edges.Count} 条（已剔除公共 {pruned} 条）");
            }

            foreach (var e in edges)
            {
                if (EdgeIsSharedWithFace(e, outerFirstFace))
                    continue;
                if (!TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                    continue;

                bool edgeOn = len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
                bool visibleOnSheet = len2 > VisibleEdgeEdgeOnSheetLenMaxM;
                if (!edgeOn && !visibleOnSheet)
                    continue;

                if (!TryGetEdgeDrawingAnchorForView(
                        swApp, view, e, out var anchor, out var sheetX, out var sheetY, out var anchorSrc))
                    continue;

                string kind = visibleOnSheet ? "二级·非公共·可见棱" : "二级·非公共·边线棱";
                BendDimTryRecordFaceEdgeMidpointDeduped(
                    swApp, view, anchor, dedupeScope, nodeLabel, pairLabel,
                    kind, len3, faceDistM, sheetX, sheetY, anchorSrc);
            }
        }
        static void BendDimCollectInnerArcMidpointDebug(
            ISldWorks swApp,
            View view,
            BendNode node,
            int nodeIndex)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null)
                return;

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcMid) || arcMid == null)
                return;

            string nodeLabel = FormatBendNodeContext(node, nodeIndex);
            string dedupeScope = $"{nodeLabel}|内弧中点";
            BendDimTryRecordFaceEdgeMidpointDeduped(
                swApp, view, arcMid, dedupeScope, nodeLabel, "内圆弧轮廓",
                "内弧中点", 0, 0);
        }

        static double GetEdgeLengthModel(Edge edge)
        {
            return TryGetEdgeLineEndpointsModel(edge, out _, out _, out var len) ? len : 0;
        }
        static void BendDimCollectFaceEdgeMidpointsDebug(
            ISldWorks swApp,
            View view,
            double[] xformData,
            List<BendNode> bendNodes,
            List<BendEdge> graphEdges)
        {
            if (view == null || bendNodes == null)
                return;

            int visibleNonSharedCount = 0;
            int edgeOnNonSharedCount = 0;
            int arcCount = 0;

            for (int nodeIndex = 0; nodeIndex < bendNodes.Count; nodeIndex++)
            {
                var node = bendNodes[nodeIndex];
                var axis = node.Axis;
                if (axis == null || !IsBendAxisNormalToDrawingViewPlane(axis, xformData))
                    continue;

                if (!BendNodeIsAbout90Degrees(node))
                {
                    int before = _faceEdgeMidpointProbes.Count;
                    BendDimCollectInnerArcMidpointDebug(swApp, view, node, nodeIndex);
                    arcCount += _faceEdgeMidpointProbes.Count - before;
                    continue;
                }

                var attemptedSec90 = new HashSet<int>();
                foreach (var firstFace in node.FirstLevelFaces)
                {
                    if (!IsOuterCylinderFirstLevelFace(node, firstFace))
                        continue;
                    if (!((Surface)firstFace.GetSurface()).IsPlane())
                        continue;

                    foreach (var item in node.SecondaryFaces)
                    {
                        if (item.sourceFirstFace == firstFace)
                            continue;
                        if (!IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace))
                            continue;
                        var secFace = item.face;
                        if (secFace == firstFace || FacesIntersect(firstFace, secFace))
                            continue;
                        if (!((Surface)secFace.GetSurface()).IsPlane())
                            continue;
                        int secHash = secFace.GetHashCode();
                        if (!attemptedSec90.Add(secHash))
                            continue;

                        int before = _faceEdgeMidpointProbes.Count;
                        BendDimCollectOuterFirstLevelNonSharedMidpointsDebug(
                            swApp, view, axis, node, nodeIndex, firstFace, secFace, item.level);
                        BendDimCollectSecondaryFaceNonSharedMidpointsDebug(
                            swApp, view, axis, node, nodeIndex, firstFace, secFace, item.level);
                        int added = _faceEdgeMidpointProbes.Count - before;
                        for (int i = before; i < _faceEdgeMidpointProbes.Count; i++)
                        {
                            if (_faceEdgeMidpointProbes[i].PointKind.Contains("可见棱"))
                                visibleNonSharedCount++;
                            else if (_faceEdgeMidpointProbes[i].PointKind.Contains("边线棱"))
                                edgeOnNonSharedCount++;
                        }
                    }
                }
            }

            _ = graphEdges;

            Console.WriteLine(
                $"[benddim 棱中点调试] 已收集 {_faceEdgeMidpointProbes.Count} 个调试点（外一级·非公共·可见棱 {visibleNonSharedCount}，" +
                $"外一级·非公共·边线棱 {edgeOnNonSharedCount}，含二级·非公共棱，内弧 {arcCount}；命令结束将画入视图草图）");
        }

        static void BendDimLogFaceEdgeMidpointTable()
        {
            if (_faceEdgeMidpointProbes.Count == 0)
            {
                Console.WriteLine("[benddim 棱中点调试] 无记录");
                return;
            }

            Console.WriteLine(
                $"[benddim 棱中点调试] 共 {_faceEdgeMidpointProbes.Count} 点（[#n] 与草图点一致；重合点 Y 错开 {BendDimDebugFaceMidSketchCoincidentOffsetM * 1000:F1} mm）：");
            foreach (var p in _faceEdgeMidpointProbes)
            {
                string sheet = double.IsNaN(p.SheetX)
                    ? "图纸XY—"
                    : $"图纸XY({p.SheetX * 1000:F2},{p.SheetY * 1000:F2})";
                string lenPart = p.EdgeLenMm > 0.01 ? $"L={p.EdgeLenMm:F1}mm · " : "";
                string distPart = p.FaceDistMm > 0.01 ? $"面距{p.FaceDistMm:F0}mm" : "";
                string srcPart = string.IsNullOrEmpty(p.AnchorSource) ? "" : $" · {p.AnchorSource}";
                Console.WriteLine(
                    $"  [#{p.Index}] {p.NodeLabel} · {p.PairLabel} · {p.PointKind} · {lenPart}" +
                    $"模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · {sheet}{srcPart}" +
                    (distPart.Length > 0 ? $" · {distPart}" : ""));
            }
        }

        static void BendDimFlushFaceEdgeMidpointDebugMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            BendDimLogFaceEdgeMidpointTable();
            if (_faceEdgeMidpointProbes.Count == 0)
                return;

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim 棱中点调试] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            var sheetCoincident = new Dictionary<string, int>();
            int created = 0;
            int verifyWarn = 0;
            try
            {
                if (!BendDimTryEnterViewSketchForDrawingDebug(
                        drawingDoc, swModel, view, out var viewSketch, out var enterFail))
                {
                    Console.WriteLine($"[benddim 棱中点调试] 无法进入视图草图: {enterFail ?? "?"}");
                    return;
                }

                foreach (var p in _faceEdgeMidpointProbes)
                {
                    double[] sk;
                    string pathTag;
                    string? tfFail = null;
                    if (!double.IsNaN(p.SheetX) && !double.IsNaN(p.SheetY) &&
                        TrySheetXYToDrawingViewSketchLocal(
                            swApp, view, swModel, p.SheetX, p.SheetY, out sk, out tfFail))
                    {
                        pathTag = "图纸XY→草图";
                    }
                    else if (TryModelPointToDrawingViewSketchLocal(
                                 swApp, view, swModel, p.Model, out sk, out tfFail))
                    {
                        pathTag = "模型→草图(回退)";
                    }
                    else
                    {
                        Console.WriteLine(
                            $"[benddim 棱中点调试] [#{p.Index}] 草图变换失败: {tfFail ?? "?"}");
                        continue;
                    }

                    if (!double.IsNaN(p.SheetX))
                    {
                        string key = $"{p.SheetX * 1000:F2},{p.SheetY * 1000:F2}";
                        if (sheetCoincident.TryGetValue(key, out var n))
                        {
                            n++;
                            sheetCoincident[key] = n;
                            sk[1] += n * BendDimDebugFaceMidSketchCoincidentOffsetM;
                        }
                        else
                            sheetCoincident[key] = 0;
                    }

                    try
                    {
                        var sp = swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]);
                        if (sp == null)
                            continue;

                        created++;
                        if (viewSketch != null &&
                            TrySketchLocalToModelPoint(swApp, view, viewSketch, sk, out var roundTrip) &&
                            roundTrip != null &&
                            TryModelPointToSheetXY(swApp, view, roundTrip, out var rtx, out var rty))
                        {
                            double errMm = Distance2D(rtx, rty, p.SheetX, p.SheetY) * 1000.0;
                            if (!double.IsNaN(p.SheetX) && errMm > 0.5)
                            {
                                verifyWarn++;
                                Console.WriteLine(
                                    $"[benddim 棱中点调试] [#{p.Index}] 建点后回读图纸偏差 {errMm:F2} mm（{pathTag}）");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[benddim 棱中点调试] [#{p.Index}] CreatePoint: {ex.Message}");
                    }
                }

                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                swModel.ClearSelection2(true);
                string warnPart = verifyWarn > 0
                    ? $"；{verifyWarn} 点回读图纸偏差>0.5mm"
                    : "";
                Console.WriteLine(
                    $"[benddim 棱中点调试] 已在视图「{view.Name}」草图创建 {created}/{_faceEdgeMidpointProbes.Count} 个点（{warnPart}）；" +
                    "草图点含「外一级/二级·非公共·可见棱」；边线棱若与公共棱同投影则已跳过。");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim 棱中点调试] 建点异常: {ex.Message}");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
        static void BendDimRecordNonParallelEdgeMidpointAnchor(
            ISldWorks? swApp,
            View? view,
            Edge edge,
            Face hostFace,
            string sideLabel,
            string context,
            double[]? bendAxis)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints || edge == null || hostFace == null)
                return;
            if (bendAxis != null && IsEdgeParallelToBendAxis(edge, bendAxis))
                return;
            if (!EdgeIsAdjacentToFace(edge, hostFace))
                return;
            if (!_nonParallelEdgeMidpointAnchorEdges.Add(edge))
                return;
            if (!TryGetEdgeMidpointModel(edge, out var mid) || mid == null)
                return;

            string lenTag = "";
            if (TryGetEdgeLineEndpointsModel(edge, out _, out _, out var len))
                lenTag = $"·L{len * 1000:F0}mm";
            _nonParallelEdgeMidpointAnchors.Add((
                new[] { mid[0], mid[1], mid[2] },
                $"{sideLabel}·⊥折弯轴棱中点{lenTag}",
                context));
        }
        static int BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
            ISldWorks swApp,
            View view,
            BendNode? node,
            int nodeIndex,
            string pairContext)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints || node?.OuterFirstLevelFaces == null)
                return 0;

            int added = 0;
            string bendName = node.BendFeature?.Name ?? $"#{nodeIndex}";
            string ctx = $"{pairContext}·{bendName}";
            var axis = node.Axis;

            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (f == null)
                    continue;
                double areaMm2 = f.GetArea() * 1000000;
                string faceTag = $"外一级{areaMm2:F0}mm²";

                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null)
                        continue;
                    var curve = (Curve)e.GetCurve();
                    if (curve == null || !curve.IsLine())
                        continue;
                    if (axis != null && IsEdgeParallelToBendAxis(e, axis))
                        continue;

                    int before = _nonParallelEdgeMidpointAnchors.Count;
                    BendDimRecordNonParallelEdgeMidpointAnchor(
                        swApp, view, e, f, $"{bendName}·{faceTag}", ctx, axis);
                    if (_nonParallelEdgeMidpointAnchors.Count > before)
                        added++;
                }
            }

            return added;
        }

        static void BendDimRecordInterNodeNonParallelEdgeMidpoints(
            ISldWorks swApp,
            View view,
            BendNode? bendNodeA,
            BendNode? bendNodeB,
            int nodeIndexA,
            int nodeIndexB,
            double expectedDistM,
            string context,
            List<Edge> candA,
            List<Edge> candB)
        {
            if (!BendDimDebugDrawNonParallelEdgeMidpoints)
                return;

            string pairCtx = $"{context}·面距{expectedDistM * 1000:F1}mm";
            int nA = BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
                swApp, view, bendNodeA, nodeIndexA, pairCtx);
            int nB = BendDimRecordBendNodeOuterFirstNonParallelEdgeMidpoints(
                swApp, view, bendNodeB, nodeIndexB, pairCtx);

            Console.WriteLine(
                $"[benddim ⊥棱中点] {context} · 外一级面⊥轴棱中点 折弯A={nA} 折弯B={nB} 条" +
                $"（节点间候选 A={candA.Count} B={candB.Count}）");
        }
        static void BendDimFlushNonParallelEdgeMidpointMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            if (_nonParallelEdgeMidpointAnchors.Count == 0)
            {
                Console.WriteLine("[benddim ⊥棱中点] 本次无 ⊥折弯轴棱中点记录");
                return;
            }

            Console.WriteLine(
                $"[benddim ⊥棱中点] 共 {_nonParallelEdgeMidpointAnchors.Count} 个（与折弯轴不平行的棱中点，即 SelectByRay 锚点）：");
            for (int i = 0; i < _nonParallelEdgeMidpointAnchors.Count; i++)
            {
                var p = _nonParallelEdgeMidpointAnchors[i];
                string sheet = double.IsNaN(p.Model[0])
                    ? "—"
                    : TryModelPointToSheetXY(swApp, view, p.Model, out var sx, out var sy)
                        ? $"图纸XY({sx * 1000:F2},{sy * 1000:F2})"
                        : "—";
                Console.WriteLine(
                    $"  [#{i + 1}] {p.Label} · {p.Context} · 模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · {sheet}");
            }

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim ⊥棱中点] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);
            int created = 0;
            try
            {
                drawingDoc.ActivateView(view.Name);
                if (view.GetSketch() == null)
                {
                    Console.WriteLine("[benddim ⊥棱中点] view.GetSketch() 为空");
                    return;
                }

                swModel.SketchManager.AddToDB = true;
                swModel.SketchManager.DisplayWhenAdded = true;
                foreach (var (model, _, _) in _nonParallelEdgeMidpointAnchors)
                {
                    if (!TryModelPointToDrawingViewSketchLocal(swApp, view, swModel, model, out var sk, out _))
                        continue;
                    try
                    {
                        if (swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]) != null)
                            created++;
                    }
                    catch
                    {
                        // ignored
                    }
                }

                swModel.SketchManager.AddToDB = false;
                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                Console.WriteLine(
                    $"[benddim ⊥棱中点] 已在视图「{view.Name}」草图创建 {created}/{_nonParallelEdgeMidpointAnchors.Count} 个点");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
        static void BendDimRecordAnchorCandidateProbe(
            ISldWorks? swApp,
            View? view,
            double[]? model3,
            string note,
            string context = "")
        {
            if (!BendDimDebugDrawSelectByRayPoints || model3 == null || model3.Length < 3)
                return;

            BendDimRecordSelectByRayProbe(
                swApp, view, model3, 0, 0, 0, $"候选·{note}", false, context);
        }

        static void BendDimRecordSelectByRayProbe(
            ISldWorks? swApp,
            View? view,
            double[]? model3,
            double docX,
            double docY,
            double docZ,
            string rayTag,
            bool selectOk,
            string context)
        {
            if (!BendDimDebugDrawSelectByRayPoints || model3 == null || model3.Length < 3)
                return;

            double sheetX = double.NaN;
            double sheetY = double.NaN;
            if (swApp != null && view != null &&
                TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                sheetX = sx;
                sheetY = sy;
            }

            _selectByRayProbes.Add(new BendDimSelectByRayProbe
            {
                Index = _selectByRayProbes.Count + 1,
                Model = new[] { model3[0], model3[1], model3[2] },
                DocX = docX,
                DocY = docY,
                DocZ = docZ,
                SheetX = sheetX,
                SheetY = sheetY,
                RayTag = rayTag ?? "",
                SelectOk = selectOk,
                Context = context ?? ""
            });
        }

        static void BendDimLogSelectByRayProbeTable()
        {
            if (_selectByRayProbes.Count == 0)
            {
                Console.WriteLine("[benddim Ray调试点] 本次命令无 SelectByRay 记录");
                return;
            }

            int rayCount = _selectByRayProbes.Count(p => !p.RayTag.StartsWith("候选·", StringComparison.Ordinal));
            int candCount = _selectByRayProbes.Count - rayCount;
            Console.WriteLine(
                $"[benddim Ray调试点] 共 {_selectByRayProbes.Count} 个标记（实际 SelectByRay {rayCount} 次，仅候选锚点 {candCount} 个；序号 [#n] 与草图点一致）：");
            var sheetGroups = new Dictionary<string, List<BendDimSelectByRayProbe>>();
            foreach (var p in _selectByRayProbes)
            {
                string sheet = double.IsNaN(p.SheetX)
                    ? "—"
                    : $"图纸XY({p.SheetX * 1000:F2},{p.SheetY * 1000:F2})";
                Console.WriteLine(
                    $"  [#{p.Index}] {(p.SelectOk ? "成功" : "失败")} · {p.RayTag} · {p.Context} · " +
                    $"模型mm({p.Model[0] * 1000:F1},{p.Model[1] * 1000:F1},{p.Model[2] * 1000:F1}) · " +
                    (p.RayTag.StartsWith("候选·", StringComparison.Ordinal)
                        ? sheet
                        : $"射线起点m({p.DocX:F6},{p.DocY:F6},{p.DocZ:F6}) · {sheet}"));

                if (!double.IsNaN(p.SheetX))
                {
                    string key = $"{p.SheetX * 1000:F2},{p.SheetY * 1000:F2}";
                    if (!sheetGroups.TryGetValue(key, out var list))
                        sheetGroups[key] = list = new List<BendDimSelectByRayProbe>();
                    list.Add(p);
                }
            }

            foreach (var kv in sheetGroups.Where(g => g.Value.Count > 1))
            {
                var ids = string.Join(",", kv.Value.Select(p => $"#{p.Index}"));
                Console.WriteLine(
                    $"  [benddim Ray调试点] 图纸位置重合 {kv.Key} mm：{ids}（边线棱在视图上投影为同一点，模型 Z/坐标不同）");
            }
        }
        static void BendDimFlushSelectByRayDebugMarkers(ISldWorks swApp, ModelDoc2 swModel, View view)
        {
            BendDimLogSelectByRayProbeTable();
            if (_selectByRayProbes.Count == 0)
                return;

            if (swModel.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                Console.WriteLine("[benddim Ray调试点] 当前文档非工程图，跳过草图建点");
                return;
            }

            var drawingDoc = (DrawingDoc)swModel;
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            int created = 0;
            try
            {
                drawingDoc.ActivateView(view.Name);
                var viewSketch = (Sketch)view.GetSketch();
                if (viewSketch == null)
                {
                    Console.WriteLine("[benddim Ray调试点] view.GetSketch() 为空，无法在视图草图建点");
                    return;
                }

                bool prevAddToDb = false;
                bool prevDisplay = true;
                try
                {
                    prevAddToDb = swModel.SketchManager.AddToDB;
                    prevDisplay = swModel.SketchManager.DisplayWhenAdded;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    swModel.SketchManager.AddToDB = true;
                    swModel.SketchManager.DisplayWhenAdded = true;
                }
                catch
                {
                    // ignored
                }

                int failStagger = 0;
                foreach (var p in _selectByRayProbes)
                {
                    if (!TryModelPointToDrawingViewSketchLocal(
                            swApp, view, swModel, p.Model, out var sk, out var tfFail))
                    {
                        Console.WriteLine(
                            $"[benddim Ray调试点] [#{p.Index}] 草图坐标变换失败: {tfFail ?? "?"}");
                        continue;
                    }

                    if (!p.SelectOk)
                    {
                        failStagger++;
                        sk[0] += failStagger * BendDimDebugRayPointFailSketchOffsetM;
                    }

                    try
                    {
                        var sp = swModel.SketchManager.CreatePoint(sk[0], sk[1], sk[2]);
                        if (sp != null)
                            created++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[benddim Ray调试点] [#{p.Index}] CreatePoint 异常: {ex.Message}");
                    }
                }

                try
                {
                    swModel.SketchManager.AddToDB = prevAddToDb;
                    swModel.SketchManager.DisplayWhenAdded = prevDisplay;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                swModel.ClearSelection2(true);
                Console.WriteLine(
                    $"[benddim Ray调试点] 已在视图「{view.Name}」草图创建 {created}/{_selectByRayProbes.Count} 个点；" +
                    "失败尝试相对成功点沿草图 X 方向依次错开 " +
                    $"{BendDimDebugRayPointFailSketchOffsetM * 1000:F1} mm");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[benddim Ray调试点] 建点过程异常: {ex.Message}");
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }
        static bool TrySelectByRayAtDocPoint(
            ModelDoc2 drawingDoc,
            double x,
            double y,
            double z,
            double dirX,
            double dirY,
            double dirZ,
            bool append,
            out string failDetail,
            ISldWorks? debugSwApp = null,
            View? debugView = null,
            double[]? debugModel3 = null,
            string? debugRayTag = null,
            string debugContext = "")
        {
            failDetail = "";
            try
            {
                bool ok = drawingDoc.Extension.SelectByRay(
                    x, y, z, dirX, dirY, dirZ, BendDimSelectByRayTolM, 1, append, 0, 0);
                if (!ok)
                    failDetail = $"SelectByRay返回false 图纸m({x:F6},{y:F6},{z:F6}) 方向({dirX:F3},{dirY:F3},{dirZ:F3})";

                if (BendDimDebugDrawSelectByRayPoints && debugModel3 != null)
                {
                    BendDimRecordSelectByRayProbe(
                        debugSwApp, debugView, debugModel3, x, y, z,
                        debugRayTag ?? "", ok, debugContext);
                }

                return ok;
            }
            catch (Exception ex)
            {
                failDetail = "SelectByRay异常: " + ex.Message;
                if (BendDimDebugDrawSelectByRayPoints && debugModel3 != null)
                {
                    BendDimRecordSelectByRayProbe(
                        debugSwApp, debugView, debugModel3, x, y, z,
                        debugRayTag ?? "异常", false, debugContext);
                }

                return false;
            }
        }
        static bool TrySelectModelPointByRayInDrawing(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            bool append,
            out string failDetail,
            bool logFailures = BendDimVerboseLog,
            string debugContext = "")
        {
            failDetail = "";
            if (model3 == null || model3.Length < 3)
            {
                failDetail = "模型点无效";
                return false;
            }

            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out var x, out var y, out var z))
            {
                failDetail = "模型点到图纸坐标失败";
                return false;
            }

            string? lastFail = null;
            void NoteFail(string tag, string detail)
            {
                lastFail = $"{tag}:{detail}";
            }

            // 1) 宏路径：ModelToView 后的 XY + Z=0（old.cs）
            if (TrySelectByRayAtDocPoint(
                    drawingDoc, x, y, 0, 0, 0, -1, append, out var f0,
                    swApp, view, model3, "Z0视图XY", debugContext))
                return true;
            NoteFail("Z0视图XY", f0);

            // 2) 图纸 XY（与 AddDimension2 一致）+ Z=0
            if (TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                if (TrySelectByRayAtDocPoint(
                        drawingDoc, sx, sy, 0, 0, 0, -1, append, out var f1,
                        swApp, view, model3, "Z0图纸XY", debugContext))
                    return true;
                NoteFail("Z0图纸XY", f1);
            }

            // 3) 变换后 Z + 微移
            double oz = z + BendDimSelectByRayOriginZBiasM;
            if (TrySelectByRayAtDocPoint(
                    drawingDoc, x, y, oz, 0, 0, -1, append, out var f2,
                    swApp, view, model3, "变换Z", debugContext))
                return true;
            NoteFail("变换Z", f2);

            // 4) 沿视图法向（ModelToView 第三轴）反向
            var xform = (double[])view.ModelToViewTransform.ArrayData;
            if (xform != null && xform.Length >= 11)
            {
                double nx = xform[8];
                double ny = xform[9];
                double nz = xform[10];
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl > 1e-9)
                {
                    nx /= nl;
                    ny /= nl;
                    nz /= nl;
                    if (TrySelectByRayAtDocPoint(
                            drawingDoc, x, y, 0, -nx, -ny, -nz, append, out var f3,
                            swApp, view, model3, "视图法向", debugContext))
                        return true;
                    NoteFail("视图法向", f3);
                }
            }

            failDetail =
                $"SelectByRay均未成功 模型mm({model3[0] * 1000:F3},{model3[1] * 1000:F3},{model3[2] * 1000:F3}) · {lastFail}";
            if (logFailures)
                Console.WriteLine($"[benddim SelectByRay] {failDetail}");
            return false;
        }

        static bool TryGetEdgeMidpointModel(Edge edge, out double[]? mid)
        {
            mid = null;
            try
            {
                if (!TryGetEdgeLineEndpointsModel(edge, out var ps, out var pe, out _))
                    return false;
                mid = new[]
                {
                    (ps[0] + pe[0]) * 0.5,
                    (ps[1] + pe[1]) * 0.5,
                    (ps[2] + pe[2]) * 0.5
                };
                return true;
            }
            catch
            {
                return false;
            }
        }
        static bool TryGetEdgeLineEndpointsModel(Edge edge, out double[] p0, out double[] p1, out double len)
        {
            p0 = p1 = Array.Empty<double>();
            len = 0;
            try
            {
                var sv = (Vertex)edge.GetStartVertex();
                var ev = (Vertex)edge.GetEndVertex();
                if (sv == null || ev == null) return false;
                var ps = (double[])sv.GetPoint();
                var pe = (double[])ev.GetPoint();
                if (ps == null || pe == null || ps.Length < 3 || pe.Length < 3) return false;
                p0 = ps;
                p1 = pe;
                len = Distance3D(p0, p1);
                return len > 1e-9;
            }
            catch
            {
                return false;
            }
        }
        static bool TryMatchModelLineEdgeEndpoints(
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol,
            double[] candStart,
            double[] candEnd,
            out double matchScore)
        {
            matchScore = double.MaxValue;
            double tol = VisibleEdgeEndpointTolM;

            double lenCand = Distance3D(candStart, candEnd);
            if (Math.Abs(lenModel - lenCand) > lenTol)
                return false;

            bool endpointsMatch =
                (PointsWithinDistance(edgeStart, candStart, tol) && PointsWithinDistance(edgeEnd, candEnd, tol))
                ||
                (PointsWithinDistance(edgeStart, candEnd, tol) && PointsWithinDistance(edgeEnd, candStart, tol));

            bool segmentMatch = SegmentsLikelyCoincidentVisible(edgeStart, edgeEnd, candStart, candEnd, tol);
            if (!endpointsMatch && !segmentMatch)
                return false;

            double d0 = Distance3D(edgeStart, candStart) + Distance3D(edgeEnd, candEnd);
            double d1 = Distance3D(edgeStart, candEnd) + Distance3D(edgeEnd, candStart);
            matchScore = Math.Min(d0, d1);
            if (segmentMatch && !endpointsMatch)
                matchScore *= 0.92;
            return true;
        }

        static Edge? TryMatchDrawableEdgeToModelEdge(
            Edge modelEdge,
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol,
            Edge? drawable)
        {
            if (drawable == null) return null;
            if (ReferenceEquals(drawable, modelEdge))
                return drawable;
            if (!TryGetEdgeLineEndpointsModel(drawable, out var c0, out var c1, out _))
                return null;
            if (!TryMatchModelLineEdgeEndpoints(edgeStart, edgeEnd, lenModel, lenTol, c0, c1, out _))
                return null;
            return drawable;
        }
        static bool TryGetDimensionLeaderSheetXYFromTwoModelPoints(
            ISldWorks swApp,
            View view,
            double[] modelA,
            double[] modelB,
            ref double perpStaggerM,
            out double sheetX,
            out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay)) return false;
            if (!TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by)) return false;
            double mx = (ax + bx) * 0.5;
            double my = (ay + by) * 0.5;
            double vx = bx - ax;
            double vy = by - ay;
            double len = Math.Sqrt(vx * vx + vy * vy);
            double nx, ny;
            if (len > 1e-12)
            {
                nx = -vy / len;
                ny = vx / len;
            }
            else
            {
                nx = 0;
                ny = 1;
            }

            double off = DimensionTextPerpBaseOffsetM + perpStaggerM;
            perpStaggerM += DimensionTextPerpStaggerStepM;
            sheetX = mx + nx * off;
            sheetY = my + ny * off;
            return true;
        }
        static int CollectVisibleDrawingEdgesFromCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            List<Edge> visibleOut,
            bool allowEdgeOnInView = false)
        {
            int added = 0;
            foreach (var e in candidates)
            {
                if (e == null) continue;
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView))
                    continue;
                var v = FindVisibleEdge(swApp, view, e);
                if (v == null || !IsEdgeUsableForDrawingDimensionAnchor(swApp, view, v, allowEdgeOnInView))
                    continue;
                bool dup = false;
                foreach (var u in visibleOut)
                {
                    if (ReferenceEquals(u, v)) { dup = true; break; }
                }

                if (!dup)
                {
                    visibleOut.Add(v);
                    added++;
                }
            }

            return added;
        }
        static bool AnyVisibleDrawingEdgesAmongCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            bool allowEdgeOnInView = false)
        {
            var tmp = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, candidates, tmp, allowEdgeOnInView);
            PruneEdgeOnEdgesFromList(swApp, view, tmp, allowEdgeOnInView);
            return tmp.Count > 0;
        }
        static int AugmentVisibleEdgesForCoplanarSpanDimension(
            ISldWorks swApp,
            View view,
            Face planeA,
            Face planeB,
            IEnumerable<Face> facesToScan,
            double expectedDistM,
            List<Edge> visibleOut,
            double[]? bendAxis = null)
        {
            if (expectedDistM < BendDimVisibleEdgeFilterExpectedThresholdM ||
                !ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg))
                return 0;

            bool largeInterNodeSpan = expectedDistM >= InterNodeLargeSpanPreferDistM;
            if (!largeInterNodeSpan)
            {
                double dPerp = FaceToFaceDistance(planeA, planeB, null, innerFirstToSecond: false);
                if (dPerp >= CoplanarPlanePerpTolM)
                    return 0;
            }

            int added = 0;
            double tol = Math.Max(0.008, expectedDistM * 0.06);
            foreach (var f in facesToScan ?? Array.Empty<Face>())
            {
                if (f == null || !ArePlanesParallelWithinTolerance(f, planeA, ParallelPlaneToleranceDeg))
                    continue;
                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null) continue;
                    var c = (Curve)e.GetCurve();
                    if (c == null || !c.IsLine()) continue;
                    if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len)) continue;
                    if (Math.Abs(len - expectedDistM) > tol) continue;
                    if (IsEdgeParallelToBendAxis(e, bendAxis)) continue;
                    added += CollectVisibleDrawingEdgesFromCandidates(
                        swApp, view, new[] { e }, visibleOut, allowEdgeOnInView: true);
                }
            }

            return added;
        }
        static int AugmentVisibleEdgesFromCoplanarOuterFirstFaces(
            ISldWorks swApp,
            View view,
            Face planeA,
            BendNode node,
            List<Edge> visibleLevel1)
        {
            if (node?.OuterFirstLevelFaces == null) return 0;
            int added = 0;

            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (f == null || ReferenceEquals(f, planeA)) continue;
                if (!ArePlanesParallelWithinTolerance(f, planeA, ParallelPlaneToleranceDeg)) continue;

                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null) continue;
                    var c = (Curve)e.GetCurve();
                    if (c == null || !c.IsLine()) continue;
                    added += CollectVisibleDrawingEdgesFromCandidates(
                        swApp, view, new[] { e }, visibleLevel1);
                }
            }

            return added;
        }

        static void LogVisibleEdgePairingAttempt(
            ISldWorks swApp,
            View view,
            List<Edge> vis1List,
            List<Edge> vis2List,
            int coplanarExtra)
        {
            if (!BendDimVerboseLog)
                return;

            Console.WriteLine(
                $"  [边—边] 一级可见边 {vis1List.Count} 条 × 二级可见边 {vis2List.Count} 条 配对" +
                (coplanarExtra > 0 ? $"（含同节点平行外一级面补扫 +{coplanarExtra}）" : ""));
            LogVisibleEdgeListBrief(swApp, view, "一级可见", vis1List);
            LogVisibleEdgeListBrief(swApp, view, "二级可见", vis2List);
        }

        static void LogVisibleEdgeListBrief(ISldWorks swApp, View view, string tag, List<Edge> edges)
        {
            if (!BendDimVerboseLog)
                return;

            if (edges.Count == 0)
            {
                Console.WriteLine($"    {tag}：无");
                return;
            }

            for (int i = 0; i < edges.Count; i++)
            {
                if (!TryGetEdgeLineEndpointsModel(edges[i], out var p0, out var p1, out var len)) continue;
                string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, edges[i]) ? "·视图中为点" : "";
                Console.WriteLine(
                    $"    {tag}[{i + 1}] L={len * 1000:F2} mm{edgeOn} " +
                    $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                    $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
            }
        }
        static bool TryAddEdgeEdgeDrawingDimensionBetweenFaces(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face planeA,
            Face planeB,
            List<Edge> edgeCandidates1,
            List<Edge> edgeCandidates2,
            ref double textStaggerM,
            out string failReason,
            out bool usedHiddenEdgeSketchFallback,
            bool skipAbout90PlaneCheck = false,
            bool allowHiddenPrimaryEdgeSketchFallback = true,
            BendNode nodeForCoplanarLevel1 = null,
            bool allowEdgeOnInView = false,
            double[]? bendAxisForFaceDist = null,
            bool innerFirstToSecondaryPair = false,
            IEnumerable<Face> coplanarSpanAugmentFaces = null,
            bool skipGlobalMeasureDedup = false,
            bool interNodeOuterFirstPair = false,
            bool innerInnerFirstLevelPair = false,
            double? overrideExpectedFaceDistM = null)
        {
            failReason = "";
            usedHiddenEdgeSketchFallback = false;
            ExitDrawingSketchIfActive(swModel);

            if (!skipAbout90PlaneCheck &&
                IsAbout90DegreesBetweenPlanes(planeA, planeB, RightAngleSkipToleranceDeg))
            {
                failReason = "两面夹角约90°不标注";
                return false;
            }

            var axisForDist = bendAxisForFaceDist ?? nodeForCoplanarLevel1?.Axis;
            double expectedDistM = overrideExpectedFaceDistM ?? (innerInnerFirstLevelPair
                ? FaceToFaceDistanceForInnerInnerPair(planeA, planeB, axisForDist)
                : interNodeOuterFirstPair
                    ? FaceToFaceDistanceInterNode(planeA, planeB, axisForDist)
                    : FaceToFaceDistance(planeA, planeB, axisForDist, innerFirstToSecondaryPair));

            var vis1List = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates1, vis1List, allowEdgeOnInView);
            int coplanarExtra = 0;
            if (vis1List.Count == 0 && nodeForCoplanarLevel1 != null)
                coplanarExtra = AugmentVisibleEdgesFromCoplanarOuterFirstFaces(
                    swApp, view, planeA, nodeForCoplanarLevel1, vis1List);

            var vis2List = new List<Edge>();
            CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates2, vis2List, allowEdgeOnInView);

            PruneEdgeOnEdgesFromList(swApp, view, vis1List, allowEdgeOnInView);
            PruneEdgeOnEdgesFromList(swApp, view, vis2List, allowEdgeOnInView);

            int spanExtra1 = 0;
            int spanExtra2 = 0;
            if (coplanarSpanAugmentFaces != null)
            {
                spanExtra1 = AugmentVisibleEdgesForCoplanarSpanDimension(
                    swApp, view, planeA, planeB, coplanarSpanAugmentFaces, expectedDistM, vis1List, bendAxisForFaceDist);
                spanExtra2 = AugmentVisibleEdgesForCoplanarSpanDimension(
                    swApp, view, planeB, planeA, coplanarSpanAugmentFaces, expectedDistM, vis2List, bendAxisForFaceDist);
            }

            bool isStepOrCross = innerFirstToSecondaryPair || innerInnerFirstLevelPair;
            bool preferSpanEdge = !isStepOrCross && (
                (interNodeOuterFirstPair &&
                 (expectedDistM >= InterNodeSpanPreferMinM || IsStepBandDistanceM(expectedDistM))) ||
                expectedDistM >= InterNodeLargeSpanPreferDistM);
            vis1List = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, vis1List, expectedDistM, allowEdgeOnInView, isStepOrCross, preferSpanEdge, bendAxisForFaceDist);
            vis2List = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, vis2List, expectedDistM, allowEdgeOnInView, isStepOrCross, preferSpanEdge, bendAxisForFaceDist);

            LogVisibleEdgePairingAttempt(swApp, view, vis1List, vis2List, coplanarExtra + spanExtra1 + spanExtra2);

            if (vis1List.Count == 0 && vis2List.Count == 0 && !allowHiddenPrimaryEdgeSketchFallback)
            {
                failReason = "一级与二级均无可见边可配";
                return false;
            }

            if (!allowHiddenPrimaryEdgeSketchFallback)
            {
                if (vis1List.Count == 0)
                {
                    failReason = vis2List.Count > 0
                        ? "一级面无可见边，无法与二级可见边配对"
                        : "一级面边不可见";
                    return false;
                }

                if (vis2List.Count == 0)
                {
                    failReason = "二级面无可见边，无法与一级可见边配对";
                    return false;
                }
            }

            if (vis1List.Count > 0 && vis2List.Count > 0)
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;

                var visPairs = new List<(Edge e1, Edge e2, double midSep, double sepErr)>();
                foreach (var visEdge1 in vis1List)
                {
                    foreach (var visEdge2 in vis2List)
                    {
                        if (ReferenceEquals(visEdge1, visEdge2)) continue;
                        if (!TryGetEdgeDrawingAnchorModel(swApp, view, visEdge1, out var mid1) || mid1 == null ||
                            !TryGetEdgeDrawingAnchorModel(swApp, view, visEdge2, out var mid2) || mid2 == null)
                            continue;
                        double sep = GetAnchorSeparationForFaceDistanceCheck(
                            swApp, view, mid1, mid2, planeA, planeB, bendAxisForFaceDist, expectedDistM);
                        visPairs.Add((visEdge1, visEdge2, sep, Math.Abs(sep - expectedDistM)));
                    }
                }

                visPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
                int pairAttempts = visPairs.Count;
                string? lastVisFail = null;

                foreach (var (visEdge1, visEdge2, midSep, sepErr) in visPairs)
                {
                    if (!interNodeOuterFirstPair &&
                        !IsVisibleEdgePairGeometricallyPlausible(
                            visEdge1, visEdge2, midSep, expectedDistM, out _))
                        continue;

                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, visEdge1, out var mid1) || mid1 == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, visEdge2, out var mid2) || mid2 == null ||
                        !TryGetDimensionLeaderSheetXYFromTwoModelPoints(swApp, view, mid1, mid2, ref textStaggerM, out var x, out var y))
                        continue;

                    swModel.ClearSelection2(true);
                    ((Entity)visEdge1).Select4(true, selData);
                    ((Entity)visEdge2).Select4(true, selData);

                    var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                    if (added == null)
                    {
                        ((Entity)visEdge2).Select4(false, selData);
                        ((Entity)visEdge1).Select4(true, selData);
                        added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                    }

                    if (added == null)
                    {
                        swModel.ClearSelection2(true);
                        continue;
                    }

                    string visLogTag = interNodeOuterFirstPair
                        ? $"节点间·边—边可见×可见 中点距{midSep * 1000:F1}mm"
                        : $"边—边 可见×可见 中点距{midSep * 1000:F1}mm";
                    if (FinalizeCreatedDimension(
                            swModel, added, expectedDistM,
                            visLogTag,
                            x, y, out var visFail, anchorSeparationM: midSep,
                            registerUniqueMeasure: !skipGlobalMeasureDedup))
                    {
                        swModel.ClearSelection2(true);
                        Console.WriteLine(
                            $"  [边—边] 配对成功（{pairAttempts} 组候选，两面距≈{expectedDistM * 1000:F1}mm，棱中点距≈{midSep * 1000:F1}mm）");
                        failReason = "";
                        return true;
                    }

                    swModel.ClearSelection2(true);
                    lastVisFail = visFail;
                }

                if (pairAttempts > 0)
                {
                    failReason = lastVisFail ?? "可见边组合均未通过校验";
                    if (BendDimVerboseLog)
                    {
                        Console.WriteLine(
                            $"  [边—边] 一级可见×二级可见共 {pairAttempts} 组，均未保留有效尺寸" +
                            (lastVisFail != null ? $"（末次:{lastVisFail}）" : "（棱中点距与两面距偏差>0.1mm 或 SystemValue 不符）"));
                    }
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback)
            {
                string interHiddenVisLogTag = interNodeOuterFirstPair ? "节点间·面约束点—边" : "面约束点—边";
                if (vis1List.Count == 0 && vis2List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 一级无可见边，已用一级面约束棱拾取 + 二级可见边 Select4 标注");
                    return true;
                }

                if (vis2List.Count == 0 && vis1List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 二级无可见边，已用二级面约束棱拾取 + 一级可见边 Select4 标注");
                    return true;
                }

                if (vis1List.Count == 0 && vis2List.Count == 0 &&
                    TryAddHiddenEdgesMidpointsPointToPointDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxisForFaceDist,
                        logTag: interNodeOuterFirstPair ? "节点间·外一级⊥棱中点SelectByRay" : "面约束棱—棱"))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 双侧无可见边，已用两侧面约束棱拾取标注");
                    return true;
                }

                // 一侧无可见边：隐藏侧 SelectByRay + 对侧可见边 Select4（40mm 等）
                if (vis1List.Count == 0 || vis2List.Count == 0)
                {
                    if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxisForFaceDist,
                            logTag: interNodeOuterFirstPair ? "节点间·外一级⊥棱中点SelectByRay" : "面约束棱—棱"))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 单侧无可见边，已用对侧可见边 Select4 + 本侧棱 SelectByRay 标注");
                        return true;
                    }
                }

                if (vis1List.Count > 0 && vis2List.Count > 0)
                {
                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用一级面约束棱 + 二级可见边 Select4 标注");
                        return true;
                    }

                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView, preferSpanEdge, skipGlobalMeasureDedup, bendAxisForFaceDist, interHiddenVisLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用二级面约束棱 + 一级可见边 Select4 标注");
                        return true;
                    }
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback &&
                ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg) &&
                TryAddParallelPlaneFacePointToPointDimension(
                    swApp, swModel, view, planeA, planeB, expectedDistM, ref textStaggerM, out var planePtFail,
                    skipGlobalMeasureDedup, "边—边回退·平行面点—点", bendAxisForFaceDist,
                    tryEdgeMidpointsFirst: false, allowNeighborEdgeFallback: false))
            {
                usedHiddenEdgeSketchFallback = true;
                failReason = "";
                Console.WriteLine("  [边—边] 边—边未成功，已用平行面拾取点 SelectByRay 标注");
                return true;
            }

            if (vis1List.Count == 0)
            {
                failReason = allowHiddenPrimaryEdgeSketchFallback
                    ? "一级面边不可见_SelectByRay回退失败"
                    : "一级面边不可见";
                return false;
            }

            if (vis2List.Count == 0)
            {
                failReason = allowHiddenPrimaryEdgeSketchFallback
                    ? "二级面边不可见_SelectByRay回退失败"
                    : "二级面边不可见";
                return false;
            }

            failReason = "AddDimension2返回空";
            return false;
        }
        static bool TryGetLongestEdgeMidpointModel(
            ISldWorks swApp, View view, IEnumerable<Edge> edges, out double[]? mid, out double lenM)
        {
            mid = null;
            lenM = 0;
            Edge? best = null;
            double bestSheetLen = 0;
            foreach (var e in edges)
            {
                if (e == null) continue;
                if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e)) continue;
                if (!TryGetEdgeProjectionLengths(swApp, view, e, out _, out var len2)) continue;
                if (len2 > bestSheetLen)
                {
                    bestSheetLen = len2;
                    best = e;
                }
            }

            if (best == null || bestSheetLen < 1e-6)
                return false;
            lenM = bestSheetLen;
            return TryGetEdgeDrawingAnchorModel(swApp, view, best, out mid) && mid != null;
        }
        static List<Edge> OrderEdgeCandidatesForSketchAnchor(
            ISldWorks swApp, View view, IEnumerable<Edge> candidates)
        {
            return candidates
                .Select(e =>
                {
                    if (e == null || !TryGetEdgeProjectionLengths(swApp, view, e, out var len3, out var len2))
                        return (e: (Edge)null, len3: 0.0, len2: 0.0);
                    return (e, len3, len2);
                })
                .Where(x => x.e != null && x.len3 > 1e-6 && x.len2 > VisibleEdgeEdgeOnSheetLenMaxM)
                .OrderByDescending(x => x.len2)
                .ThenByDescending(x => x.len3)
                .Select(x => x.e)
                .ToList();
        }

        static string EdgeOnOnlySketchAnchorFailReason =>
            "候选棱在视图中投影退化为点(边线)，不可用棱中点建草图锚点";
        static List<Edge> OrderEdgeCandidatesForSelectByRayAnchor(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            double expectedDistM = 0,
            double[]? bendAxis = null)
        {
            return candidates
                .Select(e =>
                {
                    if (e == null || IsEdgeParallelToBendAxis(e, bendAxis) ||
                        !TryGetEdgeLineEndpointsModel(e, out _, out _, out var len3))
                        return (e: (Edge)null, score: -1.0);
                    bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e);
                    double score = -Math.Abs(len3 - expectedDistM);
                    if (!edgeOn)
                        score += 0.05;
                    else
                        score -= 0.04;
                    if (FindVisibleEdge(swApp, view, e) != null)
                        score += 0.03;
                    return (e, score);
                })
                .Where(x => x.e != null)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }
        static List<Edge> OrderEdgeCandidatesForCrossArcStepDimension(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> candidates,
            double expectedDistM,
            double[]? bendAxis = null)
        {
            return OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, candidates, expectedDistM, bendAxis);
        }

        static void BendDimDebugRecordEdgeAnchorCandidates(
            ISldWorks swApp,
            View view,
            IEnumerable<Edge> edges,
            string context,
            int maxEdges = 4)
        {
            if (!BendDimDebugDrawSelectByRayPoints && !BendDimDebugDrawNonParallelEdgeMidpoints)
                return;

            int n = 0;
            foreach (var e in edges)
            {
                if (e == null || n >= maxEdges)
                    break;
                if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len))
                    continue;
                if (!TryGetEdgeMidpointModel(e, out var mid) || mid == null)
                    continue;
                if (BendDimDebugDrawSelectByRayPoints)
                {
                    string lenTag = $"{len * 1000:F1}mm";
                    string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e) ? "边线" : "棱";
                    BendDimRecordAnchorCandidateProbe(swApp, view, mid, $"{edgeOn}·中点·L={lenTag}", context);
                }

                n++;
            }
        }
        static bool TryAddHiddenEdgesMidpointsPointToPointDimension(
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
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            bool allowParallelPlaneFallback = true,
            string logTag = "面约束棱—棱")
        {
            failReason = "";
            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesA, expectedDistM, bendAxis);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesB, expectedDistM, bendAxis);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, orderedA, "双侧棱·A", 3);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, orderedB, "双侧棱·B", 3);
            if (orderedA.Count == 0 || orderedB.Count == 0)
            {
                failReason = orderedA.Count == 0 && orderedB.Count == 0
                    ? "两侧均无候选棱"
                    : orderedA.Count == 0 ? "一侧无候选棱" : "对侧无候选棱";
                return false;
            }

            var rankedPairs = new List<(Edge ea, Edge eb, double sepErr)>();
            foreach (var ea in orderedA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in orderedB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midEa) || midEa == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midEb) || midEb == null)
                        continue;
                    double sepErr = 0;
                    if (!interNodePair)
                    {
                        if (!AreModelPointsPlausibleForHiddenFallback(
                                midEa, midEb, expectedDistM, out var sepM, swApp, view, faceA, faceB, bendAxis,
                                false))
                            continue;
                        sepErr = Math.Abs(sepM - expectedDistM);
                    }

                    rankedPairs.Add((ea, eb, sepErr));
                }
            }

            if (interNodePair && rankedPairs.Count == 0)
            {
                foreach (var ea in orderedA)
                {
                    if (!EdgeIsAdjacentToFace(ea, faceA))
                        continue;
                    foreach (var eb in orderedB)
                    {
                        if (!EdgeIsAdjacentToFace(eb, faceB))
                            continue;
                        rankedPairs.Add((ea, eb, 0));
                    }
                }
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            string? lastFail = null;
            foreach (var (ea, eb, _) in rankedPairs)
            {
                if (TryAddDimensionBetweenEdgesOnFaces(
                        swApp, swModel, view, faceA, ea, faceB, eb, expectedDistM, ref textStaggerM, out var oneFail,
                        logTag, skipGlobalMeasureDedup, bendAxis))
                    return true;
                lastFail = oneFail;
            }

            // 仅节点间外一级允许无期望校验的棱中点回退；三级面等路径勿误用（否则会标到内一级 ~18mm 而棱中点距 ~20mm）
            if (interNodePair &&
                TryAddInterNodeDimensionViaRankedEdgeMidpoints(
                    swApp, swModel, view, faceA, edgeCandidatesA, faceB, edgeCandidatesB, expectedDistM, bendAxis,
                    ref textStaggerM, out _, skipGlobalMeasureDedup))
                return true;

            string? planePtFail = null;
            if (allowParallelPlaneFallback &&
                ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg) &&
                TryAddParallelPlaneFacePointToPointDimension(
                    swApp, swModel, view, faceA, faceB, expectedDistM, ref textStaggerM, out planePtFail,
                    skipGlobalMeasureDedup, "面约束平行面点—点", bendAxis, tryEdgeMidpointsFirst: false))
                return true;

            failReason = lastFail ?? planePtFail ?? "面约束棱—棱均未成功";
            return false;
        }
        static bool TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hiddenFace,
            List<Edge> hiddenFaceEdgeCandidates,
            Face visibleFace,
            List<Edge> visibleDrawingEdges,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            bool allowEdgeOnInView = false,
            bool preferSpanEdge = false,
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            string logTag = "面约束点—边")
        {
            failReason = "";
            if (hiddenFaceEdgeCandidates == null || hiddenFaceEdgeCandidates.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            if (visibleDrawingEdges == null || visibleDrawingEdges.Count == 0)
            {
                failReason = "对侧无可见边";
                return false;
            }

            var ordered = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, hiddenFaceEdgeCandidates, expectedDistM, bendAxis);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, ordered, "隐藏侧棱", 3);
            if (ordered.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            var orderedVis = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, visibleDrawingEdges, expectedDistM, allowEdgeOnInView, false, preferSpanEdge, bendAxis);
            if (orderedVis.Count == 0)
            {
                failReason = "对侧可见边均不适合该面距配对";
                return false;
            }

            string? lastFail = null;
            foreach (var modelEdge in ordered)
            {
                if (!EdgeIsAdjacentToFace(modelEdge, hiddenFace))
                    continue;

                if (!TryGetEdgeDrawingAnchorModel(swApp, view, modelEdge, out var modelMid) || modelMid == null)
                    continue;

                foreach (var visEdge in orderedVis)
                {
                    if (!preferSpanEdge &&
                        TryGetEdgeLineEndpointsModel(visEdge, out _, out _, out var visLen3) &&
                        expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM &&
                        visLen3 < expectedDistM * 0.2)
                        continue;

                    if (TryAddSketchPointToVisibleEdgeDimension(
                            swApp, swModel, view,
                            hiddenFace, modelEdge, modelMid,
                            visibleFace, visEdge, null,
                            expectedDistM,
                            ref textStaggerM, out var oneFail, logTag))
                        return true;
                    lastFail = oneFail;
                }
            }

            failReason = lastFail ?? $"{logTag}均未成功";
            return false;
        }
        static bool TryAddDimensionBetweenEdgesOnFaces(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Edge edgeA,
            Face faceB,
            Edge edgeB,
            double expectedDistM,
            ref double textStaggerM,
            out string failReason,
            string logTag = "面约束棱—棱",
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null)
        {
            failReason = "";
            if (!EdgeIsAdjacentToFace(edgeA, faceA))
            {
                failReason = "A棱不属于指定面";
                return false;
            }

            if (!EdgeIsAdjacentToFace(edgeB, faceB))
            {
                failReason = "B棱不属于指定面";
                return false;
            }

            if (!TryGetEdgeDrawingAnchorModel(swApp, view, edgeA, out var midA) || midA == null)
            {
                failReason = "A棱锚点无效";
                return false;
            }

            if (!TryGetEdgeDrawingAnchorModel(swApp, view, edgeB, out var midB) || midB == null)
            {
                failReason = "B棱锚点无效";
                return false;
            }

            bool interNodePair = BendDimIsInterNodeDirectPlaceLogTag(logTag);
            double anchorSepM = GetAnchorSeparationForFaceDistanceCheck(
                swApp, view, midA, midB, faceA, faceB, bendAxis, expectedDistM);
            if (!interNodePair &&
                !AreModelPointsPlausibleForHiddenFallback(
                    midA, midB, expectedDistM, out anchorSepM, swApp, view, faceA, faceB, bendAxis, false))
            {
                failReason = $"棱中点距{anchorSepM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceA, edgeA, false, out failReason, bendAxis))
                    return false;

                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceB, edgeB, true, out failReason, bendAxis))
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

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                bool ok = FinalizeCreatedDimension(
                    swModel, added, expectedDistM, logTag, x, y, out failReason,
                    anchorSeparationM: anchorSepM,
                    registerUniqueMeasure: !skipGlobalMeasureDedup);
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
        static bool TryInnerArcMidpointToNodeSecondaryForInnerInnerPair(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            int nodeIndex,
            Face faceA,
            Face faceB,
            double[] axis,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            out string? lastFailDetail)
        {
            lastFailDetail = null;
            if (node.SecondaryFaces == null || node.SecondaryFaces.Count == 0)
            {
                lastFailDetail = "无二级面";
                return false;
            }

            if (BendNodeIsAbout90Degrees(node))
            {
                lastFailDetail = "折弯角约90°跳过内弧一级面间";
                return false;
            }

            if (node.InnerCylinderFace != null)
            {
                bool allSecondaryArcDuped = true;
                foreach (var item in node.SecondaryFaces)
                {
                    if (item.face == null)
                    {
                        allSecondaryArcDuped = false;
                        break;
                    }

                    var k0 = GetFacePairKey(node.InnerCylinderFace, item.face, InnerArcPointSecondaryDedupeLevel);
                    if (!dimensionedPairs.Contains(k0))
                    {
                        allSecondaryArcDuped = false;
                        break;
                    }
                }

                if (allSecondaryArcDuped)
                {
                    lastFailDetail = "内弧中点二级已标注";
                    return false;
                }
            }

            string? lastPtTry = null;
            bool anySecondaryVisible = false;
            foreach (var item in node.SecondaryFaces)
            {
                var secFace = item.face;
                if (node.InnerCylinderFace != null && secFace != null)
                {
                    var dedupeKey = GetFacePairKey(node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel);
                    if (dimensionedPairs.Contains(dedupeKey))
                        continue;
                }

                if (node.InnerCylinderFace != null && secFace != null)
                {
                    var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                    if (!string.IsNullOrEmpty(arcAttemptKey) && dimensionedPairs.Contains(arcAttemptKey))
                        continue;
                }

                var edgeCandidates2 = GetEdgesForDimension(secFace, axis, item.level, false, swApp, view, allowEdgeOnInView: true);
                foreach (var e2 in edgeCandidates2)
                {
                    if (IsEdgeEdgeOnInDrawingView(swApp, view, e2))
                        continue;

                    var visEdge2 = FindVisibleEdge(swApp, view, e2);
                    Edge modelEdge2 = null;
                    if (visEdge2 != null)
                        modelEdge2 = e2;
                    else if (!IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e2, allowEdgeOnInView: true))
                        continue;
                    else
                        modelEdge2 = e2;
                    anySecondaryVisible = true;

                    if (TryAddInnerArcCenterPointToSecondaryEdgeDimension(
                            swApp, swModel, view, node, nodeIndex,
                            faceA, secFace, visEdge2, modelEdge2, xformData, ref textStaggerM,
                            out var ptFail))
                    {
                        if (node.InnerCylinderFace != null && secFace != null)
                        {
                            dimensionedPairs.Add(
                                GetFacePairKey(node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel));
                            var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                            if (!string.IsNullOrEmpty(arcAttemptKey))
                                dimensionedPairs.Add(arcAttemptKey);
                        }

                        return true;
                    }

                    lastPtTry = ptFail;
                    if (node.InnerCylinderFace != null && secFace != null)
                    {
                        var arcAttemptKey = GetInnerArcSecondaryAttemptKey(node.InnerCylinderFace, secFace);
                        if (!string.IsNullOrEmpty(arcAttemptKey))
                            dimensionedPairs.Add(arcAttemptKey);
                    }

                    break;
                }
            }

            lastFailDetail = anySecondaryVisible
                ? (lastPtTry ?? "内弧中点-二级边路径未知失败")
                : "二级面候选边在视图中均不可见";
            return false;
        }

        const double InnerInnerAngleMatchSlackDeg = 2.5;

        static double AcuteAngleBetweenLineDirectionsDegrees(double[] p0, double[] p1, double[] q0, double[] q1)
        {
            var u = NormalizeVector3(new[] { p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2] });
            var v = NormalizeVector3(new[] { q1[0] - q0[0], q1[1] - q0[1], q1[2] - q0[2] });
            if (u == null || v == null)
                return double.NaN;
            double c = Math.Abs(Dot3(u, v));
            c = Math.Min(1.0, Math.Max(-1.0, c));
            return Math.Acos(c) * 180.0 / Math.PI;
        }

        static bool IsEdgeDirectionPlausibleForBendAngle(
            Edge edgeA,
            Edge edgeB,
            double expectedAngleDeg)
        {
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                return true;
            if (!TryGetEdgeLineEndpointsModel(edgeA, out var a0, out var a1, out _) ||
                !TryGetEdgeLineEndpointsModel(edgeB, out var b0, out var b1, out _))
                return true;

            double acute = AcuteAngleBetweenLineDirectionsDegrees(a0, a1, b0, b1);
            if (double.IsNaN(acute))
                return true;

            foreach (var exp in new[] { expectedAngleDeg, 180.0 - expectedAngleDeg })
            {
                if (Math.Abs(acute - exp) <= InnerInnerAngleMatchSlackDeg + 5.0)
                    return true;
            }

            return false;
        }

        static bool IsAngularValuePlausibleDeg(double measuredDeg, double expectedDeg, out string why)
        {
            why = "";
            if (double.IsNaN(expectedDeg) || expectedDeg <= 0)
                return true;

            double Diff(double a, double b) => Math.Abs(a - b);
            var candidates = new[]
            {
                expectedDeg,
                180.0 - expectedDeg,
                360.0 - expectedDeg
            };
            foreach (var exp in candidates)
            {
                if (Diff(measuredDeg, exp) <= InnerInnerAngleMatchSlackDeg)
                    return true;
            }

            why = $"测量{measuredDeg:F1}°与折弯角{expectedDeg:F1}°不符(容差{InnerInnerAngleMatchSlackDeg:F1}°)";
            return false;
        }

        static bool FinalizeCreatedAngularDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedAngleDeg,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason,
            bool registerUniqueMeasure = true)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (TryGetDisplayDimensionSystemValueM(added, out var measuredRad))
            {
                double measuredDeg = measuredRad * 180.0 / Math.PI;
                if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                    !IsAngularValuePlausibleDeg(measuredDeg, expectedAngleDeg, out var why))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason = why;
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure && !TryRegisterUniqueMeasureValue(measuredRad, out failReason))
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
        static bool TryAddInnerInnerAngularDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Face faceB,
            double[] axis,
            double expectedAngleDeg,
            ref double textStaggerM,
            out string failReason)
        {
            failReason = "";
            var edgesA = GetEdgesForInnerInnerDimension(faceA, axis, "一级面间A", swApp, view);
            var edgesB = GetEdgesForInnerInnerDimension(faceB, axis, "一级面间B", swApp, view);
            PruneEdgesSharedWithOtherFace(edgesA, faceB);
            PruneEdgesSharedWithOtherFace(edgesB, faceA);
            PruneEdgeOnEdgesFromList(swApp, view, edgesA, allowEdgeOnInView: true);
            PruneEdgeOnEdgesFromList(swApp, view, edgesB, allowEdgeOnInView: true);

            if (edgesA.Count == 0 || edgesB.Count == 0)
            {
                failReason = edgesA.Count == 0 && edgesB.Count == 0
                    ? "两侧均无与折弯轴足够偏离的直边"
                    : edgesA.Count == 0 ? "A面无可用直边" : "B面无可用直边";
                return false;
            }

            var ranked = new List<(Edge ea, Edge eb, int visScore, double angErr)>();
            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!IsEdgeDirectionPlausibleForBendAngle(ea, eb, expectedAngleDeg))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midA) || midA == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midB) || midB == null)
                        continue;

                    double angErr = 0;
                    if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                        TryGetEdgeLineEndpointsModel(ea, out var a0, out var a1, out _) &&
                        TryGetEdgeLineEndpointsModel(eb, out var b0, out var b1, out _))
                    {
                        double acute = AcuteAngleBetweenLineDirectionsDegrees(a0, a1, b0, b1);
                        if (!double.IsNaN(acute))
                        {
                            angErr = Math.Min(
                                Math.Abs(acute - expectedAngleDeg),
                                Math.Abs(acute - (180.0 - expectedAngleDeg)));
                        }
                    }

                    int vis = 0;
                    if (FindVisibleEdge(swApp, view, ea) != null)
                        vis++;
                    if (FindVisibleEdge(swApp, view, eb) != null)
                        vis++;
                    ranked.Add((ea, eb, vis, angErr));
                }
            }

            if (ranked.Count == 0)
            {
                failReason = "无可用棱中点配对";
                return false;
            }

            ranked.Sort((a, b) =>
            {
                if (a.visScore != b.visScore)
                    return b.visScore.CompareTo(a.visScore);
                return a.angErr.CompareTo(b.angErr);
            });

            string? lastFail = null;
            foreach (var (ea, eb, _, angErr) in ranked)
            {
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midEa) || midEa == null ||
                    !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midEb) || midEb == null)
                    continue;

                ExitDrawingSketchIfActive(swModel);
                swModel.ClearSelection2(true);

                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceA, ea, false, out var failA, axis))
                {
                    lastFail = $"A棱SelectByRay:{failA}";
                    swModel.ClearSelection2(true);
                    continue;
                }

                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceB, eb, true, out var failB, axis))
                {
                    lastFail = $"B棱SelectByRay:{failB}";
                    swModel.ClearSelection2(true);
                    continue;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midEa, midEb, ref textStaggerM, out var x, out var y))
                {
                    lastFail = "尺寸放置点(图纸坐标)计算失败";
                    swModel.ClearSelection2(true);
                    continue;
                }

                var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (FinalizeCreatedAngularDimension(
                        swModel, added, expectedAngleDeg, "节点内一级面间·角度", x, y, out lastFail,
                        registerUniqueMeasure: false))
                {
                    swModel.ClearSelection2(true);
                    Console.WriteLine(
                        $"  [一级面间·角度] SelectByRay棱中点已创建（期望≈{expectedAngleDeg:F1}°，棱夹角误差≈{angErr:F1}°）");
                    failReason = "";
                    return true;
                }

                swModel.ClearSelection2(true);
            }

            failReason = lastFail ?? "棱中点SelectByRay角度标注均未成功";
            return false;
        }
        static int TryDimensionNodeInnerInnerFirstLevelPair(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            Face faceA,
            Face faceB,
            double[] axis,
            ref double textStaggerM,
            string nodeCtx,
            Dictionary<string, int> reasonStats,
            HashSet<string> dimensionedPairs,
            out string? lastBlockReason)
        {
            lastBlockReason = null;
            ExitDrawingSketchIfActive(swModel);

            if (BendNodeIsAbout90Degrees(node))
            {
                lastBlockReason = "折弯角约90°跳过内弧一级面间";
                AddReason(reasonStats, "节点内一级面间_折弯角约90跳过", nodeCtx);
                return 0;
            }

            var keyEdge = GetFacePairKey(faceA, faceB, "节点内一级面间|角度");
            if (dimensionedPairs.Contains(keyEdge))
                return 0;

            if (!TryGetPlaneUnitNormal(faceA, out var nAx, out var nAy, out var nAz) ||
                !TryGetPlaneUnitNormal(faceB, out var nBx, out var nBy, out var nBz))
            {
                lastBlockReason = "一级面无法线向";
                AddReason(reasonStats, "节点内一级面间_面无法向", nodeCtx);
                return 0;
            }

            double planeAcuteDeg = AcuteAngleBetweenPlanesDegrees(
                new[] { nAx, nAy, nAz }, new[] { nBx, nBy, nBz });
            int sharedEdgeCount = CollectSharedLineEdgesBetweenFaces(faceA, faceB).Count;
            Console.WriteLine(
                $"  [一级面间] 两面锐角 {planeAcuteDeg:F1}°，公共棱 {sharedEdgeCount} 条（SelectByRay 两棱中点标角度）");

            double expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(node.BendAngleDeg);
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(planeAcuteDeg);

            if (TryAddInnerInnerAngularDimension(
                    swApp, swModel, view, faceA, faceB, axis, expectedAngleDeg, ref textStaggerM, out var angFail))
            {
                dimensionedPairs.Add(keyEdge);
                Console.WriteLine($"节点内一级面间（独立）角度尺寸已创建（期望≈{expectedAngleDeg:F1}°）");
                AddReason(reasonStats, "节点内一级面间_配对成功_角度", nodeCtx);
                return 1;
            }

            lastBlockReason = angFail;
            Console.WriteLine($"节点内一级面间（独立）角度标注未成功：{angFail}");
            if (angFail == "AddDimension2返回空")
                AddReason(reasonStats, "节点内一级面间_AddDimension2返回空", nodeCtx);
            else if (angFail == "尺寸放置点(图纸坐标)计算失败")
                AddReason(reasonStats, "节点内一级面间_尺寸放置点计算失败", nodeCtx);
            else if (angFail != null && angFail.Contains("SelectByRay"))
                AddReason(reasonStats, "节点内一级面间_棱中点SelectByRay失败", nodeCtx);
            else
                AddReason(reasonStats, $"节点内一级面间_角度标注失败({angFail})", nodeCtx);

            return 0;
        }

        const string CrossArcFirstSecondaryLevel = "一级—三级面";
        static IEnumerable<(int neighborIndex, BendEdge edge, BendNode neighbor)> EnumerateGraphNeighborBends(
            int nodeIndex,
            List<BendEdge> graphEdges,
            List<BendNode> nodes)
        {
            if (graphEdges == null || nodes == null)
                yield break;

            foreach (var ge in graphEdges)
            {
                if (ge.NodeA == nodeIndex)
                    yield return (ge.NodeB, ge, nodes[ge.NodeB]);
                else if (ge.NodeB == nodeIndex)
                    yield return (ge.NodeA, ge, nodes[ge.NodeA]);
            }
        }
static int ProcessBendNode(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> allBendNodes,
            List<BendEdge> graphEdges,
            BendNode node,
            int nodeIndex,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            var axis = node.Axis;
            if (axis == null) return 0;
            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            if (!IsBendAxisNormalToDrawingViewPlane(axis, xformData))
            {
                AddReason(reasonStats, "跳过_圆柱轴未垂直于视图平面", nodeCtx);
                return 0;
            }

            var firstLevelFaces = node.FirstLevelFaces;
            var secondaryFaces = node.SecondaryFaces;

            // 6. 为每个一级面找到对应的二级面并标注
            // 使用全局已标注面集合防止重复标注（跨折弯共享）
            int dimensionCount = 0;
            bool bend90Node = BendNodeIsAbout90Degrees(node);
            // 90°：同一节点上同一二级面只尝试一次（对称外一级面否则会重复配对/打日志）
            var attemptedInnerSecondary90 = bend90Node ? new HashSet<int>() : null;

            // 独立阶段：非约 90° 节点内一级面间（边线折弯：图邻接大面 2823 ↔ 内法兰小面 1996，非两个同面积内面）
            if (!bend90Node)
            {
                if (TryResolveInnerInnerFirstLevelPair(node, nodeIndex, graphEdges, out var fa, out var fb) &&
                    fa != null && fb != null)
                {
                    if (fb.GetArea() > fa.GetArea())
                        (fa, fb) = (fb, fa);

                    Console.WriteLine(
                        $"[benddim 内弧一级面间] {nodeCtx}：{fa.GetArea() * 1000000:F2} mm² ↔ {fb.GetArea() * 1000000:F2} mm²（相交面，标角度）");

                    ExitDrawingSketchIfActive(swModel);
                    dimensionCount += TryDimensionNodeInnerInnerFirstLevelPair(
                        swApp, swModel, view, xformData, node, fa, fb, axis, ref textStaggerM, nodeCtx,
                        reasonStats, dimensionedPairs, out _);
                }
                else
                {
                    AddReason(reasonStats, "节点内一级面间_无法解析配对", nodeCtx);
                    Console.WriteLine($"[benddim 内弧一级面间] {nodeCtx}：无法解析大/小一级面配对，跳过");
                }
            }

            // 非约 90°：先外三级（台阶距），再内弧—二级斜棱（跳过贴弧/板厚法向距的二级面）
            if (!bend90Node)
            {
                dimensionCount += ProcessBendNodeNon90InnerArcToOuterTertiary(
                    swApp, swModel, view, xformData, node, nodeIndex, ref textStaggerM,
                    dimensionedPairs, reasonStats);
                dimensionCount += ProcessBendNodeNon90InnerFirstSecondary(
                    swApp, swModel, view, xformData, node, nodeIndex, ref textStaggerM,
                    dimensionedPairs, reasonStats);
                return dimensionCount;
            }

            // 约 90°：本折弯外圆柱一级 × 另一侧三级台阶面（同折弯面配对，面去重；不用折弯图邻接逻辑）

            foreach (var firstFace in firstLevelFaces)
            {
                ExitDrawingSketchIfActive(swModel);
                if (!IsOuterCylinderFirstLevelFace(node, firstFace))
                    continue;

                var s1 = (Surface)firstFace.GetSurface();
                if (!s1.IsPlane()) continue;

                var candidates = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
                int diagScanned = 0;
                int diagTooClose = 0;
                int diagTooFar = 0;
                int diagNotParallel = 0;
                int diagSameSide = 0;
                int diagInnerArcSubstitute = 0;
                double? diagNearestParallelDistMm = null;

                CollectCrossArcSecondaryCandidatesOnNode(
                    node, firstFace, axis, secondaryFaces, nodeCtx, dimensionedPairs, reasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel, ref diagSameSide,
                    ref diagInnerArcSubstitute, ref diagNearestParallelDistMm, ref candidates,
                    requireOppositeArcSource: true);

                if (candidates.Count == 0)
                {
                    LogCrossArcNoCandidateDiagnostics(
                        node, firstFace, axis, secondaryFaces, nodeCtx,
                        diagScanned, diagTooClose, diagTooFar, diagNotParallel, diagSameSide,
                        diagInnerArcSubstitute, diagNearestParallelDistMm);
                    AddReason(reasonStats, "三级面_无另一侧候选", nodeCtx);
                    continue;
                }

                candidates = FilterCrossArcSecondariesByStepBand(firstFace, candidates);
                SortCrossArcTertiaryCandidates(candidates);

                bool placed = false;
                string? lastBlockReason = null;
                foreach (var cand in candidates)
                {
                    if (bend90Node && attemptedInnerSecondary90 != null)
                    {
                        int secHash = cand.secFace.GetHashCode();
                        if (!attemptedInnerSecondary90.Add(secHash))
                            continue;
                    }

                    if (TertiaryMatchesInterNodeAttempt(firstFace, cand.secFace, cand.dist))
                    {
                        lastBlockReason = $"面距{cand.dist * 1000:F1}mm与已尝试节点间跨距重复";
                        AddReason(reasonStats, "三级面_跳过节点间已尝试同距", nodeCtx);
                        continue;
                    }

                    if (IsOuterFirstFaceUsedInInterNodeOnBend(interNodeUsedOuterFirstByNode, nodeIndex, firstFace))
                    {
                        foreach (var res in interNodeFaceReservations)
                        {
                            if (res.NodeIndex != nodeIndex || !IsSameFace(res.Face, firstFace))
                                continue;
                            double slack = GetDimensionMatchSlackM(Math.Max(res.DistM, cand.dist));
                            if (Math.Abs(res.DistM - cand.dist) <= slack)
                            {
                                lastBlockReason =
                                    $"外一级已在节点间标过面距{res.DistM * 1000:F1}mm（本候选{cand.dist * 1000:F1}mm）";
                                AddReason(reasonStats, "三级面_跳过节点间已标同距", nodeCtx);
                                continue;
                            }
                        }
                    }

                    ExitDrawingSketchIfActive(swModel);
                    BendDimLogVerbose(
                        $"三级面配对尝试：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ 三级面 {cand.secFace.GetArea() * 1000000:F2} mm^2, 面距 = {cand.dist * 1000:F2} mm（台阶带 {FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm，常见 ~20 mm）");

                    // 标注 - 一级面 + 匹配二级面；仅用各面上非公共棱（交界棱与面距无关，易误拾取）
                    // 约 90° 节点内一级—二级：须保留视图中边线化的短台阶棱（如 1.8mm），否则二级「可见：无」只能走易错的 SelectByRay。
                    bool allowEdgeOnInView = bend90Node || BendNodeAllowsInnerArcCenterSketchDimensions(node);
                    var edgeCandidates1 = CollectOuterFirstParallelFaceNonParallelEdges(
                        node, firstFace, axis, swApp, view, allowEdgeOnInView,
                        includeParallelSiblingOuterFirstFaces: false);
                    var edgeCandidates2 = GetEdgesForDimension(
                        cand.secFace, axis, cand.level, false, swApp, view, allowEdgeOnInView);
                    PruneEdgesOnInnerArcFirstLevelFaces(node, cand.secFace, edgeCandidates2);
                    LogExcludedSharedEdgesBetweenFaces(
                        swApp, view, firstFace, cand.secFace, edgeCandidates1, edgeCandidates2);
                    bool parallelOk =
                        ArePlanesParallelWithinTolerance(firstFace, cand.secFace, ParallelPlaneToleranceDeg);
                    bool bend90 = BendNodeIsAbout90Degrees(node);

                    if (bend90 && parallelOk &&
                        TryAddParallelPlaneFacePointToPointDimension(
                            swApp, swModel, view, firstFace, cand.secFace, cand.dist, ref textStaggerM,
                            out var planePtEarlyFail, logTag: "三级面·平行面点—点", bendAxis: node.Axis,
                            tryEdgeMidpointsFirst: false, allowNeighborEdgeFallback: false))
                    {
                        dimensionedPairs.Add(cand.pairKey);
                        dimensionCount++;
                        placed = true;
                        Console.WriteLine(
                            $"三级面配对成功：平行面点—点（面距 {cand.dist * 1000:F2} mm）");
                        AddReason(reasonStats, "三级面_配对成功_平行面点", nodeCtx);
                        break;
                    }

                    string? ptOnlyFail = null;
                    if (edgeCandidates2.Count == 0)
                    {
                        if (!bend90 && allowEdgeOnInView &&
                            TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                ref textStaggerM, dimensionedPairs, out ptOnlyFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine("节点内配对成功：二级无直边棱，已用两面代表点画点标注（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                            break;
                        }

                        Console.WriteLine($"[{cand.level}] 未找到不平行于轴线的直边，按规则跳过该候选");
                        lastBlockReason = ptOnlyFail ?? "二级面无可用直边";
                        AddReason(reasonStats, "节点内_二级面无可用直边", nodeCtx);
                        continue;
                    }

                    // 一级—二级：90° 仅边—边（两面须平行）；非 90° 不平行时优先两面画点，再试内弧—非边线棱。
                    if (!parallelOk)
                    {
                        if (bend90)
                        {
                            lastBlockReason = "折弯角约90°一级二级不平行跳过";
                            AddReason(reasonStats, "节点内_90度_一级二级不平行跳过", nodeCtx);
                            continue;
                        }

                        lastBlockReason = "一级二级不平行_跳过边边直接标注";
                        Console.WriteLine(
                            "两面不平行：一级—二级跳过边—边（非90°优先两面代表点画点，再试内弧—非边线棱）");

                        if (TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                ref textStaggerM, dimensionedPairs, out var facePtFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine("节点内配对成功：已用两面代表点画点标注（非90°·两面不平行）");
                            AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                            break;
                        }

                        if (TryNodeInnerFirstSecondaryInnerArcPointDimension(
                                swApp, swModel, view, node, nodeIndex, firstFace, cand,
                                edgeCandidates2, xformData, ref textStaggerM, dimensionedPairs,
                                firstLevelFaces, secondaryFaces, out var ptFailReason))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                "节点内配对成功：面点画点失败后已用内弧中心与非边线二级棱标注（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_内弧中心二级边", nodeCtx);
                            break;
                        }

                        Console.WriteLine($"两面不平行，面点/内弧标注均未成功：{facePtFail ?? ptFailReason}");
                        lastBlockReason = facePtFail ?? ptFailReason;
                        if (ptFailReason == "内弧点二级本命令已尝试过")
                            AddReason(reasonStats, "节点内_跳过内弧点二级已尝试", nodeCtx);
                        else if (ptFailReason == "二级面候选边在视图中均不可见" || ptFailReason == "二级无非边线棱可配内弧点")
                            AddReason(reasonStats, "节点内_不平行_二级边不可见", nodeCtx);
                        else if (ptFailReason == "内弧中点二级已标注")
                            AddReason(reasonStats, "节点内_跳过内弧中点二级已标注", nodeCtx);
                        else if (ptFailReason == "镜像侧已边边一级二级跳过内弧对侧二级")
                            AddReason(reasonStats, "节点内_跳过镜像内弧对侧已边边一级二级", nodeCtx);
                        else
                            AddReason(reasonStats, $"节点内_不平行_面点或内弧失败({lastBlockReason})", nodeCtx);
                        continue;
                    }

                    string? edgeFailPar = null;
                    bool usedSketchFallback = false;
                    if (bend90 && parallelOk &&
                        TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, firstFace, edgeCandidates1, cand.secFace, edgeCandidates2,
                            cand.dist, ref textStaggerM, out edgeFailPar, skipGlobalMeasureDedup: false,
                            bendAxis: axis, allowParallelPlaneFallback: false,
                            logTag: "三级面·外一级⊥棱中点SelectByRay"))
                    {
                        dimensionedPairs.Add(cand.pairKey);
                        dimensionCount++;
                        placed = true;
                        Console.WriteLine(
                            $"三级面配对成功：外一级⊥棱中点 SelectByRay（面距 {cand.dist * 1000:F2} mm）");
                        AddReason(reasonStats, "三级面_配对成功_外一级⊥棱SelectByRay", nodeCtx);
                        break;
                    }

                    if (!TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                            swApp, swModel, view, firstFace, cand.secFace,
                            edgeCandidates1, edgeCandidates2, ref textStaggerM, out edgeFailPar,
                            out usedSketchFallback,
                            allowHiddenPrimaryEdgeSketchFallback: true,
                            nodeForCoplanarLevel1: node,
                            allowEdgeOnInView: allowEdgeOnInView,
                            innerFirstToSecondaryPair: true,
                            overrideExpectedFaceDistM: cand.dist))
                    {
                        Console.WriteLine($"节点内 SelectByRay 回退未成功：{edgeFailPar}");
                        AddReason(reasonStats, $"节点内_SelectByRay回退失败({edgeFailPar})", nodeCtx);

                        string? arcPtFail = null;
                        string? facePtFbFail = null;
                        if (bend90 &&
                            TryAddParallelPlaneFacePointToPointDimension(
                                swApp, swModel, view, firstFace, cand.secFace, cand.dist, ref textStaggerM,
                                out facePtFbFail, logTag: "三级面·平行面点—点", bendAxis: node.Axis,
                                tryEdgeMidpointsFirst: false, allowNeighborEdgeFallback: false))
                        {
                            dimensionedPairs.Add(cand.pairKey);
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                $"三级面配对成功：边—边失败后已用两面法向拾取点 SelectByRay（面距 {cand.dist * 1000:F2} mm）");
                            AddReason(reasonStats, "三级面_配对成功_平行面点", nodeCtx);
                            break;
                        }

                        if (BendNodeAllowsInnerArcCenterSketchDimensions(node) &&
                            TryFirstSecondaryFacePointDimensionWithAttemptDedupe(
                                swApp, swModel, view, firstFace, cand.secFace, cand.pairKey, cand.dist,
                                ref textStaggerM, dimensionedPairs, out facePtFbFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine("节点内配对成功：边—边失败后已用两面代表点画点（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_面点画点", nodeCtx);
                            break;
                        }

                        if (BendNodeAllowsInnerArcCenterSketchDimensions(node) &&
                            TryNodeInnerFirstSecondaryInnerArcPointDimension(
                                swApp, swModel, view, node, nodeIndex, firstFace, cand,
                                edgeCandidates2, xformData, ref textStaggerM, dimensionedPairs,
                                firstLevelFaces, secondaryFaces, out arcPtFail))
                        {
                            dimensionCount++;
                            placed = true;
                            Console.WriteLine(
                                "节点内配对成功：边—边/面点失败后已用内弧中心与非边线二级棱标注（非90°）");
                            AddReason(reasonStats, "节点内_配对成功_内弧中心二级边", nodeCtx);
                            break;
                        }

                        if (facePtFbFail != null)
                            arcPtFail = facePtFbFail + (arcPtFail != null ? $"；{arcPtFail}" : "");

                        Console.WriteLine($"节点内两可见边标注未成功：{edgeFailPar}"
                            + (arcPtFail != null ? $"；内弧中心回退：{arcPtFail}" : ""));
                        lastBlockReason = edgeFailPar;
                        if (edgeFailPar == "一级面边不可见")
                            AddReason(reasonStats, "节点内_一级面边不可见", nodeCtx);
                        else if (edgeFailPar == "二级面边不可见")
                            AddReason(reasonStats, "节点内_二级面边不可见", nodeCtx);
                        else if (edgeFailPar == "两面夹角约90°不标注")
                            AddReason(reasonStats, "节点内_跳过两面夹角约90度", nodeCtx);
                        else if (edgeFailPar == "AddDimension2返回空")
                            AddReason(reasonStats, "节点内_AddDimension2返回空", nodeCtx);
                        else if (edgeFailPar == "尺寸放置点(图纸坐标)计算失败")
                            AddReason(reasonStats, "节点内_尺寸放置点计算失败", nodeCtx);
                        else
                            AddReason(reasonStats, $"节点内_边边标注失败({edgeFailPar})", nodeCtx);
                        if (arcPtFail != null)
                            AddReason(reasonStats, $"节点内_内弧中心二级边失败({arcPtFail})", nodeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(cand.pairKey);
                    dimensionCount++;
                    placed = true;
                    if (usedSketchFallback)
                    {
                        Console.WriteLine($"三级面配对成功：已用棱中点 SelectByRay 创建尺寸");
                        AddReason(reasonStats, "三级面_配对成功_SelectByRay", nodeCtx);
                    }
                    else
                    {
                        Console.WriteLine($"三级面配对成功：已创建尺寸");
                        AddReason(reasonStats, "三级面_配对成功", nodeCtx);
                    }

                    break;
                }

                if (!placed)
                {
                    Console.WriteLine($"三级面配对失败：本节点外一级 {firstFace.GetArea() * 1000000:F2} mm^2，另一侧三级面候选均不可标注");
                    var tail = lastBlockReason ?? (candidates.Count == 0 ? "无候选" : "未知");
                    AddReason(reasonStats, $"三级面_配对失败(全部候选未通过·末次:{tail})", nodeCtx);
                }
            }

            return dimensionCount;
        }

        const string InterNodeInnerArcToNonSharedFaceDedupeLevel = "节点间内弧点非共边面";
        const string InterNodeInnerArcToNonSharedFaceLogTag = "节点间内弧点—非共边面";
        const string IntraNodeInnerArcToSecondaryLogTag = "节点内内弧点—二级面";
        const string IntraNodeInnerArcToOuterTertiaryLogTag = "节点内内弧点—外三级面";
        static bool TryFinalizeInnerArcPointToPlaneDimension(
            ModelDoc2 swModel,
            DisplayDimension? added,
            double brepExpectedDistM,
            double planeNormalDistHintM,
            string logTag,
            double leaderSheetX,
            double leaderSheetY,
            out string failReason)
        {
            failReason = "";
            if (added == null)
            {
                failReason = "AddDimension2返回空";
                return false;
            }

            if (!TryGetDisplayDimensionSystemValueM(added, out var measuredM) || measuredM <= 1e-6)
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason = "无法读取尺寸SystemValue";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (planeNormalDistHintM > 0.02 && IsPlateThicknessScaleDistanceM(measuredM))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"实测{measuredM * 1000:F2}mm为板厚量级，与法向开口{planeNormalDistHintM * 1000:F1}mm不符";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (brepExpectedDistM <= 1e-6 && planeNormalDistHintM > 0.05 &&
                measuredM < planeNormalDistHintM * 0.08)
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"实测{measuredM * 1000:F2}mm相对法向开口{planeNormalDistHintM * 1000:F1}mm过小(斜棱拾取异常)";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToSecondaryLogTag &&
                planeNormalDistHintM > 0 &&
                (planeNormalDistHintM < FaceDistStepPerpMinM ||
                 IsPlateThicknessScaleDistanceM(planeNormalDistHintM)))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"内弧—二级面法向距{planeNormalDistHintM * 1000:F1}mm过小(贴弧/板厚，非斜棱开口)";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToSecondaryLogTag &&
                planeNormalDistHintM > 0.025 &&
                IsDimensionValuePlausible(measuredM, planeNormalDistHintM, out _))
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"二级面应为斜棱开口，实测{measuredM * 1000:F1}mm≈法向距{planeNormalDistHintM * 1000:F1}mm(非~33mm斜边)";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if (logTag == IntraNodeInnerArcToOuterTertiaryLogTag &&
                brepExpectedDistM > 1e-6 &&
                measuredM < brepExpectedDistM * 0.35)
            {
                bool reverted = TryRevertErroneousDimension(swModel, added);
                failReason =
                    $"外三级应为台阶带法向距，实测{measuredM * 1000:F1}mm<<期望{brepExpectedDistM * 1000:F1}mm(斜棱开口属二级面)";
                Console.WriteLine(
                    $"[benddim {logTag}] 已丢弃: {failReason}" +
                    (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                return false;
            }

            if ((logTag == IntraNodeInnerArcToOuterTertiaryLogTag ||
                 logTag == InterNodeInnerArcToNonSharedFaceLogTag) &&
                brepExpectedDistM > 1e-6)
            {
                bool innerArcOuterTertiary = logTag == IntraNodeInnerArcToOuterTertiaryLogTag;
                if (!IsCrossArcStepMeasurePlausible(
                        measuredM, brepExpectedDistM, out var stepWhy, innerArcOuterTertiary))
                {
                    bool reverted = TryRevertErroneousDimension(swModel, added);
                    failReason =
                        $"测量{measuredM * 1000:F1}mm与台阶距{brepExpectedDistM * 1000:F1}mm不符({stepWhy})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                return FinalizeCreatedDimension(
                    swModel, added, measuredM, logTag, leaderSheetX, leaderSheetY, out failReason,
                    anchorSeparationM: measuredM);
            }

            double expectedM = brepExpectedDistM > 1e-6 ? brepExpectedDistM : measuredM;
            return FinalizeCreatedDimension(
                swModel, added, expectedM, logTag, leaderSheetX, leaderSheetY, out failReason,
                anchorSeparationM: measuredM);
        }
        static bool TrySelectInnerArcPointToPlaneTarget(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face targetFace,
            double[] pickPref,
            double[]? bendAxis,
            bool append,
            out string failDetail,
            out double[]? anchorModelUsed,
            bool preferSlantEdgePick = true)
        {
            anchorModelUsed = pickPref;
            failDetail = "";

            if (preferSlantEdgePick &&
                bendAxis != null &&
                TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, bendAxis, append, out failDetail,
                    preferNearModel: pickPref))
                return true;

            if (TrySelectModelPointOnFaceByRay(swModel, swApp, view, pickPref, targetFace, append, out failDetail))
                return true;

            var rayPts = new List<double[]>();
            if (TryGetFaceInteriorPoint(targetFace, out var interior) && interior != null)
                rayPts.Add(interior);

            var seen = new HashSet<string>();
            foreach (Edge e in (object[])targetFace.GetEdges())
            {
                foreach (var vObj in new object[] { e.GetStartVertex(), e.GetEndVertex() })
                {
                    if (vObj is not Vertex v)
                        continue;
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3)
                        continue;
                    string key = $"{p[0]:F6}|{p[1]:F6}|{p[2]:F6}";
                    if (!seen.Add(key))
                        continue;
                    rayPts.Add(p);
                }
            }

            foreach (var p in rayPts)
            {
                if (TrySelectModelPointOnFaceByRay(swModel, swApp, view, p, targetFace, append, out failDetail))
                {
                    anchorModelUsed = p;
                    return true;
                }
            }

            if (TryFindEdgeOnFaceNearModelPoint(
                    targetFace, pickPref, bendAxis, out var nearEdge, includeParallelToBendAxis: false,
                    maxDistM: 0.05) &&
                nearEdge != null &&
                TrySelectEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, nearEdge, append, out failDetail))
            {
                if (TryGetEdgeDrawingAnchorModel(swApp, view, nearEdge, out var edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                else if (TryGetEdgeMidpointModel(nearEdge, out edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                return true;
            }

            foreach (Edge e in (object[])targetFace.GetEdges())
            {
                if (e == null || !EdgeIsAdjacentToFace(e, targetFace))
                    continue;
                if (bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis))
                    continue;
                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, targetFace, e, append, out failDetail))
                    continue;

                if (TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) && mid != null)
                    anchorModelUsed = mid;
                else if (TryGetEdgeMidpointModel(e, out mid) && mid != null)
                    anchorModelUsed = mid;
                return true;
            }

            if (TryFindEdgeOnFaceNearModelPoint(
                    targetFace, pickPref, bendAxis, out nearEdge, includeParallelToBendAxis: true,
                    maxDistM: 0.05) &&
                nearEdge != null &&
                TrySelectEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, nearEdge, append, out failDetail))
            {
                if (TryGetEdgeDrawingAnchorModel(swApp, view, nearEdge, out var edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                else if (TryGetEdgeMidpointModel(nearEdge, out edgeMid) && edgeMid != null)
                    anchorModelUsed = edgeMid;
                return true;
            }

            if (!preferSlantEdgePick &&
                bendAxis != null &&
                TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, targetFace, bendAxis, append, out failDetail,
                    preferNearModel: pickPref))
                return true;

            foreach (Edge e in (object[])targetFace.GetEdges())
            {
                if (e == null || !EdgeIsAdjacentToFace(e, targetFace))
                    continue;
                if (!TrySelectEdgeOnFaceForDimension(
                        swApp, swModel, view, targetFace, e, append, out failDetail))
                    continue;

                if (TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) && mid != null)
                    anchorModelUsed = mid;
                else if (TryGetEdgeMidpointModel(e, out mid) && mid != null)
                    anchorModelUsed = mid;
                return true;
            }

            if (string.IsNullOrEmpty(failDetail))
                failDetail = "目标面垂足/顶点/棱均无法拾取";
            return false;
        }
        static bool TryAddInnerArcSketchPointToPlaneFacePoint(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] arcModelM,
            Face? measureFaceA,
            Face targetFace,
            double expectedDistM,
            double[]? bendAxis,
            ref double textStaggerM,
            out string failReason,
            string logTag,
            bool finalizeAgainstPlaneNormal = false,
            double? finalizeDistanceOverrideM = null,
            bool? preferSlantEdgePick = null)
        {
            failReason = "";
            bool slantEdgePick = preferSlantEdgePick ??
                (logTag == IntraNodeInnerArcToSecondaryLogTag);
            if (arcModelM == null || arcModelM.Length < 3 || targetFace == null ||
                !((Surface)targetFace.GetSurface()).IsPlane())
            {
                failReason = "参数无效";
                return false;
            }

            if (!TryCreateSketchPointAtModelInView(
                    swApp, swModel, view, arcModelM, logTag, out var arcSketchPoint, out failReason) ||
                arcSketchPoint == null)
                return false;

            if (!TryPointToPlaneDistanceM(targetFace, arcModelM, out expectedDistM))
            {
                failReason = "内弧点到目标面法向距无效";
                return false;
            }

            if (expectedDistM < 0.001)
            {
                failReason = "内弧点到目标面法向距过小";
                return false;
            }

            double[]? onTarget = null;
            if (!TrySnapModelPointOntoFacePlane(targetFace, arcModelM, out onTarget) || onTarget == null)
            {
                if (!TryGetFaceInteriorPoint(targetFace, out onTarget) || onTarget == null)
                {
                    failReason = "目标面拾取点无效";
                    return false;
                }
            }

            double anchorSep = Distance3D(arcModelM, onTarget);
            if (Math.Abs(anchorSep - expectedDistM) > GetDimensionMatchSlackM(expectedDistM))
            {
                failReason =
                    $"草图点距{anchorSep * 1000:F1}mm与法向距{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectSketchPointInView(swModel, view, arcSketchPoint, false, out failReason))
                    return false;

                if (!TrySelectInnerArcPointToPlaneTarget(
                        swApp, swModel, view, targetFace, onTarget, bendAxis, true, out failReason,
                        out var pickAnchor, preferSlantEdgePick: slantEdgePick))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (pickAnchor != null)
                    onTarget = pickAnchor;

                if (!TrySnapModelPointOntoFacePlane(targetFace, onTarget, out var snappedOnFace) ||
                    snappedOnFace == null)
                {
                    swModel.ClearSelection2(true);
                    failReason = "目标面拾取点投影失败";
                    return false;
                }

                onTarget = snappedOnFace;

                if (finalizeAgainstPlaneNormal &&
                    finalizeDistanceOverrideM == null &&
                    !IsModelPointOnTargetPlane(targetFace, onTarget))
                {
                    swModel.ClearSelection2(true);
                    failReason = "拾取锚点不在目标平面上(可能落到圆弧/圆柱)";
                    return false;
                }

                double finalizeExpectedM = 0;
                if (finalizeDistanceOverrideM is > 1e-6)
                    finalizeExpectedM = finalizeDistanceOverrideM.Value;
                else if (finalizeAgainstPlaneNormal)
                {
                    if (!TryPointToPlaneDistanceM(targetFace, arcModelM, out var planeDistM) || planeDistM < 0.001)
                    {
                        swModel.ClearSelection2(true);
                        failReason = "内弧点到目标面法向距无效";
                        return false;
                    }

                    finalizeExpectedM = planeDistM;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, arcModelM, onTarget, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (!TryFinalizeInnerArcPointToPlaneDimension(
                        swModel, added, finalizeExpectedM, expectedDistM, logTag, x, y, out failReason))
                {
                    swModel.ClearSelection2(true);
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
        }

        static int ProcessBendNodeNon90InnerFirstSecondary(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            int nodeIndex,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null || node.Axis == null)
                return 0;

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModelM) || arcModelM == null)
            {
                AddReason(reasonStats, "节点内非90_无内弧中点", FormatBendNodeContext(node, nodeIndex));
                return 0;
            }

            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            int dimensionCount = 0;
            var axis = node.Axis;
            var firstLevelFaces = node.FirstLevelFaces;
            var secondaryFaces = node.SecondaryFaces;

            Face? innerFirst = null;
            foreach (var f in firstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (IsInnerArcFirstLevelFace(node, f, nodeIndex))
                {
                    innerFirst = f;
                    break;
                }
            }

            var orderedSecondary = secondaryFaces.ToList();
            orderedSecondary.Sort((a, b) => CompareSecondaryFaceForInnerArcSlantOpening(a, b, arcModelM));

            foreach (var item in orderedSecondary)
            {
                var secFace = item.face;
                if (secFace == null || !((Surface)secFace.GetSurface()).IsPlane())
                    continue;

                var pairKey = GetFacePairKey(
                    node.InnerCylinderFace, secFace, InnerArcPointSecondaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                double dist = 0;
                if (!TryPointToPlaneDistanceM(secFace, arcModelM, out dist))
                    continue;

                if (!IsViableInnerArcToSecondarySlantOpening(node, secFace, dist))
                {
                    AddReason(reasonStats, "节点内非90_跳过贴弧二级面", nodeCtx);
                    continue;
                }

                if (TryAddInnerArcSketchPointToPlaneFacePoint(
                        swApp, swModel, view, arcModelM, innerFirst, secFace, dist, axis,
                        ref textStaggerM, out var fail, IntraNodeInnerArcToSecondaryLogTag))
                {
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetFacePairKey(innerFirst ?? node.InnerCylinderFace, secFace, "节点内一级—二级"));
                    dimensionCount++;
                    AddReason(reasonStats, "节点内_配对成功_内弧点二级面", nodeCtx);
                    Console.WriteLine(
                        $"节点内非90°配对成功（{nodeCtx}）：内弧草图点—二级面，面距≈{dist * 1000:F1} mm");
                    break;
                }

                if (fail != null)
                    AddReason(reasonStats, $"节点内非90_内弧点二级面失败({fail})", nodeCtx);
            }

            return dimensionCount;
        }

        static List<(Face tertiaryFace, double distM, Face outerFirst)> CollectNon90InnerArcTertiaryCandidates(
            BendNode node,
            double[] arcModelM,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces)
        {
            var list = new List<(Face tertiaryFace, double distM, Face outerFirst)>();
            var seen = new HashSet<Face>(new ReferenceEqualityComparer<Face>());

            foreach (var outerFirst in node.OuterFirstLevelFaces)
            {
                if (outerFirst == null || !IsOuterCylinderFirstLevelFace(node, outerFirst))
                    continue;
                if (!((Surface)outerFirst.GetSurface()).IsPlane())
                    continue;

                foreach (var item in secondaryFaces)
                {
                    var tertiaryFace = ResolveCrossArcTertiaryFace(
                        node, outerFirst, item.sourceFirstFace, item.face, item.bridgeArcFace);
                    if (tertiaryFace == null || !((Surface)tertiaryFace.GetSurface()).IsPlane())
                        continue;
                    if (!IsCrossArcOppositeSecondarySource(outerFirst, item.sourceFirstFace))
                        continue;
                    if (IsSameFace(tertiaryFace, outerFirst) || FacesIntersect(tertiaryFace, outerFirst))
                        continue;
                    if (seen.Contains(tertiaryFace))
                        continue;

                    if (node.Axis == null)
                        continue;

                    double stepDist = ComputeCrossArcOuterToSecondaryDistanceM(
                        outerFirst, tertiaryFace, item.sourceFirstFace, node.Axis);
                    if (stepDist < _crossBendStepMinDistM)
                        continue;
                    if (!BendNodeIsAbout90Degrees(node) && !IsStepBandDistanceM(stepDist))
                        continue;

                    if (!TryPointToPlaneDistanceM(tertiaryFace, arcModelM, out var arcDist) ||
                        arcDist < _crossBendStepMinDistM)
                        continue;

                    seen.Add(tertiaryFace);
                    list.Add((tertiaryFace, stepDist, outerFirst));
                }
            }

            list.Sort((a, b) => CompareInnerArcTertiaryCandidate(a, b, node));

            return list;
        }

        /// <summary>非约 90° 内弧—外三级：台阶带内优先接近 ~50 mm 的台阶，避免误试传播面或超大跨距。</summary>
        static int CompareInnerArcTertiaryCandidate(
            (Face tertiaryFace, double distM, Face outerFirst) a,
            (Face tertiaryFace, double distM, Face outerFirst) b,
            BendNode node)
        {
            bool aStep = IsStepBandDistanceM(a.distM);
            bool bStep = IsStepBandDistanceM(b.distM);
            if (aStep != bStep)
                return bStep.CompareTo(aStep);
            double nominal = BendNodeIsAbout90Degrees(node) ? 0.02 : 0.05;
            return Math.Abs(a.distM - nominal).CompareTo(Math.Abs(b.distM - nominal));
        }

        static int ProcessBendNodeNon90InnerArcToOuterTertiary(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
            int nodeIndex,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats)
        {
            if (BendNodeIsAbout90Degrees(node) || node.InnerCylinderFace == null || node.Axis == null)
                return 0;

            if (!TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcModelM) || arcModelM == null)
            {
                AddReason(reasonStats, "节点内非90_无内弧中点", FormatBendNodeContext(node, nodeIndex));
                return 0;
            }

            string nodeCtx = FormatBendNodeContext(node, nodeIndex);
            int dimensionCount = 0;
            var axis = node.Axis;
            var secondaryFaces = node.SecondaryFaces;

            Face? innerFirst = null;
            foreach (var f in node.FirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (IsInnerArcFirstLevelFace(node, f, nodeIndex))
                {
                    innerFirst = f;
                    break;
                }
            }

            bool placed = false;
            string? lastFail = null;
            var tertiaryCandidates = CollectNon90InnerArcTertiaryCandidates(node, arcModelM, secondaryFaces);

            if (tertiaryCandidates.Count == 0)
            {
                Console.WriteLine(
                    $"[benddim 非90外三级面无候选] {nodeCtx} · 外一级 {node.OuterFirstLevelFaces.Count} 个 · 二级传播 {secondaryFaces.Count} 个");
                AddReason(reasonStats, "节点内非90_外三级面无候选", nodeCtx);
                return 0;
            }

            foreach (var (tertiaryFace, stepDist, outerFirst) in tertiaryCandidates)
            {
                var pairKey = GetFacePairKey(
                    node.InnerCylinderFace, tertiaryFace, InnerArcPointOuterTertiaryDedupeLevel);
                if (dimensionedPairs.Contains(pairKey))
                    continue;

                if (TertiaryMatchesInterNodeAttempt(outerFirst, tertiaryFace, stepDist))
                {
                    AddReason(reasonStats, "节点内非90_跳过节点间已尝试同距", nodeCtx);
                    continue;
                }

                // 内弧—外三级与节点间外一级跨距用途不同，不因节点间占用外一级面而跳过
                if (!TryPointToPlaneDistanceM(tertiaryFace, arcModelM, out var arcDist) ||
                    arcDist < _crossBendStepMinDistM)
                    continue;

                if (TryAddInnerArcToOuterTertiaryDimension(
                        swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDist, axis,
                        stepDist, ref textStaggerM, out var fail))
                {
                    dimensionedPairs.Add(pairKey);
                    dimensionedPairs.Add(GetFacePairKey(outerFirst, tertiaryFace, CrossArcFirstSecondaryLevel));
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点内_配对成功_内弧点外三级面", nodeCtx);
                    Console.WriteLine(
                        $"节点内非90°配对成功（{nodeCtx}）：内弧草图点—外三级面 {FormatOuterFirstFaceAreaMm2(tertiaryFace)} mm²，台阶距≈{stepDist * 1000:F1} mm");
                    break;
                }

                lastFail = fail;
                AddReason(reasonStats, $"节点内非90_内弧点外三级面失败({fail})", nodeCtx);
            }

            if (!placed && lastFail != null)
                Console.WriteLine($"节点内非90°内弧—外三级面标注未成功（{nodeCtx}）：{lastFail}");

            return dimensionCount;
        }

        static bool TryAddInnerArcToOuterTertiaryDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] arcModelM,
            Face? innerFirst,
            Face tertiaryFace,
            double arcDistM,
            double[]? bendAxis,
            double stepDistM,
            ref double textStaggerM,
            out string failReason)
        {
            if (TryAddInnerArcSketchPointToPlaneFacePoint(
                    swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDistM, bendAxis,
                    ref textStaggerM, out failReason, IntraNodeInnerArcToOuterTertiaryLogTag,
                    finalizeAgainstPlaneNormal: false,
                    finalizeDistanceOverrideM: stepDistM,
                    preferSlantEdgePick: false))
                return true;

            if (TryAddInnerArcSketchPointToPlaneFacePoint(
                    swApp, swModel, view, arcModelM, innerFirst, tertiaryFace, arcDistM, bendAxis,
                    ref textStaggerM, out failReason, IntraNodeInnerArcToOuterTertiaryLogTag,
                    finalizeAgainstPlaneNormal: false,
                    finalizeDistanceOverrideM: stepDistM,
                    preferSlantEdgePick: true))
                return true;

            return false;
        }

        static int ProcessGraphEdgesMixedInnerArcToOuterFirst(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                ExitDrawingSketchIfActive(swModel);
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);
                bool bendA90 = BendNodeIsAbout90Degrees(nodes[edge.NodeA]);
                bool bendB90 = BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                if (bendA90 == bendB90)
                    continue;

                int non90Idx = bendA90 ? edge.NodeB : edge.NodeA;
                int ninetyIdx = bendA90 ? edge.NodeA : edge.NodeB;
                var non90Node = nodes[non90Idx];
                var ninetyNode = nodes[ninetyIdx];
                Face? connectedOn90 = bendA90 ? edge.ConnectedFirstFaceA : edge.ConnectedFirstFaceB;

                var axisGa = non90Node.Axis;
                var axisGb = ninetyNode.Axis;
                if (axisGa == null || axisGb == null ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGa, xformData) ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGb, xformData))
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_跳过_圆柱轴未垂直于视图", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(non90Node.InnerCylinderFace, out var arcModelM) ||
                    arcModelM == null)
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_非约90侧无弧中点", edgeCtx);
                    continue;
                }

                Face? innerPlane = null;
                foreach (var f in non90Node.FirstLevelFaces)
                {
                    if (f == null || !((Surface)f.GetSurface()).IsPlane())
                        continue;
                    if (non90Node.InnerCylinderFace != null && FacesIntersect(f, non90Node.InnerCylinderFace))
                    {
                        innerPlane = f;
                        break;
                    }
                }

                var targetFaces = new List<Face>();
                void TryAddTargetFace(Face? f)
                {
                    if (f == null || !((Surface)f.GetSurface()).IsPlane())
                        return;
                    if (connectedOn90 != null && IsSameFace(f, connectedOn90))
                        return;
                    if (targetFaces.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                        return;
                    targetFaces.Add(f);
                }

                foreach (var f in ninetyNode.OuterFirstLevelFaces)
                    TryAddTargetFace(f);
                // 约 90° 侧跨节点目标可为内弧一级面（如 25189 mm²），不限于外圆柱一级面
                foreach (var f in GetInnerArcFirstLevelFaces(ninetyNode, ninetyIdx, edges))
                    TryAddTargetFace(f);

                var candidates = new List<(Face face, string pairKey, double dist, bool innerArcFirst)>();
                foreach (var targetFace in targetFaces)
                {
                    bool innerArcFirst = IsInnerArcFirstLevelFace(ninetyNode, targetFace, ninetyIdx, edges);

                    var pairKey = GetFacePairKey(
                        non90Node.InnerCylinderFace, targetFace, InterNodeInnerArcToNonSharedFaceDedupeLevel);
                    if (dimensionedPairs.Contains(pairKey))
                        continue;

                    double dist = 0;
                    if (TryPointToPlaneDistanceM(targetFace, arcModelM, out var dPlane))
                        dist = dPlane;
                    else if (innerPlane != null)
                        dist = FaceToFaceDistance(innerPlane, targetFace, axisGb);
                    else if (non90Node.InnerCylinderFace != null)
                        dist = FaceToFaceDistance(non90Node.InnerCylinderFace, targetFace, axisGb);

                    if (dist < 0.001)
                        continue;

                    candidates.Add((targetFace, pairKey, dist, innerArcFirst));
                }

                if (candidates.Count == 0)
                {
                    AddReason(reasonStats, "节点间内弧点非共边面_无可选一级面", edgeCtx);
                    continue;
                }

                candidates.Sort((a, b) =>
                {
                    if (a.innerArcFirst != b.innerArcFirst)
                        return b.innerArcFirst.CompareTo(a.innerArcFirst);
                    return a.dist.CompareTo(b.dist);
                });
                bool placed = false;
                string? lastFail = null;
                foreach (var cand in candidates)
                {
                    double areaMm2 = cand.face.GetArea() * 1000000;
                    string faceRole = cand.innerArcFirst
                        ? "内弧一级"
                        : (IsOuterCylinderFirstLevelFace(ninetyNode, cand.face) ? "外一级" : "一级");
                    Console.WriteLine(
                        $"[benddim 节点间内弧点—非共边面] {edgeCtx} · {faceRole} {areaMm2:F2} mm² · 面距≈{cand.dist * 1000:F2} mm");

                    if (!TryAddInnerArcSketchPointToPlaneFacePoint(
                            swApp, swModel, view, arcModelM, innerPlane, cand.face, cand.dist, axisGb,
                            ref textStaggerM, out lastFail, InterNodeInnerArcToNonSharedFaceLogTag,
                            finalizeAgainstPlaneNormal: false,
                            finalizeDistanceOverrideM: cand.dist,
                            preferSlantEdgePick: false))
                    {
                        if (!TryAddInnerArcSketchPointToPlaneFacePoint(
                                swApp, swModel, view, arcModelM, innerPlane, cand.face, cand.dist, axisGb,
                                ref textStaggerM, out lastFail, InterNodeInnerArcToNonSharedFaceLogTag,
                                finalizeAgainstPlaneNormal: false,
                                finalizeDistanceOverrideM: cand.dist,
                                preferSlantEdgePick: true))
                        {
                            AddReason(reasonStats, $"节点间内弧点非共边面_{lastFail}", edgeCtx);
                            continue;
                        }
                    }

                    dimensionedPairs.Add(cand.pairKey);
                    if (IsOuterCylinderFirstLevelFace(ninetyNode, cand.face))
                        RecordInterNodeOuterFirstFaceUsed(
                            interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                            ninetyIdx, cand.face, non90Idx, edge, cand.dist);
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点间内弧点非共边面_配对成功", edgeCtx);
                    Console.WriteLine(
                        $"节点间内弧点—非共边面配对成功：{edgeCtx}，一级 {areaMm2:F2} mm²，面距≈{cand.dist * 1000:F2} mm");
                    break;
                }

                if (!placed)
                    AddReason(reasonStats, $"节点间内弧点非共边面_配对失败(末次:{lastFail ?? "未知"})", edgeCtx);
            }

            return dimensionCount;
        }

        static int ProcessGraphEdges(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            Dictionary<int, HashSet<Face>> interNodeUsedOuterFirstByNode,
            List<BendDimInterNodeFaceReservation> interNodeFaceReservations,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                ExitDrawingSketchIfActive(swModel);
                var connectedFaceA = edge.ConnectedFirstFaceA;
                var connectedFaceB = edge.ConnectedFirstFaceB;
                var axisA = nodes[edge.NodeA].Axis;
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);

                if (connectedFaceA == null || connectedFaceB == null || axisA == null)
                {
                    AddReason(reasonStats, "节点间_连接信息缺失", edgeCtx);
                    continue;
                }

                var axisB = nodes[edge.NodeB].Axis;
                if (!IsBendAxisNormalToDrawingViewPlane(axisA, xformData) ||
                    axisB == null || !IsBendAxisNormalToDrawingViewPlane(axisB, xformData))
                {
                    AddReason(reasonStats, "节点间_跳过_一侧或两侧圆柱轴未垂直于视图平面", edgeCtx);
                    continue;
                }

                bool bendA90 = BendNodeIsAbout90Degrees(nodes[edge.NodeA]);
                bool bendB90 = BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                if (!bendA90 && !bendB90)
                {
                    AddReason(reasonStats, "节点间_双侧非约90留内弧草图双点", edgeCtx);
                    continue;
                }

                if (!bendA90 || !bendB90)
                {
                    AddReason(reasonStats, "节点间_约90与非约90留内弧点非共边面", edgeCtx);
                    continue;
                }

                // 双侧约 90° 节点间：完全跳过连接面，只处理两节点外圆柱来源一级面中的非连接面配对
                var nodeAOuterFaces = nodes[edge.NodeA].OuterFirstLevelFaces;
                var nodeBOuterFaces = nodes[edge.NodeB].OuterFirstLevelFaces;
                if (nodeAOuterFaces.Count == 0 || nodeBOuterFaces.Count == 0)
                {
                    AddReason(reasonStats, "节点间_外圆柱一级面不足", edgeCtx);
                    continue;
                }

                var pairCandidates = new List<(Face faceA, Face faceB, string pairKey, double dist)>();
                foreach (var faceA in nodeAOuterFaces)
                {
                    if (IsSameFace(faceA, connectedFaceA)) continue;
                    foreach (var faceB in nodeBOuterFaces)
                    {
                        if (IsSameFace(faceB, connectedFaceB)) continue;
                        if (IsSameFace(faceA, faceB)) continue;
                        if (FacesIntersect(faceA, faceB)) continue;

                        var pairKey = GetFacePairKey(faceA, faceB, "节点间外圆柱非连接一级面");
                        if (dimensionedPairs.Contains(pairKey)) continue;

                        if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                            continue;

                        double dist = FaceToFaceDistanceInterNode(faceA, faceB, axisA);
                        if (dist < 0.001)
                            continue;

                        pairCandidates.Add((faceA, faceB, pairKey, dist));
                    }
                }

                if (pairCandidates.Count == 0)
                {
                    Console.WriteLine($"节点间未找到可标注的外圆柱非连接面配对：NodeA={edge.NodeA}, NodeB={edge.NodeB}");
                    AddReason(reasonStats, "节点间_无可标注面配对", edgeCtx);
                    continue;
                }

                const double nominalStepM = 0.02;
                pairCandidates.Sort((a, b) =>
                {
                    bool aBand = IsStepBandDistanceM(a.dist);
                    bool bBand = IsStepBandDistanceM(b.dist);
                    if (aBand != bBand)
                        return bBand.CompareTo(aBand);
                    if (aBand)
                        return Math.Abs(a.dist - nominalStepM).CompareTo(Math.Abs(b.dist - nominalStepM));
                    return b.dist.CompareTo(a.dist);
                });
                bool placed = false;
                string? lastInterFail = null;
                foreach (var candidate in pairCandidates)
                {
                    var areaA = candidate.faceA.GetArea() * 1000000;
                    var areaB = candidate.faceB.GetArea() * 1000000;
                    GetParallelPlaneDistanceBreakdownM(
                        candidate.faceA, candidate.faceB, axisA,
                        out var dp, out var da, out var di, out var dv, out var dk, out _, out _);
                    Console.WriteLine(
                        $"[benddim 节点间面距] {edgeCtx} · A={areaA:F2} B={areaB:F2} mm² · 采用={candidate.dist * 1000:F2} mm"
                        + $" · 分解 法向{dp * 1000:F1} 沿折弯{da * 1000:F1} 面内{di * 1000:F1} 顶点{dv * 1000:F1} Pick{dk * 1000:F1}");

                    var spanAugment = new List<Face>();
                    spanAugment.AddRange(nodeAOuterFaces);
                    spanAugment.AddRange(nodeBOuterFaces);
                    if (!TryAddDimension(
                            swApp, swModel, view, xformData, candidate.faceA, candidate.faceB, axisA,
                            "节点间外圆柱非连接一级面", ref textStaggerM, out var failReason,
                            allowEdgeOnInView: true, coplanarSpanAugmentFaces: spanAugment,
                            skipGlobalMeasureDedup: false, bendNodeA: nodes[edge.NodeA], bendNodeB: nodes[edge.NodeB],
                            interNodeDebugCtx: edgeCtx, interNodeNodeIndexA: edge.NodeA, interNodeNodeIndexB: edge.NodeB))
                    {
                        lastInterFail = failReason;
                        AddReason(reasonStats, $"节点间_{failReason}", edgeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(candidate.pairKey);
                    RecordInterNodeMeasureAttempt(candidate.dist, areaA, areaB);
                    RecordInterNodeOuterFirstFaceUsed(
                        interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                        edge.NodeA, candidate.faceA, edge.NodeB, edge, candidate.dist);
                    RecordInterNodeOuterFirstFaceUsed(
                        interNodeUsedOuterFirstByNode, interNodeFaceReservations, nodes,
                        edge.NodeB, candidate.faceB, edge.NodeA, edge, candidate.dist);
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点间_配对成功", edgeCtx);
                    Console.WriteLine(
                        $"节点间配对成功：NodeA={edge.NodeA}, NodeB={edge.NodeB}, A面积={areaA:F2} mm^2, B面积={areaB:F2} mm^2（仅各自折弯上的该外一级面不再参与本节点内跨折弯一级—二级）");
                    break;
                }

                if (!placed)
                {
                    Console.WriteLine($"节点间配对失败：NodeA={edge.NodeA}, NodeB={edge.NodeB}，候选均不可标注");
                    var tail = lastInterFail ?? "未知";
                    AddReason(reasonStats, $"节点间_配对失败(全部候选未通过·末次:{tail})", edgeCtx);
                }
            }
            return dimensionCount;
        }
        static bool TryCreateSketchPointAtModelInView(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelM,
            string pathTag,
            out SketchPoint? sketchPoint,
            out string failReason)
        {
            sketchPoint = null;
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

                var fingerprintsBefore = GetSketchPointFingerprints((Sketch)view.GetSketch());
                swModel.SketchManager.InsertSketch(true);

                if (!TryModelPointToDrawingViewSketchLocal(
                        swApp, view, swModel, modelM, out var skCoords, out var tfArc))
                {
                    failReason = "模型点到视图草图局部坐标变换失败(" + (tfArc ?? "?") + ")";
                    BendDimLogSketchCreatePointFailure(pathTag + "·变换", view, modelM, null, tfArc ?? "");
                    return false;
                }

                swModel.SketchManager.AddToDB = true;
                object? retPt = swModel.SketchManager.CreatePoint(skCoords[0], skCoords[1], skCoords[2]);
                if (retPt == null)
                {
                    swModel.SketchManager.AddToDB = false;
                    failReason = "CreatePoint失败";
                    BendDimLogSketchCreatePointFailure(
                        pathTag + "·CreatePoint", view, modelM, skCoords, "SketchManager.CreatePoint 返回 null");
                    return false;
                }

                if (TryCoerceCreatePointResultToSketchPoint(retPt) == null)
                {
                    Console.WriteLine(
                        $"[benddim 草图建点] {pathTag} CreatePoint 返回非 SketchPoint 可识别类型: {retPt.GetType().FullName}");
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

                SketchPoint? resolved = ResolveCreatedSketchPointWhileSketchActive(
                    activeSk, fingerprintsBefore, skCoords, retPt, null, SketchPointPickSketchSpaceTolM);

                swModel.SketchManager.InsertSketch(false);

                var vSketch = (Sketch)view.GetSketch();
                if (vSketch == null)
                {
                    failReason = "退出草图后无法取视图草图";
                    return false;
                }

                const double modelPickTolM = 0.006;
                if (resolved == null)
                {
                    resolved = ResolveSketchPointAfterCreate(
                        swApp, view, vSketch, fingerprintsBefore, skCoords, modelM, null,
                        SketchPointPickSketchSpaceTolM, modelPickTolM);
                }

                if (resolved == null)
                {
                    int nPt = CollectSketchPointsFromSketch(vSketch).Count;
                    Console.WriteLine(
                        $"[benddim 草图点解析] {pathTag}·点未匹配 · 视图「{view.Name}」 · 模型mm({modelM[0] * 1000:F3},{modelM[1] * 1000:F3},{modelM[2] * 1000:F3}) · 草图局部({skCoords[0]:G9},{skCoords[1]:G9},{skCoords[2]:G9}) · 视图草图内点数={nPt}");
                    failReason = "无法识别新建草图点(草图坐标/模型校验)";
                    return false;
                }

                sketchPoint = resolved;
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

        static bool TrySelectSketchPointInView(
            ModelDoc2 swModel,
            View view,
            SketchPoint sp,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            try
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                SelectSketchPointInView(sp, append, selData);
                return true;
            }
            catch (Exception ex)
            {
                failDetail = "Select4草图点异常: " + ex.Message;
                return false;
            }
        }
        static int ProcessGraphEdgesInnerArcMidpointDimensions(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            List<BendNode> nodes,
            List<BendEdge> edges,
            ref double textStaggerM,
            HashSet<string> doneKeys,
            Dictionary<string, int> reasonStats)
        {
            int dimensionCount = 0;
            foreach (var edge in edges)
            {
                ExitDrawingSketchIfActive(swModel);
                int iLo = Math.Min(edge.NodeA, edge.NodeB);
                int iHi = Math.Max(edge.NodeA, edge.NodeB);
                string pairKey = $"节点间内弧中点|{iLo}|{iHi}";
                if (doneKeys.Contains(pairKey)) continue;

                var na = nodes[edge.NodeA];
                var nb = nodes[edge.NodeB];
                string edgeCtx = FormatGraphEdgeContext(nodes, edge);

                var axisGa = na.Axis;
                var axisGb = nb.Axis;
                if (axisGa == null || axisGb == null ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGa, xformData) ||
                    !IsBendAxisNormalToDrawingViewPlane(axisGb, xformData))
                {
                    AddReason(reasonStats, "节点间内弧中点_跳过_一侧或两侧圆柱轴未垂直于视图平面", edgeCtx);
                    continue;
                }

                if (BendNodeIsAbout90Degrees(na) || BendNodeIsAbout90Degrees(nb))
                {
                    AddReason(reasonStats, "节点间内弧中点_折弯角约90跳过画点", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(na.InnerCylinderFace, out var ma) || ma == null)
                {
                    AddReason(reasonStats, "节点间内弧中点_A无弧中点", edgeCtx);
                    continue;
                }

                if (!TryGetInnerBendArcMidpointModel(nb.InnerCylinderFace, out var mb) || mb == null)
                {
                    AddReason(reasonStats, "节点间内弧中点_B无弧中点", edgeCtx);
                    continue;
                }

                if (!TryCreateTwoSketchPointsThenPointToPointDimension(
                        swApp, swModel, view, ma, mb, ref textStaggerM, out var fail))
                {
                    AddReason(reasonStats, $"节点间内弧中点标注失败({fail})", edgeCtx);
                    continue;
                }

                doneKeys.Add(pairKey);
                dimensionCount++;
                AddReason(reasonStats, "节点间内弧中点标注成功", edgeCtx);
                Console.WriteLine($"节点间内弧中点标注成功：{edgeCtx}");
            }

            return dimensionCount;
        }
        const double InnerBendArcSkipNearFullCircleFactor = 0.92;
        static bool TryGetInnerBendArcMidpointModel(Face? innerCylinderFace, out double[]? midOut)
        {
            midOut = null;
            if (innerCylinderFace == null) return false;
            if (!TryGetCylinderData(innerCylinderFace, out _, out _, out var innerRadius) || innerRadius < 1e-9)
                return false;

            double radiusTol = Math.Max(innerRadius * 0.06, 5e-5);
            double maxSpanForBendArc = 2.0 * Math.PI * InnerBendArcSkipNearFullCircleFactor;
            Edge? bestEdge = null;
            double bestParamSpan = -1;

            foreach (Edge e in (object[])innerCylinderFace.GetEdges())
            {
                var curve = (Curve)e.GetCurve();
                if (curve == null || !curve.IsCircle()) continue;

                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7) continue;
                double r = cp[6];
                if (Math.Abs(r - innerRadius) > radiusTol) continue;

                curve.GetEndParams(out var t0, out var t1, out _, out _);
                double span = Math.Abs(t1 - t0);
                if (span < 1e-12) continue;
                if (span >= maxSpanForBendArc)
                    continue;

                if (span > bestParamSpan)
                {
                    bestParamSpan = span;
                    bestEdge = e;
                }
            }

            if (bestEdge == null)
                return false;

            var c = (Curve)bestEdge.GetCurve();
            c.GetEndParams(out var p0, out var p1, out _, out _);
            double tMid = (p0 + p1) * 0.5;

            if (!TryCurveEvaluatePoint3D(c, tMid, out var pt))
                return false;

            midOut = pt;
            return true;
        }

        static bool TryCurveEvaluatePoint3D(Curve curve, double t, out double[]? pt)
        {
            pt = null;
            try
            {
                var ev = curve.Evaluate(t);
                if (ev is double[] da && da.Length >= 3)
                {
                    pt = new[] { da[0], da[1], da[2] };
                    return true;
                }

                if (ev is object[] oa && oa.Length >= 3 &&
                    TryCoerceToDouble(oa[0], out var x) &&
                    TryCoerceToDouble(oa[1], out var y) &&
                    TryCoerceToDouble(oa[2], out var z))
                {
                    pt = new[] { x, y, z };
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryCoerceToDouble(object? o, out double v)
        {
            v = 0;
            if (o == null) return false;
            switch (o)
            {
                case double d:
                    v = d;
                    return true;
                case float f:
                    v = f;
                    return true;
                case int i:
                    v = i;
                    return true;
                default:
                    return double.TryParse(o.ToString(), out v);
            }
        }
        static bool TryModelPointToDrawingViewSketchLocal(
            ISldWorks swApp,
            View view,
            ModelDoc2 swModel,
            double[] model3,
            out double[] sketch3,
            out string? transformFailDetail)
        {
            sketch3 = Array.Empty<double>();
            transformFailDetail = null;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    transformFailDetail = "IGetMathUtility 为空";
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(model3);
                if (mp == null)
                {
                    transformFailDetail = "MathUtility.CreatePoint(模型点) 返回空";
                    return false;
                }

                var modelToSheet = (MathTransform)view.ModelToViewTransform;
                if (modelToSheet == null)
                {
                    transformFailDetail = "view.ModelToViewTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(modelToSheet);

                Sketch? sk = null;
                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        sk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                if (sk == null)
                {
                    try
                    {
                        sk = (Sketch)view.GetSketch();
                    }
                    catch
                    {
                        sk = null;
                    }
                }

                if (sk == null)
                {
                    transformFailDetail = "无法取得视图草图(ActiveSketch 与 view.GetSketch 均为空)";
                    return false;
                }

                var sheetToSketch = (MathTransform)sk.ModelToSketchTransform;
                if (sheetToSketch == null)
                {
                    transformFailDetail = "sketch.ModelToSketchTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(sheetToSketch);

                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                {
                    transformFailDetail = "变换后 ArrayData 无效";
                    return false;
                }

                if (double.IsNaN(arr[0]) || double.IsInfinity(arr[0])
                    || double.IsNaN(arr[1]) || double.IsInfinity(arr[1])
                    || double.IsNaN(arr[2]) || double.IsInfinity(arr[2]))
                {
                    transformFailDetail =
                        $"变换后坐标非有限值 ({arr[0]:G},{arr[1]:G},{arr[2]:G})";
                    return false;
                }

                sketch3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch (Exception ex)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }
        static bool TrySheetXYToDrawingViewSketchLocal(
            ISldWorks swApp,
            View view,
            ModelDoc2 swModel,
            double sheetX,
            double sheetY,
            out double[] sketch3,
            out string? transformFailDetail)
        {
            sketch3 = Array.Empty<double>();
            transformFailDetail = null;
            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    transformFailDetail = "IGetMathUtility 为空";
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(new[] { sheetX, sheetY, 0.0 });
                if (mp == null)
                {
                    transformFailDetail = "MathUtility.CreatePoint(图纸点) 返回空";
                    return false;
                }

                Sketch? sk = null;
                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        sk = (Sketch)swModel.SketchManager.ActiveSketch;
                }
                catch
                {
                    // ignored
                }

                if (sk == null)
                {
                    try
                    {
                        sk = (Sketch)view.GetSketch();
                    }
                    catch
                    {
                        sk = null;
                    }
                }

                if (sk == null)
                {
                    transformFailDetail = "无法取得视图草图(ActiveSketch 与 view.GetSketch 均为空)";
                    return false;
                }

                var sheetToSketch = (MathTransform)sk.ModelToSketchTransform;
                if (sheetToSketch == null)
                {
                    transformFailDetail = "sketch.ModelToSketchTransform 为空";
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(sheetToSketch);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 3)
                {
                    transformFailDetail = "变换后 ArrayData 无效";
                    return false;
                }

                if (double.IsNaN(arr[0]) || double.IsInfinity(arr[0])
                    || double.IsNaN(arr[1]) || double.IsInfinity(arr[1])
                    || double.IsNaN(arr[2]) || double.IsInfinity(arr[2]))
                {
                    transformFailDetail =
                        $"变换后坐标非有限值 ({arr[0]:G},{arr[1]:G},{arr[2]:G})";
                    return false;
                }

                sketch3 = new[] { arr[0], arr[1], arr[2] };
                return true;
            }
            catch (Exception ex)
            {
                transformFailDetail = "异常: " + ex.Message;
                return false;
            }
        }
        static bool BendDimTryEnterViewSketchForDrawingDebug(
            DrawingDoc drawingDoc,
            ModelDoc2 swModel,
            View view,
            out Sketch? sketch,
            out string? failDetail)
        {
            sketch = null;
            failDetail = null;
            try
            {
                drawingDoc.ActivateView(view.Name);
                sketch = (Sketch)view.GetSketch();
                if (sketch == null)
                {
                    failDetail = "view.GetSketch() 为空";
                    return false;
                }

                try
                {
                    if (swModel.SketchManager.ActiveSketch != null)
                        swModel.SketchManager.InsertSketch(false);
                }
                catch
                {
                    // ignored
                }

                swModel.ClearSelection2(true);
                try
                {
                    swModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                }
                catch
                {
                    // 部分版本无需先选视图
                }

                swModel.SketchManager.InsertSketch(true);
                if (swModel.SketchManager.ActiveSketch != null)
                    sketch = (Sketch)swModel.SketchManager.ActiveSketch;

                if (sketch == null)
                {
                    failDetail = "InsertSketch(true) 后 ActiveSketch 仍为空";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                failDetail = ex.Message;
                return false;
            }
        }

        static void BendDimLogSketchCreatePointFailure(
            string pathTag,
            View view,
            double[] modelMeters,
            double[]? sketchLocalMeters,
            string detail)
        {
            static string Mm3(double[] m) =>
                $"({m[0] * 1000:F3},{m[1] * 1000:F3},{m[2] * 1000:F3})";
            string sk = sketchLocalMeters == null
                ? "—"
                : $"({sketchLocalMeters[0]:G9},{sketchLocalMeters[1]:G9},{sketchLocalMeters[2]:G9})";
            Console.WriteLine(
                $"[benddim 草图建点] {pathTag} · 视图「{view?.Name ?? "?"}」 · 模型mm{Mm3(modelMeters)} · 草图局部 {sk} · {detail}");
        }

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

        static void AddReason(Dictionary<string, int> reasonStats, string reason, string? context = null)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            var key = string.IsNullOrEmpty(context) ? reason : $"{reason} · {context}";
            if (!reasonStats.TryGetValue(key, out var count))
                reasonStats[key] = 1;
            else
                reasonStats[key] = count + 1;
        }
        static string ReasonBaseKey(string fullKey)
        {
            const string sep = " · ";
            int i = fullKey.IndexOf(sep, StringComparison.Ordinal);
            return i < 0 ? fullKey : fullKey.Substring(0, i);
        }
        static string GetBendDimPluginDirectory()
        {
            try
            {
                var loc = typeof(benddim).Assembly.Location;
                if (!string.IsNullOrEmpty(loc))
                {
                    var dir = Path.GetDirectoryName(loc);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
            }
            catch
            {
                // ignored
            }

            return string.IsNullOrEmpty(AppContext.BaseDirectory) ? "." : AppContext.BaseDirectory;
        }
static void PrintReasonStats(Dictionary<string, int> reasonStats)
        {
            var sb = new StringBuilder();
            void Emit(string line = "")
            {
                sb.AppendLine(line);
                Console.WriteLine(line);
            }

            Emit($"[benddim 原因统计 v2] {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Emit("若下面明细行没有「·」及折弯名/边信息，说明 SW 仍在使用旧版 DLL；请重新编译 sw_plugin 后完全退出并重启 SolidWorks。");
            Emit($"当前程序集: {typeof(benddim).Assembly.Location}");
            Emit();

            Emit("标注原因统计（明细，「·」后为折弯或节点边）：");
            if (reasonStats.Count == 0)
            {
                Emit("  无统计数据");
            }
            else
            {
                foreach (var item in reasonStats.OrderByDescending(x => x.Value).ThenBy(x => x.Key))
                    Emit($"  {item.Key}: {item.Value}");

                Emit();
                Emit("按原因类型汇总（合并相同原因、忽略折弯/边上下文）：");
                foreach (var g in reasonStats
                             .GroupBy(kv => ReasonBaseKey(kv.Key))
                             .Select(x => (Key: x.Key, Sum: x.Sum(p => p.Value), Lines: x.Count()))
                             .OrderByDescending(x => x.Sum)
                             .ThenBy(x => x.Key))
                {
                    var spread = g.Lines > 1 ? $"，分布于 {g.Lines} 条明细" : "";
                    Emit($"  {g.Key}: {g.Sum} 次{spread}");
                }
            }

            var logPath = Path.Combine(GetBendDimPluginDirectory(), "benddim_reason_stats.log");
            Emit();
            Emit($"[benddim] 本日志路径: {logPath}");
            try
            {
                File.WriteAllText(logPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex)
            {
                Emit($"[benddim] 写入原因统计文件失败: {ex.Message}");
            }
        }

        static bool FacesIntersect(Face faceA, Face faceB)
        {
            foreach (Edge e in (object[])faceA.GetEdges())
            {
                foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                {
                    if (adj == faceB) return true;
                }
            }
            return false;
        }

        static bool IsSameFace(Face faceA, Face faceB)
        {
            if (faceA == null || faceB == null) return false;
            if (Object.ReferenceEquals(faceA, faceB)) return true;
            return faceA.GetHashCode() == faceB.GetHashCode();
        }
        static bool FacesAreGeometricallySamePlane(Face faceA, Face faceB, double areaRelTol = 0.002)
        {
            if (IsSameFace(faceA, faceB))
                return true;
            if (faceA == null || faceB == null)
                return false;

            double aa = faceA.GetArea();
            double ab = faceB.GetArea();
            if (aa <= 0 || ab <= 0)
                return false;
            if (Math.Abs(aa - ab) / Math.Max(aa, ab) > areaRelTol)
                return false;
            if (!ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return false;
            if (!TryGetFaceInteriorPoint(faceB, out var pb) || pb == null)
                return false;

            return TryPointToPlaneDistanceM(faceA, pb, out var d) && d < 0.0005;
        }

        static bool EdgeIsAdjacentToFace(Edge? edge, Face? face)
        {
            if (edge == null || face == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (IsSameFace(adj, face)) return true;
            }

            return false;
        }
        static bool TrySelectDrawingEdgeInView(
            ModelDoc2 swModel,
            View view,
            Edge drawingEdge,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (drawingEdge == null)
            {
                failDetail = "可见边为空";
                return false;
            }

            try
            {
                var selMgr = (SelectionMgr)swModel.SelectionManager;
                var selData = selMgr.CreateSelectData();
                selData.View = view;
                ((Entity)drawingEdge).Select4(append, selData);
                return true;
            }
            catch (Exception ex)
            {
                failDetail = "Select4可见边异常: " + ex.Message;
                return false;
            }
        }
        static bool TrySelectEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            Edge modelEdge,
            bool append,
            out string failDetail,
            double[]? bendAxis = null)
        {
            failDetail = "";
            if (modelEdge == null || hostFace == null)
            {
                failDetail = "棱或面为空";
                return false;
            }

            if (!EdgeIsAdjacentToFace(modelEdge, hostFace))
            {
                failDetail = "棱不属于指定面";
                return false;
            }

            if (bendAxis != null && IsEdgeParallelToBendAxis(modelEdge, bendAxis))
                return TrySelectNonParallelEdgeOnFaceForDimension(
                    swApp, swModel, view, hostFace, bendAxis, append, out failDetail);

            var vis = FindVisibleEdge(swApp, view, modelEdge);
            if (vis != null)
                return TrySelectDrawingEdgeInView(swModel, view, vis, append, out failDetail);

            if (IsEdgeEdgeOnInDrawingView(swApp, view, modelEdge) &&
                TrySelectEdgeOnAnchorByRay(swModel, swApp, view, modelEdge, hostFace, append, out failDetail))
                return true;

            if (!TryGetEdgeMidpointModel(modelEdge, out var mid) || mid == null)
            {
                failDetail = "棱中点无效";
                return false;
            }

            return TrySelectModelPointOnFaceByRay(swModel, swApp, view, mid, hostFace, append, out failDetail);
        }
        static bool TrySelectNonParallelEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            double[] bendAxis,
            bool append,
            out string failDetail,
            double[]? preferNearModel = null)
        {
            failDetail = "";
            var alts = new List<(Edge e, bool vis, bool edgeOn, double len)>();
            foreach (Edge e2 in (object[])hostFace.GetEdges())
            {
                if (e2 == null || IsEdgeParallelToBendAxis(e2, bendAxis))
                    continue;
                if (!EdgeIsAdjacentToFace(e2, hostFace))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(e2, out _, out _, out var len2))
                    continue;
                bool vis = FindVisibleEdge(swApp, view, e2) != null;
                bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e2);
                alts.Add((e2, vis, edgeOn, len2));
            }

            alts.Sort((a, b) =>
            {
                if (a.vis != b.vis) return b.vis.CompareTo(a.vis);
                if (a.edgeOn != b.edgeOn) return a.edgeOn.CompareTo(b.edgeOn);
                if (preferNearModel != null &&
                    TryGetEdgeMidpointModel(a.e, out var ma) && ma != null &&
                    TryGetEdgeMidpointModel(b.e, out var mb) && mb != null)
                {
                    double da = Distance3D(preferNearModel, ma);
                    double db = Distance3D(preferNearModel, mb);
                    int nearCmp = da.CompareTo(db);
                    if (nearCmp != 0)
                        return nearCmp;
                }

                return b.len.CompareTo(a.len);
            });

            foreach (var (e2, vis, _, _) in alts)
            {
                if (vis)
                {
                    var drawingEdge = FindVisibleEdge(swApp, view, e2);
                    if (drawingEdge != null &&
                        TrySelectDrawingEdgeInView(swModel, view, drawingEdge, append, out failDetail))
                        return true;
                }

                if (TrySelectEdgeOnAnchorByRay(swModel, swApp, view, e2, hostFace, append, out failDetail))
                    return true;
            }

            failDetail = "面上无与折弯轴不平行的可用棱";
            return false;
        }
        static bool TrySelectEdgeOnAnchorByRay(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            Edge modelEdge,
            Face hostFace,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            if (!TryGetEdgeMidpointModel(modelEdge, out var mid) || mid == null)
            {
                failDetail = "棱中点无效";
                return false;
            }

            if (TrySelectModelPointOnFaceByRay(drawingDoc, swApp, view, mid, hostFace, append, out failDetail))
                return true;

            failDetail = failDetail.Length > 0 ? failDetail : "棱中点SelectByRay失败";
            return false;
        }
        static bool TrySelectModelPointOnFaceByRay(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            Face hostFace,
            bool append,
            out string failDetail)
        {
            double[] pick = model3;
            if (TrySnapModelPointOntoFacePlane(hostFace, model3, out var onPlane) && onPlane != null)
                pick = onPlane;

            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, pick, append, out failDetail, debugContext: "面点"))
                return true;

            if (!TryGetPlaneUnitNormal(hostFace, out var nx, out var ny, out var nz))
                return false;

            double bias = BendDimFaceRayNormalBiasM;
            double[] pos = {
                pick[0] + nx * bias,
                pick[1] + ny * bias,
                pick[2] + nz * bias };
            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, pos, append, out failDetail,
                    logFailures: false, debugContext: "面点·法向+"))
                return true;

            double[] neg = {
                pick[0] - nx * bias,
                pick[1] - ny * bias,
                pick[2] - nz * bias };
            if (TrySelectModelPointByRayInDrawing(
                    drawingDoc, swApp, view, neg, append, out failDetail, debugContext: "面点·法向-"))
                return true;

            double bias2 = bias * 3.0;
            double[] pos2 = { pick[0] + nx * bias2, pick[1] + ny * bias2, pick[2] + nz * bias2 };
            return TrySelectModelPointByRayInDrawing(
                drawingDoc, swApp, view, pos2, append, out failDetail, debugContext: "面点·法向++");
        }

        static bool IsOuterCylinderFirstLevelFace(BendNode node, Face face)
        {
            if (face == null || node.OuterFirstLevelFaces == null) return false;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }

        static bool IsOuterCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.OuterCylinderFace != null &&
            node.InnerCylinderFace != node.OuterCylinderFace &&
            FacesIntersect(firstLevelFace, node.OuterCylinderFace);

        static bool IsGraphConnectedFirstLevelFace(int nodeIndex, Face face, List<BendEdge>? graphEdges)
        {
            if (face == null || graphEdges == null)
                return false;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null &&
                    (IsSameFace(ge.ConnectedFirstFaceA, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceA, face)))
                    return true;
                if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null &&
                    (IsSameFace(ge.ConnectedFirstFaceB, face) ||
                     FacesAreGeometricallySamePlane(ge.ConnectedFirstFaceB, face)))
                    return true;
            }

            return false;
        }

        static void ResolveCrossBendStepMinDistM(ModelDoc2 partModel)
        {
            double thickMm = get_thickness.run(partModel);
            if (thickMm > 0.5)
            {
                _crossBendTargetThicknessM = thickMm / 1000.0;
                _crossBendStepMinDistM = Math.Max(0.0008, _crossBendTargetThicknessM * 0.75);
            }
            else
            {
                _crossBendTargetThicknessM = 0.0018;
                _crossBendStepMinDistM = CrossBendStepMinDistMDefault;
            }

            Console.WriteLine(
                $"[benddim] 一级—三级面台阶面距下限 {_crossBendStepMinDistM * 1000:F2} mm（无上限；面距优先 {FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm 台阶带，常见 ~20 mm）"
                + (thickMm > 0.5 ? $" · 板厚 {thickMm:F2} mm" : "（未读到板厚，用默认下限）"));
        }
        static bool IsSameFirstLevelFace(Face a, Face b)
        {
            if (a == null || b == null)
                return false;
            if (IsSameFace(a, b))
                return true;

            double aa = a.GetArea();
            double bb = b.GetArea();
            double tol = Math.Max(aa, bb) * 1e-5;
            return Math.Abs(aa - bb) <= tol;
        }
        static bool IsCrossArcOppositeSecondarySource(Face outerFirst, Face sourceFirst) =>
            sourceFirst != null && !IsSameFirstLevelFace(outerFirst, sourceFirst);
        static bool IsBridgeArcOnOuterCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.OuterCylinderFace == null)
                return false;
            if (IsSameFace(bridgeArcFace, node.OuterCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.OuterCylinderFace);
        }
        static bool IsBridgeArcOnInnerCylinder(BendNode node, Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || node.InnerCylinderFace == null ||
                node.InnerCylinderFace == node.OuterCylinderFace)
                return false;
            if (IsSameFace(bridgeArcFace, node.InnerCylinderFace))
                return true;
            return CylinderFacesMatch(bridgeArcFace, node.InnerCylinderFace);
        }

        static bool CylinderFacesMatch(Face a, Face b)
        {
            if (!TryGetCylinderData(a, out _, out var axA, out var rA) ||
                !TryGetCylinderData(b, out _, out var axB, out var rB))
                return false;
            if (!IsParallel(axA, axB))
                return false;
            double tol = Math.Max(rA, rB) * 0.08;
            return Math.Abs(rA - rB) <= tol;
        }
        static Face? ResolveCrossArcTertiaryFace(
            BendNode node,
            Face outerFirstFace,
            Face sourceFirstFace,
            Face propagatedPlane,
            Face? bridgeArcFace)
        {
            if (bridgeArcFace == null || !IsBridgeArcOnInnerCylinder(node, bridgeArcFace))
                return propagatedPlane;

            Face? best = null;
            double bestDistMm = double.MaxValue;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (!IsOuterCylinderFirstLevelFace(node, f))
                    continue;
                if (IsSameFirstLevelFace(f, outerFirstFace))
                    continue;
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, f, ParallelPlaneToleranceDeg))
                    continue;
                if (!IsCrossArcOppositeSecondarySource(outerFirstFace, f))
                    continue;

                double dMm = FaceToFaceDistance(outerFirstFace, f, node.Axis, innerFirstToSecond: true) * 1000;
                if (dMm < bestDistMm)
                {
                    bestDistMm = dMm;
                    best = f;
                }
            }

            return best;
        }
        static void GetParallelPlaneDistanceBreakdownM(
            Face faceA,
            Face faceB,
            double[]? axis,
            out double dPerp,
            out double dAlongBend,
            out double dInPlane,
            out double dMinVtx,
            out double dPicked,
            out bool parallel,
            out double planeAcuteDeg)
        {
            dPerp = double.NaN;
            dAlongBend = 0;
            dInPlane = 0;
            dMinVtx = 0;
            dPicked = 0;
            parallel = false;
            planeAcuteDeg = double.NaN;

            if (faceA == null || faceB == null)
                return;

            if (!TryGetPlaneUnitNormal(faceA, out var nAx, out var nAy, out var nAz) ||
                !TryGetPlaneUnitNormal(faceB, out var nBx, out var nBy, out var nBz))
                return;

            planeAcuteDeg = AcuteAngleBetweenPlanesDegrees(new[] { nAx, nAy, nAz }, new[] { nBx, nBy, nBz });
            parallel = planeAcuteDeg <= ParallelPlaneToleranceDeg;

            if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                dPerp = dBtoA;
            if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

            if (parallel)
            {
                dAlongBend = TryParallelPlaneInPlaneSeparationM(faceA, faceB, axis);
                dInPlane = MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB);
                dMinVtx = MinVertexSeparationBetweenFacesM(faceA, faceB);
            }

            dPicked = PickParallelPlaneFaceDistanceM(dPerp, dAlongBend, dInPlane, dMinVtx, parallel);
        }
        static double ComputeCrossArcOuterToSecondaryDistanceM(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis)
        {
            _ = sourceFirst;
            GetParallelPlaneDistanceBreakdownM(
                outerFirst, secFace, axis,
                out var dPerp, out var dAlongBend, out var dInPlane, out var dMinVtx, out var dPicked, out _, out _);

            return SelectCrossArcStepDistanceM(
                dPerp, dPicked, dAlongBend, dInPlane, dMinVtx);
        }

        static bool IsStepBandDistanceM(double dM) =>
            dM >= FaceDistStepPerpMinM && dM <= FaceDistStepPerpMaxM;

        static bool IsInterNodeSpanPreferDistanceM(double dM) =>
            dM >= InterNodeSpanPreferMinM && dM <= InterNodeSpanPreferMaxM;

        /// <summary>台阶带内优先 ~20 mm；并列时勿仅凭外法向距（易偏短，如 18 mm 而沿折弯/棱中点 ~20 mm）。</summary>
        static double SelectPreferredNominalStepDistanceM(
            IEnumerable<double> candidates,
            double dPerpStrict,
            double nominalStepM = 0.02)
        {
            var band = candidates.Where(v => !double.IsNaN(v) && v > 1e-9).ToList();
            if (band.Count == 0)
                return double.NaN;

            double bestDelta = band.Min(v => Math.Abs(v - nominalStepM));
            var tied = band.Where(v => Math.Abs(Math.Abs(v - nominalStepM) - bestDelta) < 1e-9).ToList();
            if (tied.Count > 1)
            {
                var nonPerp = tied.Where(v => Math.Abs(v - dPerpStrict) > 0.0008).ToList();
                if (nonPerp.Count > 0)
                    return nonPerp.OrderBy(v => Math.Abs(v - nominalStepM)).First();
            }

            return band.OrderBy(v => Math.Abs(v - nominalStepM)).First();
        }

        static double SelectCrossArcStepDistanceM(
            double dPerpStrict,
            double dPicked,
            double dAlongBend,
            double dInPlane,
            double dMinVtx)
        {
            const double nominalStepM = 0.02;
            var vals = new List<double> { dPerpStrict, dPicked, dAlongBend, dInPlane, dMinVtx };
            vals = vals.Where(v => !double.IsNaN(v) && v > 1e-9).ToList();
            if (vals.Count == 0)
                return 0;

            var inStepBand = vals.Where(IsStepBandDistanceM).ToList();
            if (inStepBand.Count > 0)
                return SelectPreferredNominalStepDistanceM(inStepBand, dPerpStrict, nominalStepM);

            // 法向距 &gt;100mm 但沿折弯/面内有台阶间隙（折弯17：dPerp≈245，实际台阶≈20）
            if (dPerpStrict > FaceDistStepPerpMaxM)
            {
                double span = Math.Max(dAlongBend, Math.Max(dInPlane, dMinVtx));
                if (IsStepBandDistanceM(span))
                    return span;
                // 法向开口远大于面内/沿折弯分量：用法向距（跨大面到台阶，勿误选 ~1 mm 板厚方向分量）
                double inPlaneMax = Math.Max(dAlongBend, dInPlane);
                if (dPerpStrict <= 0.20 && inPlaneMax > 1e-9 && inPlaneMax < dPerpStrict * 0.15)
                    return dPerpStrict;
            }

            var moderate = vals.Where(v => v < 0.15).ToList();
            if (moderate.Count > 0)
                return SelectPreferredNominalStepDistanceM(moderate, dPerpStrict, nominalStepM);

            return SelectPreferredNominalStepDistanceM(vals, dPerpStrict, nominalStepM);
        }

        static void LogCrossArcDistanceBreakdown(
            string tag,
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            double chosenDistM)
        {
            if (!BendDimVerboseLog)
                return;

            GetParallelPlaneDistanceBreakdownM(
                outerFirst, secFace, axis,
                out var dPerp, out var dBend, out var dInPl, out var dVtx, out var dPick, out var parallel, out var angDeg);

            Console.WriteLine(
                $"[benddim 三级面距分解·{tag}] 外一级 {FormatOuterFirstFaceAreaMm2(outerFirst)} mm² ↔ 三级面 {FormatOuterFirstFaceAreaMm2(secFace)} mm²"
                + $" · 两面锐角 {angDeg:F2}° · 平行:{parallel}");
            Console.WriteLine(
                $"  ①法向距 dPerp = {dPerp * 1000:F2} mm（FaceToFace innerFirstToSecond=true；旧日志「面距 244.9」即此项）");
            Console.WriteLine(
                $"  ②沿折弯/测量方向间隙 dAlongBend = {dBend * 1000:F2} mm（TryParallelPlaneInPlaneSeparationM）");
            Console.WriteLine(
                $"  ③面内投影最大间隙 dInPlane = {dInPl * 1000:F2} mm（MaxInPlaneProjectionGapBetweenFacesM）");
            Console.WriteLine(
                $"  ④顶点最小 3D 距 dMinVtx = {dVtx * 1000:F2} mm（MinVertexSeparationBetweenFacesM）");
            Console.WriteLine(
                $"  ⑤Pick 合并 dPicked = {dPick * 1000:F2} mm（PickParallelPlaneFaceDistanceM，非 inner 法向）");
            Console.WriteLine(
                $"  → 本次标注采用面距 = {chosenDistM * 1000:F2} mm（优先 5～100 mm 台阶带，常见 ~20 mm）");

            if (sourceFirst != null)
            {
                GetParallelPlaneDistanceBreakdownM(
                    sourceFirst, secFace, axis,
                    out var sp, out var sb, out var si, out var sv, out var sk, out _, out _);
                Console.WriteLine(
                    $"  来源一级 {FormatOuterFirstFaceAreaMm2(sourceFirst)} mm²—二级：法向 {sp * 1000:F2} mm，沿折弯 {sb * 1000:F2} mm，面内 {si * 1000:F2} mm，顶点 {sv * 1000:F2} mm，Pick {sk * 1000:F2} mm");
            }
        }

        static bool TryResolveCrossArcStepDistance(
            Face outerFirst,
            Face secFace,
            Face? sourceFirst,
            double[] axis,
            out double distM,
            out bool parallelOk,
            out bool usedSourceStepDist)
        {
            usedSourceStepDist = false;
            double dPerpOnly = FaceToFaceDistance(outerFirst, secFace, axis, innerFirstToSecond: true);
            distM = ComputeCrossArcOuterToSecondaryDistanceM(outerFirst, secFace, sourceFirst, axis);
            parallelOk = ArePlanesParallelWithinTolerance(outerFirst, secFace, ParallelPlaneToleranceDeg);

            if (Math.Abs(distM - dPerpOnly) > 0.0005)
                usedSourceStepDist = true;

            return true;
        }

        static void CollectCrossArcSecondaryCandidatesOnNode(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref int diagSameSide,
            ref int diagInnerArcSubstitute,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            bool requireOppositeArcSource)
        {
            foreach (var item in secondaryFaces)
            {
                string srcTag = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace)
                    ? $"外一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}"
                    : $"一级{FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)}";
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                {
                    diagInnerArcSubstitute++;
                    continue;
                }

                string tertTag = IsSameFace(tertiaryFace, item.face)
                    ? FormatOuterFirstFaceAreaMm2(item.face)
                    : $"外一级代三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)}(原台阶{FormatOuterFirstFaceAreaMm2(item.face)})";
                TryCollectCrossBendSecondaryCandidate(
                    node, firstFace, tertiaryFace, null, axis,
                    $"{nodeCtx}·{tertTag}·来源{srcTag}",
                    nodeCtx, dimensionedPairs, reasonStats,
                    ref diagScanned, ref diagTooClose, ref diagTooFar, ref diagNotParallel,
                    ref diagNearestParallelDistMm, ref candidates,
                    item.sourceFirstFace, nodeCtx + "·三级台阶面",
                    requireOppositeArcSource, ref diagSameSide, item.bridgeArcFace);
            }
        }

        static void LogCrossArcNoCandidateDiagnostics(
            BendNode node,
            Face firstFace,
            double[] axis,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            string nodeCtx,
            int diagScanned,
            int diagTooClose,
            int diagTooFar,
            int diagNotParallel,
            int diagSameSide,
            int diagInnerArcSubstitute,
            double? diagNearestParallelDistMm)
        {
            string nearPart = diagNearestParallelDistMm.HasValue
                ? $"，平行面距最近≈{diagNearestParallelDistMm.Value:F2} mm（相对板厚 {_crossBendTargetThicknessM * 1000:F2} mm）"
                : "";
            Console.WriteLine(
                $"[benddim 三级面无候选] {nodeCtx} · 外一级 {FormatOuterFirstFaceAreaMm2(firstFace)} mm² · 本折弯三级面扫描 {diagScanned} 个"
                + $" · 同侧来源:{diagSameSide} · 内弧改外一级失败:{diagInnerArcSubstitute}"
                + $" · 面距<{_crossBendStepMinDistM * 1000:F2}mm:{diagTooClose}"
                + $" · 不平行:{diagNotParallel}{nearPart}");
            int n = 0;
            foreach (var item in secondaryFaces)
            {
                if (n >= 12)
                    break;
                var tertiaryFace = ResolveCrossArcTertiaryFace(
                    node, firstFace, item.sourceFirstFace, item.face, item.bridgeArcFace);
                if (tertiaryFace == null)
                    continue;
                if (!((Surface)tertiaryFace.GetSurface()).IsPlane())
                    continue;
                bool par = ArePlanesParallelWithinTolerance(firstFace, tertiaryFace, ParallelPlaneToleranceDeg);
                bool opp = IsCrossArcOppositeSecondarySource(firstFace, item.sourceFirstFace);
                string src = IsOuterCylinderFirstLevelFace(node, item.sourceFirstFace) ? "外" : "内";
                string arc = item.bridgeArcFace == null
                    ? "无圆弧"
                    : (IsBridgeArcOnInnerCylinder(node, item.bridgeArcFace) ? "内圆柱" : "外圆柱");
                GetParallelPlaneDistanceBreakdownM(
                    firstFace, tertiaryFace, axis,
                    out var dp, out var db, out var di, out var dv, out var dk, out _, out var ang);
                double dStepMm = ComputeCrossArcOuterToSecondaryDistanceM(
                    firstFace, tertiaryFace, item.sourceFirstFace, axis) * 1000;
                Console.WriteLine(
                    $"  [三级面诊断] 三级{FormatOuterFirstFaceAreaMm2(tertiaryFace)} mm² · 传播面{FormatOuterFirstFaceAreaMm2(item.face)} · 二级弧{arc}"
                    + $" · 来源{src}一级 {FormatOuterFirstFaceAreaMm2(item.sourceFirstFace)} mm²"
                    + $" · 锐角{ang:F1}° · ①法向{dp * 1000:F2} ②沿折弯{db * 1000:F2} ③面内{di * 1000:F2} ④顶点{dv * 1000:F2} ⑤Pick{dk * 1000:F2} →采用{dStepMm:F2}mm · 平行:{par} · 另一侧:{opp}");
                n++;
            }
        }
        static bool IsGraphConnectedOuterFirstFaceOnEdge(int nodeIndex, BendEdge ge, Face firstFace)
        {
            Face? connectedOnThis = ge.NodeA == nodeIndex ? ge.ConnectedFirstFaceA : ge.ConnectedFirstFaceB;
            if (connectedOnThis == null || firstFace == null)
                return false;
            if (IsSameFace(firstFace, connectedOnThis))
                return true;

            double a = firstFace.GetArea();
            double b = connectedOnThis.GetArea();
            double tol = Math.Max(a, b) * 1e-5;
            return Math.Abs(a - b) <= tol;
        }

        static bool IsSharedOuterFirstFaceOnAnyGraphEdge(
            int nodeIndex,
            List<BendEdge> graphEdges,
            Face firstFace,
            out BendEdge? matchedEdge)
        {
            matchedEdge = null;
            foreach (var ge in graphEdges)
            {
                if (ge.NodeA != nodeIndex && ge.NodeB != nodeIndex)
                    continue;
                if (!IsGraphConnectedOuterFirstFaceOnEdge(nodeIndex, ge, firstFace))
                    continue;
                matchedEdge = ge;
                return true;
            }

            return false;
        }
        static bool TryCollectCrossBendSecondaryCandidate(
            BendNode node,
            Face firstFace,
            Face secFace,
            Face? connectedOnNeighbor,
            double[] axis,
            string candTag,
            string nodeCtx,
            HashSet<string> dimensionedPairs,
            Dictionary<string, int> reasonStats,
            ref int diagScanned,
            ref int diagTooClose,
            ref int diagTooFar,
            ref int diagNotParallel,
            ref double? diagNearestParallelDistMm,
            ref List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates,
            Face sourceFirstFace,
            string neighborCtx,
            bool requireOppositeArcSource,
            ref int diagSameSide,
            Face? bridgeArcFace)
        {
            if (secFace == null || firstFace == null)
                return false;
            if (IsSameFace(secFace, firstFace))
                return false;
            if (connectedOnNeighbor != null && IsSameFace(secFace, connectedOnNeighbor))
                return false;
            if (FacesIntersect(firstFace, secFace))
                return false;
            if (!((Surface)secFace.GetSurface()).IsPlane())
                return false;

            diagScanned++;

            if (requireOppositeArcSource && !IsCrossArcOppositeSecondarySource(firstFace, sourceFirstFace))
            {
                diagSameSide++;
                return false;
            }

            var pairKey = GetFacePairKey(firstFace, secFace, CrossArcFirstSecondaryLevel);
            if (dimensionedPairs.Contains(pairKey))
            {
                Console.WriteLine(
                    $"跳过已标注组合（跨折弯）：本节点一级 {firstFace.GetArea() * 1000000:F2} mm^2 ↔ {candTag} 二级 {secFace.GetArea() * 1000000:F2} mm^2");
                AddReason(reasonStats, "跨折弯_跳过已标注组合", nodeCtx);
                return false;
            }

            TryResolveCrossArcStepDistance(
                firstFace, secFace, sourceFirstFace, axis, out var dist, out var parallel, out var usedSourceStepDist);
            if (parallel)
            {
                double dMm = dist * 1000;
                if (diagNearestParallelDistMm == null || Math.Abs(dMm - 20) < Math.Abs(diagNearestParallelDistMm.Value - 20))
                    diagNearestParallelDistMm = dMm;
            }

            if (dist < _crossBendStepMinDistM)
            {
                diagTooClose++;
                return false;
            }

            if (!parallel)
            {
                diagNotParallel++;
                return false;
            }

            foreach (var existing in candidates)
            {
                if (IsSameFace(existing.secFace, secFace))
                    return false;
            }

            LogCrossArcDistanceBreakdown(
                $"{nodeCtx}·二级{FormatOuterFirstFaceAreaMm2(secFace)}", firstFace, secFace, sourceFirstFace, axis, dist);

            candidates.Add((secFace, CrossArcFirstSecondaryLevel, pairKey, dist, sourceFirstFace, neighborCtx));
            return true;
        }
        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterCrossArcSecondariesByStepBand(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            const double nominalStepM = 0.02;
            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < _crossBendStepMinDistM)
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return candidates.OrderBy(c => Math.Abs(c.dist - nominalStepM)).ToList();

            var inStepBand = parallel
                .Where(c => c.dist >= FaceDistStepPerpMinM && c.dist <= FaceDistStepPerpMaxM)
                .ToList();
            var pool = inStepBand.Count > 0 ? inStepBand : parallel.Where(c => c.dist < 0.15).ToList();
            if (pool.Count == 0)
                pool = parallel;

            var kept = pool
                .OrderBy(c => Math.Abs(c.dist - nominalStepM))
                .ThenByDescending(c => IsTypicalCrossArcStepSecondaryArea(c.secFace))
                .ThenByDescending(c => GetFaceAreaMm2(c.secFace))
                .ToList();
            int dropped = candidates.Count - kept.Count;
            if (dropped > 0 || inStepBand.Count > 0)
            {
                var best = kept[0];
                Console.WriteLine(
                    $"  [一级—三级面] 外一级面保留台阶带候选 {kept.Count} 组（{FaceDistStepPerpMinM * 1000:F0}～{FaceDistStepPerpMaxM * 1000:F0} mm，首选 {best.dist * 1000:F2} mm，剔除 {dropped} 组）");
            }

            return kept;
        }

        static int CompareCrossArcByStepDistance(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
        {
            const double nominalStepM = 0.02;
            bool aIn = a.dist >= FaceDistStepPerpMinM && a.dist <= FaceDistStepPerpMaxM;
            bool bIn = b.dist >= FaceDistStepPerpMinM && b.dist <= FaceDistStepPerpMaxM;
            if (aIn != bIn)
                return bIn.CompareTo(aIn);
            bool aTyp = IsTypicalCrossArcStepSecondaryArea(a.secFace);
            bool bTyp = IsTypicalCrossArcStepSecondaryArea(b.secFace);
            if (aTyp != bTyp)
                return bTyp.CompareTo(aTyp);
            int byStep = Math.Abs(a.dist - nominalStepM).CompareTo(Math.Abs(b.dist - nominalStepM));
            if (byStep != 0)
                return byStep;
            return GetFaceAreaMm2(b.secFace).CompareTo(GetFaceAreaMm2(a.secFace));
        }

        static void SortCrossArcTertiaryCandidates(
            List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            candidates.Sort((a, b) =>
            {
                bool aOcc = IsMeasureValueBucketOccupied(a.dist);
                bool bOcc = IsMeasureValueBucketOccupied(b.dist);
                if (aOcc != bOcc)
                    return aOcc.CompareTo(bOcc);
                return CompareCrossArcByStepDistance(a, b);
            });
        }
        static double FaceToFaceDistance(Face faceA, Face faceB, double[]? bendAxis = null, bool innerFirstToSecond = false)
        {
            bool aPlane = ((Surface)faceA.GetSurface()).IsPlane();
            bool bPlane = ((Surface)faceB.GetSurface()).IsPlane();

            if (aPlane && bPlane)
            {
                double dPerp = double.NaN;
                if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                    TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                    dPerp = dBtoA;
                if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                    TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                    dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

                bool parallel = ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg);

                // 节点内外一级—二级：标注面距 = 两平行面法向间距（台阶），不用板长 536/568
                if (innerFirstToSecond && parallel && !double.IsNaN(dPerp))
                    return dPerp;

                double dIn = TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis);
                double dInPlane = parallel && dPerp < CoplanarPlanePerpTolM
                    ? MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB)
                    : 0;
                double dMinVtx = parallel && dPerp < CoplanarPlanePerpTolM
                    ? MinVertexSeparationBetweenFacesM(faceA, faceB)
                    : 0;

                return PickParallelPlaneFaceDistanceM(dPerp, dIn, dInPlane, dMinVtx, parallel);
            }

            var ra = GetFaceRepresentativePoint(faceA);
            var rb = GetFaceRepresentativePoint(faceB);
            if (ra == null || rb == null) return 0;
            return Distance3D(ra, rb);
        }
        static void CollectStepBandFaceDistanceComponents(
            double dPerp,
            double dAlong,
            double dInPlane,
            double dMinVtx,
            List<double> dest)
        {
            if (IsStepBandDistanceM(dPerp)) dest.Add(dPerp);
            if (IsStepBandDistanceM(dAlong)) dest.Add(dAlong);
            if (IsStepBandDistanceM(dInPlane)) dest.Add(dInPlane);
            if (IsStepBandDistanceM(dMinVtx)) dest.Add(dMinVtx);
        }
        static double SelectPreferredInterNodeStepDistanceM(
            double dPerp,
            double dAlong,
            double dInPlane,
            double dMinVtx,
            double dPicked)
        {
            const double nominalStepM = 0.02;

            static void AddSpan(double d, List<double> dest)
            {
                if (IsInterNodeSpanPreferDistanceM(d) || IsStepBandDistanceM(d))
                    dest.Add(d);
            }

            if (!double.IsNaN(dPerp) && dPerp < InterNodeSmallPerpMaxM)
            {
                // 法向 ~10 mm、顶点跨距 ~161 mm：标板长向跨距，勿用法向 10 mm
                if (dMinVtx >= InterNodeLargeVtxSpanMinM &&
                    dMinVtx <= InterNodeLargeVtxSpanMaxM &&
                    dMinVtx > dPerp + 0.005)
                    return dMinVtx;

                var span = new List<double>();
                AddSpan(dAlong, span);
                AddSpan(dInPlane, span);
                AddSpan(dMinVtx, span);
                AddSpan(dPicked, span);
                if (span.Count > 0)
                    return span.OrderBy(d => Math.Abs(d - nominalStepM)).First();
            }

            var inBand = new List<double>();
            CollectStepBandFaceDistanceComponents(dPerp, dAlong, dInPlane, dMinVtx, inBand);
            if (inBand.Count > 0)
                return inBand.OrderBy(d => Math.Abs(d - nominalStepM)).First();

            var preferSpan = new List<double>();
            AddSpan(dAlong, preferSpan);
            AddSpan(dInPlane, preferSpan);
            AddSpan(dMinVtx, preferSpan);
            if (preferSpan.Count > 0)
                return preferSpan.OrderBy(d => Math.Abs(d - nominalStepM)).First();

            if (!double.IsNaN(dPerp) && dPerp > FaceDistStepPerpMaxM)
            {
                double step = SelectCrossArcStepDistanceM(dPerp, dPicked, dAlong, dInPlane, dMinVtx);
                if (IsStepBandDistanceM(step) || IsInterNodeSpanPreferDistanceM(step))
                    return step;
            }

            return dPicked > 1e-9 ? dPicked : double.NaN;
        }
        static double FaceToFaceDistanceInterNode(Face faceA, Face faceB, double[]? bendAxis)
        {
            GetParallelPlaneDistanceBreakdownM(
                faceA, faceB, bendAxis,
                out var dPerp, out var dAlong, out var dInPlane, out var dMinVtx, out var dPicked, out var parallel, out _);

            if (!parallel)
                return FaceToFaceDistance(faceA, faceB, bendAxis);

            double chosen = SelectPreferredInterNodeStepDistanceM(dPerp, dAlong, dInPlane, dMinVtx, dPicked);
            if (!double.IsNaN(chosen) && chosen > 1e-9)
                return chosen;

            return FaceToFaceDistance(faceA, faceB, bendAxis);
        }
        static List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>
            FilterInnerSecondaryCandidatesToNearestParallelStep(
                Face outerFirstFace,
                List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)> candidates)
        {
            if (candidates.Count <= 1)
                return candidates;

            var parallel = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();
            foreach (var c in candidates)
            {
                if (!ArePlanesParallelWithinTolerance(outerFirstFace, c.secFace, ParallelPlaneToleranceDeg))
                    continue;
                if (c.dist < _crossBendStepMinDistM)
                    continue;
                parallel.Add(c);
            }

            if (parallel.Count == 0)
                return new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx)>();

            double minDist = parallel.Min(c => c.dist);
            double maxKeep = minDist + InnerSecondaryNearestStepSlackM;
            var kept = parallel.Where(c => c.dist <= maxKeep).ToList();
            if (kept.Count == 0)
                kept.Add(parallel.OrderBy(c => c.dist).First());

            int dropped = candidates.Count - kept.Count;
            if (dropped > 0)
            {
                Console.WriteLine(
                    $"  [跨折弯一级—二级] 外一级面仅保留最近平行台阶 {kept.Count} 组（最小面距 {minDist * 1000:F1} mm，容差 {InnerSecondaryNearestStepSlackM * 1000:F1} mm，剔除远距 {dropped} 组）");
            }

            return kept;
        }
        static int CompareCrossBendDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace, string neighborCtx) b)
            => a.dist.CompareTo(b.dist);
        static int CompareNodeDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) b)
        {
            bool aFf = a.level == "一级面间";
            bool bFf = b.level == "一级面间";
            if (aFf != bFf)
                return aFf ? 1 : -1;
            // 节点内一级—二级：近距（台阶 20～40）优先，避免先试 245/568 的错误远距配对
            if (!aFf)
                return a.dist.CompareTo(b.dist);
            return a.dist.CompareTo(b.dist);
        }
        static bool IsInnerCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.InnerCylinderFace != null && FacesIntersect(firstLevelFace, node.InnerCylinderFace);

        static bool IsFaceAmongOuterFirstLevels(IReadOnlyList<Face> outerFirstLevelFaces, Face face)
        {
            if (face == null || outerFirstLevelFaces == null)
                return false;
            foreach (var f in outerFirstLevelFaces)
            {
                if (IsSameFace(f, face) || FacesAreGeometricallySamePlane(f, face))
                    return true;
            }

            return false;
        }
        static List<Face> BuildInnerArcFirstLevelFaceList(
            List<Face> allFirstLevelFaces,
            List<Face> outerFirstLevelFaces,
            List<Face> innerSourcedFirstLevelFaces)
        {
            var list = new List<Face>();
            void TryAdd(Face? f, bool skipOuterListCheck = false)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    return;
                if (!skipOuterListCheck && IsFaceAmongOuterFirstLevels(outerFirstLevelFaces, f))
                    return;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    return;
                list.Add(f);
            }

            var planes = allFirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList() ?? new List<Face>();

            // 阈值用外一级 Max（外列表若含 1996+2823，Min 会把 2823 也选进来）
            if (outerFirstLevelFaces.Count > 0 && planes.Count >= 2)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: true);
                }

                if (list.Count >= 2)
                    return list;
                list.Clear();
            }

            // 边线折弯：四个一级面两档面积（1996×2、2823×2）→ 取最小档且不少于 2 面
            if (planes.Count >= 2)
            {
                foreach (var g in planes
                             .GroupBy(f => Math.Round(f.GetArea() * 1000000, 0))
                             .OrderBy(x => x.Key))
                {
                    var faces = g.ToList();
                    if (faces.Count < 2)
                        continue;
                    list.Clear();
                    foreach (var f in faces)
                        TryAdd(f, skipOuterListCheck: true);
                    if (list.Count >= 2)
                        return list;
                }
                list.Clear();
            }

            foreach (var f in innerSourcedFirstLevelFaces)
                TryAdd(f);

            if (list.Count < 2 && outerFirstLevelFaces.Count > 0)
            {
                double outerRefArea = outerFirstLevelFaces.Max(f => f.GetArea());
                double areaCeiling = outerRefArea * 0.95;
                foreach (var f in planes)
                {
                    if (f.GetArea() >= areaCeiling)
                        continue;
                    TryAdd(f, skipOuterListCheck: true);
                }
            }

            return list;
        }
        static bool IsInnerArcFirstLevelFace(
            BendNode node,
            Face firstLevelFace,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            if (node?.InnerFirstLevelFaces == null || firstLevelFace == null)
                return false;

            bool listed = false;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (IsSameFace(f, firstLevelFace) || FacesAreGeometricallySamePlane(f, firstLevelFace))
                {
                    listed = true;
                    break;
                }
            }

            if (!listed)
                return false;
            if (nodeIndex >= 0 && IsGraphConnectedFirstLevelFace(nodeIndex, firstLevelFace, graphEdges))
                return false;
            return true;
        }

        static List<Face> GetInnerArcFirstLevelFaces(
            BendNode node,
            int nodeIndex = -1,
            List<BendEdge>? graphEdges = null)
        {
            var list = new List<Face>();
            if (node?.InnerFirstLevelFaces == null)
                return list;
            foreach (var f in node.InnerFirstLevelFaces)
            {
                if (f == null || !((Surface)f.GetSurface()).IsPlane())
                    continue;
                if (nodeIndex >= 0 && IsGraphConnectedFirstLevelFace(nodeIndex, f, graphEdges))
                    continue;
                if (list.Any(x => IsSameFace(x, f) || FacesAreGeometricallySamePlane(x, f)))
                    continue;
                list.Add(f);
            }

            return list;
        }
        static double FaceToFaceDistanceForInnerInnerPair(Face faceA, Face faceB, double[]? bendAxis)
        {
            if (faceA == null || faceB == null)
                return 0;

            if (ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                return FaceToFaceDistance(faceA, faceB, bendAxis);

            double dMinVtx = MinVertexSeparationBetweenFacesM(faceA, faceB);
            double dInPlane = MaxInPlaneProjectionGapBetweenFacesM(faceA, faceB);

            double dPerp = double.NaN;
            if (TryGetFaceInteriorPoint(faceB, out var pb) && pb != null &&
                TryPointToPlaneDistanceM(faceA, pb, out var dBtoA))
                dPerp = dBtoA;
            if (TryGetFaceInteriorPoint(faceA, out var pa) && pa != null &&
                TryPointToPlaneDistanceM(faceB, pa, out var dAtoB))
                dPerp = double.IsNaN(dPerp) ? dAtoB : Math.Min(dPerp, dAtoB);

            double dAlong = TryParallelPlaneInPlaneSeparationM(faceA, faceB, bendAxis);

            // 面内最大投影间隙可达 141mm+，非折弯开口标注距
            const double maxInPlaneOpeningM = 0.12;
            if (dInPlane > maxInPlaneOpeningM)
                dInPlane = 0;
            if (dAlong > maxInPlaneOpeningM)
                dAlong = 0;

            // 非平行（如边线折弯 2823↔1996）：顶点最小距常为共棱噪声(~0.37mm)，开口距取面内/沿折弯/法向较大者
            double alongOpening = Math.Max(dInPlane, dAlong);
            if (!double.IsNaN(dPerp) && dPerp > alongOpening && dPerp <= maxInPlaneOpeningM)
                alongOpening = dPerp;
            if (alongOpening > 0.005)
                return alongOpening;
            if (dMinVtx > 0.005)
                return dMinVtx;

            return FaceToFaceDistance(faceA, faceB, bendAxis);
        }
        static bool TryEstimateInnerInnerEdgeEdgeDistanceM(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> edgesA,
            List<Edge> edgesB,
            out double distM)
        {
            distM = 0;
            var samples = new List<(double sep, double errToEdgeLen)>();

            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                if (!TryGetEdgeLineEndpointsModel(ea, out _, out _, out var lenA))
                    continue;

                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var ma) || ma == null ||
                        !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var mb) || mb == null)
                        continue;
                    if (!TryGetEdgeLineEndpointsModel(eb, out _, out _, out var lenB))
                        continue;

                    double sepMid = Distance3D(ma, mb);
                    double sepEdge = MinVertexSeparationBetweenEdgesM(ea, eb, out _, out _);
                    double sep = sepMid;
                    if (sepEdge > 1e-6 && (sepMid < 1e-6 || sepEdge < sepMid))
                        sep = sepEdge;
                    if (sep < 0.008 || sep > 0.2)
                        continue;

                    double refLen = Math.Min(lenA, lenB);
                    samples.Add((sep, Math.Abs(sep - refLen)));
                }
            }

            if (samples.Count == 0)
                return false;

            var inBand = samples
                .Where(s => s.sep >= 0.02 && s.sep <= 0.08)
                .OrderBy(s => s.errToEdgeLen)
                .ToList();
            if (inBand.Count > 0)
            {
                distM = inBand[0].sep;
                return true;
            }

            distM = samples.OrderBy(s => s.sep).First().sep;
            return true;
        }
        static bool TryResolveInnerInnerFirstLevelPair(
            BendNode node,
            int nodeIndex,
            List<BendEdge>? graphEdges,
            out Face? faceLarge,
            out Face? faceSmall)
        {
            faceLarge = faceSmall = null;
            var planes = node.FirstLevelFaces?
                .Where(f => f != null && ((Surface)f.GetSurface()).IsPlane())
                .ToList();
            if (planes == null || planes.Count < 2)
                return false;

            Face? MatchInPlanes(Face? refFace)
            {
                if (refFace == null)
                    return null;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, refFace) || FacesAreGeometricallySamePlane(f, refFace))
                        return f;
                }

                return null;
            }

            Face? graphConnected = null;
            if (graphEdges != null)
            {
                foreach (var ge in graphEdges)
                {
                    if (ge.NodeA == nodeIndex && ge.ConnectedFirstFaceA != null)
                        graphConnected = ge.ConnectedFirstFaceA;
                    else if (ge.NodeB == nodeIndex && ge.ConnectedFirstFaceB != null)
                        graphConnected = ge.ConnectedFirstFaceB;
                }
            }

            var largeFace = MatchInPlanes(graphConnected);
            if (largeFace != null)
            {
                double largeA = largeFace.GetArea();
                Face? bestSmall = null;
                double bestScore = double.MaxValue;
                foreach (var f in planes)
                {
                    if (IsSameFace(f, largeFace) || FacesAreGeometricallySamePlane(f, largeFace))
                        continue;
                    if (f.GetArea() >= largeA * 0.92)
                        continue;

                    double d = FaceToFaceDistanceForInnerInnerPair(largeFace, f, node.Axis);
                    bool adjacent = FacesIntersect(largeFace, f);
                    double score = adjacent ? d : d + 0.5;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestSmall = f;
                    }
                }

                if (bestSmall != null)
                {
                    faceLarge = largeFace;
                    faceSmall = bestSmall;
                    return true;
                }
            }

            var byArea = planes.OrderBy(f => f.GetArea()).ToList();
            faceSmall = byArea[0];
            faceLarge = byArea[byArea.Count - 1];
            if (FacesAreGeometricallySamePlane(faceLarge, faceSmall))
            {
                if (byArea.Count < 2)
                    return false;
                faceLarge = byArea[byArea.Count - 1];
                faceSmall = byArea[byArea.Count - 2];
            }

            return faceLarge != null && faceSmall != null &&
                   !FacesAreGeometricallySamePlane(faceLarge, faceSmall);
        }

        static double GetInnerInnerPairMaxRepresentativeDistM(BendNode node)
        {
            double maxRepDist = InnerInnerPairDistFloorM;
            if (node.InnerCylinderFace != null &&
                TryGetCylinderData(node.InnerCylinderFace, out _, out _, out var innerRad) &&
                innerRad > 1e-9)
                maxRepDist = Math.Max(InnerInnerPairDistFloorM, innerRad * InnerInnerPairDistPerInnerRadius);
            return maxRepDist;
        }
        static bool ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
            BendNode node,
            Face currentOuterFirst,
            Face currentCandSourceInner,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace, Face? bridgeArcFace)> secondaryFaces,
            HashSet<string> dimensionedPairs)
        {
            if (node.InnerCylinderFace == null) return false;
            if (IsInnerCylinderAdjacentFirstLevel(node, currentOuterFirst)) return false;

            foreach (var fo in firstLevelFaces)
            {
                if (ReferenceEquals(fo, currentOuterFirst)) continue;
                if (IsInnerCylinderAdjacentFirstLevel(node, fo)) continue;

                foreach (var item in secondaryFaces)
                {
                    if (ReferenceEquals(item.sourceFirstFace, fo)) continue;

                    var pk = GetFacePairKey(fo, item.face, item.level);
                    if (!dimensionedPairs.Contains(pk)) continue;

                    var arcK = GetFacePairKey(node.InnerCylinderFace, item.face, InnerArcPointSecondaryDedupeLevel);
                    if (dimensionedPairs.Contains(arcK)) continue;

                    if (!ReferenceEquals(item.sourceFirstFace, currentCandSourceInner))
                        return true;
                }
            }

            return false;
        }

        static double[]? GetFaceRepresentativePoint(Face face)
        {
            if (TryGetFaceInteriorPoint(face, out var interior) && interior != null)
                return interior;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var v = (Vertex)e.GetStartVertex();
                if (v == null) continue;
                var pt = (double[])v.GetPoint();
                if (pt != null && pt.Length >= 3) return new[] { pt[0], pt[1], pt[2] };
            }

            return null;
        }

        static double Distance3D(double[] a, double[] b)
        {
            var dx = a[0] - b[0];
            var dy = a[1] - b[1];
            var dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        static bool TryResolvePlaneSecondaryFaceThroughCylinder(
            Face sourceFirstFace,
            Face? adjacentFace,
            double[] axis,
            out Face? resolvedPlane,
            out Face? bridgeArcFace,
            HashSet<Face>? visited = null)
        {
            resolvedPlane = null;
            bridgeArcFace = null;
            if (adjacentFace == null || adjacentFace == sourceFirstFace)
                return false;

            visited ??= new HashSet<Face>(new ReferenceEqualityComparer<Face>());
            if (!visited.Add(adjacentFace))
                return false;

            Surface surf;
            try
            {
                surf = (Surface)adjacentFace.GetSurface();
            }
            catch
            {
                return false;
            }

            if (surf.IsPlane())
            {
                resolvedPlane = adjacentFace;
                return true;
            }

            if (!surf.IsCylinder())
                return false;

            foreach (Edge e in (object[])adjacentFace.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine())
                    continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                if (!IsParallel(edgeDir, axis))
                    continue;

                foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                {
                    if (f == null || f == adjacentFace)
                        continue;
                    if (TryResolvePlaneSecondaryFaceThroughCylinder(
                            sourceFirstFace, f, axis, out var plane, out var bridge, visited))
                    {
                        resolvedPlane = plane;
                        bridgeArcFace = bridge ?? adjacentFace;
                        return true;
                    }
                }
            }

            return false;
        }

        static Face? ResolvePlaneSecondaryFaceThroughCylinder(
            Face sourceFirstFace,
            Face? adjacentFace,
            double[] axis,
            HashSet<Face>? visited = null) =>
            TryResolvePlaneSecondaryFaceThroughCylinder(
                sourceFirstFace, adjacentFace, axis, out var plane, out _, visited)
                ? plane
                : null;

        static int CollectFirstLevelFacesFromCylinder(Face cylFace, double[] axis, List<Face> firstLevelFaces, List<Face>? sourceFacesCollector = null)
        {
            int parallelCount = 0;
            foreach (Edge e in (object[])cylFace.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                if (!IsParallel(edgeDir, axis)) continue;

                parallelCount++;
                foreach (Face f in (object[])e.GetTwoAdjacentFaces())
                {
                    if (f == cylFace) continue;
                    if (!firstLevelFaces.Contains(f))
                        firstLevelFaces.Add(f);

                    if (sourceFacesCollector != null && !sourceFacesCollector.Contains(f))
                        sourceFacesCollector.Add(f);
                }
            }
            return parallelCount;
        }

        static bool IsParallel(double[] a, double[] b)
        {
            double dot = Math.Abs(a[0] * b[0] + a[1] * b[1] + a[2] * b[2]);
            double ma = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            double mb = Math.Sqrt(b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
            return Math.Abs(dot - ma * mb) < 0.001;
        }
        static bool IsEdgeParallelToBendAxis(Edge? edge, double[]? axis)
        {
            if (edge == null || axis == null)
                return false;
            var c = (Curve)edge.GetCurve();
            if (c == null || !c.IsLine())
                return false;
            var lineParams = (double[])c.LineParams;
            var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
            return IsParallel(edgeDir, axis);
        }

        static List<Edge> FilterEdgesNotParallelToBendAxis(IEnumerable<Edge> edges, double[]? axis)
        {
            if (axis == null)
                return edges.Where(e => e != null).ToList();
            return edges.Where(e => e != null && !IsEdgeParallelToBendAxis(e, axis)).ToList();
        }
        static bool IsBendAxisNormalToDrawingViewPlane(double[] bendAxis, double[] modelToViewArrayData)
        {
            if (bendAxis == null || modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;
            var planeN = new[] { modelToViewArrayData[6], modelToViewArrayData[7], modelToViewArrayData[8] };
            if (NormalizeVector3(planeN) == null)
                return false;
            return IsParallel(bendAxis, planeN);
        }

        static bool TryGetDrawingViewPlaneUnitNormal(double[]? modelToViewArrayData, out double[]? unitNormal)
        {
            unitNormal = null;
            if (modelToViewArrayData == null || modelToViewArrayData.Length < 9)
                return false;
            unitNormal = NormalizeVector3(new[]
            {
                modelToViewArrayData[6],
                modelToViewArrayData[7],
                modelToViewArrayData[8]
            });
            return unitNormal != null;
        }

        static double EdgeDirectionAbsCosViewNormal(double[] edgeDir, double[]? viewPlaneUnitNormal)
        {
            if (viewPlaneUnitNormal == null) return 0.5;
            var u = NormalizeVector3(edgeDir);
            if (u == null) return 1.0;
            return Math.Abs(u[0] * viewPlaneUnitNormal[0] + u[1] * viewPlaneUnitNormal[1] + u[2] * viewPlaneUnitNormal[2]);
        }

        static double[]? TryGetViewPlaneNormal(double[]? xformData)
        {
            TryGetDrawingViewPlaneUnitNormal(xformData, out var n);
            return n;
        }

        static double[]? NormalizeVector3(double[] v)
        {
            double m = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (m < 1e-12) return null;
            return new[] { v[0] / m, v[1] / m, v[2] / m };
        }
        static List<Edge> GetEdgesForInnerInnerDimension(
            Face face,
            double[] axis,
            string faceLevel,
            ISldWorks swApp = null,
            View view = null)
        {
            var candidates = new List<(Edge edge, double len, double absCos, bool visible)>();
            var axisU = NormalizeVector3(axis);
            if (axisU == null)
                return GetEdgesForDimension(face, axis, faceLevel, false, swApp, view);

            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;
                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                var edgeU = NormalizeVector3(edgeDir);
                if (edgeU == null) continue;

                double absCos = Math.Abs(edgeU[0] * axisU[0] + edgeU[1] * axisU[1] + edgeU[2] * axisU[2]);
                if (absCos > InnerInnerEdgeMaxAbsCosAxis)
                    continue;

                c.GetEndParams(out var t0, out var t1, out _, out _);
                double len = Math.Abs(t1 - t0);
                if (len < InnerInnerMinEdgeLengthM)
                    continue;
                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                candidates.Add((e, len, absCos, vis));
            }

            if (rankByVisibility)
            {
                candidates.Sort((a, b) =>
                {
                    if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }
            else
            {
                candidates.Sort((a, b) =>
                {
                    int c = a.absCos.CompareTo(b.absCos);
                    return c != 0 ? c : b.len.CompareTo(a.len);
                });
            }

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            foreach (var item in candidates)
                Console.WriteLine($"  {label}候选标注边(内一级面间·与轴非平行优先)，长度: {item.len * 1000:F2} mm");

            if (candidates.Count == 0)
            {
                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (!c.IsLine()) continue;
                    c.GetEndParams(out var t0, out var t1, out _, out _);
                    double len = Math.Abs(t1 - t0);
                    if (len < InnerInnerMinEdgeLengthM)
                        continue;
                    bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                    candidates.Add((e, len, 1.0, vis));
                }

                if (candidates.Count > 0)
                {
                    candidates.Sort((a, b) =>
                    {
                        if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                        return b.len.CompareTo(a.len);
                    });
                    Console.WriteLine($"  {label}与轴平行棱回退，共 {candidates.Count} 条");
                }
            }

            if (candidates.Count == 0)
                Console.WriteLine($"  {label}未找到与折弯轴线足够偏离的直边");

            return candidates.Select(x => x.edge).ToList();
        }

        static double PointToAxisDistance(double[] point, double[] axisCenter, double[] axisDir)
        {
            // 计算点到轴线的距离
            // 向量从轴线中心指向点
            double[] v = { point[0] - axisCenter[0], point[1] - axisCenter[1], point[2] - axisCenter[2] };
            
            // 投影到轴线方向
            double dot = v[0] * axisDir[0] + v[1] * axisDir[1] + v[2] * axisDir[2];
            double axisLen = Math.Sqrt(axisDir[0] * axisDir[0] + axisDir[1] * axisDir[1] + axisDir[2] * axisDir[2]);
            double proj = dot / axisLen;
            
            // 投影点
            double[] projPoint = {
                axisCenter[0] + proj * axisDir[0] / axisLen,
                axisCenter[1] + proj * axisDir[1] / axisLen,
                axisCenter[2] + proj * axisDir[2] / axisLen
            };
            
            // 距离
            double dx = point[0] - projPoint[0];
            double dy = point[1] - projPoint[1];
            double dz = point[2] - projPoint[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        static bool TryGetCylinderData(Face face, out double[] center, out double[] axis, out double radius)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;

            if (face == null) return false;

            var s = (Surface)face.GetSurface();
            if (s == null || !s.IsCylinder()) return false;

            var p = (double[])s.CylinderParams;
            if (p == null || p.Length < 7) return false;

            center = new[] { p[0], p[1], p[2] };
            axis = new[] { p[3], p[4], p[5] };
            radius = p[6];
            return true;
        }

        static void SaveBendGraphAsJson(List<BendNode> nodes, List<BendEdge> edges)
        {
            try
            {
                var dump = new BendGraphDump
                {
                    CreatedAt = DateTime.Now,
                    NodeCount = nodes.Count,
                    EdgeCount = edges.Count
                };

                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    var nodeObj = new
                    {
                        index = i,
                        featureName = n.BendFeature?.Name ?? "",
                        mainCylinderAreaMm2 = n.MainCylinderFace != null ? n.MainCylinderFace.GetArea() * 1000000 : 0,
                        innerRadiusMm = TryGetCylinderRadiusMm(n.InnerCylinderFace),
                        outerRadiusMm = TryGetCylinderRadiusMm(n.OuterCylinderFace),
                        firstLevelFaceAreasMm2 = n.FirstLevelFaces.Select(f => Math.Round(f.GetArea() * 1000000, 3)).ToList()
                    };
                    dump.Nodes.Add(nodeObj);
                }

                foreach (var e in edges)
                {
                    string nameA = e.NodeA >= 0 && e.NodeA < nodes.Count ? (nodes[e.NodeA].BendFeature?.Name ?? "") : "";
                    string nameB = e.NodeB >= 0 && e.NodeB < nodes.Count ? (nodes[e.NodeB].BendFeature?.Name ?? "") : "";
                    var edgeObj = new
                    {
                        nodeA = e.NodeA,
                        nodeB = e.NodeB,
                        featureNameA = nameA,
                        featureNameB = nameB,
                        connectedFaceAAreaMm2 = e.ConnectedFirstFaceA != null ? Math.Round(e.ConnectedFirstFaceA.GetArea() * 1000000, 3) : 0,
                        connectedFaceBAreaMm2 = e.ConnectedFirstFaceB != null ? Math.Round(e.ConnectedFirstFaceB.GetArea() * 1000000, 3) : 0
                    };
                    dump.Edges.Add(edgeObj);
                }

                // SolidWorks 宿主下勿用硬编码源码路径；与 new_drw 一致，写到当前程序集所在目录
                var outPath = Path.Combine(GetBendDimPluginDirectory(), "bend_graph.json");
                var json = JsonConvert.SerializeObject(dump, Formatting.Indented);
                File.WriteAllText(outPath, json);
                Console.WriteLine($"折弯图已保存: {outPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"保存折弯图JSON失败: {ex.Message}");
            }
        }

        static double TryGetCylinderRadiusMm(Face? face)
        {
            if (face == null) return 0;
            if (!TryGetCylinderData(face, out _, out _, out var radius)) return 0;
            return Math.Round(radius * 1000, 3);
        }

        static string GetPlacement(Face face, double[] xf)
        {
            var s = (Surface)face.GetSurface();
            if (!s.IsPlane()) return "none";
            var p = (double[])s.PlaneParams;
            double nx = Math.Abs(p[0]), ny = Math.Abs(p[1]), nz = Math.Abs(p[2]);

            if (nx > ny && nx > nz)
                return Math.Round(xf[0]) != 0 ? "h" : (Math.Round(xf[1]) != 0 ? "v" : "none");
            if (ny > nx && ny > nz)
                return Math.Round(xf[3]) != 0 ? "h" : (Math.Round(xf[4]) != 0 ? "v" : "none");
            if (nz > nx && nz > ny)
                return Math.Round(xf[6]) != 0 ? "h" : (Math.Round(xf[7]) != 0 ? "v" : "none");
            return "none";
        }
        static bool EdgeIsSharedWithFace(Edge edge, Face otherFace)
        {
            if (edge == null || otherFace == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (adj != null && adj == otherFace)
                    return true;
            }

            return false;
        }
        static bool EdgeIsOnInnerArcFirstLevelFace(BendNode node, Edge edge)
        {
            if (node?.InnerFirstLevelFaces == null || edge == null)
                return false;
            foreach (var inner in node.InnerFirstLevelFaces)
            {
                if (EdgeIsAdjacentToFace(edge, inner))
                    return true;
            }

            return false;
        }

        static int PruneEdgesOnInnerArcFirstLevelFaces(BendNode node, Face hostFace, List<Edge> edges)
        {
            if (node == null || edges == null || hostFace == null ||
                !IsOuterCylinderFirstLevelFace(node, hostFace))
                return 0;

            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsOnInnerArcFirstLevelFace(node, edges[i]))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }
        static int PruneEdgesSharedWithOtherFace(List<Edge> edges, Face otherFace)
        {
            if (edges == null || otherFace == null) return 0;
            int removed = 0;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!EdgeIsSharedWithFace(edges[i], otherFace))
                    continue;
                edges.RemoveAt(i);
                removed++;
            }

            return removed;
        }
        static List<Edge> CollectSharedLineEdgesBetweenFaces(Face faceA, Face faceB)
        {
            var list = new List<Edge>();
            var seen = new HashSet<Edge>(new ReferenceEqualityComparer<Edge>());
            if (faceA == null || faceB == null) return list;

            foreach (Edge e in (object[])faceA.GetEdges())
            {
                if (e == null) continue;
                var c = (Curve)e.GetCurve();
                if (c == null || !c.IsLine()) continue;
                foreach (Face adj in (object[])e.GetTwoAdjacentFaces())
                {
                    if (adj != null && adj == faceB && seen.Add(e))
                    {
                        list.Add(e);
                        break;
                    }
                }
            }

            return list;
        }

        static void LogExcludedSharedEdgesBetweenFaces(
            ISldWorks swApp,
            View view,
            Face faceA,
            Face faceB,
            List<Edge> candidatesA,
            List<Edge> candidatesB)
        {
            int removedA = PruneEdgesSharedWithOtherFace(candidatesA, faceB);
            int removedB = PruneEdgesSharedWithOtherFace(candidatesB, faceA);
            var shared = CollectSharedLineEdgesBetweenFaces(faceA, faceB);
            if (shared.Count == 0 && removedA == 0 && removedB == 0)
                return;

            Console.WriteLine(
                $"  [一级—二级] 排除公共棱 {shared.Count} 条（仅用各面非交界棱；一级候选 -{removedA}，二级候选 -{removedB}）");
            foreach (var e in shared)
            {
                if (!TryGetEdgeLineEndpointsModel(e, out var p0, out var p1, out var len)) continue;
                bool vis = FindVisibleEdge(swApp, view, e) != null;
                string edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e) ? "·视图中为点(边线)" : "";
                if (TryGetEdgeProjectionLengths(swApp, view, e, out var lm, out var l2))
                {
                    Console.WriteLine(
                        $"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn} " +
                        $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm) " +
                        $"({p0[0] * 1000:F1},{p0[1] * 1000:F1},{p0[2] * 1000:F1})→" +
                        $"({p1[0] * 1000:F1},{p1[1] * 1000:F1},{p1[2] * 1000:F1})");
                }
                else
                    Console.WriteLine($"    公共棱(已排除) L={len * 1000:F2} mm{(vis ? "·可见" : "")}{edgeOn}");
            }
        }
struct PerpEdgeMid { public Edge Edge; public double[] Mid; public double Len; public bool Visible; }

        static void CollectFacePerpAxisEdgeMids(Face face, double[]? bendAxis, Face? pruneSharedWithFace,
            ISldWorks? swApp, View? view, List<PerpEdgeMid> dest)
        {
            if (face == null) return;
            const double minFlangeEdgeLenM = 0.005;
            foreach (Edge e in (object[])face.GetEdges())
            {
                if (e == null) continue;
                var curve = (Curve)e.GetCurve();
                if (curve == null || !curve.IsLine()) continue;
                if (bendAxis != null && IsEdgeParallelToBendAxis(e, bendAxis)) continue;
                if (pruneSharedWithFace != null && EdgeIsSharedWithFace(e, pruneSharedWithFace)) continue;
                if (!EdgeIsAdjacentToFace(e, face)) continue;
                if (!TryGetEdgeLineEndpointsModel(e, out _, out _, out var len)) continue;
                bool vis = swApp != null && view != null &&
                    IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView: true);
                if (len < minFlangeEdgeLenM && dest.Any(c => c.Len >= minFlangeEdgeLenM)) continue;
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, e, out var mid) || mid == null) continue;
                dest.Add(new PerpEdgeMid { Edge = e, Mid = new[] { mid[0], mid[1], mid[2] }, Len = len, Visible = vis });
            }
            dest.Sort((a, b) => a.Visible != b.Visible ? b.Visible.CompareTo(a.Visible) : b.Len.CompareTo(a.Len));
        }

        static double StepDistanceBetweenEdgeMidsM(Face firstFace, Face secondaryFace, double[] midA, double[] midB, bool parallel)
        {
            if (parallel && TryPointToPlaneDistanceM(firstFace, midB, out var dPerp) && dPerp > 1e-9) return dPerp;
            if (parallel && TryPointToPlaneDistanceM(secondaryFace, midA, out dPerp) && dPerp > 1e-9) return dPerp;
            return Distance3D(midA, midB);
        }

        static bool TryResolveFirstSecondarySketchAnchorPoints(
            Face firstFace, Face secondaryFace, double expectedDistM, double[]? bendAxis,
            out double[]? pointOnFirst, out double[]? pointOnSecondary,
            out Edge? edgeOnFirst, out Edge? edgeOnSecondary,
            ISldWorks? swApp = null, View? view = null)
        {
            pointOnFirst = pointOnSecondary = null; edgeOnFirst = edgeOnSecondary = null;
            var onFirst = new List<PerpEdgeMid>(); var onSecondary = new List<PerpEdgeMid>();
            CollectFacePerpAxisEdgeMids(firstFace, bendAxis, secondaryFace, swApp, view, onFirst);
            CollectFacePerpAxisEdgeMids(secondaryFace, bendAxis, firstFace, swApp, view, onSecondary);
            if (onFirst.Count == 0 || onSecondary.Count == 0) return false;
            bool parallel = ArePlanesParallelWithinTolerance(firstFace, secondaryFace, ParallelPlaneToleranceDeg);
            double slack = Math.Max(GetDimensionMatchSlackM(expectedDistM), 0.002);
            double bestErr = double.MaxValue; PerpEdgeMid pickA = default, pickB = default; bool hasPick = false;
            foreach (var a in onFirst) foreach (var b in onSecondary)
            {
                double dStep = StepDistanceBetweenEdgeMidsM(firstFace, secondaryFace, a.Mid, b.Mid, parallel);
                if (parallel && Math.Abs(dStep - expectedDistM) > slack) continue;
                double err = Math.Abs(Distance3D(a.Mid, b.Mid) - expectedDistM);
                if (err >= bestErr) continue;
                bestErr = err; pickA = a; pickB = b; hasPick = true;
            }
            if (!hasPick || bestErr > slack) return false;
            pointOnFirst = pickA.Mid; pointOnSecondary = pickB.Mid;
            edgeOnFirst = pickA.Edge; edgeOnSecondary = pickB.Edge;
            return true;
        }
static List<Edge> GetEdgesForDimension(
            Face face,
            double[] axis,
            string faceLevel = "",
            bool allowParallelEdges = false,
            ISldWorks swApp = null,
            View view = null,
            bool allowEdgeOnInView = false,
            bool logCandidates = BendDimVerboseLog)
        {
            var candidates = new List<(Edge edge, double len, bool visible)>();
            bool rankByVisibility = swApp != null && view != null;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };

                if (axis != null && IsParallel(edgeDir, axis))
                    continue;

                c.GetEndParams(out var startParam, out var endParam, out _, out _);
                double len = Math.Abs(endParam - startParam);
                bool vis = rankByVisibility && FindVisibleEdge(swApp, view, e) != null;
                candidates.Add((e, len, vis));
            }

            if (rankByVisibility)
            {
                candidates.Sort((a, b) =>
                {
                    if (a.visible != b.visible) return b.visible.CompareTo(a.visible);
                    return b.len.CompareTo(a.len);
                });
            }
            else
                candidates.Sort((a, b) => b.len.CompareTo(a.len));

            var label = string.IsNullOrEmpty(faceLevel) ? "" : $"[{faceLevel}] ";
            if (logCandidates)
            {
                foreach (var item in candidates)
                {
                    string visTag = rankByVisibility && item.visible ? "·可见" : "";
                    string edgeOnTag = rankByVisibility && IsEdgeEdgeOnInDrawingView(swApp, view, item.edge)
                        ? "·视图中为点(边线)"
                        : "";
                    if (edgeOnTag.Length > 0 && rankByVisibility &&
                        TryGetEdgeProjectionLengths(swApp, view, item.edge, out var lm, out var l2))
                    {
                        Console.WriteLine(
                            $"  {label}候选标注边，长度: {item.len * 1000:F2} mm{visTag}{edgeOnTag} " +
                            $"(3D={lm * 1000:F1} mm，图纸XY投影≈{l2 * 1000:F2} mm)");
                    }
                    else
                        Console.WriteLine($"  {label}候选标注边，长度: {item.len * 1000:F2} mm{visTag}{edgeOnTag}");
                }

                if (candidates.Count == 0)
                    Console.WriteLine($"  {label}未找到不平行于轴线的直边");
            }

            var result = candidates.Select(x => x.edge).ToList();
            if (logCandidates && rankByVisibility && result.Count > 0)
            {
                int drawable = result.Count(e =>
                    IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView));
                if (drawable == 0)
                {
                    Console.WriteLine(allowEdgeOnInView
                        ? $"  {label}无 Select4 可见边，保留 {result.Count} 条与折弯轴不平行的直线棱供面约束 SelectByRay（含视图中为边线/点）"
                        : $"  {label}无图纸可见直线棱，保留 {result.Count} 条与折弯轴不平行的棱供隐藏回退 SelectByRay");
                }
            }

            return result;
        }
        static Edge FindVisibleEdge(ISldWorks swApp, View view, Edge modelEdge)
        {
            if (modelEdge == null) return null;
            if (_visibleEdgeLookupCache.TryGetValue(modelEdge, out var cached))
                return cached;

            var viaCorr = TryFindVisibleEdgeViaCorresponding(view, modelEdge);
            if (viaCorr != null)
            {
                _visibleEdgeLookupCache[modelEdge] = viaCorr;
                return viaCorr;
            }

            var startVert = (Vertex)modelEdge.GetStartVertex();
            var endVert = (Vertex)modelEdge.GetEndVertex();
            if (startVert == null || endVert == null)
            {
                _visibleEdgeLookupCache[modelEdge] = null;
                return null;
            }

            var edgeStart = (double[])startVert.GetPoint();
            var edgeEnd = (double[])endVert.GetPoint();
            if (edgeStart == null || edgeEnd == null)
            {
                _visibleEdgeLookupCache[modelEdge] = null;
                return null;
            }

            double lenModel = Distance3D(edgeStart, edgeEnd);
            double lenTol = lenModel > 1e-4
                ? Math.Max(VisibleEdgeLengthAbsFloorM, lenModel * VisibleEdgeLengthRelTol)
                : VisibleEdgeLengthAbsFloorM;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;
            double tol = VisibleEdgeEndpointTolM;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;

                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null) continue;
                    if (!(obj is Edge visEdge)) continue;

                    try
                    {
                        if (Object.ReferenceEquals(visEdge, modelEdge))
                        {
                            _visibleEdgeLookupCache[modelEdge] = visEdge;
                            return visEdge;
                        }

                        var meStartVert = (Vertex)visEdge.GetStartVertex();
                        var meEndVert = (Vertex)visEdge.GetEndVertex();
                        if (meStartVert == null || meEndVert == null) continue;

                        var meStart = (double[])meStartVert.GetPoint();
                        var meEnd = (double[])meEndVert.GetPoint();
                        if (meStart == null || meEnd == null) continue;

                        double lenVis = Distance3D(meStart, meEnd);
                        if (Math.Abs(lenModel - lenVis) > lenTol)
                            continue;

                        bool endpointsMatch =
                            (PointsWithinDistance(edgeStart, meStart, tol) && PointsWithinDistance(edgeEnd, meEnd, tol))
                            ||
                            (PointsWithinDistance(edgeStart, meEnd, tol) && PointsWithinDistance(edgeEnd, meStart, tol));

                        bool segmentMatch = SegmentsLikelyCoincidentVisible(edgeStart, edgeEnd, meStart, meEnd, tol);

                        if (!endpointsMatch && !segmentMatch)
                            continue;

                        double d0 = Distance3D(edgeStart, meStart) + Distance3D(edgeEnd, meEnd);
                        double d1 = Distance3D(edgeStart, meEnd) + Distance3D(edgeEnd, meStart);
                        double score = Math.Min(d0, d1);
                        if (segmentMatch && !endpointsMatch)
                            score *= 0.92;

                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // continue
                    }
                }
            }

            if (best != null)
            {
                _visibleEdgeLookupCache[modelEdge] = best;
                return best;
            }

            var viaPoly = TryFindVisibleEdgeViaPolylines7(view, modelEdge, edgeStart, edgeEnd, lenModel, lenTol);
            if (viaPoly != null)
            {
                _visibleEdgeLookupCache[modelEdge] = viaPoly;
                return viaPoly;
            }

            if (lenModel > 1e-5)
            {
                var subset = FindVisibleEdgeColinearSubset(swApp, view, edgeStart, edgeEnd, lenModel);
                if (subset != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = subset;
                    return subset;
                }
            }

            if (lenModel > 1e-6 && lenModel <= VisibleEdgeShortStubMaxLenM)
            {
                var stub = FindVisibleEdgeShortStubLoose(swApp, view, edgeStart, edgeEnd, lenModel);
                if (stub != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = stub;
                    return stub;
                }
            }

            if (lenModel > VisibleEdgeShortStubMaxLenM && lenModel <= VisibleEdgeBendChunkMaxLenM)
            {
                var bend = FindVisibleEdgeBendChunkLoose(swApp, view, edgeStart, edgeEnd, lenModel);
                if (bend != null)
                {
                    _visibleEdgeLookupCache[modelEdge] = bend;
                    return bend;
                }
            }

            var sheet2d = FindVisibleEdgeSheetSpace2D(swApp, view, edgeStart, edgeEnd, lenModel);
            if (sheet2d != null)
            {
                _visibleEdgeLookupCache[modelEdge] = sheet2d;
                return sheet2d;
            }

            var sheetLoose = FindVisibleEdgeSheetSpace2DLoose(swApp, view, edgeStart, edgeEnd, lenModel);
            if (sheetLoose != null)
            {
                _visibleEdgeLookupCache[modelEdge] = sheetLoose;
                return sheetLoose;
            }

            _visibleEdgeLookupCache[modelEdge] = null;

            if (BendDimLogVisibleEdgesOnFindVisibleEdgeFail &&
                _bendDimVisibleEdgeFailDumpCount < BendDimLogVisibleEdgesMaxDumpsPerRun)
            {
                _bendDimVisibleEdgeFailDumpCount++;
                LogVisibleEdgesForViewOnMatchFail(view, edgeStart, edgeEnd, lenModel);
            }
            else if (BendDimLogVisibleEdgesOnFindVisibleEdgeFail &&
                     _bendDimVisibleEdgeBriefFailCount < BendDimVisibleEdgeBriefFailLogMax)
            {
                _bendDimVisibleEdgeBriefFailCount++;
                Console.WriteLine(
                    $"[benddim 可见边] 未匹配（略）：L={lenModel * 1000:F3} mm，端点(mm) " +
                    $"({edgeStart[0] * 1000:F1},{edgeStart[1] * 1000:F1},{edgeStart[2] * 1000:F1})→" +
                    $"({edgeEnd[0] * 1000:F1},{edgeEnd[1] * 1000:F1},{edgeEnd[2] * 1000:F1})（完整清单仅打印一次，不再重复）");
            }

            return null;
        }
        static Edge FindVisibleEdgeShortStubLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var u = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (u == null) return null;

            double midM0 = (m0[0] + m1[0]) * 0.5;
            double midM1 = (m0[1] + m1[1]) * 0.5;
            double midM2 = (m0[2] + m1[2]) * 0.5;
            double lenTol = Math.Max(
                VisibleEdgeLengthAbsFloorM,
                VisibleEdgeShortStubLengthExtraM + lenModel * 0.08);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestMidDist = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (Math.Abs(lenVis - lenModel) > lenTol) continue;

                        var w = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (w == null) continue;

                        double align = Math.Abs(u[0] * w[0] + u[1] * w[1] + u[2] * w[2]);
                        if (align < 0.97) continue;

                        double midV0 = (v0[0] + v1[0]) * 0.5;
                        double midV1 = (v0[1] + v1[1]) * 0.5;
                        double midV2 = (v0[2] + v1[2]) * 0.5;
                        double midDist = Distance3D(
                            new[] { midM0, midM1, midM2 },
                            new[] { midV0, midV1, midV2 });
                        if (midDist > VisibleEdgeShortStubMidpointMaxM) continue;

                        if (midDist < bestMidDist)
                        {
                            bestMidDist = midDist;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }

        static double Distance2D(double x0, double y0, double x1, double y1)
        {
            double dx = x1 - x0;
            double dy = y1 - y0;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        static bool PointsWithinDistance2D(double x0, double y0, double x1, double y1, double tol)
            => Distance2D(x0, y0, x1, y1) <= tol;
        static Edge FindVisibleEdgeSheetSpace2D(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            if (!TryModelPointToSheetXY(swApp, view, m0, out var msx0, out var msy0) ||
                !TryModelPointToSheetXY(swApp, view, m1, out var msx1, out var msy1))
                return null;

            double lenModel2d = Distance2D(msx0, msy0, msx1, msy1);
            if (lenModel2d < 1e-5)
                return null;

            double lenTol = Math.Max(
                VisibleEdgeSheet2DLenAbsFloorM,
                Math.Max(lenModel, lenModel2d) * VisibleEdgeSheet2DLenRelTol);
            double tol = VisibleEdgeSheet2DEndpointTolM;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        if (!TryModelPointToSheetXY(swApp, view, v0, out var vsx0, out var vsy0) ||
                            !TryModelPointToSheetXY(swApp, view, v1, out var vsx1, out var vsy1))
                            continue;

                        double lenVis2d = Distance2D(vsx0, vsy0, vsx1, vsy1);
                        if (lenVis2d < 1e-5) continue;
                        if (Math.Abs(lenModel2d - lenVis2d) > lenTol) continue;

                        bool endpointsMatch =
                            (PointsWithinDistance2D(msx0, msy0, vsx0, vsy0, tol) &&
                             PointsWithinDistance2D(msx1, msy1, vsx1, vsy1, tol))
                            ||
                            (PointsWithinDistance2D(msx0, msy0, vsx1, vsy1, tol) &&
                             PointsWithinDistance2D(msx1, msy1, vsx0, vsy0, tol));

                        if (!endpointsMatch) continue;

                        double d0 = Distance2D(msx0, msy0, vsx0, vsy0) + Distance2D(msx1, msy1, vsx1, vsy1);
                        double d1 = Distance2D(msx0, msy0, vsx1, vsy1) + Distance2D(msx1, msy1, vsx0, vsy0);
                        double score = Math.Min(d0, d1);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }
        static Edge FindVisibleEdgeSheetSpace2DLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            if (!TryModelPointToSheetXY(swApp, view, m0, out var ax0, out var ay0) ||
                !TryModelPointToSheetXY(swApp, view, m1, out var ax1, out var ay1))
                return null;

            double len2d = Distance2D(ax0, ay0, ax1, ay1);
            if (len2d < 1e-5 || len2d > 0.30)
                return null;

            double lenTol = Math.Max(VisibleEdgeSheet2DLenAbsFloorM, len2d * 0.025);
            double midTol = Math.Max(VisibleEdgeSheet2DEndpointTolM * 2.5, len2d * 0.06);
            double ux = (ax1 - ax0) / len2d;
            double uy = (ay1 - ay0) / len2d;
            double midMx = (ax0 + ax1) * 0.5;
            double midMy = (ay0 + ay1) * 0.5;

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestMid = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        if (!TryModelPointToSheetXY(swApp, view, v0, out var bx0, out var by0) ||
                            !TryModelPointToSheetXY(swApp, view, v1, out var bx1, out var by1))
                            continue;

                        double lv = Distance2D(bx0, by0, bx1, by1);
                        if (lv < 1e-5) continue;
                        if (Math.Abs(lv - len2d) > lenTol) continue;

                        double vx = (bx1 - bx0) / lv;
                        double vy = (by1 - by0) / lv;
                        double align = Math.Abs(ux * vx + uy * vy);
                        if (align < 0.985) continue;

                        double midVx = (bx0 + bx1) * 0.5;
                        double midVy = (by0 + by1) * 0.5;
                        double midDist = Distance2D(midMx, midMy, midVx, midVy);
                        if (midDist > midTol) continue;

                        if (midDist < bestMid)
                        {
                            bestMid = midDist;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }
        static Edge FindVisibleEdgeBendChunkLoose(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var u = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (u == null) return null;

            double lenTol = Math.Max(
                VisibleEdgeBendChunkLenTolFloorM,
                lenModel * VisibleEdgeBendChunkLenTolPerLen);
            double lineTol = Math.Max(
                VisibleEdgeBendChunkLineDistFloorM,
                lenModel * VisibleEdgeBendChunkLineDistPerLen);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestScore = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;
                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;
                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;
                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                        var c = (Curve)visEdge.GetCurve();
                        if (c == null || !c.IsLine()) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (Math.Abs(lenVis - lenModel) > lenTol) continue;

                        var w = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (w == null) continue;

                        double align = Math.Abs(u[0] * w[0] + u[1] * w[1] + u[2] * w[2]);
                        if (align < VisibleEdgeBendChunkMinAlignAbsCos) continue;

                        double dM0 = PointToLineDistance3D(m0, v0, v1);
                        double dM1 = PointToLineDistance3D(m1, v0, v1);
                        double dV0 = PointToLineDistance3D(v0, m0, m1);
                        double dV1 = PointToLineDistance3D(v1, m0, m1);
                        double lineSpread = Math.Max(Math.Max(dM0, dM1), Math.Max(dV0, dV1));
                        if (lineSpread > lineTol) continue;

                        double score = lineSpread + Math.Abs(lenVis - lenModel) * 0.35;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // skip
                    }
                }
            }

            return best;
        }
        public static void ResetBendDimVisibleEdgeDebugDumpCount()
        {
            _bendDimVisibleEdgeFailDumpCount = 0;
            _bendDimVisibleEdgeBriefFailCount = 0;
            _visibleEdgeLookupCache.Clear();
            ClearViewPolylineCache();
        }

        static void ClearViewPolylineCache()
        {
            _polylineCacheView = null;
            _polylineSegCache = null;
        }

        static void RestoreViewPolylineDisplayModeIfNeeded()
        {
            if (_polylineDisplayRestoreView == null || _polylineDisplayRestoreMode < 0)
                return;
            try
            {
                _polylineDisplayRestoreView.SetDisplayMode3(
                    false, _polylineDisplayRestoreMode, false, true);
            }
            catch
            {
                // ignored
            }

            _polylineDisplayRestoreView = null;
            _polylineDisplayRestoreMode = -1;
        }

        static int CountVisibleStraightEdgesInView(View view)
        {
            int total = 0;
            try
            {
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps == null) return 0;
                foreach (Component2 comp in visibleComps)
                {
                    if (comp == null) continue;
                    var visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                    if (visibleEdges == null) continue;
                    foreach (object obj in visibleEdges)
                    {
                        if (obj == null || !(obj is Edge visEdge)) continue;
                        try
                        {
                            var c = (Curve)visEdge.GetCurve();
                            if (c != null && c.IsLine()) total++;
                        }
                        catch
                        {
                            // skip
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return total;
        }

        static bool TryFetchPolylines7(View view, out double[]? polylines, out object[]? modelEdges)
        {
            polylines = null;
            modelEdges = null;
            try
            {
                object polyObj = null;
                object ret = view.GetPolylines7(PolylineCrossHatchExclude, out polyObj);
                polylines = polyObj as double[];
                if (ret is object[] edgeArr)
                    modelEdges = edgeArr;
                return polylines != null && polylines.Length > 0;
            }
            catch
            {
                return false;
            }
        }
        static void PrepareViewPolylineCacheForBendDim(View view)
        {
            ClearViewPolylineCache();
            _polylineCacheView = view;

            int visLineCount = CountVisibleStraightEdgesInView(view);
            bool fetched = TryFetchPolylines7(view, out var polyData, out var edgeArr);
            if (!fetched)
            {
                try
                {
                    int prevMode = view.GetDisplayMode();
                    view.SetDisplayMode3(
                        false, (int)swDisplayMode_e.swFACETED_HIDDEN_GREYED, false, true);
                    _polylineDisplayRestoreView = view;
                    _polylineDisplayRestoreMode = prevMode;
                    fetched = TryFetchPolylines7(view, out polyData, out edgeArr);
                    if (fetched)
                        Console.WriteLine(
                            $"[benddim 可见边] 视图原为显示模式 {prevMode}，已临时切换为 HLV 以读取 GetPolylines7");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[benddim 可见边] 临时切换 HLV 失败: {ex.Message}");
                }
            }

            if (fetched && polyData != null)
                _polylineSegCache = ParsePolylines7Records(polyData, edgeArr);
            else
                _polylineSegCache = new List<PolylineSeg>();

            int polyLineCount = _polylineSegCache.Count(s => s.SegLen > 1e-6);
            int polyWithEdge = _polylineSegCache.Count(s => s.DrawableEdge != null);
            Console.WriteLine(
                $"[benddim 可见边] GetPolylines7 折线段 {polyLineCount} 条（视图空间坐标，匹配时用并行 Edge 的模型坐标），" +
                $"其中并行 Edge 非空 {polyWithEdge} 条；GetVisibleEntities 直线 {visLineCount} 条");
        }

        static List<PolylineSeg> ParsePolylines7Records(double[] data, object[]? edgeArray)
        {
            var list = new List<PolylineSeg>();
            if (data == null || data.Length < 2)
                return list;

            int i = 0;
            int edgeIdx = 0;
            while (i < data.Length)
            {
                int type = (int)Math.Round(data[i++]);
                if (i >= data.Length) break;

                int geomSize = (int)Math.Round(data[i++]);
                double[]? segStart = null;
                double[]? segEnd = null;

                if (type == 1 && geomSize >= 12 && i + geomSize <= data.Length)
                {
                    int g = i;
                    segStart = new[] { data[g + 3], data[g + 4], data[g + 5] };
                    segEnd = new[] { data[g + 6], data[g + 7], data[g + 8] };
                    i += geomSize;
                }
                else if (type == 0)
                {
                    // geomSize 应为 0，无 GeomData
                }
                else
                {
                    if (geomSize > 0 && i + geomSize <= data.Length)
                        i += geomSize;
                    if (i + 6 > data.Length) break;
                    i += 6;
                    if (i >= data.Length) break;
                    int skipPts = (int)Math.Round(data[i++]);
                    if (skipPts > 0 && i + skipPts * 3 <= data.Length)
                        i += skipPts * 3;
                    edgeIdx++;
                    continue;
                }

                if (i + 6 > data.Length) break;
                i += 6;

                if (i >= data.Length) break;
                int numPoints = (int)Math.Round(data[i++]);
                if (type == 0 && numPoints >= 2 && i + numPoints * 3 <= data.Length)
                {
                    int i0 = i;
                    int i1 = i + (numPoints - 1) * 3;
                    segStart = new[] { data[i0], data[i0 + 1], data[i0 + 2] };
                    segEnd = new[] { data[i1], data[i1 + 1], data[i1 + 2] };
                }

                if (numPoints > 0 && i + numPoints * 3 <= data.Length)
                    i += numPoints * 3;
                else if (numPoints > 0)
                    break;

                Edge? drawable = null;
                if (edgeArray != null && edgeIdx < edgeArray.Length && edgeArray[edgeIdx] is Edge de)
                    drawable = de;

                if (segStart != null && segEnd != null)
                {
                    list.Add(new PolylineSeg
                    {
                        DrawableEdge = drawable,
                        SegStart = segStart,
                        SegEnd = segEnd,
                        SegLen = Distance3D(segStart, segEnd),
                    });
                }

                edgeIdx++;
            }

            return list;
        }

        static List<PolylineSeg> GetOrBuildPolylineSegCache(View view)
        {
            if (_polylineSegCache != null && ReferenceEquals(_polylineCacheView, view))
                return _polylineSegCache;
            PrepareViewPolylineCacheForBendDim(view);
            return _polylineSegCache ?? new List<PolylineSeg>();
        }
        static Edge? TryFindVisibleEdgeViaPolylines7(
            View view,
            Edge modelEdge,
            double[] edgeStart,
            double[] edgeEnd,
            double lenModel,
            double lenTol)
        {
            var cache = GetOrBuildPolylineSegCache(view);
            if (cache.Count == 0)
                return null;

            Edge? best = null;
            double bestScore = double.MaxValue;

            foreach (var rec in cache)
            {
                var matched = TryMatchDrawableEdgeToModelEdge(
                    modelEdge, edgeStart, edgeEnd, lenModel, lenTol, rec.DrawableEdge);
                if (matched == null) continue;
                if (!TryGetEdgeLineEndpointsModel(matched, out var c0, out var c1, out _))
                    return matched;
                if (!TryMatchModelLineEdgeEndpoints(edgeStart, edgeEnd, lenModel, lenTol, c0, c1, out var score))
                    return matched;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = matched;
                }
            }

            return best;
        }

        sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T> where T : class
        {
            public bool Equals(T x, T y) => ReferenceEquals(x, y);
            public int GetHashCode(T obj) => obj == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
        static Edge? TryFindVisibleEdgeViaCorresponding(View view, Edge modelEdge)
        {
            try
            {
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps != null)
                {
                    foreach (Component2 comp in visibleComps)
                    {
                        if (comp == null) continue;
                        try
                        {
                            object corr = comp.GetCorresponding((Entity)modelEdge);
                            if (corr is Edge e) return e;
                        }
                        catch
                        {
                            // continue
                        }
                    }
                }

                object viewCorr = view.GetCorresponding((Entity)modelEdge);
                if (viewCorr is Edge ve) return ve;
            }
            catch
            {
                // fall through
            }

            return null;
        }
        static void LogVisibleEdgesForViewOnMatchFail(View view, double[] modelP0, double[] modelP1, double lenModelM)
        {
            try
            {
                var rows = new List<(double lenMm, string text)>();
                int total = 0;
                var visibleComps = (object[])view.GetVisibleComponents();
                if (visibleComps == null)
                {
                    Console.WriteLine("[benddim 可见边] GetVisibleComponents 为空，无法列举可见边。");
                    return;
                }

                foreach (Component2 comp in visibleComps)
                {
                    if (comp == null) continue;
                    var visibleEdges = (object[])view.GetVisibleEntities(
                        comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                    if (visibleEdges == null) continue;

                    foreach (object obj in visibleEdges)
                    {
                        if (obj == null || !(obj is Edge visEdge)) continue;
                        try
                        {
                            var sv = (Vertex)visEdge.GetStartVertex();
                            var ev = (Vertex)visEdge.GetEndVertex();
                            if (sv == null || ev == null) continue;
                            var v0 = (double[])sv.GetPoint();
                            var v1 = (double[])ev.GetPoint();
                            if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;
                            var c = (Curve)visEdge.GetCurve();
                            if (c == null || !c.IsLine()) continue;

                            double lenM = Distance3D(v0, v1);
                            total++;
                            string line =
                                $"L={lenM * 1000:F2} mm  " +
                                $"({v0[0] * 1000:F2},{v0[1] * 1000:F2},{v0[2] * 1000:F2})→" +
                                $"({v1[0] * 1000:F2},{v1[1] * 1000:F2},{v1[2] * 1000:F2})";
                            rows.Add((lenM * 1000, line));
                        }
                        catch
                        {
                            // skip
                        }
                    }
                }

                rows.Sort((a, b) => b.lenMm.CompareTo(a.lenMm));

                Console.WriteLine(
                    $"[benddim 可见边] 未匹配到模型边：长度={lenModelM * 1000:F3} mm，" +
                    $"端点(mm) ({modelP0[0] * 1000:F2},{modelP0[1] * 1000:F2},{modelP0[2] * 1000:F2})→" +
                    $"({modelP1[0] * 1000:F2},{modelP1[1] * 1000:F2},{modelP1[2] * 1000:F2})");
                Console.WriteLine(
                    $"[benddim 可见边] 当前视图直可见边共 {total} 条（仅直线），下列按长度降序最多 {BendDimLogVisibleEdgesMaxLines} 条（本命令仅完整列举一次）：");

                int n = Math.Min(rows.Count, BendDimLogVisibleEdgesMaxLines);
                for (int i = 0; i < n; i++)
                    Console.WriteLine($"  [{i + 1}] {rows[i].text}");

                if (rows.Count > BendDimLogVisibleEdgesMaxLines)
                    Console.WriteLine($"  … 另有 {rows.Count - BendDimLogVisibleEdgesMaxLines} 条未列出。");

                var polyRows = new List<(double lenMm, string text)>();
                foreach (var rec in GetOrBuildPolylineSegCache(view))
                {
                    if (rec.SegLen < 1e-6) continue;
                    string edgeTag = rec.DrawableEdge != null ? "·Edge" : "·无Edge(轮廓等)";
                    string modelPart = "";
                    if (rec.DrawableEdge != null &&
                        TryGetEdgeLineEndpointsModel(rec.DrawableEdge, out var mp0, out var mp1, out var lm))
                    {
                        modelPart =
                            $"  modelMm L={lm * 1000:F2} ({mp0[0] * 1000:F1},{mp0[1] * 1000:F1},{mp0[2] * 1000:F1})→" +
                            $"({mp1[0] * 1000:F1},{mp1[1] * 1000:F1},{mp1[2] * 1000:F1})";
                    }

                    polyRows.Add((
                        rec.SegLen * 1000,
                        $"L={rec.SegLen * 1000:F2} mm{edgeTag} viewMm " +
                        $"({rec.SegStart[0] * 1000:F2},{rec.SegStart[1] * 1000:F2},{rec.SegStart[2] * 1000:F2})→" +
                        $"({rec.SegEnd[0] * 1000:F2},{rec.SegEnd[1] * 1000:F2},{rec.SegEnd[2] * 1000:F2}){modelPart}"));
                }

                polyRows.Sort((a, b) => b.lenMm.CompareTo(a.lenMm));
                Console.WriteLine(
                    $"[benddim 可见边] GetPolylines7 直线段共 {polyRows.Count} 条（视图空间，按长度降序最多 {BendDimLogVisibleEdgesMaxLines} 条）：");
                int pn = Math.Min(polyRows.Count, BendDimLogVisibleEdgesMaxLines);
                for (int pi = 0; pi < pn; pi++)
                    Console.WriteLine($"  [P{pi + 1}] {polyRows[pi].text}");
                if (polyRows.Count > BendDimLogVisibleEdgesMaxLines)
                    Console.WriteLine($"  … 另有 {polyRows.Count - BendDimLogVisibleEdgesMaxLines} 条 polyline 未列出。");

                Console.WriteLine("[benddim 可见边] 后续其它模型边若仍匹配失败，仅打一行摘要，不再重复整表。");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[benddim 可见边] 列举失败: " + ex.Message);
            }
        }
        static Edge FindVisibleEdgeColinearSubset(
            ISldWorks swApp,
            View view,
            double[] m0,
            double[] m1,
            double lenModel)
        {
            var axisU = NormalizeVector3(new[] { m1[0] - m0[0], m1[1] - m0[1], m1[2] - m0[2] });
            if (axisU == null || lenModel < 1e-6) return null;

            double tolDist = Math.Max(VisibleEdgeColinearSubsetLineDistM, VisibleEdgeEndpointTolM * 3.0);
            double tolAlong = Math.Max(VisibleEdgeColinearSubsetAlongTolM, lenModel * 0.002);
            double minOverlap = Math.Max(
                VisibleEdgeColinearSubsetOverlapFloorM,
                lenModel * VisibleEdgeColinearSubsetOverlapFracLen);

            var visibleComps = (object[])view.GetVisibleComponents();
            if (visibleComps == null) return null;

            Edge best = null;
            double bestOverlap = -1;
            double bestLineDist = double.MaxValue;

            foreach (Component2 comp in visibleComps)
            {
                if (comp == null) continue;

                var visibleEdges = (object[])view.GetVisibleEntities(
                    comp, (int)swViewEntityType_e.swViewEntityType_Edge);
                if (visibleEdges == null) continue;

                foreach (object obj in visibleEdges)
                {
                    if (obj == null || !(obj is Edge visEdge)) continue;

                    try
                    {
                        var sv = (Vertex)visEdge.GetStartVertex();
                        var ev = (Vertex)visEdge.GetEndVertex();
                        if (sv == null || ev == null) continue;

                        var v0 = (double[])sv.GetPoint();
                        var v1 = (double[])ev.GetPoint();
                        if (v0 == null || v1 == null || v0.Length < 3 || v1.Length < 3) continue;

                        double lenVis = Distance3D(v0, v1);
                        if (lenVis < 1e-5) continue;

                        var dirVis = NormalizeVector3(new[] { v1[0] - v0[0], v1[1] - v0[1], v1[2] - v0[2] });
                        if (dirVis == null) continue;

                        double align = Math.Abs(
                            dirVis[0] * axisU[0] + dirVis[1] * axisU[1] + dirVis[2] * axisU[2]);
                        if (align < 0.985) continue;

                        double d0 = PointToLineDistance3D(v0, m0, m1);
                        double d1 = PointToLineDistance3D(v1, m0, m1);
                        double lineDist = Math.Max(d0, d1);
                        if (lineDist > tolDist) continue;

                        double t0 =
                            (v0[0] - m0[0]) * axisU[0] + (v0[1] - m0[1]) * axisU[1] + (v0[2] - m0[2]) * axisU[2];
                        double t1 =
                            (v1[0] - m0[0]) * axisU[0] + (v1[1] - m0[1]) * axisU[1] + (v1[2] - m0[2]) * axisU[2];
                        double ta = Math.Min(t0, t1);
                        double tb = Math.Max(t0, t1);

                        if (tb < -tolAlong || ta > lenModel + tolAlong) continue;

                        double oa = Math.Max(0, ta);
                        double ob = Math.Min(lenModel, tb);
                        double overlap = ob - oa;
                        if (overlap < minOverlap) continue;

                        if (overlap > bestOverlap + 1e-6 ||
                            (Math.Abs(overlap - bestOverlap) < 1e-6 && lineDist < bestLineDist))
                        {
                            bestOverlap = overlap;
                            bestLineDist = lineDist;
                            best = visEdge;
                        }
                    }
                    catch
                    {
                        // continue
                    }
                }
            }

            return best;
        }
        static bool SegmentsLikelyCoincidentVisible(double[] a0, double[] a1, double[] b0, double[] b1, double tol)
        {
            double la = Distance3D(a0, a1);
            double lb = Distance3D(b0, b1);
            if (la < 1e-9 || lb < 1e-9) return false;

            double lenTol = Math.Max(tol * 1.2, Math.Max(la, lb) * 0.004);
            if (Math.Abs(la - lb) > lenTol) return false;

            double dA0 = PointToLineDistance3D(a0, b0, b1);
            double dA1 = PointToLineDistance3D(a1, b0, b1);
            double dB0 = PointToLineDistance3D(b0, a0, a1);
            double dB1 = PointToLineDistance3D(b1, a0, a1);
            double maxLineDist = Math.Max(Math.Max(dA0, dA1), Math.Max(dB0, dB1));
            if (maxLineDist > tol * 1.1) return false;

            double[] ma = { (a0[0] + a1[0]) * 0.5, (a0[1] + a1[1]) * 0.5, (a0[2] + a1[2]) * 0.5 };
            double[] mb = { (b0[0] + b1[0]) * 0.5, (b0[1] + b1[1]) * 0.5, (b0[2] + b1[2]) * 0.5 };
            return Distance3D(ma, mb) <= tol * 1.4;
        }

        static bool PointsWithinDistance(double[] p1, double[] p2, double maxDist)
        {
            if (p1 == null || p2 == null || p1.Length < 3 || p2.Length < 3) return false;
            return Distance3D(p1, p2) <= maxDist;
        }

        static double PointToLineDistance3D(double[] p, double[] lineA, double[] lineB)
        {
            double dx = lineB[0] - lineA[0];
            double dy = lineB[1] - lineA[1];
            double dz = lineB[2] - lineA[2];
            double L = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (L < 1e-12) return Distance3D(p, lineA);
            dx /= L;
            dy /= L;
            dz /= L;
            double vx = p[0] - lineA[0];
            double vy = p[1] - lineA[1];
            double vz = p[2] - lineA[2];
            double proj = vx * dx + vy * dy + vz * dz;
            var cx = lineA[0] + proj * dx;
            var cy = lineA[1] + proj * dy;
            var cz = lineA[2] + proj * dz;
            return Distance3D(p, new[] { cx, cy, cz });
        }
        static bool TryResolvePartModelForBendDim(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

            ModelDoc2? refModel = null;
            try
            {
                refModel = view.ReferencedDocument as ModelDoc2;
            }
            catch
            {
                refModel = null;
            }

            if (refModel == null)
            {
                try
                {
                    var raw = view.ReferencedDocument;
                    if (raw != null)
                        refModel = (ModelDoc2)raw;
                }
                catch
                {
                    refModel = null;
                }
            }

            if (refModel == null)
            {
                failReason = "无法获取视图关联文档";
                return false;
            }

            int docType;
            try
            {
                docType = refModel.GetType();
            }
            catch
            {
                failReason = "无法识别视图关联文档类型";
                return false;
            }

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                partModel = refModel;
                return true;
            }

            if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                return TryResolveSheetMetalPartFromViewComponents(view, out partModel, out scopeComponent, out failReason);

            failReason =
                $"视图关联文档类型({docType})不支持；需要零件或装配工程图中的钣金零件视图";
            return false;
        }

        static bool TryGetPartDocFromModel(ModelDoc2 partModel, out PartDoc partDoc)
        {
            partDoc = null!;
            if (partModel == null) return false;
            if (partModel is PartDoc pd)
            {
                partDoc = pd;
                return true;
            }

            try
            {
                if (partModel.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    partDoc = (PartDoc)(object)partModel;
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryResolveSheetMetalPartFromViewComponents(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

            object[]? comps = null;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                comps = null;
            }

            if (comps == null || comps.Length == 0)
            {
                failReason = "装配工程图视图中无可见零件组件";
                return false;
            }

            int bestBends = -1;
            string? bestName = null;

            foreach (var obj in comps)
            {
                if (obj is not Component2 comp) continue;

                ModelDoc2? compDoc = null;
                try
                {
                    compDoc = comp.GetModelDoc2() as ModelDoc2;
                }
                catch
                {
                    compDoc = null;
                }

                if (compDoc == null) continue;
                try
                {
                    if (compDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        continue;
                }
                catch
                {
                    continue;
                }

                int bends = CountSheetMetalBendSubFeaturesInPart(compDoc);
                if (bends <= bestBends) continue;

                bestBends = bends;
                partModel = compDoc;
                scopeComponent = comp;
                try
                {
                    bestName = comp.Name2;
                }
                catch
                {
                    bestName = null;
                }
            }

            if (partModel == null || bestBends <= 0)
            {
                failReason =
                    "装配视图中未找到含边线折弯的零件组件；请使用仅显示目标钣金的视图，或在视图中选中该零件后重试";
                return false;
            }

            Console.WriteLine(
                $"[benddim] 装配工程图：使用可见组件「{bestName ?? "?"}」零件（边线折弯子特征 {bestBends} 个）");
            return true;
        }

        static int CountSheetMetalBendSubFeaturesInPart(ModelDoc2 partModel)
        {
            if (!TryGetPartDocFromModel(partModel, out var partDoc))
                return 0;

            int count = 0;
            try
            {
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    if (body == null) continue;
                    foreach (Feature feat in (object[])body.GetFeatures())
                    {
                        var subFeat = (Feature)feat.GetFirstSubFeature();
                        while (subFeat != null)
                        {
                            if (IsLinearSheetMetalBendSubFeature(subFeat))
                                count++;
                            subFeat = (Feature)subFeat.GetNextSubFeature();
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return count;
        }
        static IDisposable ActivateViewReferencedPartConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent = null)
            => new ViewReferencedConfigurationScope(partModel, view, scopeComponent);

        sealed class ViewReferencedConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public ViewReferencedConfigurationScope(ModelDoc2 partModel, View view, Component2? scopeComponent)
            {
                _model = partModel;
                _restoreName = "";
                _switched = false;
                try
                {
                    _restoreName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                string refCfg = "";
                try
                {
                    refCfg = (scopeComponent?.ReferencedConfiguration ?? view.ReferencedConfiguration ?? "").Trim();
                }
                catch
                {
                    refCfg = "";
                }

                if (string.IsNullOrEmpty(refCfg))
                {
                    Console.WriteLine("[benddim] 视图未指定引用配置，使用零件当前活动配置");
                    return;
                }

                if (string.Equals(_restoreName, refCfg, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[benddim] 零件已处于视图引用配置「{refCfg}」");
                    return;
                }

                try
                {
                    Console.WriteLine(
                        $"[benddim] 切换零件到视图引用配置「{refCfg}」（原「{_restoreName}」），以匹配展开图几何");
                    partModel.ShowConfiguration2(refCfg);
                    _switched = true;
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[benddim] 切换配置失败: {ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (!_switched || string.IsNullOrEmpty(_restoreName)) return;

                string current = "";
                try
                {
                    current = _model.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                if (string.Equals(current, _restoreName, StringComparison.OrdinalIgnoreCase)) return;

                try
                {
                    _model.ShowConfiguration2(_restoreName);
                    Console.WriteLine($"[benddim] 已恢复零件配置「{_restoreName}」");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[benddim] 恢复配置失败: {ex.Message}");
                }
            }
        }
        static void ApplyGlobalAnnotationTextHeight(ModelDoc2 partModel)
        {
            try
            {
                var myTextFormat = partModel.Extension.GetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingAnnotationTextFormat, 0) as TextFormat;
                if (myTextFormat == null) return;

                myTextFormat.CharHeight = 0.0035;
                bool boolstatus = partModel.Extension.SetUserPreferenceTextFormat(
                    (int)swUserPreferenceTextFormat_e.swDetailingAnnotationTextFormat, 0, myTextFormat);
                Console.WriteLine($"全局注释文字高度设置为 0.0035，结果: {boolstatus}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"设置全局注释文字高度失败：{ex.Message}");
            }
        }
        static string GetFacePairKey(Face face1, Face face2, string level)
        {
            // 使用Face对象的HashCode生成唯一标识
            // 按HashCode排序生成键，确保 (A,B) 和 (B,A) 生成相同的键
            int hash1 = face1.GetHashCode();
            int hash2 = face2.GetHashCode();
            
            var hashes = new[] { hash1, hash2 };
            Array.Sort(hashes);
            
            // 加入配对级别，确保一级对二级 与 一级对三级 不会互相去重
            return $"{hashes[0]}|{hashes[1]}|{level}";
        }

    }
}
