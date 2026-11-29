/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace grbl_burn_em.Forms
{
    public class AboutForm : Form
    {
        public string AppTitle { get; }
        public string VersionText { get; }
        public string RuntimeText { get; }

        public AboutForm()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            AppTitle = "GRBL Burn'Em Laser Control Software";
            VersionText = version != null ? $"Version {version.Major}.{version.Minor}" : "Version 0.1";
            RuntimeText = $".NET {Environment.Version}";

            InitializeComponent();
        }

        private void InitializeComponent()
        {
            this.Text = "About GRBL Burn'Em";
            this.Size = new Size(460, 320);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.Padding = new Padding(16);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 5
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var picIcon = new PictureBox
            {
                Size = new Size(64, 64),
                SizeMode = PictureBoxSizeMode.Zoom,
                Margin = new Padding(4, 4, 12, 4)
            };

            try
            {
                var assembly = Assembly.GetExecutingAssembly();
                using var stream = assembly.GetManifestResourceStream("grbl_burn_em.icon.png");
                if (stream != null)
                {
                    using var raw = new Bitmap(stream);
                    picIcon.Image = new Bitmap(raw);
                }
            }
            catch { }

            layout.Controls.Add(picIcon, 0, 0);
            layout.SetRowSpan(picIcon, 3);

            var lblTitle = new Label
            {
                Text = AppTitle,
                Font = new Font(this.Font.FontFamily, 12f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 2)
            };
            layout.Controls.Add(lblTitle, 1, 0);

            var lblVersion = new Label
            {
                Text = $"{VersionText}  ({RuntimeText})",
                ForeColor = SystemColors.GrayText,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 6)
            };
            layout.Controls.Add(lblVersion, 1, 1);

            var lblCopyright = new Label
            {
                Text = "Copyright \u00A9 2025 Marko Viitanen (Fador) and contributors\nLicensed under the MIT License.",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            layout.Controls.Add(lblCopyright, 1, 2);

            var lblSummary = new Label
            {
                Text = "CAM, vector/raster G-code generation, NFP sheet nesting, SVG/PDF import, and head-mounted camera calibration for GRBL and Marlin laser cutters & plotters.",
                Dock = DockStyle.Fill,
                Margin = new Padding(4, 10, 4, 6)
            };
            layout.Controls.Add(lblSummary, 0, 3);
            layout.SetColumnSpan(lblSummary, 2);

            var btnPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Margin = new Padding(0)
            };
            var btnOk = new Button
            {
                Text = "OK",
                DialogResult = DialogResult.OK,
                Width = 90,
                Height = 30
            };
            btnPanel.Controls.Add(btnOk);

            layout.Controls.Add(btnPanel, 0, 4);
            layout.SetColumnSpan(btnPanel, 2);

            this.Controls.Add(layout);
            this.AcceptButton = btnOk;
            this.CancelButton = btnOk;
            this.Disposed += (s, e) => picIcon.Image?.Dispose();
        }
    }
}
