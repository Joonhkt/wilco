using System.Globalization;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Verdict of the Proxmox firewall on a link (Links view), tested pure core, read-only: nothing is written, it is a computation by wilco
///     that does not replace the firewall. Order of Proxmox VE, taken from PVE::Firewall (PVE 9.2.21):
///     <list type="bullet">
///         <item>datacenter firewall off: no rule is applied, those of the VMs included (compile returns an empty set);</item>
///         <item>a card without "firewall=1" has no chain: nothing is filtered for it;</item>
///         <item>
///             VM firewall enabled: its rules of the direction (in, out; security groups expanded in their place), in order, the first one that
///             matches decides; an inactive rule, or one limited to another card, is skipped; otherwise the policy (in: DROP by default,
///             out: ACCEPT);
///         </item>
///         <item>aliases and lists: those of the VM first, then those of the datacenter ("guest/" and "dc/" force the scope);</item>
///         <item>macros: table of <see cref="FirewallMacros.TcpPorts" />.</item>
///     </list>
///     The rules of the datacenter only target the nodes, never the VMs. A link is TCP; Internet is judged as "any address": only
///     a rule without a source (or 0.0.0.0/0) covers it. An unreadable source, macro or port stops the computation (unknown verdict) rather
///     than guessing.
/// </summary>
public static class LinkFirewallRules
{
    /// <summary>"All of Internet" range (source or destination of a link outside the VMs).</summary>
    private static readonly ClusterFirewallRules.AddressRange _Internet = ClusterFirewallRules.ParseRange("0.0.0.0/0")!;

    /// <summary>Service names that Proxmox accepts in a port ("ssh"): the most common ones of /etc/services.</summary>
    private static readonly Dictionary<string, int> _ServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ssh"] = 22, ["http"] = 80, ["https"] = 443, ["smtp"] = 25, ["domain"] = 53, ["ftp"] = 21, ["imap"] = 143, ["imaps"] = 993,
        ["pop3"] = 110, ["pop3s"] = 995, ["postgresql"] = 5432, ["mysql"] = 3306, ["ldap"] = 389, ["ldaps"] = 636, ["submission"] = 587,
        ["rsync"] = 873, ["ms-sql-s"] = 1433, ["redis"] = 6379
    };

    /// <summary>
    ///     Judges a link to <paramref name="port" /> (TCP): the outbound of the source if it is a VM (only when it blocks), then
    ///     the inbound of the target if it is one; a target outside the VMs is judged by the outbound alone. Null address: Internet. Null: no
    ///     VM on either side, nothing to judge.
    /// </summary>
    /// <remarks><paramref name="names" />: name of an address (VM), for the detail of the lists; null: addresses alone.</remarks>
    public static LinkFirewallDto? Evaluate(LinkSide? source, LinkSide? target, string? sourceAddress, string? targetAddress, int port,
        Func<string, string?>? names = null)
    {
        var outgoing = source is null ? null : Judge(source, outgoing: true, self: sourceAddress, peer: targetAddress, port, names);
        if (outgoing is { Verdict: LinkVerdict.Blocked })
            return outgoing;
        return target is null ? outgoing : Judge(target, outgoing: false, self: targetAddress, peer: sourceAddress, port, names);
    }

    /// <summary>Firewall of one direction (inbound of the target or outbound of the source) facing the link.</summary>
    private static LinkFirewallDto Judge(LinkSide side, bool outgoing, string? self, string? peer, int port, Func<string, string?>? names)
    {
        var (dc, guest) = (side.Datacenter, side.Guest);
        var result = new LinkFirewallDto
        {
            VmName = guest.Name, DatacenterId = guest.DatacenterId, VmId = guest.VmId, Outgoing = outgoing, GuestEnabled = guest.FirewallEnabled,
            DatacenterEnabled = dc?.FirewallEnabled, PolicyIn = Policy(guest.PolicyIn, "DROP"), PolicyOut = Policy(guest.PolicyOut, "ACCEPT")
        };
        if (dc?.FirewallEnabled is not { } dcEnabled || guest.ConfigUnread)
            return result with { Verdict = LinkVerdict.Unknown, Reason = LinkVerdictReason.Unread };
        if (!dcEnabled)
            return result with { Verdict = LinkVerdict.NoRule, Reason = LinkVerdictReason.DatacenterOff };
        if (!guest.Nics.Any(n => n.Firewall))
            return result with { Verdict = LinkVerdict.NoRule, Reason = LinkVerdictReason.NicOff };
        if (guest.FirewallEnabled is not { } enabled)
            return result with { Verdict = LinkVerdict.Unknown, Reason = LinkVerdictReason.Unread };
        if (!enabled)
            return result with { Verdict = LinkVerdict.NoRule, Reason = LinkVerdictReason.GuestOff };

        var direction = outgoing ? "out" : "in";
        var selfRange = Address(self);
        var peerRange = Address(peer);
        var checks = new List<LinkRuleCheckDto>();
        foreach (var (rule, pos, group) in Expand(guest, dc, direction))
        {
            var match = rule is null ? LinkRuleMatch.Unreadable : Match(rule, guest, dc, outgoing, selfRange, peerRange, port);
            var shown = rule ?? new NetworkFirewallRule { Action = "", Pos = pos };
            var peerField = outgoing ? shown.Dest : shown.Source;
            checks.Add(new LinkRuleCheckDto
            {
                Pos = pos, Group = group, Action = shown.Action, What = What(shown), Peer = TextRules.NullIfBlank(peerField),
                PeerDetail = Detail(peerField, guest, dc, names), Comment = shown.Comment, Match = match
            });
            switch (match)
            {
                case LinkRuleMatch.Applies:
                    return result with
                    {
                        Verdict = shown.Action == "ACCEPT" ? LinkVerdict.Allowed : LinkVerdict.Blocked, Reason = LinkVerdictReason.Rule, RulePos = pos,
                        Group = group, Rules = checks
                    };
                case LinkRuleMatch.Unreadable:
                    return result with { Verdict = LinkVerdict.Unknown, Reason = LinkVerdictReason.Unread, RulePos = pos, Group = group, Rules = checks };
            }
        }

        var policy = outgoing ? result.PolicyOut : result.PolicyIn;
        return result with
        {
            Verdict = policy == "ACCEPT" ? LinkVerdict.Allowed : LinkVerdict.Blocked, Reason = LinkVerdictReason.Policy, Rules = checks
        };
    }

    /// <summary>
    ///     Rules of the direction in order, groups expanded in their place (position of the "group" rule); null rule: group not found
    ///     (unreadable). A rule of the other direction is not shown.
    /// </summary>
    private static IEnumerable<(NetworkFirewallRule? Rule, int Pos, string? Group)> Expand(NetworkGuestFacts guest, NetworkDatacenterFacts dc, string direction)
    {
        foreach (var rule in guest.Rules.OrderBy(r => r.Pos))
        {
            if (rule.Type != "group")
            {
                if (rule.Type == direction)
                    yield return (rule, rule.Pos, null);
                continue;
            }

            if (!rule.Enabled || !IfaceCovers(rule.Iface, guest))
                continue;
            if (!dc.FirewallGroups.TryGetValue(rule.Action, out var inner))
            {
                yield return (null, rule.Pos, rule.Action);
                continue;
            }

            foreach (var member in inner.Where(r => r.Type == direction).OrderBy(r => r.Pos))
                yield return (member, rule.Pos, rule.Action);
        }
    }

    private static LinkRuleMatch Match(NetworkFirewallRule rule, NetworkGuestFacts guest, NetworkDatacenterFacts dc, bool outgoing,
        ClusterFirewallRules.AddressRange? self, ClusterFirewallRules.AddressRange? peer, int port)
    {
        if (!rule.Enabled)
            return LinkRuleMatch.Disabled;
        if (!IfaceCovers(rule.Iface, guest))
            return LinkRuleMatch.OtherDest;
        if (rule.Action is not ("ACCEPT" or "DROP" or "REJECT"))
            return LinkRuleMatch.Unreadable;
        // Limited source port: that of a client is ephemeral, the rule does not target this link.
        if (!string.IsNullOrWhiteSpace(rule.Sport))
            return LinkRuleMatch.OtherPort;
        switch (PortCovers(rule, port))
        {
            case null:
                return LinkRuleMatch.Unreadable;
            case false:
                return LinkRuleMatch.OtherPort;
        }

        var (peerField, selfField) = outgoing ? (rule.Dest, rule.Source) : (rule.Source, rule.Dest);
        switch (Covers(peerField, peer, guest, dc))
        {
            case null:
                return LinkRuleMatch.Unreadable;
            case false:
                return LinkRuleMatch.OtherSource;
        }

        return Covers(selfField, self, guest, dc) switch
        {
            null => LinkRuleMatch.Unreadable,
            false => LinkRuleMatch.OtherDest,
            true => LinkRuleMatch.Applies
        };
    }

    /// <summary>Rule limited to one card: it only counts if it is the only filtered card of the VM.</summary>
    internal static bool IfaceCovers(string? iface, NetworkGuestFacts guest)
    {
        if (string.IsNullOrWhiteSpace(iface))
            return true;
        var filtered = guest.Nics.Where(n => n.Firewall).ToList();
        return filtered.Count == 1 && string.Equals(filtered[0].Key, iface.Trim(), StringComparison.Ordinal);
    }

    /// <summary>Is the TCP port targeted: true, false, or null (macro specific to the datacenter, unknown service name).</summary>
    internal static bool? PortCovers(NetworkFirewallRule rule, int port)
    {
        if (!string.IsNullOrWhiteSpace(rule.Macro))
        {
            var macro = rule.Macro.Trim();
            if (FirewallMacros.TcpPorts.TryGetValue(macro, out var ports))
                return PortListCovers(ports, port);
            return FirewallMacros.Names.Contains(macro, StringComparer.OrdinalIgnoreCase) ? false : null;
        }

        var proto = rule.Proto?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(proto) && proto is not ("tcp" or "6"))
            return false;
        return string.IsNullOrWhiteSpace(rule.Dport) ? true : PortListCovers(rule.Dport, port);
    }

    /// <summary>Proxmox port list ("80,443", "6800:7300", "ssh"); null: an unknown name.</summary>
    private static bool? PortListCovers(string list, int port)
    {
        var unreadable = false;
        foreach (var part in list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var bounds = part.Split(':');
            if (bounds.Length is < 1 or > 2 || Port(bounds[0]) is not { } low || (bounds.Length == 2 ? Port(bounds[1]) : low) is not { } high)
            {
                unreadable = true;
                continue;
            }

            if (port >= low && port <= high)
                return true;
        }

        return unreadable ? null : false;
    }

    private static int? Port(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : _ServiceNames.TryGetValue(text, out var known) ? known : null;

    /// <summary>
    ///     Does the field (source or destination) cover the address: empty, all of them; otherwise one of the addresses, networks, ranges, aliases
    ///     or lists. Null address (Internet): only a network that contains everything covers it. Null: an unreadable alias or list.
    /// </summary>
    private static bool? Covers(string? field, ClusterFirewallRules.AddressRange? address, NetworkGuestFacts guest, NetworkDatacenterFacts dc)
    {
        if (string.IsNullOrWhiteSpace(field))
            return true;
        var target = address ?? _Internet;
        var unreadable = false;
        foreach (var item in field.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.StartsWith('+'))
            {
                if (IpSet(item[1..], guest, dc) is not { } set)
                {
                    unreadable = true;
                    continue;
                }

                var entries = set.Entries.Select(e => (e.NoMatch, Range: Resolve(e.Cidr, guest, dc))).ToList();
                if (entries.Any(e => e.Range is null))
                    unreadable = true;
                else if (entries.Any(e => !e.NoMatch && e.Range!.Contains(target)) && !entries.Any(e => e.NoMatch && e.Range!.Contains(target)))
                    return true;
                continue;
            }

            if (Resolve(item, guest, dc) is not { } range)
                unreadable = true;
            else if (range.Contains(target))
                return true;
        }

        return unreadable ? null : false;
    }

    private static ClusterFirewallRules.AddressRange? Address(string? address) =>
        address is null ? null : ClusterFirewallRules.ParseRange(address.Split('/')[0]);

    /// <summary>Address, network, range, otherwise alias (of the VM then of the datacenter, "guest/" and "dc/" force the scope).</summary>
    private static ClusterFirewallRules.AddressRange? Resolve(string item, NetworkGuestFacts guest, NetworkDatacenterFacts dc)
    {
        if (ClusterFirewallRules.ParseRange(item, allowDash: true) is { } range)
            return range;
        return Alias(item, guest, dc) is { } alias ? ClusterFirewallRules.ParseRange(alias.Cidr, allowDash: true) : null;
    }

    private static FirewallAliasDto? Alias(string item, NetworkGuestFacts guest, NetworkDatacenterFacts dc)
    {
        var (scope, name) = Scoped(item);
        return (scope != "dc" ? guest.FirewallAliases.FirstOrDefault(a => Same(a.Name, name)) : null)
               ?? (scope != "guest" ? dc.FirewallAliases.FirstOrDefault(a => Same(a.Name, name)) : null);
    }

    private static FirewallIpSetDto? IpSet(string item, NetworkGuestFacts guest, NetworkDatacenterFacts dc)
    {
        var (scope, name) = Scoped(item);
        return (scope != "dc" ? guest.FirewallIpSets.FirstOrDefault(s => Same(s.Name, name)) : null)
               ?? (scope != "guest" ? dc.FirewallIpSets.FirstOrDefault(s => Same(s.Name, name)) : null);
    }

    private static (string? Scope, string Name) Scoped(string item) =>
        item.StartsWith("dc/", StringComparison.Ordinal) ? ("dc", item[3..])
        : item.StartsWith("guest/", StringComparison.Ordinal) ? ("guest", item[6..])
        : (null, item);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Addresses of a quoted list or alias, with the name of the VM that carries each one ("172.21.0.41 (traefik-01)"), otherwise null.</summary>
    private static string? Detail(string? field, NetworkGuestFacts guest, NetworkDatacenterFacts dc, Func<string, string?>? names)
    {
        if (string.IsNullOrWhiteSpace(field))
            return null;
        string Named(string cidr) => names?.Invoke(cidr.Split('/')[0]) is { } name ? $"{cidr} ({name})" : cidr;
        var parts = new List<string>();
        foreach (var item in field.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.StartsWith('+'))
            {
                if (IpSet(item[1..], guest, dc) is { } set)
                    parts.AddRange(set.Entries.Select(e => (e.NoMatch ? "!" : "") + Named(e.Cidr)));
            }
            else if (ClusterFirewallRules.ParseRange(item, allowDash: true) is null)
            {
                if (Alias(item, guest, dc) is { } alias)
                    parts.Add(Named(alias.Cidr));
            }
            else if (names?.Invoke(item.Split('/')[0]) is { } vm)
                parts.Add(vm);
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>What the rule targets: its macro, otherwise "tcp 3000", "tcp", or empty: everything.</summary>
    public static string What(NetworkFirewallRule rule) =>
        TextRules.NullIfBlank(rule.Macro) ?? (TextRules.NullIfBlank(rule.Proto) is not { } proto ? "" : TextRules.NullIfBlank(rule.Dport) is { } dport ? $"{proto} {dport}" : proto);

    private static string Policy(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim().ToUpperInvariant();
}

/// <summary>A VM at one end of the link and the firewall of its datacenter, as read by the Network report.</summary>
public sealed record LinkSide(NetworkDatacenterFacts? Datacenter, NetworkGuestFacts Guest);
