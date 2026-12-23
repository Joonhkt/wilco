using Entities.Models;

namespace Entities.Services;

/// <summary>Shade of an overview tile: neutral, good, to watch, in alert.</summary>
public enum OverviewTone
{
    Neutral,
    Ok,
    Warning,
    Alert
}

/// <summary>
///     Overview of a datacenter (pure core, tested): shade of the Nodes, Ceph and HA tiles, alerts of the datacenter Health, recent
///     failed tasks. Everything comes from the readings already made by the page (view, nodes, tasks, latest Health report).
/// </summary>
public static class DatacenterOverviewRules
{
    /// <summary>HA: neutral without a resource, in alert as soon as a resource is in error, good otherwise.</summary>
    public static OverviewTone HaTone(HaSummaryDto ha) =>
        !ha.Enabled ? OverviewTone.Neutral : ha.Error > 0 ? OverviewTone.Alert : OverviewTone.Ok;

    /// <summary>Recent failed tasks, most recent first.</summary>
    public static IReadOnlyList<TaskDto> FailedTasks(IEnumerable<TaskDto> tasks) =>
        tasks.Where(t => t.State == TaskState.Error).OrderByDescending(t => t.StartedAt).ToList();

    /// <summary>
    ///     VMs of datacenter <paramref name="datacenterId" /> to show after a refresh: those read if it was read, otherwise the last
    ///     known ones (a failed or ongoing refresh never shows "See the 0 VMs").
    /// </summary>
    public static IReadOnlyList<GuestSummary> KeepGuests(DashboardDto dashboard, string datacenterId, IReadOnlyList<GuestSummary> previous)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        ArgumentNullException.ThrowIfNull(previous);
        var read = dashboard.Datacenters.Any(d => d.Datacenter.Id == datacenterId && d.Reachable);
        return read || previous.Count == 0 ? [.. dashboard.Guests.Where(g => g.DatacenterId == datacenterId)] : previous;
    }
}
