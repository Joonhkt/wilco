using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Chosen tile of Reports › Services: the flag that filters the services.</summary>
public enum ServicesTile
{
    Review,
    Exposed,
    New
}

/// <summary>View of Reports › Services: by category, by VM, links, reading.</summary>
public enum ServicesView
{
    ByService,
    ByVm,
    Links,
    Reading
}

/// <summary>Filter of the by-VM view.</summary>
public enum ServicesVmFilter
{
    All,
    Review,
    NoLink
}

/// <summary>
///     Reports › Services: computations of the page (view in the address, flags, port badges, software of the ports per VM, VMs shown).
///     Pure core, tested.
/// </summary>
public static class ServicesReportRules
{
    /// <summary>Delay before asking for the reading progress again: 2 s during a reading, the setting (at least 5 s) otherwise.</summary>
    public static TimeSpan PollDelay(bool running, long idleSeconds) =>
        running ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(Math.Clamp(idleSeconds, 5, 300));

    /// <summary>Address of the Reading view ("?view=reading"): link from the "execution blocked" row of the Services tab of a VM.</summary>
    public const string ReadingView = "reading";

    /// <summary>View according to "?view="; by category without a known value.</summary>
    public static ServicesView ViewOf(string? query) => query switch
    {
        "vm" => ServicesView.ByVm,
        "links" => ServicesView.Links,
        ReadingView => ServicesView.Reading,
        _ => ServicesView.ByService
    };

    /// <summary>Value of "?view=" of a view; null for the by-category view (nothing in the address).</summary>
    public static string? QueryOf(ServicesView view) => view switch
    {
        ServicesView.ByVm => "vm",
        ServicesView.Links => "links",
        ServicesView.Reading => ReadingView,
        _ => null
    };

    /// <summary>Percentage of the reading bar, from 0 to 100 (0 without a total, never more than 100).</summary>
    public static int Percent(int done, int total) => total <= 0 ? 0 : (int)Math.Round(100.0 * Math.Min(done, total) / total);

    /// <summary>Service kept by the chosen tile and by "Only items to handle" (to check, exposed or new).</summary>
    public static bool FlagKeeps(GuestServiceDto service, ServicesTile? flag, bool onlyToTreat) =>
        (flag switch
        {
            ServicesTile.Review => service.Review,
            ServicesTile.Exposed => service.Exposed,
            ServicesTile.New => service.New,
            _ => true
        }) && (!onlyToTreat || service.Review || service.Exposed || service.New);

    /// <summary>Icon after the port: to check, open (web), .rdp file; nothing for a copy (said on hover).</summary>
    public static string? PortIcon(GuestServiceDto service) => service.Review ? "bi-exclamation-triangle"
        : service.Kind switch { GuestServiceKind.Web => "bi-box-arrow-up-right", GuestServiceKind.Rdp => "bi-download", _ => null };

    public static string PortCss(GuestServiceDto service) =>
        "svr-port" + (service.Review ? " svr-port-warn" : service.Exposed ? " svr-port-bad" : "");

    /// <summary>Hover of a badge: what names it, then what needs attention; null: the default action (open, copy).</summary>
    public static string? PortHint(GuestServiceDto service)
    {
        var parts = new[]
        {
            service.Title ?? (service.Container is { } container ? T("Conteneur {0} ({1})", container, service.Image) : null),
            service.Review ? T("ouvert à tout le réseau") : null, service.Exposed ? T("exposé sur Internet") : null, service.New ? T("nouveau") : null
        }.OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>
    ///     Software of the ports filed per VM read (same object as its services, since two datacenters may carry the same number): port → software.
    /// </summary>
    public static Dictionary<GuestServicesDto, Dictionary<int, PortSoftwareDto>> PortsByGuest(IReadOnlyList<DatacenterServicesDto> read,
        IReadOnlyList<GuestPortsSoftwareDto> ports)
    {
        var byVm = ports.ToDictionary(p => (p.DatacenterId, p.VmId));
        var result = new Dictionary<GuestServicesDto, Dictionary<int, PortSoftwareDto>>(ReferenceEqualityComparer.Instance);
        foreach (var dc in read)
        {
            foreach (var guest in dc.Guests)
            {
                if (byVm.TryGetValue((dc.DatacenterId, guest.VmId), out var found))
                    result[guest] = found.Ports.ToDictionary(p => p.Port);
            }
        }

        return result;
    }

    /// <summary>
    ///     VM shown by the by-VM view: read, passing the filter (to check, without link), then a kept service, a VM without services when nothing is
    ///     filtered, a gone VM from "Only items to handle", or the searched name.
    /// </summary>
    public static bool Shows(GuestServicesDto guest, bool linked, ServicesVmFilter vmFilter, bool filtered, bool onlyToTreat, string search,
        Func<GuestServiceDto, bool> keeps) =>
        guest.Error is null && vmFilter switch
        {
            ServicesVmFilter.Review => guest.Services.Any(s => s.Review),
            ServicesVmFilter.NoLink => !linked,
            _ => true
        } && (guest.Services.Any(keeps) || (!filtered && guest.Services.Count == 0) || (onlyToTreat && guest.Gone.Count > 0)
              || (!string.IsNullOrWhiteSpace(search) && guest.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)));

    /// <summary>Read services of a datacenter (empty: all).</summary>
    public static int ServiceCount(IEnumerable<DatacenterServicesDto> datacenters, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        return datacenters.Where(d => datacenterId.Length == 0 || d.DatacenterId == datacenterId).Sum(d => d.Guests.Sum(g => g.Services.Count));
    }
}
