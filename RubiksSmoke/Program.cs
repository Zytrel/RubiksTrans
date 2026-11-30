using System.Diagnostics;
using System.Reflection;
using RubiksTrans;

if (args.Contains("--benchmark")) { SolverBenchmarks.Run(); return; }
if (args.Contains("--cube4")) { Cube4Checks.Run(args); return; }
if (args.Contains("--table-load")) { SolverBenchmarks.LoadTablesOnce(); return; }

if (args.Contains("--centers-only"))
{
    CenterEditingChecks.Run();
    return;
}

static CubeState Scramble(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
    .Aggregate(CubeState.Solved, (state, text) => CubeMove.TryParse(text, out var move)
        ? state.Apply(move) : throw new Exception($"Invalid test move: {text}"));

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static void Verify(CubeState start, IReadOnlyList<CubeMove> moves, int limit)
{
    Check(moves.Count <= limit, "Move limit exceeded.");
    Check(moves.Aggregate(start, (state, move) => state.Apply(move)) == CubeState.Solved,
        "Returned moves do not solve the input state.");
}

var phase2 = typeof(TwoPhaseReductionSolver).GetMethod("SolvePhase2", BindingFlags.NonPublic | BindingFlags.Static)!;
List<CubeMove>? RunPhase2(CubeState state, int limit, IProgress<SolverProgress>? progress, CancellationToken token) =>
    (List<CubeMove>?)phase2.Invoke(null, [state, limit, Stopwatch.StartNew(), progress, token]);

var g1 = Scramble("R2 U F2 D' L2 U2 B2 D R2 U' F2 D2 L2 U B2");
var coldCancel = new CancellationTokenSource();
var coldProgress = new InlineProgress(p =>
{
    if (p.Message.Contains("building phase 2 corner pruning")) coldCancel.Cancel();
});
var timer = Stopwatch.StartNew();
Check(RunPhase2(g1, 18, coldProgress, coldCancel.Token) is null, "Cold table build ignored cancellation.");
Check(coldCancel.IsCancellationRequested, "Cold table cancellation path was not reached.");
Console.WriteLine($"PASS cold table cancellation: {timer.Elapsed.TotalSeconds:F3}s");

timer.Restart();
var moves = RunPhase2(g1, 18, new InlineProgress(p => Console.WriteLine(p.Message)), CancellationToken.None);
Check(moves is not null, "Phase 2 failed after canceled table build.");
Verify(g1, moves!, 18);
Console.WriteLine($"PASS cold phase 2 retry: {timer.Elapsed.TotalSeconds:F3}s, {moves!.Count} moves, memory {GC.GetTotalMemory(true) / 1_048_576.0:F1} MiB");

var random = new Random(251022);
var reducedMoves = CubeMove.All.Where(m => m.Face is CubeFace.U or CubeFace.D || m.Turns == 2).ToArray();
timer.Restart();
for (var sample = 0; sample < 30; sample++)
{
    var state = CubeState.Solved;
    for (var i = 0; i < 20; i++) state = state.Apply(reducedMoves[random.Next(reducedMoves.Length)]);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var solution = RunPhase2(state, 18, null, timeout.Token);
    Check(solution is not null, $"Phase 2 random sample {sample} failed/timed out.");
    Verify(state, solution!, 18);
}
Console.WriteLine($"PASS 30 phase 2 random states: {timer.Elapsed.TotalSeconds:F3}s");

Check(RunPhase2(Scramble("R2"), 0, null, CancellationToken.None) is null, "Zero limit ignored.");
Check(RunPhase2(Scramble("R2"), 1, null, CancellationToken.None)!.Count == 1, "One-move phase 2 failed.");
var activeCancel = new CancellationTokenSource();
var activeProgress = new InlineProgress(p =>
{
    if (p.Message.Contains("phase 2 IDA*")) activeCancel.Cancel();
});
Check(RunPhase2(g1, 18, activeProgress, activeCancel.Token) is null, "Active phase 2 cancellation ignored.");
Console.WriteLine("PASS phase 2 limits and active cancellation");

if (args.Contains("--phase2-only")) return;
Console.WriteLine("Building/loading phase 1 tables for full pipeline tests...");
var readCoordinates = typeof(TwoPhaseReductionSolver).GetMethod("ReadPhase1Coordinates", BindingFlags.NonPublic | BindingFlags.Static)!;
var lazyTransitions = typeof(TwoPhaseReductionSolver).GetField("Phase1Transitions", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
var transitions = lazyTransitions.GetType().GetProperty("Value")!.GetValue(lazyTransitions)!;
var coordinateNames = new[] { "Corners", "Edges", "Slice" };
// Compare the coordinate transitions against independent sticker permutations,
// including states in which U/D edges occupy the middle slice.
var walked = CubeState.Solved;
for (var sample = 0; sample < 100; sample++)
{
    walked = walked.Apply(CubeMove.All[random.Next(CubeMove.All.Count)]);
    var before = readCoordinates.Invoke(null, [walked])!;
    for (var m = 0; m < CubeMove.All.Count; m++)
    {
        var after = readCoordinates.Invoke(null, [walked.Apply(CubeMove.All[m])])!;
        foreach (var name in coordinateNames)
        {
            var property = before.GetType().GetProperty(name)!;
            var from = (int)property.GetValue(before)!;
            var expected = (int)property.GetValue(after)!;
            var table = (int[])transitions.GetType().GetProperty(name)!.GetValue(transitions)!;
            Check(table[from * 18 + m] == expected, $"Phase 1 {name} transition differs from sticker moves.");
        }
    }
}
Console.WriteLine("PASS 5,400 phase 1 coordinate transitions against sticker moves");
var fullCases = new[]
{
    "R U F2",
    "R U F2 D L2 B R2 U' F D2 L B2 U2 R' F'",
    "R U2 F' L2 D B2 R' U F2 D' L B U' R2 F D2 B' L' U2 R",
};
var solver = new TwoPhaseReductionSolver();
foreach (var scramble in fullCases)
{
    var state = Scramble(scramble);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
    timer.Restart();
    var progressEvents = 0;
    var result = solver.Solve(state, CubeState.Solved, 20, new InlineProgress(_ => progressEvents++),
        text => { if (!text.Contains("G1 candidate") && !text.Contains("Intermediate")) Console.WriteLine(text); }, timeout.Token);
    Check(result.Found, $"Full solve failed: {result.Message}");
    Verify(state, result.Moves, 20);
    Check(result.States.Count == result.Moves.Count + 1 && result.States[^1] == CubeState.Solved,
        "Solution state reconstruction failed.");
    Console.WriteLine($"PASS full {scramble.Split(' ').Length}-move scramble: {timer.Elapsed.TotalSeconds:F3}s, solution {result.Moves.Count} moves");
    Check(progressEvents < 100 + timer.Elapsed.TotalSeconds * 10, "Search is flooding UI progress callbacks.");
}
using var canceled = new CancellationTokenSource();
canceled.Cancel();
var canceledResult = solver.Solve(g1, CubeState.Solved, 20, null, null, canceled.Token);
Check(!canceledResult.Found && canceledResult.Message.Contains("canceled"), "Public cancellation result incorrect.");
using var duringSearch = new CancellationTokenSource();
var cancelOnPhase2 = new InlineProgress(p =>
{
    if (p.Message.Contains("phase 2 IDA*")) duringSearch.Cancel();
});
var interrupted = solver.Solve(g1, CubeState.Solved, 20, cancelOnPhase2, null, duringSearch.Token);
Check(duringSearch.IsCancellationRequested && !interrupted.Found && interrupted.Message.Contains("canceled"),
    "Public Phase 2 cancellation did not return a canceled result.");
Check(!solver.Solve(Scramble("R2"), CubeState.Solved, 0, null, null, CancellationToken.None).Found,
    "Public zero limit ignored.");
Check(solver.Solve(CubeState.Solved, CubeState.Solved, 0, null, null, CancellationToken.None).Found,
    "Solved input failed.");
Console.WriteLine("PASS public cancellation");
OptimalSearchChecks.Run();
PipelineChecks.Run();
CenterEditingChecks.Run();
Console.WriteLine("All checks passed.");

sealed class InlineProgress(Action<SolverProgress> report) : IProgress<SolverProgress>
{
    public void Report(SolverProgress value) => report(value);
}
