using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 将当前零件出图状态写给助手（Electron/TS）可读的文件，路径与 <see cref="PartStatusProjectStore"/> 同根目录。
    /// </summary>
    public static class PartDrawingStatusPublisher
    {
        private static readonly object FileLock = new object();

        /// <summary>与 Roaming AppData 下插件数据目录一致：<c>%AppData%\SolidWorksAddinStudy\part_drawing_status_latest.json</c>。</summary>
        public static string LatestJsonPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "part_drawing_status_latest.json");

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
                            IsDrawn = p.IsDrawn ?? "未出图",
                            Quantity = p.Quantity ?? ""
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

            [JsonProperty("isDrawn")]
            public string IsDrawn { get; set; } = "";

            [JsonProperty("quantity")]
            public string Quantity { get; set; } = "";
        }
    }
}
