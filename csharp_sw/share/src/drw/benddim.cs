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

        /// <summary>FindVisibleEdge 专用：模型空间端点容差（米），约 0.8mm。</summary>
        const double VisibleEdgeEndpointTolM = 0.0008;

        /// <summary>共线子段回退：可见边到模型边所在直线的最大距离（米），略放宽以适配展开图。</summary>
        const double VisibleEdgeColinearSubsetLineDistM = 0.0015;

        /// <summary>共线子段回退：沿模型边方向的端点外扩（米）。</summary>
        const double VisibleEdgeColinearSubsetAlongTolM = 0.004;

        /// <summary>共线子段回退：与模型边重叠长度下限 = max(本值米, 模型边长×比例)。</summary>
        const double VisibleEdgeColinearSubsetOverlapFloorM = 0.002;
        const double VisibleEdgeColinearSubsetOverlapFracLen = 0.004;

        /// <summary>为 true 时：FindVisibleEdge 严格匹配与共线子段均失败则打印当前视图可见边清单（便于对照模型边）。</summary>
        const bool BendDimLogVisibleEdgesOnFindVisibleEdgeFail = true;

        /// <summary>单次失败时最多列出多少条可见边（按长度降序）；超出部分只报总数。</summary>
        const int BendDimLogVisibleEdgesMaxLines = 150;

        /// <summary>一次标注流程内最多打印几份完整「可见边清单」（同一视图内容相同，默认只打 1 份）。</summary>
        const int BendDimLogVisibleEdgesMaxDumpsPerRun = 1;

        static int _bendDimVisibleEdgeFailDumpCount;
        static int _bendDimVisibleEdgeBriefFailCount;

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

        /// <summary>新建尺寸 SystemValue 与两面代表点距离的相对容差。</summary>
        const double BendDimMeasureRelTol = 0.12;

        /// <summary>新建尺寸 SystemValue 与期望距离的绝对容差（米）。</summary>
        const double BendDimMeasureAbsTolM = 0.035;

        /// <summary>期望距离超过本值（米）时启用「短边/长边」过滤。</summary>
        const double BendDimVisibleEdgeFilterExpectedThresholdM = 0.025;

        /// <summary>期望距离较大时，可见边 3D 长度下限（米），排除 2.5mm 厚度边等。</summary>
        const double BendDimVisibleEdgeMinLenForLargePairM = 0.008;

        /// <summary>可见边 3D 长度不得超过期望距离的该倍数（排除 600mm 边标 186mm 距）。</summary>
        const double BendDimVisibleEdgeMaxLenRatio = 2.2;

        /// <summary>同一次命令内按测量值去重（0.5mm 分桶），避免节点内+节点间各标一个相同数值。</summary>
        const double BendDimDuplicateMeasureBucketM = 0.0005;

        static HashSet<int>? _placedMeasureValueBuckets;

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
            public List<(Face face, string level, Face sourceFirstFace)> SecondaryFaces = new List<(Face face, string level, Face sourceFirstFace)>();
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
            try
            {
                var swModel = (ModelDoc2)swApp.ActiveDoc;
                if (swModel == null) { Console.WriteLine("没有活动文档"); return; }

                var swSelMgr = (SelectionMgr)swModel.SelectionManager;
                if (swSelMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
                { Console.WriteLine("请先选择一个视图"); return; }

                var view = (View)swSelMgr.GetSelectedObject(1);
                if (!TryResolvePartModelForBendDim(view, out var partModel, out var viewScopeComponent, out var resolveFail))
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
                _placedMeasureValueBuckets = new HashSet<int>();
                PrepareViewPolylineCacheForBendDim(view);
                ApplyGlobalAnnotationTextHeight(partModel);

                prevInputDimValOnCreate = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
                swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                restoreInputDimValOnCreate = true;

                swApp.CommandInProgress = true;

                var xformData = (double[])view.ModelToViewTransform.ArrayData;

                ExitDrawingSketchIfActive(swModel);

                int count = 0;
                int totalDimensions = 0;
                double textStaggerM = 0;
                var reasonStats = new Dictionary<string, int>();
                
                // 全局已标注面组合集合，用于跨折弯去重
                var dimensionedPairs = new HashSet<string>();
                var bendNodes = new List<BendNode>();

                using (ActivateViewReferencedPartConfiguration(partModel, view, viewScopeComponent))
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

                for (int nodeIndex = 0; nodeIndex < bendNodes.Count; nodeIndex++)
                {
                    var node = bendNodes[nodeIndex];
                    try
                    {
                        int dimCount = ProcessBendNode(swApp, swModel, view, xformData, node, nodeIndex, ref textStaggerM, dimensionedPairs, reasonStats);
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

                totalDimensions += ProcessGraphEdges(swApp, swModel, view, xformData, bendNodes, graphEdges, ref textStaggerM, dimensionedPairs, reasonStats);

                var graphArcMidKeys = new HashSet<string>();
                totalDimensions += ProcessGraphEdgesInnerArcMidpointDimensions(
                    swApp, swModel, view, xformData, bendNodes, graphEdges, ref textStaggerM, graphArcMidKeys, reasonStats);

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

        /// <summary>与车间/kcheck 一致：类型名为 OneBend 或定义为 <see cref="OneBendFeatureData"/>（如 SketchBend）。</summary>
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

        /// <summary>
        /// Feature.GetFaces() 可能为 null；COM 在仅一面时有时返回单个 <see cref="Face"/> 而非 object[]。
        /// </summary>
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

        /// <summary>折弯角是否视为约 90°（±<see cref="BendAngleNear90DegTolDeg"/>°）。</summary>
        static bool BendNodeIsAbout90Degrees(BendNode node)
        {
            if (double.IsNaN(node.BendAngleDeg)) return false;
            return Math.Abs(node.BendAngleDeg - 90.0) <= BendAngleNear90DegTolDeg;
        }

        /// <summary>是否允许内弧中心草图点类标注（非 90° 才允许）。</summary>
        static bool BendNodeAllowsInnerArcCenterSketchDimensions(BendNode node)
            => !BendNodeIsAbout90Degrees(node);

        static void LogBendAngleDimensionPolicy(Feature bendFeat, BendNode node)
        {
            double angDeg = node.BendAngleDeg;
            if (Math.Abs(angDeg - 90.0) > BendAngleNear90DegTolDeg)
                return;

            Console.WriteLine(
                $"折弯「{bendFeat.Name}」角度≈90°（{angDeg:F1}°，容差±{BendAngleNear90DegTolDeg:F0}°）：节点内仅外圆柱侧一级面—平面二级面边—边；节点间仅平行外圆柱一级面边—边；不使用内弧中心标注");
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
            if (bendOuterCylinderFace != null)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(bendOuterCylinderFace, axis, firstLevelFaces, outerFirstLevelFaces);
            if (bendInnerCylinderFace != null && bendInnerCylinderFace != bendOuterCylinderFace)
                parallelEdgeCount += CollectFirstLevelFacesFromCylinder(bendInnerCylinderFace, axis, firstLevelFaces);

            Console.WriteLine("找到 " + parallelEdgeCount + " 条与轴线平行的边");
            if (firstLevelFaces.Count == 0) return null;
            Console.WriteLine("找到 " + firstLevelFaces.Count + " 个下一级面");
            Console.WriteLine("其中外圆柱来源一级面: " + outerFirstLevelFaces.Count + " 个");
            node.FirstLevelFaces = firstLevelFaces;
            node.OuterFirstLevelFaces = outerFirstLevelFaces;

            // 4. 在下一级面里找与圆柱轴平行的最远的线，然后取相交面
            var secondLevelPairs = new List<(Face sourceFirstFace, Face secondFace)>();
            foreach (var face in firstLevelFaces)
            {
                Edge farthestEdge = null;
                double maxDist = -1;

                foreach (Edge e in (object[])face.GetEdges())
                {
                    var c = (Curve)e.GetCurve();
                    if (c.IsLine())
                    {
                        var lineParams = (double[])c.LineParams;
                        var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };
                        if (IsParallel(edgeDir, axis))
                        {
                            // 计算边到圆柱中心的距离
                            var pt = new[] { lineParams[0], lineParams[1], lineParams[2] };
                            double dist = PointToAxisDistance(pt, center, axis);
                            if (dist > maxDist)
                            {
                                maxDist = dist;
                                farthestEdge = e;
                            }
                        }
                    }
                }

                if (farthestEdge != null)
                {
                    foreach (Face f in (object[])farthestEdge.GetTwoAdjacentFaces())
                    {
                        if (f == face) continue;
                        var sf = (Surface)f.GetSurface();
                        if (sf.IsCylinder())
                        {
                            Console.WriteLine("二级面候选为圆柱面，已按规则跳过");
                            continue;
                        }

                        if (!secondLevelPairs.Any(x => x.sourceFirstFace == face && x.secondFace == f))
                        {
                            secondLevelPairs.Add((face, f));
                        }
                    }
                }
            }
            if (secondLevelPairs.Count == 0)
            {
                Console.WriteLine("未找到可用二级面：保留折弯节点，仅参与图结构/跨节点处理");
            }
            else
            {
                Console.WriteLine("找到 " + secondLevelPairs.Count + " 个二级面");
            }

            // 5. 仅使用二级面，不再继续获取第三级面
            var secondaryFaces = new List<(Face face, string level, Face sourceFirstFace)>(); // 面及其级别+来源一级面
            foreach (var pair in secondLevelPairs)
            {
                var sourceFirstFace = pair.sourceFirstFace;
                var face = pair.secondFace;
                if (!secondaryFaces.Any(x => x.face == face && x.sourceFirstFace == sourceFirstFace))
                {
                    secondaryFaces.Add((face, "二级面", sourceFirstFace));
                }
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

        /// <summary>
        /// 两平面法向量夹角换算为「平面间锐角」0~90°（与工程图常见二面角一致）。
        /// </summary>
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

        /// <summary>两面均为平面且夹角在 90°±tol 内则返回 true（不创建该尺寸）。非平面不参与判断。</summary>
        static bool IsAbout90DegreesBetweenPlanes(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return Math.Abs(acute - 90) <= tolDeg;
        }

        /// <summary>两面均为平面且法向平行（同向或反向，锐角为 0°）在容差内则 true；任一面非平面则 false。</summary>
        static bool ArePlanesParallelWithinTolerance(Face planeA, Face planeB, double tolDeg)
        {
            if (!TryGetPlaneUnitNormal(planeA, out var ax, out var ay, out var az)) return false;
            if (!TryGetPlaneUnitNormal(planeB, out var bx, out var by, out var bz)) return false;
            double acute = AcuteAngleBetweenPlanesDegrees(new[] { ax, ay, az }, new[] { bx, by, bz });
            return acute <= tolDeg;
        }

        /// <summary>直棱 3D 长度与投影到图纸 XY 后的 2D 长度（用于识别视图中退化为点的边线）。</summary>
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

        /// <summary>棱与视图法向平行：工程图里常显示为点，GetVisibleEntities 通常无对应 Edge。</summary>
        static bool IsEdgeEdgeOnInDrawingView(ISldWorks swApp, View view, Edge edge)
        {
            if (!TryGetEdgeProjectionLengths(swApp, view, edge, out var len3, out var len2))
                return false;
            return len3 >= VisibleEdgeEdgeOnModelLenMinM && len2 <= VisibleEdgeEdgeOnSheetLenMaxM;
        }

        /// <summary>棱在图纸 XY 上投影长度足够，可作边—边或草图锚点（非边线/点）。</summary>
        /// <param name="allowEdgeOnInView">非 90° 折弯：允许视图中退化为边线/点的长棱，以及能匹配工程图可见边的模型棱。</param>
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

        /// <summary>模型空间点经 ModelToViewTransform 到工程图文档空间（AddDimension2 / SelectByRay 用）。</summary>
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

        /// <summary>模型空间点变换到工程图图纸坐标 XY（与 IView.ModelToViewTransform 一致，AddDimension2 使用）。</summary>
        static bool TryModelPointToSheetXY(ISldWorks swApp, View view, double[] model3, out double sheetX, out double sheetY)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToDrawingDocSpace(swApp, view, model3, out sheetX, out sheetY, out _))
                return false;
            return true;
        }

        /// <summary>打印新建 DisplayDimension 的测量值与图纸文字（前缀/后缀/标注等）。</summary>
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

        static bool IsDimensionValuePlausible(double measuredM, double expectedM, out string reason)
        {
            reason = "";
            if (expectedM <= 1e-6 || double.IsNaN(measuredM) || measuredM <= 0)
                return true;

            double diff = Math.Abs(measuredM - expectedM);
            double tol = expectedM <= 0.12
                ? expectedM * BendDimMeasureRelTol
                : Math.Max(BendDimMeasureAbsTolM, expectedM * BendDimMeasureRelTol);
            if (diff <= tol)
                return true;

            reason = $"偏差{diff * 1000:F1}mm>容差{tol * 1000:F1}mm";
            return false;
        }

        /// <summary>面约束棱/点回退建尺前：用锚点 3D 间距预判，容差严于 Finalize（避免 568mm 标 583mm 面距仍通过）。</summary>
        static bool AreModelPointsPlausibleForHiddenFallback(
            double[] pointA, double[] pointB, double expectedDistM, out double separationM)
        {
            separationM = Distance3D(pointA, pointB);
            if (expectedDistM <= 1e-6 || double.IsNaN(separationM) || separationM <= 0)
                return true;

            double diff = Math.Abs(separationM - expectedDistM);
            double tol = expectedDistM <= 0.12
                ? expectedDistM * 0.06
                : Math.Max(0.015, expectedDistM * 0.04);
            return diff <= tol;
        }

        static bool TryRegisterUniqueMeasureValue(double measuredM, out string failReason)
        {
            failReason = "";
            _placedMeasureValueBuckets ??= new HashSet<int>();
            int bucket = (int)Math.Round(measuredM / BendDimDuplicateMeasureBucketM);
            if (_placedMeasureValueBuckets.Add(bucket))
                return true;

            failReason = $"测量值{measuredM * 1000:F1}mm与本命令已建尺寸重复";
            return false;
        }

        /// <summary>丢弃误建尺寸：须紧接在 AddDimension2 之后调用（中间勿 ClearSelection2，否则 Undo 撤不掉尺寸）。</summary>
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

        /// <summary>AddDimension2 成功后校验 SystemValue；离谱则删尺寸并返回 false。</summary>
        static bool FinalizeCreatedDimension(
            ModelDoc2 drawingDoc,
            DisplayDimension? added,
            double expectedDistM,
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

            if (TryGetDisplayDimensionSystemValueM(added, out var measuredM))
            {
                if (expectedDistM > 1e-5 && !IsDimensionValuePlausible(measuredM, expectedDistM, out var why))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason =
                        $"测量{measuredM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符({why})";
                    Console.WriteLine(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (!TryRegisterUniqueMeasureValue(measuredM, out failReason))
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
            bool allowEdgeOnInView = false)
        {
            if (drawingEdge == null ||
                !TryGetEdgeLineEndpointsModel(drawingEdge, out _, out _, out var len3) ||
                !TryGetEdgeProjectionLengths(swApp, view, drawingEdge, out _, out var lenSheet2d))
                return -1e9;

            bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, drawingEdge);
            if (edgeOn && !allowEdgeOnInView)
                return -1e9;

            double score = edgeOn
                ? Math.Min(len3 * 500.0, 40.0)
                : Math.Min(lenSheet2d * 500.0, 40.0);
            if (expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM)
            {
                if (len3 < BendDimVisibleEdgeMinLenForLargePairM)
                    return -1e9;
                if (len3 > expectedDistM * BendDimVisibleEdgeMaxLenRatio)
                    score -= 120.0;
                score -= Math.Abs(len3 - expectedDistM) / expectedDistM * 60.0;
            }

            return score;
        }

        static List<Edge> FilterAndOrderVisibleEdgesForPairDimension(
            ISldWorks swApp,
            View view,
            List<Edge> visibleDrawingEdges,
            double expectedDistM,
            bool allowEdgeOnInView = false)
        {
            return visibleDrawingEdges
                .Select(e => (e, score: ScoreVisibleEdgeForPairDimension(swApp, view, e, expectedDistM, allowEdgeOnInView)))
                .Where(x => x.score > -1e8)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

        /// <summary>单次 SelectByRay（工程图文档/视图坐标，米）。</summary>
        static bool TrySelectByRayAtDocPoint(
            ModelDoc2 drawingDoc,
            double x,
            double y,
            double z,
            double dirX,
            double dirY,
            double dirZ,
            bool append,
            out string failDetail)
        {
            failDetail = "";
            try
            {
                bool ok = drawingDoc.Extension.SelectByRay(
                    x, y, z, dirX, dirY, dirZ, BendDimSelectByRayTolM, 1, append, 0, 0);
                if (!ok)
                    failDetail = $"SelectByRay返回false 图纸m({x:F6},{y:F6},{z:F6}) 方向({dirX:F3},{dirY:F3},{dirZ:F3})";
                return ok;
            }
            catch (Exception ex)
            {
                failDetail = "SelectByRay异常: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 在工程图用 SelectByRay 拾取模型点。优先 Z=0（与手工宏一致），再试变换 Z 与视图法向射线。
        /// </summary>
        static bool TrySelectModelPointByRayInDrawing(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            bool append,
            out string failDetail,
            bool logFailures = true)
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
            if (TrySelectByRayAtDocPoint(drawingDoc, x, y, 0, 0, 0, -1, append, out var f0))
                return true;
            NoteFail("Z0视图XY", f0);

            // 2) 图纸 XY（与 AddDimension2 一致）+ Z=0
            if (TryModelPointToSheetXY(swApp, view, model3, out var sx, out var sy))
            {
                if (TrySelectByRayAtDocPoint(drawingDoc, sx, sy, 0, 0, 0, -1, append, out var f1))
                    return true;
                NoteFail("Z0图纸XY", f1);
            }

            // 3) 变换后 Z + 微移
            double oz = z + BendDimSelectByRayOriginZBiasM;
            if (TrySelectByRayAtDocPoint(drawingDoc, x, y, oz, 0, 0, -1, append, out var f2))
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
                    if (TrySelectByRayAtDocPoint(drawingDoc, x, y, 0, -nx, -ny, -nz, append, out var f3))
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

        /// <summary>直边两端点（模型空间，与 GetVisibleEntities 的 Edge 一致）。</summary>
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

        /// <summary>模型空间：候选边与目标端点/长度是否可视为同一条直棱（供可见边与 GetPolylines7 并行 Edge 共用）。</summary>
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

        /// <summary>由两模型空间参考点得图纸 XY：弦中点 + 法向偏移 + 累积错开，使文字靠近被标边且多道尺寸不叠。</summary>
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

        /// <summary>从候选 BREP 棱收集工程图可见边（去重）。</summary>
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

        /// <summary>当前一级面无可见边时：从同节点其它与 planeA 平行的外圆柱一级面补扫可见边（仍与二级可见边配）。</summary>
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
            Console.WriteLine(
                $"  [边—边] 一级可见边 {vis1List.Count} 条 × 二级可见边 {vis2List.Count} 条 配对" +
                (coplanarExtra > 0 ? $"（含同节点平行外一级面补扫 +{coplanarExtra}）" : ""));
            LogVisibleEdgeListBrief(swApp, view, "一级可见", vis1List);
            LogVisibleEdgeListBrief(swApp, view, "二级可见", vis2List);
        }

        static void LogVisibleEdgeListBrief(ISldWorks swApp, View view, string tag, List<Edge> edges)
        {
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

        /// <summary>
        /// 一级面可见边 × 二级面可见边 配对标注（仅当两面均有 GetVisibleEntities 可拾取的 Edge 时成功）。
        /// </summary>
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
            bool allowEdgeOnInView = false)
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

            double expectedDistM = FaceToFaceDistance(planeA, planeB);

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
            vis1List = FilterAndOrderVisibleEdgesForPairDimension(swApp, view, vis1List, expectedDistM, allowEdgeOnInView);
            vis2List = FilterAndOrderVisibleEdgesForPairDimension(swApp, view, vis2List, expectedDistM, allowEdgeOnInView);

            LogVisibleEdgePairingAttempt(swApp, view, vis1List, vis2List, coplanarExtra);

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

                var visPairs = new List<(Edge e1, Edge e2, double sepErr)>();
                foreach (var visEdge1 in vis1List)
                {
                    foreach (var visEdge2 in vis2List)
                    {
                        if (ReferenceEquals(visEdge1, visEdge2)) continue;
                        if (!TryGetEdgeMidpointModel(visEdge1, out var mid1) || mid1 == null ||
                            !TryGetEdgeMidpointModel(visEdge2, out var mid2) || mid2 == null)
                            continue;
                        double sep = Distance3D(mid1, mid2);
                        visPairs.Add((visEdge1, visEdge2, Math.Abs(sep - expectedDistM)));
                    }
                }

                visPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
                int pairAttempts = visPairs.Count;
                string? lastVisFail = null;

                foreach (var (visEdge1, visEdge2, sepErr) in visPairs)
                {
                    if (expectedDistM > BendDimVisibleEdgeFilterExpectedThresholdM &&
                        sepErr > expectedDistM * (BendDimMeasureRelTol + 0.08))
                        continue;

                    if (!TryGetEdgeMidpointModel(visEdge1, out var mid1) || mid1 == null ||
                        !TryGetEdgeMidpointModel(visEdge2, out var mid2) || mid2 == null ||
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

                    if (FinalizeCreatedDimension(
                            swModel, added, expectedDistM,
                            $"边—边 可见×可见 棱距偏差{sepErr * 1000:F1}mm",
                            x, y, out var visFail))
                    {
                        swModel.ClearSelection2(true);
                        Console.WriteLine(
                            $"  [边—边] 配对成功（{pairAttempts} 组候选，期望≈{expectedDistM * 1000:F1}mm，棱中点距偏差≈{sepErr * 1000:F1}mm）");
                        failReason = "";
                        return true;
                    }

                    swModel.ClearSelection2(true);
                    lastVisFail = visFail;
                    if (visFail != null && visFail.Contains("测量") && visFail.Contains("不符"))
                        break;
                }

                if (pairAttempts > 0)
                {
                    failReason = lastVisFail ?? "可见边组合均未通过校验";
                    Console.WriteLine(
                        $"  [边—边] 一级可见×二级可见共 {pairAttempts} 组，均未保留有效尺寸");
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback)
            {
                if (vis1List.Count == 0 && vis2List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 一级无可见边，已用一级面约束棱拾取 + 二级可见边 Select4 标注");
                    return true;
                }

                if (vis2List.Count == 0 && vis1List.Count > 0 &&
                    TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                        swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 二级无可见边，已用二级面约束棱拾取 + 一级可见边 Select4 标注");
                    return true;
                }

                if (vis1List.Count == 0 && vis2List.Count == 0 &&
                    TryAddHiddenEdgesMidpointsPointToPointDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine("  [边—边] 双侧无可见边，已用两侧面约束棱拾取标注");
                    return true;
                }

                if (vis1List.Count > 0 && vis2List.Count > 0)
                {
                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用一级面约束棱 + 二级可见边 Select4 标注");
                        return true;
                    }

                    if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM, ref textStaggerM, out failReason, allowEdgeOnInView))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用二级面约束棱 + 一级可见边 Select4 标注");
                        return true;
                    }

                    if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM, ref textStaggerM, out failReason))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 可见边配对失败，已用两侧面约束棱拾取标注");
                        return true;
                    }
                }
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

        /// <summary>取候选棱中图纸投影最长的一条的中点（模型空间）。</summary>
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
            return TryGetEdgeMidpointModel(best, out mid) && mid != null;
        }

        /// <summary>草图锚点候选：排除图纸 XY 投影退化为点的棱，按投影长度优先。</summary>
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

        /// <summary>SelectByRay 锚点：含边线棱，按 3D 棱长优先（射线可拾取轮廓点）。</summary>
        static List<Edge> OrderEdgeCandidatesForSelectByRayAnchor(IEnumerable<Edge> candidates)
        {
            return candidates
                .Select(e =>
                {
                    if (e == null || !TryGetEdgeLineEndpointsModel(e, out _, out _, out var len))
                        return (e: (Edge)null, len: 0.0);
                    return (e, len);
                })
                .Where(x => x.e != null && x.len > 1e-6)
                .OrderByDescending(x => x.len)
                .Select(x => x.e)
                .ToList();
        }

        /// <summary>
        /// 两侧候选棱在视图中均不可见：各棱限定在所属面上拾取后 AddDimension2（不建草图点）。
        /// </summary>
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
            out string failReason)
        {
            failReason = "";
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(edgeCandidatesA);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(edgeCandidatesB);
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
                    if (!TryGetEdgeMidpointModel(ea, out var midEa) || midEa == null ||
                        !TryGetEdgeMidpointModel(eb, out var midEb) || midEb == null)
                        continue;
                    if (!AreModelPointsPlausibleForHiddenFallback(midEa, midEb, expectedDistM, out var sepM))
                        continue;
                    rankedPairs.Add((ea, eb, Math.Abs(sepM - expectedDistM)));
                }
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            string? lastFail = null;
            foreach (var (ea, eb, _) in rankedPairs)
            {
                if (TryAddDimensionBetweenEdgesOnFaces(
                        swApp, swModel, view, faceA, ea, faceB, eb, expectedDistM, ref textStaggerM, out var oneFail))
                    return true;
                lastFail = oneFail;
                if (oneFail != null && oneFail.Contains("测量") && oneFail.Contains("不符"))
                    break;
            }

            failReason = lastFail ?? "面约束棱—棱均未成功";
            return false;
        }

        /// <summary>
        /// 一侧不可见、一侧可见：隐藏侧棱限定在 hiddenFace 上拾取；可见侧用 Select4 绑定工程图边（不盲目 SelectByRay）。
        /// </summary>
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
            bool allowEdgeOnInView = false)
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

            var ordered = OrderEdgeCandidatesForSelectByRayAnchor(hiddenFaceEdgeCandidates);
            if (ordered.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            var orderedVis = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, visibleDrawingEdges, expectedDistM, allowEdgeOnInView);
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

                if (!TryGetEdgeMidpointModel(modelEdge, out var modelMid) || modelMid == null)
                    continue;

                foreach (var visEdge in orderedVis)
                {
                    if (TryAddSketchPointToVisibleEdgeDimension(
                            swApp, swModel, view,
                            hiddenFace, modelEdge, modelMid,
                            visibleFace, visEdge, null,
                            expectedDistM,
                            ref textStaggerM, out var oneFail))
                        return true;
                    lastFail = oneFail;
                }
            }

            failReason = lastFail ?? "面约束点—边均未成功";
            return false;
        }

        /// <summary>两面各一条棱：拾取限定在各自面上，AddDimension2。</summary>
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
            string logTag = "面约束棱—棱")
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

            if (!TryGetEdgeMidpointModel(edgeA, out var midA) || midA == null)
            {
                failReason = "A棱中点无效";
                return false;
            }

            if (!TryGetEdgeMidpointModel(edgeB, out var midB) || midB == null)
            {
                failReason = "B棱中点无效";
                return false;
            }

            if (!AreModelPointsPlausibleForHiddenFallback(midA, midB, expectedDistM, out var midSepM))
            {
                failReason = $"棱中点距{midSepM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
                return false;
            }

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceA, edgeA, false, out failReason))
                    return false;

                if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceB, edgeB, true, out failReason))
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
                bool ok = FinalizeCreatedDimension(swModel, added, expectedDistM, logTag, x, y, out failReason);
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

        /// <summary>
        /// 节点内两内圆弧一级面「一级面间」：边—边失败后，用内圆柱弧中点与各二级面可见直边尝试草图点路径（与一级—二级不平行回退一致），不使用对侧一级面棱。
        /// 同一 <paramref name="node"/> 上同一二级面与内弧点的组合在 <paramref name="dimensionedPairs"/> 中只成功一次，避免与后续一级—二级内弧路径重复。
        /// </summary>
        static bool TryInnerArcMidpointToNodeSecondaryForInnerInnerPair(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] xformData,
            BendNode node,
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
                            swApp, swModel, view, node, faceA, secFace, visEdge2, modelEdge2, xformData, ref textStaggerM,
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

        /// <summary>
        /// 节点内「两内圆弧侧一级面」：边—边与「内弧中点—二级面边」分别记入 <paramref name="dimensionedPairs"/>（|边边| / |内弧点二级|），互不短路；两条路径各自能标则都标（每无序对最多 2 个尺寸）。
        /// </summary>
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

            var keyEdge = GetFacePairKey(faceA, faceB, "节点内一级面间|边边");
            var keyArc = GetFacePairKey(faceA, faceB, "节点内一级面间|内弧点二级");

            bool haveSecondary = node.SecondaryFaces != null && node.SecondaryFaces.Count > 0;
            var edgeCandidatesA = GetEdgesForInnerInnerDimension(faceA, axis, "一级面间A", swApp, view);
            var edgeCandidatesB = GetEdgesForInnerInnerDimension(faceB, axis, "一级面间B", swApp, view);
            PruneEdgesSharedWithOtherFace(edgeCandidatesA, faceB);
            PruneEdgesSharedWithOtherFace(edgeCandidatesB, faceA);
            bool anyInnerInnerEdgeA = edgeCandidatesA.Count > 0;
            bool anyInnerInnerEdgeB = edgeCandidatesB.Count > 0;

            bool wantEdge = !dimensionedPairs.Contains(keyEdge) && anyInnerInnerEdgeA && anyInnerInnerEdgeB;
            bool wantArc = !dimensionedPairs.Contains(keyArc) && haveSecondary;

            if (!wantEdge && !wantArc)
                return 0;

            if ((!anyInnerInnerEdgeA || !anyInnerInnerEdgeB) && !haveSecondary)
            {
                lastBlockReason = "一级面间一侧无与轴足够偏离的直边";
                AddReason(reasonStats, "节点内一级面间_一侧无可用直边", nodeCtx);
                return 0;
            }

            bool parallelOk =
                ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg);

            int count = 0;

            if (wantEdge)
            {
                if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                        swApp, swModel, view, faceA, faceB,
                        edgeCandidatesA, edgeCandidatesB, ref textStaggerM, out var edgeFail, out _,
                        allowHiddenPrimaryEdgeSketchFallback: true,
                        allowEdgeOnInView: true))
                {
                    dimensionedPairs.Add(keyEdge);
                    count++;
                    if (!parallelOk)
                    {
                        Console.WriteLine("节点内一级面间（独立）边—边已创建尺寸（两面不平行）");
                        AddReason(reasonStats, "节点内一级面间_配对成功_不平行两边", nodeCtx);
                    }
                    else
                    {
                        Console.WriteLine("节点内一级面间（独立）边—边已创建尺寸（两面平行）");
                        AddReason(reasonStats, "节点内一级面间_配对成功", nodeCtx);
                    }
                }
                else
                {
                    lastBlockReason = edgeFail;
                    if (!parallelOk)
                    {
                        Console.WriteLine($"节点内一级面间（独立）两面不平行，边—边标注未成功：{edgeFail}");
                    }
                    else
                    {
                        Console.WriteLine($"节点内一级面间（独立）两面平行，边—边标注未成功：{edgeFail}");
                        if (edgeFail == "一级面边不可见")
                            AddReason(reasonStats, "节点内一级面间_一级面边不可见", nodeCtx);
                        else if (edgeFail == "二级面边不可见")
                            AddReason(reasonStats, "节点内一级面间_对侧边不可见", nodeCtx);
                        else if (edgeFail == "两面夹角约90°不标注")
                            AddReason(reasonStats, "节点内一级面间_跳过两面夹角约90度", nodeCtx);
                        else if (edgeFail == "AddDimension2返回空")
                            AddReason(reasonStats, "节点内一级面间_AddDimension2返回空", nodeCtx);
                        else if (edgeFail == "尺寸放置点(图纸坐标)计算失败")
                            AddReason(reasonStats, "节点内一级面间_尺寸放置点计算失败", nodeCtx);
                        else
                            AddReason(reasonStats, $"节点内一级面间_边边标注失败({edgeFail})", nodeCtx);
                    }
                }
            }

            if (wantArc)
            {
                if (TryInnerArcMidpointToNodeSecondaryForInnerInnerPair(
                        swApp, swModel, view, xformData, node, faceA, faceB, axis, ref textStaggerM, dimensionedPairs,
                        out var arcDetail))
                {
                    dimensionedPairs.Add(keyArc);
                    count++;
                    Console.WriteLine(
                        parallelOk
                            ? "节点内一级面间（独立）内弧中点—二级面边已创建尺寸（与边—边独立，两面平行）"
                            : "节点内一级面间（独立）内弧中点—二级面边已创建尺寸（与边—边独立，两面不平行）");
                    AddReason(reasonStats, "节点内一级面间_配对成功_内弧中点二级边", nodeCtx);
                }
                else
                {
                    lastBlockReason = arcDetail;
                    if (!parallelOk)
                    {
                        Console.WriteLine($"节点内一级面间（独立）内弧中点—二级边标注未成功：{arcDetail}");
                        AddReason(reasonStats, $"节点内一级面间_不平行_内弧中点二级边失败({arcDetail})", nodeCtx);
                    }
                    else
                    {
                        Console.WriteLine($"节点内一级面间（独立）内弧中点—二级边标注未成功：{arcDetail}");
                        AddReason(reasonStats, $"节点内一级面间_平行_内弧中点二级边失败({arcDetail})", nodeCtx);
                    }
                }
            }

            return count;
        }

        static int ProcessBendNode(ISldWorks swApp, ModelDoc2 swModel, View view, double[] xformData, BendNode node, int nodeIndex, ref double textStaggerM, HashSet<string> dimensionedPairs, Dictionary<string, int> reasonStats)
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

            // 独立阶段：两内圆弧侧一级面「一级面间」每一对无序面单独处理，与一级—二级逻辑互不抢占
            var faces = firstLevelFaces;
            for (int ii = 0; ii < faces.Count; ii++)
            {
                var fa = faces[ii];
                var sA = (Surface)fa.GetSurface();
                if (!sA.IsPlane()) continue;

                bool faInner = node.InnerCylinderFace != null && FacesIntersect(fa, node.InnerCylinderFace);
                for (int jj = ii + 1; jj < faces.Count; jj++)
                {
                    var fb = faces[jj];
                    var sB = (Surface)fb.GetSurface();
                    if (!sB.IsPlane()) continue;

                    bool fbInner = node.InnerCylinderFace != null && FacesIntersect(fb, node.InnerCylinderFace);
                    if (!faInner || !fbInner) continue;
                    if (BendNodeIsAbout90Degrees(node)) continue;

                    var keyEdgeFf = GetFacePairKey(fa, fb, "节点内一级面间|边边");
                    var keyArcFf = GetFacePairKey(fa, fb, "节点内一级面间|内弧点二级");
                    if (dimensionedPairs.Contains(keyEdgeFf) && dimensionedPairs.Contains(keyArcFf)) continue;

                    double distFf = FaceToFaceDistance(fa, fb);
                    double maxRepDist = 0.05;
                    if (node.InnerCylinderFace != null &&
                        TryGetCylinderData(node.InnerCylinderFace, out _, out _, out var innerRad) &&
                        innerRad > 1e-9)
                        maxRepDist = Math.Max(InnerInnerPairDistFloorM, innerRad * InnerInnerPairDistPerInnerRadius);
                    if (distFf > maxRepDist) continue;

                    ExitDrawingSketchIfActive(swModel);
                    Console.WriteLine(
                        $"节点内一级面间配对（独立）：面积A = {fa.GetArea() * 1000000:F2} mm^2, 面积B = {fb.GetArea() * 1000000:F2} mm^2, 距离 = {distFf * 1000:F2} mm");

                    dimensionCount += TryDimensionNodeInnerInnerFirstLevelPair(
                        swApp, swModel, view, xformData, node, fa, fb, axis, ref textStaggerM, nodeCtx, reasonStats,
                        dimensionedPairs, out _);
                }
            }

            foreach (var firstFace in firstLevelFaces)
            {
                ExitDrawingSketchIfActive(swModel);
                // 90°：仅外圆柱来源一级面参与一级—二级；非 90° 内外一级面均可（内一级面间见独立阶段）。
                if (BendNodeIsAbout90Degrees(node) && !IsOuterCylinderFirstLevelFace(node, firstFace))
                    continue;

                var s1 = (Surface)firstFace.GetSurface();
                if (!s1.IsPlane()) continue;

                // 为当前一级面生成候选（仅一级—二级）；两内圆弧一级面间已在节点开头独立阶段处理。排序：二级远者优先。
                var candidates = new List<(Face secFace, string level, string pairKey, double dist, Face sourceFirstFace)>();
                foreach (var item in secondaryFaces)
                {
                    if (item.sourceFirstFace == firstFace) continue;
                    var secFace = item.face;
                    if (secFace == firstFace) continue;
                    if (FacesIntersect(firstFace, secFace)) continue;
                    if (!((Surface)secFace.GetSurface()).IsPlane()) continue;

                    var pairKey = GetFacePairKey(firstFace, secFace, item.level);
                    if (dimensionedPairs.Contains(pairKey))
                    {
                        Console.WriteLine($"跳过已标注组合：一级面面积 = {firstFace.GetArea() * 1000000:F2} mm^2, {item.level}面积 = {secFace.GetArea() * 1000000:F2} mm^2");
                        AddReason(reasonStats, "节点内_跳过已标注组合", nodeCtx);
                        continue;
                    }

                    double dist = FaceToFaceDistance(firstFace, secFace);
                    candidates.Add((secFace, item.level, pairKey, dist, item.sourceFirstFace));
                }

                if (candidates.Count == 0)
                {
                    AddReason(reasonStats, "节点内_无候选配对", nodeCtx);
                    continue;
                }
                candidates.Sort(CompareNodeDimensionCandidates);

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

                    ExitDrawingSketchIfActive(swModel);
                    Console.WriteLine($"节点内配对尝试：一级面面积 = {firstFace.GetArea() * 1000000:F2} mm^2, {cand.level}面积 = {cand.secFace.GetArea() * 1000000:F2} mm^2, 距离 = {cand.dist * 1000:F2} mm");

                    // 标注 - 一级面 + 匹配二级面；仅用各面上非公共棱（交界棱与面距无关，易误拾取）
                    bool allowEdgeOnInView = BendNodeAllowsInnerArcCenterSketchDimensions(node);
                    var edgeCandidates1 = GetEdgesForDimension(firstFace, axis, "一级面", false, swApp, view, allowEdgeOnInView);
                    var edgeCandidates2 = GetEdgesForDimension(cand.secFace, axis, cand.level, false, swApp, view, allowEdgeOnInView);
                    LogExcludedSharedEdgesBetweenFaces(
                        swApp, view, firstFace, cand.secFace, edgeCandidates1, edgeCandidates2);
                    bool parallelOk =
                        ArePlanesParallelWithinTolerance(firstFace, cand.secFace, ParallelPlaneToleranceDeg);
                    bool bend90 = BendNodeIsAbout90Degrees(node);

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
                                swApp, swModel, view, node, firstFace, cand,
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

                    if (!TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                            swApp, swModel, view, firstFace, cand.secFace,
                            edgeCandidates1, edgeCandidates2, ref textStaggerM, out var edgeFailPar,
                            out var usedSketchFallback,
                            allowHiddenPrimaryEdgeSketchFallback: true,
                            nodeForCoplanarLevel1: node,
                            allowEdgeOnInView: allowEdgeOnInView))
                    {
                        Console.WriteLine($"节点内 SelectByRay 回退未成功：{edgeFailPar}");
                        AddReason(reasonStats, $"节点内_SelectByRay回退失败({edgeFailPar})", nodeCtx);

                        string? arcPtFail = null;
                        string? facePtFbFail = null;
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
                                swApp, swModel, view, node, firstFace, cand,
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
                        Console.WriteLine("节点内配对成功：已用棱中点 SelectByRay 创建尺寸（视图中无可见边或边—边失败）");
                        AddReason(reasonStats, "节点内_配对成功_SelectByRay", nodeCtx);
                    }
                    else
                    {
                        Console.WriteLine("节点内配对成功：已创建尺寸");
                        AddReason(reasonStats, "节点内_配对成功", nodeCtx);
                    }

                    break;
                }

                if (!placed)
                {
                    Console.WriteLine($"节点内配对失败：一级面面积 = {firstFace.GetArea() * 1000000:F2} mm^2，所有候选均不可标注");
                    var tail = lastBlockReason ?? (candidates.Count == 0 ? "无候选" : "未知");
                    AddReason(reasonStats, $"节点内_配对失败(全部候选未通过·末次:{tail})", nodeCtx);
                }
            }

            return dimensionCount;
        }

        static int ProcessGraphEdges(ISldWorks swApp, ModelDoc2 swModel, View view, double[] xformData, List<BendNode> nodes, List<BendEdge> edges, ref double textStaggerM, HashSet<string> dimensionedPairs, Dictionary<string, int> reasonStats)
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

                // 节点间规则：完全跳过连接面，只处理两节点外圆柱来源一级面中的非连接面配对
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

                        double dist = FaceToFaceDistance(faceA, faceB);
                        pairCandidates.Add((faceA, faceB, pairKey, dist));
                    }
                }

                if (pairCandidates.Count == 0)
                {
                    Console.WriteLine($"节点间未找到可标注的外圆柱非连接面配对：NodeA={edge.NodeA}, NodeB={edge.NodeB}");
                    AddReason(reasonStats, "节点间_无可标注面配对", edgeCtx);
                    continue;
                }

                pairCandidates.Sort((a, b) => a.dist.CompareTo(b.dist));
                bool placed = false;
                string? lastInterFail = null;
                foreach (var candidate in pairCandidates)
                {
                    var areaA = candidate.faceA.GetArea() * 1000000;
                    var areaB = candidate.faceB.GetArea() * 1000000;
                    Console.WriteLine(
                        $"节点间配对尝试：NodeA={edge.NodeA}, NodeB={edge.NodeB}, A面积={areaA:F2} mm^2, B面积={areaB:F2} mm^2, 距离={candidate.dist * 1000:F2} mm");

                    bool allowEdgeOnInter = !BendNodeIsAbout90Degrees(nodes[edge.NodeA]) ||
                                            !BendNodeIsAbout90Degrees(nodes[edge.NodeB]);
                    if (!TryAddDimension(swApp, swModel, view, xformData, candidate.faceA, candidate.faceB, axisA, "节点间外圆柱非连接一级面", ref textStaggerM, out var failReason, allowEdgeOnInter))
                    {
                        lastInterFail = failReason;
                        AddReason(reasonStats, $"节点间_{failReason}", edgeCtx);
                        continue;
                    }

                    dimensionedPairs.Add(candidate.pairKey);
                    dimensionCount++;
                    placed = true;
                    AddReason(reasonStats, "节点间_配对成功", edgeCtx);
                    Console.WriteLine(
                        $"节点间配对成功：NodeA={edge.NodeA}, NodeB={edge.NodeB}, A面积={areaA:F2} mm^2, B面积={areaB:F2} mm^2");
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

        /// <summary>
        /// 若两节点外圆柱来源一级面中，存在任一「非连接、不相交」配对且两面法向在容差内平行，则视为可用边边标注几何，不应再走内弧中点点距。
        /// </summary>
        static bool GraphEdgeHasParallelOuterNonConnectFirstFacePair(BendEdge edge, List<BendNode> nodes)
        {
            var connectedFaceA = edge.ConnectedFirstFaceA;
            var connectedFaceB = edge.ConnectedFirstFaceB;
            if (connectedFaceA == null || connectedFaceB == null) return false;

            var nodeAOuterFaces = nodes[edge.NodeA].OuterFirstLevelFaces;
            var nodeBOuterFaces = nodes[edge.NodeB].OuterFirstLevelFaces;
            if (nodeAOuterFaces.Count == 0 || nodeBOuterFaces.Count == 0) return false;

            foreach (var faceA in nodeAOuterFaces)
            {
                if (IsSameFace(faceA, connectedFaceA)) continue;
                foreach (var faceB in nodeBOuterFaces)
                {
                    if (IsSameFace(faceB, connectedFaceB)) continue;
                    if (IsSameFace(faceA, faceB)) continue;
                    if (FacesIntersect(faceA, faceB)) continue;

                    if (ArePlanesParallelWithinTolerance(faceA, faceB, ParallelPlaneToleranceDeg))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 图边相连的两折弯：仅当两侧外圆柱一级面不存在「可标注的平行面配对」时（与节点间边边路径互斥），才在同一视图草图建两侧内圆弧中点并标两点距离（与节点内「点+边」一致：退出草图后按坐标重找 SketchPoint 再选）。
        /// </summary>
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

                if (GraphEdgeHasParallelOuterNonConnectFirstFacePair(edge, nodes))
                {
                    AddReason(reasonStats, "节点间内弧中点_外圆柱一级面存在平行对跳过画点", edgeCtx);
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

        /// <summary>内圆柱面上与折弯轮廓相关的圆弧边：排除近整圆（拓扑缝），避免用其参数中点误标到非折弯弧位置。</summary>
        const double InnerBendArcSkipNearFullCircleFactor = 0.92;

        /// <summary>
        /// 内圆柱面上与内半径一致的圆/圆弧边中，在「非近整圆」的边里取参数跨度最大的一条（通常为折弯轮廓弧），
        /// 用曲线参数中点 <see cref="Curve.Evaluate"/> 得到弧线上的中点（非圆心）。
        /// 不再使用圆柱轴向带中点作后备：该点不在折弯内圆弧上，会导致多标一个「非弧中点」。
        /// </summary>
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

        /// <summary>
        /// 将零件模型空间点变到「当前工程图视图草图」局部坐标：先 IView.ModelToViewTransform（模型→图纸/视图在图纸上的位置），
        /// 再 ISketch.ModelToSketchTransform（图纸上的视图区域→该视图草图局部）。仅用第一步时 CreatePoint 会偏位。
        /// </summary>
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

        /// <summary>仍在编辑视图草图时解析刚 CreatePoint 的点：优先 API 返回值，其次枚举（退出后 GetSketchPoints 常为空）。</summary>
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

        /// <summary>视图草图局部坐标 → 零件模型坐标（与 TryModelPointToDrawingViewSketchLocal 互逆）。</summary>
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

        /// <summary>
        /// 在视图草图点中选取「本轮新建」或「模型位置与目标一致」的点；避免误选视图自带投影/一级面边端点（仅用草图距离最近会错）。
        /// </summary>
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

        /// <summary>
        /// 用 CreatePoint 时传入的草图局部坐标匹配点（与 TrySketchLocalToModelPoint 逆变换解耦，避免「点画对但模型校验失败」）。
        /// </summary>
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

        /// <summary>退出草图后解析新建点：优先草图坐标，其次模型坐标匹配，最后放宽指纹再试草图坐标。</summary>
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

        /// <summary>工程图视图草图上的点：用 <see cref="SketchPoint.Select4"/>，不能强转为 <see cref="Entity"/>（E_NOINTERFACE）。</summary>
        static void SelectSketchPointInView(SketchPoint sp, bool append, SelectData selData)
        {
            sp.Select4(append, selData);
        }

        /// <summary>模型空间两点 SelectByRay 拾取后 AddDimension2（不建草图点）。</summary>
        static bool TryCreateTwoSketchPointsThenPointToPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            double[] modelA,
            double[] modelB,
            ref double textStaggerM,
            out string failReason)
        {
            failReason = "";
            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectModelPointByRayInDrawing(swModel, swApp, view, modelA, false, out failReason))
                    return false;

                if (!TrySelectModelPointByRayInDrawing(swModel, swApp, view, modelB, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, modelA, modelB, ref textStaggerM, out var x, out var y))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                swModel.ClearSelection2(true);
                if (added == null)
                {
                    failReason = "AddDimension2返回空";
                    return false;
                }

                LogCreatedDisplayDimension(added, "SelectByRay 双点", x, y);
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

        static string GetInnerArcSecondaryAttemptKey(Face? innerCylinderFace, Face? secondaryFace) =>
            innerCylinderFace != null && secondaryFace != null
                ? GetFacePairKey(innerCylinderFace, secondaryFace, InnerArcPointSecondaryDedupeLevel) + BendDimAttemptedPairSuffix
                : "";

        static string GetFirstSecondaryFacePointAttemptKey(Face firstFace, Face secFace) =>
            GetFacePairKey(firstFace, secFace, FirstSecondaryFacePointDedupeLevel) + BendDimAttemptedPairSuffix;

        /// <summary>
        /// 非 90°、两面不平行：在两面代表点（视图中退化为点/边线时）SelectByRay 拾取后标面距，不绑内弧中点与短边。
        /// </summary>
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
            var pa = GetFaceRepresentativePoint(firstFace);
            var pb = GetFaceRepresentativePoint(secFace);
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

        /// <summary>
        /// 一级—二级（非 90°）：内弧中心草图点 + 二级面可见直边。两面不平行，或边—边失败时的回退。
        /// </summary>
        static bool TryNodeInnerFirstSecondaryInnerArcPointDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
            Face firstFace,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) cand,
            List<Edge> edgeCandidates2,
            double[] xformData,
            ref double textStaggerM,
            HashSet<string> dimensionedPairs,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace)> secondaryFaces,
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
                swApp, swModel, view, node, firstFace, cand.secFace, visEdge2, modelEdge2Fallback, xformData, ref textStaggerM, out failDetail);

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

        /// <summary>
        /// 隐藏侧：棱限定在 hiddenFace 上拾取（可见则 Select4，否则面法向偏移 SelectByRay）；
        /// 可见侧：工程图边 Select4；无可见边时可用 <paramref name="visibleFaceModelEdge"/> 在所属面上 SelectByRay（非 90° 边线棱）。
        /// </summary>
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
            string logTag = "面约束点—边")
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
                if (!TryGetEdgeMidpointModel(visibleDrawingEdge, out visMid) || visMid == null)
                {
                    failReason = "可见边中点无效";
                    return false;
                }
            }
            else if (!TryGetEdgeMidpointModel(visibleFaceModelEdge, out visMid) || visMid == null)
            {
                failReason = "边线棱中点无效";
                return false;
            }

            var leaderA = modelAnchor;
            if (hiddenModelEdge != null &&
                TryGetEdgeMidpointModel(hiddenModelEdge, out var hiddenMid) &&
                hiddenMid != null)
                leaderA = hiddenMid;

            if (!AreModelPointsPlausibleForHiddenFallback(leaderA, visMid, expectedDistM, out var anchorSepM))
            {
                failReason = $"锚点距{anchorSepM * 1000:F1}mm与期望{expectedDistM * 1000:F1}mm不符";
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
                if (!FinalizeCreatedDimension(swModel, addedDimension, expectedDistM, logTag, x, y, out failReason))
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

        /// <summary>
        /// 两面不平行时：在视图草图中建「内圆弧中点」，再与二级可见边标注。
        /// </summary>
        static bool TryAddInnerArcCenterPointToSecondaryEdgeDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            BendNode node,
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

            double expectedDistM = FaceToFaceDistance(node.InnerCylinderFace, secondaryFace);
            return TryAddSketchPointToVisibleEdgeDimension(
                swApp, swModel, view,
                node.InnerCylinderFace, null, modelCenter,
                secondaryFace, visEdge2, modelEdge2OnSecondary,
                expectedDistM,
                ref textStaggerM, out failReason,
                logTag: "内弧中点—二级边");
        }

        static bool TryAddDimension(ISldWorks swApp, ModelDoc2 swModel, View view, double[] xformData, Face face1, Face face2, double[] axis, string level, ref double textStaggerM, out string failReason, bool allowEdgeOnInView = false)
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

            var edgeCandidates1 = GetEdgesForDimension(face1, axis, "一级面", false, swApp, view, allowEdgeOnInView);
            var edgeCandidates2 = GetEdgesForDimension(face2, axis, level, false, swApp, view, allowEdgeOnInView);
            PruneEdgesSharedWithOtherFace(edgeCandidates1, face2);
            PruneEdgesSharedWithOtherFace(edgeCandidates2, face1);
            if (edgeCandidates1.Count == 0 || edgeCandidates2.Count == 0)
            {
                failReason = edgeCandidates1.Count == 0 ? "一级面无可用直边" : "二级面无可用直边";
                return false;
            }

            if (IsAbout90DegreesBetweenPlanes(face1, face2, RightAngleSkipToleranceDeg))
            {
                failReason = "两面夹角约90°不标注";
                return false;
            }

            if (TryAddEdgeEdgeDrawingDimensionBetweenFaces(
                    swApp, swModel, view, face1, face2,
                    edgeCandidates1, edgeCandidates2, ref textStaggerM, out failReason, out _,
                    allowEdgeOnInView: allowEdgeOnInView))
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

        /// <summary>
        /// 去掉「 · 」后的折弯/边上下文，用于汇总行与「原因类型」一致时的合计。
        /// </summary>
        static string ReasonBaseKey(string fullKey)
        {
            const string sep = " · ";
            int i = fullKey.IndexOf(sep, StringComparison.Ordinal);
            return i < 0 ? fullKey : fullKey.Substring(0, i);
        }

        /// <summary>
        /// 与 bend_graph.json 相同：当前加载的插件 DLL 所在目录（SolidWorks 可能未从 bin\Debug 加载）。
        /// </summary>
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

        static bool EdgeIsAdjacentToFace(Edge? edge, Face? face)
        {
            if (edge == null || face == null) return false;
            foreach (Face adj in (object[])edge.GetTwoAdjacentFaces())
            {
                if (IsSameFace(adj, face)) return true;
            }

            return false;
        }

        /// <summary>工程图视图中用 Select4 选中已知可见边（不经过盲目 SelectByRay）。</summary>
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

        /// <summary>棱属于 hostFace 时优先 Select4 其可见边；否则在 hostFace 法向偏移后用 SelectByRay。</summary>
        static bool TrySelectEdgeOnFaceForDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face hostFace,
            Edge modelEdge,
            bool append,
            out string failDetail)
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

        /// <summary>视图中为边线/点的棱：用端点与中点依次 SelectByRay（轮廓角点比中点更易拾取）。</summary>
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
            if (!TryGetEdgeLineEndpointsModel(modelEdge, out var p0, out var p1, out _))
            {
                failDetail = "棱端点无效";
                return false;
            }

            var candidates = new List<double[]>();
            if (p0 != null) candidates.Add(p0);
            if (p1 != null) candidates.Add(p1);
            if (TryGetEdgeMidpointModel(modelEdge, out var mid) && mid != null)
                candidates.Add(mid);
            var fp = GetFaceRepresentativePoint(hostFace);
            if (fp != null)
                candidates.Add(fp);

            string? lastFail = null;
            bool first = true;
            foreach (var pt in candidates)
            {
                if (TrySelectModelPointByRayInDrawing(
                        drawingDoc, swApp, view, pt, append && !first, out var oneFail, logFailures: false))
                {
                    failDetail = "";
                    return true;
                }

                lastFail = oneFail;
                first = false;
            }

            failDetail = lastFail ?? "边线棱端点SelectByRay均未成功";
            return false;
        }

        /// <summary>先 Z=0 射线；非边线棱再试面法向微偏移，避免拾到折弯对面一级面。</summary>
        static bool TrySelectModelPointOnFaceByRay(
            ModelDoc2 drawingDoc,
            ISldWorks swApp,
            View view,
            double[] model3,
            Face hostFace,
            bool append,
            out string failDetail)
        {
            if (TrySelectModelPointByRayInDrawing(drawingDoc, swApp, view, model3, append, out failDetail))
                return true;

            if (!TryGetPlaneUnitNormal(hostFace, out var nx, out var ny, out var nz))
                return false;

            double[] pos = {
                model3[0] + nx * BendDimFaceRayNormalBiasM,
                model3[1] + ny * BendDimFaceRayNormalBiasM,
                model3[2] + nz * BendDimFaceRayNormalBiasM };
            if (TrySelectModelPointByRayInDrawing(drawingDoc, swApp, view, pos, append, out failDetail, logFailures: false))
                return true;

            double[] neg = {
                model3[0] - nx * BendDimFaceRayNormalBiasM,
                model3[1] - ny * BendDimFaceRayNormalBiasM,
                model3[2] - nz * BendDimFaceRayNormalBiasM };
            return TrySelectModelPointByRayInDrawing(drawingDoc, swApp, view, neg, append, out failDetail);
        }

        static bool IsOuterCylinderFirstLevelFace(BendNode node, Face face)
        {
            if (face == null || node.OuterFirstLevelFaces == null) return false;
            foreach (var f in node.OuterFirstLevelFaces)
            {
                if (IsSameFace(f, face)) return true;
            }

            return false;
        }

        static double FaceToFaceDistance(Face faceA, Face faceB)
        {
            var pa = GetFaceRepresentativePoint(faceA);
            var pb = GetFaceRepresentativePoint(faceB);
            if (pa == null || pb == null) return 0;
            return Distance3D(pa, pb);
        }

        /// <summary>节点内一级—二级候选排序：距离远者优先便于排版（一级面间已不在此列表，见 ProcessBendNode 独立阶段）。</summary>
        static int CompareNodeDimensionCandidates(
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) a,
            (Face secFace, string level, string pairKey, double dist, Face sourceFirstFace) b)
        {
            bool aFf = a.level == "一级面间";
            bool bFf = b.level == "一级面间";
            if (aFf != bFf)
                return aFf ? 1 : -1;
            if (!aFf)
                return b.dist.CompareTo(a.dist);
            return a.dist.CompareTo(b.dist);
        }

        /// <summary>
        /// 外圆柱一级面是否与内圆柱相邻（内圆弧侧一级面）。
        /// </summary>
        static bool IsInnerCylinderAdjacentFirstLevel(BendNode node, Face firstLevelFace) =>
            node.InnerCylinderFace != null && FacesIntersect(firstLevelFace, node.InnerCylinderFace);

        /// <summary>
        /// 若另一外圆柱一级面已与「来自不同内圆弧一级面」的二级面完成边—边一级—二级标注（且该二级面未再走内弧点路径），
        /// 则当前外一级面与对侧二级面不再走内弧中点—边，避免与对称侧已标尺寸重复。
        /// </summary>
        static bool ShouldSkipInnerArcBecauseMirrorOuterHasEdgeEdgeFirstSecondary(
            BendNode node,
            Face currentOuterFirst,
            Face currentCandSourceInner,
            List<Face> firstLevelFaces,
            List<(Face face, string level, Face sourceFirstFace)> secondaryFaces,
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

        /// <summary>
        /// 折弯主圆柱轴线是否垂直于当前工程图视图所在平面（与视线/投影方向平行）。
        /// 与 <see cref="GetPlacement"/> 一致：取 <see cref="View.ModelToViewTransform"/> 旋转子矩阵第三行作为视图平面法向在模型中的方向。
        /// </summary>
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

        /// <summary>
        /// 两内圆弧一级面边—边专用：只保留与折弯轴线**明显不平行**的直棱，并按与轴线夹角从「更接近垂直」优先排序（再按长度），避免优先选沿折弯方向的长边。
        /// </summary>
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
                if (!rankByVisibility && absCos > InnerInnerEdgeMaxAbsCosAxis)
                    continue;

                c.GetEndParams(out var t0, out var t1, out _, out _);
                double len = Math.Abs(t1 - t0);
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

        /// <summary>棱是否为两面交界的公共直线棱。</summary>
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

        /// <summary>从候选中移除与对侧面的公共棱，仅保留本面上非交界棱。</summary>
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

        /// <summary>两平面相交的公共直线棱（一级面—二级面交界，不参与标注候选）。</summary>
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

        /// <summary>
        /// 获取面上用于尺寸标注的直边候选。默认排除与折弯轴线平行的棱；传入 <paramref name="view"/> 时收集全部直线棱并按「能否匹配可见边」优先排序（适配展开图坐标与折叠 BREP 不一致）。
        /// </summary>
        static List<Edge> GetEdgesForDimension(
            Face face,
            double[] axis,
            string faceLevel = "",
            bool allowParallelEdges = false,
            ISldWorks swApp = null,
            View view = null,
            bool allowEdgeOnInView = false)
        {
            var candidates = new List<(Edge edge, double len, bool visible)>();
            bool rankByVisibility = swApp != null && view != null;
            bool includeParallelToAxis = allowParallelEdges || rankByVisibility;

            foreach (Edge e in (object[])face.GetEdges())
            {
                var c = (Curve)e.GetCurve();
                if (!c.IsLine()) continue;

                var lineParams = (double[])c.LineParams;
                var edgeDir = new[] { lineParams[3], lineParams[4], lineParams[5] };

                if (!includeParallelToAxis && IsParallel(edgeDir, axis))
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

            var result = candidates.Select(x => x.edge).ToList();
            if (rankByVisibility)
            {
                int before = result.Count;
                result = result.Where(e => IsEdgeUsableForDrawingDimensionAnchor(swApp, view, e, allowEdgeOnInView)).ToList();
                if (before > 0 && result.Count == 0)
                {
                    Console.WriteLine(allowEdgeOnInView
                        ? $"  {label}候选棱在视图中均为边线/点且无法匹配可见边，已排除"
                        : $"  {label}候选棱在视图中投影均为点(边线)，已排除，不可用于标注");
                }
            }

            return result;
        }

        /// <summary>
        /// 在视图中查找模型边对应的可见边：GetCorresponding → GetVisibleEntities → GetPolylines7 → 共线/图纸 XY 等回退。
        /// </summary>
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

        /// <summary>
        /// 极短直棱：展开图与 BREP 可有约 1～2mm 错层，严格端点失败时用「等长+同向+中点近」匹配可见边。
        /// </summary>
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

        /// <summary>
        /// 展开图：折叠 BREP 与视图可见边模型坐标常不一致，用 ModelToViewTransform 投影到图纸 XY 再匹配。
        /// </summary>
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

        /// <summary>展开图：图纸 XY 上等长、同向且中点接近即视为同一条棱（不强制端点重合，适配 Z 错层）。</summary>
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

        /// <summary>
        /// 折弯附近中等长度直棱：模型与展开图边长可差数毫米（用户口头的 21/23 mm 即约 22.94、23.94），
        /// 在严格等长失败后，用「同向 + 到对方直线距离 + 放宽长度差」匹配可见边。
        /// </summary>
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

        /// <summary>新一次折弯标注入口前可调用，使可见边调试计数归零。</summary>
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

        /// <summary>标注开始前构建 <see cref="GetPolylines7"/> 直线段缓存；着色视图无数据时临时切 HLV。</summary>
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

        /// <summary>
        /// <see cref="View.GetPolylines7"/> 并行 Edge[]：用模型空间端点匹配（勿用折线视图空间端点，与 BREP 差数百 mm）。
        /// </summary>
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

        /// <summary>工程图 API：折叠零件边 → 展开/视图边（优先于模型坐标比对）。</summary>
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

        /// <summary>
        /// FindVisibleEdge 失败时：打印当前视图全部可见直边（模型空间端点、长度），按长度降序取前若干条。
        /// </summary>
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

        /// <summary>
        /// 模型长棱在展开图中常被拆成多段较短可见边；严格等长匹配失败后，
        /// 取与模型棱共线且其投影落在模型线段上并有足够重叠的可见边（优先更长重叠）。
        /// </summary>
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

        /// <summary>FindVisibleEdge 用：比 SegmentsLikelyCoincident 更严的共线、等长与中点对齐。</summary>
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

        /// <summary>
        /// 解析工程图视图对应的钣金零件（零件图直接引用；装配图取可见组件中含折弯最多的零件）。
        /// </summary>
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

        /// <summary>
        /// 工程图展开视图引用平板配置时，在零件上切换到同一配置再取 BREP/折弯特征，避免模型边 Z 与视图可见边不一致。
        /// </summary>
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

        /// <summary>
        /// 使用零件文档全局明细注释文字格式，避免折弯注释被局部样式托管覆盖。
        /// </summary>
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

        /// <summary>
        /// 生成一对面的唯一标识键，用于防止重复标注
        /// 基于Face对象的引用生成唯一键，确保只有完全相同的物理面才会被去重
        /// </summary>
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
    