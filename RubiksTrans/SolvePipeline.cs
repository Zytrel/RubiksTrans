namespace RubiksTrans;

/// <summary>Summary of one pipeline run: the best solution shown and whether its length is proven minimal.</summary>
public sealed record SolvePipelineOutcome(SolverResult? Best, bool ProvenOptimal, bool Canceled, long ExactNodes);

/// <summary>
/// The solve flow used by the main window, independent of any UI:
/// two-phase first solution (beam search as fallback), then exact IDA* to prove the minimal length
/// while an anytime two-phase search reports shorter solutions for a short while.
/// Every result that should be shown is passed to <see cref="ShowResult"/> in order, each strictly
/// shorter than the previous one; free-text remarks for the solution panel go to <see cref="Note"/>.
/// Callbacks run on solver threads (serialized); UI callers must marshal them.
/// </summary>
public sealed class SolvePipeline
{
    /// <summary>How long the anytime two-phase search may keep improving next to the exact search.</summary>
    public static readonly TimeSpan AnytimeBudget = TimeSpan.FromSeconds(2);

    public Action<SolverResult>? ShowResult { get; init; }
    public Action<string>? Note { get; init; }
    public Action<string>? Log { get; init; }
    public IProgress<SolverProgress>? Progress { get; init; }

    public SolvePipelineOutcome Run(CubeState start, CubeState target, int maxDepth, int quickMaxMoves, CancellationToken token)
    {
        var twoPhaseSolver = new TwoPhaseReductionSolver();
        var optimalSolver = new OptimalCubeSolver();

        var quickResult = twoPhaseSolver.Solve(start, target, quickMaxMoves, Progress, Log, token);
        if (!quickResult.Found && !token.IsCancellationRequested)
            quickResult = new QuickBeamCubeSolver().Solve(start, target, quickMaxMoves, Progress, Log, token);

        if (quickResult.Found)
        {
            ShowResult?.Invoke(quickResult);
            if (quickResult.Moves.Count == 0) return new(quickResult, true, false, 0);
        }

        var gate = new object();
        var best = quickResult.Found ? quickResult : null;
        var closed = false;
        if (token.IsCancellationRequested)
        {
            Note?.Invoke("Canceled.");
            return new(best, false, true, 0);
        }

        // Longest solution still worth finding: one move shorter than the best shown, within maxDepth.
        // Read lock-free by every exact search worker, so kept as a plain volatile length.
        var bestLength = best?.Moves.Count ?? int.MaxValue;
        int Limit() => Math.Min(maxDepth, Volatile.Read(ref bestLength) - 1);

        void Improved(SolverResult result)
        {
            lock (gate)
            {
                if (closed || (best is not null && result.Moves.Count >= best.Moves.Count)) return;
                best = result;
                Volatile.Write(ref bestLength, result.Moves.Count);
                Log?.Invoke($"Anytime two-phase: improved solution with {result.Moves.Count} move(s).");
                ShowResult?.Invoke(result with { Message = $"Improved two-phase solution: {result.Moves.Count} move(s). Optimal search continues." });
            }
        }

        using var anytimeStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        anytimeStop.CancelAfter(AnytimeBudget);
        var anytime = best is null || best.Moves.Count <= 1
            ? Task.CompletedTask
            : Task.Run(() => twoPhaseSolver.SolveAnytime(start, target, best.Moves.Count - 1, Improved, null, null, anytimeStop.Token));

        var refinementDepth = Limit();
        Log?.Invoke($"Exact face-turn search started up to depth {refinementDepth}, with physical center alignment where needed.");
        var result = optimalSolver.Solve(start, target, refinementDepth, Progress, Log, token, Limit);
        anytimeStop.Cancel();
        anytime.Wait(CancellationToken.None);
        long exactNodes = (long)result.FinalProgress.ForwardVisited + result.FinalProgress.BackwardVisited;

        lock (gate)
        {
            closed = true;
            if (token.IsCancellationRequested)
            {
                ShowResult?.Invoke(result);
                Log?.Invoke("Exact search canceled; previous solutions remain available.");
                return new(result.Found ? result : best, result.Found, !result.Found, exactNodes);
            }

            if (result.Found && (best is null || result.Moves.Count < best.Moves.Count))
            {
                ShowResult?.Invoke(result);
                return new(result, true, false, exactNodes);
            }

            if (best is null)
            {
                ShowResult?.Invoke(result);
                return new(null, false, false, exactNodes);
            }

            // The exact search exhausted every length below the best one (unless maxDepth capped it).
            // With cube rotations the face-turn search covers only one alignment, so no optimality claim.
            var proven = best.Moves.Count - 1 <= maxDepth && !best.Moves.Any(move => move.IsWholeCube);
            var depth = Math.Min(maxDepth, best.Moves.Count - 1);
            var text = proven
                ? $"Exact search proved that no solution shorter than {best.Moves.Count} move(s) exists; the solution above is optimal."
                : $"Exact search found no shorter solution within depth {depth}; keeping the fast solution above.";
            Log?.Invoke(text);
            Note?.Invoke(text);
            return new(best, proven, false, exactNodes);
        }
    }
}
