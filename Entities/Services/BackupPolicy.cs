using Entities.Models;

namespace Entities.Services;

/// <summary>VM expected to have a recent backup ("VM without a backup" and "Late backup" checks of the Health page).</summary>
public static class BackupPolicy
{
    /// <summary>Proxmox tag of a VM deliberately not backed up (disposable or test VM, rebuilt on demand).</summary>
    public const string ExcludeTag = "nobackup";

    /// <summary>Tag set on Lab VMs: disposable, they go back to their clean state instead of being restored.</summary>
    public const string LaboTag = "labo";

    /// <summary>Running, not a template, not from the Lab, not tagged "nobackup" (case does not matter).</summary>
    public static bool Expected(GuestSummary guest) => guest is { IsRunning: true, IsTemplate: false } && ExcludingTag(guest) is null;

    /// <summary>Tag that excludes it from backup ("nobackup", then "labo", as written on the VM); null without one.</summary>
    public static string? ExcludingTag(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.Tags.FirstOrDefault(t => string.Equals(t, ExcludeTag, StringComparison.OrdinalIgnoreCase))
               ?? guest.Tags.FirstOrDefault(t => string.Equals(t, LaboTag, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Expected VMs without a recent backup, from the date of the last successful backup of each (Unix seconds, missing: none):
    ///     <c>Missing</c>, nothing for <paramref name="maxAgeDays" /> days (or ever); <c>Late</c>, the last one is more than
    ///     <paramref name="lateHours" /> hours old without being that old. A VM is in only one of the two lists, sorted by number. The VM that
    ///     bears the name of a declared PBS server (<paramref name="pbsNames" />) is the PBS itself, the one left out by its name
    ///     (<paramref name="skippedPrefixes" />) a test VM: never mentioned (like its page and the report).
    /// </summary>
    public static (IReadOnlyList<GuestSummary> Missing, IReadOnlyList<GuestSummary> Late) Classify(IEnumerable<GuestSummary> guests,
        IReadOnlyDictionary<int, long> latest, DateTimeOffset now, double lateHours, int maxAgeDays, IEnumerable<string>? pbsNames = null,
        IReadOnlyList<string>? skippedPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(latest);
        var missingCutoff = now.AddDays(-maxAgeDays).ToUnixTimeSeconds();
        var lateCutoff = now.AddHours(-lateHours).ToUnixTimeSeconds();
        var pbs = (pbsNames ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expected = guests.Where(g => Expected(g) && !pbs.Contains(g.Name) && !BackupCoverageRules.IsSkipped(g, skippedPrefixes)).OrderBy(g => g.VmId).ToList();
        var missing = expected.Where(g => latest.GetValueOrDefault(g.VmId) < missingCutoff).ToList();
        var late = expected.Where(g => latest.GetValueOrDefault(g.VmId) is var last && last >= missingCutoff && last < lateCutoff).ToList();
        return (missing, late);
    }
}
