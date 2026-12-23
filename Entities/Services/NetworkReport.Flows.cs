using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Ports of a rule: displayed text ("80, 443", "5900–5999"), numeric ranges, protocol.</summary>
public sealed record NetworkPorts(string Text, IReadOnlyList<(int Low, int High)> Ranges, string? Proto);

public static partial class NetworkReport
{
    /// <summary>The most common PVE firewall macros: ports and protocol.</summary>
    private static readonly Dictionary<string, (string Ports, string? Proto)> _Macros = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SSH"] = ("22", "tcp"), ["HTTP"] = ("80", "tcp"), ["HTTPS"] = ("443", "tcp"), ["Web"] = ("80,443", "tcp"), ["RDP"] = ("3389", "tcp"),
        ["DNS"] = ("53", null), ["MySQL"] = ("3306", "tcp"), ["PostgreSQL"] = ("5432", "tcp"), ["SMTP"] = ("25", "tcp"), ["SMTPS"] = ("465", "tcp"),
        ["IMAP"] = ("143", "tcp"), ["IMAPS"] = ("993", "tcp"), ["NTP"] = ("123", "udp"), ["SMB"] = ("445", "tcp"), ["Telnet"] = ("23", "tcp"),
        ["FTP"] = ("21", "tcp"), ["SNMP"] = ("161", "udp"), ["LDAP"] = ("389", "tcp"), ["LDAPS"] = ("636", "tcp"), ["VNC"] = ("5900:5999", "tcp"),
        ["Squid"] = ("3128", "tcp")
    };

    /// <summary>Service names accepted by the Proxmox firewall in "dport" (as in /etc/services): the port they designate.</summary>
    private static readonly Dictionary<string, int> _ServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ftp"] = 21, ["ssh"] = 22, ["telnet"] = 23, ["smtp"] = 25, ["domain"] = 53, ["http"] = 80, ["ntp"] = 123, ["snmp"] = 161, ["ldap"] = 389,
        ["https"] = 443, ["microsoft-ds"] = 445, ["ldaps"] = 636, ["mysql"] = 3306, ["ms-wbt-server"] = 3389, ["postgresql"] = 5432
    };

    /// <summary>
    ///     Ports of a rule (dport, otherwise its macro: local table, then TCP ports of the PVE macro); null: all ports (neither dport nor
    ///     macro), or a macro without a TCP port (Ping, NTP, GRE…), which <see cref="PortLabel" /> names.
    /// </summary>
    public static NetworkPorts? Ports(NetworkFirewallRule rule)
    {
        var (text, proto) = !string.IsNullOrWhiteSpace(rule.Dport) ? (rule.Dport.Trim(), rule.Proto)
            : rule.Macro is { } macro && _Macros.TryGetValue(macro, out var known) ? (known.Ports, known.Proto)
            : rule.Macro is { } pve && FirewallMacros.TcpPorts.TryGetValue(pve.Trim(), out var pveports) ? (pveports, "tcp")
            : (null, rule.Proto);
        if (text is null)
            return null;

        var ranges = new List<(int, int)>();
        var shown = new List<string>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (_ServiceNames.TryGetValue(part, out var named))
            {
                ranges.Add((named, named));
                shown.Add(part);
                continue;
            }

            var bounds = part.Split(':', '-');
            if (bounds.Length is 1 or 2 && bounds.All(b => int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                var low = int.Parse(bounds[0], CultureInfo.InvariantCulture);
                var high = int.Parse(bounds[^1], CultureInfo.InvariantCulture);
                ranges.Add((Math.Min(low, high), Math.Max(low, high)));
                shown.Add(low == high ? bounds[0] : $"{bounds[0]}–{bounds[1]}");
            }
            else
            {
                shown.Add(part);
            }
        }

        return new NetworkPorts(string.Join(", ", shown), ranges, string.IsNullOrWhiteSpace(proto) ? null : proto.Trim().ToLowerInvariant());
    }

    /// <summary>Ports to check entered in Settings ("22, 3389, 8006"); whatever is not a port is ignored.</summary>
    public static IReadOnlyList<int> PortList(string? text) =>
        (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535 ? port : 0)
        .Where(p => p > 0)
        .Distinct()
        .ToList();

    /// <summary>"8006/tcp", "5405–5412/udp", "Ping" (macro without a port), "all"; ports of a rule.</summary>
    private static string PortText(NetworkFirewallRule rule, NetworkPorts? ports) =>
        ports is not null ? ports.Proto is null ? ports.Text : $"{ports.Text}/{ports.Proto}"
        : !string.IsNullOrWhiteSpace(rule.Macro) ? rule.Macro.Trim()
        : Messages.Network_Port_All;

    /// <summary>Ports of the text of a rule without a protocol (summary of a zone): like <see cref="PortText" />, without "/tcp".</summary>
    private static string PortLabel(NetworkFirewallRule rule) =>
        Ports(rule) is { } ports ? ports.Text : !string.IsNullOrWhiteSpace(rule.Macro) ? rule.Macro.Trim() : Messages.Network_Port_All;

    /// <summary>
    ///     Inbound rules of a firewall to read: its "in" rules, and those of the security groups it enables (datacenter group,
    ///     rule enabled, NIC covered), expanded in their place; a group rule takes the position and, without a comment, the name of its
    ///     group. <paramref name="guest" /> null: datacenter rules (no NIC to cover).
    /// </summary>
    private static IEnumerable<NetworkFirewallRule> InboundRules(IEnumerable<NetworkFirewallRule> rules, NetworkDatacenterFacts dc, NetworkGuestFacts? guest)
    {
        foreach (var rule in rules.OrderBy(r => r.Pos))
        {
            if (rule.Type != "group")
            {
                if (rule.Type == "in")
                    yield return rule;
                continue;
            }

            if (!rule.Enabled || (guest is not null && !LinkFirewallRules.IfaceCovers(rule.Iface, guest)) || !dc.FirewallGroups.TryGetValue(rule.Action, out var inner))
                continue;
            foreach (var member in inner.Where(r => r.Type == "in").OrderBy(r => r.Pos))
                yield return member with { Pos = rule.Pos, Comment = string.IsNullOrWhiteSpace(member.Comment) ? rule.Action : member.Comment };
        }
    }

    /// <summary>What a known port is used for; null otherwise.</summary>
    public static string? Purpose(int port) => port switch
    {
        22 => Messages.Network_Purpose_Ssh,
        80 or 443 => Messages.Network_Purpose_Web,
        3389 => Messages.Network_Purpose_Rdp,
        8006 => Messages.Network_Purpose_Pve,
        8007 => Messages.Network_Purpose_Pbs,
        3306 => Messages.Network_Purpose_MariaDb,
        5432 => Messages.Network_Purpose_PostgreSql,
        53 => Messages.Network_Purpose_Dns,
        123 => Messages.Network_Purpose_Ntp,
        >= 5900 and <= 5999 => Messages.Network_Purpose_Vnc,
        3128 => Messages.Network_Purpose_Spice,
        _ => null
    };

    /// <summary>
    ///     Does a rule open to all sources (empty, 0.0.0.0/0 or ::/0) touch a sensitive port (all ports included)? A
    ///     protocol without a port (ICMP…) touches none.
    /// </summary>
    public static bool Sensitive(NetworkFirewallRule rule, NetworkPorts? ports, IReadOnlyList<int> sensitive)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(sensitive);
        if (!AnySource(rule.Source) || sensitive.Count == 0)
            return false;
        if (ports is not null)
            return ports.Ranges.Any(r => sensitive.Any(p => p >= r.Low && p <= r.High));
        var proto = rule.Proto?.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(rule.Macro) && (string.IsNullOrEmpty(proto) || proto is "tcp" or "udp" or "6" or "17" or "sctp" or "udplite");
    }

    private static bool AnySource(string? source) => string.IsNullOrWhiteSpace(source) || source.Trim() is "0.0.0.0/0" or "::/0";

    /// <summary>
    ///     Open ports deduced from the configuration: PBS storages (8007), PBS remotes, cluster (corosync, SSH, migrations) and inbound
    ///     rules of the datacenter PVE firewall; VM rules only appear in it if they open a sensitive port to all sources.
    /// </summary>
    private static IReadOnlyList<NetworkFlowDto> Flows(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<NetworkPbsFacts> pbsFacts,
        IReadOnlyList<Placed> servers, IReadOnlyList<Placed> nodes, IReadOnlyList<NetworkVlanDto> vlans, IReadOnlyList<int> sensitive)
    {
        var flows = new List<NetworkFlowDto>();
        var names = datacenters.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);

        string NodesOf(string datacenterId)
        {
            var list = nodes.Where(n => n.DatacenterId == datacenterId).Select(n => n.Name).ToList();
            return list.Count <= 3 ? string.Join(", ", list) : string.Format(CultureInfo.CurrentCulture, Messages.Network_Flow_Nodes, names[datacenterId], list.Count);
        }

        // A source as an address or network: the VLAN or datacenter that contains it (for the links between datacenters).
        (string Label, string? DatacenterId) Locate(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
                return (Messages.Network_Flow_Any, null);
            var text = source.Trim();
            var node = nodes.FirstOrDefault(n => n.Network is not null && NetworkAddress.Overlaps(n.Network, text));
            if (node is not null)
                return (names[node.DatacenterId!], node.DatacenterId);
            var vlan = vlans.FirstOrDefault(v => v.Network is not null && NetworkAddress.Overlaps(v.Network, text));
            return vlan is not null ? ($"{vlan.Name} ({names[vlan.DatacenterId]})", vlan.DatacenterId) : (text, null);
        }

        foreach (var dc in datacenters.Where(d => d.Reachable))
        {
            foreach (var storage in dc.PbsStorages)
            {
                var pbs = servers.FirstOrDefault(s => Targets(storage.Server, s));
                flows.Add(new NetworkFlowDto
                {
                    From = NodesOf(dc.Id), FromDatacenterId = dc.Id,
                    To = pbs is null ? storage.Server : $"{pbs.Name} {pbs.Ip}".TrimEnd(), ToDatacenterId = pbs?.DatacenterId,
                    Port = $"{storage.Port ?? 8007}/tcp", Purpose = Messages.Network_Purpose_PbsBackups,
                    Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_PbsStorage, storage.Id, dc.Name)
                });
            }

            ClusterFlows(flows, dc, nodes);

            foreach (var rule in InboundRules(dc.ClusterRules, dc, null).Where(IsAccept))
            {
                var ports = Ports(rule);
                var (from, fromDc) = Locate(rule.Source);
                flows.Add(new NetworkFlowDto
                {
                    From = from, FromDatacenterId = fromDc,
                    To = string.IsNullOrWhiteSpace(rule.Dest) ? NodesOf(dc.Id) : Locate(rule.Dest).Label, ToDatacenterId = dc.Id,
                    Port = PortText(rule, ports), Purpose = PurposeOf(rule, ports),
                    Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_ClusterRule, dc.Name, RuleName(rule)),
                    ToCheck = Sensitive(rule, ports, sensitive)
                });
            }

            GuestFlows(flows, dc, sensitive);
        }

        PbsSyncFlows(flows, pbsFacts, servers);

        return flows;
    }

    /// <summary>Internal flows of a multi-node cluster: corosync, SSH and migration.</summary>
    private static void ClusterFlows(List<NetworkFlowDto> flows, NetworkDatacenterFacts dc, IReadOnlyList<Placed> nodes)
    {
        var members = nodes.Count(n => n.DatacenterId == dc.Id);
        if (members > 1)
        {
            var network = nodes.Where(n => n.DatacenterId == dc.Id).Select(n => n.Network).OfType<string>().GroupBy(n => n, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "?";
            var cluster = string.Format(CultureInfo.CurrentCulture, Messages.Network_Flow_ClusterNodes, dc.Name, members);
            var to = string.Format(CultureInfo.CurrentCulture, Messages.Network_Flow_ClusterTo, dc.Name);
            flows.Add(new NetworkFlowDto
            {
                From = cluster, To = to, FromDatacenterId = dc.Id, ToDatacenterId = dc.Id, Port = "5405–5412/udp", Purpose = Messages.Network_Purpose_Corosync,
                Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_Cluster, dc.Name, network)
            });
            flows.Add(new NetworkFlowDto
            {
                From = cluster, To = to, FromDatacenterId = dc.Id, ToDatacenterId = dc.Id, Port = "22/tcp", Purpose = Messages.Network_Purpose_ClusterSsh,
                Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_Cluster, dc.Name, network)
            });
            flows.Add(new NetworkFlowDto
            {
                From = cluster, To = to, FromDatacenterId = dc.Id, ToDatacenterId = dc.Id, Port = "60000–60050/tcp", Purpose = Messages.Network_Purpose_Migration,
                Origin = dc.MigrationNetwork is { } migration
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_MigrationNetwork, migration)
                    : Messages.Network_Origin_Migration
            });
        }
    }

    /// <summary>Rules of VMs with an active firewall that open a sensitive port, from anywhere.</summary>
    private static void GuestFlows(List<NetworkFlowDto> flows, NetworkDatacenterFacts dc, IReadOnlyList<int> sensitive)
    {
        foreach (var guest in dc.Guests)
        {
            if (!guest.Nics.Any(n => FirewallActive(dc, guest, n)))
                continue;
            foreach (var rule in InboundRules(guest.Rules, dc, guest).Where(IsAccept))
            {
                var ports = Ports(rule);
                if (!Sensitive(rule, ports, sensitive))
                    continue;
                flows.Add(new NetworkFlowDto
                {
                    From = Messages.Network_Flow_Any, To = $"{guest.Name} {FirstIpv4(guest.Ips)}".TrimEnd(), ToDatacenterId = dc.Id, ToVmId = guest.VmId,
                    Port = PortText(rule, ports), Purpose = PurposeOf(rule, ports),
                    Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_GuestRule, guest.VmId, RuleName(rule)),
                    ToCheck = true
                });
            }
        }
    }

    /// <summary>Synchronisations entre PBS (remotes).</summary>
    private static void PbsSyncFlows(List<NetworkFlowDto> flows, IReadOnlyList<NetworkPbsFacts> pbsFacts, IReadOnlyList<Placed> servers)
    {
        foreach (var pbs in pbsFacts.Where(p => p.Reachable))
        {
            var self = servers.FirstOrDefault(s => s.Name == pbs.Host.Name && s.Facts.ServerId == pbs.Host.ServerId);
            foreach (var remote in pbs.Remotes)
            {
                var target = servers.FirstOrDefault(s => Targets(remote.Host, s));
                flows.Add(new NetworkFlowDto
                {
                    From = pbs.Host.Name, FromDatacenterId = self?.DatacenterId,
                    To = target is null ? remote.Host : $"{target.Name} {target.Ip}".TrimEnd(), ToDatacenterId = target?.DatacenterId,
                    Port = $"{remote.Port ?? 8007}/tcp", Purpose = Messages.Network_Purpose_PbsSync,
                    Origin = string.Format(CultureInfo.CurrentCulture, Messages.Network_Origin_PbsRemote, remote.Name, pbs.Host.Name)
                });
            }
        }
    }

    private static bool IsAccept(NetworkFirewallRule rule) =>
        rule is { Enabled: true, Type: "in" } && string.Equals(rule.Action, "ACCEPT", StringComparison.OrdinalIgnoreCase);

    private static string PurposeOf(NetworkFirewallRule rule, NetworkPorts? ports) =>
        ports?.Ranges.Select(r => Purpose(r.Low)).FirstOrDefault(p => p is not null)
        ?? (string.IsNullOrWhiteSpace(rule.Comment) ? rule.Macro ?? Messages.Network_Purpose_Rule : rule.Comment.Trim());

    private static string RuleName(NetworkFirewallRule rule) =>
        string.IsNullOrWhiteSpace(rule.Comment)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Network_Rule_Position, rule.Pos)
            : $"« {rule.Comment.Trim()} »";
}
