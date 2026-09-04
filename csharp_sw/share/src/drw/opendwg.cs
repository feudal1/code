using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Windows.Forms;
using cad_tools;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;

namespace tools
{
    public class opendwg
    {
        private enum OpenTarget
        {
            Cad,
            Caxa
        }

        /// <param name="dwgOutputRootModelDirectoryOverride">与 <see cref="drw2dwg.run"/> 一致；主装配体目录时 DWG 落在装配体侧。</param>
        static public void run(ModelDoc2 swModel, SldWorks swApp, string? dwgOutputRootModelDirectoryOverride = null)
        {
            // 打开 DWG 前始终先导出（与 drw2dwg 一致的路径与映射），保证为最新
            string dwgFileName = drw2dwg.run(swModel, swApp, dwgOutputRootModelDirectoryOverride);

            if (string.IsNullOrEmpty(dwgFileName) || !File.Exists(dwgFileName))
            {
                Console.WriteLine($"错误：无法找到工程图。{dwgFileName}");
                return;
            }

            // 多图纸工程图 drw2dwg 已按 sheet 分别导出（LastExportedPaths 含全部 DWG），
            // 全部打开，而不是只打开导出前活动的那张 sheet。
            IReadOnlyList<string> dwgFiles = drw2dwg.LastExportedPaths;
            if (dwgFiles.Count == 0)
            {
                dwgFiles = new[] { dwgFileName };
            }

            OpenTarget? selectedTarget = SelectOpenTarget();
            if (selectedTarget == null)
            {
                return;
            }

            switch (selectedTarget.Value)
            {
                case OpenTarget.Cad:
                    OpenWithCad(dwgFiles);
                    break;
                case OpenTarget.Caxa:
                    OpenWithCaxa(dwgFiles);
                    break;
            }
        }

        private static void ShowOpenFailure(string message)
        {
            Console.WriteLine(message);
            if (!BridgeAutomationContext.SuppressUserDialogs)
            {
                MessageBox.Show(
                    message,
                    "打开失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private static void OpenWithCad(IReadOnlyList<string> dwgFiles)
        {
            // AutoCAD 可用时逐个经 COM 打开为文档标签；一个都没开成再回退启动进程
            bool anyOpenedByCom = false;
            try
            {
                foreach (string dwgFile in dwgFiles)
                {
                    if (open_cad_doc_by_name.run(dwgFile))
                    {
                        anyOpenedByCom = true;
                        Console.WriteLine($"opendwg: 已通过运行中的 AutoCAD 打开 {dwgFile}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"通过 AutoCAD COM 打开失败：{ex.Message}");
            }

            if (anyOpenedByCom)
            {
                return;
            }

            string? cadExe = ResolveCadExe();
            Console.WriteLine($"opendwg: AutoCAD 可执行文件解析结果 = {cadExe ?? "(未找到)"}");
            try
            {
                if (!string.IsNullOrEmpty(cadExe) && File.Exists(cadExe))
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = cadExe,
                        Arguments = string.Join(" ", dwgFiles.Select(f => $"\"{f}\"")),
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(cadExe) ?? string.Empty
                    };
                    var p = Process.Start(psi);
                    Console.WriteLine($"opendwg: 已启动 AutoCAD 进程 Id={p?.Id ?? 0}，File={psi.FileName}，Args={psi.Arguments}");
                }
                else
                {
                    ShowOpenFailure(
                        $"未找到 AutoCAD 可执行文件，无法用 CAD 打开。\n" +
                        "请设置环境变量 CAD_EXE（如 D:\\cad\\AutoCAD 2023\\acad.exe）或确认 AutoCAD 已安装。");
                }
            }
            catch (Exception ex)
            {
                ShowOpenFailure($"启动 AutoCAD 打开失败：{ex.Message}");
            }
        }

        private static void OpenWithCaxa(IReadOnlyList<string> dwgFiles)
        {
            string bridgeError = string.Empty;
            bool anyOpenedByBridge = false;
            try
            {
                foreach (string dwgFile in dwgFiles)
                {
                    if (TryOpenViaCaxaBridge(dwgFile, out string singleError))
                    {
                        anyOpenedByBridge = true;
                        Console.WriteLine($"opendwg: 已通过 CAXA 命令桥打开 {dwgFile}");
                    }
                    else if (string.IsNullOrEmpty(bridgeError))
                    {
                        bridgeError = singleError;
                    }
                }
            }
            catch (Exception ex)
            {
                bridgeError = ex.Message;
                Console.WriteLine($"通过 CAXA 命令桥打开失败：{bridgeError}");
            }

            if (anyOpenedByBridge)
            {
                return;
            }

            string? caxaExe = ResolveCaxaExe();
            Console.WriteLine($"opendwg: CAXA 可执行文件解析结果 = {caxaExe ?? "(未找到)"}");
            try
            {
                if (!string.IsNullOrEmpty(caxaExe) && File.Exists(caxaExe))
                {
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = caxaExe,
                        Arguments = string.Join(" ", dwgFiles.Select(f => $"\"{f}\"")),
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(caxaExe) ?? string.Empty
                    };
                    var p = Process.Start(psi);
                    Console.WriteLine($"opendwg: 已启动 CAXA 进程 Id={p?.Id ?? 0}，File={psi.FileName}，Args={psi.Arguments}");
                }
                else
                {
                    // 不能回退到 shell 关联打开：.dwg 的系统默认很可能是 AutoCAD，
                    // 那样会"选了 CAXA 却用 CAD 打开"。解析不到就明确报错。
                    ShowOpenFailure(
                        $"未找到 CAXA 可执行文件，无法用 CAXA 打开。\n" +
                        "请设置环境变量 CAXA_EXE（如 D:\\caxa2015\\bin64\\CDRAFT_M.exe）或确认 CAXA 已安装。\n" +
                        $"命令桥错误：{bridgeError}");
                }
            }
            catch (Exception ex)
            {
                ShowOpenFailure(
                    $"启动 CAXA 打开失败：{ex.Message}\n命令桥错误：{bridgeError}");
            }
        }

        /// <summary>
        /// CAXA 未运行时自动启动 CDRAFT_M.exe，并等待 mycaxa 命令桥就绪。
        /// </summary>
        private static bool EnsureCaxaBridgeReady(out string error)
        {
            error = string.Empty;
            if (TryPingCaxaBridge())
            {
                return true;
            }

            bool caxaWasRunning = IsCaxaProcessRunning();
            if (!caxaWasRunning)
            {
                if (!TryLaunchCaxa(out error))
                {
                    return false;
                }

                Console.WriteLine("opendwg: CAXA 未运行，已自动启动，等待命令桥就绪…");
            }
            else
            {
                Console.WriteLine("opendwg: CAXA 已运行但命令桥未就绪，等待 mycaxa.crx 加载…");
            }

            if (WaitForCaxaBridgeReady(TimeSpan.FromSeconds(120), out error))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(error))
            {
                error = caxaWasRunning
                    ? "CAXA 命令桥超时未就绪"
                    : "CAXA 已启动但命令桥超时未就绪";
            }

            return false;
        }

        private static bool IsCaxaProcessRunning()
        {
            return Process.GetProcessesByName("CDRAFT_M").Length > 0;
        }

        private static string? ResolveCaxaExe()
        {
            string? fromEnv = System.Environment.GetEnvironmentVariable("CAXA_EXE");
            if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv.Trim()))
            {
                return Path.GetFullPath(fromEnv.Trim());
            }

            // 注册表反查最可靠：CAXA 安装/修复关联时必然写入 shell\open\command，
            // 无论装在哪个盘哪个目录都能找到（本机即 D:\caxa2015\bin64\CDRAFT_M.exe）。
            string? fromRegistry = ResolveCaxaExeFromRegistry();
            if (fromRegistry != null)
            {
                Console.WriteLine($"opendwg: 从注册表关联解析到 CAXA：{fromRegistry}");
                return fromRegistry;
            }

            string[] candidates =
            {
                @"D:\my_programs\2015\bin64\CDRAFT_M.exe",
                @"C:\Program Files (x86)\CAXA\bin\Eb.exe",
                @"C:\Program Files\CAXA\bin\Eb.exe",
                @"C:\Program Files\CAXA\CAXA CAD 2024\bin64\CDRAFT_M.exe",
                @"C:\Program Files (x86)\CAXA\CAXA CAD 2024\bin64\CDRAFT_M.exe",
            };

            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                string path = candidate.Trim();
                if (File.Exists(path))
                {
                    return Path.GetFullPath(path);
                }
            }

            try
            {
                string[] roots =
                {
                    @"C:\Program Files\CAXA",
                    @"C:\Program Files (x86)\CAXA",
                    @"D:\my_programs",
                    @"D:\CAXA",
                };
                string[] names = { "CDRAFT_M.exe", "Eb.exe", "CAXA.exe" };
                foreach (string root in roots)
                {
                    if (!Directory.Exists(root))
                    {
                        continue;
                    }
                    foreach (string name in names)
                    {
                        string[] files = Directory.GetFiles(root, name, SearchOption.AllDirectories);
                        if (files.Length > 0)
                        {
                            return Path.GetFullPath(files[0]);
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// 从注册表关联反查 CAXA 主程序：先按 .dwg/.exb/.cxp 的默认 ProgID 找
        /// shell\open\command，再直查常见 CAXA ProgID。HKCR 是 HKLM+HKCU 合并视图，
        /// 用户级覆盖也会被考虑，与资源管理器双击行为一致。
        /// </summary>
        private static string? ResolveCaxaExeFromRegistry()
        {
            foreach (string ext in new[] { ".dwg", ".exb", ".cxp" })
            {
                try
                {
                    using RegistryKey? extKey = Registry.ClassesRoot.OpenSubKey(ext);
                    string? progId = extKey?.GetValue(null) as string;
                    if (string.IsNullOrWhiteSpace(progId))
                    {
                        continue;
                    }

                    string? exe = ParseCaxaExeFromProgId(progId);
                    if (exe != null)
                    {
                        return exe;
                    }
                }
                catch { }
            }

            foreach (string progId in new[] { "CaxaDraft.Document", "CAXA.EXE" })
            {
                string? exe = ParseCaxaExeFromProgId(progId);
                if (exe != null)
                {
                    return exe;
                }
            }

            return null;
        }

        private static string? ParseCaxaExeFromProgId(string progId)
        {
            try
            {
                using RegistryKey? cmdKey = Registry.ClassesRoot.OpenSubKey(progId + "\\shell\\open\\command");
                string? command = cmdKey?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(command))
                {
                    return null;
                }

                string? exe = ParseExecutableFromCommandLine(command);
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                {
                    return null;
                }

                // 只接受 CAXA 系列主程序，防止解析到 AutoCAD 的 AcLauncher 之类
                string name = Path.GetFileName(exe);
                if (name.Equals("CDRAFT_M.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Eb.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("CAXA.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFullPath(exe);
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// 从 shell\open\command 命令串中提取可执行文件路径，兼容
        /// "D:\...\CDRAFT_M.exe" "%1" 与 D:\...\CDRAFT_M.exe %1 两种写法。
        /// </summary>
        private static string? ParseExecutableFromCommandLine(string commandLine)
        {
            string s = (commandLine ?? string.Empty).Trim();
            if (s.Length == 0)
            {
                return null;
            }

            if (s[0] == '"')
            {
                int end = s.IndexOf('"', 1);
                return end < 0 ? null : s.Substring(1, end - 1);
            }

            int space = s.IndexOf(' ');
            return space < 0 ? s : s.Substring(0, space);
        }

        private static string? ResolveCadExe()
        {
            string? fromEnv = System.Environment.GetEnvironmentVariable("CAD_EXE");
            string[] candidates =
            {
                fromEnv ?? string.Empty,
                @"C:\Program Files\Autodesk\AutoCAD 2026\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2025\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2024\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2023\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2022\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2021\acad.exe",
                @"C:\Program Files\Autodesk\AutoCAD 2020\acad.exe",
            };

            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                string path = candidate.Trim();
                if (File.Exists(path))
                {
                    return Path.GetFullPath(path);
                }
            }

            try
            {
                string baseDir = @"C:\Program Files\Autodesk";
                if (Directory.Exists(baseDir))
                {
                    foreach (string dir in Directory.GetDirectories(baseDir, "AutoCAD*"))
                    {
                        string exe = Path.Combine(dir, "acad.exe");
                        if (File.Exists(exe))
                        {
                            return Path.GetFullPath(exe);
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static bool TryLaunchCaxa(out string error)
        {
            error = string.Empty;
            if (IsCaxaProcessRunning())
            {
                return true;
            }

            string? caxaExe = ResolveCaxaExe();
            if (string.IsNullOrEmpty(caxaExe))
            {
                error = "未找到 CAXA 可执行文件。请设置环境变量 CAXA_EXE 或安装到 D:\\my_programs\\2015\\bin64\\CDRAFT_M.exe。";
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = caxaExe,
                    UseShellExecute = true,
                });
                Console.WriteLine($"opendwg: 已启动 CAXA：{caxaExe}");
                return true;
            }
            catch (Exception ex)
            {
                error = $"启动 CAXA 失败：{ex.Message}";
                return false;
            }
        }

        private static bool WaitForCaxaBridgeReady(TimeSpan timeout, out string error)
        {
            error = string.Empty;
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (TryPingCaxaBridge())
                {
                    return true;
                }

                System.Threading.Thread.Sleep(1000);
            }

            error = $"等待 CAXA 命令桥超时（{timeout.TotalSeconds:0} 秒）";
            return false;
        }

        private static bool TryPingCaxaBridge()
        {
            string url = ResolveCaxaBridgeUrl() + "/";

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var payload = new JObject { ["action"] = "ping" };
                using var content = new StringContent(payload.ToString(), Encoding.UTF8, "application/json");
                var response = client.PostAsync(url, content).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    return false;
                }

                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                JObject? result = JObject.Parse(body);
                return result["success"]?.Value<bool>() ?? false;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveCaxaBridgeUrl()
        {
            string raw = (System.Environment.GetEnvironmentVariable("CAXA_BRIDGE_URL") ?? "http://127.0.0.1:8791").Trim();
            return raw.TrimEnd('/');
        }

        private static bool TryOpenViaCaxaBridge(string filePath, out string error)
        {
            error = string.Empty;
            string url = ResolveCaxaBridgeUrl() + "/";

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
                var payload = new JObject
                {
                    ["action"] = "open_dwg",
                    ["filePath"] = filePath
                };
                using var content = new StringContent(payload.ToString(), Encoding.UTF8, "application/json");
                var response = client.PostAsync(url, content).GetAwaiter().GetResult();
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                JObject? result = null;
                try
                {
                    result = JObject.Parse(body);
                }
                catch
                {
                    error = string.IsNullOrWhiteSpace(body)
                        ? $"CAXA 命令桥返回 HTTP {(int)response.StatusCode}"
                        : body;
                    return false;
                }

                bool success = result["success"]?.Value<bool>() ?? false;
                error = result["message"]?.Value<string>() ?? string.Empty;
                if (success)
                {
                    Console.WriteLine(string.IsNullOrWhiteSpace(error) ? $"已打开：{filePath}" : error);
                    return true;
                }

                if (string.IsNullOrWhiteSpace(error))
                {
                    error = $"CAXA 命令桥返回 HTTP {(int)response.StatusCode}";
                }
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static OpenTarget? SelectOpenTarget()
        {
            if (BridgeAutomationContext.SuppressUserDialogs)
            {
                string preferred = (System.Environment.GetEnvironmentVariable("SW_OPENDWG_TARGET") ?? "cad").Trim();
                if (preferred.Equals("caxa", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("opendwg: 桥接模式默认 CAXA（SW_OPENDWG_TARGET=caxa）");
                    return OpenTarget.Caxa;
                }

                Console.WriteLine("opendwg: 桥接模式跳过 CAD/CAXA 选择框，默认 CAD（可设 SW_OPENDWG_TARGET=caxa）");
                return OpenTarget.Cad;
            }

            OpenTarget? selectedTarget = null;

            using (var form = new Form())
            using (var btnCad = new Button())
            using (var btnCaxa = new Button())
            using (var btnCancel = new Button())
            {
                form.Text = "选择打开应用";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.ClientSize = new System.Drawing.Size(280, 90);

                btnCad.Text = "CAD";
                btnCad.SetBounds(15, 20, 75, 30);
                btnCad.Click += (_, __) =>
                {
                    selectedTarget = OpenTarget.Cad;
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                btnCaxa.Text = "CAXA";
                btnCaxa.SetBounds(102, 20, 75, 30);
                btnCaxa.Click += (_, __) =>
                {
                    selectedTarget = OpenTarget.Caxa;
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                btnCancel.Text = "取消";
                btnCancel.SetBounds(189, 20, 75, 30);
                btnCancel.Click += (_, __) =>
                {
                    form.DialogResult = DialogResult.Cancel;
                    form.Close();
                };

                form.Controls.Add(btnCad);
                form.Controls.Add(btnCaxa);
                form.Controls.Add(btnCancel);
                form.ShowDialog();
            }

            return selectedTarget;
        }
    }
}
