using System;

using System.Collections.Generic;

using System.Drawing;

using System.IO;

using System.Linq;

using System.Windows.Forms;

using tools;



namespace SolidWorksAddinStudy.UI

{

    /// <summary>

    /// 注册拓扑零件：先选基础型材，再选/新建功能构件（含缩略图）。

    /// </summary>

    internal sealed class TopologyPartPickerDialog : Form

    {

        private const int ThumbCellWidth = 112;

        private const int ThumbCellHeight = 140;



        private readonly FlowLayoutPanel _grid;

        private readonly Label _hintLabel;

        private readonly Label _baseProfileLabel;

        private readonly TextBox _newFunctionalBox;

        private readonly Button _createButton;

        private readonly Button _cancelButton;

        private readonly Panel _baseProfilePanel;

        private readonly Panel _headerPanel;

        private readonly Panel _footerPanel;

        private string? _selectedFunctional;

        private string _selectedBaseProfile;



        public string? SelectedFunctionalComponent => _selectedFunctional;

        public string SelectedBaseProfile => _selectedBaseProfile;



        public TopologyPartPickerDialog(

            string partDisplayName,

            string? inferredBaseProfile,

            IReadOnlyList<TopologyPartCategorySummary> functionalComponents)

        {

            _selectedBaseProfile = NormalizeInitialBaseProfile(inferredBaseProfile);



            Text = "注册拓扑零件";

            Width = 680;

            Height = 580;

            FormBorderStyle = FormBorderStyle.Sizable;

            StartPosition = FormStartPosition.CenterScreen;

            MinimizeBox = false;

            MaximizeBox = true;



            Padding = new Padding(16, 12, 16, 12);



            _headerPanel = new Panel

            {

                Dock = DockStyle.Top,

                Height = 132,

            };



            _hintLabel = new Label

            {

                Text = $"为「{partDisplayName}」选择功能构件类型（支撑板/固定梁等）；基础型材与功能构件为不同层级。",

                Left = 0,

                Top = 0,

                Width = 620,

                Height = 36,

                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,

            };



            _baseProfileLabel = new Label

            {

                Text = "基础型材（方管 / 钣金件 / 机加件 / 其他 / 外购件）：",

                Left = 0,

                Top = 40,

                Width = 280,

                Height = 22,

            };



            _baseProfilePanel = new FlowLayoutPanel

            {

                Left = 0,

                Top = 64,

                Width = 620,

                Height = 36,

                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,

                WrapContents = false,

            };

            BuildBaseProfileButtons();



            var functionalTitle = new Label

            {

                Text = "功能构件（点击缩略图选择已有类型）：",

                Left = 0,

                Top = 106,

                Width = 360,

                Height = 22,

            };



            _headerPanel.Controls.Add(_hintLabel);

            _headerPanel.Controls.Add(_baseProfileLabel);

            _headerPanel.Controls.Add(_baseProfilePanel);

            _headerPanel.Controls.Add(functionalTitle);



            _footerPanel = new Panel

            {

                Dock = DockStyle.Bottom,

                Height = 72,

            };



            var newRow = new Panel

            {

                Dock = DockStyle.Top,

                Height = 36,

            };



            var newLabel = new Label

            {

                Text = "新建功能构件：",

                Left = 0,

                Top = 8,

                Width = 96,

                Height = 24,

            };



            _newFunctionalBox = new TextBox

            {

                Left = 100,

                Top = 4,

                Width = 300,

                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,

            };



            _createButton = new Button

            {

                Text = "新建并注册",

                Width = 108,

                Height = 28,

                Anchor = AnchorStyles.Top | AnchorStyles.Right,

            };

            _createButton.Click += (_, __) => ConfirmNewFunctional();



            newRow.Controls.Add(newLabel);

            newRow.Controls.Add(_newFunctionalBox);

            newRow.Controls.Add(_createButton);



            _cancelButton = new Button

            {

                Text = "取消",

                DialogResult = DialogResult.Cancel,

                Width = 88,

                Height = 28,

                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,

            };



            _footerPanel.Controls.Add(newRow);

            _footerPanel.Controls.Add(_cancelButton);

            _footerPanel.Resize += (_, __) => LayoutFooterControls();



            _grid = new FlowLayoutPanel

            {

                Dock = DockStyle.Fill,

                AutoScroll = true,

                WrapContents = true,

                Padding = new Padding(0, 4, 0, 0),

            };



            Controls.Add(_grid);

            Controls.Add(_footerPanel);

            Controls.Add(_headerPanel);



            CancelButton = _cancelButton;

            AcceptButton = _createButton;

            LayoutFooterControls();



            PopulateFunctionalCards(functionalComponents);

        }



        private void LayoutFooterControls()

        {

            int width = Math.Max(200, _footerPanel.ClientSize.Width);

            Control? newRow = _footerPanel.Controls.Count > 0 ? _footerPanel.Controls[0] : null;

            if (newRow != null)

            {

                _newFunctionalBox.Width = Math.Max(120, width - 220);

                _createButton.Left = width - _createButton.Width;

            }



            _cancelButton.Left = width - _cancelButton.Width;

            _cancelButton.Top = Math.Max(40, _footerPanel.ClientSize.Height - _cancelButton.Height);

        }



        private static string NormalizeInitialBaseProfile(string? inferred)

        {

            if (!string.IsNullOrWhiteSpace(inferred))

            {

                return TopologyPartTaxonomy.NormalizeBaseProfile(inferred);

            }



            return "钣金件";

        }



        private void BuildBaseProfileButtons()

        {

            _baseProfilePanel.Controls.Clear();

            foreach (string profile in TopologyPartTaxonomy.StandardBaseProfiles)

            {

                var btn = new Button

                {

                    Text = profile,

                    Width = 88,

                    Height = 28,

                    Margin = new Padding(0, 0, 8, 0),

                    Tag = profile,

                };

                UpdateBaseProfileButtonStyle(btn, profile);

                btn.Click += (_, __) =>

                {

                    _selectedBaseProfile = profile;

                    RefreshBaseProfileButtons();

                };

                _baseProfilePanel.Controls.Add(btn);

            }

        }



        private void RefreshBaseProfileButtons()

        {

            foreach (Control control in _baseProfilePanel.Controls)

            {

                if (control is Button btn && btn.Tag is string profile)

                {

                    UpdateBaseProfileButtonStyle(btn, profile);

                }

            }

        }



        private void UpdateBaseProfileButtonStyle(Button btn, string profile)

        {

            bool selected = string.Equals(_selectedBaseProfile, profile, StringComparison.OrdinalIgnoreCase);

            btn.FlatStyle = FlatStyle.Standard;

            btn.Font = selected

                ? new Font(btn.Font, FontStyle.Bold)

                : new Font(btn.Font, FontStyle.Regular);

        }



        private void PopulateFunctionalCards(IReadOnlyList<TopologyPartCategorySummary> categories)

        {

            _grid.Controls.Clear();

            if (categories == null || categories.Count == 0)

            {

                _grid.Controls.Add(new Label

                {

                    Text = "（尚无已注册的功能构件类型，请在下方输入新名称）",

                    AutoSize = true,

                    ForeColor = Color.Gray,

                    Padding = new Padding(4),

                });

                return;

            }



            foreach (TopologyPartCategorySummary item in categories)

            {

                _grid.Controls.Add(CreateFunctionalCard(item));

            }

        }



        private Control CreateFunctionalCard(TopologyPartCategorySummary item)

        {

            var panel = new Panel

            {

                Width = ThumbCellWidth,

                Height = ThumbCellHeight,

                Margin = new Padding(6),

                BorderStyle = BorderStyle.FixedSingle,

                Cursor = Cursors.Hand,

                Tag = item.CategoryName,

            };



            var picture = new PictureBox

            {

                Width = ThumbCellWidth - 2,

                Height = ThumbCellHeight - 48,

                Location = new Point(0, 0),

                SizeMode = PictureBoxSizeMode.Zoom,

                BackColor = Color.WhiteSmoke,

            };



            Image? thumbImage = TryLoadThumbnailImage(item.ThumbnailPng);

            if (thumbImage != null)

            {

                picture.Image = thumbImage;

            }

            else

            {

                picture.Paint += (_, e) =>

                {

                    using var font = new Font(Font.FontFamily, 8f);

                    TextRenderer.DrawText(

                        e.Graphics,

                        "无缩略图",

                        font,

                        picture.ClientRectangle,

                        Color.Gray,

                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

                };

            }



            string baseHint = string.IsNullOrWhiteSpace(item.BaseProfile) ? "" : $" · {item.BaseProfile}";

            var caption = new Label

            {

                Text = item.CategoryName,

                Location = new Point(2, ThumbCellHeight - 46),

                Width = ThumbCellWidth - 4,

                Height = 22,

                TextAlign = ContentAlignment.TopCenter,

            };

            var subCaption = new Label

            {

                Text = string.IsNullOrWhiteSpace(item.BaseProfile) ? "基础型材未标注" : item.BaseProfile,

                Location = new Point(2, ThumbCellHeight - 24),

                Width = ThumbCellWidth - 4,

                Height = 18,

                ForeColor = Color.Gray,

                Font = new Font(Font.FontFamily, 7.5f),

                TextAlign = ContentAlignment.TopCenter,

            };



            void selectFunctional()

            {

                if (!string.IsNullOrWhiteSpace(item.BaseProfile))

                {

                    _selectedBaseProfile = TopologyPartTaxonomy.NormalizeBaseProfile(item.BaseProfile);

                    RefreshBaseProfileButtons();

                }



                _selectedFunctional = item.CategoryName;

                DialogResult = DialogResult.OK;

                Close();

            }



            panel.Click += (_, __) => selectFunctional();

            picture.Click += (_, __) => selectFunctional();

            caption.Click += (_, __) => selectFunctional();

            subCaption.Click += (_, __) => selectFunctional();



            panel.Controls.Add(picture);

            panel.Controls.Add(caption);

            panel.Controls.Add(subCaption);

            return panel;

        }



        private static Image? TryLoadThumbnailImage(byte[]? pngBytes)

        {

            if (pngBytes == null || pngBytes.Length == 0)

            {

                return null;

            }



            try

            {

                using var ms = new MemoryStream(pngBytes);

                return Image.FromStream(ms);

            }

            catch

            {

                return null;

            }

        }



        private void ConfirmNewFunctional()

        {

            string name = _newFunctionalBox.Text?.Trim() ?? "";

            if (string.IsNullOrWhiteSpace(name))

            {

                MessageBox.Show(this, "请输入功能构件类型名称（如 支撑板、直滚筒固定梁-短）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

                _newFunctionalBox.Focus();

                return;

            }



            if (TopologyPartTaxonomy.IsBaseProfile(name))

            {

                MessageBox.Show(this, "「方管 / 钣金件 / 机加件 / 其他 / 外购件」属于基础型材，请在上方选择，不要作为功能构件名称。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

                return;

            }



            _selectedFunctional = name;

            DialogResult = DialogResult.OK;

            Close();

        }

    }

}


