using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// new_drw_cnc：把零件面标注（及面类别公差）画到工程图上。
    /// 每个视图都标。圆柱端面标直径；侧面再标轴向高度。
    /// 侧面：轴竖着则上下是高度、左右是直径；轴横着则上下是直径、左右是高度。
    /// 攻牙面侧面不标高度（装配螺纹线无对应终止边，长度写在 M8x20 里）。
    /// 尺寸放在远离图形一侧（例如圆柱在视图右上则往上、往右标）。
    /// 外攻牙面：直径前加 M；内攻牙面：底孔对照粗牙（Ø6.8→M8 等）；有长度则 M8x20。
    /// </summary>
    public static class CncLabeledFaceDimension
    {
        const double DimTextOffsetM = 0.012;
        const double NoteOffsetM = 0.018;
        /// <summary>工程图尺寸公差小数位。文档默认常为 0，0.05 会显示成 ±0。</summary>
        const int ToleranceDecimalPlaces = 2;
        static ModelDoc2? _tapPartDoc;

        public static int Annotate(
            SldWorks swApp,
            ModelDoc2 partDoc,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            params View?[] views)
        {
            if (swApp == null || partDoc == null || drawingModel == null || drawingDoc == null)
            {
                return 0;
            }

            List<View> drawingViews = views.Where(v => v != null).Cast<View>().ToList();
            if (drawingViews.Count == 0)
            {
                Console.WriteLine("[cnc_face_dim] 没有可用工程图视图，跳过面标注");
                return 0;
            }

            _tapPartDoc = partDoc;
            try
            {
                return AnnotateCore(swApp, partDoc, drawingModel, drawingDoc, drawingViews);
            }
            finally
            {
                _tapPartDoc = null;
            }
        }

        static int AnnotateCore(
            SldWorks swApp,
            ModelDoc2 partDoc,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            List<View> drawingViews)
        {
            TopologyLabeler.Initialize();
            TopologyDatabase? db = TopologyLabeler.GetDatabase();
            if (db == null)
            {
                Console.WriteLine("[cnc_face_dim] 拓扑库未初始化，跳过面标注");
                return 0;
            }

            string partPath = partDoc.GetPathName()?.Trim() ?? "";
            string partName = Path.GetFileNameWithoutExtension(partPath);
            if (string.IsNullOrWhiteSpace(partName))
            {
                partName = Path.GetFileNameWithoutExtension(partDoc.GetTitle() ?? "") ?? "";
            }

            List<TopologyFaceLabelRow> labels = db.ListFaceLabelsForPart(partName, partPath)
                .Where(r => string.Equals(
                    r.LabelCategory,
                    TopologyPartTaxonomy.FaceNameLabelKey,
                    StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(r.LabelValue))
                .ToList();
            if (labels.Count == 0)
            {
                Console.WriteLine("[cnc_face_dim] 当前零件没有面名称标注");
                return 0;
            }

            Dictionary<string, TopologyFaceNameCategoryRow> categoryByName = db.ListFaceNameCategoryRows()
                .ToDictionary(r => r.Name, r => r, StringComparer.OrdinalIgnoreCase);

            List<BodyGraph> graphs;
            try
            {
                graphs = FaceGraphBuilder.BuildGraphs(partDoc);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[cnc_face_dim] 构建零件拓扑失败：{ex.Message}");
                return 0;
            }

            int ok = 0;
            int viewHits = 0;
            double stagger = 0;
            foreach (TopologyFaceLabelRow label in labels)
            {
                FaceNode? node = FindNode(graphs, label.BodyName, label.FaceIndex);
                if (node?.FaceObject == null)
                {
                    Console.WriteLine(
                        $"[cnc_face_dim] 未找到 {label.BodyName} 面 {label.FaceIndex}（{label.LabelValue}）");
                    continue;
                }

                categoryByName.TryGetValue(label.LabelValue, out TopologyFaceNameCategoryRow? cat);
                double? upper = cat?.ToleranceUpper;
                double? lower = cat?.ToleranceLower;
                int hits = AnnotateFaceOnAllViews(
                    swApp,
                    drawingModel,
                    drawingDoc,
                    drawingViews,
                    node.FaceObject,
                    label.LabelValue,
                    upper,
                    lower,
                    ref stagger);
                if (hits > 0)
                {
                    ok++;
                    viewHits += hits;
                }
                else
                {
                    Console.WriteLine(
                        $"[cnc_face_dim] 标注失败：{label.LabelValue} {label.BodyName}#{label.FaceIndex}");
                }
            }

            Console.WriteLine($"[cnc_face_dim] 已在工程图标注 {ok}/{labels.Count} 个面（{viewHits} 处视图）");
            return ok;
        }

        static FaceNode? FindNode(List<BodyGraph> graphs, string? bodyName, int faceIndex)
        {
            foreach (BodyGraph graph in graphs)
            {
                if (faceIndex < 0 || faceIndex >= graph.Nodes.Count)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(bodyName)
                    || BodyNameMatches(graph.BodyName, bodyName)
                    || BodyNameMatches(graph.FullBodyName, bodyName))
                {
                    return graph.Nodes[faceIndex];
                }
            }

            foreach (BodyGraph graph in graphs)
            {
                if (faceIndex >= 0 && faceIndex < graph.Nodes.Count)
                {
                    return graph.Nodes[faceIndex];
                }
            }

            return null;
        }

        static bool BodyNameMatches(string? stored, string? candidate)
        {
            if (string.IsNullOrWhiteSpace(stored) || string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            return string.Equals(stored.Trim(), candidate.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        static int AnnotateFaceOnAllViews(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            List<View> views,
            Face2 face,
            string faceLabel,
            double? upperMm,
            double? lowerMm,
            ref double stagger)
        {
            bool rotational = IsRotationalFace(face);
            int hits = 0;
            foreach (View view in views)
            {
                bool ok;
                if (rotational)
                {
                    ok = TryAnnotateCylinderInView(
                        swApp, drawingModel, drawingDoc, view, face, faceLabel, upperMm, lowerMm, ref stagger);
                    if (!ok)
                    {
                        ok = TryAddFaceNote(
                            swApp, drawingModel, drawingDoc, view, face, faceLabel, upperMm, lowerMm, true, ref stagger);
                    }
                }
                else
                {
                    ok = TryAddFaceNote(
                        swApp, drawingModel, drawingDoc, view, face, faceLabel, upperMm, lowerMm, false, ref stagger);
                }

                if (ok)
                {
                    hits++;
                }
            }

            return hits;
        }

        static bool TryAnnotateCylinderInView(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            Face2 face,
            string faceLabel,
            double? upperMm,
            double? lowerMm,
            ref double stagger)
        {
            if (!TryGetCylinderAxis(face, out double[] origin, out double[] axis, out double radius)
                || radius < 1e-9)
            {
                return false;
            }

            bool side = IsCylinderSideView(swApp, view, axis);
            TryGetOutwardPlace(swApp, view, face, origin, axis, radius, out OutwardPlace place);

            if (!side)
            {
                return TryAddDiameterDimension(
                    swApp, drawingModel, drawingDoc, view, face, upperMm, lowerMm, faceLabel, ref stagger, place, null);
            }

            bool axisVertical = IsSheetAxisVertical(swApp, view, axis);
            bool heightOk = false;
            if (!TopologyPartTaxonomy.IsTapFaceLabel(faceLabel))
            {
                heightOk = TryAddCylinderHeightDimension(
                    swApp, drawingModel, drawingDoc, view, face, origin, axis, place, axisVertical, ref stagger);
            }

            bool diaOk = TryAddDiameterDimension(
                swApp,
                drawingModel,
                drawingDoc,
                view,
                face,
                upperMm,
                lowerMm,
                faceLabel,
                ref stagger,
                place,
                horizontal: !axisVertical);
            return heightOk || diaOk;
        }

        static bool IsRotationalFace(Face2 face)
        {
            try
            {
                Surface? surf = face.IGetSurface() ?? face.GetSurface() as Surface;
                return surf != null && (surf.IsCylinder() || surf.IsCone());
            }
            catch
            {
                return false;
            }
        }

        static bool TryAddDiameterDimension(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            Face2 face,
            double? upperMm,
            double? lowerMm,
            string faceLabel,
            ref double stagger,
            OutwardPlace place,
            bool? horizontal)
        {
            List<Edge> circles = CollectCircularEdges(face);
            if (circles.Count == 0)
            {
                return false;
            }

            ActivateView(drawingDoc, view);
            foreach (Edge edge in circles)
            {
                if (!TryCircleOppositePoints(edge, out double[] pA, out double[] pB))
                {
                    continue;
                }

                if (!TryModelPointToSheet(swApp, view, pA, out double ax, out double ay, out _)
                    || !TryModelPointToSheet(swApp, view, pB, out double bx, out double by, out _))
                {
                    continue;
                }

                ResolveDimTextPosition(
                    place,
                    horizontal,
                    ax,
                    ay,
                    bx,
                    by,
                    ref stagger,
                    out double x,
                    out double y);

                drawingModel.ClearSelection2(true);
                var selMgr = (SelectionMgr)drawingModel.SelectionManager;
                SelectData selData = selMgr.CreateSelectData();
                selData.View = view;
                bool selected;
                try
                {
                    selected = ((Entity)edge).Select4(false, selData);
                }
                catch
                {
                    selected = false;
                }

                if (!selected || selMgr.GetSelectedObjectCount2(-1) < 1)
                {
                    drawingModel.ClearSelection2(true);
                    continue;
                }

                DisplayDimension? disp = AddOrientedDimension(drawingModel, null, x, y);
                drawingModel.ClearSelection2(true);
                if (disp == null)
                {
                    continue;
                }

                TryApplyDimensionContent(disp, face, faceLabel, upperMm, lowerMm);
                return true;
            }

            return false;
        }

        static bool TryAddCylinderHeightDimension(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            Face2 face,
            double[] origin,
            double[] axis,
            OutwardPlace place,
            bool axisVertical,
            ref double stagger)
        {
            if (!TryPickHeightEntities(face, origin, axis, out Entity? a, out Entity? b, out double[] pA, out double[] pB))
            {
                return false;
            }

            if (!TryModelPointToSheet(swApp, view, pA, out double ax, out double ay, out _)
                || !TryModelPointToSheet(swApp, view, pB, out double bx, out double by, out _))
            {
                return false;
            }

            bool horizontal = !axisVertical;
            ResolveDimTextPosition(place, horizontal, ax, ay, bx, by, ref stagger, out double x, out double y);

            ActivateView(drawingDoc, view);
            drawingModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)drawingModel.SelectionManager;
            SelectData selData = selMgr.CreateSelectData();
            selData.View = view;
            bool s1;
            bool s2;
            try
            {
                s1 = a.Select4(false, selData);
                s2 = b.Select4(true, selData);
            }
            catch
            {
                drawingModel.ClearSelection2(true);
                return false;
            }

            if (!s1 || !s2 || selMgr.GetSelectedObjectCount2(-1) < 2)
            {
                drawingModel.ClearSelection2(true);
                return false;
            }

            DisplayDimension? disp = AddOrientedDimension(drawingModel, horizontal, x, y);
            drawingModel.ClearSelection2(true);
            return disp != null;
        }

        static DisplayDimension? AddOrientedDimension(ModelDoc2 drawingModel, bool? horizontal, double x, double y)
        {
            try
            {
                if (horizontal == true)
                {
                    return drawingModel.AddHorizontalDimension2(x, y, 0) as DisplayDimension;
                }

                if (horizontal == false)
                {
                    return drawingModel.AddVerticalDimension2(x, y, 0) as DisplayDimension;
                }

                return drawingModel.AddDimension2(x, y, 0) as DisplayDimension;
            }
            catch
            {
                return null;
            }
        }

        static bool TryPickHeightEntities(
            Face2 face,
            double[] origin,
            double[] axis,
            out Entity? a,
            out Entity? b,
            out double[] pA,
            out double[] pB)
        {
            a = b = null;
            pA = pB = Array.Empty<double>();
            Normalize3(axis, out double ax, out double ay, out double az);
            var circles = new List<(Edge Edge, double T, double[] Center)>();
            foreach (Edge edge in CollectCircularEdges(face))
            {
                if (!TryCircleCenter(edge, out double[] c))
                {
                    continue;
                }

                double t = (c[0] - origin[0]) * ax + (c[1] - origin[1]) * ay + (c[2] - origin[2]) * az;
                circles.Add((edge, t, c));
            }

            if (circles.Count >= 2)
            {
                circles.Sort((u, v) => u.T.CompareTo(v.T));
                var first = circles[0];
                var last = circles[circles.Count - 1];
                if (Math.Abs(last.T - first.T) < 1e-6)
                {
                    return false;
                }

                a = (Entity)first.Edge;
                b = (Entity)last.Edge;
                pA = first.Center;
                pB = last.Center;
                return true;
            }

            var verts = new List<(Vertex V, double T, double[] P)>();
            foreach (Vertex v in CollectFaceVertices(face))
            {
                try
                {
                    var p = (double[])v.GetPoint();
                    if (p == null || p.Length < 3)
                    {
                        continue;
                    }

                    double t = (p[0] - origin[0]) * ax + (p[1] - origin[1]) * ay + (p[2] - origin[2]) * az;
                    verts.Add((v, t, new[] { p[0], p[1], p[2] }));
                }
                catch
                {
                    // ignored
                }
            }

            if (verts.Count < 2)
            {
                return false;
            }

            verts.Sort((u, v) => u.T.CompareTo(v.T));
            var vmin = verts[0];
            var vmax = verts[verts.Count - 1];
            if (Math.Abs(vmax.T - vmin.T) < 1e-6)
            {
                return false;
            }

            a = (Entity)vmin.V;
            b = (Entity)vmax.V;
            pA = vmin.P;
            pB = vmax.P;
            return true;
        }

        struct OutwardPlace
        {
            public bool Right;
            public bool Up;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
            public bool Valid;
        }

        static bool IsCylinderSideView(SldWorks swApp, View view, double[] axis)
        {
            if (!TryGetModelToViewArray(view, out double[] xf)
                || !TryTransformModelDirToView(axis, xf, out double vx, out double vy, out double vz))
            {
                return false;
            }

            double len = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (len < 1e-12)
            {
                return false;
            }

            return Math.Abs(vz) / len < 0.75;
        }

        static bool IsSheetAxisVertical(SldWorks swApp, View view, double[] axis)
        {
            if (!TryGetModelToViewArray(view, out double[] xf)
                || !TryTransformModelDirToView(axis, xf, out double vx, out double vy, out _))
            {
                return true;
            }

            return Math.Abs(vy) >= Math.Abs(vx);
        }

        static bool TryGetModelToViewArray(View view, out double[] data)
        {
            data = Array.Empty<double>();
            try
            {
                if (view.ModelToViewTransform is not MathTransform xf)
                {
                    return false;
                }

                data = xf.ArrayData as double[] ?? Array.Empty<double>();
                return data.Length >= 9;
            }
            catch
            {
                return false;
            }
        }

        static bool TryTransformModelDirToView(double[] modelDir, double[] xf, out double vx, out double vy, out double vz)
        {
            vx = vy = vz = 0;
            if (modelDir == null || modelDir.Length < 3 || xf == null || xf.Length < 9)
            {
                return false;
            }

            vx = xf[0] * modelDir[0] + xf[3] * modelDir[1] + xf[6] * modelDir[2];
            vy = xf[1] * modelDir[0] + xf[4] * modelDir[1] + xf[7] * modelDir[2];
            vz = xf[2] * modelDir[0] + xf[5] * modelDir[1] + xf[8] * modelDir[2];
            return true;
        }

        static void TryGetOutwardPlace(
            SldWorks swApp,
            View view,
            Face2 face,
            double[] origin,
            double[] axis,
            double radius,
            out OutwardPlace place)
        {
            place = default;
            double[]? outline = null;
            try
            {
                outline = view.GetOutline() as double[];
            }
            catch
            {
                // ignored
            }

            if (outline == null || outline.Length < 4)
            {
                return;
            }

            double viewCx = (outline[0] + outline[2]) * 0.5;
            double viewCy = (outline[1] + outline[3]) * 0.5;
            if (!TryCylinderSheetBox(swApp, view, face, origin, axis, radius, out double minX, out double minY, out double maxX, out double maxY))
            {
                minX = viewCx;
                maxX = viewCx;
                minY = viewCy;
                maxY = viewCy;
            }

            double cylCx = (minX + maxX) * 0.5;
            double cylCy = (minY + maxY) * 0.5;
            place.Right = cylCx >= viewCx;
            place.Up = cylCy >= viewCy;
            place.MinX = minX;
            place.MinY = minY;
            place.MaxX = maxX;
            place.MaxY = maxY;
            place.Valid = true;
        }

        static bool TryCylinderSheetBox(
            SldWorks swApp,
            View view,
            Face2 face,
            double[] origin,
            double[] axis,
            double radius,
            out double minX,
            out double minY,
            out double maxX,
            out double maxY)
        {
            double boxMinX = double.PositiveInfinity;
            double boxMinY = double.PositiveInfinity;
            double boxMaxX = double.NegativeInfinity;
            double boxMaxY = double.NegativeInfinity;
            minX = minY = 0;
            maxX = maxY = 0;
            void AccSheet(double[] p)
            {
                if (!TryModelPointToSheet(swApp, view, p, out double x, out double y, out _))
                {
                    return;
                }

                if (x < boxMinX) boxMinX = x;
                if (y < boxMinY) boxMinY = y;
                if (x > boxMaxX) boxMaxX = x;
                if (y > boxMaxY) boxMaxY = y;
            }

            Normalize3(axis, out double ax, out double ay, out double az);
            double minT = 0, maxT = 0;
            bool haveT = TryGetCylinderExtents(face, origin, axis, out minT, out maxT);
            if (haveT)
            {
                AccSheet(new[] { origin[0] + ax * minT, origin[1] + ay * minT, origin[2] + az * minT });
                AccSheet(new[] { origin[0] + ax * maxT, origin[1] + ay * maxT, origin[2] + az * maxT });
            }
            else
            {
                AccSheet(origin);
            }

            foreach (Edge edge in CollectCircularEdges(face))
            {
                if (TryCircleOppositePoints(edge, out double[] a, out double[] b))
                {
                    AccSheet(a);
                    AccSheet(b);
                }
            }

            if (double.IsInfinity(boxMinX))
            {
                return false;
            }

            double pad = Math.Max(radius * 0.15, 1e-4);
            minX = boxMinX - pad;
            minY = boxMinY - pad;
            maxX = boxMaxX + pad;
            maxY = boxMaxY + pad;
            return true;
        }

        static void ResolveDimTextPosition(
            OutwardPlace place,
            bool? horizontal,
            double ax,
            double ay,
            double bx,
            double by,
            ref double stagger,
            out double x,
            out double y)
        {
            double mx = (ax + bx) * 0.5;
            double my = (ay + by) * 0.5;
            double off = DimTextOffsetM + stagger;
            stagger += 0.003;
            if (!place.Valid)
            {
                x = mx + off;
                y = my + off * 0.4;
                return;
            }

            if (horizontal == true)
            {
                x = (place.MinX + place.MaxX) * 0.5;
                y = place.Up ? place.MaxY + off : place.MinY - off;
                return;
            }

            if (horizontal == false)
            {
                y = (place.MinY + place.MaxY) * 0.5;
                x = place.Right ? place.MaxX + off : place.MinX - off;
                return;
            }

            double cx = (place.MinX + place.MaxX) * 0.5;
            double cy = (place.MinY + place.MaxY) * 0.5;
            double dx = place.Right ? 1.0 : -1.0;
            double dy = place.Up ? 1.0 : -1.0;
            double len = Math.Sqrt(dx * dx + dy * dy);
            x = cx + dx / len * off;
            y = cy + dy / len * off;
        }

        static bool TryAddFaceNote(
            SldWorks swApp,
            ModelDoc2 drawingModel,
            DrawingDoc drawingDoc,
            View view,
            Face2 face,
            string faceLabel,
            double? upperMm,
            double? lowerMm,
            bool rotational,
            ref double stagger)
        {
            if (!TryGetFaceSamplePoint(face, out double[] pt, out _))
            {
                return false;
            }

            if (!TryModelPointToSheet(swApp, view, pt, out double sx, out double sy, out _))
            {
                return false;
            }

            ActivateView(drawingDoc, view);
            drawingModel.ClearSelection2(true);
            var selMgr = (SelectionMgr)drawingModel.SelectionManager;
            SelectData selData = selMgr.CreateSelectData();
            selData.View = view;
            bool selected;
            try
            {
                selected = ((Entity)face).Select4(false, selData);
            }
            catch
            {
                selected = false;
            }

            if (!selected)
            {
                drawingModel.ClearSelection2(true);
                return false;
            }

            string text = BuildFaceNoteText(face, faceLabel, upperMm, lowerMm, rotational);
            object? noteObj = drawingModel.InsertNote(text);
            if (noteObj is not Note note)
            {
                drawingModel.ClearSelection2(true);
                return false;
            }

            if (note.GetAnnotation() is Annotation annotation)
            {
                try
                {
                    annotation.SetLeader3(
                        (int)swLeaderStyle_e.swSTRAIGHT,
                        (int)swLeaderSide_e.swLS_SMART,
                        true,
                        false,
                        false,
                        false);
                }
                catch
                {
                    // ignored
                }

                bool right = true;
                bool up = true;
                try
                {
                    if (view.GetOutline() is double[] outline && outline.Length >= 4)
                    {
                        double viewCx = (outline[0] + outline[2]) * 0.5;
                        double viewCy = (outline[1] + outline[3]) * 0.5;
                        right = sx >= viewCx;
                        up = sy >= viewCy;
                    }
                }
                catch
                {
                    // ignored
                }

                double nx = sx + (right ? 1 : -1) * (NoteOffsetM + stagger);
                double ny = sy + (up ? 1 : -1) * (NoteOffsetM * 0.5);
                stagger += 0.004;
                try
                {
                    annotation.SetPosition(nx, ny, 0);
                }
                catch
                {
                    // ignored
                }

                try
                {
                    if (annotation.GetTextFormat(0) is TextFormat tf)
                    {
                        tf.TypeFaceName = "宋体";
                        tf.CharHeight = 0.0035;
                        annotation.SetTextFormat(0, false, tf);
                    }
                }
                catch
                {
                    // ignored
                }
            }

            drawingModel.ClearSelection2(true);
            return true;
        }

        static string BuildFaceNoteText(Face2 face, string faceLabel, double? upperMm, double? lowerMm, bool rotational)
        {
            string tol = FaceCategoryTolerance.Format(upperMm, lowerMm);
            if (TryBuildThreadCallout(face, faceLabel, out string callout))
            {
                return AppendToleranceText(callout, tol);
            }

            string size = "";
            if (rotational && TryGetCylinderAxis(face, out _, out _, out double radiusM) && radiusM > 1e-9)
            {
                size = "Ø" + FormatMm(radiusM * 2000.0);
            }

            string body = string.IsNullOrWhiteSpace(size)
                ? faceLabel
                : $"{faceLabel} {size}";
            return AppendToleranceText(body, tol);
        }

        static string AppendToleranceText(string body, string toleranceText)
        {
            if (string.IsNullOrWhiteSpace(toleranceText))
            {
                return body;
            }

            return body + " " + toleranceText.Trim();
        }

        static void TryApplyDimensionContent(DisplayDimension disp, Face2 face, string faceLabel, double? upperMm, double? lowerMm)
        {
            if (TryBuildThreadCallout(face, faceLabel, out string callout))
            {
                TrySetDimensionOverrideText(disp, callout);
            }

            TryApplyLimitTolerance(disp, upperMm, lowerMm);
        }

        static void TryApplyLimitTolerance(DisplayDimension disp, double? upperMm, double? lowerMm)
        {
            if (disp == null || !FaceCategoryTolerance.HasLimits(upperMm, lowerMm))
            {
                return;
            }

            double u = upperMm ?? 0;
            double l = lowerMm ?? 0;
            try
            {
                if (disp.GetDimension() is not Dimension dim || dim.Tolerance is not DimensionTolerance tol)
                {
                    disp.SetText(
                        (int)swDimensionTextParts_e.swDimensionTextSuffix,
                        FaceCategoryTolerance.Format(u, l));
                    return;
                }

                if (FaceCategoryTolerance.IsSymmetric(u, l))
                {
                    double m = Math.Abs(u) / 1000.0;
                    tol.Type = (int)swTolType_e.swTolSYMMETRIC;
                    if (!tol.SetValues(m, m))
                    {
                        disp.SetText(
                            (int)swDimensionTextParts_e.swDimensionTextSuffix,
                            FaceCategoryTolerance.Format(u, l));
                        return;
                    }

                    TrySetToleranceDecimalPlaces(disp);
                    return;
                }

                tol.Type = (int)swTolType_e.swTolBILAT;
                if (!tol.SetValues(u / 1000.0, l / 1000.0))
                {
                    disp.SetText(
                        (int)swDimensionTextParts_e.swDimensionTextSuffix,
                        FaceCategoryTolerance.Format(u, l));
                    return;
                }

                TrySetToleranceDecimalPlaces(disp);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[cnc_face_dim] 写入上下公差失败：{ex.Message}");
            }
        }

        static void TrySetToleranceDecimalPlaces(DisplayDimension disp)
        {
            if (disp == null)
            {
                return;
            }

            try
            {
                int primary = disp.GetPrimaryPrecision2();
                int dual = disp.GetAlternatePrecision2();
                if (primary < 0)
                {
                    primary = ToleranceDecimalPlaces;
                }

                if (dual < 0)
                {
                    dual = ToleranceDecimalPlaces;
                }

                // 取消“使用文档精度”，否则公差小数位为 0 时 0.05 显示成 ±0
                disp.SetPrecision(false, primary, dual, ToleranceDecimalPlaces, ToleranceDecimalPlaces);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[cnc_face_dim] 设置公差小数位失败：{ex.Message}");
            }
        }

        static bool TrySetDimensionOverrideText(DisplayDimension disp, string text)
        {
            if (disp == null || string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            try
            {
                disp.SetText((int)swDimensionTextParts_e.swDimensionTextAll, text);
                return true;
            }
            catch
            {
                // ignored
            }

            try
            {
                disp.SetText((int)swDimensionTextParts_e.swDimensionTextCalloutAbove, text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 外攻牙：实测直径前加 M（Ø8 → M8）。内攻牙：底孔对照粗牙（Ø6.8→M8、Ø5→M6、Ø4.2→M5）。
        /// 长度优先读面所属异型孔的装配螺纹线（CosmeticThread.BlindDepth / 孔向导 ThreadDepth），不用底孔到终止的圆柱面长。
        /// </summary>
        static bool TryBuildThreadCallout(Face2 face, string faceLabel, out string callout)
        {
            callout = "";
            bool external = TopologyPartTaxonomy.IsExternalTapFaceLabel(faceLabel);
            bool internalTap = TopologyPartTaxonomy.IsInternalTapFaceLabel(faceLabel);
            if (!external && !internalTap)
            {
                return false;
            }

            if (!TryGetCylinderAxis(face, out _, out _, out double radiusM) || radiusM < 1e-9)
            {
                return false;
            }

            double diaMm = radiusM * 2000.0;
            string size;
            if (internalTap)
            {
                if (!TryMapTapDrillDiaToMetric(diaMm, out size))
                {
                    Console.WriteLine($"[cnc_face_dim] 内攻牙底孔 Ø{FormatMm(diaMm)} 未对照到螺纹规格");
                    return false;
                }
            }
            else if (!TryFormatExternalMetricSize(diaMm, out size))
            {
                return false;
            }

            callout = size;
            if (TryGetTapThreadLengthMm(face, out double lengthMm, out _) && lengthMm >= 0.3)
            {
                callout += "x" + FormatMm(lengthMm);
            }

            return true;
        }

        static bool TryGetTapThreadLengthMm(Face2 face, out double lengthMm, out string source)
        {
            lengthMm = 0;
            source = "";
            Feature? start = TryGetFaceOwningFeature(face);
            Feature? holeLike = FindHoleWizardOrCosmetic(start);
            if (holeLike != null && TryReadThreadLengthFromFeatureTree(holeLike, out lengthMm, out source))
            {
                return true;
            }

            if (_tapPartDoc != null && TryFindHoleWizardByOwnedFace(_tapPartDoc, face, out Feature? owned)
                && owned != null
                && TryReadThreadLengthFromFeatureTree(owned, out lengthMm, out source))
            {
                return true;
            }

            Console.WriteLine("[cnc_face_dim] 未能从异型孔/装配螺纹线读取螺纹长度，攻牙标注不加 x 长度");
            return false;
        }

        static Feature? TryGetFaceOwningFeature(Face2 face)
        {
            if (face == null)
            {
                return null;
            }

            try
            {
                Feature? seed = face.GetSeedFeature();
                if (seed != null)
                {
                    return seed;
                }
            }
            catch
            {
                // ignored
            }

            try
            {
                return face.IGetFeature() ?? face.GetFeature() as Feature;
            }
            catch
            {
                return null;
            }
        }

        static Feature? FindHoleWizardOrCosmetic(Feature? start)
        {
            Feature? cur = start;
            for (int i = 0; i < 12 && cur != null; i++)
            {
                if (IsHoleWizardFeatureType(cur) || IsCosmeticThreadFeatureType(cur))
                {
                    return cur;
                }

                Feature? owner = null;
                try
                {
                    owner = cur.GetOwnerFeature();
                }
                catch
                {
                    break;
                }

                if (owner == null || ReferenceEquals(owner, cur))
                {
                    break;
                }

                cur = owner;
            }

            return null;
        }

        static bool IsHoleWizardFeatureType(Feature feat)
        {
            try
            {
                string tn = feat.GetTypeName2() ?? "";
                return string.Equals(tn, "HoleWzd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(tn, "AdvHole", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(tn, "AdvancedHole", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        static bool IsCosmeticThreadFeatureType(Feature feat)
        {
            try
            {
                return string.Equals(feat.GetTypeName2() ?? "", "CosmeticThread", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        static bool TryReadThreadLengthFromFeatureTree(Feature feat, out double lengthMm, out string source)
        {
            lengthMm = 0;
            source = "";
            if (TryReadCosmeticThreadBlindMm(feat, out lengthMm))
            {
                source = $"装配螺纹线 {feat.Name}";
                return true;
            }

            Feature? sub = null;
            try
            {
                sub = feat.GetFirstSubFeature() as Feature;
            }
            catch
            {
                sub = null;
            }

            while (sub != null)
            {
                if (TryReadThreadLengthFromFeatureTree(sub, out lengthMm, out source))
                {
                    return true;
                }

                try
                {
                    sub = sub.GetNextSubFeature() as Feature;
                }
                catch
                {
                    break;
                }
            }

            if (TryReadWizardThreadDepthMm(feat, out lengthMm))
            {
                source = $"异型孔 ThreadDepth {feat.Name}";
                return true;
            }

            return false;
        }

        static bool TryReadCosmeticThreadBlindMm(Feature feat, out double lengthMm)
        {
            lengthMm = 0;
            if (!IsCosmeticThreadFeatureType(feat))
            {
                return false;
            }

            CosmeticThreadFeatureData? data = null;
            try
            {
                data = feat.GetDefinition() as CosmeticThreadFeatureData;
            }
            catch
            {
                return false;
            }

            if (data == null)
            {
                return false;
            }

            try
            {
                double m = data.BlindDepth;
                if (m > 1e-6)
                {
                    lengthMm = Math.Round(m * 1000.0, 1);
                    return lengthMm >= 0.3;
                }
            }
            catch
            {
                // 部分版本需 AccessSelections
            }

            if (_tapPartDoc == null)
            {
                return false;
            }

            try
            {
                if (!data.AccessSelections(_tapPartDoc, null))
                {
                    return false;
                }

                double m = data.BlindDepth;
                try
                {
                    data.ReleaseSelectionAccess();
                }
                catch
                {
                    // ignored
                }

                if (m > 1e-6)
                {
                    lengthMm = Math.Round(m * 1000.0, 1);
                    return lengthMm >= 0.3;
                }
            }
            catch
            {
                try
                {
                    data.ReleaseSelectionAccess();
                }
                catch
                {
                    // ignored
                }
            }

            return false;
        }

        static bool TryReadWizardThreadDepthMm(Feature feat, out double lengthMm)
        {
            lengthMm = 0;
            if (!IsHoleWizardFeatureType(feat))
            {
                return false;
            }

            WizardHoleFeatureData2? data = null;
            try
            {
                data = feat.GetDefinition() as WizardHoleFeatureData2;
            }
            catch
            {
                return false;
            }

            if (data == null)
            {
                return false;
            }

            try
            {
                double m = data.ThreadDepth;
                if (m > 1e-6)
                {
                    lengthMm = Math.Round(m * 1000.0, 1);
                    return lengthMm >= 0.3;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        static bool TryFindHoleWizardByOwnedFace(ModelDoc2 partDoc, Face2 face, out Feature? found)
        {
            found = null;
            int steps = 0;
            Feature? f = null;
            try
            {
                f = partDoc.FirstFeature() as Feature;
            }
            catch
            {
                return false;
            }

            while (f != null && steps < 8000)
            {
                steps++;
                if (IsHoleWizardFeatureType(f) && FeatureTreeOwnsFace(f, face))
                {
                    found = f;
                    return true;
                }

                try
                {
                    f = f.GetNextFeature() as Feature;
                }
                catch
                {
                    break;
                }
            }

            return false;
        }

        static bool FeatureTreeOwnsFace(Feature feat, Face2 face)
        {
            if (FeatureOwnsFace(feat, face))
            {
                return true;
            }

            Feature? sub = null;
            try
            {
                sub = feat.GetFirstSubFeature() as Feature;
            }
            catch
            {
                return false;
            }

            while (sub != null)
            {
                if (FeatureTreeOwnsFace(sub, face))
                {
                    return true;
                }

                try
                {
                    sub = sub.GetNextSubFeature() as Feature;
                }
                catch
                {
                    break;
                }
            }

            return false;
        }

        static bool FeatureOwnsFace(Feature feat, Face2 face)
        {
            object? raw;
            try
            {
                raw = feat.GetFaces();
            }
            catch
            {
                return false;
            }

            if (raw is not object[] arr)
            {
                return false;
            }

            foreach (object o in arr)
            {
                if (o is Face2 f && FaceSame(f, face))
                {
                    return true;
                }
            }

            return false;
        }

        static bool FaceSame(Face2 a, Face2 b)
        {
            if (a == null || b == null)
            {
                return false;
            }

            try
            {
                if (ReferenceEquals(a, b))
                {
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            try
            {
                return a.GetFeatureId() != 0 && a.GetFeatureId() == b.GetFeatureId();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>ISO 粗牙常见底孔直径 → 公称螺纹（与孔向导一致）。</summary>
        static readonly (double DrillMm, string Callout)[] InternalTapByDrillMm =
        {
            (2.5, "M3"),
            (3.3, "M4"),
            (4.2, "M5"),
            (5.0, "M6"),
            (6.8, "M8"),
            (8.5, "M10"),
            (10.2, "M12"),
            (12.0, "M14"),
            (14.0, "M16"),
            (15.5, "M18"),
            (17.5, "M20"),
            (21.0, "M24"),
        };

        static readonly double[] ExternalMetricSizesMm =
        {
            2, 2.5, 3, 4, 5, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 27, 30
        };

        const double TapDrillMatchTolMm = 0.2;
        const double ExternalSizeMatchTolMm = 0.35;

        static bool TryMapTapDrillDiaToMetric(double diaMm, out string callout)
        {
            callout = "";
            double best = double.MaxValue;
            string bestCallout = "";
            foreach ((double drillMm, string name) in InternalTapByDrillMm)
            {
                double d = Math.Abs(diaMm - drillMm);
                if (d < best)
                {
                    best = d;
                    bestCallout = name;
                }
            }

            if (best > TapDrillMatchTolMm || string.IsNullOrEmpty(bestCallout))
            {
                return false;
            }

            callout = bestCallout;
            return true;
        }

        static bool TryFormatExternalMetricSize(double diaMm, out string callout)
        {
            callout = "";
            if (diaMm < 0.5)
            {
                return false;
            }

            double best = double.MaxValue;
            double bestSize = diaMm;
            foreach (double size in ExternalMetricSizesMm)
            {
                double d = Math.Abs(diaMm - size);
                if (d < best)
                {
                    best = d;
                    bestSize = size;
                }
            }

            double used = best <= ExternalSizeMatchTolMm ? bestSize : diaMm;
            callout = "M" + FormatMm(used);
            return true;
        }

        static bool TryGetCylinderLengthMm(Face2 face, out double lengthMm)
        {
            lengthMm = 0;
            if (!TryGetCylinderAxis(face, out double[] origin, out double[] axis, out _))
            {
                return false;
            }

            if (!TryGetCylinderExtents(face, origin, axis, out double minT, out double maxT))
            {
                return false;
            }

            lengthMm = Math.Round((maxT - minT) * 1000.0, 1);
            return lengthMm >= 0.05;
        }

        static bool TryGetCylinderExtents(Face2 face, double[] origin, double[] axis, out double minT, out double maxT)
        {
            double tMin = double.PositiveInfinity;
            double tMax = double.NegativeInfinity;
            minT = 0;
            maxT = 0;
            Normalize3(axis, out double ax, out double ay, out double az);
            void Acc(double x, double y, double z)
            {
                double t = (x - origin[0]) * ax + (y - origin[1]) * ay + (z - origin[2]) * az;
                if (t < tMin) tMin = t;
                if (t > tMax) tMax = t;
            }

            try
            {
                Surface? s = face.IGetSurface() ?? face.GetSurface() as Surface;
                var uv = face.GetUVBounds() as double[];
                if (s != null && uv != null && uv.Length >= 4)
                {
                    double um = (uv[0] + uv[1]) * 0.5;
                    foreach (double v in new[] { uv[2], uv[3] })
                    {
                        var p = s.Evaluate(um, v, 0, 0) as double[];
                        if (p != null && p.Length >= 3)
                        {
                            Acc(p[0], p[1], p[2]);
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            foreach (Edge edge in CollectCircularEdges(face))
            {
                if (!TryCircleOppositePoints(edge, out double[] a, out double[] b))
                {
                    continue;
                }

                Acc((a[0] + b[0]) * 0.5, (a[1] + b[1]) * 0.5, (a[2] + b[2]) * 0.5);
            }

            minT = tMin;
            maxT = tMax;
            return !double.IsInfinity(tMin) && !double.IsInfinity(tMax) && tMax - tMin >= 1e-6;
        }

        static void Normalize3(double[] v, out double x, out double y, out double z)
        {
            x = v[0];
            y = v[1];
            z = v[2];
            double len = Math.Sqrt(x * x + y * y + z * z);
            if (len < 1e-12)
            {
                return;
            }

            x /= len;
            y /= len;
            z /= len;
        }

        static bool TryCircleCenter(Edge edge, out double[] center)
        {
            center = Array.Empty<double>();
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                {
                    return false;
                }

                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 3)
                {
                    return false;
                }

                center = new[] { cp[0], cp[1], cp[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        static List<Vertex> CollectFaceVertices(Face2 face)
        {
            var result = new List<Vertex>();
            var seen = new HashSet<int>();
            object? raw;
            try
            {
                raw = face.GetEdges();
            }
            catch
            {
                return result;
            }

            IEnumerable<Edge> edges = raw is object[] arr
                ? arr.OfType<Edge>()
                : raw is Edge one
                    ? new[] { one }
                    : Array.Empty<Edge>();
            foreach (Edge edge in edges)
            {
                try
                {
                    AddVertex(edge.GetStartVertex() as Vertex);
                    AddVertex(edge.GetEndVertex() as Vertex);
                }
                catch
                {
                    // ignored
                }
            }

            return result;

            void AddVertex(Vertex? v)
            {
                if (v == null)
                {
                    return;
                }

                int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v);
                if (!seen.Add(id))
                {
                    return;
                }

                result.Add(v);
            }
        }

        static void TryApplyTolerance(DisplayDimension disp, string toleranceText, string faceLabel)
        {
            if (string.IsNullOrWhiteSpace(toleranceText) || disp == null)
            {
                return;
            }

            string t = toleranceText.Trim();
            try
            {
                if (disp.GetDimension() is not Dimension dim || dim.Tolerance is not DimensionTolerance tol)
                {
                    disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
                    return;
                }

                if (TryParseFit(t, out string hole, out string shaft))
                {
                    PreferHoleOrShaft(faceLabel, ref hole, ref shaft);
                    tol.Type = (int)swTolType_e.swTolFIT;
                    if (!tol.SetFitValues(hole, shaft))
                    {
                        disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
                    }

                    return;
                }

                if (TryParseSymmetricMm(t, out double symMm))
                {
                    double m = Math.Abs(symMm) / 1000.0;
                    tol.Type = (int)swTolType_e.swTolSYMMETRIC;
                    if (!tol.SetValues(m, m))
                    {
                        disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
                        return;
                    }

                    TrySetToleranceDecimalPlaces(disp);
                    return;
                }

                if (TryParseBilateralMm(t, out double upperMm, out double lowerMm))
                {
                    tol.Type = (int)swTolType_e.swTolBILAT;
                    if (!tol.SetValues(upperMm / 1000.0, lowerMm / 1000.0))
                    {
                        disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
                        return;
                    }

                    TrySetToleranceDecimalPlaces(disp);
                    return;
                }

                disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[cnc_face_dim] 写入公差失败（{t}）：{ex.Message}");
                try
                {
                    disp.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, t);
                }
                catch
                {
                    // ignored
                }
            }
        }

        static void PreferHoleOrShaft(string faceLabel, ref string hole, ref string shaft)
        {
            if (!string.IsNullOrEmpty(hole) && !string.IsNullOrEmpty(shaft))
            {
                return;
            }

            string one = string.IsNullOrEmpty(hole) ? shaft : hole;
            if (string.IsNullOrEmpty(one))
            {
                return;
            }

            bool looksHole = faceLabel.IndexOf("孔", StringComparison.Ordinal) >= 0
                || (one.Length > 0 && char.IsUpper(one[0]));
            bool looksShaft = faceLabel.IndexOf("轴", StringComparison.Ordinal) >= 0
                && faceLabel.IndexOf("孔", StringComparison.Ordinal) < 0;
            if (looksShaft)
            {
                hole = "";
                shaft = one;
            }
            else if (looksHole)
            {
                hole = one;
                shaft = "";
            }
        }

        static bool TryParseFit(string text, out string hole, out string shaft)
        {
            hole = "";
            shaft = "";
            string t = text.Trim();
            var pair = Regex.Match(t, @"^([A-Za-z]{1,2}\d{1,2})\s*[/\-]\s*([A-Za-z]{1,2}\d{1,2})$");
            if (pair.Success)
            {
                hole = pair.Groups[1].Value;
                shaft = pair.Groups[2].Value;
                return true;
            }

            var one = Regex.Match(t, @"^[A-Za-z]{1,2}\d{1,2}$");
            if (one.Success)
            {
                if (char.IsUpper(t[0]))
                {
                    hole = t;
                }
                else
                {
                    shaft = t;
                }

                return true;
            }

            return false;
        }

        static bool TryParseSymmetricMm(string text, out double mm)
        {
            mm = 0;
            string t = text.Trim().Replace(" ", "");
            t = t.Replace("±", "+/-").Replace("+-", "+/-").Replace("＋／－", "+/-");
            var m = Regex.Match(t, @"^\+/?\-([0-9]+(?:\.[0-9]+)?)$");
            if (!m.Success)
            {
                m = Regex.Match(t, @"^([0-9]+(?:\.[0-9]+)?)$");
            }

            if (!m.Success)
            {
                return false;
            }

            return double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out mm)
                && mm > 0;
        }

        static bool TryParseBilateralMm(string text, out double upperMm, out double lowerMm)
        {
            upperMm = 0;
            lowerMm = 0;
            string t = text.Trim().Replace(" ", "");
            var m = Regex.Match(
                t,
                @"^([\+\-][0-9]+(?:\.[0-9]+)?)\s*[/\^]\s*([\+\-][0-9]+(?:\.[0-9]+)?)$");
            if (!m.Success)
            {
                return false;
            }

            return double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out upperMm)
                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lowerMm);
        }

        static string FormatMm(double mm)
        {
            return mm.ToString("0.##", CultureInfo.InvariantCulture);
        }

        static List<Edge> CollectCircularEdges(Face2 face)
        {
            var result = new List<Edge>();
            object? raw;
            try
            {
                raw = face.GetEdges();
            }
            catch
            {
                return result;
            }

            IEnumerable<Edge> edges = raw is object[] arr
                ? arr.OfType<Edge>()
                : raw is Edge one
                    ? new[] { one }
                    : Array.Empty<Edge>();
            foreach (Edge edge in edges)
            {
                try
                {
                    var curve = (Curve)edge.GetCurve();
                    if (curve != null && curve.IsCircle())
                    {
                        result.Add(edge);
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return result;
        }

        static bool TryCircleOppositePoints(Edge edge, out double[] a, out double[] b)
        {
            a = b = Array.Empty<double>();
            try
            {
                var curve = (Curve)edge.GetCurve();
                if (curve == null || !curve.IsCircle())
                {
                    return false;
                }

                var cp = (double[])curve.CircleParams;
                if (cp == null || cp.Length < 7)
                {
                    return false;
                }

                double cx = cp[0], cy = cp[1], cz = cp[2];
                double ax = cp[3], ay = cp[4], az = cp[5];
                double r = cp[6];
                double alen = Math.Sqrt(ax * ax + ay * ay + az * az);
                if (alen < 1e-12)
                {
                    return false;
                }

                ax /= alen;
                ay /= alen;
                az /= alen;
                double ux = 1, uy = 0, uz = 0;
                if (Math.Abs(ax * ux + ay * uy + az * uz) > 0.95)
                {
                    ux = 0;
                    uy = 1;
                    uz = 0;
                }

                double px = ay * uz - az * uy;
                double py = az * ux - ax * uz;
                double pz = ax * uy - ay * ux;
                double plen = Math.Sqrt(px * px + py * py + pz * pz);
                if (plen < 1e-12)
                {
                    return false;
                }

                px /= plen;
                py /= plen;
                pz /= plen;
                a = new[] { cx + px * r, cy + py * r, cz + pz * r };
                b = new[] { cx - px * r, cy - py * r, cz - pz * r };
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetCylinderAxis(Face2 face, out double[] center, out double[] axis, out double radius)
        {
            center = Array.Empty<double>();
            axis = Array.Empty<double>();
            radius = 0;
            try
            {
                Surface? s = face.IGetSurface() ?? face.GetSurface() as Surface;
                if (s == null)
                {
                    return false;
                }

                double[]? p = null;
                if (s.IsCylinder())
                {
                    p = s.CylinderParams as double[];
                }
                else if (s.IsCone())
                {
                    p = s.ConeParams as double[];
                }

                if (p == null || p.Length < 7)
                {
                    return false;
                }

                center = new[] { p[0], p[1], p[2] };
                axis = new[] { p[3], p[4], p[5] };
                radius = p[6];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryGetFaceSamplePoint(Face2 face, out double[] point, out double[]? normal)
        {
            point = Array.Empty<double>();
            normal = null;
            try
            {
                Surface? s = face.IGetSurface() ?? face.GetSurface() as Surface;
                if (s == null)
                {
                    return false;
                }

                var uv = (double[])face.GetUVBounds();
                if (uv == null || uv.Length < 4)
                {
                    return false;
                }

                double u = (uv[0] + uv[1]) * 0.5;
                double v = (uv[2] + uv[3]) * 0.5;
                var eval = (double[])s.Evaluate(u, v, 0, 0);
                if (eval == null || eval.Length < 3)
                {
                    return false;
                }

                var closest = (double[])face.GetClosestPointOn(eval[0], eval[1], eval[2]);
                if (closest != null && closest.Length >= 3)
                {
                    point = new[] { closest[0], closest[1], closest[2] };
                }
                else
                {
                    point = new[] { eval[0], eval[1], eval[2] };
                }

                try
                {
                    var n = (double[])s.EvaluateAtPoint(point[0], point[1], point[2]);
                    if (n != null && n.Length >= 3)
                    {
                        normal = new[] { n[0], n[1], n[2] };
                    }
                }
                catch
                {
                    normal = null;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool TryModelPointToSheet(
            SldWorks swApp,
            View view,
            double[] model3,
            out double sheetX,
            out double sheetY,
            out double sheetZ)
        {
            sheetX = sheetY = sheetZ = 0;
            if (swApp == null || view == null || model3 == null || model3.Length < 3)
            {
                return false;
            }

            try
            {
                var math = swApp.IGetMathUtility();
                if (math == null)
                {
                    return false;
                }

                var mp = (MathPoint)math.CreatePoint(model3);
                var xform = (MathTransform)view.ModelToViewTransform;
                if (mp == null || xform == null)
                {
                    return false;
                }

                mp = (MathPoint)mp.MultiplyTransform(xform);
                var arr = (double[])mp.ArrayData;
                if (arr == null || arr.Length < 2)
                {
                    return false;
                }

                sheetX = arr[0];
                sheetY = arr[1];
                sheetZ = arr.Length > 2 ? arr[2] : 0;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static void ActivateView(DrawingDoc drawingDoc, View view)
        {
            try
            {
                if (view.Sheet is Sheet sheet)
                {
                    string sn = sheet.GetName();
                    if (!string.IsNullOrWhiteSpace(sn))
                    {
                        drawingDoc.ActivateSheet(sn);
                    }
                }
            }
            catch
            {
                // ignored
            }

            try
            {
                drawingDoc.ActivateView(view.GetName2());
            }
            catch
            {
                try
                {
                    drawingDoc.ActivateView(view.Name);
                }
                catch
                {
                    // ignored
                }
            }
        }
    }
}
