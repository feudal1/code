using System;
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