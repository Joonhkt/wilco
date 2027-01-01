using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Datacenter firewall as it would be applied: enabled, input policy, rules, aliases, lists and groups, and the cluster
///     network (Proxmox's "local_network", null: unknown).
/// </summary>
public sealed record FirewallState(
    bool Enabled,
    string PolicyIn,
    IReadOnlyList<FirewallRuleDto> Rules,
    IReadOnlyList<FirewallAliasDto> Aliases,
    IReadOnlyList<FirewallIpSetDto> IpSets,
    IReadOnlyDictionary<string, IReadOnlyList<FirewallRuleDto>> Groups,
    string? LocalNetwork = null,
    bool HasCeph = false,
    string PolicyOut = "ACCEPT",
    IReadOnlyList<string>? BackupServers = null,
    bool InsecureMigration = false,
    IReadOnlyList<string>? NodeAddresses = null,
    IReadOnlyList<FirewallInterface>? Interfaces = null,
    IReadOnlyList<string>? CephNetworks = null,
    IReadOnlyList<IReadOnlyList<string>>? CorosyncLinks = null,
    string? DetectedNetwork = null,
    IReadOnlyList<string>? CephClusterNetworks = null);

/// <summary>
///     Interface of a node and its address ("10.0.0.1/24"): tells whether a rule limited to an interface ("-iface") affects a cluster flow
///     or not.
/// </summary>
public sealed record FirewallInterface(string Name, string Cidr);

/// <summary>
///     Datacenter firewall (Firewall tab), pure core, tested: wilco's access to the nodes (8006, 22) according to the rules, refusal of a
///     change that would cut it, access rules to add first, moving a rule and its fields in Proxmox format.
///     Cautious evaluation: active input rules in order (groups expanded), the first one that targets wilco's address and the port
///     decides, then the "management" list and the cluster network (open by default on 8006 and 22, as Proxmox does after the
///     rules), otherwise the input policy. The destination and the interface are not evaluated (wilco does not know which way it comes in);
///     an unreadable source or port, or a rule limited to a source port, does not count. Ceph: its ports (3300, 6789, 6800-7300) are not open by
///     default, a DROP input policy cuts it between the nodes without a rule from the cluster network.
/// </summary>
public static class ClusterFirewallRules
{
    public const int GuiPort = 8006;
    public const int SshPort = 22;

    /// <summary>Address list that Proxmox opens by default to the web interface and SSH when the firewall is active.</summary>
    public const string ManagementSet = "management";

    /// <summary>Alias through which Proxmox lets you replace the cluster network it detects.</summary>
    public const string LocalNetworkAlias = "local_network";

    /// <summary>Ports of the Ceph monitors (v2, v1): on the public network only (Ceph docs).</summary>
    private static readonly int[] _CephMonPorts = [3300, 6789];

    /// <summary>
    ///     Ports of the OSDs (6800-7300, each OSD of a host listens on several of them from 6800 up): on the public network (clients, MGR) and the
    ///     replication network (between OSDs); all checked, a rule that opens only 6800 cuts off the following OSDs.
    /// </summary>
    private static readonly int[] _CephOsdPorts = [.. Enumerable.Range(6800, 7300 - 6800 + 1)];

    /// <summary>Ceph ports checked: monitors (v2, v1) and the whole OSD range.</summary>
    private static readonly int[] _CephPorts = [3300, 6789, .. _CephOsdPorts];

    /// <summary>First corosync port (5405-5412, UDP), opened by default by Proxmox within the cluster network after the rules.</summary>
    public const int CorosyncPort = 5405;

    /// <summary>First port of unencrypted migration (60000-60050), never open by default.</summary>
    public const int MigrationPort = 60000;

    /// <summary>Port of Proxmox Backup Server, outgoing from the nodes.</summary>
    public const int BackupPort = 8007;

    /// <summary>Policies and actions of a rule.</summary>
    public static readonly IReadOnlyList<string> Policies = ["ACCEPT", "DROP", "REJECT"];

    /// <summary>Fields of a rule that Proxmox clears through "delete" when they are emptied.</summary>
    private static readonly string[] _Optional = ["macro", "source", "dest", "proto", "dport", "iface", "comment"];

    // ------------------------------------------------------------------ wilco's access

    /// <summary>wilco's access to the web interface (8006) and SSH (22) if the firewall were active with this state; unknown address: nothing is allowed.</summary>
    public static FirewallAccessDto Access(FirewallState state, string? wilcoAddress)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (ParseRange(wilcoAddress) is not { } address || address.Low != address.High)
            return new FirewallAccessDto { WilcoAddress = wilcoAddress };
        return new FirewallAccessDto
        {
            WilcoAddress = wilcoAddress, Gui = Allowed(state, address, GuiPort), Ssh = Allowed(state, address, SshPort)
        };
    }

    /// <summary>
    ///     Refusal of a change that would cut wilco's access: the firewall active after it would no longer let wilco reach the web interface or SSH,
    ///     although it could before (firewall off, or rules that let it through). Access that is already uncertain does not block a
    ///     change that does not make it worse. Null: nothing to object to.
    /// </summary>
    public static string? Lockout(FirewallState before, FirewallState after, string? wilcoAddress)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!after.Enabled)
            return null;
        var then = Access(before, wilcoAddress);
        var now = Access(after, wilcoAddress);
        var lostGui = !now.Gui && (!before.Enabled || then.Gui);
        var lostSsh = !now.Ssh && (!before.Enabled || then.Ssh);
        if (!lostGui && !lostSsh)
            return ClusterFlowsLost(before, after) is { Count: > 0 } lost
                ? string.Format(CultureInfo.CurrentCulture, Messages.Firewall_ClusterFlows, ObjectList.Values(lost))
                : null;
        if (wilcoAddress is null)
            return Messages.Firewall_Lockout_NoAddress;
        var what = lostGui && lostSsh ? Messages.Firewall_Lockout_Both : lostGui ? Messages.Firewall_Lockout_Gui : Messages.Firewall_Lockout_Ssh;
        return string.Format(CultureInfo.CurrentCulture, Messages.Firewall_Lockout, wilcoAddress, what);
    }

    /// <summary>
    ///     Flows the cluster needs that the firewall would cut after the change although they went through before (or firewall off):
    ///     API (8006), SSH (22) and corosync (UDP 5405-5412) between the nodes, Ceph (3300, 6789, 6800-7300) if the cluster has it, unencrypted
    ///     migration (60000-60050) if it is selected, Proxmox Backup Server (8007) outgoing to each backup server. Evaluated on
    ///     the final state (policies, groups, lists, aliases, rule order), at datacenter level as well as for a node (<see cref="NodeState" />).
    ///     Unknown cluster network: flows between nodes are not checked. wilco's access (8006, 22 from its address): <see cref="Lockout" />.
    /// </summary>
    public static IReadOnlyList<string> ClusterFlowsLost(FirewallState before, FirewallState after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!after.Enabled)
            return [];
        var lost = new List<string>();
        var pairs = Pairs(after);
        if (pairs.Count > 0)
        {
            Check(Messages.Firewall_Flow_Api, s => pairs.All(p => Allowed(s, p.From, p.To, GuiPort)));
            Check(Messages.Firewall_Flow_Ssh, s => pairs.All(p => Allowed(s, p.From, p.To, SshPort)));
        }

        // Corosync: each link (ring0, ring1…) between its addresses; unknown links: between the node addresses.
        var corosync = CorosyncPairs(after);
        if (corosync.Count > 0)
            Check(Messages.Firewall_Flow_Corosync, s => corosync.All(p => Allowed(s, p.From, p.To, CorosyncPort, "udp")
                                                                         && Allowed(s, p.From, p.To, CorosyncPort, "udp", outbound: true)));
        // Ceph (Ceph docs): monitors (3300, 6789) and MGR on the public network; OSDs (6800-7300) on the public and replication networks
        // (ceph.conf) when the nodes have an address there, otherwise between the node addresses.
        var cephMon = CephPairs(after, after.CephNetworks ?? []);
        var cephOsd = CephPairs(after, [.. after.CephNetworks ?? [], .. after.CephClusterNetworks ?? []]);
        if (after.HasCeph && cephMon.Count > 0)
            Check(Messages.Firewall_Flow_Ceph, s => _CephMonPorts.All(port => cephMon.All(p => Both(s, p, port)))
                                                     && _CephOsdPorts.All(port => cephOsd.All(p => Both(s, p, port))));
        // Proxmox does not open Ceph or migration by default for outgoing traffic: a DROP output policy cuts them too.
        if (after.InsecureMigration && pairs.Count > 0)
            Check(Messages.Firewall_Flow_Migration, s => pairs.All(p => Allowed(s, p.From, p.To, MigrationPort)
                                                                     && Allowed(s, p.From, p.To, MigrationPort, outbound: true)));

        var senders = Senders(after);
        foreach (var server in (after.BackupServers ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            if (ParseRange(server) is { } peer && peer.Low == peer.High)
                Check(string.Format(CultureInfo.CurrentCulture, Messages.Firewall_Flow_Backup, server),
                    s => senders.All(from => Allowed(s, from, peer, BackupPort, outbound: true)));
        return lost;

        void Check(string label, Func<FirewallState, bool> open)
        {
            if (!open(after) && (!before.Enabled || open(before)))
                lost.Add(label);
        }
    }

    /// <summary>wilco access rules that are missing (web interface, then SSH), to be placed first; none if the address is unknown.</summary>
    public static IReadOnlyList<FirewallRuleRequest> AccessRules(FirewallAccessDto access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.WilcoAddress is not { } address)
            return [];
        var rules = new List<FirewallRuleRequest>();
        if (!access.Gui)
            rules.Add(new FirewallRuleRequest
            {
                Type = "in", Action = "ACCEPT", Source = address, Proto = "tcp", Dport = GuiPort.ToString(CultureInfo.InvariantCulture),
                Comment = Messages.Firewall_AccessRule_Gui
            });
        if (!access.Ssh)
            rules.Add(new FirewallRuleRequest { Type = "in", Action = "ACCEPT", Source = address, Macro = "SSH", Comment = Messages.Firewall_AccessRule_Ssh });
        return rules;
    }

    /// <summary>
    ///     Access from <paramref name="source" /> (an address, or a whole network) to the port: the first input rule that targets it decides, then
    ///     the "management" list and the cluster network for 8006 and 22, otherwise the input policy.
    /// </summary>
    private static bool Allowed(FirewallState state, AddressRange source, int port) => Allowed(state, source, null, port, scoped: false);

    /// <summary>TCP flow of a pair allowed both incoming and outgoing.</summary>
    private static bool Both(FirewallState state, (AddressRange From, AddressRange To) pair, int port) =>
        Allowed(state, pair.From, pair.To, port) && Allowed(state, pair.From, pair.To, port, outbound: true);

    /// <summary>
    ///     Flow from <paramref name="from" /> to <paramref name="to" /> (an address, or a whole network when the nodes are unknown; null:
    ///     unknown) on the port. An accepting rule only counts if its source and destination cover the whole flow (and, between nodes
    ///     or outgoing, with no interface imposed); a blocking rule counts as soon as it touches part of it: a single peer cut off is enough.
    ///     Without <paramref name="scoped" /> (wilco's access), the destination and the interface are not read, as before.
    /// </summary>
    private static bool Allowed(FirewallState state, AddressRange? from, AddressRange? to, int port, string proto = "tcp", bool outbound = false,
        bool scoped = true)
    {
        foreach (var rule in Expand(state))
        {
            // Limited source port: wilco's is ephemeral, so the rule neither lets it through for certain nor always blocks it.
            if (rule.Type != (outbound ? "out" : "in") || !string.IsNullOrWhiteSpace(rule.Sport) || !PortCovers(rule, port, proto))
                continue;
            // Block limited to an interface that does not carry the flow (e.g. public bridge): it does not affect it. Unknown interfaces: counted.
            if (scoped && rule.Action is "DROP" or "REJECT" && !string.IsNullOrWhiteSpace(rule.Iface) && !IfaceCarries(state, rule.Iface, from, to))
                continue;
            var source = Match(rule.Source, from, state);
            var dest = scoped || outbound ? Match(rule.Dest, to, state) : Reach.All;
            switch (rule.Action)
            {
                case "ACCEPT" when source == Reach.All && dest == Reach.All && (!scoped || string.IsNullOrWhiteSpace(rule.Iface)):
                    return true;
                case "DROP" or "REJECT" when source is Reach.All or Reach.Part && dest is Reach.All or Reach.Part:
                    return false;
            }
        }

        var cluster = ParseRange(state.LocalNetwork);
        // Corosync: Proxmox opens it by default within the cluster network and to the addresses of each link (corosync.conf).
        if (outbound)
            return string.Equals(state.PolicyOut, "ACCEPT", StringComparison.Ordinal)
                   || (proto == "udp" && port == CorosyncPort && to is not null && ((cluster is not null && cluster.Contains(to)) || CorosyncPeer(state, to)));
        if (proto == "udp" && port == CorosyncPort && from is not null && ((cluster is not null && cluster.Contains(from)) || CorosyncPeer(state, from)))
            return true;
        if (proto == "tcp" && port is GuiPort or SshPort)
        {
            if (state.IpSets.FirstOrDefault(s => s.Name == ManagementSet) is { } management && from is not null && SetCovers(management, from, state))
                return true;
            if (cluster is not null && from is not null && cluster.Contains(from))
                return true;
        }

        return string.Equals(state.PolicyIn, "ACCEPT", StringComparison.Ordinal);
    }

    /// <summary>Share of a flow targeted by a source or destination field: all, part, nothing, or unknown (the flow has no address).</summary>
    private enum Reach
    {
        All,
        Part,
        None,
        Unknown
    }

    private static Reach Match(string? field, AddressRange? flow, FirewallState state)
    {
        if (string.IsNullOrWhiteSpace(field))
            return Reach.All;
        if (flow is null)
            return Reach.Unknown;
        if (SourceCovers(field, flow, state))
            return Reach.All;
        foreach (var item in field.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ranges = item.StartsWith('+')
                ? state.IpSets.FirstOrDefault(s => s.Name == Local(item[1..])) is { } set
                    ? set.Entries.Where(e => !e.NoMatch).Select(e => Resolve(e.Cidr, state))
                        .Where(r => r is not null && !set.Entries.Any(n => n.NoMatch && Resolve(n.Cidr, state) is { } x && x.Contains(r)))
                    : []
                : [Resolve(item, state)];
            if (ranges.Any(r => r is not null && r.Family == flow.Family && r.Low <= flow.High && r.High >= flow.Low))
                return Reach.Part;
        }

        return Reach.None;
    }

    /// <summary>
    ///     Node pairs whose flows matter: each node address to every other one; unknown nodes (or only one): the cluster network
    ///     to itself; nothing if both are missing.
    /// </summary>
    private static IReadOnlyList<(AddressRange From, AddressRange To)> Pairs(FirewallState state)
    {
        var nodes = NodeRanges(state);
        if (nodes.Count >= 2)
            return [.. from a in nodes from b in nodes where a != b select (a, b)];
        return ParseRange(state.LocalNetwork) is { } local ? [(local, local)] : [];
    }

    /// <summary>Addresses the backups start from: each node, otherwise the cluster network, otherwise unknown (null).</summary>
    private static IReadOnlyList<AddressRange?> Senders(FirewallState state)
    {
        var nodes = NodeRanges(state);
        if (nodes.Count > 0)
            return [.. nodes];
        return [ParseRange(state.LocalNetwork)];
    }

    /// <summary>An interface with this name has an address in the flow (source or destination); unknown interfaces or flow: yes (caution).</summary>
    private static bool IfaceCarries(FirewallState state, string iface, AddressRange? from, AddressRange? to)
    {
        if (state.Interfaces is not { Count: > 0 } interfaces || from is null || to is null)
            return true;
        return interfaces.Where(i => string.Equals(i.Name, iface.Trim(), StringComparison.Ordinal))
            .Select(i => ParseRange(i.Cidr)).OfType<AddressRange>().Any(net => Overlaps(net, from) || Overlaps(net, to));
    }

    private static bool Overlaps(AddressRange a, AddressRange b) => a.Family == b.Family && a.Low <= b.High && a.High >= b.Low;

    /// <summary>Pairs of each corosync link (at least two readable addresses); no known link: <see cref="Pairs" />.</summary>
    private static IReadOnlyList<(AddressRange From, AddressRange To)> CorosyncPairs(FirewallState state)
    {
        var pairs = new List<(AddressRange, AddressRange)>();
        foreach (var link in state.CorosyncLinks ?? [])
        {
            var hosts = link.Select(a => ParseRange(a)).OfType<AddressRange>().Where(r => r.Low == r.High).Distinct().ToList();
            pairs.AddRange(from a in hosts from b in hosts where a != b select (a, b));
        }

        return pairs.Count > 0 ? [.. pairs.Distinct()] : Pairs(state);
    }

    private static bool CorosyncPeer(FirewallState state, AddressRange address) =>
        (state.CorosyncLinks ?? []).SelectMany(l => l).Select(a => ParseRange(a)).Any(r => r is not null && r.Low == r.High && r.Contains(address));

    /// <summary>
    ///     Ceph pairs: on each network of ceph.conf, the node addresses that are in it (at least two), otherwise the network to itself
    ///     (only one); a network without any node address is not counted; nothing read: <see cref="Pairs" />.
    /// </summary>
    private static IReadOnlyList<(AddressRange From, AddressRange To)> CephPairs(FirewallState state, IEnumerable<string> networks)
    {
        var pairs = new List<(AddressRange, AddressRange)>();
        foreach (var network in networks.Select(n => ParseRange(n)).OfType<AddressRange>().Distinct())
        {
            var hosts = (state.Interfaces ?? []).Select(i => ParseRange(i.Cidr.Split('/')[0])).OfType<AddressRange>().Where(network.Contains).Distinct().ToList();
            if (hosts.Count >= 2)
                pairs.AddRange(from a in hosts from b in hosts where a != b select (a, b));
            else if (hosts.Count == 1)
                pairs.Add((network, network));
        }

        return pairs.Count > 0 ? [.. pairs.Distinct()] : Pairs(state);
    }

    /// <summary>Ceph networks read from ceph.conf ("public_network", "cluster_network", with a space or hyphen, several separated by commas).</summary>
    public static IReadOnlyList<string> CephNetworks(string? conf) => CephNetworks(conf, "public_network", "cluster_network");

    /// <summary>Ceph public network ("public_network"): clients, monitors, MGR and OSDs.</summary>
    public static IReadOnlyList<string> CephPublicNetworks(string? conf) => CephNetworks(conf, "public_network");

    /// <summary>Ceph replication network ("cluster_network"): between OSDs only.</summary>
    public static IReadOnlyList<string> CephClusterNetworks(string? conf) => CephNetworks(conf, "cluster_network");

    private static IReadOnlyList<string> CephNetworks(string? conf, params string[] keys)
    {
        var networks = new List<string>();
        foreach (var line in (conf ?? "").Split('\n'))
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2)
                continue;
            var key = parts[0].Trim().Replace(' ', '_').Replace('-', '_').ToLowerInvariant();
            if (keys.Contains(key, StringComparer.Ordinal))
                networks.AddRange(parts[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(n => ParseRange(n) is not null));
        }

        return [.. networks.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     State with other aliases: the cluster network follows the "local_network" alias (added, changed or deleted), otherwise the network
    ///     detected on the interfaces; an alias removed with no detected network: unknown network.
    /// </summary>
    public static FirewallState WithAliases(FirewallState state, IReadOnlyList<FirewallAliasDto> aliases)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(aliases);
        static FirewallAliasDto? Of(IEnumerable<FirewallAliasDto> list) =>
            list.FirstOrDefault(a => string.Equals(a.Name, LocalNetworkAlias, StringComparison.OrdinalIgnoreCase));
        var local = Of(aliases) is { } alias ? alias.Cidr
            : state.DetectedNetwork ?? (Of(state.Aliases) is null ? state.LocalNetwork : null);
        return state with { Aliases = aliases, LocalNetwork = local };
    }

    private static IReadOnlyList<AddressRange> NodeRanges(FirewallState state) =>
        [.. (state.NodeAddresses ?? []).Select(a => ParseRange(a)).OfType<AddressRange>().Where(r => r.Low == r.High).Distinct()];

    // ------------------------------------------------------------------ cluster network and Ceph

    /// <summary>
    ///     Cluster network as Proxmox determines it ("local_network"): the alias of that name if it exists, otherwise the network of the interface
    ///     that has the node's address; null if none has it.
    /// </summary>
    public static string? LocalNetwork(string? nodeAddress, IEnumerable<string?> interfaceCidrs, IReadOnlyList<FirewallAliasDto> aliases)
    {
        ArgumentNullException.ThrowIfNull(interfaceCidrs);
        ArgumentNullException.ThrowIfNull(aliases);
        if (aliases.FirstOrDefault(a => string.Equals(a.Name, LocalNetworkAlias, StringComparison.OrdinalIgnoreCase)) is { } alias)
            return alias.Cidr;
        if (ParseRange(nodeAddress) is not { } node)
            return null;
        foreach (var cidr in interfaceCidrs)
        {
            if (cidr?.Split('/') is not [_, var prefix] || ParseRange(cidr) is not { } range || !range.Contains(node))
                continue;
            var length = range.Family == AddressFamily.InterNetwork ? 4 : 16;
            var bytes = range.Low.ToByteArray(isUnsigned: true, isBigEndian: true);
            var padded = new byte[length];
            bytes.CopyTo(padded, length - bytes.Length);
            return $"{new IPAddress(padded)}/{prefix}";
        }

        return null;
    }

    /// <summary>
    ///     No rule opens Ceph (3300, 6789, 6800-7300) to the whole cluster network: a DROP or REJECT input policy would cut it between the
    ///     nodes. False if the cluster network is unknown (nothing to check).
    /// </summary>
    public static bool CephRuleMissing(FirewallState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (ParseRange(state.LocalNetwork) is not { } local)
            return false;
        var dropping = state with { PolicyIn = "DROP" };
        var pairs = Pairs(state);
        return _CephPorts.Any(port => pairs.Any(p => !Allowed(dropping, p.From, p.To, port)));
    }

    /// <summary>Ceph rule to place first: Proxmox's Ceph macro from the cluster network.</summary>
    public static FirewallRuleRequest CephRule(string localNetwork) =>
        new() { Type = "in", Action = "ACCEPT", Source = localNetwork, Macro = "Ceph", Comment = Messages.Firewall_CephRule_Comment };

    /// <summary>Active rules in order, each group rule replaced by the active rules of its group (unknown group: skipped).</summary>
    private static IEnumerable<FirewallRuleDto> Expand(FirewallState state)
    {
        foreach (var rule in state.Rules.Where(r => r.Enabled))
        {
            if (rule.Type != "group")
            {
                yield return rule;
                continue;
            }

            if (!state.Groups.TryGetValue(rule.Action, out var group))
                continue;
            foreach (var inner in group.Where(r => r.Enabled && r.Type != "group"))
                yield return inner;
        }
    }

    /// <summary>
    ///     Active rule that opens SSH to any address (incoming, accept, no source or 0.0.0.0/0, SSH macro or port 22 named): reported
    ///     in the Firewall tab of a VM. An "everything" rule is not counted (it does not target SSH).
    /// </summary>
    public static bool OpensSshToAll(FirewallRuleDto rule) =>
        rule is { Enabled: true, Type: "in", Action: "ACCEPT" }
        && (string.IsNullOrWhiteSpace(rule.Source) || rule.Source.Trim() is "0.0.0.0/0" or "::/0")
        && string.IsNullOrWhiteSpace(rule.Sport)
        && (!string.IsNullOrWhiteSpace(rule.Macro) || !string.IsNullOrWhiteSpace(rule.Dport))
        && PortCovers(rule, SshPort);

    /// <summary>
    ///     Change that would close the application's own VM: none of its ports lets anyone in any more although one did before (or
    ///     firewall off). A rule limited to some sources counts as open: only a port nobody can reach any more is refused.
    /// </summary>
    public static bool ClosesOwnPorts(FirewallState before, FirewallState after, IReadOnlyCollection<int> ports)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(ports);
        return after.Enabled && !ports.Any(p => LetsSomeoneIn(after, p)) && (!before.Enabled || ports.Any(p => LetsSomeoneIn(before, p)));
    }

    /// <summary>First input rule that opens the port to someone, or blocks it for everyone; otherwise the input policy.</summary>
    private static bool LetsSomeoneIn(FirewallState state, int port)
    {
        foreach (var rule in Expand(state))
        {
            if (rule.Type != "in" || !string.IsNullOrWhiteSpace(rule.Sport) || !PortCovers(rule, port))
                continue;
            if (rule.Action == "ACCEPT")
                return true;
            if (string.IsNullOrWhiteSpace(rule.Source) && string.IsNullOrWhiteSpace(rule.Dest) && string.IsNullOrWhiteSpace(rule.Iface))
                return false;
        }

        return string.Equals(state.PolicyIn, "ACCEPT", StringComparison.Ordinal);
    }

    private static bool PortCovers(FirewallRuleDto rule, int port, string flowProto = "tcp")
    {
        if (!string.IsNullOrWhiteSpace(rule.Macro))
            return flowProto == "tcp" && rule.Macro.Trim().ToUpperInvariant() switch
            {
                "SSH" => port == SshPort,
                "HTTP" => port == 80,
                "HTTPS" => port == 443,
                "WEB" => port is 80 or 443,
                "CEPH" => port is 3300 or 6789 or >= 6800 and <= 7300,
                _ => false
            };
        var proto = rule.Proto?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(proto))
            return true;
        if (flowProto == "udp" ? proto is not ("udp" or "17") : proto is not ("tcp" or "6"))
            return false;
        if (string.IsNullOrWhiteSpace(rule.Dport))
            return true;
        return rule.Dport.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(part =>
        {
            var bounds = part.Split(':');
            if (bounds.Length == 1)
                return Port(bounds[0]) == port;
            return bounds.Length == 2 && Port(bounds[0]) is { } low && Port(bounds[1]) is { } high && port >= low && port <= high;
        });
    }

    private static int? Port(string text) => text switch
    {
        "ssh" => SshPort,
        _ => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null
    };

    /// <summary>Empty source: all; otherwise one of the addresses, networks, ranges, aliases ("dc/name") or lists ("+dc/name") covers it.</summary>
    private static bool SourceCovers(string? source, AddressRange wilcoAddress, FirewallState state)
    {
        if (string.IsNullOrWhiteSpace(source))
            return true;
        foreach (var item in source.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.StartsWith('+'))
            {
                if (state.IpSets.FirstOrDefault(s => s.Name == Local(item[1..])) is { } set && SetCovers(set, wilcoAddress, state))
                    return true;
                continue;
            }

            if (Resolve(item, state) is { } range && range.Contains(wilcoAddress))
                return true;
        }

        return false;
    }

    /// <summary>One entry of the list covers the address and no "nomatch" entry excludes it.</summary>
    private static bool SetCovers(FirewallIpSetDto set, AddressRange wilcoAddress, FirewallState state) =>
        set.Entries.Any(e => !e.NoMatch && Resolve(e.Cidr, state) is { } range && range.Contains(wilcoAddress))
        && !set.Entries.Any(e => e.NoMatch && Resolve(e.Cidr, state) is { } range && range.Contains(wilcoAddress));

    private static AddressRange? Resolve(string item, FirewallState state) =>
        ParseRange(item, allowDash: true)
        ?? (state.Aliases.FirstOrDefault(a => string.Equals(a.Name, Local(item), StringComparison.OrdinalIgnoreCase)) is { } alias ? ParseRange(alias.Cidr) : null);

    // ------------------------------------------------------------------ aliases and lists still referenced

    /// <summary>
    ///     What still refers to the alias (source or destination of a datacenter or group rule, entry of an address list):
    ///     "rule 3", "group web, rule 1", "list admins". Deleting it would make these rules wrong (Proxmox ignores them).
    /// </summary>
    public static IReadOnlyList<string> AliasUsers(FirewallState state, string alias)
    {
        ArgumentNullException.ThrowIfNull(state);
        bool Cites(string item) => string.Equals(Local(item.Trim()), alias, StringComparison.OrdinalIgnoreCase);
        return
        [
            .. RuleUsers(state, Cites),
            .. state.IpSets.Where(s => s.Entries.Any(e => Cites(e.Cidr))).Select(s => string.Format(CultureInfo.CurrentCulture, Messages.Firewall_UsedBySet, s.Name))
        ];
    }

    /// <summary>
    ///     True when the list already contains this address: same spelling, or same network written differently ("10.99.0.1/24" is stored by
    ///     Proxmox as 10.99.0.0/24). The addition is refused here rather than by Proxmox, in English.
    /// </summary>
    public static bool HasEntry(FirewallIpSetDto set, string cidr)
    {
        ArgumentNullException.ThrowIfNull(set);
        var network = NetworkAddress.NetworkOf(cidr);
        return set.Entries.Any(e => string.Equals(e.Cidr, cidr?.Trim(), StringComparison.OrdinalIgnoreCase)
                                    || (network is not null && NetworkAddress.NetworkOf(e.Cidr) == network));
    }

    /// <summary>Alias already taken: Proxmox ignores case ("Bastion" and "bastion" are the same), refused here rather than by Proxmox, in English.</summary>
    public static bool HasAlias(FirewallState state, string name)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Aliases.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Address list already there, apart from case: Proxmox stores names in lowercase, "ADMINS" after "admins" created nothing and
    ///     the application said "modified".
    /// </summary>
    public static bool HasIpSet(FirewallState state, string name)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IpSets.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Rules (of the datacenter or a group) that still refer to the address list as source or destination ("+name").</summary>
    public static IReadOnlyList<string> IpSetUsers(FirewallState state, string set)
    {
        ArgumentNullException.ThrowIfNull(state);
        return RuleUsers(state, item => item.Trim() is ['+', .. var name] && string.Equals(Local(name), set, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> RuleUsers(FirewallState state, Func<string, bool> cites)
    {
        bool Uses(FirewallRuleDto rule) =>
            new[] { rule.Source, rule.Dest }.Any(field => (field ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Any(cites));
        return
        [
            .. state.Rules.Where(Uses).Select(r => string.Format(CultureInfo.CurrentCulture, Messages.Firewall_UsedByRule, r.Pos)),
            .. state.Groups.OrderBy(g => g.Key, StringComparer.Ordinal).SelectMany(g => g.Value.Where(Uses)
                .Select(r => string.Format(CultureInfo.CurrentCulture, Messages.Firewall_UsedByGroupRule, g.Key, r.Pos)))
        ];
    }

    /// <summary>Name without the "dc/" scope (datacenter aliases and lists).</summary>
    private static string Local(string name) => name.StartsWith("dc/", StringComparison.Ordinal) ? name[3..] : name;

    // ------------------------------------------------------------------ adresses

    /// <summary>Address range of a family, bounds included.</summary>
    public sealed record AddressRange(AddressFamily Family, BigInteger Low, BigInteger High)
    {
        public bool Contains(AddressRange other) => other is not null && other.Family == Family && other.Low >= Low && other.High <= High;
    }

    /// <summary>Address, network "a/n" or, with <paramref name="allowDash" />, range "a-b"; null if unreadable.</summary>
    public static AddressRange? ParseRange(string? text, bool allowDash = false)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.Trim();
        if (allowDash && text.Split('-') is [var from, var to])
            return ParseRange(from) is { } low && ParseRange(to) is { } high && low.Family == high.Family && low.Low <= high.High
                ? new AddressRange(low.Family, low.Low, high.High)
                : null;
        var parts = text.Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip) || parts[0].Contains('%', StringComparison.Ordinal))
            return null;
        if (ip.AddressFamily == AddressFamily.InterNetwork && parts[0].Count(c => c == '.') != 3)
            return null;
        var bits = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > bits))
            return null;
        var value = new BigInteger(ip.GetAddressBytes(), isUnsigned: true, isBigEndian: true);
        var hostBits = bits - prefix;
        var mask = (BigInteger.One << hostBits) - 1;
        var first = value & ~mask & ((BigInteger.One << bits) - 1);
        return new AddressRange(ip.AddressFamily, first, first | mask);
    }

    // ------------------------------------------------------------------ simulated changes and Proxmox format

    /// <summary>
    ///     Rule already in place that does exactly the same thing (direction, action, macro, source, destination, protocol, ports, interface;
    ///     neither the state nor the comment count): its position, null otherwise. Adding a duplicate is useless and clutters the list.
    /// </summary>
    public static int? Duplicate(IEnumerable<FirewallRuleDto> rules, FirewallRuleDto rule)
    {
        static string N(string? value) => value?.Trim() ?? "";
        return rules.FirstOrDefault(r => N(r.Type) == N(rule.Type) && N(r.Action) == N(rule.Action) && N(r.Macro) == N(rule.Macro)
                                         && N(r.Source) == N(rule.Source) && N(r.Dest) == N(rule.Dest) && N(r.Proto) == N(rule.Proto)
                                         && N(r.Dport) == N(rule.Dport) && N(r.Sport) == N(rule.Sport) && N(r.Iface) == N(rule.Iface))?.Pos;
    }

    /// <summary>New rule: Proxmox inserts it first (position 0).</summary>
    public static IReadOnlyList<FirewallRuleDto> Added(IReadOnlyList<FirewallRuleDto> rules, FirewallRuleDto rule) => Renumber([rule, .. rules]);

    /// <summary>Rule modified at its position (fields replaced).</summary>
    public static IReadOnlyList<FirewallRuleDto> Replaced(IReadOnlyList<FirewallRuleDto> rules, int pos, FirewallRuleDto rule) =>
        Renumber(rules.Select((r, i) => i == pos ? rule : r).ToList());

    public static IReadOnlyList<FirewallRuleDto> Removed(IReadOnlyList<FirewallRuleDto> rules, int pos) => Renumber(rules.Where((_, i) => i != pos).ToList());

    /// <summary>Rule at <paramref name="pos" /> placed at position <paramref name="to" /> (capped to the last one).</summary>
    public static IReadOnlyList<FirewallRuleDto> Moved(IReadOnlyList<FirewallRuleDto> rules, int pos, int to)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (pos < 0 || pos >= rules.Count)
            return rules;
        var list = rules.ToList();
        var rule = list[pos];
        list.RemoveAt(pos);
        list.Insert(Math.Clamp(to, 0, list.Count), rule);
        return Renumber(list);
    }

    /// <summary>
    ///     Proxmox's "moveto" to bring the rule at <paramref name="pos" /> to the final position <paramref name="to" />: Proxmox places it
    ///     before the rule that was at "moveto" (the moved rule being removed), hence one more step when moving down.
    /// </summary>
    public static int MoveTo(int pos, int to) => to > pos ? to + 1 : to;

    /// <summary>Rule as it would be read after the request (empty fields: absent).</summary>
    public static FirewallRuleDto ToRule(FirewallRuleRequest request, int pos)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new FirewallRuleDto
        {
            Pos = pos, Type = request.Type, Action = request.Action, Enabled = request.Enabled, Macro = TextRules.NullIfBlank(request.Macro), Source = TextRules.NullIfBlank(request.Source),
            Dest = TextRules.NullIfBlank(request.Dest), Proto = TextRules.NullIfBlank(request.Proto), Dport = TextRules.NullIfBlank(request.Dport), Iface = TextRules.NullIfBlank(request.Iface),
            Comment = TextRules.NullIfBlank(request.Comment)
        };
    }

    /// <summary>
    ///     Fields sent to Proxmox (POST or PUT …/firewall/rules): type, action, enable (0/1), the fields filled in; on modification,
    ///     "delete" clears those that were emptied.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(FirewallRuleRequest request, FirewallRuleDto? current)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rule = ToRule(request, current?.Pos ?? 0);
        var form = new List<KeyValuePair<string, string?>>
        {
            new("type", rule.Type), new("action", rule.Action), new("enable", rule.Enabled ? "1" : "0")
        };
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["macro"] = rule.Macro, ["source"] = rule.Source, ["dest"] = rule.Dest, ["proto"] = rule.Proto, ["dport"] = rule.Dport,
            ["iface"] = rule.Iface, ["comment"] = rule.Comment
        };
        foreach (var key in _Optional)
        {
            if (values[key] is { } value)
                form.Add(new KeyValuePair<string, string?>(key, value));
        }

        if (current is not null)
        {
            var old = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["macro"] = current.Macro, ["source"] = current.Source, ["dest"] = current.Dest, ["proto"] = current.Proto, ["dport"] = current.Dport,
                ["iface"] = current.Iface, ["comment"] = current.Comment
            };
            var cleared = _Optional.Where(k => values[k] is null && !string.IsNullOrEmpty(old[k])).ToList();
            if (cleared.Count > 0)
                form.Add(new KeyValuePair<string, string?>("delete", string.Join(',', cleared)));
        }

        return form;
    }

    /// <summary>Short summary of a rule for the audit: "IN ACCEPT 10.0.0.1 → tcp/8006 « admin »".</summary>
    public static string Describe(FirewallRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var what = rule.Macro ?? (rule.Proto is null ? "*" : rule.Dport is null ? rule.Proto : $"{rule.Proto}/{rule.Dport}");
        return $"{rule.Type.ToUpperInvariant()} {rule.Action} {rule.Source ?? "*"} → {(rule.Dest is null ? "" : rule.Dest + " ")}{what}"
               + (rule.Comment is null ? "" : $" « {rule.Comment} »") + (rule.Enabled ? "" : " (inactive)");
    }

    /// <summary>Rule before and after a modification, for the audit: "before ⇒ after".</summary>
    public static string DescribeChange(FirewallRuleDto before, FirewallRuleDto after) => $"{Describe(before)} ⇒ {Describe(after)}";

    private static IReadOnlyList<FirewallRuleDto> Renumber(IReadOnlyList<FirewallRuleDto> rules) => rules.Select((r, i) => r with { Pos = i }).ToList();

    // ------------------------------------------------------------------ firewall of a node and groups

    /// <summary>
    ///     Firewall of a node as Proxmox applies it: the node's rules before those of the datacenter, active only if both the datacenter and
    ///     the node are; policies, lists, aliases, groups and cluster network of the datacenter (a node has no policy of its own).
    /// </summary>
    public static FirewallState NodeState(FirewallState cluster, bool nodeEnabled, IReadOnlyList<FirewallRuleDto> nodeRules)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(nodeRules);
        return cluster with { Enabled = cluster.Enabled && nodeEnabled, Rules = [.. nodeRules, .. cluster.Rules] };
    }

    /// <summary>
    ///     Rules of a node that preserve wilco's access (8006, 22): without the rule (deleted or disabled), the active firewall would cut it.
    ///     Evaluated with the firewall on, even if it is off today: the rule stays locked for the day it is turned on.
    /// </summary>
    public static IReadOnlyList<int> ProtectedRules(FirewallState cluster, IReadOnlyList<FirewallRuleDto> nodeRules, string? wilcoAddress)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(nodeRules);
        var lit = cluster with { Enabled = true };
        var before = NodeState(lit, true, nodeRules);
        return [.. nodeRules.Where(r => r.Enabled).Select(r => r.Pos)
            .Where(pos => Lockout(before, NodeState(lit, true, Removed(nodeRules, nodeRules.ToList().FindIndex(r => r.Pos == pos))), wilcoAddress) is not null)];
    }

    /// <summary>Positions of the rules that refer to a security group (rule of type "group" that names it).</summary>
    public static IReadOnlyList<int> GroupUsers(IReadOnlyList<FirewallRuleDto> rules, string group)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return [.. rules.Where(r => r.Type == "group" && string.Equals(r.Action, group, StringComparison.Ordinal)).Select(r => r.Pos)];
    }

    /// <summary>Groups replaced by the new rule list of <paramref name="group" /> (group rules renumbered).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<FirewallRuleDto>> WithGroup(IReadOnlyDictionary<string, IReadOnlyList<FirewallRuleDto>> groups,
        string group, IReadOnlyList<FirewallRuleDto>? rules)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var copy = groups.Where(g => g.Key != group).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);
        if (rules is not null)
            copy[group] = rules;
        return copy;
    }
}
