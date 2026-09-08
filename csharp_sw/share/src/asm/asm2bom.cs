//https://help.solidworks.com/2023/english/api/sldworksapi/SolidWorks.Interop.sldworks~SolidWorks.Interop.sldworks.ITableAnnotation_members.html
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;
using SolidWorks.Interop.sldworks;
using INpoiSheet = NPOI.SS.UserModel.ISheet;
using SolidWorks.Interop.swconst;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Media;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Drawing.Drawing2D;
using System.Data.SQLite;
using SolidWorksAddinStudy.Services;

namespace tools
{
    /// <summary>BOM 导出 Excel 时缩略图列位置策略。</summary>
    public enum BomExcelThumbnailPlacement
    {
        /// <summary>自建 Excel（第一列零件名、第二列缩略图）或对已有表在零件名列<strong>之后插入</strong>缩略图列时采用。</summary>
        StandaloneWorkbookFirstColumn = 0,

        /// <summary>SolidWorks <c>BomTableAnnotation.SaveAsExcel</c> 生成的表格：缩略图追加在<strong>最后一列</strong>（不打乱 SW 原有列顺序）。</summary>
        SolidWorksSaveAsExcelAppendLastColumn = 1,
    }

    public class BomPartExportInfo
    {
        public string PartName { get; set; } = string.Empty;
        public string PartPath { get; set; } = string.Empty;
        /// <summary>装配体中引用该零件的配置名；<see cref="ModelDoc2.SaveBMP"/> 导出前会切换到该配置。</summary>
        public string ReferencedConfiguration { get; set; } = string.Empty;
        /// <summary>与 BOM「类别」列一致（钣金件 / 钣金件展开错误 / 管件 / 机加件 / 组合件 / 其他），供 asm2do 批量导出时跳过非钣金打开。</summary>
        public string Category { get; set; } = string.Empty;
        /// <summary>多实体钣金件时的实体名（Body.Name）；SaveBMP 导出前会孤立该实体。</summary>
        public string EntityName { get; set; } = string.Empty;
        /// <summary>装配体 BOM 中该零件的总数量（与「数量」列一致）；管件 STEP 按此数量复制实例。</summary>
        public int Quantity { get; set; } = 1;
    }

    /// <summary>任务窗格零件列表行（与装配体 BOM 导出逻辑同源，但不经过 asm2bom 的缓存与任务窗格回调）。</summary>
    public class TaskPaneBomPartRow
    {
        public string PartName { get; set; } = string.Empty;
        public string PartType { get; set; } = string.Empty;
        public string Dimension { get; set; } = string.Empty;
        public string IsDrawn { get; set; } = "未出图";
        public string Quantity { get; set; } = string.Empty;
        /// <summary>零件文档完整路径（用于方管 STEP 路径推断等）。</summary>
        public string PartPath { get; set; } = string.Empty;
    }

    public class asm2bom
    {
        /// <summary>BOM 类别推断中是否启用拓扑库（用户标注 / WL 拓扑匹配 / 拓扑向量标注）。导出零件 BOM 不走拓扑，避免查询太慢。</summary>
        private const bool UseTopologyForBom = false;

        /// <summary>与 BOM 表「规格尺寸」「类别」列写入逻辑同源（钣金件 / 钣金件展开错误 / 管件 / 机加件 / 组合件 / 其他）；若零件上存在「文档类别」等自定义属性则<strong>优先</strong>采用，与几何推断不一致时以文档为准。</summary>
        public readonly struct BomPartCategoryResolution
        {
            public string Category { get; }
            public string DimensionDisplay { get; }
            /// <summary>钣金件切割清单展开包围盒尺寸（原 BOM「规格尺寸」逻辑）；非钣金为空。</summary>
            public string UnfoldedDimensionDisplay { get; }
            public double CutListBlankAreaSum { get; }
            public bool HasCutListBlankAreaProp { get; }
            /// <summary>切割清单钣金厚度（mm）；非钣金或未识别时为 0。</summary>
            public double SheetMetalThicknessMm { get; }
            /// <summary>BOM「材质」列展示（铁/不锈钢，可带板厚）。</summary>
            public string MaterialDisplay { get; }
            /// <summary>是否不锈钢钣金（总重量密度用 7.93，否则 7.85）。</summary>
            public bool IsStainlessSheetMetal { get; }
            public int MaterialCustomPropertyWrites { get; }
            /// <summary>非钣金分支时切割清单外排序后的最小包围尺寸（mm），供钣金导出模式「疑似未转钣金」提示；钣金分支为 null。</summary>
            public double? NonSheetMetalSortedMinDimensionMm { get; }
            /// <summary>缓存时附带的归一化零件名（来自 <c>component.Name2</c> 的叶子名），供「方管整机」等场景在缓存命中时直接复用，避免对每个 instance 再调一次 <c>Name2</c> COM。</summary>
            public string NormalizedName { get; }

            public BomPartCategoryResolution(
                string category,
                string dimensionDisplay,
                string unfoldedDimensionDisplay,
                double cutListBlankAreaSum,
                bool hasCutListBlankAreaProp,
                double sheetMetalThicknessMm,
                string materialDisplay,
                bool isStainlessSheetMetal,
                int materialCustomPropertyWrites,
                double? nonSheetMetalSortedMinDimensionMm,
                string normalizedName = "")
            {
                Category = category;
                DimensionDisplay = dimensionDisplay;
                UnfoldedDimensionDisplay = unfoldedDimensionDisplay ?? "";
                CutListBlankAreaSum = cutListBlankAreaSum;
                HasCutListBlankAreaProp = hasCutListBlankAreaProp;
                SheetMetalThicknessMm = sheetMetalThicknessMm;
                MaterialDisplay = materialDisplay ?? "";
                IsStainlessSheetMetal = isStainlessSheetMetal;
                MaterialCustomPropertyWrites = materialCustomPropertyWrites;
                NonSheetMetalSortedMinDimensionMm = nonSheetMetalSortedMinDimensionMm;
                NormalizedName = normalizedName ?? "";
            }
        }

        /// <summary>单个钣金切割清单/实体，供钣金 BOM 按实体拆行。</summary>
        private readonly struct SheetMetalBomEntityRow
        {
            public string EntityName { get; }
            /// <summary>实体 <see cref="Body2.GetBodyBox"/> 规格尺寸。</summary>
            public string DimensionDisplay { get; }
            /// <summary>切割清单展开包围盒尺寸。</summary>
            public string UnfoldedDimensionDisplay { get; }
            public double CutListBlankArea { get; }
            public bool HasCutListBlankArea { get; }
            /// <summary>切割清单钣金厚度（mm）。</summary>
            public double SheetMetalThicknessMm { get; }
            public string MaterialDisplay { get; }
            public bool IsStainlessSheetMetal { get; }

            public SheetMetalBomEntityRow(
                string entityName,
                string dimensionDisplay,
                string unfoldedDimensionDisplay,
                double cutListBlankArea,
                bool hasCutListBlankArea,
                double sheetMetalThicknessMm,
                string materialDisplay,
                bool isStainlessSheetMetal)
            {
                EntityName = entityName ?? "";
                DimensionDisplay = dimensionDisplay ?? "";
                UnfoldedDimensionDisplay = unfoldedDimensionDisplay ?? "";
                CutListBlankArea = cutListBlankArea;
                HasCutListBlankArea = hasCutListBlankArea;
                SheetMetalThicknessMm = sheetMetalThicknessMm;
                MaterialDisplay = materialDisplay ?? "";
                IsStainlessSheetMetal = isStainlessSheetMetal;
            }
        }

        /// <summary>
        /// 钣金 BOM 行名：多实体时为「零件名 + 空格 + 实体名」；单实体不加实体后缀。
        /// </summary>
        private static string MakeSheetMetalBomDisplayName(string partName, string entityName, bool appendEntityName)
        {
            string p = partName?.Trim() ?? "";
            string e = entityName?.Trim() ?? "";
            if (!appendEntityName || string.IsNullOrEmpty(e))
            {
                return p;
            }

            if (string.IsNullOrEmpty(p))
            {
                return e;
            }

            return p + " " + e;
        }

        private static bool TryGetBodyBoxMm(
            Body2 body,
            out double xmin,
            out double ymin,
            out double zmin,
            out double xmax,
            out double ymax,
            out double zmax)
        {
            xmin = ymin = zmin = xmax = ymax = zmax = 0;
            if (body == null)
            {
                return false;
            }

            try
            {
                double[]? bb = body.GetBodyBox() as double[];
                if (bb == null || bb.Length < 6)
                {
                    return false;
                }

                xmin = bb[0] * 1000.0;
                ymin = bb[1] * 1000.0;
                zmin = bb[2] * 1000.0;
                xmax = bb[3] * 1000.0;
                ymax = bb[4] * 1000.0;
                zmax = bb[5] * 1000.0;
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetBodyBoxMm: {ex.Message}");
                return false;
            }
        }

        private static bool TryGetBodiesUnionBoxMm(
            IEnumerable<Body2> bodies,
            out double xmin,
            out double ymin,
            out double zmin,
            out double xmax,
            out double ymax,
            out double zmax)
        {
            xmin = ymin = zmin = xmax = ymax = zmax = 0;
            double bxmin = double.PositiveInfinity;
            double bymin = double.PositiveInfinity;
            double bzmin = double.PositiveInfinity;
            double bxmax = double.NegativeInfinity;
            double bymax = double.NegativeInfinity;
            double bzmax = double.NegativeInfinity;
            bool any = false;

            foreach (Body2 body in bodies)
            {
                if (!TryGetBodyBoxMm(body, out double uxmin, out double uymin, out double uzmin, out double uxmax, out double uymax, out double uzmax))
                {
                    continue;
                }

                bxmin = Math.Min(bxmin, uxmin);
                bymin = Math.Min(bymin, uymin);
                bzmin = Math.Min(bzmin, uzmin);
                bxmax = Math.Max(bxmax, uxmax);
                bymax = Math.Max(bymax, uymax);
                bzmax = Math.Max(bzmax, uzmax);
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

        private static string FormatBoxDimensionDisplayFromMmExtents(
            double xmin,
            double ymin,
            double zmin,
            double xmax,
            double ymax,
            double zmax)
        {
            double length = Math.Abs(xmax - xmin);
            double width = Math.Abs(ymax - ymin);
            double height = Math.Abs(zmax - zmin);
            double[] dims = { length, width, height };
            Array.Sort(dims);
            return $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";
        }

        private static string TryFormatSheetMetalBodyBoxDisplay(Body2 body)
        {
            if (!TryGetBodyBoxMm(body, out double xmin, out double ymin, out double zmin, out double xmax, out double ymax, out double zmax))
            {
                return "";
            }

            return FormatBoxDimensionDisplayFromMmExtents(xmin, ymin, zmin, xmax, ymax, zmax);
        }

        private static string TryFormatSheetMetalBodiesUnionBoxDisplay(PartDoc part)
        {
            if (part == null)
            {
                return "";
            }

            var sheetMetalBodies = new List<Body2>();
            object[]? bodiesObj = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodiesObj != null)
            {
                foreach (object bodyObj in bodiesObj)
                {
                    if (bodyObj is Body2 body && IsSheetMetalFoldedSolidBody(body))
                    {
                        sheetMetalBodies.Add(body);
                    }
                }
            }

            if (sheetMetalBodies.Count == 0
                || !TryGetBodiesUnionBoxMm(sheetMetalBodies, out double xmin, out double ymin, out double zmin, out double xmax, out double ymax, out double zmax))
            {
                return "";
            }

            return FormatBoxDimensionDisplayFromMmExtents(xmin, ymin, zmin, xmax, ymax, zmax);
        }

        /// <summary>实体名与切割清单项名匹配：全等、后缀、或「零件名 实体名」中空格后的实体段。</summary>
        private static bool BodyNameMatchesCutListKey(string bodyName, string cutListKey)
        {
            string b = bodyName?.Trim() ?? "";
            string k = cutListKey?.Trim() ?? "";
            if (string.IsNullOrEmpty(b) || string.IsNullOrEmpty(k))
            {
                return false;
            }

            if (string.Equals(b, k, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (b.EndsWith(k, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            int lastSpace = b.LastIndexOf(' ');
            if (lastSpace >= 0)
            {
                string tail = b.Substring(lastSpace + 1).Trim();
                if (string.Equals(tail, k, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>从切割清单子特征名去掉「切割清单-」等前缀，回退为特征名。</summary>
        private static string NormalizeCutListFeatureName(string? featureName)
        {
            string n = featureName?.Trim() ?? "";
            if (n.StartsWith("切割清单-", StringComparison.Ordinal))
            {
                return n.Substring("切割清单-".Length).Trim();
            }

            if (n.StartsWith("Cut-List-", StringComparison.OrdinalIgnoreCase))
            {
                return n.Length > 9 ? n.Substring(9).Trim() : n;
            }

            return n;
        }

        private static bool BodyHasSheetMetalFeature(Body2 body)
        {
            object[]? features = body.GetFeatures() as object[];
            if (features == null || features.Length == 0)
            {
                return false;
            }

            foreach (object featureObject in features)
            {
                if (featureObject is Feature feature
                    && string.Equals(feature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSketchLikeFeatureTypeName(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return false;
            }

            if (string.Equals(typeName, "ProfileFeature", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "3DProfileFeature", StringComparison.OrdinalIgnoreCase)
                || string.Equals(typeName, "Sketch", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return typeName.IndexOf("Sketch", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryGetBodyLastFeature(Body2 body, out Feature lastFeature)
        {
            lastFeature = null!;
            object[]? features = body.GetFeatures() as object[];
            if (features == null || features.Length == 0)
            {
                return false;
            }

            if (features[features.Length - 1] is Feature feature)
            {
                lastFeature = feature;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 钣金 solid body：特征树含 SheetMetal，且末特征非草图。
        /// 末特征为 FlatPattern 仍计入（多实体钣金常见，与 exportdwg2_body 展开导出一致）。
        /// </summary>
        private static bool IsSheetMetalFoldedSolidBody(Body2 body)
        {
            if (!BodyHasSheetMetalFeature(body) || !TryGetBodyLastFeature(body, out Feature lastFeature))
            {
                return false;
            }

            string lastType = lastFeature.GetTypeName2() ?? "";
            return !IsSketchLikeFeatureTypeName(lastType);
        }

        /// <summary>
        /// BOM/切割清单实体名：优先 <see cref="Body2.Name"/>；
        /// 为空时回退平板型式特征名（与 exportdwg2_body 展开 DWG 后缀一致）。
        /// </summary>
        private static string ResolveSheetMetalBodyEntityName(Body2 body)
        {
            if (body == null)
            {
                return "";
            }

            string bodyName = body.Name?.Trim() ?? "";
            if (!string.IsNullOrEmpty(bodyName))
            {
                return bodyName;
            }

            object[]? features = body.GetFeatures() as object[];
            if (features == null || features.Length == 0)
            {
                return "";
            }

            for (int i = features.Length - 1; i >= 0; i--)
            {
                if (features[i] is not Feature feature)
                {
                    continue;
                }

                if (!string.Equals(feature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string flatName = feature.Name?.Trim() ?? "";
                if (!string.IsNullOrEmpty(flatName))
                {
                    return flatName;
                }
            }

            return "";
        }

        private static List<Body2> CollectSheetMetalFoldedSolidBodies(PartDoc part)
        {
            var list = new List<Body2>();
            if (part == null)
            {
                return list;
            }

            try
            {
                object[]? partBodies = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (partBodies == null || partBodies.Length == 0)
                {
                    return list;
                }

                foreach (object bodyObj in partBodies)
                {
                    if (bodyObj is Body2 body && IsSheetMetalFoldedSolidBody(body))
                    {
                        list.Add(body);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CollectSheetMetalFoldedSolidBodies GetBodies2: {ex.Message}");
            }

            return list;
        }

        private readonly struct SheetMetalCutListProps
        {
            public string DimensionDisplay { get; }
            public double BlankArea { get; }
            public bool HasBlankArea { get; }
            public double SheetMetalThicknessMm { get; }
            public string MaterialText { get; }

            public SheetMetalCutListProps(
                string dimensionDisplay,
                double blankArea,
                bool hasBlankArea,
                double sheetMetalThicknessMm,
                string materialText = "")
            {
                DimensionDisplay = dimensionDisplay ?? "";
                BlankArea = blankArea;
                HasBlankArea = hasBlankArea;
                SheetMetalThicknessMm = sheetMetalThicknessMm;
                MaterialText = materialText?.Trim() ?? "";
            }
        }

        /// <summary>从切割清单子项读取规格/面积，按实体名（Body.Name）建索引，不采用切割清单特征名作为 BOM 实体名。</summary>
        private static Dictionary<string, SheetMetalCutListProps> BuildSheetMetalCutListPropsByBodyName(PartDoc part)
        {
            var map = new Dictionary<string, SheetMetalCutListProps>(StringComparer.OrdinalIgnoreCase);
            Feature? cutListFolder = null;
            Feature swFeature = (Feature)part.FirstFeature();
            while (swFeature != null)
            {
                if (swFeature.GetTypeName2() == "SolidBodyFolder")
                {
                    cutListFolder = swFeature;
                    break;
                }

                swFeature = (Feature)swFeature.GetNextFeature();
            }

            if (cutListFolder == null)
            {
                return map;
            }

            BodyFolder swBodyFolder = (BodyFolder)cutListFolder.GetSpecificFeature2();
            CutListProperties.PrepareCutListFolder(swBodyFolder);

            List<Body2> foldedSheetMetalBodies = CollectSheetMetalFoldedSolidBodies(part);

            var pending = new List<(Body2? linkedBody, string dimensionStr, double blankAreaMm2, bool hasBlankArea, double thicknessMm, string materialText)>();
            int sheetMetalCutListOrdinal = 0;
            Feature subfeat = (Feature)cutListFolder.GetFirstSubFeature();
            while (subfeat != null)
            {
                if (!CutListProperties.TryReadItemMeasurements(subfeat.CustomPropertyManager, out CutListItemMeasurements meas)
                    || !meas.IsSheetMetal)
                {
                    subfeat = (Feature)subfeat.GetNextSubFeature();
                    continue;
                }

                Body2? linkedBody = null;
                string cutListKey = NormalizeCutListFeatureName(subfeat.Name);
                string subfeatName = subfeat.Name?.Trim() ?? "";
                foreach (Body2 candidate in foldedSheetMetalBodies)
                {
                    string bn = ResolveSheetMetalBodyEntityName(candidate);
                    if (string.IsNullOrEmpty(bn))
                    {
                        continue;
                    }

                    if (BodyNameMatchesCutListKey(bn, cutListKey)
                        || BodyNameMatchesCutListKey(bn, subfeatName))
                    {
                        linkedBody = candidate;
                        break;
                    }
                }

                if (linkedBody == null && sheetMetalCutListOrdinal < foldedSheetMetalBodies.Count)
                {
                    linkedBody = foldedSheetMetalBodies[sheetMetalCutListOrdinal];
                }

                string dimensionStr = CutListProperties.FormatSheetMetalDimensionDisplay(meas, FormatDimension);
                pending.Add((
                    linkedBody,
                    dimensionStr,
                    meas.BlankBoundingBoxArea,
                    meas.HasBlankBoundingBoxArea,
                    meas.SheetMetalThickness,
                    meas.MaterialText));

                sheetMetalCutListOrdinal++;
                subfeat = (Feature)subfeat.GetNextSubFeature();
            }

            for (int pi = 0; pi < pending.Count; pi++)
            {
                (Body2? linkedBody, string dimensionStr, double blankAreaMm2, bool hasBlankArea, double thicknessMm, string materialText) item = pending[pi];
                Body2? body = item.linkedBody;
                if (body == null && pi < foldedSheetMetalBodies.Count)
                {
                    body = foldedSheetMetalBodies[pi];
                }

                if (body == null)
                {
                    continue;
                }

                string mapKey = ResolveSheetMetalBodyEntityName(body);
                if (string.IsNullOrWhiteSpace(mapKey))
                {
                    continue;
                }

                map[mapKey] = new SheetMetalCutListProps(
                    item.dimensionStr,
                    item.blankAreaMm2,
                    item.hasBlankArea,
                    item.thicknessMm,
                    item.materialText);
            }

            return map;
        }

        private static bool TryGetSheetMetalCutListPropsForBody(
            string bodyName,
            Dictionary<string, SheetMetalCutListProps> cutListByBodyName,
            out SheetMetalCutListProps props)
        {
            props = default;
            if (string.IsNullOrWhiteSpace(bodyName) || cutListByBodyName.Count == 0)
            {
                return false;
            }

            if (cutListByBodyName.TryGetValue(bodyName.Trim(), out props))
            {
                return true;
            }

            foreach (KeyValuePair<string, SheetMetalCutListProps> kvp in cutListByBodyName)
            {
                if (BodyNameMatchesCutListKey(bodyName, kvp.Key))
                {
                    props = kvp.Value;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 多实体零件：按实体名返回材质展示字符串（如「SPPC 2.00」「不锈钢 3.00」），
        /// 供 newdrw 多实体工程图信息表按各实体厚度填写「材质」列。
        /// </summary>
        public static Dictionary<string, string> ResolvePerBodyMaterialDisplay(ModelDoc2 partDoc)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return result;
            }

            var entities = EnumerateSheetMetalBomEntities(partDoc, null);
            foreach (var entity in entities)
            {
                if (!string.IsNullOrEmpty(entity.EntityName) && !string.IsNullOrEmpty(entity.MaterialDisplay))
                {
                    result[entity.EntityName] = entity.MaterialDisplay;
                }
            }

            return result;
        }

        /// <summary>按实体 body 遍历（实体名 = <see cref="Body2.Name"/>），切割清单仅提供规格/面积。</summary>
        private static List<SheetMetalBomEntityRow> EnumerateSheetMetalBomEntities(ModelDoc2 partDoc, Component2? targetComponent)
        {
            var rows = new List<SheetMetalBomEntityRow>();
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return rows;
            }

            TryActivateReferencedConfigurationForBomPart(partDoc, targetComponent);
            PartDoc part = (PartDoc)partDoc;
            Dictionary<string, SheetMetalCutListProps> cutListByBodyName = BuildSheetMetalCutListPropsByBodyName(part);

            bool isStainlessSheetMetal = IsStainlessSheetMetalPart(partDoc, targetComponent);

            object[]? bodiesObj = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodiesObj == null || bodiesObj.Length == 0)
            {
                return rows;
            }

            var sheetMetalBodies = new List<Body2>();
            int solidBodyCount = 0;
            int skippedNotSheetMetal = 0;
            int skippedNoEntityName = 0;
            foreach (object bodyObj in bodiesObj)
            {
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                solidBodyCount++;
                if (!IsSheetMetalFoldedSolidBody(body))
                {
                    skippedNotSheetMetal++;
                    continue;
                }

                sheetMetalBodies.Add(body);
            }

            foreach (Body2 body in sheetMetalBodies)
            {
                string entityName = ResolveSheetMetalBodyEntityName(body);
                if (string.IsNullOrEmpty(entityName))
                {
                    skippedNoEntityName++;
                    continue;
                }

                string unfoldedDimensionStr = "";
                double blankAreaMm2 = 0;
                bool hasBlankArea = false;
                double thicknessMm = 0;
                if (TryGetSheetMetalCutListPropsForBody(entityName, cutListByBodyName, out SheetMetalCutListProps cutProps))
                {
                    unfoldedDimensionStr = cutProps.DimensionDisplay;
                    blankAreaMm2 = cutProps.BlankArea;
                    hasBlankArea = cutProps.HasBlankArea;
                    thicknessMm = cutProps.SheetMetalThicknessMm;
                }

                // 改板厚后切割清单可能仍保留旧值；实体材质/板厚展示优先读取当前 body 的钣金特征。
                if (multi_body_drawing_views.TryGetSheetMetalThicknessMm(body, out double liveThicknessMm))
                {
                    thicknessMm = liveThicknessMm;
                }

                string bodyBoxDimensionStr = TryFormatSheetMetalBodyBoxDisplay(body);
                if (string.IsNullOrEmpty(bodyBoxDimensionStr))
                {
                    bodyBoxDimensionStr = unfoldedDimensionStr;
                }

                bool bodyIsStainless = isStainlessSheetMetal;
                if (!string.IsNullOrWhiteSpace(cutProps.MaterialText))
                {
                    bodyIsStainless = IsStainlessMaterial(cutProps.MaterialText);
                }

                string materialDisplay = FormatSimplifiedBomMaterialDisplay(bodyIsStainless, thicknessMm);

                rows.Add(new SheetMetalBomEntityRow(
                    entityName,
                    bodyBoxDimensionStr,
                    unfoldedDimensionStr,
                    blankAreaMm2,
                    hasBlankArea,
                    thicknessMm,
                    materialDisplay,
                    isStainlessSheetMetal));
            }

            string partTitle = partDoc.GetTitle() ?? "";
            Console.WriteLine(
                $"[BOM] 钣金实体枚举: {partTitle} → solid={solidBodyCount}, 钣金={sheetMetalBodies.Count}, 采用={rows.Count}"
                + (skippedNotSheetMetal > 0 ? $", 非钣金跳过={skippedNotSheetMetal}" : "")
                + (skippedNoEntityName > 0 ? $", 无名跳过={skippedNoEntityName}" : "")
                + (rows.Count > 0 ? $"（{string.Join("、", rows.ConvertAll(r => r.EntityName))}）" : ""));

            return rows;
        }

        private static bool DwgCacheContainsSheetMetalEntity(
            string partName,
            string entityName,
            Dictionary<string, bool> dwgFileCache)
        {
            if (dwgFileCache == null || dwgFileCache.Count == 0)
            {
                return false;
            }

            string[] candidates =
            {
                MakeSheetMetalBomDisplayName(partName, entityName, appendEntityName: true),
                $"{partName}_{entityName}",
                $"{partName}-{entityName}",
                partName + entityName,
            };

            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                if (dwgFileCache.ContainsKey(candidate))
                {
                    return true;
                }

                string clean = candidate.Replace(" ", "").Replace("-", "").Replace("_", "");
                if (dwgFileCache.ContainsKey(clean))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>写 Excel 时按实体覆盖单元格：零件名、规格尺寸、展开尺寸、表面积、材质、总重量、总喷涂面积。</summary>
        private static string GetBomCellTextForExcelExport(
            TableAnnotation table,
            int bomRow,
            int col,
            BomColumnIndices bomCols,
            string basePartName,
            SheetMetalBomEntityRow entity,
            bool appendEntityName)
        {
            if (col == bomCols.PartName)
            {
                return MakeSheetMetalBomDisplayName(basePartName, entity.EntityName, appendEntityName);
            }

            if (bomCols.HasDimensionColumn && col == bomCols.Dimension)
            {
                return entity.DimensionDisplay;
            }

            if (bomCols.HasUnfoldedDimensionColumn && col == bomCols.UnfoldedDimension)
            {
                return entity.UnfoldedDimensionDisplay;
            }

            if (bomCols.HasSurfaceAreaColumn && bomCols.SurfaceArea >= 0 && col == bomCols.SurfaceArea)
            {
                return entity.HasCutListBlankArea
                    ? ((int)Math.Round(entity.CutListBlankArea)).ToString()
                    : "";
            }

            if (bomCols.HasMaterialColumn && bomCols.Material >= 0 && col == bomCols.Material)
            {
                return entity.MaterialDisplay;
            }

            if (bomCols.HasTotalWeightColumn && bomCols.TotalWeight >= 0 && col == bomCols.TotalWeight)
            {
                int qty = ReadBomRowQuantityOrZero(table, bomRow, bomCols);
                double surfaceMm2 = entity.HasCutListBlankArea ? entity.CutListBlankArea : 0;
                return FormatTotalWeightDisplay(qty, entity.SheetMetalThicknessMm, surfaceMm2, entity.IsStainlessSheetMetal);
            }

            if (bomCols.HasTotalSprayAreaColumn && bomCols.TotalSprayArea >= 0 && col == bomCols.TotalSprayArea)
            {
                int qty = ReadBomRowQuantityOrZero(table, bomRow, bomCols);
                double surfaceMm2 = entity.HasCutListBlankArea ? entity.CutListBlankArea : 0;
                return FormatTotalSprayAreaDisplay(qty, surfaceMm2);
            }

            return SafeGetBomCellText(table, bomRow, col);
        }

        /// <summary>
        /// 计算与 <see cref="run"/> 中 BOM 行更新一致的零件类别与规格尺寸字符串（不含写回数量等其它副作用）。
        /// 类别：切割清单已识别钣金且板厚不超过 <see cref="MachiningDefaultMinPlateThicknessMm"/> mm 时判为钣金件；
        /// 板厚超过该阈值默认判为机加件；标注/文档明确为「管件」「机加件」「外购件」时可覆盖钣金推断。
        /// 非钣金时仍可读拓扑库或「文档类别」等自定义属性补全类别。
        /// </summary>
        /// <param name="allowMaterialPropertyWrite">为 true 时，在识别到钣金厚度后可能写入「材料」自定义属性（与导出流程一致）。</param>
        /// <param name="logPartName">写入材料属性时的日志用零件名，可为 null 时用文档标题。</param>
        public static BomPartCategoryResolution ComputeBomStylePartCategory(
            ModelDoc2 partDoc,
            Component2? targetComponent,
            bool allowMaterialPropertyWrite,
            string? logPartName = null,
            int partIndex = 0,
            bool allowTopologyVectorLookup = true,
            string? preferredCategoryHint = null)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return new BomPartCategoryResolution("", "", "", 0, false, 0, "", false, 0, null, "");
            }

            string partLogName = string.IsNullOrWhiteSpace(logPartName) ? (partDoc.GetTitle() ?? "") : logPartName;
            // 嵌套在批量 newdrw/导出等阶段内时：明细写入宿主阶段，禁止用 partIndex=0 把 [n/N] 打回 1。
            string? hostStageKey = asm2do.CurrentProgressStageKey;
            bool nestUnderHost = !string.IsNullOrWhiteSpace(hostStageKey);
            string stageKey = nestUnderHost ? hostStageKey! : $"识别：{partLogName}";
            if (partIndex > 0)
            {
                RefreshPlanProgressStore.SetCurrentPartIndex(partIndex, partLogName);
            }

            if (!nestUnderHost)
            {
                RefreshPlanProgressStore.SetDynamicStageRunning(stageKey, "计算类别与尺寸");
            }

            string partPath = partDoc.GetPathName()?.Trim() ?? "";
            string configName = targetComponent?.ReferencedConfiguration?.Trim()
                ?? partDoc.ConfigurationManager?.ActiveConfiguration?.Name?.Trim()
                ?? "";

            if (BomCategoryCache.TryGetCached(
                partPath,
                configName,
                out string cachedCategory,
                out string cachedDimension,
                out string cachedUnfoldedDimension,
                out double cachedCutListBlankAreaSum,
                out bool cachedHasCutListBlankAreaProp,
                out double cachedSheetMetalThicknessMm,
                out bool cachedIsStainlessSheetMetal,
                out string cachedMaterialDisplay))
            {
                // 需要写「材料」属性时：只读路径写入的缓存不能跳过厚度→材料副作用
                bool cacheOkForCaller = !allowMaterialPropertyWrite
                    || cachedSheetMetalThicknessMm <= 0.1
                    || !IsSheetMetalBomCategory(cachedCategory);
                if (cacheOkForCaller)
                {
                    if (partIndex > 0)
                    {
                        RefreshPlanProgressStore.SetCurrentPartIndex(partIndex, partLogName);
                    }

                    if (!nestUnderHost)
                    {
                        RefreshPlanProgressStore.SetDynamicStageMessage(stageKey, "缓存命中");
                        RefreshPlanProgressStore.SetDynamicStageDone(stageKey, $"类别：{cachedCategory}（缓存）");
                    }

                    return new BomPartCategoryResolution(
                        cachedCategory,
                        cachedDimension,
                        cachedUnfoldedDimension,
                        cachedCutListBlankAreaSum,
                        cachedHasCutListBlankAreaProp,
                        cachedSheetMetalThicknessMm,
                        cachedMaterialDisplay,
                        cachedIsStainlessSheetMetal,
                        0,
                        null,
                        partLogName);
                }
            }

            // 标注/文档指定的「机加件」「管件」「外购件」等优先于切割清单钣金推断
            bool materialPropertyWriteAllowed = allowMaterialPropertyWrite;
            Stopwatch swResolve = Stopwatch.StartNew();
            string forcedCategoryEarly = "";
            bool hasForcedEarly = false;
            if (!string.IsNullOrWhiteSpace(preferredCategoryHint)
                && TryMapRawDocumentCategoryToBomCategory(preferredCategoryHint.Trim(), out forcedCategoryEarly)
                && IsUserForcedCategoryOverSheetMetal(forcedCategoryEarly))
            {
                hasForcedEarly = true;
            }
            else
            {
                hasForcedEarly = TryResolveForcedBomCategory(partDoc, out forcedCategoryEarly, allowTopologyVectorLookup)
                    && IsUserForcedCategoryOverSheetMetal(forcedCategoryEarly);
            }

            if (hasForcedEarly)
            {
                materialPropertyWriteAllowed = false;
            }
            swResolve.Stop();
            RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "TryResolveForcedBomCategory", forcedCategoryEarly, swResolve.ElapsedMilliseconds);

            // 强制类别快路径：跳过切割清单遍历（外购件/管件/机加标注查询可从十余秒降到秒级）
            if (hasForcedEarly)
            {
                Stopwatch swActivateFast = Stopwatch.StartNew();
                TryActivateReferencedConfigurationForBomPart(partDoc, targetComponent);
                swActivateFast.Stop();
                RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "TryActivateReferencedConfiguration", "forced-fast", swActivateFast.ElapsedMilliseconds);

                PartDoc partFast = (PartDoc)partDoc;
                FillPartDimensionDisplayForCategory(
                    partFast,
                    isSheetMetal: false,
                    boundingBoxLength: 0,
                    boundingBoxWidth: 0,
                    thickness: 0,
                    forcedCategoryEarly,
                    out string dimensionStrFast,
                    out double? nonSheetMinDimFast);

                string materialDisplayFast = ResolveSheetMetalBomMaterialDisplay(partDoc, targetComponent, 0, false);
                var forcedResolution = new BomPartCategoryResolution(
                    forcedCategoryEarly,
                    dimensionStrFast,
                    "",
                    0,
                    false,
                    0,
                    materialDisplayFast,
                    false,
                    0,
                    nonSheetMinDimFast,
                    partLogName);

                if (!string.IsNullOrEmpty(partPath))
                {
                    BomCategoryCache.SetCached(
                        partPath,
                        configName,
                        forcedCategoryEarly,
                        dimensionStrFast,
                        "",
                        0,
                        false,
                        0,
                        false,
                        materialDisplayFast,
                        0);
                }

                if (!nestUnderHost)
                {
                    RefreshPlanProgressStore.SetDynamicStageDone(stageKey, $"类别：{forcedCategoryEarly}（强制快路径）");
                }

                return forcedResolution;
            }

            // GetPartBox / 切割清单 / 拓扑体均随「当前激活配置」变化；装配体 BOM 行必须对齐该实例的引用配置，否则会读到其它配置的尺寸（方管常见为截面错成 60x75.6 等）。
            Stopwatch swActivate = Stopwatch.StartNew();
            TryActivateReferencedConfigurationForBomPart(partDoc, targetComponent);
            swActivate.Stop();
            RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "TryActivateReferencedConfiguration", "", swActivate.ElapsedMilliseconds);

            PartDoc part = (PartDoc)partDoc;
            Feature swFeature = (Feature)part.FirstFeature();
            bool isSheetMetal = false;
            double thickness = 0;
            double boundingBoxLength = 0;
            double boundingBoxWidth = 0;
            double cutListBlankAreaSum = 0;
            bool hasCutListBlankAreaProp = false;
            int materialWrites = 0;

            Feature cutListFolder = null;
            Stopwatch swCutList = Stopwatch.StartNew();
            while (swFeature != null)
            {
                if (swFeature.GetTypeName2() == "SolidBodyFolder")
                {
                    cutListFolder = swFeature;
                    break;
                }
                swFeature = (Feature)swFeature.GetNextFeature();
            }

            var sheetMetalThicknessesForMaterial = new List<double>();
            if (cutListFolder != null)
            {
                BodyFolder swBodyFolder = (BodyFolder)cutListFolder.GetSpecificFeature2();
                CutListProperties.PrepareCutListFolder(swBodyFolder);

                Feature subfeat = (Feature)cutListFolder.GetFirstSubFeature();

                while (subfeat != null)
                {
                    if (CutListProperties.TryReadItemMeasurements(subfeat.CustomPropertyManager, out CutListItemMeasurements meas)
                        && meas.IsSheetMetal)
                    {
                        if (meas.BoundingBoxLength > 0)
                        {
                            boundingBoxLength = meas.BoundingBoxLength;
                        }

                        if (meas.BoundingBoxWidth > 0)
                        {
                            boundingBoxWidth = meas.BoundingBoxWidth;
                        }

                        if (meas.HasBlankBoundingBoxArea)
                        {
                            cutListBlankAreaSum += meas.BlankBoundingBoxArea;
                            hasCutListBlankAreaProp = true;
                        }

                        thickness = meas.SheetMetalThickness;
                        isSheetMetal = true;

                        if (meas.SheetMetalThickness > 0.1)
                        {
                            sheetMetalThicknessesForMaterial.Add(meas.SheetMetalThickness);
                        }
                    }

                    subfeat = (Feature)subfeat.GetNextSubFeature();
                }
            }
            swCutList.Stop();
            RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "ReadCutList", $"isSheetMetal={isSheetMetal}", swCutList.ElapsedMilliseconds);

            Stopwatch swBoost = Stopwatch.StartNew();
            TryBoostSheetMetalDetectionFromFeatureTree(part, ref isSheetMetal, ref thickness, ref boundingBoxLength, ref boundingBoxWidth);
            swBoost.Stop();
            RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "TryBoostSheetMetalDetection", $"isSheetMetal={isSheetMetal}", swBoost.ElapsedMilliseconds);

            // 改板厚后切割清单常滞后；「材料」属性优先用钣金特征实时厚度（SheetMetalFeatureData）。
            List<double> featureThicknessesForMaterial = CollectSheetMetalFeatureThicknessesMm(part);
            List<double> thicknessesForMaterialWrite = featureThicknessesForMaterial.Count > 0
                ? featureThicknessesForMaterial
                : sheetMetalThicknessesForMaterial;
            if (featureThicknessesForMaterial.Count > 0)
            {
                isSheetMetal = true;
                thickness = featureThicknessesForMaterial
                    .OrderByDescending(t => t)
                    .First();
            }

            if (materialPropertyWriteAllowed && thicknessesForMaterialWrite.Count > 0)
            {
                TryWriteSheetMetalMaterialCustomProperty(
                    partDoc,
                    part,
                    targetComponent,
                    thicknessesForMaterialWrite,
                    partLogName,
                    ref materialWrites);
            }

            string dimensionStr = "";
            string unfoldedDimensionStr = "";
            string categoryStr = "";
            double? nonSheetMinDim = null;

            bool hasForcedCategory = !string.IsNullOrEmpty(forcedCategoryEarly);
            string forcedCategory = forcedCategoryEarly;
            bool forcedUserCategoryOverSheetMetal = hasForcedCategory
                && IsUserForcedCategoryOverSheetMetal(forcedCategory);

            if (forcedUserCategoryOverSheetMetal)
            {
                categoryStr = forcedCategory;
                FillPartDimensionDisplayForCategory(
                    part,
                    isSheetMetal,
                    boundingBoxLength,
                    boundingBoxWidth,
                    thickness,
                    forcedCategory,
                    out dimensionStr,
                    out nonSheetMinDim);
            }
            else if (isSheetMetal && boundingBoxLength > 0 && boundingBoxWidth > 0)
            {
                double maxLength = Math.Max(boundingBoxLength, boundingBoxWidth);
                double minLength = Math.Min(boundingBoxLength, boundingBoxWidth);
                double[] dimensions = new double[] { maxLength, minLength, thickness };
                Array.Sort(dimensions);
                unfoldedDimensionStr = $"{FormatDimension(dimensions[0])}x{FormatDimension(dimensions[1])}x{FormatDimension(dimensions[2])}";
                dimensionStr = TryFormatSheetMetalBodiesUnionBoxDisplay(part);
                if (string.IsNullOrEmpty(dimensionStr))
                {
                    dimensionStr = unfoldedDimensionStr;
                }

                if (IsMachiningByDefaultPlateThickness(thickness))
                {
                    categoryStr = "机加件";
                    Debug.WriteLine(
                        $"机加件(板厚>{MachiningDefaultMinPlateThicknessMm}mm) '{partLogName}' 规格尺寸: {dimensionStr}, 板厚: {thickness:F2}mm");
                }
                else
                {
                    categoryStr = "钣金件";
                    Debug.WriteLine(
                        $"钣金件 '{partLogName}' 规格尺寸(GetBodyBox): {dimensionStr}, 展开尺寸: {unfoldedDimensionStr}, 类别: {categoryStr}");
                }
            }
            else if (isSheetMetal)
            {
                if (IsMachiningByDefaultPlateThickness(thickness))
                {
                    var dimensions = PartDimensionHelper.GetPartDimensions(part);
                    double[] dims = new double[] { dimensions.length, dimensions.width, dimensions.height };
                    Array.Sort(dims);
                    nonSheetMinDim = dims[0];
                    dimensionStr = $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";
                    categoryStr = "机加件";
                    Debug.WriteLine(
                        $"机加件(板厚>{MachiningDefaultMinPlateThicknessMm}mm) '{partLogName}' 尺寸: {dimensionStr}, 板厚: {thickness:F2}mm");
                }
                else
                {
                    PartDimensionHelper.GetPartDimensions(part);
                    dimensionStr = "000";
                    categoryStr = "钣金件展开错误";
                }
            }
            else if (hasForcedCategory)
            {
                categoryStr = forcedCategory;
                FillPartDimensionDisplayForCategory(
                    part,
                    isSheetMetal,
                    boundingBoxLength,
                    boundingBoxWidth,
                    thickness,
                    forcedCategory,
                    out dimensionStr,
                    out nonSheetMinDim);
            }
            else
            {
                Stopwatch swDim = Stopwatch.StartNew();
                var dimensions = PartDimensionHelper.GetPartDimensions(part);
                swDim.Stop();
                RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "GetPartDimensions", "", swDim.ElapsedMilliseconds);

                double[] dims = new double[] { dimensions.length, dimensions.width, dimensions.height };
                Array.Sort(dims);
                nonSheetMinDim = dims[0];
                dimensionStr = $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";

                Stopwatch swTube = Stopwatch.StartNew();
                bool isTubePart = IsTubePart(partDoc, stageKey, allowTopologyVectorLookup);
                swTube.Stop();
                RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "IsTubePart", $"result={isTubePart}", swTube.ElapsedMilliseconds);

                bool isMachiningPart = false;
                if (!isTubePart)
                {
                    Stopwatch swMach = Stopwatch.StartNew();
                    isMachiningPart = IsMachiningPart(partDoc, allowTopologyVectorLookup);
                    swMach.Stop();
                    RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "IsMachiningPart", $"result={isMachiningPart}", swMach.ElapsedMilliseconds);
                }
                else
                {
                    RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "IsMachiningPart", "skipped (tube)", 0);
                }
                if (isTubePart)
                {
                    categoryStr = "管件";
                }
                else if (isMachiningPart)
                {
                    categoryStr = "机加件";
                }
                else
                {
                    object[] children = targetComponent != null ? (object[])targetComponent.GetChildren() : null;
                    if (children != null && children.Length > 0)
                    {
                        categoryStr = "组合件";
                    }
                    else
                    {
                        categoryStr = "其他";
                    }
                }
            }

            bool isStainlessSheetMetal = isSheetMetal && IsStainlessSheetMetalPart(partDoc, targetComponent);
            string materialDisplay = ResolveSheetMetalBomMaterialDisplay(partDoc, targetComponent, thickness, isSheetMetal);

            var resolution = new BomPartCategoryResolution(
                categoryStr,
                dimensionStr,
                unfoldedDimensionStr,
                cutListBlankAreaSum,
                hasCutListBlankAreaProp,
                thickness,
                materialDisplay,
                isStainlessSheetMetal,
                materialWrites,
                nonSheetMinDim,
                partLogName);

            // 类别结果始终缓存；需写材料时由上方 cacheOkForCaller 决定是否跳过完整计算。
            if (!string.IsNullOrEmpty(partPath))
            {
                BomCategoryCache.SetCached(
                    partPath,
                    configName,
                    categoryStr,
                    dimensionStr,
                    unfoldedDimensionStr,
                    cutListBlankAreaSum,
                    hasCutListBlankAreaProp,
                    thickness,
                    isStainlessSheetMetal,
                    materialDisplay,
                    materialWrites);
            }

            if (!nestUnderHost)
            {
                RefreshPlanProgressStore.SetDynamicStageDone(stageKey, $"类别：{categoryStr}");
            }

            return resolution;
        }

        /// <summary>零件 solid body 数量（含隐藏）。</summary>
        public static int CountSolidBodies(ModelDoc2 partDoc)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return 0;
            }

            try
            {
                object[]? bodiesObj = ((PartDoc)partDoc).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                return bodiesObj?.Length ?? 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CountSolidBodies: {ex.Message}");
                return 0;
            }
        }

        /// <summary>单实体零件时返回该实体名；多实体或无实体时返回 null。</summary>
        public static string? TryGetSingleSolidBodyName(ModelDoc2 partDoc)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return null;
            }

            try
            {
                object[]? bodiesObj = ((PartDoc)partDoc).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (bodiesObj == null || bodiesObj.Length != 1 || bodiesObj[0] is not Body2 body)
                {
                    return null;
                }

                string name = body.Name?.Trim() ?? "";
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetSingleSolidBodyName: {ex.Message}");
                return null;
            }
        }

        private static Body2? FindSolidBodyByName(PartDoc part, string bodyName)
        {
            if (part == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return null;
            }

            string target = bodyName.Trim();
            try
            {
                object[]? bodiesObj = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (bodiesObj == null)
                {
                    return null;
                }

                foreach (object bodyObj in bodiesObj)
                {
                    if (bodyObj is not Body2 body)
                    {
                        continue;
                    }

                    string bn = body.Name?.Trim() ?? "";
                    if (string.IsNullOrEmpty(bn))
                    {
                        continue;
                    }

                    if (string.Equals(bn, target, StringComparison.OrdinalIgnoreCase)
                        || BodyNameMatchesCutListKey(bn, target))
                    {
                        return body;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"FindSolidBodyByName: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// 多实体零件：按单个 solid body 推断 BOM 类别（钣金件/机加件/管件/其他），不将整个零件视为单一钣金件。
        /// </summary>
        public static string ComputeBomStyleEntityCategory(
            ModelDoc2 partDoc,
            Component2? targetComponent,
            string bodyName)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART
                || string.IsNullOrWhiteSpace(bodyName))
            {
                return "";
            }

            TryActivateReferencedConfigurationForBomPart(partDoc, targetComponent);
            PartDoc part = (PartDoc)partDoc;
            string entityName = bodyName.Trim();
            Body2? targetBody = FindSolidBodyByName(part, entityName);
            if (targetBody == null)
            {
                return "其他";
            }

            Dictionary<string, SheetMetalCutListProps> cutListByBodyName = BuildSheetMetalCutListPropsByBodyName(part);
            if (IsSheetMetalFoldedSolidBody(targetBody))
            {
                double thicknessMm = 0;
                if (TryGetSheetMetalCutListPropsForBody(entityName, cutListByBodyName, out SheetMetalCutListProps cutProps))
                {
                    thicknessMm = cutProps.SheetMetalThicknessMm;
                }

                return IsMachiningByDefaultPlateThickness(thicknessMm) ? "机加件" : "钣金件";
            }

            if (IsTubeBodyByTopology(partDoc, entityName))
            {
                return "管件";
            }

            return "其他";
        }

        /// <summary>对指定 body 执行 WL 方管匹配（与 <see cref="IsTubePart"/> 中拓扑分支一致，但仅查单个实体）。</summary>
        public static bool IsTubeBodyByTopology(ModelDoc2 partDoc, string bodyName)
        {
            if (!UseTopologyForBom)
            {
                return false;
            }

            if (partDoc == null || string.IsNullOrWhiteSpace(bodyName))
            {
                return false;
            }

            try
            {
                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
                    return false;
                }

                List<BodyGraph> graphs;
                lock (_topologyMatchLock)
                {
                    graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                }

                if (graphs == null || graphs.Count == 0)
                {
                    return false;
                }

                string target = bodyName.Trim();
                BodyGraph? graph = graphs.FirstOrDefault(g =>
                    string.Equals(g.BodyName?.Trim(), target, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.FullBodyName?.Trim(), target, StringComparison.OrdinalIgnoreCase)
                    || BodyNameMatchesCutListKey(g.BodyName ?? "", target));

                if (graph == null)
                {
                    return false;
                }

                const double exactMatchThreshold = 0.999999;
                List<Dictionary<string, int>> wlFreq;
                lock (_topologyMatchLock)
                {
                    wlFreq = WLGraphKernel.PerformWLIterations(graph, iterations: 1);
                }

                if (wlFreq == null || wlFreq.Count == 0)
                {
                    return false;
                }

                var matches = db.FindBodiesByWLTags(
                    wlFreq,
                    topK: 5,
                    minSimilarity: exactMatchThreshold,
                    labelValueKeyword: "方管");
                foreach (var match in matches)
                {
                    if (match.Similarity < exactMatchThreshold)
                    {
                        continue;
                    }

                    string labelValue = match.LabelValue?.Trim() ?? string.Empty;
                    if (labelValue.Contains("方管") || labelValue.Contains("管件"))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IsTubeBodyByTopology: {ex.Message}");
            }

            return false;
        }

        /// <summary>从零件文件自定义属性读取「文档类别」等并映射为 BOM 标准类别；无有效映射时返回 false。</summary>
        private static bool TryResolveBomCategoryFromPartDocumentCustomProperties(ModelDoc2 partDoc, out string bomCategory)
        {
            bomCategory = "";
            if (partDoc == null)
            {
                return false;
            }

            foreach (string key in DocumentCategoryCustomPropertyKeys)
            {
                string raw;
                try
                {
                    raw = partDoc.GetCustomInfoValue("", key)?.Trim() ?? "";
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }

                if (TryMapRawDocumentCategoryToBomCategory(raw, out string mapped))
                {
                    bomCategory = mapped;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 用户标注优先的 BOM 类别（不读几何推断 / BOM 缓存）：
        /// 1) 文档自定义属性「文档类别 / 零件类别 / 类别」；
        /// 2) 拓扑向量库「零件类别」。
        /// </summary>
        public static bool TryResolveUserBomCategoryAnnotation(
            ModelDoc2? doc,
            string? filePath,
            out string bomCategory)
        {
            bomCategory = string.Empty;

            if (doc != null && TryResolveBomCategoryFromPartDocumentCustomProperties(doc, out bomCategory))
            {
                return true;
            }

            string path = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) && doc != null)
            {
                try
                {
                    path = doc.GetPathName()?.Trim() ?? string.Empty;
                }
                catch
                {
                    path = string.Empty;
                }
            }

            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            try
            {
                string vectorRaw = TopologyPartVectorStore.GetLabelValueByFilePath(
                    path,
                    TopologyPartTaxonomy.LegacyPartCategoryLabelKey);
                if (string.IsNullOrWhiteSpace(vectorRaw))
                {
                    vectorRaw = TopologyPartVectorStore.GetLabelValueByFilePath(path, null);
                }

                if (!string.IsNullOrWhiteSpace(vectorRaw)
                    && TryMapRawDocumentCategoryToBomCategory(vectorRaw.Trim(), out string mapped))
                {
                    bomCategory = mapped;
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveUserBomCategoryAnnotation 向量库：{ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// 切割清单未识别钣金、但特征树含 SheetMetal 时补判为钣金（避免仅有折弯特征、清单属性未求值时被归为「其他」）。
        /// </summary>
        private static void TryBoostSheetMetalDetectionFromFeatureTree(
            PartDoc part,
            ref bool isSheetMetal,
            ref double thickness,
            ref double boundingBoxLength,
            ref double boundingBoxWidth)
        {
            if (isSheetMetal || part == null)
            {
                return;
            }

            if (!PartHasSheetMetalFeatureInTree(part))
            {
                return;
            }

            Feature? cutListFolder = null;
            Feature swFeature = (Feature)part.FirstFeature();
            while (swFeature != null)
            {
                if (swFeature.GetTypeName2() == "SolidBodyFolder")
                {
                    cutListFolder = swFeature;
                    break;
                }

                swFeature = (Feature)swFeature.GetNextFeature();
            }

            if (cutListFolder != null)
            {
                BodyFolder swBodyFolder = (BodyFolder)cutListFolder.GetSpecificFeature2();
                CutListProperties.PrepareCutListFolder(swBodyFolder);

                Feature subfeat = (Feature)cutListFolder.GetFirstSubFeature();
                while (subfeat != null)
                {
                    if (CutListProperties.TryReadItemMeasurements(subfeat.CustomPropertyManager, out CutListItemMeasurements meas))
                    {
                        if (meas.SheetMetalThickness > 0.1)
                        {
                            thickness = meas.SheetMetalThickness;
                        }

                        if (meas.BoundingBoxLength > 0)
                        {
                            boundingBoxLength = meas.BoundingBoxLength;
                        }

                        if (meas.BoundingBoxWidth > 0)
                        {
                            boundingBoxWidth = meas.BoundingBoxWidth;
                        }
                    }

                    subfeat = (Feature)subfeat.GetNextSubFeature();
                }
            }

            if (thickness <= 0.1)
            {
                double t = get_thickness_from_solidfolder.run((ModelDoc2)part);
                if (t > 0.1)
                {
                    thickness = t;
                }
            }

            isSheetMetal = true;
            Debug.WriteLine($"特征树补判钣金: {((ModelDoc2)part).GetTitle()}, 厚度={thickness:F2}, 展开框={boundingBoxLength:F1}x{boundingBoxWidth:F1}");
        }

        private static bool PartHasSheetMetalFeatureInTree(PartDoc part)
        {
            try
            {
                object[]? partBodies = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                if (partBodies != null)
                {
                    foreach (object bodyObject in partBodies)
                    {
                        if (bodyObject is Body2 body && BodyHasSheetMetalFeature(body))
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartHasSheetMetalFeatureInTree GetBodies2: {ex.Message}");
            }

            Feature swFeature = (Feature)part.FirstFeature();
            while (swFeature != null)
            {
                if (string.Equals(swFeature.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                swFeature = (Feature)swFeature.GetNextFeature();
            }

            return false;
        }

        /// <summary>拓扑库用户「零件类别」或零件文件自定义属性；非钣金时用于补全类别，管件/机加件/外购件可覆盖切割清单。</summary>
        private static bool TryResolveForcedBomCategory(
            ModelDoc2 partDoc,
            out string bomCategory,
            bool allowTopologyVectorLookup = true)
        {
            if (allowTopologyVectorLookup
                && TryResolveBomCategoryFromUserTopologyLabel(partDoc, out bomCategory))
            {
                return true;
            }

            return TryResolveBomCategoryFromPartDocumentCustomProperties(partDoc, out bomCategory);
        }

        /// <summary>从拓扑向量库按文档名语义相似度读取零件「基础型材」并映射为 BOM 标准类别。不再调用 TopologyLabeler 建拓扑。</summary>
        private static bool TryResolveBomCategoryFromUserTopologyLabel(ModelDoc2 partDoc, out string bomCategory)
        {
            bomCategory = "";
            try
            {
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return false;
                }

                string partPath = partDoc.GetPathName() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    return false;
                }

                TopologyPartVectorStore.Initialize();
                if (TopologyPartVectorStore.TryFindBestMatch(partPath, out var vectorHit, threshold: 0.8)
                    && string.Equals(vectorHit.DocType, "part", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = !string.IsNullOrWhiteSpace(vectorHit.LabelValue)
                        ? vectorHit.LabelValue
                        : vectorHit.LabelCategory;
                    if (!string.IsNullOrWhiteSpace(raw)
                        && TryMapRawDocumentCategoryToBomCategory(raw.Trim(), out bomCategory))
                    {
                        return true;
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取向量类别标注失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>标注为方管/机加件/其他/外购件等时写入零件「零件类别」自定义属性，供 BOM 与出图状态刷新读取。</summary>
        public static bool TryWritePartDocumentCategoryCustomProperty(ModelDoc2 partDoc, string categoryValue)
        {
            if (partDoc == null || string.IsNullOrWhiteSpace(categoryValue))
            {
                return false;
            }

            string raw = categoryValue.Trim();
            string mapped = TryMapRawDocumentCategoryToBomCategory(raw, out string bomCat) ? bomCat : raw;

            try
            {
                partDoc.DeleteCustomInfo2("", "零件类别");
                return partDoc.AddCustomInfo2("零件类别", (int)swCustomInfoType_e.swCustomInfoText, mapped);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"写入零件类别自定义属性失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>清除零件上与 BOM 类别相关的自定义属性（文档类别/零件类别/类别）。</summary>
        public static void TryClearPartDocumentCategoryCustomProperties(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return;
            }

            foreach (string key in DocumentCategoryCustomPropertyKeys)
            {
                try
                {
                    partDoc.DeleteCustomInfo2("", key);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"清除零件自定义属性 {key} 失败: {ex.Message}");
                }
            }
        }

        /// <summary>为已保存的零件或装配体写入「零件类别」文档属性（必要时静默打开、保存后关闭）。</summary>
        public static bool TryWriteDocumentCategoryCustomPropertyByPath(
            SldWorks swApp,
            string filePath,
            string categoryValue,
            out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath))
            {
                message = "文件路径为空";
                return false;
            }

            if (string.IsNullOrWhiteSpace(categoryValue))
            {
                message = "类别不能为空";
                return false;
            }

            bool openedHere = false;
            ModelDoc2? model = TryGetAlreadyOpenModelByPath(swApp, normalizedPath);
            if (model == null)
            {
                string ext = Path.GetExtension(normalizedPath);
                int docType;
                if (ext.Equals(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    docType = (int)swDocumentTypes_e.swDocPART;
                }
                else if (ext.Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    docType = (int)swDocumentTypes_e.swDocASSEMBLY;
                }
                else
                {
                    message = "仅支持 .sldprt 或 .sldasm 文件";
                    return false;
                }

                try
                {
                    int errors = 0;
                    int warnings = 0;
                    model = swApp.OpenDoc6(
                        normalizedPath,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = model != null;
                }
                catch (Exception ex)
                {
                    message = $"打开文档失败: {ex.Message}";
                    return false;
                }
            }

            if (model == null)
            {
                message = "无法打开目标文档";
                return false;
            }

            if (!TryWritePartDocumentCategoryCustomProperty(model, categoryValue))
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, normalizedPath);
                }

                message = "写入文档「零件类别」失败";
                return false;
            }

            try
            {
                int errors = 0;
                int warnings = 0;
                model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            }
            catch (Exception ex)
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, normalizedPath);
                }

                message = $"保存文档失败: {ex.Message}";
                return false;
            }

            string displayName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (openedHere)
            {
                try
                {
                    swApp.CloseDoc(model.GetTitle());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"关闭临时打开的文档失败：{ex.Message}");
                }
            }

            message = displayName;
            return true;
        }

        /// <summary>装配体文档属性：标注为「整机」/「装配体」时写入。</summary>
        public const string WholeMachineAssemblyTypePropertyKey = "装配体类型";

        /// <summary>装配体文档属性「装配体类型」= 整机（零件 BOM 按整机分段）。</summary>
        public const string WholeMachineAssemblyTypeValue = "整机";

        /// <summary>装配体文档属性「装配体类型」= 装配体（零件 BOM 单独一行、不展开子件、不显示子链接）。</summary>
        public const string AssemblyUnitAssemblyTypeValue = "装配体";

        /// <summary>
        /// 整机名称魔术串：<c>(总共下N台per)</c>（半角/全角括号均可、括号可有可无；兼容省略「下」的旧写法）。
        /// 去掉后用于整机/同名匹配；N 为数量倍数。
        /// </summary>
        private static readonly Regex WholeMachineNameMagicQuantityRegex = new Regex(
            @"(?:[\(（]\s*)?总共\s*下?\s*(\d+)\s*台\s*per\s*(?:[\)）])?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// 解析整机名中的 <c>(总共下N台per)</c> / <c>(总共N台per)</c>：成功时 <paramref name="multiplier"/> = N（≥1），
        /// <paramref name="nameWithoutMagic"/> 为去掉该串后的名称。
        /// </summary>
        public static bool TryParseWholeMachineNameMagicQuantity(
            string? name,
            out int multiplier,
            out string nameWithoutMagic)
        {
            multiplier = 1;
            nameWithoutMagic = name?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(nameWithoutMagic))
            {
                return false;
            }

            Match match = WholeMachineNameMagicQuantityRegex.Match(nameWithoutMagic);
            if (!match.Success
                || !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                || n <= 0)
            {
                return false;
            }

            multiplier = n;
            nameWithoutMagic = WholeMachineNameMagicQuantityRegex.Replace(nameWithoutMagic, string.Empty).Trim();
            while (nameWithoutMagic.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                nameWithoutMagic = nameWithoutMagic.Replace("  ", " ");
            }

            return true;
        }

        /// <summary>去掉整机名中的 <c>(总共下N台per)</c>（兼容省略「下」），无则原样返回。</summary>
        public static string StripWholeMachineNameMagicQuantity(string? name)
        {
            TryParseWholeMachineNameMagicQuantity(name, out _, out string clean);
            return clean;
        }

        /// <summary>
        /// 名称/文件名是否含数量魔术串（倍数 &gt; 1 才算）。
        /// 数量放大不要求标注「装配体类型=整机」：文件名带 <c>(总共下N台per)</c> 即可生效。
        /// </summary>
        private static bool HasWholeMachineNameMagic(string? nameOrPath)
        {
            if (string.IsNullOrWhiteSpace(nameOrPath))
            {
                return false;
            }

            string name = nameOrPath.Trim();
            if (name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                name = Path.GetFileNameWithoutExtension(name) ?? name;
            }

            return TryParseWholeMachineNameMagicQuantity(name, out int magic, out _) && magic > 1;
        }

        /// <summary>文件路径 stem（无扩展名）去掉魔术串后的匹配名。</summary>
        private static string GetWholeMachineMatchStemFromPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string stem = Path.GetFileNameWithoutExtension(path.Trim())?.Trim() ?? string.Empty;
            return StripWholeMachineNameMagicQuantity(stem);
        }

        /// <summary>
        /// 整机组显示名：去掉 <c>(总共下N台per)</c>（兼容省略「下」）后用于分段/同名匹配；
        /// <paramref name="nameMagicMultiplier"/> 取 BOM 名与文件名中的较大倍数（无则为 1）。
        /// </summary>
        private static string ResolveWholeMachineGroupName(
            string? bomPartName,
            string? partPath,
            out int nameMagicMultiplier)
        {
            TryParseWholeMachineNameMagicQuantity(bomPartName, out int magicBom, out string cleanBom);
            TryParseWholeMachineNameMagicQuantity(
                string.IsNullOrWhiteSpace(partPath) ? null : Path.GetFileNameWithoutExtension(partPath),
                out int magicPath,
                out string cleanPath);

            nameMagicMultiplier = Math.Max(1, Math.Max(magicBom, magicPath));

            string group = !string.IsNullOrWhiteSpace(cleanBom)
                ? cleanBom.Trim()
                : (bomPartName?.Trim() ?? string.Empty);
            group = StripWholeMachineNameMagicQuantity(group);
            if (string.IsNullOrWhiteSpace(group) && !string.IsNullOrWhiteSpace(cleanPath))
            {
                group = cleanPath.Trim();
            }

            if (string.IsNullOrWhiteSpace(group))
            {
                group = bomPartName?.Trim() ?? string.Empty;
            }

            return group;
        }

        /// <summary>按去魔术串后的整机名查找套数缩放（兼容仍带魔术串的组名）。</summary>
        private static bool TryGetWholeMachineProxySetScale(
            Dictionary<string, WholeMachineProxySetScale> scales,
            string? groupName,
            out WholeMachineProxySetScale? scale)
        {
            scale = null;
            if (scales == null || string.IsNullOrWhiteSpace(groupName))
            {
                return false;
            }

            if (scales.TryGetValue(groupName, out scale) && scale != null)
            {
                return true;
            }

            string clean = StripWholeMachineNameMagicQuantity(groupName);
            return !string.IsNullOrEmpty(clean)
                && scales.TryGetValue(clean, out scale)
                && scale != null;
        }

        /// <summary>读取文档属性「装配体类型」原文（失败返回空串）。</summary>
        private static string ReadAssemblyTypePropertyValue(ModelDoc2? doc)
        {
            if (doc == null)
            {
                return string.Empty;
            }

            int docType = doc.GetType();
            if (docType != (int)swDocumentTypes_e.swDocASSEMBLY
                && docType != (int)swDocumentTypes_e.swDocPART)
            {
                return string.Empty;
            }

            try
            {
                return doc.GetCustomInfoValue("", WholeMachineAssemblyTypePropertyKey)?.Trim() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>装配体/零件是否已标注为整机（读文档属性「装配体类型」）。</summary>
        public static bool IsWholeMachineAssembly(ModelDoc2? doc)
        {
            return string.Equals(
                ReadAssemblyTypePropertyValue(doc),
                WholeMachineAssemblyTypeValue,
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>子装配体是否已标注为「装配体」整件单元（单独成行、不展开子件）。</summary>
        public static bool IsMarkedAssemblyUnit(ModelDoc2? doc)
        {
            return string.Equals(
                ReadAssemblyTypePropertyValue(doc),
                AssemblyUnitAssemblyTypeValue,
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsWholeMachineAssemblyComponent(
            Component2? component,
            SldWorks? swApp = null,
            string? filePath = null)
        {
            if (component != null)
            {
                TryResolveLightweightComponentForBomFilter(component);
                if (component.GetModelDoc2() is ModelDoc2 doc && IsWholeMachineAssembly(doc))
                {
                    return true;
                }

                if (string.IsNullOrWhiteSpace(filePath))
                {
                    try
                    {
                        filePath = component.GetPathName();
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            return !string.IsNullOrWhiteSpace(filePath)
                && IsWholeMachineAssemblyByPath(swApp, filePath);
        }

        /// <summary>
        /// 按文件路径判定装配体/零件是否标了「装配体类型」= 整机。
        /// 不依赖 component 是否已解析（导出时零件可能为轻量未解析、<c>GetModelDoc2</c> 返回 null）；
        /// 必要时静默 <c>OpenDoc6</c> 打开 → 读 custom prop → 关闭。
        /// </summary>
        public static bool IsWholeMachineAssemblyByPath(SldWorks? swApp, string filePath)
            => EvaluateAssemblyTypePropertyByPath(swApp, filePath, allowPart: true, IsWholeMachineAssembly);

        /// <summary>
        /// 按文件路径判定子装配体是否标了「装配体类型」= 装配体。
        /// </summary>
        public static bool IsMarkedAssemblyUnitByPath(SldWorks? swApp, string filePath)
            => EvaluateAssemblyTypePropertyByPath(swApp, filePath, allowPart: false, IsMarkedAssemblyUnit);

        private static bool EvaluateAssemblyTypePropertyByPath(
            SldWorks? swApp,
            string filePath,
            bool allowPart,
            Func<ModelDoc2?, bool> predicate)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(filePath) || predicate == null)
            {
                return false;
            }

            string path = filePath.Trim();
            if (!File.Exists(path))
            {
                return false;
            }

            bool isAsm = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            bool isPrt = path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            if (!isAsm && !(allowPart && isPrt))
            {
                return false;
            }

            int docType = isPrt
                ? (int)swDocumentTypes_e.swDocPART
                : (int)swDocumentTypes_e.swDocASSEMBLY;

            bool openedHere = false;
            ModelDoc2? doc = null;
            try
            {
                doc = swApp.GetOpenDocumentByName(path) as ModelDoc2;
                if (doc == null)
                {
                    try
                    {
                        string fileName = Path.GetFileName(path);
                        if (!string.IsNullOrEmpty(fileName))
                        {
                            doc = swApp.GetOpenDocumentByName(fileName) as ModelDoc2;
                        }
                    }
                    catch
                    {
                        // 忽略,继续尝试 OpenDoc6
                    }
                }

                if (doc == null)
                {
                    int errors = 0;
                    int warnings = 0;
                    doc = swApp.OpenDoc6(
                        path,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = doc != null;
                }

                if (doc == null)
                {
                    return false;
                }

                return predicate(doc);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"EvaluateAssemblyTypePropertyByPath({path}): {ex.Message}");
                return false;
            }
            finally
            {
                if (openedHere && doc != null)
                {
                    try
                    {
                        swApp.CloseDoc(doc.GetTitle());
                    }
                    catch (Exception closeEx)
                    {
                        Debug.WriteLine($"EvaluateAssemblyTypePropertyByPath 关闭临时文档失败：{closeEx.Message}");
                    }
                }
            }
        }

        /// <summary>按文件路径静默打开文档并读取 BOM 类别自定义属性；未命中时返回 false。</summary>
        private static bool TryResolveBomCategoryFromPartPath(
            SldWorks? swApp,
            string filePath,
            out string bomCategory)
        {
            bomCategory = "";
            if (swApp == null || string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            string path = filePath.Trim();
            if (!File.Exists(path))
            {
                return false;
            }

            if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int docType = path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                ? (int)swDocumentTypes_e.swDocPART
                : (int)swDocumentTypes_e.swDocASSEMBLY;

            bool openedHere = false;
            ModelDoc2? doc = null;
            try
            {
                doc = swApp.GetOpenDocumentByName(path) as ModelDoc2;
                if (doc == null)
                {
                    try
                    {
                        string fileName = Path.GetFileName(path);
                        if (!string.IsNullOrEmpty(fileName))
                        {
                            doc = swApp.GetOpenDocumentByName(fileName) as ModelDoc2;
                        }
                    }
                    catch
                    {
                        // 忽略，继续尝试 OpenDoc6
                    }
                }

                if (doc == null)
                {
                    int errors = 0;
                    int warnings = 0;
                    doc = swApp.OpenDoc6(
                        path,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = doc != null;
                }

                if (doc == null)
                {
                    return false;
                }

                return TryResolveBomCategoryFromPartDocumentCustomProperties(doc, out bomCategory);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveBomCategoryFromPartPath({path}): {ex.Message}");
                return false;
            }
            finally
            {
                if (openedHere && doc != null)
                {
                    try
                    {
                        swApp.CloseDoc(doc.GetTitle());
                    }
                    catch (Exception closeEx)
                    {
                        Debug.WriteLine($"TryResolveBomCategoryFromPartPath 关闭临时文档失败：{closeEx.Message}");
                    }
                }
            }
        }

        private static bool TryWriteDocumentTextCustomProperty(ModelDoc2 model, string propertyKey, string propertyValue)
        {
            if (model == null || string.IsNullOrWhiteSpace(propertyKey))
            {
                return false;
            }

            try
            {
                model.DeleteCustomInfo2("", propertyKey);
                return model.AddCustomInfo2(
                    propertyKey,
                    (int)swCustomInfoType_e.swCustomInfoText,
                    propertyValue?.Trim() ?? string.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"写入文档自定义属性 {propertyKey} 失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>为已保存的装配体/零件写入「装配体类型」= 整机（必要时静默打开、保存后关闭）。</summary>
        public static bool TryMarkWholeMachineAssemblyByPath(SldWorks swApp, string filePath, out string message)
        {
            return TryWriteAssemblyTextCustomPropertyByPath(
                swApp,
                filePath,
                WholeMachineAssemblyTypePropertyKey,
                WholeMachineAssemblyTypeValue,
                "整机",
                out message);
        }

        /// <summary>为已保存的子装配体写入「装配体类型」= 装配体（零件 BOM 单独一行、无子链接）。</summary>
        public static bool TryMarkAssemblyUnitByPath(SldWorks swApp, string filePath, out string message)
        {
            string path = filePath?.Trim() ?? string.Empty;
            if (!path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                message = "「标注为装配体」仅支持 .sldasm 子装配体";
                return false;
            }

            return TryWriteAssemblyTextCustomPropertyByPath(
                swApp,
                path,
                WholeMachineAssemblyTypePropertyKey,
                AssemblyUnitAssemblyTypeValue,
                "装配体",
                out message);
        }

        /// <summary>清除「装配体类型」整机标注（仅当当前值为整机时删除；支持 .sldasm / .sldprt）。</summary>
        public static bool TryClearWholeMachineAssemblyMarkByPath(SldWorks swApp, string filePath, out string message)
        {
            return TryClearAssemblyTypePropertyByPath(
                swApp,
                filePath,
                WholeMachineAssemblyTypeValue,
                allowPart: true,
                out message);
        }

        /// <summary>清除「装配体类型」= 装配体标注（仅当当前值为装配体时删除；仅 .sldasm）。</summary>
        public static bool TryClearAssemblyUnitMarkByPath(SldWorks swApp, string filePath, out string message)
        {
            string path = filePath?.Trim() ?? string.Empty;
            if (!path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                message = "「清除装配体标注」仅支持 .sldasm 子装配体";
                return false;
            }

            return TryClearAssemblyTypePropertyByPath(
                swApp,
                path,
                AssemblyUnitAssemblyTypeValue,
                allowPart: false,
                out message);
        }

        /// <summary>按期望值清除文档属性「装配体类型」（值不匹配时视为成功，不改文档）。</summary>
        private static bool TryClearAssemblyTypePropertyByPath(
            SldWorks swApp,
            string filePath,
            string expectedValue,
            bool allowPart,
            out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            bool isAsm = normalizedPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            bool isPrt = normalizedPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(normalizedPath) || !(isAsm || (allowPart && isPrt)))
            {
                message = allowPart ? "仅支持 .sldasm / .sldprt 文档" : "仅支持 .sldasm 文档";
                return false;
            }

            int docType = isPrt
                ? (int)swDocumentTypes_e.swDocPART
                : (int)swDocumentTypes_e.swDocASSEMBLY;

            bool openedHere = false;
            ModelDoc2? model = TryGetAlreadyOpenModelByPath(swApp, normalizedPath);
            if (model == null)
            {
                try
                {
                    int errors = 0;
                    int warnings = 0;
                    model = swApp.OpenDoc6(
                        normalizedPath,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = model != null;
                }
                catch (Exception ex)
                {
                    message = $"打开文档失败: {ex.Message}";
                    return false;
                }
            }

            if (model == null)
            {
                message = "无法打开目标文档";
                return false;
            }

            try
            {
                string current = ReadAssemblyTypePropertyValue(model);
                if (string.Equals(current, expectedValue, StringComparison.OrdinalIgnoreCase))
                {
                    model.DeleteCustomInfo2("", WholeMachineAssemblyTypePropertyKey);
                    int errors = 0;
                    int warnings = 0;
                    model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
                }
            }
            catch (Exception ex)
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, normalizedPath);
                }

                message = $"保存文档失败: {ex.Message}";
                return false;
            }

            string displayName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (openedHere)
            {
                try
                {
                    swApp.CloseDoc(model.GetTitle());
                }
                catch (Exception closeEx)
                {
                    Debug.WriteLine($"关闭临时打开的文档失败：{closeEx.Message}");
                }
            }

            message = displayName;
            return true;
        }

        private static bool TryWriteAssemblyTextCustomPropertyByPath(
            SldWorks swApp,
            string filePath,
            string propertyKey,
            string propertyValue,
            string labelForMessage,
            out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string normalizedPath = filePath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(normalizedPath)
                || !(normalizedPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                     || normalizedPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)))
            {
                message = "仅支持 .sldasm / .sldprt 文档";
                return false;
            }

            int docType = normalizedPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                ? (int)swDocumentTypes_e.swDocPART
                : (int)swDocumentTypes_e.swDocASSEMBLY;

            bool openedHere = false;
            ModelDoc2? model = TryGetAlreadyOpenModelByPath(swApp, normalizedPath);
            if (model == null)
            {
                try
                {
                    int errors = 0;
                    int warnings = 0;
                    model = swApp.OpenDoc6(
                        normalizedPath,
                        docType,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = model != null;
                }
                catch (Exception ex)
                {
                    message = $"打开文档失败: {ex.Message}";
                    return false;
                }
            }

            if (model == null)
            {
                message = "无法打开目标文档";
                return false;
            }

            if (!TryWriteDocumentTextCustomProperty(model, propertyKey, propertyValue))
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, normalizedPath);
                }

                message = $"写入文档属性「{propertyKey}」失败";
                return false;
            }

            try
            {
                int errors = 0;
                int warnings = 0;
                model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            }
            catch (Exception ex)
            {
                if (openedHere)
                {
                    fast_document_close.CloseWithoutSave(swApp, model, normalizedPath);
                }

                message = $"保存文档失败: {ex.Message}";
                return false;
            }

            string displayName = Path.GetFileNameWithoutExtension(normalizedPath);
            if (openedHere)
            {
                try
                {
                    swApp.CloseDoc(model.GetTitle());
                }
                catch (Exception closeEx)
                {
                    Debug.WriteLine($"关闭临时打开的文档失败：{closeEx.Message}");
                }
            }

            message = displayName;
            return true;
        }

        private static void FillPartDimensionDisplayForCategory(
            PartDoc part,
            bool isSheetMetal,
            double boundingBoxLength,
            double boundingBoxWidth,
            double thickness,
            string category,
            out string dimensionStr,
            out double? nonSheetMinDim)
        {
            dimensionStr = "";
            nonSheetMinDim = null;

            bool useSheetMetalUnfoldBox = isSheetMetal
                && boundingBoxLength > 0
                && boundingBoxWidth > 0
                && IsSheetMetalExpandCategory(category);

            if (useSheetMetalUnfoldBox)
            {
                double maxLength = Math.Max(boundingBoxLength, boundingBoxWidth);
                double minLength = Math.Min(boundingBoxLength, boundingBoxWidth);
                double[] dimensions = new double[] { maxLength, minLength, thickness };
                Array.Sort(dimensions);
                dimensionStr = $"{FormatDimension(dimensions[0])}x{FormatDimension(dimensions[1])}x{FormatDimension(dimensions[2])}";
                return;
            }

            if (isSheetMetal && IsSheetMetalExpandErrorCategory(category))
            {
                PartDimensionHelper.GetPartDimensions(part);
                dimensionStr = "000";
                return;
            }

            var dimensionsStruct = PartDimensionHelper.GetPartDimensions(part);
            double[] dims = new double[] { dimensionsStruct.length, dimensionsStruct.width, dimensionsStruct.height };
            Array.Sort(dims);
            nonSheetMinDim = dims[0];
            dimensionStr = $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";
        }

        /// <summary>与 PDM/企业模板常见字段一致：按顺序尝试，先命中的为准。</summary>
        private static readonly string[] DocumentCategoryCustomPropertyKeys =
        {
            "文档类别",
            "零件类别",
            "类别",
        };

        /// <summary>将属性中的文字映射为 BOM「类别」列标准类别之一；无法识别则返回 false。</summary>
        private static bool TryMapRawDocumentCategoryToBomCategory(string raw, out string mapped)
        {
            mapped = "";
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string s = raw.Trim();
            if (string.Equals(s, "钣金件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "钣金件展开错误", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "管件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "机加件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "组合件", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "其他", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "外购件", StringComparison.OrdinalIgnoreCase))
            {
                mapped = s;
                return true;
            }

            string compact = s.Replace(" ", "").Replace("\t", "");
            if (compact.Length == 0)
            {
                return false;
            }

            if (compact.Contains("展开") && (compact.Contains("错") || compact.Contains("誤")))
            {
                mapped = "钣金件展开错误";
                return true;
            }

            if (compact.Contains("钣金") || compact.Contains("板金"))
            {
                mapped = "钣金件";
                return true;
            }

            if (compact.Contains("方管")
                || compact.Contains("管件")
                || compact.Contains("圆管")
                || compact.Contains("焊管")
                || compact.Contains("管材"))
            {
                mapped = "管件";
                return true;
            }

            if (compact.Contains("机加"))
            {
                mapped = "机加件";
                return true;
            }

            if (compact.Contains("组合"))
            {
                mapped = "组合件";
                return true;
            }

            if (compact.Contains("其他") || compact.Contains("其它"))
            {
                mapped = "其他";
                return true;
            }

            if (compact.Contains("外购"))
            {
                mapped = "外购件";
                return true;
            }

            return false;
        }

        /// <summary>与 <see cref="asm2do"/> 批量展开导出筛选一致（仅正常钣金件，不含展开错误）。</summary>
        public static bool IsSheetMetalExpandCategory(string? category) =>
            string.Equals((category ?? string.Empty).Trim(), "钣金件", StringComparison.OrdinalIgnoreCase);

        /// <summary>BOM「类别」为钣金但展开图异常，批量展开导出应跳过。</summary>
        public static bool IsSheetMetalExpandErrorCategory(string? category) =>
            string.Equals((category ?? string.Empty).Trim(), "钣金件展开错误", StringComparison.OrdinalIgnoreCase);

        /// <summary>与 asm2check / 批量修正折弯等一致：含正常钣金与展开错误类。</summary>
        public static bool IsSheetMetalBomCategory(string? category) =>
            IsSheetMetalExpandCategory(category) || IsSheetMetalExpandErrorCategory(category);

        /// <summary>任务窗格 / 桥接 UI：钣金件展示展开尺寸，其它类别展示规格尺寸。</summary>
        public static string ResolveBomPartDimensionForUiDisplay(BomPartCategoryResolution resolution)
        {
            if (IsSheetMetalBomCategory(resolution.Category)
                && !string.IsNullOrEmpty(resolution.UnfoldedDimensionDisplay))
            {
                return resolution.UnfoldedDimensionDisplay;
            }

            return resolution.DimensionDisplay ?? "";
        }

        /// <summary>同 <see cref="ResolveBomPartDimensionForUiDisplay"/>，空串时返回 null（供 JSON 桥接）。</summary>
        public static string? ResolveBomPartDimensionForUiDisplayOrNull(BomPartCategoryResolution resolution)
        {
            string display = ResolveBomPartDimensionForUiDisplay(resolution);
            return string.IsNullOrEmpty(display) ? null : display;
        }

        /// <summary>零件出图状态页「零件类型」展示：将「钣金件展开错误」并入「钣金件」（BOM「类别」列仍保留细分）。</summary>
        public static string NormalizePartDrawingDisplayType(string? partType)
        {
            string t = (partType ?? string.Empty).Trim();
            if (string.Equals(t, "钣金件展开错误", StringComparison.OrdinalIgnoreCase))
            {
                return "钣金件";
            }

            return t;
        }

        /// <summary>与 BOM「类别」列、管件专项导出及 STEP 出图判定一致。</summary>
        public static bool IsPipePartCategory(string? category) =>
            string.Equals((category ?? string.Empty).Trim(), "管件", StringComparison.OrdinalIgnoreCase);

        /// <summary>板厚超过此值（mm）时默认归入机加件，不再按钣金件处理（&gt;5.5 → 机加）。</summary>
        public const double MachiningDefaultMinPlateThicknessMm = 5.5;

        /// <summary>板厚严格大于 <see cref="MachiningDefaultMinPlateThicknessMm"/> mm 时视为机加件默认规则。</summary>
        public static bool IsMachiningByDefaultPlateThickness(double thicknessMm) =>
            thicknessMm > MachiningDefaultMinPlateThicknessMm + 1e-9;

        /// <summary>与 BOM「类别」列、机加专项导出一致。</summary>
        public static bool IsMachiningPartCategory(string? category) =>
            string.Equals((category ?? string.Empty).Trim(), "机加件", StringComparison.OrdinalIgnoreCase);

        /// <summary>与 BOM「类别」列、外购件标注一致。</summary>
        public static bool IsPurchasedPartCategory(string? category) =>
            string.Equals((category ?? string.Empty).Trim(), "外购件", StringComparison.OrdinalIgnoreCase);

        /// <summary>外购件识别关键字：装配体名（含组件名 / 文件名）包含这些词就当外购件整行处理。</summary>
        private static readonly string[] PurchasedNameKeywords =
        {
            "外购",
        };

        /// <summary>装配体名（含组件名 / 文件名，去后缀）是否带「外购」二字 → 视为外购件。</summary>
        public static bool IsPurchasedAssemblyName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            foreach (string keyword in PurchasedNameKeywords)
            {
                if (string.IsNullOrEmpty(keyword))
                {
                    continue;
                }

                if (trimmed.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>零件 BOM：文档属性标注为外购件或名称含「外购」的子装配体（单独一行、不展开子件、不开子表）。</summary>
        private static bool IsPurchasedAssemblyBomUnit(
            Component2 component,
            SldWorks? swApp,
            string? asmFilePath)
        {
            if (component == null
                || string.IsNullOrWhiteSpace(asmFilePath)
                || !asmFilePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            if (doc != null && doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                && TryResolveBomCategoryFromPartDocumentCustomProperties(doc, out string cat)
                && IsPurchasedPartCategory(cat))
            {
                return true;
            }

            if (swApp != null
                && TryResolveBomCategoryFromPartPath(swApp, asmFilePath!, out string pathCat)
                && IsPurchasedPartCategory(pathCat))
            {
                return true;
            }

            foreach (string candidate in EnumerateWeldmentNameCandidates(component, asmFilePath))
            {
                if (IsPurchasedAssemblyName(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>焊接件识别关键字：装配体名（含组件名 / 文件名）包含这些词就当焊接件整行处理。</summary>
        private static readonly string[] WeldmentNameKeywords =
        {
            "焊接",
        };

        /// <summary>不锈钢段关键字（与「焊接」组合匹配，中间可有其它字）。</summary>
        private const string StainlessNameKeyword = "不锈钢";

        /// <summary>装配体名（含组件名 / 文件名，去后缀）是否带「焊接」二字 → 视为焊接件。</summary>
        public static bool IsWeldmentAssemblyName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            foreach (string keyword in WeldmentNameKeywords)
            {
                if (string.IsNullOrEmpty(keyword))
                {
                    continue;
                }

                if (trimmed.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 装配体名是否同时含「不锈钢」与「焊接」（顺序不限）
        /// → 不锈钢焊接件（非喷漆、不展开子件）。
        /// </summary>
        public static bool IsStainlessWeldmentAssemblyName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            return trimmed.IndexOf(StainlessNameKeyword, StringComparison.OrdinalIgnoreCase) >= 0
                && trimmed.IndexOf("焊接", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>提取用于焊接件判名的候选名：组件名 + 路径文件名（去后缀），去方括号配置名。</summary>
        private static IEnumerable<string> EnumerateWeldmentNameCandidates(Component2 component, string? asmFilePath)
        {
            // C# 编译器禁止在 try-catch 内 yield return；先收集到列表再 yield，异常处理行为不变。
            var candidates = new List<string>();

            if (component != null)
            {
                try
                {
                    string? name2 = component.Name2;
                    if (!string.IsNullOrWhiteSpace(name2))
                    {
                        string cleanName = name2;
                        int slashIdx = cleanName.LastIndexOf('/');
                        if (slashIdx >= 0 && slashIdx < cleanName.Length - 1)
                        {
                            cleanName = cleanName.Substring(slashIdx + 1);
                        }

                        int bracketIdx = cleanName.IndexOf('@');
                        if (bracketIdx < 0)
                        {
                            bracketIdx = cleanName.IndexOf('[');
                        }

                        if (bracketIdx > 0)
                        {
                            cleanName = cleanName.Substring(0, bracketIdx);
                        }

                        cleanName = cleanName.Trim();
                        if (cleanName.Length > 0)
                        {
                            candidates.Add(cleanName);
                        }
                    }
                }
                catch
                {
                    // ignore: 组件名读取失败时仅靠路径名判断
                }
            }

            if (!string.IsNullOrWhiteSpace(asmFilePath))
            {
                try
                {
                    string baseName = Path.GetFileNameWithoutExtension(asmFilePath);
                    if (!string.IsNullOrWhiteSpace(baseName))
                    {
                        candidates.Add(baseName.Trim());
                    }
                }
                catch
                {
                    // ignore
                }
            }

            foreach (string c in candidates)
            {
                yield return c;
            }
        }

        /// <summary>零件 BOM：装配体名带「焊接」二字的子装配体不展开子件，单独一行（与外购件同等待遇）。</summary>
        private static bool IsWeldmentAssemblyBomUnit(Component2 component, string? asmFilePath)
        {
            if (component == null
                || string.IsNullOrWhiteSpace(asmFilePath)
                || !asmFilePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (string candidate in EnumerateWeldmentNameCandidates(component, asmFilePath))
            {
                if (IsWeldmentAssemblyName(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsMachiningAnnotatedAssembly(
            Component2 component,
            SldWorks? swApp,
            string? asmFilePath)
        {
            if (component == null
                || string.IsNullOrWhiteSpace(asmFilePath)
                || !asmFilePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            if (TryResolveUserBomCategoryAnnotation(doc, asmFilePath, out string category)
                && IsMachiningPartCategory(category))
            {
                return true;
            }

            return swApp != null
                && TryResolveBomCategoryFromPartPath(swApp, asmFilePath, out string pathCategory)
                && IsMachiningPartCategory(pathCategory);
        }

        private static bool IsMachiningAnnotatedWeldmentAssembly(
            Component2 component,
            SldWorks? swApp,
            string? asmFilePath)
        {
            return IsWeldmentAssemblyBomUnit(component, asmFilePath)
                && IsMachiningAnnotatedAssembly(component, swApp, asmFilePath);
        }

        /// <summary>
        /// 喷漆 BOM：名称带「焊接」且非不锈钢焊接件（同时含「不锈钢」+「焊接」）的装配体整件一行。
        /// </summary>
        private static bool IsPaintBomWeldmentAssemblyUnit(
            Component2 component,
            string? asmFilePath,
            SldWorks? swApp = null)
        {
            if (!IsWeldmentAssemblyBomUnit(component, asmFilePath)
                || IsMachiningAnnotatedAssembly(component, swApp, asmFilePath))
            {
                return false;
            }

            return !IsStainlessWeldmentAssemblyBomUnit(component, asmFilePath);
        }

        /// <summary>
        /// 名称同时含「不锈钢」与「焊接」的装配体：不计入喷漆 BOM，也不向下找子件。
        /// </summary>
        private static bool IsStainlessWeldmentAssemblyBomUnit(Component2 component, string? asmFilePath)
        {
            if (component == null
                || string.IsNullOrWhiteSpace(asmFilePath)
                || !asmFilePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (string candidate in EnumerateWeldmentNameCandidates(component, asmFilePath))
            {
                if (IsStainlessWeldmentAssemblyName(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>零件 BOM：喷漆/外购/焊接/标注为装配体 的子装配体均单独成行、不展开子件。</summary>
        private static bool IsPartBomStandaloneAssemblyUnit(
            Component2 component,
            SldWorks? swApp,
            string asmFilePath,
            HashSet<string> paintedNameSet)
        {
            return PaintedPartVectorStore.IsFileMarkedAsPainted(asmFilePath, paintedNameSet)
                || IsPurchasedAssemblyBomUnit(component, swApp, asmFilePath)
                || IsWeldmentAssemblyBomUnit(component, asmFilePath)
                || IsMarkedAssemblyBomUnit(component, swApp, asmFilePath);
        }

        /// <summary>零件 BOM：文档属性「装配体类型」= 装配体 → 单独一行、不展开子件、不显示子链接。</summary>
        private static bool IsMarkedAssemblyBomUnit(
            Component2 component,
            SldWorks? swApp,
            string? asmFilePath)
        {
            if (component == null
                || string.IsNullOrWhiteSpace(asmFilePath)
                || !asmFilePath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            TryResolveLightweightComponentForBomFilter(component);
            if (component.GetModelDoc2() is ModelDoc2 doc && IsMarkedAssemblyUnit(doc))
            {
                return true;
            }

            return swApp != null && IsMarkedAssemblyUnitByPath(swApp, asmFilePath!);
        }

        /// <summary>用户标注或文档属性指定的类别可覆盖切割清单钣金推断。</summary>
        private static bool IsUserForcedCategoryOverSheetMetal(string? category) =>
            IsMachiningPartCategory(category)
            || IsPipePartCategory(category)
            || IsPurchasedPartCategory(category);

        /// <summary>
        /// 零件实体 <see cref="Body2.GetBodyBox"/> 并集规格（长×宽×厚升序，毫米；与 BOM 规格尺寸格式一致）。
        /// </summary>
        public static string FormatPartSolidBodiesUnionBoxDisplay(PartDoc part)
        {
            if (part == null)
            {
                return "";
            }

            (double length, double width, double height) = PartDimensionHelper.GetPartDimensions(part);
            double[] dims = { length, width, height };
            if (dims[0] <= 0 && dims[1] <= 0 && dims[2] <= 0)
            {
                return "";
            }

            Array.Sort(dims);
            return $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";
        }

        /// <summary>零件 BOM「尺寸」列：一律使用实体并集包围盒（钣金亦不用展开尺寸）。</summary>
        public static string ResolveBomPartBoundingBoxDimensionForPartBom(BomPartCategoryResolution resolution)
        {
            if (!string.IsNullOrEmpty(resolution.DimensionDisplay))
            {
                return resolution.DimensionDisplay;
            }

            return resolution.UnfoldedDimensionDisplay ?? "";
        }

        /// <summary>
        /// 组件成品尺寸（毫米，长×宽×高升序）。
        /// 必须在<strong>组件自身模型坐标系</strong>下量取：若用父装配中 <see cref="Component2.GetBox"/>，
        /// 斜放实例会得到父坐标轴对齐包围盒（例如本地 40×125×825 被撑成 ~125×353×774）。
        /// </summary>
        private static string ResolveComponentBoundingBoxDimensionDisplay(Component2 component)
        {
            if (component == null)
            {
                return "";
            }

            try
            {
                TryResolveLightweightComponentForBomFilter(component);
                ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
                if (doc != null)
                {
                    TryActivateReferencedConfigurationForBomPart(doc, component);
                    int docType = doc.GetType();
                    if (docType == (int)swDocumentTypes_e.swDocPART)
                    {
                        string partDim = ResolvePartSpecDimension((PartDoc)doc);
                        if (!string.IsNullOrEmpty(partDim))
                        {
                            return partDim;
                        }
                    }
                    else if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        string asmDim = FormatSortedBoxDimensionMmFromCorners(
                            TryGetAssemblyModelBoxMeters((AssemblyDoc)doc));
                        if (!string.IsNullOrEmpty(asmDim))
                        {
                            return asmDim;
                        }
                    }
                }

                // 回退：父装配坐标系 AABB（斜放可能偏大）
                object? boxObj = component.GetBox(false, false);
                return FormatSortedBoxDimensionMmFromCorners(boxObj as double[]);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ResolveComponentBoundingBoxDimensionDisplay: {ex.Message}");
                return "";
            }
        }

        /// <summary>装配体文档自身坐标系下的包围盒（米，Xmin..Zmax）；与单独打开该装配体量取一致。</summary>
        private static double[]? TryGetAssemblyModelBoxMeters(AssemblyDoc assembly)
        {
            if (assembly == null)
            {
                return null;
            }

            try
            {
                // options=0：可见组件包围盒（相对本装配体原点，不受其在父装配中斜放影响）
                object? boxObj = assembly.GetBox(0);
                if (boxObj is double[] box && box.Length >= 6)
                {
                    return box;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetAssemblyModelBoxMeters: {ex.Message}");
            }

            return null;
        }

        /// <summary>米制角点 [Xmin,Ymin,Zmin,Xmax,Ymax,Zmax] → 毫米升序「长x宽x高」。</summary>
        private static string FormatSortedBoxDimensionMmFromCorners(double[]? box)
        {
            if (box == null || box.Length < 6)
            {
                return "";
            }

            double length = Math.Abs(box[3] - box[0]) * 1000.0;
            double width = Math.Abs(box[4] - box[1]) * 1000.0;
            double height = Math.Abs(box[5] - box[2]) * 1000.0;
            double[] dims = { length, width, height };
            Array.Sort(dims);
            if (dims[0] <= 0 && dims[1] <= 0 && dims[2] <= 0)
            {
                return "";
            }

            return $"{FormatDimension(dims[0])}x{FormatDimension(dims[1])}x{FormatDimension(dims[2])}";
        }

        /// <summary>零件成品尺寸：优先实体并集包围盒（与 BOM 规格一致），无实体时回退 GetPartBox（毫米，长×宽×高升序）。</summary>
        private static string ResolvePartSpecDimension(PartDoc part)
        {
            if (part == null)
            {
                return "";
            }

            try
            {
                var dims = PartDimensionHelper.GetPartDimensions(part);
                if (dims.length <= 0 && dims.width <= 0 && dims.height <= 0)
                {
                    return "";
                }

                double[] sortedDims = { dims.length, dims.width, dims.height };
                Array.Sort(sortedDims);
                return $"{FormatDimension(sortedDims[0])}x{FormatDimension(sortedDims[1])}x{FormatDimension(sortedDims[2])}";
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ResolvePartSpecDimension: {ex.Message}");
                return "";
            }
        }

        /// <summary>从 <see cref="GetLastBomParts"/> 按零件完整路径查「类别」；路径按 <see cref="Path.GetFullPath"/> 规范化后匹配。</summary>
        public static bool TryGetCachedBomCategoryForPartPath(string? partFullPath, out string category)
        {
            category = string.Empty;
            if (string.IsNullOrWhiteSpace(partFullPath))
            {
                return false;
            }

            string key = NormalizePartPathKey(partFullPath);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            foreach (BomPartExportInfo p in GetLastBomParts())
            {
                if (p == null || string.IsNullOrWhiteSpace(p.PartPath))
                {
                    continue;
                }

                if (!string.Equals(NormalizePartPathKey(p.PartPath), key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                category = p.Category?.Trim() ?? string.Empty;
                return !string.IsNullOrEmpty(category);
            }

            return false;
        }

        /// <summary>
        /// 最近 BOM 缓存中查零件数量：先按路径命中（同路径多实体行不累加，优先零件名一致的行），路径未命中再按零件名。
        /// 供 newdrw / new_drw_cnc 出图时把数量写入工程图文档；查不到返回 false。
        /// </summary>
        public static bool TryGetCachedBomQuantityForPartPath(string? partFullPath, string? partName, out int quantity)
        {
            quantity = 0;
            string key = NormalizePartPathKey(partFullPath);
            string name = partName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(key) && name.Length == 0)
            {
                return false;
            }

            BomPartExportInfo? byPath = null;
            BomPartExportInfo? byName = null;
            foreach (BomPartExportInfo p in GetLastBomParts())
            {
                if (p == null)
                {
                    continue;
                }

                if (byPath == null
                    && !string.IsNullOrEmpty(key)
                    && string.Equals(NormalizePartPathKey(p.PartPath), key, StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Length > 0 && string.Equals(p.PartName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                    {
                        byPath = p;
                        break;
                    }

                    byPath = p;
                    continue;
                }

                if (byName == null
                    && name.Length > 0
                    && string.Equals(p.PartName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
                {
                    byName = p;
                }
            }

            BomPartExportInfo? hit = byPath ?? byName;
            if (hit == null || hit.Quantity < 1)
            {
                return false;
            }

            quantity = hit.Quantity;
            return true;
        }

        private static string NormalizePartPathKey(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path.Trim();
            }
        }

        /// <summary>组件自身或任一父级被压缩（抑制）时，不应计入 BOM 导出与方管 STEP。</summary>
        private static bool IsComponentEffectivelySuppressed(Component2? component)
        {
            Component2? cur = component;
            while (cur != null)
            {
                try
                {
                    if (cur.IsSuppressed())
                    {
                        return true;
                    }
                }
                catch
                {
                    return true;
                }

                try
                {
                    cur = cur.GetParent() as Component2;
                }
                catch
                {
                    break;
                }
            }

            return false;
        }

        private static string? TryGetComponentPartPath(Component2 component)
        {
            if (component == null)
            {
                return null;
            }

            try
            {
                string path = component.GetPathName()?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(path))
                {
                    return path;
                }
            }
            catch
            {
                // ignore
            }

            try
            {
                return (component.GetModelDoc2() as ModelDoc2)?.GetPathName()?.Trim();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>仅统计装配体中未压缩的 .sldprt 实例数量（同路径累加），供方管 STEP 导入 BOM 数量列。</summary>
        public static Dictionary<string, int> BuildUnsuppressedPartPathQuantityMap(AssemblyDoc assembly)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (assembly == null)
            {
                return result;
            }

            object[]? allComponents = assembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return result;
            }

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 comp || IsComponentEffectivelySuppressed(comp))
                {
                    continue;
                }

                string? path = TryGetComponentPartPath(comp);
                if (string.IsNullOrWhiteSpace(path)
                    || !path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string key = NormalizePartPathKey(path);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (result.TryGetValue(key, out int existing))
                {
                    result[key] = existing + 1;
                }
                else
                {
                    result[key] = 1;
                }
            }

            return result;
        }

        /// <summary>
        /// 在按装配体实例计算 BOM 规格前，将零件文档激活到该组件的引用配置（与缩略图导出等处一致）。
        /// </summary>
        private static void TryActivateReferencedConfigurationForBomPart(ModelDoc2 partDoc, Component2? targetComponent)
        {
            if (partDoc == null || targetComponent == null)
            {
                return;
            }

            string cfg = targetComponent.ReferencedConfiguration?.Trim() ?? "";
            if (string.IsNullOrEmpty(cfg))
            {
                return;
            }

            try
            {
                partDoc.ShowConfiguration2(cfg);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"BOM 规格: ShowConfiguration2 失败 part={partDoc.GetTitle()}, cfg={cfg}: {ex.Message}");
            }
        }

        /// <summary>钣金/方管专项 BOM 需打开零件；轻化时 <c>GetModelDoc2</c> 常为 null。还原失败时忽略，由后续「非零件行」逻辑删行。</summary>
        private static void TryResolveLightweightComponentForBomFilter(Component2? component)
        {
            if (component == null)
            {
                return;
            }

            try
            {
                int sup = component.GetSuppression();
                if (sup == (int)swComponentSuppressionState_e.swComponentLightweight)
                {
                    component.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveLightweightComponentForBomFilter: {ex.Message}");
            }
        }

        /// <summary>
        /// 导出任何 BOM 之前监测装配树轻量化状态：递归检查全部零件与子装配体，
        /// 只要存在轻化组件就统一还原为完全解析（轻化 → 还原），
        /// 避免轻化零件 <c>GetModelDoc2</c>/自定义属性读取为 null 导致 BOM 缺行。
        /// 返回本次还原的轻化组件数量（无轻化组件返回 0）。
        /// </summary>
        public static int RestoreLightweightComponentsBeforeBomExport(ModelDoc2? swModel)
        {
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return 0;
            }

            int restoredCount = RestoreLightweightComponentsRecursive((AssemblyDoc)swModel, 0);
            if (restoredCount > 0)
            {
                Console.WriteLine($"轻量化监测：检测到 {restoredCount} 个轻化组件，已全部还原为完全解析。");
            }
            else
            {
                Console.WriteLine("轻量化监测：装配树中未检测到轻化组件，无需还原。");
            }

            return restoredCount;
        }

        /// <summary>递归还原装配树中全部轻化组件（零件与子装配体）为完全解析，返回累计还原数量。</summary>
        private static int RestoreLightweightComponentsRecursive(AssemblyDoc asmDoc, int restoredCount)
        {
            try
            {
                object[]? children = asmDoc.GetComponents(false) as object[];
                if (children == null)
                {
                    return restoredCount;
                }

                foreach (object childObj in children)
                {
                    if (childObj is not Component2 childComp)
                    {
                        continue;
                    }

                    try
                    {
                        int sup = childComp.GetSuppression();
                        if (sup == (int)swComponentSuppressionState_e.swComponentLightweight)
                        {
                            childComp.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                            restoredCount++;
                            Console.WriteLine($"轻量化监测：组件 {childComp.Name2} 由轻化还原为完全解析。");
                            sup = (int)swComponentSuppressionState_e.swComponentFullyResolved;
                        }

                        // 如果是子装配体，递归检查其内部轻化组件（轻化/完全解析时子文档可读取）
                        if (sup == (int)swComponentSuppressionState_e.swComponentLightweight
                            || sup == (int)swComponentSuppressionState_e.swComponentFullyResolved)
                        {
                            ModelDoc2? childDoc = childComp.GetModelDoc2() as ModelDoc2;
                            if (childDoc != null && childDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                            {
                                restoredCount = RestoreLightweightComponentsRecursive((AssemblyDoc)childDoc, restoredCount);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"RestoreLightweightComponentsRecursive: 组件 {childComp.Name2} 还原失败: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RestoreLightweightComponentsRecursive: {ex.Message}");
            }

            return restoredCount;
        }

        private static readonly object _bomCacheLock = new object();
        private static readonly object _topologyMatchLock = new object();
        private static readonly object _topologyResultCacheLock = new object();
        private static readonly Dictionary<string, bool> _tubeTopologyMatchCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        /// <summary>任务窗格专用采集模式结束时，由 <see cref="CollectPartRowsForTaskPaneAsync"/> 读取。</summary>
        private static List<TaskPaneBomPartRow>? _lastTaskPaneCollection;
        /// <summary>本次 BOM 遍历中检测到已有工程图 DWG 的零件名（不写 Excel 表「是否出图」列，仅供任务窗格/出图状态采集）。</summary>
        private static Dictionary<string, string>? _bomPartDrawnDuringBuild;

        private static List<BomPartExportInfo> _lastBomParts = new List<BomPartExportInfo>();
        private static bool _hasGeneratedPartList = false;
        /// <summary>最近一次写入 <see cref="_lastBomParts"/> 的装配体完整路径（任务窗格采集模式不会更新此项）。</summary>
        private static string? _lastBomAssemblyFullPath;

        /// <summary>
        /// 删「说明」等列后，在零件号后依次插入列（钣金件导出时为「规格尺寸、展开尺寸、表面积、材质、总重量、总喷涂面积、类别、总数」；方管为「规格尺寸、类别」；其它为「规格尺寸、类别、总数」）；标准模板「数量」列保留在表最右侧。列索引由 <see cref="ResolveBomColumnIndicesFromTitles"/> 按标题解析。
        /// </summary>
        private const int BomColPartName = 0;
        /// <summary>无「单套数量」列时，数量读写在标准「数量」列，删说明/项目号并插入自定义列后典型为索引 5。</summary>
        private const int BomColQty = 5;
        private const int BomColDimension = 1;
        private const int BomColCategory = 2;

        /// <summary>横向扫描 BOM 表列标题时的上限（SolidWorks 返回无效列索引时会抛异常，用 continue 跳过而非 break）。</summary>
        private const int BomTableMaxColumnScan = 64;

        /// <summary>BOM 导出 Excel 缩略图嵌入最大像素宽/高（影响行高）。</summary>
        private const int BomExcelThumbnailMaxWidthPx = 120;
        private const int BomExcelThumbnailMaxHeightPx = 72;

        /// <summary>BOM 导出 Excel 含缩略图数据行的行高上下限（磅）。</summary>
        private const float BomExcelRowMinHeightPoints = 40f;
        private const float BomExcelRowMaxHeightPoints = 72f;

        /// <summary>自建 BOM Excel：第一列零件名、第二列嵌入缩略图（0 起始列索引）。</summary>
        private const int BomExcelPartNameColumnIndex = 0;
        private const int BomExcelThumbnailColumnIndex = 1;

        /// <summary>与装配体组件映射、缩略图查找共用：去掉实例前缀与末尾「-实例号」，与 BOM 零件名列对齐。</summary>
        private static string NormalizeComponentLeafNameForBomMatch(string? componentName2)
        {
            if (string.IsNullOrEmpty(componentName2))
            {
                return string.Empty;
            }

            string componentName = componentName2;
            int slashIndex = componentName.LastIndexOf('/');
            if (slashIndex >= 0 && slashIndex < componentName.Length - 1)
            {
                componentName = componentName.Substring(slashIndex + 1);
            }

            int lastDashIndex = componentName.LastIndexOf('-');
            if (lastDashIndex > 0 && lastDashIndex < componentName.Length - 1)
            {
                string suffix = componentName.Substring(lastDashIndex + 1);
                if (int.TryParse(suffix, out _))
                {
                    componentName = componentName.Substring(0, lastDashIndex);
                }
            }

            return componentName.Trim();
        }

        private static void RegisterComponentAliasForBomMap(
            Dictionary<string, Component2> componentMap,
            string aliasName,
            Component2 component)
        {
            if (string.IsNullOrWhiteSpace(aliasName))
            {
                return;
            }

            if (!componentMap.TryGetValue(aliasName, out Component2? existing))
            {
                componentMap[aliasName] = component;
                return;
            }

            if (IsComponentPart(component, resolveLightweight: false)
                && !IsComponentPart(existing, resolveLightweight: false))
            {
                componentMap[aliasName] = component;
            }
        }

        /// <summary>装配体旁路索引：同名时不被零件覆盖（整机识别用）。</summary>
        private static void RegisterAssemblyNameForBomMap(
            Dictionary<string, Component2> assemblyByName,
            string aliasName,
            Component2 component)
        {
            if (assemblyByName == null
                || string.IsNullOrWhiteSpace(aliasName)
                || component == null
                || !IsComponentSubAssembly(component, resolveLightweight: false))
            {
                return;
            }

            if (!assemblyByName.ContainsKey(aliasName))
            {
                assemblyByName[aliasName] = component;
            }
        }

        /// <summary>
        /// 层级 BOM 行解析组件：有子级/标注为装配体行时优先取同名装配体，避免被同名零件盖住导致整机无法识别。
        /// </summary>
        private static bool TryResolveComponentForHierarchicalBomRow(
            string bomPartName,
            bool preferAssembly,
            Dictionary<string, Component2> componentMap,
            Dictionary<string, Component2>? assemblyByName,
            out Component2? component)
        {
            component = null;
            if (string.IsNullOrWhiteSpace(bomPartName))
            {
                return false;
            }

            if (preferAssembly && assemblyByName != null && assemblyByName.Count > 0)
            {
                if (assemblyByName.TryGetValue(bomPartName, out component) && component != null)
                {
                    return true;
                }

                string strippedBrackets = Regex.Replace(bomPartName, @"\[[^\]]*\]", string.Empty).Trim();
                if (!string.Equals(strippedBrackets, bomPartName, StringComparison.OrdinalIgnoreCase)
                    && assemblyByName.TryGetValue(strippedBrackets, out component)
                    && component != null)
                {
                    return true;
                }
            }

            return TryFindComponentForBomPartName(bomPartName, componentMap, out component);
        }

        /// <summary>
        /// BOM 零件名 ↔ 装配组件：精确名、引用配置名、去 [...]、磁盘文件名、唯一 -后缀（如 HL035）回退。
        /// </summary>
        private static bool TryFindComponentForBomPartName(
            string bomPartName,
            Dictionary<string, Component2> componentMap,
            out Component2? component)
        {
            component = null;
            if (string.IsNullOrWhiteSpace(bomPartName) || componentMap == null || componentMap.Count == 0)
            {
                return false;
            }

            if (componentMap.TryGetValue(bomPartName, out component))
            {
                return true;
            }

            string strippedBrackets = Regex.Replace(bomPartName, @"\[[^\]]*\]", string.Empty).Trim();
            if (!string.Equals(strippedBrackets, bomPartName, StringComparison.OrdinalIgnoreCase)
                && componentMap.TryGetValue(strippedBrackets, out component))
            {
                Console.WriteLine($"BOM 组件匹配: '{bomPartName}' → '{strippedBrackets}'（去方括号）");
                return true;
            }

            // 镜像行：去「镜向/镜像」前缀或「^上下文」后按基名匹配（镜像实例名 ≠ 原始件名时也能解析到原始组件）
            string mirrorStripped = StripMirrorDecorationFromName(bomPartName);
            if (!string.IsNullOrEmpty(mirrorStripped)
                && !string.Equals(mirrorStripped, bomPartName, StringComparison.OrdinalIgnoreCase)
                && componentMap.TryGetValue(mirrorStripped, out component))
            {
                Console.WriteLine($"BOM 组件匹配: '{bomPartName}' → '{mirrorStripped}'（镜像行基名）");
                return true;
            }

            // 双向去装饰匹配：组件键（Name2 常为「基名^镜向上下文」）也去掉装饰后与行基名比对。
            // 相当于「查镜像的参考零件」：行名是「镜向<基名>」、键是「<基名>^镜向1」时，二者去装饰后唯一对应。
            string strippedInput = StripMirrorDecorationFromName(bomPartName);
            if (!string.IsNullOrEmpty(strippedInput)
                && !string.Equals(strippedInput, bomPartName, StringComparison.OrdinalIgnoreCase))
            {
                Component2? decoratedUnique = null;
                string decoratedMatchedKey = string.Empty;
                int decoratedCount = 0;
                foreach (KeyValuePair<string, Component2> kv in componentMap)
                {
                    if (kv.Value == null)
                    {
                        continue;
                    }

                    // 只匹配带镜像装饰的键（该行本身是镜像行，避免误配到同名原始件）
                    if (!IsMirrorBomRowName(kv.Key))
                    {
                        continue;
                    }

                    string keyStripped = StripMirrorDecorationFromName(kv.Key);
                    if (!string.Equals(keyStripped, strippedInput, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    decoratedUnique = kv.Value;
                    decoratedMatchedKey = kv.Key;
                    decoratedCount++;
                    if (decoratedCount > 1)
                    {
                        break;
                    }
                }

                if (decoratedCount == 1 && decoratedUnique != null)
                {
                    component = decoratedUnique;
                    Console.WriteLine($"BOM 组件匹配: '{bomPartName}' → '{decoratedMatchedKey}'（镜像键去装饰唯一匹配）");
                    return true;
                }
            }

            if (!TryExtractBomCatalogSuffix(bomPartName, out string catalogSuffix))
            {
                return false;
            }

            Component2? unique = null;
            int matchCount = 0;
            string matchedName = "";
            foreach (KeyValuePair<string, Component2> kv in componentMap)
            {
                if (kv.Value == null)
                {
                    continue;
                }

                string compName = kv.Key;
                if (!compName.EndsWith("-" + catalogSuffix, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(compName, catalogSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                unique = kv.Value;
                matchedName = compName;
                matchCount++;
                if (matchCount > 1)
                {
                    break;
                }
            }

            if (matchCount == 1 && unique != null)
            {
                component = unique;
                Console.WriteLine($"BOM 组件匹配: '{bomPartName}' → '{matchedName}'（后缀 {catalogSuffix}）");
                return true;
            }

            return false;
        }

        private static bool TryExtractBomCatalogSuffix(string bomPartName, out string suffix)
        {
            suffix = string.Empty;
            int idx = bomPartName.LastIndexOf('-');
            if (idx <= 0 || idx >= bomPartName.Length - 1)
            {
                return false;
            }

            suffix = bomPartName.Substring(idx + 1).Trim();
            if (string.IsNullOrEmpty(suffix) || int.TryParse(suffix, out _))
            {
                return false;
            }

            return true;
        }

        private static string ResolveCanonicalBomPartDisplayName(
            string bomPartName,
            Component2 component,
            string partPath)
        {
            string canonical = NormalizeComponentLeafNameForBomMatch(component.Name2);
            if (string.IsNullOrWhiteSpace(canonical) && !string.IsNullOrWhiteSpace(partPath))
            {
                canonical = Path.GetFileNameWithoutExtension(partPath);
            }

            if (string.IsNullOrWhiteSpace(canonical))
            {
                return bomPartName;
            }

            return canonical;
        }

        private static string MakeBomPartExportRowKey(string? partPath, string? bomPartName)
        {
            string p = partPath?.Trim() ?? "";
            string n = bomPartName?.Trim() ?? "";
            if (string.IsNullOrEmpty(p))
            {
                return n;
            }

            if (string.IsNullOrEmpty(n))
            {
                return p;
            }

            return p + '\u241F' + n;
        }

        private static string SanitizeThumbnailBaseFileName(string? bomPartName, string? fallbackFromPath)
        {
            string raw = bomPartName?.Trim() ?? "";
            if (string.IsNullOrEmpty(raw))
            {
                raw = string.IsNullOrEmpty(fallbackFromPath)
                    ? "part"
                    : Path.GetFileNameWithoutExtension(fallbackFromPath);
            }

            try
            {
                // NFKC：全角数字/字母（如 零件４）与半角（零件4）统一，避免 PNG 文件名与 BOM 单元格字符串不一致。
                raw = raw.Normalize(NormalizationForm.FormKC);
            }
            catch
            {
                // 忽略异常编码
            }

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                raw = raw.Replace(c, '_');
            }

            raw = raw.Trim();
            return string.IsNullOrEmpty(raw) ? "part" : raw;
        }

        /// <summary>缩略图文件名与 BOM 单元格比对用：去公式前缀、NFKC（含全角数字→半角）、去掉模型扩展名，避免中文名及「零件４」与「零件4」不对齐。</summary>
        private static string NormalizeThumbnailLookupKey(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "";
            }

            string s = raw.Trim().Replace("=", "");
            try
            {
                s = s.Normalize(NormalizationForm.FormKC);
            }
            catch
            {
                // ignore
            }

            s = StripSolidWorksDocumentExtensionForCompare(s);
            try
            {
                s = s.Normalize(NormalizationForm.FormKC);
            }
            catch
            {
                // ignore
            }

            return s.Trim();
        }

        private static string StripSolidWorksDocumentExtensionForCompare(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "";
            }

            string n = name.Trim();
            string[] exts =
            {
                ".sldprt", ".sldasm", ".SLDPRT", ".SLDASM",
                ".prt", ".PRT", ".asm", ".ASM",
            };

            foreach (string ext in exts)
            {
                if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    return n.Substring(0, n.Length - ext.Length).TrimEnd();
                }
            }

            return n;
        }

        /// <summary>BOM 数据列索引（按 <see cref="GetColumnTitle2"/> 解析）；与删「说明」后插入列逻辑无关的模板可在前面增加「文档预览」「项目号」等列。</summary>
        private readonly struct BomColumnIndices
        {
            public readonly int PartName;
            /// <summary>数量读写的列（标准「数量」列，与插入的「规格尺寸」等并列时由标题解析）。</summary>
            public readonly int Qty;
            /// <summary>第二处「数量」列（极少见）；无「单套数量」时一般为 -1。</summary>
            public readonly int QtyFallbackRead;
            public readonly int Dimension;
            public readonly int Category;
            public readonly int Drawn;
            /// <summary>表内存在「是否出图」/「工程图」列（旧表或手工模板）；新生成的 BOM 不再插入该列。</summary>
            public readonly bool HasDrawnColumn;
            /// <summary>解析到「规格尺寸」列标题时为 true；未找到则不写入尺寸以免写到错误列。</summary>
            public readonly bool HasDimensionColumn;
            /// <summary>「展开尺寸」列（仅钣金 BOM 插入）；未插入或未解析到标题时为 -1。</summary>
            public readonly int UnfoldedDimension;
            public readonly bool HasUnfoldedDimensionColumn;
            /// <summary>「表面积」列（仅钣金 BOM 插入）；未插入或未解析到标题时为 -1。</summary>
            public readonly int SurfaceArea;
            public readonly bool HasSurfaceAreaColumn;
            /// <summary>「材质」列（仅钣金 BOM 插入）；未插入或未解析到标题时为 -1。</summary>
            public readonly int Material;
            public readonly bool HasMaterialColumn;
            /// <summary>「总重量」列（仅钣金 BOM 插入，数量×板厚×表面积×钢密度）；未插入或未解析到标题时为 -1。</summary>
            public readonly int TotalWeight;
            public readonly bool HasTotalWeightColumn;
            /// <summary>「总喷涂面积」列（仅钣金 BOM 插入，数量×表面积÷10⁶×2 双面，单位 m²）；未插入或未解析到标题时为 -1。</summary>
            public readonly int TotalSprayArea;
            public readonly bool HasTotalSprayAreaColumn;

            public BomColumnIndices(
                int partName,
                int qty,
                int qtyFallbackRead,
                int dimension,
                int unfoldedDimension,
                int category,
                int drawn,
                bool hasDrawnColumn,
                bool hasDimensionColumn,
                bool hasUnfoldedDimensionColumn,
                int surfaceArea,
                bool hasSurfaceAreaColumn,
                int material,
                bool hasMaterialColumn,
                int weight,
                bool hasWeightColumn,
                int totalSprayArea,
                bool hasTotalSprayAreaColumn)
            {
                PartName = partName;
                Qty = qty;
                QtyFallbackRead = qtyFallbackRead;
                Dimension = dimension;
                UnfoldedDimension = unfoldedDimension;
                Category = category;
                Drawn = drawn;
                HasDrawnColumn = hasDrawnColumn;
                HasDimensionColumn = hasDimensionColumn;
                HasUnfoldedDimensionColumn = hasUnfoldedDimensionColumn;
                SurfaceArea = surfaceArea;
                HasSurfaceAreaColumn = hasSurfaceAreaColumn;
                Material = material;
                HasMaterialColumn = hasMaterialColumn;
                TotalWeight = weight;
                HasTotalWeightColumn = hasWeightColumn;
                TotalSprayArea = totalSprayArea;
                HasTotalSprayAreaColumn = hasTotalSprayAreaColumn;
            }
        }

        private static bool IsBomDrawnStatusColumnTitle(string n)
        {
            return string.Equals(n, "是否出图", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "工程图", StringComparison.OrdinalIgnoreCase);
        }

        private static void MarkBomPartDrawnDuringBuild(string? partDisplayName)
        {
            if (string.IsNullOrWhiteSpace(partDisplayName))
            {
                return;
            }

            if (_bomPartDrawnDuringBuild == null)
            {
                _bomPartDrawnDuringBuild = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            _bomPartDrawnDuringBuild[partDisplayName.Trim()] = "已出图";
        }

        private static bool IsBomPartNameColumnTitle(string n)
        {
            return string.Equals(n, "零件号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NUMBER", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NO", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "PART NO.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "零件名称", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "名称", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "NAME", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>按标题未认出零件名列时：跳过数量类与插件固定列，取第一个疑似零件名称列（隐藏列后勿默认用索引 0）。</summary>
        private static int GuessBomPartNameColumnIndexFromTitles(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (string.IsNullOrEmpty(n))
                    {
                        continue;
                    }

                    if (IsBomTotalQtyColumnTitle(n) || IsBomQtyPerSetColumnTitle(n))
                    {
                        continue;
                    }

                    if (string.Equals(n, "规格尺寸", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "展开尺寸", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "表面积", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "材质", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "材料", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "总重量", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "重量", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "总喷涂面积", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(n, "类别", StringComparison.OrdinalIgnoreCase)
                        || IsBomDrawnStatusColumnTitle(n)
                        || string.Equals(n, "总数", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return c;
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>「单套数量」——常与装配/BOM 规则联动，部分模板由「数量」派生。</summary>
        private static bool IsBomQtyPerSetColumnTitle(string n)
        {
            return string.Equals(n, "单套数量", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>标准模板「数量」列标题（不含「总数」）。未插入「单套数量」时即数量主列。</summary>
        private static bool IsBomTotalQtyColumnTitle(string n)
        {
            if (string.Equals(n, "总数", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.Equals(n, "数量", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "QUANTITY", StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, "QTY", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 数量主列索引：若存在「单套数量」列则优先；否则使用标准「数量」列。
        /// </summary>
        private static int ResolveQtyPrimaryColumnIndex(int colQtyPerSet, int colQuantity)
        {
            if (colQtyPerSet >= 0)
            {
                return colQtyPerSet;
            }

            if (colQuantity >= 0)
            {
                return colQuantity;
            }

            return BomColQty;
        }

        /// <summary>根据列标题解析零件名、数量、规格尺寸、类别等列索引；解析不到的项沿用删列后的默认索引。</summary>
        private static BomColumnIndices ResolveBomColumnIndicesFromTitles(TableAnnotation table)
        {
            int part = BomColPartName;
            int qty = BomColQty;
            int dim = BomColDimension;
            int cat = BomColCategory;
            int drawn = -1;

            int foundPart = -1;
            int foundQtyPerSet = -1;
            int foundQuantity = -1;
            int foundDim = -1;
            int foundUnfoldedDim = -1;
            int foundCat = -1;
            int foundDrawn = -1;
            int foundSurfaceArea = -1;
            int foundMaterial = -1;
            int foundTotalWeight = -1;
            int foundTotalSprayArea = -1;

            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (string.IsNullOrEmpty(n))
                    {
                        continue;
                    }

                    if (foundPart < 0 && IsBomPartNameColumnTitle(n))
                    {
                        foundPart = c;
                    }

                    if (foundQtyPerSet < 0 && IsBomQtyPerSetColumnTitle(n))
                    {
                        foundQtyPerSet = c;
                    }

                    if (foundQuantity < 0 && IsBomTotalQtyColumnTitle(n))
                    {
                        foundQuantity = c;
                    }

                    if (foundDim < 0 && string.Equals(n, "规格尺寸", StringComparison.OrdinalIgnoreCase))
                    {
                        foundDim = c;
                    }

                    if (foundUnfoldedDim < 0 && string.Equals(n, "展开尺寸", StringComparison.OrdinalIgnoreCase))
                    {
                        foundUnfoldedDim = c;
                    }

                    if (foundCat < 0 && string.Equals(n, "类别", StringComparison.OrdinalIgnoreCase))
                    {
                        foundCat = c;
                    }

                    if (foundDrawn < 0 && IsBomDrawnStatusColumnTitle(n))
                    {
                        foundDrawn = c;
                    }

                    if (foundSurfaceArea < 0 && string.Equals(n, "表面积", StringComparison.OrdinalIgnoreCase))
                    {
                        foundSurfaceArea = c;
                    }

                    if (foundMaterial < 0
                        && (string.Equals(n, "材质", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(n, "材料", StringComparison.OrdinalIgnoreCase)))
                    {
                        foundMaterial = c;
                    }

                    if (foundTotalWeight < 0
                        && (string.Equals(n, "总重量", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(n, "重量", StringComparison.OrdinalIgnoreCase)))
                    {
                        foundTotalWeight = c;
                    }

                    if (foundTotalSprayArea < 0 && string.Equals(n, "总喷涂面积", StringComparison.OrdinalIgnoreCase))
                    {
                        foundTotalSprayArea = c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            if (foundPart >= 0)
            {
                part = foundPart;
            }
            else
            {
                int guessed = GuessBomPartNameColumnIndexFromTitles(table);
                if (guessed >= 0)
                {
                    part = guessed;
                }
            }

            // 列错乱时「模板数量」可能与零件名列索引冲突，禁止把同一列既当零件名又当数量回退。
            if (foundQuantity >= 0 && foundQuantity == part)
            {
                foundQuantity = -1;
            }

            if (foundQtyPerSet >= 0 || foundQuantity >= 0)
            {
                qty = ResolveQtyPrimaryColumnIndex(foundQtyPerSet, foundQuantity);
            }

            int qtyFallbackRead = -1;
            if (foundQuantity >= 0 && foundQuantity != qty && foundQuantity != part)
            {
                qtyFallbackRead = foundQuantity;
            }

            bool hasDim = foundDim >= 0;
            if (hasDim)
            {
                dim = foundDim;
            }

            int unfoldedDim = -1;
            bool hasUnfoldedDim = foundUnfoldedDim >= 0;
            if (hasUnfoldedDim)
            {
                unfoldedDim = foundUnfoldedDim;
            }

            if (foundCat >= 0)
            {
                cat = foundCat;
            }

            bool hasDrawnCol = foundDrawn >= 0;
            if (hasDrawnCol)
            {
                drawn = foundDrawn;
            }

            int surfaceAreaCol = foundSurfaceArea >= 0 ? foundSurfaceArea : -1;
            bool hasSurfaceAreaCol = foundSurfaceArea >= 0;

            int materialCol = foundMaterial >= 0 ? foundMaterial : -1;
            bool hasMaterialCol = foundMaterial >= 0;

            int totalWeightCol = foundTotalWeight >= 0 ? foundTotalWeight : -1;
            bool hasTotalWeightCol = foundTotalWeight >= 0;

            int totalSprayAreaCol = foundTotalSprayArea >= 0 ? foundTotalSprayArea : -1;
            bool hasTotalSprayAreaCol = foundTotalSprayArea >= 0;

            Console.WriteLine($"BOM 列索引（0 起始，按列标题解析）: 零件号={part}, 数量列={qty}{(qtyFallbackRead >= 0 ? $", 数量读数回退列={qtyFallbackRead}" : "")}, 规格尺寸={(hasDim ? dim.ToString() : "未找到")}, 展开尺寸={(hasUnfoldedDim ? unfoldedDim.ToString() : "未找到")}, 表面积={(hasSurfaceAreaCol ? surfaceAreaCol.ToString() : "未找到")}, 材质={(hasMaterialCol ? materialCol.ToString() : "未找到")}, 总重量={(hasTotalWeightCol ? totalWeightCol.ToString() : "未找到")}, 总喷涂面积={(hasTotalSprayAreaCol ? totalSprayAreaCol.ToString() : "未找到")}, 类别={cat}{(hasDrawnCol ? $", 出图状态列={drawn}" : "")}");
            return new BomColumnIndices(part, qty, qtyFallbackRead, dim, unfoldedDim, cat, drawn, hasDrawnCol, hasDim, hasUnfoldedDim, surfaceAreaCol, hasSurfaceAreaCol, materialCol, hasMaterialCol, totalWeightCol, hasTotalWeightCol, totalSprayAreaCol, hasTotalSprayAreaCol);
        }

        public static bool HasGeneratedPartList()
        {
            lock (_bomCacheLock)
            {
                return _hasGeneratedPartList;
            }
        }

        /// <summary>
        /// 全局 BOM 零件缓存是否存在且对应指定的装配体文档（用于 asm2do / 批量命令，避免沿用上一次的装配体清单）。
        /// </summary>
        public static bool HasBomPartListForAssembly(ModelDoc2? swModel)
        {
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            string path = swModel.GetPathName();
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            lock (_bomCacheLock)
            {
                if (!_hasGeneratedPartList || string.IsNullOrWhiteSpace(_lastBomAssemblyFullPath))
                {
                    return false;
                }

                return string.Equals(_lastBomAssemblyFullPath, path.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        public static List<BomPartExportInfo> GetLastBomParts()
        {
            lock (_bomCacheLock)
            {
                return new List<BomPartExportInfo>(_lastBomParts);
            }
        }

        /// <summary>零件路径 → BOM 总数量（同路径多行时累加），供管件 STEP 按数量复制。</summary>
        public static Dictionary<string, int> BuildPartPathQuantityMap()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (BomPartExportInfo part in GetLastBomParts())
            {
                if (part == null || string.IsNullOrWhiteSpace(part.PartPath))
                {
                    continue;
                }

                string path = NormalizePartPathKey(part.PartPath);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                int qty = part.Quantity > 0 ? part.Quantity : 1;
                if (result.TryGetValue(path, out int existing))
                {
                    result[path] = existing + qty;
                }
                else
                {
                    result[path] = qty;
                }
            }

            return result;
        }

        private static void SetLastBomParts(List<BomPartExportInfo> parts, string assemblyFullPath)
        {
            lock (_bomCacheLock)
            {
                _lastBomParts = parts ?? new List<BomPartExportInfo>();
                _hasGeneratedPartList = true;
                _lastBomAssemblyFullPath = string.IsNullOrWhiteSpace(assemblyFullPath)
                    ? null
                    : assemblyFullPath.Trim();
            }
        }

        public static void ResetPartListCache()
        {
            lock (_bomCacheLock)
            {
                _lastBomParts = new List<BomPartExportInfo>();
                _hasGeneratedPartList = false;
                _lastBomAssemblyFullPath = null;
            }
        }

        /// <summary>
        /// 宿主已建立 WinForms 消息循环时泵送消息，减轻 STA 长时间不处理队列导致的 ContextSwitchDeadlock (MDA) 与 COM 封送超时。
        /// </summary>
        private static void PumpStaMessagesIfHosted()
        {
            try
            {
                if (Application.MessageLoop)
                {
                    Application.DoEvents();
                }
            }
            catch
            {
                // 忽略：非 GUI 宿主或 MessageLoop 不可用
            }
        }

        /// <summary>
        /// <see cref="ModelDocExtension.InsertBomTable3"/> 在预选了组件时会按该子装配体建 BOM。
        /// 刷新模型 / 导出 BOM 前必须清选，否则会「跳进」选中的子装配体结果。
        /// </summary>
        private static void ClearSelectionBeforeBomInsert(ModelDoc2? swModel)
        {
            if (swModel == null)
            {
                return;
            }

            try
            {
                swModel.ClearSelection2(true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ClearSelectionBeforeBomInsert: {ex.Message}");
            }
        }
        
        /// <summary>
        /// 运行BOM导出
        /// </summary>
        /// <param name="swApp">SolidWorks应用</param>
        /// <param name="swModel">模型文档</param>
        /// <param name="pardoc">导出类型：钣金件下料/钣金件工程图/钣金重量喷漆面积BOM/钣金件(同下料)/管件/装配体/装配体层级表/零件</param>
        /// <param name="exportExcel">是否导出并打开Excel（默认true）</param>
        /// <param name="embedThumbnailsInExcel">
        /// 为 <c>true</c> 时写 Excel 时直接从 <see cref="PartDrawingDimensionDatabase"/> 嵌入缩略图（库中无图则尝试已有 PNG 缓存；不 SaveBMP、不写库）。重新生成仅由 new_drw 出图时写入库。
        /// 为 <c>false</c> 时不插图，仅导出表格。
        /// </param>
        /// <param name="materialPrepZeroOnly">为 true 时仅保留手动备料数量为 0 的零件；未建记录按 0 处理。</param>
        /// <param name="selectedPartNames">自选下料时限定导出的 BOM 零件名；null 表示不限制。</param>
        static public async Task<int> run(
            SldWorks swApp,
            ModelDoc2 swModel,
            string pardoc,
            bool exportExcel = true,
            bool taskPaneCollectionMode = false,
            bool writePartCustomPropertiesInTaskPaneMode = false,
            bool embedThumbnailsInExcel = true,
            Action? shouldCancel = null,
            Action<List<TaskPaneBomPartRow>>? onRawBomRows = null,
            bool materialPrepZeroOnly = false,
            IReadOnlyCollection<string>? selectedPartNames = null)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                swApp.CommandInProgress = true;
                if (!taskPaneCollectionMode)
                {
                    ResetPartListCache();
                }
                var bomPartsForExport = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
                /// <summary>钣金 BOM：SW 表仍一行/零件，写 Excel 时按实体拆多行（键为 SW BOM 行号，1 起始）。</summary>
                var sheetMetalExcelRowExpansions = new Dictionary<int, IReadOnlyList<SheetMetalBomEntityRow>>();
                string exportType = string.IsNullOrWhiteSpace(pardoc) ? "零件" : pardoc.Trim();
                bool isAssemblyMode = string.Equals(exportType, "装配体", StringComparison.OrdinalIgnoreCase);
                bool isHierarchicalAssemblyBom = string.Equals(exportType, "装配体层级表", StringComparison.OrdinalIgnoreCase);
                bool isPaintMaterialPrepBom = string.Equals(exportType, "喷漆备料BOM", StringComparison.OrdinalIgnoreCase);
                bool isPaintMaterialPrepZeroBom = string.Equals(exportType, "喷漆备料为0BOM", StringComparison.OrdinalIgnoreCase);
                bool isPaintUnitPartBom = string.Equals(exportType, "喷漆单位零件BOM", StringComparison.OrdinalIgnoreCase);
                bool isMaterialPrepPartBom = string.Equals(exportType, "备料零件BOM", StringComparison.OrdinalIgnoreCase);
                bool isMaterialPrepPartZeroBom = string.Equals(exportType, "备料为0零件BOM", StringComparison.OrdinalIgnoreCase);

                Console.WriteLine($"=== 开始BOM导出（{exportType}）===");
                // 确保是装配体
                if (swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    string msg = "错误：当前文档不是装配体。";
                    Console.WriteLine(msg);
                    if (isHierarchicalAssemblyBom || isPaintMaterialPrepBom || isPaintMaterialPrepZeroBom || isPaintUnitPartBom || isMaterialPrepPartBom || isMaterialPrepPartZeroBom)
                    {
                        swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                    }

                    return -1;
                }
                string fullPath = swModel.GetPathName();

                if (string.IsNullOrEmpty(fullPath))
                {
                    string msg = "错误：文档尚未保存，请先保存文件。";
                    Console.WriteLine(msg);
                    if (isHierarchicalAssemblyBom || isPaintMaterialPrepBom || isPaintMaterialPrepZeroBom || isPaintUnitPartBom || isMaterialPrepPartBom || isMaterialPrepPartZeroBom)
                    {
                        swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                    }

                    return -1;
                }

                string assemblyDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty;

                bool filterSheetMetalQuote = string.Equals(exportType, "钣金件报价", StringComparison.OrdinalIgnoreCase);
                bool filterSheetMetalBlanking = string.Equals(exportType, "钣金件下料", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(exportType, "钣金件", StringComparison.OrdinalIgnoreCase);
                bool filterSheetMetalDrawing = string.Equals(exportType, "钣金件工程图", StringComparison.OrdinalIgnoreCase);
                /// <summary>钣金重量喷漆面积 BOM：与工程图 BOM 同源（一行/零件），Excel 底部追加「喷漆面积/总重量」合计行。</summary>
                bool filterSheetMetalWeightPaint = string.Equals(exportType, "钣金重量喷漆面积BOM", StringComparison.OrdinalIgnoreCase);
                // 报价 BOM 与下料同源（钣金筛选 + 按实体拆行），仅 Excel 版式不同
                bool filterSheetMetal = filterSheetMetalBlanking || filterSheetMetalDrawing || filterSheetMetalWeightPaint || filterSheetMetalQuote;
                /// <summary>下料/报价 BOM 按实体拆行；工程图 BOM 一行/零件。</summary>
                bool sheetMetalSplitByEntity = filterSheetMetalBlanking || filterSheetMetalQuote;
                bool filterTube = string.Equals(exportType, "管件", StringComparison.OrdinalIgnoreCase);
                bool filterMachining = string.Equals(exportType, "机加件", StringComparison.OrdinalIgnoreCase);
                bool filterPurchased = string.Equals(exportType, "外购件", StringComparison.OrdinalIgnoreCase);
                bool filterPart = string.Equals(exportType, "零件", StringComparison.OrdinalIgnoreCase);
                IReadOnlyDictionary<string, int> materialPrepQuantities = materialPrepZeroOnly
                    ? LoadManualMaterialPrepQuantities()
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                HashSet<string>? selectedPartNameSet = selectedPartNames == null
                    ? null
                    : selectedPartNames
                        .Select(NormalizeMaterialPrepPartName)
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (selectedPartNameSet != null && selectedPartNameSet.Count == 0)
                {
                    Console.WriteLine("错误：自选下料没有选择任何零件。");
                    return -1;
                }
                bool isValidType = isAssemblyMode || isHierarchicalAssemblyBom || isPaintMaterialPrepBom || isPaintMaterialPrepZeroBom || isPaintUnitPartBom || isMaterialPrepPartBom || isMaterialPrepPartZeroBom
                    || filterSheetMetal || filterTube || filterMachining || filterPurchased || filterPart;
                if (!isValidType)
                {
                    Console.WriteLine($"错误：不支持的导出类型 '{exportType}'，仅支持：钣金件下料/钣金件工程图/钣金重量喷漆面积BOM/钣金件报价/钣金件/管件/机加件/外购件/装配体/装配体层级表/喷漆备料BOM/喷漆单位零件BOM/备料零件BOM/零件");
                    return -1;
                }

                // 导出任何 BOM 前先监测装配树轻量化状态：存在轻化组件（零件/子装配体）时先还原为完全解析，
                // 否则轻化零件的 GetModelDoc2/自定义属性读取常为 null，BOM 表会缺行。
                RestoreLightweightComponentsBeforeBomExport(swModel);

                // 装配体层级表：读取 SolidWorks 缩进 BOM 表筛选喷漆件；不递归装配树。
                if (isHierarchicalAssemblyBom || isPaintMaterialPrepBom || isPaintMaterialPrepZeroBom)
                {
                    return RunHierarchicalAssemblyBomDirectExcel(
                        swApp,
                        swModel,
                        fullPath,
                        assemblyDirectory,
                        exportExcel,
                        embedThumbnailsInExcel,
                        taskPaneCollectionMode,
                        stopwatch,
                        includeMaterialPrepQuantity: true,
                        materialPrepZeroOnly: isPaintMaterialPrepZeroBom);
                }

                // 喷漆单位零件 BOM：全部零件纳入；喷漆装配体不展开子件；区分喷漆/非喷漆与钣金/方管/机加。
                if (isPaintUnitPartBom || isMaterialPrepPartBom || isMaterialPrepPartZeroBom)
                {
                    return RunPaintUnitPartBomDirectExcel(
                        swApp,
                        swModel,
                        fullPath,
                        assemblyDirectory,
                        exportExcel,
                        embedThumbnailsInExcel,
                        taskPaneCollectionMode,
                        stopwatch,
                        includeMaterialPrepQuantity: isMaterialPrepPartBom || isMaterialPrepPartZeroBom,
                        materialPrepZeroOnly: isMaterialPrepPartZeroBom,
                        selectedPartNames: selectedPartNames);
                }

                // 钣金/方管 BOM 产出目录分别为模型目录下「钣金」「方管」；装配体/零件 BOM 的 DWG 预扫根与 drw2dwg 一致用「钣金」（不再拼接装配文件夹名前缀）
                string outputRootName;
                if (filterSheetMetal)
                {
                    outputRootName = "钣金";
                }
                else if (filterTube)
                {
                    outputRootName = "方管";
                }
                else if (filterMachining)
                {
                    outputRootName = "机加";
                }
                else if (filterPurchased)
                {
                    outputRootName = "外购";
                }
                else
                {
                    outputRootName = "钣金";
                }

                var drawingSearchRoots = new List<string>();
                string currentDrawingRoot = Path.Combine(assemblyDirectory, outputRootName);
                drawingSearchRoots.Add(currentDrawingRoot);
                // 任务窗格/全零件出图状态：机加工程图 DWG 可能在「钣金\CNC」，也可能落在「机加」目录
                if (filterPart)
                {
                    string machiningRoot = Path.Combine(assemblyDirectory, "机加");
                    if (!drawingSearchRoots.Contains(machiningRoot, StringComparer.OrdinalIgnoreCase))
                    {
                        drawingSearchRoots.Add(machiningRoot);
                    }
                }

                ModelDocExtension swModelDocExt = (ModelDocExtension)swModel.Extension;
                BomTableAnnotation swBOMAnnotation;
                TableAnnotation swTableAnnotation;
                string tableTemplate;
                int bomType;

                string? resolvedTemplate = ResolveBomTableTemplatePath();
                if (string.IsNullOrEmpty(resolvedTemplate))
                {
                    Console.WriteLine("错误：未找到 bom-standard.sldbomtbt 模板文件。");
                    return -1;
                }

                tableTemplate = resolvedTemplate;
                string Configuration = swApp.GetActiveConfigurationName(swModel.GetPathName());
                List<string> suspectedUnconvertedSheetMetalParts = new List<string>();
                /// <summary>方管/零件 BOM：已按规格尺寸校正零件名的说明（旧名→新名）。</summary>
                List<string> tubeNameDimFixedParts = new List<string>();
                /// <summary>已对磁盘路径执行过 RenameDocument 的零件（同路径只改一次）。</summary>
                HashSet<string> tubeNameDimRenamedPartPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                /// <summary>零件 BOM：名称/规格最大数超差候选（写表前弹窗勾选后再改）。</summary>
                List<NameDimMaxMismatchCandidate> partNameDimMismatchCandidates = new List<NameDimMaxMismatchCandidate>();
                int materialPropWriteCount = 0;
                int quantityPropWriteCount = 0;
                int assemblyPropWriteCount = 0;

                var perfInsertSw = Stopwatch.StartNew();
                var perfBuildIndexSw = new Stopwatch();
                var perfDwgScanSw = new Stopwatch();
                var perfMainLoopSw = new Stopwatch();
                var perfCategorySw = new Stopwatch();
                var perfCustomPropSw = new Stopwatch();
                var perfDeleteRowsSw = new Stopwatch();
                var perfExtractRowsSw = new Stopwatch();
                long perfInsertMs = 0;
                long perfBuildIndexMs = 0;
                long perfDwgScanMs = 0;
                long perfMainLoopMs = 0;
                long perfCategoryMs = 0;
                long perfCustomPropMs = 0;
                long perfDeleteRowsMs = 0;
                long perfExtractRowsMs = 0;

                // 根据导出类型选择 BOM 类型
                bool DetailedCutList=false;
                if (isAssemblyMode)
                {
                    bomType = (int)swBomType_e.swBomType_Indented;  // 顶层装配体 BOM（包含子装配体）
                }
                else
                {
                    bomType = (int)swBomType_e.swBomType_PartsOnly;  // 仅零件式 BOM
                }

                // 预选子装配体时 InsertBomTable3 会对该子装配体建表，刷新模型会「跳进」子装配体
                ClearSelectionBeforeBomInsert(swModel);
                swBOMAnnotation = (BomTableAnnotation)swModelDocExt.InsertBomTable3(
                    tableTemplate, 
                    1260, 
                    556, 
                    bomType, 
                    Configuration, 
                    true, 
                    (int)swNumberingType_e.swNumberingType_Detailed, 
                    DetailedCutList
                );
                perfInsertSw.Stop();
                perfInsertMs = perfInsertSw.ElapsedMilliseconds;

                if (swBOMAnnotation == null)
                {
                    Console.WriteLine("错误：无法插入 BOM 表。");
                    return -1;
                }

                PumpStaMessagesIfHosted();

                // 获取 BOM 表注释信息
                swTableAnnotation = (TableAnnotation)swBOMAnnotation;
                var swBOMAnnotation2 = swBOMAnnotation;
                TryDeleteBomDescriptionColumn(swTableAnnotation, swModel);

                TryDeleteBomItemNumberColumn(swTableAnnotation, swModel);

                // 在零件号列后依次插入自定义列；不再插入「单套数量」，数量直接使用 SolidWorks 模板自带的「数量」列（位于最右侧）。
                const int afterPart = 1;
                swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart, "规格尺寸", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                if (filterSheetMetal)
                {
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 1, "展开尺寸", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 2, "表面积", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 3, "材质", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 4, "总重量", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 5, "总喷涂面积", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 6, "类别", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 7, "总数", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                }
                else
                {
                    swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 1, "类别", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    // 方管 BOM 用「数量」即可，不插「总数」（后面接报价列）
                    if (!filterTube)
                    {
                        swTableAnnotation.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_After, afterPart + 2, "总数", (int)swInsertTableColumnWidthStyle_e.swInsertColumn_DefaultWidth);
                    }
                }

                PumpStaMessagesIfHosted();

                _bomPartDrawnDuringBuild = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                BomColumnIndices bomCols = ResolveBomColumnIndicesFromTitles(swTableAnnotation);
                var count = swTableAnnotation.RowCount;

                // 任务窗格采集：先快速把 BOM 表原始行回调给上层，让前端 plan 窗口先显示零件清单；
                // 后续再进入逐组件计算类别、维度、补全路径的慢速流程。
                if (taskPaneCollectionMode && onRawBomRows != null)
                {
                    List<TaskPaneBomPartRow> rawRows = ExtractTaskPaneRowsFromBomTable(swTableAnnotation);
                    onRawBomRows(rawRows);
                }

                // 获取零件文档 - 使用 GetComponents 方法遍历所有组件来查找
                AssemblyDoc swAssembly = (AssemblyDoc)swModel;
                Component2 targetComponent = null;
                                
                // 获取所有组件
                perfBuildIndexSw.Start();
                object[] allComponents = (object[])swAssembly.GetComponents(false);
                
                // 创建字典用于累加每个零件的数量
                Dictionary<string, int> partCountDict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                
                // 优化：预先构建组件名称到组件的映射字典，避免每次都遍历所有组件
                Console.WriteLine($"正在构建组件索引，共 {allComponents.Length} 个组件...");
                Dictionary<string, Component2> componentMap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
                int componentLoopIndex = 0;
                foreach (object compObj in allComponents)
                {
                    componentLoopIndex++;
                    if ((componentLoopIndex & 511) == 0)
                    {
                        PumpStaMessagesIfHosted();
                    }

                    Component2 component = (Component2)compObj;
                    RegisterComponentForBomMap(componentMap, component);
                }
                perfBuildIndexSw.Stop();
                perfBuildIndexMs = perfBuildIndexSw.ElapsedMilliseconds;
                Console.WriteLine($"组件索引构建完成，共 {componentMap.Count} 个唯一组件，耗时: {perfBuildIndexMs}ms");

                // 优化1: 预先扫描DWG文件，构建快速查找字典
                perfDwgScanSw.Start();
                Console.WriteLine("正在预扫描DWG文件...");
                Dictionary<string, bool> dwgFileCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (string searchRoot in drawingSearchRoots)
                {
                    if (!Directory.Exists(searchRoot))
                    {
                        continue;
                    }

                    int dwgFoundInRoot = 0;
                    foreach (string dwgFile in Directory.EnumerateFiles(searchRoot, "*.dwg", SearchOption.AllDirectories))
                    {
                        dwgFoundInRoot++;
                        if ((dwgFoundInRoot & 511) == 0)
                        {
                            PumpStaMessagesIfHosted();
                        }

                        string fileNameWithoutExt = Path.GetFileNameWithoutExtension(dwgFile);
                        // 存储原始名称和清理后的名称
                        dwgFileCache[fileNameWithoutExt] = true;
                        
                        // 也存储清理后的版本（去除空格、连字符等）
                        string cleanName = fileNameWithoutExt.Replace(" ", "").Replace("-", "").Replace("_", "");
                        dwgFileCache[cleanName] = true;
                    }
                    Console.WriteLine($"预扫描目录: {searchRoot}，新增 {dwgFoundInRoot} 个DWG文件，耗时: {perfDwgScanSw.ElapsedMilliseconds}ms");
                }
                perfDwgScanSw.Stop();
                perfDwgScanMs = perfDwgScanSw.ElapsedMilliseconds;
                Console.WriteLine($"预扫描结束，DWG索引共 {dwgFileCache.Count} 条，耗时: {perfDwgScanMs}ms");
                
                int currentRowCount = count;
                var categoryCache = new Dictionary<string, BomPartCategoryResolution>(StringComparer.OrdinalIgnoreCase);
                var deletedRowIndices = new List<int>();
                // 镜像组件解析失败弹窗去重（同一名称只提示一次）
                var warnedMirrorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // 正向遍历BOM表行
                int processedPartCount = 0;
                int asmfactor = 1;
                perfMainLoopSw.Start();
                PumpStaMessagesIfHosted();
                for (int i = 1; i <= currentRowCount; i++)
                {
                    if ((i & 7) == 0)
                    {
                        shouldCancel?.Invoke();
                        PumpStaMessagesIfHosted();
                    }

                    var cellText = swTableAnnotation.get_Text(i, bomCols.PartName);
                    if (cellText == null)
                    {
                        Console.WriteLine($"警告：第 {i} 行列索引 {bomCols.PartName}（0 起始，零件名）单元格为空，跳过。");
                        continue;
                    }
                    var partname = cellText.Trim();
                    if (IsLikelyBomHeaderTitleCell(partname))
                    {
                        continue;
                    }

                    if (selectedPartNameSet != null
                        && !selectedPartNameSet.Contains(NormalizeMaterialPrepPartName(partname)))
                    {
                        deletedRowIndices.Add(i);
                        continue;
                    }

                    swTableAnnotation.set_Text(i, bomCols.PartName, partname.Replace("=", ""));
                    Debug.WriteLine($"partname:{partname}");


                    
                    // 优化2: 使用缓存的DWG文件字典快速查找
                    bool dwgExists = false;
                    if (dwgFileCache.ContainsKey(partname))
                    {
                        dwgExists = true;
                    }
                    else
                    {
                        // 尝试清理后的名称匹配
                        string cleanPartName = partname.Replace(" ", "").Replace("-", "").Replace("_", "");
                        dwgExists = dwgFileCache.ContainsKey(cleanPartName);
                    }
                    
         
                        if (dwgExists)
                        {
                            MarkBomPartDrawnDuringBuild(partname);
                        }
                        // 数量：写入标准「数量」列（解析得到的 qty）；若另有第二数量列则回退读数
                        string itemCountText = swTableAnnotation.get_Text(i, bomCols.Qty)?.Trim() ?? "";
                        if (string.IsNullOrEmpty(itemCountText) && bomCols.QtyFallbackRead >= 0)
                        {
                            itemCountText = swTableAnnotation.get_Text(i, bomCols.QtyFallbackRead)?.Trim() ?? "";
                        }

                        int itemcount = 0;
                        if (!string.IsNullOrEmpty(itemCountText))
                        {
                            if (!int.TryParse(itemCountText, out itemcount))
                            {
                                Console.WriteLine($"警告：{partname}第 {i} 行数量列'{itemCountText}' 无法转换为整数，使用默认值 0。");
                                itemcount = 0;
                            }
                        }
                        else
                        {
                            Console.WriteLine($"警告：第 {i} 行数量列及回退列为空，使用默认值 0。");
                        }
                 
    
     
                    
                            List<string> quantityAccumulationKeys = new List<string> { partname };
                            try
                            {
                                // 优化：直接从字典中查找组件，而不是遍历所有组件
                                if (!TryFindComponentForBomPartName(partname, componentMap, out Component2? foundComponent))
                                {
                                    // 镜像行解析失败：读镜像零件特征里的来源名 → 改实例名 → 重新匹配
                                    bool mirrorRenamed = false;
                                    if (IsMirrorBomRowName(partname))
                                    {
                                        mirrorRenamed = TryRenameMirrorComponentToMatchRow(
                                            swApp,
                                            partname,
                                            componentMap,
                                            out foundComponent);
                                    }

                                    if (!mirrorRenamed)
                                    {
                                        Console.WriteLine($"警告：未找到组件 '{partname}'，跳过该行。");
                                        if (IsMirrorBomRowName(partname))
                                        {
                                            WarnMirrorComponentNotFound(swApp, partname, warnedMirrorNames);
                                        }
                                        deletedRowIndices.Add(i);
                                        continue;
                                    }
                                }

                                targetComponent = foundComponent;
                                if (IsComponentEffectivelySuppressed(targetComponent))
                                {
                                    Console.WriteLine($"跳过压缩（抑制）组件: row={i}, part={partname}");
                                    deletedRowIndices.Add(i);
                                    continue;
                                }

                                if (filterSheetMetal || filterTube || filterMachining || filterPurchased || filterPart)
                                {
                                    TryResolveLightweightComponentForBomFilter(targetComponent);
                                }

                                ModelDoc2 partDoc = (ModelDoc2)targetComponent.GetModelDoc2();
                                int rowDocType = partDoc?.GetType() ?? -1;

                                // 预扫 DWG 仅在装配体侧「outputRootName」目录下，与 drw2dwg 写入的「模型目录\钣金\…」常不一致；此处按 DwgOutputPaths 再判一次
                                if (!dwgExists && partDoc != null)
                                {
                                    try
                                    {
                                        string modelPath = partDoc.GetPathName();
                                        if (!string.IsNullOrEmpty(modelPath)
                                            && DwgOutputPaths.ExportedDrawingDwgExists(modelPath, partDoc, assemblyDirectory))
                                        {
                                            dwgExists = true;
                                            MarkBomPartDrawnDuringBuild(partname);
                                        }
                                    }
                                    catch (Exception dwgEx)
                                    {
                                        Debug.WriteLine($"DWG 路径校验({partname}): {dwgEx.Message}");
                                    }
                                }

                                // 装配体模式时，只保留该行对应组件文档类型为装配体的行
                                if (isAssemblyMode && rowDocType != (int)swDocumentTypes_e.swDocASSEMBLY)
                                {
                                    Console.WriteLine($"跳过非装配体行: row={i}, part={partname}, docType={rowDocType}");
                                    deletedRowIndices.Add(i);
                                    continue;
                                }

                                // 钣金/方管/零件出图状态：必须能打开零件并写入类别；装配体无板厚且会与同名零件冲突，须排除。
                                if ((filterSheetMetal || filterTube || filterMachining || filterPart)
                                    && (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART))
                                {
                                    Console.WriteLine($"跳过非零件或未加载行: row={i}, part={partname}, docNull={partDoc == null}, docType={rowDocType}");
                                    deletedRowIndices.Add(i);
                                    continue;
                                }

                                if (partDoc != null && partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                                {
                                    string partPath = partDoc.GetPathName();
                                    if (string.IsNullOrEmpty(partPath))
                                    {
                                        partPath = targetComponent.GetPathName() ?? "";
                                    }

                                    string canonicalPartName = ResolveCanonicalBomPartDisplayName(
                                        partname,
                                        targetComponent,
                                        partPath);
                                    if (!string.Equals(canonicalPartName, partname, StringComparison.OrdinalIgnoreCase))
                                    {
                                        Console.WriteLine(
                                            $"BOM 零件名映射: '{partname}' → '{canonicalPartName}'（配置名→组件/文件名）");
                                    }

                                    bool allowMaterialWrite = !taskPaneCollectionMode || writePartCustomPropertiesInTaskPaneMode;
                                    List<SheetMetalBomEntityRow>? sheetMetalEntities = null;
                                    if (filterSheetMetal)
                                    {
                                        sheetMetalEntities = EnumerateSheetMetalBomEntities(partDoc, targetComponent);
                                    }

                                    bool willSplitSheetMetalBodies = sheetMetalSplitByEntity
                                        && sheetMetalEntities != null
                                        && sheetMetalEntities.Count > 1;

                                    BomPartCategoryResolution catRes;
                                    perfCategorySw.Start();
                                    int partIndex = ++processedPartCount;
                                    if (categoryCache.TryGetValue(partPath, out BomPartCategoryResolution cached))
                                    {
                                        catRes = cached;
                                        RefreshPlanProgressStore.SetCurrentPartIndex(partIndex, partname);
                                        RefreshPlanProgressStore.SetDynamicStageDone($"识别：{partname}", $"类别：{cached.Category}（缓存）");
                                    }
                                    else
                                    {
                                        catRes = ComputeBomStylePartCategory(
                                            partDoc,
                                            targetComponent,
                                            allowMaterialWrite && !willSplitSheetMetalBodies,
                                            partname,
                                            partIndex);
                                        categoryCache[partPath] = catRes;
                                    }
                                    perfCategorySw.Stop();
                                    materialPropWriteCount += catRes.MaterialCustomPropertyWrites;
                                    string dimensionStr = catRes.DimensionDisplay;
                                    string unfoldedDimensionStr = catRes.UnfoldedDimensionDisplay;
                                    string categoryStr = catRes.Category;
                                    // 自选下料人工改类别（bom_workflow.db 类别覆盖）优先：影响下料/方管导出行筛选与表内类别列
                                    if (BomWorkflowDatabase.TryGetPartCategoryOverride(partPath, partname, out string catOverrideExport)
                                        && !string.IsNullOrWhiteSpace(catOverrideExport))
                                    {
                                        categoryStr = catOverrideExport.Trim();
                                    }
                                    bool hasCutListBlankAreaProp = catRes.HasCutListBlankAreaProp;
                                    double cutListBlankAreaSum = catRes.CutListBlankAreaSum;
                                    double sheetMetalThicknessMm = catRes.SheetMetalThicknessMm;
                                    bool isStainlessSheetMetal = catRes.IsStainlessSheetMetal;

                                    if (filterSheetMetal
                                        && catRes.Category != "钣金件"
                                        && catRes.NonSheetMetalSortedMinDimensionMm is double minDimMm
                                        && minDimMm < 10)
                                    {
                                        string suspect = $"{partname}({FormatDimension(minDimMm)}mm)";
                                        if (!suspectedUnconvertedSheetMetalParts.Contains(suspect))
                                        {
                                            suspectedUnconvertedSheetMetalParts.Add(suspect);
                                        }
                                    }

                                    // 过滤模式：只保留匹配类型
                                    bool shouldKeepRow = true;
                                    if (filterSheetMetal)
                                    {
                                        shouldKeepRow = categoryStr == "钣金件";
                                    }
                                    else if (filterTube)
                                    {
                                        shouldKeepRow = categoryStr == "管件";
                                    }
                                    else if (filterMachining)
                                    {
                                        shouldKeepRow = categoryStr == "机加件";
                                    }
                                    else if (filterPurchased)
                                    {
                                        shouldKeepRow = IsPurchasedPartCategory(categoryStr)
                                            || IsPurchasedAssemblyName(partname)
                                            || IsPurchasedAssemblyName(canonicalPartName);
                                    }

                                    if (!shouldKeepRow)
                                    {
                                        Console.WriteLine($"跳过不匹配类型行: row={i}, part={partname}, category={categoryStr}, target={exportType}");
                                        deletedRowIndices.Add(i);
                                        continue;
                                    }

                                    if (materialPrepZeroOnly)
                                    {
                                        string prepKey = NormalizeMaterialPrepPartName(partname);
                                        if (materialPrepQuantities.TryGetValue(prepKey, out int prepQuantity)
                                            && prepQuantity != 0)
                                        {
                                            Console.WriteLine($"跳过备料非0行: row={i}, part={partname}, quantity={prepQuantity}");
                                            deletedRowIndices.Add(i);
                                            continue;
                                        }
                                    }

                                    if (!taskPaneCollectionMode
                                        && (filterTube || filterPart)
                                        && TryGetNameDimensionMaxMismatch(
                                            canonicalPartName,
                                            partname,
                                            dimensionStr,
                                            out double tubeNameMax,
                                            out double tubeDimMax,
                                            out string tubeNameSource)
                                        && TryBuildNameDimMaxFixedDisplayName(
                                            canonicalPartName,
                                            partname,
                                            tubeNameSource,
                                            tubeNameMax,
                                            tubeDimMax,
                                            out string oldDisplayName,
                                            out string newDisplayName))
                                    {
                                        if (filterTube)
                                        {
                                            // 方管 BOM：直接改名落盘
                                            ApplyNameDimMaxMismatchFix(
                                                swApp,
                                                swModel,
                                                swTableAnnotation,
                                                bomCols,
                                                i,
                                                partDoc,
                                                targetComponent,
                                                componentMap,
                                                tubeNameDimRenamedPartPaths,
                                                tubeNameDimFixedParts,
                                                fullPath,
                                                ref partPath,
                                                ref partname,
                                                ref canonicalPartName,
                                                ref quantityAccumulationKeys,
                                                oldDisplayName,
                                                newDisplayName,
                                                tubeNameMax,
                                                tubeDimMax,
                                                logPrefix: "方管BOM");
                                        }
                                        else if (filterPart)
                                        {
                                            // 零件 BOM：先收集，写表前弹窗勾选
                                            bool alreadyQueued = partNameDimMismatchCandidates.Exists(
                                                c => string.Equals(c.PartPath, partPath, StringComparison.OrdinalIgnoreCase)
                                                     || string.Equals(c.OldDisplayName, oldDisplayName, StringComparison.OrdinalIgnoreCase));
                                            if (!alreadyQueued)
                                            {
                                                partNameDimMismatchCandidates.Add(new NameDimMaxMismatchCandidate
                                                {
                                                    BomRow = i,
                                                    PartPath = partPath,
                                                    OldDisplayName = oldDisplayName,
                                                    NewDisplayName = newDisplayName,
                                                    NameMax = tubeNameMax,
                                                    DimMax = tubeDimMax,
                                                    DimensionDisplay = dimensionStr ?? string.Empty,
                                                    PartDoc = partDoc,
                                                    Component = targetComponent,
                                                });
                                            }
                                        }
                                    }

                                    itemcount = itemcount * asmfactor;

                                    if (sheetMetalSplitByEntity
                                        && categoryStr == "钣金件"
                                        && sheetMetalEntities != null
                                        && sheetMetalEntities.Count > 0)
                                    {
                                        sheetMetalExcelRowExpansions[i] = sheetMetalEntities;
                                        quantityAccumulationKeys = new List<string>(sheetMetalEntities.Count);
                                        bool appendEntityName = sheetMetalEntities.Count > 1;
                                        foreach (SheetMetalBomEntityRow entityRow in sheetMetalEntities)
                                        {
                                            string displayName = MakeSheetMetalBomDisplayName(
                                                partname,
                                                entityRow.EntityName,
                                                appendEntityName);
                                            quantityAccumulationKeys.Add(displayName);

                                            string entityRowKey = MakeBomPartExportRowKey(partPath, displayName);
                                            if (!string.IsNullOrEmpty(entityRowKey) && !bomPartsForExport.ContainsKey(entityRowKey))
                                            {
                                                bomPartsForExport[entityRowKey] = new BomPartExportInfo
                                                {
                                                    PartName = displayName,
                                                    PartPath = partPath,
                                                    ReferencedConfiguration = targetComponent.ReferencedConfiguration ?? "",
                                                    Category = categoryStr,
                                                    EntityName = entityRow.EntityName
                                                };
                                            }

                                            if (!dwgExists
                                                && DwgCacheContainsSheetMetalEntity(partname, entityRow.EntityName, dwgFileCache))
                                            {
                                                dwgExists = true;
                                                MarkBomPartDrawnDuringBuild(displayName);
                                            }
                                        }
                                    }

                                    bool hasSheetMetalEntityRows = sheetMetalSplitByEntity
                                        && sheetMetalEntities != null
                                        && sheetMetalEntities.Count > 0;
                                    if (!hasSheetMetalEntityRows)
                                    {
                                        string rowKey = MakeBomPartExportRowKey(partPath, canonicalPartName);
                                        if (!string.IsNullOrEmpty(rowKey) && !bomPartsForExport.ContainsKey(rowKey))
                                        {
                                            bomPartsForExport[rowKey] = new BomPartExportInfo
                                            {
                                                PartName = canonicalPartName,
                                                PartPath = partPath,
                                                ReferencedConfiguration = targetComponent.ReferencedConfiguration ?? "",
                                                Category = categoryStr
                                            };
                                        }
                                    }

                                    List<(int row, int col, string text)> pendingUpdates = new List<(int, int, string)>();

                                    if (bomCols.HasDimensionColumn)
                                    {
                                        string dimensionForDisplay = dimensionStr;
                                        if (taskPaneCollectionMode
                                            && categoryStr == "钣金件"
                                            && !string.IsNullOrEmpty(unfoldedDimensionStr))
                                        {
                                            dimensionForDisplay = unfoldedDimensionStr;
                                        }

                                        pendingUpdates.Add((i, bomCols.Dimension, dimensionForDisplay));
                                    }

                                    if (filterSheetMetal
                                        && bomCols.HasUnfoldedDimensionColumn
                                        && bomCols.UnfoldedDimension >= 0
                                        && categoryStr == "钣金件")
                                    {
                                        pendingUpdates.Add((i, bomCols.UnfoldedDimension, unfoldedDimensionStr));
                                    }

                                    if (filterSheetMetal && bomCols.HasSurfaceAreaColumn && bomCols.SurfaceArea >= 0 && categoryStr == "钣金件")
                                    {
                                        string areaText = hasCutListBlankAreaProp
                                            ? ((int)Math.Round(cutListBlankAreaSum)).ToString()
                                            : "";
                                        pendingUpdates.Add((i, bomCols.SurfaceArea, areaText));
                                    }

                                    if (filterSheetMetal
                                        && bomCols.HasMaterialColumn
                                        && bomCols.Material >= 0
                                        && categoryStr == "钣金件")
                                    {
                                        string materialText = FormatSimplifiedBomMaterialDisplay(isStainlessSheetMetal, sheetMetalThicknessMm);
                                        if (!string.IsNullOrEmpty(materialText))
                                        {
                                            pendingUpdates.Add((i, bomCols.Material, materialText));
                                        }
                                    }

                                    if (filterSheetMetal
                                        && bomCols.HasTotalWeightColumn
                                        && bomCols.TotalWeight >= 0
                                        && categoryStr == "钣金件")
                                    {
                                        double surfaceForWeight = hasCutListBlankAreaProp ? cutListBlankAreaSum : 0;
                                        string weightText = FormatTotalWeightDisplay(itemcount, sheetMetalThicknessMm, surfaceForWeight, isStainlessSheetMetal);
                                        if (!string.IsNullOrEmpty(weightText))
                                        {
                                            pendingUpdates.Add((i, bomCols.TotalWeight, weightText));
                                        }
                                    }

                                    if (filterSheetMetal
                                        && bomCols.HasTotalSprayAreaColumn
                                        && bomCols.TotalSprayArea >= 0
                                        && categoryStr == "钣金件")
                                    {
                                        double surfaceForSpray = hasCutListBlankAreaProp ? cutListBlankAreaSum : 0;
                                        string sprayText = FormatTotalSprayAreaDisplay(itemcount, surfaceForSpray);
                                        if (!string.IsNullOrEmpty(sprayText))
                                        {
                                            pendingUpdates.Add((i, bomCols.TotalSprayArea, sprayText));
                                        }
                                    }

                                    pendingUpdates.Add((i, bomCols.Category, categoryStr));
                                    pendingUpdates.Add((i, bomCols.Qty, itemcount.ToString()));

                                    if (!taskPaneCollectionMode || writePartCustomPropertiesInTaskPaneMode)
                                    {
                                        perfCustomPropSw.Start();
                                        partDoc.DeleteCustomInfo2("", PartCustomProperties.QuantityPropertyName);
                                        int accumulatedCount = partCountDict.ContainsKey(partname) ? partCountDict[partname] : itemcount;
                                        bool result = partDoc.AddCustomInfo2(
                                            PartCustomProperties.QuantityPropertyName,
                                            (int)swCustomInfoType_e.swCustomInfoText,
                                            accumulatedCount.ToString());
                                        if (result)
                                        {
                                            quantityPropWriteCount++;
                                        }

                                        Console.WriteLine($"添加数量自定义信息结果: {result},partcount:{accumulatedCount},partname:{partname}");

                                        if (PartCustomProperties.TrySetBelongingAssembly(partDoc, fullPath, out _))
                                        {
                                            assemblyPropWriteCount++;
                                        }
                                        perfCustomPropSw.Stop();
                                    }

                                    foreach (var update in pendingUpdates)
                                    {
                                        swTableAnnotation.set_Text(update.row, update.col, update.text);
                                    }
                                }
                                else if (partDoc != null && partDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY && isAssemblyMode)
                                {
                                    string subAsmPath = partDoc.GetPathName();
                                    if (string.IsNullOrEmpty(subAsmPath))
                                    {
                                        subAsmPath = targetComponent.GetPathName() ?? "";
                                    }

                                    string rowKeyAsm = MakeBomPartExportRowKey(subAsmPath, partname);
                                    if (!string.IsNullOrEmpty(rowKeyAsm) && !bomPartsForExport.ContainsKey(rowKeyAsm))
                                    {
                                        bomPartsForExport[rowKeyAsm] = new BomPartExportInfo
                                        {
                                            PartName = partname,
                                            PartPath = subAsmPath,
                                            ReferencedConfiguration = targetComponent.ReferencedConfiguration ?? "",
                                            Category = "组合件"
                                        };
                                    }
                                }
                                else if (filterPurchased)
                                {
                                    // 外购 BOM：保留标注/名称含「外购」的子装配体整行（与零件 BOM 外购单元一致）
                                    string subAsmPath = partDoc?.GetPathName() ?? targetComponent.GetPathName() ?? "";
                                    bool isPurchasedAsm = partDoc != null
                                        && partDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                                        && (IsPurchasedAssemblyBomUnit(targetComponent, swApp, subAsmPath)
                                            || IsPurchasedAssemblyName(partname)
                                            || IsPurchasedAssemblyName(Path.GetFileNameWithoutExtension(subAsmPath)));
                                    if (!isPurchasedAsm)
                                    {
                                        Console.WriteLine($"跳过非外购行: row={i}, part={partname}, docType={rowDocType}");
                                        deletedRowIndices.Add(i);
                                        continue;
                                    }

                                    itemcount = itemcount * asmfactor;
                                    if (bomCols.Category >= 0)
                                    {
                                        swTableAnnotation.set_Text(i, bomCols.Category, "外购件");
                                    }

                                    if (bomCols.Qty >= 0)
                                    {
                                        swTableAnnotation.set_Text(i, bomCols.Qty, itemcount.ToString());
                                    }

                                    string rowKeyAsm = MakeBomPartExportRowKey(subAsmPath, partname);
                                    if (!string.IsNullOrEmpty(rowKeyAsm) && !bomPartsForExport.ContainsKey(rowKeyAsm))
                                    {
                                        bomPartsForExport[rowKeyAsm] = new BomPartExportInfo
                                        {
                                            PartName = partname,
                                            PartPath = subAsmPath,
                                            ReferencedConfiguration = targetComponent.ReferencedConfiguration ?? "",
                                            Category = "外购件"
                                        };
                                    }
                                }
                                
                                
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"获取管件 '{partname}' 尺寸时出错: {ex.Message}");
                                if (filterSheetMetal || filterTube || filterMachining || filterPurchased)
                                {
                                    Console.WriteLine($"专项BOM异常跳过行: row={i}, part={partname}");
                                    deletedRowIndices.Add(i);
                                }

                                continue;
                            }
                    
                    
                       
                    
                            // 累加零件数量到字典（多钣金实体拆行时按「零件名+实体名」分别累加）
                            foreach (string qtyKey in quantityAccumulationKeys)
                            {
                                if (!partCountDict.ContainsKey(qtyKey))
                                {
                                    partCountDict[qtyKey] = 0;
                                }

                                partCountDict[qtyKey] += itemcount;
                            }
                    }

                perfMainLoopSw.Stop();
                perfMainLoopMs = perfMainLoopSw.ElapsedMilliseconds;

                // 批量删除非匹配行（从底向上，避免逐行删除时的索引偏移和多次 BOM 重建）
                perfDeleteRowsSw.Start();
                // 零件 BOM：名称/规格最大数超差 → 弹窗勾选后再改名（删行前索引仍有效）
                if (filterPart
                    && !taskPaneCollectionMode
                    && partNameDimMismatchCandidates.Count > 0)
                {
                    List<NameDimMaxMismatchCandidate> selectedFixes =
                        PromptSelectNameDimMaxMismatchFixes(partNameDimMismatchCandidates);
                    foreach (NameDimMaxMismatchCandidate cand in selectedFixes)
                    {
                        if (cand == null || cand.PartDoc == null || cand.Component == null)
                        {
                            continue;
                        }

                        string fixPartPath = cand.PartPath ?? string.Empty;
                        string fixPartName = cand.OldDisplayName;
                        string fixCanonical = cand.OldDisplayName;
                        List<string> fixQtyKeys = new List<string> { cand.OldDisplayName };
                        ApplyNameDimMaxMismatchFix(
                            swApp,
                            swModel,
                            swTableAnnotation,
                            bomCols,
                            cand.BomRow,
                            cand.PartDoc,
                            cand.Component,
                            componentMap,
                            tubeNameDimRenamedPartPaths,
                            tubeNameDimFixedParts,
                            fullPath,
                            ref fixPartPath,
                            ref fixPartName,
                            ref fixCanonical,
                            ref fixQtyKeys,
                            cand.OldDisplayName,
                            cand.NewDisplayName,
                            cand.NameMax,
                            cand.DimMax,
                            logPrefix: "零件BOM");

                        // 同步导出清单中的零件名 / 路径
                        string oldKey = MakeBomPartExportRowKey(cand.PartPath, cand.OldDisplayName);
                        string newKey = MakeBomPartExportRowKey(fixPartPath, cand.NewDisplayName);
                        if (!string.IsNullOrEmpty(oldKey)
                            && bomPartsForExport.TryGetValue(oldKey, out BomPartExportInfo? exportInfo)
                            && exportInfo != null)
                        {
                            bomPartsForExport.Remove(oldKey);
                            exportInfo.PartName = cand.NewDisplayName;
                            exportInfo.PartPath = fixPartPath;
                            if (!string.IsNullOrEmpty(newKey))
                            {
                                bomPartsForExport[newKey] = exportInfo;
                            }
                        }

                        if (partCountDict.TryGetValue(cand.OldDisplayName, out int oldQty))
                        {
                            partCountDict.Remove(cand.OldDisplayName);
                            partCountDict[cand.NewDisplayName] = oldQty;
                        }
                    }
                }

                if (deletedRowIndices.Count > 0)
                {
                    var swBatch = System.Diagnostics.Stopwatch.StartNew();
                    // 删行前按「旧行号」重映射实体拆行表：新行号 = 旧行号 - 小于它的已删行数
                    if (sheetMetalExcelRowExpansions.Count > 0)
                    {
                        var deletedSet = new HashSet<int>(deletedRowIndices);
                        var remappedExpansions = new Dictionary<int, IReadOnlyList<SheetMetalBomEntityRow>>();
                        foreach (KeyValuePair<int, IReadOnlyList<SheetMetalBomEntityRow>> kvp in sheetMetalExcelRowExpansions)
                        {
                            if (deletedSet.Contains(kvp.Key))
                            {
                                continue;
                            }

                            int shift = 0;
                            foreach (int deletedRow in deletedRowIndices)
                            {
                                if (deletedRow < kvp.Key)
                                {
                                    shift++;
                                }
                            }

                            remappedExpansions[kvp.Key - shift] = kvp.Value;
                        }

                        sheetMetalExcelRowExpansions.Clear();
                        foreach (KeyValuePair<int, IReadOnlyList<SheetMetalBomEntityRow>> kvp in remappedExpansions)
                        {
                            sheetMetalExcelRowExpansions[kvp.Key] = kvp.Value;
                        }

                        Console.WriteLine(
                            $"[BOM] 实体拆行索引已按删行重映射：{sheetMetalExcelRowExpansions.Count} 行仍拆实体");
                    }

                    deletedRowIndices.Sort((a, b) => b.CompareTo(a)); // 降序 → 从底向上删除
                    foreach (int ri in deletedRowIndices)
                    {
                        swTableAnnotation.DeleteRow2(ri, false);
                    }
                    currentRowCount -= deletedRowIndices.Count;
                    Console.WriteLine($"=== BOM 批量删除 {deletedRowIndices.Count} 行，耗时: {swBatch.ElapsedMilliseconds}ms ===");
                    Console.WriteLine($"=== BOM 最终行数: {currentRowCount}（原始 {count} 行，删除 {deletedRowIndices.Count} 行）===");
                }
                else
                {
                    Console.WriteLine($"=== BOM 无需删除任何行，最终行数: {currentRowCount} ===");
                }
                perfDeleteRowsSw.Stop();
                perfDeleteRowsMs = perfDeleteRowsSw.ElapsedMilliseconds;

                Console.WriteLine($"=== BOM 类别解析缓存统计: {categoryCache.Count} 个独立零件路径被缓存 ===");

                // 方管：写 Excel 前按「同名 sldprt ≡ 整机 sldasm」放大数量，保证主表与整机页一致。
                List<TubeWholeMachineRow>? scaledTubeWholeMachineRows = null;
                if (filterTube)
                {
                    try
                    {
                        Console.WriteLine("=== 方管 BOM：按 SW 缩进 BOM 表收集整机分组数据（含同名零件套数） ===");
                        scaledTubeWholeMachineRows = CollectTubeWholeMachineRowsFromBomTable(
                            swApp,
                            swModel,
                            fullPath,
                            bomPartsForExport.Values,
                            warnedMirrorNames);
                        SyncTubePartCountsFromWholeMachineRows(
                            scaledTubeWholeMachineRows,
                            partCountDict,
                            bomPartsForExport,
                            swTableAnnotation);
                        Console.WriteLine($"方管整机数据收集完成，共 {scaledTubeWholeMachineRows.Count} 行。");
                    }
                    catch (Exception tubePreEx)
                    {
                        Console.WriteLine($"方管整机预收集异常: {tubePreEx}");
                        scaledTubeWholeMachineRows = null;
                    }
                }

                string asmBase = Path.GetFileNameWithoutExtension(fullPath) ?? "assembly";
                string excelFileName = asmBase + ".xlsx";
                if (filterPart) excelFileName = asmBase + "_part.xlsx";
                if (filterSheetMetalQuote) excelFileName = asmBase + "_钣金报价.xlsx";
                else if (filterSheetMetalWeightPaint) excelFileName = asmBase + "_重量喷漆面积BOM.xlsx";
                else if (filterSheetMetalDrawing) excelFileName = asmBase + "_工程图.xlsx";
                else if (filterSheetMetalBlanking) excelFileName = asmBase + (selectedPartNameSet == null ? "_下料.xlsx" : "_自选下料.xlsx");
                if (filterTube) excelFileName = asmBase + (selectedPartNameSet == null ? "_方管.xlsx" : "_自选方管.xlsx");
                if (filterMachining) excelFileName = asmBase + "_机加.xlsx";
                if (filterPurchased) excelFileName = asmBase + "_外购.xlsx";
                if (isAssemblyMode) excelFileName = asmBase + "_asm.xlsx";

                string bomExcelDir = assemblyDirectory;
                if (filterSheetMetal || filterTube || filterMachining || filterPurchased)
                {
                    bomExcelDir = Path.Combine(assemblyDirectory, outputRootName);
                    Directory.CreateDirectory(bomExcelDir);
                }
                string excelpath = Path.Combine(bomExcelDir, excelFileName);
                bool bomExcelWriteOk = true;

                // 只在需要导出 Excel 时保存：从 TableAnnotation 读单元格用 NPOI 写 xlsx，不调用 BomTableAnnotation.SaveAsExcel。
                // embedThumbnailsInExcel 为 true 时：导出前补全缺失缩略图，写 Excel 时直接从库嵌入。
                if (exportExcel)
                {
                    // 报价表无缩略图列，跳过补图以加速
                    bool needThumbnails = embedThumbnailsInExcel && !filterSheetMetalQuote;

                    // BOM 导出前确保零件数据库中已有缩略图（无则生成并入库）
                    if (needThumbnails && !taskPaneCollectionMode)
                    {
                        Console.WriteLine("=== BOM：导出前检查并补全缺失的零件缩略图 ===");
                        EnsureBomThumbnailsInDatabase(swApp, bomPartsForExport.Values, fullPath);
                    }

                    string? thumbDirForExcel = taskPaneCollectionMode
                        ? null
                        : (needThumbnails
                            ? BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(fullPath)
                            : null);
                    if (!taskPaneCollectionMode && needThumbnails)
                    {
                        Console.WriteLine("=== BOM：缺失缩略图优先 Shell thumbcache（GetJPGThumbnail）；全白则 SaveBMP 重生成；再从库嵌入 Excel ===");
                    }
                    Console.WriteLine(filterSheetMetalQuote
                        ? "=== BOM：开始写入钣金报价 Excel（生产记录列结构，无缩略图）==="
                        : needThumbnails
                        ? "=== BOM：开始写入 Excel（第一列零件名、第二列缩略图：优先库 BLOB，其次 data 目录 PNG；无图则留空）==="
                        : "=== BOM：开始写入 Excel（不含缩略图插图，仅表格）===");

                    // 写 Excel 前杀掉可能锁定文件的 Excel 进程
                    try
                    {
                        var excelProcs = Process.GetProcessesByName("EXCEL");
                        if (excelProcs.Length > 0)
                        {
                            Console.WriteLine($"[BOM] 关闭 {excelProcs.Length} 个 Excel 进程（避免文件锁定）...");
                            foreach (var proc in excelProcs)
                            {
                                try { proc.Kill(); proc.WaitForExit(3000); }
                                catch { /* already gone */ }
                            }
                            Console.WriteLine("[BOM] Excel 进程已关闭。");
                        }
                    }
                    catch (Exception killEx) { Console.WriteLine($"[BOM] 关闭 Excel 进程异常（忽略）: {killEx.Message}"); }
                    Dictionary<int, IReadOnlyList<SheetMetalBomEntityRow>>? expansionsForExcel = sheetMetalSplitByEntity && sheetMetalExcelRowExpansions.Count > 0
                        ? sheetMetalExcelRowExpansions
                        : null;
                    string? assemblyTitleForExcel = (filterSheetMetal || filterTube || filterMachining || filterPurchased)
                        ? GetAssemblyDisplayName(swModel, fullPath)
                        : null;
                    string? writeErr = null;
                    if (filterSheetMetalQuote)
                    {
                        bomExcelWriteOk = TryWriteSheetMetalQuoteBomExcel(
                            swTableAnnotation,
                            bomCols,
                            currentRowCount,
                            excelpath,
                            expansionsForExcel,
                            assemblyTitleForExcel,
                            out writeErr);
                    }
                    else
                    {
                        bomExcelWriteOk = TryWriteBomExcelFromSolidWorksTable(
                            swTableAnnotation,
                            bomCols,
                            currentRowCount,
                            excelpath,
                            thumbDirForExcel,
                            bomPartsForExport.Values,
                            expansionsForExcel,
                            assemblyTitleForExcel,
                            out writeErr,
                            assemblyFullPath: fullPath,
                            appendWeightPaintTotalsRow: filterSheetMetalWeightPaint);
                    }
                    if (!bomExcelWriteOk)
                    {
                        swApp.SendMsgToUser2(
                            $"BOM 导出 Excel 失败：{writeErr ?? "未知原因"}",
                            (int)swMessageBoxIcon_e.swMbWarning,
                            (int)swMessageBoxBtn_e.swMbOk);
                    }
                }
            
            swBOMAnnotation=swBOMAnnotation2;

                if (taskPaneCollectionMode)
                {
                    perfExtractRowsSw.Start();
                    _lastTaskPaneCollection = ExtractTaskPaneRowsFromBomTable(swTableAnnotation);
                    AttachPartPathsToTaskPaneRows(_lastTaskPaneCollection, bomPartsForExport);
                    ApplyWholeMachineProxySetScaleToTaskPaneRows(
                        swApp,
                        swModel,
                        _lastTaskPaneCollection,
                        bomPartsForExport);
                    // 放大后回写 partCountDict，供 GetLastBomParts 数量与刷新模型一致
                    if (_lastTaskPaneCollection != null)
                    {
                        foreach (TaskPaneBomPartRow tpRow in _lastTaskPaneCollection)
                        {
                            if (tpRow == null
                                || string.IsNullOrWhiteSpace(tpRow.PartName)
                                || !int.TryParse(tpRow.Quantity?.Trim(), out int tpQty)
                                || tpQty <= 0)
                            {
                                continue;
                            }

                            partCountDict[tpRow.PartName.Trim()] = tpQty;
                        }
                    }

                    perfExtractRowsSw.Stop();
                    perfExtractRowsMs = perfExtractRowsSw.ElapsedMilliseconds;
                }
                else
                {
                    _lastTaskPaneCollection = null;
                }

                // 同步 BOM 零件清单（含数量），供 asm2do / 管件 STEP 等流程复用；任务窗格采集模式也需要
                foreach (BomPartExportInfo info in bomPartsForExport.Values)
                {
                    if (!string.IsNullOrWhiteSpace(info.PartName)
                        && partCountDict.TryGetValue(info.PartName, out int qty)
                        && qty > 0)
                    {
                        info.Quantity = qty;
                    }
                    else
                    {
                        info.Quantity = 1;
                    }
                }

                SetLastBomParts(new List<BomPartExportInfo>(bomPartsForExport.Values), fullPath);
                PartAssemblyMembershipIndexer.TryIndexFromBom(fullPath, bomPartsForExport.Values);

                // 方管 BOM：追加整机页面
                if (filterTube && exportExcel && bomExcelWriteOk && File.Exists(excelpath))
                {
                    try
                    {
                        List<TubeWholeMachineRow> tubeRows = scaledTubeWholeMachineRows
                            ?? CollectTubeWholeMachineRowsFromBomTable(
                                swApp,
                                swModel,
                                fullPath,
                                bomPartsForExport.Values,
                                warnedMirrorNames);

                        if (tubeRows.Count > 0)
                        {
                            // 交叉对比：主 BOM 管件 vs 整机扫描管件
                            var mainBomTubeNames = new HashSet<string>(
                                bomPartsForExport.Values
                                    .Where(p => p.Category == "管件")
                                    .Select(p => p.PartName ?? ""),
                                StringComparer.OrdinalIgnoreCase);
                            var scanTubeNames = new HashSet<string>(
                                tubeRows.Select(r => r.PartName),
                                StringComparer.OrdinalIgnoreCase);

                            var inMainBomNotInScan = new List<string>();
                            foreach (string n in mainBomTubeNames)
                                if (!string.IsNullOrWhiteSpace(n) && !scanTubeNames.Contains(n))
                                    inMainBomNotInScan.Add(n);
                            if (inMainBomNotInScan.Count > 0)
                            {
                                Console.WriteLine($"[方管整机] ⚠ 主BOM有但整机扫描未找到的管件（{inMainBomNotInScan.Count} 种）:");
                                foreach (string n in inMainBomNotInScan.OrderBy(x => x))
                                    Console.WriteLine($"  - {n}");
                            }

                            var inScanNotInMainBom = new List<string>();
                            foreach (string n in scanTubeNames)
                                if (!string.IsNullOrWhiteSpace(n) && !mainBomTubeNames.Contains(n))
                                    inScanNotInMainBom.Add(n);
                            if (inScanNotInMainBom.Count > 0)
                            {
                                Console.WriteLine($"[方管整机] ⚠ 整机扫描有但主BOM未找到的管件（{inScanNotInMainBom.Count} 种）:");
                                foreach (string n in inScanNotInMainBom.OrderBy(x => x))
                                {
                                    int cnt = tubeRows.Count(r => string.Equals(r.PartName, n, StringComparison.OrdinalIgnoreCase));
                                    Console.WriteLine($"  - {n} (整机扫描中出现 {cnt} 次)");
                                }
                            }

                            if (inMainBomNotInScan.Count == 0 && inScanNotInMainBom.Count == 0)
                                Console.WriteLine("[方管整机] ✓ 主BOM与整机扫描管件列表完全一致。");

                            string displayName = GetAssemblyDisplayName(swModel, fullPath);
                            List<TubeWholeMachineSection> sections = BuildTubeWholeMachineSections(
                                tubeRows,
                                displayName);
                            Console.WriteLine($"方管整机分组完成，共 {sections.Count} 个分组。");

                            int mainBomKindCount = partCountDict.Count;
                            int mainBomTotalCount = 0;
                            foreach (int qty in partCountDict.Values)
                                mainBomTotalCount += qty;

                            // 校验：分组汇总根数 必须等于 主BOM管件总根数
                            int sectionTotal = sections.Sum(s => s.TotalTubeCount);
                            if (sectionTotal != mainBomTotalCount)
                            {
                                string errMsg = $"方管整机分组汇总根数 {sectionTotal} ≠ 主BOM管件总根数 {mainBomTotalCount}，差异 {Math.Abs(sectionTotal - mainBomTotalCount)} 根！可能漏了管件。";
                                Console.WriteLine($"[方管整机] ❌ {errMsg}");
                                ShowTopMostNoticeDialog("方管整机数量校验失败", errMsg, string.Empty);
                            }
                            else
                            {
                                Console.WriteLine($"[方管整机] ✓ 分组汇总根数 {sectionTotal} = 主BOM管件 {mainBomTotalCount} 根，数量对得上。");
                            }

                            foreach (TubeWholeMachineSection sec in sections)
                                Console.WriteLine($"  [{sec.SectionTitle}] {sec.TubeKindCount} 种 {sec.TotalTubeCount} 根");

                            TryAppendTubeWholeMachineSheet(
                                excelpath,
                                sections,
                                displayName,
                                out string? wholeMachineErr,
                                mainBomKindCount,
                                mainBomTotalCount);

                            if (wholeMachineErr != null)
                                Console.WriteLine($"方管整机 sheet 写入失败: {wholeMachineErr}");
                            else
                                Console.WriteLine("方管整机 sheet 写入成功。");
                        }
                        else
                        {
                            Console.WriteLine("方管整机：未收集到方管零件数据，跳过整机页面。");
                        }
                    }
                    catch (Exception tubeWmEx)
                    {
                        Console.WriteLine($"方管整机页面写入异常: {tubeWmEx}");
                    }

                    // 主 BOM 末尾追加报价列：单根长度/总长度/米重/总重/合计总重量/重量单价/总价
                    if (!TryAppendTubeBomQuoteColumns(excelpath, out string? quoteErr))
                        Console.WriteLine($"方管 BOM 报价列写入失败: {quoteErr ?? "未知原因"}");
                    else
                        Console.WriteLine("方管 BOM 报价列写入成功。");
                }

                if ((filterTube || filterPart) && tubeNameDimFixedParts.Count > 0)
                {
                    int showCount = Math.Min(20, tubeNameDimFixedParts.Count);
                    string detail = string.Join("\n", tubeNameDimFixedParts.GetRange(0, showCount));
                    if (tubeNameDimFixedParts.Count > showCount)
                    {
                        detail += $"\n…另有 {tubeNameDimFixedParts.Count - showCount} 项未列出";
                    }

                    string bomLabel = filterPart ? "零件 BOM" : "方管 BOM";
                    string tip =
                        $"{bomLabel}：已修改 {tubeNameDimFixedParts.Count} 个零件名称（名称/规格最大数均 >{NameDimMaxDiffMinNumberMm:0} 且相差超过 ±{TubeNameDimMaxDiffToleranceMm:0} mm，已按规格尺寸校正）。\n\n{detail}";
                    Console.WriteLine(tip);
                    ShowTopMostNoticeDialog(
                        filterPart ? "零件BOM名称已修改" : "方管BOM名称已修改",
                        $"{bomLabel}：已修改 {tubeNameDimFixedParts.Count} 个零件名称（名称/规格最大数均 >{NameDimMaxDiffMinNumberMm:0} 且相差超过 ±{TubeNameDimMaxDiffToleranceMm:0} mm，已按规格尺寸校正）。",
                        detail);
                }

                // 只在需要时启动 Excel 文件
                if (exportExcel && bomExcelWriteOk && File.Exists(excelpath))
                {
                    BomExportHistoryPublisher.RecordExport(fullPath, exportType, excelpath);
                    string displayName = GetAssemblyDisplayName(swModel, fullPath);
                    TryRecordBomWorkflowStandardExport(
                        fullPath,
                        exportType,
                        excelpath,
                        displayName,
                        bomPartsForExport.Values);
                    ProcessStartInfo startInfo = new ProcessStartInfo(excelpath)
                    {
                        UseShellExecute = true
                    };
                    Process.Start(startInfo);
                }

                if (exportExcel && !bomExcelWriteOk)
                {
                    return -1;
                }

                if (filterSheetMetal && suspectedUnconvertedSheetMetalParts.Count > 0)
                {
                    string preview = string.Join("，", suspectedUnconvertedSheetMetalParts.GetRange(0, Math.Min(8, suspectedUnconvertedSheetMetalParts.Count)));
                    string tip = $"检测到{suspectedUnconvertedSheetMetalParts.Count}个非钣金件最小尺寸小于10mm，可能有未转化的钣金件。\n示例：{preview}";
                    swApp.SendMsgToUser2(tip, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                }
                
                Console.WriteLine($"\n=== BOM导出完成 ===");
                Console.WriteLine($"属性写入统计: 材料 {materialPropWriteCount} 项, 数量 {quantityPropWriteCount} 项, 所属装配体 {assemblyPropWriteCount} 项");
                Console.WriteLine($"总耗时: {stopwatch.ElapsedMilliseconds}ms ({stopwatch.Elapsed.TotalSeconds:F2}秒)");

                try
                {
                    BomCategoryCache.Save();
                }
                catch (Exception cacheSaveEx)
                {
                    Debug.WriteLine($"BOM 类别缓存保存失败: {cacheSaveEx.Message}");
                }

                try
                {
                    string perfNote = $"insert={perfInsertMs}ms, buildIndex={perfBuildIndexMs}ms, dwgScan={perfDwgScanMs}ms, mainLoop={perfMainLoopMs}ms, category={perfCategoryMs}ms, customProp={perfCustomPropMs}ms, deleteRows={perfDeleteRowsMs}ms, extractRows={perfExtractRowsMs}ms";
                    Console.WriteLine($"[BOM 性能明细] {perfNote}");
                    PerfTimingLog.WriteRow(
                        "bom_run_internal",
                        partName: Path.GetFileNameWithoutExtension(fullPath),
                        totalMs: stopwatch.ElapsedMilliseconds,
                        queueCount: currentRowCount,
                        note: perfNote);
                    PerfTimingLog.WriteRow("bom_insert_table", totalMs: perfInsertMs, queueCount: currentRowCount, note: exportType);
                    PerfTimingLog.WriteRow("bom_build_component_index", totalMs: perfBuildIndexMs, queueCount: componentMap.Count, note: $"allComponents={allComponents?.Length ?? 0}");
                    PerfTimingLog.WriteRow("bom_scan_dwg", totalMs: perfDwgScanMs, queueCount: dwgFileCache.Count, note: $"roots={drawingSearchRoots.Count}");
                    PerfTimingLog.WriteRow("bom_main_loop", totalMs: perfMainLoopMs, queueCount: currentRowCount, note: exportType);
                    PerfTimingLog.WriteRow("bom_category_compute", totalMs: perfCategoryMs, queueCount: categoryCache.Count, note: exportType);
                    PerfTimingLog.WriteRow("bom_custom_prop_write", totalMs: perfCustomPropMs, queueCount: quantityPropWriteCount, note: exportType);
                    PerfTimingLog.WriteRow("bom_delete_rows", totalMs: perfDeleteRowsMs, queueCount: deletedRowIndices.Count, note: exportType);
                    PerfTimingLog.WriteRow("bom_extract_rows", totalMs: perfExtractRowsMs, queueCount: _lastTaskPaneCollection?.Count, note: exportType);
                }
                catch (Exception perfEx)
                {
                    Debug.WriteLine($"BOM 性能日志写入失败: {perfEx.Message}");
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发生错误：{ex.Message}");
                Console.WriteLine(ex.StackTrace);
                try
                {
                    swApp?.SendMsgToUser2(
                        $"BOM 导出异常：{ex.Message}",
                        (int)swMessageBoxIcon_e.swMbWarning,
                        (int)swMessageBoxBtn_e.swMbOk);
                }
                catch
                {
                    // 忽略二次 COM 异常
                }

                return -1;
            }
            finally
            {
                swApp.CommandInProgress = false;
            }
        }

        private static bool _npoiRuntimeDependenciesEnsured;

        /// <summary>
        /// SolidWorks 宿主常忽略 dll.config；在首次 NPOI/Span 写 Excel 前从插件目录预加载 System.Memory 等，避免 MemoryExtensions 类型初始值设定项异常。
        /// </summary>
        public static void EnsureNpoiRuntimeDependenciesForSolidWorksHost()
        {
            if (_npoiRuntimeDependenciesEnsured)
            {
                return;
            }

            try
            {
                string? pluginDir = TryResolvePluginOutputDirectory();
                if (string.IsNullOrEmpty(pluginDir))
                {
                    return;
                }

                string[] preloadNames =
                {
                    "System.Runtime.CompilerServices.Unsafe",
                    "System.Buffers",
                    "System.Numerics.Vectors",
                    "System.Memory",
                };
                foreach (string name in preloadNames)
                {
                    string path = Path.Combine(pluginDir, name + ".dll");
                    if (File.Exists(path))
                    {
                        Assembly.LoadFrom(path);
                    }
                }

                string memPath = Path.Combine(pluginDir, "System.Memory.dll");
                if (File.Exists(memPath))
                {
                    Assembly memAsm = Assembly.LoadFrom(memPath);
                    Type? extType = memAsm.GetType("System.MemoryExtensions");
                    if (extType != null)
                    {
                        RuntimeHelpers.RunClassConstructor(extType.TypeHandle);
                    }
                }

                _npoiRuntimeDependenciesEnsured = true;
            }
            catch (Exception ex)
            {
                _npoiRuntimeDependenciesEnsured = false;
                Console.WriteLine(
                    $"预加载 NPOI 依赖失败（写 Excel 可能报 System.MemoryExtensions 异常，请确认插件目录含 System.Memory.dll）：{ex.Message}");
            }
        }

        /// <summary>为 BOM Excel 单元格样式加上四边细框线（等同 Excel「所有框线」）。</summary>
        public static void ApplyBomExcelAllBorders(ICellStyle style)
        {
            style.BorderTop = NPOI.SS.UserModel.BorderStyle.Thin;
            style.BorderBottom = NPOI.SS.UserModel.BorderStyle.Thin;
            style.BorderLeft = NPOI.SS.UserModel.BorderStyle.Thin;
            style.BorderRight = NPOI.SS.UserModel.BorderStyle.Thin;
        }

        private static ICellStyle CreateBomExcelCenteredStyle(IWorkbook wb)
        {
            ICellStyle style = wb.CreateCellStyle();
            style.Alignment = NPOI.SS.UserModel.HorizontalAlignment.Center;
            style.VerticalAlignment = VerticalAlignment.Center;
            ApplyBomExcelAllBorders(style);
            return style;
        }

        /// <summary>居中 + 边框 + 指定数字格式（如 <c>0.00</c>）。</summary>
        private static ICellStyle CreateBomExcelNumberStyle(IWorkbook wb, ICellStyle baseStyle, string format)
        {
            ICellStyle style = wb.CreateCellStyle();
            style.CloneStyleFrom(baseStyle);
            style.DataFormat = wb.CreateDataFormat().GetFormat(format);
            return style;
        }

        private static ICellStyle CreateBomExcelBoldCenteredStyle(IWorkbook wb, ICellStyle baseStyle)
        {
            ICellStyle style = wb.CreateCellStyle();
            style.CloneStyleFrom(baseStyle);
            IFont font = wb.CreateFont();
            font.IsBold = true;
            style.SetFont(font);
            return style;
        }

        private static ICellStyle CreateBomExcelHyperlinkStyle(IWorkbook wb, ICellStyle baseStyle)
        {
            ICellStyle style = wb.CreateCellStyle();
            style.CloneStyleFrom(baseStyle);
            IFont font = wb.CreateFont();
            font.Underline = FontUnderlineType.Single;
            font.Color = IndexedColors.Blue.Index;
            style.SetFont(font);
            return style;
        }

        private static string SanitizeExcelSheetName(string? title)
        {
            string s = (title ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(s))
            {
                s = "Sheet";
            }

            foreach (char c in new[] { '\\', '/', '*', '?', ':', '[', ']' })
            {
                s = s.Replace(c, '_');
            }

            if (s.Length > 31)
            {
                s = s.Substring(0, 31);
            }

            return s;
        }

        private static string MakeUniqueExcelSheetName(string baseName, HashSet<string> usedNames)
        {
            string name = SanitizeExcelSheetName(baseName);
            if (usedNames.Add(name))
            {
                return name;
            }

            for (int i = 2; i < 100; i++)
            {
                string suffix = $"_{i}";
                string truncated = name.Length + suffix.Length > 31
                    ? name.Substring(0, 31 - suffix.Length) + suffix
                    : name + suffix;
                if (usedNames.Add(truncated))
                {
                    return truncated;
                }
            }

            string fallback = $"S{usedNames.Count + 1}";
            usedNames.Add(fallback);
            return fallback;
        }

        private static string FormatPaintUnitPartBomSectionTitle(PaintUnitPartBomSection section)
        {
            if (section.AssemblySetCount > 0)
            {
                return $"{section.SectionTitle}  {section.AssemblySetCount}套";
            }

            return section.SectionTitle;
        }

        /// <summary>零件 BOM（1063）表列：序号、零件号、缩略图、数量、规格尺寸、类别（不含尺寸/喷漆颜色/喷漆状态）。</summary>
        private const int PaintUnitPartBomColSeq = 0;
        private const int PaintUnitPartBomColPartName = 1;
        private const int PaintUnitPartBomColThumb = 2;
        private const int PaintUnitPartBomColQty = 3;
        private const int PaintUnitPartBomColSpecDim = 4;
        private const int PaintUnitPartBomColCategory = 5;
        private const int PaintUnitPartBomLastCol = PaintUnitPartBomColCategory;

        private static void ApplyPaintUnitPartBomSheetColumnWidths(INpoiSheet sheet)
        {
            sheet.SetColumnWidth(PaintUnitPartBomColSeq, 5 * 256);
            sheet.SetColumnWidth(PaintUnitPartBomColPartName, 20 * 256);
            sheet.SetColumnWidth(PaintUnitPartBomColThumb, 16 * 256);
            sheet.SetColumnWidth(PaintUnitPartBomColQty, 6 * 256);
            sheet.SetColumnWidth(PaintUnitPartBomColSpecDim, 18 * 256);
            sheet.SetColumnWidth(PaintUnitPartBomColCategory, 10 * 256);
        }

        private static string BuildExcelInternalSheetHyperlinkAddress(string sheetName) =>
            $"'{sheetName.Replace("'", "''")}'!A1";

        /// <summary>整机目录页：整机名称可点击跳转到对应工作表；含缩略图列。</summary>
        private static void WriteWholeMachinePartBomIndexSheet(
            XSSFWorkbook wb,
            INpoiSheet indexSheet,
            string assemblyDisplayName,
            IReadOnlyList<(PaintUnitPartBomSection Section, string SheetName)> sectionSheets,
            ICellStyle titleMerged,
            ICellStyle centered,
            ICellStyle hyperlinkStyle,
            string? thumbnailDirectory = null,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback = null,
            string? assemblyFullPath = null)
        {
            const int colSeq = 0;
            const int colName = 1;
            const int colThumb = 2;
            const int colSet = 3;
            const int lastCol = colSet;

            indexSheet.SetColumnWidth(colSeq, 8 * 256);
            indexSheet.SetColumnWidth(colName, 42 * 256);
            indexSheet.SetColumnWidth(colThumb, 16 * 256);
            indexSheet.SetColumnWidth(colSet, 10 * 256);

            int row0 = 0;
            IRow titleRow = indexSheet.CreateRow(row0);
            ICell titleCell = titleRow.CreateCell(0);
            titleCell.SetCellValue(assemblyDisplayName);
            titleCell.CellStyle = titleMerged;
            for (int c = 1; c <= lastCol; c++)
            {
                titleRow.CreateCell(c).CellStyle = titleMerged;
            }

            indexSheet.AddMergedRegion(new CellRangeAddress(row0, row0, 0, lastCol));

            row0++;
            IRow headerRow = indexSheet.CreateRow(row0);
            string[] indexHeaders = { "序号", "整机名称", "缩略图", "套数" };
            for (int c = 0; c < indexHeaders.Length; c++)
            {
                ICell hc = headerRow.CreateCell(c);
                hc.SetCellValue(indexHeaders[c]);
                hc.CellStyle = titleMerged;
            }

            ICreationHelper creationHelper = wb.GetCreationHelper();
            IDrawing drawingPatriarch = indexSheet.CreateDrawingPatriarch();
            for (int i = 0; i < sectionSheets.Count; i++)
            {
                (PaintUnitPartBomSection section, string sheetName) = sectionSheets[i];
                row0++;
                IRow dataRow = indexSheet.CreateRow(row0);

                ICell seqCell = dataRow.CreateCell(colSeq);
                seqCell.SetCellValue(i + 1);
                seqCell.CellStyle = centered;

                ICell nameCell = dataRow.CreateCell(colName);
                string displayName = string.IsNullOrEmpty(section.SectionTitle) ? "其它" : section.SectionTitle;
                nameCell.SetCellValue(displayName);
                IHyperlink link = creationHelper.CreateHyperlink(HyperlinkType.Document);
                link.Address = BuildExcelInternalSheetHyperlinkAddress(sheetName);
                nameCell.Hyperlink = link;
                nameCell.CellStyle = hyperlinkStyle;

                // 缩略图列占位（样式）；实际图片由下方嵌入。
                ICell thumbCell = dataRow.CreateCell(colThumb);
                thumbCell.CellStyle = centered;

                ICell setCell = dataRow.CreateCell(colSet);
                setCell.SetCellValue(section.AssemblySetCount > 0 ? section.AssemblySetCount.ToString() : "");
                setCell.CellStyle = centered;

                if (!string.IsNullOrWhiteSpace(displayName)
                    && !string.Equals(displayName, "其它", StringComparison.OrdinalIgnoreCase))
                {
                    List<string> thumbSearchDirs = BuildHierarchicalThumbnailSearchDirectories(
                        displayName,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        additionalThumbnailDirectories: null,
                        assemblyFullPath);
                    string? imgPath = thumbSearchDirs.Count > 0
                        ? TryResolveThumbnailImageAcrossDirectories(
                            thumbSearchDirs,
                            displayName,
                            thumbnailExportFallback)
                        : null;
                    TryEmbedBomRowThumbnailFromDatabaseOrDisk(
                        wb,
                        drawingPatriarch,
                        dataRow,
                        thumbCol0: colThumb,
                        excelRow0: row0,
                        displayName,
                        thumbnailExportFallback,
                        imgPath,
                        $"整机目录缩略图失败（{displayName}）");
                }
            }
        }

        private static int WritePaintUnitPartBomSectionToSheet(
            XSSFWorkbook wb,
            INpoiSheet sheet,
            PaintUnitPartBomSection section,
            int startRow0,
            bool writeSectionTitle,
            ICellStyle titleMerged,
            ICellStyle centered,
            string[] headers,
            int lastCol,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? assemblyFullPath,
            bool writeBackToIndexLink = false,
            string indexSheetName = "目录",
            ICellStyle? hyperlinkStyle = null,
            HashSet<string>? usedSheetNames = null,
            Dictionary<string, string>? partWholeMachineSheetNameByPath = null)
        {
            int excelRow0 = startRow0;
            IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();

            if (writeBackToIndexLink && hyperlinkStyle != null)
            {
                excelRow0++;
                IRow backRow = sheet.CreateRow(excelRow0);
                ICell backCell = backRow.CreateCell(0);
                backCell.SetCellValue("返回目录");
                IHyperlink backLink = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
                backLink.Address = BuildExcelInternalSheetHyperlinkAddress(indexSheetName);
                backCell.Hyperlink = backLink;
                backCell.CellStyle = hyperlinkStyle;
                EnsureBomExcelRowCellStyles(backRow, 0, lastCol, centered);
                backCell.CellStyle = hyperlinkStyle;
            }

            if (writeSectionTitle)
            {
                excelRow0++;
                IRow sectionTitleRow = sheet.CreateRow(excelRow0);
                ICell sectionTitleCell = sectionTitleRow.CreateCell(0);
                sectionTitleCell.SetCellValue(FormatPaintUnitPartBomSectionTitle(section));
                sectionTitleCell.CellStyle = titleMerged;
                for (int c = 1; c <= lastCol; c++)
                {
                    sectionTitleRow.CreateCell(c).CellStyle = titleMerged;
                }

                sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, lastCol));
            }

            excelRow0++;
            IRow columnHeaderRow = sheet.CreateRow(excelRow0);
            for (int c = 0; c < headers.Length; c++)
            {
                ICell hc = columnHeaderRow.CreateCell(c);
                hc.SetCellValue(headers[c]);
                hc.CellStyle = titleMerged;
            }

            int seq = 0;
            foreach (PaintUnitPartBomRow row in section.Rows)
            {
                excelRow0++;
                seq++;
                IRow dataRow = sheet.CreateRow(excelRow0);

                ICell seqCell = dataRow.CreateCell(PaintUnitPartBomColSeq);
                seqCell.SetCellValue(seq);
                seqCell.CellStyle = centered;

                ICell nameCell = dataRow.CreateCell(PaintUnitPartBomColPartName);
                nameCell.SetCellValue(row.PartName);
                nameCell.CellStyle = centered;

                if (row.HasExpandableChildren
                    && hyperlinkStyle != null
                    && wb != null
                    && usedSheetNames != null)
                {
                    string childSheetName = MakeUniqueExcelSheetName("子件_" + row.PartName, usedSheetNames);
                    INpoiSheet childSheet = wb.CreateSheet(childSheetName);
                    ApplyPaintUnitPartBomSheetColumnWidths(childSheet);
                    WritePaintUnitPartBomChildContentsSheet(
                        wb,
                        childSheet,
                        row.PartName,
                        row.Children,
                        titleMerged,
                        centered,
                        headers,
                        lastCol,
                        parentSheetName: sheet.SheetName,
                        hyperlinkStyle,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        assemblyFullPath);

                    IHyperlink link = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
                    link.Address = BuildExcelInternalSheetHyperlinkAddress(childSheetName);
                    nameCell.Hyperlink = link;
                    nameCell.CellStyle = hyperlinkStyle;
                }
                else if (!string.IsNullOrEmpty(row.PartWholeMachineBomPath)
                    && hyperlinkStyle != null
                    && wb != null
                    && partWholeMachineSheetNameByPath != null
                    && partWholeMachineSheetNameByPath.TryGetValue(row.PartWholeMachineBomPath, out string? wholeMachineSheetName)
                    && !string.IsNullOrEmpty(wholeMachineSheetName))
                {
                    IHyperlink link = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
                    link.Address = BuildExcelInternalSheetHyperlinkAddress(wholeMachineSheetName);
                    nameCell.Hyperlink = link;
                    nameCell.CellStyle = hyperlinkStyle;
                }

                // 零件整机行：与子件相同，优先 part_thumbnails 库，未命中再 GetJPGThumbnail。
                if (!string.IsNullOrEmpty(row.PartWholeMachineBomPath)
                    && wb != null
                    && drawingPatriarch != null)
                {
                    byte[]? dbPng = TryGetBomThumbnailPngBytes(
                        row.PartName,
                        thumbnailExportFallback);
                    if (dbPng != null && dbPng.Length > 0)
                    {
                        TryEmbedBomThumbnailInExcelCell(
                            wb,
                            drawingPatriarch,
                            dataRow,
                            PaintUnitPartBomColThumb,
                            excelRow0,
                            dbPng,
                            $"零件整机「{row.PartName}」");
                    }
                }

                ICell qtyCell = dataRow.CreateCell(PaintUnitPartBomColQty);
                qtyCell.SetCellValue(row.Quantity > 0 ? row.Quantity.ToString() : "");
                qtyCell.CellStyle = centered;

                ICell specDimCell = dataRow.CreateCell(PaintUnitPartBomColSpecDim);
                specDimCell.SetCellValue(row.SpecDimension);
                specDimCell.CellStyle = centered;

                ICell catCell = dataRow.CreateCell(PaintUnitPartBomColCategory);
                catCell.SetCellValue(row.CategoryGroup);
                catCell.CellStyle = centered;

                TryEmbedTopLevelRowThumbnailFromSavedPng(
                    wb,
                    drawingPatriarch,
                    dataRow,
                    excelRow0,
                    row.PartName,
                    thumbnailDirectory,
                    thumbnailExportFallback,
                    assemblyFullPath: assemblyFullPath,
                    thumbCol0: PaintUnitPartBomColThumb);

                EnsureBomExcelRowCellStyles(dataRow, 0, lastCol, centered);
            }

            return excelRow0;
        }

        /// <summary>组合件 / 焊接子装配体内部子项工作表（从主表零件号链接进入）。</summary>
        private static void WritePaintUnitPartBomChildContentsSheet(
            XSSFWorkbook wb,
            INpoiSheet sheet,
            string parentPartName,
            IReadOnlyList<PaintUnitPartBomRow> children,
            ICellStyle titleMerged,
            ICellStyle centered,
            string[] headers,
            int lastCol,
            string parentSheetName,
            ICellStyle hyperlinkStyle,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? assemblyFullPath)
        {
            int excelRow0 = 0;
            IRow titleRow = sheet.CreateRow(excelRow0);
            ICell titleCell = titleRow.CreateCell(0);
            titleCell.SetCellValue($"「{parentPartName}」内部子件（{children.Count} 项）");
            titleCell.CellStyle = titleMerged;
            for (int c = 1; c <= lastCol; c++)
            {
                titleRow.CreateCell(c).CellStyle = titleMerged;
            }

            sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, lastCol));

            excelRow0++;
            IRow backRow = sheet.CreateRow(excelRow0);
            ICell backCell = backRow.CreateCell(0);
            backCell.SetCellValue("返回上级");
            IHyperlink backLink = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
            backLink.Address = BuildExcelInternalSheetHyperlinkAddress(parentSheetName);
            backCell.Hyperlink = backLink;
            backCell.CellStyle = hyperlinkStyle;

            excelRow0++;
            IRow headerRow = sheet.CreateRow(excelRow0);
            for (int c = 0; c < headers.Length; c++)
            {
                ICell hc = headerRow.CreateCell(c);
                hc.SetCellValue(headers[c]);
                hc.CellStyle = titleMerged;
            }

            IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();

            int seq = 0;
            foreach (PaintUnitPartBomRow child in children)
            {
                excelRow0++;
                seq++;
                IRow dataRow = sheet.CreateRow(excelRow0);

                ICell seqCell = dataRow.CreateCell(PaintUnitPartBomColSeq);
                seqCell.SetCellValue(seq);
                seqCell.CellStyle = centered;

                ICell nameCell = dataRow.CreateCell(PaintUnitPartBomColPartName);
                nameCell.SetCellValue(child.PartName);
                nameCell.CellStyle = centered;

                ICell qtyCell = dataRow.CreateCell(PaintUnitPartBomColQty);
                qtyCell.SetCellValue(child.Quantity > 0 ? child.Quantity.ToString() : "");
                qtyCell.CellStyle = centered;

                ICell specDimCell = dataRow.CreateCell(PaintUnitPartBomColSpecDim);
                specDimCell.SetCellValue(child.SpecDimension);
                specDimCell.CellStyle = centered;

                ICell catCell = dataRow.CreateCell(PaintUnitPartBomColCategory);
                catCell.SetCellValue(child.CategoryGroup);
                catCell.CellStyle = centered;

                TryEmbedTopLevelRowThumbnailFromSavedPng(
                    wb,
                    drawingPatriarch,
                    dataRow,
                    excelRow0,
                    child.PartName,
                    thumbnailDirectory,
                    thumbnailExportFallback,
                    assemblyFullPath: assemblyFullPath,
                    thumbCol0: PaintUnitPartBomColThumb);

                EnsureBomExcelRowCellStyles(dataRow, 0, lastCol, centered);
            }
        }

        /// <summary>确保行内指定列范围的每个单元格都有样式（含缩略图列等未单独赋值的格）；已有超链接的单元格保留其样式不被覆盖。</summary>
        private static void EnsureBomExcelRowCellStyles(IRow row, int firstCol0, int lastCol0, ICellStyle style)
        {
            for (int c = firstCol0; c <= lastCol0; c++)
            {
                ICell cell = row.GetCell(c);
                if (cell == null)
                {
                    cell = row.CreateCell(c);
                }

                // 保留已设置的超链接样式，避免覆盖组合件等可跳转行的蓝色下划线外观
                if (cell.Hyperlink != null)
                {
                    continue;
                }

                cell.CellStyle = style;
            }
        }

        /// <summary>统计层级 BOM 段内子装配体组数，不用 LINQ Sum，避免 SW 宿主 System.MemoryExtensions 异常。</summary>
        private static int CountHierarchicalBomGroups(IReadOnlyList<HierarchicalBomExcelSection> sections)
        {
            if (sections == null)
            {
                return 0;
            }

            int total = 0;
            foreach (HierarchicalBomExcelSection section in sections)
            {
                if (section.Groups != null)
                {
                    total += section.Groups.Count;
                }
            }

            return total;
        }


        /// <summary>字典按键名排序（忽略大小写），不用 LINQ OrderBy，避免 SW 宿主 System.MemoryExtensions 异常。</summary>
        private static List<KeyValuePair<string, TValue>> SortDictionaryKeysIgnoreCase<TValue>(Dictionary<string, TValue> dict)
        {
            var list = new List<KeyValuePair<string, TValue>>(dict);
            list.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>层级 BOM 缩略图：喷漆件等子项 .sldprt / .sldasm，按路径去重。</summary>
        private static List<BomPartExportInfo> CollectDistinctHierarchicalThumbnailExports(
            IEnumerable<BomPartExportInfo> bomParts,
            string? excludeMainAssemblyPath)
        {
            var result = new List<BomPartExportInfo>();
            var seenPaths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            string? mainAsmFull = null;
            if (!string.IsNullOrWhiteSpace(excludeMainAssemblyPath) && File.Exists(excludeMainAssemblyPath))
            {
                try
                {
                    mainAsmFull = Path.GetFullPath(excludeMainAssemblyPath);
                }
                catch
                {
                    mainAsmFull = excludeMainAssemblyPath;
                }
            }

            foreach (BomPartExportInfo p in bomParts)
            {
                string path = p.PartPath?.Trim() ?? "";
                if (path.Length == 0)
                {
                    continue;
                }

                string ext = Path.GetExtension(path);
                if (!string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(mainAsmFull))
                {
                    try
                    {
                        if (string.Equals(Path.GetFullPath(path), mainAsmFull, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        // 忽略
                    }
                }

                if (seenPaths.ContainsKey(path))
                {
                    continue;
                }

                seenPaths[path] = true;
                result.Add(p);
            }

            return result;
        }

        /// <summary>
        /// 将 BOM 每一行导出为一张 PNG：文件名采用 BOM 零件名（镜像等与同名零件区分）。
        /// 仅从 <see cref="PartDrawingDimensionDatabase"/> 写出已有缩略图，不调用 SaveBMP（重新生成由 new_drw 出图时写入库）。
        /// </summary>
        /// <param name="skipExistingThumbnailFiles">为 <c>true</c> 时若目标 PNG 已存在则不再导出（缩短 BOM 导出耗时）。</param>
        /// <param name="hierarchicalAssemblyMode">装配体层级表：子项 .sldprt / .sldasm 缩略图，按路径去重。</param>
        /// <param name="sharedExistingThumbnailDirectories">合并导出等场景：其它装配体段 data 缩略图目录中已有同名 PNG 时也视为已存在。</param>
        private static void ExportBomModelThumbnails(
            SldWorks swApp,
            string assemblyFullPath,
            IEnumerable<BomPartExportInfo> bomParts,
            bool skipExistingThumbnailFiles = true,
            bool hierarchicalAssemblyMode = false,
            IReadOnlyList<string>? sharedExistingThumbnailDirectories = null)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return;
            }

            string thumbDir;
            try
            {
                thumbDir = BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(assemblyFullPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"创建缩略图目录失败：{ex.Message}");
                return;
            }

            int ok = 0;
            int reusedExisting = 0;
            int fail = 0;
            int index = 0;

            string? mainAsmPathFull = null;
            if (hierarchicalAssemblyMode && File.Exists(assemblyFullPath))
            {
                try
                {
                    mainAsmPathFull = Path.GetFullPath(assemblyFullPath);
                }
                catch
                {
                    mainAsmPathFull = assemblyFullPath;
                }
            }

            List<BomPartExportInfo> items;
            if (hierarchicalAssemblyMode)
            {
                items = CollectDistinctHierarchicalThumbnailExports(bomParts, assemblyFullPath);
            }
            else
            {
                items = bomParts is List<BomPartExportInfo> list
                    ? list
                    : new List<BomPartExportInfo>(bomParts);
            }

            foreach (BomPartExportInfo info in items)
            {
                index++;
                string modelPath = info.PartPath?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
                {
                    fail++;
                    PumpStaMessagesIfHosted();
                    continue;
                }

                string ext = Path.GetExtension(modelPath);
                if (hierarchicalAssemblyMode)
                {
                    if (!string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase))
                    {
                        PumpStaMessagesIfHosted();
                        continue;
                    }

                    if (string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(mainAsmPathFull)
                                && string.Equals(Path.GetFullPath(modelPath), mainAsmPathFull, StringComparison.OrdinalIgnoreCase))
                            {
                                fail++;
                                PumpStaMessagesIfHosted();
                                continue;
                            }
                        }
                        catch
                        {
                            // 忽略路径规范化失败
                        }
                    }
                }
                else if (!string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    PumpStaMessagesIfHosted();
                    continue;
                }

                string pngBase = SanitizeThumbnailBaseFileName(info.PartName, modelPath);
                string pngPath = Path.Combine(thumbDir, pngBase + ".png");
                if (skipExistingThumbnailFiles)
                {
                    if (File.Exists(pngPath))
                    {
                        reusedExisting++;
                        PumpStaMessagesIfHosted();
                        continue;
                    }

                    if (sharedExistingThumbnailDirectories != null
                        && sharedExistingThumbnailDirectories.Count > 0
                        && !string.IsNullOrEmpty(
                            TryResolveThumbnailImageAcrossDirectories(
                                sharedExistingThumbnailDirectories,
                                info.PartName,
                                new[] { info })))
                    {
                        reusedExisting++;
                        PumpStaMessagesIfHosted();
                        continue;
                    }
                }

                bool got = TryWriteThumbnailPngFromDatabase(info.PartName, modelPath, pngPath);

                if (got)
                {
                    ok++;
                }
                else
                {
                    fail++;
                }

                if (hierarchicalAssemblyMode && (index & 15) == 0)
                {
                    Console.WriteLine($"层级 BOM 缩略图进度：{index} 项（库写出 {ok}，跳过/无库图 {fail}）…");
                }

                PumpStaMessagesIfHosted();
            }

            if (hierarchicalAssemblyMode)
            {
                Console.WriteLine(
                    $"层级 BOM 缩略图（库→PNG；已有 PNG 跳过）：库写出 {ok}，沿用已有 {reusedExisting}，无库图/跳过 {fail}，目录：{thumbDir}");
            }
            else if (skipExistingThumbnailFiles && reusedExisting > 0)
            {
                Console.WriteLine(
                    $"BOM 缩略图（库→PNG；已有跳过）：库写出 {ok}，沿用已有 {reusedExisting}，无库图/跳过 {fail}，目录：{thumbDir}");
            }
            else
            {
                Console.WriteLine(
                    $"BOM 缩略图（库→PNG）：库写出 {ok}，无库图/跳过 {fail}，目录：{thumbDir}");
            }
        }

        /// <summary>
        /// 按 <see cref="GetLastBomParts"/> 缓存向 <see cref="BomThumbnailPaths"/> data 目录从库写出 PNG。与 <see cref="run"/> 在写 Excel 前补充缺失缩略图的逻辑同源；本命令用于仅补图、不整表重导 Excel。
        /// </summary>
        /// <param name="overwriteExisting">为 <c>false</c> 时已存在的同名 PNG 跳过；为 <c>true</c> 时全部从库覆盖写出（仍不 SaveBMP）。</param>
        /// <returns>是否已开始导出（装配体、缓存、清单有效）。</returns>
        public static bool TryExportBomThumbnailsFromCachedBom(SldWorks swApp, ModelDoc2 assemblyModel, bool overwriteExisting, out string? failureReason)
        {
            failureReason = null;
            if (swApp == null || assemblyModel == null)
            {
                failureReason = "SolidWorks 或文档无效。";
                return false;
            }

            if (assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                failureReason = "当前文档不是装配体。";
                return false;
            }

            string fullPath = assemblyModel.GetPathName();
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                failureReason = "装配体尚未保存，无法确定缩略图输出目录。";
                return false;
            }

            if (!HasBomPartListForAssembly(assemblyModel))
            {
                failureReason = "无与本装配体一致的 BOM 零件缓存，请先执行一次「导出BOM」类命令生成清单。";
                return false;
            }

            List<BomPartExportInfo> parts = GetLastBomParts();
            if (parts == null || parts.Count == 0)
            {
                failureReason = "BOM 零件清单为空。";
                return false;
            }

            Console.WriteLine(overwriteExisting
                ? "=== BOM 缩略图：从库强制覆盖写出全部 PNG（不 SaveBMP）==="
                : "=== BOM 缩略图：从库导出缺失 PNG（已存在文件跳过）===");
            ExportBomModelThumbnails(swApp, fullPath, parts, skipExistingThumbnailFiles: !overwriteExisting);
            Console.WriteLine("=== BOM 缩略图：导出结束 ===");
            return true;
        }

        /// <summary>与 csproj 复制到输出目录的文件名一致（<c>bom-standard.sldbomtbt</c>）。</summary>
        public const string BomTableTemplateFileName = "bom-standard.sldbomtbt";

        /// <summary>
        /// Loader 热重载后解析插件 core slot 目录（公开 API，供 DWG/模板/K 表等资源配置共用）。
        /// </summary>
        public static string? ResolvePluginOutputDirectory() => TryResolvePluginOutputDirectory();

        /// <summary>
        /// Loader 经 <c>Load(byte[])</c> 加载 core 时 <see cref="Assembly.Location"/> 为空，须回退
        /// <c>PluginRootDirectory</c> / <c>InstanceSlotDirectory</c> / <c>PluginHotReload.TryGetCoreSlot</c>。
        /// </summary>
        private static string? TryResolvePluginOutputDirectory()
        {
            try
            {
                string? location = typeof(asm2bom).Assembly.Location;
                if (!string.IsNullOrWhiteSpace(location))
                {
                    string? dir = Path.GetDirectoryName(location);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        return dir;
                    }
                }

                string? injected = TryGetInjectedPluginRootDirectory();
                if (!string.IsNullOrWhiteSpace(injected))
                {
                    return injected;
                }

                if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
                {
                    return AppContext.BaseDirectory;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolvePluginOutputDirectory: {ex.Message}");
            }

            return null;
        }

        private static Assembly? FindSwPluginAssembly()
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (string.Equals(asm.GetName().Name, "sw_plugin", StringComparison.OrdinalIgnoreCase))
                    {
                        return asm;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return null;
        }

        private static string? TryGetInjectedPluginRootDirectory()
        {
            try
            {
                // 优先从自己的 assembly 取 AddinStudy（编译在同一个 sw_plugin.dll 里，Load(byte[]) 后也不会找错旧 assembly）
                Type? selfAddinType = typeof(asm2bom).Assembly.GetType(
                    "SolidWorksAddinStudy.AddinStudy",
                    throwOnError: false);
                if (selfAddinType != null)
                {
                    string? dir = TryReadSlotDirectoryFromAddinType(selfAddinType);
                    if (dir != null)
                    {
                        Console.WriteLine($"[BOM 模板] 从自身 Assembly 解析到插件目录: {dir}");
                        return dir;
                    }
                }

                // 回退：遍历所有程序集找 AddinStudy 类型（兼容旧版 / 跨程序集场景）
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        Type? addinType = asm.GetType(
                            "SolidWorksAddinStudy.AddinStudy",
                            throwOnError: false);
                        if (addinType == null)
                        {
                            continue;
                        }

                        string? dir = TryReadSlotDirectoryFromAddinType(addinType);
                        if (dir != null)
                        {
                            Console.WriteLine($"[BOM 模板] 从遍历 Assembly 解析到插件目录: {dir} (asm={asm.GetName().Name})");
                            return dir;
                        }
                    }
                    catch
                    {
                        // ignored per assembly
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BOM 模板] TryGetInjectedPluginRootDirectory 异常: {ex.Message}");
            }

            Console.WriteLine("[BOM 模板] 无法从任何 Assembly 解析插件目录。");
            return null;
        }

        private static string? TryReadSlotDirectoryFromAddinType(Type addinType)
        {
            // 优先取 InstanceSlotDirectory（sw_plugin 运行时必定已初始化）
            PropertyInfo? currentProp = addinType.GetProperty(
                "Current",
                BindingFlags.Public | BindingFlags.Static);
            object? current = currentProp?.GetValue(null);
            if (current != null)
            {
                PropertyInfo? instanceProp = addinType.GetProperty(
                    "InstanceSlotDirectory",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (instanceProp?.GetValue(current) is string instanceSlot
                    && !string.IsNullOrWhiteSpace(instanceSlot))
                {
                    if (Directory.Exists(instanceSlot))
                        return instanceSlot;
                    else
                        Console.WriteLine($"[BOM 模板] InstanceSlotDirectory 目录不存在（已 prune）: {instanceSlot}");
                }
            }

            // 回退：PluginRootDirectory
            PropertyInfo? rootProp = addinType.GetProperty(
                "PluginRootDirectory",
                BindingFlags.Public | BindingFlags.Static);
            if (rootProp?.GetValue(null) is string root
                && !string.IsNullOrWhiteSpace(root))
            {
                if (Directory.Exists(root))
                    return root;
                else
                    Console.WriteLine($"[BOM 模板] PluginRootDirectory 目录不存在（已 prune）: {root}");
            }

            return null;
        }

        /// <summary>
        /// 解析 BOM 表模板路径：优先插件/share 程序集所在输出目录（与 <c>my_a4.DRWDOT</c> 等同源，不用 SW 安装路径硬编码）。
        /// </summary>
        public static string? ResolveBomTableTemplatePath()
        {
            string? path = ResolvePluginOutputFilePath(BomTableTemplateFileName);
            if (path != null)
            {
                Console.WriteLine($"BOM 模板（插件输出目录）: {path}");
            }
            else
            {
                Console.WriteLine("BOM 模板：无法解析插件输出目录或找不到 bom-standard.sldbomtbt（热重载后 Assembly.Location 可能为空）。");
            }

            return path;
        }

        /// <summary>
        /// 解析工程图模板（如 <c>all_space_a4</c> / <c>my_a4</c> / <c>space</c>）；Loader 热重载后须走 slot 目录，不能依赖 <see cref="Assembly.Location"/>。
        /// </summary>
        public static string? ResolveDrawingTemplatePath(string templateBaseName)
        {
            if (string.IsNullOrWhiteSpace(templateBaseName))
            {
                return null;
            }

            string? path = ResolvePluginOutputFilePath(templateBaseName + ".drwdot");
            if (path != null)
            {
                Console.WriteLine($"工程图模板（插件输出目录）: {path}");
                return path;
            }

            path = ResolvePluginOutputFilePath(templateBaseName + ".DRWDOT");
            if (path != null)
            {
                Console.WriteLine($"工程图模板（插件输出目录）: {path}");
                return path;
            }

            string? dllDir = TryResolvePluginOutputDirectory();
            Console.WriteLine(
                dllDir == null
                    ? $"工程图模板未找到：{templateBaseName}.DRWDOT（无法解析插件输出目录）"
                    : $"工程图模板未找到：{Path.Combine(dllDir, templateBaseName + ".DRWDOT")}");
            return null;
        }

        /// <summary>解析工程图图纸格式（如 <c>all_space_a4.slddrt</c>）；NewSheet4 的 TemplateName 须用此路径。</summary>
        public static string? ResolveSheetFormatPath(string formatBaseName)
        {
            if (string.IsNullOrWhiteSpace(formatBaseName))
            {
                return null;
            }

            string? path = ResolvePluginOutputFilePath(formatBaseName + ".slddrt");
            if (path != null)
            {
                Console.WriteLine($"工程图图纸格式（插件输出目录）: {path}");
                return path;
            }

            path = ResolvePluginOutputFilePath(formatBaseName + ".SLDDRT");
            if (path != null)
            {
                Console.WriteLine($"工程图图纸格式（插件输出目录）: {path}");
                return path;
            }

            return null;
        }

        /// <summary>在插件 core slot / 输出目录查找资源文件（DRWDOT、BOM 模板等）。</summary>
        public static string? ResolvePluginOutputFilePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            string? dllDir = TryResolvePluginOutputDirectory();
            if (string.IsNullOrWhiteSpace(dllDir))
            {
                return null;
            }

            string path = Path.Combine(dllDir, fileName);
            return File.Exists(path) ? path : null;
        }

        /// <summary>DXF/DWG 导出映射表（与 sw_plugin 同 core slot）。</summary>
        public static string? ResolveDxfMappingFilePath() => ResolvePluginOutputFilePath("dwgmaping");

        private static Dictionary<string, Component2> BuildComponentMapForBomMatch(AssemblyDoc swAssembly)
            => BuildComponentMapForBomMatch(swAssembly, out _);

        private static Dictionary<string, Component2> BuildComponentMapForBomMatch(
            AssemblyDoc swAssembly,
            out Dictionary<string, Component2> assemblyByName)
        {
            var componentMap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            assemblyByName = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            object[]? allComponents = swAssembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return componentMap;
            }

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 component)
                {
                    continue;
                }

                RegisterComponentForBomMap(componentMap, component, assemblyByName);
            }

            return componentMap;
        }

        /// <summary>
        /// 轻量读取 SW 缩进 BOM（仅项目号/零件号/数量，不做类别/规格/DWG 等重逻辑），用于层级表分组。
        /// </summary>
        private static bool TryBuildHierarchicalGroupsFromBomTable(
            SldWorks swApp,
            ModelDoc2 swModel,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<HierarchicalAssemblyBomGroup> groups,
            out string? failureReason)
        {
            groups = new List<HierarchicalAssemblyBomGroup>();
            failureReason = null;

            string? template = ResolveBomTableTemplatePath();
            if (string.IsNullOrEmpty(template))
            {
                failureReason = "未找到 bom-standard.sldbomtbt 模板文件。";
                return false;
            }

            string configuration = swApp.GetActiveConfigurationName(swModel.GetPathName());
            ModelDocExtension ext = swModel.Extension;
            BomTableAnnotation? bomAnnotation = null;

            ClearSelectionBeforeBomInsert(swModel);
            int[][] insertCoords = { new[] { 0, 0 }, new[] { 1260, 556 } };
            foreach (int[] xy in insertCoords)
            {
                try
                {
                    bomAnnotation = (BomTableAnnotation)ext.InsertBomTable3(
                        template,
                        xy[0],
                        xy[1],
                        (int)swBomType_e.swBomType_Indented,
                        configuration,
                        true,
                        (int)swNumberingType_e.swNumberingType_Detailed,
                        false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"InsertBomTable3({xy[0]},{xy[1]}): {ex.Message}");
                }

                if (bomAnnotation != null)
                {
                    break;
                }
            }

            if (bomAnnotation == null)
            {
                failureReason = $"无法插入 BOM 表（模板：{template}）。";
                return false;
            }

            PumpStaMessagesIfHosted();
            TableAnnotation table = (TableAnnotation)bomAnnotation;
            int rowCount = table.RowCount;

            var itemNumbersByRow = new Dictionary<int, string>();
            CaptureBomItemNumbersByRow(table, rowCount, itemNumbersByRow);
            TryDeleteBomDescriptionColumn(table, swModel);
            TryDeleteBomItemNumberColumn(table, swModel);

            BomColumnIndices bomCols = ResolveBomColumnIndicesFromTitles(table);
            Dictionary<string, Component2> componentMap = BuildComponentMapForBomMatch(
                (AssemblyDoc)swModel,
                out Dictionary<string, Component2> assemblyByName);

            List<HierarchicalBomTableRow> tableRows = CollectHierarchicalBomTableRows(
                table,
                bomCols,
                rowCount,
                itemNumbersByRow,
                componentMap,
                assemblyByName);

            groups = BuildHierarchicalAssemblyGroups(tableRows);
            RegisterHierarchicalGroupPartsForExport(groups, componentMap, bomPartsForExport);
            if (groups.Count == 0)
            {
                failureReason = "BOM 表已生成，但未解析到一级子装配体分组。";
                return false;
            }

            Console.WriteLine($"层级 BOM：已从 SW BOM 读取 {tableRows.Count} 行 → {groups.Count} 组（模板 {template}）");
            return true;
        }

        private static void TryRecordBomWorkflowPaintExport(
            string assemblyPath,
            string excelPath,
            string assemblyDisplayName,
            IReadOnlyList<TopLevelBomExportRow> topRows)
        {
            try
            {
                var items = topRows
                    .Where(r => !string.IsNullOrWhiteSpace(r.DisplayName))
                    .Select((r, i) => new BomWorkflowItemRecord
                    {
                        RowIndex = i,
                        PartName = r.DisplayName,
                        Quantity = r.Quantity > 0 ? r.Quantity : 1,
                        CategoryGroup = "喷漆",
                        PaintColor = r.PaintColor ?? "",
                        PaintStatus = "喷漆",
                    })
                    .ToList();
                new BomWorkflowDatabase().UpsertExportWithItems(
                    assemblyPath,
                    "喷漆",
                    excelPath,
                    assemblyDisplayName,
                    items);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"TryRecordBomWorkflowPaintExport 失败: {ex.Message}");
                Debug.WriteLine($"TryRecordBomWorkflowPaintExport: {ex.Message}");
            }
        }

        /// <summary>最近一次写入流程库的整机分段种数（备料计算同步用）。</summary>
        public static int LastPaintUnitWorkflowMachineCount { get; private set; }

        /// <summary>
        /// 把当前装配体已标注整机的零件 BOM 写入 <c>bom_workflow.db</c>，不导出 Excel。
        /// 供备料计算在「标注为整机」后直接对照，不必再跑 1063。
        /// </summary>
        public static bool TrySyncPaintUnitPartBomToWorkflowDb(
            SldWorks swApp,
            ModelDoc2 swModel,
            out string message)
        {
            message = string.Empty;
            LastPaintUnitWorkflowMachineCount = 0;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            if (swModel == null)
            {
                message = "请先打开一个装配体";
                return false;
            }

            try
            {
                int rc = run(
                    swApp,
                    swModel,
                    "喷漆单位零件BOM",
                    exportExcel: false,
                    taskPaneCollectionMode: true,
                    embedThumbnailsInExcel: false).GetAwaiter().GetResult();
                if (rc != 0)
                {
                    message = "未能从当前装配体收集整机零件（请确认已打开并保存装配体）";
                    return false;
                }

                int n = LastPaintUnitWorkflowMachineCount;
                message = n > 0
                    ? $"已同步 {n} 种整机到备料计算（未导出 Excel）"
                    : "当前装配体没有「标注为整机」的分段；未标注的零件不会进入备料计算";
                return true;
            }
            catch (Exception ex)
            {
                message = $"同步整机 BOM 失败：{ex.Message}";
                Console.WriteLine(message);
                return false;
            }
        }

        /// <summary>
        /// 标注为整机后：把该文档自己的零件 BOM 写入备料计算库（不导出 Excel、不必再点重新计算）。
        /// 子装配体按该文件为根收集；零件则写入一行整机。
        /// </summary>
        public static bool TrySyncMarkedWholeMachineToWorkflowDb(
            SldWorks swApp,
            string filePath,
            out string message)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string path = (filePath ?? "").Trim();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                message = "整机文档路径无效";
                return false;
            }

            if (path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                return TryRecordMarkedPartAsWholeMachine(path, out message);
            }

            if (!path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                message = "仅支持 .sldasm / .sldprt";
                return false;
            }

            // 总装窗口里右键标子装配体：按当前活动装配体收集，新整机作为分段写入。
            if (swApp.ActiveDoc is ModelDoc2 activeHost)
            {
                string hostPath = (activeHost.GetPathName() ?? "").Trim();
                if (hostPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(hostPath))
                {
                    Console.WriteLine($"[整机标注] 按当前活动装配体同步备料计算: {hostPath}（标注目标 {path}）");
                    return TrySyncPaintUnitPartBomToWorkflowDb(swApp, activeHost, out message);
                }
            }

            ModelDoc2? activeBefore = swApp.ActiveDoc as ModelDoc2;
            bool openedHere = false;
            ModelDoc2? model = TryGetAlreadyOpenModelByPath(swApp, path);
            if (model == null)
            {
                try
                {
                    int errors = 0;
                    int warnings = 0;
                    model = swApp.OpenDoc6(
                        path,
                        (int)swDocumentTypes_e.swDocASSEMBLY,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        string.Empty,
                        ref errors,
                        ref warnings) as ModelDoc2;
                    openedHere = model != null;
                }
                catch (Exception ex)
                {
                    message = $"打开整机装配体失败：{ex.Message}";
                    return false;
                }
            }

            if (model == null)
            {
                message = "无法打开整机装配体";
                return false;
            }

            try
            {
                return TrySyncPaintUnitPartBomToWorkflowDb(swApp, model, out message);
            }
            finally
            {
                if (openedHere)
                {
                    try
                    {
                        swApp.CloseDoc(model.GetTitle());
                    }
                    catch (Exception closeEx)
                    {
                        Debug.WriteLine($"关闭临时整机文档失败：{closeEx.Message}");
                    }

                    if (activeBefore != null)
                    {
                        try
                        {
                            swApp.ActivateDoc3(
                                activeBefore.GetTitle(),
                                true,
                                (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                                0);
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }
            }
        }

        private static bool TryRecordMarkedPartAsWholeMachine(string partPath, out string message)
        {
            message = string.Empty;
            try
            {
                string displayName = Path.GetFileNameWithoutExtension(partPath) ?? "";
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    message = "零件名称为空";
                    return false;
                }

                string dir = Path.GetDirectoryName(partPath) ?? "";
                string excelPath = Path.Combine(dir, "钣金", displayName + "_零件BOM.xlsx");
                var items = new List<BomWorkflowItemRecord>
                {
                    new BomWorkflowItemRecord
                    {
                        RowIndex = 0,
                        PartName = displayName,
                        Quantity = 1,
                        SectionName = displayName,
                        PartPath = partPath,
                        CategoryGroup = "",
                    },
                };
                new BomWorkflowDatabase().UpsertExportWithItems(
                    partPath,
                    "喷漆单位零件BOM",
                    excelPath,
                    displayName,
                    items);
                LastPaintUnitWorkflowMachineCount = 1;
                message = $"已把零件整机「{displayName}」写入备料计算";
                return true;
            }
            catch (Exception ex)
            {
                message = $"写入零件整机失败：{ex.Message}";
                return false;
            }
        }

        private static int CountPaintUnitWorkflowMachines(IReadOnlyList<PaintUnitPartBomRow>? partRows)
        {
            if (partRows == null || partRows.Count == 0)
            {
                return 0;
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PaintUnitPartBomRow row in partRows)
            {
                string group = (row.WholeMachineGroup ?? "").Trim();
                if (string.IsNullOrEmpty(group)
                    || string.Equals(group, "其它", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(group, "全部", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(group, "目录", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(group, @"^零件\s*BOM$", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                names.Add(group);
            }

            return names.Count;
        }

        private static void TryRecordBomWorkflowPaintUnitExport(
            string assemblyPath,
            string excelPath,
            string assemblyDisplayName,
            IReadOnlyList<PaintUnitPartBomRow> rows,
            IReadOnlyList<PaintUnitPartBomSection>? sections = null)
        {
            try
            {
                var items = new List<BomWorkflowItemRecord>();

                // 整机目录行（与 Excel「目录」页一致）：section_name=目录，part_name=整机名，quantity=套数
                if (sections != null && sections.Count > 1)
                {
                    foreach (PaintUnitPartBomSection section in sections)
                    {
                        string machineName = (section.SectionTitle ?? "").Trim();
                        if (string.IsNullOrEmpty(machineName)
                            || string.Equals(machineName, "其它", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        int setCount = section.AssemblySetCount > 0 ? section.AssemblySetCount : 1;
                        items.Add(new BomWorkflowItemRecord
                        {
                            PartName = machineName,
                            Quantity = setCount,
                            Dimension = "",
                            CategoryGroup = "目录",
                            PaintStatus = "",
                            PaintColor = "",
                            SectionName = "目录",
                            PartPath = section.AssemblyPath ?? "",
                            ChildCount = 0,
                            Children = new List<BomWorkflowItemChildRecord>(),
                        });
                    }
                }

                items.AddRange(rows
                    .Where(r => !string.IsNullOrWhiteSpace(r.PartName))
                    .Select(r =>
                    {
                        var children = r.HasExpandableChildren
                            ? r.Children
                                .Where(c => !string.IsNullOrWhiteSpace(c.PartName))
                                .Select((c, i) => new BomWorkflowItemChildRecord
                                {
                                    ParentPartName = r.PartName,
                                    RowIndex = i,
                                    PartName = c.PartName,
                                    Quantity = c.Quantity > 0 ? c.Quantity : 1,
                                    Dimension = c.Dimension ?? "",
                                    CategoryGroup = c.CategoryGroup ?? "",
                                    PaintStatus = c.PaintStatus ?? "",
                                    PaintColor = c.PaintColor ?? "",
                                })
                                .ToList()
                            : new List<BomWorkflowItemChildRecord>();
                        return new BomWorkflowItemRecord
                        {
                            PartName = r.PartName,
                            Quantity = r.Quantity > 0 ? r.Quantity : 1,
                            Dimension = r.Dimension ?? "",
                            CategoryGroup = r.CategoryGroup ?? "",
                            PaintStatus = r.PaintStatus ?? "",
                            PaintColor = r.PaintColor ?? "",
                            SectionName = r.WholeMachineGroup?.Trim() ?? "",
                            PartPath = r.PartPath ?? "",
                            ChildCount = children.Count,
                            Children = children,
                        };
                    }));
                // 目录行保持在前；零件行再按类别/名称排
                int catalogCount = items.Count(x =>
                    string.Equals(x.SectionName, "目录", StringComparison.OrdinalIgnoreCase));
                if (items.Count > catalogCount)
                {
                    var catalog = items.Take(catalogCount).ToList();
                    var parts = items.Skip(catalogCount).ToList();
                    parts.Sort(BomWorkflowDatabase.CompareItemsByCategoryThenName);
                    items = catalog.Concat(parts).ToList();
                }

                for (int i = 0; i < items.Count; i++)
                {
                    items[i].RowIndex = i;
                }

                new BomWorkflowDatabase().UpsertExportWithItems(
                    assemblyPath,
                    "喷漆单位零件BOM",
                    excelPath,
                    assemblyDisplayName,
                    items);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"TryRecordBomWorkflowPaintUnitExport 失败: {ex.Message}");
                Debug.WriteLine($"TryRecordBomWorkflowPaintUnitExport: {ex.Message}");
            }
        }

        private static bool BomPartIncludedInExportType(BomPartExportInfo part, string exportType)
        {
            bool filterSheetMetalQuote = string.Equals(exportType, "钣金件报价", StringComparison.OrdinalIgnoreCase);
            bool filterSheetMetalBlanking = string.Equals(exportType, "钣金件下料", StringComparison.OrdinalIgnoreCase)
                || string.Equals(exportType, "钣金件", StringComparison.OrdinalIgnoreCase);
            bool filterSheetMetalDrawing = string.Equals(exportType, "钣金件工程图", StringComparison.OrdinalIgnoreCase)
                || string.Equals(exportType, "钣金重量喷漆面积BOM", StringComparison.OrdinalIgnoreCase);
            bool filterSheetMetal = filterSheetMetalBlanking || filterSheetMetalDrawing || filterSheetMetalQuote;
            bool filterTube = string.Equals(exportType, "管件", StringComparison.OrdinalIgnoreCase);
            bool filterMachining = string.Equals(exportType, "机加件", StringComparison.OrdinalIgnoreCase);
            bool filterPurchased = string.Equals(exportType, "外购件", StringComparison.OrdinalIgnoreCase);
            bool filterPart = string.Equals(exportType, "零件", StringComparison.OrdinalIgnoreCase);
            bool isAssemblyMode = string.Equals(exportType, "装配体", StringComparison.OrdinalIgnoreCase);

            string cat = part.Category ?? "";
            if (filterSheetMetal)
            {
                return IsSheetMetalBomCategory(cat);
            }

            if (filterTube)
            {
                return IsPipePartCategory(cat);
            }

            if (filterMachining)
            {
                return IsMachiningPartCategory(cat);
            }

            if (filterPurchased)
            {
                return IsPurchasedPartCategory(cat)
                    || IsPurchasedAssemblyName(part.PartName)
                    || IsPurchasedAssemblyName(Path.GetFileNameWithoutExtension(part.PartPath ?? ""));
            }

            if (filterPart)
            {
                return true;
            }

            if (isAssemblyMode)
            {
                return string.Equals(cat, "组合件", StringComparison.OrdinalIgnoreCase)
                    || cat.IndexOf("装配", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            return true;
        }

        private static void TryRecordBomWorkflowStandardExport(
            string assemblyPath,
            string exportType,
            string excelPath,
            string assemblyDisplayName,
            IEnumerable<BomPartExportInfo> bomParts)
        {
            try
            {
                var items = new List<BomWorkflowItemRecord>();
                foreach (BomPartExportInfo part in bomParts ?? Array.Empty<BomPartExportInfo>())
                {
                    if (!BomPartIncludedInExportType(part, exportType))
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(part.PartName))
                    {
                        continue;
                    }

                    items.Add(new BomWorkflowItemRecord
                    {
                        RowIndex = items.Count,
                        PartName = part.PartName,
                        Quantity = part.Quantity > 0 ? part.Quantity : 1,
                        CategoryGroup = BomWorkflowDatabase.MapBomCategoryToGroup(part.Category),
                    });
                }

                items.Sort(BomWorkflowDatabase.CompareItemsByCategoryThenName);
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].RowIndex = i;
                }

                new BomWorkflowDatabase().UpsertExportWithItems(
                    assemblyPath,
                    exportType,
                    excelPath,
                    assemblyDisplayName,
                    items);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryRecordBomWorkflowStandardExport: {ex.Message}");
            }
        }

        /// <summary>顶层 BOM 行（当前装配体第一级：零件 + 子装配体实例）。</summary>
        private readonly struct TopLevelBomExportRow
        {
            public string DisplayName { get; }
            public int Quantity { get; }
            public string PaintColor { get; }
            /// <summary>零件 BOM：所属整机装配体显示名（空 = 未归属整机）。</summary>
            public string WholeMachineGroup { get; }
            /// <summary>仅对“零件整机”行有效：数据库(bom_workflow.db)中同名导出记录的 Excel 路径（空 = 未找到，导出时不加超链接）。</summary>
            public string PartWholeMachineBomPath { get; }

            public TopLevelBomExportRow(
                string displayName,
                int quantity,
                string paintColor = "",
                string wholeMachineGroup = "",
                string partWholeMachineBomPath = "")
            {
                DisplayName = displayName ?? "";
                Quantity = quantity;
                PaintColor = paintColor ?? "";
                WholeMachineGroup = wholeMachineGroup ?? "";
                PartWholeMachineBomPath = partWholeMachineBomPath ?? "";
            }
        }

        /// <summary>从喷漆件向量库按组件磁盘路径读取喷漆颜色。装配体先走语义相似度（>=0.8），命中即不再生成新记录。</summary>
        private static string TryGetPaintColorFromComponent(Component2 component)
        {
            if (component == null)
            {
                return "";
            }

            if (!TryResolveBomComponentDiskPath(component, out string partPath))
            {
                return "";
            }

            if ((partPath ?? "").EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                && PaintedPartVectorStore.TryFindPaintedAssembly(partPath, out var info, 0.8)
                && !string.IsNullOrWhiteSpace(info.PaintColor))
            {
                return info.PaintColor;
            }

            return PaintedPartVectorStore.GetPaintColorByFilePath(partPath);
        }

        /// <summary>
        /// 已标「整机」或文件名带数量魔术串的 .sldasm 套数放大：同 stem 名的未压缩 .sldprt 视为等价套数；
        /// 名称含 <c>(总共下N台per)</c>（兼容省略「下」）时再乘 N（不要求标注整机）。
        /// Key = 去魔术串后的整机显示名（与 BOM 整机组名一致）。
        /// </summary>
        private sealed class WholeMachineProxySetScale
        {
            public string Stem { get; }
            public string AssemblyPath { get; }
            public int AsmInstanceCount { get; }
            public int SameStemPartCount { get; }
            /// <summary>名称魔术倍数（无则为 1）；多路径同 stem 时取各路径加权后的等效倍数。</summary>
            public int NameMagicMultiplier { get; }
            /// <summary>装配体实例按魔术倍数加权后的套数（未加同名零件）。</summary>
            public int AsmWeightedSetCount { get; }
            public int EffectiveSetCount => AsmWeightedSetCount + SameStemPartCount;
            public bool NeedsScale => AsmInstanceCount > 0 && EffectiveSetCount != AsmInstanceCount;

            public WholeMachineProxySetScale(
                string stem,
                string assemblyPath,
                int asmInstanceCount,
                int sameStemPartCount,
                int asmWeightedSetCount,
                int nameMagicMultiplier)
            {
                Stem = stem ?? string.Empty;
                AssemblyPath = assemblyPath ?? string.Empty;
                AsmInstanceCount = Math.Max(0, asmInstanceCount);
                SameStemPartCount = Math.Max(0, sameStemPartCount);
                AsmWeightedSetCount = Math.Max(AsmInstanceCount, asmWeightedSetCount);
                NameMagicMultiplier = Math.Max(1, nameMagicMultiplier);
            }

            public int ScaleQuantity(int quantity)
            {
                if (!NeedsScale || quantity <= 0 || AsmInstanceCount <= 0)
                {
                    return quantity;
                }

                return (int)((long)quantity * EffectiveSetCount / AsmInstanceCount);
            }
        }

        /// <summary>
        /// 扫描全树：已标整机或文件名带数量魔术串的 .sldasm 实例数 + 同名 .sldprt 实例数（同名零件视为额外套数）；
        /// 名称含 <c>(总共下N台per)</c>（兼容省略「下」）时装配体套数按 N 加权（不要求标注整机）。匹配前去掉魔术串。
        /// </summary>
        private static Dictionary<string, WholeMachineProxySetScale> BuildWholeMachineProxySetScaleByStem(
            AssemblyDoc parentAssembly,
            SldWorks? swApp)
        {
            var result = new Dictionary<string, WholeMachineProxySetScale>(StringComparer.OrdinalIgnoreCase);
            if (parentAssembly == null)
            {
                return result;
            }

            object[]? allComponents = parentAssembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return result;
            }

            // cleanStem → path → (instanceCount, magic)
            var asmInfoByCleanStem = new Dictionary<string, Dictionary<string, (int Count, int Magic)>>(StringComparer.OrdinalIgnoreCase);
            var asmPathByCleanStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var prtCountByCleanStem = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 comp || IsComponentEffectivelySuppressed(comp))
                {
                    continue;
                }

                string path = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                string pathKey;
                try
                {
                    pathKey = Path.GetFullPath(path);
                }
                catch
                {
                    pathKey = path;
                }

                string rawStem = Path.GetFileNameWithoutExtension(pathKey)?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(rawStem))
                {
                    continue;
                }

                TryParseWholeMachineNameMagicQuantity(rawStem, out int magic, out string cleanStem);
                if (magic > 1)
                {
                    Console.WriteLine(
                        $"[整机套数] 文件名识别到数量魔术串：「{rawStem}」→ 倍数 {magic}（清名「{cleanStem}」）");
                }

                if (string.IsNullOrEmpty(cleanStem))
                {
                    cleanStem = rawStem;
                }

                if (pathKey.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    if (!asmInfoByCleanStem.TryGetValue(cleanStem, out Dictionary<string, (int Count, int Magic)>? byPath))
                    {
                        byPath = new Dictionary<string, (int Count, int Magic)>(StringComparer.OrdinalIgnoreCase);
                        asmInfoByCleanStem[cleanStem] = byPath;
                    }

                    byPath.TryGetValue(pathKey, out (int Count, int Magic) existing);
                    byPath[pathKey] = (existing.Count + 1, Math.Max(1, magic));
                    if (!asmPathByCleanStem.ContainsKey(cleanStem))
                    {
                        asmPathByCleanStem[cleanStem] = pathKey;
                    }
                }
                else if (pathKey.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    prtCountByCleanStem.TryGetValue(cleanStem, out int existingPrt);
                    prtCountByCleanStem[cleanStem] = existingPrt + 1;
                }
            }

            foreach (KeyValuePair<string, string> kv in asmPathByCleanStem)
            {
                string cleanStem = kv.Key;
                string asmPath = kv.Value;
                // 数量放大不要求标注整机：文件名带数量魔术串即可参与；已标整机的继续按原逻辑参与（含同名零件套数）。
                if (!IsWholeMachineAssemblyByPath(swApp, asmPath)
                    && !IsWholeMachineAssemblyComponentPathFallback(parentAssembly, asmPath)
                    && !HasWholeMachineNameMagic(asmPath))
                {
                    continue;
                }

                if (!asmInfoByCleanStem.TryGetValue(cleanStem, out Dictionary<string, (int Count, int Magic)>? byPath)
                    || byPath == null
                    || byPath.Count == 0)
                {
                    continue;
                }

                int asmTotal = 0;
                int asmWeighted = 0;
                int maxMagic = 1;
                foreach (KeyValuePair<string, (int Count, int Magic)> pathKv in byPath)
                {
                    // 仅累计已标整机 / 文件名带数量魔术串的路径（同 cleanStem 下可能混有普通 asm）
                    string path = pathKv.Key;
                    if (!IsWholeMachineAssemblyByPath(swApp, path)
                        && !IsWholeMachineAssemblyComponentPathFallback(parentAssembly, path)
                        && !HasWholeMachineNameMagic(path))
                    {
                        continue;
                    }

                    int c = pathKv.Value.Count;
                    int m = Math.Max(1, pathKv.Value.Magic);
                    asmTotal += c;
                    asmWeighted += c * m;
                    if (m > maxMagic)
                    {
                        maxMagic = m;
                    }
                }

                if (asmTotal <= 0)
                {
                    continue;
                }

                prtCountByCleanStem.TryGetValue(cleanStem, out int prtCount);
                result[cleanStem] = new WholeMachineProxySetScale(
                    cleanStem,
                    asmPath,
                    asmTotal,
                    prtCount,
                    asmWeighted,
                    maxMagic);

                if (prtCount > 0 || maxMagic > 1)
                {
                    Console.WriteLine(
                        $"[整机套数] 「{cleanStem}」装配体 {asmTotal}×魔术加权={asmWeighted} + 同名零件 {prtCount} → 有效套数 {asmWeighted + prtCount}"
                        + (maxMagic > 1 ? $"（名称倍数≤{maxMagic}）" : string.Empty));
                }
            }

            return result;
        }

        /// <summary>无 swApp 时：若树上仍有该路径组件且组件文档标了整机，则视为整机。</summary>
        private static bool IsWholeMachineAssemblyComponentPathFallback(AssemblyDoc parentAssembly, string assemblyFullPath)
        {
            if (parentAssembly == null || string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return false;
            }

            string targetFull;
            try
            {
                targetFull = Path.GetFullPath(assemblyFullPath.Trim());
            }
            catch
            {
                targetFull = assemblyFullPath.Trim();
            }

            object[]? allComponents = parentAssembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return false;
            }

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 comp)
                {
                    continue;
                }

                string path = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                try
                {
                    if (!string.Equals(Path.GetFullPath(path), targetFull, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                catch
                {
                    if (!string.Equals(path, assemblyFullPath.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                return IsWholeMachineAssemblyComponent(comp);
            }

            return false;
        }

        /// <summary>
        /// 统计装配体文件在当前装配体特征树中的实例数（<see cref="AssemblyDoc.GetComponents"/> false = 全树）。
        /// 若目标为已标「整机」的 .sldasm，另计入同 stem 名的未压缩 .sldprt（同名零件视为等价套数）。
        /// </summary>
        private static int CountAssemblyInstancesInParent(AssemblyDoc parentAssembly, string targetAssemblyFullPath)
        {
            if (parentAssembly == null || string.IsNullOrWhiteSpace(targetAssemblyFullPath))
            {
                return 0;
            }

            string targetFull;
            try
            {
                targetFull = Path.GetFullPath(targetAssemblyFullPath.Trim());
            }
            catch
            {
                targetFull = targetAssemblyFullPath.Trim();
            }

            int count = 0;
            object[]? allComponents = parentAssembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return 0;
            }

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 comp)
                {
                    continue;
                }

                string path = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(path)
                    || !(path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                         || path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                try
                {
                    if (string.Equals(Path.GetFullPath(path), targetFull, StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
                catch
                {
                    if (string.Equals(path, targetAssemblyFullPath.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
            }

            // 调用方仅用于整机套数：.sldasm 另计同名未压缩 .sldprt；名称魔术倍数乘到装配体实例上
            if (count > 0 && targetFull.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                string rawStem = Path.GetFileNameWithoutExtension(targetFull)?.Trim() ?? string.Empty;
                TryParseWholeMachineNameMagicQuantity(rawStem, out int magic, out string cleanStem);
                if (string.IsNullOrEmpty(cleanStem))
                {
                    cleanStem = rawStem;
                }

                if (magic > 1)
                {
                    count *= magic;
                }

                if (!string.IsNullOrEmpty(cleanStem))
                {
                    int prtExtra = CountSameStemPartInstancesInParent(parentAssembly, cleanStem);
                    if (prtExtra > 0)
                    {
                        count += prtExtra;
                    }
                }
            }

            return count;
        }

        /// <summary>统计全树中未压缩、文件名（去魔术串后）与 stem 相同的 .sldprt 实例数。</summary>
        private static int CountSameStemPartInstancesInParent(AssemblyDoc parentAssembly, string stemName)
        {
            if (parentAssembly == null || string.IsNullOrWhiteSpace(stemName))
            {
                return 0;
            }

            string stem = StripWholeMachineNameMagicQuantity(stemName.Trim());
            if (string.IsNullOrEmpty(stem))
            {
                stem = stemName.Trim();
            }

            int count = 0;
            object[]? allComponents = parentAssembly.GetComponents(false) as object[];
            if (allComponents == null)
            {
                return 0;
            }

            foreach (object compObj in allComponents)
            {
                if (compObj is not Component2 comp || IsComponentEffectivelySuppressed(comp))
                {
                    continue;
                }

                string path = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(path)
                    || !path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string partStem = GetWholeMachineMatchStemFromPath(path);
                if (string.Equals(partStem, stem, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>按整机同名零件套数放大管件行数量（仅对有整机组的行）。</summary>
        private static List<TubeWholeMachineRow> ApplyWholeMachineProxySetScaleToTubeRows(
            AssemblyDoc? parentAssembly,
            SldWorks? swApp,
            List<TubeWholeMachineRow> rows)
        {
            if (parentAssembly == null || rows == null || rows.Count == 0)
            {
                return rows ?? new List<TubeWholeMachineRow>();
            }

            Dictionary<string, WholeMachineProxySetScale> scales =
                BuildWholeMachineProxySetScaleByStem(parentAssembly, swApp);
            if (scales.Count == 0)
            {
                return rows;
            }

            bool anyScaled = false;
            var scaled = new List<TubeWholeMachineRow>(rows.Count);
            foreach (TubeWholeMachineRow row in rows)
            {
                string group = row.WholeMachineGroup?.Trim() ?? string.Empty;
                int qty = row.Quantity;
                if (!string.IsNullOrEmpty(group)
                    && TryGetWholeMachineProxySetScale(scales, group, out WholeMachineProxySetScale? scale)
                    && scale != null
                    && scale.NeedsScale)
                {
                    int newQty = scale.ScaleQuantity(qty);
                    if (newQty != qty)
                    {
                        anyScaled = true;
                        qty = newQty;
                    }
                }

                scaled.Add(new TubeWholeMachineRow(
                    row.PartName,
                    qty,
                    row.Dimension,
                    row.Category,
                    row.WholeMachineGroup));
            }

            if (anyScaled)
            {
                Console.WriteLine("[方管整机] 已按「同名 sldprt ≡ 整机 sldasm」放大管件数量。");
            }

            return scaled;
        }

        /// <summary>
        /// 将放大后的整机管件数量回写到主 BOM 字典与 SW 表「数量」列，避免主表/整机页不一致。
        /// </summary>
        private static void SyncTubePartCountsFromWholeMachineRows(
            IReadOnlyList<TubeWholeMachineRow>? tubeRows,
            Dictionary<string, int> partCountDict,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            TableAnnotation? swTableAnnotation)
        {
            if (tubeRows == null || tubeRows.Count == 0 || partCountDict == null)
            {
                return;
            }

            var totalsByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (TubeWholeMachineRow row in tubeRows)
            {
                if (string.IsNullOrWhiteSpace(row.PartName) || row.Quantity <= 0)
                {
                    continue;
                }

                string name = row.PartName.Trim();
                totalsByName.TryGetValue(name, out int existing);
                totalsByName[name] = existing + row.Quantity;
            }

            if (totalsByName.Count == 0)
            {
                return;
            }

            bool anyChanged = false;
            foreach (KeyValuePair<string, int> kv in totalsByName)
            {
                if (!partCountDict.TryGetValue(kv.Key, out int oldQty))
                {
                    continue;
                }

                if (oldQty == kv.Value)
                {
                    continue;
                }

                partCountDict[kv.Key] = kv.Value;
                anyChanged = true;
            }

            if (bomPartsForExport != null)
            {
                foreach (BomPartExportInfo info in bomPartsForExport.Values)
                {
                    if (info == null
                        || string.IsNullOrWhiteSpace(info.PartName)
                        || !totalsByName.TryGetValue(info.PartName, out int qty))
                    {
                        continue;
                    }

                    info.Quantity = qty;
                }
            }

            if (swTableAnnotation != null && anyChanged)
            {
                try
                {
                    BomColumnIndices cols = ResolveBomColumnIndicesFromTitles(swTableAnnotation);
                    if (cols.Qty >= 0)
                    {
                        int rowCount = swTableAnnotation.RowCount;
                        for (int i = 1; i < rowCount; i++)
                        {
                            string partName = swTableAnnotation.get_Text(i, cols.PartName)?.Trim() ?? "";
                            if (string.IsNullOrEmpty(partName))
                            {
                                continue;
                            }

                            if (totalsByName.TryGetValue(partName, out int qty))
                            {
                                swTableAnnotation.set_Text(i, cols.Qty, qty.ToString());
                                continue;
                            }

                            // 镜像行名差异（镜向/镜像前缀、^上下文）时按去装饰后的基名匹配
                            string baseName = StripMirrorDecorationFromName(partName);
                            if (!string.IsNullOrEmpty(baseName)
                                && !string.Equals(baseName, partName, StringComparison.OrdinalIgnoreCase)
                                && totalsByName.TryGetValue(baseName, out qty))
                            {
                                swTableAnnotation.set_Text(i, cols.Qty, qty.ToString());
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"SyncTubePartCountsFromWholeMachineRows 写表失败: {ex.Message}");
                }
            }

            if (anyChanged)
            {
                Console.WriteLine($"[方管整机] 已将 {totalsByName.Count} 种管件数量同步回主 BOM（含同名零件套数）。");
            }
        }

        /// <summary>
        /// 方管 STEP「导入 BOM」数量：对归属已标整机、且存在同名 .sldprt 额外套数的管件路径数量就地放大（与方管整机/零件 BOM 同口径）。
        /// Key = 零件全路径；Value = (显示名, 数量)。
        /// </summary>
        public static void ApplyWholeMachineProxySetScaleToPartPathNamedQuantities(
            SldWorks? swApp,
            ModelDoc2? assemblyModel,
            Dictionary<string, (string PartName, int Qty)> pathToInfo)
        {
            if (swApp == null
                || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY
                || pathToInfo == null
                || pathToInfo.Count == 0)
            {
                return;
            }

            if (assemblyModel is not AssemblyDoc parentAssembly)
            {
                return;
            }

            Dictionary<string, WholeMachineProxySetScale> scales =
                BuildWholeMachineProxySetScaleByStem(parentAssembly, swApp);
            if (scales.Count == 0 || !scales.Values.Any(s => s.NeedsScale))
            {
                return;
            }

            if (!TryBuildPartNameToWholeMachineGroupMap(
                    swApp,
                    assemblyModel,
                    out Dictionary<string, string> partToGroup))
            {
                return;
            }

            int scaledKinds = 0;
            foreach (string pathKey in pathToInfo.Keys.ToList())
            {
                (string PartName, int Qty) info = pathToInfo[pathKey];
                string name = info.PartName?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(name))
                {
                    name = Path.GetFileNameWithoutExtension(pathKey)?.Trim() ?? string.Empty;
                }

                if (string.IsNullOrEmpty(name)
                    || !partToGroup.TryGetValue(name, out string? group)
                    || string.IsNullOrWhiteSpace(group)
                    || !TryGetWholeMachineProxySetScale(scales, group, out WholeMachineProxySetScale? scale)
                    || scale == null
                    || !scale.NeedsScale)
                {
                    continue;
                }

                int newQty = scale.ScaleQuantity(info.Qty);
                if (newQty == info.Qty)
                {
                    continue;
                }

                pathToInfo[pathKey] = (info.PartName, newQty);
                scaledKinds++;
            }

            if (scaledKinds > 0)
            {
                Console.WriteLine($"[方管导入BOM] 已按整机同名零件套数放大 {scaledKinds} 种管件数量。");
            }
        }

        /// <summary>
        /// 刷新模型 / 任务窗格：对归属整机的零件数量按同名零件额外套数放大。
        /// </summary>
        private static void ApplyWholeMachineProxySetScaleToTaskPaneRows(
            SldWorks? swApp,
            ModelDoc2? assemblyModel,
            List<TaskPaneBomPartRow>? rows,
            Dictionary<string, BomPartExportInfo>? bomPartsForExport)
        {
            if (assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY
                || rows == null
                || rows.Count == 0)
            {
                return;
            }

            var parentAssembly = assemblyModel as AssemblyDoc;
            if (parentAssembly == null)
            {
                return;
            }

            Dictionary<string, WholeMachineProxySetScale> scales =
                BuildWholeMachineProxySetScaleByStem(parentAssembly, swApp);
            if (scales.Count == 0 || !scales.Values.Any(s => s.NeedsScale))
            {
                return;
            }

            if (!TryBuildPartNameToWholeMachineGroupMap(
                    swApp,
                    assemblyModel,
                    out Dictionary<string, string> partToGroup))
            {
                return;
            }

            int scaledRowCount = 0;
            foreach (TaskPaneBomPartRow row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.PartName))
                {
                    continue;
                }

                if (!partToGroup.TryGetValue(row.PartName.Trim(), out string? group)
                    || string.IsNullOrWhiteSpace(group)
                    || !TryGetWholeMachineProxySetScale(scales, group, out WholeMachineProxySetScale? scale)
                    || scale == null
                    || !scale.NeedsScale)
                {
                    continue;
                }

                if (!int.TryParse(row.Quantity?.Trim(), out int qty) || qty <= 0)
                {
                    continue;
                }

                int newQty = scale.ScaleQuantity(qty);
                if (newQty == qty)
                {
                    continue;
                }

                row.Quantity = newQty.ToString();
                scaledRowCount++;

                if (bomPartsForExport != null)
                {
                    foreach (BomPartExportInfo info in bomPartsForExport.Values)
                    {
                        if (info != null
                            && string.Equals(info.PartName, row.PartName, StringComparison.OrdinalIgnoreCase))
                        {
                            info.Quantity = newQty;
                        }
                    }
                }
            }

            if (scaledRowCount > 0)
            {
                Console.WriteLine($"[刷新模型] 已按整机同名零件套数放大 {scaledRowCount} 行数量。");
            }
        }

        /// <summary>缩进 BOM：零件名 → 所属最内层整机名（无归属则不收录）。</summary>
        private static bool TryBuildPartNameToWholeMachineGroupMap(
            SldWorks? swApp,
            ModelDoc2 assemblyModel,
            out Dictionary<string, string> partToGroup)
        {
            partToGroup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (swApp == null || assemblyModel == null)
            {
                return false;
            }

            string mainAssemblyFullPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            if (!TryReadIndentedBomRowsForPaintExport(
                    swApp,
                    assemblyModel,
                    out List<HierarchicalBomTableRow> bomRows,
                    out Dictionary<string, Component2> componentMap,
                    out Dictionary<string, Component2> assemblyByName,
                    out _))
            {
                return false;
            }

            string assemblyDisplayName = GetAssemblyDisplayName(assemblyModel, mainAssemblyFullPath);
            var wholeMachineStack = new List<(int Indent, string Name)>();

            foreach (HierarchicalBomTableRow bomRow in bomRows)
            {
                while (wholeMachineStack.Count > 0
                    && bomRow.IndentLevel <= wholeMachineStack[wholeMachineStack.Count - 1].Indent)
                {
                    wholeMachineStack.RemoveAt(wholeMachineStack.Count - 1);
                }

                if (IsPaintBomRootAssemblyRow(bomRow, mainAssemblyFullPath, assemblyDisplayName)
                    || !TryResolveComponentForHierarchicalBomRow(
                        bomRow.PartName,
                        bomRow.IsAssembly,
                        componentMap,
                        assemblyByName,
                        out Component2? component)
                    || component == null)
                {
                    continue;
                }

                // 虚拟/镜像组件无磁盘路径时按「镜向/镜像」前缀或「^上下文」反查原始组件路径
                bool resolvedPath = TryResolveBomComponentDiskPath(component, out string partPath);
                if (!resolvedPath)
                {
                    if (TryResolveMirrorOriginalComponent(bomRow.PartName, componentMap, out _, out string mirrorOriginalPath)
                        && !string.IsNullOrWhiteSpace(mirrorOriginalPath))
                    {
                        partPath = mirrorOriginalPath;
                        resolvedPath = true;
                    }
                }

                if (!resolvedPath || ShouldSkipBomComponentBecauseMainAssembly(partPath, mainAssemblyFullPath))
                {
                    continue;
                }

                bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isAsm)
                {
                    continue;
                }

                // 分组标题：已标整机，或文件名带数量魔术串（无需整机标注）
                if (isAsm && (IsWholeMachineAssemblyComponent(component) || HasWholeMachineNameMagic(partPath)))
                {
                    string groupName = ResolveWholeMachineGroupName(bomRow.PartName, partPath, out _);
                    if (!string.IsNullOrWhiteSpace(groupName))
                    {
                        wholeMachineStack.Add((bomRow.IndentLevel, groupName));
                    }

                    continue;
                }

                if (!isPart || wholeMachineStack.Count == 0)
                {
                    continue;
                }

                string partName = bomRow.PartName.Trim();
                if (!string.IsNullOrEmpty(partName))
                {
                    // 同名零件若出现在多个整机下，保留首次归属（数量放大取该组套数）
                    if (!partToGroup.ContainsKey(partName))
                    {
                        partToGroup[partName] = wholeMachineStack[wholeMachineStack.Count - 1].Name;
                    }
                }
            }

            return partToGroup.Count > 0;
        }

        /// <summary>当前装配体显示名（文件名无扩展名，否则用标题）。</summary>
        private static string GetAssemblyDisplayName(ModelDoc2 swModel, string fullPath)
        {
            string? fromPath = string.IsNullOrWhiteSpace(fullPath)
                ? null
                : Path.GetFileNameWithoutExtension(fullPath);
            if (!string.IsNullOrWhiteSpace(fromPath))
            {
                return fromPath.Trim();
            }

            string? title = swModel.GetTitle()?.Trim();
            return string.IsNullOrWhiteSpace(title) ? "装配体" : title;
        }

        /// <summary>读取当前装配体第一级（<see cref="AssemblyDoc.GetComponents"/> 参数 true = 仅顶层，false 会递归全部零件）。</summary>
        private static List<TopLevelBomExportRow> BuildTopLevelBomRowsFromTree(
            AssemblyDoc swAssembly,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            var result = new List<TopLevelBomExportRow>();
            object[]? topComponents = swAssembly.GetComponents(true) as object[];
            if (topComponents == null || topComponents.Length == 0)
            {
                return result;
            }

            var comps = new List<Component2>();
            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 comp)
                {
                    comps.Add(comp);
                }
            }

            if (comps.Count > 1)
            {
                comps.Reverse();
            }

            var nameOrder = new List<string>();
            var qtyByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Component2 comp in comps)
            {
                string name = NormalizeComponentLeafNameForBomMatch(comp.Name2);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string path = comp.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                string ext = Path.GetExtension(path);
                if (!string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                TryRegisterHierarchicalComponentForThumbnail(
                    comp,
                    name,
                    bomPartsForExport,
                    mainAssemblyFullPath);

                if (!qtyByName.ContainsKey(name))
                {
                    nameOrder.Add(name);
                }

                qtyByName.TryGetValue(name, out int existingQty);
                qtyByName[name] = existingQty + 1;
            }

            foreach (string name in nameOrder)
            {
                qtyByName.TryGetValue(name, out int qty);
                result.Add(new TopLevelBomExportRow(name, qty));
            }

            Console.WriteLine($"层级 BOM：装配树顶层 {result.Count} 项（零件+子装配体）。");
            return result;
        }

        /// <summary>仅第一级子装配体（<see cref="GetTopLevelSubAssemblies"/>），不含顶层零件与二级展开。</summary>
        private static List<TopLevelBomExportRow> BuildTopLevelSubAssemblyBomRowsFromTree(
            AssemblyDoc swAssembly,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            var result = new List<TopLevelBomExportRow>();
            List<Component2> topSubAssemblies = GetTopLevelSubAssemblies(swAssembly);
            if (topSubAssemblies.Count == 0)
            {
                return result;
            }

            var nameOrder = new List<string>();
            var qtyByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Component2 comp in topSubAssemblies)
            {
                string name = NormalizeComponentLeafNameForBomMatch(comp.Name2);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                TryRegisterHierarchicalComponentForThumbnail(
                    comp,
                    name,
                    bomPartsForExport,
                    mainAssemblyFullPath);

                if (!qtyByName.ContainsKey(name))
                {
                    nameOrder.Add(name);
                }

                qtyByName.TryGetValue(name, out int existingQty);
                qtyByName[name] = existingQty + 1;
            }

            foreach (string name in nameOrder)
            {
                qtyByName.TryGetValue(name, out int qty);
                result.Add(new TopLevelBomExportRow(name, qty));
            }

            Console.WriteLine($"层级 BOM：仅一级子装配体 {result.Count} 项。");
            return result;
        }

        /// <summary>
        /// 从装配树递归收集 BOM 项：机加件、外购件默认入表；钣金默认规则见 <paramref name="includeStainlessSheetMetal"/>；其余零件/装配体需向量库喷漆标注；未标注子装配体继续向下找零件。
        /// </summary>
        private static List<TopLevelBomExportRow> BuildPaintedDescendantBomRowsFromTree(
            AssemblyDoc swAssembly,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            HashSet<string> paintedNameSet,
            bool includeStainlessSheetMetal = false)
        {
            var nameOrder = new List<string>();
            var qtyByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paintColorByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            object[]? topComponents = swAssembly.GetComponents(true) as object[];
            if (topComponents != null)
            {
                foreach (object compObj in topComponents)
                {
                    if (compObj is Component2 topComp)
                    {
                        CollectPaintedDescendantsFromComponent(
                            topComp,
                            mainAssemblyFullPath,
                            bomPartsForExport,
                            paintedNameSet,
                            nameOrder,
                            qtyByName,
                            paintColorByName,
                            includeStainlessSheetMetal);
                    }
                }
            }

            var result = new List<TopLevelBomExportRow>();
            foreach (string name in nameOrder)
            {
                qtyByName.TryGetValue(name, out int qty);
                paintColorByName.TryGetValue(name, out string? paintColor);
                result.Add(new TopLevelBomExportRow(name, qty, paintColor ?? ""));
            }

            string sheetMetalRule = includeStainlessSheetMetal
                ? "钣金件（含不锈钢）、机加件、外购件默认纳入"
                : "钣金非不锈钢、机加件、外购件默认纳入";
            Console.WriteLine(
                $"层级 BOM：递归 BOM 项 {result.Count} 个（向量库 {paintedNameSet.Count} 个文档名；{sheetMetalRule}）。");
            return result;
        }

        /// <summary>零件 BOM：机加件/外购件均不自动纳入喷漆 BOM；仅非不锈钢钣金件默认纳入，其余需向量库喷漆标注。</summary>
        private static bool IsPartBomAutoIncludeByMachiningOrPurchased(Component2 component)
        {
            // 机加件、外购件均不自动纳入喷漆 BOM
            return false;
        }

        /// <summary>
        /// 喷漆 BOM 名字兜底规则：装配体文件名（不含扩展名）包含下列任一关键字时，默认视为喷漆件。
        /// 仅在「未被人工标注」（即喷漆件向量库中无记录）时生效；命中后不写回向量库，也不覆盖人工标注。
        /// 当前关键字：装配中间杆、前后支撑。
        /// </summary>
        private static readonly string[] DefaultPaintedAssemblyNameKeywords =
        {
            "装配中间杆",
            "前后支撑",
        };

        /// <summary>喷漆 BOM 名字兜底判定：仅对 .sldasm 装配体生效，按文件名子串匹配关键字。</summary>
        private static bool IsDefaultPaintedAssemblyByNameRule(string partPath)
        {
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return false;
            }

            if (!partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string? name = PaintedPartVectorStore.ExtractDocumentNameFromPath(partPath);
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            foreach (string keyword in DefaultPaintedAssemblyNameKeywords)
            {
                if (name.IndexOf(keyword, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 喷漆工艺流程 / 喷漆 BOM：SPCC/冷轧等非不锈钢钣金默认视为喷漆件。
        /// 喷漆 BOM 仅非不锈钢；零件 BOM 可含不锈钢（<paramref name="includeStainlessSheetMetal"/>）。
        /// </summary>
        public static bool IsDefaultPaintSheetMetalPart(
            ModelDoc2 partDoc,
            Component2? component = null,
            bool includeStainlessSheetMetal = false)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            BomPartCategoryResolution category = ComputeBomStylePartCategory(
                partDoc,
                component,
                allowMaterialPropertyWrite: false);
            if (!IsSheetMetalBomCategory(category.Category))
            {
                return false;
            }

            if (includeStainlessSheetMetal)
            {
                return true;
            }

            return !IsStainlessSheetMetalPart(partDoc, component);
        }

        /// <summary>装配树节点：同 <see cref="IsDefaultPaintSheetMetalPart"/>。</summary>
        private static bool IsDefaultPaintPartBySheetMetal(Component2 component, bool includeStainlessSheetMetal = false)
        {
            if (component == null)
            {
                return false;
            }

            ModelDoc2? partDoc = component.GetModelDoc2() as ModelDoc2;
            if (partDoc == null)
            {
                TryResolveLightweightComponentForBomFilter(component);
                partDoc = component.GetModelDoc2() as ModelDoc2;
            }

            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            return IsDefaultPaintSheetMetalPart(partDoc, component, includeStainlessSheetMetal);
        }

        private static bool IsStainlessSheetMetalPart(ModelDoc2 partDoc, Component2? component)
        {
            string materialConfig = component?.ReferencedConfiguration?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(materialConfig))
            {
                materialConfig = "Default";
            }

            var part = (PartDoc)partDoc;
            string materialDataName = string.Empty;
            string materialName = part.GetMaterialPropertyName2(materialConfig, out materialDataName) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(materialName)
                && !string.Equals(materialConfig, "Default", StringComparison.OrdinalIgnoreCase))
            {
                materialName = part.GetMaterialPropertyName2("Default", out materialDataName) ?? string.Empty;
            }

            // 材质名优先；材质数据名（如自定义库名 Custom SUS201 Materials）仅在材质名为空时兜底，
            // 避免自定义材质库文件名含 "SUS" 把 45 号钢等碳钢误判为不锈钢。
            if (IsStainlessMaterial(materialName))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(materialName) && IsStainlessMaterial(materialDataName))
            {
                return true;
            }

            return false;
        }

        /// <summary>BOM「材质」列：仅区分铁 / 不锈钢，可附带板厚（mm）。</summary>
        public static string ResolveNewDrwMaterialDisplay(ModelDoc2 partDoc)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return string.Empty;
            }

            var part = (PartDoc)partDoc;
            string configName = partDoc.ConfigurationManager?.ActiveConfiguration?.Name?.Trim() ?? "Default";
            string materialDataName = string.Empty;
            string materialName = part.GetMaterialPropertyName2(configName, out materialDataName) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(materialName)
                && !string.Equals(configName, "Default", StringComparison.OrdinalIgnoreCase))
            {
                materialName = part.GetMaterialPropertyName2("Default", out materialDataName) ?? string.Empty;
            }

            string materialText = string.IsNullOrWhiteSpace(materialName) ? materialDataName : materialName;
            string prefix;
            if (Is430Material(materialText))
            {
                prefix = "430不锈钢 ";
            }
            else if (Is304Material(materialText))
            {
                prefix = "304不锈钢 ";
            }
            else if (IsStainlessMaterial(materialText))
            {
                prefix = "SUS201 ";
            }
            else
            {
                prefix = "SPPC ";
            }

            double thicknessMm = get_thickness.run(partDoc);
            return thicknessMm > 0.1
                ? prefix + FormatDimension(thicknessMm)
                : prefix.Trim();
        }

        private static string ResolveSheetMetalBomMaterialDisplay(
            ModelDoc2 partDoc,
            Component2? component,
            double thicknessMm,
            bool isSheetMetal)
        {
            if (partDoc == null)
            {
                return "";
            }

            string rawMaterial = ResolveSheetMetalBomMaterialSourceText(partDoc, component, thicknessMm, isSheetMetal);
            bool isStainless = IsStainlessSheetMetalPart(partDoc, component);
            if (!isStainless && !string.IsNullOrWhiteSpace(rawMaterial))
            {
                isStainless = IsStainlessMaterial(rawMaterial);
            }

            double displayThickness = thicknessMm;
            if (displayThickness <= 0 && TryParseThicknessFromMaterialText(rawMaterial, out double parsedThickness))
            {
                displayThickness = parsedThickness;
            }

            return FormatSimplifiedBomMaterialDisplay(isStainless, displayThickness);
        }

        private static string ResolveSheetMetalBomMaterialSourceText(
            ModelDoc2 partDoc,
            Component2? component,
            double thicknessMm,
            bool isSheetMetal)
        {
            string materialConfig = component?.ReferencedConfiguration?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(materialConfig))
            {
                materialConfig = "Default";
            }

            if (partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                var part = (PartDoc)partDoc;
                string materialDataName = string.Empty;
                string materialName = part.GetMaterialPropertyName2(materialConfig, out materialDataName) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(materialName)
                    && !string.Equals(materialConfig, "Default", StringComparison.OrdinalIgnoreCase))
                {
                    materialName = part.GetMaterialPropertyName2("Default", out materialDataName) ?? string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(materialName))
                {
                    return materialName.Trim();
                }

                if (!string.IsNullOrWhiteSpace(materialDataName))
                {
                    return materialDataName.Trim();
                }
            }

            if (isSheetMetal && thicknessMm > 0)
            {
                bool stainless = IsStainlessSheetMetalPart(partDoc, component);
                return (stainless ? "SUS " : "SPPC ") + thicknessMm.ToString("F2");
            }

            return "";
        }

        private static bool TryParseThicknessFromMaterialText(string? rawMaterial, out double thicknessMm)
        {
            thicknessMm = 0;
            if (string.IsNullOrWhiteSpace(rawMaterial))
            {
                return false;
            }

            string text = rawMaterial.Trim();
            int tEq = text.IndexOf("T=", StringComparison.OrdinalIgnoreCase);
            if (tEq >= 0 && tEq + 2 < text.Length)
            {
                if (CutListProperties.TryParseNumeric(text.Substring(tEq + 2), out thicknessMm) && thicknessMm > 0.1)
                {
                    return true;
                }
            }

            string[] parts = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                if (CutListProperties.TryParseNumeric(parts[i], out thicknessMm) && thicknessMm > 0.1)
                {
                    return true;
                }
            }

            return false;
        }

        private static string FormatSimplifiedBomMaterialDisplay(bool isStainless, double thicknessMm)
        {
            string kind = isStainless ? "不锈钢" : "铁";
            if (thicknessMm > 0)
            {
                return kind + " " + FormatDimension(thicknessMm);
            }

            return kind;
        }

        private static bool TryResolveBomComponentDiskPath(Component2 component, out string partPath)
        {
            partPath = component.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(partPath))
            {
                TryResolveLightweightComponentForBomFilter(component);
                partPath = (component.GetModelDoc2() as ModelDoc2)?.GetPathName()?.Trim() ?? string.Empty;
            }

            return !string.IsNullOrEmpty(partPath);
        }

        /// <summary>
        /// 按「镜向/镜像」前缀或「^上下文」从 BOM 行名反查原始组件。
        /// 虚拟镜像组件（无磁盘路径）用原始组件的路径做分类与整机数量放大，保证镜像方管也参与。
        /// </summary>
        private static bool TryResolveMirrorOriginalComponent(
            string rowName,
            Dictionary<string, Component2> componentMap,
            out Component2 originalComponent,
            out string originalPath)
        {
            originalComponent = null;
            originalPath = string.Empty;
            if (string.IsNullOrWhiteSpace(rowName) || componentMap == null)
            {
                return false;
            }

            string name = rowName.Trim();
            string[] mirrorPrefixes = { "镜向", "镜像" };
            foreach (string prefix in mirrorPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && name.Length > prefix.Length)
                {
                    name = name.Substring(prefix.Length).TrimStart();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            int caretIndex = name.IndexOf('^');
            if (caretIndex > 0)
            {
                name = name.Substring(0, caretIndex);
            }

            if (string.IsNullOrWhiteSpace(name)
                || !componentMap.TryGetValue(name, out Component2? comp)
                || comp == null)
            {
                return false;
            }

            originalComponent = comp;
            TryResolveBomComponentDiskPath(comp, out originalPath);
            return true;
        }

        /// <summary>去掉「镜向/镜像」前缀与「^上下文」后的基名（镜像行名匹配用）。</summary>
        private static string StripMirrorDecorationFromName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            string result = name.Trim();
            string[] mirrorPrefixes = { "镜向", "镜像" };
            foreach (string prefix in mirrorPrefixes)
            {
                if (result.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && result.Length > prefix.Length)
                {
                    result = result.Substring(prefix.Length).TrimStart();
                    break;
                }
            }

            int caretIndex = result.IndexOf('^');
            if (caretIndex > 0)
            {
                result = result.Substring(0, caretIndex);
            }

            return result.Trim();
        }

        /// <summary>BOM 行名是否为镜像行（「镜向/镜像」前缀或「^上下文」）。</summary>
        private static bool IsMirrorBomRowName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string trimmed = name.Trim();
            return trimmed.StartsWith("镜向", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("镜像", StringComparison.OrdinalIgnoreCase)
                || trimmed.IndexOf('^') > 0;
        }

        /// <summary>
        /// 镜像组件解析不到时弹窗提示：可能镜像引用的原始零件名称已修改或已从装配体删除。
        /// 同一名称只弹一次，避免批量导出时刷屏。
        /// </summary>
        private static void WarnMirrorComponentNotFound(
            SldWorks swApp,
            string mirrorRowName,
            ISet<string>? warnedNames)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(mirrorRowName))
            {
                return;
            }

            if (warnedNames != null
                && !warnedNames.Add(mirrorRowName.Trim()))
            {
                return;
            }

            string message =
                $"未找到镜像组件「{mirrorRowName}」，该行已跳过。\r\n\r\n"
                + "可能原因：镜像引用的原始零件名称已修改，或原始零件已从装配体中删除。\r\n"
                + "请检查该镜像的引用关系（重新镜像或修正名称）后，再重新导出 BOM。";
            try
            {
                swApp.SendMsgToUser(message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WarnMirrorComponentNotFound: {ex.Message}");
            }
        }

        /// <summary>
        /// 在镜像零件文档的特征树中查找「显示来源零件」的特征：特征名去掉「镜向/镜像」前缀与「^上下文」后
        /// 与 <paramref name="expectedBase"/> 相同即视为该镜像的来源零件基名。
        /// </summary>
        private static string TryGetMirrorSourceStemFromDoc(ModelDoc2? doc, string expectedBase)
        {
            if (doc == null || string.IsNullOrWhiteSpace(expectedBase))
            {
                return string.Empty;
            }

            try
            {
                Feature? feat = doc.FirstFeature() as Feature;
                while (feat != null)
                {
                    string featName = feat.Name ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(featName))
                    {
                        string stripped = StripMirrorDecorationFromName(featName);
                        if (string.Equals(stripped, expectedBase, StringComparison.OrdinalIgnoreCase))
                        {
                            return stripped;
                        }
                    }

                    feat = feat.GetNextFeature() as Feature;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetMirrorSourceStemFromDoc: {ex.Message}");
            }

            return string.Empty;
        }

        /// <summary>
        /// 镜像行所有匹配都失败时：扫描装配树中各组件文档的镜像特征，找到来源名与行基名一致的镜像组件，
        /// 将其实例改名为「镜向+来源名」（与 BOM 行名一致），重新注册组件映射后返回该组件。
        /// </summary>
        private static bool TryRenameMirrorComponentToMatchRow(
            SldWorks swApp,
            string rowName,
            Dictionary<string, Component2> componentMap,
            out Component2? component)
        {
            component = null;
            if (swApp == null || string.IsNullOrWhiteSpace(rowName) || componentMap == null)
            {
                return false;
            }

            string rowBase = StripMirrorDecorationFromName(rowName);
            if (string.IsNullOrEmpty(rowBase))
            {
                return false;
            }

            // 1) 找到来源名与行基名一致的镜像组件
            Component2? mirrorComponent = null;
            string mirrorSourceStem = string.Empty;
            var seen = new HashSet<Component2>();
            foreach (KeyValuePair<string, Component2> kv in componentMap)
            {
                Component2? comp = kv.Value;
                if (comp == null || !seen.Add(comp))
                {
                    continue;
                }

                TryResolveLightweightComponentForBomFilter(comp);
                ModelDoc2? doc = comp.GetModelDoc2() as ModelDoc2;
                if (doc == null || doc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    continue;
                }

                string sourceStem = TryGetMirrorSourceStemFromDoc(doc, rowBase);
                if (string.IsNullOrEmpty(sourceStem))
                {
                    continue;
                }

                mirrorComponent = comp;
                mirrorSourceStem = sourceStem;
                break;
            }

            if (mirrorComponent == null || string.IsNullOrEmpty(mirrorSourceStem))
            {
                return false;
            }

            // 2) 目标实例名 = 「镜向」+ 来源基名（与 BOM 行名一致）
            string newName = "镜向" + mirrorSourceStem;
            if (string.Equals(newName, rowName, StringComparison.OrdinalIgnoreCase))
            {
                // 名字已经一致仍解析失败（如轻量化未刷新），直接按组件返回
                component = mirrorComponent;
                return true;
            }

            if (!TryRenameComponentInstance(swApp, mirrorComponent, newName, out string renameErr))
            {
                Debug.WriteLine($"TryRenameMirrorComponentToMatchRow: {renameErr}");
                return false;
            }

            // 3) 以新实例名重新注册映射，并返回组件
            RegisterComponentForBomMap(componentMap, mirrorComponent, null);
            Console.WriteLine($"镜像组件已按来源零件改名: '{rowName}' → '{newName}'");
            component = componentMap.TryGetValue(newName, out Component2? renamed) && renamed != null
                ? renamed
                : mirrorComponent;
            return true;
        }

        /// <summary>重命名组件实例：在组件直接所属装配体中选中组件，临时关闭 swExtRefUpdateCompNames 后设置 Name2。</summary>
        private static bool TryRenameComponentInstance(
            SldWorks swApp,
            Component2 component,
            string newName,
            out string errorInfo)
        {
            errorInfo = string.Empty;
            if (swApp == null || component == null || string.IsNullOrWhiteSpace(newName))
            {
                errorInfo = "参数为空";
                return false;
            }

            ModelDoc2? activeBefore = swApp.ActiveDoc as ModelDoc2;
            try
            {
                ModelDoc2? owningAssembly = null;
                try
                {
                    Component2? parent = component.GetParent();
                    owningAssembly = parent?.GetModelDoc2() as ModelDoc2;
                }
                catch
                {
                    owningAssembly = null;
                }

                owningAssembly ??= activeBefore;
                if (owningAssembly == null || owningAssembly.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    errorInfo = "无法定位镜像组件所属装配体";
                    return false;
                }

                int activateErrors = 0;
                string title = owningAssembly.GetTitle() ?? string.Empty;
                if (title.Length > 0)
                {
                    swApp.ActivateDoc3(
                        title,
                        true,
                        (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                        ref activateErrors);
                }

                bool previousUpdateComponentNames = swApp.GetUserPreferenceToggle(
                    (int)swUserPreferenceToggle_e.swExtRefUpdateCompNames);
                try
                {
                    if (previousUpdateComponentNames)
                    {
                        swApp.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swExtRefUpdateCompNames,
                            false);
                    }

                    owningAssembly.ClearSelection2(true);
                    if (!component.Select4(false, null, false))
                    {
                        errorInfo = "无法选中镜像组件";
                        return false;
                    }

                    component.Name2 = newName;
                    string applied = component.Name2?.Trim() ?? string.Empty;
                    if (applied.IndexOf(newName, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        errorInfo = $"改名后读取为「{applied}」，与目标「{newName}」不符";
                        return false;
                    }

                    return true;
                }
                finally
                {
                    if (previousUpdateComponentNames)
                    {
                        swApp.SetUserPreferenceToggle(
                            (int)swUserPreferenceToggle_e.swExtRefUpdateCompNames,
                            true);
                    }
                }
            }
            catch (Exception ex)
            {
                errorInfo = ex.Message;
                return false;
            }
            finally
            {
                RestoreActiveDocument(swApp, activeBefore);
            }
        }

        private static void RestoreActiveDocument(SldWorks swApp, ModelDoc2? activeBefore)
        {
            if (activeBefore == null || swApp == null)
            {
                return;
            }

            try
            {
                int restoreErr = 0;
                swApp.ActivateDoc3(
                    activeBefore.GetTitle() ?? "",
                    true,
                    (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                    ref restoreErr);
            }
            catch (Exception exRestore)
            {
                Debug.WriteLine($"恢复活动文档失败: {exRestore.Message}");
            }
        }

        private static bool ShouldSkipBomComponentBecauseMainAssembly(string partPath, string mainAssemblyFullPath)
        {
            if (string.IsNullOrWhiteSpace(mainAssemblyFullPath))
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(partPath),
                    Path.GetFullPath(mainAssemblyFullPath),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void RegisterTopLevelBomRowFromComponent(
            Component2 component,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            List<string> nameOrder,
            Dictionary<string, int> qtyByName,
            Dictionary<string, string> paintColorByName)
        {
            string name = NormalizeComponentLeafNameForBomMatch(component.Name2);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            TryRegisterHierarchicalComponentForThumbnail(
                component,
                name,
                bomPartsForExport,
                mainAssemblyFullPath);

            if (!qtyByName.ContainsKey(name))
            {
                nameOrder.Add(name);
                string paintColor = TryGetPaintColorFromComponent(component);
                if (!string.IsNullOrEmpty(paintColor))
                {
                    paintColorByName[name] = paintColor;
                }
            }

            qtyByName.TryGetValue(name, out int existingQty);
            qtyByName[name] = existingQty + 1;
        }

        private static void CollectPaintedDescendantsFromComponent(
            Component2 component,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            HashSet<string> paintedNameSet,
            List<string> nameOrder,
            Dictionary<string, int> qtyByName,
            Dictionary<string, string> paintColorByName,
            bool includeStainlessSheetMetal = false)
        {
            if (component == null)
            {
                return;
            }

            if (IsComponentEffectivelySuppressed(component))
            {
                return;
            }

            if (!TryResolveBomComponentDiskPath(component, out string partPath))
            {
                return;
            }

            if (ShouldSkipBomComponentBecauseMainAssembly(partPath, mainAssemblyFullPath))
            {
                return;
            }

            bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isAsm)
            {
                return;
            }

            // 同时含「不锈钢」与「焊接」：整支跳过（不入喷漆表、不递归子件），优先于向量库标注。
            if (isAsm && IsStainlessWeldmentAssemblyBomUnit(component, partPath))
            {
                return;
            }

            if (isAsm && IsMachiningAnnotatedWeldmentAssembly(component, null, partPath))
            {
                return;
            }

            bool isPainted = PaintedPartVectorStore.IsFileMarkedAsPainted(partPath, paintedNameSet);
            if (!isPainted && isPart)
            {
                isPainted = IsDefaultPaintPartBySheetMetal(component, includeStainlessSheetMetal)
                    || IsPartBomAutoIncludeByMachiningOrPurchased(component);
            }
            if (!isPainted && isAsm)
            {
                // 名字兜底：装配中间杆/前后支撑；名称带「焊接」（不含不锈钢焊接件）整件一行（不写回向量库）。
                isPainted = IsDefaultPaintedAssemblyByNameRule(partPath)
                    || IsPaintBomWeldmentAssemblyUnit(component, partPath);
            }

            if (isPainted)
            {
                RegisterTopLevelBomRowFromComponent(
                    component,
                    mainAssemblyFullPath,
                    bomPartsForExport,
                    nameOrder,
                    qtyByName,
                    paintColorByName);
                return;
            }

            if (!isAsm)
            {
                return;
            }

            TryResolveLightweightComponentForBomFilter(component);
            object[]? children = component.GetChildren() as object[];
            if (children == null)
            {
                return;
            }

            foreach (object childObj in children)
            {
                if (childObj is Component2 childComp)
                {
                    CollectPaintedDescendantsFromComponent(
                        childComp,
                        mainAssemblyFullPath,
                        bomPartsForExport,
                        paintedNameSet,
                        nameOrder,
                        qtyByName,
                        paintColorByName,
                        includeStainlessSheetMetal);
                }
            }
        }

        private static string MakePartBomAggregationKey(string wholeMachineGroup, string partName)
        {
            string group = wholeMachineGroup?.Trim() ?? string.Empty;
            string name = partName?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(group) ? name : group + "\0" + name;
        }

        /// <summary>
        /// 缩进 BOM 中子件「数量」相对直接父装配体；祖先装配体套数需连乘（与方管整机 assemblyQtyStack 同口径）。
        /// </summary>
        private static int GetIndentedBomAncestorQuantityMultiplier(List<(int Indent, int Qty)>? assemblyQtyStack)
        {
            int multiplier = 1;
            if (assemblyQtyStack == null || assemblyQtyStack.Count == 0)
            {
                return multiplier;
            }

            foreach ((int _, int qty) in assemblyQtyStack)
            {
                multiplier *= qty > 0 ? qty : 1;
            }

            return multiplier;
        }

        private static void RegisterPartBomRowFromComponent(
            Component2 component,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            List<string> rowOrder,
            Dictionary<string, int> qtyByKey,
            Dictionary<string, string> paintColorByKey,
            string wholeMachineGroup,
            Dictionary<string, string> partWholeMachineBomPathByKey,
            string partWholeMachineBomPath = "")
        {
            string name = NormalizeComponentLeafNameForBomMatch(component.Name2);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            string group = wholeMachineGroup?.Trim() ?? string.Empty;
            string key = MakePartBomAggregationKey(group, name);

            TryRegisterHierarchicalComponentForThumbnail(
                component,
                name,
                bomPartsForExport,
                mainAssemblyFullPath);

            if (!qtyByKey.ContainsKey(key))
            {
                rowOrder.Add(key);
                string paintColor = TryGetPaintColorFromComponent(component);
                if (!string.IsNullOrEmpty(paintColor))
                {
                    paintColorByKey[key] = paintColor;
                }

                if (!string.IsNullOrWhiteSpace(partWholeMachineBomPath))
                {
                    partWholeMachineBomPathByKey[key] = partWholeMachineBomPath;
                }
            }

            qtyByKey.TryGetValue(key, out int existingQty);
            qtyByKey[key] = existingQty + 1;
        }

        /// <summary>
        /// 在 BomWorkflowDatabase 中按零件名查最近的「喷漆单位零件BOM」Excel（可能为空）。
        /// 故意不取「喷漆」等其它类型——那些是喷漆单位目录表，嵌进主零件 BOM 会变成多余的「零件整机*-BOM」目录页。
        /// </summary>
        private static string TryResolvePartWholeMachineBomFromDatabase(string partName)
        {
            if (string.IsNullOrWhiteSpace(partName))
            {
                return "";
            }

            try
            {
                BomWorkflowExportRecord? rec = new BomWorkflowDatabase().FindExportByPartName(
                    partName,
                    exportType: "喷漆单位零件BOM");
                if (rec == null)
                {
                    return "";
                }

                string path = (rec.ExcelPath ?? "").Trim();
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    Console.WriteLine(
                        $"[零件整机] 数据库命中「{partName}」#{rec.Id}（{rec.AssemblyDisplayName}），但 Excel 不存在: {path}");
                    return "";
                }

                // 双保险：文件名仍是 *_喷漆.xlsx 时不当作零件整机明细（历史脏数据 / 类型写错）
                string fileName = Path.GetFileNameWithoutExtension(path) ?? "";
                if (fileName.EndsWith("_喷漆", StringComparison.OrdinalIgnoreCase)
                    && !fileName.EndsWith("_零件BOM", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(
                        $"[零件整机] 跳过「{partName}」#{rec.Id}：路径像喷漆目录表而非零件 BOM → {path}");
                    return "";
                }

                Console.WriteLine(
                    $"[零件整机] 数据库命中「{partName}」#{rec.Id}（{rec.ExportType}）→ {path}");
                return path;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"查询零件整机的 BomWorkflowDatabase 失败({partName}): {ex.Message}");
                return "";
            }
        }

        /// <summary>
        /// 零件 BOM（1063）：全部 .sldprt 纳入；喷漆装配体或外购件装配体只出一行、不展开子零件；未标注子装配体继续向下找。
        /// 遍历时装配体标注「整机」则其下零件归属该整机段。
        /// </summary>
        private static List<TopLevelBomExportRow> BuildPartBomDescendantRowsFromTree(
            AssemblyDoc swAssembly,
            SldWorks? swApp,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            HashSet<string> paintedNameSet,
            out Dictionary<string, string> wholeMachineGroupToAssemblyPath)
        {
            var rowOrder = new List<string>();
            var qtyByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paintColorByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var partWholeMachineBomPathByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            wholeMachineGroupToAssemblyPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            object[]? topComponents = swAssembly.GetComponents(true) as object[];
            if (topComponents != null)
            {
                foreach (object compObj in topComponents)
                {
                    if (compObj is Component2 topComp)
                    {
                        CollectPartBomDescendantsFromComponent(
                            topComp,
                            swApp,
                            mainAssemblyFullPath,
                            bomPartsForExport,
                            paintedNameSet,
                            rowOrder,
                            qtyByKey,
                            paintColorByKey,
                            partWholeMachineBomPathByKey,
                            currentWholeMachineGroup: null,
                            wholeMachineGroupToAssemblyPath);
                    }
                }
            }

            var result = new List<TopLevelBomExportRow>();
            foreach (string key in rowOrder)
            {
                qtyByKey.TryGetValue(key, out int qty);
                paintColorByKey.TryGetValue(key, out string? paintColor);
                partWholeMachineBomPathByKey.TryGetValue(key, out string? partWholeMachineBomPath);
                SplitPartBomAggregationKey(key, out string group, out string name);
                result.Add(new TopLevelBomExportRow(
                    name,
                    qty,
                    paintColor ?? "",
                    group,
                    partWholeMachineBomPath ?? ""));
            }

            int wholeMachineGroupCount = wholeMachineGroupToAssemblyPath.Count;
            Console.WriteLine(
                wholeMachineGroupCount > 0
                    ? $"零件 BOM：递归收集 {result.Count} 项，归属 {wholeMachineGroupCount} 个整机段。"
                    : $"零件 BOM：递归收集 {result.Count} 项（全部零件纳入；喷漆/外购装配体不展开子件；向量库 {paintedNameSet.Count} 个文档名）。");
            return result;
        }

        private static void SplitPartBomAggregationKey(string key, out string wholeMachineGroup, out string partName)
        {
            wholeMachineGroup = string.Empty;
            partName = key ?? string.Empty;
            int sep = key?.IndexOf('\0') ?? -1;
            if (sep < 0)
            {
                return;
            }

            wholeMachineGroup = key!.Substring(0, sep);
            partName = key.Substring(sep + 1);
        }

        private static void CollectPartBomDescendantsFromComponent(
            Component2 component,
            SldWorks? swApp,
            string mainAssemblyFullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            HashSet<string> paintedNameSet,
            List<string> rowOrder,
            Dictionary<string, int> qtyByKey,
            Dictionary<string, string> paintColorByKey,
            Dictionary<string, string> partWholeMachineBomPathByKey,
            string? currentWholeMachineGroup,
            Dictionary<string, string> wholeMachineGroupToAssemblyPath)
        {
            if (component == null)
            {
                return;
            }

            if (IsComponentEffectivelySuppressed(component))
            {
                return;
            }

            if (!TryResolveBomComponentDiskPath(component, out string partPath))
            {
                return;
            }

            if (ShouldSkipBomComponentBecauseMainAssembly(partPath, mainAssemblyFullPath))
            {
                return;
            }

            bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isAsm)
            {
                return;
            }

            string? groupForThisNode = currentWholeMachineGroup;
            if (isAsm && (IsWholeMachineAssemblyComponent(component) || HasWholeMachineNameMagic(partPath)))
            {
                string wholeMachineName = NormalizeComponentLeafNameForBomMatch(component.Name2);
                if (!string.IsNullOrWhiteSpace(wholeMachineName))
                {
                    groupForThisNode = wholeMachineName;
                    wholeMachineGroupToAssemblyPath[wholeMachineName] = partPath;
                    // 整机分段不作为零件行，但目录页缩略图需要登记。
                    TryRegisterHierarchicalComponentForThumbnail(
                        component,
                        wholeMachineName,
                        bomPartsForExport,
                        mainAssemblyFullPath);
                }
            }

            string? partWholeMachineBomPath = null;
            if (isPart)
            {
                bool isPartWholeMachine = IsWholeMachineAssemblyComponent(component);
                if (!isPartWholeMachine)
                {
                    // 导出场景下零件可能为轻量未解析 → fallback: 按文件路径直接读 custom prop
                    isPartWholeMachine = IsWholeMachineAssemblyByPath(swApp, partPath);
                }

                if (isPartWholeMachine)
                {
                    string partName = NormalizeComponentLeafNameForBomMatch(component.Name2);
                    if (!string.IsNullOrWhiteSpace(partName))
                    {
                        groupForThisNode = partName;
                        wholeMachineGroupToAssemblyPath[partName] = partPath;
                        partWholeMachineBomPath = TryResolvePartWholeMachineBomFromDatabase(partName);
                    }
                }
            }

            string groupForRows = groupForThisNode?.Trim() ?? string.Empty;

            if (isPart)
            {
                RegisterPartBomRowFromComponent(
                    component,
                    mainAssemblyFullPath,
                    bomPartsForExport,
                    rowOrder,
                    qtyByKey,
                    paintColorByKey,
                    groupForRows,
                    partWholeMachineBomPathByKey,
                    partWholeMachineBomPath ?? "");
                return;
            }

            if (IsPartBomStandaloneAssemblyUnit(component, swApp, partPath, paintedNameSet))
            {
                RegisterPartBomRowFromComponent(
                    component,
                    mainAssemblyFullPath,
                    bomPartsForExport,
                    rowOrder,
                    qtyByKey,
                    paintColorByKey,
                    groupForRows,
                    partWholeMachineBomPathByKey,
                    partWholeMachineBomPath ?? "");
                return;
            }

            TryResolveLightweightComponentForBomFilter(component);
            object[]? children = component.GetChildren() as object[];
            if (children == null)
            {
                return;
            }

            foreach (object childObj in children)
            {
                if (childObj is Component2 childComp)
                {
                    CollectPartBomDescendantsFromComponent(
                        childComp,
                        swApp,
                        mainAssemblyFullPath,
                        bomPartsForExport,
                        paintedNameSet,
                        rowOrder,
                        qtyByKey,
                        paintColorByKey,
                        partWholeMachineBomPathByKey,
                        groupForThisNode,
                        wholeMachineGroupToAssemblyPath);
                }
            }
        }

        /// <summary>
        /// 子装配体 / 焊接件 / 组合件（主 BOM 单行不展开）的内部子项：从该 .sldasm 的直接子组件按零件 BOM 规则扁平收集。
        /// </summary>
        private static List<PaintUnitPartBomRow> BuildInnerPartBomRowsForSubAssembly(
            Component2 subAsmComp,
            SldWorks? swApp,
            string mainAssemblyFullPath,
            HashSet<string> paintedNameSet,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            var rows = new List<PaintUnitPartBomRow>();
            if (subAsmComp == null)
            {
                return rows;
            }

            var rowOrder = new List<string>();
            var qtyByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paintColorByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var partWholeMachineBomPathByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var wholeMachineGroupToAssemblyPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            TryResolveLightweightComponentForBomFilter(subAsmComp);
            object[]? children = subAsmComp.GetChildren() as object[];
            if (children == null || children.Length == 0)
            {
                return rows;
            }

            foreach (object childObj in children)
            {
                if (childObj is not Component2 childComp)
                {
                    continue;
                }

                CollectPartBomDescendantsFromComponent(
                    childComp,
                    swApp,
                    mainAssemblyFullPath,
                    bomPartsForExport,
                    paintedNameSet,
                    rowOrder,
                    qtyByKey,
                    paintColorByKey,
                    partWholeMachineBomPathByKey,
                    currentWholeMachineGroup: null,
                    wholeMachineGroupToAssemblyPath);
            }

            Dictionary<string, Component2> componentMap = BuildComponentMapForBomMatch((AssemblyDoc)subAsmComp.GetModelDoc2());
            foreach (string key in rowOrder)
            {
                qtyByKey.TryGetValue(key, out int qty);
                paintColorByKey.TryGetValue(key, out string? paintColor);
                SplitPartBomAggregationKey(key, out _, out string name);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (!componentMap.TryGetValue(name, out Component2? unitComp) || unitComp == null)
                {
                    rows.Add(new PaintUnitPartBomRow(
                        name,
                        qty > 0 ? qty : 1,
                        "",
                        "",
                        "",
                        "",
                        paintColor ?? ""));
                    continue;
                }

                var unit = new TopLevelBomExportRow(name, qty > 0 ? qty : 1, paintColor ?? "");
                if (TryBuildPaintUnitPartBomRow(
                        unit,
                        unitComp,
                        swApp,
                        paintedNameSet,
                        bomPartsForExport,
                        componentMap,
                        mainAssemblyFullPath,
                        true,
                        out PaintUnitPartBomRow innerRow))
                {
                    rows.Add(innerRow);
                }
            }

            return rows;
        }

        /// <summary>读取 SolidWorks 缩进 BOM 表；仅按 BOM 行处理，不调用 GetChildren 递归装配树。</summary>
        private static bool TryReadIndentedBomRowsForPaintExport(
            SldWorks swApp,
            ModelDoc2 swModel,
            out List<HierarchicalBomTableRow> rows,
            out Dictionary<string, Component2> componentMap,
            out string? failureReason)
            => TryReadIndentedBomRowsForPaintExport(
                swApp,
                swModel,
                out rows,
                out componentMap,
                out _,
                out failureReason);

        /// <summary>读取缩进 BOM；额外返回装配体旁路索引（同名零件不会覆盖）。</summary>
        private static bool TryReadIndentedBomRowsForPaintExport(
            SldWorks swApp,
            ModelDoc2 swModel,
            out List<HierarchicalBomTableRow> rows,
            out Dictionary<string, Component2> componentMap,
            out Dictionary<string, Component2> assemblyByName,
            out string? failureReason)
        {
            rows = new List<HierarchicalBomTableRow>();
            componentMap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            assemblyByName = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            failureReason = null;

            string? template = ResolveBomTableTemplatePath();
            if (string.IsNullOrEmpty(template))
            {
                failureReason = "未找到 bom-standard.sldbomtbt 模板文件。";
                return false;
            }

            try
            {
                string configuration = swApp.GetActiveConfigurationName(swModel.GetPathName());
                ClearSelectionBeforeBomInsert(swModel);
                BomTableAnnotation? bomAnnotation = (BomTableAnnotation)swModel.Extension.InsertBomTable3(
                    template,
                    0,
                    0,
                    (int)swBomType_e.swBomType_Indented,
                    configuration,
                    true,
                    (int)swNumberingType_e.swNumberingType_Detailed,
                    false);
                if (bomAnnotation == null)
                {
                    failureReason = $"无法插入缩进 BOM 表（模板：{template}）。";
                    return false;
                }

                PumpStaMessagesIfHosted();
                TableAnnotation table = (TableAnnotation)bomAnnotation;
                int rowCount = table.RowCount;
                var itemNumbersByRow = new Dictionary<int, string>();
                CaptureBomItemNumbersByRow(table, rowCount, itemNumbersByRow);
                TryDeleteBomDescriptionColumn(table, swModel);
                TryDeleteBomItemNumberColumn(table, swModel);

                componentMap = BuildComponentMapForBomMatch((AssemblyDoc)swModel, out assemblyByName);
                BomColumnIndices bomCols = ResolveBomColumnIndicesFromTitles(table);
                rows = CollectHierarchicalBomTableRows(
                    table,
                    bomCols,
                    rowCount,
                    itemNumbersByRow,
                    componentMap,
                    assemblyByName);

                if (rows.Count == 0)
                {
                    failureReason = "缩进 BOM 表无有效数据行。";
                    return false;
                }

                Console.WriteLine($"喷漆 BOM：已从 SW 缩进 BOM 表读取 {rows.Count} 行（非装配树递归）。");
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                Debug.WriteLine($"TryReadIndentedBomRowsForPaintExport: {ex.Message}");
                return false;
            }
        }

        private static bool IsPaintBomRootAssemblyRow(
            HierarchicalBomTableRow row,
            string assemblyFullPath,
            string assemblyDisplayName)
        {
            string partName = row.PartName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(partName))
            {
                return true;
            }

            string fileName = Path.GetFileNameWithoutExtension(assemblyFullPath) ?? string.Empty;
            return string.Equals(partName, assemblyDisplayName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(partName, fileName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 1045：按缩进 BOM 表筛选喷漆件；已标注喷漆装配体保留一行并跳过其 BOM 子项；
        /// 标为「整机」的子装配体作为分组；非喷漆中间装配体压入套数栈，子件数量按祖先装配体套数连乘后按零件名合并；镜向钣金件也视为喷漆件。
        /// </summary>
        private static bool TryCollectPaintedBomRowsFromBomTable(
            SldWorks swApp,
            ModelDoc2 asmModel,
            string fullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<TopLevelBomExportRow> rows,
            out Dictionary<string, int> wholeMachineSetCountByName)
        {
            rows = new List<TopLevelBomExportRow>();
            wholeMachineSetCountByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (swApp == null)
            {
                return false;
            }

            if (!TryReadIndentedBomRowsForPaintExport(
                    swApp,
                    asmModel,
                    out List<HierarchicalBomTableRow> bomRows,
                    out Dictionary<string, Component2> componentMap,
                    out Dictionary<string, Component2> assemblyByName,
                    out string? failureReason))
            {
                Console.WriteLine($"喷漆 BOM：{failureReason ?? "无法读取缩进 BOM 表。"}");
                return false;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            string assemblyDisplayName = GetAssemblyDisplayName(asmModel, fullPath);
            var wholeMachineStack = new List<(int Indent, string Name)>();
            var assemblyQtyStack = new List<(int Indent, int Qty)>();
            var rowOrder = new List<string>();
            var qtyByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paintColorByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int skipChildrenAtIndent = -1;
            const string MirrorPrefix = "镜向";

            foreach (HierarchicalBomTableRow bomRow in bomRows)
            {
                while (wholeMachineStack.Count > 0
                    && bomRow.IndentLevel <= wholeMachineStack[wholeMachineStack.Count - 1].Indent)
                {
                    wholeMachineStack.RemoveAt(wholeMachineStack.Count - 1);
                }

                while (assemblyQtyStack.Count > 0
                    && bomRow.IndentLevel <= assemblyQtyStack[assemblyQtyStack.Count - 1].Indent)
                {
                    assemblyQtyStack.RemoveAt(assemblyQtyStack.Count - 1);
                }

                if (skipChildrenAtIndent >= 0)
                {
                    if (bomRow.IndentLevel > skipChildrenAtIndent)
                    {
                        continue;
                    }

                    skipChildrenAtIndent = -1;
                }

                if (IsPaintBomRootAssemblyRow(bomRow, fullPath, assemblyDisplayName))
                {
                    continue;
                }

                if (!TryResolveComponentForHierarchicalBomRow(
                        bomRow.PartName,
                        bomRow.IsAssembly,
                        componentMap,
                        assemblyByName,
                        out Component2? component)
                    || component == null
                    || !TryResolveBomComponentDiskPath(component, out string partPath)
                    || ShouldSkipBomComponentBecauseMainAssembly(partPath, fullPath))
                {
                    continue;
                }

                bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isAsm)
                {
                    continue;
                }

                string group = wholeMachineStack.Count > 0
                    ? wholeMachineStack[wholeMachineStack.Count - 1].Name
                    : string.Empty;
                int ancestorMultiplier = GetIndentedBomAncestorQuantityMultiplier(assemblyQtyStack);
                int rowQty = bomRow.Quantity > 0 ? bomRow.Quantity : 1;

                if (isAsm)
                {
                    // 整机分组：已标「整机」，或文件名带数量魔术串（(总共下N台per)，无需整机标注）。
                    if (IsWholeMachineAssemblyComponent(component, swApp, partPath)
                        || HasWholeMachineNameMagic(partPath))
                    {
                        string wholeMachineName = ResolveWholeMachineGroupName(bomRow.PartName, partPath, out _);
                        int effectiveSetCount = rowQty;
                        if (!string.IsNullOrWhiteSpace(wholeMachineName))
                        {
                            wholeMachineStack.Add((bomRow.IndentLevel, wholeMachineName));
                            int machineSetCount = CountAssemblyInstancesInParent(asmModel as AssemblyDoc, partPath);
                            effectiveSetCount = Math.Max(machineSetCount, 1);
                            wholeMachineSetCountByName[wholeMachineName] = effectiveSetCount;
                        }

                        // 整机套数进入祖先连乘栈：子件数量 × 整机套数（含名称魔术倍数与同名零件）。
                        assemblyQtyStack.Add((bomRow.IndentLevel, effectiveSetCount));
                        continue;
                    }

                    // 同时含「不锈钢」与「焊接」：不入喷漆表，并跳过其子项。
                    if (IsStainlessWeldmentAssemblyBomUnit(component, partPath))
                    {
                        skipChildrenAtIndent = bomRow.IndentLevel;
                        continue;
                    }

                    if (IsMachiningAnnotatedWeldmentAssembly(component, swApp, partPath))
                    {
                        skipChildrenAtIndent = bomRow.IndentLevel;
                        continue;
                    }

                    // 已标注喷漆 / 名字兜底喷漆 / 名称带「焊接」（不含不锈钢焊接件）：整件一行并跳过子项。
                    bool isPaintedAsm = PaintedPartVectorStore.IsFileMarkedAsPainted(partPath, paintedNameSet)
                        || IsDefaultPaintedAssemblyByNameRule(partPath)
                        || IsPaintBomWeldmentAssemblyUnit(component, partPath, swApp);
                    if (!isPaintedAsm)
                    {
                        // 非喷漆中间装配体：不导出，但套数参与子件连乘。
                        assemblyQtyStack.Add((bomRow.IndentLevel, rowQty));
                        continue;
                    }

                    string asmName = bomRow.PartName.Trim();
                    string asmKey = MakePartBomAggregationKey(group, asmName);
                    TryRegisterHierarchicalComponentForThumbnail(component, asmName, bomPartsForExport, fullPath);
                    if (!qtyByKey.ContainsKey(asmKey))
                    {
                        rowOrder.Add(asmKey);
                        string color = TryGetPaintColorFromComponent(component);
                        if (!string.IsNullOrEmpty(color))
                        {
                            paintColorByKey[asmKey] = color;
                        }
                    }

                    qtyByKey.TryGetValue(asmKey, out int existingAsmQty);
                    qtyByKey[asmKey] = existingAsmQty + rowQty * ancestorMultiplier;
                    skipChildrenAtIndent = bomRow.IndentLevel;
                    continue;
                }

                string name = bomRow.PartName.Trim();
                bool isPainted = PaintedPartVectorStore.IsFileMarkedAsPainted(partPath, paintedNameSet);
                if (!isPainted)
                {
                    isPainted = IsDefaultPaintPartBySheetMetal(component);
                }
                if (!isPainted && name.StartsWith(MirrorPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string originalName = name.Substring(MirrorPrefix.Length).TrimStart();
                    if (!string.IsNullOrWhiteSpace(originalName)
                        && componentMap.TryGetValue(originalName, out Component2? originalComponent)
                        && originalComponent != null
                        && TryResolveBomComponentDiskPath(originalComponent, out string originalPath))
                    {
                        isPainted = IsPartComponentPainted(originalComponent, originalPath, paintedNameSet);
                    }
                }
                if (!isPainted)
                {
                    continue;
                }

                string key = MakePartBomAggregationKey(group, name);
                TryRegisterHierarchicalComponentForThumbnail(component, name, bomPartsForExport, fullPath);
                if (!qtyByKey.ContainsKey(key))
                {
                    rowOrder.Add(key);
                    string color = TryGetPaintColorFromComponent(component);
                    if (!string.IsNullOrEmpty(color))
                    {
                        paintColorByKey[key] = color;
                    }
                }

                qtyByKey.TryGetValue(key, out int existingQty);
                qtyByKey[key] = existingQty + rowQty * ancestorMultiplier;
            }

            foreach (string key in rowOrder)
            {
                qtyByKey.TryGetValue(key, out int quantity);
                paintColorByKey.TryGetValue(key, out string? color);
                SplitPartBomAggregationKey(key, out string group, out string name);
                rows.Add(new TopLevelBomExportRow(name, quantity > 0 ? quantity : 1, color ?? "", group));
            }

            Console.WriteLine($"=== 层级 BOM：按 SW 缩进 BOM 表筛选出 {rows.Count} 个喷漆单位 ===");
            return rows.Count > 0;
        }

        /// <summary>1063：按缩进 BOM 表收集零件与整件喷漆装配体，不递归 GetChildren。</summary>
        private static bool TryCollectPartBomRowsFromBomTable(
            ModelDoc2 asmModel,
            SldWorks? swApp,
            string fullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<TopLevelBomExportRow> rows,
            out Dictionary<string, string> wholeMachineGroupToAssemblyPath)
        {
            rows = new List<TopLevelBomExportRow>();
            wholeMachineGroupToAssemblyPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<HierarchicalBomTableRow> bomRows = new List<HierarchicalBomTableRow>();
            Dictionary<string, Component2> componentMap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Component2> assemblyByName = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase);
            string? failureReason = null;
            if (asmModel == null
                || asmModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY
                || swApp == null
                || !TryReadIndentedBomRowsForPaintExport(
                    swApp,
                    asmModel,
                    out bomRows,
                    out componentMap,
                    out assemblyByName,
                    out failureReason))
            {
                if (!string.IsNullOrWhiteSpace(failureReason))
                {
                    Console.WriteLine($"零件 BOM：{failureReason}");
                }

                return false;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            string assemblyDisplayName = GetAssemblyDisplayName(asmModel, fullPath);
            var rowOrder = new List<string>();
            var qtyByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var paintColorByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var partWholeMachineBomPathByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var wholeMachineStack = new List<(int Indent, string Name, string Path)>();
            var assemblyQtyStack = new List<(int Indent, int Qty)>();
            int skipChildrenAtIndent = -1;

            // 根装配体自身标了「整机」时，整份零件 BOM 归入该整机分段（备料计算只认 section_name）。
            if (IsWholeMachineAssembly(asmModel) || HasWholeMachineNameMagic(fullPath))
            {
                string rootMachineName = ResolveWholeMachineGroupName(assemblyDisplayName, fullPath, out _);
                if (!string.IsNullOrWhiteSpace(rootMachineName))
                {
                    wholeMachineStack.Add((-1, rootMachineName, fullPath));
                    wholeMachineGroupToAssemblyPath[rootMachineName] = fullPath;
                    Console.WriteLine($"[零件整机] 根装配体已标整机，分段名={rootMachineName}");
                }
            }

            foreach (HierarchicalBomTableRow bomRow in bomRows)
            {
                while (wholeMachineStack.Count > 0
                    && bomRow.IndentLevel <= wholeMachineStack[wholeMachineStack.Count - 1].Indent)
                {
                    wholeMachineStack.RemoveAt(wholeMachineStack.Count - 1);
                }

                while (assemblyQtyStack.Count > 0
                    && bomRow.IndentLevel <= assemblyQtyStack[assemblyQtyStack.Count - 1].Indent)
                {
                    assemblyQtyStack.RemoveAt(assemblyQtyStack.Count - 1);
                }

                if (skipChildrenAtIndent >= 0)
                {
                    if (bomRow.IndentLevel > skipChildrenAtIndent)
                    {
                        continue;
                    }

                    skipChildrenAtIndent = -1;
                }

                if (IsPaintBomRootAssemblyRow(bomRow, fullPath, assemblyDisplayName)
                    || !TryResolveComponentForHierarchicalBomRow(
                        bomRow.PartName,
                        bomRow.IsAssembly,
                        componentMap,
                        assemblyByName,
                        out Component2? component)
                    || component == null
                    || !TryResolveBomComponentDiskPath(component, out string partPath)
                    || ShouldSkipBomComponentBecauseMainAssembly(partPath, fullPath))
                {
                    continue;
                }

                bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isAsm)
                {
                    continue;
                }

                string group = wholeMachineStack.Count > 0
                    ? wholeMachineStack[wholeMachineStack.Count - 1].Name
                    : string.Empty;
                int ancestorMultiplier = GetIndentedBomAncestorQuantityMultiplier(assemblyQtyStack);
                int rowQty = bomRow.Quantity > 0 ? bomRow.Quantity : 1;
                int effectiveQty = rowQty * ancestorMultiplier;

                if (isAsm)
                {
                    // 整机装配体作为分组标题（已标整机，或文件名带数量魔术串）；其余子装配体仅在标注为喷漆/外购/焊接/装配体独立单元时才作为主 BOM 表独立一行，否则子件继续被处理为独立行。
                    if (IsWholeMachineAssemblyComponent(component, swApp, partPath)
                        || HasWholeMachineNameMagic(partPath))
                    {
                        string wholeMachineName = ResolveWholeMachineGroupName(bomRow.PartName, partPath, out _);
                        if (!string.IsNullOrWhiteSpace(wholeMachineName))
                        {
                            wholeMachineStack.Add((bomRow.IndentLevel, wholeMachineName, partPath));
                            wholeMachineGroupToAssemblyPath[wholeMachineName] = partPath;
                            // 整机本身不进入零件行，但目录页需要缩略图，仍登记到补图清单。
                            TryRegisterHierarchicalComponentForThumbnail(
                                component,
                                wholeMachineName,
                                bomPartsForExport,
                                fullPath);
                        }

                        assemblyQtyStack.Add((bomRow.IndentLevel, rowQty));
                        continue;
                    }

                    if (!IsPartBomStandaloneAssemblyUnit(component, swApp, partPath, paintedNameSet))
                    {
                        // 未被标注为独立装配体/焊接件/喷漆装配体：不单独成 BOM 行，套数参与子件连乘。
                        assemblyQtyStack.Add((bomRow.IndentLevel, rowQty));
                        continue;
                    }

                    string key = MakePartBomAggregationKey(group, bomRow.PartName);
                    AddPaintBomAggregationRow(
                        key,
                        bomRow.PartName,
                        effectiveQty,
                        component,
                        bomPartsForExport,
                        fullPath,
                        rowOrder,
                        qtyByKey,
                        paintColorByKey,
                        group,
                        partWholeMachineBomPathByKey,
                        "");
                    skipChildrenAtIndent = bomRow.IndentLevel;
                    continue;
                }

                string partGroup = group;
                string partWholeMachineBomPath = "";
                if (IsWholeMachineAssemblyByPath(swApp, partPath))
                {
                    string partName = bomRow.PartName.Trim();
                    if (!string.IsNullOrWhiteSpace(partName))
                    {
                        partGroup = partName;
                        wholeMachineGroupToAssemblyPath[partName] = partPath;
                        partWholeMachineBomPath = TryResolvePartWholeMachineBomFromDatabase(partName);
                    }
                }

                string rowKey = MakePartBomAggregationKey(partGroup, bomRow.PartName);
                AddPaintBomAggregationRow(
                    rowKey,
                    bomRow.PartName,
                    effectiveQty,
                    component,
                    bomPartsForExport,
                    fullPath,
                    rowOrder,
                    qtyByKey,
                    paintColorByKey,
                    partGroup,
                    partWholeMachineBomPathByKey,
                    partWholeMachineBomPath);
            }

            foreach (string key in rowOrder)
            {
                qtyByKey.TryGetValue(key, out int quantity);
                paintColorByKey.TryGetValue(key, out string? color);
                partWholeMachineBomPathByKey.TryGetValue(key, out string? wholeMachineBomPath);
                SplitPartBomAggregationKey(key, out string group, out string name);
                rows.Add(new TopLevelBomExportRow(
                    name,
                    quantity > 0 ? quantity : 1,
                    color ?? "",
                    group,
                    wholeMachineBomPath ?? ""));
            }

            Console.WriteLine($"=== 零件 BOM：按 SW 缩进 BOM 表收集 {rows.Count} 行（喷漆装配体保留整件） ===");
            return rows.Count > 0;
        }

        private static void AddPaintBomAggregationRow(
            string key,
            string name,
            int quantity,
            Component2 component,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            string mainAssemblyFullPath,
            List<string> rowOrder,
            Dictionary<string, int> qtyByKey,
            Dictionary<string, string> paintColorByKey,
            string wholeMachineGroup,
            Dictionary<string, string> partWholeMachineBomPathByKey,
            string partWholeMachineBomPath)
        {
            name = name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            TryRegisterHierarchicalComponentForThumbnail(
                component,
                name,
                bomPartsForExport,
                mainAssemblyFullPath);

            if (!qtyByKey.ContainsKey(key))
            {
                rowOrder.Add(key);
                string paintColor = TryGetPaintColorFromComponent(component);
                if (!string.IsNullOrEmpty(paintColor))
                {
                    paintColorByKey[key] = paintColor;
                }

                if (!string.IsNullOrWhiteSpace(partWholeMachineBomPath))
                {
                    partWholeMachineBomPathByKey[key] = partWholeMachineBomPath;
                }
            }

            qtyByKey.TryGetValue(key, out int existingQty);
            qtyByKey[key] = existingQty + (quantity > 0 ? quantity : 1);
        }

        /// <summary>旧实现：装配树递归收集零件 BOM 行（保留供其它旧调用，不再用于 1063）。</summary>
        private static bool TryCollectPartBomDescendantRows(
            ModelDoc2 asmModel,
            SldWorks? swApp,
            string fullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<TopLevelBomExportRow> rows,
            out Dictionary<string, string> wholeMachineGroupToAssemblyPath)
        {
            rows = new List<TopLevelBomExportRow>();
            wholeMachineGroupToAssemblyPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (asmModel == null || asmModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();

            rows = BuildPartBomDescendantRowsFromTree(
                (AssemblyDoc)asmModel,
                swApp,
                fullPath,
                bomPartsForExport,
                paintedNameSet,
                out wholeMachineGroupToAssemblyPath);
            if (rows.Count > 0)
            {
                Console.WriteLine("=== 零件 BOM：数据源 = 装配树（全部零件；喷漆/外购装配体不展开子件）===");
                return true;
            }

            rows = new List<TopLevelBomExportRow>();
            return false;
        }

        /// <summary>1045 共用：装配树递归收集喷漆件（钣金非不锈钢默认；装配体仅向量库标注；未标注子装配体继续向下找）。</summary>
        private static bool TryCollectPaintedDescendantBomRows(
            ModelDoc2 asmModel,
            string fullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<TopLevelBomExportRow> rows,
            bool includeStainlessSheetMetal = false)
        {
            rows = new List<TopLevelBomExportRow>();
            if (asmModel == null || asmModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();

            rows = BuildPaintedDescendantBomRowsFromTree(
                (AssemblyDoc)asmModel,
                fullPath,
                bomPartsForExport,
                paintedNameSet,
                includeStainlessSheetMetal);
            if (rows.Count > 0)
            {
                Console.WriteLine("=== 层级 BOM：数据源 = 装配树（递归喷漆件）===");
                return true;
            }

            rows = new List<TopLevelBomExportRow>();
            return false;
        }

        /// <summary>插入 TopLevel BOM 表读取第一级行（失败返回 false）。</summary>
        private static bool TryBuildTopLevelBomRowsFromBomTable(
            SldWorks swApp,
            ModelDoc2 swModel,
            string assemblyDisplayName,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<TopLevelBomExportRow> rows,
            out string? failureReason)
        {
            rows = new List<TopLevelBomExportRow>();
            failureReason = null;

            string? template = ResolveBomTableTemplatePath();
            if (string.IsNullOrEmpty(template))
            {
                failureReason = "未找到 bom-standard.sldbomtbt 模板文件。";
                return false;
            }

            string configuration = swApp.GetActiveConfigurationName(swModel.GetPathName());
            ModelDocExtension ext = swModel.Extension;
            BomTableAnnotation? bomAnnotation = null;
            int topLevelBomType = 3;

            ClearSelectionBeforeBomInsert(swModel);
            int[][] insertCoords = { new[] { 0, 0 }, new[] { 1260, 556 } };
            foreach (int[] xy in insertCoords)
            {
                try
                {
                    bomAnnotation = (BomTableAnnotation)ext.InsertBomTable3(
                        template,
                        xy[0],
                        xy[1],
                        topLevelBomType,
                        configuration,
                        true,
                        (int)swNumberingType_e.swNumberingType_Detailed,
                        false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"InsertBomTable3 TopLevel({xy[0]},{xy[1]}): {ex.Message}");
                }

                if (bomAnnotation != null)
                {
                    break;
                }
            }

            if (bomAnnotation == null)
            {
                failureReason = $"无法插入 TopLevel BOM 表（模板：{template}）。";
                return false;
            }

            PumpStaMessagesIfHosted();
            TableAnnotation table = (TableAnnotation)bomAnnotation;
            int rowCount = table.RowCount;
            TryDeleteBomDescriptionColumn(table, swModel);
            TryDeleteBomItemNumberColumn(table, swModel);
            BomColumnIndices bomCols = ResolveBomColumnIndicesFromTitles(table);
            Dictionary<string, Component2> componentMap = BuildComponentMapForBomMatch((AssemblyDoc)swModel);

            for (int bomRow = 1; bomRow <= rowCount; bomRow++)
            {
                string rawPartName = SafeGetBomCellText(table, bomRow, bomCols.PartName);
                string partName = rawPartName.Trim().Replace("=", "");
                if (string.IsNullOrEmpty(partName) || IsLikelyBomHeaderTitleCell(partName))
                {
                    continue;
                }

                if (string.Equals(partName, assemblyDisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int qty = 0;
                TryReadBomRowQuantity(table, bomCols, bomRow, out qty);
                if (qty <= 0)
                {
                    qty = 1;
                }

                if (componentMap.TryGetValue(partName, out Component2? comp))
                {
                    TryRegisterHierarchicalComponentForThumbnail(
                        comp,
                        partName,
                        bomPartsForExport,
                        swModel.GetPathName());
                }

                rows.Add(new TopLevelBomExportRow(partName, qty));
            }

            if (rows.Count == 0)
            {
                failureReason = "TopLevel BOM 表无有效数据行。";
                return false;
            }

            Console.WriteLine($"层级 BOM：已从 TopLevel BOM 读取 {rows.Count} 行。");
            return true;
        }

        /// <summary>
        /// 装配体层级 BOM：首行当前装配体名称 + BOM 表筛选出的喷漆件行，不递归装配树。
        /// </summary>
        private static int RunHierarchicalAssemblyBomDirectExcel(
            SldWorks swApp,
            ModelDoc2 swModel,
            string fullPath,
            string assemblyDirectory,
            bool exportExcel,
            bool embedThumbnailsInExcel,
            bool taskPaneCollectionMode,
            System.Diagnostics.Stopwatch stopwatch,
            bool includeMaterialPrepQuantity = false,
            bool materialPrepZeroOnly = false)
        {
            long enteredAtMs = stopwatch.ElapsedMilliseconds;
            long dwgScanDoneAtMs;
            long collectDoneAtMs;
            long thumbnailsDoneAtMs;
            long excelDoneAtMs;
            var bomPartsForExport = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
            if (!taskPaneCollectionMode)
            {
                ResetPartListCache();
            }

            string outputRootName = "钣金";
            var drawingSearchRoots = new List<string>
            {
                Path.Combine(assemblyDirectory, outputRootName)
            };

            Dictionary<string, bool> dwgFileCache = ScanDwgFilesForBomExport(drawingSearchRoots);
            dwgScanDoneAtMs = stopwatch.ElapsedMilliseconds;
            Console.WriteLine($"层级 BOM：DWG 预扫描「{outputRootName}」共 {dwgFileCache.Count} 条索引（不逐件解析板厚）。");
            Console.WriteLine($"[BOM耗时] DWG 预扫描：{dwgScanDoneAtMs - enteredAtMs}ms");

            if (!TryCollectPaintedBomRowsFromBomTable(
                    swApp,
                    swModel,
                    fullPath,
                    bomPartsForExport,
                    out List<TopLevelBomExportRow> topRows,
                    out Dictionary<string, int> wholeMachineSetCountByName))
            {
                string msg = "未找到喷漆件子项（钣金非不锈钢件会自动纳入；装配体需标注喷漆件；请确认零件/子装配体已保存到磁盘）。";
                Console.WriteLine(msg);
                swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                return -1;
            }
            collectDoneAtMs = stopwatch.ElapsedMilliseconds;
            Console.WriteLine($"[BOM耗时] 喷漆清单收集：{collectDoneAtMs - dwgScanDoneAtMs}ms（{topRows.Count} 行）");

            if (materialPrepZeroOnly)
            {
                IReadOnlyDictionary<string, int> prepQuantities = LoadManualMaterialPrepQuantities();
                topRows = topRows
                    .Where(row => !prepQuantities.TryGetValue(NormalizeMaterialPrepPartName(row.DisplayName), out int quantity) || quantity == 0)
                    .ToList();
                bomPartsForExport = bomPartsForExport
                    .Where(pair => !prepQuantities.TryGetValue(NormalizeMaterialPrepPartName(pair.Value.PartName), out int quantity) || quantity == 0)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                Console.WriteLine($"[喷漆备料为0 BOM] 已筛选至 {topRows.Count} 行");
            }

            string asmBase = Path.GetFileNameWithoutExtension(fullPath) ?? "assembly";
            string bomExcelDir = Path.Combine(assemblyDirectory, outputRootName);
            Directory.CreateDirectory(bomExcelDir);
            string excelSuffix = includeMaterialPrepQuantity
                ? (materialPrepZeroOnly ? "_备料为0BOM（喷漆版）.xlsx" : "_备料BOM（喷漆版）.xlsx")
                : "_喷漆.xlsx";
            string excelpath = Path.Combine(bomExcelDir, asmBase + excelSuffix);
            bool bomExcelWriteOk = true;
            string containerName = GetAssemblyDisplayName(swModel, fullPath);

            if (exportExcel)
            {
                string? thumbDirForExcel = taskPaneCollectionMode
                    ? null
                    : (embedThumbnailsInExcel
                        ? BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(fullPath)
                        : null);
                if (!taskPaneCollectionMode && embedThumbnailsInExcel)
                {
                    Console.WriteLine("=== 层级 BOM：缺失缩略图用 JPG 缩略图补库，再从库嵌入 Excel ===");
                    EnsureBomThumbnailsInDatabase(swApp, bomPartsForExport.Values, fullPath);
                }
                thumbnailsDoneAtMs = stopwatch.ElapsedMilliseconds;
                Console.WriteLine($"[BOM耗时] 缩略图检查/缺失补图：{thumbnailsDoneAtMs - collectDoneAtMs}ms（候选 {bomPartsForExport.Count} 项）");

                bomExcelWriteOk = TryWriteTopLevelAssemblyBomExcel(
                    swApp,
                    containerName,
                    topRows,
                    excelpath,
                    thumbDirForExcel,
                    bomPartsForExport.Values,
                    dwgFileCache,
                    out string? writeErr,
                    dwgAssemblyDirectory: assemblyDirectory,
                    assemblyFullPath: fullPath,
                    wholeMachineSetCountByName: wholeMachineSetCountByName,
                    includeMaterialPrepQuantity: includeMaterialPrepQuantity);
                excelDoneAtMs = stopwatch.ElapsedMilliseconds;
                Console.WriteLine($"[BOM耗时] Excel 生成写盘：{excelDoneAtMs - thumbnailsDoneAtMs}ms");

                if (!bomExcelWriteOk)
                {
                    string hint = writeErr != null && writeErr.IndexOf("MemoryExtensions", StringComparison.OrdinalIgnoreCase) >= 0
                        ? $"{writeErr}（非内存不足：多为插件目录 System.Memory.dll 版本冲突，请重新编译部署插件并确认与 sw_plugin.dll 同目录）"
                        : writeErr ?? "未知原因";
                    swApp.SendMsgToUser2(
                        $"装配体层级 BOM 导出失败：{hint}",
                        (int)swMessageBoxIcon_e.swMbWarning,
                        (int)swMessageBoxBtn_e.swMbOk);
                }
                else
                {
                    Console.WriteLine($"装配体层级 BOM 已导出：{excelpath}");
                }
            }
            else
            {
                thumbnailsDoneAtMs = collectDoneAtMs;
                excelDoneAtMs = collectDoneAtMs;
            }

            if (!taskPaneCollectionMode)
            {
                SetLastBomParts(new List<BomPartExportInfo>(bomPartsForExport.Values), fullPath);
                _lastTaskPaneCollection = null;
            }

            if (exportExcel && bomExcelWriteOk && File.Exists(excelpath))
            {
                if (!includeMaterialPrepQuantity)
                {
                    BomExportHistoryPublisher.RecordExport(fullPath, "喷漆", excelpath);
                    TryRecordBomWorkflowPaintExport(fullPath, excelpath, containerName, topRows);
                }
                try
                {
                    AssemblyRefreshRecordRecorder.TryRecordFirstRefresh(swApp, swModel, fullPath);
                }
                catch (Exception refreshEx)
                {
                    Console.WriteLine($"[assembly_refresh_records] 喷漆 BOM 导出后登记失败: {refreshEx.Message}");
                }

                Process.Start(new ProcessStartInfo(excelpath) { UseShellExecute = true });
            }

            long finishedAtMs = stopwatch.ElapsedMilliseconds;
            string bomLabel = includeMaterialPrepQuantity ? "备料BOM（喷漆版）" : "喷漆BOM";
            Console.WriteLine(
                $"[{bomLabel}耗时汇总] 前置处理={enteredAtMs}ms；"
                + $"DWG扫描={dwgScanDoneAtMs - enteredAtMs}ms；"
                + $"喷漆清单收集={collectDoneAtMs - dwgScanDoneAtMs}ms；"
                + $"缩略图检查/补图={thumbnailsDoneAtMs - collectDoneAtMs}ms；"
                + $"Excel生成写盘={excelDoneAtMs - thumbnailsDoneAtMs}ms；"
                + $"登记并打开={finishedAtMs - excelDoneAtMs}ms；"
                + $"总计={finishedAtMs}ms");
            Console.WriteLine(
                $"=== 层级 BOM 导出完成，「{containerName}」下 {topRows.Count} 个喷漆件子项，耗时 {finishedAtMs}ms ===");
            return bomExcelWriteOk ? 0 : -1;
        }

        /// <summary>喷漆单位零件 BOM 一行（一行对应喷漆 BOM 一项：零件或喷漆装配体，不展开子件）。</summary>
        private readonly struct PaintUnitPartBomRow
        {
            public string PartName { get; }
            public int Quantity { get; }
            public string Dimension { get; }
            /// <summary>规格尺寸：成品尺寸（零件实体并集 / 装配体文档自身坐标系包围盒），长×宽×高升序。</summary>
            public string SpecDimension { get; }
            public string PaintStatus { get; }
            public string CategoryGroup { get; }
            public string PaintColor { get; }
            /// <summary>所属整机装配体显示名（空 = 未归属整机）。</summary>
            public string WholeMachineGroup { get; }
            /// <summary>仅对“零件整机”行有效：数据库(bom_workflow.db)中同名导出记录的 Excel 路径（空 = 未找到，导出时不加超链接）。</summary>
            public string PartWholeMachineBomPath { get; }
            /// <summary>子装配体磁盘路径（.sldasm）；可展开查看内部子件时为非空。</summary>
            public string PartPath { get; }
            /// <summary>子装配体 / 组合件内部子项（主表不展开，点链接或 UI 展开查看）。</summary>
            public IReadOnlyList<PaintUnitPartBomRow> Children { get; }

            public PaintUnitPartBomRow(
                string partName,
                int quantity,
                string dimension,
                string specDimension,
                string paintStatus,
                string categoryGroup,
                string paintColor = "",
                string wholeMachineGroup = "",
                string partPath = "",
                IReadOnlyList<PaintUnitPartBomRow>? children = null,
                string partWholeMachineBomPath = "")
            {
                PartName = partName ?? "";
                Quantity = quantity;
                Dimension = dimension ?? "";
                SpecDimension = specDimension ?? "";
                PaintStatus = paintStatus ?? "";
                CategoryGroup = categoryGroup ?? "";
                PaintColor = paintColor ?? "";
                WholeMachineGroup = wholeMachineGroup ?? "";
                PartPath = partPath ?? "";
                Children = children ?? Array.Empty<PaintUnitPartBomRow>();
                PartWholeMachineBomPath = partWholeMachineBomPath ?? "";
            }

            public bool HasExpandableChildren => Children != null && Children.Count > 0;
        }

        private sealed class PaintUnitPartBomSection
        {
            public string SectionTitle { get; }
            public int AssemblySetCount { get; }
            /// <summary>整机装配体/零件整机磁盘路径（目录页缩略图用；空 = 无）。</summary>
            public string AssemblyPath { get; }
            public IReadOnlyList<PaintUnitPartBomRow> Rows { get; }

            public PaintUnitPartBomSection(
                string sectionTitle,
                IReadOnlyList<PaintUnitPartBomRow> rows,
                int assemblySetCount = 0,
                string assemblyPath = "")
            {
                SectionTitle = sectionTitle ?? "";
                Rows = rows ?? Array.Empty<PaintUnitPartBomRow>();
                AssemblySetCount = assemblySetCount;
                AssemblyPath = assemblyPath ?? "";
            }
        }

        /// <summary>零件 BOM 分组：钣金 / 方管 / 机加 / 外购；其它类别返回空串。</summary>
        private static string ResolvePaintUnitPartCategoryGroup(string category)
        {
            if (IsSheetMetalBomCategory(category))
            {
                return "钣金";
            }

            if (IsPipePartCategory(category))
            {
                return "方管";
            }

            if (IsMachiningPartCategory(category))
            {
                return "机加";
            }

            if (IsPurchasedPartCategory(category))
            {
                return "外购";
            }

            return "";
        }

        private static bool IsPartComponentPainted(
            Component2 component,
            string partPath,
            HashSet<string> paintedNameSet)
        {
            if (!string.IsNullOrWhiteSpace(partPath)
                && PaintedPartVectorStore.IsFileMarkedAsPainted(partPath, paintedNameSet))
            {
                return true;
            }

            return IsDefaultPaintPartBySheetMetal(component);
        }

        /// <summary>
        /// 喷漆 BOM 一项 → 零件 BOM 一行：喷漆装配体只出装配体本身（缩略图/数量），不展开子零件；独立喷漆零件出该零件。
        /// </summary>
        private static bool TryBuildPaintUnitPartBomRow(
            TopLevelBomExportRow unit,
            Component2 unitComp,
            SldWorks? swApp,
            HashSet<string> paintedNameSet,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            Dictionary<string, Component2> componentMap,
            string mainAssemblyFullPath,
            bool expandSubAssemblyChildren,
            out PaintUnitPartBomRow row)
        {
            row = default;
            string name = unit.DisplayName.Trim();
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            TryRegisterHierarchicalComponentForThumbnail(
                unitComp,
                name,
                bomPartsForExport,
                mainAssemblyFullPath);

            int qty = unit.Quantity > 0 ? unit.Quantity : 1;
            string paintColor = unit.PaintColor ?? "";
            string specDim = "";

            if (IsComponentSubAssembly(unitComp, resolveLightweight: true))
            {
                string asmPath = unitComp.GetPathName()?.Trim() ?? "";
                bool isPainted = !string.IsNullOrWhiteSpace(asmPath)
                    && PaintedPartVectorStore.IsFileMarkedAsPainted(asmPath, paintedNameSet);
                bool isPurchased = IsPurchasedAssemblyBomUnit(unitComp, swApp, asmPath);
                bool isAssemblyUnit = IsMarkedAssemblyBomUnit(unitComp, swApp, asmPath);
                bool isWeldment = IsWeldmentAssemblyBomUnit(unitComp, asmPath);
                // 焊接件 / 喷漆整件 / 外购 / 标注为装配体：单独一行，不收集子件 → 无 Excel/UI 子表。
                bool suppressChildLinks = isPainted || isWeldment || isPurchased || isAssemblyUnit;
                List<PaintUnitPartBomRow> innerRows = expandSubAssemblyChildren && !suppressChildLinks
                    ? BuildInnerPartBomRowsForSubAssembly(
                        unitComp,
                        swApp,
                        mainAssemblyFullPath,
                        paintedNameSet,
                        bomPartsForExport)
                    : new List<PaintUnitPartBomRow>();
                string asmCategoryGroup = (isPainted || isWeldment)
                    ? "焊接件"
                    : (isPurchased ? "外购" : (isAssemblyUnit ? "装配体" : "组合件"));
                specDim = ResolveComponentBoundingBoxDimensionDisplay(unitComp);
                row = new PaintUnitPartBomRow(
                    name,
                    qty,
                    specDim,
                    specDim,
                    isPainted ? "喷漆" : "非喷漆",
                    asmCategoryGroup,
                    paintColor,
                    unit.WholeMachineGroup,
                    asmPath,
                    innerRows,
                    partWholeMachineBomPath: unit.PartWholeMachineBomPath);
                return true;
            }

            TryResolveLightweightComponentForBomFilter(unitComp);
            ModelDoc2? doc = unitComp.GetModelDoc2() as ModelDoc2;
            if (doc == null || doc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            string partPath = doc.GetPathName()?.Trim() ?? unitComp.GetPathName()?.Trim() ?? "";
            Component2 classifyComp = unitComp;
            ModelDoc2 classifyDoc = doc;
            string classifyPartPath = partPath;

            string[] mirrorPrefixes = { "镜向", "镜像" };
            foreach (string prefix in mirrorPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && name.Length > prefix.Length)
                {
                    string originalName = name.Substring(prefix.Length).TrimStart();
                    if (!string.IsNullOrWhiteSpace(originalName)
                        && componentMap.TryGetValue(originalName, out Component2? originalComp)
                        && originalComp != null)
                    {
                        TryResolveLightweightComponentForBomFilter(originalComp);
                        ModelDoc2? originalDoc = originalComp.GetModelDoc2() as ModelDoc2;
                        if (originalDoc != null && originalDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                        {
                            classifyComp = originalComp;
                            classifyDoc = originalDoc;
                            classifyPartPath = originalDoc.GetPathName()?.Trim() ?? originalComp.GetPathName()?.Trim() ?? "";
                        }
                    }

                    break;
                }
            }

            BomPartCategoryResolution catRes = ComputeBomStylePartCategory(
                classifyDoc,
                classifyComp,
                allowMaterialPropertyWrite: false);
            // 自选下料页人工改类别（bom_workflow.db 类别覆盖）优先于自动识别
            string overriddenPartCategory = catRes.Category;
            if (BomWorkflowDatabase.TryGetPartCategoryOverride(classifyPartPath, name, out string catOverride)
                && !string.IsNullOrWhiteSpace(catOverride))
            {
                overriddenPartCategory = catOverride.Trim();
            }

            string categoryGroup = ResolvePaintUnitPartCategoryGroup(overriddenPartCategory);
            if (string.IsNullOrEmpty(categoryGroup))
            {
                string fallback = NormalizePartDrawingDisplayType(overriddenPartCategory);
                categoryGroup = string.IsNullOrEmpty(fallback) ? overriddenPartCategory : fallback;
            }

            bool painted = IsPartComponentPainted(classifyComp, classifyPartPath, paintedNameSet);
            PartDoc part = (PartDoc)doc;
            specDim = ResolvePartSpecDimension(part);
            row = new PaintUnitPartBomRow(
                name,
                qty,
                ResolveBomPartBoundingBoxDimensionForPartBom(catRes),
                specDim,
                painted ? "喷漆" : "非喷漆",
                categoryGroup,
                paintColor,
                unit.WholeMachineGroup,
                partWholeMachineBomPath: unit.PartWholeMachineBomPath);
            return true;
        }

        private static List<PaintUnitPartBomRow> BuildPaintUnitPartBomRows(
            AssemblyDoc swAssembly,
            SldWorks? swApp,
            string mainAssemblyFullPath,
            IReadOnlyList<TopLevelBomExportRow> paintUnits,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            HashSet<string> paintedNameSet,
            bool expandSubAssemblyChildren = true)
        {
            var rows = new List<PaintUnitPartBomRow>();
            Dictionary<string, Component2> componentMap = BuildComponentMapForBomMatch(swAssembly);

            foreach (TopLevelBomExportRow unit in paintUnits)
            {
                if (string.IsNullOrWhiteSpace(unit.DisplayName))
                {
                    continue;
                }

                if (!componentMap.TryGetValue(unit.DisplayName, out Component2? unitComp) || unitComp == null)
                {
                    Console.WriteLine($"零件 BOM：跳过未定位组件「{unit.DisplayName}」");
                    continue;
                }

                if (!TryBuildPaintUnitPartBomRow(
                        unit,
                        unitComp,
                        swApp,
                        paintedNameSet,
                        bomPartsForExport,
                        componentMap,
                        mainAssemblyFullPath,
                        expandSubAssemblyChildren,
                        out PaintUnitPartBomRow row))
                {
                    Console.WriteLine($"零件 BOM：无法解析喷漆单位「{unit.DisplayName}」");
                    continue;
                }

                rows.Add(row);
            }

            return rows;
        }

        private static PaintUnitPartBomRow ScalePaintUnitPartBomRowByProxySet(
            PaintUnitPartBomRow row,
            WholeMachineProxySetScale scale)
        {
            int qty = scale.ScaleQuantity(row.Quantity);
            IReadOnlyList<PaintUnitPartBomRow>? children = null;
            if (row.Children != null && row.Children.Count > 0)
            {
                var scaledChildren = new List<PaintUnitPartBomRow>(row.Children.Count);
                foreach (PaintUnitPartBomRow child in row.Children)
                {
                    scaledChildren.Add(ScalePaintUnitPartBomRowByProxySet(child, scale));
                }

                children = scaledChildren;
            }

            return new PaintUnitPartBomRow(
                row.PartName,
                qty,
                row.Dimension,
                row.SpecDimension,
                row.PaintStatus,
                row.CategoryGroup,
                row.PaintColor,
                row.WholeMachineGroup,
                row.PartPath,
                children,
                row.PartWholeMachineBomPath);
        }

        private static List<PaintUnitPartBomSection> BuildPaintUnitPartBomSections(
            AssemblyDoc parentAssembly,
            IReadOnlyList<PaintUnitPartBomRow> partRows,
            Dictionary<string, string> wholeMachineGroupToAssemblyPath,
            string rootAssemblyDisplayName,
            SldWorks? swApp = null)
        {
            var sections = new List<PaintUnitPartBomSection>();
            if (partRows == null || partRows.Count == 0)
            {
                return sections;
            }

            bool hasWholeMachineGroups = false;
            foreach (PaintUnitPartBomRow row in partRows)
            {
                if (!string.IsNullOrWhiteSpace(row.WholeMachineGroup))
                {
                    hasWholeMachineGroups = true;
                    break;
                }
            }

            if (!hasWholeMachineGroups)
            {
                sections.Add(new PaintUnitPartBomSection(rootAssemblyDisplayName, partRows));
                return sections;
            }

            Dictionary<string, WholeMachineProxySetScale> proxyScales =
                BuildWholeMachineProxySetScaleByStem(parentAssembly, swApp);

            var groupOrder = new List<string>();
            var rowsByGroup = new Dictionary<string, List<PaintUnitPartBomRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (PaintUnitPartBomRow row in partRows)
            {
                string group = row.WholeMachineGroup?.Trim() ?? string.Empty;
                if (!rowsByGroup.TryGetValue(group, out List<PaintUnitPartBomRow>? bucket))
                {
                    bucket = new List<PaintUnitPartBomRow>();
                    rowsByGroup[group] = bucket;
                    groupOrder.Add(group);
                }

                bucket.Add(row);
            }

            foreach (string group in groupOrder)
            {
                if (!rowsByGroup.TryGetValue(group, out List<PaintUnitPartBomRow>? bucket) || bucket.Count == 0)
                {
                    continue;
                }

                bucket.Sort((a, b) => BomWorkflowDatabase.CompareItemsByCategoryThenName(
                    new BomWorkflowItemRecord { CategoryGroup = a.CategoryGroup, PartName = a.PartName, ProductionStatus = BomProductionStatus.DefaultStatus },
                    new BomWorkflowItemRecord { CategoryGroup = b.CategoryGroup, PartName = b.PartName, ProductionStatus = BomProductionStatus.DefaultStatus }));

                string sectionTitle = string.IsNullOrEmpty(group) ? "其它" : group;
                int setCount = 0;
                string assemblyPath = "";
                if (!string.IsNullOrEmpty(group)
                    && wholeMachineGroupToAssemblyPath.TryGetValue(group, out string? asmPath)
                    && !string.IsNullOrWhiteSpace(asmPath))
                {
                    assemblyPath = asmPath.Trim();
                    setCount = CountAssemblyInstancesInParent(parentAssembly, assemblyPath);
                }

                IReadOnlyList<PaintUnitPartBomRow> sectionRows = bucket;
                if (!string.IsNullOrEmpty(group)
                    && TryGetWholeMachineProxySetScale(proxyScales, group, out WholeMachineProxySetScale? scale)
                    && scale != null
                    && scale.NeedsScale)
                {
                    var scaledRows = new List<PaintUnitPartBomRow>(bucket.Count);
                    foreach (PaintUnitPartBomRow row in bucket)
                    {
                        scaledRows.Add(ScalePaintUnitPartBomRowByProxySet(row, scale));
                    }

                    sectionRows = scaledRows;
                    setCount = scale.EffectiveSetCount;
                    Console.WriteLine(
                        $"[零件BOM] 整机「{group}」子页数量按套数放大：×{scale.EffectiveSetCount}/{scale.AsmInstanceCount}"
                        + $"（装配体加权 {scale.AsmWeightedSetCount} + 同名零件 {scale.SameStemPartCount}"
                        + (scale.NameMagicMultiplier > 1 ? $"，名称倍数≤{scale.NameMagicMultiplier}" : string.Empty)
                        + "）");
                }

                sections.Add(new PaintUnitPartBomSection(sectionTitle, sectionRows, setCount, assemblyPath));
            }

            return sections;
        }

        private const double PartBomInterferenceVolumeThresholdMm3 = 200.0;

        /// <summary>
        /// 格式化单个干涉结果：体积 + 参与干涉的组件（零件/装配体）名称，便于定位是哪些零件发生干涉。
        /// IInterference.Components 返回参与干涉的 Component2 数组；显示时去除装配体层级和实例号，只保留零件名称。
        /// </summary>
        private static string FormatInterferenceWithComponentNames(IInterference interference, double volumeMm3)
        {
            var componentNames = new List<string>();
            try
            {
                object[]? components = interference.Components as object[];
                if (components != null)
                {
                    foreach (object compObj in components)
                    {
                        if (compObj is Component2 component)
                        {
                            string name = NormalizeComponentLeafNameForBomMatch(component.Name2);
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                componentNames.Add(name);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[零件 BOM] 读取干涉组件名称失败：{ex.Message}");
            }

            if (componentNames.Count > 0)
            {
                return $"{volumeMm3:0.###} mm³（{componentNames.Count} 个组件：{string.Join("、", componentNames)}）";
            }

            return $"{volumeMm3:0.###} mm³（{interference.GetComponentCount()} 个组件）";
        }

        /// <summary>
        /// 在导出零件 BOM 前执行一次 SolidWorks 干涉检查，并提示干涉体积超过阈值的结果。
        /// SolidWorks API 的 IInterference.Volume 单位为 m³，这里转换为 mm³ 后再比较。
        /// </summary>
        private static void CheckPartBomInterferencesBeforeExport(SldWorks swApp, ModelDoc2 swModel)
        {
            try
            {
                if (swModel is not AssemblyDoc assemblyDoc)
                {
                    return;
                }

                InterferenceDetectionMgr interferenceManager = assemblyDoc.InterferenceDetectionManager;
                if (interferenceManager == null)
                {
                    Console.WriteLine("[零件 BOM] 无法获取 SolidWorks 干涉检查管理器，跳过干涉检查。");
                    return;
                }

                interferenceManager.TreatCoincidenceAsInterference = false;
                interferenceManager.TreatSubAssembliesAsComponents = false;
                interferenceManager.IncludeMultibodyPartInterferences = true;
                interferenceManager.MakeInterferingPartsTransparent = false;
                interferenceManager.CreateFastenersFolder = false;
                interferenceManager.IgnoreHiddenBodies = false;
                interferenceManager.ShowIgnoredInterferences = false;
                interferenceManager.UseTransform = false;

                object[]? interferences = interferenceManager.GetInterferences() as object[];
                int interferenceCount = interferenceManager.GetInterferenceCount();
                if (interferences == null || interferenceCount <= 0)
                {
                    Console.WriteLine("[零件 BOM] 干涉检查完成：未发现干涉。");
                    return;
                }

                List<string> oversizedInterferences = new List<string>();
                foreach (object item in interferences)
                {
                    if (item is not IInterference interference)
                    {
                        continue;
                    }

                    double volumeMm3 = interference.Volume * 1_000_000_000.0;
                    if (volumeMm3 > PartBomInterferenceVolumeThresholdMm3)
                    {
                        oversizedInterferences.Add(FormatInterferenceWithComponentNames(interference, volumeMm3));
                    }
                }

                Console.WriteLine(
                    $"[零件 BOM] 干涉检查完成：发现 {interferenceCount} 个干涉，"
                    + $"其中超过 {PartBomInterferenceVolumeThresholdMm3:0} mm³ 的有 {oversizedInterferences.Count} 个。");
                if (oversizedInterferences.Count == 0)
                {
                    return;
                }

                int showCount = Math.Min(10, oversizedInterferences.Count);
                string detail = string.Join("\n", oversizedInterferences.GetRange(0, showCount));
                if (oversizedInterferences.Count > showCount)
                {
                    detail += $"\n…另有 {oversizedInterferences.Count - showCount} 个未列出";
                }

                ShowTopMostNoticeDialog(
                    "零件BOM干涉检查提示",
                    $"零件 BOM 导出前干涉检查发现 {oversizedInterferences.Count} 个干涉体积大于 "
                    + $"{PartBomInterferenceVolumeThresholdMm3:0} mm³：",
                    detail);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[零件 BOM] 干涉检查失败，继续导出：{ex.Message}");
            }
        }

        /// <summary>
        /// 导出零件 BOM：全部零件纳入（含未标注）；向量库标注的喷漆装配体只出一行、不展开子件；输出「钣金\装配体名_零件BOM.xlsx」。
        /// 装配体标注「整机」时按整机分段写出（原 1048 合并逻辑）。
        /// </summary>
        private static int RunPaintUnitPartBomDirectExcel(
            SldWorks swApp,
            ModelDoc2 swModel,
            string fullPath,
            string assemblyDirectory,
            bool exportExcel,
            bool embedThumbnailsInExcel,
            bool taskPaneCollectionMode,
            System.Diagnostics.Stopwatch stopwatch,
            bool includeMaterialPrepQuantity = false,
            bool materialPrepZeroOnly = false,
            IReadOnlyCollection<string>? selectedPartNames = null)
        {
            var bomPartsForExport = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
            long msPartRows = 0, msSections = 0, msThumbnails = 0, msExcel = 0, msRemote = 0;
            // 自选喷漆 BOM：只导选中的行，写独立文件名，且不登记整机工作流/导出历史
            bool selectedOnly = selectedPartNames != null;
            HashSet<string>? selectedPartNameSet = selectedOnly
                ? selectedPartNames!
                    .Select(NormalizeMaterialPrepPartName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;
            if (!taskPaneCollectionMode)
            {
                ResetPartListCache();
                CheckPartBomInterferencesBeforeExport(swApp, swModel);
            }

            if (!TryCollectPartBomRowsFromBomTable(
                    swModel,
                    swApp,
                    fullPath,
                    bomPartsForExport,
                    out List<TopLevelBomExportRow> paintUnits,
                    out Dictionary<string, string> wholeMachineGroupToAssemblyPath))
            {
                string msg = "未找到可导出的零件 BOM 项（装配体下无有效零件；喷漆装配体不展开子件）。";
                Console.WriteLine(msg);
                if (!taskPaneCollectionMode)
                {
                    swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                }
                return -1;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            List<PaintUnitPartBomRow> partRows = BuildPaintUnitPartBomRows(
                (AssemblyDoc)swModel,
                swApp,
                fullPath,
                paintUnits,
                bomPartsForExport,
                paintedNameSet,
                expandSubAssemblyChildren: true);
            if (materialPrepZeroOnly)
            {
                IReadOnlyDictionary<string, int> prepQuantities = LoadManualMaterialPrepQuantities();
                partRows = partRows
                    .Where(row => !prepQuantities.TryGetValue(NormalizeMaterialPrepPartName(row.PartName), out int quantity) || quantity == 0)
                    .ToList();
                bomPartsForExport = bomPartsForExport
                    .Where(pair => !prepQuantities.TryGetValue(NormalizeMaterialPrepPartName(pair.Value.PartName), out int quantity) || quantity == 0)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                Console.WriteLine($"[零件备料为0 BOM] 已筛选至 {partRows.Count} 行");
            }
            if (selectedPartNameSet != null)
            {
                partRows = partRows
                    .Where(row => selectedPartNameSet.Contains(NormalizeMaterialPrepPartName(row.PartName)))
                    .ToList();
                bomPartsForExport = bomPartsForExport
                    .Where(pair => selectedPartNameSet.Contains(NormalizeMaterialPrepPartName(pair.Value.PartName)))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                Console.WriteLine($"[自选喷漆 BOM] 按选择的 {selectedPartNameSet.Count} 个零件名筛选至 {partRows.Count} 行");
            }
            partRows.Sort((a, b) => BomWorkflowDatabase.CompareItemsByCategoryThenName(
                new BomWorkflowItemRecord { CategoryGroup = a.CategoryGroup, PartName = a.PartName, ProductionStatus = BomProductionStatus.DefaultStatus },
                new BomWorkflowItemRecord { CategoryGroup = b.CategoryGroup, PartName = b.PartName, ProductionStatus = BomProductionStatus.DefaultStatus }));
            msPartRows = stopwatch.ElapsedMilliseconds;

            if (partRows.Count == 0)
            {
                string msg = "喷漆单位未能解析为零件 BOM 行，无法导出。";
                Console.WriteLine(msg);
                if (!taskPaneCollectionMode)
                {
                    swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                }
                return -1;
            }

            // 名称/规格最大数超差：弹窗勾选后改名落盘（与导出零件BOM 同规则）
            if (!taskPaneCollectionMode)
            {
                List<string> paintUnitNameDimFixedNotes = new List<string>();
                partRows = ApplyPaintUnitPartBomNameDimMaxMismatchFixes(
                    swApp,
                    swModel,
                    fullPath,
                    partRows,
                    bomPartsForExport,
                    paintUnitNameDimFixedNotes);
                if (paintUnitNameDimFixedNotes.Count > 0)
                {
                    int showCount = Math.Min(20, paintUnitNameDimFixedNotes.Count);
                    string detail = string.Join("\n", paintUnitNameDimFixedNotes.GetRange(0, showCount));
                    if (paintUnitNameDimFixedNotes.Count > showCount)
                    {
                        detail += $"\n…另有 {paintUnitNameDimFixedNotes.Count - showCount} 项未列出";
                    }

                    string tip =
                        $"零件 BOM：已修改 {paintUnitNameDimFixedNotes.Count} 个零件名称（名称/规格最大数均 >{NameDimMaxDiffMinNumberMm:0} 且相差超过 ±{TubeNameDimMaxDiffToleranceMm:0} mm，已按规格尺寸校正）。\n\n{detail}";
                    Console.WriteLine(tip);
                    ShowTopMostNoticeDialog(
                        "零件BOM名称已修改",
                        $"零件 BOM：已修改 {paintUnitNameDimFixedNotes.Count} 个零件名称（名称/规格最大数均 >{NameDimMaxDiffMinNumberMm:0} 且相差超过 ±{TubeNameDimMaxDiffToleranceMm:0} mm，已按规格尺寸校正）。",
                        detail);
                }
            }

            string containerName = GetAssemblyDisplayName(swModel, fullPath);
            List<PaintUnitPartBomSection> sections = BuildPaintUnitPartBomSections(
                (AssemblyDoc)swModel,
                partRows,
                wholeMachineGroupToAssemblyPath,
                containerName,
                swApp);
            msSections = stopwatch.ElapsedMilliseconds;

            // 整机路径兜底登记：目录页缩略图补图用（BOM 表路径已在收集时登记；此处覆盖漏网）。
            foreach (KeyValuePair<string, string> kv in wholeMachineGroupToAssemblyPath)
            {
                string wmName = kv.Key?.Trim() ?? "";
                string wmPath = kv.Value?.Trim() ?? "";
                if (string.IsNullOrEmpty(wmName) || string.IsNullOrEmpty(wmPath))
                {
                    continue;
                }

                string rowKey = MakeBomPartExportRowKey(wmPath, wmName);
                if (string.IsNullOrEmpty(rowKey) || bomPartsForExport.ContainsKey(rowKey))
                {
                    continue;
                }

                bomPartsForExport[rowKey] = new BomPartExportInfo
                {
                    PartName = wmName,
                    PartPath = wmPath,
                    Category = wmPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) ? "组合件" : "其他"
                };
            }

            if (sections.Count == 0)
            {
                string msg = "喷漆单位未能解析为零件 BOM 行，无法导出。";
                Console.WriteLine(msg);
                if (!taskPaneCollectionMode)
                {
                    swApp.SendMsgToUser2(msg, (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
                }
                return -1;
            }

            string asmBase = Path.GetFileNameWithoutExtension(fullPath) ?? "assembly";
            string outputRootName = "钣金";
            string bomExcelDir = Path.Combine(assemblyDirectory, outputRootName);
            string excelSuffix = includeMaterialPrepQuantity
                ? (materialPrepZeroOnly ? "_备料为0BOM.xlsx" : "_备料BOM.xlsx")
                : selectedOnly
                    ? "_自选喷漆.xlsx"
                    : "_零件BOM.xlsx";
            string excelpath = Path.Combine(bomExcelDir, asmBase + excelSuffix);
            bool bomExcelWriteOk = true;

            if (exportExcel)
            {
                Directory.CreateDirectory(bomExcelDir);
                string? thumbDirForExcel = taskPaneCollectionMode
                    ? null
                    : (embedThumbnailsInExcel
                        ? BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(fullPath)
                        : null);
                if (!taskPaneCollectionMode && embedThumbnailsInExcel)
                {
                    Console.WriteLine("=== 零件 BOM：缺失缩略图用 JPG 缩略图补库，再从库嵌入 Excel ===");
                    EnsureBomThumbnailsInDatabase(swApp, bomPartsForExport.Values, fullPath);
                }
                msThumbnails = stopwatch.ElapsedMilliseconds;

                bomExcelWriteOk = TryWritePaintUnitPartBomExcel(
                    swApp,
                    containerName,
                    sections,
                    excelpath,
                    thumbDirForExcel,
                    bomPartsForExport.Values,
                    out string? writeErr,
                    assemblyFullPath: fullPath,
                    includeMaterialPrepQuantity: includeMaterialPrepQuantity);
                msExcel = stopwatch.ElapsedMilliseconds;

                if (!bomExcelWriteOk)
                {
                    swApp.SendMsgToUser2(
                        $"零件 BOM 导出失败：{writeErr ?? "未知原因"}",
                        (int)swMessageBoxIcon_e.swMbWarning,
                        (int)swMessageBoxBtn_e.swMbOk);
                }
                else
                {
                    Console.WriteLine($"{(includeMaterialPrepQuantity ? "备料 BOM" : "零件 BOM")} 已导出：{excelpath}");
                }
            }

            if (!taskPaneCollectionMode)
            {
                SetLastBomParts(new List<BomPartExportInfo>(bomPartsForExport.Values), fullPath);
                _lastTaskPaneCollection = null;
            }

            bool recordWorkflow = partRows.Count > 0
                && !selectedOnly
                && (!exportExcel || (bomExcelWriteOk && File.Exists(excelpath)));
            if (recordWorkflow && !includeMaterialPrepQuantity)
            {
                LastPaintUnitWorkflowMachineCount = CountPaintUnitWorkflowMachines(partRows);
                TryRecordBomWorkflowPaintUnitExport(fullPath, excelpath, containerName, partRows, sections);
            }

            if (exportExcel && bomExcelWriteOk && File.Exists(excelpath) && !selectedOnly)
            {
                if (!includeMaterialPrepQuantity)
                {
                    BomExportHistoryPublisher.RecordExport(fullPath, "喷漆单位零件BOM", excelpath);
                }
                // 写入装配体 BOM 列表源库（含缩略图），否则未「刷新模型」过的装配体在 TS 页不可见
                try
                {
                    AssemblyRefreshRecordRecorder.TryRecordFirstRefresh(swApp, swModel, fullPath);
                }
                catch (Exception refreshEx)
                {
                    Console.WriteLine($"[assembly_refresh_records] 零件 BOM 导出后登记失败: {refreshEx.Message}");
                }

                msRemote = stopwatch.ElapsedMilliseconds;
                Process.Start(new ProcessStartInfo(excelpath) { UseShellExecute = true });
            }

            string timingMsg =
                $"{(includeMaterialPrepQuantity ? "备料 BOM" : "零件 BOM")} 导出完成\n"
                + $"总耗时：{stopwatch.ElapsedMilliseconds}ms\n"
                + $"收集/分类：{msPartRows}ms\n"
                + $"分段：{msSections - msPartRows}ms\n"
                + $"缩略图：{msThumbnails - msSections}ms\n"
                + $"Excel：{msExcel - msThumbnails}ms\n"
                + $"远程记录：{(msRemote > 0 ? msRemote - msExcel : 0)}ms";
            Console.WriteLine($"=== {timingMsg.Replace("\n", "；")} ===");
            return bomExcelWriteOk ? 0 : -1;
        }

        /// <summary>
        /// 从源 xlsx 复制零件整机明细子表。
        /// 跳过「目录」页；若还有其它明细表，则跳过与整机同名的页（整机自己的目录层）。
        /// 「零件BOM」单页明细要保留（这是子表，不是目录）。
        /// </summary>
        private static bool TryCloneSheetsFromXlsx(
            XSSFWorkbook targetWb,
            string sourceXlsxPath,
            string newSheetNamePrefix,
            HashSet<string> usedSheetNames,
            out List<string> clonedSheetNames,
            out string? error,
            string? rootPartName = null)
        {
            clonedSheetNames = new List<string>();
            error = null;

            if (string.IsNullOrWhiteSpace(sourceXlsxPath) || !File.Exists(sourceXlsxPath))
            {
                error = $"源 BOM 文件不存在: {sourceXlsxPath}";
                return false;
            }

            try
            {
                using var stream = new FileStream(sourceXlsxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Read);
                using var sourceWb = new XSSFWorkbook(stream);

                // 先收集可克隆的内容 sheet，判断是否存在「不等于整机名」的其它明细表
                var candidateIndices = new List<int>();
                int sheetCount = sourceWb.NumberOfSheets;
                int rootNameSheetCount = 0;
                int otherContentCount = 0;
                string root = (rootPartName ?? "").Trim();
                for (int i = 0; i < sheetCount; i++)
                {
                    NPOI.SS.UserModel.ISheet src = sourceWb.GetSheetAt(i);
                    if (src == null)
                    {
                        continue;
                    }

                    string srcName = string.IsNullOrWhiteSpace(src.SheetName) ? $"Sheet{i}" : src.SheetName;
                    if (ShouldSkipPartWholeMachineSourceSheet(srcName, src))
                    {
                        Console.WriteLine($"[零件整机] 跳过源 sheet「{srcName}」（目录页，主表目录已可见）");
                        continue;
                    }

                    candidateIndices.Add(i);
                    if (!string.IsNullOrEmpty(root)
                        && string.Equals(srcName.Trim(), root, StringComparison.OrdinalIgnoreCase))
                    {
                        rootNameSheetCount++;
                    }
                    else
                    {
                        otherContentCount++;
                    }
                }

                // 有其它明细表时：整机同名 sheet 视为多余的「零件整机目录」层，跳过
                bool skipRootNameSheet = !string.IsNullOrEmpty(root)
                    && rootNameSheetCount > 0
                    && otherContentCount > 0;

                foreach (int i in candidateIndices)
                {
                    NPOI.SS.UserModel.ISheet src = sourceWb.GetSheetAt(i);
                    if (src == null)
                    {
                        continue;
                    }

                    string srcName = string.IsNullOrWhiteSpace(src.SheetName) ? $"Sheet{i}" : src.SheetName;
                    bool isRootNameSheet = !string.IsNullOrEmpty(root)
                        && string.Equals(srcName.Trim(), root, StringComparison.OrdinalIgnoreCase);
                    if (skipRootNameSheet && isRootNameSheet)
                    {
                        Console.WriteLine($"[零件整机] 跳过源 sheet「{srcName}」（零件整机目录页，主表目录已可见）");
                        continue;
                    }

                    string baseName = $"{newSheetNamePrefix}-{srcName}";
                    string newName = MakeUniqueExcelSheetName(baseName, usedSheetNames);
                    INpoiSheet dst = targetWb.CreateSheet(newName);
                    clonedSheetNames.Add(newName);

                    for (int c = 0; c < 32; c++)
                    {
                        try { dst.SetColumnWidth(c, src.GetColumnWidth(c)); }
                        catch { }
                    }

                    int lastRow = src.LastRowNum;
                    for (int r = 0; r <= lastRow; r++)
                    {
                        IRow? srcRow = src.GetRow(r);
                        if (srcRow == null)
                        {
                            continue;
                        }

                        IRow dstRow = dst.CreateRow(r);
                        try { dstRow.Height = srcRow.Height; } catch { }
                        short lastCell = srcRow.LastCellNum;
                        for (int c = 0; c < lastCell; c++)
                        {
                            ICell? srcCell = srcRow.GetCell(c);
                            if (srcCell == null)
                            {
                                continue;
                            }

                            ICell dstCell = dstRow.CreateCell(c);
                            CopyBomCellValue(srcCell, dstCell);
                            if (srcCell.CellStyle != null)
                            {
                                try
                                {
                                    var newStyle = targetWb.CreateCellStyle();
                                    newStyle.CloneStyleFrom(srcCell.CellStyle);
                                    dstCell.CellStyle = newStyle;
                                }
                                catch { }
                            }
                        }
                    }

                    try
                    {
                        int mergedCount = src.NumMergedRegions;
                        for (int m = 0; m < mergedCount; m++)
                        {
                            CellRangeAddress region = src.GetMergedRegion(m);
                            if (region != null)
                            {
                                dst.AddMergedRegion(new CellRangeAddress(
                                    region.FirstRow, region.LastRow, region.FirstColumn, region.LastColumn));
                            }
                        }
                    }
                    catch
                    {
                        // 合并区域复制失败不阻塞
                    }
                }

                if (clonedSheetNames.Count == 0)
                {
                    error = "源 BOM 无可克隆的内容子表（可能仅有目录页/整机同名页）。";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = $"克隆源 BOM 失败({sourceXlsxPath}): {ex.Message}";
                return false;
            }
        }

        /// <summary>源 BOM 中应跳过的目录页：名称含「目录」，或内容为整机索引/喷漆单位目录表。</summary>
        private static bool ShouldSkipPartWholeMachineSourceSheet(
            string srcName,
            NPOI.SS.UserModel.ISheet src)
        {
            string name = (srcName ?? "").Trim();
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            if (string.Equals(name, "目录", StringComparison.OrdinalIgnoreCase)
                || name.IndexOf("目录", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return IsPartBomIndexSheetContent(src);
        }

        /// <summary>
        /// 分段是否为「零件整机目录层」：分段名=零件整机名，且已嵌套子表、分段内无其它普通零件明细。
        /// 此时主表不应再生成同名分段 sheet，目录应直达子表。
        /// </summary>
        private static bool TryResolvePartWholeMachineSectionTargetSheet(
            PaintUnitPartBomSection section,
            Dictionary<string, string> partWholeMachineSheetNameByPath,
            out string targetSheetName)
        {
            targetSheetName = "";
            if (section?.Rows == null
                || section.Rows.Count == 0
                || partWholeMachineSheetNameByPath == null
                || partWholeMachineSheetNameByPath.Count == 0)
            {
                return false;
            }

            string title = (section.SectionTitle ?? "").Trim();
            if (string.IsNullOrEmpty(title)
                || string.Equals(title, "其它", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string? nestedForTitle = null;
            foreach (PaintUnitPartBomRow row in section.Rows)
            {
                if (!string.Equals((row.PartName ?? "").Trim(), title, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string path = (row.PartWholeMachineBomPath ?? "").Trim();
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                if (partWholeMachineSheetNameByPath.TryGetValue(path, out string? sheet)
                    && !string.IsNullOrWhiteSpace(sheet))
                {
                    nestedForTitle = sheet;
                    break;
                }
            }

            if (string.IsNullOrEmpty(nestedForTitle))
            {
                return false;
            }

            // 分段里若还有非「已嵌套零件整机」的普通零件行，则仍需保留分段 sheet
            foreach (PaintUnitPartBomRow other in section.Rows)
            {
                string otherName = (other.PartName ?? "").Trim();
                if (string.Equals(otherName, title, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string otherPath = (other.PartWholeMachineBomPath ?? "").Trim();
                if (!string.IsNullOrEmpty(otherPath)
                    && partWholeMachineSheetNameByPath.ContainsKey(otherPath))
                {
                    continue;
                }

                return false;
            }

            targetSheetName = nestedForTitle;
            return true;
        }

        /// <summary>
        /// 零件整机克隆子表收尾：归一化为当前列格式、合并标题行、顶部加「返回目录」，
        /// 并按零件号重新嵌入缩略图（克隆只复制单元格，不复制图片）。目录页一律删除。
        /// </summary>
        private static void FinalizeClonedPartWholeMachineSheets(
            XSSFWorkbook wb,
            IReadOnlyList<string> clonedSheetNames,
            string backLinkSheetName,
            ICellStyle hyperlinkStyle,
            ICellStyle centered,
            ICellStyle titleMerged,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? assemblyFullPath)
        {
            if (wb == null || clonedSheetNames == null || clonedSheetNames.Count == 0)
            {
                return;
            }

            string indexName = string.IsNullOrWhiteSpace(backLinkSheetName) ? "目录" : backLinkSheetName.Trim();

            foreach (string sheetName in clonedSheetNames)
            {
                if (string.IsNullOrWhiteSpace(sheetName))
                {
                    continue;
                }

                INpoiSheet? sheet = wb.GetSheet(sheetName);
                if (sheet == null)
                {
                    continue;
                }

                try
                {
                    // 目录页（按名称或内容）：删掉，主表目录已覆盖
                    if (IsClonedPartWholeMachineIndexSheet(sheetName, sheet))
                    {
                        int idx = wb.GetSheetIndex(sheet);
                        if (idx >= 0)
                        {
                            wb.RemoveSheetAt(idx);
                            Console.WriteLine($"[零件整机] 已删除目录页「{sheetName}」");
                        }

                        continue;
                    }

                    NormalizeClonedPartBomSheetToCurrentLayout(wb, sheet, titleMerged, centered);
                    ApplyPaintUnitPartBomSheetColumnWidths(sheet);
                    InsertReturnToIndexLinkAtSheetTop(
                        wb,
                        sheet,
                        indexName,
                        hyperlinkStyle,
                        centered,
                        lastCol: PaintUnitPartBomLastCol);
                    // 插入返回行后重新合并整机名称标题行
                    EnsureClonedPartBomTitleRowMerged(sheet, titleMerged);
                    EmbedThumbnailsOnClonedPartBomSheet(
                        wb,
                        sheet,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        assemblyFullPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[零件整机] 子表「{sheetName}」收尾失败: {ex.Message}");
                }
            }

            // 兜底：清掉仍残留的「零件整机*-目录」sheet（不碰主表「目录」）
            for (int i = wb.NumberOfSheets - 1; i >= 0; i--)
            {
                string name = wb.GetSheetAt(i)?.SheetName ?? "";
                if (string.IsNullOrEmpty(name)
                    || string.Equals(name, "目录", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "零件BOM", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (name.StartsWith("零件整机", StringComparison.OrdinalIgnoreCase)
                    && name.IndexOf("目录", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    wb.RemoveSheetAt(i);
                    Console.WriteLine($"[零件整机] 兜底删除目录页「{name}」");
                }
            }
        }

        /// <summary>克隆后的零件整机 sheet 是否为目录页（名称含目录，或内容为整机索引表）。</summary>
        private static bool IsClonedPartWholeMachineIndexSheet(string sheetName, INpoiSheet sheet)
        {
            string name = (sheetName ?? "").Trim();
            if (name.IndexOf("目录", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return IsPartBomIndexSheetContent(sheet);
        }

        /// <summary>是否为零件 BOM「目录」页内容（有整机名称/套数表头，无零件号）。</summary>
        private static bool IsPartBomIndexSheetContent(NPOI.SS.UserModel.ISheet sheet)
        {
            if (sheet == null)
            {
                return false;
            }

            int last = Math.Min(sheet.LastRowNum, 15);
            for (int r = 0; r <= last; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                short lastCell = row.LastCellNum;
                if (lastCell < 0)
                {
                    continue;
                }

                bool hasWholeMachine = false;
                bool hasPart = false;
                bool hasSetCount = false;
                bool hasPaintColor = false;
                bool hasPartBomDetailCol = false;
                for (int c = 0; c < lastCell; c++)
                {
                    string t = GetBomCellDisplayText(row.GetCell(c));
                    if (string.Equals(t, "整机名称", StringComparison.OrdinalIgnoreCase))
                    {
                        hasWholeMachine = true;
                    }

                    if (string.Equals(t, "套数", StringComparison.OrdinalIgnoreCase))
                    {
                        hasSetCount = true;
                    }

                    if (string.Equals(t, "零件号", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "零件名称", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPart = true;
                    }

                    if (string.Equals(t, "喷漆颜色", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPaintColor = true;
                    }

                    // 零件 BOM 明细列；喷漆单位表通常只有 缩略图/零件号/数量/喷漆颜色
                    if (string.Equals(t, "规格尺寸", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "尺寸", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "类别", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "材料", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "材料/表面处理", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "表面处理", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPartBomDetailCol = true;
                    }
                }

                // 整机名称 + 套数，且无零件号 → 目录页
                if ((hasWholeMachine || hasSetCount) && !hasPart)
                {
                    return true;
                }

                // 喷漆单位目录表（*_喷漆.xlsx）：有零件号+喷漆颜色，但无规格/类别等零件明细列
                if (hasPart && hasPaintColor && !hasPartBomDetailCol)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>将克隆子表列归一为：序号、零件号、缩略图、数量、规格尺寸、类别；保留并合并标题行。</summary>
        private static void NormalizeClonedPartBomSheetToCurrentLayout(
            XSSFWorkbook wb,
            INpoiSheet sheet,
            ICellStyle titleMerged,
            ICellStyle centered)
        {
            int headerRow0 = FindPaintUnitPartBomHeaderRowIndex(sheet);
            if (headerRow0 < 0)
            {
                return;
            }

            IRow headerRow = sheet.GetRow(headerRow0)!;
            int partCol = -1, qtyCol = -1, specCol = -1, dimCol = -1, catCol = -1, seqCol = -1, thumbCol = -1;
            short headerLast = headerRow.LastCellNum;
            for (int c = 0; c < headerLast; c++)
            {
                string h = GetBomCellDisplayText(headerRow.GetCell(c));
                if (string.IsNullOrEmpty(h))
                {
                    continue;
                }

                if (partCol < 0 && (string.Equals(h, "零件号", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(h, "零件名称", StringComparison.OrdinalIgnoreCase)))
                {
                    partCol = c;
                }
                else if (qtyCol < 0 && (string.Equals(h, "数量", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(h, "总数", StringComparison.OrdinalIgnoreCase)))
                {
                    qtyCol = c;
                }
                else if (specCol < 0 && string.Equals(h, "规格尺寸", StringComparison.OrdinalIgnoreCase))
                {
                    specCol = c;
                }
                else if (dimCol < 0 && string.Equals(h, "尺寸", StringComparison.OrdinalIgnoreCase))
                {
                    dimCol = c;
                }
                else if (catCol < 0 && string.Equals(h, "类别", StringComparison.OrdinalIgnoreCase))
                {
                    catCol = c;
                }
                else if (seqCol < 0 && string.Equals(h, "序号", StringComparison.OrdinalIgnoreCase))
                {
                    seqCol = c;
                }
                else if (thumbCol < 0 && string.Equals(h, "缩略图", StringComparison.OrdinalIgnoreCase))
                {
                    thumbCol = c;
                }
            }

            if (partCol < 0)
            {
                return;
            }

            // 已是当前列布局：只确保标题行合并
            bool alreadyCurrent =
                seqCol == PaintUnitPartBomColSeq
                && partCol == PaintUnitPartBomColPartName
                && thumbCol == PaintUnitPartBomColThumb
                && qtyCol == PaintUnitPartBomColQty
                && (specCol < 0 || specCol == PaintUnitPartBomColSpecDim)
                && (catCol < 0 || catCol == PaintUnitPartBomColCategory)
                && headerLast <= PaintUnitPartBomLastCol + 1;
            if (alreadyCurrent)
            {
                EnsureClonedPartBomTitleRowMerged(sheet, titleMerged);
                return;
            }

            var titleTexts = new List<string>();
            for (int r = 0; r < headerRow0; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                string t0 = GetBomCellDisplayText(row.GetCell(0));
                if (string.IsNullOrWhiteSpace(t0)
                    || string.Equals(t0, "返回目录", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t0, "返回上级", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                titleTexts.Add(t0);
            }

            var dataRows = new List<(string PartName, string Qty, string Spec, string Category)>();
            int lastRow = sheet.LastRowNum;
            for (int r = headerRow0 + 1; r <= lastRow; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                string partName = GetBomCellDisplayText(row.GetCell(partCol));
                if (string.IsNullOrWhiteSpace(partName)
                    || string.Equals(partName, "零件号", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partName, "返回目录", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partName, "返回上级", StringComparison.OrdinalIgnoreCase)
                    || partName.IndexOf("内部子件", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                string qty = qtyCol >= 0 ? GetBomCellDisplayText(row.GetCell(qtyCol)) : "";
                string spec = specCol >= 0
                    ? GetBomCellDisplayText(row.GetCell(specCol))
                    : (dimCol >= 0 ? GetBomCellDisplayText(row.GetCell(dimCol)) : "");
                string cat = catCol >= 0 ? GetBomCellDisplayText(row.GetCell(catCol)) : "";
                dataRows.Add((partName, qty, spec, cat));
            }

            // 清表重写（保留整机名称标题行）
            try
            {
                while (sheet.NumMergedRegions > 0)
                {
                    sheet.RemoveMergedRegion(0);
                }
            }
            catch { }

            for (int r = lastRow; r >= 0; r--)
            {
                IRow? row = sheet.GetRow(r);
                if (row != null)
                {
                    sheet.RemoveRow(row);
                }
            }

            int excelRow0 = -1;
            foreach (string title in titleTexts)
            {
                excelRow0++;
                IRow titleRow = sheet.CreateRow(excelRow0);
                ICell titleCell = titleRow.CreateCell(0);
                titleCell.SetCellValue(title);
                titleCell.CellStyle = titleMerged;
                for (int c = 1; c <= PaintUnitPartBomLastCol; c++)
                {
                    titleRow.CreateCell(c).CellStyle = titleMerged;
                }

                sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, PaintUnitPartBomLastCol));
            }

            excelRow0++;
            IRow newHeader = sheet.CreateRow(excelRow0);
            string[] headers = { "序号", "零件号", "缩略图", "数量", "规格尺寸", "类别" };
            for (int c = 0; c < headers.Length; c++)
            {
                ICell hc = newHeader.CreateCell(c);
                hc.SetCellValue(headers[c]);
                hc.CellStyle = titleMerged;
            }

            int seq = 0;
            foreach ((string PartName, string Qty, string Spec, string Category) in dataRows)
            {
                excelRow0++;
                seq++;
                IRow dataRow = sheet.CreateRow(excelRow0);

                ICell seqCell = dataRow.CreateCell(PaintUnitPartBomColSeq);
                seqCell.SetCellValue(seq);
                seqCell.CellStyle = centered;

                ICell nameCell = dataRow.CreateCell(PaintUnitPartBomColPartName);
                nameCell.SetCellValue(PartName);
                nameCell.CellStyle = centered;

                dataRow.CreateCell(PaintUnitPartBomColThumb).CellStyle = centered;

                ICell qtyCell = dataRow.CreateCell(PaintUnitPartBomColQty);
                qtyCell.SetCellValue(Qty);
                qtyCell.CellStyle = centered;

                ICell specCell = dataRow.CreateCell(PaintUnitPartBomColSpecDim);
                specCell.SetCellValue(Spec);
                specCell.CellStyle = centered;

                ICell catCell = dataRow.CreateCell(PaintUnitPartBomColCategory);
                catCell.SetCellValue(Category);
                catCell.CellStyle = centered;
            }

            ApplyPaintUnitPartBomSheetColumnWidths(sheet);
            Console.WriteLine($"[零件整机] 子表「{sheet.SheetName}」已归一为当前列格式（{dataRows.Count} 行）");
        }

        /// <summary>标题行（表头之前、非「返回目录」）合并到当前列宽。</summary>
        private static void EnsureClonedPartBomTitleRowMerged(INpoiSheet sheet, ICellStyle titleMerged)
        {
            int headerRow0 = FindPaintUnitPartBomHeaderRowIndex(sheet);
            if (headerRow0 < 0)
            {
                return;
            }

            for (int r = 0; r < headerRow0; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                string t0 = GetBomCellDisplayText(row.GetCell(0));
                if (string.IsNullOrWhiteSpace(t0)
                    || string.Equals(t0, "返回目录", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t0, "返回上级", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    for (int m = sheet.NumMergedRegions - 1; m >= 0; m--)
                    {
                        CellRangeAddress region = sheet.GetMergedRegion(m);
                        if (region != null && region.FirstRow <= r && region.LastRow >= r)
                        {
                            sheet.RemoveMergedRegion(m);
                        }
                    }
                }
                catch { }

                ICell titleCell = row.GetCell(0) ?? row.CreateCell(0);
                titleCell.SetCellValue(t0);
                titleCell.CellStyle = titleMerged;
                for (int c = 1; c <= PaintUnitPartBomLastCol; c++)
                {
                    ICell cell = row.GetCell(c) ?? row.CreateCell(c);
                    cell.SetCellValue("");
                    cell.CellStyle = titleMerged;
                }

                try
                {
                    sheet.AddMergedRegion(new CellRangeAddress(r, r, 0, PaintUnitPartBomLastCol));
                }
                catch { }
            }
        }

        private static void InsertReturnToIndexLinkAtSheetTop(
            XSSFWorkbook wb,
            INpoiSheet sheet,
            string indexSheetName,
            ICellStyle hyperlinkStyle,
            ICellStyle centered,
            int lastCol)
        {
            // 已有「返回目录」则只修正超链接目标，避免重复插入。
            IRow? row0 = sheet.GetRow(0);
            string row0Text = GetBomCellDisplayText(row0?.GetCell(0));
            if (string.Equals(row0Text, "返回目录", StringComparison.OrdinalIgnoreCase)
                || string.Equals(row0Text, "返回上级", StringComparison.OrdinalIgnoreCase))
            {
                ICell backCell = row0!.GetCell(0) ?? row0.CreateCell(0);
                backCell.SetCellValue("返回目录");
                IHyperlink existingLink = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
                existingLink.Address = BuildExcelInternalSheetHyperlinkAddress(indexSheetName);
                backCell.Hyperlink = existingLink;
                backCell.CellStyle = hyperlinkStyle;
                return;
            }

            bool hasAnyRow = false;
            int lastRow = sheet.LastRowNum;
            for (int r = 0; r <= lastRow; r++)
            {
                if (sheet.GetRow(r) != null)
                {
                    hasAnyRow = true;
                    break;
                }
            }

            if (hasAnyRow)
            {
                sheet.ShiftRows(0, Math.Max(lastRow, 0), 1, true, false);
            }

            IRow backRow = sheet.GetRow(0) ?? sheet.CreateRow(0);
            ICell cell = backRow.GetCell(0) ?? backRow.CreateCell(0);
            cell.SetCellValue("返回目录");
            IHyperlink backLink = wb.GetCreationHelper().CreateHyperlink(HyperlinkType.Document);
            backLink.Address = BuildExcelInternalSheetHyperlinkAddress(indexSheetName);
            cell.Hyperlink = backLink;
            EnsureBomExcelRowCellStyles(backRow, 0, lastCol, centered);
            cell.CellStyle = hyperlinkStyle;
        }

        private static void EmbedThumbnailsOnClonedPartBomSheet(
            XSSFWorkbook wb,
            INpoiSheet sheet,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? assemblyFullPath)
        {
            int headerRow0 = FindPaintUnitPartBomHeaderRowIndex(sheet);
            if (headerRow0 < 0)
            {
                // 无标准表头时：从第 1 行起凡零件号列非空且非导航文字都尝试嵌图
                headerRow0 = 0;
            }

            IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();
            int lastRow = sheet.LastRowNum;
            int embedded = 0;
            for (int r = headerRow0 + 1; r <= lastRow; r++)
            {
                IRow? dataRow = sheet.GetRow(r);
                if (dataRow == null)
                {
                    continue;
                }

                string partName = GetBomCellDisplayText(dataRow.GetCell(PaintUnitPartBomColPartName));
                if (string.IsNullOrWhiteSpace(partName))
                {
                    // 兼容旧列布局：零件号在第 0 列
                    partName = GetBomCellDisplayText(dataRow.GetCell(BomExcelPartNameColumnIndex));
                }

                if (string.IsNullOrWhiteSpace(partName)
                    || string.Equals(partName, "返回目录", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partName, "返回上级", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partName, "零件号", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(partName, "序号", StringComparison.OrdinalIgnoreCase)
                    || partName.IndexOf("内部子件", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                // 优先库；再磁盘 / GetJPGThumbnail（与主表同源）
                byte[]? dbPng = TryGetBomThumbnailPngBytes(partName, thumbnailExportFallback);
                bool ok = false;
                if (dbPng != null && dbPng.Length > 0)
                {
                    ok = TryEmbedBomThumbnailInExcelCell(
                        wb,
                        drawingPatriarch,
                        dataRow,
                        PaintUnitPartBomColThumb,
                        r,
                        dbPng,
                        $"零件整机子表「{partName}」");
                }

                if (!ok)
                {
                    ok = TryEmbedTopLevelRowThumbnailFromSavedPng(
                        wb,
                        drawingPatriarch,
                        dataRow,
                        r,
                        partName,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        assemblyFullPath: assemblyFullPath,
                        thumbCol0: PaintUnitPartBomColThumb);
                }

                if (ok)
                {
                    embedded++;
                }
            }

            Console.WriteLine($"[零件整机] 子表「{sheet.SheetName}」嵌入缩略图 {embedded} 张");
        }

        private static int FindPaintUnitPartBomHeaderRowIndex(INpoiSheet sheet)
        {
            if (sheet == null)
            {
                return -1;
            }

            int last = Math.Min(sheet.LastRowNum, 40);
            for (int r = 0; r <= last; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                short lastCell = row.LastCellNum;
                for (int c = 0; c < Math.Max((int)lastCell, 8); c++)
                {
                    string t = GetBomCellDisplayText(row.GetCell(c));
                    if (string.Equals(t, "零件号", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(t, "零件名称", StringComparison.OrdinalIgnoreCase))
                    {
                        return r;
                    }
                }
            }

            return -1;
        }

        public static string NormalizeMaterialPrepPartName(string? partName)
        {
            string name = (partName ?? string.Empty).Trim();
            if (name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                name = Path.GetFileNameWithoutExtension(name) ?? name;
            }

            return name.Trim();
        }

        /// <summary>读取「手动备料」页的当前数量；库不存在或正忙时按空清单导出，不阻断 BOM。</summary>
        public static IReadOnlyDictionary<string, int> LoadManualMaterialPrepQuantities()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string configuredPath = (System.Environment.GetEnvironmentVariable("MANUAL_MATERIAL_PREP_DB_PATH") ?? string.Empty).Trim();
            string dataDir = (System.Environment.GetEnvironmentVariable("SW_DATA_DIR") ?? string.Empty).Trim();
            string dbPath = !string.IsNullOrEmpty(configuredPath)
                ? configuredPath
                : Path.Combine(string.IsNullOrEmpty(dataDir) ? @"E:\my_data" : dataDir, "manual_material_prep.db");

            if (!File.Exists(dbPath))
            {
                Console.WriteLine($"[备料BOM] 手动备料库不存在，备料数量按 0：{dbPath}");
                return result;
            }

            try
            {
                using var connection = new SQLiteConnection($"Data Source={dbPath};Version=3;Read Only=True;");
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT part_name, quantity FROM manual_prep_items";
                using SQLiteDataReader reader = command.ExecuteReader();
                while (reader.Read())
                {
                    string key = NormalizeMaterialPrepPartName(reader["part_name"]?.ToString());
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    int quantity = 0;
                    try { quantity = Math.Max(0, Convert.ToInt32(reader["quantity"], CultureInfo.InvariantCulture)); }
                    catch { }
                    result[key] = result.TryGetValue(key, out int existing)
                        ? existing + quantity
                        : quantity;
                }

                Console.WriteLine($"[备料BOM] 已读取手动备料数量 {result.Count} 项：{dbPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[备料BOM] 读取手动备料库失败，备料数量按 0：{ex.Message}");
            }

            return result;
        }

        /// <summary>在所有零件 BOM 明细页末尾追加「备料数量」列；目录页不改。</summary>
        private static void AddMaterialPrepQuantityColumn(
            XSSFWorkbook wb,
            IReadOnlyDictionary<string, int> prepQuantities,
            ICellStyle centered,
            ICellStyle headerStyle)
        {
            int updatedSheets = 0;
            for (int sheetIndex = 0; sheetIndex < wb.NumberOfSheets; sheetIndex++)
            {
                INpoiSheet sheet = wb.GetSheetAt(sheetIndex);
                int headerRow0 = FindPaintUnitPartBomHeaderRowIndex(sheet);
                if (headerRow0 < 0)
                {
                    continue;
                }

                IRow? headerRow = sheet.GetRow(headerRow0);
                if (headerRow == null)
                {
                    continue;
                }

                int partNameCol = -1;
                int prepCol = -1;
                int headerLast = Math.Max(0, (int)headerRow.LastCellNum);
                for (int c = 0; c < Math.Max(headerLast, 8); c++)
                {
                    string text = GetBomCellDisplayText(headerRow.GetCell(c));
                    if (string.Equals(text, "零件号", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(text, "零件名称", StringComparison.OrdinalIgnoreCase))
                    {
                        partNameCol = c;
                    }
                    else if (string.Equals(text, "备料数量", StringComparison.OrdinalIgnoreCase))
                    {
                        prepCol = c;
                    }
                }

                if (partNameCol < 0)
                {
                    continue;
                }

                if (prepCol < 0)
                {
                    prepCol = Math.Max(PaintUnitPartBomLastCol + 1, headerLast);
                }

                ICell prepHeaderCell = headerRow.GetCell(prepCol) ?? headerRow.CreateCell(prepCol);
                prepHeaderCell.SetCellValue("备料数量");
                prepHeaderCell.CellStyle = headerStyle;
                sheet.SetColumnWidth(prepCol, 10 * 256);

                for (int r = headerRow0 + 1; r <= sheet.LastRowNum; r++)
                {
                    IRow? row = sheet.GetRow(r);
                    if (row == null)
                    {
                        continue;
                    }

                    string partName = NormalizeMaterialPrepPartName(GetBomCellDisplayText(row.GetCell(partNameCol)));
                    if (string.IsNullOrEmpty(partName)
                        || string.Equals(partName, "返回目录", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(partName, "返回上级", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int quantity = prepQuantities.TryGetValue(partName, out int found) ? found : 0;
                    ICell prepCell = row.GetCell(prepCol) ?? row.CreateCell(prepCol);
                    prepCell.SetCellValue(quantity);
                    prepCell.CellStyle = centered;
                }

                // 标题原本合并到「类别」列；新列加入后同步扩展合并范围。
                var expandedMerges = new List<CellRangeAddress>();
                for (int i = sheet.NumMergedRegions - 1; i >= 0; i--)
                {
                    CellRangeAddress region = sheet.GetMergedRegion(i);
                    if (region.FirstColumn == 0
                        && region.LastColumn == PaintUnitPartBomLastCol
                        && region.FirstRow <= headerRow0)
                    {
                        expandedMerges.Add(new CellRangeAddress(
                            region.FirstRow,
                            region.LastRow,
                            region.FirstColumn,
                            prepCol));
                        sheet.RemoveMergedRegion(i);
                    }
                }
                foreach (CellRangeAddress region in expandedMerges)
                {
                    sheet.AddMergedRegion(region);
                }

                updatedSheets++;
            }

            Console.WriteLine($"[备料BOM] 已为 {updatedSheets} 个明细工作表添加「备料数量」列");
        }

        private static string GetBomCellDisplayText(ICell? cell)
        {
            if (cell == null)
            {
                return string.Empty;
            }

            try
            {
                switch (cell.CellType)
                {
                    case CellType.String:
                        return (cell.StringCellValue ?? string.Empty).Trim();
                    case CellType.Numeric:
                        return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture).Trim();
                    case CellType.Boolean:
                        return cell.BooleanCellValue ? "TRUE" : "FALSE";
                    case CellType.Formula:
                        try
                        {
                            return (cell.StringCellValue ?? string.Empty).Trim();
                        }
                        catch
                        {
                            try { return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture).Trim(); }
                            catch { return string.Empty; }
                        }
                    default:
                        return (cell.ToString() ?? string.Empty).Trim();
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void CopyBomCellValue(ICell src, ICell dst)
        {
            if (src == null || dst == null)
            {
                return;
            }

            try
            {
                switch (src.CellType)
                {
                    case CellType.Numeric:
                        if (DateUtil.IsCellDateFormatted(src))
                        {
                            try
                            {
                                DateTime? dt = src.DateCellValue;
                                if (dt.HasValue)
                                {
                                    dst.SetCellValue(dt.Value);
                                }
                                else
                                {
                                    dst.SetCellValue(src.NumericCellValue);
                                }
                            }
                            catch { dst.SetCellValue(src.NumericCellValue); }
                        }
                        else
                        {
                            dst.SetCellValue(src.NumericCellValue);
                        }
                        break;
                    case CellType.String:
                        dst.SetCellValue(src.StringCellValue ?? "");
                        break;
                    case CellType.Boolean:
                        dst.SetCellValue(src.BooleanCellValue);
                        break;
                    case CellType.Formula:
                        try { dst.SetCellFormula(src.CellFormula); } catch { }
                        break;
                    case CellType.Error:
                        try { dst.SetCellErrorValue(src.ErrorCellValue); } catch { }
                        break;
                    case CellType.Blank:
                    default:
                        break;
                }
            }
            catch
            {
                // 单元格复制失败不阻塞整表
            }
        }

        private static bool TryWritePaintUnitPartBomExcel(
            SldWorks? swApp,
            string assemblyDisplayName,
            IReadOnlyList<PaintUnitPartBomSection> sections,
            string excelPath,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            out string? failureReason,
            string? assemblyFullPath = null,
            bool includeMaterialPrepQuantity = false)
        {
            failureReason = null;
            if (sections == null || sections.Count == 0 || string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = sections == null || sections.Count == 0
                    ? "无零件 BOM 数据。"
                    : "Excel 路径无效。";
                return false;
            }

            int totalRows = 0;
            foreach (PaintUnitPartBomSection section in sections)
            {
                if (section?.Rows != null)
                {
                    totalRows += section.Rows.Count;
                }
            }

            if (totalRows == 0)
            {
                failureReason = "无零件 BOM 数据。";
                return false;
            }

            try
            {
                EnsureNpoiRuntimeDependenciesForSolidWorksHost();

                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var wb = new XSSFWorkbook();
                ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                ICellStyle titleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);
                ICellStyle hyperlinkStyle = CreateBomExcelHyperlinkStyle(wb, centered);

                string[] headers = { "序号", "零件号", "缩略图", "数量", "规格尺寸", "类别" };
                const int lastCol = PaintUnitPartBomLastCol;

                // 预先克隆所有「零件整机」对应的源 BOM sheet 到主 workbook；
                // 仅在创建目录 / 整机分段 sheet 之前建好,确保主 BOM 行超链接目标已存在。
                var partWholeMachineSheetNameByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var clonedPartWholeMachineSheetNames = new List<string>();
                var preCloneUsedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "目录" };
                var uniqueWholeMachinePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (PaintUnitPartBomSection section in sections)
                {
                    if (section?.Rows == null)
                    {
                        continue;
                    }

                    foreach (PaintUnitPartBomRow row in section.Rows)
                    {
                        string p = (row.PartWholeMachineBomPath ?? "").Trim();
                        if (!string.IsNullOrEmpty(p))
                        {
                            uniqueWholeMachinePaths.Add(p);
                        }
                    }
                }

                if (uniqueWholeMachinePaths.Count > 0)
                {
                    // path → 零件整机显示名（用于避免工作表名直接用整机名）
                    var rootPartNameByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (PaintUnitPartBomSection section in sections)
                    {
                        if (section?.Rows == null)
                        {
                            continue;
                        }

                        foreach (PaintUnitPartBomRow row in section.Rows)
                        {
                            string p = (row.PartWholeMachineBomPath ?? "").Trim();
                            string n = (row.PartName ?? "").Trim();
                            if (!string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(n) && !rootPartNameByPath.ContainsKey(p))
                            {
                                rootPartNameByPath[p] = n;
                            }
                        }
                    }

                    int cloneIndex = 0;
                    foreach (string srcPath in uniqueWholeMachinePaths)
                    {
                        cloneIndex++;
                        string prefix = $"零件整机{cloneIndex}";
                        rootPartNameByPath.TryGetValue(srcPath, out string? rootName);
                        if (TryCloneSheetsFromXlsx(
                            wb,
                            srcPath,
                            prefix,
                            preCloneUsedNames,
                            out List<string> cloned,
                            out string? cloneErr,
                            rootPartName: rootName))
                        {
                            if (cloned.Count > 0)
                            {
                                partWholeMachineSheetNameByPath[srcPath] = cloned[0];
                                clonedPartWholeMachineSheetNames.AddRange(cloned);
                                Console.WriteLine($"[零件整机] 已合并源 BOM: {srcPath} → sheet「{cloned[0]}」（共 {cloned.Count} 页，整机名={rootName ?? ""}）");
                            }
                        }
                        else
                        {
                            Console.WriteLine($"[零件整机] 合并源 BOM 失败（行将不连接）: {cloneErr}");
                        }
                    }
                }

                bool multipleSections = sections.Count > 1
                    || (sections.Count == 1
                        && !string.Equals(
                            sections[0].SectionTitle?.Trim(),
                            assemblyDisplayName?.Trim(),
                            StringComparison.OrdinalIgnoreCase));

                if (multipleSections)
                {
                    var sectionSheets = new List<(PaintUnitPartBomSection Section, string SheetName)>();
                    var sectionsNeedingOwnSheet = new List<(PaintUnitPartBomSection Section, string SheetName)>();
                    var usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "目录" };
                    foreach (string preName in preCloneUsedNames)
                    {
                        if (!preName.Equals("目录", StringComparison.OrdinalIgnoreCase))
                        {
                            usedSheetNames.Add(preName);
                        }
                    }

                    foreach (PaintUnitPartBomSection section in sections)
                    {
                        if (section.Rows == null || section.Rows.Count == 0)
                        {
                            continue;
                        }

                        // 零件整机：已嵌套子表时，不生成同名分段「目录页」，目录直达子表
                        if (TryResolvePartWholeMachineSectionTargetSheet(
                                section,
                                partWholeMachineSheetNameByPath,
                                out string nestedSheetName))
                        {
                            sectionSheets.Add((section, nestedSheetName));
                            Console.WriteLine(
                                $"[零件整机] 跳过同名分段目录页「{section.SectionTitle}」，目录直达子表「{nestedSheetName}」");
                            continue;
                        }

                        string sectionLabel = string.IsNullOrEmpty(section.SectionTitle) ? "其它" : section.SectionTitle;
                        string sheetName = MakeUniqueExcelSheetName(sectionLabel, usedSheetNames);
                        sectionSheets.Add((section, sheetName));
                        sectionsNeedingOwnSheet.Add((section, sheetName));
                    }

                    if (sectionSheets.Count == 0)
                    {
                        failureReason = "无零件 BOM 数据。";
                        wb.Close();
                        return false;
                    }

                    INpoiSheet indexSheet = wb.CreateSheet("目录");
                    WriteWholeMachinePartBomIndexSheet(
                        wb,
                        indexSheet,
                        assemblyDisplayName,
                        sectionSheets,
                        titleMerged,
                        centered,
                        hyperlinkStyle,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        assemblyFullPath);

                    foreach ((PaintUnitPartBomSection section, string sheetName) in sectionsNeedingOwnSheet)
                    {
                        INpoiSheet sectionSheet = wb.CreateSheet(sheetName);
                        ApplyPaintUnitPartBomSheetColumnWidths(sectionSheet);
                        WritePaintUnitPartBomSectionToSheet(
                            wb,
                            sectionSheet,
                            section,
                            startRow0: -1,
                            writeSectionTitle: true,
                            titleMerged,
                            centered,
                            headers,
                            lastCol,
                            thumbnailDirectory,
                            thumbnailExportFallback,
                            assemblyFullPath,
                            writeBackToIndexLink: true,
                            indexSheetName: "目录",
                            hyperlinkStyle,
                            usedSheetNames,
                            partWholeMachineSheetNameByPath);
                    }
                }
                else
                {
                    INpoiSheet sheet = wb.CreateSheet("零件BOM");
                    ApplyPaintUnitPartBomSheetColumnWidths(sheet);
                    var usedSheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "零件BOM" };
                    foreach (string preName in preCloneUsedNames)
                    {
                        if (!preName.Equals("零件BOM", StringComparison.OrdinalIgnoreCase))
                        {
                            usedSheetNames.Add(preName);
                        }
                    }

                    int excelRow0 = 0;
                    IRow rootTitleRow = sheet.CreateRow(excelRow0);
                    ICell asmTitleCell = rootTitleRow.CreateCell(0);
                    asmTitleCell.SetCellValue(assemblyDisplayName);
                    asmTitleCell.CellStyle = titleMerged;
                    for (int c = 1; c <= lastCol; c++)
                    {
                        rootTitleRow.CreateCell(c).CellStyle = titleMerged;
                    }

                    sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, lastCol));

                    foreach (PaintUnitPartBomSection section in sections)
                    {
                        if (section.Rows == null || section.Rows.Count == 0)
                        {
                            continue;
                        }

                        excelRow0 = WritePaintUnitPartBomSectionToSheet(
                            wb,
                            sheet,
                            section,
                            excelRow0,
                            writeSectionTitle: false,
                            titleMerged,
                            centered,
                            headers,
                            lastCol,
                            thumbnailDirectory,
                            thumbnailExportFallback,
                            assemblyFullPath,
                            writeBackToIndexLink: false,
                            indexSheetName: "目录",
                            hyperlinkStyle,
                            usedSheetNames,
                            partWholeMachineSheetNameByPath);
                    }
                }

                // 零件整机子表：返回目录 + 缩略图（与装配体整机分段 sheet 一致）
                if (clonedPartWholeMachineSheetNames.Count > 0)
                {
                    FinalizeClonedPartWholeMachineSheets(
                        wb,
                        clonedPartWholeMachineSheetNames,
                        backLinkSheetName: multipleSections ? "目录" : "零件BOM",
                        hyperlinkStyle,
                        centered,
                        titleMerged,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                        assemblyFullPath);
                }

                if (includeMaterialPrepQuantity)
                {
                    IReadOnlyDictionary<string, int> prepQuantities = LoadManualMaterialPrepQuantities();
                    AddMaterialPrepQuantityColumn(wb, prepQuantities, centered, titleMerged);
                }

                // 收尾：把「目录」sheet 调到第 0 位（预克隆的「零件整机N-…」、section sheet 创建顺序可能排在目录前面），
                // 同时把活动 sheet 设为「目录」，让用户打开 Excel 直接看到目录而不是某个预克隆 sheet。
                int totalSheets = wb.NumberOfSheets;
                string firstSheetName = multipleSections ? "目录" : "零件BOM";
                if (totalSheets > 1)
                {
                    try
                    {
                        if (multipleSections)
                        {
                            int idx = wb.GetSheetIndex("目录");
                            if (idx > 0)
                            {
                                wb.SetSheetOrder("目录", 0);
                            }
                        }

                        wb.SetActiveSheet(0);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[零件BOM] 调整 sheet 顺序/活动 sheet 失败：{ex.Message}");
                    }
                }

                _ = firstSheetName; // 仅用于可读性,实际顺序由 multipleSections 分支决定

                using (var fsOut = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fsOut);
                }

                wb.Close();
                Console.WriteLine(
                    multipleSections
                        ? $"已写入零件 BOM Excel：{excelPath}（目录 + {sections.Count} 个整机工作表、{totalRows} 行）"
                        : $"已写入零件 BOM Excel：{excelPath}（{totalRows} 行）");
                return true;
            }
            catch (Exception ex)
            {
                Exception root = ex;
                while (root.InnerException != null)
                {
                    root = root.InnerException;
                }

                failureReason = root.Message;
                Console.WriteLine($"写入零件 BOM Excel 失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>优先装配树分组，失败时回退 SW 缩进 BOM 表。</summary>
        private static bool TryCollectHierarchicalAssemblyBomGroups(
            SldWorks swApp,
            ModelDoc2 swModel,
            string fullPath,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            out List<HierarchicalAssemblyBomGroup> groups)
        {
            groups = BuildHierarchicalAssemblyGroupsFromTree(
                (AssemblyDoc)swModel,
                bomPartsForExport,
                fullPath);
            if (groups.Count > 0)
            {
                Console.WriteLine("=== 层级 BOM：数据源 = 装配树（仅一级子装配体，供表回退）===");
                return true;
            }

            if (TryBuildHierarchicalGroupsFromBomTable(
                    swApp,
                    swModel,
                    bomPartsForExport,
                    out groups,
                    out string? tableReason))
            {
                Console.WriteLine("=== 层级 BOM：数据源 = SW 缩进 BOM 表（装配树未解析到子装配体组时的回退）===");
                return true;
            }

            if (!string.IsNullOrWhiteSpace(tableReason))
            {
                Console.WriteLine($"层级 BOM：{tableReason}");
            }

            groups = new List<HierarchicalAssemblyBomGroup>();
            return false;
        }

        /// <summary>层级 BOM 专用：<see cref="ModelDoc2.SaveBMP"/> → PNG（与 1011 一致）。</summary>
        private static void ExportHierarchicalBomThumbnails(
            SldWorks swApp,
            string assemblyFullPath,
            IEnumerable<BomPartExportInfo> bomParts,
            bool skipExistingThumbnailFiles = true,
            IReadOnlyList<string>? sharedExistingThumbnailDirectories = null)
        {
            ExportBomModelThumbnails(
                swApp,
                assemblyFullPath,
                bomParts,
                skipExistingThumbnailFiles,
                hierarchicalAssemblyMode: true,
                sharedExistingThumbnailDirectories: sharedExistingThumbnailDirectories);
        }

        /// <summary>
        /// 顶层 BOM Excel：第 1 行总装名称（合并无图）；第 2 行列名；以下 = 第一级组件 + SaveBMP PNG。
        /// </summary>
        private static bool TryWriteTopLevelAssemblyBomExcel(
            SldWorks? swApp,
            string assemblyDisplayName,
            IReadOnlyList<TopLevelBomExportRow> topRows,
            string excelPath,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            Dictionary<string, bool> dwgFileCache,
            out string? failureReason,
            string? dwgAssemblyDirectory = null,
            string? assemblyFullPath = null,
            IReadOnlyDictionary<string, int>? wholeMachineSetCountByName = null,
            bool includeMaterialPrepQuantity = false)
        {
            failureReason = null;
            if (topRows == null || topRows.Count == 0 || string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = topRows == null || topRows.Count == 0
                    ? "无顶层 BOM 数据。"
                    : "Excel 路径无效。";
                return false;
            }

            try
            {
                EnsureNpoiRuntimeDependenciesForSolidWorksHost();

                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string? dwgRoot = string.IsNullOrWhiteSpace(dwgAssemblyDirectory) ? dir : dwgAssemblyDirectory;

                var wb = new XSSFWorkbook();
                INpoiSheet sheet = wb.CreateSheet("BOM");
                sheet.SetColumnWidth(BomExcelPartNameColumnIndex, 42 * 256);
                sheet.SetColumnWidth(BomExcelThumbnailColumnIndex, 16 * 256);
                sheet.SetColumnWidth(2, 10 * 256);
                if (includeMaterialPrepQuantity)
                {
                    sheet.SetColumnWidth(4, 10 * 256);
                }
                sheet.SetColumnWidth(3, 16 * 256);

                ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                ICellStyle titleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);

                IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();
                int excelRow0 = 0;
                IRow rootTitleRow = sheet.CreateRow(excelRow0);
                ICell asmTitleCell = rootTitleRow.CreateCell(0);
                asmTitleCell.SetCellValue(assemblyDisplayName);
                asmTitleCell.CellStyle = titleMerged;
                rootTitleRow.CreateCell(1).CellStyle = titleMerged;
                rootTitleRow.CreateCell(2).CellStyle = titleMerged;
                rootTitleRow.CreateCell(3).CellStyle = titleMerged;
                if (includeMaterialPrepQuantity)
                {
                    rootTitleRow.CreateCell(4).CellStyle = titleMerged;
                }
                int lastCol = includeMaterialPrepQuantity ? 4 : 3;
                sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, lastCol));

                excelRow0++;
                IRow columnHeaderRow = sheet.CreateRow(excelRow0);
                string[] headers = includeMaterialPrepQuantity
                    ? new[] { "零件号", "缩略图", "数量", "喷漆颜色", "备料数" }
                    : new[] { "零件号", "缩略图", "数量", "喷漆颜色" };
                IReadOnlyDictionary<string, int> prepQuantities = includeMaterialPrepQuantity
                    ? LoadManualMaterialPrepQuantities()
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < headers.Length; c++)
                {
                    ICell hc = columnHeaderRow.CreateCell(c);
                    hc.SetCellValue(headers[c]);
                    hc.CellStyle = titleMerged;
                }

                bool hasWholeMachineGroups = false;
                foreach (TopLevelBomExportRow row in topRows)
                {
                    if (!string.IsNullOrWhiteSpace(row.WholeMachineGroup))
                    {
                        hasWholeMachineGroups = true;
                        break;
                    }
                }

                var groupOrder = new List<string>();
                var rowsByGroup = new Dictionary<string, List<TopLevelBomExportRow>>(StringComparer.OrdinalIgnoreCase);
                foreach (TopLevelBomExportRow row in topRows)
                {
                    string group = row.WholeMachineGroup?.Trim() ?? string.Empty;
                    if (!rowsByGroup.TryGetValue(group, out List<TopLevelBomExportRow>? bucket))
                    {
                        bucket = new List<TopLevelBomExportRow>();
                        rowsByGroup[group] = bucket;
                        groupOrder.Add(group);
                    }

                    bucket.Add(row);
                }

                foreach (string group in groupOrder)
                {
                    if (!rowsByGroup.TryGetValue(group, out List<TopLevelBomExportRow>? bucket) || bucket.Count == 0)
                    {
                        continue;
                    }

                    if (hasWholeMachineGroups)
                    {
                        excelRow0++;
                        IRow groupRow = sheet.CreateRow(excelRow0);
                        ICell groupCell = groupRow.CreateCell(0);
                        string groupTitle = string.IsNullOrEmpty(group) ? "其它" : group;
                        if (!string.IsNullOrEmpty(group)
                            && wholeMachineSetCountByName?.TryGetValue(group, out int groupSetCount) == true
                            && groupSetCount > 1)
                        {
                            groupTitle = $"{group}  {groupSetCount}套";
                        }

                        groupCell.SetCellValue(groupTitle);
                        groupCell.CellStyle = titleMerged;
                        for (int c = 1; c <= lastCol; c++)
                        {
                            groupRow.CreateCell(c).CellStyle = titleMerged;
                        }

                        sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, lastCol));
                    }

                    foreach (TopLevelBomExportRow row in bucket)
                    {
                        excelRow0++;
                        IRow dataRow = sheet.CreateRow(excelRow0);

                        ICell nameCell = dataRow.CreateCell(BomExcelPartNameColumnIndex);
                        nameCell.SetCellValue(row.DisplayName);
                        nameCell.CellStyle = centered;

                        string qtyText = row.Quantity > 0 ? row.Quantity.ToString() : "";

                        ICell qtyCell = dataRow.CreateCell(2);
                        qtyCell.SetCellValue(qtyText);
                        qtyCell.CellStyle = centered;

                        ICell paintColorCell = dataRow.CreateCell(3);
                        paintColorCell.SetCellValue(row.PaintColor);
                        paintColorCell.CellStyle = centered;

                        if (includeMaterialPrepQuantity)
                        {
                            string prepKey = NormalizeMaterialPrepPartName(row.DisplayName);
                            int prepQuantity = prepQuantities.TryGetValue(prepKey, out int found) ? found : 0;
                            ICell prepCell = dataRow.CreateCell(4);
                            prepCell.SetCellValue(prepQuantity);
                            prepCell.CellStyle = centered;
                        }

                        TryEmbedTopLevelRowThumbnailFromSavedPng(
                            wb,
                            drawingPatriarch,
                            dataRow,
                            excelRow0,
                            row.DisplayName,
                            thumbnailDirectory,
                            thumbnailExportFallback,
                            assemblyFullPath: assemblyFullPath);

                        EnsureBomExcelRowCellStyles(dataRow, 0, lastCol, centered);
                    }
                }

                using (var fsOut = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fsOut);
                }

                wb.Close();
                Console.WriteLine($"已写入顶层 BOM Excel：{excelPath}（总装「{assemblyDisplayName}」+ {topRows.Count} 项）");
                return true;
            }
            catch (Exception ex)
            {
                Exception root = ex;
                while (root.InnerException != null)
                {
                    root = root.InnerException;
                }

                failureReason = root.Message;
                Console.WriteLine($"写入顶层 BOM Excel 失败：{ex.Message}");
                return false;
            }
        }

        private static Dictionary<string, bool> ScanDwgFilesForBomExport(IEnumerable<string> drawingSearchRoots)
        {
            var dwgFileCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (string searchRoot in drawingSearchRoots)
            {
                if (!Directory.Exists(searchRoot))
                {
                    continue;
                }

                foreach (string dwgFile in Directory.EnumerateFiles(searchRoot, "*.dwg", SearchOption.AllDirectories))
                {
                    string fileNameWithoutExt = Path.GetFileNameWithoutExtension(dwgFile);
                    dwgFileCache[fileNameWithoutExt] = true;
                    string cleanName = fileNameWithoutExt.Replace(" ", "").Replace("-", "").Replace("_", "");
                    dwgFileCache[cleanName] = true;
                }
            }

            return dwgFileCache;
        }

        /// <summary>
        /// 判断 BOM 行是否已有工程图 DWG（与 <see cref="run"/> 中逻辑一致：预扫缓存 + <see cref="DwgOutputPaths"/> 路径）。
        /// </summary>
        private static bool TryResolveBomRowDwgExported(
            string partDisplayName,
            Dictionary<string, bool> dwgFileCache,
            IEnumerable<BomPartExportInfo>? bomParts,
            string? assemblyDirectoryForDwg,
            SldWorks? swApp)
        {
            if (!string.IsNullOrWhiteSpace(partDisplayName))
            {
                if (dwgFileCache.ContainsKey(partDisplayName))
                {
                    return true;
                }

                string cleanPartName = partDisplayName.Replace(" ", "").Replace("-", "").Replace("_", "");
                if (dwgFileCache.ContainsKey(cleanPartName))
                {
                    return true;
                }
            }

            BomPartExportInfo? info = FindBomPartExportInfoByDisplayName(partDisplayName, bomParts);
            string modelPath = info?.PartPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            {
                return false;
            }

            if (TryDwgExistsForModelPathQuick(modelPath, assemblyDirectoryForDwg))
            {
                return true;
            }

            if (swApp == null)
            {
                return false;
            }

            try
            {
                string fullTarget = Path.GetFullPath(modelPath);
                ModelDoc2? partDoc = TryGetAlreadyOpenModelByPath(swApp, fullTarget);
                if (partDoc != null
                    && DwgOutputPaths.ExportedDrawingDwgExists(modelPath, partDoc, assemblyDirectoryForDwg))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveBomRowDwgExported({partDisplayName}): {ex.Message}");
            }

            return false;
        }

        /// <summary>
        /// 不打开模型，按 drw2dwg 常见输出目录检查 DWG 是否已存在。
        /// 传入装配体目录时只扫装配体侧「钣金\工程图|CNC|焊接」与「机加」，不认零件目录下的 DWG。
        /// </summary>
        private static bool TryDwgExistsForModelPathQuick(string modelPath, string? assemblyDirectoryOverride)
        {
            string? dir = Path.GetDirectoryName(modelPath);
            string baseName = Path.GetFileNameWithoutExtension(modelPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
            {
                return false;
            }

            try
            {
                // 零件出图状态 / BOM：以装配体目录为准
                if (!string.IsNullOrWhiteSpace(assemblyDirectoryOverride))
                {
                    return DwgOutputPaths.AssemblySideDrawingDwgExists(modelPath, assemblyDirectoryOverride.Trim());
                }

                // 无装配体上下文（工具栏单件）：兼容零件旁旧路径
                string besideDwg = Path.Combine(dir, baseName + ".dwg");
                if (File.Exists(besideDwg))
                {
                    return true;
                }

                var settings = DwgOutputPaths.Get();
                string engUnderPart = Path.Combine(DwgOutputPaths.ResolveOutputRoot(dir), settings.EngineeringFolder);
                if (DwgFileExistsInFolderTree(engUnderPart, baseName))
                {
                    return true;
                }

                string cncUnderPart = Path.Combine(DwgOutputPaths.ResolveOutputRoot(dir), settings.CncFolder);
                if (DwgFileExistsInFolderTree(cncUnderPart, baseName))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryDwgExistsForModelPathQuick: {ex.Message}");
            }

            return false;
        }

        private static bool DwgFileExistsInFolderTree(string folder, string baseName)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(baseName) || !Directory.Exists(folder))
            {
                return false;
            }

            if (File.Exists(Path.Combine(folder, baseName + ".dwg")))
            {
                return true;
            }

            if (Directory.GetFiles(folder, baseName + "_*.dwg").Length > 0)
            {
                return true;
            }

            try
            {
                foreach (string sub in Directory.GetDirectories(folder))
                {
                    if (File.Exists(Path.Combine(sub, baseName + ".dwg")))
                    {
                        return true;
                    }

                    if (Directory.GetFiles(sub, baseName + "_*.dwg").Length > 0)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DwgFileExistsInFolderTree({folder}): {ex.Message}");
            }

            return false;
        }

        private static bool IsComponentSubAssembly(Component2 component, bool resolveLightweight = true)
        {
            string path = component.GetPathName()?.Trim() ?? "";
            if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!resolveLightweight)
            {
                return false;
            }

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            return doc?.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY;
        }

        private static bool IsComponentPart(Component2 component, bool resolveLightweight = true)
        {
            string path = component.GetPathName()?.Trim() ?? "";
            if (path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!resolveLightweight)
            {
                return false;
            }

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            return doc?.GetType() == (int)swDocumentTypes_e.swDocPART;
        }

        /// <summary>
        /// 装配体组件名 ↔ BOM 零件名列：同名 .sldasm 与 .sldprt 并存时优先登记零件，避免出图状态/K 因子误打开装配体（无板厚）。
        /// 同时写入 <paramref name="assemblyByName"/>，供层级 BOM/整机识别在同名冲突时取回装配体。
        /// </summary>
        private static void RegisterComponentForBomMap(
            Dictionary<string, Component2> componentMap,
            Component2 component,
            Dictionary<string, Component2>? assemblyByName = null)
        {
            if (IsComponentEffectivelySuppressed(component))
            {
                return;
            }

            string componentName = NormalizeComponentLeafNameForBomMatch(component.Name2);
            if (string.IsNullOrEmpty(componentName))
            {
                return;
            }

            if (!componentMap.TryGetValue(componentName, out Component2? existing))
            {
                componentMap[componentName] = component;
            }
            else if (IsComponentPart(component, resolveLightweight: false)
                && !IsComponentPart(existing, resolveLightweight: false))
            {
                componentMap[componentName] = component;
            }

            RegisterAssemblyNameForBomMap(assemblyByName, componentName, component);

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            string partPath = doc?.GetPathName()?.Trim() ?? component.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(partPath))
            {
                return;
            }

            string fileStem = Path.GetFileNameWithoutExtension(partPath);
            if (!string.Equals(fileStem, componentName, StringComparison.OrdinalIgnoreCase))
            {
                RegisterComponentAliasForBomMap(componentMap, fileStem, component);
                RegisterAssemblyNameForBomMap(assemblyByName, fileStem, component);
            }

            string configName = component.ReferencedConfiguration?.Trim() ?? "";
            if (!string.IsNullOrEmpty(configName)
                && !string.Equals(configName, componentName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(configName, fileStem, StringComparison.OrdinalIgnoreCase))
            {
                RegisterComponentAliasForBomMap(componentMap, configName, component);
                RegisterAssemblyNameForBomMap(assemblyByName, configName, component);
            }
        }

        private static void TryRegisterBomPartExportFromComponent(
            Component2 component,
            string displayName,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            if (component == null || string.IsNullOrWhiteSpace(displayName))
            {
                return;
            }

            if (IsComponentEffectivelySuppressed(component))
            {
                return;
            }

            TryResolveLightweightComponentForBomFilter(component);
            ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
            string partPath = doc?.GetPathName() ?? component.GetPathName() ?? "";
            if (string.IsNullOrEmpty(partPath))
            {
                return;
            }

            string rowKey = MakeBomPartExportRowKey(partPath, displayName);
            if (string.IsNullOrEmpty(rowKey) || bomPartsForExport.ContainsKey(rowKey))
            {
                return;
            }

            bomPartsForExport[rowKey] = new BomPartExportInfo
            {
                PartName = displayName,
                PartPath = partPath,
                ReferencedConfiguration = component.ReferencedConfiguration ?? "",
                Category = IsComponentSubAssembly(component) ? "组合件" : "其他"
            };
        }

        private sealed class HierarchicalGroupAccumulator
        {
            public int HeaderInstanceCount;
        }

        /// <summary>根装配体下仅顶层子装配体（<see cref="AssemblyDoc.GetComponents"/> 参数 true = 仅第一级，false 会递归全部零件）。</summary>
        private static List<Component2> GetTopLevelSubAssemblies(AssemblyDoc swAssembly)
        {
            var result = new List<Component2>();
            object[]? topComponents = swAssembly.GetComponents(true) as object[];
            if (topComponents == null)
            {
                return result;
            }

            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 comp && IsComponentSubAssembly(comp, resolveLightweight: true))
                {
                    result.Add(comp);
                }
            }

            // SW API 返回顺序常与特征树显示相反：反转后为总装配体自上而下（树顶 → Excel 靠前行）。
            if (result.Count > 1)
            {
                result.Reverse();
            }

            return result;
        }

        /// <summary>层级表：登记一级子装配体(.sldasm)。</summary>
        private static void TryRegisterHierarchicalComponentForThumbnail(
            Component2 component,
            string displayName,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            string? excludeMainAssemblyPath)
        {
            if (component == null || string.IsNullOrWhiteSpace(displayName))
            {
                return;
            }

            string partPath = component.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(partPath))
            {
                return;
            }

            string ext = Path.GetExtension(partPath);
            bool isPart = string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase);
            bool isAsm = string.Equals(ext, ".sldasm", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isAsm)
            {
                return;
            }

            if (isAsm && !string.IsNullOrWhiteSpace(excludeMainAssemblyPath))
            {
                try
                {
                    if (string.Equals(
                            Path.GetFullPath(partPath),
                            Path.GetFullPath(excludeMainAssemblyPath),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }
                catch
                {
                    // 忽略
                }
            }

            string rowKey = MakeBomPartExportRowKey(partPath, displayName);
            if (string.IsNullOrEmpty(rowKey) || bomPartsForExport.ContainsKey(rowKey))
            {
                return;
            }

            bomPartsForExport[rowKey] = new BomPartExportInfo
            {
                PartName = displayName,
                PartPath = partPath,
                ReferencedConfiguration = component.ReferencedConfiguration ?? "",
                Category = isAsm ? "组合件" : "其他"
            };
        }

        /// <summary>按顶层子装配体分组：仅标题行（供 BOM 表回退），不含二级零件。</summary>
        private static List<HierarchicalAssemblyBomGroup> BuildHierarchicalAssemblyGroupsFromTree(
            AssemblyDoc swAssembly,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            string mainAssemblyFullPath)
        {
            var groups = new List<HierarchicalAssemblyBomGroup>();
            List<Component2> topSubAssemblies = GetTopLevelSubAssemblies(swAssembly);
            if (topSubAssemblies.Count == 0)
            {
                Console.WriteLine("层级 BOM：顶层无子装配体（GetComponents(true) 未识别到 .sldasm）。");
                return groups;
            }

            Console.WriteLine($"层级 BOM：按需扫描 {topSubAssemblies.Count} 个顶层子装配体（不遍历整棵深层树）。");

            var accByHeader = new Dictionary<string, HierarchicalGroupAccumulator>(StringComparer.OrdinalIgnoreCase);
            var groupOrder = new List<string>();
            foreach (Component2 subAsmComp in topSubAssemblies)
            {
                PumpStaMessagesIfHosted();
                string headerName = NormalizeComponentLeafNameForBomMatch(subAsmComp.Name2);
                if (string.IsNullOrWhiteSpace(headerName))
                {
                    continue;
                }

                if (!accByHeader.TryGetValue(headerName, out HierarchicalGroupAccumulator? acc))
                {
                    acc = new HierarchicalGroupAccumulator();
                    accByHeader[headerName] = acc;
                    groupOrder.Add(headerName);
                    TryRegisterHierarchicalComponentForThumbnail(
                        subAsmComp,
                        headerName,
                        bomPartsForExport,
                        mainAssemblyFullPath);
                }

                acc.HeaderInstanceCount++;
            }

            int rowIndex = 0;
            foreach (string headerName in groupOrder)
            {
                if (!accByHeader.TryGetValue(headerName, out HierarchicalGroupAccumulator? acc))
                {
                    continue;
                }

                int headerQty = acc.HeaderInstanceCount;
                rowIndex++;
                var headerRow = new HierarchicalBomTableRow(
                    rowIndex,
                    0,
                    headerName,
                    headerQty,
                    (int)swDocumentTypes_e.swDocASSEMBLY);

                groups.Add(new HierarchicalAssemblyBomGroup(headerRow, Array.Empty<HierarchicalBomTableRow>()));
                Console.WriteLine($"层级 BOM 组：{headerName} ×{headerQty}套");
            }

            return groups;
        }

        private static void CaptureBomItemNumbersByRow(
            TableAnnotation table,
            int bomDataRowCount,
            Dictionary<int, string> itemNumbersByRow)
        {
            itemNumbersByRow.Clear();
            int itemCol = FindItemNumberColumnIndex0Based(table);
            if (itemCol < 0)
            {
                Console.WriteLine("提示：层级 BOM 未找到「项目号」列，将按零件名列前导空格推断缩进。");
                return;
            }

            for (int bomRow = 1; bomRow <= bomDataRowCount; bomRow++)
            {
                itemNumbersByRow[bomRow] = SafeGetBomCellText(table, bomRow, itemCol).Trim();
            }
        }

        /// <summary>由项目号「1 / 1.1 / 1.1.2」得到缩进层级（点数）。</summary>
        private static int GetBomItemIndentLevel(string? itemNumber, string? partNameFallback)
        {
            if (!string.IsNullOrWhiteSpace(itemNumber))
            {
                string s = itemNumber.Trim();
                int dots = 0;
                foreach (char c in s)
                {
                    if (c == '.')
                    {
                        dots++;
                    }
                }

                return dots;
            }

            if (string.IsNullOrEmpty(partNameFallback))
            {
                return -1;
            }

            int leadingSpaces = 0;
            foreach (char c in partNameFallback)
            {
                if (c == ' ')
                {
                    leadingSpaces++;
                }
                else
                {
                    break;
                }
            }

            return leadingSpaces > 0 ? Math.Max(0, leadingSpaces / 2) : 0;
        }

        private static bool TryReadBomRowQuantity(TableAnnotation table, BomColumnIndices bomCols, int bomRow, out int quantity)
        {
            quantity = 0;
            string itemCountText = SafeGetBomCellText(table, bomRow, bomCols.Qty).Trim();
            if (string.IsNullOrEmpty(itemCountText) && bomCols.QtyFallbackRead >= 0)
            {
                itemCountText = SafeGetBomCellText(table, bomRow, bomCols.QtyFallbackRead).Trim();
            }

            if (string.IsNullOrEmpty(itemCountText))
            {
                return false;
            }

            return int.TryParse(itemCountText, out quantity);
        }

        private static int ResolveBomRowDocType(
            string partName,
            bool hasBomChildren,
            Dictionary<string, Component2> componentMap,
            Dictionary<string, Component2>? assemblyByName)
        {
            bool hasAsm = assemblyByName != null
                && TryResolveComponentForHierarchicalBomRow(
                    partName,
                    preferAssembly: true,
                    componentMap,
                    assemblyByName,
                    out Component2? asmComp)
                && asmComp != null
                && IsComponentSubAssembly(asmComp, resolveLightweight: false);

            bool hasPreferred = TryFindComponentForBomPartName(partName, componentMap, out Component2? preferred)
                && preferred != null;
            bool preferredIsPart = hasPreferred && IsComponentPart(preferred, resolveLightweight: false);
            bool preferredIsAsm = hasPreferred && IsComponentSubAssembly(preferred, resolveLightweight: false);

            // 同名冲突：有 BOM 子级 → 装配体行；叶子 → 零件行
            if (hasAsm && preferredIsPart)
            {
                return hasBomChildren
                    ? (int)swDocumentTypes_e.swDocASSEMBLY
                    : (int)swDocumentTypes_e.swDocPART;
            }

            if (hasAsm || preferredIsAsm)
            {
                return (int)swDocumentTypes_e.swDocASSEMBLY;
            }

            if (preferredIsPart)
            {
                return (int)swDocumentTypes_e.swDocPART;
            }

            return -1;
        }

        private static List<HierarchicalBomTableRow> CollectHierarchicalBomTableRows(
            TableAnnotation table,
            BomColumnIndices bomCols,
            int bomDataRowCount,
            Dictionary<int, string> itemNumbersByRow,
            Dictionary<string, Component2> componentMap,
            Dictionary<string, Component2>? assemblyByName = null)
        {
            var provisional = new List<(int BomRow, int Indent, string PartName, int Qty)>();
            for (int bomRow = 1; bomRow <= bomDataRowCount; bomRow++)
            {
                string rawPartName = SafeGetBomCellText(table, bomRow, bomCols.PartName);
                string partName = rawPartName.Trim().Replace("=", "");
                if (string.IsNullOrEmpty(partName) || IsLikelyBomHeaderTitleCell(partName))
                {
                    continue;
                }

                // 如果 BOM 零件号列显示的是引用配置名（如 "80"），替换为磁盘文件名，避免配置名当作零件名。
                // 同名冲突时优先按装配体解析文件名（配置名多见于装配体引用）。
                bool preferAsmForName = assemblyByName != null
                    && assemblyByName.ContainsKey(partName);
                if (TryResolveComponentForHierarchicalBomRow(
                        partName,
                        preferAsmForName,
                        componentMap,
                        assemblyByName,
                        out Component2? component)
                    && component != null
                    && TryResolveBomComponentDiskPath(component, out string componentPath))
                {
                    string fileStem = Path.GetFileNameWithoutExtension(componentPath);
                    string referencedConfig = component.ReferencedConfiguration?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(fileStem)
                        && string.Equals(partName, referencedConfig, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(partName, fileStem, StringComparison.OrdinalIgnoreCase))
                    {
                        partName = fileStem;
                    }
                }

                itemNumbersByRow.TryGetValue(bomRow, out string? itemNo);
                int indent = GetBomItemIndentLevel(itemNo, rawPartName);
                if (indent < 0)
                {
                    continue;
                }

                int qty = 0;
                TryReadBomRowQuantity(table, bomCols, bomRow, out qty);
                provisional.Add((bomRow, indent, partName, qty));
            }

            var rows = new List<HierarchicalBomTableRow>(provisional.Count);
            for (int i = 0; i < provisional.Count; i++)
            {
                (int bomRow, int indent, string partName, int qty) = provisional[i];
                bool hasBomChildren = i + 1 < provisional.Count
                    && provisional[i + 1].Indent > indent;
                int docType = ResolveBomRowDocType(partName, hasBomChildren, componentMap, assemblyByName);
                rows.Add(new HierarchicalBomTableRow(bomRow, indent, partName, qty, docType));
            }

            return rows;
        }

        /// <summary>为 Excel 分组行登记缩略图（仅一级子装配体）。</summary>
        private static void RegisterHierarchicalGroupPartsForExport(
            IReadOnlyList<HierarchicalAssemblyBomGroup> groups,
            Dictionary<string, Component2> componentMap,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            if (groups == null || groups.Count == 0)
            {
                return;
            }

            foreach (HierarchicalAssemblyBomGroup group in groups)
            {
                if (componentMap.TryGetValue(group.Header.PartName, out Component2? headerComp))
                {
                    TryRegisterHierarchicalComponentForThumbnail(
                        headerComp,
                        group.Header.PartName,
                        bomPartsForExport,
                        null);
                }
            }

            Console.WriteLine($"层级 BOM：登记缩略图 {bomPartsForExport.Count} 项（{groups.Count} 个一级子装配体）。");
        }

        /// <summary>装配体层级 BOM 导出行（缩进 BOM + 项目号层级）。</summary>
        private readonly struct HierarchicalBomTableRow
        {
            public int BomRowIndex { get; }
            public int IndentLevel { get; }
            public string PartName { get; }
            public int Quantity { get; }
            public int DocType { get; }

            public HierarchicalBomTableRow(int bomRowIndex, int indentLevel, string partName, int quantity, int docType)
            {
                BomRowIndex = bomRowIndex;
                IndentLevel = indentLevel;
                PartName = partName ?? "";
                Quantity = quantity;
                DocType = docType;
            }

            public bool IsAssembly => DocType == (int)swDocumentTypes_e.swDocASSEMBLY;
            public bool IsPart => DocType == (int)swDocumentTypes_e.swDocPART;
        }

        private readonly struct HierarchicalAssemblyBomGroup
        {
            public HierarchicalBomTableRow Header { get; }
            public IReadOnlyList<HierarchicalBomTableRow> ChildParts { get; }

            public HierarchicalAssemblyBomGroup(
                HierarchicalBomTableRow header,
                IReadOnlyList<HierarchicalBomTableRow> childParts)
            {
                Header = header;
                ChildParts = childParts;
            }
        }

        /// <summary>Excel 一段：合并行 = 当前/选中装配体名称；其下为一级子装配体组与二级零件行。</summary>
        private readonly struct HierarchicalBomExcelSection
        {
            public string ContainerDisplayName { get; }
            public IReadOnlyList<HierarchicalAssemblyBomGroup> Groups { get; }

            public HierarchicalBomExcelSection(
                string containerDisplayName,
                IReadOnlyList<HierarchicalAssemblyBomGroup> groups)
            {
                ContainerDisplayName = containerDisplayName ?? "";
                Groups = groups ?? Array.Empty<HierarchicalAssemblyBomGroup>();
            }
        }

        private static List<HierarchicalAssemblyBomGroup> BuildHierarchicalAssemblyGroups(
            IReadOnlyList<HierarchicalBomTableRow> tableRows)
        {
            var groups = new List<HierarchicalAssemblyBomGroup>();
            if (tableRows == null || tableRows.Count == 0)
            {
                return groups;
            }

            var assemblyRows = new List<HierarchicalBomTableRow>();
            foreach (HierarchicalBomTableRow r in tableRows)
            {
                if (r.IsAssembly)
                {
                    assemblyRows.Add(r);
                }
            }

            if (assemblyRows.Count == 0)
            {
                Console.WriteLine("层级 BOM：BOM 表中未识别到装配体行（请确认子装配体已解析/非轻化）。");
                return groups;
            }

            int rootIndent = assemblyRows[0].IndentLevel;
            for (int i = 1; i < assemblyRows.Count; i++)
            {
                if (assemblyRows[i].IndentLevel < rootIndent)
                {
                    rootIndent = assemblyRows[i].IndentLevel;
                }
            }

            var subAsmHeaders = new List<HierarchicalBomTableRow>();
            foreach (HierarchicalBomTableRow r in assemblyRows)
            {
                if (r.IndentLevel > rootIndent)
                {
                    subAsmHeaders.Add(r);
                }
            }

            if (subAsmHeaders.Count == 0 && assemblyRows.Count > 1)
            {
                for (int i = 1; i < assemblyRows.Count; i++)
                {
                    subAsmHeaders.Add(assemblyRows[i]);
                }
            }

            int headerIndent = -1;
            if (subAsmHeaders.Count > 0)
            {
                headerIndent = subAsmHeaders[0].IndentLevel;
                for (int i = 1; i < subAsmHeaders.Count; i++)
                {
                    if (subAsmHeaders[i].IndentLevel < headerIndent)
                    {
                        headerIndent = subAsmHeaders[i].IndentLevel;
                    }
                }
            }

            if (headerIndent < 0)
            {
                Console.WriteLine("层级 BOM：仅有顶层装配体，未找到一级子装配体标题行。");
                return groups;
            }

            var headerCandidates = new List<HierarchicalBomTableRow>();
            foreach (HierarchicalBomTableRow r in subAsmHeaders)
            {
                if (r.IndentLevel == headerIndent)
                {
                    headerCandidates.Add(r);
                }
            }

            headerCandidates.Sort((a, b) => a.BomRowIndex.CompareTo(b.BomRowIndex));
            // SW 缩进 BOM 表行号自上而下递增；保持与装配体特征树一致，不再按名称排序。
            foreach (HierarchicalBomTableRow row in headerCandidates)
            {
                groups.Add(new HierarchicalAssemblyBomGroup(row, Array.Empty<HierarchicalBomTableRow>()));
            }

            return groups;
        }

        /// <summary>从 data / 旧版「(缩略图)」目录嵌入 SaveBMP 已保存的 PNG（不用 GetPreviewBitmapFile）。</summary>
        private static bool TryEmbedTopLevelRowThumbnailFromSavedPng(
            XSSFWorkbook wb,
            IDrawing drawingPatriarch,
            IRow row,
            int excelRow0,
            string displayName,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            IReadOnlyList<string>? additionalThumbnailDirectories = null,
            string? assemblyFullPath = null,
            int? thumbCol0 = null)
        {
            List<string> thumbSearchDirs = BuildHierarchicalThumbnailSearchDirectories(
                displayName,
                thumbnailDirectory,
                thumbnailExportFallback,
                additionalThumbnailDirectories,
                assemblyFullPath);
            if (thumbSearchDirs.Count == 0)
            {
                return false;
            }

            string? imgPath = TryResolveThumbnailImageAcrossDirectories(
                thumbSearchDirs,
                displayName,
                thumbnailExportFallback);

            return TryEmbedBomRowThumbnailFromDatabaseOrDisk(
                wb,
                drawingPatriarch,
                row,
                thumbCol0: thumbCol0 ?? BomExcelThumbnailColumnIndex,
                excelRow0,
                displayName,
                thumbnailExportFallback,
                imgPath,
                $"层级 BOM 嵌入缩略图失败（{displayName}）");
        }

        /// <summary>按零件号查找模型路径，按需从库写出 PNG 到 data 缩略图目录（不 SaveBMP）。</summary>
        private static string? TryResolveHierarchicalThumbnailPngOnDemand(
            SldWorks? swApp,
            string partName,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? thumbnailDirectory)
        {
            if (string.IsNullOrWhiteSpace(partName) || string.IsNullOrWhiteSpace(thumbnailDirectory))
            {
                return null;
            }

            BomPartExportInfo? info = FindBomPartExportInfoByDisplayName(partName, thumbnailExportFallback);
            string modelPath = info?.PartPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            {
                return null;
            }

            try
            {
                Directory.CreateDirectory(thumbnailDirectory);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveHierarchicalThumbnailPngOnDemand 创建目录失败：{ex.Message}");
                return null;
            }

            string pngBase = SanitizeThumbnailBaseFileName(partName, modelPath);
            string pngPath = Path.Combine(thumbnailDirectory, pngBase + ".png");
            if (TryWriteThumbnailPngFromDatabase(partName, modelPath, pngPath))
            {
                return pngPath;
            }

            return null;
        }

        private static List<string> BuildHierarchicalThumbnailSearchDirectories(
            string displayName,
            string? preferredDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            IReadOnlyList<string>? additionalThumbnailDirectories,
            string? assemblyFullPath = null)
        {
            var dirs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            BomPartExportInfo? info = FindBomPartExportInfoByDisplayName(displayName, thumbnailExportFallback);
            string modelPath = info?.PartPath?.Trim() ?? "";
            string? assemblyForSearch = assemblyFullPath;
            if (string.IsNullOrWhiteSpace(assemblyForSearch)
                && !string.IsNullOrEmpty(modelPath)
                && string.Equals(Path.GetExtension(modelPath), ".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                assemblyForSearch = modelPath;
            }

            BomThumbnailPaths.AppendSearchDirectories(
                dirs,
                seen,
                preferredDirectory,
                assemblyForSearch,
                modelPath,
                additionalThumbnailDirectories);
            return dirs;
        }

        private static string? TryResolveThumbnailImageAcrossDirectories(
            IEnumerable<string> directories,
            string displayName,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback)
        {
            foreach (string dir in directories)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    continue;
                }

                string? imgPath = TryResolveThumbnailImageFile(dir, displayName, thumbnailExportFallback);
                if (!string.IsNullOrEmpty(imgPath))
                {
                    return imgPath;
                }
            }

            return null;
        }

        private static bool TryEmbedHierarchicalRowThumbnail(
            SldWorks? swApp,
            XSSFWorkbook wb,
            IDrawing drawingPatriarch,
            IRow row,
            int excelRow0,
            string displayName,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            IReadOnlyList<string>? additionalThumbnailDirectories = null,
            bool regenerateThumbnailsOnEmbed = false)
        {
            string? imgPath = null;
            List<string> thumbSearchDirs = BuildHierarchicalThumbnailSearchDirectories(
                displayName,
                thumbnailDirectory,
                thumbnailExportFallback,
                additionalThumbnailDirectories);
            if (thumbSearchDirs.Count > 0)
            {
                imgPath = TryResolveThumbnailImageAcrossDirectories(
                    thumbSearchDirs,
                    displayName,
                    thumbnailExportFallback);
            }

            return TryEmbedBomRowThumbnailFromDatabaseOrDisk(
                wb,
                drawingPatriarch,
                row,
                thumbCol0: BomExcelThumbnailColumnIndex,
                excelRow0,
                displayName,
                thumbnailExportFallback,
                imgPath,
                $"层级 BOM 嵌入缩略图失败（{displayName}）");
        }

        private static BomPartExportInfo? FindBomPartExportInfoByDisplayName(
            string partName,
            IEnumerable<BomPartExportInfo>? candidates)
        {
            if (string.IsNullOrWhiteSpace(partName) || candidates == null)
            {
                return null;
            }

            BomPartExportInfo? exact = null;
            BomPartExportInfo? norm = null;
            string key = NormalizeThumbnailLookupKey(partName);
            foreach (BomPartExportInfo info in candidates)
            {
                if (string.Equals(info.PartName, partName, StringComparison.OrdinalIgnoreCase))
                {
                    exact = info;
                    break;
                }

                if (norm == null
                    && string.Equals(NormalizeThumbnailLookupKey(info.PartName), key, StringComparison.OrdinalIgnoreCase))
                {
                    norm = info;
                }
            }

            return exact ?? norm;
        }

        /// <summary>
        /// 装配体层级 BOM：首行=当前/选中装配体名称；一级子装配体合并行；二级零件行（缩略图、数量）。
        /// </summary>
        private static bool TryWriteBomHierarchicalAssemblyExcel(
            SldWorks? swApp,
            IReadOnlyList<HierarchicalBomExcelSection> sections,
            string excelPath,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            Dictionary<string, bool> dwgFileCache,
            out string? failureReason,
            IReadOnlyList<string>? additionalThumbnailDirectories = null,
            string? dwgAssemblyDirectory = null,
            bool regenerateThumbnailsOnEmbed = false)
        {
            failureReason = null;
            if (sections == null || sections.Count == 0 || string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = sections == null || sections.Count == 0
                    ? "无层级 BOM 分组数据。"
                    : "Excel 路径无效。";
                return false;
            }

            int totalGroups = CountHierarchicalBomGroups(sections);
            if (totalGroups == 0)
            {
                failureReason = "无层级 BOM 分组数据。";
                return false;
            }

            try
            {
                EnsureNpoiRuntimeDependenciesForSolidWorksHost();

                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string? dwgRoot = string.IsNullOrWhiteSpace(dwgAssemblyDirectory) ? dir : dwgAssemblyDirectory;

                var wb = new XSSFWorkbook();
                INpoiSheet sheet = wb.CreateSheet("BOM");
                sheet.SetColumnWidth(BomExcelPartNameColumnIndex, 42 * 256);
                sheet.SetColumnWidth(BomExcelThumbnailColumnIndex, 16 * 256);
                sheet.SetColumnWidth(2, 10 * 256);

                ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                ICellStyle headerMerged = CreateBomExcelBoldCenteredStyle(wb, centered);
                ICellStyle containerTitleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);

                string[] headers = { "零件号", "缩略图", "数量" };
                IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();
                int excelRow0 = -1;
                const int lastCol = 2;

                foreach (HierarchicalBomExcelSection section in sections)
                {
                    if (section.Groups.Count == 0)
                    {
                        continue;
                    }

                    excelRow0++;
                    IRow containerRow = sheet.CreateRow(excelRow0);
                    ICell containerCell = containerRow.CreateCell(0);
                    containerCell.SetCellValue(section.ContainerDisplayName);
                    containerCell.CellStyle = containerTitleMerged;
                    containerRow.CreateCell(1).CellStyle = containerTitleMerged;
                    containerRow.CreateCell(2).CellStyle = containerTitleMerged;
                    sheet.AddMergedRegion(new CellRangeAddress(excelRow0, excelRow0, 0, 2));

                    excelRow0++;
                    IRow columnHeaderRow = sheet.CreateRow(excelRow0);
                    for (int c = 0; c < headers.Length; c++)
                    {
                        ICell hc = columnHeaderRow.CreateCell(c);
                        hc.SetCellValue(headers[c]);
                        hc.CellStyle = headerMerged;
                    }

                    foreach (HierarchicalAssemblyBomGroup group in section.Groups)
                    {
                    excelRow0++;
                    IRow asmHeaderRow = sheet.CreateRow(excelRow0);
                    string headerText = group.Header.Quantity > 0
                        ? $"{group.Header.PartName}  {group.Header.Quantity}套"
                        : group.Header.PartName;

                    TryEmbedHierarchicalRowThumbnail(
                        swApp,
                        wb,
                        drawingPatriarch,
                        asmHeaderRow,
                        excelRow0,
                        group.Header.PartName,
                        thumbnailDirectory,
                        thumbnailExportFallback,
                            additionalThumbnailDirectories,
                            regenerateThumbnailsOnEmbed);

                    ICell titleCell = asmHeaderRow.CreateCell(BomExcelPartNameColumnIndex);
                    titleCell.SetCellValue(headerText);
                    titleCell.CellStyle = headerMerged;
                    asmHeaderRow.CreateCell(2).CellStyle = headerMerged;
                    EnsureBomExcelRowCellStyles(asmHeaderRow, 0, lastCol, headerMerged);

                    foreach (HierarchicalBomTableRow child in group.ChildParts)
                    {
                        excelRow0++;
                        IRow dataRow = sheet.CreateRow(excelRow0);

                        ICell nameCell = dataRow.CreateCell(BomExcelPartNameColumnIndex);
                        nameCell.SetCellValue(child.PartName);
                        nameCell.CellStyle = centered;

                        string qtyText = child.Quantity > 0 ? child.Quantity.ToString() : "";
                        bool dwgOk = TryResolveBomRowDwgExported(
                            child.PartName,
                            dwgFileCache,
                            thumbnailExportFallback,
                            dwgRoot,
                            swApp);

                        if (!string.IsNullOrEmpty(qtyText) && dwgOk)
                        {
                            qtyText += " √";
                        }

                        ICell qtyCell = dataRow.CreateCell(2);
                        qtyCell.SetCellValue(qtyText);
                        qtyCell.CellStyle = centered;

                        TryEmbedHierarchicalRowThumbnail(
                            swApp,
                            wb,
                            drawingPatriarch,
                            dataRow,
                            excelRow0,
                            child.PartName,
                            thumbnailDirectory,
                            thumbnailExportFallback,
                            additionalThumbnailDirectories,
                            regenerateThumbnailsOnEmbed);

                        EnsureBomExcelRowCellStyles(dataRow, 0, lastCol, centered);
                    }
                    }
                }

                using (var fsOut = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fsOut);
                }

                wb.Close();
                Console.WriteLine($"已写入装配体层级 BOM Excel：{excelPath}（{sections.Count} 段 / {totalGroups} 个子装配体组）");
                return true;
            }
            catch (Exception ex)
            {
                Exception root = ex;
                while (root.InnerException != null)
                {
                    root = root.InnerException;
                }

                failureReason = root.Message;
                Console.WriteLine($"写入装配体层级 BOM Excel 失败：{ex.Message}");
                if (!ReferenceEquals(root, ex))
                {
                    Console.WriteLine($"  根因：{root.GetType().Name}: {root.Message}");
                }

                return false;
            }
        }

        /// <summary>
        /// 钣金报价 BOM：列结构对齐「生产记录最新.xls」，输出到装配体侧「钣金\装配体名_钣金报价.xlsx」。
        /// </summary>
        private static bool TryWriteSheetMetalQuoteBomExcel(
            TableAnnotation table,
            BomColumnIndices bomCols,
            int bomDataRowCount,
            string excelPath,
            Dictionary<int, IReadOnlyList<SheetMetalBomEntityRow>>? sheetMetalRowExpansions,
            string? assemblyDisplayName,
            out string? failureReason)
        {
            failureReason = null;
            if (table == null || string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = "BOM 表或路径无效。";
                return false;
            }

            try
            {
                var quoteRows = new List<SheetMetalQuoteBomExcel.QuoteRow>();
                for (int bomRow = 1; bomRow <= bomDataRowCount; bomRow++)
                {
                    string basePartName = SafeGetBomCellText(table, bomRow, bomCols.PartName).Trim().Replace("=", "");
                    if (string.IsNullOrWhiteSpace(basePartName))
                    {
                        continue;
                    }

                    int qty = ReadBomRowQuantityOrZero(table, bomRow, bomCols);
                    if (qty <= 0)
                    {
                        qty = 1;
                    }

                    IReadOnlyList<SheetMetalBomEntityRow>? entityRows = null;
                    if (sheetMetalRowExpansions != null)
                    {
                        sheetMetalRowExpansions.TryGetValue(bomRow, out entityRows);
                    }

                    bool expandEntities = entityRows != null && entityRows.Count > 0;
                    int writeCount = expandEntities ? entityRows!.Count : 1;
                    bool appendEntityName = expandEntities && entityRows!.Count > 1;
                    for (int entityIndex = 0; entityIndex < writeCount; entityIndex++)
                    {
                        string partName;
                        string unfoldedDim = "";
                        string materialDisplay = "";
                        double thicknessMm = 0;
                        bool isStainless = false;

                        if (expandEntities)
                        {
                            SheetMetalBomEntityRow entity = entityRows![entityIndex];
                            partName = MakeSheetMetalBomDisplayName(
                                basePartName,
                                entity.EntityName,
                                appendEntityName);
                            unfoldedDim = entity.UnfoldedDimensionDisplay ?? "";
                            if (string.IsNullOrWhiteSpace(unfoldedDim))
                            {
                                unfoldedDim = entity.DimensionDisplay ?? "";
                            }

                            materialDisplay = entity.MaterialDisplay ?? "";
                            thicknessMm = entity.SheetMetalThicknessMm;
                            isStainless = entity.IsStainlessSheetMetal;
                        }
                        else
                        {
                            partName = basePartName;
                            if (bomCols.HasUnfoldedDimensionColumn)
                            {
                                unfoldedDim = SafeGetBomCellText(table, bomRow, bomCols.UnfoldedDimension).Trim();
                            }

                            if (string.IsNullOrWhiteSpace(unfoldedDim) && bomCols.HasDimensionColumn)
                            {
                                unfoldedDim = SafeGetBomCellText(table, bomRow, bomCols.Dimension).Trim();
                            }

                            if (bomCols.HasMaterialColumn && bomCols.Material >= 0)
                            {
                                materialDisplay = SafeGetBomCellText(table, bomRow, bomCols.Material).Trim();
                            }

                            isStainless = IsStainlessMaterial(materialDisplay) || IsStainlessMaterial(partName);
                        }

                        SheetMetalQuoteBomExcel.TryParseLengthWidthThickness(
                            unfoldedDim,
                            thicknessMm,
                            out double lengthMm,
                            out double widthMm,
                            out double parsedThickness);
                        if (thicknessMm <= 0.1)
                        {
                            thicknessMm = parsedThickness;
                        }

                        quoteRows.Add(new SheetMetalQuoteBomExcel.QuoteRow
                        {
                            PartName = partName,
                            LengthMm = lengthMm,
                            WidthMm = widthMm,
                            ThicknessMm = thicknessMm,
                            MaterialName = materialDisplay,
                            IsStainless = isStainless,
                            Quantity = qty,
                        });
                    }
                }

                if (!SheetMetalQuoteBomExcel.TryWrite(excelPath, assemblyDisplayName, quoteRows, out failureReason))
                {
                    return false;
                }

                Console.WriteLine($"已写入钣金报价 BOM Excel（{quoteRows.Count} 行）：{excelPath}");
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                Console.WriteLine($"写入钣金报价 BOM Excel 失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 根据内存中已编辑的 <see cref="TableAnnotation"/> 写出 .xlsx（第一列零件名、第二列「缩略图」，其后为各 BOM 列），不调用 <c>BomTableAnnotation.SaveAsExcel</c>。
        /// <paramref name="assemblyDisplayName"/> 非空时在第 1 行写入合并的装配体名称（方管/钣金 BOM），第 2 行为列名。
        /// </summary>
        private static bool TryWriteBomExcelFromSolidWorksTable(
            TableAnnotation table,
            BomColumnIndices bomCols,
            int bomDataRowCount,
            string excelPath,
            string? thumbnailDirectory,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            Dictionary<int, IReadOnlyList<SheetMetalBomEntityRow>>? sheetMetalRowExpansions,
            string? assemblyDisplayName,
            out string? failureReason,
            string? assemblyFullPath = null,
            bool appendWeightPaintTotalsRow = false)
        {
            failureReason = null;

            if (table == null || string.IsNullOrWhiteSpace(excelPath))
            {
                failureReason = "表格或 Excel 路径无效。";
                return false;
            }

            try
            {
                int colCount = GetBomTablePhysicalColumnCount(table, bomCols, bomDataRowCount);
                string? dir = Path.GetDirectoryName(excelPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var wb = new XSSFWorkbook();
                INpoiSheet sheet = wb.CreateSheet("BOM");
                sheet.SetColumnWidth(BomExcelPartNameColumnIndex, 42 * 256);
                sheet.SetColumnWidth(BomExcelThumbnailColumnIndex, 16 * 256);

                ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                ICellStyle titleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);

                int excelRowIndex = 0;
                bool hasAssemblyTitleRow = !string.IsNullOrWhiteSpace(assemblyDisplayName);
                int lastExcelCol0 = colCount;
                /// <summary>合计行累计：Excel 列索引在表头遍历时定位，数值在数据行遍历时累加。</summary>
                int totalWeightExcelCol = -1;
                int totalSprayAreaExcelCol = -1;
                double totalWeightKgSum = 0;
                double totalSprayAreaSqMSum = 0;
                if (hasAssemblyTitleRow)
                {
                    IRow asmTitleRow = sheet.CreateRow(excelRowIndex);
                    ICell asmTitleCell = asmTitleRow.CreateCell(0);
                    asmTitleCell.SetCellValue(assemblyDisplayName!.Trim());
                    asmTitleCell.CellStyle = titleMerged;
                    for (int c = 1; c <= lastExcelCol0; c++)
                    {
                        asmTitleRow.CreateCell(c).CellStyle = titleMerged;
                    }

                    sheet.AddMergedRegion(new CellRangeAddress(excelRowIndex, excelRowIndex, 0, lastExcelCol0));
                    excelRowIndex++;
                }

                IRow headerRow = sheet.CreateRow(excelRowIndex);
                string partNameHeader = SafeGetBomColumnTitle(table, bomCols.PartName);
                string partNameHeaderPlain = NormalizeBomColumnTitleForMatch(partNameHeader);
                ICell partNameTitleCell = headerRow.CreateCell(BomExcelPartNameColumnIndex);
                partNameTitleCell.SetCellValue(string.IsNullOrWhiteSpace(partNameHeaderPlain) ? "零件号" : partNameHeaderPlain);
                partNameTitleCell.CellStyle = hasAssemblyTitleRow ? titleMerged : centered;

                ICell thumbTitleCell = headerRow.CreateCell(BomExcelThumbnailColumnIndex);
                thumbTitleCell.SetCellValue("缩略图");
                thumbTitleCell.CellStyle = hasAssemblyTitleRow ? titleMerged : centered;

                int excelHeaderCol = 2;
                for (int c = 0; c < colCount; c++)
                {
                    if (c == bomCols.PartName)
                    {
                        continue;
                    }

                    string title = SafeGetBomColumnTitle(table, c);
                    string titlePlain = NormalizeBomColumnTitleForMatch(title);
                    if (appendWeightPaintTotalsRow && c == bomCols.TotalWeight)
                    {
                        titlePlain = "总重量(kg)";
                    }

                    if (appendWeightPaintTotalsRow && c == bomCols.TotalSprayArea)
                    {
                        titlePlain = "总喷涂面积(m²)";
                    }

                    if (c == bomCols.TotalWeight)
                    {
                        totalWeightExcelCol = excelHeaderCol;
                    }

                    if (c == bomCols.TotalSprayArea)
                    {
                        totalSprayAreaExcelCol = excelHeaderCol;
                    }

                    ICell hc = headerRow.CreateCell(excelHeaderCol++);
                    hc.SetCellValue(string.IsNullOrWhiteSpace(titlePlain) ? $"列{c + 1}" : titlePlain);
                    hc.CellStyle = hasAssemblyTitleRow ? titleMerged : centered;
                }

                excelRowIndex++;

                Dictionary<string, string>? thumbNormKeyToPath = null;
                var thumbSearchDirs = new List<string>();
                BomThumbnailPaths.AppendSearchDirectories(
                    thumbSearchDirs,
                    null,
                    thumbnailDirectory,
                    assemblyFullPath,
                    modelFullPath: null);
                foreach (string searchDir in thumbSearchDirs)
                {
                    if (string.IsNullOrWhiteSpace(searchDir) || !Directory.Exists(searchDir))
                    {
                        continue;
                    }

                    Dictionary<string, string> partial = BuildThumbnailNormKeyToPathIndex(searchDir);
                    if (partial.Count == 0)
                    {
                        continue;
                    }

                    if (thumbNormKeyToPath == null)
                    {
                        thumbNormKeyToPath = partial;
                    }
                    else
                    {
                        foreach (KeyValuePair<string, string> kv in partial)
                        {
                            if (!thumbNormKeyToPath.ContainsKey(kv.Key))
                            {
                                thumbNormKeyToPath[kv.Key] = kv.Value;
                            }
                        }
                    }
                }

                IDrawing drawingPatriarch = sheet.CreateDrawingPatriarch();

                for (int bomRow = 1; bomRow <= bomDataRowCount; bomRow++)
                {
                    string basePartName = SafeGetBomCellText(table, bomRow, bomCols.PartName).Trim().Replace("=", "");
                    IReadOnlyList<SheetMetalBomEntityRow>? entityRows = null;
                    if (sheetMetalRowExpansions != null)
                    {
                        sheetMetalRowExpansions.TryGetValue(bomRow, out entityRows);
                    }

                    bool expandEntities = entityRows != null && entityRows.Count > 0;
                    int writeCount = expandEntities ? entityRows!.Count : 1;
                    bool appendEntityName = expandEntities && entityRows!.Count > 1;
                    for (int entityIndex = 0; entityIndex < writeCount; entityIndex++)
                    {
                        int excelRow0 = excelRowIndex;
                        excelRowIndex++;
                        SheetMetalBomEntityRow entityItem = expandEntities ? entityRows![entityIndex] : default;

                        string partNameForThumb = expandEntities
                            ? MakeSheetMetalBomDisplayName(basePartName, entityItem.EntityName, appendEntityName)
                            : basePartName;

                        IRow dataRow = sheet.CreateRow(excelRow0);
                        string partNameCellText = expandEntities
                            ? GetBomCellTextForExcelExport(
                                table, bomRow, bomCols.PartName, bomCols, basePartName, entityItem, appendEntityName)
                            : SafeGetBomCellText(table, bomRow, bomCols.PartName);
                        ICell partNameCell = dataRow.CreateCell(BomExcelPartNameColumnIndex);
                        SetBomExcelCellValue(partNameCell, partNameCellText);
                        partNameCell.CellStyle = centered;

                        int excelDataCol = 2;
                        for (int c = 0; c < colCount; c++)
                        {
                            if (c == bomCols.PartName)
                            {
                                continue;
                            }

                            ICell dc = dataRow.CreateCell(excelDataCol++);
                            string cellText = expandEntities
                                ? GetBomCellTextForExcelExport(
                                    table, bomRow, c, bomCols, basePartName, entityItem, appendEntityName)
                                : SafeGetBomCellText(table, bomRow, c);
                            SetBomExcelCellValue(dc, cellText);
                            dc.CellStyle = centered;
                            if (appendWeightPaintTotalsRow && TryParseBomExcelNumeric(cellText, out double cellNum))
                            {
                                if (c == bomCols.TotalWeight)
                                {
                                    totalWeightKgSum += cellNum;
                                }
                                else if (c == bomCols.TotalSprayArea)
                                {
                                    totalSprayAreaSqMSum += cellNum;
                                }
                            }
                        }

                        string? imgPath = null;
                        if (!string.IsNullOrWhiteSpace(thumbnailDirectory) && Directory.Exists(thumbnailDirectory))
                        {
                            imgPath = TryPickThumbnailPathForBomRow(
                                thumbnailDirectory,
                                table,
                                bomRow,
                                bomCols,
                                colCount,
                                partNameForThumb,
                                thumbNormKeyToPath,
                                thumbnailExportFallback);
                        }

                        TryEmbedBomRowThumbnailFromDatabaseOrDisk(
                            wb,
                            drawingPatriarch,
                            dataRow,
                            thumbCol0: BomExcelThumbnailColumnIndex,
                            excelRow0,
                            partNameForThumb,
                            thumbnailExportFallback,
                            imgPath,
                            $"嵌入 BOM 行{bomRow} 缩略图失败");

                        EnsureBomExcelRowCellStyles(dataRow, 0, lastExcelCol0, centered);
                    }
                }

                // 钣金重量喷漆面积 BOM：末尾追加合计行（总重量 kg / 总喷涂面积 m²，数值来自逐行累加）
                if (appendWeightPaintTotalsRow && (totalWeightExcelCol >= 0 || totalSprayAreaExcelCol >= 0))
                {
                    ICellStyle totalsStyle = CreateBomExcelBoldCenteredStyle(wb, centered);
                    ICellStyle totalsNumberStyle = CreateBomExcelNumberStyle(wb, totalsStyle, "0.00");
                    IRow totalsRow = sheet.CreateRow(excelRowIndex);
                    ICell totalsLabelCell = totalsRow.CreateCell(BomExcelPartNameColumnIndex);
                    totalsLabelCell.SetCellValue("合计");
                    EnsureBomExcelRowCellStyles(totalsRow, 0, lastExcelCol0, totalsStyle);
                    if (totalSprayAreaExcelCol >= 0)
                    {
                        ICell sprayCell = totalsRow.GetCell(totalSprayAreaExcelCol) ?? totalsRow.CreateCell(totalSprayAreaExcelCol);
                        sprayCell.SetCellValue(Math.Round(totalSprayAreaSqMSum, 2));
                        sprayCell.CellStyle = totalsNumberStyle;
                    }

                    if (totalWeightExcelCol >= 0)
                    {
                        ICell weightCell = totalsRow.GetCell(totalWeightExcelCol) ?? totalsRow.CreateCell(totalWeightExcelCol);
                        weightCell.SetCellValue(Math.Round(totalWeightKgSum, 2));
                        weightCell.CellStyle = totalsNumberStyle;
                    }

                    Console.WriteLine(
                        $"钣金重量喷漆面积 BOM 合计行已写入：总重量 {Math.Round(totalWeightKgSum, 2):F2} kg，总喷涂面积 {Math.Round(totalSprayAreaSqMSum, 2):F2} m²");
                }

                using (var fsOut = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fsOut);
                }

                wb.Close();
                Console.WriteLine(hasAssemblyTitleRow
                    ? $"已写入 BOM Excel（首行装配体「{assemblyDisplayName}」）：{excelPath}"
                    : $"已写入 BOM Excel（TableAnnotation → NPOI，未调用 SaveAsExcel）：{excelPath}");
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                Console.WriteLine($"写入 BOM Excel 失败：{ex.Message}");
                return false;
            }
        }

        private static int GetBomTablePhysicalColumnCount(TableAnnotation table, BomColumnIndices bomCols, int bomDataRowCount)
        {
            int maxIdx = -1;

            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string title = table.GetColumnTitle2(c, false) ?? "";
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        maxIdx = Math.Max(maxIdx, c);
                    }
                }
                catch
                {
                    break;
                }
            }

            void considerCol(int col)
            {
                if (col >= 0)
                {
                    maxIdx = Math.Max(maxIdx, col);
                }
            }

            considerCol(bomCols.PartName);
            considerCol(bomCols.Qty);
            considerCol(bomCols.QtyFallbackRead);
            considerCol(bomCols.Dimension);
            considerCol(bomCols.UnfoldedDimension);
            considerCol(bomCols.Category);
            if (bomCols.HasDrawnColumn)
            {
                considerCol(bomCols.Drawn);
            }

            considerCol(bomCols.SurfaceArea);
            considerCol(bomCols.Material);
            considerCol(bomCols.TotalWeight);
            considerCol(bomCols.TotalSprayArea);

            int sampleMax = Math.Min(bomDataRowCount, 10);
            for (int sampleRow = 1; sampleRow <= sampleMax; sampleRow++)
            {
                for (int c = 0; c < BomTableMaxColumnScan; c++)
                {
                    try
                    {
                        string t = table.get_Text(sampleRow, c);
                        if (!string.IsNullOrWhiteSpace(t))
                        {
                            maxIdx = Math.Max(maxIdx, c);
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            return Math.Max(1, maxIdx + 1);
        }

        private static string SafeGetBomColumnTitle(TableAnnotation table, int colIndex)
        {
            try
            {
                return table.GetColumnTitle2(colIndex, false) ?? "";
            }
            catch
            {
                return "";
            }
        }

        private static string SafeGetBomCellText(TableAnnotation table, int rowIndex, int colIndex)
        {
            try
            {
                return table.get_Text(rowIndex, colIndex) ?? "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>整格为纯数字（可含千分位逗号、小数点）时解析为 Excel 数值；含 ×、字母等单位/尺寸符号则失败。</summary>
        private static bool TryParseBomExcelNumeric(string? text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (char.IsDigit(ch) || ch == '.' || ch == '-' || ch == '+' || ch == ',')
                {
                    continue;
                }

                return false;
            }

            string normalized = s.Replace(",", ".");
            if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);
        }

        /// <summary>向 NPOI 单元格写入 BOM 值：整格可解析为纯数字时使用 <see cref="ICell.SetCellValue(double)"/>，否则为文本。</summary>
        private static void SetBomExcelCellValue(ICell cell, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                cell.SetBlank();
                return;
            }

            string trimmed = text.Trim();
            if (TryParseBomExcelNumeric(trimmed, out double num))
            {
                cell.SetCellValue(num);
                return;
            }

            cell.SetCellValue(trimmed);
        }

        /// <summary>
        /// 将 data / 旧版「(缩略图)」目录下与 BOM 零件名对应的图片写入 Excel。SolidWorks <c>SaveAsExcel</c> 产物请使用 <see cref="BomExcelThumbnailPlacement.SolidWorksSaveAsExcelAppendLastColumn"/>；自行生成的表格使用 <see cref="BomExcelThumbnailPlacement.StandaloneWorkbookFirstColumn"/>（第一列零件名、第二列缩略图）。
        /// </summary>
        /// <returns>是否已成功插入「缩略图」列并保存文件。</returns>
        public static bool TryEmbedBomThumbnailsIntoExcel(string excelPath, string thumbnailDirectory, BomExcelThumbnailPlacement placement, out string? failureReason)
        {
            failureReason = null;

            if (string.IsNullOrWhiteSpace(excelPath) || !File.Exists(excelPath))
            {
                failureReason = "Excel 路径无效或文件不存在。";
                return false;
            }

            if (!string.Equals(Path.GetExtension(excelPath), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                failureReason = "当前仅支持 .xlsx（SolidWorks 若导出为 .xls 则无法插入图片列）。";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(thumbnailDirectory) && !Directory.Exists(thumbnailDirectory))
            {
                try
                {
                    Directory.CreateDirectory(thumbnailDirectory);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"创建缩略图目录失败（将继续插入空缩略图列）：{ex.Message}");
                }
            }

            try
            {
                XSSFWorkbook wb;
                using (var fsIn = new FileStream(excelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    wb = new XSSFWorkbook(fsIn);
                }

                if (wb.NumberOfSheets == 0)
                {
                    failureReason = "工作簿中没有工作表。";
                    return false;
                }

                INpoiSheet sheet = wb.GetSheetAt(0);

                if (!TryDetectExcelHeaderRowAndPartNameColumn(sheet, out int headerRow0, out int partCol0))
                {
                    failureReason = "未在表头中识别「零件号/名称」列（请检查 SolidWorks 导出的 Excel 首行或前几行是否含零件列标题）。";
                    return false;
                }

                int lastRow0 = sheet.LastRowNum;
                var dataRows = new List<(int excelRow0, string partName)>();
                for (int r = headerRow0 + 1; r <= lastRow0; r++)
                {
                    string cellText = GetNpoiCellText(sheet, r, partCol0);
                    if (string.IsNullOrEmpty(cellText))
                    {
                        continue;
                    }

                    if (IsLikelyBomHeaderTitleCell(cellText))
                    {
                        continue;
                    }

                    dataRows.Add((r, cellText.Replace("=", "")));
                }

                if (dataRows.Count == 0)
                {
                    failureReason = "零件名列下方没有数据行。";
                    return false;
                }

                int thumbCol0;
                if (placement == BomExcelThumbnailPlacement.StandaloneWorkbookFirstColumn)
                {
                    int maxCol = GetMaxColumnIndexInclusiveNpoi(sheet);
                    int insertAtCol = partCol0 + 1;
                    InsertColumnAtByShiftingRightNpoi(sheet, insertAtCol, maxCol, lastRow0);
                    thumbCol0 = insertAtCol;
                }
                else
                {
                    int lastCol0 = FindLastNonEmptyColumnInExcelHeaderRow(sheet, headerRow0);
                    thumbCol0 = lastCol0 + 1;
                }

                IRow headerRowObj = sheet.GetRow(headerRow0) ?? sheet.CreateRow(headerRow0);
                ICell thumbHeaderCell = headerRowObj.GetCell(thumbCol0) ?? headerRowObj.CreateCell(thumbCol0);
                thumbHeaderCell.SetCellValue("缩略图");
                sheet.SetColumnWidth(thumbCol0, 16 * 256);

                IDrawing drawing = sheet.DrawingPatriarch;
                if (drawing == null)
                {
                    drawing = sheet.CreateDrawingPatriarch();
                }


                foreach ((int excelRow0, string partName) in dataRows)
                {
                    string? imgPath = string.IsNullOrWhiteSpace(thumbnailDirectory) || !Directory.Exists(thumbnailDirectory)
                        ? null
                        : TryResolveThumbnailImageFile(thumbnailDirectory, partName);
                    if (string.IsNullOrEmpty(imgPath))
                    {
                        continue;
                    }

                    IRow rowForHeight = sheet.GetRow(excelRow0) ?? sheet.CreateRow(excelRow0);
                    TryEmbedBomThumbnailInExcelCell(
                        wb,
                        drawing,
                        rowForHeight,
                        thumbCol0,
                        excelRow0,
                        imgPath,
                        $"嵌入图片失败 行{excelRow0}「{partName}」");
                }

                using (var fsOut = new FileStream(excelPath, FileMode.Create, FileAccess.Write))
                {
                    wb.Write(fsOut);
                }

                wb.Close();
                Console.WriteLine($"已嵌入 Excel 缩略图列（{placement}，NPOI）：{excelPath}");
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                Console.WriteLine($"嵌入 Excel 缩略图失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>兼容旧调用：不返回失败原因。</summary>
        public static void EmbedBomThumbnailsIntoExcel(string excelPath, string thumbnailDirectory, BomExcelThumbnailPlacement placement)
        {
            TryEmbedBomThumbnailsIntoExcel(excelPath, thumbnailDirectory, placement, out _);
        }

        private static bool IsLikelyExcelPartNameHeader(string normalizedTitle)
        {
            if (string.IsNullOrWhiteSpace(normalizedTitle))
            {
                return false;
            }

            if (IsBomPartNameColumnTitle(normalizedTitle))
            {
                return true;
            }

            string compact = normalizedTitle.Replace(" ", "").Replace('\u00A0', ' ').Replace(" ", "");
            if (compact.IndexOf("零件号", StringComparison.Ordinal) >= 0
                || compact.IndexOf("零件名称", StringComparison.Ordinal) >= 0
                || compact.IndexOf("零件名", StringComparison.Ordinal) >= 0)
            {
                return true;
            }

            string upper = compact.ToUpperInvariant();
            return upper.IndexOf("PARTNUMBER", StringComparison.Ordinal) >= 0
                || upper.IndexOf("PARTNO", StringComparison.Ordinal) >= 0;
        }

        private static bool TryDetectExcelHeaderRowAndPartNameColumn(INpoiSheet ws, out int headerRow0, out int partCol0)
        {
            headerRow0 = 0;
            partCol0 = -1;
            int sheetLastRow = ws.LastRowNum;
            if (sheetLastRow < 0)
            {
                sheetLastRow = 0;
            }

            int maxScanRow = Math.Min(Math.Max(sheetLastRow, 7), 11);

            for (int hr = 0; hr <= maxScanRow; hr++)
            {
                IRow row = ws.GetRow(hr);
                int limit = row?.LastCellNum ?? 0;
                if (limit < 32)
                {
                    limit = 32;
                }

                limit = Math.Min(Math.Max(limit, 32), 128);

                for (int c = 0; c < limit; c++)
                {
                    string raw = GetNpoiCellText(ws, hr, c);
                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (IsLikelyExcelPartNameHeader(n))
                    {
                        headerRow0 = hr;
                        partCol0 = c;
                        return true;
                    }
                }
            }

            for (int hr = 0; hr <= Math.Min(5, maxScanRow); hr++)
            {
                string raw = GetNpoiCellText(ws, hr, 1);
                string n = NormalizeBomColumnTitleForMatch(raw);
                if (IsLikelyExcelPartNameHeader(n))
                {
                    headerRow0 = hr;
                    partCol0 = 1;
                    return true;
                }
            }

            return false;
        }

        private static int FindLastNonEmptyColumnInExcelHeaderRow(INpoiSheet ws, int headerRow0)
        {
            int limit = 128;
            int max = 0;

            for (int c = 0; c < limit; c++)
            {
                if (!string.IsNullOrWhiteSpace(GetNpoiCellText(ws, headerRow0, c)))
                {
                    max = c;
                }
            }

            return max;
        }

        private static int GetMaxColumnIndexInclusiveNpoi(INpoiSheet sheet)
        {
            int max = 0;
            int lastRow = sheet.LastRowNum;
            for (int r = sheet.FirstRowNum; r <= lastRow; r++)
            {
                IRow row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                if (row.LastCellNum > 0)
                {
                    max = Math.Max(max, row.LastCellNum - 1);
                }
            }

            return max;
        }

        private static void InsertColumnAtByShiftingRightNpoi(INpoiSheet sheet, int insertAtCol, int maxColInclusive, int lastRowInclusive)
        {
            for (int r = sheet.FirstRowNum; r <= lastRowInclusive; r++)
            {
                IRow row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                for (int c = maxColInclusive; c >= insertAtCol; c--)
                {
                    ICell? src = row.GetCell(c);
                    if (src == null)
                    {
                        continue;
                    }

                    ICell dest = row.CreateCell(c + 1);
                    CopyNpoiCell(src, dest);
                    row.RemoveCell(src);
                }
            }
        }

        private static void InsertFirstColumnByShiftingRightNpoi(INpoiSheet sheet, int maxColInclusive, int lastRowInclusive)
        {
            InsertColumnAtByShiftingRightNpoi(sheet, 0, maxColInclusive, lastRowInclusive);
        }

        private static void CopyNpoiCell(ICell src, ICell dest)
        {
            dest.RemoveCellComment();
            dest.CellStyle = src.CellStyle;
            dest.Hyperlink = src.Hyperlink;

            switch (src.CellType)
            {
                case CellType.String:
                    dest.SetCellValue(src.StringCellValue);
                    break;
                case CellType.Numeric:
                    dest.SetCellValue(src.NumericCellValue);
                    break;
                case CellType.Boolean:
                    dest.SetCellValue(src.BooleanCellValue);
                    break;
                case CellType.Formula:
                    dest.SetCellFormula(src.CellFormula);
                    break;
                case CellType.Blank:
                    dest.SetBlank();
                    break;
                case CellType.Error:
                    dest.SetCellErrorValue(src.ErrorCellValue);
                    break;
                default:
                    dest.SetBlank();
                    break;
            }
        }

        private static string GetNpoiCellText(INpoiSheet? sheet, int row0, int col0)
        {
            if (sheet == null)
            {
                return string.Empty;
            }

            IRow? row = sheet.GetRow(row0);
            return CellValueAsString(row?.GetCell(col0));
        }

        private static string CellValueAsString(ICell? cell)
        {
            if (cell == null)
            {
                return string.Empty;
            }

            try
            {
                switch (cell.CellType)
                {
                    case CellType.Blank:
                        return string.Empty;
                    case CellType.String:
                        return cell.StringCellValue?.Trim() ?? string.Empty;
                    case CellType.Boolean:
                        return cell.BooleanCellValue.ToString();
                    case CellType.Numeric:
                        if (DateUtil.IsCellDateFormatted(cell))
                        {
                            return cell.DateCellValue.ToString();
                        }

                        return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture);
                    case CellType.Formula:
                        switch (cell.CachedFormulaResultType)
                        {
                            case CellType.String:
                                return cell.StringCellValue?.Trim() ?? string.Empty;
                            case CellType.Boolean:
                                return cell.BooleanCellValue.ToString();
                            case CellType.Numeric:
                                if (DateUtil.IsCellDateFormatted(cell))
                                {
                                    return cell.DateCellValue.ToString();
                                }

                                return cell.NumericCellValue.ToString(CultureInfo.InvariantCulture);
                            default:
                                return string.Empty;
                        }

                    default:
                        return string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>按磁盘上已有 PNG/BMP/JPG 的真实文件名（无扩展名）做 NFKC 键 → 完整路径，优先于「拼路径 + File.Exists」，避免 BOM 文本与 NTFS 存储形式细微不一致。</summary>
        private static Dictionary<string, string> BuildThumbnailNormKeyToPathIndex(string thumbnailDirectory)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(thumbnailDirectory) || !Directory.Exists(thumbnailDirectory))
            {
                return map;
            }

            try
            {
                foreach (string extPat in new[] { "*.png", "*.bmp", "*.jpg", "*.jpeg" })
                {
                    foreach (string fullPath in Directory.EnumerateFiles(thumbnailDirectory, extPat))
                    {
                        string stem = Path.GetFileNameWithoutExtension(fullPath);
                        string k = NormalizeThumbnailLookupKey(stem);
                        if (string.IsNullOrEmpty(k))
                        {
                            continue;
                        }

                        if (!map.ContainsKey(k))
                        {
                            map[k] = fullPath;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"BuildThumbnailNormKeyToPathIndex: {ex.Message}");
            }

            return map;
        }

        private static string? TryGetThumbnailPathFromNormIndex(Dictionary<string, string> map, string bomCellPartName)
        {
            string k = NormalizeThumbnailLookupKey(bomCellPartName);
            if (string.IsNullOrEmpty(k))
            {
                return null;
            }

            return map.TryGetValue(k, out string? p) ? p : null;
        }

        /// <summary>首选用目录索引匹配；其次 TryResolve；最后在零件名列未命中时扫描该行其它列（应对零件号列索引或 COM 读空）。</summary>
        private static string? TryPickThumbnailPathForBomRow(
            string thumbnailDirectory,
            TableAnnotation table,
            int bomRow,
            BomColumnIndices bomCols,
            int colCount,
            string partNameForThumb,
            Dictionary<string, string>? thumbNormKeyToPath,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback)
        {
            if (thumbNormKeyToPath != null && thumbNormKeyToPath.Count > 0)
            {
                string? byPrimary = TryGetThumbnailPathFromNormIndex(thumbNormKeyToPath, partNameForThumb);
                if (!string.IsNullOrEmpty(byPrimary))
                {
                    return byPrimary;
                }
            }

            string? byResolve = TryResolveThumbnailImageFile(thumbnailDirectory, partNameForThumb, thumbnailExportFallback);
            if (!string.IsNullOrEmpty(byResolve))
            {
                return byResolve;
            }

            if (thumbNormKeyToPath == null || thumbNormKeyToPath.Count == 0)
            {
                return null;
            }

            for (int c = 0; c < colCount; c++)
            {
                if (c == bomCols.PartName)
                {
                    continue;
                }

                string alt = SafeGetBomCellText(table, bomRow, c).Trim().Replace("=", "");
                if (string.IsNullOrWhiteSpace(alt))
                {
                    continue;
                }

                string? hit = TryGetThumbnailPathFromNormIndex(thumbNormKeyToPath, alt);
                if (!string.IsNullOrEmpty(hit))
                {
                    Console.WriteLine($"BOM 缩略图：行{bomRow} 零件名列未匹配图片，已用列索引 {c} 的单元格文本匹配：「{alt}」");
                    return hit;
                }
            }

            if (!string.IsNullOrWhiteSpace(partNameForThumb))
            {
                Debug.WriteLine($"BOM 缩略图：行{bomRow} 未匹配图片；零件名列「{partNameForThumb}」规范化键「{NormalizeThumbnailLookupKey(partNameForThumb)}」；索引条目数 {thumbNormKeyToPath.Count}。");
            }

            return null;
        }

        /// <param name="exportInfosFallback">与导出 PNG 时相同的 <see cref="BomPartExportInfo"/>，用于 BOM 单元格与文件名略有差异时的二次匹配。</param>
        private static string? TryResolveThumbnailImageFile(
            string thumbnailDirectory,
            string bomPartNameFromExcel,
            IEnumerable<BomPartExportInfo>? exportInfosFallback = null)
        {
            if (string.IsNullOrWhiteSpace(thumbnailDirectory) || !Directory.Exists(thumbnailDirectory))
            {
                return null;
            }

            string baseName = SanitizeThumbnailBaseFileName(bomPartNameFromExcel, "");
            foreach (string ext in new[] { ".png", ".bmp", ".jpg", ".jpeg" })
            {
                string p = Path.Combine(thumbnailDirectory, baseName + ext);
                if (File.Exists(p))
                {
                    return p;
                }
            }

            string lookupKey = NormalizeThumbnailLookupKey(bomPartNameFromExcel);
            try
            {
                foreach (string extPat in new[] { "*.png", "*.bmp", "*.jpg", "*.jpeg" })
                {
                    foreach (string fullPath in Directory.EnumerateFiles(thumbnailDirectory, extPat))
                    {
                        string fnNoExt = Path.GetFileNameWithoutExtension(fullPath);
                        if (string.Equals(NormalizeThumbnailLookupKey(fnNoExt), lookupKey, StringComparison.Ordinal))
                        {
                            return fullPath;
                        }

                        string sanitizedFn = SanitizeThumbnailBaseFileName(fnNoExt, "");
                        if (string.Equals(sanitizedFn, baseName, StringComparison.Ordinal))
                        {
                            return fullPath;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryResolveThumbnailImageFile 扫描目录失败：{ex.Message}");
            }

            if (exportInfosFallback != null)
            {
                foreach (BomPartExportInfo info in exportInfosFallback)
                {
                    if (!string.Equals(
                            NormalizeThumbnailLookupKey(bomPartNameFromExcel),
                            NormalizeThumbnailLookupKey(info.PartName),
                            StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string expectedBase = SanitizeThumbnailBaseFileName(info.PartName, info.PartPath);
                    foreach (string ext in new[] { ".png", ".bmp", ".jpg", ".jpeg" })
                    {
                        string candidate = Path.Combine(thumbnailDirectory, expectedBase + ext);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                }
            }

            return null;
        }

        private static PictureType ResolveBomThumbnailPictureType(string imagePath)
        {
            string ext = Path.GetExtension(imagePath) ?? "";
            if (string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                return PictureType.JPEG;
            }

            if (string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return PictureType.BMP;
            }

            return PictureType.PNG;
        }

        /// <summary>优先缩略图库 → 磁盘 PNG → GetJPGThumbnail 生成（并回写库）。</summary>
        private static bool TryEmbedBomRowThumbnailFromDatabaseOrDisk(
            XSSFWorkbook wb,
            IDrawing drawing,
            IRow row,
            int thumbCol0,
            int excelRow0,
            string displayName,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback,
            string? imgPath,
            string failureLogPrefix)
        {
            byte[]? dbPng = TryGetBomThumbnailPngBytes(displayName, thumbnailExportFallback);
            if (dbPng != null
                && TryEmbedBomThumbnailInExcelCell(
                    wb,
                    drawing,
                    row,
                    thumbCol0,
                    excelRow0,
                    dbPng,
                    failureLogPrefix))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(imgPath))
            {
                return TryEmbedBomThumbnailInExcelCell(
                    wb,
                    drawing,
                    row,
                    thumbCol0,
                    excelRow0,
                    imgPath,
                    failureLogPrefix);
            }

            return false;
        }

        /// <summary>
        /// 取 BOM 行缩略图 PNG：1) part_thumbnails 库 2) GetJPGThumbnail 生成并 Upsert。
        /// </summary>
        private static byte[]? TryGetBomThumbnailPngBytes(
            string displayName,
            IEnumerable<BomPartExportInfo>? thumbnailExportFallback)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return null;
            }

            BomPartExportInfo? info = FindBomPartExportInfoByDisplayName(displayName, thumbnailExportFallback);
            string fileName = info?.PartPath?.Trim() ?? "";
            string partName = !string.IsNullOrWhiteSpace(info?.PartName)
                ? info!.PartName.Trim()
                : displayName.Trim();

            try
            {
                long? fileSize = null;
                if (!string.IsNullOrWhiteSpace(fileName) && File.Exists(fileName))
                {
                    try { fileSize = new FileInfo(fileName).Length; } catch { /* ignore */ }
                }

                byte[]? cached = PartThumbnailStore.Shared.TryGetThumbnail(partName, fileName, fileSize);
                if (cached != null && cached.Length > 0)
                {
                    if (!IsBlankOrAllWhiteThumbnailBytes(cached))
                    {
                        return cached;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetBomThumbnailPngBytes 读库失败 '{partName}': {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(fileName) || !File.Exists(fileName))
            {
                return null;
            }

            string jpgPath = string.Empty;
            try
            {
                jpgPath = ThumbnailHelper.GetInstance().GetJPGThumbnail(fileName);
                if (string.IsNullOrWhiteSpace(jpgPath) || !File.Exists(jpgPath))
                {
                    return null;
                }

                if (IsBlankOrAllWhiteThumbnailFile(jpgPath))
                {
                    return null;
                }

                using (FileStream fs = new FileStream(jpgPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (Image img = Image.FromStream(fs, false, false))
                using (MemoryStream ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    byte[] png = ms.ToArray();
                    if (IsBlankOrAllWhiteThumbnailBytes(png))
                    {
                        return null;
                    }

                    try
                    {
                        long? fileSize = null;
                        try { fileSize = new FileInfo(fileName).Length; } catch { /* ignore */ }
                        PartThumbnailStore.Shared.UpsertThumbnail(partName, fileName, png, "GetJPGThumbnail", fileSize);
                    }
                    catch (Exception upsertEx)
                    {
                        Debug.WriteLine($"缩略图回写失败: {upsertEx.Message}");
                    }

                    return png;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetBomThumbnailPngBytes failed for '{fileName}': {ex.Message}");
                return null;
            }
            finally
            {
                TryDeleteFileQuiet(jpgPath);
            }
        }

        /// <summary>
        /// 将缩略图嵌入 Excel 单元格：锚定到 <paramref name="thumbCol0"/> 列当前行，<see cref="AnchorType.MoveAndResize"/> 并缩放至单元格内。
        /// </summary>
        private static bool TryEmbedBomThumbnailInExcelCell(
            XSSFWorkbook wb,
            IDrawing drawing,
            IRow row,
            int thumbCol0,
            int excelRow0,
            byte[] picBytes,
            string failureLogPrefix)
        {
            if (picBytes == null || picBytes.Length == 0)
            {
                return false;
            }

            try
            {
                GetScaledThumbnailPixelSize(
                    picBytes,
                    BomExcelThumbnailMaxWidthPx,
                    BomExcelThumbnailMaxHeightPx,
                    out _,
                    out int ph);
                int picIdx = wb.AddPicture(picBytes, PictureType.PNG);

                var anchor = new XSSFClientAnchor(0, 0, 0, 0, thumbCol0, excelRow0, thumbCol0 + 1, excelRow0 + 1);
                anchor.AnchorType = AnchorType.MoveAndResize;

                if (drawing.CreatePicture(anchor, picIdx) is XSSFPicture picture)
                {
                    picture.Resize(1.0);
                }

                row.HeightInPoints = (float)Math.Min(
                    BomExcelRowMaxHeightPoints,
                    Math.Max(BomExcelRowMinHeightPoints, ph * 72.0 / 96.0));
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"{failureLogPrefix}：{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 将缩略图嵌入 Excel 单元格：锚定到 <paramref name="thumbCol0"/> 列当前行，<see cref="AnchorType.MoveAndResize"/> 并缩放至单元格内。
        /// </summary>
        private static bool TryEmbedBomThumbnailInExcelCell(
            XSSFWorkbook wb,
            IDrawing drawing,
            IRow row,
            int thumbCol0,
            int excelRow0,
            string imgPath,
            string failureLogPrefix)
        {
            try
            {
                GetScaledThumbnailPixelSize(
                    imgPath,
                    BomExcelThumbnailMaxWidthPx,
                    BomExcelThumbnailMaxHeightPx,
                    out _,
                    out int ph);
                byte[] picBytes = File.ReadAllBytes(imgPath);
                int picIdx = wb.AddPicture(picBytes, ResolveBomThumbnailPictureType(imgPath));

                var anchor = new XSSFClientAnchor(0, 0, 0, 0, thumbCol0, excelRow0, thumbCol0 + 1, excelRow0 + 1);
                anchor.AnchorType = AnchorType.MoveAndResize;

                if (drawing.CreatePicture(anchor, picIdx) is XSSFPicture picture)
                {
                    picture.Resize(1.0);
                }

                row.HeightInPoints = (float)Math.Min(
                    BomExcelRowMaxHeightPoints,
                    Math.Max(BomExcelRowMinHeightPoints, ph * 72.0 / 96.0));
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"{failureLogPrefix}：{ex.Message}");
                return false;
            }
        }

        private static void GetScaledThumbnailPixelSize(byte[] pngBytes, int maxW, int maxH, out int w, out int h)
        {
            w = maxW;
            h = maxH;
            try
            {
                using var ms = new MemoryStream(pngBytes);
                using var img = Image.FromStream(ms);
                double scale = Math.Min(Math.Min(maxW / (double)img.Width, maxH / (double)img.Height), 1.0);
                w = Math.Max(1, (int)Math.Round(img.Width * scale));
                h = Math.Max(1, (int)Math.Round(img.Height * scale));
            }
            catch
            {
                // 忽略，使用默认尺寸
            }
        }

        private static void GetScaledThumbnailPixelSize(string imagePath, int maxW, int maxH, out int w, out int h)
        {
            w = maxW;
            h = maxH;
            try
            {
                using var img = Image.FromFile(imagePath);
                double scale = Math.Min(Math.Min(maxW / (double)img.Width, maxH / (double)img.Height), 1.0);
                w = Math.Max(1, (int)Math.Round(img.Width * scale));
                h = Math.Max(1, (int)Math.Round(img.Height * scale));
            }
            catch
            {
                // 忽略，使用默认尺寸
            }
        }

        private static List<string> BuildPreviewConfigurationAttempts(BomPartExportInfo info)
        {
            var list = new List<string>();
            void AddUnique(string? cfg)
            {
                string c = cfg ?? "";
                if (list.Exists(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                list.Add(c);
            }

            AddUnique(info.ReferencedConfiguration);
            AddUnique("");
            AddUnique("Default");
            AddUnique("默认");
            return list;
        }

        private const int MinValidBmpFileBytes = 54;
        private const int MaxThumbnailDimensionPx = 8192;

        private static bool IsLikelyValidBitmapFile(string bmpPath)
        {
            try
            {
                var fi = new FileInfo(bmpPath);
                if (!fi.Exists || fi.Length < MinValidBmpFileBytes)
                {
                    return false;
                }

                byte[] hdr = new byte[26];
                using (var fs = new FileStream(bmpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Read(hdr, 0, hdr.Length) < hdr.Length)
                    {
                        return false;
                    }
                }

                if (hdr[0] != (byte)'B' || hdr[1] != (byte)'M')
                {
                    return false;
                }

                int w = BitConverter.ToInt32(hdr, 18);
                int h = Math.Abs(BitConverter.ToInt32(hdr, 22));
                return w > 0 && h > 0 && w <= MaxThumbnailDimensionPx && h <= MaxThumbnailDimensionPx;
            }
            catch
            {
                return false;
            }
        }

        private static void EnsureDirectoryForFilePath(string filePath)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static string ToExtendedPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return full;
            }

            if (full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return @"\\?\UNC\" + full.Substring(2);
            }

            return @"\\?\" + full;
        }

        private static void CopyFileToDestinationAllowingLongPath(string sourcePath, string destPath)
        {
            EnsureDirectoryForFilePath(destPath);
            if (destPath.Length >= 240 || sourcePath.Length >= 240)
            {
                string srcExt = ToExtendedPath(sourcePath);
                string destExt = ToExtendedPath(destPath);
                if (File.Exists(destExt))
                {
                    File.Delete(destExt);
                }

                File.Copy(srcExt, destExt);
                return;
            }

            if (File.Exists(destPath))
            {
                File.Delete(destPath);
            }

            File.Copy(sourcePath, destPath);
        }

        private static bool TryConvertBmpFileToPngFile(string bmpPath, string pngOutPath, bool whitenBackground)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(bmpPath);
                using (var ms = new MemoryStream(bytes))
                using (Image loaded = Image.FromStream(ms))
                {
                    if (loaded.Width <= 0 || loaded.Height <= 0)
                    {
                        return false;
                    }

                    using (Bitmap argb = new Bitmap(loaded.Width, loaded.Height, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(argb))
                        {
                            // 不用白底再绘制，避免 GDI+ 插值改色；源拷贝保留零件本色
                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);
                        }

                        if (whitenBackground)
                        {
                            try
                            {
                                WhitenPreviewBackgroundConnectedToEdges(argb);
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"WhitenPreviewBackgroundConnectedToEdges: {ex.Message}");
                            }
                        }

                        argb.Save(pngOutPath, ImageFormat.Png);
                    }
                }

                return File.Exists(pngOutPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryConvertBmpFileToPngFile (whiten={whitenBackground}): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// SW 预览 BMP 本身往往已是彩色视口底（青/红渐变等）；另对疑难 BMP 不宜再用单纯 Clone。
        /// 绘制到 32bpp ARGB 后按边框采样色做连通域漂白，尽量得到白底缩略图。
        /// </summary>
        private static bool TrySaveBmpToPngArgb(string bmpPath, string pngOutPath)
        {
            if (string.IsNullOrWhiteSpace(bmpPath) || string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            if (!IsLikelyValidBitmapFile(bmpPath))
            {
                Debug.WriteLine($"TrySaveBmpToPngArgb: 无效或过小的 BMP：{bmpPath}");
                return false;
            }

            try
            {
                EnsureDirectoryForFilePath(pngOutPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TrySaveBmpToPngArgb: 无法创建输出目录：{ex.Message}");
                return false;
            }

            string tempPng = Path.Combine(Path.GetTempPath(), "swbom_png_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                if (!TryConvertBmpFileToPngFile(bmpPath, tempPng, whitenBackground: true))
                {
                    return false;
                }

                CopyFileToDestinationAllowingLongPath(tempPng, pngOutPath);
                return File.Exists(pngOutPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TrySaveBmpToPngArgb: {bmpPath} -> {pngOutPath}: {ex.Message}");
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPng))
                    {
                        File.Delete(tempPng);
                    }
                }
                catch
                {
                    // 忽略
                }
            }
        }

        /// <summary>判断像素是否像 SW 图形区渐变底（青/米色），用于避免把贴边的零件也漂白。</summary>
        private static bool IsLikelySolidWorksViewportBackground(int r, int g, int b)
        {
            if (r > 245 && g > 245 && b > 245)
            {
                return true;
            }

            int sum = r + g + b;
            if (sum < 200)
            {
                return false;
            }

            if (b >= g && b >= r && b > 85 && g > 65)
            {
                return true;
            }

            if (r >= 135 && g >= 105 && b >= 85 && r >= b - 20)
            {
                return true;
            }

            return r > 155 && g > 165 && b > 175 && b >= r - 15;
        }

        /// <summary>
        /// 仅漂白与 SW 视口渐变底连通的区域：边框上先筛背景色作参考，再 BFS；漂白面积过大则放弃，防止零件发灰/发白。
        /// </summary>
        private static void WhitenPreviewBackgroundConnectedToEdges(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            if (w < 2 || h < 2)
            {
                return;
            }

            const int nearWhiteDistSq = 900;
            const int bgMatchDistSq = 105 * 105;
            const double maxWhitenAreaRatio = 0.48;

            BitmapData? data = null;
            try
            {
                data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                int stride = data.Stride;
                int strideAbs = Math.Abs(stride);
                byte[] buf = new byte[strideAbs * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                byte[] original = (byte[])buf.Clone();

                int ox(int x, int y) => y * strideAbs + x * 4;

                byte B(int i) => buf[i];
                byte G(int i) => buf[i + 1];
                byte R(int i) => buf[i + 2];

                bool NearWhite(int i)
                {
                    int dr = 255 - R(i);
                    int dg = 255 - G(i);
                    int db = 255 - B(i);
                    return dr * dr + dg * dg + db * db <= nearWhiteDistSq;
                }

                int i00 = ox(0, 0);
                int iW = ox(w - 1, 0);
                int iH = ox(0, h - 1);
                int iWH = ox(w - 1, h - 1);
                if (NearWhite(i00) && NearWhite(iW) && NearWhite(iH) && NearWhite(iWH))
                {
                    return;
                }

                var refIdx = new List<int>();
                var refSeen = new HashSet<int>();
                void AddRefPixel(int x, int y)
                {
                    int p = ox(x, y);
                    if (!refSeen.Add(p))
                    {
                        return;
                    }

                    if (NearWhite(p) || IsLikelySolidWorksViewportBackground(R(p), G(p), B(p)))
                    {
                        refIdx.Add(p);
                    }
                }

                int edgeStep = Math.Max(2, Math.Min(w, h) / 12);
                for (int x = 0; x < w; x += edgeStep)
                {
                    AddRefPixel(x, 0);
                    AddRefPixel(x, h - 1);
                }

                for (int y = edgeStep; y < h - 1; y += edgeStep)
                {
                    AddRefPixel(0, y);
                    AddRefPixel(w - 1, y);
                }

                if (refIdx.Count == 0)
                {
                    return;
                }

                bool MatchBg(int i)
                {
                    int r = R(i), g = G(i), b = B(i);
                    for (int k = 0; k < refIdx.Count; k++)
                    {
                        int ri = refIdx[k];
                        if (DistSqRgb(r, g, b, R(ri), G(ri), B(ri)) <= bgMatchDistSq)
                        {
                            return true;
                        }
                    }

                    return false;
                }

                bool[] vis = new bool[w * h];
                var q = new Queue<int>();
                int whitenedCount = 0;

                void TryEnqueue(int x, int y)
                {
                    if ((uint)x >= (uint)w || (uint)y >= (uint)h)
                    {
                        return;
                    }

                    int id = y * w + x;
                    if (vis[id])
                    {
                        return;
                    }

                    int pi = ox(x, y);
                    if (!MatchBg(pi))
                    {
                        return;
                    }

                    vis[id] = true;
                    q.Enqueue(id);
                }

                for (int x = 0; x < w; x++)
                {
                    TryEnqueue(x, 0);
                    TryEnqueue(x, h - 1);
                }

                for (int y = 1; y < h - 1; y++)
                {
                    TryEnqueue(0, y);
                    TryEnqueue(w - 1, y);
                }

                while (q.Count > 0)
                {
                    int id = q.Dequeue();
                    int x = id % w;
                    int y = id / w;
                    int pi = ox(x, y);
                    buf[pi] = 255;
                    buf[pi + 1] = 255;
                    buf[pi + 2] = 255;
                    buf[pi + 3] = 255;
                    whitenedCount++;

                    TryEnqueue(x + 1, y);
                    TryEnqueue(x - 1, y);
                    TryEnqueue(x, y + 1);
                    TryEnqueue(x, y - 1);
                }

                if (whitenedCount > w * h * maxWhitenAreaRatio)
                {
                    Buffer.BlockCopy(original, 0, buf, 0, buf.Length);
                    Debug.WriteLine($"WhitenPreviewBackground: 漂白面积过大({whitenedCount}/{w * h})，已保留原图颜色。");
                    return;
                }

                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            }
            finally
            {
                if (data != null)
                {
                    bmp.UnlockBits(data);
                }
            }
        }

        private static int DistSqRgb(int r1, int g1, int b1, int r2, int g2, int b2)
        {
            int dr = r1 - r2;
            int dg = g1 - g2;
            int db = b1 - b2;
            return dr * dr + dg * dg + db * db;
        }

        private sealed class BomBodyVisibilityState
        {
            public Body2 Body { get; set; } = null!;
            public bool WasVisible { get; set; }
        }

        /// <summary>多实体零件：隐藏其它实体、显示目标实体，便于 SaveBMP 得到单实体缩略图。</summary>
        private static bool TryPrepareSheetMetalEntityThumbnailView(
            ModelDoc2 partDoc,
            string entityName,
            out List<BomBodyVisibilityState>? visibilityRestore)
        {
            visibilityRestore = null;
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            string targetName = entityName.Trim();
            if (string.IsNullOrEmpty(targetName))
            {
                return false;
            }

            PartDoc part = (PartDoc)partDoc;
            object[]? bodiesObj = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodiesObj == null || bodiesObj.Length <= 1)
            {
                return false;
            }

            Body2? targetBody = null;
            var states = new List<BomBodyVisibilityState>();
            foreach (object bodyObj in bodiesObj)
            {
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                bool wasVisible = body.Visible;
                states.Add(new BomBodyVisibilityState { Body = body, WasVisible = wasVisible });
                string bodyName = body.Name?.Trim() ?? "";
                if (targetBody == null && string.Equals(bodyName, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    targetBody = body;
                }
            }

            if (targetBody == null)
            {
                return false;
            }

            visibilityRestore = states;
            foreach (BomBodyVisibilityState st in states)
            {
                if (ReferenceEquals(st.Body, targetBody) || !st.WasVisible)
                {
                    continue;
                }

                try
                {
                    st.Body.HideBody(true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"HideBody({st.Body.Name}): {ex.Message}");
                }
            }

            try
            {
                targetBody.HideBody(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Show target body '{targetName}': {ex.Message}");
                return false;
            }

            try
            {
                partDoc.GraphicsRedraw2();
            }
            catch
            {
                // 忽略
            }

            return true;
        }

        private static void RestoreSheetMetalEntityThumbnailView(
            ModelDoc2? partDoc,
            List<BomBodyVisibilityState>? visibilityRestore)
        {
            if (partDoc == null || visibilityRestore == null || visibilityRestore.Count == 0)
            {
                return;
            }

            foreach (BomBodyVisibilityState st in visibilityRestore)
            {
                try
                {
                    st.Body.HideBody(!st.WasVisible);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"RestoreBodyVisibility({st.Body.Name}): {ex.Message}");
                }
            }

            try
            {
                partDoc.GraphicsRedraw2();
            }
            catch
            {
                // 忽略
            }
        }

        /// <summary>已在 SW 中打开的文档（按完整路径匹配）。</summary>
        private static ModelDoc2? TryGetAlreadyOpenModelByPath(SldWorks swApp, string fullPath)
        {
            if (swApp == null || string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            try
            {
                string target = Path.GetFullPath(fullPath);
                object? docsObj = swApp.GetDocuments();
                if (docsObj is not object[] docs)
                {
                    return null;
                }

                foreach (object o in docs)
                {
                    if (o is not ModelDoc2 md)
                    {
                        continue;
                    }

                    string? p = md.GetPathName();
                    if (string.IsNullOrEmpty(p))
                    {
                        continue;
                    }

                    try
                    {
                        if (string.Equals(Path.GetFullPath(p), target, StringComparison.OrdinalIgnoreCase))
                        {
                            return md;
                        }
                    }
                    catch
                    {
                        // 忽略无效路径
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryGetAlreadyOpenModelByPath: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// 导出缩略图 PNG 字节：库缓存 → Shell GetJPGThumbnail（thumbcache；全白则丢弃）→ SaveBMP 兜底。
        /// 多实体指定 <paramref name="entityName"/> 时仍优先 SaveBMP（Shell 无法孤立单实体）。
        /// </summary>
        public static bool TryExportPartThumbnailPngBytes(
            SldWorks swApp,
            string documentPath,
            out byte[]? pngBytes,
            string? referencedConfiguration = null,
            string? entityName = null)
        {
            pngBytes = null;
            if (swApp == null || string.IsNullOrWhiteSpace(documentPath))
            {
                return false;
            }

            var info = new BomPartExportInfo
            {
                PartPath = documentPath,
                PartName = Path.GetFileNameWithoutExtension(documentPath),
                ReferencedConfiguration = referencedConfiguration ?? "",
                EntityName = entityName ?? ""
            };

            string tempPng = Path.Combine(Path.GetTempPath(), "sw_topo_thumb_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                if (!TryExportBomThumbnailToPng(swApp, info, documentPath, tempPng))
                {
                    return false;
                }

                pngBytes = File.ReadAllBytes(tempPng);
                return pngBytes.Length > 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryExportPartThumbnailPngBytes: {ex.Message}");
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPng))
                    {
                        File.Delete(tempPng);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        /// <summary>从 <see cref="PartDrawingDimensionDatabase"/> 按零件名取缩略图 BLOB 写出 PNG（BOM 导出用，不 SaveBMP）。</summary>
        private static bool TryWriteThumbnailPngFromDatabase(string partName, string modelPath, string pngOutPath)
        {
            if (string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            try
            {
                string lookupName = (partName ?? "").Trim();
                if (string.IsNullOrWhiteSpace(lookupName) && !string.IsNullOrWhiteSpace(modelPath))
                {
                    lookupName = Path.GetFileNameWithoutExtension(modelPath);
                }

                if (string.IsNullOrWhiteSpace(lookupName))
                {
                    return false;
                }

                byte[]? pngBytes = PartThumbnailStore.Shared.TryGetThumbnail(lookupName, modelPath);
                if (pngBytes == null || pngBytes.Length == 0)
                {
                    return false;
                }

                string? dir = Path.GetDirectoryName(pngOutPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(pngOutPath, pngBytes);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryWriteThumbnailPngFromDatabase: {ex.Message}");
                return false;
            }
        }

        private static bool TryExportBomThumbnailToPng(
            SldWorks swApp,
            BomPartExportInfo info,
            string documentPath,
            string pngOutPath)
        {
            // 1) 库缓存（全白视为无效）→ 2) Shell GetJPGThumbnail（thumbcache；全白则失败）→ 3) SaveBMP 兜底。
            // 即使指定了 EntityName 也先尝试系统缩略图：绝大多数下料行可直接复用系统图，
            // 只有系统图缺失/无效时才打开模型并孤立实体生成，避免导出时逐行 SaveBMP。
            string partName = info?.PartName?.Trim() ?? Path.GetFileNameWithoutExtension(documentPath);
            if (TryWriteThumbnailPngFromDatabase(partName, documentPath, pngOutPath))
            {
                if (!IsBlankOrAllWhiteThumbnailFile(pngOutPath))
                {
                    return true;
                }

                TryDeleteFileQuiet(pngOutPath);
            }

            if (TryExportBomThumbnailViaJpgThumbnail(documentPath, pngOutPath))
            {
                TryUpsertBomThumbnailFromPngFile(partName, documentPath, pngOutPath, "GetJPGThumbnail");
                return true;
            }

            if (TryExportBomThumbnailViaSaveBmp(
                    swApp,
                    info,
                    documentPath,
                    pngOutPath,
                    leaveAlreadyOpenDocumentVisible: false))
            {
                TryUpsertBomThumbnailFromPngFile(partName, documentPath, pngOutPath, "SaveBMP");
                return true;
            }

            return false;
        }

        private static void TryUpsertBomThumbnailFromPngFile(
            string partName,
            string documentPath,
            string pngOutPath,
            string source)
        {
            try
            {
                byte[] png = File.ReadAllBytes(pngOutPath);
                if (png.Length <= 0)
                {
                    return;
                }

                if (IsBlankOrAllWhiteThumbnailBytes(png))
                {
                    return;
                }

                long? fileSize = null;
                try { fileSize = new FileInfo(documentPath).Length; } catch { /* ignore */ }
                PartThumbnailStore.Shared.UpsertThumbnail(partName, documentPath, png, source, fileSize);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryExportBomThumbnailToPng {source} 回写库失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 判断缩略图是否为「空白预览」（SolidWorks 新保存后 thumbcache 常见的均匀白图）。
        /// 白底上有零件的正常缩略图不应命中：要求几乎全近白，且亮度方差极低（均匀）。
        /// </summary>
        private static bool IsBlankOrAllWhiteThumbnailFile(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                return false;
            }

            try
            {
                using (FileStream fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image img = Image.FromStream(fs, false, false))
                using (Bitmap bmp = new Bitmap(img))
                {
                    return IsBlankOrAllWhiteBitmap(bmp);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IsBlankOrAllWhiteThumbnailFile: {ex.Message}");
                return false;
            }
        }

        /// <summary>判断 PNG/JPG 字节是否为均匀空白预览。</summary>
        private static bool IsBlankOrAllWhiteThumbnailBytes(byte[] imageBytes)
        {
            if (imageBytes == null || imageBytes.Length < 32)
            {
                return false;
            }

            try
            {
                using (var ms = new MemoryStream(imageBytes, writable: false))
                using (Image img = Image.FromStream(ms, false, false))
                using (Bitmap bmp = new Bitmap(img))
                {
                    return IsBlankOrAllWhiteBitmap(bmp);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"IsBlankOrAllWhiteThumbnailBytes: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 仅识别「均匀白纸」：白底零件图平均也偏白，但会有明显亮度起伏；空白预览几乎无起伏。
        /// </summary>
        private static bool IsBlankOrAllWhiteBitmap(Bitmap bmp)
        {
            if (bmp == null || bmp.Width < 1 || bmp.Height < 1)
            {
                return false;
            }

            // 近白：距纯白 ≤ 12（JPEG 压缩噪点）；内容像素：距纯白 > 40（明显零件/阴影）
            const int nearWhiteDistSq = 12 * 12;
            const int contentDistSq = 40 * 40;
            // 空白预览：近白占比极高、内容像素几乎没有，且亮度标准差极低
            const double minNearWhiteRatio = 0.998;
            const double maxContentRatio = 0.002;
            const double maxLumaStdDev = 4.5;
            const double minMeanLuma = 248.0;

            int w = bmp.Width;
            int h = bmp.Height;
            int stepX = Math.Max(1, w / 96);
            int stepY = Math.Max(1, h / 96);
            int sampled = 0;
            int nearWhite = 0;
            int content = 0;
            double sumL = 0;
            double sumL2 = 0;

            BitmapData? data = null;
            try
            {
                data = bmp.LockBits(
                    new Rectangle(0, 0, w, h),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                int strideAbs = Math.Abs(data.Stride);
                byte[] buf = new byte[strideAbs * h];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);

                for (int y = 0; y < h; y += stepY)
                {
                    int row = y * strideAbs;
                    for (int x = 0; x < w; x += stepX)
                    {
                        int i = row + x * 4;
                        int b = buf[i];
                        int g = buf[i + 1];
                        int r = buf[i + 2];
                        int dr = 255 - r;
                        int dg = 255 - g;
                        int db = 255 - b;
                        int distSq = dr * dr + dg * dg + db * db;
                        // Rec.601 亮度
                        double luma = 0.299 * r + 0.587 * g + 0.114 * b;
                        sampled++;
                        sumL += luma;
                        sumL2 += luma * luma;
                        if (distSq <= nearWhiteDistSq)
                        {
                            nearWhite++;
                        }

                        if (distSq > contentDistSq)
                        {
                            content++;
                        }
                    }
                }
            }
            finally
            {
                if (data != null)
                {
                    bmp.UnlockBits(data);
                }
            }

            if (sampled < 16)
            {
                return false;
            }

            double mean = sumL / sampled;
            double variance = (sumL2 / sampled) - (mean * mean);
            if (variance < 0)
            {
                variance = 0;
            }

            double stdDev = Math.Sqrt(variance);
            double nearRatio = (double)nearWhite / sampled;
            double contentRatio = (double)content / sampled;

            // 必须同时：几乎全近白 + 几乎无内容像素 + 整体极亮且几乎无起伏
            return nearRatio >= minNearWhiteRatio
                && contentRatio <= maxContentRatio
                && mean >= minMeanLuma
                && stdDev <= maxLumaStdDev;
        }

        private static void TryDeleteFileQuiet(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // ignore
            }
        }

        /// <summary>使用 Windows 缩略图接口获取 JPG 预览，再转存为 PNG（不打开 SolidWorks）。均匀全白预览视为失败，以便 SaveBMP 重生成。</summary>
        private static bool TryExportBomThumbnailViaJpgThumbnail(string documentPath, string pngOutPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath) || string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            if (!File.Exists(documentPath))
            {
                return false;
            }

            string jpgPath = string.Empty;
            try
            {
                jpgPath = ThumbnailHelper.GetInstance().GetJPGThumbnail(documentPath);
                if (string.IsNullOrWhiteSpace(jpgPath) || !File.Exists(jpgPath))
                {
                    return false;
                }

                // SolidWorks 新保存文件的 thumbcache 常为均匀白纸，直接判定失败走 SaveBMP
                if (IsBlankOrAllWhiteThumbnailFile(jpgPath))
                {
                    return false;
                }

                string? dir = Path.GetDirectoryName(pngOutPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (FileStream fs = new FileStream(jpgPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (Image img = Image.FromStream(fs, false, false))
                {
                    img.Save(pngOutPath, ImageFormat.Png);
                }

                if (IsBlankOrAllWhiteThumbnailFile(pngOutPath))
                {
                    TryDeleteFileQuiet(pngOutPath);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryExportBomThumbnailViaJpgThumbnail: {ex.Message}");
                TryDeleteFileQuiet(pngOutPath);
                return false;
            }
            finally
            {
                TryDeleteFileQuiet(jpgPath);
            }
        }

        /// <summary>SaveBMP 缩略图：统一切换到等轴测（<c>ShowNamedView2</c> + <see cref="swStandardViews_e.swIsometricView"/>）。</summary>
        private static void TryApplyBomThumbnailIsometricView(ModelDoc2 workDoc)
        {
            if (workDoc == null)
            {
                return;
            }

            string[] viewNames =
            {
                "*等轴测",
                "*等轴侧",
                "*Isometric",
            };

            int stdView = (int)swStandardViews_e.swIsometricView;
            foreach (string viewName in viewNames)
            {
                try
                {
                    workDoc.ShowNamedView2(viewName, stdView);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"BOM 缩略图 ShowNamedView2({viewName}): {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 右键/桥接：等轴测 + Zoomtofit + SaveBMP 截图，写入 <see cref="PartThumbnailStore"/>（本机或远程缩略图库）。
        /// </summary>
        /// <param name="entityName">多实体零件时可选孤立实体名（Body.Name）。</param>
        public static bool TryGenerateAndUpsertThumbnailViaSaveBmp(
            SldWorks swApp,
            string documentPath,
            out string message,
            string? referencedConfiguration = null,
            string? entityName = null)
        {
            message = string.Empty;
            if (swApp == null)
            {
                message = "SolidWorks 未初始化";
                return false;
            }

            string path = documentPath?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                message = "文档路径无效或文件不存在";
                return false;
            }

            if (!path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                message = "仅支持 .sldprt / .sldasm";
                return false;
            }

            string partName = Path.GetFileNameWithoutExtension(path);
            string tempPng = Path.Combine(
                Path.GetTempPath(),
                "sw_thumb_savebmp_" + Guid.NewGuid().ToString("N") + ".png");

            var info = new BomPartExportInfo
            {
                PartName = partName,
                PartPath = path,
                ReferencedConfiguration = referencedConfiguration?.Trim() ?? string.Empty,
                EntityName = entityName?.Trim() ?? string.Empty,
            };

            try
            {
                // 交互右键：文档已打开时勿 Visible=false
                if (!TryExportBomThumbnailViaSaveBmp(
                        swApp,
                        info,
                        path,
                        tempPng,
                        leaveAlreadyOpenDocumentVisible: true))
                {
                    message = $"SaveBMP 截图失败: {partName}";
                    return false;
                }

                if (!File.Exists(tempPng) || new FileInfo(tempPng).Length <= 0)
                {
                    message = $"未生成有效 PNG: {partName}";
                    return false;
                }

                byte[] png = File.ReadAllBytes(tempPng);
                long? fileSize = null;
                try { fileSize = new FileInfo(path).Length; } catch { /* ignore */ }

                PartThumbnailStore.Shared.UpsertThumbnail(partName, path, png, "SaveBMP", fileSize);
                string storeHint = PreferRemoteThumbnailStoreHint();
                message = $"已生成并上传缩略图: {partName}（{png.Length} bytes，{storeHint}）";
                Console.WriteLine($"[缩略图] {message}");
                return true;
            }
            catch (Exception ex)
            {
                message = $"生成缩略图失败: {ex.Message}";
                Debug.WriteLine(message);
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPng))
                    {
                        File.Delete(tempPng);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        private static string PreferRemoteThumbnailStoreHint()
        {
            string? env = System.Environment.GetEnvironmentVariable("SW_USE_REMOTE_THUMBNAIL_DB")
                ?? System.Environment.GetEnvironmentVariable("SW_USE_REMOTE_DB");
            bool remote = string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
            return remote ? "远程 part_thumbnails" : "本机 part_thumbnails.db";
        }

        /// <summary>
        /// <see cref="ModelDoc2.SaveBMP"/>（<see cref="IModelDoc2"/>）：第二个、第三个参数为 0 时使用图形窗口尺寸；返回 <c>false</c> 表示未生成文件。
        /// 导出前先 <see cref="TryApplyBomThumbnailIsometricView"/>，再 <see cref="ModelDoc2.ViewZoomtofit2"/> 居中适配。
        /// 需打开并激活文档；若为本函数打开的文档会在结束时<strong>不保存</strong>快速关闭（<see cref="fast_document_close.CloseWithoutSave"/>）；
        /// 若文档此前已打开且 <paramref name="leaveAlreadyOpenDocumentVisible"/> 为 false，则导出结束后设 <c>Visible=false</c>（批量 BOM 用）。
        /// </summary>
        private static bool TryExportBomThumbnailViaSaveBmp(
            SldWorks swApp,
            BomPartExportInfo info,
            string documentPath,
            string pngOutPath,
            bool leaveAlreadyOpenDocumentVisible = false)
        {
            if (swApp == null || info == null || string.IsNullOrWhiteSpace(documentPath) || string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            if (!File.Exists(documentPath))
            {
                return false;
            }

            string pathExt = Path.GetExtension(documentPath);
            int docTypeSw;
            if (string.Equals(pathExt, ".sldasm", StringComparison.OrdinalIgnoreCase))
            {
                docTypeSw = (int)swDocumentTypes_e.swDocASSEMBLY;
            }
            else if (string.Equals(pathExt, ".sldprt", StringComparison.OrdinalIgnoreCase))
            {
                docTypeSw = (int)swDocumentTypes_e.swDocPART;
            }
            else
            {
                return false;
            }

            string tempBmp = Path.Combine(Path.GetTempPath(), "swbom_savebmp_" + Guid.NewGuid().ToString("N") + ".bmp");
            string restoreTitle = "";
            ModelDoc2? workDoc = null;
            bool weOpened = false;

            try
            {
                try
                {
                    ModelDoc2? activeBefore = swApp.ActiveDoc as ModelDoc2;
                    restoreTitle = activeBefore?.GetTitle() ?? "";
                }
                catch
                {
                    restoreTitle = "";
                }

                try
                {
                    string fullTarget = Path.GetFullPath(documentPath);
                    workDoc = TryGetAlreadyOpenModelByPath(swApp, fullTarget);
                }
                catch
                {
                    workDoc = null;
                }

                if (workDoc == null)
                {
                    int errors = 0;
                    int warnings = 0;
                    workDoc = swApp.OpenDoc6(
                        documentPath,
                        docTypeSw,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "",
                        ref errors,
                        ref warnings) as ModelDoc2;
                    weOpened = workDoc != null;
                }

                if (workDoc == null)
                {
                    return false;
                }

                try
                {
                    string workTitle = workDoc.GetTitle() ?? "";
                    if (!string.IsNullOrWhiteSpace(workTitle))
                    {
                        int actErr = 0;
                        swApp.ActivateDoc3(
                            workTitle,
                            true,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref actErr);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"SaveBMP ActivateDoc3: {ex.Message}");
                }

                PumpStaMessagesIfHosted();

                string cfg = info.ReferencedConfiguration?.Trim() ?? "";
                if (!string.IsNullOrEmpty(cfg))
                {
                    try
                    {
                        workDoc.ShowConfiguration2(cfg);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"ShowConfiguration2({cfg}): {ex.Message}");
                    }

                    PumpStaMessagesIfHosted();
                }

                List<BomBodyVisibilityState>? bodyVisRestore = null;
                if (docTypeSw == (int)swDocumentTypes_e.swDocPART
                    && !string.IsNullOrWhiteSpace(info.EntityName))
                {
                    TryPrepareSheetMetalEntityThumbnailView(workDoc, info.EntityName, out bodyVisRestore);
                }

                try
                {
                    TryApplyBomThumbnailIsometricView(workDoc);

                    try
                    {
                        workDoc.ViewZoomtofit2();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"BOM 缩略图 ViewZoomtofit2: {ex.Message}");
                    }

                    PumpStaMessagesIfHosted();

                    bool saveBmpOk = workDoc.SaveBMP(tempBmp, 0, 0);
                    if (!saveBmpOk || !File.Exists(tempBmp))
                    {
                        return false;
                    }

                    return TrySaveBmpToPngArgb(tempBmp, pngOutPath);
                }
                finally
                {
                    RestoreSheetMetalEntityThumbnailView(workDoc, bodyVisRestore);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TryExportBomThumbnailViaSaveBmp: {ex.Message}");
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempBmp))
                    {
                        File.Delete(tempBmp);
                    }
                }
                catch
                {
                    // 忽略
                }

                if (weOpened && workDoc != null)
                {
                    fast_document_close.CloseWithoutSave(swApp, workDoc, documentPath);
                }
                else if (workDoc != null && !leaveAlreadyOpenDocumentVisible)
                {
                    try
                    {
                        workDoc.Visible = false;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"BOM 缩略图 Visible=false: {ex.Message}");
                    }
                }

                if (!string.IsNullOrEmpty(restoreTitle)
                    && (weOpened || !leaveAlreadyOpenDocumentVisible))
                {
                    try
                    {
                        int re = 0;
                        swApp.ActivateDoc3(
                            restoreTitle,
                            true,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref re);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"恢复活动文档: {ex.Message}");
                    }
                }

                PumpStaMessagesIfHosted();
            }
        }

        /// <summary>
        /// <see cref="ISldWorks.GetPreviewBitmapFile"/> 将文档内保存的预览写出为 BMP，再经 <see cref="TrySaveBmpToPngArgb"/> 保存 PNG（不打开模型）。
        /// </summary>
        private static bool TryExportBomThumbnailViaPreviewBitmapFile(
            SldWorks swApp,
            BomPartExportInfo info,
            string documentPath,
            string pngOutPath)
        {
            if (swApp == null || info == null || string.IsNullOrWhiteSpace(documentPath) || string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            if (!File.Exists(documentPath))
            {
                return false;
            }

            string tempBmp = Path.Combine(Path.GetTempPath(), "swbom_thumb_" + Guid.NewGuid().ToString("N") + ".bmp");
            List<string> configAttempts = BuildPreviewConfigurationAttempts(info);

            try
            {
                foreach (string cfg in configAttempts)
                {
                    try
                    {
                        if (File.Exists(tempBmp))
                        {
                            try
                            {
                                File.Delete(tempBmp);
                            }
                            catch
                            {
                                // 忽略
                            }
                        }

                        bool apiOk = swApp.GetPreviewBitmapFile(documentPath, cfg, tempBmp);
                        if (!apiOk || !File.Exists(tempBmp) || !IsLikelyValidBitmapFile(tempBmp))
                        {
                            PumpStaMessagesIfHosted();
                            continue;
                        }

                        if (TrySaveBmpToPngArgb(tempBmp, pngOutPath))
                        {
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"GetPreviewBitmapFile('{documentPath}', cfg='{cfg}'): {ex.Message}");
                    }
                }

                Debug.WriteLine($"无法从文档预览生成缩略图（请保存模型以更新预览）：{documentPath}");
                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"预览导出缩略图异常：{documentPath} -> {pngOutPath}，{ex.Message}");
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempBmp))
                    {
                        File.Delete(tempBmp);
                    }
                }
                catch
                {
                    // 忽略
                }
            }
        }

        /// <summary>碳钢密度 7.85 g/cm³；不锈钢 7.93 g/cm³，换算为 kg/mm³。</summary>
        private const double SheetMetalCarbonSteelDensityKgPerMm3 = 7.85 / 1_000_000.0;
        private const double SheetMetalStainlessSteelDensityKgPerMm3 = 7.93 / 1_000_000.0;

        private static double ResolveSheetMetalDensityKgPerMm3(bool isStainless)
        {
            return isStainless ? SheetMetalStainlessSteelDensityKgPerMm3 : SheetMetalCarbonSteelDensityKgPerMm3;
        }

        /// <summary>由板厚（mm）×表面积（mm²）计算体积，再按材质密度换算单件重量（kg）。</summary>
        private static bool TryComputeUnitSheetMetalWeightKgFromThicknessAndArea(
            double thicknessMm,
            double surfaceAreaMm2,
            bool isStainless,
            out double weightKg)
        {
            weightKg = 0;
            if (thicknessMm <= 0 || surfaceAreaMm2 <= 0)
            {
                return false;
            }

            double volumeMm3 = thicknessMm * surfaceAreaMm2;
            weightKg = volumeMm3 * ResolveSheetMetalDensityKgPerMm3(isStainless);
            return weightKg > 0;
        }

        /// <summary>总重量（kg）= 数量 × 板厚(mm) × 表面积(mm²) × 材质密度。</summary>
        private static bool TryComputeTotalWeightKg(
            int quantity,
            double thicknessMm,
            double surfaceAreaMm2,
            bool isStainless,
            out double totalWeightKg)
        {
            totalWeightKg = 0;
            if (quantity <= 0
                || !TryComputeUnitSheetMetalWeightKgFromThicknessAndArea(thicknessMm, surfaceAreaMm2, isStainless, out double unitWeightKg))
            {
                return false;
            }

            totalWeightKg = unitWeightKg * quantity;
            return totalWeightKg > 0;
        }

        private static string FormatTotalWeightDisplay(int quantity, double thicknessMm, double surfaceAreaMm2, bool isStainless)
        {
            if (!TryComputeTotalWeightKg(quantity, thicknessMm, surfaceAreaMm2, isStainless, out double totalWeightKg))
            {
                return "";
            }

            return Math.Round(totalWeightKg, 2).ToString("F2", CultureInfo.InvariantCulture);
        }

        /// <summary>总重量（kg）= 数量 × 板厚(mm) × 表面积(mm²) × 材质密度（铁 7.85 / 不锈钢 7.93 g/cm³）。</summary>
        public static string FormatSheetMetalTotalWeightKgDisplay(
            int quantity,
            double thicknessMm,
            double surfaceAreaMm2,
            bool isStainlessSheetMetal)
        {
            return FormatTotalWeightDisplay(quantity, thicknessMm, surfaceAreaMm2, isStainlessSheetMetal);
        }

        /// <summary>总喷涂面积（m²）= 数量 × 表面积(mm²) ÷ 10⁶ × 2（双面）。</summary>
        private static bool TryComputeTotalSprayAreaSqM(int quantity, double surfaceAreaMm2, out double totalSprayAreaSqM)
        {
            totalSprayAreaSqM = 0;
            if (quantity <= 0 || surfaceAreaMm2 <= 0)
            {
                return false;
            }

            totalSprayAreaSqM = quantity * surfaceAreaMm2 / 1_000_000.0 * 2.0;
            return totalSprayAreaSqM > 0;
        }

        private static string FormatTotalSprayAreaDisplay(int quantity, double surfaceAreaMm2)
        {
            if (!TryComputeTotalSprayAreaSqM(quantity, surfaceAreaMm2, out double areaSqM))
            {
                return "";
            }

            return Math.Round(areaSqM, 2).ToString("F2", CultureInfo.InvariantCulture);
        }

        private static int ReadBomRowQuantityOrZero(TableAnnotation table, int bomRow, BomColumnIndices bomCols)
        {
            return TryReadBomRowQuantity(table, bomCols, bomRow, out int quantity) ? quantity : 0;
        }

        /// <summary>
        /// 格式化尺寸值，如果能取整则返回整数形式，否则保留一位小数
        /// </summary>
        /// <param name="value">尺寸值</param>
        /// <returns>格式化后的字符串</returns>
        static private string FormatDimension(double value)
        {
            if (Math.Abs(value - Math.Round(value)) < 1e-9)
            {
                return ((int)Math.Round(value)).ToString();
            }
            else
            {
                return value.ToString("F1");
            }
        }

        /// <summary>名称最大数与规格尺寸最大数允许偏差（mm）。</summary>
        private const double TubeNameDimMaxDiffToleranceMm = 7.0;

        /// <summary>名称/规格两侧最大数均须大于该值才做校验（避免截面 40/60 等误报）。</summary>
        private const double NameDimMaxDiffMinNumberMm = 400.0;

        private sealed class NameDimMaxMismatchCandidate
        {
            public int BomRow;
            public string PartPath = string.Empty;
            public string OldDisplayName = string.Empty;
            public string NewDisplayName = string.Empty;
            public double NameMax;
            public double DimMax;
            public string DimensionDisplay = string.Empty;
            public ModelDoc2? PartDoc;
            public Component2? Component;

            public override string ToString()
            {
                return $"{OldDisplayName} → {NewDisplayName}（名称 {FormatDimension(NameMax)} → 规格 {FormatDimension(DimMax)}，差 {FormatDimension(Math.Abs(NameMax - DimMax))}；规格：{DimensionDisplay}）";
            }
        }

        /// <summary>从文本中提取所有数值，取最大者（用于零件名/规格尺寸对比）。</summary>
        private static bool TryGetLargestNumberInText(string? text, out double maxValue)
        {
            maxValue = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            MatchCollection matches = Regex.Matches(text, @"\d+(?:\.\d+)?");
            bool found = false;
            foreach (Match match in matches)
            {
                if (match == null || !match.Success)
                {
                    continue;
                }

                if (!double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    && !double.TryParse(match.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
                {
                    continue;
                }

                if (!found || value > maxValue)
                {
                    maxValue = value;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// 规格尺寸最大数与零件名称最大数：两侧均 &gt; <see cref="NameDimMaxDiffMinNumberMm"/>，
        /// 且相差超过 <see cref="TubeNameDimMaxDiffToleranceMm"/> 时返回 true。
        /// </summary>
        private static bool TryGetNameDimensionMaxMismatch(
            string? canonicalPartName,
            string? bomPartName,
            string? dimensionStr,
            out double nameMax,
            out double dimMax,
            out string nameSource)
        {
            nameMax = 0;
            dimMax = 0;
            nameSource = string.Empty;
            if (!TryGetLargestNumberInText(dimensionStr, out dimMax))
            {
                return false;
            }

            nameSource = canonicalPartName?.Trim() ?? string.Empty;
            if (!TryGetLargestNumberInText(nameSource, out nameMax))
            {
                nameSource = bomPartName?.Trim() ?? string.Empty;
                if (!TryGetLargestNumberInText(nameSource, out nameMax))
                {
                    nameSource = string.Empty;
                    return false;
                }
            }

            if (nameMax <= NameDimMaxDiffMinNumberMm || dimMax <= NameDimMaxDiffMinNumberMm)
            {
                return false;
            }

            if (Math.Abs(nameMax - dimMax) > TubeNameDimMaxDiffToleranceMm
                && ContainsNumberValueInText(nameSource, dimMax))
            {
                return false;
            }

            return Math.Abs(nameMax - dimMax) > TubeNameDimMaxDiffToleranceMm;
        }

        private static bool ContainsNumberValueInText(string? text, double expectedValue)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            MatchCollection matches = Regex.Matches(text, @"\d+(?:\.\d+)?");
            foreach (Match match in matches)
            {
                if (match == null || !match.Success)
                {
                    continue;
                }

                if ((!double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    && !double.TryParse(match.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
                    || Math.Abs(value - expectedValue) > 1e-6)
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private static bool TryBuildNameDimMaxFixedDisplayName(
            string? canonicalPartName,
            string? bomPartName,
            string nameSource,
            double nameMax,
            double dimMax,
            out string oldDisplayName,
            out string newDisplayName)
        {
            oldDisplayName = !string.IsNullOrWhiteSpace(canonicalPartName)
                ? canonicalPartName.Trim()
                : (bomPartName?.Trim() ?? string.Empty);
            newDisplayName = oldDisplayName;
            if (!TryReplaceNumberInText(nameSource, nameMax, dimMax, out string fixedNameSource)
                || string.Equals(fixedNameSource, nameSource, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.Equals(nameSource, oldDisplayName, StringComparison.Ordinal))
            {
                newDisplayName = fixedNameSource;
            }
            else if (TryReplaceNumberInText(oldDisplayName, nameMax, dimMax, out string fixedDisplay))
            {
                newDisplayName = fixedDisplay;
            }
            else
            {
                newDisplayName = fixedNameSource;
            }

            return !string.Equals(newDisplayName, oldDisplayName, StringComparison.Ordinal);
        }

        /// <summary>改名 + SaveReferenced 落盘 + SaveBMP；可选回写 SW BOM 表零件名单元格。</summary>
        private static void ApplyNameDimMaxMismatchFix(
            SldWorks swApp,
            ModelDoc2 swModel,
            TableAnnotation? swTableAnnotation,
            BomColumnIndices bomCols,
            int bomRow,
            ModelDoc2 partDoc,
            Component2 targetComponent,
            Dictionary<string, Component2> componentMap,
            HashSet<string> renamedPartPaths,
            List<string> fixedNotes,
            string assemblyFullPath,
            ref string partPath,
            ref string partname,
            ref string canonicalPartName,
            ref List<string> quantityAccumulationKeys,
            string oldDisplayName,
            string newDisplayName,
            double nameMax,
            double dimMax,
            string logPrefix)
        {
            bool renamedOk = false;
            bool savedOk = false;
            bool thumbOk = false;
            if (!string.IsNullOrWhiteSpace(partPath) && renamedPartPaths.Add(partPath))
            {
                renamedOk = EquationModifier.TrySyncPartComponentNameNumber(
                    swApp,
                    partDoc,
                    nameMax,
                    dimMax);
                if (renamedOk)
                {
                    string refreshedPath = partDoc.GetPathName() ?? partPath;
                    if (!string.IsNullOrWhiteSpace(refreshedPath)
                        && !string.Equals(refreshedPath, partPath, StringComparison.OrdinalIgnoreCase))
                    {
                        renamedPartPaths.Add(refreshedPath);
                        partPath = refreshedPath;
                    }

                    RegisterComponentForBomMap(componentMap, targetComponent);
                    TrySaveAndRegenerateThumbnailAfterTubeRename(
                        swApp,
                        swModel,
                        partDoc,
                        targetComponent,
                        assemblyFullPath,
                        newDisplayName,
                        ref partPath,
                        out savedOk,
                        out thumbOk);
                    if (!string.IsNullOrWhiteSpace(partPath))
                    {
                        renamedPartPaths.Add(partPath);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(partPath) && renamedPartPaths.Contains(partPath))
            {
                renamedOk = true;
                savedOk = true;
                thumbOk = true;
            }

            if (swTableAnnotation != null && bomCols.PartName >= 0 && bomRow >= 0)
            {
                swTableAnnotation.set_Text(bomRow, bomCols.PartName, newDisplayName);
            }

            partname = newDisplayName;
            canonicalPartName = newDisplayName;
            quantityAccumulationKeys = new List<string> { partname };

            string renameStatus = renamedOk
                ? $"，已改名{(savedOk ? "/已保存" : "/保存失败")}{(thumbOk ? "/已SaveBMP缩略图" : "/缩略图失败")}"
                : "，BOM表已改/改名未成功";
            string fixNote =
                $"{oldDisplayName} → {newDisplayName}（名称最大数 {FormatDimension(nameMax)} → 规格 {FormatDimension(dimMax)}{renameStatus}）";
            if (!fixedNotes.Contains(fixNote))
            {
                fixedNotes.Add(fixNote);
            }

            Console.WriteLine($"[{logPrefix}] 已校正名称: {fixNote}");
        }

        /// <summary>
        /// 喷漆单位零件 BOM：收集名称/规格最大数超差项，弹窗勾选后改名落盘，并返回更新零件名后的行列表。
        /// </summary>
        private static List<PaintUnitPartBomRow> ApplyPaintUnitPartBomNameDimMaxMismatchFixes(
            SldWorks swApp,
            ModelDoc2 swModel,
            string assemblyFullPath,
            List<PaintUnitPartBomRow> partRows,
            Dictionary<string, BomPartExportInfo> bomPartsForExport,
            List<string> fixedNotes)
        {
            if (partRows == null || partRows.Count == 0 || swApp == null || swModel == null)
            {
                return partRows ?? new List<PaintUnitPartBomRow>();
            }

            Dictionary<string, Component2> componentMap = BuildComponentMapForBomMatch((AssemblyDoc)swModel);
            var candidates = new List<NameDimMaxMismatchCandidate>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectPaintUnitNameDimMismatchCandidates(partRows, componentMap, candidates, seenPaths);

            if (candidates.Count == 0)
            {
                Console.WriteLine("[零件BOM] 名称/规格最大数校验：无超差项（需两侧最大数均 >400 且相差 >±7）。");
                return partRows;
            }

            Console.WriteLine($"[零件BOM] 名称/规格最大数超差候选 {candidates.Count} 项，等待勾选…");
            List<NameDimMaxMismatchCandidate> selected = PromptSelectNameDimMaxMismatchFixes(candidates);
            if (selected.Count == 0)
            {
                return partRows;
            }

            var renamedPartPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var renameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (NameDimMaxMismatchCandidate cand in selected)
            {
                if (cand?.PartDoc == null || cand.Component == null)
                {
                    continue;
                }

                string fixPartPath = cand.PartPath ?? string.Empty;
                string fixPartName = cand.OldDisplayName;
                string fixCanonical = cand.OldDisplayName;
                List<string> fixQtyKeys = new List<string> { cand.OldDisplayName };
                ApplyNameDimMaxMismatchFix(
                    swApp,
                    swModel,
                    swTableAnnotation: null,
                    bomCols: default,
                    bomRow: -1,
                    cand.PartDoc,
                    cand.Component,
                    componentMap,
                    renamedPartPaths,
                    fixedNotes,
                    assemblyFullPath,
                    ref fixPartPath,
                    ref fixPartName,
                    ref fixCanonical,
                    ref fixQtyKeys,
                    cand.OldDisplayName,
                    cand.NewDisplayName,
                    cand.NameMax,
                    cand.DimMax,
                    logPrefix: "零件BOM");

                renameMap[cand.OldDisplayName] = cand.NewDisplayName;

                string oldKey = MakeBomPartExportRowKey(cand.PartPath, cand.OldDisplayName);
                string newKey = MakeBomPartExportRowKey(fixPartPath, cand.NewDisplayName);
                if (!string.IsNullOrEmpty(oldKey)
                    && bomPartsForExport.TryGetValue(oldKey, out BomPartExportInfo? exportInfo)
                    && exportInfo != null)
                {
                    bomPartsForExport.Remove(oldKey);
                    exportInfo.PartName = cand.NewDisplayName;
                    exportInfo.PartPath = fixPartPath;
                    if (!string.IsNullOrEmpty(newKey))
                    {
                        bomPartsForExport[newKey] = exportInfo;
                    }
                }
                else
                {
                    // 按旧名兜底更新导出清单
                    foreach (KeyValuePair<string, BomPartExportInfo> kv in bomPartsForExport.ToList())
                    {
                        if (kv.Value != null
                            && string.Equals(kv.Value.PartName, cand.OldDisplayName, StringComparison.OrdinalIgnoreCase))
                        {
                            bomPartsForExport.Remove(kv.Key);
                            kv.Value.PartName = cand.NewDisplayName;
                            if (!string.IsNullOrWhiteSpace(fixPartPath))
                            {
                                kv.Value.PartPath = fixPartPath;
                            }

                            string nk = MakeBomPartExportRowKey(kv.Value.PartPath, kv.Value.PartName);
                            if (!string.IsNullOrEmpty(nk))
                            {
                                bomPartsForExport[nk] = kv.Value;
                            }
                        }
                    }
                }
            }

            if (renameMap.Count == 0)
            {
                return partRows;
            }

            return RemapPaintUnitPartBomRowNames(partRows, renameMap);
        }

        private static void CollectPaintUnitNameDimMismatchCandidates(
            IReadOnlyList<PaintUnitPartBomRow> rows,
            Dictionary<string, Component2> componentMap,
            List<NameDimMaxMismatchCandidate> candidates,
            HashSet<string> seenPaths)
        {
            if (rows == null || rows.Count == 0)
            {
                return;
            }

            foreach (PaintUnitPartBomRow row in rows)
            {
                string name = row.PartName?.Trim() ?? string.Empty;
                string spec = !string.IsNullOrWhiteSpace(row.SpecDimension)
                    ? row.SpecDimension
                    : (row.Dimension ?? string.Empty);

                if (!string.IsNullOrWhiteSpace(name)
                    && TryGetNameDimensionMaxMismatch(name, name, spec, out double nameMax, out double dimMax, out string nameSource)
                    && TryBuildNameDimMaxFixedDisplayName(
                        name,
                        name,
                        nameSource,
                        nameMax,
                        dimMax,
                        out string oldDisplayName,
                        out string newDisplayName)
                    && TryFindComponentForBomPartName(name, componentMap, out Component2? comp)
                    && comp != null)
                {
                    TryResolveLightweightComponentForBomFilter(comp);
                    ModelDoc2? partDoc = comp.GetModelDoc2() as ModelDoc2;
                    if (partDoc != null && partDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                    {
                        string partPath = partDoc.GetPathName()?.Trim()
                            ?? comp.GetPathName()?.Trim()
                            ?? string.Empty;
                        string dedupeKey = !string.IsNullOrEmpty(partPath) ? partPath : oldDisplayName;
                        if (seenPaths.Add(dedupeKey))
                        {
                            candidates.Add(new NameDimMaxMismatchCandidate
                            {
                                BomRow = -1,
                                PartPath = partPath,
                                OldDisplayName = oldDisplayName,
                                NewDisplayName = newDisplayName,
                                NameMax = nameMax,
                                DimMax = dimMax,
                                DimensionDisplay = spec,
                                PartDoc = partDoc,
                                Component = comp,
                            });
                        }
                    }
                }

                if (row.Children != null && row.Children.Count > 0)
                {
                    CollectPaintUnitNameDimMismatchCandidates(row.Children, componentMap, candidates, seenPaths);
                }
            }
        }

        private static List<PaintUnitPartBomRow> RemapPaintUnitPartBomRowNames(
            IReadOnlyList<PaintUnitPartBomRow> rows,
            Dictionary<string, string> renameMap)
        {
            var result = new List<PaintUnitPartBomRow>(rows.Count);
            foreach (PaintUnitPartBomRow row in rows)
            {
                string name = row.PartName ?? string.Empty;
                if (!renameMap.TryGetValue(name, out string? newName) || string.IsNullOrWhiteSpace(newName))
                {
                    newName = name;
                }

                IReadOnlyList<PaintUnitPartBomRow> children = row.Children != null && row.Children.Count > 0
                    ? RemapPaintUnitPartBomRowNames(row.Children, renameMap)
                    : Array.Empty<PaintUnitPartBomRow>();

                result.Add(new PaintUnitPartBomRow(
                    newName,
                    row.Quantity,
                    row.Dimension,
                    row.SpecDimension,
                    row.PaintStatus,
                    row.CategoryGroup,
                    row.PaintColor,
                    row.WholeMachineGroup,
                    row.PartPath,
                    children,
                    row.PartWholeMachineBomPath));
            }

            return result;
        }

        /// <summary>零件 BOM：勾选要按规格尺寸校正名称的项；取消/全不选则返回空列表。</summary>
        private static List<NameDimMaxMismatchCandidate> PromptSelectNameDimMaxMismatchFixes(
            IReadOnlyList<NameDimMaxMismatchCandidate> candidates)
        {
            var selected = new List<NameDimMaxMismatchCandidate>();
            if (candidates == null || candidates.Count == 0)
            {
                return selected;
            }

            try
            {
                Console.WriteLine(
                    $"[零件BOM] 正在弹出「修改名称」窗口（共 {candidates.Count} 项，请查看置顶对话框 / 任务栏）…");

                using (var form = new Form())
                {
                    form.Text = "修改名称：名称/规格最大数超差";
                    form.Width = 720;
                    form.Height = 520;
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.MinimizeBox = false;
                    form.MaximizeBox = true;
                    // 任务栏可见，避免被 SolidWorks 挡住后误以为卡死
                    form.ShowInTaskbar = true;
                    form.Padding = new Padding(10);
                    form.TopMost = true;
                    form.Shown += (_, __) => ForceWinFormsDialogToFront(form);

                    var tip = new Label
                    {
                        Dock = DockStyle.Top,
                        Height = 48,
                        Text =
                            $"以下零件名称最大数与规格尺寸最大数均 >{NameDimMaxDiffMinNumberMm:0} 且相差超过 ±{TubeNameDimMaxDiffToleranceMm:0} mm。\n请勾选要按规格尺寸改名（并保存/生成缩略图）的项；不改可点「跳过」。",
                    };

                    var listBox = new CheckedListBox
                    {
                        Dock = DockStyle.Fill,
                        CheckOnClick = true,
                        IntegralHeight = false,
                    };
                    foreach (NameDimMaxMismatchCandidate c in candidates)
                    {
                        listBox.Items.Add(c, true);
                    }

                    var buttonPanel = new FlowLayoutPanel
                    {
                        Dock = DockStyle.Bottom,
                        Height = 44,
                        FlowDirection = FlowDirection.LeftToRight,
                        WrapContents = false,
                        Padding = new Padding(0, 8, 0, 0),
                    };
                    var allButton = new Button { Text = "全选", Width = 72, AutoSize = false };
                    var noneButton = new Button { Text = "全不选", Width = 72, AutoSize = false };
                    var okButton = new Button { Text = "改所选", Width = 88, DialogResult = DialogResult.OK, AutoSize = false };
                    var skipButton = new Button { Text = "跳过", Width = 72, DialogResult = DialogResult.Cancel, AutoSize = false };
                    allButton.Click += (_, __) =>
                    {
                        for (int i = 0; i < listBox.Items.Count; i++)
                        {
                            listBox.SetItemChecked(i, true);
                        }
                    };
                    noneButton.Click += (_, __) =>
                    {
                        for (int i = 0; i < listBox.Items.Count; i++)
                        {
                            listBox.SetItemChecked(i, false);
                        }
                    };
                    buttonPanel.Controls.AddRange(new Control[] { allButton, noneButton, okButton, skipButton });

                    form.Controls.Add(listBox);
                    form.Controls.Add(buttonPanel);
                    form.Controls.Add(tip);
                    form.AcceptButton = okButton;
                    form.CancelButton = skipButton;

                    if (form.ShowDialog() != DialogResult.OK)
                    {
                        Console.WriteLine($"[零件BOM] 用户跳过名称/规格校验，共 {candidates.Count} 项未改。");
                        return selected;
                    }

                    foreach (object item in listBox.CheckedItems)
                    {
                        if (item is NameDimMaxMismatchCandidate c)
                        {
                            selected.Add(c);
                        }
                    }

                    Console.WriteLine($"[零件BOM] 用户选择修改 {selected.Count}/{candidates.Count} 项名称。");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[零件BOM] 名称校验勾选窗失败: {ex.Message}");
            }

            return selected;
        }

        /// <summary>SW 前台时常把 WinForms 对话框压到后面；显示后强制置顶并抢焦点。</summary>
        private static void ForceWinFormsDialogToFront(Form form)
        {
            if (form == null || form.IsDisposed)
            {
                return;
            }

            try
            {
                form.WindowState = FormWindowState.Normal;
                form.BringToFront();
                form.Activate();
                form.Focus();
                // 开关一次 TopMost，促使窗口重新置顶到 SolidWorks 之上
                form.TopMost = false;
                form.TopMost = true;
                TrySetForegroundWindow(form.Handle);
                SystemSounds.Asterisk.Play();
            }
            catch
            {
                // ignore
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>
        /// SW 前台时普通 MessageBox 常被压到 SolidWorks 后面，几乎没存在感。
        /// 参照「修改名称」勾选窗：置顶 Form + Shown 后强制前台，只带一个「确定」按钮。
        /// detail 为空时只显示 summary 一段文字。
        /// </summary>
        private static void ShowTopMostNoticeDialog(string caption, string summary, string detail)
        {
            try
            {
                bool hasDetail = !string.IsNullOrEmpty(detail);
                using (var form = new Form())
                {
                    form.Text = caption;
                    form.Width = 640;
                    form.Height = 480;
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.MinimizeBox = false;
                    form.MaximizeBox = true;
                    // 任务栏可见，避免被 SolidWorks 挡住后误以为卡死
                    form.ShowInTaskbar = true;
                    form.Padding = new Padding(10);
                    form.TopMost = true;
                    form.Shown += (_, __) => ForceWinFormsDialogToFront(form);

                    var tip = new Label
                    {
                        Dock = hasDetail ? DockStyle.Top : DockStyle.Fill,
                        Height = 48,
                        Text = summary,
                    };

                    var buttonPanel = new FlowLayoutPanel
                    {
                        Dock = DockStyle.Bottom,
                        Height = 44,
                        FlowDirection = FlowDirection.LeftToRight,
                        WrapContents = false,
                        Padding = new Padding(0, 8, 0, 0),
                    };
                    var okButton = new Button { Text = "确定", Width = 88, DialogResult = DialogResult.OK, AutoSize = false };
                    buttonPanel.Controls.Add(okButton);

                    if (hasDetail)
                    {
                        var detailBox = new TextBox
                        {
                            Dock = DockStyle.Fill,
                            Multiline = true,
                            ReadOnly = true,
                            ScrollBars = ScrollBars.Vertical,
                            Text = detail,
                        };
                        form.Controls.Add(detailBox);
                        form.Controls.Add(buttonPanel);
                        form.Controls.Add(tip);
                    }
                    else
                    {
                        form.Controls.Add(tip);
                        form.Controls.Add(buttonPanel);
                    }
                    form.AcceptButton = okButton;
                    form.CancelButton = okButton;

                    form.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{caption}] 置顶提示窗弹出失败，回退普通 MessageBox：{ex.Message}");
                MessageBox.Show(
                    $"{summary}\n\n{detail}",
                    caption,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private static void TrySetForegroundWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            try
            {
                SetForegroundWindow(hwnd);
            }
            catch
            {
                // ignore
            }
        }

        /// <summary>将文本中第一次出现的、数值等于 <paramref name="oldNumber"/> 的独立数字替换为新值。</summary>
        private static bool TryReplaceNumberInText(
            string? text,
            double oldNumber,
            double newNumber,
            out string newText)
        {
            newText = text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string newToken = FormatDimension(newNumber);
            MatchCollection matches = Regex.Matches(text, @"\d+(?:\.\d+)?");
            foreach (Match match in matches)
            {
                if (match == null || !match.Success)
                {
                    continue;
                }

                if (!double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    && !double.TryParse(match.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
                {
                    continue;
                }

                if (Math.Abs(value - oldNumber) > 1e-6)
                {
                    continue;
                }

                newText = text.Substring(0, match.Index) + newToken + text.Substring(match.Index + match.Length);
                return true;
            }

            return false;
        }

        /// <summary>
        /// RenameDocument 后必须带 <see cref="swSaveAsOptions_e.swSaveAsOptions_SaveReferenced"/> 保存装配体，磁盘文件名才会真正改掉。
        /// </summary>
        private static bool TrySaveAssemblyWithRenamedReferences(ModelDoc2? assemblyDoc, out int errors, out int warnings)
        {
            errors = 0;
            warnings = 0;
            if (assemblyDoc == null || assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return false;
            }

            try
            {
                int opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                    | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced
                    | (int)swSaveAsOptions_e.swSaveAsOptions_AvoidRebuildOnSave;
                bool ok = assemblyDoc.Save3(opts, ref errors, ref warnings);
                Console.WriteLine(
                    $"[方管BOM] Save3(SaveReferenced): title={assemblyDoc.GetTitle()}, ok={ok}, errors={errors}, warnings={warnings}");

                // 若仍报「需要保存引用」，再显式带 SaveReferenced 重试一次（兼容部分版本先 Silent 失败的情况）
                if (!ok
                    || (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) != 0)
                {
                    errors = 0;
                    warnings = 0;
                    opts = (int)swSaveAsOptions_e.swSaveAsOptions_Silent
                        | (int)swSaveAsOptions_e.swSaveAsOptions_SaveReferenced;
                    ok = assemblyDoc.Save3(opts, ref errors, ref warnings);
                    Console.WriteLine(
                        $"[方管BOM] Save3(SaveReferenced重试): title={assemblyDoc.GetTitle()}, ok={ok}, errors={errors}, warnings={warnings}");
                }

                return ok && (errors & (int)swFileSaveError_e.swFileSaveRequiresSavingReferences) == 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[方管BOM] Save3(SaveReferenced) 异常: {assemblyDoc.GetTitle()}: {ex.Message}");
                return false;
            }
        }

        /// <summary>组件直接所属装配体文档（RenameDocument / SaveReferenced 的目标）。</summary>
        private static ModelDoc2? TryGetOwningAssemblyDoc(Component2? component, ModelDoc2? rootAssembly)
        {
            if (component == null)
            {
                return rootAssembly;
            }

            try
            {
                Component2? parent = component.GetParent();
                if (parent == null)
                {
                    return rootAssembly;
                }

                ModelDoc2? parentDoc = parent.GetModelDoc2() as ModelDoc2;
                return parentDoc ?? rootAssembly;
            }
            catch
            {
                return rootAssembly;
            }
        }

        /// <summary>
        /// 方管改名后：对所属装配体 SaveReferenced 落盘新文件名（仅 Silent 不够），校验磁盘路径后再 SaveBMP。
        /// </summary>
        private static void TrySaveAndRegenerateThumbnailAfterTubeRename(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            ModelDoc2 partDoc,
            Component2 component,
            string assemblyFullPath,
            string displayPartName,
            ref string partPath,
            out bool savedOk,
            out bool thumbOk)
        {
            savedOk = false;
            thumbOk = false;
            if (swApp == null || partDoc == null)
            {
                return;
            }

            bool? previousCommandInProgress = null;
            try
            {
                try
                {
                    previousCommandInProgress = swApp.CommandInProgress;
                    swApp.CommandInProgress = false;
                }
                catch
                {
                    previousCommandInProgress = null;
                }

                string oldPath = partPath ?? partDoc.GetPathName() ?? string.Empty;
                string expectedStem = !string.IsNullOrWhiteSpace(displayPartName)
                    ? displayPartName.Trim()
                    : Path.GetFileNameWithoutExtension(oldPath);

                ModelDoc2? owningAsm = TryGetOwningAssemblyDoc(component, assemblyModel);
                if (owningAsm != null)
                {
                    try
                    {
                        string ownTitle = owningAsm.GetTitle() ?? "";
                        if (!string.IsNullOrWhiteSpace(ownTitle))
                        {
                            int actErr = 0;
                            swApp.ActivateDoc3(
                                ownTitle,
                                true,
                                (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                                ref actErr);
                        }
                    }
                    catch (Exception actEx)
                    {
                        Console.WriteLine($"[方管BOM] 激活所属装配体失败: {actEx.Message}");
                    }

                    TrySaveAssemblyWithRenamedReferences(owningAsm, out _, out _);
                }

                // 根装配体若不同，再存一次以更新上层引用
                if (assemblyModel != null
                    && owningAsm != null
                    && !ReferenceEquals(assemblyModel, owningAsm))
                {
                    TrySaveAssemblyWithRenamedReferences(assemblyModel, out _, out _);
                }
                else if (assemblyModel != null && owningAsm == null)
                {
                    TrySaveAssemblyWithRenamedReferences(assemblyModel, out _, out _);
                }

                string refreshedPath = partDoc.GetPathName() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(refreshedPath))
                {
                    partPath = refreshedPath;
                }

                string stemOnDisk = Path.GetFileNameWithoutExtension(partPath ?? string.Empty);
                bool pathExists = !string.IsNullOrWhiteSpace(partPath) && File.Exists(partPath);
                bool nameMatched = !string.IsNullOrWhiteSpace(expectedStem)
                    && !string.IsNullOrWhiteSpace(stemOnDisk)
                    && (string.Equals(stemOnDisk, expectedStem, StringComparison.OrdinalIgnoreCase)
                        || stemOnDisk.StartsWith(expectedStem + "-", StringComparison.OrdinalIgnoreCase));

                // 旧路径仍在、新路径不存在 → 落盘失败
                if (!pathExists || !nameMatched)
                {
                    Console.WriteLine(
                        $"[方管BOM] 改名未落盘: 期望名={expectedStem}, 当前路径={partPath}, exists={pathExists}, old={oldPath}");
                    savedOk = false;
                    return;
                }

                // 旧文件名若仍残留在磁盘且不同于新路径，仅记录（SW SaveReferenced 通常已改名）
                if (!string.IsNullOrWhiteSpace(oldPath)
                    && !string.Equals(oldPath, partPath, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(oldPath))
                {
                    Console.WriteLine($"[方管BOM] 注意：旧文件仍存在: {oldPath}");
                }

                savedOk = true;
                Console.WriteLine($"[方管BOM] 改名已落盘: {oldPath} -> {partPath}");

                string refConfig = component?.ReferencedConfiguration?.Trim() ?? string.Empty;
                string partNameForThumb = expectedStem;

                // 用已打开的零件文档直接 SaveBMP（避免仅按路径查找失败）
                if (!TryGenerateThumbnailViaSaveBmpFromOpenDoc(
                        swApp,
                        partDoc,
                        partPath,
                        partNameForThumb,
                        refConfig,
                        assemblyFullPath,
                        out string thumbMsg))
                {
                    Console.WriteLine($"[方管BOM] SaveBMP 缩略图失败: {partNameForThumb}: {thumbMsg}");
                    return;
                }

                thumbOk = true;
                Console.WriteLine($"[方管BOM] 改名后已保存并 SaveBMP: {partNameForThumb} <- {partPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[方管BOM] 改名后保存/缩略图异常: {ex.Message}");
            }
            finally
            {
                if (previousCommandInProgress.HasValue)
                {
                    try
                    {
                        swApp.CommandInProgress = previousCommandInProgress.Value;
                    }
                    catch
                    {
                        // ignore
                    }
                }

                // 回到根装配体，继续 BOM 主循环
                try
                {
                    string rootTitle = assemblyModel?.GetTitle() ?? "";
                    if (!string.IsNullOrWhiteSpace(rootTitle))
                    {
                        int re = 0;
                        swApp.ActivateDoc3(
                            rootTitle,
                            true,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref re);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        /// <summary>对已打开零件：Visible + 等轴测 + SaveBMP，入库并写出装配体 data PNG。</summary>
        private static bool TryGenerateThumbnailViaSaveBmpFromOpenDoc(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string partPath,
            string partName,
            string referencedConfiguration,
            string? assemblyFullPath,
            out string message)
        {
            message = string.Empty;
            if (swApp == null || partDoc == null)
            {
                message = "文档无效";
                return false;
            }

            string tempPng = Path.Combine(
                Path.GetTempPath(),
                "sw_tube_rename_thumb_" + Guid.NewGuid().ToString("N") + ".png");
            string restoreTitle = string.Empty;
            try
            {
                try
                {
                    restoreTitle = (swApp.ActiveDoc as ModelDoc2)?.GetTitle() ?? string.Empty;
                }
                catch
                {
                    restoreTitle = string.Empty;
                }

                try
                {
                    partDoc.Visible = true;
                }
                catch
                {
                    // ignore
                }

                try
                {
                    string title = partDoc.GetTitle() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        int actErr = 0;
                        swApp.ActivateDoc3(
                            title,
                            false,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref actErr);
                    }
                }
                catch (Exception ex)
                {
                    message = $"激活零件失败: {ex.Message}";
                    return false;
                }

                PumpStaMessagesIfHosted();

                if (!string.IsNullOrWhiteSpace(referencedConfiguration))
                {
                    try
                    {
                        partDoc.ShowConfiguration2(referencedConfiguration);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"ShowConfiguration2({referencedConfiguration}): {ex.Message}");
                    }
                }

                var info = new BomPartExportInfo
                {
                    PartName = partName,
                    PartPath = partPath,
                    ReferencedConfiguration = referencedConfiguration ?? string.Empty,
                };

                if (!TryExportBomThumbnailViaSaveBmp(
                        swApp,
                        info,
                        partPath,
                        tempPng,
                        leaveAlreadyOpenDocumentVisible: true))
                {
                    // 路径查找失败时，对当前已激活文档再直接 SaveBMP 一次
                    if (!TrySaveBmpActiveDocToPng(partDoc, tempPng))
                    {
                        message = $"SaveBMP 截图失败: {partName}";
                        return false;
                    }
                }

                if (!File.Exists(tempPng) || new FileInfo(tempPng).Length <= 0)
                {
                    message = $"未生成有效 PNG: {partName}";
                    return false;
                }

                byte[] png = File.ReadAllBytes(tempPng);
                long? fileSize = null;
                try { fileSize = new FileInfo(partPath).Length; } catch { /* ignore */ }
                PartThumbnailStore.Shared.UpsertThumbnail(partName, partPath, png, "SaveBMP", fileSize);

                if (!string.IsNullOrWhiteSpace(assemblyFullPath))
                {
                    try
                    {
                        string thumbDir = BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(assemblyFullPath);
                        string pngBase = SanitizeThumbnailBaseFileName(partName, partPath);
                        string pngPath = Path.Combine(thumbDir, pngBase + ".png");
                        Directory.CreateDirectory(thumbDir);
                        File.Copy(tempPng, pngPath, overwrite: true);
                    }
                    catch (Exception thumbDirEx)
                    {
                        Console.WriteLine($"[方管BOM] 写出 data 缩略图失败: {thumbDirEx.Message}");
                    }
                }

                message = $"已生成缩略图: {partName}（{png.Length} bytes）";
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPng))
                    {
                        File.Delete(tempPng);
                    }
                }
                catch
                {
                    // ignore
                }

                if (!string.IsNullOrWhiteSpace(restoreTitle))
                {
                    try
                    {
                        int re = 0;
                        swApp.ActivateDoc3(
                            restoreTitle,
                            true,
                            (int)swRebuildOnActivation_e.swDontRebuildActiveDoc,
                            ref re);
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }
        }

        /// <summary>当前已激活文档：等轴测 + Zoomtofit + SaveBMP → PNG。</summary>
        private static bool TrySaveBmpActiveDocToPng(ModelDoc2 workDoc, string pngOutPath)
        {
            if (workDoc == null || string.IsNullOrWhiteSpace(pngOutPath))
            {
                return false;
            }

            string tempBmp = Path.Combine(
                Path.GetTempPath(),
                "sw_tube_savebmp_" + Guid.NewGuid().ToString("N") + ".bmp");
            try
            {
                TryApplyBomThumbnailIsometricView(workDoc);
                try { workDoc.ViewZoomtofit2(); } catch { /* ignore */ }
                PumpStaMessagesIfHosted();

                bool saveBmpOk = workDoc.SaveBMP(tempBmp, 0, 0);
                if (!saveBmpOk || !File.Exists(tempBmp))
                {
                    // 部分环境 0x0 失败，再试固定像素
                    saveBmpOk = workDoc.SaveBMP(tempBmp, 1024, 1024);
                }

                if (!saveBmpOk || !File.Exists(tempBmp))
                {
                    return false;
                }

                return TrySaveBmpToPngArgb(tempBmp, pngOutPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"TrySaveBmpActiveDocToPng: {ex.Message}");
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempBmp))
                    {
                        File.Delete(tempBmp);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        /// <summary>设计树材质名/自定义属性是否应视为不锈钢（AISI 仅识别已知不锈钢牌号，10xx 等碳钢不算）。</summary>
        public static bool IsStainlessMaterial(string materialText)
        {
            if (string.IsNullOrWhiteSpace(materialText))
            {
                return false;
            }

            string normalized = materialText.Trim().ToLowerInvariant();
            if (Regex.IsMatch(normalized, @"(^|[^0-9])430([^0-9]|$)"))
            {
                return true;
            }

            if (normalized.Contains("不锈钢")
                || normalized.Contains("sus")
                || normalized.Contains("stainless"))
            {
                return true;
            }

            if (normalized.Contains("aisi"))
            {
                return IsKnownAisiStainlessGrade(normalized);
            }

            return false;
        }

        /// <summary>AISI 10xx（如 1045）为碳钢；3xx/201/202/430 等为不锈钢；未识别牌号默认非不锈钢。</summary>
        private static bool IsKnownAisiStainlessGrade(string normalized)
        {
            if (Regex.IsMatch(normalized, @"aisi\s*10\d{2}"))
            {
                return false;
            }

            if (Regex.IsMatch(normalized, @"aisi\s*20[12]"))
            {
                return true;
            }

            if (Regex.IsMatch(normalized, @"aisi\s*3\d{2}"))
            {
                return true;
            }

            if (Regex.IsMatch(normalized, @"aisi\s*43[01]") || Regex.IsMatch(normalized, @"aisi\s*440"))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 从钣金特征（SheetMetalFeatureData）收集实时板厚（mm）。
        /// newdrw 弹窗改板厚后切割清单可能仍为旧值，材料属性应以此为准。
        /// </summary>
        private static List<double> CollectSheetMetalFeatureThicknessesMm(PartDoc part)
        {
            var result = new List<double>();
            if (part == null)
            {
                return result;
            }

            try
            {
                Feature? feat = (Feature?)part.FirstFeature();
                while (feat != null)
                {
                    if (string.Equals(feat.GetTypeName2(), "SheetMetal", StringComparison.OrdinalIgnoreCase)
                        && feat.GetDefinition() is SheetMetalFeatureData smData
                        && smData.Thickness > 1e-12)
                    {
                        double mm = Math.Round(smData.Thickness * 1000.0, 2);
                        if (mm > 0.1)
                        {
                            result.Add(mm);
                        }
                    }

                    feat = (Feature?)feat.GetNextFeature();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CollectSheetMetalFeatureThicknessesMm: {ex.Message}");
            }

            return result
                .Distinct()
                .OrderBy(t => t)
                .ToList();
        }

        /// <summary>
        /// 按指定板厚强制写回零件「材料」自定义属性（SPPC/SUS + 厚度）。
        /// 供 newdrw 改板厚后覆盖切割清单滞后写入的旧值。
        /// </summary>
        public static bool TryForceWriteSheetMetalMaterialCustomProperty(
            ModelDoc2 partDoc,
            IEnumerable<double> thicknessesMm)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            int writes = 0;
            TryWriteSheetMetalMaterialCustomProperty(
                partDoc,
                (PartDoc)partDoc,
                null,
                thicknessesMm,
                Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? string.Empty),
                ref writes);
            return writes > 0;
        }

        /// <summary>
        /// 按钣金特征实时板厚写回「材料」。newdrw 在 ComputeBomStylePartCategory 之后再调一次，防止被切割清单旧厚度覆盖。
        /// </summary>
        public static bool TryForceWriteSheetMetalMaterialFromLiveFeatures(
            ModelDoc2 partDoc,
            out string? materialWritten)
        {
            materialWritten = null;
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            List<double> live = CollectSheetMetalFeatureThicknessesMm((PartDoc)partDoc);
            if (live.Count == 0)
            {
                return false;
            }

            if (!TryForceWriteSheetMetalMaterialCustomProperty(partDoc, live))
            {
                return false;
            }

            materialWritten = PartCustomProperties.ReadMaterialCustomProperty(partDoc);
            return !string.IsNullOrWhiteSpace(materialWritten);
        }

        private static void TryWriteSheetMetalMaterialCustomProperty(
            ModelDoc2 partDoc,
            PartDoc part,
            Component2? targetComponent,
            IEnumerable<double> thicknessesMm,
            string partLogName,
            ref int materialWrites)
        {
            var distinctThicknesses = thicknessesMm
                .Where(t => t > 0.1)
                .Select(t => Math.Round(t, 2))
                .Distinct()
                .OrderBy(t => t)
                .ToList();
            if (distinctThicknesses.Count == 0)
            {
                return;
            }

            string prefix = ResolveSheetMetalMaterialPrefix(part, targetComponent);
            string material = string.Join(
                "+",
                distinctThicknesses.Select(t => prefix + FormatDimension(t)));

            // 文档级与 Default 配置都清掉，避免读属性时回落到旧的「SPPC 2」
            try { partDoc.DeleteCustomInfo2("", "材料"); } catch { /* ignore */ }
            try { partDoc.DeleteCustomInfo2("Default", "材料"); } catch { /* ignore */ }

            bool materialResult = partDoc.AddCustomInfo2("材料", (int)swCustomInfoType_e.swCustomInfoText, material);
            if (materialResult)
            {
                materialWrites++;
                Debug.WriteLine($"已写材料属性 '{partLogName}': {material}");
            }
            else if (!PartCustomProperties.TryWriteCustomInfoText(
                         partDoc,
                         PartCustomProperties.MaterialPropertyName,
                         material,
                         out _))
            {
                Debug.WriteLine($"写材料属性失败 '{partLogName}': {material}");
            }
            else
            {
                materialWrites++;
                Debug.WriteLine($"已写材料属性(回退) '{partLogName}': {material}");
            }
        }

        private static string ResolveSheetMetalMaterialPrefix(PartDoc part, Component2? targetComponent)
        {
            string materialConfig = targetComponent?.ReferencedConfiguration?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(materialConfig))
            {
                materialConfig = "Default";
            }

            string materialName = part.GetMaterialPropertyName2(materialConfig, out string materialDataName) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(materialName)
                && !string.Equals(materialConfig, "Default", StringComparison.OrdinalIgnoreCase))
            {
                materialName = part.GetMaterialPropertyName2("Default", out materialDataName) ?? string.Empty;
            }

            // 材质名优先；材质数据名（自定义库名可能含 SUS）仅在材质名为空时兜底，避免误判不锈钢。
            string materialText = string.IsNullOrWhiteSpace(materialName) ? materialDataName : materialName;

            if (Is430Material(materialText))
            {
                return "430不锈钢 ";
            }

            if (Is304Material(materialText))
            {
                return "304不锈钢 ";
            }

            if (IsStainlessMaterial(materialText))
            {
                return "SUS201 ";
            }

            return "SPPC ";
        }

        private static bool Is430Material(string materialText)
        {
            return !string.IsNullOrWhiteSpace(materialText)
                && Regex.IsMatch(materialText.Trim(), @"(^|[^0-9])430([^0-9]|$)", RegexOptions.IgnoreCase);
        }

        private static bool Is304Material(string materialText)
        {
            return !string.IsNullOrWhiteSpace(materialText)
                && Regex.IsMatch(materialText.Trim(), @"(^|[^0-9])304([^0-9]|$)", RegexOptions.IgnoreCase);
        }

        static private bool IsMachiningPart(ModelDoc2 partDoc, bool allowTopologyVectorLookup = true)
        {
            if (partDoc == null)
            {
                return false;
            }

            if (allowTopologyVectorLookup && IsMachiningPartByUserPartCategoryLabel(partDoc))
            {
                return true;
            }

            string title = partDoc.GetTitle() ?? string.Empty;
            if (title.Length > 0 && title.Contains("机加"))
            {
                return true;
            }

            if (IsMachiningByDefaultPlateThickness(get_thickness.run(partDoc)))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 拓扑向量库中该零件的「零件类别」含机加时视为机加件。按文档名向量匹配，不再调用拓扑库。
        /// </summary>
        static private bool IsMachiningPartByUserPartCategoryLabel(ModelDoc2 partDoc)
        {
            try
            {
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return false;
                }

                string partPath = partDoc.GetPathName() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    return false;
                }

                TopologyPartVectorStore.Initialize();
                if (TopologyPartVectorStore.TryFindBestMatch(partPath, out var info, threshold: 0.8)
                    && string.Equals(info.DocType, "part", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = !string.IsNullOrWhiteSpace(info.LabelValue) ? info.LabelValue : info.LabelCategory;
                    return raw.Trim().IndexOf("机加", StringComparison.Ordinal) >= 0;
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取机加件类别标注失败: {ex.Message}");
                return false;
            }
        }

        static private bool IsTubePart(
            ModelDoc2 partDoc,
            string? stageKey = null,
            bool allowTopologyVectorLookup = true)
        {
            if (partDoc == null)
            {
                return false;
            }

            // 1) 名称含「方管」：最快路径，与 STEP 路径、出图判定中的文件名回退一致
            string title = partDoc.GetTitle() ?? string.Empty;
            if (title.Length > 0 && title.Contains("方管"))
            {
                return true;
            }

            // 2) WL 与库中已标方管/管件的 body 强匹配（禁用：FaceGraphBuilder.BuildGraphs 构建拓扑图太慢）
            // if (IsTubePartByTopology(partDoc, stageKey))
            // {
            //     return true;
            // }

            // 3) 与「查询标注」一致：零件在库中有「零件类别」用户标注（如 方管）时，仍按管件处理
            if (allowTopologyVectorLookup && IsTubePartByUserPartCategoryLabel(partDoc))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// 拓扑向量库中该零件的「零件类别」含方管/管件时视为管件。按文档名向量匹配，不再调用拓扑库。
        /// </summary>
        static private bool IsTubePartByUserPartCategoryLabel(ModelDoc2 partDoc)
        {
            try
            {
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return false;
                }

                string partPath = partDoc.GetPathName() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    return false;
                }

                TopologyPartVectorStore.Initialize();
                if (TopologyPartVectorStore.TryFindBestMatch(partPath, out var info, threshold: 0.8)
                    && string.Equals(info.DocType, "part", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = !string.IsNullOrWhiteSpace(info.LabelValue) ? info.LabelValue : info.LabelCategory;
                    string c = raw.Trim();
                    return c.IndexOf("方管", StringComparison.Ordinal) >= 0
                           || c.IndexOf("管件", StringComparison.Ordinal) >= 0;
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取管件类别标注失败: {ex.Message}");
                return false;
            }
        }

        static private bool IsTubePartByTopology(ModelDoc2 partDoc, string? stageKey = null)
        {
            if (!UseTopologyForBom)
            {
                return false;
            }

            try
            {
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    return false;
                }

                string cacheKey = BuildTopologyCacheKey(partDoc);
                if (!string.IsNullOrWhiteSpace(cacheKey))
                {
                    lock (_topologyResultCacheLock)
                    {
                        if (_tubeTopologyMatchCache.TryGetValue(cacheKey, out bool cachedResult))
                        {
                            if (!string.IsNullOrWhiteSpace(stageKey))
                            {
                                RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "IsTubePartByTopology", "缓存命中", 0);
                            }
                            return cachedResult;
                        }
                    }
                }

                TopologyDatabase? db = TopologyLabeler.GetDatabase();
                if (db == null)
                {
                    return false;
                }

                Stopwatch swBuild = Stopwatch.StartNew();
                List<BodyGraph> graphs;
                lock (_topologyMatchLock)
                {
                    graphs = FaceGraphBuilder.BuildGraphs(partDoc);
                }
                swBuild.Stop();
                if (!string.IsNullOrWhiteSpace(stageKey))
                {
                    RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "FaceGraphBuilder.BuildGraphs", $"graphs={graphs?.Count ?? 0}", swBuild.ElapsedMilliseconds);
                }

                if (graphs == null || graphs.Count == 0)
                {
                    return false;
                }

                const double exactMatchThreshold = 0.999999;
                bool matched = false;
                string partTitle = partDoc.GetTitle() ?? "";
                foreach (var graph in graphs)
                {
                    RefreshPlanProgressStore.SetCurrentPart(partTitle, graph.FullBodyName);

                    Stopwatch swWl = Stopwatch.StartNew();
                    List<Dictionary<string, int>> wlFreq;
                    lock (_topologyMatchLock)
                    {
                        wlFreq = WLGraphKernel.PerformWLIterations(graph, iterations: 1);
                    }
                    swWl.Stop();
                    if (!string.IsNullOrWhiteSpace(stageKey))
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "WLGraphKernel.PerformWLIterations", graph.FullBodyName, swWl.ElapsedMilliseconds);
                    }

                    if (wlFreq == null || wlFreq.Count == 0)
                    {
                        continue;
                    }

                    var querySw = Stopwatch.StartNew();
                    var matches = db.FindBodiesByWLTags(
                        wlFreq,
                        topK: 5,
                        minSimilarity: exactMatchThreshold,
                        labelValueKeyword: "方管");
                    querySw.Stop();
                    if (!string.IsNullOrWhiteSpace(stageKey))
                    {
                        RefreshPlanProgressStore.AppendDynamicStageDetail(stageKey, "FindBodiesByWLTags", graph.FullBodyName, querySw.ElapsedMilliseconds);
                    }
                    foreach (var match in matches)
                    {
                        if (match.Similarity < exactMatchThreshold)
                        {
                            continue;
                        }

                        string labelValue = match.LabelValue?.Trim() ?? string.Empty;
                        if (labelValue.Contains("方管") || labelValue.Contains("管件"))
                        {
                            Console.WriteLine($"拓扑识别管件命中: part={partDoc.GetTitle()}, body={graph.FullBodyName}, label={labelValue}, sim={match.Similarity:F6}");
                            matched = true;
                            break;
                        }
                    }

                    if (matched)
                    {
                        break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(cacheKey))
                {
                    lock (_topologyResultCacheLock)
                    {
                        _tubeTopologyMatchCache[cacheKey] = matched;
                    }
                }

                return matched;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"拓扑识别管件失败: {ex.Message}");
            }

            return false;
        }

        static private string BuildTopologyCacheKey(ModelDoc2 partDoc)
        {
            string path = partDoc.GetPathName();
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (File.Exists(path))
                {
                    DateTime lastWrite = File.GetLastWriteTimeUtc(path);
                    return $"{path}|{lastWrite.Ticks}";
                }
                return $"{path}|nosave";
            }

            string title = partDoc.GetTitle() ?? string.Empty;
            return string.IsNullOrWhiteSpace(title) ? string.Empty : $"title:{title}";
        }

        private static string NormalizeBomColumnTitleForMatch(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            bool inTag = false;
            var sb = new System.Text.StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (ch == '<')
                {
                    inTag = true;
                }
                else if (ch == '>')
                {
                    inTag = false;
                }
                else if (!inTag)
                {
                    sb.Append(ch);
                }
            }

            string s = sb.ToString();
            s = s.Replace('\u00A0', ' ').Replace('\u3000', ' ');
            while (s.Contains("  "))
            {
                s = s.Replace("  ", " ");
            }

            return s.Trim();
        }

        /// <summary>仅匹配「说明」列标题（英文 DESCRIPTION），不误认「名称」「零件号」等。</summary>
        private static bool IsDescriptionColumnTitleNormalized(string normalizedTitle)
        {
            if (string.IsNullOrEmpty(normalizedTitle))
            {
                return false;
            }

            string t = normalizedTitle.Trim();
            if (string.Equals(t, "名称", StringComparison.Ordinal))
            {
                return false;
            }

            return string.Equals(t, "说明", StringComparison.Ordinal)
                || string.Equals(t, "DESCRIPTION", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>装配体 BOM 模板自带的「项目号 / ITEM NO」列（非零件号）。</summary>
        private static bool IsItemNumberColumnTitleNormalized(string normalizedTitle)
        {
            if (string.IsNullOrEmpty(normalizedTitle))
            {
                return false;
            }

            string t = normalizedTitle.Trim();
            return string.Equals(t, "项目号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NO.", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NO", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "ITEM NUMBER", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>查找标题为「项目号」等序号列（0 起始）；找不到返回 -1。</summary>
        private static int FindItemNumberColumnIndex0Based(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (IsItemNumberColumnTitleNormalized(n))
                    {
                        return c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>按列标题删除「项目号」列；每次插入 BOM 都会从模板带出该列，故需在导出流程中显式删除。</summary>
        public static bool TryDeleteBomItemNumberColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            int idx = FindItemNumberColumnIndex0Based(swTableAnnotation);
            if (idx < 0)
            {
                Console.WriteLine("提示：未找到标题为「项目号」的列，跳过删列。");
                return false;
            }

            string title = swTableAnnotation.GetColumnTitle2(idx, false) ?? "";
            LogBomTableAllColumns(swTableAnnotation, "删「项目号」列前");
            bool ok = swTableAnnotation.DeleteColumn2(idx, false);
            // 不 EditRebuild3：避免重建后模板「数量」列再次出现。
            PumpStaMessagesIfHosted();
            Console.WriteLine($"删「项目号」列: index={idx}, title={title}, result={ok}");
            LogBomTableAllColumns(swTableAnnotation, "删「项目号」列后");
            return ok;
        }

        /// <summary>调试：打印 BOM 列（删列时对照）。默认只列「有标题 / Hidden / 宽度≠0 / 读取出错」的索引；末尾一行汇总「索引→规范化标题」。</summary>
        private static void LogBomTableAllColumns(TableAnnotation table, string phaseNote)
        {
            Console.WriteLine($"--- BOM 列 [{phaseNote}]（扫描 0..{BomTableMaxColumnScan - 1}，空占位槽不逐行打印）---");
            var summaryPairs = new List<string>();
            int placeholderSlots = 0;

            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false) ?? "";
                    bool hidden = false;
                    try
                    {
                        hidden = table.ColumnHidden[c];
                    }
                    catch
                    {
                    }

                    double w = 0;
                    bool gotW = false;
                    try
                    {
                        w = table.GetColumnWidth(c);
                        gotW = true;
                    }
                    catch
                    {
                    }

                    bool hasTitle = !string.IsNullOrWhiteSpace(raw);
                    bool wideEnough = gotW && Math.Abs(w) > 1e-15;
                    bool interesting = hasTitle || hidden || wideEnough;

                    if (hasTitle)
                    {
                        string n = NormalizeBomColumnTitleForMatch(raw);
                        summaryPairs.Add($"{c}→{(string.IsNullOrEmpty(n) ? "?" : n)}");
                    }

                    if (!interesting)
                    {
                        placeholderSlots++;
                        continue;
                    }

                    string norm = hasTitle ? NormalizeBomColumnTitleForMatch(raw) : "";
                    string titleDisp = hasTitle ? raw.Replace("\r", " ").Replace("\n", " ") : "(无标题)";
                    string normDisp = string.IsNullOrEmpty(norm) ? "-" : norm;
                    string widthStr = gotW ? w.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
                    Console.WriteLine($"  [{c,2}] title={titleDisp} norm=<{normDisp}> Hidden={hidden} Width={widthStr}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [{c,2}] 读取失败: {ex.Message}");
                }
            }

            if (summaryPairs.Count > 0)
            {
                Console.WriteLine($"  索引→norm标题: {string.Join(", ", summaryPairs)}");
            }

            if (placeholderSlots > 0)
            {
                Console.WriteLine($"  （省略 {placeholderSlots} 个占位索引：无标题且宽度为 0）");
            }

            Console.WriteLine("--- BOM 列 结束 ---");
        }

        /// <summary>历史 API：曾尝试删除/抑制模板「数量」列；当前流程保留该列并直接写入件数，此方法恒为 no-op。</summary>
        public static bool TryDeleteBomSwDefaultQuantityColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            return false;
        }

        /// <summary>查找标题为「说明」的列（0 起始）；找不到返回 -1。</summary>
        private static int FindDescriptionColumnIndex0Based(TableAnnotation table)
        {
            for (int c = 0; c < BomTableMaxColumnScan; c++)
            {
                try
                {
                    string raw = table.GetColumnTitle2(c, false);
                    if (string.IsNullOrEmpty(raw))
                    {
                        continue;
                    }

                    string n = NormalizeBomColumnTitleForMatch(raw);
                    if (IsDescriptionColumnTitleNormalized(n))
                    {
                        return c;
                    }
                }
                catch
                {
                    continue;
                }
            }

            return -1;
        }

        /// <summary>按列标题删除「说明」列；不误删「名称」。无「说明」列则跳过。</summary>
        public static bool TryDeleteBomDescriptionColumn(TableAnnotation swTableAnnotation, ModelDoc2 swModel)
        {
            int idx = FindDescriptionColumnIndex0Based(swTableAnnotation);
            if (idx < 0)
            {
                Console.WriteLine("提示：未找到标题为「说明」的列，跳过删列（保留名称等列）。");
                return false;
            }

            string title = swTableAnnotation.GetColumnTitle2(idx, false) ?? "";
            LogBomTableAllColumns(swTableAnnotation, "删「说明」列前");
            bool ok = swTableAnnotation.DeleteColumn2(idx, false);
            // 不 EditRebuild3：整模重建会把标准 BOM 模板「数量」列再次对齐出来。
            PumpStaMessagesIfHosted();
            Console.WriteLine($"删「说明」列: index={idx}, title={title}, result={ok}");
            LogBomTableAllColumns(swTableAnnotation, "删「说明」列后");
            return ok;
        }

        static bool IsLikelyBomHeaderTitleCell(string partColumnText)
        {
            if (string.IsNullOrWhiteSpace(partColumnText))
            {
                return false;
            }

            string t = NormalizeBomColumnTitleForMatch(partColumnText).Trim();
            return string.Equals(t, "零件号", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "PART NUMBER", StringComparison.OrdinalIgnoreCase)
                || string.Equals(t, "零件名称", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>从 BOM 表提取任务窗格用零件行（不触发任务窗格 UI）。</summary>
        static private List<TaskPaneBomPartRow> ExtractTaskPaneRowsFromBomTable(TableAnnotation swTableAnnotation)
        {
            var rows = new List<TaskPaneBomPartRow>();
            try
            {
                BomColumnIndices cols = ResolveBomColumnIndicesFromTitles(swTableAnnotation);
                int rowCount = swTableAnnotation.RowCount;
                for (int i = 1; i < rowCount; i++)
                {
                    string partName = swTableAnnotation.get_Text(i, cols.PartName)?.Trim() ?? "";
                    if (IsLikelyBomHeaderTitleCell(partName))
                    {
                        continue;
                    }

                    string quantity = swTableAnnotation.get_Text(i, cols.Qty)?.Trim() ?? "";
                    if (string.IsNullOrEmpty(quantity) && cols.QtyFallbackRead >= 0)
                    {
                        quantity = swTableAnnotation.get_Text(i, cols.QtyFallbackRead)?.Trim() ?? "";
                    }
                    string dimension = string.Empty;
                    if (cols.HasUnfoldedDimensionColumn && cols.UnfoldedDimension >= 0)
                    {
                        dimension = swTableAnnotation.get_Text(i, cols.UnfoldedDimension)?.Trim() ?? "";
                    }

                    if (string.IsNullOrEmpty(dimension) && cols.HasDimensionColumn)
                    {
                        dimension = swTableAnnotation.get_Text(i, cols.Dimension)?.Trim() ?? "";
                    }
                    string partType = NormalizePartDrawingDisplayType(
                        swTableAnnotation.get_Text(i, cols.Category)?.Trim() ?? "");
                    string isDrawn = "未出图";
                    if (_bomPartDrawnDuringBuild != null
                        && _bomPartDrawnDuringBuild.TryGetValue(partName, out string? drawnFromBuild))
                    {
                        isDrawn = drawnFromBuild;
                    }
                    else if (cols.HasDrawnColumn && cols.Drawn >= 0)
                    {
                        isDrawn = swTableAnnotation.get_Text(i, cols.Drawn)?.Trim() ?? "未出图";
                    }

                    if (!string.IsNullOrEmpty(partName))
                    {
                        rows.Add(new TaskPaneBomPartRow
                        {
                            PartName = partName,
                            PartType = partType,
                            Dimension = dimension,
                            IsDrawn = isDrawn,
                            Quantity = quantity
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ExtractTaskPaneRowsFromBomTable: {ex.Message}");
            }

            return rows;
        }

        private static void AttachPartPathsToTaskPaneRows(
            List<TaskPaneBomPartRow>? rows,
            Dictionary<string, BomPartExportInfo> bomPartsForExport)
        {
            if (rows == null || rows.Count == 0 || bomPartsForExport == null || bomPartsForExport.Count == 0)
            {
                return;
            }

            foreach (TaskPaneBomPartRow row in rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.PartName))
                {
                    continue;
                }

                string? fallbackPath = null;
                foreach (BomPartExportInfo info in bomPartsForExport.Values)
                {
                    if (info == null || string.IsNullOrWhiteSpace(info.PartPath))
                    {
                        continue;
                    }

                    bool nameMatch = string.Equals(info.PartName, row.PartName, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrWhiteSpace(info.ReferencedConfiguration)
                            && string.Equals(info.ReferencedConfiguration, row.PartName, StringComparison.OrdinalIgnoreCase));
                    if (!nameMatch)
                    {
                        continue;
                    }

                    string path = info.PartPath.Trim();
                    if (path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                    {
                        row.PartPath = path;
                        if (!string.IsNullOrWhiteSpace(info.PartName))
                        {
                            row.PartName = info.PartName;
                        }

                        fallbackPath = null;
                        break;
                    }

                    fallbackPath ??= path;
                }

                if (string.IsNullOrWhiteSpace(row.PartPath) && !string.IsNullOrWhiteSpace(fallbackPath))
                {
                    row.PartPath = fallbackPath;
                }
            }
        }

        /// <summary>
        /// 仅为任务窗格 / 刷新模型采集「零件」式 BOM 行：不写 Excel；会同步 <see cref="GetLastBomParts"/>（含数量）供管件 STEP 等复用。
        /// </summary>
        public static async Task<List<TaskPaneBomPartRow>?> CollectPartRowsForTaskPaneAsync(
            SldWorks swApp,
            ModelDoc2 swModel,
            Action? shouldCancel = null,
            Action<List<TaskPaneBomPartRow>>? onRawBomRows = null)
        {
            _lastTaskPaneCollection = null;
            int code = await run(
                swApp,
                swModel,
                "零件",
                false,
                taskPaneCollectionMode: true,
                writePartCustomPropertiesInTaskPaneMode: false,
                shouldCancel: shouldCancel,
                onRawBomRows: onRawBomRows);
            if (code != 0)
            {
                return null;
            }

            return _lastTaskPaneCollection ?? new List<TaskPaneBomPartRow>();
        }

        /// <summary>
        /// 零件 BOM（喷漆单位）粒度的一行：焊接/喷漆/外购/标注装配体整件一行（子件不展开），普通零件单独一行。
        /// </summary>
        public sealed class PaintUnitBomUnitRowInfo
        {
            public string PartName = "";
            public int Quantity;
            public string Dimension = "";
            public string CategoryGroup = "";
            public string PaintStatus = "";
            public string PaintColor = "";
            /// <summary>所属整机分组（空 = 未分段），与 bom_workflow.db 记录口径一致。</summary>
            public string SectionName = "";
            public int ChildCount;
            public string PartPath = "";
        }

        /// <summary>
        /// 按「喷漆单位零件BOM」（命令 1063）同源逻辑采集装配体明细行：
        /// 焊接/喷漆装配体整件一行、子件收进 Children，不导出 Excel、不弹窗、不写库。
        /// 供桥接 refresh_part_bom_unit_rows（自选下料页刷新）使用。
        /// </summary>
        public static bool TryCollectPaintUnitPartBomRowsForBridge(
            SldWorks swApp,
            ModelDoc2 swModel,
            out List<PaintUnitBomUnitRowInfo> rows,
            out string error)
        {
            rows = new List<PaintUnitBomUnitRowInfo>();
            error = "";
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                error = "当前文档不是装配体";
                return false;
            }

            string fullPath = swModel.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(fullPath))
            {
                error = "请先保存装配体文件。";
                return false;
            }

            var bomPartsForExport = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
            if (!TryCollectPartBomRowsFromBomTable(
                    swModel,
                    swApp,
                    fullPath,
                    bomPartsForExport,
                    out List<TopLevelBomExportRow> paintUnits,
                    out Dictionary<string, string> wholeMachineGroupToAssemblyPath))
            {
                error = "未找到可导出的零件 BOM 项（装配体下无有效零件；喷漆装配体不展开子件）。";
                return false;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            List<PaintUnitPartBomRow> partRows = BuildPaintUnitPartBomRows(
                (AssemblyDoc)swModel,
                swApp,
                fullPath,
                paintUnits,
                bomPartsForExport,
                paintedNameSet,
                expandSubAssemblyChildren: true);
            partRows.Sort((a, b) => BomWorkflowDatabase.CompareItemsByCategoryThenName(
                new BomWorkflowItemRecord { CategoryGroup = a.CategoryGroup, PartName = a.PartName, ProductionStatus = BomProductionStatus.DefaultStatus },
                new BomWorkflowItemRecord { CategoryGroup = b.CategoryGroup, PartName = b.PartName, ProductionStatus = BomProductionStatus.DefaultStatus }));
            if (partRows.Count == 0)
            {
                error = "喷漆单位未能解析为零件 BOM 行。";
                return false;
            }

            List<PaintUnitPartBomSection> sections = BuildPaintUnitPartBomSections(
                (AssemblyDoc)swModel,
                partRows,
                wholeMachineGroupToAssemblyPath,
                GetAssemblyDisplayName(swModel, fullPath),
                swApp);
            foreach (PaintUnitPartBomSection section in sections)
            {
                foreach (PaintUnitPartBomRow row in section.Rows)
                {
                    rows.Add(new PaintUnitBomUnitRowInfo
                    {
                        PartName = row.PartName,
                        Quantity = row.Quantity > 0 ? row.Quantity : 1,
                        Dimension = row.Dimension ?? "",
                        CategoryGroup = row.CategoryGroup ?? "",
                        PaintStatus = row.PaintStatus ?? "",
                        PaintColor = row.PaintColor ?? "",
                        SectionName = row.WholeMachineGroup?.Trim() ?? "",
                        ChildCount = row.HasExpandableChildren ? row.Children.Count : 0,
                        PartPath = row.PartPath ?? "",
                    });
                }
            }

            Console.WriteLine($"[零件BOM粒度采集] 共 {rows.Count} 行（分段 {sections.Count} 个）");
            return rows.Count > 0;
        }

        /// <summary>
        /// 「计算零件数量」单条来源行：一条 BOM 行（与刷新模型同源读数）+ 该零件在装配树中的实例明细。
        /// </summary>
        public sealed class PartQuantityCalcSourceRow
        {
            /// <summary>BOM 行零件号（与刷新模型「零件号」列一致）。</summary>
            public string PartName = "";
            /// <summary>零件文档完整路径（BOM 行解析不到时为空）。</summary>
            public string PartPath = "";
            /// <summary>BOM 类别（钣金件/管件/机加件/外购件/组合件/其他）。</summary>
            public string Category = "";
            /// <summary>BOM「规格尺寸」。</summary>
            public string Dimension = "";
            /// <summary>该 BOM 行「数量」列读数（与刷新模型完全同源；文本非正整数时记 0）。</summary>
            public int Quantity;
            /// <summary>该行数量文本原样（便于人工核对 BOM 表）。</summary>
            public string QuantityText = "";
            /// <summary>未压缩实例完整路径（父链/实例号，如 顶层装配-1/子装配-2/零件-3）；合计数量以此核对每处来源。</summary>
            public List<string> LiveInstancePaths = new List<string>();
            /// <summary>被压缩（含父级压缩）的实例完整路径；BOM「数量」列不含这些。</summary>
            public List<string> SuppressedInstancePaths = new List<string>();
        }

        /// <summary>「计算零件数量」结果：合计与刷新模型 BOM「数量」列同源。</summary>
        public sealed class PartQuantityCalcResult
        {
            public string AssemblyPath = "";
            /// <summary>用于匹配的关键字（请求原样去除首尾空白）。</summary>
            public string Keyword = "";
            /// <summary>true=按零件号精确同名匹配；false=未命中精确名、退回包含匹配。</summary>
            public bool ExactMatch;
            /// <summary>行来源：snapshot=刷新模型项目快照（快路径）；live=实时重建 BOM。</summary>
            public string RowSource = "";
            /// <summary>合计数量 = Σ 各来源行 Quantity（刷新模型 BOM「数量」列口径）。</summary>
            public int TotalQuantity;
            public List<PartQuantityCalcSourceRow> Sources = new List<PartQuantityCalcSourceRow>();
        }

        /// <summary>
        /// 计算零件数量：与「刷新模型」完全同源 —— 复用 <see cref="CollectPartRowsForTaskPaneAsync"/>
        /// （SolidWorks BOM 表「数量」列读数），按零件号过滤后合计，并逐行给出数量来源
        /// （BOM 行明细 + 装配树实例父链、压缩实例单列），用于核对「BOM 数量与实际件数不一致」（如 BOM 6 实际 4）。
        /// 须在 SolidWorks COM 主线程调用；供桥接 calculate_part_quantity 使用。
        /// </summary>
        public static bool TryCalculatePartQuantityLikeRefreshModel(
            SldWorks swApp,
            ModelDoc2 swModel,
            string partNameKeyword,
            out PartQuantityCalcResult result,
            out string error)
        {
            result = new PartQuantityCalcResult();
            error = "";
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                error = "当前文档不是装配体";
                return false;
            }

            string fullPath = swModel.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(fullPath))
            {
                error = "请先保存装配体文件。";
                return false;
            }

            string keyword = (partNameKeyword ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                error = "partName / keyword 不能为空";
                return false;
            }

            List<TaskPaneBomPartRow>? bomRows =
                CollectPartRowsForTaskPaneAsync(swApp, swModel).GetAwaiter().GetResult();
            if (bomRows == null)
            {
                error = "采集 BOM 失败（返回为空）";
                return false;
            }

            return TryBuildPartQuantityFromBomRows(swModel, fullPath, keyword, bomRows, out result, out error);
        }

        /// <summary>
        /// 由现成 BOM 行构建零件数量结果（行口径与刷新模型一致：零件号 + BOM「数量」列文本 + 零件路径），
        /// 按零件号过滤合计，并遍历装配树给出数量来源（实例父链、压缩实例单列）。
        /// 行可来自「刷新模型」项目快照（快路径，秒级、不重建 BOM）或实时采集；须在主线程调用（实例遍历走 COM）。
        /// </summary>
        public static bool TryBuildPartQuantityFromBomRows(
            ModelDoc2? swModel,
            string assemblyPath,
            string partNameKeyword,
            List<TaskPaneBomPartRow>? bomRows,
            out PartQuantityCalcResult result,
            out string error,
            string rowSource = "live")
        {
            result = new PartQuantityCalcResult();
            error = "";
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                error = "当前文档不是装配体";
                return false;
            }

            string fullPath = swModel.GetPathName()?.Trim() ?? "";
            if (string.IsNullOrEmpty(fullPath))
            {
                fullPath = assemblyPath?.Trim() ?? "";
            }

            string keyword = (partNameKeyword ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                error = "partName / keyword 不能为空";
                return false;
            }

            if (bomRows == null || bomRows.Count == 0)
            {
                error = "BOM 行为空（请先刷新模型）";
                return false;
            }

            // 与刷新模型同一批行：先按零件号精确同名，未命中再退回包含匹配
            List<TaskPaneBomPartRow> matched = bomRows
                .Where(r => r != null
                    && string.Equals((r.PartName ?? "").Trim(), keyword, StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool exactMatch = matched.Count > 0;
            if (!exactMatch)
            {
                matched = bomRows
                    .Where(r => r != null
                        && (r.PartName ?? "").Trim().IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
            }

            if (matched.Count == 0)
            {
                error = $"BOM 中未找到名称含「{keyword}」的零件（共 {bomRows.Count} 行）";
                return false;
            }

            // 装配树实例明细：按零件路径归组（GetComponents(false) 含子装配体层级与压缩实例）
            List<string> targetPaths = matched
                .Select(r => (r.PartPath ?? "").Trim())
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var liveByPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var suppressedByPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            CollectPartQuantityInstanceBreakdown(
                (AssemblyDoc)swModel,
                targetPaths,
                liveByPath,
                suppressedByPath);

            foreach (TaskPaneBomPartRow row in matched)
            {
                string quantityText = (row.Quantity ?? "").Trim();
                int qty = int.TryParse(quantityText, out int parsed) && parsed > 0 ? parsed : 0;
                string path = (row.PartPath ?? "").Trim();
                result.Sources.Add(new PartQuantityCalcSourceRow
                {
                    PartName = (row.PartName ?? "").Trim(),
                    PartPath = path,
                    Category = (row.PartType ?? "").Trim(),
                    Dimension = (row.Dimension ?? "").Trim(),
                    Quantity = qty,
                    QuantityText = quantityText,
                    LiveInstancePaths = path.Length > 0 && liveByPath.TryGetValue(path, out List<string>? live)
                        ? live
                        : new List<string>(),
                    SuppressedInstancePaths =
                        path.Length > 0 && suppressedByPath.TryGetValue(path, out List<string>? sup)
                            ? sup
                            : new List<string>(),
                });
                result.TotalQuantity += qty;
            }

            result.ExactMatch = exactMatch;
            result.Keyword = keyword;
            result.AssemblyPath = fullPath;
            result.RowSource = rowSource == "snapshot" ? "snapshot" : "live";
            int liveTotal = result.Sources.Sum(s => s.LiveInstancePaths.Count);
            int suppressedTotal = result.Sources.Sum(s => s.SuppressedInstancePaths.Count);
            Console.WriteLine(
                $"[计算零件数量] 「{keyword}」合计 {result.TotalQuantity}"
                + $"（{result.Sources.Count} 行 BOM 来源、{(exactMatch ? "精确同名" : "包含匹配")}；"
                + $"装配树未压缩实例 {liveTotal} 处 / 压缩 {suppressedTotal} 处；"
                + $"{(result.RowSource == "snapshot" ? "刷新模型快照" : "实时采集")}）");
            return true;
        }

        /// <summary>
        /// 遍历装配树（含子装配体层级与压缩实例），把命中目标零件路径的实例按「未压缩 / 压缩」分桶归组。
        /// 实例路径用 <see cref="AssemblyComponentKeywordScope.BuildComponentInstancePath"/>（父链/实例号）。
        /// </summary>
        private static void CollectPartQuantityInstanceBreakdown(
            AssemblyDoc assembly,
            List<string> targetPaths,
            Dictionary<string, List<string>> liveByPath,
            Dictionary<string, List<string>> suppressedByPath)
        {
            if (assembly == null || targetPaths == null || targetPaths.Count == 0)
            {
                return;
            }

            var targetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in targetPaths)
            {
                string key = NormalizePartPathKey(path);
                if (!string.IsNullOrEmpty(key))
                {
                    targetKeys.Add(key);
                }
            }

            if (targetKeys.Count == 0)
            {
                return;
            }

            object[]? allComponents = assembly.GetComponents(false) as object[];
            foreach (object compObj in allComponents ?? Array.Empty<object>())
            {
                if (compObj is not Component2 comp)
                {
                    continue;
                }

                string? path = TryGetComponentPartPath(comp);
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                string key = NormalizePartPathKey(path);
                if (string.IsNullOrEmpty(key) || !targetKeys.Contains(key))
                {
                    continue;
                }

                string instancePath = BuildPartQuantityInstancePath(comp);
                Dictionary<string, List<string>> bucket = IsComponentEffectivelySuppressed(comp)
                    ? suppressedByPath
                    : liveByPath;
                if (!bucket.TryGetValue(key, out List<string>? list))
                {
                    list = new List<string>();
                    bucket[key] = list;
                }

                list.Add(instancePath);
            }

            foreach (List<string> list in liveByPath.Values.Concat(suppressedByPath.Values))
            {
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// 实例完整路径（父链/实例号，如 <c>顶层装配-1/子装配-2/零件-3</c>）。
        /// 逐级取 <c>Name2</c> 的末段再拼接：Name2 在部分版本返回全路径，直接按层拼接会出现成对重复段。
        /// </summary>
        private static string BuildPartQuantityInstancePath(Component2 comp)
        {
            var parts = new List<string>();
            Component2? cur = comp;
            while (cur != null)
            {
                string name = cur.Name2?.Trim() ?? "";
                if (name.Length > 0)
                {
                    int slash = name.LastIndexOf('/');
                    parts.Insert(0, slash >= 0 ? name.Substring(slash + 1) : name);
                }

                try
                {
                    cur = cur.GetParent() as Component2;
                }
                catch
                {
                    break;
                }
            }

            return string.Join("/", parts);
        }

        /// <summary>
        /// 装配树全部 .sldprt（含子装配体内零件）及喷漆 / 外购子装配体，供刷新模型补缩略图；BOM 扁平表不含的子件也会返回。
        /// 采用手动递归（GetChildren）替代 GetComponents(true)，确保轻化子装配体也能被正确遍历。
        /// </summary>
        public static List<(string PartPath, string PartName, string Category)> CollectAllPartThumbnailCandidatesFromAssembly(
            ModelDoc2? assemblyModel,
            SldWorks? swApp = null)
        {
            var result = new List<(string PartPath, string PartName, string Category)>();
            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return result;
            }

            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();

            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var asmDoc = (AssemblyDoc)assemblyModel;

            // 优先复用已采集的 BOM 缓存，与方管 STEP 导出同源（不再遍历特征树）
            if (HasBomPartListForAssembly(assemblyModel))
            {
                var bomSeenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (BomPartExportInfo part in GetLastBomParts())
                {
                    if (part == null || string.IsNullOrWhiteSpace(part.PartPath))
                    {
                        continue;
                    }

                    string resolvedPath = part.PartPath;
                    try
                    {
                        resolvedPath = Path.GetFullPath(resolvedPath);
                    }
                    catch
                    {
                    }

                    if (!bomSeenPaths.Add(resolvedPath))
                    {
                        continue;
                    }

                    result.Add((resolvedPath, part.PartName, part.Category));
                }

                Console.WriteLine($"[缩略图候选] 走 BOM 缓存 {result.Count} 个候选");
                return result;
            }

            // 使用手动递归替代 GetComponents(true)，逐层展开子装配体
            int totalFound = 0;
            int subAsmEntered = 0;
            CollectThumbnailCandidatesRecursive(asmDoc, swApp, paintedNameSet, seenPaths, result, ref totalFound, ref subAsmEntered);

            Console.WriteLine($"[缩略图候选] 手动递归遍历 {totalFound} 个组件（进入 {subAsmEntered} 个子装配体）");
            Console.WriteLine($"[缩略图候选] 去重后 {result.Count} 个候选（零件 + 喷漆/外购子装配体）");

            return result;
        }

        /// <summary>递归遍历装配体，收集所有零件及喷漆/外购子装配体作为缩略图候选。</summary>
        private static void CollectThumbnailCandidatesRecursive(
            AssemblyDoc asmDoc,
            SldWorks? swApp,
            HashSet<string> paintedNameSet,
            HashSet<string> seenPaths,
            List<(string PartPath, string PartName, string Category)> result,
            ref int totalFound,
            ref int subAsmEntered)
        {
            object[]? children = asmDoc.GetComponents(false) as object[];
            if (children == null || children.Length == 0)
            {
                return;
            }

            totalFound += children.Length;

            foreach (object childObj in children)
            {
                if (childObj is not Component2 comp || IsComponentEffectivelySuppressed(comp))
                {
                    continue;
                }

                TryResolveLightweightComponentForBomFilter(comp);
                ModelDoc2? childDoc = comp.GetModelDoc2() as ModelDoc2;

                string path;
                if (childDoc != null)
                {
                    path = childDoc.GetPathName()?.Trim() ?? "";
                    if (string.IsNullOrEmpty(path))
                    {
                        path = comp.GetPathName()?.Trim() ?? "";
                    }
                }
                else
                {
                    path = comp.GetPathName()?.Trim() ?? "";
                }

                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                bool pathIsPart = path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool pathIsAsm = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!pathIsPart && !pathIsAsm)
                {
                    continue;
                }

                string resolvedPath = path;
                try
                {
                    resolvedPath = Path.GetFullPath(resolvedPath);
                }
                catch
                {
                    // 保留原路径
                }

                // 子装配体：如果是喷漆/外购独立单元，作为候选加入；否则递归进入其内部
                if (pathIsAsm)
                {
                    if (IsPartBomStandaloneAssemblyUnit(comp, swApp, path, paintedNameSet))
                    {
                        if (seenPaths.Add(resolvedPath))
                        {
                            string partName = NormalizeComponentLeafNameForBomMatch(comp.Name2);
                            if (string.IsNullOrWhiteSpace(partName))
                            {
                                partName = Path.GetFileNameWithoutExtension(resolvedPath);
                            }

                            result.Add((resolvedPath, partName, "组合件"));
                        }
                    }
                    else if (childDoc != null && childDoc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        // 非独立子装配体 → 递归展开
                        subAsmEntered++;
                        CollectThumbnailCandidatesRecursive(
                            (AssemblyDoc)childDoc,
                            swApp,
                            paintedNameSet,
                            seenPaths,
                            result,
                            ref totalFound,
                            ref subAsmEntered);
                    }

                    continue;
                }

                // 零件：全部纳入
                if (!seenPaths.Add(resolvedPath))
                {
                    continue;
                }

                string partName2 = NormalizeComponentLeafNameForBomMatch(comp.Name2);
                if (string.IsNullOrWhiteSpace(partName2))
                {
                    partName2 = Path.GetFileNameWithoutExtension(resolvedPath);
                }

                string category;
                if (childDoc != null && childDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    BomPartCategoryResolution catRes = ComputeBomStylePartCategory(
                        childDoc,
                        comp,
                        allowMaterialPropertyWrite: false,
                        partName2);
                    category = catRes.Category ?? "";
                }
                else
                {
                    category = "其他";
                }

                result.Add((resolvedPath, partName2, category));
            }
        }

        /// <summary>
        /// 自选下料：把选中的焊接/组合装配体展开为其内部的「管件」零件名。
        /// 方管通常在焊接整体内部，自选名单只含装配体名、命中不了 BOM 表中的管件行，
        /// 需按装配树递归：凡名称命中的子装配体，收集其内部全部管件类别零件名（含嵌套装配体）。
        /// 返回的管件名由调用方并入 <c>selectedPartNames</c> 白名单（<c>run</c> 内会统一归一化）。
        /// </summary>
        public static HashSet<string> ExpandTubePartNamesUnderSelectedAssemblies(
            ModelDoc2? assemblyModel,
            IReadOnlyCollection<string> selectedNames)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return result;
            }

            var selectedSet = (selectedNames ?? Array.Empty<string>())
                .Select(NormalizeMaterialPrepPartName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selectedSet.Count == 0)
            {
                return result;
            }

            var visitedAsmPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ExpandTubeNamesUnderSelectedAssembliesRecursive(
                (AssemblyDoc)assemblyModel, selectedSet, visitedAsmPaths, result);
            return result;
        }

        /// <summary>递归展开：<paramref name="harvestedTubes"/> 收集当前装配体子树内的管件名，命中选中装配体时向上并入。</summary>
        private static void ExpandTubeNamesUnderSelectedAssembliesRecursive(
            AssemblyDoc asmDoc,
            HashSet<string> selectedSet,
            HashSet<string> visitedAsmPaths,
            HashSet<string> harvestedTubes)
        {
            object[]? children = asmDoc.GetComponents(false) as object[];
            if (children == null || children.Length == 0)
            {
                return;
            }

            foreach (object childObj in children)
            {
                if (childObj is not Component2 comp || IsComponentEffectivelySuppressed(comp))
                {
                    continue;
                }

                TryResolveLightweightComponentForBomFilter(comp);
                ModelDoc2? childDoc = comp.GetModelDoc2() as ModelDoc2;
                string path = (childDoc?.GetPathName() ?? comp.GetPathName())?.Trim() ?? "";
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                bool pathIsPart = path.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool pathIsAsm = path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!pathIsPart && !pathIsAsm)
                {
                    continue;
                }

                try
                {
                    path = Path.GetFullPath(path);
                }
                catch
                {
                    // 保留原路径
                }

                if (pathIsAsm)
                {
                    // 同一子装配体文件只展开一次（防环、防多实例重复）
                    if (!visitedAsmPaths.Add(path))
                    {
                        continue;
                    }

                    if (childDoc == null || childDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
                    {
                        continue;
                    }

                    var innerTubes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ExpandTubeNamesUnderSelectedAssembliesRecursive(
                        (AssemblyDoc)childDoc, selectedSet, visitedAsmPaths, innerTubes);
                    if (innerTubes.Count == 0)
                    {
                        continue;
                    }

                    string leafName = NormalizeMaterialPrepPartName(NormalizeComponentLeafNameForBomMatch(comp.Name2));
                    string stemName = NormalizeMaterialPrepPartName(path);
                    if (selectedSet.Contains(leafName) || selectedSet.Contains(stemName))
                    {
                        harvestedTubes.UnionWith(innerTubes);
                        Console.WriteLine($"[自选方管] 焊接件「{leafName}」展开出 {innerTubes.Count} 个管件");
                    }

                    continue;
                }

                // 零件：仅收「管件」类别（与管件 BOM 行筛选同口径）
                if (childDoc == null || childDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    continue;
                }

                string partName = NormalizeComponentLeafNameForBomMatch(comp.Name2);
                if (string.IsNullOrWhiteSpace(partName))
                {
                    partName = Path.GetFileNameWithoutExtension(path);
                }

                BomPartCategoryResolution catRes = ComputeBomStylePartCategory(childDoc, comp, false, partName);
                if (string.Equals(catRes.Category, "管件", StringComparison.OrdinalIgnoreCase))
                {
                    harvestedTubes.Add(partName);
                }
            }
        }

        /// <summary>方管整机页面行数据。</summary>
        private readonly struct TubeWholeMachineRow
        {
            public string PartName { get; }
            public int Quantity { get; }
            public string Dimension { get; }
            public string Category { get; }
            public string WholeMachineGroup { get; }

            public TubeWholeMachineRow(string partName, int quantity, string dimension, string category, string wholeMachineGroup)
            {
                PartName = partName ?? "";
                Quantity = quantity;
                Dimension = dimension ?? "";
                Category = category ?? "";
                WholeMachineGroup = wholeMachineGroup ?? "";
            }
        }

        private sealed class TubeWholeMachineSection
        {
            public string SectionTitle { get; }
            public IReadOnlyList<TubeWholeMachineRow> Rows { get; }
            public int TubeKindCount { get; }
            public int TotalTubeCount { get; }

            public TubeWholeMachineSection(string sectionTitle, IReadOnlyList<TubeWholeMachineRow> rows)
            {
                SectionTitle = sectionTitle ?? "";
                Rows = rows ?? Array.Empty<TubeWholeMachineRow>();
                TubeKindCount = Rows.Count;
                TotalTubeCount = 0;
                foreach (TubeWholeMachineRow row in Rows)
                {
                    TotalTubeCount += row.Quantity;
                }
            }
        }

        /// <summary>按缩进 BOM 表生成方管整机页，不递归 GetChildren。</summary>
        private static List<TubeWholeMachineRow> CollectTubeWholeMachineRowsFromBomTable(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string mainAssemblyFullPath,
            IEnumerable<BomPartExportInfo> bomParts,
            ISet<string>? warnedMirrorNames = null)
        {
            var result = new List<TubeWholeMachineRow>();
            if (swApp == null
                || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                return result;
            }

            if (!TryReadIndentedBomRowsForPaintExport(
                    swApp,
                    assemblyModel,
                    out List<HierarchicalBomTableRow> bomRows,
                    out Dictionary<string, Component2> componentMap,
                    out Dictionary<string, Component2> assemblyByName,
                    out string? failureReason))
            {
                Console.WriteLine($"方管整机：{failureReason ?? "无法读取缩进 BOM 表。"}");
                return result;
            }

            var infoByPath = new Dictionary<string, BomPartExportInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (BomPartExportInfo info in bomParts ?? Array.Empty<BomPartExportInfo>())
            {
                if (info == null || string.IsNullOrWhiteSpace(info.PartPath))
                {
                    continue;
                }

                string key = NormalizePartPathKey(info.PartPath);
                if (!string.IsNullOrEmpty(key))
                {
                    infoByPath[key] = info;
                }
            }

            string assemblyDisplayName = GetAssemblyDisplayName(assemblyModel, mainAssemblyFullPath);
            var wholeMachineStack = new List<(int Indent, string Name)>();
            var assemblyQtyStack = new List<(int Indent, int Qty)>();
            var categoryCache = new Dictionary<string, BomPartCategoryResolution>(StringComparer.OrdinalIgnoreCase);

            foreach (HierarchicalBomTableRow bomRow in bomRows)
            {
                while (wholeMachineStack.Count > 0
                    && bomRow.IndentLevel <= wholeMachineStack[wholeMachineStack.Count - 1].Indent)
                {
                    wholeMachineStack.RemoveAt(wholeMachineStack.Count - 1);
                }

                while (assemblyQtyStack.Count > 0
                    && bomRow.IndentLevel <= assemblyQtyStack[assemblyQtyStack.Count - 1].Indent)
                {
                    assemblyQtyStack.RemoveAt(assemblyQtyStack.Count - 1);
                }

                if (IsPaintBomRootAssemblyRow(bomRow, mainAssemblyFullPath, assemblyDisplayName)
                    || !TryResolveComponentForHierarchicalBomRow(
                        bomRow.PartName,
                        bomRow.IsAssembly,
                        componentMap,
                        assemblyByName,
                        out Component2? component)
                    || component == null)
                {
                    if (IsMirrorBomRowName(bomRow.PartName))
                    {
                        WarnMirrorComponentNotFound(swApp, bomRow.PartName, warnedMirrorNames);
                    }
                    continue;
                }

                // 虚拟/镜像组件可能无磁盘路径：按「镜向/镜像」前缀或「^上下文」反查原始组件路径，保证镜像方管也参与整机数量放大。
                Component2? mirrorOriginal = null;
                bool resolvedPath = TryResolveBomComponentDiskPath(component, out string partPath);
                if (!resolvedPath)
                {
                    if (TryResolveMirrorOriginalComponent(bomRow.PartName, componentMap, out mirrorOriginal, out string mirrorOriginalPath)
                        && !string.IsNullOrWhiteSpace(mirrorOriginalPath))
                    {
                        partPath = mirrorOriginalPath;
                        resolvedPath = true;
                    }
                }

                if (!resolvedPath || ShouldSkipBomComponentBecauseMainAssembly(partPath, mainAssemblyFullPath))
                {
                    if (IsMirrorBomRowName(bomRow.PartName))
                    {
                        WarnMirrorComponentNotFound(swApp, bomRow.PartName, warnedMirrorNames);
                    }
                    continue;
                }

                bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
                bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
                if (!isPart && !isAsm)
                {
                    continue;
                }

                if (isAsm)
                {
                    // 分组标题：已标整机，或文件名带数量魔术串（无需整机标注）
                    bool magicAsm = HasWholeMachineNameMagic(partPath);
                    if (IsWholeMachineAssemblyComponent(component)
                        || magicAsm)
                    {
                        string groupName = ResolveWholeMachineGroupName(bomRow.PartName, partPath, out _);
                        if (!string.IsNullOrWhiteSpace(groupName))
                        {
                            wholeMachineStack.Add((bomRow.IndentLevel, groupName));
                            if (magicAsm)
                            {
                                Console.WriteLine(
                                    $"[方管整机] 数量魔术串子装配体成为分组：「{groupName}」（{Path.GetFileName(partPath)}）");
                            }
                        }
                    }

                    assemblyQtyStack.Add((bomRow.IndentLevel, Math.Max(1, bomRow.Quantity)));
                    continue;
                }

                string pathKey = NormalizePartPathKey(partPath);
                infoByPath.TryGetValue(pathKey, out BomPartExportInfo? cachedInfo);
                string category = cachedInfo?.Category?.Trim() ?? string.Empty;
                BomPartCategoryResolution categoryResolution;
                if (categoryCache.TryGetValue(pathKey, out BomPartCategoryResolution cachedResolution))
                {
                    categoryResolution = cachedResolution;
                }
                else
                {
                    Component2 categoryComp = component;
                    TryResolveLightweightComponentForBomFilter(categoryComp);
                    ModelDoc2? partDoc = categoryComp.GetModelDoc2() as ModelDoc2;
                    if ((partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        && mirrorOriginal != null)
                    {
                        // 镜像组件文档不可用时退回原始组件判类别
                        categoryComp = mirrorOriginal;
                        TryResolveLightweightComponentForBomFilter(categoryComp);
                        partDoc = categoryComp.GetModelDoc2() as ModelDoc2;
                    }

                    if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                    {
                        continue;
                    }

                    categoryResolution = ComputeBomStylePartCategory(
                        partDoc,
                        categoryComp,
                        allowMaterialPropertyWrite: false,
                        bomRow.PartName);
                    categoryCache[pathKey] = categoryResolution;
                }

                if (string.IsNullOrWhiteSpace(category))
                {
                    category = categoryResolution.Category ?? string.Empty;
                }
                if (!IsPipePartCategory(category))
                {
                    continue;
                }

                int quantity;
                if (bomRow.Quantity > 0)
                {
                    int multiplier = 1;
                    foreach (var aq in assemblyQtyStack)
                        multiplier *= aq.Qty;
                    quantity = bomRow.Quantity * multiplier;
                }
                else if (cachedInfo?.Quantity > 0)
                {
                    quantity = cachedInfo.Quantity;
                }
                else
                {
                    quantity = 1;
                }
                // 镜像行（镜向/镜像前缀或「^上下文」）必须保留自己的行名，否则数量写回会算到原始件名下。
                string rowName = bomRow.PartName?.Trim() ?? string.Empty;
                bool isMirrorRow = !string.IsNullOrEmpty(rowName)
                    && (rowName.StartsWith("镜向", StringComparison.OrdinalIgnoreCase)
                        || rowName.StartsWith("镜像", StringComparison.OrdinalIgnoreCase)
                        || rowName.IndexOf('^') > 0);
                string partName = (isMirrorRow || string.IsNullOrWhiteSpace(cachedInfo?.PartName))
                    ? rowName
                    : cachedInfo!.PartName.Trim();
                string group = wholeMachineStack.Count > 0
                    ? wholeMachineStack[wholeMachineStack.Count - 1].Name
                    : string.Empty;
                result.Add(new TubeWholeMachineRow(
                    partName,
                    quantity,
                    categoryResolution.DimensionDisplay ?? string.Empty,
                    category,
                    group));
            }

            Console.WriteLine($"方管整机 BOM 表收集完成：{result.Count} 行（非装配树递归）。");
            return ApplyWholeMachineProxySetScaleToTubeRows(
                assemblyModel as AssemblyDoc,
                swApp,
                result);
        }

        private static List<TubeWholeMachineRow> CollectTubeWholeMachineRows(
            AssemblyDoc rootAssembly,
            SldWorks swApp,
            string mainAssemblyFullPath)
        {
            var rows = new List<TubeWholeMachineRow>();
            var categoryCache = new Dictionary<string, BomPartCategoryResolution>(StringComparer.OrdinalIgnoreCase);
            // 按 asm 路径缓存「是否整机装配体」,同一 asm 被多次引用时只检测一次
            var wholeMachineAsmCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            object[]? topComponents = rootAssembly.GetComponents(false) as object[];
            if (topComponents == null)
                return rows;

            int partCount = 0, tubeCount = 0, cachedCount = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 topComp)
                {
                    CollectTubeRowsRecursive(
                        topComp,
                        swApp,
                        mainAssemblyFullPath,
                        currentWholeMachineGroup: null,
                        rows,
                        categoryCache,
                        wholeMachineAsmCache,
                        ref partCount,
                        ref tubeCount,
                        ref cachedCount);
                }
            }

            sw.Stop();
            Console.WriteLine($"方管整机数据收集完成: {rows.Count} 行（{partCount} 个零件实例, {tubeCount} 个管件, {cachedCount} 次缓存命中），耗时: {sw.ElapsedMilliseconds}ms");
            return rows;
        }

        private static void CollectTubeRowsRecursive(
            Component2 component,
            SldWorks swApp,
            string mainAssemblyFullPath,
            string? currentWholeMachineGroup,
            List<TubeWholeMachineRow> rows,
            Dictionary<string, BomPartCategoryResolution> categoryCache,
            Dictionary<string, string?> wholeMachineAsmCache,
            ref int partCount,
            ref int tubeCount,
            ref int cachedCount)
        {
            if (component == null || IsComponentEffectivelySuppressed(component))
                return;

            if (!TryResolveBomComponentDiskPath(component, out string partPath)
                || ShouldSkipBomComponentBecauseMainAssembly(partPath, mainAssemblyFullPath))
                return;

            bool isPart = partPath.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase);
            bool isAsm = partPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isAsm)
                return;

            string? groupForThisNode = currentWholeMachineGroup;
            if (isAsm)
            {
                // 按 asm 路径缓存「是否整机装配体 + 整机名」,同一 asm 被多次引用时只做一次 GetModelDoc2 / IsWholeMachineAssembly 检测
                string? cachedWholeMachineName;
                if (wholeMachineAsmCache.TryGetValue(partPath, out string? cachedName))
                {
                    cachedWholeMachineName = cachedName;
                }
                else
                {
                    if (IsWholeMachineAssemblyComponent(component)
                        || HasWholeMachineNameMagic(partPath))
                    {
                        cachedWholeMachineName = ResolveWholeMachineGroupName(
                            NormalizeComponentLeafNameForBomMatch(component.Name2),
                            partPath,
                            out _);
                        if (string.IsNullOrWhiteSpace(cachedWholeMachineName))
                            cachedWholeMachineName = null;
                    }
                    else
                    {
                        cachedWholeMachineName = null;
                    }
                    wholeMachineAsmCache[partPath] = cachedWholeMachineName;
                }

                if (!string.IsNullOrWhiteSpace(cachedWholeMachineName))
                    groupForThisNode = cachedWholeMachineName;
            }

            if (isPart)
            {
                partCount++;

                BomPartCategoryResolution catRes;
                if (categoryCache.TryGetValue(partPath, out BomPartCategoryResolution cached))
                {
                    catRes = cached;
                    cachedCount++;
                }
                else
                {
                    TryResolveLightweightComponentForBomFilter(component);
                    ModelDoc2? partDoc = component.GetModelDoc2() as ModelDoc2;
                    if (partDoc == null)
                        return;

                    string partName = NormalizeComponentLeafNameForBomMatch(component.Name2);
                    if (string.IsNullOrWhiteSpace(partName))
                        partName = Path.GetFileNameWithoutExtension(partPath);

                    var partSw = System.Diagnostics.Stopwatch.StartNew();
                    catRes = ComputeBomStylePartCategory(
                        partDoc,
                        component,
                        allowMaterialPropertyWrite: false,
                        partName);
                    partSw.Stop();
                    if (catRes.Category == "管件")
                        Console.WriteLine($"[方管整机] 首次分析: {partName} 归类「管件」耗时 {partSw.ElapsedMilliseconds}ms");

                    categoryCache[partPath] = catRes;
                }

                // 只收集管件，排除其他类别
                if (catRes.Category == "管件")
                {
                    tubeCount++;
                    // 缓存命中时直接复用 NormalizedName,避免再调一次 component.Name2 COM
                    string partName = !string.IsNullOrWhiteSpace(catRes.NormalizedName)
                        ? catRes.NormalizedName
                        : Path.GetFileNameWithoutExtension(partPath);

                    rows.Add(new TubeWholeMachineRow(
                        partName,
                        1,
                        catRes.DimensionDisplay ?? "",
                        catRes.Category,
                        groupForThisNode ?? ""));
                }
            }
            else if (isAsm)
            {
                TryResolveLightweightComponentForBomFilter(component);
                object[]? children = component.GetChildren() as object[];
                if (children != null)
                {
                    foreach (object childObj in children)
                    {
                        if (childObj is Component2 childComp)
                        {
                            CollectTubeRowsRecursive(
                                childComp,
                                swApp,
                                mainAssemblyFullPath,
                                groupForThisNode,
                                rows,
                                categoryCache,
                                wholeMachineAsmCache,
                                ref partCount,
                                ref tubeCount,
                                ref cachedCount);
                        }
                    }
                }
            }
        }

        private static List<TubeWholeMachineSection> BuildTubeWholeMachineSections(
            IReadOnlyList<TubeWholeMachineRow> rows,
            string assemblyDisplayName)
        {
            var sections = new List<TubeWholeMachineSection>();
            if (rows == null || rows.Count == 0)
                return sections;

            // 先按整机 + 零件名合并数量
            var merged = new Dictionary<string, TubeWholeMachineRow>(StringComparer.OrdinalIgnoreCase);
            foreach (TubeWholeMachineRow row in rows)
            {
                string key = $"{(row.WholeMachineGroup ?? "")}\0{row.PartName}";
                if (merged.TryGetValue(key, out TubeWholeMachineRow existing))
                {
                    merged[key] = new TubeWholeMachineRow(
                        existing.PartName,
                        existing.Quantity + row.Quantity,
                        existing.Dimension,
                        existing.Category,
                        existing.WholeMachineGroup);
                }
                else
                {
                    merged[key] = row;
                }
            }

            // 按整机分组
            bool hasAnyGroup = false;
            var groupOrder = new List<string>();
            var rowsByGroup = new Dictionary<string, List<TubeWholeMachineRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (TubeWholeMachineRow row in merged.Values)
            {
                string group = (row.WholeMachineGroup ?? "").Trim();
                if (!string.IsNullOrEmpty(group))
                    hasAnyGroup = true;

                if (!rowsByGroup.TryGetValue(group, out List<TubeWholeMachineRow>? bucket))
                {
                    bucket = new List<TubeWholeMachineRow>();
                    rowsByGroup[group] = bucket;
                    groupOrder.Add(group);
                }

                bucket.Add(row);
            }

            if (!hasAnyGroup)
            {
                var allRows = new List<TubeWholeMachineRow>();
                foreach (List<TubeWholeMachineRow> bucket in rowsByGroup.Values)
                    allRows.AddRange(bucket);

                allRows.Sort((a, b) => string.Compare(a.PartName, b.PartName, StringComparison.OrdinalIgnoreCase));
                sections.Add(new TubeWholeMachineSection(assemblyDisplayName, allRows));
                return sections;
            }

            foreach (string group in groupOrder)
            {
                // 不属于任何整机装配体的孤立管件：作为顶层装配体分组输出
                if (string.IsNullOrEmpty(group))
                    continue;

                if (!rowsByGroup.TryGetValue(group, out List<TubeWholeMachineRow>? bucket) || bucket.Count == 0)
                    continue;

                bucket.Sort((a, b) => string.Compare(a.PartName, b.PartName, StringComparison.OrdinalIgnoreCase));
                sections.Add(new TubeWholeMachineSection(group, bucket));
            }

            return sections;
        }

        /// <summary>方管报价：默认壁厚（mm），用于由截面估算每米重量。</summary>
        private const double TubeQuoteDefaultWallThicknessMm = 2.0;

        /// <summary>方管报价：碳钢密度（g/cm³），米重 = 截面积(mm²) × 密度 / 1000。</summary>
        private const double TubeQuoteSteelDensityGPerCm3 = 7.85;

        /// <summary>方管报价：默认重量单价（元/kg）。</summary>
        private const double TubeQuoteDefaultWeightUnitPrice = 5.5;

        /// <summary>
        /// 方管 BOM 主表在「规格尺寸」等列之后追加报价列（对齐手工报价表）：
        /// 单根长度（米)、总长度、一米长度总量、总重（KG)、合计总重量、重量单价、总价（元）。
        /// </summary>
        private static bool TryAppendTubeBomQuoteColumns(string excelPath, out string? failureReason)
        {
            failureReason = null;
            if (string.IsNullOrWhiteSpace(excelPath) || !File.Exists(excelPath))
            {
                failureReason = "Excel 文件不存在。";
                return false;
            }

            const int maxAttempts = 5;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    XSSFWorkbook wb;
                    using (var fsIn = new FileStream(excelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        wb = new XSSFWorkbook(fsIn);
                    }

                    INpoiSheet? sheet = wb.GetSheet("BOM") ?? (wb.NumberOfSheets > 0 ? wb.GetSheetAt(0) : null);
                    if (sheet == null)
                    {
                        failureReason = "未找到 BOM 工作表。";
                        wb.Close();
                        return false;
                    }

                    if (!TryFindTubeBomHeaderRow(sheet, out int headerRow0, out int colPart, out int colQty, out int colDim, out int lastUsedCol0))
                    {
                        failureReason = "未找到方管 BOM 表头（需含零件号/数量/规格尺寸）。";
                        wb.Close();
                        return false;
                    }

                    // 已写过报价列则跳过（幂等）
                    IRow headerRow = sheet.GetRow(headerRow0)!;
                    for (int c = 0; c <= lastUsedCol0; c++)
                    {
                        string h = NormalizeBomColumnTitleForMatch(CellValueAsString(headerRow.GetCell(c)));
                        if (h.Contains("单根长度") || h.Contains("重量单价") || h.Contains("合计总重量"))
                        {
                            Console.WriteLine("方管 BOM 报价列已存在，跳过追加。");
                            wb.Close();
                            return true;
                        }
                    }

                    int colLen = lastUsedCol0 + 1;
                    int colTotalLen = lastUsedCol0 + 2;
                    int colKgPerM = lastUsedCol0 + 3;
                    int colRowWeight = lastUsedCol0 + 4;
                    int colSumWeight = lastUsedCol0 + 5;
                    int colUnitPrice = lastUsedCol0 + 6;
                    int colTotalPrice = lastUsedCol0 + 7;
                    int quoteLastCol = colTotalPrice;

                    ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                    ICellStyle titleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);
                    ICellStyle num2 = CreateBomExcelNumberStyle(wb, centered, "0.00");

                    string[] quoteHeaders =
                    {
                        "单根长度（米)",
                        "总长度",
                        "一米长度总量",
                        "总重（KG)",
                        "合计总重量",
                        "重量单价",
                        "总价（元）",
                    };
                    for (int i = 0; i < quoteHeaders.Length; i++)
                    {
                        ICell hc = headerRow.CreateCell(colLen + i);
                        hc.SetCellValue(quoteHeaders[i]);
                        hc.CellStyle = titleMerged;
                        sheet.SetColumnWidth(colLen + i, 12 * 256);
                    }

                    // 扩展首行装配体标题合并区
                    if (headerRow0 > 0)
                    {
                        IRow? titleRow = sheet.GetRow(0);
                        if (titleRow != null && !string.IsNullOrWhiteSpace(CellValueAsString(titleRow.GetCell(0))))
                        {
                            RemoveMergedRegionsCoveringRow(sheet, 0);
                            for (int c = 0; c <= quoteLastCol; c++)
                            {
                                ICell cell = titleRow.GetCell(c) ?? titleRow.CreateCell(c);
                                cell.CellStyle = titleMerged;
                            }

                            sheet.AddMergedRegion(new CellRangeAddress(0, 0, 0, quoteLastCol));
                        }
                    }

                    var dataExcelRows1Based = new List<int>();
                    int firstDataRow0 = -1;
                    int wallParsedCount = 0;
                    int wallDefaultCount = 0;
                    for (int r = headerRow0 + 1; r <= sheet.LastRowNum; r++)
                    {
                        IRow? row = sheet.GetRow(r);
                        if (row == null)
                        {
                            continue;
                        }

                        string partName = CellValueAsString(row.GetCell(colPart));
                        if (string.IsNullOrWhiteSpace(partName))
                        {
                            // 合计行：扩展合并到报价末列
                            string anyText = CellValueAsString(row.GetCell(0));
                            if (anyText.StartsWith("合计", StringComparison.Ordinal)
                                || anyText.StartsWith("总计", StringComparison.Ordinal))
                            {
                                RemoveMergedRegionsCoveringRow(sheet, r);
                                for (int c = 0; c <= quoteLastCol; c++)
                                {
                                    ICell cell = row.GetCell(c) ?? row.CreateCell(c);
                                    cell.CellStyle = titleMerged;
                                }

                                sheet.AddMergedRegion(new CellRangeAddress(r, r, 0, quoteLastCol));
                            }

                            continue;
                        }

                        if (partName.StartsWith("合计", StringComparison.Ordinal)
                            || partName.StartsWith("总计", StringComparison.Ordinal))
                        {
                            RemoveMergedRegionsCoveringRow(sheet, r);
                            for (int c = 0; c <= quoteLastCol; c++)
                            {
                                ICell cell = row.GetCell(c) ?? row.CreateCell(c);
                                cell.CellStyle = titleMerged;
                            }

                            sheet.AddMergedRegion(new CellRangeAddress(r, r, 0, quoteLastCol));
                            continue;
                        }

                        string dimText = CellValueAsString(row.GetCell(colDim));
                        if (!TryParseTubeSectionAndLengthMm(dimText, out double widthMm, out double heightMm, out double lengthMm))
                        {
                            Console.WriteLine($"[方管报价] 跳过无法解析规格的行: {partName} / {dimText}");
                            continue;
                        }

                        // 壁厚优先按名称解析（如 40x40x4.75 方管 → 4.75；40x60x2 → 2；20x20x1 → 1），
                        // 取不到回退默认壁厚。规格尺寸列通常是外包络（40×40×6000），不含壁厚。
                        double? parsedWallMm = TryParseTubeWallThicknessMm(partName, dimText);
                        double wallMm = parsedWallMm ?? TubeQuoteDefaultWallThicknessMm;
                        if (parsedWallMm.HasValue)
                        {
                            wallParsedCount++;
                            Console.WriteLine($"[方管报价] 壁厚(名称解析): {partName} → {wallMm:0.##}mm");
                        }
                        else
                        {
                            wallDefaultCount++;
                        }

                        double lengthM = Math.Round(lengthMm / 1000.0, 2, MidpointRounding.AwayFromZero);
                        double kgPerM = Math.Round(
                            ComputeRectTubeWeightKgPerMeter(widthMm, heightMm, wallMm),
                            2,
                            MidpointRounding.AwayFromZero);

                        if (firstDataRow0 < 0)
                        {
                            firstDataRow0 = r;
                        }

                        int excelRow1 = r + 1;
                        dataExcelRows1Based.Add(excelRow1);

                        string qtyRef = CellReference.ConvertNumToColString(colQty) + excelRow1;
                        string lenRef = CellReference.ConvertNumToColString(colLen) + excelRow1;
                        string totalLenRef = CellReference.ConvertNumToColString(colTotalLen) + excelRow1;
                        string kgPerMRef = CellReference.ConvertNumToColString(colKgPerM) + excelRow1;

                        ICell lenCell = row.CreateCell(colLen);
                        lenCell.SetCellValue(lengthM);
                        lenCell.CellStyle = num2;

                        ICell totalLenCell = row.CreateCell(colTotalLen);
                        totalLenCell.SetCellFormula($"ROUND({lenRef}*{qtyRef},2)");
                        totalLenCell.CellStyle = num2;

                        ICell kgPerMCell = row.CreateCell(colKgPerM);
                        kgPerMCell.SetCellValue(kgPerM);
                        kgPerMCell.CellStyle = num2;

                        ICell rowWeightCell = row.CreateCell(colRowWeight);
                        rowWeightCell.SetCellFormula($"ROUND({kgPerMRef}*{totalLenRef},2)");
                        rowWeightCell.CellStyle = num2;

                        for (int c = colSumWeight; c <= quoteLastCol; c++)
                        {
                            ICell pad = row.GetCell(c) ?? row.CreateCell(c);
                            pad.CellStyle = num2;
                        }
                    }

                    if (firstDataRow0 >= 0 && dataExcelRows1Based.Count > 0)
                    {
                        IRow firstRow = sheet.GetRow(firstDataRow0)!;
                        string weightColLetter = CellReference.ConvertNumToColString(colRowWeight);
                        string sumFormula = string.Join(
                            "+",
                            dataExcelRows1Based.Select(rn => weightColLetter + rn));

                        ICell sumWeightCell = firstRow.CreateCell(colSumWeight);
                        sumWeightCell.SetCellFormula($"ROUND({sumFormula},2)");
                        sumWeightCell.CellStyle = num2;

                        ICell unitPriceCell = firstRow.CreateCell(colUnitPrice);
                        unitPriceCell.SetCellValue(TubeQuoteDefaultWeightUnitPrice);
                        unitPriceCell.CellStyle = num2;

                        string sumWeightRef = CellReference.ConvertNumToColString(colSumWeight) + (firstDataRow0 + 1);
                        string unitPriceRef = CellReference.ConvertNumToColString(colUnitPrice) + (firstDataRow0 + 1);
                        ICell totalPriceCell = firstRow.CreateCell(colTotalPrice);
                        totalPriceCell.SetCellFormula($"ROUND({unitPriceRef}*{sumWeightRef},2)");
                        totalPriceCell.CellStyle = num2;
                    }

                    using (var outFs = new FileStream(excelPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        wb.Write(outFs, false);
                    }

                    wb.Close();
                    Console.WriteLine(
                        $"方管 BOM 报价列已追加：{dataExcelRows1Based.Count} 行，壁厚按名称解析 {wallParsedCount} 行、默认 {TubeQuoteDefaultWallThicknessMm:0.#}mm {wallDefaultCount} 行，单价 {TubeQuoteDefaultWeightUnitPrice} 元/kg。");
                    return true;
                }
                catch (IOException) when (attempt < maxAttempts)
                {
                    int delayMs = 150 * attempt;
                    Console.WriteLine($"方管 BOM 报价列第 {attempt}/{maxAttempts} 次写入因文件占用失败,等待 {delayMs}ms 后重试");
                    Task.Delay(delayMs).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    failureReason = ex.Message;
                    Console.WriteLine($"方管 BOM 报价列写入异常: {ex}");
                    return false;
                }
            }

            failureReason = $"方管 BOM 报价列写入重试 {maxAttempts} 次后仍失败(文件可能被其他进程长期占用)";
            Console.WriteLine(failureReason);
            return false;
        }

        private static bool TryFindTubeBomHeaderRow(
            INpoiSheet sheet,
            out int headerRow0,
            out int colPart,
            out int colQty,
            out int colDim,
            out int lastUsedCol0)
        {
            headerRow0 = -1;
            colPart = -1;
            colQty = -1;
            colDim = -1;
            lastUsedCol0 = -1;

            int scanRows = Math.Min(sheet.LastRowNum, 8);
            for (int r = 0; r <= scanRows; r++)
            {
                IRow? row = sheet.GetRow(r);
                if (row == null)
                {
                    continue;
                }

                int foundPart = -1;
                int foundQty = -1;
                int foundQtyFallback = -1;
                int foundDim = -1;
                int maxCol = -1;
                int lastCell = Math.Max(row.LastCellNum, (short)0);
                for (int c = 0; c < lastCell; c++)
                {
                    string h = NormalizeBomColumnTitleForMatch(CellValueAsString(row.GetCell(c)));
                    if (string.IsNullOrWhiteSpace(h))
                    {
                        continue;
                    }

                    maxCol = Math.Max(maxCol, c);
                    if (foundPart < 0
                        && (string.Equals(h, "零件号", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(h, "零件名", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(h, "文件名", StringComparison.OrdinalIgnoreCase)))
                    {
                        foundPart = c;
                    }
                    else if (string.Equals(h, "数量", StringComparison.OrdinalIgnoreCase))
                    {
                        foundQty = c;
                    }
                    else if (foundQtyFallback < 0 && string.Equals(h, "总数", StringComparison.OrdinalIgnoreCase))
                    {
                        foundQtyFallback = c;
                    }
                    else if (foundDim < 0 && string.Equals(h, "规格尺寸", StringComparison.OrdinalIgnoreCase))
                    {
                        foundDim = c;
                    }
                }

                if (foundQty < 0)
                {
                    foundQty = foundQtyFallback;
                }

                if (foundPart >= 0 && foundQty >= 0 && foundDim >= 0)
                {
                    headerRow0 = r;
                    colPart = foundPart;
                    colQty = foundQty;
                    colDim = foundDim;
                    lastUsedCol0 = maxCol;
                    return true;
                }
            }

            return false;
        }

        private static void RemoveMergedRegionsCoveringRow(INpoiSheet sheet, int row0)
        {
            for (int i = sheet.NumMergedRegions - 1; i >= 0; i--)
            {
                CellRangeAddress region = sheet.GetMergedRegion(i);
                if (region != null && region.FirstRow <= row0 && region.LastRow >= row0)
                {
                    sheet.RemoveMergedRegion(i);
                }
            }
        }

        /// <summary>从「40x60x591」解析截面宽高与长度（长度取最大数）。</summary>
        private static bool TryParseTubeSectionAndLengthMm(
            string? dimensionText,
            out double widthMm,
            out double heightMm,
            out double lengthMm)
        {
            widthMm = 0;
            heightMm = 0;
            lengthMm = 0;
            if (string.IsNullOrWhiteSpace(dimensionText))
            {
                return false;
            }

            var nums = new List<double>();
            foreach (Match match in Regex.Matches(dimensionText, @"\d+(?:\.\d+)?"))
            {
                if (match == null || !match.Success)
                {
                    continue;
                }

                if (double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    || double.TryParse(match.Value, NumberStyles.Float, CultureInfo.CurrentCulture, out v))
                {
                    nums.Add(v);
                }
            }

            if (nums.Count < 3)
            {
                return false;
            }

            lengthMm = nums.Max();
            var section = new List<double>(nums.Count);
            bool removedMax = false;
            foreach (double n in nums)
            {
                if (!removedMax && Math.Abs(n - lengthMm) < 1e-9)
                {
                    removedMax = true;
                    continue;
                }

                section.Add(n);
            }

            if (section.Count < 2)
            {
                return false;
            }

            widthMm = section[0];
            heightMm = section[1];
            return widthMm > 0 && heightMm > 0 && lengthMm > 0;
        }

        /// <summary>
        /// 矩形方管理论米重（kg/m）。
        /// 尖角截面积 = W×H − (W−2t)×(H−2t)，再乘冷弯圆角修正（约 1.01）以贴近常用型材表（如 40×60×2 → 3.04）。
        /// </summary>
        private static double ComputeRectTubeWeightKgPerMeter(double widthMm, double heightMm, double wallThicknessMm)
        {
            double t = wallThicknessMm;
            if (widthMm <= 2 * t || heightMm <= 2 * t || t <= 0)
            {
                return 0;
            }

            double areaMm2 = widthMm * heightMm - (widthMm - 2 * t) * (heightMm - 2 * t);
            const double coldFormCornerFactor = 1.01;
            return areaMm2 * TubeQuoteSteelDensityGPerCm3 / 1000.0 * coldFormCornerFactor;
        }

        /// <summary>
        /// 方管报价：从零件名称（优先）或规格文本中解析壁厚（mm）。
        /// 壁厚规则：被 x/X/× 分隔的数字中 &lt; 10 的值，按出现顺序取最后一个。
        /// 例：40x40x4.75 → 4.75；40x60x2 → 2；20x20x1 → 1；40x80x3.0x6000 → 3.0；
        /// 镜向40x60x588方管4 → 无（40/60/588 均 ≥10，属截面+长度）→ null。
        /// 取不到返回 null，由调用方回退 <see cref="TubeQuoteDefaultWallThicknessMm"/>。
        /// </summary>
        private static double? TryParseTubeWallThicknessMm(string? partName, string? dimensionText)
        {
            double? fromName = PickLastXSeparatedNumberBelow10(partName);
            if (fromName.HasValue)
            {
                return fromName.Value;
            }

            return PickLastXSeparatedNumberBelow10(dimensionText);
        }

        /// <summary>在被 x/X/× 分隔的数字序列中，取最后一个小于 10 的数（作为方管壁厚）。</summary>
        private static double? PickLastXSeparatedNumberBelow10(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            double? found = null;
            foreach (Match run in Regex.Matches(text, @"\d+(?:\.\d+)?(?:\s*[xX×]\s*\d+(?:\.\d+)?)+"))
            {
                foreach (Match num in Regex.Matches(run.Value, @"\d+(?:\.\d+)?"))
                {
                    if (double.TryParse(num.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v < 10.0)
                    {
                        found = v;
                    }
                }
            }

            return found;
        }

        private static bool TryAppendTubeWholeMachineSheet(
            string excelPath,
            IReadOnlyList<TubeWholeMachineSection> sections,
            string assemblyDisplayName,
            out string? failureReason,
            int mainBomKindCount = 0,
            int mainBomTotalCount = 0)
        {
            failureReason = null;
            if (sections == null || sections.Count == 0 || string.IsNullOrWhiteSpace(excelPath) || !File.Exists(excelPath))
            {
                failureReason = sections == null || sections.Count == 0 ? "无方管整机数据。" : "Excel 文件不存在。";
                return false;
            }

            // 刚写完 BOM 的 .xlsx 立刻被本函数打开,容易被 Defender/索引器/Excel 预览短暂占用。
            // 这里对整段读改写流程加 5 次重试,线性退避 150/300/450/600/750ms。
            const int maxAttempts = 5;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    // 显式用 FileStream 读取并在 using 块退出时立即释放句柄，
                    // 避免 NPOI 内部保留文件句柄导致后续写出时撞锁
                    XSSFWorkbook wb;
                    using (var fsIn = new FileStream(excelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        wb = new XSSFWorkbook(fsIn);
                    }

                    ICellStyle centered = CreateBomExcelCenteredStyle(wb);
                    ICellStyle titleMerged = CreateBomExcelBoldCenteredStyle(wb, centered);

                    string sheetName = "整机";
                    var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int s = 0; s < wb.NumberOfSheets; s++)
                        usedNames.Add(wb.GetSheetName(s) ?? "");

                    sheetName = MakeUniqueExcelSheetName(sheetName, usedNames);
                    INpoiSheet sheet = wb.CreateSheet(sheetName);

                    const int colPartName = 0;
                    const int colQty = 1;
                    const int colDimension = 2;
                    const int colCategory = 3;
                    const int colWholeMachine = 4;
                    const int lastCol = colWholeMachine;

                    sheet.SetColumnWidth(colWholeMachine, 28 * 256);
                    sheet.SetColumnWidth(colPartName, 42 * 256);
                    sheet.SetColumnWidth(colQty, 10 * 256);
                    sheet.SetColumnWidth(colDimension, 24 * 256);
                    sheet.SetColumnWidth(colCategory, 10 * 256);

                    int excelRowIndex = 0;

                    // 标题行
                    IRow titleRow = sheet.CreateRow(excelRowIndex);
                    ICell titleCell = titleRow.CreateCell(0);
                    titleCell.SetCellValue($"方管整机分组 - {assemblyDisplayName}");
                    titleCell.CellStyle = titleMerged;
                    for (int c = 1; c <= lastCol; c++)
                        titleRow.CreateCell(c).CellStyle = titleMerged;
                    sheet.AddMergedRegion(new CellRangeAddress(excelRowIndex, excelRowIndex, 0, lastCol));
                    excelRowIndex++;

                    // 表头行
                    IRow headerRow = sheet.CreateRow(excelRowIndex);
                    string[] headers = { "零件号", "数量", "规格尺寸", "类别", "整机" };
                    for (int c = 0; c < headers.Length; c++)
                    {
                        ICell hc = headerRow.CreateCell(c);
                        hc.SetCellValue(headers[c]);
                        hc.CellStyle = titleMerged;
                    }
                    excelRowIndex++;

                    foreach (TubeWholeMachineSection section in sections)
                    {
                        if (section.Rows == null || section.Rows.Count == 0)
                            continue;

                        // 分组标题行
                        if (sections.Count > 1)
                        {
                            IRow groupHeaderRow = sheet.CreateRow(excelRowIndex);
                            ICell ghc = groupHeaderRow.CreateCell(0);
                            string machineLabel = string.IsNullOrEmpty(section.SectionTitle) ? "其它" : section.SectionTitle;
                            ghc.SetCellValue($"【{machineLabel}】");
                            ghc.CellStyle = titleMerged;
                            for (int c = 1; c <= lastCol; c++)
                                groupHeaderRow.CreateCell(c).CellStyle = titleMerged;
                            sheet.AddMergedRegion(new CellRangeAddress(excelRowIndex, excelRowIndex, 0, lastCol));
                            excelRowIndex++;
                        }

                        foreach (TubeWholeMachineRow row in section.Rows)
                        {
                            IRow dataRow = sheet.CreateRow(excelRowIndex);
                            dataRow.CreateCell(colPartName).SetCellValue(row.PartName);
                            dataRow.CreateCell(colQty).SetCellValue(row.Quantity);
                            dataRow.CreateCell(colDimension).SetCellValue(row.Dimension);
                            dataRow.CreateCell(colCategory).SetCellValue(row.Category);
                            dataRow.CreateCell(colWholeMachine).SetCellValue(
                                string.IsNullOrEmpty(section.SectionTitle) ? "" : section.SectionTitle);
                            for (int c = 0; c <= lastCol; c++)
                                dataRow.GetCell(c)!.CellStyle = centered;
                            excelRowIndex++;
                        }

                        // 本组合计行
                        IRow sumRow = sheet.CreateRow(excelRowIndex);
                        sumRow.CreateCell(colPartName).SetCellValue($"合计 {section.TubeKindCount} 种 {section.TotalTubeCount} 根");
                        sumRow.GetCell(colPartName)!.CellStyle = titleMerged;
                        for (int c = 1; c <= lastCol; c++)
                            sumRow.CreateCell(c).CellStyle = titleMerged;
                        sheet.AddMergedRegion(new CellRangeAddress(excelRowIndex, excelRowIndex, 0, lastCol));
                        excelRowIndex++;
                    }

                    // 总计行（多分组时输出汇总）
                    if (sections.Count > 1)
                    {
                        int totalKinds = sections.Sum(s => s.TubeKindCount);
                        int totalCount = sections.Sum(s => s.TotalTubeCount);
                        IRow grandSumRow = sheet.CreateRow(excelRowIndex);
                        grandSumRow.CreateCell(colPartName).SetCellValue($"总计 {totalKinds} 种 {totalCount} 根");
                        grandSumRow.GetCell(colPartName)!.CellStyle = titleMerged;
                        for (int c = 1; c <= lastCol; c++)
                            grandSumRow.CreateCell(c).CellStyle = titleMerged;
                        sheet.AddMergedRegion(new CellRangeAddress(excelRowIndex, excelRowIndex, 0, lastCol));
                        excelRowIndex++;
                    }

                    // 主 BOM 页面合计行
                    if (mainBomKindCount > 0 || mainBomTotalCount > 0)
                    {
                        INpoiSheet? bomSheet = wb.GetSheet("BOM");
                        if (bomSheet != null)
                        {
                            int bomLastRow = bomSheet.LastRowNum;
                            int bomSumRow0 = bomLastRow + 2;
                            IRow bomSumRow = bomSheet.CreateRow(bomSumRow0);
                            bomSumRow.CreateCell(0).SetCellValue($"合计 {mainBomKindCount} 种 {mainBomTotalCount} 根");
                            bomSumRow.GetCell(0)!.CellStyle = titleMerged;
                            for (int c = 1; c <= lastCol; c++)
                                bomSumRow.CreateCell(c).CellStyle = titleMerged;
                            bomSheet.AddMergedRegion(new CellRangeAddress(bomSumRow0, bomSumRow0, 0, lastCol));
                            Console.WriteLine($"主 BOM 合计行已写入: {mainBomKindCount} 种 {mainBomTotalCount} 根");
                        }
                    }

                    // 用独立 FileStream 写出，覆盖原文件
                    using (var outFs = new FileStream(excelPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        wb.Write(outFs, false);
                    }

                    wb.Close();
                    return true;
                }
                catch (IOException) when (attempt < maxAttempts)
                {
                    int delayMs = 150 * attempt;
                    Console.WriteLine($"方管整机 sheet 第 {attempt}/{maxAttempts} 次写入因文件占用失败,等待 {delayMs}ms 后重试");
                    Task.Delay(delayMs).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    failureReason = ex.Message;
                    Console.WriteLine($"方管整机 sheet 写入异常: {ex}");
                    return false;
                }
            }
            failureReason = $"方管整机 sheet 写入重试 {maxAttempts} 次后仍失败(文件可能被其他进程长期占用)";
            Console.WriteLine(failureReason);
            return false;
        }

        /// <summary>
        /// BOM 导出前补齐缩略图：库/磁盘已有且非全白则跳过；缺失或全白时优先 Shell GetJPGThumbnail（thumbcache），全白/失败再 SaveBMP；写入 part_thumbnails 与本地 PNG 目录。
        /// </summary>
        /// <returns>新生成的缩略图数量。</returns>
        private static int EnsureBomThumbnailsInDatabase(
            SldWorks swApp,
            IEnumerable<BomPartExportInfo> bomParts,
            string? assemblyPath)
        {
            if (swApp == null || bomParts == null || string.IsNullOrWhiteSpace(assemblyPath))
            {
                return 0;
            }

            int generated = 0;
            int skippedCached = 0;
            int skippedNoPath = 0;
            int failed = 0;
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string thumbDir;
            try
            {
                thumbDir = BomThumbnailPaths.GetOrCreateThumbnailDirectoryForAssembly(assemblyPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BOM缩略图] 创建缩略图目录失败: {ex.Message}");
                return 0;
            }

            foreach (BomPartExportInfo part in bomParts)
            {
                if (part == null)
                {
                    continue;
                }

                string partPath = part.PartPath?.Trim() ?? "";
                string partName = part.PartName?.Trim() ?? "";

                if (string.IsNullOrEmpty(partPath) || !File.Exists(partPath))
                {
                    if (string.IsNullOrEmpty(partPath))
                    {
                        skippedNoPath++;
                    }
                    continue;
                }

                if (!seenPaths.Add(partPath))
                {
                    continue;
                }

                string pngBase = SanitizeThumbnailBaseFileName(partName, partPath);
                string pngPath = Path.Combine(thumbDir, pngBase + ".png");

                try
                {
                    bool inDb = PartThumbnailStore.Shared.HasThumbnail(partName, partPath);
                    bool onDisk = File.Exists(pngPath) && new FileInfo(pngPath).Length > 0;
                    bool diskBlank = onDisk && IsBlankOrAllWhiteThumbnailFile(pngPath);
                    if (inDb && onDisk && !diskBlank)
                    {
                        skippedCached++;
                        continue;
                    }

                    if (diskBlank)
                    {
                        TryDeleteFileQuiet(pngPath);
                        onDisk = false;
                    }

                    if (inDb && !onDisk && TryWriteThumbnailPngFromDatabase(partName, partPath, pngPath))
                    {
                        if (!IsBlankOrAllWhiteThumbnailFile(pngPath))
                        {
                            skippedCached++;
                            continue;
                        }

                        TryDeleteFileQuiet(pngPath);
                    }

                    if (TryExportBomThumbnailToPng(swApp, part, partPath, pngPath))
                    {
                        generated++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.WriteLine($"[BOM缩略图] 生成异常: {partName} ({partPath}): {ex.Message}");
                }
            }

            if (generated > 0 || failed > 0)
            {
                Console.WriteLine(
                    $"[BOM缩略图] 补图完成：新生成 {generated}，缓存跳过 {skippedCached}，无路径跳过 {skippedNoPath}，失败 {failed}");
            }

            return generated;
        }
    }
}
