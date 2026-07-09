using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>
    /// 边线法兰位置检查结果。
    /// </summary>
    public sealed class EdgeFlangePositionCheckResult
    {
        /// <summary>边线法兰总数（含子特征中发现的）。</summary>
        public int EdgeFlangeCount { get; set; }

        /// <summary>true 表示所有边线法兰法兰位置都是"包板厚"（Material Outside）。</summary>
        public bool AllWrapped { get; set; }

        /// <summary>法兰位置不是包板厚的特征描述列表（特征名 + 当前位置说明）。</summary>
        public List<string> NonWrappedFeatures { get; set; } = new List<string>();

        /// <summary>读取法兰位置时出错的描述列表（特征名 + 错误信息）。</summary>
        public List<string> ErrorFeatures { get; set; } = new List<string>();

        /// <summary>错误信息（整个检查流程级别，如文档类型不对）。</summary>
        public string? ErrorMessage { get; set; }

        /// <summary>零件名称（用于展示）。</summary>
        public string PartName { get; set; } = "";

        /// <summary>
        /// 格式化弹窗消息。
        /// </summary>
        public string FormatMessage()
        {
            if (!string.IsNullOrWhiteSpace(ErrorMessage))
            {
                return ErrorMessage;
            }

            if (EdgeFlangeCount == 0)
            {
                return $"零件「{PartName}」中没有边线法兰特征。";
            }

            if (AllWrapped)
            {
                return $"零件「{PartName}」中全部 {EdgeFlangeCount} 个边线法兰的法兰位置都是包板厚，可直接改板厚。";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"零件「{PartName}」共有 {EdgeFlangeCount} 个边线法兰，以下法兰位置不是包板厚：");

            foreach (string desc in NonWrappedFeatures)
            {
                sb.AppendLine($"  · {desc}");
            }

            if (ErrorFeatures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("以下法兰读取位置时出错：");
                foreach (string desc in ErrorFeatures)
                {
                    sb.AppendLine($"  · {desc}");
                }
            }

            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// 检查零件中所有边线法兰特征的法兰位置是否为"包板厚"（Material Outside）。
    /// 如果全部都是包板厚，说明改板厚时法兰位置会自动适应，可以直接改。
    /// </summary>
    public static class EdgeFlangePositionChecker
    {
        /// <summary>
        /// Material Outside = 1，即"包板厚"。
        /// 参考 swFlangePositionType_e: 0=MaterialInside, 1=MaterialOutside, 2=BendOutside, 3=BendFromVirtualSharp。
        /// </summary>
        private const int FlangePositionMaterialOutside = 1;

        /// <summary>
        /// 边线法兰特征类型名（GetTypeName2 返回值），涵盖不同 SW 版本的可能名称。
        /// </summary>
        private static readonly HashSet<string> EdgeFlangeTypeNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "EdgeFlange",     // SW 标准名称
            "SMEdgeFlange",   // 旧版/SheetMetal 前缀变体
            "Edge-Flange",    // 名称分隔变体
        };

        /// <summary>
        /// 检查当前零件中所有边线法兰的法兰位置。
        /// </summary>
        public static EdgeFlangePositionCheckResult CheckAllEdgeFlanges(ModelDoc2 partDoc)
        {
            var result = new EdgeFlangePositionCheckResult();

            if (partDoc == null)
            {
                result.ErrorMessage = "没有打开的文档。";
                return result;
            }

            if (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                result.ErrorMessage = "当前文档不是零件，本命令仅适用于零件。";
                return result;
            }

            result.PartName = partDoc.GetTitle() ?? Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? "") ?? "未知零件";

            var part = (PartDoc)partDoc;
            Feature? feat = part.FirstFeature() as Feature;

            while (feat != null)
            {
                CheckFeatureAndSubFeatures(feat, result);
                feat = feat.GetNextFeature() as Feature;
            }

            result.AllWrapped = result.EdgeFlangeCount > 0
                && result.NonWrappedFeatures.Count == 0
                && result.ErrorFeatures.Count == 0;

            return result;
        }

        private static void CheckFeatureAndSubFeatures(Feature feat, EdgeFlangePositionCheckResult result)
        {
            string typeName;
            try
            {
                typeName = feat.GetTypeName2()?.Trim() ?? "";
            }
            catch
            {
                // 无法读取类型名，跳过
                typeName = "";
            }

            if (EdgeFlangeTypeNames.Contains(typeName))
            {
                result.EdgeFlangeCount++;
                string featName;
                try
                {
                    featName = feat.Name?.Trim() ?? "(无名)";
                }
                catch
                {
                    featName = "(无名)";
                }

                string? positionError = TryCheckFlangePosition(feat, out int position, out bool isPositionReadable);
                if (positionError != null)
                {
                    result.ErrorFeatures.Add($"{featName}（{positionError}）");
                }
                else if (isPositionReadable && position != FlangePositionMaterialOutside)
                {
                    string posDesc = GetFlangePositionDescription(position);
                    result.NonWrappedFeatures.Add($"{featName}（法兰位置：{posDesc}）");
                }
                // position == MaterialOutside → 包板厚，无需记录
            }

            // 递归检查子特征
            Feature? sub = feat.GetFirstSubFeature() as Feature;
            while (sub != null)
            {
                CheckFeatureAndSubFeatures(sub, result);
                sub = sub.GetNextSubFeature() as Feature;
            }
        }

        /// <summary>
        /// 尝试读取边线法兰的 Position 属性。
        /// 返回 null 表示读取成功；返回非 null 字符串表示错误信息。
        /// </summary>
        private static string? TryCheckFlangePosition(Feature feat, out int position, out bool isPositionReadable)
        {
            position = -1;
            isPositionReadable = false;

            try
            {
                object? def = feat.GetDefinition();
                if (def == null)
                {
                    return "GetDefinition 返回 null";
                }

                // 使用 COM IDispatch 动态访问 Position 属性
                dynamic dynDef = def;
                try
                {
                    position = (int)dynDef.Position;
                    isPositionReadable = true;
                    return null;
                }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    // 没有 Position 属性，尝试其他方式
                }
                catch (Exception ex)
                {
                    return $"读取 Position 失败：{ex.Message}";
                }

                // 回退：尝试通过反射获取 Position
                try
                {
                    Type defType = def.GetType();
                    var posProp = defType.GetProperty("Position");
                    if (posProp != null)
                    {
                        object? posVal = posProp.GetValue(def);
                        if (posVal != null)
                        {
                            position = Convert.ToInt32(posVal);
                            isPositionReadable = true;
                            return null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    return $"反射读取 Position 失败：{ex.Message}";
                }

                return "无法读取法兰位置属性";
            }
            catch (Exception ex)
            {
                return $"读取法兰定义失败：{ex.Message}";
            }
        }

        /// <summary>
        /// 法兰位置枚举值 → 中文描述。
        /// </summary>
        private static string GetFlangePositionDescription(int position)
        {
            return position switch
            {
                0 => "材料在内",
                1 => "材料在外（包板厚）",
                2 => "折弯在外",
                3 => "虚拟交点",
                _ => $"未知（{position}）",
            };
        }
    }
}
