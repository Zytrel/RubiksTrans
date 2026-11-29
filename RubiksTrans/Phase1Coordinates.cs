namespace RubiksTrans;

public sealed partial class TwoPhaseReductionSolver
{
    private const int Phase1MoveCount = 18;
    private sealed record Phase1MoveTables(int[] Corners, int[] Edges, int[] Slice);
    private readonly record struct Phase1Coordinates(int Corners, int Edges, int Slice);
    private static readonly Lazy<Phase1MoveTables> Phase1Transitions = new(() => new(
        BuildCoordinateMoves(CornerOrientationCount, CornerOrientationCoordinate),
        BuildCoordinateMoves(EdgeOrientationCount, EdgeOrientationCoordinate),
        BuildCoordinateMoves(SliceCombinationCount, SliceCombinationCoordinate)));

    private static int[] BuildCoordinateMoves(int count, Func<CubeState, int> coordinate)
    {
        var transitions = new int[count * Phase1MoveCount];
        var seen = new bool[count];
        var queue = new Queue<CubeState>();
        queue.Enqueue(CubeState.Solved);
        seen[coordinate(CubeState.Solved)] = true;
        while (queue.TryDequeue(out var state))
        {
            var offset = coordinate(state) * Phase1MoveCount;
            for (var m = 0; m < Phase1MoveCount; m++)
            {
                var next = state.Apply(CubeMove.All[m]);
                var key = coordinate(next);
                transitions[offset + m] = key;
                if (seen[key]) continue;
                seen[key] = true;
                queue.Enqueue(next);
            }
        }
        return transitions;
    }

    private static byte[] BuildCoordinatePruning(int count, int[] moves, int[] sliceMoves)
    {
        var distances = new byte[count * SliceCombinationCount];
        Array.Fill(distances, Unvisited);
        var queue = new int[distances.Length];
        var root = SliceCombinationCoordinate(CubeState.Solved);
        distances[root] = 0;
        queue[0] = root;
        var tail = 1;
        for (var head = 0; head < tail; head++)
        {
            var key = queue[head];
            var offset = key / SliceCombinationCount * Phase1MoveCount;
            var sliceOffset = key % SliceCombinationCount * Phase1MoveCount;
            for (var m = 0; m < Phase1MoveCount; m++)
            {
                var next = moves[offset + m] * SliceCombinationCount + sliceMoves[sliceOffset + m];
                if (distances[next] != Unvisited) continue;
                distances[next] = (byte)(distances[key] + 1);
                queue[tail++] = next;
            }
        }
        return distances;
    }

    private static Phase1Coordinates ReadPhase1Coordinates(CubeState state) => new(
        CornerOrientationCoordinate(state), EdgeOrientationCoordinate(state), SliceCombinationCoordinate(state));

    private static int Phase1Heuristic(Phase1Coordinates state, Phase1PruningTables tables) =>
        Math.Max(tables.CornerSlice[state.Corners * SliceCombinationCount + state.Slice],
                 tables.EdgeSlice[state.Edges * SliceCombinationCount + state.Slice]);
}
