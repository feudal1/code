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
            BendDimThrowIfCancelRequested("SelectByRay");
            try
            {
                bool ok = drawingDoc.Extension.SelectByRay(
                    x, y, z, dirX, dirY, dirZ, BendDimSelectByRayTolM, 1, append, 0, 0);
                if (!ok)
                    failDetail = $"SelectByRay返回false 图纸m({x:F6},{y:F6},{z:F6}) 方向({dirX:F3},{dirY:F3},{dirZ:F3})";

                if (debugModel3 != null &&
                    (BendDimDebugDrawSelectByRayPoints || BendDimExportSelectByRayVisualization))
                {
                    BendDimRecordSelectByRayProbe(
                        debugSwApp, debugView, debugModel3, x, y, z,
                        debugRayTag ?? "", ok, debugContext);
                }

                return ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failDetail = "SelectByRay异常: " + ex.Message;
                if (debugModel3 != null &&
                    (BendDimDebugDrawSelectByRayPoints || BendDimExportSelectByRayVisualization))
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

            // 3) 变换后 Z（不偏移射线起点）
            if (TrySelectByRayAtDocPoint(
                    drawingDoc, x, y, z, 0, 0, -1, append, out var f2,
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

        static bool TryGetEdgeVertexEndpointsModel(Edge edge, out double[] p0, out double[] p1)
        {
            p0 = p1 = Array.Empty<double>();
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
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>圆棱弧长（米）与端点；参数跨度按弧度 × 半径。</summary>
        static bool TryGetCircularEdgeSpanModel(Edge edge, out double[] p0, out double[] p1, out double arcLenM)
        {
            p0 = p1 = Array.Empty<double>();
            arcLenM = 0;
            try
            {
                var c = (Curve)edge.GetCurve();
                if (c == null || !c.IsCircle())
                    return false;
                if (!TryGetEdgeVertexEndpointsModel(edge, out p0, out p1))
                    return false;
                var cp = (double[])c.CircleParams;
                if (cp == null || cp.Length < 7)
                    return false;
                double r = Math.Abs(cp[6]);
                c.GetEndParams(out var t0, out var t1, out _, out _);
                arcLenM = r * Math.Abs(t1 - t0);
                return arcLenM > 1e-9;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetEdgeMidpointModel(Edge edge, out double[]? mid)
        {
            mid = null;
            try
            {
                var c = (Curve)edge.GetCurve();
                if (c != null && c.IsCircle())
                {
                    c.GetEndParams(out var t0, out var t1, out _, out _);
                    double tMid = (t0 + t1) * 0.5;
                    return TryCurveEvaluatePoint3D(c, tMid, out mid) && mid != null;
                }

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
                var c = (Curve)edge.GetCurve();
                if (c == null || !c.IsLine())
                    return false;

                if (!TryGetEdgeVertexEndpointsModel(edge, out p0, out p1))
                    return false;
                len = Distance3D(p0, p1);
                return len > 1e-9;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>直线取弦长端点；圆棱取顶点端点 + 弧长（供投影跨度/长度过滤）。</summary>
        static bool TryGetEdgeSpanEndpointsModel(Edge edge, out double[] p0, out double[] p1, out double lenM)
        {
            if (TryGetEdgeLineEndpointsModel(edge, out p0, out p1, out lenM))
                return true;
            return TryGetCircularEdgeSpanModel(edge, out p0, out p1, out lenM);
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
        static bool TryGetViewOutlineSheet(
            View view,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY)
        {
            minX = minY = maxX = maxY = 0;
            try
            {
                double[]? outline = view.GetOutline() as double[];
                if (outline == null || outline.Length < 4)
                    return false;

                minX = Math.Min(outline[0], outline[2]);
                maxX = Math.Max(outline[0], outline[2]);
                minY = Math.Min(outline[1], outline[3]);
                maxY = Math.Max(outline[1], outline[3]);
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetViewOutlineCenterSheet(View view, out double centerX, out double centerY)
        {
            centerX = centerY = 0;
            if (!TryGetViewOutlineSheet(view, out var minX, out var minY, out var maxX, out var maxY))
                return false;

            centerX = (minX + maxX) * 0.5;
            centerY = (minY + maxY) * 0.5;
            return true;
        }

        /// <summary>图纸单位方向接近坐标轴时吸附到纯 H/V，避免放置点斜移。</summary>
        static void SnapSheetUnitDirToAxisIfNear(ref double ux, ref double uy, double absCosTol = 0.98)
        {
            double ax = Math.Abs(ux);
            double ay = Math.Abs(uy);
            if (ax >= ay && ax >= absCosTol)
            {
                ux = ux >= 0 ? 1 : -1;
                uy = 0;
            }
            else if (ay >= absCosTol)
            {
                ux = 0;
                uy = uy >= 0 ? 1 : -1;
            }
        }

        /// <summary>
        /// 放置偏移方向 = 面法向（图纸投影）的垂直方向。
        /// 例：面法向≈X → 沿 ±Y 移；符号取相对包围框外偏一侧（偏下→往下）。
        /// </summary>
        static bool TryComputeLeaderOffsetDirPerpToFaceNormal(
            View view,
            double midSheetX,
            double midSheetY,
            double faceNormalSheetX,
            double faceNormalSheetY,
            out double dirX,
            out double dirY)
        {
            dirX = 0;
            dirY = -1;
            double nLen = Math.Sqrt(
                faceNormalSheetX * faceNormalSheetX + faceNormalSheetY * faceNormalSheetY);
            if (nLen < 1e-12)
                return false;

            // 面法向单位向量（图纸）——近轴时吸附，保证偏移纯垂直/水平
            double nx = faceNormalSheetX / nLen;
            double ny = faceNormalSheetY / nLen;
            SnapSheetUnitDirToAxisIfNear(ref nx, ref ny);
            // 垂直于面法向：(-ny, nx)；法向是 X 则垂向是 ±Y
            double px = -ny;
            double py = nx;

            // 包围框外偏偏好：中点相对框心的方向（偏下 preferY<0 → 选朝下的垂向）
            double preferX = 0;
            double preferY = -1;
            if (TryGetViewOutlineCenterSheet(view, out var cx, out var cy))
            {
                preferX = midSheetX - cx;
                preferY = midSheetY - cy;
                double pLen = Math.Sqrt(preferX * preferX + preferY * preferY);
                if (pLen < 1e-12)
                {
                    preferX = 0;
                    preferY = -1;
                }
                else
                {
                    preferX /= pLen;
                    preferY /= pLen;
                }
            }

            if (px * preferX + py * preferY < 0)
            {
                px = -px;
                py = -py;
            }

            dirX = px;
            dirY = py;
            return true;
        }

        static bool TryComputeLeaderMeasureNormal2D(
            double anchorAx,
            double anchorAy,
            double anchorBx,
            double anchorBy,
            BendDimLeaderHint? hint,
            out double normalX,
            out double normalY)
        {
            normalX = normalY = 0;
            double lineVx = anchorBx - anchorAx;
            double lineVy = anchorBy - anchorAy;
            double lineLen = Math.Sqrt(lineVx * lineVx + lineVy * lineVy);

            // 法向 = 折弯面法向（图纸投影），不是棱/线方向。
            // 放置偏移 = 垂直于该面法向（法向≈X → 沿 ±Y）。
            if (hint?.PreferPairNormalView == true &&
                hint.FaceA != null &&
                hint.FaceB != null &&
                TryComputeFacePairParallelMeasure(
                    hint.FaceA, hint.FaceB, hint.NodeA?.Axis ?? hint.NodeB?.Axis, out var measure) &&
                measure.PairNormalView.Length >= 3)
            {
                double pvx = measure.PairNormalView[0];
                double pvy = measure.PairNormalView[1];
                double inPlane = Math.Sqrt(pvx * pvx + pvy * pvy);
                if (inPlane > LeaderMeasureNormalMinInPlane)
                {
                    normalX = pvx / inPlane;
                    normalY = pvy / inPlane;
                    // 锚点连线仅用于校正符号（两平行面间距方向应与面法向同向）
                    if (lineLen > 1e-12 && lineVx * normalX + lineVy * normalY < 0)
                    {
                        normalX = -normalX;
                        normalY = -normalY;
                    }

                    SnapSheetUnitDirToAxisIfNear(ref normalX, ref normalY);
                    return true;
                }
            }

            Face? faceForNormal = hint?.FaceA ?? hint?.FaceB;
            var frame = faceForNormal != null ? GetOrCreateFaceViewFrame(faceForNormal) : null;
            if (frame?.NormalView.Length >= 3)
            {
                double fnx = frame.NormalView[0];
                double fny = frame.NormalView[1];
                double inPlane = Math.Sqrt(fnx * fnx + fny * fny);
                if (inPlane > LeaderMeasureNormalMinInPlane)
                {
                    normalX = fnx / inPlane;
                    normalY = fny / inPlane;
                    if (lineLen > 1e-12 && lineVx * normalX + lineVy * normalY < 0)
                    {
                        normalX = -normalX;
                        normalY = -normalY;
                    }

                    SnapSheetUnitDirToAxisIfNear(ref normalX, ref normalY);
                    return true;
                }
            }

            // 无面法向时：两锚点连线≈平行面间距方向（仍非法线棱方向）；切勿再用 ⊥(A→B)
            if (lineLen > 1e-12)
            {
                normalX = lineVx / lineLen;
                normalY = lineVy / lineLen;
                SnapSheetUnitDirToAxisIfNear(ref normalX, ref normalY);
                return true;
            }

            normalX = 0;
            normalY = 1;
            return true;
        }

        static bool TryGetLeaderReferenceSheetPoint(
            ISldWorks swApp,
            View view,
            double anchorMidX,
            double anchorMidY,
            BendDimLeaderHint? hint,
            out double refX,
            out double refY)
        {
            refX = refY = 0;

            if (hint?.RefModelPoint != null &&
                TryModelPointToSheetXY(swApp, view, hint.RefModelPoint, out refX, out refY))
                return true;

            BendNode? node = hint?.NodeA ?? hint?.NodeB;
            if (node != null &&
                TryGetBendArcMidpointModel(node, out var arcMid) &&
                arcMid != null &&
                TryModelPointToSheetXY(swApp, view, arcMid, out refX, out refY))
                return true;

            if (TryGetViewOutlineCenterSheet(view, out refX, out refY))
                return true;

            refX = anchorMidX;
            refY = anchorMidY;
            return true;
        }

        static bool TryGetDimensionLeaderSheetXYFromTwoModelPoints(
            ISldWorks swApp,
            View view,
            double[] modelA,
            double[] modelB,
            ref BendDimPerpStaggerState perpStagger,
            out double sheetX,
            out double sheetY,
            BendDimLeaderHint? hint = null,
            double[]? annotationLineDirectionModel = null,
            double[]? alternateAnnotationLineDirectionModel = null,
            bool offsetAlongAnnotationLine = false)
        {
            sheetX = sheetY = 0;
            if (!TryModelPointToSheetXY(swApp, view, modelA, out var ax, out var ay)) return false;
            if (!TryModelPointToSheetXY(swApp, view, modelB, out var bx, out var by)) return false;

            // 基点：两棱中点连线的中点（图纸坐标）
            double mx = (ax + bx) * 0.5;
            double my = (ay + by) * 0.5;

            var lineDirectionModel = annotationLineDirectionModel ?? new[]
            {
                modelB[0] - modelA[0],
                modelB[1] - modelA[1],
                modelB[2] - modelA[2]
            };
            if (!TryTransformModelDirectionToViewSpace(
                    lineDirectionModel,
                    (double[])view.ModelToViewTransform.ArrayData,
                    out var lineView))
                return false;

            double lineLen = Math.Sqrt(lineView[0] * lineView[0] + lineView[1] * lineView[1]);
            if (lineLen < 1e-12)
                return false;

            // 两根棱均可作为基准：优先选择其垂线最贴近两锚点间距方向的那一根，
            // 避免误把“两锚点连线”当成标注线基准。
            if (alternateAnnotationLineDirectionModel != null &&
                TryTransformModelDirectionToViewSpace(
                    alternateAnnotationLineDirectionModel,
                    (double[])view.ModelToViewTransform.ArrayData,
                    out var alternateLineView))
            {
                double alternateLen = Math.Sqrt(
                    alternateLineView[0] * alternateLineView[0] + alternateLineView[1] * alternateLineView[1]);
                double sepX = bx - ax;
                double sepY = by - ay;
                double sepLen = Math.Sqrt(sepX * sepX + sepY * sepY);
                if (alternateLen >= 1e-12 && sepLen >= 1e-12)
                {
                    double primaryNormalAlignment = Math.Abs(
                        (-lineView[1] * sepX + lineView[0] * sepY) / (lineLen * sepLen));
                    double alternateNormalAlignment = Math.Abs(
                        (-alternateLineView[1] * sepX + alternateLineView[0] * sepY) /
                        (alternateLen * sepLen));
                    if (alternateNormalAlignment > primaryNormalAlignment)
                    {
                        lineView = alternateLineView;
                        lineLen = alternateLen;
                    }
                }
            }

            double lineX = lineView[0] / lineLen;
            double lineY = lineView[1] / lineLen;
            if (offsetAlongAnnotationLine)
            {
                double alongDirX = lineX;
                double alongDirY = lineY;
                if (TryGetViewOutlineCenterSheet(view, out var cx, out var cy) &&
                    alongDirX * (mx - cx) + alongDirY * (my - cy) < 0)
                {
                    alongDirX = -alongDirX;
                    alongDirY = -alongDirY;
                }
                double alongOffset = perpStagger.TakeOffsetAndStep(alongDirX, alongDirY, 1.0);
                sheetX = mx + alongDirX * alongOffset;
                sheetY = my + alongDirY * alongOffset;
                return true;
            }

            double faceNx = lineX;
            double faceNy = lineY;
            if ((-faceNy) * (bx - ax) + faceNx * (by - ay) < 0)
            {
                faceNx = -faceNx;
                faceNy = -faceNy;
            }

            // 偏移 = 标注线投影的法向；符号按包围框外偏
            if (!TryComputeLeaderOffsetDirPerpToFaceNormal(
                    view, mx, my, faceNx, faceNy, out var dirX, out var dirY))
            {
                dirX = -faceNy;
                dirY = faceNx;
                double dLen = Math.Sqrt(dirX * dirX + dirY * dirY);
                if (dLen < 1e-12)
                    return false;
                dirX /= dLen;
                dirY /= dLen;
            }

            const double sign = 1.0;
            double off = perpStagger.TakeOffsetAndStep(dirX, dirY, sign);
            sheetX = mx + dirX * off;
            sheetY = my + dirY * off;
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
            List<Edge> visibleOut,
            double[]? bendAxis = null)
        {
            if (!ArePlanesParallelWithinTolerance(planeA, planeB, ParallelPlaneToleranceDeg))
                return 0;

            int added = 0;
            foreach (var f in facesToScan ?? Array.Empty<Face>())
            {
                if (f == null || !ArePlanesParallelWithinTolerance(f, planeA, ParallelPlaneToleranceDeg))
                    continue;
                foreach (Edge e in (object[])f.GetEdges())
                {
                    if (e == null) continue;
                    var c = (Curve)e.GetCurve();
                    if (c == null || !c.IsLine()) continue;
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
        static int CrossFaceParallelLinePairTierSortKey(int tier) =>
            tier == 1 ? 0 : tier == 0 ? 1 : 2;

        static int GetDrawingEdgeParallelLinePairTier(Edge edgeA, Edge edgeB, double[]? bendAxis)
        {
            bool parA = IsEdgeParallelToBendAxis(edgeA, bendAxis);
            bool parB = IsEdgeParallelToBendAxis(edgeB, bendAxis);
            if (parA && parB) return 0;
            if (!parA && !parB) return 1;
            return 2;
        }

        static bool TryPlaceVisibleEdgePairDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face planeA,
            Face planeB,
            List<Edge> vis1List,
            List<Edge> vis2List,
            double expectedDistM,
            ref BendDimPerpStaggerState textStaggerM,
            bool interNodeOuterFirstPair,
            bool skipGlobalMeasureDedup,
            double[]? bendAxisForFaceDist,
            out string? failReason)
        {
            failReason = null;
            if (vis1List.Count == 0 || vis2List.Count == 0)
                return false;

            var selMgr = (SelectionMgr)swModel.SelectionManager;
            var selData = selMgr.CreateSelectData();
            selData.View = view;

            var visPairs = new List<(Edge e1, Edge e2, double midSep, int tierKey)>();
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
                    int tier = GetDrawingEdgeParallelLinePairTier(visEdge1, visEdge2, bendAxisForFaceDist);
                    visPairs.Add((visEdge1, visEdge2, sep, CrossFaceParallelLinePairTierSortKey(tier)));
                }
            }

            visPairs.Sort((a, b) =>
            {
                if (a.tierKey != b.tierKey)
                    return a.tierKey.CompareTo(b.tierKey);
                return a.midSep.CompareTo(b.midSep);
            });
            int pairAttempts = visPairs.Count;
            string? lastVisFail = null;

            foreach (var (visEdge1, visEdge2, midSep, _) in visPairs)
            {
                if (!IsVisibleEdgePairGeometricallyPlausible(
                        visEdge1, visEdge2, midSep, expectedDistM, out _))
                    continue;

                if (!TryGetEdgeDrawingAnchorModel(swApp, view, visEdge1, out var mid1) || mid1 == null ||
                    !TryGetEdgeDrawingAnchorModel(swApp, view, visEdge2, out var mid2) || mid2 == null)
                    continue;

                var annotationLineDirection = TryGetAnnotationEdgeDirectionModel(visEdge1, out var edgeDirection)
                    ? edgeDirection
                    : null;
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, mid1, mid2, ref textStaggerM, out var x, out var y,
                        annotationLineDirectionModel: annotationLineDirection,
                        offsetAlongAnnotationLine: true))
                    continue;

                swModel.ClearSelection2(true);
                ((Entity)visEdge1).Select4(true, selData);
                ((Entity)visEdge2).Select4(true, selData);

                var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                if (added == null)
                {
                    swModel.ClearSelection2(true);
                    continue;
                }

                string visLogTag = interNodeOuterFirstPair
                    ? $"节点间·边—边可见×可见 中点距{midSep * 1000:F1}mm"
                    : $"边—边 可见×可见 中点距{midSep * 1000:F1}mm";
                TryModelPointToSheetXY(swApp, view, mid1, out var anchor1X, out var anchor1Y);
                TryModelPointToSheetXY(swApp, view, mid2, out var anchor2X, out var anchor2Y);
                if (FinalizeCreatedDimension(
                        swModel, added, expectedDistM,
                        visLogTag,
                        x, y, out var visFail, anchorSeparationM: midSep,
                        registerUniqueMeasure: !skipGlobalMeasureDedup,
                        anchorAX: anchor1X, anchorAY: anchor1Y,
                        anchorBX: anchor2X, anchorBY: anchor2Y))
                {
                    swModel.ClearSelection2(true);
                    Console.WriteLine(
                        $"  [边—边] 配对成功（{pairAttempts} 组候选，两面距≈{expectedDistM * 1000:F1}mm，棱中点距≈{midSep * 1000:F1}mm）");
                    return true;
                }

                swModel.ClearSelection2(true);
                lastVisFail = visFail;
                failReason = lastVisFail ?? "唯一可见边组合标注失败";
                return false;
            }

            if (pairAttempts > 0)
            {
                failReason = lastVisFail ?? "可见边组合均未通过校验";
                if (BendDimVerboseLog)
                {
                    Console.WriteLine(
                        $"  [边—边] 可见×可见共 {pairAttempts} 组，均未保留有效尺寸" +
                        (lastVisFail != null ? $"（末次:{lastVisFail}）" : ""));
                }
            }

            return false;
        }

        static bool TryAddEdgeEdgeDrawingDimensionBetweenFaces(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face planeA,
            Face planeB,
            List<Edge> edgeCandidates1,
            List<Edge> edgeCandidates2,
            ref BendDimPerpStaggerState textStaggerM,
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

            // 约 90° 节点内一级—二级：外一级与二级台阶面本就互垂，须允许后续 SelectByRay 回退
            if (!skipAbout90PlaneCheck && !innerFirstToSecondaryPair &&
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
            var vis2List = new List<Edge>();
            int coplanarExtra = 0;
            int spanExtra1 = 0;
            int spanExtra2 = 0;
            string? lastVisPairFail = null;

            if (!BendDimSelectByRayOnly)
            {
                CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates1, vis1List, allowEdgeOnInView);
                if (vis1List.Count == 0 && nodeForCoplanarLevel1 != null)
                    coplanarExtra = AugmentVisibleEdgesFromCoplanarOuterFirstFaces(
                        swApp, view, planeA, nodeForCoplanarLevel1, vis1List);

                CollectVisibleDrawingEdgesFromCandidates(swApp, view, edgeCandidates2, vis2List, allowEdgeOnInView);

                PruneEdgeOnEdgesFromList(swApp, view, vis1List, allowEdgeOnInView);
                PruneEdgeOnEdgesFromList(swApp, view, vis2List, allowEdgeOnInView);

                if (coplanarSpanAugmentFaces != null)
                {
                    spanExtra1 = AugmentVisibleEdgesForCoplanarSpanDimension(
                        swApp, view, planeA, planeB, coplanarSpanAugmentFaces, vis1List, bendAxisForFaceDist);
                    spanExtra2 = AugmentVisibleEdgesForCoplanarSpanDimension(
                        swApp, view, planeB, planeA, coplanarSpanAugmentFaces, vis2List, bendAxisForFaceDist);
                }

                var vis1Raw = new List<Edge>(vis1List);
                var vis2Raw = new List<Edge>(vis2List);
                vis1List = FilterAndOrderVisibleEdgesForPairDimension(
                    swApp, view, vis1Raw, allowEdgeOnInView, bendAxisForFaceDist);
                vis2List = FilterAndOrderVisibleEdgesForPairDimension(
                    swApp, view, vis2Raw, allowEdgeOnInView, bendAxisForFaceDist);
                LogVisibleEdgePairingAttempt(swApp, view, vis1List, vis2List, coplanarExtra + spanExtra1 + spanExtra2);

                if (vis1Raw.Count == 0 && vis2Raw.Count == 0 && !allowHiddenPrimaryEdgeSketchFallback)
                {
                    failReason = "一级与二级均无可见边可配";
                    return false;
                }

                if (!allowHiddenPrimaryEdgeSketchFallback)
                {
                    if (vis1Raw.Count == 0)
                    {
                        failReason = vis2Raw.Count > 0
                            ? "一级面无可见边，无法与二级可见边配对"
                            : "一级面边不可见";
                        return false;
                    }

                    if (vis2Raw.Count == 0)
                    {
                        failReason = "二级面无可见边，无法与一级可见边配对";
                        return false;
                    }
                }

                if (vis1List.Count > 0 && vis2List.Count > 0)
                {
                    if (TryPlaceVisibleEdgePairDimension(
                            swApp, swModel, view, planeA, planeB, vis1List, vis2List, expectedDistM,
                            ref textStaggerM, interNodeOuterFirstPair, skipGlobalMeasureDedup, bendAxisForFaceDist,
                            out lastVisPairFail))
                    {
                        failReason = "";
                        return true;
                    }

                    failReason = lastVisPairFail ?? "唯一可见边组合标注失败";
                    return false;
                }
            }

            if (allowHiddenPrimaryEdgeSketchFallback)
            {
                string interBilateralLogTag = interNodeOuterFirstPair
                    ? "节点间·外一级⊥棱SelectByRay"
                    : "面约束棱—棱";

                if (TryAddHiddenEdgesMidpointsPointToPointDimension(
                        swApp, swModel, view, planeA, edgeCandidates1, planeB, edgeCandidates2, expectedDistM,
                        ref textStaggerM, out failReason, skipGlobalMeasureDedup, bendAxisForFaceDist,
                        allowParallelPlaneFallback: !interNodeOuterFirstPair,
                        logTag: interBilateralLogTag))
                {
                    usedHiddenEdgeSketchFallback = true;
                    failReason = "";
                    Console.WriteLine(interNodeOuterFirstPair
                        ? "  [边—边] 已用两侧⊥棱 SelectByRay 双边标注"
                        : "  [边—边] 已用两侧面约束棱 SelectByRay 标注");
                    return true;
                }

                if (!interNodeOuterFirstPair && !BendDimSelectByRayOnly)
                {
                    string pointToEdgeLogTag = "面约束点—边";
                    if (vis1List.Count == 0 && vis2List.Count > 0 &&
                        TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM,
                            ref textStaggerM, out failReason, allowEdgeOnInView,
                            skipGlobalMeasureDedup, bendAxisForFaceDist, pointToEdgeLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 一级无可见边，已用一级面约束棱拾取 + 二级可见边 Select4 标注");
                        return true;
                    }

                    if (vis2List.Count == 0 && vis1List.Count > 0 &&
                        TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                            swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM,
                            ref textStaggerM, out failReason, allowEdgeOnInView,
                            skipGlobalMeasureDedup, bendAxisForFaceDist, pointToEdgeLogTag))
                    {
                        usedHiddenEdgeSketchFallback = true;
                        failReason = "";
                        Console.WriteLine("  [边—边] 二级无可见边，已用二级面约束棱拾取 + 一级可见边 Select4 标注");
                        return true;
                    }

                    if (vis1List.Count > 0 && vis2List.Count > 0)
                    {
                        if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                                swApp, swModel, view, planeA, edgeCandidates1, planeB, vis2List, expectedDistM,
                                ref textStaggerM, out failReason, allowEdgeOnInView,
                                skipGlobalMeasureDedup, bendAxisForFaceDist, pointToEdgeLogTag))
                        {
                            usedHiddenEdgeSketchFallback = true;
                            failReason = "";
                            Console.WriteLine("  [边—边] 可见边配对失败，已用一级面约束棱 + 二级可见边 Select4 标注");
                            return true;
                        }

                        if (TryAddHiddenFaceEdgeMidpointsToVisibleEdgesDimension(
                                swApp, swModel, view, planeB, edgeCandidates2, planeA, vis1List, expectedDistM,
                                ref textStaggerM, out failReason, allowEdgeOnInView,
                                skipGlobalMeasureDedup, bendAxisForFaceDist, pointToEdgeLogTag))
                        {
                            usedHiddenEdgeSketchFallback = true;
                            failReason = "";
                            Console.WriteLine("  [边—边] 可见边配对失败，已用二级面约束棱 + 一级可见边 Select4 标注");
                            return true;
                        }
                    }
                }
            }

            // 约 90° 节点间外一级：不建草图点/双点；边—边失败后不再回退到平行面点—点
            if (allowHiddenPrimaryEdgeSketchFallback &&
                !interNodeOuterFirstPair &&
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

            if (BendDimSelectByRayOnly)
            {
                if (edgeCandidates1.Count == 0)
                {
                    failReason = "一级面无可用直边";
                    return false;
                }

                if (edgeCandidates2.Count == 0)
                {
                    failReason = "二级面无可用直边";
                    return false;
                }

                failReason = failReason.Length > 0 ? failReason : "SelectByRay棱—棱均未成功";
                return false;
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
            double[]? bendAxis = null)
        {
            return candidates
                .Select(e =>
                {
                    // 圆棱不做 ∥ 折弯轴剔除（IsEdgeParallelToBendAxis 对非直线已为 false）
                    if (e == null || IsEdgeParallelToBendAxis(e, bendAxis) ||
                        !TryGetEdgeMidpointModel(e, out _))
                        return (e: (Edge)null, score: -1.0);
                    var curve = (Curve)e.GetCurve();
                    bool isArc = curve != null && curve.IsCircle();
                    bool edgeOn = IsEdgeEdgeOnInDrawingView(swApp, view, e);
                    double score = 0.0;
                    // 直线优先于边弧（收集层通常已互斥；此处作兜底排序）
                    if (!isArc)
                        score += 1.0;
                    if (!edgeOn)
                        score += 0.05;
                    else
                        score -= 0.04;
                    if (!BendDimSelectByRayOnly && FindVisibleEdge(swApp, view, e) != null)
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
            double[]? bendAxis = null)
        {
            return OrderEdgeCandidatesForSelectByRayAnchor(swApp, view, candidates, bendAxis);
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
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            bool allowParallelPlaneFallback = true,
            string logTag = "面约束棱—棱")
        {
            failReason = "";
            bool interNodePair = logTag.StartsWith("节点间", StringComparison.Ordinal);
            var orderedA = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesA, bendAxis);
            var orderedB = OrderEdgeCandidatesForSelectByRayAnchor(
                swApp, view, edgeCandidatesB, bendAxis);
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

                    double sepM = GetAnchorSeparationForFaceDistanceCheck(
                        swApp, view, midEa, midEb, faceA, faceB, bendAxis, expectedDistM);
                    if (double.IsNaN(sepM) || sepM <= 0)
                        continue;

                    if (!interNodePair &&
                        !AreModelPointsPlausibleForHiddenFallback(
                            midEa, midEb, expectedDistM, out _, swApp, view, faceA, faceB, bendAxis,
                            false))
                        continue;

                    rankedPairs.Add((ea, eb, Math.Abs(sepM - expectedDistM)));
                }
            }

            if (rankedPairs.Count == 0)
            {
                failReason = "无通过面距校验的棱中点配对";
                return false;
            }

            rankedPairs.Sort((a, b) => a.sepErr.CompareTo(b.sepErr));
            var selectedPair = rankedPairs[0];
            if (TryAddDimensionBetweenEdgesOnFaces(
                    swApp, swModel, view, faceA, selectedPair.ea, faceB, selectedPair.eb, expectedDistM,
                    ref textStaggerM, out var oneFail, logTag, skipGlobalMeasureDedup, bendAxis))
                return true;

            failReason = oneFail ?? "唯一棱—棱配对失败";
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
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            bool allowEdgeOnInView = false,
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
                swApp, view, hiddenFaceEdgeCandidates, bendAxis);
            BendDimDebugRecordEdgeAnchorCandidates(swApp, view, ordered, "隐藏侧棱", 3);
            if (ordered.Count == 0)
            {
                failReason = "无候选棱";
                return false;
            }

            var orderedVis = FilterAndOrderVisibleEdgesForPairDimension(
                swApp, view, visibleDrawingEdges, allowEdgeOnInView, bendAxis);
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
        /// <summary>草图线—线失败后：对同一对棱 Select4/SelectByRay，期望距用棱线距（非 BREP 法向面距）。</summary>
        static bool TryAddExplicitEdgeLineLineDimension(
            ISldWorks swApp,
            ModelDoc2 swModel,
            View view,
            Face faceA,
            Edge edgeA,
            Face faceB,
            Edge edgeB,
            double lineSepM,
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            string logTag,
            bool skipGlobalMeasureDedup = false,
            double[]? bendAxis = null,
            int nodeIndex = -1)
        {
            failReason = "";
            if (edgeA == null || edgeB == null)
            {
                failReason = "棱为空";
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

            double anchorSepM = lineSepM > 1e-9
                ? lineSepM
                : MinVertexSeparationBetweenEdgesM(edgeA, edgeB, out _, out _);
            if (anchorSepM <= 1e-9)
                anchorSepM = Distance3D(midA, midB);

            ExitDrawingSketchIfActive(swModel);
            swModel.ClearSelection2(true);

            try
            {
                if (!TrySelectExplicitEdgeForLineLineDimension(
                        swApp, swModel, view, faceA, edgeA, false, out failReason))
                    return false;

                if (!TrySelectExplicitEdgeForLineLineDimension(
                        swApp, swModel, view, faceB, edgeB, true, out failReason))
                {
                    swModel.ClearSelection2(true);
                    return false;
                }

                var annotationLineDirection = TryGetAnnotationEdgeDirectionModel(edgeA, out var edgeDirection)
                    ? edgeDirection
                    : null;
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y,
                        annotationLineDirectionModel: annotationLineDirection,
                        offsetAlongAnnotationLine: true))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                TryModelPointToSheetXY(swApp, view, midA, out var anchorAX, out var anchorAY);
                TryModelPointToSheetXY(swApp, view, midB, out var anchorBX, out var anchorBY);
                bool ok = FinalizeCreatedDimension(
                    swModel, added, 0, logTag, x, y, out failReason,
                    anchorSeparationM: anchorSepM,
                    registerUniqueMeasure: !skipGlobalMeasureDedup,
                    anchorAX: anchorAX, anchorAY: anchorAY,
                    anchorBX: anchorBX, anchorBY: anchorBY);
                swModel.ClearSelection2(true);
                if (ok)
                {
                    if (BendDimExportSelectByRayVisualization)
                    {
                        string nodeCtx = nodeIndex >= 0 ? $"#{nodeIndex}" : "";
                        BendDimRecordSelectByRayProbe(
                            swApp, view, midA, 0, 0, 0, "棱A·" + logTag, true, nodeCtx, nodeIndex);
                        BendDimRecordSelectByRayProbe(
                            swApp, view, midB, 0, 0, 0, "棱B·" + logTag, true, nodeCtx, nodeIndex);
                    }

                    Console.WriteLine(
                        $"  [{logTag}] 草图线—线失败后已用棱Select4/SelectByRay（线距≈{anchorSepM * 1000:F1}mm）");
                }

                return ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failReason = ex.Message;
                return false;
            }
            finally
            {
                ExitDrawingSketchIfActive(swModel);
            }
        }

        static bool TryGetAnnotationEdgeDirectionModel(Edge edge, out double[] direction)
        {
            direction = Array.Empty<double>();
            if (edge == null || !TryGetEdgeLineEndpointsModel(edge, out var p0, out var p1, out _))
                return false;
            return TryNormalize3(new[]
            {
                p1[0] - p0[0],
                p1[1] - p0[1],
                p1[2] - p0[2]
            }, out direction) && direction != null;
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
            ref BendDimPerpStaggerState textStaggerM,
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

                var annotationLineDirection = TryGetAnnotationEdgeDirectionModel(edgeA, out var edgeDirection)
                    ? edgeDirection
                    : null;
                if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                        swApp, view, midA, midB, ref textStaggerM, out var x, out var y,
                        annotationLineDirectionModel: annotationLineDirection,
                        offsetAlongAnnotationLine: true))
                {
                    swModel.ClearSelection2(true);
                    failReason = "尺寸放置点(图纸坐标)计算失败";
                    return false;
                }

                DisplayDimension? added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                TryModelPointToSheetXY(swApp, view, midA, out var anchorAX, out var anchorAY);
                TryModelPointToSheetXY(swApp, view, midB, out var anchorBX, out var anchorBY);
                bool ok = FinalizeCreatedDimension(
                    swModel, added, expectedDistM, logTag, x, y, out failReason,
                    anchorSeparationM: anchorSepM,
                    registerUniqueMeasure: !skipGlobalMeasureDedup,
                    anchorAX: anchorAX, anchorAY: anchorAY,
                    anchorBX: anchorBX, anchorBY: anchorBY);
                swModel.ClearSelection2(true);
                return ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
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
            ref BendDimPerpStaggerState textStaggerM,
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
            double expectedAngleDeg,
            ISldWorks? swApp = null,
            View? view = null)
        {
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                return true;
            double acute;
            if (TryGetEdgeLineEndpointsModel(edgeA, out var a0, out var a1, out _) &&
                TryGetEdgeLineEndpointsModel(edgeB, out var b0, out var b1, out _))
            {
                acute = AcuteAngleBetweenLineDirectionsDegrees(a0, a1, b0, b1);
            }
            else if (swApp != null && view != null &&
                     TryGetEdgeSheetSpanDirection2D(swApp, view, edgeA, out var dax, out var day, out _) &&
                     TryGetEdgeSheetSpanDirection2D(swApp, view, edgeB, out var dbx, out var dby, out _))
            {
                // 圆弧轮廓边（投影为直线）：用图纸投影方向判断夹角
                double c = Math.Abs(dax * dbx + day * dby);
                c = Math.Min(1.0, Math.Max(-1.0, c));
                acute = Math.Acos(c) * 180.0 / Math.PI;
            }
            else
            {
                return true;
            }

            if (double.IsNaN(acute))
                return true;

            foreach (var exp in new[] { expectedAngleDeg, 180.0 - expectedAngleDeg })
            {
                if (Math.Abs(acute - exp) <= InnerInnerAngleMatchSlackDeg + 5.0)
                    return true;
            }

            return false;
        }

        /// <summary>SW 角度尺寸偶发返回优角（如 225°）；归一化到 [0,180] 再与期望锐/钝角比对。</summary>
        static double NormalizeDisplayAngleDeg(double measuredDeg)
        {
            if (double.IsNaN(measuredDeg))
                return measuredDeg;
            double a = measuredDeg;
            while (a < 0)
                a += 360.0;
            while (a > 180.0 + 1e-6)
                a = 360.0 - a;
            return a;
        }

        static bool IsAngularValuePlausibleDeg(double measuredDeg, double expectedDeg, out string why)
        {
            why = "";
            measuredDeg = NormalizeDisplayAngleDeg(measuredDeg);

            if (double.IsNaN(expectedDeg) || expectedDeg <= 0)
                return true;

            double Diff(double a, double b) => Math.Abs(a - b);
            var candidates = new[]
            {
                expectedDeg,
                180.0 - expectedDeg,
                NormalizeDisplayAngleDeg(expectedDeg)
            };
            foreach (var exp in candidates)
            {
                if (double.IsNaN(exp) || exp <= 0)
                    continue;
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
                double rawMeasuredDeg = measuredRad * 180.0 / Math.PI;
                if (rawMeasuredDeg > 360.0 + 1e-6 || rawMeasuredDeg < -1e-6)
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason = $"角度{rawMeasuredDeg:F1}°超出0—360°";
                    BendDimLogVerbose(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                double measuredDeg = NormalizeDisplayAngleDeg(rawMeasuredDeg);
                if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                    !IsAngularValuePlausibleDeg(measuredDeg, expectedAngleDeg, out var why))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                    failReason = why;
                        BendDimLogVerbose(
                        $"[benddim {logTag}] 已丢弃: {failReason}" +
                        (reverted ? "" : "（撤销失败，图面可能仍残留该尺寸）"));
                    return false;
                }

                if (registerUniqueMeasure && !TryRegisterUniqueMeasureValue(measuredRad, out failReason))
                {
                    bool reverted = TryRevertErroneousDimension(drawingDoc, added);
                        BendDimLogVerbose(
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
            ref BendDimPerpStaggerState textStaggerM,
            out string failReason,
            BendNode? node = null)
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

            var ranked = new List<(Edge ea, Edge eb, int visScore, double angErr, int arcCount)>();
            foreach (var ea in edgesA)
            {
                if (!EdgeIsAdjacentToFace(ea, faceA))
                    continue;
                foreach (var eb in edgesB)
                {
                    if (!EdgeIsAdjacentToFace(eb, faceB))
                        continue;
                    if (!IsEdgeDirectionPlausibleForBendAngle(ea, eb, expectedAngleDeg, swApp, view))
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
                    else if (!double.IsNaN(expectedAngleDeg) && expectedAngleDeg > 0 &&
                             TryGetEdgeSheetSpanDirection2D(swApp, view, ea, out var dax, out var day, out _) &&
                             TryGetEdgeSheetSpanDirection2D(swApp, view, eb, out var dbx, out var dby, out _))
                    {
                        double c = Math.Abs(dax * dbx + day * dby);
                        c = Math.Min(1.0, Math.Max(-1.0, c));
                        double acute2d = Math.Acos(c) * 180.0 / Math.PI;
                        angErr = Math.Min(
                            Math.Abs(acute2d - expectedAngleDeg),
                            Math.Abs(acute2d - (180.0 - expectedAngleDeg)));
                    }

                    int vis = 0;
                    if (FindVisibleEdge(swApp, view, ea) != null)
                        vis++;
                    if (FindVisibleEdge(swApp, view, eb) != null)
                        vis++;
                    int arcCount = (TryGetEdgeLineEndpointsModel(ea, out _, out _, out _) ? 0 : 1) +
                                   (TryGetEdgeLineEndpointsModel(eb, out _, out _, out _) ? 0 : 1);
                    ranked.Add((ea, eb, vis, angErr, arcCount));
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
                if (a.arcCount != b.arcCount)
                    return a.arcCount.CompareTo(b.arcCount);
                return a.angErr.CompareTo(b.angErr);
            });

            string? lastFail = null;
            bool angleLeaderDebugDumped = false;
            foreach (var (ea, eb, _, angErr, _) in ranked)
            {
                if (!TryGetEdgeDrawingAnchorModel(swApp, view, ea, out var midEa) || midEa == null ||
                    !TryGetEdgeDrawingAnchorModel(swApp, view, eb, out var midEb) || midEb == null)
                    continue;

                for (int appendTry = 0; appendTry < 2; appendTry++)
                {
                    bool aAppend = appendTry == 1;
                    bool bAppend = appendTry == 0;

                    ExitDrawingSketchIfActive(swModel);
                    swModel.ClearSelection2(true);

                    if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceA, ea, aAppend, out var failA, axis))
                    {
                        lastFail = $"A棱SelectByRay:{failA}";
                        swModel.ClearSelection2(true);
                        break;
                    }

                    if (!TrySelectEdgeOnFaceForDimension(swApp, swModel, view, faceB, eb, bAppend, out var failB, axis))
                    {
                        lastFail = $"B棱SelectByRay:{failB}";
                        swModel.ClearSelection2(true);
                        break;
                    }

                    var annotationLineDirection = TryGetAnnotationEdgeDirectionModel(ea, out var edgeDirection)
                        ? edgeDirection
                        : null;
                    if (!TryGetDimensionLeaderSheetXYFromTwoModelPoints(
                            swApp, view, midEa, midEb, ref textStaggerM, out var x, out var y,
                            annotationLineDirectionModel: annotationLineDirection))
                    {
                        lastFail = "尺寸放置点(图纸坐标)计算失败";
                        swModel.ClearSelection2(true);
                        break;
                    }

                    string leaderMode = "常规";
                    if (!BendNodeIsAbout90Degrees(node) &&
                        TryComputeNon90AngularInnerLeaderFromModelPoints(
                            swApp, view, node, midEa, midEb, out var innerLeaderX, out var innerLeaderY))
                    {
                        x = innerLeaderX;
                        y = innerLeaderY;
                        leaderMode = "内弧圆心";
                    }
                    else if (!BendNodeIsAbout90Degrees(node) && node != null &&
                             node.InnerCylinderFace != null &&
                             TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcMidM) &&
                             arcMidM != null &&
                             TryModelPointToSheetXY(swApp, view, arcMidM, out var arcSX, out var arcSY) &&
                             TryModelPointToSheetXY(swApp, view, midEa, out var eaSX, out var eaSY) &&
                             TryModelPointToSheetXY(swApp, view, midEb, out var ebSX, out var ebSY))
                    {
                        // 内弧圆心退化回退：向三点外接圆圆心一侧（圆弧凹侧/折弯开口内侧）偏移固定 15mm。
                        // 三点近共线时圆心在远处，其方向即圆弧凹侧法向（此件三点水平共线、圆心在下 → 文字向下入凹侧）。
                        double mx = (eaSX + ebSX) * 0.5;
                        double my = (eaSY + ebSY) * 0.5;
                        double d = 2.0 * (eaSX * (ebSY - arcSY) + ebSX * (arcSY - eaSY) + arcSX * (eaSY - ebSY));
                        double ox = double.NaN;
                        double oy = double.NaN;
                        if (Math.Abs(d) > 1e-12)
                        {
                            double a2 = eaSX * eaSX + eaSY * eaSY;
                            double b2 = ebSX * ebSX + ebSY * ebSY;
                            double c2 = arcSX * arcSX + arcSY * arcSY;
                            ox = (a2 * (ebSY - arcSY) + b2 * (arcSY - eaSY) + c2 * (eaSY - ebSY)) / d;
                            oy = (a2 * (arcSX - ebSX) + b2 * (eaSX - arcSX) + c2 * (ebSX - eaSX)) / d;
                        }
                        double dirX = double.IsNaN(ox) || double.IsNaN(oy) ? 0 : ox - mx;
                        double dirY = double.IsNaN(ox) || double.IsNaN(oy) ? 0 : oy - my;
                        double dirLen = Math.Sqrt(dirX * dirX + dirY * dirY);
                        if (dirLen > 1e-9)
                        {
                            x = mx + dirX / dirLen * DimensionTextPerpBaseOffsetM;
                            y = my + dirY / dirLen * DimensionTextPerpBaseOffsetM;
                            leaderMode = "凹侧回退";
                        }
                    }

                    // 首次尝试导出放置诊断（三点 + 外接圆圆心 + 实际放置点）并记录视图十字标记
                    if (!angleLeaderDebugDumped)
                    {
                        angleLeaderDebugDumped = true;
                        BendDimDumpAngleLeaderDebug(
                            swApp, view, node, midEa, midEb, x, y, leaderMode);
                        if (BendDimDebugDrawAngleAnchorPoints && node?.InnerCylinderFace != null &&
                            TryGetInnerBendArcMidpointModel(node.InnerCylinderFace, out var arcAnchorM) &&
                            arcAnchorM != null)
                        {
                            _bendDimAngleAnchorDebugPoints ??= new List<(double[] model, string tag)>();
                            _bendDimAngleAnchorDebugPoints.Add((midEa, "A板棱中点"));
                            _bendDimAngleAnchorDebugPoints.Add((midEb, "B折边弧中点"));
                            _bendDimAngleAnchorDebugPoints.Add((arcAnchorM, "C内弧中点"));
                        }
                    }

                    var added = swModel.AddDimension2(x, y, 0) as DisplayDimension;
                    if (FinalizeCreatedAngularDimension(
                            swModel, added, expectedAngleDeg, $"节点内一级面间·角度·{node?.BendFeature?.Name ?? "?"}", x, y, out lastFail,
                            registerUniqueMeasure: false))
                    {
                        TryModelPointToSheetXY(swApp, view, midEa, out var anchorAX, out var anchorAY);
                        TryModelPointToSheetXY(swApp, view, midEb, out var anchorBX, out var anchorBY);
                        AttachLastBendDimLeaderAnchors(anchorAX, anchorAY, anchorBX, anchorBY);
                        swModel.ClearSelection2(true);
                        Console.WriteLine(
                            $"  [一级面间·角度] SelectByRay棱中点已创建（期望≈{expectedAngleDeg:F1}°，棱夹角误差≈{angErr:F1}°）");
                        failReason = "";
                        return true;
                    }

                    swModel.ClearSelection2(true);
                    if (lastFail == null || !lastFail.Contains("超过180°"))
                        break;
                }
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
            ref BendDimPerpStaggerState textStaggerM,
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
            BendDimLogVerbose(
                $"  [一级面间] 两面锐角 {planeAcuteDeg:F1}°，公共棱 {sharedEdgeCount} 条（SelectByRay 两棱中点标角度）");

            double expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(node.BendAngleDeg);
            if (double.IsNaN(expectedAngleDeg) || expectedAngleDeg <= 0)
                expectedAngleDeg = ResolveInnerInnerDisplayAngleDeg(planeAcuteDeg);

            if (TryAddInnerInnerAngularDimension(
                    swApp, swModel, view, faceA, faceB, axis, expectedAngleDeg, ref textStaggerM, out var angFail,
                    node))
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
    }
}