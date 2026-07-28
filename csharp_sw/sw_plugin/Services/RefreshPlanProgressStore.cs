using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>刷新模型执行计划进度（零件 + 阶段），供前端 plan 窗口轮询展示。</summary>
    public sealed class RefreshPlanProgress
    {
        [JsonProperty("assemblyPath")]
        public string AssemblyPath { get; set; } = string.Empty;

        [JsonProperty("startedAt")]
        public long StartedAt { get; set; }

        [JsonProperty("updatedAt")]
        public long UpdatedAt { get; set; }

        [JsonProperty("finished")]
        public bool Finished { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; } = string.Empty;

        [JsonProperty("stages")]
        public List<RefreshPlanStage> Stages { get; set; } = new List<RefreshPlanStage>();

        [JsonProperty("parts")]
        public List<RefreshPlanPart> Parts { get; set; } = new List<RefreshPlanPart>();
    }

    public sealed class RefreshPlanStage
    {
        [JsonProperty("name")]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("status")]
        public string Status { get; set; } = "pending";

        [JsonProperty("startedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? StartedAt { get; set; }

        [JsonProperty("finishedAt", NullValueHandling = NullValueHandling.Ignore)]
        public long? FinishedAt { get; set; }

        [JsonProperty("message", NullValueHandling = NullValueHandling.Ignore)]
        public string? Message { get; set; }

        [JsonProperty("details", NullValueHandling = NullValueHandling.Ignore)]
        public List<RefreshPlanStageDetail> Details { get; set; } = new List<RefreshPlanStageDetail>();

        [JsonProperty("totalElapsedMs", NullValueHandling = NullValueHandling.Ignore)]
        public long? TotalElapsedMs { get; set; }
    }

    public sealed class RefreshPlanStageDetail
    {
        [JsonProperty("method")]
        public string Method { get; set; } = string.Empty;

        [JsonProperty("message")]
        public string Message { get; set; } = string.Empty;

        [JsonProperty("elapsedMs")]
        public long ElapsedMs { get; set; }
    }

    public sealed class RefreshPlanPart
    {
        [JsonProperty("partName")]
        public string PartName { get; set; } = string.Empty;

        [JsonProperty("partPath")]
        public string PartPath { get; set; } = string.Empty;

        [JsonProperty("category")]
        public string Category { get; set; } = string.Empty;
    }

    /// <summary>
    /// 写入 %AppData%\SolidWorksAddinStudy\refresh_plan_progress.json，前端轮询读取。
    /// </summary>
    public static class RefreshPlanProgressStore
    {
        private static readonly object _lock = new object();
        private static RefreshPlanProgress? _current;
        private static int _lastIndex;
        private static int _totalParts;

        private static string RootDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SolidWorksAddinStudy");

        private static string FilePath => Path.Combine(RootDirectory, "refresh_plan_progress.json");

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>启动一次刷新计划。stageNames 为阶段顺序列表。若已有未完成的任务在运行，则返回 false。</summary>
        public static bool TryStart(string assemblyPath, IEnumerable<string> stageNames)
        {
            lock (_lock)
            {
                if (_current != null && !_current.Finished)
                {
                    // 进度超过 2 分钟无更新视为僵死（例如中止后未 Finish），允许新任务接管
                    long staleMs = NowMs() - _current.UpdatedAt;
                    if (staleMs < 120_000)
                    {
                        return false;
                    }

                    _current.Finished = true;
                    _current.Success = false;
                    _current.Message = "上次进度超时，已被新任务接管";
                    _current.UpdatedAt = NowMs();
                    SaveLocked();
                }

                _lastIndex = 0;
                _totalParts = 0;
                _current = new RefreshPlanProgress
                {
                    AssemblyPath = assemblyPath ?? string.Empty,
                    StartedAt = NowMs(),
                    UpdatedAt = NowMs(),
                    Finished = false,
                    Success = false,
                    Message = "准备执行",
                    Stages = (stageNames ?? Enumerable.Empty<string>())
                        .Select(n => new RefreshPlanStage { Name = n, Status = "pending" })
                        .ToList(),
                    Parts = new List<RefreshPlanPart>(),
                };
                SaveLocked();
                return true;
            }
        }

        /// <summary>BOM 采集完成后写入零件清单。</summary>
        public static void SetParts(IEnumerable<PartStatusInfo> parts)
        {
            if (parts == null) return;
            lock (_lock)
            {
                if (_current == null) return;
                _current.Parts = parts
                    .Select(p => new RefreshPlanPart
                    {
                        PartName = p.PartName ?? string.Empty,
                        PartPath = p.PartPath ?? string.Empty,
                        Category = p.PartType ?? string.Empty,
                    })
                    .ToList();
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>原始 BOM 行采集完成后快速写入零件清单（先显示后补全）。</summary>
        public static void SetRawParts(IEnumerable<RefreshPlanPart> parts)
        {
            if (parts == null) return;
            lock (_lock)
            {
                if (_current == null) return;
                _current.Parts = parts.ToList();
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        private static RefreshPlanStage? FindStage(string name)
        {
            if (_current?.Stages == null || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            return _current.Stages.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>将某个阶段标记为进行中，可附带当前消息。</summary>
        public static void SetStageRunning(string stageName, string? message = null)
        {
            lock (_lock)
            {
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null) return;
                stage.Status = "running";
                stage.StartedAt = NowMs();
                if (!string.IsNullOrWhiteSpace(message))
                {
                    stage.Message = message;
                }
                _current!.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>实时更新当前正在处理的零件/Body，不写磁盘，供前端 plan 窗口状态栏即时查看。</summary>
        public static void SetCurrentPart(string partName, string? detail = null)
        {
            if (string.IsNullOrWhiteSpace(partName)) return;
            lock (_lock)
            {
                if (_current == null) return;
                string prefix = _totalParts > 1 ? $"[{_lastIndex}/{_totalParts}] " : "";
                _current.Message = string.IsNullOrWhiteSpace(detail)
                    ? $"{prefix}{partName}"
                    : $"{prefix}{partName} / {detail}";
                _current.UpdatedAt = NowMs();
            }
        }

        /// <summary>设置本次刷新零件总数，用于显示几分之几。</summary>
        public static void SetTotalParts(int total)
        {
            _totalParts = Math.Max(0, total);
        }

        /// <summary>实时更新当前第几个零件（不刷盘）。</summary>
        public static void SetCurrentPartIndex(int index, string partName)
        {
            if (string.IsNullOrWhiteSpace(partName)) return;
            _lastIndex = Math.Max(1, index);
            SetCurrentPart(partName);
        }

        /// <summary>更新某个动态阶段的提示消息，不改变状态。</summary>
        public static void SetDynamicStageMessage(string stageName, string message)
        {
            if (string.IsNullOrWhiteSpace(stageName)) return;
            lock (_lock)
            {
                if (_current == null) return;
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null) return;
                stage.Message = message ?? string.Empty;
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>追加阶段明细（方法 + 耗时），并把最新一条显示在阶段行上。</summary>
        public static void AppendDynamicStageDetail(string stageName, string method, string message, long elapsedMs)
        {
            if (string.IsNullOrWhiteSpace(stageName) || string.IsNullOrWhiteSpace(method)) return;
            lock (_lock)
            {
                if (_current == null) return;
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null)
                {
                    stage = new RefreshPlanStage { Name = stageName, Status = "pending" };
                    _current.Stages.Add(stage);
                }
                if (stage.Details == null)
                {
                    stage.Details = new List<RefreshPlanStageDetail>();
                }
                stage.Details.Add(new RefreshPlanStageDetail
                {
                    Method = method,
                    Message = message ?? string.Empty,
                    ElapsedMs = elapsedMs
                });
                stage.Message = $"{method} {elapsedMs}ms";
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>动态创建/更新阶段为 running；阶段名作为唯一键。</summary>
        public static void SetDynamicStageRunning(string stageName, string? message = null)
        {
            if (string.IsNullOrWhiteSpace(stageName)) return;
            lock (_lock)
            {
                if (_current == null) return;
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null)
                {
                    stage = new RefreshPlanStage { Name = stageName, Status = "pending", Message = message ?? string.Empty };
                    _current.Stages.Add(stage);
                }
                stage.Status = "running";
                stage.StartedAt = NowMs();
                if (!string.IsNullOrWhiteSpace(message))
                {
                    stage.Message = message;
                }
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>动态标记阶段完成；不存在时自动创建并写入完成消息。</summary>
        public static void SetDynamicStageDone(string stageName, string? message = null)
        {
            if (string.IsNullOrWhiteSpace(stageName)) return;
            lock (_lock)
            {
                if (_current == null) return;
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null)
                {
                    stage = new RefreshPlanStage { Name = stageName, Status = "done", Message = message ?? string.Empty };
                    _current.Stages.Add(stage);
                }
                stage.Status = "done";
                stage.FinishedAt = NowMs();
                if (stage.StartedAt.HasValue && stage.FinishedAt.HasValue)
                {
                    stage.TotalElapsedMs = stage.FinishedAt.Value - stage.StartedAt.Value;
                }
                if (!string.IsNullOrWhiteSpace(message))
                {
                    stage.Message = message;
                }
                _current.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>将某个阶段标记为完成。</summary>
        public static void SetStageDone(string stageName, string? message = null)
        {
            lock (_lock)
            {
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null) return;
                stage.Status = "done";
                stage.FinishedAt = NowMs();
                if (!string.IsNullOrWhiteSpace(message))
                {
                    stage.Message = message;
                }
                _current!.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>将某个阶段标记为失败。</summary>
        public static void SetStageError(string stageName, string message)
        {
            lock (_lock)
            {
                RefreshPlanStage? stage = FindStage(stageName);
                if (stage == null) return;
                stage.Status = "error";
                stage.FinishedAt = NowMs();
                stage.Message = message ?? string.Empty;
                _current!.UpdatedAt = NowMs();
                SaveLocked();
            }
        }

        /// <summary>
        /// 标记进行中的刷新计划为已中止（供 cancel_current_command 立即解锁前端弹窗）。
        /// 命令仍应协作式抛出 <see cref="OperationCanceledException"/>；重复 Finish 无害。
        /// </summary>
        public static bool TryFinishAsCancelled(string message = "命令已中止")
        {
            lock (_lock)
            {
                if (_current == null || _current.Finished)
                {
                    return false;
                }

                _current.Finished = true;
                _current.Success = false;
                _current.Message = string.IsNullOrWhiteSpace(message) ? "命令已中止" : message;
                _current.UpdatedAt = NowMs();
                if (_current.Stages != null)
                {
                    foreach (RefreshPlanStage stage in _current.Stages)
                    {
                        if (stage != null && stage.Status == "running")
                        {
                            stage.Status = "error";
                            stage.Message = _current.Message;
                            stage.FinishedAt = NowMs();
                        }
                    }
                }

                SaveLocked();
                return true;
            }
        }

        /// <summary>结束本次刷新计划。</summary>
        public static void Finish(bool success, string message)
        {
            lock (_lock)
            {
                if (_current == null) return;
                _current.Finished = true;
                _current.Success = success;
                _current.Message = message ?? string.Empty;
                _current.UpdatedAt = NowMs();
                if (_current.Stages != null)
                {
                    foreach (RefreshPlanStage stage in _current.Stages)
                    {
                        if (stage != null && stage.Status == "running")
                        {
                            stage.Status = success ? "done" : "error";
                            stage.Message = success ? null : message;
                            stage.FinishedAt = NowMs();
                        }
                    }
                }
                SaveLocked();
            }
        }

        /// <summary>读取最新进度（从内存或磁盘）。</summary>
        public static RefreshPlanProgress? ReadLatest()
        {
            lock (_lock)
            {
                if (_current != null)
                {
                    return Clone(_current);
                }
            }

            try
            {
                if (!File.Exists(FilePath))
                {
                    return null;
                }
                string text = File.ReadAllText(FilePath, System.Text.Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return null;
                }
                return JsonConvert.DeserializeObject<RefreshPlanProgress>(text);
            }
            catch
            {
                return null;
            }
        }

        private static RefreshPlanProgress Clone(RefreshPlanProgress src)
        {
            // 简单深拷贝：序列化再反序列化。
            string json = JsonConvert.SerializeObject(src);
            return JsonConvert.DeserializeObject<RefreshPlanProgress>(json) ?? src;
        }

        private static void SaveLocked()
        {
            if (_current == null) return;
            try
            {
                Directory.CreateDirectory(RootDirectory);
                string json = JsonConvert.SerializeObject(_current, Formatting.Indented);
                File.WriteAllText(FilePath, json, System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RefreshPlanProgressStore.SaveLocked failed: {ex.Message}");
            }
        }
    }
}
