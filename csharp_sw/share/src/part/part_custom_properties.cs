using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>AI / 钣金流程：写入零件自定义属性「材料」「数量」「所属装配体」，并可应用设计树材质（如 SUS201）。</summary>
    public static class PartCustomProperties
    {
        public const string MaterialPropertyName = "材料";
        /// <summary>CNC 工程图（space 模板）：规格（圆柱件 Ø直径x长度，其余实体 GetBodyBox 并集规格如 10x20x30）。</summary>
        public const string MaterialSpecificationPropertyName = "材料规格";
        public const string QuantityPropertyName = "数量";
        public const string PartNamePropertyName = "名称";
        public const string BelongingAssemblyPropertyName = "所属装配体";
        /// <summary>多实体 newdrw 使用实体专属的材质/板厚属性，避免 $PRPSHEET 读取到其它实体的值。</summary>
        public const string BodyMaterialPropertyPrefix = "材料_";
        public const string BodyThicknessPropertyPrefix = "板厚_";

        private static readonly string[] Sus201MaterialNameCandidates =
        {
            "sus201",
            "SUS201",
            "SUS 201",
        };

        private static string? _cachedSus201MaterialDatabase;

        public static bool TryWriteCustomInfoText(
            ModelDoc2 model,
            string propertyName,
            string value,
            out string? errorMessage)
        {
            errorMessage = null;
            if (model == null)
            {
                errorMessage = "model 为 null";
                return false;
            }

            string name = propertyName?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                errorMessage = "属性名不能为空";
                return false;
            }

            try
            {
                model.DeleteCustomInfo2(string.Empty, name);
                bool ok = model.AddCustomInfo2(
                    name,
                    (int)swCustomInfoType_e.swCustomInfoText,
                    value ?? string.Empty);
                if (!ok)
                {
                    errorMessage = $"写入自定义属性「{name}」失败";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        /// <summary>返回实体专属材质属性名；名称经过 SolidWorks 自定义属性安全化处理。</summary>
        public static string GetBodyMaterialPropertyName(string? bodyName)
            => BuildBodyPropertyName(BodyMaterialPropertyPrefix, bodyName);

        /// <summary>返回实体专属板厚属性名；名称经过 SolidWorks 自定义属性安全化处理。</summary>
        public static string GetBodyThicknessPropertyName(string? bodyName)
            => BuildBodyPropertyName(BodyThicknessPropertyPrefix, bodyName);

        private static string BuildBodyPropertyName(string prefix, string? bodyName)
        {
            string raw = string.IsNullOrWhiteSpace(bodyName) ? "实体" : bodyName.Trim();
            char[] invalid = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            foreach (char ch in invalid)
            {
                raw = raw.Replace(ch, '_');
            }

            raw = raw.Trim();
            if (raw.Length == 0)
            {
                raw = "实体";
            }

            const int maxBodyTokenLength = 80;
            if (raw.Length > maxBodyTokenLength)
            {
                raw = raw.Substring(0, maxBodyTokenLength);
            }

            return prefix + raw;
        }

        /// <summary>
        /// 写入配置级自定义属性（<see cref="AddCustomInfo3"/>），供 $PRPSHEET 按视图配置读取。
        /// <paramref name="configurationName"/> 为空时回退到文档级 <see cref="TryWriteCustomInfoText"/>。
        /// </summary>
        public static bool TryWriteCustomInfoTextForConfiguration(
            ModelDoc2 model,
            string configurationName,
            string propertyName,
            string value,
            out string? errorMessage)
        {
            errorMessage = null;
            if (model == null)
            {
                errorMessage = "model 为 null";
                return false;
            }

            string name = propertyName?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                errorMessage = "属性名不能为空";
                return false;
            }

            string cfg = configurationName?.Trim() ?? string.Empty;
            if (cfg.Length == 0)
            {
                return TryWriteCustomInfoText(model, name, value, out errorMessage);
            }

            try
            {
                model.DeleteCustomInfo2(cfg, name);
                bool ok = model.AddCustomInfo3(
                    cfg,
                    name,
                    (int)swCustomInfoType_e.swCustomInfoText,
                    value ?? string.Empty);
                if (!ok)
                {
                    errorMessage = $"写入配置级自定义属性「{name}」(配置={cfg}) 失败";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static bool TrySetQuantity(
            ModelDoc2 partDoc,
            int quantity,
            out int appliedQuantity,
            out string? errorMessage)
        {
            appliedQuantity = quantity < 1 ? 1 : quantity;
            return TryWriteCustomInfoText(
                partDoc,
                QuantityPropertyName,
                appliedQuantity.ToString(CultureInfo.InvariantCulture),
                out errorMessage);
        }

        public static bool TrySetBelongingAssembly(
            ModelDoc2 partDoc,
            string assemblyPath,
            out string? errorMessage)
        {
            errorMessage = null;
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                errorMessage = "不是零件文档";
                return false;
            }

            string assemblyName = NormalizeAssemblyPropertyValue(assemblyPath);
            if (assemblyName.Length == 0)
            {
                errorMessage = "assemblyPath 不能为空";
                return false;
            }

            return TryWriteCustomInfoText(partDoc, BelongingAssemblyPropertyName, assemblyName, out errorMessage);
        }

        /// <summary>将「所属装配体」写入工程图自定义属性（装配体工程图 1008 等）。</summary>
        public static void SyncBelongingAssemblyToDrawing(
            ModelDoc2 drawingDoc,
            string? assemblyPathFallback)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            string assemblyName = NormalizeAssemblyPropertyValue(assemblyPathFallback);
            if (assemblyName.Length == 0)
            {
                return;
            }

            TryWriteCustomInfoText(drawingDoc, BelongingAssemblyPropertyName, assemblyName, out _);
            TrySavePartSilent(drawingDoc, out string? saveWarn);
            if (!string.IsNullOrWhiteSpace(saveWarn))
            {
                Console.WriteLine($"工程图所属装配体同步后保存: {saveWarn}");
            }
        }

        /// <summary>
        /// 批量导出工程图：用 BOM 数量与装配体名称直接写入工程图，不打开零件。
        /// 材料优先用 <paramref name="material"/>；否则在工程图已加载引用模型时只读「材料」。
        /// </summary>
        public static void SyncDrawingCustomPropertiesForBatchExport(
            ModelDoc2 drawingDoc,
            string? assemblyPathFallback,
            int quantity,
            string? material = null)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            string materialValue = (material ?? string.Empty).Trim();
            if (materialValue.Length == 0
                && drw2dwg.TryGetReferencedDocument(drawingDoc, out ModelDoc2 refDoc))
            {
                materialValue = ReadMaterialCustomProperty(refDoc);
            }

            if (materialValue.Length > 0)
            {
                TryWriteCustomInfoText(drawingDoc, MaterialPropertyName, materialValue, out _);
            }

            string assemblyName = NormalizeAssemblyPropertyValue(assemblyPathFallback);
            if (assemblyName.Length > 0)
            {
                TryWriteCustomInfoText(drawingDoc, BelongingAssemblyPropertyName, assemblyName, out _);
            }

            int qty = quantity > 0 ? quantity : 1;
            TryWriteCustomInfoText(
                drawingDoc,
                QuantityPropertyName,
                qty.ToString(CultureInfo.InvariantCulture),
                out _);

            TrySavePartSilent(drawingDoc, out string? saveWarn);
            if (!string.IsNullOrWhiteSpace(saveWarn))
            {
                Console.WriteLine($"工程图属性同步后保存: {saveWarn}");
            }
        }

        /// <summary>
        /// CNC 工程图：将零件规格写入工程图「材料规格」自定义属性。
        /// 圆柱件用 Ø直径x长度；其余用实体 GetBodyBox 并集规格（如 10x20x30）。
        /// </summary>
        public static void SyncMaterialSpecificationToDrawing(ModelDoc2 partDoc, ModelDoc2 drawingDoc)
        {
            if (partDoc == null || drawingDoc == null
                || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            string spec = PartDimensionHelper.TryFormatCylinderSpecDisplay((PartDoc)partDoc, out string cylinderSpec)
                ? cylinderSpec
                : asm2bom.FormatPartSolidBodiesUnionBoxDisplay((PartDoc)partDoc);
            if (spec.Length == 0)
            {
                return;
            }

            TryWriteCustomInfoText(drawingDoc, MaterialSpecificationPropertyName, spec, out _);
        }

        /// <summary>
        /// 将零件文档的「材料」「所属装配体」「数量」同步到工程图文档自定义属性（newdrw 出图用）。
        /// 数量不读零件旧属性为准：<paramref name="quantityOverride"/> 优先，其次最近 BOM 缓存，最后回退零件「数量」属性。
        /// </summary>
        public static void SyncPartCustomPropertiesToDrawing(
            ModelDoc2 partDoc,
            ModelDoc2 drawingDoc,
            string? assemblyPathFallback = null,
            string? materialOverride = null,
            int? quantityOverride = null)
        {
            if (partDoc == null || drawingDoc == null
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            string material = (materialOverride ?? string.Empty).Trim();
            if (material.Length == 0)
            {
                material = ReadMaterialCustomProperty(partDoc);
            }

            if (material.Length > 0)
            {
                TryWriteCustomInfoText(drawingDoc, MaterialPropertyName, material, out _);
            }

            string assemblyName = assemblyPathFallback != null
                ? NormalizeAssemblyPropertyValue(assemblyPathFallback)
                : NormalizeAssemblyPropertyValue(ReadBelongingAssemblyCustomProperty(partDoc));
            TryWriteCustomInfoText(drawingDoc, BelongingAssemblyPropertyName, assemblyName, out _);

            int quantity = ResolveQuantityForDrawing(partDoc, quantityOverride);
            TryWriteCustomInfoText(
                drawingDoc,
                QuantityPropertyName,
                quantity.ToString(CultureInfo.InvariantCulture),
                out _);

            string partName = ReadPartNameCustomProperty(partDoc);
            if (partName.Length > 0)
            {
                TryWriteCustomInfoText(drawingDoc, PartNamePropertyName, partName, out _);
            }
        }

        /// <summary>
        /// 出图数量解析（只读零件，不往零件文档写数量）：
        /// <paramref name="quantityOverride"/> 优先，其次最近 BOM 缓存（按零件路径/名称），最后回退零件「数量」自定义属性。
        /// </summary>
        public static int ResolveQuantityForDrawing(ModelDoc2 partDoc, int? quantityOverride = null)
        {
            if (quantityOverride.HasValue && quantityOverride.Value > 0)
            {
                return quantityOverride.Value;
            }

            string partPath = string.Empty;
            try
            {
                partPath = partDoc?.GetPathName()?.Trim() ?? string.Empty;
            }
            catch
            {
                // ignore
            }

            string partName = partPath.Length > 0 ? Path.GetFileNameWithoutExtension(partPath) : string.Empty;
            if (asm2bom.TryGetCachedBomQuantityForPartPath(partPath, partName, out int bomQty) && bomQty > 0)
            {
                return bomQty;
            }

            return ReadQuantityCustomProperty(partDoc);
        }

        /// <summary>把解析出的数量写入工程图「数量」自定义属性（不写零件文档），供 $PRP:"数量" 信息表/注释读取。</summary>
        public static void SyncQuantityToDrawing(ModelDoc2 partDoc, ModelDoc2 drawingDoc, int? quantityOverride = null)
        {
            if (partDoc == null || drawingDoc == null
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            int quantity = ResolveQuantityForDrawing(partDoc, quantityOverride);
            TryWriteCustomInfoText(
                drawingDoc,
                QuantityPropertyName,
                quantity.ToString(CultureInfo.InvariantCulture),
                out _);
        }

        /// <summary>
        /// 设置零件材质：<c>201</c>/<c>SUS201</c> 写设计树 sus201 并同步「材料」自定义属性；
        /// 其它文本直接写入「材料」自定义属性（如 <c>SUS 2.00</c>、<c>SPPC 3.00</c>）。
        /// </summary>
        public static bool TrySetMaterial(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string materialSpec,
            out string appliedMaterialCustomProperty,
            out bool designTreeMaterialApplied,
            out string? errorMessage)
        {
            appliedMaterialCustomProperty = string.Empty;
            designTreeMaterialApplied = false;
            errorMessage = null;

            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                errorMessage = "不是零件文档";
                return false;
            }

            string spec = NormalizeMaterialSpec(materialSpec);
            if (spec.Length == 0)
            {
                errorMessage = "material 不能为空";
                return false;
            }

            if (IsSus201MaterialSpec(spec))
            {
                if (!TryApplySus201DesignTreeMaterial(swApp, partDoc, out string? designTreeError))
                {
                    appliedMaterialCustomProperty = "SUS201";
                    errorMessage = null;
                    Debug.WriteLine($"SUS201 设计树材质未创建，继续出图但不写零件自定义属性：{designTreeError}");
                    return true;
                }

                designTreeMaterialApplied = true;
                appliedMaterialCustomProperty = "SUS201";
                return true;
            }

            if (!TryWriteCustomInfoText(partDoc, MaterialPropertyName, spec, out errorMessage))
            {
                return false;
            }

            appliedMaterialCustomProperty = spec;
            return true;
        }

        public static bool TrySavePartSilent(ModelDoc2 partDoc, out string? warningMessage)
        {
            warningMessage = null;
            if (partDoc == null)
            {
                return false;
            }

            try
            {
                int errors = 0;
                int warnings = 0;
                bool saved = partDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
                if (!saved)
                {
                    warningMessage = $"保存失败（errors={errors}, warnings={warnings}）";
                    return false;
                }

                if (warnings != 0)
                {
                    warningMessage = $"已保存，warnings={warnings}";
                }

                return true;
            }
            catch (Exception ex)
            {
                warningMessage = ex.Message;
                return false;
            }
        }

        public static string ReadMaterialCustomProperty(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return string.Empty;
            }

            foreach (string scope in new[] { string.Empty, "Default" })
            {
                try
                {
                    string raw = partDoc.GetCustomInfoValue(scope, MaterialPropertyName)?.Trim() ?? string.Empty;
                    if (raw.Length > 0)
                    {
                        return raw;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return string.Empty;
        }

        public static int ReadQuantityCustomProperty(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return 1;
            }

            foreach (string scope in new[] { string.Empty, "Default" })
            {
                try
                {
                    string raw = partDoc.GetCustomInfoValue(scope, QuantityPropertyName)?.Trim() ?? string.Empty;
                    if (int.TryParse(raw, out int qty) && qty > 0)
                    {
                        return qty;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return 1;
        }

        public static string ReadPartNameCustomProperty(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return string.Empty;
            }

            foreach (string scope in new[] { string.Empty, "Default" })
            {
                try
                {
                    string raw = partDoc.GetCustomInfoValue(scope, PartNamePropertyName)?.Trim() ?? string.Empty;
                    if (raw.Length > 0)
                    {
                        return raw;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            string path = partDoc.GetPathName()?.Trim() ?? string.Empty;
            if (path.Length > 0)
            {
                return Path.GetFileNameWithoutExtension(path);
            }

            return partDoc.GetTitle()?.Trim() ?? string.Empty;
        }

        public static string ReadBelongingAssemblyCustomProperty(ModelDoc2 partDoc)
        {
            if (partDoc == null)
            {
                return string.Empty;
            }

            foreach (string scope in new[] { string.Empty, "Default" })
            {
                try
                {
                    string raw = partDoc.GetCustomInfoValue(scope, BelongingAssemblyPropertyName)?.Trim() ?? string.Empty;
                    if (raw.Length > 0)
                    {
                        return raw;
                    }
                }
                catch
                {
                    // ignore
                }
            }

            return string.Empty;
        }

        /// <summary>自定义属性「所属装配体」只存装配体名称，不带磁盘绝对路径。</summary>
        private static string NormalizeAssemblyPropertyValue(string? assemblyPathOrName)
        {
            string trimmed = (assemblyPathOrName ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                string name = Path.GetFileNameWithoutExtension(trimmed);
                return string.IsNullOrWhiteSpace(name) ? trimmed : name;
            }
            catch
            {
                return trimmed;
            }
        }

        private static string NormalizeMaterialSpec(string raw)
        {
            string s = (raw ?? string.Empty).Trim();
            if (s.StartsWith("材料", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(2).Trim();
            }

            return s;
        }

        private static bool IsSus201MaterialSpec(string spec)
        {
            string normalized = spec.Replace(" ", string.Empty).Replace("-", string.Empty);
            return normalized.Equals("201", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("sus201", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("不锈钢201", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryApplySus201DesignTreeMaterial(
            SldWorks? swApp,
            ModelDoc2 partDoc,
            out string? errorMessage)
        {
            errorMessage = null;
            if (swApp == null)
            {
                errorMessage = "SolidWorks 未连接";
                return false;
            }

            var part = (PartDoc)partDoc;
            foreach (string configName in GetPartConfigurationNames(partDoc))
            {
                if (!TryApplySus201MaterialForConfig(swApp, part, configName, out string? configError))
                {
                    errorMessage = $"配置「{configName}」: {configError ?? "无法应用 sus201"}";
                    return false;
                }
            }

            return true;
        }

        private static string[] GetPartConfigurationNames(ModelDoc2 partDoc)
        {
            object[]? namesObj = partDoc.GetConfigurationNames() as object[];
            if (namesObj == null || namesObj.Length == 0)
            {
                return new[] { "Default" };
            }

            return namesObj
                .Select(static o => o?.ToString()?.Trim() ?? string.Empty)
                .Where(static n => n.Length > 0)
                .ToArray();
        }

        private static bool TryApplySus201MaterialForConfig(
            SldWorks swApp,
            PartDoc part,
            string configName,
            out string? errorMessage)
        {
            errorMessage = null;

            foreach (string database in BuildSus201MaterialDatabaseCandidates(swApp, part))
            {
                foreach (string materialName in Sus201MaterialNameCandidates)
                {
                    try
                    {
                        part.SetMaterialPropertyName2(configName, database, materialName);
                        string appliedName = part.GetMaterialPropertyName2(configName, out string appliedDb) ?? string.Empty;
                        if (IsSus201MaterialName(appliedName))
                        {
                            _cachedSus201MaterialDatabase = string.IsNullOrWhiteSpace(appliedDb)
                                ? database
                                : appliedDb.Trim();
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"复用已有 SUS201 材质失败 config={configName} db={database} mat={materialName}: {ex.Message}");
                    }
                }
            }

            if (TryCreateSus201MaterialDatabase(swApp, part, out string? generatedDatabase, out string? generationError))
            {
                try
                {
                    string generatedDirectory = Path.GetDirectoryName(generatedDatabase) ?? string.Empty;
                    if (generatedDirectory.Length > 0)
                    {
                        swApp.SetUserPreferenceStringValue(
                            (int)swUserPreferenceStringValue_e.swFileLocationsMaterialDatabases,
                            generatedDirectory);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"注册自动生成材质库目录失败: {ex.Message}");
                }

                foreach (string materialName in Sus201MaterialNameCandidates)
                {
                    try
                    {
                        part.SetMaterialPropertyName2(configName, generatedDatabase, materialName);
                        string appliedName = part.GetMaterialPropertyName2(configName, out string appliedDb) ?? string.Empty;
                        if (IsSus201MaterialName(appliedName))
                        {
                            _cachedSus201MaterialDatabase = string.IsNullOrWhiteSpace(appliedDb)
                                ? generatedDatabase
                                : appliedDb.Trim();
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"应用自动生成的 SUS201 材质失败 config={configName}: {ex.Message}");
                    }
                }
            }

            errorMessage = string.IsNullOrWhiteSpace(generationError)
                ? "现有材质库中未找到目标材质，且自动生成 SUS201 材质失败。"
                : $"现有材质库中未找到目标材质，自动生成 SUS201 材质失败：{generationError}";
            return false;
        }

        private static bool TryCreateSus201MaterialDatabase(
            SldWorks swApp,
            PartDoc part,
            out string? databasePath,
            out string? errorMessage)
        {
            databasePath = null;
            errorMessage = null;
            try
            {
                string root = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
                string directory = Path.Combine(root, "SolidWorks", "GeneratedMaterials");
                Directory.CreateDirectory(directory);
                databasePath = Path.Combine(directory, "Custom SUS201 Materials.sldmat");

                string? sourcePath = BuildSus201MaterialDatabaseCandidates(swApp, part)
                    .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path));
                XDocument document;
                if (!string.IsNullOrWhiteSpace(sourcePath))
                {
                    document = XDocument.Load(sourcePath, LoadOptions.PreserveWhitespace);
                    XElement? sourceMaterial = document
                        .Descendants()
                        .FirstOrDefault(element => string.Equals(element.Name.LocalName, "material", StringComparison.OrdinalIgnoreCase));
                    if (sourceMaterial == null)
                    {
                        throw new InvalidDataException("源材质库没有可复制的 material 节点");
                    }

                    XElement? classification = document
                        .Descendants()
                        .FirstOrDefault(element => string.Equals(element.Name.LocalName, "classification", StringComparison.OrdinalIgnoreCase));
                    if (classification == null)
                    {
                        throw new InvalidDataException("源材质库没有 classification 节点");
                    }

                    XElement generatedMaterial = new XElement(sourceMaterial);
                    generatedMaterial.SetAttributeValue("name", "sus201");
                    generatedMaterial.SetAttributeValue("matid", "SUS201");
                    classification.Add(generatedMaterial);
                }
                else
                {
                    XNamespace ns = "http://www.solidworks.com/sldmaterials";
                    document = new XDocument(
                        new XElement(ns + "materials",
                            new XElement(ns + "classification",
                                new XAttribute("name", "Steel"),
                                new XElement(ns + "material",
                                    new XAttribute("name", "sus201"),
                                    new XAttribute("matid", "SUS201")))));
                }

                document.Save(databasePath, SaveOptions.DisableFormatting);
                _cachedSus201MaterialDatabase = databasePath;
                return true;
            }
            catch (Exception ex)
            {
                databasePath = null;
                errorMessage = ex.Message;
                return false;
            }
        }

        private static List<string> BuildSus201MaterialDatabaseCandidates(SldWorks swApp, PartDoc part)
        {
            var databases = new List<string>();

            void AddDatabase(string? database)
            {
                string trimmed = database?.Trim() ?? string.Empty;
                if (databases.Exists(d => string.Equals(d, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                databases.Add(trimmed);
            }

            AddDatabase(_cachedSus201MaterialDatabase);
            part.GetMaterialPropertyName2("Default", out string existingDb);
            AddDatabase(existingDb);

            object[]? registeredDbs = swApp.GetMaterialDatabases() as object[];
            if (registeredDbs != null)
            {
                foreach (object dbObj in registeredDbs)
                {
                    AddDatabase(dbObj?.ToString());
                }
            }

            AddDatabase("solidworks materials.sldmat");
            AddDatabase(string.Empty);
            return databases;
        }

        private static bool IsSus201MaterialName(string materialName)
        {
            if (string.IsNullOrWhiteSpace(materialName))
            {
                return false;
            }

            string normalized = materialName.Trim().Replace(" ", string.Empty);
            return normalized.Equals("sus201", StringComparison.OrdinalIgnoreCase);
        }
    }
}
