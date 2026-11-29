using System.Diagnostics;

namespace RubiksTrans;

public sealed partial class TwoPhaseReductionSolver
{
    private const int PermutationCount = 40_320;
    private const int SlicePermutationCount = 24;
    private const int Phase2MoveCount = 10;
    private static readonly object Phase2TableLock = new();
    private static Phase2PruningTables? _phase2Tables;
    private static readonly Lazy<Dictionary<string, int>> CornerCubies = new(BuildCornerCubies);
    private sealed record CubieMoveMaps(int[][] Corners, int[][] Edges);
    private static readonly Lazy<CubieMoveMaps> AllCubieMoves = new(BuildAllCubieMoves);
    private static CubieMoveMaps BuildAllCubieMoves() => new(
        CubeMove.All.Select(move => ReadPermutation(CubeState.Solved.Apply(move), CornerFacelets, CornerCubies.Value)).ToArray(),
        CubeMove.All.Select(move => ReadPermutation(CubeState.Solved.Apply(move), EdgeFacelets, EdgeCubies)).ToArray());

    private sealed record Phase2PruningTables(
        ushort[] CornerMoves, ushort[] EdgeMoves, ushort[] SliceMoves,
        byte[] CornerSlice, byte[] EdgeSlice);

    private sealed class SearchFeedback(
        IProgress<SolverProgress>? target, Action<string>? log, Stopwatch stopwatch, CubeState start) : IProgress<SolverProgress>
    {
        public readonly int[] InitialCorners = ReadPermutation(start, CornerFacelets, CornerCubies.Value);
        public readonly int[] InitialEdges = ReadPermutation(start, EdgeFacelets, EdgeCubies);
        private long _nextProgress;
        private long _nextCandidateLog;

        public void Report(SolverProgress value)
        {
            if (stopwatch.ElapsedMilliseconds < _nextProgress && !value.Message.EndsWith("tables ready."))
                return;
            _nextProgress = stopwatch.ElapsedMilliseconds + 250;
            target?.Report(value);
        }

        public void Candidate(int depth, int limit)
        {
            if (stopwatch.ElapsedMilliseconds < _nextCandidateLog)
                return;
            _nextCandidateLog = stopwatch.ElapsedMilliseconds + 250;
            log?.Invoke($"Two-phase solver: G1 candidate at phase 1 depth {depth}; phase 2 search up to {limit} moves.");
        }
    }

    private static List<CubeMove>? SolvePhase2(
        CubeState start, int maxDepth, Stopwatch stopwatch,
        IProgress<SolverProgress>? progress, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || maxDepth < 0)
            return null;
        if (start == CubeState.Solved)
            return [];

        var tables = GetPhase2Tables(stopwatch, progress, cancellationToken);
        if (tables is null)
            return null;

        var corners = RankPermutation(ReadPermutation(start, CornerFacelets, CornerCubies.Value));
        var edges = ReadPermutation(start, EdgeFacelets, EdgeCubies);
        var edgeCoordinate = RankPermutation(edges.AsSpan(0, 8));
        for (var i = 8; i < 12; i++)
            edges[i] -= 8;
        var slice = RankPermutation(edges.AsSpan(8, 4));
        return SolvePhase2Coordinates(corners, edgeCoordinate, slice, maxDepth, tables, stopwatch, progress, cancellationToken);
    }

    private static List<CubeMove>? SolvePhase2Candidate(
        List<CubeMove> prefix, int maxDepth, Stopwatch stopwatch, SearchFeedback feedback, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;
        Span<int> corners = stackalloc int[8];
        Span<int> edges = stackalloc int[12];
        Span<int> nextCorners = stackalloc int[8];
        Span<int> nextEdges = stackalloc int[12];
        feedback.InitialCorners.CopyTo(corners);
        feedback.InitialEdges.CopyTo(edges);
        var maps = AllCubieMoves.Value;
        for (var i = 0; i < prefix.Count; i++)
        {
            var move = prefix[i];
            var m = (int)move.Face * 3 + move.Turns - 1;
            for (var j = 0; j < 8; j++) nextCorners[j] = corners[maps.Corners[m][j]];
            for (var j = 0; j < 12; j++) nextEdges[j] = edges[maps.Edges[m][j]];
            nextCorners.CopyTo(corners);
            nextEdges.CopyTo(edges);
        }
        var cornerCoordinate = RankPermutation(corners);
        var edgeCoordinate = RankPermutation(edges[..8]);
        for (var i = 8; i < 12; i++) edges[i] -= 8;
        var slice = RankPermutation(edges[8..]);
        if (cornerCoordinate == 0 && edgeCoordinate == 0 && slice == 0) return [];
        var tables = GetPhase2Tables(stopwatch, feedback, token);
        return tables is null ? null : SolvePhase2Coordinates(cornerCoordinate, edgeCoordinate, slice, maxDepth, tables, stopwatch, feedback, token);
    }

    private static List<CubeMove>? SolvePhase2Coordinates(int corners, int edgeCoordinate, int slice, int maxDepth,
        Phase2PruningTables tables, Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken cancellationToken)
    {
        var path = new List<CubeMove>(maxDepth);
        var visited = 0;
        var nextReport = stopwatch.ElapsedMilliseconds + 250;
        for (var depth = Phase2Heuristic(corners, edgeCoordinate, slice, tables); depth <= maxDepth; depth++)
        {
            Report(stopwatch, depth, 0, visited, $"Two-phase solver: phase 2 IDA* depth {depth} (limit {maxDepth}).", progress);
            if (SearchPhase2(corners, edgeCoordinate, slice, depth, null, tables, path,
                    stopwatch, progress, cancellationToken, ref visited, ref nextReport))
                return path;
            if (cancellationToken.IsCancellationRequested)
                return null;
        }
        return null;
    }

    private static int Phase2Heuristic(int corners, int edges, int slice, Phase2PruningTables tables) =>
        Math.Max(tables.CornerSlice[corners * SlicePermutationCount + slice],
                 tables.EdgeSlice[edges * SlicePermutationCount + slice]);

    private static bool SearchPhase2(
        int corners, int edges, int slice, int remaining, CubeMove? previous,
        Phase2PruningTables tables, List<CubeMove> path, Stopwatch stopwatch,
        IProgress<SolverProgress>? progress, CancellationToken cancellationToken,
        ref int visited, ref long nextReport)
    {
        if (cancellationToken.IsCancellationRequested)
            return false;
        visited++;
        if (Phase2Heuristic(corners, edges, slice, tables) > remaining)
            return false;
        if (corners == 0 && edges == 0 && slice == 0)
            return true;
        if (remaining == 0)
            return false;
        if ((visited & 4095) == 0 && stopwatch.ElapsedMilliseconds >= nextReport)
        {
            nextReport = stopwatch.ElapsedMilliseconds + 250;
            Report(stopwatch, path.Count + remaining, 0, visited,
                $"Two-phase solver: phase 2 searched {visited:N0} nodes.", progress);
        }

        for (var moveIndex = 0; moveIndex < Phase2MoveCount; moveIndex++)
        {
            var move = Phase2Moves[moveIndex];
            if (IsRedundantAfter(previous, move, forward: true))
                continue;
            path.Add(move);
            if (SearchPhase2(tables.CornerMoves[corners * Phase2MoveCount + moveIndex],
                    tables.EdgeMoves[edges * Phase2MoveCount + moveIndex],
                    tables.SliceMoves[slice * Phase2MoveCount + moveIndex],
                    remaining - 1, move, tables, path, stopwatch, progress, cancellationToken,
                    ref visited, ref nextReport))
                return true;
            path.RemoveAt(path.Count - 1);
            if (cancellationToken.IsCancellationRequested)
                return false;
        }
        return false;
    }

    private static Phase2PruningTables? GetPhase2Tables(
        Stopwatch stopwatch, IProgress<SolverProgress>? progress, CancellationToken cancellationToken)
    {
        // A canceled build is never published. A later solve can retry normally.
        while (!Monitor.TryEnter(Phase2TableLock, 50))
        {
            if (cancellationToken.IsCancellationRequested)
                return null;
        }
        try
        {
            if (cancellationToken.IsCancellationRequested)
                return null;
            if (_phase2Tables is not null)
                return _phase2Tables;
            Report(stopwatch, 0, 0, 0, "Two-phase solver: building compact phase 2 move tables.", progress);
            var cornerMaps = new int[Phase2MoveCount][];
            var edgeMaps = new int[Phase2MoveCount][];
            var sliceMaps = new int[Phase2MoveCount][];
            for (var m = 0; m < Phase2MoveCount; m++)
            {
                var moved = CubeState.Solved.Apply(Phase2Moves[m]);
                cornerMaps[m] = ReadPermutation(moved, CornerFacelets, CornerCubies.Value);
                var edges = ReadPermutation(moved, EdgeFacelets, EdgeCubies);
                edgeMaps[m] = edges[..8];
                sliceMaps[m] = edges[8..].Select(value => value - 8).ToArray();
            }
            var cornerMoves = BuildPermutationMoves(8, PermutationCount, cornerMaps, cancellationToken);
            var edgeMoves = BuildPermutationMoves(8, PermutationCount, edgeMaps, cancellationToken);
            var sliceMoves = BuildPermutationMoves(4, SlicePermutationCount, sliceMaps, cancellationToken);
            if (cornerMoves is null || edgeMoves is null || sliceMoves is null)
                return null;
            var cornerSlice = BuildPhase2Pruning(cornerMoves, sliceMoves, "corner", stopwatch, progress, cancellationToken);
            if (cornerSlice is null)
                return null;
            var edgeSlice = BuildPhase2Pruning(edgeMoves, sliceMoves, "edge", stopwatch, progress, cancellationToken);
            if (edgeSlice is null || cancellationToken.IsCancellationRequested)
                return null;
            _phase2Tables = new(cornerMoves, edgeMoves, sliceMoves, cornerSlice, edgeSlice);
            Report(stopwatch, 0, 0, cornerSlice.Length + edgeSlice.Length,
                "Two-phase solver: compact phase 2 tables ready.", progress);
            return _phase2Tables;
        }
        finally
        {
            Monitor.Exit(Phase2TableLock);
        }
    }

    private static ushort[]? BuildPermutationMoves(int length, int count, int[][] maps, CancellationToken token)
    {
        var moves = new ushort[count * Phase2MoveCount];
        Span<int> permutation = stackalloc int[8];
        Span<int> moved = stackalloc int[8];
        for (var rank = 0; rank < count; rank++)
        {
            if ((rank & 255) == 0 && token.IsCancellationRequested)
                return null;
            UnrankPermutation(rank, permutation[..length]);
            for (var m = 0; m < Phase2MoveCount; m++)
            {
                for (var i = 0; i < length; i++)
                    moved[i] = permutation[maps[m][i]];
                moves[rank * Phase2MoveCount + m] = (ushort)RankPermutation(moved[..length]);
            }
        }
        return moves;
    }

    private static byte[]? BuildPhase2Pruning(
        ushort[] permutationMoves, ushort[] sliceMoves, string name, Stopwatch stopwatch,
        IProgress<SolverProgress>? progress, CancellationToken token)
    {
        var distances = new byte[PermutationCount * SlicePermutationCount];
        Array.Fill(distances, Unvisited);
        var queue = new int[distances.Length];
        var tail = 1;
        distances[0] = 0;
        var nextReport = stopwatch.ElapsedMilliseconds;
        for (var head = 0; head < tail; head++)
        {
            if ((head & 4095) == 0)
            {
                if (token.IsCancellationRequested)
                    return null;
                if (stopwatch.ElapsedMilliseconds >= nextReport)
                {
                    nextReport = stopwatch.ElapsedMilliseconds + 250;
                    Report(stopwatch, 0, tail - head, tail,
                        $"Two-phase solver: building phase 2 {name} pruning table ({tail:N0}/{distances.Length:N0}).", progress);
                }
            }
            var key = queue[head];
            var permutationOffset = key / SlicePermutationCount * Phase2MoveCount;
            var sliceOffset = key % SlicePermutationCount * Phase2MoveCount;
            for (var m = 0; m < Phase2MoveCount; m++)
            {
                var next = permutationMoves[permutationOffset + m] * SlicePermutationCount + sliceMoves[sliceOffset + m];
                if (distances[next] != Unvisited)
                    continue;
                distances[next] = (byte)(distances[key] + 1);
                queue[tail++] = next;
            }
        }
        return distances;
    }

    private static int[] ReadPermutation(CubeState state, int[][] facelets, Dictionary<string, int> cubies) =>
        facelets.Select(indices => cubies[ColorKey(indices.Select(index => state.Stickers[index]))]).ToArray();

    private static Dictionary<string, int> BuildCornerCubies() =>
        CornerFacelets.Select((indices, i) => (Key: ColorKey(indices.Select(index => CubeState.SolvedStickers[index])), Index: i))
            .ToDictionary(pair => pair.Key, pair => pair.Index);

    // Lehmer code: identity is coordinate zero for all three permutations.
    private static int RankPermutation(ReadOnlySpan<int> permutation)
    {
        var rank = 0;
        for (var i = 0; i < permutation.Length; i++)
        {
            var smaller = 0;
            for (var j = i + 1; j < permutation.Length; j++)
                if (permutation[j] < permutation[i]) smaller++;
            rank = rank * (permutation.Length - i) + smaller;
        }
        return rank;
    }

    private static void UnrankPermutation(int rank, Span<int> permutation)
    {
        Span<int> digits = stackalloc int[8];
        for (var i = permutation.Length - 1; i >= 0; i--)
        {
            var radix = permutation.Length - i;
            digits[i] = rank % radix;
            rank /= radix;
        }
        Span<int> available = stackalloc int[8];
        for (var i = 0; i < permutation.Length; i++) available[i] = i;
        for (var i = 0; i < permutation.Length; i++)
        {
            var digit = digits[i];
            permutation[i] = available[digit];
            for (var j = digit; j < permutation.Length - i - 1; j++)
                available[j] = available[j + 1];
        }
    }
}
