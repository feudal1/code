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
    /// 配合方式模板持久化：%AppData%\SolidWorksAddinStudy\assembly_mate_annotations.json
    /// </summary>
    public static class MateAnnotationPublisher
    {
        private static readonly object FileLock = new object();

        public static string LatestJsonPath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SolidWorksAddinStudy",
                "assembly_mate_annotations.json");

        public static string MergeAndWrite(AssemblyMateAnnotationSnapshot incoming, string? templateId = null)
        {
            if (incoming == null || string.IsNullOrWhiteSpace(incoming.AssemblyPath))
            {
                return templateId?.Trim() ?? "";
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto template = ResolveTemplateForWrite(file, incoming, templateId);
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                template.AssemblyPath = incoming.AssemblyPath.Trim();
                template.AssemblyName = incoming.AssemblyName
                    ?? Path.GetFileNameWithoutExtension(template.AssemblyPath);
                template.UpdatedAt = incoming.UpdatedAt > 0 ? incoming.UpdatedAt : now;

                foreach (RegisteredMateRecord mate in incoming.Mates)
                {
                    if (mate == null || string.IsNullOrWhiteSpace(mate.MateName))
                    {
                        continue;
                    }

                    foreach (MateEntityGeometryRecord ent in mate.Entities ?? new List<MateEntityGeometryRecord>())
                    {
                        MateAnnotationTopologyPart.EnrichEntityFromTopologyDb(ent);
                    }

                    MateAnnotationMateDto dto = ToDto(mate);
                    int idx = template.Mates.FindIndex(
                        m => string.Equals(m.MateName, dto.MateName, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        template.Mates[idx] = dto;
                    }
                    else
                    {
                        template.Mates.Add(dto);
                    }
                }

                file.SelectedTemplateId = template.Id;
                file.UpdatedAt = now;
                WriteFileDto(file);
                return template.Id;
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
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates
                    .Where(t => t.Mates != null && t.Mates.Count > 0)
                    .OrderByDescending(t => t.UpdatedAt)
                    .FirstOrDefault(t =>
                        string.Equals(t.AssemblyPath?.Trim(), assemblyPath.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template == null)
                {
                    return false;
                }

                snapshot = FromTemplateDto(template);
                return true;
            }
        }

        public static bool TryDeleteMates(
            string? templateId,
            IReadOnlyList<string> mateNames,
            out int removedCount,
            out string? errorMessage)
        {
            removedCount = 0;
            errorMessage = null;

            if (mateNames == null || mateNames.Count == 0)
            {
                errorMessage = "未指定要删除的配合名称";
                return false;
            }

            var nameSet = new HashSet<string>(
                mateNames
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);
            if (nameSet.Count == 0)
            {
                errorMessage = "未指定要删除的配合名称";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = ResolveTemplateForRead(file, templateId);
                if (template?.Mates == null)
                {
                    errorMessage = "未找到配合模板";
                    return false;
                }

                int before = template.Mates.Count;
                template.Mates.RemoveAll(m => nameSet.Contains(m.MateName?.Trim() ?? ""));
                removedCount = before - template.Mates.Count;

                if (removedCount == 0)
                {
                    errorMessage = "未匹配到要删除的配合";
                    return false;
                }

                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                template.UpdatedAt = now;
                file.UpdatedAt = now;

                if (template.Mates.Count == 0)
                {
                    file.Templates.Remove(template);
                    if (string.Equals(file.SelectedTemplateId, template.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        file.SelectedTemplateId = file.Templates
                            .OrderByDescending(t => t.UpdatedAt)
                            .FirstOrDefault()?.Id;
                    }
                }

                WriteFileDto(file);
                return true;
            }
        }

        public static bool TryReadLatest(out AssemblyMateAnnotationSnapshot snapshot)
        {
            return TryReadSelected(out snapshot);
        }

        public static bool TryReadSelected(out AssemblyMateAnnotationSnapshot snapshot)
        {
            snapshot = new AssemblyMateAnnotationSnapshot();
            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = ResolveTemplateForRead(file, file.SelectedTemplateId);
                if (template?.Mates == null || template.Mates.Count == 0)
                {
                    template = file.Templates
                        .Where(t => t.Mates != null && t.Mates.Count > 0)
                        .OrderByDescending(t => t.UpdatedAt)
                        .FirstOrDefault();
                }

                if (template == null)
                {
                    return false;
                }

                snapshot = FromTemplateDto(template);
                return true;
            }
        }

        public static bool TryReadById(string? templateId, out AssemblyMateAnnotationSnapshot snapshot)
        {
            snapshot = new AssemblyMateAnnotationSnapshot();
            if (string.IsNullOrWhiteSpace(templateId))
            {
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template == null)
                {
                    return false;
                }

                snapshot = FromTemplateDto(template);
                return true;
            }
        }

        public static List<MateAnnotationTemplateSummary> ListTemplateSummaries()
        {
            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                return file.Templates
                    .OrderByDescending(t => t.UpdatedAt)
                    .Select(ToSummary)
                    .ToList();
            }
        }

        public static string? GetSelectedTemplateId()
        {
            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                return string.IsNullOrWhiteSpace(file.SelectedTemplateId) ? null : file.SelectedTemplateId.Trim();
            }
        }

        public static bool TrySelectTemplate(string templateId, out string? errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(templateId))
            {
                errorMessage = "templateId 不能为空";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template == null)
                {
                    errorMessage = "未找到配合模板";
                    return false;
                }

                file.SelectedTemplateId = template.Id;
                file.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                WriteFileDto(file);
                return true;
            }
        }

        public static bool TryRenameTemplate(string templateId, string templateName, out string? errorMessage)
        {
            errorMessage = null;
            string trimmedName = templateName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateId))
            {
                errorMessage = "templateId 不能为空";
                return false;
            }

            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                errorMessage = "模板名称不能为空";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template == null)
                {
                    errorMessage = "未找到配合模板";
                    return false;
                }

                template.TemplateName = trimmedName;
                template.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                file.UpdatedAt = template.UpdatedAt;
                WriteFileDto(file);
                return true;
            }
        }

        public static bool TryCreateTemplate(string templateName, out string templateId, out string? errorMessage)
        {
            templateId = "";
            errorMessage = null;
            string trimmedName = templateName?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                errorMessage = "模板名称不能为空";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                if (file.Templates.Any(t =>
                        string.Equals(t.TemplateName, trimmedName, StringComparison.OrdinalIgnoreCase)))
                {
                    errorMessage = "已存在同名模板";
                    return false;
                }

                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var template = new MateAnnotationTemplateDto
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TemplateName = trimmedName,
                    UpdatedAt = now,
                    Mates = new List<MateAnnotationMateDto>()
                };
                file.Templates.Add(template);
                file.SelectedTemplateId = template.Id;
                file.UpdatedAt = now;
                WriteFileDto(file);
                templateId = template.Id;
                return true;
            }
        }

        public static bool TryDeleteTemplate(string templateId, out string? errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(templateId))
            {
                errorMessage = "templateId 不能为空";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template == null)
                {
                    errorMessage = "未找到配合模板";
                    return false;
                }

                file.Templates.Remove(template);
                if (string.Equals(file.SelectedTemplateId, template.Id, StringComparison.OrdinalIgnoreCase))
                {
                    file.SelectedTemplateId = file.Templates
                        .OrderByDescending(t => t.UpdatedAt)
                        .FirstOrDefault()?.Id;
                }

                file.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                WriteFileDto(file);
                return true;
            }
        }

        private static MateAnnotationTemplateDto ResolveTemplateForWrite(
            MateAnnotationFileDto file,
            AssemblyMateAnnotationSnapshot incoming,
            string? templateId)
        {
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                MateAnnotationTemplateDto? existing = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    return existing;
                }
            }

            if (!string.IsNullOrWhiteSpace(file.SelectedTemplateId))
            {
                MateAnnotationTemplateDto? selected = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, file.SelectedTemplateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (selected != null)
                {
                    return selected;
                }
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var created = new MateAnnotationTemplateDto
            {
                Id = Guid.NewGuid().ToString("N"),
                TemplateName = BuildDefaultTemplateName(incoming),
                AssemblyPath = incoming.AssemblyPath.Trim(),
                AssemblyName = incoming.AssemblyName
                    ?? Path.GetFileNameWithoutExtension(incoming.AssemblyPath),
                UpdatedAt = now,
                Mates = new List<MateAnnotationMateDto>()
            };
            file.Templates.Add(created);
            return created;
        }

        private static MateAnnotationTemplateDto? ResolveTemplateForRead(
            MateAnnotationFileDto file,
            string? templateId)
        {
            if (!string.IsNullOrWhiteSpace(templateId))
            {
                return file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(file.SelectedTemplateId))
            {
                return file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, file.SelectedTemplateId.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        private static string BuildDefaultTemplateName(AssemblyMateAnnotationSnapshot incoming)
        {
            string asmName = incoming.AssemblyName?.Trim();
            if (string.IsNullOrWhiteSpace(asmName))
            {
                asmName = Path.GetFileNameWithoutExtension(incoming.AssemblyPath?.Trim() ?? "");
            }

            if (string.IsNullOrWhiteSpace(asmName))
            {
                asmName = "配合模板";
            }

            return $"{asmName} {DateTime.Now:yyyy-MM-dd HH:mm}";
        }

        private static MateAnnotationTemplateSummary ToSummary(MateAnnotationTemplateDto template)
        {
            return new MateAnnotationTemplateSummary
            {
                Id = template.Id ?? "",
                TemplateName = template.TemplateName ?? "",
                AssemblyPath = template.AssemblyPath ?? "",
                AssemblyName = template.AssemblyName ?? "",
                UpdatedAt = template.UpdatedAt,
                MateCount = template.Mates?.Count ?? 0
            };
        }

        private static MateAnnotationFileDto ReadFileDtoNormalized()
        {
            MateAnnotationFileDto file = ReadFileDto();
            MigrateLegacyAssemblies(file);
            return file;
        }

        private static void MigrateLegacyAssemblies(MateAnnotationFileDto file)
        {
            if (file.Templates == null)
            {
                file.Templates = new List<MateAnnotationTemplateDto>();
            }

            if (file.Assemblies == null || file.Assemblies.Count == 0)
            {
                return;
            }

            foreach (MateAnnotationAssemblyDto legacy in file.Assemblies)
            {
                if (legacy.Mates == null || legacy.Mates.Count == 0)
                {
                    continue;
                }

                file.Templates.Add(new MateAnnotationTemplateDto
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TemplateName = !string.IsNullOrWhiteSpace(legacy.AssemblyName)
                        ? legacy.AssemblyName.Trim()
                        : Path.GetFileNameWithoutExtension(legacy.AssemblyPath?.Trim() ?? "") ?? "配合模板",
                    AssemblyPath = legacy.AssemblyPath ?? "",
                    AssemblyName = legacy.AssemblyName ?? "",
                    UpdatedAt = legacy.UpdatedAt,
                    Mates = legacy.Mates
                });
            }

            file.Assemblies.Clear();

            if (string.IsNullOrWhiteSpace(file.SelectedTemplateId) && file.Templates.Count > 0)
            {
                file.SelectedTemplateId = file.Templates
                    .OrderByDescending(t => t.UpdatedAt)
                    .First()
                    .Id;
            }

            WriteFileDto(file);
        }

        public static bool TryUpdateTemplatePartBinding(
            string templateId,
            string componentPath,
            string? partCategoryType,
            bool topologyRegistered,
            double bboxLengthMm,
            double bboxWidthMm,
            double bboxHeightMm,
            out int updatedEntityCount,
            out string? errorMessage)
        {
            updatedEntityCount = 0;
            errorMessage = null;
            string pathKey = componentPath?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(templateId) || string.IsNullOrWhiteSpace(pathKey))
            {
                errorMessage = "templateId 或 componentPath 不能为空";
                return false;
            }

            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = file.Templates.FirstOrDefault(
                    t => string.Equals(t.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (template?.Mates == null)
                {
                    errorMessage = "未找到配合模板";
                    return false;
                }

                foreach (MateAnnotationMateDto mate in template.Mates)
                {
                    if (mate?.Entities == null)
                    {
                        continue;
                    }

                    foreach (MateAnnotationEntityDto ent in mate.Entities)
                    {
                        if (ent == null)
                        {
                            continue;
                        }

                        if (!string.Equals(ent.ComponentPath?.Trim(), pathKey, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(partCategoryType))
                        {
                            ent.PartCategoryType = partCategoryType.Trim();
                        }

                        ent.TopologyRegistered = topologyRegistered;
                        ent.BboxLengthMm = bboxLengthMm;
                        ent.BboxWidthMm = bboxWidthMm;
                        ent.BboxHeightMm = bboxHeightMm;
                        updatedEntityCount++;
                    }
                }

                if (updatedEntityCount == 0)
                {
                    errorMessage = "模板中未找到该零件路径";
                    return false;
                }

                template.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                file.UpdatedAt = template.UpdatedAt;
                WriteFileDto(file);
                return true;
            }
        }

        public static List<string> CollectUniqueComponentPaths(string? templateId)
        {
            lock (FileLock)
            {
                MateAnnotationFileDto file = ReadFileDtoNormalized();
                MateAnnotationTemplateDto? template = ResolveTemplateForRead(file, templateId);
                if (template?.Mates == null)
                {
                    return new List<string>();
                }

                return template.Mates
                    .SelectMany(m => m.Entities ?? new List<MateAnnotationEntityDto>())
                    .Select(e => e.ComponentPath?.Trim() ?? "")
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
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
                if (dto == null)
                {
                    return new MateAnnotationFileDto();
                }

                dto.Templates ??= new List<MateAnnotationTemplateDto>();
                dto.Assemblies ??= new List<MateAnnotationAssemblyDto>();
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

                dto.Templates ??= new List<MateAnnotationTemplateDto>();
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
                    WlIterations = e.WlIterations > 0 ? e.WlIterations : 1,
                    Area = e.Area,
                    Points = e.Points ?? new List<double[]>(),
                    PointCoordinateSpace = e.PointCoordinateSpace ?? "part",
                    PartCategoryType = e.PartCategoryType ?? "",
                    TopologyRegistered = e.TopologyRegistered,
                    BboxLengthMm = e.BboxLengthMm,
                    BboxWidthMm = e.BboxWidthMm,
                    BboxHeightMm = e.BboxHeightMm
                }).ToList() ?? new List<MateAnnotationEntityDto>()
            };
        }

        private static AssemblyMateAnnotationSnapshot FromTemplateDto(MateAnnotationTemplateDto template)
        {
            var snapshot = new AssemblyMateAnnotationSnapshot
            {
                TemplateId = template.Id?.Trim() ?? "",
                TemplateName = template.TemplateName?.Trim() ?? "",
                AssemblyPath = template.AssemblyPath?.Trim() ?? "",
                AssemblyName = template.AssemblyName?.Trim() ?? "",
                UpdatedAt = template.UpdatedAt,
                Mates = new List<RegisteredMateRecord>()
            };

            foreach (MateAnnotationMateDto dto in template.Mates ?? new List<MateAnnotationMateDto>())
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
                        WlIterations = e.WlIterations > 0 ? e.WlIterations : 1,
                        Area = e.Area,
                        Points = e.Points ?? new List<double[]>(),
                        PointCoordinateSpace = string.IsNullOrWhiteSpace(e.PointCoordinateSpace) ? "part" : e.PointCoordinateSpace.Trim(),
                        PartCategoryType = e.PartCategoryType ?? "",
                        TopologyRegistered = e.TopologyRegistered,
                        BboxLengthMm = e.BboxLengthMm,
                        BboxWidthMm = e.BboxWidthMm,
                        BboxHeightMm = e.BboxHeightMm
                    }).ToList() ?? new List<MateEntityGeometryRecord>()
                });
            }

            MateAnnotationTopologyPart.EnrichSnapshotFromTopologyDb(snapshot);
            return snapshot;
        }

        private sealed class MateAnnotationFileDto
        {
            [JsonProperty("updatedAt")]
            public long UpdatedAt { get; set; }

            [JsonProperty("selectedTemplateId")]
            public string? SelectedTemplateId { get; set; }

            [JsonProperty("templates")]
            public List<MateAnnotationTemplateDto> Templates { get; set; } = new List<MateAnnotationTemplateDto>();

            [JsonProperty("assemblies")]
            public List<MateAnnotationAssemblyDto> Assemblies { get; set; } = new List<MateAnnotationAssemblyDto>();
        }

        private sealed class MateAnnotationTemplateDto
        {
            [JsonProperty("id")]
            public string Id { get; set; } = "";

            [JsonProperty("templateName")]
            public string TemplateName { get; set; } = "";

            [JsonProperty("assemblyPath")]
            public string AssemblyPath { get; set; } = "";

            [JsonProperty("assemblyName")]
            public string AssemblyName { get; set; } = "";

            [JsonProperty("updatedAt")]
            public long UpdatedAt { get; set; }

            [JsonProperty("mates")]
            public List<MateAnnotationMateDto> Mates { get; set; } = new List<MateAnnotationMateDto>();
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

            [JsonProperty("wlIterations")]
            public int WlIterations { get; set; } = 1;

            [JsonProperty("area")]
            public double Area { get; set; }

            [JsonProperty("points")]
            public List<double[]> Points { get; set; } = new List<double[]>();

            [JsonProperty("pointCoordinateSpace")]
            public string PointCoordinateSpace { get; set; } = "";

            [JsonProperty("partCategoryType")]
            public string PartCategoryType { get; set; } = "";

            [JsonProperty("topologyRegistered")]
            public bool TopologyRegistered { get; set; }

            [JsonProperty("bboxLengthMm")]
            public double BboxLengthMm { get; set; }

            [JsonProperty("bboxWidthMm")]
            public double BboxWidthMm { get; set; }

            [JsonProperty("bboxHeightMm")]
            public double BboxHeightMm { get; set; }
        }
    }
}
