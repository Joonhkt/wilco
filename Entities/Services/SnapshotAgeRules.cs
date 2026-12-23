namespace Entities.Services;

/// <summary>Forgotten snapshots (pure core): the oldest snapshot of a VM, if it is at least N days old.</summary>
public static class SnapshotAgeRules
{
    /// <summary>
    ///     Oldest snapshot (excluding "current" and undated ones) whose age reaches <paramref name="minDays" /> full days: its name and its age
    ///     in days; null if there is none.
    /// </summary>
    public static (string Name, int Days)? Oldest(IEnumerable<(string Name, long? SnapTime)> snapshots, DateTimeOffset now, int minDays)
    {
        (string Name, int Days)? oldest = null;
        foreach (var (name, snapTime) in snapshots)
        {
            if (name == "current" || snapTime is not { } time)
                continue;
            var days = (int)Math.Floor((now - DateTimeOffset.FromUnixTimeSeconds(time)).TotalDays);
            if (days >= minDays && (oldest is null || days > oldest.Value.Days))
                oldest = (name, days);
        }

        return oldest;
    }
}
