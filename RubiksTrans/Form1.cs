namespace RubiksTrans;

public partial class Form1 : Form
{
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
    private readonly List<(Cube4Run Run, int Step)> _solution4History = [];
    private Cube4Run? _preview4Run;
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
    private readonly CancellationTokenSource _appClosing = new();
    private Task _tablePreload = Task.CompletedTask;

    internal static readonly (char Code, string Name, Color Color)[] ColorChoices =
    [
        ('W', "White", Color.White),
        ('R', "Red", Color.FromArgb(220, 50, 47)),
        ('G', "Green", Color.FromArgb(45, 170, 85)),
        ('Y', "Yellow", Color.FromArgb(246, 205, 74)),
        ('O', "Orange", Color.FromArgb(239, 125, 38)),
        ('B', "Blue", Color.FromArgb(58, 115, 204))
    ];

    /// <summary>A 4x4 solution with the state before each move (States[0] = start, States[^1] = target).</summary>
    private sealed record Cube4Run(IReadOnlyList<Cube4State> States, IReadOnlyList<Cube4Move> Moves);

    /// <summary>Seconds a 4x4 solve keeps looking for shorter solutions after the first one.</summary>
    private const int Cube4ImproveSeconds = 2;
    private const int Cube4ScrambleLength = 40;
    private const int MaxAnimated4x4Turns = 4;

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
        StartTablePreload();
    }

    /// <summary>
    /// Loads (or on first run builds and caches) all solver tables in the background so the first
    /// solve does not pay for them. A solve started meanwhile simply waits for the shared tables.
    /// </summary>
    private void StartTablePreload()
    {
        var token = _appClosing.Token;
        var progress = new Progress<SolverProgress>(p =>
        {
            if (_solveCancellation is null) UpdateStats(p);
        });
        AppendLog("Loading solver tables in the background…");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        _tablePreload = Task.Run(() =>
        {
            var ready = SolverTables.Prepare(progress, token);
            if (token.IsCancellationRequested) return;
            AppendLog(ready
                ? $"Solver tables ready ({timer.Elapsed.TotalSeconds:N1}s)."
                : "Solver table preload did not finish; tables will be prepared on demand.");
            RunOnUi(() =>
            {
                if (_solveCancellation is null)
                    UpdateStats(new SolverProgress(timer.Elapsed, 0, 0, 0, 0, 0, 0, ready ? "Ready." : "Tables will be prepared on demand."));
            });
        }, token);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _appClosing.Cancel();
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

        // Both cube cards share the same action set in the same order:
        // Webcam scan · Scramble · Copy other · Reset · Reset view. The scramble length stepper stays in the controls bar.
        var startCard = CreateEditorCard("Start configuration", _startEditor);
        startCard.AddActions(
            CreateCubeAction("Scramble", () => RandomizeStart()),
            CreateCubeAction("Copy target", CopyTargetToStart),
            CreateCubeAction("Reset", () => _startEditor.SetSolved()),
            CreateCubeAction("Reset view", () => _startEditor.ResetView()));

        var targetCard = CreateEditorCard("Target configuration", _targetEditor);
        targetCard.AddActions(
            CreateCubeAction("Scramble", () => RandomizeStart(_targetEditor, "Target scramble")),
            CreateCubeAction("Copy start", CopyStartToTarget),
            CreateCubeAction("Reset", () => _targetEditor.SetSolved()),
            CreateCubeAction("Reset view", () => _targetEditor.ResetView()));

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
        _scrambleLengthBox.Value = 10;
        _toolbarFlow.Controls.Add(Field("Scramble moves", out _, _scrambleLengthBox));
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
        if (CurrentCubeSize == 4)
        {
            Randomize4x4(editor ?? _startEditor, label);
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

    /// <summary>A random 4x4 scramble of 40 moves (outer and wide), never the same face and width twice in a row.</summary>
    private void Randomize4x4(CubeEditor editor, string label)
    {
        var moves = new List<Cube4Move>(Cube4ScrambleLength);
        var previousKind = -1;
        while (moves.Count < Cube4ScrambleLength)
        {
            var move = Cube4Move.All[Random.Shared.Next(Cube4Move.Count)];
            if (move.Kind == previousKind) continue;
            moves.Add(move);
            previousKind = move.Kind;
        }

        editor.SetStickerState(Cube4State.Solved.Apply(moves).Stickers, 4);
        _solutionBox.AppendText($"{Environment.NewLine}{Environment.NewLine}{label} (4x4, {moves.Count} moves):{Environment.NewLine}{string.Join(' ', moves)}{Environment.NewLine}");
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

        if (CurrentCubeSize == 4)
        {
            await Solve4x4Async();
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
        if (!_tablePreload.IsCompleted)
            AppendLog("Solver tables are still loading; the search starts as soon as they are ready.");

        var progress = new Progress<SolverProgress>(UpdateStats);
        var start = _startEditor.State;
        var target = _targetEditor.State;
        var maxDepth = _maxDepthBox.Value;
        var quickMaxMoves = _quickMaxMovesBox.Value;
        var pipeline = new SolvePipeline
        {
            ShowResult = result => RunOnUi(() => ShowResult(result)),
            Note = note => RunOnUi(() => _solutionBox.AppendText($"{Environment.NewLine}{note}{Environment.NewLine}")),
            Log = AppendLog,
            Progress = progress
        };

        try
        {
            await Task.Run(() => pipeline.Run(start, target, maxDepth, quickMaxMoves, solveCancellation.Token));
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

    /// <summary>
    /// 4x4 reduction solve on a background task. The first solution appears as soon as it is found; shorter ones
    /// found within the improvement window are added as further runs.
    /// </summary>
    private async Task Solve4x4Async()
    {
        var start = new Cube4State(_startEditor.StickerState);
        var target = new Cube4State(_targetEditor.StickerState);
        using var solveCancellation = new CancellationTokenSource();
        _solveCancellation = solveCancellation;
        _solveButton.Enabled = false;
        _solveButton.Text = "Searching…";
        _cancelButton.Enabled = true;
        _statusBar.Busy = true;
        _solutionBox.Clear();
        ClearSolutionSteps();
        _logBox.Clear();

        var timer = System.Diagnostics.Stopwatch.StartNew();
        var mixed = !target.HasUniformCenters();
        AppendLog("4x4 search started: reduction (centers, edge pairing, parity) and a 3x3 finish.");
        if (mixed)
        {
            const string note = "The target has mixed center colors. Same-colored centers cannot be told apart, so the solution " +
                                "goes via the solved cube and is about twice as long as a normal 4x4 solution.";
            AppendLog(note);
            _solutionBox.AppendText(note + Environment.NewLine);
        }

        if (!Cube4ReductionSolver.TablesReady)
            Set4x4Status("Preparing 4x4 pruning tables (the first run builds them, about 45 s)…", timer);
        else
            Set4x4Status("Searching…", timer);

        var best = int.MaxValue;
        void Improved(IReadOnlyList<Cube4Move> moves)
        {
            // Only show verified, strictly shorter solutions; the final result is added again only if it differs.
            if (moves.Count >= best || start.Apply(moves) != target) return;
            best = moves.Count;
            var count = moves.Count;
            RunOnUi(() =>
            {
                ShowCube4Solution(start, moves, $"Found a {count}-move solution, still looking for a shorter one…");
                Set4x4Status($"{count} moves so far, improving…", timer);
            });
        }

        void Log(string line)
        {
            AppendLog(line);
            if (line.Contains("building", StringComparison.OrdinalIgnoreCase) || line.Contains("table", StringComparison.OrdinalIgnoreCase))
                RunOnUi(() => Set4x4Status(line, timer));
        }

        try
        {
            var result = await Task.Run(() => new Cube4ReductionSolver().Solve(
                start, target, TimeSpan.FromSeconds(Cube4ImproveSeconds), Log, solveCancellation.Token, Improved));
            if (!result.Found)
            {
                _solutionBox.AppendText($"{Environment.NewLine}{result.Message}{Environment.NewLine}");
                Set4x4Status(result.Message, timer);
            }
            else
            {
                if (result.Moves.Count < best) ShowCube4Solution(start, result.Moves, result.Message);
                else _solutionBox.AppendText($"{Environment.NewLine}{result.Message}{Environment.NewLine}");
                Set4x4Status($"Done: {result.Moves.Count} moves", timer);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            _solutionBox.AppendText($"{Environment.NewLine}{ex.Message}{Environment.NewLine}");
            Set4x4Status(ex.Message, timer);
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

    private void Set4x4Status(string message, System.Diagnostics.Stopwatch timer)
    {
        if (IsDisposed || Disposing) return;
        _statusBar.Text = $"4x4 · {message.TrimEnd('.', ' ')}    ·    {timer.Elapsed.TotalSeconds:N1}s";
    }

    private void ShowCube4Solution(Cube4State start, IReadOnlyList<Cube4Move> moves, string message)
    {
        var notation = moves.Count == 0 ? "(no moves)" : string.Join(' ', moves);
        var separator = _solutionBox.TextLength == 0 ? "" : Environment.NewLine + new string('─', 32) + Environment.NewLine;
        _solutionBox.AppendText(
            $"{separator}[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}{Environment.NewLine}" +
            $"  {notation}{Environment.NewLine}{Environment.NewLine}" +
            $"Moves     {moves.Count} (outer block turn metric){Environment.NewLine}");

        var states = new List<Cube4State> { start };
        foreach (var move in moves) states.Add(states[^1].Apply(move));
        var run = new Cube4Run(states, moves);
        _lastNotation = moves.Count == 0 ? null : notation;
        _copyButton.Enabled = _lastNotation is not null;

        _solutionStepsList.BeginUpdate();
        var firstIndex = _solutionStepsList.Items.Count;
        var number = ++_solutionRunCount;
        for (var i = 0; i < states.Count; i++)
        {
            _solution4History.Add((run, i));
            _solutionStepsList.Items.Add(new StepItem(number, i, i == 0 ? null : moves[i - 1].ToString()));
        }

        _solutionStepsList.EndUpdate();
        _solutionStepsList.SelectedIndex = firstIndex;
    }

    private void Preview4x4Step(int index)
    {
        if (index < 0 || index >= _solution4History.Count) return;
        var (run, step) = _solution4History[index];
        // Long jumps cross-fade: a 4x4 solution has ~60 moves and turning through them all would take half a minute.
        if (!ReferenceEquals(_preview4Run, run) || _previewStepIndex < 0 || step == _previewStepIndex ||
            Math.Abs(step - _previewStepIndex) > MaxAnimated4x4Turns)
        {
            _startEditor.AnimateToStickers(run.States[step].Stickers);
        }
        else
        {
            var moves = new List<Cube4Move>();
            if (_previewStepIndex < step)
                for (var i = _previewStepIndex; i < step; i++) moves.Add(run.Moves[i]);
            else
                for (var i = _previewStepIndex - 1; i >= step; i--) moves.Add(run.Moves[i].Inverse());
            _startEditor.AnimateMoves(run.States[_previewStepIndex], moves);
        }

        _preview4Run = run;
        _previewStepIndex = step;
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
            : new Cube4State(editor.StickerState).IsValid(out reason);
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
        _modeHint.Text = CurrentCubeSize == 3 ? "Solver enabled" : "4x4 reduction solver · outer block turns";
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
            : "4x4 mode: reduction solver (centers, edge pairing and parity, then a 3x3 finish), about 55-60 moves " +
              $"in outer block turn metric (Rw = two layers). It searches {Cube4ImproveSeconds} s more for a shorter solution after the first one. " +
              "Max depth and quick max moves apply to 3x3 only." + Environment.NewLine +
              "The first 4x4 solve builds the pruning tables (about 45 s), later solves take about a second.";
        _logBox.Clear();
        UpdateModeHint();
        Text = $"RubiksTrans - {size}x{size} Rubik's Cube Solver";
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
        if (_solution4History.Count > 0)
        {
            Preview4x4Step(index);
            return;
        }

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
        _solution4History.Clear();
        _preview4Run = null;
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

    private void RunOnUi(Action action)
    {
        if (InvokeRequired) TryBeginInvoke(action);
        else action();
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
