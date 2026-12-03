using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Emgu.CV;
using Emgu.CV.Aruco;
using Emgu.CV.Structure;

namespace grbl_burn_em_emulator;

public partial class EmulatorForm : Form
{
    private PictureBox _workArea = null!;
    private TextBox _logBox = null!;
    private Bitmap _bedBitmap = null!;
    private Graphics _bedGraphics = null!;

    private NumericUpDown _nudFovW = null!;
    private NumericUpDown _nudFovH = null!;
    private NumericUpDown _nudCamX = null!;
    private NumericUpDown _nudCamY = null!;
    private NumericUpDown _nudCamZ = null!;
    private NumericUpDown _nudResX = null!;
    private NumericUpDown _nudResY = null!;
    private CheckBox _chkCrosshair = null!;
    private CheckBox _chkDistort = null!;
    private NumericUpDown _nudK1 = null!;
    private NumericUpDown _nudK2 = null!;
    private NumericUpDown _nudNoise = null!;

    private CheckBox _chkCharuco = null!;
    private NumericUpDown _nudBoardX = null!;
    private NumericUpDown _nudBoardY = null!;
    private NumericUpDown _nudBoardSquares = null!;
    private NumericUpDown _nudBoardSize = null!;
    private ComboBox _cmbBoardDict = null!;
    private Button _btnDrawBoard = null!;

    private float _scale = 1.5f;
    private int _bedWidth;
    private int _bedHeight;

    private float _workW = 400f;
    private float _workH = 400f;

    private bool _drawCharuco;
    private float _boardX = 50f, _boardY = 50f;
    private int _lastBoardBx, _lastBoardBy, _lastBoardPx, _lastBoardPy;
    private bool _hasBoard;

    // Dragging the ChArUco board on the bed view.
    private bool _isDraggingBoard;
    private float _boardDragOffsetX, _boardDragOffsetY;
    private const float BoardPositionMax = 400f; // work area size (mm)

    private PointF _panOffset;
    private Point _panStart;
    private bool _isPanning;
    private System.Windows.Forms.Timer? _refreshTimer;
    private Action? _onStateChanged;

    public EmulatorForm()
    {
        InitializeComponent();
        SetupUI();
        InitBed();
        WireEvents();
        StartServers();
    }

    private void InitBed()
    {
        _bedWidth = (int)(_workW * _scale);
        _bedHeight = (int)(_workH * _scale);
        _bedBitmap = new Bitmap(_bedWidth, _bedHeight);
        _bedGraphics = Graphics.FromImage(_bedBitmap);
        _bedGraphics.Clear(Color.Beige);
    }

    private void WireEvents()
    {
        _onStateChanged = () =>
        {
            if (!IsDisposed && !Disposing && _workArea != null && !_workArea.IsDisposed)
                _workArea.Invalidate();
        };
        EmulatorLogic.Instance.LogMessage += OnLog;
        EmulatorLogic.Instance.StateChanged += _onStateChanged;
        EmulatorLogic.Instance.BurnMark += OnBurnMark;
        EmulatorLogic.Instance.WorkAreaWidth = _workW;
        EmulatorLogic.Instance.WorkAreaHeight = _workH;
    }

    private void StartServers()
    {
        TcpServer.Instance.Log += OnLog;
        TcpServer.Instance.Start(2345);

        CameraServer.Instance.CaptureProvider = () =>
        {
            lock (_bedBitmap)
            {
                return VirtualCamera.Instance.Capture(_bedBitmap, _scale);
            }
        };
        CameraServer.Instance.Start(2346);

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 33 };
        _refreshTimer.Tick += (s, e) => _workArea?.Invalidate();
        _refreshTimer.Start();

        LogMessage("Emulator started. Serial:2345 Camera:2346");
    }

    private void LogMessage(string msg)
    {
        if (IsDisposed || Disposing || !IsHandleCreated || _logBox == null || _logBox.IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action<string>(LogMessage), msg); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            return;
        }
        _logBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + " " + msg + "\r\n");
    }

    private void OnLog(string msg)
    {
        if (IsDisposed || Disposing || !IsHandleCreated || _logBox == null || _logBox.IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action<string>(OnLog), msg); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            return;
        }
        _logBox.AppendText(msg + "\r\n");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _refreshTimer?.Stop();
        _refreshTimer?.Dispose();
        _refreshTimer = null;

        EmulatorLogic.Instance.LogMessage -= OnLog;
        if (_onStateChanged != null)
        {
            EmulatorLogic.Instance.StateChanged -= _onStateChanged;
            _onStateChanged = null;
        }
        EmulatorLogic.Instance.BurnMark -= OnBurnMark;
        TcpServer.Instance.Log -= OnLog;
        CameraServer.Instance.CaptureProvider = null;

        TcpServer.Instance.Stop();
        CameraServer.Instance.Stop();

        base.OnFormClosing(e);
    }

    private void OnBurnMark(float x, float y, float power)
    {
        lock (_bedBitmap)
        {
            float sx = x * _scale;
            float sy = _bedHeight - (y * _scale);
            if (sx >= 0 && sx < _bedWidth && sy >= 0 && sy < _bedHeight)
            {
                float intensity = Math.Clamp(power / 1000f, 0f, 1f);
                int alpha = (int)(intensity * 255);
                if (alpha > 5)
                {
                    using var brush = new SolidBrush(Color.FromArgb(alpha, 30, 30, 30));
                    _bedGraphics.FillRectangle(brush, sx - 2, sy - 2, 4, 4);
                }
            }
        }
    }

    private void SetupUI()
    {
        Text = "GRBL Burn Em Emulator";
        Size = new Size(1100, 800);
        MinimumSize = new Size(800, 600);

        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 750
        };
        Controls.Add(mainSplit);

        var leftSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 550
        };
        mainSplit.Panel1.Controls.Add(leftSplit);

        _workArea = new PictureBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Gray,
            SizeMode = PictureBoxSizeMode.Normal,
            Cursor = Cursors.Cross
        };
        _workArea.Paint += WorkAreaPaint;
        _workArea.MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && ModifierKeys == Keys.Control))
            {
                _isPanning = true;
                _panStart = e.Location;
                _workArea.Cursor = Cursors.SizeAll;
                return;
            }

            // Left-drag moves the ChArUco board (when it is enabled).
            if (e.Button == MouseButtons.Left && _drawCharuco)
            {
                var cnc = ScreenToCnc(e.Location);
                _boardDragOffsetX = _boardX - cnc.X;
                _boardDragOffsetY = _boardY - cnc.Y;
                _isDraggingBoard = true;
                _workArea.Capture = true;
                _workArea.Cursor = Cursors.SizeAll;
            }
        };
        _workArea.MouseMove += (s, e) =>
        {
            if (_isPanning)
            {
                _panOffset.X += e.X - _panStart.X;
                _panOffset.Y += e.Y - _panStart.Y;
                _panStart = e.Location;
                _workArea.Invalidate();
                return;
            }

            if (_isDraggingBoard)
            {
                var cnc = ScreenToCnc(e.Location);
                float targetX = Math.Clamp(cnc.X + _boardDragOffsetX, 0, BoardPositionMax);
                float targetY = Math.Clamp(cnc.Y + _boardDragOffsetY, 0, BoardPositionMax);
                // The NUD change handlers update _boardX/_boardY and redraw the board.
                _nudBoardX.Value = (decimal)Math.Round(targetX, 1);
                _nudBoardY.Value = (decimal)Math.Round(targetY, 1);
            }
        };
        _workArea.MouseUp += (s, e) =>
        {
            if (_isPanning)
            {
                _isPanning = false;
                _workArea.Cursor = Cursors.Cross;
                return;
            }

            if (_isDraggingBoard)
            {
                _isDraggingBoard = false;
                _workArea.Capture = false;
                _workArea.Cursor = Cursors.Cross;
            }
        };
        leftSplit.Panel1.Controls.Add(_workArea);

        var logPanel = new Panel { Dock = DockStyle.Fill };
        _logBox = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            ReadOnly = true,
            Font = new Font("Consolas", 9)
        };
        logPanel.Controls.Add(_logBox);

        var btnPanel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 35, FlowDirection = FlowDirection.LeftToRight };
        var btnClear = new Button { Text = "Clear Bed" };
        btnClear.Click += (s, e) => {
            lock (_bedBitmap) _bedGraphics.Clear(Color.Beige);
            _hasBoard = false;
            if (_drawCharuco) DrawCharucoBoard();
            _workArea.Invalidate();
        };
        var btnClearLog = new Button { Text = "Clear Log" };
        btnClearLog.Click += (s, e) => _logBox.Clear();
        var btnHome = new Button { Text = "Home (0,0)" };
        btnHome.Click += (s, e) =>
        {
            EmulatorLogic.Instance.X = 0; EmulatorLogic.Instance.Y = 0; EmulatorLogic.Instance.Z = 0;
            LogMessage("Manual home to 0,0");
        };
        var btnResetPan = new Button { Text = "Reset Pan" };
        btnResetPan.Click += (s, e) => { _panOffset = PointF.Empty; _workArea.Invalidate(); };
        btnPanel.Controls.Add(btnClear);
        btnPanel.Controls.Add(btnClearLog);
        btnPanel.Controls.Add(btnHome);
        btnPanel.Controls.Add(btnResetPan);
        logPanel.Controls.Add(btnPanel);
        leftSplit.Panel2.Controls.Add(logPanel);

        var rightPanel = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        BuildSettingsPanel(rightPanel);
        mainSplit.Panel2.Controls.Add(rightPanel);
    }

    private void BuildSettingsPanel(Panel parent)
    {
        int y = 10;
        var font = new Font("Arial", 9, FontStyle.Bold);

        AddLabel(parent, "Camera Settings", font, ref y);
        (_nudFovW, y) = AddNumeric(parent, "FOV Width (mm):", VirtualCamera.Instance.FovWidth, 10, 500, ref y);
        _nudFovW.ValueChanged += (s, e) => VirtualCamera.Instance.FovWidth = (float)_nudFovW.Value;

        (_nudFovH, y) = AddNumeric(parent, "FOV Height (mm):", VirtualCamera.Instance.FovHeight, 1, 500, ref y);
        _nudFovH.ValueChanged += (s, e) => VirtualCamera.Instance.FovHeight = (float)_nudFovH.Value;

        (_nudCamX, y) = AddNumeric(parent, "Cam Offset X (mm):", VirtualCamera.Instance.OffsetX, -500, 500, ref y);
        _nudCamX.ValueChanged += (s, e) => VirtualCamera.Instance.OffsetX = (float)_nudCamX.Value;

        (_nudCamY, y) = AddNumeric(parent, "Cam Offset Y (mm):", VirtualCamera.Instance.OffsetY, -500, 500, ref y);
        _nudCamY.ValueChanged += (s, e) => VirtualCamera.Instance.OffsetY = (float)_nudCamY.Value;

        (_nudCamZ, y) = AddNumeric(parent, "Cam Height Z (mm):", VirtualCamera.Instance.OffsetZ, 10, 500, ref y);
        _nudCamZ.ValueChanged += (s, e) => VirtualCamera.Instance.OffsetZ = (float)_nudCamZ.Value;

        var cmbRes = new ComboBox { Left = 10, Top = y, Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        cmbRes.Items.AddRange(new[] { "640×480", "800×600", "1024×768", "1280×720", "1280×960", "1920×1080", "2592×1944", "3840×2160" });
        cmbRes.SelectedIndex = 4; // 1280x960 matching VirtualCamera defaults
        cmbRes.SelectedIndexChanged += (s, e) =>
        {
            string? sel = cmbRes.SelectedItem?.ToString();
            if (sel != null)
            {
                var parts = sel.Split('×');
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                {
                    VirtualCamera.Instance.ResX = w;
                    VirtualCamera.Instance.ResY = h;
                    _nudResX.Value = w;
                    _nudResY.Value = h;
                }
            }
        };
        parent.Controls.Add(cmbRes);
        y += 28;

        (_nudResX, y) = AddNumeric(parent, "Custom W:", VirtualCamera.Instance.ResX, 160, 3840, ref y);
        _nudResX.ValueChanged += (s, e) => VirtualCamera.Instance.ResX = (int)_nudResX.Value;

        (_nudResY, y) = AddNumeric(parent, "Custom H:", VirtualCamera.Instance.ResY, 120, 2160, ref y);
        _nudResY.ValueChanged += (s, e) => VirtualCamera.Instance.ResY = (int)_nudResY.Value;

        y += 5;
        _chkCrosshair = new CheckBox { Text = "Draw crosshair", Checked = true, Left = 10, Top = y, Width = 200 };
        _chkCrosshair.CheckedChanged += (s, e) => VirtualCamera.Instance.DrawCrosshair = _chkCrosshair.Checked;
        parent.Controls.Add(_chkCrosshair);
        y += 25;

        AddLabel(parent, "Distortion", font, ref y);
        _chkDistort = new CheckBox { Text = "Simulate lens distortion", Left = 10, Top = y, Width = 200 };
        _chkDistort.CheckedChanged += (s, e) => VirtualCamera.Instance.SimulateDistortion = _chkDistort.Checked;
        parent.Controls.Add(_chkDistort);
        y += 25;

        (_nudK1, y) = AddNumeric(parent, "k1:", 0, -0.5m, 0.5m, 4, ref y);
        _nudK1.ValueChanged += (s, e) => VirtualCamera.Instance.DistortionK1 = (float)_nudK1.Value;

        (_nudK2, y) = AddNumeric(parent, "k2:", 0, -0.5m, 0.5m, 4, ref y);
        _nudK2.ValueChanged += (s, e) => VirtualCamera.Instance.DistortionK2 = (float)_nudK2.Value;

        (_nudNoise, y) = AddNumeric(parent, "Noise:", VirtualCamera.Instance.NoiseLevel, 0, 50, ref y);
        _nudNoise.ValueChanged += (s, e) => VirtualCamera.Instance.NoiseLevel = (float)_nudNoise.Value;

        y += 10;
        AddLabel(parent, "ChArUco Board", font, ref y);
        _chkCharuco = new CheckBox { Text = "Draw ChArUco board on bed", Left = 10, Top = y, Width = 200 };
        _chkCharuco.CheckedChanged += (s, e) =>
        {
            _drawCharuco = _chkCharuco.Checked;
            if (_drawCharuco)
                DrawCharucoBoard();
            else if (_hasBoard)
            {
                lock (_bedBitmap)
                {
                    using var g = Graphics.FromImage(_bedBitmap);
                    using var clearBrush = new SolidBrush(Color.Beige);
                    g.FillRectangle(clearBrush, _lastBoardBx, _lastBoardBy, _lastBoardPx, _lastBoardPy);
                }
                _hasBoard = false;
                _workArea.Invalidate();
            }
        };
        parent.Controls.Add(_chkCharuco);
        y += 25;

        _cmbBoardDict = new ComboBox { Left = 10, Top = y, Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbBoardDict.Items.AddRange(ArUcoDictNames);
        _cmbBoardDict.SelectedIndex = 0;
        _cmbBoardDict.SelectedIndexChanged += (s, e) => { if (_drawCharuco) DrawCharucoBoard(); };
        parent.Controls.Add(_cmbBoardDict);
        y += 28;

        (_nudBoardSquares, y) = AddNumeric(parent, "Squares:", 5, 3, 10, 0, ref y);
        (_nudBoardSize, y) = AddNumeric(parent, "Board size (mm):", 100, 30, 500, ref y);
        var lblBoardDims = new Label { Left = 10, Top = y, Width = 260, AutoSize = true, ForeColor = Color.DarkBlue };
        void UpdateBoardDimsLabel()
        {
            int sq = (int)_nudBoardSquares.Value;
            float sz = (float)_nudBoardSize.Value;
            float sqLen = sz / sq;
            float mkLen = sqLen * 0.7f;
            lblBoardDims.Text = $"App Board Setup: {sq}×{sq}, Square {sqLen:F1} mm, Marker {mkLen:F1} mm";
        }
        UpdateBoardDimsLabel();
        parent.Controls.Add(lblBoardDims);
        y += 22;
        _nudBoardSquares.ValueChanged += (s, e) => { UpdateBoardDimsLabel(); if (_drawCharuco) DrawCharucoBoard(); };
        _nudBoardSize.ValueChanged += (s, e) => { UpdateBoardDimsLabel(); if (_drawCharuco) DrawCharucoBoard(); };
        (_nudBoardX, y) = AddNumeric(parent, "Board X (mm):", 50, 0, 400, ref y);
        _nudBoardX.ValueChanged += (s, e) => { _boardX = (float)_nudBoardX.Value; if (_drawCharuco) DrawCharucoBoard(); };
        (_nudBoardY, y) = AddNumeric(parent, "Board Y (mm):", 50, 0, 400, ref y);
        _nudBoardY.ValueChanged += (s, e) => { _boardY = (float)_nudBoardY.Value; if (_drawCharuco) DrawCharucoBoard(); };

        _btnDrawBoard = new Button { Text = "Redraw Board", Left = 10, Top = y, Width = 200 };
        _btnDrawBoard.Click += (s, e) => { if (_drawCharuco) DrawCharucoBoard(); };
        parent.Controls.Add(_btnDrawBoard);
        y += 25;

        var lblBoardHint = new Label
        {
            Text = "Tip: drag on the bed view to position the board",
            Left = 10, Top = y, Width = 250, AutoSize = true, ForeColor = Color.Gray
        };
        parent.Controls.Add(lblBoardHint);
        y += 22;

        y += 10;
        AddLabel(parent, "Jog Controls", font, ref y);
        BuildJogControls(parent, ref y);
    }

    private void BuildJogControls(Panel parent, ref int y)
    {
        var jogTable = new TableLayoutPanel { Left = 10, Top = y, Width = 260, Height = 150, ColumnCount = 3, RowCount = 3 };
        jogTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        jogTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        jogTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        jogTable.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        jogTable.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
        jogTable.RowStyles.Add(new RowStyle(SizeType.Percent, 33));

        var stepNud = new NumericUpDown { Minimum = 0.1m, Maximum = 100, Value = 10, DecimalPlaces = 1, Width = 60, Dock = DockStyle.Fill };
        var feedNud = new NumericUpDown { Minimum = 100, Maximum = 10000, Value = 1000, DecimalPlaces = 0, Width = 70, Dock = DockStyle.Fill };

        Action<float, float> jog = (dx, dy) =>
        {
            float step = (float)stepNud.Value;
            float feed = (float)feedNud.Value;
            string cmd = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"$J=G91 X{dx * step} Y{dy * step} F{feed}");
            EmulatorLogic.Instance.ParseLine(cmd);
        };

        jogTable.Controls.Add(CreateJogBtn("↖", -1, 1, jog), 0, 0);
        jogTable.Controls.Add(CreateJogBtn("↑", 0, 1, jog), 1, 0);
        jogTable.Controls.Add(CreateJogBtn("↗", 1, 1, jog), 2, 0);
        jogTable.Controls.Add(CreateJogBtn("←", -1, 0, jog), 0, 1);
        jogTable.Controls.Add(new Label { Text = "JOG", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill }, 1, 1);
        jogTable.Controls.Add(CreateJogBtn("→", 1, 0, jog), 2, 1);
        jogTable.Controls.Add(CreateJogBtn("↙", -1, -1, jog), 0, 2);
        jogTable.Controls.Add(CreateJogBtn("↓", 0, -1, jog), 1, 2);
        jogTable.Controls.Add(CreateJogBtn("↘", 1, -1, jog), 2, 2);

        parent.Controls.Add(jogTable);
        y += 160;

        var pnlParams = new FlowLayoutPanel { Left = 10, Top = y, Width = 260, Height = 30, FlowDirection = FlowDirection.LeftToRight };
        pnlParams.Controls.Add(new Label { Text = "Step:", AutoSize = true });
        pnlParams.Controls.Add(stepNud);
        pnlParams.Controls.Add(new Label { Text = "Feed:", AutoSize = true });
        pnlParams.Controls.Add(feedNud);
        parent.Controls.Add(pnlParams);
        y += 40;
    }

    private static Button CreateJogBtn(string text, float dx, float dy, Action<float, float> jog)
    {
        var btn = new Button { Text = text, Dock = DockStyle.Fill, Font = new Font("Arial", 11, FontStyle.Bold) };
        btn.Click += (s, e) => jog(dx, dy);
        return btn;
    }

    private static void AddLabel(Panel parent, string text, Font font, ref int y)
    {
        var lbl = new Label { Text = text, Font = font, Left = 10, Top = y, Width = 250, AutoSize = true };
        parent.Controls.Add(lbl);
        y += 22;
    }

    private static (NumericUpDown, int) AddNumeric(Panel parent, string label, float value, float min, float max, ref int y)
    {
        var lbl = new Label { Text = label, Left = 10, Top = y, Width = 150, AutoSize = true };
        parent.Controls.Add(lbl);
        var nud = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)value, DecimalPlaces = 1, Left = 160, Top = y, Width = 100 };
        parent.Controls.Add(nud);
        y += 25;
        return (nud, y);
    }

    private static (NumericUpDown, int) AddNumeric(Panel parent, string label, decimal value, decimal min, decimal max, int decimals, ref int y)
    {
        var lbl = new Label { Text = label, Left = 10, Top = y, Width = 150, AutoSize = true };
        parent.Controls.Add(lbl);
        var nud = new NumericUpDown { Minimum = min, Maximum = max, Value = value, DecimalPlaces = decimals, Left = 160, Top = y, Width = 100 };
        parent.Controls.Add(nud);
        y += 25;
        return (nud, y);
    }

    private void DrawCharucoBoard()
    {
        var rect = EmulatorBoardRenderer.DrawBoard(
            _bedBitmap, _scale, _boardX, _boardY,
            (int)_nudBoardSquares.Value, (float)_nudBoardSize.Value,
            GetSelectedDictionary(),
            _hasBoard ? new Rectangle(_lastBoardBx, _lastBoardBy, _lastBoardPx, _lastBoardPy) : null);

        _lastBoardBx = rect.X;
        _lastBoardBy = rect.Y;
        _lastBoardPx = rect.Width;
        _lastBoardPy = rect.Height;
        _hasBoard = true;

        _workArea.Invalidate();
    }

    /// <summary>
    /// Converts a work-area view position to CNC coordinates (mm), accounting for the
    /// current pan offset. Used to position the ChArUco board by dragging.
    /// </summary>
    private PointF ScreenToCnc(Point mouse)
    {
        float bedPx = mouse.X - _panOffset.X;
        float bedPy = mouse.Y - _panOffset.Y;
        return EmulatorBoardRenderer.BedPixelToCnc(new PointF(bedPx, bedPy), _scale, _bedHeight);
    }

    private Dictionary GetSelectedDictionary()
    {
        string? name = _cmbBoardDict?.SelectedItem?.ToString();
        return name switch
        {
            "DICT_4X4_50" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50),
            "DICT_4X4_100" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_100),
            "DICT_4X4_250" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_250),
            "DICT_4X4_1000" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_1000),
            "DICT_5X5_50" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict5X5_50),
            "DICT_5X5_100" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict5X5_100),
            "DICT_5X5_250" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict5X5_250),
            "DICT_5X5_1000" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict5X5_1000),
            "DICT_6X6_50" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict6X6_50),
            "DICT_6X6_100" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict6X6_100),
            "DICT_6X6_250" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict6X6_250),
            "DICT_6X6_1000" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict6X6_1000),
            "DICT_7X7_50" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict7X7_50),
            "DICT_7X7_100" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict7X7_100),
            "DICT_7X7_250" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict7X7_250),
            "DICT_7X7_1000" => new Dictionary(Dictionary.PredefinedDictionaryName.Dict7X7_1000),
            _ => new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50)
        };
    }

    private static readonly string[] ArUcoDictNames =
    {
        "DICT_4X4_50", "DICT_4X4_100", "DICT_4X4_250", "DICT_4X4_1000",
        "DICT_5X5_50", "DICT_5X5_100", "DICT_5X5_250", "DICT_5X5_1000",
        "DICT_6X6_50", "DICT_6X6_100", "DICT_6X6_250", "DICT_6X6_1000",
        "DICT_7X7_50", "DICT_7X7_100", "DICT_7X7_250", "DICT_7X7_1000"
    };

    private void WorkAreaPaint(object? sender, PaintEventArgs e)
    {
        var state = e.Graphics.Save();
        e.Graphics.TranslateTransform(_panOffset.X, _panOffset.Y);

        lock (_bedBitmap)
        {
            e.Graphics.DrawImage(_bedBitmap, 0, 0);
        }

        float lx = EmulatorLogic.Instance.X * _scale;
        float ly = _bedHeight - (EmulatorLogic.Instance.Y * _scale);

        e.Graphics.DrawLine(Pens.Red, lx - 15, ly, lx + 15, ly);
        e.Graphics.DrawLine(Pens.Red, lx, ly - 15, lx, ly + 15);

        var logic = EmulatorLogic.Instance;
        e.Graphics.DrawString($"Pos: {logic.X:F1}, {logic.Y:F1}   State: {logic.State}   Laser: {(logic.IsLaserOn ? "ON" : "OFF")}   S={logic.SpindleSpeed:F0}",
            SystemFonts.DefaultFont, Brushes.White, 10, 10);

        float camX = lx + VirtualCamera.Instance.OffsetX * _scale;
        float camY = ly - VirtualCamera.Instance.OffsetY * _scale;
        float camW = VirtualCamera.Instance.FovWidth * _scale;
        float camH = VirtualCamera.Instance.FovHeight * _scale;
        e.Graphics.DrawRectangle(Pens.Lime, camX - camW / 2, camY - camH / 2, camW, camH);

        e.Graphics.Restore(state);
    }

    private void InitializeComponent()
    {
        SuspendLayout();
        Name = "EmulatorForm";
        ResumeLayout(false);
    }
}
