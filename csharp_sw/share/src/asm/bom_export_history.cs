using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace tools
{
    /// <summary>
    /// BOM Excel 导出历史，供助手「流程大厅」读取。
    /// 落盘：<c>%AppData%\SolidWorksAddinStudy\bom_export_history_latest.json</c>
    /// </summary>
    public static class BomExportHistoryPublisher
    {
        private static readonly object FileLock = new object();

        private const int MaxEntries = 200;

        public static string LatestJsonPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "bom_export_history_latest.json");

        public static void RecordExport(
            string assemblyPath,
            string exportType,
            string excelPath,
            bool success = true)
        {
            try
            {
                string asm = (assemblyPath ?? string.Empty).Trim();
                string type = (exportType ?? string.Empty).Trim();
                string excel = (excelPath ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(excel))
                {
                    return;
                }

                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var entry = new BomExportHistoryEntryDto
                {
                    Id = Guid.NewGuid().ToString("N"),
                    ExportedAt = nowMs,
                    AssemblyPath = asm,
                    ExportType = type,
                    ExcelPath = excel,
                    Success = success
                };

                BomExportHistoryFileDto dto;
                lock (FileLock)
                {
                    dto = ReadFileDtoUnlocked();
                    if (dto.Entries == null)
                    {
                        dto.Entries = new List<BomExportHistoryEntryDto>();
                    }

                    dto.Entries.RemoveAll(e =>
                        string.Equals((e.AssemblyPath ?? string.Empty).Trim(), asm, StringComparison.OrdinalIgnoreCase)
                        && string.Equals((e.ExportType ?? string.Empty).Trim(), type, StringComparison.OrdinalIgnoreCase));

                    dto.Entries.Insert(0, entry);
                    if (dto.Entries.Count > MaxEntries)
                    {
                        dto.Entries = dto.Entries.Take(MaxEntries).ToList();
                    }

                    dto.UpdatedAt = nowMs;
                    WriteFileDtoUnlocked(dto);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"BomExportHistoryPublisher.RecordExport: {ex.Message}");
            }
        }

        public static bool TryReadLatest(out BomExportHistoryFileDto dto)
        {
            dto = new BomExportHistoryFileDto
            {
                UpdatedAt = 0,
                Entries = new List<BomExportHistoryEntryDto>()
            };

            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(LatestJsonPath))
                    {
                        return false;
                    }

                    dto = ReadFileDtoUnlocked();
                    if (dto.Entries == null)
                    {
                        dto.Entries = new List<BomExportHistoryEntryDto>();
                    }

                    return dto.Entries.Count > 0 || dto.UpdatedAt > 0;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"BomExportHistoryPublisher.TryReadLatest: {ex.Message}");
                    return false;
                }
            }
        }

        private static BomExportHistoryFileDto ReadFileDtoUnlocked()
        {
            if (!File.Exists(LatestJsonPath))
            {
                return new BomExportHistoryFileDto
                {
                    UpdatedAt = 0,
                    Entries = new List<BomExportHistoryEntryDto>()
                };
            }

            string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
            BomExportHistoryFileDto? dto = JsonConvert.DeserializeObject<BomExportHistoryFileDto>(text);
            return dto ?? new BomExportHistoryFileDto
            {
                UpdatedAt = 0,
                Entries = new List<BomExportHistoryEntryDto>()
            };
        }

        private static void WriteFileDtoUnlocked(BomExportHistoryFileDto dto)
        {
            string? dir = Path.GetDirectoryName(LatestJsonPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
            File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
        }
    }

    public sealed class BomExportHistoryFileDto
    {
        [JsonProperty("updatedAt")]
        public long UpdatedAt { get; set; }

        [JsonProperty("entries")]
        public List<BomExportHistoryEntryDto>? Entries { get; set; }
    }

    public sealed class BomExportHistoryEntryDto
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("exportedAt")]
        public long ExportedAt { get; set; }

        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = "";

        [JsonProperty("exportType")]
        public string ExportType { get; set; } = "";

        [JsonProperty("excelPath")]
        public string ExcelPath { get; set; } = "";

        [JsonProperty("success")]
        public bool Success { get; set; } = true;
    }
}
