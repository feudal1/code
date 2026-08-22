using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public sealed class AssemblyFaceEdgeSemantic
    {
        public int EdgeIndex { get; set; }
        public string EdgeType { get; set; } = "";
        public double LengthMm { get; set; }
        public bool IsCircular { get; set; }
        public bool IsLine { get; set; }
        public double? CircleRadiusMm { get; set; }
        public bool IsOuterLoop { get; set; }
    }

    public sealed class AssemblyFaceSemantic
    {
        public int BodyIndex { get; set; }
        public int FaceIndex { get; set; }
        public string SurfaceType { get; set; } = "";
        public double AreaMm2 { get; set; }
        public double[] NormalAsm { get; set; } = Array.Empty<double>();
        public double[] PointOnFaceAsm { get; set; } = Array.Empty<double>();
        public string DominantNormalAxis { get; set; } = "";
        public bool IsExterior { get; set; }
        public bool IsMateCandidate { get; set; }
        public string GuessedRole { get; set; } = "";
        public int CircularEdgeCount { get; set; }
        public int StraightEdgeCount { get; set; }
        public int InnerLoopCount { get; set; }
        public List<AssemblyFaceEdgeSemantic> Edges { get; set; } = new List<AssemblyFaceEdgeSemantic>();
    }

    public sealed class AssemblyComponentFaceSemantics
    {
        public string ComponentName { get; set; } = "";
        public string ComponentPath { get; set; } = "";
        public string ComponentInstancePath { get; set; } = "";
        public string PartCategoryType { get; set; } = "";
        public string FunctionalComponentType { get; set; } = "";
        public List<AssemblyFaceSemantic> Faces { get; set; } = new List<AssemblyFaceSemantic>();
    }

    public sealed class AssemblyFaceSemanticsOptions
    {
        public string? Keyword { get; set; }
        /// <summary>仅扫描实例路径中含该关键字的子装配体下的零件（如 593.5装配中间杆）。</summary>
        public string? ScopeComponentKeyword { get; set; }
        /// <summary>由 <see cref="Collect"/> 填充：keyword 解析为子装配体 scope 时的有效关键字。</summary>
        public string? ResolvedScopeKeyword { get; set; }
        /// <summary>由 <see cref="Collect"/> 填充：<c>part</c> / <c>subassembly</c> / 空。</summary>
        public string? ResolvedKeywordMode { get; set; }
        public bool IncludeInternal { get; set; }
        public bool MateCandidatesOnly { get; set; } = true;
        public double MinAreaMm2 { get; set; } = 5.0;
        /// <summary>为 false 时仅统计边数量，不收集每条边的几何明细（减小 AI 载荷）。</summary>
        public bool IncludeEdgeDetails { get; set; }

        /// <summary>可选日志回调（桥接层传入 <c>PluginRuntimeLog.WriteLine</c>，确保写入 AppData 日志文件）。</summary>
        public Action<string>? Log { get; set; }

        /// <summary>扫描进行中每隔多少毫秒输出一次心跳（0=关闭，默认 60000）。</summary>
        public int HeartbeatIntervalMs { get; set; } = 60_000;

        /// <summary>为 true 时对轻化零件调用 <c>SetSuppression2</c> 完全解析（可能极慢或卡死，默认 false 跳过未加载零件）。</summary>
        public bool ResolveLightweight { get; set; }
    }

    /// <summary>扫描装配体各零件拓扑面，输出装配坐标系下的面积、法向、边属性与配合面角色猜测。</summary>
    public static class AssemblyFaceSemanticsScanner
    {
        private const double TubeSideAreaThresholdMm2 = 500.0;

        [ThreadStatic]
        private static CollectTrace? _activeTrace;

        private sealed class CollectTrace : IDisposable
        {
            private readonly Action<string> _emit;
            private readonly Stopwatch _sw = Stopwatch.StartNew();
            private readonly System.Threading.Timer? _heartbeat;
            private volatile string _step = "init";
            private volatile string _detail = "";

            public static CollectTrace Start(AssemblyFaceSemanticsOptions options)
            {
                var trace = new CollectTrace(options);
                _activeTrace = trace;
                return trace;
            }

            private CollectTrace(AssemblyFaceSemanticsOptions options)
            {
                _emit = options.Log ?? DefaultEmit;
                int intervalMs = options.HeartbeatIntervalMs;
                if (intervalMs > 0)
                {
                    _heartbeat = new System.Threading.Timer(_ => EmitHeartbeat(), null, intervalMs, intervalMs);
                }
            }

            public void SetStep(string step, string detail = "")
            {
                _step = step ?? "";
                _detail = detail ?? "";
            }

            public void Log(string message) =>
                _emit($"[AssemblyFaceSemantics +{_sw.ElapsedMilliseconds}ms] {message}");

            private void EmitHeartbeat() =>
                _emit(
                    $"[AssemblyFaceSemantics +{_sw.ElapsedMilliseconds}ms] ♥ HEARTBEAT step={_step}"
                    + (string.IsNullOrEmpty(_detail) ? "" : $" | {_detail}"));

            public void Dispose()
            {
                _heartbeat?.Dispose();
                if (ReferenceEquals(_activeTrace, this))
                {
                    _activeTrace = null;
                }
            }

            private static void DefaultEmit(string line)
            {
                Console.WriteLine(line);
                Debug.WriteLine(line);
            }
        }

        private static void SetCollectStep(string step, string detail = "") =>
            _activeTrace?.SetStep(step, detail);

        private static void LogCollect(string message)
        {
            if (_activeTrace != null)
            {
                _activeTrace.Log(message);
            }
            else
            {
                DefaultLog(message);
            }
        }

        private static void DefaultLog(string message)
        {
            string line = $"[AssemblyFaceSemantics] {message}";
            Console.WriteLine(line);
            Debug.WriteLine(line);
        }

        public static List<AssemblyComponentFaceSemantics> Collect(
            SldWorks swApp,
            ModelDoc2 assemblyDoc,
            AssemblyFaceSemanticsOptions options,
            out string? errorMessage)
        {
            errorMessage = null;
            var result = new List<AssemblyComponentFaceSemantics>();
            options ??= new AssemblyFaceSemanticsOptions();

            using var trace = CollectTrace.Start(options);

            if (swApp == null || assemblyDoc == null)
            {
                errorMessage = "SolidWorks 或装配体未就绪";
                return result;
            }

            if (assemblyDoc.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                errorMessage = "当前活动文档不是装配体";
                return result;
            }

            SetCollectStep("Collect.开始", "assembly_face_semantics.cs:Collect");
            LogCollect("Collect 开始");

            AssemblyDoc asmDoc = (AssemblyDoc)assemblyDoc;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            SetCollectStep("GetComponents", "assembly_face_semantics.cs:Collect → asmDoc.GetComponents");
            var getCompSw = Stopwatch.StartNew();
            object[]? raw = asmDoc.GetComponents(false) as object[];
            LogCollect($"GetComponents(false) 完成 count={raw?.Length ?? 0} (+{getCompSw.ElapsedMilliseconds}ms)");
            if (raw == null || raw.Length == 0)
            {
                errorMessage = "装配体无组件";
                return result;
            }

            string keyword = options.Keyword?.Trim() ?? "";
            string scopeKeyword = options.ScopeComponentKeyword?.Trim() ?? "";
            string partKeyword = keyword;
            SetCollectStep("ResolveKeywordFilter", "assembly_face_semantics.cs:ResolveKeywordFilter");
            var resolveSw = Stopwatch.StartNew();
            AssemblyComponentKeywordScope.ResolveKeywordFilter(
                raw,
                keyword,
                scopeKeyword,
                out scopeKeyword,
                out partKeyword,
                out string filterMode,
                out List<string> scopePrefixes);
            options.ResolvedScopeKeyword = !string.IsNullOrEmpty(scopeKeyword) && string.IsNullOrEmpty(options.ScopeComponentKeyword?.Trim())
                ? scopeKeyword
                : null;
            options.ResolvedKeywordMode = filterMode;
            LogCollect(
                $"ResolveKeywordFilter 完成 (+{resolveSw.ElapsedMilliseconds}ms) keyword=\"{keyword}\" scope=\"{scopeKeyword}\" partFilter=\"{partKeyword}\" mode={filterMode} prefixes={scopePrefixes.Count} components={raw.Length}");

            int scannedPartCount = 0;
            int matchedPartCount = 0;
            int loopIndex = 0;
            foreach (object obj in raw)
            {
                loopIndex++;
                SetCollectStep("ComponentLoop", $"foreach raw[{loopIndex}/{raw.Length}]");

                if (obj is not Component2 comp)
                {
                    continue;
                }

                if (comp.IsSuppressed())
                {
                    continue;
                }

                string compName = comp.Name2?.Trim() ?? "";
                SetCollectStep("BuildComponentInstancePath", $"comp={compName} loop={loopIndex}");
                string instancePath = AssemblyComponentKeywordScope.BuildComponentInstancePath(comp);

                if (scopePrefixes.Count > 0)
                {
                    if (!AssemblyComponentKeywordScope.InstancePathInScope(instancePath, scopePrefixes))
                    {
                        continue;
                    }
                }
                else if (!string.IsNullOrEmpty(scopeKeyword)
                    && instancePath.IndexOf(scopeKeyword, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                string compPathHint = AssemblyComponentKeywordScope.SafeComponentPath(comp);
                if (!string.IsNullOrEmpty(compPathHint)
                    && !compPathHint.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(partKeyword)
                    && !AssemblyComponentKeywordScope.PartOwnNameMatches(comp, compPathHint, partKeyword))
                {
                    continue;
                }

                matchedPartCount++;
                var partSw = Stopwatch.StartNew();
                SetCollectStep("Part.开始", $"[{matchedPartCount}] {instancePath}");
                LogCollect($"[{matchedPartCount}] 开始 {instancePath}");

                SetCollectStep("TryResolveLightweightComponent", $"[{matchedPartCount}] {instancePath}");
                var lwSw = Stopwatch.StartNew();
                if (options.ResolveLightweight)
                {
                    TryResolveLightweightComponent(comp);
                    LogCollect($"[{matchedPartCount}] 轻化解除 (+{lwSw.ElapsedMilliseconds}ms)");
                }
                else if (!comp.IsLoaded())
                {
                    LogCollect($"[{matchedPartCount}] 跳过未加载/轻化零件（ResolveLightweight=false）(+{lwSw.ElapsedMilliseconds}ms)");
                    continue;
                }

                scannedPartCount++;
                if (scannedPartCount % 20 == 0)
                {
                    LogCollect($"已解析 {scannedPartCount} 个零件实例…");
                }

                SetCollectStep("SafeGetModelDoc", $"[{matchedPartCount}] {instancePath}");
                var docSw = Stopwatch.StartNew();
                ModelDoc2? partDoc = SafeGetModelDoc(comp);
                LogCollect($"[{matchedPartCount}] GetModelDoc (+{docSw.ElapsedMilliseconds}ms) loaded={partDoc != null}");
                if (partDoc == null || partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    LogCollect($"[{matchedPartCount}] 跳过（非零件或未加载）(+{partSw.ElapsedMilliseconds}ms)");
                    continue;
                }

                string compPath = string.IsNullOrEmpty(compPathHint) ? AssemblyComponentKeywordScope.SafeComponentPath(comp) : compPathHint;

                string functionalType = "";
                string baseProfileType = "";
                if (MateAnnotationTopologyPart.TryGetFunctionallyRegisteredPartInfo(
                        compPath,
                        out RegisteredTopologyPartInfo topoInfo))
                {
                    functionalType = topoInfo.FunctionalComponentType?.Trim() ?? "";
                    baseProfileType = topoInfo.BaseProfileType?.Trim() ?? "";
                }

                string partFileName = Path.GetFileNameWithoutExtension(compPath);
                if (string.IsNullOrEmpty(partFileName))
                {
                    partFileName = Path.GetFileNameWithoutExtension(partDoc.GetTitle() ?? "");
                }

                var componentRow = new AssemblyComponentFaceSemantics
                {
                    ComponentName = compName,
                    ComponentPath = compPath,
                    ComponentInstancePath = instancePath,
                    PartCategoryType = InferPartCategory(baseProfileType, partFileName),
                    FunctionalComponentType = functionalType
                };

                var scanSw = Stopwatch.StartNew();
                SetCollectStep("ScanComponentFaces", $"[{matchedPartCount}] {partFileName}");
                ScanComponentFaces(
                    partDoc,
                    comp,
                    mathUtil,
                    componentRow,
                    options,
                    partFileName,
                    functionalType,
                    baseProfileType);
                LogCollect(
                    $"[{matchedPartCount}] ScanComponentFaces 完成 faces={componentRow.Faces.Count} (+{scanSw.ElapsedMilliseconds}ms, 零件累计 {partSw.ElapsedMilliseconds}ms)");

                if (componentRow.Faces.Count > 0)
                {
                    result.Add(componentRow);
                }
            }

            SetCollectStep("ComponentLoop.结束", $"matched={matchedPartCount} result={result.Count}");
            LogCollect($"组件循环结束 matched={matchedPartCount} result={result.Count}");

            if (result.Count == 0)
            {
                errorMessage = string.IsNullOrEmpty(keyword) && string.IsNullOrEmpty(scopeKeyword)
                    ? "未能扫描到任何零件面（请解除轻化并确保有零件）"
                    : filterMode == "subassembly"
                        ? $"子装配体「{scopeKeyword}」下未扫描到配合候选面（请解除轻化）"
                        : "未找到匹配过滤条件的零件面";
            }
            else
            {
                LogCollect($"Collect 完成 {result.Count} 个零件、共 {result.Sum(r => r.Faces.Count)} 个面");
            }

            return result;
        }

        private static void ScanComponentFaces(
            ModelDoc2 partDoc,
            Component2 comp,
            MathUtility? mathUtil,
            AssemblyComponentFaceSemantics componentRow,
            AssemblyFaceSemanticsOptions options,
            string partFileName,
            string functionalType,
            string baseProfileType)
        {
            PartDoc part = (PartDoc)partDoc;
            SetCollectStep("ScanComponentFaces.GetBodies2", $"part={partFileName}");
            object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, true) as object[];
            if (bodies == null || bodies.Length == 0)
            {
                LogCollect($"ScanComponentFaces: 无实体 body part={partFileName}");
                return;
            }

            int totalFaceCount = 0;
            for (int bodyIndex = 0; bodyIndex < bodies.Length; bodyIndex++)
            {
                SetCollectStep("ScanComponentFaces.GetFaces", $"part={partFileName} body={bodyIndex}/{bodies.Length}");
                if (bodies[bodyIndex] is not Body2 body)
                {
                    continue;
                }

                object[]? faces = body.GetFaces() as object[];
                if (faces == null)
                {
                    continue;
                }

                totalFaceCount += faces.Length;
                for (int faceIndex = 0; faceIndex < faces.Length; faceIndex++)
                {
                    if (faceIndex % 25 == 0)
                    {
                        SetCollectStep(
                            "ScanComponentFaces.FaceLoop",
                            $"part={partFileName} body={bodyIndex} face={faceIndex}/{faces.Length}");
                    }

                    if (faces[faceIndex] is not Face2 face)
                    {
                        continue;
                    }

                    double areaMm2 = SafeFaceAreaMm2(face);
                    if (areaMm2 < options.MinAreaMm2)
                    {
                        continue;
                    }

                    SetCollectStep("ScanComponentFaces.IsExteriorFace", $"part={partFileName} body={bodyIndex} face={faceIndex}");
                    string surfaceType = SafeSurfaceType(face);
                    bool isExterior = IsExteriorFace(body, face, surfaceType);
                    if (!options.IncludeInternal && !isExterior)
                    {
                        continue;
                    }

                    List<AssemblyFaceEdgeSemantic> edges = CollectFaceEdges(
                        face,
                        options.IncludeEdgeDetails,
                        out int circularCount,
                        out int straightCount,
                        out int innerLoopCount);
                    string guessedRole = GuessFaceRole(
                        surfaceType,
                        areaMm2,
                        isExterior,
                        circularCount,
                        innerLoopCount,
                        partFileName,
                        functionalType,
                        baseProfileType,
                        body,
                        face);

                    bool isMateCandidate = IsMateCandidate(guessedRole, isExterior, surfaceType);
                    if (options.MateCandidatesOnly && !isMateCandidate)
                    {
                        continue;
                    }

                    if (!TryGetFaceAnchorInAssembly(face, comp, mathUtil, out double[] normalAsm, out double[] pointAsm))
                    {
                        continue;
                    }

                    SetCollectStep("ScanComponentFaces.AddFace", $"part={partFileName} body={bodyIndex} face={faceIndex}");
                    componentRow.Faces.Add(new AssemblyFaceSemantic
                    {
                        BodyIndex = bodyIndex,
                        FaceIndex = faceIndex,
                        SurfaceType = surfaceType,
                        AreaMm2 = areaMm2,
                        NormalAsm = normalAsm,
                        PointOnFaceAsm = pointAsm,
                        DominantNormalAxis = GetDominantNormalAxisLabel(normalAsm),
                        IsExterior = isExterior,
                        IsMateCandidate = isMateCandidate,
                        GuessedRole = guessedRole,
                        CircularEdgeCount = circularCount,
                        StraightEdgeCount = straightCount,
                        InnerLoopCount = innerLoopCount,
                        Edges = edges
                    });
                }
            }

            LogCollect(
                $"ScanComponentFaces: part={partFileName} bodies={bodies.Length} topoFaces={totalFaceCount} mateFaces={componentRow.Faces.Count}");
        }

        private static bool IsMateCandidate(string guessedRole, bool isExterior, string surfaceType)
        {
            if (!isExterior)
            {
                return false;
            }

            if (guessedRole is "内表面" or "孔壁/内圆柱面" or "其它曲面")
            {
                return false;
            }

            return guessedRole is "方管侧面" or "方管端面" or "带安装孔侧面" or "支架板侧面" or "带孔平面" or "外平面"
                   || (surfaceType == "Plane" && isExterior);
        }

        private static string GuessFaceRole(
            string surfaceType,
            double areaMm2,
            bool isExterior,
            int circularEdgeCount,
            int innerLoopCount,
            string partFileName,
            string functionalType,
            string baseProfileType,
            Body2 body,
            Face2 face)
        {
            if (!isExterior)
            {
                return surfaceType == "Cylinder" ? "孔壁/内圆柱面" : "内表面";
            }

            bool isTubeLike = baseProfileType.IndexOf("方管", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("方管", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("中间杆", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("装配", StringComparison.OrdinalIgnoreCase) >= 0;

            bool isBracketLike = functionalType.IndexOf("支架", StringComparison.OrdinalIgnoreCase) >= 0
                || functionalType.IndexOf("拉杆", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("支架", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("拉杆", StringComparison.OrdinalIgnoreCase) >= 0
                || partFileName.IndexOf("焊接", StringComparison.OrdinalIgnoreCase) >= 0;

            if (surfaceType == "Plane")
            {
                if (circularEdgeCount > 0 || innerLoopCount > 0)
                {
                    if (isBracketLike)
                    {
                        return "带安装孔侧面";
                    }

                    return "带孔平面";
                }

                if (isTubeLike && IsLikelyTubeEndFace(body, face))
                {
                    return "方管端面";
                }

                if (isTubeLike && areaMm2 >= TubeSideAreaThresholdMm2)
                {
                    return "方管侧面";
                }

                if (isBracketLike)
                {
                    return "支架板侧面";
                }

                return "外平面";
            }

            if (surfaceType == "Cylinder")
            {
                return "外圆柱面";
            }

            return "其它曲面";
        }

        private static List<AssemblyFaceEdgeSemantic> CollectFaceEdges(
            Face2 face,
            bool includeDetails,
            out int circularCount,
            out int straightCount,
            out int innerLoopCount)
        {
            circularCount = 0;
            straightCount = 0;
            innerLoopCount = 0;
            var edges = new List<AssemblyFaceEdgeSemantic>();
            var seen = new HashSet<int>();
            int processedEdgeCount = 0;

            try
            {
                Loop2? loop = face.GetFirstLoop() as Loop2;
                while (loop != null)
                {
                    bool isOuter = true;
                    try
                    {
                        isOuter = loop.IsOuter();
                    }
                    catch
                    {
                        // ignore
                    }

                    if (!isOuter)
                    {
                        innerLoopCount++;
                    }

                    object[]? loopEdges = loop.GetEdges() as object[];
                    if (loopEdges != null)
                    {
                        foreach (object edgeObj in loopEdges)
                        {
                            if (edgeObj is not Edge edge)
                            {
                                continue;
                            }

                            int id = edge.GetHashCode();
                            if (!seen.Add(id))
                            {
                                continue;
                            }

                            TallyFaceEdge(edge, isOuter, includeDetails, edges, ref processedEdgeCount, ref circularCount, ref straightCount);
                        }
                    }

                    loop = loop.GetNext() as Loop2;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyFaceSemanticsScanner.CollectFaceEdges: {ex.Message}");
            }

            if (processedEdgeCount == 0)
            {
                int idx = 0;
                foreach (Edge edge in EnumerateFaceEdges(face))
                {
                    TallyFaceEdge(edge, true, includeDetails, edges, ref processedEdgeCount, ref circularCount, ref straightCount, idx++);
                }
            }

            return edges;
        }

        private static void TallyFaceEdge(
            Edge edge,
            bool isOuterLoop,
            bool includeDetails,
            List<AssemblyFaceEdgeSemantic> edges,
            ref int processedEdgeCount,
            ref int circularCount,
            ref int straightCount,
            int edgeIndex = -1)
        {
            AssemblyFaceEdgeSemantic row = DescribeEdge(edge, isOuterLoop);
            if (includeDetails)
            {
                row.EdgeIndex = edgeIndex >= 0 ? edgeIndex : edges.Count;
                edges.Add(row);
            }

            processedEdgeCount++;
            if (row.IsCircular)
            {
                circularCount++;
            }

            if (row.IsLine)
            {
                straightCount++;
            }
        }

        private static AssemblyFaceEdgeSemantic DescribeEdge(Edge edge, bool isOuterLoop)
        {
            var row = new AssemblyFaceEdgeSemantic
            {
                EdgeType = "Other",
                LengthMm = SafeEdgeLengthMm(edge),
                IsOuterLoop = isOuterLoop
            };

            try
            {
                Curve? curve = edge.GetCurve() as Curve;
                if (curve == null)
                {
                    return row;
                }

                if (curve.IsCircle())
                {
                    row.EdgeType = "Circle";
                    row.IsCircular = true;
                    row.CircleRadiusMm = TryGetCircleRadiusMm(curve);
                }
                else if (curve.IsLine())
                {
                    row.EdgeType = "Line";
                    row.IsLine = true;
                }
                else if (curve.IsEllipse())
                {
                    row.EdgeType = "Ellipse";
                }
                else if (curve.IsBcurve())
                {
                    row.EdgeType = "BSpline";
                }
            }
            catch
            {
                // ignore
            }

            return row;
        }

        private static double? TryGetCircleRadiusMm(Curve curve)
        {
            try
            {
                double[]? ps = curve.CircleParams as double[];
                if (ps != null && ps.Length >= 7)
                {
                    return Math.Round(ps[6] * 1000.0, 3);
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }

        private static bool TryGetFaceAnchorInAssembly(
            Face2 face,
            Component2 comp,
            MathUtility? mathUtil,
            out double[] normalAsm,
            out double[] pointAsm)
        {
            normalAsm = Array.Empty<double>();
            pointAsm = Array.Empty<double>();

            if (!TryGetPlanarAnchor(face, out double[] normalPart, out double[] pointPart))
            {
                if (!TryGetFaceRepresentativePoint(face, out pointPart))
                {
                    return false;
                }

                normalPart = TryGetSurfaceNormalAtPoint(face, pointPart) ?? Array.Empty<double>();
                if (normalPart.Length < 3)
                {
                    return false;
                }
            }

            normalAsm = TransformVectorToAssembly(normalPart, comp, mathUtil);
            pointAsm = TransformPointToAssembly(pointPart, comp, mathUtil);
            return normalAsm.Length >= 3 && pointAsm.Length >= 3;
        }

        private static bool TryGetPlanarAnchor(Face2 face, out double[] normal, out double[] pointOnPlane)
        {
            normal = Array.Empty<double>();
            pointOnPlane = Array.Empty<double>();

            if (!TryGetPlanarUnitNormal(face, out normal))
            {
                return false;
            }

            foreach (Edge edge in EnumerateFaceEdges(face))
            {
                if (TryGetEdgeEndPoints(edge, out double[] p, out double[] _))
                {
                    pointOnPlane = p;
                    return true;
                }
            }

            try
            {
                Surface? surf = face.IGetSurface();
                double[]? ps = surf?.PlaneParams as double[];
                if (ps != null && ps.Length >= 4)
                {
                    double d = ps[3];
                    pointOnPlane = new[] { normal[0] * d, normal[1] * d, normal[2] * d };
                    return true;
                }
            }
            catch
            {
                // ignore
            }

            return false;
        }

        private static bool TryGetPlanarUnitNormal(Face2 face, out double[] n)
        {
            n = Array.Empty<double>();
            try
            {
                Surface? surf = face.IGetSurface();
                if (surf == null || !surf.IsPlane())
                {
                    return false;
                }

                double[]? ps = surf.PlaneParams as double[];
                if (ps == null || ps.Length < 3)
                {
                    return false;
                }

                n = Normalize3(new[] { ps[0], ps[1], ps[2] });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double[]? TryGetSurfaceNormalAtPoint(Face2 face, double[] pointPart)
        {
            try
            {
                Surface? surf = face.GetSurface() as Surface;
                if (surf == null)
                {
                    return null;
                }

                double[]? uv = face.GetUVBounds() as double[];
                if (uv == null || uv.Length < 4)
                {
                    return null;
                }

                double u = (uv[0] + uv[1]) * 0.5;
                double v = (uv[2] + uv[3]) * 0.5;
                double[]? eval = surf.Evaluate(u, v, 1, 1) as double[];
                if (eval == null || eval.Length < 9)
                {
                    return null;
                }

                return Normalize3(new[] { eval[3], eval[4], eval[5] });
            }
            catch
            {
                return null;
            }
        }

        private static bool TryGetFaceRepresentativePoint(Face2 face, out double[] p)
        {
            p = Array.Empty<double>();
            double sx = 0;
            double sy = 0;
            double sz = 0;
            int count = 0;

            foreach (Edge edge in EnumerateFaceEdges(face))
            {
                if (TryGetEdgeEndPoints(edge, out double[] p0, out double[] p1))
                {
                    sx += p0[0];
                    sy += p0[1];
                    sz += p0[2];
                    count++;
                    sx += p1[0];
                    sy += p1[1];
                    sz += p1[2];
                    count++;
                }
            }

            if (count == 0)
            {
                return false;
            }

            p = new[] { sx / count, sy / count, sz / count };
            return true;
        }

        private static bool IsExteriorFace(Body2 body, Face2 face, string surfaceType)
        {
            if (surfaceType != "Plane")
            {
                return !IsLikelyInteriorCylinder(face);
            }

            if (!TryGetPlanarUnitNormal(face, out double[] normal))
            {
                return true;
            }

            if (!TryGetFaceRepresentativePoint(face, out double[] point))
            {
                return true;
            }

            return IsExteriorPlanarFace(body, normal, point);
        }

        private static bool IsExteriorPlanarFace(Body2 body, double[] normalPart, double[] pointOnPlanePart)
        {
            if (body.GetBodyBox() is not double[] box || box.Length < 6)
            {
                return true;
            }

            double cx = (box[0] + box[3]) * 0.5;
            double cy = (box[1] + box[4]) * 0.5;
            double cz = (box[2] + box[5]) * 0.5;
            double dx = pointOnPlanePart[0] - cx;
            double dy = pointOnPlanePart[1] - cy;
            double dz = pointOnPlanePart[2] - cz;
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist < 1e-9)
            {
                return true;
            }

            double dot = (normalPart[0] * dx + normalPart[1] * dy + normalPart[2] * dz) / dist;
            return dot > 0.2;
        }

        private static bool IsLikelyInteriorCylinder(Face2 face)
        {
            try
            {
                Surface? surf = face.IGetSurface();
                if (surf == null || !surf.IsCylinder())
                {
                    return false;
                }

                double areaMm2 = SafeFaceAreaMm2(face);
                return areaMm2 < TubeSideAreaThresholdMm2;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsLikelyTubeEndFace(Body2 body, Face2 face)
        {
            if (!TryGetPlanarUnitNormal(face, out double[] n) || !TryGetFaceRepresentativePoint(face, out double[] c))
            {
                return false;
            }

            if (body.GetBodyBox() is not double[] box || box.Length < 6)
            {
                return false;
            }

            double sx = box[3] - box[0];
            double sy = box[4] - box[1];
            double sz = box[5] - box[2];
            int axis = sx >= sy && sx >= sz ? 0 : sy >= sz ? 1 : 2;
            double[] axisVec = axis switch
            {
                1 => new[] { 0.0, 1.0, 0.0 },
                0 => new[] { 1.0, 0.0, 0.0 },
                _ => new[] { 0.0, 0.0, 1.0 }
            };

            if (Math.Abs(n[0] * axisVec[0] + n[1] * axisVec[1] + n[2] * axisVec[2]) < 0.95)
            {
                return false;
            }

            double coord = axis switch
            {
                1 => c[1],
                0 => c[0],
                _ => c[2]
            };
            double min = axis switch
            {
                1 => box[1],
                0 => box[0],
                _ => box[2]
            };
            double max = axis switch
            {
                1 => box[4],
                0 => box[3],
                _ => box[5]
            };
            double tol = Math.Max((max - min) * 0.05, 0.001);
            return Math.Abs(coord - min) < tol || Math.Abs(coord - max) < tol;
        }

        private static string InferPartCategory(string baseProfileType, string partFileName)
        {
            if (!string.IsNullOrWhiteSpace(baseProfileType))
            {
                return baseProfileType.Trim();
            }

            if (partFileName.IndexOf("方管", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "方管";
            }

            return "";
        }

        private static string GetDominantNormalAxisLabel(double[] normalAsm)
        {
            if (normalAsm.Length < 3)
            {
                return "";
            }

            double ax = Math.Abs(normalAsm[0]);
            double ay = Math.Abs(normalAsm[1]);
            double az = Math.Abs(normalAsm[2]);
            if (ax >= ay && ax >= az)
            {
                return normalAsm[0] >= 0 ? "+X" : "-X";
            }

            if (ay >= az)
            {
                return normalAsm[1] >= 0 ? "+Y" : "-Y";
            }

            return normalAsm[2] >= 0 ? "+Z" : "-Z";
        }

        private static double SafeFaceAreaMm2(Face2 face)
        {
            try
            {
                return Math.Round(face.GetArea() * 1_000_000, 2);
            }
            catch
            {
                return 0;
            }
        }

        private static string SafeSurfaceType(Face2 face)
        {
            try
            {
                Surface? surf = face.GetSurface() as Surface;
                if (surf == null)
                {
                    return "";
                }

                if (surf.IsPlane())
                {
                    return "Plane";
                }

                if (surf.IsCylinder())
                {
                    return "Cylinder";
                }

                if (surf.IsCone())
                {
                    return "Cone";
                }

                if (surf.IsSphere())
                {
                    return "Sphere";
                }

                if (surf.IsTorus())
                {
                    return "Torus";
                }

                return "Surface";
            }
            catch
            {
                return "";
            }
        }

        private static double SafeEdgeLengthMm(Edge edge)
        {
            if (!TryGetEdgeEndPoints(edge, out double[] p0, out double[] p1))
            {
                return 0;
            }

            double dx = p1[0] - p0[0];
            double dy = p1[1] - p0[1];
            double dz = p1[2] - p0[2];
            return Math.Round(Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000.0, 3);
        }

        private static bool TryGetEdgeEndPoints(Edge edge, out double[] p0, out double[] p1)
        {
            p0 = Array.Empty<double>();
            p1 = Array.Empty<double>();
            try
            {
                double[]? starts = (edge.GetStartVertex() as Vertex)?.GetPoint() as double[];
                double[]? ends = (edge.GetEndVertex() as Vertex)?.GetPoint() as double[];
                if (starts == null || starts.Length < 3 || ends == null || ends.Length < 3)
                {
                    return false;
                }

                p0 = new[] { starts[0], starts[1], starts[2] };
                p1 = new[] { ends[0], ends[1], ends[2] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static IEnumerable<Edge> EnumerateFaceEdges(Face2 face)
        {
            object[]? arr = face.GetEdges() as object[];
            if (arr == null)
            {
                yield break;
            }

            foreach (object obj in arr)
            {
                if (obj is Edge edge)
                {
                    yield return edge;
                }
            }
        }

        private static double[] TransformPointToAssembly(double[] pointPart, Component2 comp, MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                return new[]
                {
                    Math.Round(pointPart[0] * 1000, 3),
                    Math.Round(pointPart[1] * 1000, 3),
                    Math.Round(pointPart[2] * 1000, 3)
                };
            }

            try
            {
                MathPoint? mp = mathUtil.CreatePoint(pointPart) as MathPoint;
                if (mp == null)
                {
                    return Array.Empty<double>();
                }

                // Transform2 only describes the immediate parent context.  Use the
                // complete component-to-root transform for nested assemblies.
                MathTransform? xform = comp.GetTotalTransform(false) as MathTransform;
                if (xform == null)
                {
                    xform = comp.Transform2 as MathTransform;
                }
                if (xform != null)
                {
                    mp = mp.MultiplyTransform(xform) as MathPoint;
                }

                double[]? data = mp?.ArrayData as double[];
                if (data == null || data.Length < 3)
                {
                    return Array.Empty<double>();
                }

                return new[]
                {
                    Math.Round(data[0] * 1000, 3),
                    Math.Round(data[1] * 1000, 3),
                    Math.Round(data[2] * 1000, 3)
                };
            }
            catch
            {
                return Array.Empty<double>();
            }
        }

        private static double[] TransformVectorToAssembly(double[] vectorPart, Component2 comp, MathUtility? mathUtil)
        {
            double[] unit = Normalize3(vectorPart);
            if (mathUtil == null)
            {
                return unit;
            }

            try
            {
                MathVector? mv = mathUtil.CreateVector(unit) as MathVector;
                if (mv == null)
                {
                    return unit;
                }

                // Transform2 only describes the immediate parent context.  Use the
                // complete component-to-root transform for nested assemblies.
                MathTransform? xform = comp.GetTotalTransform(false) as MathTransform;
                if (xform == null)
                {
                    xform = comp.Transform2 as MathTransform;
                }
                if (xform != null)
                {
                    mv = mv.MultiplyTransform(xform) as MathVector;
                }

                double[]? data = mv?.ArrayData as double[];
                if (data == null || data.Length < 3)
                {
                    return unit;
                }

                return Normalize3(data);
            }
            catch
            {
                return unit;
            }
        }

        private static double[] Normalize3(double[] v)
        {
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12)
            {
                return new[] { 0.0, 0.0, 1.0 };
            }

            return new[] { v[0] / len, v[1] / len, v[2] / len };
        }

        private static void TryResolveLightweightComponent(Component2? component)
        {
            if (component == null)
            {
                return;
            }

            try
            {
                if (component.GetSuppression() == (int)swComponentSuppressionState_e.swComponentLightweight)
                {
                    component.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyFaceSemanticsScanner.TryResolveLightweightComponent: {ex.Message}");
            }
        }

        private static ModelDoc2? SafeGetModelDoc(Component2 comp)
        {
            try
            {
                if (comp.IsLoaded())
                {
                    return comp.GetModelDoc2() as ModelDoc2;
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }
    }
}
