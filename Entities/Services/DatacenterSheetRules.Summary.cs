using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A point to check of a datacenter page: icon, severity, title, detail, link (null: the Health page).</summary>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Severity">Severity.</param>
/// <param name="Title">Title.</param>
/// <param name="Note">Detail under the title.</param>
/// <param name="Href">Page that handles it.</param>
/// <param name="Key">Alert key (link to it in Health).</param>
/// <param name="Check">Check of the point: "ssh-script" carries "Update" (SSH script dialog) in addition to the link to Health.</param>
public sealed record SheetPoint(string Icon, HealthSeverity Severity, string Title, string? Note, string? Href, string? Key = null, string? Check = null);

/// <summary>Worst state badge of the header: highest severity (null: all good) and text.</summary>
public sealed record SheetWorst(HealthSeverity? Severity, string Text);

/// <summary>Shade of a node tag: neutral (HA master), info (kernel), warning (promised RAM).</summary>
public enum NodeTagTone
{
    Neutral,
    Info,
    Warning
}

/// <summary>Text tag of a node card (cluster diagram).</summary>
public sealed record NodeTag(string Text, string Icon, NodeTagTone Tone);

/// <summary>Ring of a node card: fill and maximum on the ring scale (0..1), value at the center, "max N" below.</summary>
public sealed record SheetRing(double Fraction, double? Peak, string Value, string? PeakText);

/// <summary>State of the last backup of a VM (Backups tab).</summary>
public enum GuestBackupState
{
    Failed,
    None,
    Old,
    Ok
}

/// <summary>A row of the Backups tab: the VM, what the storages say about it, its state.</summary>
public sealed record BackupRow(GuestSummary Guest, GuestBackupStatusDto? Status, GuestBackupState State);

/// <summary>
///     Summary of a datacenter page (pure core, tested): points to check taken from Health (its count), worst state
///     badge, tags and rings of the node cards (IO delay included), labels of the tiles and of HA, rows of the Backups tab.
/// </summary>
public static partial class DatacenterSheetRules
{
    /// <summary>Scale of the IO delay ring: from 0 to 100 %, like any percentage of the application.</summary>
    public const double IoWaitScale = 1;

    /// <summary>Prefix of the Ceph checks of Health ("ceph-osd", "ceph.pg_degraded"…).</summary>
    private const string CephCheckPrefix = "ceph";

    /// <summary>Prefix of the corosync checks of Health (single link, no backup).</summary>
    private const string CorosyncCheckPrefix = "corosync";

    private const string RamAssignedCheck = "node-ram-assigned";
    private const string RebootCheck = "node-reboot";

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>
    ///     Points to check of the datacenter: the count and grouping of Health, the same as its page and the datacenter
    ///     card (<see cref="HealthOverview.Points" />): one point per alert or warning of the datacenter block, alerts first, in
    ///     Health order. Only the title and the icon change for the known families: promised RAM (current ratio,
    ///     <paramref name="ramPromised" />), corosync, Ceph, kernel to restart (the node as detail).
    /// </summary>
    public static IReadOnlyList<SheetPoint> Points(string datacenterId, IEnumerable<HealthFindingDto> findings, IReadOnlyDictionary<string, double> ramPromised)
    {
        var points = new List<SheetPoint>();
        foreach (var finding in HealthOverview.Points(findings))
        {
            var node = finding.Subject ?? "";
            var point = finding switch
            {
                { Check: RamAssignedCheck } => new SheetPoint("bi-memory", finding.Severity,
                    ramPromised.TryGetValue(node, out var ratio) && ratio > 0
                        ? string.Format(_Culture, Messages.DcSheet_RamPromised, WholePercent(ratio))
                        : Messages.DcSheet_RamPromisedUnknown, string.Format(_Culture, Messages.DcSheet_RamPromisedNote, node), finding.Link),
                _ when Starts(finding, CorosyncCheckPrefix) => new SheetPoint("bi-diagram-2", finding.Severity, Messages.DcSheet_Corosync,
                    Messages.DcSheet_CorosyncNote, finding.Link),
                _ when Starts(finding, CephCheckPrefix) => new SheetPoint("bi-database", finding.Severity,
                    finding.Severity == HealthSeverity.Critical ? Messages.DcSheet_CephError : Messages.DcSheet_CephWatch, finding.Title,
                    AppLinks.Ceph(datacenterId)),
                { Check: RebootCheck } => new SheetPoint("bi-clock", finding.Severity, Messages.DcSheet_Kernel, finding.Subject, finding.Link),
                { Check: NodeSshScriptRules.HealthCheck } => new SheetPoint("bi-key", finding.Severity, NodeSshScriptRules.PointTitle(finding.Items.Count),
                    finding.Detail, finding.Link),
                _ => new SheetPoint("bi-exclamation-triangle", finding.Severity, finding.Title, null, finding.Link)
            };
            points.Add(point with { Key = finding.Key, Check = finding.Check });
        }

        return points;
    }

    /// <summary>
    ///     Health information on this datacenter: it is not points to check (<see cref="HealthOverview.Points" />), but Health
    ///     counts it next to the warnings ("13 warnings, 4 information"); the page says it so that both figures agree.
    /// </summary>
    public static int Infos(IEnumerable<HealthFindingDto> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return findings.Count(f => f.Severity == HealthSeverity.Info);
    }

    /// <summary>
    ///     Promised RAM of each flagged node, as Health measured it to raise the point (<see cref="HealthFindingDto.Value" />): the
    ///     datacenter page (point, node tag) says the same figure as Health, never a fresh recomputation under the same alert.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Promised(IEnumerable<HealthFindingDto> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return findings.Where(f => f is { Check: RamAssignedCheck, Subject: not null, Value: > 0 })
            .GroupBy(f => f.Subject!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value!.Value, StringComparer.Ordinal);
    }

    /// <summary>Header badge: "N points to check" (red if one is critical, orange otherwise), "all good" without any point.</summary>
    public static SheetWorst Worst(IReadOnlyList<SheetPoint> points) => points.Count == 0
        ? new SheetWorst(null, Messages.DcSheet_AllGood)
        : new SheetWorst(points.Max(p => p.Severity), Words.N(points.Count, Messages.DcSheet_Point, Messages.DcSheet_Points));

    /// <summary>
    ///     VMs that "Back up the VMs without backup" ticks in the inventory (<see cref="InventoryPresetRules.Missing" />: rule of the
    ///     Health check, nothing for <paramref name="maxAgeDays" /> days).
    /// </summary>
    public static int WithoutBackup(IReadOnlyList<GuestSummary> guests, DatacenterBackupsDto backups, DateTimeOffset now, int maxAgeDays) =>
        InventoryPresetRules.Missing(guests, backups, now, maxAgeDays).Count;

    /// <summary>
    ///     Rows of the Backups tab (VMs excluding templates): failed (last failure of the window after the last backup), without
    ///     backup, old (before the window), successful; in this order, then by name.
    /// </summary>
    public static IReadOnlyList<BackupRow> BackupRows(IEnumerable<GuestSummary> guests, IEnumerable<GuestBackupStatusDto> statuses, DateTimeOffset now,
        TimeSpan window)
    {
        var since = now - window;
        var byId = statuses.GroupBy(s => s.VmId).ToDictionary(g => g.Key, g => g.First());
        return
        [
            .. guests.Where(g => !g.IsTemplate).GroupBy(g => g.VmId).Select(g => g.First()).Select(g =>
                {
                    var status = byId.GetValueOrDefault(g.VmId);
                    var state = status switch
                    {
                        { LastFailure: { } failure } when failure >= since && (status.LastBackup is not { } last || failure > last) => GuestBackupState.Failed,
                        null or { LastBackup: null } => GuestBackupState.None,
                        { LastBackup: { } last } when last < since => GuestBackupState.Old,
                        _ => GuestBackupState.Ok
                    };
                    return new BackupRow(g, status, state);
                })
                .OrderBy(r => r.State).ThenBy(r => r.Guest.Name, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Tags of a node card: HA master, promised RAM (<paramref name="promised" />: node ratio if Health flagged it), kernel
    ///     to restart, maintenance.
    /// </summary>
    public static IReadOnlyList<NodeTag> NodeTags(NodeOverviewDto node, double? promised)
    {
        var tags = new List<NodeTag>();
        if (node.HaMaster)
            tags.Add(new NodeTag(Messages.DcSheet_TagHaMaster, "bi-star-fill", NodeTagTone.Neutral));
        if (promised is > 0 and var ratio)
            tags.Add(new NodeTag(string.Format(_Culture, Messages.DcSheet_TagPromised, WholePercent(ratio)), "bi-memory", NodeTagTone.Warning));
        if (node.RebootRequired)
            tags.Add(new NodeTag(Messages.DcSheet_TagKernel, "bi-clock", NodeTagTone.Info));
        if (node.Summary.Maintenance is not null)
            tags.Add(new NodeTag(Messages.DcSheet_TagMaintenance, "bi-wrench-adjustable", NodeTagTone.Info));
        return tags;
    }

    /// <summary>Shade of a node card: alert when offline, warning with a warning tag, neutral otherwise.</summary>
    public static OverviewTone NodeTone(NodeOverviewDto node, IReadOnlyList<NodeTag> tags) =>
        !node.Summary.Online ? OverviewTone.Alert : tags.Any(t => t.Tone == NodeTagTone.Warning) ? OverviewTone.Warning : OverviewTone.Neutral;

    /// <summary>CPU or RAM ring: integer percentage at the center, "max N" below as soon as the period maximum is read.</summary>
    public static SheetRing Ring(double current, double? peak)
    {
        var fraction = Math.Clamp(current, 0, 1);
        var top = peak is { } p ? Math.Max(Math.Clamp(p, 0, 1), fraction) : (double?)null;
        return new SheetRing(fraction, top, Whole(fraction), top is { } t ? string.Format(_Culture, Messages.DcSheet_RingMax, Whole(t)) : null);
    }

    /// <summary>
    ///     IO delay ring: scale from 0 to <see cref="IoWaitScale" />, value to a tenth of a percent ("0.4"), "—" as long as the node
    ///     status is not read; "max 2.1" as soon as the period maximum is read.
    /// </summary>
    public static SheetRing IoRing(double? current, double? peak)
    {
        var now = current is { } c ? Math.Max(0, c) : (double?)null;
        var top = peak is { } p ? Math.Max(Math.Max(0, p), now ?? 0) : (double?)null;
        return new SheetRing(Math.Clamp((now ?? 0) / IoWaitScale, 0, 1), top is { } t ? Math.Clamp(t / IoWaitScale, 0, 1) : null,
            now is { } n ? Tenth(n) : "—", top is { } m ? string.Format(_Culture, Messages.DcSheet_RingMax, Tenth(m)) : null);
    }

    /// <summary>
    ///     Label of the VM tile: "running", "running · off: old-demo1", "running · 3 off", then templates counted separately
    ///     ("· 2 templates"): running + off + templates = VMs and LXC of the Inventory (same count, <see cref="Pie" />).
    /// </summary>
    public static string RunningLabel(IEnumerable<GuestSummary> guests)
    {
        var list = guests.ToList();
        var stopped = list.Where(g => g is { IsTemplate: false, IsRunning: false }).OrderBy(g => g.Name, StringComparer.Ordinal).ToList();
        var label = stopped.Count switch
        {
            0 => Messages.DcSheet_Running,
            1 => string.Format(_Culture, Messages.DcSheet_RunningOneStopped, stopped[0].Name),
            _ => string.Format(_Culture, Messages.DcSheet_RunningStopped, stopped.Count)
        };
        var templates = list.Count(g => g.IsTemplate);
        return templates == 0 ? label : $"{label} · {Words.N(templates, Messages.Inventory_Total_Template, Messages.Inventory_Total_Templates)}";
    }

    /// <summary>
    ///     VLAN tile of a datacenter page: its VLANs (distinct numbers, those of the VLAN block of the Network report: cards of VMs and
    ///     containers, SDN VNets with their tag) and, among them, the SDN VNets (distinct). The computation is that of the report, not redone:
    ///     only its rows of the datacenter are counted.
    /// </summary>
    public static (int Vlans, int Vnets) VlanFigures(IEnumerable<NetworkVlanDto> vlans, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(vlans);
        var tagged = vlans.Where(v => v.Tag is not null && string.Equals(v.DatacenterId, datacenterId, StringComparison.Ordinal)).ToList();
        return (tagged.Select(v => v.Tag).Distinct().Count(), tagged.Select(v => v.Vnet).OfType<string>().Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    ///     "42 VM · 6 LXC" near the quorum: VMs and LXC containers of the datacenter, excluding templates; with <paramref name="node" />, those
    ///     of this node (badge of its card, Nodes tab). Docker is never in it: it is not an object of the node.
    /// </summary>
    public static (int Vm, int Lxc) GuestCounts(IEnumerable<GuestSummary> guests, string? node = null)
    {
        var real = guests.Where(g => !g.IsTemplate && (node is null || string.Equals(g.Node, node, StringComparison.Ordinal))).ToList();
        return (real.Count(g => g.Type != GuestType.Lxc), real.Count(g => g.Type == GuestType.Lxc));
    }

    /// <summary>
    ///     "See the N objects in the Inventory" of a datacenter or node page: what the filtered Inventory shows by
    ///     default, on the given node or on the whole datacenter: VMs, LXC containers, templates, and the Docker containers filed under their host VM
    ///     (<paramref name="docker" />: number of containers from the last reading of each host, like the Inventory).
    /// </summary>
    public static int InventoryCount(IEnumerable<GuestSummary> guests, IReadOnlyDictionary<(string DatacenterId, int VmId), int>? docker = null, string? node = null) =>
        InventoryParts(guests, docker, node).Total;

    /// <summary>
    ///     What <see cref="InventoryCount" /> counts, by kind (VM, LXC, templates, Docker): the detail of the "See the N objects" link, so that
    ///     its N objects are not taken for the "N VM" of the datacenter card (VMs and CTs excluding templates, without Docker).
    /// </summary>
    public static InventoryCounts InventoryParts(IEnumerable<GuestSummary> guests, IReadOnlyDictionary<(string DatacenterId, int VmId), int>? docker = null, string? node = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var shown = guests.Where(g => node is null || string.Equals(g.Node, node, StringComparison.Ordinal)).ToList();
        return InventoryFigures.Count(shown, _ => null) with { Docker = docker is null ? 0 : shown.Sum(g => docker.GetValueOrDefault((g.DatacenterId, g.VmId))) };
    }

    /// <summary>
    ///     Net Ceph space (tile of the datacenter page): replication deducted from the stored data (raw consumed / data,
    ///     to a tenth, 1 at least), then raw used divided by it. The total is divided by the copies of the pools when they are more: data
    ///     that takes less room than its copies (zeros, compression) does not make the cluster larger. Null if Ceph does not give its
    ///     stored data (nothing to deduce: raw only).
    /// </summary>
    public static CephNetSpace? CephNet(CephCapacityDto capacity)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        if (capacity is not { Total: > 0, Used: > 0, Stored: > 0 })
            return null;
        // The division is done on the exact replication; only the displayed figure is rounded (otherwise "Used (usable)"
        // 197.5 GB next to "Stored data" 199.1 GB).
        var exact = Math.Max(1, (double)capacity.Used / capacity.Stored);
        var replication = Math.Max(1, Math.Round(exact, 1, MidpointRounding.AwayFromZero));
        return new CephNetSpace(replication, (long)Math.Round(capacity.Used / exact), (long)Math.Round(capacity.Total / Math.Max(exact, capacity.Copies ?? 0)));
    }

    /// <summary>
    ///     Local disks of the nodes: used and total of the active non-shared storages (each once) that hold VM or
    ///     CT disks (<c>images</c> or <c>rootdir</c> content); the <c>local</c> storage of ISOs, backups and templates does not count.
    /// </summary>
    public static (long Used, long Total) LocalDisks(IEnumerable<StorageSummary> storages)
    {
        var locals = storages.Where(s => s is { Shared: false, Active: true, Total: > 0 } && HoldsGuestDisks(s))
            .GroupBy(s => $"{s.Node}|{s.Storage}", StringComparer.Ordinal).Select(g => g.First()).ToList();
        return (locals.Sum(s => s.Used), locals.Sum(s => s.Total));
    }

    private static bool HoldsGuestDisks(StorageSummary storage) =>
        storage.Content.Split(',', StringSplitOptions.TrimEntries).Any(c => c is "images" or "rootdir");

    /// <summary>
    ///     HA of the characteristics: "1 rule · 1 resource" (PVE 9: rules); the groups of a PVE 8 first when there are any, the
    ///     rules then only if there are any.
    /// </summary>
    public static string HaText(IEnumerable<HaPlacementDto> placements, int resources)
    {
        var list = placements.ToList();
        var groups = list.Count(p => p.Kind == "group");
        var rules = list.Count - groups;
        var parts = new List<string>();
        if (groups > 0)
            parts.Add(Words.N(groups, Messages.DcSheet_HaGroup, Messages.DcSheet_HaGroups));
        if (groups == 0 || rules > 0)
            parts.Add(Words.N(rules, Messages.DcSheet_HaRule, Messages.DcSheet_HaRules));
        parts.Add(Words.N(resources, Messages.DcSheet_HaResource, Messages.DcSheet_HaResources));
        return string.Join(" · ", parts);
    }

    private static bool Starts(HealthFindingDto finding, string prefix) => finding.Check?.StartsWith(prefix, StringComparison.Ordinal) == true;

    private static string WholePercent(double fraction) => DisplayFormat.WholePercent(fraction, clamp: false);

    private static string Whole(double fraction) => string.Create(_Culture, $"{Math.Round(fraction * 100, MidpointRounding.AwayFromZero):0}");

    private static string Tenth(double fraction) => string.Create(_Culture, $"{fraction * 100:0.0}");
}

/// <summary>Net Ceph space: replication deducted (× 3, × 1.5 with erasure coding), net used and total.</summary>
public sealed record CephNetSpace(double Replication, long Used, long Total);
