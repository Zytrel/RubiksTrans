using System.Collections.Concurrent;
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
/// phase 1 puts the L/R centers on L/R; phase 2 puts the U/D centers on U/D, separates the wings
/// into their two orbits, removes OLL parity and leaves the orange centers in one of the 12 L/R
/// arrangements the phase 3 group can solve; phase 3 (inside &lt;U, D, F, B, R2, L2, wide halves&gt;)
/// pairs the three edge groups one after another and solves the centers with no PLL parity;
/// phase 4 solves the resulting pseudo-3x3 with the existing two-phase solver.
/// Phases 1 and 2 are searched together by combined length, with the phase 1 candidates in parallel;
/// each phase is IDA* with cached pruning tables, phase 3 with a node limit per edge group ordering.
/// </summary>
public sealed class Cube4ReductionSolver
{
    private const int Phase1Candidates = 64;

    /// <summary>Whether the pruning tables are already in memory (otherwise the next solve loads or builds them).</summary>
    public static bool TablesReady => Cube4Tables.IsLoaded;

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
        // Phases 1 and 2 are searched together by their combined length: for every total length each phase 1
        // candidate gets exactly one phase 2 iteration (in parallel), so no single candidate can eat the time.
        // Every phase 1+2 solution found goes straight on to phases 3 and 4.
        var phase1 = new Phase1Search(tables).Solutions(state, Phase1Candidates, token).ToArray();
        var after1 = phase1.Select(p => state.Apply(p)).ToArray();
        var estimates = after1.Select(s => Phase2Search.Estimate(tables, s)).ToArray();
        var order = Enumerable.Range(0, phase1.Length).OrderBy(i => phase1[i].Count + estimates[i]).ThenBy(i => i).ToArray();
        var shortest = order.Min(i => phase1[i].Count + estimates[i]);

        var gate = new object();
        (IReadOnlyList<Cube4Move> Moves, IReadOnlyList<int> Phases)? best = null;
        using var improve = CancellationTokenSource.CreateLinkedTokenSource(token);
        var options = new ParallelOptions { CancellationToken = improve.Token, MaxDegreeOfParallelism = Environment.ProcessorCount };
        // The improvement deadline is enforced by a dedicated thread: CancelAfter's timer runs on the thread pool,
        // which the searches keep busy, so it can fire seconds late.
        var deadline = long.MaxValue;
        using var finished = new ManualResetEventSlim();
        var watcher = new Thread(() =>
        {
            while (!finished.Wait(10))
                if (stopwatch.ElapsedTicks >= Interlocked.Read(ref deadline)) { improve.Cancel(); return; }
        }) { IsBackground = true, Name = "4x4 improve deadline" };
        watcher.Start();
        try
        {
            return Search();
        }
        finally
        {
            finished.Set();
            watcher.Join();
        }

        (IReadOnlyList<Cube4Move> Moves, IReadOnlyList<int> Phases)? Search()
        {

        foreach (var scale in new[] { 1L, 16L })
        for (var total = shortest; total <= shortest + MaxExtraLength; total++)
        {
            var length = total;
            try
            {
                Parallel.ForEach(Partitioner.Create(order, EnumerablePartitionerOptions.NoBuffering), options, (i, loop) =>
                {
                    var depth = length - phase1[i].Count;
                    if (depth < estimates[i]) return;
                    var phase2 = new Phase2Search(tables, Phase2Weight, long.MaxValue).SolveAtDepth(after1[i], depth, improve.Token);
                    if (phase2 is null) return;
                    var stages = SolveAfterPhase2(tables, after1[i].Apply(phase2), NodeLimit * scale, improve.Token);
                    if (stages is null) return;
                    stages.InsertRange(0, [phase1[i], phase2]);

                    var moves = Simplify(stages.SelectMany(s => s));
                    lock (gate)
                    {
                        // Searches already running may still finish and win; after the budget everything stops.
                        if (best is null)
                        {
                            var allowed = improveBudget > Grace ? improveBudget : Grace;
                            Interlocked.Exchange(ref deadline, stopwatch.ElapsedTicks + (long)(allowed.TotalSeconds * Stopwatch.Frequency));
                        }

                        if (best is null || moves.Count < best.Value.Moves.Count)
                        {
                            best = (moves, stages.Select(s => s.Count).ToArray());
                            log?.Invoke($"4x4: {moves.Count} moves after {stopwatch.Elapsed.TotalMilliseconds:F0} ms " +
                                        $"(phases {string.Join("/", stages.Select(s => s.Count))}, phase 1+2 length {length}).");
                            improved?.Invoke(moves);
                        }
                    }

                    if (improveBudget <= TimeSpan.Zero) loop.Stop();
                });
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
            }

            if (best is not null && (improveBudget <= TimeSpan.Zero || improve.IsCancellationRequested)) return best;
        }

        return best;
        }
    }

    // Measured on random scrambles: inflating the heuristics (weighted IDA*, summed components) did not help,
    // so all searches stay admissible (weight 1).
    private const double Phase2Weight = 1.0;
    private const double Phase3Weight = 1.0;
    /// <summary>Nodes per phase 3 IDA* stage before an ordering of the edge groups is given up (about 0.1 s).</summary>
    private const long NodeLimit = 1_000_000;
    /// <summary>How far the combined phase 1+2 length may exceed the shortest estimate.</summary>
    private const int MaxExtraLength = 8;
    /// <summary>With no improvement budget, searches already running get this long to finish after the first solution.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(100);
    /// <summary>How far the centers may be from solved after phase 3 stages 1 and 2.</summary>
    private const int Slack1 = 5;
    private const int Slack2 = 2;

    /// <summary>Phases 3 and 4 after phase 2; null when every edge group ordering gives up.</summary>
    private static List<IReadOnlyList<Cube4Move>>? SolveAfterPhase2(
        Cube4Tables tables, Cube4State afterPhase2, long nodeLimit, CancellationToken token)
    {
        // Pair the edge groups one after another; the centers may drift by a bounded distance until the
        // last stage, which also solves them. The last stage is the hard one, so each group gets a turn
        // at being last (hardest first) before this phase 1+2 solution is given up.
        var distances = Phase3Search.GroupDistances(tables, afterPhase2);
        foreach (var lastGroup in Enumerable.Range(0, distances.Length).OrderByDescending(g => distances[g]))
        {
            var order = Enumerable.Range(0, distances.Length).Where(g => g != lastGroup).OrderBy(g => distances[g]).Append(lastGroup).ToArray();
            var current = afterPhase2;
            var stages = new List<IReadOnlyList<Cube4Move>>();
            for (var stage = 1; stage <= order.Length; stage++)
            {
                var last = stage == order.Length;
                var slack = last ? 0 : stage == 1 ? Slack1 : Slack2;
                var moves = new Phase3Search(tables, order[..stage], slack, last ? Phase3Weight : 1, last ? nodeLimit / 2 : nodeLimit)
                    .Solve(current, token);
                if (moves is null) break;
                stages.Add(moves);
                current = current.Apply(moves);
            }

            if (stages.Count < order.Length) continue;
            var p4 = SolvePseudo3x3(current, token);
            if (p4 is null) return null;
            stages.Add(p4);
            return stages;
        }

        return null;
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
/// Phase 2: the U/D centers onto the U/D axis (so F/B centers onto F/B), every wing in its own orbit,
/// even wing permutation (no OLL parity). Moves keep L/R centers on L/R: U D F B R L, Rw Lw, Uw2 Dw2 Fw2 Bw2.
/// </summary>
internal sealed class Phase2Search(Cube4Tables tables, double weight, long nodeLimit)
{
    private const int MaxDepth = 24;
    private static readonly int MoveCount = Cube4Tables.Phase2Moves.Length;
    /// <summary>Coordinate move tables: [coordinate * MoveCount + move] over <see cref="Cube4Tables.Phase2Moves"/>.</summary>
    private static readonly int[] UdMove = BuildMoveTable(12_870, Cube4Tables.Phase2UdCoordinateMove);
    private static readonly int[] LrMove = BuildMoveTable(70, Cube4Tables.Phase2LrCoordinateMove);
    private static readonly int[] MoveKind = Cube4Tables.Phase2Moves.Select(i => Cube4Move.All[i].Kind).ToArray();
    private static readonly int KindCount = MoveKind.Max() + 1;
    /// <summary>[(previous kind + 1) * MoveCount + move]: whether the move may follow.</summary>
    private static readonly bool[] Follows = BuildFollows();

    private readonly int[] _path = new int[MaxDepth + 1];
    private readonly int[] _ud = new int[MaxDepth + 2];
    private readonly int[] _lr = new int[MaxDepth + 2];
    private readonly uint[] _wings = new uint[MaxDepth + 2];
    private readonly int[] _parity = new int[MaxDepth + 2];
    private long _nodes;
    private int _found;

    public long Nodes => _nodes;

    private static int[] BuildMoveTable(int size, Func<int, int, int> move)
    {
        var table = new int[size * MoveCount];
        for (var c = 0; c < size; c++)
        for (var m = 0; m < MoveCount; m++)
            table[(c * MoveCount) + m] = move(c, Cube4Tables.Phase2Moves[m]);
        return table;
    }

    private static bool[] BuildFollows()
    {
        var table = new bool[(KindCount + 1) * MoveCount];
        for (var previous = -1; previous < KindCount; previous++)
        for (var m = 0; m < MoveCount; m++)
            table[((previous + 1) * MoveCount) + m] = Cube4ReductionSolver.Allowed(previous, Cube4Move.All[Cube4Tables.Phase2Moves[m]]);
        return table;
    }

    /// <summary>Lower bound on the phase 2 length of a state.</summary>
    public static int Estimate(Cube4Tables tables, Cube4State state)
    {
        var search = new Phase2Search(tables, 1, 0);
        search.Load(state);
        return search.H(0);
    }

    /// <summary>One IDA* iteration: a solution of at most <paramref name="depth"/> moves, or null.</summary>
    public IReadOnlyList<Cube4Move>? SolveAtDepth(Cube4State state, int depth, CancellationToken token)
    {
        Load(state);
        if (depth > MaxDepth || H(0) * weight > depth || !Search(0, depth, -1, token)) return null;
        return _path.Take(_found).Select(i => Cube4Move.All[Cube4Tables.Phase2Moves[i]]).ToArray();
    }

    private void Load(Cube4State state)
    {
        var masks = Cube4Tables.CenterColorMasks(state);
        state.TryReadWings(out var pieces, out _);
        _ud[0] = Cube4Tables.Rank8of16[Cube4Tables.CompressNonLr(masks[0] | masks[3])];
        _lr[0] = Cube4Tables.Rank8[Cube4Tables.CompressLr(masks[4])];
        _wings[0] = Cube4Tables.HighTypeMask(pieces);
        _parity[0] = Cube4Tables.Parity(pieces);
        _start = state;
    }

    private Cube4State _start = Cube4State.Solved;

    /// <summary>
    /// Inside the phase 3 group the center arrangement and the PLL parity are linked, so only
    /// phase 2 end states whose centers phase 3 can still solve are accepted.
    /// </summary>
    private bool Phase3CanFinish(int level)
    {
        var state = _start.Apply(_path.Take(level).Select(i => Cube4Move.All[Cube4Tables.Phase2Moves[i]]));
        return Phase3Search.CentersDistance(tables, state) < 255;
    }

    private int H(int level) => Math.Max(
        tables.Phase2UdAxis[(((_ud[level] * 70) + _lr[level]) * 2) + _parity[level]],
        tables.Phase2SeparationCompact[(Cube4Tables.SeparationRank(_wings[level]) * 2) + _parity[level]]);

    /// <summary>Depth-first search below a node already known to satisfy h &lt;= remaining.</summary>
    private bool Search(int level, int remaining, int previousKind, CancellationToken token)
    {
        if ((++_nodes & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
        if (_nodes > nodeLimit) return false;
        if (H(level) == 0 && Phase3CanFinish(level))
        {
            _found = level;
            return true;
        }

        if (remaining == 0) return false;
        var udAxis = tables.Phase2UdAxis;
        var separation = tables.Phase2SeparationCompact;
        var next = level + 1;
        var allowedBase = (previousKind + 1) * MoveCount;
        var udBase = _ud[level] * MoveCount;
        var lrBase = _lr[level] * MoveCount;
        for (var m = 0; m < MoveCount; m++)
        {
            if (!Follows[allowedBase + m]) continue;
            var index = Cube4Tables.Phase2Moves[m];
            var parity = _parity[level] ^ (int)Cube4Tables.WingParityFlip[index];
            var ud = UdMove[udBase + m];
            var lr = LrMove[lrBase + m];
            // The small center table first, then the wing separation table.
            if (udAxis[(((ud * 70) + lr) * 2) + parity] * weight > remaining - 1) continue;
            var wings = Cube4Tables.ApplyWingMask(_wings[level], index);
            if (separation[(Cube4Tables.SeparationRank(wings) * 2) + parity] * weight > remaining - 1) continue;
            _ud[next] = ud;
            _lr[next] = lr;
            _wings[next] = wings;
            _parity[next] = parity;
            _path[level] = m;
            if (Search(next, remaining - 1, MoveKind[m], token)) return true;
        }

        return false;
    }
}

/// <summary>
/// Phase 3 stages inside &lt;U, D, F, B, R2, L2, Uw2, Dw2, Rw2, Lw2, Fw2, Bw2&gt;, which keeps the wing orbits,
/// the wing parity and the center axes. A stage pairs the given edge groups and, optionally, also solves
/// the centers with even PLL parity.
/// </summary>
internal sealed class Phase3Search(Cube4Tables tables, int[] groups, int centersSlack, double weight, long nodeLimit)
{
    private const int MaxDepth = 30;
    private static readonly int MoveCount = Cube4Tables.Phase3Moves.Length;
    /// <summary>Center coordinate move tables (rank of a color's 4 slots among its axis' 8): [rank * MoveCount + move].</summary>
    private static readonly int[] UdMove = BuildMoveTable(Cube4Tables.Phase3UdCoordinateMove);
    private static readonly int[] FbMove = BuildMoveTable(Cube4Tables.Phase3FbCoordinateMove);
    private static readonly int[] LrMove = BuildMoveTable(Cube4Tables.Phase3LrCoordinateMove);
    private static readonly int[] MoveKind = Cube4Tables.Phase3Moves.Select(i => Cube4Move.All[i].Kind).ToArray();
    private static readonly int KindCount = MoveKind.Max() + 1;
    private static readonly bool[] Follows = BuildFollows();

    private readonly int[] _path = new int[MaxDepth + 1];
    // Per level: center ranks W (on U/D), G (on F/B), O (on L/R) and the PLL parity, packed as an index
    // into Phase3Centers.
    private readonly int[] _centers = new int[MaxDepth + 2];
    // Per level: slot of every wing piece.
    private readonly int[,] _w = new int[MaxDepth + 2, 24];
    private long _nodes;
    private int _found;

    public long Nodes => _nodes;

    private static int[] BuildMoveTable(Func<int, int, int> move)
    {
        var table = new int[70 * MoveCount];
        for (var c = 0; c < 70; c++)
        for (var m = 0; m < MoveCount; m++)
            table[(c * MoveCount) + m] = move(c, Cube4Tables.Phase3Moves[m]);
        return table;
    }

    private static bool[] BuildFollows()
    {
        var table = new bool[(KindCount + 1) * MoveCount];
        for (var previous = -1; previous < KindCount; previous++)
        for (var m = 0; m < MoveCount; m++)
            table[((previous + 1) * MoveCount) + m] = Cube4ReductionSolver.Allowed(previous, Cube4Move.All[Cube4Tables.Phase3Moves[m]]);
        return table;
    }

    /// <summary>Pairing distance of each edge group on its own.</summary>
    public static int[] GroupDistances(Cube4Tables tables, Cube4State state)
    {
        var search = new Phase3Search(tables, [], -1, 1, 0);
        search.Load(state);
        return Enumerable.Range(0, Cube4Tables.EdgeGroups.Length)
            .Select(g => Cube4Tables.GetNibble(tables.Phase3Edges, search.EdgeIndex(0, g))).ToArray();
    }

    /// <summary>Distance to solved centers with even PLL parity inside the phase 3 group (255 = impossible).</summary>
    public static int CentersDistance(Cube4Tables tables, Cube4State state)
    {
        var search = new Phase3Search(tables, [], 0, 1, 0);
        search.Load(state);
        return tables.Phase3Centers[search._centers[0]];
    }

    private static int CenterIndex(int u, int f, int l, int parity) => ((((u * 70) + f) * 70) + l) * 2 + parity;

    private void Load(Cube4State state)
    {
        var masks = Cube4Tables.CenterColorMasks(state);
        state.TryReadWings(out var pieces, out _);
        state.TryReadCorners(out var corners, out _, out _);
        _centers[0] = CenterIndex(
            Cube4Tables.Rank8[Cube4Tables.CompressUd(masks[0])],
            Cube4Tables.Rank8[Cube4Tables.CompressFb(masks[2])],
            Cube4Tables.Rank8[Cube4Tables.CompressLr(masks[4])],
            Cube4Tables.Parity(corners) ^ Cube4Tables.HighWingParity(pieces));
        for (var slot = 0; slot < 24; slot++) _w[0, pieces[slot]] = slot;
    }

    public IReadOnlyList<Cube4Move>? Solve(Cube4State state, CancellationToken token)
    {
        Load(state);
        for (var depth = (int)Math.Ceiling(H(0) * weight); depth <= MaxDepth && _nodes <= nodeLimit; depth++)
            if (Search(0, depth, -1, token)) return _path.Take(_found).Select(i => Cube4Move.All[Cube4Tables.Phase3Moves[i]]).ToArray();
        return null;
    }

    private int CentersH(int index)
    {
        if (centersSlack < 0) return 0;
        int h = tables.Phase3Centers[index];
        return h == 255 ? 255 : Math.Max(0, h - centersSlack);
    }

    private int H(int level)
    {
        var h = CentersH(_centers[level]);
        foreach (var g in groups)
            h = Math.Max(h, Cube4Tables.GetNibble(tables.Phase3Edges, EdgeIndex(level, g)));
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

    /// <summary>Depth-first search below a node already known to satisfy h &lt;= remaining.</summary>
    private bool Search(int level, int remaining, int previousKind, CancellationToken token)
    {
        if (H(level) == 0)
        {
            _found = level;
            return true;
        }

        if (remaining == 0) return false;
        var next = level + 1;
        var limit = remaining - 1;
        var current = _centers[level];
        var parity = current & 1;
        var rest = current >> 1;
        var uBase = (rest / 4900) * MoveCount;
        var fBase = ((rest / 70) % 70) * MoveCount;
        var lBase = (rest % 70) * MoveCount;
        var allowedBase = (previousKind + 1) * MoveCount;
        for (var m = 0; m < MoveCount; m++)
        {
            if (!Follows[allowedBase + m]) continue;
            if ((++_nodes & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
            if (_nodes > nodeLimit) return false;
            var index = Cube4Tables.Phase3Moves[m];
            var centers = CenterIndex(UdMove[uBase + m], FbMove[fBase + m], LrMove[lBase + m], parity ^ (int)Cube4Tables.PllParityFlip[index]);
            // Cheap center bound first, then the wings of each group against the large edge table.
            if (CentersH(centers) * weight > limit) continue;
            var perm = Cube4Geometry.WingSlotPerm[index];
            for (var p = 0; p < 24; p++) _w[next, p] = perm[_w[level, p]];
            var pruned = false;
            foreach (var g in groups)
            {
                if (Cube4Tables.GetNibble(tables.Phase3Edges, EdgeIndex(next, g)) * weight <= limit) continue;
                pruned = true;
                break;
            }

            if (pruned) continue;
            _centers[next] = centers;
            _path[level] = m;
            if (Search(next, limit, MoveKind[m], token)) return true;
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
    /// <summary>Which 8 of the 16 U/F/D/B center slots hold U/D pieces, times wing parity.</summary>
    public byte[] Phase2UdAxis { get; private set; } = [];
    public const int Phase2UdLrEntries = 12_870 * 70 * 2;

    public static int Phase3UdCoordinateMove(int rank, int move) =>
        Rank8[CompressUd(ApplyCenterMask(Expand((uint)Unrank8[rank], UdSlots), move))];
    public static int Phase3FbCoordinateMove(int rank, int move) =>
        Rank8[CompressFb(ApplyCenterMask(Expand((uint)Unrank8[rank], FbSlots), move))];
    public static int Phase3LrCoordinateMove(int rank, int move) =>
        Rank8[CompressLr(ApplyCenterMask(Expand((uint)Unrank8[rank], LrSlots), move))];

    /// <summary>Rank of the U/D-colored slots among the 16 non-L/R center slots after a phase 2 move.</summary>
    public static int Phase2UdCoordinateMove(int rank, int move) =>
        Rank8of16[CompressNonLr(ApplyCenterMask(Expand((uint)Unrank8of16[rank], NonLrSlots), move))];

    /// <summary>Rank of the orange slots among the 8 L/R center slots after a phase 2 move.</summary>
    public static int Phase2LrCoordinateMove(int rank, int move) =>
        Rank8[CompressLr(ApplyCenterMask(Expand((uint)Unrank8[rank], LrSlots), move))];

    public static int Phase2UdLrIndex(uint ud16, uint o8, int parity) => (((Rank8of16[ud16] * 70) + Rank8[o8]) * 2) + parity;
    /// <summary>Wing separation distance indexed by the rank of the 12-of-24 high-type mask (5 MB instead of 32 MB).</summary>
    public byte[] Phase2SeparationCompact { get; private set; } = [];
    public const int SeparationMasks = 2_704_156;
    private static readonly int[] SeparationHighBase = new int[4096];
    private static readonly int[] SeparationLowRank = BuildSeparationRanks();

    /// <summary>Rank of a 24-bit mask with 12 bits set, from its two 12-bit halves.</summary>
    public static int SeparationRank(uint mask) => SeparationHighBase[mask >> 12] + SeparationLowRank[mask & 0xFFF];

    private static int[] BuildSeparationRanks()
    {
        var lowRank = new int[4096];
        var perCount = new int[13];
        for (var low = 0; low < 4096; low++) lowRank[low] = perCount[System.Numerics.BitOperations.PopCount((uint)low)]++;
        var offset = 0;
        for (var high = 0; high < 4096; high++)
        {
            SeparationHighBase[high] = offset;
            offset += perCount[12 - System.Numerics.BitOperations.PopCount((uint)high)];
        }

        return lowRank;
    }

    private static byte[] CompactSeparation(byte[] full)
    {
        var compact = new byte[SeparationMasks * 2];
        for (uint mask = 0; mask < 1u << 24; mask++)
        {
            if (System.Numerics.BitOperations.PopCount(mask) != 12) continue;
            var rank = SeparationRank(mask);
            compact[rank * 2] = full[mask * 2];
            compact[(rank * 2) + 1] = full[(mask * 2) + 1];
        }

        return compact;
    }

    public byte[] Phase2Separation { get; private set; } = [];
    public byte[] Phase3Centers { get; private set; } = [];
    /// <summary>Pairing distance of four labeled edges; the same table serves every group.</summary>
    public uint[] Phase3Edges { get; private set; } = [];

    public static bool IsLoaded => Volatile.Read(ref _instance) is not null;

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
        foreach (var obsolete in new[] { "phase2-ud.bin", "phase2-fb.bin", "phase2-separation.bin", "phase2-centers.bin", "phase2-lu.bin", "phase2-udaxis.bin", "phase2-ud-lr.bin" })
        {
            try { File.Delete(Path.Combine(directory, obsolete)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }


        Phase1 = LoadOrBuildBytes(directory, "phase1", 1 << 24, log, token, () =>
            Bfs(1 << 24, [(int)(HomeMask(1) | HomeMask(4))], Enumerable.Range(0, Cube4Move.Count).ToArray(),
                (index, move) => (int)ApplyCenterMask((uint)index, move), token));

        Phase2Separation = LoadOrBuildBytes(directory, "phase2-separation-parity", 1 << 25, log, token, () =>
            Bfs(1 << 25, [(int)HighOrbitMask * 2], Phase2Moves,
                (index, move) => ((int)ApplyWingMask((uint)(index >> 1), move) * 2) + ((index & 1) ^ (int)WingParityFlip[move]), token));

        Phase2SeparationCompact = CompactSeparation(Phase2Separation);
        Phase2Separation = [];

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

        // Inside the phase 3 group only 12 of the 70 orange arrangements on L/R can still be solved (any U/D and F/B
        // arrangement and either PLL parity can). Phase 2 therefore ends with U/D centers on the U/D axis, even wing
        // parity and one of those 12 orange arrangements.
        var solvableO = Enumerable.Range(0, 70).Where(l =>
            Enumerable.Range(0, 70 * 70 * 2).Any(rest => Phase3Centers[(((rest >> 1) * 70) + l) * 2 + (rest & 1)] != 255)).ToArray();
        var homeUd = Rank8of16[CompressNonLr(HomeMask(0) | HomeMask(3))];
        Phase2UdAxis = LoadOrBuildBytes(directory, "phase2-ud-lr12", Phase2UdLrEntries, log, token, () =>
            Bfs(Phase2UdLrEntries, solvableO.Select(o => ((homeUd * 70) + o) * 2).ToArray(), Phase2Moves, (index, move) =>
            {
                var ud = ApplyCenterMask(Expand((uint)Unrank8of16[index / 140], NonLrSlots), move);
                var o = ApplyCenterMask(Expand((uint)Unrank8[(index >> 1) % 70], LrSlots), move);
                return Phase2UdLrIndex(CompressNonLr(ud), CompressLr(o), (index & 1) ^ (int)WingParityFlip[move]);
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
