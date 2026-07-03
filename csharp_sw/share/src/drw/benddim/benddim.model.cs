using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public partial class benddim
    {
        static bool TryResolvePartModelForBendDim(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

            ModelDoc2? refModel = null;
            try
            {
                refModel = view.ReferencedDocument as ModelDoc2;
            }
            catch
            {
                refModel = null;
            }

            if (refModel == null)
            {
                try
                {
                    var raw = view.ReferencedDocument;
                    if (raw != null)
                        refModel = (ModelDoc2)raw;
                }
                catch
                {
                    refModel = null;
                }
            }

            if (refModel == null)
            {
                failReason = "无法获取视图关联文档";
                return false;
            }

            int docType;
            try
            {
                docType = refModel.GetType();
            }
            catch
            {
                failReason = "无法识别视图关联文档类型";
                return false;
            }

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                partModel = refModel;
                return true;
            }

            if (docType == (int)swDocumentTypes_e.swDocASSEMBLY)
                return TryResolveSheetMetalPartFromViewComponents(view, out partModel, out scopeComponent, out failReason);

            failReason =
                $"视图关联文档类型({docType})不支持；需要零件或装配工程图中的钣金零件视图";
            return false;
        }

        static bool TryGetPartDocFromModel(ModelDoc2 partModel, out PartDoc partDoc)
        {
            partDoc = null!;
            if (partModel == null) return false;
            if (partModel is PartDoc pd)
            {
                partDoc = pd;
                return true;
            }

            try
            {
                if (partModel.GetType() == (int)swDocumentTypes_e.swDocPART)
                {
                    partDoc = (PartDoc)(object)partModel;
                    return true;
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }

        static bool TryResolveSheetMetalPartFromViewComponents(
            View view,
            out ModelDoc2 partModel,
            out Component2? scopeComponent,
            out string failReason)
        {
            partModel = null!;
            scopeComponent = null;
            failReason = "";

            object[]? comps = null;
            try
            {
                comps = (object[])view.GetVisibleComponents();
            }
            catch
            {
                comps = null;
            }

            if (comps == null || comps.Length == 0)
            {
                failReason = "装配工程图视图中无可见零件组件";
                return false;
            }

            int bestBends = -1;
            string? bestName = null;

            foreach (var obj in comps)
            {
                if (obj is not Component2 comp) continue;

                ModelDoc2? compDoc = null;
                try
                {
                    compDoc = comp.GetModelDoc2() as ModelDoc2;
                }
                catch
                {
                    compDoc = null;
                }

                if (compDoc == null) continue;
                try
                {
                    if (compDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                        continue;
                }
                catch
                {
                    continue;
                }

                int bends = CountSheetMetalBendSubFeaturesInPart(compDoc);
                if (bends <= bestBends) continue;

                bestBends = bends;
                partModel = compDoc;
                scopeComponent = comp;
                try
                {
                    bestName = comp.Name2;
                }
                catch
                {
                    bestName = null;
                }
            }

            if (partModel == null || bestBends <= 0)
            {
                failReason =
                    "装配视图中未找到含边线折弯的零件组件；请使用仅显示目标钣金的视图，或在视图中选中该零件后重试";
                return false;
            }

            Console.WriteLine(
                $"[benddim] 装配工程图：使用可见组件「{bestName ?? "?"}」零件（边线折弯子特征 {bestBends} 个）");
            return true;
        }

        static int CountSheetMetalBendSubFeaturesInPart(ModelDoc2 partModel)
        {
            if (!TryGetPartDocFromModel(partModel, out var partDoc))
                return 0;

            int count = 0;
            try
            {
                foreach (Body2 body in (object[])partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false))
                {
                    if (body == null) continue;
                    foreach (Feature feat in (object[])body.GetFeatures())
                    {
                        var subFeat = (Feature)feat.GetFirstSubFeature();
                        while (subFeat != null)
                        {
                            if (IsLinearSheetMetalBendSubFeature(subFeat))
                                count++;
                            subFeat = (Feature)subFeat.GetNextSubFeature();
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            return count;
        }
        static IDisposable ActivateViewReferencedPartConfiguration(
            ModelDoc2 partModel,
            View view,
            Component2? scopeComponent = null)
            => new ViewReferencedConfigurationScope(partModel, view, scopeComponent);

        sealed class ViewReferencedConfigurationScope : IDisposable
        {
            readonly ModelDoc2 _model;
            readonly string _restoreName;
            readonly bool _switched;
            bool _disposed;

            public ViewReferencedConfigurationScope(ModelDoc2 partModel, View view, Component2? scopeComponent)
            {
                _model = partModel;
                _restoreName = "";
                _switched = false;
                try
                {
                    _restoreName = partModel.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                string refCfg = "";
                try
                {
                    refCfg = (scopeComponent?.ReferencedConfiguration ?? view.ReferencedConfiguration ?? "").Trim();
                }
                catch
                {
                    refCfg = "";
                }

                if (string.IsNullOrEmpty(refCfg))
                {
                    Console.WriteLine("[benddim] 视图未指定引用配置，使用零件当前活动配置");
                    return;
                }

                if (string.Equals(_restoreName, refCfg, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[benddim] 零件已处于视图引用配置「{refCfg}」");
                    return;
                }

                try
                {
                    Console.WriteLine(
                        $"[benddim] 切换零件到视图引用配置「{refCfg}」（原「{_restoreName}」），以匹配展开图几何");
                    partModel.ShowConfiguration2(refCfg);
                    _switched = true;
                    try
                    {
                        partModel.EditRebuild3();
                    }
                    catch
                    {
                        // ignored
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"[benddim] 切换配置失败: {ex.Message}");
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (!_switched || string.IsNullOrEmpty(_restoreName)) return;

                string current = "";
                try
                {
                    current = _model.ConfigurationManager?.ActiveConfiguration?.Name ?? "";
                }
                catch
                {
                    // ignored
                }

                if (string.Equals(current, _restoreName, StringComparison.OrdinalIgnoreCase)) return;

                try
                {
                    _model.ShowConfiguration2(_restoreName);
                    Console.WriteLine($"[benddim] 已恢复零件配置「{_restoreName}」");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"[benddim] 恢复配置失败: {ex.Message}");
                }
            }
        }
        /// <summary>折弯尺寸纸面字高 2 mm（与折弯注释一致）。</summary>
        const double BendDimCharHeightM = 0.002;

        static void ApplyDrawingDimensionTextHeight(ModelDoc2 drawingModel)
        {
            int charHeightPts = Math.Max(1, (int)Math.Round(BendDimCharHeightM * 1000.0 / 25.4 * 72.0));
            int option = (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified;
            ApplyOneDrawingTextFormat(
                drawingModel,
                (int)swUserPreferenceTextFormat_e.swDetailingDimensionTextFormat,
                option,
                BendDimCharHeightM,
                charHeightPts,
                "尺寸");
            ApplyOneDrawingTextFormat(
                drawingModel,
                (int)swUserPreferenceTextFormat_e.swDetailingAnnotationTextFormat,
                option,
                BendDimCharHeightM,
                charHeightPts,
                "注释");
        }

        static void ApplyOneDrawingTextFormat(
            ModelDoc2 drawingModel,
            int userPref,
            int userPrefOption,
            double charHeightMeters,
            int charHeightPts,
            string label)
        {
            try
            {
                var fmt = drawingModel.Extension.GetUserPreferenceTextFormat(userPref, userPrefOption) as TextFormat;
                if (fmt == null)
                {
                    Console.WriteLine($"[benddim] 工程图{label}格式：无法读取 TextFormat（pref={userPref}）");
                    return;
                }

                double oldH = fmt.CharHeight;
                int oldPts = fmt.CharHeightInPts;
                fmt.CharHeight = charHeightMeters;
                fmt.CharHeightInPts = charHeightPts;
                bool ok = drawingModel.Extension.SetUserPreferenceTextFormat(userPref, userPrefOption, fmt);
                Console.WriteLine(
                    $"[benddim] 工程图{label}字高：{oldH * 1000:F1}mm({oldPts}pt) -> "
                    + $"{charHeightMeters * 1000:F1}mm({charHeightPts}pt)，结果={ok}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[benddim] 工程图{label}字高设置失败：{ex.Message}");
            }
        }

        /// <summary>标注完成后修正视图中 DisplayDimension 字高（避免仍继承模板 19pt 等过大值）。</summary>
        static void ApplyViewDisplayDimensionTextHeight(ModelDoc2 drawingModel, View view)
        {
            if (view == null)
                return;

            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null || annotations.Length == 0)
                return;

            int charHeightPts = Math.Max(1, (int)Math.Round(BendDimCharHeightM * 1000.0 / 25.4 * 72.0));
            int fixedCount = 0;
            foreach (object item in annotations)
            {
                if (item is not Annotation annotation)
                    continue;
                if (annotation.GetType() != (int)swAnnotationType_e.swDisplayDimension)
                    continue;

                try
                {
                    TextFormat? textFormat = annotation.GetTextFormat(0) as TextFormat;
                    if (textFormat == null)
                        continue;

                    textFormat.CharHeight = BendDimCharHeightM;
                    textFormat.CharHeightInPts = charHeightPts;
                    annotation.ISetTextFormat(0, true, null);
                    annotation.SetTextFormat(-1, false, textFormat);
                    annotation.SetTextFormat(0, false, textFormat);
                    fixedCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"[benddim] 修正尺寸字高失败：{ex.Message}");
                }
            }

            if (fixedCount > 0)
            {
                drawingModel.GraphicsRedraw2();
                Console.WriteLine(
                    $"[benddim] 视图[{view.Name}] 已修正 {fixedCount} 个尺寸字高为 "
                    + $"{BendDimCharHeightM * 1000:F1}mm({charHeightPts}pt)");
            }
        }
        static string GetFacePairKey(Face face1, Face face2, string level)
        {
            // 使用Face对象的HashCode生成唯一标识
            // 按HashCode排序生成键，确保 (A,B) 和 (B,A) 生成相同的键
            int hash1 = face1.GetHashCode();
            int hash2 = face2.GetHashCode();
            
            var hashes = new[] { hash1, hash2 };
            Array.Sort(hashes);
            
            // 加入配对级别，确保一级对二级 与 一级对三级 不会互相去重
            return $"{hashes[0]}|{hashes[1]}|{level}";
        }

        /// <summary>工程图视图已限定实体时，折弯标注只扫描该实体（多实体零件）。</summary>
        static IEnumerable<Body2> EnumerateBendDimTargetBodies(View view, PartDoc partDoc)
        {
            object[]? raw = partDoc.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            if (raw == null || raw.Length == 0)
            {
                yield break;
            }

            HashSet<string> scopedNames = TryGetViewScopedBodyNames(view);
            if (scopedNames.Count == 0)
            {
                foreach (Body2 body in raw.OfType<Body2>())
                {
                    yield return body;
                }

                yield break;
            }

            foreach (Body2 body in raw.OfType<Body2>())
            {
                string name = body.Name?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(name) && scopedNames.Contains(name))
                {
                    yield return body;
                }
            }
        }

        static HashSet<string> TryGetViewScopedBodyNames(View view)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (view.GetBodiesCount() <= 0)
                {
                    return names;
                }

                if (view.Bodies is object[] arr)
                {
                    foreach (object item in arr)
                    {
                        if (item is Body2 body)
                        {
                            string name = body.Name?.Trim() ?? string.Empty;
                            if (!string.IsNullOrEmpty(name))
                            {
                                names.Add(name);
                            }
                        }
                    }
                }
            }
            catch
            {
                // 视图未限定实体时返回空集，表示扫描全部
            }

            return names;
        }
    }
}