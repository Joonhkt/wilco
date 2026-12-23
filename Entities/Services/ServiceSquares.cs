using Entities.Models;

namespace Entities.Services;

/// <summary>Where a service is reachable from ("Reachable" column of the List view): Internet, the whole network, or the local network only.</summary>
public enum ServiceReach
{
    Local,
    Network,
    Internet
}

/// <summary>A VM of a category card: its services of the category, sorted by port.</summary>
public sealed record ServiceVmSquare(string DatacenterId, string DatacenterName, GuestServicesDto Guest, IReadOnlyList<GuestServiceUse> Uses)
{
    public bool Review => Uses.Any(u => u.Service.Review);
    public bool Exposed => Uses.Any(u => u.Service.Exposed);
    public bool New => Uses.Any(u => u.Service.New);
    public bool Monitored => Uses.Count > 0 && Uses.All(u => u.Service.Monitored);
    public ServiceReach Reach => ServiceSquares.Reach(Uses.Select(u => u.Service));
}

/// <summary>
///     Reports › Services, by-category view: one VM per square (or per row of the List view) and the
///     page search. Pure core, tested.
/// </summary>
public static class ServiceSquares
{
    /// <summary>Squares of a card: a VM (datacenter and VMID) and its services of the category, by port; VMs by name.</summary>
    public static IReadOnlyList<ServiceVmSquare> Squares(ServiceCategoryCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return
        [
            .. card.Rows.SelectMany(r => r.Uses)
                .GroupBy(u => (u.DatacenterId, u.Guest.VmId))
                .Select(g =>
                {
                    var first = g.First();
                    return new ServiceVmSquare(first.DatacenterId, first.DatacenterName, first.Guest,
                        [.. g.DistinctBy(u => (u.Service.Port, u.Service.Protocol, u.Service.Container)).OrderBy(u => u.Service.Port)]);
                })
                .OrderBy(s => s.Guest.Name, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.DatacenterName, StringComparer.OrdinalIgnoreCase)
        ];
    }

    /// <summary>The widest of the accesses: Internet if a service is exposed, the whole network if it listens everywhere,
    /// otherwise the local network.</summary>
    public static ServiceReach Reach(IEnumerable<GuestServiceDto> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var list = services.ToList();
        return list.Any(s => s.Exposed) ? ServiceReach.Internet
            : list.Any(s => s.AllInterfaces) ? ServiceReach.Network
            : ServiceReach.Local;
    }

    /// <summary>
    ///     Page search (service, VM, port, address), case-insensitive: name and address of the VM, port, name, protocol,
    ///     program and web address of the service, then what names it (page title, container, image, databases). Empty: everything passes.
    /// </summary>
    public static bool Matches(GuestServicesDto guest, GuestServiceDto service, string? search)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(service);
        var term = (search ?? "").Trim();
        return GuestServiceRules.Matches(guest, service, null, term)
               || new[] { service.Title, service.Container, service.Image, string.Join(' ', service.Databases) }
                   .Any(t => t?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
    }
}
