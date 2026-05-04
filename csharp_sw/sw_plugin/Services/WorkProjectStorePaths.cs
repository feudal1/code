using System;
using System.IO;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 流程数据默认保存在当前装配体所在目录下的「日志」子文件夹内；旧版曾使用 AppData 下的单一 XML。
    /// </summary>
    public static class WorkProjectStorePaths
    {
        /// <summary>装配体同级目录下存放流程缓存的子文件夹名。</summary>
        public const string WorkflowLogFolderName = "日志";

        public const string WorkProjectsXmlFileName = "work_projects.xml";

        public static string AppDataRoot =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SolidWorksAddinStudy");

        /// <summary>旧版全局 XML（仅用于迁移或未指定装配体路径时的回退）。</summary>
        public static string LegacyWorkProjectsXmlPath =>
            Path.Combine(AppDataRoot, WorkProjectsXmlFileName);

        /// <summary>与历史代码兼容：曾指向 AppData 下的 work_projects.xml。</summary>
        public static string WorkProjectsXmlPath => LegacyWorkProjectsXmlPath;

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

            string? dir = Path.GetDirectoryName(p);
            if (string.IsNullOrEmpty(dir))
            {
                return false;
            }

            string logDir = Path.Combine(dir, WorkflowLogFolderName);
            xmlPath = Path.Combine(logDir, WorkProjectsXmlFileName);
            return true;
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
    }
}
