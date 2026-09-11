using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 零件尺寸工具类 - 用于获取零件的长宽高尺寸
    /// </summary>
    public class PartDimensionHelper
    {
        /// <summary>
        /// 对所有实体 <see cref="Body2.GetBodyBox"/> 做轴对齐并集（与零件坐标系对齐），不含草图/参考几何等。
        /// 与 <see cref="PartDoc.GetPartBox"/> 不同：后者会把非实体范围算进包围盒，方管等件易出现截面尺寸偏大。
        /// </summary>
        private static bool TryGetSolidBodiesUnionBoxUserUnits(PartDoc partDoc, out double xmin, out double ymin, out double zmin, out double xmax, out double ymax, out double zmax)
        {
            xmin = ymin = zmin = 0;
            xmax = ymax = zmax = 0;
            if (partDoc == null)
            {
                return false;
            }

            object raw = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false);
            if (raw is not object[] arr || arr.Length == 0)
            {
                return false;
            }

            double bxmin = double.PositiveInfinity;
            double bymin = double.PositiveInfinity;
            double bzmin = double.PositiveInfinity;
            double bxmax = double.NegativeInfinity;
            double bymax = double.NegativeInfinity;
            double bzmax = double.NegativeInfinity;
            bool any = false;

            foreach (object o in arr)
            {
                if (o is not Body2 body)
                {
                    continue;
                }

                object bbObj;
                try
                {
                    bbObj = body.GetBodyBox();
                }
                catch
                {
                    continue;
                }

                double[] bb = bbObj as double[];
                if (bb == null || bb.Length < 6)
                {
                    continue;
                }

                bxmin = Math.Min(bxmin, bb[0]);
                bymin = Math.Min(bymin, bb[1]);
                bzmin = Math.Min(bzmin, bb[2]);
                bxmax = Math.Max(bxmax, bb[3]);
                bymax = Math.Max(bymax, bb[4]);
                bzmax = Math.Max(bzmax, bb[5]);
                any = true;
            }

            if (!any)
            {
                return false;
            }

            xmin = bxmin;
            ymin = bymin;
            zmin = bzmin;
            xmax = bxmax;
            ymax = bymax;
            zmax = bzmax;
            return true;
        }

        /// <summary>
        /// 零件<strong>自身坐标系</strong>轴对齐包围盒角点（米）：
        /// [Xmin,Ymin,Zmin,Xmax,Ymax,Zmax]。优先实体并集，无实体时回退 <see cref="PartDoc.GetPartBox"/>(true)。
        /// 勿用装配体中 <c>Component2.GetBox</c>（那是父装配 AABB）。
        /// </summary>
        public static bool TryGetPartLocalBoxMeters(PartDoc partDoc, out double[] box6)
        {
            box6 = Array.Empty<double>();
            if (partDoc == null)
            {
                return false;
            }

            try
            {
                if (TryGetSolidBodiesUnionBoxUserUnits(
                        partDoc,
                        out double xmin,
                        out double ymin,
                        out double zmin,
                        out double xmax,
                        out double ymax,
                        out double zmax))
                {
                    box6 = new[] { xmin, ymin, zmin, xmax, ymax, zmax };
                    return true;
                }

                object boxObj = partDoc.GetPartBox(true);
                if (boxObj is double[] box && box.Length >= 6)
                {
                    box6 = new[] { box[0], box[1], box[2], box[3], box[4], box[5] };
                    return true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"TryGetPartLocalBoxMeters: {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// 获取零件的边界框尺寸（长、宽、高），单位毫米。
        /// 优先用<strong>实体并集</strong>（与 BOM 方管规格一致）；无实体时回退 <see cref="PartDoc.GetPartBox"/>。
        /// </summary>
        /// <param name="partDoc">零件文档对象</param>
        /// <returns>包含长、宽、高的元组 (length, width, height)，单位为毫米</returns>
        public static (double length, double width, double height) GetPartDimensions(PartDoc partDoc)
        {
            try
            {
                if (partDoc == null)
                {
                    Console.WriteLine("错误：零件文档为空");
                    return (0, 0, 0);
                }

                if (!TryGetPartLocalBoxMeters(partDoc, out double[] boxArray) || boxArray.Length < 6)
                {
                    Console.WriteLine("警告：无法获取零件边界框");
                    return (0, 0, 0);
                }

                // [Xmin, Ymin, Zmin, Xmax, Ymax, Zmax]，用户单位多为米 → mm
                double length = Math.Abs(boxArray[3] - boxArray[0]) * 1000.0;
                double width = Math.Abs(boxArray[4] - boxArray[1]) * 1000.0;
                double height = Math.Abs(boxArray[5] - boxArray[2]) * 1000.0;

                return (Math.Round(length, 2), Math.Round(width, 2), Math.Round(height, 2));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"获取零件尺寸时出错：{ex.Message}");
                return (0, 0, 0);
            }
        }

        /// <summary>圆柱半径一致判定容差（米，0.01mm）；半径不同视为阶梯轴，不算圆柱。</summary>
        private const double CylinderRadiusTolMeters = 1e-5;

        /// <summary>圆柱/锥面轴线平行判定点积下限。</summary>
        private const double CylinderAxisParallelDot = 0.999999;

        /// <summary>
        /// 圆柱形零件判定并输出规格「Ø直径x长度」（毫米，直径符号与 CNC 面标注一致用 Ø）。
        /// 判定（仅单实体）：所有面都是平面、锥面（端倒角，轴线须与圆柱同轴）或半径/轴线一致的圆柱侧面；
        /// 半径不同（阶梯轴）、球/环/自由曲面、多实体均不算圆柱，返回 false 维持长×宽×高。
        /// </summary>
        public static bool TryFormatCylinderSpecDisplay(PartDoc partDoc, out string spec)
        {
            spec = "";
            try
            {
                if (partDoc == null)
                {
                    return false;
                }

                if (partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) is not object[] bodies
                    || bodies.Length != 1
                    || bodies[0] is not Body2 body)
                {
                    return false;
                }

                if (body.GetFaces() is not object[] faces || faces.Length == 0)
                {
                    return false;
                }

                double radiusM = -1;
                double[]? axis = null;
                var coneAxes = new List<double[]>();
                foreach (object f in faces)
                {
                    if (f is not Face2 face)
                    {
                        return false;
                    }

                    Surface? s = face.IGetSurface() ?? face.GetSurface() as Surface;
                    if (s == null)
                    {
                        return false;
                    }

                    if (s.IsPlane())
                    {
                        continue;
                    }

                    bool isCylinder = s.IsCylinder();
                    if (!isCylinder && !s.IsCone())
                    {
                        // 球/环/自由曲面等 → 不按圆柱
                        return false;
                    }

                    double[]? p = (isCylinder ? s.CylinderParams : s.ConeParams) as double[];
                    if (p == null || p.Length < 7)
                    {
                        return false;
                    }

                    double[]? a = NormalizeAxis(p[3], p[4], p[5]);
                    if (a == null)
                    {
                        return false;
                    }

                    if (isCylinder)
                    {
                        if (axis == null)
                        {
                            radiusM = p[6];
                            axis = a;
                        }
                        else if (Math.Abs(p[6] - radiusM) > CylinderRadiusTolMeters
                            || Math.Abs(Dot3(a, axis)) < CylinderAxisParallelDot)
                        {
                            // 半径不同（阶梯轴）或轴线不平行 → 不按圆柱
                            return false;
                        }
                    }
                    else
                    {
                        coneAxes.Add(a);
                    }
                }

                if (axis == null || radiusM <= 0)
                {
                    return false; // 没有圆柱面
                }

                foreach (double[] coneAxis in coneAxes)
                {
                    // 锥面（端倒角）轴线须与圆柱同轴
                    if (Math.Abs(Dot3(coneAxis, axis)) < CylinderAxisParallelDot)
                    {
                        return false;
                    }
                }

                double lengthM = GetExtentAlongAxisMeters(body, axis);
                if (lengthM <= 0)
                {
                    return false;
                }

                spec = $"Ø{FormatMmText(radiusM * 2000.0)}x{FormatMmText(lengthM * 1000.0)}";
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"TryFormatCylinderSpecDisplay: {ex.Message}");
                return false;
            }
        }

        private static double[]? NormalizeAxis(double x, double y, double z)
        {
            double len = Math.Sqrt(x * x + y * y + z * z);
            if (len < 1e-12)
            {
                return null;
            }

            return new[] { x / len, y / len, z / len };
        }

        private static double Dot3(double[] a, double[] b) =>
            a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        /// <summary>实体沿轴向长度（米）：两端极值点投影；失败时回退包围盒轴向投影（非轴对齐姿态会略偏大）。</summary>
        private static double GetExtentAlongAxisMeters(Body2 body, double[] axis)
        {
            try
            {
                body.GetExtremePoint(axis[0], axis[1], axis[2], out double px, out double py, out double pz);
                body.GetExtremePoint(-axis[0], -axis[1], -axis[2], out double qx, out double qy, out double qz);
                double len = Math.Abs((px - qx) * axis[0] + (py - qy) * axis[1] + (pz - qz) * axis[2]);
                if (len > 1e-9)
                {
                    return len;
                }
            }
            catch { }

            try
            {
                if (body.GetBodyBox() is double[] bb && bb.Length >= 6)
                {
                    double len = (bb[3] - bb[0]) * Math.Abs(axis[0])
                        + (bb[4] - bb[1]) * Math.Abs(axis[1])
                        + (bb[5] - bb[2]) * Math.Abs(axis[2]);
                    return Math.Abs(len);
                }
            }
            catch { }

            return 0;
        }

        /// <summary>与 BOM 规格一致：能取整返回整数，否则保留一位小数。</summary>
        private static string FormatMmText(double mm)
        {
            if (Math.Abs(mm - Math.Round(mm)) < 1e-9)
            {
                return ((int)Math.Round(mm)).ToString();
            }

            return mm.ToString("F1");
        }

        /// <summary>
        /// 根据零件名称获取零件文档并返回其尺寸
        /// </summary>
        /// <param name="swApp">SolidWorks应用程序对象</param>
        /// <param name="partName">零件名称（不含路径和扩展名）</param>
        /// <returns>包含长、宽、高的元组 (length, width, height)，单位为毫米</returns>
        public static (double length, double width, double height) GetPartDimensionsByName(SldWorks swApp, string partName)
        {
            try
            {
                if (swApp == null || string.IsNullOrEmpty(partName))
                {
                    Console.WriteLine("错误：参数无效");
                    return (0, 0, 0);
                }

                // 尝试查找已打开的文档
                ModelDoc2 modelDoc = null;
                
                // 遍历所有打开的文档查找匹配的零件
                object[] docs = (object[])swApp.GetDocuments();
                foreach (object docObj in docs)
                {
                    ModelDoc2 doc = (ModelDoc2)docObj;
                    if (doc != null && doc.GetType() == (int)swDocumentTypes_e.swDocPART)
                    {
                        string docTitle = System.IO.Path.GetFileNameWithoutExtension(doc.GetTitle());
                        if (docTitle.Equals(partName, StringComparison.OrdinalIgnoreCase))
                        {
                            modelDoc = doc;
                            break;
                        }
                    }
                }

                // 如果没有找到已打开的文档，尝试从文件系统查找
                if (modelDoc == null)
                {
                    // 这里可以添加从文件系统查找零件的逻辑
                    Console.WriteLine($"警告：未找到已打开的零件 '{partName}'");
                    return (0, 0, 0);
                }

                PartDoc partDoc = (PartDoc)modelDoc;
                return GetPartDimensions(partDoc);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"根据名称获取零件尺寸时出错：{ex.Message}");
                return (0, 0, 0);
            }
        }
    }
}