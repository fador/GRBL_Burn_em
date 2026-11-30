/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Drawing;
using System.Windows.Forms;
using Emgu.CV;
using grbl_burn_em.Data;

using static grbl_burn_em.Data.CameraCalibrationEngine;

namespace grbl_burn_em.Forms;

public partial class CameraRegistrationForm : Form
{
    private PictureBox _picPreview = null!;
    private Label _lblStatus = null!;
    private Label _lblResults = null!;
    private NumericUpDown _nudBoardX = null!;
    private NumericUpDown _nudBoardY = null!;
    private NumericUpDown _nudBoardRot = null!;
    private Button _btnCompute = null!;
    private Button _btnSave = null!;

    private StationaryRegistration? _registration;

    private Mat? _rawFrame;
    private readonly object _rawFrameLock = new();

    public CameraRegistrationForm()
    {
        InitializeComponent();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateCalibrationStatus();
    }

    private void UpdateCalibrationStatus()
    {
        var store = CameraManager.Instance.CalibrationStore;
        if (store.BoardConfig == null)
            _lblStatus.Text = "Board not configured.";
        else if (!store.HasIntrinsics)
            _lblStatus.Text = "Lens not calibrated.";
        else if (store.HasRegistration)
            _lblStatus.Text = $"Registered (RMSE={store.Registration!.ReprojectionError:F2})";
        else
            _lblStatus.Text = "Ready: detect board and compute registration.";
    }

    private void InitializeComponent()
    {
        Text = "Camera Registration (Stationary)";
        Size = new Size(780, 600);
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterParent;

        var mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));

        _picPreview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.Black };
        mainLayout.Controls.Add(_picPreview, 0, 0);

        var sidePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(10), AutoScroll = true };
        sidePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        sidePanel.Controls.Add(new Label { Text = "Board World Position:", Font = new Font("Arial", 10, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 4) }, 0, 0);

        var boardCoords = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 0, 0, 6) };
        boardCoords.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        boardCoords.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        boardCoords.Controls.Add(new Label { Text = "X (mm):", AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        _nudBoardX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Dock = DockStyle.Fill };
        boardCoords.Controls.Add(_nudBoardX, 1, 0);

        boardCoords.Controls.Add(new Label { Text = "Y (mm):", AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
        _nudBoardY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Dock = DockStyle.Fill };
        boardCoords.Controls.Add(_nudBoardY, 1, 1);

        boardCoords.Controls.Add(new Label { Text = "Rotation (deg):", AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft }, 0, 2);
        _nudBoardRot = new NumericUpDown { Minimum = -360, Maximum = 360, DecimalPlaces = 1, Dock = DockStyle.Fill };
        boardCoords.Controls.Add(_nudBoardRot, 1, 2);
        sidePanel.Controls.Add(boardCoords, 0, 1);

        _lblStatus = new Label { Text = "Ready", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Height = 36 };
        sidePanel.Controls.Add(_lblStatus, 0, 2);

        _btnCompute = new Button { Text = "Compute Registration", Dock = DockStyle.Fill, Height = 40 };
        _btnCompute.Click += (s, e) => ComputeRegistration();
        sidePanel.Controls.Add(_btnCompute, 0, 3);

        _lblResults = new Label { Text = "", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter, AutoSize = false, MinimumSize = new Size(0, 80) };
        sidePanel.Controls.Add(_lblResults, 0, 4);

        _btnSave = new Button { Text = "Save", Dock = DockStyle.Fill, Height = 34, Enabled = false };
        _btnSave.Click += (s, e) => SaveRegistration();
        sidePanel.Controls.Add(_btnSave, 0, 5);

        var moveLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        moveLayout.Controls.Add(new Label { Text = "Go to:", AutoSize = true, Margin = new Padding(0, 5, 3, 0) });
        var goX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 55, Value = 0 };
        var goY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 55, Value = 0 };
        var btnGo = new Button { Text = "Go", Width = 40, Height = 23 };
        btnGo.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected) return;
            string cmd = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"$J=G90 X{(float)goX.Value:F1} Y{(float)goY.Value:F1} F2000");
            SerialInterface.Instance.Write(cmd + "\n");
        };
        moveLayout.Controls.Add(goX);
        moveLayout.Controls.Add(goY);
        moveLayout.Controls.Add(btnGo);
        sidePanel.Controls.Add(moveLayout, 0, 6);

        mainLayout.Controls.Add(sidePanel, 1, 0);
        Controls.Add(mainLayout);

        CameraManager.Instance.FrameReceived += OnFrameReceived;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CameraManager.Instance.FrameReceived -= OnFrameReceived;
            lock (_rawFrameLock)
            {
                _rawFrame?.Dispose();
                _rawFrame = null;
            }
        }
        base.Dispose(disposing);
    }

    private void OnFrameReceived(Bitmap frame)
    {
        if (!IsHandleCreated) { frame.Dispose(); return; }
        try
        {
            using var mat = BitmapToMat(frame);
            frame.Dispose();

            lock (_rawFrameLock)
            {
                var old = _rawFrame;
                _rawFrame = mat.Clone();
                old?.Dispose();
            }

            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null || !store.HasIntrinsics)
            {
                this.BeginInvoke(() => _lblStatus.Text = "Need board config + lens calibration first");
                return;
            }

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            var detection = engine.DetectBoard(mat);

            using var display = mat.Clone();
            engine.DrawDetectedBoard(display, detection);
            var displayBmp = MatToBitmap(display);

            this.BeginInvoke(new Action(() =>
            {
                if (_picPreview.IsDisposed) { displayBmp.Dispose(); return; }
                var old = _picPreview.Image;
                _picPreview.Image = displayBmp;
                old?.Dispose();

                _lblStatus.Text = detection.Detected
                    ? $"Board detected: {detection.CharucoIds?.Size ?? 0} corners"
                    : "Board not detected";
            }));
        }
        catch
        {
            frame.Dispose();
        }
    }

    private void ComputeRegistration()
    {
        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null || !store.HasIntrinsics)
            {
                MessageBox.Show(this, "Need ChArUco board config and lens calibration first.", "Missing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Mat? rawCopy = null;
            lock (_rawFrameLock)
            {
                if (_rawFrame != null) rawCopy = _rawFrame.Clone();
            }
            if (rawCopy == null)
            {
                MessageBox.Show(this, "No camera frame available yet. Wait for the preview.", "Error");
                return;
            }

            using var mat = rawCopy;

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            var result = engine.ComputeWorkAreaHomographyWithPose(
                mat, store.Intrinsics!,
                (float)_nudBoardX.Value, (float)_nudBoardY.Value, (float)_nudBoardRot.Value);

            if (result == null || result.Value.homography == null)
            {
                MessageBox.Show(this, "Registration failed. Ensure board is detected and lens is calibrated.", "Error");
                return;
            }

            _registration = new StationaryRegistration
            {
                Homography = result.Value.homography,
                Rvec = result.Value.rvec!,
                Tvec = result.Value.tvec!,
                ReprojectionError = result.Value.reprojError
            };

            _btnSave.Enabled = true;
            _lblResults.Text = $"Registration OK\nRMSE: {result.Value.reprojError:F4} px\n" +
                $"tvec: ({result.Value.tvec![0]:F1}, {result.Value.tvec![1]:F1}, {result.Value.tvec![2]:F1}) mm";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Registration error: {ex.Message}", "Error");
        }
    }

    private void SaveRegistration()
    {
        if (_registration == null) return;
        var store = CalibrationStore.Load();
        store.Registration = _registration;
        store.Save();
        MessageBox.Show(this, "Registration saved.", "Saved");
        DialogResult = DialogResult.OK;
        Close();
    }
}
