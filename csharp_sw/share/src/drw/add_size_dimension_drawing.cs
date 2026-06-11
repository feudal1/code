using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 工程图：在<strong>当前选中的视图</strong>上标注水平/竖直总体尺寸（长宽方向包络）。
    /// </summary>
    public class AddSizeDimensionForDrawing
    {
        public SldWorks swApp { get; set; }
        public ModelDoc2 swModel { get; set; }
        public SelectData swSelData { get; set; }
        public string strError { get; set; }

        public bool DimOnTop = true;
        public bool DimOnLeft = true;

        readonly double _horOffsetBase = 0.005;
        readonly double _verOffsetBase = 0.005;

        public AddSizeDimensionForDrawing(SldWorks app, ModelDoc2 model)
        {
            swApp = app;
            swModel = model;
        }

        /// <summary>增加长宽尺寸（对当前选中视图）。</summary>
        public void AutoAddSize(bool top = true, bool left = true)
        {
            DimOnLeft = left;
            DimOnTop = top;
            AutoOverallDimensionsForSelectedView();
        }

        /// <summary>若失败，<paramref name="message"/> 为原因；成功则清空或忽略 message。</summary>
        public bool TryAutoAddSizeForSelection(out string message)
        {
            message = "";
            try
            {
                AutoOverallDimensionsForSelectedView();
                if (!string.IsNullOrEmpty(strError))
                {
                    message = strError;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        /// <summary>对指定视图标注水平/竖直总体尺寸（newdrw 等自动化出图调用，无需预先选中视图）。</summary>
        public bool TryAutoAddSizeForView(View swView, out string message)
        {
            message = "";
            try
            {
                var swDraw = swModel as DrawingDoc;
                if (swDraw == null)
                {
                    message = "当前文档不是工程图。";
                    return false;
                }

                if (swView == null)
                {
                    message = "视图为空。";
                    return false;
                }

                ProcessView(swDraw, swView, true, true);
                if (!string.IsNullOrEmpty(strError))
                {
                    message = strError;
                    return false;
                }

                swModel.ClearSelection2(true);
                swModel.GraphicsRedraw2();
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        /// <summary>对指定视图执行 1040 选中视图标总长宽（newdrw 自动化出图调用）。</summary>
        public static void runForView(SldWorks swApp, ModelDoc2 drawingModel, View view)
        {
            if (swApp == null || drawingModel == null || view == null)
            {
                Console.WriteLine("[overall_size] 参数无效，跳过标注。");
                return;
            }

            var adder = new AddSizeDimensionForDrawing(swApp, drawingModel);
            if (!adder.TryAutoAddSizeForView(view, out string err))
            {
                Console.WriteLine(
                    $"[overall_size] 视图[{view.Name}] 标注失败：{(string.IsNullOrEmpty(err) ? "未知原因" : err)}");
                return;
            }

            Console.WriteLine($"[overall_size] 视图[{view.Name}] 已标注总长宽");
        }

        /// <summary>仅处理「选中视图」：水平 + 竖直总体尺寸。</summary>
        public void AutoOverallDimensionsForSelectedView()
        {
            strError = "";
            var swDraw = swModel as DrawingDoc;
            if (swDraw == null)
            {
                strError = "当前文档不是工程图。";
                return;
            }

            var swSelMgr = (SelectionMgr)swModel.SelectionManager;
            if (swSelMgr == null || swSelMgr.GetSelectedObjectCount() < 1)
            {
                strError = "请先在图形区域选中一个工程图视图。";
                return;
            }

            if (swSelMgr.GetSelectedObjectType3(1, -1) != (int)swSelectType_e.swSelDRAWINGVIEWS)
            {
                strError = "请选中视图边框（工程图视图），再执行命令。";
                return;
            }

            var swView = (View)swSelMgr.GetSelectedObject(1);
            if (swView == null)
            {
                strError = "无法取得所选视图。";
                return;
            }

            ProcessView(swDraw, swView, true, true);

            swModel.ClearSelection2(true);
            swModel.GraphicsRedraw2();
        }

        private void ProcessView(DrawingDoc swDraw, View swView, bool placeHorDim, bool placeVerDim)
        {
            var swPcoll = new List<Vertex>();

            swModel.ClearSelection2(true);

            var refModel = swView.ReferencedDocument;
            if (refModel == null)
            {
                strError = "视图无关联模型，无法标注。";
                return;
            }

            var vComps = (object[])swView.GetVisibleComponents();
            if (vComps == null || swView.GetVisibleComponentCount() < 1)
            {
                strError = "视图中没有可见零部件几何，无法取边包络。";
                return;
            }

            MathTransform swViewXform = ViewMathTransform(swDraw, swView);
            if (swViewXform == null)
            {
                strError = "无法计算视图变换矩阵。";
                return;
            }

            for (int j = 0; j < swView.GetVisibleComponentCount(); j++)
            {
                var vEdges = (object[])swView.GetVisibleEntities((Component2)vComps[j], (int)swViewEntityType_e.swViewEntityType_Edge);
                if (vEdges == null)
                    continue;

                swSelData = (SelectData)swModel.ISelectionManager.CreateSelectData();
                for (int itr = 0; itr < vEdges.Length; itr++)
                {
                    var swCurve = (Curve)((Edge)vEdges[itr]).GetCurve();
                    if (swCurve == null || swCurve.IsCircle())
                        continue;

                    var startVertex = (Vertex)((Edge)vEdges[itr]).GetStartVertex();
                    var endVertex = (Vertex)((Edge)vEdges[itr]).GetEndVertex();

                    if (startVertex != null)
                        swPcoll.Add(startVertex);
                    if (endVertex != null)
                        swPcoll.Add(endVertex);
                }
            }

            if (swPcoll.Count <= 0)
            {
                strError = "未收集到直线边的端点，无法标注包络尺寸。";
                return;
            }

            int refType = refModel.GetType();
            Entity swEntXmax = FindExtremun(0, "max", swPcoll, refType, swViewXform);
            Entity swEntXmin = FindExtremun(0, "min", swPcoll, refType, swViewXform);
            Entity swEntYmax = FindExtremun(1, "max", swPcoll, refType, swViewXform);
            Entity swEntYmin = FindExtremun(1, "min", swPcoll, refType, swViewXform);

            var vBounds = (double[])swView.GetOutline();
            if (vBounds == null || vBounds.Length < 4)
            {
                strError = "无法读取视图轮廓。";
                return;
            }

            if (placeHorDim)
                PlaceOverallDimension(swModel, swEntXmax, swEntXmin, "Horizontal", vBounds);
            if (placeVerDim)
                PlaceOverallDimension(swModel, swEntYmax, swEntYmin, "Vertical", vBounds);
        }

        private void PlaceOverallDimension(ModelDoc2 model, Entity swVertex1, Entity swVertex2, string dimOrientation, double[] vBounds)
        {
            double dblConvFactor = GetUnitConvFactor(model);
            if (dblConvFactor <= 0)
                dblConvFactor = 0.001;

            double horDelta = _horOffsetBase * dblConvFactor;
            double verDelta = _verOffsetBase * dblConvFactor;

            model.ClearSelection2(true);

            swVertex1.Select4(false, swSelData);
            swVertex2.Select4(true, swSelData);
            double xpos, ypos;

            if (dimOrientation == "Horizontal")
            {
                xpos = (vBounds[0] + vBounds[2]) / 2.0;
                ypos = DimOnTop ? (vBounds[3] + horDelta) : (vBounds[1] - horDelta);
                model.AddHorizontalDimension2(xpos, ypos, 0);
            }
            else if (dimOrientation == "Vertical")
            {
                ypos = (vBounds[1] + vBounds[3]) / 2.0;
                xpos = DimOnLeft ? (vBounds[0] - verDelta) : (vBounds[2] + verDelta);
                model.AddVerticalDimension2(xpos, ypos, 0);
            }
        }

        private static double GetUnitConvFactor(ModelDoc2 model)
        {
            var lenUnit = model.GetUserPreferenceIntegerValue((int)swUserPreferenceIntegerValue_e.swUnitsLinear);
            return lenUnit switch
            {
                0 => 0.001,
                1 => 0.01,
                2 => 1,
                3 => 0.0254,
                4 => 0.3048,
                5 => -1,
                6 => 0.0000000001,
                7 => 0.000000001,
                8 => 0.000001,
                9 => 0.00254,
                10 => 0.00000254,
                _ => -1
            };
        }


        private Entity FindExtremun(int axis, string minMax, List<Vertex> swPcoll, int swViewType, MathTransform swViewXform)
        {
            var swVertex = swPcoll[0];
            var vPt = PointCoordinates(swVertex, swViewType, swViewXform);
            var extr = vPt[axis];

            for (int i = 0; i < swPcoll.Count; i++)
            {
                vPt = PointCoordinates(swPcoll[i], swViewType, swViewXform);

                if (minMax == "max" && vPt[axis] > extr)
                {
                    extr = vPt[axis];
                    swVertex = swPcoll[i];
                }
                else if (minMax == "min" && vPt[axis] < extr)
                {
                    extr = vPt[axis];
                    swVertex = swPcoll[i];
                }
            }

            return swVertex as Entity;
        }

        private double[] PointCoordinates(Vertex swVertex, int swViewType, MathTransform swViewXform)
        {
            var swMathUtils = swApp.IGetMathUtility();
            var vPt = (double[])swVertex.GetPoint();
            var swMathPt = (MathPoint)swMathUtils.CreatePoint(vPt);

            if (swViewType == (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                var swComp = (Component2)(swVertex as Entity).GetComponent();

                if (swComp != null)
                {
                    MathTransform swCompXform = swComp.Transform2;
                    MathTransform swTotalXForm = (MathTransform)swCompXform.Multiply(swViewXform);
                    swMathPt = (MathPoint)swMathPt.MultiplyTransform(swTotalXForm);
                }
            }
            else
            {
                swMathPt = (MathPoint)swMathPt.MultiplyTransform(swViewXform);
            }

            return (double[])swMathPt.ArrayData;
        }

        private MathTransform ViewMathTransform(DrawingDoc swDraw, View swView)
        {
            try
            {
                var swViewXform = (MathTransform)swView.ModelToViewTransform;
                var swSheetView = (View)swDraw.GetFirstView();
                var swSheetXform = (MathTransform)swSheetView.ModelToViewTransform;

                var viewMatrix = (double[])swSheetXform.ArrayData;
                viewMatrix[12] = 1;
                var swMathUtil = (MathUtility)swApp.GetMathUtility();
                swSheetXform = (MathTransform)swMathUtil.CreateTransform(viewMatrix);
                return (MathTransform)swViewXform.Multiply(swSheetXform.Inverse());
            }
            catch
            {
                return null;
            }
        }
    }
}
