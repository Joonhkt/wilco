using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>Host package older than on another host of the cluster.</summary>
internal sealed record PackageGap(string Package, string Version, string Latest);

/// <summary>Host behind: its packages are older than the highest version of the cluster.</summary>
internal sealed record HostVersionGap(string Node, IReadOnlyList<PackageGap> Packages);

/// <summary>Problem with a host's apt repositories (GET /nodes/{node}/apt/repositories, "standard-repos").</summary>
internal enum RepositoryProblem
{
    NoProxmoxRepository,
    TestRepository,
    EnterpriseWithoutSubscription
}

/// <summary>Network interface of a host (GET /nodes/{node}/network): name, type, MTU (1500 without a value) and ports (bridge, bond, VLAN).</summary>
internal sealed record HostInterface(string Name, string Type, int Mtu, IReadOnlyList<string> Ports)
{
    public KeptAddresses Kept { get; init; }
}

/// <summary>Addresses that Proxmox rebuilds from each update it receives: without "cidr6" the IPv6 goes, with "cidr6" alone the IPv4.</summary>
internal readonly record struct KeptAddresses(string? Cidr, string? Cidr6, bool AutomaticIpv6)
{
    /// <param name="item">Interface of GET /nodes/{node}/network.</param>
    public static KeptAddresses Of(JsonElement item) =>
        new(NodeParsers.Text(item, "cidr"), NodeParsers.Text(item, "cidr6"), NodeParsers.Text(item, "method6") is "auto" or "dhcp");

    /// <summary>
    ///     Values of an update completed with the addresses to keep; false: the IPv6 would be lost, because it is automatic (the API cannot
    ///     say it) or because the script does not take "cidr6" (<paramref name="keys" />).
    /// </summary>
    public bool Complete(List<KeyValuePair<string, string>> values, IReadOnlySet<string> keys)
    {
        if (AutomaticIpv6)
            return false;
        if (Cidr6 is null)
            return true;
        if (!keys.Contains("cidr6"))
            return false;
        if (Cidr is not null && values.TrueForAll(v => v.Key != "cidr"))
            values.Add(new("cidr", Cidr));
        values.Add(new("cidr6", Cidr6));
        return true;
    }
}

/// <summary>Bridge present on several hosts with different MTUs: hosts by MTU.</summary>
internal sealed record BridgeMtuMismatch(string Bridge, IReadOnlyDictionary<int, IReadOnlyList<string>> NodesByMtu);

/// <summary>Bridge with a port whose MTU is smaller than its own, on a host.</summary>
internal sealed record PortMtuGap(string Bridge, int BridgeMtu, string Port, int PortMtu);

/// <summary>Port of a bridge or bond different from that of the other hosts (the most common one).</summary>
internal sealed record PortDifference(string Interface, IReadOnlyList<string> Ports, IReadOnlyList<string> Usual);

/// <summary>Host whose network does not carry the same names as the others: missing interfaces, different ports.</summary>
/// <summary>Origin of a network name difference: bridges (bonds, VLANs), physical cards, or both.</summary>
internal enum NameGapKind
{
    Bridges,
    Cards,
    Both
}

internal sealed record HostInterfaceGap(string Node, IReadOnlyList<string> Missing, IReadOnlyList<PortDifference> Ports);

/// <summary>
///     Consistency of the hosts of a cluster (pure core, tested): package versions, repositories, clock, DNS, MTU and network names, PBS
///     storages, 2FA of accounts. Everything is read through the API (read-only); thresholds given by the caller (HealthSettings), rules in docs/sante.md.
/// </summary>
internal static class HostRules
{
    /// <summary>MTU of an interface without a value in its configuration.</summary>
    public const int DefaultMtu = 1500;

    private static readonly string[] _KernelPrefixes = ["proxmox-kernel-", "pve-kernel-", "proxmox-headers-", "pve-headers-"];

    private static readonly string[] _ProxmoxRepositories = ["enterprise", "no-subscription", "test"];

    private static readonly string[] _DnsKeys = ["dns1", "dns2", "dns3"];

    private static readonly HashSet<string> _InterfaceTypes = new(["eth", "bond", "bridge", "vlan", "OVSBridge", "OVSBond", "OVSPort", "OVSIntPort"],
        StringComparer.Ordinal);

    // ------------------------------------------------------------------ versions (GET /nodes/{node}/apt/versions)

    /// <summary>Kernel package: left to "Reboot required" (one name per installed version, never comparable from one host to another).</summary>
    public static bool IsKernelPackage(string package) => _KernelPrefixes.Any(p => package.StartsWith(p, StringComparison.Ordinal));

    /// <summary>
    ///     Hosts behind: for each package installed on at least two hosts (kernels apart), those whose version is below the highest one.
    ///     A package missing from a host (Ceph on part of the cluster) is not a delay. Sorted by host name.
    /// </summary>
    public static IReadOnlyList<HostVersionGap> VersionGaps(IReadOnlyDictionary<string, IReadOnlyList<PveAptVersion>> packagesByNode)
    {
        // The installed version is "OldVersion"; "Version" is the candidate, the same on all nodes
        // after "apt update" (9.2.25 and 9.2.26 installed, 9.2.26 candidate everywhere: no difference seen).
        var installed = packagesByNode.ToDictionary(n => n.Key, n => n.Value
            .Where(p => !IsKernelPackage(p.Package) && Installed(p) is { Length: > 0 } && p.CurrentState is null or "Installed")
            .GroupBy(p => p.Package, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Installed(g.First())!, StringComparer.Ordinal), StringComparer.Ordinal);
        var latest = installed.Values.SelectMany(p => p)
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .Where(g => g.Count() >= 2)
            .ToDictionary(g => g.Key, g => ClientCheckRules.Latest(g.Select(p => p.Value))!, StringComparer.Ordinal);

        return installed
            .Select(node => new HostVersionGap(node.Key, node.Value
                .Where(p => latest.TryGetValue(p.Key, out var top) && ClientCheckRules.CompareVersions(p.Value, top) < 0)
                .Select(p => new PackageGap(p.Key, p.Value, latest[p.Key]))
                .OrderBy(p => p.Package, StringComparer.Ordinal)
                .ToList()))
            .Where(g => g.Packages.Count > 0)
            .OrderBy(g => g.Node, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Installed version of an apt/versions package: "OldVersion", otherwise "Version" (answer that only gives this one).</summary>
    internal static string? Installed(PveAptVersion package) => string.IsNullOrEmpty(package.OldVersion) ? package.Version : package.OldVersion;

    // ------------------------------------------------------------------ repositories (GET /nodes/{node}/apt/repositories)

    /// <summary>Active standard repositories ("standard-repos", status 1); null if the answer does not give them (version too old).</summary>
    public static IReadOnlySet<string>? EnabledRepositories(JsonElement repositories)
    {
        if (repositories.ValueKind != JsonValueKind.Object || !repositories.TryGetProperty("standard-repos", out var standard)
                                                            || standard.ValueKind != JsonValueKind.Array)
            return null;
        return standard.EnumerateArray()
            .Where(r => NodeParsers.Number(r, "status") is 1)
            .Select(r => NodeParsers.Text(r, "handle"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    ///     Problems with a host's repositories: no active Proxmox repository (neither enterprise, nor no-subscription, nor test), active test
    ///     repository, enterprise repository (Proxmox or Ceph) without an active subscription (apt update fails with 401).
    /// </summary>
    public static IReadOnlyList<RepositoryProblem> RepositoryProblems(IReadOnlySet<string> enabled, bool subscriptionActive)
    {
        var problems = new List<RepositoryProblem>();
        if (!enabled.Overlaps(_ProxmoxRepositories))
            problems.Add(RepositoryProblem.NoProxmoxRepository);
        if (enabled.Any(h => h == "test" || h.EndsWith("-test", StringComparison.Ordinal)))
            problems.Add(RepositoryProblem.TestRepository);
        if (!subscriptionActive && enabled.Any(h => h == "enterprise" || h.EndsWith("-enterprise", StringComparison.Ordinal)))
            problems.Add(RepositoryProblem.EnterpriseWithoutSubscription);
        return problems;
    }

    /// <summary>True if the hosts read do not all follow the same standard repositories (at least two hosts).</summary>
    public static bool RepositoriesDiffer(IReadOnlyDictionary<string, IReadOnlySet<string>> enabledByNode) =>
        enabledByNode.Count >= 2 && enabledByNode.Values.Select(Key).Distinct(StringComparer.Ordinal).Count() > 1;

    /// <summary>
    ///     Hosts that differ from the majority (same key as the largest group); without a clear majority (tie between the largest groups), all
    ///     the hosts. Name order. (The point's button leads to the first listed host, which must be a host to fix.)
    /// </summary>
    public static IReadOnlyList<string> Divergent(IReadOnlyDictionary<string, string> keyByNode)
    {
        var groups = keyByNode.GroupBy(n => n.Value, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ToList();
        var nodes = groups.Count > 1 && groups[0].Count() > groups[1].Count() ? groups.Skip(1).SelectMany(g => g) : keyByNode;
        return nodes.Select(n => n.Key).Order(StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ horloge (GET /nodes/{node}/time)

    /// <summary>
    ///     Difference (s) between a host's time ("time", epoch truncated to the second) and wilco's, read before and after the request:
    ///     0 within the interval, otherwise the distance to its nearest bound (positive: the host is ahead).
    /// </summary>
    public static long ClockOffset(long nodeTime, DateTimeOffset before, DateTimeOffset after)
    {
        var low = before.ToUnixTimeSeconds();
        var high = after.ToUnixTimeSeconds();
        return nodeTime < low ? nodeTime - low : nodeTime > high ? nodeTime - high : 0;
    }

    // ------------------------------------------------------------------ abonnement (GET /nodes/{node}/subscription)

    /// <summary>Days left before the subscription expires (negative: expired).</summary>
    public static int SubscriptionDaysLeft(DateOnly due, DateOnly today) => due.DayNumber - today.DayNumber;

    /// <summary>
    ///     The expiry counts for Health: a past expiry is ignored when the host has left the enterprise repository (the key stays installed,
    ///     <c>nextduedate</c> too: the point would stay critical forever); unreadable repositories (null): it counts.
    /// </summary>
    public static bool SubscriptionDueCounts(DateOnly due, DateOnly today, IReadOnlySet<string>? enabledRepositories) =>
        SubscriptionDaysLeft(due, today) >= 0 || enabledRepositories is null || enabledRepositories.Any(h => h == "enterprise" || h.EndsWith("-enterprise", StringComparison.Ordinal));

    /// <summary>Difference above the threshold (strictly), in absolute value.</summary>
    public static bool ClockDrifts(long offset, int thresholdSeconds) => Math.Abs(offset) > thresholdSeconds;

    /// <summary>True if the hosts read do not all have the same time zone (at least two hosts).</summary>
    public static bool TimezonesDiffer(IReadOnlyDictionary<string, string> timezoneByNode) =>
        timezoneByNode.Count >= 2 && timezoneByNode.Values.Distinct(StringComparer.Ordinal).Count() > 1;

    // ------------------------------------------------------------------ DNS (GET /nodes/{node}/dns)

    /// <summary>DNS servers of a host (dns1, dns2, dns3), in order.</summary>
    public static IReadOnlyList<string> DnsServers(JsonElement dns) =>
        _DnsKeys.Select(k => NodeParsers.Text(dns, k)?.Trim()).Where(s => s is { Length: > 0 }).Select(s => s!).ToList();

    /// <summary>Comparable summary of a DNS setup: servers in order, then the search domain.</summary>
    public static string DnsKey(JsonElement dns) => $"{string.Join(", ", DnsServers(dns))} · {NodeParsers.Text(dns, "search")?.Trim() ?? "—"}";

    /// <summary>True if the hosts read do not all have the same servers and the same search domain (at least two hosts).</summary>
    public static bool DnsDiffer(IReadOnlyDictionary<string, string> keyByNode) =>
        keyByNode.Count >= 2 && keyByNode.Values.Distinct(StringComparer.Ordinal).Count() > 1;

    // ------------------------------------------------------------------ network (GET /nodes/{node}/network)

    /// <summary>
    ///     Interfaces of a host useful for the comparison: cards, bonds, bridges, VLANs (and their OVS equivalents); SDN VNets and
    ///     aliases are left aside. Ports: bridge_ports / ovs_ports of a bridge, slaves / ovs_bonds of a bond, card of a VLAN.
    /// </summary>
    public static IReadOnlyList<HostInterface> Interfaces(JsonElement network)
    {
        if (network.ValueKind != JsonValueKind.Array)
            return [];
        return PveJson.Objects(network)
            .Select(i => (Name: NodeParsers.Text(i, "iface"), Type: NodeParsers.Text(i, "type"), Item: i))
            .Where(i => i is { Name: not null, Type: not null } && _InterfaceTypes.Contains(i.Type))
            .Select(i => new HostInterface(i.Name!, i.Type!, NodeParsers.Number(i.Item, "mtu") is { } mtu and > 0 ? (int)mtu : DefaultMtu, Ports(i.Name!, i.Type!, i.Item))
            {
                Kept = KeptAddresses.Of(i.Item)
            })
            .ToList();
    }

    private static IReadOnlyList<string> Ports(string name, string type, JsonElement item)
    {
        var text = type switch
        {
            "bridge" => NodeParsers.Text(item, "bridge_ports"),
            "OVSBridge" => NodeParsers.Text(item, "ovs_ports"),
            "bond" => NodeParsers.Text(item, "slaves"),
            "OVSBond" => NodeParsers.Text(item, "ovs_bonds"),
            "vlan" => NodeParsers.Text(item, "vlan-raw-device") ?? (name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : null),
            _ => null
        };
        return NodeParsers.PortNames(text).ToList();
    }

    private static bool IsBridge(HostInterface i) => i.Type is "bridge" or "OVSBridge";

    /// <summary>Bridges present on at least two hosts with different MTUs, sorted by name.</summary>
    public static IReadOnlyList<BridgeMtuMismatch> BridgeMtuMismatches(IReadOnlyDictionary<string, IReadOnlyList<HostInterface>> interfacesByNode) =>
        interfacesByNode
            .SelectMany(n => n.Value.Where(IsBridge).Select(i => (Node: n.Key, Bridge: i.Name, i.Mtu)))
            .GroupBy(b => b.Bridge, StringComparer.Ordinal)
            .Where(g => g.Count() >= 2 && g.Select(b => b.Mtu).Distinct().Count() > 1)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new BridgeMtuMismatch(g.Key, g.GroupBy(b => b.Mtu).OrderBy(m => m.Key)
                .ToDictionary(m => m.Key, m => (IReadOnlyList<string>)m.Select(b => b.Node).Order(StringComparer.Ordinal).ToList())))
            .ToList();

    /// <summary>Bridges of a host with a port (card, bond, VLAN) whose MTU is smaller than the bridge's: jumbo frames get lost there.</summary>
    public static IReadOnlyList<PortMtuGap> PortMtuGaps(IReadOnlyList<HostInterface> interfaces)
    {
        var byName = interfaces.GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return interfaces.Where(IsBridge)
            .SelectMany(b => b.Ports.Select(p => byName.GetValueOrDefault(p)).OfType<HostInterface>().Where(p => p.Mtu < b.Mtu)
                .Select(p => new PortMtuGap(b.Name, b.Mtu, p.Name, p.Mtu)))
            .OrderBy(g => g.Bridge, StringComparer.Ordinal).ThenBy(g => g.Port, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    ///     End-to-end network names (at least two hosts read): each bridge, bond and VLAN, and each card used as a port, must
    ///     exist under the same name on all hosts; a bridge or bond present everywhere must have the same ports as on most
    ///     hosts. A free card (without bridge or bond) is not compared: the number of cards may vary from one host to another.
    /// </summary>
    public static IReadOnlyList<HostInterfaceGap> InterfaceGaps(IReadOnlyDictionary<string, IReadOnlyList<HostInterface>> interfacesByNode)
    {
        if (interfacesByNode.Count < 2)
            return [];
        var compared = interfacesByNode.Values
            .SelectMany(list => list.Where(i => i.Type != "eth").SelectMany(i => i.Ports.Prepend(i.Name)))
            .ToHashSet(StringComparer.Ordinal);
        var usual = interfacesByNode.Values
            .SelectMany(list => list.Where(i => i.Type != "eth" && i.Type != "vlan"))
            .GroupBy(i => i.Name, StringComparer.Ordinal)
            .Where(g => g.Count() >= 2)
            .ToDictionary(g => g.Key, g => g.GroupBy(i => string.Join(' ', i.Ports.Order(StringComparer.Ordinal)), StringComparer.Ordinal)
                .OrderByDescending(p => p.Count()).ThenBy(p => p.Key, StringComparer.Ordinal).First().First().Ports, StringComparer.Ordinal);

        return interfacesByNode
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .Select(n =>
            {
                var names = n.Value.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
                var missing = compared.Where(c => !names.Contains(c)).Order(StringComparer.Ordinal).ToList();
                var ports = n.Value
                    .Where(i => usual.TryGetValue(i.Name, out var expected) && !SamePorts(i.Ports, expected))
                    .OrderBy(i => i.Name, StringComparer.Ordinal)
                    .Select(i => new PortDifference(i.Name, i.Ports, usual[i.Name]))
                    .ToList();
                return new HostInterfaceGap(n.Key, missing, ports);
            })
            .Where(g => g.Missing.Count > 0 || g.Ports.Count > 0)
            .ToList();
    }

    /// <summary>
    ///     Origin of the name differences (<see cref="InterfaceGaps" />): bridges, bonds and VLANs, physical cards (type "eth" on a host), or
    ///     both; null without a difference. A port difference counts for cards or bridges depending on the names that differ.
    /// </summary>
    public static NameGapKind? InterfaceGapKind(IReadOnlyList<HostInterfaceGap> gaps, IReadOnlyDictionary<string, IReadOnlyList<HostInterface>> interfacesByNode)
    {
        var cards = interfacesByNode.Values.SelectMany(list => list.Where(i => i.Type == "eth").Select(i => i.Name)).ToHashSet(StringComparer.Ordinal);
        var names = gaps.SelectMany(g => g.Missing.Concat(g.Ports.SelectMany(p => p.Ports.Except(p.Usual, StringComparer.Ordinal)
            .Concat(p.Usual.Except(p.Ports, StringComparer.Ordinal))))).ToList();
        var (card, bridge) = (names.Any(cards.Contains), names.Any(n => !cards.Contains(n)));
        return card && bridge ? NameGapKind.Both : card ? NameGapKind.Cards : bridge || gaps.Count > 0 ? NameGapKind.Bridges : null;
    }

    private static bool SamePorts(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Order(StringComparer.Ordinal).SequenceEqual(b.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    // ------------------------------------------------------------------ stockages PBS (GET /cluster/resources type=storage, GET /storage)

    /// <summary>
    ///     "pbs" storages inactive on online hosts (PBS unreachable, datastore or fingerprint changed): storage and hosts, by
    ///     name. <paramref name="disabled" />: storages disabled in their configuration, left aside.
    /// </summary>
    public static IReadOnlyList<(string Storage, IReadOnlyList<string> Nodes)> InactivePbsStorages(IReadOnlyList<StorageSummary> storages,
        IReadOnlyList<NodeSummary> nodes, IReadOnlySet<string> disabled) =>
        Inactive(storages.Where(s => s is { Type: "pbs", Active: false }), nodes, disabled);

    private static IReadOnlyList<(string Storage, IReadOnlyList<string> Nodes)> Inactive(IEnumerable<StorageSummary> storages,
        IReadOnlyList<NodeSummary> nodes, IReadOnlySet<string> disabled)
    {
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        return storages
            .Where(s => online.Contains(s.Node) && !disabled.Contains(s.Storage))
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(s => s.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
            .ToList();
    }

    /// <summary>
    ///     Shared storages (CIFS, NFS, etc.: "shared" for Proxmox, excluding "pbs" seen above) inactive on online hosts: storage
    ///     and hosts, by name. <paramref name="disabled" />: storages disabled in their configuration, left aside.
    /// </summary>
    public static IReadOnlyList<(string Storage, IReadOnlyList<string> Nodes)> InactiveSharedStorages(IReadOnlyList<StorageSummary> storages,
        IReadOnlyList<NodeSummary> nodes, IReadOnlySet<string> disabled) =>
        Inactive(storages.Where(s => s is { Shared: true, Active: false } && s.Type != "pbs"), nodes, disabled);

    // ------------------------------------------------------------------ 2FA (GET /access/users, /access/tfa, /access/domains)

    /// <summary>Rights that make the 2FA list complete (GET /access/tfa: all accounts, not only the token's).</summary>
    public static readonly string[] TwoFactorPrivileges = ["User.Modify", "Sys.Audit"];

    /// <summary>Path where Proxmox looks at these rights.</summary>
    public const string TwoFactorPath = "/access/groups";

    /// <summary>
    ///     Active accounts without a second factor: no active TOTP, WebAuthn, Yubico or U2F (recovery codes alone do not count), nor 2FA
    ///     enforced by their realm. Left aside: disabled or expired accounts, OpenID realms (2FA is done there at the provider),
    ///     the "wilco" realm (wilco identities: without a password, they only act through their token) and the account of wilco's token (<paramref name="tokenUser" />). Sorted by name.
    /// </summary>
    public static IReadOnlyList<string> UsersWithoutTwoFactor(JsonElement users, JsonElement tfa, JsonElement domains, string? tokenUser, DateTimeOffset now)
    {
        var withFactor = PveJson.Objects(tfa)
            .Where(HasActiveFactor)
            .Select(u => NodeParsers.Text(u, "userid"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var exemptRealms = PveJson.Objects(domains)
            .Where(d => NodeParsers.Text(d, "type") == "openid" || NodeParsers.Text(d, "tfa") is { Length: > 0 })
            .Select(d => NodeParsers.Text(d, "realm"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var nowSeconds = now.ToUnixTimeSeconds();

        return PveJson.Objects(users)
            .Where(u => NodeParsers.Number(u, "enable") is null or not 0 && (NodeParsers.Number(u, "expire") ?? 0) is var expire && (expire == 0 || expire > nowSeconds))
            .Select(u => NodeParsers.Text(u, "userid"))
            .OfType<string>()
            .Where(id => !withFactor.Contains(id) && !string.Equals(id, tokenUser, StringComparison.Ordinal) && !exemptRealms.Contains(Realm(id))
                        && Realm(id) != Wilco.Connecteur.Identite.ProxmoxIdentityRules.Realm)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The account already has recovery codes ("recovery" entry of <c>access/tfa</c>): pvesh does not create others, its own remain valid.</summary>
    public static bool HasRecoveryCodes(JsonElement tfa, string userId) =>
        PveJson.Objects(tfa).Any(u => string.Equals(NodeParsers.Text(u, "userid"), userId, StringComparison.Ordinal)
                            && Array(u, "entries").Any(e => NodeParsers.Text(e, "type") == "recovery"));

    /// <summary>Realm of an account ("root@pam" → "pam").</summary>
    public static string Realm(string userId) => userId.LastIndexOf('@') is >= 0 and var at ? userId[(at + 1)..] : "";

    /// <summary>Account that holds an API token ("wilco@pve!lecture" → "wilco@pve"); null without a token.</summary>
    public static string? TokenUser(string? tokenId) =>
        string.IsNullOrWhiteSpace(tokenId) ? null : tokenId.IndexOf('!', StringComparison.Ordinal) is > 0 and var bang ? tokenId[..bang] : tokenId;

    /// <summary>The account (entry of GET /access/tfa) has an active second factor; recovery codes alone do not count.</summary>
    internal static bool HasActiveFactor(JsonElement user) =>
        Array(user, "entries").Any(e => NodeParsers.Text(e, "type") is { } type && type != "recovery" && NodeParsers.Number(e, "enable") is null or not 0);

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? PveJson.Objects(child) : [];

    internal static string Key(IReadOnlySet<string> handles) => string.Join(',', handles.Order(StringComparer.Ordinal));

    /// <summary>Readable list of standard repositories ("enterprise, ceph-squid-enterprise").</summary>
    public static string Handles(IReadOnlySet<string> handles) => string.Join(", ", handles.Order(StringComparer.Ordinal));

    /// <summary>Readable number (MTU, seconds) in the person's culture.</summary>
    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
