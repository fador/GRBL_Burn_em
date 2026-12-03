/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using grbl_burn_em.Controls;
using grbl_burn_em.Data;
using grbl_burn_em.Tools;
using grbl_burn_em.Data.Commands;
using grbl_burn_em.Data.Generators;

namespace grbl_burn_em;

public partial class MainForm : Form
{
    private static MainForm? _instance;
    public static MainForm Instance => _instance ??= new MainForm();
    public static MainForm? ActiveInstance =>
        (_instance != null && !_instance.IsDisposed && !_instance.Disposing)
            ? _instance
            : Application.OpenForms.OfType<MainForm>().FirstOrDefault(f => !f.IsDisposed && !f.Disposing);

    private WorkbenchControl _workbench = null!;
    private TabControl _rightTabControl = null!;
    private DataGridView _objectList = null!;
    private DataGridView _layerList = null!;
    private FlowLayoutPanel _layerPanel = null!;
    private FlowLayoutPanel _toolsPanel = null!;
    private GroupBox _controlPanel = null!;
    private TableLayoutPanel _topToolbarPanel = null!;

    private bool _isUpdatingSelection = false;
    private bool _isUpdatingUI = false;

    private JobRunner _jobRunner = new JobRunner();
    private StatusStrip _statusStrip = null!;
    private ToolStripStatusLabel _lblStatusConnection = null!;
    private ToolStripStatusLabel _lblStatusState = null!;
    private ToolStripStatusLabel _lblStatusPos = null!;
    private ToolStripProgressBar _progressBar = null!;
    
    // Top Toolbar & Status Controls
    private ToolStripStatusLabel _lblMousePos = null!;
    private ToolStrip? _tsTextRow;
    private ToolStrip? _tsPathRow;
    private Action? _refreshDeviceProfiles;
    private NumericUpDown _nudPosX = null!;
    private NumericUpDown _nudPosY = null!;
    private NumericUpDown _nudSizeW = null!;
    private NumericUpDown _nudSizeH = null!;
    private NumericUpDown _nudRotation = null!;
    private ToolStripLabel _lblLayerInfo = null!;
    
    // Logging Optimization
    private System.Collections.Concurrent.ConcurrentQueue<string> _logBuffer = new System.Collections.Concurrent.ConcurrentQueue<string>();
    private System.Windows.Forms.Timer _logTimer = null!;
    
    // Text Toolbar Controls
    private ToolStripTextBox _txtContent = null!;
    private ToolStripComboBox _cmbFont = null!;
    private NumericUpDown _nudFontSize = null!;
    private ToolStripButton _btnBold = null!;
    private ToolStripButton _btnItalic = null!;

    // Row 4 Controls
    private TrackBar _trkPathOffset = null!;
    private NumericUpDown _nudVerticalOffset = null!;
    private CheckBox _chkReversePath = null!;
    private CheckBox _chkUpsideDown = null!;
    private ToolStripComboBox _cmbWarpMethod = null!;
    private ToolTip _toolTip = new ToolTip();

    // Plugin Support
    private ContextMenuStrip _contextMenu = null!;
    private List<(string Name, Action<LaserObject> Action)> _pluginContextActions = new();
    private List<IGCodeGenerator> _gcodeGenerators = new();

    // Owned child forms & singleton subscriptions
    private Forms.CameraSettingsForm? _cameraSettingsForm;
    private Action<string>? _onSerialLineReceivedLog;
    private Action<string>? _onSerialLineSentLog;
    private Action<int, int>? _onSerialBufferLimits;
    private Action<bool>? _onSerialConnectionChanged;
    private Action<string>? _onSerialLineReceivedLimits;
    private Action<string, PointF>? _onSerialStatusReceived;
    private System.ComponentModel.PropertyChangedEventHandler? _onProjectPropertyChanged;

    public MainForm()
    {
        InitializeComponent();
        SetupCustomLayout();
    }

    private static void SafeBeginInvoke(Control? control, Action action)
    {
        if (control == null || control.IsDisposed || control.Disposing || !control.IsHandleCreated) return;
        try
        {
            control.BeginInvoke(action);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private void UnsubscribeSingletonEvents()
    {
        if (_onSerialLineReceivedLog != null)
        {
            SerialInterface.Instance.LineReceived -= _onSerialLineReceivedLog;
            _onSerialLineReceivedLog = null;
        }
        if (_onSerialLineSentLog != null)
        {
            SerialInterface.Instance.LineSent -= _onSerialLineSentLog;
            _onSerialLineSentLog = null;
        }
        if (_onSerialBufferLimits != null)
        {
            SerialInterface.Instance.BufferLimitsReceived -= _onSerialBufferLimits;
            _onSerialBufferLimits = null;
        }
        if (_onSerialConnectionChanged != null)
        {
            SerialInterface.Instance.ConnectionStatusChanged -= _onSerialConnectionChanged;
            _onSerialConnectionChanged = null;
        }
        if (_onSerialLineReceivedLimits != null)
        {
            SerialInterface.Instance.LineReceived -= _onSerialLineReceivedLimits;
            _onSerialLineReceivedLimits = null;
        }
        if (_onSerialStatusReceived != null)
        {
            SerialInterface.Instance.StatusReceived -= _onSerialStatusReceived;
            _onSerialStatusReceived = null;
        }
        if (_onProjectPropertyChanged != null)
        {
            ProjectState.Instance.PropertyChanged -= _onProjectPropertyChanged;
            _onProjectPropertyChanged = null;
        }
    }

    private void CloseAndDisposeCameraSettingsForm()
    {
        var frm = _cameraSettingsForm;
        _cameraSettingsForm = null;
        if (frm != null && !frm.IsDisposed)
        {
            try { frm.ForceClose(); } catch { }
            try { frm.Dispose(); } catch { }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Laser safety: never leave the machine running unattended on exit.
        if (_jobRunner.IsRunning)
        {
            var result = MessageBox.Show(
                "A job is still running on the machine.\n\n" +
                "Stop the job and disconnect before exiting?",
                "Job in Progress", MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
            if (result == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (result == DialogResult.Yes)
            {
                _jobRunner.Stop();
            }
        }

        UnsubscribeSingletonEvents();
        CloseAndDisposeCameraSettingsForm();
        _logTimer?.Stop();
        _logTimer?.Dispose();
        _toolTip?.Dispose();

        SerialInterface.Instance.Disconnect();
        try { CameraManager.Instance.StopCamera(); } catch { }

        try
        {
             // Save View Settings
             AppConfiguration.Instance.LastPanX = _workbench.PanOffset.X;
             AppConfiguration.Instance.LastPanY = _workbench.PanOffset.Y;
             AppConfiguration.Instance.LastZoom = _workbench.Zoom;
             
             // Save Window State
             if (WindowState == FormWindowState.Normal)
             {
                 AppConfiguration.Instance.WindowX = Location.X;
                 AppConfiguration.Instance.WindowY = Location.Y;
                 AppConfiguration.Instance.WindowWidth = Size.Width;
                 AppConfiguration.Instance.WindowHeight = Size.Height;
                 AppConfiguration.Instance.WindowState = (int)FormWindowState.Normal;
             }
             else
             {
                 AppConfiguration.Instance.WindowState = (int)WindowState;
                 if (WindowState == FormWindowState.Maximized)
                 {
                     AppConfiguration.Instance.WindowX = RestoreBounds.X;
                     AppConfiguration.Instance.WindowY = RestoreBounds.Y;
                     AppConfiguration.Instance.WindowWidth = RestoreBounds.Width;
                     AppConfiguration.Instance.WindowHeight = RestoreBounds.Height;
                 }
             }
             
             AppConfiguration.Instance.Save();
        }
        catch(Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error saving config: {ex.Message}");
        }

        base.OnFormClosing(e);
    }
}
