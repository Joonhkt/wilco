using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Readings of the Network report: PVE firewall rules and options, SDN VNets, remotes of a PBS, migration network of the cluster,
///     addresses declared by cloud-init. Answers in the real Proxmox format (0/1 booleans, fields absent when at their default).
/// </summary>
internal static class NetworkParsers
{
    /// <summary>GET …/firewall/rules: rules in the order of their position.</summary>
    public static IReadOnlyList<NetworkFirewallRule> Rules(JsonElement rules) =>
        rules.ValueKind != JsonValueKind.Array
            ? []
            : PveJson.Objects(rules)
                .Select(r => new NetworkFirewallRule
                {
                    Type = NodeParsers.Text(r, "type") ?? "in",
                    Action = NodeParsers.Text(r, "action") ?? "",
                    Enabled = NodeParsers.Flag(r, "enable"),
                    Source = NodeParsers.Text(r, "source"),
                    Dest = NodeParsers.Text(r, "dest"),
                    Dport = NodeParsers.Text(r, "dport"),
                    Proto = NodeParsers.Text(r, "proto"),
                    Macro = NodeParsers.Text(r, "macro"),
                    Comment = NodeParsers.Text(r, "comment"),
                    Pos = (int)(NodeParsers.Number(r, "pos") ?? 0),
                    Sport = NodeParsers.Text(r, "sport"),
                    Iface = NodeParsers.Text(r, "iface")
                })
                .OrderBy(r => r.Pos)
                .ToList();

    /// <summary>GET …/firewall/options: firewall enabled ("enable", absent: no) and input policy.</summary>
    public static (bool Enabled, string? PolicyIn) Options(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object ? (NodeParsers.Flag(options, "enable"), NodeParsers.Text(options, "policy_in")) : (false, null);

    /// <summary>GET …/firewall/options: output policy ("policy_out"); null: absent (ACCEPT by default) or unreadable.</summary>
    public static string? PolicyOut(JsonElement options) => options.ValueKind == JsonValueKind.Object ? NodeParsers.Text(options, "policy_out") : null;

    /// <summary>GET /cluster/sdn/vnets: name, alias, VLAN number (tag), zone.</summary>
    public static IReadOnlyList<NetworkVnet> Vnets(JsonElement vnets) =>
        vnets.ValueKind != JsonValueKind.Array
            ? []
            : vnets.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object && NodeParsers.Text(v, "vnet") is not null)
                .Select(v => new NetworkVnet(NodeParsers.Text(v, "vnet")!, NodeParsers.Text(v, "alias"),
                    NodeParsers.Number(v, "tag") is { } tag ? (int)tag : null, NodeParsers.Text(v, "zone")))
                .ToList();

    /// <summary>
    ///     GET /cluster/sdn/vnets?pending=1 (Network report): the configuration with its pending values, as without "pending", plus
    ///     the SDN state: a "new" VNet is marked as not yet applied (its bridge does not exist yet), a "deleted" VNet is removed.
    /// </summary>
    public static IReadOnlyList<NetworkVnet> PendingVnets(JsonElement vnets) =>
    [
        .. SdnParsers.VnetsAsListed(vnets).Where(v => v.Change != SdnChange.Deleted)
            .Select(v => new NetworkVnet(v.Name, v.Alias, v.Tag, v.Zone.Length == 0 ? null : v.Zone, NotApplied: v.Change == SdnChange.New))
    ];

    /// <summary>GET /cluster/sdn/vnets/{vnet}/subnets: network (cidr) and gateway of each subnet of the VNet.</summary>
    public static IReadOnlyList<NetworkVnetSubnet> Subnets(string vnet, JsonElement subnets) =>
        subnets.ValueKind != JsonValueKind.Array
            ? []
            : subnets.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object && NodeParsers.Text(s, "cidr") is not null)
                .Select(s => new NetworkVnetSubnet(vnet, NodeParsers.Text(s, "cidr")!, NodeParsers.Text(s, "gateway")))
                .ToList();

    /// <summary>GET /cluster/sdn/zones: name, type (vlan, simple, vxlan…) and node bridge that carries its VNets.</summary>
    public static IReadOnlyList<NetworkSdnZone> Zones(JsonElement zones) =>
        zones.ValueKind != JsonValueKind.Array
            ? []
            : zones.EnumerateArray().Where(z => z.ValueKind == JsonValueKind.Object && NodeParsers.Text(z, "zone") is not null)
                .Select(z => new NetworkSdnZone(NodeParsers.Text(z, "zone")!, NodeParsers.Text(z, "type"), NodeParsers.Text(z, "bridge")))
                .ToList();

    /// <summary>GET /config/remote (PBS): name, host, port.</summary>
    public static IReadOnlyList<NetworkPbsRemote> Remotes(JsonElement remotes) =>
        remotes.ValueKind != JsonValueKind.Array
            ? []
            : remotes.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object && NodeParsers.Text(r, "host") is not null)
                .Select(r => new NetworkPbsRemote(NodeParsers.Text(r, "name") ?? NodeParsers.Text(r, "host")!, NodeParsers.Text(r, "host")!,
                    NodeParsers.Number(r, "port") is { } port ? (int)port : null))
                .ToList();

    /// <summary>
    ///     Migration network of the cluster (GET /cluster/options, "migration"): "type=secure,network=10.0.199.0/24" string or
    ///     { type, network } object depending on the version; null without a dedicated network.
    /// </summary>
    public static string? MigrationNetwork(JsonElement options)
    {
        if (options.ValueKind != JsonValueKind.Object || !options.TryGetProperty("migration", out var migration))
            return null;
        if (migration.ValueKind == JsonValueKind.Object)
            return NodeParsers.Text(migration, "network");
        return migration.ValueKind == JsonValueKind.String ? Option(migration.GetString(), "network") : null;
    }

    /// <summary>Fixed addresses declared by cloud-init (ipconfig0: "ip=10.30.0.1/24,gw=10.30.0.254"; dhcp ignored).</summary>
    public static IReadOnlyList<string> CloudInitIps(IReadOnlyDictionary<string, string> config) =>
        config.Where(c => c.Key.StartsWith("ipconfig", StringComparison.Ordinal))
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => Option(c.Value, "ip"))
            .OfType<string>()
            .Where(ip => !ip.Equals("dhcp", StringComparison.OrdinalIgnoreCase))
            .Select(ip => ip.Split('/')[0])
            .ToList();

    /// <summary>Declared gateways: cloud-init (ipconfig0: "gw=10.30.0.254") and cards of a container (net0: "…,gw=10.0.120.1").</summary>
    public static IReadOnlyList<string> DeclaredGateways(IReadOnlyDictionary<string, string> config) =>
        config.Where(c => c.Key.StartsWith("ipconfig", StringComparison.Ordinal) || (c.Key.StartsWith("net", StringComparison.Ordinal) && c.Key[3..].All(char.IsAsciiDigit)))
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => Option(c.Value, "gw"))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Value of a "key=value" option of a comma-separated Proxmox string.</summary>
    private static string? Option(string? text, string key) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split('=', 2))
        .FirstOrDefault(p => p.Length == 2 && p[0] == key)?[1] is { Length: > 0 } value
            ? value
            : null;
}
