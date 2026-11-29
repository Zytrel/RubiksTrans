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

/// <summary>
/// Versioned binary cache for pruning tables. A file is used only if its tag, version, array lengths
/// and checksum all match; anything else (missing, truncated, corrupt, unreadable) means rebuild.
/// </summary>
internal static class TableCache
{
    public static byte[][]? TryLoad(string fileName, string tag, int version, IReadOnlyList<int> lengths)
    {
        try
        {
            var path = Path.Combine(SolverTables.CacheDirectory, fileName);
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var reader = new BinaryReader(stream);
            if (reader.ReadString() != tag || reader.ReadInt32() != version || reader.ReadInt32() != lengths.Count)
                return null;
            for (var i = 0; i < lengths.Count; i++)
                if (reader.ReadInt32() != lengths[i]) return null;
            var checksum = reader.ReadUInt64();
            var arrays = new byte[lengths.Count][];
            for (var i = 0; i < lengths.Count; i++)
            {
                arrays[i] = new byte[lengths[i]];
                stream.ReadExactly(arrays[i]);
            }
            return stream.Position == stream.Length && Checksum(arrays) == checksum ? arrays : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    public static void TrySave(string fileName, string tag, int version, IReadOnlyList<byte[]> arrays)
    {
        try
        {
            Directory.CreateDirectory(SolverTables.CacheDirectory);
            var path = Path.Combine(SolverTables.CacheDirectory, fileName);
            var tempPath = path + $".{Environment.ProcessId}.tmp";
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(tag);
                writer.Write(version);
                writer.Write(arrays.Count);
                foreach (var array in arrays) writer.Write(array.Length);
                writer.Write(Checksum(arrays));
                foreach (var array in arrays) writer.Write(array);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>FNV-1a style 64-bit hash over 8-byte words (plus tail bytes); fast and detects corruption.</summary>
    private static ulong Checksum(IReadOnlyList<byte[]> arrays)
    {
        var hash = 14695981039346656037UL;
        foreach (var array in arrays)
        {
            var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(array);
            foreach (var word in words) hash = (hash ^ word) * 1099511628211UL;
            for (var i = words.Length * 8; i < array.Length; i++) hash = (hash ^ array[i]) * 1099511628211UL;
            hash = (hash ^ (ulong)array.Length) * 1099511628211UL;
        }
        return hash;
    }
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
