   using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using System;
using System.IO;
using System.Runtime.InteropServices;
using tools;
using System.Diagnostics;
using SolidWorks.Interop.swconst;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using SolidWorksAddinStudy.Services;
   namespace SolidWorksAddinStudy
{
   
    public partial class AddinStudy 
{
     // 命令注册表，存储所有通过装饰器注册的命令
     private static Dictionary<int, MethodInfo> _commandRegistry = new Dictionary<int, MethodInfo>();
     private static readonly object _commandActionLogLock = new object();
     
     /// <summary>
     /// 初始化命令注册表，扫描当前类中所有标记了 [Command] 特性的方法
     /// </summary>
     private void InitializeCommandRegistry()
     {
         _commandRegistry.Clear();
         var type = this.GetType();
         
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
         {
            var attr = method.GetCustomAttribute<SolidWorksAddinStudy.CommandAttribute>();
             if (attr != null)
             {
                 _commandRegistry[attr.Id] = method;
                Debug.WriteLine($"[命令注册] ID:{attr.Id}, 名称:{attr.Name}, 来源:{attr.Source}");
             }
         }
     }
     /// <summary>
        /// 通过用户点击的菜单 id 来执行不同的动作
        /// </summary>
        public void FunctionProxy(string data)
        {
            int commandId = int.Parse(data);

            if (_commandRegistry.TryGetValue(commandId, out var method))
            {
                try
                {
                    ExecuteRegisteredMethod(method);
                }
                catch (Exception ex)
                {
                    swApp?.SendMsgToUser($"执行命令失败：{ex.Message}");
                }
            }
            else
            {
                swApp?.SendMsgToUser($"未找到命令 ID: {commandId}");
            }
        }

        /// <summary>
        /// 按命令名执行插件命令（供 npm run sw-ai / AI 桥接层调用）
        /// </summary>
        public bool ExecuteCommandByName(string commandName)
        {
            return ExecuteCommandByName(commandName, null);
        }

        /// <summary>
        /// 按命令 ID 执行（供命名管道 MCP 风格 <c>call_tool</c> 等远程调用，不依赖任务窗格）。
        /// </summary>
        public bool TryExecuteCommandById(int commandId, out string errorMessage)
        {
            errorMessage = "";
            if (!_commandRegistry.TryGetValue(commandId, out var method))
            {
                errorMessage = $"未找到命令 ID: {commandId}";
                return false;
            }

            try
            {
                ExecuteRegisteredMethod(method);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public bool ExecuteCommandByName(string commandName, CommandSource? source)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                return false;
            }

            var target = _commandRegistry.Values.FirstOrDefault(method =>
            {
                var attr = method.GetCustomAttribute<SolidWorksAddinStudy.CommandAttribute>();
                return attr != null &&
                       (!source.HasValue || attr.Source == source.Value) &&
                       (string.Equals(attr.LocalizedName, commandName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(attr.Name, commandName, StringComparison.OrdinalIgnoreCase));
            });

            if (target == null)
            {
                return false;
            }

            ExecuteRegisteredMethod(target);
            return true;
        }

        private void ExecuteRegisteredMethod(MethodInfo method)
        {
            var cmdAttr = method.GetCustomAttribute<SolidWorksAddinStudy.CommandAttribute>();
            if (PluginHotReload.TryReloadIfStaleHost(this, out _, out string reloadMsg, out bool reloadOk))
            {
                if (!reloadOk)
                {
                    Debug.WriteLine($"[命令热重载] {reloadMsg}");
                    swApp?.SendMsgToUser(reloadMsg);
                    return;
                }

                string? forwardErr = null;
                if (cmdAttr != null &&
                    PluginHotReload.TryExecuteCommandOnActiveCore(cmdAttr.LocalizedName, out forwardErr))
                {
                    return;
                }

                Debug.WriteLine($"[命令热重载] {reloadMsg}");
                swApp?.SendMsgToUser(
                    "插件已热重载，但当前菜单仍指向旧 core。\n请再点一次同一命令。" +
                    (string.IsNullOrWhiteSpace(forwardErr) ? "" : "\n" + forwardErr) +
                    (string.IsNullOrWhiteSpace(reloadMsg) ? "" : "\n" + reloadMsg));
                return;
            }

            var cmdAttrForRun = cmdAttr;
            bool success = false;
            string message = "ok";
            string methodLogName = cmdAttrForRun?.LocalizedName ?? cmdAttrForRun?.Name ?? method.Name;
            try
            {
                PluginRuntimeLog.BeginEntry("SolidWorks", methodLogName);
                Console.WriteLine($"[插件方法开始] {methodLogName} ({method.Name})");
                if (cmdAttrForRun != null && cmdAttrForRun.ShowOutputWindow)
                {
                    ShowOutputWindow();
                }

                var sw = Stopwatch.StartNew();
                method.Invoke(this, null);
                sw.Stop();
                Console.WriteLine($"[ExecuteCommandByName] {method.Name} 耗时: {sw.ElapsedMilliseconds}ms");
                success = true;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                message = tie.InnerException.Message;
                throw tie.InnerException;
            }
            catch
            {
                message = "执行失败";
                throw;
            }
            finally
            {
                WriteCommandActionLog(cmdAttrForRun, method.Name, success, message);
                Console.WriteLine($"[插件方法结束] {methodLogName} · {(success ? "成功" : "失败")} · {message}");
                PluginRuntimeLog.EndEntry(success);
                if (success)
                {
                    string label = methodLogName;
                    SwToolbarEnqueueClient.TryEnqueue(label);
                }
            }
        }

        private void WriteCommandActionLog(SolidWorksAddinStudy.CommandAttribute? cmdAttr, string methodName, bool success, string message)
        {
            try
            {
                var log = new CommandActionLogEntry
                {
                    Timestamp = DateTime.Now,
                    Source = "sw_command_attribute",
                    ActionName = cmdAttr?.Name ?? methodName,
                    LocalizedName = cmdAttr?.LocalizedName ?? methodName,
                    CommandId = cmdAttr?.Id ?? 0,
                    EntryPoint = cmdAttr?.Source.ToString() ?? CommandSource.CommandBar.ToString(),
                    Success = success,
                    Message = message ?? string.Empty,
                    ActiveDocument = GetCurrentDocSnapshotForActionLog()
                };

                string logDir = GetCommandLogDirectoryForActionLog();
                Directory.CreateDirectory(logDir);
                string logFile = Path.Combine(logDir, "command-executions.jsonl");
                string line = JsonConvert.SerializeObject(log);

                lock (_commandActionLogLock)
                {
                    File.AppendAllText(logFile, line + System.Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // 日志失败不影响命令执行
            }
        }

        private CommandActionActiveDocumentSnapshot? GetCurrentDocSnapshotForActionLog()
        {
            try
            {
                if (swApp == null)
                {
                    return null;
                }

                var doc = swApp.ActiveDoc as ModelDoc2;
                if (doc == null)
                {
                    return null;
                }

                string typeText = doc.GetType() switch
                {
                    (int)swDocumentTypes_e.swDocPART => "PART",
                    (int)swDocumentTypes_e.swDocASSEMBLY => "ASSEMBLY",
                    (int)swDocumentTypes_e.swDocDRAWING => "DRAWING",
                    _ => "UNKNOWN"
                };

                return new CommandActionActiveDocumentSnapshot
                {
                    Title = doc.GetTitle() ?? string.Empty,
                    Path = doc.GetPathName() ?? string.Empty,
                    Type = typeText
                };
            }
            catch
            {
                return null;
            }
        }

        private static string GetCommandLogDirectoryForActionLog()
        {
            string localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "my_c", "command_logs");
        }

        private sealed class CommandActionLogEntry
        {
            [JsonProperty("timestamp")]
            public DateTime Timestamp { get; set; }

            [JsonProperty("source")]
            public string Source { get; set; } = "";

            [JsonProperty("actionName")]
            public string ActionName { get; set; } = "";

            [JsonProperty("localizedName")]
            public string LocalizedName { get; set; } = "";

            [JsonProperty("commandId")]
            public int CommandId { get; set; }

            [JsonProperty("entryPoint")]
            public string EntryPoint { get; set; } = "";

            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; } = "";

            [JsonProperty("activeDocument")]
            public CommandActionActiveDocumentSnapshot? ActiveDocument { get; set; }
        }

        private sealed class CommandActionActiveDocumentSnapshot
        {
            [JsonProperty("title")]
            public string Title { get; set; } = "";

            [JsonProperty("path")]
            public string Path { get; set; } = "";

            [JsonProperty("type")]
            public string Type { get; set; } = "";
        }

}}
