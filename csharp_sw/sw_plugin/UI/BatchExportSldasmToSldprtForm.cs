using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using cad_tools;

namespace SolidWorksAddinStudy
{
    internal sealed class BatchExportSldasmToSldprtForm : Form
    {
        private readonly ListBox fileListBox;
        private readonly TextBox outputFolderTextBox;
        private readonly Label hintLabel;

        public IReadOnlyList<string> SelectedAssemblyPaths =>
            fileListBox.Items.Cast<string>().ToList();

        public string OutputDirectory => outputFolderTextBox.Text.Trim();

        public BatchExportSldasmToSldprtForm()
        {
            Text = "批量导出 SLDASM → SLDPRT";
            Size = new Size(640, 480);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            hintLabel = new Label
            {
                Text = "将 .sldasm 文件或文件夹拖入下方列表，也可点击「添加文件」。",
                Left = 12,
                Top = 12,
                Width = 600,
                Height = 32,
            };

            fileListBox = new ListBox
            {
                Left = 12,
                Top = 48,
                Width = 600,
                Height = 260,
                AllowDrop = true,
                SelectionMode = SelectionMode.MultiExtended,
                HorizontalScrollbar = true,
            };
            fileListBox.DragEnter += OnDragEnter;
            fileListBox.DragDrop += OnDragDrop;

            var outputLabel = new Label
            {
                Text = "输出文件夹：",
                Left = 12,
                Top = 320,
                Width = 90,
            };

            outputFolderTextBox = new TextBox
            {
                Left = 100,
                Top = 316,
                Width = 420,
                ReadOnly = true,
            };

            var browseFolderButton = new Button
            {
                Text = "浏览…",
                Left = 528,
                Top = 314,
                Width = 84,
            };
            browseFolderButton.Click += BrowseFolderButton_Click;

            var addFilesButton = new Button
            {
                Text = "添加文件",
                Left = 12,
                Top = 352,
                Width = 90,
            };
            addFilesButton.Click += AddFilesButton_Click;

            var removeButton = new Button
            {
                Text = "移除选中",
                Left = 108,
                Top = 352,
                Width = 90,
            };
            removeButton.Click += RemoveButton_Click;

            var clearButton = new Button
            {
                Text = "清空",
                Left = 204,
                Top = 352,
                Width = 70,
            };
            clearButton.Click += (_, _) => fileListBox.Items.Clear();

            var exportButton = new Button
            {
                Text = "开始导出",
                Left = 432,
                Top = 392,
                Width = 90,
                DialogResult = DialogResult.None,
            };
            exportButton.Click += ExportButton_Click;

            var cancelButton = new Button
            {
                Text = "取消",
                Left = 528,
                Top = 392,
                Width = 84,
                DialogResult = DialogResult.Cancel,
            };

            AcceptButton = exportButton;
            CancelButton = cancelButton;

            Controls.Add(hintLabel);
            Controls.Add(fileListBox);
            Controls.Add(outputLabel);
            Controls.Add(outputFolderTextBox);
            Controls.Add(browseFolderButton);
            Controls.Add(addFilesButton);
            Controls.Add(removeButton);
            Controls.Add(clearButton);
            Controls.Add(exportButton);
            Controls.Add(cancelButton);
        }

        private void OnDragEnter(object? sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                return;
            }

            e.Effect = DragDropEffects.None;
        }

        private void OnDragDrop(object? sender, DragEventArgs e)
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            {
                return;
            }

            AddPaths(paths);
        }

        private void AddFilesButton_Click(object? sender, EventArgs e)
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择装配体（.sldasm）",
                Filter = "SolidWorks 装配体 (*.sldasm)|*.sldasm|所有文件 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true,
            };

            if (dlg.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            AddPaths(dlg.FileNames);
        }

        private void BrowseFolderButton_Click(object? sender, EventArgs e)
        {
            string? folder = FolderPicker.SelectFolder();
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            outputFolderTextBox.Text = Path.GetFullPath(folder);
        }

        private void RemoveButton_Click(object? sender, EventArgs e)
        {
            var selected = fileListBox.SelectedItems.Cast<object>().ToList();
            foreach (object item in selected)
            {
                fileListBox.Items.Remove(item);
            }
        }

        private void ExportButton_Click(object? sender, EventArgs e)
        {
            if (fileListBox.Items.Count == 0)
            {
                MessageBox.Show(this, "请先添加至少一个 .sldasm 文件。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string outputDir = OutputDirectory;
            if (string.IsNullOrWhiteSpace(outputDir))
            {
                MessageBox.Show(this, "请选择输出文件夹。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                outputDir = Path.GetFullPath(outputDir);
                if (!Directory.Exists(outputDir))
                {
                    Directory.CreateDirectory(outputDir);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"输出文件夹无效：{ex.Message}", "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            outputFolderTextBox.Text = outputDir;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void AddPaths(IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (Directory.Exists(path))
                {
                    AddAssemblyFilesFromDirectory(path);
                    continue;
                }

                if (path.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    AddAssemblyPath(path);
                }
            }
        }

        private void AddAssemblyFilesFromDirectory(string directory)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*.sldasm", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return;
            }

            foreach (string file in files)
            {
                AddAssemblyPath(file);
            }
        }

        private void AddAssemblyPath(string path)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            foreach (string existing in fileListBox.Items)
            {
                if (string.Equals(existing, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            fileListBox.Items.Add(fullPath);
        }
    }
}
