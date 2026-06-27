using System;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>展开 DWG 导出前：有「打标」草图时确保其可见并启用 IncludeSketches；隐藏其余草图（隐藏后保持，不恢复）。</summary>
    public static class flat_pattern_export_sketch_filter
    {
        private const int MaxFeatureWalkSteps = 50_000;
        private const string MarkingSketchName = "打标";

        /// <summary>ExportToDWG SheetMetalOptions：IncludeSketches（仅含「打标」草图时叠加）。</summary>
        public const int IncludeSketchesExportOption = 8;

        /// <summary>零件是否存在名为「打标」的草图特征。</summary>
        public static bool HasMarkingSketch(ModelDoc2 swModel)
        {
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            bool found = false;
            WalkPartFeatures(swModel, feat =>
            {
                if (!found && IsSketchFeature(feat) && IsMarkingSketch(feat))
                {
                    found = true;
                }
            });
            WalkBodyFeatures(swModel, feat =>
            {
                if (!found && IsSketchFeature(feat) && IsMarkingSketch(feat))
                {
                    found = true;
                }
            });
            return found;
        }

        /// <summary>读取「打标」草图的基准面（<see cref="Sketch.GetReferenceEntity"/> 为面时）。</summary>
        public static bool TryGetMarkingSketchReferenceFace(
            ModelDoc2 partModel,
            out Face2? referenceFace,
            out string logDetail)
        {
            referenceFace = null;
            logDetail = string.Empty;
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                logDetail = "非零件文档";
                return false;
            }

            Feature? markingFeat = TryFindMarkingSketchFeature(partModel);
            if (markingFeat == null)
            {
                logDetail = "未找到「打标」草图特征";
                return false;
            }

            if (markingFeat.GetSpecificFeature2() is not Sketch sketch)
            {
                logDetail = "「打标」特征无法转为 Sketch";
                return false;
            }

            try
            {
                int entityType = 0;
                object? refEntity = sketch.GetReferenceEntity(ref entityType);
                if (entityType == (int)swSelectType_e.swSelFACES && refEntity is Face2 face)
                {
                    referenceFace = face;
                    logDetail = "打标草图基准面为模型面";
                    return true;
                }

                logDetail = $"打标草图 GetReferenceEntity 类型={entityType}（非面或已 consumed）";
                return false;
            }
            catch (Exception ex)
            {
                logDetail = $"读取打标草图基准面失败：{ex.Message}";
                return false;
            }
        }

        /// <summary>读取零件首个 FlatPattern 特征的固定面 <see cref="FlatPatternFeatureData.FixedFace2"/>。</summary>
        public static bool TryGetFlatPatternFixedFace(
            ModelDoc2 partModel,
            out Face2? fixedFace,
            out string logDetail)
        {
            fixedFace = null;
            logDetail = string.Empty;
            if (partModel == null || partModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                logDetail = "非零件文档";
                return false;
            }

            Feature? flatFeat = TryFindFirstFlatPatternFeature(partModel);
            if (flatFeat == null)
            {
                logDetail = "未找到 FlatPattern 特征";
                return false;
            }

            FlatPatternFeatureData? fpData = null;
            try
            {
                fpData = flatFeat.GetDefinition() as FlatPatternFeatureData;
            }
            catch (Exception ex)
            {
                logDetail = $"读取 FlatPatternFeatureData 失败：{ex.Message}";
                return false;
            }

            if (fpData == null)
            {
                logDetail = "FlatPatternFeatureData 为空";
                return false;
            }

            bool accessOk = false;
            try
            {
                accessOk = fpData.AccessSelections(partModel, null);
                fixedFace = fpData.FixedFace2 as Face2;
                if (fixedFace != null)
                {
                    logDetail = $"FlatPattern「{flatFeat.Name}」FixedFace2";
                    return true;
                }

                logDetail = "FixedFace2 为空";
                return false;
            }
            catch (Exception ex)
            {
                logDetail = $"读取 FixedFace2 失败：{ex.Message}";
                return false;
            }
            finally
            {
                if (accessOk)
                {
                    try
                    {
                        fpData.ReleaseSelectionAccess();
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
        }

        /// <summary>打标草图基准面与平板型式固定面是否为同一面（<see cref="Face2.IsSame"/>）。</summary>
        public static bool MarkingSketchReferenceFaceMatchesFlatPatternFixedFace(
            Face2 referenceFace,
            Face2 fixedFace)
        {
            try
            {
                return referenceFace.IsSame(fixedFace);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>隐藏名称不是「打标」的草图特征，返回本次新隐藏数量。</summary>
        public static int Run(ModelDoc2 swModel, string? logLabel = null, string? logPrefix = null)
        {
            if (swModel == null || swModel.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return 0;
            }

            string label = ResolveLogLabel(swModel, logLabel);
            string prefix = string.IsNullOrWhiteSpace(logPrefix)
                ? "flat_pattern_export_sketch_filter"
                : logPrefix.Trim();
            int hidden = 0;
            int shown = 0;
            bool hasMarkingSketch = HasMarkingSketch(swModel);

            WalkPartFeatures(swModel, feat =>
            {
                if (TryHideNonMarkingSketch(swModel, feat))
                {
                    hidden++;
                }
            });

            WalkBodyFeatures(swModel, feat =>
            {
                if (TryHideNonMarkingSketch(swModel, feat))
                {
                    hidden++;
                }
            });

            if (hasMarkingSketch)
            {
                WalkPartFeatures(swModel, feat =>
                {
                    if (TryShowMarkingSketch(swModel, feat))
                    {
                        shown++;
                    }
                });

                WalkBodyFeatures(swModel, feat =>
                {
                    if (TryShowMarkingSketch(swModel, feat))
                    {
                        shown++;
                    }
                });
            }

            if (hidden > 0)
            {
                Console.WriteLine(
                    $"{prefix}: 「{label}」已隐藏 {hidden} 个非「{MarkingSketchName}」草图（导出展开前置）");
            }

            if (shown > 0)
            {
                Console.WriteLine(
                    $"{prefix}: 「{label}」已显示 {shown} 个「{MarkingSketchName}」草图（导出展开前置）");
            }

            return hidden + shown;
        }

        private static bool IsSketchFeature(Feature feat)
        {
            string type2 = feat.GetTypeName2() ?? string.Empty;
            if (string.Equals(type2, "ProfileFeature", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type2, "Sketch", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type2, "3DProfileFeature", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                string type1 = feat.GetTypeName() ?? string.Empty;
                return string.Equals(type1, "ProfileFeature", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type1, "Sketch", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type1, "3DProfileFeature", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsMarkingSketch(Feature feat)
        {
            return string.Equals(feat.Name, MarkingSketchName, StringComparison.Ordinal);
        }

        static Feature? TryFindMarkingSketchFeature(ModelDoc2 swModel)
        {
            Feature? found = null;
            WalkPartFeatures(swModel, feat =>
            {
                if (found == null && IsSketchFeature(feat) && IsMarkingSketch(feat))
                {
                    found = feat;
                }
            });
            if (found != null)
            {
                return found;
            }

            WalkBodyFeatures(swModel, feat =>
            {
                if (found == null && IsSketchFeature(feat) && IsMarkingSketch(feat))
                {
                    found = feat;
                }
            });
            return found;
        }

        static Feature? TryFindFirstFlatPatternFeature(ModelDoc2 swModel)
        {
            Feature? found = null;
            WalkPartFeatures(swModel, feat =>
            {
                if (found == null
                    && string.Equals(feat.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                {
                    found = feat;
                }
            });
            return found;
        }

        private static bool TryShowMarkingSketch(ModelDoc2 swModel, Feature feat)
        {
            if (!IsSketchFeature(feat) || !IsMarkingSketch(feat))
            {
                return false;
            }

            try
            {
                if (feat.Visible != (int)swVisibilityState_e.swVisibilityStateHide)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            try
            {
                if (!TrySelectSketchFeature(swModel, feat))
                {
                    return false;
                }

                swModel.UnBlankRefGeom();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"flat_pattern_export_sketch_filter: 草图「{feat.Name}」显示失败: {ex.Message}");
                return false;
            }
        }

        private static bool TryHideNonMarkingSketch(ModelDoc2 swModel, Feature feat)
        {
            if (!IsSketchFeature(feat) || IsMarkingSketch(feat))
            {
                return false;
            }

            try
            {
                if (feat.Visible == (int)swVisibilityState_e.swVisibilityStateHide)
                {
                    return false;
                }
            }
            catch
            {
            }

            try
            {
                if (!TrySelectSketchFeature(swModel, feat))
                {
                    return false;
                }

                swModel.BlankRefGeom();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"flat_pattern_export_sketch_filter: 草图「{feat.Name}」隐藏失败: {ex.Message}");
                return false;
            }
        }

        private static bool TrySelectSketchFeature(ModelDoc2 swModel, Feature feat)
        {
            string name = feat.Name ?? string.Empty;
            if (name.Length == 0)
            {
                return false;
            }

            swModel.ClearSelection2(true);
            return swModel.Extension.SelectByID2(name, "SKETCH", 0, 0, 0, false, 0, null, 0);
        }

        private static string ResolveLogLabel(ModelDoc2 swModel, string? logLabel)
        {
            if (!string.IsNullOrWhiteSpace(logLabel))
            {
                return logLabel.Trim();
            }

            string path = swModel.GetPathName();
            return string.IsNullOrWhiteSpace(path)
                ? (swModel.GetTitle() ?? "零件")
                : Path.GetFileNameWithoutExtension(path);
        }

        private static void WalkFeatureAndSubs(Feature feat, Action<Feature> visit, ref int steps)
        {
            if (feat == null || steps >= MaxFeatureWalkSteps)
            {
                return;
            }

            steps++;
            visit(feat);
            Feature? sub = (Feature?)feat.GetFirstSubFeature();
            while (sub != null && steps < MaxFeatureWalkSteps)
            {
                WalkFeatureAndSubs(sub, visit, ref steps);
                sub = (Feature?)sub.GetNextSubFeature();
            }
        }

        private static void WalkPartFeatures(ModelDoc2 swModel, Action<Feature> visit)
        {
            int steps = 0;
            Feature? f = (Feature?)swModel.FirstFeature();
            while (f != null && steps < MaxFeatureWalkSteps)
            {
                WalkFeatureAndSubs(f, visit, ref steps);
                f = (Feature?)f.GetNextFeature();
            }
        }

        private static void WalkBodyFeatures(ModelDoc2 swModel, Action<Feature> visit)
        {
            if (swModel is not PartDoc partDoc)
            {
                return;
            }

            object[]? bodies = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (bodies == null)
            {
                return;
            }

            foreach (object bodyObj in bodies)
            {
                if (bodyObj is not Body2 body)
                {
                    continue;
                }

                if (body.GetFeatures() is not object[] features)
                {
                    continue;
                }

                foreach (object fo in features)
                {
                    if (fo is Feature feat)
                    {
                        visit(feat);
                    }
                }
            }
        }
    }
}
