using System;
using System.Drawing;
using System.Windows.Forms;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 「插件工具」弹窗：复用 <see cref="PluginCommandsTaskPaneControl"/> 命令筛选列表。
    /// 由顶部菜单「插件 → 插件工具」或命令 1081 打开；非模态。
    /// </summary>
    public sealed class PluginCommandsForm : Form
    {
        private static PluginCommandsForm? openInstance;

        private readonly PluginCommandsTaskPaneControl commandsControl;

        /// <summary>打开或激活已有插件工具窗（单例）。</summary>
        public static void ShowOrActivate()
        {
            if (openInstance != null && !openInstance.IsDisposed)
            {
                if (openInstance.WindowState == FormWindowState.Minimized)
                {
                    openInstance.WindowState = FormWindowState.Normal;
                }

                openInstance.BringToFront();
                openInstance.Activate();
                openInstance.commandsControl.ReloadCommands();
                return;
            }

            openInstance = new PluginCommandsForm();
            openInstance.Show();
        }

        public PluginCommandsForm()
        {
            Text = "插件工具";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(480, 420);
            Size = new Size(640, 560);
            ShowInTaskbar = true;
            MinimizeBox = true;
            MaximizeBox = true;
            FormBorderStyle = FormBorderStyle.Sizable;
            Padding = new Padding(0);
            BackColor = SystemColors.Window;
            KeyPreview = true;

            commandsControl = new PluginCommandsTaskPaneControl
            {
                Dock = DockStyle.Fill,
            };
            Controls.Add(commandsControl);

            FormClosed += (_, __) =>
            {
                if (ReferenceEquals(openInstance, this))
                {
                    openInstance = null;
                }
            };

            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                }
            };
        }
    }
}
