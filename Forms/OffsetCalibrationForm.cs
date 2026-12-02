/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Emgu.CV;
using grbl_burn_em.Data;

namespace grbl_burn_em.Forms;

public partial class OffsetCalibrationForm : Form
{
    private PictureBox _picPreview = null!;
    private Label _lblBoardDetect = null!;
    private Label _lblInfo = null!;
    private Label _lblFov = null!;

    private NumericUpDown _nudOffsetX = null!;
    private NumericUpDown _nudOffsetY = null!;
    private NumericUpDown _nudOffsetZ = null!;
    private Button _btnUseCalibZ = null!;

    private NumericUpDown _nudPulsePower = null!;
    private NumericUpDown _nudPulseSec = null!;
    private Button _btnPulse = null!;
    private Button _btnJogXMinus = null!, _btnJogXPlus = null!;
    private Button _btnJogYMinus = null!, _btnJogYPlus = null!;
    private NumericUpDown _nudJogStep = null!;
    private Button _btnLockOffset = null!;
    private Button _btnCancelManual = null!;

    private NumericUpDown _nudBoardX = null!;
    private NumericUpDown _nudBoardY = null!;
    private NumericUpDown _nudBoardRot = null!;
    private Button _btnChArUco = null!;
    private Button _btnSave = null!;

    private float _offsetX, _offsetY, _offsetZ;
    private PointF _manualStartPos;
    private bool _manualMeasuring;
    private bool _isUpdatingFields;

    private Mat? _rawFrame;
    private readonly object _rawFrameLock = new();
    private long _lastPreviewMs;
    private long _lastDetectMs;
    private CancellationTokenSource? _jogPollCts;

    public OffsetCalibrationForm()
    {
        InitializeComponent();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public float OffsetXValue
    {
        get => _offsetX;
        set => SetOffsetValues(value, _offsetY, _offsetZ, enableSave: true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public float OffsetYValue
    {
        get => _offsetY;
        set => SetOffsetValues(_offsetX, value, _offsetZ, enableSave: true);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public float OffsetZValue
    {
        get => _offsetZ;
        set => SetOffsetValues(_offsetX, _offsetY, value, enableSave: true);
    }

    public bool IsManualMeasuring => _manualMeasuring;
    public bool CanSave => _btnSave.Enabled;
    public string FovText => _lblFov.Text;

    public static PointF ComputeManualOffset(PointF burnPos, PointF currentPos)
        => new(burnPos.X - currentPos.X, burnPos.Y - currentPos.Y);

    /// <summary>
    /// Draws a high-contrast optical center reticle onto the preview bitmap so manual
    /// burn-mark alignment works identically with physical webcams and the emulator.
    /// </summary>
    public static void DrawPreviewCrosshair(Bitmap bmp, float cx, float cy)
    {
        if (bmp == null) return;
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float arm = Math.Max(16f, Math.Min(bmp.Width, bmp.Height) * 0.04f);
        float rad = Math.Max(6f, arm * 0.35f);

        using var shadowPen = new Pen(Color.FromArgb(180, Color.Black), 3f);
        using var reticlePen = new Pen(Color.FromArgb(230, Color.Cyan), 1.5f);

        foreach (var pen in new[] { shadowPen, reticlePen })
        {
            g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
            g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
            g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2f, rad * 2f);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateCalibrationStatus();
    }

    private void SetOffsetValues(float ox, float oy, float oz, bool enableSave)
    {
        _isUpdatingFields = true;
        try
        {
            _offsetX = ox;
            _offsetY = oy;
            _offsetZ = oz;
            _nudOffsetX.Value = ClampNud(_nudOffsetX, ox);
            _nudOffsetY.Value = ClampNud(_nudOffsetY, oy);
            _nudOffsetZ.Value = ClampNud(_nudOffsetZ, oz);
        }
        finally
        {
            _isUpdatingFields = false;
        }
        UpdateFovLabel();
        _btnSave.Enabled = enableSave && (_offsetX != 0 || _offsetY != 0 || _offsetZ != 0);
    }

    private void UpdateCalibrationStatus()
    {
        var store = CameraManager.Instance.CalibrationStore;
        var parts = new System.Text.StringBuilder();

        if (store.BoardConfig == null)
            parts.Append("Board not configured. ");
        else
            parts.Append($"Board: {store.BoardConfig.DictionaryName} {store.BoardConfig.SquaresX}x{store.BoardConfig.SquaresY}. ");

        if (!store.HasIntrinsics)
            parts.Append("Lens not calibrated. ");
        else
            parts.Append($"Lens OK (RMSE={store.Intrinsics!.ReprojectionError:F2} px). ");

        double calibZ = store.Intrinsics?.CalibratedHeightMm ?? 0;
        _btnUseCalibZ.Enabled = calibZ > 0;

        if (store.HasOffset)
        {
            parts.Append($"Saved offset: ({store.Offset!.OffsetX:F1}, {store.Offset.OffsetY:F1}, {store.Offset.OffsetZ:F1}) mm.");
            if (!_manualMeasuring && _offsetX == 0 && _offsetY == 0 && _offsetZ == 0)
            {
                float initialZ = store.Offset.OffsetZ > 0
                    ? store.Offset.OffsetZ
                    : (float)calibZ;
                SetOffsetValues(store.Offset.OffsetX, store.Offset.OffsetY, initialZ,
                    enableSave: store.Offset.OffsetX != 0 || store.Offset.OffsetY != 0 || initialZ != 0);
            }
        }
        else if (!_manualMeasuring && _offsetZ == 0 && calibZ > 0)
        {
            SetOffsetValues(_offsetX, _offsetY, (float)calibZ, enableSave: false);
        }

        _lblInfo.Text = parts.ToString().Trim();
        UpdateFovLabel();
    }

    private void UpdateFovLabel()
    {
        var store = CameraManager.Instance.CalibrationStore;
        if (!store.HasIntrinsics)
        {
            _lblFov.ForeColor = Color.DarkRed;
            _lblFov.Text = "FOV: calibrate lens to compute";
            return;
        }
        if (_offsetZ <= 0)
        {
            _lblFov.ForeColor = Color.DarkRed;
            _lblFov.Text = "FOV: Height Z is 0 — scan will use fallback FOV!";
            return;
        }

        var intr = store.Intrinsics!;
        int fw = CameraManager.Instance.LastFrameWidth > 0 ? CameraManager.Instance.LastFrameWidth : intr.CalibratedImageWidth;
        int fh = CameraManager.Instance.LastFrameHeight > 0 ? CameraManager.Instance.LastFrameHeight : intr.CalibratedImageHeight;
        if (fw <= 0 || fh <= 0)
        {
            _lblFov.ForeColor = Color.DarkBlue;
            _lblFov.Text = "FOV: waiting for frame size";
            return;
        }

        var (fovW, fovH, _, _) = CameraCalibrationEngine.ComputeScanGeometry(intr, _offsetZ, fw, fh);
        double calibZ = intr.CalibratedHeightMm;
        if (intr.IsCoplanarCalibration && calibZ > 0 && Math.Abs(_offsetZ - calibZ) > 0.5)
        {
            _lblFov.ForeColor = Color.DarkOrange;
            _lblFov.Text = $"FOV at Z={_offsetZ:F1} mm: {fovW:F1} × {fovH:F1} mm (differs from Calib Z={calibZ:F1} mm — click 'Use Calib Z')";
        }
        else
        {
            _lblFov.ForeColor = Color.DarkBlue;
            _lblFov.Text = $"FOV at Z={_offsetZ:F1} mm: {fovW:F1} × {fovH:F1} mm";
        }
    }

    private void InitializeComponent()
    {
        Text = "Head-Mounted Camera Offset Calibration";
        Size = new Size(920, 760);
        MinimumSize = new Size(840, 660);
        StartPosition = FormStartPosition.CenterParent;

        var mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var previewPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(4) };
        previewPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        previewPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        previewPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _picPreview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.Black };
        previewPanel.Controls.Add(_picPreview, 0, 0);

        _lblBoardDetect = new Label { Text = "Waiting for camera feed...", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(2, 4, 2, 2) };
        previewPanel.Controls.Add(_lblBoardDetect, 0, 1);
        mainLayout.Controls.Add(previewPanel, 0, 0);

        var sidePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8), AutoScroll = true };
        sidePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int r = 0; r < 6; r++)
            sidePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _lblInfo = new Label { Text = "Checking calibration status...", Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        sidePanel.SizeChanged += (s, e) =>
        {
            int w = Math.Max(200, sidePanel.ClientSize.Width - 24);
            _lblInfo.MaximumSize = new Size(w, 0);
            _lblFov.MaximumSize = new Size(w - 16, 0);
        };
        sidePanel.Controls.Add(_lblInfo, 0, 0);

        // 1. Head-to-Camera Offset (Direct Input + Readout)
        var offsetGroup = new GroupBox { Text = "Head-to-Camera Offset (mm)", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        var offsetLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 5 };
        offsetLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        offsetLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        offsetLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int r = 0; r < 5; r++)
            offsetLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        offsetLayout.Controls.Add(new Label { Text = "Offset X (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _nudOffsetX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Increment = 0.5m, Dock = DockStyle.Fill };
        _nudOffsetX.ValueChanged += OnOffsetFieldChanged;
        offsetLayout.Controls.Add(_nudOffsetX, 1, 0);
        offsetLayout.SetColumnSpan(_nudOffsetX, 2);

        offsetLayout.Controls.Add(new Label { Text = "Offset Y (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        _nudOffsetY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Increment = 0.5m, Dock = DockStyle.Fill };
        _nudOffsetY.ValueChanged += OnOffsetFieldChanged;
        offsetLayout.Controls.Add(_nudOffsetY, 1, 1);
        offsetLayout.SetColumnSpan(_nudOffsetY, 2);

        offsetLayout.Controls.Add(new Label { Text = "Height Z (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        _nudOffsetZ = new NumericUpDown { Minimum = 0, Maximum = 1000, DecimalPlaces = 1, Increment = 1m, Dock = DockStyle.Fill };
        _nudOffsetZ.ValueChanged += OnOffsetFieldChanged;
        offsetLayout.Controls.Add(_nudOffsetZ, 1, 2);
        _btnUseCalibZ = new Button { Text = "Use Calib Z", AutoSize = true, Enabled = false, Margin = new Padding(4, 0, 0, 0) };
        _btnUseCalibZ.Click += (s, e) =>
        {
            double cz = CameraManager.Instance.CalibrationStore.Intrinsics?.CalibratedHeightMm ?? 0;
            if (cz > 0)
            {
                SetOffsetValues(_offsetX, _offsetY, (float)cz, enableSave: true);
            }
        };
        offsetLayout.Controls.Add(_btnUseCalibZ, 2, 2);

        _lblFov = new Label { Text = "FOV: --", AutoSize = true, ForeColor = Color.DarkBlue, Margin = new Padding(0, 4, 0, 2) };
        offsetLayout.SetColumnSpan(_lblFov, 3);
        offsetLayout.Controls.Add(_lblFov, 0, 3);

        var lblSignHint = new Label { Text = "Camera pos = Head + Offset (+X right, +Y back/up, +Z height).", Font = new Font("Arial", 7.5f), ForeColor = Color.DimGray, AutoSize = true };
        offsetLayout.SetColumnSpan(lblSignHint, 3);
        offsetLayout.Controls.Add(lblSignHint, 0, 4);

        offsetGroup.Controls.Add(offsetLayout);
        sidePanel.Controls.Add(offsetGroup, 0, 1);

        // 2. Method 1: Manual Burn Mark
        var manualGroup = new GroupBox { Text = "Method 1: Manual Burn Mark", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        var manualLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 6 };
        manualLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int r = 0; r < 6; r++)
            manualLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var pulsePanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        pulsePanel.Controls.Add(new Label { Text = "Power S:", AutoSize = true, Margin = new Padding(0, 5, 2, 0) });
        _nudPulsePower = new NumericUpDown { Minimum = 1, Maximum = 1000, Value = 200, Width = 58 };
        pulsePanel.Controls.Add(_nudPulsePower);
        pulsePanel.Controls.Add(new Label { Text = "Time (s):", AutoSize = true, Margin = new Padding(6, 5, 2, 0) });
        _nudPulseSec = new NumericUpDown { Minimum = 0.05m, Maximum = 2.00m, DecimalPlaces = 2, Increment = 0.05m, Value = 0.30m, Width = 58 };
        pulsePanel.Controls.Add(_nudPulseSec);
        manualLayout.Controls.Add(pulsePanel, 0, 0);

        _btnPulse = new Button { Text = "1. Pulse Laser", Dock = DockStyle.Top, Height = 32, BackColor = Color.OrangeRed, ForeColor = Color.White, Font = new Font("Arial", 9, FontStyle.Bold) };
        _btnPulse.Click += (s, e) => PulseLaser();
        manualLayout.Controls.Add(_btnPulse, 0, 1);

        var dpad = new TableLayoutPanel { Dock = DockStyle.Top, Height = 92, ColumnCount = 3, RowCount = 3, Margin = new Padding(0, 4, 0, 4) };
        dpad.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        dpad.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        dpad.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        dpad.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));
        dpad.RowStyles.Add(new RowStyle(SizeType.Percent, 33.34f));
        dpad.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

        _btnJogYPlus = new Button { Text = "Y+", Dock = DockStyle.Fill };
        _btnJogYPlus.Click += (s, e) => Jog(0, 1);
        _btnJogYMinus = new Button { Text = "Y-", Dock = DockStyle.Fill };
        _btnJogYMinus.Click += (s, e) => Jog(0, -1);
        _btnJogXMinus = new Button { Text = "X-", Dock = DockStyle.Fill };
        _btnJogXMinus.Click += (s, e) => Jog(-1, 0);
        _btnJogXPlus = new Button { Text = "X+", Dock = DockStyle.Fill };
        _btnJogXPlus.Click += (s, e) => Jog(1, 0);

        dpad.Controls.Add(_btnJogYPlus, 1, 0);
        dpad.Controls.Add(_btnJogXMinus, 0, 1);
        dpad.Controls.Add(_btnJogXPlus, 2, 1);
        dpad.Controls.Add(_btnJogYMinus, 1, 2);
        manualLayout.Controls.Add(dpad, 0, 2);

        var stepGoPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        stepGoPanel.Controls.Add(new Label { Text = "Step:", AutoSize = true, Margin = new Padding(0, 5, 2, 0) });
        _nudJogStep = new NumericUpDown { Minimum = 0.1m, Maximum = 100, Value = 5, DecimalPlaces = 1, Width = 52 };
        stepGoPanel.Controls.Add(_nudJogStep);
        stepGoPanel.Controls.Add(new Label { Text = "Go:", AutoSize = true, Margin = new Padding(8, 5, 2, 0) });
        var goX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 52, Value = 0 };
        var goY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 1, Width = 52, Value = 0 };
        var btnGo = new Button { Text = "Go", Width = 36, Height = 23 };
        btnGo.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected) return;
            string cmd = string.Create(CultureInfo.InvariantCulture,
                $"$J=G90 X{(float)goX.Value:F1} Y{(float)goY.Value:F1} F2000");
            SerialInterface.Instance.Write(cmd + "\n");
        };
        stepGoPanel.Controls.Add(goX);
        stepGoPanel.Controls.Add(goY);
        stepGoPanel.Controls.Add(btnGo);
        manualLayout.Controls.Add(stepGoPanel, 0, 3);

        var lockPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _btnLockOffset = new Button { Text = "2. Lock Offset", Width = 130, Height = 30, Enabled = false };
        _btnLockOffset.Click += (s, e) => LockManualOffset();
        _btnCancelManual = new Button { Text = "Cancel", Width = 70, Height = 30, Enabled = false };
        _btnCancelManual.Click += (s, e) => CancelManualMeasure();
        lockPanel.Controls.Add(_btnLockOffset);
        lockPanel.Controls.Add(_btnCancelManual);
        manualLayout.Controls.Add(lockPanel, 0, 4);

        manualLayout.Controls.Add(new Label
        {
            Text = "Pulse mark -> jog until blue crosshair aligns with mark -> Lock.",
            Font = new Font("Arial", 7.5f),
            ForeColor = Color.DimGray,
            AutoSize = true
        }, 0, 5);

        manualGroup.Controls.Add(manualLayout);
        sidePanel.Controls.Add(manualGroup, 0, 2);

        // 3. Method 2: Auto (ChArUco Board)
        var boardGroup = new GroupBox { Text = "Method 2: Auto (ChArUco Board)", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
        var boardLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 4 };
        boardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        boardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (int r = 0; r < 4; r++)
            boardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        boardLayout.Controls.Add(new Label { Text = "Board X (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _nudBoardX = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Value = 50, Dock = DockStyle.Fill };
        boardLayout.Controls.Add(_nudBoardX, 1, 0);

        boardLayout.Controls.Add(new Label { Text = "Board Y (mm):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        _nudBoardY = new NumericUpDown { Minimum = -5000, Maximum = 5000, DecimalPlaces = 2, Value = 50, Dock = DockStyle.Fill };
        boardLayout.Controls.Add(_nudBoardY, 1, 1);

        boardLayout.Controls.Add(new Label { Text = "Rotation (deg):", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        _nudBoardRot = new NumericUpDown { Minimum = -360, Maximum = 360, DecimalPlaces = 1, Value = 0, Dock = DockStyle.Fill };
        boardLayout.Controls.Add(_nudBoardRot, 1, 2);

        _btnChArUco = new Button { Text = "Auto Detect (ChArUco)", Dock = DockStyle.Top, Height = 34, BackColor = Color.LightBlue, Margin = new Padding(0, 4, 0, 0) };
        _btnChArUco.Click += async (s, e) => await AutoCalibrate();
        boardLayout.SetColumnSpan(_btnChArUco, 2);
        boardLayout.Controls.Add(_btnChArUco, 0, 3);

        boardGroup.Controls.Add(boardLayout);
        sidePanel.Controls.Add(boardGroup, 0, 3);

        // 4. Save / Close / Refresh
        var actionPanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 6, 0, 0) };
        _btnSave = new Button { Text = "Save Offset", Width = 105, Height = 34, BackColor = Color.LightGreen, Enabled = false };
        _btnSave.Click += (s, e) => SaveOffset();
        var btnClose = new Button { Text = "Close", Width = 75, Height = 34, DialogResult = DialogResult.Cancel };
        btnClose.Click += (s, e) => Close();
        var btnRefresh = new Button { Text = "Refresh", Width = 75, Height = 34 };
        btnRefresh.Click += (s, e) => UpdateCalibrationStatus();
        actionPanel.Controls.Add(_btnSave);
        actionPanel.Controls.Add(btnClose);
        actionPanel.Controls.Add(btnRefresh);
        sidePanel.Controls.Add(actionPanel, 0, 4);
        CancelButton = btnClose;

        mainLayout.Controls.Add(sidePanel, 1, 0);
        Controls.Add(mainLayout);

        CameraManager.Instance.FrameReceived += OnFrameReceived;
    }

    private void OnOffsetFieldChanged(object? sender, EventArgs e)
    {
        if (_isUpdatingFields) return;
        _offsetX = (float)_nudOffsetX.Value;
        _offsetY = (float)_nudOffsetY.Value;
        _offsetZ = (float)_nudOffsetZ.Value;
        UpdateFovLabel();
        _btnSave.Enabled = _offsetX != 0 || _offsetY != 0 || _offsetZ != 0;
    }

    private static decimal ClampNud(NumericUpDown nud, float val)
    {
        if (float.IsNaN(val) || float.IsInfinity(val)) return nud.Minimum;
        decimal d;
        try { d = (decimal)val; }
        catch (OverflowException) { d = val < 0 ? nud.Minimum : nud.Maximum; }
        if (d < nud.Minimum) return nud.Minimum;
        if (d > nud.Maximum) return nud.Maximum;
        return d;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CameraManager.Instance.FrameReceived -= OnFrameReceived;
            _jogPollCts?.Cancel();
            _jogPollCts?.Dispose();
            _jogPollCts = null;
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
        if (!IsHandleCreated || IsDisposed) { frame.Dispose(); return; }
        try
        {
            using var mat = CameraCalibrationEngine.BitmapToMat(frame);
            frame.Dispose();

            lock (_rawFrameLock)
            {
                var old = _rawFrame;
                _rawFrame = mat.Clone();
                old?.Dispose();
            }

            long now = Environment.TickCount64;
            if (now - _lastPreviewMs < 66)
                return;
            _lastPreviewMs = now;

            var store = CameraManager.Instance.CalibrationStore;
            float cx = mat.Width / 2f;
            float cy = mat.Height / 2f;
            string detectStatus = "Live feed";

            using var display = mat.Clone();
            if (store.BoardConfig != null && (now - _lastDetectMs >= 250))
            {
                _lastDetectMs = now;
                var engine = new CameraCalibrationEngine(store.BoardConfig);
                using var detection = engine.DetectBoard(mat);
                if (detection.Detected)
                {
                    engine.DrawDetectedBoard(display, detection);
                    detectStatus = $"Board detected: {detection.CharucoIds?.Size ?? 0} corners";
                }
                else
                {
                    int markers = detection.MarkerIds?.Size ?? 0;
                    detectStatus = markers > 0
                        ? $"Board partial: {markers} markers (need 6+ corners)"
                        : "Board not detected";
                }
            }

            Bitmap displayBmp;
            if (store.HasIntrinsics)
            {
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(store.Intrinsics!, display.Width, display.Height);
                cx = (float)scaled.CameraMatrix[2];
                cy = (float)scaled.CameraMatrix[5];
                var engine = new CameraCalibrationEngine(store.BoardConfig ?? new CharucoBoardConfig());
                using var undistorted = engine.UndistortImage(display, scaled);
                displayBmp = CameraCalibrationEngine.MatToBitmap(undistorted);
                if (detectStatus == "Live feed") detectStatus = "Live feed (undistorted)";
            }
            else
            {
                displayBmp = CameraCalibrationEngine.MatToBitmap(display);
            }

            DrawPreviewCrosshair(displayBmp, cx, cy);

            this.BeginInvoke(new Action(() =>
            {
                if (_picPreview.IsDisposed) { displayBmp.Dispose(); return; }
                var old = _picPreview.Image;
                _picPreview.Image = displayBmp;
                old?.Dispose();
                if (!string.IsNullOrEmpty(detectStatus) && detectStatus != "Live feed")
                    _lblBoardDetect.Text = detectStatus;
            }));
        }
        catch
        {
            frame.Dispose();
        }
    }

    private async Task AutoCalibrate()
    {
        Mat? rawCopy = null;
        lock (_rawFrameLock)
        {
            if (_rawFrame != null) rawCopy = _rawFrame.Clone();
        }
        if (rawCopy == null)
        {
            MessageBox.Show(this, "No camera frame available yet. Wait for the camera preview to appear.", "Error");
            return;
        }

        var store = CameraManager.Instance.CalibrationStore;
        var missing = new System.Text.StringBuilder();
        if (store.BoardConfig == null) missing.Append("ChArUco board not configured. ");
        if (!store.HasIntrinsics) missing.Append("Lens not calibrated. ");

        if (missing.Length > 0)
        {
            rawCopy.Dispose();
            MessageBox.Show(this,
                $"Cannot auto-calibrate:\n{missing}\n\nSet up the ChArUco board and calibrate the lens first.",
                "Missing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _btnChArUco.Enabled = false;
        _lblInfo.Text = "Computing pose from ChArUco board...";

        try
        {
            var boardConfig = store.BoardConfig!;
            var intrinsics = store.Intrinsics!;

            var result = await Task.Run(() =>
            {
                using (rawCopy)
                {
                    var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, rawCopy.Width, rawCopy.Height);
                    var engine = new CameraCalibrationEngine(boardConfig);
                    var pose = engine.SolveCameraPose(rawCopy, scaled);
                    if (pose == null)
                    {
                        var detection = engine.DetectBoard(rawCopy);
                        return (null, detection);
                    }
                    return (pose, (CameraCalibrationEngine.DetectionResult?)null);
                }
            });

            if (result.Item1 == null)
            {
                using var detection = result.Item2!;
                if (detection.MarkerIds == null || detection.MarkerIds.Size < 6)
                    MessageBox.Show(this,
                        $"Not enough ArUco markers found ({detection.MarkerIds?.Size ?? 0}/6). Move the camera so more of the board is visible.",
                        "Detection Failed");
                else
                    MessageBox.Show(this,
                        $"Board partially detected ({detection.MarkerIds.Size} markers, {detection.CharucoIds?.Size ?? 0} corners) but pose estimation failed.\nTry repositioning the board or camera.",
                        "Pose Failed");
                return;
            }

            var (rvec, tvec, reproj) = result.Item1.Value;

            float boardWx = (float)_nudBoardX.Value;
            float boardWy = (float)_nudBoardY.Value;
            float boardRotDeg = (float)_nudBoardRot.Value;
            float machineX = 0f, machineY = 0f;
            if (SerialInterface.Instance.IsConnected)
            {
                SerialInterface.Instance.Write("?");
                var pos = SerialInterface.Instance.MachinePosition;
                machineX = pos.X; machineY = pos.Y;
            }

            float boardHeightMm = boardConfig.SquaresY * boardConfig.SquareLengthMm;
            var (ox, oy, oz) = CameraCalibrationEngine.ComputeHeadMountedOffset(
                rvec, tvec, boardWx, boardWy, boardRotDeg, machineX, machineY, boardHeightMm);

            _manualMeasuring = false;
            _btnLockOffset.Enabled = false;
            _btnCancelManual.Enabled = false;
            SetOffsetValues(ox, oy, oz, enableSave: true);
            _lblInfo.Text = $"Auto-calibrated! Pose RMSE: {reproj:F3} px (Board at {boardWx:F0}, {boardWy:F0}).";
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, $"Auto calibration error: {ex.Message}", "Error");
        }
        finally
        {
            if (!IsDisposed)
            {
                _btnChArUco.Enabled = true;
                if (_lblInfo.Text.StartsWith("Computing", StringComparison.Ordinal))
                    _lblInfo.Text = "Ready.";
            }
        }
    }

    private void PulseLaser()
    {
        if (!SerialInterface.Instance.IsConnected)
        {
            MessageBox.Show(this, "Machine not connected.", "Error");
            return;
        }

        SerialInterface.Instance.Write("?");
        _manualStartPos = SerialInterface.Instance.MachinePosition;
        _manualMeasuring = true;
        _btnLockOffset.Enabled = true;
        _btnCancelManual.Enabled = true;
        UpdateManualOffset();

        int power = (int)_nudPulsePower.Value;
        float sec = (float)_nudPulseSec.Value;
        var pos = _manualStartPos;
        string cmd = FormattableString.Invariant($"G0 X{pos.X:F2} Y{pos.Y:F2}\nM3 S{power}\nG4 P{sec:F2}\nM5");
        SerialInterface.Instance.Write(cmd + "\n");

        _lblInfo.Text = $"Burned mark at ({pos.X:F1}, {pos.Y:F1}). Jog until crosshair aligns with mark, then Lock.";
    }

    private void Jog(float dx, float dy)
    {
        if (!SerialInterface.Instance.IsConnected) return;
        float step = (float)_nudJogStep.Value;
        string cmd = string.Create(CultureInfo.InvariantCulture,
            $"$J=G91 X{dx * step:F1} Y{dy * step:F1} F1000");
        SerialInterface.Instance.Write(cmd + "\n");

        if (!_manualMeasuring) return;

        _jogPollCts?.Cancel();
        _jogPollCts?.Dispose();
        var cts = new CancellationTokenSource();
        _jogPollCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await WaitForIdleAsync(cts.Token);
                if (!IsDisposed && IsHandleCreated)
                    this.BeginInvoke(new Action(UpdateManualOffset));
            }
            catch (OperationCanceledException) { }
        }, cts.Token);
    }

    private static async Task WaitForIdleAsync(CancellationToken token)
    {
        for (int waited = 0; waited < 10000; waited += 50)
        {
            token.ThrowIfCancellationRequested();
            if (!SerialInterface.Instance.IsConnected) return;
            SerialInterface.Instance.Write("?");
            await Task.Delay(50, token);
            if (SerialInterface.Instance.MachineState.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                return;
        }
    }

    private void UpdateManualOffset()
    {
        if (!_manualMeasuring || !SerialInterface.Instance.IsConnected) return;
        var currentPos = SerialInterface.Instance.MachinePosition;
        var delta = ComputeManualOffset(_manualStartPos, currentPos);
        SetOffsetValues(delta.X, delta.Y, _offsetZ, enableSave: delta.X != 0 || delta.Y != 0 || _offsetZ != 0);
    }

    private void LockManualOffset()
    {
        if (SerialInterface.Instance.IsConnected)
            SerialInterface.Instance.Write("?");
        UpdateManualOffset();
        _manualMeasuring = false;
        _btnLockOffset.Enabled = false;
        _btnCancelManual.Enabled = false;
        _lblInfo.Text = $"Offset locked: ({_offsetX:F2}, {_offsetY:F2}) mm. Verify Height Z and click Save Offset.";
    }

    private void CancelManualMeasure()
    {
        _manualMeasuring = false;
        _jogPollCts?.Cancel();
        _btnLockOffset.Enabled = false;
        _btnCancelManual.Enabled = false;
        UpdateCalibrationStatus();
    }

    private void SaveOffset()
    {
        _offsetX = (float)_nudOffsetX.Value;
        _offsetY = (float)_nudOffsetY.Value;
        _offsetZ = (float)_nudOffsetZ.Value;
        var store = CalibrationStore.Load();
        if (_offsetZ <= 0 && store.Intrinsics?.CalibratedHeightMm > 0)
        {
            _offsetZ = (float)store.Intrinsics.CalibratedHeightMm;
        }
        store.Offset = new HeadMountedOffset
        {
            OffsetX = _offsetX,
            OffsetY = _offsetY,
            OffsetZ = _offsetZ
        };
        store.Save();
        MessageBox.Show(this, "Offset saved.", "Saved");
        DialogResult = DialogResult.OK;
        Close();
    }
}
