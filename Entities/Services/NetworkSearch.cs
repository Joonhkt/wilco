using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Search of the Network report (pure core, tested): VMs, nodes, PBS, devices, unknown gateways, VLANs, networks and tunnels, by name, IP,
///     network, bridge, VM or VLAN number, tag. Each word must be found (case and accents ignored); a complete IP address
///     also finds the VLANs, networks and tunnels that contain it.
/// </summary>
public static class NetworkSearch
{
    private static readonly CompareInfo _Compare = CultureInfo.InvariantCulture.CompareInfo;
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>Key of a VLAN zone of the diagram (datacenter, VLAN, bridge).</summary>
    public static string ZoneKey(NetworkVlanDto vlan) => $"{vlan.DatacenterId}/{vlan.Tag}/{vlan.Bridge}";

    /// <summary>Displayed name of a VLAN: "dmz (VLAN 20)", "VLAN 20", "no VLAN · vmbr0".</summary>
    public static string VlanText(NetworkVlanDto vlan) =>
        vlan.Tag is { } tag && vlan.Name != F(Messages.Network_Vlan_Default, tag) ? F(Messages.Network_Search_VlanNamed, vlan.Name, tag) : vlan.Name;

    /// <summary>
    ///     Results, closest first: name or address equal to the searched text, then starting with it, then containing it, then
    ///     the networks that contain the address. <paramref name="datacenterId" />: only this datacenter (devices: always).
    /// </summary>
    public static IReadOnlyList<NetworkSearchHit> Find(NetworkReportDto report, string? query, string? datacenterId = null)
    {
        var text = (query ?? "").Trim();
        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
            return [];

        var hits = new Hits(report, text, terms, datacenterId);
        AddVlans(report, hits);
        AddHosts(report, hits);
        AddNetworks(report, hits);
        AddDevices(report, hits);
        AddUnknownGateways(report, hits);
        AddTunnels(report, hits);
        AddUnifi(report, hits);
        return hits.Sorted();
    }

    /// <summary>VMs of the VLANs, then the VLAN itself (and those that contain the searched address).</summary>
    private static void AddVlans(NetworkReportDto report, Hits hits)
    {
        foreach (var vlan in report.Vlans.Where(v => hits.InDc(v.DatacenterId)))
        {
            var zone = ZoneKey(vlan);
            var vlanText = VlanText(vlan);
            var bridges = string.Join(", ", vlan.Bridges);
            foreach (var guest in vlan.Guests)
            {
                var kind = guest.Type == GuestType.Lxc ? "CT" : "VM";
                var id = guest.VmId.ToString(CultureInfo.InvariantCulture);
                hits.Add(new NetworkSearchHit
                    {
                        Kind = NetworkSearchKind.Guest, Name = guest.Name, Ip = guest.Ip, DatacenterId = vlan.DatacenterId, VmId = guest.VmId,
                        GuestType = guest.Type, Zone = zone,
                        Where = Join(hits.Site(vlan.DatacenterId), vlanText, bridges, F(Messages.Network_Search_GuestOn, kind, id, guest.Node))
                    },
                    guest.Name, guest.Ip, id, $"{kind} {id}", guest.Node, guest.Detail, vlan.Name, hits.Site(vlan.DatacenterId));
            }

            var vlanHit = new NetworkSearchHit
            {
                Kind = NetworkSearchKind.Vlan, Name = vlanText, Ip = vlan.Network, DatacenterId = vlan.DatacenterId, Zone = zone,
                Where = Join(hits.Site(vlan.DatacenterId), vlan.Gateway is not { } g ? null
                    : vlan.GatewayName is { } n ? F(Messages.Network_Search_GatewayNamed, g, n) : F(Messages.Network_Search_Gateway, g),
                    bridges, F(Messages.Network_Search_Guests, vlan.Guests.Count))
            };
            hits.Add(vlanHit, vlan.Name, vlan.Tag is { } tag ? F(Messages.Network_Vlan_Default, tag) : null, vlan.Network, vlan.Gateway, vlan.GatewayName, bridges);
            hits.AddContaining(vlanHit, [vlan.Network]);
        }
    }

    /// <summary>Nodes and PBS.</summary>
    private static void AddHosts(NetworkReportDto report, Hits hits)
    {
        foreach (var host in report.Hosts.Where(h => hits.InDc(h.DatacenterId)))
        {
            hits.Add(new NetworkSearchHit
                {
                    Kind = host.Kind == NetworkHostKind.Pbs ? NetworkSearchKind.Pbs : NetworkSearchKind.Node, Name = host.Name, Ip = host.Ip,
                    DatacenterId = host.DatacenterId, ServerId = host.ServerId,
                    Where = Join(host.DatacenterName ?? Messages.Network_Site_NoDatacenter, host.Network, host.Interface, Gateway(host.Gateway))
                },
                host.Name, host.Ip, host.Network, host.Interface, host.Gateway, host.Kind == NetworkHostKind.Pbs ? Messages.Network_Kind_Pbs : Messages.Network_Kind_Node);
        }
    }

    /// <summary>Site networks (and those that contain the searched address).</summary>
    private static void AddNetworks(NetworkReportDto report, Hits hits)
    {
        foreach (var site in report.Sites.Where(s => hits.InDc(s.Id)))
            foreach (var segment in site.Segments.Where(s => s.Network is not null))
            {
                var hit = new NetworkSearchHit
                {
                    Kind = NetworkSearchKind.Network, Name = segment.Main ? F(Messages.Network_Search_MainNetwork, site.Name) : segment.Title, Ip = segment.Network,
                    DatacenterId = site.Id == "" ? null : site.Id,
                    Where = Join(site.Name, segment.Interface, Gateway(segment.Gateway), F(Messages.Network_Search_Hosts, segment.Hosts.Count))
                };
                hits.Add(hit, segment.Network, segment.Interface);
                hits.AddContaining(hit, [segment.Network]);
            }
    }

    /// <summary>Declared devices (all datacenters).</summary>
    private static void AddDevices(NetworkReportDto report, Hits hits)
    {
        foreach (var device in report.Devices)
            hits.Add(new NetworkSearchHit
                {
                    Kind = NetworkSearchKind.Device, Name = device.Name, Ip = device.Ip, Where = Join(NetworkReport.RoleText(device.Role), device.Description)
                },
                device.Name, device.Ip, device.Description, NetworkReport.RoleText(device.Role));
    }

    /// <summary>Passerelles inconnues.</summary>
    private static void AddUnknownGateways(NetworkReportDto report, Hits hits)
    {
        foreach (var gateway in report.Gateways.Where(g => g.Kind == NetworkGatewayKind.Unknown && (hits.DatacenterId is null || g.DatacenterIds.Contains(hits.DatacenterId))))
            hits.Add(new NetworkSearchHit
                {
                    Kind = NetworkSearchKind.Gateway, Name = Messages.Network_Search_UnknownGateway, Ip = gateway.Ip, DatacenterId = gateway.DatacenterIds.Count > 0 ? gateway.DatacenterIds[0] : null,
                    Where = Join(string.Join(", ", gateway.DatacenterIds.Select(hits.Site)), gateway.Hosts.Count > 0 ? F(Messages.Network_Search_ExitOf, string.Join(", ", gateway.Hosts)) : null)
                },
                gateway.Ip, Messages.Network_Search_UnknownGateway);
    }

    /// <summary>Declared tunnels, then those read on the firewalls or through UniFi, undeclared.</summary>
    private static void AddTunnels(NetworkReportDto report, Hits hits)
    {
        foreach (var tunnel in report.Tunnels.Where(t => hits.DatacenterId is null || t.DatacenterA == hits.DatacenterId || t.DatacenterB == hits.DatacenterId))
        {
            var record = tunnel.Record;
            var hit = new NetworkSearchHit
            {
                Kind = NetworkSearchKind.Tunnel, Name = record.Name, DatacenterId = tunnel.DatacenterA ?? tunnel.DatacenterB,
                Where = $"{tunnel.EndpointALabel} ⇄ {tunnel.EndpointBLabel}"
            };
            hits.Add(hit, [record.Name, record.EndpointA, record.EndpointB, tunnel.EndpointALabel, tunnel.EndpointBLabel, record.Notes, .. record.NetworksA, .. record.NetworksB]);
            hits.AddContaining(hit, record.NetworksA.Concat(record.NetworksB));
        }

        // Tunnels read on the firewalls or through UniFi, undeclared.
        foreach (var tunnel in report.ObservedTunnels.Where(t => t.DeclaredId is null && (hits.DatacenterId is null || t.DatacenterA == hits.DatacenterId || t.DatacenterB == hits.DatacenterId)))
        {
            var hit = new NetworkSearchHit
            {
                Kind = NetworkSearchKind.Tunnel, Name = tunnel.Name, DatacenterId = tunnel.DatacenterA ?? tunnel.DatacenterB,
                Where = Join(NetworkReport.TunnelStateText(tunnel.State), string.Join(", ", tunnel.Sightings.Select(s => s.SourceName).Distinct()))
            };
            hits.Add(hit, [tunnel.Name, .. tunnel.Sightings.Select(s => s.Tunnel.RemoteAddress), .. tunnel.LocalNetworks, .. tunnel.RemoteNetworks]);
            hits.AddContaining(hit, tunnel.LocalNetworks.Concat(tunnel.RemoteNetworks));
        }
    }

    /// <summary>Appareils UniFi.</summary>
    private static void AddUnifi(NetworkReportDto report, Hits hits)
    {
        foreach (var unifi in report.UnifiDevices.Where(d => hits.DatacenterId is null || d.DatacenterId == hits.DatacenterId))
        {
            var device = unifi.Device;
            hits.Add(new NetworkSearchHit
                {
                    Kind = NetworkSearchKind.Unifi, Name = device.Name, Ip = device.Ip, DatacenterId = unifi.DatacenterId,
                    Where = Join(hits.Site(unifi.DatacenterId), NetworkReport.UnifiKindText(device.Kind), device.Model, device.Online ? null : Messages.Network_Unifi_Offline)
                },
                device.Name, device.Ip, device.Model, device.Mac, NetworkReport.UnifiKindText(device.Kind), "UniFi");
        }
    }

    /// <summary>Results in progress, with the common rules: each word found, network that contains the address, datacenter filter.</summary>
    private sealed class Hits(NetworkReportDto report, string text, string[] terms, string? datacenterId)
    {
        private readonly Dictionary<string, string> _Sites = report.Sites.ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);
        private readonly string? _Ip = NetworkAddress.Ip(text) is null ? null : text;
        private readonly List<(NetworkSearchHit Hit, int Rank)> _Hits = [];

        public string? DatacenterId => datacenterId;

        public string? Site(string? id) => id is null ? null : _Sites.GetValueOrDefault(id, id);

        public bool InDc(string? id) => datacenterId is null || id == datacenterId;

        public void Add(NetworkSearchHit hit, params string?[] fields)
        {
            if (Matches(terms, fields))
                _Hits.Add((hit, Rank(text, hit)));
        }

        public void AddContaining(NetworkSearchHit hit, IEnumerable<string?> networks)
        {
            if (_Ip is not null && networks.Any(n => n is not null && n.Contains('/', StringComparison.Ordinal) && NetworkAddress.Contains(n, _Ip))
                                && !_Hits.Any(h => h.Hit.Kind == hit.Kind && h.Hit.Name == hit.Name && h.Hit.DatacenterId == hit.DatacenterId && h.Hit.Zone == hit.Zone))
                _Hits.Add((hit with { Contains = true }, 3));
        }

        public IReadOnlyList<NetworkSearchHit> Sorted() =>
            _Hits.OrderBy(h => h.Rank).ThenBy(h => h.Hit.Kind).ThenBy(h => h.Hit.Name, StringComparer.CurrentCultureIgnoreCase).Select(h => h.Hit).ToList();
    }

    /// <summary>Each word is found in at least one field.</summary>
    private static bool Matches(string[] terms, string?[] fields) =>
        terms.All(t => fields.Any(f => f is not null && _Compare.IndexOf(f, t, Options) >= 0));

    /// <summary>0: name or address equal to the text; 1: starts with it; 2: the rest.</summary>
    private static int Rank(string text, NetworkSearchHit hit)
    {
        string?[] keys = [hit.Name, hit.Ip, hit.VmId?.ToString(CultureInfo.InvariantCulture)];
        if (keys.Any(k => k is not null && _Compare.Compare(k, text, Options) == 0))
            return 0;
        return keys.Any(k => k is not null && _Compare.IsPrefix(k, text, Options)) ? 1 : 2;
    }

    private static string? Gateway(string? ip) => ip is null ? null : F(Messages.Network_Search_Gateway, ip);

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
