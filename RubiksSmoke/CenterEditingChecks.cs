using RubiksTrans;

static class CenterEditingChecks
{
    private static readonly int[] Centers = [4, 13, 22, 31, 40, 49];
    public static void Run()
    {
        var four = string.Concat("WRGYOB".Select(color => new string(color, 16))).ToCharArray();
        (four[5], four[21]) = (four[21], four[5]);
        Check(CubeState.HasValid4x4Centers(new string(four), out _), "Mixed 4x4 centers rejected.");
        (four[5], four[0]) = (four[0], four[5]);
        Check(!CubeState.HasValid4x4Centers(new string(four), out _), "Wrong 4x4 center inventory accepted.");
        Console.WriteLine("PASS 4x4 center inventory for mixed faces and incorrect totals");
        var exact = new BidirectionalCubeSolver();
        var twoPhase = new TwoPhaseReductionSolver();
        var beam = new QuickBeamCubeSolver();
        Func<CubeState, CubeState, int, SolverResult>[] solvers =
        [
            (s,t,d) => exact.Solve(s,t,d,null,null,CancellationToken.None),
            (s,t,d) => twoPhase.Solve(s,t,d,null,null,CancellationToken.None),
            (s,t,d) => beam.Solve(s,t,d,null,null,CancellationToken.None)
        ];
        var orientations = new List<CubeState>();
        var queue = new Queue<CubeState>();
        var seen = new HashSet<string>();
        queue.Enqueue(CubeState.Solved);
        while (queue.TryDequeue(out var state))
        {
            if (!seen.Add(state.Stickers)) continue;
            orientations.Add(state);
            foreach (var rotation in CubeMove.Rotations) queue.Enqueue(state.Apply(rotation));
        }
        Check(orientations.Count == 24, "Expected 24 physical orientations.");
        foreach (var rotation in CubeMove.Rotations)
        {
            Check(CubeMove.TryParse(rotation.ToString(), out var parsed) && parsed == rotation, "Rotation parsing failed.");
            Check(CubeState.Solved.Apply(rotation).Apply(rotation.Inverse()) == CubeState.Solved, "Rotation inverse failed.");
        }
        foreach (var orientation in orientations)
        {
            Check(orientation.IsValidSolverInput3x3(out var reason), $"Physical orientation rejected: {reason}");
            foreach (var solve in solvers)
            {
                Verify(orientation, CubeState.Solved, solve(orientation,CubeState.Solved,2),2);
                var turned = orientation.Apply(new(CubeFace.R, 1));
                Verify(turned, orientation, solve(turned, orientation, 1), 1);
            }
        }
        Console.WriteLine("PASS all 24 center orientations, all three solvers, rotation notation and inverses");

        var validCount = 0;
        var reachableCenterEdits = new List<CubeState>();
        foreach (var colors in Permute("WRGYOB"))
        {
            var stickers = CubeState.Solved.Stickers.ToCharArray();
            for (var i=0;i<6;i++) stickers[Centers[i]]=colors[i];
            var edited = new CubeState(new string(stickers));
            var valid = edited.IsValidSolverInput3x3(out _);
            if (valid) { validCount++; reachableCenterEdits.Add(edited); }
            foreach (var solve in solvers)
            {
                Check(solve(edited,CubeState.Solved,0).Found == (edited == CubeState.Solved), "False zero-move success.");
                if (!valid) Check(!solve(edited,CubeState.Solved,20).Found, "Impossible center arrangement accepted.");
            }
        }
        Check(validCount == 12, $"Expected 12 reachable center-only arrangements, got {validCount}.");
        Console.WriteLine("PASS all 720 painted center permutations: physical validity and no false success");
        var centerOnly = CubeState.Solved.WithCentersFrom(CubeState.Solved.Apply(new(CubeFace.R,2,true)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var actual = twoPhase.Solve(centerOnly,CubeState.Solved,20,null,null,timeout.Token);
        Verify(centerOnly,CubeState.Solved,actual,20);
        Console.WriteLine($"PASS genuine center-only solve: {string.Join(' ',actual.Moves)}");
        foreach (var input in reachableCenterEdits)
        {
            using var caseTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var solution = twoPhase.Solve(input, CubeState.Solved, 20, null, null, caseTimeout.Token);
            Verify(input, CubeState.Solved, solution, 20);
        }
        Console.WriteLine("PASS all 12 physically reachable center-only arrangements solved within 20 moves");
        var scramble = CubeState.Solved.Apply(new(CubeFace.R,1)).Apply(new(CubeFace.U,1)).Apply(new(CubeFace.F,2));
        foreach (var rotation in CubeMove.Rotations)
        {
            var input = scramble.Apply(rotation);
            Check(input.IsValidSolverInput3x3(out var reason), $"Rotated scramble rejected: {reason}");
            foreach (var solve in solvers)
            {
                Verify(input,CubeState.Solved,solve(input,CubeState.Solved,8),8);
                var target = CubeState.Solved.Apply(rotation);
                Verify(input,target,solve(input,target,8),8);
            }
        }
        Console.WriteLine("PASS rotated scrambles and targets: all 54 stickers and every preview state");
        foreach (var indices in new[] { new[] {5,10}, new[] {8,9,20}, new[] {9,20} })
        {
            var bad = CubeState.Solved.Stickers.ToCharArray();
            var first=bad[indices[0]];
            for(var i=0;i<indices.Length-1;i++) bad[indices[i]]=bad[indices[i+1]];
            bad[indices[^1]]=first;
            Check(!new CubeState(new string(bad)).IsValidSolverInput3x3(out _), "Impossible edge flip, corner twist or mirrored corner accepted.");
        }
        Console.WriteLine("PASS impossible twists, flips and mirrored corners rejected");
    }
    private static void Verify(CubeState start,CubeState target,SolverResult result,int limit)
    {
        Check(result.Found,$"No physical solution: {result.Message}");
        Check(result.Moves.Count<=limit && result.States.Count==result.Moves.Count+1,"Invalid move/state count.");
        var replay=start;
        Check(result.States[0]==start,"Preview changed input.");
        for(var i=0;i<result.Moves.Count;i++)
        {
            replay=replay.Apply(result.Moves[i]);
            Check(result.States[i+1]==replay,"Preview does not match physical moves.");
        }
        Check(replay==target,"Solution does not match all 54 target stickers.");
    }
    private static IEnumerable<string> Permute(string colors)
    {
        if(colors.Length==0) { yield return ""; yield break; }
        for(var i=0;i<colors.Length;i++)
            foreach(var rest in Permute(colors.Remove(i,1))) yield return colors[i]+rest;
    }
    private static void Check(bool condition,string message)
    {
        if(!condition) throw new Exception(message);
    }
}
