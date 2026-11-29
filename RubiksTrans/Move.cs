namespace RubiksTrans;

public enum CubeFace
{
    U,
    R,
    F,
    D,
    L,
    B
}

public readonly record struct CubeMove(CubeFace Face, int Turns, bool IsWholeCube = false)
{
    public CubeMove Inverse() => this with { Turns = Turns == 2 ? 2 : 4 - Turns };

    public int Axis => Face switch
    {
        CubeFace.U or CubeFace.D => 0,
        CubeFace.R or CubeFace.L => 1,
        CubeFace.F or CubeFace.B => 2,
        _ => throw new InvalidOperationException()
    };

    public int AxisOrder => Face switch
    {
        CubeFace.U or CubeFace.R or CubeFace.F => 0,
        CubeFace.D or CubeFace.L or CubeFace.B => 1,
        _ => throw new InvalidOperationException()
    };

    public override string ToString()
    {
        var name = IsWholeCube ? Face switch
        {
            CubeFace.R => "x", CubeFace.U => "y", CubeFace.F => "z",
            _ => throw new InvalidOperationException("Cube rotations use the R, U or F axis.")
        } : Face.ToString();
        return Turns switch
        {
            1 => name,
            2 => name + "2",
            3 => name + "'",
            _ => throw new InvalidOperationException("Turns must be 1, 2 or 3.")
        };
    }

    public static bool TryParse(string text, out CubeMove move)
    {
        move = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = text.Trim();
        if (text.Length is < 1 or > 2)
        {
            return false;
        }

        var rotation = text[0] is 'x' or 'y' or 'z';
        var face = text[0] switch { 'x' => CubeFace.R, 'y' => CubeFace.U, 'z' => CubeFace.F, _ => default };
        if (!rotation && (!Enum.TryParse(text[..1], out face) || !Enum.IsDefined(face))) return false;

        var turns = text.Length == 1
            ? 1
            : text[1] switch
            {
                '2' => 2,
                '\'' => 3,
                _ => 0
            };

        if (turns == 0)
        {
            return false;
        }

        move = new CubeMove(face, turns, rotation);
        return true;
    }

    public static IReadOnlyList<CubeMove> All { get; } =
    [
        new(CubeFace.U, 1), new(CubeFace.U, 2), new(CubeFace.U, 3),
        new(CubeFace.R, 1), new(CubeFace.R, 2), new(CubeFace.R, 3),
        new(CubeFace.F, 1), new(CubeFace.F, 2), new(CubeFace.F, 3),
        new(CubeFace.D, 1), new(CubeFace.D, 2), new(CubeFace.D, 3),
        new(CubeFace.L, 1), new(CubeFace.L, 2), new(CubeFace.L, 3),
        new(CubeFace.B, 1), new(CubeFace.B, 2), new(CubeFace.B, 3)
    ];

    /// <summary>
    /// Merges and cancels face turns on the same axis that end up next to each other, e.g. where two
    /// independently searched move sequences meet: "R R2" becomes "R'", "U D U'" becomes "D", and
    /// "R U U' R" becomes "R2". Turns on one axis commute, so the result is equivalent and never longer.
    /// Whole-cube rotations are kept as they are and act as barriers.
    /// </summary>
    public static List<CubeMove> Simplify(IEnumerable<CubeMove> moves)
    {
        var result = new List<CubeMove>();
        foreach (var move in moves)
        {
            if (move.IsWholeCube)
            {
                result.Add(move);
                continue;
            }

            var merged = false;
            for (var j = result.Count - 1; j >= 0 && !result[j].IsWholeCube && result[j].Axis == move.Axis; j--)
            {
                if (result[j].Face != move.Face) continue;
                var turns = (result[j].Turns + move.Turns) % 4;
                if (turns == 0)
                {
                    result.RemoveAt(j);
                    // Removing a move can bring new same-axis neighbours together; normalize them too.
                    result = Simplify(result);
                }
                else
                {
                    result[j] = result[j] with { Turns = turns };
                }
                merged = true;
                break;
            }

            if (!merged) result.Add(move);
        }

        return result;
    }

    public static IReadOnlyList<CubeMove> Rotations { get; } =
        new[] { CubeFace.R, CubeFace.U, CubeFace.F }
            .SelectMany(face => Enumerable.Range(1, 3).Select(turns => new CubeMove(face, turns, true))).ToArray();

    public static IReadOnlyList<CubeMove> AllowedAfter(CubeMove? previousMove, bool forward)
    {
        if (previousMove is null)
        {
            return All;
        }

        var byFace = forward ? ForwardAllowedMovesByPreviousFace : BackwardAllowedMovesByPreviousFace;
        return byFace[(int)previousMove.Value.Face];
    }

    private static IReadOnlyList<CubeMove>[] ForwardAllowedMovesByPreviousFace { get; } = BuildAllowedMovesByPreviousFace(forward: true);
    private static IReadOnlyList<CubeMove>[] BackwardAllowedMovesByPreviousFace { get; } = BuildAllowedMovesByPreviousFace(forward: false);

    private static IReadOnlyList<CubeMove>[] BuildAllowedMovesByPreviousFace(bool forward)
    {
        var result = new IReadOnlyList<CubeMove>[Enum.GetValues<CubeFace>().Length];

        foreach (var face in Enum.GetValues<CubeFace>())
        {
            var previous = new CubeMove(face, 1);
            result[(int)face] = All.Where(move => !IsRedundantAfter(previous, move, forward)).ToArray();
        }

        return result;
    }

    private static bool IsRedundantAfter(CubeMove previousMove, CubeMove nextMove, bool forward)
    {
        if (previousMove.Face == nextMove.Face)
        {
            return true;
        }

        return previousMove.Axis == nextMove.Axis &&
               (forward
                   ? previousMove.AxisOrder > nextMove.AxisOrder
                   : previousMove.AxisOrder < nextMove.AxisOrder);
    }
}
