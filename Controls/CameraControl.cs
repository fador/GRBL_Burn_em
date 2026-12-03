/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Drawing;
using System.Windows.Forms;
using grbl_burn_em.Data;
using grbl_burn_em.Forms;

namespace grbl_burn_em.Controls
{
    public class CameraControl : UserControl
    {
        private ComboBox _cmbDevices = null!;
        private Button _btnStartStop = null!;
        private CheckBox _chkOverlay = null!;
        private TrackBar _trkOpacity = null!;
        private Button _btnCalibrate = null!;
        private Button _btnConnectEmu = null!;
        
        // Manual Adjustments
        private NumericUpDown _nudX = null!;
        private NumericUpDown _nudY = null!;
        private NumericUpDown _nudWidth = null!;
        private NumericUpDown _nudHeight = null!;
        
        private Button _btnRefresh = null!;
        private Button _btnOffsetCalib = null!;
        private CheckBox _chkMounted = null!;
        private Label _lblCalibStatus = null!;
        private Label _lblManualFallback = null!;

        private long _lastOverlayProcessMs;
        private bool _isLoadingSettings;
        private readonly Action<bool> _connectionChangedHandler;

        public CameraControl()
        {
            InitializeComponent();
            RefreshDevices();

            _connectionChangedHandler = _ => UpdateEmulatorButtonState();
            CameraManager.Instance.CameraStopped += OnCameraStopped;
            SerialInterface.Instance.ConnectionStatusChanged += _connectionChangedHandler;

            if (CameraManager.Instance.IsRunning)
            {
                _btnStartStop.Text = "Stop Camera";
                _btnStartStop.BackColor = Color.Salmon;

                CameraManager.Instance.FrameReceived -= OnFrameReceived;
                CameraManager.Instance.FrameReceived += OnFrameReceived;
            }

            UpdateEmulatorButtonState();
        }

        private void InitializeComponent()
        {
            this.Size = new Size(300, 400);
            
            // Use TableLayoutPanel for better resizing
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(10),
                AutoScroll = true
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // Full width column

            // 1. Device Selection
            var pnlDevice = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 1,
                RowCount = 3,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, 0, 6)
            };
            pnlDevice.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            pnlDevice.Controls.Add(new Label { Text = "Camera Device:", AutoSize = true }, 0, 0);
            _cmbDevices = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            pnlDevice.Controls.Add(_cmbDevices, 0, 1);
            var btnRefresh = new Button { Text = "Refresh List", Width = 100 };
            btnRefresh.Click += (s, e) => RefreshDevices();
            pnlDevice.Controls.Add(btnRefresh, 0, 2);
            layout.Controls.Add(pnlDevice);

            // 2. Start/Stop
            _btnStartStop = new Button { Text = "Start Camera", Height = 40, BackColor = Color.LightGreen, Dock = DockStyle.Top };
            _btnStartStop.Click += OnStartStopClick;
            layout.Controls.Add(_btnStartStop);

            layout.Controls.Add(new Label { Text = "", Height = 10 }); // Spacer

            // 3. Overlay Settings
            var grpOverlay = new GroupBox { Text = "Overlay Settings", Dock = DockStyle.Top, AutoSize = true };
            var flowOverlay = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
            flowOverlay.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            flowOverlay.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
            
            _chkOverlay = new CheckBox { Text = "Enable Overlay", Checked = false, AutoSize = true };
            _chkOverlay.CheckedChanged += (s, e) => 
            {
                // System.Diagnostics.Debug.WriteLine($"Overlay Checked Changed: {_chkOverlay.Checked}");
                UpdateConfigFromUI(); // Save state
                if (MainForm.Instance != null && !_chkOverlay.Checked)
                {
                    // Explicitly clear overlay if unchecked
                     UpdateOverlay();
                }
            };
            flowOverlay.Controls.Add(_chkOverlay, 0, 0);
            flowOverlay.SetColumnSpan(_chkOverlay, 2);
            
            flowOverlay.Controls.Add(new Label { Text = "Opacity:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
            _trkOpacity = new TrackBar { Minimum = 0, Maximum = 100, Value = 50, Dock = DockStyle.Fill };
            _trkOpacity.Scroll += (s, e) => { UpdateConfigFromUI(); UpdateOverlay(); };
            flowOverlay.Controls.Add(_trkOpacity, 1, 1);

            // Manual Transforms (fallback when uncalibrated)
            _lblManualFallback = new Label { Text = "Manual Fallback (uncalibrated):", AutoSize = true, Margin = new Padding(0, 6, 0, 2) };
            flowOverlay.Controls.Add(_lblManualFallback, 0, 2);
            flowOverlay.SetColumnSpan(_lblManualFallback, 2);

            // X
            flowOverlay.Controls.Add(new Label { Text = "X:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 3);
            _nudX = new NumericUpDown { DecimalPlaces = 2, Minimum = -5000, Maximum = 5000, Dock = DockStyle.Fill };
            _nudX.ValueChanged += (s,e) => { UpdateConfigFromUI(); UpdateOverlay(); };
            flowOverlay.Controls.Add(_nudX, 1, 3);
            
            // Y
            flowOverlay.Controls.Add(new Label { Text = "Y:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 4);
            _nudY = new NumericUpDown { DecimalPlaces = 2, Minimum = -5000, Maximum = 5000, Dock = DockStyle.Fill };
            _nudY.ValueChanged += (s,e) => { UpdateConfigFromUI(); UpdateOverlay(); };
            flowOverlay.Controls.Add(_nudY, 1, 4);
            
            // W
            flowOverlay.Controls.Add(new Label { Text = "W:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 5);
            _nudWidth = new NumericUpDown { DecimalPlaces = 2, Minimum = 1, Maximum = 10000, Dock = DockStyle.Fill, Value = 100 };
            _nudWidth.ValueChanged += (s,e) => { UpdateConfigFromUI(); UpdateOverlay(); };
            flowOverlay.Controls.Add(_nudWidth, 1, 5);

            // H
            flowOverlay.Controls.Add(new Label { Text = "H:", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft }, 0, 6);
            _nudHeight = new NumericUpDown { DecimalPlaces = 2, Minimum = 1, Maximum = 10000, Dock = DockStyle.Fill, Value = 100 };
            _nudHeight.ValueChanged += (s,e) => { UpdateConfigFromUI(); UpdateOverlay(); };
            flowOverlay.Controls.Add(_nudHeight, 1, 6);
            
            grpOverlay.Controls.Add(flowOverlay);
            layout.Controls.Add(grpOverlay);
            
            layout.Controls.Add(new Label { Text = "", Height = 10 }); // Spacer

            // 4. Calibration & Mounting
            var pnlMount = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown };
            _chkMounted = new CheckBox { Text = "Head Mounted Camera", Checked = AppConfiguration.Instance.CameraIsMounted, Width = 250 };
            _chkMounted.CheckedChanged += (s, e) => 
            { 
                AppConfiguration.Instance.CameraIsMounted = _chkMounted.Checked; 
                AppConfiguration.Instance.Save();
                UpdateUIState();
            };
            pnlMount.Controls.Add(_chkMounted);

            _btnConnectEmu = new Button { Text = "Connect Emulator", Dock = DockStyle.Top, Height = 35, BackColor = Color.LightYellow };
            _btnConnectEmu.Click += OnConnectEmulator;
            layout.Controls.Add(_btnConnectEmu);

            layout.Controls.Add(pnlMount);

            var grpCalib = new GroupBox { Text = "Calibration Status", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
            _lblCalibStatus = new Label { Text = "Not calibrated", Dock = DockStyle.Top, AutoSize = true };
            grpCalib.Controls.Add(_lblCalibStatus);
            layout.Controls.Add(grpCalib);

            _btnCalibrate = new Button { Text = "Calibrate Alignment", Dock = DockStyle.Top, Height = 30 };
            _btnCalibrate.Click += OnCalibrateClick;
            layout.Controls.Add(_btnCalibrate);

            _btnOffsetCalib = new Button { Text = "Head-Mounted Offset...", Dock = DockStyle.Top, Height = 30 };
            _btnOffsetCalib.Click += (s, e) =>
            {
                 using var form = new OffsetCalibrationForm();
                 var owner = FindForm();
                 if (form.ShowDialog(owner) == DialogResult.OK)
                 {
                     UpdateOverlay();
                 }
                 UpdateUIState();
            };
            layout.Controls.Add(_btnOffsetCalib);

            _btnRefresh = new Button { Text = "Scan Workspace", Dock = DockStyle.Top, Height = 30, BackColor = Color.LightSkyBlue };
            _btnRefresh.Click += OnRefreshClick;
            layout.Controls.Add(_btnRefresh);

            this.Controls.Add(layout);
            
            // Load Initial Values
            LoadSettings();
            UpdateUIState();
        }

        private void UpdateUIState()
        {
            var isMounted = _chkMounted.Checked;
            _btnRefresh.Visible = isMounted;
            _btnOffsetCalib.Visible = isMounted;
            UpdateCalibrationSummary();
            UpdateEmulatorButtonState();
        }

        private void UpdateCalibrationSummary()
        {
            var store = CameraManager.Instance.CalibrationStore;
            var lines = new System.Collections.Generic.List<string>();
            lines.Add(store.BoardConfig != null
                ? $"✓ Board: {store.BoardConfig.DictionaryName} ({store.BoardConfig.SquaresX}x{store.BoardConfig.SquaresY}, {store.BoardConfig.SquareLengthMm:F1}mm sq)"
                : "✗ Board: not configured");
            lines.Add(store.HasIntrinsics
                ? $"✓ Lens: RMSE {store.Intrinsics!.ReprojectionError:F2} px"
                : "✗ Lens: not calibrated");

            bool calibratedPositioning = false;
            if (_chkMounted.Checked)
            {
                if (store.HasOffset)
                {
                    float effZ = store.Offset!.OffsetZ > 0 ? store.Offset.OffsetZ : (float)(store.Intrinsics?.CalibratedHeightMm ?? 0);
                    lines.Add(effZ > 0
                        ? $"✓ Offset: ({store.Offset.OffsetX:F1}, {store.Offset.OffsetY:F1}, Z={effZ:F1}) mm"
                        : $"⚠ Offset: ({store.Offset.OffsetX:F1}, {store.Offset.OffsetY:F1}) mm — Height Z not set!");
                    calibratedPositioning = store.HasIntrinsics && effZ > 0;
                }
                else
                {
                    lines.Add("✗ Offset: not calibrated");
                }
            }
            else
            {
                if (store.HasRegistration)
                {
                    lines.Add($"✓ Registration: RMSE {store.Registration!.ReprojectionError:F2} px");
                    calibratedPositioning = true;
                }
                else
                {
                    lines.Add("✗ Registration: not calibrated");
                }
            }

            _lblCalibStatus.Text = string.Join("\n", lines);
            bool allowManual = !calibratedPositioning;
            _nudX.Enabled = allowManual;
            _nudY.Enabled = allowManual;
            _nudWidth.Enabled = allowManual;
            _nudHeight.Enabled = allowManual;
            _lblManualFallback.Text = allowManual
                ? "Manual Fallback (uncalibrated):"
                : "Manual Fallback (using calibration):";
        }

        private void OnConnectEmulator(object? sender, EventArgs e)
        {
            if (SerialInterface.Instance.IsConnected)
            {
                SerialInterface.Instance.Disconnect();
                UpdateEmulatorButtonState();
                return;
            }

            try
            {
                SerialInterface.Instance.Connect("TCP:127.0.0.1:2345", 115200);
                UpdateEmulatorButtonState();
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), $"Failed to connect to emulator: {ex.Message}", "Error");
            }
        }

        private void UpdateEmulatorButtonState()
        {
            if (IsDisposed || Disposing || _btnConnectEmu == null || _btnConnectEmu.IsDisposed) return;
            if (InvokeRequired)
            {
                if (IsHandleCreated)
                {
                    try { BeginInvoke(new Action(UpdateEmulatorButtonState)); }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }
                return;
            }
            var connected = SerialInterface.Instance.IsConnected;
            _btnConnectEmu.Text = connected ? "✓ Connected (click to disconnect)" : "Connect Emulator";
            _btnConnectEmu.BackColor = connected ? Color.LightGreen : Color.LightYellow;
        }

        private void OnCalibrateClick(object? sender, EventArgs e)
        {
             var owner = FindForm();
             var menu = new ContextMenuStrip();

             menu.Items.Add("1. ChArUco Board Setup...", null, (s, args) =>
             {
                 using var form = new CharucoBoardSetupForm();
                 form.ShowDialog(owner);
                 UpdateUIState();
             });

             menu.Items.Add("2. Lens Calibration (ChArUco)...", null, (s, args) =>
             {
                 using var form = new LensCalibrationForm();
                 form.ShowDialog(owner);
                 UpdateUIState();
             });

             menu.Items.Add("3a. Stationary Registration...", null, (s, args) =>
             {
                 using var form = new CameraRegistrationForm();
                 form.ShowDialog(owner);
                 UpdateUIState();
             });

             menu.Items.Add("-");

             menu.Items.Add("3b. Head-Mounted Offset...", null, (s, args) =>
             {
                 using var form = new OffsetCalibrationForm();
                 if (form.ShowDialog(owner) == DialogResult.OK)
                 {
                     UpdateOverlay();
                 }
                 UpdateUIState();
             });

             menu.Items.Add("-");

             menu.Items.Add("4. Workspace Scan...", null, (s, args) =>
             {
                 using var form = new WorkspaceScanForm();
                 form.ShowDialog(owner);
                 SyncMountedAndWorkbench();
             });

             menu.Items.Add("-");

             menu.Items.Add("Manual Lens Entry...", null, (s, args) =>
             {
                 using var form = new ManualCalibrationForm();
                 form.ShowDialog(owner);
                 UpdateUIState();
             });

             menu.Items.Add("Load Calibration from File...", null, (s, args) =>
             {
                 LoadCalibrationFromFile(owner);
                 UpdateUIState();
             });

             menu.Show(_btnCalibrate, new Point(0, _btnCalibrate.Height));
        }
        
        private void LoadCalibrationFromFile(IWin32Window? owner)
        {
            using var ofd = new OpenFileDialog
            {
                Filter = "JSON Files|*.json|All Files|*.*",
                Title = "Load Calibration from File"
            };
            if (ofd.ShowDialog(owner) == DialogResult.OK)
            {
                try
                {
                    var store = CalibrationStore.Load(ofd.FileName);
                    if (store.HasIntrinsics || store.BoardConfig != null || store.HasOffset || store.HasRegistration)
                    {
                        store.Save();
                        CameraManager.Instance.ReloadCalibration();
                        MessageBox.Show(owner,
                            "Calibration loaded.\n" +
                            (store.BoardConfig != null ? "✓ Board config\n" : "✗ Board config\n") +
                            (store.HasIntrinsics ? "✓ Lens calibration\n" : "✗ Lens calibration\n") +
                            (store.HasRegistration ? "✓ Registration\n" : "") +
                            (store.HasOffset ? "✓ Offset" : ""),
                            "Loaded", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show(owner, "File loaded but no calibration data found.",
                            "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(owner, $"Failed to load calibration: {ex.Message}", "Error");
                }
            }
        }

        private void OnRefreshClick(object? sender, EventArgs e)
        {
             var owner = FindForm();
             using var form = new WorkspaceScanForm();
             form.ShowDialog(owner);
             SyncMountedAndWorkbench();
        }

        private void SyncMountedAndWorkbench()
        {
            _isLoadingSettings = true;
            try
            {
                _chkMounted.Checked = AppConfiguration.Instance.CameraIsMounted;
            }
            finally
            {
                _isLoadingSettings = false;
            }
            UpdateUIState();
            GetWorkbench()?.Invalidate();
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

        private void LoadSettings()
        {
            _isLoadingSettings = true;
            try
            {
                var config = AppConfiguration.Instance;
                _chkOverlay.Checked = config.ShowCameraOverlay;
                _trkOpacity.Value = Math.Clamp((int)(config.CameraOverlayOpacity * 100), _trkOpacity.Minimum, _trkOpacity.Maximum);
                _nudX.Value = ClampNud(_nudX, config.CameraOverlayX);
                _nudY.Value = ClampNud(_nudY, config.CameraOverlayY);
                _nudWidth.Value = ClampNud(_nudWidth, config.CameraOverlayWidth);
                _nudHeight.Value = ClampNud(_nudHeight, config.CameraOverlayHeight);
                _chkMounted.Checked = config.CameraIsMounted;
                
                // Select Last Device if available
                if (!string.IsNullOrEmpty(config.LastCameraDevice))
                {
                    if (_cmbDevices.Items.Contains(config.LastCameraDevice))
                    {
                        _cmbDevices.SelectedItem = config.LastCameraDevice;
                    }
                }
            }
            finally
            {
                _isLoadingSettings = false;
            }
        }

        private void UpdateConfigFromUI()
        {
            if (_isLoadingSettings) return;
            var config = AppConfiguration.Instance;
            config.ShowCameraOverlay = _chkOverlay.Checked;
            config.CameraOverlayOpacity = _trkOpacity.Value / 100f;
            config.CameraOverlayX = (float)_nudX.Value;
            config.CameraOverlayY = (float)_nudY.Value;
            config.CameraOverlayWidth = (float)_nudWidth.Value;
            config.CameraOverlayHeight = (float)_nudHeight.Value;
            config.Save();
        }

        private void RefreshDevices()
        {
            _cmbDevices.Items.Clear();
            var devices = CameraManager.Instance.GetAvailableDevices();
            if (devices.Count > 0)
            {
                _cmbDevices.Items.AddRange(devices.ToArray());
                _cmbDevices.SelectedIndex = 0;
            }
        }

        private async void OnStartStopClick(object? sender, EventArgs e)
        {
            if (CameraManager.Instance.IsRunning)
            {
                CameraManager.Instance.FrameReceived -= OnFrameReceived;
                await CameraManager.Instance.StopCameraAsync();
                // Button update handled by OnCameraStopped event
            }
            else
            {
                int index = _cmbDevices.SelectedIndex;
                if (index >= 0 && _cmbDevices.SelectedItem != null)
                {
                    var deviceName = _cmbDevices.SelectedItem.ToString() ?? "";
                    AppConfiguration.Instance.LastCameraDevice = deviceName;
                    AppConfiguration.Instance.Save();
                    
                    CameraManager.Instance.FrameReceived -= OnFrameReceived; // Unsubscribe just in case
                    await CameraManager.Instance.StartCameraAsync(index);
                    CameraManager.Instance.FrameReceived += OnFrameReceived;
                    
                    _btnStartStop.Text = "Stop Camera";
                    _btnStartStop.BackColor = Color.Salmon;
                }
            }
        }

        private void StartManualCalibration()
        {
             // TODO: Open Calibration Dialog
             MessageBox.Show("Manual Calibration coming soon.\nUse the X, Y, W, H controls to align the overlay manually for now.", "Calibration", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnFrameReceived(Bitmap frame)
        {
            if (this.IsDisposed || this.Disposing || !this.IsHandleCreated ||
                _chkOverlay == null || _chkOverlay.IsDisposed || !_chkOverlay.Checked)
            {
                frame.Dispose();
                return;
            }

            Bitmap? ownedFrame = frame;
            try
            {
                var store = CameraManager.Instance.CalibrationStore;
                var config = AppConfiguration.Instance;

                // Stationary camera with registration: rectify the frame into world coordinates.
                if (store.HasRegistration && !config.CameraIsMounted)
                {
                    if (Environment.TickCount64 - _lastOverlayProcessMs < 150)
                    {
                        ownedFrame.Dispose();
                        ownedFrame = null;
                        return;
                    }
                    _lastOverlayProcessMs = Environment.TickCount64;

                    if (!CameraOverlayMapper.TryCreateRectifiedOverlay(
                            ownedFrame, store.Registration!.Homography,
                            out var rectified, out var worldPos, out var worldSize,
                            store.HasIntrinsics ? store.Intrinsics : null))
                    {
                        ownedFrame.Dispose();
                        ownedFrame = null;
                        return;
                    }

                    ownedFrame.Dispose();
                    ownedFrame = null;

                    if (this.IsDisposed || this.Disposing || !this.IsHandleCreated)
                    {
                        rectified.Dispose();
                        return;
                    }

                    try
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            if (this.IsDisposed || this.Disposing || _chkOverlay.IsDisposed)
                            {
                                rectified.Dispose();
                                return;
                            }
                            var wb = GetWorkbench();
                            if (wb != null && !wb.IsDisposed && !wb.Disposing)
                            {
                                var old = wb.OverlayImage;
                                wb.OverlayImage = rectified;
                                wb.OverlayImageOpacity = config.CameraOverlayOpacity;
                                wb.OverlayImagePosition = worldPos;
                                wb.OverlayImageSize = worldSize;
                                wb.OverlayIsRectified = true;
                                wb.Invalidate();
                                old?.Dispose();
                            }
                            else
                            {
                                rectified.Dispose();
                            }
                        }));
                    }
                    catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
                    {
                        rectified.Dispose();
                    }
                    return;
                }

                PointF overlayPos = new PointF(config.CameraOverlayX, config.CameraOverlayY);
                SizeF overlaySize = new SizeF(config.CameraOverlayWidth, config.CameraOverlayHeight);
                Bitmap displayFrame = ownedFrame;

                if (store.HasIntrinsics)
                {
                    if (Environment.TickCount64 - _lastOverlayProcessMs < 100)
                    {
                        ownedFrame.Dispose();
                        ownedFrame = null;
                        return;
                    }
                    _lastOverlayProcessMs = Environment.TickCount64;

                    var intrinsics = store.Intrinsics!;
                    if (intrinsics.CameraMatrix != null && intrinsics.CameraMatrix.Length >= 9 &&
                        intrinsics.CameraMatrix[0] > 0 && intrinsics.CameraMatrix[4] > 0)
                    {
                        float effectiveZ = (store.Offset?.OffsetZ > 0)
                            ? store.Offset.OffsetZ
                            : (float)intrinsics.CalibratedHeightMm;
                        if (config.CameraIsMounted && store.HasOffset && effectiveZ > 0)
                        {
                            var (fovW, fovH, shiftX, shiftY) = CameraCalibrationEngine.ComputeScanGeometry(
                                intrinsics, effectiveZ, ownedFrame.Width, ownedFrame.Height);
                            var headPos = SerialInterface.Instance.MachinePosition;
                            float camX = headPos.X + store.Offset!.OffsetX + shiftX;
                            float camY = headPos.Y + store.Offset.OffsetY + shiftY;
                            overlayPos = new PointF(camX - fovW / 2f, camY - fovH / 2f);
                            overlaySize = new SizeF(fovW, fovH);
                        }

                        var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, ownedFrame.Width, ownedFrame.Height);
                        using var undistorted = CameraManager.Instance.UndistortFrame(ownedFrame);
                        ownedFrame.Dispose();
                        ownedFrame = null;
                        displayFrame = CameraCalibrationEngine.CreateScanFrame(undistorted, scaled, featherFraction: 0f);
                        ownedFrame = displayFrame;
                    }
                }

                if (this.IsDisposed || this.Disposing || !this.IsHandleCreated)
                {
                    ownedFrame.Dispose();
                    ownedFrame = null;
                    return;
                }

                ownedFrame = null; // Ownership passes to the BeginInvoke callback (or catch below).
                try
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        if (this.IsDisposed || this.Disposing || _chkOverlay.IsDisposed)
                        {
                            displayFrame.Dispose();
                            return;
                        }
                        var wb = GetWorkbench();
                        if (wb != null && !wb.IsDisposed && !wb.Disposing)
                        {
                            // Prevent fighting over the same frame if multiple controls are open
                            if (wb.OverlayImage == displayFrame)
                            {
                                return;
                            }

                            var old = wb.OverlayImage;
                            wb.OverlayImage = displayFrame;

                            wb.OverlayImageOpacity = config.CameraOverlayOpacity;
                            wb.OverlayImagePosition = overlayPos;
                            wb.OverlayImageSize = overlaySize;
                            wb.OverlayIsRectified = false;

                            wb.Invalidate();
                            old?.Dispose();
                        }
                        else
                        {
                            displayFrame.Dispose();
                        }
                    }));
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
                {
                    displayFrame.Dispose();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Overlay Update Error: {ex.Message}");
                ownedFrame?.Dispose();
            }
        }
        
        private void UpdateOverlay()
        {
             if (!AppConfiguration.Instance.ShowCameraOverlay)
             {
                 var wb = GetWorkbench();
                 if (wb != null)
                 {
                     var old = wb.OverlayImage;
                     wb.OverlayImage = null;
                     old?.Dispose();
                     wb.Invalidate();
                 }
                 return;
             }
             
             // If config matches UI, do we need to do anything? 
             // FrameReceived handles the image update.
             // This is mostly for opacity/position update which is done inside FrameReceived too?
             // Or if we want to repaint the Last Frame with new params?
             
             // If we have a background image, we can just invalidate.
             var wb2 = GetWorkbench();
             if (wb2 != null)
             {
                 var config = AppConfiguration.Instance;
                 var store = CameraManager.Instance.CalibrationStore;
                 float effZ = (store.Offset?.OffsetZ > 0)
                     ? store.Offset.OffsetZ
                     : (float)(store.Intrinsics?.CalibratedHeightMm ?? 0);
                 bool usingCalibrated = wb2.OverlayIsRectified ||
                     (_chkMounted.Checked && store.HasIntrinsics && store.HasOffset && effZ > 0);
                 wb2.OverlayImageOpacity = config.CameraOverlayOpacity;
                 if (!usingCalibrated)
                 {
                     wb2.OverlayImagePosition = new PointF(config.CameraOverlayX, config.CameraOverlayY);
                     wb2.OverlayImageSize = new SizeF(config.CameraOverlayWidth, config.CameraOverlayHeight);
                 }
                 wb2.Invalidate();
             }
        }

        private void OnCameraStopped()
        {
            if (this.IsDisposed || this.Disposing || !this.IsHandleCreated) return;

            // Clear overlay when camera stops (never block synchronously on Invoke)
            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(OnCameraStopped));
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
                {
                }
                return;
            }

            if (this.IsDisposed || this.Disposing || _btnStartStop.IsDisposed) return;

            _btnStartStop.Text = "Start Camera";
            _btnStartStop.BackColor = Color.LightGreen;

            var wb = GetWorkbench();
            if (wb != null && !wb.IsDisposed && !wb.Disposing)
            {
                var old = wb.OverlayImage;
                wb.OverlayImage = null;
                old?.Dispose();
                wb.Invalidate();
            }
        }

        private WorkbenchControl? GetWorkbench()
        {
            var main = MainForm.ActiveInstance;
            if (main == null) return null;

            if (main.Controls.Find("WorkbenchControl", true).FirstOrDefault() is WorkbenchControl wb &&
                !wb.IsDisposed && !wb.Disposing)
            {
                return wb;
            }
            foreach (Control c in main.Controls)
            {
                if (c is WorkbenchControl w && !w.IsDisposed && !w.Disposing) return w;
            }
            return null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Unsubscribe to preventing 'zombie' controls from stealing/disposing frames
                CameraManager.Instance.FrameReceived -= OnFrameReceived;
                CameraManager.Instance.CameraStopped -= OnCameraStopped;
                SerialInterface.Instance.ConnectionStatusChanged -= _connectionChangedHandler;
                
                // Components dispose (standard)
                if (components != null)
                {
                    components.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        private System.ComponentModel.IContainer? components = null;
    }
}
