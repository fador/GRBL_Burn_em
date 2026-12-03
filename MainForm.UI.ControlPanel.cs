using grbl_burn_em.Data;
using grbl_burn_em.Data.Generators;

namespace grbl_burn_em;

public partial class MainForm
{
    // Enables controls that need a live machine connection. Set once they exist.
    private Action<bool>? _setMachineControlsEnabled;

    private static Panel CreateControlDivider()
    {
        return new Panel
        {
            Height = 1,
            Width = 245,
            BackColor = SystemColors.ControlDark,
            Margin = new Padding(0, 8, 0, 8)
        };
    }

    private void InitializeControlPanel()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(8, 6, 8, 6)
        };

        var lblDevice = new Label { Text = "Device Profile:", AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        var cbDevices = new ComboBox { Width = 245, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 0, 0, 6) };

        Action refreshDevices = () =>
        {
            cbDevices.Items.Clear();
            foreach (var profile in AppConfiguration.Instance.MachineProfiles)
            {
                cbDevices.Items.Add(profile.Name);
            }
            int idx = AppConfiguration.Instance.MachineProfiles.FindIndex(p => p.Id == AppConfiguration.Instance.ActiveProfileId);
            if (idx >= 0) cbDevices.SelectedIndex = idx;
        };
        refreshDevices();
        _refreshDeviceProfiles = refreshDevices;

        cbDevices.SelectedIndexChanged += (s, e) =>
        {
            if (cbDevices.SelectedIndex >= 0)
            {
                var targetId = AppConfiguration.Instance.MachineProfiles[cbDevices.SelectedIndex].Id;
                if (targetId != AppConfiguration.Instance.ActiveProfileId)
                {
                    AppConfiguration.Instance.ActiveProfileId = targetId;
                    AppConfiguration.Instance.Save();
                    if (SerialInterface.Instance.IsConnected)
                    {
                        SerialInterface.Instance.Disconnect();
                    }
                    if (_workbench != null) _workbench.Invalidate();
                }
            }
        };

        flow.Controls.Add(lblDevice);
        flow.Controls.Add(cbDevices);

        var btnConnect = new Button { Text = "Connect", Width = 245, Height = 30, Margin = new Padding(0, 0, 0, 2) };

        btnConnect.Click += (s, e) =>
        {
            if (SerialInterface.Instance.IsConnected)
            {
                SerialInterface.Instance.Disconnect();
            }
            else
            {
                string port = AppConfiguration.Instance.ActiveProfile.PortName;
                int baud = AppConfiguration.Instance.ActiveProfile.BaudRate;
                if (string.IsNullOrEmpty(port))
                {
                    MessageBox.Show("Please select a COM port in Options.", "Configuration Missing");
                    return;
                }
                try
                {
                    SerialInterface.Instance.Connect(port, baud);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Connection failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        };

        SerialInterface.Instance.ConnectionStatusChanged += (connected) =>
        {
            if (btnConnect.IsDisposed || btnConnect.Disposing || !btnConnect.IsHandleCreated) return;
            btnConnect.BeginInvoke(() =>
            {
                if (btnConnect.IsDisposed) return;
                if (connected)
                {
                    btnConnect.Text = "Disconnect";
                    btnConnect.BackColor = Color.Salmon;
                    _lblStatusConnection.Text = "Connected";
                    _lblStatusConnection.ForeColor = Color.Green;
                }
                else
                {
                    btnConnect.Text = "Connect";
                    btnConnect.BackColor = SystemColors.Control;
                    _lblStatusConnection.Text = "Disconnected";
                    _lblStatusConnection.ForeColor = Color.Red;
                }
                _setMachineControlsEnabled?.Invoke(connected);
            });
        };

        SerialInterface.Instance.LineReceived += (line) =>
        {
            if (line.StartsWith("$130="))
            {
                if (float.TryParse(line.Substring(5), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out float xMax))
                {
                    if (xMax > 0)
                    {
                        AppConfiguration.Instance.ActiveProfile.WorkAreaWidth = xMax;
                        AppConfiguration.Instance.Save();
                        if (_workbench != null && !_workbench.IsDisposed && _workbench.IsHandleCreated)
                            _workbench.BeginInvoke(() => _workbench.Invalidate());
                    }
                }
            }
            else if (line.StartsWith("$131="))
            {
                if (float.TryParse(line.Substring(5), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out float yMax))
                {
                    if (yMax > 0)
                    {
                        AppConfiguration.Instance.ActiveProfile.WorkAreaHeight = yMax;
                        AppConfiguration.Instance.Save();
                        if (_workbench != null && !_workbench.IsDisposed && _workbench.IsHandleCreated)
                            _workbench.BeginInvoke(() => _workbench.Invalidate());
                    }
                }
            }
        };

        SerialInterface.Instance.StatusReceived += (state, pos) =>
        {
            if (_statusStrip.IsDisposed || _statusStrip.Disposing || !_statusStrip.IsHandleCreated) return;
            _statusStrip.BeginInvoke(() =>
            {
                if (_statusStrip.IsDisposed) return;
                _lblStatusState.Text = $"State: {state}";
                _lblStatusPos.Text = $"Pos: {pos.X:F3}, {pos.Y:F3}";
                _workbench.LaserPosition = pos;
            });
        };

        if (_workbench != null)
        {
            _workbench.MousePositionChanged += (pos) =>
            {
                if (this.IsDisposed || this.Disposing || !this.IsHandleCreated) return;
                this.BeginInvoke(() => { if (!this.IsDisposed) _lblMousePos.Text = $"Mouse: {pos.X:F2}, {pos.Y:F2}"; });
            };
        }

        var btnPause = new Button { Text = "Pause", Width = 119, Height = 30, BackColor = Color.Khaki, Margin = new Padding(0, 0, 7, 0) };

        _jobRunner.ProgressChanged += (curr, total) =>
        {
            if (_statusStrip.IsDisposed || _statusStrip.Disposing || !_statusStrip.IsHandleCreated) return;
            _statusStrip.BeginInvoke(() =>
            {
                if (_statusStrip.IsDisposed) return;
                _progressBar.Visible = true;
                _progressBar.Maximum = Math.Max(1, total);
                _progressBar.Value = Math.Clamp(curr, 0, _progressBar.Maximum);
            });
        };

        _jobRunner.JobCompleted += () =>
        {
            if (_statusStrip.IsDisposed || _statusStrip.Disposing || !_statusStrip.IsHandleCreated) return;
            _statusStrip.BeginInvoke(() =>
            {
                if (_statusStrip.IsDisposed) return;
                _progressBar.Visible = false;
                if (!btnPause.IsDisposed) btnPause.Text = "Pause";
                MessageBox.Show("Job Completed!", "Info", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        };

        _jobRunner.JobFailed += (msg) =>
        {
            if (_statusStrip.IsDisposed || _statusStrip.Disposing || !_statusStrip.IsHandleCreated) return;
            _statusStrip.BeginInvoke(() =>
            {
                if (_statusStrip.IsDisposed) return;
                _progressBar.Visible = false;
                if (!btnPause.IsDisposed) btnPause.Text = "Pause";
                MessageBox.Show($"Job failed: {msg}", "Job Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            });
        };

        _jobRunner.JobStopped += () =>
        {
            if (_statusStrip.IsDisposed || _statusStrip.Disposing || !_statusStrip.IsHandleCreated) return;
            _statusStrip.BeginInvoke(() =>
            {
                if (_statusStrip.IsDisposed) return;
                _progressBar.Visible = false;
                if (!btnPause.IsDisposed) btnPause.Text = "Pause";
            });
        };

        var btnStart = new Button { Text = "Start", Width = 245, Height = 32, BackColor = Color.LightGreen, Font = new Font(this.Font, FontStyle.Bold), Margin = new Padding(0, 0, 0, 5) };
        btnStart.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected)
            {
                MessageBox.Show("Not connected.", "Error");
                return;
            }

            var generator = GetActiveGenerator();
            var objects = ProjectState.Instance.Objects.ToList();

            if (!CheckSafetyBounds(objects)) return;

            var lines = generator.Generate(objects);
            btnPause.Text = "Pause";
            _jobRunner.Start(lines);
        };

        var btnStop = new Button { Text = "STOP", Width = 119, Height = 30, BackColor = Color.Crimson, ForeColor = Color.White, Font = new Font(this.Font, FontStyle.Bold), Margin = new Padding(0) };
        btnStop.Click += (s, e) =>
        {
            _jobRunner.Stop();
            btnPause.Text = "Pause";
        };

        btnPause.Click += (s, e) =>
        {
            if (!_jobRunner.IsRunning) return;
            if (_jobRunner.IsPaused)
            {
                _jobRunner.Resume();
                btnPause.Text = "Pause";
            }
            else
            {
                _jobRunner.Pause();
                btnPause.Text = "Resume";
            }
        };

        flow.Controls.Add(btnConnect);
        flow.Controls.Add(CreateControlDivider());

        var flowGen = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        var btnGenerate = new Button { Text = "Save G-Code", Width = 119, Height = 28, BackColor = Color.LightSteelBlue, Margin = new Padding(0, 0, 7, 0) };
        btnGenerate.Click += (s, e) => GenerateGCode();

        var btnPreview = new Button { Text = "Preview", Width = 119, Height = 28, BackColor = Color.LightYellow, Margin = new Padding(0) };
        btnPreview.Click += (s, e) => ShowPreview();

        flowGen.Controls.Add(btnGenerate);
        flowGen.Controls.Add(btnPreview);
        flow.Controls.Add(flowGen);

        flow.Controls.Add(CreateControlDivider());

        flow.Controls.Add(btnStart);

        var flowRunCtrl = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        flowRunCtrl.Controls.Add(btnPause);
        flowRunCtrl.Controls.Add(btnStop);
        flow.Controls.Add(flowRunCtrl);

        flow.Controls.Add(CreateControlDivider());

        var chkSnap = new CheckBox { Text = "Snap to Grid", AutoSize = true, Margin = new Padding(0) };
        chkSnap.CheckedChanged += (s, e) => { if (_workbench != null) _workbench.IsSnappingEnabled = chkSnap.Checked; };
        flow.Controls.Add(chkSnap);

        flow.Controls.Add(CreateControlDivider());

        // Alignment / Marking group using auto-sized TableLayoutPanel so controls never clip at any DPI
        var grpFraming = new GroupBox
        {
            Text = "Alignment / Marking",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(245, 0),
            Padding = new Padding(8, 6, 8, 8),
            Margin = new Padding(0)
        };

        var framingLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 5
        };
        framingLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        framingLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        var lblPwr = new Label { Text = "Power (%):", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(0, 2, 0, 2) };
        var lblSpd = new Label { Text = "Speed:", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Margin = new Padding(4, 2, 0, 2) };
        var numFramePower = new NumericUpDown { Minimum = 0, Maximum = 100, Value = (decimal)AppConfiguration.Instance.FramingPower, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 6) };
        var numFrameSpeed = new NumericUpDown { Minimum = 100, Maximum = 10000, Value = (decimal)AppConfiguration.Instance.FramingSpeed, Increment = 100, Dock = DockStyle.Fill, Margin = new Padding(4, 0, 0, 6) };

        var btnFrame = new Button { Text = "Frame All Bounds", Height = 26, BackColor = Color.LightYellow, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 3) };
        var btnOutline = new Button { Text = "Outline Objects", Height = 26, BackColor = Color.LightCyan, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 3) };
        var btnMark = new Button { Text = "Mark Centers (X)", Height = 26, BackColor = Color.LightCyan, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };

        btnFrame.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected)
            {
                MessageBox.Show("Not connected.", "Error");
                return;
            }
            AppConfiguration.Instance.FramingPower = (float)numFramePower.Value;
            AppConfiguration.Instance.FramingSpeed = (float)numFrameSpeed.Value;
            AppConfiguration.Instance.Save();

            var objects = ProjectState.Instance.Objects.ToList();
            if (!CheckSafetyBounds(objects)) return;

            var gen = new GrblGenerator();
            var lines = gen.GenerateFraming(objects, AppConfiguration.Instance.FramingPower, AppConfiguration.Instance.FramingSpeed);

            _jobRunner.Start(lines);
        };

        btnOutline.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected)
            {
                MessageBox.Show("Not connected.", "Error");
                return;
            }
            AppConfiguration.Instance.FramingPower = (float)numFramePower.Value;
            AppConfiguration.Instance.FramingSpeed = (float)numFrameSpeed.Value;
            AppConfiguration.Instance.Save();

            var gen = new GrblGenerator();
            var objects = ProjectState.Instance.SelectedObjects.Any() ? ProjectState.Instance.SelectedObjects : ProjectState.Instance.Objects.ToList();
            if (!CheckSafetyBounds(objects)) return;

            var lines = gen.GenerateObjectOutlines(objects, AppConfiguration.Instance.FramingPower, AppConfiguration.Instance.FramingSpeed);
            _jobRunner.Start(lines);
        };

        btnMark.Click += (s, e) =>
        {
            if (!SerialInterface.Instance.IsConnected)
            {
                MessageBox.Show("Not connected.", "Error");
                return;
            }
            AppConfiguration.Instance.FramingPower = (float)numFramePower.Value;
            AppConfiguration.Instance.FramingSpeed = (float)numFrameSpeed.Value;
            AppConfiguration.Instance.Save();

            var gen = new GrblGenerator();
            var objects = ProjectState.Instance.SelectedObjects.Any() ? ProjectState.Instance.SelectedObjects : ProjectState.Instance.Objects.ToList();
            if (!CheckSafetyBounds(objects)) return;

            var lines = gen.GenerateCenterMarks(objects, AppConfiguration.Instance.FramingPower, AppConfiguration.Instance.FramingSpeed);
            _jobRunner.Start(lines);
        };

        framingLayout.Controls.Add(lblPwr, 0, 0);
        framingLayout.Controls.Add(lblSpd, 1, 0);
        framingLayout.Controls.Add(numFramePower, 0, 1);
        framingLayout.Controls.Add(numFrameSpeed, 1, 1);
        framingLayout.Controls.Add(btnFrame, 0, 2);
        framingLayout.SetColumnSpan(btnFrame, 2);
        framingLayout.Controls.Add(btnOutline, 0, 3);
        framingLayout.SetColumnSpan(btnOutline, 2);
        framingLayout.Controls.Add(btnMark, 0, 4);
        framingLayout.SetColumnSpan(btnMark, 2);

        grpFraming.Controls.Add(framingLayout);
        flow.Controls.Add(grpFraming);

        // Stop stays enabled: it must always work. Disabled buttons drop
        // their colour so they don't look clickable.
        var machineButtons = new[] { btnStart, btnPause, btnFrame, btnOutline, btnMark };
        var machineColors = machineButtons.ToDictionary(b => b, b => b.BackColor);
        _setMachineControlsEnabled = connected =>
        {
            foreach (var b in machineButtons)
            {
                b.Enabled = connected;
                b.BackColor = connected ? machineColors[b] : SystemColors.Control;
            }
        };
        _setMachineControlsEnabled(SerialInterface.Instance.IsConnected);

        if (_workbench != null) _workbench.Invalidate();
        if (_controlPanel != null) _controlPanel.Controls.Add(flow);
    }
}
