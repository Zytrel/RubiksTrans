namespace RubiksTrans;

public partial class Form1 : Form
{
    private const int ExactPrecheckDepth = 7;
    private const int ToolbarRow = 2;
    private readonly CubeEditor _startEditor = new();
    private readonly CubeEditor _targetEditor = new();
    private readonly TextBox _solutionBox = new();
    private readonly ListBox _solutionStepsList = new();
    private readonly TextBox _logBox = new();
    private readonly AppStatusBar _statusBar = new();
    private readonly SegmentedControl _cubeSizeBox = new("3x3", "4x4");
    private readonly Stepper _maxDepthBox = new();
    private readonly Stepper _quickMaxMovesBox = new();
    private readonly Stepper _scrambleLengthBox = new();
    private readonly FlatButton _solveButton = new();
    private readonly FlatButton _cancelButton = new();
    private readonly List<ColorSwatch> _swatches = [];
    private readonly List<(SolverResult Result, int Step)> _solutionHistory = [];
    private TableLayoutPanel _root = null!;
    private Card _toolbarCard = null!;
    private FlowLayoutPanel _toolbarFlow = null!;
    private FlowLayoutPanel _toolbarActions = null!;
    private Label _paintCaption = null!;
    private Label _modeHint = null!;
    private FlatButton _copyButton = null!;
    private string? _lastNotation;
    private SolverResult? _previewResult;
    private int _solutionRunCount;
    private int _previewStepIndex = -1;
    private CancellationTokenSource? _solveCancellation;

    internal static readonly (char Code, string Name, Color Color)[] ColorChoices =
    [
        ('W', "White", Color.White),
        ('R', "Red", Color.FromArgb(220, 50, 47)),
        ('G', "Green", Color.FromArgb(45, 170, 85)),
        ('Y', "Yellow", Color.FromArgb(246, 205, 74)),
        ('O', "Orange", Color.FromArgb(239, 125, 38)),
        ('B', "Blue", Color.FromArgb(58, 115, 204))
    ];

    private sealed record StepItem(int Run, int Index, string? Move)
    {
        public override string ToString() => Move is null ? $"Run {Run}, start" : $"Run {Run}, step {Index}: {Move}";
    }

    public Form1()
    {
        InitializeComponent();
        SuspendLayout();
        BuildUi();
        ResumeLayout(true);
    }

    private void InitializeComponent()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScroll = true;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        Text = "RubiksTrans - 3x3 Rubik's Cube Solver";
        Theme.UseDarkTitleBar(this);
    }

    protected override void OnLoad(EventArgs e)
    {
        if (!RestoreWindowPlacement())
        {
            var work = Screen.FromControl(this).WorkingArea.Size;
            var preferred = new Size(LogicalToDeviceUnits(1340), LogicalToDeviceUnits(900));
            Size = new Size(Math.Min(preferred.Width, work.Width), Math.Min(preferred.Height, work.Height));
        }

        base.OnLoad(e);
        UpdateToolbarHeight();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveWindowPlacement();
        base.OnFormClosing(e);
    }

    /// <summary>Restores the last window bounds if their title bar is still visible on a connected screen.</summary>
    private bool RestoreWindowPlacement()
    {
        var settings = AppSettings.Load();
        if (settings.MainWindowBounds is not [var x, var y, var width, var height] || width <= 0 || height <= 0)
        {
            return false;
        }

        var bounds = new Rectangle(x, y, Math.Max(width, MinimumSize.Width), Math.Max(height, MinimumSize.Height));
        var titleBar = new Rectangle(bounds.X, bounds.Y, bounds.Width, LogicalToDeviceUnits(32));
        var visible = Screen.AllScreens.Any(screen =>
        {
            var overlap = Rectangle.Intersect(screen.WorkingArea, titleBar);
            return overlap.Width >= LogicalToDeviceUnits(120) && overlap.Height > 0;
        });
        if (!visible)
        {
            return false;
        }

        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        if (settings.MainWindowMaximized)
        {
            WindowState = FormWindowState.Maximized;
        }

        return true;
    }

    private void SaveWindowPlacement()
    {
        // Reload first so values written elsewhere (e.g. the last camera) are kept.
        var settings = AppSettings.Load();
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        settings.MainWindowBounds = [bounds.X, bounds.Y, bounds.Width, bounds.Height];
        settings.MainWindowMaximized = WindowState == FormWindowState.Maximized;
        settings.Save();
    }

    private void BuildUi()
    {
        _root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            MinimumSize = new Size(860, 560),
            Padding = new Padding(14, 10, 14, 4),
            BackColor = Theme.Background
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        Controls.Add(_root);

        _root.Controls.Add(CreateHeader(), 0, 0);
        _root.Controls.Add(CreateEditors(), 0, 1);
        _root.Controls.Add(CreateToolbar(), 0, ToolbarRow);
        _root.Controls.Add(CreateResultsArea(), 0, 3);

        _statusBar.Dock = DockStyle.Fill;
        _root.Controls.Add(_statusBar, 0, 4);

        UpdateStats(new SolverProgress(TimeSpan.Zero, 0, 0, 0, 0, 0, 0, "Ready."));
    }

    private Control CreateHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(6, 4, 6, 8),
            BackColor = Theme.Background
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var logo = new LogoMark { Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 12, 0) };
        var titles = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Anchor = AnchorStyles.Left,
            Margin = Padding.Empty,
            BackColor = Theme.Background
        };
        titles.Controls.Add(new Label
        {
            Text = "RubiksTrans",
            AutoSize = true,
            Font = Theme.Title,
            ForeColor = Theme.Text,
            Margin = Padding.Empty
        });
        titles.Controls.Add(new Label
        {
            Text = "Shortest path between two cube configurations",
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            Margin = new Padding(1, 0, 0, 0)
        });

        _modeHint = new Label
        {
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 0, 12, 0)
        };

        _cubeSizeBox.Anchor = AnchorStyles.Right;
        _cubeSizeBox.Margin = Padding.Empty;
        _cubeSizeBox.SelectedIndexChanged += (_, _) => SetCubeSize(CurrentCubeSize);
        UpdateModeHint();

        header.Controls.Add(logo, 0, 0);
        header.Controls.Add(titles, 1, 0);
        header.Controls.Add(_modeHint, 2, 0);
        header.Controls.Add(_cubeSizeBox, 3, 0);
        return header;
    }

    private Control CreateEditors()
    {
        var editors = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Theme.Background
        };
        editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        editors.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));
        editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        // Both cube cards share the same action set in the same order: Webcam scan · Copy other · Reset.
        // The scramble buttons for both cubes live in the controls bar below.
        var startCard = CreateEditorCard("Start configuration", _startEditor);
        startCard.AddActions(
            CreateCubeAction("Copy target", CopyTargetToStart),
            CreateCubeAction("Reset", () => _startEditor.SetSolved()));

        var targetCard = CreateEditorCard("Target configuration", _targetEditor);
        targetCard.AddActions(
            CreateCubeAction("Copy start", CopyStartToTarget),
            CreateCubeAction("Reset", () => _targetEditor.SetSolved()));

        editors.Controls.Add(startCard, 0, 0);
        editors.Controls.Add(new FlowArrow { Dock = DockStyle.Fill }, 1, 0);
        editors.Controls.Add(targetCard, 2, 0);
        return editors;
    }

    private Card CreateEditorCard(string title, CubeEditor editor)
    {
        var card = new Card(title);
        editor.Dock = DockStyle.Fill;
        card.Body.Controls.Add(editor);

        var scan = CreateCubeAction("Webcam scan…", () =>
        {
            using var wizard = new WebcamScanForm(title, editor.Dimension);
            if (wizard.ShowDialog(this) == DialogResult.OK)
                editor.SetStickerState(wizard.Result, editor.Dimension);
        });
        scan.Enabled = _solveButton.Enabled;
        _solveButton.EnabledChanged += (_, _) => scan.Enabled = _solveButton.Enabled;
        card.AddActions(scan);
        return card;
    }

    private static FlatButton CreateCubeAction(string text, Action click)
    {
        var button = CreateHeaderButton(text, click);
        button.Kind = ButtonKind.Secondary;
        return button;
    }

    private static FlatButton CreateHeaderButton(string text, Action click)
    {
        var button = new FlatButton
        {
            Text = text,
            Kind = ButtonKind.Ghost,
            Font = Theme.Small,
            Height = 30,
            AutoSize = true,
            Padding = new Padding(10, 0, 10, 0)
        };
        button.Click += (_, _) => click();
        return button;
    }

    private Control CreateToolbar()
    {
        _toolbarCard = new Card(null);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Theme.Surface
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _toolbarFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Surface
        };

        foreach (var choice in ColorChoices)
        {
            var swatch = new ColorSwatch(choice.Code, choice.Name, choice.Color) { Selected = choice.Code == 'W' };
            swatch.Click += (_, _) => SelectStickerColor(choice.Code, choice.Name);
            _swatches.Add(swatch);
        }

        _toolbarFlow.Controls.Add(Field("Paint color · White", out _paintCaption, [.. _swatches]));
        _toolbarFlow.Controls.Add(CreateDivider());

        _scrambleLengthBox.Minimum = 1;
        _scrambleLengthBox.Maximum = 20;
        _scrambleLengthBox.Value = 6;
        var scrambleStart = new FlatButton { Text = "Scramble start", AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
        scrambleStart.Click += (_, _) => RandomizeStart();
        _toolbarFlow.Controls.Add(Field("Scramble moves", out _, _scrambleLengthBox, scrambleStart));
        _toolbarFlow.Controls.Add(CreateDivider());

        _maxDepthBox.Minimum = 0;
        _maxDepthBox.Maximum = 20;
        _maxDepthBox.Value = 20;
        _quickMaxMovesBox.Minimum = 0;
        _quickMaxMovesBox.Maximum = 20;
        _quickMaxMovesBox.Value = 20;
        _toolbarFlow.Controls.Add(Field("Max depth", out _, _maxDepthBox));
        _toolbarFlow.Controls.Add(Field("Quick max moves", out _, _quickMaxMovesBox));

        _cancelButton.Text = "Cancel";
        _cancelButton.Size = new Size(104, 42);
        _cancelButton.Enabled = false;
        _cancelButton.Margin = new Padding(0, 0, 8, 0);
        _cancelButton.Click += (_, _) => CancelSolve();

        _solveButton.Text = "Find shortest path";
        _solveButton.Kind = ButtonKind.Primary;
        _solveButton.Size = new Size(196, 42);
        _solveButton.Margin = Padding.Empty;
        _solveButton.Click += async (_, _) => await SolveAsync();

        _toolbarActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right | AnchorStyles.Bottom,
            Margin = new Padding(12, 0, 0, 6),
            BackColor = Theme.Surface
        };
        // Sits under the target cube, mirroring "Scramble start" under the start cube.
        var scrambleTarget = new FlatButton { Text = "Scramble target", AutoSize = true, Height = 42, Margin = new Padding(0, 0, 24, 0) };
        scrambleTarget.Click += (_, _) => RandomizeStart(_targetEditor, "Target scramble");
        _toolbarActions.Controls.Add(scrambleTarget);
        _toolbarActions.Controls.Add(_cancelButton);
        _toolbarActions.Controls.Add(_solveButton);

        layout.Controls.Add(_toolbarFlow, 0, 0);
        layout.Controls.Add(_toolbarActions, 1, 0);
        _toolbarCard.Body.Controls.Add(layout);
        // Re-measure after the resize has been laid out: changing a row height from inside the
        // table's own layout pass is ignored, which left wrapped fields hidden.
        _root.SizeChanged += (_, _) => ScheduleToolbarHeightUpdate();
        Shown += (_, _) => UpdateToolbarHeight();
        return _toolbarCard;
    }

    private static Control Field(string caption, out Label captionLabel, params Control[] controls)
    {
        var field = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 20, 6),
            BackColor = Theme.Surface
        };
        captionLabel = new Label
        {
            Text = caption.ToUpperInvariant(),
            AutoSize = true,
            Font = Theme.Caption,
            ForeColor = Theme.TextMuted,
            Margin = new Padding(1, 0, 0, 6)
        };
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Surface
        };
        row.Controls.AddRange(controls);
        field.Controls.Add(captionLabel, 0, 0);
        field.Controls.Add(row, 0, 1);
        return field;
    }

    private const string DividerTag = "divider";

    private static Control CreateDivider() => new Panel
    {
        Tag = DividerTag,
        Size = new Size(1, 52),
        BackColor = Theme.Border,
        Margin = new Padding(0, 2, 20, 6)
    };

    private void UpdateToolbarHeight()
    {
        if (_toolbarCard is null || _root is null) return;
        var cardWidth = _root.ClientSize.Width - _root.Padding.Horizontal - _toolbarCard.Margin.Horizontal;
        var available = cardWidth - _toolbarCard.Padding.Horizontal -
                        _toolbarActions.PreferredSize.Width - _toolbarActions.Margin.Horizontal;
        if (available <= 0) return;

        var flowHeight = MeasureToolbarFlow(available);
        var height = Math.Max(flowHeight, _toolbarActions.PreferredSize.Height + _toolbarActions.Margin.Vertical) +
                     _toolbarCard.Padding.Vertical + _toolbarCard.Margin.Vertical;
        var style = _root.RowStyles[ToolbarRow];
        if (Math.Abs(style.Height - height) > 0.5f)
        {
            style.Height = height;
            _root.PerformLayout();
        }

        _toolbarFlow.PerformLayout();
    }

    private bool _toolbarUpdatePending;

    private void ScheduleToolbarHeightUpdate()
    {
        if (_toolbarUpdatePending || !IsHandleCreated) return;
        _toolbarUpdatePending = true;
        BeginInvoke(() =>
        {
            _toolbarUpdatePending = false;
            UpdateToolbarHeight();
        });
    }

    /// <summary>
    /// Computes the wrapped height of the toolbar fields for the given width and hides dividers
    /// that would otherwise dangle at the end of a row.
    /// </summary>
    private int MeasureToolbarFlow(int available)
    {
        var controls = _toolbarFlow.Controls.Cast<Control>().ToList();
        var sizes = controls.Select(c =>
        {
            var size = c.AutoSize ? c.GetPreferredSize(Size.Empty) : c.Size;
            return new Size(size.Width + c.Margin.Horizontal, size.Height + c.Margin.Vertical);
        }).ToList();

        int x = 0, rowHeight = 0, total = 0;
        for (var i = 0; i < controls.Count; i++)
        {
            var isDivider = controls[i].Tag as string == DividerTag;
            var nextWidth = i + 1 < controls.Count ? sizes[i + 1].Width : 0;
            if (isDivider)
            {
                // A divider is only shown when the following field still fits on the same row.
                var fits = x > 0 && i + 1 < controls.Count && x + sizes[i].Width + nextWidth <= available;
                controls[i].Visible = fits;
                if (!fits) continue;
            }

            if (x > 0 && x + sizes[i].Width > available)
            {
                total += rowHeight;
                x = 0;
                rowHeight = 0;
            }

            x += sizes[i].Width;
            rowHeight = Math.Max(rowHeight, sizes[i].Height);
        }

        return total + rowHeight;
    }

    private Control CreateResultsArea()
    {
        var area = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Theme.Background
        };
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        area.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        area.Controls.Add(CreateSolutionPanel(), 0, 0);
        area.Controls.Add(CreateLogPanel(), 1, 0);
        return area;
    }

    private void SelectStickerColor(char code, string name)
    {
        _startEditor.SelectedColor = code;
        _targetEditor.SelectedColor = code;
        _paintCaption.Text = $"PAINT COLOR · {name.ToUpperInvariant()}";
        foreach (var swatch in _swatches)
        {
            swatch.Selected = swatch.Code == code;
        }
    }

    private void RandomizeStart(CubeEditor? editor = null, string label = "Scramble")
    {
        if (CurrentCubeSize != 3)
        {
            MessageBox.Show(
                "Scrambles are currently implemented for 3x3 mode only. The 4x4 mode is available as an editable playground.",
                "4x4 playground",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var moveCount = _scrambleLengthBox.Value;
        var moves = new List<CubeMove>(moveCount);
        CubeFace? previousFace = null;

        for (var i = 0; i < moveCount; i++)
        {
            CubeMove move;
            do
            {
                move = CubeMove.All[Random.Shared.Next(CubeMove.All.Count)];
            }
            while (move.Face == previousFace);

            moves.Add(move);
            previousFace = move.Face;
        }

        var state = CubeState.Solved;
        foreach (var move in moves)
        {
            state = state.Apply(move);
        }

        (editor ?? _startEditor).SetState(state);
        _solutionBox.AppendText($"{Environment.NewLine}{label}:{Environment.NewLine}{string.Join(' ', moves)}{Environment.NewLine}");
        AppendLog($"{label} set: {string.Join(' ', moves)}");
    }

    private Control CreateSolutionPanel()
    {
        var card = new Card("Solution");
        _copyButton = CreateHeaderButton("Copy moves", () =>
        {
            if (!string.IsNullOrEmpty(_lastNotation)) Clipboard.SetText(_lastNotation);
        });
        _copyButton.Enabled = false;
        card.AddActions(_copyButton);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            BackColor = Theme.Surface
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var stepsWell = new Well { Margin = new Padding(0, 0, 6, 0), Padding = new Padding(4, 6, 2, 6) };
        _solutionStepsList.Dock = DockStyle.Fill;
        _solutionStepsList.IntegralHeight = false;
        _solutionStepsList.BorderStyle = BorderStyle.None;
        _solutionStepsList.BackColor = Theme.SurfaceAlt;
        _solutionStepsList.ForeColor = Theme.Text;
        _solutionStepsList.Font = Theme.Mono;
        _solutionStepsList.DrawMode = DrawMode.OwnerDrawFixed;
        _solutionStepsList.ItemHeight = Math.Max(26, Theme.Mono.Height + 12);
        _solutionStepsList.DrawItem += DrawSolutionStep;
        _solutionStepsList.SelectedIndexChanged += (_, _) => PreviewSolutionStep();
        Theme.UseDarkScrollBars(_solutionStepsList);
        stepsWell.Controls.Add(_solutionStepsList);

        var detailsWell = new Well { Margin = new Padding(6, 0, 0, 0) };
        ConfigureReadOnlyText(_solutionBox, Theme.Mono, Theme.Text);
        _solutionBox.Text = "Edit the start and target cubes, then choose Find shortest path." + Environment.NewLine +
                            "Click a step on the left to animate the start cube to it.";
        detailsWell.Controls.Add(_solutionBox);

        layout.Controls.Add(stepsWell, 0, 0);
        layout.Controls.Add(detailsWell, 1, 0);
        card.Body.Controls.Add(layout);
        return card;
    }

    private Control CreateLogPanel()
    {
        var card = new Card("Progress log");
        card.AddActions(CreateHeaderButton("Clear", () => _logBox.Clear()));
        var well = new Well();
        ConfigureReadOnlyText(_logBox, Theme.Mono, Theme.TextMuted);
        _logBox.WordWrap = false;
        _logBox.ScrollBars = ScrollBars.Both;
        well.Controls.Add(_logBox);
        card.Body.Controls.Add(well);
        return card;
    }

    private static void ConfigureReadOnlyText(TextBox box, Font font, Color foreColor)
    {
        box.Dock = DockStyle.Fill;
        box.Multiline = true;
        box.ScrollBars = ScrollBars.Vertical;
        box.BorderStyle = BorderStyle.None;
        box.ReadOnly = true;
        box.BackColor = Theme.SurfaceAlt;
        box.ForeColor = foreColor;
        box.Font = font;
        Theme.UseDarkScrollBars(box);
    }

    private void DrawSolutionStep(object? sender, DrawItemEventArgs e)
    {
        var graphics = e.Graphics;
        using (var back = new SolidBrush(Theme.SurfaceAlt))
        {
            graphics.FillRectangle(back, e.Bounds);
        }

        if (e.Index < 0 || e.Index >= _solutionStepsList.Items.Count || _solutionStepsList.Items[e.Index] is not StepItem item)
        {
            return;
        }

        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var list = _solutionStepsList;
        var bounds = Rectangle.Inflate(e.Bounds, -2, -1);
        if (item.Index == 0 && e.Index > 0)
        {
            using var separator = new Pen(Theme.Border);
            graphics.DrawLine(separator, bounds.Left + 6, e.Bounds.Top, bounds.Right - 6, e.Bounds.Top);
        }

        if ((e.State & DrawItemState.Selected) != 0)
        {
            using var path = Theme.RoundedRect(bounds, list.LogicalToDeviceUnits(6));
            using var fill = new SolidBrush(Theme.WithAlpha(Theme.Accent, 70));
            graphics.FillPath(fill, path);
            using var bar = new SolidBrush(Theme.Accent);
            graphics.FillRectangle(bar, bounds.Left, bounds.Top + 5, list.LogicalToDeviceUnits(3), bounds.Height - 10);
        }

        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                      TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        var x = bounds.Left + list.LogicalToDeviceUnits(12);
        TextRenderer.DrawText(graphics, $"#{item.Run}", Theme.Small,
            new Rectangle(x, bounds.Top, list.LogicalToDeviceUnits(34), bounds.Height), Theme.TextSubtle, flags);
        x += list.LogicalToDeviceUnits(36);
        TextRenderer.DrawText(graphics, item.Index.ToString("00"), Theme.Mono,
            new Rectangle(x, bounds.Top, list.LogicalToDeviceUnits(30), bounds.Height), Theme.TextMuted, flags);
        x += list.LogicalToDeviceUnits(36);
        TextRenderer.DrawText(graphics, item.Move ?? "start", item.Move is null ? Theme.Small : Theme.MonoBold,
            new Rectangle(x, bounds.Top, Math.Max(0, bounds.Right - x), bounds.Height),
            item.Move is null ? Theme.TextMuted : Theme.Text, flags);
    }

    private async Task SolveAsync()
    {
        if (_solveCancellation is not null)
        {
            return;
        }

        if (!ValidateState(_startEditor, "Start configuration") ||
            !ValidateState(_targetEditor, "Target configuration"))
        {
            return;
        }

        if (CurrentCubeSize != 3)
        {
            MessageBox.Show(
                "The shortest-path solver is currently implemented for 3x3 cubes only. 4x4 mode is available for editing and visual experimentation; a parity-aware 4x4 reduction solver would be a separate next step.",
                "4x4 solver not implemented",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        using var solveCancellation = new CancellationTokenSource();
        _solveCancellation = solveCancellation;
        _solveButton.Enabled = false;
        _solveButton.Text = "Searching…";
        _cancelButton.Enabled = true;
        _statusBar.Busy = true;
        _solutionBox.Clear();
        ClearSolutionSteps();
        _logBox.Clear();
        AppendLog("Search started. Fast table-based two-phase pipeline runs first; exact optimal search follows.");

        var progress = new Progress<SolverProgress>(UpdateStats);
        var twoPhaseSolver = new TwoPhaseReductionSolver();
        var quickSolver = new QuickBeamCubeSolver();
        var optimalSolver = new OptimalCubeSolver();
        var start = _startEditor.State;
        var target = _targetEditor.State;
        var maxDepth = _maxDepthBox.Value;
        var quickMaxMoves = _quickMaxMovesBox.Value;

        try
        {
            var precheckDepth = Math.Min(maxDepth, ExactPrecheckDepth);
            if (precheckDepth > 0)
            {
                AppendLog($"Exact precheck started up to depth {precheckDepth}.");
                var precheckResult = await Task.Run(
                    () => optimalSolver.Solve(start, target, precheckDepth, progress, AppendLog, solveCancellation.Token));
                if (precheckResult.Found || solveCancellation.IsCancellationRequested)
                {
                    ShowResult(precheckResult);
                    return;
                }

                AppendLog("Exact precheck did not find a short solution; fast two-phase solver continues.");
            }

            var quickResult = await Task.Run(
                () => twoPhaseSolver.Solve(start, target, quickMaxMoves, progress, AppendLog, solveCancellation.Token));
            if (!quickResult.Found && !solveCancellation.IsCancellationRequested)
            {
                quickResult = await Task.Run(
                    () => quickSolver.Solve(start, target, quickMaxMoves, progress, AppendLog, solveCancellation.Token));
            }

            if (quickResult.Found)
            {
                ShowResult(quickResult);
                if (quickResult.Moves.Count == 0) return;
            }

            if (solveCancellation.IsCancellationRequested)
            {
                _solutionBox.AppendText($"{Environment.NewLine}Canceled.{Environment.NewLine}");
                return;
            }

            var refinementDepth = quickResult.Found ? Math.Min(maxDepth, quickResult.Moves.Count - 1) : maxDepth;
            AppendLog($"Exact face-turn search started up to depth {refinementDepth}, with physical center alignment where needed.");
            var result = await Task.Run(
                () => optimalSolver.Solve(start, target, refinementDepth, progress, AppendLog, solveCancellation.Token));

            if (solveCancellation.IsCancellationRequested)
            {
                ShowResult(result);
                AppendLog("Exact search canceled; previous solutions remain available.");
                return;
            }

            if (result.Found || !quickResult.Found)
            {
                ShowResult(result);
            }
            else
            {
                AppendLog($"Exact search found no shorter solution within depth {refinementDepth}; keeping the fast solution visible.");
                _solutionBox.AppendText($"{Environment.NewLine}Exact search found no shorter solution within depth {refinementDepth}; keeping the fast solution above.{Environment.NewLine}");
            }
        }
        finally
        {
            if (ReferenceEquals(_solveCancellation, solveCancellation))
            {
                _solveCancellation = null;
            }

            _solveButton.Text = "Find shortest path";
            _solveButton.Enabled = true;
            _cancelButton.Enabled = false;
            _statusBar.Busy = false;
        }
    }

    private void CancelSolve()
    {
        var cancellation = _solveCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        _cancelButton.Enabled = false;
        AppendLog("Cancel requested...");
        cancellation.Cancel();
    }

    private static bool ValidateState(CubeEditor editor, string name)
    {
        if (!editor.HasValidColorCounts())
        {
            MessageBox.Show(
                $"{name}: there must be exactly {editor.Dimension * editor.Dimension} stickers of each color.",
                "Invalid configuration",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        var valid = editor.Dimension == 3 ? editor.State.IsValidSolverInput3x3(out var reason)
            : CubeState.HasValid4x4Centers(editor.StickerState, out reason);
        if (!valid)
        {
            MessageBox.Show(
                $"{name}: {reason}",
                "Invalid configuration",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        return true;
    }

    private int CurrentCubeSize => _cubeSizeBox.SelectedIndex == 1 ? 4 : 3;

    private void UpdateModeHint()
    {
        _modeHint.Text = CurrentCubeSize == 3 ? "Solver enabled" : "Editable playground · no solver";
    }

    private void SetCubeSize(int size)
    {
        _startEditor.Dimension = size;
        _targetEditor.Dimension = size;
        _startEditor.SetSolved();
        _targetEditor.SetSolved();
        ClearSolutionSteps();
        _solutionBox.Text = size == 3
            ? "3x3 mode: shortest-path solver enabled."
            : "4x4 mode: editable playground enabled. Shortest-path solving/parity reduction is not implemented yet.";
        _logBox.Clear();
        UpdateModeHint();
        Text = $"RubiksTrans - {size}x{size} Rubik's Cube";
    }

    private void CopyTargetToStart()
    {
        _startEditor.SetStickerState(_targetEditor.StickerState, _targetEditor.Dimension);
    }

    private void CopyStartToTarget()
    {
        _targetEditor.SetStickerState(_startEditor.StickerState, _startEditor.Dimension);
    }

    private void ShowResult(SolverResult result)
    {
        if (result.Message.Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            _solutionBox.AppendText($"{Environment.NewLine}Canceled.{Environment.NewLine}");
            return;
        }

        var notation = result.Moves.Count == 0 ? "(no moves)" : string.Join(' ', result.Moves);
        var separator = _solutionBox.TextLength == 0 ? "" : Environment.NewLine + new string('─', 32) + Environment.NewLine;
        _solutionBox.AppendText(
            $"{separator}[{DateTime.Now:HH:mm:ss}] {result.Message}{Environment.NewLine}{Environment.NewLine}" +
            $"  {notation}{Environment.NewLine}{Environment.NewLine}" +
            $"Moves     {result.Moves.Count}{Environment.NewLine}" +
            $"Visited   {result.FinalProgress.ForwardVisited + result.FinalProgress.BackwardVisited:N0}{Environment.NewLine}" +
            $"Duration  {result.FinalProgress.Elapsed.TotalSeconds:N2}s{Environment.NewLine}");

        if (result.Found)
        {
            _lastNotation = result.Moves.Count == 0 ? null : notation;
            _copyButton.Enabled = _lastNotation is not null;
            PopulateSolutionSteps(result);
        }
    }

    private void PopulateSolutionSteps(SolverResult result)
    {
        _solutionStepsList.BeginUpdate();
        var firstIndex = _solutionHistory.Count;
        var run = ++_solutionRunCount;
        for (var i = 0; i < result.States.Count; i++)
        {
            _solutionHistory.Add((result, i));
            _solutionStepsList.Items.Add(new StepItem(run, i, i == 0 ? null : result.Moves[i - 1].ToString()));
        }

        _solutionStepsList.EndUpdate();
        if (_solutionStepsList.Items.Count > 0)
        {
            _solutionStepsList.SelectedIndex = firstIndex;
        }
    }

    private void PreviewSolutionStep()
    {
        var index = _solutionStepsList.SelectedIndex;
        if (index < 0 || index >= _solutionHistory.Count)
        {
            return;
        }

        var entry = _solutionHistory[index];
        if (!ReferenceEquals(_previewResult, entry.Result) || _previewStepIndex < 0 || entry.Step == _previewStepIndex)
        {
            _startEditor.AnimateToState(entry.Result.States[entry.Step]);
            _previewStepIndex = entry.Step;
            _previewResult = entry.Result;
            return;
        }

        var moves = BuildPreviewMoves(entry.Result.Moves, _previewStepIndex, entry.Step);
        if (moves.Count == 0)
        {
            _startEditor.AnimateToState(entry.Result.States[entry.Step]);
        }
        else
        {
            _startEditor.AnimateMoves(entry.Result.States[_previewStepIndex], moves);
        }

        _previewStepIndex = entry.Step;
    }

    private void ClearSolutionSteps()
    {
        _solutionStepsList.Items.Clear();
        _solutionHistory.Clear();
        _previewResult = null;
        _solutionRunCount = 0;
        _previewStepIndex = -1;
        _lastNotation = null;
        if (_copyButton is not null) _copyButton.Enabled = false;
    }

    private static List<CubeMove> BuildPreviewMoves(IReadOnlyList<CubeMove> solutionMoves, int fromIndex, int toIndex)
    {
        var moves = new List<CubeMove>();
        if (fromIndex < toIndex)
        {
            for (var i = fromIndex; i < toIndex; i++)
            {
                moves.Add(solutionMoves[i]);
            }
        }
        else
        {
            for (var i = fromIndex - 1; i >= toIndex; i--)
            {
                moves.Add(solutionMoves[i].Inverse());
            }
        }

        return moves;
    }

    private void UpdateStats(SolverProgress progress)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            TryBeginInvoke(() => UpdateStats(progress));
            return;
        }

        _statusBar.Text =
            $"{progress.Message.TrimEnd('.', ' ')}    ·    {progress.Elapsed.TotalSeconds:N1}s    ·    Depth S/T {progress.ForwardDepth}/{progress.BackwardDepth}    ·    " +
            $"Visited {progress.ForwardVisited + progress.BackwardVisited:N0}    ·    Frontier {progress.CurrentFrontier:N0}";
    }

    private void AppendLog(string line)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            TryBeginInvoke(() => AppendLog(line));
            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }

    private void TryBeginInvoke(Action action)
    {
        if (!IsHandleCreated || IsDisposed || Disposing)
        {
            return;
        }

        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
