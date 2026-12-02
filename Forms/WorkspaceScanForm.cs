/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using grbl_burn_em.Data;

namespace grbl_burn_em.Forms;

public partial class WorkspaceScanForm : Form
{
    private Label _lblStatus = null!;
    private Label _lblCalibSummary = null!;
    private ProgressBar _progressBar = null!;
    private NumericUpDown _nudOverlap = null!;
    private NumericUpDown _nudSpeed = null!;
    private NumericUpDown _nudSettleMs = null!;
    private Button _btnStart = null!;
    private Button _btnCancel = null!;
    private Button _btnClear = null!;

    private bool _cancelRequested;
    private CancellationTokenSource? _scanCts;

    public WorkspaceScanForm()
    {
        InitializeComponent();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateCalibrationSummary();
    }

    private void InitializeComponent()
    {
        Text = "Workspace Scan";
        Size = new Size(490, 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(15) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label { Text = "Grid Scan: Moves machine, captures frames at each grid point,\nreconstructs full work area image.", AutoSize = true, Margin = new Padding(0, 0, 0, 6) }, 0, 0);

        _lblCalibSummary = new Label { Text = "Checking calibration...", AutoSize = true, ForeColor = Color.DarkSlateGray, Margin = new Padding(0, 0, 0, 8) };
        layout.Controls.Add(_lblCalibSummary, 0, 1);

        float defaultSpeed = Math.Clamp(AppConfiguration.Instance.ActiveProfile.DefaultTravelSpeed, 100f, 20000f);
        var pnlParams = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
        pnlParams.Controls.Add(new Label { Text = "Overlap (%):", AutoSize = true, Margin = new Padding(0, 5, 2, 0) });
        _nudOverlap = new NumericUpDown { Minimum = 0, Maximum = 90, Value = 20, Width = 50 };
        _nudOverlap.ValueChanged += (s, e) => UpdateCalibrationSummary();
        pnlParams.Controls.Add(_nudOverlap);

        pnlParams.Controls.Add(new Label { Text = "Speed:", AutoSize = true, Margin = new Padding(8, 5, 2, 0) });
        _nudSpeed = new NumericUpDown { Minimum = 100, Maximum = 20000, Increment = 500, Value = (decimal)defaultSpeed, Width = 65 };
        pnlParams.Controls.Add(_nudSpeed);

        pnlParams.Controls.Add(new Label { Text = "Settle (ms):", AutoSize = true, Margin = new Padding(8, 5, 2, 0) });
        _nudSettleMs = new NumericUpDown { Minimum = 0, Maximum = 2000, Increment = 50, Value = 150, Width = 55 };
        pnlParams.Controls.Add(_nudSettleMs);

        layout.Controls.Add(pnlParams, 0, 2);

        _progressBar = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 22 };
        _progressBar.Visible = false;
        layout.Controls.Add(_progressBar, 0, 3);

        var pnlBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 6, 0, 6) };
        _btnStart = new Button { Text = "Start Scan", Width = 100, Height = 35 };
        _btnStart.Click += async (s, e) => await StartScanAsync();
        _btnCancel = new Button { Text = "Cancel", Width = 80, Enabled = false };
        _btnCancel.Click += (s, e) => { _cancelRequested = true; _scanCts?.Cancel(); };
        _btnClear = new Button { Text = "Clear Scan", Width = 100 };
        _btnClear.Click += (s, e) =>
        {
            CameraManager.Instance.ClearCapturedFrames();
            MainForm.Instance?.InvalidateWorkbench();
            _lblStatus.Text = "Scan cleared.";
        };

        pnlBtns.Controls.Add(_btnStart);
        pnlBtns.Controls.Add(_btnCancel);
        pnlBtns.Controls.Add(_btnClear);
        layout.Controls.Add(pnlBtns, 0, 4);

        _lblStatus = new Label { Text = "Ready", Dock = DockStyle.Fill, TextAlign = ContentAlignment.TopCenter };
        layout.Controls.Add(_lblStatus, 0, 5);

        Controls.Add(layout);
    }

    private void UpdateCalibrationSummary()
    {
        var config = AppConfiguration.Instance;
        var store = CameraManager.Instance.CalibrationStore;
        float workW = config.ActiveProfile.WorkAreaWidth;
        float workH = config.ActiveProfile.WorkAreaHeight;
        float offX = store.Offset?.OffsetX ?? config.CameraOverlayX;
        float offY = store.Offset?.OffsetY ?? config.CameraOverlayY;

        float fovW = config.CameraOverlayWidth;
        float fovH = config.CameraOverlayHeight;
        float validFracX = 1f, validFracY = 1f;
        float effectiveZ = (store.Offset?.OffsetZ > 0)
            ? store.Offset.OffsetZ
            : (float)(store.Intrinsics?.CalibratedHeightMm ?? 0);

        if (store.HasIntrinsics && effectiveZ > 0)
        {
            var intr = store.Intrinsics!;
            if (intr.CameraMatrix[0] > 0 && intr.CameraMatrix[4] > 0)
            {
                int fw = CameraManager.Instance.LastFrameWidth > 0 ? CameraManager.Instance.LastFrameWidth : intr.CalibratedImageWidth;
                int fh = CameraManager.Instance.LastFrameHeight > 0 ? CameraManager.Instance.LastFrameHeight : intr.CalibratedImageHeight;
                if (fw > 0 && fh > 0)
                {
                    (fovW, fovH, _, _) = CameraCalibrationEngine.ComputeScanGeometry(intr, effectiveZ, fw, fh);
                    var scaled = CameraCalibrationEngine.ScaleIntrinsics(intr, fw, fh);
                    (validFracX, validFracY) = CameraCalibrationEngine.ComputeValidFovScale(fw, fh, scaled);
                }
            }
        }

        float overlap = (float)_nudOverlap.Value / 100f;
        int gridCount = ComputeScanGridPoints(workW, workH, fovW * validFracX, fovH * validFracY, offX, offY, overlap).Count;

        if (!store.HasIntrinsics)
        {
            _lblCalibSummary.ForeColor = Color.DarkRed;
            _lblCalibSummary.Text = $"Warning: Lens not calibrated. Fallback FOV {fovW:F0}×{fovH:F0} mm ({gridCount} stops).";
        }
        else if (effectiveZ <= 0)
        {
            _lblCalibSummary.ForeColor = Color.DarkRed;
            _lblCalibSummary.Text = $"Warning: Height Z not set. Fallback FOV {fovW:F0}×{fovH:F0} mm ({gridCount} stops).";
        }
        else
        {
            _lblCalibSummary.ForeColor = Color.DarkSlateGray;
            _lblCalibSummary.Text = $"Offset ({offX:F1}, {offY:F1}, Z={effectiveZ:F1}) mm | FOV {fovW:F1}×{fovH:F1} mm | {gridCount} stops";
        }
    }

    public static List<PointF> ComputeScanGridPoints(
        float workW, float workH, float fovW, float fovH, float offX, float offY, float overlap)
    {
        var points = new List<PointF>();
        if (workW <= 0 || workH <= 0 || fovW <= 0 || fovH <= 0) return points;

        float clOverlap = Math.Clamp(overlap, 0f, 0.9f);
        float stepX = Math.Max(1f, fovW * (1f - clOverlap));
        float stepY = Math.Max(1f, fovH * (1f - clOverlap));

        float minHeadX = Math.Clamp(fovW / 2f - offX, 0f, workW);
        float maxHeadX = Math.Clamp(workW - fovW / 2f - offX, 0f, workW);
        if (maxHeadX < minHeadX)
        {
            float midX = Math.Clamp(workW / 2f - offX, 0f, workW);
            minHeadX = maxHeadX = midX;
        }

        float minHeadY = Math.Clamp(fovH / 2f - offY, 0f, workH);
        float maxHeadY = Math.Clamp(workH - fovH / 2f - offY, 0f, workH);
        if (maxHeadY < minHeadY)
        {
            float midY = Math.Clamp(workH / 2f - offY, 0f, workH);
            minHeadY = maxHeadY = midY;
        }

        var xs = BuildAxisStops(minHeadX, maxHeadX, stepX);
        var ys = BuildAxisStops(minHeadY, maxHeadY, stepY);

        for (int r = 0; r < ys.Count; r++)
        {
            bool reverse = (r % 2 == 1);
            for (int c = 0; c < xs.Count; c++)
            {
                float x = xs[reverse ? xs.Count - 1 - c : c];
                float y = ys[r];
                points.Add(new PointF(x, y));
            }
        }
        return points;
    }

    private static List<float> BuildAxisStops(float minVal, float maxVal, float step)
    {
        var stops = new List<float>();
        for (float v = minVal; v <= maxVal + 0.01f; v += step)
        {
            stops.Add(Math.Min(v, maxVal));
        }
        if (stops.Count == 0 || maxVal - stops[^1] > 0.5f)
        {
            stops.Add(maxVal);
        }
        return stops;
    }

    private async Task StartScanAsync()
    {
        if (!SerialInterface.Instance.IsConnected)
        {
            MessageBox.Show(this, "Machine not connected. Click 'Connect Emulator' in Camera Settings.", "Error");
            return;
        }
        if (!CameraManager.Instance.IsRunning)
        {
            MessageBox.Show(this, "Camera is not running. Start the camera in Camera Settings first.", "Error");
            return;
        }

        _cancelRequested = false;
        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;
        _btnStart.Enabled = false;
        _btnCancel.Enabled = true;
        _progressBar.Visible = true;
        _lblStatus.Text = "Starting scan...";

        try
        {
            var config = AppConfiguration.Instance;
            float workW = config.ActiveProfile.WorkAreaWidth;
            float workH = config.ActiveProfile.WorkAreaHeight;

            float fovW = config.CameraOverlayWidth;
            float fovH = config.CameraOverlayHeight;
            float shiftX = 0f;
            float shiftY = 0f;
            float validFracX = 1f;
            float validFracY = 1f;
            string warningPrefix = "";

            var store = CameraManager.Instance.CalibrationStore;
            float effectiveZ = (store.Offset?.OffsetZ > 0)
                ? store.Offset.OffsetZ
                : (float)(store.Intrinsics?.CalibratedHeightMm ?? 0);
            if (store.HasIntrinsics && effectiveZ > 0)
            {
                var intrinsics = store.Intrinsics!;
                if (intrinsics.CameraMatrix != null && intrinsics.CameraMatrix.Length >= 9 && intrinsics.CameraMatrix[0] > 0 && intrinsics.CameraMatrix[4] > 0)
                {
                    int fw = CameraManager.Instance.LastFrameWidth > 0
                        ? CameraManager.Instance.LastFrameWidth
                        : intrinsics.CalibratedImageWidth;
                    int fh = CameraManager.Instance.LastFrameHeight > 0
                        ? CameraManager.Instance.LastFrameHeight
                        : intrinsics.CalibratedImageHeight;

                    (fovW, fovH, shiftX, shiftY) =
                        CameraCalibrationEngine.ComputeScanGeometry(intrinsics, effectiveZ, fw, fh);

                    var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, fw, fh);
                    (validFracX, validFracY) = CameraCalibrationEngine.ComputeValidFovScale(fw, fh, scaled);
                }
            }
            else if (!store.HasIntrinsics)
            {
                warningPrefix = "Lens not calibrated - frames will NOT be undistorted. ";
                _lblStatus.Text = warningPrefix.Trim();
            }
            else if (effectiveZ <= 0)
            {
                warningPrefix = "OffsetZ not set - using fallback overlay FOV. ";
                _lblStatus.Text = warningPrefix.Trim();
            }

            if (fovW <= 10) fovW = config.CameraOverlayWidth;
            if (fovH <= 10) fovH = config.CameraOverlayHeight;
            if (fovW <= 10 || fovH <= 10)
            {
                MessageBox.Show(this, "Camera FOV not defined. Configure overlay size or calibrate camera first.", "Error");
                return;
            }

            if (store.HasIntrinsics && effectiveZ <= 0)
            {
                var confirm = MessageBox.Show(
                    this,
                    $"Camera Height Z is not set (0 mm). Without Height Z, Workspace Scan will use the uncalibrated fallback FOV ({fovW:F0}×{fovH:F0} mm), which causes misaligned/doubled seams.\n\n" +
                    "Re-run Lens Calibration or set Height Z in Head-Mounted Offset first.\n\n" +
                    "Continue anyway with fallback FOV?",
                    "Missing Height Z",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes)
                {
                    _lblStatus.Text = "Scan cancelled: set Height Z in Head-Mounted Offset first.";
                    return;
                }
            }

            // Ensure head-mounted background mode is active so the scanned frames render on the workbench.
            if (!config.CameraIsMounted)
            {
                config.CameraIsMounted = true;
                config.Save();
            }

            float overlap = (float)_nudOverlap.Value / 100f;
            float offX = store.Offset?.OffsetX ?? config.CameraOverlayX;
            float offY = store.Offset?.OffsetY ?? config.CameraOverlayY;

            var points = ComputeScanGridPoints(
                workW, workH, fovW * validFracX, fovH * validFracY, offX, offY, overlap);

            CameraManager.Instance.ClearCapturedFrames();
            string origin = config.WorkOrigin;
            float mosaicX = origin == "Center" ? -workW / 2f : 0f;
            float mosaicY = origin == "TopLeft" ? -workH : (origin == "Center" ? -workH / 2f : 0f);
            CameraManager.Instance.BeginScanMosaic(new RectangleF(mosaicX, mosaicY, workW, workH));
            MainForm.Instance?.InvalidateWorkbench();
            int total = points.Count;
            _lblStatus.Text = $"{warningPrefix}Scanning 0/{total}...";

            float travelSpeed = (float)_nudSpeed.Value;
            int settleMs = (int)_nudSettleMs.Value;

            for (int i = 0; i < total; i++)
            {
                if (_cancelRequested || token.IsCancellationRequested) break;

                var pt = points[i];
                string cmd = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"$J=G90 X{pt.X:F2} Y{pt.Y:F2} F{travelSpeed:F0}");
                bool sent = SerialInterface.Instance.Write(cmd + "\n");

                if (!sent)
                {
                    if (!IsDisposed)
                        MessageBox.Show(this, "Connection lost during scan.", "Error");
                    break;
                }

                try { await WaitForPosition(pt.X, pt.Y, token); }
                catch (OperationCanceledException) { break; }

                if (token.IsCancellationRequested) break;
                SerialInterface.Instance.Write("?");
                if (settleMs > 0) await Task.Delay(settleMs, token);

                var actualPos = SerialInterface.Instance.MachinePosition;
                await CameraManager.Instance.CaptureCurrentFrameAsync(
                    actualPos.X + offX + shiftX,
                    actualPos.Y + offY + shiftY,
                    fovW, fovH, token);
                MainForm.Instance?.InvalidateWorkbench();

                int done = i + 1;
                this.BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed)
                        _lblStatus.Text = $"{warningPrefix}Scanning... {done}/{total}";
                }));
            }

            if (!IsDisposed)
            {
                int count = CameraManager.Instance.GetCapturedFramesSnapshot().Count;
                string msg = _cancelRequested
                    ? $"Cancelled. {count} frames captured."
                    : $"Done. {count} frames captured.";
                _lblStatus.Text = msg;
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) _lblStatus.Text = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            if (!IsDisposed) MessageBox.Show(this, $"Scan error: {ex.Message}", "Error");
        }
        finally
        {
            _scanCts?.Dispose();
            _scanCts = null;
            if (!IsDisposed)
            {
                _btnStart.Enabled = true;
                _btnCancel.Enabled = false;
                _progressBar.Visible = false;
            }
        }
    }

    private static async Task WaitForPosition(float targetX, float targetY, CancellationToken token)
    {
        int timeout = 15000;
        while (timeout > 0)
        {
            token.ThrowIfCancellationRequested();
            if (!SerialInterface.Instance.IsConnected) return;
            SerialInterface.Instance.Write("?");
            var pos = SerialInterface.Instance.MachinePosition;
            float dist = (float)Math.Sqrt(
                Math.Pow(pos.X - targetX, 2) + Math.Pow(pos.Y - targetY, 2));
            if (dist < 1.0f && SerialInterface.Instance.MachineState.Equals("Idle", StringComparison.OrdinalIgnoreCase))
                return;
            await Task.Delay(50, token);
            timeout -= 50;
        }
    }
}
