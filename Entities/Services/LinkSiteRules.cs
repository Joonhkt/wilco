using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Reverse proxies in the Links view, tested pure core: which links are the publication of a site (proxy → VM:port of a read
///     site), which box of the diagram is the proxy. A VM is recognized as the proxy if it carries its address, if its name is that of its
///     host ("traefik" or "traefik-01" for traefik.example.com), or if its services show the proxy software; in the last two
///     cases, it must also reach one of the servers of its sites.
/// </summary>
public static class LinkSiteRules
{
    /// <summary>Port of a destination server ("172.21.0.54:3000", "http://172.21.0.55" → 80); null if unreadable.</summary>
    public static int? TargetPort(string target)
    {
        var value = (target ?? "").Trim();
        if (value.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return uri.Port > 0 ? uri.Port : null;
        var colon = value.LastIndexOf(':');
        return colon > 0 && int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null;
    }

    /// <summary>
    ///     Published links (<see cref="GuestLinkDto.Published" />) and proxy boxes, from the proxies read; <paramref name="runsProxy" /> says
    ///     whether the services of a VM show the software (Traefik, HAProxy).
    /// </summary>
    public static (IReadOnlyList<GuestLinkDto> Links, IReadOnlyList<LinkProxyBoxDto> Boxes) Publish(IReadOnlyList<GuestLinkDto> links,
        IReadOnlyList<ReverseProxyReadingDto> readings, Func<LinkEndDto, ReverseProxyKind, bool> runsProxy)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(readings);
        var result = links.ToList();
        var boxes = new List<LinkProxyBoxDto>();
        foreach (var reading in readings.Where(r => r.State == ReverseProxyReadState.Read))
        {
            var sites = Sites(reading).ToList();
            bool Serves(GuestLinkDto l, out ReverseProxySiteDto? site)
            {
                site = sites.Where(s => SameHost(s.Host, l.To.Address) && s.Port == l.Port).Select(s => s.Site).FirstOrDefault();
                return site is not null;
            }

            var proxies = result.Where(l => l.From.Kind == LinkEndKind.Vm && Serves(l, out _)).Select(l => Box(l.From))
                .Where(end => IsProxy(end, reading.Proxy, strong: false) || runsProxy(end, reading.Proxy.Kind))
                .Concat(result.SelectMany(l => new[] { l.From, l.To }).Where(e => e.Kind == LinkEndKind.Vm).Select(Box)
                    .Where(end => IsProxy(end, reading.Proxy, strong: true)))
                .DistinctBy(e => e.Key)
                .ToList();
            foreach (var proxy in proxies)
            {
                boxes.Add(new LinkProxyBoxDto(proxy.Key, reading.Proxy.Name, reading.Sites.Count));
                for (var i = 0; i < result.Count; i++)
                {
                    if (result[i].Published is null && Box(result[i].From).Key == proxy.Key && Serves(result[i], out var site))
                        result[i] = result[i] with
                        {
                            Published = new LinkSiteDto
                            {
                                Site = site!, ProxyName = reading.Proxy.Name, ProxyKind = reading.Proxy.Kind, LetsEncrypt = reading.LetsEncrypt,
                                Target = Box(result[i].To)
                            }
                        };
                }
            }
        }

        return (result, boxes.DistinctBy(b => b.Key).ToList());
    }

    /// <summary>Sites read from a proxy with the host and port of their first destination server.</summary>
    public static IEnumerable<(ReverseProxySiteDto Site, string Host, int Port)> Sites(ReverseProxyReadingDto reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        foreach (var site in reading.Sites.Where(s => s.Host.Length > 0 && s.Targets.Count > 0))
        {
            if (TargetPort(site.Targets[0]) is { } port)
                yield return (site, ReverseProxySites.TargetHost(site.Targets[0]), port);
        }
    }

    /// <summary>
    ///     Is the VM the proxy: it carries the address of its host; otherwise (<paramref name="strong" /> false) its name is the first word of
    ///     the host, alone or followed by a hyphen or a digit ("traefik-01").
    /// </summary>
    public static bool IsProxy(LinkEndDto end, ReverseProxyDto proxy, bool strong)
    {
        ArgumentNullException.ThrowIfNull(end);
        ArgumentNullException.ThrowIfNull(proxy);
        var host = ReverseProxySites.Host(proxy.Address);
        if (SameHost(host, end.Address))
            return true;
        if (strong || host.Length == 0 || char.IsDigit(host[0]))
            return false;
        var label = host.Split('.')[0];
        var name = end.Name;
        return name.Equals(label, StringComparison.OrdinalIgnoreCase)
               || (name.Length > label.Length && name.StartsWith(label, StringComparison.OrdinalIgnoreCase) && (name[label.Length] == '-' || char.IsDigit(name[label.Length])));
    }

    private static bool SameHost(string? a, string? b) => a is { Length: > 0 } && b is { Length: > 0 } && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Box of the diagram: the VM, without its container.</summary>
    private static LinkEndDto Box(LinkEndDto end) => end.Container is null ? end : end with { Container = null };
}
