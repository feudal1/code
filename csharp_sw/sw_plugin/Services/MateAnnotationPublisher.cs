using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 装配体配合标注持久化：%AppData%\SolidWorksAddinStudy\assembly_mate_annotations.json
    /// </summary>
    public static class MateAnnotationPublisher
    {
        private static readonly object FileLock = new object();

        public static string LatestJsonPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "assembly_mate_annotations.json");

        public static void MergeAndWrite(AssemblyMateAnnotationSnapshot incoming)
        {
            if (incoming == null || string.IsNullOrWhiteSpace(incoming.AssemblyPath))
            {
                return;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDto();
                string asmKey = incoming.AssemblyPath.Trim();
                MateAnnotationAssemblyDto? existing = file.Assemblies
                    .FirstOrDefault(a => string.Equals(a.AssemblyPath?.Trim(), asmKey, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    existing = new MateAnnotationAssemblyDto
                    {
                        AssemblyPath = asmKey,
                        AssemblyName = incoming.AssemblyName ?? Path.GetFileNameWithoutExtension(asmKey),
                        Mates = new List<MateAnnotationMateDto>()
                    };
                    file.Assemblies.Add(existing);
                }

                existing.AssemblyName = incoming.AssemblyName ?? existing.AssemblyName;
                existing.UpdatedAt = incoming.UpdatedAt > 0
                    ? incoming.UpdatedAt
                    : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                foreach (RegisteredMateRecord mate in incoming.Mates)
                {
                    if (mate == null || string.IsNullOrWhiteSpace(mate.MateName))
                    {
                        continue;
                    }

                    MateAnnotationMateDto dto = ToDto(mate);
                    int idx = existing.Mates.FindIndex(
                        m => string.Equals(m.MateName, dto.MateName, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        existing.Mates[idx] = dto;
                    }
                    else
                    {
                        existing.Mates.Add(dto);
                    }
                }

                file.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                WriteFileDto(file);
            }
        }

        public static bool TryReadForAssembly(
            string assemblyPath,
            out AssemblyMateAnnotationSnapshot snapshot)
        {
            snapshot = new AssemblyMateAnnotationSnapshot();
            if (string.IsNullOrWhiteSpace(assemblyPath))
            {
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDto();
                MateAnnotationAssemblyDto? asm = file.Assemblies.FirstOrDefault(
                    a => string.Equals(a.AssemblyPath?.Trim(), assemblyPath.Trim(), StringComparison.OrdinalIgnoreCase));
                if (asm?.Mates == null || asm.Mates.Count == 0)
                {
                    return false;
                }

                snapshot = FromAssemblyDto(asm);
                return true;
            }
        }

        /// <summary>读取 JSON 中最近更新的一条装配体记录（按 UpdatedAt 降序）。</summary>
        public static bool TryReadLatest(out AssemblyMateAnnotationSnapshot snapshot)
        {
            snapshot = new AssemblyMateAnnotationSnapshot();
            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDto();
                MateAnnotationAssemblyDto? asm = file.Assemblies
                    .OrderByDescending(a => a.UpdatedAt)
                    .FirstOrDefault(a => a.Mates != null && a.Mates.Count > 0);
                if (asm == null)
                {
                    return false;
                }

                snapshot = FromAssemblyDto(asm);
                return true;
            }
        }

        private static MateAnnotationFileDto ReadFileDto()
        {
            try
            {
                if (!File.Exists(LatestJsonPath))
                {
                    return new MateAnnotationFileDto();
                }

                string text = File.ReadAllText(LatestJsonPath, Encoding.UTF8);
                MateAnnotationFileDto? dto = JsonConvert.DeserializeObject<MateAnnotationFileDto>(text);
                if (dto?.Assemblies == null)
                {
                    return new MateAnnotationFileDto();
                }

                return dto;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationPublisher.ReadFileDto: {ex.Message}");
                return new MateAnnotationFileDto();
            }
        }

        private static void WriteFileDto(MateAnnotationFileDto dto)
        {
            try
            {
                string? dir = Path.GetDirectoryName(LatestJsonPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonConvert.SerializeObject(dto, Formatting.Indented);
                File.WriteAllText(LatestJsonPath, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"MateAnnotationPublisher.WriteFileDto: {ex.Message}");
            }
        }

        private static MateAnnotationMateDto ToDto(RegisteredMateRecord mate)
        {
            return new MateAnnotationMateDto
            {
                MateName = mate.MateName ?? "",
                MateType = mate.MateType ?? "",
                Alignment = mate.Alignment ?? "",
                MateValue = mate.MateValue,
                MateValueUnit = mate.MateValueUnit ?? "",
                RegisteredAt = mate.RegisteredAt.ToUniversalTime().ToString("o"),
                Entities = mate.Entities?.Select(e => new MateAnnotationEntityDto
                {
                    ComponentName = e.ComponentName ?? "",
                    ComponentPath = e.ComponentPath ?? "",
                    EntityType = e.EntityType ?? "",
                    RecordMode = e.RecordMode ?? "",
                    BodyName = e.BodyName ?? "",
                    FaceIndex = e.FaceIndex,
                    FaceType = e.FaceType ?? "",
                    WlLabel = e.WlLabel ?? "",
                    Area = e.Area,
                    Points = e.Points ?? new List<double[]>()
                }).ToList() ?? new List<MateAnnotationEntityDto>()
            };
        }

        private static AssemblyMateAnnotationSnapshot FromAssemblyDto(MateAnnotationAssemblyDto asm)
        {
            var snapshot = new AssemblyMateAnnotationSnapshot
            {
                AssemblyPath = asm.AssemblyPath?.Trim() ?? "",
                AssemblyName = asm.AssemblyName?.Trim() ?? "",
                UpdatedAt = asm.UpdatedAt,
                Mates = new List<RegisteredMateRecord>()
            };

            foreach (MateAnnotationMateDto dto in asm.Mates)
            {
                if (dto == null)
                {
                    continue;
                }

                DateTime registeredAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(dto.RegisteredAt))
                {
                    DateTime.TryParse(dto.RegisteredAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out registeredAt);
                }

                snapshot.Mates.Add(new RegisteredMateRecord
                {
                    MateName = dto.MateName ?? "",
                    MateType = dto.MateType ?? "",
                    Alignment = dto.Alignment ?? "",
                    MateValue = dto.MateValue,
                    MateValueUnit = dto.MateValueUnit ?? "",
                    RegisteredAt = registeredAt,
                    Entities = dto.Entities?.Select(e => new MateEntityGeometryRecord
                    {
                        ComponentName = e.ComponentName ?? "",
                        ComponentPath = e.ComponentPath ?? "",
                        EntityType = e.EntityType ?? "",
                        RecordMode = e.RecordMode ?? "",
                        BodyName = e.BodyName ?? "",
                        FaceIndex = e.FaceIndex,
                        FaceType = e.FaceType ?? "",
                        WlLabel = e.WlLabel ?? "",
                        Area = e.Area,
                        Points = e.Points ?? new List<double[]>()
                    }).ToList() ?? new List<MateEntityGeometryRecord>()
                });
            }

            return snapshot;
        }

        private sealed class MateAnnotationFileDto
        {
            [JsonProperty("updatedAt")]
            public long UpdatedAt { get; set; }

            [JsonProperty("assemblies")]
            public List<MateAnnotationAssemblyDto> Assemblies { get; set; } = new List<MateAnnotationAssemblyDto>();
        }

        private sealed class MateAnnotationAssemblyDto
        {
            [JsonProperty("assemblyPath")]
            public string AssemblyPath { get; set; } = "";

            [JsonProperty("assemblyName")]
            public string AssemblyName { get; set; } = "";

            [JsonProperty("updatedAt")]
            public long UpdatedAt { get; set; }

            [JsonProperty("mates")]
            public List<MateAnnotationMateDto> Mates { get; set; } = new List<MateAnnotationMateDto>();
        }

        private sealed class MateAnnotationMateDto
        {
            [JsonProperty("mateName")]
            public string MateName { get; set; } = "";

            [JsonProperty("mateType")]
            public string MateType { get; set; } = "";

            [JsonProperty("alignment")]
            public string Alignment { get; set; } = "";

            [JsonProperty("mateValue")]
            public double? MateValue { get; set; }

            [JsonProperty("mateValueUnit")]
            public string MateValueUnit { get; set; } = "";

            [JsonProperty("registeredAt")]
            public string RegisteredAt { get; set; } = "";

            [JsonProperty("entities")]
            public List<MateAnnotationEntityDto> Entities { get; set; } = new List<MateAnnotationEntityDto>();
        }

        private sealed class MateAnnotationEntityDto
        {
            [JsonProperty("componentName")]
            public string ComponentName { get; set; } = "";

            [JsonProperty("componentPath")]
            public string ComponentPath { get; set; } = "";

            [JsonProperty("entityType")]
            public string EntityType { get; set; } = "";

            [JsonProperty("recordMode")]
            public string RecordMode { get; set; } = "";

            [JsonProperty("bodyName")]
            public string BodyName { get; set; } = "";

            [JsonProperty("faceIndex")]
            public int FaceIndex { get; set; }

            [JsonProperty("faceType")]
            public string FaceType { get; set; } = "";

            [JsonProperty("wlLabel")]
            public string WlLabel { get; set; } = "";

            [JsonProperty("area")]
            public double Area { get; set; }

            [JsonProperty("points")]
            public List<double[]> Points { get; set; } = new List<double[]>();
        }
    }
}
