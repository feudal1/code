using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        /// <summary>折弯尺寸标注主流程：校验视图 → 建折弯图 → 节点间/节点内标注 → 汇总。</summary>
        public static void AddBendDimensions(ISldWorks swApp)
        {
            var swModel = (ModelDoc2)swApp.ActiveDoc;
            if (swModel == null) { Console.WriteLine("没有活动文档"); return; }

            var swSelMgr = (SelectionMgr)swModel.SelectionManager;
            if (swSelMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
            { Console.WriteLine("请先选择一个视图"); return; }

            var debugView = (View)swSelMgr.GetSelectedObject(1);
            AddBendDimensionsForView(swApp, swModel, debugView);
        }

        /// <summary>对指定视图执行 1016 标折弯尺寸（newdrw 等自动化出图调用，无需预先选中视图）。返回成功标注的尺寸个数。</summary>
        /// <param name="lightweightAutomation">true 时跳过 JSON/PNG/SVG 导出等调试产物，减少切换视图卡顿。</param>
        public static int runForView(SldWorks swApp, ModelDoc2 drawingModel, View view, bool lightweightAutomation = false)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (swApp == null || drawingModel == null || view == null)
            {
                Console.WriteLine("[benddim] 参数无效，跳过折弯尺寸标注。");
                return 0;
            }

            // 自动化/热重载转发入口：不再重复 stale slot 检测，避免旧 core 转发时无限递归
            int result = AddBendDimensionsForViewCore(swApp, drawingModel, view, lightweightAutomation);
            sw.Stop();
            Console.WriteLine($"[benddim] runForView 完成，视图={view.Name}，尺寸={result}，耗时={sw.ElapsedMilliseconds}ms");
            return result;
        }

        static void AddBendDimensionsForView(ISldWorks swApp, ModelDoc2 swModel, View debugView)
        {
            if (!TryEnsureFreshCoreForBendDim(swApp, swModel, debugView, out var coreMsg))
            {
                Console.WriteLine("[benddim] 中止: " + coreMsg);
                return;
            }

            AddBendDimensionsForViewCore(swApp, swModel, debugView);
        }

        /// <summary>
        /// 折弯标注设计约束（入口必读，禁止再加固定 mm 上限带）：
        /// <list type="bullet">
        /// <item>面距：BREP 分解 Pick + 测量容差；仅 max(0.75×板厚, 0.8 mm) 作噪声下限，无 mm 上限。</item>
        /// <item>线—线：以 ExpectedFaceDistM / 锚点线距容差匹配棱对，禁止用「腿长≥N mm」「台阶深≤N mm」等假想带剔除。</item>
        /// <item>可保留：角度容差、SelectByRay/可见边几何容差、AddDimension2 实测偏差、重复测量分桶。</item>
        /// <item>禁止新增：业务尺寸的固定 mm 上限/带宽常量（见 benddim_rule.md「设计约束」）。</item>
        /// </list>
        /// </summary>
        static int AddBendDimensionsForViewCore(ISldWorks swApp, ModelDoc2 swModel, View debugView, bool lightweightAutomation = false)
        {
            if (IsRunningStaleCoreSlot(out string staleDetail))
            {
                Console.WriteLine(staleDetail);
                Console.WriteLine(
                    "[benddim] 拒绝在旧 core 执行标注；请完全退出 SolidWorks 后重开，或执行 reload_plugin 后再点一次。");
                return 0;
            }

            bool restoreInputDimValOnCreate = false;
            bool prevInputDimValOnCreate = false;
            bool prevCommandInProgress = false;
            bool restoreCommandInProgress = false;
            int totalDimensions = 0;
            try
            {
                if (debugView == null)
                {
                    Console.WriteLine("[benddim] 视图为空。");
                    return 0;
                }

                // 从工程图视图解析钣金零件及装配作用域组件
                if (!TryResolvePartModelForBendDim(debugView, out var partModel, out var viewScopeComponent, out var resolveFail))
                {
                    Console.WriteLine(resolveFail);
                    return 0;
                }

                // 转为 PartDoc，供 GetBodies2 遍历实体与折弯特征
                if (!TryGetPartDocFromModel(partModel, out var partDoc))
                {
                    Console.WriteLine("无法将引用模型作为零件文档访问（GetBodies2）");
                    return 0;
                }

                // 重置本命令可见边调试 dump 计数
                ResetBendDimVisibleEdgeDebugDumpCount();
                // 清空 SelectByRay 调试探针
                ResetBendDimSelectByRayDebug();
                // 清空非平行边中点调试锚点
                ResetBendDimNonParallelEdgeMidpointDebug();
                // 清空面棱中点调试探针
                ResetBendDimFaceEdgeMidpointDebug();
                _bendDimAngleAnchorDebugPoints = new List<(double[] model, string tag)>();
                _bendDimAngleLeaderDebugEntries = new List<BendDimAngleLeaderDebugEntry>();
                _placedMeasureValueBuckets = new HashSet<int>();
                _interNodeAttemptedMeasures = new List<(double distM, double areaAMm2, double areaBMm2)>();
                _bendDimLeaderPlacementMarks = new List<BendDimLeaderPlacementMark>();
                _interNodePlacedFacePairKeys = new HashSet<string>();
                _placedNodeInternalNormalPositionPairKeys = new HashSet<string>();
                if (!BendDimSelectByRayOnly)
                    PrepareViewPolylineCacheForBendDim(debugView);
                // 统一工程图尺寸字高（须在 drawingModel 上设置，零件文档偏好不影响 AddDimension2）
                ApplyDrawingDimensionTextHeight(swModel);
                // 解析跨折弯台阶最小间距阈值
                ResolveCrossBendStepMinDistM(partModel);

                prevInputDimValOnCreate = swApp.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
                swApp.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate, false);
                restoreInputDimValOnCreate = true;

                prevCommandInProgress = swApp.CommandInProgress;
                swApp.CommandInProgress = true;
                restoreCommandInProgress = true;

                var xformData = (double[])debugView.ModelToViewTransform.ArrayData;
                ResetBendDimFaceViewState(xformData);

                // 退出可能残留的草图编辑，避免后续 AddDimension2 失败
                ExitDrawingSketchIfActive(swModel);

                int count = 0;
                totalDimensions = 0;
                BendDimPerpStaggerState textStaggerM = default;
                var reasonStats = new Dictionary<string, int>();

                // 全局已标注面组合集合，用于跨折弯去重
                var dimensionedPairs = new HashSet<string>();
                // 节点间成功标注：按折弯节点记录本节点被占用的外一级面（不阻塞其它折弯上的同名面积面）
                var interNodeUsedOuterFirstByNode = new Dictionary<int, HashSet<Face>>();
                var interNodeFaceReservations = new List<BendDimInterNodeFaceReservation>();
                var bendNodes = new List<BendNode>();

                // 临时切换到视图引用配置，保证展开图坐标与工程图一致
                using (ActivateViewReferencedPartConfiguration(partModel, debugView, viewScopeComponent))
                {
                    var scopedNames = TryGetViewScopedBodyNames(debugView);
                    if (scopedNames.Count > 0)
                    {
                        Console.WriteLine(
                            $"[benddim] 视图已限定实体：{string.Join("、", scopedNames)}，仅扫描这些实体的折弯。");
                    }

                    // 遍历 Body 的特征找折弯（须与工程图视图同一引用配置，否则展开图坐标对不上）
                    foreach (Body2 body in EnumerateBendDimTargetBodies(debugView, partDoc))
                    {
                        BendDimThrowIfCancelRequested("折弯图构建");

                        foreach (Feature feat in (object[])body.GetFeatures())
                        {
                            var subFeat = (Feature)feat.GetFirstSubFeature();
                            while (subFeat != null)
                            {
                                BendDimThrowIfCancelRequested("折弯节点扫描");

                                // 识别线性钣金折弯子特征
                                if (IsLinearSheetMetalBendSubFeature(subFeat))
                                {
                                    BendDimLogVerbose("找到折弯特征" + subFeat.Name);
                                    try
                                    {
                                        // 从折弯子特征构建 BendNode（圆柱轴、一级/二级面等）
                                        var node = BuildBendNode(subFeat);
                                        if (node != null)
                                        {
                                            bendNodes.Add(node);
                                            if (node.SecondaryFaces.Count == 0)
                                                // 记录无二级面的节点
                                                AddReason(reasonStats, "节点构建_无可用二级面", subFeat.Name);
                                        }
                                        else
                                        {
                                            Console.WriteLine($"折弯特征 {subFeat.Name} 未构建出有效节点，已跳过");
                                            // 记录节点构建失败
                                            AddReason(reasonStats, "节点构建失败", subFeat.Name);
                                        }
                                    }
                                    catch (Exception ex) when (ex is not OperationCanceledException)
                                    {
                                        Console.WriteLine($"折弯特征 {subFeat.Name} 处理失败，已跳过: {ex.Message}");
                                        // 记录节点构建异常
                                        AddReason(reasonStats, "节点构建异常", subFeat.Name);
                                    }
                                }

                                subFeat = (Feature)subFeat.GetNextSubFeature();
                            }
                        }
                    }

                    // 按图邻接关系生成折弯边
                    var graphEdges = BuildBendEdges(bendNodes);
                    BuildCoaxialBendAxisGroupReps(bendNodes);
                    PruneCrossArcFirstLevelFromSecondaryFaces(bendNodes, graphEdges);
                    PopulateBendNodesFaceViewFrames(bendNodes);
                    Console.WriteLine($"折弯图构建完成：节点={bendNodes.Count}，边={graphEdges.Count}");
                    if (!lightweightAutomation)
                    {
                        SaveBendGraphAsJson(bendNodes, graphEdges);
                    }

                    if (BendDimDebugDrawFaceEdgeMidpoints)
                        // 调试：收集并在视图上绘制面棱中点
                        BendDimCollectFaceEdgeMidpointsDebug(swApp, debugView, xformData, bendNodes, graphEdges);

                    BendDimThrowIfCancelRequested("节点间标注前");

                    // 优先节点间（约 90° 外圆柱一级面—一级面）；占用按折弯节点记账，仅阻塞本节点内跨折弯一级—二级
                    totalDimensions += ProcessGraphEdges(
                        swApp, swModel, debugView, xformData, bendNodes, graphEdges, ref textStaggerM,
                        dimensionedPairs, interNodeUsedOuterFirstByNode, interNodeFaceReservations, reasonStats);
                    // 打印节点间外一级面占用汇总
                    PrintInterNodeOuterFirstReservationsSummary(interNodeFaceReservations, bendNodes);

                    for (int nodeIndex = 0; nodeIndex < bendNodes.Count; nodeIndex++)
                    {
                        BendDimThrowIfCancelRequested($"节点内标注 {nodeIndex + 1}/{bendNodes.Count}");

                        var node = bendNodes[nodeIndex];
                        try
                        {
                            // 逐节点标注（约 90° 内一级—二级/三级；非 90° 专用路径）
                            int dimCount = ProcessBendNode(
                                swApp, swModel, debugView, xformData, bendNodes, graphEdges, node, nodeIndex,
                                ref textStaggerM, dimensionedPairs, interNodeUsedOuterFirstByNode,
                                interNodeFaceReservations, reasonStats);
                            totalDimensions += dimCount;
                            if (dimCount > 0)
                                count++;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            string nodeName = node.BendFeature?.Name ?? "未知折弯";
                            Console.WriteLine($"折弯节点 {nodeName} 标注失败，已跳过: {ex.Message}");
                            // 记录节点内处理异常（含节点上下文）
                            AddReason(reasonStats, "节点内处理异常", FormatBendNodeContext(node, nodeIndex));
                        }
                    }

                    BendDimThrowIfCancelRequested("内弧中点标注前");

                    var graphArcMidKeys = new HashSet<string>();
                    // 图边内弧中点标注（非平行棱中点距）
                    totalDimensions += ProcessGraphEdgesInnerArcMidpointDimensions(
                        swApp, swModel, debugView, xformData, bendNodes, graphEdges,
                        ref textStaggerM, graphArcMidKeys, reasonStats);

                    Console.WriteLine($"标注完成，共 {totalDimensions} 个尺寸，涉及 {count}/{bendNodes.Count} 个折弯节点");
                    // 打印各跳过/失败原因统计
                    PrintReasonStats(reasonStats);

                    if (!lightweightAutomation)
                    {
                        SaveBendDimArtifactVisualizations(
                            swApp, debugView, bendNodes, graphEdges, interNodeFaceReservations,
                            drawingModel: swModel, partModel: partModel, dimensionCount: totalDimensions);
                    }
                } // ActivateViewReferencedPartConfiguration

                if (totalDimensions > 0)
                    ApplyViewDisplayDimensionTextHeight(swModel, debugView);

                Console.WriteLine($"[benddim] 视图[{debugView.Name}] 折弯尺寸标注完成，共 {totalDimensions} 个尺寸");
                return totalDimensions;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"错误: {ex.Message}");
                return 0;
            }
            finally
            {
                if (BendDimDebugDrawFaceEdgeMidpoints && swModel != null && debugView != null)
                    // 刷新面棱中点调试标记到视图
                    BendDimFlushFaceEdgeMidpointDebugMarkers(swApp, swModel, debugView);

                if (BendDimDebugDrawSelectByRayPoints && swModel != null && debugView != null)
                    // 刷新 SelectByRay 调试标记到视图
                    BendDimFlushSelectByRayDebugMarkers(swApp, swModel, debugView);

                if (BendDimDebugDrawNonParallelEdgeMidpoints && swModel != null && debugView != null)
                    // 刷新非平行边中点调试标记到视图
                    BendDimFlushNonParallelEdgeMidpointMarkers(swApp, swModel, debugView);

                if (BendDimDebugDrawAngleAnchorPoints && swModel != null && debugView != null)
                    // 刷新非90° 角度锚点十字标记到视图（A板棱中点/B折边弧中点/C内弧中点）
                    BendDimFlushAngleAnchorDebugMarkers(swApp, swModel, debugView);

                if (swModel != null)
                    // 再次退出草图，避免影响后续用户操作
                    ExitDrawingSketchIfActive(swModel);

                // 恢复视图显示模式（HLV 临时切换）
                RestoreViewPolylineDisplayModeIfNeeded();
                // 释放可见折线缓存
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

                if (restoreCommandInProgress)
                {
                    try
                    {
                        swApp.CommandInProgress = prevCommandInProgress;
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }

        }
    }
}
