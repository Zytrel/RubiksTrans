using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RubiksTrans;

public sealed record Cube4SolverResult(
    bool Found,
    IReadOnlyList<Cube4Move> Moves,
    IReadOnlyList<int> PhaseLengths,
    TimeSpan Elapsed,
    string Message);

/// <summary>
/// 4x4 reduction solver in outer block turn metric:
/// phase 1 puts the L/R centers on L/R, phase 2 solves all centers, separates the
/// wings into their two orbits and removes OLL parity, phase 3 pairs all edges with
/// solved centers and no PLL parity, phase 4 solves the resulting pseudo-3x3 with
/// the existing two-phase solver. Each 4x4 phase is IDA* with cached pruning tables.
/// </summary>
public sealed class Cube4ReductionSolver
{
    private const int Phase1Candidates = 40;

    public Cube4SolverResult Solve(
        Cube4State start, Cube4State target, TimeSpan improveBudget,
        Action<string>? log, CancellationToken cancellationToken,
        Action<IReadOnlyList<Cube4Move>>? improved = null)
    {
        var stopwatch = Stopwatch.StartNew();
        Cube4SolverResult Fail(string message) => new(false, [], [], stopwatch.Elapsed, message);

        if (!start.IsValid(out var reason)) return Fail($"Invalid start configuration: {reason}");
        if (!target.IsValid(out reason)) return Fail($"Invalid target configuration: {reason}");
        if (start == target) return new Cube4SolverResult(true, [], [0, 0, 0, 0], stopwatch.Elapsed, "Start and target are identical.");

        try
        {
            var tables = Cube4Tables.Get(log, cancellationToken);
            IReadOnlyList<Cube4Move> moves;
            IReadOnlyList<int> phases;
            string message;
            if (target.HasUniformCenters())
            {
                Cube4State.TryRelabelToSolvedFrame(start, target, out var relabeled, out _);
                (moves, phases) = SolveToSolved(tables, relabeled, stopwatch, improveBudget, log, cancellationToken, improved)
                    ?? throw new InvalidOperationException("No reduction solution was found.");
                message = $"4x4 reduction solution: {moves.Count} moves (phases {string.Join(" + ", phases)}).";
            }
            else
            {
                // Same-colored centers cannot be told apart, so a target with mixed center faces
                // is reached through the solved cube: solve the start, then undo a solution of the target.
                log?.Invoke("Target centers are mixed: solving via the solved cube.");
                var half = improveBudget / 2;
                Cube4State.TryRelabelToSolvedFrame(start, Cube4State.Solved, out var startFrame, out _);
                var toSolved = SolveToSolved(tables, startFrame, stopwatch, half, log, cancellationToken, null)
                    ?? throw new InvalidOperationException("No reduction solution was found for the start.");
                Cube4State.TryRelabelToSolvedFrame(target, Cube4State.Solved, out var targetFrame, out _);
                var targetToSolved = SolveToSolved(tables, targetFrame, Stopwatch.StartNew(), half, log, cancellationToken, null)
                    ?? throw new InvalidOperationException("No reduction solution was found for the target.");
                moves = Simplify(toSolved.Moves.Concat(targetToSolved.Moves.Reverse().Select(m => m.Inverse())));
                phases = [toSolved.Moves.Count, targetToSolved.Moves.Count];
                message = $"4x4 solution via the solved cube: {moves.Count} moves ({phases[0]} to solved, {phases[1]} to the target).";
            }

            if (start.Apply(moves) != target)
                return Fail("4x4 solver verification failed: the moves do not produce the target.");
            log?.Invoke(message);
            return new Cube4SolverResult(true, moves, phases, stopwatch.Elapsed, message);
        }
        catch (OperationCanceledException)
        {
            return Fail("Search canceled.");
        }
    }

    private static (IReadOnlyList<Cube4Move> Moves, IReadOnlyList<int> Phases)? SolveToSolved(
        Cube4Tables tables, Cube4State state, Stopwatch stopwatch, TimeSpan improveBudget,
        Action<string>? log, CancellationToken token, Action<IReadOnlyList<Cube4Move>>? improved)
    {
        (IReadOnlyList<Cube4Move> Moves, IReadOnlyList<int> Phases)? best = null;
        var firstAt = TimeSpan.Zero;
        var haveFirst = false;
        var tried = 0;
        foreach (var phase1 in new Phase1Search(tables).Solutions(state, Phase1Candidates, token))
        {
            tried++;
            var after1 = state.Apply(phase1);
            var phase2 = new Phase2Search(tables).Solve(after1, token);
            if (phase2 is null) continue;
            var after2 = after1.Apply(phase2);
            var phase3 = new Phase3Search(tables).Solve(after2, token);
            if (phase3 is null) continue;
            var after3 = after2.Apply(phase3);
            var phase4 = SolvePseudo3x3(after3, token);
            if (phase4 is null) continue;

            var total = Simplify(phase1.Concat(phase2).Concat(phase3).Concat(phase4));
            if (best is null || total.Count < best.Value.Moves.Count)
            {
                best = (total, [phase1.Count, phase2.Count, phase3.Count, phase4.Count]);
                if (!haveFirst) { firstAt = stopwatch.Elapsed; haveFirst = true; }
                log?.Invoke($"4x4: {total.Count} moves after {stopwatch.Elapsed.TotalMilliseconds:F0} ms " +
                            $"(phases {phase1.Count}/{phase2.Count}/{phase3.Count}/{phase4.Count}, candidate {tried}).");
                improved?.Invoke(total);
            }

            if (haveFirst && stopwatch.Elapsed - firstAt >= improveBudget) break;
        }

        return best;
    }

    private static IReadOnlyList<Cube4Move>? SolvePseudo3x3(Cube4State state, CancellationToken token)
    {
        var pseudo = state.ToPseudo3x3();
        if (pseudo == CubeState.Solved) return [];
        if (!pseudo.IsValidSolverInput3x3(out _)) return null;
        var result = new TwoPhaseReductionSolver().Solve(pseudo, CubeState.Solved, 30, null, null, token);
        if (!result.Found || result.Moves.Any(m => m.IsWholeCube)) return null;
        var moves = result.Moves.Select(m => new Cube4Move(m.Face, m.Turns)).ToArray();
        return state.Apply(moves) == Cube4State.Solved ? moves : null;
    }

    /// <summary>Merges and cancels moves of the same kind inside each run of same-axis moves.</summary>
    public static IReadOnlyList<Cube4Move> Simplify(IEnumerable<Cube4Move> moves)
    {
        var result = new List<Cube4Move>();
        foreach (var move in moves)
        {
            var merged = false;
            for (var i = result.Count - 1; i >= 0 && result[i].Axis == move.Axis; i--)
            {
                if (result[i].Kind != move.Kind) continue;
                var turns = (result[i].Turns + move.Turns) % 4;
                if (turns == 0) result.RemoveAt(i);
                else result[i] = result[i] with { Turns = turns };
                merged = true;
                break;
            }

            if (!merged) result.Add(move);
        }

        return result;
    }

    internal static bool Allowed(int previousKind, Cube4Move move)
    {
        if (previousKind < 0) return true;
        if (previousKind == move.Kind) return false;
        var previousAxis = (previousKind / 2) switch { 0 or 3 => 0, 1 or 4 => 1, _ => 2 };
        return previousAxis != move.Axis || move.Kind > previousKind;
    }
}

/// <summary>Phase 1: the eight L/R center pieces onto the L and R faces. All 36 moves.</summary>
internal sealed class Phase1Search(Cube4Tables tables)
{
    private readonly int[] _path = new int[16];
    private readonly uint[] _mask = new uint[17];
    private long _nodes;

    public IEnumerable<IReadOnlyList<Cube4Move>> Solutions(Cube4State state, int limit, CancellationToken token)
    {
        var masks = Cube4Tables.CenterColorMasks(state);
        _mask[0] = masks[1] | masks[4];
        int h = tables.Phase1[_mask[0]];
        var found = 0;
        for (var depth = h; depth <= h + 1 && depth <= 12 && found < limit; depth++)
        {
            var batch = new List<IReadOnlyList<Cube4Move>>();
            Collect(0, depth, -1, batch, limit - found, token);
            foreach (var solution in batch)
            {
                found++;
                yield return solution;
            }
        }
    }

    private void Collect(int level, int remaining, int previousKind, List<IReadOnlyList<Cube4Move>> output, int limit, CancellationToken token)
    {
        if ((++_nodes & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
        var h = tables.Phase1[_mask[level]];
        if (h > remaining) return;
        if (h == 0)
        {
            // Only paths that reach the goal exactly at this depth; shorter ones were listed before.
            if (remaining == 0) output.Add(_path.Take(level).Select(i => Cube4Move.All[i]).ToArray());
            return;
        }

        foreach (var move in Cube4Move.All)
        {
            if (output.Count >= limit) return;
            if (!Cube4ReductionSolver.Allowed(previousKind, move)) continue;
            _mask[level + 1] = Cube4Tables.ApplyCenterMask(_mask[level], move.Index);
            _path[level] = move.Index;
            Collect(level + 1, remaining - 1, move.Kind, output, limit, token);
        }
    }
}

/// <summary>
/// Phase 2: all centers solved, every wing in its own orbit, even wing permutation (no OLL parity).
/// Moves keep L/R centers on L/R: U D F B R L, Rw Lw, Uw2 Dw2 Fw2 Bw2.
/// </summary>
internal sealed class Phase2Search(Cube4Tables tables)
{
    private const int MaxDepth = 22;
    private readonly int[] _path = new int[MaxDepth + 1];
    // Per level: masks W, Y, G, B(lue), O, high-type wings, wing parity.
    private readonly uint[,] _s = new uint[MaxDepth + 2, 7];
    private long _nodes;

    public IReadOnlyList<Cube4Move>? Solve(Cube4State state, CancellationToken token)
    {
        var masks = Cube4Tables.CenterColorMasks(state);
        state.TryReadWings(out var pieces, out _);
        _s[0, 0] = masks[0];
        _s[0, 1] = masks[3];
        _s[0, 2] = masks[2];
        _s[0, 3] = masks[5];
        _s[0, 4] = masks[4];
        _s[0, 5] = Cube4Tables.HighTypeMask(pieces);
        _s[0, 6] = (uint)Cube4Tables.Parity(pieces);
        for (var depth = H(0); depth <= MaxDepth; depth++)
            if (Search(0, depth, -1, token)) return _path.Take(_found).Select(i => Cube4Move.All[i]).ToArray();
        return null;
    }

    private int _found;

    private int H(int level)
    {
        var w16 = Cube4Tables.CompressNonLr(_s[level, 0]);
        var y16 = Cube4Tables.CompressNonLr(_s[level, 1]);
        var g16 = Cube4Tables.CompressNonLr(_s[level, 2]);
        var o8 = Cube4Tables.Rank8[Cube4Tables.CompressLr(_s[level, 4])];
        var parity = (int)_s[level, 6];
        int h = Cube4Tables.GetNibble(tables.Phase2Centers, Cube4Tables.Phase2CenterIndex(w16, y16, g16));
        h = Math.Max(h, tables.Phase2LU[((o8 * 1820) + Cube4Tables.Rank16[w16]) * 2 + parity]);
        return Math.Max(h, tables.Phase2Separation[(int)(_s[level, 5] * 2) + parity]);
    }

    private bool Search(int level, int remaining, int previousKind, CancellationToken token)
    {
        if ((++_nodes & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
        var h = H(level);
        if (h > remaining) return false;
        if (h == 0)
        {
            _found = level;
            return true;
        }

        foreach (var index in Cube4Tables.Phase2Moves)
        {
            var move = Cube4Move.All[index];
            if (!Cube4ReductionSolver.Allowed(previousKind, move)) continue;
            for (var i = 0; i < 5; i++) _s[level + 1, i] = Cube4Tables.ApplyCenterMask(_s[level, i], index);
            _s[level + 1, 5] = Cube4Tables.ApplyWingMask(_s[level, 5], index);
            _s[level + 1, 6] = _s[level, 6] ^ Cube4Tables.WingParityFlip[index];
            _path[level] = index;
            if (Search(level + 1, remaining - 1, move.Kind, token)) return true;
        }

        return false;
    }
}

/// <summary>
/// Phase 3: all edges paired, centers solved, no PLL parity.
/// Moves keep the wing orbits and even wing parity: U D F B, R2 L2, Uw2 Dw2 Rw2 Lw2 Fw2 Bw2.
/// </summary>
internal sealed class Phase3Search(Cube4Tables tables)
{
    private const int MaxDepth = 24;
    private readonly int[] _path = new int[MaxDepth + 1];
    // Per level: masks W, G, O, PLL parity.
    private readonly uint[,] _c = new uint[MaxDepth + 2, 4];
    // Per level: slot of every wing piece.
    private readonly int[,] _w = new int[MaxDepth + 2, 24];
    private long _nodes;
    private int _found;

    public IReadOnlyList<Cube4Move>? Solve(Cube4State state, CancellationToken token)
    {
        var masks = Cube4Tables.CenterColorMasks(state);
        state.TryReadWings(out var pieces, out _);
        state.TryReadCorners(out var corners, out _, out _);
        _c[0, 0] = masks[0];
        _c[0, 1] = masks[2];
        _c[0, 2] = masks[4];
        _c[0, 3] = (uint)(Cube4Tables.Parity(corners) ^ Cube4Tables.HighWingParity(pieces));
        for (var slot = 0; slot < 24; slot++) _w[0, pieces[slot]] = slot;
        for (var depth = H(0); depth <= MaxDepth; depth++)
            if (Search(0, depth, -1, token)) return _path.Take(_found).Select(i => Cube4Move.All[i]).ToArray();
        return null;
    }

    private int H(int level)
    {
        var u = Cube4Tables.Rank8[Cube4Tables.CompressUd(_c[level, 0])];
        var f = Cube4Tables.Rank8[Cube4Tables.CompressFb(_c[level, 1])];
        var l = Cube4Tables.Rank8[Cube4Tables.CompressLr(_c[level, 2])];
        int h = tables.Phase3Centers[((((u * 70) + f) * 70) + l) * 2 + (int)_c[level, 3]];
        for (var g = 0; g < Cube4Tables.EdgeGroups.Length; g++)
        {
            if (h >= 15) break;
            h = Math.Max(h, Cube4Tables.GetNibble(tables.Phase3Edges, EdgeIndex(level, g)));
        }

        return h;
    }

    private int EdgeIndex(int level, int group)
    {
        var pieces = Cube4Tables.EdgeGroups[group];
        int hi = 0, lo = 0;
        for (var i = 0; i < 4; i++)
        {
            hi = (hi * 12) + Cube4Tables.HighLocal[_w[level, pieces[i]]];
            lo = (lo * 12) + Cube4Tables.LowLocal[_w[level, Cube4Geometry.WingPartner[pieces[i]]]];
        }

        return (Cube4Tables.P4Rank[hi] * 11880) + Cube4Tables.P4Rank[lo];
    }

    private bool Search(int level, int remaining, int previousKind, CancellationToken token)
    {
        if ((++_nodes & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
        var h = H(level);
        if (h > remaining) return false;
        if (h == 0)
        {
            _found = level;
            return true;
        }

        foreach (var index in Cube4Tables.Phase3Moves)
        {
            var move = Cube4Move.All[index];
            if (!Cube4ReductionSolver.Allowed(previousKind, move)) continue;
            for (var i = 0; i < 3; i++) _c[level + 1, i] = Cube4Tables.ApplyCenterMask(_c[level, i], index);
            _c[level + 1, 3] = _c[level, 3] ^ Cube4Tables.PllParityFlip[index];
            var perm = Cube4Geometry.WingSlotPerm[index];
            for (var p = 0; p < 24; p++) _w[level + 1, p] = perm[_w[level, p]];
            _path[level] = index;
            if (Search(level + 1, remaining - 1, move.Kind, token)) return true;
        }

        return false;
    }
}

/// <summary>Pruning tables and coordinate helpers for the 4x4 phases, built once and cached on disk.</summary>
internal sealed class Cube4Tables
{
    private const int CacheVersion = 1;
    private const int P4Count = 11880;
    private static readonly object Gate = new();
    private static Cube4Tables? _instance;

    public static readonly int[] Phase2Moves = Cube4Move.All
        .Where(m => !m.Wide || m.Face is CubeFace.R or CubeFace.L || m.Turns == 2)
        .Select(m => m.Index).ToArray();
    public static readonly int[] Phase3Moves = Cube4Geometry.Phase3MoveIndices().ToArray();

    private static readonly uint[] CenterMaskTable = BuildMaskTable(Cube4Geometry.CenterSlotPerm);
    private static readonly uint[] WingMaskTable = BuildMaskTable(Cube4Geometry.WingSlotPerm);
    public static readonly uint[] WingParityFlip = Cube4Geometry.WingSlotPerm.Select(p => (uint)Parity(p)).ToArray();
    public static readonly uint[] PllParityFlip = BuildPllParityFlip();

    private static readonly int[] NonLrSlots = SlotsOfFaces(0, 2, 3, 5);
    private static readonly int[] LrSlots = SlotsOfFaces(1, 4);
    private static readonly int[] UdSlots = SlotsOfFaces(0, 3);
    private static readonly int[] FbSlots = SlotsOfFaces(2, 5);
    private static readonly uint[] NonLrCompress = BuildCompress(NonLrSlots);
    private static readonly uint[] LrCompress = BuildCompress(LrSlots);
    private static readonly uint[] UdCompress = BuildCompress(UdSlots);
    private static readonly uint[] FbCompress = BuildCompress(FbSlots);

    public static readonly short[] Rank16 = BuildRank(16, out Unrank16);
    public static readonly short[] Rank8of16 = BuildRank(16, 8, out Unrank8of16);
    public static readonly int[] Unrank8of16;
    public static readonly int[] Unrank16;
    public static readonly short[] Rank8 = BuildRank(8, out Unrank8);
    public static readonly int[] Unrank8;

    public static readonly int[] HighSlots = Enumerable.Range(0, 24).Where(s => Cube4Geometry.IsHighSlot[s]).ToArray();
    public static readonly int[] LowSlots = Enumerable.Range(0, 24).Where(s => !Cube4Geometry.IsHighSlot[s]).ToArray();
    public static readonly int[] HighLocal = LocalIndex(HighSlots);
    public static readonly int[] LowLocal = LocalIndex(LowSlots);
    public static readonly int[] P4Rank = BuildP4Rank(out P4Unrank);
    public static readonly int[] P4Unrank;
    /// <summary>Tracked high-type wing pieces, four edges per group (the three rings around U/D, R/L and F/B).</summary>
    public static readonly int[][] EdgeGroups = BuildEdgeGroups();

    public byte[] Phase1 { get; private set; } = [];
    /// <summary>Which 8 of the 16 U/F/D/B center slots hold U/D pieces, which 4 of those are W, which 4 of the rest are G.</summary>
    public uint[] Phase2Centers { get; private set; } = [];
    public byte[] Phase2LU { get; private set; } = [];
    public byte[] Phase2Separation { get; private set; } = [];
    public byte[] Phase3Centers { get; private set; } = [];
    /// <summary>Pairing distance of four labeled edges; the same table serves every group.</summary>
    public uint[] Phase3Edges { get; private set; } = [];

    public static Cube4Tables Get(Action<string>? log, CancellationToken token)
    {
        lock (Gate)
        {
            if (_instance is not null) return _instance;
            var tables = new Cube4Tables();
            tables.LoadOrBuild(log, token);
            return _instance = tables;
        }
    }

    // ---------------------------------------------------------------- coordinates

    public static uint ApplyCenterMask(uint mask, int move) => ApplyMask(mask, move, CenterMaskTable);
    public static uint ApplyWingMask(uint mask, int move) => ApplyMask(mask, move, WingMaskTable);

    private static uint ApplyMask(uint mask, int move, uint[] table)
    {
        var b = move * 768;
        return table[b + (int)(mask & 0xFF)] | table[b + 256 + (int)((mask >> 8) & 0xFF)] | table[b + 512 + (int)((mask >> 16) & 0xFF)];
    }

    public static uint CompressNonLr(uint mask) => Compress(mask, NonLrCompress);

    public const int Phase2CenterEntries = 12_870 * 70 * 70;

    /// <summary>Index into <see cref="Phase2Centers"/> from the 16-slot masks of W, Y and G.</summary>
    public static int Phase2CenterIndex(uint w16, uint y16, uint g16)
    {
        var ud = w16 | y16;
        var fb = 0xFFFFu & ~ud;
        return ((Rank8of16[ud] * 70) + Rank8[Pext(w16, ud)]) * 70 + Rank8[Pext(g16, fb)];
    }

    private static uint Pext(uint value, uint mask)
    {
        if (System.Runtime.Intrinsics.X86.Bmi2.IsSupported) return System.Runtime.Intrinsics.X86.Bmi2.ParallelBitExtract(value, mask);
        uint result = 0;
        var bit = 0;
        for (var m = mask; m != 0; m &= m - 1)
        {
            if ((value & (m & (~m + 1))) != 0) result |= 1u << bit;
            bit++;
        }

        return result;
    }

    private static uint Pdep(uint value, uint mask)
    {
        if (System.Runtime.Intrinsics.X86.Bmi2.IsSupported) return System.Runtime.Intrinsics.X86.Bmi2.ParallelBitDeposit(value, mask);
        uint result = 0;
        var bit = 0;
        for (var m = mask; m != 0; m &= m - 1)
        {
            if ((value & (1u << bit)) != 0) result |= m & (~m + 1);
            bit++;
        }

        return result;
    }
    public static uint CompressLr(uint mask) => Compress(mask, LrCompress);
    public static uint CompressUd(uint mask) => Compress(mask, UdCompress);
    public static uint CompressFb(uint mask) => Compress(mask, FbCompress);

    private static uint Compress(uint mask, uint[] table) =>
        table[(int)(mask & 0xFF)] | table[256 + (int)((mask >> 8) & 0xFF)] | table[512 + (int)((mask >> 16) & 0xFF)];

    private static uint Expand(uint compressed, int[] slots)
    {
        uint mask = 0;
        for (var i = 0; i < slots.Length; i++)
            if ((compressed & (1u << i)) != 0) mask |= 1u << slots[i];
        return mask;
    }

    /// <summary>Center masks per color W R G Y O B (bit = center slot).</summary>
    public static uint[] CenterColorMasks(Cube4State state)
    {
        var masks = new uint[6];
        for (var slot = 0; slot < 24; slot++)
            masks[Cube4State.ColorNames.IndexOf(state.Stickers[Cube4Geometry.CenterFacelets[slot]])] |= 1u << slot;
        return masks;
    }

    private static uint HomeMask(int face) => 0xFu << (face * 4);

    public static uint HighTypeMask(int[] pieces)
    {
        uint mask = 0;
        for (var slot = 0; slot < 24; slot++)
            if (Cube4Geometry.IsHighSlot[pieces[slot]]) mask |= 1u << slot;
        return mask;
    }

    private static uint HighOrbitMask => HighSlots.Aggregate(0u, (mask, slot) => mask | (1u << slot));

    public static int Parity(int[] permutation)
    {
        var seen = new bool[permutation.Length];
        var parity = 0;
        for (var i = 0; i < permutation.Length; i++)
        {
            if (seen[i]) continue;
            var length = 0;
            for (var j = i; !seen[j]; j = permutation[j])
            {
                seen[j] = true;
                length++;
            }

            parity ^= (length - 1) & 1;
        }

        return parity;
    }

    /// <summary>Parity of the high-type wings over the high slots; pieces must already be separated.</summary>
    public static int HighWingParity(int[] pieces) =>
        Parity(HighSlots.Select(slot => HighLocal[pieces[slot]]).ToArray());

    public static int GetNibble(uint[] table, int index) => (int)((table[index >> 3] >> ((index & 7) * 4)) & 0xF);

    private static bool TrySetNibble(uint[] table, int index, int value)
    {
        ref var cell = ref table[index >> 3];
        var shift = (index & 7) * 4;
        while (true)
        {
            var old = Volatile.Read(ref cell);
            if (((old >> shift) & 0xF) != 0xF) return false;
            var updated = (old & ~(0xFu << shift)) | ((uint)value << shift);
            if (Interlocked.CompareExchange(ref cell, updated, old) == old) return true;
        }
    }

    // ---------------------------------------------------------------- static builders

    private static uint[] BuildMaskTable(int[][] slotPerm)
    {
        var table = new uint[Cube4Move.Count * 768];
        for (var move = 0; move < Cube4Move.Count; move++)
        for (var part = 0; part < 3; part++)
        for (var value = 0; value < 256; value++)
        {
            uint result = 0;
            for (var bit = 0; bit < 8; bit++)
                if ((value & (1 << bit)) != 0) result |= 1u << slotPerm[move][(part * 8) + bit];
            table[(move * 768) + (part * 256) + value] = result;
        }

        return table;
    }

    private static uint[] BuildPllParityFlip()
    {
        var result = new uint[Cube4Move.Count];
        foreach (var move in Phase3MovesStatic())
        {
            var perm = Cube4Geometry.WingSlotPerm[move];
            var highSlots = Enumerable.Range(0, 24).Where(s => Cube4Geometry.IsHighSlot[s]).ToArray();
            var local = LocalIndex(highSlots);
            var restricted = highSlots.Select(slot => local[perm[slot]]).ToArray();
            result[move] = (uint)(Parity(Cube4Geometry.CornerSlotPerm[move]) ^ Parity(restricted));
        }

        return result;
    }

    private static IEnumerable<int> Phase3MovesStatic() => Cube4Geometry.Phase3MoveIndices();

    private static int[] SlotsOfFaces(params int[] faces) =>
        faces.OrderBy(f => f).SelectMany(face => Enumerable.Range(face * 4, 4)).ToArray();

    private static uint[] BuildCompress(int[] slots)
    {
        var table = new uint[768];
        for (var part = 0; part < 3; part++)
        for (var value = 0; value < 256; value++)
        {
            uint result = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((value & (1 << bit)) == 0) continue;
                var local = Array.IndexOf(slots, (part * 8) + bit);
                if (local >= 0) result |= 1u << local;
            }

            table[(part * 256) + value] = result;
        }

        return table;
    }

    private static short[] BuildRank(int bits, out int[] unrank) => BuildRank(bits, 4, out unrank);

    private static short[] BuildRank(int bits, int ones, out int[] unrank)
    {
        var rank = Enumerable.Repeat((short)-1, 1 << bits).ToArray();
        var list = new List<int>();
        for (var mask = 0; mask < (1 << bits); mask++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)mask) != ones) continue;
            rank[mask] = (short)list.Count;
            list.Add(mask);
        }

        unrank = list.ToArray();
        return rank;
    }

    private static int[] LocalIndex(int[] slots)
    {
        var local = Enumerable.Repeat(-1, 24).ToArray();
        for (var i = 0; i < slots.Length; i++) local[slots[i]] = i;
        return local;
    }

    private static int[] BuildP4Rank(out int[] unrank)
    {
        var rank = Enumerable.Repeat(-1, 12 * 12 * 12 * 12).ToArray();
        var list = new List<int>();
        for (var a = 0; a < 12; a++)
        for (var b = 0; b < 12; b++)
        for (var c = 0; c < 12; c++)
        for (var d = 0; d < 12; d++)
        {
            if (a == b || a == c || a == d || b == c || b == d || c == d) continue;
            var key = (((a * 12) + b) * 12 + c) * 12 + d;
            rank[key] = list.Count;
            list.Add(key);
        }

        unrank = list.ToArray();
        return rank;
    }

    private static int[][] BuildEdgeGroups()
    {
        int FaceMask(int slot) => Cube4Geometry.WingFacelets[slot].Aggregate(0, (m, f) => m | (1 << (f / 16)));
        int[] Ring(int axisFaces) => HighSlotsStatic().Where(s => (FaceMask(s) & axisFaces) == 0).ToArray();
        // Faces: U0 R1 F2 D3 L4 B5. A ring touches no face of its axis.
        return [Ring((1 << 0) | (1 << 3)), Ring((1 << 1) | (1 << 4)), Ring((1 << 2) | (1 << 5))];
    }

    private static int[] HighSlotsStatic() => Enumerable.Range(0, 24).Where(s => Cube4Geometry.IsHighSlot[s]).ToArray();

    // ---------------------------------------------------------------- table generation

    private void LoadOrBuild(Action<string>? log, CancellationToken token)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RubiksTrans", $"cube4-v{CacheVersion}");
        Directory.CreateDirectory(directory);
        var total = Stopwatch.StartNew();
        foreach (var obsolete in new[] { "phase2-ud.bin", "phase2-fb.bin", "phase2-separation.bin" })
        {
            try { File.Delete(Path.Combine(directory, obsolete)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }


        Phase1 = LoadOrBuildBytes(directory, "phase1", 1 << 24, log, token, () =>
            Bfs(1 << 24, [(int)(HomeMask(1) | HomeMask(4))], Enumerable.Range(0, Cube4Move.Count).ToArray(),
                (index, move) => (int)ApplyCenterMask((uint)index, move), token));

        var homeW = Rank16[CompressNonLr(HomeMask(0))];
        var homeO = Rank8[CompressLr(HomeMask(4))];

        var homeW16 = CompressNonLr(HomeMask(0));
        var homeY16 = CompressNonLr(HomeMask(3));
        var homeG16 = CompressNonLr(HomeMask(2));
        Phase2Centers = LoadOrBuildNibbles(directory, "phase2-centers", Phase2CenterEntries, log, token, () =>
            NibbleBfs("phase2-centers", Phase2CenterEntries, [Phase2CenterIndex(homeW16, homeY16, homeG16)], Phase2Moves.Length,
                (index, children) =>
                {
                    var gSplit = index % 70;
                    var wSplit = (index / 70) % 70;
                    var ud = (uint)Unrank8of16[index / 4900];
                    var fb = 0xFFFFu & ~ud;
                    var w16 = Pdep((uint)Unrank8[wSplit], ud);
                    var g16 = Pdep((uint)Unrank8[gSplit], fb);
                    var w = Expand(w16, NonLrSlots);
                    var y = Expand(ud & ~w16, NonLrSlots);
                    var g = Expand(g16, NonLrSlots);
                    for (var i = 0; i < Phase2Moves.Length; i++)
                    {
                        var move = Phase2Moves[i];
                        children[i] = Phase2CenterIndex(CompressNonLr(ApplyCenterMask(w, move)),
                            CompressNonLr(ApplyCenterMask(y, move)), CompressNonLr(ApplyCenterMask(g, move)));
                    }
                }, log, token));
        Phase2LU = LoadOrBuildBytes(directory, "phase2-lu", 70 * 1820 * 2, log, token, () =>
            Bfs(70 * 1820 * 2, [(homeO * 1820 + homeW) * 2], Phase2Moves, (index, move) =>
            {
                var parity = index & 1;
                var pair = index >> 1;
                var o = ApplyCenterMask(Expand((uint)Unrank8[pair / 1820], LrSlots), move);
                var w = ApplyCenterMask(Expand((uint)Unrank16[pair % 1820], NonLrSlots), move);
                return ((Rank8[CompressLr(o)] * 1820 + Rank16[CompressNonLr(w)]) * 2) + (parity ^ (int)WingParityFlip[move]);
            }, token));
        Phase2Separation = LoadOrBuildBytes(directory, "phase2-separation-parity", 1 << 25, log, token, () =>
            Bfs(1 << 25, [(int)HighOrbitMask * 2], Phase2Moves,
                (index, move) => ((int)ApplyWingMask((uint)(index >> 1), move) * 2) + ((index & 1) ^ (int)WingParityFlip[move]), token));

        var homeU8 = Rank8[CompressUd(HomeMask(0))];
        var homeF8 = Rank8[CompressFb(HomeMask(2))];
        var homeL8 = Rank8[CompressLr(HomeMask(4))];
        Phase3Centers = LoadOrBuildBytes(directory, "phase3-centers", 70 * 70 * 70 * 2, log, token, () =>
            Bfs(70 * 70 * 70 * 2, [(((homeU8 * 70) + homeF8) * 70 + homeL8) * 2], Phase3Moves, (index, move) =>
            {
                var parity = index & 1;
                var rest = index >> 1;
                var u = ApplyCenterMask(Expand((uint)Unrank8[rest / 4900], UdSlots), move);
                var f = ApplyCenterMask(Expand((uint)Unrank8[(rest / 70) % 70], FbSlots), move);
                var l = ApplyCenterMask(Expand((uint)Unrank8[rest % 70], LrSlots), move);
                return ((((Rank8[CompressUd(u)] * 70) + Rank8[CompressFb(f)]) * 70 + Rank8[CompressLr(l)]) * 2) +
                       (parity ^ (int)PllParityFlip[move]);
            }, token));

        Phase3Edges = LoadOrBuildNibbles(directory, "phase3-edges", P4Count * P4Count, log, token,
            () => BuildEdgeTable(log, token));

        log?.Invoke($"4x4 pruning tables ready after {total.Elapsed.TotalSeconds:F1} s.");
    }

    private static byte[] LoadOrBuildBytes(string directory, string name, int size, Action<string>? log, CancellationToken token, Func<byte[]> build)
    {
        var path = Path.Combine(directory, name + ".bin");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == size) return File.ReadAllBytes(path);
        }
        catch (IOException)
        {
        }

        var timer = Stopwatch.StartNew();
        log?.Invoke($"4x4: building {name} table...");
        var table = build();
        token.ThrowIfCancellationRequested();
        Save(path, table);
        log?.Invoke($"4x4: {name} built in {timer.Elapsed.TotalSeconds:F1} s (max depth {table.Where(v => v != 255).Max()}).");
        return table;
    }

    private static uint[] LoadOrBuildNibbles(string directory, string name, int entries, Action<string>? log, CancellationToken token, Func<uint[]> build)
    {
        var path = Path.Combine(directory, name + ".bin");
        var words = (entries + 7) / 8;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == (long)words * 4)
            {
                var bytes = File.ReadAllBytes(path);
                var table = new uint[words];
                Buffer.BlockCopy(bytes, 0, table, 0, bytes.Length);
                return table;
            }
        }
        catch (IOException)
        {
        }

        var timer = Stopwatch.StartNew();
        log?.Invoke($"4x4: building {name} table...");
        var built = build();
        token.ThrowIfCancellationRequested();
        Save(path, MemoryMarshal.AsBytes(built.AsSpan()).ToArray());
        log?.Invoke($"4x4: {name} built in {timer.Elapsed.TotalSeconds:F1} s.");
        return built;
    }

    private static void Save(string path, byte[] data)
    {
        try
        {
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static byte[] Bfs(int size, int[] goals, int[] moves, Func<int, int, int> next, CancellationToken token)
    {
        var distance = new byte[size];
        Array.Fill(distance, (byte)255);
        var frontier = new List<int>();
        foreach (var goal in goals)
        {
            distance[goal] = 0;
            frontier.Add(goal);
        }

        for (var depth = 0; frontier.Count > 0; depth++)
        {
            token.ThrowIfCancellationRequested();
            var following = new List<int>();
            foreach (var index in frontier)
            foreach (var move in moves)
            {
                var child = next(index, move);
                if (distance[child] != 255) continue;
                distance[child] = (byte)(depth + 1);
                following.Add(child);
            }

            frontier = following;
        }

        return distance;
    }

    private static uint[] BuildEdgeTable(Action<string>? log, CancellationToken token)
    {
        const int entries = P4Count * P4Count;
        const int cap = 14;
        var table = new uint[(entries + 7) / 8];
        Array.Fill(table, uint.MaxValue);

        // Goal: each tracked low wing sits in the partner slot of its high wing.
        for (var h = 0; h < P4Count; h++)
        {
            var key = P4Unrank[h];
            var lo = 0;
            for (var i = 3; i >= 0; i--)
            {
                var high = HighSlots[key % 12];
                key /= 12;
                lo += LowLocal[Cube4Geometry.WingPartner[high]] * Pow12(3 - i);
            }

            TrySetNibble(table, (h * P4Count) + P4Rank[lo], 0);
        }

        var moves = Phase3Moves;
        for (var depth = 0; depth < cap; depth++)
        {
            token.ThrowIfCancellationRequested();
            long added = 0;
            var current = depth;
            Parallel.For(0, 1024, new ParallelOptions { CancellationToken = token }, () => 0L, (chunk, _, local) =>
            {
                var from = (int)((long)entries * chunk / 1024);
                var to = (int)((long)entries * (chunk + 1) / 1024);
                Span<int> high = stackalloc int[4];
                Span<int> low = stackalloc int[4];
                for (var index = from; index < to; index++)
                {
                    if (GetNibble(table, index) != current) continue;
                    var hk = P4Unrank[index / P4Count];
                    var lk = P4Unrank[index % P4Count];
                    for (var i = 3; i >= 0; i--)
                    {
                        high[i] = HighSlots[hk % 12];
                        low[i] = LowSlots[lk % 12];
                        hk /= 12;
                        lk /= 12;
                    }

                    foreach (var move in moves)
                    {
                        var perm = Cube4Geometry.WingSlotPerm[move];
                        int hn = 0, ln = 0;
                        for (var i = 0; i < 4; i++)
                        {
                            hn = (hn * 12) + HighLocal[perm[high[i]]];
                            ln = (ln * 12) + LowLocal[perm[low[i]]];
                        }

                        if (TrySetNibble(table, (P4Rank[hn] * P4Count) + P4Rank[ln], current + 1)) local++;
                    }
                }

                return local;
            }, local => Interlocked.Add(ref added, local));

            log?.Invoke($"4x4: edge table depth {depth + 1}: {added:N0} states.");
            if (added == 0) return table;
        }

        // States deeper than the cap keep an admissible lower bound.
        for (var index = 0; index < entries; index++)
            if (GetNibble(table, index) == 15) TrySetNibbleForce(table, index, cap);
        return table;
    }

    private delegate void ChildrenOf(int index, Span<int> children);

    /// <summary>Breadth-first search over a dense index space with 4-bit distances, in parallel.</summary>
    private static uint[] NibbleBfs(string name, int entries, int[] goals, int moveCount, ChildrenOf childrenOf,
        Action<string>? log, CancellationToken token)
    {
        const int cap = 14;
        var table = new uint[(entries + 7) / 8];
        Array.Fill(table, uint.MaxValue);
        foreach (var goal in goals) TrySetNibble(table, goal, 0);
        for (var depth = 0; depth < cap; depth++)
        {
            token.ThrowIfCancellationRequested();
            long added = 0;
            var current = depth;
            Parallel.For(0, 1024, new ParallelOptions { CancellationToken = token }, () => 0L, (chunk, _, local) =>
            {
                var from = (int)((long)entries * chunk / 1024);
                var to = (int)((long)entries * (chunk + 1) / 1024);
                Span<int> children = stackalloc int[moveCount];
                for (var index = from; index < to; index++)
                {
                    if (GetNibble(table, index) != current) continue;
                    childrenOf(index, children);
                    foreach (var child in children)
                        if (TrySetNibble(table, child, current + 1)) local++;
                }

                return local;
            }, local => Interlocked.Add(ref added, local));

            log?.Invoke($"4x4: {name} depth {depth + 1}: {added:N0} states.");
            if (added == 0) return table;
        }

        for (var index = 0; index < entries; index++)
            if (GetNibble(table, index) == 15) TrySetNibbleForce(table, index, cap);
        return table;
    }

    private static void TrySetNibbleForce(uint[] table, int index, int value)
    {
        var shift = (index & 7) * 4;
        table[index >> 3] = (table[index >> 3] & ~(0xFu << shift)) | ((uint)value << shift);
    }

    private static int Pow12(int exponent)
    {
        var result = 1;
        for (var i = 0; i < exponent; i++) result *= 12;
        return result;
    }
}
