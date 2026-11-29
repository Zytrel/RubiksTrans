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

        CheckSimplify();
        foreach (var length in new[] { 1, 2, 3, 4, 5, 8, 12, 15, 20 })
        {
            for (var sample = 0; sample < 12; sample++)
            {
                var start = Walk(CubeState.Solved, length);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var result = twoPhase.Solve(start, CubeState.Solved, 22, null, null, timeout.Token);
                Check(result.Found, $"Two-phase failed for a {length}-move scramble: {result.Message}");
                VerifyResult(start, CubeState.Solved, result, 22);
                CheckNoMergeableTurns(result.Moves);
            }
        }
        var fifteen = "R U F2 D L2 B R2 U' F D2 L B2 U2 R' F'".Split(' ')
            .Aggregate(CubeState.Solved, (state, text) => CubeMove.TryParse(text, out var move) ? state.Apply(move) : throw new Exception(text));
        var fifteenResult = twoPhase.Solve(fifteen, CubeState.Solved, 20, null, null, CancellationToken.None);
        VerifyResult(fifteen, CubeState.Solved, fifteenResult, 20);
        CheckNoMergeableTurns(fifteenResult.Moves);
        Console.WriteLine("PASS two-phase solutions contain no mergeable same-face turns at the phase seam (109 scrambles)");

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

    private static void CheckSimplify()
    {
        string Simplified(string text) => string.Join(' ', CubeMove.Simplify(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(token => CubeMove.TryParse(token, out var move) ? move : throw new Exception(token))));
        Check(Simplified("F2 U' R R2") == "F2 U' R'", "Simplify: R R2 must merge to R'.");
        Check(Simplified("U' F F2 D2") == "U' F' D2", "Simplify: F F2 must merge to F'.");
        Check(Simplified("R R'") == "", "Simplify: R R' must cancel.");
        Check(Simplified("U D U'") == "D", "Simplify: U D U' must reduce to D.");
        Check(Simplified("R U U' R") == "R2", "Simplify: R U U' R must reduce to R2.");
        Check(Simplified("R L2 R2 L2 F") == "R' F", "Simplify: same-axis runs must merge across the opposite face.");
        Check(Simplified("R x R'") == "R x R'", "Simplify: cube rotations must act as barriers.");
        Check(Simplified("R U F") == "R U F", "Simplify: independent turns must stay unchanged.");
        var random = new Random(99);
        for (var sample = 0; sample < 200; sample++)
        {
            var moves = Enumerable.Range(0, 1 + random.Next(25)).Select(_ => CubeMove.All[random.Next(18)]).ToList();
            var simplified = CubeMove.Simplify(moves);
            Check(simplified.Count <= moves.Count, "Simplify made a sequence longer.");
            Check(moves.Aggregate(CubeState.Solved, (s, m) => s.Apply(m)) == simplified.Aggregate(CubeState.Solved, (s, m) => s.Apply(m)),
                "Simplify changed the resulting cube state.");
            CheckNoMergeableTurns(simplified);
        }
        Console.WriteLine("PASS move simplification: fixed cases and 200 random sequences keep the state and leave nothing mergeable");
    }

    /// <summary>No face may appear twice within a run of consecutive turns on one axis.</summary>
    private static void CheckNoMergeableTurns(IReadOnlyList<CubeMove> moves)
    {
        for (var i = 0; i < moves.Count; i++)
        {
            for (var j = i + 1; j < moves.Count && !moves[j].IsWholeCube && !moves[i].IsWholeCube && moves[j].Axis == moves[i].Axis; j++)
                Check(moves[j].Face != moves[i].Face, $"Mergeable turns in solution: {string.Join(' ', moves)}");
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
