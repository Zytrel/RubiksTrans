using System.Diagnostics;

namespace RubiksTrans;

/// <summary>Shared lookup tables used by the solvers: location of the on-disk cache and eager loading.</summary>
public static class SolverTables
{
    /// <summary>Environment variable that redirects the table cache (used by benchmarks and tests).</summary>
    public const string CacheDirectoryVariable = "RUBIKSTRANS_CACHE_DIR";

    public static string CacheDirectory =>
        Environment.GetEnvironmentVariable(CacheDirectoryVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RubiksTrans");

    /// <summary>
    /// Loads or builds every table the solve pipeline needs. Returns false when canceled; a canceled
    /// build is never published, so a later call (or a solve) simply retries.
    /// </summary>
    public static bool Prepare(IProgress<SolverProgress>? progress, CancellationToken token) =>
        TwoPhaseReductionSolver.PrepareTables(progress, token);
}

public sealed partial class TwoPhaseReductionSolver
{
    internal static bool PrepareTables(IProgress<SolverProgress>? progress, CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        if (token.IsCancellationRequested) return false;
        _ = Phase1Tables.Value;
        _ = Phase1Transitions.Value;
        if (GetPhase2Tables(stopwatch, progress, token) is null) return false;
        return GetExactTables(stopwatch, progress, token) is not null;
    }
}
