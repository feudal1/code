using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 零件出图状态弹窗：复刻 TS「零件出图状态」核心表格（筛选 / 刷新 / 选中 / 标记 / SLDDRW）。
    /// 由命令 1080 打开；非模态，便于边看列表边在装配体中选中零件。
    /// </summary>
    public sealed class PartDrawingStatusForm : Form
    {
        private static PartDrawingStatusForm? openInstance;

        private static readonly string[] KnownTypes =
        {
            "钣金件", "管件", "机加件", "组合件", "其他", "外购件",
        };

        private readonly ToolTip tip = new ToolTip();
        private readonly Label assemblyLabel;
        private readonly Label metaLabel;
        private readonly FlowLayoutPanel typeChipPanel;
        private readonly CheckBox markedOnlyBox;
        private readonly TextBox nameFilterBox;
        private readonly Button refreshButton;
        private readonly Button reloadButton;
        private readonly Button clearButton;
        private readonly Button packModelButton;
        private readonly ListView listView;
        private readonly Label statusLabel;

        private readonly List<DisplayRow> allRows = new List<DisplayRow>();
        private string assemblyPath = "";
        private long updatedAtMs;
        private string typeFilter = "";
        private bool busy;
        private FileSystemWatcher? jsonWatcher;
        private readonly System.Windows.Forms.Timer debounceTimer;

        private sealed class DisplayRow
        {
            public string PartName { get; set; } = "";
            public string PartType { get; set; } = "";
            public string Dimension { get; set; } = "";
            public string HasSlddrw { get; set; } = "无SLDDRW";
            public string EngineeringDrawing { get; set; } = "未出图";
            public string Expanded { get; set; } = "未展开";
            public string Quantity { get; set; } = "";
            public string CheckError { get; set; } = "";
            public string PartPath { get; set; } = "";
            public string DrawingPath { get; set; } = "";
            public bool Marked { get; set; }
        }

        /// <summary>打开或激活已有出图状态窗（单例）。</summary>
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
                openInstance.ReloadFromCache();
                return;
            }

            openInstance = new PartDrawingStatusForm();
            openInstance.Show();
        }

        public PartDrawingStatusForm()
        {
            Text = "零件出图状态";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(720, 480);
            Size = new Size(980, 640);
            ShowInTaskbar = true;
            MinimizeBox = true;
            MaximizeBox = true;
            FormBorderStyle = FormBorderStyle.Sizable;
            Padding = new Padding(8);
            BackColor = SystemColors.Window;
            KeyPreview = true;

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 72,
                Padding = new Padding(0, 0, 0, 4),
            };

            assemblyLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                AutoEllipsis = true,
                Text = "装配体：—",
                TextAlign = ContentAlignment.MiddleLeft,
            };

            metaLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 20,
                AutoEllipsis = true,
                ForeColor = SystemColors.GrayText,
                Text = "更新时间：—",
                TextAlign = ContentAlignment.MiddleLeft,
            };

            topPanel.Controls.Add(metaLabel);
            topPanel.Controls.Add(assemblyLabel);

            typeChipPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(0, 0, 0, 4),
                Margin = new Padding(0),
            };

            var filterPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 30,
                Padding = new Padding(0, 0, 0, 4),
            };

            markedOnlyBox = new CheckBox
            {
                Text = "仅标记",
                AutoSize = true,
                Dock = DockStyle.Right,
                CheckAlign = ContentAlignment.MiddleRight,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
            };
            markedOnlyBox.CheckedChanged += (_, __) => ApplyFilter();

            nameFilterBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font(Font.FontFamily, 9f),
            };
            nameFilterBox.TextChanged += (_, __) => ApplyFilter();

            filterPanel.Controls.Add(nameFilterBox);
            filterPanel.Controls.Add(markedOnlyBox);

            var buttonPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                Padding = new Padding(0, 4, 0, 0),
            };

            refreshButton = new Button
            {
                Text = "刷新模型",
                Width = 84,
                Height = 28,
                Dock = DockStyle.Right,
            };
            refreshButton.Click += (_, __) => RefreshModel();

            reloadButton = new Button
            {
                Text = "读缓存",
                Width = 72,
                Height = 28,
                Dock = DockStyle.Right,
                Margin = new Padding(0, 0, 6, 0),
            };
            reloadButton.Click += (_, __) => LoadFromCache(showStatus: true);

            clearButton = new Button
            {
                Text = "清除出图状态",
                Width = 104,
                Height = 28,
                Dock = DockStyle.Right,
                Margin = new Padding(0, 0, 6, 0),
            };
            clearButton.Click += (_, __) => ClearDrawingStatus();

            packModelButton = new Button
            {
                Text = "打包模型",
                Width = 84,
                Height = 28,
                Dock = DockStyle.Right,
                Margin = new Padding(0, 0, 6, 0),
            };
            packModelButton.Click += (_, __) => PackModel();

            statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Text = "点 ★ 标记 · 点 SLDDRW 列生成工程图 · 点其它列选中零件",
            };

            buttonPanel.Controls.Add(refreshButton);
            buttonPanel.Controls.Add(reloadButton);
            buttonPanel.Controls.Add(clearButton);
            buttonPanel.Controls.Add(packModelButton);
            buttonPanel.Controls.Add(statusLabel);

            listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = System.Windows.Forms.View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                ShowItemToolTips = true,
                Font = new Font(Font.FontFamily, 9f),
                GridLines = true,
            };
            // 行高：必须往 ImageList 塞一张图并给每行 ImageIndex，否则 HitTest/Bounds 会错位点到别的行
            var rowImages = new ImageList
            {
                ImageSize = new Size(1, 28),
                ColorDepth = ColorDepth.Depth32Bit,
            };
            using (var bmp = new Bitmap(1, 28))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                }

                rowImages.Images.Add("row", (Image)bmp.Clone());
            }

            listView.SmallImageList = rowImages;
            listView.Columns.Add("★", 28);
            listView.Columns.Add("零件名称", 110);
            listView.Columns.Add("类型", 56);
            listView.Columns.Add("尺寸", 72);
            listView.Columns.Add("SLDDRW", 72);
            listView.Columns.Add("DWG", 52);
            listView.Columns.Add("展开", 52);
            listView.Columns.Add("数量", 40);
            listView.Columns.Add("错误", 80);
            listView.MouseDown += ListView_MouseDown;
            listView.Resize += (_, __) => ResizeColumns();

            Controls.Add(listView);
            Controls.Add(buttonPanel);
            Controls.Add(filterPanel);
            Controls.Add(typeChipPanel);
            Controls.Add(topPanel);

            debounceTimer = new System.Windows.Forms.Timer { Interval = 400 };
            debounceTimer.Tick += (_, __) =>
            {
                debounceTimer.Stop();
                if (!busy)
                {
                    LoadFromCache(showStatus: false);
                }
            };

            Load += (_, __) =>
            {
                EnsureNameFilterCue();
                LoadFromCache(showStatus: true);
                StartJsonWatcher();
                ResizeColumns();
            };

            nameFilterBox.GotFocus += (_, __) =>
            {
                if (nameFilterBox.ForeColor == SystemColors.GrayText)
                {
                    nameFilterBox.Text = "";
                    nameFilterBox.ForeColor = SystemColors.WindowText;
                }
            };
            nameFilterBox.LostFocus += (_, __) => EnsureNameFilterCue();

            FormClosed += (_, __) =>
            {
                if (ReferenceEquals(openInstance, this))
                {
                    openInstance = null;
                }

                debounceTimer.Stop();
                debounceTimer.Dispose();
                tip.Dispose();
                StopJsonWatcher();
            };

            KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    Close();
                }
            };
        }

        /// <summary>供外部（桥接写盘后）主动刷新列表。</summary>
        public void ReloadFromCache()
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => LoadFromCache(showStatus: false)));
                return;
            }

            LoadFromCache(showStatus: false);
        }

        private void EnsureNameFilterCue()
        {
            if (string.IsNullOrWhiteSpace(nameFilterBox.Text) || nameFilterBox.ForeColor == SystemColors.GrayText)
            {
                nameFilterBox.ForeColor = SystemColors.GrayText;
                nameFilterBox.Text = "筛选零件名称…";
            }
        }

        private string GetNameFilterQuery()
        {
            if (nameFilterBox.ForeColor == SystemColors.GrayText)
            {
                return "";
            }

            return (nameFilterBox.Text ?? "").Trim();
        }

        private void StartJsonWatcher()
        {
            StopJsonWatcher();
            try
            {
                string path = PartDrawingStatusPublisher.LatestJsonPath;
                string? dir = Path.GetDirectoryName(path);
                string file = Path.GetFileName(path);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file) || !Directory.Exists(dir))
                {
                    return;
                }

                jsonWatcher = new FileSystemWatcher(dir, file)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                    EnableRaisingEvents = true,
                };
                jsonWatcher.Changed += OnJsonFileChanged;
                jsonWatcher.Created += OnJsonFileChanged;
                jsonWatcher.Renamed += OnJsonFileChanged;
            }
            catch
            {
                // ignore
            }
        }

        private void StopJsonWatcher()
        {
            if (jsonWatcher == null)
            {
                return;
            }

            try
            {
                jsonWatcher.EnableRaisingEvents = false;
                jsonWatcher.Changed -= OnJsonFileChanged;
                jsonWatcher.Created -= OnJsonFileChanged;
                jsonWatcher.Renamed -= OnJsonFileChanged;
                jsonWatcher.Dispose();
            }
            catch
            {
                // ignore
            }

            jsonWatcher = null;
        }

        private void OnJsonFileChanged(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated)
                {
                    return;
                }

                BeginInvoke(new Action(() =>
                {
                    debounceTimer.Stop();
                    debounceTimer.Start();
                }));
            }
            catch
            {
                // ignore
            }
        }

        private void LoadFromCache(bool showStatus)
        {
            if (!PartDrawingStatusPublisher.TryReadLatestParts(out string asm, out long updated, out List<PartStatusInfo> parts))
            {
                allRows.Clear();
                assemblyPath = "";
                updatedAtMs = 0;
                RebuildTypeChips();
                ApplyFilter();
                assemblyLabel.Text = "装配体：—（尚无缓存）";
                metaLabel.Text = "更新时间：—";
                if (showStatus)
                {
                    statusLabel.Text = "尚无出图状态缓存，请打开已保存装配体后点「刷新模型」";
                }

                return;
            }

            assemblyPath = asm ?? "";
            updatedAtMs = updated;
            allRows.Clear();
            foreach (PartStatusInfo p in parts)
            {
                if (p == null)
                {
                    continue;
                }

                allRows.Add(ToDisplayRow(p));
            }

            assemblyLabel.Text = "装配体：" + (string.IsNullOrEmpty(assemblyPath)
                ? "—"
                : Path.GetFileName(assemblyPath));
            tip.SetToolTip(assemblyLabel, string.IsNullOrEmpty(assemblyPath) ? "—" : assemblyPath);
            metaLabel.Text = "更新时间：" + FormatUpdatedAt(updatedAtMs) + $" · 共 {allRows.Count} 件";

            RebuildTypeChips();
            ApplyFilter();
            if (showStatus)
            {
                statusLabel.Text = $"已加载 {allRows.Count} 件";
            }
        }

        private static DisplayRow ToDisplayRow(PartStatusInfo p)
        {
            string dim = p.Dimension ?? "";
            string partType = NormalizeDisplayType(p.PartType ?? "");
            if (partType == "钣金件")
            {
                double? minDim = ParseMinDimensionMm(dim);
                if (minDim.HasValue && minDim.Value > 5.5 + 1e-9)
                {
                    partType = "机加件";
                }
            }

            string partPath = p.PartPath ?? "";
            return new DisplayRow
            {
                PartName = p.PartName ?? "",
                PartType = partType,
                Dimension = dim,
                HasSlddrw = string.IsNullOrWhiteSpace(p.HasSlddrw) ? "无SLDDRW" : p.HasSlddrw,
                EngineeringDrawing = string.IsNullOrWhiteSpace(p.IsDrawn) ? "未出图" : p.IsDrawn,
                Expanded = FormatExpanded(partType, p.Expanded),
                Quantity = p.Quantity ?? "",
                CheckError = p.CheckError ?? "",
                PartPath = partPath,
                DrawingPath = PartDrawingDrwFileStatus.GetSiblingSlddrwPath(partPath),
                Marked = p.Marked,
            };
        }

        private static string NormalizeDisplayType(string partType)
        {
            string t = (partType ?? "").Trim();
            return t == "钣金件展开错误" ? "钣金件" : t;
        }

        private static string FormatExpanded(string partType, string? expanded)
        {
            if (!string.Equals(NormalizeDisplayType(partType), "钣金件", StringComparison.Ordinal))
            {
                return "—";
            }

            return string.IsNullOrWhiteSpace(expanded) ? "未展开" : expanded.Trim();
        }

        private static double? ParseMinDimensionMm(string dimension)
        {
            string d = (dimension ?? "").Trim();
            if (d.Length == 0 || d == "000")
            {
                return null;
            }

            string first = d.Split('x')[0].Trim();
            if (double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                && n > 0)
            {
                return n;
            }

            if (double.TryParse(first, NumberStyles.Float, CultureInfo.CurrentCulture, out n) && n > 0)
            {
                return n;
            }

            return null;
        }

        private static string FormatUpdatedAt(long ms)
        {
            if (ms <= 0)
            {
                return "—";
            }

            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                return "—";
            }
        }

        private void RebuildTypeChips()
        {
            typeChipPanel.SuspendLayout();
            typeChipPanel.Controls.Clear();

            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (DisplayRow r in allRows)
            {
                string t = r.PartType ?? "";
                if (t.Length == 0)
                {
                    continue;
                }

                counts[t] = counts.TryGetValue(t, out int c) ? c + 1 : 1;
            }

            typeChipPanel.Controls.Add(MakeChip("全部", allRows.Count, typeFilter == ""));

            foreach (string known in KnownTypes)
            {
                if (counts.TryGetValue(known, out int c) && c > 0)
                {
                    typeChipPanel.Controls.Add(MakeChip(known, c, typeFilter == known));
                    counts.Remove(known);
                }
            }

            foreach (var kv in counts.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                typeChipPanel.Controls.Add(MakeChip(kv.Key, kv.Value, typeFilter == kv.Key));
            }

            typeChipPanel.ResumeLayout();
        }

        private Label MakeChip(string label, int count, bool active)
        {
            string key = label == "全部" ? "" : label;
            var chip = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 0, 6, 4),
                Padding = new Padding(6, 2, 6, 2),
                Text = $"{label} {count}",
                Cursor = Cursors.Hand,
                BackColor = active ? Color.FromArgb(232, 243, 255) : Color.FromArgb(240, 241, 243),
                ForeColor = active ? Color.FromArgb(22, 100, 255) : Color.FromArgb(51, 51, 51),
                Font = new Font(Font.FontFamily, 8.5f, active ? FontStyle.Bold : FontStyle.Regular),
                BorderStyle = BorderStyle.FixedSingle,
                Tag = key,
            };
            chip.Click += (_, __) =>
            {
                typeFilter = key ?? "";
                RebuildTypeChips();
                ApplyFilter();
            };
            return chip;
        }

        private void ApplyFilter()
        {
            string nameQ = GetNameFilterQuery();
            bool markedOnly = markedOnlyBox.Checked;
            string type = typeFilter ?? "";

            IEnumerable<DisplayRow> query = allRows;
            if (!string.IsNullOrEmpty(type))
            {
                query = query.Where(r => string.Equals(r.PartType, type, StringComparison.Ordinal));
            }

            if (markedOnly)
            {
                query = query.Where(r => r.Marked);
            }

            if (!string.IsNullOrEmpty(nameQ))
            {
                query = query.Where(r =>
                    (r.PartName ?? "").IndexOf(nameQ, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            var matched = query.ToList();
            listView.BeginUpdate();
            try
            {
                listView.Items.Clear();
                foreach (DisplayRow r in matched)
                {
                    var item = new ListViewItem(r.Marked ? "★" : "☆", 0);
                    item.UseItemStyleForSubItems = false;
                    item.SubItems.Add(r.PartName);
                    item.SubItems.Add(r.PartType);
                    item.SubItems.Add(r.Dimension);
                    item.SubItems.Add(r.HasSlddrw);
                    item.SubItems.Add(r.EngineeringDrawing);
                    item.SubItems.Add(r.Expanded);
                    item.SubItems.Add(r.Quantity);
                    string err = (r.CheckError ?? "").Trim();
                    item.SubItems.Add(string.IsNullOrEmpty(err) ? "" : (err.Length > 24 ? err.Substring(0, 24) + "…" : err));
                    item.Tag = r;
                    item.ToolTipText = BuildToolTip(r);

                    Color rowBg = SystemColors.Window;
                    if (!string.IsNullOrEmpty(err))
                    {
                        bool plate = err.StartsWith("板厚对不上", StringComparison.Ordinal) || err.Contains("板厚对不上");
                        rowBg = plate ? Color.FromArgb(210, 230, 255) : Color.FromArgb(255, 220, 220);
                    }
                    else if (r.Marked)
                    {
                        rowBg = Color.FromArgb(255, 249, 230);
                    }

                    for (int i = 0; i < item.SubItems.Count; i++)
                    {
                        item.SubItems[i].BackColor = rowBg;
                        item.SubItems[i].ForeColor = SystemColors.WindowText;
                    }

                    // SLDDRW 列：有工程图绿色（对齐 TS badge）
                    const int slddrwCol = 4;
                    if (string.Equals((r.HasSlddrw ?? "").Trim(), "有SLDDRW", StringComparison.Ordinal))
                    {
                        item.SubItems[slddrwCol].ForeColor = Color.FromArgb(6, 120, 60);
                        item.SubItems[slddrwCol].BackColor = Color.FromArgb(210, 245, 220);
                    }
                    else
                    {
                        item.SubItems[slddrwCol].ForeColor = Color.FromArgb(140, 90, 20);
                        item.SubItems[slddrwCol].BackColor = Color.FromArgb(255, 240, 210);
                    }

                    listView.Items.Add(item);
                }
            }
            finally
            {
                listView.EndUpdate();
            }

            statusLabel.Text = matched.Count == allRows.Count
                ? $"共 {allRows.Count} 件"
                : $"显示 {matched.Count} / {allRows.Count}";
        }

        private static string BuildToolTip(DisplayRow r)
        {
            var lines = new List<string>
            {
                r.PartName,
                $"类型：{r.PartType}",
                $"尺寸：{r.Dimension}",
                $"SLDDRW：{r.HasSlddrw}",
                $"DWG：{r.EngineeringDrawing}",
                $"展开：{r.Expanded}",
                $"数量：{r.Quantity}",
            };
            if (!string.IsNullOrWhiteSpace(r.PartPath))
            {
                lines.Add(r.PartPath);
            }

            if (!string.IsNullOrWhiteSpace(r.CheckError))
            {
                lines.Add("错误：" + r.CheckError.Trim());
            }

            return string.Join("\r\n", lines);
        }

        private void ResizeColumns()
        {
            if (listView.Columns.Count < 9)
            {
                return;
            }

            int w = Math.Max(260, listView.ClientSize.Width - 4);
            listView.Columns[0].Width = 28;
            listView.Columns[1].Width = Math.Max(90, w * 28 / 100);
            listView.Columns[2].Width = 56;
            listView.Columns[3].Width = 72;
            listView.Columns[4].Width = 72;
            listView.Columns[5].Width = 52;
            listView.Columns[6].Width = 52;
            listView.Columns[7].Width = 40;
            int used = 0;
            for (int i = 0; i < 8; i++)
            {
                used += listView.Columns[i].Width;
            }

            listView.Columns[8].Width = Math.Max(60, w - used);
        }

        private void SetBusy(bool value, bool lockList = false)
        {
            busy = value;
            refreshButton.Enabled = !value;
            reloadButton.Enabled = !value;
            clearButton.Enabled = !value;
            packModelButton.Enabled = !value;
            // 仅刷新模型时锁表；选中/标记禁用整表会打断高亮，像点错行
            listView.Enabled = !(lockList && value);
        }

        private void RefreshModel()
        {
            var host = AddinStudy.Current;
            SldWorks? app = AddinStudy.GetSwApp();
            if (host == null || app == null)
            {
                statusLabel.Text = "插件未连接";
                return;
            }

            ModelDoc2? model = app.IActiveDoc2;
            if (model == null || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                statusLabel.Text = "请先打开已保存的装配体";
                return;
            }

            SetBusy(true, lockList: true);
            statusLabel.Text = "刷新模型中…";
            try
            {
                PartDrawingRefreshOutcome outcome = PartDrawingStatusService.RefreshFromAssemblyModel(
                    app,
                    model,
                    runKFactorBatchCheck: false,
                    generateThumbnails: true,
                    skipConfigWrite: false);

                if (!outcome.Ok)
                {
                    statusLabel.Text = string.IsNullOrWhiteSpace(outcome.ErrorMessage)
                        ? "刷新失败"
                        : outcome.ErrorMessage;
                    return;
                }

                LoadFromCache(showStatus: false);
                string wf = (outcome.WorkflowSummary ?? "").Trim();
                statusLabel.Text = string.IsNullOrEmpty(wf)
                    ? $"刷新完成：{allRows.Count} 件"
                    : $"刷新完成：{allRows.Count} 件 · {wf}";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "刷新异常：" + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// 在当前装配体目录下创建同名子文件夹，单一文件夹模式 Pack and Go；
        /// 弹窗询问是否同时复制「钣金」「方管」文件夹。
        /// </summary>
        private void PackModel()
        {
            if (busy)
            {
                return;
            }

            SldWorks? app = AddinStudy.GetSwApp();
            if (app == null)
            {
                statusLabel.Text = "插件未连接";
                return;
            }

            ModelDoc2? model = app.IActiveDoc2;
            if (model == null || model.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                statusLabel.Text = "请先打开已保存的装配体";
                MessageBox.Show(this, "请先打开并保存装配体后再打包。", "打包模型", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string asmPath = model.GetPathName()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(asmPath) || !File.Exists(asmPath))
            {
                statusLabel.Text = "请先保存装配体后再打包";
                MessageBox.Show(this, "请先保存装配体后再打包。", "打包模型", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            DialogResult copyChoice = MessageBox.Show(
                this,
                "是否把装配体文件夹内的「钣金」和「方管」目录一起复制到打包子文件夹？\n\n是 = 打包并复制\n否 = 仅打包模型\n取消 = 不打包",
                "打包模型",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (copyChoice == DialogResult.Cancel)
            {
                return;
            }

            bool copyFolders = copyChoice == DialogResult.Yes;
            DialogResult zipChoice = MessageBox.Show(
                this,
                "打包后是否压缩成 zip？\n\n是 = 在装配体目录生成同名 zip（与打包文件夹并列）\n否 = 只保留打包文件夹",
                "打包模型",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            bool compressToZip = zipChoice == DialogResult.Yes;
            SetBusy(true, lockList: true);
            statusLabel.Text = copyFolders
                ? (compressToZip ? "正在打包模型、复制钣金/方管并压缩 zip…" : "正在打包模型并复制钣金/方管…")
                : (compressToZip ? "正在打包模型并压缩 zip…" : "正在打包模型…");
            try
            {
                AssemblyPackAndGoService.PackModelOperationResult result =
                    AssemblyPackAndGoService.ExecutePackModel(app, model, copyFolders, compressToZip);
                if (!result.Success)
                {
                    statusLabel.Text = "打包失败：" + result.Message;
                    MessageBox.Show(
                        this,
                        "打包模型失败：" + result.Message + "\n详情已写入插件日志。",
                        "打包模型",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                string destDisplay = result.DestinationFolder.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                string msg = result.Message.Replace("；", "\n");
                string missingNotice = AssemblyPackAndGoService.FormatMissingFoldersNotice(result.MissingFolders);
                if (!string.IsNullOrEmpty(missingNotice))
                {
                    msg += "\n" + missingNotice;
                }
                else if (result.CopyErrors.Count > 0)
                {
                    msg += "\n复制出错：" + string.Join("；", result.CopyErrors);
                }

                if (!string.IsNullOrWhiteSpace(result.ZipPath))
                {
                    msg += "\n已压缩：" + result.ZipPath;
                }
                else if (!string.IsNullOrWhiteSpace(result.ZipError))
                {
                    msg += "\n压缩 zip 失败：" + result.ZipError;
                }

                statusLabel.Text = msg.Replace('\n', ' ');
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = !string.IsNullOrWhiteSpace(result.ZipPath)
                            ? "/select,\"" + result.ZipPath + "\""
                            : "\"" + destDisplay + "\"",
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("打开打包文件夹失败: " + ex.Message);
                }

                MessageBox.Show(
                    this,
                    msg,
                    "打包模型",
                    MessageBoxButtons.OK,
                    string.IsNullOrEmpty(missingNotice)
                    && result.CopyErrors.Count == 0
                    && string.IsNullOrWhiteSpace(result.ZipError)
                        ? MessageBoxIcon.Information
                        : MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                PluginRuntimeLog.BeginEntry("SolidWorks", "打包模型", asmPath);
                try
                {
                    PluginRuntimeLog.WriteLine("[pack_model] 窗体异常：" + ex);
                }
                finally
                {
                    PluginRuntimeLog.EndEntry(false);
                }

                statusLabel.Text = "打包异常：" + ex.Message;
                MessageBox.Show(
                    this,
                    "打包模型失败：" + ex.Message + "\n详情已写入插件日志。",
                    "打包模型",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// 清除出图状态：删除最新快照 JSON 与当前装配体持久化项目（快照/已出图/标记），并解除装配体绑定。
        /// 解绑后「复制工程图到剪贴板」（copyfile）不再把 DWG 额外复制到订单（装配体）文件夹。
        /// </summary>
        private void ClearDrawingStatus()
        {
            if (busy)
            {
                return;
            }

            string current = assemblyPath;
            if (string.IsNullOrEmpty(current))
            {
                PartDrawingStatusPublisher.TryReadLatestParts(out current, out _, out _);
            }

            string name = string.IsNullOrWhiteSpace(current) ? "" : Path.GetFileName(current.Trim());
            string confirmText = string.IsNullOrEmpty(name)
                ? "确定清除当前出图状态？\n将清空零件列表并解除装配体绑定；之后复制工程图不再额外复制到订单文件夹。"
                : $"确定清除装配体「{name}」的出图状态？\n将清空零件列表与已标记、解除装配体绑定；之后复制工程图不再额外复制到订单文件夹。";
            if (MessageBox.Show(
                    this,
                    confirmText,
                    "清除出图状态",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning)
                != DialogResult.OK)
            {
                return;
            }

            SetBusy(true);
            try
            {
                string cleared = PartDrawingStatusService.ClearDrawingStatus();
                LoadFromCache(showStatus: true);
                statusLabel.Text = string.IsNullOrWhiteSpace(cleared)
                    ? "已清除出图状态；复制工程图不再额外复制到订单文件夹"
                    : $"已清除出图状态（{Path.GetFileName(cleared.Trim())}）；复制工程图不再额外复制到订单文件夹";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "清除出图状态异常：" + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>
        /// 按 Y 扫可见行 Bounds 取命中行，避免 SmallImageList 行高下 HitTest 错行。
        /// </summary>
        private bool TryHitRow(Point clientPt, out ListViewItem? item, out DisplayRow? row, out int columnIndex)
        {
            item = null;
            row = null;
            columnIndex = -1;
            if (listView.Items.Count == 0)
            {
                return false;
            }

            int start = listView.TopItem?.Index ?? 0;
            for (int i = start; i < listView.Items.Count; i++)
            {
                ListViewItem candidate = listView.Items[i];
                Rectangle bounds = candidate.Bounds;
                if (clientPt.Y < bounds.Top)
                {
                    break;
                }

                if (clientPt.Y >= bounds.Bottom)
                {
                    continue;
                }

                item = candidate;
                row = candidate.Tag as DisplayRow;
                // 注意：Details 模式下 SubItems[0].Bounds.Width 会铺满整行，不能用 Right 判列；
                // 用下一列的 Left（或本列 Width）作为右边界。
                columnIndex = GetColumnIndexAtX(candidate, clientPt.X);
                return row != null;
            }

            return false;
        }

        private int GetColumnIndexAtX(ListViewItem item, int x)
        {
            int colCount = Math.Min(listView.Columns.Count, item.SubItems.Count);
            for (int c = 0; c < colCount; c++)
            {
                int left = item.SubItems[c].Bounds.Left;
                int right = c + 1 < colCount
                    ? item.SubItems[c + 1].Bounds.Left
                    : left + Math.Max(8, listView.Columns[c].Width);
                if (x >= left && x < right)
                {
                    return c;
                }
            }

            // 点在行内但未落入列宽（例如最右空白）→ 当名称列，仅选中
            return 1;
        }

        private void ListView_MouseDown(object? sender, MouseEventArgs e)
        {
            if (busy || e.Button != MouseButtons.Left)
            {
                return;
            }

            if (!TryHitRow(e.Location, out ListViewItem? item, out DisplayRow? row, out int col) || row == null || item == null)
            {
                return;
            }

            item.Selected = true;
            item.Focused = true;

            // 仅 ★ 列标记；SLDDRW 列（有/无）→ newdrw；其余列选中零件
            if (col == 0)
            {
                ToggleMark(row);
                return;
            }

            if (col == 4)
            {
                RunNewDrw(row);
                return;
            }

            SelectInAssembly(row);
        }

        private void SelectInAssembly(DisplayRow row)
        {
            SldWorks? app = AddinStudy.GetSwApp();
            if (app == null)
            {
                statusLabel.Text = "插件未连接";
                return;
            }

            SetBusy(true);
            try
            {
                bool ok = PartDrawingAssemblySelection.TrySelectByBomPartName(
                    app,
                    string.IsNullOrEmpty(assemblyPath) ? null : assemblyPath,
                    row.PartName,
                    string.IsNullOrEmpty(row.PartPath) ? null : row.PartPath,
                    out string message);
                statusLabel.Text = ok
                    ? (string.IsNullOrWhiteSpace(message) ? $"已选中：{row.PartName}" : message)
                    : (string.IsNullOrWhiteSpace(message) ? "选中失败" : message);
            }
            catch (Exception ex)
            {
                statusLabel.Text = "选中异常：" + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void ToggleMark(DisplayRow row)
        {
            bool next = !row.Marked;
            string asm = assemblyPath;
            if (string.IsNullOrEmpty(asm)
                && !PartDrawingStatusPublisher.TryReadLatestParts(out asm, out _, out _))
            {
                statusLabel.Text = "无装配体路径，请先刷新模型";
                return;
            }

            try
            {
                PartStatusProjectStore.SavePartMark(asm, row.PartName, row.PartPath, next);
                PartDrawingStatusPublisher.TryApplyPartMarked(
                    asm,
                    row.PartName,
                    row.PartPath,
                    next,
                    out _,
                    out _);

                row.Marked = next;
                // 「仅标记」取消标记时行会消失，才整表重刷；否则就地改，避免滚动跳动
                if (markedOnlyBox.Checked && !next)
                {
                    ApplyFilter();
                }
                else
                {
                    RefreshRowVisual(row);
                }

                statusLabel.Text = next ? $"已标记：{row.PartName}" : $"已取消标记：{row.PartName}";
            }
            catch (Exception ex)
            {
                statusLabel.Text = "标记失败：" + ex.Message;
            }
        }

        private void RefreshRowVisual(DisplayRow row)
        {
            foreach (ListViewItem item in listView.Items)
            {
                if (!ReferenceEquals(item.Tag, row))
                {
                    continue;
                }

                item.Text = row.Marked ? "★" : "☆";
                item.ImageIndex = 0;
                Color rowBg = SystemColors.Window;
                string err = (row.CheckError ?? "").Trim();
                if (!string.IsNullOrEmpty(err))
                {
                    bool plate = err.StartsWith("板厚对不上", StringComparison.Ordinal) || err.Contains("板厚对不上");
                    rowBg = plate ? Color.FromArgb(210, 230, 255) : Color.FromArgb(255, 220, 220);
                }
                else if (row.Marked)
                {
                    rowBg = Color.FromArgb(255, 249, 230);
                }

                for (int i = 0; i < item.SubItems.Count; i++)
                {
                    item.SubItems[i].BackColor = rowBg;
                    item.SubItems[i].ForeColor = SystemColors.WindowText;
                }

                const int slddrwCol = 4;
                if (item.SubItems.Count > slddrwCol)
                {
                    if (string.Equals((row.HasSlddrw ?? "").Trim(), "有SLDDRW", StringComparison.Ordinal))
                    {
                        item.SubItems[slddrwCol].ForeColor = Color.FromArgb(6, 120, 60);
                        item.SubItems[slddrwCol].BackColor = Color.FromArgb(210, 245, 220);
                    }
                    else
                    {
                        item.SubItems[slddrwCol].ForeColor = Color.FromArgb(140, 90, 20);
                        item.SubItems[slddrwCol].BackColor = Color.FromArgb(255, 240, 210);
                    }
                }

                item.Selected = true;
                item.Focused = true;
                break;
            }
        }

        private void RunNewDrw(DisplayRow row)
        {
            var host = AddinStudy.Current;
            SldWorks? app = AddinStudy.GetSwApp();
            if (host == null || app == null)
            {
                statusLabel.Text = "插件未连接";
                return;
            }

            SetBusy(true);
            try
            {
                // 先选中再跑 newdrw（与 TS 点 SLDDRW 徽章一致）
                PartDrawingAssemblySelection.TrySelectByBomPartName(
                    app,
                    string.IsNullOrEmpty(assemblyPath) ? null : assemblyPath,
                    row.PartName,
                    string.IsNullOrEmpty(row.PartPath) ? null : row.PartPath,
                    out _);

                if (!string.IsNullOrWhiteSpace(row.DrawingPath) && File.Exists(row.DrawingPath)
                    && (Control.ModifierKeys & Keys.Control) == Keys.Control)
                {
                    OpenDrawing(app, row.DrawingPath);
                    statusLabel.Text = "已打开工程图：" + Path.GetFileName(row.DrawingPath);
                    return;
                }

                statusLabel.Text = $"执行 newdrw：{row.PartName}…";
                if (!host.ExecuteCommandByName("new_drw_menu"))
                {
                    statusLabel.Text = "newdrw 执行失败";
                    return;
                }

                statusLabel.Text = $"已执行 newdrw：{row.PartName}";
                // 命令可能改磁盘状态；稍后再读缓存
                debounceTimer.Stop();
                debounceTimer.Start();
            }
            catch (Exception ex)
            {
                statusLabel.Text = "newdrw 异常：" + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        private static void OpenDrawing(SldWorks app, string drawingPath)
        {
            int errors = 0;
            int warnings = 0;
            app.OpenDoc6(
                drawingPath,
                (int)swDocumentTypes_e.swDocDRAWING,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                "",
                ref errors,
                ref warnings);
        }
    }
}
