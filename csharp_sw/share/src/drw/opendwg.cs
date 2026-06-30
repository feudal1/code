using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Forms;
using cad_tools;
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

            OpenTarget? selectedTarget = SelectOpenTarget();
            if (selectedTarget == null)
            {
                return;
            }

            switch (selectedTarget.Value)
            {
                case OpenTarget.Cad:
                    OpenInRunningCad(dwgFileName);
                    break;
                case OpenTarget.Caxa:
                    OpenInRunningCaxa(dwgFileName);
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

        private static void OpenInRunningCad(string dwgFileName)
        {
            try
            {
                if (open_cad_doc_by_name.run(dwgFileName))
                {
                    return;
                }

                ShowOpenFailure(
                    "未找到运行中的 AutoCAD 实例，或打开图纸失败。\n\n请先手动启动 AutoCAD 后再试。");
            }
            catch (Exception ex)
            {
                ShowOpenFailure($"通过 AutoCAD 打开失败：{ex.Message}");
            }
        }

        private static void OpenInRunningCaxa(string dwgFileName)
        {
            if (!EnsureCaxaBridgeReady(out string ensureError))
            {
                string bridgeUrl = ResolveCaxaBridgeUrl();
                ShowOpenFailure(
                    $"通过 CAXA 打开失败：{ensureError}\n\n请确认 CAXA 已启动且已 CRXLOAD mycaxa.crx，命令桥地址：{bridgeUrl}");
                return;
            }

            if (!TryOpenViaCaxaBridge(dwgFileName, out string error))
            {
                string bridgeUrl = ResolveCaxaBridgeUrl();
                ShowOpenFailure(
                    $"通过 CAXA 打开失败：{error}\n\n请确认 CAXA 已启动且已 CRXLOAD mycaxa.crx，命令桥地址：{bridgeUrl}");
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
            string[] candidates =
            {
                fromEnv ?? string.Empty,
                @"D:\my_programs\2015\bin64\CDRAFT_M.exe",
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
