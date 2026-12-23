using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>Network proposed for a corosync link: interface of the first node, network ("10.20.0.0/24") and address of each targeted node.</summary>
internal sealed record CorosyncProposal(string Interface, string Network, IReadOnlyDictionary<string, string> Addresses, string? Comment = null);

/// <summary>Rewritten corosync.conf: full text, config_version before and after (+1).</summary>
internal sealed record CorosyncEdit(string Text, int OldVersion, int NewVersion);

/// <summary>Why a proposed address is refused (button greyed out).</summary>
internal enum CorosyncRefusal
{
    Invalid,
    SameAsLink0,
    Duplicate
}

/// <summary>
///     Second corosync link, pure core. Invariants: link 0 is never changed (no line removed, only "ringN_addr" lines,
///     "interface { linknumber: N }" and config_version +1 are added); each address is in a network common to all targeted
///     nodes, outside the network of link 0, and distinct from the others. The SSH key script checks everything again before writing.
/// </summary>
internal static partial class CorosyncLinkRules
{
    /// <summary>Address of link <paramref name="link" /> of each node (ringN_addr or linkN_addr) from GET /cluster/config/nodes.</summary>
    public static IReadOnlyDictionary<string, string> Addresses(JsonElement nodes, int link)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in PveJson.Objects(nodes))
        {
            var name = NodeParsers.Text(node, "name") ?? NodeParsers.Text(node, "node");
            var address = NodeParsers.Text(node, $"ring{link}_addr") ?? NodeParsers.Text(node, $"link{link}_addr");
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(address))
                result[name] = address.Trim();
        }
        return result;
    }

    /// <summary>
    ///     First network of <see cref="Candidates" /> (the order of the first node's interfaces); null if there is none.
    /// </summary>
    public static CorosyncProposal? Propose(IReadOnlyCollection<string> targets, IReadOnlyDictionary<string, IReadOnlyList<(string Interface, string Cidr)>> interfaces,
        IEnumerable<string> avoid, IEnumerable<string>? near = null) =>
        Candidates(targets, interfaces, avoid, near) is [var first, ..] ? first : null;

    /// <summary>
    ///     IPv4 networks present on each of the <paramref name="targets" /> and containing no address of <paramref name="avoid" /> (link
    ///     0); <paramref name="near" /> not empty: the network must contain one of these addresses (link already declared by the other nodes). In
    ///     the order of the first node's interfaces (by name), each network once, with the address of each node on that network and the
    ///     comment of the first node's interface (<paramref name="comments" />, by interface name).
    /// </summary>
    public static IReadOnlyList<CorosyncProposal> Candidates(IReadOnlyCollection<string> targets,
        IReadOnlyDictionary<string, IReadOnlyList<(string Interface, string Cidr)>> interfaces, IEnumerable<string> avoid, IEnumerable<string>? near = null,
        IReadOnlyDictionary<string, string>? comments = null)
    {
        var avoided = avoid.Select(Ip).OfType<IPAddress>().ToList();
        var wanted = (near ?? []).Select(Ip).OfType<IPAddress>().ToList();
        var ordered = targets.Order(StringComparer.Ordinal).ToList();
        var result = new List<CorosyncProposal>();
        if (ordered.Count == 0 || !interfaces.TryGetValue(ordered[0], out var firstInterfaces))
            return result;
        foreach (var (name, cidr) in firstInterfaces.OrderBy(i => i.Interface, StringComparer.Ordinal))
        {
            if (Cidr(cidr) is not { } first || avoided.Any(first.Network.Contains) || (wanted.Count > 0 && !wanted.Any(first.Network.Contains))
                || result.Any(r => r.Network == first.Network.ToString()))
                continue;
            var picks = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in ordered)
            {
                var match = interfaces.GetValueOrDefault(node)?.Select(i => Cidr(i.Cidr)).OfType<(IPAddress Address, IPNetwork Network)>()
                    .FirstOrDefault(c => c.Network == first.Network);
                if (match is { Address: { } address })
                    picks[node] = address.ToString();
            }
            if (picks.Count == ordered.Count)
                result.Add(new CorosyncProposal(name, first.Network.ToString(), picks, comments?.GetValueOrDefault(name)));
        }
        return result;
    }

    /// <summary>
    ///     Preview of what <see cref="AddLink" /> changes: added lines "+", config_version "-" then "+", a context
    ///     line " " before and after each change, "~" between two distant passages. Only used for display: the text of
    ///     <paramref name="after" /> is what gets written.
    /// </summary>
    public static IReadOnlyList<(string Kind, string Text)> Preview(string before, string after)
    {
        static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        var (a, b) = (Lines(before), Lines(after));
        var all = new List<(string Kind, string Text)>();
        int i = 0, j = 0;
        while (i < a.Length || j < b.Length)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j])
            {
                all.Add((" ", a[i]));
                (i, j) = (i + 1, j + 1);
            }
            else if (i < a.Length && j < b.Length && a[i].TrimStart().StartsWith("config_version:", StringComparison.Ordinal)
                     && b[j].TrimStart().StartsWith("config_version:", StringComparison.Ordinal))
            {
                all.Add(("-", a[i++]));
                all.Add(("+", b[j++]));
            }
            else if (j < b.Length)
                all.Add(("+", b[j++]));
            else
                all.Add(("-", a[i++]));
        }
        var keep = new bool[all.Count];
        for (var k = 0; k < all.Count; k++)
            if (all[k].Kind != " ")
                for (var n = Math.Max(0, k - 1); n <= Math.Min(all.Count - 1, k + 1); n++)
                    keep[n] = true;
        var result = new List<(string Kind, string Text)>();
        for (var k = 0; k < all.Count; k++)
        {
            if (!keep[k])
                continue;
            if (result.Count > 0 && !keep[k - 1])
                result.Add(("~", ""));
            result.Add(all[k]);
        }
        return result;
    }

    /// <summary>First address refused: invalid, the one of a link 0, or already taken by another node; null if all pass.</summary>
    public static (string Node, CorosyncRefusal Reason, string? Other)? Refusal(IReadOnlyDictionary<string, string> addresses, IReadOnlyDictionary<string, string> link0)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (node, address) in addresses.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (Ip(address) is null)
                return (node, CorosyncRefusal.Invalid, null);
            if (link0.Values.Any(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase)))
                return (node, CorosyncRefusal.SameAsLink0, null);
            if (!seen.TryAdd(address, node))
                return (node, CorosyncRefusal.Duplicate, seen[address]);
        }
        return null;
    }

    /// <summary>Answer of "corosync-ping": "reach=1".</summary>
    public static bool Reached(string? output) =>
        (output ?? "").Split('\n').Any(l => l.Trim() == "reach=1");

    /// <summary>
    ///     corosync.conf with link <paramref name="link" /> added to the nodes of <paramref name="addresses" /> ("ringN_addr" line below their
    ///     last address), the totem section given "interface { linknumber: N }" if it does not have it, config_version +1. Nothing else is
    ///     touched. Null if the file does not have the expected shape: unbalanced braces, missing config_version, node not found or
    ///     already having that link.
    /// </summary>
    public static CorosyncEdit? AddLink(string conf, int link, IReadOnlyDictionary<string, string> addresses)
    {
        if (link is < 1 or > 7 || addresses.Count == 0)
            return null;
        // End of the file kept as is: Proxmox (write_corosync_conf) leaves an empty line after each top-level
        // section, the last one included ("}\n\n"); only the final line ending is removed here and put back on writing, with the original
        // line ending. The node's script refuses any removed line: the final empty line is one.
        var (lines, newline, endsWithNewline) = Split(conf);
        var path = new List<string>();
        var after = new Dictionary<int, List<string>>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        int? version = null, versionLine = null, lastInterfaceClose = null, totemClose = null;
        var totemHasLink = false;
        var totemIndent = "  ";
        (int Start, string? Name, int LastAddress, bool HasLink, string Indent) node = default;
        var interfaceLink = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.EndsWith('{'))
            {
                path.Add(text.TrimEnd('{').Trim());
                if (Is(path, "nodelist", "node"))
                    node = (i, null, -1, false, "    ");
                if (Is(path, "totem", "interface"))
                    interfaceLink = false;
                continue;
            }
            if (text == "}")
            {
                if (path.Count == 0)
                    return null;
                if (Is(path, "nodelist", "node") && node.Name is { } name && addresses.TryGetValue(name, out var address))
                {
                    if (node.HasLink || node.LastAddress < 0 || !done.Add(name))
                        return null;
                    after[node.LastAddress] = [$"{node.Indent}ring{link}_addr: {address}"];
                }
                if (Is(path, "totem", "interface"))
                {
                    lastInterfaceClose = i;
                    totemHasLink |= interfaceLink;
                }
                if (Is(path, "totem"))
                    totemClose = i;
                path.RemoveAt(path.Count - 1);
                continue;
            }
            var (key, value) = KeyValue(text);
            if (Is(path, "nodelist", "node"))
            {
                if (key == "name")
                    node.Name = value;
                if (LinkKey().Match(key) is { Success: true } m)
                {
                    node.LastAddress = i;
                    node.Indent = Indent(lines[i]);
                    node.HasLink |= m.Groups[1].Value == link.ToString(CultureInfo.InvariantCulture);
                }
            }
            else if (Is(path, "totem", "interface") && key == "linknumber" && value == link.ToString(CultureInfo.InvariantCulture))
                interfaceLink = true;
            else if (Is(path, "totem") && key == "config_version" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
            {
                version = v;
                versionLine = i;
                totemIndent = Indent(lines[i]);
            }
        }
        if (path.Count != 0 || version is not { } old || versionLine is not { } at || totemClose is not { } close || done.Count != addresses.Count)
            return null;
        if (!totemHasLink)
        {
            var anchor = lastInterfaceClose ?? close - 1;
            var block = new List<string> { $"{totemIndent}interface {{", $"{totemIndent}{totemIndent}linknumber: {link}", $"{totemIndent}}}" };
            if (after.TryGetValue(anchor, out var existing))
                existing.AddRange(block);
            else
                after[anchor] = block;
        }
        var output = new List<string>(lines.Length + addresses.Count + 3);
        for (var i = 0; i < lines.Length; i++)
        {
            output.Add(i == at ? $"{totemIndent}config_version: {old + 1}" : lines[i]);
            if (after.TryGetValue(i, out var extra))
                output.AddRange(extra);
        }
        return new CorosyncEdit(string.Join(newline, output) + (endsWithNewline ? newline : ""), old, old + 1);
    }

    private static bool Is(List<string> path, params string[] expected) => path.SequenceEqual(expected, StringComparer.Ordinal);

    private static (string Key, string Value) KeyValue(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (text, "") : (text[..colon].Trim(), text[(colon + 1)..].Trim());
    }

    private static IPAddress? Ip(string? text) =>
        IPAddress.TryParse((text ?? "").Trim(), out var ip) && ip.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 ? ip : null;

    /// <summary>"10.20.0.11/24": the address and its network (IPv4 only, prefix from 8 to 30).</summary>
    private static (IPAddress Address, IPNetwork Network)? Cidr(string? cidr)
    {
        var parts = (cidr ?? "").Split('/');
        if (parts.Length != 2 || Ip(parts[0]) is not { AddressFamily: AddressFamily.InterNetwork } address
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix is < 8 or > 30)
            return null;
        var bytes = address.GetAddressBytes();
        for (var bit = prefix; bit < 32; bit++)
            bytes[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        return (address, new IPNetwork(new IPAddress(bytes), prefix));
    }

    [GeneratedRegex(@"^(?:ring|link)(\d)_addr$", RegexOptions.CultureInvariant)]
    private static partial Regex LinkKey();
}
