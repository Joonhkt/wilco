using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     UniFi controller (pure core, tested): responses of the official "Network Integration" v1 API (sites, devices, clients, site-to-site
///     VPNs; envelope <c>{ offset, limit, count, totalCount, data }</c>) and of the classic API (<c>{ meta, data }</c>: stat/sta for the
///     port of wired clients, rest/networkconf for networks and configured site-to-site VPNs).
/// </summary>
public static class UnifiParsers
{
    /// <summary>
    ///     Site whose internal reference ("default"), name or identifier is the one given: its identifier (official API) and its
    ///     internal reference (classic API); null if absent.
    /// </summary>
    public static (string Id, string Reference)? Site(JsonElement sites, string site) =>
        FirewallParsers.Data(sites)
            .Where(s => string.Equals(FirewallParsers.Text(s, "internalReference"), site, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(FirewallParsers.Text(s, "name"), site, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(FirewallParsers.Text(s, "id"), site, StringComparison.OrdinalIgnoreCase))
            .Where(s => FirewallParsers.Text(s, "id") is not null)
            .Select(s => ((string Id, string Reference)?)(FirewallParsers.Text(s, "id")!, FirewallParsers.Text(s, "internalReference") ?? site))
            .FirstOrDefault();

    /// <summary>Total announced by a page of the official API ("totalCount"), and the number of elements of this page.</summary>
    public static (int Count, int Total) Page(JsonElement page) =>
        (FirewallParsers.Data(page).Count(), (int)(FirewallParsers.Long(page, "totalCount") ?? FirewallParsers.Data(page).Count()));

    /// <summary>Devices: name, model, addresses, state (ONLINE…), firmware version, kind (features, otherwise model).</summary>
    public static IReadOnlyList<UnifiDeviceReading> Devices(JsonElement page) =>
        FirewallParsers.Data(page).Select(d =>
        {
            var model = FirewallParsers.Text(d, "model");
            var state = FirewallParsers.Text(d, "state");
            return new UnifiDeviceReading
            {
                Id = FirewallParsers.Text(d, "id") ?? FirewallParsers.Text(d, "macAddress") ?? "?",
                Name = FirewallParsers.Text(d, "name") ?? model ?? FirewallParsers.Text(d, "macAddress") ?? "?",
                Model = model,
                Kind = Kind(FirewallParsers.Array(d, "features").Select(f => f.ValueKind == JsonValueKind.String ? f.GetString() : null).OfType<string>().ToList(), model),
                Ip = FirewallParsers.Text(d, "ipAddress"),
                Mac = Mac(FirewallParsers.Text(d, "macAddress")),
                State = state,
                Online = string.Equals(state, "ONLINE", StringComparison.OrdinalIgnoreCase),
                Version = FirewallParsers.Text(d, "firmwareVersion") ?? FirewallParsers.Text(d, "version")
            };
        }).ToList();

    /// <summary>Kind of a device: by its features ("gateway", "switching", "accessPoint"), otherwise by the prefix of its model.</summary>
    public static UnifiDeviceKind Kind(IReadOnlyList<string> features, string? model)
    {
        if (features.Any(f => f.Equals("gateway", StringComparison.OrdinalIgnoreCase) || f.Equals("routing", StringComparison.OrdinalIgnoreCase)))
            return UnifiDeviceKind.Gateway;
        var name = (model ?? "").Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        if (name.StartsWith("UDM", StringComparison.Ordinal) || name.StartsWith("UXG", StringComparison.Ordinal) || name.StartsWith("USG", StringComparison.Ordinal)
            || name.StartsWith("UCG", StringComparison.Ordinal) || name.StartsWith("UDR", StringComparison.Ordinal) || name.StartsWith("UDW", StringComparison.Ordinal))
            return UnifiDeviceKind.Gateway;
        if (features.Any(f => f.Equals("accessPoint", StringComparison.OrdinalIgnoreCase)) || name.StartsWith("U6", StringComparison.Ordinal)
            || name.StartsWith("U7", StringComparison.Ordinal) || name.StartsWith("UAP", StringComparison.Ordinal) || name.StartsWith("UAL", StringComparison.Ordinal))
            return UnifiDeviceKind.AccessPoint;
        if (features.Any(f => f.Equals("switching", StringComparison.OrdinalIgnoreCase)) || name.StartsWith("USW", StringComparison.Ordinal)
            || name.StartsWith("US-", StringComparison.Ordinal) || name.StartsWith("US8", StringComparison.Ordinal) || name.StartsWith("US16", StringComparison.Ordinal)
            || name.StartsWith("US24", StringComparison.Ordinal) || name.StartsWith("US48", StringComparison.Ordinal))
            return UnifiDeviceKind.Switch;
        return UnifiDeviceKind.Other;
    }

    /// <summary>Clients of the official API: type (WIRED, WIRELESS, VPN…), name, addresses, device it is plugged into.</summary>
    public static IReadOnlyList<UnifiClientReading> Clients(JsonElement page) =>
        FirewallParsers.Data(page)
            .Where(c => FirewallParsers.Text(c, "macAddress") is not null)
            .Select(c => new UnifiClientReading
            {
                Mac = Mac(FirewallParsers.Text(c, "macAddress"))!,
                Ip = FirewallParsers.Text(c, "ipAddress"),
                Name = FirewallParsers.Text(c, "name"),
                Wired = !string.Equals(FirewallParsers.Text(c, "type"), "WIRELESS", StringComparison.OrdinalIgnoreCase),
                UplinkDeviceId = FirewallParsers.Text(c, "uplinkDeviceId")
            })
            .ToList();

    /// <summary>
    ///     Ports of wired clients read through the classic API (stat/sta: "sw_mac", "sw_port") added to the clients of the official API;
    ///     a client seen only by the classic API is added.
    /// </summary>
    public static IReadOnlyList<UnifiClientReading> WithPorts(IReadOnlyList<UnifiClientReading> clients, JsonElement classic)
    {
        var ports = FirewallParsers.Data(classic)
            .Where(c => FirewallParsers.Text(c, "mac") is not null)
            .Select(c => new UnifiClientReading
            {
                Mac = Mac(FirewallParsers.Text(c, "mac"))!,
                Ip = FirewallParsers.Text(c, "ip"),
                Name = FirewallParsers.Text(c, "name") ?? FirewallParsers.Text(c, "hostname"),
                Wired = FirewallParsers.Bool(c, "is_wired"),
                UplinkMac = Mac(FirewallParsers.Text(c, "sw_mac")),
                Port = FirewallParsers.Long(c, "sw_port") is { } port ? (int)port : null
            })
            .GroupBy(c => c.Mac, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var merged = clients.Select(c => ports.TryGetValue(c.Mac, out var p)
            ? c with { Port = p.Port, UplinkMac = p.UplinkMac, Ip = c.Ip ?? p.Ip, Name = c.Name ?? p.Name }
            : c).ToList();
        merged.AddRange(ports.Values.Where(p => clients.All(c => c.Mac != p.Mac)));
        return merged;
    }

    /// <summary>Networks of the site (rest/networkconf, "purpose" corporate): "ip_subnet" gives the address of the UniFi gateway.</summary>
    public static IReadOnlyList<UnifiNetworkReading> Networks(JsonElement networkconf) =>
        FirewallParsers.Data(networkconf)
            .Where(n => FirewallParsers.Text(n, "purpose") is "corporate" or "guest" && FirewallParsers.Text(n, "ip_subnet") is not null
                                                                                && !(n.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.False))
            .Select(n => new UnifiNetworkReading(FirewallParsers.Text(n, "name") ?? "?", FirewallParsers.Text(n, "ip_subnet")!,
                FirewallParsers.Bool(n, "vlan_enabled") && FirewallParsers.Long(n, "vlan") is { } vlan ? (int)vlan : null))
            .ToList();

    /// <summary>
    ///     Configured site-to-site VPNs (rest/networkconf, "purpose" site-vpn): name, peer, remote networks; state unknown (read afterwards
    ///     through the official API), not established if disabled.
    /// </summary>
    public static IReadOnlyList<TunnelReading> ConfiguredVpns(JsonElement networkconf) =>
        FirewallParsers.Data(networkconf)
            .Where(n => FirewallParsers.Text(n, "purpose") == "site-vpn")
            .Select(n => new TunnelReading
            {
                Name = FirewallParsers.Text(n, "name") ?? "?",
                LocalAddress = FirewallParsers.Text(n, "ipsec_local_ip"),
                RemoteAddress = FirewallParsers.Text(n, "ipsec_peer_ip") ?? FirewallParsers.Text(n, "openvpn_remote_host"),
                State = n.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.False ? TunnelState.Down : TunnelState.Unknown,
                Children =
                [
                    new TunnelChildReading
                    {
                        RemoteNetworks = FirewallParsers.Networks(FirewallParsers.Array(n, "remote_vpn_subnets").Select(s => s.ValueKind == JsonValueKind.String ? s.GetString() : null)),
                        State = TunnelState.Unknown
                    }
                ]
            })
            .ToList();

    /// <summary>
    ///     Site-to-site VPNs of the official API (GET …/sites/{site}/vpn/site-to-site-tunnels): name, state ("status" or "state"), peer,
    ///     networks on each side and duration, under the known field names; merged with those of the configuration (same name or same peer).
    /// </summary>
    public static IReadOnlyList<TunnelReading> Vpns(JsonElement page, IReadOnlyList<TunnelReading> configured)
    {
        var live = FirewallParsers.Data(page).Select(t => new TunnelReading
        {
            Name = FirewallParsers.Text(t, "name") ?? FirewallParsers.Text(t, "id") ?? "?",
            RemoteAddress = First(t, "remoteHost", "remoteAddress", "peerAddress", "remoteIp", "remoteGateway"),
            LocalAddress = First(t, "localHost", "localAddress", "localIp"),
            State = VpnState(First(t, "status", "state", "connectionState")),
            EstablishedSeconds = FirewallParsers.Long(t, "uptimeSeconds") ?? FirewallParsers.Long(t, "uptime"),
            BytesIn = FirewallParsers.Long(t, "rxBytes"),
            BytesOut = FirewallParsers.Long(t, "txBytes"),
            Children =
            [
                new TunnelChildReading
                {
                    LocalNetworks = Strings(t, "localNetworks", "localSubnets"), RemoteNetworks = Strings(t, "remoteNetworks", "remoteSubnets"),
                    State = VpnState(First(t, "status", "state", "connectionState"))
                }
            ]
        }).ToList();

        var merged = new List<TunnelReading>();
        foreach (var vpn in configured)
        {
            var match = live.FirstOrDefault(l => l.Name == vpn.Name || (l.RemoteAddress is not null && l.RemoteAddress == vpn.RemoteAddress));
            if (match is null)
            {
                merged.Add(vpn);
                continue;
            }

            live.Remove(match);
            var child = vpn.Children.Count > 0 ? vpn.Children[0] : new TunnelChildReading();
            var liveChild = match.Children.Count > 0 ? match.Children[0] : new TunnelChildReading();
            merged.Add(match with
            {
                LocalAddress = match.LocalAddress ?? vpn.LocalAddress,
                RemoteAddress = match.RemoteAddress ?? vpn.RemoteAddress,
                State = vpn.State == TunnelState.Down ? TunnelState.Down : match.State,
                Children =
                [
                    liveChild with
                    {
                        LocalNetworks = liveChild.LocalNetworks.Count > 0 ? liveChild.LocalNetworks : child.LocalNetworks,
                        RemoteNetworks = liveChild.RemoteNetworks.Count > 0 ? liveChild.RemoteNetworks : child.RemoteNetworks
                    }
                ]
            });
        }

        merged.AddRange(live);
        return merged;
    }

    /// <summary>State of a UniFi VPN: connected, connecting, otherwise disconnected; empty: unknown.</summary>
    public static TunnelState VpnState(string? state) => state?.Trim().ToUpperInvariant() switch
    {
        null or "" => TunnelState.Unknown,
        "CONNECTED" or "UP" or "ESTABLISHED" or "ONLINE" or "ACTIVE" => TunnelState.Up,
        "CONNECTING" or "PENDING" or "NEGOTIATING" => TunnelState.Connecting,
        _ => TunnelState.Down
    };

    /// <summary>MAC in lowercase, colon-separated.</summary>
    public static string? Mac(string? mac) =>
        string.IsNullOrWhiteSpace(mac) ? null : mac.Trim().Replace('-', ':').ToLowerInvariant();

    private static string? First(JsonElement item, params string[] names) =>
        names.Select(n => FirewallParsers.Text(item, n)).FirstOrDefault(v => v is not null);

    private static IReadOnlyList<string> Strings(JsonElement item, params string[] names) =>
        FirewallParsers.Networks(names.SelectMany(n => FirewallParsers.Array(item, n)).Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null));
}
