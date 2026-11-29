/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using grbl_burn_em.Data;
using grbl_burn_em.Data.Generators;
using grbl_burn_em.Data.Geometry;
using grbl_burn_em.Data.Commands;

namespace grbl_burn_em.Forms
{
    public class NestingForm : Form
    {
        private List<LaserObject> _inputObjects;
        private List<Polygon> _visualPolygons = new List<Polygon>();
        private List<NestingManager.NestingResult>? _finalResults = null;
        private PolygonBounds? _usedBounds = null;
        private double _currentUtilization = 0;

        private CancellationTokenSource? _cts;
        private bool _isRunning = false;

        // UI Controls
        private PictureBox _canvas = null!;
        private NumericUpDown _nudSheetW = null!, _nudSheetH = null!;
        private NumericUpDown _nudSpacing = null!, _nudMargin = null!, _nudTheta = null!, _nudMaxTime = null!;
        private CheckBox _chkHoles = null!;
        private Button _btnStart = null!, _btnStop = null!, _btnApply = null!, _btnCancel = null!;
        private ProgressBar _progressBar = null!;
        private Label _lblStatus = null!;

        public NestingForm(List<LaserObject> objects)
        {
            _inputObjects = objects;
            InitializeComponent();

            var cfg = NestingManager.Instance;
            _nudSheetW.Value = Math.Clamp((decimal)cfg.SheetSize.Width, _nudSheetW.Minimum, _nudSheetW.Maximum);
            _nudSheetH.Value = Math.Clamp((decimal)cfg.SheetSize.Height, _nudSheetH.Minimum, _nudSheetH.Maximum);
            _nudSpacing.Value = Math.Clamp((decimal)cfg.PartSpacing, _nudSpacing.Minimum, _nudSpacing.Maximum);
            _nudMargin.Value = Math.Clamp((decimal)cfg.SheetMargin, _nudMargin.Minimum, _nudMargin.Maximum);
            _nudTheta.Value = Math.Clamp((decimal)cfg.Theta, _nudTheta.Minimum, _nudTheta.Maximum);
            _nudMaxTime.Value = Math.Clamp((decimal)cfg.MaxTimeSeconds, _nudMaxTime.Minimum, _nudMaxTime.Maximum);
            _chkHoles.Checked = cfg.AllowNestingInHoles;

            this.FormClosing += NestingForm_FormClosing!;
        }

        private void InitializeComponent()
        {
            this.Text = "Nesting / Packing (NFP Optimizer)";
            this.Size = new Size(1050, 720);
            this.MinimumSize = new Size(640, 480);

            var mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            // Settings Panel
            var pnlSettings = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(10)
            };

            pnlSettings.Controls.Add(new Label { Text = "Sheet Width (mm)", AutoSize = true });
            _nudSheetW = new NumericUpDown { Minimum = 1, Maximum = 10000, DecimalPlaces = 1, Width = 220 };
            pnlSettings.Controls.Add(_nudSheetW);

            pnlSettings.Controls.Add(new Label { Text = "Sheet Height (mm)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            _nudSheetH = new NumericUpDown { Minimum = 1, Maximum = 10000, DecimalPlaces = 1, Width = 220 };
            pnlSettings.Controls.Add(_nudSheetH);

            pnlSettings.Controls.Add(new Label { Text = "Part Spacing / Kerf (mm)", AutoSize = true, Margin = new Padding(0, 10, 0, 0) });
            _nudSpacing = new NumericUpDown { Minimum = 0, Maximum = 50, DecimalPlaces = 2, Increment = 0.1m, Width = 220 };
            pnlSettings.Controls.Add(_nudSpacing);

            pnlSettings.Controls.Add(new Label { Text = "Sheet Margin (mm)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            _nudMargin = new NumericUpDown { Minimum = 0, Maximum = 100, DecimalPlaces = 2, Increment = 0.5m, Width = 220 };
            pnlSettings.Controls.Add(_nudMargin);

            pnlSettings.Controls.Add(new Label { Text = "Rotation Step (deg)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            _nudTheta = new NumericUpDown { Minimum = 1, Maximum = 360, DecimalPlaces = 0, Increment = 15, Width = 220 };
            pnlSettings.Controls.Add(_nudTheta);

            pnlSettings.Controls.Add(new Label { Text = "Max Optimize Time (s)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            _nudMaxTime = new NumericUpDown { Minimum = 1, Maximum = 120, DecimalPlaces = 1, Increment = 1, Width = 220 };
            pnlSettings.Controls.Add(_nudMaxTime);

            _chkHoles = new CheckBox
            {
                Text = "Nest inside holes (groups)",
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 0)
            };
            pnlSettings.Controls.Add(_chkHoles);

            _btnStart = new Button { Text = "Start Packing", Height = 40, Width = 220, Margin = new Padding(0, 16, 0, 0), BackColor = Color.LightGreen };
            _btnStart.Click += (s, e) => StartNesting();
            pnlSettings.Controls.Add(_btnStart);

            _btnStop = new Button { Text = "Stop", Height = 36, Width = 220, Enabled = false, BackColor = Color.LightSalmon };
            _btnStop.Click += (s, e) => StopNesting();
            pnlSettings.Controls.Add(_btnStop);

            _btnApply = new Button { Text = "Apply Results", Height = 40, Width = 220, Margin = new Padding(0, 14, 0, 0), Enabled = false };
            _btnApply.Click += (s, e) => ApplyResults();
            pnlSettings.Controls.Add(_btnApply);

            _btnCancel = new Button { Text = "Close", Height = 30, Width = 220 };
            _btnCancel.Click += (s, e) => this.Close();
            pnlSettings.Controls.Add(_btnCancel);

            _progressBar = new ProgressBar { Width = 220, Height = 20, Margin = new Padding(0, 12, 0, 4), Style = ProgressBarStyle.Continuous };
            pnlSettings.Controls.Add(_progressBar);

            _lblStatus = new Label
            {
                Text = "Ready",
                AutoSize = true,
                MaximumSize = new Size(225, 0),
                Font = new Font(this.Font, FontStyle.Italic)
            };
            pnlSettings.Controls.Add(_lblStatus);

            mainLayout.Controls.Add(pnlSettings, 0, 0);

            // Canvas
            _canvas = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.WhiteSmoke, BorderStyle = BorderStyle.Fixed3D };
            _canvas.Paint += Canvas_Paint!;
            _canvas.Resize += (s, e) => _canvas.Invalidate();
            mainLayout.Controls.Add(_canvas, 1, 0);

            this.Controls.Add(mainLayout);
        }

        private async void StartNesting()
        {
            if (_isRunning) return;
            _isRunning = true;
            _btnStart.Enabled = false;
            _btnStop.Enabled = true;
            _btnApply.Enabled = false;
            lock (_visualPolygons) { _visualPolygons.Clear(); }
            _usedBounds = null;
            _currentUtilization = 0;
            _progressBar.Value = 0;

            var config = NestingManager.Instance;
            config.SheetSize = new SizeF((float)_nudSheetW.Value, (float)_nudSheetH.Value);
            config.PartSpacing = (double)_nudSpacing.Value;
            config.SheetMargin = (double)_nudMargin.Value;
            config.Theta = (double)_nudTheta.Value;
            config.MaxTimeSeconds = (double)_nudMaxTime.Value;
            config.AllowNestingInHoles = _chkHoles.Checked;

            _cts = new CancellationTokenSource();

            config.OnPartPlaced += OnPartUpdate;
            config.OnLayoutImproved += OnLayoutUpdate;
            config.ProgressChanged += OnProgress;
            config.StatusChanged += OnStatusUpdate;

            try
            {
                _lblStatus.Text = "Preparing shapes...";
                _finalResults = await config.RunNesting(_inputObjects, _cts.Token);

                bool wasCancelled = _cts != null && _cts.IsCancellationRequested;
                int placedCount = 0;
                if (_finalResults != null)
                {
                    foreach (var r in _finalResults)
                    {
                        if (r.IsPlaced) placedCount++;
                    }
                }

                if (_finalResults != null && !wasCancelled)
                {
                    _usedBounds = config.LastUsedBounds;
                    _currentUtilization = config.Utilization;

                    string usedStr = _usedBounds != null
                        ? $"Used: {_usedBounds.Width:F1}x{_usedBounds.Height:F1} mm | Util: {_currentUtilization:F1}%"
                        : "Nothing placed inside sheet";
                    _lblStatus.Text = $"Done! Placed {placedCount}/{_inputObjects.Count}\n{usedStr}";
                    _btnApply.Enabled = true;
                    _canvas.Invalidate();
                }
                else if (wasCancelled && placedCount > 0 && _finalResults != null)
                {
                    _usedBounds = config.LastUsedBounds;
                    _currentUtilization = config.Utilization;
                    string usedStr = _usedBounds != null
                        ? $"Used: {_usedBounds.Width:F1}x{_usedBounds.Height:F1} mm | Util: {_currentUtilization:F1}%"
                        : "";
                    _lblStatus.Text = $"Stopped early — best layout kept\nPlaced {placedCount}/{_inputObjects.Count} | {usedStr}";
                    _btnApply.Enabled = true;
                    _canvas.Invalidate();
                }
                else
                {
                    _lblStatus.Text = "Stopped / Cancelled.";
                }
            }
            catch (OperationCanceledException)
            {
                _lblStatus.Text = "Stopped / Cancelled.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}");
                _lblStatus.Text = "Error";
            }
            finally
            {
                config.OnPartPlaced -= OnPartUpdate;
                config.OnLayoutImproved -= OnLayoutUpdate;
                config.ProgressChanged -= OnProgress;
                config.StatusChanged -= OnStatusUpdate;
                _isRunning = false;
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
                _cts?.Dispose();
                _cts = null;
            }
        }

        private void StopNesting()
        {
            _cts?.Cancel();
        }

        private void ApplyResults()
        {
            if (_finalResults == null) return;

            var cmd = BuildApplyCommand(_finalResults);
            CommandManager.Instance.Execute(cmd);

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        /// <summary>
        /// Builds an undoable command applying exact rigid nesting transforms (Pivot, Rotation, Translation)
        /// across LaserPath, LaserBezier, LaserGroup, and primitive LaserObjects.
        /// </summary>
        public static NestingApplyCommand BuildApplyCommand(IReadOnlyList<NestingManager.NestingResult> results)
        {
            var cmd = new NestingApplyCommand();
            foreach (var res in results)
            {
                var pivot = new PointF((float)res.Pivot.X, (float)res.Pivot.Y);
                var translation = new PointF((float)res.Translation.X, (float)res.Translation.Y);
                float angle = (float)res.Rotation;
                ApplyTransformRecursive(res.OriginalObject, pivot, angle, translation, cmd);
            }
            return cmd;
        }

        private static void ApplyTransformRecursive(LaserObject obj, PointF pivot, float angle, PointF translation, NestingApplyCommand cmd)
        {
            if (obj is LaserGroup group)
            {
                foreach (var child in group.Children)
                {
                    ApplyTransformRecursive(child, pivot, angle, translation, cmd);
                }
                return;
            }

            if (obj is LaserPath path)
            {
                var transformed = TransformPointList(path.Points, path, pivot, angle, translation);
                cmd.AddChange(path, path.Position, 0f, transformed);
                return;
            }

            if (obj is LaserBezier bez)
            {
                var transformed = TransformPointList(bez.Points, bez, pivot, angle, translation);
                cmd.AddChange(bez, bez.Position, 0f, transformed);
                return;
            }

            // Primitives (LaserRectangle, LaserCircle, LaserImage, LaserText):
            // Rotate the object's center around pivot by angle, then apply world translation.
            float cx = obj.Position.X + obj.Size.Width / 2f;
            float cy = obj.Position.Y + obj.Size.Height / 2f;

            float dx = cx - pivot.X;
            float dy = cy - pivot.Y;

            double rad = angle * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            float newCX = pivot.X + (float)(dx * cos - dy * sin) + translation.X;
            float newCY = pivot.Y + (float)(dx * sin + dy * cos) + translation.Y;

            var newPos = new PointF(newCX - obj.Size.Width / 2f, newCY - obj.Size.Height / 2f);
            float newRot = NormalizeAngle(obj.Rotation + angle);

            cmd.AddChange(obj, newPos, newRot);
        }

        private static List<PointF> TransformPointList(
            List<PointF> rawPoints,
            LaserObject owner,
            PointF pivot,
            float angle,
            PointF translation)
        {
            var currentPoints = new List<PointF>(rawPoints);
            if (currentPoints.Count == 0) return currentPoints;

            // Bake internal rotation first
            if (Math.Abs(owner.Rotation) > 1e-6f)
            {
                float cx = owner.Position.X + owner.Size.Width / 2f;
                float cy = owner.Position.Y + owner.Size.Height / 2f;
                using var mat = new Matrix();
                mat.RotateAt(owner.Rotation, new PointF(cx, cy));
                var ptsArr = currentPoints.ToArray();
                mat.TransformPoints(ptsArr);
                currentPoints = new List<PointF>(ptsArr);
            }

            double rad = angle * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);

            var result = new List<PointF>(currentPoints.Count);
            foreach (var p in currentPoints)
            {
                double px = p.X - pivot.X;
                double py = p.Y - pivot.Y;
                float fx = (float)(pivot.X + (px * cos - py * sin) + translation.X);
                float fy = (float)(pivot.Y + (px * sin + py * cos) + translation.Y);
                result.Add(new PointF(fx, fy));
            }
            return result;
        }

        private static float NormalizeAngle(float deg)
        {
            float r = deg % 360f;
            return r < 0 ? r + 360f : r;
        }

        private void OnPartUpdate(Polygon p)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    if (this.IsDisposed) return;
                    lock (_visualPolygons)
                    {
                        _visualPolygons.Add(p);
                    }
                    _canvas.Invalidate();
                }));
            }
            catch (ObjectDisposedException) { }
        }

        private void OnLayoutUpdate(List<Polygon> polys, double utilization)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    if (this.IsDisposed) return;
                    lock (_visualPolygons)
                    {
                        _visualPolygons = new List<Polygon>(polys);
                    }
                    _currentUtilization = utilization;
                    _usedBounds = NestingManager.Instance.LastUsedBounds;
                    _canvas.Invalidate();
                }));
            }
            catch (ObjectDisposedException) { }
        }

        private void OnProgress(int a, int b)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    if (this.IsDisposed) return;
                    if (b > 0) _progressBar.Value = Math.Clamp((int)((a / (float)b) * 100), 0, 100);
                }));
            }
            catch (ObjectDisposedException) { }
        }

        private void OnStatusUpdate(string status)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    if (this.IsDisposed) return;
                    _lblStatus.Text = status;
                }));
            }
            catch (ObjectDisposedException) { }
        }

        private void Canvas_Paint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float sw = Math.Max(1f, (float)_nudSheetW.Value);
            float sh = Math.Max(1f, (float)_nudSheetH.Value);

            float scaleW = _canvas.Width / sw;
            float scaleH = _canvas.Height / sh;
            float scale = Math.Max(0.01f, Math.Min(scaleW, scaleH) * 0.9f);

            float marginX = (_canvas.Width - sw * scale) / 2f;
            float marginY = (_canvas.Height - sh * scale) / 2f;

            g.TranslateTransform(marginX, marginY + sh * scale);
            g.ScaleTransform(scale, -scale);

            // Draw Sheet
            using (var brush = new SolidBrush(Color.White))
                g.FillRectangle(brush, 0, 0, sw, sh);
            using (var pen = new Pen(Color.Black, 2 / scale))
                g.DrawRectangle(pen, 0, 0, sw, sh);

            // Draw Margin guide if > 0
            float sheetMargin = (float)_nudMargin.Value;
            if (sheetMargin > 0 && sw > sheetMargin * 2 && sh > sheetMargin * 2)
            {
                using var marginPen = new Pen(Color.LightGray, 1 / scale) { DashStyle = DashStyle.Dot };
                g.DrawRectangle(marginPen, sheetMargin, sheetMargin, sw - sheetMargin * 2, sh - sheetMargin * 2);
            }

            // Draw Polygons
            Polygon[] toDraw;
            lock (_visualPolygons) { toDraw = _visualPolygons.ToArray(); }

            foreach (var poly in toDraw)
            {
                DrawPolygonRecursive(g, poly, scale);
            }

            // Draw Used Bounding Box indicator
            var ub = _usedBounds;
            if (ub != null && ub.Width > 0 && ub.Height > 0)
            {
                using var ubPen = new Pen(Color.OrangeRed, 1.5f / scale) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(ubPen, (float)ub.MinX, (float)ub.MinY, (float)ub.Width, (float)ub.Height);
            }
        }

        private void DrawPolygonRecursive(Graphics g, Polygon poly, float scale)
        {
            if (poly.Points.Count >= 2)
            {
                var pts = new PointF[poly.Points.Count];
                for (int i = 0; i < poly.Points.Count; i++)
                    pts[i] = new PointF((float)poly.Points[i].X, (float)poly.Points[i].Y);

                Color c = Color.CornflowerBlue;
                using (var brush = new SolidBrush(Color.FromArgb(100, c)))
                    g.FillPolygon(brush, pts);
                using (var pen = new Pen(Color.DarkBlue, 1 / scale))
                    g.DrawPolygon(pen, pts);
            }

            foreach (var hole in poly.Holes)
            {
                if (hole.Points.Count >= 2)
                {
                    var pts = new PointF[hole.Points.Count];
                    for (int i = 0; i < hole.Points.Count; i++)
                        pts[i] = new PointF((float)hole.Points[i].X, (float)hole.Points[i].Y);
                    using (var brush = new SolidBrush(Color.FromArgb(180, Color.White)))
                        g.FillPolygon(brush, pts);
                    using (var pen = new Pen(Color.Gray, 1 / scale))
                        g.DrawPolygon(pen, pts);
                }
            }

            if (poly.Children.Count > 0)
            {
                foreach (var child in poly.Children)
                {
                    DrawPolygonRecursive(g, child, scale);
                }
            }
        }

        private void NestingForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            StopNesting();
            _inputObjects.Clear();
        }
    }
}
