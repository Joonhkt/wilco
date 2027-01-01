using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Datacenter or PBS server unreachable at the last check (without this, Health at "0 critical" during the outage and actions offered on
///     earlier data): a single "unreachable since" critical, the earlier points kept and marked with the time of their data, their actions
///     suspended.
/// </summary>
public static class HealthUnreachableRules
{
    /// <summary>"Datacenter unreachable" check.</summary>
    public const string DatacenterCheck = "dc-unreachable";

    /// <summary>"PBS server unreachable" check.</summary>
    public const string PbsCheck = "pbs-unreachable";

    public static bool IsUnreachable(HealthFindingDto finding) => finding.Check is DatacenterCheck or PbsCheck;

    /// <summary>
    ///     The datacenter stopped answering while it was being checked: its checks say "unreachable", but the overview, read or kept from just
    ///     before, did not. Without this, the outage only shows in "Checks not done", with no critical.
    /// </summary>
    public static bool LostDuring(IReadOnlyList<HealthFindingDto> findings, IEnumerable<string> skipped, string name)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var unreachable = string.Format(CultureInfo.CurrentCulture, Messages.Error_Proxmox_Unreachable, name);
        return !findings.Any(IsUnreachable) && skipped.Any(line => line.Contains(unreachable, StringComparison.Ordinal));
    }

    /// <summary>Start of the outage: that of the previous block if it was already unreachable, otherwise now.</summary>
    public static DateTimeOffset Since(HealthSectionDto? previous, DateTimeOffset now) =>
        previous?.Findings.FirstOrDefault(IsUnreachable) is { } down ? down.Since ?? previous.StartedAt : now;

    /// <summary>
    ///     Points of a check: the "unreachable" one takes its outage start, and the points of the previous block (other than "unreachable") are
    ///     kept, marked with the time of their data (the original one if they already were). Reachable block: points as is.
    ///     <paramref name="appWide" />: checks of the whole application, read afresh by this run before reachability: their earlier points are
    ///     never carried over (a point solved since does not stay displayed with "Data from …").
    /// </summary>
    public static List<HealthFindingDto> Carry(IReadOnlyList<HealthFindingDto> findings, HealthSectionDto? previous, DateTimeOffset since,
        IReadOnlySet<string>? appWide = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        if (!findings.Any(IsUnreachable))
            return [.. findings];
        var carried = findings.Select(f => IsUnreachable(f) ? f with { Since = since } : f).ToList();
        if (previous is not null)
        {
            // A point that this run has just read (those of the whole application, added before reachability) is not doubled with its old copy.
            var read = findings.Where(f => f.Check is not null).Select(f => (f.Check, f.Subject)).ToHashSet();
            carried.AddRange(previous.Findings.Where(f => !IsUnreachable(f) && !(f.Check is not null && read.Contains((f.Check, f.Subject)))
                                                          && !(f.Check is not null && appWide?.Contains(f.Check) == true))
                .Select(f => f with { DataAt = f.DataAt ?? previous.FinishedAt }));
        }
        return carried;
    }

    /// <summary>Reason for the suspended actions of a kept point ("Data from …"), null for a point read at the last check.</summary>
    public static string? StaleReason(HealthFindingDto finding) =>
        finding.DataAt is { } at
            ? string.Format(CultureInfo.CurrentCulture, Messages.Health_StaleData, DisplayFormat.DateTimeMinutes(at))
            : null;
}
