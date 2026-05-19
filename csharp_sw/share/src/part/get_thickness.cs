using System;
using System.Diagnostics;
using System.Globalization;
using SolidWorks.Interop.sldworks;

namespace tools
{
    public class get_thickness
    {
        static readonly string[] CustomInfoThicknessKeys =
        {
            "钣金厚度",
            "板厚",
            "厚度",
            "Thickness",
            "Sheet Metal Thickness",
            "材料厚度",
            "Material Thickness",
        };

        /// <summary>钣金特征厚度（mm）；无钣金时尝试文件/当前配置自定义属性；均为 0 则返回 0。</summary>
        public static double run(ModelDoc2 swModel)
        {
            if (swModel == null)
                return 0;

            try
            {
                double fromSm = TryGetSheetMetalThicknessMm(swModel);
                if (fromSm > 1e-9)
                {
                    Console.WriteLine("厚度:" + fromSm);
                    Debug.WriteLine("厚度:" + fromSm);
                    return Math.Round(fromSm, 2);
                }

                double fromProp = TryGetThicknessMmFromCustomInfo(swModel);
                if (fromProp > 1e-9)
                {
                    Console.WriteLine("厚度(自定义属性):" + fromProp);
                    Debug.WriteLine("厚度(自定义属性):" + fromProp);
                    return Math.Round(fromProp, 2);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"get_thickness 错误: {ex.Message}");
                Debug.WriteLine($"get_thickness 错误: {ex.Message}");
            }

            return 0;
        }

        static double TryGetSheetMetalThicknessMm(ModelDoc2 swModel)
        {
            Feature? swFeature = (Feature?)swModel.FirstFeature();
            while (swFeature != null)
            {
                string type2 = swFeature.GetTypeName2() ?? "";
                if (string.Equals(type2, "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    if (swFeature.GetDefinition() is SheetMetalFeatureData sm)
                    {
                        double tM = sm.Thickness;
                        if (tM > 1e-12)
                            return tM * 1000.0;
                    }

                    break;
                }

                swFeature = (Feature?)swFeature.GetNextFeature();
            }

            return 0;
        }

        static double TryGetThicknessMmFromCustomInfo(ModelDoc2 swModel)
        {
            string cfg = "";
            try
            {
                cfg = swModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
            }
            catch
            {
                cfg = "";
            }

            foreach (string key in CustomInfoThicknessKeys)
            {
                foreach (string scope in new[] { "", cfg })
                {
                    if (string.IsNullOrEmpty(key))
                        continue;
                    string raw;
                    try
                    {
                        raw = swModel.GetCustomInfoValue(scope, key) ?? "";
                    }
                    catch
                    {
                        continue;
                    }

                    if (TryParseThicknessMm(raw, out double mm) && mm > 1e-9)
                        return mm;
                }
            }

            return 0;
        }

        /// <summary>解析 “2.5”“2.5mm”“3,0” 等为毫米。</summary>
        static bool TryParseThicknessMm(string raw, out double mm)
        {
            mm = 0;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string s = raw.Trim();
            foreach (string suf in new[] { "mm", "MM", "毫米", "m" })
            {
                if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - suf.Length).Trim();
                    break;
                }
            }

            s = s.Replace(',', '.');

            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out mm))
                return true;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out mm);
        }
    }
}
