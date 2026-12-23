using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>VMs and containers of a maintenance: proposed shutdowns, VMs that cannot migrate, targets, HA (pure core).</summary>
public static partial class MaintenancePlanner
{
    /// <summary>
    ///     Not enough room: running VMs to shut down during the maintenance so that the others fit under the threshold (<see cref="LoadFits" />),
    ///     the largest first (as few VMs as possible); empty if everything fits, all of them if even without them nothing would fit.
    /// </summary>
    /// <param name="nodes">RAM of the nodes (a node that receives nothing: offline).</param>
    /// <param name="node">Node under maintenance.</param>
    /// <param name="moving">Running VMs that would leave: identifier and RAM (<see cref="ArrivalMemory" />).</param>
    /// <param name="reservePercent">Share of RAM kept free on each target.</param>
    public static IReadOnlyList<int> SuggestShutdown(IReadOnlyList<MaintenanceNodeLoad> nodes, string node, IEnumerable<(int VmId, long Memory)> moving,
        int reservePercent)
    {
        var queue = moving.OrderByDescending(m => m.Memory).ThenBy(m => m.VmId).ToList();
        var needed = queue.Sum(m => m.Memory);
        var (_, _, available) = LoadFits(nodes, node, needed, reservePercent);
        var chosen = new List<int>();
        foreach (var vm in queue)
        {
            if (needed <= available)
                break;
            chosen.Add(vm.VmId);
            needed -= vm.Memory;
        }

        return chosen;
    }

    /// <summary>
    ///     Other online nodes whose RAM is unknown (online, total RAM at 0: unreadable statistics, Sys.Audit permission): the room they
    ///     offer cannot be verified, <see cref="LoadFits" /> does not count it. By name.
    /// </summary>
    public static IReadOnlyList<string> UnknownTargets(IEnumerable<MaintenanceNodeLoad> nodes, string node) =>
        nodes.Where(n => n is { Online: true, MemTotal: <= 0 } && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    ///     VMs that cannot leave the node, named without their reason (the reason is written only once, in the VM line of the
    ///     table): at most <paramref name="maxNames" /> names, then "+ n others" (never "…", the table shows them all): "vm-db-a, vm-db-b, vm-sec-a + 46 others".
    /// </summary>
    public static string StuckNames(IEnumerable<string> names, int maxNames)
    {
        var all = names.ToList();
        var limit = Math.Max(1, maxNames);
        var shown = string.Join(", ", all.Take(limit));
        return all.Count > limit ? shown + string.Format(CultureInfo.CurrentCulture, all.Count - limit == 1 ? Messages.Maintenance_Check_StuckMoreOne : Messages.Maintenance_Check_StuckMore, all.Count - limit) : shown;
    }

    /// <summary>
    ///     Host resource of a VM, readable, as Health states it ("PCI hostpci0", "USB usb0", "serial port serial0"); the Proxmox
    ///     identifier stays in it. An unknown key (or a Proxmox error message) is returned as is.
    /// </summary>
    public static string LocalResourceLabel(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var kind = key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        var numbered = kind.Length < key.Length;
        var format = (kind, numbered) switch
        {
            ("hostpci", true) => Messages.N3_Local_Pci,
            ("usb", true) or ("hostusb", false) => Messages.N3_Local_Usb,
            ("serial", true) => Messages.N3_Local_Serial,
            ("parallel", true) => Messages.N3_Local_Parallel,
            ("ivshmem", false) => Messages.N3_Local_SharedMemory,
            ("virtiofs", true) => Messages.N3_Local_SharedFolder,
            ("dev", true) => Messages.N3_Local_Device,
            _ => null
        };
        return format is null ? key : string.Format(CultureInfo.CurrentCulture, format, key);
    }

    /// <summary><see cref="LocalResourceLabel" /> of each resource, separated by a comma.</summary>
    public static string LocalResourceLabels(IEnumerable<string> keys) => string.Join(", ", keys.Select(LocalResourceLabel));

    /// <summary>
    ///     Reason for a VM that does not leave, never empty (the person must know why it cannot migrate): that of the plan if there is one,
    ///     otherwise the raw constraints read from Proxmox (local resources, snapshots, lock, local disks), otherwise "no reason given".
    /// </summary>
    public static string ReasonOrRaw(string? reason, IReadOnlyCollection<string> localResources, IReadOnlyCollection<string> localStorages, bool locked,
        IReadOnlyCollection<string> snapshots)
    {
        ArgumentNullException.ThrowIfNull(localResources);
        ArgumentNullException.ThrowIfNull(localStorages);
        ArgumentNullException.ThrowIfNull(snapshots);
        return !string.IsNullOrWhiteSpace(reason) ? reason.Trim()
            : localResources.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Migration_LocalResources, ObjectList.Block(LocalResourceLabels(localResources)))
            : snapshots.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Tool_Evacuate_Snapshots, ObjectList.Block(snapshots))
            : locked ? Messages.Maintenance_Reason_Locked
            : localStorages.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Reason_LocalDisk, ObjectList.Block(localStorages))
            : Messages.Maintenance_Reason_Unknown;
    }

    /// <summary>
    ///     VMs that cannot leave the node, grouped by reason, one sentence per reason, all the names (never cut):
    ///     "Local resources attached (hostpci0): vm-gpu1, sql-ext1; Snapshot on a local disk (vm-100): vm-setup1".
    ///     An empty reason becomes "no reason given"; the order is that of the first VM of each reason.
    /// </summary>
    public static string StuckByReason(IEnumerable<(string Name, string? Reason)> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var groups = new List<(string Reason, List<string> Names)>();
        foreach (var (name, raw) in guests)
        {
            var reason = string.IsNullOrWhiteSpace(raw) ? Messages.Maintenance_Reason_Unknown : raw.Trim().TrimEnd('.');
            var group = groups.FindIndex(g => string.Equals(g.Reason, reason, StringComparison.Ordinal));
            if (group < 0)
                groups.Add((reason, [name]));
            else
                groups[group].Names.Add(name);
        }

        return string.Join(ObjectList.Separator, groups.Select(g => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Check_StuckGroup, g.Reason, ObjectList.Block(g.Names))));
    }

    /// <summary>
    ///     VMs that HA maintenance will move although the plan leaves them (room, excluded hosts): under HA (neither "ignored" nor "error"), not
    ///     migratable by the plan, and the node goes into HA maintenance during the maintenance (not already in maintenance). HA does not follow the
    ///     hosts excluded from the plan. A VM that cannot migrate anywhere (snapshot on a local disk): HA would fail too, it stays.
    /// </summary>
    public static bool HaMoves(string? haState, bool migratable, MaintenanceOperations operations, bool haMaintenanceAlready, bool blocked = false) =>
        haState is not (null or "ignored" or "error") && !migratable && !blocked && operations.HasFlag(MaintenanceOperations.HaMaintenance)
        && !haMaintenanceAlready;

    /// <summary>
    ///     HA cannot move it either: snapshot on a local disk, or local ISO mounted without "Remove the
    ///     CD"; the VM then remains offered in the wizard ("Remove the CD then migrate"), never left to an HA that would fail in the middle of the job.
    /// </summary>
    public static bool HaBlocked(int snapshots, IReadOnlyCollection<string> localCds, bool ejectChosen) =>
        snapshots > 0 || MaintenanceBlockerRules.CdBlocks(localCds, ejectChosen);

    /// <summary>
    ///     VMs already shut down by a maintenance of the node (this pass, or noted in maintenance_shutdowns) and still stopped, once each
    ///     (the resume counts them too).
    /// </summary>
    public static IReadOnlyDictionary<int, string> AlreadyShutDown(IEnumerable<(int VmId, string Name)> noted, IReadOnlySet<int> stopped)
    {
        ArgumentNullException.ThrowIfNull(noted);
        ArgumentNullException.ThrowIfNull(stopped);
        var result = new Dictionary<int, string>();
        foreach (var (vmId, name) in noted.Where(n => stopped.Contains(n.VmId)))
            result.TryAdd(vmId, name);
        return result;
    }

    /// <summary>"web (101), db (102)": VMs that this pass will shut down, then those already off, without duplicates, by VM number.</summary>
    public static IReadOnlyList<string> ShutDownNames(IEnumerable<(int VmId, string Name)> willStop, IReadOnlyDictionary<int, string> already)
    {
        ArgumentNullException.ThrowIfNull(willStop);
        ArgumentNullException.ThrowIfNull(already);
        var all = new SortedDictionary<int, string>(already.ToDictionary(v => v.Key, v => v.Value));
        foreach (var (vmId, name) in willStop)
            all[vmId] = name;
        return [.. all.Select(v => $"{v.Value} ({v.Key})")];
    }

    /// <summary>
    ///     "Why?" of a VM that does not leave, one line, its name first: for lack of room, in plain words (the plan places the
    ///     largest first and fills each node up to the threshold, the "free" room of a node at each VM's turn is only a remainder), and
    ///     the host that would take it by going past the reserve; otherwise its reason (local disk, CD, snapshot, lock…).
    /// </summary>
    public static string WhyLine(string name, bool noRoom, long need, int ceilingPercent, string? beyondReserve, string? reason) =>
        Words.Labeled(name, noRoom
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Why_Full, DisplayFormat.Amount(need), ceilingPercent)
              + (string.IsNullOrEmpty(beyondReserve) ? "" : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Why_BeyondReserve, beyondReserve))
            : string.IsNullOrWhiteSpace(reason) ? Messages.Tool_Item_StaysPut : reason);

    /// <summary>
    ///     A check in one sentence for the job log (text only): the message, then the why of each VM, otherwise their names.
    /// </summary>
    public static string CheckText(MaintenanceCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.Details.Count > 0 ? $"{check.Message} {string.Join(Words.Semicolon, check.Details)}."
            : check.Guests.Count > 0 ? $"{check.Message} {string.Join(", ", check.Guests)}."
            : check.Message;
    }

    /// <summary>
    ///     "Load" check: when the RAM to move and the free room are displayed alike ("335.2 GB … 335.2 GB free"), the
    ///     plan fills the other nodes up to the threshold: the sentence says what will remain; empty otherwise.
    /// </summary>
    public static string LoadMargin(long needed, long available) =>
        needed <= available && needed > 0 && DisplayFormat.Bytes(needed) == DisplayFormat.Bytes(available)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Check_LoadMargin, DisplayFormat.Bytes(available - needed))
            : "";

    /// <summary>
    ///     Running VMs that the "Load" check says stay on the node: neither migrated, nor shut down by choice (the table shows it "off"),
    ///     nor moved by HA maintenance (the table shows it "moved by HA").
    /// </summary>
    public static bool StaysRunningOnNode(bool running, bool leaves, bool chosenToStop, bool haMoved) => running && !leaves && !chosenToStop && !haMoved;

    /// <summary>
    ///     RAM that a running VM adds to its target, counted as the evacuation plan counts it: its footprint on the host
    ///     (<see cref="GuestHostMemoryRules" />), not the used RAM as seen from the guest.
    /// </summary>
    public static long ArrivalMemory(long memUsed, long memConfigured, bool container = false) =>
        GuestHostMemoryRules.Footprint(true, memUsed, memConfigured, container: container);

    /// <summary>
    ///     Bring back: VMs that return to the node and RAM they add to it (<see cref="ArrivalMemory" />, that of running VMs
    ///     only); a VM left where it is does not come back and adds nothing.
    /// </summary>
    public static (int Arriving, long MemAdded) ReturnLoad(IEnumerable<(long Memory, bool Running, bool Stays)> returning)
    {
        var coming = returning.Where(r => !r.Stays).ToList();
        return (coming.Count, coming.Where(r => r.Running).Sum(r => r.Memory));
    }

    /// <summary>
    ///     Nodes that receive VMs during the evacuation ("Where the VMs go" diagram): VMs and containers already there (excluding templates), running
    ///     and stopped, arriving VMs, used RAM and RAM added by the running VMs arriving (<see cref="ArrivalMemory" />: the basis
    ///     of the evacuation plan, otherwise the diagram would show a target beyond the threshold that the plan respects). By name; a node that
    ///     receives nothing is not in it.
    /// </summary>
    /// <param name="node">Evacuated node.</param>
    /// <param name="nodes">RAM of the datacenter nodes.</param>
    /// <param name="guests">VMs and containers of the datacenter.</param>
    /// <param name="arrivals">VMs that leave: target node, RAM (<see cref="ArrivalMemory" />), running.</param>
    /// <param name="excluded">
    ///     Nodes excluded from the plan by the person: listed anyway, online and in their place, marked "excluded" and without arriving
    ///     VMs, so that a click puts them back.
    /// </param>
    /// <param name="idle">
    ///     Nodes that could receive but receive nothing while VMs remain for lack of room (without them, the full host
    ///     would not appear): listed greyed out, "receives nothing", with their RAM.
    /// </param>
    /// <param name="idleReason">Reason for a host that receives nothing (<see cref="IdleReasons" />).</param>
    public static IReadOnlyList<MaintenanceTargetDto> Targets(string node, IEnumerable<MaintenanceNodeLoad> nodes, IEnumerable<GuestSummary> guests,
        IEnumerable<(string Target, long Memory, bool Running)> arrivals, IEnumerable<string>? excluded = null, IEnumerable<string>? idle = null,
        Func<string, string>? idleReason = null)
    {
        var loads = nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
        var present = guests.Where(g => !g.IsTemplate && g.Node != node).ToLookup(g => g.Node, StringComparer.Ordinal);
        var left = (excluded ?? []).Where(n => n != node && loads.GetValueOrDefault(n) is { Online: true }).ToHashSet(StringComparer.Ordinal);
        var moving = arrivals.Where(a => a.Target != node && !left.Contains(a.Target)).ToLookup(a => a.Target, StringComparer.Ordinal);
        var waiting = (idle ?? []).Where(n => n != node && !left.Contains(n) && !moving.Contains(n) && loads.GetValueOrDefault(n) is { Online: true })
            .ToHashSet(StringComparer.Ordinal);
        return moving.Select(g => g.Key).Concat(left).Concat(waiting).Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(name =>
            {
                var load = loads.GetValueOrDefault(name);
                return new MaintenanceTargetDto
                {
                    Node = name,
                    Running = present[name].Count(x => x.IsRunning),
                    Stopped = present[name].Count(x => !x.IsRunning),
                    Arriving = moving[name].Count(),
                    MemUsed = load?.MemUsed ?? 0,
                    MemAdded = moving[name].Where(a => a.Running).Sum(a => a.Memory),
                    MemTotal = load?.MemTotal ?? 0,
                    Excluded = left.Contains(name),
                    Idle = waiting.Contains(name),
                    IdleReason = waiting.Contains(name) ? idleReason?.Invoke(name) : null
                };
            })
            .ToList();
    }

    /// <summary>
    ///     Reason for a host that receives nothing: that of the evacuation (in maintenance, refused by Proxmox for every VM), otherwise room
    ///     (VMs remain for lack of room), otherwise a host with more free room was chosen.
    /// </summary>
    public static Func<string, string> IdleReasons(IReadOnlyDictionary<string, string>? refusals, bool guestsStuck) =>
        node => refusals?.GetValueOrDefault(node) ?? (guestsStuck ? Messages.Maintenance_Target_NoRoom : Messages.Maintenance_Target_Fuller);
}
