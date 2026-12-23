using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Datacenter firewall: rules, options, address lists and aliases (null = OK, otherwise the message). Shared by front end and API.</summary>
public static class FirewallValidator
{
    public const int MaxCommentLength = 256;

    public static string? Options(FirewallOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ClusterFirewallRules.Policies.Contains(request.PolicyIn) && ClusterFirewallRules.Policies.Contains(request.PolicyOut)
            ? null
            : Messages.Validation_FirewallPolicy;
    }

    /// <summary>
    ///     Rule; <paramref name="macros" />: macros read on the targeted Proxmox (cluster/firewall/macros), the Proxmox VE list by
    ///     default when they are missing or cannot be read. <paramref name="aliases" />: known aliases of the target (null: not read, a name is
    ///     then not checked); a named source or destination that is not one is refused here rather than by Proxmox.
    /// </summary>
    public static string? Rule(FirewallRuleRequest request, IReadOnlyCollection<string>? macros = null, IReadOnlyCollection<string>? aliases = null,
        IReadOnlyCollection<string>? ipSets = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type is not ("in" or "out" or "group" or "forward"))
            return Messages.Validation_FirewallType;
        if (request.Type == "group" ? !RegexPatterns.FirewallName().IsMatch(request.Action ?? "") : !ClusterFirewallRules.Policies.Contains(request.Action))
            return Messages.Validation_FirewallAction;
        if (TextRules.NullIfBlank(request.Macro) is { } macro && !(macros is { Count: > 0 } ? macros.Contains(macro) : FirewallMacros.All.Contains(macro)))
            return Messages.Validation_FirewallMacro;
        // A macro carries its protocol and its ports: with it, the typed ones would be ignored by Proxmox (the port "disappeared").
        if (TextRules.NullIfBlank(request.Macro) is not null && (TextRules.NullIfBlank(request.Proto) is not null || TextRules.NullIfBlank(request.Dport) is not null))
            return Messages.Validation_FirewallMacroWithPorts;
        if (TextRules.NullIfBlank(request.Source) is { } source && !Address(source))
            return Messages.Validation_FirewallSource;
        if (TextRules.NullIfBlank(request.Dest) is { } dest && !Address(dest))
            return Messages.Validation_FirewallDest;
        if (aliases is not null && (UnknownAlias(TextRules.NullIfBlank(request.Source), aliases) ?? UnknownAlias(TextRules.NullIfBlank(request.Dest), aliases)) is { } unknown)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallAliasUnknown, unknown);
        if (ipSets is not null && (UnknownIpSet(TextRules.NullIfBlank(request.Source), ipSets) ?? UnknownIpSet(TextRules.NullIfBlank(request.Dest), ipSets)) is { } unknownSet)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallIpSetUnknown, unknownSet);
        if (TextRules.NullIfBlank(request.Proto) is { } proto && !RegexPatterns.FirewallProto().IsMatch(proto))
            return Messages.Validation_FirewallProto;
        if (Ports(request.Dport, request.Proto) is { } ports)
            return ports;
        if (TextRules.NullIfBlank(request.Iface) is { } iface && !RegexPatterns.FirewallIface().IsMatch(iface))
            return Messages.Validation_FirewallIface;
        return Comment(request.Comment) ?? (request.MoveTo is < 0 ? Messages.Validation_FirewallPosition : null);
    }

    /// <summary>
    ///     Ports of a rule, checked while typing as at the API: numbers (1 to 65535), "a:b" ranges or service names, with tcp or udp.
    ///     An out-of-range number was sent to Proxmox, which refused it in English.
    /// </summary>
    public static string? Ports(string? ports, string? proto)
    {
        if (TextRules.NullIfBlank(ports) is not { } value)
            return null;
        var readable = RegexPatterns.FirewallPorts().IsMatch(value) && TextRules.NullIfBlank(proto) is ("tcp" or "udp")
            && value.Split(',').All(PortItem);
        return readable ? null : Messages.Validation_FirewallPorts;
    }

    /// <summary>A port or an "a:b" range: each number from 1 to 65535, and a range in order ("80:70" is refused by Proxmox).</summary>
    private static bool PortItem(string item)
    {
        var numbers = new List<int>();
        foreach (var part in item.Split(':').Where(part => part.All(char.IsAsciiDigit)))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                return false;
            numbers.Add(port);
        }

        return numbers.Count < 2 || numbers[0] <= numbers[1];
    }

    public static string? IpSet(FirewallIpSetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Name(request.Name) ?? Comment(request.Comment);
    }

    public static string? IpSetEntry(FirewallIpSetEntryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Cidr(request.Cidr) ?? Comment(request.Comment);
    }

    public static string? Alias(FirewallAliasRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Name(request.Name) ?? Cidr(request.Cidr) ?? Comment(request.Comment);
    }

    /// <summary>Name of an address list or of an alias: a letter, then letters, digits, "_" or "-" (2 to 64 characters).</summary>
    public static string? Name(string? value) =>
        value is not null && RegexPatterns.FirewallName().IsMatch(value) ? null : Messages.Validation_FirewallName;

    /// <summary>Address or network (IPv4 or IPv6, optional prefix).</summary>
    public static string? Cidr(string? value) => ClusterFirewallRules.ParseRange(value?.Trim()) is null ? Messages.Validation_FirewallCidr : null;

    /// <summary>
    ///     Source or destination: each element (comma-separated) is a readable address or network (10.0.100.300 refused), an
    ///     "a-b" range, an alias (name, dc/name, guest/name) or a list (+name, +dc/name, +guest/name).
    /// </summary>
    public static bool Address(string value)
    {
        if (!RegexPatterns.FirewallAddress().IsMatch(value))
            return false;
        return value.Split(',').All(item =>
        {
            var name = item.TrimStart('+');
            var bare = name.StartsWith("dc/", StringComparison.Ordinal) || name.StartsWith("guest/", StringComparison.Ordinal) ? name[(name.IndexOf('/', StringComparison.Ordinal) + 1)..] : name;
            // An IPv6 address may start with a letter (fd00::1): read as an address first, as a name otherwise.
            return ClusterFirewallRules.ParseRange(item, allowDash: true) is not null
                   || ((item.StartsWith('+') || char.IsLetter(item.FirstOrDefault())) && RegexPatterns.FirewallName().IsMatch(bare));
        });
    }

    /// <summary>
    ///     Source (<paramref name="source" />) or destination of a rule, checked while typing: null if empty or readable, otherwise the message
    ///     (10.0.102.300 and 999.1.1.1 refused; unknown aliases and lists too when <paramref name="aliases" /> and <paramref name="ipSets" /> are read).
    /// </summary>
    public static string? Endpoint(string? value, bool source, IReadOnlyCollection<string>? aliases = null, IReadOnlyCollection<string>? ipSets = null)
    {
        if (TextRules.NullIfBlank(value) is not { } endpoint)
            return null;
        if (!Address(endpoint))
            return source ? Messages.Validation_FirewallSource : Messages.Validation_FirewallDest;
        if (aliases is not null && UnknownAlias(endpoint, aliases) is { } alias)
            return string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallAliasUnknown, alias);
        return ipSets is not null && UnknownIpSet(endpoint, ipSets) is { } set
            ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_FirewallIpSetUnknown, set)
            : null;
    }

    /// <summary>First alias name ("name", "dc/name", "guest/name") of the source or destination absent from <paramref name="aliases" />; null if all exist (addresses and +lists ignored).</summary>
    public static string? UnknownAlias(string? value, IReadOnlyCollection<string> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        if (value is null)
            return null;
        foreach (var item in value.Split(',').Select(i => i.Trim()))
        {
            if (item.StartsWith('+') || ClusterFirewallRules.ParseRange(item, allowDash: true) is not null)
                continue;
            var slash = item.IndexOf('/', StringComparison.Ordinal);
            var name = slash >= 0 ? item[(slash + 1)..] : item;
            if (!aliases.Contains(name, StringComparer.OrdinalIgnoreCase))
                return name;
        }

        return null;
    }

    /// <summary>First list name ("+name", "+dc/name", "+guest/name") of the source or destination absent from <paramref name="ipSets" />; null if all exist.</summary>
    public static string? UnknownIpSet(string? value, IReadOnlyCollection<string> ipSets)
    {
        ArgumentNullException.ThrowIfNull(ipSets);
        if (value is null)
            return null;
        foreach (var item in value.Split(',').Select(i => i.Trim()).Where(i => i.StartsWith('+')))
        {
            var slash = item.IndexOf('/', StringComparison.Ordinal);
            var name = slash >= 0 ? item[(slash + 1)..] : item[1..];
            if (!ipSets.Contains(name, StringComparer.OrdinalIgnoreCase))
                return name;
        }

        return null;
    }

    private static string? Comment(string? value) =>
        value is null || (value.Length <= MaxCommentLength && !value.Any(char.IsControl)) ? null : Messages.Validation_FirewallComment;

    /// <summary>Proxmox log levels (nolog: none).</summary>
    public static readonly IReadOnlyList<string> LogLevels = ["nolog", "info", "notice", "warning", "err", "crit", "alert", "emerg", "debug"];

    /// <summary>Forward policies of a VNet.</summary>
    public static readonly IReadOnlyList<string> ForwardPolicies = ["ACCEPT", "DROP"];

    /// <summary>Maximum length of a security group name in Proxmox.</summary>
    public const int MaxGroupNameLength = 18;

    public static string? LogLevel(string? value) => value is not null && LogLevels.Contains(value) ? null : Messages.Validation_FirewallLogLevel;

    /// <summary>Firewall options of a node: log levels.</summary>
    public static string? NodeOptions(NodeFirewallOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return LogLevel(request.LogLevelIn) ?? LogLevel(request.LogLevelOut);
    }

    /// <summary>Firewall options of a VM: policies and log levels.</summary>
    public static string? GuestOptions(GuestFirewallOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Options(new FirewallOptionsRequest { PolicyIn = request.PolicyIn, PolicyOut = request.PolicyOut }) ?? LogLevel(request.LogLevelIn) ?? LogLevel(request.LogLevelOut);
    }

    /// <summary>Firewall options of a VNet: forward policy (ACCEPT or DROP) and log.</summary>
    public static string? VnetOptions(VnetFirewallOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ForwardPolicies.Contains(request.PolicyForward) ? LogLevel(request.LogLevelForward) : Messages.Validation_FirewallForwardPolicy;
    }

    /// <summary>Security group: Proxmox name (a letter, then letters, digits, "_", "-"; 18 at most), comment on one line.</summary>
    public static string? Group(FirewallGroupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!RegexPatterns.FirewallName().IsMatch(request.Name) || request.Name.Length > MaxGroupNameLength)
            return Messages.Validation_FirewallGroupName;
        return Comment(request.Comment);
    }
}
