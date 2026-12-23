using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Analysis of the Logs lines (splitting, level, filter, grouping, patterns) is computation on the thread pool;
///     16 sources analyzed at once took all the threads and the whole API stopped for 0.5 to 1.2 s ("API pause", cause "threads").
///     Bounded here for the whole server (<see cref="JournauxSettings.ParallelAnalyses" /> setting): the other analyses wait without a thread, the
///     network reads keep their own parallelism.
/// </summary>
internal static class LogAnalysisGate
{
    private static readonly Lock _Sync = new();
    private static int _Size;
    private static SemaphoreSlim _Gate = new(1, 1);

    public static async Task<T> RunAsync<T>(ISettingsService settings, Func<T> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(work);
        // 0 (default): half the cores, at least 1 (demo measurement on 2 cores: probe p95 119 → 26 ms, max 571 → 61 ms).
        var asked = (int)Math.Clamp(settings.GetInteger(JournauxSettings.ParallelAnalyses), 0, 16);
        var gate = Gate(asked > 0 ? asked : Math.Max(1, Environment.ProcessorCount / 2));
        await gate.WaitAsync(ct);
        try
        {
            return work();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Setting changed: a new gate of the right size; the running analyses give their slot back to the old one.</summary>
    private static SemaphoreSlim Gate(int size)
    {
        lock (_Sync)
        {
            if (_Size != size)
                (_Size, _Gate) = (size, new SemaphoreSlim(size, size));
            return _Gate;
        }
    }
}
