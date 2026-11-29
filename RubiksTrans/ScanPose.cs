using System.Numerics;

namespace RubiksTrans;

internal sealed record ScanPose(CubeFace Face, string Name, CubeFace Top, int ClockwiseTurnsToUpright)
{
    // In scan order each neighboring pair differs by one physical quarter-turn.
    internal static readonly ScanPose[] Steps =
    [
        new(CubeFace.F, "Front", CubeFace.U, 0), new(CubeFace.R, "Right", CubeFace.U, 0),
        new(CubeFace.B, "Back", CubeFace.U, 0), new(CubeFace.U, "Up", CubeFace.F, 2),
        new(CubeFace.L, "Left", CubeFace.F, 1), new(CubeFace.D, "Down", CubeFace.F, 0)
    ];

    internal static Vector3 Normal(CubeFace face) => face switch
    {
        CubeFace.F => Vector3.UnitZ, CubeFace.B => -Vector3.UnitZ,
        CubeFace.U => Vector3.UnitY, CubeFace.D => -Vector3.UnitY,
        CubeFace.R => Vector3.UnitX, _ => -Vector3.UnitX
    };

    internal Quaternion Orientation()
    {
        var front = Normal(Face);
        var up = Normal(Top);
        var right = Vector3.Cross(up, front);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            right.X, up.X, front.X, 0, right.Y, up.Y, front.Y, 0,
            right.Z, up.Z, front.Z, 0, 0, 0, 0, 1));
    }

    internal int UprightIndex(int index, int size)
    {
        int row = index / size, col = index % size;
        for (int i = 0; i < ClockwiseTurnsToUpright; i++)
            (row, col) = (col, size - 1 - row);
        return row * size + col;
    }
}
