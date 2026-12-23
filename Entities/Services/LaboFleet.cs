using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>State of an environment in the "All environments" operations list (filter badges and line icon).</summary>
public enum LaboFleetStatus
{
    /// <summary>All its VMs running.</summary>
    Running,

    /// <summary>Some of its VMs running.</summary>
    Partial,

    /// <summary>No VM running.</summary>
    Stopped,

    /// <summary>Expiry date passed: VMs shut down, deletion after the grace period.</summary>
    Expired,

    /// <summary>Creation or deletion interrupted: to be deleted, or started again.</summary>
    Failed,

    /// <summary>Creation or deletion in progress.</summary>
    Busy
}

/// <summary>Marker of a VM in the "VM" column of the list.</summary>
public enum LaboVmMark
{
    Running,
    Stopped,

    /// <summary>Cloning in progress (environment being created).</summary>
    Pending,

    /// <summary>Remaining VM of a failed environment.</summary>
    Failed,

    /// <summary>VM missing from Proxmox or unknown state.</summary>
    Missing
}

/// <summary>Level of the deadline displayed in the "Expiry" column.</summary>
public enum LaboExpiryLevel
{
    Normal,

    /// <summary>Within the delay of the reminder before expiry (lab setting).</summary>
    Soon,

    Expired
}

/// <summary>Deadline of an environment: "D-24", "expired", and its level.</summary>
public sealed record LaboExpiryBadge(string Text, LaboExpiryLevel Level);

/// <summary>Totals of a list of environments (foot of the list).</summary>
public sealed record LaboFleetTotals(int Environments, int Vms, long MemoryMb);

/// <summary>Person who deployed at least one environment ("Deployed by" filter).</summary>
public sealed record LaboFleetOwner(string Id, string Name);

/// <summary>
///     Operations list of the lab (pure core): state of each environment, counts per state, filters (state, person, search),
///     deadline in days, marker of each VM, totals.
/// </summary>
public static class LaboFleet
{
    /// <summary>States offered as badges, in the order of the filter bar.</summary>
    public static IReadOnlyList<LaboFleetStatus> Statuses { get; } =
        [LaboFleetStatus.Running, LaboFleetStatus.Partial, LaboFleetStatus.Stopped, LaboFleetStatus.Expired, LaboFleetStatus.Failed, LaboFleetStatus.Busy];

    public static LaboFleetStatus Status(LaboEnvironmentDto env)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.State is LaboState.Creating or LaboState.Deleting)
            return LaboFleetStatus.Busy;
        if (env.State == LaboState.Failed)
            return LaboFleetStatus.Failed;
        if (env.State == LaboState.Expired)
            return LaboFleetStatus.Expired;
        var running = env.Vms.Count(v => v.Status == GuestStatuses.Running);
        return running == 0 ? LaboFleetStatus.Stopped : running == env.Vms.Count ? LaboFleetStatus.Running : LaboFleetStatus.Partial;
    }

    /// <summary>Number of environments per state (all states, at 0 if there is none).</summary>
    public static IReadOnlyDictionary<LaboFleetStatus, int> Counts(IEnumerable<LaboEnvironmentDto> envs)
    {
        ArgumentNullException.ThrowIfNull(envs);
        var counts = Statuses.ToDictionary(s => s, _ => 0);
        foreach (var env in envs)
            counts[Status(env)]++;
        return counts;
    }

    /// <summary>
    ///     Environments selected by the filters: state (null: all), person who deployed it (identifier, null: everyone) and
    ///     search (name, person, model or VLAN, ignoring case and accents).
    /// </summary>
    public static IReadOnlyList<LaboEnvironmentDto> Filter(IEnumerable<LaboEnvironmentDto> envs, LaboFleetStatus? status, IReadOnlySet<string>? ownerIds, string? search)
    {
        ArgumentNullException.ThrowIfNull(envs);
        var text = TextRules.NullIfBlank(search);
        return envs.Where(e => (status is null || Status(e) == status) && (ownerIds is not { Count: > 0 } || ownerIds.Contains(e.OwnerId)) && (text is null || Matches(e, text)))
            .ToList();
    }

    /// <summary>People who deployed an environment, by name.</summary>
    public static IReadOnlyList<LaboFleetOwner> Owners(IEnumerable<LaboEnvironmentDto> envs)
    {
        ArgumentNullException.ThrowIfNull(envs);
        return envs.GroupBy(e => e.OwnerId).Select(g => new LaboFleetOwner(g.Key, g.First().OwnerName))
            .OrderBy(o => o.Name, StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), CompareOptions.IgnoreCase)).ToList();
    }

    public static LaboFleetTotals Totals(IEnumerable<LaboEnvironmentDto> envs)
    {
        ArgumentNullException.ThrowIfNull(envs);
        var list = envs as IReadOnlyCollection<LaboEnvironmentDto> ?? envs.ToList();
        return new LaboFleetTotals(list.Count, list.Sum(e => e.Vms.Count), list.Sum(e => e.MemoryMb));
    }

    /// <summary>
    ///     Deadline: "expired" for an expired environment, otherwise "D-n" (local calendar days until the day of expiry: D-0 on that day), in alert
    ///     within the delay of the reminder before expiry.
    /// </summary>
    public static LaboExpiryBadge Expiry(DateTimeOffset now, LaboEnvironmentDto env, int reminderDays)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.State == LaboState.Expired || env.ExpiresAt <= now)
            return new LaboExpiryBadge(Messages.Labo_Fleet_Expired, LaboExpiryLevel.Expired);
        var days = LaboRules.DaysLeft(now, env.ExpiresAt);
        return new LaboExpiryBadge(string.Format(CultureInfo.CurrentCulture, Messages.Labo_Fleet_DaysLeft, days),
            days <= reminderDays ? LaboExpiryLevel.Soon : LaboExpiryLevel.Normal);
    }

    /// <summary>Marker of a VM: running, powered off, cloning (creation), remaining from a failure, or missing.</summary>
    public static LaboVmMark VmMark(LaboState state, string status) => state switch
    {
        LaboState.Creating => LaboVmMark.Pending,
        LaboState.Failed => LaboVmMark.Failed,
        _ => status switch
        {
            GuestStatuses.Running => LaboVmMark.Running,
            GuestStatuses.Stopped or GuestStatuses.Paused => LaboVmMark.Stopped,
            _ => LaboVmMark.Missing
        }
    };

    /// <summary>
    ///     Key of the default sort: first what requires an action (failed, then expired), then the closest expiry.
    /// </summary>
    public static (int Rank, DateTimeOffset ExpiresAt) Attention(LaboEnvironmentDto env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return (Status(env) switch { LaboFleetStatus.Failed => 0, LaboFleetStatus.Expired => 1, _ => 2 }, env.ExpiresAt);
    }

    /// <summary>
    ///     Level of a gauge with a cap (fill class): under <paramref name="warningPercent" /> of the cap ("Lab gauges in orange"
    ///     parameter, 85% by default), up to the cap, beyond.
    /// </summary>
    public static string CapLevel(double percent, double cap, long warningPercent = 85) =>
        percent > cap ? "usage-critical" : percent > cap * warningPercent / 100.0 ? "usage-warning" : "usage-ok";

    /// <summary>RAM of a node counted by the safeguard, in %: used, plus that of the powered-off lab VMs that are on it.</summary>
    public static double NodePercent(LaboCapacityNodeDto node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.MemTotalMb <= 0 ? 0 : (node.MemUsedMb + node.LaboStoppedMb) * 100.0 / node.MemTotalMb;
    }

    private static bool Matches(LaboEnvironmentDto env, string text) =>
        Contains(env.Name, text) || Contains(env.OwnerName, text) || Contains(env.ModelName, text) || (env.Note is { } note && Contains(note, text)) ||
        (env.VlanTag is { } vlan && vlan.ToString(CultureInfo.InvariantCulture).Contains(text, StringComparison.Ordinal));

    private static bool Contains(string value, string text) =>
        CultureInfo.GetCultureInfo("fr-FR").CompareInfo.IndexOf(value, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
