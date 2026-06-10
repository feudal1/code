using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using System.Text;

namespace tools
{
    public class get_thickness_from_solidfolder
    {

        static public double run(ModelDoc2 swModel)
        {
            try
            {
 
              
                Feature swFeature = (Feature)swModel.FirstFeature();

                while (swFeature != null)
                {
                    if (swFeature.GetTypeName2() == "SolidBodyFolder")
                    {
                        IBodyFolder swBodyFolder = (IBodyFolder)swFeature.GetSpecificFeature2();
                        CutListProperties.PrepareCutListFolder((BodyFolder)swBodyFolder);

                        // 获取实体数量
                        int bodyCount = swBodyFolder.GetBodyCount();
                        Debug.WriteLine("实体数量：" + bodyCount);

                        // 遍历子特征获取自定义属性
                        Feature subfeat = (Feature)swFeature.GetFirstSubFeature();

                        while (subfeat != null)
                        {
                            if (CutListProperties.TryReadItemMeasurements(subfeat.CustomPropertyManager, out CutListItemMeasurements meas)
                                && meas.SheetMetalThickness > 1e-9)
                            {
                                double thickness = Math.Round(meas.SheetMetalThickness, 2);
                                Console.WriteLine("厚度：" + thickness);
                                return thickness;
                            }

                            subfeat = (Feature)subfeat.GetNextSubFeature();
                        }
                        return 0;

                    }

                    swFeature = (Feature)swFeature.GetNextFeature();
                }

                Console.WriteLine("未找到板厚信息");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine("提示：请确保 SolidWorks 正在运行。");
            }

            return 0;
        }

    }
}