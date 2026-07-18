using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace tools
{
    /// <summary>
    /// BOM 缩略图 PNG 存于 <c>E:\my_data\bom_thumbnails</c>（按装配体路径哈希分子目录）。
    /// 读取时仍兼容旧版装配体/零件目录下「(缩略图)」。
    /// </summary>
    public static class BomThumbnailPaths
    {
        /// <summary>旧版曾在装配体/零件同级目录下使用的子文件夹名（仅迁移读取）。</summary>
        public const string LegacySubfolderName = "(缩略图)";

        public static readonly string ThumbnailRoot = Path.Combine(
            Path.GetDirectoryName(PartDrawingDimensionDatabase.DefaultDbPath) ?? DataPaths.Root,
            "bom_thumbnails");

        /// <summary>写入/读取首选目录（不存在则创建）。</summary>
        public static string GetOrCreateThumbnailDirectoryForAssembly(string assemblyFullPath)
        {
            string dir = BuildHashedDirectoryPath(assemblyFullPath);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>解析首选目录（不创建）。</summary>
        public static bool TryGetThumbnailDirectoryForAssembly(string assemblyFullPath, out string directory)
        {
            directory = "";
            string p = (assemblyFullPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return false;
            }

            directory = BuildHashedDirectoryPath(p);
            return true;
        }

        /// <summary>旧版：装配体同级「(缩略图)」目录（仅迁移读取，不再写入）。</summary>
        public static string? GetLegacyAssemblyThumbnailDirectory(string assemblyFullPath)
        {
            string p = (assemblyFullPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return null;
            }

            string? asmDir = Path.GetDirectoryName(p);
            if (string.IsNullOrEmpty(asmDir))
            {
                return null;
            }

            return Path.Combine(asmDir, LegacySubfolderName);
        }

        /// <summary>旧版：模型文件同级「(缩略图)」目录（仅迁移读取，不再写入）。</summary>
        public static string? GetLegacyModelThumbnailDirectory(string modelFullPath)
        {
            string p = (modelFullPath ?? "").Trim();
            if (string.IsNullOrEmpty(p))
            {
                return null;
            }

            string? modelDir = Path.GetDirectoryName(p);
            if (string.IsNullOrEmpty(modelDir))
            {
                return null;
            }

            return Path.Combine(modelDir, LegacySubfolderName);
        }

        /// <summary>按优先级追加缩略图搜索目录：首选 data → 附加 → 旧版装配体旁 → 旧版模型旁。</summary>
        public static void AppendSearchDirectories(
            ICollection<string> output,
            ISet<string>? seen,
            string? preferredDirectory,
            string? assemblyFullPath,
            string? modelFullPath,
            IEnumerable<string>? additionalDirectories = null)
        {
            void AddUnique(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    return;
                }

                string trimmed = dir.Trim();
                if (seen != null)
                {
                    if (!seen.Add(trimmed))
                    {
                        return;
                    }
                }
                else if (output is List<string> list)
                {
                    foreach (string existing in list)
                    {
                        if (string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                    }
                }

                output.Add(trimmed);
            }

            AddUnique(preferredDirectory);
            if (TryGetThumbnailDirectoryForAssembly(assemblyFullPath ?? "", out string dataDir))
            {
                AddUnique(dataDir);
            }

            if (additionalDirectories != null)
            {
                foreach (string dir in additionalDirectories)
                {
                    AddUnique(dir);
                }
            }

            AddUnique(GetLegacyAssemblyThumbnailDirectory(assemblyFullPath ?? ""));
            AddUnique(GetLegacyModelThumbnailDirectory(modelFullPath ?? ""));
        }

        private static string BuildHashedDirectoryPath(string assemblyFullPath)
        {
            string normalized = assemblyFullPath.Trim();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                string folder = BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty);
                return Path.Combine(ThumbnailRoot, folder);
            }
        }
    }
}
