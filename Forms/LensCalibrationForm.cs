/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;
using Emgu.CV;
using grbl_burn_em.Data;

using static grbl_burn_em.Data.CameraCalibrationEngine;

namespace grbl_burn_em.Forms;

public partial class LensCalibrationForm : Form
{
    private PictureBox _picPreview = null!;
    private Label _lblBoardInfo = null!;
    private Label _lblStatus = null!;
    private Label _lblCount = null!;
    private Label _lblResults = null!;
    private Button _btnCapture = null!;
    private Button _btnAutoCapture = null!;
    private Button _btnCalibrate = null!;
    private Button _btnSave = null!;
    private Button _btnCancelScan = null!;
    private CheckBox _chkPreviewUndistorted = null!;

    private NumericUpDown _nudGridRows = null!;
    private NumericUpDown _nudGridCols = null!;
    private NumericUpDown _nudStepSize = null!;
    private NumericUpDown _nudFeedRate = null!;
    private ComboBox _cmbDirection = null!;

    private bool _captureCancelled;
    private CancellationTokenSource? _captureCts;

    private readonly List<Mat> _capturedFrames = new();
    private readonly List<PointF?> _capturedPositions = new();
    private Mat? _rawFrame;
    private readonly object _rawFrameLock = new();
    private long _lastFrameTick;
    private bool _calibrated;
    private CameraIntrinsics? _result;

    public LensCalibrationForm()
    {
        InitializeComponent();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateBoardInfoLabel();
        if (!CameraManager.Instance.IsRunning)
            _lblStatus.Text = "Camera not running. Start camera first.";
    }

    private void UpdateBoardInfoLabel()
    {
        var cfg = CameraManager.Instance.CalibrationStore.BoardConfig;
        if (cfg == null)
        {
            _lblBoardInfo.ForeColor = Color.DarkRed;
            _lblBoardInfo.Text = "Board: not configured (open ChArUco Board Setup)";
        }
        else
        {
            _lblBoardInfo.ForeColor = Color.DarkSlateGray;
            _lblBoardInfo.Text = $"Board: {cfg.DictionaryName} {cfg.SquaresX}×{cfg.SquaresY}, {cfg.SquareLengthMm:F1} mm sq ({cfg.SquaresX * cfg.SquareLengthMm:F0}×{cfg.SquaresY * cfg.SquareLengthMm:F0} mm)";
        }
    }

    private void InitializeComponent()
    {
        Text = "Lens Calibration (ChArUco)";
        Size = new Size(900, 780);
        MinimumSize = new Size(820, 620);
        StartPosition = FormStartPosition.CenterParent;

        var mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));

        _picPreview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.Black };
        mainLayout.Controls.Add(_picPreview, 0, 0);

        var sidePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 10, Padding = new Padding(10), AutoScroll = true };
        sidePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _lblBoardInfo = new Label { Text = "Board: checking...", Dock = DockStyle.Top, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 0, 0, 2) };
        sidePanel.Controls.Add(_lblBoardInfo, 0, 0);

        _lblCount = new Label { Text = "0 views captured (need 6+)", Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 26), TextAlign = ContentAlignment.MiddleCenter };
        sidePanel.Controls.Add(_lblCount, 0, 1);

        _lblStatus = new Label { Text = "Ready", Dock = DockStyle.Top, AutoSize = true, MinimumSize = new Size(0, 32), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 2, 0, 4) };
        sidePanel.SizeChanged += (s, e) =>
        {
            int w = Math.Max(200, sidePanel.ClientSize.Width - 28);
            _lblBoardInfo.MaximumSize = new Size(w, 0);
            _lblStatus.MaximumSize = new Size(w, 0);
        };
        sidePanel.Controls.Add(_lblStatus, 0, 2);

        var gridGroup = new GroupBox { Text = "Auto Capture Grid", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        var gridLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 5 };
        gridLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        gridLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int r = 0; r < 5; r++)
            gridLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        gridLayout.Controls.Add(new Label { Text = "Rows:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _nudGridRows = new NumericUpDown { Minimum = 2, Maximum = 10, Value = 5, Width = 70 };
        gridLayout.Controls.Add(_nudGridRows, 1, 0);

        gridLayout.Controls.Add(new Label { Text = "Cols:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        _nudGridCols = new NumericUpDown { Minimum = 2, Maximum = 10, Value = 5, Width = 70 };
        gridLayout.Controls.Add(_nudGridCols, 1, 1);

        gridLayout.Controls.Add(new Label { Text = "Step (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        _nudStepSize = new NumericUpDown { Minimum = 5, Maximum = 200, Value = 25, Width = 70 };
        gridLayout.Controls.Add(_nudStepSize, 1, 2);

        float defaultSpeed = Math.Clamp(AppConfiguration.Instance.ActiveProfile.DefaultTravelSpeed, 100f, 20000f);
        gridLayout.Controls.Add(new Label { Text = "Speed:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        _nudFeedRate = new NumericUpDown { Minimum = 100, Maximum = 20000, Increment = 500, Value = (decimal)defaultSpeed, Width = 80 };
        gridLayout.Controls.Add(_nudFeedRate, 1, 3);

        gridLayout.Controls.Add(new Label { Text = "Dir:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        _cmbDirection = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95 };
        _cmbDirection.Items.AddRange(new[] { "Row-major", "Snake" });
        _cmbDirection.SelectedIndex = 1;
        gridLayout.Controls.Add(_cmbDirection, 1, 4);
        gridGroup.Controls.Add(gridLayout);
        sidePanel.Controls.Add(gridGroup, 0, 3);

        _btnCapture = new Button { Text = "Capture Current View", Dock = DockStyle.Fill, Height = 35 };
        _btnCapture.Click += (s, e) => CaptureCurrentView();
        sidePanel.Controls.Add(_btnCapture, 0, 4);

        _btnAutoCapture = new Button { Text = "Auto Capture (scan grid)", Dock = DockStyle.Fill, Height = 35, BackColor = Color.LightGreen };
        _btnAutoCapture.Click += async (s, e) => await AutoCapture();
        sidePanel.Controls.Add(_btnAutoCapture, 0, 5);

        var pnlBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        _btnCalibrate = new Button { Text = "Calibrate", Width = 80, Height = 30, Enabled = false };
        _btnCalibrate.Click += (s, e) => RunCalibration();
        var btnSingleCal = new Button { Text = "Quick Calib", Width = 85, Height = 30, BackColor = Color.LightBlue };
        btnSingleCal.Click += (s, e) => RunSingleViewCalibration();
        _btnSave = new Button { Text = "Save", Width = 60, Height = 30, Enabled = false };
        _btnSave.Click += (s, e) => SaveCalibration();
        _btnCancelScan = new Button { Text = "Stop", Width = 60, Height = 30, Enabled = false };
        _btnCancelScan.Click += (s, e) => { _captureCancelled = true; _captureCts?.Cancel(); };
        var btnClear = new Button { Text = "Clear", Width = 60, Height = 30 };
        btnClear.Click += (s, e) =>
        {
            foreach (var f in _capturedFrames) f.Dispose();
            _capturedFrames.Clear();
            _capturedPositions.Clear();
            _result = null;
            _calibrated = false;
            _btnCalibrate.Enabled = false;
            _btnSave.Enabled = false;
            _lblCount.Text = "0 views captured (need 6+)";
            _lblResults.Text = "";
        };
        var btnClose = new Button { Text = "Close", Width = 60, Height = 30, DialogResult = DialogResult.Cancel };
        btnClose.Click += (s, e) => { _captureCancelled = true; _captureCts?.Cancel(); Close(); };
        _chkPreviewUndistorted = new CheckBox { Text = "Preview Undistorted", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        pnlBtns.Controls.Add(_btnCalibrate);
        pnlBtns.Controls.Add(btnSingleCal);
        pnlBtns.Controls.Add(_btnSave);
        pnlBtns.Controls.Add(_btnCancelScan);
        pnlBtns.Controls.Add(btnClear);
        pnlBtns.Controls.Add(btnClose);
        pnlBtns.Controls.Add(_chkPreviewUndistorted);
        sidePanel.Controls.Add(pnlBtns, 0, 6);
        CancelButton = btnClose;

        _lblResults = new Label { Text = "", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter };
        sidePanel.Controls.Add(_lblResults, 0, 7);

        sidePanel.Controls.Add(new Label { Text = "Tip: Place board in camera view (or click Center on Board), then run Auto Capture.", Font = new Font("Arial", 7.5f), ForeColor = Color.Gray, AutoSize = true }, 0, 8);

        var moveLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        moveLayout.Controls.Add(new Label { Text = "Go to:", AutoSize = true, Margin = new Padding(0, 5, 3, 0), TextAlign = ContentAlignment.MiddleLeft });
        var nudGoX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 55, Value = 0 };
        var nudGoY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 55, Value = 0 };
        var btnGo = new Button { Text = "Go", Width = 40, Height = 23 };
        btnGo.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected) return;
            string cmd = string.Create(CultureInfo.InvariantCulture,
                $"$J=G90 X{(float)nudGoX.Value:F1} Y{(float)nudGoY.Value:F1} F2000");
            SerialInterface.Instance.Write(cmd + "\n");
        };
        var btnCenter = new Button { Text = "Center on Board", Width = 110, Height = 23 };
        btnCenter.Click += (s, e) => CenterOnBoard();
        moveLayout.Controls.Add(nudGoX);
        moveLayout.Controls.Add(nudGoY);
        moveLayout.Controls.Add(btnGo);
        moveLayout.Controls.Add(btnCenter);
        sidePanel.Controls.Add(moveLayout, 0, 9);

        mainLayout.Controls.Add(sidePanel, 1, 0);
        Controls.Add(mainLayout);

        CameraManager.Instance.FrameReceived += OnFrameReceived;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CameraManager.Instance.FrameReceived -= OnFrameReceived;
            foreach (var frame in _capturedFrames) frame.Dispose();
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

            // Store raw frame for capture
            lock (_rawFrameLock)
            {
                var old = _rawFrame;
                _rawFrame = mat.Clone();
                old?.Dispose();
            }
            System.Threading.Interlocked.Exchange(ref _lastFrameTick, Environment.TickCount64);

            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null) return;

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            using var detection = engine.DetectBoard(mat, minCorners: 4);

            if (_picPreview.IsDisposed) return;

            bool isDetected = detection.Detected;
            int cornerCount = detection.CharucoIds?.Size ?? 0;
            int markerCount = detection.MarkerIds?.Size ?? 0;

            using var display = mat.Clone();
            engine.DrawDetectedBoard(display, detection);

            Bitmap displayBmp;
            var activeIntrinsics = _result ?? (store.HasIntrinsics ? store.Intrinsics : null);
            if (_chkPreviewUndistorted.Checked && activeIntrinsics != null && activeIntrinsics.IsValid)
            {
                var scaled = ScaleIntrinsics(activeIntrinsics, display.Width, display.Height);
                using var und = engine.UndistortImage(display, scaled);
                displayBmp = MatToBitmap(und);
            }
            else
            {
                displayBmp = MatToBitmap(display);
            }
            this.BeginInvoke(new Action(() =>
            {
                if (!_picPreview.IsDisposed)
                {
                    var old = _picPreview.Image;
                    _picPreview.Image = displayBmp;
                    old?.Dispose();

                    if (isDetected)
                        _lblStatus.Text = $"Board DETECTED: {cornerCount} corners, {markerCount} markers (need 4+)";
                    else if (markerCount >= 2)
                        _lblStatus.Text = $"{markerCount} markers found but only {cornerCount} ChArUco corners (need 4+). Check board config.";
                    else if (markerCount > 0)
                        _lblStatus.Text = $"{markerCount} markers found (need 2+) - move board into view";
                    else
                        _lblStatus.Text = "Board not detected";
                }
                else
                {
                    displayBmp.Dispose();
                }
            }));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Preview error: {ex.Message}");
            frame.Dispose();
        }
    }

    private void CaptureCurrentView()
    {
        Mat? rawCopy = null;
        lock (_rawFrameLock)
        {
            if (_rawFrame != null) rawCopy = _rawFrame.Clone();
        }
        if (rawCopy == null) return;

        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null) { rawCopy.Dispose(); return; }

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            using var detection = engine.DetectBoard(rawCopy, minCorners: 4);

            if (!detection.Detected)
            {
                rawCopy.Dispose();
                MessageBox.Show(this, "ChArUco board not detected.", "Warning");
                return;
            }

            _capturedFrames.Add(rawCopy);
            _capturedPositions.Add(SerialInterface.Instance.IsConnected ? SerialInterface.Instance.MachinePosition : null);
            _lblCount.Text = $"{_capturedFrames.Count} views (need 6+)";
            _btnCalibrate.Enabled = _capturedFrames.Count >= 6;
        }
        catch (Exception ex)
        {
            rawCopy?.Dispose();
            MessageBox.Show(this, $"Capture failed: {ex.Message}", "Error");
        }
    }

    private bool TryCaptureBoard(PointF? machinePos = null)
    {
        Mat? rawCopy = null;
        lock (_rawFrameLock)
        {
            if (_rawFrame != null)
                rawCopy = _rawFrame.Clone();
        }
        if (rawCopy == null) return false;

        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null) { rawCopy.Dispose(); return false; }

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            using var detection = engine.DetectBoard(rawCopy, minCorners: 4);

            if (detection.Detected)
            {
                _capturedFrames.Add(rawCopy);
                _capturedPositions.Add(machinePos);
                return true;
            }

            if (detection.MarkerIds is { Size: > 0 })
                System.Diagnostics.Debug.WriteLine(
                    $"TryCapture: {detection.MarkerIds.Size} markers, " +
                    $"{detection.CharucoIds?.Size ?? 0} corners, " +
                    $"Detected={detection.Detected}");
            rawCopy.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            rawCopy.Dispose();
            this.BeginInvoke(new Action(() =>
            {
                if (!IsDisposed)
                    _lblStatus.Text = $"Capture error: {ex.Message}";
            }));
            return false;
        }
    }

    private async Task AutoCapture()
    {
        var store = CameraManager.Instance.CalibrationStore;
        if (store.BoardConfig == null)
        {
            if (!IsDisposed) MessageBox.Show(this, "Please set up ChArUco board first.", "Warning");
            return;
        }

        if (!SerialInterface.Instance.IsConnected)
        {
            if (!IsDisposed) MessageBox.Show(this, "Machine not connected. Click 'Connect Emulator' in Camera Settings.", "Warning");
            return;
        }

        _captureCancelled = false;
        _captureCts = new CancellationTokenSource();
        var token = _captureCts.Token;
        _btnAutoCapture.Enabled = false;
        _btnCapture.Enabled = false;
        _btnCancelScan.Enabled = true;

        int rows = (int)_nudGridRows.Value;
        int cols = (int)_nudGridCols.Value;
        float step = (float)_nudStepSize.Value;
        float feedRate = (float)_nudFeedRate.Value;
        bool snake = _cmbDirection.SelectedIndex == 1;
        int total = rows * cols;

        var startPos = SerialInterface.Instance.MachinePosition;
        float startX = startPos.X;
        float startY = startPos.Y;

        try
        {
            for (int r = 0; r < rows; r++)
            {
                int colStart = (snake && r % 2 == 1) ? cols - 1 : 0;
                int colEnd = (snake && r % 2 == 1) ? -1 : cols;
                int colStep = (snake && r % 2 == 1) ? -1 : 1;

                for (int c = colStart; c != colEnd; c += colStep)
                {
                    if (_captureCancelled || token.IsCancellationRequested) break;

                    float dx = (c - (cols - 1) / 2f) * step;
                    float dy = (r - (rows - 1) / 2f) * step;
                    float targetX = startX + dx;
                    float targetY = startY + dy;

                    string cmd = string.Create(CultureInfo.InvariantCulture,
                        $"$J=G90 X{targetX:F1} Y{targetY:F1} F{feedRate:F0}");
                    SerialInterface.Instance.Write(cmd + "\n");

                    try { await WaitForPositionAndIdle(targetX, targetY, 15000, token); }
                    catch (OperationCanceledException) { break; }
                    SerialInterface.Instance.Write("?");
                    long arrivedTick = Environment.TickCount64;
                    await Task.Delay(150, token);
                    for (int waitMs = 0; waitMs < 500 && System.Threading.Interlocked.Read(ref _lastFrameTick) <= arrivedTick; waitMs += 25)
                    {
                        await Task.Delay(25, token);
                    }

                    var actualPos = SerialInterface.Instance.MachinePosition;
                    bool detected = TryCaptureBoard(actualPos);
                    int idx = r * cols + c + 1;
                    string mark = detected ? "✓" : "✗";
                    this.BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        _lblStatus.Text = $"Grid {idx}/{total} {mark} ({targetX:F0},{targetY:F0})";
                        _lblCount.Text = $"{_capturedFrames.Count} views (need 6+)";
                        _btnCalibrate.Enabled = _capturedFrames.Count >= 6;
                    }));
                }
                if (_captureCancelled || token.IsCancellationRequested) break;
            }

            string cmdReturn = string.Create(CultureInfo.InvariantCulture,
                $"$J=G90 X{startX:F1} Y{startY:F1} F{feedRate:F0}");
            SerialInterface.Instance.Write(cmdReturn + "\n");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, $"Auto capture error: {ex.Message}", "Error");
        }
        finally
        {
            _captureCts?.Dispose();
            _captureCts = null;
            if (!IsDisposed)
            {
                _btnAutoCapture.Enabled = true;
                _btnCapture.Enabled = true;
                _btnCancelScan.Enabled = false;
                _lblStatus.Text = _captureCancelled
                    ? $"Cancelled. {_capturedFrames.Count} views captured."
                    : $"Done. {_capturedFrames.Count} views captured.";
            }
        }
    }

    private static async Task WaitForPositionAndIdle(float targetX, float targetY, int timeoutMs, CancellationToken token)
    {
        int waited = 0;
        while (waited < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            if (!SerialInterface.Instance.IsConnected) return;
            SerialInterface.Instance.Write("?");
            var pos = SerialInterface.Instance.MachinePosition;
            float dx = pos.X - targetX;
            float dy = pos.Y - targetY;
            bool arrived = (dx * dx + dy * dy) <= 1.0f;
            if (arrived && SerialInterface.Instance.MachineState.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                return;
            await Task.Delay(50, token);
            waited += 50;
        }
    }

    /// <summary>
    /// Detects the ChArUco board in the current view and jogs the machine so the
    /// board is centered under the camera (useful before Auto Capture).
    /// </summary>
    private void CenterOnBoard()
    {
        Mat? rawCopy = null;
        lock (_rawFrameLock)
        {
            if (_rawFrame != null) rawCopy = _rawFrame.Clone();
        }
        if (rawCopy == null)
        {
            MessageBox.Show(this, "No camera frame available yet.", "Warning");
            return;
        }

        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null)
            {
                MessageBox.Show(this, "Please set up ChArUco board first.", "Warning");
                return;
            }

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            using var detection = engine.DetectBoard(rawCopy, minCorners: 4);
            if (!detection.Detected)
            {
                MessageBox.Show(this, "ChArUco board not detected in the current view.", "Warning");
                return;
            }

            var (dx, dy) = CameraCalibrationEngine.ComputeCenteringJog(
                detection, rawCopy.Width, rawCopy.Height, store.BoardConfig);

            if (Math.Abs(dx) < 0.5f && Math.Abs(dy) < 0.5f)
            {
                _lblStatus.Text = "Board already centered.";
                return;
            }

            if (!SerialInterface.Instance.IsConnected)
            {
                MessageBox.Show(this, "Machine not connected. Click 'Connect Emulator' in Camera Settings.", "Warning");
                return;
            }

            string cmd = string.Create(CultureInfo.InvariantCulture,
                $"$J=G91 X{dx:F1} Y{dy:F1} F2000");
            SerialInterface.Instance.Write(cmd + "\n");
            _lblStatus.Text = $"Centering: jog ({dx:F1}, {dy:F1}) mm";
        }
        finally
        {
            rawCopy.Dispose();
        }
    }

    private void RunSingleViewCalibration()    {
        if (_picPreview.Image == null) return;

        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null)
            {
                MessageBox.Show(this, "Please set up ChArUco board first.", "Warning");
                return;
            }

            var engine = new CameraCalibrationEngine(store.BoardConfig);

            Mat? rawCopy = null;
            lock (_rawFrameLock)
            {
                if (_rawFrame != null) rawCopy = _rawFrame.Clone();
            }
            if (rawCopy == null) return;

            using var mat = rawCopy;
            var result = engine.CalibrateSingleView(mat);

            if (result == null)
            {
                using var detection = engine.DetectBoard(mat);
                string detail = detection.Detected
                    ? $"Board detected ({detection.CharucoIds!.Size} corners, {detection.MarkerIds!.Size} markers) but calibration optimization diverged.\n\nSingle-view calibration is unstable with strong lens distortion.\nUse the scan grid (Auto Capture) instead."
                    : detection.MarkerIds is { Size: > 0 }
                        ? $"Only {detection.CharucoIds?.Size ?? 0} ChArUco corners from {detection.MarkerIds.Size} markers (need 6+).\nCheck board config (dictionary, square size, marker size) matches the physical board."
                        : "Board not detected. Position the ChArUco board in the camera view.";
                MessageBox.Show(this, detail, "Quick Calib Failed");
                return;
            }

            _result = result;
            _calibrated = true;
            _btnSave.Enabled = true;
            _chkPreviewUndistorted.Checked = true;

            _lblResults.Text = FormatCalibrationSummary("Single-view calibrated!", result, store.BoardConfig);
            _lblCount.Text = "1 view (single-image mode)";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Single-view error: {ex.Message}", "Error");
        }
    }

    private void RunCalibration()
    {
        try
        {
            var store = CameraManager.Instance.CalibrationStore;
            if (store.BoardConfig == null) return;

            var engine = new CameraCalibrationEngine(store.BoardConfig);
            var result = engine.CalibrateLens(_capturedFrames, _capturedPositions);

            if (result == null)
            {
                MessageBox.Show(this, "Calibration failed. Need 6+ valid views with detected board.", "Error");
                return;
            }

            _result = result;
            _calibrated = true;
            _btnSave.Enabled = true;
            _chkPreviewUndistorted.Checked = true;

            _lblResults.Text = FormatCalibrationSummary($"Calibrated! {result.UsedViewCount} views", result, store.BoardConfig);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Calibration error: {ex.Message}", "Error");
        }
    }

    private static string FormatCalibrationSummary(string header, CameraIntrinsics result, CharucoBoardConfig? boardConfig)
    {
        string fovLine = "";
        if (result.CalibratedHeightMm > 0 && result.CalibratedImageWidth > 0 && result.CalibratedImageHeight > 0)
        {
            var (fovW, fovH, _, _) = ComputeScanGeometry(
                result, (float)result.CalibratedHeightMm,
                result.CalibratedImageWidth, result.CalibratedImageHeight);
            fovLine = $"\nCalib Z={result.CalibratedHeightMm:F1} mm | FOV={fovW:F1}×{fovH:F1} mm";
        }
        string scaleNote = "";
        if (result.MeasuredSquareLengthMm > 0 && boardConfig != null &&
            Math.Abs(result.MeasuredSquareLengthMm - boardConfig.SquareLengthMm) / Math.Max(boardConfig.SquareLengthMm, 1f) > 0.03)
        {
            scaleNote = $"\nMotion measured {result.MeasuredSquareLengthMm:F1} mm sq (config {boardConfig.SquareLengthMm:F1} mm) — FOV uses machine scale!";
        }
        else if (result.UsedViewCount == 1 && boardConfig != null)
        {
            scaleNote = $"\n(Quick Calib assumes {boardConfig.SquareLengthMm:F1} mm sq; Auto Capture verifies scale via motion)";
        }
        return $"{header}\nRMSE: {result.ReprojectionError:F4} px\n" +
               $"fx={result.CameraMatrix[0]:F1} fy={result.CameraMatrix[4]:F1}\n" +
               $"cx={result.CameraMatrix[2]:F1} cy={result.CameraMatrix[5]:F1}\n" +
               $"k1={result.DistCoeffs[0]:F4} k2={result.DistCoeffs[1]:F4}{fovLine}{scaleNote}";
    }

    private void SaveCalibration()
    {
        if (_result == null) return;

        var store = CameraManager.Instance.CalibrationStore;
        if (_result.MeasuredSquareLengthMm > 0 && store.BoardConfig != null &&
            Math.Abs(_result.MeasuredSquareLengthMm - store.BoardConfig.SquareLengthMm) / Math.Max(store.BoardConfig.SquareLengthMm, 1f) > 0.03)
        {
            var res = MessageBox.Show(
                this,
                $"Machine motion measured board squares as {_result.MeasuredSquareLengthMm:F1} mm, but Board Setup is configured as {store.BoardConfig.SquareLengthMm:F1} mm.\n\n" +
                $"FOV is already calibrated accurately from machine motion. Update Board Setup to {_result.MeasuredSquareLengthMm:F1} mm squares so Auto ChArUco Offset also matches?",
                "Update Board Square Size?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (res == DialogResult.Yes)
            {
                double ratio = _result.MeasuredSquareLengthMm / store.BoardConfig.SquareLengthMm;
                store.BoardConfig.MarkerLengthMm = (float)Math.Round(store.BoardConfig.MarkerLengthMm * ratio, 1);
                store.BoardConfig.SquareLengthMm = (float)Math.Round(_result.MeasuredSquareLengthMm, 1);
                UpdateBoardInfoLabel();
            }
        }
        store.Intrinsics = _result;
        if (_result.CalibratedHeightMm > 0 && store.Offset != null &&
            (_result.IsCoplanarCalibration || store.Offset.OffsetZ <= 0))
        {
            store.Offset.OffsetZ = (float)_result.CalibratedHeightMm;
        }
        store.Save();
        MessageBox.Show(this, "Lens calibration saved.", "Saved");
        DialogResult = DialogResult.OK;
        Close();
    }

    public IReadOnlyList<Mat> CapturedFrames => _capturedFrames;
    public bool IsCalibrated => _calibrated;
}
