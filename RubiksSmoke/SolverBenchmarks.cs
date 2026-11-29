using System.Diagnostics;
using RubiksTrans;

static class SolverBenchmarks
{
    private const string Twenty = "R U2 F' L2 D B2 R' U F2 D' L B U' R2 F D2 B' L' U2 R";
    private const string TargetScramble = "F R' U2 L D' B2 R F' U L2";
    private const string TargetOffset = "B' D2 R U' L2 F D R2 B U2 L' F2";
    private const int PipelineTimeoutSeconds = 60;

    static CubeState State(string moves, CubeState? from = null) => moves.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Aggregate(from ?? CubeState.Solved,
            (state, text) => CubeMove.TryParse(text, out var move) ? state.Apply(move) : throw new Exception(text));

    static string Prefix(string scramble, int count) => string.Join(' ', scramble.Split(' ').Take(count));

    public static void Run()
    {
        TableLoading();
        var quick = new TwoPhaseReductionSolver();
        quick.Solve(State("R U F2"), CubeState.Solved, 20, null, null, CancellationToken.None);
        void Measure(string name, Func<CancellationToken, SolverResult> solve, int seconds)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            var result = solve(stop.Token);
            var megabytes = (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1048576.0;
            if (result.Found && result.Moves.Aggregate(result.States[0], (s,m) => s.Apply(m)) != CubeState.Solved)
                throw new Exception("Benchmark returned invalid moves.");
            Console.WriteLine($"BENCH {name}: found={result.Found}, seconds={timer.Elapsed.TotalSeconds:F3}, nodes={result.FinalProgress.ForwardVisited + result.FinalProgress.BackwardVisited}, allocatedMiB={megabytes:F1}, moves={result.Moves.Count}");
        }
        var fifteen = State("R U F2 D L2 B R2 U' F D2 L B2 U2 R' F'");
        var twenty = State(Twenty);
        Measure("quick-15", token => quick.Solve(fifteen,CubeState.Solved,20,null,null,token),15);
        Measure("quick-20", token => quick.Solve(twenty,CubeState.Solved,20,null,null,token),15);
        var nine = State("R U F2 D L2 B R2 U' F");
        var optimal = new OptimalCubeSolver();
        Measure("exact-9-cold", token => optimal.Solve(nine,CubeState.Solved,9,null,null,token),15);
        Measure("exact-9-warm", token => optimal.Solve(nine,CubeState.Solved,9,null,null,token),2);
        var eleven = State("R U F2 D L2 B R2 U' F D2 L");
        Measure("exact-11", token => optimal.Solve(eleven,CubeState.Solved,11,null,null,token),2);
        Pipelines();
    }

    /// <summary>Mirrors the main window's solve flow (tables already loaded, as after app start).</summary>
    static void Pipelines()
    {
        var timer = Stopwatch.StartNew();
        SolverTables.Prepare(null, CancellationToken.None);
        Console.WriteLine($"TABLES this process, remaining tables (default cache): seconds={timer.Elapsed.TotalSeconds:F3}");
        timer.Restart();
        SolverTables.Prepare(null, CancellationToken.None);
        Console.WriteLine($"TABLES in-memory warm: seconds={timer.Elapsed.TotalSeconds:F3}");
        var cases = new List<(string Name, CubeState Start, CubeState Target)>();
        foreach (var length in new[] { 8, 12, 14, 16 })
            cases.Add(($"scramble-{length}", State(Prefix(Twenty, length)), CubeState.Solved));
        var target = State(TargetScramble);
        cases.Add(("target10+12", State(TargetOffset, target), target));

        foreach (var (name, start, goal) in cases)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(PipelineTimeoutSeconds));
            timer.Restart();
            double? firstSeconds = null;
            var firstLength = -1;
            var results = 0;
            var pipeline = new SolvePipeline
            {
                ShowResult = result =>
                {
                    if (!result.Found) return;
                    if (result.Moves.Aggregate(start, (s, m) => s.Apply(m)) != goal)
                        throw new Exception($"Pipeline {name} returned invalid moves.");
                    results++;
                    if (firstSeconds is null) { firstSeconds = timer.Elapsed.TotalSeconds; firstLength = result.Moves.Count; }
                }
            };
            var outcome = pipeline.Run(start, goal, 20, 20, timeout.Token);
            var total = timer.Elapsed.TotalSeconds;
            var optimal = outcome.ProvenOptimal
                ? $"optimalSeconds={total:F3}, optimalLength={outcome.Best!.Moves.Count}"
                : outcome.Canceled ? $"optimal=timeout({PipelineTimeoutSeconds}s), bestLength={outcome.Best?.Moves.Count.ToString() ?? "-"}"
                : $"optimal=not-proven, bestLength={outcome.Best?.Moves.Count.ToString() ?? "-"}";
            var first = firstSeconds is null ? "first=none" : $"firstSeconds={firstSeconds:F3}, firstLength={firstLength}";
            Console.WriteLine($"PIPELINE {name}: {first}, {optimal}, results={results}, nodes={outcome.ExactNodes:N0}");
        }
    }

    /// <summary>Times table preparation in fresh processes: empty disk cache, then filled disk cache.</summary>
    static void TableLoading()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"RubiksTrans-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var label in new[] { "cold (empty disk cache)", "warm (disk cache filled)" })
            {
                var info = new ProcessStartInfo(Environment.ProcessPath!, "--table-load")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false
                };
                info.Environment[SolverTables.CacheDirectoryVariable] = directory;
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit();
                Console.WriteLine($"TABLES {label}: {output}");
            }
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }


    /// <summary>Entry point of the child process used by <see cref="TableLoading"/>.</summary>
    public static void LoadTablesOnce()
    {
        var timer = Stopwatch.StartNew();
        var ok = SolverTables.Prepare(null, CancellationToken.None);
        Console.WriteLine($"seconds={timer.Elapsed.TotalSeconds:F3}, ok={ok}, workingSetMiB={Environment.WorkingSet / 1048576.0:F0}");
    }
}
