using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using SolidWorksAddinStudy;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// BOM 刷新后：根据钣金/管件/机加出图与管件 STEP 文件，同步 AppData 中 work_projects.xml 的流程字段。
    /// </summary>
    public static class WorkflowProgressSync
    {
        /// <summary>
        /// 在 BOM 采集与工程图存在性校验之后调用：按 STEP 覆盖 BOM「管件」行的出图状态，并更新流程 XML。
        /// </summary>
        public static string RunAfterBomMerge(string assemblyFullPath, List<PartStatusInfo> parts)
        {
            if (parts == null || parts.Count == 0)
            {
                return string.Empty;
            }

            ApplySquareTubeStepStatus(assemblyFullPath, parts);

            if (string.IsNullOrWhiteSpace(assemblyFullPath))
            {
                return string.Empty;
            }

            return TryUpdateWorkProjectsXml(assemblyFullPath.Trim(), parts);
        }

        private static void ApplySquareTubeStepStatus(string assemblyFullPath, List<PartStatusInfo> parts)
        {
            string? asmParent = Path.GetDirectoryName(assemblyFullPath.Trim());
            foreach (PartStatusInfo p in parts)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.PartName))
                {
                    continue;
                }

                if (!IsPipePartType(p.PartType))
                {
                    continue;
                }

                string path = (p.PartPath ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(path))
                {
                    p.IsDrawn = "未出图";
                    continue;
                }

                bool stepOk = one2step.TryGetExistingSquareTubeStepPath(path, asmParent, out _);
                if (stepOk)
                {
                    p.IsDrawn = "已出图";
                }
                else
                {
                    p.IsDrawn = "未出图";
                }
            }
        }

        private static string TryUpdateWorkProjectsXml(string assemblyPath, List<PartStatusInfo> parts)
        {
            try
            {
                string? asmParentForXml = Path.GetDirectoryName(assemblyPath.Trim());
                if (!WorkProjectStorePaths.TryGetWorkProjectsXmlPathForAssembly(assemblyPath, out string xmlPath))
                {
                    return string.Empty;
                }

                string? logDir = Path.GetDirectoryName(xmlPath);
                if (!string.IsNullOrEmpty(logDir))
                {
                    Directory.CreateDirectory(logDir);
                }

                string readPath = xmlPath;
                if (!File.Exists(readPath)
                    && WorkProjectStorePaths.TryResolveExistingWorkProjectsXmlPathForAssembly(
                        assemblyPath,
                        out string existing,
                        out _))
                {
                    readPath = existing;
                }

                WorkProjectStore store = ReadOrCreateStore(readPath, assemblyPath);
                if (store.Projects == null || store.Projects.Count == 0)
                {
                    store.Projects = new List<WorkProjectItem>
                    {
                        new WorkProjectItem { ProjectAssemblyPath = assemblyPath }
                    };
                }

                WorkProjectItem item = store.Projects[0];
                item.ProjectAssemblyPath = assemblyPath;

                var sheetRows = parts.Where(p => p != null && IsSheetMetalPartType(p.PartType)).ToList();
                if (sheetRows.Count > 0)
                {
                    bool allDrawn = sheetRows.TrueForAll(p =>
                        string.Equals((p.IsDrawn ?? "").Trim(), "已出图", StringComparison.Ordinal));
                    item.SheetMetalDrawing = allDrawn ? "已出图" : "未齐";
                    item.SheetMetalDrawingUpdatedAt = DateTime.Now;
                }

                var pipeRows = parts.Where(p => p != null && IsPipePartType(p.PartType)).ToList();
                if (pipeRows.Count > 0)
                {
                    bool allDone = pipeRows.TrueForAll(p =>
                    {
                        string path = (p.PartPath ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(path))
                        {
                            return false;
                        }

                        return one2step.TryGetExistingSquareTubeStepPath(path, asmParentForXml, out _);
                    });

                    item.PipeDrawing = allDone ? "已出图" : "未齐";
                    item.PipeDrawingUpdatedAt = DateTime.Now;
                }

                var machiningRows = parts.Where(p => p != null && IsMachiningPartType(p.PartType)).ToList();
                if (machiningRows.Count > 0)
                {
                    bool allDrawn = machiningRows.TrueForAll(p =>
                        string.Equals((p.IsDrawn ?? "").Trim(), "已出图", StringComparison.Ordinal));
                    item.MachiningDrawing = allDrawn ? "已出图" : "未齐";
                    item.MachiningDrawingUpdatedAt = DateTime.Now;
                }

                var serializer = new XmlSerializer(typeof(WorkProjectStore));
                using (var fs = new FileStream(xmlPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    serializer.Serialize(fs, store);
                }

                WorkProjectContext.SetBoundAssembly(assemblyPath);

                string sm = sheetRows.Count > 0
                    ? (item.SheetMetalDrawing == "已出图" ? "钣金已出图" : "钣金未齐")
                    : "";
                string pp = pipeRows.Count > 0
                    ? (item.PipeDrawing == "已出图" ? "管件完成" : "管件未齐")
                    : "";
                string mc = machiningRows.Count > 0
                    ? (item.MachiningDrawing == "已出图" ? "机加已出图" : "机加未齐")
                    : "";
                string[] bits = new[] { sm, pp, mc }.Where(s => !string.IsNullOrEmpty(s)).ToArray();
                return bits.Length > 0 ? string.Join("；", bits) : "流程已同步";
            }
            catch (Exception ex)
            {
                return $"流程同步失败: {ex.Message}";
            }
        }

        private static WorkProjectStore ReadOrCreateStore(string xmlPath, string assemblyFullPath)
        {
            if (File.Exists(xmlPath))
            {
                try
                {
                    var serializer = new XmlSerializer(typeof(WorkProjectStore));
                    using (var fs = new FileStream(xmlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        if (serializer.Deserialize(fs) is WorkProjectStore loaded && loaded.Projects != null &&
                            loaded.Projects.Count > 0)
                        {
                            return loaded;
                        }
                    }
                }
                catch
                {
                    // fall through to create new
                }
            }

            return new WorkProjectStore
            {
                Projects = new List<WorkProjectItem>
                {
                    new WorkProjectItem { ProjectAssemblyPath = assemblyFullPath }
                }
            };
        }

        private static bool IsSheetMetalPartType(string? partType)
        {
            string t = (partType ?? string.Empty).Trim();
            return string.Equals(t, "钣金件", StringComparison.OrdinalIgnoreCase)
                   || t.IndexOf("钣金", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsPipePartType(string? partType)
        {
            return string.Equals((partType ?? string.Empty).Trim(), "管件", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsMachiningPartType(string? partType)
        {
            return asm2bom.IsMachiningPartCategory(partType);
        }

    }
}
