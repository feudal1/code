using System;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>装配体工程图视图创建（斜二测等）。</summary>
    public static class asm_drawing_views
    {
        /// <summary>斜二测（Dimetric / 二等角三角法）视角；依次尝试中文/英文模型视图名。</summary>
        public static View? CreateDimetricView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            string[] viewNames =
            {
                "*斜二测",
                "*斜二测视",
                "*二等角三角法",
                "*Dimetric",
            };

            foreach (string viewName in viewNames)
            {
                View? view = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (view != null)
                {
                    ApplyTangentEdgesVisible(view);
                    Console.WriteLine($"已创建斜二测视图（{viewName}）模型={Path.GetFileName(modelPath)}");
                    return view;
                }
            }

            Console.WriteLine(
                $"警告：斜二测视图创建失败，模型={Path.GetFileName(modelPath)}，已尝试：*斜二测 / *斜二测视 / *二等角三角法 / *Dimetric");
            return null;
        }

        /// <summary>1008 装配体工程图主视图：*等轴侧（中文 SW 标准名）。</summary>
        public static View? CreateAssemblyMainView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            string[] viewNames =
            {
                "*等轴侧",
                "*等轴测",
                "*Isometric",
            };

            foreach (string viewName in viewNames)
            {
                View? view = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (view != null)
                {
                    ApplyTangentEdgesVisible(view);
                    Console.WriteLine($"已创建装配体主视图（{viewName}）模型={Path.GetFileName(modelPath)}");
                    return view;
                }
            }

            Console.WriteLine(
                $"错误：装配体主视图创建失败，模型={Path.GetFileName(modelPath)}，已尝试：*等轴侧 / *等轴测 / *Isometric");
            return null;
        }

        /// <summary>装配体工程图三视图中的主视图（前视）。</summary>
        public static View? CreateAssemblyFrontView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体主视图",
                "*前视",
                "*Front");
        }

        /// <summary>装配体工程图三视图中的俯视图。</summary>
        public static View? CreateAssemblyTopView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体俯视图",
                "*上视",
                "*Top");
        }

        /// <summary>装配体工程图三视图中的右视图。</summary>
        public static View? CreateAssemblyRightView(DrawingDoc drawingDoc, string modelPath, double x, double y)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体右视图",
                "*右视",
                "*Right");
        }

        private static View? CreateStandardView(
            DrawingDoc drawingDoc,
            string modelPath,
            double x,
            double y,
            string label,
            params string[] viewNames)
        {
            foreach (string viewName in viewNames)
            {
                View? view = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (view != null)
                {
                    ApplyTangentEdgesVisible(view);
                    Console.WriteLine($"已创建{label}（{viewName}）模型={Path.GetFileName(modelPath)}");
                    return view;
                }
            }

            Console.WriteLine($"警告：{label}创建失败，模型={Path.GetFileName(modelPath)}");
            return null;
        }

        /// <summary>新建视图后显示切边（相切边），避免继承模板/模型视图的「隐藏」默认。</summary>
        private static void ApplyTangentEdgesVisible(View view)
        {
            int before = view.GetDisplayTangentEdges2();
            view.SetDisplayTangentEdges2((int)swDisplayTangentEdges_e.swTangentEdgesVisible);
            Console.WriteLine(
                $"视图 {view.Name} 切边显示：{before} -> {(int)swDisplayTangentEdges_e.swTangentEdgesVisible}");
        }

        private const double AssemblyMainViewScaleMultiplier = 1.5;

        /// <summary>将视图比例设为图纸比例的 <see cref="AssemblyMainViewScaleMultiplier"/> 倍（模型显示更大）。</summary>
        public static void ApplyDocumentScaleMultiplier(View view)
        {
            double before = view.ScaleDecimal;
            // ScaleDecimal ≤1 为小数比例（1:5→0.2）；>1 为比例分母（1:5→5）
            if (before > 1.0)
            {
                view.ScaleDecimal = before / AssemblyMainViewScaleMultiplier;
            }
            else if (before > 0)
            {
                view.ScaleDecimal = before * AssemblyMainViewScaleMultiplier;
            }

            Console.WriteLine(
                $"视图 {view.Name} 比例 ScaleDecimal: {before} -> {view.ScaleDecimal}（文档比例 {AssemblyMainViewScaleMultiplier} 倍）");
        }
    }
}
