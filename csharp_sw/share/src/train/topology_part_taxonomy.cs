using System;

namespace tools
{
    /// <summary>
    /// 拓扑零件两级分类：基础型材（方管/钣金件/机加件/其他/外购件）与功能构件（支撑板/固定梁等）互不混用。
    /// </summary>
    public static class TopologyPartTaxonomy
    {
        public const string BaseProfileLabelKey = "基础型材";
        public const string FunctionalComponentLabelKey = "功能构件";
        /// <summary>历史字段，读取时按值分流到基础型材或功能构件。</summary>
        public const string LegacyPartCategoryLabelKey = "零件类别";
        /// <summary>零件面上的功能名称（如 轴承孔面）。</summary>
        public const string FaceNameLabelKey = "面名称";

        public static readonly string[] DefaultFaceNameCategories =
        {
            "轴承孔面",
            "普通孔面",
            "配合面",
            "轴承轴面",
            "外攻牙面",
            "内攻牙面"
        };

        public const string ExternalTapFaceName = "外攻牙面";
        public const string InternalTapFaceName = "内攻牙面";

        public static bool IsExternalTapFaceLabel(string? value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && value.IndexOf("外攻牙", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsInternalTapFaceLabel(string? value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && value.IndexOf("内攻牙", StringComparison.OrdinalIgnoreCase) >= 0
                && !IsExternalTapFaceLabel(value);
        }

        public static bool IsTapFaceLabel(string? value)
            => IsExternalTapFaceLabel(value) || IsInternalTapFaceLabel(value);

        public static readonly string[] StandardBaseProfiles = { "方管", "钣金件", "机加件", "其他", "外购件" };

        public static bool IsBaseProfile(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string v = value.Trim();
            if (string.Equals(v, "方管", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "管件", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(v, "钣金件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "钣金", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(v, "机加件", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(v, "其他", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "其它", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(v, "外购件", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public static string NormalizeBaseProfile(string value)
        {
            string v = value.Trim();
            if (string.Equals(v, "管件", StringComparison.OrdinalIgnoreCase))
            {
                return "方管";
            }

            if (string.Equals(v, "钣金", StringComparison.OrdinalIgnoreCase))
            {
                return "钣金件";
            }

            if (string.Equals(v, "其它", StringComparison.OrdinalIgnoreCase))
            {
                return "其他";
            }

            if (string.Equals(v, "方管", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "钣金件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "机加件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "其他", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "外购件", StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }

            return v;
        }

        /// <summary>将 BOM「类别」列映射为标准基础型材名；无法映射时返回 null。</summary>
        public static string? TryMapBomCategoryToBaseProfile(string? bomCategory)
        {
            if (string.IsNullOrWhiteSpace(bomCategory))
            {
                return null;
            }

            string c = bomCategory.Trim();
            if (c.Contains("钣金"))
            {
                return "钣金件";
            }

            if (c.Contains("管件") || c.Contains("方管"))
            {
                return "方管";
            }

            if (c.Contains("机加"))
            {
                return "机加件";
            }

            if (string.Equals(c, "其他", StringComparison.OrdinalIgnoreCase)
                || c.Contains("其它"))
            {
                return "其他";
            }

            if (string.Equals(c, "外购件", StringComparison.OrdinalIgnoreCase)
                || c.Contains("外购"))
            {
                return "外购件";
            }

            return null;
        }
    }
}
