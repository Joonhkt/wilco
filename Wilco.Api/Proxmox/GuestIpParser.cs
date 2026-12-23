using System.Net;
using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     IP addresses of a VM / CT: QEMU agent (agent/network-get-interfaces → { result: [ { name, ip-addresses: [ { ip-address } ] } ] })
///     or interfaces of a container (lxc/{id}/interfaces → [ { name, inet: "10.0.0.5/24", inet6 } ]), with the interface of each one in the
///     VM. Loopback, link-local and container bridges (docker0, br-…, veth…) excluded, IPv4 first.
/// </summary>
internal static class GuestIpParser
{
    private static readonly string[] _LxcAddressKeys = ["inet", "inet6"];

    public static IReadOnlyList<string> FromAgent(JsonElement data) => AddressesFromAgent(data).Select(a => a.Address).ToList();

    public static IReadOnlyList<string> FromLxc(JsonElement data) => AddressesFromLxc(data).Select(a => a.Address).ToList();

    /// <summary>Addresses declared in the config of a container (ip=10.0.0.5/24; dhcp / manual ignored).</summary>
    public static IReadOnlyList<string> FromConfig(IEnumerable<string?> declared) =>
        Clean(declared.OfType<string>().Select(ip => new GuestIpAddress(ip.Split('/')[0], null))).Select(a => a.Address).ToList();

    /// <summary>Addresses seen by the QEMU agent, with the name of their interface in the VM (eth0, ens18…).</summary>
    public static IReadOnlyList<GuestIpAddress> AddressesFromAgent(JsonElement data)
    {
        var interfaces = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var result) ? result : data;
        if (interfaces.ValueKind != JsonValueKind.Array)
            return [];

        var addresses = new List<GuestIpAddress>();
        // Raw answer of the agent (fields missing, null or of another type depending on its version): what is not readable is ignored.
        foreach (var nic in PveJson.Objects(interfaces))
        {
            var name = Entities.Services.JsonRead.Str(nic, "name");
            if (nic.TryGetProperty("ip-addresses", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                addresses.AddRange(list.EnumerateArray()
                    .Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("ip-address", out var ip) && ip.ValueKind == JsonValueKind.String)
                    .Select(a => a.GetProperty("ip-address").GetString())
                    .OfType<string>()
                    .Select(a => new GuestIpAddress(a, name)));
            }
        }

        return Clean(addresses);
    }

    /// <summary>Addresses of a container's interfaces, with their name (eth0…).</summary>
    public static IReadOnlyList<GuestIpAddress> AddressesFromLxc(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Array)
            return [];

        var addresses = new List<GuestIpAddress>();
        foreach (var nic in PveJson.Objects(data))
        {
            var name = Entities.Services.JsonRead.Str(nic, "name");
            foreach (var key in _LxcAddressKeys)
            {
                if (nic.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text)
                    addresses.AddRange(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => new GuestIpAddress(a.Split('/')[0], name)));
            }
        }

        return Clean(addresses);
    }

    /// <summary>Addresses declared in the config of a container, with their config interface (net0…).</summary>
    public static IReadOnlyList<GuestIpAddress> AddressesFromConfig(IEnumerable<GuestNetwork> networks) =>
        Clean(networks.Where(n => n.Ip is not null).Select(n => new GuestIpAddress(n.Ip!.Split('/')[0], n.Key)));

    /// <summary>
    ///     Fixed addresses of the configuration, read without an agent: <c>ip=</c> of each network card of a container (netN) and <c>ip=</c> of
    ///     each cloud-init ipconfigN of a VM; dhcp, manual and auto ignored, without mask.
    /// </summary>
    public static IReadOnlyList<GuestIpAddress> ConfiguredAddresses(IEnumerable<GuestNetwork> networks, IReadOnlyDictionary<string, string> raw) =>
        Clean(AddressesFromConfig(networks).Concat(NetworkParsers.CloudInitIps(raw).Select(ip => new GuestIpAddress(ip, null))));

    private static List<GuestIpAddress> Clean(IEnumerable<GuestIpAddress> addresses) =>
        addresses
            .Select(a => IPAddress.TryParse(a.Address, out var ip) ? (Ip: ip, a.Interface) : (Ip: null, a.Interface))
            .Where(a => a.Ip is not null && !IsContainerBridge(a.Interface))
            .Where(a => !IPAddress.IsLoopback(a.Ip!) && !a.Ip!.IsIPv6LinkLocal && !IsIpv4LinkLocal(a.Ip) && !(a.Ip.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(a.Ip.MapToIPv4())))
            .OrderBy(a => a.Ip!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
            .Select(a => new GuestIpAddress(a.Ip!.ToString(), a.Interface))
            .GroupBy(a => a.Address, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

    /// <summary>Link-local IPv4 address (169.254.x.y): assigned on its own by a card without a network, never that of the VM.</summary>
    private static bool IsIpv4LinkLocal(IPAddress ip) =>
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.GetAddressBytes() is [169, 254, ..];

    /// <summary>
    ///     Bridge or virtual pair of a container engine in the VM (docker0, br-f350be1fdb12, veth…, virbr0): its address (172.17.0.1…) is that
    ///     of the internal network of the containers, not an address of the VM.
    /// </summary>
    private static bool IsContainerBridge(string? name) =>
        name is not null && (name.Equals("docker0", StringComparison.OrdinalIgnoreCase) || name.StartsWith("br-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("veth", StringComparison.OrdinalIgnoreCase) || name.StartsWith("virbr", StringComparison.OrdinalIgnoreCase));
}
