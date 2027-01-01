using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Answer of the script to "join-facts": Proxmox VE version, VMs and containers, already in a cluster, reachable cluster member.</summary>
public sealed record NodeJoinFacts(string? PveVersion, int Guests, bool InCluster, bool Reach);

/// <summary>What adding a node checks, read on the cluster and on the new node (with the SSH key).</summary>
public sealed record NodeJoinSurvey
{
    public required string Name { get; init; }
    public required string Address { get; init; }
    public string? Link1 { get; init; }

    /// <summary>Nodes of the cluster (name, online).</summary>
    public IReadOnlyList<(string Name, bool Online)> Nodes { get; init; } = [];

    /// <summary>Addresses of the cluster members (API, Corosync links), by node.</summary>
    public IReadOnlyList<(string Name, string Address)> Addresses { get; init; } = [];

    /// <summary>Cluster quorum; null: unreadable.</summary>
    public bool? Quorate { get; init; }

    /// <summary>Corosync links of the cluster.</summary>
    public int Links { get; init; } = 1;

    /// <summary>Proxmox VE version of the cluster ("9.2.1").</summary>
    public string? ClusterVersion { get; init; }

    /// <summary>SSH key of the application created.</summary>
    public bool HasKey { get; init; }

    /// <summary>SSH key error on the new node (unreachable, script missing, wrong name); null: it answers.</summary>
    public string? SshError { get; init; }

    /// <summary>Answer to "join-facts"; null: not read.</summary>
    public NodeJoinFacts? Facts { get; init; }

    /// <summary>Known addresses outside this cluster (nodes and API of the other datacenters, PBS), with what they are: refused.</summary>
    public IReadOnlyList<(string Owner, string Address)> Elsewhere { get; init; } = [];

    /// <summary>Cluster member through which the node joins; null: join information unreadable.</summary>
    public string? Member { get; init; }
}

/// <summary>
///     Add a node to the cluster (pure core, tested): "pvecm add" run on the new node with the application's SSH key, cluster root password
///     on standard input. Checks beforehand: valid and free name, IPv4 address, SSH key installed on the new node, same
///     major version, node empty and outside a cluster, quorum, reachable member, second link given if the cluster has two.
/// </summary>
public static partial class NodeJoinRules
{
    /// <summary>Corosync links handled (beyond: by hand).</summary>
    public const int MaxLinks = 2;

    /// <summary>Reads the answer of the script to "join-facts" ("pve=9.2.1", "guests=0", "cluster=0", "reach=1"); null if it is not it.</summary>
    public static NodeJoinFacts? ParseFacts(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
        if (!values.TryGetValue("guests", out var guests) || !int.TryParse(guests, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                                                         || !values.TryGetValue("cluster", out var cluster))
            return null;
        return new NodeJoinFacts(values.GetValueOrDefault("pve") is { Length: > 0 } version ? version : null, count, cluster == "1",
            values.GetValueOrDefault("reach") == "1");
    }

    /// <summary>Major version ("9" of "9.2.1"); null if unreadable.</summary>
    public static int? Major(string? version) =>
        version is not null && int.TryParse(version.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;

    /// <summary>An IPv4 written as four numbers from 0 to 255, without leading zero (same check as the script).</summary>
    public static bool IsIpv4(string? address) => NodeSshRules.IsRouteTarget(address);

    /// <summary>SHA-256 fingerprint of a Proxmox certificate: 32 bytes in uppercase hexadecimal, separated by ":".</summary>
    public static bool IsFingerprint(string? fingerprint) => fingerprint is not null && FingerprintRegex().IsMatch(fingerprint);

    /// <summary>Prints on a node the fingerprint of the host key that wilco keeps: the first one that its SSH client asks for.</summary>
    public const string HostKeyCommand = "ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub";

    /// <summary>Why the password does not leave for this new node; null: its host key is the one that the person compared.</summary>
    public static string? HostKeyRefusal(string name, string? kept, string? accepted) =>
        kept is not null && accepted?.Trim() == kept ? null : F(Messages.NodeJoin_HostKeyToAccept, name, kept ?? "?", HostKeyCommand);

    /// <summary>
    ///     "join" argument: "member,fingerprint,link0[,link1]"; null if an address is not an IPv4 or if the fingerprint does not have the
    ///     Proxmox format (nothing is then sent, the script redoes the checks).
    /// </summary>
    public static string? JoinArgument(string member, string fingerprint, string link0, string? link1)
    {
        var upper = fingerprint.ToUpperInvariant();
        if (!IsIpv4(member) || !IsIpv4(link0) || !IsFingerprint(upper) || (!string.IsNullOrEmpty(link1) && !IsIpv4(link1)))
            return null;
        return string.IsNullOrEmpty(link1) ? $"{member},{upper},{link0}" : $"{member},{upper},{link0},{link1}";
    }

    /// <summary>Check of the request, before any reading: node name, address, second link; null if it is valid.</summary>
    public static string? Validate(NodeJoinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (NodeSshRules.DelnodeArgument(request.Name, "") is null)
            return string.Format(CultureInfo.CurrentCulture, Messages.NodeJoin_InvalidName, request.Name);
        if (!IsIpv4(request.Address))
            return string.Format(CultureInfo.CurrentCulture, Messages.NodeJoin_InvalidAddress, request.Address);
        if (!string.IsNullOrEmpty(request.Link1) && !IsIpv4(request.Link1))
            return string.Format(CultureInfo.CurrentCulture, Messages.NodeJoin_InvalidAddress, request.Link1);
        // Two Corosync links on the same address: pvecm add would fail, and the backup one would not be one.
        if (request.Link1 == request.Address)
            return string.Format(CultureInfo.CurrentCulture, Messages.NodeJoin_SameLinks, request.Address);
        return null;
    }

    /// <summary>Requested address (or second link) already known outside this cluster; null: free.</summary>
    public static (string Owner, string Address)? Elsewhere(NodeJoinSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(survey);
        foreach (var known in survey.Elsewhere)
        {
            if (string.Equals(known.Address, survey.Address, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(survey.Link1) && string.Equals(known.Address, survey.Link1, StringComparison.OrdinalIgnoreCase)))
                return known;
        }

        return null;
    }

    /// <summary>Host of an API address ("https://10.0.0.5:8006" → "10.0.0.5"); null if unreadable.</summary>
    public static string? HostOf(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host.Trim('[', ']') : null;

    /// <summary>Checks, in display order: the first blocking one prevents running (<see cref="Blocked" />).</summary>
    public static IReadOnlyList<MaintenanceCheckDto> Checks(NodeJoinSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(survey);
        var checks = new List<MaintenanceCheckDto>();
        void Add(string code, string label, MaintenanceCheckStatus status, string message) =>
            checks.Add(new MaintenanceCheckDto { Code = code, Label = label, Status = status, Message = message });
        var (ok, blocking) = (MaintenanceCheckStatus.Ok, MaintenanceCheckStatus.Blocking);

        // Name and address free in the cluster: a member has no key to install and no script to run, everything stops there.
        if (survey.Nodes.Any(n => string.Equals(n.Name, survey.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Add("name", Messages.NodeJoin_Check_Name, blocking, F(Messages.NodeJoin_NameTaken, survey.Name));
            return checks;
        }

        if (survey.Addresses.FirstOrDefault(a => a.Address == survey.Address || a.Address == survey.Link1) is { Name: not null } member)
        {
            Add("name", Messages.NodeJoin_Check_Name, ok, F(Messages.NodeJoin_NameFree, survey.Name));
            Add("address", Messages.NodeJoin_Check_Address, blocking, F(Messages.NodeJoin_AddressTaken, member.Address, member.Name));
            return checks;
        }

        // Address of a node of another datacenter or of a PBS: never added here, without even reading it with the SSH key. The owner is not
        // named: the person may not see this datacenter or this PBS.
        if (Elsewhere(survey) is { } other)
        {
            Add("name", Messages.NodeJoin_Check_Name, ok, F(Messages.NodeJoin_NameFree, survey.Name));
            Add("address", Messages.NodeJoin_Check_Address, blocking, F(Messages.NodeJoin_AddressElsewhere, other.Address));
            return checks;
        }

        Add("name", Messages.NodeJoin_Check_Name, ok, F(Messages.NodeJoin_NameFree, survey.Name));

        // Quorum: all nodes online (a joining node makes everyone vote).
        var offline = survey.Nodes.Where(n => !n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        if (survey.Quorate is false || offline.Count > 0)
            Add("quorum", Messages.Maintenance_Check_Quorum, blocking, offline.Count > 0 ? F(Messages.NodeJoin_NodesOffline, ObjectList.Block(offline)) : Messages.NodeJoin_NoQuorum);
        else
            Add("quorum", Messages.Maintenance_Check_Quorum, ok, F(Messages.NodeJoin_Quorate, survey.Nodes.Count));

        // Corosync links: the second is asked for if the cluster has two.
        if (survey.Links > MaxLinks)
            Add("links", Messages.NodeJoin_Check_Links, blocking, F(Messages.NodeJoin_TooManyLinks, survey.Links));
        else if (survey.Links == 2 && string.IsNullOrEmpty(survey.Link1))
            Add("links", Messages.NodeJoin_Check_Links, blocking, Messages.NodeJoin_Link1Missing);
        else
            Add("links", Messages.NodeJoin_Check_Links, ok, survey.Links == 2 ? F(Messages.NodeJoin_TwoLinks, survey.Address, survey.Link1) : F(Messages.NodeJoin_OneLink, survey.Address));

        // SSH key on the new node, then what it says about itself.
        if (!survey.HasKey)
        {
            Add("ssh", Messages.NodeJoin_Check_Ssh, blocking, Messages.NodeSsh_NoKey);
            return checks;
        }

        // Unknown entry member: the node is not read with the key (nothing to have it join), the key has nothing to do with it.
        if (survey.Member is null && survey.SshError is null && survey.Facts is null)
        {
            Add("network", Messages.NodeJoin_Check_Network, blocking, Messages.NodeJoin_JoinInfoUnreadable);
            return checks;
        }

        if (survey.SshError is not null || survey.Facts is not { } facts)
        {
            Add("ssh", Messages.NodeJoin_Check_Ssh, blocking, F(Messages.NodeJoin_SshMissing, survey.Name, survey.SshError ?? Messages.NodeJoin_FactsUnreadable));
            return checks;
        }

        Add("ssh", Messages.NodeJoin_Check_Ssh, ok, F(Messages.NodeJoin_SshOk, survey.Name, survey.Address));
        var (mine, theirs) = (Major(facts.PveVersion), Major(survey.ClusterVersion));
        Add("version", Messages.NodeJoin_Check_Version, mine is not null && mine == theirs ? ok : blocking,
            F(mine is not null && mine == theirs ? Messages.NodeJoin_VersionSame : Messages.NodeJoin_VersionDiffers, facts.PveVersion ?? "?", survey.ClusterVersion ?? "?"));
        Add("empty", Messages.NodeJoin_Check_Empty, facts.InCluster || facts.Guests > 0 ? blocking : ok,
            facts.InCluster ? F(Messages.NodeJoin_InCluster, survey.Name) : facts.Guests > 0 ? F(Messages.NodeJoin_HasGuests, survey.Name, facts.Guests) : F(Messages.NodeJoin_Empty, survey.Name));
        Add("network", Messages.NodeJoin_Check_Network, survey.Member is null || !facts.Reach ? blocking : ok,
            survey.Member is null ? Messages.NodeJoin_JoinInfoUnreadable
            : facts.Reach ? F(Messages.NodeJoin_Reach, survey.Name, survey.Member) : F(Messages.NodeJoin_NoReach, survey.Name, survey.Member));
        return checks;
    }

    /// <summary>First blocking check, null otherwise.</summary>
    public static string? Blocked(IReadOnlyList<MaintenanceCheckDto> checks) =>
        checks.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking)?.Message;

    /// <summary>
    ///     Proposed name and address (grey examples of the Access step) from the cluster nodes: the most common name followed by the next
    ///     number, same number of digits (lyon-pve-01..03 → lyon-pve-04); the next address of the most common network (172.22.0.11..13 →
    ///     172.22.0.14). Null when nothing can be deduced.
    /// </summary>
    public static (string? Name, string? Address) Suggest(IEnumerable<(string Name, string? Ip)> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var list = nodes.ToList();
        var numbered = list.Select(n => NumberedName().Match(n.Name.Trim())).Where(m => m.Success)
            .Select(m => (Prefix: m.Groups[1].Value, Digits: m.Groups[2].Value)).ToList();
        string? name = null;
        if (numbered.GroupBy(n => n.Prefix, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count()) is { } family)
        {
            var next = family.Max(n => long.Parse(n.Digits, NumberStyles.None, CultureInfo.InvariantCulture)) + 1;
            var width = family.Max(n => n.Digits.Length);
            name = family.First().Prefix + next.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
        }

        var addresses = list.Where(n => IsIpv4(n.Ip)).Select(n => n.Ip!.Split('.')).ToList();
        string? address = null;
        if (addresses.GroupBy(a => string.Join('.', a[..3]), StringComparer.Ordinal).MaxBy(g => g.Count()) is { } network
            && network.Max(a => int.Parse(a[3], CultureInfo.InvariantCulture)) + 1 is var host and <= 254)
            address = $"{network.Key}.{host.ToString(CultureInfo.InvariantCulture)}";
        return (name, address);
    }

    [GeneratedRegex(@"^(.*?)(\d{1,9})\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedName();

    [GeneratedRegex("^([0-9A-F]{2}:){31}[0-9A-F]{2}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex FingerprintRegex();
}
