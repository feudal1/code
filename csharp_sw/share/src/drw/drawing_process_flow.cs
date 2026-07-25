using System;
using System.Collections.Generic;
using System.IO;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    /// <summary>
    /// 钣金工艺流程：写入零件/工程图自定义属性「工艺流程」；newdrw 首次出图时在工程图左下角插入链接该属性的注释。
    /// </summary>
    public static class drawing_process_flow
    {
        public const string ProcessFlowPropertyName = "工艺流程";
        public const string ProcessFlowNotePrefix = "工艺流程：";
        /// <summary>工程图 sheet 注释：前缀 + 链接工程图文档自定义属性「工艺流程」。</summary>
        public static string ProcessFlowNoteLinkText =>
            $"{ProcessFlowNotePrefix}$PRP:\"{ProcessFlowPropertyName}\"";
        public const string PaintNotePrefix = "喷漆：";
        public const string PaintColorPropertyName = "喷漆颜色";
        public const string ArcPullHoleNoteText = "可能拉孔";

        private const string NoteFontName = "宋体";
        /// <summary>A4 横向左下角（米），工艺流程/喷漆注释叠放。</summary>
        private const double NoteAnchorX = 0.015;
        private const double PaintNoteY = 0.022;
        private const double ProcessFlowNoteY = 0.032;
        private const double ArcPullHoleNoteY = 0.042;
        /// <summary>基准字高 3.5 mm。</summary>
        private const double CharHeightM = 0.0035;

        private static readonly string[] PaintColorCustomPropertyKeys =
        {
            PaintColorPropertyName,
            "颜色",
            "Paint Color",
        };

        /// <summary>
        /// 独立命令入口：当前文档为工程图或零件时，解析引用关系并更新「工艺流程」属性（与 newdrw 共用 <see cref="ApplyToDrawing"/>，不插入 sheet 注释）。
        /// </summary>
        public static void run(SldWorks swApp, ModelDoc2 activeDoc, string? assemblyPath = null)
        {
            if (swApp == null || activeDoc == null)
            {
                Console.WriteLine("[process_flow] SolidWorks 或活动文档为空。");
                return;
            }

            int docType = activeDoc.GetType();
            if (docType == (int)swDocumentTypes_e.swDocDRAWING)
            {
                RunForDrawing(swApp, activeDoc, assemblyPath);
                return;
            }

            if (docType == (int)swDocumentTypes_e.swDocPART)
            {
                RunForPart(swApp, activeDoc, assemblyPath);
                return;
            }

            NotifyUser(swApp, "请在零件或工程图文档中执行「生成工艺流程」。");
        }

        static void RunForDrawing(SldWorks swApp, ModelDoc2 drawingDoc, string? assemblyPath)
        {
            if (!drw2dwg.TryGetReferencedDocument(drawingDoc, out ModelDoc2 refDoc))
            {
                string msg = "无法从工程图视图读取引用模型，请确认工程图已放置零件视图。";
                Console.WriteLine($"[process_flow] {msg}");
                NotifyUser(swApp, msg);
                return;
            }

            if (refDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                string msg = "工艺流程仅支持钣金零件工程图，当前视图引用不是零件。";
                Console.WriteLine($"[process_flow] {msg}");
                NotifyUser(swApp, msg);
                return;
            }

            ApplyToDrawing(swApp, refDoc, drawingDoc, assemblyPath, insertDrawingNotes: false);
            SaveDrawingQuiet(drawingDoc);
        }

        static void RunForPart(SldWorks swApp, ModelDoc2 partDoc, string? assemblyPath)
        {
            string partPath = partDoc.GetPathName()?.Trim() ?? string.Empty;
            if (partPath.Length == 0 || !File.Exists(partPath))
            {
                string msg = "当前零件尚未保存到磁盘，请先保存后再生成工艺流程。";
                Console.WriteLine($"[process_flow] {msg}");
                NotifyUser(swApp, msg);
                return;
            }

            string drwPath = Path.ChangeExtension(partPath, ".slddrw") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(drwPath) || !File.Exists(drwPath))
            {
                string msg = $"找不到同名工程图：{drwPath}，请先执行 newdrw 创建工程图。";
                Console.WriteLine($"[process_flow] {msg}");
                NotifyUser(swApp, msg);
                return;
            }

            ModelDoc2? drawingDoc = FindOpenDocumentByPath(swApp, drwPath);
            if (drawingDoc == null)
            {
                int openErrors = 0;
                int openWarnings = 0;
                drawingDoc = swApp.OpenDoc6(
                    drwPath,
                    (int)swDocumentTypes_e.swDocDRAWING,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref openErrors,
                    ref openWarnings) as ModelDoc2;
            }

            if (drawingDoc == null)
            {
                string msg = $"无法打开工程图：{drwPath}";
                Console.WriteLine($"[process_flow] {msg}");
                NotifyUser(swApp, msg);
                return;
            }

            ApplyToDrawing(swApp, partDoc, drawingDoc, assemblyPath, insertDrawingNotes: false);
            SaveDrawingQuiet(drawingDoc);
        }

        static void SaveDrawingQuiet(ModelDoc2 drawingDoc)
        {
            if (!PartCustomProperties.TrySavePartSilent(drawingDoc, out string? saveWarn)
                && !string.IsNullOrWhiteSpace(saveWarn))
            {
                Console.WriteLine($"[process_flow] 工程图保存: {saveWarn}");
            }
        }

        static void NotifyUser(SldWorks swApp, string message)
        {
            try
            {
                swApp.SendMsgToUser(message);
            }
            catch
            {
                // ignore UI failures
            }
        }

        /// <summary>圆弧折弯距不足时在工程图 sheet 左上角插入「可能拉孔」。</summary>
        public static void InsertArcPullHoleWarningNote(ModelDoc2 drawingDoc)
        {
            if (drawingDoc == null || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            InsertOrReplaceSheetNote(drawingDoc, ArcPullHoleNoteText, NoteAnchorX, ArcPullHoleNoteY);
        }

        /// <summary>
        /// 解析零件工艺步骤，写入「工艺流程」自定义属性；<paramref name="insertDrawingNotes"/> 为 true 时在工程图 sheet 左上角插入链接工程图「工艺流程」属性的注释（newdrw 首次出图）。
        /// </summary>
        public static void ApplyToDrawing(
            SldWorks swApp,
            ModelDoc2 partDoc,
            ModelDoc2 drawingDoc,
            string? assemblyPath = null,
            bool insertDrawingNotes = false)
        {
            if (swApp == null || partDoc == null || drawingDoc == null
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            try
            {
                ProcessFlowContext ctx = BuildContext(swApp, partDoc, assemblyPath);
                string processFlowValue = BuildProcessFlowPropertyValue(ctx);
                UpdateProcessFlowCustomProperties(partDoc, drawingDoc, ctx, processFlowValue);

                if (!insertDrawingNotes)
                {
                    Console.WriteLine($"[process_flow] 属性「{ProcessFlowPropertyName}」={processFlowValue}");
                    return;
                }

                string processFlowNoteText = ProcessFlowNoteLinkText;
                string? paintNoteText = ctx.HasPaint
                    ? BuildPaintNoteText(ctx.PaintColor)
                    : null;

                var drawing = (DrawingDoc)drawingDoc;
                ActivateDrawingSheetSpace(drawing, drawingDoc);

                RemoveManagedSheetNotes(drawingDoc, drawing);
                InsertOrReplaceSheetNote(drawingDoc, processFlowNoteText, NoteAnchorX, ProcessFlowNoteY);

                if (!string.IsNullOrWhiteSpace(paintNoteText))
                {
                    InsertOrReplaceSheetNote(drawingDoc, paintNoteText, NoteAnchorX, PaintNoteY);
                }

                Console.WriteLine($"[process_flow] 注释={processFlowNoteText}，属性「{ProcessFlowPropertyName}」={processFlowValue}");
                if (!string.IsNullOrWhiteSpace(paintNoteText))
                {
                    Console.WriteLine($"[process_flow] {paintNoteText}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[process_flow] 写入工艺流程失败：{ex.Message}");
            }
        }

        static string BuildProcessFlowPropertyValue(ProcessFlowContext ctx)
            => string.Join("-", ctx.Steps);

        static void UpdateProcessFlowCustomProperties(
            ModelDoc2 partDoc,
            ModelDoc2? drawingDoc,
            ProcessFlowContext ctx,
            string processFlowValue)
        {
            PartCustomProperties.TryWriteCustomInfoText(
                partDoc,
                ProcessFlowPropertyName,
                processFlowValue,
                out _);

            if (drawingDoc != null)
            {
                PartCustomProperties.TryWriteCustomInfoText(
                    drawingDoc,
                    ProcessFlowPropertyName,
                    processFlowValue,
                    out _);
            }

            if (!ctx.HasPaint || string.IsNullOrWhiteSpace(ctx.PaintColor))
            {
                return;
            }

            PartCustomProperties.TryWriteCustomInfoText(
                partDoc,
                PaintColorPropertyName,
                ctx.PaintColor,
                out _);
            if (drawingDoc != null)
            {
                PartCustomProperties.TryWriteCustomInfoText(
                    drawingDoc,
                    PaintColorPropertyName,
                    ctx.PaintColor,
                    out _);
            }
        }

        /// <summary>从零件/装配体文档自定义属性读取喷漆颜色（已废弃：请用 <see cref="PaintedPartVectorStore.GetPaintColorByFilePath"/>）。</summary>
        public static string ReadPaintColorFromModel(ModelDoc2? model, string? referencedConfiguration = null)
            => TryGetPaintColorFromModel(model, referencedConfiguration);

        static string TryGetPaintColorFromModel(ModelDoc2? model, string? referencedConfiguration = null)
        {
            string path = model?.GetPathName()?.Trim() ?? string.Empty;
            return path.Length > 0 ? PaintedPartVectorStore.GetPaintColorByFilePath(path) : string.Empty;
        }

        /// <summary>
        /// 零件工程图是否含焊接工艺：优先读「工艺流程」自定义属性；未写入时按 <see cref="BuildContext"/> 判定。
        /// </summary>
        public static bool HasWeldingProcessStep(
            SldWorks? swApp,
            ModelDoc2 partDoc,
            ModelDoc2? drawingDoc = null,
            string? assemblyPath = null)
        {
            if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                return false;
            }

            if (TryReadProcessFlowProperty(partDoc, drawingDoc, out string processFlowValue)
                && ProcessFlowValueContainsWelding(processFlowValue))
            {
                return true;
            }

            if (swApp == null)
            {
                return false;
            }

            ProcessFlowContext ctx = BuildContext(swApp, partDoc, assemblyPath);
            return ctx.Steps.Contains("焊接");
        }

        static bool TryReadProcessFlowProperty(
            ModelDoc2 partDoc,
            ModelDoc2? drawingDoc,
            out string processFlowValue)
        {
            processFlowValue = string.Empty;
            foreach (ModelDoc2? doc in new[] { drawingDoc, partDoc })
            {
                if (doc == null)
                {
                    continue;
                }

                string raw = TryGetProcessFlowCustomProperty(doc);
                if (raw.Length > 0)
                {
                    processFlowValue = raw;
                    return true;
                }
            }

            return false;
        }

        static string TryGetProcessFlowCustomProperty(ModelDoc2 model)
        {
            foreach (string scope in new[] { string.Empty, "Default" })
            {
                try
                {
                    string raw = model.GetCustomInfoValue(scope, ProcessFlowPropertyName)?.Trim() ?? string.Empty;
                    if (raw.Length > 0)
                    {
                        return raw;
                    }
                }
                catch
                {
                    // ignored
                }
            }

            return string.Empty;
        }

        static bool ProcessFlowValueContainsWelding(string processFlowValue)
        {
            string value = processFlowValue?.Trim() ?? string.Empty;
            if (value.Length == 0)
            {
                return false;
            }

            foreach (string step in value.Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = step.Trim();
                if (trimmed.Equals("焊接", StringComparison.Ordinal)
                    || trimmed.StartsWith("焊接", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>解析零件喷漆状态与颜色（零件自定义属性 + 喷漆装配体祖先 + SPCC/冷轧等非不锈钢钣金默认，与工艺流程注释同源）。</summary>
        public static PartPaintInfo ResolvePaintInfo(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string? assemblyPath = null)
        {
            ProcessFlowContext ctx = BuildContext(swApp, partDoc, assemblyPath);
            return new PartPaintInfo
            {
                IsPainted = ctx.HasPaint,
                PaintColor = ctx.PaintColor?.Trim() ?? string.Empty,
            };
        }

        /// <summary>解析装配体是否为喷漆件及喷漆颜色（向量库）。</summary>
        public static AssemblyPaintInfo ResolveAssemblyPaintInfo(ModelDoc2 asmDoc)
        {
            string asmPath = asmDoc?.GetPathName()?.Trim() ?? string.Empty;
            PaintedPartVectorStore.Initialize();
            bool inVectorStore = !string.IsNullOrWhiteSpace(asmPath)
                && PaintedPartVectorStore.TryIsPaintedPart(asmPath, out bool isPainted)
                && isPainted;
            string paintColor = inVectorStore
                ? PaintedPartVectorStore.GetPaintColorByFilePath(asmPath).Trim()
                : string.Empty;

            // 精确匹配未命中时，使用向量库语义搜索已注册的喷漆装配体
            if (!inVectorStore
                && !string.IsNullOrWhiteSpace(asmPath)
                && PaintedPartVectorStore.TryFindPaintedAssembly(asmPath, out var vectorHit, threshold: 0.75))
            {
                inVectorStore = true;
                paintColor = vectorHit.PaintColor;
            }

            return new AssemblyPaintInfo
            {
                IsPainted = inVectorStore,
                PaintColor = paintColor,
            };
        }

        /// <summary>
        /// 装配体工程图（1008）：若为喷漆件，写入工程图「喷漆颜色」并在 sheet 左上角插入喷漆注释（与 newdrw 注释样式一致）。
        /// </summary>
        public static void ApplyPaintColorToAssemblyDrawing(
            ModelDoc2 asmDoc,
            ModelDoc2 drawingDoc,
            bool insertDrawingNote = true)
        {
            if (asmDoc == null || drawingDoc == null
                || drawingDoc.GetType() != (int)swDocumentTypes_e.swDocDRAWING)
            {
                return;
            }

            AssemblyPaintInfo paintInfo = ResolveAssemblyPaintInfo(asmDoc);
            if (!paintInfo.IsPainted)
            {
                Console.WriteLine("[process_flow] 装配体非喷漆件，跳过喷漆注释。");
                return;
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(paintInfo.PaintColor))
                {
                    PartCustomProperties.TryWriteCustomInfoText(
                        asmDoc,
                        PaintColorPropertyName,
                        paintInfo.PaintColor,
                        out _);
                    PartCustomProperties.TryWriteCustomInfoText(
                        drawingDoc,
                        PaintColorPropertyName,
                        paintInfo.PaintColor,
                        out _);
                }

                if (!insertDrawingNote)
                {
                    Console.WriteLine(
                        $"[process_flow] 装配体喷漆颜色属性={paintInfo.PaintColor?.Trim() ?? string.Empty}");
                    return;
                }

                string paintNoteText = BuildPaintNoteText(paintInfo.PaintColor);
                var drawing = (DrawingDoc)drawingDoc;
                ActivateDrawingSheetSpace(drawing, drawingDoc);
                InsertOrReplaceSheetNote(drawingDoc, paintNoteText, NoteAnchorX, PaintNoteY);
                Console.WriteLine($"[process_flow] 装配体工程图 {paintNoteText}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[process_flow] 装配体喷漆注释失败：{ex.Message}");
            }
        }

        internal static ProcessFlowContext BuildContext(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string? assemblyPath)
        {
            var ctx = new ProcessFlowContext();
            ctx.Steps.Add("下料");

            if (checkk_factor.CountSheetMetalBends(partDoc) > 0)
            {
                ctx.Steps.Add("折弯");
            }

            var tapAccepted = new List<string>();
            var tapRejected = new List<string>();
            if (threadhol_dim.PartHasTapHoleProcessStep(partDoc, tapAccepted, tapRejected))
            {
                ctx.Steps.Add("攻牙");
                foreach (string source in tapAccepted)
                {
                    Console.WriteLine($"[process_flow] 攻牙来源: {source}");
                }
            }

            foreach (string ignored in tapRejected)
            {
                Console.WriteLine($"[process_flow] 攻牙候选已忽略: {ignored}");
            }

            if (tapAccepted.Count == 0 && tapRejected.Count == 0)
            {
                Console.WriteLine("[process_flow] 攻牙判定: 否（无螺纹/孔向导候选特征）");
            }
            else if (tapAccepted.Count == 0)
            {
                Console.WriteLine(
                    $"[process_flow] 攻牙判定: 否（{tapRejected.Count} 个候选均不符合攻牙条件）");
            }

            int bodyCount = CountSolidBodies(partDoc);
            bool underPaintedAssembly = TryResolveUnderPaintedAssembly(
                swApp,
                partDoc,
                assemblyPath,
                out string ancestorPaintColor);
            bool defaultSpccSheetMetalPaint = asm2bom.IsDefaultPaintSheetMetalPart(partDoc);

            ctx.HasPaint = underPaintedAssembly || defaultSpccSheetMetalPaint;
            string partPath = partDoc.GetPathName()?.Trim() ?? string.Empty;
            ctx.PaintColor = partPath.Length > 0
                ? PaintedPartVectorStore.GetPaintColorByFilePath(partPath)
                : string.Empty;
            if (string.IsNullOrWhiteSpace(ctx.PaintColor))
            {
                ctx.PaintColor = ancestorPaintColor?.Trim() ?? string.Empty;
            }

            if (defaultSpccSheetMetalPaint && !underPaintedAssembly)
            {
                Console.WriteLine("[process_flow] 喷漆判定: 是（SPCC/冷轧等非不锈钢钣金默认含喷漆工艺）");
            }

            bool needsWelding = bodyCount > 1 || underPaintedAssembly;
            if (needsWelding)
            {
                ctx.Steps.Add("焊接");
            }

            if (ctx.HasPaint)
            {
                ctx.Steps.Add(BuildPaintStepLabel(ctx.PaintColor));
            }

            return ctx;
        }

        static string BuildPaintStepLabel(string paintColor)
        {
            string color = paintColor?.Trim() ?? string.Empty;
            return color.Length > 0 ? $"喷漆({color})" : "喷漆";
        }

        static string BuildPaintNoteText(string paintColor)
        {
            string color = paintColor?.Trim() ?? string.Empty;
            return color.Length > 0 ? $"{PaintNotePrefix}{color}" : PaintNotePrefix.TrimEnd('：');
        }

        static int CountSolidBodies(ModelDoc2 partDoc)
        {
            if (partDoc is not PartDoc part)
            {
                return 0;
            }

            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
            return bodies?.Length ?? 0;
        }

        static bool TryResolveUnderPaintedAssembly(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string? assemblyPath,
            out string paintColor)
        {
            paintColor = string.Empty;
            PaintedPartVectorStore.Initialize();
            HashSet<string> paintedNameSet = PaintedPartVectorStore.LoadPaintedDocumentNameSet();
            if (paintedNameSet.Count == 0)
            {
                return false;
            }

            string partPath = partDoc.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(partPath))
            {
                return false;
            }

            foreach (string candidateAssemblyPath in CollectAssemblyPathCandidates(swApp, partDoc, assemblyPath))
            {
                if (TryFindPartUnderPaintedAssembly(
                        swApp,
                        candidateAssemblyPath,
                        partPath,
                        paintedNameSet,
                        out paintColor))
                {
                    return true;
                }
            }

            return false;
        }

        static IEnumerable<string> CollectAssemblyPathCandidates(
            SldWorks swApp,
            ModelDoc2 partDoc,
            string? assemblyPath)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();
            void TryAdd(string? path)
            {
                string trimmed = path?.Trim() ?? string.Empty;
                if (trimmed.Length == 0 || !File.Exists(trimmed) || !seen.Add(trimmed))
                {
                    return;
                }

                ordered.Add(trimmed);
            }

            TryAdd(assemblyPath);
            TryAdd(TryResolveAssemblyPathFromPartProperty(swApp, partDoc));
            foreach (string openPath in CollectOpenAssemblyPathsContainingPart(swApp, partDoc))
            {
                TryAdd(openPath);
            }

            return ordered;
        }

        static string TryResolveAssemblyPathFromPartProperty(SldWorks swApp, ModelDoc2 partDoc)
        {
            string assemblyName = PartCustomProperties.ReadBelongingAssemblyCustomProperty(partDoc)?.Trim() ?? string.Empty;
            if (assemblyName.Length == 0)
            {
                return string.Empty;
            }

            foreach (string openPath in EnumerateOpenAssemblyPaths(swApp))
            {
                string openName = Path.GetFileNameWithoutExtension(openPath);
                if (string.Equals(openName, assemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    return openPath;
                }
            }

            return string.Empty;
        }

        static IEnumerable<string> CollectOpenAssemblyPathsContainingPart(SldWorks swApp, ModelDoc2 partDoc)
        {
            string partPath = partDoc.GetPathName()?.Trim() ?? string.Empty;
            if (partPath.Length == 0)
            {
                yield break;
            }

            foreach (string asmPath in EnumerateOpenAssemblyPaths(swApp))
            {
                ModelDoc2? asmDoc = FindOpenDocumentByPath(swApp, asmPath);
                if (asmDoc is not AssemblyDoc assemblyDoc)
                {
                    continue;
                }

                if (AssemblyContainsPartPath(assemblyDoc, partPath))
                {
                    yield return asmPath;
                }
            }
        }

        static IEnumerable<string> EnumerateOpenAssemblyPaths(SldWorks swApp)
        {
            ModelDoc2? doc = swApp.IGetFirstDocument2() as ModelDoc2;
            while (doc != null)
            {
                if (doc.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY)
                {
                    string path = doc.GetPathName()?.Trim() ?? string.Empty;
                    if (path.Length > 0)
                    {
                        yield return path;
                    }
                }

                doc = doc.GetNext() as ModelDoc2;
            }
        }

        static ModelDoc2? FindOpenDocumentByPath(SldWorks swApp, string fullPath)
        {
            ModelDoc2? doc = swApp.IGetFirstDocument2() as ModelDoc2;
            while (doc != null)
            {
                if (PathsEquivalent(doc.GetPathName(), fullPath))
                {
                    return doc;
                }

                doc = doc.GetNext() as ModelDoc2;
            }

            return null;
        }

        static bool AssemblyContainsPartPath(AssemblyDoc assemblyDoc, string targetPartPath)
        {
            object[]? topComponents = assemblyDoc.GetComponents(false) as object[];
            if (topComponents == null)
            {
                return false;
            }

            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 comp && AssemblyTreeContainsPartPath(comp, targetPartPath))
                {
                    return true;
                }
            }

            return false;
        }

        static bool AssemblyTreeContainsPartPath(Component2 component, string targetPartPath)
        {
            if (!TryGetComponentDiskPath(component, out string componentPath))
            {
                return false;
            }

            if (PathsEquivalent(componentPath, targetPartPath))
            {
                return true;
            }

            object[]? children = component.GetChildren() as object[];
            if (children == null)
            {
                return false;
            }

            foreach (object childObj in children)
            {
                if (childObj is Component2 child && AssemblyTreeContainsPartPath(child, targetPartPath))
                {
                    return true;
                }
            }

            return false;
        }

        static bool TryFindPartUnderPaintedAssembly(
            SldWorks swApp,
            string assemblyPath,
            string targetPartPath,
            HashSet<string> paintedNameSet,
            out string paintColor)
        {
            paintColor = string.Empty;
            ModelDoc2? asmDoc = FindOpenDocumentByPath(swApp, assemblyPath);
            if (asmDoc is not AssemblyDoc assemblyDoc)
            {
                return false;
            }

            object[]? topComponents = assemblyDoc.GetComponents(false) as object[];
            if (topComponents == null)
            {
                return false;
            }

            foreach (object compObj in topComponents)
            {
                if (compObj is Component2 comp
                    && TryFindPartUnderPaintedAssembly(
                        comp,
                        targetPartPath,
                        false,
                        null,
                        paintedNameSet,
                        out bool found,
                        out paintColor)
                    && found)
                {
                    return true;
                }
            }

            paintColor = string.Empty;
            return false;
        }

        static bool TryFindPartUnderPaintedAssembly(
            Component2 component,
            string targetPartPath,
            bool inPaintedBranch,
            Component2? paintedAncestor,
            HashSet<string> paintedNameSet,
            out bool found,
            out string paintColor)
        {
            found = false;
            paintColor = string.Empty;
            if (component == null)
            {
                return false;
            }

            if (!TryGetComponentDiskPath(component, out string componentPath))
            {
                return false;
            }

            bool paintedAssembly = componentPath.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase)
                && PaintedPartVectorStore.IsFileMarkedAsPainted(componentPath, paintedNameSet);
            bool branch = inPaintedBranch || paintedAssembly;
            Component2? branchPaintedAncestor = paintedAssembly ? component : paintedAncestor;

            if (PathsEquivalent(componentPath, targetPartPath))
            {
                found = branch;
                if (found)
                {
                    paintColor = TryGetPaintColorFromComponent(component);
                    if (string.IsNullOrWhiteSpace(paintColor) && branchPaintedAncestor != null)
                    {
                        paintColor = TryGetPaintColorFromComponent(branchPaintedAncestor);
                    }
                }

                return true;
            }

            object[]? children = component.GetChildren() as object[];
            if (children == null)
            {
                return false;
            }

            foreach (object childObj in children)
            {
                if (childObj is not Component2 child)
                {
                    continue;
                }

                if (TryFindPartUnderPaintedAssembly(
                        child,
                        targetPartPath,
                        branch,
                        branchPaintedAncestor,
                        paintedNameSet,
                        out found,
                        out paintColor))
                {
                    return true;
                }
            }

            return false;
        }

        static bool TryGetComponentDiskPath(Component2 component, out string path)
        {
            path = component.GetPathName()?.Trim() ?? string.Empty;
            if (path.Length > 0)
            {
                return true;
            }

            try
            {
                ModelDoc2? doc = component.GetModelDoc2() as ModelDoc2;
                path = doc?.GetPathName()?.Trim() ?? string.Empty;
            }
            catch
            {
                path = string.Empty;
            }

            return path.Length > 0;
        }

        static string TryGetPaintColorFromComponent(Component2 component)
        {
            if (component == null)
            {
                return string.Empty;
            }

            return TryGetComponentDiskPath(component, out string componentPath)
                ? PaintedPartVectorStore.GetPaintColorByFilePath(componentPath)
                : string.Empty;
        }

        /// <summary>切换到图纸坐标系（非活动视图），InsertNote 才会落在 sheet 上。</summary>
        static void ActivateDrawingSheetSpace(DrawingDoc drawing, ModelDoc2 drawingDoc)
        {
            drawing.ActivateSheet(string.Empty);
            try
            {
                drawing.ActivateView(string.Empty);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[process_flow] ActivateView(\"\") 失败：{ex.Message}");
            }

            drawingDoc.ClearSelection2(true);
        }

        static void RemoveManagedSheetNotes(ModelDoc2 drawingDoc, DrawingDoc drawing)
        {
            Sheet? sheet = drawing.GetCurrentSheet() as Sheet;
            if (sheet == null)
            {
                return;
            }

            object[]? views = sheet.GetViews() as object[];
            if (views == null || views.Length == 0)
            {
                return;
            }

            foreach (object viewObj in views)
            {
                if (viewObj is View view)
                {
                    RemoveManagedNotesFromView(drawingDoc, view);
                }
            }

            drawingDoc.ClearSelection2(true);
        }

        static void RemoveManagedNotesFromView(ModelDoc2 drawingDoc, View view)
        {
            object[]? annotations = view.GetAnnotations() as object[];
            if (annotations == null)
            {
                return;
            }

            foreach (object annObj in annotations)
            {
                if (annObj is not Annotation annotation)
                {
                    continue;
                }

                if (annotation.GetType() != (int)swAnnotationType_e.swNote)
                {
                    continue;
                }

                if (annotation.GetSpecificAnnotation() is not Note note)
                {
                    continue;
                }

                string text = note.GetText()?.Trim() ?? string.Empty;
                if (!IsManagedProcessFlowNote(text)
                    && !text.StartsWith(PaintNotePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    annotation.Select2(false, 0);
                    drawingDoc.EditDelete();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[process_flow] 删除旧注释失败：{ex.Message}");
                }
            }
        }

        static bool IsManagedProcessFlowNote(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            if (text.StartsWith(ProcessFlowNotePrefix, StringComparison.Ordinal))
            {
                return true;
            }

            return text.IndexOf("$PRP:\"" + ProcessFlowPropertyName + "\"", StringComparison.Ordinal) >= 0;
        }

        static void InsertOrReplaceSheetNote(ModelDoc2 drawingDoc, string text, double x, double y)
        {
            if (drawingDoc is DrawingDoc drawing)
            {
                ActivateDrawingSheetSpace(drawing, drawingDoc);
            }

            object? noteObj = drawingDoc.InsertNote(text);
            if (noteObj is not Note note)
            {
                Console.WriteLine($"[process_flow] InsertNote 失败：{text}");
                return;
            }

            Annotation? annotation = note.GetAnnotation() as Annotation;
            if (annotation == null)
            {
                return;
            }

            try
            {
                annotation.SetLeader3(
                    (int)swLeaderStyle_e.swNO_LEADER,
                    0,
                    true,
                    false,
                    false,
                    false);
            }
            catch
            {
                // ignored
            }

            try
            {
                annotation.SetPosition(x, y, 0.0);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[process_flow] SetPosition 失败：{ex.Message}");
            }

            try
            {
                note.LockPosition = true;
            }
            catch
            {
                // ignored
            }

            ApplyNoteTextFormat(drawingDoc, note, annotation);
        }

        static void ApplyNoteTextFormat(ModelDoc2 drawingDoc, Note note, Annotation annotation)
        {
            TextFormat? textFormat = drawingDoc.GetUserPreferenceTextFormat(
                (int)swUserPreferenceTextFormat_e.swDetailingNoteTextFormat) as TextFormat;
            textFormat ??= annotation.GetTextFormat(0) as TextFormat;
            if (textFormat == null)
            {
                return;
            }

            int targetPts = (int)Math.Round(CharHeightM * 1000.0 / 25.4 * 72.0);
            textFormat.CharHeight = CharHeightM;
            textFormat.CharHeightInPts = targetPts;
            textFormat.TypeFaceName = NoteFontName;

            try
            {
                note.SetHeight(CharHeightM);
                note.SetHeightInPoints(targetPts);
            }
            catch
            {
                // ignored
            }

            annotation.ISetTextFormat(0, true, null);
            annotation.SetTextFormat(-1, false, textFormat);
            annotation.SetTextFormat(0, false, textFormat);
        }

        static bool PathsEquivalent(string? pathA, string? pathB)
        {
            string a = pathA?.Trim() ?? string.Empty;
            string b = pathB?.Trim() ?? string.Empty;
            if (a.Length == 0 || b.Length == 0)
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(a),
                    Path.GetFullPath(b),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        public sealed class PartPaintInfo
        {
            public bool IsPainted { get; set; }
            public string PaintColor { get; set; } = string.Empty;
        }

        public sealed class AssemblyPaintInfo
        {
            public bool IsPainted { get; set; }
            public string PaintColor { get; set; } = string.Empty;
        }

        internal sealed class ProcessFlowContext
        {
            public List<string> Steps { get; } = new List<string>();
            public bool HasPaint { get; set; }
            public string PaintColor { get; set; } = string.Empty;
        }
    }
}
