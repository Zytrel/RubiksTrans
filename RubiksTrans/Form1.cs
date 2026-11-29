namespace RubiksTrans;

public partial class Form1 : Form
{
    private const int ExactPrecheckDepth = 7;
    private readonly CubeEditor _startEditor = new();
    private readonly CubeEditor _targetEditor = new();
    private readonly TextBox _solutionBox = new();
    private readonly ListBox _solutionStepsList = new();
    private readonly TextBox _logBox = new();
    private readonly Label _statsLabel = new();
    private readonly ComboBox _cubeSizeBox = new();
    private readonly NumericUpDown _maxDepthBox = new();
    private readonly NumericUpDown _quickMaxMovesBox = new();
    private readonly NumericUpDown _scrambleLengthBox = new();
    private readonly Button _solveButton = new();
    private readonly Button _cancelButton = new();
    private readonly Label _selectedColorLabel = new();
    private readonly List<(SolverResult Result, int Step)> _solutionHistory = [];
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

    public Form1()
    {
        InitializeComponent();
        BuildUi();
    }

    private void InitializeComponent()
    {
        AutoScaleMode = AutoScaleMode.Font;
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScroll = true;
        Text = "RubiksTrans - 3x3 Rubik's Cube Solver";
    }

    protected override void OnLoad(EventArgs e)
    {
        var content = Controls[0];
        var work = Screen.FromControl(this).WorkingArea.Size;
        var required = SizeFromClientSize(new Size((content.MinimumSize.Width * 3 + 1) / 2,
            (content.MinimumSize.Height * 6 + 4) / 5));
        Size = new Size(Math.Min(required.Width, work.Width), Math.Min(required.Height, work.Height));
        base.OnLoad(e);
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            MinimumSize = new Size(740, 640),
            Padding = new Padding(12),
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        Controls.Add(root);

        var editors = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        editors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        editors.Controls.Add(CreateEditorGroup("Start configuration", _startEditor), 0, 0);
        editors.Controls.Add(CreateEditorGroup("Target configuration", _targetEditor), 1, 0);
        root.Controls.Add(editors, 0, 0);
        root.SetColumnSpan(editors, 2);

        var controls = CreateControlsPanel();
        root.Controls.Add(controls, 0, 1);
        root.SetColumnSpan(controls, 2);

        _statsLabel.Dock = DockStyle.Fill;
        root.Controls.Add(_statsLabel, 0, 2);
        root.SetColumnSpan(_statsLabel, 2);
        root.Controls.Add(CreateSolutionPanel(), 0, 3);
        root.Controls.Add(CreateLogPanel(), 1, 3);

        UpdateStats(new SolverProgress(TimeSpan.Zero, 0, 0, 0, 0, 0, 0, "Ready."));
    }

    private Control CreateEditorGroup(string title, CubeEditor editor)
    {
        var group = new GroupBox
        {
            Dock = DockStyle.Fill,
            Text = title,
            Padding = new Padding(10)
        };
        editor.Dock = DockStyle.Fill;
        group.Controls.Add(editor);
        var scan = CreateButton("Webcam scan…", () =>
        {
            using var wizard = new WebcamScanForm(title, editor.Dimension);
            if (wizard.ShowDialog(this) == DialogResult.OK)
                editor.SetStickerState(wizard.Result, editor.Dimension);
        });
        editor.Controls.Add(scan);
        scan.Location = new Point(editor.ClientSize.Width - scan.Width - 4, 4);
        scan.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        scan.BringToFront();
        scan.Enabled = _solveButton.Enabled;
        _solveButton.EnabledChanged += (_, _) => scan.Enabled = _solveButton.Enabled;
        return group;
    }

    private Control CreateControlsPanel()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Padding = new Padding(2, 8, 2, 2)
        };

        _cubeSizeBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _cubeSizeBox.Width = 70;
        _cubeSizeBox.Items.AddRange(["3x3", "4x4"]);
        _cubeSizeBox.SelectedIndex = 0;
        _cubeSizeBox.SelectedIndexChanged += (_, _) => SetCubeSize(CurrentCubeSize);

        _maxDepthBox.Minimum = 0;
        _maxDepthBox.Maximum = 20;
        _maxDepthBox.Value = 20;
        _maxDepthBox.Width = 70;

        _quickMaxMovesBox.Minimum = 0;
        _quickMaxMovesBox.Maximum = 20;
        _quickMaxMovesBox.Value = 20;
        _quickMaxMovesBox.Width = 70;

        _scrambleLengthBox.Minimum = 1;
        _scrambleLengthBox.Maximum = 20;
        _scrambleLengthBox.Value = 6;
        _scrambleLengthBox.Width = 60;

        _solveButton.Text = "Find shortest path";
        _solveButton.Width = 170;
        _solveButton.Height = 32;
        _solveButton.Click += async (_, _) => await SolveAsync();

        _cancelButton.Text = "Cancel";
        _cancelButton.Width = 110;
        _cancelButton.Height = 32;
        _cancelButton.Enabled = false;
        _cancelButton.Click += (_, _) => CancelSolve();

        var resetStartButton = CreateButton("Solved start", () => _startEditor.SetSolved());
        var resetTargetButton = CreateButton("Solved target", () => _targetEditor.SetSolved());
        var copyTargetButton = CreateButton("Start = target", CopyTargetToStart);
        var randomStartButton = CreateButton("Scramble", RandomizeStart);

        panel.Controls.Add(new Label { Text = "Cube:", AutoSize = true, Padding = new Padding(0, 8, 4, 0) });
        panel.Controls.Add(_cubeSizeBox);
        panel.Controls.Add(new Label { Text = "Sticker color:", AutoSize = true, Padding = new Padding(0, 8, 4, 0) });
        foreach (var color in ColorChoices)
        {
            panel.Controls.Add(CreateColorButton(color.Code, color.Name, color.Color));
        }

        _selectedColorLabel.Text = "Active: White (W)";
        _selectedColorLabel.AutoSize = true;
        _selectedColorLabel.Padding = new Padding(2, 8, 10, 0);
        panel.Controls.Add(_selectedColorLabel);
        panel.Controls.Add(new Label { Text = "Max depth:", AutoSize = true, Padding = new Padding(16, 8, 4, 0) });
        panel.Controls.Add(_maxDepthBox);
        panel.Controls.Add(new Label { Text = "Quick max moves:", AutoSize = true, Padding = new Padding(12, 8, 4, 0) });
        panel.Controls.Add(_quickMaxMovesBox);
        panel.Controls.Add(new Label { Text = "Scramble:", AutoSize = true, Padding = new Padding(12, 8, 4, 0) });
        panel.Controls.Add(_scrambleLengthBox);
        panel.Controls.Add(randomStartButton);
        panel.Controls.Add(_solveButton);
        panel.Controls.Add(_cancelButton);
        panel.Controls.Add(resetStartButton);
        panel.Controls.Add(resetTargetButton);
        panel.Controls.Add(copyTargetButton);

        return panel;
    }

    private Button CreateColorButton(char code, string name, Color color)
    {
        var button = new Button
        {
            Width = 32,
            Height = 32,
            BackColor = color,
            ForeColor = code is 'W' or 'Y' ? Color.Black : Color.White,
            Text = code.ToString(),
            Tag = code,
            FlatStyle = FlatStyle.Flat,
            AccessibleName = name
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(35, 35, 35);
        button.Click += (_, _) => SelectStickerColor(code, name);
        return button;
    }

    private void SelectStickerColor(char code, string name)
    {
        _startEditor.SelectedColor = code;
        _targetEditor.SelectedColor = code;
        _selectedColorLabel.Text = $"Active: {name} ({code})";
    }

    private static Button CreateButton(string text, Action click)
    {
        var button = new Button { Text = text, Width = 110, Height = 32 };
        button.Click += (_, _) => click();
        return button;
    }

    private void RandomizeStart()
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

        var moveCount = (int)_scrambleLengthBox.Value;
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

        _startEditor.SetState(state);
        _solutionBox.AppendText($"{Environment.NewLine}Scramble:{Environment.NewLine}{string.Join(' ', moves)}{Environment.NewLine}");
        AppendLog($"Scramble set: {string.Join(' ', moves)}");
    }

    private Control CreateSolutionPanel()
    {
        var group = new GroupBox
        {
            Text = "Solution and statistics",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _solutionStepsList.Dock = DockStyle.Fill;
        _solutionStepsList.IntegralHeight = false;
        _solutionStepsList.Font = new Font(FontFamily.GenericMonospace, 9);
        _solutionStepsList.SelectedIndexChanged += (_, _) => PreviewSolutionStep();

        _solutionBox.Dock = DockStyle.Fill;
        _solutionBox.Multiline = true;
        _solutionBox.ScrollBars = ScrollBars.Vertical;
        _solutionBox.Font = new Font(FontFamily.GenericMonospace, 10);
        _solutionBox.ReadOnly = true;
        layout.Controls.Add(_solutionStepsList, 0, 0);
        layout.Controls.Add(_solutionBox, 1, 0);
        group.Controls.Add(layout);
        return group;
    }

    private Control CreateLogPanel()
    {
        var group = new GroupBox
        {
            Text = "Progress log",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.Font = new Font(FontFamily.GenericMonospace, 9);
        _logBox.ReadOnly = true;
        group.Controls.Add(_logBox);
        return group;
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
        _cancelButton.Enabled = true;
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
        var maxDepth = (int)_maxDepthBox.Value;
        var quickMaxMoves = (int)_quickMaxMovesBox.Value;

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

            _solveButton.Enabled = true;
            _cancelButton.Enabled = false;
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
        Text = $"RubiksTrans - {size}x{size} Rubik's Cube";
    }

    private void CopyTargetToStart()
    {
        _startEditor.SetStickerState(_targetEditor.StickerState, _targetEditor.Dimension);
    }

    private void ShowResult(SolverResult result)
    {
        if (result.Message.Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            _solutionBox.AppendText($"{Environment.NewLine}Canceled.{Environment.NewLine}");
            return;
        }

        var notation = result.Moves.Count == 0 ? "(no moves)" : string.Join(' ', result.Moves);
        _solutionBox.AppendText(
            $"{Environment.NewLine}[{DateTime.Now:HH:mm:ss}] {result.Message}{Environment.NewLine}{Environment.NewLine}" +
            $"Standardnotation:{Environment.NewLine}{notation}{Environment.NewLine}{Environment.NewLine}" +
            $"Move count: {result.Moves.Count}{Environment.NewLine}" +
            $"Visited states: {result.FinalProgress.ForwardVisited + result.FinalProgress.BackwardVisited:N0}{Environment.NewLine}" +
            $"Duration: {result.FinalProgress.Elapsed.TotalSeconds:N2}s{Environment.NewLine}");

        if (result.Found)
        {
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
            var label = i == 0 ? $"#{run}  00  start" : $"#{run}  {i:00}  {result.Moves[i - 1]}";
            _solutionStepsList.Items.Add(label);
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

        _statsLabel.Text =
            $"Time {progress.Elapsed.TotalSeconds:N1}s | Depths S/T {progress.ForwardDepth}/{progress.BackwardDepth} | " +
            $"Visited {progress.ForwardVisited + progress.BackwardVisited:N0} | Frontier {progress.CurrentFrontier:N0} | {progress.Message}";
        _statsLabel.AutoSize = true;
        _statsLabel.Padding = new Padding(12, 8, 0, 0);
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
