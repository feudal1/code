using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace tools
{
    public class opendwg
    {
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

            const string autoCadPath = @"C:\Program Files\Autodesk\AutoCAD 2022\acad.exe";
            const string caxaPath = @"C:\Program Files (x86)\CAXA\bin\Eb.exe";

            string? selectedApp = SelectOpenApp(autoCadPath, caxaPath);
            if (string.IsNullOrEmpty(selectedApp))
            {
                return;
            }

            if (!File.Exists(selectedApp))
            {
                MessageBox.Show($"未找到应用：{selectedApp}", "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = selectedApp,
                Arguments = $"\"{dwgFileName}\"",
                UseShellExecute = true
            });
            

        }

        private static string? SelectOpenApp(string autoCadPath, string caxaPath)
        {
            string? selectedApp = null;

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
                    selectedApp = autoCadPath;
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                };

                btnCaxa.Text = "CAXA";
                btnCaxa.SetBounds(102, 20, 75, 30);
                btnCaxa.Click += (_, __) =>
                {
                    selectedApp = caxaPath;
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

            return selectedApp;
        }
    }
}