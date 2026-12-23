using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Reverse proxies found by wilco itself: the reading of the VM
///     services recognizes Traefik and HAProxy among the listening programs; each VM that runs one and is not already
///     declared becomes a proxy to read (Traefik through its API, HAProxy through the maintenance key and a read-only account).
/// </summary>
public static class ReverseProxyDetection
{
    /// <summary>Read-only account offered for HAProxy ("Give access" window).</summary>
    public const string HaproxyUser = ReverseProxySites.DefaultUser;

    /// <summary>File read on a HAProxy.</summary>
    public const string HaproxyConfig = "/etc/haproxy/haproxy.cfg";

    /// <summary>Traefik API port when the service reading does not show it.</summary>
    public const int TraefikApiPort = 8080;

    /// <summary>Ports of the Traefik web entry points (never its API).</summary>
    private static readonly int[] _WebPorts = [80, 443];

    /// <summary>
    ///     Proxies to declare: one per VM that runs Traefik or HAProxy, except those whose host is already known or set aside (a proxy detected
    ///     then deleted is never declared again: <paramref name="ignoredHosts" />).
    /// </summary>
    public static IReadOnlyList<ReverseProxyRequest> Detect(IEnumerable<GuestServicesDto> guests, IEnumerable<string> knownAddresses,
        IEnumerable<string>? ignoredHosts = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(knownAddresses);
        var known = knownAddresses.Select(Host).Concat(ignoredHosts ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<ReverseProxyRequest>();
        foreach (var guest in guests.Where(g => g.Error is null && !string.IsNullOrWhiteSpace(g.Address)))
        {
            if (known.Contains(guest.Address))
                continue;
            var traefik = guest.Services.Where(s => s.Name == "Traefik").ToList();
            if (traefik.Count > 0)
            {
                found.Add(new ReverseProxyRequest
                {
                    Name = $"Traefik {guest.Name}", Kind = ReverseProxyKind.Traefik,
                    Address = string.Create(CultureInfo.InvariantCulture, $"http://{guest.Address}:{ApiPort(traefik)}"), Note = Note(guest)
                });
                known.Add(guest.Address);
            }
            else if (guest.Services.Any(s => s.Name == "HAProxy"))
            {
                found.Add(new ReverseProxyRequest
                {
                    Name = $"HAProxy {guest.Name}", Kind = ReverseProxyKind.HaProxy, Address = guest.Address, Username = HaproxyUser,
                    ConfigPath = HaproxyConfig, Note = Note(guest)
                });
                known.Add(guest.Address);
            }
        }

        return found;
    }

    /// <summary>
    ///     API port of a Traefik read in the services of its VM: 8080 if it listens there, otherwise the first port that is not
    ///     a web entry point (80, 443); 8080 if the reading shows none.
    /// </summary>
    public static int ApiPort(IReadOnlyCollection<GuestServiceDto> traefik)
    {
        var ports = traefik.Select(s => s.Port).Where(p => p > 0).Distinct().Order().ToList();
        return ports.Contains(TraefikApiPort) ? TraefikApiPort : ports.Where(p => !_WebPorts.Contains(p)).Select(p => (int?)p).FirstOrDefault() ?? TraefikApiPort;
    }

    /// <summary>Hosts set aside from detection, read from the setting (separated by commas, spaces or semicolons).</summary>
    public static IReadOnlyList<string> IgnoredHosts(string? setting) =>
        [.. (setting ?? "").Split([',', ';', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    ///     Setting of the set-aside hosts, with that of a deleted proxy added (only once); null if it was already there. Beyond
    ///     <paramref name="maxLength" /> characters (limit of the setting), the oldest ones are removed: the deletion never ends
    ///     in error because of a setting that is too long.
    /// </summary>
    public static string? WithIgnored(string? setting, string address, int maxLength = int.MaxValue)
    {
        var host = Host(address);
        var hosts = IgnoredHosts(setting);
        if (host.Length == 0 || hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
            return null;
        var kept = hosts.Append(host).ToList();
        while (kept.Count > 1 && string.Join(", ", kept).Length > maxLength)
            kept.RemoveAt(0);
        return string.Join(", ", kept);
    }

    private static string Note(GuestServicesDto guest) => $"Détecté sur la VM {guest.Name} ({guest.VmId.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>Host of a declared address ("http://192.0.2.10:8080" → "192.0.2.10", "10.0.42.201" as is).</summary>
    public static string Host(string address)
    {
        var text = address.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return uri.Host;
        var colon = text.LastIndexOf(':');
        return colon > 0 && text.IndexOf(':', StringComparison.Ordinal) == colon ? text[..colon] : text;
    }
}
