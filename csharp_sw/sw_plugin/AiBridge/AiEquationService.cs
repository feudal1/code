using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using tools;

namespace SolidWorksAddinStudy.AiBridge
{
    /// <summary>
    /// 特征尺寸信息（一条尺寸记录）。
    /// </summary>
    internal sealed class AiFeatureDimensionRow
    {
        public string FeatureName { get; set; } = "";
        public string FeatureTypeName { get; set; } = "";
        public string DimensionName { get; set; } = "";
        public string DimensionFullName { get; set; } = "";
        public double ValueMm { get; set; }
        public string ValueType { get; set; } = "";
        public int DimensionType { get; set; }
        /// <summary>该尺寸是否已被关联到全局变量（来自记忆库）。</summary>
        public string LinkedVariableName { get; set; } = "";
    }

    /// <summary>
    /// AI 方程式服务：读取所有特征尺寸、创建方程式、关联尺寸与方程式。
    /// 所有写操作（创建方程式、关联尺寸）均需用户通过 MessageBox 确认。
    /// </summary>
    internal static class AiEquationService
    {
        private static AiEquationLinkDatabase? _db;

        /// <summary>记忆库单例（懒加载）。</summary>
        private static AiEquationLinkDatabase Db => _db ??= new AiEquationLinkDatabase();

        /// <summary>
        /// 遍历零件/装配体的所有特征（含子特征），收集所有 DisplayDimension 尺寸，
        /// 并从记忆库附加每个尺寸的已关联变量名。
        /// </summary>
        public static List<AiFeatureDimensionRow> ReadAllFeatureDimensions(ModelDoc2 swModel)
        {
            var rows = new List<AiFeatureDimensionRow>();
            if (swModel == null) return rows;

            Feature? feat = swModel.FirstFeature() as Feature;
            while (feat != null)
            {
                CollectDimensionsFromFeature(feat, rows);
                feat = feat.GetNextFeature() as Feature;
            }

            // 从记忆库附加已关联变量名
            string partPath = swModel.GetPathName()?.Trim() ?? "";
            if (!string.IsNullOrEmpty(partPath) && rows.Count > 0)
            {
                try
                {
                    var links = Db.QueryByPartPath(partPath);
                    var linkMap = links
                        .Where(l => !string.IsNullOrEmpty(l.DimensionFullName))
                        .GroupBy(l => l.DimensionFullName)
                        .ToDictionary(g => g.Key, g => g.First().VariableName, StringComparer.OrdinalIgnoreCase);
                    foreach (var row in rows)
                    {
                        if (linkMap.TryGetValue(row.DimensionFullName, out var varName))
                            row.LinkedVariableName = varName;
                    }
                }
                catch { /* 记忆库查询失败不阻塞尺寸读取 */ }
            }

            return rows;
        }

        /// <summary>
        /// 从单个特征及其子特征中收集尺寸。
        /// </summary>
        private static void CollectDimensionsFromFeature(Feature feat, List<AiFeatureDimensionRow> rows)
        {
            string featName = feat.Name?.Trim() ?? "";
            string featType = feat.GetTypeName2()?.Trim() ?? "";

            // 从特征直接获取 DisplayDimension
            CollectDisplayDimensions(feat, featName, featType, rows);

            // 递归子特征
            Feature? subFeat = feat.GetFirstSubFeature() as Feature;
            while (subFeat != null)
            {
                CollectDimensionsFromFeature(subFeat, rows);
                subFeat = subFeat.GetNextSubFeature() as Feature;
            }
        }

        /// <summary>
        /// 从特征中遍历 DisplayDimension 链。
        /// </summary>
        private static void CollectDisplayDimensions(
            Feature feat, string featName, string featType,
            List<AiFeatureDimensionRow> rows)
        {
            object? dispDimObj = feat.GetFirstDisplayDimension();
            while (dispDimObj != null)
            {
                DisplayDimension? dispDim = dispDimObj as DisplayDimension;
                if (dispDim != null)
                {
                    var row = BuildDimensionRow(dispDim, featName, featType);
                    if (row != null)
                        rows.Add(row);
                }
                dispDimObj = feat.GetNextDisplayDimension(dispDim);
            }
        }

        /// <summary>
        /// 从 DisplayDimension 构建一条尺寸记录。
        /// </summary>
        private static AiFeatureDimensionRow? BuildDimensionRow(
            DisplayDimension dispDim, string featName, string featType)
        {
            Dimension? dim = dispDim.GetDimension() as Dimension;
            if (dim == null) return null;

            string fullName = dim.FullName?.Trim() ?? "";
            string shortName = dim.Name?.Trim() ?? "";
            if (string.IsNullOrEmpty(fullName))
                return null;

            double sysValue = dim.SystemValue;
            int dimType = dispDim.Type2;
            // 阵列数（类型 13）为无量纲整数，SystemValue 本身即为实际个数，不要乘 1000
            double mm = dimType == 13 ? sysValue : sysValue * 1000.0;

            string typeStr = DimensionTypeToString(dimType);

            return new AiFeatureDimensionRow
            {
                FeatureName = featName,
                FeatureTypeName = featType,
                DimensionName = shortName,
                DimensionFullName = fullName,
                ValueMm = Math.Round(mm, 4),
                ValueType = typeStr,
                DimensionType = dimType
            };
        }

        /// <summary>
        /// 尺寸类型枚举转中文描述。
        /// </summary>
        private static string DimensionTypeToString(int dimType)
        {
            switch (dimType)
            {
                case (int)swDimensionType_e.swLinearDimension:
                    return "线性";
                case (int)swDimensionType_e.swAngularDimension:
                    return "角度";
                case (int)swDimensionType_e.swRadialDimension:
                    return "半径";
                case (int)swDimensionType_e.swDiameterDimension:
                    return "直径";
                case (int)swDimensionType_e.swHorLinearDimension:
                    return "水平线性";
                case (int)swDimensionType_e.swVertLinearDimension:
                    return "垂直线性";
                case 13:
                    return "阵列数";
                default:
                    return dimType.ToString();
            }
        }

        // ─────────────────────────── 创建方程式 ───────────────────────────

        /// <summary>
        /// 创建一条全局变量方程式（需用户确认）。
        /// 格式: "变量名" = 表达式
        /// </summary>
        public static (bool ok, string message, int equationIndex) CreateEquation(
            ModelDoc2 swModel, string variableName, string expression, bool applyNow)
        {
            if (swModel == null)
                return (false, "模型文档为空", -1);

            if (string.IsNullOrWhiteSpace(variableName))
                return (false, "variableName 不能为空", -1);

            if (string.IsNullOrWhiteSpace(expression))
                return (false, "expression 不能为空", -1);

            variableName = variableName.Trim();
            expression = expression.Trim();

            // 用户确认
            string confirmMsg =
                $"【AI 请求创建方程式】\r\n\r\n" +
                $"变量名: {variableName}\r\n" +
                $"表达式: {expression}\r\n\r\n" +
                $"是否同意创建此方程式？";
            DialogResult dlg = MessageBox.Show(
                confirmMsg, "AI 创建方程式确认",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (dlg != DialogResult.Yes)
                return (false, "用户取消了创建方程式", -1);

            // 检查是否已存在同名变量
            EquationMgr? eqnMgr = swModel.GetEquationMgr() as EquationMgr;
            if (eqnMgr == null)
                return (false, "无法获取 EquationMgr", -1);

            int existingIndex = FindEquationByVariableName(eqnMgr, variableName);
            if (existingIndex >= 0)
            {
                eqnMgr.set_Equation(existingIndex, $"\"{variableName}\" = {expression}");
                if (applyNow) swModel.EditRebuild3();
                TryPersistEquation(swModel, variableName, expression, existingIndex);
                return (true,
                    $"变量 \"{variableName}\" 已存在（索引 {existingIndex}），已更新表达式为 {expression}",
                    existingIndex);
            }

            string equation = $"\"{variableName}\" = {expression}";
            int newIndex = eqnMgr.Add(-1, equation);
            if (newIndex < 0)
                return (false, $"EquationMgr.Add 失败（返回 {newIndex}）", -1);

            if (applyNow) swModel.EditRebuild3();
            TryPersistEquation(swModel, variableName, expression, newIndex);

            return (true,
                $"已创建方程式: \"{variableName}\" = {expression}（索引 {newIndex}）",
                newIndex);
        }

        // ─────────────────────────── 关联尺寸与方程式 ───────────────────────────

        /// <summary>
        /// 将尺寸关联到全局变量（需用户确认）。
        /// </summary>
        public static (bool ok, string message, int equationIndex) LinkDimensionToEquation(
            ModelDoc2 swModel, string dimensionFullName, string variableName, bool applyNow)
            => LinkDimensionToEquation(swModel, dimensionFullName, variableName, applyNow, confirm: true);

        public static (bool ok, string message, int equationIndex) LinkDimensionToEquation(
            ModelDoc2 swModel, string dimensionFullName, string variableName, bool applyNow, bool confirm)
        {
            if (swModel == null)
                return (false, "模型文档为空", -1);

            if (string.IsNullOrWhiteSpace(dimensionFullName))
                return (false, "dimensionFullName 不能为空", -1);

            if (string.IsNullOrWhiteSpace(variableName))
                return (false, "variableName 不能为空", -1);

            dimensionFullName = dimensionFullName.Trim();
            variableName = variableName.Trim();

            EquationMgr? eqnMgr = swModel.GetEquationMgr() as EquationMgr;
            if (eqnMgr == null)
                return (false, "无法获取 EquationMgr", -1);

            double dimValueMm = 0;
            string dimValueType = "";
            var dimInfo = FindDimensionByName(swModel, dimensionFullName);
            if (dimInfo != null)
            {
                dimValueMm = dimInfo.ValueMm;
                dimValueType = dimInfo.ValueType;
            }

            double varValueMm = 0;
            int varIdx = FindEquationByVariableName(eqnMgr, variableName);
            if (varIdx >= 0)
            {
                try { varValueMm = Math.Round(eqnMgr.get_Value(varIdx) * 1000.0, 4); }
                catch { }
            }

            string dimValueText = dimValueMm != 0 || dimInfo != null
                ? $"{dimValueMm} mm"
                : "（无法读取）";
            string varValueText = varIdx >= 0
                ? $"{varValueMm} mm"
                : "（变量不存在）";
            string changeText = dimValueMm != varValueMm
                ? $"{dimValueText} → {varValueText}"
                : dimValueText;
            string confirmMsg =
                $"【AI 请求关联尺寸与方程式】\r\n\r\n" +
                $"尺寸名: {dimensionFullName}\r\n" +
                $"当前值: {dimValueText}" +
                (string.IsNullOrEmpty(dimValueType) ? "" : $" ({dimValueType})") + "\r\n" +
                $"关联变量: {variableName}\r\n" +
                $"变量值: {varValueText}\r\n\r\n" +
                $"将使尺寸由全局变量驱动：{changeText}\r\n" +
                $"是否同意创建此关联？";
            if (confirm)
            {
                DialogResult dlg = MessageBox.Show(
                    confirmMsg, "AI 关联尺寸与方程式确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);
                if (dlg != DialogResult.Yes)
                    return (false, "用户取消了关联尺寸与方程式", -1);
            }

            if (varIdx < 0)
                return (false, $"全局变量 \"{variableName}\" 不存在，请先调用 ai_create_equation 创建", -1);

            string dimRefForEquation = dimensionFullName;
            int lastAt = dimensionFullName.LastIndexOf('@');
            if (lastAt > 0)
            {
                string afterAt = dimensionFullName.Substring(lastAt + 1);
                if (afterAt.Contains('.'))
                {
                    dimRefForEquation = dimensionFullName.Substring(0, lastAt);
                }
            }

            string dimEqName = $"\"{dimRefForEquation}\"";
            string varRef = $"\"{variableName}\"";
            int existingDimEq = FindEquationByLeftSide(eqnMgr, dimEqName);
            if (existingDimEq >= 0)
            {
                eqnMgr.set_Equation(existingDimEq, $"{dimEqName} = {varRef}");
                if (applyNow) swModel.EditRebuild3();
                TryPersistLink(swModel, dimensionFullName, variableName, $"{dimEqName} = {varRef}", existingDimEq);
                return (true,
                    $"尺寸 \"{dimensionFullName}\" 的关联方程已存在（索引 {existingDimEq}），已更新为 = {variableName}",
                    existingDimEq);
            }

            string equation = $"{dimEqName} = {varRef}";
            int newIndex = eqnMgr.Add(-1, equation);
            if (newIndex < 0)
                return (false, $"EquationMgr.Add 失败（返回 {newIndex}），方程式: {equation}", -1);

            if (applyNow) swModel.EditRebuild3();
            TryPersistLink(swModel, dimensionFullName, variableName, equation, newIndex);

            return (true,
                $"已关联: \"{dimensionFullName}\" = {variableName}（索引 {newIndex}）",
                newIndex);
        }

        // ─────────────────────────── 尺寸重命名 ───────────────────────────

        /// <summary>
        /// 修改尺寸的显示名称（标注名称）。
        /// </summary>
        public static (bool ok, string message, string dimensionFullName) RenameDimension(
            ModelDoc2 swModel, string dimensionFullName, string newName, bool applyNow)
        {
            if (swModel == null)
                return (false, "模型文档为空", "");

            if (string.IsNullOrWhiteSpace(dimensionFullName))
                return (false, "dimensionFullName 不能为空", "");

            if (string.IsNullOrWhiteSpace(newName))
                return (false, "newName 不能为空", "");

            dimensionFullName = dimensionFullName.Trim();
            newName = newName.Trim();

            // 查找 Dimension 对象
            var dim = FindDimensionObjectByName(swModel, dimensionFullName);
            if (dim == null)
                return (false, $"找不到尺寸: {dimensionFullName}", "");

            dim.Name = newName;
            if (applyNow)
                swModel.EditRebuild3();

            return (true, $"已将 {dimensionFullName} 重命名为 {newName}", dimensionFullName);
        }

        /// <summary>
        /// 修改尺寸的值（单位：毫米）。
        /// </summary>
        public static (bool ok, string message, string dimensionFullName) SetDimensionValue(
            ModelDoc2 swModel, string dimensionFullName, double valueMm, bool applyNow)
        {
            if (swModel == null)
                return (false, "模型文档为空", "");

            if (string.IsNullOrWhiteSpace(dimensionFullName))
                return (false, "dimensionFullName 不能为空", "");

            dimensionFullName = dimensionFullName.Trim();

            // 查找 Dimension 对象
            var dim = FindDimensionObjectByName(swModel, dimensionFullName);
            if (dim == null)
                return (false, $"找不到尺寸: {dimensionFullName}", "");

            // 读取尺寸类型，阵列数/个数为无量纲，不要按毫米转换
            var dimInfo = FindDimensionByName(swModel, dimensionFullName);
            bool isCount = dimInfo?.DimensionType == 13;
            double valueForSw = isCount ? valueMm : valueMm / 1000.0;
            int result = dim.SetSystemValue3(valueForSw, 0, null);
            if (result != 0)
                return (false, $"SetSystemValue3 返回错误码: {result} ({dimensionFullName})", "");

            string unitText = isCount ? "个" : "mm";
            if (applyNow)
                swModel.EditRebuild3();

            return (true, $"已将 {dimensionFullName} 改为 {valueMm} {unitText}", dimensionFullName);
        }

        // ─────────────────────────── 尺寸定位（可视化） ───────────────────────────

        /// <summary>尺寸定位结果。</summary>
        public sealed class AiShowDimensionResult
        {
            public bool Ok { get; set; }
            public string Message { get; set; } = "";
            /// <summary>dimension=选中尺寸本体；sketch=进入草图编辑后选中；feature=退化为选中所属特征。</summary>
            public string MatchLevel { get; set; } = "";
            public string FeatureName { get; set; } = "";
            public string FeatureTypeName { get; set; } = "";
            public string DimensionName { get; set; } = "";
            public string DimensionFullName { get; set; } = "";
            public string ValueText { get; set; } = "";
            /// <summary>诊断：尺寸参照点包围盒（模型空间米，逗号分隔 min/max）。</summary>
            public string RefPointBox { get; set; } = "";
        }

        /// <summary>特征树中命中的尺寸及其所属特征（供定位选中）。</summary>
        private sealed class AiDisplayDimensionHit
        {
            public Feature Owner { get; set; } = null!;
            public Dimension Dim { get; set; } = null!;
            public AiFeatureDimensionRow Row { get; set; } = null!;
        }

        /// <summary>
        /// 在图形区定位尺寸：选中该尺寸并缩放到选区。
        /// 草图尺寸在草图未显示时选不中，此时进入所属草图编辑让尺寸显示出来再选（保持编辑态，用户看完自行退出）。
        /// 草图也进不去时退化为选中所属特征并缩放。
        /// </summary>
        public static AiShowDimensionResult ShowDimension(ModelDoc2 swModel, string dimensionFullName)
        {
            var result = new AiShowDimensionResult();
            if (swModel == null)
            {
                result.Message = "模型文档为空";
                return result;
            }
            if (string.IsNullOrWhiteSpace(dimensionFullName))
            {
                result.Message = "dimensionFullName 不能为空";
                return result;
            }
            dimensionFullName = dimensionFullName.Trim();

            AiDisplayDimensionHit? hit = null;
            Feature? root = swModel.FirstFeature() as Feature;
            while (root != null && hit == null)
            {
                hit = FindDisplayDimensionHit(root, dimensionFullName);
                root = root.GetNextFeature() as Feature;
            }

            if (hit == null)
            {
                result.Message = $"找不到尺寸: {dimensionFullName}";
                return result;
            }

            result.FeatureName = hit.Row.FeatureName;
            result.FeatureTypeName = hit.Row.FeatureTypeName;
            result.DimensionName = hit.Row.DimensionName;
            result.DimensionFullName = hit.Row.DimensionFullName;
            result.ValueText = hit.Row.ValueType == "阵列数"
                ? $"{hit.Row.ValueMm:0} 个"
                : $"{hit.Row.ValueMm:0.##} mm";

            string whereText = $"{result.DimensionFullName}（{result.ValueText}，特征: {result.FeatureName}）";

            // 1) 优先直接选中尺寸本体（尺寸当前显示在图形区时可行）
            if (TrySelectDimension(swModel, hit.Dim))
            {
                ZoomToDimension(swModel, hit.Dim, result);
                result.Ok = true;
                result.MatchLevel = "dimension";
                result.Message = $"已定位尺寸 {whereText}——已在图形区选中并缩放到该尺寸";
                return result;
            }

            // 2) 尺寸本体选不中（常见：所属草图未显示）→ 进入草图编辑让尺寸显示出来再选
            if (string.Equals(hit.Owner.GetTypeName2()?.Trim(), "ProfileFeature", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    swModel.ClearSelection2(true);
                    if (hit.Owner.Select2(false, 0))
                    {
                        swModel.SketchManager.InsertSketch(true);
                        if (TrySelectDimension(swModel, hit.Dim))
                        {
                            ZoomToDimension(swModel, hit.Dim, result);
                            result.Ok = true;
                            result.MatchLevel = "sketch";
                            result.Message = $"已定位尺寸 {whereText}——草图未显示，已进入草图「{result.FeatureName}」编辑并选中该尺寸（确认后请自行退出草图）";
                            return result;
                        }

                        // 进了草图仍选不中 → 退出草图编辑，退化为特征选中
                        try { swModel.SketchManager.InsertSketch(true); } catch { }
                    }
                }
                catch { /* 草图编辑失败继续走特征退化 */ }
            }

            // 3) 退化为选中所属特征并缩放（阵列数等非草图尺寸走这里）
            try
            {
                swModel.ClearSelection2(true);
                if (hit.Owner.Select2(false, 0))
                {
                    ZoomToSelection(swModel);
                    result.Ok = true;
                    result.MatchLevel = "feature";
                    result.Message = $"已定位到尺寸所属特征 {whereText}——尺寸本体未能直接选中，已改为选中并缩放到其所属特征";
                    return result;
                }
            }
            catch { }

            result.Message = $"已找到尺寸 {whereText}，但在图形区选中失败（可手动展开特征树「{result.FeatureName}」查看）";
            return result;
        }

        /// <summary>选中尺寸本体（SelectByID2，与录制宏一致）。</summary>
        private static bool TrySelectDimension(ModelDoc2 swModel, Dimension dim)
        {
            try
            {
                swModel.ClearSelection2(true);
                return swModel.Extension.SelectByID2(
                    dim.FullName, "DIMENSION", 0.0, 0.0, 0.0, false, 0, null,
                    (int)swSelectOption_e.swSelectOptionDefault);
            }
            catch
            {
                return false;
            }
        }

        private static void ZoomToSelection(ModelDoc2 swModel)
        {
            try { swModel.ViewZoomToSelection(); } catch { }
            try { swModel.GraphicsRedraw2(); } catch { }
        }

        /// <summary>
        /// 缩放到尺寸所在位置：目前用 ViewZoomToSelection（整幅草图/选区可见，尺寸高亮可用但偏小）。
        /// TODO(下次收尾): ViewZoomTo2(参照点包围盒) 精确缩放实测会把视图跑空（截图全空白）；
        /// 参照点坐标已诊断（count=1, 模型空间米, 如 min=(0.508,0.026,0.000) 写入响应 refPointBox），
        /// 下次从单位/坐标空间继续排查后可恢复精确缩放。
        /// </summary>
        private static void ZoomToDimension(ModelDoc2 swModel, Dimension dim, AiShowDimensionResult diag)
        {
            try
            {
                int count = dim.GetReferencePointsCount();
                if (count > 0)
                {
                    // interop 把参照点打包进 MathPoint.ArrayData（double[]，x,y,z 顺序平铺，单位米）
                    double[] pts = (double[])dim.IGetReferencePoints(count).ArrayData;
                    int pointCount = pts.Length / 3;
                    if (pointCount > 0)
                    {
                        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                        for (int i = 0; i < pointCount; i++)
                        {
                            double x = pts[i * 3];
                            double y = pts[i * 3 + 1];
                            double z = pts[i * 3 + 2];
                            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                        }

                        diag.RefPointBox = $"count={pointCount}, min=({minX:F3},{minY:F3},{minZ:F3}), max=({maxX:F3},{maxY:F3},{maxZ:F3})";
                    }
                }
            }
            catch { /* 参照点读不到（如阵列数）不影响默认缩放 */ }

            ZoomToSelection(swModel);
        }

        private static AiDisplayDimensionHit? FindDisplayDimensionHit(Feature feat, string pattern)
        {
            string featName = feat.Name?.Trim() ?? "";
            string featType = feat.GetTypeName2()?.Trim() ?? "";

            object? dispDimObj = feat.GetFirstDisplayDimension();
            while (dispDimObj != null)
            {
                if (dispDimObj is DisplayDimension dd)
                {
                    var row = BuildDimensionRow(dd, featName, featType);
                    if (row != null && MatchesDimensionName(row, pattern))
                    {
                        Dimension? dim = dd.GetDimension() as Dimension;
                        if (dim != null)
                        {
                            return new AiDisplayDimensionHit { Owner = feat, Dim = dim, Row = row };
                        }
                    }
                }
                dispDimObj = feat.GetNextDisplayDimension(dispDimObj);
            }

            Feature? sub = feat.GetFirstSubFeature() as Feature;
            while (sub != null)
            {
                var hit = FindDisplayDimensionHit(sub, pattern);
                if (hit != null) return hit;
                sub = sub.GetNextSubFeature() as Feature;
            }

            return null;
        }

        // ─────────────────────────── 记忆库写入 ───────────────────────────

        private static void TryPersistEquation(
            ModelDoc2 swModel, string variableName, string expression, int equationIndex)
        {
            try
            {
                string partPath = swModel.GetPathName()?.Trim() ?? "";
                string partName = !string.IsNullOrEmpty(partPath)
                    ? Path.GetFileNameWithoutExtension(partPath)
                    : (swModel.GetTitle()?.Trim() ?? "");
                Db.Upsert(new AiEquationLinkRecord
                {
                    PartPath = partPath,
                    PartName = partName,
                    FeatureName = "(全局变量)",
                    FeatureTypeName = "GlobalVariable",
                    DimensionFullName = $"\"{variableName}\"",
                    DimensionName = variableName,
                    DimensionValueMm = 0,
                    DimensionType = "global_variable",
                    VariableName = variableName,
                    EquationExpression = $"\"{variableName}\" = {expression}",
                    EquationIndex = equationIndex,
                });
            }
            catch { }
        }

        private static void TryPersistLink(
            ModelDoc2 swModel, string dimensionFullName, string variableName,
            string equationExpression, int equationIndex)
        {
            try
            {
                string partPath = swModel.GetPathName()?.Trim() ?? "";
                string partName = !string.IsNullOrEmpty(partPath)
                    ? Path.GetFileNameWithoutExtension(partPath)
                    : (swModel.GetTitle()?.Trim() ?? "");

                var dimInfo = FindDimensionByName(swModel, dimensionFullName);

                Db.Upsert(new AiEquationLinkRecord
                {
                    PartPath = partPath,
                    PartName = partName,
                    FeatureName = dimInfo?.FeatureName ?? "",
                    FeatureTypeName = dimInfo?.FeatureTypeName ?? "",
                    DimensionFullName = dimensionFullName,
                    DimensionName = dimInfo?.DimensionName ?? dimensionFullName,
                    DimensionValueMm = dimInfo?.ValueMm ?? 0,
                    DimensionType = dimInfo?.ValueType ?? "",
                    VariableName = variableName,
                    EquationExpression = equationExpression,
                    EquationIndex = equationIndex,
                });
            }
            catch { }
        }

        // ─────────────────────────── 辅助方法 ───────────────────────────

        /// <summary>
        /// 在特征树中查找指定尺寸名称的 AiFeatureDimensionRow。
        /// 支持短名（如 D3@草图1）和全名（如 D3@草图1@零件.Part）。
        /// </summary>
        private static AiFeatureDimensionRow? FindDimensionByName(
            ModelDoc2 swModel, string dimensionFullName)
        {
            if (swModel == null || string.IsNullOrEmpty(dimensionFullName))
                return null;

            Feature? feat = swModel.FirstFeature() as Feature;
            while (feat != null)
            {
                var found = FindDimensionInFeatureTree(feat, dimensionFullName);
                if (found != null) return found;
                feat = feat.GetNextFeature() as Feature;
            }
            return null;
        }

        private static AiFeatureDimensionRow? FindDimensionInFeatureTree(
            Feature feat, string dimensionFullName)
        {
            string featName = feat.Name?.Trim() ?? "";
            string featType = feat.GetTypeName2()?.Trim() ?? "";

            object? dispDimObj = feat.GetFirstDisplayDimension();
            while (dispDimObj != null)
            {
                DisplayDimension? dispDim = dispDimObj as DisplayDimension;
                if (dispDim != null)
                {
                    var row = BuildDimensionRow(dispDim, featName, featType);
                    if (row != null && MatchesDimensionName(row, dimensionFullName))
                        return row;
                }
                dispDimObj = feat.GetNextDisplayDimension(dispDim);
            }

            Feature? subFeat = feat.GetFirstSubFeature() as Feature;
            while (subFeat != null)
            {
                var found = FindDimensionInFeatureTree(subFeat, dimensionFullName);
                if (found != null) return found;
                subFeat = subFeat.GetNextSubFeature() as Feature;
            }

            return null;
        }

        private static bool MatchesDimensionName(AiFeatureDimensionRow row, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || row == null)
                return false;

            string fullName = row.DimensionFullName?.Trim() ?? "";
            string shortName = $"{row.DimensionName}@{row.FeatureName}";

            if (string.Equals(fullName, pattern, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(shortName, pattern, StringComparison.OrdinalIgnoreCase))
                return true;

            int lastAt = fullName.LastIndexOf('@');
            if (lastAt > 0)
            {
                string trimmed = fullName.Substring(0, lastAt);
                if (string.Equals(trimmed, pattern, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 通过 Dimension 对象查找并返回。
        /// 支持短名匹配（如 D3@草图1）。
        /// </summary>
        private static Dimension? FindDimensionObjectByName(ModelDoc2 swModel, string dimensionFullName)
        {
            if (swModel == null) return null;

            Feature? feat = swModel.FirstFeature() as Feature;
            while (feat != null)
            {
                object? dispDimObj = feat.GetFirstDisplayDimension();
                while (dispDimObj != null)
                {
                    DisplayDimension? dispDim = dispDimObj as DisplayDimension;
                    if (dispDim != null)
                    {
                        Dimension? dim = dispDim.GetDimension() as Dimension;
                        if (dim != null)
                        {
                            string fullName = dim.FullName?.Trim() ?? "";
                            string shortName = $"{dim.Name}@{feat.Name}";

                            if (string.Equals(fullName, dimensionFullName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(shortName, dimensionFullName, StringComparison.OrdinalIgnoreCase))
                            {
                                return dim;
                            }

                            int lastAt = fullName.LastIndexOf('@');
                            if (lastAt > 0)
                            {
                                string trimmed = fullName.Substring(0, lastAt);
                                if (string.Equals(trimmed, dimensionFullName, StringComparison.OrdinalIgnoreCase))
                                    return dim;
                            }
                        }
                    }
                    dispDimObj = feat.GetNextDisplayDimension(dispDim);
                }
                feat = feat.GetNextFeature() as Feature;
            }
            return null;
        }

        /// <summary>
        /// 按全局变量名查找方程式索引（精确匹配左侧变量名）。
        /// </summary>
        private static int FindEquationByVariableName(EquationMgr eqnMgr, string variableName)
        {
            int count = eqnMgr.GetCount();
            for (int i = 0; i < count; i++)
            {
                if (!eqnMgr.get_GlobalVariable(i))
                    continue;

                string equation = eqnMgr.get_Equation(i) ?? "";
                string leftSide = equation.Split('=')[0].Trim().Trim('"').Trim();
                if (string.Equals(leftSide, variableName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// 按方程式左侧查找索引（用于尺寸驱动方程）。
        /// </summary>
        private static int FindEquationByLeftSide(EquationMgr eqnMgr, string leftSidePattern)
        {
            int count = eqnMgr.GetCount();
            string pattern = leftSidePattern.Trim();
            for (int i = 0; i < count; i++)
            {
                string equation = eqnMgr.get_Equation(i) ?? "";
                string leftSide = equation.Split('=')[0].Trim();
                if (string.Equals(leftSide, pattern, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }
    }
}
