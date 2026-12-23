using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>HA level of a VM of the inventory: gray, green or red shield (and red edge on its row).</summary>
public enum HaLevel
{
    /// <summary>Managed by HA but not started by it (stopped, disabled, ignored…).</summary>
    Off,

    /// <summary>Started by HA (started).</summary>
    Ok,

    /// <summary>The CRM reports it in error, fenced (fence) or in recovery (recovery).</summary>
    Error
}

/// <summary>Key figures of a datacenter in the inventory (tiles clickable as filters).</summary>
public sealed record InventoryCounts
{
    /// <summary>VMs, LXC, templates and Docker displayed: the sum of the four, like the list and the badge of the tab.</summary>
    public int Total => Vms + Lxc + Docker + Templates;

    /// <summary>QEMU VMs, excluding templates.</summary>
    public int Vms { get; init; }

    /// <summary>LXC containers, excluding templates.</summary>
    public int Lxc { get; init; }

    /// <summary>Docker containers (added by the inventory, which reads them separately).</summary>
    public int Docker { get; init; }

    public int Running { get; init; }
    public int Stopped { get; init; }
    public int Paused { get; init; }

    /// <summary>Running VMs with a pending config change ("pending config" tile, shown only if there are any).</summary>
    public int PendingConfig { get; init; }

    /// <summary>Managed by HA, whatever their HA state.</summary>
    public int Ha { get; init; }

    /// <summary>Managed by HA and in error (a part of <see cref="Ha" />).</summary>
    public int HaError { get; init; }

    /// <summary>Templates: outside the VMs and LXC, but in the total when the Templates box shows them.</summary>
    public int Templates { get; init; }
}

/// <summary>
///     Core of the VM inventory: key figures, tiles that filter on a single value, HA level and compact labels (tooltip of
///     the status icon, summary of a node header).
/// </summary>
public static class InventoryFigures
{
    /// <summary>Statuses of /cluster/resources counted by the tiles.</summary>
    public const string Running = GuestStatuses.Running;

    public const string Stopped = GuestStatuses.Stopped;
    public const string Paused = GuestStatuses.Paused;

    /// <summary>Status of a VM on an unreachable node: Proxmox no longer knows anything about it.</summary>
    public const string Unknown = GuestStatuses.Unknown;

    /// <summary>Value of the "Status: Pending config" filter (and of its tile): running VM with a pending config change.</summary>
    public const string PendingConfig = "config-en-attente";

    /// <summary>Value of the "Status: Without QEMU agent" filter: VMs whose agent option is disabled.</summary>
    public const string AgentOff = "sans-agent";

    /// <summary>Value of the "Status: Silent QEMU agent" filter: running VM, option enabled, agent not answering.</summary>
    public const string AgentSilent = "agent-muet";

    /// <summary>Value of the "Status: Recently restarted" filter: VM running for less than N hours.</summary>
    public const string RecentlyRestarted = "redemarree";

    /// <summary>Value of the "Status: Evacuated" filter (and of its tile): VM moved off its node by a maintenance and not brought back yet.</summary>
    public const string Evacuated = "evacuee";

    /// <summary>Running VM whose uptime is under the threshold (in hours): it restarted recently. A zero or negative threshold selects nothing.</summary>
    public static bool IsRecentlyRestarted(GuestSummary guest, int hours)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return hours > 0 && guest.IsRunning && !guest.IsTemplate && guest.UptimeSeconds is > 0 && guest.UptimeSeconds < hours * 3600L;
    }

    /// <summary>
    ///     Values of the status filter for a VM: its status, and "pending config" if it has any. A template has no status ("stopped" in
    ///     Proxmox, but the tile counts it apart): it is found by its "Template" type.
    /// </summary>
    public static IEnumerable<string> StatusValues(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (guest.IsTemplate)
            return guest.HasPendingConfig ? [PendingConfig] : [];
        return guest.HasPendingConfig ? [guest.Status, PendingConfig] : [guest.Status];
    }

    /// <summary>
    ///     Values of the status filter, with the missing agent read by the Network report (<see cref="GuestAgentRules.Gap" />): "without agent"
    ///     for a QEMU VM, "agent silent" only if it is still running; a container has no QEMU agent.
    /// </summary>
    public static IEnumerable<string> StatusValues(GuestSummary guest, string? agentGap, int restartedHours = 0)
    {
        ArgumentNullException.ThrowIfNull(guest);
        var values = IsRecentlyRestarted(guest, restartedHours) ? [.. StatusValues(guest), RecentlyRestarted] : StatusValues(guest);
        var gap = guest.Type != GuestType.Qemu ? null
            : agentGap == AgentOff ? AgentOff
            : agentGap == AgentSilent && guest.IsRunning ? AgentSilent
            : null;
        return gap is null ? values : [.. values, gap];
    }

    /// <summary>HA level of a resource: the CRM state prevails (error, fence, recovery), otherwise started is green, the rest gray.</summary>
    public static HaLevel Level(string state, string? crmState) =>
        crmState is "error" or "fence" or "recovery" ? HaLevel.Error : state == "started" ? HaLevel.Ok : HaLevel.Off;

    /// <summary>
    ///     Key figures of the given VMs, templates apart (neither VMs nor stopped: like the Datacenters page); <paramref name="haLevel" /> returns
    ///     null for a VM outside HA.
    /// </summary>
    public static InventoryCounts Count(IEnumerable<GuestSummary> guests, Func<GuestSummary, HaLevel?> haLevel)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(haLevel);
        int vms = 0, lxc = 0, running = 0, stopped = 0, paused = 0, ha = 0, haError = 0, templates = 0, pending = 0;
        foreach (var guest in guests)
        {
            if (guest.IsTemplate)
            {
                templates++;
                continue;
            }

            if (guest.Type == GuestType.Lxc)
                lxc++;
            else
                vms++;
            switch (guest.Status)
            {
                case Running:
                    running++;
                    break;
                case Stopped:
                    stopped++;
                    break;
                case Paused:
                    paused++;
                    break;
            }

            if (guest.HasPendingConfig)
                pending++;
            if (haLevel(guest) is not { } level)
                continue;
            ha++;
            if (level == HaLevel.Error)
                haError++;
        }

        return new InventoryCounts
        {
            Vms = vms, Lxc = lxc, Running = running, Stopped = stopped, Paused = paused, Ha = ha, HaError = haError, Templates = templates,
            PendingConfig = pending
        };
    }

    /// <summary>
    ///     Figures of the tiles: each one follows all the set filters, except its own. The total and its terms follow everything (like the
    ///     "All" badge); the status tiles, everything except the status; the HA tile, everything except HA (a click on a tile does not empty the
    ///     others of their own value).
    /// </summary>
    /// <param name="all">Counted with all the filters.</param>
    /// <param name="exceptStatus">Counted without the status filter.</param>
    /// <param name="exceptHa">Counted without the HA filter.</param>
    public static InventoryCounts ForTiles(InventoryCounts all, InventoryCounts exceptStatus, InventoryCounts exceptHa)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(exceptStatus);
        ArgumentNullException.ThrowIfNull(exceptHa);
        return all with
        {
            Running = exceptStatus.Running, Stopped = exceptStatus.Stopped, Paused = exceptStatus.Paused, PendingConfig = exceptStatus.PendingConfig,
            Ha = exceptHa.Ha, HaError = exceptHa.HaError
        };
    }

    /// <summary>
    ///     True when a set status filter is not that of a tile ("Recently restarted", "Without QEMU agent", "Silent QEMU agent",
    ///     "Deleted"…): no tile carries it, so all the tiles count the filtered list ("17 in total" does not go with "21
    ///     running"). A tile filter alone (running, stopped, paused, pending config, evacuated) keeps the other tiles counted (F6).
    /// </summary>
    public static bool TilesFollowStatusFilter(IEnumerable<string> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return statuses.Any(s => s is not (Running or Stopped or Paused or PendingConfig or Evacuated));
    }

    /// <summary>
    ///     Like <see cref="ForTiles(InventoryCounts, InventoryCounts, InventoryCounts)" />, but if the status filter is not that of a
    ///     tile (<see cref="TilesFollowStatusFilter" />), the status tiles also count the filtered list.
    /// </summary>
    public static InventoryCounts ForTiles(InventoryCounts all, InventoryCounts exceptStatus, InventoryCounts exceptHa, IEnumerable<string> statuses) =>
        ForTiles(all, TilesFollowStatusFilter(statuses) ? all : exceptStatus, exceptHa);

    /// <summary>
    ///     Label of the total tile: "12 VM · 2 templates · 3 LXC · 5 Docker containers", in the order of the type boxes and with their
    ///     words, each term at 0 omitted ("0" when there is nothing); the sum of the terms is the number of the tile. Non-breaking
    ///     space between a number and its word, and before each "·": the line only breaks after a dot, never on a lone "·"
    ///     at the end of a line.
    /// </summary>
    public static string TotalLabel(InventoryCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        // Without "in total": the visible text of the tile no longer has these words, neither do its accessible name nor the link tooltip.
        List<string> parts = [];
        if (counts.Vms > 0)
            parts.Add(Term(counts.Vms, Messages.Inventory_Total_Vm, Messages.Inventory_Total_Vm));
        if (counts.Templates > 0)
            parts.Add(Term(counts.Templates, Messages.Inventory_Total_Template, Messages.Inventory_Total_Templates));
        if (counts.Lxc > 0)
            parts.Add(Term(counts.Lxc, Messages.Inventory_Total_Lxc, Messages.Inventory_Total_Lxc));
        if (counts.Docker > 0)
            parts.Add(Term(counts.Docker, Messages.Inventory_Total_Container, Messages.Inventory_Total_Containers));
        return parts.Count == 0 ? 0.ToString(CultureInfo.CurrentCulture) : string.Join("\u00A0· ", parts);
    }

    /// <summary>
    ///     Detail of the "total" tile of the Inventory, without "in total": one number per type present, in the order VM, templates, LXC,
    ///     Docker; <c>Text</c> ("24 VM", with its number) serves as the accessibility label, the type icon is chosen by the page.
    /// </summary>
    public static IReadOnlyList<(InventoryType Kind, int Count, string Text)> TotalParts(InventoryCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        List<(InventoryType, int, string)> parts = [];
        if (counts.Vms > 0)
            parts.Add((InventoryType.Vm, counts.Vms, Words.N(counts.Vms, Messages.Inventory_Total_Vm, Messages.Inventory_Total_Vm)));
        if (counts.Templates > 0)
            parts.Add((InventoryType.Templates, counts.Templates, Words.N(counts.Templates, Messages.Inventory_Total_Template, Messages.Inventory_Total_Templates)));
        if (counts.Lxc > 0)
            parts.Add((InventoryType.Lxc, counts.Lxc, Words.N(counts.Lxc, Messages.Inventory_Total_Lxc, Messages.Inventory_Total_Lxc)));
        if (counts.Docker > 0)
            parts.Add((InventoryType.Docker, counts.Docker, Words.N(counts.Docker, Messages.Inventory_Total_Container, Messages.Inventory_Total_Containers)));
        return parts;
    }

    /// <summary>
    ///     A single way of counting the machines of a node or of a datacenter: "11 VMs and CTs" (VMs and LXC containers, templates
    ///     excluded: they are told apart), the same on the node page, "Remove a node" and the maintenance wizard.
    /// </summary>
    public static string GuestsText(int guests) => string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Guests_Text, guests);

    /// <summary>Machines of a list, templates excluded (the basis of <see cref="GuestsText" />).</summary>
    public static int GuestsCount(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count(g => !g.IsTemplate);
    }

    private static string Term(int count, string singular, string plural) => Words.N(count, singular, plural).Replace(' ', '\u00A0');

    /// <summary>The tile of this value is pressed: the filter only keeps that value.</summary>
    public static bool IsOnly<TValue>(IReadOnlySet<TValue> selected, TValue value) where TValue : notnull
    {
        ArgumentNullException.ThrowIfNull(selected);
        return selected.Count == 1 && selected.Contains(value);
    }

    /// <summary>
    ///     Click on a tile: the filter now only keeps its value; a second click (tile already pressed) empties it, that is "no
    ///     filter" (rule of <see cref="SelectionRules" />).
    /// </summary>
    public static IReadOnlySet<TValue> ToggleOnly<TValue>(IReadOnlySet<TValue> selected, TValue value) where TValue : notnull =>
        IsOnly(selected, value) ? new HashSet<TValue>() : new HashSet<TValue> { value };

    /// <summary>
    ///     Tooltip of the status icon of a VM: "Running · 37 d 4 h", "Stopped", with the current Proxmox lock ("· backup
    ///     lock"). An unknown status stays as Proxmox gives it.
    /// </summary>
    public static string StatusLabel(string status, long uptimeSeconds, string? lockName)
    {
        var label = status switch
        {
            Running or Stopped or Paused or GuestStatuses.Suspended => OperationCatalog.Capitalized(GuestFacts.StatusLabel(status)),
            Unknown => Messages.Inventory_Status_Unknown,
            _ => status
        };
        if (status == Running && uptimeSeconds > 0)
            label = string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Status_Uptime, label, DisplayFormat.Uptime(uptimeSeconds));
        return string.IsNullOrWhiteSpace(lockName) ? label : string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Status_Lock, label, lockName);
    }

    /// <summary>Size read (RAM, disk); "—" when Proxmox does not give it (VM of an unreachable node), never "0 B".</summary>
    public static string Size(long bytes) => bytes > 0 ? DisplayFormat.Bytes(bytes) : "—";

    /// <summary>Number of vCPUs; "—" when Proxmox does not give it (VM of an unreachable node).</summary>
    public static string Cores(int cores) => cores > 0 ? cores.ToString(CultureInfo.CurrentCulture) : "—";

    /// <summary>Tooltip of a node counter ("7/8"): "7 running / 8 VM · 4 under HA", without HA when none is.</summary>
    public static string NodeSummary(int total, int running, int ha) => ha > 0
        ? string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Node_SummaryHa, total, running, ha)
        : string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Node_Summary, total, running);
}
