using System.Diagnostics;
using System.Numerics;

namespace RubiksTrans;

public sealed class OptimalCubeSolver
{
    public SolverResult Solve(CubeState start, CubeState target, int maxDepth,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken) =>
        Solve(start, target, maxDepth, progress, log, cancellationToken, null);

    /// <param name="currentLimit">
    /// Optional total move limit that may shrink while searching (e.g. when a shorter solution is found
    /// elsewhere); the search stops once its depth exceeds it. Never raises <paramref name="maxDepth"/>.
    /// </param>
    public SolverResult Solve(CubeState start, CubeState target, int maxDepth,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken cancellationToken, Func<int>? currentLimit)
    {
        // Shallow BFS avoids paying for deeper pruning tables on easy inputs.
        if (maxDepth <= 7)
            return new BidirectionalCubeSolver().Solve(start, target, maxDepth, progress, log, cancellationToken);
        return SolverCenterHandling.Solve(start, target, maxDepth, progress, log, cancellationToken,
            (a, b, depth) =>
            {
                // depth excludes the center-alignment rotations; shift the shared limit the same way.
                var rotations = maxDepth - depth;
                Func<int>? limit = currentLimit is null ? null : () => Math.Min(depth, currentLimit() - rotations);
                return TwoPhaseReductionSolver.SolveOptimalCore(a, b, depth, progress, log, cancellationToken, limit);
            });
    }
}

public sealed partial class TwoPhaseReductionSolver
{
    private const int EdgePatternCount = 665_280; // 12P6: ordered positions of six selected edges.
    private const string ExactCacheFile = "exact-pruning-v1.bin";
    private const string ExactCacheTag = "RubiksTrans.ExactPruning";
    private const int ExactCacheVersion = 1;
    private static readonly object ExactTableLock = new();
    private static ExactTables? _exactTables;
    private sealed record ExactTables(ushort[] Corners, int[] Edges,
        byte[] CornerDistances, byte[] FirstEdges, byte[] LastEdges, int LastRoot);
    private readonly record struct ExactState(Phase1Coordinates Phase1, int Corners, int FirstEdges, int LastEdges);
    private sealed class ExactSearchContext(
        Phase1PruningTables phase1, Phase1MoveTables moves, ExactTables tables,
        int depth, Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token)
    {
        public readonly Phase1PruningTables Phase1 = phase1;
        public readonly Phase1MoveTables Moves = moves;
        public readonly ExactTables Tables = tables;
        public readonly CubeMove[] Path = new CubeMove[depth];
        public readonly Stopwatch Stopwatch = stopwatch;
        public readonly IProgress<SolverProgress>? Progress = progress;
        public readonly CancellationToken Token = token;
        public long Nodes;
        public long NextReport;
        public int Bound;
    }

    internal static SolverResult SolveOptimalCore(CubeState start, CubeState target, int maxDepth,
        IProgress<SolverProgress>? progress, Action<string>? log, CancellationToken token, Func<int>? currentLimit = null)
    {
        var stopwatch = Stopwatch.StartNew();
        SolverResult Failure(string message, long nodes = 0)
        {
            var final = Report(stopwatch, maxDepth, 0, (int)Math.Min(nodes, int.MaxValue), message, progress);
            log?.Invoke(message);
            return new(false, [], [], final, message);
        }
        if (token.IsCancellationRequested) return Failure("Exact search canceled.");
        if (start == target)
            return new(true, [], [start], Report(stopwatch, 0, 0, 1, "Start and target are identical.", progress), "Start and target are identical.");

        var relative = start.RelativeTo(target);
        log?.Invoke("Exact solver: loading shared permutation and orientation pruning tables.");
        var tables = GetExactTables(stopwatch, progress, token);
        if (tables is null) return Failure("Exact search canceled.");
        var phase1 = Phase1Tables.Value;
        var transitions = Phase1Transitions.Value;
        var edgePermutation = ReadPermutation(relative, EdgeFacelets, EdgeCubies);
        Span<int> first = stackalloc int[6];
        Span<int> last = stackalloc int[6];
        for (var position = 0; position < 12; position++)
        {
            var cubie = edgePermutation[position];
            if (cubie < 6) first[cubie] = position;
            else last[cubie - 6] = position;
        }
        var root = new ExactState(ReadPhase1Coordinates(relative),
            RankPermutation(ReadPermutation(relative, CornerFacelets, CornerCubies.Value)),
            RankEdgePattern(first), RankEdgePattern(last));
        var context = new ExactSearchContext(phase1, transitions, tables, maxDepth, stopwatch, progress, token);
        var lowerBound = ExactHeuristic(root, context);
        for (var bound = lowerBound; bound <= maxDepth; bound++)
        {
            if (token.IsCancellationRequested) return Failure("Exact search canceled.", context.Nodes);
            if (currentLimit is not null && bound > currentLimit())
                return Failure($"No solution found up to depth {bound - 1}.", context.Nodes);
            context.Bound = bound;
            var message = $"Exact IDA*: searching depth {bound} (limit {maxDepth}).";
            log?.Invoke(message);
            Report(stopwatch, bound, 0, (int)Math.Min(context.Nodes, int.MaxValue), message, progress);
            if (!SearchExact(root, bound, 0, null, context)) continue;
            var solution = context.Path[..bound];
            var states = new List<CubeState> { start };
            var state = start;
            foreach (var move in solution) { state = state.Apply(move); states.Add(state); }
            if (state != target) return Failure("Exact solver verification failed.", context.Nodes);
            var found = $"Shortest face-turn solution found: {solution.Length} move(s).";
            var final = Report(stopwatch, bound, 0, (int)Math.Min(context.Nodes, int.MaxValue), found, progress);
            log?.Invoke($"{found} {string.Join(' ', solution)}");
            return new(true, solution, states, final, found);
        }
        return Failure(token.IsCancellationRequested ? "Exact search canceled." : $"No solution found up to depth {maxDepth}.", context.Nodes);
    }

    private static int ExactHeuristic(ExactState state, ExactSearchContext context) =>
        Math.Max(Phase1Heuristic(state.Phase1, context.Phase1),
            Math.Max(context.Tables.CornerDistances[state.Corners],
                Math.Max(context.Tables.FirstEdges[state.FirstEdges], context.Tables.LastEdges[state.LastEdges])));

    private static bool SearchExact(ExactState state, int remaining, int ply, CubeMove? previous, ExactSearchContext context)
    {
        if (context.Token.IsCancellationRequested) return false;
        context.Nodes++;
        if (ExactHeuristic(state, context) > remaining) return false;
        if (remaining == 0)
            return state.Corners == 0 && state.FirstEdges == 0 && state.LastEdges == context.Tables.LastRoot &&
                Phase1Heuristic(state.Phase1, context.Phase1) == 0;
        if ((context.Nodes & 4095) == 0 && context.Stopwatch.ElapsedMilliseconds >= context.NextReport)
        {
            context.NextReport = context.Stopwatch.ElapsedMilliseconds + 250;
            Report(context.Stopwatch, context.Bound, ply, (int)Math.Min(context.Nodes, int.MaxValue),
                $"Exact IDA*: depth {context.Bound}, {context.Nodes:N0} nodes searched.", context.Progress);
        }
        var allowed = CubeMove.AllowedAfter(previous, true);
        for (var i = 0; i < allowed.Count; i++)
        {
            var move = allowed[i];
            var m = (int)move.Face * 3 + move.Turns - 1;
            var nextPhase1 = new Phase1Coordinates(
                context.Moves.Corners[state.Phase1.Corners * 18 + m],
                context.Moves.Edges[state.Phase1.Edges * 18 + m],
                context.Moves.Slice[state.Phase1.Slice * 18 + m]);
            if (Phase1Heuristic(nextPhase1, context.Phase1) > remaining - 1) continue;
            var next = new ExactState(nextPhase1, context.Tables.Corners[state.Corners * 18 + m],
                context.Tables.Edges[state.FirstEdges * 18 + m], context.Tables.Edges[state.LastEdges * 18 + m]);
            context.Path[ply] = move;
            if (SearchExact(next, remaining - 1, ply + 1, move, context)) return true;
        }
        return false;
    }

    private static ExactTables? GetExactTables(Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token)
    {
        while (!Monitor.TryEnter(ExactTableLock, 50)) if (token.IsCancellationRequested) return null;
        try
        {
            if (token.IsCancellationRequested) return null;
            if (_exactTables is not null) return _exactTables;
            Report(stopwatch, 0, 0, 0, "Exact solver: building compact permutation move tables.", progress);
            var cornerMaps = new int[18][];
            var edgeMaps = new int[18][];
            for (var m = 0; m < 18; m++)
            {
                var moved = CubeState.Solved.Apply(CubeMove.All[m]);
                cornerMaps[m] = ReadPermutation(moved, CornerFacelets, CornerCubies.Value);
                var permutation = ReadPermutation(moved, EdgeFacelets, EdgeCubies);
                edgeMaps[m] = new int[12];
                for (var destination = 0; destination < 12; destination++) edgeMaps[m][permutation[destination]] = destination;
            }
            var cornerMoves = new ushort[PermutationCount * 18];
            Span<int> permutationBuffer = stackalloc int[8];
            Span<int> movedBuffer = stackalloc int[8];
            for (var rank = 0; rank < PermutationCount; rank++)
            {
                if ((rank & 255) == 0 && token.IsCancellationRequested) return null;
                UnrankPermutation(rank, permutationBuffer);
                for (var m = 0; m < 18; m++)
                {
                    for (var i = 0; i < 8; i++) movedBuffer[i] = permutationBuffer[cornerMaps[m][i]];
                    cornerMoves[rank * 18 + m] = (ushort)RankPermutation(movedBuffer);
                }
            }
            var edgeMoves = new int[EdgePatternCount * 18];
            Span<int> positions = stackalloc int[6];
            Span<int> movedPositions = stackalloc int[6];
            for (var rank = 0; rank < EdgePatternCount; rank++)
            {
                if ((rank & 4095) == 0)
                {
                    if (token.IsCancellationRequested) return null;
                    if ((rank & 65535) == 0)
                        Report(stopwatch, 0, 0, rank, $"Exact solver: building edge move table ({rank:N0}/{EdgePatternCount:N0}).", progress);
                }
                UnrankEdgePattern(rank, positions);
                for (var m = 0; m < 18; m++)
                {
                    for (var i = 0; i < 6; i++) movedPositions[i] = edgeMaps[m][positions[i]];
                    edgeMoves[rank * 18 + m] = RankEdgePattern(movedPositions);
                }
            }
            var lastRoot = RankEdgePattern([6, 7, 8, 9, 10, 11]);
            byte[]? cornerDistances, firstEdges, lastEdges;
            if (TableCache.TryLoad(ExactCacheFile, ExactCacheTag, ExactCacheVersion, [PermutationCount, EdgePatternCount, EdgePatternCount]) is [var c, var f, var l])
            {
                (cornerDistances, firstEdges, lastEdges) = (c, f, l);
                Report(stopwatch, 0, 0, 0, "Exact solver: pruning tables loaded from disk cache.", progress);
            }
            else
            {
                cornerDistances = BuildExactDistances(PermutationCount, 0, (rank, m) => cornerMoves[rank * 18 + m], token);
                firstEdges = BuildExactDistances(EdgePatternCount, 0, (rank, m) => edgeMoves[rank * 18 + m], token);
                lastEdges = BuildExactDistances(EdgePatternCount, lastRoot, (rank, m) => edgeMoves[rank * 18 + m], token);
                if (cornerDistances is null || firstEdges is null || lastEdges is null || token.IsCancellationRequested) return null;
                TableCache.TrySave(ExactCacheFile, ExactCacheTag, ExactCacheVersion, [cornerDistances, firstEdges, lastEdges]);
            }
            if (token.IsCancellationRequested) return null;
            _exactTables = new(cornerMoves, edgeMoves, cornerDistances, firstEdges, lastEdges, lastRoot);
            Report(stopwatch, 0, 0, 0, "Exact solver: permutation pruning tables ready.", progress);
            return _exactTables;
        }
        finally { Monitor.Exit(ExactTableLock); }
    }

    private static byte[]? BuildExactDistances(int count, int root, Func<int, int, int> move, CancellationToken token)
    {
        var distances = new byte[count];
        Array.Fill(distances, Unvisited);
        var queue = new int[count];
        distances[root] = 0;
        queue[0] = root;
        var tail = 1;
        for (var head = 0; head < tail; head++)
        {
            if ((head & 4095) == 0 && token.IsCancellationRequested) return null;
            var rank = queue[head];
            for (var m = 0; m < 18; m++)
            {
                var next = move(rank, m);
                if (distances[next] != Unvisited) continue;
                distances[next] = (byte)(distances[rank] + 1);
                queue[tail++] = next;
            }
        }
        return distances;
    }

    private static int RankEdgePattern(ReadOnlySpan<int> positions)
    {
        var rank = 0;
        uint used = 0;
        for (var i = 0; i < 6; i++)
        {
            var position = positions[i];
            var digit = position - BitOperations.PopCount(used & ((1u << position) - 1));
            rank = rank * (12 - i) + digit;
            used |= 1u << position;
        }
        return rank;
    }

    private static void UnrankEdgePattern(int rank, Span<int> positions)
    {
        Span<int> digits = stackalloc int[6];
        for (var i = 5; i >= 0; i--) { digits[i] = rank % (12 - i); rank /= 12 - i; }
        uint available = (1u << 12) - 1;
        for (var i = 0; i < 6; i++)
        {
            var remaining = available;
            for (var j = 0; j < digits[i]; j++) remaining &= remaining - 1;
            var position = BitOperations.TrailingZeroCount(remaining);
            positions[i] = position;
            available &= ~(1u << position);
        }
    }
}
