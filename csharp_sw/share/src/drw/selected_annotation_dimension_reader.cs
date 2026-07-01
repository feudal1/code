using System;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public sealed class SelectedAnnotationDimensionInfo
    {
        public string PartName { get; set; } = "";
        public string? PartPath { get; set; }
        public string? DrwPath { get; set; }
        public double? DimensionMm { get; set; }
        public string DimensionDisplay { get; set; } = "";
        public string? DimensionName { get; set; }
        public string? AnnotationName { get; set; }
    }

    /// <summary>从当前选中的尺寸标注读取零件名与尺寸值（工程图 / 零件）。</summary>
    public static class SelectedAnnotationDimensionReader
    {
        public static bool TryReadSelectedDimension(
            ModelDoc2 model,
            out SelectedAnnotationDimensionInfo info,
            out string errorMessage)
        {
            info = new SelectedAnnotationDimensionInfo();
            errorMessage = string.Empty;
            if (model == null)
            {
                errorMessage = "没有打开的文档";
                return false;
            }

            var selMgr = (SelectionMgr)model.SelectionManager;
            int count = selMgr.GetSelectedObjectCount2(-1);
            if (count < 1)
            {
                errorMessage = "请先在图形区选中一个尺寸标注";
                return false;
            }

            for (int i = 1; i <= count; i++)
            {
                int selType = selMgr.GetSelectedObjectType3(i, -1);
                object? selObj = selMgr.GetSelectedObject6(i, -1);
                if (selObj == null)
                {
                    continue;
                }

                if (!TryExtractDisplayDimension(selType, selObj, out DisplayDimension? displayDim, out Annotation? annotation))
                {
                    continue;
                }

                if (displayDim == null || !TryReadDisplayDimension(displayDim, annotation, out double? dimensionMm, out string dimensionDisplay, out string? dimensionName, out string? annotationName))
                {
                    errorMessage = "无法读取选中尺寸的值";
                    return false;
                }

                View? view = TryGetSelectedDrawingView(selMgr, i);
                if (!TryResolvePartContext(model, view, out string partName, out string? partPath, out string? drwPath))
                {
                    errorMessage = "无法解析零件名称（请先保存文档）";
                    return false;
                }

                info.PartName = partName;
                info.PartPath = partPath;
                info.DrwPath = drwPath;
                info.DimensionMm = dimensionMm;
                info.DimensionDisplay = dimensionDisplay;
                info.DimensionName = dimensionName;
                info.AnnotationName = annotationName;
                return true;
            }

            errorMessage = "选中对象不是尺寸标注，请选中 DisplayDimension 尺寸";
            return false;
        }

        private static bool TryExtractDisplayDimension(
            int selType,
            object selObj,
            out DisplayDimension? displayDim,
            out Annotation? annotation)
        {
            displayDim = null;
            annotation = null;

            if (selType == (int)swSelectType_e.swSelDIMENSIONS && selObj is DisplayDimension directDim)
            {
                displayDim = directDim;
                annotation = TryGetAnnotation(directDim);
                return true;
            }

            if (selObj is Annotation ann)
            {
                annotation = ann;
                if (ann.GetType() == (int)swAnnotationType_e.swDisplayDimension)
                {
                    displayDim = ann.GetSpecificAnnotation() as DisplayDimension;
                    return displayDim != null;
                }
            }

            if (selObj is DisplayDimension dim)
            {
                displayDim = dim;
                annotation = TryGetAnnotation(dim);
                return true;
            }

            return false;
        }

        private static Annotation? TryGetAnnotation(DisplayDimension displayDim)
        {
            try
            {
                return displayDim.GetAnnotation() as Annotation;
            }
            catch
            {
                return null;
            }
        }

        private static View? TryGetSelectedDrawingView(SelectionMgr selMgr, int selectionIndex)
        {
            try
            {
                return selMgr.GetSelectedObjectsDrawingView2(selectionIndex, -1) as View;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryReadDisplayDimension(
            DisplayDimension displayDim,
            Annotation? annotation,
            out double? dimensionMm,
            out string dimensionDisplay,
            out string? dimensionName,
            out string? annotationName)
        {
            dimensionMm = null;
            dimensionDisplay = "";
            dimensionName = null;
            annotationName = null;

            try
            {
                annotationName = annotation?.GetName();
            }
            catch
            {
                // ignored
            }

            try
            {
                if (displayDim.GetDimension() is not Dimension dim)
                {
                    return false;
                }

                dimensionName = dim.FullName;
                bool isAngular = displayDim.Type2 == (int)swDimensionType_e.swAngularDimension;
                double rawValue = dim.SystemValue;
                if (isAngular)
                {
                    double deg = rawValue * 180.0 / Math.PI;
                    dimensionMm = Math.Round(deg, 4);
                    dimensionDisplay = $"{deg:F2}°";
                }
                else
                {
                    double mm = rawValue * 1000.0;
                    dimensionMm = Math.Round(mm, 4);
                    string prefix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextPrefix) ?? "";
                    string suffix = displayDim.GetText((int)swDimensionTextParts_e.swDimensionTextSuffix) ?? "";
                    dimensionDisplay = !string.IsNullOrWhiteSpace(prefix) || !string.IsNullOrWhiteSpace(suffix)
                        ? $"{prefix}{mm:F2}{suffix}"
                        : $"{mm:F2} mm";
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryResolvePartContext(
            ModelDoc2 model,
            View? view,
            out string partName,
            out string? partPath,
            out string? drwPath)
        {
            partName = "";
            partPath = null;
            drwPath = null;

            int docType = model.GetType();
            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                string path = model.GetPathName()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(path))
                {
                    return false;
                }

                partPath = Path.GetFullPath(path);
                partName = Path.GetFileNameWithoutExtension(partPath);
                return !string.IsNullOrWhiteSpace(partName);
            }

            if (docType != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return false;
            }

            string drawingPath = model.GetPathName()?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(drawingPath))
            {
                try
                {
                    drwPath = Path.GetFullPath(drawingPath);
                }
                catch
                {
                    drwPath = drawingPath;
                }
            }

            ModelDoc2? refDoc = view?.ReferencedDocument as ModelDoc2;
            if (refDoc == null && !drw2dwg.TryGetReferencedDocument(model, out refDoc))
            {
                refDoc = null;
            }

            if (refDoc != null && refDoc.GetType() == (int)swDocumentTypes_e.swDocPART)
            {
                string refPath = refDoc.GetPathName()?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(refPath))
                {
                    try
                    {
                        partPath = Path.GetFullPath(refPath);
                    }
                    catch
                    {
                        partPath = refPath;
                    }

                    partName = Path.GetFileNameWithoutExtension(partPath);
                    return !string.IsNullOrWhiteSpace(partName);
                }

                partName = Path.GetFileNameWithoutExtension(refDoc.GetTitle() ?? "");
                return !string.IsNullOrWhiteSpace(partName);
            }

            if (!string.IsNullOrWhiteSpace(drwPath))
            {
                partName = Path.GetFileNameWithoutExtension(drwPath);
                return !string.IsNullOrWhiteSpace(partName);
            }

            partName = Path.GetFileNameWithoutExtension(model.GetTitle() ?? "");
            return !string.IsNullOrWhiteSpace(partName);
        }
    }
}
