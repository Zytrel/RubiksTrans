namespace RubiksTrans;

/// <summary>Summary of one pipeline run: the best solution shown and whether its length is proven minimal.</summary>
public sealed record SolvePipelineOutcome(SolverResult? Best, bool ProvenOptimal, bool Canceled, long ExactNodes);

/// <summary>
/// The solve flow used by the main window, independent of any UI. Every result that should be shown
/// is passed to <see cref="ShowResult"/> (in order); free-text remarks for the solution panel go to
/// <see cref="Note"/>. Callbacks run on the solving thread; UI callers must marshal them.
/// </summary>
public sealed class SolvePipeline
{
    private const int ExactPrecheckDepth = 7;

    public Action<SolverResult>? ShowResult { get; init; }
    public Action<string>? Note { get; init; }
    public Action<string>? Log { get; init; }
    public IProgress<SolverProgress>? Progress { get; init; }

    public SolvePipelineOutcome Run(CubeState start, CubeState target, int maxDepth, int quickMaxMoves, CancellationToken token)
    {
        var twoPhaseSolver = new TwoPhaseReductionSolver();
        var quickSolver = new QuickBeamCubeSolver();
        var optimalSolver = new OptimalCubeSolver();
        long exactNodes = 0;

        var precheckDepth = Math.Min(maxDepth, ExactPrecheckDepth);
        if (precheckDepth > 0)
        {
            Log?.Invoke($"Exact precheck started up to depth {precheckDepth}.");
            var precheckResult = optimalSolver.Solve(start, target, precheckDepth, Progress, Log, token);
            exactNodes += Nodes(precheckResult);
            if (precheckResult.Found || token.IsCancellationRequested)
            {
                ShowResult?.Invoke(precheckResult);
                return new(precheckResult.Found ? precheckResult : null, precheckResult.Found, !precheckResult.Found, exactNodes);
            }

            Log?.Invoke("Exact precheck did not find a short solution; fast two-phase solver continues.");
        }

        var quickResult = twoPhaseSolver.Solve(start, target, quickMaxMoves, Progress, Log, token);
        if (!quickResult.Found && !token.IsCancellationRequested)
            quickResult = quickSolver.Solve(start, target, quickMaxMoves, Progress, Log, token);

        if (quickResult.Found)
        {
            ShowResult?.Invoke(quickResult);
            if (quickResult.Moves.Count == 0) return new(quickResult, true, false, exactNodes);
        }

        var best = quickResult.Found ? quickResult : null;
        if (token.IsCancellationRequested)
        {
            Note?.Invoke("Canceled.");
            return new(best, false, true, exactNodes);
        }

        var refinementDepth = quickResult.Found ? Math.Min(maxDepth, quickResult.Moves.Count - 1) : maxDepth;
        Log?.Invoke($"Exact face-turn search started up to depth {refinementDepth}, with physical center alignment where needed.");
        var result = optimalSolver.Solve(start, target, refinementDepth, Progress, Log, token);
        exactNodes += Nodes(result);

        if (token.IsCancellationRequested)
        {
            ShowResult?.Invoke(result);
            Log?.Invoke("Exact search canceled; previous solutions remain available.");
            return new(result.Found ? result : best, result.Found, !result.Found, exactNodes);
        }

        if (result.Found || !quickResult.Found)
        {
            ShowResult?.Invoke(result);
            return new(result.Found ? result : null, result.Found, false, exactNodes);
        }

        Log?.Invoke($"Exact search found no shorter solution within depth {refinementDepth}; keeping the fast solution visible.");
        Note?.Invoke($"Exact search found no shorter solution within depth {refinementDepth}; keeping the fast solution above.");
        return new(best, refinementDepth == quickResult.Moves.Count - 1, false, exactNodes);
    }

    private static long Nodes(SolverResult result) =>
        (long)result.FinalProgress.ForwardVisited + result.FinalProgress.BackwardVisited;
}
