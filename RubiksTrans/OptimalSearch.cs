using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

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
        // Shallow BFS avoids paying for the large pruning tables on easy inputs while they are not loaded.
        if (maxDepth <= 7 && !TwoPhaseReductionSolver.ExactTablesLoaded)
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

/// <summary>
/// Exact (optimal) IDA* in the face-turn metric. Admissible heuristic: maximum of
/// a full corner table (permutation x orientation, 8!*3^7), two 6-edge tables with orientation
/// (12P6*2^6 each) and the two phase 1 tables. All are exact BFS distances in a coarsening of the
/// cube group, hence lower bounds. Distances are stored as 4-bit values and cached on disk.
/// </summary>
public sealed partial class TwoPhaseReductionSolver
{
    private const int EdgePatternCount = 665_280; // 12P6: ordered positions of six selected edges.
    private const int CornerStateCount = PermutationCount * CornerOrientationCount; // 88,179,840
    private const int EdgeStateCount = EdgePatternCount * 64; // positions x orientation of six edges
    private const string ExactCacheFile = "exact-pruning-v2.bin";
    private const string ExactCacheTag = "RubiksTrans.ExactPruning";
    private const int ExactCacheVersion = 2;
    private const int MaxExactDepth = 32;
    /// <summary>Depth at which each IDA* iteration is split into independent subtrees.</summary>
    private const int ParallelSplitDepth = 2;
    private static readonly object ExactTableLock = new();
    private static volatile ExactTables? _exactTables;

    internal static bool ExactTablesLoaded => _exactTables is not null;

    /// <param name="CornerPermMoves">Corner permutation rank x 18 moves.</param>
    /// <param name="EdgeMoves">Six-edge position pattern rank x 18 moves.</param>
    /// <param name="EdgeFlips">For a pattern rank and move: XOR mask flipping the six orientation bits.</param>
    private sealed record ExactTables(ushort[] CornerPermMoves, int[] EdgeMoves, byte[] EdgeFlips,
        byte[] Corners, byte[] FirstEdges, byte[] LastEdges, int LastRoot);

    /// <summary>Search coordinates. First/Last: (pattern rank &lt;&lt; 6) | orientation bits of edges 0-5 / 6-11.</summary>
    private struct ExactNode
    {
        public int CornerOrientation, EdgeOrientation, Slice, CornerPermutation, First, Last;
    }

    private sealed class ExactSearchShared(
        Phase1PruningTables phase1, Phase1MoveTables moves, ExactTables tables,
        Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token, Func<int>? limit)
    {
        public readonly Phase1PruningTables Phase1 = phase1;
        public readonly Phase1MoveTables Moves = moves;
        public readonly ExactTables Tables = tables;
        public readonly Stopwatch Stopwatch = stopwatch;
        public readonly IProgress<SolverProgress>? Progress = progress;
        public readonly CancellationToken Token = token;
        public readonly Func<int>? Limit = limit;
        public long Nodes;
        public long NextReport;
        public int Bound;
        public volatile bool Stop;
        public volatile bool LimitReached;
        public byte[]? Solution;

        /// <summary>Called by workers every 4096 nodes: counts, reports, and decides whether to abort.</summary>
        public bool Checkpoint(long nodes)
        {
            var total = Interlocked.Add(ref Nodes, nodes);
            var now = Stopwatch.ElapsedMilliseconds;
            var next = Volatile.Read(ref NextReport);
            if (now >= next && Interlocked.CompareExchange(ref NextReport, now + 250, next) == next)
                Report(Stopwatch, Bound, 0, (int)Math.Min(total, int.MaxValue),
                    $"Exact IDA*: depth {Bound}, {total:N0} nodes searched.", Progress);
            if (Limit is not null && Limit() < Bound)
            {
                LimitReached = true;
                Stop = true;
            }
            return Stop || Token.IsCancellationRequested;
        }
    }

    private sealed class ExactWorker(ExactSearchShared shared)
    {
        private readonly Phase1PruningTables _phase1 = shared.Phase1;
        private readonly int[] _cornerOrientationMoves = shared.Moves.Corners;
        private readonly int[] _edgeOrientationMoves = shared.Moves.Edges;
        private readonly int[] _sliceMoves = shared.Moves.Slice;
        private readonly ushort[] _cornerPermMoves = shared.Tables.CornerPermMoves;
        private readonly int[] _edgeMoves = shared.Tables.EdgeMoves;
        private readonly byte[] _edgeFlips = shared.Tables.EdgeFlips;
        private readonly byte[] _corners = shared.Tables.Corners;
        private readonly byte[] _firstEdges = shared.Tables.FirstEdges;
        private readonly byte[] _lastEdges = shared.Tables.LastEdges;
        public readonly byte[] Path = new byte[MaxExactDepth];
        public long Pending;
        public bool Aborted;

        /// <summary>
        /// Applies move m coordinate by coordinate and returns false as soon as one table proves the
        /// child needs more than limit moves (large tables first, most selective first).
        /// </summary>
        public bool TryChild(in ExactNode node, int m, int limit, out ExactNode child)
        {
            child = default;
            child.CornerPermutation = _cornerPermMoves[node.CornerPermutation * 18 + m];
            child.CornerOrientation = _cornerOrientationMoves[node.CornerOrientation * 18 + m];
            if (Nibble(_corners, child.CornerPermutation * CornerOrientationCount + child.CornerOrientation) > limit) return false;
            var first = (node.First >> 6) * 18 + m;
            child.First = (_edgeMoves[first] << 6) | ((node.First & 63) ^ _edgeFlips[first]);
            if (Nibble(_firstEdges, child.First) > limit) return false;
            var last = (node.Last >> 6) * 18 + m;
            child.Last = (_edgeMoves[last] << 6) | ((node.Last & 63) ^ _edgeFlips[last]);
            if (Nibble(_lastEdges, child.Last) > limit) return false;
            child.Slice = _sliceMoves[node.Slice * 18 + m];
            if (_phase1.CornerSlice[child.CornerOrientation * SliceCombinationCount + child.Slice] > limit) return false;
            child.EdgeOrientation = _edgeOrientationMoves[node.EdgeOrientation * 18 + m];
            return _phase1.EdgeSlice[child.EdgeOrientation * SliceCombinationCount + child.Slice] <= limit;
        }

        private static unsafe void Prefetch(byte[] table, int index) =>
            Sse.Prefetch0(Unsafe.AsPointer(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(table), index >> 1)));

        /// <summary>Depth-first search below a node already known to satisfy h(node) &lt;= remaining.</summary>
        public bool Search(in ExactNode node, int remaining, int previous, int ply)
        {
            // h == 0 in all exact tables means every corner and edge is solved.
            if (remaining == 0) return true;
            if ((++Pending & 4095) == 0 && shared.Checkpoint(4096))
            {
                Aborted = true;
                return false;
            }
            var allowed = AllowedMoveIndices[previous];
            var limit = remaining - 1;
            if (Sse.IsSupported)
            {
                // Corner coordinates come from small move tables; prefetching their pruning entries for
                // all children overlaps the cache misses of the 44 MB corner table.
                var permutationRow = node.CornerPermutation * 18;
                var orientationRow = node.CornerOrientation * 18;
                for (var i = 0; i < allowed.Length; i++)
                    Prefetch(_corners, _cornerPermMoves[permutationRow + allowed[i]] * CornerOrientationCount +
                                       _cornerOrientationMoves[orientationRow + allowed[i]]);
            }
            for (var i = 0; i < allowed.Length; i++)
            {
                int m = allowed[i];
                if (!TryChild(node, m, limit, out var child)) continue;
                Path[ply] = (byte)m;
                if (Search(child, limit, m, ply + 1)) return true;
                if (Aborted) return false;
            }
            return false;
        }

        public void FlushNodes() => Interlocked.Add(ref shared.Nodes, Pending & 4095);
    }

    private static int Nibble(byte[] table, int index) => (table[index >> 1] >> ((index & 1) << 2)) & 15;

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
        maxDepth = Math.Min(maxDepth, MaxExactDepth);

        var relative = start.RelativeTo(target);
        log?.Invoke("Exact solver: loading shared corner, edge and orientation pruning tables.");
        var tables = GetExactTables(stopwatch, progress, token);
        if (tables is null) return Failure("Exact search canceled.");
        var shared = new ExactSearchShared(Phase1Tables.Value, Phase1Transitions.Value, tables, stopwatch, progress, token, currentLimit);
        var root = ReadExactNode(relative, tables);
        var lowerBound = ExactHeuristic(root, shared);
        for (var bound = lowerBound; bound <= maxDepth; bound++)
        {
            if (token.IsCancellationRequested) return Failure("Exact search canceled.", shared.Nodes);
            if (currentLimit is not null && bound > currentLimit())
                return Failure($"No solution found up to depth {bound - 1}.", shared.Nodes);
            shared.Bound = bound;
            var message = $"Exact IDA*: searching depth {bound} (limit {maxDepth}).";
            log?.Invoke(message);
            Report(stopwatch, bound, 0, (int)Math.Min(shared.Nodes, int.MaxValue), message, progress);
            SearchBound(root, bound, shared);
            if (token.IsCancellationRequested) return Failure("Exact search canceled.", shared.Nodes);
            if (shared.LimitReached && shared.Solution is null)
                return Failure($"No solution found up to depth {bound - 1}.", shared.Nodes);
            if (shared.Solution is null) continue;

            // Every shallower bound was exhausted, so any solution of this bound is optimal.
            var solution = shared.Solution.Select(m => CubeMove.All[m]).ToArray();
            var states = new List<CubeState> { start };
            var state = start;
            foreach (var move in solution) { state = state.Apply(move); states.Add(state); }
            if (state != target) return Failure("Exact solver verification failed.", shared.Nodes);
            var found = $"Shortest face-turn solution found: {solution.Length} move(s).";
            var final = Report(stopwatch, bound, 0, (int)Math.Min(shared.Nodes, int.MaxValue), found, progress);
            log?.Invoke($"{found} {string.Join(' ', solution)}");
            return new(true, solution, states, final, found);
        }
        return Failure(token.IsCancellationRequested ? "Exact search canceled." : $"No solution found up to depth {maxDepth}.", shared.Nodes);
    }

    /// <summary>One IDA* iteration: subtrees below <see cref="ParallelSplitDepth"/> run on all cores.</summary>
    private static void SearchBound(ExactNode root, int bound, ExactSearchShared shared)
    {
        if (bound <= ParallelSplitDepth)
        {
            var worker = new ExactWorker(shared);
            if (worker.Search(root, bound, 18, 0)) shared.Solution = worker.Path[..bound];
            worker.FlushNodes();
            return;
        }

        var splitter = new ExactWorker(shared);
        var subtrees = new List<(ExactNode Node, int Previous, int Moves)>();
        void Expand(in ExactNode node, int depth, int previous, int moves)
        {
            shared.Nodes++;
            if (depth == ParallelSplitDepth)
            {
                subtrees.Add((node, previous, moves));
                return;
            }
            var limit = bound - depth - 1;
            foreach (int m in AllowedMoveIndices[previous])
                if (splitter.TryChild(node, m, limit, out var child))
                    Expand(child, depth + 1, m, moves | (m << (5 * depth)));
        }
        Expand(root, 0, 18, 0);

        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };
        Parallel.ForEach(Partitioner.Create(subtrees, loadBalance: true), options, () => new ExactWorker(shared),
            (subtree, loop, worker) =>
            {
                if (shared.Stop || worker.Aborted || shared.Token.IsCancellationRequested)
                {
                    loop.Stop();
                    return worker;
                }
                for (var i = 0; i < ParallelSplitDepth; i++) worker.Path[i] = (byte)((subtree.Moves >> (5 * i)) & 31);
                if (worker.Search(subtree.Node, bound - ParallelSplitDepth, subtree.Previous, ParallelSplitDepth))
                {
                    lock (shared) shared.Solution ??= worker.Path[..bound];
                    shared.Stop = true;
                    loop.Stop();
                }
                return worker;
            },
            worker => worker.FlushNodes());
    }

    private static int ExactHeuristic(in ExactNode node, ExactSearchShared shared)
    {
        var tables = shared.Tables;
        return Math.Max(
            Math.Max(Nibble(tables.Corners, node.CornerPermutation * CornerOrientationCount + node.CornerOrientation),
                Math.Max(Nibble(tables.FirstEdges, node.First), Nibble(tables.LastEdges, node.Last))),
            Phase1Heuristic(new Phase1Coordinates(node.CornerOrientation, node.EdgeOrientation, node.Slice), shared.Phase1));
    }

    private static ExactNode ReadExactNode(CubeState state, ExactTables tables)
    {
        var phase1 = ReadPhase1Coordinates(state);
        var permutation = ReadPermutation(state, EdgeFacelets, EdgeCubies);
        Span<int> first = stackalloc int[6];
        Span<int> last = stackalloc int[6];
        int firstOrientation = 0, lastOrientation = 0;
        for (var position = 0; position < 12; position++)
        {
            var cubie = permutation[position];
            var flipped = state.Stickers[EdgeFacelets[position][0]] != CubeState.SolvedStickers[EdgeFacelets[cubie][0]] ? 1 : 0;
            if (cubie < 6) { first[cubie] = position; firstOrientation |= flipped << cubie; }
            else { last[cubie - 6] = position; lastOrientation |= flipped << (cubie - 6); }
        }
        return new ExactNode
        {
            CornerOrientation = phase1.Corners,
            EdgeOrientation = phase1.Edges,
            Slice = phase1.Slice,
            CornerPermutation = RankPermutation(ReadPermutation(state, CornerFacelets, CornerCubies.Value)),
            First = (RankEdgePattern(first) << 6) | firstOrientation,
            Last = (RankEdgePattern(last) << 6) | lastOrientation
        };
    }

    // Test hooks: coordinates read from stickers, coordinates after a move via the move tables, heuristic.
    internal static int[] ExactCoordinatesForTest(CubeState state) => ToArray(ReadExactNode(state, RequireExactTables()));

    internal static int[] ExactChildCoordinatesForTest(CubeState state, int move)
    {
        var tables = RequireExactTables();
        var shared = new ExactSearchShared(Phase1Tables.Value, Phase1Transitions.Value, tables, Stopwatch.StartNew(), null, default, null);
        new ExactWorker(shared).TryChild(ReadExactNode(state, tables), move, int.MaxValue, out var child);
        return ToArray(child);
    }

    internal static int ExactHeuristicForTest(CubeState state)
    {
        var tables = RequireExactTables();
        var shared = new ExactSearchShared(Phase1Tables.Value, Phase1Transitions.Value, tables, Stopwatch.StartNew(), null, default, null);
        return ExactHeuristic(ReadExactNode(state, tables), shared);
    }

    private static ExactTables RequireExactTables() =>
        GetExactTables(Stopwatch.StartNew(), null, CancellationToken.None) ?? throw new InvalidOperationException("Exact tables unavailable.");

    private static int[] ToArray(ExactNode node) =>
        [node.CornerOrientation, node.EdgeOrientation, node.Slice, node.CornerPermutation, node.First, node.Last];

    private static ExactTables? GetExactTables(Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token)
    {
        if (_exactTables is { } ready) return ready;
        while (!Monitor.TryEnter(ExactTableLock, 50)) if (token.IsCancellationRequested) return null;
        try
        {
            if (token.IsCancellationRequested) return null;
            if (_exactTables is not null) return _exactTables;
            var moves = BuildExactMoveTables(stopwatch, progress, token);
            if (moves is null) return null;
            var (cornerPermMoves, edgeMoves, edgeFlips) = moves.Value;
            var lastRoot = RankEdgePattern([6, 7, 8, 9, 10, 11]);
            var orientationMoves = Phase1Transitions.Value.Corners;
            byte[]? corners, firstEdges, lastEdges;
            var lengths = new[] { (CornerStateCount + 1) / 2, (EdgeStateCount + 1) / 2, (EdgeStateCount + 1) / 2 };
            if (TableCache.TryLoad(ExactCacheFile, ExactCacheTag, ExactCacheVersion, lengths) is [var c, var f, var l] &&
                Nibble(c, 0) == 0 && Nibble(f, 0) == 0 && Nibble(l, lastRoot << 6) == 0)
            {
                (corners, firstEdges, lastEdges) = (c, f, l);
                Report(stopwatch, 0, 0, 0, "Exact solver: pruning tables loaded from disk cache.", progress);
            }
            else
            {
                corners = BuildPackedDistances(new CornerSpace(cornerPermMoves, orientationMoves), CornerStateCount, 0, "corner", stopwatch, progress, token);
                if (corners is null) return null;
                var edgeSpace = new EdgeSpace(edgeMoves, edgeFlips);
                firstEdges = BuildPackedDistances(edgeSpace, EdgeStateCount, 0, "first edge", stopwatch, progress, token);
                if (firstEdges is null) return null;
                lastEdges = BuildPackedDistances(edgeSpace, EdgeStateCount, lastRoot << 6, "second edge", stopwatch, progress, token);
                if (lastEdges is null || token.IsCancellationRequested) return null;
                Report(stopwatch, 0, 0, 0, "Exact solver: saving pruning tables to the disk cache.", progress);
                TableCache.TrySave(ExactCacheFile, ExactCacheTag, ExactCacheVersion, [corners, firstEdges, lastEdges]);
            }
            if (token.IsCancellationRequested) return null;
            _exactTables = new(cornerPermMoves, edgeMoves, edgeFlips, corners, firstEdges, lastEdges, lastRoot);
            Report(stopwatch, 0, 0, 0, "Exact solver: pruning tables ready.", progress);
            return _exactTables;
        }
        finally { Monitor.Exit(ExactTableLock); }
    }

    private static (ushort[] CornerPermMoves, int[] EdgeMoves, byte[] EdgeFlips)? BuildExactMoveTables(
        Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token)
    {
        Report(stopwatch, 0, 0, 0, "Exact solver: building compact permutation move tables.", progress);
        var cornerMaps = new int[18][];
        var edgeMaps = new int[18][]; // edgeMaps[m][source position] = destination position
        var edgeFlipByPosition = new int[18][]; // orientation change of the edge leaving a source position
        for (var m = 0; m < 18; m++)
        {
            var moved = CubeState.Solved.Apply(CubeMove.All[m]);
            cornerMaps[m] = ReadPermutation(moved, CornerFacelets, CornerCubies.Value);
            var permutation = ReadPermutation(moved, EdgeFacelets, EdgeCubies);
            edgeMaps[m] = new int[12];
            edgeFlipByPosition[m] = new int[12];
            for (var destination = 0; destination < 12; destination++)
            {
                var source = permutation[destination];
                edgeMaps[m][source] = destination;
                edgeFlipByPosition[m][source] =
                    moved.Stickers[EdgeFacelets[destination][0]] != CubeState.SolvedStickers[EdgeFacelets[source][0]] ? 1 : 0;
            }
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

        Report(stopwatch, 0, 0, 0, $"Exact solver: building edge move table (0/{EdgePatternCount:N0}).", progress);
        var edgeMoves = new int[EdgePatternCount * 18];
        var edgeFlips = new byte[EdgePatternCount * 18];
        const int chunk = 4096;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };
        var canceled = false;
        Parallel.For(0, (EdgePatternCount + chunk - 1) / chunk, options, (block, loop) =>
        {
            if (token.IsCancellationRequested) { canceled = true; loop.Stop(); return; }
            Span<int> positions = stackalloc int[6];
            Span<int> movedPositions = stackalloc int[6];
            var end = Math.Min(EdgePatternCount, (block + 1) * chunk);
            for (var rank = block * chunk; rank < end; rank++)
            {
                UnrankEdgePattern(rank, positions);
                for (var m = 0; m < 18; m++)
                {
                    var flips = 0;
                    for (var i = 0; i < 6; i++)
                    {
                        movedPositions[i] = edgeMaps[m][positions[i]];
                        flips |= edgeFlipByPosition[m][positions[i]] << i;
                    }
                    edgeMoves[rank * 18 + m] = RankEdgePattern(movedPositions);
                    edgeFlips[rank * 18 + m] = (byte)flips;
                }
            }
        });
        if (canceled || token.IsCancellationRequested) return null;
        return (cornerMoves, edgeMoves, edgeFlips);
    }

    private interface IStateSpace
    {
        int Next(int state, int move);
    }

    private readonly struct CornerSpace(ushort[] permutationMoves, int[] orientationMoves) : IStateSpace
    {
        public int Next(int state, int move)
        {
            var permutation = state / CornerOrientationCount;
            var orientation = state - permutation * CornerOrientationCount;
            return permutationMoves[permutation * 18 + move] * CornerOrientationCount + orientationMoves[orientation * 18 + move];
        }
    }

    private readonly struct EdgeSpace(int[] moves, byte[] flips) : IStateSpace
    {
        public int Next(int state, int move)
        {
            var index = (state >> 6) * 18 + move;
            return (moves[index] << 6) | ((state & 63) ^ flips[index]);
        }
    }

    /// <summary>
    /// Layered parallel BFS over a coordinate space, returning distances packed as 4-bit values.
    /// Early layers expand the frontier; once most states are reached, unvisited states look for
    /// a neighbour in the current layer instead (the move set is closed under inverses).
    /// </summary>
    private static byte[]? BuildPackedDistances<TSpace>(TSpace space, int count, int root, string name,
        Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken token) where TSpace : struct, IStateSpace
    {
        const int chunk = 1 << 16;
        var distances = new byte[count];
        Array.Fill(distances, Unvisited);
        distances[root] = 0;
        long filled = 1;
        var blocks = (count + chunk - 1) / chunk;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };
        for (var depth = 0; filled < count; depth++)
        {
            if (depth >= 14) throw new InvalidOperationException($"Exact {name} table exceeds 4-bit distances.");
            Report(stopwatch, depth, 0, (int)Math.Min(filled, int.MaxValue),
                $"Exact solver: building {name} pruning table (depth {depth}, {filled:N0}/{count:N0}).", progress);
            var current = (byte)depth;
            var next = (byte)(depth + 1);
            var backward = filled > count / 6;
            long added = 0;
            var canceled = false;
            Parallel.For(0, blocks, options, (block, loop) =>
            {
                if (token.IsCancellationRequested) { canceled = true; loop.Stop(); return; }
                long local = 0;
                var end = Math.Min(count, (block + 1) * chunk);
                for (var state = block * chunk; state < end; state++)
                {
                    if (backward)
                    {
                        if (distances[state] != Unvisited) continue;
                        for (var m = 0; m < 18; m++)
                        {
                            if (distances[space.Next(state, m)] != current) continue;
                            distances[state] = next;
                            local++;
                            break;
                        }
                    }
                    else if (distances[state] == current)
                    {
                        for (var m = 0; m < 18; m++)
                        {
                            var neighbour = space.Next(state, m);
                            if (distances[neighbour] == Unvisited &&
                                Interlocked.CompareExchange(ref distances[neighbour], next, Unvisited) == Unvisited)
                                local++;
                        }
                    }
                }
                Interlocked.Add(ref added, local);
            });
            if (canceled || token.IsCancellationRequested) return null;
            if (added == 0) throw new InvalidOperationException($"Exact {name} table: unreachable states.");
            filled += added;
        }

        var packed = new byte[(count + 1) / 2];
        Parallel.For(0, (packed.Length + chunk - 1) / chunk, options, block =>
        {
            var end = Math.Min(packed.Length, (block + 1) * chunk);
            for (var i = block * chunk; i < end; i++)
            {
                var low = distances[2 * i];
                var high = 2 * i + 1 < count ? distances[2 * i + 1] : (byte)0;
                packed[i] = (byte)(low | (high << 4));
            }
        });
        return packed;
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
