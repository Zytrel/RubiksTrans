using System.Text;

namespace RubiksTrans;

/// <summary>
/// A 4x4 move in outer block turn metric: a single outer layer (U) or the two
/// layers on that side (Uw). Inner slices are expressed through wide moves.
/// </summary>
public readonly record struct Cube4Move(CubeFace Face, int Turns, bool Wide = false)
{
    public const int Count = 36;

    public Cube4Move Inverse() => this with { Turns = Turns == 2 ? 2 : 4 - Turns };

    /// <summary>0..35, ordered face (U R F D L B), then outer/wide, then turns.</summary>
    public int Index => ((((int)Face * 2) + (Wide ? 1 : 0)) * 3) + Turns - 1;

    /// <summary>0..11, one per face and width.</summary>
    public int Kind => ((int)Face * 2) + (Wide ? 1 : 0);

    public int Axis => Face switch
    {
        CubeFace.U or CubeFace.D => 0,
        CubeFace.R or CubeFace.L => 1,
        _ => 2
    };

    public override string ToString() => Face + (Wide ? "w" : "") + Turns switch
    {
        1 => "",
        2 => "2",
        3 => "'",
        _ => throw new InvalidOperationException("Turns must be 1, 2 or 3.")
    };

    public static IReadOnlyList<Cube4Move> All { get; } = Enumerable.Range(0, Count)
        .Select(index => new Cube4Move((CubeFace)(index / 6), (index % 3) + 1, (index / 3) % 2 == 1))
        .ToArray();

    public static bool TryParse(string text, out Cube4Move move)
    {
        move = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (!Enum.TryParse<CubeFace>(text[..1], ignoreCase: false, out var face) || !"URFDLB".Contains(text[0])) return false;
        var rest = text[1..];
        var wide = rest.StartsWith('w');
        if (wide) rest = rest[1..];
        int turns;
        switch (rest)
        {
            case "": turns = 1; break;
            case "2": case "2'": turns = 2; break;
            case "'": turns = 3; break;
            default: return false;
        }
        move = new Cube4Move(face, turns, wide);
        return true;
    }

    public static IReadOnlyList<Cube4Move> ParseSequence(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => TryParse(part, out var move) ? move : throw new FormatException($"Invalid 4x4 move: {part}"))
            .ToArray();
}

/// <summary>
/// Sticker layout and piece tables for the 4x4. Faces are stored U R F D L B with
/// 16 stickers each, row-major, using the same orientation as the 3x3 layout in
/// <see cref="CubeState"/> and the 3D view.
/// </summary>
internal static class Cube4Geometry
{
    public const int N = 4;
    public const int Stickers = 96;

    /// <summary>MovePermutations[move][source] = destination sticker index.</summary>
    public static readonly int[][] MovePermutations;
    public static readonly int[] CenterFacelets;
    public static readonly int[] CenterSlotOfFacelet;
    public static readonly int[][] WingFacelets;
    public static readonly int[] WingSlotOfFacelet;
    public static readonly int[][] CornerFacelets;
    /// <summary>WingOrientation[piece * 24 + slot] = facelet of slot that shows the piece's first color.</summary>
    public static readonly int[] WingOrientation;
    /// <summary>The wing slot that shares an edge position with this slot.</summary>
    public static readonly int[] WingPartner;
    /// <summary>
    /// One of the two wing orbits under &lt;U, D, F, B, R2, L2, Uw2, Dw2, Rw2, Lw2, Fw2, Bw2&gt;.
    /// Every edge position has one "high" and one "low" slot.
    /// </summary>
    public static readonly bool[] IsHighSlot;
    public static readonly int[][] CenterSlotPerm;
    public static readonly int[][] WingSlotPerm;
    public static readonly int[][] CornerSlotPerm;

    static Cube4Geometry()
    {
        MovePermutations = new int[Cube4Move.Count][];
        foreach (var move in Cube4Move.All)
        {
            var quarter = BuildQuarter(move.Face, move.Wide);
            var permutation = Enumerable.Range(0, Stickers).ToArray();
            for (var i = 0; i < move.Turns; i++) permutation = Compose(permutation, quarter);
            MovePermutations[move.Index] = permutation;
        }

        var centers = new List<int>();
        var wingsByCubie = new SortedDictionary<int, List<int>>();
        CenterSlotOfFacelet = Enumerable.Repeat(-1, Stickers).ToArray();
        for (var index = 0; index < Stickers; index++)
        {
            var offset = index % 16;
            var rowOuter = offset / 4 is 0 or 3;
            var colOuter = offset % 4 is 0 or 3;
            if (!rowOuter && !colOuter)
            {
                CenterSlotOfFacelet[index] = centers.Count;
                centers.Add(index);
            }
            else if (rowOuter != colOuter)
            {
                var s = FromIndex(index);
                var key = CubieKey(s);
                if (!wingsByCubie.TryGetValue(key, out var list)) wingsByCubie[key] = list = [];
                list.Add(index);
            }
        }

        CenterFacelets = centers.ToArray();
        WingFacelets = wingsByCubie.Values.Select(list => list.OrderBy(i => i).ToArray()).OrderBy(pair => pair[0]).ToArray();
        WingSlotOfFacelet = Enumerable.Repeat(-1, Stickers).ToArray();
        for (var slot = 0; slot < WingFacelets.Length; slot++)
            foreach (var facelet in WingFacelets[slot]) WingSlotOfFacelet[facelet] = slot;

        // Same cyclic order as the 3x3 corner table, scaled to the outer stickers.
        int[][] corners3 =
        [
            [8, 9, 20], [6, 18, 38], [0, 36, 47], [2, 45, 11],
            [29, 26, 15], [27, 44, 24], [33, 53, 42], [35, 17, 51]
        ];
        CornerFacelets = corners3.Select(corner => corner.Select(Scale3x3Corner).ToArray()).ToArray();

        CenterSlotPerm = MovePermutations.Select(p => CenterFacelets.Select(f => CenterSlotOfFacelet[p[f]]).ToArray()).ToArray();
        WingSlotPerm = MovePermutations.Select(p => WingFacelets.Select(pair => WingSlotOfFacelet[p[pair[0]]]).ToArray()).ToArray();
        var cornerSlotOfFacelet = Enumerable.Repeat(-1, Stickers).ToArray();
        for (var slot = 0; slot < 8; slot++)
            foreach (var facelet in CornerFacelets[slot]) cornerSlotOfFacelet[facelet] = slot;
        CornerSlotPerm = MovePermutations.Select(p => CornerFacelets.Select(c => cornerSlotOfFacelet[p[c[0]]]).ToArray()).ToArray();

        WingOrientation = BuildWingOrientation();
        WingPartner = new int[24];
        for (var a = 0; a < 24; a++)
        for (var b = 0; b < 24; b++)
            if (a != b && FaceSet(WingFacelets[a]) == FaceSet(WingFacelets[b])) WingPartner[a] = b;

        IsHighSlot = BuildHighOrbit();
    }

    public static IEnumerable<int> Phase3MoveIndices() => Cube4Move.All
        .Where(m => m.Turns == 2 || (!m.Wide && m.Face is CubeFace.U or CubeFace.D or CubeFace.F or CubeFace.B))
        .Select(m => m.Index);

    private static int FaceSet(int[] facelets) => facelets.Aggregate(0, (mask, f) => mask | (1 << (f / 16)));

    private static bool[] BuildHighOrbit()
    {
        var moves = Phase3MoveIndices().ToArray();
        var high = new bool[24];
        var queue = new Queue<int>();
        high[0] = true;
        queue.Enqueue(0);
        while (queue.Count > 0)
        {
            var slot = queue.Dequeue();
            foreach (var move in moves)
            {
                var next = WingSlotPerm[move][slot];
                if (high[next]) continue;
                high[next] = true;
                queue.Enqueue(next);
            }
        }

        if (high.Count(h => h) != 12 || Enumerable.Range(0, 24).Any(s => high[s] == high[WingPartner[s]]))
            throw new InvalidOperationException("4x4 wing orbits are inconsistent.");
        return high;
    }

    private static int[] BuildWingOrientation()
    {
        var result = Enumerable.Repeat(-1, 24 * 24).ToArray();
        var queue = new Queue<(int Piece, int Slot)>();
        for (var piece = 0; piece < 24; piece++)
        {
            result[piece * 24 + piece] = WingFacelets[piece][0];
            queue.Enqueue((piece, piece));
        }

        while (queue.Count > 0)
        {
            var (piece, slot) = queue.Dequeue();
            var facelet = result[piece * 24 + slot];
            foreach (var permutation in MovePermutations)
            {
                var nextFacelet = permutation[facelet];
                var nextSlot = WingSlotOfFacelet[nextFacelet];
                var key = piece * 24 + nextSlot;
                if (result[key] >= 0)
                {
                    if (result[key] != nextFacelet) throw new InvalidOperationException("4x4 wing orientation is not forced.");
                    continue;
                }

                result[key] = nextFacelet;
                queue.Enqueue((piece, nextSlot));
            }
        }

        return result;
    }

    private static int Scale3x3Corner(int index3)
    {
        var face = index3 / 9;
        var row = (index3 % 9) / 3;
        var col = index3 % 3;
        return face * 16 + (row == 0 ? 0 : 3) * 4 + (col == 0 ? 0 : 3);
    }

    private static int CubieKey(Sticker s)
    {
        static int Clamp(int v) => Math.Clamp(v, -3, 3) + 3;
        return (Clamp(s.X) * 7 + Clamp(s.Y)) * 7 + Clamp(s.Z);
    }

    private static int[] Compose(int[] first, int[] second) => first.Select(destination => second[destination]).ToArray();

    private static int[] BuildQuarter(CubeFace face, bool wide)
    {
        var result = new int[Stickers];
        for (var index = 0; index < Stickers; index++)
        {
            var sticker = FromIndex(index);
            var depth = Depth(sticker, face);
            if (depth == 1 || (wide && depth == 2)) sticker = sticker.Rotate(face);
            result[index] = sticker.ToIndex();
        }

        return result;
    }

    /// <summary>1 for the outer layer on that face, 2 for the next one, and so on.</summary>
    private static int Depth(Sticker s, CubeFace face)
    {
        var v = face switch
        {
            CubeFace.U => s.Y,
            CubeFace.D => -s.Y,
            CubeFace.R => s.X,
            CubeFace.L => -s.X,
            CubeFace.F => s.Z,
            CubeFace.B => -s.Z,
            _ => throw new InvalidOperationException()
        };
        return v >= 3 ? 1 : ((3 - v) / 2) + 1;
    }

    // Coordinates: in-plane positions are -3, -1, 1, 3; the sticker plane is at +-4.
    private static Sticker FromIndex(int index)
    {
        var face = (CubeFace)(index / 16);
        var row = (index % 16) / 4;
        var col = index % 4;
        int A(int k) => (2 * k) - 3;
        return face switch
        {
            CubeFace.U => new Sticker(A(col), 4, A(row), 0, 1, 0),
            CubeFace.R => new Sticker(4, -A(row), -A(col), 1, 0, 0),
            CubeFace.F => new Sticker(A(col), -A(row), 4, 0, 0, 1),
            CubeFace.D => new Sticker(A(col), -4, -A(row), 0, -1, 0),
            CubeFace.L => new Sticker(-4, -A(row), A(col), -1, 0, 0),
            CubeFace.B => new Sticker(-A(col), -A(row), -4, 0, 0, -1),
            _ => throw new InvalidOperationException()
        };
    }

    private readonly record struct Sticker(int X, int Y, int Z, int Nx, int Ny, int Nz)
    {
        public int ToIndex()
        {
            static int B(int v) => (v + 3) / 2;
            if (Ny == 1) return (0 * 16) + (B(Z) * 4) + B(X);
            if (Nx == 1) return (1 * 16) + (B(-Y) * 4) + B(-Z);
            if (Nz == 1) return (2 * 16) + (B(-Y) * 4) + B(X);
            if (Ny == -1) return (3 * 16) + (B(-Z) * 4) + B(X);
            if (Nx == -1) return (4 * 16) + (B(-Y) * 4) + B(Z);
            if (Nz == -1) return (5 * 16) + (B(-Y) * 4) + B(-X);
            throw new InvalidOperationException("Sticker normal is invalid.");
        }

        public Sticker Rotate(CubeFace face)
        {
            var (axis, sign) = face switch
            {
                CubeFace.U => ('Y', 1),
                CubeFace.D => ('Y', -1),
                CubeFace.R => ('X', 1),
                CubeFace.L => ('X', -1),
                CubeFace.F => ('Z', -1),
                CubeFace.B => ('Z', 1),
                _ => throw new InvalidOperationException()
            };
            var p = RotateVector(X, Y, Z, axis, sign);
            var n = RotateVector(Nx, Ny, Nz, axis, sign);
            return new Sticker(p.X, p.Y, p.Z, n.X, n.Y, n.Z);
        }

        private static (int X, int Y, int Z) RotateVector(int x, int y, int z, char axis, int sign) => (axis, sign) switch
        {
            ('X', 1) => (x, -z, y),
            ('X', -1) => (x, z, -y),
            ('Y', 1) => (z, y, -x),
            ('Y', -1) => (-z, y, x),
            ('Z', 1) => (-y, x, z),
            ('Z', -1) => (y, -x, z),
            _ => throw new InvalidOperationException()
        };
    }
}

/// <summary>A 4x4 cube as 96 sticker colors (W R G Y O B), faces U R F D L B.</summary>
public sealed record Cube4State(string Stickers)
{
    public const string ColorNames = "WRGYOB";
    public static string SolvedStickers { get; } = string.Concat(ColorNames.Select(color => new string(color, 16)));
    public static Cube4State Solved { get; } = new(SolvedStickers);

    public Cube4State Apply(Cube4Move move)
    {
        var permutation = Cube4Geometry.MovePermutations[move.Index];
        var next = new char[Cube4Geometry.Stickers];
        for (var source = 0; source < next.Length; source++) next[permutation[source]] = Stickers[source];
        return new Cube4State(new string(next));
    }

    public Cube4State Apply(IEnumerable<Cube4Move> moves) => moves.Aggregate(this, (state, move) => state.Apply(move));

    /// <summary>True when every face shows one color on its four center stickers and all six differ.</summary>
    public bool HasUniformCenters()
    {
        var colors = new HashSet<char>();
        for (var face = 0; face < 6; face++)
        {
            var color = Stickers[Cube4Geometry.CenterFacelets[face * 4]];
            for (var i = 1; i < 4; i++)
                if (Stickers[Cube4Geometry.CenterFacelets[face * 4 + i]] != color) return false;
            colors.Add(color);
        }

        return colors.Count == 6;
    }

    public bool IsValid(out string reason)
    {
        if (Stickers.Length != Cube4Geometry.Stickers || Stickers.Any(c => !ColorNames.Contains(c)))
        {
            reason = "a 4x4 cube needs 96 stickers in the colors W R G Y O B.";
            return false;
        }

        foreach (var color in ColorNames)
        {
            if (Stickers.Count(c => c == color) != 16)
            {
                reason = "there must be exactly sixteen stickers of each color.";
                return false;
            }
        }

        if (!TryReadCorners(out _, out var twist, out reason)) return false;
        if (twist % 3 != 0)
        {
            reason = "the corner twist is impossible (one corner is rotated in place).";
            return false;
        }

        return TryReadWings(out _, out reason);
    }

    /// <summary>
    /// Renames the pieces of <paramref name="start"/> so that <paramref name="target"/> becomes the solved cube.
    /// The same moves then turn the relabeled start into the solved cube and the real start into the real target.
    /// Needs a target whose centers are uniform per face, because same-colored center pieces cannot be told apart.
    /// </summary>
    public static bool TryRelabelToSolvedFrame(Cube4State start, Cube4State target, out Cube4State relabeled, out string reason)
    {
        relabeled = start;
        if (!start.IsValid(out reason)) { reason = $"Invalid start configuration: {reason}"; return false; }
        if (!target.IsValid(out reason)) { reason = $"Invalid target configuration: {reason}"; return false; }
        if (!target.HasUniformCenters())
        {
            reason = "the target centers are not one color per face.";
            return false;
        }

        var solved = SolvedStickers;
        var result = new char[Cube4Geometry.Stickers];

        // Centers: map each target face color to the standard color of that face.
        var centerColor = new Dictionary<char, char>();
        for (var face = 0; face < 6; face++)
            centerColor[target.Stickers[Cube4Geometry.CenterFacelets[face * 4]]] = solved[face * 16];
        foreach (var facelet in Cube4Geometry.CenterFacelets) result[facelet] = centerColor[start.Stickers[facelet]];

        // Corners are unique by color set; map each colored side to the solved color at that place in the target.
        var cornerColor = new Dictionary<(string Key, char Color), char>();
        foreach (var corner in Cube4Geometry.CornerFacelets)
        {
            var key = ColorKey(corner.Select(f => target.Stickers[f]));
            foreach (var facelet in corner) cornerColor[(key, target.Stickers[facelet])] = solved[facelet];
        }

        foreach (var corner in Cube4Geometry.CornerFacelets)
        {
            var key = ColorKey(corner.Select(f => start.Stickers[f]));
            foreach (var facelet in corner) result[facelet] = cornerColor[(key, start.Stickers[facelet])];
        }

        // Wings are unique by color pair and handedness.
        start.TryReadWings(out var startPieces, out _);
        target.TryReadWings(out var targetPieces, out _);
        var targetSlotOfPiece = new int[24];
        for (var slot = 0; slot < 24; slot++) targetSlotOfPiece[targetPieces[slot]] = slot;
        for (var slot = 0; slot < 24; slot++)
        {
            var piece = targetSlotOfPiece[startPieces[slot]];
            var first = Cube4Geometry.WingOrientation[piece * 24 + slot];
            var pair = Cube4Geometry.WingFacelets[slot];
            var second = pair[0] == first ? pair[1] : pair[0];
            result[first] = solved[Cube4Geometry.WingFacelets[piece][0]];
            result[second] = solved[Cube4Geometry.WingFacelets[piece][1]];
        }

        relabeled = new Cube4State(new string(result));
        return true;
    }

    /// <summary>The 3x3 seen by taking corners, one sticker of each paired edge and one center sticker per face.</summary>
    public CubeState ToPseudo3x3()
    {
        var stickers = new char[54];
        for (var face = 0; face < 6; face++)
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
        {
            static int Map(int v) => v == 0 ? 0 : v == 2 ? 3 : 1;
            stickers[face * 9 + row * 3 + col] = Stickers[face * 16 + Map(row) * 4 + Map(col)];
        }

        return new CubeState(new string(stickers));
    }

    /// <summary>Wing piece ids per slot (piece id = its home slot).</summary>
    internal bool TryReadWings(out int[] pieces, out string reason)
    {
        pieces = new int[24];
        var seen = new bool[24];
        var solved = SolvedStickers;
        for (var slot = 0; slot < 24; slot++)
        {
            var found = -1;
            for (var piece = 0; piece < 24 && found < 0; piece++)
            {
                var first = Cube4Geometry.WingOrientation[piece * 24 + slot];
                var pair = Cube4Geometry.WingFacelets[slot];
                var second = pair[0] == first ? pair[1] : pair[0];
                if (Stickers[first] == solved[Cube4Geometry.WingFacelets[piece][0]] &&
                    Stickers[second] == solved[Cube4Geometry.WingFacelets[piece][1]])
                    found = piece;
            }

            if (found < 0)
            {
                reason = $"invalid edge piece at edge sticker {Cube4Geometry.WingFacelets[slot][0] + 1}.";
                return false;
            }

            if (seen[found])
            {
                reason = "an edge piece appears twice.";
                return false;
            }

            seen[found] = true;
            pieces[slot] = found;
        }

        reason = "";
        return true;
    }

    /// <summary>Corner piece ids per position and the total twist.</summary>
    internal bool TryReadCorners(out int[] pieces, out int twist, out string reason)
    {
        pieces = new int[8];
        twist = 0;
        var seen = new bool[8];
        var solved = SolvedStickers;
        for (var position = 0; position < 8; position++)
        {
            var colors = Cube4Geometry.CornerFacelets[position].Select(f => Stickers[f]).ToArray();
            var found = -1;
            for (var piece = 0; piece < 8 && found < 0; piece++)
            {
                var home = Cube4Geometry.CornerFacelets[piece].Select(f => solved[f]).ToArray();
                for (var shift = 0; shift < 3; shift++)
                {
                    if (colors[shift] == home[0] && colors[(shift + 1) % 3] == home[1] && colors[(shift + 2) % 3] == home[2])
                    {
                        found = piece;
                        twist += shift;
                        break;
                    }
                }
            }

            if (found < 0)
            {
                reason = $"invalid corner piece at corner position {position + 1}.";
                return false;
            }

            if (seen[found])
            {
                reason = "a corner piece appears twice.";
                return false;
            }

            seen[found] = true;
            pieces[position] = found;
        }

        reason = "";
        return true;
    }

    private static string ColorKey(IEnumerable<char> colors) => new(colors.OrderBy(c => c).ToArray());

    public static string ToPrettyString(Cube4State state)
    {
        var builder = new StringBuilder();
        for (var face = 0; face < 6; face++)
            builder.Append("URFDLB"[face]).Append(": ").Append(state.Stickers.AsSpan(face * 16, 16)).AppendLine();
        return builder.ToString();
    }
}
