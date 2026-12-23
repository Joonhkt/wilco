namespace Entities.Services;

/// <summary>
///     State of a Ceph placement group (pure core, tested). "active+clean" is the nominal state; a clean PG being checked
///     ("active+clean+scrubbing", "active+clean+scrubbing+deep") or having its snapshots purged ("snaptrim") is just as healthy:
///     these are ordinary background tasks, which must neither block a maintenance nor tint a counter.
/// </summary>
public static class CephPgStates
{
    /// <summary>Flags that can accompany "active+clean" without taking anything away from the PG's health.</summary>
    private static readonly HashSet<string> _Benign = new(StringComparer.Ordinal) { "scrubbing", "deep", "snaptrim", "snaptrim_wait" };

    /// <summary>True for "active+clean", alone or accompanied only by background checks (scrubbing, deep, snaptrim).</summary>
    public static bool IsClean(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return false;
        var parts = state.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("active", StringComparer.Ordinal) && parts.Contains("clean", StringComparer.Ordinal)
               && parts.All(p => p is "active" or "clean" || _Benign.Contains(p));
    }

    /// <summary>Flags of an active PG being moved, all its copies present ("misplaced" objects, not "degraded").</summary>
    private static readonly HashSet<string> _Moving = new(StringComparer.Ordinal) { "remapped", "backfilling", "backfill_wait" };

    /// <summary>
    ///     True for an active PG that has all its copies: healthy, or merely moved ("active+remapped+backfill_wait", backfilling); false
    ///     as soon as a copy is missing (degraded, undersized), or it is not active, damaged or stuck. "Degraded" health: a PG for which this is
    ///     false.
    /// </summary>
    public static bool IsComplete(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return false;
        var parts = state.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("active", StringComparer.Ordinal)
               && parts.All(p => p is "active" or "clean" || _Benign.Contains(p) || _Moving.Contains(p));
    }

    /// <summary>Flags of an active PG that is missing a copy, or is rebuilding it: the data stays readable and writable.</summary>
    private static readonly HashSet<string> _Recovering = new(StringComparer.Ordinal)
    {
        "undersized", "degraded", "remapped", "backfilling", "backfill_wait", "recovering", "recovery_wait"
    };

    /// <summary>
    ///     True for an active PG that is only degraded ("active+undersized+degraded", recovering…): what is expected when a single OSD is
    ///     down. False for a PG that is not active, damaged, not found or stuck (full).
    /// </summary>
    public static bool IsActiveDegraded(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
            return false;
        var parts = state.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("active", StringComparer.Ordinal)
               && parts.All(p => p is "active" or "clean" || _Benign.Contains(p) || _Recovering.Contains(p));
    }
}
