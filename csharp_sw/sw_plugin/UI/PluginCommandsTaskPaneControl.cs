using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 插件工具命令列表控件：列出 [Command(CommandBar)] 命令，支持按名称筛选。
    /// 由 <see cref="PluginCommandsForm"/> 承载（顶部菜单「插件 → 插件工具」）。
    /// </summary>
    public sealed class PluginCommandsTaskPaneControl : UserControl
    {
        private readonly TextBox filterBox;
        private readonly ListView listView;
        private readonly Button runButton;
        private readonly Button refreshButton;
        private readonly Label statusLabel;
        private readonly Label hintLabel;
        private readonly Label versionLabel;

        private List<CommandRow> allRows = new List<CommandRow>();

        private sealed class CommandRow
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public string LocalizedName { get; set; } = "";
            public string Tooltip { get; set; } = "";
        }

        public PluginCommandsTaskPaneControl()
        {
            Dock = DockStyle.Fill;
            MinimumSize = new Size(260, 320);
            Padding = new Padding(8);
            BackColor = SystemColors.Window;

            hintLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                Text = "输入关键字筛选，双击或点「执行」运行",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(0, 0, 0, 4),
            };

            versionLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = SystemColors.GrayText,
                AutoEllipsis = true,
            };

            var filterPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(0, 0, 0, 4),
            };

            filterBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font(Font.FontFamily, 9f),
            };
            filterBox.TextChanged += (_, __) => ApplyFilter();
            filterBox.KeyDown += FilterBox_KeyDown;

            filterPanel.Controls.Add(filterBox);

            var buttonPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                Padding = new Padding(0, 4, 0, 0),
            };

            runButton = new Button
            {
                Text = "执行",
                Width = 72,
                Height = 28,
                Dock = DockStyle.Right,
            };
            runButton.Click += (_, __) => RunSelected();

            refreshButton = new Button
            {
                Text = "刷新",
                Width = 72,
                Height = 28,
                Dock = DockStyle.Right,
                Margin = new Padding(0, 0, 6, 0),
            };
            refreshButton.Click += (_, __) => ReloadCommands();

            statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Text = "",
            };

            // Dock.Right：先加的靠最右
            buttonPanel.Controls.Add(runButton);
            buttonPanel.Controls.Add(refreshButton);
            buttonPanel.Controls.Add(statusLabel);

            listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                ShowItemToolTips = true,
                Font = new Font(Font.FontFamily, 9f),
            };
            listView.Columns.Add("ID", 48);
            listView.Columns.Add("名称", 120);
            listView.Columns.Add("键名", 110);
            listView.Columns.Add("说明", 160);
            listView.DoubleClick += (_, __) => RunSelected();
            listView.KeyDown += ListView_KeyDown;
            listView.Resize += (_, __) => ResizeColumns();

            Controls.Add(listView);
            Controls.Add(buttonPanel);
            Controls.Add(filterPanel);
            Controls.Add(hintLabel);
            Controls.Add(versionLabel);

            // Placeholder-like cue via GotFocus/LostFocus
            filterBox.GotFocus += (_, __) =>
            {
                if (filterBox.ForeColor == SystemColors.GrayText)
                {
                    filterBox.Text = "";
                    filterBox.ForeColor = SystemColors.WindowText;
                }
            };
            filterBox.LostFocus += (_, __) => EnsureFilterCue();

            Load += (_, __) =>
            {
                ReloadCommands();
                EnsureFilterCue();
                ResizeColumns();
            };
        }

        public void ReloadCommands()
        {
            UpdateVersionInfo();
            allRows = AddinStudy.GetCommandBarCommandRows()
                .Select(x => new CommandRow
                {
                    Id = x.Id,
                    Name = x.Name ?? "",
                    LocalizedName = x.LocalizedName ?? "",
                    Tooltip = x.Tooltip ?? "",
                })
                .OrderBy(x => x.Id)
                .ToList();

            ApplyFilter();
            statusLabel.Text = $"共 {allRows.Count} 条命令";
        }

        /// <summary>显示当前加载插件的版本与 DLL 最后写入时间，兼容 Loader 热重载 slot。</summary>
        private void UpdateVersionInfo()
        {
            Assembly assembly = typeof(AddinStudy).Assembly;
            string version = PluginHotReload.FormatInformationalVersion(assembly);
            string assemblyPath = assembly.Location;

            if (PluginHotReload.TryGetCoreSlot(assembly, out string slotDirectory))
            {
                string slotAssemblyPath = Path.Combine(slotDirectory, "sw_plugin.dll");
                if (File.Exists(slotAssemblyPath))
                {
                    assemblyPath = slotAssemblyPath;
                }
            }

            string updatedAt = PluginHotReload.FormatBuildStamp(assemblyPath);
            versionLabel.Text = $"插件版本：{version}  ·  更新日期：{updatedAt}";
        }

        private void EnsureFilterCue()
        {
            if (string.IsNullOrWhiteSpace(filterBox.Text) || filterBox.ForeColor == SystemColors.GrayText)
            {
                filterBox.ForeColor = SystemColors.GrayText;
                filterBox.Text = "筛选 ID / 名称 / 键名 / 说明…";
            }
        }

        private string GetFilterQuery()
        {
            if (filterBox.ForeColor == SystemColors.GrayText)
            {
                return "";
            }

            return (filterBox.Text ?? "").Trim();
        }

        private void ApplyFilter()
        {
            string q = GetFilterQuery().ToLowerInvariant();
            IEnumerable<CommandRow> rows = allRows;
            if (!string.IsNullOrEmpty(q))
            {
                rows = allRows.Where(c =>
                    c.Id.ToString().IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.LocalizedName ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.Tooltip ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            var matched = rows.ToList();
            listView.BeginUpdate();
            try
            {
                listView.Items.Clear();
                foreach (var c in matched)
                {
                    var item = new ListViewItem(c.Id.ToString());
                    item.SubItems.Add(c.Name);
                    item.SubItems.Add(c.LocalizedName);
                    item.SubItems.Add(c.Tooltip);
                    item.Tag = c;
                    item.ToolTipText = string.IsNullOrWhiteSpace(c.Tooltip)
                        ? $"{c.Id}.{c.Name} ({c.LocalizedName})"
                        : c.Tooltip;
                    listView.Items.Add(item);
                }
            }
            finally
            {
                listView.EndUpdate();
            }

            if (!string.IsNullOrEmpty(q))
            {
                statusLabel.Text = $"筛选到 {matched.Count} / {allRows.Count}";
            }
            else
            {
                statusLabel.Text = $"共 {allRows.Count} 条命令";
            }
        }

        private void ResizeColumns()
        {
            if (listView.Columns.Count < 4)
            {
                return;
            }

            int w = Math.Max(200, listView.ClientSize.Width - 4);
            listView.Columns[0].Width = 48;
            listView.Columns[1].Width = Math.Max(80, w * 30 / 100);
            listView.Columns[2].Width = Math.Max(70, w * 28 / 100);
            listView.Columns[3].Width = Math.Max(80, w - listView.Columns[0].Width - listView.Columns[1].Width - listView.Columns[2].Width);
        }

        private void FilterBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (listView.Items.Count == 1)
                {
                    listView.Items[0].Selected = true;
                    listView.Items[0].Focused = true;
                    RunSelected();
                }
                else if (listView.SelectedItems.Count > 0)
                {
                    RunSelected();
                }
                else if (listView.Items.Count > 0)
                {
                    listView.Items[0].Selected = true;
                    listView.Items[0].Focused = true;
                    listView.Focus();
                }
            }
            else if (e.KeyCode == Keys.Down && listView.Items.Count > 0)
            {
                e.SuppressKeyPress = true;
                listView.Focus();
                if (listView.SelectedItems.Count == 0)
                {
                    listView.Items[0].Selected = true;
                    listView.Items[0].Focused = true;
                }
            }
        }

        private void ListView_KeyDown(object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                RunSelected();
            }
        }

        private void RunSelected()
        {
            if (listView.SelectedItems.Count == 0)
            {
                statusLabel.Text = "请先选择一条命令";
                return;
            }

            if (listView.SelectedItems[0].Tag is not CommandRow row)
            {
                statusLabel.Text = "无效的命令行";
                return;
            }

            var host = AddinStudy.Current;
            if (host == null)
            {
                statusLabel.Text = "插件未连接";
                return;
            }

            statusLabel.Text = $"执行中：{row.Name}…";
            runButton.Enabled = false;
            try
            {
                if (!host.TryExecuteCommandById(row.Id, out string errorMessage))
                {
                    statusLabel.Text = string.IsNullOrWhiteSpace(errorMessage)
                        ? $"执行失败：{row.Name}"
                        : errorMessage;
                    return;
                }

                statusLabel.Text = $"已执行：{row.Id}.{row.Name}";
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"执行异常：{ex.Message}";
            }
            finally
            {
                runButton.Enabled = true;
            }
        }
    }
}
