using System.Diagnostics;

namespace RubiksTrans;

public sealed record SolverProgress(
    TimeSpan Elapsed,
    int ForwardDepth,
    int BackwardDepth,
    int ForwardVisited,
    int BackwardVisited,
    int CurrentFrontier,
    int SolutionsFound,
    string Message);

public sealed record SolverResult(
    bool Found,
    IReadOnlyList<CubeMove> Moves,
    IReadOnlyList<CubeState> States,
    SolverProgress FinalProgress,
    string Message);

internal static class SolverCenterHandling
{
    public static SolverResult Solve(
        CubeState start, CubeState target, int maxMoves, IProgress<SolverProgress>? progress, Action<string>? log,
        CancellationToken cancellationToken, Func<CubeState, CubeState, int, SolverResult> search) =>
        Solve(start, target, maxMoves, progress, log, cancellationToken, (a, b, depth, _) => search(a, b, depth));

    /// <summary>
    /// Aligns centers, runs <paramref name="search"/> on the standardized pair and turns its result into
    /// a physical, verified solution. The search also receives that completion step, so it can publish
    /// intermediate results (e.g. anytime improvements) in the same physical form.
    /// </summary>
    public static SolverResult Solve(
        CubeState start, CubeState target, int maxMoves, IProgress<SolverProgress>? progress, Action<string>? log,
        CancellationToken cancellationToken, Func<CubeState, CubeState, int, Func<SolverResult, SolverResult>, SolverResult> search)
    {
        var stopwatch = Stopwatch.StartNew();
        SolverResult Failure(string message)
        {
            var final = new SolverProgress(stopwatch.Elapsed, 0, 0, 0, 0, 0, 0, message);
            progress?.Report(final);
            log?.Invoke(message);
            return new SolverResult(false, [], [], final, message);
        }
        if (cancellationToken.IsCancellationRequested) return Failure("Search canceled.");
        if (!start.IsValidSolverInput3x3(out var startReason)) return Failure($"Invalid start configuration: {startReason}");
        if (!target.IsValidSolverInput3x3(out var targetReason)) return Failure($"Invalid target configuration: {targetReason}");
        if (!start.TryAlignCentersTo(target, out var alignedStart, out var rotations))
            return Failure("The center arrangements cannot be aligned by physical cube rotations.");
        maxMoves = Math.Max(0, maxMoves);
        if (rotations.Count > maxMoves)
            return Failure($"Center alignment needs {rotations.Count} cube rotation(s), exceeding the move limit {maxMoves}.");
        if (rotations.Count > 0)
            log?.Invoke($"Physical center alignment: {string.Join(' ', rotations)}. Rotations count toward the move limit.");

        SolverResult Complete(SolverResult result)
        {
            if (!result.Found)
                return result;
            var moves = rotations.Concat(result.Moves).ToArray();
            var states = new List<CubeState> { start };
            var replay = start;
            foreach (var move in moves)
            {
                replay = replay.Apply(move);
                states.Add(replay);
            }
            if (replay != target || moves.Length > maxMoves)
                return Failure("Solver verification failed: the returned moves do not match the complete target within the move limit.");
            var message = rotations.Count > 0
                ? $"Physical solution found: {moves.Length} move(s), including {rotations.Count} cube rotation(s). Global optimality with rotations is not established."
                : result.Message;
            var finalProgress = result.FinalProgress with { Elapsed = stopwatch.Elapsed, ForwardDepth = moves.Length, Message = message };
            if (rotations.Count > 0)
            {
                progress?.Report(finalProgress);
                log?.Invoke($"Complete physical solution: {string.Join(' ', moves)}");
            }
            return result with
            {
                Moves = moves, States = states, Message = message, FinalProgress = finalProgress
            };
        }

        // Change only internal color names, consistently across both states.
        // Returned operations are actual rotations followed by actual face turns.
        return Complete(search(alignedStart.InStandardCenterColorFrame(), target.InStandardCenterColorFrame(),
            maxMoves - rotations.Count, Complete));
    }
}

public sealed class BidirectionalCubeSolver
{
    private sealed record SearchNode(string? Previous, CubeMove? Move);

    public SolverResult Solve(
        CubeState start, CubeState target, int maxDepth,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken) =>
        SolverCenterHandling.Solve(start, target, maxDepth, progress, log, cancellationToken,
            (searchStart, searchTarget, remaining) => SolveCore(searchStart, searchTarget, remaining, progress, log, cancellationToken));

    private SolverResult SolveCore(
        CubeState start,
        CubeState target,
        int maxDepth,
        IProgress<SolverProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var forwardVisited = new Dictionary<string, SearchNode>
        {
            [start.Stickers] = new(null, null)
        };
        var backwardVisited = new Dictionary<string, SearchNode>
        {
            [target.Stickers] = new(null, null)
        };
        var forwardFrontier = new Queue<string>();
        var backwardFrontier = new Queue<string>();
        forwardFrontier.Enqueue(start.Stickers);
        backwardFrontier.Enqueue(target.Stickers);

        var forwardDepth = 0;
        var backwardDepth = 0;
        var solutionsFound = 0;

        if (start == target)
        {
            var final = Report(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, 1, 1, "Start and target are identical.", progress);
            log?.Invoke("Intermediate solution 0 found: already at the target state.");
            return new SolverResult(true, [], [start], final, "Start and target are identical.");
        }

        Report(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, 1, 0, "Search started with axis move pruning enabled.", progress);

        while (forwardFrontier.Count > 0 && backwardFrontier.Count > 0 && forwardDepth + backwardDepth < maxDepth)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CanceledResult(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, forwardFrontier.Count + backwardFrontier.Count, solutionsFound, progress);
            }

            var expandForward = forwardFrontier.Count <= backwardFrontier.Count;
            if (expandForward)
            {
                forwardDepth++;
                var match = ExpandLayer(
                    forwardFrontier,
                    forwardVisited,
                    backwardVisited,
                    forwardDepth,
                    maxDepth,
                    stopwatch,
                    progress,
                    log,
                    ref solutionsFound,
                    true,
                    cancellationToken);

                if (cancellationToken.IsCancellationRequested)
                {
                    return CanceledResult(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, forwardFrontier.Count + backwardFrontier.Count, solutionsFound, progress);
                }

                if (match is not null)
                {
                    return BuildResult(match, start, target, forwardVisited, backwardVisited, stopwatch, forwardDepth, backwardDepth, solutionsFound, progress, log);
                }
            }
            else
            {
                backwardDepth++;
                var match = ExpandLayer(
                    backwardFrontier,
                    backwardVisited,
                    forwardVisited,
                    backwardDepth,
                    maxDepth,
                    stopwatch,
                    progress,
                    log,
                    ref solutionsFound,
                    false,
                    cancellationToken);

                if (cancellationToken.IsCancellationRequested)
                {
                    return CanceledResult(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, forwardFrontier.Count + backwardFrontier.Count, solutionsFound, progress);
                }

                if (match is not null)
                {
                    return BuildResult(match, start, target, forwardVisited, backwardVisited, stopwatch, forwardDepth, backwardDepth, solutionsFound, progress, log);
                }
            }
        }

        var message = $"No solution found up to depth {maxDepth}.";
        var finalProgress = Report(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, forwardFrontier.Count + backwardFrontier.Count, solutionsFound, message, progress);
        return new SolverResult(false, [], [], finalProgress, message);
    }

    private static string? ExpandLayer(
        Queue<string> frontier,
        Dictionary<string, SearchNode> ownVisited,
        Dictionary<string, SearchNode> otherVisited,
        int depth,
        int maxDepth,
        Stopwatch stopwatch,
        IProgress<SolverProgress>? progress,
        Action<string>? log,
        ref int solutionsFound,
        bool forward,
        CancellationToken cancellationToken)
    {
        var nodesInLayer = frontier.Count;
        var sideName = forward ? "Start side" : "Target side";
        log?.Invoke($"{sideName}: expanding depth {depth} with {nodesInLayer:N0} states.");

        for (var i = 0; i < nodesInLayer; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                log?.Invoke("Search canceled.");
                return null;
            }

            var currentKey = frontier.Dequeue();
            var current = new CubeState(currentKey);
            var previousMove = ownVisited[currentKey].Move;

            foreach (var move in CubeMove.AllowedAfter(previousMove, forward))
            {
                var next = current.Apply(move);
                if (ownVisited.ContainsKey(next.Stickers))
                {
                    continue;
                }

                ownVisited[next.Stickers] = new SearchNode(currentKey, move);
                frontier.Enqueue(next.Stickers);

                if (otherVisited.ContainsKey(next.Stickers))
                {
                    solutionsFound++;
                    log?.Invoke($"Meeting state found at combined depth <= {maxDepth}: {CubeState.ToPrettyString(next)}");
                    return next.Stickers;
                }
            }

            if (i % 2048 == 0)
            {
                Report(stopwatch, forward ? depth : 0, forward ? 0 : depth, ownVisited.Count, otherVisited.Count, frontier.Count, solutionsFound, $"{sideName}: processed {i:N0}/{nodesInLayer:N0}.", progress);
            }
        }

        Report(stopwatch, forward ? depth : 0, forward ? 0 : depth, ownVisited.Count, otherVisited.Count, frontier.Count, solutionsFound, $"{sideName}: depth {depth} completed.", progress);
        return null;
    }

    private static SolverResult CanceledResult(
        Stopwatch stopwatch,
        int forwardDepth,
        int backwardDepth,
        int forwardVisited,
        int backwardVisited,
        int currentFrontier,
        int solutionsFound,
        IProgress<SolverProgress>? progress)
    {
        const string message = "Search canceled.";
        var final = Report(stopwatch, forwardDepth, backwardDepth, forwardVisited, backwardVisited, currentFrontier, solutionsFound, message, progress);
        return new SolverResult(false, [], [], final, message);
    }

    private static SolverResult BuildResult(
        string meetingState,
        CubeState start,
        CubeState target,
        Dictionary<string, SearchNode> forwardVisited,
        Dictionary<string, SearchNode> backwardVisited,
        Stopwatch stopwatch,
        int forwardDepth,
        int backwardDepth,
        int solutionsFound,
        IProgress<SolverProgress>? progress,
        Action<string>? log)
    {
        var moves = new List<CubeMove>();
        var cursor = meetingState;

        while (forwardVisited[cursor].Previous is not null)
        {
            var node = forwardVisited[cursor];
            moves.Add(node.Move!.Value);
            cursor = node.Previous!;
        }

        moves.Reverse();
        cursor = meetingState;

        while (backwardVisited[cursor].Previous is not null)
        {
            var node = backwardVisited[cursor];
            moves.Add(node.Move!.Value.Inverse());
            cursor = node.Previous!;
        }

        var states = new List<CubeState> { start };
        var state = start;
        for (var i = 0; i < moves.Count; i++)
        {
            state = state.Apply(moves[i]);
            states.Add(state);
            log?.Invoke($"Intermediate solution {i + 1} found: {moves[i]} -> {CubeState.ToPrettyString(state)}");
        }

        var message = $"Shortest path found within the search depth: {moves.Count} move(s).";
        var final = Report(stopwatch, forwardDepth, backwardDepth, forwardVisited.Count, backwardVisited.Count, 0, solutionsFound, message, progress);
        return new SolverResult(true, moves, states, final, message);
    }

    private static SolverProgress Report(
        Stopwatch stopwatch,
        int forwardDepth,
        int backwardDepth,
        int forwardVisited,
        int backwardVisited,
        int currentFrontier,
        int solutionsFound,
        string message,
        IProgress<SolverProgress>? progress)
    {
        var snapshot = new SolverProgress(stopwatch.Elapsed, forwardDepth, backwardDepth, forwardVisited, backwardVisited, currentFrontier, solutionsFound, message);
        progress?.Report(snapshot);
        return snapshot;
    }
}

public sealed partial class TwoPhaseReductionSolver
{
    private const int CacheVersion = 2;
    private const int CornerOrientationCount = 2_187;
    private const int EdgeOrientationCount = 2_048;
    private const int SliceCombinationCount = 495;
    private const int MaxPhase2Depth = 18;
    private const byte Unvisited = byte.MaxValue;
    private static readonly IReadOnlyList<CubeMove> Phase2Moves =
    [
        new(CubeFace.U, 1), new(CubeFace.U, 2), new(CubeFace.U, 3),
        new(CubeFace.D, 1), new(CubeFace.D, 2), new(CubeFace.D, 3),
        new(CubeFace.R, 2), new(CubeFace.L, 2), new(CubeFace.F, 2), new(CubeFace.B, 2)
    ];

    private static readonly int[][] CornerFacelets =
    [
        [8, 9, 20], [6, 18, 38], [0, 36, 47], [2, 45, 11],
        [29, 26, 15], [27, 44, 24], [33, 53, 42], [35, 17, 51]
    ];

    private static readonly int[][] EdgeFacelets =
    [
        [5, 10], [7, 19], [3, 37], [1, 46],
        [32, 16], [28, 25], [30, 43], [34, 52],
        [23, 12], [21, 41], [50, 39], [48, 14]
    ];

    private static readonly Dictionary<string, int> EdgeCubies = BuildEdgeCubies();
    private static readonly int[] EdgeCubiesByColorMask = BuildEdgeColorMasks();
    private static readonly Lazy<Phase1PruningTables> Phase1Tables = new(BuildPhase1PruningTables, LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed record Phase1PruningTables(byte[] CornerSlice, byte[] EdgeSlice);

    public SolverResult Solve(
        CubeState start, CubeState target, int maxQuickMoves,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken) =>
        SolverCenterHandling.Solve(start, target, maxQuickMoves, progress, log, cancellationToken,
            (searchStart, searchTarget, remaining) => SolveCore(searchStart, searchTarget, remaining, null, progress, log, cancellationToken));

    /// <summary>
    /// Anytime variant: keeps deepening phase 1 after each solution and searches only for strictly
    /// shorter ones, passing every improvement (physical, verified) to <paramref name="improved"/>
    /// immediately. Runs until no shorter two-phase solution exists within the limit or canceled;
    /// the returned result is the best one found.
    /// </summary>
    public SolverResult SolveAnytime(
        CubeState start, CubeState target, int maxMoves, Action<SolverResult> improved,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken) =>
        SolverCenterHandling.Solve(start, target, maxMoves, progress, log, cancellationToken,
            (searchStart, searchTarget, remaining, complete) => SolveCore(searchStart, searchTarget, remaining,
                core => { var physical = complete(core); if (physical.Found) improved(physical); },
                progress, log, cancellationToken));

    private sealed class Phase1Search(
        Phase1PruningTables tables, Phase1MoveTables transitions, Stopwatch stopwatch,
        SearchFeedback feedback, CancellationToken token, Func<IReadOnlyList<CubeMove>, bool> solved)
    {
        public readonly Phase1PruningTables Tables = tables;
        public readonly Phase1MoveTables Transitions = transitions;
        public readonly Stopwatch Stopwatch = stopwatch;
        public readonly SearchFeedback Feedback = feedback;
        public readonly CancellationToken Token = token;
        /// <summary>Receives each complete solution; returns true to stop the search.</summary>
        public readonly Func<IReadOnlyList<CubeMove>, bool> Solved = solved;
        public readonly List<CubeMove> Prefix = [];
        /// <summary>Longest total solution still of interest (inclusive).</summary>
        public int Limit;
        public int Nodes;
    }

    private SolverResult SolveCore(
        CubeState start,
        CubeState target,
        int maxQuickMoves,
        Action<SolverResult>? improved,
        IProgress<SolverProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (start == target)
        {
            var final = Report(stopwatch, 0, 1, 0, "Two-phase solver: start and target are identical.", progress);
            return new SolverResult(true, [], [start], final, "Two-phase solution: start and target are identical.");
        }

        maxQuickMoves = Math.Max(0, maxQuickMoves);
        if (cancellationToken.IsCancellationRequested)
            return CanceledResult(stopwatch, 0, 0, 0, progress);
        log?.Invoke("Two-phase solver: building/loading phase 1 pruning tables.");
        var tables = Phase1Tables.Value;
        var transitions = Phase1Transitions.Value;
        log?.Invoke(improved is null
            ? "Two-phase solver: phase 1 IDA* reduction toward G1 started."
            : $"Two-phase solver: searching for solutions shorter than {maxQuickMoves + 1} move(s).");

        // Solving start relative to the target against the solved cube is equivalent and lets the
        // solved-cube coordinates and tables serve arbitrary targets.
        var relative = target == CubeState.Solved ? start : start.RelativeTo(target);
        SolverResult? best = null;
        Phase1Search? search = null;
        search = new Phase1Search(tables, transitions, stopwatch, new SearchFeedback(progress, log, stopwatch, relative),
            cancellationToken, moves =>
            {
                var result = BuildResult(start, target, moves, stopwatch, search!.Nodes, improved is null ? progress : null, log);
                if (!result.Found) return false;
                best = result;
                if (improved is null) return true;
                improved(result);
                search.Limit = moves.Count - 1;
                return false;
            }) { Limit = maxQuickMoves };
        var coordinates = ReadPhase1Coordinates(relative);
        var initialHeuristic = Phase1Heuristic(coordinates, tables);
        for (var depth = initialHeuristic; depth <= search.Limit; depth++)
        {
            if (cancellationToken.IsCancellationRequested)
                return best ?? CanceledResult(stopwatch, depth, 0, search.Nodes, progress);

            if (improved is null)
            {
                Report(stopwatch, depth, 0, search.Nodes, $"Two-phase solver: phase 1 searching up to {depth} move(s).", progress);
                log?.Invoke($"Two-phase solver: phase 1 searching up to {depth} move(s).");
            }

            if (SearchPhase1(coordinates, depth, 18, search))
                return best!;
        }

        if (best is not null)
            return best;
        if (cancellationToken.IsCancellationRequested)
            return CanceledResult(stopwatch, maxQuickMoves, 0, search.Nodes, progress);
        if (improved is not null)
            return new SolverResult(false, [], [], Report(stopwatch, maxQuickMoves, 0, search.Nodes, "Two-phase solver: no shorter two-phase solution.", null),
                "Two-phase solver found no shorter solution.");
        var finalProgress = Report(stopwatch, maxQuickMoves, 0, search.Nodes, "Two-phase solver: no quick two-phase solution within the configured move limit.", progress);
        log?.Invoke("Two-phase solver: no quick two-phase solution within the configured move limit; heuristic fallback continues.");
        return new SolverResult(false, [], [], finalProgress, "Two-phase solver did not find a first solution.");
    }

    /// <param name="previousMove">Index into <see cref="CubeMove.All"/> of the last move, 18 for none.</param>
    private static bool SearchPhase1(Phase1Coordinates coordinates, int remainingDepth, int previousMove, Phase1Search search)
    {
        if (search.Token.IsCancellationRequested)
            return false;
        search.Nodes++;
        if ((search.Nodes & 65535) == 0)
            Report(search.Stopwatch, search.Prefix.Count + remainingDepth, 0, search.Nodes,
                $"Two-phase solver: phase 1 searched {search.Nodes:N0} nodes.", search.Feedback);

        var heuristic = Phase1Heuristic(coordinates, search.Tables);
        if (heuristic > remainingDepth)
            return false;

        // Shorter G1 prefixes were already tested by preceding IDA* bounds. A prefix whose last move
        // keeps G1 was in G1 one move earlier; its phase 2 search already covered this candidate.
        if (heuristic == 0 && remainingDepth == 0 && (previousMove == 18 || !IsPhase2Move(previousMove)))
        {
            var remainingQuickMoves = Math.Min(MaxPhase2Depth, search.Limit - search.Prefix.Count);
            search.Feedback.Candidate(search.Prefix.Count, remainingQuickMoves);
            var phase2Moves = SolvePhase2Candidate(search.Prefix, remainingQuickMoves, search.Stopwatch, search.Feedback, search.Token);
            if (phase2Moves is not null && search.Solved(CubeMove.Simplify(search.Prefix.Concat(phase2Moves))))
                return true;
        }

        if (remainingDepth == 0)
            return false;

        var allowed = AllowedMoveIndices[previousMove];
        for (var i = 0; i < allowed.Length; i++)
        {
            int moveIndex = allowed[i];
            var next = new Phase1Coordinates(
                search.Transitions.Corners[coordinates.Corners * Phase1MoveCount + moveIndex],
                search.Transitions.Edges[coordinates.Edges * Phase1MoveCount + moveIndex],
                search.Transitions.Slice[coordinates.Slice * Phase1MoveCount + moveIndex]);
            search.Prefix.Add(CubeMove.All[moveIndex]);
            if (SearchPhase1(next, remainingDepth - 1, moveIndex, search))
                return true;
            search.Prefix.RemoveAt(search.Prefix.Count - 1);
            // An anytime improvement may have shrunk the limit below this branch's length.
            if (search.Prefix.Count + remainingDepth > search.Limit)
                return false;
        }

        return false;
    }

    /// <summary>U and D turns and half turns of the other faces keep a cube inside G1.</summary>
    private static bool IsPhase2Move(int moveIndex) =>
        moveIndex / 3 is (int)CubeFace.U or (int)CubeFace.D || moveIndex % 3 == 1;

    /// <summary>Move indices allowed after a previous move index (18 = no previous move), axis-pruned.</summary>
    internal static readonly byte[][] AllowedMoveIndices = Enumerable.Range(0, 19)
        .Select(previous => CubeMove.AllowedAfter(previous == 18 ? null : CubeMove.All[previous], forward: true)
            .Select(move => (byte)((int)move.Face * 3 + move.Turns - 1)).ToArray())
        .ToArray();

    private static SolverResult BuildResult(
        CubeState start,
        CubeState target,
        IReadOnlyList<CubeMove> moves,
        Stopwatch stopwatch,
        int visited,
        IProgress<SolverProgress>? progress,
        Action<string>? log)
    {
        var states = new List<CubeState> { start };
        var state = start;
        for (var i = 0; i < moves.Count; i++)
        {
            state = state.Apply(moves[i]);
            states.Add(state);
        }

        if (state != target)
        {
            var failed = Report(stopwatch, moves.Count, 0, visited, "Two-phase solver: internal verification failed.", progress);
            return new SolverResult(false, [], [], failed, "Two-phase solver produced an invalid candidate.");
        }

        var message = $"Fast two-phase reduction solution found: {moves.Count} move(s). Optimal search continues.";
        var final = Report(stopwatch, moves.Count, 0, visited, message, progress);
        log?.Invoke($"Two-phase solver: solution found with {moves.Count} move(s): {string.Join(' ', moves)}");
        return new SolverResult(true, moves, states, final, message);
    }

    private static Phase1PruningTables BuildPhase1PruningTables()
    {
        if (TryLoadPhase1PruningTables(out var cached))
        {
            return cached;
        }

        var moves = Phase1Transitions.Value;
        var tables = new Phase1PruningTables(
            BuildCoordinatePruning(CornerOrientationCount, moves.Corners, moves.Slice),
            BuildCoordinatePruning(EdgeOrientationCount, moves.Edges, moves.Slice));

        TrySavePhase1PruningTables(tables);
        return tables;
    }

    private static bool TryLoadPhase1PruningTables(out Phase1PruningTables tables)
    {
        tables = new Phase1PruningTables([], []);
        try
        {
            var path = Phase1CachePath();
            if (!File.Exists(path))
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (reader.ReadString() != "RubiksTrans.Phase1Pruning" ||
                reader.ReadInt32() != CacheVersion)
            {
                return false;
            }

            var cornerLength = reader.ReadInt32();
            var edgeLength = reader.ReadInt32();
            var expectedCornerLength = CornerOrientationCount * SliceCombinationCount;
            var expectedEdgeLength = EdgeOrientationCount * SliceCombinationCount;
            if (cornerLength != expectedCornerLength || edgeLength != expectedEdgeLength)
            {
                return false;
            }

            var cornerSlice = reader.ReadBytes(cornerLength);
            var edgeSlice = reader.ReadBytes(edgeLength);
            if (cornerSlice.Length != cornerLength || edgeSlice.Length != edgeLength)
            {
                return false;
            }

            tables = new Phase1PruningTables(cornerSlice, edgeSlice);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TrySavePhase1PruningTables(Phase1PruningTables tables)
    {
        try
        {
            var path = Phase1CachePath();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = path + ".tmp";
            using (var stream = File.Create(tempPath))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write("RubiksTrans.Phase1Pruning");
                writer.Write(CacheVersion);
                writer.Write(tables.CornerSlice.Length);
                writer.Write(tables.EdgeSlice.Length);
                writer.Write(tables.CornerSlice);
                writer.Write(tables.EdgeSlice);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Phase1CachePath() => Path.Combine(SolverTables.CacheDirectory, "phase1-pruning-v2.bin");

    private static int CornerOrientationCoordinate(CubeState state)
    {
        var coordinate = 0;
        for (var position = 0; position < CornerFacelets.Length - 1; position++)
        {
            var orientation = 0;
            for (var index = 0; index < 3; index++)
            {
                if (state.Stickers[CornerFacelets[position][index]] is 'W' or 'Y')
                {
                    orientation = index;
                    break;
                }
            }

            coordinate = (coordinate * 3) + orientation;
        }

        return coordinate;
    }

    private static int EdgeOrientationCoordinate(CubeState state)
    {
        var coordinate = 0;
        for (var position = 0; position < EdgeFacelets.Length - 1; position++)
        {
            var edge = EdgeFacelets[position];
            var first = state.Stickers[edge[0]];
            var second = state.Stickers[edge[1]];
            var hasUpDown = first is 'W' or 'Y' || second is 'W' or 'Y';
            // Orientation is relative to the ordered facelet pair, including when
            // a U/D edge occupies the middle slice. Testing physical face names
            // loses that bit and makes the pruning abstraction inconsistent.
            var oriented = hasUpDown
                ? first is 'W' or 'Y'
                : first is 'G' or 'B';

            coordinate = (coordinate * 2) + (oriented ? 0 : 1);
        }

        return coordinate;
    }

    private static int SliceCombinationCoordinate(CubeState state)
    {
        Span<int> positions = stackalloc int[4];
        var count = 0;
        for (var position = 0; position < EdgeFacelets.Length; position++)
        {
            var edge = EdgeFacelets[position];
            var mask = ColorBit(state.Stickers[edge[0]]) | ColorBit(state.Stickers[edge[1]]);
            if (EdgeCubiesByColorMask[mask] >= 8)
            {
                positions[count++] = position;
            }
        }

        if (count != 4)
        {
            return 0;
        }

        var rank = 0;
        var previous = -1;
        var remaining = 4;
        for (var i = 0; i < 4; i++)
        {
            for (var skipped = previous + 1; skipped < positions[i]; skipped++)
            {
                rank += Binomial(11 - skipped, remaining - 1);
            }

            previous = positions[i];
            remaining--;
        }

        return rank;
    }

    private static int Binomial(int n, int k)
    {
        if (k < 0 || k > n)
        {
            return 0;
        }

        if (k == 0 || k == n)
        {
            return 1;
        }

        k = Math.Min(k, n - k);
        var result = 1;
        for (var i = 1; i <= k; i++)
        {
            result = (result * (n - k + i)) / i;
        }

        return result;
    }

    private static bool IsRedundantAfter(CubeMove? previousMove, CubeMove nextMove, bool forward)
    {
        if (previousMove is null)
        {
            return false;
        }

        var previous = previousMove.Value;
        if (previous.Face == nextMove.Face)
        {
            return true;
        }

        return previous.Axis == nextMove.Axis &&
               (forward
                   ? previous.AxisOrder > nextMove.AxisOrder
                   : previous.AxisOrder < nextMove.AxisOrder);
    }

    private static Dictionary<string, int> BuildEdgeCubies()
    {
        var result = new Dictionary<string, int>();
        for (var i = 0; i < EdgeFacelets.Length; i++)
        {
            result[ColorKey(EdgeFacelets[i].Select(index => CubeState.SolvedStickers[index]))] = i;
        }

        return result;
    }

    private static int[] BuildEdgeColorMasks()
    {
        var result = new int[64];
        Array.Fill(result, -1);
        for (var i = 0; i < EdgeFacelets.Length; i++)
        {
            var edge = EdgeFacelets[i];
            result[ColorBit(CubeState.SolvedStickers[edge[0]]) | ColorBit(CubeState.SolvedStickers[edge[1]])] = i;
        }
        return result;
    }

    private static int ColorBit(char color) => color switch
    {
        'W' => 1, 'R' => 2, 'G' => 4, 'Y' => 8, 'O' => 16, 'B' => 32, _ => 0
    };

    private static string ColorKey(IEnumerable<char> colors) =>
        new(colors.OrderBy(static color => color).ToArray());

    private static SolverResult CanceledResult(
        Stopwatch stopwatch,
        int depth,
        int frontier,
        int visited,
        IProgress<SolverProgress>? progress)
    {
        const string message = "Two-phase solver canceled.";
        var final = Report(stopwatch, depth, frontier, visited, message, progress);
        return new SolverResult(false, [], [], final, message);
    }

    private static SolverProgress Report(
        Stopwatch stopwatch,
        int depth,
        int frontier,
        int visited,
        string message,
        IProgress<SolverProgress>? progress)
    {
        var snapshot = new SolverProgress(stopwatch.Elapsed, depth, 0, visited, 0, frontier, 0, message);
        progress?.Report(snapshot);
        return snapshot;
    }
}

public sealed class QuickBeamCubeSolver
{
    private const int BeamWidth = 4_000;

    private sealed record QuickNode(CubeState State, QuickNode? Previous, CubeMove? Move, int Depth, int Score);

    public SolverResult Solve(
        CubeState start, CubeState target, int maxQuickMoves,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken) =>
        SolverCenterHandling.Solve(start, target, maxQuickMoves, progress, log, cancellationToken,
            (searchStart, searchTarget, remaining) => SolveCore(searchStart, searchTarget, remaining, progress, log, cancellationToken));

    private SolverResult SolveCore(
        CubeState start,
        CubeState target,
        int maxQuickMoves,
        IProgress<SolverProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (start == target)
        {
            var final = Report(stopwatch, 0, 1, 0, "Quick solver: start and target are identical.", progress);
            return new SolverResult(true, [], [start], final, "Quick solution: start and target are identical.");
        }

        var root = new QuickNode(start, null, null, 0, Score(start, target, 0));
        var frontier = new List<QuickNode> { root };
        var visited = new HashSet<string> { start.Stickers };
        var bestScore = root.Score;

        log?.Invoke("Quick solver: heuristic beam search started.");
        Report(stopwatch, 0, frontier.Count, visited.Count, "Quick solver: searching for a fast first solution.", progress);

        maxQuickMoves = Math.Max(0, maxQuickMoves);
        for (var depth = 1; depth <= maxQuickMoves; depth++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return CanceledResult(stopwatch, depth - 1, frontier.Count, visited.Count, progress);
            }

            var candidates = new List<QuickNode>(Math.Min(frontier.Count * 15, BeamWidth * 8));
            foreach (var node in frontier)
            {
                foreach (var move in CubeMove.AllowedAfter(node.Move, forward: true))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return CanceledResult(stopwatch, depth, candidates.Count, visited.Count, progress);
                    }

                    var next = node.State.Apply(move);
                    if (!visited.Add(next.Stickers))
                    {
                        continue;
                    }

                    var child = new QuickNode(next, node, move, depth, Score(next, target, depth));
                    if (next == target)
                    {
                        return BuildResult(child, start, stopwatch, visited.Count, progress, log);
                    }

                    candidates.Add(child);
                }
            }

            if (candidates.Count == 0)
            {
                break;
            }

            candidates.Sort(static (left, right) => left.Score != right.Score
                ? left.Score.CompareTo(right.Score)
                : left.Depth.CompareTo(right.Depth));

            frontier = candidates.Take(BeamWidth).ToList();
            if (frontier[0].Score < bestScore)
            {
                bestScore = frontier[0].Score;
                log?.Invoke($"Quick solver: depth {depth}, best heuristic score {bestScore}.");
            }

            Report(stopwatch, depth, frontier.Count, visited.Count, $"Quick solver: depth {depth}, beam {frontier.Count:N0}, visited {visited.Count:N0}.", progress);
        }

        var finalProgress = Report(stopwatch, maxQuickMoves, frontier.Count, visited.Count, "Quick solver: no first solution found within the quick move limit.", progress);
        log?.Invoke("Quick solver: no first solution found within the quick move limit. Optimal search continues.");
        return new SolverResult(false, [], [], finalProgress, "Quick solver did not find a first solution.");
    }

    private static int Score(CubeState state, CubeState target, int depth)
    {
        var misplaced = 0;
        for (var i = 0; i < state.Stickers.Length; i++)
        {
            if (state.Stickers[i] != target.Stickers[i])
            {
                misplaced++;
            }
        }

        return (misplaced * 10) + depth;
    }

    private static SolverResult BuildResult(
        QuickNode node,
        CubeState start,
        Stopwatch stopwatch,
        int visited,
        IProgress<SolverProgress>? progress,
        Action<string>? log)
    {
        var moves = new List<CubeMove>();
        for (var cursor = node; cursor.Move is not null; cursor = cursor.Previous!)
        {
            moves.Add(cursor.Move.Value);
        }

        moves.Reverse();

        var states = new List<CubeState> { start };
        var state = start;
        for (var i = 0; i < moves.Count; i++)
        {
            state = state.Apply(moves[i]);
            states.Add(state);
        }

        var message = $"Fast heuristic solution found: {moves.Count} move(s). Optimal search continues.";
        var final = Report(stopwatch, node.Depth, 0, visited, message, progress);
        log?.Invoke($"Quick solver: first solution found with {moves.Count} move(s): {string.Join(' ', moves)}");
        return new SolverResult(true, moves, states, final, message);
    }

    private static SolverResult CanceledResult(
        Stopwatch stopwatch,
        int depth,
        int frontier,
        int visited,
        IProgress<SolverProgress>? progress)
    {
        const string message = "Quick solver canceled.";
        var final = Report(stopwatch, depth, frontier, visited, message, progress);
        return new SolverResult(false, [], [], final, message);
    }

    private static SolverProgress Report(
        Stopwatch stopwatch,
        int depth,
        int frontier,
        int visited,
        string message,
        IProgress<SolverProgress>? progress)
    {
        var snapshot = new SolverProgress(stopwatch.Elapsed, depth, 0, visited, 0, frontier, 0, message);
        progress?.Report(snapshot);
        return snapshot;
    }
}
