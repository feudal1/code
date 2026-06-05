using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 流程数据保存在 AppData（按装配体路径哈希），不再在零件/装配体目录下创建「日志」子文件夹。
    /// 读取时仍兼容旧版：装配体同级「日志」、AppData 根目录单一 XML。
    /// </summary>
    public static class WorkProjectStorePaths
    {
        /// <summary>旧版曾在装配体同级目录下使用的子文件夹名（仅迁移读取）。</summary>
        public const string WorkflowLogFolderName = "日志";

        public const string WorkProjectsXmlFileName = "work_projects.xml";

        public static string AppDataRoot =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidWorksAddinStudy");

        /// <summary>按装配体路径哈希存放 work_projects.xml 的目录。</summary>
        public static string WorkflowByAssemblyRoot =>
            Path.Combine(AppDataRoot, "workflow_by_assembly");

        /// <summary>旧版全局 XML（仅用于迁移或未指定装配体路径时的回退）。</summary>
        public static string LegacyWorkProjectsXmlPath =>
            Path.Combine(AppDataRoot, WorkProjectsXmlFileName);

        /// <summary>与历史代码兼容：曾指向 AppData 下的 work_projects.xml。</summary>
        public static string WorkProjectsXmlPath => LegacyWorkProjectsXmlPath;

        /// <summary>当前写入/读取首选路径（AppData，按装配体路径哈希）。</summary>
        public static bool TryGetWorkProjectsXmlPathForAssembly(
            string assemblyFullPath,
            out string xmlPath)
        {
            xmlPath = "";
            string p = (assemblyFullPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return false;
            }

            xmlPath = BuildHashedStorePath(p);
            return true;
        }

        /// <summary>旧版：装配体同级「日志」目录（仅迁移读取，不再写入）。</summary>
        public static bool TryGetLegacyAdjacentWorkProjectsXmlPathForAssembly(
            string assemblyFullPath,
            out string xmlPath)
        {
            xmlPath = "";
            string p = (assemblyFullPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(p);
            if (string.IsNullOrEmpty(dir))
            {
                return false;
            }

            string logDir = Path.Combine(dir, WorkflowLogFolderName);
            xmlPath = Path.Combine(logDir, WorkProjectsXmlFileName);
            return true;
        }

        /// <summary>按优先级解析已存在的 XML：AppData 哈希 → 装配体旁「日志」→ 旧版 AppData 根。</summary>
        public static bool TryResolveExistingWorkProjectsXmlPathForAssembly(
            string assemblyFullPath,
            out string xmlPath,
            out bool fromLegacyAdjacent)
        {
            fromLegacyAdjacent = false;
            xmlPath = "";

            if (TryGetWorkProjectsXmlPathForAssembly(assemblyFullPath, out string primary)
                && File.Exists(primary))
            {
                xmlPath = primary;
                return true;
            }

            if (TryGetLegacyAdjacentWorkProjectsXmlPathForAssembly(assemblyFullPath, out string adjacent)
                && File.Exists(adjacent))
            {
                xmlPath = adjacent;
                fromLegacyAdjacent = true;
                return true;
            }

            return false;
        }

        public static bool TryGetBoundWorkProjectsXmlPath(out string xmlPath)
        {
            xmlPath = "";
            string b = WorkProjectContext.BoundAssemblyFullPath?.Trim() ?? "";
            if (string.IsNullOrEmpty(b))
            {
                return false;
            }

            return TryGetWorkProjectsXmlPathForAssembly(b, out xmlPath);
        }

        private static string BuildHashedStorePath(string assemblyFullPath)
        {
            string normalized = assemblyFullPath.Trim();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                string name = BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty)
                              + "_" + WorkProjectsXmlFileName;
                return Path.Combine(WorkflowByAssemblyRoot, name);
            }
        }
    }
}
