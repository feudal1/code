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

            out string? errorMessage)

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



            List<BodyGraph> graphs = FaceGraphBuilder.BuildGraphs(partDoc);

            if (graphs == null || graphs.Count == 0)

            {

                errorMessage = "无法构建零件拓扑图";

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

            string? normalizedBase = NormalizeBaseProfile(baseProfileType, partDoc, swApp);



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



                asm2bom.TryWritePartDocumentCategoryCustomProperty(partDoc, normalizedBase);

                TrySavePartSilent(partDoc);

            }



            TryGetPartBoxMm(partDoc, out double lengthMm, out double widthMm, out double heightMm);



            int? partId = db.TryGetPartIdByNameAndPath(partName, path);

            if (partId != null)

            {

                TryCaptureAndSavePartThumbnail(swApp, partDoc, path, db, partId.Value);

            }



            string? storedFunctional = db.TryGetUserFunctionalComponentType(partName, path);

            string? storedBase = db.TryGetUserBaseProfileType(partName, path);



            string successMessage = BuildSuccessMessage(partName, bodyIds.Count, storedFunctional, storedBase);
            TryAppendPaintedPartMark(path, ref successMessage);

            result = new PartTopologyRegistrationResult

            {

                Success = true,

                Message = successMessage,

                PartPath = path,

                PartName = partName,

                BodyCount = bodyIds.Count,

                PartCategoryType = storedFunctional,

                FunctionalComponentType = storedFunctional,

                BaseProfileType = storedBase,

                BboxLengthMm = lengthMm,

                BboxWidthMm = widthMm,

                BboxHeightMm = heightMm

            };

            return true;

        }



        /// <summary>拓扑注册成功后同步写入喷漆件向量库（失败不阻断注册）。</summary>

        private static void TryAppendPaintedPartMark(string filePath, ref string successMessage)

        {

            try

            {

                PaintedPartVectorStore.Initialize();

                if (PaintedPartVectorStore.TryMarkByFilePath(filePath, out string paintMsg))

                {

                    successMessage = successMessage + System.Environment.NewLine + paintMsg;

                    return;

                }



                successMessage = successMessage + System.Environment.NewLine + "喷漆件标注未写入：" + paintMsg;

            }

            catch (Exception ex)

            {

                Debug.WriteLine($"TryAppendPaintedPartMark: {ex.Message}");

                successMessage = successMessage + System.Environment.NewLine + $"喷漆件标注失败：{ex.Message}";

            }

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

                out errorMessage);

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



        private static string? NormalizeBaseProfile(string? value, ModelDoc2 partDoc, SldWorks? swApp)

        {

            if (!string.IsNullOrWhiteSpace(value))

            {

                return TopologyPartTaxonomy.NormalizeBaseProfile(value.Trim());

            }



            return TryInferBaseProfileFromPart(swApp, partDoc);

        }



        private static string BuildSuccessMessage(

            string partName,

            int bodyCount,

            string? functional,

            string? baseProfile)

        {

            if (!string.IsNullOrWhiteSpace(functional) && !string.IsNullOrWhiteSpace(baseProfile))

            {

                return $"已注册：{partName} · 功能构件={functional} · 基础型材={baseProfile}（{bodyCount} body）";

            }



            if (!string.IsNullOrWhiteSpace(functional))

            {

                return $"已注册功能构件「{functional}」：{partName}（{bodyCount} body）";

            }



            if (!string.IsNullOrWhiteSpace(baseProfile))

            {

                return $"已标注基础型材「{baseProfile}」：{partName}（{bodyCount} body）";

            }



            return $"已注册拓扑：{partName}（{bodyCount} body）";

        }



        private static void TryCaptureAndSavePartThumbnail(

            SldWorks? swApp,

            ModelDoc2 partDoc,

            string partPath,

            TopologyDatabase db,

            int partId)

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



                if (!asm2bom.TryExportPartThumbnailPngBytes(swApp, exportPath, out byte[]? pngBytes))

                {

                    Debug.WriteLine($"TopologyPartRegistrationService: 缩略图导出失败 {exportPath}");

                    return;

                }



                if (pngBytes != null && pngBytes.Length > 0)

                {

                    db.UpsertPartThumbnail(partId, pngBytes);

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


