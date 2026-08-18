using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SolidWorks.Interop.sldworks;
using SolidWorksAddinStudy;
using tools;
using Environment = System.Environment;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 将当前零件出图状态写给助手（Electron/TS）可读的文件，路径与 <see cref="PartStatusProjectStore"/> 同根目录。
    /// </summary>
    public static class PartDrawingStatusPublisher
    {
        private static readonly object FileLock = new object();

        private static readonly object PendingHintsLock = new object();

        /// <summary>
        /// 工程图转 DWG 成功后由插件入队；HTTP 桥在响应中带出供 TS 直接改界面（不依赖 JSON 是否匹配）。
        /// </summary>
        private static readonly List<string> PendingDwgExportPartNameHints = new List<string>();

        /// <summary>与 Roaming AppData 下插件数据目录一致：<c>%AppData%\SolidWorksAddinStudy\part_drawing_status_latest.json</c>。</summary>
        public static string LatestJsonPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "part_drawing_status_latest.json");

        public static void EnqueueDwgExportPartNameHints(IEnumerable<string> hints)
        {
            if (hints == null)
            {
                return;
            }

            lock (PendingHintsLock)
            {
                foreach (string s in hints)
                {
                    string t = (s ?? string.Empty).Trim();
                    if (t.Length > 0)
                    {
                        PendingDwgExportPartNameHints.Add(t);
                    }
                }
            }
        }

        /// <summary>取出并入队以来累计的工程图基名提示，随后清空队列（单次 HTTP 响应消费）。</summary>
        public static List<string> ConsumePendingDwgExportPartNameHints()
        {
            lock (PendingHintsLock)
            {
                if (PendingDwgExportPartNameHints.Count == 0)
                {
                    return new List<string>();
                }

                List<string> copy = PendingDwgExportPartNameHints.ToList();
                PendingDwgExportPartNameHints.Clear();
                return copy;
            }
        }

        /// <summary>
        /// 读取助手用 <see cref="LatestJsonPath"/>（无需 SolidWorks）。失败返回 false。
        /// </summary>
        public static bool TryReadLatestParts(out string assemblyPath, out long updatedAtMs, out List<PartStatusInfo> parts)
        {
            assemblyPath = string.Empty;
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return false;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null)
                    {
                        return false;
                    }

                    assemblyPath = dto.AssemblyPath?.Trim() ?? string.Empty;
                    updatedAtMs = dto.UpdatedAt;

                    foreach (PartDrawingStatusPartDto row in dto.Parts)
                    {
                        if (row == null)
                        {
                            continue;
                        }

                        parts.Add(
                            new PartStatusInfo(
                                row.PartName ?? string.Empty,
                                row.PartType ?? string.Empty,
                                row.Dimension ?? string.Empty,
                                EffectiveEngineeringDrawing(row),
                                row.Quantity ?? string.Empty,
                                row.PartPath ?? string.Empty,
                                EffectiveExpanded(row),
                                row.CheckError ?? string.Empty,
                                EffectiveHasSlddrw(row))
                            {
                                Marked = row.Marked
                            });
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.TryReadLatestParts: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// 删除最新出图状态快照 JSON（零件出图状态页「清除出图状态」用；页面随之显示空状态，
        /// 且复制工程图时不再因旧绑定把 DWG 额外复制到订单文件夹）。
        /// </summary>
        public static void ClearLatest()
        {
            lock (FileLock)
            {
                try
                {
                    if (File.Exists(LatestJsonPath))
                    {
                        File.Delete(LatestJsonPath);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.ClearLatest: {ex.Message}");
                }
            }
        }

        public static void WriteLatest(string assemblyFullPath, IReadOnlyList<PartStatusInfo> parts)
        {
            try
            {
                string dir = Path.GetDirectoryName(LatestJsonPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var dto = new PartDrawingStatusFileDto
                {
                    UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    AssemblyPath = assemblyFullPath?.Trim() ?? "",
                    Parts = parts == null
                        ? new List<PartDrawingStatusPartDto>()
                        : parts.Select(p => new PartDrawingStatusPartDto
                        {
                            PartName = p.PartName ?? "",
                            PartType = p.PartType ?? "",
                            Dimension = p.Dimension ?? "",
                            EngineeringDrawing = p.IsDrawn ?? "未出图",
                            HasSlddrw = p.HasSlddrw ?? "无SLDDRW",
                            Expanded = p.Expanded ?? "未展开",
                            IsDrawnLegacy = null,
                            Quantity = p.Quantity ?? "",
                            CheckError = p.CheckError ?? "",
                            PartPath = p.PartPath ?? "",
                            DrawingPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(p.PartPath),
                            Marked = p.Marked
                        }).ToList()
                };

                string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                lock (FileLock)
                {
                    File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PartDrawingStatusPublisher.WriteLatest: {ex.Message}");
            }
        }

        /// <summary>
        /// <c>drw2dwg</c> / TS 桥调用导出后：按引用模型路径与 <see cref="DwgOutputPaths.ExportedDrawingDwgExists"/> 确认磁盘上已有 DWG，
        /// 再将 JSON 中名称匹配的零件标为「已出图」（补全仅靠字符串匹配可能遗漏的情形）。
        /// </summary>
        /// <param name="dwgOutputRootModelDirectoryOverride">与 <c>drw2dwg.run</c> 一致的主装配体所在目录；优先于任务窗格绑定的装配体路径。</param>
        public static void ApplyDrawnFromReferencedModelDisk(
            ModelDoc2 referencedModel,
            IEnumerable<string> extraPartNameHints,
            string? dwgOutputRootModelDirectoryOverride = null)
        {
            if (referencedModel == null)
            {
                return;
            }

            string modelPath = referencedModel.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(modelPath))
            {
                return;
            }

            string? asmOutputRoot = null;
            string explicitRoot = (dwgOutputRootModelDirectoryOverride ?? string.Empty).Trim();
            if (explicitRoot.Length > 0)
            {
                asmOutputRoot = explicitRoot;
            }
            else
            {
                string boundAsm = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(boundAsm))
                {
                    asmOutputRoot = Path.GetDirectoryName(boundAsm);
                    if (string.IsNullOrEmpty(asmOutputRoot))
                    {
                        asmOutputRoot = null;
                    }
                }
            }

            if (!DwgOutputPaths.ExportedDrawingDwgExists(modelPath, referencedModel, asmOutputRoot))
            {
                return;
            }

            var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string baseFromPath = Path.GetFileNameWithoutExtension(modelPath);
            if (!string.IsNullOrEmpty(baseFromPath))
            {
                hints.Add(baseFromPath);
            }

            if (extraPartNameHints != null)
            {
                foreach (string s in extraPartNameHints)
                {
                    string t = (s ?? string.Empty).Trim();
                    if (t.Length > 0)
                    {
                        hints.Add(t);
                    }
                }
            }

            var looseHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string h in hints)
            {
                string l = NormalizePartNameLoose(h);
                if (l.Length > 0)
                {
                    looseHints.Add(l);
                }
            }

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null || dto.Parts.Count == 0)
                    {
                        return;
                    }

                    bool changed = false;
                    foreach (PartDrawingStatusPartDto p in dto.Parts)
                    {
                        string n = p.PartName?.Trim() ?? string.Empty;
                        if (n.Length == 0)
                        {
                            continue;
                        }

                        bool match = hints.Contains(n)
                            || (looseHints.Count > 0 && looseHints.Contains(NormalizePartNameLoose(n)));
                        if (!match)
                        {
                            continue;
                        }

                        if (IsDrawnYes(EffectiveEngineeringDrawing(p)))
                        {
                            continue;
                        }

                        p.EngineeringDrawing = "已出图";
                        p.IsDrawnLegacy = null;
                        changed = true;
                    }

                    if (!changed)
                    {
                        return;
                    }

                    dto.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                    File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.ApplyDrawnFromReferencedModelDisk: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// <c>drw2dwg</c> 成功后仅改 assistant 读的 JSON（不触动任务窗格 / 不出图项目库），单次读-改-写、单锁。
        /// </summary>
        public static void ApplyDrawnAfterDwgExport(IEnumerable<string> partBaseNameHints)
        {
            if (partBaseNameHints == null)
            {
                return;
            }

            var hints = new HashSet<string>(
                partBaseNameHints
                    .Select(s => (s ?? string.Empty).Trim())
                    .Where(s => s.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            if (hints.Count == 0)
            {
                return;
            }

            var looseHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string h in hints)
            {
                string l = NormalizePartNameLoose(h);
                if (l.Length > 0)
                {
                    looseHints.Add(l);
                }
            }

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null || dto.Parts.Count == 0)
                    {
                        return;
                    }

                    bool changed = false;
                    foreach (PartDrawingStatusPartDto p in dto.Parts)
                    {
                        string n = p.PartName?.Trim() ?? "";
                        if (n.Length == 0)
                        {
                            continue;
                        }

                        bool match = hints.Contains(n)
                            || (looseHints.Count > 0
                                && looseHints.Contains(NormalizePartNameLoose(n)));
                        if (!match)
                        {
                            continue;
                        }

                        if (!IsDrawnYes(EffectiveEngineeringDrawing(p)))
                        {
                            p.EngineeringDrawing = "已出图";
                            p.IsDrawnLegacy = null;
                            changed = true;
                        }
                    }

                    if (!changed)
                    {
                        return;
                    }

                    dto.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                    File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.ApplyDrawnAfterDwgExport: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 刷新模型 / 任务窗格采集 BOM 后：把助手用 <see cref="WriteLatest"/> 与 <see cref="ApplyDrawnAfterDwgExport"/> 维护的 JSON 里已为「已出图」的行合并进来，
        /// 避免因项目缓存仍为「未出图」而看起来像刷新不更新。（装配体路径不一致则不合并，避免串项。）
        /// </summary>
        /// <param name="bomPartNamesMarkedNotDrawnExact">本次从 BOM 读到的零件名（列值为「未出图」），不得以 JSON 旧数据抬成「已出图」。</param>
        public static void MergeLatestAssistantDrawnIntoParts(
            string assemblyFullPath,
            List<PartStatusInfo> parts,
            ISet<string>? bomPartNamesMarkedNotDrawnExact = null,
            ISet<string>? bomPartNamesMarkedNotDrawnLoose = null)
        {
            if (parts == null || parts.Count == 0)
            {
                return;
            }

            string targetAsm = (assemblyFullPath ?? string.Empty).Trim();

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null || dto.Parts.Count == 0)
                    {
                        return;
                    }

                    string fileAsm = (dto.AssemblyPath ?? string.Empty).Trim();
                    if (fileAsm.Length > 0 && targetAsm.Length > 0
                        && !string.Equals(fileAsm, targetAsm, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    var drawnExact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var drawnLoose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (PartDrawingStatusPartDto row in dto.Parts)
                    {
                        if (!IsDrawnYes(EffectiveEngineeringDrawing(row)))
                        {
                            continue;
                        }

                        string n = (row?.PartName ?? string.Empty).Trim();
                        if (n.Length == 0)
                        {
                            continue;
                        }

                        drawnExact.Add(n);
                        string loose = NormalizePartNameLoose(n);
                        if (loose.Length > 0)
                        {
                            drawnLoose.Add(loose);
                        }
                    }

                    foreach (PartStatusInfo p in parts)
                    {
                        if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                        {
                            continue;
                        }

                        if (IsDrawnYes(p.IsDrawn))
                        {
                            continue;
                        }

                        string name = (p.PartName ?? string.Empty).Trim();
                        if (IsBomLockedNotDrawn(name, bomPartNamesMarkedNotDrawnExact, bomPartNamesMarkedNotDrawnLoose))
                        {
                            continue;
                        }

                        if (drawnExact.Contains(name))
                        {
                            p.IsDrawn = "已出图";
                            continue;
                        }

                        string nl = NormalizePartNameLoose(name);
                        if (nl.Length > 0 && drawnLoose.Contains(nl))
                        {
                            p.IsDrawn = "已出图";
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.MergeLatestAssistantDrawnIntoParts: {ex.Message}");
                }
            }
        }

        private static string EffectiveEngineeringDrawing(PartDrawingStatusPartDto? row)
        {
            if (row == null)
            {
                return "未出图";
            }

            string e = (row.EngineeringDrawing ?? string.Empty).Trim();
            if (e.Length > 0)
            {
                return e;
            }

            string leg = (row.IsDrawnLegacy ?? string.Empty).Trim();
            return leg.Length > 0 ? leg : "未出图";
        }

        private static string EffectiveExpanded(PartDrawingStatusPartDto? row)
        {
            if (row == null)
            {
                return "未展开";
            }

            string x = (row.Expanded ?? string.Empty).Trim();
            return x.Length > 0 ? x : "未展开";
        }

        private static string EffectiveHasSlddrw(PartDrawingStatusPartDto? row)
        {
            if (row == null)
            {
                return "无SLDDRW";
            }

            string x = (row.HasSlddrw ?? row.HasDrwLegacy ?? string.Empty).Trim();
            if (x == "有DRW")
            {
                return "有SLDDRW";
            }

            if (x == "无DRW")
            {
                return "无SLDDRW";
            }

            return x.Length > 0 ? x : "无SLDDRW";
        }

        private static string NormalizePartNameLoose(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            return name.Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty);
        }

        private static bool IsDrawnYes(string? isDrawn)
        {
            return string.Equals((isDrawn ?? string.Empty).Trim(), "已出图", StringComparison.Ordinal);
        }

        private static bool IsBomLockedNotDrawn(
            string partNameTrimmed,
            ISet<string>? exact,
            ISet<string>? loose)
        {
            if (exact != null && exact.Count > 0 && exact.Contains(partNameTrimmed))
            {
                return true;
            }

            if (loose == null || loose.Count == 0)
            {
                return false;
            }

            string nl = NormalizePartNameLoose(partNameTrimmed);
            return nl.Length > 0 && loose.Contains(nl);
        }

        /// <summary>
        /// newdrw / new_drw_cnc 后刷新匹配行的 SLDDRW 列和 drawingPath；没有工程图时写入「无SLDDRW」。
        /// </summary>
        public static bool TryApplyHasSlddrwFromPart(
            string partFullPath,
            string? assemblyFullPathHint,
            out long updatedAtMs,
            out List<PartStatusInfo> parts)
        {
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            string path = (partFullPath ?? string.Empty).Trim();
            if (path.Length == 0)
            {
                return false;
            }

            string drwPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(path);
            string hasSlddrw = drwPath.Length > 0 ? "有SLDDRW" : "无SLDDRW";

            string partName = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            return TryPatchMatchedRows(
                assemblyFullPathHint,
                partName,
                path,
                row =>
                {
                    bool rowChanged = false;
                    if (!string.Equals(EffectiveHasSlddrw(row), hasSlddrw, StringComparison.Ordinal))
                    {
                        row.HasSlddrw = hasSlddrw;
                        row.HasDrwLegacy = null;
                        rowChanged = true;
                    }

                    if (!string.Equals(row.DrawingPath ?? string.Empty, drwPath, StringComparison.OrdinalIgnoreCase))
                    {
                        row.DrawingPath = drwPath;
                        rowChanged = true;
                    }

                    return rowChanged;
                },
                out updatedAtMs,
                out parts);
        }

        /// <summary>
        /// 标注零件类别成功后：更新 JSON 中匹配行的 PartType（按 partPath 优先，其次 partName）。
        /// </summary>
        public static bool TryApplyPartType(
            string partFullPath,
            string partName,
            string partType,
            string? assemblyFullPathHint,
            out long updatedAtMs,
            out List<PartStatusInfo> parts)
        {
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            string type = (partType ?? string.Empty).Trim();
            if (type.Length == 0)
            {
                return false;
            }

            string path = (partFullPath ?? string.Empty).Trim();
            string name = (partName ?? string.Empty).Trim();
            if (name.Length == 0 && path.Length > 0)
            {
                name = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            }

            if (name.Length == 0)
            {
                return false;
            }

            return TryPatchMatchedRows(
                assemblyFullPathHint,
                name,
                path,
                row =>
                {
                    if (string.Equals((row.PartType ?? string.Empty).Trim(), type, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    row.PartType = type;
                    return true;
                },
                out updatedAtMs,
                out parts);
        }

        /// <summary>
        /// newdrw 质检未通过时：写入/清空匹配行的 CheckError（出图状态页：一般错误红底，「板厚对不上」蓝底）。
        /// </summary>
        public static bool TryApplyCheckError(
            string partFullPath,
            string? checkError,
            string? assemblyFullPathHint,
            out long updatedAtMs,
            out List<PartStatusInfo> parts)
        {
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            string path = (partFullPath ?? string.Empty).Trim();
            string name = path.Length > 0 ? Path.GetFileNameWithoutExtension(path) ?? string.Empty : string.Empty;
            if (name.Length == 0 && path.Length == 0)
            {
                return false;
            }

            string error = (checkError ?? string.Empty).Trim();
            return TryPatchMatchedRows(
                assemblyFullPathHint,
                name,
                path,
                row =>
                {
                    string current = (row.CheckError ?? string.Empty).Trim();
                    if (string.Equals(current, error, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    row.CheckError = error;
                    return true;
                },
                out updatedAtMs,
                out parts);
        }

        private static bool TryPatchMatchedRows(
            string? assemblyFullPathHint,
            string partName,
            string partFullPath,
            Func<PartDrawingStatusPartDto, bool> patchRow,
            out long updatedAtMs,
            out List<PartStatusInfo> parts)
        {
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            string targetAsm = (assemblyFullPathHint ?? string.Empty).Trim();
            string targetName = (partName ?? string.Empty).Trim();
            string pathKey = PartStatusProjectStore.GetPartMarkKey(partFullPath, targetName);
            if (targetName.Length == 0 && pathKey.Length == 0)
            {
                return false;
            }

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return false;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null || dto.Parts.Count == 0)
                    {
                        return false;
                    }

                    string fileAsm = (dto.AssemblyPath ?? string.Empty).Trim();
                    if (fileAsm.Length > 0 && targetAsm.Length > 0
                        && !string.Equals(fileAsm, targetAsm, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    bool changed = false;
                    foreach (PartDrawingStatusPartDto row in dto.Parts)
                    {
                        if (row == null)
                        {
                            continue;
                        }

                        if (!PartRowMatchesMarkTarget(row, targetName, pathKey))
                        {
                            continue;
                        }

                        if (patchRow(row))
                        {
                            changed = true;
                        }
                    }

                    if (!changed)
                    {
                        return TryReadLatestParts(out _, out updatedAtMs, out parts);
                    }

                    dto.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                    File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
                    updatedAtMs = dto.UpdatedAt;
                    return TryReadLatestParts(out _, out _, out parts);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.TryPatchMatchedRows: {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// 更新助手 JSON 中单个零件的用户标记；成功时返回更新后的完整列表。
        /// </summary>
        public static bool TryApplyPartMarked(
            string assemblyFullPath,
            string partName,
            string partPath,
            bool marked,
            out long updatedAtMs,
            out List<PartStatusInfo> parts)
        {
            updatedAtMs = 0;
            parts = new List<PartStatusInfo>();

            string targetAsm = (assemblyFullPath ?? string.Empty).Trim();
            string targetName = (partName ?? string.Empty).Trim();
            if (targetName.Length == 0)
            {
                return false;
            }

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return false;
                    }

                    string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                    PartDrawingStatusFileDto? dto = JsonConvert.DeserializeObject<PartDrawingStatusFileDto>(text);
                    if (dto?.Parts == null || dto.Parts.Count == 0)
                    {
                        return false;
                    }

                    string fileAsm = (dto.AssemblyPath ?? string.Empty).Trim();
                    if (fileAsm.Length > 0 && targetAsm.Length > 0
                        && !string.Equals(fileAsm, targetAsm, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    if (targetAsm.Length == 0)
                    {
                        targetAsm = fileAsm;
                    }

                    string pathKey = PartStatusProjectStore.GetPartMarkKey(partPath, targetName);
                    bool changed = false;
                    foreach (PartDrawingStatusPartDto row in dto.Parts)
                    {
                        if (row == null)
                        {
                            continue;
                        }

                        if (!PartRowMatchesMarkTarget(row, targetName, pathKey))
                        {
                            continue;
                        }

                        if (row.Marked != marked)
                        {
                            row.Marked = marked;
                            changed = true;
                        }
                    }

                    if (!changed)
                    {
                        return TryReadLatestParts(out _, out updatedAtMs, out parts);
                    }

                    dto.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                    File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
                    updatedAtMs = dto.UpdatedAt;
                    return TryReadLatestParts(out _, out _, out parts);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PartDrawingStatusPublisher.TryApplyPartMarked: {ex.Message}");
                    return false;
                }
            }
        }

        private static bool PartRowMatchesMarkTarget(
            PartDrawingStatusPartDto row,
            string partName,
            string markKey)
        {
            string rowPathKey = PartStatusProjectStore.GetPartMarkKey(row.PartPath, row.PartName);
            if (markKey.Length > 0 && rowPathKey.Length > 0
                && string.Equals(rowPathKey, markKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string rowName = (row.PartName ?? string.Empty).Trim();
            return rowName.Length > 0
                && string.Equals(rowName, partName, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class PartDrawingStatusFileDto
        {
            [JsonProperty("updatedAt")]
            public long UpdatedAt { get; set; }

            [JsonProperty("assemblyPath")]
            public string AssemblyPath { get; set; } = "";

            [JsonProperty("parts")]
            public List<PartDrawingStatusPartDto> Parts { get; set; } = new List<PartDrawingStatusPartDto>();
        }

        private sealed class PartDrawingStatusPartDto
        {
            [JsonProperty("partName")]
            public string PartName { get; set; } = "";

            [JsonProperty("partType")]
            public string PartType { get; set; } = "";

            [JsonProperty("dimension")]
            public string Dimension { get; set; } = "";

            [JsonProperty("engineeringDrawing")]
            public string EngineeringDrawing { get; set; } = "";

            [JsonProperty("hasSlddrw")]
            public string HasSlddrw { get; set; } = "";

            [JsonProperty("hasDrw", NullValueHandling = NullValueHandling.Ignore)]
            public string? HasDrwLegacy { get; set; }

            [JsonProperty("expanded")]
            public string Expanded { get; set; } = "";

            [JsonProperty("isDrawn", NullValueHandling = NullValueHandling.Ignore)]
            public string? IsDrawnLegacy { get; set; }

            [JsonProperty("quantity")]
            public string Quantity { get; set; } = "";

            /// <summary>K 因子展开检查错误摘要（与零件出图状态「错误」列同源）。</summary>
            [JsonProperty("checkError")]
            public string CheckError { get; set; } = "";

            [JsonProperty("partPath")]
            public string PartPath { get; set; } = "";

            [JsonProperty("drawingPath")]
            public string DrawingPath { get; set; } = "";

            /// <summary>用户手动标记（零件出图状态页）。</summary>
            [JsonProperty("marked")]
            public bool Marked { get; set; }
        }
    }
}
