using System.Text;

namespace RubiksTrans;

public sealed record CubeState(string Stickers)
{
    public const string SolvedStickers = "WWWWWWWWWRRRRRRRRRGGGGGGGGGYYYYYYYYYOOOOOOOOOBBBBBBBBB";
    private const string ColorNames = "WRGYOB";
    private static readonly Dictionary<CubeMove, int[]> MovePermutations = BuildMovePermutations();
    private static readonly int[] CenterIndices = [4, 13, 22, 31, 40, 49];
    private static readonly char[] CenterColors = ['W', 'R', 'G', 'Y', 'O', 'B'];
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
    private static readonly Dictionary<string, int> CornerCubies = BuildCubieLookup(CornerFacelets);
    private static readonly Dictionary<string, int> EdgeCubies = BuildCubieLookup(EdgeFacelets);

    public static CubeState Solved { get; } = new(SolvedStickers);

    public CubeState Apply(CubeMove move)
    {
        var permutation = MovePermutations[move];
        var next = new char[54];

        for (var source = 0; source < Stickers.Length; source++)
        {
            next[permutation[source]] = Stickers[source];
        }

        return new CubeState(new string(next));
    }

    public bool HasValidColorCounts()
    {
        if (Stickers.Length != 54)
        {
            return false;
        }

        foreach (var color in ColorNames)
        {
            if (Stickers.Count(sticker => sticker == color) != 9)
            {
                return false;
            }
        }

        return Stickers.All(ColorNames.Contains);
    }

    // Check the cube in its physical center frame rather than requiring one
    // fixed orientation in the editor.
    public bool IsValidSolverInput3x3(out string reason)
    {
        if (!HasValidColorCounts())
        {
            reason = "there must be exactly nine stickers of each color.";
            return false;
        }

        if (CenterIndices.Select(index => Stickers[index]).Distinct().Count() != 6)
        {
            reason = "the six centers must contain each color once.";
            return false;
        }

        if (!TryAlignCentersTo(Solved, out var aligned, out _))
        {
            reason = "the center colors do not form a physical rotation of the standard color scheme.";
            return false;
        }
        return aligned.IsPhysicallyValid3x3(out reason);
    }

    internal static bool HasValid4x4Centers(string stickers, out string reason)
    {
        // Inner slice turns can distribute the four centers of a color across several faces.
        var centers = stickers.Where((_, i) => i % 16 is 5 or 6 or 9 or 10).ToArray();
        var errors = ColorNames.Select(c => (Color: c, Count: centers.Count(value => value == c)))
            .Where(item => item.Count != 4).ToArray();
        reason = errors.Length == 0 ? "" : "Expected four center pieces of each color. Found " +
            string.Join(", ", errors.Select(item => $"{item.Color}: {item.Count}")) + ".";
        return errors.Length == 0;
    }

    public bool TryAlignCentersTo(CubeState target, out CubeState aligned, out IReadOnlyList<CubeMove> moves)
    {
        var queue = new Queue<(CubeState State, CubeMove[] Moves)>();
        var seen = new HashSet<string>();
        queue.Enqueue((this, []));
        while (queue.TryDequeue(out var item))
        {
            var key = new string(CenterIndices.Select(index => item.State.Stickers[index]).ToArray());
            if (!seen.Add(key)) continue;
            if (item.State.HasSameCenters(target))
            {
                aligned = item.State;
                moves = item.Moves;
                return true;
            }
            foreach (var rotation in CubeMove.Rotations)
                queue.Enqueue((item.State.Apply(rotation), [.. item.Moves, rotation]));
        }
        aligned = this;
        moves = [];
        return false;
    }

    public CubeState InStandardCenterColorFrame()
    {
        var colors = new Dictionary<char, char>();
        for (var i = 0; i < CenterIndices.Length; i++) colors[Stickers[CenterIndices[i]]] = CenterColors[i];
        return new CubeState(new string(Stickers.Select(color => colors[color]).ToArray()));
    }

    // Relabel individual cubie stickers by their positions in the target. This
    // commutes with face turns, turning an arbitrary target into the identity.
    public CubeState RelativeTo(CubeState target)
    {
        var current = StickerIdentities();
        var goal = target.StickerIdentities();
        var inverse = new int[54];
        for (var i = 0; i < 54; i++) inverse[goal[i]] = i;
        return new CubeState(new string(current.Select(identity => SolvedStickers[inverse[identity]]).ToArray()));
    }

    private int[] StickerIdentities()
    {
        var identities = Enumerable.Range(0, 54).ToArray();
        void Read(int[][] facelets, Dictionary<string, int> cubies)
        {
            foreach (var indices in facelets)
            {
                var cubie = cubies[ColorKey(indices.Select(index => Stickers[index]))];
                foreach (var index in indices)
                    identities[index] = facelets[cubie].Single(solvedIndex => SolvedStickers[solvedIndex] == Stickers[index]);
            }
        }
        Read(CornerFacelets, CornerCubies);
        Read(EdgeFacelets, EdgeCubies);
        return identities;
    }

    public bool HasSameCenters(CubeState other) =>
        CenterIndices.All(index => Stickers[index] == other.Stickers[index]);

    public CubeState WithStandardCenters() => WithCentersFrom(Solved);

    public CubeState WithCentersFrom(CubeState other)
    {
        if (HasSameCenters(other)) return this;
        var stickers = Stickers.ToCharArray();
        foreach (var index in CenterIndices)
            stickers[index] = other.Stickers[index];
        return new CubeState(new string(stickers));
    }

    public bool IsPhysicallyValid3x3(out string reason)
    {
        if (!HasValidColorCounts())
        {
            reason = "there must be exactly nine stickers of each color.";
            return false;
        }

        for (var i = 0; i < CenterIndices.Length; i++)
        {
            if (Stickers[CenterIndices[i]] != CenterColors[i])
            {
                reason = "center stickers must match the standard color scheme.";
                return false;
            }
        }

        if (!TryReadCorners(out var cornerPermutation, out reason))
        {
            return false;
        }

        if (!TryReadEdges(out var edgePermutation, out reason))
        {
            return false;
        }

        if (PermutationParity(cornerPermutation) != PermutationParity(edgePermutation))
        {
            reason = "corner and edge permutation parity do not match.";
            return false;
        }

        reason = "valid 3x3 cube configuration.";
        return true;
    }

    public static CubeState FromFaceColors(IReadOnlyList<char> stickers)
    {
        if (stickers.Count != 54)
        {
            throw new ArgumentException("A cube state must contain exactly 54 stickers.", nameof(stickers));
        }

        return new CubeState(new string(stickers.ToArray()));
    }

    public static string ToPrettyString(CubeState state)
    {
        var builder = new StringBuilder();
        var faceNames = Enum.GetNames<CubeFace>();

        for (var face = 0; face < 6; face++)
        {
            builder.Append(faceNames[face]).Append(':');
            for (var i = 0; i < 9; i++)
            {
                if (i % 3 == 0)
                {
                    builder.Append(' ');
                }

                builder.Append(state.Stickers[face * 9 + i]);
            }

            if (face < 5)
            {
                builder.Append(" | ");
            }
        }

        return builder.ToString();
    }

    private static Dictionary<CubeMove, int[]> BuildMovePermutations()
    {
        var result = new Dictionary<CubeMove, int[]>();

        foreach (var move in CubeMove.All.Concat(CubeMove.Rotations))
        {
            var permutation = Enumerable.Range(0, 54).ToArray();

            for (var turn = 0; turn < move.Turns; turn++)
            {
                permutation = Compose(permutation, BuildQuarterTurnPermutation(move.Face, move.IsWholeCube));
            }

            result[move] = permutation;
        }

        return result;
    }

    private static Dictionary<string, int> BuildCubieLookup(IReadOnlyList<int[]> facelets)
    {
        var lookup = new Dictionary<string, int>();
        for (var i = 0; i < facelets.Count; i++)
        {
            lookup[ColorKey(facelets[i].Select(index => SolvedStickers[index]))] = i;
        }

        return lookup;
    }

    private bool TryReadCorners(out int[] permutation, out string reason)
    {
        permutation = new int[CornerFacelets.Length];
        var seen = new bool[CornerFacelets.Length];
        var orientationSum = 0;

        for (var position = 0; position < CornerFacelets.Length; position++)
        {
            var colors = CornerFacelets[position].Select(index => Stickers[index]).ToArray();
            if (!CornerCubies.TryGetValue(ColorKey(colors), out var cubie))
            {
                reason = $"invalid corner cubie at corner position {position + 1}.";
                return false;
            }

            if (seen[cubie])
            {
                reason = "duplicate corner cubie.";
                return false;
            }

            seen[cubie] = true;
            permutation[position] = cubie;
            var orientation = Array.FindIndex(colors, color => color is 'W' or 'Y');
            for (var i = 0; i < 3; i++)
            {
                if (colors[(i + orientation) % 3] != SolvedStickers[CornerFacelets[cubie][i]])
                {
                    reason = "a corner has mirrored sticker order.";
                    return false;
                }
            }
            orientationSum += orientation;
        }

        if (orientationSum % 3 != 0)
        {
            reason = "corner twist orientations do not balance.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private bool TryReadEdges(out int[] permutation, out string reason)
    {
        permutation = new int[EdgeFacelets.Length];
        var seen = new bool[EdgeFacelets.Length];
        var orientationSum = 0;

        for (var position = 0; position < EdgeFacelets.Length; position++)
        {
            var indices = EdgeFacelets[position];
            var colors = indices.Select(index => Stickers[index]).ToArray();
            if (!EdgeCubies.TryGetValue(ColorKey(colors), out var cubie))
            {
                reason = $"invalid edge cubie at edge position {position + 1}.";
                return false;
            }

            if (seen[cubie])
            {
                reason = "duplicate edge cubie.";
                return false;
            }

            seen[cubie] = true;
            permutation[position] = cubie;
            var hasUpDown = colors.Any(color => color is 'W' or 'Y');
            var oriented = hasUpDown ? colors[0] is 'W' or 'Y' : colors[0] is 'G' or 'B';
            if (!oriented) orientationSum++;
        }

        if (orientationSum % 2 != 0)
        {
            reason = "edge flip orientations do not balance.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static int PermutationParity(IReadOnlyList<int> permutation)
    {
        var inversions = 0;
        for (var i = 0; i < permutation.Count; i++)
        {
            for (var j = i + 1; j < permutation.Count; j++)
            {
                if (permutation[i] > permutation[j])
                {
                    inversions++;
                }
            }
        }

        return inversions % 2;
    }

    private static string ColorKey(IEnumerable<char> colors)
    {
        return new string(colors.OrderBy(static color => color).ToArray());
    }


    private static int[] Compose(int[] existing, int[] quarterTurn)
    {
        var result = new int[54];

        for (var source = 0; source < existing.Length; source++)
        {
            result[source] = quarterTurn[existing[source]];
        }

        return result;
    }

    private static int[] BuildQuarterTurnPermutation(CubeFace face, bool wholeCube)
    {
        var result = new int[54];

        for (var index = 0; index < 54; index++)
        {
            var sticker = Sticker.FromIndex(index);

            if (wholeCube || IsInTurningLayer(sticker, face))
            {
                sticker = sticker.Rotate(face);
            }

            result[index] = sticker.ToIndex();
        }

        return result;
    }

    private static bool IsInTurningLayer(Sticker sticker, CubeFace face)
    {
        return face switch
        {
            CubeFace.U => sticker.Y == 1,
            CubeFace.D => sticker.Y == -1,
            CubeFace.R => sticker.X == 1,
            CubeFace.L => sticker.X == -1,
            CubeFace.F => sticker.Z == 1,
            CubeFace.B => sticker.Z == -1,
            _ => false
        };
    }

    private readonly record struct Sticker(int X, int Y, int Z, int Nx, int Ny, int Nz)
    {
        public static Sticker FromIndex(int index)
        {
            var face = index / 9;
            var offset = index % 9;
            var row = offset / 3;
            var col = offset % 3;

            return (CubeFace)face switch
            {
                CubeFace.U => new Sticker(col - 1, 1, row - 1, 0, 1, 0),
                CubeFace.R => new Sticker(1, 1 - row, 1 - col, 1, 0, 0),
                CubeFace.F => new Sticker(col - 1, 1 - row, 1, 0, 0, 1),
                CubeFace.D => new Sticker(col - 1, -1, 1 - row, 0, -1, 0),
                CubeFace.L => new Sticker(-1, 1 - row, col - 1, -1, 0, 0),
                CubeFace.B => new Sticker(1 - col, 1 - row, -1, 0, 0, -1),
                _ => throw new InvalidOperationException()
            };
        }

        public int ToIndex()
        {
            if (Ny == 1)
            {
                return ((int)CubeFace.U * 9) + ((Z + 1) * 3) + (X + 1);
            }

            if (Nx == 1)
            {
                return ((int)CubeFace.R * 9) + ((1 - Y) * 3) + (1 - Z);
            }

            if (Nz == 1)
            {
                return ((int)CubeFace.F * 9) + ((1 - Y) * 3) + (X + 1);
            }

            if (Ny == -1)
            {
                return ((int)CubeFace.D * 9) + ((1 - Z) * 3) + (X + 1);
            }

            if (Nx == -1)
            {
                return ((int)CubeFace.L * 9) + ((1 - Y) * 3) + (Z + 1);
            }

            if (Nz == -1)
            {
                return ((int)CubeFace.B * 9) + ((1 - Y) * 3) + (1 - X);
            }

            throw new InvalidOperationException("Sticker normal is invalid.");
        }

        public Sticker Rotate(CubeFace face)
        {
            var turns = face switch
            {
                CubeFace.U => (Axis: 'Y', Sign: 1),
                CubeFace.D => (Axis: 'Y', Sign: -1),
                CubeFace.R => (Axis: 'X', Sign: 1),
                CubeFace.L => (Axis: 'X', Sign: -1),
                CubeFace.F => (Axis: 'Z', Sign: -1),
                CubeFace.B => (Axis: 'Z', Sign: 1),
                _ => throw new InvalidOperationException()
            };

            var position = RotateVector(X, Y, Z, turns.Axis, turns.Sign);
            var normal = RotateVector(Nx, Ny, Nz, turns.Axis, turns.Sign);
            return new Sticker(position.X, position.Y, position.Z, normal.X, normal.Y, normal.Z);
        }

        private static (int X, int Y, int Z) RotateVector(int x, int y, int z, char axis, int sign)
        {
            return (axis, sign) switch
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
}
