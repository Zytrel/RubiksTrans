using RubiksTrans;

/// <summary>Two-phase solving toward arbitrary targets and the full solve pipeline.</summary>
static class PipelineChecks
{
    public static void Run()
    {
        var random = new Random(4711);
        CubeState Walk(CubeState state, int count)
        {
            for (var i = 0; i < count; i++) state = state.Apply(CubeMove.All[random.Next(18)]);
            return state;
        }

        var twoPhase = new TwoPhaseReductionSolver();
        for (var sample = 0; sample < 20; sample++)
        {
            var target = Walk(CubeState.Solved, 6 + sample);
            var start = Walk(target, 4 + sample);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var result = twoPhase.Solve(start, target, 20 + sample % 3, null, null, timeout.Token);
            Check(result.Found, $"Two-phase failed for an arbitrary target: {result.Message}");
            VerifyResult(start, target, result, 22);
        }
        Console.WriteLine("PASS 20 two-phase solves toward arbitrary (non-solved) targets");

        var anytimeStart = Walk(CubeState.Solved, 25);
        var improvements = new List<SolverResult>();
        using (var anytimeStop = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            var first = twoPhase.Solve(anytimeStart, CubeState.Solved, 22, null, null, CancellationToken.None);
            Check(first.Found, "Two-phase first solution failed.");
            twoPhase.SolveAnytime(anytimeStart, CubeState.Solved, first.Moves.Count - 1, improvements.Add, null, null, anytimeStop.Token);
            var previous = first.Moves.Count;
            foreach (var improvement in improvements)
            {
                VerifyResult(anytimeStart, CubeState.Solved, improvement, previous - 1);
                previous = improvement.Moves.Count;
            }
            Console.WriteLine($"PASS anytime two-phase: {first.Moves.Count} -> {previous} moves in {improvements.Count} strictly shorter, valid step(s)");
        }

        var bfs = new BidirectionalCubeSolver();
        for (var sample = 0; sample < 12; sample++)
        {
            var target = sample % 3 == 0 ? CubeState.Solved : Walk(CubeState.Solved, 9);
            var start = Walk(target, 3 + sample % 5);
            var shown = new List<SolverResult>();
            var pipeline = new SolvePipeline { ShowResult = shown.Add };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var outcome = pipeline.Run(start, target, 20, 20, timeout.Token);
            var reference = bfs.Solve(start, target, 7, null, null, CancellationToken.None);
            Check(outcome.ProvenOptimal && outcome.Best is not null && reference.Found &&
                  outcome.Best.Moves.Count == reference.Moves.Count, "Pipeline optimum differs from BFS.");
            var previous = int.MaxValue;
            foreach (var result in shown)
            {
                VerifyResult(start, target, result, 20);
                Check(result.Moves.Count < previous, "Pipeline showed a result that is not strictly shorter.");
                previous = result.Moves.Count;
            }
            Check(previous == outcome.Best!.Moves.Count, "Pipeline did not show its best result last.");
        }
        Console.WriteLine("PASS 12 pipeline runs: strictly improving valid results and BFS-verified optimum");
    }

    private static void VerifyResult(CubeState start, CubeState target, SolverResult result, int limit)
    {
        Check(result.Found && result.Moves.Count <= limit && result.States.Count == result.Moves.Count + 1,
            $"Invalid result: {result.Message}");
        var state = start;
        Check(result.States[0] == start, "Result changed the start state.");
        for (var i = 0; i < result.Moves.Count; i++)
        {
            state = state.Apply(result.Moves[i]);
            Check(state == result.States[i + 1], "Preview states do not match the moves.");
        }
        Check(state == target, "Result does not reach all 54 target stickers.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
