using System;

using System.Collections.Generic;

using System.Diagnostics;

using System.IO;

using System.Linq;

using SolidWorks.Interop.sldworks;

using SolidWorks.Interop.swconst;

using tools;



namespace SolidWorksAddinStudy.Services

{

    public sealed class PartTopologyRegistrationResult

    {

        public bool Success { get; set; }

        public string Message { get; set; } = "";

        public string PartPath { get; set; } = "";

        public string PartName { get; set; } = "";

        public int BodyCount { get; set; }

        /// <summary>多实体注册时的目标实体名（Body.Name）。</summary>
        public string? BodyName { get; set; }

        /// <summary>功能构件类型（配合模板 / WL 分类用）。</summary>

        public string? PartCategoryType { get; set; }

        /// <summary>同 <see cref="PartCategoryType"/>。</summary>

        public string? FunctionalComponentType { get; set; }

        /// <summary>基础型材：方管 / 钣金件 / 机加件。</summary>

        public string? BaseProfileType { get; set; }

        public double BboxLengthMm { get; set; }

        public double BboxWidthMm { get; set; }

        public double BboxHeightMm { get; set; }

    }



    /// <summary>

    /// 将零件注册到 topology_labels.db，分别写入「功能构件」与「基础型材」标注。

    /// </summary>

    public static class TopologyPartRegistrationService

    {

        public static bool TryRegisterPartByPath(

            SldWorks swApp,

            string partPath,

            string? functionalComponentType,

            string? baseProfileType,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            result = new PartTopologyRegistrationResult { PartPath = partPath?.Trim() ?? "" };

            errorMessage = null;



            if (swApp == null)

            {

                errorMessage = "SolidWorks 未连接";

                return false;

            }



            string path = partPath?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))

            {

                errorMessage = $"零件文件不存在：{path}";

                return false;

            }



            ModelDoc2? partDoc = null;

            bool openedHere = false;

            string titleBefore = "";



            try

            {

                partDoc = FindOpenPartDoc(swApp, path);

                if (partDoc == null)

                {

                    int errors = 0;

                    int warnings = 0;

                    partDoc = swApp.OpenDoc6(

                        path,

                        (int)swDocumentTypes_e.swDocPART,

                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,

                        "",

                        ref errors,

                        ref warnings) as ModelDoc2;

                    openedHere = partDoc != null;

                }



                if (partDoc == null)

                {

                    errorMessage = $"无法打开零件：{path}";

                    return false;

                }



                titleBefore = partDoc.GetTitle()?.Trim() ?? "";



                if (!TryRegisterPartDocument(

                        swApp,

                        partDoc,

                        path,

                        functionalComponentType,

                        baseProfileType,

                        labelNote,

                        out result,

                        out errorMessage))

                {

                    return false;

                }



                return true;

            }

            catch (Exception ex)

            {

                errorMessage = ex.Message;

                return false;

            }

            finally

            {

                if (openedHere && partDoc != null)

                {

                    try

                    {

                        string closeKey = string.IsNullOrWhiteSpace(titleBefore) ? partDoc.GetTitle() : titleBefore;

                        if (!string.IsNullOrWhiteSpace(closeKey))

                        {

                            swApp.CloseDoc(closeKey);

                        }

                    }

                    catch (Exception ex)

                    {

                        Debug.WriteLine($"TopologyPartRegistrationService.CloseDoc: {ex.Message}");

                    }

                }

            }

        }



        /// <summary>仅绑定功能构件（兼容旧 API；基础型材按 BOM 自动推断）。</summary>

        public static bool TryRegisterPartByPath(

            SldWorks swApp,

            string partPath,

            string? categoryName,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            return TryRegisterPartByPath(

                swApp,

                partPath,

                categoryName,

                null,

                labelNote,

                out result,

                out errorMessage);

        }



        public static bool TryRegisterPartDocument(

            ModelDoc2 partDoc,

            string partPath,

            string? functionalComponentType,

            string? baseProfileType,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            return TryRegisterPartDocument(null, partDoc, partPath, functionalComponentType, baseProfileType, labelNote, out result, out errorMessage);

        }



        public static bool TryRegisterPartDocument(

            SldWorks? swApp,

            ModelDoc2 partDoc,

            string partPath,

            string? functionalComponentType,

            string? baseProfileType,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage,

            string? targetBodyName = null,

            Component2? targetComponent = null)

        {

            result = new PartTopologyRegistrationResult();

            errorMessage = null;



            if (partDoc == null)

            {

                errorMessage = "零件文档为空";

                return false;

            }



            if (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)

            {

                errorMessage = "目标不是零件文档";

                return false;

            }



            string path = TopologyDatabase.NormalizeTopologyFilePath(
                partPath?.Trim() ?? partDoc.GetPathName()?.Trim() ?? "");

            if (string.IsNullOrWhiteSpace(path))

            {

                errorMessage = "零件尚未保存";

                return false;

            }



            string? resolvedBodyName = targetBodyName?.Trim();

            if (string.IsNullOrEmpty(resolvedBodyName) && asm2bom.CountSolidBodies(partDoc) == 1)

            {

                resolvedBodyName = asm2bom.TryGetSingleSolidBodyName(partDoc);

            }



            List<BodyGraph> allGraphs = FaceGraphBuilder.BuildGraphs(partDoc);

            if (allGraphs == null || allGraphs.Count == 0)

            {

                errorMessage = "无法构建零件拓扑图";

                return false;

            }



            List<BodyGraph> graphs = allGraphs;

            if (!string.IsNullOrEmpty(resolvedBodyName))

            {

                graphs = FilterBodyGraphsByName(allGraphs, resolvedBodyName);

                if (graphs.Count == 0)

                {

                    errorMessage = $"未找到实体「{resolvedBodyName}」的拓扑图";

                    return false;

                }

            }

            else if (asm2bom.CountSolidBodies(partDoc) > 1)

            {

                errorMessage = "多实体零件请选中具体实体（面）后再注册拓扑";

                return false;

            }



            TopologyLabeler.Initialize();

            TopologyDatabase? db = TopologyLabeler.GetDatabase();

            if (db == null)

            {

                errorMessage = "拓扑数据库未初始化";

                return false;

            }



            string partName = partDoc.GetTitle()?.Trim() ?? Path.GetFileNameWithoutExtension(path);

            List<int> bodyIds = db.UpsertPartWithBodies(partName, path, graphs);



            string? normalizedFunctional = NormalizeFunctionalComponent(functionalComponentType);

            string? normalizedBase = NormalizeBaseProfile(baseProfileType, partDoc, swApp, targetComponent, resolvedBodyName);



            if (!string.IsNullOrWhiteSpace(normalizedFunctional))

            {

                foreach (int bodyId in bodyIds)

                {

                    db.AddLabel(bodyId, TopologyPartTaxonomy.FunctionalComponentLabelKey, normalizedFunctional, 1.0, labelNote);

                }

            }



            if (!string.IsNullOrWhiteSpace(normalizedBase))

            {

                foreach (int bodyId in bodyIds)

                {

                    db.AddLabel(bodyId, TopologyPartTaxonomy.BaseProfileLabelKey, normalizedBase, 1.0, labelNote);

                    db.AddLabel(bodyId, TopologyPartTaxonomy.LegacyPartCategoryLabelKey, normalizedBase, 1.0, labelNote);

                }



                if (string.IsNullOrEmpty(resolvedBodyName) || asm2bom.CountSolidBodies(partDoc) <= 1)

                {

                    asm2bom.TryWritePartDocumentCategoryCustomProperty(partDoc, normalizedBase);

                    TrySavePartSilent(partDoc);

                }

            }



            TryGetPartBoxMm(partDoc, out double lengthMm, out double widthMm, out double heightMm);



            int? partId = db.TryGetPartIdByNameAndPath(partName, path);

            if (partId != null)

            {

                TryCaptureAndSavePartThumbnail(swApp, partDoc, path, db, partId.Value, resolvedBodyName);

            }



            string? storedFunctional = !string.IsNullOrEmpty(resolvedBodyName)

                ? db.TryGetUserLabelValueForBody(partName, path, resolvedBodyName, TopologyPartTaxonomy.FunctionalComponentLabelKey)

                : db.TryGetUserFunctionalComponentType(partName, path);

            string? storedBase = !string.IsNullOrEmpty(resolvedBodyName)

                ? db.TryGetUserBaseProfileTypeForBody(partName, path, resolvedBodyName)

                : db.TryGetUserBaseProfileType(partName, path);



            string successMessage = BuildSuccessMessage(partName, bodyIds.Count, storedFunctional, storedBase, resolvedBodyName);

            // BOM / QueryCategory 依赖拓扑名称向量库；基础型材优先，否则写入功能构件名供语义匹配
            string? vectorLabel = !string.IsNullOrWhiteSpace(storedBase) ? storedBase : storedFunctional;
            string vectorMsg = string.Empty;
            if (!string.IsNullOrWhiteSpace(vectorLabel)
                && TopologyPartVectorStore.TryMarkByFilePath(
                    path,
                    !string.IsNullOrWhiteSpace(storedBase)
                        ? TopologyPartTaxonomy.BaseProfileLabelKey
                        : TopologyPartTaxonomy.FunctionalComponentLabelKey,
                    vectorLabel,
                    out vectorMsg))
            {
                successMessage += System.Environment.NewLine + vectorMsg;
            }
            else if (!string.IsNullOrWhiteSpace(vectorLabel))
            {
                successMessage += System.Environment.NewLine
                    + (string.IsNullOrWhiteSpace(vectorMsg) ? "向量库写入失败或无需写入" : $"向量库写入失败：{vectorMsg}");
            }

            result = new PartTopologyRegistrationResult

            {

                Success = true,

                Message = successMessage,

                PartPath = path,

                PartName = partName,

                BodyCount = bodyIds.Count,

                BodyName = resolvedBodyName,

                PartCategoryType = storedFunctional,

                FunctionalComponentType = storedFunctional,

                BaseProfileType = storedBase,

                BboxLengthMm = lengthMm,

                BboxWidthMm = widthMm,

                BboxHeightMm = heightMm

            };

            return true;

        }



        public static bool TryRegisterBaseProfileOnly(

            ModelDoc2 partDoc,

            string baseProfileType,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            return TryRegisterPartDocument(null, partDoc, partDoc.GetPathName(), null, baseProfileType, labelNote, out result, out errorMessage);

        }



        public static List<string> ListKnownFunctionalComponentTypes()

        {

            TopologyLabeler.Initialize();

            TopologyDatabase? db = TopologyLabeler.GetDatabase();

            return db?.ListDistinctFunctionalComponentValues() ?? new List<string>();

        }



        public static List<string> ListKnownPartCategoryTypes()

        {

            return ListKnownFunctionalComponentTypes();

        }



        public static List<TopologyPartCategorySummary> ListPartCategorySummaries()

        {

            TopologyLabeler.Initialize();

            TopologyDatabase? db = TopologyLabeler.GetDatabase();

            return db?.ListFunctionalComponentSummaries() ?? new List<TopologyPartCategorySummary>();

        }



        public static List<TopologyRegisteredPartSummary> ListRegisteredParts()

        {

            TopologyLabeler.Initialize();

            TopologyDatabase? db = TopologyLabeler.GetDatabase();

            return db?.ListRegisteredParts() ?? new List<TopologyRegisteredPartSummary>();

        }



        public static string? TryInferBaseProfileFromPart(SldWorks? swApp, ModelDoc2 partDoc)

        {

            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)

            {

                return null;

            }



            if (asm2bom.CountSolidBodies(partDoc) > 1)

            {

                return null;

            }



            try

            {

                asm2bom.BomPartCategoryResolution bom = asm2bom.ComputeBomStylePartCategory(
                    partDoc,
                    null,
                    allowMaterialPropertyWrite: false);

                return TopologyPartTaxonomy.TryMapBomCategoryToBaseProfile(bom.Category);

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TryInferBaseProfileFromPart: {ex.Message}");

                return null;

            }

        }



        /// <summary>多实体零件：按指定 body 推断基础型材（钣金/机加/方管/其他）。</summary>

        public static string? TryInferBaseProfileFromBody(

            SldWorks? swApp,

            ModelDoc2 partDoc,

            Component2? targetComponent,

            string bodyName)

        {

            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART

                || string.IsNullOrWhiteSpace(bodyName))

            {

                return null;

            }



            try

            {

                string entityCategory = asm2bom.ComputeBomStyleEntityCategory(partDoc, targetComponent, bodyName);

                return TopologyPartTaxonomy.TryMapBomCategoryToBaseProfile(entityCategory);

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TryInferBaseProfileFromBody: {ex.Message}");

                return null;

            }

        }



        public static bool TryRegisterContextPartWithCategory(

            SldWorks swApp,

            ModelDoc2 partDoc,

            string functionalComponentType,

            string? baseProfileType,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            if (swApp == null)

            {

                result = new PartTopologyRegistrationResult();

                errorMessage = "SolidWorks 未连接";

                return false;

            }



            string path = partDoc?.GetPathName()?.Trim() ?? "";

            return TryRegisterPartDocument(

                swApp,

                partDoc,

                path,

                functionalComponentType,

                baseProfileType,

                labelNote,

                out result,

                out errorMessage,

                targetBodyName: null,

                targetComponent: null);

        }



        public static bool TryRegisterContextPartWithCategory(

            SldWorks swApp,

            ModelDoc2 partDoc,

            string functionalComponentType,

            string? baseProfileType,

            string labelNote,

            string? targetBodyName,

            Component2? targetComponent,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            if (swApp == null)

            {

                result = new PartTopologyRegistrationResult();

                errorMessage = "SolidWorks 未连接";

                return false;

            }



            string path = partDoc?.GetPathName()?.Trim() ?? "";

            return TryRegisterPartDocument(

                swApp,

                partDoc,

                path,

                functionalComponentType,

                baseProfileType,

                labelNote,

                out result,

                out errorMessage,

                targetBodyName,

                targetComponent);

        }



        public static bool TryRegisterContextPartWithCategory(

            SldWorks swApp,

            ModelDoc2 partDoc,

            string categoryName,

            string labelNote,

            out PartTopologyRegistrationResult result,

            out string? errorMessage)

        {

            return TryRegisterContextPartWithCategory(swApp, partDoc, categoryName, null, labelNote, out result, out errorMessage);

        }



        private static string? NormalizeFunctionalComponent(string? value)

        {

            if (string.IsNullOrWhiteSpace(value))

            {

                return null;

            }



            string trimmed = value.Trim();

            if (TopologyPartTaxonomy.IsBaseProfile(trimmed))

            {

                return null;

            }



            return trimmed;

        }



        private static string? NormalizeBaseProfile(

            string? value,

            ModelDoc2 partDoc,

            SldWorks? swApp,

            Component2? targetComponent = null,

            string? targetBodyName = null)

        {

            if (!string.IsNullOrWhiteSpace(value))

            {

                return TopologyPartTaxonomy.NormalizeBaseProfile(value.Trim());

            }



            if (!string.IsNullOrWhiteSpace(targetBodyName))

            {

                return TryInferBaseProfileFromBody(swApp, partDoc, targetComponent, targetBodyName);

            }



            return TryInferBaseProfileFromPart(swApp, partDoc);

        }



        private static List<BodyGraph> FilterBodyGraphsByName(List<BodyGraph> graphs, string bodyName)

        {

            string target = bodyName.Trim();

            return graphs.Where(g =>

                    string.Equals(g.BodyName?.Trim(), target, StringComparison.OrdinalIgnoreCase)

                    || string.Equals(g.FullBodyName?.Trim(), target, StringComparison.OrdinalIgnoreCase))

                .ToList();

        }



        private static string BuildSuccessMessage(

            string partName,

            int bodyCount,

            string? functional,

            string? baseProfile,

            string? bodyName = null)

        {

            string bodySuffix = !string.IsNullOrWhiteSpace(bodyName) ? $" · 实体={bodyName.Trim()}" : "";

            if (!string.IsNullOrWhiteSpace(functional) && !string.IsNullOrWhiteSpace(baseProfile))

            {

                return $"已注册：{partName}{bodySuffix} · 功能构件={functional} · 基础型材={baseProfile}（{bodyCount} body）";

            }



            if (!string.IsNullOrWhiteSpace(functional))

            {

                return $"已注册功能构件「{functional}」：{partName}{bodySuffix}（{bodyCount} body）";

            }



            if (!string.IsNullOrWhiteSpace(baseProfile))

            {

                return $"已标注基础型材「{baseProfile}」：{partName}{bodySuffix}（{bodyCount} body）";

            }



            return $"已注册拓扑：{partName}{bodySuffix}（{bodyCount} body）";

        }



        private static void TryCaptureAndSavePartThumbnail(

            SldWorks? swApp,

            ModelDoc2 partDoc,

            string partPath,

            TopologyDatabase db,

            int partId,

            string? entityName = null)

        {

            if (swApp == null)

            {

                return;

            }



            try

            {

                string exportPath = partPath?.Trim() ?? partDoc.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(exportPath))
                {
                    return;
                }

                string partName = Path.GetFileNameWithoutExtension(exportPath);
                var thumbStore = PartThumbnailStore.Shared;

                // 1. 优先从统一缩略图库查找
                byte[]? unified = thumbStore.TryGetThumbnail(partName, exportPath);
                if (unified != null && unified.Length > 0)
                {
                    db.UpsertPartThumbnail(partId, unified);
                    return;
                }

                // 2. 拓扑库已有
                byte[]? topoThumb = db.TryGetPartThumbnail(partId);
                if (topoThumb != null && topoThumb.Length > 0)
                {
                    thumbStore.UpsertThumbnail(partName, exportPath, topoThumb, "topology_db");
                    return;
                }

                // 3. 出图尺寸库（part_drawing_dimensions）
                try
                {
                    var drwDb = new PartDrawingDimensionDatabase();
                    byte[]? drwThumbnail = drwDb.TryGetLatestThumbnailByPartName(partName, exportPath);
                    if (drwThumbnail != null && drwThumbnail.Length > 0)
                    {
                        db.UpsertPartThumbnail(partId, drwThumbnail);
                        thumbStore.UpsertThumbnail(partName, exportPath, drwThumbnail, "part_drawing_dimensions");
                        Debug.WriteLine($"TopologyPartRegistrationService: 从出图尺寸库复用缩略图 {partName} ({drwThumbnail.Length}B)");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"TopologyPartRegistrationService: 查询出图尺寸库缩略图失败 {ex.Message}");
                }

                // 4. 都没有，生成新缩略图
                if (!asm2bom.TryExportPartThumbnailPngBytes(swApp, exportPath, out byte[]? pngBytes, entityName: entityName))
                {
                    Debug.WriteLine($"TopologyPartRegistrationService: 缩略图导出失败 {exportPath}");
                    return;
                }

                if (pngBytes != null && pngBytes.Length > 0)
                {
                    db.UpsertPartThumbnail(partId, pngBytes);
                    thumbStore.UpsertThumbnail(partName, exportPath, pngBytes, "topology_register");
                }

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TopologyPartRegistrationService.TryCaptureAndSavePartThumbnail: {ex.Message}");

            }

        }



        public static bool TryLookupPart(string partPath, out PartTopologyRegistrationResult result)

        {

            result = new PartTopologyRegistrationResult { PartPath = partPath?.Trim() ?? "" };

            string path = partPath?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(path))

            {

                return false;

            }



            TopologyLabeler.Initialize();

            TopologyDatabase? db = TopologyLabeler.GetDatabase();

            if (db == null)

            {

                return false;

            }



            string partName = Path.GetFileNameWithoutExtension(path);

            int? partId = db.TryGetPartIdByNameAndPath(partName, path);

            if (partId == null)

            {

                partId = db.TryGetPartIdByNameAndPath(Path.GetFileName(path), path);

            }



            if (partId == null)

            {

                return false;

            }



            result.Success = true;

            result.PartName = partName;

            result.FunctionalComponentType = db.TryGetUserFunctionalComponentType(partName, path);

            result.PartCategoryType = result.FunctionalComponentType;

            result.BaseProfileType = db.TryGetUserBaseProfileType(partName, path);

            result.BodyCount = db.TryCountBodiesForPart(partId.Value);

            result.Message = "已在拓扑库";

            return true;

        }



        private static ModelDoc2? FindOpenPartDoc(SldWorks swApp, string partPath)

        {

            try

            {

                ModelDoc2? doc = swApp.GetOpenDocumentByName(partPath) as ModelDoc2;

                if (doc != null && doc.GetType() == (int)swDocumentTypes_e.swDocPART)

                {

                    return doc;

                }

            }

            catch

            {

                // ignore

            }



            return null;

        }



        private static void TryGetPartBoxMm(ModelDoc2 partDoc, out double lengthMm, out double widthMm, out double heightMm)

        {

            lengthMm = widthMm = heightMm = 0;

            if (partDoc is not PartDoc part)

            {

                return;

            }



            try

            {

                object? boxObj = part.GetPartBox(true);

                if (boxObj is not double[] box || box.Length < 6)

                {

                    return;

                }



                double dx = Math.Abs(box[3] - box[0]) * 1000.0;

                double dy = Math.Abs(box[4] - box[1]) * 1000.0;

                double dz = Math.Abs(box[5] - box[2]) * 1000.0;

                double[] dims = new[] { dx, dy, dz }.OrderByDescending(v => v).ToArray();

                lengthMm = dims[0];

                widthMm = dims[1];

                heightMm = dims[2];

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TopologyPartRegistrationService.TryGetPartBoxMm: {ex.Message}");

            }

        }



        private static void TrySavePartSilent(ModelDoc2 partDoc)

        {

            try

            {

                int errors = 0;

                int warnings = 0;

                partDoc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TopologyPartRegistrationService.TrySavePartSilent: {ex.Message}");

            }

        }

    }

}


