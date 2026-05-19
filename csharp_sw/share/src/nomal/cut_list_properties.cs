using System;
using System.Globalization;
using System.Text;
using SolidWorks.Interop.sldworks;

namespace tools
{
    /// <summary>从切割清单自定义属性解析出的钣金尺寸（单位 mm / mm²，与 SW 界面一致）。</summary>
    public readonly struct CutListItemMeasurements
    {
        public double BoundingBoxLength { get; }
        public double BoundingBoxWidth { get; }
        public double SheetMetalThickness { get; }
        public double BlankBoundingBoxArea { get; }
        public bool HasBlankBoundingBoxArea { get; }
        public bool IsSheetMetal { get; }

        public CutListItemMeasurements(
            double boundingBoxLength,
            double boundingBoxWidth,
            double sheetMetalThickness,
            double blankBoundingBoxArea,
            bool hasBlankBoundingBoxArea,
            bool isSheetMetal)
        {
            BoundingBoxLength = boundingBoxLength;
            BoundingBoxWidth = boundingBoxWidth;
            SheetMetalThickness = sheetMetalThickness;
            BlankBoundingBoxArea = blankBoundingBoxArea;
            HasBlankBoundingBoxArea = hasBlankBoundingBoxArea;
            IsSheetMetal = isSheetMetal;
        }
    }

    /// <summary>SolidWorks 切割清单项自定义属性名（中文/英文界面）；优先读 <c>GetAll3</c> 的 resolved 求值，失败时对已知中/英文属性名逐条 <c>Get2</c> 回退。</summary>
    public static class CutListProperties
    {
        private static readonly string[] ThicknessPropertyNames =
        {
            "钣金厚度",
            "Sheet Metal Thickness",
            "厚度",
            "Thickness",
        };

        private static readonly string[] BoundingBoxLengthPropertyNames =
        {
            "边界框长度",
            "Bounding Box Length",
        };

        private static readonly string[] BoundingBoxWidthPropertyNames =
        {
            "边界框宽度",
            "Bounding Box Width",
        };

        private static readonly string[] BlankBoundingBoxAreaPropertyNames =
        {
            "边界框区域-空白",
            "边界框区域 - 空白",
            "Bounding Box Area-Blank",
            "Bounding Box Area - Blank",
        };
        /// <summary>属性名规范化：去空格/标点，小写，便于中英文别名匹配。</summary>
        public static string NormalizePropertyKey(string? propName)
        {
            if (string.IsNullOrWhiteSpace(propName))
            {
                return "";
            }

            var sb = new StringBuilder(propName.Length);
            foreach (char c in propName.Trim())
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }

            return sb.ToString();
        }

        public static bool IsSheetMetalThickness(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0)
            {
                return false;
            }

            if (string.Equals(k, "厚度", StringComparison.Ordinal)
                || string.Equals(k, "thickness", StringComparison.Ordinal))
            {
                return true;
            }

            return k.Contains("sheetmetalthickness")
                || (k.Contains("thickness") && k.Contains("sheet"))
                || string.Equals(k, "钣金厚度", StringComparison.Ordinal);
        }

        public static bool IsBoundingBoxLength(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            return k.Contains("boundingboxlength")
                || string.Equals(k, "边界框长度", StringComparison.Ordinal);
        }

        public static bool IsBoundingBoxWidth(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            return k.Contains("boundingboxwidth")
                || string.Equals(k, "边界框宽度", StringComparison.Ordinal);
        }

        /// <summary>表面积：SW 英文 <c>Bounding Box Area-Blank</c>，中文「边界框区域-空白」等；排除不含 blank 的 Bounding Box Area。</summary>
        public static bool IsBlankBoundingBoxArea(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0 || !k.Contains("blank"))
            {
                return false;
            }

            if (k.Contains("boundingboxarea") || k.Contains("bboxarea"))
            {
                return true;
            }

            return k.Contains("边界框") && k.Contains("空白");
        }

        /// <summary>从切割清单 CustomPropertyManager 读取属性；公式项用 resolved 求值结果。</summary>
        public static bool TryReadItemMeasurements(CustomPropertyManager? manager, out CutListItemMeasurements measurements)
        {
            measurements = default;
            if (manager == null)
            {
                return false;
            }

            object? vPropNames = null;
            object? vPropTypes = null;
            object? vPropValues = null;
            object? resolved = null;
            object? linkProp = null;
            manager.GetAll3(ref vPropNames, ref vPropTypes, ref vPropValues, ref resolved, ref linkProp);

            if (vPropNames is not string[] propNames || propNames.Length == 0)
            {
                return false;
            }

            string[]? rawValues = vPropValues as string[];
            string[]? resolvedValues = resolved as string[];

            double length = 0;
            double width = 0;
            double thickness = 0;
            double blankArea = 0;
            bool hasBlank = false;
            bool isSheetMetal = false;

            for (int j = 0; j < propNames.Length; j++)
            {
                string raw = GetPropertyValueAt(rawValues, resolvedValues, j);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                if (IsBoundingBoxLength(propNames[j]) && TryParseNumeric(raw, out double lenVal))
                {
                    length = lenVal;
                }

                if (IsBoundingBoxWidth(propNames[j]) && TryParseNumeric(raw, out double widVal))
                {
                    width = widVal;
                }

                if (IsBlankBoundingBoxArea(propNames[j]) && TryParseNumeric(raw, out double areaVal))
                {
                    blankArea = areaVal;
                    hasBlank = true;
                }

                if (IsSheetMetalThickness(propNames[j]) && TryParseNumeric(raw, out double tVal) && tVal > 0.1)
                {
                    thickness = tVal;
                    isSheetMetal = true;
                }
            }

            ApplyMeasurementFallbacksFromGet2(manager, ref length, ref width, ref thickness, ref blankArea, ref hasBlank, ref isSheetMetal);

            measurements = new CutListItemMeasurements(length, width, thickness, blankArea, hasBlank, isSheetMetal);
            return isSheetMetal;
        }

        /// <summary><c>GetAll3</c> 的 resolved 为空（公式未批量求值）时，对已知属性名逐条 <c>Get2</c> 读取求值结果。</summary>
        private static void ApplyMeasurementFallbacksFromGet2(
            CustomPropertyManager manager,
            ref double length,
            ref double width,
            ref double thickness,
            ref double blankArea,
            ref bool hasBlank,
            ref bool isSheetMetal)
        {
            if (!isSheetMetal)
            {
                foreach (string name in ThicknessPropertyNames)
                {
                    if (TryGetResolvedPropertyValue(manager, name, out string tStr)
                        && TryParseNumeric(tStr, out double tVal)
                        && tVal > 0.1)
                    {
                        thickness = tVal;
                        isSheetMetal = true;
                        break;
                    }
                }
            }

            if (length <= 0)
            {
                foreach (string name in BoundingBoxLengthPropertyNames)
                {
                    if (TryGetResolvedPropertyValue(manager, name, out string lenStr)
                        && TryParseNumeric(lenStr, out double lenVal)
                        && lenVal > 0)
                    {
                        length = lenVal;
                        break;
                    }
                }
            }

            if (width <= 0)
            {
                foreach (string name in BoundingBoxWidthPropertyNames)
                {
                    if (TryGetResolvedPropertyValue(manager, name, out string widStr)
                        && TryParseNumeric(widStr, out double widVal)
                        && widVal > 0)
                    {
                        width = widVal;
                        break;
                    }
                }
            }

            if (!hasBlank)
            {
                foreach (string name in BlankBoundingBoxAreaPropertyNames)
                {
                    if (TryGetResolvedPropertyValue(manager, name, out string areaStr)
                        && TryParseNumeric(areaStr, out double areaVal)
                        && areaVal > 0)
                    {
                        blankArea = areaVal;
                        hasBlank = true;
                        break;
                    }
                }
            }
        }

        private static bool TryGetResolvedPropertyValue(CustomPropertyManager manager, string propName, out string value)
        {
            value = "";
            if (manager == null || string.IsNullOrWhiteSpace(propName))
            {
                return false;
            }

            try
            {
                manager.Get2(propName, out string fieldVal, out string resolvedVal);
                string? resolvedText = resolvedVal?.Trim();
                if (!string.IsNullOrEmpty(resolvedText) && !LooksLikeSwPropertyFormula(resolvedText))
                {
                    value = resolvedText;
                    return true;
                }

                string? rawText = fieldVal?.Trim();
                if (!string.IsNullOrEmpty(rawText) && !LooksLikeSwPropertyFormula(rawText))
                {
                    value = rawText;
                    return true;
                }
            }
            catch
            {
                // 属性不存在或 API 失败
            }

            return false;
        }

        /// <summary>优先 resolved（公式求值），否则 raw；跳过仍为 SW 公式串的值。</summary>
        public static string GetPropertyValueAt(string[]? rawValues, string[]? resolvedValues, int index)
        {
            if (resolvedValues != null && index >= 0 && index < resolvedValues.Length)
            {
                string? resolvedText = resolvedValues[index]?.Trim();
                if (!string.IsNullOrEmpty(resolvedText) && !LooksLikeSwPropertyFormula(resolvedText))
                {
                    return resolvedText;
                }
            }

            if (rawValues != null && index >= 0 && index < rawValues.Length)
            {
                string? rawText = rawValues[index]?.Trim();
                if (!string.IsNullOrEmpty(rawText) && !LooksLikeSwPropertyFormula(rawText))
                {
                    return rawText;
                }
            }

            return "";
        }

        private static bool LooksLikeSwPropertyFormula(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string t = text.Trim();
            return t.StartsWith("\"", StringComparison.Ordinal)
                || t.IndexOf("@@@", StringComparison.Ordinal) >= 0
                || t.StartsWith("SW-", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>解析切割清单属性值中的数值（可能带单位或空格）。</summary>
        public static bool TryParseNumeric(string? raw, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string s = raw.Trim().Replace(',', '.');
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            if (double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            {
                return true;
            }

            var token = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (token.Length == 0 && (c == '-' || c == '+'))
                {
                    token.Append(c);
                    continue;
                }

                if (char.IsDigit(c) || c == '.' || c == 'e' || c == 'E')
                {
                    token.Append(c);
                    continue;
                }

                if (token.Length > 0)
                {
                    break;
                }
            }

            string t = token.ToString();
            return t.Length > 0
                && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>由切割清单测量值生成 BOM「规格尺寸」字符串（长×宽×厚，升序排列）。</summary>
        public static string FormatSheetMetalDimensionDisplay(CutListItemMeasurements m, Func<double, string> formatDimension)
        {
            if (m.BoundingBoxLength <= 0 || m.BoundingBoxWidth <= 0 || m.SheetMetalThickness <= 0)
            {
                return "";
            }

            double maxLength = Math.Max(m.BoundingBoxLength, m.BoundingBoxWidth);
            double minLength = Math.Min(m.BoundingBoxLength, m.BoundingBoxWidth);
            double[] dimensions = new double[] { maxLength, minLength, m.SheetMetalThickness };
            Array.Sort(dimensions);
            return $"{formatDimension(dimensions[0])}x{formatDimension(dimensions[1])}x{formatDimension(dimensions[2])}";
        }
    }
}
