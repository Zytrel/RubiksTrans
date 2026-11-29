using System.Diagnostics;
using System.Reflection;
using RubiksTrans;

static class OptimalSearchChecks
{
    public static void Run()
    {
        var optimal = new OptimalCubeSolver();
        var bfs = new BidirectionalCubeSolver();
        CubeState State(string text) => text.Split(' ').Aggregate(CubeState.Solved,
            (state, token) => CubeMove.TryParse(token, out var move) ? state.Apply(move) : throw new Exception(token));
        var nine = State("R U F2 D L2 B R2 U' F");
        using var coldCancel = new CancellationTokenSource();
        var cancelBuild = new InlineProgress(p =>
        {
            if (p.Message.Contains("building edge move table")) coldCancel.Cancel();
        });
        var canceled = optimal.Solve(nine, CubeState.Solved, 9, cancelBuild, null, coldCancel.Token);
        Check(coldCancel.IsCancellationRequested && !canceled.Found && canceled.Message.Contains("canceled"),
            "Exact table construction ignored cancellation.");
        var result = optimal.Solve(nine, CubeState.Solved, 9, null, null, CancellationToken.None);
        Verify(nine, CubeState.Solved, result, 9);
        Check(result.Moves.Count == 9, "Nine-move shortest path regression.");
        Check(!optimal.Solve(nine, CubeState.Solved, 8, null, null, CancellationToken.None).Found,
            "Exact solver ignored its depth limit.");
        Console.WriteLine("PASS exact table cancellation/retry and 8/9-move depth boundary");

        var random = new Random(1022);
        CubeState Walk(CubeState state, int count)
        {
            for (var i = 0; i < count; i++) state = state.Apply(CubeMove.All[random.Next(18)]);
            return state;
        }

        // Exact-search coordinates (corner permutation/orientation, two 6-edge patterns with
        // orientation, phase 1 coordinates) must follow sticker moves exactly.
        var extra = new Random(7341);
        CubeState WalkExtra(CubeState state, int count)
        {
            for (var i = 0; i < count; i++) state = state.Apply(CubeMove.All[extra.Next(18)]);
            return state;
        }
        var walked = CubeState.Solved;
        for (var sample = 0; sample < 300; sample++)
        {
            walked = WalkExtra(walked, 1);
            for (var m = 0; m < 18; m++)
                Check(TwoPhaseReductionSolver.ExactChildCoordinatesForTest(walked, m)
                        .SequenceEqual(TwoPhaseReductionSolver.ExactCoordinatesForTest(walked.Apply(CubeMove.All[m]))),
                    "Exact-search coordinate transition differs from sticker moves.");
        }
        Console.WriteLine("PASS 5,400 exact-search coordinate transitions against sticker moves");

        // Admissibility: the combined heuristic never exceeds the true (BFS) distance.
        var exactMatches = 0;
        for (var sample = 0; sample < 300; sample++)
        {
            var state = WalkExtra(CubeState.Solved, 1 + sample % 7);
            var distance = bfs.Solve(state, CubeState.Solved, 7, null, null, CancellationToken.None);
            Check(distance.Found, "BFS reference failed.");
            var heuristic = TwoPhaseReductionSolver.ExactHeuristicForTest(state);
            Check(heuristic <= distance.Moves.Count,
                $"Inadmissible heuristic: h={heuristic} > distance {distance.Moves.Count}.");
            if (heuristic == distance.Moves.Count) exactMatches++;
        }
        Console.WriteLine($"PASS heuristic admissible on 300 random states of depth <= 7 (h exact on {exactMatches})");
        CheckExactCache();
        for (var sample = 0; sample < 30; sample++)
        {
            var target = sample % 2 == 0 ? CubeState.Solved : Walk(CubeState.Solved, 8);
            var start = Walk(target, 1 + sample % 6);
            Check(target.RelativeTo(target) == CubeState.Solved, "Relative target is not identity.");
            foreach (var move in CubeMove.All)
                Check(start.Apply(move).RelativeTo(target) == start.RelativeTo(target).Apply(move),
                    "Relative target transformation does not commute with face turns.");
            var reference = bfs.Solve(start, target, 6, null, null, CancellationToken.None);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var actual = optimal.Solve(start, target, 8, null, null, stop.Token);
            Verify(start, target, actual, 8);
            Check(reference.Found && actual.Moves.Count == reference.Moves.Count,
                "IDA* shortest path differs from independent bidirectional BFS.");
        }
        Console.WriteLine("PASS 30 shortest-path comparisons with BFS, including arbitrary targets and relative-state move invariants");
        var rotated = nine.Apply(new(CubeFace.R, 1, true));
        var rotatedSolution = optimal.Solve(rotated, CubeState.Solved, 10, null, null, CancellationToken.None);
        Verify(rotated, CubeState.Solved, rotatedSolution, 10);
        Check(rotatedSolution.Moves.Any(move => move.IsWholeCube), "Deep exact search lost center alignment.");

        var hard = State("R U2 F' L2 D B2 R' U F2 D' L B U' R2 F D2 B' L' U2 R");
        using var activeCancel = new CancellationTokenSource();
        var cancelSearch = new InlineProgress(p =>
        {
            if (p.Message.Contains("nodes searched")) activeCancel.Cancel();
        });
        var timer = Stopwatch.StartNew();
        var interrupted = optimal.Solve(hard, CubeState.Solved, 20, cancelSearch, null, activeCancel.Token);
        Check(activeCancel.IsCancellationRequested && !interrupted.Found && interrupted.Message.Contains("canceled") &&
            interrupted.FinalProgress.ForwardVisited > 0, "Active exact search did not return normal cancellation.");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Verify(nine, CubeState.Solved, optimal.Solve(nine, CubeState.Solved, 9, null, null, CancellationToken.None), 9);
        Check(GC.GetAllocatedBytesForCurrentThread() - allocated < 2_000_000,
            "Warm exact search allocates an unbounded frontier or rebuilds tables.");
        Console.WriteLine($"PASS rotated exact solution, active cancellation ({timer.Elapsed.TotalSeconds:F3}s), and bounded warm allocations");
    }

    /// <summary>The disk cache round-trips the in-memory tables and rejects corrupt or truncated files.</summary>
    private static void CheckExactCache()
    {
        const string file = "exact-pruning-v2.bin", tag = "RubiksTrans.ExactPruning";
        var tables = typeof(TwoPhaseReductionSolver).GetField("_exactTables", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        byte[] Table(string name) => (byte[])tables.GetType().GetProperty(name)!.GetValue(tables)!;
        var expected = new[] { Table("Corners"), Table("FirstEdges"), Table("LastEdges") };
        var lengths = expected.Select(array => array.Length).ToArray();
        var loaded = TableCache.TryLoad(file, tag, 2, lengths);
        Check(loaded is not null && loaded.Zip(expected).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)),
            "Exact table disk cache does not round-trip.");

        var original = Environment.GetEnvironmentVariable(SolverTables.CacheDirectoryVariable);
        var source = Path.Combine(SolverTables.CacheDirectory, file);
        var directory = Path.Combine(Path.GetTempPath(), $"RubiksTrans-cache-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable(SolverTables.CacheDirectoryVariable, directory);
            var copy = Path.Combine(directory, file);
            File.Copy(source, copy);
            using (var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.Position = stream.Length / 2;
                var value = stream.ReadByte();
                stream.Position--;
                stream.WriteByte((byte)(value ^ 0x10));
            }
            Check(TableCache.TryLoad(file, tag, 2, lengths) is null, "Corrupt exact cache was accepted.");
            using (var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite)) stream.SetLength(stream.Length - 7);
            Check(TableCache.TryLoad(file, tag, 2, lengths) is null, "Truncated exact cache was accepted.");
            Check(TableCache.TryLoad(file, tag, 1, lengths) is null, "Exact cache with another version was accepted.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(SolverTables.CacheDirectoryVariable, original);
            Directory.Delete(directory, true);
        }
        Console.WriteLine("PASS exact table disk cache round-trip; corrupt, truncated and stale files rejected");
    }

    private static void Verify(CubeState start, CubeState target, SolverResult result, int limit)
    {
        Check(result.Found && result.Moves.Count <= limit && result.States.Count == result.Moves.Count + 1,
            $"Invalid exact result: {result.Message}");
        Check(result.States[0] == start, "Exact preview changed start state.");
        for (var i = 0; i < result.Moves.Count; i++)
        {
            start = start.Apply(result.Moves[i]);
            Check(start == result.States[i + 1], "Exact preview does not match actual moves.");
        }
        Check(start == target, "Exact solution does not match all 54 target stickers.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
