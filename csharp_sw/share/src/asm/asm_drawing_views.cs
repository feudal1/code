using System;
using System.Collections.Generic;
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
        public static View? CreateAssemblyFrontView(DrawingDoc drawingDoc, string modelPath, double x, double y, bool showExploded = false)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体主视图",
                showExploded,
                "*前视",
                "*Front");
        }

        /// <summary>装配体工程图三视图中的俯视图。</summary>
        public static View? CreateAssemblyTopView(DrawingDoc drawingDoc, string modelPath, double x, double y, bool showExploded = false)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体俯视图",
                showExploded,
                "*上视",
                "*Top");
        }

        /// <summary>装配体工程图三视图中的右视图。</summary>
        public static View? CreateAssemblyRightView(DrawingDoc drawingDoc, string modelPath, double x, double y, bool showExploded = false)
        {
            return CreateStandardView(
                drawingDoc,
                modelPath,
                x,
                y,
                "装配体右视图",
                showExploded,
                "*右视",
                "*Right");
        }

        /// <summary>1008 右下角爆炸等轴侧视图；由调用方保证装配体已有爆炸视图（创建后自动按爆炸状态显示，并自适应缩小到目标框内）。</summary>
        public static View? CreateExplodedIsometricView(
            DrawingDoc drawingDoc,
            string modelPath,
            double x,
            double y,
            double maxWidth,
            double maxHeight)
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
                    ApplyExplodedState(view);
                    ApplyTangentEdgesVisible(view);
                    FitViewIntoBox(drawingDoc, view, x, y, maxWidth, maxHeight);
                    Console.WriteLine($"已创建爆炸等轴侧视图（{viewName}）位置=右下角 模型={Path.GetFileName(modelPath)}");
                    return view;
                }
            }

            Console.WriteLine(
                $"警告：爆炸等轴侧视图创建失败，模型={Path.GetFileName(modelPath)}，已尝试：*等轴侧 / *等轴测 / *Isometric");
            return null;
        }

        /// <summary>
        /// 将视图等比缩放到目标框内：包络小则放大撑满、大则缩小适配（比例钳 0.05~2.5），
        /// 并把包络中心对回 (centerX, centerY)。用于爆炸等轴侧等包络尺寸不可控的视图。
        /// </summary>
        public static void FitViewIntoBox(
            DrawingDoc drawingDoc,
            View view,
            double centerX,
            double centerY,
            double maxWidth,
            double maxHeight)
        {
            try
            {
                ModelDoc2 drawingModel = (ModelDoc2)drawingDoc;
                // 先重建，让爆炸状态生效后再读包络，否则尺寸是未爆炸的旧值
                drawingModel.EditRebuild3();

                if (!TryGetOutlineSize(view, out double width, out double height))
                {
                    Console.WriteLine($"警告：视图 {view.Name} 读取包络失败或尺寸异常，保持当前比例");
                    return;
                }

                double ratio = Math.Min(maxWidth / width, maxHeight / height);
                ratio = Math.Max(0.05, Math.Min(ratio, 2.5));
                if (Math.Abs(ratio - 1) <= 0.001)
                {
                    Console.WriteLine(
                        $"视图 {view.Name} 包络 {width:F3}×{height:F3} 恰好适配目标框 {maxWidth:F3}×{maxHeight:F3}，保持当前比例");
                    return;
                }

                ScaleViewByRatio(view, ratio);
                drawingModel.EditRebuild3();
                CenterViewOutline(view, centerX, centerY);
                Console.WriteLine(
                    $"视图 {view.Name} 适配目标框 {maxWidth:F3}×{maxHeight:F3}（×{ratio:F2}），中心对回 ({centerX:F3},{centerY:F3})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：视图 {view.Name} 自适应缩放失败：{ex.Message}");
            }
        }

        // A4 横向图框安全范围与视图间距（米）；底部留出 BOM / 右下角信息表区域
        private const double SheetSafeLeft = 0.020;
        private const double SheetSafeRight = 0.290;
        private const double SheetSafeTop = 0.198;
        private const double SheetTableSafeBottom = 0.032;
        private const double ViewGap = 0.008;

        /// <summary>
        /// 爆炸布局统一算比例并排布：三视图按各自包络统一缩小（只缩不放，同比例对齐），
        /// 前视贴左上、右视紧接其右、俯视贴左下；缩放后把各视图包络中心对到计算出的位置，充分利用左侧图幅。
        /// 返回右下角剩余空档（中心 + 宽高，米）：上界=右视下缘、左界=俯视右缘、下界=信息表安全线、右界=图框，
        /// 供爆炸等轴侧放大到撑满；测量失败返回 null。
        /// </summary>
        public static (double cx, double cy, double w, double h)? FitAssemblyViewsToSheet(
            ModelDoc2 drawingModel,
            View? frontView,
            View? topView,
            View? rightView)
        {
            try
            {
                drawingModel.EditRebuild3();

                bool okF = TryGetOutlineSize(frontView, out double wf, out double hf);
                bool okT = TryGetOutlineSize(topView, out double wt, out double ht);
                bool okR = TryGetOutlineSize(rightView, out double wr, out double hr);
                if (!okF)
                {
                    Console.WriteLine("警告：前视包络读取失败，跳过爆炸布局统一缩放");
                    return null;
                }

                double availW = SheetSafeRight - SheetSafeLeft;
                double bandH = SheetSafeTop - SheetTableSafeBottom;
                // 从 +∞ 起取所有约束的最小值：包络小时放大填满图幅、太大时缩小避让（钳 0.05~2.5）
                double scale = double.MaxValue;
                void Limit(double avail, double size, string reason)
                {
                    if (size <= 0 || avail <= 0)
                    {
                        return;
                    }
                    double s = avail / size;
                    if (s < scale)
                    {
                        scale = s;
                        Console.WriteLine($"比例约束[{reason}]：可用 {avail:F3} / 包络 {size:F3} -> {s:F2}");
                    }
                }

                Limit(availW - ViewGap, wf + wr, "前+右宽");
                Limit(bandH - ViewGap, hf + ht, "前+俯高");
                Limit(bandH - ViewGap, hr + ht, "右+俯高");

                // 视图太小时放大填满图幅（中间不空），太大时缩小避让；上限防过度放大
                if (double.IsInfinity(scale))
                {
                    Console.WriteLine("警告：视图包络均未测得，保持当前比例");
                    scale = 1.0;
                }
                scale = Math.Max(0.05, Math.Min(scale, 2.5));

                // 左对齐排布：前视列贴左图框（用足左侧空间），右视接其右，俯视左下
                double fx = SheetSafeLeft + wf * scale / 2;
                double fy = SheetSafeTop - hf * scale / 2;
                double rx = SheetSafeLeft + wf * scale + ViewGap + wr * scale / 2;
                double ry = SheetSafeTop - hr * scale / 2;
                double tx = SheetSafeLeft + wt * scale / 2;
                double ty = SheetTableSafeBottom + ht * scale / 2;

                if (Math.Abs(scale - 1) > 0.001)
                {
                    Console.WriteLine($"爆炸布局：三视图统一调整比例 ×{scale:F2}");
                    if (frontView != null)
                    {
                        ScaleViewByRatio(frontView, scale);
                    }
                    if (topView != null)
                    {
                        ScaleViewByRatio(topView, scale);
                    }
                    if (rightView != null)
                    {
                        ScaleViewByRatio(rightView, scale);
                    }
                    drawingModel.EditRebuild3();
                }
                else
                {
                    Console.WriteLine("爆炸布局：视图包络恰好适配可用区域，保持当前比例");
                }

                if (frontView != null)
                {
                    CenterViewOutline(frontView, fx, fy);
                }
                if (topView != null)
                {
                    CenterViewOutline(topView, tx, ty);
                }
                if (rightView != null)
                {
                    CenterViewOutline(rightView, rx, ry);
                }
                drawingModel.EditRebuild3();
                Console.WriteLine(
                    $"爆炸布局：前视({fx:F3},{fy:F3}) 右视({rx:F3},{ry:F3}) 俯视({tx:F3},{ty:F3})");

                // 右下角剩余空档：左界=俯视右缘、上界=右视下缘、下界=信息表顶安全线、右界=图框
                double freeLeft = (okT ? tx + wt * scale / 2 : 0.170) + ViewGap;
                double freeTop = SheetSafeTop - ViewGap;
                if (okR)
                {
                    freeTop = Math.Min(freeTop, ry - hr * scale / 2 - ViewGap);
                }
                double freeBottom = SheetTableSafeBottom + 0.008;
                double freeRight = SheetSafeRight - 0.002;
                double freeW = freeRight - freeLeft;
                double freeH = freeTop - freeBottom;
                if (freeW < 0.03 || freeH < 0.03)
                {
                    Console.WriteLine($"警告：右下角空档过小（{freeW:F3}×{freeH:F3}），等轴侧用固定小框");
                    return null;
                }
                Console.WriteLine($"爆炸布局：右下角空档 ({freeLeft:F3},{freeBottom:F3}) 尺寸 {freeW:F3}×{freeH:F3}");
                return ((freeLeft + freeRight) / 2, (freeBottom + freeTop) / 2, freeW, freeH);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：爆炸布局统一缩放失败：{ex.Message}");
                return null;
            }
        }

        /// <summary>读取视图包络宽高（米）；需要准确包络时由调用方先重建。</summary>
        private static bool TryGetOutlineSize(View? view, out double width, out double height)
        {
            width = 0;
            height = 0;
            if (view == null)
            {
                return false;
            }
            if (view.GetOutline() is not double[] outline || outline.Length < 4)
            {
                return false;
            }
            width = outline[2] - outline[0];
            height = outline[3] - outline[1];
            return width > 0 && height > 0;
        }

        /// <summary>
        /// 按比例系数缩放视图：用 ScaleRatio（实际比例系数，2 即 2:1）做乘除；
        /// 不用 ScaleDecimal——它在 1~2 区间分不清「小数比例」还是「分母比例」，放大可能被当成缩小。
        /// </summary>
        private static void ScaleViewByRatio(View view, double ratio)
        {
            try
            {
                double before = Convert.ToDouble(view.ScaleRatio);
                view.ScaleRatio = before * ratio;
                Console.WriteLine($"视图 {view.Name} 比例系数 {before:F3} -> {Convert.ToDouble(view.ScaleRatio):F3}（×{ratio:F2}）");
            }
            catch (Exception)
            {
                double before = view.ScaleDecimal;
                view.ScaleDecimal = before > 1.0 ? before / ratio : before * ratio;
                Console.WriteLine($"视图 {view.Name} 比例 {before} -> {view.ScaleDecimal}（×{ratio:F2}，ScaleRatio 回退）");
            }
        }

        /// <summary>把视图包络中心平移到目标点，消除缩放锚点偏差。</summary>
        private static void CenterViewOutline(View view, double centerX, double centerY)
        {
            if (view.GetOutline() is double[] outline && outline.Length >= 4
                && view.Position is double[] pos && pos.Length >= 2)
            {
                double cx = (outline[0] + outline[2]) / 2;
                double cy = (outline[1] + outline[3]) / 2;
                view.Position = new double[] { pos[0] + centerX - cx, pos[1] + centerY - cy };
            }
        }

        /// <summary>装配体（活动配置）是否定义了爆炸视图（爆炸特征）。</summary>
        public static bool HasExplodedView(ModelDoc2 asmDoc)
        {
            try
            {
                if (asmDoc == null || asmDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    return false;
                }

                AssemblyDoc asm = (AssemblyDoc)asmDoc;
                int count = asm.GetExplodedViewCount();
                if (count <= 0)
                {
                    return false;
                }

                List<string> names = new List<string>();
                if (asm.GetExplodedViewNames() is string[] nameArray)
                {
                    names.AddRange(nameArray);
                }
                Console.WriteLine($"检测到爆炸视图 {count} 个：{string.Join("、", names)}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：检测爆炸视图失败，按无爆炸处理：{ex.Message}");
                return false;
            }
        }

        /// <summary>让工程图视图按爆炸状态显示（「显示在爆炸或模型断开状态」）。</summary>
        private static void ApplyExplodedState(View view)
        {
            try
            {
                bool before = view.IsExploded();
                if (view.ShowExploded(true))
                {
                    Console.WriteLine($"视图 {view.Name} 爆炸显示：{before} -> true");
                }
                else
                {
                    Console.WriteLine($"警告：视图 {view.Name} 设置爆炸显示失败（引用配置可能没有爆炸视图）");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：视图 {view.Name} 设置爆炸显示异常：{ex.Message}");
            }
        }

        private static View? CreateStandardView(
            DrawingDoc drawingDoc,
            string modelPath,
            double x,
            double y,
            string label,
            bool showExploded,
            params string[] viewNames)
        {
            foreach (string viewName in viewNames)
            {
                View? view = drawingDoc.CreateDrawViewFromModelView3(modelPath, viewName, x, y, 0);
                if (view != null)
                {
                    if (showExploded)
                    {
                        ApplyExplodedState(view);
                    }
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
