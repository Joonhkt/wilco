using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Update of the whole cluster: server order and what prevents launching it.</summary>
public static class ClusterUpdatePlanner
{
    /// <summary>
    ///     Suggested processing order: by name, the HA master (CRM) last, so that it changes node only once; marked
    ///     <see cref="ClusterUpdateNodeDto.HaMaster" />.
    /// </summary>
    public static IReadOnlyList<ClusterUpdateNodeDto> Order(IEnumerable<ClusterUpdateNodeDto> nodes, string? haMaster = null) =>
        [
            .. nodes.Select(n => n with { HaMaster = haMaster is not null && n.Node == haMaster })
                .OrderBy(n => n.HaMaster)
                .ThenBy(n => n.Node, StringComparer.Ordinal)
        ];

    /// <summary>
    ///     Node names in this same order (by name, HA master last): node page › Updates, like the wizard (for example
    ///     pve-demo2, pve-demo3, then pve-demo1, HA master).
    /// </summary>
    public static IReadOnlyList<string> OrderNames(IEnumerable<string> nodes, string? haMaster) =>
        [.. nodes.OrderBy(n => haMaster is not null && n == haMaster).ThenBy(n => n, StringComparer.Ordinal)];

    /// <summary>
    ///     Servers the job will process (announced count): rolling restart, those online and not restarted yet; update, those that
    ///     are not up to date.
    /// </summary>
    public static int ToDo(IReadOnlyList<ClusterUpdateNodeDto> nodes, bool rebootOnly)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return rebootOnly ? nodes.Count(n => n.Online && !n.Rebooted) : nodes.Count(n => !n.UpToDate);
    }

    /// <summary>
    ///     Start of the first attempt of a rerun rolling restart: the previous attempts (from most recent to oldest) that ended without
    ///     success in a row, the oldest of them; null if the last one succeeded (warnings included) or if there are none (all
    ///     the servers restart).
    /// </summary>
    public static DateTimeOffset? RebootSince(IEnumerable<(DateTimeOffset StartedAt, JobState State, bool Finished)> previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        DateTimeOffset? since = null;
        foreach (var job in previous.OrderByDescending(j => j.StartedAt))
        {
            if (!job.Finished || job.State is JobState.Ok or JobState.Warning)
                break;
            since = job.StartedAt;
        }

        return since;
    }

    /// <summary>Server started after <paramref name="since" /> (uptime shorter than the time elapsed): already restarted.</summary>
    public static bool RebootedSince(long uptimeSeconds, DateTimeOffset now, DateTimeOffset? since) =>
        since is { } start && uptimeSeconds > 0 && now.AddSeconds(-uptimeSeconds) > start;

    /// <summary>
    ///     Order chosen by the person: each server of the preview once, no more, no less. Empty or null: the suggested order. Otherwise returns
    ///     the reason for the refusal.
    /// </summary>
    public static (IReadOnlyList<ClusterUpdateNodeDto> Nodes, string? Error) Arrange(IReadOnlyList<ClusterUpdateNodeDto> proposed,
        IReadOnlyList<string>? order)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        if (order is not { Count: > 0 })
            return (proposed, null);
        var byName = proposed.ToDictionary(n => n.Node, StringComparer.Ordinal);
        var valid = order.Count == proposed.Count && order.Distinct(StringComparer.Ordinal).Count() == order.Count && order.All(byName.ContainsKey);
        return valid
            ? ([.. order.Select(n => byName[n])], null)
            : (proposed, string.Format(CultureInfo.CurrentCulture, Messages.ClusterUpdate_OrderInvalid, ObjectList.Block(proposed.Select(n => n.Node))));
    }

    /// <summary>
    ///     Quorum during the update: each server stops in turn, one vote fewer. Refusal when losing one would lose the
    ///     quorum, warning when it cannot be known (QDevice unreadable).
    /// </summary>
    public static (MaintenanceCheckStatus Status, string Message) QuorumCheck(QuorumDto quorum)
    {
        ArgumentNullException.ThrowIfNull(quorum);
        var qdevice = quorum.QDevice == QDeviceState.Connected ? $" + QDevice {quorum.QDeviceHost}".TrimEnd() : "";
        return quorum.NodeLossBreaksQuorum switch
        {
            true => (MaintenanceCheckStatus.Blocking, F(Messages.ClusterUpdate_QuorumLost, quorum.OnlineNodes, quorum.Nodes, qdevice)),
            null => (MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_QuorumUnknown, quorum.QDeviceError ?? "?")),
            _ => (MaintenanceCheckStatus.Ok, F(Messages.ClusterUpdate_QuorumKept, quorum.OnlineNodes, quorum.Nodes, qdevice))
        };
    }

    /// <summary>
    ///     Reason that prevents the launch, null otherwise: a single server (nowhere to drain to), a server offline (the cluster is not
    ///     complete), a maintenance already in progress on the cluster, everything up to date, or a blocking check (quorum, Ceph not healthy).
    /// </summary>
    /// <param name="nodes">Servers of the cluster.</param>
    /// <param name="maintenances">Nodes where a maintenance is in progress.</param>
    /// <param name="checks">Checks (quorum, Ceph): the first blocking one refuses too.</param>
    /// <param name="rebootOnly">Rolling restart: all the servers restart, "everything is up to date" does not refuse.</param>
    public static string? Blocked(IReadOnlyList<ClusterUpdateNodeDto> nodes, IReadOnlyCollection<string> maintenances,
        IReadOnlyList<MaintenanceCheckDto>? checks = null, bool rebootOnly = false)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(maintenances);
        if (nodes.Count < 2)
            return Messages.ClusterUpdate_SingleNode;
        if (nodes.FirstOrDefault(n => !n.Online) is { } offline)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClusterUpdate_NodeOffline, offline.Node);
        if (maintenances.Count > 0)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClusterUpdate_MaintenanceRunning, ObjectList.Block(maintenances.Order(StringComparer.Ordinal)));
        if (!rebootOnly && nodes.All(n => n.UpToDate))
            return Messages.ClusterUpdate_AllUpToDate;
        return checks?.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking)?.Message;
    }
}
