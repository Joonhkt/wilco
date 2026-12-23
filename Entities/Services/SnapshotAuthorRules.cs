using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>A snapshot creation read from the audit: its detail ("snapshot « nom », sans la RAM"), the person and the instant.</summary>
public sealed record SnapshotCreationEntry(string? Details, string By, DateTimeOffset At);

/// <summary>
///     "By" column of the snapshot list of a VM (pure core, tested): the person who took it in {app}, read from the audit;
///     nothing ("—") for a snapshot taken outside {app}.
/// </summary>
public static partial class SnapshotAuthorRules
{
    /// <summary>Clock skew tolerated between the audit entry (written at launch) and the date of the snapshot in Proxmox.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(2);

    [GeneratedRegex(@"^snapshot « (?<name>.+?) »", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>Snapshot name quoted by the detail of a creation, null if the detail quotes none.</summary>
    public static string? NameOf(string? details) =>
        details is null ? null : NamePattern().Match(details) is { Success: true } m ? m.Groups["name"].Value : null;

    /// <summary>
    ///     Who took this snapshot: the most recent creation with the same name launched before its date (within the clock skew); a snapshot
    ///     without a date only retains the single creation of that name, the most recent one.
    /// </summary>
    public static string? AuthorOf(string name, DateTimeOffset? created, IEnumerable<SnapshotCreationEntry> creations)
    {
        ArgumentNullException.ThrowIfNull(creations);
        return creations
            .Where(c => NameOf(c.Details) == name && (created is null || c.At <= created.Value + Tolerance))
            .OrderByDescending(c => c.At)
            .Select(c => c.By)
            .FirstOrDefault();
    }
}
