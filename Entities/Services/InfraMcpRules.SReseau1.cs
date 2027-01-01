using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: network (1)": reading of the text arguments (addresses of a corosync link, lines of the names to
///     align), edited interface of a node (what is omitted keeps its value, like the prefilled window) and name of the object and of its value
///     in an arming request: an approval for one value never covers another one.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Object name of an arming request derived from a text: as is if it fits in the allowed length, otherwise its start and the hash of the
    ///     whole text (two long texts with the same start never give the same name).
    /// </summary>
    public static string ArmingName(string text)
    {
        var clean = TokenArmingRules.ObjectName(text ?? "");
        var full = string.Join(' ', (text ?? "").Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (full.Length <= TokenArmingRules.MaxObjectName)
            return clean;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..McpPreviewRules.Length];
        return full[..(TokenArmingRules.MaxObjectName - McpPreviewRules.Length - 1)].TrimEnd() + " " + hash;
    }

    /// <summary>Silence of a datacenter, named in the request: its duration, and the critical events when they are cut too.</summary>
    public static string SilenceName(string datacenter, NotificationSilenceChoice choice, bool allowCritical) =>
        ArmingName($"{datacenter} : {choice}{(allowCritical ? "" : " allowCritical=false")}");

    /// <summary>Addresses of a corosync link written "node=address": node → address; null if an entry is unreadable or duplicated.</summary>
    public static IReadOnlyDictionary<string, string>? CorosyncAddresses(IEnumerable<string>? entries)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries ?? [])
        {
            var parts = (entry ?? "").Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || !result.TryAdd(parts[0], parts[1]))
                return null;
        }

        return result;
    }

    /// <summary>Edited corosync link, named in the request: the link, each wanted address (per node) and the priority ("-": removed).</summary>
    public static string CorosyncEditName(int link, IReadOnlyDictionary<string, string> addresses, int? priority, bool clearPriority)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"link{link}"));
        foreach (var (node, address) in addresses.OrderBy(a => a.Key, StringComparer.Ordinal))
            text.Append(' ').Append(node).Append('=').Append(address);
        if (clearPriority)
            text.Append(" priority=-");
        else if (priority is { } p)
            text.Append(string.Create(CultureInfo.InvariantCulture, $" priority={p}"));
        return ArmingName(text.ToString());
    }

    /// <summary>Lines of the names to align written "node:old:new"; null if a line is unreadable.</summary>
    public static IReadOnlyList<NetworkAlignmentPick>? AlignmentPicks(IEnumerable<string>? lines)
    {
        var picks = new List<NetworkAlignmentPick>();
        foreach (var line in lines ?? [])
        {
            var parts = (line ?? "").Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length != 3 || parts.Any(p => p.Length == 0))
                return null;
            picks.Add(new NetworkAlignmentPick(parts[0], parts[1], parts[2]));
        }

        return picks.Count > 0 ? picks : null;
    }

    /// <summary>Aligned names, named in the request: each line "node:old→new", in the order of the nodes.</summary>
    public static string AlignmentName(IEnumerable<NetworkAlignmentPick> picks) =>
        ArmingName(string.Join(' ', picks.OrderBy(p => p.Node, StringComparer.Ordinal).ThenBy(p => p.From, StringComparer.Ordinal)
            .Select(p => $"{p.Node}:{p.From}→{p.To}")));

    /// <summary>
    ///     Interface of a node created or edited by a tool: edited, it starts from its current settings (the prefilled window) and an omitted
    ///     value (null) keeps its own; empty text: the value removed. Created: only what is given.
    /// </summary>
    public static NodeIfaceEditRequest NodeIface(NodeInterfaceDto? current, NodeIfaceKind kind, string name, string? comment, IReadOnlyList<string>? ports,
        bool? vlanAware, string? cidr, string? gateway, int? mtu, string? bondMode, string? hashPolicy, string? rawDevice, int? vlanId, bool consoleAccess)
    {
        static string? Keep(string? given, string? now) => given is null ? now : given.Trim() is { Length: > 0 } t ? t : null;
        var kindNow = current is null ? kind : NodeNetworkEditRules.KindOf(current.Type) ?? kind;
        var portsNow = current is null ? [] : kindNow == NodeIfaceKind.Bond ? current.Slaves : current.BridgePorts;
        return new NodeIfaceEditRequest
        {
            Create = current is null, Kind = kindNow, Name = current?.Name ?? name.Trim(), Comment = Keep(comment, current?.Comments),
            Ports = ports is null ? portsNow : [.. ports.Select(p => p.Trim()).Where(p => p.Length > 0)], VlanAware = vlanAware ?? current?.VlanAware ?? false,
            Cidr = Keep(cidr, current?.Cidr), Gateway = Keep(gateway, current?.Gateway), Mtu = mtu ?? current?.Mtu,
            BondMode = Keep(bondMode, current?.BondMode), HashPolicy = Keep(hashPolicy, current?.HashPolicy),
            RawDevice = Keep(rawDevice, current is null ? null : NodeNetworkEditRules.RawOf(current)), VlanId = vlanId ?? current?.VlanId,
            ConsoleAccess = consoleAccess
        };
    }

    /// <summary>Written interface, named in the request: the node, the interface and each written value.</summary>
    public static string NodeIfaceName(string node, NodeIfaceEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Named($"{node} {NodeNetworkEditRules.NameOf(request)} {NodeNetworkEditRules.ProxmoxType(request.Kind)}",
            ("ports", request.Ports.Count > 0 ? string.Join('+', request.Ports) : null), ("cidr", request.Cidr), ("gw", request.Gateway), ("mtu", request.Mtu),
            ("mode", request.BondMode), ("hash", request.HashPolicy), ("raw", request.RawDevice), ("vlan", request.VlanId),
            ("vlan-aware", request.VlanAware ? "1" : null));
    }
}
