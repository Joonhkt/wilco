using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What a node says about itself for the characteristics of the datacenter page; each part null if it was not read.</summary>
/// <param name="Node">Node name.</param>
/// <param name="MemTotal">Node memory (detailed status, otherwise inventory).</param>
/// <param name="Status">Detailed status (processor, versions, boot).</param>
/// <param name="Subscription">Proxmox subscription.</param>
/// <param name="Disks">Physical disks.</param>
/// <param name="PveVersion">Proxmox VE version read with the node list, taken as long as the detailed status is not read.</param>
/// <param name="Kernel">Running kernel read with the node list, taken likewise.</param>
/// <param name="Threads">Logical processors seen by the inventory (maxcpu), taken as long as the detailed status is not read.</param>
public sealed record NodeSpecs(string Node, long MemTotal, NodeStatusDto? Status, NodeSubscriptionDto? Subscription, IReadOnlyList<NodeDiskDto>? Disks,
    string? PveVersion = null, string? Kernel = null, int Threads = 0);

/// <summary>A group of identical values and their number ("3 × 15.6 GB", "paris 2").</summary>
public sealed record SpecCount(string Value, int Count);

/// <summary>Characteristics of all the nodes of a datacenter, added up or grouped (datacenter page).</summary>
public sealed record DatacenterSpecs
{
    public int Nodes { get; init; }

    /// <summary>Physical cores of all nodes (sockets × cores per socket), 0 as long as a status is missing; threads of all (inventory while waiting for the status).</summary>
    public int Cores { get; init; }

    public int Threads { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Proxmox VE versions and running kernels, most recent first (several during an update).</summary>
    public IReadOnlyList<string> PveVersions { get; init; } = [];

    public IReadOnlyList<string> Kernels { get; init; } = [];

    /// <summary>Nodes whose subscription is read, and those that have an active one, with their levels.</summary>
    public int SubscriptionsRead { get; init; }

    public int Subscribed { get; init; }
    public IReadOnlyList<string> Levels { get; init; } = [];

    /// <summary>Physical disks of all nodes whose disks are read.</summary>
    public IReadOnlyList<NodeDiskDto> Disks { get; init; } = [];

    public int DisksRead { get; init; }

    /// <summary>Nodes whose detailed status is read (nothing to show as long as it is 0).</summary>
    public int StatusRead { get; init; }
}

/// <summary>VMs and containers of a datacenter (excluding templates): on, off, VMs, LXC (ring tile).</summary>
public sealed record GuestPie(int Running, int Stopped, int Vms, int Containers)
{
    public int Total => Running + Stopped;

    /// <summary>Templates, counted separately (neither running nor off), like the Inventory.</summary>
    public int Templates { get; init; }
    public double Fraction => Total == 0 ? 0 : (double)Running / Total;
}

/// <summary>"Start all": VMs to start, those among them that will wait for the end of their task, those left aside (migration).</summary>
public sealed record MassStartPlan(IReadOnlyList<GuestSummary> Guests, IReadOnlyList<GuestSummary> Waiting, IReadOnlyList<GuestSummary> LeftOut);

/// <summary>Backups of the night: VMs backed up in the window, VMs whose last attempt in the window failed.</summary>
public sealed record BackupNight(int Done, int Failed, IReadOnlyList<int> FailedIds)
{
    public int Expected => Done + Failed;
}

/// <summary>Pending updates of the datacenter: nodes concerned, packages, new kernel, restart required.</summary>
public sealed record UpdatesSummary(IReadOnlyList<string> Nodes, int Packages, IReadOnlyList<string> KernelNodes, IReadOnlyList<string> RebootNodes);

/// <summary>HA resource ready to display: VM name, attempts (Proxmox default value: 1), shade of its state.</summary>
public sealed record HaResourceView(HaResourceDto Resource, string? Name, int MaxRestart, int MaxRelocate, OverviewTone Tone);

/// <summary>Place of a host in Ceph: CRUSH site and zone, OSDs, monitor, manager (active or standby).</summary>
public sealed record CephPlace(string? Site, string? Zone, int Osds, bool Monitor = false, bool Manager = false);

/// <summary>
///     Datacenter page (pure core, tested): grouped characteristics of the nodes, VM ring, backups of the night,
///     updates, nearest certificate, high availability, place of each host in Ceph, 24 h curves of the hosts.
/// </summary>
public static partial class DatacenterSheetRules
{
    /// <summary>Value of max_restart and max_relocate when the resource does not set them (Proxmox).</summary>
    public const int HaDefaultTries = 1;

    /// <summary>Characteristics of all nodes: cores, threads and memory added up, versions, subscriptions, disks.</summary>
    public static DatacenterSpecs Specs(IEnumerable<NodeSpecs> nodes)
    {
        var list = nodes.ToList();
        var statuses = list.Select(n => n.Status).OfType<NodeStatusDto>().ToList();
        var subscriptions = list.Select(n => n.Subscription).OfType<NodeSubscriptionDto>().ToList();
        var disks = list.Where(n => n.Disks is not null).ToList();
        return new DatacenterSpecs
        {
            Nodes = list.Count,
            // Proxmox cpuinfo.cores: cores PER socket; 0 as long as a node is not read (a partial total would be wrong next to the threads).
            Cores = statuses.Count == list.Count ? statuses.Sum(s => s.Cores * Math.Max(1, s.Sockets)) : 0,
            Threads = list.Sum(n => n.Status is { Threads: > 0 } status ? status.Threads : n.Threads),
            MemTotal = list.Sum(n => n.MemTotal),
            PveVersions = Newest(list.Select(n => n.Status?.PveVersion ?? n.PveVersion)),
            Kernels = Newest(list.Select(n => n.Status?.KernelRelease ?? n.Kernel)),
            SubscriptionsRead = subscriptions.Count,
            Subscribed = subscriptions.Count(s => s.Active),
            Levels = [.. subscriptions.Where(s => s.Active).Select(s => s.Level ?? s.ProductName).OfType<string>().Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)],
            Disks = [.. disks.SelectMany(n => n.Disks!)],
            DisksRead = disks.Count,
            StatusRead = statuses.Count
        };
    }

    /// <summary>
    ///     VMs of the "Bulk actions" (datacenter or node page): stopped ones to start, running ones to shut down; excluding templates and VMs
    ///     busy with a task. A hibernated VM ("suspended" lock) is not busy: starting it resumes it.
    /// </summary>
    public static (IReadOnlyList<GuestSummary> Stopped, IReadOnlyList<GuestSummary> Running) MassPower(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var free = guests.Where(g => !g.IsTemplate && !GuestLockRules.IsBusyLock(g.Lock)).ToList();
        return ([.. free.Where(g => g.Status == GuestStatuses.Stopped)], [.. free.Where(g => g.IsRunning)]);
    }

    /// <summary>
    ///     "Start all" of a datacenter page: all stopped VMs excluding templates, a busy VM included (its
    ///     start waits for the end of its task, in yellow, in the job); except a migrating VM, left aside (it is changing node).
    /// </summary>
    public static MassStartPlan MassStart(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var stopped = guests.Where(g => g is { IsTemplate: false, Status: GuestStatuses.Stopped }).ToList();
        List<GuestSummary> start = [.. stopped.Where(g => g.Lock != MigrateLock)];
        return new MassStartPlan(start, [.. start.Where(g => GuestLockRules.IsBusyLock(g.Lock))], [.. stopped.Where(g => g.Lock == MigrateLock)]);
    }

    /// <summary>Proxmox lock of a VM being migrated.</summary>
    private const string MigrateLock = "migrate";

    /// <summary>VMs and containers excluding templates: on (running) and off (everything else), VMs and LXC.</summary>
    public static GuestPie Pie(IEnumerable<GuestSummary> guests)
    {
        // Same count as the Inventory (InventoryFigures.Count): VMs and LXC excluding templates, templates apart; everything that is not running is off here.
        var counts = InventoryFigures.Count(guests, _ => null);
        return new GuestPie(counts.Running, counts.Vms + counts.Lxc - counts.Running, counts.Vms, counts.Lxc) { Templates = counts.Templates };
    }

    /// <summary>
    ///     Stroke of an SVG ring (stroke-dasharray) for the <paramref name="fraction" /> share of a circle of radius <paramref name="radius" />:
    ///     "filled length, circumference", in invariant culture.
    /// </summary>
    public static string Arc(double fraction, double radius)
    {
        var circumference = 2 * Math.PI * radius;
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(fraction, 0, 1) * circumference:0.##} {circumference:0.##}");
    }

    /// <summary>
    ///     Backups of the night (window <paramref name="window" /> before <paramref name="now" />) of the VMs excluding templates: backed up if its
    ///     last backup is in the window; failed if its last failure is in it and follows its last backup. VMs without an attempt
    ///     in the window (excluded from backups) do not count.
    /// </summary>
    public static BackupNight Backups(IEnumerable<GuestSummary> guests, IEnumerable<GuestBackupStatusDto> statuses, DateTimeOffset now, TimeSpan window)
    {
        var since = now - window;
        var ids = guests.Where(g => !g.IsTemplate).Select(g => g.VmId).ToHashSet();
        var mine = statuses.Where(s => ids.Contains(s.VmId)).GroupBy(s => s.VmId).Select(g => g.First()).ToList();
        var failed = mine.Where(s => s.LastFailure is { } failure && failure >= since && (s.LastBackup is not { } last || failure > last))
            .Select(s => s.VmId).Order().ToList();
        var done = mine.Count(s => s.LastBackup is { } last && last >= since && !failed.Contains(s.VmId));
        return new BackupNight(done, failed.Count, failed);
    }

    /// <summary>Pending updates of the nodes: those that have some, the packages, those waiting for a kernel or a restart.</summary>
    public static UpdatesSummary Updates(IEnumerable<NodeOverviewDto> nodes)
    {
        var list = nodes.OrderBy(n => NaturalKey(n.Summary.Name), StringComparer.Ordinal).ToList();
        return new UpdatesSummary(
            [.. list.Where(n => n.PendingUpdates > 0).Select(n => n.Summary.Name)],
            list.Sum(n => n.PendingUpdates ?? 0),
            [.. list.Where(n => n.KernelUpdatePending).Select(n => n.Summary.Name)],
            [.. list.Where(n => n.RebootRequired).Select(n => n.Summary.Name)]);
    }

    /// <summary>
    ///     Proxmox VE version of the header: that of the nodes ("9.0.11", or "9.0.10 to 9.0.11" when they differ), otherwise that of the
    ///     entry node (<paramref name="fallback" />); null if none is known.
    /// </summary>
    public static string? PveVersions(IEnumerable<string?> nodeVersions, string? fallback)
    {
        static Version Key(string v) => Version.TryParse(v.Split('-')[0], out var parsed) ? parsed : new Version(0, 0);
        var known = nodeVersions.OfType<string>().Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(Key).ToList();
        return known.Count switch
        {
            0 => fallback,
            1 => known[0],
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_PveVersionRange, known[0], known[^1])
        };
    }

    /// <summary>
    ///     HA resources ready to display, by VMID: VM name, attempts (1 if not set), shade (in error, moving, started,
    ///     stopped).
    /// </summary>
    public static IReadOnlyList<HaResourceView> HaResources(IEnumerable<HaResourceDto> resources, IReadOnlyDictionary<int, string> names) =>
    [
        .. resources.OrderBy(r => r.VmId).ThenBy(r => r.Sid, StringComparer.Ordinal).Select(r => new HaResourceView(r, names.GetValueOrDefault(r.VmId),
            r.MaxRestart ?? HaDefaultTries, r.MaxRelocate ?? HaDefaultTries, HaTone(r)))
    ];

    /// <summary>Shade of an HA resource: in error (error, fence, recovery), stopped (neutral), started (good), moving otherwise.</summary>
    public static OverviewTone HaTone(HaResourceDto resource) => resource switch
    {
        { CrmState: "error" or "fence" or "recovery" } => OverviewTone.Alert,
        { State: "stopped" or "disabled" or "ignored" } => OverviewTone.Neutral,
        { CrmState: null or "started" } => OverviewTone.Ok,
        _ => OverviewTone.Warning
    };

    /// <summary>
    ///     Alerts of the latest Health report that target this node in the datacenter block, most severe first. Pending
    ///     packages are dropped when the card already carries the count read live (<paramref name="livePending" />): the report keeps an older figure.
    /// </summary>
    public static IReadOnlyList<HealthFindingDto> NodeAlerts(HealthReportDto? report, string datacenterId, string node, bool livePending = false) =>
    [
        .. (report?.Sections.FirstOrDefault(s => s.Kind == HealthSectionKind.Datacenter && s.Id == datacenterId)?.Findings ?? [])
            .Where(f => f.Subject == node && f.Severity is HealthSeverity.Critical or HealthSeverity.Warning && !(livePending && f.Check == "node-updates"))
            .OrderBy(f => f.Severity == HealthSeverity.Critical ? 0 : 1)
    ];

    /// <summary>Place of a host in Ceph (site, zone, OSD); null if Ceph is not read or does not know the host.</summary>
    public static CephPlace? Place(CephOverviewDto? ceph, string node)
    {
        if (ceph is null)
            return null;
        var host = ceph.Hosts.FirstOrDefault(h => h.Name == node);
        var monitor = ceph.Monitors.Any(m => m.Name == node);
        var manager = ceph.Managers.Active == node || ceph.Managers.Standbys.Contains(node, StringComparer.Ordinal);
        return host is null && !monitor && !manager ? null : new CephPlace(host?.Site, host?.Zone, host?.Osds.Count ?? 0, monitor, manager);
    }

    /// <summary>Ceph sites of the hosts and their number of hosts ("paris 2 · lyon 1"), most populated first; empty without a declared site.</summary>
    public static IReadOnlyList<SpecCount> CephSites(CephOverviewDto ceph) => Counted(ceph.Hosts.Select(h => h.Site).OfType<string>());

    /// <summary>Grouped values, most numerous first then in natural order.</summary>
    private static IReadOnlyList<SpecCount> Counted(IEnumerable<string> values) =>
    [
        .. values.GroupBy(v => v, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => NaturalKey(g.Key), StringComparer.Ordinal)
            .Select(g => new SpecCount(g.Key, g.Count()))
    ];

    /// <summary>Distinct versions, most recent first (natural order: 9.10 after 9.2).</summary>
    private static IReadOnlyList<string> Newest(IEnumerable<string?> values) =>
        [.. values.OfType<string>().Where(v => v.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(NaturalKey, StringComparer.Ordinal)];

    private static string NaturalKey(string value) => DigitsRegex().Replace(value.ToLowerInvariant(), m => m.Value.PadLeft(10, '0'));

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();
}
