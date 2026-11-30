using System.Diagnostics;
using RubiksTrans;

static class Cube4Checks
{
    public static void Run(string[] args)
    {
        if (args.Contains("--probe"))
        {
            var moves = Cube4Tables.Phase3Moves;
            var orbit = Enumerable.Repeat(-1, 24).ToArray();
            var n = 0;
            for (var s = 0; s < 24; s++)
            {
                if (orbit[s] >= 0) continue;
                var q = new Queue<int>(); q.Enqueue(s); orbit[s] = n;
                while (q.Count > 0) { var x = q.Dequeue(); foreach (var m in moves) { var y = Cube4Geometry.CenterSlotPerm[m][x]; if (orbit[y] < 0) { orbit[y] = n; q.Enqueue(y); } } }
                n++;
            }
            Console.WriteLine($"G3 center orbits: {n}: {string.Join(",", orbit)}");
            foreach (var mv in Cube4Move.All)
            {
                var keeps = Enumerable.Range(0, 24).All(s => Cube4Geometry.IsHighSlot[s] == Cube4Geometry.IsHighSlot[Cube4Geometry.WingSlotPerm[mv.Index][s]]);
                if (keeps) Console.Write($"{mv} ");
            }
            Console.WriteLine("<- keep wing orbits");
            var t = Cube4Tables.Get(null, CancellationToken.None);
            Console.WriteLine($"phase3-centers reachable {t.Phase3Centers.Count(v => v != 255)} of {t.Phase3Centers.Length}");
            var perU = new int[70]; var perF = new int[70]; var perL = new int[70]; var perP = new int[2];
            for (var i = 0; i < t.Phase3Centers.Length; i++)
            {
                if (t.Phase3Centers[i] == 255) continue;
                var p = i & 1; var r = i >> 1; perU[r / 4900]++; perF[(r / 70) % 70]++; perL[r % 70]++; perP[p]++;
            }
            Console.WriteLine("perU " + string.Join(",", perU.Distinct().OrderBy(x => x)) + " | perF " + string.Join(",", perF.Distinct().OrderBy(x => x)) +
                              " | perL " + string.Join(",", perL.Distinct().OrderBy(x => x)) + " | perP " + string.Join(",", perP));
            // For one fixed (f,l) that is reachable, which (u,p) pairs work?
            for (var i = 0; i < t.Phase3Centers.Length; i++)
            {
                if (t.Phase3Centers[i] == 255) continue;
                var r = i >> 1; var f0 = (r / 70) % 70; var l0 = r % 70;
                var us = Enumerable.Range(0, 70).SelectMany(u => new[] { 0, 1 }.Where(p => t.Phase3Centers[(((u * 70 + f0) * 70 + l0) * 2) + p] != 255).Select(p => $"{Convert.ToString(Cube4Tables.Unrank8[u], 2).PadLeft(8, '0')}/{p}")).ToArray();
                Console.WriteLine($"f={f0} l={l0}: {us.Length} (u,p): {string.Join(" ", us.Take(40))}");
                break;
            }
            return;
        }
        ModelChecks();
        var count = ReadInt(args, "--count", 20);
        var budgetMs = ReadInt(args, "--budget-ms", 0);
        SolverChecks(count, TimeSpan.FromMilliseconds(budgetMs));
    }

    private static void ModelChecks()
    {
        var random = new Random(4404);
        foreach (var move in Cube4Move.All)
        {
            Check(Cube4Move.TryParse(move.ToString(), out var parsed) && parsed == move, $"Parsing {move} failed.");
            Check(Cube4State.Solved.Apply(move).Apply(move.Inverse()) == Cube4State.Solved, $"{move} inverse failed.");
            var quarter = move with { Turns = 1 };
            var state = Cube4State.Solved;
            for (var i = 0; i < 4; i++) state = state.Apply(quarter);
            Check(state == Cube4State.Solved, $"{quarter} four times is not the identity.");
        }

        // Outer moves on the 4x4 must act like the same moves on the 3x3 seen through corners/edges/centers.
        for (var sample = 0; sample < 200; sample++)
        {
            var four = Cube4State.Solved;
            var three = CubeState.Solved;
            for (var i = 0; i < 25; i++)
            {
                var move = CubeMove.All[random.Next(CubeMove.All.Count)];
                four = four.Apply(new Cube4Move(move.Face, move.Turns));
                three = three.Apply(move);
            }

            Check(four.ToPseudo3x3() == three, "4x4 outer moves disagree with the 3x3 move convention.");
        }

        // Wide = outer + inner slice: Uw U' moves only the second layer, so corners stay put.
        foreach (var face in Enum.GetValues<CubeFace>())
        {
            var slice = Cube4State.Solved.Apply(new Cube4Move(face, 1, true)).Apply(new Cube4Move(face, 3));
            Check(slice.TryReadCorners(out var corners, out _, out _) && corners.Select((c, i) => c == i).All(x => x),
                $"{face}w {face}' moved corners.");
            Check(slice != Cube4State.Solved, $"{face}w {face}' did nothing.");
        }

        for (var sample = 0; sample < 200; sample++)
        {
            var state = RandomScramble(random, 40);
            Check(state.IsValid(out var reason), $"Scramble judged invalid: {reason}");
            var relabeledOk = Cube4State.TryRelabelToSolvedFrame(state, Cube4State.Solved, out var same, out _);
            Check(relabeledOk && same == state, "Relabeling to the solved cube changed the state.");
        }

        var twisted = Cube4State.Solved.Stickers.ToCharArray();
        int[] corner = [15, 16, 35]; // URF: U row 3 col 3, R row 0 col 0, F row 0 col 3
        (twisted[corner[0]], twisted[corner[1]], twisted[corner[2]]) = (twisted[corner[1]], twisted[corner[2]], twisted[corner[0]]);
        Check(!new Cube4State(new string(twisted)).IsValid(out _), "A twisted corner was accepted.");
        var flipped = Cube4State.Solved.Stickers.ToCharArray();
        (flipped[1], flipped[82]) = (flipped[82], flipped[1]);
        Check(!new Cube4State(new string(flipped)).IsValid(out _), "A flipped wing was accepted.");
        Console.WriteLine("PASS 4x4 model: moves, 3x3 convention, wide moves, validation, relabeling");
    }

    private static void SolverChecks(int count, TimeSpan budget)
    {
        var solver = new Cube4ReductionSolver();
        var timer = Stopwatch.StartNew();
        var warm = solver.Solve(RandomScramble(new Random(1), 40), Cube4State.Solved, TimeSpan.Zero,
            message => Console.WriteLine("  " + message), CancellationToken.None);
        Check(warm.Found, $"Warm-up solve failed: {warm.Message}");
        Console.WriteLine($"PASS table load/build and first solve: {timer.Elapsed.TotalSeconds:F1} s");

        var random = new Random(4405);
        var lengths = new List<int>();
        var times = new List<double>();
        double[] phases = [];
        for (var sample = 0; sample < count; sample++)
        {
            var start = RandomScramble(random, 40);
            timer.Restart();
            var result = solver.Solve(start, Cube4State.Solved, budget, null, CancellationToken.None);
            times.Add(timer.Elapsed.TotalMilliseconds);
            Check(result.Found, $"Sample {sample} failed: {result.Message}");
            Check(start.Apply(result.Moves) == Cube4State.Solved, $"Sample {sample} does not solve the cube.");
            lengths.Add(result.Moves.Count);
            if (phases.Length < result.PhaseLengths.Count) Array.Resize(ref phases, result.PhaseLengths.Count);
            for (var i = 0; i < result.PhaseLengths.Count; i++) phases[i] += result.PhaseLengths[i];
        }

        times.Sort();
        Console.WriteLine($"PASS {count} random 4x4 solves, budget {budget.TotalMilliseconds:F0} ms: " +
                          $"moves avg {lengths.Average():F1} (min {lengths.Min()}, max {lengths.Max()}), " +
                          $"phases avg {string.Join("/", phases.Select(p => (p / (double)count).ToString("F1")))}, " +
                          $"time median {times[times.Count / 2]:F0} ms, max {times[^1]:F0} ms");

        // Arbitrary targets: one with solved-looking centers, one with mixed centers.
        for (var sample = 0; sample < 5; sample++)
        {
            var start = RandomScramble(random, 40);
            var uniformTarget = Cube4State.Solved;
            for (var i = 0; i < 25; i++)
                uniformTarget = uniformTarget.Apply(new Cube4Move((CubeFace)random.Next(6), random.Next(1, 4)));
            var direct = solver.Solve(start, uniformTarget, budget, null, CancellationToken.None);
            Check(direct.Found && start.Apply(direct.Moves) == uniformTarget, $"Uniform-center target {sample} failed: {direct.Message}");

            var mixedTarget = RandomScramble(random, 40);
            var viaSolved = solver.Solve(start, mixedTarget, budget, null, CancellationToken.None);
            Check(viaSolved.Found && start.Apply(viaSolved.Moves) == mixedTarget, $"Mixed-center target {sample} failed: {viaSolved.Message}");
            Console.WriteLine($"  target {sample}: uniform centers {direct.Moves.Count} moves, mixed centers {viaSolved.Moves.Count} moves");
        }

        Console.WriteLine("PASS 4x4 arbitrary targets");
    }

    private static Cube4State RandomScramble(Random random, int length)
    {
        var state = Cube4State.Solved;
        for (var i = 0; i < length; i++) state = state.Apply(Cube4Move.All[random.Next(Cube4Move.Count)]);
        return state;
    }

    private static int ReadInt(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : fallback;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
