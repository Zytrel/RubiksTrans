using Windows.Media.Capture.Frames;

namespace RubiksTrans;

internal sealed class WebcamScanForm : Form
{
    private static readonly ScanPose[] Steps = ScanPose.Steps;

    private readonly int _dimension;
    private readonly char[]?[] _faces = new char[6][];
    private readonly ComboBox _devices = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly FlatButton _connect = new() { Text = "Restart camera", AutoSize = true };
    private readonly ComboBox _step = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _mirroredInput = new() { Text = "Camera feed already mirrored", AutoSize = true };
    private readonly BufferedLabel _status = new() { AutoSize = true };
    private readonly ScanTurnGuide _preview;
    private readonly Cube3DView _scannedCube = new() { Width = 180, Height = 160, IsEditable = false };
    private readonly FlatButton _capture = new() { Text = "Capture face", AutoSize = true, Enabled = false, Kind = ButtonKind.Primary };
    private readonly FlatButton _next = new() { Text = "Next face", AutoSize = true };
    private readonly CheckBox _auto = new() { Text = "Auto-capture", AutoSize = true };
    private readonly FlatButton _apply = new() { Text = "Apply configuration", AutoSize = true, Kind = ButtonKind.Primary };
    private readonly Button[] _stickers;
    private readonly Label _capturedFaceLabel = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 125 };
    private readonly ContextMenuStrip _palette = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private WebcamFrames? _camera;
    private char[]? _live;
    private long _lastFrame;
    private bool _connecting;
    private int _editing;
    private int _previousStep = -1;

    private readonly Queue<(char[] Colors, int Mask, long Time)> _recent = new(7);
    private readonly char[] _lockedColors;
    private int _lockedMask;
    private int _conflictingFrames;
    private long _lastAligned;
    private char[]? _lastCapture;
    private ScanPose? _lastCapturedPose;
    internal string Result { get; private set; } = "";
    private int FaceIndex => (int)Steps[_step.SelectedIndex].Face;
    private ScanPose ReviewPose => _auto.Checked && _faces[FaceIndex] is null
        ? _lastCapturedPose ?? Steps[_step.SelectedIndex] : Steps[_step.SelectedIndex];

    public WebcamScanForm(string configuration, int dimension)
    {
        _dimension = dimension;
        _lockedColors = new char[dimension * dimension];
        _preview = new ScanTurnGuide(_faces, dimension) { Dock = DockStyle.Fill };
        _stickers = new Button[dimension * dimension];
        Text = $"Webcam scan — {configuration}";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(960, 680);
        MinimumSize = new Size(770, 550);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        for (int row = 0; row < 3; row++)
            layout.RowStyles.Add(row switch { 1 => new RowStyle(SizeType.Percent, 100), _ => new RowStyle(SizeType.AutoSize) });
        var cameraBar = Bar(_devices, _connect, _mirroredInput, _step);
        layout.Controls.Add(cameraBar, 0, 0);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 205));
        body.Controls.Add(_preview, 0, 0);
        var review = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        review.Controls.Add(_capturedFaceLabel);
        var grid = new TableLayoutPanel { Width = 180, Height = 180, RowCount = dimension, ColumnCount = dimension };
        for (int i = 0; i < dimension; i++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / dimension));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / dimension));
        }
        foreach (var color in Form1.ColorChoices)
            _palette.Items.Add(color.Name, CreateSwatchImage(color.Color), (_, _) =>
            {
                _faces[(int)ReviewPose.Face]![CapturedStickerIndex(_editing)] = color.Code;
                RefreshReview();
            });
        for (int i = 0; i < _stickers.Length; i++)
        {
            var index = i;
            var button = _stickers[i] = new Button { Dock = DockStyle.Fill, Margin = new Padding(1) };
            button.Click += (_, _) => { _editing = index; _palette.Show(button, 0, button.Height); };
            grid.Controls.Add(button, i % dimension, i / dimension);
        }
        review.Controls.Add(grid);
        review.Controls.Add(new Label { AutoSize = true, Text = "Scanned cube" });
        review.Controls.Add(_scannedCube);
        review.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(185, 0), Text = "Click a sticker to correct its color. Select any face above to review or recapture it." });
        body.Controls.Add(review, 1, 0);
        layout.Controls.Add(body, 0, 1);
        var cancel = new FlatButton { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        // Status text on the left, capture controls on the right, all vertically centered on one line.
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 8, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _status.AutoSize = false;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.AutoEllipsis = true;
        _status.Margin = new Padding(4, 0, 12, 0);
        var actions = Bar(_auto, _capture, _next, _apply, cancel);
        actions.Dock = DockStyle.None;
        actions.Anchor = AnchorStyles.Right;
        actions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        actions.WrapContents = false;
        _auto.Margin = new Padding(0, 0, 12, 0);
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(actions, 1, 0);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);
        Theme.ApplyTo(this);
        _palette.BackColor = Theme.SurfaceAlt;
        _palette.ForeColor = Theme.Text;
        _palette.Renderer = Theme.CreateMenuRenderer();
        foreach (var sticker in _stickers)
        {
            sticker.FlatAppearance.MouseOverBackColor = Color.Empty;
            sticker.FlatAppearance.MouseDownBackColor = Color.Empty;
            sticker.FlatAppearance.BorderColor = Theme.Background;
        }
        CancelButton = cancel;
        _step.Items.AddRange(Steps.Select((s, i) => $"{i + 1} of 6 — {s.Name}").ToArray());
        _step.SelectedIndexChanged += (_, _) =>
        {
            _preview.ShowTurn(_previousStep, _step.SelectedIndex);
            _scannedCube.AnimateViewToFace(Steps[_step.SelectedIndex]);
            _previousStep = _step.SelectedIndex;
            ResetRecognition();
            _live = null;
            _capture.Enabled = false;
            RefreshReview();
        };
        _step.SelectedIndex = 0;
        _capture.Click += (_, _) => CaptureFace();
        _mirroredInput.CheckedChanged += (_, _) =>
        {
            // Correct faces already captured with the opposite driver setting as well.
            foreach (var pose in Steps)
            {
                if (_faces[(int)pose.Face] is not { } face) continue;
                for (int i = 0; i < face.Length; i++)
                {
                    int col = i % dimension;
                    if (col >= dimension / 2) continue;
                    int a = pose.UprightIndex(i, dimension);
                    int b = pose.UprightIndex(i + dimension - 1 - 2 * col, dimension);
                    (face[a], face[b]) = (face[b], face[a]);
                }
            }
            if (_lastCapture is not null)
                for (int row = 0; row < dimension; row++)
                    Array.Reverse(_lastCapture, row * dimension, dimension);
            ResetRecognition();
            _live = null;
            _capture.Enabled = false;
            RefreshReview();
        };
        _auto.CheckedChanged += (_, _) =>
        {
            ResetRecognition();
            RefreshReview();
        };
        _palette.Opening += (_, _) => _recent.Clear();
        _next.Click += (_, _) => _step.SelectedIndex++;
        _apply.Click += (_, _) => ApplyScan();
        _timer.Tick += (_, _) => UpdatePreview();
        _connect.Click += async (_, _) => await ConnectAsync();
        _devices.SelectionChangeCommitted += async (_, _) => await ConnectAsync();
        Shown += async (_, _) => await ConnectAsync();
    }

    private static Bitmap CreateSwatchImage(Color color)
    {
        var image = new Bitmap(16, 16);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        graphics.FillEllipse(brush, 1, 1, 13, 13);
        return image;
    }

    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        foreach (var control in controls)
        {
            // Without a top/bottom anchor, FlowLayoutPanel centers each control vertically in its row.
            control.Anchor = AnchorStyles.Left;
        }

        bar.Controls.AddRange(controls);
        return bar;
    }

    private int CapturedStickerIndex(int displayIndex)
    {
        int row = displayIndex / _dimension;
        int column = _dimension - 1 - displayIndex % _dimension;
        return ReviewPose.UprightIndex(row * _dimension + column, _dimension);
    }

    private void RefreshReview()
    {
        var face = _faces[(int)ReviewPose.Face];
        _capturedFaceLabel.Text = face is null ? "Captured face" : $"Captured face — {ReviewPose.Name}";
        bool currentCaptured = _faces[FaceIndex] is not null;
        if (currentCaptured) _preview.ShowTurn(_step.SelectedIndex, _step.SelectedIndex);
        _preview.Invalidate();
        _scannedCube.SetStickerState(string.Concat(_faces.Select(f => f is null
            ? new string('?', _dimension * _dimension) : new string(f))), _dimension);
        for (int i = 0; i < _stickers.Length; i++)
        {
            var button = _stickers[i];
            button.Enabled = face is not null;
            var color = face?[CapturedStickerIndex(i)];
            button.Text = color?.ToString() ?? "";
            button.BackColor = color is null ? Theme.SurfaceAlt : Form1.ColorChoices.First(c => c.Code == color).Color;
            button.ForeColor = Theme.IsLight(button.BackColor) ? Color.Black : Color.White;
        }
        _next.Enabled = currentCaptured && _step.SelectedIndex < Steps.Length - 1;
        _apply.Enabled = _faces.All(f => f is not null);
    }

    private void ResetRecognition()
    {
        _recent.Clear();
        _lockedMask = 0;
        _conflictingFrames = 0;
    }
    private void CaptureFace()
    {
        if (_live is null) return;
        _lastCapture = (char[])_live.Clone();
        for (int i = 0; i < _lastCapture.Length; i++)
            if ((_lockedMask & (1 << i)) != 0) _lastCapture[i] = _lockedColors[i];
        var face = new char[_live.Length];
        var pose = Steps[_step.SelectedIndex];
        for (int i = 0; i < face.Length; i++)
            face[pose.UprightIndex(i, _dimension)] = _lastCapture[i];
        _faces[FaceIndex] = face;
        _lastCapturedPose = pose;
        ResetRecognition();
        if (_auto.Checked)
        {
            for (int offset = 1; offset < Steps.Length; offset++)
            {
                int next = (_step.SelectedIndex + offset) % Steps.Length;
                if (_faces[(int)Steps[next].Face] is not null) continue;
                _step.SelectedIndex = next;
                SetStatus($"Show the {Steps[next].Name} face.");
                return;
            }
            SetStatus("All six faces captured. Review the scan and choose Apply configuration.");
        }
        RefreshReview();
    }

    private int CheckAutoCapture(bool aligned, int confidentMask, long now)
    {
        if (!_auto.Checked || _live is null || _palette.Visible) return _lockedMask;
        if (_faces[FaceIndex] is not null)
        {
            SetStatus(_apply.Enabled ? "All six faces captured. Review the scan and choose Apply configuration." :
                "Face already captured. Select a missing face to continue.");
            return _lockedMask;
        }

        if (now - _lastAligned > 1000) ResetRecognition();
        else if (now - _lastAligned > 375) _recent.Clear();
        if (!aligned)
        {
            SetStatus("Align the face with the grid and check the lighting.");
            return _lockedMask;
        }
        _lastAligned = now;

        if (_dimension == 3 && (confidentMask & (1 << 4)) != 0 &&
            _faces.Any(face => face is not null && face[4] == _live[4]))
        {
            ResetRecognition();
            SetStatus("Previously captured center detected.");
            return _lockedMask;
        }
        if (_live.AsSpan().SequenceEqual(_lastCapture))
        {
            ResetRecognition();
            SetStatus("Show the next face. For an identical pattern, use Capture face.");
            return _lockedMask;
        }

        // Ignore isolated glare. A changed center or several changed locked
        // stickers on consecutive aligned frames indicate another face.
        int conflicts = 0;
        bool centerChanged = false;
        for (int i = 0; i < _live.Length; i++)
        {
            if ((_lockedMask & confidentMask & (1 << i)) == 0 || _lockedColors[i] == _live[i]) continue;
            conflicts++;
            if (_dimension == 3 && i == 4) centerChanged = true;
        }
        if (centerChanged || conflicts >= 3)
        {
            if (++_conflictingFrames >= 2) ResetRecognition();
            SetStatus("Face moved. Hold it steady.");
            return _lockedMask;
        }
        _conflictingFrames = 0;
        // Each sample is a fresh array from ScanGrid. Keep a short window across
        // brief dropouts, and count only confident observations of each sticker.
        while (_recent.TryPeek(out var oldest) && (_recent.Count >= 7 || now - oldest.Time > 1200))
            _recent.Dequeue();
        _recent.Enqueue((_live, confidentMask, now));

        for (int i = 0; i < _live.Length; i++)
        {
            int bit = 1 << i;
            if ((_lockedMask & bit) != 0 || (confidentMask & bit) == 0) continue;
            int matches = 0;
            long firstMatch = now;
            foreach (var sample in _recent)
            {
                if ((sample.Mask & (1 << i)) == 0 || sample.Colors[i] != _live[i]) continue;
                matches++;
                firstMatch = Math.Min(firstMatch, sample.Time);
            }
            if (matches >= 5 && now - firstMatch >= 500)
            {
                _lockedColors[i] = _live[i];
                _lockedMask |= bit;
            }
        }

        int mask = _lockedMask;
        int confirmed = System.Numerics.BitOperations.PopCount((uint)mask);
        if (confirmed == _live.Length)
        {
            if (_lockedColors.AsSpan().SequenceEqual(_lastCapture))
            {
                ResetRecognition();
                SetStatus("Show the next face. For an identical pattern, use Capture face.");
                return 0;
            }
            CaptureFace();
        }
        else
            SetStatus(confirmed == 0 ? "Hold the face steady…" :
                $"Locked {confirmed} of {_live.Length} stickers.");
        return mask;
    }
    private void ApplyScan()
    {
        var stickers = string.Concat(_faces.Select(face => new string(face!)));
        string reason = "";
        var counts = Form1.ColorChoices.Select(c => (c.Name, Count: stickers.Count(s => s == c.Code)))
            .Where(c => c.Count != _stickers.Length).ToArray();
        if (counts.Length > 0)
            reason = $"Expected {_stickers.Length} of each color. Found " + string.Join(", ", counts.Select(c => $"{c.Name} {c.Count}")) + ".";
        else if (_dimension == 3 && !new CubeState(stickers).IsValidSolverInput3x3(out var invalidReason))
            reason = invalidReason;
        else if (_dimension == 4 && !new Cube4State(stickers).IsValid(out var invalid4Reason))
            reason = invalid4Reason;
        if (reason.Length > 0)
        {
            MessageBox.Show(this, reason + "\nReview the face orientations and sticker colors.", "Review scan", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Result = stickers;
        DialogResult = DialogResult.OK;
    }

    private async Task ConnectAsync()
    {
        if (_connecting) return;
        _connecting = true;
        _devices.Enabled = _connect.Enabled = false;
        StopPreview();
        SetStatus("Opening camera…");
        WebcamFrames? pending = null;
        try
        {
            var previous = (_devices.SelectedItem as MediaFrameSourceGroup)?.Id ?? _settings.LastCameraId;
            var groups = await MediaFrameSourceGroup.FindAllAsync();
            if (IsDisposed) return;
            var cameras = groups.Where(g => g.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color)).ToArray();
            _devices.DisplayMember = nameof(MediaFrameSourceGroup.DisplayName);
            _devices.DataSource = cameras;
            if (cameras.Length == 0)
                throw new InvalidOperationException("No color camera found. Connect a webcam and restart the camera.");
            var selected = cameras.FirstOrDefault(g => g.Id == previous) ?? cameras[0];
            _devices.SelectedItem = selected;
            pending = new WebcamFrames();
            await pending.StartAsync(selected);
            if (IsDisposed) return;
            _camera = pending;
            pending = null;
            if (_settings.LastCameraId != selected.Id)
            {
                _settings.LastCameraId = selected.Id;
                _settings.Save();
            }
            _lastFrame = Environment.TickCount64;
            SetStatus("Waiting for a camera frame…");
            _timer.Start();
        }
        catch (Exception ex)
        {
            if (!IsDisposed) SetStatus(ex is UnauthorizedAccessException
                ? "Camera access denied. Allow desktop apps in Windows camera privacy settings, then restart the camera."
                : $"Camera unavailable. {ex.Message}");
        }
        finally
        {
            pending?.Dispose();
            _connecting = false;
            if (!IsDisposed) _devices.Enabled = _connect.Enabled = true;
        }
    }

    // Status changes made while processing one camera frame are collected and applied once,
    // so the label does not flip between "Live preview" and a hint on every frame.
    private bool _inFrame;
    private string? _frameStatus;

    private void SetStatus(string text)
    {
        if (_inFrame)
        {
            _frameStatus = text;
            return;
        }

        if (_status.Text != text) _status.Text = text;
    }

    private void UpdatePreview()
    {
        _inFrame = true;
        _frameStatus = null;
        try
        {
            ProcessFrame();
        }
        finally
        {
            _inFrame = false;
            if (_frameStatus is not null && !IsDisposed) SetStatus(_frameStatus);
        }
    }

    private void ProcessFrame()
    {
        try
        {
            var frame = _camera?.Read();
            if (frame is null)
            {
                if (Environment.TickCount64 - _lastFrame > 3000)
                {
                    _live = null;
                    _capture.Enabled = false;
                    SetStatus("No fresh camera frame. Check the camera connection or restart the camera.");
                }
                return;
            }
            _lastFrame = Environment.TickCount64;
            var old = _preview.Image;
            _preview.Image = frame;
            old?.Dispose();
            _live = ScanGrid.ReadAndDraw(frame, _dimension, out var aligned, _mirroredInput.Checked, out var confidentMask);
            _preview.Invalidate();
            _capture.Enabled = true;
            SetStatus("Live preview");
            int locked = CheckAutoCapture(aligned, confidentMask, _lastFrame);
            if (locked != 0) ScanGrid.DrawLocked(frame, _dimension, locked, _mirroredInput.Checked);
        }
        catch (Exception ex)
        {
            StopPreview();
            SetStatus($"Camera interrupted. {ex.Message}");
        }
    }

    private void StopPreview()
    {
        _timer.Stop();
        _camera?.Dispose();
        _camera = null;
        var old = _preview.Image;
        _preview.Image = null;
        old?.Dispose();
        ResetRecognition();
        _live = null;
        _capture.Enabled = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            StopPreview();
            _timer.Dispose();
            _palette.Dispose();
        }
        base.Dispose(disposing);
    }
}
