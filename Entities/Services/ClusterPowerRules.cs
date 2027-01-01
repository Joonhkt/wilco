using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Ordered full shutdown of the cluster and restart (pure core, tested): Proxmox start order read from "startup", groups
///     for the shutdown (reverse order: without an order first, then from highest to lowest) and for the start (from lowest to highest, without
///     an order at the end), entry node shut down last, and what prevents acting.
/// </summary>
public static class ClusterPowerRules
{
    /// <summary>
    ///     Running job that prevents shutting down or restarting the cluster: adding, removing or acting on nodes, Ceph, or an action that
    ///     moves VMs (Evacuate, Bring back, Rebalance, bulk migration): otherwise VMs in the middle of a migration would be stopped.
    /// </summary>
    public static bool BlocksPower(string tool) =>
        ClusterNodeOpsRules.Conflicts(tool) || CephSetupRules.TouchesCeph(tool) || MassGestureRules.MovesGuests(tool);

    /// <summary>
    ///     Ceph flags set before shutting down the nodes, those of the Proxmox procedure for shutting down a Ceph cluster: nothing moves or is
    ///     written during the outage. Cleared on restart.
    /// </summary>
    public static IReadOnlyList<string> CephFlags { get; } = ["noout", "norecover", "norebalance", "nobackfill", "nodown", "pause"];

    /// <summary>
    ///     Start order from "startup" ("order=2,up=30,down=60", or "2" alone as Proxmox accepts it); null without an order or
    ///     if unreadable.
    /// </summary>
    public static int? StartupOrder(string? startup)
    {
        if (string.IsNullOrWhiteSpace(startup))
            return null;
        foreach (var part in startup.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.StartsWith("order=", StringComparison.Ordinal) ? part[6..] : part.Contains('=', StringComparison.Ordinal) ? null : part;
            if (value is not null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var order))
                return order;
        }

        return null;
    }

    /// <summary>
    ///     Shutdown groups, in order: as Proxmox does when a node shuts down (reverse start order), first the VMs without an order, then
    ///     from the highest order to the lowest; each group by VM number.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<ClusterPowerGuestDto>> ShutdownGroups(IEnumerable<ClusterPowerGuestDto> guests) =>
        [.. StartGroups(guests).Reverse()];

    /// <summary>Start groups, in order: from the lowest order to the highest, then the VMs without an order; each group by VM number.</summary>
    public static IReadOnlyList<IReadOnlyList<ClusterPowerGuestDto>> StartGroups(IEnumerable<ClusterPowerGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return
        [
            .. guests.GroupBy(g => g.Order)
                .OrderBy(g => g.Key is null)
                .ThenBy(g => g.Key)
                .Select(g => (IReadOnlyList<ClusterPowerGuestDto>)[.. g.OrderBy(x => x.VmId)])
        ];
    }

    /// <summary>VMs in shutdown order, flat (preview).</summary>
    public static IReadOnlyList<ClusterPowerGuestDto> ShutdownOrder(IEnumerable<ClusterPowerGuestDto> guests) => [.. ShutdownGroups(guests).SelectMany(g => g)];

    /// <summary>VMs in start order, flat (restart preview).</summary>
    public static IReadOnlyList<ClusterPowerGuestDto> StartOrder(IEnumerable<ClusterPowerGuestDto> guests) => [.. StartGroups(guests).SelectMany(g => g)];

    /// <summary>Label of a group: "order 2" or "no order".</summary>
    public static string GroupLabel(int? order) =>
        order is { } n ? string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_Group_Order, n) : Messages.ClusterPower_Group_NoOrder;

    /// <summary>
    ///     Node through which the application talks to Proxmox (host of <paramref name="url" />: its address or name, or an address given by the
    ///     DNS resolution of that name, <paramref name="resolved" />); null if none matches (virtual address, unknown name).
    /// </summary>
    public static string? EntryNode(string? url, IEnumerable<(string Name, string? Ip)> nodes, IEnumerable<string>? resolved = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        var host = uri.Host;
        var list = nodes.ToList();
        var direct = list.FirstOrDefault(n => string.Equals(host, n.Ip, StringComparison.OrdinalIgnoreCase) || string.Equals(host, n.Name, StringComparison.OrdinalIgnoreCase)
                                              || host.StartsWith(n.Name + ".", StringComparison.OrdinalIgnoreCase)).Name;
        if (direct is not null || resolved is null)
            return direct;
        var addresses = resolved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return list.FirstOrDefault(n => n.Ip is not null && addresses.Contains(n.Ip)).Name;
    }

    /// <summary>
    ///     Nodes in shutdown order, shut down one after the other: by name, the entry node last (without it, the application no longer sees
    ///     anything). Unknown entry node: the last online node is still shut down last.
    /// </summary>
    public static IReadOnlyList<ClusterPowerNodeDto> NodeOrder(IEnumerable<(string Name, bool Online)> nodes, string? entry)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var list = nodes.OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        var last = entry ?? list.LastOrDefault(n => n.Online).Name;
        return
        [
            .. list.Select(n => new ClusterPowerNodeDto { Name = n.Name, Online = n.Online, Entry = n.Name == last })
                .OrderBy(n => n.Entry)
        ];
    }

    /// <summary>
    ///     Running VM with an address that is wilco's ("name (number)"): wilco runs in the cluster, it would stop with it;
    ///     null if wilco's address is unknown or does not belong to any VM.
    /// </summary>
    public static string? WilcoGuest(string? wilcoAddress, IEnumerable<(int VmId, string Name, IReadOnlyList<string> Ips)> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        if (string.IsNullOrWhiteSpace(wilcoAddress))
            return null;
        return guests.FirstOrDefault(g => g.Ips.Contains(wilcoAddress, StringComparer.OrdinalIgnoreCase)) is { Name: not null } guest
            ? string.Create(CultureInfo.InvariantCulture, $"{guest.Name} ({guest.VmId})")
            : null;
    }

    /// <summary>
    ///     Title of a full shutdown job, whatever the language of the person who launched it: the title is written in their language, and when
    ///     read by someone with another language it must still say "shutdown" (otherwise the interrupted shutdown cannot be resumed).
    /// </summary>
    public static bool IsShutdownTitle(string? title, string datacenterName) =>
        title is not null && Localization.Languages.Cultures.Any(culture =>
            Messages.ResourceManager.GetString(nameof(Messages.ClusterPower_ShutdownTitle), culture) is { } format
            && string.Format(culture, format, datacenterName) == title);

    /// <summary>
    ///     Shutdown interrupted or failed: a shutdown is on record, and the last shutdown or power-up job is a shutdown that ended without
    ///     completing its last step ("Finish"). It can be resumed, or forgotten.
    /// </summary>
    public static bool Interrupted(bool saved, bool lastIsShutdown, bool lastFinished, JobState lastStepState) =>
        saved && lastIsShutdown && lastFinished && lastStepState is not (JobState.Ok or JobState.Warning);

    /// <summary>
    ///     Cluster brought back up without all its VMs: a shutdown is still on record although the last job is a power-up that reached its last
    ///     step ("Finish"). What remains can be started again or forgotten, and the running cluster can be shut down again.
    /// </summary>
    public static bool Remaining(bool saved, bool lastIsShutdown, bool lastFinished, JobState lastStepState) =>
        saved && !lastIsShutdown && lastFinished && lastStepState is JobState.Ok or JobState.Warning;

    /// <summary>
    ///     The number of a kept VM now belongs to another machine (other name or type): it is not the one the shutdown stopped. A name that
    ///     Proxmox does not publish yet (the inventory then writes "type-number") proves nothing.
    /// </summary>
    public static bool Replaced(ClusterPowerGuestDto kept, GuestSummary current)
    {
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(current);
        return kept.Type != current.Type || (!Unnamed(kept.Name) && !Unnamed(current.Name) && kept.Name != current.Name);

        bool Unnamed(string name) => name.Length == 0 || name.Equals($"{current.Type}-{current.VmId}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     After the power-up: kept VMs still to be started (stopped, or on a missing node), and how many are running. A VM that no longer exists
    ///     or whose number was taken by another one is neither.
    /// </summary>
    public static (IReadOnlyList<ClusterPowerGuestDto> Left, int Running) AfterStart(IReadOnlyList<ClusterPowerGuestDto> kept, IReadOnlyList<GuestSummary> current)
    {
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(current);
        var found = kept.Select(k => (Kept: k, Now: current.FirstOrDefault(c => c.VmId == k.VmId))).Where(p => p.Now is not null && !Replaced(p.Kept, p.Now)).ToList();
        return ([.. found.Where(p => !p.Now!.IsRunning).Select(p => p.Kept)], found.Count(p => p.Now!.IsRunning));
    }

    /// <summary>
    ///     Reason that prevents the full shutdown, null otherwise: already shut down by the application ("Power back up" first; but a shutdown
    ///     interrupted, or a cluster back without all its VMs, can be shut down: <paramref name="again" />), cluster unreachable, an operation in
    ///     progress (maintenance, shutdown, restart), or wilco running in a VM of the cluster (<paramref name="wilcoGuest" />).
    /// </summary>
    public static string? ShutdownBlocked(bool stoppedByUs, bool again, bool reachable, string? running, string? wilcoGuest)
    {
        if (stoppedByUs && !again)
            return Messages.ClusterPower_AlreadyStopped;
        if (!reachable)
            return Messages.ClusterPower_Unreachable;
        if (running is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_Busy, running);
        return wilcoGuest is null ? null : string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_WilcoInside, wilcoGuest);
    }

    /// <summary>Reason that prevents the restart, null otherwise: nothing was shut down by the application, or an operation is in progress.</summary>
    public static string? StartBlocked(bool stoppedByUs, string? running)
    {
        if (!stoppedByUs)
            return Messages.ClusterPower_NothingToStart;
        return running is null ? null : string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_Busy, running);
    }

    /// <summary>Pause flags that are missing (set by the shutdown, then cleared by it alone on restart).</summary>
    public static IReadOnlyList<string> MissingFlags(IReadOnlyCollection<string> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return [.. CephFlags.Where(f => !set.Contains(f))];
    }

    /// <summary>
    ///     Resume as soon as there is quorum: a node that does not come back blocks neither Ceph nor the VMs, it is reported absent. Nothing
    ///     read: not yet.
    /// </summary>
    public static (bool Done, string Message, IReadOnlyList<string> Absent) QuorumBack(bool? quorate, IReadOnlyCollection<(string Name, bool Online)> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var online = nodes.Count(n => n.Online);
        IReadOnlyList<string> absent = [.. nodes.Where(n => !n.Online).Select(n => n.Name).Order(StringComparer.Ordinal)];
        if (quorate is not true || nodes.Count == 0)
            return (false, string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_QuorumWaitingNodes, online, nodes.Count), absent);
        return (true, absent.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_NodesBack, online, nodes.Count)
            : string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_NodesAbsent, online, nodes.Count, ObjectList.Block(absent)), absent);
    }

    /// <summary>
    ///     OSDs of the nodes that are back (those of absent nodes are not awaited): all running? An OSD that is out ("out": disk dead or destroyed
    ///     before the shutdown; noout keeps the others in) is not awaited. None to wait for: not yet (nothing read).
    /// </summary>
    public static (bool Done, int Up, int Expected) OsdsBack(IEnumerable<(string Host, bool Up, bool In)> osds, IReadOnlyCollection<string> absent)
    {
        ArgumentNullException.ThrowIfNull(osds);
        ArgumentNullException.ThrowIfNull(absent);
        var expected = osds.Where(o => o.In && !absent.Contains(o.Host)).ToList();
        var up = expected.Count(o => o.Up);
        return (expected.Count > 0 && up == expected.Count, up, expected.Count);
    }

    /// <summary>
    ///     Local HA agents (LRM) idle before shutting down the nodes: an "active" agent keeps its watchdog armed (risk of fencing).
    ///     No HA: idle; HA unreadable (null): not yet.
    /// </summary>
    public static (bool Done, string Message) HaIdle(IReadOnlyDictionary<string, string>? lrm)
    {
        if (lrm is null)
            return (false, Messages.ClusterPower_HaUnreadable);
        var active = lrm.Where(l => l.Value == "active").Select(l => l.Key).Order(StringComparer.Ordinal).ToList();
        return active.Count == 0
            ? (true, Messages.ClusterPower_HaIdle)
            : (false, string.Format(CultureInfo.CurrentCulture, Messages.ClusterPower_HaActive, ObjectList.Block(active)));
    }
}
