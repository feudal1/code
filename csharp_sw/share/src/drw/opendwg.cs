using System;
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
            if (!TryOpenViaCaxaBridge(dwgFileName, out string error))
            {
                string bridgeUrl = ResolveCaxaBridgeUrl();
                ShowOpenFailure(
                    $"通过 CAXA 打开失败：{error}\n\n请确认 CAXA 已启动且已 CRXLOAD mycaxa.crx，命令桥地址：{bridgeUrl}");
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
