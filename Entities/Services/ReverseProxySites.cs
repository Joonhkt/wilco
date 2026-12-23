using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Reverse proxy page (pure core): a proxy's sites grouped by application, application name derived from the service or the backend,
///     domains served, and lines to paste as root on an HAProxy to let wilco read its configuration.
/// </summary>
public static class ReverseProxySites
{
    /// <summary>Read-only account suggested on an HAProxy.</summary>
    public const string DefaultUser = Constants.Product.Id + "-ro";

    /// <summary>Configuration read on an HAProxy, by default.</summary>
    public const string DefaultConfigPath = "/etc/haproxy/haproxy.cfg";

    /// <summary>Web ports tried on an unreadable proxy.</summary>
    public static readonly IReadOnlyList<int> WebPorts = [80, 443];

    private static readonly string[] _Prefixes = ["backend_", "backend-", "bk_", "bk-", "be_", "be-", "srv_", "svc_", "svc-"];

    private static readonly string[] _Suffixes =
        ["_backend", "-backend", "_be", "-be", "_bk", "-bk", "-service", "_service", "-svc", "_svc", "-https", "_https", "-http", "_http", "-ui", "_ui", "-web", "_web", "-frontend", "-front"];

    /// <summary>
    ///     Sites, one cell per application: routes to the same server that have the same service, or whose first word contains that of
    ///     another (api-terrakube, dex-terrakube under terrakube) with the same application (terrakube-api under terrakube, site-b not
    ///     under site-a), are merged into it; the default server (empty name) comes last, omitted
    ///     if it has no server (rejection).
    /// </summary>
    public static IReadOnlyList<ReverseProxySiteDto> Group(IEnumerable<ProxyRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var groups = new List<(ProxyRoute Main, string? Server, string[] Words, List<(string Label, ProxyRoute Route)> Others)>();
        var ordered = routes.DistinctBy(r => (r.Host, r.Service))
            .OrderBy(r => r.Host.Length == 0)
            .ThenBy(r => FirstLabel(r.Host).Length)
            .ThenBy(r => r.Host, StringComparer.Ordinal);
        foreach (var route in ordered)
        {
            var server = ServerOf(route.Targets.Count > 0 ? route.Targets[0] : null);
            var words = Words(FirstLabel(route.Host));
            if (route.Host.Length == 0 && route.Targets.Count == 0)
                continue;
            var index = route.Host.Length == 0 || server is null
                ? -1
                : groups.FindIndex(g => g.Server == server && g.Main.Host.Length > 0
                                        && (g.Main.Service == route.Service
                                            || (g.Words.Length > 0 && words.Length > g.Words.Length && g.Words.All(w => words.Contains(w, StringComparer.Ordinal))
                                                && SameApplication(g.Main.Service, route.Service))));
            if (index < 0)
            {
                groups.Add((route, server, words, []));
                continue;
            }

            var label = string.Join('-', words.Where(w => !groups[index].Words.Contains(w, StringComparer.Ordinal)));
            groups[index].Others.Add((label.Length > 0 ? label : FirstLabel(route.Host), route));
        }

        return groups.OrderBy(g => g.Main.Host.Length == 0).ThenBy(g => g.Main.Host, StringComparer.Ordinal).Select(g => new ReverseProxySiteDto
        {
            Host = g.Main.Host, Targets = g.Main.Targets, Application = Application(g.Main.Service), Tls = g.Main.Tls, Others = [.. g.Others.Select(o => o.Label)],
            OtherHosts = [.. g.Others.Select(o => o.Route.Host)], WilcoSite = ReverseProxyEditRules.SiteOfService(g.Main.Service),
            Members = [.. g.Others.Select(o => new ReverseProxyRouteDto
            {
                Host = o.Route.Host, Targets = o.Route.Targets, Tls = o.Route.Tls, WilcoSite = ReverseProxyEditRules.SiteOfService(o.Route.Service)
            })]
        }).ToList();
    }

    /// <summary>Application of a service or a backend: "forgejo@file" → "Forgejo", "bk_uptime-kuma" → "Uptime Kuma".</summary>
    public static string Application(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var name = service.Split('@')[0].Trim().ToLowerInvariant();
        // Site written by wilco: "wilco-site-status_example_com" → "Status", the site's first name.
        if (ReverseProxyEditRules.SiteOfService(name) is { } site)
            name = site.Split('_')[0];
        foreach (var prefix in _Prefixes.Where(p => name.StartsWith(p, StringComparison.Ordinal) && name.Length > p.Length))
        {
            name = name[prefix.Length..];
            break;
        }

        foreach (var suffix in _Suffixes.Where(s => name.EndsWith(s, StringComparison.Ordinal) && name.Length > s.Length))
        {
            name = name[..^suffix.Length];
            break;
        }

        var words = name.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0
            ? service
            : string.Join(' ', words.Select(w => char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]));
    }

    /// <summary>Domains served ("*.example.org"), most frequent first, <paramref name="max" /> at most.</summary>
    public static IReadOnlyList<string> Domains(IEnumerable<ProxyRoute> routes, int max = 2)
    {
        ArgumentNullException.ThrowIfNull(routes);
        return routes.Select(r => r.Host.TrimStart('*', '.'))
            .Where(h => h.Length > 0 && h.Contains('.', StringComparison.Ordinal) && !h.Any(c => c is '{' or '^' or '$' or '(' or '[' or '*' or '\\'))
            .Distinct(StringComparer.Ordinal)
            .Select(h => h.IndexOf('.', StringComparison.Ordinal) < h.LastIndexOf('.') ? h[(h.IndexOf('.', StringComparison.Ordinal) + 1)..] : h)
            .GroupBy(d => d, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Take(max).Select(g => "*." + g.Key).ToList();
    }

    /// <summary>authorized_keys line: wilco's key can only read the configuration (no terminal, no port forwarding).</summary>
    public static string AuthorizedKey(string configPath, string publicKey) => $"command=\"cat {configPath}\",restrict {publicKey.Trim()}";

    /// <summary>Start and end of a public key, separated by "·" (never an ellipsis); the whole key if it is short.</summary>
    public static string KeyPreview(string key, int start = 30, int end = 20)
    {
        ArgumentNullException.ThrowIfNull(key);
        var text = key.Trim();
        return text.Length <= start + end + 3 ? text : $"{text[..start]} · {text[^end..]}";
    }

    /// <summary>
    ///     Address of a site (the card opens the site): https://name/, or http://name/ when the proxy serves it without TLS; null
    ///     for the default server, a wildcard or an unreadable name.
    /// </summary>
    public static string? SiteUrl(string? host, bool tls = true)
    {
        var name = (host ?? "").Trim();
        if (name.Length == 0 || name.Contains('*', StringComparison.Ordinal) || Uri.CheckHostName(name) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            return null;
        return $"{(tls ? "https" : "http")}://{name}/";
    }

    /// <summary>IP (or name) of a destination server: "10.0.42.54:3000" → 10.0.42.54, "http://10.0.0.2:80" → 10.0.0.2, "[fe80::1]:443" → fe80::1.</summary>
    public static string TargetHost(string target)
    {
        var value = (target ?? "").Trim();
        if (value.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Host.Trim('[', ']');
        if (value.StartsWith('['))
            return value[1..Math.Max(1, value.IndexOf(']', StringComparison.Ordinal))];
        var colon = value.LastIndexOf(':');
        return colon > 0 && value.IndexOf(':', StringComparison.Ordinal) == colon ? value[..colon] : value;
    }

    /// <summary>
    ///     VM of the destination servers (the IP opens the VM page): the one whose address read by the services is the IP of the
    ///     first server; an address carried by several VMs (two datacenters) points to none.
    /// </summary>
    /// <param name="sites">Sites of a proxy.</param>
    /// <param name="guests">VMs read by the services, with their datacenter.</param>
    public static IReadOnlyList<ReverseProxySiteDto> WithVms(IReadOnlyList<ReverseProxySiteDto> sites, IEnumerable<(string DatacenterId, GuestServicesDto Guest)> guests)
    {
        var byAddress = guests.Where(g => g.Guest.Address.Length > 0)
            .GroupBy(g => g.Guest.Address, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        return sites.Select(site => site.Targets.Count > 0 && byAddress.TryGetValue(TargetHost(site.Targets[0]), out var vm)
            ? site with { TargetVm = new ReverseProxyTargetVmDto { DatacenterId = vm.DatacenterId, VmId = vm.Guest.VmId, Name = vm.Guest.Name } }
            : site).ToList();
    }

    /// <summary>
    ///     Readings seen by an account limited to pools or VMs: only the sites whose destination
    ///     server is one of its VMs (<paramref name="mine" />, VM linked by <see cref="WithVms" />), the other members of a
    ///     group on another server removed; a proxy with no site of its own disappears. Nothing about the proxy itself (address, account, domains,
    ///     ports, error): neither an oracle on other people's sites, nor infrastructure.
    /// </summary>
    public static IReadOnlyList<ReverseProxyReadingDto> ForScope(IEnumerable<ReverseProxyReadingDto> readings, Func<string, int, bool> mine)
    {
        ArgumentNullException.ThrowIfNull(readings);
        ArgumentNullException.ThrowIfNull(mine);
        var seen = new List<ReverseProxyReadingDto>();
        foreach (var reading in readings)
        {
            var sites = reading.Sites.Where(s => s.TargetVm is { } vm && mine(vm.DatacenterId, vm.VmId)).Select(Own).ToList();
            if (sites.Count == 0)
                continue;
            seen.Add(new ReverseProxyReadingDto
            {
                Proxy = new ReverseProxyDto { Id = reading.Proxy.Id, Name = reading.Proxy.Name, Kind = reading.Proxy.Kind, Address = "" },
                State = reading.State, Sites = sites, ReadAt = reading.ReadAt
            });
        }

        return seen;
    }

    /// <summary>
    ///     The site without the members of its group served by another server (Others and OtherHosts follow Members), and without the other
    ///     destination servers of a load balancing (the address of another VM).
    /// </summary>
    private static ReverseProxySiteDto Own(ReverseProxySiteDto site)
    {
        var host = site.Targets.Count > 0 ? TargetHost(site.Targets[0]) : "";
        bool Same(ReverseProxyRouteDto m) => m.Targets.Count > 0 && string.Equals(TargetHost(m.Targets[0]), host, StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<string> Mine(IReadOnlyList<string> targets) =>
            [.. targets.Where(t => string.Equals(TargetHost(t), host, StringComparison.OrdinalIgnoreCase))];
        var keep = site.Members.Select((m, i) => (m, i)).Where(x => Same(x.m)).Select(x => x.i).ToList();
        var aligned = site.Others.Count == site.Members.Count && site.OtherHosts.Count == site.Members.Count;
        var all = keep.Count == site.Members.Count;
        return site with
        {
            Targets = Mine(site.Targets),
            Members = [.. keep.Select(i => site.Members[i] with { Targets = Mine(site.Members[i].Targets) })],
            Others = all ? site.Others : aligned ? [.. keep.Select(i => site.Others[i])] : [],
            OtherHosts = all ? site.OtherHosts : aligned ? [.. keep.Select(i => site.OtherHosts[i])] : []
        };
    }

    /// <summary>Displayed host of a proxy: the one in the API URL (Traefik), otherwise the address as is.</summary>
    public static string Host(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && address.Contains("://", StringComparison.Ordinal) ? uri.Host : address;

    /// <summary>API port of a Traefik (8080); null if the address is not a URL.</summary>
    public static int? ApiPort(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && address.Contains("://", StringComparison.Ordinal) && uri.Port > 0 ? uri.Port : null;

    /// <summary>First word of a name ("api-terrakube" for api-terrakube.example.org), without wildcard.</summary>
    private static string FirstLabel(string host)
    {
        var name = host.TrimStart('*', '.');
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return (dot > 0 ? name[..dot] : name).ToLowerInvariant();
    }

    // labo-wilco (site-b) is not a part of wilco (site-a); api-terrakube (terrakube-api) is one of terrakube.
    private static bool SameApplication(string groupService, string service)
    {
        var mine = Application(service).Split(' ');
        return Application(groupService).Split(' ').All(w => mine.Contains(w, StringComparer.OrdinalIgnoreCase));
    }

    private static string[] Words(string label) => label.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Machine of an "ip:port" server (without the port).</summary>
    private static string? ServerOf(string? target)
    {
        if (string.IsNullOrEmpty(target))
            return null;
        if (target.StartsWith('['))
            return target[..(target.IndexOf(']', StringComparison.Ordinal) + 1)];
        var colon = target.LastIndexOf(':');
        return colon > 0 && target.IndexOf(':', StringComparison.Ordinal) == colon ? target[..colon] : target;
    }
}
