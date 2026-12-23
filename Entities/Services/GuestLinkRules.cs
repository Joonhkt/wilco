using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Link seen, before being named: addresses (or <see cref="GuestLinkRules.Internet" />), containers (empty: the VM itself), service
///     port, source, firewall that saw it, database, port before NAT.
/// </summary>
public sealed record LinkObservation(string FromAddress, string FromContainer, string ToAddress, string ToContainer, int Port, LinkSource Source,
    string SourceName = "", string? Database = null, int? NatPort = null);

/// <summary>Connection read on a firewall: client, server (after NAT), service port, original port before NAT (null: no NAT).</summary>
public sealed record FirewallConnection(string Source, string Destination, int Port, int? NatPort = null);

/// <summary>A box of the link diagram: its column (0: entry … 3: data and workstations) and its rank in the column.</summary>
public sealed record LinkBox(LinkEndDto End, int Column, int Row);

/// <summary>
///     Links between services: seen in a VM (established connections: inbound if the local port listens, otherwise outbound), in Docker
///     (dependencies of a Compose project), by a firewall (current connections: Stormshield, pfSense, conntrack); public addresses brought
///     back to "Internet"; layout of the diagram. Pure core, tested.
/// </summary>
public static class GuestLinkRules
{
    /// <summary>Address of an "Internet" end (any public address).</summary>
    public const string Internet = "internet";

    /// <summary>Columns of the diagram (from the entry to the data).</summary>
    public const int Columns = 4;

    /// <summary>Public address (IPv4 outside private networks, loopback, link-local, CGNAT, multicast).</summary>
    public static bool IsPublic(string? address) =>
        address is not null && (GuestServiceRules.PublicAddress([address]) == address
                                || (IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv4MappedToIPv6
                                    && (ip.GetAddressBytes()[0] & 0xE0) == 0x20));

    /// <summary>Gateway of a Docker bridge on the VM (172.16.0.0/12 ending in ".0.1", 172.17.0.1 by default).</summary>
    public static bool IsDockerBridge(string? address) =>
        IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [172, >= 16 and <= 31, 0, 1];

    /// <summary>Start of the ephemeral ports (Linux: 32768): an outbound connection to such a port is the return of an inbound one, not a service.</summary>
    private const int EphemeralPorts = 32768;

    /// <summary>
    ///     Links seen in a VM of address <paramref name="vmAddress" />: a connection whose local port listens is inbound (the client uses the
    ///     service), otherwise outbound (the VM uses the remote service). Ignored: loopback, connections to the VM itself, connections from an
    ///     interface other than the VM's (Docker bridge), dynamic remote port of an outbound one. Database of a PostgreSQL client seen in the
    ///     processes.
    /// </summary>
    public static IReadOnlyList<LinkObservation> FromVm(string? vmAddress, IReadOnlyCollection<string> ownAddresses, IReadOnlyCollection<int> listening,
        GuestProbe probe)
    {
        ArgumentNullException.ThrowIfNull(ownAddresses);
        ArgumentNullException.ThrowIfNull(listening);
        ArgumentNullException.ThrowIfNull(probe);
        if (string.IsNullOrEmpty(vmAddress))
            return [];
        var own = ownAddresses.Append(vmAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var links = new List<LinkObservation>();
        foreach (var c in probe.Connections)
        {
            // Docker bridge (gateway 172.16-31.x.0.1): internal traffic of a project, already seen by Docker, never a link of the VM.
            if (IsLoopback(c.PeerAddress) || own.Contains(c.PeerAddress) || !own.Contains(c.LocalAddress) || IsDockerBridge(c.LocalAddress))
                continue;
            if (listening.Contains(c.LocalPort))
            {
                var database = probe.DatabaseClients.Where(d => d.Address == c.PeerAddress).GroupBy(d => d.Database).OrderByDescending(g => g.Count())
                    .Select(g => g.Key).FirstOrDefault();
                links.Add(new LinkObservation(Outside(c.PeerAddress), "", vmAddress, "", c.LocalPort, LinkSource.Vm, Database: database));
            }
            else if (c.PeerPort < EphemeralPorts)
                links.Add(new LinkObservation(vmAddress, "", Outside(c.PeerAddress), "", c.PeerPort, LinkSource.Vm));
        }

        return [.. links.Distinct()];
    }

    /// <summary>
    ///     Links of a Docker Compose project: a container uses those it depends on (depends_on label), on their first port, with the database
    ///     named by their variables.
    /// </summary>
    public static IReadOnlyList<LinkObservation> FromDocker(string? vmAddress, GuestProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (string.IsNullOrEmpty(vmAddress))
            return [];
        var links = new List<LinkObservation>();
        foreach (var container in probe.Containers)
        {
            foreach (var dependency in container.DependsOn)
            {
                var target = probe.Containers.FirstOrDefault(c => c.Project == container.Project && c.Service == dependency);
                if (target is { Ports.Count: > 0 })
                    links.Add(new LinkObservation(vmAddress, container.Name, vmAddress, target.Name, target.Ports[0].ContainerPort, LinkSource.Docker,
                        Database: target.Databases.Count > 0 ? target.Databases[0] : null));
            }
        }

        return [.. links.Distinct()];
    }

    /// <summary>
    ///     Links seen by a firewall: kept if one end is a known VM (<paramref name="isVm" />), public addresses brought back to Internet, one
    ///     link per client, server and port.
    /// </summary>
    public static IReadOnlyList<LinkObservation> FromFirewall(string firewall, IEnumerable<FirewallConnection> connections, Func<string, bool> isVm)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(isVm);
        return
        [
            .. connections.Where(c => !IsLoopback(c.Source) && !IsLoopback(c.Destination) && (isVm(c.Source) || isVm(c.Destination)))
                .Select(c => new LinkObservation(Outside(c.Source), "", Outside(c.Destination), "", c.Port, LinkSource.Firewall, firewall, NatPort: c.NatPort))
                .Where(l => l.FromAddress != l.ToAddress)
                .Distinct()
        ];
    }

    /// <summary>
    ///     "conntrack -L -p tcp": established connections; the server is the source of the reply (after NAT), the original port kept if it
    ///     differs ("NAT 443 → 80").
    /// </summary>
    public static IReadOnlyList<FirewallConnection> ParseConntrack(string? text, int max = int.MaxValue)
    {
        var list = new List<FirewallConnection>();
        foreach (var line in (text ?? "").Split('\n'))
        {
            if (list.Count >= max)
                break;
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4 || tokens[0] != "tcp" || !tokens.Contains("ESTABLISHED"))
                continue;
            List<string> Values(string key) => [.. tokens.Where(t => t.StartsWith(key + "=", StringComparison.Ordinal)).Select(t => t[(key.Length + 1)..])];
            var (src, dst, dport, sport) = (Values("src"), Values("dst"), Values("dport"), Values("sport"));
            if (src.Count < 2 || dst.Count < 1 || dport.Count < 1 || sport.Count < 2 || !int.TryParse(dport[0], NumberStyles.None, CultureInfo.InvariantCulture, out var asked)
                || !int.TryParse(sport[1], NumberStyles.None, CultureInfo.InvariantCulture, out var served))
                continue;
            list.Add(new FirewallConnection(src[0], src[1], served, asked != served || dst[0] != src[1] ? asked : null));
        }

        return list;
    }

    /// <summary>"section_line" answer of MONITOR CONNECTION (Stormshield): src, dst, dstport per connection (TCP and analyzed protocols).</summary>
    public static IReadOnlyList<FirewallConnection> ParseStormshield(IEnumerable<IReadOnlyDictionary<string, string>> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return
        [
            .. lines.Where(l => l.GetValueOrDefault("proto") is not ("udp" or "icmp"))
                .Select(l => (Src: l.GetValueOrDefault("src"), Dst: l.GetValueOrDefault("dst"),
                    Port: int.TryParse(l.GetValueOrDefault("dstport"), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0))
                .Where(c => c.Src is { Length: > 0 } && c.Dst is { Length: > 0 } && c.Port > 0)
                .Select(c => new FirewallConnection(c.Src!, c.Dst!, c.Port))
        ];
    }

    /// <summary>
    ///     pfSense states (GET /api/v2/firewall/states): established TCP; "adresse:port (adresse:port)" when the firewall translates the address:
    ///     the private address is the real end, the port of the other one is the one before NAT.
    /// </summary>
    public static IReadOnlyList<FirewallConnection> ParsePfSense(JsonElement root)
    {
        var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) ? d : root;
        var list = new List<FirewallConnection>();
        if (data.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var state in data.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            string Text(string name) => JsonRead.Str(state, name) ?? "";
            if (!Text("protocol").StartsWith("tcp", StringComparison.OrdinalIgnoreCase) || !Text("state").Contains("ESTABLISHED", StringComparison.OrdinalIgnoreCase))
                continue;
            var (source, _) = PfEnd(Text("source"));
            var (destination, nat) = PfEnd(Text("destination"));
            if (source is null || destination is null)
                continue;
            list.Add(new FirewallConnection(source.Value.Address, destination.Value.Address, destination.Value.Port,
                nat is { } before && before != destination.Value.Port ? before : null));
        }

        return list;
    }

    /// <summary>
    ///     Column and rank of each box of the diagram: the column follows the longest chain of links leading to it (a box without an inbound
    ///     link on the left), bounded to <see cref="Columns" />; within a column, by name.
    /// </summary>
    public static IReadOnlyList<LinkBox> Layout(IReadOnlyList<GuestLinkDto> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        var ends = new Dictionary<string, LinkEndDto>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            ends.TryAdd(link.From.Key, link.From);
            ends.TryAdd(link.To.Key, link.To);
        }

        // Loops cut first (depth-first traversal from the boxes without an inbound link): a link going backwards does not count.
        var outgoing = links.Where(l => l.From.Key != l.To.Key).GroupBy(l => l.From.Key)
            .ToDictionary(g => g.Key, g => g.Select(l => l.To.Key).Distinct().ToList(), StringComparer.Ordinal);
        var targets = links.Where(l => l.From.Key != l.To.Key).Select(l => l.To.Key).ToHashSet(StringComparer.Ordinal);
        var incoming = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var (onPath, done) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

        void Visit(string key)
        {
            if (!done.Add(key))
                return;
            onPath.Add(key);
            foreach (var next in outgoing.GetValueOrDefault(key) ?? [])
            {
                if (onPath.Contains(next))
                    continue;
                (incoming.TryGetValue(next, out var list) ? list : incoming[next] = []).Add(key);
                Visit(next);
            }

            onPath.Remove(key);
        }

        foreach (var key in ends.Keys.Where(k => !targets.Contains(k)).Concat(ends.Keys))
            Visit(key);

        var depth = new Dictionary<string, int>(StringComparer.Ordinal);

        int Depth(string key)
        {
            if (depth.TryGetValue(key, out var known))
                return known;
            depth[key] = 0;
            return depth[key] = Math.Min(Columns - 1, (incoming.GetValueOrDefault(key) ?? []).Select(s => Depth(s) + 1).DefaultIfEmpty(0).Max());
        }

        return
        [
            .. ends.Values.Select(e => (End: e, Column: Depth(e.Key)))
                .GroupBy(e => e.Column)
                .SelectMany(g => g.OrderBy(e => e.End.Kind == LinkEndKind.Vm ? 1 : 0).ThenBy(e => e.End.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.End.Container, StringComparer.OrdinalIgnoreCase)
                    .Select((e, row) => new LinkBox(e.End, e.Column, row)))
                .OrderBy(b => b.Column).ThenBy(b => b.Row)
        ];
    }

    /// <summary>
    ///     Named addresses from Settings: "wilco=198.51.100.2, Guacamole=198.51.100.5" (commas, semicolons or lines); an entry without a valid
    ///     address is ignored.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NamedAddresses(string? setting)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in (setting ?? "").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var equal = entry.LastIndexOf('=');
            if (equal <= 0)
                continue;
            var (name, address) = (entry[..equal].Trim(), entry[(equal + 1)..].Trim());
            if (name.Length > 0 && IPAddress.TryParse(address, out var ip))
                names.TryAdd(ip.ToString(), name);
        }

        return names;
    }

    private static string Outside(string address) => IsPublic(address) ? Internet : address;

    private static bool IsLoopback(string address) =>
        IPAddress.TryParse(address, out var ip) ? IPAddress.IsLoopback(ip) || (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal) : address.Length == 0;

    /// <summary>"10.0.0.5:80 (203.0.113.10:443)": the private end, and the port of the other address (before NAT); null if unreadable.</summary>
    private static ((string Address, int Port)? End, int? NatPort) PfEnd(string text)
    {
        var parts = text.Replace("(", " ", StringComparison.Ordinal).Replace(")", " ", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(GuestProbeParser.Endpoint).OfType<(string Address, int Port)>().ToList();
        if (parts.Count == 0)
            return (null, null);
        if (parts.Count == 1)
            return (parts[0], null);
        var inside = parts.FirstOrDefault(p => !IsPublic(p.Address));
        var main = inside == default ? parts[0] : inside;
        // Same address twice ("10.0.0.5:80 (10.0.0.5:80)"): no NAT port (no more exception).
        var other = parts.FirstOrDefault(p => p != main);
        return other == default ? (main, null) : (main, other.Port);
    }
}
