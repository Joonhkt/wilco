using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Counters of the type boxes: templates, VMs, LXC (excluding templates) and Docker containers.</summary>
public sealed record InventoryKindCounts(int Vm, int Lxc, int Docker, int Templates = 0)
{
    public int Of(InventoryType type) => type switch
    {
        InventoryType.Templates => Templates,
        InventoryType.Vm => Vm,
        InventoryType.Lxc => Lxc,
        _ => Docker
    };
}

/// <summary>
///     Pure core of the single inventory: Docker containers placed under their host VM, All / VM / LXC /
///     Docker badges, search by name, image or stack, mixed selection ("1 VM · 1 Docker") and Docker action equivalent to a VM action.
///     Tested.
/// </summary>
public static class InventoryDockerRules
{
    /// <summary>Containers of each host VM (datacenter and VMID: a VMID repeats from one datacenter to another), by name.</summary>
    public static IReadOnlyDictionary<(string DatacenterId, int VmId), IReadOnlyList<DockerRow>> ByVm(IEnumerable<DockerRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.GroupBy(r => (r.Host.DatacenterId, r.Host.VmId))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<DockerRow>)[.. g.OrderBy(r => r.Container.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    /// <summary>
    ///     Number of Docker containers of each host VM, those the Inventory places under it by default: all those of the last successful
    ///     reading (an unreadable host has none). For "See the N items in the Inventory" of the datacenter and node pages.
    /// </summary>
    public static IReadOnlyDictionary<(string DatacenterId, int VmId), int> CountByVm(IEnumerable<DockerHostReadDto?> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.OfType<DockerHostReadDto>().Where(r => r.Error is null)
            .GroupBy(r => (r.DatacenterId, r.VmId)).ToDictionary(g => g.Key, g => g.Last().Containers.Count);
    }

    /// <summary>The VM or the LXC container itself is selected by the boxes (otherwise only as the host of its shown Docker containers).</summary>
    public static bool KeepsGuest(InventoryTypes types, GuestType type, bool template)
    {
        ArgumentNullException.ThrowIfNull(types);
        return types.Keeps(type, template);
    }

    /// <summary>Status of a container for the filters and tiles of the inventory: running, paused, otherwise stopped.</summary>
    public static string Status(DockerContainerDto container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return container.State switch
        {
            "running" => InventoryFigures.Running,
            "paused" => InventoryFigures.Paused,
            _ => InventoryFigures.Stopped
        };
    }

    /// <summary>
    ///     Containers shown under their VM: none when the Docker box is unchecked, nor under an HA filter (a Docker container is never under
    ///     HA: "Put under HA" does not offer it); otherwise those of the checked status, all of them when the search finds the VM itself (or is
    ///     empty), otherwise those it finds (name, image, stack, service, port).
    /// </summary>
    /// <param name="containers">Containers of the VM.</param>
    /// <param name="types">Type boxes.</param>
    /// <param name="search">Search.</param>
    /// <param name="hostFound">The search finds the host VM (true if it is empty).</param>
    /// <param name="statuses">Checked statuses (none: all).</param>
    /// <param name="haFiltered">An HA filter is set (under HA, outside HA, in error).</param>
    public static IReadOnlyList<DockerRow> Shown(IReadOnlyList<DockerRow> containers, InventoryTypes types, string? search, bool hostFound,
        IReadOnlySet<string> statuses, bool haFiltered = false)
    {
        ArgumentNullException.ThrowIfNull(containers);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(statuses);
        if (haFiltered || !types.Docker)
            return [];
        return [.. containers.Where(r => SelectionRules.Matches(statuses, Status(r.Container)) && (hostFound || DockerRules.Matches(r.Container, "", search)))];
    }

    /// <summary>
    ///     The search finds one of the shown containers itself (name, image, stack, service, port), not only its VM: the VM is then shown
    ///     expanded.
    /// </summary>
    /// <param name="shown">Containers shown under the VM (<see cref="Shown" />).</param>
    /// <param name="search">Search.</param>
    public static bool FoundBySearch(IReadOnlyList<DockerRow> shown, string? search)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return !string.IsNullOrWhiteSpace(search) && shown.Any(r => DockerRules.Matches(r.Container, "", search));
    }

    /// <summary>Counters of the boxes: templates, VMs and LXC selected for themselves, Docker containers shown.</summary>
    /// <param name="guests">Each VM selected by the other filters: its type, template or not, whether it is selected for itself, its shown containers.</param>
    public static InventoryKindCounts Count(IEnumerable<(GuestType Type, bool Template, bool Own, int Containers)> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        int vm = 0, lxc = 0, docker = 0, templates = 0;
        foreach (var (type, template, own, containers) in guests)
        {
            docker += containers;
            if (!own)
                continue;
            if (template)
                templates++;
            else if (type == GuestType.Lxc)
                lxc++;
            else
                vm++;
        }

        return new InventoryKindCounts(vm, lxc, docker, templates);
    }

    /// <summary>
    ///     What is checked, after the number of the bulk bar: "VM", "LXC", "items" (VMs and LXC mixed, rather than "3 VM"
    ///     for 2 VMs and 1 CT), "Docker", or "1 VM · 2 Docker" when mixed. <paramref name="lxc" />: LXC containers among <paramref name="guests" />.
    /// </summary>
    public static string Noun(int guests, int containers, int lxc = 0) => containers == 0 ? GuestNoun(guests - lxc, lxc)
        : guests == 0 ? Messages.Inventory_Noun_Docker
        : Scope(guests, containers);

    /// <summary>Name of the checked VMs and LXC: "VM", "LXC" or "items" when they are mixed.</summary>
    public static string GuestNoun(int vms, int lxc) => lxc == 0 ? Messages.Inventory_Noun_Vm : vms == 0 ? "LXC" : Messages.Inventory_Noun_Guests;

    /// <summary>Title of a mixed confirmation: "2 VM · 3 Docker" ("2 VM", "3 Docker" when one of the parts is empty).</summary>
    public static string Scope(int guests, int containers) => (guests, containers) switch
    {
        (_, 0) => string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, guests),
        (0, _) => string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Docker_Scope, containers),
        _ => string.Format(CultureInfo.CurrentCulture, Messages.Inventory_Mixed_Scope, guests, containers)
    };

    /// <summary>
    ///     Docker action of a power button of the bulk bar: Start, Shut down (stop), Force stop (kill), Restart,
    ///     Reset (forced restart); null for the others.
    /// </summary>
    public static DockerAction? DockerActionOf(PowerAction action) => action switch
    {
        PowerAction.Start => DockerAction.Start,
        PowerAction.Shutdown => DockerAction.Stop,
        PowerAction.Stop => DockerAction.Kill,
        PowerAction.Reboot => DockerAction.Restart,
        PowerAction.Reset => DockerAction.ForceRestart,
        _ => null
    };

    /// <summary>A bulk action of the inventory applies: a checked VM lends itself to it, or a checked container.</summary>
    public static bool IsAllowed(PowerAction action, IReadOnlyList<GuestSummary> guests, IReadOnlyList<DockerRow> containers)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(containers);
        return (guests.Count > 0 && InventoryBulkRules.IsAllowed(action, guests))
               || (DockerActionOf(action) is { } docker && DockerViewRules.IsAllowed(docker, containers));
    }
}
