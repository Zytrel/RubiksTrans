using System.Diagnostics;
using RubiksTrans;

static class SolverBenchmarks
{
    public static void Run()
    {
        CubeState State(string moves) => moves.Split(' ').Aggregate(CubeState.Solved,
            (state, text) => CubeMove.TryParse(text, out var move) ? state.Apply(move) : throw new Exception(text));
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
        var twenty = State("R U2 F' L2 D B2 R' U F2 D' L B U' R2 F D2 B' L' U2 R");
        Measure("quick-15", token => quick.Solve(fifteen,CubeState.Solved,20,null,null,token),15);
        Measure("quick-20", token => quick.Solve(twenty,CubeState.Solved,20,null,null,token),15);
        var nine = State("R U F2 D L2 B R2 U' F");
        var optimal = new OptimalCubeSolver();
        Measure("exact-9-cold", token => optimal.Solve(nine,CubeState.Solved,9,null,null,token),15);
        Measure("exact-9-warm", token => optimal.Solve(nine,CubeState.Solved,9,null,null,token),2);
        var eleven = State("R U F2 D L2 B R2 U' F D2 L");
        Measure("exact-11", token => optimal.Solve(eleven,CubeState.Solved,11,null,null,token),2);
    }
}
