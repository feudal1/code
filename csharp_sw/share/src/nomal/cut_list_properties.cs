using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        /// <summary>切割清单项的实体级材质文本（若模型未写入则为空）。</summary>
        public string MaterialText { get; }

        public CutListItemMeasurements(
            double boundingBoxLength,
            double boundingBoxWidth,
            double sheetMetalThickness,
            double blankBoundingBoxArea,
            bool hasBlankBoundingBoxArea,
            bool isSheetMetal,
            string materialText = "")
        {
            BoundingBoxLength = boundingBoxLength;
            BoundingBoxWidth = boundingBoxWidth;
            SheetMetalThickness = sheetMetalThickness;
            BlankBoundingBoxArea = blankBoundingBoxArea;
            HasBlankBoundingBoxArea = hasBlankBoundingBoxArea;
            IsSheetMetal = isSheetMetal;
            MaterialText = materialText?.Trim() ?? "";
        }
    }

    /// <summary>SolidWorks 切割清单项自定义属性名（中文/英文界面）；优先读 <c>GetAll3</c> 的 resolved 求值，失败时对<strong>实际属性名</strong>及已知中/英文别名逐条 <c>Get2</c> 回退。</summary>
    public static class CutListProperties
    {
        private static int s_refreshOnceDepth;
        private static bool s_refreshOnceCompleted;

        /// <summary>
        /// 为一次 NewDRW 建立切割清单刷新作用域：首次进入时刷新一次，作用域内的重复读取只读缓存。
        /// SolidWorks 的 UpdateCutList 是 COM 重操作，必须避免每个实体/每个阶段重复调用。
        /// </summary>
        public static IDisposable BeginRefreshOnce(ModelDoc2? partModel)
        {
            bool outermost = s_refreshOnceDepth == 0;
            s_refreshOnceDepth++;
            if (outermost)
            {
                s_refreshOnceCompleted = false;
                RefreshModelCutList(partModel);
            }

            return new RefreshOnceScope();
        }

        private sealed class RefreshOnceScope : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                s_refreshOnceDepth = Math.Max(0, s_refreshOnceDepth - 1);
                if (s_refreshOnceDepth == 0)
                {
                    s_refreshOnceCompleted = false;
                }
            }
        }

        private static void RefreshModelCutList(ModelDoc2? partModel)
        {
            if (partModel == null || partModel.GetType() != (int)SolidWorks.Interop.swconst.swDocumentTypes_e.swDocPART)
            {
                s_refreshOnceCompleted = true;
                return;
            }

            try
            {
                Feature? feature = (Feature?)partModel.FirstFeature();
                while (feature != null)
                {
                    if (string.Equals(feature.GetTypeName2(), "SolidBodyFolder", StringComparison.OrdinalIgnoreCase))
                    {
                        PrepareCutListFolder(feature.GetSpecificFeature2() as BodyFolder);
                        return;
                    }

                    feature = (Feature?)feature.GetNextFeature();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RefreshModelCutList: {ex.Message}");
            }
            finally
            {
                s_refreshOnceCompleted = true;
            }
        }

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

        private static readonly string[] MaterialPropertyNames =
        {
            "材料",
            "材质",
            "Material",
            "SW-Material",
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
                || k.Contains("钣金厚度");
        }

        public static bool IsBoundingBoxLength(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0)
            {
                return false;
            }

            if (k.Contains("boundingboxlength") || k.Contains("边界框长度"))
            {
                return true;
            }

            // 中文界面变体、或属性名带前缀（如 HTML/公式残留）；排除「切割长度」
            if (k.Contains("边界框") && k.Contains("长度") && !k.Contains("切割"))
            {
                return true;
            }

            return k.Contains("bounding") && k.Contains("length") && !k.Contains("cutting");
        }

        public static bool IsBoundingBoxWidth(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0)
            {
                return false;
            }

            if (k.Contains("boundingboxwidth") || k.Contains("边界框宽度"))
            {
                return true;
            }

            if (k.Contains("边界框") && k.Contains("宽度"))
            {
                return true;
            }

            return k.Contains("bounding") && k.Contains("width");
        }

        public static bool IsMaterialProperty(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0)
            {
                return false;
            }

            return k.Equals("材料", StringComparison.Ordinal)
                || k.Equals("材质", StringComparison.Ordinal)
                || k.Equals("material", StringComparison.Ordinal)
                || k.Equals("swmaterial", StringComparison.Ordinal);
        }

        /// <summary>表面积：SW 英文 <c>Bounding Box Area-Blank</c>，中文「边界框区域-空白」等；排除不含 blank/空白 的普通 Bounding Box Area。</summary>
        public static bool IsBlankBoundingBoxArea(string? propName)
        {
            string k = NormalizePropertyKey(propName);
            if (k.Length == 0)
            {
                return false;
            }

            if (k.Contains("blank") && (k.Contains("boundingboxarea") || k.Contains("bboxarea")))
            {
                return true;
            }

            return k.Contains("边界框") && k.Contains("空白");
        }

        /// <summary>打开自动切割清单并 <see cref="IBodyFolder.UpdateCutList"/>，使 SW-链接公式在 API 批读前求值（与界面「评估的值」列一致）。</summary>
        public static void PrepareCutListFolder(BodyFolder? bodyFolder)
        {
            if (bodyFolder == null)
            {
                return;
            }

            if (s_refreshOnceDepth > 0 && s_refreshOnceCompleted)
            {
                return;
            }

            try
            {
                bodyFolder.SetAutomaticCutList(true);
                bodyFolder.SetAutomaticUpdate(true);
                bodyFolder.UpdateCutList();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PrepareCutListFolder: {ex.Message}");
            }
            finally
            {
                if (s_refreshOnceDepth > 0)
                {
                    s_refreshOnceCompleted = true;
                }
            }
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
            string materialText = "";

            var lengthNames = new List<string>();
            var widthNames = new List<string>();
            var thicknessNames = new List<string>();
            var blankAreaNames = new List<string>();
            var materialNames = new List<string>();

            for (int j = 0; j < propNames.Length; j++)
            {
                string propName = propNames[j] ?? "";
                if (string.IsNullOrWhiteSpace(propName))
                {
                    continue;
                }

                if (IsBoundingBoxLength(propName))
                {
                    AddUniqueName(lengthNames, propName);
                }

                if (IsBoundingBoxWidth(propName))
                {
                    AddUniqueName(widthNames, propName);
                }

                if (IsSheetMetalThickness(propName))
                {
                    AddUniqueName(thicknessNames, propName);
                }

                if (IsBlankBoundingBoxArea(propName))
                {
                    AddUniqueName(blankAreaNames, propName);
                }

                if (IsMaterialProperty(propName))
                {
                    AddUniqueName(materialNames, propName);
                }

                string raw = GetPropertyValueAt(rawValues, resolvedValues, j);
                if (string.IsNullOrWhiteSpace(raw)
                    && TryGetResolvedPropertyValue(manager, propName, out string fromGet2))
                {
                    raw = fromGet2;
                }

                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                if (IsBoundingBoxLength(propName) && TryParseNumeric(raw, out double lenVal) && lenVal > 0)
                {
                    length = lenVal;
                }

                if (IsBoundingBoxWidth(propName) && TryParseNumeric(raw, out double widVal) && widVal > 0)
                {
                    width = widVal;
                }

                if (IsBlankBoundingBoxArea(propName) && TryParseNumeric(raw, out double areaVal) && areaVal > 0)
                {
                    blankArea = areaVal;
                    hasBlank = true;
                }

                if (IsSheetMetalThickness(propName) && TryParseNumeric(raw, out double tVal) && tVal > 0.1)
                {
                    thickness = tVal;
                    isSheetMetal = true;
                }

                if (IsMaterialProperty(propName) && materialText.Length == 0)
                {
                    materialText = raw.Trim();
                }
            }

            ApplyMeasurementFallbacksFromGet2(
                manager,
                lengthNames,
                widthNames,
                thicknessNames,
                blankAreaNames,
                materialNames,
                ref length,
                ref width,
                ref thickness,
                ref blankArea,
                ref hasBlank,
                ref isSheetMetal,
                ref materialText);

            measurements = new CutListItemMeasurements(
                length,
                width,
                thickness,
                blankArea,
                hasBlank,
                isSheetMetal,
                materialText);
            return isSheetMetal;
        }

        /// <summary><c>GetAll3</c> 批量数组未求值时：先按切割清单里<strong>实际属性名</strong>，再按已知中/英文别名逐条 <c>Get2</c>。</summary>
        private static void ApplyMeasurementFallbacksFromGet2(
            CustomPropertyManager manager,
            IReadOnlyList<string> discoveredLengthNames,
            IReadOnlyList<string> discoveredWidthNames,
            IReadOnlyList<string> discoveredThicknessNames,
            IReadOnlyList<string> discoveredBlankAreaNames,
            IReadOnlyList<string> discoveredMaterialNames,
            ref double length,
            ref double width,
            ref double thickness,
            ref double blankArea,
            ref bool hasBlank,
            ref bool isSheetMetal,
            ref string materialText)
        {
            if (!isSheetMetal)
            {
                if (TryReadFirstNumeric(manager, discoveredThicknessNames, ThicknessPropertyNames, 0.1, out double tVal))
                {
                    thickness = tVal;
                    isSheetMetal = true;
                }
            }

            if (materialText.Length == 0)
            {
                TryReadFirstText(manager, discoveredMaterialNames, MaterialPropertyNames, out materialText);
            }

            if (length <= 0)
            {
                TryReadFirstNumeric(manager, discoveredLengthNames, BoundingBoxLengthPropertyNames, 0, out length);
            }

            if (width <= 0)
            {
                TryReadFirstNumeric(manager, discoveredWidthNames, BoundingBoxWidthPropertyNames, 0, out width);
            }

            if (!hasBlank)
            {
                if (TryReadFirstNumeric(manager, discoveredBlankAreaNames, BlankBoundingBoxAreaPropertyNames, 0, out double areaVal))
                {
                    blankArea = areaVal;
                    hasBlank = true;
                }
            }
        }

        private static bool TryReadFirstText(
            CustomPropertyManager manager,
            IReadOnlyList<string> discoveredNames,
            IReadOnlyList<string> canonicalNames,
            out string value)
        {
            value = "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IReadOnlyList<string> names in new[] { discoveredNames, canonicalNames })
            {
                if (names == null)
                {
                    continue;
                }

                foreach (string name in names)
                {
                    if (string.IsNullOrWhiteSpace(name) || !seen.Add(name.Trim()))
                    {
                        continue;
                    }

                    if (TryGetResolvedPropertyValue(manager, name.Trim(), out string text)
                        && !string.IsNullOrWhiteSpace(text))
                    {
                        value = text.Trim();
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryReadFirstNumeric(
            CustomPropertyManager manager,
            IReadOnlyList<string> discoveredNames,
            IReadOnlyList<string> canonicalNames,
            double minValue,
            out double value)
        {
            value = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (discoveredNames != null)
            {
                foreach (string name in discoveredNames)
                {
                    if (!TryReadNumericByName(manager, name, minValue, seen, out value))
                    {
                        continue;
                    }

                    return true;
                }
            }

            foreach (string name in canonicalNames)
            {
                if (TryReadNumericByName(manager, name, minValue, seen, out value))
                {
                    return true;
                }
            }

            value = 0;
            return false;
        }

        private static bool TryReadNumericByName(
            CustomPropertyManager manager,
            string? propName,
            double minValue,
            HashSet<string> seen,
            out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(propName) || !seen.Add(propName.Trim()))
            {
                return false;
            }

            if (!TryGetResolvedPropertyValue(manager, propName.Trim(), out string text))
            {
                return false;
            }

            if (!TryParseNumeric(text, out value))
            {
                return false;
            }

            return value > minValue;
        }

        private static void AddUniqueName(List<string> names, string propName)
        {
            string trimmed = propName.Trim();
            if (trimmed.Length == 0)
            {
                return;
            }

            foreach (string existing in names)
            {
                if (string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            names.Add(trimmed);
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
                // 装配体 BOM 批读时 Get2 常只返回 "SW-边界框长度@@@…" 公式串；Get6(useCached=false) 可拿到「评估的值」
                manager.Get6(propName, false, out string val6, out string resolved6, out _, out _);
                if (TryPickResolvedPropertyText(resolved6, out value) || TryPickResolvedPropertyText(val6, out value))
                {
                    return true;
                }

                manager.Get2(propName, out string fieldVal, out string resolvedVal);
                if (TryPickResolvedPropertyText(resolvedVal, out value) || TryPickResolvedPropertyText(fieldVal, out value))
                {
                    return true;
                }
            }
            catch
            {
                // 属性不存在或 API 失败
            }

            return false;
        }

        private static bool TryPickResolvedPropertyText(string? candidate, out string value)
        {
            value = "";
            string? text = candidate?.Trim();
            if (string.IsNullOrEmpty(text) || LooksLikeSwPropertyFormula(text))
            {
                return false;
            }

            value = text;
            return true;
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
