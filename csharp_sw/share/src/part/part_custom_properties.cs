using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>AI / 钣金流程：写入零件自定义属性「材料」「数量」，并可应用设计树材质（如 SUS201）。</summary>
    public static class PartCustomProperties
    {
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

        public static bool TrySetQuantity(
            ModelDoc2 partDoc,
            int quantity,
            out int appliedQuantity,
            out string? errorMessage)
        {
            appliedQuantity = quantity < 1 ? 1 : quantity;
            return TryWriteCustomInfoText(
                partDoc,
                "数量",
                appliedQuantity.ToString(CultureInfo.InvariantCulture),
                out errorMessage);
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
                if (!TryApplySus201DesignTreeMaterial(swApp, partDoc, out errorMessage))
                {
                    return false;
                }

                designTreeMaterialApplied = true;
                asm2bom.ComputeBomStylePartCategory(
                    partDoc,
                    null,
                    allowMaterialPropertyWrite: true,
                    Path.GetFileNameWithoutExtension(partDoc.GetPathName() ?? string.Empty));
                appliedMaterialCustomProperty = ReadMaterialCustomProperty(partDoc);
                return true;
            }

            if (!TryWriteCustomInfoText(partDoc, "材料", spec, out errorMessage))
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
                    string raw = partDoc.GetCustomInfoValue(scope, "材料")?.Trim() ?? string.Empty;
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
                    string raw = partDoc.GetCustomInfoValue(scope, "数量")?.Trim() ?? string.Empty;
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
            foreach (string materialName in Sus201MaterialNameCandidates)
            {
                foreach (string database in BuildSus201MaterialDatabaseCandidates(swApp, part))
                {
                    try
                    {
                        part.SetMaterialPropertyName2(configName, database, materialName);
                        string appliedName = part.GetMaterialPropertyName2(configName, out string appliedDb) ?? string.Empty;
                        if (IsSus201MaterialName(appliedName))
                        {
                            if (!string.IsNullOrWhiteSpace(appliedDb))
                            {
                                _cachedSus201MaterialDatabase = appliedDb.Trim();
                            }
                            else if (!string.IsNullOrWhiteSpace(database))
                            {
                                _cachedSus201MaterialDatabase = database.Trim();
                            }

                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"SetMaterialPropertyName2 失败 config={configName} db={database} mat={materialName}: {ex.Message}");
                    }
                }
            }

            errorMessage = "未在已注册材质库中找到 sus201，请确认材质库路径与材质名称。";
            return false;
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
