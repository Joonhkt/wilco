using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Category of Reports › Services, in display order.</summary>
public enum ServiceCategory
{
    /// <summary>Custom type (Settings › Services: custom types), one card per type, at the top.</summary>
    Custom,
    Web,
    Remote,
    Data,
    DomainController,
    System,
    Docker,
    Files,
    Other
}

/// <summary>
///     A row of a category: a service and the VMs that run it, or (custom type, domain controllers, Docker) a VM and its
///     grouped services.
/// </summary>
public sealed record ServiceCategoryRow(string Name, string Sub, IReadOnlyList<GuestServiceUse> Uses, bool PerVm)
{
    public bool Review => Uses.Any(u => u.Service.Review);
    public bool Exposed => Uses.Any(u => u.Service.Exposed);
    public bool New => Uses.Any(u => u.Service.New);
    public bool Monitored => Uses.Count > 0 && Uses.All(u => u.Service.Monitored);
}

/// <summary>Card of a category; <paramref name="Name" />: the name of the custom type (null for another category).</summary>
public sealed record ServiceCategoryCard(ServiceCategory Category, IReadOnlyList<ServiceCategoryRow> Rows, string? Name = null)
{
    /// <summary>Header counter: services, or VMs for a category with one row per VM.</summary>
    public int Count => Rows.Count > 0 && Rows[0].PerVm ? Rows.Count : Rows.Sum(r => r.Uses.Count);
}

/// <summary>
///     Classification of Reports › Services by category: custom types at the top (Settings, none by default),
///     then Web, Remote access, Databases, Domain controllers (one row per controller, its ports grouped), System and
///     monitoring (VictoriaMetrics, Prometheus, Zabbix…), Docker machines (one row per host), File shares, Others. Pure core, tested.
/// </summary>
public static class ServiceCategories
{
    /// <summary>Ports of a domain controller and their role in plain words ("directory" always comes first).</summary>
    private static IReadOnlyDictionary<int, string> _DomainPorts => _DomainPortsByLanguage.Value;

    private static readonly PerLanguage<IReadOnlyDictionary<int, string>> _DomainPortsByLanguage = new(() => new Dictionary<int, string>
    {
        [53] = "DNS", [88] = "Kerberos", [389] = "LDAP", [464] = "Kerberos", [636] = "LDAP", [3268] = Messages.Services_DomainGlobalCatalog,
        [3269] = Messages.Services_DomainGlobalCatalog, [9389] = Messages.Services_DomainAdWebServices
    });

    private static string[] _Directory => _DirectoryByLanguage.Value;

    private static readonly PerLanguage<string[]> _DirectoryByLanguage = new(() => [Messages.Services_Directory]);

    /// <summary>Monitoring and system: by recognized name, otherwise by port.</summary>
    private static readonly HashSet<string> _SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Exporteur Prometheus", "Prometheus", "Agent Zabbix", "Serveur Zabbix", "VictoriaMetrics", "Alertmanager", "Uptime Kuma", "Netdata", "Loki"
    };

    private static readonly IReadOnlyDictionary<int, string> _SystemPorts = new Dictionary<int, string>
    {
        [8428] = "VictoriaMetrics", [8429] = "VictoriaMetrics", [9090] = "Prometheus", [9093] = "Alertmanager", [9100] = "Exporteur Prometheus",
        [10050] = "Agent Zabbix", [10051] = "Serveur Zabbix", [19999] = "Netdata", [3100] = "Loki"
    };

    /// <summary>Separator of the types ("Application: 8080, 8443; Monitoring: 9100"), then of the name and what recognizes it.</summary>
    public const char TypeSeparator = ';';

    public const char NameSeparator = ':';

    /// <summary>
    ///     Configured custom types: "Name: 8080, 8443, tomcat", one port (1 to 65535) or one word of the service name (case does not
    ///     matter) per comma; an unreadable entry is ignored (<see cref="TypesError" /> refuses it on input). Empty: none.
    /// </summary>
    public static IReadOnlyList<CustomServiceType> ParseTypes(string? setting) =>
        [.. Entries(setting).Select(e => Entry(e, strict: false)).OfType<CustomServiceType>()];

    /// <summary>First unreadable entry (no name, no port or word, port outside 1 to 65535), in plain words; null if everything is readable.</summary>
    public static string? TypesError(string? setting) =>
        Entries(setting).FirstOrDefault(e => Entry(e, strict: true) is null) is { } wrong
            ? string.Format(CultureInfo.CurrentCulture, Messages.Services_Type_Invalid, wrong.Trim())
            : null;

    /// <summary>Custom type of the service: the first one that has its port or a word of its name; null otherwise.</summary>
    public static CustomServiceType? TypeOf(GuestServiceDto service, IReadOnlyList<CustomServiceType> types) =>
        types.FirstOrDefault(t => t.Matches(service));

    private static IEnumerable<string> Entries(string? setting) =>
        (setting ?? "").Split([TypeSeparator, '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>One type read; <paramref name="strict" />: a port outside 1 to 65535 rejects the entry (input), otherwise it is ignored (reading).</summary>
    private static CustomServiceType? Entry(string entry, bool strict)
    {
        var colon = entry.IndexOf(NameSeparator, StringComparison.Ordinal);
        var name = colon > 0 ? entry[..colon].Trim() : "";
        if (name.Length == 0)
            return null;
        var ports = new HashSet<int>();
        var words = new List<string>();
        foreach (var item in entry[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // "8080 8443": ports separated by spaces; otherwise a word of the name ("Application server").
            var parts = item.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.All(p => p.All(char.IsAsciiDigit)))
            {
                foreach (var part in parts)
                {
                    if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
                        ports.Add(port);
                    else if (strict)
                        return null;
                }
            }
            else
                words.Add(item);
        }

        return ports.Count + words.Count == 0 ? null : new CustomServiceType(name, ports, words);
    }

    /// <summary>Domain controller: the VM listens to Kerberos (88) and LDAP (389 or 636).</summary>
    public static bool IsDomainController(GuestServicesDto guest) =>
        guest.Services.Any(s => s.Port == 88) && guest.Services.Any(s => s.Port is 389 or 636);

    /// <summary>
    ///     Category of a service; <paramref name="domainController" />: its VM is a domain controller (its services go there, except
    ///     remote access and file shares, filed in their own category).
    /// </summary>
    public static ServiceCategory Of(GuestServiceDto service, IReadOnlyList<CustomServiceType> types, bool domainController)
    {
        if (TypeOf(service, types) is not null)
            return ServiceCategory.Custom;
        if (domainController && service.Family is not (GuestServiceFamily.Remote or GuestServiceFamily.Files))
            return ServiceCategory.DomainController;
        if (service.Container is not null)
            return ServiceCategory.Docker;
        if (_SystemNames.Contains(service.Name) || _SystemPorts.ContainsKey(service.Port))
            return ServiceCategory.System;
        return service.Family switch
        {
            GuestServiceFamily.Web => ServiceCategory.Web,
            GuestServiceFamily.Remote => ServiceCategory.Remote,
            GuestServiceFamily.Data => ServiceCategory.Data,
            GuestServiceFamily.Files => ServiceCategory.Files,
            _ => ServiceCategory.Other
        };
    }

    /// <summary>
    ///     Cards of the by-category view: one per custom type (in the configured order), then in the order of <see cref="ServiceCategory" />;
    ///     an empty category has no card.
    /// </summary>
    public static IReadOnlyList<ServiceCategoryCard> Cards(IReadOnlyList<GuestServiceUse> uses, IReadOnlyList<CustomServiceType> types)
    {
        var controllers = uses.Select(u => u.Guest).Distinct().Where(IsDomainController).ToHashSet();
        var typed = uses.Select(u => (Use: u, Type: TypeOf(u.Service, types))).ToList();
        return
        [
            .. types.Select(t => (Type: t, Uses: typed.Where(x => ReferenceEquals(x.Type, t)).Select(x => x.Use).ToList()))
                .Where(t => t.Uses.Count > 0)
                .Select(t => new ServiceCategoryCard(ServiceCategory.Custom, PerVm(ServiceCategory.Custom, t.Uses), t.Type.Name)),
            .. typed.Where(x => x.Type is null).Select(x => x.Use)
                .GroupBy(u => Of(u.Service, [], controllers.Contains(u.Guest)))
                .OrderBy(g => g.Key)
                .Select(g => new ServiceCategoryCard(g.Key, g.Key is ServiceCategory.DomainController or ServiceCategory.Docker
                    ? PerVm(g.Key, g.ToList())
                    : [.. GuestServiceRules.ByService(g).Select(s => new ServiceCategoryRow(SystemName(g.Key, s), s.Sub, s.Uses, false))]))
        ];
    }

    /// <summary>Name of a System row: that of the monitoring port when the service is not recognized ("VictoriaMetrics" on 8428).</summary>
    private static string SystemName(ServiceCategory category, GuestServiceGroup group) =>
        category == ServiceCategory.System && !_SystemNames.Contains(group.Name) && _SystemPorts.TryGetValue(group.Port, out var name) ? name : group.Name;

    /// <summary>One row per VM: its services grouped, summarized according to the category.</summary>
    private static IReadOnlyList<ServiceCategoryRow> PerVm(ServiceCategory category, IReadOnlyList<GuestServiceUse> uses) =>
    [
        .. uses.GroupBy(u => (u.DatacenterId, u.Guest.VmId))
            .Select(g =>
            {
                var services = g.OrderBy(u => u.Service.Port).ToList();
                return new ServiceCategoryRow(services[0].Guest.Name, Summary(category, [.. services.Select(u => u.Service)]), services, true);
            })
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    ///     Summary of a VM (services sorted by port): "directory, DNS, Kerberos, LDAP · 9 ports" (controller), "14 containers · 9 published ports" (Docker),
    ///     "8080 · 8443" (custom type).
    /// </summary>
    public static string Summary(ServiceCategory category, IReadOnlyList<GuestServiceDto> services) => category switch
    {
        ServiceCategory.DomainController =>
            $"{string.Join(", ", _Directory.Concat(services.Select(s => _DomainPorts.GetValueOrDefault(s.Port)).OfType<string>().Distinct()))}"
            + $" · {Ports(services.Count)}",
        ServiceCategory.Docker =>
            Words.Format(services.Select(s => s.Container).OfType<string>().Distinct(StringComparer.Ordinal).Count(), Messages.Services_Container_One, Messages.Services_Containers)
            + " · " + Words.Format(services.Count, Messages.Services_Published_One, Messages.Services_Published),
        _ => string.Join(" · ", services.Select(s => s.Port.ToString(CultureInfo.InvariantCulture)))
    };

    private static string Ports(int count) => Words.Format(count, Messages.Services_Port_One, Messages.Services_Ports);
}

/// <summary>
///     Custom service type (Settings › Services: custom types): its card, at the top of Reports › Services, takes the
///     services on its ports and those whose name contains one of its words.
/// </summary>
public sealed record CustomServiceType(string Name, IReadOnlySet<int> Ports, IReadOnlyList<string> Words)
{
    public bool Matches(GuestServiceDto service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return Ports.Contains(service.Port) || Words.Any(w => service.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
